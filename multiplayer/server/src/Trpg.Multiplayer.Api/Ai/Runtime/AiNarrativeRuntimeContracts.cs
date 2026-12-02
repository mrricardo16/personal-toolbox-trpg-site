using System.Collections.Frozen;
using System.Text.Json.Serialization;
using Trpg.Multiplayer.Api.Ai.Gateway;
using Trpg.Multiplayer.Api.Ai.Narrative;

namespace Trpg.Multiplayer.Api.Ai.Runtime;

internal static class AiNarrativeRuntimeLimits
{
    public const int MaxConcurrentCompletionsPerRoom = 1;
    public const int MaxGlobalConcurrentCompletions = 8;
    public static readonly TimeSpan DefaultCompletionTimeout = AiCompletionGatewayOptions.DefaultRequestTimeout;
    public static readonly TimeSpan MaxCompletionTimeout = AiCompletionGatewayOptions.MaxAllowedTimeout;
}

internal sealed class AiNarrativeRuntimeOptions
{
    public static AiNarrativeRuntimeOptions Default { get; } = new();

    public AiNarrativeRuntimeOptions(
        int maxGlobalConcurrentCompletions = AiNarrativeRuntimeLimits.MaxGlobalConcurrentCompletions,
        TimeSpan? completionTimeout = null)
    {
        if (maxGlobalConcurrentCompletions is <= 0 or > AiNarrativeRuntimeLimits.MaxGlobalConcurrentCompletions)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxGlobalConcurrentCompletions),
                $"Global concurrency limit must be between 1 and {AiNarrativeRuntimeLimits.MaxGlobalConcurrentCompletions}.");
        }

        var timeout = completionTimeout ?? AiNarrativeRuntimeLimits.DefaultCompletionTimeout;
        if (timeout <= TimeSpan.Zero || timeout > AiNarrativeRuntimeLimits.MaxCompletionTimeout)
        {
            throw new ArgumentOutOfRangeException(
                nameof(completionTimeout),
                "Completion timeout must be positive and within the allowed maximum.");
        }

        MaxGlobalConcurrentCompletions = maxGlobalConcurrentCompletions;
        CompletionTimeout = timeout;
    }

    public int MaxGlobalConcurrentCompletions { get; }

    public TimeSpan CompletionTimeout { get; }
}

internal static class AiNarrativeBatchProjectionStates
{
    public const string Idle = "idle";
    public const string Collecting = "collecting";
    public const string Generating = "generating";
}

internal enum AiNarrativeRuntimeErrorCode
{
    InvalidRequest,
    InvalidCharacter,
    InvalidActionText,
    ActionTextTooLarge,
    NotMember,
    NotHost,
    CharacterNotOwned,
    RoomNotFound,
    RoomClosed,
    GameNotFound,
    CharacterNotEligible,
    InvalidGameState,
    StaleGameRevision,
    CombatActive,
    DuplicateDeclaration,
    BatchCapacityReached,
    RoomCapacityReached,
    GlobalCapacityReached,
    EmptyBatch,
    GenerationInProgress,
    ContextRejected,
    MembershipChanged,
    RequestCancelled,
    ProviderTimeout,
    ProviderUnavailable,
    InvalidProposal,
    HistoryRejected
}

/// <summary>
/// Allowlisted fixed safe error codes and static messages for Phase 3H runtime operations.
/// Never contains raw model diagnostics, user action texts, credentials, or identifiers.
/// </summary>
internal static class AiNarrativeRuntimeErrorCodes
{
    public const string InvalidRequest = "narrative_invalid_request";
    public const string InvalidCharacter = "narrative_invalid_character";
    public const string InvalidActionText = "narrative_invalid_action_text";
    public const string ActionTextTooLarge = "narrative_action_text_too_large";
    public const string NotMember = "not_member";
    public const string NotHost = "not_host";
    public const string CharacterNotOwned = "character_not_owned";
    public const string RoomNotFound = "room_not_found";
    public const string RoomClosed = "room_closed";
    public const string GameNotFound = "game_not_found";
    public const string CharacterNotEligible = "character_not_eligible";
    public const string InvalidGameState = "narrative_invalid_game_state";
    public const string StaleGameRevision = "stale_game_revision";
    public const string CombatActive = "combat_active";
    public const string DuplicateDeclaration = "narrative_duplicate_declaration";
    public const string BatchCapacityReached = "narrative_batch_capacity_reached";
    public const string RoomCapacityReached = "narrative_room_capacity_reached";
    public const string GlobalCapacityReached = "narrative_global_capacity_reached";
    public const string EmptyBatch = "narrative_empty_batch";
    public const string GenerationInProgress = "narrative_generation_in_progress";
    public const string ContextRejected = "narrative_context_rejected";
    public const string MembershipChanged = "narrative_membership_changed";
    public const string RequestCancelled = "narrative_request_cancelled";
    public const string ProviderTimeout = "narrative_provider_timeout";
    public const string ProviderUnavailable = "narrative_provider_unavailable";
    public const string InvalidProposal = "narrative_invalid_proposal";
    public const string HistoryRejected = "narrative_history_rejected";

    public static IReadOnlySet<string> All { get; } = new[]
    {
        InvalidRequest,
        InvalidCharacter,
        InvalidActionText,
        ActionTextTooLarge,
        NotMember,
        NotHost,
        CharacterNotOwned,
        RoomNotFound,
        RoomClosed,
        GameNotFound,
        CharacterNotEligible,
        InvalidGameState,
        StaleGameRevision,
        CombatActive,
        DuplicateDeclaration,
        BatchCapacityReached,
        RoomCapacityReached,
        GlobalCapacityReached,
        EmptyBatch,
        GenerationInProgress,
        ContextRejected,
        MembershipChanged,
        RequestCancelled,
        ProviderTimeout,
        ProviderUnavailable,
        InvalidProposal,
        HistoryRejected
    }.ToFrozenSet(StringComparer.Ordinal);

    public static string ToWireCode(AiNarrativeRuntimeErrorCode code) => code switch
    {
        AiNarrativeRuntimeErrorCode.InvalidRequest => InvalidRequest,
        AiNarrativeRuntimeErrorCode.InvalidCharacter => InvalidCharacter,
        AiNarrativeRuntimeErrorCode.InvalidActionText => InvalidActionText,
        AiNarrativeRuntimeErrorCode.ActionTextTooLarge => ActionTextTooLarge,
        AiNarrativeRuntimeErrorCode.NotMember => NotMember,
        AiNarrativeRuntimeErrorCode.NotHost => NotHost,
        AiNarrativeRuntimeErrorCode.CharacterNotOwned => CharacterNotOwned,
        AiNarrativeRuntimeErrorCode.RoomNotFound => RoomNotFound,
        AiNarrativeRuntimeErrorCode.RoomClosed => RoomClosed,
        AiNarrativeRuntimeErrorCode.GameNotFound => GameNotFound,
        AiNarrativeRuntimeErrorCode.CharacterNotEligible => CharacterNotEligible,
        AiNarrativeRuntimeErrorCode.InvalidGameState => InvalidGameState,
        AiNarrativeRuntimeErrorCode.StaleGameRevision => StaleGameRevision,
        AiNarrativeRuntimeErrorCode.CombatActive => CombatActive,
        AiNarrativeRuntimeErrorCode.DuplicateDeclaration => DuplicateDeclaration,
        AiNarrativeRuntimeErrorCode.BatchCapacityReached => BatchCapacityReached,
        AiNarrativeRuntimeErrorCode.RoomCapacityReached => RoomCapacityReached,
        AiNarrativeRuntimeErrorCode.GlobalCapacityReached => GlobalCapacityReached,
        AiNarrativeRuntimeErrorCode.EmptyBatch => EmptyBatch,
        AiNarrativeRuntimeErrorCode.GenerationInProgress => GenerationInProgress,
        AiNarrativeRuntimeErrorCode.ContextRejected => ContextRejected,
        AiNarrativeRuntimeErrorCode.MembershipChanged => MembershipChanged,
        AiNarrativeRuntimeErrorCode.RequestCancelled => RequestCancelled,
        AiNarrativeRuntimeErrorCode.ProviderTimeout => ProviderTimeout,
        AiNarrativeRuntimeErrorCode.ProviderUnavailable => ProviderUnavailable,
        AiNarrativeRuntimeErrorCode.InvalidProposal => InvalidProposal,
        AiNarrativeRuntimeErrorCode.HistoryRejected => HistoryRejected,
        _ => InvalidRequest
    };

    public static string GetSafeMessage(AiNarrativeRuntimeErrorCode code) => code switch
    {
        AiNarrativeRuntimeErrorCode.InvalidRequest => "Narrative request parameters are invalid.",
        AiNarrativeRuntimeErrorCode.InvalidCharacter => "Selected character is not valid for this game.",
        AiNarrativeRuntimeErrorCode.InvalidActionText => "Action text must be non-blank valid UTF-8.",
        AiNarrativeRuntimeErrorCode.ActionTextTooLarge => "Action text exceeds the maximum allowed UTF-8 byte limit.",
        AiNarrativeRuntimeErrorCode.NotMember => "Caller is not an active member of the room.",
        AiNarrativeRuntimeErrorCode.NotHost => "Only the room host may trigger narrative generation.",
        AiNarrativeRuntimeErrorCode.CharacterNotOwned => "Caller does not own the selected character.",
        AiNarrativeRuntimeErrorCode.RoomNotFound => "Room was not found.",
        AiNarrativeRuntimeErrorCode.RoomClosed => "Room is closed.",
        AiNarrativeRuntimeErrorCode.GameNotFound => "Active game was not found for this room.",
        AiNarrativeRuntimeErrorCode.CharacterNotEligible => "Selected character is not eligible to declare an investigation action.",
        AiNarrativeRuntimeErrorCode.InvalidGameState => "Game state is not valid for narrative orchestration.",
        AiNarrativeRuntimeErrorCode.StaleGameRevision => "Expected game revision does not match the current canonical game revision.",
        AiNarrativeRuntimeErrorCode.CombatActive => "Narrative declarations and generation are unavailable while combat is active.",
        AiNarrativeRuntimeErrorCode.DuplicateDeclaration => "A declaration has already been accepted for this player or character in the current batch.",
        AiNarrativeRuntimeErrorCode.BatchCapacityReached => "The current narrative batch has reached its allowed capacity.",
        AiNarrativeRuntimeErrorCode.RoomCapacityReached => "Narrative orchestration room capacity has been reached.",
        AiNarrativeRuntimeErrorCode.GlobalCapacityReached => "Global concurrent narrative generation capacity has been reached.",
        AiNarrativeRuntimeErrorCode.EmptyBatch => "At least one accepted action declaration is required before generation.",
        AiNarrativeRuntimeErrorCode.GenerationInProgress => "A narrative generation request is already in progress for this room.",
        AiNarrativeRuntimeErrorCode.ContextRejected => "Public narrative context could not be built for the current state.",
        AiNarrativeRuntimeErrorCode.MembershipChanged => "Room membership changed and invalidated the narrative batch or request.",
        AiNarrativeRuntimeErrorCode.RequestCancelled => "Narrative generation request was cancelled.",
        AiNarrativeRuntimeErrorCode.ProviderTimeout => "Narrative generation timed out.",
        AiNarrativeRuntimeErrorCode.ProviderUnavailable => "Narrative generation could not be completed by the provider.",
        AiNarrativeRuntimeErrorCode.InvalidProposal => "Narrative output failed strict proposal validation and was discarded.",
        AiNarrativeRuntimeErrorCode.HistoryRejected => "Narrative history rejected the append request.",
        _ => "Narrative operation could not be completed."
    };
}

internal sealed record AiNarrativeRuntimeError(
    AiNarrativeRuntimeErrorCode Code,
    string WireCode,
    string SafeMessage)
{
    public static AiNarrativeRuntimeError FromCode(AiNarrativeRuntimeErrorCode code) =>
        new(code, AiNarrativeRuntimeErrorCodes.ToWireCode(code), AiNarrativeRuntimeErrorCodes.GetSafeMessage(code));

    public override string ToString() =>
        $"AiNarrativeRuntimeError {{ Code = {Code}, WireCode = {WireCode} }}";
}

internal sealed class AiNarrativeRuntimeResult<T>
{
    private AiNarrativeRuntimeResult(
        bool isSuccess,
        T? value,
        AiNarrativeRuntimeError? error,
        long? currentGameRevision)
    {
        IsSuccess = isSuccess;
        Value = value;
        Error = error;
        CurrentGameRevision = currentGameRevision;
    }

    public bool IsSuccess { get; }

    public T? Value { get; }

    public AiNarrativeRuntimeError? Error { get; }

    public long? CurrentGameRevision { get; }

    public static AiNarrativeRuntimeResult<T> Success(T value, long? currentGameRevision = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new AiNarrativeRuntimeResult<T>(true, value, null, currentGameRevision);
    }

    public static AiNarrativeRuntimeResult<T> Failure(
        AiNarrativeRuntimeErrorCode code,
        long? currentGameRevision = null) =>
        new(false, default, AiNarrativeRuntimeError.FromCode(code), currentGameRevision);

    public override string ToString() => IsSuccess
        ? $"AiNarrativeRuntimeResult<{typeof(T).Name}>(Succeeded, CurrentGameRevision={CurrentGameRevision})"
        : $"AiNarrativeRuntimeResult<{typeof(T).Name}>(Failed: {Error?.WireCode}, CurrentGameRevision={CurrentGameRevision})";
}

internal sealed record DeclareNarrativeActionCommand(
    Guid RoomId,
    Guid PlayerId,
    long ExpectedGameRevision,
    Guid CharacterId,
    string ActionText)
{
    internal string? SessionToken { get; init; }

    public override string ToString() =>
        $"DeclareNarrativeActionCommand {{ ExpectedGameRevision = {ExpectedGameRevision}, TextLength = {ActionText?.Length ?? 0}, [REDACTED] }}";
}

internal sealed record GenerateNarrativeCommand(
    Guid RoomId,
    Guid PlayerId,
    long ExpectedGameRevision)
{
    internal string? SessionToken { get; init; }

    public override string ToString() =>
        $"GenerateNarrativeCommand {{ ExpectedGameRevision = {ExpectedGameRevision}, [REDACTED] }}";
}

/// <summary>
/// Internal viewer-safe batch projection. Never exposes action texts or other player/character identities.
/// </summary>
internal sealed class AiNarrativeBatchProjection : IEquatable<AiNarrativeBatchProjection>
{
    internal AiNarrativeBatchProjection(
        string state,
        long? baseRevision,
        int declarationCount,
        bool hasSubmitted,
        bool canSubmit,
        bool canGenerate)
    {
        if (state is not (AiNarrativeBatchProjectionStates.Idle
            or AiNarrativeBatchProjectionStates.Collecting
            or AiNarrativeBatchProjectionStates.Generating))
        {
            throw new ArgumentException("Batch projection state must be idle, collecting, or generating.", nameof(state));
        }

        if (declarationCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(declarationCount), "Declaration count cannot be negative.");
        }

        if (state == AiNarrativeBatchProjectionStates.Idle)
        {
            if (baseRevision is not null || declarationCount != 0 || hasSubmitted || canGenerate)
            {
                throw new ArgumentException("Idle batch projection cannot carry active batch metadata.", nameof(state));
            }
        }
        else if (baseRevision is null or <= 0 || declarationCount <= 0)
        {
            throw new ArgumentException("Active batch projection requires positive baseRevision and declarationCount.", nameof(state));
        }

        State = state;
        BaseRevision = baseRevision;
        DeclarationCount = declarationCount;
        HasSubmitted = hasSubmitted;
        CanSubmit = canSubmit;
        CanGenerate = canGenerate;
    }

    [JsonPropertyName("state")]
    public string State { get; }

    [JsonPropertyName("baseRevision")]
    public long? BaseRevision { get; }

    [JsonPropertyName("declarationCount")]
    public int DeclarationCount { get; }

    [JsonPropertyName("hasSubmitted")]
    public bool HasSubmitted { get; }

    [JsonPropertyName("canSubmit")]
    public bool CanSubmit { get; }

    [JsonPropertyName("canGenerate")]
    public bool CanGenerate { get; }

    public bool Equals(AiNarrativeBatchProjection? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return string.Equals(State, other.State, StringComparison.Ordinal)
            && BaseRevision == other.BaseRevision
            && DeclarationCount == other.DeclarationCount
            && HasSubmitted == other.HasSubmitted
            && CanSubmit == other.CanSubmit
            && CanGenerate == other.CanGenerate;
    }

    public override bool Equals(object? obj) => obj is AiNarrativeBatchProjection other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(
        StringComparer.Ordinal.GetHashCode(State),
        BaseRevision,
        DeclarationCount,
        HasSubmitted,
        CanSubmit,
        CanGenerate);

    public override string ToString() =>
        $"AiNarrativeBatchProjection(State={State}, BaseRevision={BaseRevision}, DeclarationCount={DeclarationCount}, HasSubmitted={HasSubmitted}, CanSubmit={CanSubmit}, CanGenerate={CanGenerate})";
}

/// <summary>
/// Internal viewer projection contract combining canonical roomId/gameRevision, existing bounded
/// public <see cref="AiNarrativeSnapshot"/> history, and viewer-scoped batch capabilities.
/// Never exposes raw action texts or other member/character identities.
/// </summary>
internal sealed class AiNarrativeViewerProjection : IEquatable<AiNarrativeViewerProjection>
{
    internal AiNarrativeViewerProjection(
        Guid roomId,
        long gameRevision,
        AiNarrativeSnapshot history,
        AiNarrativeBatchProjection batch)
    {
        if (roomId == Guid.Empty)
        {
            throw new ArgumentException("RoomId must be a non-empty GUID.", nameof(roomId));
        }

        if (gameRevision <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(gameRevision), "GameRevision must be positive.");
        }

        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(batch);

        if (!string.Equals(history.RoomId, roomId.ToString("D"), StringComparison.Ordinal))
        {
            throw new ArgumentException("History snapshot RoomId must match canonical RoomId.", nameof(history));
        }

        RoomId = roomId;
        GameRevision = gameRevision;
        History = history;
        Batch = batch;
    }

    [JsonPropertyName("roomId")]
    public Guid RoomId { get; }

    [JsonPropertyName("gameRevision")]
    public long GameRevision { get; }

    [JsonPropertyName("history")]
    public AiNarrativeSnapshot History { get; }

    [JsonPropertyName("batch")]
    public AiNarrativeBatchProjection Batch { get; }

    public bool Equals(AiNarrativeViewerProjection? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return RoomId == other.RoomId
            && GameRevision == other.GameRevision
            && History.Equals(other.History)
            && Batch.Equals(other.Batch);
    }

    public override bool Equals(object? obj) => obj is AiNarrativeViewerProjection other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(RoomId, GameRevision, History, Batch);

    public override string ToString() =>
        $"AiNarrativeViewerProjection(GameRevision={GameRevision}, HistorySequence={History.Sequence}, BatchState={Batch.State}, [REDACTED])";
}

internal sealed class AiNarrativeGenerateOutcome
{
    internal AiNarrativeGenerateOutcome(
        AiNarrativeViewerProjection projection,
        AiNarrativeSnapshotEntry appendedEntry)
    {
        ArgumentNullException.ThrowIfNull(projection);
        ArgumentNullException.ThrowIfNull(appendedEntry);

        Projection = projection;
        AppendedEntry = appendedEntry;
    }

    public AiNarrativeViewerProjection Projection { get; }

    public AiNarrativeSnapshotEntry AppendedEntry { get; }

    public override string ToString() =>
        $"AiNarrativeGenerateOutcome(GameRevision={Projection.GameRevision}, EntrySequence={AppendedEntry.Sequence}, [REDACTED])";
}

internal sealed record AiNarrativeLifecycleResult(
    bool CancelledInFlight,
    bool ClearedCollectingBatch,
    bool ClearedHistory)
{
    public override string ToString() =>
        $"AiNarrativeLifecycleResult {{ CancelledInFlight = {CancelledInFlight}, ClearedCollectingBatch = {ClearedCollectingBatch}, ClearedHistory = {ClearedHistory} }}";
}
