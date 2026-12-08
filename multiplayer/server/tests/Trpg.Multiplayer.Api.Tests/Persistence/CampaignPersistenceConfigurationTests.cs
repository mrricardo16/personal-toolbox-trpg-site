using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Trpg.Multiplayer.Api.Persistence;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Persistence;

public sealed class CampaignPersistenceConfigurationTests
{
    private const string SamplePostgresConn =
        "Host=127.0.0.1;Port=5432;Database=trpg_test_db;Username=trpg_user;Password=SUPER_SECRET_PG_PASS_9981";

    [Fact]
    public void Resolve_NoPersistenceSettings_ReturnsNoneAndRegistersNoRepository()
    {
        var config = BuildConfig(new Dictionary<string, string?>());
        var resolution = CampaignPersistenceConfiguration.Resolve(config);

        Assert.Equal(CampaignPersistenceProviderKind.None, resolution.ProviderKind);
        Assert.Null(resolution.SqliteOptions);
        Assert.Null(resolution.PostgresOptions);

        var services = new ServiceCollection();
        services.AddConfiguredCampaignPersistence(config);
        using var provider = services.BuildServiceProvider();
        Assert.Null(provider.GetService<ICampaignCheckpointRepository>());
    }

    [Fact]
    public void Resolve_DatabasePathOnly_PreservesDefaultSqliteProvider()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"trpg-cfg-{Guid.NewGuid():N}.sqlite");
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["CampaignPersistence:DatabasePath"] = dbPath
        });

        var resolution = CampaignPersistenceConfiguration.Resolve(config);

        Assert.Equal(CampaignPersistenceProviderKind.Sqlite, resolution.ProviderKind);
        Assert.NotNull(resolution.SqliteOptions);
        Assert.Equal(Path.GetFullPath(dbPath), resolution.SqliteOptions!.DatabasePath);
        Assert.Equal(CheckpointProtocol.DefaultRetainedRevisionsPerCampaign, resolution.SqliteOptions.MaxRetainedRevisionsPerCampaign);
        Assert.Equal(CheckpointProtocol.DefaultBusyTimeoutMilliseconds, resolution.SqliteOptions.BusyTimeoutMilliseconds);
        Assert.Null(resolution.PostgresOptions);

        var services = new ServiceCollection();
        services.AddConfiguredCampaignPersistence(config);
        using var provider = services.BuildServiceProvider();
        Assert.IsType<SqliteCampaignCheckpointRepository>(provider.GetRequiredService<ICampaignCheckpointRepository>());
    }

    [Fact]
    public void Resolve_ExplicitSqliteProviderWithOptions_RegistersSqliteRepository()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"trpg-cfg-sqlite-{Guid.NewGuid():N}.sqlite");
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["CampaignPersistence:Provider"] = "sqlite",
            ["CampaignPersistence:DatabasePath"] = dbPath,
            ["CampaignPersistence:MaxRetainedRevisionsPerCampaign"] = "12",
            ["CampaignPersistence:BusyTimeoutMilliseconds"] = "2500"
        });

        var resolution = CampaignPersistenceConfiguration.Resolve(config);

        Assert.Equal(CampaignPersistenceProviderKind.Sqlite, resolution.ProviderKind);
        Assert.Equal(12, resolution.SqliteOptions!.MaxRetainedRevisionsPerCampaign);
        Assert.Equal(2500, resolution.SqliteOptions.BusyTimeoutMilliseconds);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("postgresql")]
    [InlineData("PostgreSQL")]
    [InlineData("postgres")]
    public void Resolve_ExplicitPostgresConfiguration_RegistersPostgresRepository(string? providerSetting)
    {
        var values = new Dictionary<string, string?>
        {
            ["CampaignPersistence:PostgresConnectionString"] = SamplePostgresConn,
            ["CampaignPersistence:PostgresSchema"] = "trpg_campaign_data",
            ["CampaignPersistence:MaxRetainedRevisionsPerCampaign"] = "16",
            ["CampaignPersistence:CommandTimeoutSeconds"] = "30"
        };
        if (providerSetting is not null)
        {
            values["CampaignPersistence:Provider"] = providerSetting;
        }

        var config = BuildConfig(values);
        var resolution = CampaignPersistenceConfiguration.Resolve(config);

        Assert.Equal(CampaignPersistenceProviderKind.PostgreSql, resolution.ProviderKind);
        Assert.Null(resolution.SqliteOptions);
        Assert.NotNull(resolution.PostgresOptions);
        Assert.Equal("trpg_campaign_data", resolution.PostgresOptions!.Schema);
        Assert.Equal(16, resolution.PostgresOptions.MaxRetainedRevisionsPerCampaign);
        Assert.Equal(30, resolution.PostgresOptions.CommandTimeoutSeconds);

        var services = new ServiceCollection();
        services.AddConfiguredCampaignPersistence(config);
        using var provider = services.BuildServiceProvider();
        var repo = provider.GetRequiredService<ICampaignCheckpointRepository>();
        Assert.IsType<PostgresCampaignCheckpointRepository>(repo);

        // Verify ToString() outputs never leak connection string, password, host, user, or database.
        var rendered = new[]
        {
            resolution.ToString(),
            resolution.PostgresOptions.ToString(),
            repo.ToString() ?? string.Empty
        };
        foreach (var text in rendered)
        {
            Assert.DoesNotContain("SUPER_SECRET_PG_PASS_9981", text, StringComparison.Ordinal);
            Assert.DoesNotContain("trpg_user", text, StringComparison.Ordinal);
            Assert.DoesNotContain("trpg_test_db", text, StringComparison.Ordinal);
            Assert.DoesNotContain("127.0.0.1", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Password", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Resolve_AmbiguousMixedOrUnsupportedProviderSettings_FailsClosedWithoutFallback()
    {
        var validSqlitePath = Path.Combine(Path.GetTempPath(), "ambiguous.sqlite");

        var invalidConfigs = new[]
        {
            // Both SQLite and PostgreSQL configured simultaneously (with or without Provider).
            new Dictionary<string, string?>
            {
                ["CampaignPersistence:DatabasePath"] = validSqlitePath,
                ["CampaignPersistence:PostgresConnectionString"] = SamplePostgresConn
            },
            new Dictionary<string, string?>
            {
                ["CampaignPersistence:Provider"] = "sqlite",
                ["CampaignPersistence:DatabasePath"] = validSqlitePath,
                ["CampaignPersistence:PostgresConnectionString"] = SamplePostgresConn
            },
            new Dictionary<string, string?>
            {
                ["CampaignPersistence:Provider"] = "postgresql",
                ["CampaignPersistence:DatabasePath"] = validSqlitePath,
                ["CampaignPersistence:PostgresConnectionString"] = SamplePostgresConn
            },
            // Missing target for explicit provider.
            new Dictionary<string, string?>
            {
                ["CampaignPersistence:Provider"] = "sqlite"
            },
            new Dictionary<string, string?>
            {
                ["CampaignPersistence:Provider"] = "postgresql"
            },
            // Cross-provider options mixed.
            new Dictionary<string, string?>
            {
                ["CampaignPersistence:DatabasePath"] = validSqlitePath,
                ["CampaignPersistence:PostgresSchema"] = "custom_schema"
            },
            new Dictionary<string, string?>
            {
                ["CampaignPersistence:DatabasePath"] = validSqlitePath,
                ["CampaignPersistence:CommandTimeoutSeconds"] = "20"
            },
            new Dictionary<string, string?>
            {
                ["CampaignPersistence:PostgresConnectionString"] = SamplePostgresConn,
                ["CampaignPersistence:BusyTimeoutMilliseconds"] = "3000"
            },
            // Invalid or empty provider names.
            new Dictionary<string, string?>
            {
                ["CampaignPersistence:Provider"] = ""
            },
            new Dictionary<string, string?>
            {
                ["CampaignPersistence:Provider"] = "mysql"
            },
            new Dictionary<string, string?>
            {
                ["CampaignPersistence:Provider"] = "redis"
            },
            // Incomplete settings without any storage target.
            new Dictionary<string, string?>
            {
                ["CampaignPersistence:PostgresSchema"] = "custom_schema"
            },
            new Dictionary<string, string?>
            {
                ["CampaignPersistence:CommandTimeoutSeconds"] = "15"
            },
            new Dictionary<string, string?>
            {
                ["CampaignPersistence:MaxRetainedRevisionsPerCampaign"] = "8"
            },
            // Unsupported key / typo / nested key.
            new Dictionary<string, string?>
            {
                ["CampaignPersistence:ConnectionString"] = SamplePostgresConn
            },
            new Dictionary<string, string?>
            {
                ["CampaignPersistence:DatabasePath:Nested"] = validSqlitePath
            },
            // Invalid integer option.
            new Dictionary<string, string?>
            {
                ["CampaignPersistence:PostgresConnectionString"] = SamplePostgresConn,
                ["CampaignPersistence:CommandTimeoutSeconds"] = "not-a-number"
            }
        };

        foreach (var values in invalidConfigs)
        {
            var ex = Assert.Throws<InvalidOperationException>(
                () => CampaignPersistenceConfiguration.Resolve(BuildConfig(values)));
            Assert.DoesNotContain("SUPER_SECRET_PG_PASS_9981", ex.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(validSqlitePath, ex.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PostgresOptionsValidation_RejectsInvalidConnectionStringsAndUnsafeSchemasWithoutSecretLeaks()
    {
        const string secretSentinel = "SECRET_CONN_PASS_7741";

        var malformed = Assert.Throws<ArgumentException>(() =>
            new PostgresCampaignPersistenceOptions($"NotAValidKey={secretSentinel};;;;=="));
        Assert.DoesNotContain(secretSentinel, malformed.Message, StringComparison.Ordinal);
        Assert.Null(malformed.InnerException);

        var missingHost = Assert.Throws<ArgumentException>(() =>
            new PostgresCampaignPersistenceOptions($"Database=trpg;Password={secretSentinel}"));
        Assert.DoesNotContain(secretSentinel, missingHost.Message, StringComparison.Ordinal);

        var missingDb = Assert.Throws<ArgumentException>(() =>
            new PostgresCampaignPersistenceOptions($"Host=127.0.0.1;Password={secretSentinel}"));
        Assert.DoesNotContain(secretSentinel, missingDb.Message, StringComparison.Ordinal);

        Assert.Throws<ArgumentException>(() => new PostgresCampaignPersistenceOptions("   "));
        Assert.Throws<ArgumentException>(() =>
            new PostgresCampaignPersistenceOptions($"Host=127.0.0.1;Database=trpg\nPassword={secretSentinel}"));

        // Unsafe, uppercase, multi-schema, or system schemas rejected.
        var badSchemas = new[] { "", " ", "Public", "pg_catalog", "pg_temp_1", "information_schema", "a,public", "bad-schema", "1starts_digit" };
        foreach (var badSchema in badSchemas)
        {
            Assert.Throws<ArgumentException>(() =>
                new PostgresCampaignPersistenceOptions(SamplePostgresConn, schema: badSchema));
        }

        // Ambiguous SearchPath vs explicit PostgresSchema rejected.
        Assert.Throws<ArgumentException>(() =>
            new PostgresCampaignPersistenceOptions(
                SamplePostgresConn + ";SearchPath=schema_a",
                schema: "schema_b"));

        // Multi-schema SearchPath in connection string rejected.
        Assert.Throws<ArgumentException>(() =>
            new PostgresCampaignPersistenceOptions(SamplePostgresConn + ";SearchPath=schema_a,public"));

        // Matching SearchPath + explicit schema is accepted.
        var matched = new PostgresCampaignPersistenceOptions(
            SamplePostgresConn + ";SearchPath=schema_a",
            schema: "schema_a");
        Assert.Equal("schema_a", matched.Schema);

        // Bounds checks.
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new PostgresCampaignPersistenceOptions(SamplePostgresConn, maxRetainedRevisionsPerCampaign: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new PostgresCampaignPersistenceOptions(SamplePostgresConn, commandTimeoutSeconds: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new PostgresCampaignPersistenceOptions(SamplePostgresConn, commandTimeoutSeconds: 121));
    }

    [Fact]
    public void PostgresSqlStateClassification_DistinguishesExpectedCreateConflictFromStorageFaults()
    {
        // Only 23505 on campaign_checkpoints primary key during create (expected == 0) is an expected duplicate create conflict.
        Assert.True(PostgresCampaignCheckpointRepository.IsExpectedDuplicateCreateConflict(
            new PostgresFaultInfo("23505", "campaign_checkpoints", "pk_campaign_checkpoints"),
            expectedCheckpointRevision: 0));
        Assert.True(PostgresCampaignCheckpointRepository.IsExpectedDuplicateCreateConflict(
            new PostgresFaultInfo("23505", "campaign_checkpoints", "campaign_checkpoints_pkey"),
            expectedCheckpointRevision: 0));

        // Never classify update-path unique violations or history-table/other constraints as AlreadyExists.
        Assert.False(PostgresCampaignCheckpointRepository.IsExpectedDuplicateCreateConflict(
            new PostgresFaultInfo("23505", "campaign_checkpoints", "pk_campaign_checkpoints"),
            expectedCheckpointRevision: 1));
        Assert.False(PostgresCampaignCheckpointRepository.IsExpectedDuplicateCreateConflict(
            new PostgresFaultInfo("23505", "campaign_checkpoint_revisions", "pk_campaign_checkpoint_revisions"),
            expectedCheckpointRevision: 0));
        Assert.False(PostgresCampaignCheckpointRepository.IsExpectedDuplicateCreateConflict(
            new PostgresFaultInfo("23505", "campaign_checkpoints", "some_other_constraint"),
            expectedCheckpointRevision: 0));
        Assert.False(PostgresCampaignCheckpointRepository.IsExpectedDuplicateCreateConflict(
            new PostgresFaultInfo("23514", "campaign_checkpoints", "ck_campaign_checkpoints_checkpoint_revision"),
            expectedCheckpointRevision: 0));
        Assert.False(PostgresCampaignCheckpointRepository.IsExpectedDuplicateCreateConflict(
            new PostgresFaultInfo("P0001", "campaign_checkpoint_revisions", null),
            expectedCheckpointRevision: 0));

        // Schema-probe missing schema/table/column fails closed as StorageSchemaIncompatible.
        Assert.Equal(
            CheckpointErrorCode.StorageSchemaIncompatible,
            PostgresCampaignCheckpointRepository.ClassifyPostgresSqlState("42P01", isSchemaProbe: true));
        Assert.Equal(
            CheckpointErrorCode.StorageSchemaIncompatible,
            PostgresCampaignCheckpointRepository.ClassifyPostgresSqlState("42703", isSchemaProbe: true));
        Assert.Equal(
            CheckpointErrorCode.StorageSchemaIncompatible,
            PostgresCampaignCheckpointRepository.ClassifyPostgresSqlState("3F000", isSchemaProbe: true));
        Assert.Equal(
            CheckpointErrorCode.StorageUnavailable,
            PostgresCampaignCheckpointRepository.ClassifyPostgresSqlState("42P01", isSchemaProbe: false));

        // Data corruption vs general storage faults.
        Assert.Equal(
            CheckpointErrorCode.DataCorrupted,
            PostgresCampaignCheckpointRepository.ClassifyPostgresSqlState("XX001", isSchemaProbe: false));
        Assert.Equal(
            CheckpointErrorCode.DataCorrupted,
            PostgresCampaignCheckpointRepository.ClassifyPostgresSqlState("XX002", isSchemaProbe: false));
        Assert.Equal(
            CheckpointErrorCode.StorageUnavailable,
            PostgresCampaignCheckpointRepository.ClassifyPostgresSqlState("23503", isSchemaProbe: false));
        Assert.Equal(
            CheckpointErrorCode.StorageUnavailable,
            PostgresCampaignCheckpointRepository.ClassifyPostgresSqlState("23514", isSchemaProbe: false));
        Assert.Equal(
            CheckpointErrorCode.StorageUnavailable,
            PostgresCampaignCheckpointRepository.ClassifyPostgresSqlState("08006", isSchemaProbe: false));
        Assert.Equal(
            CheckpointErrorCode.StorageUnavailable,
            PostgresCampaignCheckpointRepository.ClassifyPostgresSqlState("28P01", isSchemaProbe: false));

        // Transient retryable SQLSTATEs.
        Assert.True(PostgresCampaignCheckpointRepository.IsTransientPostgresSqlState("40001"));
        Assert.True(PostgresCampaignCheckpointRepository.IsTransientPostgresSqlState("40P01"));
        Assert.True(PostgresCampaignCheckpointRepository.IsTransientPostgresSqlState("55P03"));
        Assert.False(PostgresCampaignCheckpointRepository.IsTransientPostgresSqlState("23505"));
        Assert.False(PostgresCampaignCheckpointRepository.IsTransientPostgresSqlState("08006"));
    }

    [Fact]
    public async Task ProgramDi_DefaultNoConfigAndExistingSqlitePath_PreserveExistingBehavior()
    {
        // 1. Default (no CampaignPersistence settings): disabled checkpointing, /health stays OK.
        using (var disabledApp = new WebApplicationFactory<Program>())
        using (var client = disabledApp.CreateClient())
        {
            using var health = await client.GetAsync("/health");
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);

            using var created = await client.PostAsJsonAsync("/api/rooms", new { nickname = "Host", maxPlayers = 2 });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var room = await created.Content.ReadFromJsonAsync<JsonElement>();
            var roomId = room.GetProperty("room").GetProperty("roomId").GetGuid();
            var token = room.GetProperty("playerSessionToken").GetString()!;

            using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/rooms/{roomId:D}/checkpoint");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var body = await res.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(body.GetProperty("enabled").GetBoolean());
        }

        // 2. Existing CampaignPersistence:DatabasePath alone -> SQLite wired automatically and survives restart.
        using var sqliteScope = new TempSqliteDatabaseScope("trpg-p6a-sqlite-compat");
        Guid campaignId;
        string hostRecoveryProof;
        using (var app1 = CreateAppWithConfig(new Dictionary<string, string?>
        {
            ["CampaignPersistence:DatabasePath"] = sqliteScope.DatabasePath
        }))
        using (var client = app1.CreateClient())
        {
            Assert.IsType<SqliteCampaignCheckpointRepository>(
                app1.Services.GetRequiredService<ICampaignCheckpointRepository>());

            using var created = await client.PostAsJsonAsync("/api/rooms", new { nickname = "Host", maxPlayers = 2 });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var room = await created.Content.ReadFromJsonAsync<JsonElement>();
            var roomId = room.GetProperty("room").GetProperty("roomId").GetGuid();
            var playerId = room.GetProperty("playerId").GetGuid();
            var token = room.GetProperty("playerSessionToken").GetString()!;
            hostRecoveryProof = room.GetProperty("recoveryProof").GetString()!;

            using var initReq = new HttpRequestMessage(HttpMethod.Post, $"/api/rooms/{roomId:D}/game/initialize")
            {
                Content = JsonContent.Create(new
                {
                    characters = new[]
                    {
                        new
                        {
                            playerId,
                            name = "调查员甲",
                            checkValues = new { spotHidden = 60 },
                            health = new { currentHp = 10, maxHp = 10, con = 50 }
                        }
                    }
                })
            };
            initReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var initRes = await client.SendAsync(initReq);
            Assert.Equal(HttpStatusCode.Created, initRes.StatusCode);

            using var saveReq = new HttpRequestMessage(
                HttpMethod.Post,
                $"/api/rooms/{roomId:D}/checkpoint?expectedCheckpointRevision=0");
            saveReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var saveRes = await client.SendAsync(saveReq);
            Assert.Equal(HttpStatusCode.OK, saveRes.StatusCode);
            var summary = await saveRes.Content.ReadFromJsonAsync<JsonElement>();
            campaignId = summary.GetProperty("campaignId").GetGuid();
            Assert.Equal(1, summary.GetProperty("checkpointRevision").GetInt64());
        }

        using (var app2 = CreateAppWithConfig(new Dictionary<string, string?>
        {
            ["CampaignPersistence:DatabasePath"] = sqliteScope.DatabasePath
        }))
        using (var client = app2.CreateClient())
        {
            using var resume = await client.PostAsJsonAsync(
                $"/api/campaigns/{campaignId:D}/resume",
                new { recoveryProof = hostRecoveryProof });
            Assert.Equal(HttpStatusCode.OK, resume.StatusCode);
        }

        // 3. Ambiguous config fails closed at startup without silent fallback.
        var startupError = Assert.Throws<InvalidOperationException>(() =>
        {
            using var ambiguousApp = CreateAppWithConfig(new Dictionary<string, string?>
            {
                ["CampaignPersistence:DatabasePath"] = sqliteScope.DatabasePath,
                ["CampaignPersistence:PostgresConnectionString"] = SamplePostgresConn
            });
            _ = ambiguousApp.CreateClient();
        });
        Assert.DoesNotContain("SUPER_SECRET_PG_PASS_9981", startupError.Message, StringComparison.Ordinal);
    }

    private static IConfiguration BuildConfig(Dictionary<string, string?> values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

    private static WebApplicationFactory<Program> CreateAppWithConfig(Dictionary<string, string?> values) =>
        new ConfiguredProgramWebApplicationFactory(values);
}
