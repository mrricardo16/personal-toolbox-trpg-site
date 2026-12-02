using System.Collections.ObjectModel;
using Trpg.Multiplayer.Api.Ai.Proposals;

namespace Trpg.Multiplayer.Api.Ai.Narrative;

/// <summary>
/// Immutable server-owned presentation history for public AI Keeper narration within a single room.
/// <para>
/// Architectural boundaries:
/// <list type="bullet">
///   <item>Narration entries are untrusted plain-text presentation only, never canonical gameplay facts or state mutations.</item>
///   <item>Proposal validation proves wire shape and server expectation match only; it does not prove narration true.</item>
///   <item>Context privacy (ensuring prompts contain only public room facts) is the responsibility of Phases 3E/3H.</item>
///   <item>This is a bounded read history (last 32 entries), not a full replay registry; Phases 3F/3H must enforce
///   exact active request tokens, canonical recheck under the room mutation gate, CAS/publish-once semantics,
///   and must not allow replay of evicted request IDs.</item>
/// </list>
/// </para>
/// </summary>
internal sealed class AiNarrativeHistory
{
    private readonly ReadOnlyCollection<AiNarrativeEntry> _entries;

    private AiNarrativeHistory(string roomId, long sequence, ReadOnlyCollection<AiNarrativeEntry> entries)
    {
        RoomId = roomId;
        Sequence = sequence;
        _entries = entries;
    }

    public string RoomId { get; }

    public long Sequence { get; }

    public IReadOnlyList<AiNarrativeEntry> Entries => _entries;

    public static AiNarrativeHistory Create(string roomId) =>
        CreateAtSequenceBoundary(roomId, AiNarrativeHistoryProtocol.InitialSequence);

    /// <summary>
    /// Internal sequence-boundary factory with empty entries and no raw text input,
    /// enabling deterministic testing of high-sequence and overflow boundaries.
    /// </summary>
    internal static AiNarrativeHistory CreateAtSequenceBoundary(string roomId, long initialSequence)
    {
        if (string.IsNullOrWhiteSpace(roomId) || roomId.Trim().Length != roomId.Length)
        {
            throw new ArgumentException("RoomId must be a non-empty trimmed string.", nameof(roomId));
        }

        if (initialSequence < AiNarrativeHistoryProtocol.InitialSequence)
        {
            throw new ArgumentOutOfRangeException(nameof(initialSequence), "Initial sequence cannot be negative.");
        }

        return new AiNarrativeHistory(roomId, initialSequence, ReadOnlyCollection<AiNarrativeEntry>.Empty);
    }

    public AiNarrativeAppendResult TryAppend(
        AiNarrativeProposal? proposal,
        long expectedHistorySequence,
        long currentGameRevision)
    {
        if (proposal is null)
        {
            return AiNarrativeAppendResult.Fail(this, AiNarrativeAppendFailureCode.InvalidProposal);
        }

        if (proposal.RequestId == Guid.Empty)
        {
            return AiNarrativeAppendResult.Fail(this, AiNarrativeAppendFailureCode.InvalidRequestId);
        }

        if (proposal.BaseRevision <= 0
            || string.IsNullOrWhiteSpace(proposal.Narrative)
            || proposal.Narrative.Length > AiNarrativeProposalProtocol.MaxNarrativeLength)
        {
            return AiNarrativeAppendResult.Fail(this, AiNarrativeAppendFailureCode.InvalidProposal);
        }

        if (currentGameRevision <= 0)
        {
            return AiNarrativeAppendResult.Fail(this, AiNarrativeAppendFailureCode.InvalidGameRevision);
        }

        if (expectedHistorySequence != Sequence)
        {
            return AiNarrativeAppendResult.Fail(this, AiNarrativeAppendFailureCode.StaleHistorySequence);
        }

        if (currentGameRevision != proposal.BaseRevision)
        {
            return AiNarrativeAppendResult.Fail(this, AiNarrativeAppendFailureCode.StaleGameRevision);
        }

        for (var i = 0; i < _entries.Count; i++)
        {
            if (_entries[i].RequestId == proposal.RequestId)
            {
                return AiNarrativeAppendResult.Fail(this, AiNarrativeAppendFailureCode.DuplicateRequestId);
            }
        }

        if (Sequence == long.MaxValue)
        {
            return AiNarrativeAppendResult.Fail(this, AiNarrativeAppendFailureCode.SequenceOverflow);
        }

        long nextSequence;
        try
        {
            nextSequence = checked(Sequence + 1);
        }
        catch (OverflowException)
        {
            return AiNarrativeAppendResult.Fail(this, AiNarrativeAppendFailureCode.SequenceOverflow);
        }

        var entry = AiNarrativeEntry.CreateValidated(nextSequence, proposal);
        var nextEntries = CopyWithAppendAndBoundedEviction(_entries, entry);
        var nextHistory = new AiNarrativeHistory(RoomId, nextSequence, nextEntries);
        return AiNarrativeAppendResult.Success(nextHistory, entry);
    }

    public AiNarrativeSnapshot ToSnapshot()
    {
        if (_entries.Count == 0)
        {
            return new AiNarrativeSnapshot(RoomId, Sequence, ReadOnlyCollection<AiNarrativeSnapshotEntry>.Empty);
        }

        var projected = new AiNarrativeSnapshotEntry[_entries.Count];
        for (var i = 0; i < _entries.Count; i++)
        {
            projected[i] = _entries[i].ToSnapshotEntry();
        }

        return new AiNarrativeSnapshot(RoomId, Sequence, Array.AsReadOnly(projected));
    }

    public override string ToString() =>
        $"AiNarrativeHistory(RoomId={RoomId}, Sequence={Sequence}, EntryCount={_entries.Count})";

    private static ReadOnlyCollection<AiNarrativeEntry> CopyWithAppendAndBoundedEviction(
        ReadOnlyCollection<AiNarrativeEntry> currentEntries,
        AiNarrativeEntry nextEntry)
    {
        var currentCount = currentEntries.Count;
        if (currentCount < AiNarrativeHistoryProtocol.MaxRetainedEntries)
        {
            var expanded = new AiNarrativeEntry[currentCount + 1];
            for (var i = 0; i < currentCount; i++)
            {
                expanded[i] = currentEntries[i];
            }

            expanded[currentCount] = nextEntry;
            return Array.AsReadOnly(expanded);
        }

        // Deterministic oldest-first eviction only on successful append when already at capacity.
        var shifted = new AiNarrativeEntry[AiNarrativeHistoryProtocol.MaxRetainedEntries];
        var startIndex = currentCount - AiNarrativeHistoryProtocol.MaxRetainedEntries + 1;
        for (var i = startIndex; i < currentCount; i++)
        {
            shifted[i - startIndex] = currentEntries[i];
        }

        shifted[AiNarrativeHistoryProtocol.MaxRetainedEntries - 1] = nextEntry;
        return Array.AsReadOnly(shifted);
    }
}
