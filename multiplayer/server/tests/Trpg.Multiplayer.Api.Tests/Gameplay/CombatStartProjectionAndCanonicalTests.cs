using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Rooms;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Gameplay;

public sealed class CombatStartProjectionAndCanonicalTests
{
    [Fact]
    public async Task CanonicalStart_PreservesMemberOwnershipInvestigatorSideAndTieBreakOrder()
    {
        var now = DateTimeOffset.UtcNow;
        var roomId = Guid.NewGuid();
        var hostId = Guid.NewGuid();
        var memberAId = Guid.NewGuid();
        var memberBId = Guid.NewGuid();
        var rooms = new InMemoryRoomStore();
        rooms.TryAdd(new RoomSession(
            roomId,
            hostId,
            4,
            RoomStatus.Lobby,
            1,
            now,
            [
                new RoomPlayer(hostId, "Host", true, true, true),
                new RoomPlayer(memberAId, "Alice", false, true, true),
                new RoomPlayer(memberBId, "Bob", false, true, true)
            ]));
        var states = new InMemoryGameStateStore();
        var coordinator = new GameCoordinator(rooms, states);

        var initialized = await coordinator.InitializeAsync(new InitializeGameCommand(
            roomId,
            hostId,
            [
                new InitializeCharacterCommand(memberAId, "Alice Investigator", CombatStats(dex: 60), new CharacterHealthSetup(12, 12, 60)),
                new InitializeCharacterCommand(memberBId, "Bob Investigator", CombatStats(dex: 60), new CharacterHealthSetup(12, 12, 60))
            ]));
        Assert.True(initialized.IsSuccess);
        var aliceCharId = initialized.Value!.Characters.Single(character => character.OwnerPlayerId == memberAId).CharacterId;
        var bobCharId = initialized.Value.Characters.Single(character => character.OwnerPlayerId == memberBId).CharacterId;

        // Equal DEX across Bob, Alice, and Opponent: requested order [Bob, Alice] must precede Opponent.
        var started = await coordinator.StartCombatAsync(new StartCombatCommand(
            roomId,
            hostId,
            1,
            [bobCharId, aliceCharId],
            [Opponent(dex: 60)])
        {
            EncounterId = "warehouse-ambush"
        });
        Assert.True(started.IsSuccess);
        var session = started.Value!.State.Combat!;
        Assert.Equal("warehouse-ambush", session.EncounterId);
        Assert.Equal(
            [$"character:{bobCharId}", $"character:{aliceCharId}", "opponent:0"],
            session.Order.Select(id => id.Value).ToArray());

        var bobParticipant = session.Participants.Single(participant => participant.CharacterId == bobCharId);
        var aliceParticipant = session.Participants.Single(participant => participant.CharacterId == aliceCharId);
        Assert.Equal("investigator", bobParticipant.Kind);
        Assert.Equal("investigator", bobParticipant.Side);
        Assert.Equal(memberBId, bobParticipant.OwnerPlayerId);
        Assert.Equal("investigator", aliceParticipant.Kind);
        Assert.Equal("investigator", aliceParticipant.Side);
        Assert.Equal(memberAId, aliceParticipant.OwnerPlayerId);
    }

    [Fact]
    public async Task CanonicalStart_RejectsExceeding16CombinedParticipants()
    {
        var now = DateTimeOffset.UtcNow;
        var roomId = Guid.NewGuid();
        var hostId = Guid.NewGuid();
        var rooms = new InMemoryRoomStore();
        rooms.TryAdd(new RoomSession(
            roomId,
            hostId,
            4,
            RoomStatus.Lobby,
            1,
            now,
            [new RoomPlayer(hostId, "Host", true, true, true)]));
        var states = new InMemoryGameStateStore();
        var coordinator = new GameCoordinator(rooms, states);

        var initialized = await coordinator.InitializeAsync(new InitializeGameCommand(
            roomId,
            hostId,
            [new InitializeCharacterCommand(hostId, "Host Investigator", CombatStats(dex: 60), new CharacterHealthSetup(12, 12, 60))]));
        Assert.True(initialized.IsSuccess);
        var hostCharId = initialized.Value!.Characters.Single().CharacterId;

        var sixteenOpponents = Enumerable.Range(0, 16).Select(index => Opponent(dex: 50, label: $"Cultist {index}")).ToArray();
        var seventeenTotal = await coordinator.StartCombatAsync(new StartCombatCommand(roomId, hostId, 1, [hostCharId], sixteenOpponents));
        Assert.False(seventeenTotal.IsSuccess);
        Assert.Equal(GameErrorCode.InvalidCombat, seventeenTotal.Error!.Code);

        var fifteenOpponents = Enumerable.Range(0, 15).Select(index => Opponent(dex: 50, label: $"Cultist {index}")).ToArray();
        var sixteenTotal = await coordinator.StartCombatAsync(new StartCombatCommand(roomId, hostId, 1, [hostCharId], fifteenOpponents));
        Assert.True(sixteenTotal.IsSuccess);
        Assert.Equal(16, sixteenTotal.Value!.State.Combat!.Participants.Count);
    }

    [Fact]
    public async Task GameProjection_NonParticipatingHostGetsSafeObserverProjectionWhileNonHostNonParticipantGetsNull()
    {
        var now = DateTimeOffset.UtcNow;
        var roomId = Guid.NewGuid();
        var hostId = Guid.NewGuid();
        var memberId = Guid.NewGuid();
        var observerId = Guid.NewGuid();
        var rooms = new InMemoryRoomStore();
        rooms.TryAdd(new RoomSession(
            roomId,
            hostId,
            4,
            RoomStatus.Lobby,
            1,
            now,
            [
                new RoomPlayer(hostId, "Host", true, true, true),
                new RoomPlayer(memberId, "Member", false, true, true),
                new RoomPlayer(observerId, "Observer", false, true, true)
            ]));
        var states = new InMemoryGameStateStore();
        var coordinator = new GameCoordinator(rooms, states);

        var initialized = await coordinator.InitializeAsync(new InitializeGameCommand(
            roomId,
            hostId,
            [
                new InitializeCharacterCommand(memberId, "Member Investigator", CombatStats(dex: 50), new CharacterHealthSetup(12, 12, 60)),
                new InitializeCharacterCommand(observerId, "Observer Investigator", CombatStats(dex: 50), new CharacterHealthSetup(12, 12, 60))
            ]));
        Assert.True(initialized.IsSuccess);
        var memberCharId = initialized.Value!.Characters.Single(character => character.OwnerPlayerId == memberId).CharacterId;

        var started = await coordinator.StartCombatAsync(new StartCombatCommand(
            roomId,
            hostId,
            1,
            [memberCharId],
            [Opponent(dex: 90)])
        {
            EncounterId = "warehouse-ambush"
        });
        Assert.True(started.IsSuccess);
        var state = started.Value!.State;

        var hostProjection = GameProjection.Build(state, hostId, isHost: true);
        Assert.Null(hostProjection.LastCheck);
        Assert.NotNull(hostProjection.Combat);
        Assert.Equal("warehouse-ambush", hostProjection.Combat!.EncounterId);
        Assert.Equal(state.Combat!.CombatId, hostProjection.Combat.CombatId);
        Assert.Null(hostProjection.Combat.ViewerActions);
        Assert.Null(hostProjection.Combat.LastExchange);
        Assert.Null(hostProjection.Combat.LastDamage);
        Assert.All(hostProjection.Combat.Participants, participant =>
        {
            Assert.False(participant.ViewerOwned);
            Assert.Null(participant.Stats);
        });
        Assert.All(hostProjection.Characters, character =>
        {
            Assert.Empty(character.CheckValues);
            Assert.Null(character.Health);
        });

        var nonHostObserverProjection = GameProjection.Build(state, observerId, isHost: false);
        Assert.Null(nonHostObserverProjection.Combat);

        var memberProjection = GameProjection.Build(state, memberId, isHost: false);
        Assert.NotNull(memberProjection.Combat);
        Assert.Single(memberProjection.Combat!.Participants, participant => participant.ViewerOwned && participant.Stats is not null);
    }

    private static IReadOnlyDictionary<string, int> CombatStats(int dex) => new Dictionary<string, int>
    {
        ["spotHidden"] = 60,
        ["dex"] = dex,
        ["fighting_brawl"] = 50,
        ["dodge"] = 35,
        ["str"] = 55,
        ["siz"] = 55
    };

    private static OpponentDefinition Opponent(int dex, string label = "Cultist") => new(
        label,
        dex,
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
}
