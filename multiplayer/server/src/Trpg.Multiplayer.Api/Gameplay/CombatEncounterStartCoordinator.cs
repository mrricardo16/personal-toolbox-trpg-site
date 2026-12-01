using Microsoft.Extensions.DependencyInjection;
using Trpg.Multiplayer.Api.Realtime;
using Trpg.Multiplayer.Api.Rooms;

namespace Trpg.Multiplayer.Api.Gameplay;

internal sealed record StartCombatRequest(
    long ExpectedGameRevision,
    Guid RequestId,
    string EncounterId,
    IReadOnlyList<Guid> CharacterIds);

internal enum CombatStartError
{
    InvalidIntent,
    RoomNotFound,
    RoomClosed,
    NotMember,
    NotHost,
    GameNotFound,
    EncounterNotFound,
    StaleGameRevision,
    CombatAlreadyActive,
    InvalidRoster,
    RequestIdConflict,
    RequestInProgress,
    RequestRecoveryExpired,
    RequestStoreFull,
    CombatConsistencyFailure
}

internal sealed record CombatStartResult(GameSnapshot? Snapshot, CombatStartError? Error, long? CurrentGameRevision = null)
{
    public bool IsSuccess => Error is null;

    public static CombatStartResult Success(GameSnapshot snapshot) => new(snapshot, null);

    public static CombatStartResult Failure(CombatStartError error, long? currentGameRevision = null) =>
        new(null, error, currentGameRevision);
}

internal interface ICombatEncounterStartCoordinator
{
    Task<CombatStartResult> StartAsync(Guid roomId, Guid hostPlayerId, StartCombatRequest request);
}

internal sealed class CombatEncounterStartCoordinator : ICombatEncounterStartCoordinator
{
    private const int MaximumContinuationAttempts = 3;
    private readonly ICombatEncounterCatalog catalog;
    private readonly IInternalCombatResolutionCoordinator combat;
    private readonly ICombatContinuationCoordinator continuation;
    private readonly IGameCoordinator games;
    private readonly IGameRealtimeNotifier notifier;
    private readonly IGameStateStore states;
    private readonly CombatStartOperationStore operations;
    private readonly IRoomStore? rooms;
    private readonly Func<DateTimeOffset> utcNow;

    [ActivatorUtilitiesConstructor]
    public CombatEncounterStartCoordinator(
        ICombatEncounterCatalog catalog,
        IInternalCombatResolutionCoordinator combat,
        ICombatContinuationCoordinator continuation,
        IGameCoordinator games,
        IGameRealtimeNotifier notifier,
        IGameStateStore states,
        CombatStartOperationStore operations,
        IRoomStore rooms)
        : this(catalog, combat, continuation, games, notifier, states, operations, rooms, null)
    {
    }

    internal CombatEncounterStartCoordinator(
        ICombatEncounterCatalog catalog,
        IInternalCombatResolutionCoordinator combat,
        ICombatContinuationCoordinator continuation,
        IGameCoordinator games,
        IGameRealtimeNotifier notifier,
        IGameStateStore states,
        CombatStartOperationStore operations,
        IRoomStore? rooms = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        this.catalog = catalog;
        this.combat = combat;
        this.continuation = continuation;
        this.games = games;
        this.notifier = notifier;
        this.states = states;
        this.operations = operations;
        this.rooms = rooms;
        this.utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<CombatStartResult> StartAsync(Guid roomId, Guid hostPlayerId, StartCombatRequest request)
    {
        var key = new CombatStartOperationKey(roomId, hostPlayerId, request.RequestId);
        var fingerprint = new CombatStartFingerprint(
            request.ExpectedGameRevision,
            request.EncounterId,
            Array.AsReadOnly(request.CharacterIds.ToArray()));
        var lease = operations.GetOrCreate(
            key,
            fingerprint,
            utcNow(),
            IsRoomClosedOrMissing);
        if (lease.Error is not null)
        {
            return CombatStartResult.Failure(MapStoreError(lease.Error.Value));
        }

        var operation = lease.Operation!;
        try
        {
            if (operation.Phase == CombatStartOperationPhase.Completed)
            {
                return CombatStartResult.Success(operation.CompletedSnapshot!);
            }

            if (operation.Phase == CombatStartOperationPhase.NoCommitTerminal)
            {
                return CombatStartResult.Failure(operation.TerminalError!.Value, operation.TerminalCurrentGameRevision);
            }

            if (operation.Phase == CombatStartOperationPhase.ConsistencyFailureTerminal)
            {
                return CombatStartResult.Failure(CombatStartError.CombatConsistencyFailure);
            }

            if (operation.Phase == CombatStartOperationPhase.AdvancedTerminal)
            {
                var latestRevision = states.TryGet(roomId, out var latestState) ? latestState?.Revision : null;
                return CombatStartResult.Failure(CombatStartError.StaleGameRevision, latestRevision);
            }

            if (operation.Phase == CombatStartOperationPhase.Expired)
            {
                return CombatStartResult.Failure(CombatStartError.RequestRecoveryExpired);
            }

            if (operation.Phase == CombatStartOperationPhase.Prepared)
            {
                if (!catalog.TryGet(request.EncounterId, out var encounter) || encounter is null)
                {
                    operations.MarkNoCommit(operation, CombatStartError.EncounterNotFound);
                    return CombatStartResult.Failure(CombatStartError.EncounterNotFound);
                }

                states.TryGet(roomId, out var beforeStart);
                try
                {
                    var started = await combat.StartCombatAsync(new StartCombatCommand(
                        roomId,
                        hostPlayerId,
                        request.ExpectedGameRevision,
                        request.CharacterIds,
                        encounter.Opponents)
                    {
                        EncounterId = encounter.EncounterId
                    });
                    if (!started.IsSuccess)
                    {
                        if (started.Error is null || !IsCanonicalState(roomId, beforeStart))
                        {
                            operations.MarkConsistencyFailure(operation);
                            return CombatStartResult.Failure(CombatStartError.CombatConsistencyFailure);
                        }

                        var error = MapGameError(started.Error.Code);
                        if (started.Error.Code == GameErrorCode.InvalidCombat
                            && states.TryGet(roomId, out var activeState)
                            && activeState?.Revision == request.ExpectedGameRevision
                            && activeState.Combat?.Active is true)
                        {
                            error = CombatStartError.CombatAlreadyActive;
                        }

                        var currentRevision = error == CombatStartError.StaleGameRevision
                            && states.TryGet(roomId, out var current)
                            ? current?.Revision
                            : null;
                        operations.MarkNoCommit(operation, error, currentRevision);
                        return CombatStartResult.Failure(error, currentRevision);
                    }

                    if (!started.Changed || started.Value is null
                        || !IsValidStartState(started.Value.State, roomId, request.ExpectedGameRevision + 1, encounter.EncounterId)
                        || !IsCanonicalState(roomId, started.Value.State))
                    {
                        operations.MarkConsistencyFailure(operation);
                        return CombatStartResult.Failure(CombatStartError.CombatConsistencyFailure);
                    }

                    operations.RecordCommittedState(operation, started.Value.State, publicationConfirmed: true);
                }
                catch (CommittedCombatTransitionException exception)
                {
                    if (!IsValidStartState(exception.State, roomId, request.ExpectedGameRevision + 1, encounter.EncounterId)
                        || !IsCanonicalState(roomId, exception.State))
                    {
                        operations.MarkConsistencyFailure(operation);
                        return CombatStartResult.Failure(CombatStartError.CombatConsistencyFailure);
                    }

                    operations.RecordCommittedState(operation, exception.State, publicationConfirmed: false);
                    return CombatStartResult.Failure(CombatStartError.RequestInProgress);
                }
                catch (Exception exception) when (IsKnownInvariantException(exception))
                {
                    operations.MarkConsistencyFailure(operation);
                    return CombatStartResult.Failure(CombatStartError.CombatConsistencyFailure);
                }
                catch
                {
                    // Unknown commit outcome must never be inferred from a newer canonical state.
                    if (IsCanonicalState(roomId, beforeStart))
                    {
                        return CombatStartResult.Failure(CombatStartError.RequestInProgress);
                    }

                    operations.MarkConsistencyFailure(operation);
                    return CombatStartResult.Failure(CombatStartError.CombatConsistencyFailure);
                }
            }

            if (operation.LastCommittedState is null)
            {
                operations.MarkConsistencyFailure(operation);
                return CombatStartResult.Failure(CombatStartError.CombatConsistencyFailure);
            }

            if (!TryVerifyExactCurrentState(roomId, operation, out var currentBeforeResume))
            {
                operations.MarkAdvancedTerminal(operation);
                return CombatStartResult.Failure(CombatStartError.StaleGameRevision, currentBeforeResume?.Revision);
            }

            if (!operation.PublicationConfirmed)
            {
                try
                {
                    await notifier.PublishGameSnapshotAsync(roomId);
                    operations.ConfirmPublication(operation);
                }
                catch (Exception exception) when (IsKnownInvariantException(exception))
                {
                    operations.MarkConsistencyFailure(operation);
                    return CombatStartResult.Failure(CombatStartError.CombatConsistencyFailure);
                }
                catch
                {
                    return CombatStartResult.Failure(CombatStartError.RequestInProgress);
                }

                if (!TryVerifyExactCurrentState(roomId, operation, out var currentAfterPublish))
                {
                    operations.MarkAdvancedTerminal(operation);
                    return CombatStartResult.Failure(CombatStartError.StaleGameRevision, currentAfterPublish?.Revision);
                }
            }

            if (operation.LastCommittedState.Combat is { Active: true } activeSession)
            {
                bool needsNpcContinuation;
                try
                {
                    var participantsById = CombatContinuationStateValidator.ValidateActiveStructure(operation.LastCommittedState);
                    var currentActor = participantsById[activeSession.Order[activeSession.TurnIndex].Value];
                    needsNpcContinuation = activeSession.PendingExchange is null && currentActor.Kind == "opponent";
                }
                catch (Exception exception) when (IsKnownInvariantException(exception))
                {
                    operations.MarkConsistencyFailure(operation);
                    return CombatStartResult.Failure(CombatStartError.CombatConsistencyFailure);
                }

                if (needsNpcContinuation)
                {
                    if (operation.ContinuationAttempts >= MaximumContinuationAttempts)
                    {
                        return CombatStartResult.Failure(CombatStartError.RequestInProgress);
                    }

                    operations.IncrementContinuationAttempts(operation);
                    try
                    {
                        var outcome = await continuation.ContinueAsync(
                            operation.LastCommittedState,
                            state =>
                            {
                                if (!MatchesNextOperationCheckpoint(state, roomId, operation)
                                    || !IsCanonicalState(roomId, state))
                                {
                                    throw new NpcCombatContinuationInvariantException(
                                        "Combat continuation checkpoint did not match the exact next canonical Start state.");
                                }

                                operations.RecordCommittedState(operation, state, publicationConfirmed: true);
                                return Task.CompletedTask;
                            });

                        if (!ReferenceEquals(outcome.State, operation.LastCommittedState)
                            || !IsCanonicalState(roomId, outcome.State))
                        {
                            operations.MarkConsistencyFailure(operation);
                            return CombatStartResult.Failure(CombatStartError.CombatConsistencyFailure);
                        }

                    }
                    catch (CommittedCombatTransitionException exception)
                    {
                        if (!MatchesNextOperationCheckpoint(exception.State, roomId, operation)
                            || !IsCanonicalState(roomId, exception.State))
                        {
                            operations.MarkConsistencyFailure(operation);
                            return CombatStartResult.Failure(CombatStartError.CombatConsistencyFailure);
                        }

                        operations.RecordCommittedState(operation, exception.State, publicationConfirmed: false);
                        return CombatStartResult.Failure(CombatStartError.RequestInProgress);
                    }
                    catch (Exception exception) when (IsKnownInvariantException(exception))
                    {
                        operations.MarkConsistencyFailure(operation);
                        return CombatStartResult.Failure(CombatStartError.CombatConsistencyFailure);
                    }
                    catch
                    {
                        if (TryVerifyExactCurrentState(roomId, operation, out _))
                        {
                            return CombatStartResult.Failure(CombatStartError.RequestInProgress);
                        }

                        operations.MarkConsistencyFailure(operation);
                        return CombatStartResult.Failure(CombatStartError.CombatConsistencyFailure);
                    }
                }
            }

            if (operation.LastCommittedState.Combat is { Active: true } postContinuationSession)
            {
                try
                {
                    var participantsById = CombatContinuationStateValidator.ValidateActiveStructure(operation.LastCommittedState);
                    var actor = participantsById[postContinuationSession.Order[postContinuationSession.TurnIndex].Value];
                    if (actor.Kind == "opponent" && postContinuationSession.PendingExchange is null)
                    {
                        return CombatStartResult.Failure(CombatStartError.RequestInProgress);
                    }
                }
                catch (Exception exception) when (IsKnownInvariantException(exception))
                {
                    operations.MarkConsistencyFailure(operation);
                    return CombatStartResult.Failure(CombatStartError.CombatConsistencyFailure);
                }
            }

            if (!TryVerifyExactCurrentState(roomId, operation, out var currentBeforeProjection))
            {
                operations.MarkAdvancedTerminal(operation);
                return CombatStartResult.Failure(CombatStartError.StaleGameRevision, currentBeforeProjection?.Revision);
            }

            GameResult<GameSnapshot> projection;
            try
            {
                projection = await games.GetProjectionAsync(roomId, hostPlayerId);
            }
            catch (Exception exception) when (IsKnownInvariantException(exception))
            {
                operations.MarkConsistencyFailure(operation);
                return CombatStartResult.Failure(CombatStartError.CombatConsistencyFailure);
            }
            catch
            {
                return CombatStartResult.Failure(CombatStartError.RequestInProgress);
            }

            if (!projection.IsSuccess || projection.Value is null)
            {
                return CombatStartResult.Failure(MapGameError(projection.Error!.Code));
            }

            if (!TryVerifyExactCurrentState(roomId, operation, out var currentAfterProjection)
                || !MatchesProjectionCheckpoint(projection.Value, operation.LastCommittedState, roomId, operation.CombatId))
            {
                operations.MarkAdvancedTerminal(operation);
                return CombatStartResult.Failure(
                    CombatStartError.StaleGameRevision,
                    currentAfterProjection?.Revision ?? projection.Value.Revision);
            }

            operations.MarkCompleted(operation, projection.Value);
            return CombatStartResult.Success(projection.Value);
        }
        finally
        {
            operations.Release(operation);
        }
    }

    private bool IsRoomClosedOrMissing(Guid roomId) =>
        rooms is not null
        && (!rooms.TryGet(roomId, out var room) || room is null || room.Status == RoomStatus.Closed);

    private bool TryVerifyExactCurrentState(
        Guid roomId,
        CombatStartOperation operation,
        out MultiplayerGameState? current)
    {
        current = null;
        var expected = operation.LastCommittedState;
        if (expected is null || !states.TryGet(roomId, out current) || current is null)
        {
            return false;
        }

        if (!ReferenceEquals(current, expected)
            || current.RoomId != roomId
            || expected.RoomId != roomId
            || current.Revision != expected.Revision)
        {
            return false;
        }

        if (operation.CombatId is not null)
        {
            if (current.Combat is null
                || expected.Combat is null
                || !ReferenceEquals(current.Combat, expected.Combat)
                || current.Combat.CombatId != operation.CombatId.Value
                || expected.Combat.CombatId != operation.CombatId.Value)
            {
                return false;
            }
        }
        else if (!ReferenceEquals(current.Combat, expected.Combat))
        {
            return false;
        }

        return true;
    }

    private static bool IsValidStartState(
        MultiplayerGameState? state,
        Guid roomId,
        long expectedRevision,
        string encounterId)
    {
        if (state is null
            || state.RoomId != roomId
            || state.Revision != expectedRevision
            || state.Combat is not { Active: true } session
            || session.CombatId == Guid.Empty
            || !string.Equals(session.EncounterId, encounterId, StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            _ = CombatContinuationStateValidator.ValidateActiveStructure(state);
            return true;
        }
        catch (NpcCombatContinuationInvariantException)
        {
            return false;
        }
    }

    private bool IsCanonicalState(Guid roomId, MultiplayerGameState? expected)
    {
        states.TryGet(roomId, out var current);
        return ReferenceEquals(current, expected);
    }

    private static bool MatchesNextOperationCheckpoint(
        MultiplayerGameState? state,
        Guid roomId,
        CombatStartOperation operation) =>
        state is not null
        && operation.LastCommittedState is { } previous
        && operation.CombatId is { } combatId
        && state.RoomId == roomId
        && state.Revision == previous.Revision + 1
        && state.Combat?.CombatId == combatId;

    private static bool MatchesProjectionCheckpoint(
        GameSnapshot snapshot,
        MultiplayerGameState checkpoint,
        Guid roomId,
        Guid? expectedCombatId)
    {
        if (snapshot.RoomId != roomId || snapshot.Revision != checkpoint.Revision)
        {
            return false;
        }

        if (expectedCombatId is not null)
        {
            if (snapshot.Combat is null || snapshot.Combat.CombatId != expectedCombatId.Value)
            {
                return false;
            }
        }
        else if (checkpoint.Combat is not null && snapshot.Combat?.CombatId != checkpoint.Combat.CombatId)
        {
            return false;
        }

        return true;
    }

    private static bool IsKnownInvariantException(Exception exception) =>
        exception is NpcCombatContinuationInvariantException
            or CombatDamageStateInvariantException
            or CombatDamageCommitInvariantException
            or PlayerCombatIntentInvariantException;

    private static CombatStartError MapStoreError(CombatStartOperationStoreError error) => error switch
    {
        CombatStartOperationStoreError.RequestIdConflict => CombatStartError.RequestIdConflict,
        CombatStartOperationStoreError.RequestInProgress => CombatStartError.RequestInProgress,
        CombatStartOperationStoreError.RequestRecoveryExpired => CombatStartError.RequestRecoveryExpired,
        CombatStartOperationStoreError.RequestStoreFull => CombatStartError.RequestStoreFull,
        _ => CombatStartError.CombatConsistencyFailure
    };

    private static CombatStartError MapGameError(GameErrorCode code) => code switch
    {
        GameErrorCode.RoomNotFound => CombatStartError.RoomNotFound,
        GameErrorCode.RoomClosed => CombatStartError.RoomClosed,
        GameErrorCode.NotMember => CombatStartError.NotMember,
        GameErrorCode.NotHost => CombatStartError.NotHost,
        GameErrorCode.GameNotFound => CombatStartError.GameNotFound,
        GameErrorCode.StateConflict => CombatStartError.StaleGameRevision,
        GameErrorCode.CombatAlreadyActive => CombatStartError.CombatAlreadyActive,
        GameErrorCode.InvalidParticipant => CombatStartError.InvalidRoster,
        GameErrorCode.InvalidCombat => CombatStartError.InvalidRoster,
        _ => CombatStartError.CombatConsistencyFailure
    };
}
