using System.Buffers.Binary;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace Trpg.Multiplayer.Api.Persistence;

internal enum CheckpointMigrationMode
{
    DryRun,
    Apply,
    VerifyOnly
}

internal enum CheckpointMigrationCommitState
{
    NotAttempted,
    RolledBack,
    Committed,
    Uncertain
}

internal enum CheckpointMigrationTargetSchemaState
{
    Unknown,
    Missing,
    Unsafe,
    Incompatible,
    EmptyUninitialized,
    InitializedEmpty,
    Populated
}

internal enum CheckpointMigrationErrorCode
{
    InvalidArguments,
    InvalidConfiguration,
    SourceNotFound,
    SourceNotOfflineBackup,
    SourceCorrupted,
    SourceSchemaIncompatible,
    SourceLimitExceeded,
    TargetSchemaUnsafe,
    TargetSchemaIncompatible,
    TargetNotEmpty,
    TargetUnavailable,
    VerificationMismatch,
    OperationCancelled
}

/// <summary>
/// Fixed allowlisted safe error codes and messages for SQLite to PostgreSQL checkpoint migration.
/// Never echoes connection strings, credentials, file paths, raw SQL, payloads, recovery proofs,
/// recovery verifiers, or raw exception details.
/// </summary>
internal static class CheckpointMigrationErrorCodes
{
    public const string InvalidArguments = "migration_invalid_arguments";
    public const string InvalidConfiguration = "migration_invalid_configuration";
    public const string SourceNotFound = "migration_source_not_found";
    public const string SourceNotOfflineBackup = "migration_source_not_offline_backup";
    public const string SourceCorrupted = "migration_source_corrupted";
    public const string SourceSchemaIncompatible = "migration_source_schema_incompatible";
    public const string SourceLimitExceeded = "migration_source_limit_exceeded";
    public const string TargetSchemaUnsafe = "migration_target_schema_unsafe";
    public const string TargetSchemaIncompatible = "migration_target_schema_incompatible";
    public const string TargetNotEmpty = "migration_target_not_empty";
    public const string TargetUnavailable = "migration_target_unavailable";
    public const string VerificationMismatch = "migration_verification_mismatch";
    public const string OperationCancelled = "migration_cancelled";

    public static string ToWireCode(CheckpointMigrationErrorCode code) => code switch
    {
        CheckpointMigrationErrorCode.InvalidArguments => InvalidArguments,
        CheckpointMigrationErrorCode.InvalidConfiguration => InvalidConfiguration,
        CheckpointMigrationErrorCode.SourceNotFound => SourceNotFound,
        CheckpointMigrationErrorCode.SourceNotOfflineBackup => SourceNotOfflineBackup,
        CheckpointMigrationErrorCode.SourceCorrupted => SourceCorrupted,
        CheckpointMigrationErrorCode.SourceSchemaIncompatible => SourceSchemaIncompatible,
        CheckpointMigrationErrorCode.SourceLimitExceeded => SourceLimitExceeded,
        CheckpointMigrationErrorCode.TargetSchemaUnsafe => TargetSchemaUnsafe,
        CheckpointMigrationErrorCode.TargetSchemaIncompatible => TargetSchemaIncompatible,
        CheckpointMigrationErrorCode.TargetNotEmpty => TargetNotEmpty,
        CheckpointMigrationErrorCode.TargetUnavailable => TargetUnavailable,
        CheckpointMigrationErrorCode.VerificationMismatch => VerificationMismatch,
        CheckpointMigrationErrorCode.OperationCancelled => OperationCancelled,
        _ => InvalidArguments
    };

    public static string GetSafeMessage(CheckpointMigrationErrorCode code) => code switch
    {
        CheckpointMigrationErrorCode.InvalidArguments =>
            "Migration CLI arguments are invalid. Provide --source-backup <absolute-path> and exactly one mode (--dry-run, --apply, or --verify-only); pass database credentials only through environment variables or configuration files.",
        CheckpointMigrationErrorCode.InvalidConfiguration =>
            "CampaignPersistence target configuration is missing, mixed, or invalid. Configure PostgreSQL exclusively without SQLite settings.",
        CheckpointMigrationErrorCode.SourceNotFound =>
            "The specified offline SQLite backup file does not exist or is not a valid absolute local file path.",
        CheckpointMigrationErrorCode.SourceNotOfflineBackup =>
            "The source SQLite path has active journal or WAL sidecar files (-wal, -shm, or -journal). Create a self-contained offline backup before running migration.",
        CheckpointMigrationErrorCode.SourceCorrupted =>
            "The source SQLite checkpoint backup failed integrity, metadata, retained history relation, or canonical restore validation.",
        CheckpointMigrationErrorCode.SourceSchemaIncompatible =>
            "The source SQLite checkpoint backup schema is incompatible or contains unexpected tables.",
        CheckpointMigrationErrorCode.SourceLimitExceeded =>
            "The source SQLite checkpoint backup exceeds bounded single-transaction migration limits.",
        CheckpointMigrationErrorCode.TargetSchemaUnsafe =>
            "The target PostgreSQL schema is unsafe for migration. Use a dedicated non-public schema with no unrelated tables.",
        CheckpointMigrationErrorCode.TargetSchemaIncompatible =>
            "The target PostgreSQL schema does not exist or does not match the required checkpoint schema version.",
        CheckpointMigrationErrorCode.TargetNotEmpty =>
            "The target PostgreSQL checkpoint tables are not empty. Migration refused without modifying or deleting target data.",
        CheckpointMigrationErrorCode.TargetUnavailable =>
            "The target PostgreSQL database is unavailable or the migration transaction failed.",
        CheckpointMigrationErrorCode.VerificationMismatch =>
            "Independent post-migration verification detected a mismatch between the SQLite source backup and the PostgreSQL target.",
        CheckpointMigrationErrorCode.OperationCancelled =>
            "Checkpoint migration operation was cancelled.",
        _ => "Checkpoint migration operation failed."
    };
}

/// <summary>
/// Explicit bounded single-transaction limits for streaming SQLite to PostgreSQL migration.
/// Keeps in-memory working set bounded (at most one 1 MiB payload at a time plus compact metadata entries)
/// and bounds single PostgreSQL transaction lock/WAL duration.
/// </summary>
internal sealed class CheckpointMigrationLimits
{
    public const int DefaultMaxCampaigns = 2_048;
    public const int DefaultMaxRevisionsPerCampaign = 256;
    public const int DefaultMaxTotalRevisionRows = 32_768;
    public const long DefaultMaxTotalPayloadBytes = 256L * 1024 * 1024;

    public static CheckpointMigrationLimits Default { get; } = new();

    public CheckpointMigrationLimits(
        int maxCampaigns = DefaultMaxCampaigns,
        int maxRevisionsPerCampaign = DefaultMaxRevisionsPerCampaign,
        int maxTotalRevisionRows = DefaultMaxTotalRevisionRows,
        long maxTotalPayloadBytes = DefaultMaxTotalPayloadBytes)
    {
        if (maxCampaigns < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCampaigns), "MaxCampaigns must be at least 1.");
        }

        if (maxRevisionsPerCampaign < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRevisionsPerCampaign), "MaxRevisionsPerCampaign must be at least 1.");
        }

        if (maxTotalRevisionRows < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxTotalRevisionRows), "MaxTotalRevisionRows must be at least 1.");
        }

        if (maxTotalPayloadBytes < CheckpointProtocol.MaxPayloadBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxTotalPayloadBytes),
                $"MaxTotalPayloadBytes must be at least {CheckpointProtocol.MaxPayloadBytes}.");
        }

        MaxCampaigns = maxCampaigns;
        MaxRevisionsPerCampaign = maxRevisionsPerCampaign;
        MaxTotalRevisionRows = maxTotalRevisionRows;
        MaxTotalPayloadBytes = maxTotalPayloadBytes;
    }

    public int MaxCampaigns { get; }

    public int MaxRevisionsPerCampaign { get; }

    public int MaxTotalRevisionRows { get; }

    public long MaxTotalPayloadBytes { get; }
}

internal sealed class CheckpointMigrationResult
{
    public const string PreCutoverRollbackGuidance =
        "Source SQLite backup is unchanged and no target data was auto-deleted. Reverting service configuration to SQLite is safe only before any new writes occur on PostgreSQL; once PostgreSQL accepts new writes after cutover, a simple revert will not preserve new PostgreSQL data and requires coordinated reconciliation.";

    public const string UncertainCommitGuidance =
        "The PostgreSQL commit outcome is uncertain due to a failure during commit. Source SQLite backup is unchanged and no target data was auto-deleted. Inspect the target schema with --verify-only before retrying or cutting over; do not assume a simple revert preserves post-cutover writes.";

    public CheckpointMigrationResult(
        CheckpointMigrationMode mode,
        bool isSuccess,
        CheckpointMigrationErrorCode? error,
        CheckpointMigrationCommitState commitState,
        bool sourceUnchanged,
        bool verificationPassed,
        string? targetSchema,
        CheckpointMigrationTargetSchemaState targetSchemaState,
        int sourceCampaignCount = 0,
        int sourceRevisionCount = 0,
        long sourceTotalPayloadBytes = 0,
        string? sourceManifestSha256 = null,
        int? targetCampaignCount = null,
        int? targetRevisionCount = null,
        long? targetTotalPayloadBytes = null,
        string? targetManifestSha256 = null)
    {
        Mode = mode;
        IsSuccess = isSuccess;
        Error = error;
        ErrorCode = error is { } code ? CheckpointMigrationErrorCodes.ToWireCode(code) : null;
        SafeMessage = error is { } msgCode ? CheckpointMigrationErrorCodes.GetSafeMessage(msgCode) : null;
        CommitState = commitState;
        Committed = commitState == CheckpointMigrationCommitState.Committed;
        SourceUnchanged = sourceUnchanged;
        VerificationPassed = verificationPassed;
        TargetSchema = targetSchema;
        TargetSchemaState = targetSchemaState;
        SourceCampaignCount = sourceCampaignCount;
        SourceRevisionCount = sourceRevisionCount;
        SourceTotalPayloadBytes = sourceTotalPayloadBytes;
        SourceManifestSha256 = sourceManifestSha256;
        TargetCampaignCount = targetCampaignCount;
        TargetRevisionCount = targetRevisionCount;
        TargetTotalPayloadBytes = targetTotalPayloadBytes;
        TargetManifestSha256 = targetManifestSha256;
        RollbackGuidance = commitState == CheckpointMigrationCommitState.Uncertain
            ? UncertainCommitGuidance
            : PreCutoverRollbackGuidance;
    }

    public CheckpointMigrationMode Mode { get; }

    public bool IsSuccess { get; }

    public CheckpointMigrationErrorCode? Error { get; }

    public string? ErrorCode { get; }

    public string? SafeMessage { get; }

    public CheckpointMigrationCommitState CommitState { get; }

    public bool Committed { get; }

    public bool SourceUnchanged { get; }

    public bool VerificationPassed { get; }

    public string? TargetSchema { get; }

    public CheckpointMigrationTargetSchemaState TargetSchemaState { get; }

    public int SourceCampaignCount { get; }

    public int SourceRevisionCount { get; }

    public long SourceTotalPayloadBytes { get; }

    public string? SourceManifestSha256 { get; }

    public int? TargetCampaignCount { get; }

    public int? TargetRevisionCount { get; }

    public long? TargetTotalPayloadBytes { get; }

    public string? TargetManifestSha256 { get; }

    public string RollbackGuidance { get; }

    public override string ToString() =>
        $"CheckpointMigrationResult(Mode={Mode}, Success={IsSuccess}, Error={ErrorCode ?? "none"}, CommitState={CommitState}, VerificationPassed={VerificationPassed}, SourceCampaigns={SourceCampaignCount}, SourceRevisions={SourceRevisionCount})";
}

/// <summary>
/// Operator-run lossless SQLite to PostgreSQL checkpoint migrator.
/// Opens offline SQLite backups strictly read-only with immutable=1 (creating zero files in the source directory),
/// validates schema/quick_check/metadata/checksums/history relations/canonical restore,
/// imports all rows atomically under exclusive PostgreSQL table locks without replaying SaveAsync or pruning history,
/// and performs independent post-commit read-back verification through PostgresCampaignCheckpointRepository.
/// </summary>
internal sealed class SqliteToPostgresCheckpointMigrator
{
    private const int SqliteErrorCodeCorrupt = 11;
    private const int SqliteErrorCodeFormat = 24;
    private const int SqliteErrorCodeNotADb = 26;

    private readonly PostgresCampaignPersistenceOptions _targetOptions;
    private readonly CheckpointMigrationLimits _limits;
    private readonly ILogger<SqliteToPostgresCheckpointMigrator>? _logger;

    public SqliteToPostgresCheckpointMigrator(
        PostgresCampaignPersistenceOptions targetOptions,
        CheckpointMigrationLimits? limits = null,
        ILogger<SqliteToPostgresCheckpointMigrator>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(targetOptions);
        _targetOptions = targetOptions;
        _limits = limits ?? CheckpointMigrationLimits.Default;
        _logger = logger;
    }

    /// <summary>
    /// Internal test seam executed inside the PostgreSQL migration transaction after all rows are inserted
    /// and manifest parity is verified, immediately before commit, allowing deterministic rollback verification.
    /// </summary>
    internal Func<CancellationToken, Task>? BeforeCommitHook { get; set; }

    public static bool IsSafeDedicatedTargetSchema(string? schema) =>
        PostgresCampaignPersistenceOptions.IsValidTargetSchema(schema)
        && !string.Equals(schema, PostgresCampaignPersistenceOptions.DefaultSchema, StringComparison.Ordinal);

    public async Task<CheckpointMigrationResult> ValidateSourceBackupAsync(
        string sourceBackupPath,
        CancellationToken cancellationToken = default)
    {
        var sourceResult = await ReadAndValidateSourceAsync(sourceBackupPath, cancellationToken);
        if (!sourceResult.IsSuccess)
        {
            return Fail(
                CheckpointMigrationMode.DryRun,
                sourceResult.Error!.Value,
                CheckpointMigrationCommitState.NotAttempted,
                CheckpointMigrationTargetSchemaState.Unknown);
        }

        var manifest = sourceResult.Manifest!;
        return new CheckpointMigrationResult(
            mode: CheckpointMigrationMode.DryRun,
            isSuccess: true,
            error: null,
            commitState: CheckpointMigrationCommitState.NotAttempted,
            sourceUnchanged: true,
            verificationPassed: false,
            targetSchema: IsSafeDedicatedTargetSchema(_targetOptions.Schema) ? _targetOptions.Schema : null,
            targetSchemaState: CheckpointMigrationTargetSchemaState.Unknown,
            sourceCampaignCount: manifest.LatestRows.Count,
            sourceRevisionCount: manifest.RevisionRows.Count,
            sourceTotalPayloadBytes: manifest.TotalPayloadBytes,
            sourceManifestSha256: manifest.ManifestSha256);
    }

    public async Task<CheckpointMigrationResult> DryRunAsync(
        string sourceBackupPath,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Fail(
                CheckpointMigrationMode.DryRun,
                CheckpointMigrationErrorCode.OperationCancelled,
                CheckpointMigrationCommitState.NotAttempted,
                CheckpointMigrationTargetSchemaState.Unknown);
        }

        if (!IsSafeDedicatedTargetSchema(_targetOptions.Schema))
        {
            return Fail(
                CheckpointMigrationMode.DryRun,
                CheckpointMigrationErrorCode.TargetSchemaUnsafe,
                CheckpointMigrationCommitState.NotAttempted,
                CheckpointMigrationTargetSchemaState.Unsafe);
        }

        var sourceResult = await ReadAndValidateSourceAsync(sourceBackupPath, cancellationToken);
        if (!sourceResult.IsSuccess)
        {
            return Fail(
                CheckpointMigrationMode.DryRun,
                sourceResult.Error!.Value,
                CheckpointMigrationCommitState.NotAttempted,
                CheckpointMigrationTargetSchemaState.Unknown);
        }

        var manifest = sourceResult.Manifest!;
        var targetCheck = await InspectTargetReadOnlyAsync(cancellationToken);
        if (!targetCheck.IsSuccess)
        {
            return Fail(
                CheckpointMigrationMode.DryRun,
                targetCheck.Error!.Value,
                CheckpointMigrationCommitState.NotAttempted,
                targetCheck.SchemaState,
                manifest);
        }

        if (targetCheck.SchemaState == CheckpointMigrationTargetSchemaState.Populated)
        {
            return Fail(
                CheckpointMigrationMode.DryRun,
                CheckpointMigrationErrorCode.TargetNotEmpty,
                CheckpointMigrationCommitState.NotAttempted,
                CheckpointMigrationTargetSchemaState.Populated,
                manifest);
        }

        return new CheckpointMigrationResult(
            mode: CheckpointMigrationMode.DryRun,
            isSuccess: true,
            error: null,
            commitState: CheckpointMigrationCommitState.NotAttempted,
            sourceUnchanged: true,
            verificationPassed: false,
            targetSchema: _targetOptions.Schema,
            targetSchemaState: targetCheck.SchemaState,
            sourceCampaignCount: manifest.LatestRows.Count,
            sourceRevisionCount: manifest.RevisionRows.Count,
            sourceTotalPayloadBytes: manifest.TotalPayloadBytes,
            sourceManifestSha256: manifest.ManifestSha256);
    }

    public async Task<CheckpointMigrationResult> ApplyAsync(
        string sourceBackupPath,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Fail(
                CheckpointMigrationMode.Apply,
                CheckpointMigrationErrorCode.OperationCancelled,
                CheckpointMigrationCommitState.NotAttempted,
                CheckpointMigrationTargetSchemaState.Unknown);
        }

        if (!IsSafeDedicatedTargetSchema(_targetOptions.Schema))
        {
            return Fail(
                CheckpointMigrationMode.Apply,
                CheckpointMigrationErrorCode.TargetSchemaUnsafe,
                CheckpointMigrationCommitState.NotAttempted,
                CheckpointMigrationTargetSchemaState.Unsafe);
        }

        // Step 1: Validate offline SQLite backup completely before touching PostgreSQL.
        var sourceResult = await ReadAndValidateSourceAsync(sourceBackupPath, cancellationToken);
        if (!sourceResult.IsSuccess)
        {
            return Fail(
                CheckpointMigrationMode.Apply,
                sourceResult.Error!.Value,
                CheckpointMigrationCommitState.NotAttempted,
                CheckpointMigrationTargetSchemaState.Unknown);
        }

        var manifest = sourceResult.Manifest!;
        var normalizedSourcePath = sourceResult.NormalizedSourcePath!;

        // Step 2: Inspect target schema read-only before deciding whether to initialize an empty dedicated schema.
        var targetCheck = await InspectTargetReadOnlyAsync(cancellationToken);
        if (!targetCheck.IsSuccess)
        {
            return Fail(
                CheckpointMigrationMode.Apply,
                targetCheck.Error!.Value,
                CheckpointMigrationCommitState.NotAttempted,
                targetCheck.SchemaState,
                manifest);
        }

        if (targetCheck.SchemaState == CheckpointMigrationTargetSchemaState.Populated)
        {
            return Fail(
                CheckpointMigrationMode.Apply,
                CheckpointMigrationErrorCode.TargetNotEmpty,
                CheckpointMigrationCommitState.NotAttempted,
                CheckpointMigrationTargetSchemaState.Populated,
                manifest);
        }

        if (targetCheck.SchemaState == CheckpointMigrationTargetSchemaState.EmptyUninitialized)
        {
            var initRepo = new PostgresCampaignCheckpointRepository(_targetOptions);
            var initResult = await initRepo.InitializeAsync(cancellationToken);
            if (!initResult.IsSuccess)
            {
                var initError = MapRepositoryInitError(initResult.Error!.Value);
                return Fail(
                    CheckpointMigrationMode.Apply,
                    initError,
                    CheckpointMigrationCommitState.NotAttempted,
                    CheckpointMigrationTargetSchemaState.Incompatible,
                    manifest);
            }
        }

        // Step 3: Stream verified rows from SQLite into PostgreSQL under exclusive locks in a single transaction.
        var importOutcome = await ImportAtomicallyAsync(normalizedSourcePath, manifest, cancellationToken);
        if (!importOutcome.IsSuccess)
        {
            return Fail(
                CheckpointMigrationMode.Apply,
                importOutcome.Error!.Value,
                importOutcome.CommitState,
                importOutcome.SchemaState,
                manifest);
        }

        // Step 4: Independent post-commit read-back verification through a brand-new repository instance.
        var verification = await VerifyTargetAgainstManifestAsync(manifest, cancellationToken);
        if (!verification.IsSuccess)
        {
            return new CheckpointMigrationResult(
                mode: CheckpointMigrationMode.Apply,
                isSuccess: false,
                error: verification.Error!.Value,
                commitState: CheckpointMigrationCommitState.Committed,
                sourceUnchanged: true,
                verificationPassed: false,
                targetSchema: _targetOptions.Schema,
                targetSchemaState: verification.SchemaState,
                sourceCampaignCount: manifest.LatestRows.Count,
                sourceRevisionCount: manifest.RevisionRows.Count,
                sourceTotalPayloadBytes: manifest.TotalPayloadBytes,
                sourceManifestSha256: manifest.ManifestSha256,
                targetCampaignCount: verification.TargetCampaignCount,
                targetRevisionCount: verification.TargetRevisionCount,
                targetTotalPayloadBytes: verification.TargetTotalPayloadBytes,
                targetManifestSha256: verification.TargetManifestSha256);
        }

        return new CheckpointMigrationResult(
            mode: CheckpointMigrationMode.Apply,
            isSuccess: true,
            error: null,
            commitState: CheckpointMigrationCommitState.Committed,
            sourceUnchanged: true,
            verificationPassed: true,
            targetSchema: _targetOptions.Schema,
            targetSchemaState: manifest.LatestRows.Count > 0
                ? CheckpointMigrationTargetSchemaState.Populated
                : CheckpointMigrationTargetSchemaState.InitializedEmpty,
            sourceCampaignCount: manifest.LatestRows.Count,
            sourceRevisionCount: manifest.RevisionRows.Count,
            sourceTotalPayloadBytes: manifest.TotalPayloadBytes,
            sourceManifestSha256: manifest.ManifestSha256,
            targetCampaignCount: verification.TargetCampaignCount,
            targetRevisionCount: verification.TargetRevisionCount,
            targetTotalPayloadBytes: verification.TargetTotalPayloadBytes,
            targetManifestSha256: verification.TargetManifestSha256);
    }

    public async Task<CheckpointMigrationResult> VerifyOnlyAsync(
        string sourceBackupPath,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Fail(
                CheckpointMigrationMode.VerifyOnly,
                CheckpointMigrationErrorCode.OperationCancelled,
                CheckpointMigrationCommitState.NotAttempted,
                CheckpointMigrationTargetSchemaState.Unknown);
        }

        if (!IsSafeDedicatedTargetSchema(_targetOptions.Schema))
        {
            return Fail(
                CheckpointMigrationMode.VerifyOnly,
                CheckpointMigrationErrorCode.TargetSchemaUnsafe,
                CheckpointMigrationCommitState.NotAttempted,
                CheckpointMigrationTargetSchemaState.Unsafe);
        }

        var sourceResult = await ReadAndValidateSourceAsync(sourceBackupPath, cancellationToken);
        if (!sourceResult.IsSuccess)
        {
            return Fail(
                CheckpointMigrationMode.VerifyOnly,
                sourceResult.Error!.Value,
                CheckpointMigrationCommitState.NotAttempted,
                CheckpointMigrationTargetSchemaState.Unknown);
        }

        var manifest = sourceResult.Manifest!;
        var verification = await VerifyTargetAgainstManifestAsync(manifest, cancellationToken);
        if (!verification.IsSuccess)
        {
            return new CheckpointMigrationResult(
                mode: CheckpointMigrationMode.VerifyOnly,
                isSuccess: false,
                error: verification.Error!.Value,
                commitState: CheckpointMigrationCommitState.NotAttempted,
                sourceUnchanged: true,
                verificationPassed: false,
                targetSchema: _targetOptions.Schema,
                targetSchemaState: verification.SchemaState,
                sourceCampaignCount: manifest.LatestRows.Count,
                sourceRevisionCount: manifest.RevisionRows.Count,
                sourceTotalPayloadBytes: manifest.TotalPayloadBytes,
                sourceManifestSha256: manifest.ManifestSha256,
                targetCampaignCount: verification.TargetCampaignCount,
                targetRevisionCount: verification.TargetRevisionCount,
                targetTotalPayloadBytes: verification.TargetTotalPayloadBytes,
                targetManifestSha256: verification.TargetManifestSha256);
        }

        return new CheckpointMigrationResult(
            mode: CheckpointMigrationMode.VerifyOnly,
            isSuccess: true,
            error: null,
            commitState: CheckpointMigrationCommitState.NotAttempted,
            sourceUnchanged: true,
            verificationPassed: true,
            targetSchema: _targetOptions.Schema,
            targetSchemaState: verification.SchemaState,
            sourceCampaignCount: manifest.LatestRows.Count,
            sourceRevisionCount: manifest.RevisionRows.Count,
            sourceTotalPayloadBytes: manifest.TotalPayloadBytes,
            sourceManifestSha256: manifest.ManifestSha256,
            targetCampaignCount: verification.TargetCampaignCount,
            targetRevisionCount: verification.TargetRevisionCount,
            targetTotalPayloadBytes: verification.TargetTotalPayloadBytes,
            targetManifestSha256: verification.TargetManifestSha256);
    }

    private async Task<SourceReadResult> ReadAndValidateSourceAsync(
        string sourceBackupPath,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return SourceReadResult.Fail(CheckpointMigrationErrorCode.OperationCancelled);
        }

        if (!TryValidateSourceBackupPath(sourceBackupPath, out var normalizedPath, out var pathError))
        {
            return SourceReadResult.Fail(pathError);
        }

        try
        {
            await using var connection = CreateImmutableReadOnlySqliteConnection(normalizedPath);
            await connection.OpenAsync(cancellationToken);
            await ExecuteSqlitePragmaAsync(connection, "PRAGMA query_only = ON;", cancellationToken);

            await using var transaction = connection.BeginTransaction(deferred: true);

            if (!await RunSqliteQuickCheckAsync(connection, transaction, cancellationToken))
            {
                return SourceReadResult.Fail(CheckpointMigrationErrorCode.SourceCorrupted);
            }

            var schemaError = await ValidateSourceSqliteSchemaAsync(connection, transaction, cancellationToken);
            if (schemaError is not null)
            {
                return SourceReadResult.Fail(schemaError.Value);
            }

            var latestRows = new List<LatestRowManifestEntry>();
            var latestByCampaign = new Dictionary<string, LatestRowManifestEntry>(StringComparer.Ordinal);
            long totalPayloadBytes = 0;

            await using (var latestCmd = connection.CreateCommand())
            {
                latestCmd.Transaction = transaction;
                latestCmd.CommandText = """
                    SELECT campaign_id, room_id, schema_version, checkpoint_revision, game_revision, room_revision,
                           scenario_id, scenario_version, scenario_sha256, created_at_utc, updated_at_utc,
                           payload_utf8, payload_sha256, payload_bytes
                    FROM campaign_checkpoints
                    ORDER BY campaign_id ASC;
                    """;

                await using var reader = await latestCmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (latestRows.Count >= _limits.MaxCampaigns)
                    {
                        return SourceReadResult.Fail(CheckpointMigrationErrorCode.SourceLimitExceeded);
                    }

                    if (!TryReadLatestEntityFromReader(reader, out var entity))
                    {
                        return SourceReadResult.Fail(CheckpointMigrationErrorCode.SourceCorrupted);
                    }

                    if (entity.PayloadBytes is <= 0 or > CheckpointProtocol.MaxPayloadBytes
                        || entity.PayloadUtf8.Length != entity.PayloadBytes)
                    {
                        return SourceReadResult.Fail(CheckpointMigrationErrorCode.SourceCorrupted);
                    }

                    totalPayloadBytes += entity.PayloadBytes;
                    if (totalPayloadBytes > _limits.MaxTotalPayloadBytes)
                    {
                        return SourceReadResult.Fail(CheckpointMigrationErrorCode.SourceLimitExceeded);
                    }

                    var metadataRow = new CampaignCheckpointStorageSupport.CampaignMetadataRow(
                        entity.CampaignId,
                        entity.RoomId,
                        entity.SchemaVersion,
                        entity.CheckpointRevision,
                        entity.GameRevision,
                        entity.RoomRevision,
                        entity.ScenarioId,
                        entity.ScenarioVersion,
                        entity.ScenarioSha256,
                        entity.CreatedAtUtc,
                        entity.UpdatedAtUtc,
                        entity.PayloadSha256,
                        entity.PayloadBytes);
                    if (!CampaignCheckpointStorageSupport.TryParseMetadataRow(metadataRow, out var metadata) || metadata is null)
                    {
                        return SourceReadResult.Fail(CheckpointMigrationErrorCode.SourceCorrupted);
                    }

                    var verified = CampaignCheckpointStorageSupport.VerifyAndMaterializeLatestRow(entity, metadata.CampaignId);
                    if (!verified.IsSuccess)
                    {
                        return SourceReadResult.Fail(MapSourceDecodeError(verified.Error!.Value));
                    }

                    var restored = CanonicalCheckpointAdapter.Restore(verified.Value!.Envelope);
                    if (!restored.IsSuccess)
                    {
                        return SourceReadResult.Fail(MapSourceDecodeError(restored.Error!.Value));
                    }

                    var entry = LatestRowManifestEntry.FromValidated(entity, metadata.CampaignId, verified.Value.Envelope);
                    if (!latestByCampaign.TryAdd(entry.CampaignId, entry))
                    {
                        return SourceReadResult.Fail(CheckpointMigrationErrorCode.SourceCorrupted);
                    }

                    latestRows.Add(entry);
                }
            }

            var revisionRows = new List<RevisionRowManifestEntry>();
            var campaignHistoryTrackers = new Dictionary<string, HistoryTracker>(latestByCampaign.Count, StringComparer.Ordinal);

            await using (var revCmd = connection.CreateCommand())
            {
                revCmd.Transaction = transaction;
                revCmd.CommandText = """
                    SELECT campaign_id, checkpoint_revision, room_id, schema_version, game_revision, room_revision,
                           created_at_utc, updated_at_utc, payload_utf8, payload_sha256, payload_bytes
                    FROM campaign_checkpoint_revisions
                    ORDER BY campaign_id ASC, checkpoint_revision ASC;
                    """;

                await using var reader = await revCmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (revisionRows.Count >= _limits.MaxTotalRevisionRows)
                    {
                        return SourceReadResult.Fail(CheckpointMigrationErrorCode.SourceLimitExceeded);
                    }

                    if (!TryReadRevisionEntityFromReader(reader, out var entity))
                    {
                        return SourceReadResult.Fail(CheckpointMigrationErrorCode.SourceCorrupted);
                    }

                    if (entity.PayloadBytes is <= 0 or > CheckpointProtocol.MaxPayloadBytes
                        || entity.PayloadUtf8.Length != entity.PayloadBytes)
                    {
                        return SourceReadResult.Fail(CheckpointMigrationErrorCode.SourceCorrupted);
                    }

                    totalPayloadBytes += entity.PayloadBytes;
                    if (totalPayloadBytes > _limits.MaxTotalPayloadBytes)
                    {
                        return SourceReadResult.Fail(CheckpointMigrationErrorCode.SourceLimitExceeded);
                    }

                    if (!latestByCampaign.TryGetValue(entity.CampaignId, out var latestEntry))
                    {
                        return SourceReadResult.Fail(CheckpointMigrationErrorCode.SourceCorrupted);
                    }

                    if (entity.CheckpointRevision < 1 || entity.CheckpointRevision > latestEntry.CheckpointRevision)
                    {
                        return SourceReadResult.Fail(CheckpointMigrationErrorCode.SourceCorrupted);
                    }

                    if (!campaignHistoryTrackers.TryGetValue(entity.CampaignId, out var tracker))
                    {
                        tracker = new HistoryTracker();
                        campaignHistoryTrackers[entity.CampaignId] = tracker;
                    }

                    if (tracker.Count >= _limits.MaxRevisionsPerCampaign)
                    {
                        return SourceReadResult.Fail(CheckpointMigrationErrorCode.SourceLimitExceeded);
                    }

                    if (tracker.PreviousRevision.HasValue && entity.CheckpointRevision != tracker.PreviousRevision.Value + 1)
                    {
                        return SourceReadResult.Fail(CheckpointMigrationErrorCode.SourceCorrupted);
                    }

                    var verified = CampaignCheckpointStorageSupport.VerifyAndMaterializeRevisionRow(
                        entity,
                        latestEntry.CampaignIdGuid,
                        entity.CheckpointRevision);
                    if (!verified.IsSuccess)
                    {
                        return SourceReadResult.Fail(MapSourceDecodeError(verified.Error!.Value));
                    }

                    var entry = RevisionRowManifestEntry.FromValidated(entity, latestEntry.CampaignIdGuid, verified.Value!.Envelope);
                    if (entity.CheckpointRevision == latestEntry.CheckpointRevision)
                    {
                        if (!LatestMatchesRevision(latestEntry, entry))
                        {
                            return SourceReadResult.Fail(CheckpointMigrationErrorCode.SourceCorrupted);
                        }

                        tracker.MatchedLatest = true;
                    }

                    tracker.PreviousRevision = entity.CheckpointRevision;
                    tracker.Count++;
                    revisionRows.Add(entry);
                }
            }

            // Every campaign in campaign_checkpoints must have its latest revision present and matching in retained history.
            for (var i = 0; i < latestRows.Count; i++)
            {
                var latest = latestRows[i];
                if (!campaignHistoryTrackers.TryGetValue(latest.CampaignId, out var tracker)
                    || !tracker.MatchedLatest
                    || tracker.PreviousRevision != latest.CheckpointRevision)
                {
                    return SourceReadResult.Fail(CheckpointMigrationErrorCode.SourceCorrupted);
                }
            }

            var manifestSha256 = ComputeManifestSha256(latestRows, revisionRows, totalPayloadBytes);
            var manifest = new CheckpointMigrationManifest(
                latestRows,
                revisionRows,
                totalPayloadBytes,
                manifestSha256);
            return SourceReadResult.Success(normalizedPath, manifest);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return SourceReadResult.Fail(CheckpointMigrationErrorCode.OperationCancelled);
        }
        catch (Exception ex)
        {
            return SourceReadResult.Fail(ClassifySourceException(ex));
        }
    }

    private async Task<TargetInspectResult> InspectTargetReadOnlyAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = new NpgsqlConnection(_targetOptions.GetConnectionString());
            await connection.OpenAsync(cancellationToken);

            await using var transaction = await connection.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);
            await ExecutePostgresNonQueryAsync(connection, transaction, "SET TRANSACTION READ ONLY;", cancellationToken);

            var schemaInspection = await InspectTargetSchemaInTransactionAsync(
                connection,
                transaction,
                _targetOptions.Schema,
                cancellationToken);
            if (!schemaInspection.IsSuccess)
            {
                return schemaInspection;
            }

            await transaction.CommitAsync(cancellationToken);
            return schemaInspection;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return TargetInspectResult.Fail(
                CheckpointMigrationErrorCode.OperationCancelled,
                CheckpointMigrationTargetSchemaState.Unknown);
        }
        catch (Exception ex) when (IsPostgresQueryCanceledByToken(ex, cancellationToken))
        {
            return TargetInspectResult.Fail(
                CheckpointMigrationErrorCode.OperationCancelled,
                CheckpointMigrationTargetSchemaState.Unknown);
        }
        catch (Exception)
        {
            return TargetInspectResult.Fail(
                CheckpointMigrationErrorCode.TargetUnavailable,
                CheckpointMigrationTargetSchemaState.Unknown);
        }
    }

    private async Task<ImportOutcome> ImportAtomicallyAsync(
        string normalizedSourcePath,
        CheckpointMigrationManifest expectedManifest,
        CancellationToken cancellationToken)
    {
        if (HasSourceSidecarFiles(normalizedSourcePath))
        {
            return ImportOutcome.Fail(
                CheckpointMigrationErrorCode.SourceNotOfflineBackup,
                CheckpointMigrationCommitState.NotAttempted,
                CheckpointMigrationTargetSchemaState.Unknown);
        }

        NpgsqlTransaction? pgTx = null;
        var commitAttempted = false;
        var lastSchemaState = CheckpointMigrationTargetSchemaState.InitializedEmpty;

        try
        {
            await using var sqliteConn = CreateImmutableReadOnlySqliteConnection(normalizedSourcePath);
            await sqliteConn.OpenAsync(cancellationToken);
            await ExecuteSqlitePragmaAsync(sqliteConn, "PRAGMA query_only = ON;", cancellationToken);
            await using var sqliteTx = sqliteConn.BeginTransaction(deferred: true);

            await using var pgConn = new NpgsqlConnection(_targetOptions.GetConnectionString());
            await pgConn.OpenAsync(cancellationToken);
            pgTx = await pgConn.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

            // Serialize concurrent migrations on the same target schema.
            await AcquireMigrationAdvisoryLockAsync(pgConn, pgTx, _targetOptions.Schema, cancellationToken);

            var schemaCheck = await InspectTargetSchemaInTransactionAsync(
                pgConn,
                pgTx,
                _targetOptions.Schema,
                cancellationToken);
            if (!schemaCheck.IsSuccess)
            {
                await CampaignCheckpointStorageSupport.TryRollbackAsync(pgTx);
                return ImportOutcome.Fail(
                    schemaCheck.Error!.Value,
                    CheckpointMigrationCommitState.RolledBack,
                    schemaCheck.SchemaState);
            }

            lastSchemaState = schemaCheck.SchemaState;
            if (schemaCheck.SchemaState != CheckpointMigrationTargetSchemaState.InitializedEmpty
                && schemaCheck.SchemaState != CheckpointMigrationTargetSchemaState.Populated)
            {
                await CampaignCheckpointStorageSupport.TryRollbackAsync(pgTx);
                return ImportOutcome.Fail(
                    CheckpointMigrationErrorCode.TargetSchemaIncompatible,
                    CheckpointMigrationCommitState.RolledBack,
                    schemaCheck.SchemaState);
            }

            // Lock both target tables in deterministic order to prevent concurrent SaveAsync / migration races.
            var quotedSchema = $"\"{_targetOptions.Schema}\"";
            await ExecutePostgresNonQueryAsync(
                pgConn,
                pgTx,
                $"LOCK TABLE {quotedSchema}.\"campaign_checkpoints\", {quotedSchema}.\"campaign_checkpoint_revisions\" IN EXCLUSIVE MODE;",
                cancellationToken);

            // Re-verify emptiness under the exclusive table lock.
            if (await TargetTablesHaveAnyRowsAsync(pgConn, pgTx, _targetOptions.Schema, cancellationToken))
            {
                await CampaignCheckpointStorageSupport.TryRollbackAsync(pgTx);
                return ImportOutcome.Fail(
                    CheckpointMigrationErrorCode.TargetNotEmpty,
                    CheckpointMigrationCommitState.RolledBack,
                    CheckpointMigrationTargetSchemaState.Populated);
            }

            // Stream campaign_checkpoints verbatim from SQLite into PostgreSQL.
            await using (var selectLatest = sqliteConn.CreateCommand())
            await using (var insertLatest = pgConn.CreateCommand())
            {
                selectLatest.Transaction = sqliteTx;
                selectLatest.CommandText = """
                    SELECT campaign_id, room_id, schema_version, checkpoint_revision, game_revision, room_revision,
                           scenario_id, scenario_version, scenario_sha256, created_at_utc, updated_at_utc,
                           payload_utf8, payload_sha256, payload_bytes
                    FROM campaign_checkpoints
                    ORDER BY campaign_id ASC;
                    """;

                insertLatest.Transaction = pgTx;
                insertLatest.CommandText = $"""
                    INSERT INTO {quotedSchema}."campaign_checkpoints" (
                        campaign_id, room_id, schema_version, checkpoint_revision, game_revision, room_revision,
                        scenario_id, scenario_version, scenario_sha256, created_at_utc, updated_at_utc,
                        payload_utf8, payload_sha256, payload_bytes
                    ) VALUES (
                        @campaign_id, @room_id, @schema_version, @checkpoint_revision, @game_revision, @room_revision,
                        @scenario_id, @scenario_version, @scenario_sha256, @created_at_utc, @updated_at_utc,
                        @payload_utf8, @payload_sha256, @payload_bytes
                    );
                    """;

                var pCampaignId = insertLatest.Parameters.Add("campaign_id", NpgsqlDbType.Text);
                var pRoomId = insertLatest.Parameters.Add("room_id", NpgsqlDbType.Text);
                var pSchemaVersion = insertLatest.Parameters.Add("schema_version", NpgsqlDbType.Integer);
                var pCheckpointRev = insertLatest.Parameters.Add("checkpoint_revision", NpgsqlDbType.Bigint);
                var pGameRev = insertLatest.Parameters.Add("game_revision", NpgsqlDbType.Bigint);
                var pRoomRev = insertLatest.Parameters.Add("room_revision", NpgsqlDbType.Bigint);
                var pScenarioId = insertLatest.Parameters.Add("scenario_id", NpgsqlDbType.Text);
                var pScenarioVersion = insertLatest.Parameters.Add("scenario_version", NpgsqlDbType.Integer);
                var pScenarioSha = insertLatest.Parameters.Add("scenario_sha256", NpgsqlDbType.Text);
                var pCreatedAt = insertLatest.Parameters.Add("created_at_utc", NpgsqlDbType.Text);
                var pUpdatedAt = insertLatest.Parameters.Add("updated_at_utc", NpgsqlDbType.Text);
                var pPayload = insertLatest.Parameters.Add("payload_utf8", NpgsqlDbType.Bytea);
                var pPayloadSha = insertLatest.Parameters.Add("payload_sha256", NpgsqlDbType.Text);
                var pPayloadBytes = insertLatest.Parameters.Add("payload_bytes", NpgsqlDbType.Integer);

                var index = 0;
                await using var reader = await selectLatest.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (index >= expectedManifest.LatestRows.Count
                        || !TryReadLatestEntityFromReader(reader, out var row)
                        || !RawLatestRowMatchesExpected(row, expectedManifest.LatestRows[index]))
                    {
                        await CampaignCheckpointStorageSupport.TryRollbackAsync(pgTx);
                        return ImportOutcome.Fail(
                            CheckpointMigrationErrorCode.SourceCorrupted,
                            CheckpointMigrationCommitState.RolledBack,
                            lastSchemaState);
                    }

                    pCampaignId.Value = row.CampaignId;
                    pRoomId.Value = row.RoomId;
                    pSchemaVersion.Value = row.SchemaVersion;
                    pCheckpointRev.Value = row.CheckpointRevision;
                    pGameRev.Value = row.GameRevision;
                    pRoomRev.Value = row.RoomRevision;
                    pScenarioId.Value = (object?)row.ScenarioId ?? DBNull.Value;
                    pScenarioVersion.Value = row.ScenarioVersion.HasValue ? row.ScenarioVersion.Value : DBNull.Value;
                    pScenarioSha.Value = (object?)row.ScenarioSha256 ?? DBNull.Value;
                    pCreatedAt.Value = row.CreatedAtUtc;
                    pUpdatedAt.Value = row.UpdatedAtUtc;
                    pPayload.Value = row.PayloadUtf8;
                    pPayloadSha.Value = row.PayloadSha256;
                    pPayloadBytes.Value = row.PayloadBytes;

                    await insertLatest.ExecuteNonQueryAsync(cancellationToken);
                    index++;
                }

                if (index != expectedManifest.LatestRows.Count)
                {
                    await CampaignCheckpointStorageSupport.TryRollbackAsync(pgTx);
                    return ImportOutcome.Fail(
                        CheckpointMigrationErrorCode.SourceCorrupted,
                        CheckpointMigrationCommitState.RolledBack,
                        lastSchemaState);
                }
            }

            // Stream campaign_checkpoint_revisions verbatim from SQLite into PostgreSQL without pruning.
            await using (var selectRevisions = sqliteConn.CreateCommand())
            await using (var insertRevision = pgConn.CreateCommand())
            {
                selectRevisions.Transaction = sqliteTx;
                selectRevisions.CommandText = """
                    SELECT campaign_id, checkpoint_revision, room_id, schema_version, game_revision, room_revision,
                           created_at_utc, updated_at_utc, payload_utf8, payload_sha256, payload_bytes
                    FROM campaign_checkpoint_revisions
                    ORDER BY campaign_id ASC, checkpoint_revision ASC;
                    """;

                insertRevision.Transaction = pgTx;
                insertRevision.CommandText = $"""
                    INSERT INTO {quotedSchema}."campaign_checkpoint_revisions" (
                        campaign_id, checkpoint_revision, room_id, schema_version, game_revision, room_revision,
                        created_at_utc, updated_at_utc, payload_utf8, payload_sha256, payload_bytes
                    ) VALUES (
                        @campaign_id, @checkpoint_revision, @room_id, @schema_version, @game_revision, @room_revision,
                        @created_at_utc, @updated_at_utc, @payload_utf8, @payload_sha256, @payload_bytes
                    );
                    """;

                var pCampaignId = insertRevision.Parameters.Add("campaign_id", NpgsqlDbType.Text);
                var pCheckpointRev = insertRevision.Parameters.Add("checkpoint_revision", NpgsqlDbType.Bigint);
                var pRoomId = insertRevision.Parameters.Add("room_id", NpgsqlDbType.Text);
                var pSchemaVersion = insertRevision.Parameters.Add("schema_version", NpgsqlDbType.Integer);
                var pGameRev = insertRevision.Parameters.Add("game_revision", NpgsqlDbType.Bigint);
                var pRoomRev = insertRevision.Parameters.Add("room_revision", NpgsqlDbType.Bigint);
                var pCreatedAt = insertRevision.Parameters.Add("created_at_utc", NpgsqlDbType.Text);
                var pUpdatedAt = insertRevision.Parameters.Add("updated_at_utc", NpgsqlDbType.Text);
                var pPayload = insertRevision.Parameters.Add("payload_utf8", NpgsqlDbType.Bytea);
                var pPayloadSha = insertRevision.Parameters.Add("payload_sha256", NpgsqlDbType.Text);
                var pPayloadBytes = insertRevision.Parameters.Add("payload_bytes", NpgsqlDbType.Integer);

                var index = 0;
                await using var reader = await selectRevisions.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (index >= expectedManifest.RevisionRows.Count
                        || !TryReadRevisionEntityFromReader(reader, out var row)
                        || !RawRevisionRowMatchesExpected(row, expectedManifest.RevisionRows[index]))
                    {
                        await CampaignCheckpointStorageSupport.TryRollbackAsync(pgTx);
                        return ImportOutcome.Fail(
                            CheckpointMigrationErrorCode.SourceCorrupted,
                            CheckpointMigrationCommitState.RolledBack,
                            lastSchemaState);
                    }

                    pCampaignId.Value = row.CampaignId;
                    pCheckpointRev.Value = row.CheckpointRevision;
                    pRoomId.Value = row.RoomId;
                    pSchemaVersion.Value = row.SchemaVersion;
                    pGameRev.Value = row.GameRevision;
                    pRoomRev.Value = row.RoomRevision;
                    pCreatedAt.Value = row.CreatedAtUtc;
                    pUpdatedAt.Value = row.UpdatedAtUtc;
                    pPayload.Value = row.PayloadUtf8;
                    pPayloadSha.Value = row.PayloadSha256;
                    pPayloadBytes.Value = row.PayloadBytes;

                    await insertRevision.ExecuteNonQueryAsync(cancellationToken);
                    index++;
                }

                if (index != expectedManifest.RevisionRows.Count)
                {
                    await CampaignCheckpointStorageSupport.TryRollbackAsync(pgTx);
                    return ImportOutcome.Fail(
                        CheckpointMigrationErrorCode.SourceCorrupted,
                        CheckpointMigrationCommitState.RolledBack,
                        lastSchemaState);
                }
            }

            if (BeforeCommitHook is not null)
            {
                await BeforeCommitHook(cancellationToken);
            }

            commitAttempted = true;
            await pgTx.CommitAsync(cancellationToken);
            return ImportOutcome.Success();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (pgTx is not null && !commitAttempted)
            {
                await CampaignCheckpointStorageSupport.TryRollbackAsync(pgTx);
            }

            return ImportOutcome.Fail(
                CheckpointMigrationErrorCode.OperationCancelled,
                commitAttempted ? CheckpointMigrationCommitState.Uncertain : CheckpointMigrationCommitState.RolledBack,
                lastSchemaState);
        }
        catch (Exception ex) when (IsPostgresQueryCanceledByToken(ex, cancellationToken))
        {
            if (pgTx is not null && !commitAttempted)
            {
                await CampaignCheckpointStorageSupport.TryRollbackAsync(pgTx);
            }

            return ImportOutcome.Fail(
                CheckpointMigrationErrorCode.OperationCancelled,
                commitAttempted ? CheckpointMigrationCommitState.Uncertain : CheckpointMigrationCommitState.RolledBack,
                lastSchemaState);
        }
        catch (Exception)
        {
            if (pgTx is not null && !commitAttempted)
            {
                await CampaignCheckpointStorageSupport.TryRollbackAsync(pgTx);
            }

            return ImportOutcome.Fail(
                CheckpointMigrationErrorCode.TargetUnavailable,
                commitAttempted ? CheckpointMigrationCommitState.Uncertain : CheckpointMigrationCommitState.RolledBack,
                lastSchemaState);
        }
        finally
        {
            if (pgTx is not null)
            {
                await pgTx.DisposeAsync();
            }
        }
    }

    private async Task<VerificationOutcome> VerifyTargetAgainstManifestAsync(
        CheckpointMigrationManifest sourceManifest,
        CancellationToken cancellationToken)
    {
        try
        {
            var targetInspect = await InspectTargetReadOnlyAsync(cancellationToken);
            if (!targetInspect.IsSuccess)
            {
                return VerificationOutcome.Fail(targetInspect.Error!.Value, targetInspect.SchemaState);
            }

            if (targetInspect.SchemaState == CheckpointMigrationTargetSchemaState.EmptyUninitialized)
            {
                return VerificationOutcome.Fail(
                    CheckpointMigrationErrorCode.TargetSchemaIncompatible,
                    CheckpointMigrationTargetSchemaState.EmptyUninitialized);
            }

            // 1. Independent read-back through a brand-new PostgresCampaignCheckpointRepository instance.
            var verifyRepo = new PostgresCampaignCheckpointRepository(_targetOptions);

            var listLimit = Math.Clamp(sourceManifest.LatestRows.Count, 1, CheckpointProtocol.MaxListCampaignsCount);
            var listedResult = await verifyRepo.ListCampaignsAsync(listLimit, cancellationToken);
            if (!listedResult.IsSuccess)
            {
                return VerificationOutcome.Fail(
                    MapRepositoryVerifyError(listedResult.Error!.Value),
                    targetInspect.SchemaState);
            }

            var expectedListedCount = Math.Min(sourceManifest.LatestRows.Count, CheckpointProtocol.MaxListCampaignsCount);
            if (listedResult.Value!.Count != expectedListedCount)
            {
                return VerificationOutcome.Fail(
                    CheckpointMigrationErrorCode.VerificationMismatch,
                    targetInspect.SchemaState,
                    targetCampaignCount: listedResult.Value.Count);
            }

            var sourceLatestMap = sourceManifest.LatestRows.ToDictionary(x => x.CampaignId, StringComparer.Ordinal);
            var seenListedIds = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < listedResult.Value.Count; i++)
            {
                var item = listedResult.Value[i];
                var idKey = item.CampaignId.ToString("D");
                if (!seenListedIds.Add(idKey)
                    || !sourceLatestMap.TryGetValue(idKey, out var expected)
                    || !ListedMetadataMatchesExpected(item, expected))
                {
                    return VerificationOutcome.Fail(
                        CheckpointMigrationErrorCode.VerificationMismatch,
                        targetInspect.SchemaState);
                }
            }

            var repoVerifiedLatest = new Dictionary<string, LatestRowManifestEntry>(
                sourceManifest.LatestRows.Count,
                StringComparer.Ordinal);
            for (var i = 0; i < sourceManifest.LatestRows.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var expected = sourceManifest.LatestRows[i];
                var loaded = await verifyRepo.LoadLatestAsync(expected.CampaignIdGuid, cancellationToken);
                if (!loaded.IsSuccess)
                {
                    return VerificationOutcome.Fail(
                        MapRepositoryVerifyError(loaded.Error!.Value),
                        targetInspect.SchemaState);
                }

                var restored = CanonicalCheckpointAdapter.Restore(loaded.Value!.Envelope);
                if (!restored.IsSuccess)
                {
                    return VerificationOutcome.Fail(
                        CheckpointMigrationErrorCode.VerificationMismatch,
                        targetInspect.SchemaState);
                }

                var actual = LatestRowManifestEntry.FromLoaded(loaded.Value);
                if (actual != expected)
                {
                    return VerificationOutcome.Fail(
                        CheckpointMigrationErrorCode.VerificationMismatch,
                        targetInspect.SchemaState);
                }

                repoVerifiedLatest[actual.CampaignId] = actual;
            }

            var repoVerifiedRevisions = new Dictionary<(string CampaignId, long Revision), RevisionRowManifestEntry>(
                sourceManifest.RevisionRows.Count);
            for (var i = 0; i < sourceManifest.RevisionRows.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var expected = sourceManifest.RevisionRows[i];
                var loaded = await verifyRepo.LoadRevisionAsync(
                    expected.CampaignIdGuid,
                    expected.CheckpointRevision,
                    cancellationToken);
                if (!loaded.IsSuccess)
                {
                    return VerificationOutcome.Fail(
                        MapRepositoryVerifyError(loaded.Error!.Value),
                        targetInspect.SchemaState);
                }

                var actual = RevisionRowManifestEntry.FromLoaded(loaded.Value!);
                if (actual != expected)
                {
                    return VerificationOutcome.Fail(
                        CheckpointMigrationErrorCode.VerificationMismatch,
                        targetInspect.SchemaState);
                }

                repoVerifiedRevisions[(actual.CampaignId, actual.CheckpointRevision)] = actual;
            }

            // 2. Consistent read-only raw PostgreSQL table audit verifying exact row counts, exact raw columns,
            //    raw BYTEA SHA-256, zero extra rows, and full deterministic manifest hash parity.
            await using var pgConn = new NpgsqlConnection(_targetOptions.GetConnectionString());
            await pgConn.OpenAsync(cancellationToken);
            await using var pgTx = await pgConn.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
            await ExecutePostgresNonQueryAsync(pgConn, pgTx, "SET TRANSACTION READ ONLY;", cancellationToken);

            var quotedSchema = $"\"{_targetOptions.Schema}\"";
            var rawLatestCount = await ReadPostgresTableCountAsync(pgConn, pgTx, quotedSchema, "campaign_checkpoints", cancellationToken);
            var rawRevisionCount = await ReadPostgresTableCountAsync(pgConn, pgTx, quotedSchema, "campaign_checkpoint_revisions", cancellationToken);

            if (rawLatestCount != sourceManifest.LatestRows.Count
                || rawRevisionCount != sourceManifest.RevisionRows.Count)
            {
                return VerificationOutcome.Fail(
                    CheckpointMigrationErrorCode.VerificationMismatch,
                    targetInspect.SchemaState,
                    targetCampaignCount: (int)Math.Min(rawLatestCount, int.MaxValue),
                    targetRevisionCount: (int)Math.Min(rawRevisionCount, int.MaxValue));
            }

            var targetLatestEntries = new List<LatestRowManifestEntry>((int)rawLatestCount);
            long targetTotalPayloadBytes = 0;

            await using (var cmd = pgConn.CreateCommand())
            {
                cmd.Transaction = pgTx;
                cmd.CommandText = $"""
                    SELECT campaign_id, room_id, schema_version, checkpoint_revision, game_revision, room_revision,
                           scenario_id, scenario_version, scenario_sha256, created_at_utc, updated_at_utc,
                           payload_utf8, payload_sha256, payload_bytes
                    FROM {quotedSchema}."campaign_checkpoints"
                    ORDER BY campaign_id COLLATE "C" ASC;
                    """;

                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (!TryReadLatestEntityFromReader(reader, out var row)
                        || !repoVerifiedLatest.TryGetValue(row.CampaignId, out var repoEntry)
                        || !RawLatestRowMatchesExpected(row, repoEntry))
                    {
                        return VerificationOutcome.Fail(
                            CheckpointMigrationErrorCode.VerificationMismatch,
                            targetInspect.SchemaState,
                            targetCampaignCount: (int)rawLatestCount,
                            targetRevisionCount: (int)rawRevisionCount);
                    }

                    targetTotalPayloadBytes += row.PayloadBytes;
                    targetLatestEntries.Add(repoEntry);
                }
            }

            var targetRevisionEntries = new List<RevisionRowManifestEntry>((int)rawRevisionCount);
            await using (var cmd = pgConn.CreateCommand())
            {
                cmd.Transaction = pgTx;
                cmd.CommandText = $"""
                    SELECT campaign_id, checkpoint_revision, room_id, schema_version, game_revision, room_revision,
                           created_at_utc, updated_at_utc, payload_utf8, payload_sha256, payload_bytes
                    FROM {quotedSchema}."campaign_checkpoint_revisions"
                    ORDER BY campaign_id COLLATE "C" ASC, checkpoint_revision ASC;
                    """;

                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (!TryReadRevisionEntityFromReader(reader, out var row)
                        || !repoVerifiedRevisions.TryGetValue((row.CampaignId, row.CheckpointRevision), out var repoEntry)
                        || !RawRevisionRowMatchesExpected(row, repoEntry))
                    {
                        return VerificationOutcome.Fail(
                            CheckpointMigrationErrorCode.VerificationMismatch,
                            targetInspect.SchemaState,
                            targetCampaignCount: (int)rawLatestCount,
                            targetRevisionCount: (int)rawRevisionCount);
                    }

                    targetTotalPayloadBytes += row.PayloadBytes;
                    targetRevisionEntries.Add(repoEntry);
                }
            }

            await pgTx.CommitAsync(cancellationToken);

            var targetManifestSha256 = ComputeManifestSha256(
                targetLatestEntries,
                targetRevisionEntries,
                targetTotalPayloadBytes);
            if (!FixedTimeEqualsSha(sourceManifest.ManifestSha256, targetManifestSha256))
            {
                return VerificationOutcome.Fail(
                    CheckpointMigrationErrorCode.VerificationMismatch,
                    targetInspect.SchemaState,
                    targetCampaignCount: targetLatestEntries.Count,
                    targetRevisionCount: targetRevisionEntries.Count,
                    targetTotalPayloadBytes: targetTotalPayloadBytes,
                    targetManifestSha256: targetManifestSha256);
            }

            return VerificationOutcome.Success(
                targetInspect.SchemaState,
                targetLatestEntries.Count,
                targetRevisionEntries.Count,
                targetTotalPayloadBytes,
                targetManifestSha256);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return VerificationOutcome.Fail(
                CheckpointMigrationErrorCode.OperationCancelled,
                CheckpointMigrationTargetSchemaState.Unknown);
        }
        catch (Exception ex) when (IsPostgresQueryCanceledByToken(ex, cancellationToken))
        {
            return VerificationOutcome.Fail(
                CheckpointMigrationErrorCode.OperationCancelled,
                CheckpointMigrationTargetSchemaState.Unknown);
        }
        catch (Exception)
        {
            return VerificationOutcome.Fail(
                CheckpointMigrationErrorCode.TargetUnavailable,
                CheckpointMigrationTargetSchemaState.Unknown);
        }
    }

    private static async Task<TargetInspectResult> InspectTargetSchemaInTransactionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string schema,
        CancellationToken cancellationToken)
    {
        if (!await PostgresSchemaExistsAsync(connection, transaction, schema, cancellationToken))
        {
            return TargetInspectResult.Fail(
                CheckpointMigrationErrorCode.TargetSchemaIncompatible,
                CheckpointMigrationTargetSchemaState.Missing);
        }

        var existingTables = await ReadPostgresUserTablesAsync(connection, transaction, schema, cancellationToken);
        if (existingTables.Count == 0)
        {
            return TargetInspectResult.Success(CheckpointMigrationTargetSchemaState.EmptyUninitialized);
        }

        // Dedicated schema must never contain unrelated/foreign tables.
        foreach (var table in existingTables)
        {
            if (!CampaignCheckpointStorageSupport.RequiredColumns.ContainsKey(table))
            {
                return TargetInspectResult.Fail(
                    CheckpointMigrationErrorCode.TargetSchemaUnsafe,
                    CheckpointMigrationTargetSchemaState.Unsafe);
            }
        }

        for (var i = 0; i < CampaignCheckpointStorageSupport.RequiredTables.Length; i++)
        {
            if (!existingTables.Contains(CampaignCheckpointStorageSupport.RequiredTables[i]))
            {
                return TargetInspectResult.Fail(
                    CheckpointMigrationErrorCode.TargetSchemaIncompatible,
                    CheckpointMigrationTargetSchemaState.Incompatible);
            }
        }

        foreach (var pair in CampaignCheckpointStorageSupport.RequiredColumns)
        {
            var actualColumns = await ReadPostgresTableColumnsAsync(connection, transaction, schema, pair.Key, cancellationToken);
            for (var i = 0; i < pair.Value.Length; i++)
            {
                if (!actualColumns.Contains(pair.Value[i]))
                {
                    return TargetInspectResult.Fail(
                        CheckpointMigrationErrorCode.TargetSchemaIncompatible,
                        CheckpointMigrationTargetSchemaState.Incompatible);
                }
            }
        }

        if (!await ValidatePostgresSchemaMetadataAsync(connection, transaction, schema, cancellationToken))
        {
            return TargetInspectResult.Fail(
                CheckpointMigrationErrorCode.TargetSchemaIncompatible,
                CheckpointMigrationTargetSchemaState.Incompatible);
        }

        var hasRows = await TargetTablesHaveAnyRowsAsync(connection, transaction, schema, cancellationToken);
        return TargetInspectResult.Success(hasRows
            ? CheckpointMigrationTargetSchemaState.Populated
            : CheckpointMigrationTargetSchemaState.InitializedEmpty);
    }

    private static bool TryValidateSourceBackupPath(
        string? sourceBackupPath,
        out string normalizedPath,
        out CheckpointMigrationErrorCode error)
    {
        normalizedPath = string.Empty;
        error = CheckpointMigrationErrorCode.SourceNotFound;

        if (string.IsNullOrWhiteSpace(sourceBackupPath)
            || sourceBackupPath.Trim().Length != sourceBackupPath.Length
            || sourceBackupPath.Contains(';', StringComparison.Ordinal)
            || sourceBackupPath.Contains('\0', StringComparison.Ordinal)
            || string.Equals(sourceBackupPath, ":memory:", StringComparison.OrdinalIgnoreCase)
            || !Path.IsPathFullyQualified(sourceBackupPath))
        {
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(sourceBackupPath);
        }
        catch (Exception)
        {
            return false;
        }

        if (!File.Exists(fullPath))
        {
            return false;
        }

        if (HasSourceSidecarFiles(fullPath))
        {
            error = CheckpointMigrationErrorCode.SourceNotOfflineBackup;
            return false;
        }

        normalizedPath = fullPath;
        return true;
    }

    private static bool HasSourceSidecarFiles(string fullPath) =>
        File.Exists(fullPath + "-wal")
        || File.Exists(fullPath + "-shm")
        || File.Exists(fullPath + "-journal");

    private static SqliteConnection CreateImmutableReadOnlySqliteConnection(string fullPath)
    {
        var fileUri = new Uri(fullPath).AbsoluteUri;
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = $"{fileUri}?mode=ro&immutable=1",
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            ForeignKeys = true,
            DefaultTimeout = 5
        };
        return new SqliteConnection(builder.ToString());
    }

    private static async Task ExecuteSqlitePragmaAsync(
        SqliteConnection connection,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<bool> RunSqliteQuickCheckAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "PRAGMA quick_check(1);";
        var result = await cmd.ExecuteScalarAsync(cancellationToken);
        return string.Equals(result as string, "ok", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<CheckpointMigrationErrorCode?> ValidateSourceSqliteSchemaAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        var tables = new HashSet<string>(StringComparer.Ordinal);
        await using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = transaction;
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                if (!reader.IsDBNull(0))
                {
                    tables.Add(reader.GetString(0));
                }
            }
        }

        if (tables.Count != CampaignCheckpointStorageSupport.RequiredTables.Length)
        {
            return CheckpointMigrationErrorCode.SourceSchemaIncompatible;
        }

        for (var i = 0; i < CampaignCheckpointStorageSupport.RequiredTables.Length; i++)
        {
            if (!tables.Contains(CampaignCheckpointStorageSupport.RequiredTables[i]))
            {
                return CheckpointMigrationErrorCode.SourceSchemaIncompatible;
            }
        }

        foreach (var pair in CampaignCheckpointStorageSupport.RequiredColumns)
        {
            var actualColumns = new HashSet<string>(StringComparer.Ordinal);
            await using var colCmd = connection.CreateCommand();
            colCmd.Transaction = transaction;
            colCmd.CommandText = $"PRAGMA table_info({pair.Key});";
            await using var reader = await colCmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                if (!reader.IsDBNull(1))
                {
                    actualColumns.Add(reader.GetString(1));
                }
            }

            for (var i = 0; i < pair.Value.Length; i++)
            {
                if (!actualColumns.Contains(pair.Value[i]))
                {
                    return CheckpointMigrationErrorCode.SourceSchemaIncompatible;
                }
            }
        }

        var metadataCount = 0;
        await using (var metaCmd = connection.CreateCommand())
        {
            metaCmd.Transaction = transaction;
            metaCmd.CommandText = "SELECT id, schema_version, initialized_at_utc FROM persistence_schema_metadata;";
            await using var reader = await metaCmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                metadataCount++;
                if (metadataCount > 1
                    || reader.IsDBNull(0)
                    || reader.IsDBNull(1)
                    || reader.IsDBNull(2)
                    || reader.GetInt32(0) != 1
                    || reader.GetInt32(1) != CheckpointProtocol.StorageSchemaVersion
                    || string.IsNullOrWhiteSpace(reader.GetString(2)))
                {
                    return CheckpointMigrationErrorCode.SourceSchemaIncompatible;
                }
            }
        }

        return metadataCount == 1 ? null : CheckpointMigrationErrorCode.SourceSchemaIncompatible;
    }

    private static bool TryReadLatestEntityFromReader(DbDataReader reader, out CampaignCheckpointEntity entity)
    {
        entity = null!;
        try
        {
            if (reader.IsDBNull(0)
                || reader.IsDBNull(1)
                || reader.IsDBNull(2)
                || reader.IsDBNull(3)
                || reader.IsDBNull(4)
                || reader.IsDBNull(5)
                || reader.IsDBNull(9)
                || reader.IsDBNull(10)
                || reader.IsDBNull(11)
                || reader.IsDBNull(12)
                || reader.IsDBNull(13))
            {
                return false;
            }

            entity = new CampaignCheckpointEntity
            {
                CampaignId = reader.GetString(0),
                RoomId = reader.GetString(1),
                SchemaVersion = reader.GetInt32(2),
                CheckpointRevision = reader.GetInt64(3),
                GameRevision = reader.GetInt64(4),
                RoomRevision = reader.GetInt64(5),
                ScenarioId = reader.IsDBNull(6) ? null : reader.GetString(6),
                ScenarioVersion = reader.IsDBNull(7) ? null : reader.GetInt32(7),
                ScenarioSha256 = reader.IsDBNull(8) ? null : reader.GetString(8),
                CreatedAtUtc = reader.GetString(9),
                UpdatedAtUtc = reader.GetString(10),
                PayloadUtf8 = reader.GetFieldValue<byte[]>(11),
                PayloadSha256 = reader.GetString(12),
                PayloadBytes = reader.GetInt32(13)
            };
            return true;
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException)
        {
            return false;
        }
    }

    private static bool TryReadRevisionEntityFromReader(DbDataReader reader, out CampaignCheckpointRevisionEntity entity)
    {
        entity = null!;
        try
        {
            if (reader.IsDBNull(0)
                || reader.IsDBNull(1)
                || reader.IsDBNull(2)
                || reader.IsDBNull(3)
                || reader.IsDBNull(4)
                || reader.IsDBNull(5)
                || reader.IsDBNull(6)
                || reader.IsDBNull(7)
                || reader.IsDBNull(8)
                || reader.IsDBNull(9)
                || reader.IsDBNull(10))
            {
                return false;
            }

            entity = new CampaignCheckpointRevisionEntity
            {
                CampaignId = reader.GetString(0),
                CheckpointRevision = reader.GetInt64(1),
                RoomId = reader.GetString(2),
                SchemaVersion = reader.GetInt32(3),
                GameRevision = reader.GetInt64(4),
                RoomRevision = reader.GetInt64(5),
                CreatedAtUtc = reader.GetString(6),
                UpdatedAtUtc = reader.GetString(7),
                PayloadUtf8 = reader.GetFieldValue<byte[]>(8),
                PayloadSha256 = reader.GetString(9),
                PayloadBytes = reader.GetInt32(10)
            };
            return true;
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException)
        {
            return false;
        }
    }

    private static bool RawLatestRowMatchesExpected(CampaignCheckpointEntity row, LatestRowManifestEntry expected)
    {
        if (row.PayloadUtf8 is null
            || row.PayloadUtf8.Length != row.PayloadBytes
            || row.PayloadBytes != expected.PayloadBytes
            || !string.Equals(row.CampaignId, expected.CampaignId, StringComparison.Ordinal)
            || !string.Equals(row.RoomId, expected.RoomId, StringComparison.Ordinal)
            || row.SchemaVersion != expected.SchemaVersion
            || row.CheckpointRevision != expected.CheckpointRevision
            || row.GameRevision != expected.GameRevision
            || row.RoomRevision != expected.RoomRevision
            || !string.Equals(row.ScenarioId, expected.ScenarioId, StringComparison.Ordinal)
            || row.ScenarioVersion != expected.ScenarioVersion
            || !string.Equals(row.ScenarioSha256, expected.ScenarioSha256, StringComparison.Ordinal)
            || !string.Equals(row.CreatedAtUtc, expected.CreatedAtUtc, StringComparison.Ordinal)
            || !string.Equals(row.UpdatedAtUtc, expected.UpdatedAtUtc, StringComparison.Ordinal)
            || !FixedTimeEqualsSha(row.PayloadSha256, expected.PayloadSha256))
        {
            return false;
        }

        var actualPayloadSha = CheckpointCodec.ComputeSha256Hex(row.PayloadUtf8);
        return FixedTimeEqualsSha(actualPayloadSha, expected.PayloadSha256);
    }

    private static bool RawRevisionRowMatchesExpected(CampaignCheckpointRevisionEntity row, RevisionRowManifestEntry expected)
    {
        if (row.PayloadUtf8 is null
            || row.PayloadUtf8.Length != row.PayloadBytes
            || row.PayloadBytes != expected.PayloadBytes
            || !string.Equals(row.CampaignId, expected.CampaignId, StringComparison.Ordinal)
            || row.CheckpointRevision != expected.CheckpointRevision
            || !string.Equals(row.RoomId, expected.RoomId, StringComparison.Ordinal)
            || row.SchemaVersion != expected.SchemaVersion
            || row.GameRevision != expected.GameRevision
            || row.RoomRevision != expected.RoomRevision
            || !string.Equals(row.CreatedAtUtc, expected.CreatedAtUtc, StringComparison.Ordinal)
            || !string.Equals(row.UpdatedAtUtc, expected.UpdatedAtUtc, StringComparison.Ordinal)
            || !FixedTimeEqualsSha(row.PayloadSha256, expected.PayloadSha256))
        {
            return false;
        }

        var actualPayloadSha = CheckpointCodec.ComputeSha256Hex(row.PayloadUtf8);
        return FixedTimeEqualsSha(actualPayloadSha, expected.PayloadSha256);
    }

    private static bool LatestMatchesRevision(LatestRowManifestEntry latest, RevisionRowManifestEntry revision) =>
        string.Equals(latest.CampaignId, revision.CampaignId, StringComparison.Ordinal)
        && latest.CheckpointRevision == revision.CheckpointRevision
        && string.Equals(latest.RoomId, revision.RoomId, StringComparison.Ordinal)
        && latest.SchemaVersion == revision.SchemaVersion
        && latest.GameRevision == revision.GameRevision
        && latest.RoomRevision == revision.RoomRevision
        && string.Equals(latest.CreatedAtUtc, revision.CreatedAtUtc, StringComparison.Ordinal)
        && string.Equals(latest.UpdatedAtUtc, revision.UpdatedAtUtc, StringComparison.Ordinal)
        && FixedTimeEqualsSha(latest.PayloadSha256, revision.PayloadSha256)
        && latest.PayloadBytes == revision.PayloadBytes
        && FixedTimeEqualsSha(latest.RecoveryVerifiersSha256, revision.RecoveryVerifiersSha256);

    private static bool ListedMetadataMatchesExpected(CampaignCheckpointMetadata actual, LatestRowManifestEntry expected) =>
        string.Equals(actual.CampaignId.ToString("D"), expected.CampaignId, StringComparison.Ordinal)
        && string.Equals(actual.RoomId.ToString("D"), expected.RoomId, StringComparison.Ordinal)
        && actual.SchemaVersion == expected.SchemaVersion
        && actual.CheckpointRevision == expected.CheckpointRevision
        && actual.GameRevision == expected.GameRevision
        && actual.RoomRevision == expected.RoomRevision
        && string.Equals(actual.ScenarioRef?.ScenarioId, expected.ScenarioId, StringComparison.Ordinal)
        && actual.ScenarioRef?.Version == expected.ScenarioVersion
        && string.Equals(actual.ScenarioRef?.ContentSha256, expected.ScenarioSha256, StringComparison.Ordinal)
        && string.Equals(CampaignCheckpointStorageSupport.FormatUtc(actual.CreatedAtUtc), expected.CreatedAtUtc, StringComparison.Ordinal)
        && string.Equals(CampaignCheckpointStorageSupport.FormatUtc(actual.UpdatedAtUtc), expected.UpdatedAtUtc, StringComparison.Ordinal)
        && FixedTimeEqualsSha(actual.PayloadSha256, expected.PayloadSha256)
        && actual.PayloadBytes == expected.PayloadBytes;

    private static string ComputeRecoveryVerifiersSha256(CheckpointEnvelope envelope)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendLengthPrefixed(hash, "trpg-recovery-verifiers-v1");

        var orderedPlayers = envelope.RoomMembership.Players
            .OrderBy(p => p.PlayerId.ToString("D"), StringComparer.Ordinal)
            .ToArray();
        AppendLengthPrefixed(hash, orderedPlayers.Length.ToString(CultureInfo.InvariantCulture));
        for (var i = 0; i < orderedPlayers.Length; i++)
        {
            var player = orderedPlayers[i];
            AppendLengthPrefixed(hash, player.PlayerId.ToString("D"));
            AppendLengthPrefixed(hash, player.RecoveryVerifier is not null ? "1" : "0");
            AppendLengthPrefixed(hash, player.RecoveryVerifier ?? string.Empty);
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static string ComputeManifestSha256(
        IReadOnlyList<LatestRowManifestEntry> latestRows,
        IReadOnlyList<RevisionRowManifestEntry> revisionRows,
        long totalPayloadBytes)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendLengthPrefixed(hash, "trpg-checkpoint-manifest-v1");

        AppendLengthPrefixed(hash, latestRows.Count.ToString(CultureInfo.InvariantCulture));
        for (var i = 0; i < latestRows.Count; i++)
        {
            var row = latestRows[i];
            AppendLengthPrefixed(hash, "latest");
            AppendLengthPrefixed(hash, row.CampaignId);
            AppendLengthPrefixed(hash, row.RoomId);
            AppendLengthPrefixed(hash, row.SchemaVersion.ToString(CultureInfo.InvariantCulture));
            AppendLengthPrefixed(hash, row.CheckpointRevision.ToString(CultureInfo.InvariantCulture));
            AppendLengthPrefixed(hash, row.GameRevision.ToString(CultureInfo.InvariantCulture));
            AppendLengthPrefixed(hash, row.RoomRevision.ToString(CultureInfo.InvariantCulture));
            AppendLengthPrefixed(hash, row.ScenarioId is not null ? "1" : "0");
            AppendLengthPrefixed(hash, row.ScenarioId ?? string.Empty);
            AppendLengthPrefixed(hash, row.ScenarioVersion?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
            AppendLengthPrefixed(hash, row.ScenarioSha256 ?? string.Empty);
            AppendLengthPrefixed(hash, row.CreatedAtUtc);
            AppendLengthPrefixed(hash, row.UpdatedAtUtc);
            AppendLengthPrefixed(hash, row.PayloadSha256);
            AppendLengthPrefixed(hash, row.PayloadBytes.ToString(CultureInfo.InvariantCulture));
            AppendLengthPrefixed(hash, row.RecoveryVerifiersSha256);
        }

        AppendLengthPrefixed(hash, revisionRows.Count.ToString(CultureInfo.InvariantCulture));
        for (var i = 0; i < revisionRows.Count; i++)
        {
            var row = revisionRows[i];
            AppendLengthPrefixed(hash, "revision");
            AppendLengthPrefixed(hash, row.CampaignId);
            AppendLengthPrefixed(hash, row.CheckpointRevision.ToString(CultureInfo.InvariantCulture));
            AppendLengthPrefixed(hash, row.RoomId);
            AppendLengthPrefixed(hash, row.SchemaVersion.ToString(CultureInfo.InvariantCulture));
            AppendLengthPrefixed(hash, row.GameRevision.ToString(CultureInfo.InvariantCulture));
            AppendLengthPrefixed(hash, row.RoomRevision.ToString(CultureInfo.InvariantCulture));
            AppendLengthPrefixed(hash, row.CreatedAtUtc);
            AppendLengthPrefixed(hash, row.UpdatedAtUtc);
            AppendLengthPrefixed(hash, row.PayloadSha256);
            AppendLengthPrefixed(hash, row.PayloadBytes.ToString(CultureInfo.InvariantCulture));
            AppendLengthPrefixed(hash, row.RecoveryVerifiersSha256);
        }

        AppendLengthPrefixed(hash, totalPayloadBytes.ToString(CultureInfo.InvariantCulture));
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static void AppendLengthPrefixed(IncrementalHash hash, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        Span<byte> lengthPrefix = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lengthPrefix, bytes.Length);
        hash.AppendData(lengthPrefix);
        hash.AppendData(bytes);
    }

    private static bool FixedTimeEqualsSha(string left, string right)
    {
        if (left.Length != CheckpointProtocol.Sha256HexLength || right.Length != CheckpointProtocol.Sha256HexLength)
        {
            return false;
        }

        Span<byte> leftBytes = stackalloc byte[CheckpointProtocol.Sha256HexLength];
        Span<byte> rightBytes = stackalloc byte[CheckpointProtocol.Sha256HexLength];
        Encoding.ASCII.GetBytes(left, leftBytes);
        Encoding.ASCII.GetBytes(right, rightBytes);
        return CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private static async Task ExecutePostgresNonQueryAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task AcquireMigrationAdvisoryLockAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string schema,
        CancellationToken cancellationToken)
    {
        var lockKey = ComputeMigrationAdvisoryLockKey(schema);
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT pg_advisory_xact_lock(@lockKey);";
        cmd.Parameters.AddWithValue("lockKey", lockKey);
        _ = await cmd.ExecuteScalarAsync(cancellationToken);
    }

    private static long ComputeMigrationAdvisoryLockKey(string schema)
    {
        var keyBytes = Encoding.UTF8.GetBytes("trpg:campaign_persistence:migrate:" + schema);
        var hash = SHA256.HashData(keyBytes);
        return BinaryPrimitives.ReadInt64BigEndian(hash);
    }

    private static async Task<bool> PostgresSchemaExistsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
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

    private static async Task<HashSet<string>> ReadPostgresUserTablesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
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

    private static async Task<HashSet<string>> ReadPostgresTableColumnsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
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

    private static async Task<bool> ValidatePostgresSchemaMetadataAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string schema,
        CancellationToken cancellationToken)
    {
        var count = 0;
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = $"SELECT id, schema_version, initialized_at_utc FROM \"{schema}\".\"persistence_schema_metadata\";";
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            count++;
            if (count > 1
                || reader.IsDBNull(0)
                || reader.IsDBNull(1)
                || reader.IsDBNull(2)
                || reader.GetInt32(0) != 1
                || reader.GetInt32(1) != CheckpointProtocol.StorageSchemaVersion
                || string.IsNullOrWhiteSpace(reader.GetString(2)))
            {
                return false;
            }
        }

        return count == 1;
    }

    private static async Task<bool> TargetTablesHaveAnyRowsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string schema,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = $"""
            SELECT EXISTS (SELECT 1 FROM "{schema}"."campaign_checkpoints")
                OR EXISTS (SELECT 1 FROM "{schema}"."campaign_checkpoint_revisions");
            """;
        var result = await cmd.ExecuteScalarAsync(cancellationToken);
        return result is true;
    }

    private static async Task<long> ReadPostgresTableCountAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string quotedSchema,
        string tableName,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = $"SELECT COUNT(*) FROM {quotedSchema}.\"{tableName}\";";
        var result = await cmd.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    private static CheckpointMigrationErrorCode MapSourceDecodeError(CheckpointErrorCode code) => code switch
    {
        CheckpointErrorCode.UnsupportedSchemaVersion => CheckpointMigrationErrorCode.SourceSchemaIncompatible,
        CheckpointErrorCode.PayloadTooLarge => CheckpointMigrationErrorCode.SourceLimitExceeded,
        CheckpointErrorCode.OperationCancelled => CheckpointMigrationErrorCode.OperationCancelled,
        _ => CheckpointMigrationErrorCode.SourceCorrupted
    };

    private static CheckpointMigrationErrorCode MapRepositoryInitError(CheckpointErrorCode code) => code switch
    {
        CheckpointErrorCode.StorageSchemaIncompatible => CheckpointMigrationErrorCode.TargetSchemaIncompatible,
        CheckpointErrorCode.OperationCancelled => CheckpointMigrationErrorCode.OperationCancelled,
        _ => CheckpointMigrationErrorCode.TargetUnavailable
    };

    private static CheckpointMigrationErrorCode MapRepositoryVerifyError(CheckpointErrorCode code) => code switch
    {
        CheckpointErrorCode.StorageSchemaIncompatible => CheckpointMigrationErrorCode.TargetSchemaIncompatible,
        CheckpointErrorCode.OperationCancelled => CheckpointMigrationErrorCode.OperationCancelled,
        CheckpointErrorCode.StorageUnavailable => CheckpointMigrationErrorCode.TargetUnavailable,
        _ => CheckpointMigrationErrorCode.VerificationMismatch
    };

    private static CheckpointMigrationErrorCode ClassifySourceException(Exception ex)
    {
        var current = ex;
        while (current is not null)
        {
            if (current is SqliteException sqliteEx)
            {
                return sqliteEx.SqliteErrorCode switch
                {
                    SqliteErrorCodeCorrupt or SqliteErrorCodeNotADb or SqliteErrorCodeFormat =>
                        CheckpointMigrationErrorCode.SourceCorrupted,
                    _ => CheckpointMigrationErrorCode.SourceCorrupted
                };
            }

            current = current.InnerException;
        }

        return CheckpointMigrationErrorCode.SourceCorrupted;
    }

    private static bool IsPostgresQueryCanceledByToken(Exception ex, CancellationToken cancellationToken)
    {
        if (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        var current = ex;
        while (current is not null)
        {
            if (current is PostgresException pg
                && string.Equals(pg.SqlState, PostgresCampaignCheckpointRepository.SqlStateQueryCanceled, StringComparison.Ordinal))
            {
                return true;
            }

            current = current.InnerException;
        }

        return false;
    }

    private CheckpointMigrationResult Fail(
        CheckpointMigrationMode mode,
        CheckpointMigrationErrorCode error,
        CheckpointMigrationCommitState commitState,
        CheckpointMigrationTargetSchemaState schemaState,
        CheckpointMigrationManifest? sourceManifest = null)
    {
        var wireCode = CheckpointMigrationErrorCodes.ToWireCode(error);
        var safeSchema = IsSafeDedicatedTargetSchema(_targetOptions.Schema) ? _targetOptions.Schema : null;
        _logger?.LogWarning(
            "Checkpoint migration mode {Mode} failed with code {ErrorCode} (commitState={CommitState}, schema={Schema}).",
            mode,
            wireCode,
            commitState,
            safeSchema ?? "unsafe_or_unset");

        return new CheckpointMigrationResult(
            mode: mode,
            isSuccess: false,
            error: error,
            commitState: commitState,
            sourceUnchanged: true,
            verificationPassed: false,
            targetSchema: safeSchema,
            targetSchemaState: schemaState,
            sourceCampaignCount: sourceManifest?.LatestRows.Count ?? 0,
            sourceRevisionCount: sourceManifest?.RevisionRows.Count ?? 0,
            sourceTotalPayloadBytes: sourceManifest?.TotalPayloadBytes ?? 0,
            sourceManifestSha256: sourceManifest?.ManifestSha256);
    }

    private sealed class HistoryTracker
    {
        public long? PreviousRevision { get; set; }

        public int Count { get; set; }

        public bool MatchedLatest { get; set; }
    }

    private sealed record LatestRowManifestEntry(
        Guid CampaignIdGuid,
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
        string PayloadSha256,
        int PayloadBytes,
        string RecoveryVerifiersSha256)
    {
        public static LatestRowManifestEntry FromValidated(
            CampaignCheckpointEntity row,
            Guid campaignId,
            CheckpointEnvelope envelope) =>
            new(
                campaignId,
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
                row.PayloadBytes,
                ComputeRecoveryVerifiersSha256(envelope));

        public static LatestRowManifestEntry FromLoaded(LoadedCampaignCheckpoint loaded)
        {
            var env = loaded.Envelope;
            return new LatestRowManifestEntry(
                env.CampaignId,
                env.CampaignId.ToString("D"),
                env.RoomId.ToString("D"),
                env.SchemaVersion,
                env.CheckpointRevision,
                env.GameRevision,
                env.RoomRevision,
                env.ScenarioRef?.ScenarioId,
                env.ScenarioRef?.Version,
                env.ScenarioRef?.ContentSha256,
                CampaignCheckpointStorageSupport.FormatUtc(env.CreatedAtUtc),
                CampaignCheckpointStorageSupport.FormatUtc(env.UpdatedAtUtc),
                loaded.PayloadSha256,
                loaded.PayloadBytes,
                ComputeRecoveryVerifiersSha256(env));
        }
    }

    private sealed record RevisionRowManifestEntry(
        Guid CampaignIdGuid,
        string CampaignId,
        long CheckpointRevision,
        string RoomId,
        int SchemaVersion,
        long GameRevision,
        long RoomRevision,
        string CreatedAtUtc,
        string UpdatedAtUtc,
        string PayloadSha256,
        int PayloadBytes,
        string RecoveryVerifiersSha256)
    {
        public static RevisionRowManifestEntry FromValidated(
            CampaignCheckpointRevisionEntity row,
            Guid campaignId,
            CheckpointEnvelope envelope) =>
            new(
                campaignId,
                row.CampaignId,
                row.CheckpointRevision,
                row.RoomId,
                row.SchemaVersion,
                row.GameRevision,
                row.RoomRevision,
                row.CreatedAtUtc,
                row.UpdatedAtUtc,
                row.PayloadSha256,
                row.PayloadBytes,
                ComputeRecoveryVerifiersSha256(envelope));

        public static RevisionRowManifestEntry FromLoaded(LoadedCampaignCheckpoint loaded)
        {
            var env = loaded.Envelope;
            return new RevisionRowManifestEntry(
                env.CampaignId,
                env.CampaignId.ToString("D"),
                env.CheckpointRevision,
                env.RoomId.ToString("D"),
                env.SchemaVersion,
                env.GameRevision,
                env.RoomRevision,
                CampaignCheckpointStorageSupport.FormatUtc(env.CreatedAtUtc),
                CampaignCheckpointStorageSupport.FormatUtc(env.UpdatedAtUtc),
                loaded.PayloadSha256,
                loaded.PayloadBytes,
                ComputeRecoveryVerifiersSha256(env));
        }
    }

    private sealed record CheckpointMigrationManifest(
        IReadOnlyList<LatestRowManifestEntry> LatestRows,
        IReadOnlyList<RevisionRowManifestEntry> RevisionRows,
        long TotalPayloadBytes,
        string ManifestSha256);

    private sealed record SourceReadResult(
        bool IsSuccess,
        string? NormalizedSourcePath,
        CheckpointMigrationManifest? Manifest,
        CheckpointMigrationErrorCode? Error)
    {
        public static SourceReadResult Success(string normalizedSourcePath, CheckpointMigrationManifest manifest) =>
            new(true, normalizedSourcePath, manifest, null);

        public static SourceReadResult Fail(CheckpointMigrationErrorCode error) =>
            new(false, null, null, error);
    }

    private sealed record TargetInspectResult(
        bool IsSuccess,
        CheckpointMigrationTargetSchemaState SchemaState,
        CheckpointMigrationErrorCode? Error)
    {
        public static TargetInspectResult Success(CheckpointMigrationTargetSchemaState state) =>
            new(true, state, null);

        public static TargetInspectResult Fail(
            CheckpointMigrationErrorCode error,
            CheckpointMigrationTargetSchemaState state) =>
            new(false, state, error);
    }

    private sealed record ImportOutcome(
        bool IsSuccess,
        CheckpointMigrationErrorCode? Error,
        CheckpointMigrationCommitState CommitState,
        CheckpointMigrationTargetSchemaState SchemaState)
    {
        public static ImportOutcome Success() =>
            new(true, null, CheckpointMigrationCommitState.Committed, CheckpointMigrationTargetSchemaState.Populated);

        public static ImportOutcome Fail(
            CheckpointMigrationErrorCode error,
            CheckpointMigrationCommitState commitState,
            CheckpointMigrationTargetSchemaState schemaState) =>
            new(false, error, commitState, schemaState);
    }

    private sealed record VerificationOutcome(
        bool IsSuccess,
        CheckpointMigrationErrorCode? Error,
        CheckpointMigrationTargetSchemaState SchemaState,
        int? TargetCampaignCount,
        int? TargetRevisionCount,
        long? TargetTotalPayloadBytes,
        string? TargetManifestSha256)
    {
        public static VerificationOutcome Success(
            CheckpointMigrationTargetSchemaState schemaState,
            int targetCampaignCount,
            int targetRevisionCount,
            long targetTotalPayloadBytes,
            string targetManifestSha256) =>
            new(true, null, schemaState, targetCampaignCount, targetRevisionCount, targetTotalPayloadBytes, targetManifestSha256);

        public static VerificationOutcome Fail(
            CheckpointMigrationErrorCode error,
            CheckpointMigrationTargetSchemaState schemaState,
            int? targetCampaignCount = null,
            int? targetRevisionCount = null,
            long? targetTotalPayloadBytes = null,
            string? targetManifestSha256 = null) =>
            new(false, error, schemaState, targetCampaignCount, targetRevisionCount, targetTotalPayloadBytes, targetManifestSha256);
    }
}
