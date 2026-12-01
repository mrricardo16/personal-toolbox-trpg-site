using Trpg.Multiplayer.Api.Gameplay;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Gameplay;

public sealed class CombatStartOperationStoreTests
{
    [Fact]
    public void ExpiredKnownNoCommitRecordsAreReclaimedForNewOperations()
    {
        var store = new CombatStartOperationStore();
        var now = DateTimeOffset.UtcNow;
        for (var index = 0; index < 256; index++)
        {
            var lease = store.GetOrCreate(
                Key(index),
                Fingerprint(),
                now);
            Assert.NotNull(lease.Operation);
            store.MarkNoCommit(lease.Operation!, CombatStartError.InvalidRoster);
            store.Release(lease.Operation!);
        }

        var next = store.GetOrCreate(
            Key(256),
            Fingerprint(),
            now.AddMinutes(16));

        Assert.NotNull(next.Operation);
        Assert.True(next.Created);
        store.Release(next.Operation!);
    }

    [Fact]
    public void ExpiredCompletedRecordsAreReclaimedAfterRetentionWindow()
    {
        var store = new CombatStartOperationStore();
        var now = DateTimeOffset.UtcNow;
        var snapshot = new GameSnapshot(
            Key(0).RoomId,
            2,
            "Active",
            now,
            []);

        for (var index = 0; index < 256; index++)
        {
            var lease = store.GetOrCreate(Key(index), Fingerprint(), now);
            Assert.NotNull(lease.Operation);
            store.MarkCompleted(lease.Operation!, snapshot);
            store.Release(lease.Operation!);
        }

        var withinRetention = store.GetOrCreate(Key(0), Fingerprint(), now.AddMinutes(14));
        Assert.NotNull(withinRetention.Operation);
        Assert.False(withinRetention.Created);
        Assert.Equal(CombatStartOperationPhase.Completed, withinRetention.Operation!.Phase);
        Assert.Same(snapshot, withinRetention.Operation.CompletedSnapshot);
        store.Release(withinRetention.Operation);

        var afterRetention = store.GetOrCreate(Key(256), Fingerprint(), now.AddMinutes(16));
        Assert.NotNull(afterRetention.Operation);
        Assert.True(afterRetention.Created);
        store.Release(afterRetention.Operation!);
    }

    [Fact]
    public void ExpiredCommittedRecordRemainsACompactTombstoneEvenAfterRevisionAdvances()
    {
        var store = new CombatStartOperationStore();
        var now = DateTimeOffset.UtcNow;
        var key = Key(1);
        var fingerprint = Fingerprint();
        var lease = store.GetOrCreate(key, fingerprint, now);
        Assert.NotNull(lease.Operation);
        var operation = lease.Operation!;
        store.RecordCommittedState(
            operation,
            new MultiplayerGameState(
                key.RoomId,
                2,
                MultiplayerGameStatus.Active,
                now,
                []),
            publicationConfirmed: false);
        store.Release(operation);

        var sameExpired = store.GetOrCreate(key, fingerprint, now.AddMinutes(16), _ => false);
        Assert.Equal(CombatStartOperationStoreError.RequestRecoveryExpired, sameExpired.Error);
        Assert.Null(sameExpired.Operation);
        Assert.Equal(CombatStartOperationPhase.Expired, operation.Phase);
        Assert.Null(operation.LastCommittedState);
        Assert.Null(operation.CompletedSnapshot);

        var changedFingerprint = store.GetOrCreate(
            key,
            fingerprint with { EncounterId = "other-encounter" },
            now.AddMinutes(17),
            _ => false);
        Assert.Equal(CombatStartOperationStoreError.RequestIdConflict, changedFingerprint.Error);
        Assert.Null(changedFingerprint.Operation);

        var differentHost = store.GetOrCreate(
            key with { HostPlayerId = Guid.Parse("99999999-0000-0000-0000-000000000009") },
            fingerprint,
            now.AddMinutes(18),
            _ => false);
        Assert.Equal(CombatStartOperationStoreError.RequestIdConflict, differentHost.Error);
        Assert.Null(differentHost.Operation);

        // Only when the room itself is closed/removed may the inactive tombstone be safely reclaimed.
        var afterRoomClosed = store.GetOrCreate(key, fingerprint, now.AddMinutes(19), roomId => roomId == key.RoomId);
        Assert.NotNull(afterRoomClosed.Operation);
        Assert.True(afterRoomClosed.Created);
        store.Release(afterRoomClosed.Operation!);
    }

    [Fact]
    public void ActiveLeaseCannotBeExpiredOrMutatedByAnotherRoom()
    {
        var store = new CombatStartOperationStore();
        var now = DateTimeOffset.UtcNow;
        var roomAKey = Key(1);
        var roomBKey = new CombatStartOperationKey(
            Guid.Parse("10000000-0000-0000-0000-000000000099"),
            roomAKey.HostPlayerId,
            Guid.Parse("30000000-0000-0000-0000-000000000099"));
        var fingerprint = Fingerprint();

        var leaseA = store.GetOrCreate(roomAKey, fingerprint, now);
        Assert.NotNull(leaseA.Operation);
        var committedState = new MultiplayerGameState(roomAKey.RoomId, 2, MultiplayerGameStatus.Active, now, []);
        store.RecordCommittedState(leaseA.Operation!, committedState, publicationConfirmed: false);

        // While room A holds the active lease, room B triggers expiry far past retention and even reports rooms closed.
        var leaseB = store.GetOrCreate(roomBKey, fingerprint, now.AddMinutes(30), _ => true);
        Assert.NotNull(leaseB.Operation);
        store.Release(leaseB.Operation!);

        Assert.True(leaseA.Operation!.IsActive);
        Assert.Equal(CombatStartOperationPhase.Continuing, leaseA.Operation.Phase);
        Assert.Same(committedState, leaseA.Operation.LastCommittedState);

        var concurrentSameKey = store.GetOrCreate(roomAKey, fingerprint, now.AddMinutes(31));
        Assert.Equal(CombatStartOperationStoreError.RequestInProgress, concurrentSameKey.Error);

        store.Release(leaseA.Operation);
        var afterRelease = store.GetOrCreate(roomAKey, fingerprint, now.AddMinutes(32), _ => false);
        Assert.Equal(CombatStartOperationStoreError.RequestRecoveryExpired, afterRelease.Error);
    }

    [Fact]
    public void StoreFailsClosedWhenFilledWithUncertainCommittedTombstones()
    {
        var store = new CombatStartOperationStore();
        var now = DateTimeOffset.UtcNow;
        for (var index = 0; index < CombatStartOperationStore.MaximumOperations; index++)
        {
            var key = Key(index);
            var lease = store.GetOrCreate(key, Fingerprint(), now);
            Assert.NotNull(lease.Operation);
            store.RecordCommittedState(
                lease.Operation!,
                new MultiplayerGameState(key.RoomId, 2, MultiplayerGameStatus.Active, now, []),
                publicationConfirmed: false);
            store.Release(lease.Operation!);
        }

        var overflow = store.GetOrCreate(
            Key(CombatStartOperationStore.MaximumOperations),
            Fingerprint(),
            now.AddMinutes(20),
            _ => false);

        Assert.Equal(CombatStartOperationStoreError.RequestStoreFull, overflow.Error);
        Assert.Null(overflow.Operation);

        var existingExpired = store.GetOrCreate(Key(0), Fingerprint(), now.AddMinutes(21), _ => false);
        Assert.Equal(CombatStartOperationStoreError.RequestRecoveryExpired, existingExpired.Error);
    }

    [Fact]
    public void NoCommitTerminalPreservesStaleRevisionReadbackWithinRetention()
    {
        var store = new CombatStartOperationStore();
        var now = DateTimeOffset.UtcNow;
        var key = Key(1);
        var fingerprint = Fingerprint();

        var first = store.GetOrCreate(key, fingerprint, now);
        Assert.NotNull(first.Operation);
        store.MarkNoCommit(first.Operation!, CombatStartError.StaleGameRevision, currentGameRevision: 7);
        store.Release(first.Operation!);

        var replay = store.GetOrCreate(key, fingerprint, now.AddMinutes(5));
        Assert.NotNull(replay.Operation);
        Assert.False(replay.Created);
        Assert.Equal(CombatStartOperationPhase.NoCommitTerminal, replay.Operation!.Phase);
        Assert.Equal(CombatStartError.StaleGameRevision, replay.Operation.TerminalError);
        Assert.Equal(7L, replay.Operation.TerminalCurrentGameRevision);
        store.Release(replay.Operation);
    }

    private static CombatStartOperationKey Key(int suffix) => new(
        Guid.Parse("10000000-0000-0000-0000-000000000001"),
        Guid.Parse("20000000-0000-0000-0000-000000000002"),
        Guid.Parse($"30000000-0000-0000-0000-{suffix:D12}"));

    private static CombatStartFingerprint Fingerprint() => new(
        1,
        "warehouse-ambush",
        [Guid.Parse("40000000-0000-0000-0000-000000000004")]);
}
