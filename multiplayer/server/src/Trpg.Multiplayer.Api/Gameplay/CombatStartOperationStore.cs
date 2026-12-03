using System.Collections.ObjectModel;

namespace Trpg.Multiplayer.Api.Gameplay;

internal enum CombatStartOperationPhase
{
    Prepared,
    Continuing,
    Completed,
    NoCommitTerminal,
    AdvancedTerminal,
    ConsistencyFailureTerminal,
    Expired
}

internal sealed record CombatStartFingerprint(
    long ExpectedGameRevision,
    string EncounterId,
    IReadOnlyList<Guid> CharacterIds);

internal sealed record CombatStartOperationKey(Guid RoomId, Guid HostPlayerId, Guid RequestId);

internal sealed class CombatStartOperation(
    CombatStartOperationKey key,
    CombatStartFingerprint fingerprint,
    DateTimeOffset createdAt)
{
    public CombatStartOperationKey Key { get; } = key;

    public CombatStartFingerprint Fingerprint { get; } = fingerprint;

    public DateTimeOffset CreatedAt { get; } = createdAt;

    public CombatStartOperationPhase Phase { get; internal set; } = CombatStartOperationPhase.Prepared;

    public bool IsActive { get; internal set; }

    public Guid? CombatId { get; internal set; }

    public MultiplayerGameState? LastCommittedState { get; internal set; }

    public bool PublicationConfirmed { get; internal set; }

    public int ContinuationAttempts { get; internal set; }

    public GameSnapshot? CompletedSnapshot { get; internal set; }

    public CombatStartError? TerminalError { get; internal set; }

    public long? TerminalCurrentGameRevision { get; internal set; }
}

internal enum CombatStartOperationStoreError
{
    RequestIdConflict,
    RequestInProgress,
    RequestRecoveryExpired,
    RequestStoreFull
}

internal sealed record CombatStartOperationLease(
    CombatStartOperation? Operation,
    CombatStartOperationStoreError? Error,
    bool Created);

internal sealed class CombatStartOperationStore
{
    internal static readonly TimeSpan Retention = TimeSpan.FromMinutes(15);
    internal const int MaximumOperations = 256;
    private readonly Dictionary<(Guid RoomId, Guid RequestId), CombatStartOperation> operations = new();
    private readonly object sync = new();

    internal bool HasUnresolvedOperation(Guid roomId)
    {
        lock (sync)
        {
            return operations.Values.Any(operation => operation.Key.RoomId == roomId
                && (operation.IsActive || operation.Phase is CombatStartOperationPhase.Continuing
                    or CombatStartOperationPhase.ConsistencyFailureTerminal));
        }
    }

    public CombatStartOperationLease GetOrCreate(
        CombatStartOperationKey key,
        CombatStartFingerprint fingerprint,
        DateTimeOffset now,
        Func<Guid, bool>? isRoomClosedOrMissing = null)
    {
        lock (sync)
        {
            ExpireOperations(now, isRoomClosedOrMissing);
            var lookupKey = (key.RoomId, key.RequestId);
            if (operations.TryGetValue(lookupKey, out var sameRequest))
            {
                if (sameRequest.Key.HostPlayerId != key.HostPlayerId
                    || !SameFingerprint(sameRequest.Fingerprint, fingerprint))
                {
                    return new CombatStartOperationLease(null, CombatStartOperationStoreError.RequestIdConflict, false);
                }

                if (sameRequest.IsActive)
                {
                    return new CombatStartOperationLease(null, CombatStartOperationStoreError.RequestInProgress, false);
                }

                if (sameRequest.Phase == CombatStartOperationPhase.Expired)
                {
                    return new CombatStartOperationLease(null, CombatStartOperationStoreError.RequestRecoveryExpired, false);
                }

                sameRequest.IsActive = true;
                return new CombatStartOperationLease(sameRequest, null, false);
            }

            if (operations.Count >= MaximumOperations)
            {
                return new CombatStartOperationLease(null, CombatStartOperationStoreError.RequestStoreFull, false);
            }

            var canonicalFingerprint = fingerprint with
            {
                CharacterIds = new ReadOnlyCollection<Guid>(fingerprint.CharacterIds.ToArray())
            };
            var created = new CombatStartOperation(key, canonicalFingerprint, now)
            {
                IsActive = true
            };
            operations[lookupKey] = created;
            return new CombatStartOperationLease(created, null, true);
        }
    }

    public void Release(CombatStartOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        lock (sync)
        {
            operation.IsActive = false;
        }
    }

    public void MarkNoCommit(CombatStartOperation operation, CombatStartError error, long? currentGameRevision = null)
    {
        ArgumentNullException.ThrowIfNull(operation);
        lock (sync)
        {
            operation.LastCommittedState = null;
            operation.CompletedSnapshot = null;
            operation.TerminalError = error;
            operation.TerminalCurrentGameRevision = currentGameRevision;
            operation.Phase = CombatStartOperationPhase.NoCommitTerminal;
        }
    }

    public void RecordCommittedState(
        CombatStartOperation operation,
        MultiplayerGameState state,
        bool publicationConfirmed)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(state);
        lock (sync)
        {
            operation.LastCommittedState = state;
            operation.CombatId ??= state.Combat?.CombatId;
            operation.PublicationConfirmed = publicationConfirmed;
            operation.Phase = CombatStartOperationPhase.Continuing;
        }
    }

    public void ConfirmPublication(CombatStartOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        lock (sync)
        {
            operation.PublicationConfirmed = true;
        }
    }

    public int IncrementContinuationAttempts(CombatStartOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        lock (sync)
        {
            operation.ContinuationAttempts++;
            return operation.ContinuationAttempts;
        }
    }

    public void MarkCompleted(CombatStartOperation operation, GameSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (sync)
        {
            operation.CompletedSnapshot = snapshot;
            operation.LastCommittedState = null;
            operation.TerminalError = null;
            operation.TerminalCurrentGameRevision = null;
            operation.Phase = CombatStartOperationPhase.Completed;
        }
    }

    public void MarkAdvancedTerminal(CombatStartOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        lock (sync)
        {
            operation.LastCommittedState = null;
            operation.CompletedSnapshot = null;
            operation.TerminalError = CombatStartError.StaleGameRevision;
            operation.TerminalCurrentGameRevision = null;
            operation.Phase = CombatStartOperationPhase.AdvancedTerminal;
        }
    }

    public void MarkConsistencyFailure(CombatStartOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        lock (sync)
        {
            operation.LastCommittedState = null;
            operation.CompletedSnapshot = null;
            operation.TerminalError = CombatStartError.CombatConsistencyFailure;
            operation.TerminalCurrentGameRevision = null;
            operation.Phase = CombatStartOperationPhase.ConsistencyFailureTerminal;
        }
    }

    private void ExpireOperations(DateTimeOffset now, Func<Guid, bool>? isRoomClosedOrMissing)
    {
        List<(Guid RoomId, Guid RequestId)>? removable = null;
        foreach (var (lookupKey, operation) in operations)
        {
            // Never mutate or reclaim an active lease while an operation is executing.
            if (operation.IsActive)
            {
                continue;
            }

            // A closed or removed room cannot reopen or accept new mutations; reclaiming inactive records is provably safe.
            if (isRoomClosedOrMissing?.Invoke(operation.Key.RoomId) == true)
            {
                removable ??= [];
                removable.Add(lookupKey);
                continue;
            }

            if (now - operation.CreatedAt < Retention)
            {
                continue;
            }

            // Completed exact replays and confirmed no-commit failures have bounded retention and are safe to reclaim after expiry.
            if (operation.Phase is CombatStartOperationPhase.Completed or CombatStartOperationPhase.NoCommitTerminal)
            {
                removable ??= [];
                removable.Add(lookupKey);
                continue;
            }

            // Preserve compact tombstones for uncertain, advanced, and consistency-failed records for the open room/process lifetime.
            operation.LastCommittedState = null;
            operation.CompletedSnapshot = null;
            if (operation.Phase != CombatStartOperationPhase.ConsistencyFailureTerminal)
            {
                operation.Phase = CombatStartOperationPhase.Expired;
            }
        }

        if (removable is null)
        {
            return;
        }

        foreach (var lookupKey in removable)
        {
            operations.Remove(lookupKey);
        }
    }

    private static bool SameFingerprint(CombatStartFingerprint left, CombatStartFingerprint right) =>
        left.ExpectedGameRevision == right.ExpectedGameRevision
        && string.Equals(left.EncounterId, right.EncounterId, StringComparison.Ordinal)
        && left.CharacterIds.SequenceEqual(right.CharacterIds);
}
