using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Realtime;
using Trpg.Multiplayer.Api.Rooms;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Gameplay;

public sealed class InvestigationTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Search_HardSuccess_CommitsOneRevisionOneRollExactSourceCheckAndPreservesLastCheck()
    {
        var fixture = await CreateTwoInvestigatorFixtureAsync([25]);

        var result = await ((IInternalInvestigationCoordinator)fixture.Coordinator).SearchAsync(
            new InvestigationSearchCommand(
                fixture.Room.RoomId,
                fixture.MemberAId,
                1,
                fixture.CharAId,
                "search-desk"));

        Assert.True(result.IsSuccess);
        Assert.Equal(1, fixture.DiceRoller.PercentileCalls);
        Assert.True(fixture.GameStore.TryGet(fixture.Room.RoomId, out var canonical));
        Assert.Equal(2, canonical!.Revision);
        Assert.Null(canonical.LastCheck);
        var attempt = Assert.Single(canonical.Investigation.Attempts);
        Assert.Equal(fixture.MemberAId, attempt.PlayerId);
        Assert.Equal(fixture.CharAId, attempt.CharacterId);
        Assert.Equal("search-desk", attempt.ActionId);
        Assert.Equal(2, attempt.GameRevision);
        Assert.True(attempt.Check.Passed);
        Assert.Equal("hard", attempt.Check.SuccessLevel);
        Assert.Equal(25, attempt.Check.Roll);
        Assert.NotNull(attempt.DiscoveredClue);
        Assert.Equal("shipping-note", attempt.DiscoveredClue!.ClueId);
        Assert.Equal(attempt.Check.CheckId, attempt.DiscoveredClue.SourceCheckId);

        var ownerSnapshot = Assert.IsType<GameSnapshot>(result.Snapshot);
        Assert.Equal(2, ownerSnapshot.Revision);
        Assert.Null(ownerSnapshot.LastCheck);
        Assert.NotNull(ownerSnapshot.Investigation);
        Assert.Equal("warehouse-office", ownerSnapshot.Investigation!.SceneId);
        Assert.Empty(ownerSnapshot.Investigation.AvailableActions);
        Assert.NotNull(ownerSnapshot.Investigation.LastAttempt);
        Assert.Equal(attempt.Check.CheckId, ownerSnapshot.Investigation.LastAttempt!.CheckId);
        Assert.True(ownerSnapshot.Investigation.LastAttempt.Passed);
        var clue = Assert.Single(ownerSnapshot.Investigation.DiscoveredClues);
        Assert.Equal("shipping-note", clue.ClueId);
        Assert.Equal("一张运输单据指向一次深夜送货。", clue.Text);
        Assert.Equal(attempt.Check.CheckId, clue.SourceCheckId);

        var otherProjection = GameProjection.Build(canonical, fixture.MemberBId, isHost: false);
        Assert.NotNull(otherProjection.Investigation);
        var otherAction = Assert.Single(otherProjection.Investigation!.AvailableActions);
        Assert.Equal("search-desk", otherAction.ActionId);
        Assert.Equal("搜索办公桌", otherAction.Label);
        Assert.Equal(fixture.CharBId, otherAction.CharacterId);
        Assert.Null(otherProjection.Investigation.LastAttempt);
        Assert.Empty(otherProjection.Investigation.DiscoveredClues);
        var otherJson = JsonSerializer.Serialize(otherProjection, WebJsonOptions);
        Assert.DoesNotContain("shipping-note", otherJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("late-night delivery", otherJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(System.Text.RegularExpressions.Regex.Unescape(System.Text.Json.JsonSerializer.Serialize("深夜送货").Trim('"')), System.Text.RegularExpressions.Regex.Unescape(otherJson), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(attempt.Check.CheckId.ToString(), otherJson, StringComparison.OrdinalIgnoreCase);

        var hostProjection = GameProjection.Build(canonical, fixture.HostId, isHost: true);
        Assert.Null(hostProjection.Investigation);
        var hostJson = JsonSerializer.Serialize(hostProjection, WebJsonOptions);
        Assert.DoesNotContain("shipping-note", hostJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("late-night delivery", hostJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(System.Text.RegularExpressions.Regex.Unescape(System.Text.Json.JsonSerializer.Serialize("深夜送货").Trim('"')), System.Text.RegularExpressions.Regex.Unescape(hostJson), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(attempt.Check.CheckId.ToString(), hostJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Search_RegularSuccessFailsHardDifficulty_ConsumesOnlyOwnAllowanceAndExposesNoClueMetadata()
    {
        var fixture = await CreateTwoInvestigatorFixtureAsync([45, 20]);

        var failed = await ((IInternalInvestigationCoordinator)fixture.Coordinator).SearchAsync(
            new InvestigationSearchCommand(
                fixture.Room.RoomId,
                fixture.MemberAId,
                1,
                fixture.CharAId,
                "search-desk"));

        Assert.True(failed.IsSuccess);
        Assert.Equal(1, fixture.DiceRoller.PercentileCalls);
        var failedView = failed.Snapshot!.Investigation!;
        Assert.Empty(failedView.AvailableActions);
        Assert.NotNull(failedView.LastAttempt);
        Assert.Equal("regular", failedView.LastAttempt!.SuccessLevel);
        Assert.False(failedView.LastAttempt.Passed);
        Assert.Empty(failedView.DiscoveredClues);
        var failedJson = JsonSerializer.Serialize(failed.Snapshot, WebJsonOptions);
        Assert.DoesNotContain("clueId", failedJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("shipping-note", failedJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("late-night delivery", failedJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(System.Text.RegularExpressions.Regex.Unescape(System.Text.Json.JsonSerializer.Serialize("深夜送货").Trim('"')), System.Text.RegularExpressions.Regex.Unescape(failedJson), StringComparison.OrdinalIgnoreCase);

        var duplicate = await ((IInternalInvestigationCoordinator)fixture.Coordinator).SearchAsync(
            new InvestigationSearchCommand(
                fixture.Room.RoomId,
                fixture.MemberAId,
                2,
                fixture.CharAId,
                "search-desk"));
        Assert.False(duplicate.IsSuccess);
        Assert.Equal(InvestigationSearchErrorCode.AlreadyAttempted, duplicate.Error);
        Assert.Equal(1, fixture.DiceRoller.PercentileCalls);

        var memberBResult = await ((IInternalInvestigationCoordinator)fixture.Coordinator).SearchAsync(
            new InvestigationSearchCommand(
                fixture.Room.RoomId,
                fixture.MemberBId,
                2,
                fixture.CharBId,
                "search-desk"));
        Assert.True(memberBResult.IsSuccess);
        Assert.Equal(2, fixture.DiceRoller.PercentileCalls);
        Assert.Single(memberBResult.Snapshot!.Investigation!.DiscoveredClues);

        var memberAGet = await fixture.Coordinator.GetProjectionAsync(fixture.Room.RoomId, fixture.MemberAId);
        Assert.True(memberAGet.IsSuccess);
        Assert.Empty(memberAGet.Value!.Investigation!.DiscoveredClues);
    }

    [Fact]
    public async Task GenericCheck_HardSpotHiddenSuccess_DoesNotDiscoverClueOrConsumeAllowance()
    {
        var fixture = await CreateTwoInvestigatorFixtureAsync([15]);

        var generic = await fixture.Coordinator.ResolveCheckAsync(new ResolveCheckCommand(
            fixture.Room.RoomId,
            fixture.MemberAId,
            fixture.CharAId,
            "spotHidden",
            "hard",
            0,
            0));

        Assert.True(generic.IsSuccess);
        Assert.True(generic.Value!.Check.Passed);
        Assert.True(fixture.GameStore.TryGet(fixture.Room.RoomId, out var state));
        Assert.Equal(2, state!.Revision);
        Assert.Empty(state.Investigation.Attempts);
        Assert.Single(generic.Value.Snapshot.Investigation!.AvailableActions);
        Assert.Empty(generic.Value.Snapshot.Investigation.DiscoveredClues);
    }

    [Fact]
    public async Task Search_RejectsStaleDuplicateAndConcurrentBeforeRng()
    {
        var fixture = await CreateTwoInvestigatorFixtureAsync([20, 10]);

        var stale = await ((IInternalInvestigationCoordinator)fixture.Coordinator).SearchAsync(
            new InvestigationSearchCommand(fixture.Room.RoomId, fixture.MemberAId, 99, fixture.CharAId, "search-desk"));
        Assert.False(stale.IsSuccess);
        Assert.Equal(InvestigationSearchErrorCode.StaleGameRevision, stale.Error);
        Assert.Equal(1, stale.CurrentGameRevision);
        Assert.Equal(0, fixture.DiceRoller.PercentileCalls);

        var coordinator = (IInternalInvestigationCoordinator)fixture.Coordinator;
        var concurrent = await Task.WhenAll(
            coordinator.SearchAsync(new InvestigationSearchCommand(fixture.Room.RoomId, fixture.MemberAId, 1, fixture.CharAId, "search-desk")),
            coordinator.SearchAsync(new InvestigationSearchCommand(fixture.Room.RoomId, fixture.MemberAId, 1, fixture.CharAId, "search-desk")));

        Assert.Single(concurrent, outcome => outcome.IsSuccess);
        var loser = Assert.Single(concurrent, outcome => !outcome.IsSuccess);
        Assert.Equal(InvestigationSearchErrorCode.StaleGameRevision, loser.Error);
        Assert.Equal(2, loser.CurrentGameRevision);
        Assert.Equal(1, fixture.DiceRoller.PercentileCalls);
    }

    [Fact]
    public async Task Search_RejectsUnauthorizedIneligibleActiveCombatAndUnknownActionBeforeRng()
    {
        var fixture = await CreateTwoInvestigatorFixtureAsync([10]);
        var coordinator = (IInternalInvestigationCoordinator)fixture.Coordinator;

        var wrongRoom = await coordinator.SearchAsync(
            new InvestigationSearchCommand(Guid.NewGuid(), fixture.MemberAId, 1, fixture.CharAId, "search-desk"));
        Assert.Equal(InvestigationSearchErrorCode.RoomNotFound, wrongRoom.Error);

        var nonMember = await coordinator.SearchAsync(
            new InvestigationSearchCommand(fixture.Room.RoomId, Guid.NewGuid(), 1, fixture.CharAId, "search-desk"));
        Assert.Equal(InvestigationSearchErrorCode.NotMember, nonMember.Error);

        var nonOwner = await coordinator.SearchAsync(
            new InvestigationSearchCommand(fixture.Room.RoomId, fixture.MemberBId, 1, fixture.CharAId, "search-desk"));
        Assert.Equal(InvestigationSearchErrorCode.CharacterNotOwned, nonOwner.Error);

        var hostBypass = await coordinator.SearchAsync(
            new InvestigationSearchCommand(fixture.Room.RoomId, fixture.HostId, 1, fixture.CharAId, "search-desk"));
        Assert.Equal(InvestigationSearchErrorCode.CharacterNotOwned, hostBypass.Error);

        var unknownAction = await coordinator.SearchAsync(
            new InvestigationSearchCommand(fixture.Room.RoomId, fixture.MemberAId, 1, fixture.CharAId, "search-vault"));
        Assert.Equal(InvestigationSearchErrorCode.InvalidIntent, unknownAction.Error);

        // Active combat blocks search and hides available actions.
        var startCombat = await ((IInternalCombatResolutionCoordinator)fixture.Coordinator).StartCombatAsync(
            new StartCombatCommand(
                fixture.Room.RoomId,
                fixture.HostId,
                1,
                [fixture.CharAId],
                [CreateOpponent()]));
        Assert.True(startCombat.IsSuccess);
        var duringCombat = await coordinator.SearchAsync(
            new InvestigationSearchCommand(fixture.Room.RoomId, fixture.MemberAId, 2, fixture.CharAId, "search-desk"));
        Assert.Equal(InvestigationSearchErrorCode.CombatActive, duringCombat.Error);
        var combatView = GameProjection.Build(startCombat.Value!.State, fixture.MemberAId, isHost: false);
        Assert.Empty(combatView.Investigation!.AvailableActions);
        Assert.Equal(0, fixture.DiceRoller.PercentileCalls);

        // Missing skill and unhealthy conditions fail closed before RNG.
        var unhealthyRoomStore = new InMemoryRoomStore();
        var unhealthyGameStore = new InMemoryGameStateStore();
        var dice = new QueuedDiceRoller([10]);
        var unhealthyCoordinator = new GameCoordinator(unhealthyRoomStore, unhealthyGameStore, dice, new CocCheckResolutionEngine(), new CocHpDamageEngine());
        var hostId = Guid.NewGuid();
        var p1 = Guid.NewGuid();
        var p2 = Guid.NewGuid();
        var p3 = Guid.NewGuid();
        var room = CreateRoom(unhealthyRoomStore, hostId, 6);
        var rooms = new RoomCoordinator(unhealthyRoomStore);
        Assert.True((await rooms.JoinAsync(new JoinRoomCommand(room.RoomId, p1, "NoSkill"))).IsSuccess);
        Assert.True((await rooms.JoinAsync(new JoinRoomCommand(room.RoomId, p2, "ZeroHp"))).IsSuccess);
        Assert.True((await rooms.JoinAsync(new JoinRoomCommand(room.RoomId, p3, "Dead"))).IsSuccess);
        var init = await unhealthyCoordinator.InitializeAsync(new InitializeGameCommand(
            room.RoomId,
            hostId,
            [
                new InitializeCharacterCommand(p1, "NoSkill", new Dictionary<string, int> { ["dex"] = 60 }, new CharacterHealthSetup(12, 12, 60)),
                new InitializeCharacterCommand(p2, "ZeroHp", new Dictionary<string, int> { ["spotHidden"] = 60 }, new CharacterHealthSetup(0, 12, 60)),
                new InitializeCharacterCommand(p3, "Dead", new Dictionary<string, int> { ["spotHidden"] = 60 }, new CharacterHealthSetup(12, 12, 60))
            ]));
        Assert.True(init.IsSuccess);
        var char1 = init.Value!.Characters.Single(c => c.OwnerPlayerId == p1).CharacterId;
        var char2 = init.Value.Characters.Single(c => c.OwnerPlayerId == p2).CharacterId;
        var char3 = init.Value.Characters.Single(c => c.OwnerPlayerId == p3).CharacterId;
        // Mark char3 dead canonically.
        Assert.True((await unhealthyCoordinator.ApplyDamageAsync(new ApplyDamageCommand(room.RoomId, char3, "fatal", 24, 50))).IsSuccess);

        Assert.Equal(
            InvestigationSearchErrorCode.CharacterNotEligible,
            (await ((IInternalInvestigationCoordinator)unhealthyCoordinator).SearchAsync(
                new InvestigationSearchCommand(room.RoomId, p1, 2, char1, "search-desk"))).Error);
        Assert.Equal(
            InvestigationSearchErrorCode.CharacterNotEligible,
            (await ((IInternalInvestigationCoordinator)unhealthyCoordinator).SearchAsync(
                new InvestigationSearchCommand(room.RoomId, p2, 2, char2, "search-desk"))).Error);
        Assert.Equal(
            InvestigationSearchErrorCode.CharacterNotEligible,
            (await ((IInternalInvestigationCoordinator)unhealthyCoordinator).SearchAsync(
                new InvestigationSearchCommand(room.RoomId, p3, 2, char3, "search-desk"))).Error);
        Assert.Equal(0, dice.PercentileCalls);

        Assert.True(unhealthyGameStore.TryGet(room.RoomId, out var latestUnhealthy));
        Assert.Empty(GameProjection.Build(latestUnhealthy!, p1).Investigation!.AvailableActions);
        Assert.Empty(GameProjection.Build(latestUnhealthy!, p2).Investigation!.AvailableActions);
        Assert.Empty(GameProjection.Build(latestUnhealthy!, p3).Investigation!.AvailableActions);
    }

    [Fact]
    public async Task Search_EnforcesGlobalCapacity16BeforeRngWithoutEviction()
    {
        var fixture = await CreateTwoInvestigatorFixtureAsync([10]);
        Assert.True(fixture.GameStore.TryGet(fixture.Room.RoomId, out var current));
        var now = DateTimeOffset.UtcNow;
        var fullAttempts = Enumerable.Range(0, InvestigationDefinition.MaxAttempts)
            .Select(_ =>
            {
                var syntheticPlayer = Guid.NewGuid();
                var syntheticChar = Guid.NewGuid();
                var checkId = Guid.NewGuid();
                var check = new GameCheckRecord(checkId, syntheticPlayer, syntheticChar, "spotHidden", 60, 50, "regular", false, 1, now);
                return new InvestigationAttemptRecord(syntheticPlayer, syntheticChar, "search-desk", check, 1, null, now);
            })
            .ToArray();
        var fullState = new MultiplayerGameState(
            current!.RoomId,
            current.Revision,
            current.Status,
            current.CreatedAt,
            current.Characters,
            current.LastCheck,
            current.Combat,
            new InvestigationState(InvestigationDefinition.SceneId, fullAttempts));
        Assert.True(fixture.GameStore.TryReplace(current, fullState));

        Assert.Empty(GameProjection.Build(fullState, fixture.MemberAId).Investigation!.AvailableActions);
        var result = await ((IInternalInvestigationCoordinator)fixture.Coordinator).SearchAsync(
            new InvestigationSearchCommand(fixture.Room.RoomId, fixture.MemberAId, 1, fixture.CharAId, "search-desk"));

        Assert.False(result.IsSuccess);
        Assert.Equal(InvestigationSearchErrorCode.CapacityReached, result.Error);
        Assert.Equal(0, fixture.DiceRoller.PercentileCalls);
        Assert.True(fixture.GameStore.TryGet(fixture.Room.RoomId, out var retained));
        Assert.Same(fullState, retained);
        Assert.Equal(16, retained!.Investigation.Attempts.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Search_PostRngCasFailure_ThrowsInvariantAndPreservesActualState(bool throwOnReplace)
    {
        var roomStore = new InMemoryRoomStore();
        var innerStore = new InMemoryGameStateStore();
        var failingStore = new FailReplaceOnceGameStateStore(innerStore);
        var dice = new QueuedDiceRoller([20]);
        var coordinator = new GameCoordinator(roomStore, failingStore, dice, new CocCheckResolutionEngine(), new CocHpDamageEngine());
        var hostId = Guid.NewGuid();
        var memberId = Guid.NewGuid();
        var room = CreateRoom(roomStore, hostId, 2);
        Assert.True((await new RoomCoordinator(roomStore).JoinAsync(new JoinRoomCommand(room.RoomId, memberId, "Member"))).IsSuccess);
        var init = await coordinator.InitializeAsync(new InitializeGameCommand(
            room.RoomId,
            hostId,
            [new InitializeCharacterCommand(memberId, "Investigator", FullStats(), new CharacterHealthSetup(12, 12, 60))]));
        var charId = Assert.Single(init.Value!.Characters).CharacterId;
        failingStore.FailNextReplace = true;
        failingStore.ThrowOnReplace = throwOnReplace;

        await Assert.ThrowsAsync<InvestigationCommitInvariantException>(() =>
            ((IInternalInvestigationCoordinator)coordinator).SearchAsync(
                new InvestigationSearchCommand(room.RoomId, memberId, 1, charId, "search-desk")));

        Assert.Equal(1, dice.PercentileCalls);
        Assert.True(innerStore.TryGet(room.RoomId, out var retained));
        Assert.Equal(1, retained!.Revision);
        Assert.Empty(retained.Investigation.Attempts);
        var retry = await ((IInternalInvestigationCoordinator)coordinator).SearchAsync(
            new InvestigationSearchCommand(room.RoomId, memberId, 1, charId, "search-desk"));
        Assert.Equal(InvestigationSearchErrorCode.ConsistencyFailure, retry.Error);
        Assert.Equal(1, dice.PercentileCalls);
        Assert.True(innerStore.TryGet(room.RoomId, out var afterRetry));
        Assert.Same(retained, afterRetry);
    }

    [Fact]
    public async Task InvestigationState_SurvivesGenericCheckDamageFirstAidAndCombatTransitionsWithoutCrossRoomLeak()
    {
        var fixture = await CreateTwoInvestigatorFixtureAsync([20, 40, 15, 10, 80, 10, 10, 10]);
        var search = await ((IInternalInvestigationCoordinator)fixture.Coordinator).SearchAsync(
            new InvestigationSearchCommand(fixture.Room.RoomId, fixture.MemberAId, 1, fixture.CharAId, "search-desk"));
        Assert.True(search.IsSuccess);
        Assert.True(fixture.GameStore.TryGet(fixture.Room.RoomId, out var afterSearch));
        var learnedInvestigation = afterSearch!.Investigation;
        var expectedClue = Assert.Single(search.Snapshot!.Investigation!.DiscoveredClues);

        // Generic check preserves investigation state.
        var generic = await fixture.Coordinator.ResolveCheckAsync(
            new ResolveCheckCommand(fixture.Room.RoomId, fixture.MemberAId, fixture.CharAId, "spotHidden", "regular", 0, 0));
        Assert.True(generic.IsSuccess);
        Assert.True(fixture.GameStore.TryGet(fixture.Room.RoomId, out var afterCheck));
        Assert.Same(learnedInvestigation, afterCheck!.Investigation);

        // Two non-instant-death hits (major wound then 0 HP -> dying) preserve investigation state.
        var majorWound = await fixture.Coordinator.ApplyDamageAsync(
            new ApplyDamageCommand(fixture.Room.RoomId, fixture.CharAId, "dmg-1", 6, ConRoll: 10));
        Assert.True(majorWound.IsSuccess);
        var dyingDamage = await fixture.Coordinator.ApplyDamageAsync(
            new ApplyDamageCommand(fixture.Room.RoomId, fixture.CharAId, "dmg-2", 6, ConRoll: 10));
        Assert.True(dyingDamage.IsSuccess);
        Assert.True(fixture.GameStore.TryGet(fixture.Room.RoomId, out var afterDamage));
        Assert.Same(learnedInvestigation, afterDamage!.Investigation);

        // First Aid stabilization preserves investigation state.
        var stabilized = await fixture.Coordinator.ResolveFirstAidAsync(
            new ResolveFirstAidCommand(fixture.Room.RoomId, fixture.CharAId, Target: 80, WithinHour: true, SourceId: "med-1"));
        Assert.True(stabilized.IsSuccess);
        Assert.True(fixture.GameStore.TryGet(fixture.Room.RoomId, out var afterAid));
        Assert.Same(learnedInvestigation, afterAid!.Investigation);

        // Combat Start -> Begin -> Resolve -> Damage -> End preserves investigation state.
        var combatCoordinator = (IInternalCombatResolutionCoordinator)fixture.Coordinator;
        var started = await combatCoordinator.StartCombatAsync(
            new StartCombatCommand(fixture.Room.RoomId, fixture.HostId, afterAid.Revision, [fixture.CharBId], [CreateOpponent()]));
        Assert.True(started.IsSuccess);
        Assert.Same(learnedInvestigation, started.Value!.State.Investigation);

        // Active combat hides actions for MemberA while preserving learned clue!
        var activeCombatViewA = GameProjection.Build(started.Value.State, fixture.MemberAId);
        Assert.Empty(activeCombatViewA.Investigation!.AvailableActions);
        Assert.Equal(expectedClue, Assert.Single(activeCombatViewA.Investigation.DiscoveredClues));

        var attackerId = started.Value.State.Combat!.Order[0].Value;
        var defenderId = started.Value.State.Combat.Participants.Single(p => p.ParticipantId.Value != attackerId).ParticipantId.Value;
        var begin = await combatCoordinator.BeginOpposedExchangeAsync(
            new BeginOpposedExchangeCommand(fixture.Room.RoomId, fixture.MemberBId, started.Value.State.Revision, attackerId, defenderId));
        Assert.True(begin.IsSuccess);
        Assert.Same(learnedInvestigation, begin.Value!.State.Investigation);

        var exchangeId = begin.Value.State.Combat!.PendingExchange!.ExchangeId;
        var resolved = await combatCoordinator.ResolvePendingExchangeAsync(
            new ResolvePendingExchangeCommand(fixture.Room.RoomId, null, begin.Value.State.Revision, exchangeId, CombatResponse.Dodge));
        Assert.True(resolved.IsSuccess);
        Assert.Same(learnedInvestigation, resolved.Value!.State.Investigation);

        var endRevision = resolved.Value.State.Revision;
        if (resolved.Value.State.Combat!.DamageDispositions.ContainsKey(exchangeId))
        {
            var combatDamage = await combatCoordinator.ResolveCombatDamageAsync(
                new ResolveCombatDamageCommand(fixture.Room.RoomId, endRevision, exchangeId));
            Assert.True(combatDamage.IsSuccess);
            Assert.Same(learnedInvestigation, combatDamage.Value!.State.Investigation);
            endRevision = combatDamage.Value.State.Revision;
        }

        if (fixture.GameStore.TryGet(fixture.Room.RoomId, out var beforeEnd) && beforeEnd!.Combat!.Active)
        {
            var ended = await combatCoordinator.EndCombatAsync(
                new EndCombatCommand(fixture.Room.RoomId, fixture.HostId, endRevision, "test_end"));
            Assert.True(ended.IsSuccess);
            Assert.Same(learnedInvestigation, ended.Value!.State.Investigation);
        }

        // Cross-room isolation: a second room has completely empty investigation state.
        var otherHost = Guid.NewGuid();
        var otherRoom = CreateRoom(fixture.RoomStore, otherHost, 2);
        var otherInit = await fixture.Coordinator.InitializeAsync(new InitializeGameCommand(
            otherRoom.RoomId,
            otherHost,
            [new InitializeCharacterCommand(otherHost, "Other", FullStats(), new CharacterHealthSetup(12, 12, 60))]));
        Assert.True(otherInit.IsSuccess);
        Assert.Empty(otherInit.Value!.Investigation.Attempts);
        Assert.Empty(GameProjection.Build(otherInit.Value, otherHost).Investigation!.DiscoveredClues);
    }

    [Fact]
    public async Task Api_Search_EnforcesStrictJsonPrivacyAuthBoundedPayloadAndExactlyFiveCombatRoutes()
    {
        var dice = new QueuedDiceRoller([20]);
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IDiceRoller>();
            services.AddSingleton<IDiceRoller>(dice);
        }));
        var client = app.CreateClient();

        // Confirm combat routes remain strictly 5 and investigation adds exactly 1 route.
        var routes = app.Services.GetRequiredService<EndpointDataSource>()
            .Endpoints
            .OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText)
            .Where(path => path is not null)
            .ToArray();
        Assert.Equal(5, routes.Count(path => path!.Contains("/game/combat/", StringComparison.OrdinalIgnoreCase)));
        Assert.Single(routes, path => string.Equals(path, "/api/rooms/{roomId:guid}/game/investigation/search", StringComparison.Ordinal));

        var room1 = await CreateRoomApiAsync(client, "Host1", 3);
        var memberA = await JoinRoomApiAsync(client, room1.InviteCode, "MemberA");
        var memberB = await JoinRoomApiAsync(client, room1.InviteCode, "MemberB");
        var room2 = await CreateRoomApiAsync(client, "Host2", 2);

        var initResponse = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room1.RoomId}/game/initialize", room1.PlayerSessionToken,
            new
            {
                characters = new[]
                {
                    new { playerId = memberA.PlayerId, name = "CharA", checkValues = FullStats(), health = new { currentHp = 12, maxHp = 12, con = 60 } },
                    new { playerId = memberB.PlayerId, name = "CharB", checkValues = FullStats(), health = new { currentHp = 12, maxHp = 12, con = 60 } }
                }
            });
        Assert.Equal(HttpStatusCode.Created, initResponse.StatusCode);
        var initSnapshot = Assert.IsType<GameSnapshot>(await initResponse.Content.ReadFromJsonAsync<GameSnapshot>());
        var charAId = initSnapshot.Characters.Single(c => c.OwnerPlayerId == memberA.PlayerId).CharacterId;

        // Unauthenticated and cross-room rejected before body read.
        using var unauth = await client.PostAsync(
            $"/api/rooms/{room1.RoomId}/game/investigation/search",
            new StringContent("{", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);
        Assert.Equal("invalid_session", (await unauth.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["code"]);

        using var crossRoom = await SendRawAuthorizedAsync(client, $"/api/rooms/{room1.RoomId}/game/investigation/search", room2.PlayerSessionToken, "{", "application/json");
        Assert.Equal(HttpStatusCode.Forbidden, crossRoom.StatusCode);
        Assert.Equal("not_member", (await crossRoom.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["code"]);

        // Smuggled fields rejected.
        var smuggled = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room1.RoomId}/game/investigation/search", memberA.PlayerSessionToken,
            new { expectedGameRevision = 1, characterId = charAId, actionId = "search-desk", roll = 1, target = 99, difficulty = "regular", clueId = "shipping-note", playerId = memberA.PlayerId });
        Assert.Equal(HttpStatusCode.BadRequest, smuggled.StatusCode);
        Assert.Equal("invalid_intent", (await smuggled.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["code"]);

        // Duplicate JSON keys rejected.
        var duplicateKeyJson = $"{{\"expectedGameRevision\":1,\"expectedGameRevision\":2,\"characterId\":\"{charAId}\",\"actionId\":\"search-desk\"}}";
        using var duplicateKey = await SendRawAuthorizedAsync(client, $"/api/rooms/{room1.RoomId}/game/investigation/search", memberA.PlayerSessionToken, duplicateKeyJson, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, duplicateKey.StatusCode);
        Assert.Equal("invalid_intent", (await duplicateKey.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["code"]);

        // Chunked body >16KiB rejected.
        var oversizedBody = $"{{\"expectedGameRevision\":1,\"characterId\":\"{charAId}\",\"actionId\":\"search-desk\"}}" + new string(' ', 16_500);
        using var chunkedRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/rooms/{room1.RoomId}/game/investigation/search")
        {
            Content = new UnknownLengthJsonContent(oversizedBody)
        };
        chunkedRequest.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        chunkedRequest.Headers.TransferEncodingChunked = true;
        chunkedRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", memberA.PlayerSessionToken);
        using var chunkedResponse = await client.SendAsync(chunkedRequest);
        Assert.Equal(HttpStatusCode.BadRequest, chunkedResponse.StatusCode);
        Assert.Equal("invalid_intent", (await chunkedResponse.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["code"]);

        // Host cannot search MemberA's character.
        var hostAttempt = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room1.RoomId}/game/investigation/search", room1.PlayerSessionToken,
            new { expectedGameRevision = 1, characterId = charAId, actionId = "search-desk" });
        Assert.Equal(HttpStatusCode.Forbidden, hostAttempt.StatusCode);
        Assert.Equal("character_not_owned", (await hostAttempt.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["code"]);
        Assert.Equal(0, dice.PercentileCalls);

        // Valid owner search succeeds.
        var success = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room1.RoomId}/game/investigation/search", memberA.PlayerSessionToken,
            new { expectedGameRevision = 1, characterId = charAId, actionId = "search-desk" });
        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
        var ownerSnapshot = Assert.IsType<GameSnapshot>(await success.Content.ReadFromJsonAsync<GameSnapshot>());
        Assert.Equal(2, ownerSnapshot.Revision);
        Assert.Single(ownerSnapshot.Investigation!.DiscoveredClues);
        Assert.Equal(1, dice.PercentileCalls);

        // Privacy on HTTP GET for MemberB and non-owner Host.
        var memberBGet = await SendAuthorizedAsync(client, HttpMethod.Get, $"/api/rooms/{room1.RoomId}/game", memberB.PlayerSessionToken, null);
        var memberBJson = await memberBGet.Content.ReadAsStringAsync();
        Assert.DoesNotContain("shipping-note", memberBJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("late-night delivery", memberBJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(System.Text.RegularExpressions.Regex.Unescape(System.Text.Json.JsonSerializer.Serialize("深夜送货").Trim('"')), System.Text.RegularExpressions.Regex.Unescape(memberBJson), StringComparison.OrdinalIgnoreCase);

        var hostGet = await SendAuthorizedAsync(client, HttpMethod.Get, $"/api/rooms/{room1.RoomId}/game", room1.PlayerSessionToken, null);
        var hostSnapshot = Assert.IsType<GameSnapshot>(await hostGet.Content.ReadFromJsonAsync<GameSnapshot>());
        Assert.Null(hostSnapshot.Investigation);
    }

    [Fact]
    public async Task Api_Search_PostCommitNotificationFailure_ReturnsSafe503_AndGetRecoversWithoutSecondRoll()
    {
        var dice = new QueuedDiceRoller([20]);
        var notifier = new FailOnceInvestigationNotifier();
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IDiceRoller>();
            services.AddSingleton<IDiceRoller>(dice);
            services.RemoveAll<IGameRealtimeNotifier>();
            services.AddSingleton<IGameRealtimeNotifier>(notifier);
        }));
        var client = app.CreateClient();
        var room = await CreateRoomApiAsync(client, "Host", 2);
        var init = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room.RoomId}/game/initialize", room.PlayerSessionToken,
            new { characters = new[] { new { playerId = room.PlayerId, name = "HostChar", checkValues = FullStats(), health = new { currentHp = 12, maxHp = 12, con = 60 } } } });
        var charId = Assert.Single((await init.Content.ReadFromJsonAsync<GameSnapshot>())!.Characters).CharacterId;
        notifier.FailNextPublish = true;

        var failedPub = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room.RoomId}/game/investigation/search", room.PlayerSessionToken,
            new { expectedGameRevision = 1, characterId = charId, actionId = "search-desk" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failedPub.StatusCode);
        var errorBody = await failedPub.Content.ReadAsStringAsync();
        Assert.DoesNotContain("secret-notifier-boom", errorBody, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(errorBody);
        Assert.Equal("investigation_publication_failed", doc.RootElement.GetProperty("code").GetString());
        Assert.Equal(1, dice.PercentileCalls);

        // Stale retry returns 409 stale_game_revision + currentGameRevision without second roll.
        var staleRetry = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room.RoomId}/game/investigation/search", room.PlayerSessionToken,
            new { expectedGameRevision = 1, characterId = charId, actionId = "search-desk" });
        Assert.Equal(HttpStatusCode.Conflict, staleRetry.StatusCode);
        using var staleDoc = JsonDocument.Parse(await staleRetry.Content.ReadAsStringAsync());
        Assert.Equal("stale_game_revision", staleDoc.RootElement.GetProperty("code").GetString());
        Assert.Equal(2, staleDoc.RootElement.GetProperty("currentGameRevision").GetInt64());
        Assert.Equal(1, dice.PercentileCalls);

        // Current-revision retry returns 409 investigation_already_attempted without second roll.
        var currentRetry = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room.RoomId}/game/investigation/search", room.PlayerSessionToken,
            new { expectedGameRevision = 2, characterId = charId, actionId = "search-desk" });
        Assert.Equal(HttpStatusCode.Conflict, currentRetry.StatusCode);
        Assert.Equal("investigation_already_attempted", (await currentRetry.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["code"]);
        Assert.Equal(1, dice.PercentileCalls);

        // GET recovers committed rev 2 snapshot with discovered clue.
        var recovered = await SendAuthorizedAsync(client, HttpMethod.Get, $"/api/rooms/{room.RoomId}/game", room.PlayerSessionToken, null);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        var snapshot = Assert.IsType<GameSnapshot>(await recovered.Content.ReadFromJsonAsync<GameSnapshot>());
        Assert.Equal(2, snapshot.Revision);
        Assert.Single(snapshot.Investigation!.DiscoveredClues);
        Assert.Equal(1, dice.PercentileCalls);
    }

    [Fact]
    public async Task Api_Search_PostRngCasFailure_ReturnsSafe500WithoutExceptionDetailOrPublication()
    {
        var dice = new QueuedDiceRoller([20]);
        var innerStore = new InMemoryGameStateStore();
        var failingStore = new FailReplaceOnceGameStateStore(innerStore);
        var notifier = new FailOnceInvestigationNotifier();
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IDiceRoller>();
            services.AddSingleton<IDiceRoller>(dice);
            services.RemoveAll<IGameStateStore>();
            services.AddSingleton<IGameStateStore>(failingStore);
            services.RemoveAll<IGameRealtimeNotifier>();
            services.AddSingleton<IGameRealtimeNotifier>(notifier);
        }));
        var client = app.CreateClient();
        var room = await CreateRoomApiAsync(client, "Host", 2);
        var init = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room.RoomId}/game/initialize", room.PlayerSessionToken,
            new { characters = new[] { new { playerId = room.PlayerId, name = "HostChar", checkValues = FullStats(), health = new { currentHp = 12, maxHp = 12, con = 60 } } } });
        var charId = Assert.Single((await init.Content.ReadFromJsonAsync<GameSnapshot>())!.Characters).CharacterId;
        var publicationsBefore = notifier.PublishCalls;
        failingStore.FailNextReplace = true;

        var response = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room.RoomId}/game/investigation/search", room.PlayerSessionToken,
            new { expectedGameRevision = 1, characterId = charId, actionId = "search-desk" });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("failed to commit", body, StringComparison.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal("investigation_consistency_failure", doc.RootElement.GetProperty("code").GetString());
        Assert.Equal(publicationsBefore, notifier.PublishCalls);
        Assert.True(innerStore.TryGet(room.RoomId, out var retained));
        Assert.Equal(1, retained!.Revision);
        Assert.Empty(retained.Investigation.Attempts);
        var retry = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room.RoomId}/game/investigation/search", room.PlayerSessionToken,
            new { expectedGameRevision = 1, characterId = charId, actionId = "search-desk" });
        Assert.Equal(HttpStatusCode.InternalServerError, retry.StatusCode);
        using var retryDoc = JsonDocument.Parse(await retry.Content.ReadAsStringAsync());
        Assert.Equal("investigation_consistency_failure", retryDoc.RootElement.GetProperty("code").GetString());
        Assert.Equal(1, dice.PercentileCalls);
        Assert.Equal(publicationsBefore, notifier.PublishCalls);
        Assert.True(innerStore.TryGet(room.RoomId, out var afterRetry));
        Assert.Same(retained, afterRetry);
    }

    private static async Task<TwoInvestigatorFixture> CreateTwoInvestigatorFixtureAsync(int[] percentileRolls)
    {
        var roomStore = new InMemoryRoomStore();
        var gameStore = new InMemoryGameStateStore();
        var dice = new QueuedDiceRoller(percentileRolls);
        var coordinator = new GameCoordinator(roomStore, gameStore, dice, new CocCheckResolutionEngine(), new CocHpDamageEngine());
        var hostId = Guid.NewGuid();
        var memberAId = Guid.NewGuid();
        var memberBId = Guid.NewGuid();
        var room = CreateRoom(roomStore, hostId, 4);
        var roomCoordinator = new RoomCoordinator(roomStore);
        Assert.True((await roomCoordinator.JoinAsync(new JoinRoomCommand(room.RoomId, memberAId, "MemberA"))).IsSuccess);
        Assert.True((await roomCoordinator.JoinAsync(new JoinRoomCommand(room.RoomId, memberBId, "MemberB"))).IsSuccess);
        var init = await coordinator.InitializeAsync(new InitializeGameCommand(
            room.RoomId,
            hostId,
            [
                new InitializeCharacterCommand(memberAId, "CharA", FullStats(), new CharacterHealthSetup(12, 12, 60)),
                new InitializeCharacterCommand(memberBId, "CharB", FullStats(), new CharacterHealthSetup(12, 12, 60))
            ]));
        Assert.True(init.IsSuccess);
        var charAId = init.Value!.Characters.Single(c => c.OwnerPlayerId == memberAId).CharacterId;
        var charBId = init.Value.Characters.Single(c => c.OwnerPlayerId == memberBId).CharacterId;
        return new TwoInvestigatorFixture(roomStore, gameStore, dice, coordinator, room, hostId, memberAId, memberBId, charAId, charBId);
    }

    private static RoomSession CreateRoom(InMemoryRoomStore roomStore, Guid hostId, int maxPlayers)
    {
        var result = new RoomCoordinator(roomStore).CreateAsync(new CreateRoomCommand(hostId, "Host", maxPlayers)).GetAwaiter().GetResult();
        Assert.True(result.IsSuccess);
        return result.Value!;
    }

    private static Dictionary<string, int> FullStats() => new()
    {
        ["spotHidden"] = 60,
        ["dex"] = 60,
        ["fighting_brawl"] = 50,
        ["dodge"] = 30,
        ["str"] = 55,
        ["siz"] = 55
    };

    private static OpponentDefinition CreateOpponent() => new(
        "Cultist",
        Dex: 40,
        Fighting: 40,
        Dodge: 25,
        AvailableResponses: [CombatResponse.Dodge],
        ResponseAllowance: 1,
        NpcResponsePolicy: CombatResponse.Dodge,
        Str: 50,
        Siz: 50,
        CurrentHp: 10,
        MaxHp: 10,
        FixedArmor: 0,
        Weapon: CocCombatDamageRules.NormalizeWeapon("club", "Club", "1d6", true, "melee_non_impaling"));

    private static async Task<CreatedRoomDto> CreateRoomApiAsync(HttpClient client, string nickname, int maxPlayers)
    {
        var response = await client.PostAsJsonAsync("/api/rooms", new { nickname, maxPlayers });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return Assert.IsType<CreatedRoomDto>(await response.Content.ReadFromJsonAsync<CreatedRoomDto>());
    }

    private static async Task<JoinedRoomDto> JoinRoomApiAsync(HttpClient client, string inviteCode, string nickname)
    {
        var response = await client.PostAsJsonAsync("/api/rooms/join", new { inviteCode, nickname });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Assert.IsType<JoinedRoomDto>(await response.Content.ReadFromJsonAsync<JoinedRoomDto>());
    }

    private static Task<HttpResponseMessage> SendAuthorizedAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string token,
        object? payload)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (payload is not null)
        {
            request.Content = JsonContent.Create(payload);
        }

        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> SendRawAuthorizedAsync(
        HttpClient client,
        string path,
        string token,
        string rawBody,
        string mediaType)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(rawBody, Encoding.UTF8, mediaType)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(request);
    }

    private sealed record CreatedRoomDto(Guid RoomId, string InviteCode, Guid PlayerId, string PlayerSessionToken);

    private sealed record JoinedRoomDto(Guid PlayerId, string PlayerSessionToken);

    private sealed record TwoInvestigatorFixture(
        InMemoryRoomStore RoomStore,
        InMemoryGameStateStore GameStore,
        QueuedDiceRoller DiceRoller,
        GameCoordinator Coordinator,
        RoomSession Room,
        Guid HostId,
        Guid MemberAId,
        Guid MemberBId,
        Guid CharAId,
        Guid CharBId);

    private sealed class QueuedDiceRoller(IEnumerable<int> percentileRolls) : IDiceRoller
    {
        private readonly Queue<int> rolls = new(percentileRolls);

        public int PercentileCalls { get; private set; }

        public PercentileDiceRoll RollPercentile(int bonusDice, int penaltyDice)
        {
            PercentileCalls++;
            var roll = rolls.Count > 0 ? rolls.Dequeue() : 50;
            return new PercentileDiceRoll(roll, [roll]);
        }

        public GenericDiceRoll RollDice(DiceRollRequest request) =>
            new(request.Count, request.Faces, Enumerable.Repeat(1, request.Count).ToArray(), request.Count);
    }

    private sealed class FailReplaceOnceGameStateStore(IGameStateStore inner) : IGameStateStore
    {
        public bool FailNextReplace { get; set; }
        public bool ThrowOnReplace { get; set; }

        public bool TryAdd(MultiplayerGameState state) => inner.TryAdd(state);

        public bool TryGet(Guid roomId, out MultiplayerGameState? state) => inner.TryGet(roomId, out state);

        public bool TryReplace(MultiplayerGameState expectedState, MultiplayerGameState replacementState)
        {
            if (FailNextReplace)
            {
                FailNextReplace = false;
                if (ThrowOnReplace)
                {
                    throw new InvalidOperationException("Injected write failure.");
                }

                return false;
            }

            return inner.TryReplace(expectedState, replacementState);
        }

        public bool TryRemove(Guid roomId, out MultiplayerGameState? state) => inner.TryRemove(roomId, out state);

        public bool Exists(Guid roomId) => inner.Exists(roomId);
    }

    private sealed class FailOnceInvestigationNotifier : IGameRealtimeNotifier
    {
        public bool FailNextPublish { get; set; }

        public int PublishCalls { get; private set; }

        public Task PublishGameSnapshotAsync(Guid roomId)
        {
            PublishCalls++;
            if (FailNextPublish)
            {
                FailNextPublish = false;
                throw new InvalidOperationException("secret-notifier-boom");
            }

            return Task.CompletedTask;
        }

        public Task PublishCheckResolvedAsync(Guid roomId, CheckResolvedEvent message) => Task.CompletedTask;

        public Task SendGameSnapshotAsync(string connectionId, Guid roomId, Guid playerId) => Task.CompletedTask;
    }

    private sealed class UnknownLengthJsonContent(string value) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(Encoding.UTF8.GetBytes(value)).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
