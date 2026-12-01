using System.Text.Json;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Rooms;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Gameplay;

public sealed class CombatLifecycleProjectionTests
{
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task GameProjection_ActiveCombatSuppressesEndReasonEvenIfCanonicalFieldIsPopulated()
    {
        var fixture = await CreateActiveCombatFixtureAsync();
        var activeWithStrayReason = new MultiplayerGameState(
            fixture.State.RoomId,
            fixture.State.Revision,
            fixture.State.Status,
            fixture.State.CreatedAt,
            fixture.State.Characters,
            fixture.State.LastCheck,
            fixture.State.Combat! with { EndReason = "opposition_defeated" });

        var memberProjection = GameProjection.Build(activeWithStrayReason, fixture.MemberId, isHost: false);
        Assert.NotNull(memberProjection.Combat);
        Assert.True(memberProjection.Combat!.Active);
        Assert.Null(memberProjection.Combat.EndReason);
        Assert.NotNull(memberProjection.Combat.CurrentActorParticipantId);
        Assert.Single(memberProjection.Combat.Participants, participant => participant.Current);

        var hostProjection = GameProjection.Build(activeWithStrayReason, fixture.HostId, isHost: true);
        Assert.NotNull(hostProjection.Combat);
        Assert.True(hostProjection.Combat!.Active);
        Assert.Null(hostProjection.Combat.EndReason);
        Assert.NotNull(hostProjection.Combat.CurrentActorParticipantId);
        Assert.Single(hostProjection.Combat.Participants, participant => participant.Current);

        var unrelatedProjection = GameProjection.Build(activeWithStrayReason, fixture.UnrelatedMemberId, isHost: false);
        Assert.Null(unrelatedProjection.Combat);

        using var document = JsonDocument.Parse(JsonSerializer.Serialize(memberProjection, WebJsonOptions));
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("combat").GetProperty("endReason").ValueKind);
    }

    [Theory]
    [InlineData("investigators_defeated")]
    [InlineData("opposition_defeated")]
    [InlineData("combat_ended_before_resolution")]
    public async Task GameProjection_EndedCombatProjectsAllowlistedEndReasonAndClearsCurrentActorAndPending(string endReason)
    {
        var fixture = await CreateActiveCombatFixtureAsync();
        var endedState = BuildEndedState(fixture, endReason, includeFactsAndStrayPending: true);

        var memberProjection = GameProjection.Build(endedState, fixture.MemberId, isHost: false);
        Assert.NotNull(memberProjection.Combat);
        Assert.False(memberProjection.Combat!.Active);
        Assert.Equal(endReason, memberProjection.Combat.EndReason);
        Assert.Null(memberProjection.Combat.CurrentActorParticipantId);
        Assert.All(memberProjection.Combat.Participants, participant => Assert.False(participant.Current));
        Assert.Null(memberProjection.Combat.ViewerActions);
        Assert.Null(memberProjection.Combat.Pending);
        Assert.NotNull(memberProjection.Combat.LastExchange);
        Assert.NotNull(memberProjection.Combat.LastDamage);
        Assert.NotNull(memberProjection.LastCheck);

        // Underlying participant Active flags and owner Health remain untouched baseline facts.
        Assert.True(memberProjection.Combat.Participants.Single(p => p.CharacterId == fixture.MemberCharacterId).Active);
        Assert.False(memberProjection.Combat.Participants.Single(p => p.ParticipantId == "opponent:0").Active);
        var memberCharacter = memberProjection.Characters.Single(c => c.CharacterId == fixture.MemberCharacterId);
        Assert.NotNull(memberCharacter.Health);
        Assert.Equal(12, memberCharacter.Health!.CurrentHp);

        var hostProjection = GameProjection.Build(endedState, fixture.HostId, isHost: true);
        Assert.NotNull(hostProjection.Combat);
        Assert.False(hostProjection.Combat!.Active);
        Assert.Equal(endReason, hostProjection.Combat.EndReason);
        Assert.Null(hostProjection.Combat.CurrentActorParticipantId);
        Assert.All(hostProjection.Combat.Participants, participant =>
        {
            Assert.False(participant.Current);
            Assert.False(participant.ViewerOwned);
            Assert.Null(participant.Stats);
        });
        Assert.True(hostProjection.Combat.Participants.Single(p => p.CharacterId == fixture.MemberCharacterId).Active);
        Assert.False(hostProjection.Combat.Participants.Single(p => p.ParticipantId == "opponent:0").Active);
        Assert.Null(hostProjection.Combat.ViewerActions);
        Assert.Null(hostProjection.Combat.Pending);
        Assert.Null(hostProjection.Combat.LastExchange);
        Assert.Null(hostProjection.Combat.LastDamage);
        Assert.Null(hostProjection.LastCheck);
        Assert.All(hostProjection.Characters, character =>
        {
            Assert.Empty(character.CheckValues);
            Assert.Null(character.Health);
        });

        var unrelatedProjection = GameProjection.Build(endedState, fixture.UnrelatedMemberId, isHost: false);
        Assert.Null(unrelatedProjection.Combat);

        // Canonical state must not be rewritten by projection.
        Assert.Equal(0, endedState.Combat!.TurnIndex);
        Assert.Equal(endReason, endedState.Combat.EndReason);

        var wireJson = JsonSerializer.Serialize(memberProjection, WebJsonOptions);
        using var document = JsonDocument.Parse(wireJson);
        var combatElement = document.RootElement.GetProperty("combat");
        Assert.Equal(endReason, combatElement.GetProperty("endReason").GetString());
        Assert.Equal(JsonValueKind.Null, combatElement.GetProperty("currentActorParticipantId").ValueKind);
        Assert.DoesNotContain("endedAt", wireJson, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("OPPOSITION_DEFEATED")]
    [InlineData("internal_exception_detail")]
    [InlineData("host_aborted")]
    [InlineData("investigators_defeated ")]
    public async Task GameProjection_EndedCombatRejectsUnknownOrMissingEndReasonAsNull(string? rawEndReason)
    {
        var fixture = await CreateActiveCombatFixtureAsync();
        var endedState = BuildEndedState(fixture, rawEndReason, includeFactsAndStrayPending: false);

        var memberProjection = GameProjection.Build(endedState, fixture.MemberId, isHost: false);
        Assert.NotNull(memberProjection.Combat);
        Assert.False(memberProjection.Combat!.Active);
        Assert.Null(memberProjection.Combat.EndReason);
        Assert.Null(memberProjection.Combat.CurrentActorParticipantId);
        Assert.All(memberProjection.Combat.Participants, participant => Assert.False(participant.Current));
        Assert.Null(memberProjection.Combat.ViewerActions);
        Assert.Null(memberProjection.Combat.Pending);

        var hostProjection = GameProjection.Build(endedState, fixture.HostId, isHost: true);
        Assert.NotNull(hostProjection.Combat);
        Assert.False(hostProjection.Combat!.Active);
        Assert.Null(hostProjection.Combat.EndReason);
        Assert.Null(hostProjection.Combat.CurrentActorParticipantId);
        Assert.All(hostProjection.Combat.Participants, participant =>
        {
            Assert.False(participant.Current);
            Assert.False(participant.ViewerOwned);
            Assert.Null(participant.Stats);
        });
        Assert.Null(hostProjection.Combat.ViewerActions);
        Assert.Null(hostProjection.Combat.Pending);
        Assert.Null(hostProjection.Combat.LastExchange);
        Assert.Null(hostProjection.Combat.LastDamage);
        Assert.Null(hostProjection.LastCheck);

        var unrelatedProjection = GameProjection.Build(endedState, fixture.UnrelatedMemberId, isHost: false);
        Assert.Null(unrelatedProjection.Combat);

        if (!string.IsNullOrWhiteSpace(rawEndReason))
        {
            Assert.DoesNotContain(rawEndReason, JsonSerializer.Serialize(memberProjection, WebJsonOptions), StringComparison.Ordinal);
            Assert.DoesNotContain(rawEndReason, JsonSerializer.Serialize(hostProjection, WebJsonOptions), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task GameProjection_EndedCombatDoesNotDeriveEndReasonFromParticipantFlags()
    {
        var fixture = await CreateActiveCombatFixtureAsync();
        var endedState = BuildEndedState(fixture, endReason: null, includeFactsAndStrayPending: true);

        // Opponent is inactive while investigator is active, yet canonical EndReason is null: projection must not infer outcome.
        Assert.True(endedState.Combat!.Participants.Single(p => p.CharacterId == fixture.MemberCharacterId).Active);
        Assert.False(endedState.Combat.Participants.Single(p => p.ParticipantId.Value == "opponent:0").Active);

        var memberProjection = GameProjection.Build(endedState, fixture.MemberId, isHost: false);
        var hostProjection = GameProjection.Build(endedState, fixture.HostId, isHost: true);
        Assert.Null(memberProjection.Combat!.EndReason);
        Assert.Null(hostProjection.Combat!.EndReason);
    }

    private static async Task<CombatFixture> CreateActiveCombatFixtureAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var roomId = Guid.NewGuid();
        var hostId = Guid.NewGuid();
        var memberId = Guid.NewGuid();
        var unrelatedMemberId = Guid.NewGuid();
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
                new RoomPlayer(unrelatedMemberId, "Observer", false, true, true)
            ]));
        var states = new InMemoryGameStateStore();
        var coordinator = new GameCoordinator(rooms, states);

        var initialized = await coordinator.InitializeAsync(new InitializeGameCommand(
            roomId,
            hostId,
            [
                new InitializeCharacterCommand(memberId, "Member Investigator", CombatStats(dex: 80), new CharacterHealthSetup(12, 12, 60)),
                new InitializeCharacterCommand(unrelatedMemberId, "Unrelated Investigator", CombatStats(dex: 50), new CharacterHealthSetup(12, 12, 60))
            ]));
        Assert.True(initialized.IsSuccess);
        var memberCharacterId = initialized.Value!.Characters.Single(c => c.OwnerPlayerId == memberId).CharacterId;

        var started = await coordinator.StartCombatAsync(new StartCombatCommand(
            roomId,
            hostId,
            1,
            [memberCharacterId],
            [Opponent(dex: 50)])
        {
            EncounterId = "warehouse-ambush"
        });
        Assert.True(started.IsSuccess);
        return new CombatFixture(started.Value!.State, hostId, memberId, unrelatedMemberId, memberCharacterId, now);
    }

    private static MultiplayerGameState BuildEndedState(
        CombatFixture fixture,
        string? endReason,
        bool includeFactsAndStrayPending)
    {
        var combat = fixture.State.Combat!;
        var memberParticipantId = combat.Participants.Single(p => p.CharacterId == fixture.MemberCharacterId).ParticipantId;
        var opponentParticipantId = new CombatParticipantId("opponent:0");
        var updatedParticipants = combat.Participants
            .Select(p => p.ParticipantId == opponentParticipantId ? p with { Active = false } : p)
            .ToArray();

        CombatExchange? lastExchange = null;
        PendingCombatExchange? strayPending = null;
        IReadOnlyDictionary<string, DamageDispositionState> dispositions = combat.DamageDispositions;
        GameCheckRecord? lastCheck = new(
            Guid.NewGuid(),
            fixture.MemberId,
            fixture.MemberCharacterId,
            "spotHidden",
            60,
            25,
            "hard",
            true,
            fixture.State.Revision,
            fixture.Now);

        if (includeFactsAndStrayPending)
        {
            const string exchangeId = "ended-exchange-1";
            var damageResult = new CombatDamageResult(
                exchangeId,
                memberParticipantId,
                opponentParticipantId,
                CombatDamageMode.InitiatorExtremeEligible,
                CombatDamageOutcome.Applied,
                "unarmed",
                "1d3",
                null,
                null,
                3,
                0,
                3,
                2,
                0,
                true,
                true,
                fixture.Now);
            var disposition = new DamageDispositionState(
                new DamageDispositionData(exchangeId, memberParticipantId, opponentParticipantId, CombatDamageMode.InitiatorExtremeEligible, fixture.State.Revision),
                DamageDispositionStatus.Consumed,
                damageResult);
            lastExchange = new CombatExchange(
                exchangeId,
                combat.Round,
                0,
                memberParticipantId,
                opponentParticipantId,
                CombatResponse.Dodge,
                new CheckResolutionResult(20, 50, "regular", 50, "hard", true, false, false),
                new CheckResolutionResult(90, 35, "regular", 35, "failure", false, false, false),
                0,
                0,
                1,
                "attacker_hits",
                memberParticipantId,
                disposition,
                fixture.Now);
            dispositions = new Dictionary<string, DamageDispositionState>(StringComparer.Ordinal)
            {
                [exchangeId] = disposition
            };
            strayPending = new PendingCombatExchange(
                "stray-pending-1",
                combat.Round,
                0,
                opponentParticipantId,
                memberParticipantId,
                fixture.MemberId,
                [CombatResponse.Dodge, CombatResponse.FightBack],
                0,
                fixture.State.Revision,
                fixture.Now);
        }

        return new MultiplayerGameState(
            fixture.State.RoomId,
            fixture.State.Revision + 1,
            fixture.State.Status,
            fixture.State.CreatedAt,
            fixture.State.Characters,
            lastCheck,
            combat with
            {
                Active = false,
                TurnIndex = 0,
                Participants = updatedParticipants,
                PendingExchange = strayPending,
                LastExchange = lastExchange,
                DamageDispositions = dispositions,
                EndedAt = fixture.Now,
                EndReason = endReason
            });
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

    private sealed record CombatFixture(
        MultiplayerGameState State,
        Guid HostId,
        Guid MemberId,
        Guid UnrelatedMemberId,
        Guid MemberCharacterId,
        DateTimeOffset Now);
}
