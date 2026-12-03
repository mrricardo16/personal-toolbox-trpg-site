using Trpg.Multiplayer.Api.Rooms;
using Trpg.Multiplayer.Api.Scenario;

namespace Trpg.Multiplayer.Api.Gameplay;

public sealed partial class GameCoordinator
{
    private InvestigationSearchResult SearchScenario(
        InvestigationSearchCommand command, RoomSession room, MultiplayerGameState state,
        ScenarioGameState scenario, CharacterState character)
    {
        if (investigationFaultedRooms.ContainsKey(command.RoomId))
        {
            return InvestigationSearchResult.Failure(InvestigationSearchErrorCode.ConsistencyFailure);
        }

        if (state.Revision != command.ExpectedGameRevision)
        {
            return InvestigationSearchResult.Failure(InvestigationSearchErrorCode.StaleGameRevision, state.Revision);
        }

        if (state.Combat is { Active: true })
        {
            return InvestigationSearchResult.Failure(InvestigationSearchErrorCode.CombatActive);
        }

        var progress = scenario.Progression;
        if (!scenario.Package.Definition.TryGetScene(progress.CurrentSceneId, out var scene)
            || scene is null || scene.IsEnding)
        {
            return InvestigationSearchResult.Failure(InvestigationSearchErrorCode.InvalidIntent);
        }

        var action = scene.Actions.SingleOrDefault(action => action.ActionId == command.ActionId);
        if (action is null)
        {
            return InvestigationSearchResult.Failure(InvestigationSearchErrorCode.InvalidIntent);
        }

        var checkKey = ScenarioSkillCatalog.ToRuntimeCheckKey(action.SkillId);
        if (!InvestigationDefinition.IsCharacterHealthyForInvestigation(character)
            || !character.CheckValues.TryGetValue(checkKey, out var target)
            || target is < 1 or > 100)
        {
            return InvestigationSearchResult.Failure(InvestigationSearchErrorCode.CharacterNotEligible);
        }

        if (progress.HasAttempted(command.PlayerId, scene.SceneId, action.ActionId))
        {
            return InvestigationSearchResult.Failure(InvestigationSearchErrorCode.AlreadyAttempted);
        }

        if (progress.Attempts.Count >= ScenarioLimits.MaxTotalAttempts)
        {
            return InvestigationSearchResult.Failure(InvestigationSearchErrorCode.CapacityReached);
        }

        // Mark the room before spending RNG. A failed or uncertain CAS must never permit a reroll.
        var nextRevision = checked(state.Revision + 1);
        var caller = ScenarioCallerContext.ForMember(command.RoomId, command.PlayerId);
        investigationFaultedRooms.TryAdd(command.RoomId, 0);
        MultiplayerGameState replacement;
        try
        {
            var dice = diceRoller.RollPercentile(0, 0);
            var resolution = checkEngine.Resolve(new CheckResolutionInput(target, action.Difficulty, 0, 0, dice.SelectedRoll));
            var check = new GameCheckRecord(Guid.NewGuid(), command.PlayerId, character.CharacterId, checkKey,
                resolution.Target, resolution.Roll, resolution.SuccessLevel, resolution.Passed, nextRevision, DateTimeOffset.UtcNow);
            var outcome = ScenarioCheckOutcomeAdapter.FromServerCheck(check, resolution);
            var mutation = ScenarioEngine.ApplyActionAttempt(scenario.Package, progress, new ScenarioActionAttemptCommand(
                caller, character.CharacterId, progress.ProgressionRevision, scene.SceneId, action.ActionId, outcome));
            if (!mutation.IsSuccess || mutation.State is null)
            {
                throw new InvestigationCommitInvariantException("Scenario rejected a prevalidated action after RNG.");
            }

            replacement = ReplaceScenario(state, scenario with { Progression = mutation.State }, nextRevision);
            if (!stateStore.TryReplace(state, replacement))
            {
                throw new InvestigationCommitInvariantException("Scenario action failed to commit after RNG.");
            }
        }
        catch (Exception exception) when (exception is not InvestigationCommitInvariantException)
        {
            throw new InvestigationCommitInvariantException("Scenario action commit could not be confirmed after RNG.", exception);
        }

        investigationFaultedRooms.TryRemove(command.RoomId, out _);
        return InvestigationSearchResult.Success(
            GameProjection.Build(replacement, command.PlayerId, room.HostPlayerId == command.PlayerId));
    }

    private InvestigationTravelResult TravelScenario(
        InvestigationTravelCommand command, RoomSession room, MultiplayerGameState state,
        ScenarioGameState scenario, CharacterState character)
    {
        if (investigationFaultedRooms.ContainsKey(command.RoomId))
        {
            return InvestigationTravelResult.Failure(InvestigationTravelErrorCode.ConsistencyFailure);
        }

        if (state.Revision != command.ExpectedGameRevision)
        {
            return InvestigationTravelResult.Failure(InvestigationTravelErrorCode.StaleGameRevision, state.Revision);
        }

        if (state.Combat is { Active: true })
        {
            return InvestigationTravelResult.Failure(InvestigationTravelErrorCode.CombatActive);
        }

        if (!InvestigationDefinition.IsCharacterHealthyForInvestigation(character))
        {
            return InvestigationTravelResult.Failure(InvestigationTravelErrorCode.CharacterNotEligible);
        }

        // The existing game revision gate binds intent to this exact scenario revision and scene.
        // The character ownership check in TravelInvestigationCore applies to members and Host alike.
        var progress = scenario.Progression;
        var caller = ScenarioCallerContext.ForMember(command.RoomId, command.PlayerId);
        var mutation = ScenarioEngine.ApplySceneTransition(scenario.Package, progress, new ScenarioTransitionCommand(
            caller, character.CharacterId, progress.ProgressionRevision, progress.TransitionCount, progress.CurrentSceneId,
            command.ExitId));
        if (!mutation.IsSuccess || mutation.State is null)
        {
            // Locked and unknown exits are indistinguishable, including if an ID is guessed.
            return InvestigationTravelResult.Failure(InvestigationTravelErrorCode.InvalidIntent);
        }

        var replacement = ReplaceScenario(state, scenario with { Progression = mutation.State }, checked(state.Revision + 1));
        return CommitInvestigationTravel(command, room, state, replacement);
    }

    private static MultiplayerGameState ReplaceScenario(
        MultiplayerGameState current, ScenarioGameState scenario, long revision) =>
        new(current.RoomId, revision, current.Status, current.CreatedAt, current.Characters, current.LastCheck,
            current.Combat, current.Investigation, scenario);
}
