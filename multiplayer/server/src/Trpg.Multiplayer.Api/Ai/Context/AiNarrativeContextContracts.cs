using System.Collections.Frozen;
using Trpg.Multiplayer.Api.Ai.Gateway;
using Trpg.Multiplayer.Api.Ai.Narrative;
using Trpg.Multiplayer.Api.Ai.Proposals;
using Trpg.Multiplayer.Api.Gameplay;

namespace Trpg.Multiplayer.Api.Ai.Context;

internal static class AiNarrativeContextLimits
{
    public const string ContextVersion = "multiplayer-public-narrative-context-v1";
    public const string ProposalProtocolName = AiNarrativeProposalProtocol.ProtocolName;
    public const int MaxDeclarations = 16;
    public const int MaxDeclarationTextBytes = 1024;
    public const int MaxTotalDeclarationTextBytes = 8192;
    public const int MaxInputHistoryEntries = AiNarrativeHistoryProtocol.MaxRetainedEntries;
    public const int MaxHistoryInputScanLimit = 256;
    public const int MaxSelectedHistoryEntries = 6;
    public const int MaxHistoryEntryTextBytes = 1024;
    public const int MaxTotalHistoryTextBytes = 4096;
    public const int MaxScenarioSceneDescriptionBytes = 1536;
    public const int MaxScenarioEndingSummaryBytes = 768;
    public const int MaxScenarioActions = 16;
    public const int MaxScenarioExits = 12;
    public const int MaxScenarioNpcs = 8;
    public const int MaxScenarioNpcDescriptorBytes = 384;
    public const int MaxScenarioPublicEvents = 8;
    public const int MaxScenarioPublicEventSummaryBytes = 384;
    public const int MaxScenarioBriefingFieldBytes = 768;
    public const int MaxScenarioBriefingItemBytes = 256;
    public const int MaxScenarioBriefingObjectives = 6;
    public const int MaxScenarioBriefingKnownFacts = 6;
    public const string TruncationEllipsis = "...";
    public const int DefaultMaxCompletionTokens = 1200;
    public const double DefaultTemperature = 0.2;
    public const int MaxMessageBytes = AiCompletionGatewayOptions.DefaultMaxMessageBytes;
    public const int MaxTotalInputBytes = AiCompletionGatewayOptions.DefaultMaxTotalInputBytes;
    public const int MaxRequestBytes = AiCompletionGatewayOptions.DefaultMaxRequestBytes;
}

/// <summary>
/// Explicit public-only prior narration entry supplied by the server runtime for bounded
/// narrative continuity. Remains untrusted plain-text presentation, never canonical state
/// or privileged instructions.
/// </summary>
internal sealed class AiNarrativeRecentEntry : IEquatable<AiNarrativeRecentEntry>
{
    internal AiNarrativeRecentEntry(long sequence, long baseRevision, string narrative)
    {
        Sequence = sequence;
        BaseRevision = baseRevision;
        Narrative = narrative;
    }

    public long Sequence { get; }

    public long BaseRevision { get; }

    public string Narrative { get; }

    public bool Equals(AiNarrativeRecentEntry? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return Sequence == other.Sequence
            && BaseRevision == other.BaseRevision
            && string.Equals(Narrative, other.Narrative, StringComparison.Ordinal);
    }

    public override bool Equals(object? obj) => obj is AiNarrativeRecentEntry other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(Sequence, BaseRevision, Narrative is null ? 0 : StringComparer.Ordinal.GetHashCode(Narrative));

    public override string ToString() =>
        $"AiNarrativeRecentEntry {{ Sequence = {Sequence}, BaseRevision = {BaseRevision}, NarrativeLength = {Narrative?.Length ?? 0} }}";
}

/// <summary>
/// Explicit public player action declaration supplied by a future authenticated caller (Phase 3H).
/// Carries no player-controlled role or system instruction. <see cref="CharacterId"/> is used for
/// canonical roster validation only and is never emitted to outbound AI messages.
/// </summary>
internal sealed record AiPublicActionDeclaration(
    Guid CharacterId,
    string Text)
{
    public override string ToString() =>
        $"AiPublicActionDeclaration {{ HasCharacterId = {CharacterId != Guid.Empty}, TextLength = {Text?.Length ?? 0} }}";
}

/// <summary>
/// Immutable, bounded input snapshot for pure public-only AI narrative context construction.
/// Ownership and scheduling are the future Phase 3H caller's responsibility.
/// </summary>
internal sealed class AiNarrativeContextRequest
{
    private const int BoundedCopyLimit = AiNarrativeContextLimits.MaxDeclarations + 1;

    internal AiNarrativeContextRequest(
        MultiplayerGameState? gameState,
        Guid requestId,
        long expectedBaseRevision,
        IEnumerable<AiPublicActionDeclaration?>? publicDeclarations,
        IEnumerable<AiNarrativeRecentEntry?>? recentNarrativeHistory = null)
    {
        GameState = gameState;
        RequestId = requestId;
        ExpectedBaseRevision = expectedBaseRevision;

        if (publicDeclarations is null)
        {
            PublicDeclarations = null;
        }
        else
        {
            var copied = new List<AiPublicActionDeclaration?>();
            foreach (var declaration in publicDeclarations)
            {
                copied.Add(declaration);
                if (copied.Count >= BoundedCopyLimit)
                {
                    break;
                }
            }

            PublicDeclarations = Array.AsReadOnly(copied.ToArray());
        }

        RecentNarrativeHistory = CopyBoundedRecentHistory(recentNarrativeHistory);
    }

    public MultiplayerGameState? GameState { get; }

    public Guid RequestId { get; }

    public long ExpectedBaseRevision { get; }

    public IReadOnlyList<AiPublicActionDeclaration?>? PublicDeclarations { get; }

    public IReadOnlyList<AiNarrativeRecentEntry?> RecentNarrativeHistory { get; }

    public override string ToString() =>
        $"AiNarrativeContextRequest {{ RequestId = {RequestId:D}, ExpectedBaseRevision = {ExpectedBaseRevision}, DeclarationCount = {PublicDeclarations?.Count ?? 0}, RecentHistoryCount = {RecentNarrativeHistory.Count} }}";

    private static IReadOnlyList<AiNarrativeRecentEntry?> CopyBoundedRecentHistory(
        IEnumerable<AiNarrativeRecentEntry?>? history)
    {
        if (history is null)
        {
            return Array.Empty<AiNarrativeRecentEntry?>();
        }

        if (history is IReadOnlyList<AiNarrativeRecentEntry?> list)
        {
            if (list.Count == 0)
            {
                return Array.Empty<AiNarrativeRecentEntry?>();
            }

            var count = Math.Min(list.Count, AiNarrativeContextLimits.MaxInputHistoryEntries);
            var start = list.Count - count;
            var tail = new AiNarrativeRecentEntry?[count];
            for (var index = 0; index < count; index++)
            {
                tail[index] = list[start + index];
            }

            return Array.AsReadOnly(tail);
        }

        var window = new Queue<AiNarrativeRecentEntry?>(AiNarrativeContextLimits.MaxInputHistoryEntries);
        var scanned = 0;
        foreach (var entry in history)
        {
            if (window.Count == AiNarrativeContextLimits.MaxInputHistoryEntries)
            {
                window.Dequeue();
            }

            window.Enqueue(entry);
            scanned++;
            if (scanned >= AiNarrativeContextLimits.MaxHistoryInputScanLimit)
            {
                break;
            }
        }

        return window.Count == 0
            ? Array.Empty<AiNarrativeRecentEntry?>()
            : Array.AsReadOnly(window.ToArray());
    }
}

internal enum AiNarrativeContextFailureCode
{
    InvalidRequest,
    InvalidGameState,
    InvalidRequestId,
    InvalidBaseRevision,
    StaleRevision,
    CombatActive,
    UnrecognizedScene,
    EmptyDeclarations,
    TooManyDeclarations,
    InvalidDeclaration,
    InvalidCharacterId,
    UnknownCharacterId,
    DuplicateDeclaration,
    BlankDeclaration,
    InvalidUnicode,
    DeclarationTooLarge,
    TotalDeclarationsTooLarge,
    ContextTooLarge
}

internal static class AiNarrativeContextFailureCodes
{
    public const string InvalidRequest = "context_invalid_request";
    public const string InvalidGameState = "context_invalid_game_state";
    public const string InvalidRequestId = "context_invalid_request_id";
    public const string InvalidBaseRevision = "context_invalid_base_revision";
    public const string StaleRevision = "context_stale_revision";
    public const string CombatActive = "context_combat_active";
    public const string UnrecognizedScene = "context_unrecognized_scene";
    public const string EmptyDeclarations = "context_empty_declarations";
    public const string TooManyDeclarations = "context_too_many_declarations";
    public const string InvalidDeclaration = "context_invalid_declaration";
    public const string InvalidCharacterId = "context_invalid_character_id";
    public const string UnknownCharacterId = "context_unknown_character_id";
    public const string DuplicateDeclaration = "context_duplicate_declaration";
    public const string BlankDeclaration = "context_blank_declaration";
    public const string InvalidUnicode = "context_invalid_unicode";
    public const string DeclarationTooLarge = "context_declaration_too_large";
    public const string TotalDeclarationsTooLarge = "context_total_declarations_too_large";
    public const string ContextTooLarge = "context_too_large";

    public static IReadOnlySet<string> All { get; } = new[]
    {
        InvalidRequest,
        InvalidGameState,
        InvalidRequestId,
        InvalidBaseRevision,
        StaleRevision,
        CombatActive,
        UnrecognizedScene,
        EmptyDeclarations,
        TooManyDeclarations,
        InvalidDeclaration,
        InvalidCharacterId,
        UnknownCharacterId,
        DuplicateDeclaration,
        BlankDeclaration,
        InvalidUnicode,
        DeclarationTooLarge,
        TotalDeclarationsTooLarge,
        ContextTooLarge
    }.ToFrozenSet(StringComparer.Ordinal);

    public static string ToCode(AiNarrativeContextFailureCode failure) => failure switch
    {
        AiNarrativeContextFailureCode.InvalidRequest => InvalidRequest,
        AiNarrativeContextFailureCode.InvalidGameState => InvalidGameState,
        AiNarrativeContextFailureCode.InvalidRequestId => InvalidRequestId,
        AiNarrativeContextFailureCode.InvalidBaseRevision => InvalidBaseRevision,
        AiNarrativeContextFailureCode.StaleRevision => StaleRevision,
        AiNarrativeContextFailureCode.CombatActive => CombatActive,
        AiNarrativeContextFailureCode.UnrecognizedScene => UnrecognizedScene,
        AiNarrativeContextFailureCode.EmptyDeclarations => EmptyDeclarations,
        AiNarrativeContextFailureCode.TooManyDeclarations => TooManyDeclarations,
        AiNarrativeContextFailureCode.InvalidDeclaration => InvalidDeclaration,
        AiNarrativeContextFailureCode.InvalidCharacterId => InvalidCharacterId,
        AiNarrativeContextFailureCode.UnknownCharacterId => UnknownCharacterId,
        AiNarrativeContextFailureCode.DuplicateDeclaration => DuplicateDeclaration,
        AiNarrativeContextFailureCode.BlankDeclaration => BlankDeclaration,
        AiNarrativeContextFailureCode.InvalidUnicode => InvalidUnicode,
        AiNarrativeContextFailureCode.DeclarationTooLarge => DeclarationTooLarge,
        AiNarrativeContextFailureCode.TotalDeclarationsTooLarge => TotalDeclarationsTooLarge,
        AiNarrativeContextFailureCode.ContextTooLarge => ContextTooLarge,
        _ => InvalidRequest
    };
}

/// <summary>
/// Immutable built public-only narrative prompt context.
/// Output remains untrusted prompt material; Phase 3D strict proposal validation and
/// Phase 3H exact revision revalidation remain mandatory before any future delivery.
/// </summary>
internal sealed class AiNarrativeContext
{
    internal AiNarrativeContext(
        Guid requestId,
        long baseRevision,
        string sceneId,
        int declarationCount,
        int systemMessageUtf8Bytes,
        int userMessageUtf8Bytes,
        AiCompletionRequest completionRequest,
        int includedHistoryCount = 0,
        string? scenarioId = null,
        long? scenarioProgressionRevision = null)
    {
        if (requestId == Guid.Empty)
        {
            throw new ArgumentException("RequestId must be a non-empty GUID.", nameof(requestId));
        }

        if (baseRevision <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(baseRevision), "BaseRevision must be positive.");
        }

        if (includedHistoryCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(includedHistoryCount), "IncludedHistoryCount cannot be negative.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(sceneId);
        ArgumentNullException.ThrowIfNull(completionRequest);

        RequestId = requestId;
        BaseRevision = baseRevision;
        SceneId = sceneId;
        DeclarationCount = declarationCount;
        SystemMessageUtf8Bytes = systemMessageUtf8Bytes;
        UserMessageUtf8Bytes = userMessageUtf8Bytes;
        CompletionRequest = completionRequest;
        IncludedHistoryCount = includedHistoryCount;
        ScenarioId = scenarioId;
        ScenarioProgressionRevision = scenarioProgressionRevision;
    }

    public string ContextVersion => AiNarrativeContextLimits.ContextVersion;

    public string ProtocolName => AiNarrativeContextLimits.ProposalProtocolName;

    public Guid RequestId { get; }

    public long BaseRevision { get; }

    public string SceneId { get; }

    public int DeclarationCount { get; }

    public int IncludedHistoryCount { get; }

    public string? ScenarioId { get; }

    public long? ScenarioProgressionRevision { get; }

    public int SystemMessageUtf8Bytes { get; }

    public int UserMessageUtf8Bytes { get; }

    public AiCompletionRequest CompletionRequest { get; }

    public override string ToString() =>
        $"AiNarrativeContext(RequestId={RequestId:D}, BaseRevision={BaseRevision}, SceneId={SceneId}, ScenarioId={ScenarioId ?? "none"}, DeclarationCount={DeclarationCount}, IncludedHistoryCount={IncludedHistoryCount}, SystemBytes={SystemMessageUtf8Bytes}, UserBytes={UserMessageUtf8Bytes})";
}

internal sealed class AiNarrativeContextBuildResult
{
    private AiNarrativeContextBuildResult(
        AiNarrativeContext? context,
        AiNarrativeContextFailureCode? failure)
    {
        Context = context;
        Failure = failure;
        FailureCode = failure is { } code
            ? AiNarrativeContextFailureCodes.ToCode(code)
            : null;
    }

    public AiNarrativeContext? Context { get; }

    public AiNarrativeContextFailureCode? Failure { get; }

    public string? FailureCode { get; }

    public bool IsSuccess => Failure is null && Context is not null;

    public static AiNarrativeContextBuildResult Success(AiNarrativeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new AiNarrativeContextBuildResult(context, null);
    }

    public static AiNarrativeContextBuildResult Fail(AiNarrativeContextFailureCode failure) =>
        new(null, failure);

    public override string ToString() => IsSuccess
        ? $"AiNarrativeContextBuildResult(Succeeded: RequestId={Context!.RequestId:D}, BaseRevision={Context.BaseRevision}, DeclarationCount={Context.DeclarationCount})"
        : $"AiNarrativeContextBuildResult(Failed: {FailureCode})";
}
