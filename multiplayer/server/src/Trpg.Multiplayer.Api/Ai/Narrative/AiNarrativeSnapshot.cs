using System.Collections.Frozen;
using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using Trpg.Multiplayer.Api.Ai.Proposals;

namespace Trpg.Multiplayer.Api.Ai.Narrative;

internal static class AiNarrativeHistoryProtocol
{
    public const int MaxRetainedEntries = 32;
    public const long InitialSequence = 0;

    public const string RoomIdField = "roomId";
    public const string SequenceField = "sequence";
    public const string EntriesField = "entries";
    public const string RequestIdField = "requestId";
    public const string BaseRevisionField = "baseRevision";
    public const string NarrativeField = "narrative";
}

internal enum AiNarrativeAppendFailureCode
{
    InvalidProposal,
    InvalidRequestId,
    InvalidGameRevision,
    StaleHistorySequence,
    StaleGameRevision,
    DuplicateRequestId,
    SequenceOverflow
}

internal static class AiNarrativeAppendFailureCodes
{
    public const string InvalidProposal = "narrative_invalid_proposal";
    public const string InvalidRequestId = "narrative_invalid_request_id";
    public const string InvalidGameRevision = "narrative_invalid_game_revision";
    public const string StaleHistorySequence = "narrative_stale_history_sequence";
    public const string StaleGameRevision = "narrative_stale_game_revision";
    public const string DuplicateRequestId = "narrative_duplicate_request_id";
    public const string SequenceOverflow = "narrative_sequence_overflow";

    public static IReadOnlySet<string> All { get; } = new[]
    {
        InvalidProposal,
        InvalidRequestId,
        InvalidGameRevision,
        StaleHistorySequence,
        StaleGameRevision,
        DuplicateRequestId,
        SequenceOverflow
    }.ToFrozenSet(StringComparer.Ordinal);

    public static string ToCode(AiNarrativeAppendFailureCode failure) => failure switch
    {
        AiNarrativeAppendFailureCode.InvalidProposal => InvalidProposal,
        AiNarrativeAppendFailureCode.InvalidRequestId => InvalidRequestId,
        AiNarrativeAppendFailureCode.InvalidGameRevision => InvalidGameRevision,
        AiNarrativeAppendFailureCode.StaleHistorySequence => StaleHistorySequence,
        AiNarrativeAppendFailureCode.StaleGameRevision => StaleGameRevision,
        AiNarrativeAppendFailureCode.DuplicateRequestId => DuplicateRequestId,
        AiNarrativeAppendFailureCode.SequenceOverflow => SequenceOverflow,
        _ => InvalidProposal
    };
}

/// <summary>
/// Immutable server-owned public narration entry retained inside <see cref="AiNarrativeHistory"/>.
/// Entries are presentation-only plain text and never represent canonical gameplay facts.
/// </summary>
internal sealed class AiNarrativeEntry : IEquatable<AiNarrativeEntry>
{
    private AiNarrativeEntry(long sequence, Guid requestId, long baseRevision, string narrative)
    {
        Sequence = sequence;
        RequestId = requestId;
        BaseRevision = baseRevision;
        Narrative = narrative;
    }

    public long Sequence { get; }

    public Guid RequestId { get; }

    public long BaseRevision { get; }

    public string Narrative { get; }

    internal static AiNarrativeEntry CreateValidated(long sequence, AiNarrativeProposal proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        if (sequence <= AiNarrativeHistoryProtocol.InitialSequence)
        {
            throw new ArgumentOutOfRangeException(nameof(sequence), "Entry sequence must be positive.");
        }

        return new AiNarrativeEntry(sequence, proposal.RequestId, proposal.BaseRevision, proposal.Narrative);
    }

    internal AiNarrativeSnapshotEntry ToSnapshotEntry() =>
        new(Sequence, RequestId, BaseRevision, Narrative);

    public bool Equals(AiNarrativeEntry? other)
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
            && RequestId == other.RequestId
            && BaseRevision == other.BaseRevision
            && string.Equals(Narrative, other.Narrative, StringComparison.Ordinal);
    }

    public override bool Equals(object? obj) => obj is AiNarrativeEntry other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(Sequence, RequestId, BaseRevision, StringComparer.Ordinal.GetHashCode(Narrative));

    public override string ToString() =>
        $"AiNarrativeEntry(Sequence={Sequence}, RequestId={RequestId:D}, BaseRevision={BaseRevision}, NarrativeLength={Narrative.Length})";
}

/// <summary>
/// Explicit public-wire projection of a single narration entry containing only the four safe fields.
/// </summary>
internal sealed class AiNarrativeSnapshotEntry : IEquatable<AiNarrativeSnapshotEntry>
{
    internal AiNarrativeSnapshotEntry(long sequence, Guid requestId, long baseRevision, string narrative)
    {
        if (sequence <= AiNarrativeHistoryProtocol.InitialSequence)
        {
            throw new ArgumentOutOfRangeException(nameof(sequence), "Entry sequence must be positive.");
        }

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

        Sequence = sequence;
        RequestId = requestId;
        BaseRevision = baseRevision;
        Narrative = narrative;
    }

    [JsonPropertyName(AiNarrativeHistoryProtocol.SequenceField)]
    public long Sequence { get; }

    [JsonPropertyName(AiNarrativeHistoryProtocol.RequestIdField)]
    public Guid RequestId { get; }

    [JsonPropertyName(AiNarrativeHistoryProtocol.BaseRevisionField)]
    public long BaseRevision { get; }

    [JsonPropertyName(AiNarrativeHistoryProtocol.NarrativeField)]
    public string Narrative { get; }

    public bool Equals(AiNarrativeSnapshotEntry? other)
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
            && RequestId == other.RequestId
            && BaseRevision == other.BaseRevision
            && string.Equals(Narrative, other.Narrative, StringComparison.Ordinal);
    }

    public override bool Equals(object? obj) => obj is AiNarrativeSnapshotEntry other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(Sequence, RequestId, BaseRevision, StringComparer.Ordinal.GetHashCode(Narrative));

    public override string ToString() =>
        $"AiNarrativeSnapshotEntry(Sequence={Sequence}, RequestId={RequestId:D}, BaseRevision={BaseRevision}, NarrativeLength={Narrative.Length})";
}

/// <summary>
/// Explicit public-wire projection of a room's bounded narration history.
/// Contains only public room identifier, monotonic sequence, and safe public narration entries;
/// never includes owner/private content, credentials, or raw failure diagnostics.
/// </summary>
internal sealed class AiNarrativeSnapshot : IEquatable<AiNarrativeSnapshot>
{
    private readonly ReadOnlyCollection<AiNarrativeSnapshotEntry> _entries;

    internal AiNarrativeSnapshot(string roomId, long sequence, ReadOnlyCollection<AiNarrativeSnapshotEntry> entries)
    {
        if (string.IsNullOrWhiteSpace(roomId) || roomId.Trim().Length != roomId.Length)
        {
            throw new ArgumentException("RoomId must be a non-empty trimmed string.", nameof(roomId));
        }

        if (sequence < AiNarrativeHistoryProtocol.InitialSequence)
        {
            throw new ArgumentOutOfRangeException(nameof(sequence), "Sequence cannot be negative.");
        }

        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count > AiNarrativeHistoryProtocol.MaxRetainedEntries)
        {
            throw new ArgumentOutOfRangeException(
                nameof(entries),
                $"Snapshot cannot contain more than {AiNarrativeHistoryProtocol.MaxRetainedEntries} entries.");
        }

        RoomId = roomId;
        Sequence = sequence;
        _entries = entries;
    }

    [JsonPropertyName(AiNarrativeHistoryProtocol.RoomIdField)]
    public string RoomId { get; }

    [JsonPropertyName(AiNarrativeHistoryProtocol.SequenceField)]
    public long Sequence { get; }

    [JsonPropertyName(AiNarrativeHistoryProtocol.EntriesField)]
    public IReadOnlyList<AiNarrativeSnapshotEntry> Entries => _entries;

    public bool Equals(AiNarrativeSnapshot? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (!string.Equals(RoomId, other.RoomId, StringComparison.Ordinal)
            || Sequence != other.Sequence
            || _entries.Count != other._entries.Count)
        {
            return false;
        }

        for (var i = 0; i < _entries.Count; i++)
        {
            if (!_entries[i].Equals(other._entries[i]))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is AiNarrativeSnapshot other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(RoomId, StringComparer.Ordinal);
        hash.Add(Sequence);
        foreach (var entry in _entries)
        {
            hash.Add(entry);
        }

        return hash.ToHashCode();
    }

    public override string ToString() =>
        $"AiNarrativeSnapshot(RoomId={RoomId}, Sequence={Sequence}, EntryCount={_entries.Count})";
}

internal sealed class AiNarrativeAppendResult
{
    private AiNarrativeAppendResult(
        AiNarrativeHistory history,
        AiNarrativeEntry? appendedEntry,
        AiNarrativeAppendFailureCode? failure)
    {
        History = history;
        AppendedEntry = appendedEntry;
        Failure = failure;
        FailureCode = failure is { } code
            ? AiNarrativeAppendFailureCodes.ToCode(code)
            : null;
    }

    public AiNarrativeHistory History { get; }

    public AiNarrativeEntry? AppendedEntry { get; }

    public AiNarrativeAppendFailureCode? Failure { get; }

    public string? FailureCode { get; }

    public bool IsSuccess => Failure is null && AppendedEntry is not null;

    internal static AiNarrativeAppendResult Success(AiNarrativeHistory nextHistory, AiNarrativeEntry appendedEntry)
    {
        ArgumentNullException.ThrowIfNull(nextHistory);
        ArgumentNullException.ThrowIfNull(appendedEntry);
        return new AiNarrativeAppendResult(nextHistory, appendedEntry, null);
    }

    internal static AiNarrativeAppendResult Fail(AiNarrativeHistory unchangedHistory, AiNarrativeAppendFailureCode failure)
    {
        ArgumentNullException.ThrowIfNull(unchangedHistory);
        return new AiNarrativeAppendResult(unchangedHistory, null, failure);
    }

    public override string ToString() => IsSuccess
        ? $"AiNarrativeAppendResult(Succeeded: RoomId={History.RoomId}, Sequence={History.Sequence}, RequestId={AppendedEntry!.RequestId:D})"
        : $"AiNarrativeAppendResult(Failed: {FailureCode}, RoomId={History.RoomId}, Sequence={History.Sequence})";
}
