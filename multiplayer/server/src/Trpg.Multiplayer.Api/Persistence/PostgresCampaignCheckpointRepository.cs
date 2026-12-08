using System.Buffers.Binary;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Trpg.Multiplayer.Api.Persistence;

internal readonly record struct PostgresFaultInfo(
    string SqlState,
    string? TableName,
    string? ConstraintName);

/// <summary>
/// Server-internal transactional EF Core PostgreSQL repository for durable campaign checkpoints.
/// Mirrors <see cref="SqliteCampaignCheckpointRepository"/> semantics: explicit schema-version validation
/// without altering preexisting schemas, atomic compare-and-swap revisions with row-level locking,
/// SHA-256 integrity verification, bounded revision history, strict SQLSTATE classification,
/// and sanitized fixed errors without logging raw payloads, secrets, or connection strings.
/// </summary>
internal sealed class PostgresCampaignCheckpointRepository : ICampaignCheckpointRepository
{
    internal const string CampaignCheckpointsPrimaryKeyName = "pk_campaign_checkpoints";
    internal const string CampaignCheckpointsDefaultPrimaryKeyName = "campaign_checkpoints_pkey";

    internal const string SqlStateUniqueViolation = "23505";
    internal const string SqlStateInvalidSchemaName = "3F000";
    internal const string SqlStateSerializationFailure = "40001";
    internal const string SqlStateDeadlockDetected = "40P01";
    internal const string SqlStateUndefinedColumn = "42703";
    internal const string SqlStateUndefinedTable = "42P01";
    internal const string SqlStateLockNotAvailable = "55P03";
    internal const string SqlStateQueryCanceled = "57014";
    internal const string SqlStateDataCorrupted = "XX001";
    internal const string SqlStateIndexCorrupted = "XX002";

    private const int MaxTransientRetries = 4;

    private const string LockCampaignCheckpointSql = """
        SELECT campaign_id, room_id, schema_version, checkpoint_revision, game_revision, room_revision,
               scenario_id, scenario_version, scenario_sha256, created_at_utc, updated_at_utc,
               payload_utf8, payload_sha256, payload_bytes
        FROM campaign_checkpoints
        WHERE campaign_id = {0}
        FOR UPDATE
        """;

    private readonly PostgresCampaignPersistenceOptions _options;
    private readonly ILogger<PostgresCampaignCheckpointRepository>? _logger;

    public PostgresCampaignCheckpointRepository(
        PostgresCampaignPersistenceOptions options,
        ILogger<PostgresCampaignCheckpointRepository>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _logger = logger;
    }

    /// <summary>
    /// Internal test seam executed inside the active PostgreSQL transaction after EF Core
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

        for (var attempt = 0; attempt <= MaxTransientRetries; attempt++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Fail<bool>(CheckpointErrorCode.OperationCancelled);
            }

            try
            {
                await using var connection = CreateConnection();
                await connection.OpenAsync(cancellationToken);

                await using var db = CreateDbContext(connection);
                await using var transaction = await connection.BeginTransactionAsync(
                    IsolationLevel.ReadCommitted,
                    cancellationToken);
                await db.Database.UseTransactionAsync(transaction, cancellationToken);

                if (!await SchemaExistsAsync(connection, transaction, _options.Schema, cancellationToken))
                {
                    await CampaignCheckpointStorageSupport.TryRollbackAsync(transaction);
                    return Fail<bool>(CheckpointErrorCode.StorageSchemaIncompatible);
                }

                await AcquireSchemaInitAdvisoryLockAsync(connection, transaction, _options.Schema, cancellationToken);

                var existingTables = await ReadUserTablesAsync(connection, transaction, _options.Schema, cancellationToken);
                if (existingTables.Count == 0)
                {
                    await CreateSchemaTablesAsync(connection, transaction, _options.Schema, cancellationToken);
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

                var schemaError = await ValidateExistingSchemaAsync(
                    db,
                    connection,
                    transaction,
                    _options.Schema,
                    existingTables,
                    cancellationToken);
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
            catch (Exception ex) when (IsQueryCanceledByToken(ex, cancellationToken))
            {
                return Fail<bool>(CheckpointErrorCode.OperationCancelled);
            }
            catch (Exception ex)
            {
                if (IsTransientRetryable(ex) && attempt < MaxTransientRetries)
                {
                    await DelayForTransientRetryAsync(attempt, cancellationToken);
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

        var encoded = encodedResult.Value!;
        var campaignIdKey = envelope.CampaignId.ToString("D");
        var roomIdKey = envelope.RoomId.ToString("D");
        var createdAtText = CampaignCheckpointStorageSupport.FormatUtc(envelope.CreatedAtUtc);
        var updatedAtText = CampaignCheckpointStorageSupport.FormatUtc(envelope.UpdatedAtUtc);

        for (var attempt = 0; attempt <= MaxTransientRetries; attempt++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Fail<SavedCheckpointReceipt>(CheckpointErrorCode.OperationCancelled, campaignId: envelope.CampaignId);
            }

            try
            {
                await using var connection = CreateConnection();
                await connection.OpenAsync(cancellationToken);

                await using var db = CreateDbContext(connection);
                await using var transaction = await connection.BeginTransactionAsync(
                    IsolationLevel.ReadCommitted,
                    cancellationToken);
                await db.Database.UseTransactionAsync(transaction, cancellationToken);

                var schemaError = await VerifySchemaReadyForOperationAsync(
                    db,
                    connection,
                    transaction,
                    _options.Schema,
                    cancellationToken);
                if (schemaError is not null)
                {
                    await CampaignCheckpointStorageSupport.TryRollbackAsync(transaction);
                    return Fail<SavedCheckpointReceipt>(schemaError.Value, campaignId: envelope.CampaignId);
                }

                var matched = await db.CampaignCheckpoints
                    .FromSqlRaw(LockCampaignCheckpointSql, campaignIdKey)
                    .ToListAsync(cancellationToken);
                if (matched.Count > 1)
                {
                    await CampaignCheckpointStorageSupport.TryRollbackAsync(transaction);
                    return Fail<SavedCheckpointReceipt>(CheckpointErrorCode.DataCorrupted, campaignId: envelope.CampaignId);
                }

                var existing = matched.Count == 1 ? matched[0] : null;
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
            catch (Exception ex) when (IsQueryCanceledByToken(ex, cancellationToken))
            {
                return Fail<SavedCheckpointReceipt>(
                    CheckpointErrorCode.OperationCancelled,
                    campaignId: envelope.CampaignId);
            }
            catch (Exception ex) when (IsExpectedDuplicateCreateConflict(ex, expectedCheckpointRevision))
            {
                var currentRevision = await TryReadCommittedRevisionAsync(campaignIdKey, cancellationToken);
                return Fail<SavedCheckpointReceipt>(
                    CheckpointErrorCode.AlreadyExists,
                    currentRevision,
                    envelope.CampaignId);
            }
            catch (Exception ex)
            {
                if (IsTransientRetryable(ex) && attempt < MaxTransientRetries)
                {
                    await DelayForTransientRetryAsync(attempt, cancellationToken);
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

        var campaignIdKey = campaignId.ToString("D");

        for (var attempt = 0; attempt <= MaxTransientRetries; attempt++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Fail<LoadedCampaignCheckpoint>(CheckpointErrorCode.OperationCancelled, campaignId: campaignId);
            }

            try
            {
                await using var connection = CreateConnection();
                await connection.OpenAsync(cancellationToken);

                await using var db = CreateDbContext(connection);
                var schemaError = await VerifySchemaReadyForOperationAsync(
                    db,
                    connection,
                    transaction: null,
                    _options.Schema,
                    cancellationToken);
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
            catch (Exception ex) when (IsQueryCanceledByToken(ex, cancellationToken))
            {
                return Fail<LoadedCampaignCheckpoint>(CheckpointErrorCode.OperationCancelled, campaignId: campaignId);
            }
            catch (Exception ex)
            {
                if (IsTransientRetryable(ex) && attempt < MaxTransientRetries)
                {
                    await DelayForTransientRetryAsync(attempt, cancellationToken);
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

        var campaignIdKey = campaignId.ToString("D");

        for (var attempt = 0; attempt <= MaxTransientRetries; attempt++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Fail<LoadedCampaignCheckpoint>(CheckpointErrorCode.OperationCancelled, campaignId: campaignId);
            }

            try
            {
                await using var connection = CreateConnection();
                await connection.OpenAsync(cancellationToken);

                await using var db = CreateDbContext(connection);
                var schemaError = await VerifySchemaReadyForOperationAsync(
                    db,
                    connection,
                    transaction: null,
                    _options.Schema,
                    cancellationToken);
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

                var materialized = CampaignCheckpointStorageSupport.VerifyAndMaterializeRevisionRow(
                    row,
                    campaignId,
                    checkpointRevision);
                return materialized.IsSuccess
                    ? materialized
                    : Fail<LoadedCampaignCheckpoint>(materialized.Error!.Value, campaignId: campaignId);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return Fail<LoadedCampaignCheckpoint>(CheckpointErrorCode.OperationCancelled, campaignId: campaignId);
            }
            catch (Exception ex) when (IsQueryCanceledByToken(ex, cancellationToken))
            {
                return Fail<LoadedCampaignCheckpoint>(CheckpointErrorCode.OperationCancelled, campaignId: campaignId);
            }
            catch (Exception ex)
            {
                if (IsTransientRetryable(ex) && attempt < MaxTransientRetries)
                {
                    await DelayForTransientRetryAsync(attempt, cancellationToken);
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

        for (var attempt = 0; attempt <= MaxTransientRetries; attempt++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Fail<IReadOnlyList<CampaignCheckpointMetadata>>(CheckpointErrorCode.OperationCancelled);
            }

            try
            {
                await using var connection = CreateConnection();
                await connection.OpenAsync(cancellationToken);

                await using var db = CreateDbContext(connection);
                var schemaError = await VerifySchemaReadyForOperationAsync(
                    db,
                    connection,
                    transaction: null,
                    _options.Schema,
                    cancellationToken);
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
            catch (Exception ex) when (IsQueryCanceledByToken(ex, cancellationToken))
            {
                return Fail<IReadOnlyList<CampaignCheckpointMetadata>>(CheckpointErrorCode.OperationCancelled);
            }
            catch (Exception ex)
            {
                if (IsTransientRetryable(ex) && attempt < MaxTransientRetries)
                {
                    await DelayForTransientRetryAsync(attempt, cancellationToken);
                    continue;
                }

                return Fail<IReadOnlyList<CampaignCheckpointMetadata>>(
                    ClassifyStorageException(ex, isSchemaProbe: false));
            }
        }

        return Fail<IReadOnlyList<CampaignCheckpointMetadata>>(CheckpointErrorCode.StorageUnavailable);
    }

    public override string ToString() =>
        $"PostgresCampaignCheckpointRepository(Schema={_options.Schema})";

    internal static bool IsExpectedDuplicateCreateConflict(PostgresFaultInfo fault, long expectedCheckpointRevision) =>
        expectedCheckpointRevision == 0
        && string.Equals(fault.SqlState, SqlStateUniqueViolation, StringComparison.Ordinal)
        && string.Equals(fault.TableName, CampaignCheckpointStorageSupport.CampaignCheckpointsTable, StringComparison.Ordinal)
        && (string.Equals(fault.ConstraintName, CampaignCheckpointsPrimaryKeyName, StringComparison.Ordinal)
            || string.Equals(fault.ConstraintName, CampaignCheckpointsDefaultPrimaryKeyName, StringComparison.Ordinal));

    internal static bool IsTransientPostgresSqlState(string? sqlState) =>
        string.Equals(sqlState, SqlStateSerializationFailure, StringComparison.Ordinal)
        || string.Equals(sqlState, SqlStateDeadlockDetected, StringComparison.Ordinal)
        || string.Equals(sqlState, SqlStateLockNotAvailable, StringComparison.Ordinal);

    internal static CheckpointErrorCode ClassifyPostgresSqlState(string? sqlState, bool isSchemaProbe) =>
        sqlState switch
        {
            SqlStateDataCorrupted or SqlStateIndexCorrupted => CheckpointErrorCode.DataCorrupted,
            SqlStateUndefinedTable or SqlStateUndefinedColumn or SqlStateInvalidSchemaName when isSchemaProbe
                => CheckpointErrorCode.StorageSchemaIncompatible,
            _ => CheckpointErrorCode.StorageUnavailable
        };

    private NpgsqlConnection CreateConnection() =>
        new(_options.GetConnectionString());

    private static CampaignPersistenceDbContext CreateDbContext(NpgsqlConnection connection)
    {
        var dbOptions = new DbContextOptionsBuilder<CampaignPersistenceDbContext>()
            .UseNpgsql(connection)
            .Options;
        return new CampaignPersistenceDbContext(dbOptions);
    }

    private static async Task<bool> SchemaExistsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string schema,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT 1 FROM pg_catalog.pg_namespace WHERE nspname = @schema;";
        cmd.Parameters.AddWithValue("schema", schema);
        var result = await cmd.ExecuteScalarAsync(cancellationToken);
        return result is not null and not DBNull;
    }

    private static async Task AcquireSchemaInitAdvisoryLockAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string schema,
        CancellationToken cancellationToken)
    {
        var lockKey = ComputeSchemaInitAdvisoryLockKey(schema);

        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT pg_advisory_xact_lock(@lockKey);";
        cmd.Parameters.AddWithValue("lockKey", lockKey);
        _ = await cmd.ExecuteScalarAsync(cancellationToken);
    }

    private static long ComputeSchemaInitAdvisoryLockKey(string schema)
    {
        var keyBytes = Encoding.UTF8.GetBytes("trpg:campaign_persistence:init:" + schema);
        var hash = SHA256.HashData(keyBytes);
        return BinaryPrimitives.ReadInt64BigEndian(hash);
    }

    private static async Task<HashSet<string>> ReadUserTablesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string schema,
        CancellationToken cancellationToken)
    {
        var tables = new HashSet<string>(StringComparer.Ordinal);
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            SELECT c.relname
            FROM pg_catalog.pg_class c
            JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = @schema
              AND c.relkind IN ('r', 'p');
            """;
        cmd.Parameters.AddWithValue("schema", schema);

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

    private static async Task<HashSet<string>> ReadTableColumnsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string schema,
        string tableName,
        CancellationToken cancellationToken)
    {
        var columns = new HashSet<string>(StringComparer.Ordinal);
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            SELECT a.attname
            FROM pg_catalog.pg_attribute a
            JOIN pg_catalog.pg_class c ON c.oid = a.attrelid
            JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = @schema
              AND c.relname = @table
              AND c.relkind IN ('r', 'p')
              AND a.attnum > 0
              AND NOT a.attisdropped;
            """;
        cmd.Parameters.AddWithValue("schema", schema);
        cmd.Parameters.AddWithValue("table", tableName);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            if (!reader.IsDBNull(0))
            {
                columns.Add(reader.GetString(0));
            }
        }

        return columns;
    }

    private static async Task CreateSchemaTablesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string schema,
        CancellationToken cancellationToken)
    {
        // Schema is validated by PostgresCampaignPersistenceOptions as strictly [a-z_][a-z0-9_]{0,62}.
        var quotedSchema = $"\"{schema}\"";
        var ddl = $"""
            CREATE TABLE {quotedSchema}."persistence_schema_metadata" (
                id INTEGER NOT NULL,
                schema_version INTEGER NOT NULL,
                initialized_at_utc TEXT NOT NULL,
                CONSTRAINT pk_persistence_schema_metadata PRIMARY KEY (id),
                CONSTRAINT ck_persistence_schema_metadata_singleton CHECK (id = 1)
            );

            CREATE TABLE {quotedSchema}."campaign_checkpoints" (
                campaign_id TEXT NOT NULL,
                room_id TEXT NOT NULL,
                schema_version INTEGER NOT NULL,
                checkpoint_revision BIGINT NOT NULL,
                game_revision BIGINT NOT NULL,
                room_revision BIGINT NOT NULL,
                scenario_id TEXT NULL,
                scenario_version INTEGER NULL,
                scenario_sha256 TEXT NULL,
                created_at_utc TEXT NOT NULL,
                updated_at_utc TEXT NOT NULL,
                payload_utf8 BYTEA NOT NULL,
                payload_sha256 TEXT NOT NULL,
                payload_bytes INTEGER NOT NULL,
                CONSTRAINT {CampaignCheckpointsPrimaryKeyName} PRIMARY KEY (campaign_id),
                CONSTRAINT ck_campaign_checkpoints_checkpoint_revision CHECK (checkpoint_revision >= 1),
                CONSTRAINT ck_campaign_checkpoints_game_revision CHECK (game_revision >= 1),
                CONSTRAINT ck_campaign_checkpoints_room_revision CHECK (room_revision >= 1),
                CONSTRAINT ck_campaign_checkpoints_payload_bytes CHECK (payload_bytes >= 1)
            );

            CREATE INDEX ix_campaign_checkpoints_updated_at_utc
                ON {quotedSchema}."campaign_checkpoints" (updated_at_utc DESC, campaign_id ASC);

            CREATE TABLE {quotedSchema}."campaign_checkpoint_revisions" (
                campaign_id TEXT NOT NULL,
                checkpoint_revision BIGINT NOT NULL,
                room_id TEXT NOT NULL,
                schema_version INTEGER NOT NULL,
                game_revision BIGINT NOT NULL,
                room_revision BIGINT NOT NULL,
                created_at_utc TEXT NOT NULL,
                updated_at_utc TEXT NOT NULL,
                payload_utf8 BYTEA NOT NULL,
                payload_sha256 TEXT NOT NULL,
                payload_bytes INTEGER NOT NULL,
                CONSTRAINT pk_campaign_checkpoint_revisions PRIMARY KEY (campaign_id, checkpoint_revision),
                CONSTRAINT fk_campaign_checkpoint_revisions_campaign_id
                    FOREIGN KEY (campaign_id)
                    REFERENCES {quotedSchema}."campaign_checkpoints" (campaign_id)
                    ON DELETE RESTRICT,
                CONSTRAINT ck_campaign_checkpoint_revisions_checkpoint_revision CHECK (checkpoint_revision >= 1),
                CONSTRAINT ck_campaign_checkpoint_revisions_game_revision CHECK (game_revision >= 1),
                CONSTRAINT ck_campaign_checkpoint_revisions_room_revision CHECK (room_revision >= 1),
                CONSTRAINT ck_campaign_checkpoint_revisions_payload_bytes CHECK (payload_bytes >= 1)
            );
            """;

        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = ddl;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<CheckpointErrorCode?> ValidateExistingSchemaAsync(
        CampaignPersistenceDbContext db,
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string schema,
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
            var actualColumns = await ReadTableColumnsAsync(connection, transaction, schema, pair.Key, cancellationToken);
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
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string schema,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!await SchemaExistsAsync(connection, transaction, schema, cancellationToken))
            {
                return CheckpointErrorCode.StorageSchemaIncompatible;
            }

            var existingTables = await ReadUserTablesAsync(connection, transaction, schema, cancellationToken);
            if (existingTables.Count == 0)
            {
                return CheckpointErrorCode.StorageSchemaIncompatible;
            }

            return await ValidateExistingSchemaAsync(db, connection, transaction, schema, existingTables, cancellationToken);
        }
        catch (Exception ex) when (!IsTransientRetryable(ex) && !cancellationToken.IsCancellationRequested)
        {
            return ClassifyStorageException(ex, isSchemaProbe: true);
        }
    }

    private async Task<long?> TryReadCommittedRevisionAsync(string campaignIdKey, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT checkpoint_revision FROM campaign_checkpoints WHERE campaign_id = @campaignId;";
            cmd.Parameters.AddWithValue("campaignId", campaignIdKey);
            var scalar = await cmd.ExecuteScalarAsync(cancellationToken);
            return scalar is long revision && revision > 0 ? revision : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static PostgresException? FindPostgresException(Exception ex)
    {
        var current = ex;
        while (current is not null)
        {
            if (current is PostgresException postgresException)
            {
                return postgresException;
            }

            current = current.InnerException;
        }

        return null;
    }

    private static bool IsExpectedDuplicateCreateConflict(Exception ex, long expectedCheckpointRevision)
    {
        var pg = FindPostgresException(ex);
        return pg is not null
            && IsExpectedDuplicateCreateConflict(
                new PostgresFaultInfo(pg.SqlState, pg.TableName, pg.ConstraintName),
                expectedCheckpointRevision);
    }

    private static bool IsQueryCanceledByToken(Exception ex, CancellationToken cancellationToken)
    {
        if (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        var pg = FindPostgresException(ex);
        return pg is not null && string.Equals(pg.SqlState, SqlStateQueryCanceled, StringComparison.Ordinal);
    }

    private static bool IsTransientRetryable(Exception ex)
    {
        var pg = FindPostgresException(ex);
        return pg is not null && IsTransientPostgresSqlState(pg.SqlState);
    }

    private static CheckpointErrorCode ClassifyStorageException(Exception ex, bool isSchemaProbe)
    {
        var pg = FindPostgresException(ex);
        return pg is not null
            ? ClassifyPostgresSqlState(pg.SqlState, isSchemaProbe)
            : CheckpointErrorCode.StorageUnavailable;
    }

    private static Task DelayForTransientRetryAsync(int attempt, CancellationToken cancellationToken) =>
        Task.Delay(15 * (attempt + 1), cancellationToken);

    private CheckpointOperationResult<T> Fail<T>(
        CheckpointErrorCode error,
        long? currentCheckpointRevision = null,
        Guid? campaignId = null) =>
        CampaignCheckpointStorageSupport.Fail<T>(_logger, error, currentCheckpointRevision, campaignId);
}
