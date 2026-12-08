using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Persistence;
using Trpg.Multiplayer.Api.Scenario;
using Trpg.Multiplayer.Api.Tests.Characters;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Persistence;

internal static class PostgresTestEnvironment
{
    public const string ConnectionStringEnvVar = "TRPG_TEST_POSTGRES_CONNECTION_STRING";

    public static string? GetConnectionString()
    {
        var value = Environment.GetEnvironmentVariable(ConnectionStringEnvVar);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
internal sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (PostgresTestEnvironment.GetConnectionString() is null)
        {
            Skip = $"Real PostgreSQL test skipped: set {PostgresTestEnvironment.ConnectionStringEnvVar} to a dedicated disposable test database.";
        }
    }
}

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
internal sealed class PostgresTheoryAttribute : TheoryAttribute
{
    public PostgresTheoryAttribute()
    {
        if (PostgresTestEnvironment.GetConnectionString() is null)
        {
            Skip = $"Real PostgreSQL test skipped: set {PostgresTestEnvironment.ConnectionStringEnvVar} to a dedicated disposable test database.";
        }
    }
}

/// <summary>
/// Isolates each real PostgreSQL test inside a dedicated unique schema owned by that test
/// and drops it cleanly on disposal without touching public or any preexisting schema.
/// </summary>
internal sealed class PostgresTestDatabaseScope : IAsyncDisposable
{
    private readonly string _adminConnectionString;
    private readonly string _baseConnectionString;

    private PostgresTestDatabaseScope(
        string adminConnectionString,
        string baseConnectionString,
        string schema)
    {
        _adminConnectionString = adminConnectionString;
        _baseConnectionString = baseConnectionString;
        Schema = schema;
    }

    public string Schema { get; }

    public string BaseConnectionString => _baseConnectionString;

    public static async Task<PostgresTestDatabaseScope> CreateAsync(string prefix = "trpg_p6a")
    {
        var raw = PostgresTestEnvironment.GetConnectionString()
            ?? throw new InvalidOperationException(
                $"{PostgresTestEnvironment.ConnectionStringEnvVar} must be configured to create a PostgreSQL test scope.");

        var schema = $"{prefix}_{Guid.NewGuid():N}";
        if (!PostgresCampaignPersistenceOptions.IsValidTargetSchema(schema))
        {
            throw new InvalidOperationException("Generated PostgreSQL test schema name is invalid.");
        }

        var adminBuilder = new NpgsqlConnectionStringBuilder(raw)
        {
            Pooling = false,
            SearchPath = null
        };
        var baseBuilder = new NpgsqlConnectionStringBuilder(raw)
        {
            Pooling = false,
            SearchPath = null
        };

        await using var conn = new NpgsqlConnection(adminBuilder.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"CREATE SCHEMA \"{schema}\";";
        await cmd.ExecuteNonQueryAsync();

        return new PostgresTestDatabaseScope(
            adminBuilder.ConnectionString,
            baseBuilder.ConnectionString,
            schema);
    }

    public PostgresCampaignPersistenceOptions CreateOptions(
        int maxRetainedRevisionsPerCampaign = CheckpointProtocol.DefaultRetainedRevisionsPerCampaign,
        int commandTimeoutSeconds = PostgresCampaignPersistenceOptions.DefaultCommandTimeoutSeconds,
        string? overrideSchema = null) =>
        new(_baseConnectionString, overrideSchema ?? Schema, maxRetainedRevisionsPerCampaign, commandTimeoutSeconds);

    public PostgresCampaignCheckpointRepository CreateRepository(
        int maxRetainedRevisionsPerCampaign = CheckpointProtocol.DefaultRetainedRevisionsPerCampaign,
        ILogger<PostgresCampaignCheckpointRepository>? logger = null,
        string? overrideSchema = null) =>
        new(CreateOptions(maxRetainedRevisionsPerCampaign, overrideSchema: overrideSchema), logger);

    public async Task ExecuteRawSqlAsync(
        string sql,
        params (string Name, object Value)[] parameters)
    {
        var builder = new NpgsqlConnectionStringBuilder(_baseConnectionString)
        {
            SearchPath = Schema
        };
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }

        await cmd.ExecuteNonQueryAsync();
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await using var conn = new NpgsqlConnection(_adminConnectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"DROP SCHEMA IF EXISTS \"{Schema}\" CASCADE;";
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception)
        {
            // Best-effort cleanup of test-owned schema.
        }
    }
}

public sealed class PostgresCampaignCheckpointRepositoryTests
{
    [PostgresFact]
    public async Task EmptyInit_CreateLoadUpdateReopenPruneAndLoadRevision_ParityWithSqlite()
    {
        await using var scope = await PostgresTestDatabaseScope.CreateAsync();
        var repoA = scope.CreateRepository(maxRetainedRevisionsPerCampaign: 3);

        // Before InitializeAsync on an empty schema, operations must fail closed without creating tables.
        var sampleBeforeInit = PersistenceTestSamples.CreateValidEnvelope(checkpointRevision: 1);
        Assert.Equal(CheckpointErrorCode.StorageSchemaIncompatible, (await repoA.SaveAsync(sampleBeforeInit, 0)).Error);
        Assert.Equal(CheckpointErrorCode.StorageSchemaIncompatible, (await repoA.LoadLatestAsync(sampleBeforeInit.CampaignId)).Error);
        Assert.Equal(CheckpointErrorCode.StorageSchemaIncompatible, (await repoA.LoadRevisionAsync(sampleBeforeInit.CampaignId, 1)).Error);
        Assert.Equal(CheckpointErrorCode.StorageSchemaIncompatible, (await repoA.ListCampaignsAsync(10)).Error);

        // Concurrent empty-schema initialization succeeds cleanly.
        var initResults = await Task.WhenAll(
            scope.CreateRepository().InitializeAsync(),
            scope.CreateRepository().InitializeAsync(),
            repoA.InitializeAsync());
        Assert.All(initResults, r => Assert.True(r.IsSuccess, r.ErrorCode));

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
        Assert.True(create.IsSuccess, create.ErrorCode);
        Assert.Equal(1, create.Value!.CheckpointRevision);
        Assert.Equal(5, create.Value.GameRevision);
        Assert.Equal(2, create.Value.RoomRevision);

        var rev2 = PersistenceTestSamples.AdvanceRevision(
            rev1,
            nextCheckpointRevision: 2,
            appendedNarrative: "远处传来码头的汽笛声。");
        var update2 = await repoA.SaveAsync(rev2, expectedCheckpointRevision: 1);
        Assert.True(update2.IsSuccess, update2.ErrorCode);
        Assert.Equal(2, update2.Value!.CheckpointRevision);
        Assert.Equal(5, update2.Value.GameRevision);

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
        Assert.True(reinit.IsSuccess, reinit.ErrorCode);

        var loadedLatest = await repoB.LoadLatestAsync(rev1.CampaignId);
        Assert.True(loadedLatest.IsSuccess, loadedLatest.ErrorCode);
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
        Assert.True(retainedRev2.IsSuccess, retainedRev2.ErrorCode);
        Assert.Equal(2, retainedRev2.Value!.Envelope.CheckpointRevision);

        var restored = CanonicalCheckpointAdapter.Restore(latest);
        Assert.True(restored.IsSuccess, restored.ErrorCode);
        var playerAId = latest.CanonicalGame.Characters[0].OwnerPlayerId;
        var playerBId = latest.CanonicalGame.Characters[1].OwnerPlayerId;
        var projA = GameProjection.Build(restored.Value!.GameState, playerAId, isHost: false);
        var projB = GameProjection.Build(restored.Value.GameState, playerBId, isHost: false);
        Assert.Single(projA.Investigation!.DiscoveredClues);
        Assert.Empty(projB.Investigation!.DiscoveredClues);
    }

    [PostgresFact]
    public async Task DuplicateCreateAndStaleWrites_AreRejectedWithoutMutatingCommittedState()
    {
        await using var scope = await PostgresTestDatabaseScope.CreateAsync();
        var repo = scope.CreateRepository();
        Assert.True((await repo.InitializeAsync()).IsSuccess);

        var rev1 = PersistenceTestSamples.CreateValidEnvelope(checkpointRevision: 1);
        Assert.True((await repo.SaveAsync(rev1, expectedCheckpointRevision: 0)).IsSuccess);

        var duplicateCreate = await repo.SaveAsync(rev1, expectedCheckpointRevision: 0);
        Assert.False(duplicateCreate.IsSuccess);
        Assert.Equal(CheckpointErrorCode.AlreadyExists, duplicateCreate.Error);
        Assert.Equal(1, duplicateCreate.CurrentCheckpointRevision);

        var skippedRev3 = PersistenceTestSamples.AdvanceRevision(rev1, nextCheckpointRevision: 3);
        var jumpResult = await repo.SaveAsync(skippedRev3, expectedCheckpointRevision: 1);
        Assert.False(jumpResult.IsSuccess);
        Assert.Equal(CheckpointErrorCode.InvalidRequest, jumpResult.Error);

        var rev2 = PersistenceTestSamples.AdvanceRevision(rev1, nextCheckpointRevision: 2, appendedNarrative: "第二条叙事");
        Assert.True((await repo.SaveAsync(rev2, expectedCheckpointRevision: 1)).IsSuccess);

        var staleRev2 = PersistenceTestSamples.AdvanceRevision(rev1, nextCheckpointRevision: 2, appendedNarrative: "陈旧写入");
        var staleResult = await repo.SaveAsync(staleRev2, expectedCheckpointRevision: 1);
        Assert.False(staleResult.IsSuccess);
        Assert.Equal(CheckpointErrorCode.StaleCheckpointRevision, staleResult.Error);
        Assert.Equal(2, staleResult.CurrentCheckpointRevision);

        var loaded = await repo.LoadLatestAsync(rev1.CampaignId);
        Assert.True(loaded.IsSuccess);
        Assert.Equal(2, loaded.Value!.Envelope.CheckpointRevision);
        Assert.Equal("第二条叙事", loaded.Value.Envelope.PublicNarration.Entries[^1].Narrative);

        var missingCampaign = PersistenceTestSamples.CreateValidEnvelope(checkpointRevision: 2);
        var missingUpdate = await repo.SaveAsync(missingCampaign, expectedCheckpointRevision: 1);
        Assert.False(missingUpdate.IsSuccess);
        Assert.Equal(CheckpointErrorCode.NotFound, missingUpdate.Error);
    }

    [PostgresFact]
    public async Task ConcurrentWriters_ExactOneWinnerOnCreateAndExactOneWinnerOnUpdate()
    {
        await using var scope = await PostgresTestDatabaseScope.CreateAsync();
        var initializer = scope.CreateRepository();
        Assert.True((await initializer.InitializeAsync()).IsSuccess);

        var campaignId = Guid.NewGuid();
        var baseRev1 = PersistenceTestSamples.CreateValidEnvelope(campaignId: campaignId, checkpointRevision: 1);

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
        foreach (var duplicate in createResults.Where(r => !r.IsSuccess))
        {
            Assert.Equal(1, duplicate.CurrentCheckpointRevision);
        }

        var afterCreate = await initializer.LoadLatestAsync(campaignId);
        Assert.True(afterCreate.IsSuccess);
        Assert.Equal(1, afterCreate.Value!.Envelope.CheckpointRevision);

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

    [PostgresFact]
    public async Task IndependentCampaigns_AreIsolatedAndListedWithBoundedMetadata()
    {
        await using var scope = await PostgresTestDatabaseScope.CreateAsync();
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

    [PostgresFact]
    public async Task TransactionalRollback_OnPreCommitError_LeavesCreateAndUpdateAtomicallyUnchanged()
    {
        await using var scope = await PostgresTestDatabaseScope.CreateAsync();
        var repo = scope.CreateRepository();
        Assert.True((await repo.InitializeAsync()).IsSuccess);

        var rev1 = PersistenceTestSamples.CreateValidEnvelope(checkpointRevision: 1);

        repo.BeforeCommitHook = _ => throw new InvalidOperationException("Simulated pre-commit storage fault");
        var failedCreate = await repo.SaveAsync(rev1, expectedCheckpointRevision: 0);
        Assert.False(failedCreate.IsSuccess);
        Assert.Equal(CheckpointErrorCode.StorageUnavailable, failedCreate.Error);
        Assert.Equal(CheckpointErrorCodes.StorageUnavailable, failedCreate.ErrorCode);

        repo.BeforeCommitHook = null;
        var afterFailedCreate = await repo.LoadLatestAsync(rev1.CampaignId);
        Assert.False(afterFailedCreate.IsSuccess);
        Assert.Equal(CheckpointErrorCode.NotFound, afterFailedCreate.Error);

        Assert.True((await repo.SaveAsync(rev1, expectedCheckpointRevision: 0)).IsSuccess);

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

    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HistoryInsertConstraint_RollsBackAndReturnsStorageUnavailable(bool isUpdate)
    {
        await using var scope = await PostgresTestDatabaseScope.CreateAsync();
        var repository = scope.CreateRepository();
        Assert.True((await repository.InitializeAsync()).IsSuccess);

        var initial = PersistenceTestSamples.CreateValidEnvelope(checkpointRevision: 1);
        if (isUpdate)
        {
            Assert.True((await repository.SaveAsync(initial, expectedCheckpointRevision: 0)).IsSuccess);
        }

        var candidate = isUpdate ? PersistenceTestSamples.AdvanceRevision(initial, nextCheckpointRevision: 2) : initial;
        var expectedRevision = isUpdate ? 1 : 0;
        await scope.ExecuteRawSqlAsync("""
            CREATE OR REPLACE FUNCTION reject_revision_history_fn()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                RAISE EXCEPTION 'Test-only history write error';
            END;
            $$;

            CREATE TRIGGER reject_revision_history
            BEFORE INSERT ON campaign_checkpoint_revisions
            FOR EACH ROW
            EXECUTE FUNCTION reject_revision_history_fn();
            """);

        var failed = await repository.SaveAsync(candidate, expectedRevision);
        Assert.Equal(CheckpointErrorCode.StorageUnavailable, failed.Error);
        Assert.Null(failed.CurrentCheckpointRevision);
        Assert.Equal(
            CheckpointErrorCode.NotFound,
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

        await scope.ExecuteRawSqlAsync("""
            DROP TRIGGER reject_revision_history ON campaign_checkpoint_revisions;
            DROP FUNCTION reject_revision_history_fn();
            """);
        Assert.True((await repository.SaveAsync(candidate, expectedRevision)).IsSuccess);
    }

    [PostgresFact]
    public async Task CorruptionDetection_TamperedPayloadHashOrMetadata_FailsClosedAndLogsNoSecrets()
    {
        await using var scope = await PostgresTestDatabaseScope.CreateAsync();
        var logger = new CapturingLogger<PostgresCampaignCheckpointRepository>();
        var repo = scope.CreateRepository(logger: logger);
        Assert.True((await repo.InitializeAsync()).IsSuccess);

        var rev1 = PersistenceTestSamples.CreateValidEnvelope(checkpointRevision: 1);
        Assert.True((await repo.SaveAsync(rev1, expectedCheckpointRevision: 0)).IsSuccess);
        var campaignIdKey = rev1.CampaignId.ToString("D");

        // 1. Tamper stored payload_utf8 -> SHA-256 mismatch -> DataCorrupted (and update refused).
        await scope.ExecuteRawSqlAsync(
            """
            UPDATE campaign_checkpoints
            SET payload_utf8 = convert_to(replace(convert_from(payload_utf8, 'UTF8'), '"tension":2', '"tension":3'), 'UTF8')
            WHERE campaign_id = @id;
            """,
            ("id", campaignIdKey));

        var tamperedPayloadLoad = await repo.LoadLatestAsync(rev1.CampaignId);
        Assert.False(tamperedPayloadLoad.IsSuccess);
        Assert.Equal(CheckpointErrorCode.DataCorrupted, tamperedPayloadLoad.Error);

        var rev2 = PersistenceTestSamples.AdvanceRevision(rev1, nextCheckpointRevision: 2);
        var updateOnCorrupted = await repo.SaveAsync(rev2, expectedCheckpointRevision: 1);
        Assert.False(updateOnCorrupted.IsSuccess);
        Assert.Equal(CheckpointErrorCode.DataCorrupted, updateOnCorrupted.Error);

        // 2. Restore original payload bytes from revision 1, then tamper payload_sha256 -> DataCorrupted.
        await scope.ExecuteRawSqlAsync(
            """
            UPDATE campaign_checkpoints
            SET payload_utf8 = (SELECT payload_utf8 FROM campaign_checkpoint_revisions WHERE campaign_id = @id AND checkpoint_revision = 1),
                payload_sha256 = 'ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff'
            WHERE campaign_id = @id;
            """,
            ("id", campaignIdKey));

        var tamperedHashLoad = await repo.LoadLatestAsync(rev1.CampaignId);
        Assert.False(tamperedHashLoad.IsSuccess);
        Assert.Equal(CheckpointErrorCode.DataCorrupted, tamperedHashLoad.Error);

        // 3. Restore original payload_sha256, then tamper metadata column game_revision -> DataCorrupted.
        await scope.ExecuteRawSqlAsync(
            """
            UPDATE campaign_checkpoints
            SET payload_sha256 = (SELECT payload_sha256 FROM campaign_checkpoint_revisions WHERE campaign_id = @id AND checkpoint_revision = 1),
                game_revision = 999
            WHERE campaign_id = @id;
            """,
            ("id", campaignIdKey));

        var tamperedColumnLoad = await repo.LoadLatestAsync(rev1.CampaignId);
        Assert.False(tamperedColumnLoad.IsSuccess);
        Assert.Equal(CheckpointErrorCode.DataCorrupted, tamperedColumnLoad.Error);

        // 4. Tamper revision history row -> LoadRevisionAsync returns DataCorrupted.
        await scope.ExecuteRawSqlAsync(
            """
            UPDATE campaign_checkpoint_revisions
            SET game_revision = 999
            WHERE campaign_id = @id AND checkpoint_revision = 1;
            """,
            ("id", campaignIdKey));

        var tamperedRevLoad = await repo.LoadRevisionAsync(rev1.CampaignId, 1);
        Assert.False(tamperedRevLoad.IsSuccess);
        Assert.Equal(CheckpointErrorCode.DataCorrupted, tamperedRevLoad.Error);

        // Verify logs contain only safe error codes and no connection details or payload content.
        var parsedConn = new NpgsqlConnectionStringBuilder(scope.BaseConnectionString);
        Assert.NotEmpty(logger.Messages);
        foreach (var logMessage in logger.Messages)
        {
            if (!string.IsNullOrEmpty(parsedConn.Password))
            {
                Assert.DoesNotContain(parsedConn.Password, logMessage, StringComparison.Ordinal);
            }

            Assert.DoesNotContain(scope.BaseConnectionString, logMessage, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("运输单据", logMessage, StringComparison.Ordinal);
            Assert.DoesNotContain("装卸区", logMessage, StringComparison.Ordinal);
            Assert.DoesNotContain("deepseek", logMessage, StringComparison.OrdinalIgnoreCase);
        }
    }

    [PostgresFact]
    public async Task UnknownStorageSchemaVersionForeignSchemaAndMissingSchema_FailClosedWithoutAlteringSchema()
    {
        await using var scope = await PostgresTestDatabaseScope.CreateAsync();
        var repo = scope.CreateRepository();
        Assert.True((await repo.InitializeAsync()).IsSuccess);

        var rev1 = PersistenceTestSamples.CreateValidEnvelope(checkpointRevision: 1);
        Assert.True((await repo.SaveAsync(rev1, expectedCheckpointRevision: 0)).IsSuccess);

        // Bump storage schema_version to unsupported future version 99.
        await scope.ExecuteRawSqlAsync("UPDATE persistence_schema_metadata SET schema_version = 99 WHERE id = 1;");

        var newRepo = scope.CreateRepository();
        Assert.Equal(CheckpointErrorCode.StorageSchemaIncompatible, (await newRepo.InitializeAsync()).Error);
        Assert.Equal(CheckpointErrorCode.StorageSchemaIncompatible, (await newRepo.LoadLatestAsync(rev1.CampaignId)).Error);
        Assert.Equal(CheckpointErrorCode.StorageSchemaIncompatible, (await newRepo.ListCampaignsAsync(10)).Error);

        var rev2 = PersistenceTestSamples.AdvanceRevision(rev1, nextCheckpointRevision: 2);
        Assert.Equal(CheckpointErrorCode.StorageSchemaIncompatible, (await newRepo.SaveAsync(rev2, expectedCheckpointRevision: 1)).Error);

        // Verify existing data row was NOT dropped or altered.
        await scope.ExecuteRawSqlAsync("UPDATE persistence_schema_metadata SET schema_version = 1 WHERE id = 1;");
        var recovered = await newRepo.LoadLatestAsync(rev1.CampaignId);
        Assert.True(recovered.IsSuccess);
        Assert.Equal(1, recovered.Value!.Envelope.CheckpointRevision);

        // Unrelated foreign schema missing required tables fails closed without creating checkpoint tables.
        await using var foreignScope = await PostgresTestDatabaseScope.CreateAsync("trpg_p6a_foreign");
        await foreignScope.ExecuteRawSqlAsync("CREATE TABLE unrelated_app_data (id INTEGER PRIMARY KEY, note TEXT);");
        var foreignRepo = foreignScope.CreateRepository();
        var foreignInit = await foreignRepo.InitializeAsync();
        Assert.False(foreignInit.IsSuccess);
        Assert.Equal(CheckpointErrorCode.StorageSchemaIncompatible, foreignInit.Error);

        // Nonexistent schema fails closed without creating it.
        var missingSchemaName = $"trpg_p6a_missing_{Guid.NewGuid():N}";
        var missingSchemaRepo = scope.CreateRepository(overrideSchema: missingSchemaName);
        var missingInit = await missingSchemaRepo.InitializeAsync();
        Assert.False(missingInit.IsSuccess);
        Assert.Equal(CheckpointErrorCode.StorageSchemaIncompatible, missingInit.Error);
    }

    [PostgresFact]
    public async Task AsynchronousCancellation_ReturnsSafeOperationCancelledWithoutThrowing()
    {
        await using var scope = await PostgresTestDatabaseScope.CreateAsync();
        var repo = scope.CreateRepository();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Equal(CheckpointErrorCode.OperationCancelled, (await repo.InitializeAsync(cts.Token)).Error);

        var envelope = PersistenceTestSamples.CreateValidEnvelope();
        Assert.Equal(CheckpointErrorCode.OperationCancelled, (await repo.SaveAsync(envelope, 0, cts.Token)).Error);
        Assert.Equal(CheckpointErrorCode.OperationCancelled, (await repo.LoadLatestAsync(envelope.CampaignId, cts.Token)).Error);
        Assert.Equal(CheckpointErrorCode.OperationCancelled, (await repo.LoadRevisionAsync(envelope.CampaignId, 1, cts.Token)).Error);
        Assert.Equal(CheckpointErrorCode.OperationCancelled, (await repo.ListCampaignsAsync(10, cts.Token)).Error);
    }

    [PostgresFact]
    public async Task HttpSaveRestartAndResume_RealPostgresViaProgramDi_ParityWithSqlite()
    {
        await using var scope = await PostgresTestDatabaseScope.CreateAsync("trpg_p6a_http");
        var pgConfig = new Dictionary<string, string?>
        {
            ["CampaignPersistence:Provider"] = "postgresql",
            ["CampaignPersistence:PostgresConnectionString"] = scope.BaseConnectionString,
            ["CampaignPersistence:PostgresSchema"] = scope.Schema
        };

        Guid campaignId;
        HttpSession host;
        HttpSession member;
        ScenarioRef pinned;

        using (var app1 = StartWithPostgresConfig(pgConfig))
        using (var client = app1.CreateClient())
        {
            Assert.IsType<PostgresCampaignCheckpointRepository>(
                app1.Services.GetRequiredService<ICampaignCheckpointRepository>());

            host = await CreateRoomAsync(client, "Host");
            member = await JoinRoomAsync(client, host, "Member");

            var scenarioJson = BuiltInExampleScenario.RawJson.Replace(
                BuiltInExampleScenario.ScenarioId,
                "pg-durable-pin",
                StringComparison.Ordinal);
            using var imported = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/rooms/{host.RoomId:D}/scenarios/import",
                host,
                new StringContent(scenarioJson, Encoding.UTF8, "application/json"));
            var importedBody = await ReadJsonAsync(imported, HttpStatusCode.OK);
            pinned = importedBody.GetProperty("ref")
                .Deserialize<ScenarioRef>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            using var pinRes = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/rooms/{host.RoomId:D}/scenarios/pin",
                host,
                JsonContent.Create(pinned));
            Assert.Equal(HttpStatusCode.OK, pinRes.StatusCode);

            var gamePath = $"/api/rooms/{host.RoomId:D}/game";
            var draft = Coc7CharacterValidationTests.BuildValidPrivateInvestigatorPointBuyDraft();
            foreach (var participant in new[] { host, member })
            {
                using var submit = await SendAsync(
                    client,
                    HttpMethod.Post,
                    gamePath + "/characters/submit",
                    participant,
                    JsonContent.Create(draft));
                Assert.Equal(HttpStatusCode.OK, submit.StatusCode);
            }

            using var initialized = await SendAsync(
                client,
                HttpMethod.Post,
                gamePath + "/initialize-from-sheets",
                host);
            var initial = await ReadJsonAsync(initialized, HttpStatusCode.Created);
            var memberCharId = initial.GetProperty("characters").EnumerateArray()
                .Single(c => c.GetProperty("ownerPlayerId").GetGuid() == member.PlayerId)
                .GetProperty("characterId").GetGuid();

            using var search = await SendAsync(
                client,
                HttpMethod.Post,
                gamePath + "/investigation/search",
                member,
                JsonContent.Create(new { expectedGameRevision = 1, characterId = memberCharId, actionId = "inspect-logbook" }));
            Assert.Equal(HttpStatusCode.OK, search.StatusCode);

            using var travel = await SendAsync(
                client,
                HttpMethod.Post,
                gamePath + "/investigation/travel",
                member,
                JsonContent.Create(new { expectedGameRevision = 2, characterId = memberCharId, exitId = "foyer-to-stairwell" }));
            Assert.Equal(HttpStatusCode.OK, travel.StatusCode);

            using var saved = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/rooms/{host.RoomId:D}/checkpoint?expectedCheckpointRevision=0",
                host);
            var summary = await ReadJsonAsync(saved, HttpStatusCode.OK);
            campaignId = summary.GetProperty("campaignId").GetGuid();
            Assert.Equal(1, summary.GetProperty("checkpointRevision").GetInt64());
            Assert.Equal(3, summary.GetProperty("gameRevision").GetInt64());
        }

        // Restart into a brand-new host wired solely through Program.cs PostgreSQL configuration.
        using (var app2 = StartWithPostgresConfig(pgConfig))
        using (var client = app2.CreateClient())
        {
            var resumePath = $"/api/campaigns/{campaignId:D}/resume";

            // Non-host member cannot open room before host resumes.
            using var memberEarly = await client.PostAsJsonAsync(resumePath, new { recoveryProof = member.RecoveryProof });
            Assert.Equal(
                CheckpointErrorCodes.HostMustResume,
                (await ReadJsonAsync(memberEarly, HttpStatusCode.Conflict)).GetProperty("code").GetString());

            using var hostResume = await client.PostAsJsonAsync(resumePath, new { recoveryProof = host.RecoveryProof });
            var resumedHost = await ReadResumedAsync(hostResume, host);

            // Replaying consumed host recovery proof is rejected.
            using var hostReplay = await client.PostAsJsonAsync(resumePath, new { recoveryProof = host.RecoveryProof });
            Assert.Equal(HttpStatusCode.Unauthorized, hostReplay.StatusCode);

            using var memberResume = await client.PostAsJsonAsync(resumePath, new { recoveryProof = member.RecoveryProof });
            var resumedMember = await ReadResumedAsync(memberResume, member);

            // Verify private clue isolation and pinned scenario SHA-256 parity after restart.
            using var hostGame = await SendAsync(client, HttpMethod.Get, $"/api/rooms/{host.RoomId:D}/game", resumedHost);
            var hostProjection = await ReadJsonAsync(hostGame, HttpStatusCode.OK);
            Assert.Equal(pinned.ContentSha256, hostProjection.GetProperty("scenario").GetProperty("scenarioRef").GetProperty("contentSha256").GetString());
            Assert.Equal("clock-stairwell", hostProjection.GetProperty("scenario").GetProperty("currentScene").GetProperty("sceneId").GetString());
            Assert.Empty(hostProjection.GetProperty("scenario").GetProperty("viewerDiscoveredClues").EnumerateArray());

            using var memberGame = await SendAsync(client, HttpMethod.Get, $"/api/rooms/{host.RoomId:D}/game", resumedMember);
            var memberProjection = await ReadJsonAsync(memberGame, HttpStatusCode.OK);
            Assert.Equal(
                "clue-torn-log",
                Assert.Single(memberProjection.GetProperty("scenario").GetProperty("viewerDiscoveredClues").EnumerateArray())
                    .GetProperty("clueId").GetString());

            // Subsequent checkpoint save advances cleanly after recovery proof rotations (rev 1 -> 2 -> 3 -> 4).
            using var savedNext = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/rooms/{host.RoomId:D}/checkpoint?expectedCheckpointRevision=3",
                resumedHost);
            Assert.Equal(4, (await ReadJsonAsync(savedNext, HttpStatusCode.OK)).GetProperty("checkpointRevision").GetInt64());
        }
    }

    private static WebApplicationFactory<Program> StartWithPostgresConfig(Dictionary<string, string?> configValues) =>
        new ConfiguredProgramWebApplicationFactory(
            configValues,
            builder => builder.ConfigureTestServices(services => services.AddSingleton<IDiceRoller>(new AlwaysPassDice())));

    private static async Task<HttpSession> CreateRoomAsync(HttpClient client, string nickname)
    {
        using var response = await client.PostAsJsonAsync("/api/rooms", new { nickname, maxPlayers = 2 });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return new HttpSession(
            body.GetProperty("room").GetProperty("roomId").GetGuid(),
            body.GetProperty("playerId").GetGuid(),
            body.GetProperty("playerSessionToken").GetString()!,
            body.GetProperty("room").GetProperty("inviteCode").GetString()!,
            body.GetProperty("recoveryProof").GetString()!);
    }

    private static async Task<HttpSession> JoinRoomAsync(HttpClient client, HttpSession host, string nickname)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/rooms/join",
            new { inviteCode = host.InviteCode, nickname });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return new HttpSession(
            host.RoomId,
            body.GetProperty("playerId").GetGuid(),
            body.GetProperty("playerSessionToken").GetString()!,
            host.InviteCode,
            body.GetProperty("recoveryProof").GetString()!);
    }

    private static async Task<HttpSession> ReadResumedAsync(HttpResponseMessage response, HttpSession previous)
    {
        var body = await ReadJsonAsync(response, HttpStatusCode.OK);
        var token = body.GetProperty("playerSessionToken").GetString()!;
        var proof = body.GetProperty("recoveryProof").GetString()!;
        Assert.NotEqual(previous.PlayerSessionToken, token);
        Assert.NotEqual(previous.RecoveryProof, proof);
        return previous with { PlayerSessionToken = token, RecoveryProof = proof };
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        HttpSession session,
        HttpContent? content = null)
    {
        using var message = new HttpRequestMessage(method, path) { Content = content };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.PlayerSessionToken);
        return await client.SendAsync(message);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response, HttpStatusCode expectedStatus)
    {
        Assert.Equal(expectedStatus, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private sealed record HttpSession(
        Guid RoomId,
        Guid PlayerId,
        string PlayerSessionToken,
        string InviteCode,
        string RecoveryProof);

    private sealed class AlwaysPassDice : IDiceRoller
    {
        public PercentileDiceRoll RollPercentile(int bonusDice, int penaltyDice) => new(1, [1]);

        public GenericDiceRoll RollDice(DiceRollRequest request) => throw new InvalidOperationException("Unexpected roll.");
    }
}
