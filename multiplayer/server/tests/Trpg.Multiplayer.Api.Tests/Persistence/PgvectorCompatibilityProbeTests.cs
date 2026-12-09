using System.Data;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pgvector;
using Pgvector.EntityFrameworkCore;
using Trpg.Multiplayer.Api.Persistence;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Persistence;

internal static class PgvectorTestEnvironment
{
    public const string ConnectionStringEnvVar = "TRPG_TEST_PGVECTOR_CONNECTION_STRING";

    public static string? GetConnectionString()
    {
        var value = Environment.GetEnvironmentVariable(ConnectionStringEnvVar);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
internal sealed class PgvectorFactAttribute : FactAttribute
{
    public PgvectorFactAttribute()
    {
        if (PgvectorTestEnvironment.GetConnectionString() is null)
        {
            Skip = $"Real PostgreSQL+pgvector test skipped: set {PgvectorTestEnvironment.ConnectionStringEnvVar} to a dedicated loopback non-5432 disposable database with pgvector installed.";
        }
    }
}

internal readonly record struct ValidatedPgvectorTestConnection(
    string SanitizedBaseConnectionString,
    string Host,
    int Port,
    string Database);

/// <summary>
/// Enforces strict target-isolation guards for real pgvector probe tests:
/// loopback host only, non-5432 port, and dedicated non-system database.
/// Never echoes raw connection strings or credentials in validation errors.
/// </summary>
internal static class PgvectorTestConnectionGuard
{
    private const int DefaultPostgresPort = 5432;

    private static readonly HashSet<string> DisallowedSystemDatabases = new(StringComparer.OrdinalIgnoreCase)
    {
        "postgres",
        "template0",
        "template1"
    };

    public static ValidatedPgvectorTestConnection Validate(string? rawConnectionString)
    {
        if (string.IsNullOrWhiteSpace(rawConnectionString)
            || rawConnectionString.Contains('\0', StringComparison.Ordinal)
            || rawConnectionString.Contains('\r', StringComparison.Ordinal)
            || rawConnectionString.Contains('\n', StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"{PgvectorTestEnvironment.ConnectionStringEnvVar} must be a non-empty single-line PostgreSQL connection string.");
        }

        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(rawConnectionString);
        }
        catch (Exception)
        {
            throw new InvalidOperationException(
                $"{PgvectorTestEnvironment.ConnectionStringEnvVar} is not a valid PostgreSQL connection string.");
        }

        var rawHost = builder.Host?.Trim();
        if (string.IsNullOrEmpty(rawHost) || rawHost.Contains(',', StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"{PgvectorTestEnvironment.ConnectionStringEnvVar} must specify a single loopback Host (localhost, 127.0.0.1, or ::1).");
        }

        if (!IsLoopbackHost(rawHost))
        {
            throw new InvalidOperationException(
                $"{PgvectorTestEnvironment.ConnectionStringEnvVar} requires a loopback Host (localhost, 127.0.0.1, or ::1).");
        }

        if (builder.Port is <= 0 or > 65535 or DefaultPostgresPort)
        {
            throw new InvalidOperationException(
                $"{PgvectorTestEnvironment.ConnectionStringEnvVar} requires an explicit non-5432 Port targeting an isolated PostgreSQL instance.");
        }

        var database = builder.Database?.Trim();
        if (string.IsNullOrEmpty(database) || DisallowedSystemDatabases.Contains(database))
        {
            throw new InvalidOperationException(
                $"{PgvectorTestEnvironment.ConnectionStringEnvVar} requires a dedicated non-system Database (not postgres, template0, or template1).");
        }

        builder.Pooling = false;
        builder.SearchPath = null;
        builder.IncludeErrorDetail = false;
        builder.PersistSecurityInfo = false;

        return new ValidatedPgvectorTestConnection(
            builder.ConnectionString,
            rawHost,
            builder.Port,
            database);
    }

    internal static bool IsLoopbackHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var normalized = host.Trim();
        if (normalized.StartsWith('[') && normalized.EndsWith(']') && normalized.Length > 2)
        {
            normalized = normalized[1..^1];
        }

        if (string.Equals(normalized, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(normalized, out var address) && IPAddress.IsLoopback(address);
    }
}

internal sealed class PgvectorProbeItem
{
    public int Id { get; set; }

    public string Label { get; set; } = string.Empty;

    public Vector Embedding { get; set; } = new(new float[4]);
}

internal sealed class PgvectorProbeDbContext(DbContextOptions<PgvectorProbeDbContext> options)
    : DbContext(options)
{
    public DbSet<PgvectorProbeItem> ProbeItems => Set<PgvectorProbeItem>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PgvectorProbeItem>(entity =>
        {
            entity.ToTable("pgvector_ef_probe_items");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(e => e.Label).HasColumnName("label").IsRequired();
            entity.Property(e => e.Embedding).HasColumnName("embedding").HasColumnType("vector(4)").IsRequired();
        });
    }
}

/// <summary>
/// Isolates each real PostgreSQL+pgvector probe test inside a dedicated unique schema,
/// confirms the vector extension is already provisioned by the parent environment
/// (never executing CREATE EXTENSION or DROP EXTENSION), and drops only its own schema on disposal.
/// </summary>
internal sealed class PgvectorTestDatabaseScope : IAsyncDisposable
{
    private readonly string _adminConnectionString;

    private PgvectorTestDatabaseScope(
        string adminConnectionString,
        NpgsqlDataSource dataSource,
        string schema,
        string extensionVersion,
        string extensionSchema)
    {
        _adminConnectionString = adminConnectionString;
        DataSource = dataSource;
        Schema = schema;
        ExtensionVersion = extensionVersion;
        ExtensionSchema = extensionSchema;
    }

    public NpgsqlDataSource DataSource { get; }

    public string Schema { get; }

    public string ExtensionVersion { get; }

    public string ExtensionSchema { get; }

    public static async Task<PgvectorTestDatabaseScope> CreateAsync(string prefix = "trpg_p6a_vec")
    {
        var raw = PgvectorTestEnvironment.GetConnectionString()
            ?? throw new InvalidOperationException(
                $"{PgvectorTestEnvironment.ConnectionStringEnvVar} must be configured to create a pgvector test scope.");

        var validated = PgvectorTestConnectionGuard.Validate(raw);

        var schema = $"{prefix}_{Guid.NewGuid():N}";
        if (!PostgresCampaignPersistenceOptions.IsValidTargetSchema(schema))
        {
            throw new InvalidOperationException("Generated PostgreSQL pgvector test schema name is invalid.");
        }

        string extensionVersion;
        string extensionSchema;
        await using (var adminConn = new NpgsqlConnection(validated.SanitizedBaseConnectionString))
        {
            await adminConn.OpenAsync();

            (extensionVersion, extensionSchema) = await ConfirmVectorExtensionInstalledAsync(adminConn);

            await using var createSchemaCmd = adminConn.CreateCommand();
            createSchemaCmd.CommandText = $"CREATE SCHEMA \"{schema}\";";
            await createSchemaCmd.ExecuteNonQueryAsync();
        }

        try
        {
            var formattedExtensionSchema = PostgresCampaignPersistenceOptions.IsValidTargetSchema(extensionSchema)
                ? extensionSchema
                : $"\"{extensionSchema.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

            var scopedBuilder = new NpgsqlConnectionStringBuilder(validated.SanitizedBaseConnectionString)
            {
                Pooling = false,
                SearchPath = $"{schema},{formattedExtensionSchema}",
                IncludeErrorDetail = false,
                PersistSecurityInfo = false
            };

            var dataSourceBuilder = new NpgsqlDataSourceBuilder(scopedBuilder.ConnectionString);
            dataSourceBuilder.UseVector();
            var dataSource = dataSourceBuilder.Build();

            return new PgvectorTestDatabaseScope(
                validated.SanitizedBaseConnectionString,
                dataSource,
                schema,
                extensionVersion,
                extensionSchema);
        }
        catch
        {
            await TryDropOwnedSchemaAsync(validated.SanitizedBaseConnectionString, schema);
            throw;
        }
    }

    public PgvectorProbeDbContext CreateProbeDbContext()
    {
        var options = new DbContextOptionsBuilder<PgvectorProbeDbContext>()
            .UseNpgsql(DataSource, npgsql => npgsql.UseVector())
            .Options;
        return new PgvectorProbeDbContext(options);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await DataSource.DisposeAsync();
        }
        catch (Exception)
        {
            // Best-effort disposal before dropping the test-owned schema.
        }

        await TryDropOwnedSchemaAsync(_adminConnectionString, Schema);
    }

    private static async Task<(string Version, string Schema)> ConfirmVectorExtensionInstalledAsync(
        NpgsqlConnection adminConnection)
    {
        await using var cmd = adminConnection.CreateCommand();
        cmd.CommandText = """
            SELECT e.extversion, n.nspname
            FROM pg_catalog.pg_extension e
            JOIN pg_catalog.pg_namespace n ON n.oid = e.extnamespace
            WHERE e.extname = 'vector';
            """;

        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync() || reader.IsDBNull(0) || reader.IsDBNull(1))
        {
            throw new InvalidOperationException(
                "pgvector extension ('vector') is not installed in the target disposable PostgreSQL database. "
                + "Provision the extension in the dedicated disposable test database before running pgvector probe tests; "
                + "probe tests never execute CREATE EXTENSION.");
        }

        var version = reader.GetString(0);
        var extSchema = reader.GetString(1);
        if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(extSchema))
        {
            throw new InvalidOperationException(
                "pgvector extension metadata in pg_catalog.pg_extension is incomplete.");
        }

        return (version, extSchema);
    }

    private static async Task TryDropOwnedSchemaAsync(string adminConnectionString, string schema)
    {
        try
        {
            await using var conn = new NpgsqlConnection(adminConnectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE;";
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception)
        {
            // Best-effort cleanup of test-owned schema only; never touches extension or other schemas.
        }
    }
}

public sealed class PgvectorCompatibilityProbeTests
{
    [Theory]
    [InlineData("Host=127.0.0.1;Port=55432;Database=trpg_pgvector_probe;Username=probe_user;Password=probe_pass", "127.0.0.1", 55432, "trpg_pgvector_probe")]
    [InlineData("Host=localhost;Port=5433;Database=trpg_vec_disposable;Username=probe_user;Password=probe_pass", "localhost", 5433, "trpg_vec_disposable")]
    [InlineData("Host=::1;Port=55433;Database=trpg_vec_ipv6;Username=probe_user;Password=probe_pass", "::1", 55433, "trpg_vec_ipv6")]
    [InlineData("Host=[::1];Port=55434;Database=trpg_vec_ipv6_bracket;Username=probe_user;Password=probe_pass", "[::1]", 55434, "trpg_vec_ipv6_bracket")]
    public void ConnectionGuard_ValidLoopbackNon5432DedicatedDatabase_Accepted(
        string connectionString,
        string expectedHost,
        int expectedPort,
        string expectedDatabase)
    {
        var validated = PgvectorTestConnectionGuard.Validate(connectionString);

        Assert.Equal(expectedHost, validated.Host);
        Assert.Equal(expectedPort, validated.Port);
        Assert.Equal(expectedDatabase, validated.Database);
    }

    [Theory]
    [InlineData("Host=10.0.0.5;Port=55432;Database=trpg_vec;Username=u;Password=SECRET_PGVEC_PASS_1")]
    [InlineData("Host=db.example.com;Port=55432;Database=trpg_vec;Username=u;Password=SECRET_PGVEC_PASS_1")]
    [InlineData("Host=127.0.0.1,127.0.0.2;Port=55432;Database=trpg_vec;Username=u;Password=SECRET_PGVEC_PASS_1")]
    [InlineData("Host=127.0.0.1;Port=5432;Database=trpg_vec;Username=u;Password=SECRET_PGVEC_PASS_1")]
    [InlineData("Host=127.0.0.1;Database=trpg_vec;Username=u;Password=SECRET_PGVEC_PASS_1")]
    [InlineData("Host=127.0.0.1;Port=55432;Database=postgres;Username=u;Password=SECRET_PGVEC_PASS_1")]
    [InlineData("Host=127.0.0.1;Port=55432;Database=template0;Username=u;Password=SECRET_PGVEC_PASS_1")]
    [InlineData("Host=127.0.0.1;Port=55432;Database=template1;Username=u;Password=SECRET_PGVEC_PASS_1")]
    [InlineData("Host=127.0.0.1;Port=55432;Username=u;Password=SECRET_PGVEC_PASS_1")]
    [InlineData("Host=127.0.0.1;Port=55432;Database=trpg_vec\nPassword=SECRET_PGVEC_PASS_1")]
    public void ConnectionGuard_NonLoopbackPort5432OrSystemDatabase_RejectedWithoutLeakingSecret(
        string invalidConnectionString)
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            PgvectorTestConnectionGuard.Validate(invalidConnectionString));

        Assert.DoesNotContain("SECRET_PGVEC_PASS_1", ex.Message, StringComparison.Ordinal);
    }

    [PgvectorFact]
    public async Task ExtensionInstalled_And_ParameterRoundtripVectorDimensions_Succeeds()
    {
        await using var scope = await PgvectorTestDatabaseScope.CreateAsync();
        Assert.False(string.IsNullOrWhiteSpace(scope.ExtensionVersion));
        Assert.False(string.IsNullOrWhiteSpace(scope.ExtensionSchema));

        await using var conn = await scope.DataSource.OpenConnectionAsync();

        // Confirm current_schema() is the unique test schema and the vector type belongs to ExtensionSchema.
        await using (var checkCmd = conn.CreateCommand())
        {
            checkCmd.CommandText = """
                SELECT current_schema(),
                       EXISTS (
                           SELECT 1
                           FROM pg_catalog.pg_type t
                           JOIN pg_catalog.pg_namespace n ON n.oid = t.typnamespace
                           WHERE t.typname = 'vector'
                             AND n.nspname = @extSchema
                       );
                """;
            checkCmd.Parameters.AddWithValue("extSchema", scope.ExtensionSchema);
            await using var reader = await checkCmd.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(scope.Schema, reader.GetString(0));
            Assert.True(reader.GetBoolean(1));
        }

        await using (var ddl = conn.CreateCommand())
        {
            ddl.CommandText = $"""
                CREATE TABLE "{scope.Schema}"."probe_dimensions" (
                    id INTEGER PRIMARY KEY,
                    vec4 vector(4) NOT NULL,
                    vec1024 vector(1024) NOT NULL
                );
                """;
            await ddl.ExecuteNonQueryAsync();
        }

        var expected4 = new Vector(new float[] { 0.25f, -0.5f, 0.75f, 1.0f });
        var expected1024 = CreateSyntheticVector(1024);

        await using (var insertCmd = conn.CreateCommand())
        {
            insertCmd.CommandText = $"""
                INSERT INTO "{scope.Schema}"."probe_dimensions" (id, vec4, vec1024)
                VALUES (@id, @vec4, @vec1024);
                """;
            insertCmd.Parameters.AddWithValue("id", 1);
            insertCmd.Parameters.AddWithValue("vec4", expected4);
            insertCmd.Parameters.AddWithValue("vec1024", expected1024);
            var inserted = await insertCmd.ExecuteNonQueryAsync();
            Assert.Equal(1, inserted);
        }

        await using (var selectCmd = conn.CreateCommand())
        {
            selectCmd.CommandText = $"""
                SELECT vec4, vector_dims(vec4), vec1024, vector_dims(vec1024)
                FROM "{scope.Schema}"."probe_dimensions"
                WHERE id = 1;
                """;
            await using var reader = await selectCmd.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());

            var actual4 = reader.GetFieldValue<Vector>(0);
            var dims4 = reader.GetInt32(1);
            var actual1024 = reader.GetFieldValue<Vector>(2);
            var dims1024 = reader.GetInt32(3);

            Assert.Equal(4, dims4);
            Assert.Equal(1024, dims1024);
            AssertVectorClose(expected4, actual4, tolerance: 1e-6f);
            AssertVectorClose(expected1024, actual1024, tolerance: 1e-6f);
        }

        // Dimension mismatch must be rejected by PostgreSQL pgvector type enforcement.
        var wrongDimension = new Vector(new float[] { 1f, 0f, 0f });
        await using (var mismatchCmd = conn.CreateCommand())
        {
            mismatchCmd.CommandText = $"""
                INSERT INTO "{scope.Schema}"."probe_dimensions" (id, vec4, vec1024)
                VALUES (@id, @vec4, @vec1024);
                """;
            mismatchCmd.Parameters.AddWithValue("id", 2);
            mismatchCmd.Parameters.AddWithValue("vec4", wrongDimension);
            mismatchCmd.Parameters.AddWithValue("vec1024", expected1024);

            var pgEx = await Assert.ThrowsAsync<PostgresException>(() => mismatchCmd.ExecuteNonQueryAsync());
            Assert.StartsWith("22", pgEx.SqlState, StringComparison.Ordinal);
        }
    }

    [PgvectorFact]
    public async Task ExactCosineNearestOrder_WithSyntheticEmbeddings_ReturnsExpectedOrderAndDistances()
    {
        await using var scope = await PgvectorTestDatabaseScope.CreateAsync();
        await using var conn = await scope.DataSource.OpenConnectionAsync();

        await using (var ddl = conn.CreateCommand())
        {
            ddl.CommandText = $"""
                CREATE TABLE "{scope.Schema}"."probe_exact_cosine" (
                    id TEXT PRIMARY KEY,
                    embedding vector(4) NOT NULL
                );
                """;
            await ddl.ExecuteNonQueryAsync();
        }

        // Inserted in scrambled order to prove SQL cosine ordering, not insertion order.
        var samples = new (string Id, float[] Values)[]
        {
            ("opposite", new float[] { -1.0f, 0.0f, 0.0f, 0.0f }),
            ("mid-match", new float[] { 0.6f, 0.0f, 0.8f, 0.0f }),
            ("exact-match", new float[] { 1.0f, 0.0f, 0.0f, 0.0f }),
            ("orthogonal", new float[] { 0.0f, 1.0f, 0.0f, 0.0f }),
            ("near-match", new float[] { 0.8f, 0.6f, 0.0f, 0.0f })
        };

        foreach (var (id, values) in samples)
        {
            await using var insertCmd = conn.CreateCommand();
            insertCmd.CommandText = $"""
                INSERT INTO "{scope.Schema}"."probe_exact_cosine" (id, embedding)
                VALUES (@id, @embedding);
                """;
            insertCmd.Parameters.AddWithValue("id", id);
            insertCmd.Parameters.AddWithValue("embedding", new Vector(values));
            await insertCmd.ExecuteNonQueryAsync();
        }

        var queryVector = new Vector(new float[] { 1.0f, 0.0f, 0.0f, 0.0f });
        var ordered = new List<(string Id, double Distance)>();

        await using (var queryCmd = conn.CreateCommand())
        {
            queryCmd.CommandText = $"""
                SELECT id, embedding <=> @query AS cosine_distance
                FROM "{scope.Schema}"."probe_exact_cosine"
                ORDER BY embedding <=> @query ASC;
                """;
            queryCmd.Parameters.AddWithValue("query", queryVector);

            await using var reader = await queryCmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                ordered.Add((reader.GetString(0), reader.GetDouble(1)));
            }
        }

        Assert.Equal(
            new[] { "exact-match", "near-match", "mid-match", "orthogonal", "opposite" },
            ordered.Select(x => x.Id).ToArray());

        var expectedDistances = new[] { 0.0, 0.2, 0.4, 1.0, 2.0 };
        for (var i = 0; i < expectedDistances.Length; i++)
        {
            Assert.InRange(Math.Abs(ordered[i].Distance - expectedDistances[i]), 0.0, 1e-5);
        }
    }

    [PgvectorFact]
    public async Task EfCore8MappingTranslationAndQuery_CosineDistance_TranslatesAndReturnsNearestOrder()
    {
        await using var scope = await PgvectorTestDatabaseScope.CreateAsync();

        await using (var conn = await scope.DataSource.OpenConnectionAsync())
        {
            await using var ddl = conn.CreateCommand();
            ddl.CommandText = $"""
                CREATE TABLE "{scope.Schema}"."pgvector_ef_probe_items" (
                    id INTEGER PRIMARY KEY,
                    label TEXT NOT NULL,
                    embedding vector(4) NOT NULL
                );
                """;
            await ddl.ExecuteNonQueryAsync();
        }

        await using (var writeDb = scope.CreateProbeDbContext())
        {
            writeDb.ProbeItems.AddRange(
                new PgvectorProbeItem { Id = 10, Label = "orthogonal", Embedding = new Vector(new float[] { 0.0f, 1.0f, 0.0f, 0.0f }) },
                new PgvectorProbeItem { Id = 20, Label = "mid-match", Embedding = new Vector(new float[] { 0.6f, 0.0f, 0.8f, 0.0f }) },
                new PgvectorProbeItem { Id = 30, Label = "exact-match", Embedding = new Vector(new float[] { 1.0f, 0.0f, 0.0f, 0.0f }) },
                new PgvectorProbeItem { Id = 40, Label = "near-match", Embedding = new Vector(new float[] { 0.8f, 0.6f, 0.0f, 0.0f }) });

            var written = await writeDb.SaveChangesAsync();
            Assert.Equal(4, written);
        }

        // Verify EF Core wrote rows strictly inside the unique test schema.
        await using (var verifyConn = await scope.DataSource.OpenConnectionAsync())
        {
            await using var countCmd = verifyConn.CreateCommand();
            countCmd.CommandText = $"SELECT COUNT(*) FROM \"{scope.Schema}\".\"pgvector_ef_probe_items\";";
            var count = Convert.ToInt64(await countCmd.ExecuteScalarAsync());
            Assert.Equal(4L, count);
        }

        var queryVector = new Vector(new float[] { 1.0f, 0.0f, 0.0f, 0.0f });

        await using var readDb = scope.CreateProbeDbContext();
        var query = readDb.ProbeItems
            .AsNoTracking()
            .OrderBy(item => item.Embedding.CosineDistance(queryVector))
            .Select(item => new
            {
                item.Id,
                item.Label,
                Distance = item.Embedding.CosineDistance(queryVector),
                item.Embedding
            })
            .Take(3);

        var translatedSql = query.ToQueryString();
        Assert.Contains("<=>", translatedSql, StringComparison.Ordinal);
        Assert.Contains("ORDER BY", translatedSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("LIMIT", translatedSql, StringComparison.OrdinalIgnoreCase);

        var results = await query.ToListAsync();
        Assert.Equal(3, results.Count);
        Assert.Equal(new[] { "exact-match", "near-match", "mid-match" }, results.Select(r => r.Label).ToArray());
        Assert.Equal(new[] { 30, 40, 20 }, results.Select(r => r.Id).ToArray());

        Assert.InRange(Math.Abs(results[0].Distance - 0.0), 0.0, 1e-5);
        Assert.InRange(Math.Abs(results[1].Distance - 0.2), 0.0, 1e-5);
        Assert.InRange(Math.Abs(results[2].Distance - 0.4), 0.0, 1e-5);

        AssertVectorClose(new Vector(new float[] { 1.0f, 0.0f, 0.0f, 0.0f }), results[0].Embedding, tolerance: 1e-6f);
        AssertVectorClose(new Vector(new float[] { 0.8f, 0.6f, 0.0f, 0.0f }), results[1].Embedding, tolerance: 1e-6f);
        AssertVectorClose(new Vector(new float[] { 0.6f, 0.0f, 0.8f, 0.0f }), results[2].Embedding, tolerance: 1e-6f);
    }

    [PgvectorFact]
    public async Task HnswCosineIndex_CreateAndQuery_UsesHnswIndexAndReturnsExpectedNearest()
    {
        await using var scope = await PgvectorTestDatabaseScope.CreateAsync();
        await using var conn = await scope.DataSource.OpenConnectionAsync();

        const string tableName = "probe_hnsw_cosine";
        const string indexName = "ix_probe_hnsw_cosine_embedding";

        await using (var ddl = conn.CreateCommand())
        {
            ddl.CommandText = $"""
                CREATE TABLE "{scope.Schema}"."{tableName}" (
                    id TEXT PRIMARY KEY,
                    embedding vector(8) NOT NULL
                );
                """;
            await ddl.ExecuteNonQueryAsync();
        }

        // All vectors are non-zero unit vectors in R^8 so cosine distance to [1,0,...,0] equals 1 - v[0].
        var rows = new List<(string Id, Vector Embedding)>
        {
            ("distractor-01", CreateUnit8Vector(0.35f, 1)),
            ("target-3", CreateUnit8Vector(0.80f, 2)),
            ("distractor-02", CreateUnit8Vector(0.20f, 3)),
            ("distractor-03", CreateUnit8Vector(0.10f, 4)),
            ("target-1", new Vector(new float[] { 1.0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f })),
            ("distractor-04", CreateUnit8Vector(0.00f, 5)),
            ("distractor-05", CreateUnit8Vector(-0.15f, 6)),
            ("distractor-06", CreateUnit8Vector(-0.30f, 7)),
            ("target-2", CreateUnit8Vector(0.95f, 1)),
            ("distractor-07", CreateUnit8Vector(-0.45f, 2)),
            ("distractor-08", CreateUnit8Vector(-0.60f, 3)),
            ("distractor-09", CreateUnit8Vector(-0.75f, 4)),
            ("distractor-10", CreateUnit8Vector(-0.90f, 5)),
            ("distractor-11", new Vector(new float[] { -1.0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f })),
            ("distractor-12", CreateUnit8Vector(0.30f, 6)),
            ("distractor-13", CreateUnit8Vector(0.25f, 7))
        };

        foreach (var (id, embedding) in rows)
        {
            await using var insertCmd = conn.CreateCommand();
            insertCmd.CommandText = $"""
                INSERT INTO "{scope.Schema}"."{tableName}" (id, embedding)
                VALUES (@id, @embedding);
                """;
            insertCmd.Parameters.AddWithValue("id", id);
            insertCmd.Parameters.AddWithValue("embedding", embedding);
            await insertCmd.ExecuteNonQueryAsync();
        }

        await using (var indexCmd = conn.CreateCommand())
        {
            indexCmd.CommandText = $"""
                CREATE INDEX {indexName}
                    ON "{scope.Schema}"."{tableName}"
                    USING hnsw (embedding vector_cosine_ops)
                    WITH (m = 16, ef_construction = 64);
                ANALYZE "{scope.Schema}"."{tableName}";
                """;
            await indexCmd.ExecuteNonQueryAsync();
        }

        // Verify the index exists in the unique schema with access method 'hnsw' and vector_cosine_ops.
        await using (var catalogCmd = conn.CreateCommand())
        {
            catalogCmd.CommandText = """
                SELECT am.amname, pg_catalog.pg_get_indexdef(idx.oid)
                FROM pg_catalog.pg_class idx
                JOIN pg_catalog.pg_namespace ns ON ns.oid = idx.relnamespace
                JOIN pg_catalog.pg_am am ON am.oid = idx.relam
                WHERE ns.nspname = @schema
                  AND idx.relname = @indexName;
                """;
            catalogCmd.Parameters.AddWithValue("schema", scope.Schema);
            catalogCmd.Parameters.AddWithValue("indexName", indexName);

            await using var reader = await catalogCmd.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal("hnsw", reader.GetString(0));
            Assert.Contains("vector_cosine_ops", reader.GetString(1), StringComparison.Ordinal);
        }

        var queryVector = new Vector(new float[] { 1.0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f });

        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted);

        await using (var tuneCmd = conn.CreateCommand())
        {
            tuneCmd.Transaction = tx;
            tuneCmd.CommandText = """
                SET LOCAL enable_seqscan = off;
                SET LOCAL hnsw.ef_search = 64;
                """;
            await tuneCmd.ExecuteNonQueryAsync();
        }

        var planLines = new List<string>();
        await using (var explainCmd = conn.CreateCommand())
        {
            explainCmd.Transaction = tx;
            explainCmd.CommandText = $"""
                EXPLAIN (FORMAT TEXT)
                SELECT id, embedding <=> @query AS cosine_distance
                FROM "{scope.Schema}"."{tableName}"
                ORDER BY embedding <=> @query ASC
                LIMIT 3;
                """;
            explainCmd.Parameters.AddWithValue("query", queryVector);

            await using var reader = await explainCmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                planLines.Add(reader.GetString(0));
            }
        }

        var planText = string.Join('\n', planLines);
        Assert.Contains("Index Scan", planText, StringComparison.Ordinal);
        Assert.Contains(indexName, planText, StringComparison.Ordinal);

        var topThree = new List<(string Id, double Distance)>();
        await using (var queryCmd = conn.CreateCommand())
        {
            queryCmd.Transaction = tx;
            queryCmd.CommandText = $"""
                SELECT id, embedding <=> @query AS cosine_distance
                FROM "{scope.Schema}"."{tableName}"
                ORDER BY embedding <=> @query ASC
                LIMIT 3;
                """;
            queryCmd.Parameters.AddWithValue("query", queryVector);

            await using var reader = await queryCmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                topThree.Add((reader.GetString(0), reader.GetDouble(1)));
            }
        }

        await tx.CommitAsync();

        Assert.Equal(new[] { "target-1", "target-2", "target-3" }, topThree.Select(x => x.Id).ToArray());
        Assert.InRange(Math.Abs(topThree[0].Distance - 0.0), 0.0, 1e-4);
        Assert.InRange(Math.Abs(topThree[1].Distance - 0.05), 0.0, 1e-4);
        Assert.InRange(Math.Abs(topThree[2].Distance - 0.20), 0.0, 1e-4);
    }

    private static Vector CreateSyntheticVector(int dimensions)
    {
        var values = new float[dimensions];
        for (var i = 0; i < dimensions; i++)
        {
            values[i] = ((i % 17) - 8) / 100.0f;
        }

        values[0] = 0.5f;
        return new Vector(values);
    }

    private static Vector CreateUnit8Vector(float x0, int orthogonalAxisIndex)
    {
        var values = new float[8];
        values[0] = x0;
        values[orthogonalAxisIndex] = MathF.Sqrt(MathF.Max(0.0f, 1.0f - (x0 * x0)));
        return new Vector(values);
    }

    private static void AssertVectorClose(Vector expected, Vector actual, float tolerance)
    {
        var expectedSpan = expected.Memory.Span;
        var actualSpan = actual.Memory.Span;
        Assert.Equal(expectedSpan.Length, actualSpan.Length);
        for (var i = 0; i < expectedSpan.Length; i++)
        {
            Assert.InRange(MathF.Abs(expectedSpan[i] - actualSpan[i]), 0.0f, tolerance);
        }
    }
}
