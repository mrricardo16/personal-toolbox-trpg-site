using Trpg.Multiplayer.Api.Ai.Context;
using Trpg.Multiplayer.Api.Ai.Gateway;
using Trpg.Multiplayer.Api.Ai.Narrative;
using Trpg.Multiplayer.Api.Ai.Proposals;
using Trpg.Multiplayer.Api.Ai.Scheduling;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Rooms;

namespace Trpg.Multiplayer.Api.Ai.Runtime;

/// <summary>
/// Server-side Phase 3H narrative orchestration core.
/// Serializes validation, declaration acceptance, explicit Host generation, lifecycle invalidation,
/// and terminal commit through <see cref="RoomMutationDeliveryGate"/> while executing provider
/// completions strictly outside the room gate with 1-per-room and 8-global physical concurrency caps.
/// Never mutates canonical gameplay state and never automatically retries failed completions.
/// </summary>
internal sealed class AiNarrativeRuntimeOrchestrator : IAiNarrativeRuntimeOrchestrator
{
    private readonly IRoomStore _roomStore;
    private readonly IGameStateStore _gameStateStore;
    private readonly RoomMutationDeliveryGate _mutationGate;
    private readonly IAiNarrativeCompletionExecutor? _completionExecutor;
    private readonly IRoomCredentialStore? _credentials;
    private readonly IAiCompletionGateway? _gateway;
    private readonly IPlayerSessionStore? _sessions;
    private readonly NarrativeChangeNotifier? _notifier;
    private readonly IAiNarrativeContextBuilder _contextBuilder;
    private readonly IAiNarrativeBatchScheduler _batchScheduler;
    private readonly IAiNarrativeProposalValidator _proposalValidator;
    private readonly AiNarrativeRuntimeOptions _options;
    private readonly SemaphoreSlim _globalConcurrencyGate;
    private readonly object _roomsLock = new();
    private readonly Dictionary<Guid, RoomRuntimeState> _rooms = new();

    public AiNarrativeRuntimeOrchestrator(
        IRoomStore roomStore,
        IGameStateStore gameStateStore,
        RoomMutationDeliveryGate mutationGate,
        IAiNarrativeCompletionExecutor? completionExecutor,
        IAiNarrativeContextBuilder? contextBuilder = null,
        IAiNarrativeBatchScheduler? batchScheduler = null,
        IAiNarrativeProposalValidator? proposalValidator = null,
        AiNarrativeRuntimeOptions? options = null,
        IRoomCredentialStore? credentials = null,
        IAiCompletionGateway? gateway = null,
        IPlayerSessionStore? sessions = null,
        NarrativeChangeNotifier? notifier = null)
    {
        ArgumentNullException.ThrowIfNull(roomStore);
        ArgumentNullException.ThrowIfNull(gameStateStore);
        ArgumentNullException.ThrowIfNull(mutationGate);
        if (completionExecutor is null && (credentials is null || gateway is null || sessions is null))
        {
            throw new ArgumentException("Production narrative dependencies are required.");
        }

        _roomStore = roomStore;
        _gameStateStore = gameStateStore;
        _mutationGate = mutationGate;
        _completionExecutor = completionExecutor;
        _credentials = credentials;
        _gateway = gateway;
        _sessions = sessions;
        _notifier = notifier;
        _contextBuilder = contextBuilder ?? AiNarrativeContextBuilder.Instance;
        _batchScheduler = batchScheduler ?? new AiNarrativeBatchScheduler();
        _proposalValidator = proposalValidator ?? AiNarrativeProposalValidator.Instance;
        _options = options ?? AiNarrativeRuntimeOptions.Default;
        _globalConcurrencyGate = new SemaphoreSlim(
            _options.MaxGlobalConcurrentCompletions,
            _options.MaxGlobalConcurrentCompletions);
    }

    internal int ActiveGlobalCompletionCount =>
        _options.MaxGlobalConcurrentCompletions - _globalConcurrencyGate.CurrentCount;

    internal int TrackedRoomStateCount
    {
        get
        {
            lock (_roomsLock)
            {
                return _rooms.Count;
            }
        }
    }

    public Task<AiNarrativeRuntimeResult<AiNarrativeViewerProjection>> GetProjectionAsync(
        Guid roomId,
        Guid viewerPlayerId,
        string? sessionToken = null)
    {
        if (roomId == Guid.Empty || viewerPlayerId == Guid.Empty)
        {
            return Task.FromResult(
                AiNarrativeRuntimeResult<AiNarrativeViewerProjection>.Failure(AiNarrativeRuntimeErrorCode.InvalidRequest));
        }

        return _mutationGate.RunAsync(roomId, () => Task.FromResult(
            IsSessionCurrent(roomId, viewerPlayerId, sessionToken)
                ? GetProjectionUnderGate(roomId, viewerPlayerId)
                : AiNarrativeRuntimeResult<AiNarrativeViewerProjection>.Failure(AiNarrativeRuntimeErrorCode.NotMember)));
    }

    public Task<AiNarrativeRuntimeResult<AiNarrativeViewerProjection>> DeclareActionAsync(
        DeclareNarrativeActionCommand command)
    {
        if (command is null
            || command.RoomId == Guid.Empty
            || command.PlayerId == Guid.Empty
            || command.ExpectedGameRevision <= 0)
        {
            return Task.FromResult(
                AiNarrativeRuntimeResult<AiNarrativeViewerProjection>.Failure(AiNarrativeRuntimeErrorCode.InvalidRequest));
        }

        if (command.CharacterId == Guid.Empty)
        {
            return Task.FromResult(
                AiNarrativeRuntimeResult<AiNarrativeViewerProjection>.Failure(AiNarrativeRuntimeErrorCode.InvalidCharacter));
        }

        return _mutationGate.RunAsync(command.RoomId, async () =>
        {
            if (!IsSessionCurrent(command.RoomId, command.PlayerId, command.SessionToken))
            {
                return AiNarrativeRuntimeResult<AiNarrativeViewerProjection>.Failure(AiNarrativeRuntimeErrorCode.NotMember);
            }

            var result = DeclareActionUnderGate(command);
            if (result.IsSuccess && !await PublishChangeAsync(command.RoomId))
            {
                return AiNarrativeRuntimeResult<AiNarrativeViewerProjection>.Failure(
                    AiNarrativeRuntimeErrorCode.ProviderUnavailable, result.CurrentGameRevision);
            }

            return result;
        });
    }

    public async Task<AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>> GenerateAsync(
        GenerateNarrativeCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command is null
            || command.RoomId == Guid.Empty
            || command.PlayerId == Guid.Empty
            || command.ExpectedGameRevision <= 0)
        {
            return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(AiNarrativeRuntimeErrorCode.InvalidRequest);
        }

        var beginResult = await _mutationGate.RunAsync(command.RoomId, async () =>
        {
            if (!IsSessionCurrent(command.RoomId, command.PlayerId, command.SessionToken))
            {
                return BeginGenerationResult.Fail(AiNarrativeRuntimeErrorCode.NotMember);
            }

            var begin = BeginGenerationUnderGate(command, cancellationToken);
            if (begin.CanExecute)
            {
                await PublishChangeAsync(command.RoomId);
            }

            return begin;
        });
        if (!beginResult.CanExecute || beginResult.Prepared is null)
        {
            return beginResult.ImmediateFailure!;
        }

        var prepared = beginResult.Prepared;
        try
        {
            AiCompletionResult? completionResult = null;
            var executionCancelled = false;
            var executionThrew = false;

            try
            {
                completionResult = _completionExecutor is not null
                    ? await _completionExecutor.ExecuteAsync(command.RoomId, prepared.Context, prepared.LinkedCts.Token)
                    : await _gateway!.CompleteAsync(prepared.Configuration!, prepared.Credential!,
                        prepared.Context.CompletionRequest, prepared.LinkedCts.Token);
            }
            catch (OperationCanceledException)
            {
                executionCancelled = true;
            }
            catch
            {
                executionThrew = true;
            }

            AiNarrativeProposalValidationResult? proposalResult = null;
            if (!executionCancelled
                && !executionThrew
                && completionResult is { Success: true, Content: not null })
            {
                proposalResult = _proposalValidator.Validate(
                    completionResult.Content,
                    new AiNarrativeProposalExpectation(
                        prepared.Token.RequestId,
                        prepared.Token.BaseRevision));
            }

            return await _mutationGate.RunAsync(command.RoomId, async () =>
            {
                var result = CompleteGenerationUnderGate(command, prepared, completionResult, proposalResult,
                    executionCancelled, executionThrew, cancellationToken);
                if (!await PublishChangeAsync(command.RoomId) && result.IsSuccess)
                {
                    return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(
                        AiNarrativeRuntimeErrorCode.ProviderUnavailable, result.CurrentGameRevision);
                }

                return result;
            });
        }
        finally
        {
            prepared.LinkedCts.Dispose();
            prepared.TimeoutCts.Dispose();
            prepared.ActiveRequest.DisposeCts();
            _globalConcurrencyGate.Release();
        }
    }

    public Task<AiNarrativeLifecycleResult> HandleMembershipChangedAsync(Guid roomId)
    {
        if (roomId == Guid.Empty)
        {
            return Task.FromResult(new AiNarrativeLifecycleResult(false, false, false));
        }

        return _mutationGate.RunAsync(roomId, () =>
            Task.FromResult(HandleMembershipChangedUnderGate(roomId)));
    }

    public Task<AiNarrativeLifecycleResult> HandleGameRevisionChangedAsync(Guid roomId, long canonicalGameRevision)
    {
        if (roomId == Guid.Empty || canonicalGameRevision <= 0)
        {
            return Task.FromResult(new AiNarrativeLifecycleResult(false, false, false));
        }

        return _mutationGate.RunAsync(roomId, () =>
            Task.FromResult(HandleGameRevisionChangedUnderGate(roomId, canonicalGameRevision)));
    }

    public Task<AiNarrativeLifecycleResult> HandleRoomClosedAsync(Guid roomId)
    {
        if (roomId == Guid.Empty)
        {
            return Task.FromResult(new AiNarrativeLifecycleResult(false, false, false));
        }

        return _mutationGate.RunAsync(roomId, () =>
            Task.FromResult(HandleRoomClosedUnderGate(roomId)));
    }

    private AiNarrativeRuntimeResult<AiNarrativeViewerProjection> GetProjectionUnderGate(
        Guid roomId,
        Guid viewerPlayerId)
    {
        var roomAccessError = TryValidateActiveRoomMemberUnderGate(roomId, viewerPlayerId, out var room);
        if (roomAccessError is not null)
        {
            return AiNarrativeRuntimeResult<AiNarrativeViewerProjection>.Failure(roomAccessError.Value);
        }

        var gameAccessError = TryValidateActiveGameUnderGate(roomId, out var gameState);
        if (gameAccessError is not null)
        {
            return AiNarrativeRuntimeResult<AiNarrativeViewerProjection>.Failure(gameAccessError.Value);
        }

        var roomRuntime = TryGetRoomRuntime(roomId);
        if (roomRuntime is not null)
        {
            ReconcileTrackedRoomUnderGate(roomId, room!, gameState!, roomRuntime);
        }

        var projection = BuildViewerProjectionUnderGate(roomId, room!, gameState!, viewerPlayerId, roomRuntime);
        return AiNarrativeRuntimeResult<AiNarrativeViewerProjection>.Success(projection, gameState!.Revision);
    }

    private AiNarrativeRuntimeResult<AiNarrativeViewerProjection> DeclareActionUnderGate(
        DeclareNarrativeActionCommand command)
    {
        var roomAccessError = TryValidateActiveRoomMemberUnderGate(command.RoomId, command.PlayerId, out var room);
        if (roomAccessError is not null)
        {
            return AiNarrativeRuntimeResult<AiNarrativeViewerProjection>.Failure(roomAccessError.Value);
        }

        var gameAccessError = TryValidateActiveGameUnderGate(command.RoomId, out var gameState);
        if (gameAccessError is not null)
        {
            return AiNarrativeRuntimeResult<AiNarrativeViewerProjection>.Failure(gameAccessError.Value);
        }

        var existingRuntime = TryGetRoomRuntime(command.RoomId);
        if (existingRuntime is not null)
        {
            ReconcileTrackedRoomUnderGate(command.RoomId, room!, gameState!, existingRuntime);
        }

        if (command.ExpectedGameRevision != gameState!.Revision)
        {
            return AiNarrativeRuntimeResult<AiNarrativeViewerProjection>.Failure(
                AiNarrativeRuntimeErrorCode.StaleGameRevision,
                gameState.Revision);
        }

        if (gameState.Combat is { Active: true })
        {
            return AiNarrativeRuntimeResult<AiNarrativeViewerProjection>.Failure(
                AiNarrativeRuntimeErrorCode.CombatActive,
                gameState.Revision);
        }

        if (!IsRecognizedScene(gameState))
        {
            return AiNarrativeRuntimeResult<AiNarrativeViewerProjection>.Failure(
                AiNarrativeRuntimeErrorCode.InvalidGameState,
                gameState.Revision);
        }

        var characterError = ValidateOwnedEligibleCharacter(gameState, command.PlayerId, command.CharacterId);
        if (characterError is not null)
        {
            return AiNarrativeRuntimeResult<AiNarrativeViewerProjection>.Failure(
                characterError.Value,
                gameState.Revision);
        }

        if (existingRuntime?.LogicalInFlight is not null)
        {
            return AiNarrativeRuntimeResult<AiNarrativeViewerProjection>.Failure(
                AiNarrativeRuntimeErrorCode.GenerationInProgress,
                gameState.Revision);
        }

        var roomKey = ToCanonicalKey(command.RoomId);
        var createdRuntime = false;
        var roomRuntime = existingRuntime;
        if (roomRuntime is null)
        {
            if (!TryCreateRoomRuntime(command.RoomId, roomKey, room!, gameState.Revision, out roomRuntime))
            {
                return AiNarrativeRuntimeResult<AiNarrativeViewerProjection>.Failure(
                    AiNarrativeRuntimeErrorCode.RoomCapacityReached,
                    gameState.Revision);
            }

            createdRuntime = true;
        }

        var submitResult = _batchScheduler.SubmitDeclaration(
            roomKey,
            gameState.Revision,
            ToCanonicalKey(command.PlayerId),
            ToCanonicalKey(command.CharacterId),
            command.ActionText);

        if (!submitResult.Succeeded)
        {
            if (createdRuntime
                && roomRuntime!.PhysicalInFlight is null
                && roomRuntime.LogicalInFlight is null
                && roomRuntime.History.Sequence == AiNarrativeHistoryProtocol.InitialSequence
                && _batchScheduler.TryGetRoomSnapshot(roomKey) is null)
            {
                RemoveRoomRuntime(command.RoomId);
            }

            return AiNarrativeRuntimeResult<AiNarrativeViewerProjection>.Failure(
                MapSubmitError(submitResult.ErrorCode),
                gameState.Revision);
        }

        roomRuntime!.IsClosed = false;
        roomRuntime.LastKnownRevision = gameState.Revision;
        roomRuntime.LastKnownMembership = RoomMembershipSnapshot.Capture(room!);

        var projection = BuildViewerProjectionUnderGate(
            command.RoomId,
            room!,
            gameState,
            command.PlayerId,
            roomRuntime);

        return AiNarrativeRuntimeResult<AiNarrativeViewerProjection>.Success(projection, gameState.Revision);
    }

    private BeginGenerationResult BeginGenerationUnderGate(
        GenerateNarrativeCommand command,
        CancellationToken callerCancellationToken)
    {
        var roomAccessError = TryValidateActiveRoomMemberUnderGate(command.RoomId, command.PlayerId, out var room);
        if (roomAccessError is not null)
        {
            return BeginGenerationResult.Fail(roomAccessError.Value);
        }

        if (room!.HostPlayerId != command.PlayerId)
        {
            return BeginGenerationResult.Fail(AiNarrativeRuntimeErrorCode.NotHost);
        }

        var gameAccessError = TryValidateActiveGameUnderGate(command.RoomId, out var gameState);
        if (gameAccessError is not null)
        {
            return BeginGenerationResult.Fail(gameAccessError.Value);
        }

        var roomKey = ToCanonicalKey(command.RoomId);
        var roomRuntime = TryGetRoomRuntime(command.RoomId);
        if (roomRuntime is not null)
        {
            ReconcileTrackedRoomUnderGate(command.RoomId, room, gameState!, roomRuntime);
        }

        if (command.ExpectedGameRevision != gameState!.Revision)
        {
            return BeginGenerationResult.Fail(AiNarrativeRuntimeErrorCode.StaleGameRevision, gameState.Revision);
        }

        if (gameState.Combat is { Active: true })
        {
            return BeginGenerationResult.Fail(AiNarrativeRuntimeErrorCode.CombatActive, gameState.Revision);
        }

        if (!IsRecognizedScene(gameState))
        {
            return BeginGenerationResult.Fail(AiNarrativeRuntimeErrorCode.InvalidGameState, gameState.Revision);
        }

        if (roomRuntime is not null
            && (roomRuntime.PhysicalInFlight is not null || roomRuntime.LogicalInFlight is not null))
        {
            return BeginGenerationResult.Fail(AiNarrativeRuntimeErrorCode.GenerationInProgress, gameState.Revision);
        }

        var schedulerSnapshot = _batchScheduler.TryGetRoomSnapshot(roomKey);
        if (schedulerSnapshot is null)
        {
            return BeginGenerationResult.Fail(AiNarrativeRuntimeErrorCode.EmptyBatch, gameState.Revision);
        }

        if (schedulerSnapshot.State == AiRoomBatchState.InFlight)
        {
            return BeginGenerationResult.Fail(AiNarrativeRuntimeErrorCode.GenerationInProgress, gameState.Revision);
        }

        if (schedulerSnapshot.State != AiRoomBatchState.Collecting
            || schedulerSnapshot.CollectingBatch is null
            || schedulerSnapshot.CollectingBatch.Declarations.Count == 0)
        {
            return BeginGenerationResult.Fail(AiNarrativeRuntimeErrorCode.EmptyBatch, gameState.Revision);
        }

        if (schedulerSnapshot.CollectingBatch.BaseRevision != gameState.Revision)
        {
            _batchScheduler.RemoveRoom(roomKey);
            return BeginGenerationResult.Fail(AiNarrativeRuntimeErrorCode.EmptyBatch, gameState.Revision);
        }

        var preCheckError = TryValidateBatchDeclarations(
            room,
            gameState,
            schedulerSnapshot.CollectingBatch.Declarations,
            out _,
            out _);
        if (preCheckError is not null)
        {
            _batchScheduler.RemoveRoom(roomKey);
            return BeginGenerationResult.Fail(preCheckError.Value, gameState.Revision);
        }

        string? credential = null;
        if (_completionExecutor is null &&
            (room.AiConfiguration is not { CredentialPresent: true } ||
             !_credentials!.TryGet(command.RoomId, out credential) || string.IsNullOrWhiteSpace(credential)))
        {
            return BeginGenerationResult.Fail(AiNarrativeRuntimeErrorCode.ProviderUnavailable, gameState.Revision);
        }

        if (callerCancellationToken.IsCancellationRequested)
        {
            return BeginGenerationResult.Fail(AiNarrativeRuntimeErrorCode.RequestCancelled, gameState.Revision);
        }

        if (!_globalConcurrencyGate.Wait(0))
        {
            return BeginGenerationResult.Fail(AiNarrativeRuntimeErrorCode.GlobalCapacityReached, gameState.Revision);
        }

        var releaseGlobalSlot = true;
        try
        {
            var sealResult = _batchScheduler.SealBatch(roomKey, gameState.Revision);
            if (!sealResult.Succeeded || sealResult.Request is null)
            {
                return BeginGenerationResult.Fail(MapSealError(sealResult.ErrorCode), gameState.Revision);
            }

            var sealedRequest = sealResult.Request;
            var sealedValidationError = TryValidateBatchDeclarations(
                room,
                gameState,
                sealedRequest.Declarations,
                out var participants,
                out var publicDeclarations);
            if (sealedValidationError is not null || participants is null || publicDeclarations is null)
            {
                _batchScheduler.FailRequest(sealedRequest.Token, AiRequestFailureReason.ValidationFailed);
                return BeginGenerationResult.Fail(
                    sealedValidationError ?? AiNarrativeRuntimeErrorCode.InvalidCharacter,
                    gameState.Revision);
            }

            var recentHistory = ExtractRecentHistory(roomRuntime?.History);
            var contextResult = _contextBuilder.Build(new AiNarrativeContextRequest(
                gameState,
                sealedRequest.RequestId,
                sealedRequest.BaseRevision,
                publicDeclarations,
                recentHistory));
            if (!contextResult.IsSuccess || contextResult.Context is null)
            {
                _batchScheduler.FailRequest(sealedRequest.Token, AiRequestFailureReason.ValidationFailed);
                return BeginGenerationResult.Fail(MapContextError(contextResult.Failure), gameState.Revision);
            }

            if (roomRuntime is null)
            {
                if (!TryCreateRoomRuntime(command.RoomId, roomKey, room, gameState.Revision, out roomRuntime))
                {
                    _batchScheduler.CancelRequest(sealedRequest.Token);
                    return BeginGenerationResult.Fail(AiNarrativeRuntimeErrorCode.RoomCapacityReached, gameState.Revision);
                }
            }

            var membershipSnapshot = RoomMembershipSnapshot.Capture(room);
            var activeRequest = new ActivePhysicalRequest(
                sealedRequest.RequestId,
                sealedRequest.BaseRevision,
                command.PlayerId,
                participants,
                membershipSnapshot);
            var timeoutCts = new CancellationTokenSource(_options.CompletionTimeout);
            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                activeRequest.LifecycleToken,
                timeoutCts.Token,
                callerCancellationToken);

            roomRuntime!.IsClosed = false;
            roomRuntime.LastKnownRevision = gameState.Revision;
            roomRuntime.LastKnownMembership = membershipSnapshot;
            roomRuntime.PhysicalInFlight = activeRequest;
            roomRuntime.LogicalInFlight = activeRequest;

            releaseGlobalSlot = false;
            return BeginGenerationResult.Ready(new PreparedGeneration(
                roomRuntime,
                activeRequest,
                sealedRequest.Token,
                contextResult.Context,
                gameState,
                room.AiConfiguration,
                credential,
                timeoutCts,
                linkedCts));
        }
        finally
        {
            if (releaseGlobalSlot)
            {
                _globalConcurrencyGate.Release();
            }
        }
    }

    private AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome> CompleteGenerationUnderGate(
        GenerateNarrativeCommand command,
        PreparedGeneration prepared,
        AiCompletionResult? completionResult,
        AiNarrativeProposalValidationResult? proposalResult,
        bool executionCancelled,
        bool executionThrew,
        CancellationToken callerCancellationToken)
    {
        var roomRuntime = prepared.RoomRuntime;
        var activeRequest = prepared.ActiveRequest;
        var token = prepared.Token;
        var roomKey = token.RoomId;

        try
        {
            var cancellationReason = activeRequest.GetCancellationReason();
            if (cancellationReason != CancellationReason.None)
            {
                _batchScheduler.CancelRequest(token);
                var currentRevision = TryGetCurrentRevision(command.RoomId);
                return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(
                    MapCancellationReason(cancellationReason),
                    currentRevision);
            }

            if (!ReferenceEquals(roomRuntime.LogicalInFlight, activeRequest))
            {
                _batchScheduler.CancelRequest(token);
                var currentRevision = TryGetCurrentRevision(command.RoomId);
                return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(
                    AiNarrativeRuntimeErrorCode.RequestCancelled,
                    currentRevision);
            }

            if (!_roomStore.TryGet(command.RoomId, out var currentRoom)
                || currentRoom is null
                || currentRoom.RoomId != command.RoomId)
            {
                CleanupClosedRoomUnderGate(command.RoomId, roomRuntime);
                return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(AiNarrativeRuntimeErrorCode.RoomNotFound);
            }

            if (currentRoom.Status == RoomStatus.Closed)
            {
                CleanupClosedRoomUnderGate(command.RoomId, roomRuntime);
                return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(AiNarrativeRuntimeErrorCode.RoomClosed);
            }

            if (!activeRequest.MembershipSnapshot.Matches(currentRoom)
                || !currentRoom.Players.Any(player => player.PlayerId == activeRequest.InitiatingHostPlayerId)
                || currentRoom.HostPlayerId != activeRequest.InitiatingHostPlayerId)
            {
                _batchScheduler.RemoveRoom(roomKey);
                roomRuntime.LastKnownMembership = RoomMembershipSnapshot.Capture(currentRoom);
                return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(
                    AiNarrativeRuntimeErrorCode.MembershipChanged,
                    TryGetCurrentRevision(command.RoomId));
            }

            var gameAccessError = TryValidateActiveGameUnderGate(command.RoomId, out var currentGameState);
            if (gameAccessError is not null)
            {
                _batchScheduler.CancelRequest(token);
                return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(gameAccessError.Value);
            }

            if (currentGameState!.Revision != activeRequest.BaseRevision)
            {
                if (currentGameState.Revision > activeRequest.BaseRevision)
                {
                    _batchScheduler.InvalidateRevision(roomKey, currentGameState.Revision);
                }
                else
                {
                    _batchScheduler.CancelRequest(token);
                }

                roomRuntime.LastKnownRevision = currentGameState.Revision;
                return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(
                    AiNarrativeRuntimeErrorCode.StaleGameRevision,
                    currentGameState.Revision);
            }

            if (currentGameState.Combat is { Active: true })
            {
                _batchScheduler.CancelRequest(token);
                return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(
                    AiNarrativeRuntimeErrorCode.CombatActive,
                    currentGameState.Revision);
            }

            if (!IsRecognizedScene(currentGameState))
            {
                _batchScheduler.CancelRequest(token);
                return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(
                    AiNarrativeRuntimeErrorCode.InvalidGameState,
                    currentGameState.Revision);
            }

            for (var index = 0; index < activeRequest.Participants.Count; index++)
            {
                var participant = activeRequest.Participants[index];
                if (!currentRoom.Players.Any(player => player.PlayerId == participant.PlayerId))
                {
                    _batchScheduler.RemoveRoom(roomKey);
                    return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(
                        AiNarrativeRuntimeErrorCode.MembershipChanged,
                        currentGameState.Revision);
                }

                var characterError = ValidateOwnedEligibleCharacter(
                    currentGameState,
                    participant.PlayerId,
                    participant.CharacterId);
                if (characterError is not null)
                {
                    _batchScheduler.CancelRequest(token);
                    return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(
                        characterError.Value,
                        currentGameState.Revision);
                }
            }

            if (!ReferenceEquals(currentGameState, prepared.CanonicalState))
            {
                _batchScheduler.CancelRequest(token);
                return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(
                    AiNarrativeRuntimeErrorCode.StaleGameRevision,
                    currentGameState.Revision);
            }

            if (!IsSessionCurrent(command.RoomId, command.PlayerId, command.SessionToken) ||
                !Equals(currentRoom.AiConfiguration, prepared.Configuration) ||
                (_completionExecutor is null &&
                 (!_credentials!.TryGet(command.RoomId, out var currentCredential) ||
                  !string.Equals(currentCredential, prepared.Credential, StringComparison.Ordinal))))
            {
                _batchScheduler.CancelRequest(token);
                return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(
                    AiNarrativeRuntimeErrorCode.RequestCancelled,
                    currentGameState.Revision);
            }

            if (executionCancelled || prepared.LinkedCts.IsCancellationRequested)
            {
                if (prepared.TimeoutCts.IsCancellationRequested && !callerCancellationToken.IsCancellationRequested)
                {
                    _batchScheduler.FailRequest(token, AiRequestFailureReason.Timeout);
                    return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(
                        AiNarrativeRuntimeErrorCode.ProviderTimeout,
                        currentGameState.Revision);
                }

                _batchScheduler.CancelRequest(token);
                return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(
                    AiNarrativeRuntimeErrorCode.RequestCancelled,
                    currentGameState.Revision);
            }

            if (executionThrew)
            {
                _batchScheduler.FailRequest(token, AiRequestFailureReason.ProviderError);
                return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(
                    AiNarrativeRuntimeErrorCode.ProviderUnavailable,
                    currentGameState.Revision);
            }

            if (completionResult is null || !completionResult.Success || completionResult.Content is null)
            {
                if (string.Equals(completionResult?.FailureCode, AiCompletionFailureCodes.Timeout, StringComparison.Ordinal))
                {
                    _batchScheduler.FailRequest(token, AiRequestFailureReason.Timeout);
                    return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(
                        AiNarrativeRuntimeErrorCode.ProviderTimeout,
                        currentGameState.Revision);
                }

                if (string.Equals(
                    completionResult?.FailureCode,
                    AiCompletionFailureCodes.RequestCancelled,
                    StringComparison.Ordinal))
                {
                    _batchScheduler.CancelRequest(token);
                    return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(
                        AiNarrativeRuntimeErrorCode.RequestCancelled,
                        currentGameState.Revision);
                }

                _batchScheduler.FailRequest(token, AiRequestFailureReason.ProviderError);
                return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(
                    AiNarrativeRuntimeErrorCode.ProviderUnavailable,
                    currentGameState.Revision);
            }

            if (proposalResult is null
                || !proposalResult.IsSuccess
                || proposalResult.Proposal is null
                || proposalResult.Proposal.RequestId != token.RequestId
                || proposalResult.Proposal.BaseRevision != currentGameState.Revision)
            {
                _batchScheduler.FailRequest(token, AiRequestFailureReason.ValidationFailed);
                return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(
                    AiNarrativeRuntimeErrorCode.InvalidProposal,
                    currentGameState.Revision);
            }

            if (prepared.Credential is { Length: > 0 } secret &&
                proposalResult.Proposal.Narrative.Contains(secret, StringComparison.Ordinal))
            {
                _batchScheduler.FailRequest(token, AiRequestFailureReason.ValidationFailed);
                return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(
                    AiNarrativeRuntimeErrorCode.InvalidProposal, currentGameState.Revision);
            }

            var appendResult = roomRuntime.History.TryAppend(
                proposalResult.Proposal,
                roomRuntime.History.Sequence,
                currentGameState.Revision);
            if (!appendResult.IsSuccess || appendResult.AppendedEntry is null)
            {
                _batchScheduler.FailRequest(token, AiRequestFailureReason.InternalError);
                return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(
                    AiNarrativeRuntimeErrorCode.HistoryRejected,
                    currentGameState.Revision);
            }

            var transitionResult = _batchScheduler.CompleteRequest(token);
            if (!transitionResult.Succeeded)
            {
                return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(
                    MapTerminalTransitionError(transitionResult.ErrorCode),
                    currentGameState.Revision);
            }

            roomRuntime.History = appendResult.History;
            roomRuntime.LogicalInFlight = null;
            roomRuntime.PhysicalInFlight = null;

            var projection = BuildViewerProjectionUnderGate(
                command.RoomId,
                currentRoom,
                currentGameState,
                command.PlayerId,
                roomRuntime);

            return AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Success(
                new AiNarrativeGenerateOutcome(projection, appendResult.AppendedEntry.ToSnapshotEntry()),
                currentGameState.Revision);
        }
        finally
        {
            if (ReferenceEquals(roomRuntime.LogicalInFlight, activeRequest))
            {
                roomRuntime.LogicalInFlight = null;
            }

            if (ReferenceEquals(roomRuntime.PhysicalInFlight, activeRequest))
            {
                roomRuntime.PhysicalInFlight = null;
            }

            if (roomRuntime.IsClosed && roomRuntime.PhysicalInFlight is null)
            {
                RemoveRoomRuntime(command.RoomId);
            }
        }
    }

    internal AiNarrativeLifecycleResult HandleMembershipChangedUnderGate(Guid roomId)
    {
        var roomKey = ToCanonicalKey(roomId);
        var roomRuntime = TryGetRoomRuntime(roomId);
        var roomExists = _roomStore.TryGet(roomId, out var currentRoom)
            && currentRoom is not null
            && currentRoom.RoomId == roomId
            && currentRoom.Status != RoomStatus.Closed;

        if (!roomExists)
        {
            return HandleRoomClosedUnderGate(roomId);
        }

        var cancelledInFlight = false;
        if (roomRuntime is not null)
        {
            var activeRequest = roomRuntime.LogicalInFlight ?? roomRuntime.PhysicalInFlight;
            if (activeRequest is not null)
            {
                cancelledInFlight = activeRequest.RequestCancel(CancellationReason.MembershipChanged);
                roomRuntime.LogicalInFlight = null;
            }

            roomRuntime.LastKnownMembership = RoomMembershipSnapshot.Capture(currentRoom!);
        }

        var removal = _batchScheduler.RemoveRoom(roomKey);
        cancelledInFlight |= removal.CancelledInFlightRequestId.HasValue;
        return new AiNarrativeLifecycleResult(
            CancelledInFlight: cancelledInFlight,
            ClearedCollectingBatch: removal.HadCollectingBatch,
            ClearedHistory: false);
    }

    internal AiNarrativeLifecycleResult HandleGameRevisionChangedUnderGate(
        Guid roomId,
        long canonicalGameRevision)
    {
        var roomKey = ToCanonicalKey(roomId);
        var roomRuntime = TryGetRoomRuntime(roomId);
        var cancelledInFlight = false;

        if (roomRuntime is not null
            && (!roomRuntime.LastKnownRevision.HasValue || canonicalGameRevision > roomRuntime.LastKnownRevision.Value))
        {
            var activeRequest = roomRuntime.LogicalInFlight ?? roomRuntime.PhysicalInFlight;
            if (activeRequest is not null && activeRequest.BaseRevision < canonicalGameRevision)
            {
                cancelledInFlight = activeRequest.RequestCancel(CancellationReason.RevisionChanged);
                roomRuntime.LogicalInFlight = null;
            }

            roomRuntime.LastKnownRevision = canonicalGameRevision;
        }

        var invalidation = _batchScheduler.InvalidateRevision(roomKey, canonicalGameRevision);
        cancelledInFlight |= invalidation.InvalidatedRequestId.HasValue;

        return new AiNarrativeLifecycleResult(
            CancelledInFlight: cancelledInFlight,
            ClearedCollectingBatch: invalidation.DiscardedCollectingBatch,
            ClearedHistory: false);
    }

    internal AiNarrativeLifecycleResult HandleRoomClosedUnderGate(Guid roomId)
    {
        var roomKey = ToCanonicalKey(roomId);
        var roomRuntime = TryGetRoomRuntime(roomId);
        var cancelledInFlight = false;
        var clearedHistory = false;

        if (roomRuntime is not null)
        {
            var activeRequest = roomRuntime.LogicalInFlight ?? roomRuntime.PhysicalInFlight;
            if (activeRequest is not null)
            {
                cancelledInFlight = activeRequest.RequestCancel(CancellationReason.RoomClosed);
                roomRuntime.LogicalInFlight = null;
            }

            clearedHistory = roomRuntime.History.Sequence > AiNarrativeHistoryProtocol.InitialSequence
                || roomRuntime.History.Entries.Count > 0;
            roomRuntime.History = AiNarrativeHistory.Create(roomKey);
            roomRuntime.IsClosed = true;
            roomRuntime.LastKnownRevision = null;
            roomRuntime.LastKnownMembership = null;

            if (roomRuntime.PhysicalInFlight is null)
            {
                RemoveRoomRuntime(roomId);
            }
        }

        var removal = _batchScheduler.RemoveRoom(roomKey);
        cancelledInFlight |= removal.CancelledInFlightRequestId.HasValue;

        return new AiNarrativeLifecycleResult(
            CancelledInFlight: cancelledInFlight,
            ClearedCollectingBatch: removal.HadCollectingBatch,
            ClearedHistory: clearedHistory);
    }

    private void CleanupClosedRoomUnderGate(Guid roomId, RoomRuntimeState? knownRuntime = null)
    {
        var roomKey = ToCanonicalKey(roomId);
        var roomRuntime = knownRuntime ?? TryGetRoomRuntime(roomId);
        if (roomRuntime is not null)
        {
            var activeRequest = roomRuntime.LogicalInFlight ?? roomRuntime.PhysicalInFlight;
            if (activeRequest is not null)
            {
                activeRequest.RequestCancel(CancellationReason.RoomClosed);
                roomRuntime.LogicalInFlight = null;
            }

            roomRuntime.History = AiNarrativeHistory.Create(roomKey);
            roomRuntime.IsClosed = true;
            roomRuntime.LastKnownRevision = null;
            roomRuntime.LastKnownMembership = null;

            if (roomRuntime.PhysicalInFlight is null)
            {
                RemoveRoomRuntime(roomId);
            }
        }

        _batchScheduler.RemoveRoom(roomKey);
    }

    private void ReconcileTrackedRoomUnderGate(
        Guid roomId,
        RoomSession room,
        MultiplayerGameState gameState,
        RoomRuntimeState roomRuntime)
    {
        var roomKey = ToCanonicalKey(roomId);

        if (roomRuntime.IsClosed)
        {
            roomRuntime.IsClosed = false;
            roomRuntime.History = AiNarrativeHistory.Create(roomKey);
            roomRuntime.LastKnownRevision = gameState.Revision;
            roomRuntime.LastKnownMembership = RoomMembershipSnapshot.Capture(room);
        }

        if (roomRuntime.LastKnownRevision.HasValue && gameState.Revision != roomRuntime.LastKnownRevision.Value)
        {
            var activeRequest = roomRuntime.LogicalInFlight ?? roomRuntime.PhysicalInFlight;
            if (activeRequest is not null && activeRequest.BaseRevision != gameState.Revision)
            {
                activeRequest.RequestCancel(CancellationReason.RevisionChanged);
                roomRuntime.LogicalInFlight = null;
            }

            if (gameState.Revision > roomRuntime.LastKnownRevision.Value)
            {
                _batchScheduler.InvalidateRevision(roomKey, gameState.Revision);
            }
            else
            {
                _batchScheduler.RemoveRoom(roomKey);
            }

            roomRuntime.LastKnownRevision = gameState.Revision;
        }

        if (roomRuntime.LastKnownMembership is not null && !roomRuntime.LastKnownMembership.Matches(room))
        {
            var activeRequest = roomRuntime.LogicalInFlight ?? roomRuntime.PhysicalInFlight;
            if (activeRequest is not null)
            {
                activeRequest.RequestCancel(CancellationReason.MembershipChanged);
                roomRuntime.LogicalInFlight = null;
            }

            _batchScheduler.RemoveRoom(roomKey);
            roomRuntime.LastKnownMembership = RoomMembershipSnapshot.Capture(room);
        }

        if (gameState.Combat is { Active: true } && roomRuntime.LogicalInFlight is not null)
        {
            roomRuntime.LogicalInFlight.RequestCancel(CancellationReason.CombatActive);
            roomRuntime.LogicalInFlight = null;
            _batchScheduler.RemoveRoom(roomKey);
        }
    }

    internal bool TryRestoreCheckpointUnderGate(RoomSession room, long gameRevision, AiNarrativeHistory history)
    {
        lock (_roomsLock)
        {
            if (_rooms.ContainsKey(room.RoomId))
            {
                return false;
            }

            return history.Sequence == AiNarrativeHistoryProtocol.InitialSequence
                || (_rooms.Count < AiNarrativeBatchScheduler.MaxTrackedRooms
                    && _rooms.TryAdd(room.RoomId, new(history, gameRevision, RoomMembershipSnapshot.Capture(room))));
        }
    }

    internal void RemoveRestoredCheckpointUnderGate(Guid roomId) => RemoveRoomRuntime(roomId);

    internal (AiNarrativeHistory? History, bool HasInFlight, bool HasDeclarations) CaptureForCheckpointUnderGate(Guid roomId)
    {
        var runtime = TryGetRoomRuntime(roomId);
        var snapshot = _batchScheduler.TryGetRoomSnapshot(ToCanonicalKey(roomId));
        return (runtime?.History,
            runtime?.PhysicalInFlight is not null || runtime?.LogicalInFlight is not null
                || snapshot?.InFlightRequest is not null,
            snapshot?.CollectingBatch?.Declarations.Count > 0);
    }

    private AiNarrativeViewerProjection BuildViewerProjectionUnderGate(
        Guid roomId,
        RoomSession room,
        MultiplayerGameState gameState,
        Guid viewerPlayerId,
        RoomRuntimeState? roomRuntime)
    {
        var roomKey = ToCanonicalKey(roomId);
        var historySnapshot = roomRuntime is not null
            ? roomRuntime.History.ToSnapshot()
            : AiNarrativeHistory.Create(roomKey).ToSnapshot();
        var schedulerSnapshot = _batchScheduler.TryGetRoomSnapshot(roomKey);
        var batchProjection = BuildBatchProjection(
            room,
            gameState,
            viewerPlayerId,
            roomRuntime,
            schedulerSnapshot);

        return new AiNarrativeViewerProjection(
            roomId,
            gameState.Revision,
            historySnapshot,
            batchProjection);
    }

    private AiNarrativeBatchProjection BuildBatchProjection(
        RoomSession room,
        MultiplayerGameState gameState,
        Guid viewerPlayerId,
        RoomRuntimeState? roomRuntime,
        AiRoomSchedulerSnapshot? schedulerSnapshot)
    {
        var sceneReady = gameState.Combat is not { Active: true } && IsRecognizedScene(gameState);

        if (roomRuntime?.LogicalInFlight is { } logicalInFlight
            && logicalInFlight.BaseRevision == gameState.Revision)
        {
            return new AiNarrativeBatchProjection(
                state: AiNarrativeBatchProjectionStates.Generating,
                baseRevision: logicalInFlight.BaseRevision,
                declarationCount: logicalInFlight.Participants.Count,
                hasSubmitted: logicalInFlight.ContainsSubmittingPlayer(viewerPlayerId),
                canSubmit: false,
                canGenerate: false);
        }

        if (schedulerSnapshot is { State: AiRoomBatchState.InFlight, InFlightRequest: { } inFlight }
            && inFlight.BaseRevision == gameState.Revision)
        {
            return new AiNarrativeBatchProjection(
                state: AiNarrativeBatchProjectionStates.Generating,
                baseRevision: inFlight.BaseRevision,
                declarationCount: inFlight.DeclarationCount,
                hasSubmitted: roomRuntime?.LogicalInFlight?.ContainsSubmittingPlayer(viewerPlayerId) ?? false,
                canSubmit: false,
                canGenerate: false);
        }

        if (schedulerSnapshot is { State: AiRoomBatchState.Collecting, CollectingBatch: { } collecting }
            && collecting.BaseRevision == gameState.Revision
            && collecting.Declarations.Count > 0)
        {
            var viewerKey = ToCanonicalKey(viewerPlayerId);
            var hasSubmitted = false;
            for (var index = 0; index < collecting.Declarations.Count; index++)
            {
                if (string.Equals(collecting.Declarations[index].PlayerId, viewerKey, StringComparison.Ordinal))
                {
                    hasSubmitted = true;
                    break;
                }
            }

            var batchHasRoom = collecting.Declarations.Count < AiNarrativeBatchScheduler.MaxDeclarationsPerBatch
                && collecting.TotalTextUtf8Bytes < AiNarrativeBatchScheduler.MaxBatchTotalTextUtf8Bytes;

            var canSubmit = sceneReady
                && !hasSubmitted
                && batchHasRoom
                && HasEligibleUndeclaredCharacter(gameState, viewerPlayerId, collecting.Declarations);

            var canGenerate = sceneReady
                && room.HostPlayerId == viewerPlayerId
                && roomRuntime?.PhysicalInFlight is null
                && (_completionExecutor is not null || (room.AiConfiguration is { CredentialPresent: true }
                    && _credentials!.Exists(room.RoomId)));

            return new AiNarrativeBatchProjection(
                state: AiNarrativeBatchProjectionStates.Collecting,
                baseRevision: collecting.BaseRevision,
                declarationCount: collecting.Declarations.Count,
                hasSubmitted: hasSubmitted,
                canSubmit: canSubmit,
                canGenerate: canGenerate);
        }

        var canSubmitIdle = sceneReady
            && HasEligibleUndeclaredCharacter(gameState, viewerPlayerId, declarations: null);

        return new AiNarrativeBatchProjection(
            state: AiNarrativeBatchProjectionStates.Idle,
            baseRevision: null,
            declarationCount: 0,
            hasSubmitted: false,
            canSubmit: canSubmitIdle,
            canGenerate: false);
    }

    private bool IsSessionCurrent(Guid roomId, Guid playerId, string? token) =>
        _sessions is null || (!string.IsNullOrWhiteSpace(token) &&
            _sessions.TryGet(token, out var session) && session is not null &&
            session.RoomId == roomId && session.PlayerId == playerId);

    private async Task<bool> PublishChangeAsync(Guid roomId)
    {
        try
        {
            if (_notifier is not null)
            {
                await _notifier.PublishAsync(roomId);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private AiNarrativeRuntimeErrorCode? TryValidateActiveRoomMemberUnderGate(
        Guid roomId,
        Guid playerId,
        out RoomSession? room)
    {
        if (!_roomStore.TryGet(roomId, out room)
            || room is null
            || room.RoomId != roomId)
        {
            CleanupClosedRoomUnderGate(roomId);
            room = null;
            return AiNarrativeRuntimeErrorCode.RoomNotFound;
        }

        if (room.Status == RoomStatus.Closed)
        {
            CleanupClosedRoomUnderGate(roomId);
            room = null;
            return AiNarrativeRuntimeErrorCode.RoomClosed;
        }

        for (var index = 0; index < room.Players.Count; index++)
        {
            if (room.Players[index].PlayerId == playerId)
            {
                return null;
            }
        }

        return AiNarrativeRuntimeErrorCode.NotMember;
    }

    private AiNarrativeRuntimeErrorCode? TryValidateActiveGameUnderGate(
        Guid roomId,
        out MultiplayerGameState? gameState)
    {
        if (!_gameStateStore.TryGet(roomId, out gameState)
            || gameState is null
            || gameState.RoomId != roomId)
        {
            gameState = null;
            return AiNarrativeRuntimeErrorCode.GameNotFound;
        }

        if (gameState.Status != MultiplayerGameStatus.Active || gameState.Revision <= 0)
        {
            gameState = null;
            return AiNarrativeRuntimeErrorCode.InvalidGameState;
        }

        return null;
    }

    private long? TryGetCurrentRevision(Guid roomId) =>
        _gameStateStore.TryGet(roomId, out var state)
        && state is not null
        && state.RoomId == roomId
        && state.Revision > 0
            ? state.Revision
            : null;

    private static bool IsRecognizedScene(MultiplayerGameState gameState) =>
        AiNarrativeContextBuilder.IsRecognizedScene(gameState);

    private static IReadOnlyList<AiNarrativeRecentEntry>? ExtractRecentHistory(AiNarrativeHistory? history)
    {
        if (history is null || history.Entries.Count == 0)
        {
            return null;
        }

        var entries = new AiNarrativeRecentEntry[history.Entries.Count];
        for (var index = 0; index < history.Entries.Count; index++)
        {
            var entry = history.Entries[index];
            entries[index] = new AiNarrativeRecentEntry(
                entry.Sequence,
                entry.BaseRevision,
                entry.Narrative);
        }

        return Array.AsReadOnly(entries);
    }

    private static AiNarrativeRuntimeErrorCode? ValidateOwnedEligibleCharacter(
        MultiplayerGameState gameState,
        Guid playerId,
        Guid characterId)
    {
        if (characterId == Guid.Empty)
        {
            return AiNarrativeRuntimeErrorCode.InvalidCharacter;
        }

        CharacterState? match = null;
        for (var index = 0; index < gameState.Characters.Count; index++)
        {
            var candidate = gameState.Characters[index];
            if (candidate.CharacterId != characterId)
            {
                continue;
            }

            if (match is not null)
            {
                return AiNarrativeRuntimeErrorCode.InvalidCharacter;
            }

            match = candidate;
        }

        if (match is null)
        {
            return AiNarrativeRuntimeErrorCode.InvalidCharacter;
        }

        if (match.OwnerPlayerId != playerId)
        {
            return AiNarrativeRuntimeErrorCode.CharacterNotOwned;
        }

        if (!InvestigationDefinition.IsCharacterHealthyForInvestigation(match))
        {
            return AiNarrativeRuntimeErrorCode.CharacterNotEligible;
        }

        return null;
    }

    private static bool HasEligibleUndeclaredCharacter(
        MultiplayerGameState gameState,
        Guid playerId,
        IReadOnlyList<AiPlayerActionDeclaration>? declarations)
    {
        var counts = new Dictionary<Guid, int>(gameState.Characters.Count);
        for (var index = 0; index < gameState.Characters.Count; index++)
        {
            var characterId = gameState.Characters[index].CharacterId;
            if (characterId == Guid.Empty)
            {
                continue;
            }

            counts[characterId] = counts.TryGetValue(characterId, out var existing) ? existing + 1 : 1;
        }

        HashSet<string>? declaredCharacters = null;
        if (declarations is not null && declarations.Count > 0)
        {
            declaredCharacters = new HashSet<string>(declarations.Count, StringComparer.Ordinal);
            for (var index = 0; index < declarations.Count; index++)
            {
                declaredCharacters.Add(declarations[index].CharacterId);
            }
        }

        for (var index = 0; index < gameState.Characters.Count; index++)
        {
            var character = gameState.Characters[index];
            if (character.CharacterId == Guid.Empty
                || character.OwnerPlayerId != playerId
                || !counts.TryGetValue(character.CharacterId, out var rosterCount)
                || rosterCount != 1
                || !InvestigationDefinition.IsCharacterHealthyForInvestigation(character))
            {
                continue;
            }

            if (declaredCharacters is not null
                && declaredCharacters.Contains(ToCanonicalKey(character.CharacterId)))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    private static AiNarrativeRuntimeErrorCode? TryValidateBatchDeclarations(
        RoomSession room,
        MultiplayerGameState gameState,
        IReadOnlyList<AiPlayerActionDeclaration> declarations,
        out IReadOnlyList<SealedParticipant>? participants,
        out IReadOnlyList<AiPublicActionDeclaration>? publicDeclarations)
    {
        participants = null;
        publicDeclarations = null;

        if (declarations.Count == 0)
        {
            return AiNarrativeRuntimeErrorCode.EmptyBatch;
        }

        var memberIds = new HashSet<Guid>(room.Players.Count);
        for (var index = 0; index < room.Players.Count; index++)
        {
            memberIds.Add(room.Players[index].PlayerId);
        }

        var seenPlayers = new HashSet<Guid>(declarations.Count);
        var seenCharacters = new HashSet<Guid>(declarations.Count);
        var parsedParticipants = new List<SealedParticipant>(declarations.Count);
        var parsedPublicDeclarations = new List<AiPublicActionDeclaration>(declarations.Count);

        for (var index = 0; index < declarations.Count; index++)
        {
            var declaration = declarations[index];
            if (!TryParseCanonicalGuid(declaration.PlayerId, out var playerId)
                || !TryParseCanonicalGuid(declaration.CharacterId, out var characterId))
            {
                return AiNarrativeRuntimeErrorCode.InvalidCharacter;
            }

            if (!memberIds.Contains(playerId))
            {
                return AiNarrativeRuntimeErrorCode.MembershipChanged;
            }

            if (!seenPlayers.Add(playerId) || !seenCharacters.Add(characterId))
            {
                return AiNarrativeRuntimeErrorCode.DuplicateDeclaration;
            }

            var characterError = ValidateOwnedEligibleCharacter(gameState, playerId, characterId);
            if (characterError is not null)
            {
                return characterError.Value;
            }

            parsedParticipants.Add(new SealedParticipant(playerId, characterId));
            parsedPublicDeclarations.Add(new AiPublicActionDeclaration(characterId, declaration.ActionText));
        }

        participants = Array.AsReadOnly(parsedParticipants.ToArray());
        publicDeclarations = Array.AsReadOnly(parsedPublicDeclarations.ToArray());
        return null;
    }

    private RoomRuntimeState? TryGetRoomRuntime(Guid roomId)
    {
        lock (_roomsLock)
        {
            return _rooms.TryGetValue(roomId, out var runtime) ? runtime : null;
        }
    }

    private bool TryCreateRoomRuntime(
        Guid roomId,
        string roomKey,
        RoomSession room,
        long revision,
        out RoomRuntimeState? runtime)
    {
        lock (_roomsLock)
        {
            if (_rooms.TryGetValue(roomId, out var existing))
            {
                runtime = existing;
                return true;
            }

            if (_rooms.Count >= AiNarrativeBatchScheduler.MaxTrackedRooms)
            {
                runtime = null;
                return false;
            }

            runtime = new RoomRuntimeState(
                AiNarrativeHistory.Create(roomKey),
                revision,
                RoomMembershipSnapshot.Capture(room));
            _rooms.Add(roomId, runtime);
            return true;
        }
    }

    private void RemoveRoomRuntime(Guid roomId)
    {
        lock (_roomsLock)
        {
            _rooms.Remove(roomId);
        }
    }

    private static string ToCanonicalKey(Guid id) => id.ToString("D");

    private static bool TryParseCanonicalGuid(string? value, out Guid parsed)
    {
        if (Guid.TryParseExact(value, "D", out parsed)
            && parsed != Guid.Empty
            && string.Equals(value, parsed.ToString("D"), StringComparison.Ordinal))
        {
            return true;
        }

        parsed = Guid.Empty;
        return false;
    }

    private static AiNarrativeRuntimeErrorCode MapSubmitError(string? errorCode) => errorCode switch
    {
        AiBatchSchedulerErrorCodes.InvalidActionText => AiNarrativeRuntimeErrorCode.InvalidActionText,
        AiBatchSchedulerErrorCodes.ActionTextTooLarge => AiNarrativeRuntimeErrorCode.ActionTextTooLarge,
        AiBatchSchedulerErrorCodes.RequestInFlight => AiNarrativeRuntimeErrorCode.GenerationInProgress,
        AiBatchSchedulerErrorCodes.DuplicatePlayerDeclaration => AiNarrativeRuntimeErrorCode.DuplicateDeclaration,
        AiBatchSchedulerErrorCodes.DuplicateCharacterDeclaration => AiNarrativeRuntimeErrorCode.DuplicateDeclaration,
        AiBatchSchedulerErrorCodes.BatchPlayerCapacityExceeded => AiNarrativeRuntimeErrorCode.BatchCapacityReached,
        AiBatchSchedulerErrorCodes.BatchTextCapacityExceeded => AiNarrativeRuntimeErrorCode.BatchCapacityReached,
        AiBatchSchedulerErrorCodes.RoomCapacityExceeded => AiNarrativeRuntimeErrorCode.RoomCapacityReached,
        AiBatchSchedulerErrorCodes.StaleRevision => AiNarrativeRuntimeErrorCode.StaleGameRevision,
        _ => AiNarrativeRuntimeErrorCode.InvalidRequest
    };

    private static AiNarrativeRuntimeErrorCode MapSealError(string? errorCode) => errorCode switch
    {
        AiBatchSchedulerErrorCodes.RequestInFlight => AiNarrativeRuntimeErrorCode.GenerationInProgress,
        AiBatchSchedulerErrorCodes.EmptyBatch => AiNarrativeRuntimeErrorCode.EmptyBatch,
        AiBatchSchedulerErrorCodes.StaleRevision => AiNarrativeRuntimeErrorCode.StaleGameRevision,
        AiBatchSchedulerErrorCodes.RevisionMismatch => AiNarrativeRuntimeErrorCode.StaleGameRevision,
        _ => AiNarrativeRuntimeErrorCode.InvalidRequest
    };

    private static AiNarrativeRuntimeErrorCode MapContextError(AiNarrativeContextFailureCode? failure) => failure switch
    {
        AiNarrativeContextFailureCode.CombatActive => AiNarrativeRuntimeErrorCode.CombatActive,
        AiNarrativeContextFailureCode.StaleRevision => AiNarrativeRuntimeErrorCode.StaleGameRevision,
        AiNarrativeContextFailureCode.InvalidCharacterId => AiNarrativeRuntimeErrorCode.InvalidCharacter,
        AiNarrativeContextFailureCode.UnknownCharacterId => AiNarrativeRuntimeErrorCode.InvalidCharacter,
        AiNarrativeContextFailureCode.DuplicateDeclaration => AiNarrativeRuntimeErrorCode.DuplicateDeclaration,
        AiNarrativeContextFailureCode.EmptyDeclarations => AiNarrativeRuntimeErrorCode.EmptyBatch,
        AiNarrativeContextFailureCode.InvalidGameState => AiNarrativeRuntimeErrorCode.InvalidGameState,
        AiNarrativeContextFailureCode.UnrecognizedScene => AiNarrativeRuntimeErrorCode.InvalidGameState,
        _ => AiNarrativeRuntimeErrorCode.ContextRejected
    };

    private static AiNarrativeRuntimeErrorCode MapTerminalTransitionError(string? errorCode) => errorCode switch
    {
        AiBatchSchedulerErrorCodes.StaleRevision => AiNarrativeRuntimeErrorCode.StaleGameRevision,
        AiBatchSchedulerErrorCodes.RequestInvalidated => AiNarrativeRuntimeErrorCode.StaleGameRevision,
        AiBatchSchedulerErrorCodes.RoomNotFound => AiNarrativeRuntimeErrorCode.RoomClosed,
        _ => AiNarrativeRuntimeErrorCode.RequestCancelled
    };

    private static AiNarrativeRuntimeErrorCode MapCancellationReason(CancellationReason reason) => reason switch
    {
        CancellationReason.RoomClosed => AiNarrativeRuntimeErrorCode.RoomClosed,
        CancellationReason.MembershipChanged => AiNarrativeRuntimeErrorCode.MembershipChanged,
        CancellationReason.RevisionChanged => AiNarrativeRuntimeErrorCode.StaleGameRevision,
        CancellationReason.CombatActive => AiNarrativeRuntimeErrorCode.CombatActive,
        _ => AiNarrativeRuntimeErrorCode.RequestCancelled
    };

    private enum CancellationReason
    {
        None = 0,
        RoomClosed = 1,
        MembershipChanged = 2,
        RevisionChanged = 3,
        CombatActive = 4
    }

    private sealed record SealedParticipant(Guid PlayerId, Guid CharacterId);

    private sealed class RoomMembershipSnapshot
    {
        private readonly HashSet<Guid> _playerIds;

        private RoomMembershipSnapshot(Guid hostPlayerId, HashSet<Guid> playerIds)
        {
            HostPlayerId = hostPlayerId;
            _playerIds = playerIds;
        }

        public Guid HostPlayerId { get; }

        public static RoomMembershipSnapshot Capture(RoomSession room)
        {
            var playerIds = new HashSet<Guid>(room.Players.Count);
            for (var index = 0; index < room.Players.Count; index++)
            {
                playerIds.Add(room.Players[index].PlayerId);
            }

            return new RoomMembershipSnapshot(room.HostPlayerId, playerIds);
        }

        public bool Matches(RoomSession room)
        {
            if (room.HostPlayerId != HostPlayerId)
            {
                return false;
            }

            var currentIds = new HashSet<Guid>(room.Players.Count);
            for (var index = 0; index < room.Players.Count; index++)
            {
                currentIds.Add(room.Players[index].PlayerId);
            }

            return _playerIds.SetEquals(currentIds);
        }
    }

    private sealed class ActivePhysicalRequest
    {
        private readonly object _cancelLock = new();
        private readonly CancellationTokenSource _lifecycleCts = new();
        private readonly HashSet<Guid> _submittingPlayerIds;
        private CancellationReason _cancellationReason = CancellationReason.None;
        private bool _disposed;

        public ActivePhysicalRequest(
            Guid requestId,
            long baseRevision,
            Guid initiatingHostPlayerId,
            IReadOnlyList<SealedParticipant> participants,
            RoomMembershipSnapshot membershipSnapshot)
        {
            RequestId = requestId;
            BaseRevision = baseRevision;
            InitiatingHostPlayerId = initiatingHostPlayerId;
            Participants = participants;
            MembershipSnapshot = membershipSnapshot;
            _submittingPlayerIds = new HashSet<Guid>(participants.Count);
            for (var index = 0; index < participants.Count; index++)
            {
                _submittingPlayerIds.Add(participants[index].PlayerId);
            }
        }

        public Guid RequestId { get; }

        public long BaseRevision { get; }

        public Guid InitiatingHostPlayerId { get; }

        public IReadOnlyList<SealedParticipant> Participants { get; }

        public RoomMembershipSnapshot MembershipSnapshot { get; }

        public CancellationToken LifecycleToken => _lifecycleCts.Token;

        public bool ContainsSubmittingPlayer(Guid playerId) => _submittingPlayerIds.Contains(playerId);

        public CancellationReason GetCancellationReason()
        {
            lock (_cancelLock)
            {
                return _cancellationReason;
            }
        }

        public bool RequestCancel(CancellationReason reason)
        {
            CancellationTokenSource? ctsToCancel = null;
            var newlyCancelled = false;
            lock (_cancelLock)
            {
                if (_cancellationReason == CancellationReason.None)
                {
                    _cancellationReason = reason;
                    newlyCancelled = true;
                }

                if (!_disposed)
                {
                    ctsToCancel = _lifecycleCts;
                }
            }

            if (ctsToCancel is not null)
            {
                try
                {
                    ctsToCancel.Cancel(throwOnFirstException: false);
                }
                catch (ObjectDisposedException)
                {
                    // Disposed concurrently after execution already exited.
                }
                catch (AggregateException)
                {
                    // Cancellation callbacks must not abort room lifecycle cleanup.
                }
            }

            return newlyCancelled;
        }

        public void DisposeCts()
        {
            lock (_cancelLock)
            {
                if (!_disposed)
                {
                    _disposed = true;
                    _lifecycleCts.Dispose();
                }
            }
        }
    }

    private sealed class RoomRuntimeState(
        AiNarrativeHistory history,
        long lastKnownRevision,
        RoomMembershipSnapshot lastKnownMembership)
    {
        public AiNarrativeHistory History { get; set; } = history;
        public long? LastKnownRevision { get; set; } = lastKnownRevision;
        public RoomMembershipSnapshot? LastKnownMembership { get; set; } = lastKnownMembership;
        public ActivePhysicalRequest? LogicalInFlight { get; set; }
        public ActivePhysicalRequest? PhysicalInFlight { get; set; }
        public bool IsClosed { get; set; }
    }

    private sealed record PreparedGeneration(
        RoomRuntimeState RoomRuntime,
        ActivePhysicalRequest ActiveRequest,
        AiNarrativeRequestToken Token,
        AiNarrativeContext Context,
        MultiplayerGameState CanonicalState,
        RoomAiConfiguration? Configuration,
        string? Credential,
        CancellationTokenSource TimeoutCts,
        CancellationTokenSource LinkedCts)
    {
        public override string ToString() => "PreparedGeneration [REDACTED]";
    }

    private sealed record BeginGenerationResult(
        bool CanExecute,
        PreparedGeneration? Prepared,
        AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>? ImmediateFailure)
    {
        public static BeginGenerationResult Ready(PreparedGeneration prepared) =>
            new(true, prepared, null);

        public static BeginGenerationResult Fail(
            AiNarrativeRuntimeErrorCode code,
            long? currentGameRevision = null) =>
            new(false, null, AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>.Failure(code, currentGameRevision));
    }
}
