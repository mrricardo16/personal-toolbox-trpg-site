using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Realtime;
using Trpg.Multiplayer.Api.Rooms;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Gameplay;

public sealed class CombatEncounterStartCoordinatorTests
{
    [Fact]
    public async Task ConfirmedPublication_ProjectionFailureThenExactResume_CompletesWithoutNewMutationOrPublish()
    {
        var harness = StartTestHarness.Create(investigatorDex: 95, opponentDex: 50);
        harness.Games.FailNextProjections = 1;
        var request = harness.NewRequest();

        var first = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        Assert.Equal(CombatStartError.RequestInProgress, first.Error);
        Assert.Equal(1, harness.StartCalls);
        Assert.Equal(1, harness.Notifier.PublishCalls);
        Assert.Equal(2, harness.CurrentState.Revision);

        var second = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        Assert.True(second.IsSuccess);
        Assert.Equal(2, second.Snapshot!.Revision);
        Assert.Equal(harness.CurrentState.Combat!.CombatId, second.Snapshot.Combat!.CombatId);
        Assert.Equal(1, harness.StartCalls);
        Assert.Equal(0, harness.NpcBeginCalls);
        Assert.Equal(1, harness.Notifier.PublishCalls);

        // Completed exact replay returns the cached snapshot without touching canonical state or notifier.
        var third = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        Assert.True(third.IsSuccess);
        Assert.Same(second.Snapshot, third.Snapshot);
        Assert.Equal(1, harness.StartCalls);
        Assert.Equal(1, harness.Notifier.PublishCalls);
        Assert.Equal(2, harness.Games.ProjectionCalls);
    }

    [Fact]
    public async Task ConfirmedPublication_ProjectionFailureThenOtherIntentAdvanced_ReturnsTerminalStaleWithoutAdoptingNewState()
    {
        var harness = StartTestHarness.Create(investigatorDex: 95, opponentDex: 50);
        harness.Games.FailNextProjections = 1;
        var request = harness.NewRequest();

        var first = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        Assert.Equal(CombatStartError.RequestInProgress, first.Error);
        var committedRevision = harness.CurrentState.Revision;
        Assert.Equal(2, committedRevision);

        // Another player action advances canonical state before Start retry arrives.
        var passed = await harness.RealCoordinator.PassCombatTurnAsync(
            new PassCombatTurnCommand(harness.RoomId, harness.MemberPlayerId, committedRevision));
        Assert.True(passed.IsSuccess);
        Assert.Equal(3, harness.CurrentState.Revision);
        var publishCallsBeforeRetry = harness.Notifier.PublishCalls;

        var second = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        Assert.False(second.IsSuccess);
        Assert.Equal(CombatStartError.StaleGameRevision, second.Error);
        Assert.Equal(3, second.CurrentGameRevision);
        Assert.Equal(1, harness.StartCalls);
        Assert.Equal(0, harness.NpcBeginCalls);
        Assert.Equal(publishCallsBeforeRetry, harness.Notifier.PublishCalls);
        Assert.Equal(3, harness.CurrentState.Revision);

        // Subsequent retry stays terminal stale with zero replay, republication, or mutation.
        var third = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        Assert.False(third.IsSuccess);
        Assert.Equal(CombatStartError.StaleGameRevision, third.Error);
        Assert.Equal(3, third.CurrentGameRevision);
        Assert.Equal(1, harness.StartCalls);
        Assert.Equal(publishCallsBeforeRetry, harness.Notifier.PublishCalls);
    }

    [Fact]
    public async Task ConfirmedPublication_ProjectionFailureThenDifferentCombatStarted_NeverAdoptsDifferentCombat()
    {
        var harness = StartTestHarness.Create(investigatorDex: 95, opponentDex: 50);
        harness.Games.FailNextProjections = 1;
        var request = harness.NewRequest();

        var first = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        Assert.Equal(CombatStartError.RequestInProgress, first.Error);
        var originalCombatId = harness.CurrentState.Combat!.CombatId;

        var ended = await harness.RealCoordinator.EndCombatAsync(
            new EndCombatCommand(harness.RoomId, harness.HostPlayerId, harness.CurrentState.Revision, "gm_end"));
        Assert.True(ended.IsSuccess);
        var secondStart = await harness.RealCoordinator.StartCombatAsync(
            new StartCombatCommand(
                harness.RoomId,
                harness.HostPlayerId,
                harness.CurrentState.Revision,
                [harness.MemberCharacterId],
                harness.CatalogOpponents)
            {
                EncounterId = "test-encounter"
            });
        Assert.True(secondStart.IsSuccess);
        Assert.NotEqual(originalCombatId, harness.CurrentState.Combat!.CombatId);
        var latestRevision = harness.CurrentState.Revision;
        var publishCallsBeforeRetry = harness.Notifier.PublishCalls;

        var retry = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        Assert.False(retry.IsSuccess);
        Assert.Equal(CombatStartError.StaleGameRevision, retry.Error);
        Assert.Equal(latestRevision, retry.CurrentGameRevision);
        Assert.Equal(1, harness.StartCalls);
        Assert.Equal(publishCallsBeforeRetry, harness.Notifier.PublishCalls);
    }

    [Fact]
    public async Task InvalidBeginResult_MarksTerminalConsistencyFailure_AndTwoRetriesNeverMutateOrSucceed()
    {
        var harness = StartTestHarness.Create(investigatorDex: 50, opponentDex: 90);
        harness.NpcExecutor.ReturnMalformedBegin = true;
        var request = harness.NewRequest();

        var first = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        Assert.False(first.IsSuccess);
        Assert.Equal(CombatStartError.CombatConsistencyFailure, first.Error);
        Assert.Equal(1, harness.StartCalls);
        Assert.Equal(1, harness.NpcBeginCalls);
        // Prior committed Start state remains canonical (no rollback).
        Assert.Equal(2, harness.CurrentState.Revision);
        Assert.True(harness.CurrentState.Combat!.Active);
        Assert.Null(harness.CurrentState.Combat.PendingExchange);
        var publishCallsAfterFirst = harness.Notifier.PublishCalls;

        var second = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        var third = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);

        Assert.Equal(CombatStartError.CombatConsistencyFailure, second.Error);
        Assert.Equal(CombatStartError.CombatConsistencyFailure, third.Error);
        Assert.Equal(1, harness.StartCalls);
        Assert.Equal(1, harness.NpcBeginCalls);
        Assert.Equal(publishCallsAfterFirst, harness.Notifier.PublishCalls);
        Assert.Equal(2, harness.CurrentState.Revision);
    }

    [Fact]
    public async Task CommittedBeginPostCommitFailure_WithValidState_RecoversOnRetryWithoutSecondBegin()
    {
        var harness = StartTestHarness.Create(investigatorDex: 50, opponentDex: 90);
        harness.Notifier.FailOnRevision = 3;
        var request = harness.NewRequest();

        var first = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        Assert.Equal(CombatStartError.RequestInProgress, first.Error);
        Assert.Equal(1, harness.StartCalls);
        Assert.Equal(1, harness.NpcBeginCalls);
        Assert.Equal(3, harness.CurrentState.Revision);
        Assert.NotNull(harness.CurrentState.Combat!.PendingExchange);

        var second = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        Assert.True(second.IsSuccess);
        Assert.Equal(3, second.Snapshot!.Revision);
        Assert.Equal(1, harness.StartCalls);
        Assert.Equal(1, harness.NpcBeginCalls);
        Assert.Equal(3, harness.CurrentState.Revision);
        Assert.Equal("awaiting_response", second.Snapshot.Combat!.Pending!.Status);
    }

    [Fact]
    public async Task CommittedBeginPostCommitFailure_WithMalformedState_IsTerminalConsistencyFailureNotRetried()
    {
        var harness = StartTestHarness.Create(investigatorDex: 50, opponentDex: 90);
        harness.NpcExecutor.ThrowCommittedMalformedBegin = true;
        var request = harness.NewRequest();

        var first = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        Assert.Equal(CombatStartError.CombatConsistencyFailure, first.Error);
        Assert.Equal(1, harness.StartCalls);
        Assert.Equal(1, harness.NpcBeginCalls);
        var publishCalls = harness.Notifier.PublishCalls;

        var second = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        Assert.Equal(CombatStartError.CombatConsistencyFailure, second.Error);
        Assert.Equal(1, harness.StartCalls);
        Assert.Equal(1, harness.NpcBeginCalls);
        Assert.Equal(publishCalls, harness.Notifier.PublishCalls);
    }

    [Fact]
    public async Task RecoverablePreCommitContinuationFailure_EnforcesMaximumThreeAttempts()
    {
        var harness = StartTestHarness.Create(investigatorDex: 50, opponentDex: 90);
        harness.NpcExecutor.AlwaysThrowTransientPreCommit = true;
        var request = harness.NewRequest();

        var first = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        var second = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        var third = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        var fourth = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);

        Assert.Equal(CombatStartError.RequestInProgress, first.Error);
        Assert.Equal(CombatStartError.RequestInProgress, second.Error);
        Assert.Equal(CombatStartError.RequestInProgress, third.Error);
        Assert.Equal(CombatStartError.RequestInProgress, fourth.Error);
        Assert.Equal(1, harness.StartCalls);
        Assert.Equal(3, harness.NpcBeginCalls);
        Assert.Equal(2, harness.CurrentState.Revision);
    }

    [Fact]
    public async Task ExpiredUncertainCommittedOperation_NeverCallsStartAgain_AndConflictsOnChangedFingerprintOrHost()
    {
        var harness = StartTestHarness.Create(investigatorDex: 50, opponentDex: 90);
        harness.Notifier.FailOnRevision = 2;
        var request = harness.NewRequest();

        var first = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        Assert.Equal(CombatStartError.RequestInProgress, first.Error);
        Assert.Equal(1, harness.StartCalls);
        Assert.Equal(2, harness.CurrentState.Revision);

        harness.AdvanceClock(TimeSpan.FromMinutes(16));

        var expiredSame = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        Assert.Equal(CombatStartError.RequestRecoveryExpired, expiredSame.Error);

        var changedFingerprint = await harness.Coordinator.StartAsync(
            harness.RoomId,
            harness.HostPlayerId,
            request with { ExpectedGameRevision = 2 });
        Assert.Equal(CombatStartError.RequestIdConflict, changedFingerprint.Error);

        var changedUnknownEncounter = await harness.Coordinator.StartAsync(
            harness.RoomId,
            harness.HostPlayerId,
            request with { EncounterId = "unknown-encounter" });
        Assert.Equal(CombatStartError.RequestIdConflict, changedUnknownEncounter.Error);

        var differentHost = await harness.Coordinator.StartAsync(
            harness.RoomId,
            harness.MemberPlayerId,
            request);
        Assert.Equal(CombatStartError.RequestIdConflict, differentHost.Error);

        Assert.Equal(1, harness.StartCalls);
        Assert.Equal(2, harness.CurrentState.Revision);
    }

    [Fact]
    public async Task UnknownEncounterWithNewRequestId_IsNotFoundWithoutStart()
    {
        var harness = StartTestHarness.Create(investigatorDex: 95, opponentDex: 50);
        var request = harness.NewRequest() with { EncounterId = "unknown-encounter" };
        var first = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        Assert.Equal(CombatStartError.EncounterNotFound, first.Error);
        var retry = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        Assert.Equal(CombatStartError.EncounterNotFound, retry.Error);
        Assert.Equal(0, harness.StartCalls);
        Assert.Equal(1, harness.CurrentState.Revision);
    }

    [Fact]
    public async Task UntypedStartFailureBeforeCommit_ExactRetryMayStartOnce()
    {
        var harness = StartTestHarness.Create(investigatorDex: 95, opponentDex: 50);
        harness.StartProxy.FailNextBeforeCommit = true;
        var request = harness.NewRequest();
        var before = harness.CurrentState;
        var first = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        Assert.Equal(CombatStartError.RequestInProgress, first.Error);
        Assert.Same(before, harness.CurrentState);
        Assert.Equal(0, harness.Notifier.PublishCalls);
        var retry = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        Assert.True(retry.IsSuccess);
        Assert.Equal(2, harness.StartCalls);
        Assert.Equal(2, harness.CurrentState.Revision);
        Assert.Equal(1, harness.Notifier.PublishCalls);
    }

    [Fact]
    public async Task UntypedStartFailureAfterCommit_IsTerminalWithoutASecondCanonicalStart()
    {
        var harness = StartTestHarness.Create(investigatorDex: 95, opponentDex: 50);
        harness.StartProxy.FailNextAfterCommit = true;
        var request = harness.NewRequest();
        var first = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        Assert.Equal(CombatStartError.CombatConsistencyFailure, first.Error);
        var committed = harness.CurrentState;
        Assert.Equal(2, committed.Revision);
        var retry = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        Assert.Equal(CombatStartError.CombatConsistencyFailure, retry.Error);
        Assert.Same(committed, harness.CurrentState);
        Assert.Equal(1, harness.StartCalls);
        Assert.Equal(1, harness.Notifier.PublishCalls);
        Assert.Equal(0, harness.NpcBeginCalls);
    }

    [Fact]
    public async Task NoCommitStaleRevisionReplay_PreservesCurrentGameRevisionReadback()
    {
        var harness = StartTestHarness.Create(investigatorDex: 95, opponentDex: 50);
        var request = harness.NewRequest(expectedGameRevision: 99);

        var first = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);
        var second = await harness.Coordinator.StartAsync(harness.RoomId, harness.HostPlayerId, request);

        Assert.Equal(CombatStartError.StaleGameRevision, first.Error);
        Assert.Equal(1, first.CurrentGameRevision);
        Assert.Equal(CombatStartError.StaleGameRevision, second.Error);
        Assert.Equal(1, second.CurrentGameRevision);
        Assert.Equal(1, harness.StartCalls);
    }

    private sealed class StartTestHarness
    {
        private DateTimeOffset now;

        private StartTestHarness(
            Guid roomId,
            Guid hostPlayerId,
            Guid memberPlayerId,
            Guid memberCharacterId,
            InMemoryGameStateStore states,
            GameCoordinator realCoordinator,
            RecordingStartCoordinator startProxy,
            FaultInjectingNpcExecutor npcExecutor,
            FaultInjectingGamesProxy gamesProxy,
            FaultInjectingNotifier notifier,
            IReadOnlyList<OpponentDefinition> catalogOpponents,
            CombatEncounterStartCoordinator coordinator,
            DateTimeOffset startTime)
        {
            RoomId = roomId;
            HostPlayerId = hostPlayerId;
            MemberPlayerId = memberPlayerId;
            MemberCharacterId = memberCharacterId;
            States = states;
            RealCoordinator = realCoordinator;
            StartProxy = startProxy;
            NpcExecutor = npcExecutor;
            Games = gamesProxy;
            Notifier = notifier;
            CatalogOpponents = catalogOpponents;
            Coordinator = coordinator;
            now = startTime;
        }

        public Guid RoomId { get; }
        public Guid HostPlayerId { get; }
        public Guid MemberPlayerId { get; }
        public Guid MemberCharacterId { get; }
        public InMemoryGameStateStore States { get; }
        public GameCoordinator RealCoordinator { get; }
        public RecordingStartCoordinator StartProxy { get; }
        public FaultInjectingNpcExecutor NpcExecutor { get; }
        public FaultInjectingGamesProxy Games { get; }
        public FaultInjectingNotifier Notifier { get; }
        public IReadOnlyList<OpponentDefinition> CatalogOpponents { get; }
        public CombatEncounterStartCoordinator Coordinator { get; }

        public int StartCalls => StartProxy.StartCalls;
        public int NpcBeginCalls => NpcExecutor.BeginCalls;
        public MultiplayerGameState CurrentState => States.TryGet(RoomId, out var state) ? state! : throw new InvalidOperationException();

        public void AdvanceClock(TimeSpan delta) => now = now.Add(delta);

        public StartCombatRequest NewRequest(long expectedGameRevision = 1) => new(
            expectedGameRevision,
            Guid.NewGuid(),
            "test-encounter",
            [MemberCharacterId]);

        public static StartTestHarness Create(int investigatorDex, int opponentDex)
        {
            var startTime = new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
            var roomId = Guid.NewGuid();
            var hostPlayerId = Guid.NewGuid();
            var memberPlayerId = Guid.NewGuid();
            var rooms = new InMemoryRoomStore();
            rooms.TryAdd(new RoomSession(
                roomId,
                hostPlayerId,
                4,
                RoomStatus.Lobby,
                1,
                startTime,
                [
                    new RoomPlayer(hostPlayerId, "Host", true, true, true),
                    new RoomPlayer(memberPlayerId, "Member", false, true, true)
                ]));
            var states = new InMemoryGameStateStore();
            var notifier = new FaultInjectingNotifier(states);
            var realCoordinator = new GameCoordinator(
                rooms,
                states,
                new SecureDiceRoller(),
                new CocCheckResolutionEngine(),
                new CocHpDamageEngine(),
                new CocHealthStabilizationEngine(),
                notifier);

            var init = realCoordinator.InitializeAsync(new InitializeGameCommand(
                roomId,
                hostPlayerId,
                [
                    new InitializeCharacterCommand(
                        memberPlayerId,
                        "Member Investigator",
                        new Dictionary<string, int>
                        {
                            ["spotHidden"] = 60,
                            ["dex"] = investigatorDex,
                            ["fighting_brawl"] = 50,
                            ["dodge"] = 35,
                            ["str"] = 55,
                            ["siz"] = 55
                        },
                        new CharacterHealthSetup(12, 12, 60))
                ])).GetAwaiter().GetResult();
            Assert.True(init.IsSuccess);
            var memberCharacterId = init.Value!.Characters.Single().CharacterId;

            var opponent = new OpponentDefinition(
                "Cultist",
                opponentDex,
                45,
                35,
                [CombatResponse.Dodge, CombatResponse.FightBack],
                1,
                CombatResponse.Dodge,
                50,
                50,
                10,
                10,
                0,
                new CombatWeaponProfile("knife", "Knife", new DiceExpression("1d4", 1, 4, 0), false, "melee_non_impaling"));
            var catalog = new CombatEncounterCatalog([new CombatEncounterDefinition("test-encounter", "Test Encounter", [opponent])]);
            var startProxy = new RecordingStartCoordinator(realCoordinator);
            var npcExecutor = new FaultInjectingNpcExecutor(realCoordinator, states);
            var continuation = new CombatContinuationCoordinator(npcExecutor, new NpcCombatTurnDriver());
            var gamesProxy = new FaultInjectingGamesProxy(realCoordinator);
            var store = new CombatStartOperationStore();
            StartTestHarness? harness = null;
            var coordinator = new CombatEncounterStartCoordinator(
                catalog,
                startProxy,
                continuation,
                gamesProxy,
                notifier,
                states,
                store,
                rooms,
                () => harness!.now);
            harness = new StartTestHarness(
                roomId,
                hostPlayerId,
                memberPlayerId,
                memberCharacterId,
                states,
                realCoordinator,
                startProxy,
                npcExecutor,
                gamesProxy,
                notifier,
                [opponent],
                coordinator,
                startTime);
            return harness;
        }
    }

    private sealed class RecordingStartCoordinator(IInternalCombatResolutionCoordinator inner) : IInternalCombatResolutionCoordinator
    {
        public int StartCalls { get; private set; }
        public bool FailNextBeforeCommit { get; set; }
        public bool FailNextAfterCommit { get; set; }

        public async Task<GameResult<StartCombatResult>> StartCombatAsync(StartCombatCommand command)
        {
            StartCalls++;
            if (FailNextBeforeCommit)
            {
                FailNextBeforeCommit = false;
                throw new InvalidOperationException("Injected untyped pre-commit Start failure.");
            }

            var result = await inner.StartCombatAsync(command);
            if (FailNextAfterCommit)
            {
                FailNextAfterCommit = false;
                Assert.True(result.IsSuccess);
                throw new InvalidOperationException("Injected untyped post-commit Start failure.");
            }

            return result;
        }

        public Task<GameResult<BeginOpposedExchangeResult>> BeginOpposedExchangeAsync(BeginOpposedExchangeCommand command) =>
            inner.BeginOpposedExchangeAsync(command);

        public Task<GameResult<ResolvePendingExchangeResult>> ResolvePendingExchangeAsync(ResolvePendingExchangeCommand command) =>
            inner.ResolvePendingExchangeAsync(command);

        public Task<GameResult<ResolveCombatDamageResult>> ResolveCombatDamageAsync(ResolveCombatDamageCommand command) =>
            inner.ResolveCombatDamageAsync(command);

        public Task<GameResult<PassCombatTurnResult>> PassCombatTurnAsync(PassCombatTurnCommand command) =>
            inner.PassCombatTurnAsync(command);

        public Task<GameResult<EndCombatResult>> EndCombatAsync(EndCombatCommand command) =>
            inner.EndCombatAsync(command);
    }

    private sealed class FaultInjectingNpcExecutor(
        IInternalNpcCombatTurnExecutor inner,
        IGameStateStore states) : IInternalNpcCombatTurnExecutor
    {
        public int BeginCalls { get; private set; }
        public bool ReturnMalformedBegin { get; set; }
        public bool ThrowCommittedMalformedBegin { get; set; }
        public bool AlwaysThrowTransientPreCommit { get; set; }

        public Task<GameResult<BeginOpposedExchangeResult>> BeginNpcOpposedExchangeAsync(BeginNpcOpposedExchangeCommand command)
        {
            BeginCalls++;
            if (AlwaysThrowTransientPreCommit)
            {
                throw new InvalidOperationException("Transient pre-commit Begin failure.");
            }

            if (ReturnMalformedBegin || ThrowCommittedMalformedBegin)
            {
                states.TryGet(command.RoomId, out var current);
                var malformed = new MultiplayerGameState(
                    current!.RoomId,
                    current.Revision + 1,
                    current.Status,
                    current.CreatedAt,
                    current.Characters,
                    current.LastCheck,
                    current.Combat! with { PendingExchange = null });
                if (ThrowCommittedMalformedBegin)
                {
                    throw new CommittedCombatTransitionException(malformed, new InvalidOperationException("Publish failed."));
                }

                return Task.FromResult(GameResult<BeginOpposedExchangeResult>.Success(new BeginOpposedExchangeResult(malformed)));
            }

            return inner.BeginNpcOpposedExchangeAsync(command);
        }

        public Task<GameResult<PassCombatTurnResult>> PassNpcCombatTurnAsync(PassNpcCombatTurnCommand command) =>
            inner.PassNpcCombatTurnAsync(command);
    }

    private sealed class FaultInjectingGamesProxy(IGameCoordinator inner) : IGameCoordinator
    {
        public int FailNextProjections { get; set; }
        public int ProjectionCalls { get; private set; }

        public Task<GameResult<MultiplayerGameState>> InitializeAsync(InitializeGameCommand command) => inner.InitializeAsync(command);

        public Task<GameResult<GameSnapshot>> GetProjectionAsync(Guid roomId, Guid viewerPlayerId)
        {
            ProjectionCalls++;
            if (FailNextProjections > 0)
            {
                FailNextProjections--;
                throw new InvalidOperationException("Transient projection failure.");
            }

            return inner.GetProjectionAsync(roomId, viewerPlayerId);
        }

        public Task<GameResult<CharacterState>> GetCharacterForOwnerAsync(Guid roomId, Guid characterId, Guid playerId) =>
            inner.GetCharacterForOwnerAsync(roomId, characterId, playerId);

        public Task<GameResult<GameCheckResult>> ResolveCheckAsync(ResolveCheckCommand command) => inner.ResolveCheckAsync(command);

        public Task<GameResult<HpDamageResult>> ApplyDamageAsync(ApplyDamageCommand command) => inner.ApplyDamageAsync(command);

        public Task<GameResult<HealthStabilizationResult>> ResolveDyingRoundAsync(ResolveDyingRoundCommand command) => inner.ResolveDyingRoundAsync(command);

        public Task<GameResult<HealthStabilizationResult>> ResolveFirstAidAsync(ResolveFirstAidCommand command) => inner.ResolveFirstAidAsync(command);

        public Task<bool> RemoveAsync(Guid roomId) => inner.RemoveAsync(roomId);
    }

    private sealed class FaultInjectingNotifier(IGameStateStore states) : IGameRealtimeNotifier
    {
        public long? FailOnRevision { get; set; }
        public int PublishCalls { get; private set; }
        private bool failed;

        public Task PublishGameSnapshotAsync(Guid roomId)
        {
            PublishCalls++;
            if (!failed && FailOnRevision is not null && states.TryGet(roomId, out var state) && state?.Revision == FailOnRevision)
            {
                failed = true;
                throw new InvalidOperationException("Injected post-commit publish failure.");
            }

            return Task.CompletedTask;
        }

        public Task PublishCheckResolvedAsync(Guid roomId, CheckResolvedEvent message) => Task.CompletedTask;

        public Task SendGameSnapshotAsync(string connectionId, Guid roomId, Guid playerId) => Task.CompletedTask;
    }
}
