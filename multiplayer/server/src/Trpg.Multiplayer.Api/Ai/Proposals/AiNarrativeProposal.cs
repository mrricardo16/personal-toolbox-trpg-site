using System.Collections.Frozen;

namespace Trpg.Multiplayer.Api.Ai.Proposals;

internal static class AiNarrativeProposalProtocol
{
    public const string ProtocolName = "multiplayer-narrative-proposal-v1";
    public const int MaxPayloadBytes = 16 * 1024;
    public const int MaxNarrativeLength = 4000;
    public const int MaxJsonDepth = 8;

    public const string RequestIdField = "requestId";
    public const string BaseRevisionField = "baseRevision";
    public const string NarrativeField = "narrative";
}

internal sealed record AiNarrativeProposalExpectation(
    Guid ExpectedRequestId,
    long ExpectedBaseRevision);

internal enum AiNarrativeProposalFailureCode
{
    InvalidExpectation,
    EmptyPayload,
    PayloadTooLarge,
    InvalidUtf8,
    MalformedJson,
    ExcessiveNesting,
    TrailingData,
    InvalidRootType,
    DuplicateField,
    UnknownField,
    MissingRequiredField,
    InvalidRequestId,
    RequestIdMismatch,
    InvalidBaseRevision,
    BaseRevisionMismatch,
    InvalidNarrative,
    NarrativeTooLong
}

internal static class AiNarrativeProposalFailureCodes
{
    public const string InvalidExpectation = "proposal_invalid_expectation";
    public const string EmptyPayload = "proposal_empty_payload";
    public const string PayloadTooLarge = "proposal_payload_too_large";
    public const string InvalidUtf8 = "proposal_invalid_utf8";
    public const string MalformedJson = "proposal_malformed_json";
    public const string ExcessiveNesting = "proposal_excessive_nesting";
    public const string TrailingData = "proposal_trailing_data";
    public const string InvalidRootType = "proposal_invalid_root_type";
    public const string DuplicateField = "proposal_duplicate_field";
    public const string UnknownField = "proposal_unknown_field";
    public const string MissingRequiredField = "proposal_missing_required_field";
    public const string InvalidRequestId = "proposal_invalid_request_id";
    public const string RequestIdMismatch = "proposal_request_id_mismatch";
    public const string InvalidBaseRevision = "proposal_invalid_base_revision";
    public const string BaseRevisionMismatch = "proposal_base_revision_mismatch";
    public const string InvalidNarrative = "proposal_invalid_narrative";
    public const string NarrativeTooLong = "proposal_narrative_too_long";

    public static IReadOnlySet<string> All { get; } = new[]
    {
        InvalidExpectation,
        EmptyPayload,
        PayloadTooLarge,
        InvalidUtf8,
        MalformedJson,
        ExcessiveNesting,
        TrailingData,
        InvalidRootType,
        DuplicateField,
        UnknownField,
        MissingRequiredField,
        InvalidRequestId,
        RequestIdMismatch,
        InvalidBaseRevision,
        BaseRevisionMismatch,
        InvalidNarrative,
        NarrativeTooLong
    }.ToFrozenSet(StringComparer.Ordinal);

    public static string ToCode(AiNarrativeProposalFailureCode failure) => failure switch
    {
        AiNarrativeProposalFailureCode.InvalidExpectation => InvalidExpectation,
        AiNarrativeProposalFailureCode.EmptyPayload => EmptyPayload,
        AiNarrativeProposalFailureCode.PayloadTooLarge => PayloadTooLarge,
        AiNarrativeProposalFailureCode.InvalidUtf8 => InvalidUtf8,
        AiNarrativeProposalFailureCode.MalformedJson => MalformedJson,
        AiNarrativeProposalFailureCode.ExcessiveNesting => ExcessiveNesting,
        AiNarrativeProposalFailureCode.TrailingData => TrailingData,
        AiNarrativeProposalFailureCode.InvalidRootType => InvalidRootType,
        AiNarrativeProposalFailureCode.DuplicateField => DuplicateField,
        AiNarrativeProposalFailureCode.UnknownField => UnknownField,
        AiNarrativeProposalFailureCode.MissingRequiredField => MissingRequiredField,
        AiNarrativeProposalFailureCode.InvalidRequestId => InvalidRequestId,
        AiNarrativeProposalFailureCode.RequestIdMismatch => RequestIdMismatch,
        AiNarrativeProposalFailureCode.InvalidBaseRevision => InvalidBaseRevision,
        AiNarrativeProposalFailureCode.BaseRevisionMismatch => BaseRevisionMismatch,
        AiNarrativeProposalFailureCode.InvalidNarrative => InvalidNarrative,
        AiNarrativeProposalFailureCode.NarrativeTooLong => NarrativeTooLong,
        _ => MalformedJson
    };
}

/// <summary>
/// Validated immutable narrative-only AI proposal for protocol <see cref="AiNarrativeProposalProtocol.ProtocolName"/>.
/// <see cref="Narrative"/> remains untrusted plain text (never authoritative game state and never HTML).
/// </summary>
internal sealed class AiNarrativeProposal : IEquatable<AiNarrativeProposal>
{
    internal AiNarrativeProposal(Guid requestId, long baseRevision, string narrative)
    {
        if (requestId == Guid.Empty)
        {
            throw new ArgumentException("RequestId must be a non-empty GUID.", nameof(requestId));
        }

        if (baseRevision <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(baseRevision), "BaseRevision must be a positive integer.");
        }

        if (string.IsNullOrWhiteSpace(narrative) || narrative.Length > AiNarrativeProposalProtocol.MaxNarrativeLength)
        {
            throw new ArgumentException("Narrative must be a non-empty bounded plain string.", nameof(narrative));
        }

        RequestId = requestId;
        BaseRevision = baseRevision;
        Narrative = narrative;
    }

    public string ProtocolName => AiNarrativeProposalProtocol.ProtocolName;

    public Guid RequestId { get; }

    public long BaseRevision { get; }

    /// <summary>
    /// Untrusted plain-text narrative for future caller consumption only.
    /// Must never be treated as canonical game state or rendered as HTML.
    /// </summary>
    public string Narrative { get; }

    public bool Equals(AiNarrativeProposal? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return RequestId == other.RequestId
            && BaseRevision == other.BaseRevision
            && string.Equals(Narrative, other.Narrative, StringComparison.Ordinal);
    }

    public override bool Equals(object? obj) => obj is AiNarrativeProposal other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(RequestId, BaseRevision, StringComparer.Ordinal.GetHashCode(Narrative));

    public override string ToString() =>
        $"AiNarrativeProposal(Protocol={ProtocolName}, RequestId={RequestId:D}, BaseRevision={BaseRevision}, NarrativeLength={Narrative.Length})";
}

internal sealed class AiNarrativeProposalValidationResult
{
    private AiNarrativeProposalValidationResult(
        AiNarrativeProposal? proposal,
        AiNarrativeProposalFailureCode? failure)
    {
        Proposal = proposal;
        Failure = failure;
        FailureCode = failure is { } code
            ? AiNarrativeProposalFailureCodes.ToCode(code)
            : null;
    }

    public AiNarrativeProposal? Proposal { get; }

    public AiNarrativeProposalFailureCode? Failure { get; }

    public string? FailureCode { get; }

    public bool IsSuccess => Failure is null && Proposal is not null;

    public static AiNarrativeProposalValidationResult Success(AiNarrativeProposal proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        return new AiNarrativeProposalValidationResult(proposal, null);
    }

    public static AiNarrativeProposalValidationResult Fail(AiNarrativeProposalFailureCode failure) =>
        new(null, failure);

    public override string ToString() => IsSuccess
        ? $"AiNarrativeProposalValidationResult(Succeeded: RequestId={Proposal!.RequestId:D}, BaseRevision={Proposal.BaseRevision})"
        : $"AiNarrativeProposalValidationResult(Failed: {FailureCode})";
}
