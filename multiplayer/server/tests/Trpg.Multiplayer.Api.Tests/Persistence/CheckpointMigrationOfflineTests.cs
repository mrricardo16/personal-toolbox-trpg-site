using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Trpg.Multiplayer.Api.Persistence;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Persistence;

public sealed class CheckpointMigrationOfflineTests
{
    private const string SamplePostgresConn =
        "Host=127.0.0.1;Port=5432;Database=trpg_mig_offline_db;Username=trpg_mig_user;Password=SUPER_SECRET_MIG_PASS_4419";

    [Fact]
    public async Task Cli_HelpAndInvalidOrCredentialBearingArguments_FailClosedWithoutEchoingSecrets()
    {
        var validConfig = BuildConfig(new Dictionary<string, string?>
        {
            ["CampaignPersistence:Provider"] = "postgresql",
            ["CampaignPersistence:PostgresConnectionString"] = SamplePostgresConn,
            ["CampaignPersistence:PostgresSchema"] = "trpg_mig_dedicated"
        });

        // --help exits 0 with safe usage text.
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exitCode = await CheckpointMigrationCli.RunAsync(new[] { "--help" }, validConfig, stdout, stderr);
            Assert.Equal(CheckpointMigrationCli.ExitCodeSuccess, exitCode);
            Assert.Contains("--source-backup", stdout.ToString(), StringComparison.Ordinal);
            Assert.Contains("--dry-run", stdout.ToString(), StringComparison.Ordinal);
            Assert.Contains("--apply", stdout.ToString(), StringComparison.Ordinal);
            Assert.Contains("--verify-only", stdout.ToString(), StringComparison.Ordinal);
            Assert.Empty(stderr.ToString());
        }

        var dummyPath = Path.Combine(Path.GetTempPath(), "dummy-backup.sqlite");
        var secretCliToken = "CLI_LEAK_GUARD_SECRET_8821";
        var invalidArgSets = new[]
        {
            Array.Empty<string>(),
            new[] { "--dry-run" },
            new[] { "--source-backup", dummyPath },
            new[] { "--source-backup", dummyPath, "--dry-run", "--apply" },
            new[] { "--source-backup", dummyPath, "--apply", "--verify-only" },
            new[] { "--source-backup", dummyPath, "--source-backup", dummyPath, "--dry-run" },
            new[] { "--source-backup", dummyPath, "--dry-run", "--postgres-connection-string", $"Host=127.0.0.1;Password={secretCliToken}" },
            new[] { "--source-backup", dummyPath, "--dry-run", $"--password={secretCliToken}" },
            new[] { "--source-backup", dummyPath, "--dry-run", $"--CampaignPersistence:PostgresConnectionString=Password={secretCliToken}" }
        };

        foreach (var args in invalidArgSets)
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exitCode = await CheckpointMigrationCli.RunAsync(args, validConfig, stdout, stderr);

            Assert.Equal(CheckpointMigrationCli.ExitCodeUsageOrConfigError, exitCode);
            Assert.Empty(stdout.ToString());

            var errText = stderr.ToString();
            Assert.DoesNotContain(secretCliToken, errText, StringComparison.Ordinal);
            Assert.DoesNotContain("SUPER_SECRET_MIG_PASS_4419", errText, StringComparison.Ordinal);
            Assert.DoesNotContain(dummyPath, errText, StringComparison.OrdinalIgnoreCase);

            using var doc = JsonDocument.Parse(errText);
            Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal(CheckpointMigrationErrorCodes.InvalidArguments, doc.RootElement.GetProperty("errorCode").GetString());
            Assert.False(doc.RootElement.GetProperty("committed").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("sourceUnchanged").GetBoolean());
        }
    }

    [Fact]
    public async Task Cli_MixedMissingSqliteOnlyOrUnsafeTargetSchemaConfig_FailsClosedWithoutLeakingSecrets()
    {
        var dummyPath = Path.Combine(Path.GetTempPath(), "dummy-config-check.sqlite");

        var invalidConfigs = new (Dictionary<string, string?> Values, string ExpectedCode)[]
        {
            // No persistence configured.
            (new Dictionary<string, string?>(), CheckpointMigrationErrorCodes.InvalidConfiguration),
            // SQLite-only config (must not run migration without PostgreSQL target).
            (new Dictionary<string, string?>
            {
                ["CampaignPersistence:DatabasePath"] = dummyPath
            }, CheckpointMigrationErrorCodes.InvalidConfiguration),
            // Mixed SQLite + PostgreSQL configuration.
            (new Dictionary<string, string?>
            {
                ["CampaignPersistence:DatabasePath"] = dummyPath,
                ["CampaignPersistence:PostgresConnectionString"] = SamplePostgresConn,
                ["CampaignPersistence:PostgresSchema"] = "trpg_mig_dedicated"
            }, CheckpointMigrationErrorCodes.InvalidConfiguration),
            // PostgreSQL target with SQLite-only setting.
            (new Dictionary<string, string?>
            {
                ["CampaignPersistence:Provider"] = "postgresql",
                ["CampaignPersistence:PostgresConnectionString"] = SamplePostgresConn,
                ["CampaignPersistence:PostgresSchema"] = "trpg_mig_dedicated",
                ["CampaignPersistence:BusyTimeoutMilliseconds"] = "5000"
            }, CheckpointMigrationErrorCodes.InvalidConfiguration),
            // Omitted PostgresSchema (implicitly falls back to unsafe public schema).
            (new Dictionary<string, string?>
            {
                ["CampaignPersistence:Provider"] = "postgresql",
                ["CampaignPersistence:PostgresConnectionString"] = SamplePostgresConn
            }, CheckpointMigrationErrorCodes.TargetSchemaUnsafe),
            // Explicit public schema rejected as unsafe shared schema.
            (new Dictionary<string, string?>
            {
                ["CampaignPersistence:Provider"] = "postgresql",
                ["CampaignPersistence:PostgresConnectionString"] = SamplePostgresConn,
                ["CampaignPersistence:PostgresSchema"] = "public"
            }, CheckpointMigrationErrorCodes.TargetSchemaUnsafe),
            // Explicit SearchPath=public rejected as unsafe shared schema.
            (new Dictionary<string, string?>
            {
                ["CampaignPersistence:Provider"] = "postgresql",
                ["CampaignPersistence:PostgresConnectionString"] = SamplePostgresConn + ";SearchPath=public"
            }, CheckpointMigrationErrorCodes.TargetSchemaUnsafe),
            // System or malformed schemas rejected.
            (new Dictionary<string, string?>
            {
                ["CampaignPersistence:Provider"] = "postgresql",
                ["CampaignPersistence:PostgresConnectionString"] = SamplePostgresConn,
                ["CampaignPersistence:PostgresSchema"] = "pg_catalog"
            }, CheckpointMigrationErrorCodes.InvalidConfiguration),
            (new Dictionary<string, string?>
            {
                ["CampaignPersistence:Provider"] = "postgresql",
                ["CampaignPersistence:PostgresConnectionString"] = SamplePostgresConn,
                ["CampaignPersistence:PostgresSchema"] = "information_schema"
            }, CheckpointMigrationErrorCodes.InvalidConfiguration),
            (new Dictionary<string, string?>
            {
                ["CampaignPersistence:Provider"] = "postgresql",
                ["CampaignPersistence:PostgresConnectionString"] = SamplePostgresConn,
                ["CampaignPersistence:PostgresSchema"] = "Unsafe;DROP SCHEMA"
            }, CheckpointMigrationErrorCodes.InvalidConfiguration)
        };

        foreach (var (values, expectedCode) in invalidConfigs)
        {
            var config = BuildConfig(values);
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exitCode = await CheckpointMigrationCli.RunAsync(
                new[] { "--source-backup", dummyPath, "--dry-run" },
                config,
                stdout,
                stderr);

            Assert.Equal(CheckpointMigrationCli.ExitCodeUsageOrConfigError, exitCode);
            Assert.Empty(stdout.ToString());

            var errText = stderr.ToString();
            Assert.DoesNotContain("SUPER_SECRET_MIG_PASS_4419", errText, StringComparison.Ordinal);
            Assert.DoesNotContain("trpg_mig_user", errText, StringComparison.Ordinal);
            Assert.DoesNotContain("trpg_mig_offline_db", errText, StringComparison.Ordinal);
            Assert.DoesNotContain("127.0.0.1", errText, StringComparison.Ordinal);
            Assert.DoesNotContain(dummyPath, errText, StringComparison.OrdinalIgnoreCase);

            using var doc = JsonDocument.Parse(errText);
            Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal(expectedCode, doc.RootElement.GetProperty("errorCode").GetString());
        }
    }

    [Fact]
    public async Task SourcePreflight_MultiCampaignBackup_ProducesDeterministicManifestCreatesZeroFilesAndLeavesSourceBytesUnchanged()
    {
        using var dirScope = new IsolatedTempDirectoryScope("trpg-mig-src-ok");
        var sourcePath = Path.Combine(dirScope.DirectoryPath, "offline-backup.sqlite");
        var sqliteRepo = new SqliteCampaignCheckpointRepository(
            new CampaignPersistenceOptions(sourcePath, maxRetainedRevisionsPerCampaign: 12));
        Assert.True((await sqliteRepo.InitializeAsync()).IsSuccess);

        var scenarioRef = new CheckpointScenarioRef(
            "warehouse-mystery",
            version: 1,
            PersistenceTestSamples.SampleScenarioSha256);

        var campaignAId = Guid.NewGuid();
        var campaignBId = Guid.NewGuid();

        // Campaign A with 10 retained revisions (> default 8).
        var campA = PersistenceTestSamples.CreateValidEnvelope(
            campaignId: campaignAId,
            checkpointRevision: 1,
            roomRevision: 2,
            gameRevision: 5,
            includeCharacterSheets: true,
            scenarioRef: scenarioRef);
        Assert.True((await sqliteRepo.SaveAsync(campA, expectedCheckpointRevision: 0)).IsSuccess);
        var currentA = campA;
        for (var rev = 2; rev <= 10; rev++)
        {
            currentA = PersistenceTestSamples.AdvanceRevision(
                currentA,
                nextCheckpointRevision: rev,
                nextGameRevision: 4 + rev,
                nextRoomRevision: 1 + rev,
                appendedNarrative: $"第 {rev} 阶段离线备份叙事");
            Assert.True((await sqliteRepo.SaveAsync(currentA, expectedCheckpointRevision: rev - 1)).IsSuccess);
        }

        // Campaign B with 2 revisions.
        var campB1 = PersistenceTestSamples.CreateValidEnvelope(
            campaignId: campaignBId,
            checkpointRevision: 1,
            roomRevision: 3,
            gameRevision: 5);
        Assert.True((await sqliteRepo.SaveAsync(campB1, expectedCheckpointRevision: 0)).IsSuccess);
        var campB2 = PersistenceTestSamples.AdvanceRevision(
            campB1,
            nextCheckpointRevision: 2,
            nextGameRevision: 6,
            nextRoomRevision: 4,
            appendedNarrative: "战役B续写");
        Assert.True((await sqliteRepo.SaveAsync(campB2, expectedCheckpointRevision: 1)).IsSuccess);

        Assert.Equal(new[] { sourcePath }, Directory.GetFiles(dirScope.DirectoryPath));
        var hashBefore = await ComputeFileSha256Async(sourcePath);

        var targetOptions = new PostgresCampaignPersistenceOptions(SamplePostgresConn, "trpg_mig_dedicated");
        var migrator = new SqliteToPostgresCheckpointMigrator(targetOptions);

        var first = await migrator.ValidateSourceBackupAsync(sourcePath);
        var second = await migrator.ValidateSourceBackupAsync(sourcePath);

        Assert.True(first.IsSuccess, first.ErrorCode);
        Assert.True(second.IsSuccess, second.ErrorCode);
        Assert.Equal(2, first.SourceCampaignCount);
        Assert.Equal(12, first.SourceRevisionCount);
        Assert.True(first.SourceTotalPayloadBytes > 0);
        Assert.True(CheckpointValidator.IsLowercaseHexSha256(first.SourceManifestSha256));
        Assert.Equal(first.SourceManifestSha256, second.SourceManifestSha256);
        Assert.False(first.Committed);
        Assert.Equal(CheckpointMigrationCommitState.NotAttempted, first.CommitState);
        Assert.True(first.SourceUnchanged);

        // Zero sidecar files created in source directory and exact byte hash unchanged.
        Assert.Equal(new[] { sourcePath }, Directory.GetFiles(dirScope.DirectoryPath));
        Assert.Equal(hashBefore, await ComputeFileSha256Async(sourcePath));

        // Report JSON and ToString never expose source path, payload text, or connection secrets.
        var rendered = CheckpointMigrationCli.FormatReportJson(first) + "\n" + first;
        Assert.DoesNotContain(sourcePath, rendered, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("离线备份叙事", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("运输单据", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("SUPER_SECRET_MIG_PASS_4419", rendered, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-wal")]
    [InlineData("-shm")]
    [InlineData("-journal")]
    public async Task SourcePreflight_ActiveSidecarFilePresent_RejectsAsNotOfflineBackup(string suffix)
    {
        using var dirScope = new IsolatedTempDirectoryScope("trpg-mig-sidecar");
        var sourcePath = Path.Combine(dirScope.DirectoryPath, "live.sqlite");
        var repo = new SqliteCampaignCheckpointRepository(new CampaignPersistenceOptions(sourcePath));
        Assert.True((await repo.InitializeAsync()).IsSuccess);

        await File.WriteAllBytesAsync(sourcePath + suffix, new byte[] { 1, 2, 3, 4 });

        var migrator = new SqliteToPostgresCheckpointMigrator(
            new PostgresCampaignPersistenceOptions(SamplePostgresConn, "trpg_mig_dedicated"));
        var result = await migrator.ValidateSourceBackupAsync(sourcePath);

        Assert.False(result.IsSuccess);
        Assert.Equal(CheckpointMigrationErrorCode.SourceNotOfflineBackup, result.Error);
        Assert.Equal(CheckpointMigrationErrorCodes.SourceNotOfflineBackup, result.ErrorCode);
        Assert.False(result.Committed);
    }

    [Fact]
    public async Task SourcePreflight_CorruptionHistoryMismatchSchemaMismatchAndLimits_FailClosed()
    {
        var targetOptions = new PostgresCampaignPersistenceOptions(SamplePostgresConn, "trpg_mig_dedicated");
        var logger = new CapturingLogger<SqliteToPostgresCheckpointMigrator>();
        var migrator = new SqliteToPostgresCheckpointMigrator(targetOptions, logger: logger);

        // 1. Corrupt non-SQLite file header.
        using (var corruptDir = new IsolatedTempDirectoryScope("trpg-mig-badheader"))
        {
            var badFile = Path.Combine(corruptDir.DirectoryPath, "corrupt.sqlite");
            var garbage = Encoding.UTF8.GetBytes("NOT_A_VALID_SQLITE_FILE");
            await File.WriteAllBytesAsync(badFile, garbage);

            var res = await migrator.ValidateSourceBackupAsync(badFile);
            Assert.False(res.IsSuccess);
            Assert.Equal(CheckpointMigrationErrorCode.SourceCorrupted, res.Error);
            Assert.Equal(garbage, await File.ReadAllBytesAsync(badFile));
        }

        // 2. Tampered payload, metadata, missing latest history, history gap, orphan history, future schema version, foreign table.
        using var dir = new IsolatedTempDirectoryScope("trpg-mig-corrupt");
        var dbPath = Path.Combine(dir.DirectoryPath, "source.sqlite");
        var repo = new SqliteCampaignCheckpointRepository(new CampaignPersistenceOptions(dbPath));
        Assert.True((await repo.InitializeAsync()).IsSuccess);

        var rev1 = PersistenceTestSamples.CreateValidEnvelope(
            checkpointRevision: 1,
            roomRevision: 3,
            gameRevision: 5);
        var rev2 = PersistenceTestSamples.AdvanceRevision(
            rev1,
            nextCheckpointRevision: 2,
            nextGameRevision: 6,
            nextRoomRevision: 4,
            appendedNarrative: "第二版");
        var rev3 = PersistenceTestSamples.AdvanceRevision(
            rev2,
            nextCheckpointRevision: 3,
            nextGameRevision: 7,
            nextRoomRevision: 5,
            appendedNarrative: "第三版");
        Assert.True((await repo.SaveAsync(rev1, 0)).IsSuccess);
        Assert.True((await repo.SaveAsync(rev2, 1)).IsSuccess);
        Assert.True((await repo.SaveAsync(rev3, 2)).IsSuccess);
        var campaignKey = rev1.CampaignId.ToString("D");

        // 2a. Bounded limit exceeded (MaxCampaigns / MaxRevisionsPerCampaign).
        var tightLimits = new SqliteToPostgresCheckpointMigrator(
            targetOptions,
            new CheckpointMigrationLimits(maxCampaigns: 1, maxRevisionsPerCampaign: 2, maxTotalRevisionRows: 2));
        var limitRes = await tightLimits.ValidateSourceBackupAsync(dbPath);
        Assert.False(limitRes.IsSuccess);
        Assert.Equal(CheckpointMigrationErrorCode.SourceLimitExceeded, limitRes.Error);

        // 2b. Middle history revision deleted -> non-contiguous gap -> SourceCorrupted.
        var gapCopy = Path.Combine(dir.DirectoryPath, "gap.sqlite");
        File.Copy(dbPath, gapCopy);
        await ExecuteSqliteAsync(
            gapCopy,
            "DELETE FROM campaign_checkpoint_revisions WHERE campaign_id = $id AND checkpoint_revision = 2;",
            ("$id", campaignKey));
        var gapRes = await migrator.ValidateSourceBackupAsync(gapCopy);
        Assert.False(gapRes.IsSuccess);
        Assert.Equal(CheckpointMigrationErrorCode.SourceCorrupted, gapRes.Error);

        // 2c. Latest revision missing from history -> SourceCorrupted.
        var missingLatestHistCopy = Path.Combine(dir.DirectoryPath, "missing-latest-hist.sqlite");
        File.Copy(dbPath, missingLatestHistCopy);
        await ExecuteSqliteAsync(
            missingLatestHistCopy,
            "DELETE FROM campaign_checkpoint_revisions WHERE campaign_id = $id AND checkpoint_revision = 3;",
            ("$id", campaignKey));
        var missingLatestRes = await migrator.ValidateSourceBackupAsync(missingLatestHistCopy);
        Assert.False(missingLatestRes.IsSuccess);
        Assert.Equal(CheckpointMigrationErrorCode.SourceCorrupted, missingLatestRes.Error);

        // 2d. Tampered latest metadata column -> SourceCorrupted.
        var metaTamperCopy = Path.Combine(dir.DirectoryPath, "meta-tamper.sqlite");
        File.Copy(dbPath, metaTamperCopy);
        await ExecuteSqliteAsync(
            metaTamperCopy,
            "UPDATE campaign_checkpoints SET game_revision = 999 WHERE campaign_id = $id;",
            ("$id", campaignKey));
        var metaTamperRes = await migrator.ValidateSourceBackupAsync(metaTamperCopy);
        Assert.False(metaTamperRes.IsSuccess);
        Assert.Equal(CheckpointMigrationErrorCode.SourceCorrupted, metaTamperRes.Error);

        // 2e. Tampered history payload_sha256 -> SourceCorrupted.
        var revTamperCopy = Path.Combine(dir.DirectoryPath, "rev-tamper.sqlite");
        File.Copy(dbPath, revTamperCopy);
        await ExecuteSqliteAsync(
            revTamperCopy,
            "UPDATE campaign_checkpoint_revisions SET payload_sha256 = 'ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff' WHERE campaign_id = $id AND checkpoint_revision = 1;",
            ("$id", campaignKey));
        var revTamperRes = await migrator.ValidateSourceBackupAsync(revTamperCopy);
        Assert.False(revTamperRes.IsSuccess);
        Assert.Equal(CheckpointMigrationErrorCode.SourceCorrupted, revTamperRes.Error);

        // 2f. Unsupported storage schema version -> SourceSchemaIncompatible.
        var versionCopy = Path.Combine(dir.DirectoryPath, "schema-v99.sqlite");
        File.Copy(dbPath, versionCopy);
        await ExecuteSqliteAsync(versionCopy, "UPDATE persistence_schema_metadata SET schema_version = 99 WHERE id = 1;");
        var versionRes = await migrator.ValidateSourceBackupAsync(versionCopy);
        Assert.False(versionRes.IsSuccess);
        Assert.Equal(CheckpointMigrationErrorCode.SourceSchemaIncompatible, versionRes.Error);

        // 2g. Unexpected foreign table in source SQLite -> SourceSchemaIncompatible.
        var foreignCopy = Path.Combine(dir.DirectoryPath, "foreign-table.sqlite");
        File.Copy(dbPath, foreignCopy);
        await ExecuteSqliteAsync(foreignCopy, "CREATE TABLE extra_unexpected_table (id INTEGER PRIMARY KEY);");
        var foreignRes = await migrator.ValidateSourceBackupAsync(foreignCopy);
        Assert.False(foreignRes.IsSuccess);
        Assert.Equal(CheckpointMigrationErrorCode.SourceSchemaIncompatible, foreignRes.Error);

        // 2h. Cancellation returns safe OperationCancelled without throwing.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelRes = await migrator.DryRunAsync(dbPath, cts.Token);
        Assert.False(cancelRes.IsSuccess);
        Assert.Equal(CheckpointMigrationErrorCode.OperationCancelled, cancelRes.Error);

        // Logs contain no secrets, file paths, or payload contents.
        Assert.NotEmpty(logger.Messages);
        foreach (var message in logger.Messages)
        {
            Assert.DoesNotContain("SUPER_SECRET_MIG_PASS_4419", message, StringComparison.Ordinal);
            Assert.DoesNotContain(dbPath, message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("运输单据", message, StringComparison.Ordinal);
            Assert.DoesNotContain("第三版", message, StringComparison.Ordinal);
        }
    }

    private static IConfiguration BuildConfig(Dictionary<string, string?> values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

    private static async Task<string> ComputeFileSha256Async(string path)
    {
        await using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = await SHA256.HashDataAsync(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task ExecuteSqliteAsync(
        string databasePath,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        var connString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWrite,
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

    private sealed class IsolatedTempDirectoryScope : IDisposable
    {
        public IsolatedTempDirectoryScope(string prefix)
        {
            DirectoryPath = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(DirectoryPath);
        }

        public string DirectoryPath { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(DirectoryPath))
                {
                    Directory.Delete(DirectoryPath, recursive: true);
                }
            }
            catch (Exception)
            {
                // Best-effort cleanup of temp test directory.
            }
        }
    }
}
