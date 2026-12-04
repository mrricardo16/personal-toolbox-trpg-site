using System.Text;
using Microsoft.Data.Sqlite;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Persistence;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Persistence;

public sealed class SqliteCampaignCheckpointRepositoryTests
{
    [Fact]
    public async Task CreateLoadUpdateReopen_RealSqliteFile_PersistsAcrossSeparateRepositoryInstances()
    {
        using var scope = new TempSqliteDatabaseScope();
        var repoA = scope.CreateRepository(maxRetainedRevisionsPerCampaign: 3);

        var init = await repoA.InitializeAsync();
        Assert.True(init.IsSuccess);
        Assert.True(File.Exists(scope.DatabasePath));

        var scenarioRef = new CheckpointScenarioRef(
            "warehouse-mystery",
            version: 1,
            PersistenceTestSamples.SampleScenarioSha256);
        var rev1 = PersistenceTestSamples.CreateValidEnvelope(
            checkpointRevision: 1,
            roomRevision: 2,
            gameRevision: 5,
            includeCharacterSheets: true,
            scenarioRef: scenarioRef);

        var create = await repoA.SaveAsync(rev1, expectedCheckpointRevision: 0);
        Assert.True(create.IsSuccess);
        Assert.Equal(1, create.Value!.CheckpointRevision);
        Assert.Equal(5, create.Value.GameRevision);
        Assert.Equal(2, create.Value.RoomRevision);

        // Narrative-only save advances checkpointRevision without changing gameRevision or roomRevision.
        var rev2 = PersistenceTestSamples.AdvanceRevision(
            rev1,
            nextCheckpointRevision: 2,
            appendedNarrative: "远处传来码头的汽笛声。");
        var update2 = await repoA.SaveAsync(rev2, expectedCheckpointRevision: 1);
        Assert.True(update2.IsSuccess);
        Assert.Equal(2, update2.Value!.CheckpointRevision);
        Assert.Equal(5, update2.Value.GameRevision);

        // Advance to revisions 3 and 4 (exceeding maxRetainedRevisionsPerCampaign = 3 -> prunes rev 1).
        var rev3 = PersistenceTestSamples.AdvanceRevision(
            rev2,
            nextCheckpointRevision: 3,
            nextGameRevision: 6,
            appendedNarrative: "货箱后的阴影微微移动。");
        Assert.True((await repoA.SaveAsync(rev3, expectedCheckpointRevision: 2)).IsSuccess);

        var newTransientRoomId = Guid.NewGuid();
        var rev4 = PersistenceTestSamples.AdvanceRevision(
            rev3,
            nextCheckpointRevision: 4,
            nextGameRevision: 6,
            nextRoomRevision: 1,
            nextRoomId: newTransientRoomId,
            appendedNarrative: "重连后团队重新整队。");
        Assert.True((await repoA.SaveAsync(rev4, expectedCheckpointRevision: 3)).IsSuccess);

        // Reopen with a completely separate repository instance (simulating process restart).
        var repoB = scope.CreateRepository(maxRetainedRevisionsPerCampaign: 3);
        var reinit = await repoB.InitializeAsync();
        Assert.True(reinit.IsSuccess);

        var loadedLatest = await repoB.LoadLatestAsync(rev1.CampaignId);
        Assert.True(loadedLatest.IsSuccess);
        var latest = loadedLatest.Value!.Envelope;
        Assert.Equal(rev1.CampaignId, latest.CampaignId);
        Assert.Equal(newTransientRoomId, latest.RoomId);
        Assert.Equal(4, latest.CheckpointRevision);
        Assert.Equal(6, latest.GameRevision);
        Assert.Equal(1, latest.RoomRevision);
        Assert.NotNull(latest.ScenarioRef);
        Assert.Equal("warehouse-mystery", latest.ScenarioRef!.ScenarioId);
        Assert.Equal(rev4.PublicNarration.Sequence, latest.PublicNarration.Sequence);
        Assert.Equal("重连后团队重新整队。", latest.PublicNarration.Entries[^1].Narrative);

        // Bounded history pruned rev 1 while keeping revs 2, 3, 4.
        var prunedRev1 = await repoB.LoadRevisionAsync(rev1.CampaignId, 1);
        Assert.False(prunedRev1.IsSuccess);
        Assert.Equal(CheckpointErrorCode.NotFound, prunedRev1.Error);

        var retainedRev2 = await repoB.LoadRevisionAsync(rev1.CampaignId, 2);
        Assert.True(retainedRev2.IsSuccess);
        Assert.Equal(2, retainedRev2.Value!.Envelope.CheckpointRevision);

        // Full canonical restore succeeds after reopen and preserves private clue ownership.
        var restored = CanonicalCheckpointAdapter.Restore(latest);
        Assert.True(restored.IsSuccess);
        var playerAId = latest.CanonicalGame.Characters[0].OwnerPlayerId;
        var playerBId = latest.CanonicalGame.Characters[1].OwnerPlayerId;
        var projA = GameProjection.Build(restored.Value!.GameState, playerAId, isHost: false);
        var projB = GameProjection.Build(restored.Value.GameState, playerBId, isHost: false);
        Assert.Single(projA.Investigation!.DiscoveredClues);
        Assert.Empty(projB.Investigation!.DiscoveredClues);
    }

    [Fact]
    public async Task DuplicateCreateAndStaleWrites_AreRejectedWithoutMutatingCommittedState()
    {
        using var scope = new TempSqliteDatabaseScope();
        var repo = scope.CreateRepository();
        Assert.True((await repo.InitializeAsync()).IsSuccess);

        var rev1 = PersistenceTestSamples.CreateValidEnvelope(checkpointRevision: 1);
        Assert.True((await repo.SaveAsync(rev1, expectedCheckpointRevision: 0)).IsSuccess);

        // Duplicate create (expected = 0) fails with AlreadyExists and reports current revision.
        var duplicateCreate = await repo.SaveAsync(rev1, expectedCheckpointRevision: 0);
        Assert.False(duplicateCreate.IsSuccess);
        Assert.Equal(CheckpointErrorCode.AlreadyExists, duplicateCreate.Error);
        Assert.Equal(1, duplicateCreate.CurrentCheckpointRevision);

        // Non-+1 jump rejected with InvalidRequest.
        var skippedRev3 = PersistenceTestSamples.AdvanceRevision(rev1, nextCheckpointRevision: 3);
        var jumpResult = await repo.SaveAsync(skippedRev3, expectedCheckpointRevision: 1);
        Assert.False(jumpResult.IsSuccess);
        Assert.Equal(CheckpointErrorCode.InvalidRequest, jumpResult.Error);

        // Advance to rev 2.
        var rev2 = PersistenceTestSamples.AdvanceRevision(rev1, nextCheckpointRevision: 2, appendedNarrative: "第二条叙事");
        Assert.True((await repo.SaveAsync(rev2, expectedCheckpointRevision: 1)).IsSuccess);

        // Stale write expecting rev 1 fails with StaleCheckpointRevision and reports current rev 2.
        var staleRev2 = PersistenceTestSamples.AdvanceRevision(rev1, nextCheckpointRevision: 2, appendedNarrative: "陈旧写入");
        var staleResult = await repo.SaveAsync(staleRev2, expectedCheckpointRevision: 1);
        Assert.False(staleResult.IsSuccess);
        Assert.Equal(CheckpointErrorCode.StaleCheckpointRevision, staleResult.Error);
        Assert.Equal(2, staleResult.CurrentCheckpointRevision);

        // Committed rev 2 remains untouched.
        var loaded = await repo.LoadLatestAsync(rev1.CampaignId);
        Assert.True(loaded.IsSuccess);
        Assert.Equal(2, loaded.Value!.Envelope.CheckpointRevision);
        Assert.Equal("第二条叙事", loaded.Value.Envelope.PublicNarration.Entries[^1].Narrative);

        // Updating nonexistent campaign returns NotFound.
        var missingCampaign = PersistenceTestSamples.CreateValidEnvelope(checkpointRevision: 2);
        var missingUpdate = await repo.SaveAsync(missingCampaign, expectedCheckpointRevision: 1);
        Assert.False(missingUpdate.IsSuccess);
        Assert.Equal(CheckpointErrorCode.NotFound, missingUpdate.Error);
    }

    [Fact]
    public async Task ConcurrentWriters_ExactOneWinnerOnCreateAndExactOneWinnerOnUpdate()
    {
        using var scope = new TempSqliteDatabaseScope();
        var initializer = scope.CreateRepository();
        Assert.True((await initializer.InitializeAsync()).IsSuccess);

        var campaignId = Guid.NewGuid();
        var baseRev1 = PersistenceTestSamples.CreateValidEnvelope(campaignId: campaignId, checkpointRevision: 1);

        // 8 concurrent create writers using independent repository instances against the same SQLite file.
        var createTasks = Enumerable.Range(0, 8)
            .Select(index => Task.Run(async () =>
            {
                var writerRepo = scope.CreateRepository();
                var candidate = PersistenceTestSamples.AdvanceRevision(
                    baseRev1,
                    nextCheckpointRevision: 1,
                    appendedNarrative: $"并发创建-{index}");
                return await writerRepo.SaveAsync(candidate, expectedCheckpointRevision: 0);
            }))
            .ToArray();

        var createResults = await Task.WhenAll(createTasks);
        Assert.Equal(1, createResults.Count(r => r.IsSuccess));
        Assert.Equal(7, createResults.Count(r => !r.IsSuccess && r.Error == CheckpointErrorCode.AlreadyExists));

        var afterCreate = await initializer.LoadLatestAsync(campaignId);
        Assert.True(afterCreate.IsSuccess);
        Assert.Equal(1, afterCreate.Value!.Envelope.CheckpointRevision);

        // 8 concurrent CAS updates from rev 1 -> rev 2 across separate repository instances.
        var updateTasks = Enumerable.Range(0, 8)
            .Select(index => Task.Run(async () =>
            {
                var writerRepo = scope.CreateRepository();
                var candidate = PersistenceTestSamples.AdvanceRevision(
                    afterCreate.Value.Envelope,
                    nextCheckpointRevision: 2,
                    appendedNarrative: $"并发更新-{index}");
                return await writerRepo.SaveAsync(candidate, expectedCheckpointRevision: 1);
            }))
            .ToArray();

        var updateResults = await Task.WhenAll(updateTasks);
        Assert.Equal(1, updateResults.Count(r => r.IsSuccess));
        Assert.Equal(7, updateResults.Count(r => !r.IsSuccess && r.Error == CheckpointErrorCode.StaleCheckpointRevision));
        foreach (var stale in updateResults.Where(r => !r.IsSuccess))
        {
            Assert.Equal(2, stale.CurrentCheckpointRevision);
        }

        var afterUpdate = await initializer.LoadLatestAsync(campaignId);
        Assert.True(afterUpdate.IsSuccess);
        Assert.Equal(2, afterUpdate.Value!.Envelope.CheckpointRevision);
    }

    [Fact]
    public async Task IndependentCampaigns_AreIsolatedAndListedWithBoundedMetadata()
    {
        using var scope = new TempSqliteDatabaseScope();
        var repo = scope.CreateRepository();
        Assert.True((await repo.InitializeAsync()).IsSuccess);

        var campaignA = PersistenceTestSamples.CreateValidEnvelope(checkpointRevision: 1, gameRevision: 6);
        var campaignB = PersistenceTestSamples.CreateValidEnvelope(checkpointRevision: 1, gameRevision: 9);

        Assert.True((await repo.SaveAsync(campaignA, 0)).IsSuccess);
        Assert.True((await repo.SaveAsync(campaignB, 0)).IsSuccess);

        var campaignBRev2 = PersistenceTestSamples.AdvanceRevision(campaignB, 2, nextGameRevision: 10);
        Assert.True((await repo.SaveAsync(campaignBRev2, 1)).IsSuccess);

        var loadedA = await repo.LoadLatestAsync(campaignA.CampaignId);
        var loadedB = await repo.LoadLatestAsync(campaignB.CampaignId);
        Assert.True(loadedA.IsSuccess);
        Assert.True(loadedB.IsSuccess);
        Assert.Equal(1, loadedA.Value!.Envelope.CheckpointRevision);
        Assert.Equal(6, loadedA.Value.Envelope.GameRevision);
        Assert.Equal(2, loadedB.Value!.Envelope.CheckpointRevision);
        Assert.Equal(10, loadedB.Value.Envelope.GameRevision);

        var listed = await repo.ListCampaignsAsync(maxCount: 10);
        Assert.True(listed.IsSuccess);
        Assert.Equal(2, listed.Value!.Count);
        Assert.Equal(campaignB.CampaignId, listed.Value[0].CampaignId);
        Assert.Equal(campaignA.CampaignId, listed.Value[1].CampaignId);

        var boundedList = await repo.ListCampaignsAsync(maxCount: 1);
        Assert.True(boundedList.IsSuccess);
        Assert.Single(boundedList.Value!);

        var invalidList = await repo.ListCampaignsAsync(maxCount: 0);
        Assert.False(invalidList.IsSuccess);
        Assert.Equal(CheckpointErrorCode.InvalidRequest, invalidList.Error);
    }

    [Fact]
    public async Task TransactionalRollback_OnPreCommitError_LeavesCreateAndUpdateAtomicallyUnchanged()
    {
        using var scope = new TempSqliteDatabaseScope();
        var repo = scope.CreateRepository();
        Assert.True((await repo.InitializeAsync()).IsSuccess);

        var rev1 = PersistenceTestSamples.CreateValidEnvelope(checkpointRevision: 1);

        // 1. Pre-commit fault during create rolls back both latest and revisions tables.
        repo.BeforeCommitHook = _ => throw new InvalidOperationException("Simulated pre-commit disk fault");
        var failedCreate = await repo.SaveAsync(rev1, expectedCheckpointRevision: 0);
        Assert.False(failedCreate.IsSuccess);
        Assert.Equal(CheckpointErrorCode.StorageUnavailable, failedCreate.Error);
        Assert.Equal(CheckpointErrorCodes.StorageUnavailable, failedCreate.ErrorCode);

        repo.BeforeCommitHook = null;
        var afterFailedCreate = await repo.LoadLatestAsync(rev1.CampaignId);
        Assert.False(afterFailedCreate.IsSuccess);
        Assert.Equal(CheckpointErrorCode.NotFound, afterFailedCreate.Error);

        // Commit rev 1 cleanly.
        Assert.True((await repo.SaveAsync(rev1, expectedCheckpointRevision: 0)).IsSuccess);

        // 2. Pre-commit fault during rev 1 -> rev 2 rolls back both tables, preserving rev 1.
        var rev2 = PersistenceTestSamples.AdvanceRevision(rev1, nextCheckpointRevision: 2, appendedNarrative: "应回滚的叙事");
        repo.BeforeCommitHook = _ => throw new InvalidOperationException("Simulated commit failure");
        var failedUpdate = await repo.SaveAsync(rev2, expectedCheckpointRevision: 1);
        Assert.False(failedUpdate.IsSuccess);
        Assert.Equal(CheckpointErrorCode.StorageUnavailable, failedUpdate.Error);

        repo.BeforeCommitHook = null;
        var latestAfterRollback = await repo.LoadLatestAsync(rev1.CampaignId);
        Assert.True(latestAfterRollback.IsSuccess);
        Assert.Equal(1, latestAfterRollback.Value!.Envelope.CheckpointRevision);
        Assert.Equal(CheckpointErrorCode.NotFound, (await repo.LoadRevisionAsync(rev1.CampaignId, 2)).Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HistoryInsertConstraint_RollsBackAndReturnsStorageUnavailable(bool isUpdate)
    {
        using var scope = new TempSqliteDatabaseScope();
        var repository = scope.CreateRepository();
        Assert.True((await repository.InitializeAsync()).IsSuccess);

        var initial = PersistenceTestSamples.CreateValidEnvelope(checkpointRevision: 1);
        if (isUpdate)
        {
            Assert.True((await repository.SaveAsync(initial, expectedCheckpointRevision: 0)).IsSuccess);
        }

        var candidate = isUpdate ? PersistenceTestSamples.AdvanceRevision(initial, nextCheckpointRevision: 2) : initial;
        var expectedRevision = isUpdate ? 1 : 0;
        await ExecuteRawSqlAsync(scope.DatabasePath, """
            CREATE TRIGGER reject_revision_history BEFORE INSERT ON campaign_checkpoint_revisions
            BEGIN SELECT RAISE(ABORT, 'Test-only history write error'); END;
            """);

        var failed = await repository.SaveAsync(candidate, expectedRevision);
        Assert.Equal(CheckpointErrorCode.StorageUnavailable, failed.Error);
        Assert.Null(failed.CurrentCheckpointRevision);
        Assert.Equal(CheckpointErrorCode.NotFound,
            (await repository.LoadRevisionAsync(initial.CampaignId, candidate.CheckpointRevision)).Error);

        var latest = await repository.LoadLatestAsync(initial.CampaignId);
        if (isUpdate)
        {
            Assert.True(latest.IsSuccess);
            Assert.Equal(1, latest.Value!.Envelope.CheckpointRevision);
        }
        else
        {
            Assert.Equal(CheckpointErrorCode.NotFound, latest.Error);
        }

        await ExecuteRawSqlAsync(scope.DatabasePath, "DROP TRIGGER reject_revision_history;");
        Assert.True((await repository.SaveAsync(candidate, expectedRevision)).IsSuccess);
    }

    [Fact]
    public async Task CorruptionDetection_TamperedPayloadHashMetadataOrHeader_FailsClosedWithoutFallback()
    {
        using var scope = new TempSqliteDatabaseScope();
        var logger = new CapturingLogger<SqliteCampaignCheckpointRepository>();
        var repo = scope.CreateRepository(logger: logger);
        Assert.True((await repo.InitializeAsync()).IsSuccess);

        var rev1 = PersistenceTestSamples.CreateValidEnvelope(checkpointRevision: 1);
        Assert.True((await repo.SaveAsync(rev1, expectedCheckpointRevision: 0)).IsSuccess);
        var campaignIdKey = rev1.CampaignId.ToString("D");

        // 1. Tamper 1 byte in stored payload_utf8 -> SHA-256 mismatch -> DataCorrupted (and update refused!).
        await ExecuteRawSqlAsync(
            scope.DatabasePath,
            "UPDATE campaign_checkpoints SET payload_utf8 = CAST(REPLACE(CAST(payload_utf8 AS TEXT), '\"tension\":2', '\"tension\":3') AS BLOB) WHERE campaign_id = $id;",
            ("$id", campaignIdKey));

        var tamperedPayloadLoad = await repo.LoadLatestAsync(rev1.CampaignId);
        Assert.False(tamperedPayloadLoad.IsSuccess);
        Assert.Equal(CheckpointErrorCode.DataCorrupted, tamperedPayloadLoad.Error);

        var rev2 = PersistenceTestSamples.AdvanceRevision(rev1, nextCheckpointRevision: 2);
        var updateOnCorrupted = await repo.SaveAsync(rev2, expectedCheckpointRevision: 1);
        Assert.False(updateOnCorrupted.IsSuccess);
        Assert.Equal(CheckpointErrorCode.DataCorrupted, updateOnCorrupted.Error);

        // 2. Restore original payload bytes from revision 1, then tamper stored payload_sha256 -> DataCorrupted.
        await ExecuteRawSqlAsync(
            scope.DatabasePath,
            """
            UPDATE campaign_checkpoints
            SET payload_utf8 = (SELECT payload_utf8 FROM campaign_checkpoint_revisions WHERE campaign_id = $id AND checkpoint_revision = 1),
                payload_sha256 = 'ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff'
            WHERE campaign_id = $id;
            """,
            ("$id", campaignIdKey));

        var tamperedHashLoad = await repo.LoadLatestAsync(rev1.CampaignId);
        Assert.False(tamperedHashLoad.IsSuccess);
        Assert.Equal(CheckpointErrorCode.DataCorrupted, tamperedHashLoad.Error);

        // 3. Restore original payload_sha256 from revision 1, then tamper metadata column game_revision -> DataCorrupted.
        await ExecuteRawSqlAsync(
            scope.DatabasePath,
            """
            UPDATE campaign_checkpoints
            SET payload_sha256 = (SELECT payload_sha256 FROM campaign_checkpoint_revisions WHERE campaign_id = $id AND checkpoint_revision = 1),
                game_revision = 999
            WHERE campaign_id = $id;
            """,
            ("$id", campaignIdKey));

        var tamperedColumnLoad = await repo.LoadLatestAsync(rev1.CampaignId);
        Assert.False(tamperedColumnLoad.IsSuccess);
        Assert.Equal(CheckpointErrorCode.DataCorrupted, tamperedColumnLoad.Error);

        // 4. Corrupted SQLite file header fails closed on InitializeAsync and LoadLatestAsync without recreating file.
        using var corruptScope = new TempSqliteDatabaseScope("trpg-corrupt");
        var garbage = Encoding.UTF8.GetBytes("THIS_IS_NOT_A_VALID_SQLITE_DATABASE_FILE_CONTENT");
        await File.WriteAllBytesAsync(corruptScope.DatabasePath, garbage);
        var corruptRepo = corruptScope.CreateRepository();

        var corruptInit = await corruptRepo.InitializeAsync();
        Assert.False(corruptInit.IsSuccess);
        Assert.Equal(CheckpointErrorCode.DataCorrupted, corruptInit.Error);

        var corruptLoad = await corruptRepo.LoadLatestAsync(Guid.NewGuid());
        Assert.False(corruptLoad.IsSuccess);
        Assert.Equal(CheckpointErrorCode.DataCorrupted, corruptLoad.Error);

        // Verify the corrupted file was NOT destructively overwritten or reset.
        var preservedBytes = await File.ReadAllBytesAsync(corruptScope.DatabasePath);
        Assert.True(garbage.AsSpan().SequenceEqual(preservedBytes));

        // Verify logs contain only safe error codes and no raw payload/clue/narrative/path details.
        Assert.NotEmpty(logger.Messages);
        foreach (var logMessage in logger.Messages)
        {
            Assert.DoesNotContain(scope.DatabasePath, logMessage, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("运输单据", logMessage, StringComparison.Ordinal);
            Assert.DoesNotContain("装卸区", logMessage, StringComparison.Ordinal);
            Assert.DoesNotContain("deepseek", logMessage, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task UnknownStorageSchemaVersionAndMissingTables_FailClosedWithoutDestructiveMigration()
    {
        using var scope = new TempSqliteDatabaseScope();
        var repo = scope.CreateRepository();
        Assert.True((await repo.InitializeAsync()).IsSuccess);

        var rev1 = PersistenceTestSamples.CreateValidEnvelope(checkpointRevision: 1);
        Assert.True((await repo.SaveAsync(rev1, expectedCheckpointRevision: 0)).IsSuccess);

        // Bump storage schema_version to future unsupported version 99.
        await ExecuteRawSqlAsync(
            scope.DatabasePath,
            "UPDATE persistence_schema_metadata SET schema_version = 99 WHERE id = 1;");

        var newRepo = scope.CreateRepository();
        var reinit = await newRepo.InitializeAsync();
        Assert.False(reinit.IsSuccess);
        Assert.Equal(CheckpointErrorCode.StorageSchemaIncompatible, reinit.Error);

        var load = await newRepo.LoadLatestAsync(rev1.CampaignId);
        Assert.False(load.IsSuccess);
        Assert.Equal(CheckpointErrorCode.StorageSchemaIncompatible, load.Error);

        var rev2 = PersistenceTestSamples.AdvanceRevision(rev1, nextCheckpointRevision: 2);
        var save = await newRepo.SaveAsync(rev2, expectedCheckpointRevision: 1);
        Assert.False(save.IsSuccess);
        Assert.Equal(CheckpointErrorCode.StorageSchemaIncompatible, save.Error);

        // Verify existing data row was NOT dropped or altered.
        await ExecuteRawSqlAsync(
            scope.DatabasePath,
            "UPDATE persistence_schema_metadata SET schema_version = 1 WHERE id = 1;");
        var recoveredAfterVersionRestored = await newRepo.LoadLatestAsync(rev1.CampaignId);
        Assert.True(recoveredAfterVersionRestored.IsSuccess);
        Assert.Equal(1, recoveredAfterVersionRestored.Value!.Envelope.CheckpointRevision);

        // Unrelated foreign SQLite DB missing required tables fails closed.
        using var foreignScope = new TempSqliteDatabaseScope("trpg-foreign");
        await ExecuteRawSqlAsync(
            foreignScope.DatabasePath,
            "CREATE TABLE unrelated_app_data (id INTEGER PRIMARY KEY, note TEXT);");
        var foreignRepo = foreignScope.CreateRepository();
        var foreignInit = await foreignRepo.InitializeAsync();
        Assert.False(foreignInit.IsSuccess);
        Assert.Equal(CheckpointErrorCode.StorageSchemaIncompatible, foreignInit.Error);
    }

    [Fact]
    public async Task AsynchronousCancellation_ReturnsSafeOperationCancelledWithoutThrowing()
    {
        using var scope = new TempSqliteDatabaseScope();
        var repo = scope.CreateRepository();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var init = await repo.InitializeAsync(cts.Token);
        Assert.False(init.IsSuccess);
        Assert.Equal(CheckpointErrorCode.OperationCancelled, init.Error);

        var envelope = PersistenceTestSamples.CreateValidEnvelope();
        var save = await repo.SaveAsync(envelope, 0, cts.Token);
        Assert.False(save.IsSuccess);
        Assert.Equal(CheckpointErrorCode.OperationCancelled, save.Error);

        var load = await repo.LoadLatestAsync(envelope.CampaignId, cts.Token);
        Assert.False(load.IsSuccess);
        Assert.Equal(CheckpointErrorCode.OperationCancelled, load.Error);

        var loadRev = await repo.LoadRevisionAsync(envelope.CampaignId, 1, cts.Token);
        Assert.False(loadRev.IsSuccess);
        Assert.Equal(CheckpointErrorCode.OperationCancelled, loadRev.Error);

        var list = await repo.ListCampaignsAsync(10, cts.Token);
        Assert.False(list.IsSuccess);
        Assert.Equal(CheckpointErrorCode.OperationCancelled, list.Error);
    }

    [Fact]
    public void OptionsValidation_RejectsMemoryRelativeOrConnectionStringInjectedPaths()
    {
        Assert.Throws<ArgumentException>(() => new CampaignPersistenceOptions(":memory:"));
        Assert.Throws<ArgumentException>(() => new CampaignPersistenceOptions("relative/path.sqlite"));
        Assert.Throws<ArgumentException>(() => new CampaignPersistenceOptions(@"C:\temp\a.sqlite;Mode=Memory"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CampaignPersistenceOptions(
            Path.Combine(Path.GetTempPath(), "valid.sqlite"),
            maxRetainedRevisionsPerCampaign: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CampaignPersistenceOptions(
            Path.Combine(Path.GetTempPath(), "valid.sqlite"),
            busyTimeoutMilliseconds: 10));
    }

    private static async Task ExecuteRawSqlAsync(
        string databasePath,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        var connString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        await using var connection = new SqliteConnection(connString);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }

        await cmd.ExecuteNonQueryAsync();
    }
}
