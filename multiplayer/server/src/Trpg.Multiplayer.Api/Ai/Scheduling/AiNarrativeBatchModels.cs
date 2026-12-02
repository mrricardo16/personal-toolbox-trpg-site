namespace Trpg.Multiplayer.Api.Ai.Scheduling;

internal enum AiRoomBatchState
{
    Idle = 0,
    Collecting = 1,
    InFlight = 2
}

internal enum AiNarrativeRequestOutcome
{
    Completed = 0,
    Failed = 1,
    Cancelled = 2,
    Invalidated = 3
}

internal enum AiRequestFailureReason
{
    ProviderError = 0,
    ValidationFailed = 1,
    Timeout = 2,
    InternalError = 3
}

/// <summary>
/// Exact room/request/revision correlation token required for terminal transitions.
/// Completing with an exact token does NOT authorize publishing; Phase 3H callers must
/// re-check canonical revision and room membership under the server mutation gate.
/// </summary>
internal sealed record AiNarrativeRequestToken(
    string RoomId,
    Guid RequestId,
    long BaseRevision)
{
    public override string ToString() =>
        $"AiNarrativeRequestToken {{ BaseRevision = {BaseRevision}, [REDACTED] }}";
}

/// <summary>
/// Immutable snapshot of an accepted player action declaration within a collecting or sealed batch.
/// </summary>
internal sealed record AiPlayerActionDeclaration(
    int Order,
    string PlayerId,
    string CharacterId,
    string ActionText,
    int TextUtf8Bytes)
{
    public override string ToString() =>
        $"AiPlayerActionDeclaration {{ Order = {Order}, TextUtf8Bytes = {TextUtf8Bytes}, [REDACTED] }}";
}

/// <summary>
/// Immutable snapshot of a collecting batch for a room at a specific canonical revision.
/// </summary>
internal sealed record AiNarrativeBatchSnapshot(
    string RoomId,
    long BaseRevision,
    IReadOnlyList<AiPlayerActionDeclaration> Declarations,
    int TotalTextUtf8Bytes)
{
    public override string ToString() =>
        $"AiNarrativeBatchSnapshot {{ BaseRevision = {BaseRevision}, DeclarationCount = {Declarations.Count}, TotalTextUtf8Bytes = {TotalTextUtf8Bytes}, [REDACTED] }}";
}

/// <summary>
/// Immutable sealed batch handed to an upstream Phase 3H orchestrator for out-of-lock AI execution.
/// </summary>
internal sealed record AiNarrativeBatchRequest(
    string RoomId,
    Guid RequestId,
    long BaseRevision,
    IReadOnlyList<AiPlayerActionDeclaration> Declarations,
    int TotalTextUtf8Bytes)
{
    public AiNarrativeRequestToken Token => new(RoomId, RequestId, BaseRevision);

    public override string ToString() =>
        $"AiNarrativeBatchRequest {{ BaseRevision = {BaseRevision}, DeclarationCount = {Declarations.Count}, TotalTextUtf8Bytes = {TotalTextUtf8Bytes}, [REDACTED] }}";
}

/// <summary>
/// Metadata-only summary of an active in-flight request (does not retain raw declaration text).
/// </summary>
internal sealed record AiInFlightRequestSummary(
    string RoomId,
    Guid RequestId,
    long BaseRevision,
    int DeclarationCount,
    int TotalTextUtf8Bytes)
{
    public AiNarrativeRequestToken Token => new(RoomId, RequestId, BaseRevision);

    public override string ToString() =>
        $"AiInFlightRequestSummary {{ BaseRevision = {BaseRevision}, DeclarationCount = {DeclarationCount}, TotalTextUtf8Bytes = {TotalTextUtf8Bytes}, [REDACTED] }}";
}

/// <summary>
/// Bounded metadata-only summary of the most recent terminal transition for a tracked room.
/// </summary>
internal sealed record AiRequestTerminalSummary(
    Guid RequestId,
    long BaseRevision,
    AiNarrativeRequestOutcome Outcome,
    AiRequestFailureReason? FailureReason)
{
    public override string ToString() =>
        $"AiRequestTerminalSummary {{ BaseRevision = {BaseRevision}, Outcome = {Outcome}, FailureReason = {FailureReason}, [REDACTED] }}";
}

/// <summary>
/// Immutable point-in-time snapshot of a tracked room's scheduling state.
/// </summary>
internal sealed record AiRoomSchedulerSnapshot(
    string RoomId,
    long CanonicalRevision,
    AiRoomBatchState State,
    AiNarrativeBatchSnapshot? CollectingBatch,
    AiInFlightRequestSummary? InFlightRequest,
    AiRequestTerminalSummary? LastTerminal)
{
    public override string ToString() =>
        $"AiRoomSchedulerSnapshot {{ CanonicalRevision = {CanonicalRevision}, State = {State}, CollectingCount = {CollectingBatch?.Declarations.Count ?? 0}, HasInFlight = {InFlightRequest is not null}, [REDACTED] }}";
}

internal sealed record AiBatchSubmitResult(
    bool Succeeded,
    string? ErrorCode,
    string? ErrorMessage,
    AiPlayerActionDeclaration? AcceptedDeclaration,
    AiNarrativeBatchSnapshot? BatchSnapshot,
    bool RevisionAdvanced,
    bool DiscardedObsoleteCollecting,
    Guid? InvalidatedRequestId)
{
    public static AiBatchSubmitResult Accepted(
        AiPlayerActionDeclaration declaration,
        AiNarrativeBatchSnapshot batchSnapshot,
        bool revisionAdvanced = false,
        bool discardedObsoleteCollecting = false,
        Guid? invalidatedRequestId = null) =>
        new(
            Succeeded: true,
            ErrorCode: null,
            ErrorMessage: null,
            AcceptedDeclaration: declaration,
            BatchSnapshot: batchSnapshot,
            RevisionAdvanced: revisionAdvanced,
            DiscardedObsoleteCollecting: discardedObsoleteCollecting,
            InvalidatedRequestId: invalidatedRequestId);

    public static AiBatchSubmitResult Rejected(string errorCode) =>
        new(
            Succeeded: false,
            ErrorCode: errorCode,
            ErrorMessage: AiBatchSchedulerErrorCodes.GetSafeMessage(errorCode),
            AcceptedDeclaration: null,
            BatchSnapshot: null,
            RevisionAdvanced: false,
            DiscardedObsoleteCollecting: false,
            InvalidatedRequestId: null);

    public override string ToString() =>
        $"AiBatchSubmitResult {{ Succeeded = {Succeeded}, ErrorCode = {ErrorCode}, RevisionAdvanced = {RevisionAdvanced}, DiscardedObsoleteCollecting = {DiscardedObsoleteCollecting}, InvalidatedInFlight = {InvalidatedRequestId.HasValue}, [REDACTED] }}";
}

internal sealed record AiBatchSealResult(
    bool Succeeded,
    string? ErrorCode,
    string? ErrorMessage,
    AiNarrativeBatchRequest? Request,
    bool RevisionAdvanced,
    bool DiscardedObsoleteCollecting,
    Guid? InvalidatedRequestId)
{
    public static AiBatchSealResult Sealed(AiNarrativeBatchRequest request) =>
        new(
            Succeeded: true,
            ErrorCode: null,
            ErrorMessage: null,
            Request: request,
            RevisionAdvanced: false,
            DiscardedObsoleteCollecting: false,
            InvalidatedRequestId: null);

    public static AiBatchSealResult Rejected(
        string errorCode,
        bool revisionAdvanced = false,
        bool discardedObsoleteCollecting = false,
        Guid? invalidatedRequestId = null) =>
        new(
            Succeeded: false,
            ErrorCode: errorCode,
            ErrorMessage: AiBatchSchedulerErrorCodes.GetSafeMessage(errorCode),
            Request: null,
            RevisionAdvanced: revisionAdvanced,
            DiscardedObsoleteCollecting: discardedObsoleteCollecting,
            InvalidatedRequestId: invalidatedRequestId);

    public override string ToString() =>
        $"AiBatchSealResult {{ Succeeded = {Succeeded}, ErrorCode = {ErrorCode}, HasRequest = {Request is not null}, RevisionAdvanced = {RevisionAdvanced}, [REDACTED] }}";
}

internal sealed record AiRequestTransitionResult(
    bool Succeeded,
    string? ErrorCode,
    string? ErrorMessage,
    AiRequestTerminalSummary? TerminalSummary)
{
    public static AiRequestTransitionResult Transitioned(AiRequestTerminalSummary terminalSummary) =>
        new(
            Succeeded: true,
            ErrorCode: null,
            ErrorMessage: null,
            TerminalSummary: terminalSummary);

    public static AiRequestTransitionResult Rejected(string errorCode) =>
        new(
            Succeeded: false,
            ErrorCode: errorCode,
            ErrorMessage: AiBatchSchedulerErrorCodes.GetSafeMessage(errorCode),
            TerminalSummary: null);

    public override string ToString() =>
        $"AiRequestTransitionResult {{ Succeeded = {Succeeded}, ErrorCode = {ErrorCode}, Outcome = {TerminalSummary?.Outcome}, [REDACTED] }}";
}

internal sealed record AiRevisionInvalidationResult(
    bool Succeeded,
    string? ErrorCode,
    string? ErrorMessage,
    bool RoomTracked,
    bool RevisionAdvanced,
    long? PreviousRevision,
    long CanonicalRevision,
    bool DiscardedCollectingBatch,
    Guid? InvalidatedRequestId)
{
    public static AiRevisionInvalidationResult NotTracked(long canonicalRevision) =>
        new(
            Succeeded: true,
            ErrorCode: null,
            ErrorMessage: null,
            RoomTracked: false,
            RevisionAdvanced: false,
            PreviousRevision: null,
            CanonicalRevision: canonicalRevision,
            DiscardedCollectingBatch: false,
            InvalidatedRequestId: null);

    public static AiRevisionInvalidationResult NoChange(long canonicalRevision) =>
        new(
            Succeeded: true,
            ErrorCode: null,
            ErrorMessage: null,
            RoomTracked: true,
            RevisionAdvanced: false,
            PreviousRevision: canonicalRevision,
            CanonicalRevision: canonicalRevision,
            DiscardedCollectingBatch: false,
            InvalidatedRequestId: null);

    public static AiRevisionInvalidationResult Invalidated(
        long previousRevision,
        long canonicalRevision,
        bool discardedCollectingBatch,
        Guid? invalidatedRequestId) =>
        new(
            Succeeded: true,
            ErrorCode: null,
            ErrorMessage: null,
            RoomTracked: true,
            RevisionAdvanced: true,
            PreviousRevision: previousRevision,
            CanonicalRevision: canonicalRevision,
            DiscardedCollectingBatch: discardedCollectingBatch,
            InvalidatedRequestId: invalidatedRequestId);

    public static AiRevisionInvalidationResult Rejected(string errorCode) =>
        new(
            Succeeded: false,
            ErrorCode: errorCode,
            ErrorMessage: AiBatchSchedulerErrorCodes.GetSafeMessage(errorCode),
            RoomTracked: false,
            RevisionAdvanced: false,
            PreviousRevision: null,
            CanonicalRevision: 0,
            DiscardedCollectingBatch: false,
            InvalidatedRequestId: null);

    public override string ToString() =>
        $"AiRevisionInvalidationResult {{ Succeeded = {Succeeded}, ErrorCode = {ErrorCode}, RoomTracked = {RoomTracked}, RevisionAdvanced = {RevisionAdvanced}, CanonicalRevision = {CanonicalRevision}, DiscardedCollectingBatch = {DiscardedCollectingBatch}, InvalidatedInFlight = {InvalidatedRequestId.HasValue}, [REDACTED] }}";
}

internal sealed record AiRoomRemovalResult(
    bool Succeeded,
    string? ErrorCode,
    string? ErrorMessage,
    bool WasTracked,
    bool HadCollectingBatch,
    Guid? CancelledInFlightRequestId,
    long? LastKnownRevision)
{
    public static AiRoomRemovalResult Removed(
        bool hadCollectingBatch,
        Guid? cancelledInFlightRequestId,
        long lastKnownRevision) =>
        new(
            Succeeded: true,
            ErrorCode: null,
            ErrorMessage: null,
            WasTracked: true,
            HadCollectingBatch: hadCollectingBatch,
            CancelledInFlightRequestId: cancelledInFlightRequestId,
            LastKnownRevision: lastKnownRevision);

    public static AiRoomRemovalResult NotTracked() =>
        new(
            Succeeded: true,
            ErrorCode: null,
            ErrorMessage: null,
            WasTracked: false,
            HadCollectingBatch: false,
            CancelledInFlightRequestId: null,
            LastKnownRevision: null);

    public static AiRoomRemovalResult Rejected(string errorCode) =>
        new(
            Succeeded: false,
            ErrorCode: errorCode,
            ErrorMessage: AiBatchSchedulerErrorCodes.GetSafeMessage(errorCode),
            WasTracked: false,
            HadCollectingBatch: false,
            CancelledInFlightRequestId: null,
            LastKnownRevision: null);

    public override string ToString() =>
        $"AiRoomRemovalResult {{ Succeeded = {Succeeded}, ErrorCode = {ErrorCode}, WasTracked = {WasTracked}, HadCollectingBatch = {HadCollectingBatch}, CancelledInFlight = {CancelledInFlightRequestId.HasValue}, [REDACTED] }}";
}
