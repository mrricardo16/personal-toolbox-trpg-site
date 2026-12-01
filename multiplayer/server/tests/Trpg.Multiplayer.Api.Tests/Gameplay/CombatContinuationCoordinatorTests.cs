using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Rooms;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Gameplay;

public sealed class CombatContinuationCoordinatorTests
{
    [Fact]
    public async Task Concurrent_SameEntryRevisionCommitsOnlyOneCanonicalBeginWithoutLoserRefreshOrRetry()
    {
        var entry = CreateState(active: true, currentParticipantId: "opponent:0");
        var rooms = new InMemoryRoomStore();
        Assert.True(rooms.TryAdd(new RoomSession(entry.RoomId, entry.Characters[0].OwnerPlayerId,
            2, RoomStatus.Lobby, 1, entry.CreatedAt)));
        var store = new CountingStateStore();
        Assert.True(store.TryAdd(entry));
        var canonical = new GameCoordinator(rooms, store);
        var executor = new CompetingNpcExecutor(canonical);
        var continuation = new CombatContinuationCoordinator(executor, new NpcCombatTurnDriver());

        var first = CaptureAsync();
        var second = CaptureAsync();
        var outcomes = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        var winner = Assert.Single(outcomes, outcome => outcome.Outcome is not null).Outcome!;
        Assert.IsType<NpcCombatContinuationInvariantException>(Assert.Single(outcomes, outcome => outcome.Error is not null).Error);
        Assert.Equal(CombatContinuationStatus.WaitingForPlayerResponse, winner.Status);
        Assert.Equal(1, winner.AutomaticActions);
        Assert.Equal(entry.Revision + 1, winner.State.Revision);
        Assert.Equal(2, executor.Commands.Count);
        Assert.All(executor.Commands, command => Assert.Equal(entry.Revision, command.ExpectedGameRevision));
        Assert.Single(executor.Results, result => result.IsSuccess);
        Assert.Equal(GameErrorCode.StateConflict, Assert.Single(executor.Results, result => !result.IsSuccess).Error!.Code);
        Assert.Equal(2, store.Reads);
        var replacement = Assert.Single(store.Replacements);
        Assert.Same(winner.State, replacement);
        Assert.True(store.TryGet(entry.RoomId, out var retained));
        Assert.Same(winner.State, retained);
        Assert.False(string.IsNullOrWhiteSpace(retained!.Combat!.PendingExchange!.ExchangeId));
        Assert.Same(replacement.Combat!.PendingExchange, retained.Combat.PendingExchange);
        Assert.Empty(retained.Combat.History);
        Assert.Empty(retained.Combat.ResponseCounts);
        Assert.Equal(0, executor.PassCalls);

        async Task<(CombatContinuationOutcome? Outcome, Exception? Error)> CaptureAsync()
        {
            try { return (await continuation.ContinueAsync(entry), null); }
            catch (NpcCombatContinuationInvariantException exception) { return (null, exception); }
        }
    }

    [Fact]
    public async Task Partial_ExhaustedCapturedActionBoundRejectsBeforeTheNextExecutorAction()
    {
        // Valid Begin always creates pending, so normal execution stops after one action.
        // A test-only collection supplies a zero entry budget, then a valid structure;
        // this isolates the defensive bound without inventing an NPC Pass/loop path.
        var session = CreateSession(active: true, currentParticipantId: "opponent:0");
        var order = new ZeroBudgetOrder(session.Order);
        var entry = CreateState(active: true, currentParticipantId: "opponent:0",
            combat: session with { Order = order });
        var executor = new RecordingNpcExecutor();
        var continuation = new CombatContinuationCoordinator(executor, new NpcCombatTurnDriver());

        var failure = await Assert.ThrowsAsync<NpcCombatContinuationInvariantException>(() => continuation.ContinueAsync(entry));

        Assert.Contains("canonical action bound", failure.Message);
        Assert.True(order.CountReads > 1);
        Assert.Empty(executor.BeginCommands);
        Assert.Equal(0, executor.PassCalls);
    }

    [Theory]
    [InlineData("inactive")]
    [InlineData("human")]
    [InlineData("malformed-pending")]
    public async Task Partial_PendingDamageTakesPriorityOverEveryStopWithoutExecutorAction(string stop)
    {
        var session = CreateSession(active: stop != "inactive",
            currentParticipantId: stop == "human" ? "character:human" : "opponent:0",
            pendingDamage: true,
            pending: stop == "malformed-pending"
                ? PendingExchange("opponent:0", "character:human", 0) with { ExchangeId = "" }
                : null);
        var state = CreateState(active: true, currentParticipantId: "opponent:0", combat: session);
        var executor = new RecordingNpcExecutor();
        var continuation = new CombatContinuationCoordinator(executor, new NpcCombatTurnDriver());

        var failure = await Assert.ThrowsAsync<NpcCombatContinuationInvariantException>(() => continuation.ContinueAsync(state));

        Assert.Contains("combat damage is pending", failure.Message);
        Assert.Empty(executor.BeginCommands);
        Assert.Equal(0, executor.PassCalls);
    }

    [Fact]
    public async Task ContinueAsync_InactiveCombatReturnsEndedWithoutExecutorCall()
    {
        var state = CreateState(active: false, currentParticipantId: "character:human");
        var executor = new RecordingNpcExecutor();
        var coordinator = new CombatContinuationCoordinator(executor, new NpcCombatTurnDriver());

        var outcome = await coordinator.ContinueAsync(state);

        Assert.Equal(CombatContinuationStatus.CombatEnded, outcome.Status);
        Assert.Same(state, outcome.State);
        Assert.Equal(0, outcome.AutomaticActions);
        Assert.Empty(executor.BeginCommands);
    }

    [Fact]
    public async Task ContinueAsync_ValidatedHumanCurrentStopsWithoutExecutorCall()
    {
        var state = CreateState(active: true, currentParticipantId: "character:human");
        var executor = new RecordingNpcExecutor();
        var coordinator = new CombatContinuationCoordinator(executor, new NpcCombatTurnDriver());

        var outcome = await coordinator.ContinueAsync(state);

        Assert.Equal(CombatContinuationStatus.NoChange, outcome.Status);
        Assert.Same(state, outcome.State);
        Assert.Empty(executor.BeginCommands);
    }

    [Fact]
    public async Task ContinueAsync_ValidatedPendingExchangeStopsAtHumanResponse()
    {
        var state = CreateState(
            active: true,
            currentParticipantId: "opponent:0",
            pending: PendingExchange("opponent:0", "character:human", stateRevision: 1));
        var executor = new RecordingNpcExecutor();
        var coordinator = new CombatContinuationCoordinator(executor, new NpcCombatTurnDriver());

        var outcome = await coordinator.ContinueAsync(state);

        Assert.Equal(CombatContinuationStatus.WaitingForPlayerResponse, outcome.Status);
        Assert.Same(state, outcome.State);
        Assert.Empty(executor.BeginCommands);
    }

    [Fact]
    public async Task ContinueAsync_RejectsInvestigatorOnOpponentSideBeforePendingStop()
    {
        var attacker = Investigator("character:attacker") with
        {
            CharacterId = Guid.NewGuid(),
            OwnerPlayerId = Guid.NewGuid()
        };
        var defender = Investigator("character:human") with { Side = "opponent" };
        var original = CreateState(active: true, currentParticipantId: "character:human");
        var session = original.Combat! with
        {
            TurnIndex = 0,
            Order = [attacker.ParticipantId, defender.ParticipantId],
            Participants = [attacker, defender],
            PendingExchange = PendingExchange(attacker.ParticipantId.Value, defender.ParticipantId.Value, stateRevision: 5)
        };
        var state = new MultiplayerGameState(
            original.RoomId, 7, original.Status, original.CreatedAt,
            [.. original.Characters, new CharacterState(
                attacker.CharacterId!.Value,
                attacker.OwnerPlayerId!.Value,
                "Attacker",
                new Dictionary<string, int>(),
                original.Characters[0].Health)],
            combat: session);
        var executor = new RecordingNpcExecutor();
        var coordinator = new CombatContinuationCoordinator(executor, new NpcCombatTurnDriver());

        var failure = await Assert.ThrowsAsync<NpcCombatContinuationInvariantException>(
            () => coordinator.ContinueAsync(state));

        Assert.Contains("invalid investigator shape", failure.Message);
        Assert.Empty(executor.BeginCommands);
        Assert.Equal(0, executor.PassCalls);
    }

    [Theory]
    [InlineData("exchange")]
    [InlineData("round")]
    [InlineData("turn")]
    [InlineData("attacker")]
    [InlineData("defender")]
    [InlineData("owner")]
    [InlineData("responses")]
    [InlineData("count")]
    public async Task ContinueAsync_InvalidPendingExchangeFailsBeforeAnyExecutorCall(string invalidField)
    {
        var pending = PendingExchange("opponent:0", "character:human", stateRevision: 1);
        pending = invalidField switch
        {
            "exchange" => pending with { ExchangeId = " " },
            "round" => pending with { Round = 2 },
            "turn" => pending with { TurnIndex = 1 },
            "attacker" => pending with { AttackerParticipantId = pending.DefenderParticipantId },
            "defender" => pending with { DefenderParticipantId = pending.AttackerParticipantId },
            "owner" => pending with { DefenderOwnerPlayerId = Guid.NewGuid() },
            "responses" => pending with { AvailableResponses = [CombatResponse.FightBack] },
            "count" => pending with { ResponseCountBefore = 1 },
            _ => throw new ArgumentOutOfRangeException(nameof(invalidField))
        };
        var state = CreateState(active: true, currentParticipantId: "opponent:0", pending: pending);
        var executor = new RecordingNpcExecutor();
        var coordinator = new CombatContinuationCoordinator(executor, new NpcCombatTurnDriver());

        await Assert.ThrowsAsync<NpcCombatContinuationInvariantException>(() => coordinator.ContinueAsync(state));

        Assert.Empty(executor.BeginCommands);
        Assert.Equal(0, executor.PassCalls);
    }

    [Fact]
    public async Task ContinueAsync_PendingDamageFailsClosedBeforeExecutorCall()
    {
        var state = CreateState(
            active: true,
            currentParticipantId: "opponent:0",
            combat: CreateSession(
                active: true,
                currentParticipantId: "opponent:0",
                pending: PendingExchange("opponent:0", "character:human", stateRevision: 0) with { ExchangeId = "" },
                pendingDamage: true));
        var executor = new RecordingNpcExecutor();
        var coordinator = new CombatContinuationCoordinator(executor, new NpcCombatTurnDriver());

        var exception = await Assert.ThrowsAsync<NpcCombatContinuationInvariantException>(
            () => coordinator.ContinueAsync(state));

        Assert.Contains("combat damage is pending", exception.Message);
        Assert.Empty(executor.BeginCommands);
        Assert.Equal(0, executor.PassCalls);
    }

    [Fact]
    public async Task ContinueAsync_NpcBeginUsesExactEntryAndReturnedStateThenStopsAtHumanPending()
    {
        var state = CreateState(active: true, currentParticipantId: "opponent:0");
        var returned = CreateState(
            active: true,
            currentParticipantId: "opponent:0",
            revision: state.Revision + 1,
            roomId: state.RoomId,
            combatId: state.Combat!.CombatId,
            combat: CreateSession(
                active: true,
                currentParticipantId: "opponent:0",
                pending: PendingExchange("opponent:0", "character:human", state.Revision),
                combatId: state.Combat.CombatId));
        var executor = new RecordingNpcExecutor
        {
            BeginResult = GameResult<BeginOpposedExchangeResult>.Success(
                new BeginOpposedExchangeResult(returned))
        };
        var coordinator = new CombatContinuationCoordinator(executor, new NpcCombatTurnDriver());

        var outcome = await coordinator.ContinueAsync(state);

        Assert.Equal(CombatContinuationStatus.WaitingForPlayerResponse, outcome.Status);
        Assert.Same(returned, outcome.State);
        Assert.Equal(1, outcome.AutomaticActions);
        var command = Assert.Single(executor.BeginCommands);
        Assert.Equal(state.RoomId, command.RoomId);
        Assert.Equal(state.Revision, command.ExpectedGameRevision);
        Assert.Equal("opponent:0", command.NpcParticipantId);
        Assert.Equal("character:human", command.TargetParticipantId);
    }

    [Fact]
    public async Task ContinueAsync_NpcBeginRequiresTheExactPreviousRevision()
    {
        var state = CreateState(active: true, currentParticipantId: "opponent:0", revision: 2);
        var returned = CreateState(active: true, currentParticipantId: "opponent:0", revision: 3,
            roomId: state.RoomId, combatId: state.Combat!.CombatId,
            pending: PendingExchange("opponent:0", "character:human", stateRevision: 1));
        var executor = new RecordingNpcExecutor
        {
            BeginResult = GameResult<BeginOpposedExchangeResult>.Success(new BeginOpposedExchangeResult(returned))
        };
        var coordinator = new CombatContinuationCoordinator(executor, new NpcCombatTurnDriver());

        await Assert.ThrowsAsync<NpcCombatContinuationInvariantException>(() => coordinator.ContinueAsync(state));

        Assert.Single(executor.BeginCommands);
        Assert.Equal(0, executor.PassCalls);
    }

    [Fact]
    public async Task ContinueAsync_InvalidBeginPostconditionFailsBeforeSecondAction()
    {
        var state = CreateState(active: true, currentParticipantId: "opponent:0");
        var invalidReturned = CreateState(
            active: true,
            currentParticipantId: "opponent:0",
            revision: state.Revision + 2,
            roomId: state.RoomId,
            combatId: state.Combat!.CombatId,
            combat: CreateSession(
                active: true,
                currentParticipantId: "opponent:0",
                combatId: state.Combat.CombatId));
        var executor = new RecordingNpcExecutor
        {
            BeginResult = GameResult<BeginOpposedExchangeResult>.Success(
                new BeginOpposedExchangeResult(invalidReturned))
        };
        var coordinator = new CombatContinuationCoordinator(executor, new NpcCombatTurnDriver());

        await Assert.ThrowsAsync<NpcCombatContinuationInvariantException>(
            () => coordinator.ContinueAsync(state));

        Assert.Single(executor.BeginCommands);
    }

    [Fact]
    public async Task ContinueAsync_InvalidReturnedTurnIndexUsesDedicatedInvariant()
    {
        var state = CreateState(active: true, currentParticipantId: "opponent:0");
        var invalidReturned = CreateState(
            active: true,
            currentParticipantId: "opponent:0",
            revision: state.Revision + 1,
            roomId: state.RoomId,
            combatId: state.Combat!.CombatId,
            combat: CreateSession(
                active: true,
                currentParticipantId: "opponent:0",
                pending: PendingExchange("opponent:0", "character:human", state.Revision),
                combatId: state.Combat.CombatId) with
            { Order = [] });
        var executor = new RecordingNpcExecutor
        {
            BeginResult = GameResult<BeginOpposedExchangeResult>.Success(
                new BeginOpposedExchangeResult(invalidReturned))
        };
        var coordinator = new CombatContinuationCoordinator(executor, new NpcCombatTurnDriver());

        await Assert.ThrowsAsync<NpcCombatContinuationInvariantException>(
            () => coordinator.ContinueAsync(state));
    }

    [Fact]
    public void Contract_HasExactlyTwoApprovedDependencies()
    {
        var constructor = Assert.Single(typeof(CombatContinuationCoordinator).GetConstructors());
        Assert.Equal(
            [typeof(IInternalNpcCombatTurnExecutor), typeof(NpcCombatTurnDriver)],
            constructor.GetParameters().Select(parameter => parameter.ParameterType).ToArray());
    }

    [Fact]
    public async Task ContinueAsync_DoesNotInvokeCheckpointWhenReturnedBeginStateViolatesInvariants()
    {
        var entry = CreateState(active: true, currentParticipantId: "opponent:0", revision: 2);
        var malformed = CreateState(
            active: true,
            currentParticipantId: "opponent:0",
            pending: null,
            revision: 3,
            roomId: entry.RoomId,
            combatId: entry.Combat!.CombatId);
        var executor = new RecordingNpcExecutor
        {
            BeginResult = GameResult<BeginOpposedExchangeResult>.Success(new BeginOpposedExchangeResult(malformed))
        };
        var coordinator = new CombatContinuationCoordinator(executor, new NpcCombatTurnDriver());
        var checkpointCalls = 0;

        await Assert.ThrowsAsync<NpcCombatContinuationInvariantException>(() =>
            coordinator.ContinueAsync(entry, _ =>
            {
                checkpointCalls++;
                return Task.CompletedTask;
            }));

        Assert.Equal(0, checkpointCalls);
    }

    [Fact]
    public async Task ContinueAsync_ValidatesCommittedTransitionExceptionStateBeforePropagatingAndSkipsCheckpoint()
    {
        var entry = CreateState(active: true, currentParticipantId: "opponent:0", revision: 2);
        var validCommitted = CreateState(
            active: true,
            currentParticipantId: "opponent:0",
            pending: PendingExchange("opponent:0", "character:human", entry.Revision),
            revision: 3,
            roomId: entry.RoomId,
            combatId: entry.Combat!.CombatId);
        var validExecutor = new ThrowingCommittedNpcExecutor(validCommitted);
        var validCoordinator = new CombatContinuationCoordinator(validExecutor, new NpcCombatTurnDriver());
        var validCheckpoints = 0;

        var thrown = await Assert.ThrowsAsync<CommittedCombatTransitionException>(() =>
            validCoordinator.ContinueAsync(entry, _ =>
            {
                validCheckpoints++;
                return Task.CompletedTask;
            }));

        Assert.Same(validCommitted, thrown.State);
        Assert.Equal(0, validCheckpoints);

        var malformedCommitted = CreateState(
            active: true,
            currentParticipantId: "opponent:0",
            pending: null,
            revision: 3,
            roomId: entry.RoomId,
            combatId: entry.Combat.CombatId);
        var malformedExecutor = new ThrowingCommittedNpcExecutor(malformedCommitted);
        var malformedCoordinator = new CombatContinuationCoordinator(malformedExecutor, new NpcCombatTurnDriver());
        var malformedCheckpoints = 0;

        await Assert.ThrowsAsync<NpcCombatContinuationInvariantException>(() =>
            malformedCoordinator.ContinueAsync(entry, _ =>
            {
                malformedCheckpoints++;
                return Task.CompletedTask;
            }));

        Assert.Equal(0, malformedCheckpoints);
    }

    private static MultiplayerGameState CreateState(
        bool active,
        string currentParticipantId,
        PendingCombatExchange? pending = null,
        long revision = 1,
        Guid? roomId = null,
        Guid? combatId = null,
        CombatSession? combat = null)
    {
        return new MultiplayerGameState(
            roomId ?? Guid.NewGuid(),
            revision,
            MultiplayerGameStatus.Active,
            DateTimeOffset.UtcNow,
            [new CharacterState(
                Guid.Parse("00000000-0000-0000-0000-000000000001"),
                Guid.Parse("00000000-0000-0000-0000-000000000002"),
                "Human",
                new Dictionary<string, int>(),
                new CharacterHealthState(10, 10, 50, false, false, false, false, [], null))],
            combat: combat ?? CreateSession(active, currentParticipantId, pending: pending, combatId: combatId));
    }

    private static CombatSession CreateSession(
        bool active,
        string currentParticipantId,
        PendingCombatExchange? pending = null,
        bool pendingDamage = false,
        int? turnIndex = null,
        Guid? combatId = null)
    {
        var human = Investigator("character:human");
        var npc = Npc("opponent:0");
        var damage = pendingDamage
            ? new Dictionary<string, DamageDispositionState>
            {
                ["exchange:damage"] = new(
                    new DamageDispositionData(
                        "exchange:damage",
                        new CombatParticipantId("opponent:0"),
                        new CombatParticipantId("character:human"),
                        CombatDamageMode.Regular,
                        1),
                    DamageDispositionStatus.Pending,
                    null)
            }
            : new Dictionary<string, DamageDispositionState>();
        return new CombatSession(
            combatId ?? Guid.NewGuid(),
            active,
            1,
            turnIndex ?? (currentParticipantId == "opponent:0" ? 0 : 1),
            [npc.ParticipantId, human.ParticipantId],
            [npc, human],
            new Dictionary<string, int>(),
            new Dictionary<string, int>(),
            pending,
            null,
            [],
            damage,
            new Dictionary<Guid, DyingScheduleState>(),
            DateTimeOffset.UtcNow,
            null,
            null);
    }

    private static PendingCombatExchange PendingExchange(
        string attackerId,
        string defenderId,
        long stateRevision) => new(
        "exchange:pending",
        1,
        0,
        new CombatParticipantId(attackerId),
        new CombatParticipantId(defenderId),
        Guid.Parse("00000000-0000-0000-0000-000000000002"),
        [CombatResponse.Dodge],
        0,
        stateRevision,
        DateTimeOffset.UtcNow);

    private static CombatParticipantState Npc(string participantId) => new(
        new CombatParticipantId(participantId),
        null,
        null,
        "NPC",
        "opponent",
        "opponent",
        80,
        50,
        40,
        [],
        0,
        true,
        new CombatDamageProfile(
            60,
            50,
            new DamageBonusProfile(110, DamageBonusKind.Flat, 0, 0, 0, "+0", 0),
            new CombatWeaponProfile("unarmed", "Unarmed", new DiceExpression("1d3", 1, 3, 0), true, "melee_non_impaling"),
            0),
        new OpponentVitalityState(10, 10),
        null);

    private static CombatParticipantState Investigator(string participantId) => new(
        new CombatParticipantId(participantId),
        Guid.Parse("00000000-0000-0000-0000-000000000001"),
        Guid.Parse("00000000-0000-0000-0000-000000000002"),
        "Human",
        "investigator",
        "investigator",
        60,
        50,
        40,
        [CombatResponse.Dodge],
        1,
        true,
        new CombatDamageProfile(
            60,
            50,
            new DamageBonusProfile(110, DamageBonusKind.Flat, 0, 0, 0, "+0", 0),
            new CombatWeaponProfile("unarmed", "Unarmed", new DiceExpression("1d3", 1, 3, 0), true, "melee_non_impaling"),
            0),
        null,
        null);

    private sealed class RecordingNpcExecutor : IInternalNpcCombatTurnExecutor
    {
        internal List<BeginNpcOpposedExchangeCommand> BeginCommands { get; } = [];
        internal int PassCalls { get; private set; }

        internal GameResult<BeginOpposedExchangeResult> BeginResult { get; init; } =
            GameResult<BeginOpposedExchangeResult>.Failure(GameErrorCode.InvalidCombat);

        public Task<GameResult<BeginOpposedExchangeResult>> BeginNpcOpposedExchangeAsync(BeginNpcOpposedExchangeCommand command)
        {
            BeginCommands.Add(command);
            return Task.FromResult(BeginResult);
        }

        public Task<GameResult<PassCombatTurnResult>> PassNpcCombatTurnAsync(PassNpcCombatTurnCommand command)
        {
            PassCalls++;
            return Task.FromResult(GameResult<PassCombatTurnResult>.Failure(GameErrorCode.InvalidCombat));
        }
    }

    private sealed class ZeroBudgetOrder(IReadOnlyList<CombatParticipantId> inner) : IReadOnlyList<CombatParticipantId>
    {
        internal int CountReads { get; private set; }
        public int Count => ++CountReads == 1 ? 0 : inner.Count;
        public CombatParticipantId this[int index] => inner[index];
        public IEnumerator<CombatParticipantId> GetEnumerator() => inner.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class CountingStateStore : IGameStateStore
    {
        private readonly InMemoryGameStateStore inner = new();
        internal int Reads { get; private set; }
        internal List<MultiplayerGameState> Replacements { get; } = [];
        public bool TryAdd(MultiplayerGameState state) => inner.TryAdd(state);
        public bool TryGet(Guid roomId, out MultiplayerGameState? state)
        {
            Reads++;
            return inner.TryGet(roomId, out state);
        }
        public bool TryReplace(MultiplayerGameState expectedState, MultiplayerGameState replacementState)
        {
            Replacements.Add(replacementState);
            return inner.TryReplace(expectedState, replacementState);
        }
        public bool TryRemove(Guid roomId, out MultiplayerGameState? state) => inner.TryRemove(roomId, out state);
        public bool Exists(Guid roomId) => inner.Exists(roomId);
    }

    private sealed class CompetingNpcExecutor(IInternalNpcCombatTurnExecutor inner) : IInternalNpcCombatTurnExecutor
    {
        private readonly TaskCompletionSource bothEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal System.Collections.Concurrent.ConcurrentQueue<BeginNpcOpposedExchangeCommand> Commands { get; } = new();
        internal System.Collections.Concurrent.ConcurrentQueue<GameResult<BeginOpposedExchangeResult>> Results { get; } = new();
        internal int PassCalls { get; private set; }

        public async Task<GameResult<BeginOpposedExchangeResult>> BeginNpcOpposedExchangeAsync(BeginNpcOpposedExchangeCommand command)
        {
            Commands.Enqueue(command);
            if (Commands.Count == 2) bothEntered.TrySetResult();
            await bothEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var result = await inner.BeginNpcOpposedExchangeAsync(command);
            Results.Enqueue(result);
            return result;
        }

        public Task<GameResult<PassCombatTurnResult>> PassNpcCombatTurnAsync(PassNpcCombatTurnCommand command)
        {
            PassCalls++;
            throw new InvalidOperationException("Continuation must not invent an NPC Pass chain.");
        }
    }

    private sealed class ThrowingCommittedNpcExecutor(MultiplayerGameState committedState) : IInternalNpcCombatTurnExecutor
    {
        public Task<GameResult<BeginOpposedExchangeResult>> BeginNpcOpposedExchangeAsync(BeginNpcOpposedExchangeCommand command) =>
            throw new CommittedCombatTransitionException(committedState, new InvalidOperationException("Injected post-commit publish failure."));

        public Task<GameResult<PassCombatTurnResult>> PassNpcCombatTurnAsync(PassNpcCombatTurnCommand command) =>
            throw new NotSupportedException();
    }
}
