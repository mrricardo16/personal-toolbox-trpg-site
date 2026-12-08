using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Trpg.Multiplayer.Api.Persistence;

/// <summary>
/// Server-internal transactional EF Core SQLite repository for durable campaign checkpoints.
/// Enforces explicit schema-version validation without destructive migrations or fallback,
/// atomic compare-and-swap revisions, SHA-256 integrity verification, bounded revision history,
/// and sanitized fixed errors without logging raw payloads or secrets.
/// </summary>
internal sealed class SqliteCampaignCheckpointRepository : ICampaignCheckpointRepository
{
    private const int SqliteErrorCodeError = 1;
    private const int SqliteErrorCodeBusy = 5;
    private const int SqliteErrorCodeLocked = 6;
    private const int SqliteErrorCodeCorrupt = 11;
    private const int SqliteErrorCodeFormat = 24;
    private const int SqliteErrorCodeNotADb = 26;
    private const int MaxBusyRetries = 6;

    private readonly CampaignPersistenceOptions _options;
    private readonly ILogger<SqliteCampaignCheckpointRepository>? _logger;

    public SqliteCampaignCheckpointRepository(
        CampaignPersistenceOptions options,
        ILogger<SqliteCampaignCheckpointRepository>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _logger = logger;
    }

    /// <summary>
    /// Internal test seam executed inside the active SQLite transaction after EF Core
    /// <see cref="DbContext.SaveChangesAsync(CancellationToken)"/> and before commit,
    /// allowing deterministic verification of atomic rollback on failure.
    /// </summary>
    internal Func<CancellationToken, Task>? BeforeCommitHook { get; set; }

    public async Task<CheckpointOperationResult<bool>> InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Fail<bool>(CheckpointErrorCode.OperationCancelled);
        }

        try
        {
            var directory = Path.GetDirectoryName(_options.DatabasePath);
            if (string.IsNullOrWhiteSpace(directory))
            {
                return Fail<bool>(CheckpointErrorCode.StorageUnavailable);
            }

            Directory.CreateDirectory(directory);
        }
        catch (Exception)
        {
            return Fail<bool>(CheckpointErrorCode.StorageUnavailable);
        }

        for (var attempt = 0; attempt <= MaxBusyRetries; attempt++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Fail<bool>(CheckpointErrorCode.OperationCancelled);
            }

            try
            {
                await using var connection = CreateConnection(SqliteOpenMode.ReadWriteCreate);
                await connection.OpenAsync(cancellationToken);
                await ConfigureBasePragmasAsync(connection, cancellationToken);

                if (!await RunQuickIntegrityCheckAsync(connection, cancellationToken))
                {
                    return Fail<bool>(CheckpointErrorCode.DataCorrupted);
                }

                // WAL mode must be set outside an active transaction.
                await ExecutePragmaAsync(connection, "PRAGMA journal_mode = WAL;", cancellationToken);
                await ExecutePragmaAsync(connection, "PRAGMA synchronous = FULL;", cancellationToken);

                await using var db = CreateDbContext(connection);
                await using var transaction = connection.BeginTransaction(deferred: false);
                await db.Database.UseTransactionAsync(transaction, cancellationToken);

                var existingTables = await ReadUserTablesAsync(connection, transaction, cancellationToken);
                if (existingTables.Count == 0)
                {
                    await CreateSchemaTablesAsync(connection, transaction, cancellationToken);
                    db.SchemaMetadata.Add(new SchemaMetadataEntity
                    {
                        Id = 1,
                        SchemaVersion = CheckpointProtocol.StorageSchemaVersion,
                        InitializedAtUtc = CampaignCheckpointStorageSupport.FormatUtc(DateTimeOffset.UtcNow)
                    });
                    await db.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    return CheckpointOperationResult<bool>.Success(true);
                }

                var schemaError = await ValidateExistingSchemaAsync(db, connection, transaction, existingTables, cancellationToken);
                if (schemaError is not null)
                {
                    await CampaignCheckpointStorageSupport.TryRollbackAsync(transaction);
                    return Fail<bool>(schemaError.Value);
                }

                await transaction.CommitAsync(cancellationToken);
                return CheckpointOperationResult<bool>.Success(true);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return Fail<bool>(CheckpointErrorCode.OperationCancelled);
            }
            catch (Exception ex)
            {
                if (IsBusyOrLocked(ex) && attempt < MaxBusyRetries)
                {
                    await DelayForBusyRetryAsync(attempt, cancellationToken);
                    continue;
                }

                return Fail<bool>(ClassifyStorageException(ex, isSchemaProbe: false));
            }
        }

        return Fail<bool>(CheckpointErrorCode.StorageUnavailable);
    }

    public async Task<CheckpointOperationResult<SavedCheckpointReceipt>> SaveAsync(
        CheckpointEnvelope envelope,
        long expectedCheckpointRevision,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Fail<SavedCheckpointReceipt>(CheckpointErrorCode.OperationCancelled);
        }

        if (envelope is null)
        {
            return Fail<SavedCheckpointReceipt>(CheckpointErrorCode.InvalidRequest);
        }

        var encodedResult = CampaignCheckpointStorageSupport.ValidateAndEncodeSave(envelope, expectedCheckpointRevision);
        if (!encodedResult.IsSuccess)
        {
            return Fail<SavedCheckpointReceipt>(encodedResult.Error!.Value, campaignId: envelope.CampaignId);
        }

        if (!File.Exists(_options.DatabasePath))
        {
            return Fail<SavedCheckpointReceipt>(CheckpointErrorCode.StorageSchemaIncompatible, campaignId: envelope.CampaignId);
        }

        var encoded = encodedResult.Value!;
        var campaignIdKey = envelope.CampaignId.ToString("D");
        var roomIdKey = envelope.RoomId.ToString("D");
        var createdAtText = CampaignCheckpointStorageSupport.FormatUtc(envelope.CreatedAtUtc);
        var updatedAtText = CampaignCheckpointStorageSupport.FormatUtc(envelope.UpdatedAtUtc);

        for (var attempt = 0; attempt <= MaxBusyRetries; attempt++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Fail<SavedCheckpointReceipt>(CheckpointErrorCode.OperationCancelled, campaignId: envelope.CampaignId);
            }

            try
            {
                await using var connection = CreateConnection(SqliteOpenMode.ReadWrite);
                await connection.OpenAsync(cancellationToken);
                await ConfigureBasePragmasAsync(connection, cancellationToken);
                await ExecutePragmaAsync(connection, "PRAGMA synchronous = FULL;", cancellationToken);

                await using var db = CreateDbContext(connection);
                await using var transaction = connection.BeginTransaction(deferred: false);
                await db.Database.UseTransactionAsync(transaction, cancellationToken);

                var schemaError = await VerifySchemaReadyForOperationAsync(db, connection, transaction, cancellationToken);
                if (schemaError is not null)
                {
                    await CampaignCheckpointStorageSupport.TryRollbackAsync(transaction);
                    return Fail<SavedCheckpointReceipt>(schemaError.Value, campaignId: envelope.CampaignId);
                }

                var existing = await db.CampaignCheckpoints
                    .SingleOrDefaultAsync(x => x.CampaignId == campaignIdKey, cancellationToken);

                if (expectedCheckpointRevision == 0)
                {
                    if (existing is not null)
                    {
                        var existingRev = existing.CheckpointRevision;
                        await CampaignCheckpointStorageSupport.TryRollbackAsync(transaction);
                        return Fail<SavedCheckpointReceipt>(
                            CheckpointErrorCode.AlreadyExists,
                            existingRev,
                            envelope.CampaignId);
                    }

                    db.CampaignCheckpoints.Add(CampaignCheckpointStorageSupport.CreateLatestEntity(
                        envelope,
                        encoded,
                        campaignIdKey,
                        roomIdKey,
                        createdAtText,
                        updatedAtText));
                }
                else
                {
                    if (existing is null)
                    {
                        await CampaignCheckpointStorageSupport.TryRollbackAsync(transaction);
                        return Fail<SavedCheckpointReceipt>(
                            CheckpointErrorCode.NotFound,
                            campaignId: envelope.CampaignId);
                    }

                    var existingIntegrityError = CampaignCheckpointStorageSupport.VerifyStoredRowIntegrityQuick(existing);
                    if (existingIntegrityError is not null)
                    {
                        await CampaignCheckpointStorageSupport.TryRollbackAsync(transaction);
                        return Fail<SavedCheckpointReceipt>(
                            existingIntegrityError.Value,
                            campaignId: envelope.CampaignId);
                    }

                    if (existing.CheckpointRevision != expectedCheckpointRevision)
                    {
                        var currentRevision = existing.CheckpointRevision;
                        await CampaignCheckpointStorageSupport.TryRollbackAsync(transaction);
                        return Fail<SavedCheckpointReceipt>(
                            CheckpointErrorCode.StaleCheckpointRevision,
                            currentRevision,
                            envelope.CampaignId);
                    }

                    CampaignCheckpointStorageSupport.ApplyLatestEntityUpdate(
                        existing,
                        envelope,
                        encoded,
                        roomIdKey,
                        createdAtText,
                        updatedAtText);
                }

                db.CampaignCheckpointRevisions.Add(CampaignCheckpointStorageSupport.CreateRevisionEntity(
                    envelope,
                    encoded,
                    campaignIdKey,
                    roomIdKey,
                    createdAtText,
                    updatedAtText));

                await db.SaveChangesAsync(cancellationToken);

                var pruneThreshold = envelope.CheckpointRevision - _options.MaxRetainedRevisionsPerCampaign;
                if (pruneThreshold > 0)
                {
                    await db.CampaignCheckpointRevisions
                        .Where(x => x.CampaignId == campaignIdKey && x.CheckpointRevision <= pruneThreshold)
                        .ExecuteDeleteAsync(cancellationToken);
                }

                if (BeforeCommitHook is not null)
                {
                    await BeforeCommitHook(cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);

                return CheckpointOperationResult<SavedCheckpointReceipt>.Success(
                    CampaignCheckpointStorageSupport.CreateSavedReceipt(envelope, encoded));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return Fail<SavedCheckpointReceipt>(
                    CheckpointErrorCode.OperationCancelled,
                    campaignId: envelope.CampaignId);
            }
            catch (Exception ex)
            {
                if (IsBusyOrLocked(ex) && attempt < MaxBusyRetries)
                {
                    await DelayForBusyRetryAsync(attempt, cancellationToken);
                    continue;
                }

                return Fail<SavedCheckpointReceipt>(
                    ClassifyStorageException(ex, isSchemaProbe: false),
                    campaignId: envelope.CampaignId);
            }
        }

        return Fail<SavedCheckpointReceipt>(CheckpointErrorCode.StorageUnavailable, campaignId: envelope.CampaignId);
    }

    public async Task<CheckpointOperationResult<LoadedCampaignCheckpoint>> LoadLatestAsync(
        Guid campaignId,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Fail<LoadedCampaignCheckpoint>(CheckpointErrorCode.OperationCancelled, campaignId: campaignId);
        }

        if (campaignId == Guid.Empty)
        {
            return Fail<LoadedCampaignCheckpoint>(CheckpointErrorCode.InvalidRequest);
        }

        if (!File.Exists(_options.DatabasePath))
        {
            return Fail<LoadedCampaignCheckpoint>(CheckpointErrorCode.StorageSchemaIncompatible, campaignId: campaignId);
        }

        var campaignIdKey = campaignId.ToString("D");

        for (var attempt = 0; attempt <= MaxBusyRetries; attempt++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Fail<LoadedCampaignCheckpoint>(CheckpointErrorCode.OperationCancelled, campaignId: campaignId);
            }

            try
            {
                await using var connection = CreateConnection(SqliteOpenMode.ReadWrite);
                await connection.OpenAsync(cancellationToken);
                await ConfigureBasePragmasAsync(connection, cancellationToken);

                await using var db = CreateDbContext(connection);
                var schemaError = await VerifySchemaReadyForOperationAsync(db, connection, transaction: null, cancellationToken);
                if (schemaError is not null)
                {
                    return Fail<LoadedCampaignCheckpoint>(schemaError.Value, campaignId: campaignId);
                }

                var row = await db.CampaignCheckpoints
                    .AsNoTracking()
                    .SingleOrDefaultAsync(x => x.CampaignId == campaignIdKey, cancellationToken);
                if (row is null)
                {
                    return Fail<LoadedCampaignCheckpoint>(CheckpointErrorCode.NotFound, campaignId: campaignId);
                }

                var materialized = CampaignCheckpointStorageSupport.VerifyAndMaterializeLatestRow(row, campaignId);
                return materialized.IsSuccess
                    ? materialized
                    : Fail<LoadedCampaignCheckpoint>(materialized.Error!.Value, campaignId: campaignId);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return Fail<LoadedCampaignCheckpoint>(CheckpointErrorCode.OperationCancelled, campaignId: campaignId);
            }
            catch (Exception ex)
            {
                if (IsBusyOrLocked(ex) && attempt < MaxBusyRetries)
                {
                    await DelayForBusyRetryAsync(attempt, cancellationToken);
                    continue;
                }

                return Fail<LoadedCampaignCheckpoint>(
                    ClassifyStorageException(ex, isSchemaProbe: false),
                    campaignId: campaignId);
            }
        }

        return Fail<LoadedCampaignCheckpoint>(CheckpointErrorCode.StorageUnavailable, campaignId: campaignId);
    }

    public async Task<CheckpointOperationResult<LoadedCampaignCheckpoint>> LoadRevisionAsync(
        Guid campaignId,
        long checkpointRevision,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Fail<LoadedCampaignCheckpoint>(CheckpointErrorCode.OperationCancelled, campaignId: campaignId);
        }

        if (campaignId == Guid.Empty || checkpointRevision <= 0)
        {
            return Fail<LoadedCampaignCheckpoint>(CheckpointErrorCode.InvalidRequest);
        }

        if (!File.Exists(_options.DatabasePath))
        {
            return Fail<LoadedCampaignCheckpoint>(CheckpointErrorCode.StorageSchemaIncompatible, campaignId: campaignId);
        }

        var campaignIdKey = campaignId.ToString("D");

        for (var attempt = 0; attempt <= MaxBusyRetries; attempt++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Fail<LoadedCampaignCheckpoint>(CheckpointErrorCode.OperationCancelled, campaignId: campaignId);
            }

            try
            {
                await using var connection = CreateConnection(SqliteOpenMode.ReadWrite);
                await connection.OpenAsync(cancellationToken);
                await ConfigureBasePragmasAsync(connection, cancellationToken);

                await using var db = CreateDbContext(connection);
                var schemaError = await VerifySchemaReadyForOperationAsync(db, connection, transaction: null, cancellationToken);
                if (schemaError is not null)
                {
                    return Fail<LoadedCampaignCheckpoint>(schemaError.Value, campaignId: campaignId);
                }

                var row = await db.CampaignCheckpointRevisions
                    .AsNoTracking()
                    .SingleOrDefaultAsync(
                        x => x.CampaignId == campaignIdKey && x.CheckpointRevision == checkpointRevision,
                        cancellationToken);
                if (row is null)
                {
                    return Fail<LoadedCampaignCheckpoint>(CheckpointErrorCode.NotFound, campaignId: campaignId);
                }

                var materialized = CampaignCheckpointStorageSupport.VerifyAndMaterializeRevisionRow(row, campaignId, checkpointRevision);
                return materialized.IsSuccess
                    ? materialized
                    : Fail<LoadedCampaignCheckpoint>(materialized.Error!.Value, campaignId: campaignId);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return Fail<LoadedCampaignCheckpoint>(CheckpointErrorCode.OperationCancelled, campaignId: campaignId);
            }
            catch (Exception ex)
            {
                if (IsBusyOrLocked(ex) && attempt < MaxBusyRetries)
                {
                    await DelayForBusyRetryAsync(attempt, cancellationToken);
                    continue;
                }

                return Fail<LoadedCampaignCheckpoint>(
                    ClassifyStorageException(ex, isSchemaProbe: false),
                    campaignId: campaignId);
            }
        }

        return Fail<LoadedCampaignCheckpoint>(CheckpointErrorCode.StorageUnavailable, campaignId: campaignId);
    }

    public async Task<CheckpointOperationResult<IReadOnlyList<CampaignCheckpointMetadata>>> ListCampaignsAsync(
        int maxCount = 64,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Fail<IReadOnlyList<CampaignCheckpointMetadata>>(CheckpointErrorCode.OperationCancelled);
        }

        if (maxCount is < 1 or > CheckpointProtocol.MaxListCampaignsCount)
        {
            return Fail<IReadOnlyList<CampaignCheckpointMetadata>>(CheckpointErrorCode.InvalidRequest);
        }

        if (!File.Exists(_options.DatabasePath))
        {
            return Fail<IReadOnlyList<CampaignCheckpointMetadata>>(CheckpointErrorCode.StorageSchemaIncompatible);
        }

        for (var attempt = 0; attempt <= MaxBusyRetries; attempt++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Fail<IReadOnlyList<CampaignCheckpointMetadata>>(CheckpointErrorCode.OperationCancelled);
            }

            try
            {
                await using var connection = CreateConnection(SqliteOpenMode.ReadWrite);
                await connection.OpenAsync(cancellationToken);
                await ConfigureBasePragmasAsync(connection, cancellationToken);

                await using var db = CreateDbContext(connection);
                var schemaError = await VerifySchemaReadyForOperationAsync(db, connection, transaction: null, cancellationToken);
                if (schemaError is not null)
                {
                    return Fail<IReadOnlyList<CampaignCheckpointMetadata>>(schemaError.Value);
                }

                var rows = await db.CampaignCheckpoints
                    .AsNoTracking()
                    .OrderByDescending(x => x.UpdatedAtUtc)
                    .ThenBy(x => x.CampaignId)
                    .Take(maxCount)
                    .Select(x => new
                    {
                        x.CampaignId,
                        x.RoomId,
                        x.SchemaVersion,
                        x.CheckpointRevision,
                        x.GameRevision,
                        x.RoomRevision,
                        x.ScenarioId,
                        x.ScenarioVersion,
                        x.ScenarioSha256,
                        x.CreatedAtUtc,
                        x.UpdatedAtUtc,
                        x.PayloadSha256,
                        x.PayloadBytes
                    })
                    .ToListAsync(cancellationToken);

                var items = new CampaignCheckpointMetadata[rows.Count];
                for (var i = 0; i < rows.Count; i++)
                {
                    var row = rows[i];
                    var metadataRow = new CampaignCheckpointStorageSupport.CampaignMetadataRow(
                        row.CampaignId,
                        row.RoomId,
                        row.SchemaVersion,
                        row.CheckpointRevision,
                        row.GameRevision,
                        row.RoomRevision,
                        row.ScenarioId,
                        row.ScenarioVersion,
                        row.ScenarioSha256,
                        row.CreatedAtUtc,
                        row.UpdatedAtUtc,
                        row.PayloadSha256,
                        row.PayloadBytes);
                    if (!CampaignCheckpointStorageSupport.TryParseMetadataRow(metadataRow, out var metadata) || metadata is null)
                    {
                        return Fail<IReadOnlyList<CampaignCheckpointMetadata>>(CheckpointErrorCode.DataCorrupted);
                    }

                    items[i] = metadata;
                }

                return CheckpointOperationResult<IReadOnlyList<CampaignCheckpointMetadata>>.Success(
                    Array.AsReadOnly(items));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return Fail<IReadOnlyList<CampaignCheckpointMetadata>>(CheckpointErrorCode.OperationCancelled);
            }
            catch (Exception ex)
            {
                if (IsBusyOrLocked(ex) && attempt < MaxBusyRetries)
                {
                    await DelayForBusyRetryAsync(attempt, cancellationToken);
                    continue;
                }

                return Fail<IReadOnlyList<CampaignCheckpointMetadata>>(
                    ClassifyStorageException(ex, isSchemaProbe: false));
            }
        }

        return Fail<IReadOnlyList<CampaignCheckpointMetadata>>(CheckpointErrorCode.StorageUnavailable);
    }

    private SqliteConnection CreateConnection(SqliteOpenMode mode)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = _options.DatabasePath,
            Mode = mode,
            Pooling = false,
            ForeignKeys = true,
            DefaultTimeout = Math.Max(1, (_options.BusyTimeoutMilliseconds + 999) / 1000)
        };
        return new SqliteConnection(builder.ToString());
    }

    private static CampaignPersistenceDbContext CreateDbContext(SqliteConnection connection)
    {
        var dbOptions = new DbContextOptionsBuilder<CampaignPersistenceDbContext>()
            .UseSqlite(connection)
            .Options;
        return new CampaignPersistenceDbContext(dbOptions);
    }

    private async Task ConfigureBasePragmasAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await ExecutePragmaAsync(connection, $"PRAGMA busy_timeout = {_options.BusyTimeoutMilliseconds};", cancellationToken);
        await ExecutePragmaAsync(connection, "PRAGMA foreign_keys = ON;", cancellationToken);
    }

    private static async Task ExecutePragmaAsync(
        SqliteConnection connection,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<bool> RunQuickIntegrityCheckAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA quick_check(1);";
        var result = await cmd.ExecuteScalarAsync(cancellationToken);
        return string.Equals(result as string, "ok", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<HashSet<string>> ReadUserTablesAsync(
        SqliteConnection connection,
        DbTransaction? transaction,
        CancellationToken cancellationToken)
    {
        var tables = new HashSet<string>(StringComparer.Ordinal);
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction as SqliteTransaction;
        cmd.CommandText =
            "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            if (!reader.IsDBNull(0))
            {
                tables.Add(reader.GetString(0));
            }
        }

        return tables;
    }

    private static async Task CreateSchemaTablesAsync(
        SqliteConnection connection,
        DbTransaction transaction,
        CancellationToken cancellationToken)
    {
        const string ddl = """
            CREATE TABLE persistence_schema_metadata (
                id INTEGER NOT NULL PRIMARY KEY CHECK (id = 1),
                schema_version INTEGER NOT NULL,
                initialized_at_utc TEXT NOT NULL
            );

            CREATE TABLE campaign_checkpoints (
                campaign_id TEXT NOT NULL PRIMARY KEY,
                room_id TEXT NOT NULL,
                schema_version INTEGER NOT NULL,
                checkpoint_revision INTEGER NOT NULL CHECK (checkpoint_revision >= 1),
                game_revision INTEGER NOT NULL CHECK (game_revision >= 1),
                room_revision INTEGER NOT NULL CHECK (room_revision >= 1),
                scenario_id TEXT NULL,
                scenario_version INTEGER NULL,
                scenario_sha256 TEXT NULL,
                created_at_utc TEXT NOT NULL,
                updated_at_utc TEXT NOT NULL,
                payload_utf8 BLOB NOT NULL,
                payload_sha256 TEXT NOT NULL,
                payload_bytes INTEGER NOT NULL CHECK (payload_bytes >= 1)
            );

            CREATE INDEX ix_campaign_checkpoints_updated_at_utc
                ON campaign_checkpoints (updated_at_utc);

            CREATE TABLE campaign_checkpoint_revisions (
                campaign_id TEXT NOT NULL,
                checkpoint_revision INTEGER NOT NULL CHECK (checkpoint_revision >= 1),
                room_id TEXT NOT NULL,
                schema_version INTEGER NOT NULL,
                game_revision INTEGER NOT NULL CHECK (game_revision >= 1),
                room_revision INTEGER NOT NULL CHECK (room_revision >= 1),
                created_at_utc TEXT NOT NULL,
                updated_at_utc TEXT NOT NULL,
                payload_utf8 BLOB NOT NULL,
                payload_sha256 TEXT NOT NULL,
                payload_bytes INTEGER NOT NULL CHECK (payload_bytes >= 1),
                PRIMARY KEY (campaign_id, checkpoint_revision),
                FOREIGN KEY (campaign_id) REFERENCES campaign_checkpoints (campaign_id) ON DELETE RESTRICT
            );
            """;

        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction as SqliteTransaction;
        cmd.CommandText = ddl;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<CheckpointErrorCode?> ValidateExistingSchemaAsync(
        CampaignPersistenceDbContext db,
        SqliteConnection connection,
        DbTransaction? transaction,
        HashSet<string> existingTables,
        CancellationToken cancellationToken)
    {
        for (var i = 0; i < CampaignCheckpointStorageSupport.RequiredTables.Length; i++)
        {
            if (!existingTables.Contains(CampaignCheckpointStorageSupport.RequiredTables[i]))
            {
                return CheckpointErrorCode.StorageSchemaIncompatible;
            }
        }

        foreach (var pair in CampaignCheckpointStorageSupport.RequiredColumns)
        {
            var actualColumns = await ReadTableColumnsAsync(connection, transaction, pair.Key, cancellationToken);
            for (var i = 0; i < pair.Value.Length; i++)
            {
                if (!actualColumns.Contains(pair.Value[i]))
                {
                    return CheckpointErrorCode.StorageSchemaIncompatible;
                }
            }
        }

        var metadataRows = await db.SchemaMetadata.AsNoTracking().ToListAsync(cancellationToken);
        if (metadataRows.Count != 1)
        {
            return CheckpointErrorCode.StorageSchemaIncompatible;
        }

        var metadata = metadataRows[0];
        if (metadata.Id != 1 || metadata.SchemaVersion != CheckpointProtocol.StorageSchemaVersion)
        {
            return CheckpointErrorCode.StorageSchemaIncompatible;
        }

        return null;
    }

    private static async Task<CheckpointErrorCode?> VerifySchemaReadyForOperationAsync(
        CampaignPersistenceDbContext db,
        SqliteConnection connection,
        DbTransaction? transaction,
        CancellationToken cancellationToken)
    {
        try
        {
            var existingTables = await ReadUserTablesAsync(connection, transaction, cancellationToken);
            if (existingTables.Count == 0)
            {
                return CheckpointErrorCode.StorageSchemaIncompatible;
            }

            return await ValidateExistingSchemaAsync(db, connection, transaction, existingTables, cancellationToken);
        }
        catch (Exception ex) when (!IsBusyOrLocked(ex))
        {
            return ClassifyStorageException(ex, isSchemaProbe: true);
        }
    }

    private static async Task<HashSet<string>> ReadTableColumnsAsync(
        SqliteConnection connection,
        DbTransaction? transaction,
        string tableName,
        CancellationToken cancellationToken)
    {
        var columns = new HashSet<string>(StringComparer.Ordinal);
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction as SqliteTransaction;
        // tableName comes exclusively from our compile-time constant RequiredColumns dictionary.
        cmd.CommandText = $"PRAGMA table_info({tableName});";
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            if (!reader.IsDBNull(1))
            {
                columns.Add(reader.GetString(1));
            }
        }

        return columns;
    }

    private static SqliteException? FindSqliteException(Exception ex)
    {
        var current = ex;
        while (current is not null)
        {
            if (current is SqliteException sqliteEx)
            {
                return sqliteEx;
            }

            current = current.InnerException;
        }

        return null;
    }

    private static bool IsBusyOrLocked(Exception ex)
    {
        var sqlite = FindSqliteException(ex);
        return sqlite is { SqliteErrorCode: SqliteErrorCodeBusy or SqliteErrorCodeLocked };
    }

    private static CheckpointErrorCode ClassifyStorageException(Exception ex, bool isSchemaProbe)
    {
        var sqlite = FindSqliteException(ex);
        if (sqlite is not null)
        {
            return sqlite.SqliteErrorCode switch
            {
                SqliteErrorCodeCorrupt or SqliteErrorCodeNotADb or SqliteErrorCodeFormat => CheckpointErrorCode.DataCorrupted,
                SqliteErrorCodeError when isSchemaProbe => CheckpointErrorCode.StorageSchemaIncompatible,
                _ => CheckpointErrorCode.StorageUnavailable
            };
        }

        return CheckpointErrorCode.StorageUnavailable;
    }

    private static Task DelayForBusyRetryAsync(int attempt, CancellationToken cancellationToken) =>
        Task.Delay(15 * (attempt + 1), cancellationToken);

    private CheckpointOperationResult<T> Fail<T>(
        CheckpointErrorCode error,
        long? currentCheckpointRevision = null,
        Guid? campaignId = null) =>
        CampaignCheckpointStorageSupport.Fail<T>(_logger, error, currentCheckpointRevision, campaignId);
}
