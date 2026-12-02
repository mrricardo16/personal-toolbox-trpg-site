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

public sealed class InvestigationSceneTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task InitialSearch_Travel_SecondSearch_RetainsBothPrivateCluesInCommitOrderWithExactSourceChecksAndZeroTravelRng()
    {
        var fixture = await CreateTwoInvestigatorFixtureAsync([20, 15]);
        var coordinator = (IInternalInvestigationCoordinator)fixture.Coordinator;

        var initialA = await fixture.Coordinator.GetProjectionAsync(fixture.Room.RoomId, fixture.MemberAId);
        Assert.True(initialA.IsSuccess);
        Assert.Equal("warehouse-office", initialA.Value!.Investigation!.SceneId);
        Assert.Single(initialA.Value.Investigation.AvailableActions, action => action.ActionId == "search-desk");
        var initialExit = Assert.Single(initialA.Value.Investigation.AvailableExits!);
        Assert.Equal("to-loading-bay", initialExit.ExitId);
        Assert.Equal(fixture.CharAId, initialExit.CharacterId);
        Assert.Equal("loading-bay", initialExit.DestinationSceneId);

        // Search 1 in warehouse-office (rev 1 -> 2).
        var search1 = await coordinator.SearchAsync(
            new InvestigationSearchCommand(fixture.Room.RoomId, fixture.MemberAId, 1, fixture.CharAId, "search-desk"));
        Assert.True(search1.IsSuccess);
        Assert.Equal(1, fixture.DiceRoller.PercentileCalls);
        Assert.Equal(2, search1.Snapshot!.Revision);
        Assert.Null(search1.Snapshot.LastCheck);
        Assert.Empty(search1.Snapshot.Investigation!.AvailableActions);
        Assert.Single(search1.Snapshot.Investigation.AvailableExits!, exit => exit.ExitId == "to-loading-bay");
        var clue1 = Assert.Single(search1.Snapshot.Investigation.DiscoveredClues);
        var check1Id = search1.Snapshot.Investigation.LastAttempt!.CheckId;
        Assert.Equal("shipping-note", clue1.ClueId);
        Assert.Equal(check1Id, clue1.SourceCheckId);

        // Travel warehouse-office -> loading-bay (rev 2 -> 3, zero RNG, preserves attempts & LastCheck).
        var travel = await coordinator.TravelAsync(
            new InvestigationTravelCommand(fixture.Room.RoomId, fixture.MemberAId, 2, fixture.CharAId, "to-loading-bay"));
        Assert.True(travel.IsSuccess);
        Assert.Equal(1, fixture.DiceRoller.PercentileCalls);
        Assert.Equal(3, travel.Snapshot!.Revision);
        Assert.Null(travel.Snapshot.LastCheck);
        Assert.Equal("loading-bay", travel.Snapshot.Investigation!.SceneId);
        Assert.Empty(travel.Snapshot.Investigation.AvailableExits!);
        var scene2Action = Assert.Single(travel.Snapshot.Investigation.AvailableActions);
        Assert.Equal("search-crates", scene2Action.ActionId);
        Assert.Equal("搜索货箱", scene2Action.Label);
        Assert.Equal(fixture.CharAId, scene2Action.CharacterId);
        Assert.NotNull(travel.Snapshot.Investigation.LastAttempt);
        Assert.Equal("search-desk", travel.Snapshot.Investigation.LastAttempt!.ActionId);
        Assert.Equal(check1Id, travel.Snapshot.Investigation.LastAttempt.CheckId);
        Assert.Equal(clue1, Assert.Single(travel.Snapshot.Investigation.DiscoveredClues));

        Assert.True(fixture.GameStore.TryGet(fixture.Room.RoomId, out var afterTravel));
        Assert.Equal(3, afterTravel!.Revision);
        Assert.Equal("loading-bay", afterTravel.Investigation.SceneId);
        Assert.Single(afterTravel.Investigation.Attempts);

        // Other owner and non-owner Host stay isolated after travel.
        var memberBAfterTravel = GameProjection.Build(afterTravel, fixture.MemberBId, isHost: false);
        Assert.Equal("loading-bay", memberBAfterTravel.Investigation!.SceneId);
        Assert.Empty(memberBAfterTravel.Investigation.AvailableExits!);
        var memberBAction = Assert.Single(memberBAfterTravel.Investigation.AvailableActions);
        Assert.Equal("search-crates", memberBAction.ActionId);
        Assert.Equal(fixture.CharBId, memberBAction.CharacterId);
        Assert.Null(memberBAfterTravel.Investigation.LastAttempt);
        Assert.Empty(memberBAfterTravel.Investigation.DiscoveredClues);
        var memberBJson = JsonSerializer.Serialize(memberBAfterTravel, WebJsonOptions);
        Assert.DoesNotContain("shipping-note", memberBJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("late-night delivery", memberBJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(System.Text.RegularExpressions.Regex.Unescape(System.Text.Json.JsonSerializer.Serialize("深夜送货").Trim('"')), System.Text.RegularExpressions.Regex.Unescape(memberBJson), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(check1Id.ToString(), memberBJson, StringComparison.OrdinalIgnoreCase);

        var hostAfterTravel = GameProjection.Build(afterTravel, fixture.HostId, isHost: true);
        Assert.Null(hostAfterTravel.Investigation);

        // Prior scene action rejected pre-RNG in loading-bay.
        var oldAction = await coordinator.SearchAsync(
            new InvestigationSearchCommand(fixture.Room.RoomId, fixture.MemberBId, 3, fixture.CharBId, "search-desk"));
        Assert.False(oldAction.IsSuccess);
        Assert.Equal(InvestigationSearchErrorCode.InvalidIntent, oldAction.Error);
        Assert.Equal(1, fixture.DiceRoller.PercentileCalls);

        // Search 2 in loading-bay (rev 3 -> 4).
        var search2 = await coordinator.SearchAsync(
            new InvestigationSearchCommand(fixture.Room.RoomId, fixture.MemberAId, 3, fixture.CharAId, "search-crates"));
        Assert.True(search2.IsSuccess);
        Assert.Equal(2, fixture.DiceRoller.PercentileCalls);
        Assert.Equal(4, search2.Snapshot!.Revision);
        Assert.Null(search2.Snapshot.LastCheck);
        Assert.Equal("loading-bay", search2.Snapshot.Investigation!.SceneId);
        Assert.Empty(search2.Snapshot.Investigation.AvailableActions);
        Assert.Empty(search2.Snapshot.Investigation.AvailableExits!);
        var lastAttempt = search2.Snapshot.Investigation.LastAttempt!;
        Assert.Equal("search-crates", lastAttempt.ActionId);
        Assert.Equal("spotHidden", lastAttempt.CheckKey);
        Assert.True(lastAttempt.Passed);
        Assert.Equal("hard", lastAttempt.SuccessLevel);
        Assert.Equal(15, lastAttempt.Roll);
        Assert.Equal(4, lastAttempt.GameRevision);
        Assert.NotEqual(check1Id, lastAttempt.CheckId);

        var clues = search2.Snapshot.Investigation.DiscoveredClues;
        Assert.Equal(2, clues.Count);
        Assert.Equal("shipping-note", clues[0].ClueId);
        Assert.Equal(check1Id, clues[0].SourceCheckId);
        Assert.Equal("crate-marking", clues[1].ClueId);
        Assert.Equal("货箱标记", clues[1].Title);
        Assert.Equal("一个货箱上有粉笔标记，指明下一批货物。", clues[1].Text);
        Assert.Equal(lastAttempt.CheckId, clues[1].SourceCheckId);

        // Other owner and Host stay isolated after second search.
        Assert.True(fixture.GameStore.TryGet(fixture.Room.RoomId, out var afterSearch2));
        var memberBAfterSearch2 = GameProjection.Build(afterSearch2!, fixture.MemberBId, isHost: false);
        Assert.Empty(memberBAfterSearch2.Investigation!.DiscoveredClues);
        Assert.Null(memberBAfterSearch2.Investigation.LastAttempt);
        var memberBJson2 = JsonSerializer.Serialize(memberBAfterSearch2, WebJsonOptions);
        Assert.DoesNotContain("shipping-note", memberBJson2, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("crate-marking", memberBJson2, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("chalk mark", memberBJson2, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(System.Text.RegularExpressions.Regex.Unescape(System.Text.Json.JsonSerializer.Serialize("粉笔标记").Trim('"')), System.Text.RegularExpressions.Regex.Unescape(memberBJson2), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(lastAttempt.CheckId.ToString(), memberBJson2, StringComparison.OrdinalIgnoreCase);

        var hostAfterSearch2 = GameProjection.Build(afterSearch2!, fixture.HostId, isHost: true);
        Assert.Null(hostAfterSearch2.Investigation);
        var hostJson2 = JsonSerializer.Serialize(hostAfterSearch2, WebJsonOptions);
        Assert.DoesNotContain("crate-marking", hostJson2, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("chalk mark", hostJson2, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(System.Text.RegularExpressions.Regex.Unescape(System.Text.Json.JsonSerializer.Serialize("粉笔标记").Trim('"')), System.Text.RegularExpressions.Regex.Unescape(hostJson2), StringComparison.OrdinalIgnoreCase);

        // New-revision duplicate travel and duplicate second-scene search rejected pre-RNG.
        var dupTravel = await coordinator.TravelAsync(
            new InvestigationTravelCommand(fixture.Room.RoomId, fixture.MemberAId, 4, fixture.CharAId, "to-loading-bay"));
        Assert.Equal(InvestigationTravelErrorCode.InvalidIntent, dupTravel.Error);
        var dupSearch2 = await coordinator.SearchAsync(
            new InvestigationSearchCommand(fixture.Room.RoomId, fixture.MemberAId, 4, fixture.CharAId, "search-crates"));
        Assert.Equal(InvestigationSearchErrorCode.AlreadyAttempted, dupSearch2.Error);
        Assert.Equal(2, fixture.DiceRoller.PercentileCalls);
    }

    [Fact]
    public async Task FailedInitialSearch_AllowsTravelAndSecondDiscovery_AndFailedSecondSearchRetainsFirstClue()
    {
        var fixture = await CreateTwoInvestigatorFixtureAsync([45, 20, 18, 45]);
        var coordinator = (IInternalInvestigationCoordinator)fixture.Coordinator;

        // MemberA fails search-desk (regular 45 fails hard 60); exit remains available.
        var failedA = await coordinator.SearchAsync(
            new InvestigationSearchCommand(fixture.Room.RoomId, fixture.MemberAId, 1, fixture.CharAId, "search-desk"));
        Assert.True(failedA.IsSuccess);
        Assert.False(failedA.Snapshot!.Investigation!.LastAttempt!.Passed);
        Assert.Empty(failedA.Snapshot.Investigation.DiscoveredClues);
        Assert.Empty(failedA.Snapshot.Investigation.AvailableActions);
        Assert.Single(failedA.Snapshot.Investigation.AvailableExits!, exit => exit.ExitId == "to-loading-bay");

        // MemberB succeeds search-desk (hard 20).
        var passedB = await coordinator.SearchAsync(
            new InvestigationSearchCommand(fixture.Room.RoomId, fixture.MemberBId, 2, fixture.CharBId, "search-desk"));
        Assert.True(passedB.IsSuccess);
        var clueB1 = Assert.Single(passedB.Snapshot!.Investigation!.DiscoveredClues);

        // MemberA travels despite failing scene 1 search; no softlock.
        var travel = await coordinator.TravelAsync(
            new InvestigationTravelCommand(fixture.Room.RoomId, fixture.MemberAId, 3, fixture.CharAId, "to-loading-bay"));
        Assert.True(travel.IsSuccess);
        Assert.Equal("loading-bay", travel.Snapshot!.Investigation!.SceneId);
        Assert.Equal(2, fixture.DiceRoller.PercentileCalls);

        // MemberA succeeds search-crates (18) and discovers crate-marking.
        var passedA2 = await coordinator.SearchAsync(
            new InvestigationSearchCommand(fixture.Room.RoomId, fixture.MemberAId, 4, fixture.CharAId, "search-crates"));
        Assert.True(passedA2.IsSuccess);
        var clueA2 = Assert.Single(passedA2.Snapshot!.Investigation!.DiscoveredClues);
        Assert.Equal("crate-marking", clueA2.ClueId);

        // MemberB fails search-crates (45) and retains shipping-note while LastAttempt updates to search-crates.
        var failedB2 = await coordinator.SearchAsync(
            new InvestigationSearchCommand(fixture.Room.RoomId, fixture.MemberBId, 5, fixture.CharBId, "search-crates"));
        Assert.True(failedB2.IsSuccess);
        Assert.Equal("search-crates", failedB2.Snapshot!.Investigation!.LastAttempt!.ActionId);
        Assert.False(failedB2.Snapshot.Investigation.LastAttempt.Passed);
        Assert.Equal(clueB1, Assert.Single(failedB2.Snapshot.Investigation.DiscoveredClues));
        Assert.Equal(4, fixture.DiceRoller.PercentileCalls);
    }

    [Fact]
    public async Task InvestigationState_EnforcesPerSceneCap16_TotalCap32_UniquenessAndValidSceneActionIds()
    {
        var now = DateTimeOffset.UtcNow;
        InvestigationAttemptRecord MakeAttempt(Guid playerId, string actionId)
        {
            var charId = Guid.NewGuid();
            var check = new GameCheckRecord(Guid.NewGuid(), playerId, charId, "spotHidden", 60, 50, "regular", false, 1, now);
            return new InvestigationAttemptRecord(playerId, charId, actionId, check, 1, null, now);
        }

        // Unrecognized scene / action rejected.
        Assert.Throws<ArgumentException>(() => new InvestigationState("unknown-scene", []));
        Assert.Throws<ArgumentException>(() => new InvestigationState("", []));
        Assert.Throws<ArgumentException>(() => new InvestigationState(InvestigationDefinition.SceneId, [MakeAttempt(Guid.NewGuid(), "search-vault")]));

        // Duplicate (PlayerId, ActionId) rejected; same PlayerId across two scenes allowed.
        var samePlayer = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => new InvestigationState(
            InvestigationDefinition.SceneId,
            [MakeAttempt(samePlayer, "search-desk"), MakeAttempt(samePlayer, "search-desk")]));
        var crossScene = new InvestigationState(
            InvestigationDefinition.LoadingBaySceneId,
            [MakeAttempt(samePlayer, "search-desk"), MakeAttempt(samePlayer, "search-crates")]);
        Assert.Equal(2, crossScene.Attempts.Count);

        // 17 in one scene rejected; 33 total rejected.
        var seventeenDesk = Enumerable.Range(0, InvestigationDefinition.MaxAttempts + 1)
            .Select(_ => MakeAttempt(Guid.NewGuid(), "search-desk"))
            .ToArray();
        Assert.Throws<ArgumentOutOfRangeException>(() => new InvestigationState(InvestigationDefinition.SceneId, seventeenDesk));

        // 16 in warehouse-office blocks search-desk, STILL allows travel, and allows search-crates up to 16 (32 total).
        var fixture = await CreateTwoInvestigatorFixtureAsync([20, 20]);
        Assert.True(fixture.GameStore.TryGet(fixture.Room.RoomId, out var current));
        var sixteenDesk = Enumerable.Range(0, InvestigationDefinition.MaxAttempts)
            .Select(_ => MakeAttempt(Guid.NewGuid(), "search-desk"))
            .ToArray();
        var cappedScene1 = new MultiplayerGameState(
            current!.RoomId,
            current.Revision,
            current.Status,
            current.CreatedAt,
            current.Characters,
            current.LastCheck,
            current.Combat,
            new InvestigationState(InvestigationDefinition.SceneId, sixteenDesk));
        Assert.True(fixture.GameStore.TryReplace(current, cappedScene1));

        var cappedView = GameProjection.Build(cappedScene1, fixture.MemberAId);
        Assert.Empty(cappedView.Investigation!.AvailableActions);
        Assert.Single(cappedView.Investigation.AvailableExits!, exit => exit.ExitId == "to-loading-bay");

        var coordinator = (IInternalInvestigationCoordinator)fixture.Coordinator;
        var blockedScene1 = await coordinator.SearchAsync(
            new InvestigationSearchCommand(fixture.Room.RoomId, fixture.MemberAId, 1, fixture.CharAId, "search-desk"));
        Assert.Equal(InvestigationSearchErrorCode.CapacityReached, blockedScene1.Error);
        Assert.Equal(0, fixture.DiceRoller.PercentileCalls);

        var travelFromCapped = await coordinator.TravelAsync(
            new InvestigationTravelCommand(fixture.Room.RoomId, fixture.MemberAId, 1, fixture.CharAId, "to-loading-bay"));
        Assert.True(travelFromCapped.IsSuccess);
        Assert.Single(travelFromCapped.Snapshot!.Investigation!.AvailableActions, action => action.ActionId == "search-crates");

        var allowedScene2 = await coordinator.SearchAsync(
            new InvestigationSearchCommand(fixture.Room.RoomId, fixture.MemberAId, 2, fixture.CharAId, "search-crates"));
        Assert.True(allowedScene2.IsSuccess);
        Assert.Equal(1, fixture.DiceRoller.PercentileCalls);

        // Fill loading-bay to 16 (32 total) and verify capacity enforcement without eviction.
        Assert.True(fixture.GameStore.TryGet(fixture.Room.RoomId, out var afterOneCrate));
        var fifteenMoreCrates = Enumerable.Range(0, InvestigationDefinition.MaxAttempts - 1)
            .Select(_ => MakeAttempt(Guid.NewGuid(), "search-crates"))
            .ToArray();
        var fullBothScenes = new MultiplayerGameState(
            afterOneCrate!.RoomId,
            afterOneCrate.Revision,
            afterOneCrate.Status,
            afterOneCrate.CreatedAt,
            afterOneCrate.Characters,
            afterOneCrate.LastCheck,
            afterOneCrate.Combat,
            new InvestigationState(InvestigationDefinition.LoadingBaySceneId, afterOneCrate.Investigation.Attempts.Concat(fifteenMoreCrates)));
        Assert.Equal(InvestigationDefinition.MaxTotalAttempts, fullBothScenes.Investigation.Attempts.Count);
        Assert.True(fixture.GameStore.TryReplace(afterOneCrate, fullBothScenes));

        Assert.Empty(GameProjection.Build(fullBothScenes, fixture.MemberBId).Investigation!.AvailableActions);
        var blockedTotal = await coordinator.SearchAsync(
            new InvestigationSearchCommand(fixture.Room.RoomId, fixture.MemberBId, fullBothScenes.Revision, fixture.CharBId, "search-crates"));
        Assert.Equal(InvestigationSearchErrorCode.CapacityReached, blockedTotal.Error);
        Assert.Equal(1, fixture.DiceRoller.PercentileCalls);
        Assert.True(fixture.GameStore.TryGet(fixture.Room.RoomId, out var retainedFull));
        Assert.Equal(32, retainedFull!.Investigation.Attempts.Count);
    }

    [Fact]
    public async Task ConcurrentTravelAndSearchOrDoubleTravel_CommitsExactlyOneAndSecondIsStalePreRng()
    {
        // Travel + Search racing at revision 1.
        var fixture1 = await CreateTwoInvestigatorFixtureAsync([20]);
        var coord1 = (IInternalInvestigationCoordinator)fixture1.Coordinator;
        var travelTask = coord1.TravelAsync(
            new InvestigationTravelCommand(fixture1.Room.RoomId, fixture1.MemberAId, 1, fixture1.CharAId, "to-loading-bay"));
        var searchTask = coord1.SearchAsync(
            new InvestigationSearchCommand(fixture1.Room.RoomId, fixture1.MemberBId, 1, fixture1.CharBId, "search-desk"));
        await Task.WhenAll(travelTask, searchTask);

        var travelResult = await travelTask;
        var searchResult = await searchTask;
        Assert.NotEqual(travelResult.IsSuccess, searchResult.IsSuccess);
        if (travelResult.IsSuccess)
        {
            Assert.Equal(InvestigationSearchErrorCode.StaleGameRevision, searchResult.Error);
            Assert.Equal(2, searchResult.CurrentGameRevision);
            Assert.Equal(0, fixture1.DiceRoller.PercentileCalls);
        }
        else
        {
            Assert.Equal(InvestigationTravelErrorCode.StaleGameRevision, travelResult.Error);
            Assert.Equal(2, travelResult.CurrentGameRevision);
            Assert.Equal(1, fixture1.DiceRoller.PercentileCalls);
        }

        // Double Travel racing at revision 1.
        var fixture2 = await CreateTwoInvestigatorFixtureAsync([20]);
        var coord2 = (IInternalInvestigationCoordinator)fixture2.Coordinator;
        var race = await Task.WhenAll(
            coord2.TravelAsync(new InvestigationTravelCommand(fixture2.Room.RoomId, fixture2.MemberAId, 1, fixture2.CharAId, "to-loading-bay")),
            coord2.TravelAsync(new InvestigationTravelCommand(fixture2.Room.RoomId, fixture2.MemberBId, 1, fixture2.CharBId, "to-loading-bay")));
        Assert.Single(race, r => r.IsSuccess);
        var loser = Assert.Single(race, r => !r.IsSuccess);
        Assert.Equal(InvestigationTravelErrorCode.StaleGameRevision, loser.Error);
        Assert.Equal(2, loser.CurrentGameRevision);
        Assert.Equal(0, fixture2.DiceRoller.PercentileCalls);

        // New-revision duplicate travel fails as invalid exit (InvalidIntent).
        var newRevDup = await coord2.TravelAsync(
            new InvestigationTravelCommand(fixture2.Room.RoomId, fixture2.MemberAId, 2, fixture2.CharAId, "to-loading-bay"));
        Assert.Equal(InvestigationTravelErrorCode.InvalidIntent, newRevDup.Error);
    }

    [Fact]
    public async Task Travel_RejectsUnauthorizedClosedCombatUnhealthyInvalidExit_AndAllowsHealthyNoSkill()
    {
        var fixture = await CreateTwoInvestigatorFixtureAsync([20]);
        var coordinator = (IInternalInvestigationCoordinator)fixture.Coordinator;

        // Cross-room, non-member, non-owner, Host bypass, invalid exit, and future-scene search rejected pre-RNG.
        Assert.Equal(
            InvestigationTravelErrorCode.RoomNotFound,
            (await coordinator.TravelAsync(new InvestigationTravelCommand(Guid.NewGuid(), fixture.MemberAId, 1, fixture.CharAId, "to-loading-bay"))).Error);
        Assert.Equal(
            InvestigationTravelErrorCode.NotMember,
            (await coordinator.TravelAsync(new InvestigationTravelCommand(fixture.Room.RoomId, Guid.NewGuid(), 1, fixture.CharAId, "to-loading-bay"))).Error);
        Assert.Equal(
            InvestigationTravelErrorCode.CharacterNotOwned,
            (await coordinator.TravelAsync(new InvestigationTravelCommand(fixture.Room.RoomId, fixture.MemberBId, 1, fixture.CharAId, "to-loading-bay"))).Error);
        Assert.Equal(
            InvestigationTravelErrorCode.CharacterNotOwned,
            (await coordinator.TravelAsync(new InvestigationTravelCommand(fixture.Room.RoomId, fixture.HostId, 1, fixture.CharAId, "to-loading-bay"))).Error);
        Assert.Equal(
            InvestigationTravelErrorCode.InvalidIntent,
            (await coordinator.TravelAsync(new InvestigationTravelCommand(fixture.Room.RoomId, fixture.MemberAId, 1, fixture.CharAId, "to-secret-roof"))).Error);
        Assert.Equal(
            InvestigationSearchErrorCode.InvalidIntent,
            (await coordinator.SearchAsync(new InvestigationSearchCommand(fixture.Room.RoomId, fixture.MemberAId, 1, fixture.CharAId, "search-crates"))).Error);

        // Active combat hides exits and blocks travel.
        var combatCoordinator = (IInternalCombatResolutionCoordinator)fixture.Coordinator;
        var started = await combatCoordinator.StartCombatAsync(
            new StartCombatCommand(fixture.Room.RoomId, fixture.HostId, 1, [fixture.CharAId], [CreateOpponent()]));
        Assert.True(started.IsSuccess);
        Assert.Empty(GameProjection.Build(started.Value!.State, fixture.MemberAId).Investigation!.AvailableExits!);
        Assert.Equal(
            InvestigationTravelErrorCode.CombatActive,
            (await coordinator.TravelAsync(new InvestigationTravelCommand(fixture.Room.RoomId, fixture.MemberAId, 2, fixture.CharAId, "to-loading-bay"))).Error);

        // Closed room blocks travel with RoomClosed.
        Assert.True(fixture.RoomStore.TryGet(fixture.Room.RoomId, out var currentRoom));
        var closedRoom = new RoomSession(
            currentRoom!.RoomId,
            currentRoom.HostPlayerId,
            currentRoom.MaxPlayers,
            RoomStatus.Closed,
            currentRoom.Revision + 1,
            currentRoom.CreatedAt,
            currentRoom.Players,
            currentRoom.AiConfiguration);
        Assert.True(fixture.RoomStore.TryReplace(currentRoom, closedRoom));
        Assert.Equal(
            InvestigationTravelErrorCode.RoomClosed,
            (await coordinator.TravelAsync(new InvestigationTravelCommand(fixture.Room.RoomId, fixture.MemberAId, 2, fixture.CharAId, "to-loading-bay"))).Error);
        Assert.Equal(0, fixture.DiceRoller.PercentileCalls);

        // Health conditions vs healthy no-skill character.
        var roomStore = new InMemoryRoomStore();
        var gameStore = new InMemoryGameStateStore();
        var dice = new QueuedDiceRoller([10]);
        var healthCoordinator = new GameCoordinator(roomStore, gameStore, dice, new CocCheckResolutionEngine(), new CocHpDamageEngine());
        var hostId = Guid.NewGuid();
        var noSkillPlayer = Guid.NewGuid();
        var zeroHpPlayer = Guid.NewGuid();
        var deadPlayer = Guid.NewGuid();
        var dyingPlayer = Guid.NewGuid();
        var unconsciousPlayer = Guid.NewGuid();
        var room = CreateRoom(roomStore, hostId, 8);
        var rooms = new RoomCoordinator(roomStore);
        Assert.True((await rooms.JoinAsync(new JoinRoomCommand(room.RoomId, noSkillPlayer, "NoSkill"))).IsSuccess);
        Assert.True((await rooms.JoinAsync(new JoinRoomCommand(room.RoomId, zeroHpPlayer, "ZeroHp"))).IsSuccess);
        Assert.True((await rooms.JoinAsync(new JoinRoomCommand(room.RoomId, deadPlayer, "Dead"))).IsSuccess);
        Assert.True((await rooms.JoinAsync(new JoinRoomCommand(room.RoomId, dyingPlayer, "Dying"))).IsSuccess);
        Assert.True((await rooms.JoinAsync(new JoinRoomCommand(room.RoomId, unconsciousPlayer, "Unconscious"))).IsSuccess);
        var init = await healthCoordinator.InitializeAsync(new InitializeGameCommand(
            room.RoomId,
            hostId,
            [
                new InitializeCharacterCommand(noSkillPlayer, "NoSkill", new Dictionary<string, int> { ["dex"] = 60 }, new CharacterHealthSetup(12, 12, 60)),
                new InitializeCharacterCommand(zeroHpPlayer, "ZeroHp", FullStats(), new CharacterHealthSetup(0, 12, 60)),
                new InitializeCharacterCommand(deadPlayer, "Dead", FullStats(), new CharacterHealthSetup(12, 12, 60)),
                new InitializeCharacterCommand(dyingPlayer, "Dying", FullStats(), new CharacterHealthSetup(12, 12, 60)),
                new InitializeCharacterCommand(unconsciousPlayer, "Unconscious", FullStats(), new CharacterHealthSetup(12, 12, 60))
            ]));
        Assert.True(init.IsSuccess);
        var noSkillChar = init.Value!.Characters.Single(c => c.OwnerPlayerId == noSkillPlayer).CharacterId;
        var zeroHpChar = init.Value.Characters.Single(c => c.OwnerPlayerId == zeroHpPlayer).CharacterId;
        var deadChar = init.Value.Characters.Single(c => c.OwnerPlayerId == deadPlayer).CharacterId;
        var dyingChar = init.Value.Characters.Single(c => c.OwnerPlayerId == dyingPlayer).CharacterId;
        var unconsciousChar = init.Value.Characters.Single(c => c.OwnerPlayerId == unconsciousPlayer).CharacterId;

        Assert.True((await healthCoordinator.ApplyDamageAsync(new ApplyDamageCommand(room.RoomId, deadChar, "fatal", 24, 50))).IsSuccess);
        Assert.True((await healthCoordinator.ApplyDamageAsync(new ApplyDamageCommand(room.RoomId, dyingChar, "mw", 6, 10))).IsSuccess);
        Assert.True((await healthCoordinator.ApplyDamageAsync(new ApplyDamageCommand(room.RoomId, dyingChar, "dying", 6, 10))).IsSuccess);
        Assert.True((await healthCoordinator.ApplyDamageAsync(new ApplyDamageCommand(room.RoomId, unconsciousChar, "ko", 6, 95))).IsSuccess);

        Assert.True(gameStore.TryGet(room.RoomId, out var latestHealth));
        Assert.True(latestHealth!.Characters.Single(c => c.CharacterId == deadChar).Health.Dead);
        Assert.True(latestHealth.Characters.Single(c => c.CharacterId == dyingChar).Health.Dying);
        Assert.True(latestHealth.Characters.Single(c => c.CharacterId == unconsciousChar).Health.Unconscious);
        Assert.True(latestHealth.Characters.Single(c => c.CharacterId == unconsciousChar).Health.CurrentHp > 0);
        var rev = latestHealth.Revision;
        var invCoord = (IInternalInvestigationCoordinator)healthCoordinator;

        Assert.Empty(GameProjection.Build(latestHealth, zeroHpPlayer).Investigation!.AvailableExits!);
        Assert.Empty(GameProjection.Build(latestHealth, deadPlayer).Investigation!.AvailableExits!);
        Assert.Empty(GameProjection.Build(latestHealth, dyingPlayer).Investigation!.AvailableExits!);
        Assert.Empty(GameProjection.Build(latestHealth, unconsciousPlayer).Investigation!.AvailableExits!);
        Assert.Equal(InvestigationTravelErrorCode.CharacterNotEligible, (await invCoord.TravelAsync(new InvestigationTravelCommand(room.RoomId, zeroHpPlayer, rev, zeroHpChar, "to-loading-bay"))).Error);
        Assert.Equal(InvestigationTravelErrorCode.CharacterNotEligible, (await invCoord.TravelAsync(new InvestigationTravelCommand(room.RoomId, deadPlayer, rev, deadChar, "to-loading-bay"))).Error);
        Assert.Equal(InvestigationTravelErrorCode.CharacterNotEligible, (await invCoord.TravelAsync(new InvestigationTravelCommand(room.RoomId, dyingPlayer, rev, dyingChar, "to-loading-bay"))).Error);
        Assert.Equal(InvestigationTravelErrorCode.CharacterNotEligible, (await invCoord.TravelAsync(new InvestigationTravelCommand(room.RoomId, unconsciousPlayer, rev, unconsciousChar, "to-loading-bay"))).Error);

        // Healthy character with NO spotHidden skill sees no search action, sees exit, and succeeds travel with 0 RNG!
        var noSkillView = GameProjection.Build(latestHealth, noSkillPlayer).Investigation!;
        Assert.Empty(noSkillView.AvailableActions);
        Assert.Single(noSkillView.AvailableExits!, exit => exit.ExitId == "to-loading-bay");
        var noSkillTravel = await invCoord.TravelAsync(new InvestigationTravelCommand(room.RoomId, noSkillPlayer, rev, noSkillChar, "to-loading-bay"));
        Assert.True(noSkillTravel.IsSuccess);
        Assert.Equal("loading-bay", noSkillTravel.Snapshot!.Investigation!.SceneId);
        Assert.Equal(0, dice.PercentileCalls);
    }

    [Fact]
    public async Task FaultGuard_PersistsThroughTravelAndBlocksFutureSearchesAtNewRevision()
    {
        var roomStore = new InMemoryRoomStore();
        var innerStore = new InMemoryGameStateStore();
        var failingStore = new FailReplaceOnceGameStateStore(innerStore);
        var dice = new QueuedDiceRoller([20, 15]);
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
        var invCoord = (IInternalInvestigationCoordinator)coordinator;

        // Post-RNG CAS failure arms room fault marker.
        failingStore.FailNextReplace = true;
        await Assert.ThrowsAsync<InvestigationCommitInvariantException>(() =>
            invCoord.SearchAsync(new InvestigationSearchCommand(room.RoomId, memberId, 1, charId, "search-desk")));
        Assert.Equal(1, dice.PercentileCalls);

        // Travel still commits rev 2 without clearing the room fault marker.
        var travel = await invCoord.TravelAsync(new InvestigationTravelCommand(room.RoomId, memberId, 1, charId, "to-loading-bay"));
        Assert.True(travel.IsSuccess);
        Assert.Equal(2, travel.Snapshot!.Revision);
        Assert.Equal("loading-bay", travel.Snapshot.Investigation!.SceneId);
        Assert.Equal(1, dice.PercentileCalls);

        // Future search at new revision in loading-bay remains blocked without RNG.
        var blockedSearch = await invCoord.SearchAsync(new InvestigationSearchCommand(room.RoomId, memberId, 2, charId, "search-crates"));
        Assert.False(blockedSearch.IsSuccess);
        Assert.Equal(InvestigationSearchErrorCode.ConsistencyFailure, blockedSearch.Error);
        Assert.Equal(1, dice.PercentileCalls);
    }

    [Fact]
    public async Task Travel_CasFalseReturnsSafeConflictWhenActualStateKnown_AndThrowSignalsUnknownCommit()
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
        var invCoord = (IInternalInvestigationCoordinator)coordinator;

        // CAS false with known actual state -> StateConflict (no RNG, no fault marker).
        failingStore.FailNextReplace = true;
        failingStore.ThrowOnReplace = false;
        var casFalse = await invCoord.TravelAsync(new InvestigationTravelCommand(room.RoomId, memberId, 1, charId, "to-loading-bay"));
        Assert.False(casFalse.IsSuccess);
        Assert.Equal(InvestigationTravelErrorCode.StateConflict, casFalse.Error);
        Assert.Equal(1, casFalse.CurrentGameRevision);
        Assert.Equal(0, dice.PercentileCalls);

        // CAS throw -> unknown commit outcome throws InvestigationCommitInvariantException.
        failingStore.FailNextReplace = true;
        failingStore.ThrowOnReplace = true;
        await Assert.ThrowsAsync<InvestigationCommitInvariantException>(() =>
            invCoord.TravelAsync(new InvestigationTravelCommand(room.RoomId, memberId, 1, charId, "to-loading-bay")));
        Assert.Equal(0, dice.PercentileCalls);
    }

    [Fact]
    public async Task Api_Travel_EnforcesStrictValidationAuthBoundedPayloadRouteInventoryAndSecondSearch()
    {
        var dice = new QueuedDiceRoller([20]);
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IDiceRoller>();
            services.AddSingleton<IDiceRoller>(dice);
        }));
        var client = app.CreateClient();

        // Exact route inventory: strictly 5 combat routes and 2 investigation routes.
        var routes = app.Services.GetRequiredService<EndpointDataSource>()
            .Endpoints
            .OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText)
            .Where(path => path is not null)
            .ToArray();
        Assert.Equal(5, routes.Count(path => path!.Contains("/game/combat/", StringComparison.OrdinalIgnoreCase)));
        var investigationRoutes = routes
            .Where(path => path!.Contains("/game/investigation/", StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            [
                "/api/rooms/{roomId:guid}/game/investigation/search",
                "/api/rooms/{roomId:guid}/game/investigation/travel"
            ],
            investigationRoutes.AsEnumerable());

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

        // Pre-body auth and membership checks.
        using var unauth = await client.PostAsync(
            $"/api/rooms/{room1.RoomId}/game/investigation/travel",
            new StringContent("{", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);
        Assert.Equal("invalid_session", (await unauth.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["code"]);

        using var crossRoom = await SendRawAuthorizedAsync(client, $"/api/rooms/{room1.RoomId}/game/investigation/travel", room2.PlayerSessionToken, "{", "application/json");
        Assert.Equal(HttpStatusCode.Forbidden, crossRoom.StatusCode);
        Assert.Equal("not_member", (await crossRoom.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["code"]);

        // Smuggled/unmapped fields rejected.
        var smuggled = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room1.RoomId}/game/investigation/travel", memberA.PlayerSessionToken,
            new { expectedGameRevision = 1, characterId = charAId, exitId = "to-loading-bay", destinationSceneId = "loading-bay", playerId = memberA.PlayerId });
        Assert.Equal(HttpStatusCode.BadRequest, smuggled.StatusCode);
        Assert.Equal("invalid_intent", (await smuggled.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["code"]);

        // Duplicate JSON keys rejected.
        var duplicateKeyJson = $"{{\"expectedGameRevision\":1,\"expectedGameRevision\":2,\"characterId\":\"{charAId}\",\"exitId\":\"to-loading-bay\"}}";
        using var duplicateKey = await SendRawAuthorizedAsync(client, $"/api/rooms/{room1.RoomId}/game/investigation/travel", memberA.PlayerSessionToken, duplicateKeyJson, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, duplicateKey.StatusCode);
        Assert.Equal("invalid_intent", (await duplicateKey.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["code"]);

        // Wrong JSON types rejected (string-encoded revision).
        var wrongTypeJson = $"{{\"expectedGameRevision\":\"1\",\"characterId\":\"{charAId}\",\"exitId\":\"to-loading-bay\"}}";
        using var wrongType = await SendRawAuthorizedAsync(client, $"/api/rooms/{room1.RoomId}/game/investigation/travel", memberA.PlayerSessionToken, wrongTypeJson, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, wrongType.StatusCode);
        Assert.Equal("invalid_intent", (await wrongType.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["code"]);

        // Chunked body >16KiB rejected.
        var oversizedBody = $"{{\"expectedGameRevision\":1,\"characterId\":\"{charAId}\",\"exitId\":\"to-loading-bay\"}}" + new string(' ', 16_500);
        using var chunkedRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/rooms/{room1.RoomId}/game/investigation/travel")
        {
            Content = new UnknownLengthJsonContent(oversizedBody)
        };
        chunkedRequest.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        chunkedRequest.Headers.TransferEncodingChunked = true;
        chunkedRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", memberA.PlayerSessionToken);
        using var chunkedResponse = await client.SendAsync(chunkedRequest);
        Assert.Equal(HttpStatusCode.BadRequest, chunkedResponse.StatusCode);
        Assert.Equal("invalid_intent", (await chunkedResponse.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["code"]);

        // Host bypass rejected.
        var hostAttempt = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room1.RoomId}/game/investigation/travel", room1.PlayerSessionToken,
            new { expectedGameRevision = 1, characterId = charAId, exitId = "to-loading-bay" });
        Assert.Equal(HttpStatusCode.Forbidden, hostAttempt.StatusCode);
        Assert.Equal("character_not_owned", (await hostAttempt.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["code"]);

        // Invalid exit returns safe 400.
        var invalidExit = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room1.RoomId}/game/investigation/travel", memberA.PlayerSessionToken,
            new { expectedGameRevision = 1, characterId = charAId, exitId = "to-roof" });
        Assert.Equal(HttpStatusCode.BadRequest, invalidExit.StatusCode);
        Assert.Equal("invalid_intent", (await invalidExit.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["code"]);

        // Valid owner travel succeeds with 0 dice rolls.
        var travelOk = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room1.RoomId}/game/investigation/travel", memberA.PlayerSessionToken,
            new { expectedGameRevision = 1, characterId = charAId, exitId = "to-loading-bay" });
        Assert.Equal(HttpStatusCode.OK, travelOk.StatusCode);
        var movedSnapshot = Assert.IsType<GameSnapshot>(await travelOk.Content.ReadFromJsonAsync<GameSnapshot>());
        Assert.Equal(2, movedSnapshot.Revision);
        Assert.Equal("loading-bay", movedSnapshot.Investigation!.SceneId);
        Assert.Empty(movedSnapshot.Investigation.AvailableExits!);
        Assert.Single(movedSnapshot.Investigation.AvailableActions, action => action.ActionId == "search-crates");
        Assert.Equal(0, dice.PercentileCalls);

        // Stale travel returns 409 with current revision; new-revision duplicate returns safe 400.
        var staleTravel = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room1.RoomId}/game/investigation/travel", memberA.PlayerSessionToken,
            new { expectedGameRevision = 1, characterId = charAId, exitId = "to-loading-bay" });
        Assert.Equal(HttpStatusCode.Conflict, staleTravel.StatusCode);
        using var staleDoc = JsonDocument.Parse(await staleTravel.Content.ReadAsStringAsync());
        Assert.Equal("stale_game_revision", staleDoc.RootElement.GetProperty("code").GetString());
        Assert.Equal(2, staleDoc.RootElement.GetProperty("currentGameRevision").GetInt64());

        var duplicateNewRev = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room1.RoomId}/game/investigation/travel", memberA.PlayerSessionToken,
            new { expectedGameRevision = 2, characterId = charAId, exitId = "to-loading-bay" });
        Assert.Equal(HttpStatusCode.BadRequest, duplicateNewRev.StatusCode);
        Assert.Equal("invalid_intent", (await duplicateNewRev.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["code"]);

        // Old scene action rejected at rev 2; loading-bay search-crates succeeds at rev 2 -> 3.
        var oldAction = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room1.RoomId}/game/investigation/search", memberA.PlayerSessionToken,
            new { expectedGameRevision = 2, characterId = charAId, actionId = "search-desk" });
        Assert.Equal(HttpStatusCode.BadRequest, oldAction.StatusCode);
        Assert.Equal(0, dice.PercentileCalls);

        var searchCrates = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room1.RoomId}/game/investigation/search", memberA.PlayerSessionToken,
            new { expectedGameRevision = 2, characterId = charAId, actionId = "search-crates" });
        Assert.Equal(HttpStatusCode.OK, searchCrates.StatusCode);
        var cratesSnapshot = Assert.IsType<GameSnapshot>(await searchCrates.Content.ReadFromJsonAsync<GameSnapshot>());
        Assert.Equal(3, cratesSnapshot.Revision);
        Assert.Equal("crate-marking", Assert.Single(cratesSnapshot.Investigation!.DiscoveredClues).ClueId);
        Assert.Equal(1, dice.PercentileCalls);

        // Host closing room invalidates member session before body read on travel.
        var closeResponse = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room1.RoomId}/leave", room1.PlayerSessionToken, null);
        Assert.Equal(HttpStatusCode.OK, closeResponse.StatusCode);
        using var closedTravel = await SendRawAuthorizedAsync(client, $"/api/rooms/{room1.RoomId}/game/investigation/travel", memberA.PlayerSessionToken, "{", "application/json");
        Assert.Equal(HttpStatusCode.Unauthorized, closedTravel.StatusCode);
        Assert.Equal("invalid_session", (await closedTravel.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["code"]);
    }

    [Fact]
    public async Task Api_Travel_PostCommitNotificationFailureAndCasFailures_ReturnSafeErrorsAndGetRecovers()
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

        // CAS false with known actual state -> safe 409 conflict without publication.
        failingStore.FailNextReplace = true;
        failingStore.ThrowOnReplace = false;
        var casFalse = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room.RoomId}/game/investigation/travel", room.PlayerSessionToken,
            new { expectedGameRevision = 1, characterId = charId, exitId = "to-loading-bay" });
        Assert.Equal(HttpStatusCode.Conflict, casFalse.StatusCode);
        using var casFalseDoc = JsonDocument.Parse(await casFalse.Content.ReadAsStringAsync());
        Assert.Equal("investigation_state_conflict", casFalseDoc.RootElement.GetProperty("code").GetString());
        Assert.Equal(1, casFalseDoc.RootElement.GetProperty("currentGameRevision").GetInt64());
        Assert.Equal(publicationsBefore, notifier.PublishCalls);

        // Unknown commit failure (throw) -> safe 500 without exception detail or publication.
        failingStore.FailNextReplace = true;
        failingStore.ThrowOnReplace = true;
        var casThrow = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room.RoomId}/game/investigation/travel", room.PlayerSessionToken,
            new { expectedGameRevision = 1, characterId = charId, exitId = "to-loading-bay" });
        Assert.Equal(HttpStatusCode.InternalServerError, casThrow.StatusCode);
        var throwBody = await casThrow.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Injected write failure", throwBody, StringComparison.OrdinalIgnoreCase);
        using var throwDoc = JsonDocument.Parse(throwBody);
        Assert.Equal("investigation_consistency_failure", throwDoc.RootElement.GetProperty("code").GetString());
        Assert.Equal(publicationsBefore, notifier.PublishCalls);

        // Post-commit publication failure -> safe 503 and GET recovers rev 2 in loading-bay.
        notifier.FailNextPublish = true;
        var failedPub = await SendAuthorizedAsync(client, HttpMethod.Post, $"/api/rooms/{room.RoomId}/game/investigation/travel", room.PlayerSessionToken,
            new { expectedGameRevision = 1, characterId = charId, exitId = "to-loading-bay" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failedPub.StatusCode);
        var pubBody = await failedPub.Content.ReadAsStringAsync();
        Assert.DoesNotContain("secret-notifier-boom", pubBody, StringComparison.Ordinal);
        using var pubDoc = JsonDocument.Parse(pubBody);
        Assert.Equal("investigation_publication_failed", pubDoc.RootElement.GetProperty("code").GetString());

        var recovered = await SendAuthorizedAsync(client, HttpMethod.Get, $"/api/rooms/{room.RoomId}/game", room.PlayerSessionToken, null);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        var snapshot = Assert.IsType<GameSnapshot>(await recovered.Content.ReadFromJsonAsync<GameSnapshot>());
        Assert.Equal(2, snapshot.Revision);
        Assert.Equal("loading-bay", snapshot.Investigation!.SceneId);
        Assert.Equal(0, dice.PercentileCalls);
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
