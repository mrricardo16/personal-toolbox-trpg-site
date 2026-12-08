using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Persistence;
using Trpg.Multiplayer.Api.Scenario;
using Trpg.Multiplayer.Api.Tests.Characters;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Persistence;

public sealed class SqliteToPostgresCheckpointMigrationTests
{
    [PostgresFact]
    public async Task DryRun_MultiCampaignSourceAndEmptyOrInitializedTarget_ZeroWritesAndSourceUnchanged()
    {
        using var srcDir = new IsolatedTempDirectoryScope("trpg-p6a-mig-dry");
        var sourcePath = Path.Combine(srcDir.DirectoryPath, "backup.sqlite");
        await SeedSampleCampaignsAsync(sourcePath);

        var hashBefore = await ComputeFileSha256Async(sourcePath);
        Assert.Equal(new[] { sourcePath }, Directory.GetFiles(srcDir.DirectoryPath));

        await using var pgScope = await PostgresTestDatabaseScope.CreateAsync("trpg_p6a_mig_dry");
        var pgConfig = BuildPostgresConfig(pgScope);

        // 1. Dry-run against an empty uninitialized dedicated schema -> passes with zero writes (0 tables remain).
        string firstManifestSha;
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exitCode = await CheckpointMigrationCli.RunAsync(
                new[] { "--source-backup", sourcePath, "--dry-run" },
                pgConfig,
                stdout,
                stderr);

            Assert.Equal(CheckpointMigrationCli.ExitCodeSuccess, exitCode);
            Assert.Empty(stderr.ToString());

            var outText = stdout.ToString();
            AssertSanitizedOutput(outText, pgScope.BaseConnectionString, sourcePath);

            using var doc = JsonDocument.Parse(outText);
            var root = doc.RootElement;
            Assert.True(root.GetProperty("success").GetBoolean());
            Assert.Equal("dry-run", root.GetProperty("mode").GetString());
            Assert.False(root.GetProperty("committed").GetBoolean());
            Assert.Equal("not_attempted", root.GetProperty("commitState").GetString());
            Assert.True(root.GetProperty("sourceUnchanged").GetBoolean());
            Assert.Equal("empty_uninitialized", root.GetProperty("targetSchemaState").GetString());
            Assert.Equal(2, root.GetProperty("sourceCampaignCount").GetInt32());
            Assert.Equal(4, root.GetProperty("sourceRevisionCount").GetInt32());
            firstManifestSha = root.GetProperty("sourceManifestSha256").GetString()!;
            Assert.True(CheckpointValidator.IsLowercaseHexSha256(firstManifestSha));
        }

        Assert.Equal(0, await CountTablesInPostgresSchemaAsync(pgScope));
        Assert.Equal(hashBefore, await ComputeFileSha256Async(sourcePath));
        Assert.Equal(new[] { sourcePath }, Directory.GetFiles(srcDir.DirectoryPath));

        // 2. Dry-run against an initialized empty dedicated schema -> passes with 0 rows written.
        Assert.True((await pgScope.CreateRepository().InitializeAsync()).IsSuccess);
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exitCode = await CheckpointMigrationCli.RunAsync(
                new[] { "--source-backup", sourcePath, "--dry-run" },
                pgConfig,
                stdout,
                stderr);

            Assert.Equal(CheckpointMigrationCli.ExitCodeSuccess, exitCode);
            Assert.Empty(stderr.ToString());

            using var doc = JsonDocument.Parse(stdout.ToString());
            var root = doc.RootElement;
            Assert.True(root.GetProperty("success").GetBoolean());
            Assert.Equal("initialized_empty", root.GetProperty("targetSchemaState").GetString());
            Assert.Equal(firstManifestSha, root.GetProperty("sourceManifestSha256").GetString());
        }

        Assert.Equal(0, await CountPostgresRowsAsync(pgScope, "campaign_checkpoints"));
        Assert.Equal(0, await CountPostgresRowsAsync(pgScope, "campaign_checkpoint_revisions"));
        Assert.Equal(hashBefore, await ComputeFileSha256Async(sourcePath));
        Assert.Equal(new[] { sourcePath }, Directory.GetFiles(srcDir.DirectoryPath));
    }

    [PostgresFact]
    public async Task Apply_MultipleCampaignsAndExactHistoryPreservation_NoPruningExactBytesAndMetadata()
    {
        using var srcDir = new IsolatedTempDirectoryScope("trpg-p6a-mig-apply");
        var sourcePath = Path.Combine(srcDir.DirectoryPath, "multi-history-backup.sqlite");

        var scenarioRef = new CheckpointScenarioRef(
            "warehouse-mystery",
            version: 1,
            PersistenceTestSamples.SampleScenarioSha256);

        var campaignAId = Guid.NewGuid();
        var campaignBId = Guid.NewGuid();
        var campaignCId = Guid.NewGuid();

        // Campaign A: 10 retained revisions (exceeds default target MaxRetainedRevisionsPerCampaign = 8).
        var sqliteRepoA = new SqliteCampaignCheckpointRepository(
            new CampaignPersistenceOptions(sourcePath, maxRetainedRevisionsPerCampaign: 12));
        Assert.True((await sqliteRepoA.InitializeAsync()).IsSuccess);

        var campA = PersistenceTestSamples.CreateValidEnvelope(
            campaignId: campaignAId,
            checkpointRevision: 1,
            roomRevision: 2,
            gameRevision: 5,
            includeCharacterSheets: true,
            scenarioRef: scenarioRef);
        Assert.True((await sqliteRepoA.SaveAsync(campA, expectedCheckpointRevision: 0)).IsSuccess);
        var currentA = campA;
        for (var rev = 2; rev <= 10; rev++)
        {
            currentA = PersistenceTestSamples.AdvanceRevision(
                currentA,
                nextCheckpointRevision: rev,
                nextGameRevision: 4 + rev,
                nextRoomRevision: 1 + rev,
                appendedNarrative: $"战役A第{rev}次检查点");
            Assert.True((await sqliteRepoA.SaveAsync(currentA, expectedCheckpointRevision: rev - 1)).IsSuccess);
        }

        // Campaign B: maxRetained = 3, saved 5 revisions -> retains exact revisions 3, 4, 5 with room change on rev 5.
        var sqliteRepoB = new SqliteCampaignCheckpointRepository(
            new CampaignPersistenceOptions(sourcePath, maxRetainedRevisionsPerCampaign: 3));
        var campB = PersistenceTestSamples.CreateValidEnvelope(
            campaignId: campaignBId,
            checkpointRevision: 1,
            roomRevision: 3,
            gameRevision: 5);
        Assert.True((await sqliteRepoB.SaveAsync(campB, expectedCheckpointRevision: 0)).IsSuccess);
        var currentB = campB;
        for (var rev = 2; rev <= 4; rev++)
        {
            currentB = PersistenceTestSamples.AdvanceRevision(
                currentB,
                nextCheckpointRevision: rev,
                nextGameRevision: 4 + rev,
                nextRoomRevision: 2 + rev,
                appendedNarrative: $"战役B第{rev}次检查点");
            Assert.True((await sqliteRepoB.SaveAsync(currentB, expectedCheckpointRevision: rev - 1)).IsSuccess);
        }

        var transientRoomId = Guid.NewGuid();
        var campBRev5 = PersistenceTestSamples.AdvanceRevision(
            currentB,
            nextCheckpointRevision: 5,
            nextGameRevision: 9,
            nextRoomRevision: 1,
            nextRoomId: transientRoomId,
            appendedNarrative: "战役B房间切换");
        Assert.True((await sqliteRepoB.SaveAsync(campBRev5, expectedCheckpointRevision: 4)).IsSuccess);

        // Campaign C: single revision without scenarioRef.
        var campC = PersistenceTestSamples.CreateValidEnvelope(
            campaignId: campaignCId,
            checkpointRevision: 1,
            roomRevision: 2,
            gameRevision: 5);
        Assert.True((await sqliteRepoA.SaveAsync(campC, expectedCheckpointRevision: 0)).IsSuccess);

        var sourceHashBefore = await ComputeFileSha256Async(sourcePath);
        var sqliteLatestRaw = await ReadSqliteRawLatestRowsAsync(sourcePath);
        var sqliteRevisionRaw = await ReadSqliteRawRevisionRowsAsync(sourcePath);
        Assert.Equal(3, sqliteLatestRaw.Count);
        Assert.Equal(14, sqliteRevisionRaw.Count);

        await using var pgScope = await PostgresTestDatabaseScope.CreateAsync("trpg_p6a_mig_apply");
        var pgConfig = BuildPostgresConfig(pgScope);

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exitCode = await CheckpointMigrationCli.RunAsync(
            new[] { "--source-backup", sourcePath, "--apply" },
            pgConfig,
            stdout,
            stderr);

        Assert.Equal(CheckpointMigrationCli.ExitCodeSuccess, exitCode);
        Assert.Empty(stderr.ToString());

        var outText = stdout.ToString();
        AssertSanitizedOutput(outText, pgScope.BaseConnectionString, sourcePath);

        using var doc = JsonDocument.Parse(outText);
        var root = doc.RootElement;
        Assert.True(root.GetProperty("success").GetBoolean());
        Assert.True(root.GetProperty("committed").GetBoolean());
        Assert.Equal("committed", root.GetProperty("commitState").GetString());
        Assert.True(root.GetProperty("verificationPassed").GetBoolean());
        Assert.True(root.GetProperty("sourceUnchanged").GetBoolean());
        Assert.Equal(3, root.GetProperty("sourceCampaignCount").GetInt32());
        Assert.Equal(14, root.GetProperty("sourceRevisionCount").GetInt32());
        Assert.Equal(3, root.GetProperty("targetCampaignCount").GetInt32());
        Assert.Equal(14, root.GetProperty("targetRevisionCount").GetInt32());
        Assert.Equal(
            root.GetProperty("sourceManifestSha256").GetString(),
            root.GetProperty("targetManifestSha256").GetString());

        // Independent repository inspection confirms all 10 revisions of Campaign A were preserved (NOT pruned to 8).
        var verifyRepo = pgScope.CreateRepository(maxRetainedRevisionsPerCampaign: 8);
        var listed = await verifyRepo.ListCampaignsAsync(10);
        Assert.True(listed.IsSuccess, listed.ErrorCode);
        Assert.Equal(3, listed.Value!.Count);

        for (var rev = 1; rev <= 10; rev++)
        {
            var loadedA = await verifyRepo.LoadRevisionAsync(campA.CampaignId, rev);
            Assert.True(loadedA.IsSuccess, $"Expected revision {rev} of Campaign A to be preserved without pruning.");
            Assert.Equal(rev, loadedA.Value!.Envelope.CheckpointRevision);
        }

        Assert.Equal(CheckpointErrorCode.NotFound, (await verifyRepo.LoadRevisionAsync(campB.CampaignId, 1)).Error);
        Assert.Equal(CheckpointErrorCode.NotFound, (await verifyRepo.LoadRevisionAsync(campB.CampaignId, 2)).Error);
        for (var rev = 3; rev <= 5; rev++)
        {
            var loadedB = await verifyRepo.LoadRevisionAsync(campB.CampaignId, rev);
            Assert.True(loadedB.IsSuccess, loadedB.ErrorCode);
        }

        var latestB = await verifyRepo.LoadLatestAsync(campB.CampaignId);
        Assert.True(latestB.IsSuccess, latestB.ErrorCode);
        Assert.Equal(transientRoomId, latestB.Value!.Envelope.RoomId);

        // Verify raw PostgreSQL bytes, timestamps, hashes, and scenario metadata match SQLite verbatim.
        var pgLatestRaw = await ReadPostgresRawLatestRowsAsync(pgScope);
        var pgRevisionRaw = await ReadPostgresRawRevisionRowsAsync(pgScope);
        Assert.Equal(sqliteLatestRaw.Count, pgLatestRaw.Count);
        for (var i = 0; i < sqliteLatestRaw.Count; i++)
        {
            AssertRawLatestEqual(sqliteLatestRaw[i], pgLatestRaw[i]);
        }

        Assert.Equal(sqliteRevisionRaw.Count, pgRevisionRaw.Count);
        for (var i = 0; i < sqliteRevisionRaw.Count; i++)
        {
            AssertRawRevisionEqual(sqliteRevisionRaw[i], pgRevisionRaw[i]);
        }

        // Source backup file byte-for-byte unchanged and zero files created in source directory.
        Assert.Equal(sourceHashBefore, await ComputeFileSha256Async(sourcePath));
        Assert.Equal(new[] { sourcePath }, Directory.GetFiles(srcDir.DirectoryPath));
    }

    [PostgresFact]
    public async Task Apply_ThenRestartAppOnPostgres_ResumesPinnedScenarioPrivateCluesAndOriginalRecoveryProofs()
    {
        using var sqliteScope = new TempSqliteDatabaseScope("trpg-p6a-mig-http");
        await using var pgScope = await PostgresTestDatabaseScope.CreateAsync("trpg_p6a_mig_http");

        Guid campaignId;
        HttpSession host;
        HttpSession member;
        ScenarioRef pinned;

        // 1. Run full gameplay flow against SQLite via Program.cs DI and save 2 checkpoints.
        using (var sqliteApp = StartWithConfig(new Dictionary<string, string?>
        {
            ["CampaignPersistence:DatabasePath"] = sqliteScope.DatabasePath
        }))
        using (var client = sqliteApp.CreateClient())
        {
            Assert.IsType<SqliteCampaignCheckpointRepository>(
                sqliteApp.Services.GetRequiredService<ICampaignCheckpointRepository>());

            host = await CreateRoomAsync(client, "Host");
            member = await JoinRoomAsync(client, host, "Member");

            var scenarioJson = BuiltInExampleScenario.RawJson.Replace(
                BuiltInExampleScenario.ScenarioId,
                "mig-durable-pin",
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

            using var save1 = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/rooms/{host.RoomId:D}/checkpoint?expectedCheckpointRevision=0",
                host);
            var summary1 = await ReadJsonAsync(save1, HttpStatusCode.OK);
            campaignId = summary1.GetProperty("campaignId").GetGuid();
            Assert.Equal(1, summary1.GetProperty("checkpointRevision").GetInt64());

            using var travel = await SendAsync(
                client,
                HttpMethod.Post,
                gamePath + "/investigation/travel",
                member,
                JsonContent.Create(new { expectedGameRevision = 2, characterId = memberCharId, exitId = "foyer-to-stairwell" }));
            Assert.Equal(HttpStatusCode.OK, travel.StatusCode);

            using var save2 = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/rooms/{host.RoomId:D}/checkpoint?expectedCheckpointRevision=1",
                host);
            var summary2 = await ReadJsonAsync(save2, HttpStatusCode.OK);
            Assert.Equal(2, summary2.GetProperty("checkpointRevision").GetInt64());
        }

        // 2. Migrate offline SQLite backup into dedicated PostgreSQL schema via CLI.
        var sourceHashBefore = await ComputeFileSha256Async(sqliteScope.DatabasePath);
        var pgConfigValues = new Dictionary<string, string?>
        {
            ["CampaignPersistence:Provider"] = "postgresql",
            ["CampaignPersistence:PostgresConnectionString"] = pgScope.BaseConnectionString,
            ["CampaignPersistence:PostgresSchema"] = pgScope.Schema
        };

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exitCode = await CheckpointMigrationCli.RunAsync(
                new[] { "--source-backup", sqliteScope.DatabasePath, "--apply" },
                BuildConfig(pgConfigValues),
                stdout,
                stderr);

            Assert.Equal(CheckpointMigrationCli.ExitCodeSuccess, exitCode);
            Assert.Empty(stderr.ToString());

            var outText = stdout.ToString();
            Assert.DoesNotContain(host.RecoveryProof, outText, StringComparison.Ordinal);
            Assert.DoesNotContain(member.RecoveryProof, outText, StringComparison.Ordinal);
            Assert.DoesNotContain(MemberRecoveryProofs.Verifier(host.RecoveryProof), outText, StringComparison.Ordinal);
            Assert.DoesNotContain(MemberRecoveryProofs.Verifier(member.RecoveryProof), outText, StringComparison.Ordinal);
            AssertSanitizedOutput(outText, pgScope.BaseConnectionString, sqliteScope.DatabasePath);
        }

        // 3. Start brand-new application wired solely to PostgreSQL and resume with ORIGINAL SQLite recovery proofs.
        using (var pgApp = StartWithConfig(pgConfigValues))
        using (var client = pgApp.CreateClient())
        {
            Assert.IsType<PostgresCampaignCheckpointRepository>(
                pgApp.Services.GetRequiredService<ICampaignCheckpointRepository>());

            var resumePath = $"/api/campaigns/{campaignId:D}/resume";

            // Non-host member cannot open room before host resumes.
            using var memberEarly = await client.PostAsJsonAsync(resumePath, new { recoveryProof = member.RecoveryProof });
            Assert.Equal(
                CheckpointErrorCodes.HostMustResume,
                (await ReadJsonAsync(memberEarly, HttpStatusCode.Conflict)).GetProperty("code").GetString());

            // Host resumes with original SQLite recovery proof (advances checkpoint revision 2 -> 3).
            using var hostResume = await client.PostAsJsonAsync(resumePath, new { recoveryProof = host.RecoveryProof });
            var resumedHost = await ReadResumedAsync(hostResume, host);

            // Replaying original consumed host proof is rejected.
            using var hostReplay = await client.PostAsJsonAsync(resumePath, new { recoveryProof = host.RecoveryProof });
            Assert.Equal(HttpStatusCode.Unauthorized, hostReplay.StatusCode);

            // Member resumes with original SQLite recovery proof (advances checkpoint revision 3 -> 4).
            using var memberResume = await client.PostAsJsonAsync(resumePath, new { recoveryProof = member.RecoveryProof });
            var resumedMember = await ReadResumedAsync(memberResume, member);

            // Verify pinned scenario SHA-256, scene state, and private clue isolation.
            using var hostGame = await SendAsync(client, HttpMethod.Get, $"/api/rooms/{host.RoomId:D}/game", resumedHost);
            var hostProjection = await ReadJsonAsync(hostGame, HttpStatusCode.OK);
            Assert.Equal(
                pinned.ContentSha256,
                hostProjection.GetProperty("scenario").GetProperty("scenarioRef").GetProperty("contentSha256").GetString());
            Assert.Equal(
                "clock-stairwell",
                hostProjection.GetProperty("scenario").GetProperty("currentScene").GetProperty("sceneId").GetString());
            Assert.Empty(hostProjection.GetProperty("scenario").GetProperty("viewerDiscoveredClues").EnumerateArray());

            using var memberGame = await SendAsync(client, HttpMethod.Get, $"/api/rooms/{host.RoomId:D}/game", resumedMember);
            var memberProjection = await ReadJsonAsync(memberGame, HttpStatusCode.OK);
            Assert.Equal(
                "clue-torn-log",
                Assert.Single(memberProjection.GetProperty("scenario").GetProperty("viewerDiscoveredClues").EnumerateArray())
                    .GetProperty("clueId").GetString());

            // Saving next checkpoint on PostgreSQL succeeds cleanly (rev 4 -> rev 5).
            using var savedNext = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/rooms/{host.RoomId:D}/checkpoint?expectedCheckpointRevision=4",
                resumedHost);
            Assert.Equal(5, (await ReadJsonAsync(savedNext, HttpStatusCode.OK)).GetProperty("checkpointRevision").GetInt64());
        }

        Assert.Equal(sourceHashBefore, await ComputeFileSha256Async(sqliteScope.DatabasePath));
    }

    [PostgresFact]
    public async Task TargetNonEmptyAndConcurrentSaveRace_RejectedFailClosedWithoutAutoDeletion()
    {
        using var srcDir = new IsolatedTempDirectoryScope("trpg-p6a-mig-nonempty");
        var sourcePath = Path.Combine(srcDir.DirectoryPath, "backup.sqlite");
        await SeedSampleCampaignsAsync(sourcePath);

        // 1. Already populated target rejects both dry-run and apply without deleting existing data.
        await using (var pgScope = await PostgresTestDatabaseScope.CreateAsync("trpg_p6a_mig_ne"))
        {
            var repo = pgScope.CreateRepository();
            Assert.True((await repo.InitializeAsync()).IsSuccess);

            var existingCampaign = PersistenceTestSamples.CreateValidEnvelope(checkpointRevision: 1);
            Assert.True((await repo.SaveAsync(existingCampaign, expectedCheckpointRevision: 0)).IsSuccess);

            var migrator = new SqliteToPostgresCheckpointMigrator(pgScope.CreateOptions());

            var dryResult = await migrator.DryRunAsync(sourcePath);
            Assert.False(dryResult.IsSuccess);
            Assert.Equal(CheckpointMigrationErrorCode.TargetNotEmpty, dryResult.Error);
            Assert.False(dryResult.Committed);

            var applyResult = await migrator.ApplyAsync(sourcePath);
            Assert.False(applyResult.IsSuccess);
            Assert.Equal(CheckpointMigrationErrorCode.TargetNotEmpty, applyResult.Error);
            Assert.False(applyResult.Committed);

            // Existing campaign remains completely untouched.
            var loaded = await repo.LoadLatestAsync(existingCampaign.CampaignId);
            Assert.True(loaded.IsSuccess, loaded.ErrorCode);
            Assert.Equal(1, await CountPostgresRowsAsync(pgScope, "campaign_checkpoints"));
        }

        // 2. Concurrent write race: an uncommitted writer commits while migrator waits on EXCLUSIVE table lock;
        //    migrator observes the committed row under lock and fails closed with TargetNotEmpty.
        await using (var raceScope = await PostgresTestDatabaseScope.CreateAsync("trpg_p6a_mig_race"))
        {
            var repo = raceScope.CreateRepository();
            Assert.True((await repo.InitializeAsync()).IsSuccess);

            var concurrentEnvelope = PersistenceTestSamples.CreateValidEnvelope(checkpointRevision: 1);
            var encoded = CheckpointCodec.Encode(concurrentEnvelope);
            Assert.True(encoded.IsSuccess);

            var builder = new NpgsqlConnectionStringBuilder(raceScope.BaseConnectionString)
            {
                SearchPath = raceScope.Schema
            };
            await using var racerConn = new NpgsqlConnection(builder.ConnectionString);
            await racerConn.OpenAsync();
            await using var racerTx = await racerConn.BeginTransactionAsync();

            await using (var insertCmd = racerConn.CreateCommand())
            {
                insertCmd.Transaction = racerTx;
                insertCmd.CommandText = $"""
                    INSERT INTO "{raceScope.Schema}"."campaign_checkpoints" (
                        campaign_id, room_id, schema_version, checkpoint_revision, game_revision, room_revision,
                        scenario_id, scenario_version, scenario_sha256, created_at_utc, updated_at_utc,
                        payload_utf8, payload_sha256, payload_bytes
                    ) VALUES (
                        @cid, @rid, @sv, 1, @gr, @rr,
                        NULL, NULL, NULL, @cat, @uat,
                        @payload, @sha, @bytes
                    );
                    """;
                insertCmd.Parameters.AddWithValue("cid", concurrentEnvelope.CampaignId.ToString("D"));
                insertCmd.Parameters.AddWithValue("rid", concurrentEnvelope.RoomId.ToString("D"));
                insertCmd.Parameters.AddWithValue("sv", concurrentEnvelope.SchemaVersion);
                insertCmd.Parameters.AddWithValue("gr", concurrentEnvelope.GameRevision);
                insertCmd.Parameters.AddWithValue("rr", concurrentEnvelope.RoomRevision);
                insertCmd.Parameters.AddWithValue("cat", CampaignCheckpointStorageSupport.FormatUtc(concurrentEnvelope.CreatedAtUtc));
                insertCmd.Parameters.AddWithValue("uat", CampaignCheckpointStorageSupport.FormatUtc(concurrentEnvelope.UpdatedAtUtc));
                insertCmd.Parameters.AddWithValue("payload", encoded.Value!.ToByteArray());
                insertCmd.Parameters.AddWithValue("sha", encoded.Value.PayloadSha256);
                insertCmd.Parameters.AddWithValue("bytes", encoded.Value.PayloadBytes);
                await insertCmd.ExecuteNonQueryAsync();
            }

            var migrator = new SqliteToPostgresCheckpointMigrator(raceScope.CreateOptions());
            var applyTask = migrator.ApplyAsync(sourcePath);

            // Give the migrator time to reach LOCK TABLE ... IN EXCLUSIVE MODE while racerTx holds ROW EXCLUSIVE.
            await Task.Delay(200);
            Assert.False(applyTask.IsCompleted);

            await racerTx.CommitAsync();

            var raceResult = await applyTask;
            Assert.False(raceResult.IsSuccess);
            Assert.Equal(CheckpointMigrationErrorCode.TargetNotEmpty, raceResult.Error);
            Assert.False(raceResult.Committed);
            Assert.Equal(CheckpointMigrationCommitState.RolledBack, raceResult.CommitState);

            // Concurrent row preserved, zero migrated rows written.
            Assert.Equal(1, await CountPostgresRowsAsync(raceScope, "campaign_checkpoints"));
            var loadedConcurrent = await repo.LoadLatestAsync(concurrentEnvelope.CampaignId);
            Assert.True(loadedConcurrent.IsSuccess, loadedConcurrent.ErrorCode);
        }
    }

    [PostgresFact]
    public async Task SourceCorruptionAndPreCommitFailure_AtomicRollbackWithoutAutoDeletion()
    {
        using var srcDir = new IsolatedTempDirectoryScope("trpg-p6a-mig-rollback");
        var validPath = Path.Combine(srcDir.DirectoryPath, "valid.sqlite");
        await SeedSampleCampaignsAsync(validPath);

        // 1. Corrupted source backup fails before touching PostgreSQL (0 tables created in empty schema).
        var corruptPath = Path.Combine(srcDir.DirectoryPath, "corrupt.sqlite");
        File.Copy(validPath, corruptPath);
        await ExecuteSqliteAsync(
            corruptPath,
            "UPDATE campaign_checkpoints SET payload_sha256 = 'ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff';");

        await using (var cleanScope = await PostgresTestDatabaseScope.CreateAsync("trpg_p6a_mig_corrupt"))
        {
            var migrator = new SqliteToPostgresCheckpointMigrator(cleanScope.CreateOptions());
            var corruptRes = await migrator.ApplyAsync(corruptPath);

            Assert.False(corruptRes.IsSuccess);
            Assert.Equal(CheckpointMigrationErrorCode.SourceCorrupted, corruptRes.Error);
            Assert.False(corruptRes.Committed);
            Assert.Equal(CheckpointMigrationCommitState.NotAttempted, corruptRes.CommitState);
            Assert.Equal(0, await CountTablesInPostgresSchemaAsync(cleanScope));
        }

        // 2. Pre-commit failure inside PostgreSQL transaction rolls back all rows atomically without auto-deleting tables.
        await using (var rollbackScope = await PostgresTestDatabaseScope.CreateAsync("trpg_p6a_mig_txrb"))
        {
            Assert.True((await rollbackScope.CreateRepository().InitializeAsync()).IsSuccess);

            var migrator = new SqliteToPostgresCheckpointMigrator(rollbackScope.CreateOptions())
            {
                BeforeCommitHook = _ => throw new InvalidOperationException("Simulated pre-commit storage failure")
            };

            var failed = await migrator.ApplyAsync(validPath);
            Assert.False(failed.IsSuccess);
            Assert.Equal(CheckpointMigrationErrorCode.TargetUnavailable, failed.Error);
            Assert.False(failed.Committed);
            Assert.Equal(CheckpointMigrationCommitState.RolledBack, failed.CommitState);
            Assert.True(failed.SourceUnchanged);
            Assert.False(failed.VerificationPassed);

            // Schema tables remain intact (no auto-deletion) and 0 rows were committed.
            Assert.Equal(3, await CountTablesInPostgresSchemaAsync(rollbackScope));
            Assert.Equal(0, await CountPostgresRowsAsync(rollbackScope, "campaign_checkpoints"));
            Assert.Equal(0, await CountPostgresRowsAsync(rollbackScope, "campaign_checkpoint_revisions"));

            // Re-running after clearing the simulated fault succeeds cleanly.
            migrator.BeforeCommitHook = null;
            var retry = await migrator.ApplyAsync(validPath);
            Assert.True(retry.IsSuccess, retry.ErrorCode);
            Assert.True(retry.Committed);
            Assert.True(retry.VerificationPassed);
            Assert.Equal(2, await CountPostgresRowsAsync(rollbackScope, "campaign_checkpoints"));
            Assert.Equal(4, await CountPostgresRowsAsync(rollbackScope, "campaign_checkpoint_revisions"));
        }
    }

    [PostgresFact]
    public async Task VerifyOnly_ValidatesMigratedTargetAndDetectsMetadataOrHistoryDrift()
    {
        using var srcDir = new IsolatedTempDirectoryScope("trpg-p6a-mig-verify");
        var sourcePath = Path.Combine(srcDir.DirectoryPath, "backup.sqlite");
        var seededCampaignId = await SeedSampleCampaignsAsync(sourcePath);

        await using var pgScope = await PostgresTestDatabaseScope.CreateAsync("trpg_p6a_mig_verify");
        var pgConfig = BuildPostgresConfig(pgScope);

        // Verify-only on uninitialized 0-table schema fails closed without creating tables.
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exitCode = await CheckpointMigrationCli.RunAsync(
                new[] { "--source-backup", sourcePath, "--verify-only" },
                pgConfig,
                stdout,
                stderr);

            Assert.Equal(CheckpointMigrationCli.ExitCodeFailure, exitCode);
            using var doc = JsonDocument.Parse(stderr.ToString());
            Assert.Equal(
                CheckpointMigrationErrorCodes.TargetSchemaIncompatible,
                doc.RootElement.GetProperty("errorCode").GetString());
            Assert.Equal(0, await CountTablesInPostgresSchemaAsync(pgScope));
        }

        // Apply migration.
        var migrator = new SqliteToPostgresCheckpointMigrator(pgScope.CreateOptions());
        var applied = await migrator.ApplyAsync(sourcePath);
        Assert.True(applied.IsSuccess, applied.ErrorCode);

        // Verify-only succeeds with identical manifest SHA-256 and Committed = false.
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exitCode = await CheckpointMigrationCli.RunAsync(
                new[] { "--source-backup", sourcePath, "--verify-only" },
                pgConfig,
                stdout,
                stderr);

            Assert.Equal(CheckpointMigrationCli.ExitCodeSuccess, exitCode);
            Assert.Empty(stderr.ToString());

            using var doc = JsonDocument.Parse(stdout.ToString());
            var root = doc.RootElement;
            Assert.True(root.GetProperty("success").GetBoolean());
            Assert.Equal("verify-only", root.GetProperty("mode").GetString());
            Assert.False(root.GetProperty("committed").GetBoolean());
            Assert.Equal("not_attempted", root.GetProperty("commitState").GetString());
            Assert.True(root.GetProperty("verificationPassed").GetBoolean());
            Assert.Equal(applied.SourceManifestSha256, root.GetProperty("targetManifestSha256").GetString());
        }

        // Tamper a metadata column in PostgreSQL -> verify-only fails closed without deleting rows.
        await pgScope.ExecuteRawSqlAsync(
            "UPDATE campaign_checkpoints SET game_revision = game_revision + 1 WHERE campaign_id = @id;",
            ("id", seededCampaignId.ToString("D")));

        var metaDrift = await migrator.VerifyOnlyAsync(sourcePath);
        Assert.False(metaDrift.IsSuccess);
        Assert.Equal(CheckpointMigrationErrorCode.VerificationMismatch, metaDrift.Error);
        Assert.False(metaDrift.VerificationPassed);
        Assert.Equal(2, await CountPostgresRowsAsync(pgScope, "campaign_checkpoints"));

        // Restore metadata, then delete one retained revision row -> verify-only detects history drift.
        await pgScope.ExecuteRawSqlAsync(
            "UPDATE campaign_checkpoints SET game_revision = game_revision - 1 WHERE campaign_id = @id;",
            ("id", seededCampaignId.ToString("D")));
        await pgScope.ExecuteRawSqlAsync(
            "DELETE FROM campaign_checkpoint_revisions WHERE campaign_id = @id AND checkpoint_revision = 1;",
            ("id", seededCampaignId.ToString("D")));

        var historyDrift = await migrator.VerifyOnlyAsync(sourcePath);
        Assert.False(historyDrift.IsSuccess);
        Assert.Equal(CheckpointMigrationErrorCode.VerificationMismatch, historyDrift.Error);
        Assert.False(historyDrift.VerificationPassed);
    }

    [PostgresFact]
    public async Task SchemaIsolation_RejectsUnsafeForeignMissingSchemasAndProtectsSiblingSchema()
    {
        using var srcDir = new IsolatedTempDirectoryScope("trpg-p6a-mig-iso");
        var sourcePath = Path.Combine(srcDir.DirectoryPath, "backup.sqlite");
        var migratedCampaignId = await SeedSampleCampaignsAsync(sourcePath);

        await using var scopeA = await PostgresTestDatabaseScope.CreateAsync("trpg_p6a_mig_isoa");
        await using var scopeB = await PostgresTestDatabaseScope.CreateAsync("trpg_p6a_mig_isob");
        await using var foreignScope = await PostgresTestDatabaseScope.CreateAsync("trpg_p6a_mig_for");

        // 1. Unsafe public schema rejected before touching database.
        var publicMigrator = new SqliteToPostgresCheckpointMigrator(
            scopeA.CreateOptions(overrideSchema: "public"));
        var publicRes = await publicMigrator.ApplyAsync(sourcePath);
        Assert.False(publicRes.IsSuccess);
        Assert.Equal(CheckpointMigrationErrorCode.TargetSchemaUnsafe, publicRes.Error);

        // 2. Nonexistent schema fails closed without creating it.
        var missingSchema = $"trpg_p6a_mig_missing_{Guid.NewGuid():N}";
        var missingMigrator = new SqliteToPostgresCheckpointMigrator(
            scopeA.CreateOptions(overrideSchema: missingSchema));
        var missingRes = await missingMigrator.ApplyAsync(sourcePath);
        Assert.False(missingRes.IsSuccess);
        Assert.Equal(CheckpointMigrationErrorCode.TargetSchemaIncompatible, missingRes.Error);

        // 3. Schema with unrelated foreign table rejected (both standalone and mixed with checkpoint tables).
        await foreignScope.ExecuteRawSqlAsync("CREATE TABLE unrelated_app_data (id INTEGER PRIMARY KEY, note TEXT);");
        var foreignMigrator = new SqliteToPostgresCheckpointMigrator(foreignScope.CreateOptions());
        var foreignRes = await foreignMigrator.ApplyAsync(sourcePath);
        Assert.False(foreignRes.IsSuccess);
        Assert.Equal(CheckpointMigrationErrorCode.TargetSchemaUnsafe, foreignRes.Error);
        Assert.Equal(1, await CountTablesInPostgresSchemaAsync(foreignScope));

        await using var mixedScope = await PostgresTestDatabaseScope.CreateAsync("trpg_p6a_mig_mix");
        Assert.True((await mixedScope.CreateRepository().InitializeAsync()).IsSuccess);
        await mixedScope.ExecuteRawSqlAsync("CREATE TABLE unrelated_app_data (id INTEGER PRIMARY KEY, note TEXT);");
        var mixedMigrator = new SqliteToPostgresCheckpointMigrator(mixedScope.CreateOptions());
        var mixedRes = await mixedMigrator.ApplyAsync(sourcePath);
        Assert.False(mixedRes.IsSuccess);
        Assert.Equal(CheckpointMigrationErrorCode.TargetSchemaUnsafe, mixedRes.Error);
        Assert.Equal(4, await CountTablesInPostgresSchemaAsync(mixedScope));

        // 4. Sibling schema isolation: populate scopeA with Campaign X, migrate SQLite into scopeB.
        var repoA = scopeA.CreateRepository();
        Assert.True((await repoA.InitializeAsync()).IsSuccess);
        var siblingCampaign = PersistenceTestSamples.CreateValidEnvelope(checkpointRevision: 1);
        Assert.True((await repoA.SaveAsync(siblingCampaign, expectedCheckpointRevision: 0)).IsSuccess);

        var migratorB = new SqliteToPostgresCheckpointMigrator(scopeB.CreateOptions());
        var applyB = await migratorB.ApplyAsync(sourcePath);
        Assert.True(applyB.IsSuccess, applyB.ErrorCode);

        // Verify scopeA still has ONLY siblingCampaign, and scopeB has ONLY migrated campaigns.
        var listedA = await repoA.ListCampaignsAsync(10);
        Assert.True(listedA.IsSuccess, listedA.ErrorCode);
        Assert.Equal(siblingCampaign.CampaignId, Assert.Single(listedA.Value!).CampaignId);
        Assert.Equal(CheckpointErrorCode.NotFound, (await repoA.LoadLatestAsync(migratedCampaignId)).Error);

        var repoB = scopeB.CreateRepository();
        var listedB = await repoB.ListCampaignsAsync(10);
        Assert.True(listedB.IsSuccess, listedB.ErrorCode);
        Assert.Equal(2, listedB.Value!.Count);
        Assert.Equal(CheckpointErrorCode.NotFound, (await repoB.LoadLatestAsync(siblingCampaign.CampaignId)).Error);
    }

    private static async Task<Guid> SeedSampleCampaignsAsync(string sqlitePath)
    {
        var repo = new SqliteCampaignCheckpointRepository(new CampaignPersistenceOptions(sqlitePath));
        Assert.True((await repo.InitializeAsync()).IsSuccess);

        var scenarioRef = new CheckpointScenarioRef(
            "warehouse-mystery",
            version: 1,
            PersistenceTestSamples.SampleScenarioSha256);

        var campaign1Id = Guid.NewGuid();
        var campaign2Id = Guid.NewGuid();

        var c1Rev1 = PersistenceTestSamples.CreateValidEnvelope(
            campaignId: campaign1Id,
            checkpointRevision: 1,
            roomRevision: 2,
            gameRevision: 5,
            includeCharacterSheets: true,
            scenarioRef: scenarioRef);
        Assert.True((await repo.SaveAsync(c1Rev1, expectedCheckpointRevision: 0)).IsSuccess);

        var c1Rev2 = PersistenceTestSamples.AdvanceRevision(
            c1Rev1,
            nextCheckpointRevision: 2,
            nextGameRevision: 6,
            nextRoomRevision: 3,
            appendedNarrative: "样本一第二版叙事");
        Assert.True((await repo.SaveAsync(c1Rev2, expectedCheckpointRevision: 1)).IsSuccess);

        var c1Rev3 = PersistenceTestSamples.AdvanceRevision(
            c1Rev2,
            nextCheckpointRevision: 3,
            nextGameRevision: 7,
            nextRoomRevision: 4,
            appendedNarrative: "样本一第三版叙事");
        Assert.True((await repo.SaveAsync(c1Rev3, expectedCheckpointRevision: 2)).IsSuccess);

        var c2Rev1 = PersistenceTestSamples.CreateValidEnvelope(
            campaignId: campaign2Id,
            checkpointRevision: 1,
            roomRevision: 3,
            gameRevision: 5);
        Assert.True((await repo.SaveAsync(c2Rev1, expectedCheckpointRevision: 0)).IsSuccess);

        return c1Rev1.CampaignId;
    }

    private static IConfiguration BuildPostgresConfig(PostgresTestDatabaseScope scope) =>
        BuildConfig(new Dictionary<string, string?>
        {
            ["CampaignPersistence:Provider"] = "postgresql",
            ["CampaignPersistence:PostgresConnectionString"] = scope.BaseConnectionString,
            ["CampaignPersistence:PostgresSchema"] = scope.Schema
        });

    private static IConfiguration BuildConfig(Dictionary<string, string?> values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

    private static void AssertSanitizedOutput(string output, string pgConnectionString, string sourcePath)
    {
        var parsed = new NpgsqlConnectionStringBuilder(pgConnectionString);
        if (!string.IsNullOrEmpty(parsed.Password))
        {
            Assert.DoesNotContain(parsed.Password, output, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(pgConnectionString, output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(sourcePath, output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("运输单据", output, StringComparison.Ordinal);
        Assert.DoesNotContain("装卸区", output, StringComparison.Ordinal);
        Assert.DoesNotContain("样本一", output, StringComparison.Ordinal);
        Assert.DoesNotContain("战役A第", output, StringComparison.Ordinal);
    }

    private static async Task<string> ComputeFileSha256Async(string path)
    {
        await using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = await SHA256.HashDataAsync(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task<int> CountTablesInPostgresSchemaAsync(PostgresTestDatabaseScope scope)
    {
        await using var conn = new NpgsqlConnection(scope.BaseConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*)
            FROM pg_catalog.pg_class c
            JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = @schema
              AND c.relkind IN ('r', 'p');
            """;
        cmd.Parameters.AddWithValue("schema", scope.Schema);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    private static async Task<long> CountPostgresRowsAsync(PostgresTestDatabaseScope scope, string tableName)
    {
        await using var conn = new NpgsqlConnection(scope.BaseConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM \"{scope.Schema}\".\"{tableName}\";";
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    private static async Task ExecuteSqliteAsync(string databasePath, string sql)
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
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<List<RawLatestRow>> ReadSqliteRawLatestRowsAsync(string databasePath)
    {
        var rows = new List<RawLatestRow>();
        var connString = new SqliteConnectionStringBuilder
        {
            DataSource = $"{new Uri(Path.GetFullPath(databasePath)).AbsoluteUri}?mode=ro&immutable=1",
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();
        await using var conn = new SqliteConnection(connString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT campaign_id, room_id, schema_version, checkpoint_revision, game_revision, room_revision,
                   scenario_id, scenario_version, scenario_sha256, created_at_utc, updated_at_utc,
                   payload_utf8, payload_sha256, payload_bytes
            FROM campaign_checkpoints
            ORDER BY campaign_id ASC;
            """;
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new RawLatestRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetInt64(3),
                reader.GetInt64(4),
                reader.GetInt64(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetInt32(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.GetString(9),
                reader.GetString(10),
                reader.GetFieldValue<byte[]>(11),
                reader.GetString(12),
                reader.GetInt32(13)));
        }

        return rows;
    }

    private static async Task<List<RawRevisionRow>> ReadSqliteRawRevisionRowsAsync(string databasePath)
    {
        var rows = new List<RawRevisionRow>();
        var connString = new SqliteConnectionStringBuilder
        {
            DataSource = $"{new Uri(Path.GetFullPath(databasePath)).AbsoluteUri}?mode=ro&immutable=1",
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();
        await using var conn = new SqliteConnection(connString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT campaign_id, checkpoint_revision, room_id, schema_version, game_revision, room_revision,
                   created_at_utc, updated_at_utc, payload_utf8, payload_sha256, payload_bytes
            FROM campaign_checkpoint_revisions
            ORDER BY campaign_id ASC, checkpoint_revision ASC;
            """;
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new RawRevisionRow(
                reader.GetString(0),
                reader.GetInt64(1),
                reader.GetString(2),
                reader.GetInt32(3),
                reader.GetInt64(4),
                reader.GetInt64(5),
                reader.GetString(6),
                reader.GetString(7),
                reader.GetFieldValue<byte[]>(8),
                reader.GetString(9),
                reader.GetInt32(10)));
        }

        return rows;
    }

    private static async Task<List<RawLatestRow>> ReadPostgresRawLatestRowsAsync(PostgresTestDatabaseScope scope)
    {
        var rows = new List<RawLatestRow>();
        await using var conn = new NpgsqlConnection(scope.BaseConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT campaign_id, room_id, schema_version, checkpoint_revision, game_revision, room_revision,
                   scenario_id, scenario_version, scenario_sha256, created_at_utc, updated_at_utc,
                   payload_utf8, payload_sha256, payload_bytes
            FROM "{scope.Schema}"."campaign_checkpoints"
            ORDER BY campaign_id COLLATE "C" ASC;
            """;
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new RawLatestRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetInt64(3),
                reader.GetInt64(4),
                reader.GetInt64(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetInt32(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.GetString(9),
                reader.GetString(10),
                reader.GetFieldValue<byte[]>(11),
                reader.GetString(12),
                reader.GetInt32(13)));
        }

        return rows;
    }

    private static async Task<List<RawRevisionRow>> ReadPostgresRawRevisionRowsAsync(PostgresTestDatabaseScope scope)
    {
        var rows = new List<RawRevisionRow>();
        await using var conn = new NpgsqlConnection(scope.BaseConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT campaign_id, checkpoint_revision, room_id, schema_version, game_revision, room_revision,
                   created_at_utc, updated_at_utc, payload_utf8, payload_sha256, payload_bytes
            FROM "{scope.Schema}"."campaign_checkpoint_revisions"
            ORDER BY campaign_id COLLATE "C" ASC, checkpoint_revision ASC;
            """;
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new RawRevisionRow(
                reader.GetString(0),
                reader.GetInt64(1),
                reader.GetString(2),
                reader.GetInt32(3),
                reader.GetInt64(4),
                reader.GetInt64(5),
                reader.GetString(6),
                reader.GetString(7),
                reader.GetFieldValue<byte[]>(8),
                reader.GetString(9),
                reader.GetInt32(10)));
        }

        return rows;
    }

    private static void AssertRawLatestEqual(RawLatestRow expected, RawLatestRow actual)
    {
        Assert.Equal(expected.CampaignId, actual.CampaignId);
        Assert.Equal(expected.RoomId, actual.RoomId);
        Assert.Equal(expected.SchemaVersion, actual.SchemaVersion);
        Assert.Equal(expected.CheckpointRevision, actual.CheckpointRevision);
        Assert.Equal(expected.GameRevision, actual.GameRevision);
        Assert.Equal(expected.RoomRevision, actual.RoomRevision);
        Assert.Equal(expected.ScenarioId, actual.ScenarioId);
        Assert.Equal(expected.ScenarioVersion, actual.ScenarioVersion);
        Assert.Equal(expected.ScenarioSha256, actual.ScenarioSha256);
        Assert.Equal(expected.CreatedAtUtc, actual.CreatedAtUtc);
        Assert.Equal(expected.UpdatedAtUtc, actual.UpdatedAtUtc);
        Assert.Equal(expected.PayloadSha256, actual.PayloadSha256);
        Assert.Equal(expected.PayloadBytes, actual.PayloadBytes);
        Assert.Equal(expected.PayloadUtf8, actual.PayloadUtf8);
    }

    private static void AssertRawRevisionEqual(RawRevisionRow expected, RawRevisionRow actual)
    {
        Assert.Equal(expected.CampaignId, actual.CampaignId);
        Assert.Equal(expected.CheckpointRevision, actual.CheckpointRevision);
        Assert.Equal(expected.RoomId, actual.RoomId);
        Assert.Equal(expected.SchemaVersion, actual.SchemaVersion);
        Assert.Equal(expected.GameRevision, actual.GameRevision);
        Assert.Equal(expected.RoomRevision, actual.RoomRevision);
        Assert.Equal(expected.CreatedAtUtc, actual.CreatedAtUtc);
        Assert.Equal(expected.UpdatedAtUtc, actual.UpdatedAtUtc);
        Assert.Equal(expected.PayloadSha256, actual.PayloadSha256);
        Assert.Equal(expected.PayloadBytes, actual.PayloadBytes);
        Assert.Equal(expected.PayloadUtf8, actual.PayloadUtf8);
    }

    private static WebApplicationFactory<Program> StartWithConfig(Dictionary<string, string?> configValues) =>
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

    private sealed record RawLatestRow(
        string CampaignId,
        string RoomId,
        int SchemaVersion,
        long CheckpointRevision,
        long GameRevision,
        long RoomRevision,
        string? ScenarioId,
        int? ScenarioVersion,
        string? ScenarioSha256,
        string CreatedAtUtc,
        string UpdatedAtUtc,
        byte[] PayloadUtf8,
        string PayloadSha256,
        int PayloadBytes);

    private sealed record RawRevisionRow(
        string CampaignId,
        long CheckpointRevision,
        string RoomId,
        int SchemaVersion,
        long GameRevision,
        long RoomRevision,
        string CreatedAtUtc,
        string UpdatedAtUtc,
        byte[] PayloadUtf8,
        string PayloadSha256,
        int PayloadBytes);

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
