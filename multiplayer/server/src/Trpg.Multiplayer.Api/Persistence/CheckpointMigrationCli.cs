using System.Buffers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace Trpg.Multiplayer.Api.Persistence;

/// <summary>
/// Operator-run CLI mode for lossless SQLite to PostgreSQL checkpoint migration.
/// Invoked via: <c>migrate-checkpoints --source-backup &lt;absolute-path&gt; (--dry-run | --apply | --verify-only)</c>.
/// Target PostgreSQL credentials are read exclusively from environment variables or configuration files,
/// never from CLI arguments, and are never printed to stdout, stderr, or logs.
/// </summary>
internal static class CheckpointMigrationCli
{
    public const string CommandName = "migrate-checkpoints";

    public const int ExitCodeSuccess = 0;
    public const int ExitCodeFailure = 1;
    public const int ExitCodeUsageOrConfigError = 2;

    private const string SourceBackupOption = "--source-backup";
    private const string SourceBackupPrefix = "--source-backup=";

    private static readonly JsonWriterOptions ReportWriterOptions = new()
    {
        Indented = true,
        SkipValidation = false
    };

    public static async Task<int> RunFromProcessAsync(string[] args)
    {
        var environmentName =
            Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
            ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT");

        var configBuilder = new ConfigurationBuilder()
            .SetBasePath(Directory.GetCurrentDirectory())
            .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false);

        if (!string.IsNullOrWhiteSpace(environmentName))
        {
            configBuilder.AddJsonFile($"appsettings.{environmentName}.json", optional: true, reloadOnChange: false);
        }

        // Intentionally excludes AddCommandLine so database credentials are never accepted on CLI.
        configBuilder.AddEnvironmentVariables();
        var configuration = configBuilder.Build();

        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cts.Cancel();
        };

        Console.CancelKeyPress += handler;
        try
        {
            return await RunAsync(args, configuration, Console.Out, Console.Error, cts.Token);
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
    }

    public static async Task<int> RunAsync(
        string[] args,
        IConfiguration configuration,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken = default,
        CheckpointMigrationLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        if (args.Length == 1
            && (string.Equals(args[0], "--help", StringComparison.Ordinal)
                || string.Equals(args[0], "-h", StringComparison.Ordinal)))
        {
            await stdout.WriteLineAsync(BuildUsageText());
            return ExitCodeSuccess;
        }

        if (!TryParseArguments(args, out var sourceBackupPath, out var mode))
        {
            var invalidArgsResult = new CheckpointMigrationResult(
                mode: CheckpointMigrationMode.DryRun,
                isSuccess: false,
                error: CheckpointMigrationErrorCode.InvalidArguments,
                commitState: CheckpointMigrationCommitState.NotAttempted,
                sourceUnchanged: true,
                verificationPassed: false,
                targetSchema: null,
                targetSchemaState: CheckpointMigrationTargetSchemaState.Unknown);
            await stderr.WriteLineAsync(FormatReportJson(invalidArgsResult));
            return ExitCodeUsageOrConfigError;
        }

        if (!TryResolveTargetOptions(configuration, out var targetOptions, out var configError, out var schemaState))
        {
            var configResult = new CheckpointMigrationResult(
                mode: mode,
                isSuccess: false,
                error: configError,
                commitState: CheckpointMigrationCommitState.NotAttempted,
                sourceUnchanged: true,
                verificationPassed: false,
                targetSchema: null,
                targetSchemaState: schemaState);
            await stderr.WriteLineAsync(FormatReportJson(configResult));
            return ExitCodeUsageOrConfigError;
        }

        var migrator = new SqliteToPostgresCheckpointMigrator(targetOptions!, limits);
        var result = mode switch
        {
            CheckpointMigrationMode.DryRun => await migrator.DryRunAsync(sourceBackupPath!, cancellationToken),
            CheckpointMigrationMode.Apply => await migrator.ApplyAsync(sourceBackupPath!, cancellationToken),
            CheckpointMigrationMode.VerifyOnly => await migrator.VerifyOnlyAsync(sourceBackupPath!, cancellationToken),
            _ => new CheckpointMigrationResult(
                mode: mode,
                isSuccess: false,
                error: CheckpointMigrationErrorCode.InvalidArguments,
                commitState: CheckpointMigrationCommitState.NotAttempted,
                sourceUnchanged: true,
                verificationPassed: false,
                targetSchema: null,
                targetSchemaState: CheckpointMigrationTargetSchemaState.Unknown)
        };

        var reportJson = FormatReportJson(result);
        if (result.IsSuccess)
        {
            await stdout.WriteLineAsync(reportJson);
            return ExitCodeSuccess;
        }

        await stderr.WriteLineAsync(reportJson);
        return ExitCodeFailure;
    }

    internal static string BuildUsageText() =>
        """
        Usage:
          dotnet run --project src/Trpg.Multiplayer.Api/Trpg.Multiplayer.Api.csproj -- migrate-checkpoints --source-backup <absolute-path> (--dry-run | --apply | --verify-only)

        Options:
          --source-backup <path>   Absolute path to a self-contained offline SQLite backup file (no -wal/-shm/-journal sidecars).
          --dry-run                Read-only validation of source SQLite snapshot and target PostgreSQL dedicated empty schema (zero writes).
          --apply                  Validate source, initialize dedicated empty schema if needed, atomically import all rows, and run independent repository read-back verification.
          --verify-only            Read-only verification comparing source SQLite backup against migrated PostgreSQL target via repository read-back and full manifest hash.
          --help, -h               Show this help text.

        Configuration (environment variables or appsettings.json ONLY; never pass credentials on the command line):
          CampaignPersistence__Provider=postgresql
          CampaignPersistence__PostgresConnectionString=<Npgsql connection string>
          CampaignPersistence__PostgresSchema=<dedicated non-public schema>
          CampaignPersistence__CommandTimeoutSeconds=<optional 1..120>
        """;

    private static bool TryParseArguments(
        string[] args,
        out string? sourceBackupPath,
        out CheckpointMigrationMode mode)
    {
        sourceBackupPath = null;
        mode = CheckpointMigrationMode.DryRun;
        CheckpointMigrationMode? parsedMode = null;

        if (args.Length == 0)
        {
            return false;
        }

        for (var i = 0; i < args.Length; i++)
        {
            var token = args[i];
            if (string.Equals(token, SourceBackupOption, StringComparison.Ordinal))
            {
                if (sourceBackupPath is not null || i + 1 >= args.Length)
                {
                    return false;
                }

                var value = args[++i];
                if (string.IsNullOrWhiteSpace(value))
                {
                    return false;
                }

                sourceBackupPath = value;
                continue;
            }

            if (token.StartsWith(SourceBackupPrefix, StringComparison.Ordinal))
            {
                if (sourceBackupPath is not null)
                {
                    return false;
                }

                var value = token[SourceBackupPrefix.Length..];
                if (string.IsNullOrWhiteSpace(value))
                {
                    return false;
                }

                sourceBackupPath = value;
                continue;
            }

            if (string.Equals(token, "--dry-run", StringComparison.Ordinal))
            {
                if (parsedMode.HasValue)
                {
                    return false;
                }

                parsedMode = CheckpointMigrationMode.DryRun;
                continue;
            }

            if (string.Equals(token, "--apply", StringComparison.Ordinal))
            {
                if (parsedMode.HasValue)
                {
                    return false;
                }

                parsedMode = CheckpointMigrationMode.Apply;
                continue;
            }

            if (string.Equals(token, "--verify-only", StringComparison.Ordinal))
            {
                if (parsedMode.HasValue)
                {
                    return false;
                }

                parsedMode = CheckpointMigrationMode.VerifyOnly;
                continue;
            }

            // Reject any unknown flag, positional argument, or credential-bearing CLI option without echoing it.
            return false;
        }

        if (sourceBackupPath is null || !parsedMode.HasValue)
        {
            return false;
        }

        mode = parsedMode.Value;
        return true;
    }

    private static bool TryResolveTargetOptions(
        IConfiguration configuration,
        out PostgresCampaignPersistenceOptions? options,
        out CheckpointMigrationErrorCode error,
        out CheckpointMigrationTargetSchemaState schemaState)
    {
        options = null;
        error = CheckpointMigrationErrorCode.InvalidConfiguration;
        schemaState = CheckpointMigrationTargetSchemaState.Unknown;

        CampaignPersistenceResolution resolution;
        try
        {
            resolution = CampaignPersistenceConfiguration.Resolve(configuration);
        }
        catch (Exception)
        {
            return false;
        }

        if (resolution.ProviderKind != CampaignPersistenceProviderKind.PostgreSql
            || resolution.PostgresOptions is null)
        {
            return false;
        }

        if (!SqliteToPostgresCheckpointMigrator.IsSafeDedicatedTargetSchema(resolution.PostgresOptions.Schema))
        {
            error = CheckpointMigrationErrorCode.TargetSchemaUnsafe;
            schemaState = CheckpointMigrationTargetSchemaState.Unsafe;
            return false;
        }

        options = resolution.PostgresOptions;
        return true;
    }

    internal static string FormatReportJson(CheckpointMigrationResult result)
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var writer = new Utf8JsonWriter(buffer, ReportWriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("command", CommandName);
            writer.WriteString("mode", FormatMode(result.Mode));
            writer.WriteBoolean("success", result.IsSuccess);

            if (result.ErrorCode is not null)
            {
                writer.WriteString("errorCode", result.ErrorCode);
            }
            else
            {
                writer.WriteNull("errorCode");
            }

            if (result.SafeMessage is not null)
            {
                writer.WriteString("message", result.SafeMessage);
            }
            else
            {
                writer.WriteNull("message");
            }

            writer.WriteBoolean("committed", result.Committed);
            writer.WriteString("commitState", FormatCommitState(result.CommitState));
            writer.WriteBoolean("sourceUnchanged", result.SourceUnchanged);
            writer.WriteBoolean("verificationPassed", result.VerificationPassed);

            if (result.TargetSchema is not null)
            {
                writer.WriteString("targetSchema", result.TargetSchema);
            }
            else
            {
                writer.WriteNull("targetSchema");
            }

            writer.WriteString("targetSchemaState", FormatSchemaState(result.TargetSchemaState));
            writer.WriteNumber("sourceCampaignCount", result.SourceCampaignCount);
            writer.WriteNumber("sourceRevisionCount", result.SourceRevisionCount);
            writer.WriteNumber("sourceTotalPayloadBytes", result.SourceTotalPayloadBytes);

            if (result.SourceManifestSha256 is not null)
            {
                writer.WriteString("sourceManifestSha256", result.SourceManifestSha256);
            }
            else
            {
                writer.WriteNull("sourceManifestSha256");
            }

            if (result.TargetCampaignCount.HasValue)
            {
                writer.WriteNumber("targetCampaignCount", result.TargetCampaignCount.Value);
            }
            else
            {
                writer.WriteNull("targetCampaignCount");
            }

            if (result.TargetRevisionCount.HasValue)
            {
                writer.WriteNumber("targetRevisionCount", result.TargetRevisionCount.Value);
            }
            else
            {
                writer.WriteNull("targetRevisionCount");
            }

            if (result.TargetTotalPayloadBytes.HasValue)
            {
                writer.WriteNumber("targetTotalPayloadBytes", result.TargetTotalPayloadBytes.Value);
            }
            else
            {
                writer.WriteNull("targetTotalPayloadBytes");
            }

            if (result.TargetManifestSha256 is not null)
            {
                writer.WriteString("targetManifestSha256", result.TargetManifestSha256);
            }
            else
            {
                writer.WriteNull("targetManifestSha256");
            }

            writer.WriteString("rollbackGuidance", result.RollbackGuidance);
            writer.WriteEndObject();
            writer.Flush();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string FormatMode(CheckpointMigrationMode mode) => mode switch
    {
        CheckpointMigrationMode.DryRun => "dry-run",
        CheckpointMigrationMode.Apply => "apply",
        CheckpointMigrationMode.VerifyOnly => "verify-only",
        _ => "unknown"
    };

    private static string FormatCommitState(CheckpointMigrationCommitState state) => state switch
    {
        CheckpointMigrationCommitState.NotAttempted => "not_attempted",
        CheckpointMigrationCommitState.RolledBack => "rolled_back",
        CheckpointMigrationCommitState.Committed => "committed",
        CheckpointMigrationCommitState.Uncertain => "uncertain",
        _ => "unknown"
    };

    private static string FormatSchemaState(CheckpointMigrationTargetSchemaState state) => state switch
    {
        CheckpointMigrationTargetSchemaState.Missing => "missing",
        CheckpointMigrationTargetSchemaState.Unsafe => "unsafe",
        CheckpointMigrationTargetSchemaState.Incompatible => "incompatible",
        CheckpointMigrationTargetSchemaState.EmptyUninitialized => "empty_uninitialized",
        CheckpointMigrationTargetSchemaState.InitializedEmpty => "initialized_empty",
        CheckpointMigrationTargetSchemaState.Populated => "populated",
        _ => "unknown"
    };
}
