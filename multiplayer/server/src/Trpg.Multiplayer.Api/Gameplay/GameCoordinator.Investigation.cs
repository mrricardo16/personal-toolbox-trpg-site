namespace Trpg.Multiplayer.Api.Gameplay;

public sealed partial class GameCoordinator : IInternalInvestigationCoordinator
{
    Task<InvestigationSearchResult> IInternalInvestigationCoordinator.SearchAsync(InvestigationSearchCommand command) =>
        SearchInvestigationAsync(command);

    Task<InvestigationTravelResult> IInternalInvestigationCoordinator.TravelAsync(InvestigationTravelCommand command) =>
        TravelInvestigationAsync(command);

    internal async Task<InvestigationSearchResult> SearchInvestigationAsync(InvestigationSearchCommand command)
    {
        return await WithRoomLockAsync(command.RoomId, () => SearchInvestigationCore(command));
    }

    internal async Task<InvestigationTravelResult> TravelInvestigationAsync(InvestigationTravelCommand command)
    {
        return await WithRoomLockAsync(command.RoomId, () => TravelInvestigationCore(command));
    }

    private InvestigationSearchResult SearchInvestigationCore(InvestigationSearchCommand command)
    {
        if (command.ExpectedGameRevision <= 0
            || command.CharacterId == Guid.Empty
            || string.IsNullOrWhiteSpace(command.ActionId))
        {
            return InvestigationSearchResult.Failure(InvestigationSearchErrorCode.InvalidIntent);
        }

        var access = TryGetMember(command.RoomId, command.PlayerId, out var room);
        if (access is not null)
        {
            return InvestigationSearchResult.Failure(access.Value switch
            {
                GameErrorCode.RoomNotFound => InvestigationSearchErrorCode.RoomNotFound,
                GameErrorCode.RoomClosed => InvestigationSearchErrorCode.RoomClosed,
                _ => InvestigationSearchErrorCode.NotMember
            });
        }

        if (!stateStore.TryGet(command.RoomId, out var state) || state is null)
        {
            return InvestigationSearchResult.Failure(InvestigationSearchErrorCode.GameNotFound);
        }

        var character = state.Characters.SingleOrDefault(candidate => candidate.CharacterId == command.CharacterId);
        if (character is null)
        {
            return InvestigationSearchResult.Failure(InvestigationSearchErrorCode.CharacterNotFound);
        }

        if (character.OwnerPlayerId != command.PlayerId)
        {
            return InvestigationSearchResult.Failure(InvestigationSearchErrorCode.CharacterNotOwned);
        }

        if (state.Scenario is { } scenario)
        {
            return SearchScenario(command, room!, state, scenario, character);
        }

        if (!InvestigationDefinition.TryGetAction(command.ActionId, out _))
        {
            return InvestigationSearchResult.Failure(InvestigationSearchErrorCode.InvalidIntent);
        }

        if (investigationFaultedRooms.ContainsKey(command.RoomId))
        {
            return InvestigationSearchResult.Failure(InvestigationSearchErrorCode.ConsistencyFailure);
        }

        if (state.Revision != command.ExpectedGameRevision)
        {
            return InvestigationSearchResult.Failure(
                InvestigationSearchErrorCode.StaleGameRevision,
                state.Revision);
        }

        if (!InvestigationDefinition.TryGetActionForScene(state.Investigation.SceneId, command.ActionId, out var action)
            || action is null)
        {
            return InvestigationSearchResult.Failure(InvestigationSearchErrorCode.InvalidIntent);
        }

        if (state.Combat is { Active: true })
        {
            return InvestigationSearchResult.Failure(InvestigationSearchErrorCode.CombatActive);
        }

        if (!InvestigationDefinition.TryGetEligibleTarget(character, action, out var target))
        {
            return InvestigationSearchResult.Failure(InvestigationSearchErrorCode.CharacterNotEligible);
        }

        if (state.Investigation.HasAttempted(command.PlayerId, action.ActionId)
            || state.Investigation.HasAttemptedInScene(command.PlayerId, state.Investigation.SceneId))
        {
            return InvestigationSearchResult.Failure(InvestigationSearchErrorCode.AlreadyAttempted);
        }

        if (state.Investigation.CountAttemptsInScene(state.Investigation.SceneId) >= InvestigationDefinition.MaxAttempts
            || state.Investigation.Attempts.Count >= InvestigationDefinition.MaxTotalAttempts)
        {
            return InvestigationSearchResult.Failure(InvestigationSearchErrorCode.CapacityReached);
        }

        // Retain the fault marker until the exact commit is known to have succeeded.
        investigationFaultedRooms.TryAdd(command.RoomId, 0);
        MultiplayerGameState replacement;
        try
        {
            var dice = diceRoller.RollPercentile(action.BonusDice, action.PenaltyDice);
            var resolution = checkEngine.Resolve(new CheckResolutionInput(
                target,
                action.Difficulty,
                action.BonusDice,
                action.PenaltyDice,
                dice.SelectedRoll));
            var nextRevision = state.Revision + 1;
            var now = DateTimeOffset.UtcNow;
            var checkId = Guid.NewGuid();
            var checkRecord = new GameCheckRecord(
                checkId,
                command.PlayerId,
                character.CharacterId,
                action.CheckKey,
                resolution.Target,
                resolution.Roll,
                resolution.SuccessLevel,
                resolution.Passed,
                nextRevision,
                now);
            var discoveredClue = resolution.Passed
                ? new DiscoveredClueRecord(
                    action.ClueId,
                    action.ClueTitle,
                    action.ClueText,
                    checkId,
                    nextRevision,
                    now)
                : null;
            var attempt = new InvestigationAttemptRecord(
                command.PlayerId,
                character.CharacterId,
                action.ActionId,
                checkRecord,
                nextRevision,
                discoveredClue,
                now);
            var nextInvestigation = state.Investigation.WithAttempt(attempt);
            replacement = new MultiplayerGameState(
                state.RoomId,
                nextRevision,
                state.Status,
                state.CreatedAt,
                state.Characters,
                state.LastCheck,
                state.Combat,
                nextInvestigation);
            if (!stateStore.TryReplace(state, replacement))
            {
                throw new InvestigationCommitInvariantException(
                    "Investigation failed to commit after RNG; further investigation is blocked for this game.");
            }
        }
        catch (InvestigationCommitInvariantException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new InvestigationCommitInvariantException(
                "Investigation commit outcome is uncertain; further investigation is blocked for this game.", exception);
        }

        investigationFaultedRooms.TryRemove(command.RoomId, out _);

        return InvestigationSearchResult.Success(
            GameProjection.Build(replacement, command.PlayerId, room!.HostPlayerId == command.PlayerId));
    }

    private InvestigationTravelResult TravelInvestigationCore(InvestigationTravelCommand command)
    {
        if (command.ExpectedGameRevision <= 0
            || command.CharacterId == Guid.Empty
            || string.IsNullOrWhiteSpace(command.ExitId))
        {
            return InvestigationTravelResult.Failure(InvestigationTravelErrorCode.InvalidIntent);
        }

        var access = TryGetMember(command.RoomId, command.PlayerId, out var room);
        if (access is not null)
        {
            return InvestigationTravelResult.Failure(access.Value switch
            {
                GameErrorCode.RoomNotFound => InvestigationTravelErrorCode.RoomNotFound,
                GameErrorCode.RoomClosed => InvestigationTravelErrorCode.RoomClosed,
                _ => InvestigationTravelErrorCode.NotMember
            });
        }

        if (!stateStore.TryGet(command.RoomId, out var state) || state is null)
        {
            return InvestigationTravelResult.Failure(InvestigationTravelErrorCode.GameNotFound);
        }

        var character = state.Characters.SingleOrDefault(candidate => candidate.CharacterId == command.CharacterId);
        if (character is null)
        {
            return InvestigationTravelResult.Failure(InvestigationTravelErrorCode.CharacterNotFound);
        }

        if (character.OwnerPlayerId != command.PlayerId)
        {
            return InvestigationTravelResult.Failure(InvestigationTravelErrorCode.CharacterNotOwned);
        }

        if (state.Scenario is { } scenario)
        {
            return TravelScenario(command, room!, state, scenario, character);
        }

        if (!InvestigationDefinition.TryGetExit(command.ExitId, out _))
        {
            return InvestigationTravelResult.Failure(InvestigationTravelErrorCode.InvalidIntent);
        }

        if (state.Revision != command.ExpectedGameRevision)
        {
            return InvestigationTravelResult.Failure(
                InvestigationTravelErrorCode.StaleGameRevision,
                state.Revision);
        }

        if (!InvestigationDefinition.TryGetExitForScene(state.Investigation.SceneId, command.ExitId, out var exit)
            || exit is null)
        {
            return InvestigationTravelResult.Failure(InvestigationTravelErrorCode.InvalidIntent);
        }

        if (state.Combat is { Active: true })
        {
            return InvestigationTravelResult.Failure(InvestigationTravelErrorCode.CombatActive);
        }

        if (!InvestigationDefinition.IsCharacterHealthyForInvestigation(character))
        {
            return InvestigationTravelResult.Failure(InvestigationTravelErrorCode.CharacterNotEligible);
        }

        var nextInvestigation = state.Investigation.WithScene(exit.DestinationSceneId);
        var replacement = new MultiplayerGameState(
            state.RoomId,
            state.Revision + 1,
            state.Status,
            state.CreatedAt,
            state.Characters,
            state.LastCheck,
            state.Combat,
            nextInvestigation);

        return CommitInvestigationTravel(command, room!, state, replacement);
    }

    private InvestigationTravelResult CommitInvestigationTravel(
        InvestigationTravelCommand command,
        Rooms.RoomSession room,
        MultiplayerGameState state,
        MultiplayerGameState replacement)
    {
        bool replaced;
        try
        {
            replaced = stateStore.TryReplace(state, replacement);
        }
        catch (Exception exception)
        {
            throw new InvestigationCommitInvariantException(
                "Investigation travel commit outcome is uncertain.",
                exception);
        }

        if (!replaced)
        {
            try
            {
                if (stateStore.TryGet(command.RoomId, out var actualState) && actualState is not null)
                {
                    return actualState.Revision != command.ExpectedGameRevision
                        ? InvestigationTravelResult.Failure(
                            InvestigationTravelErrorCode.StaleGameRevision,
                            actualState.Revision)
                        : InvestigationTravelResult.Failure(
                            InvestigationTravelErrorCode.StateConflict,
                            actualState.Revision);
                }
            }
            catch (Exception exception)
            {
                throw new InvestigationCommitInvariantException(
                    "Investigation travel conflict state could not be confirmed.",
                    exception);
            }

            throw new InvestigationCommitInvariantException(
                "Investigation travel failed to commit and actual state could not be confirmed.");
        }

        return InvestigationTravelResult.Success(
            GameProjection.Build(replacement, command.PlayerId, room!.HostPlayerId == command.PlayerId));
    }
}
