using Trpg.Multiplayer.Api.Scenario;

namespace Trpg.Multiplayer.Api.Gameplay;

public sealed record CharacterSnapshot(
    Guid CharacterId,
    Guid OwnerPlayerId,
    string Name,
    IReadOnlyDictionary<string, int> CheckValues,
    CharacterHealthSnapshot? Health);

public sealed record CharacterHealthSnapshot(
    int CurrentHp,
    int MaxHp,
    bool MajorWound,
    bool Unconscious,
    bool Dying,
    bool Dead,
    bool Stabilized);

public sealed record GameSnapshot(
    Guid RoomId,
    long Revision,
    string Status,
    DateTimeOffset CreatedAt,
    IReadOnlyList<CharacterSnapshot> Characters,
    GameCheckRecord? LastCheck = null,
    CombatSnapshot? Combat = null,
    InvestigationSnapshot? Investigation = null,
    ScenarioViewerProjection? Scenario = null);

public static class GameProjection
{
    private static readonly ScenarioProgressionEngine ScenarioEngine = new();

    public static GameSnapshot Build(MultiplayerGameState state, Guid viewerPlayerId, bool isHost = false)
    {
        return new GameSnapshot(
            state.RoomId,
            state.Revision,
            state.Status.ToString(),
            state.CreatedAt,
            state.Characters
                .Select(character => new CharacterSnapshot(
                    character.CharacterId,
                    character.OwnerPlayerId,
                    character.Name,
                    character.OwnerPlayerId == viewerPlayerId
                        ? new Dictionary<string, int>(character.CheckValues, StringComparer.OrdinalIgnoreCase)
                        : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
                    character.OwnerPlayerId == viewerPlayerId
                        ? new CharacterHealthSnapshot(
                            character.Health.CurrentHp,
                            character.Health.MaxHp,
                            character.Health.MajorWound,
                            character.Health.Unconscious,
                            character.Health.Dying,
                            character.Health.Dead,
                            character.Health.Stabilized is not null)
                        : null))
                .ToArray(),
            IsHostObserver(state.Combat, viewerPlayerId, isHost) ? null : state.LastCheck,
            BuildCombat(state.Combat, viewerPlayerId, isHost),
            state.Scenario is null ? BuildInvestigation(state, viewerPlayerId) : null,
            BuildScenario(state, viewerPlayerId, isHost));
    }

    private static ScenarioViewerProjection? BuildScenario(MultiplayerGameState state, Guid viewerPlayerId, bool isHost)
    {
        if (state.Scenario is not { } scenario || viewerPlayerId == Guid.Empty)
        {
            return null;
        }

        var caller = isHost
            ? ScenarioCallerContext.ForHost(state.RoomId, viewerPlayerId)
            : ScenarioCallerContext.ForMember(state.RoomId, viewerPlayerId);
        var ownedCharacter = state.Characters.SingleOrDefault(character => character.OwnerPlayerId == viewerPlayerId);
        var projection = ScenarioEngine.BuildViewerProjection(
            scenario.Package, scenario.Progression, caller,
            ownedCharacter is not null && InvestigationDefinition.IsCharacterHealthyForInvestigation(ownedCharacter),
            state.Combat is { Active: true }).Projection;
        return projection is null || ownedCharacter is null
            ? projection
            : projection with
            {
                AvailableActions = projection.AvailableActions
                    .Where(action => ownedCharacter.CheckValues.TryGetValue(action.RuntimeCheckKey, out var target) && target is >= 1 and <= 100)
                    .ToArray()
            };
    }

    private static InvestigationSnapshot? BuildInvestigation(MultiplayerGameState state, Guid viewerPlayerId)
    {
        var ownedCharacters = state.Characters
            .Where(character => character.OwnerPlayerId == viewerPlayerId)
            .ToArray();
        if (ownedCharacters.Length == 0)
        {
            return null;
        }

        if (!InvestigationDefinition.TryGetScene(state.Investigation.SceneId, out var currentScene)
            || currentScene is null)
        {
            return null;
        }

        var hasAttemptedCurrentScene = state.Investigation.HasAttemptedInScene(viewerPlayerId, currentScene.SceneId)
            || state.Investigation.HasAttempted(viewerPlayerId, currentScene.Action.ActionId);
        IReadOnlyList<InvestigationActionSnapshot> availableActions;
        if (state.Combat is not { Active: true }
            && !hasAttemptedCurrentScene
            && state.Investigation.CountAttemptsInScene(currentScene.SceneId) < InvestigationDefinition.MaxAttempts
            && state.Investigation.Attempts.Count < InvestigationDefinition.MaxTotalAttempts)
        {
            var action = currentScene.Action;
            availableActions = Array.AsReadOnly(
                ownedCharacters
                    .Where(character => InvestigationDefinition.TryGetEligibleTarget(character, action, out _))
                    .Select(character => new InvestigationActionSnapshot(
                        action.ActionId,
                        action.Label,
                        character.CharacterId))
                    .ToArray());
        }
        else
        {
            availableActions = Array.Empty<InvestigationActionSnapshot>();
        }

        IReadOnlyList<InvestigationExitSnapshot> availableExits;
        if (state.Combat is not { Active: true } && currentScene.Exits.Count > 0)
        {
            availableExits = Array.AsReadOnly(
                currentScene.Exits
                    .SelectMany(exit => ownedCharacters
                        .Where(InvestigationDefinition.IsCharacterHealthyForInvestigation)
                        .Select(character => new InvestigationExitSnapshot(
                            exit.ExitId,
                            exit.Label,
                            character.CharacterId,
                            exit.DestinationSceneId)))
                    .ToArray());
        }
        else
        {
            availableExits = Array.Empty<InvestigationExitSnapshot>();
        }

        var viewerAttempts = state.Investigation.GetAttemptsForPlayer(viewerPlayerId);
        var latestAttempt = viewerAttempts.Count > 0 ? viewerAttempts[^1] : null;
        var lastAttempt = latestAttempt is not null
            ? new InvestigationAttemptResultSnapshot(
                latestAttempt.ActionId,
                latestAttempt.Check.CheckId,
                latestAttempt.CharacterId,
                latestAttempt.Check.CheckKey,
                latestAttempt.Check.Target,
                latestAttempt.Check.Roll,
                latestAttempt.Check.SuccessLevel,
                latestAttempt.Check.Passed,
                latestAttempt.GameRevision,
                latestAttempt.ActionId == InvestigationDefinition.SearchDeskActionId
                    ? InvestigationDefinition.SearchDeskActionLabel
                    : InvestigationDefinition.SearchCratesActionLabel)
            : null;

        var discoveredClueArray = viewerAttempts
            .Where(attempt => attempt.DiscoveredClue is not null)
            .Select(attempt =>
            {
                var clue = attempt.DiscoveredClue!;
                return new InvestigationClueSnapshot(
                    clue.ClueId,
                    clue.Title,
                    clue.Text,
                    clue.SourceCheckId);
            })
            .ToArray();
        IReadOnlyList<InvestigationClueSnapshot> discoveredClues = discoveredClueArray.Length > 0
            ? Array.AsReadOnly(discoveredClueArray)
            : Array.Empty<InvestigationClueSnapshot>();

        return new InvestigationSnapshot(
            state.Investigation.SceneId,
            availableActions,
            lastAttempt,
            discoveredClues,
            availableExits,
            currentScene.SceneId == InvestigationDefinition.SceneId ? "仓库办公室" : "装卸区");
    }

    private static bool IsHostObserver(CombatSession? session, Guid viewerPlayerId, bool isHost) =>
        isHost && session is not null
        && session.Participants.All(participant => participant.OwnerPlayerId != viewerPlayerId);

    private static CombatSnapshot? BuildCombat(CombatSession? session, Guid viewerPlayerId, bool isHost)
    {
        if (session is null)
        {
            return null;
        }

        var viewerParticipantIds = session.Participants
            .Where(participant => participant.OwnerPlayerId == viewerPlayerId)
            .Select(participant => participant.ParticipantId.Value)
            .ToHashSet(StringComparer.Ordinal);
        if (viewerParticipantIds.Count == 0)
        {
            return isHost ? BuildHostObserverCombat(session) : null;
        }

        var currentActorParticipantId = session.Active && session.TurnIndex >= 0 && session.TurnIndex < session.Order.Count
            ? session.Order[session.TurnIndex].Value
            : null;
        return new CombatSnapshot(
            session.Active,
            session.Round,
            currentActorParticipantId,
            session.Participants
                .Select(participant => new CombatParticipantSnapshot(
                    participant.ParticipantId.Value,
                    participant.CharacterId,
                    participant.Label,
                    participant.Side,
                    participant.Active,
                    session.Active && participant.ParticipantId.Value == currentActorParticipantId,
                    participant.OwnerPlayerId == viewerPlayerId,
                    participant.OwnerPlayerId == viewerPlayerId
                        ? new CombatParticipantStatsSnapshot(participant.Dex, participant.Fighting, participant.Dodge)
                        : null))
                .ToArray(),
            session.LastExchange is null
                ? null
                : new CombatExchangeSnapshot(
                    session.LastExchange.Outcome,
                    session.LastExchange.WinnerParticipantId?.Value,
                    session.LastExchange.DamageDisposition is not null
                    && session.DamageDispositions.TryGetValue(session.LastExchange.ExchangeId, out var disposition)
                    && disposition.Status == DamageDispositionStatus.Pending),
            !session.Active || session.PendingExchange is null
                ? null
                : new CombatPendingSnapshot(
                    GetPendingRole(session.PendingExchange, viewerParticipantIds),
                    "awaiting_response"),
            BuildLastDamage(session.DamageDispositions),
            BuildViewerActions(session, viewerPlayerId, currentActorParticipantId),
            session.EncounterId,
            session.CombatId,
            ProjectEndReason(session));
    }

    private static CombatSnapshot BuildHostObserverCombat(CombatSession session)
    {
        var currentActorParticipantId = session.Active && session.TurnIndex >= 0 && session.TurnIndex < session.Order.Count
            ? session.Order[session.TurnIndex].Value
            : null;
        return new CombatSnapshot(
            session.Active,
            session.Round,
            currentActorParticipantId,
            session.Participants
                .Select(participant => new CombatParticipantSnapshot(
                    participant.ParticipantId.Value,
                    participant.CharacterId,
                    participant.Label,
                    participant.Side,
                    participant.Active,
                    session.Active && participant.ParticipantId.Value == currentActorParticipantId,
                    false,
                    null))
                .ToArray(),
            null,
            !session.Active || session.PendingExchange is null
                ? null
                : new CombatPendingSnapshot("observer", "awaiting_response"),
            null,
            null,
            session.EncounterId,
            session.CombatId,
            ProjectEndReason(session));
    }

    private static string? ProjectEndReason(CombatSession session) =>
        session.Active
            ? null
            : session.EndReason switch
            {
                "investigators_defeated" => "investigators_defeated",
                "opposition_defeated" => "opposition_defeated",
                "combat_ended_before_resolution" => "combat_ended_before_resolution",
                _ => null
            };

    private static CombatViewerActionsSnapshot? BuildViewerActions(
        CombatSession session,
        Guid viewerPlayerId,
        string? currentActorParticipantId)
    {
        if (!session.Active)
        {
            return null;
        }

        var hasProgressionBlocker = session.PendingExchange is not null
            || session.DamageDispositions.Values.Any(disposition => disposition.Status == DamageDispositionStatus.Pending);
        var currentActor = session.Participants.SingleOrDefault(
            participant => participant.ParticipantId.Value == currentActorParticipantId);
        var ownsCurrentInvestigator = currentActor is
        {
            Active: true,
            Kind: "investigator",
            CharacterId: Guid,
            OwnerPlayerId: Guid owner
        } && owner == viewerPlayerId;

        if (ownsCurrentInvestigator && !hasProgressionBlocker)
        {
            var eligibleTargets = session.Participants
                .Where(participant => participant.Active && participant.Side != currentActor!.Side)
                .Select(participant => participant.ParticipantId.Value)
                .ToArray();
            return new CombatViewerActionsSnapshot(
                currentActor!.CharacterId,
                eligibleTargets.Length > 0,
                true,
                eligibleTargets,
                null);
        }

        var pending = session.PendingExchange;
        var defender = pending is null
            ? null
            : session.Participants.SingleOrDefault(
                participant => participant.ParticipantId.Value == pending.DefenderParticipantId.Value);
        var ownsExactHumanDefender = pending is not null
            && defender is
            {
                Active: true,
                Kind: "investigator",
                CharacterId: Guid,
                OwnerPlayerId: Guid defenderOwner
            }
            && defenderOwner == viewerPlayerId
            && pending.DefenderOwnerPlayerId == viewerPlayerId;
        if (!ownsExactHumanDefender)
        {
            return null;
        }

        return new CombatViewerActionsSnapshot(
            null,
            false,
            false,
            [],
            new CombatPendingResponseSnapshot(
                pending!.ExchangeId,
                pending.AvailableResponses.Select(ToCombatResponseWireValue).ToArray()));
    }

    private static string ToCombatResponseWireValue(CombatResponse response) => response switch
    {
        CombatResponse.Dodge => "dodge",
        CombatResponse.FightBack => "fight_back",
        _ => throw new CombatDamageStateInvariantException("Unsupported canonical Combat response.")
    };

    private static CombatDamageSnapshot? BuildLastDamage(
        IReadOnlyDictionary<string, DamageDispositionState> damageDispositions)
    {
        var latest = damageDispositions.Values
            .Where(disposition => disposition.Status == DamageDispositionStatus.Consumed && disposition.Result is not null)
            .Select(disposition => disposition.Result!)
            .OrderByDescending(result => result.ResolvedAt)
            .ThenByDescending(result => result.ExchangeId, StringComparer.Ordinal)
            .FirstOrDefault();
        if (latest is null)
        {
            return null;
        }

        var outcome = latest.Outcome switch
        {
            CombatDamageOutcome.Applied => "applied",
            CombatDamageOutcome.TargetAlreadyIneligible => "target_already_ineligible",
            _ => throw new CombatDamageStateInvariantException(
                $"Combat damage exchange '{latest.ExchangeId}' has an unsupported canonical outcome.")
        };
        return new CombatDamageSnapshot(
            latest.ExchangeId,
            latest.OwnerParticipantId.Value,
            latest.TargetParticipantId.Value,
            outcome,
            latest.NetDamage,
            latest.TargetDefeated);
    }

    private static string GetPendingRole(
        PendingCombatExchange pendingExchange,
        IReadOnlySet<string> viewerParticipantIds)
    {
        if (viewerParticipantIds.Contains(pendingExchange.AttackerParticipantId.Value))
        {
            return "attacker";
        }

        return viewerParticipantIds.Contains(pendingExchange.DefenderParticipantId.Value)
            ? "defender"
            : "observer";
    }
}
