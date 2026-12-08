using System.Collections.Frozen;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Trpg.Multiplayer.Api.Persistence;

internal enum CampaignPersistenceProviderKind
{
    None,
    Sqlite,
    PostgreSql
}

internal sealed record CampaignPersistenceResolution(
    CampaignPersistenceProviderKind ProviderKind,
    CampaignPersistenceOptions? SqliteOptions,
    PostgresCampaignPersistenceOptions? PostgresOptions)
{
    public override string ToString() =>
        $"CampaignPersistenceResolution(Provider={ProviderKind})";
}

/// <summary>
/// Resolves opt-in campaign persistence provider configuration fail-closed.
/// Preserves SQLite default behavior when only CampaignPersistence:DatabasePath is configured,
/// disables persistence when no CampaignPersistence settings are configured,
/// and rejects ambiguous, mixed, or unsupported provider settings without silent fallback.
/// </summary>
internal static class CampaignPersistenceConfiguration
{
    public const string SectionName = "CampaignPersistence";
    public const string ProviderKey = "Provider";
    public const string DatabasePathKey = "DatabasePath";
    public const string PostgresConnectionStringKey = "PostgresConnectionString";
    public const string PostgresSchemaKey = "PostgresSchema";
    public const string MaxRetainedRevisionsKey = "MaxRetainedRevisionsPerCampaign";
    public const string BusyTimeoutMillisecondsKey = "BusyTimeoutMilliseconds";
    public const string CommandTimeoutSecondsKey = "CommandTimeoutSeconds";

    private static readonly FrozenSet<string> AllowedKeys = new[]
    {
        ProviderKey,
        DatabasePathKey,
        PostgresConnectionStringKey,
        PostgresSchemaKey,
        MaxRetainedRevisionsKey,
        BusyTimeoutMillisecondsKey,
        CommandTimeoutSecondsKey
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static IServiceCollection AddConfiguredCampaignPersistence(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var resolution = Resolve(configuration);
        switch (resolution.ProviderKind)
        {
            case CampaignPersistenceProviderKind.None:
                return services;

            case CampaignPersistenceProviderKind.Sqlite:
                services.AddSingleton(resolution.SqliteOptions!);
                services.AddSingleton<ICampaignCheckpointRepository, SqliteCampaignCheckpointRepository>();
                return services;

            case CampaignPersistenceProviderKind.PostgreSql:
                services.AddSingleton(resolution.PostgresOptions!);
                services.AddSingleton<ICampaignCheckpointRepository, PostgresCampaignCheckpointRepository>();
                return services;

            default:
                throw new InvalidOperationException("Unsupported campaign persistence provider resolution.");
        }
    }

    public static CampaignPersistenceResolution Resolve(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(SectionName);
        foreach (var child in section.GetChildren())
        {
            if (!AllowedKeys.Contains(child.Key) || child.GetChildren().Any())
            {
                throw new InvalidOperationException(
                    "CampaignPersistence configuration contains an unsupported setting.");
            }
        }

        var providerRaw = section[ProviderKey];
        var databasePath = section[DatabasePathKey];
        var postgresConnectionString = section[PostgresConnectionStringKey];
        var postgresSchema = section[PostgresSchemaKey];
        var maxRetainedRaw = section[MaxRetainedRevisionsKey];
        var busyTimeoutRaw = section[BusyTimeoutMillisecondsKey];
        var commandTimeoutRaw = section[CommandTimeoutSecondsKey];

        var hasAnyKey = providerRaw is not null
            || databasePath is not null
            || postgresConnectionString is not null
            || postgresSchema is not null
            || maxRetainedRaw is not null
            || busyTimeoutRaw is not null
            || commandTimeoutRaw is not null;

        if (!hasAnyKey)
        {
            return new CampaignPersistenceResolution(CampaignPersistenceProviderKind.None, null, null);
        }

        var explicitProvider = ParseOptionalProvider(providerRaw);
        var hasDatabasePath = databasePath is not null;
        var hasPostgresConnectionString = postgresConnectionString is not null;
        var hasPostgresSpecificSetting = hasPostgresConnectionString
            || postgresSchema is not null
            || commandTimeoutRaw is not null;
        var hasSqliteSpecificSetting = hasDatabasePath
            || busyTimeoutRaw is not null;

        if (hasDatabasePath && hasPostgresConnectionString)
        {
            throw new InvalidOperationException(
                "CampaignPersistence configuration is ambiguous: configure either SQLite DatabasePath or PostgresConnectionString, not both.");
        }

        CampaignPersistenceProviderKind resolvedProvider;
        if (explicitProvider.HasValue)
        {
            resolvedProvider = explicitProvider.Value;
        }
        else if (hasDatabasePath)
        {
            resolvedProvider = CampaignPersistenceProviderKind.Sqlite;
        }
        else if (hasPostgresConnectionString)
        {
            resolvedProvider = CampaignPersistenceProviderKind.PostgreSql;
        }
        else
        {
            throw new InvalidOperationException(
                "CampaignPersistence configuration is incomplete: specify either CampaignPersistence:DatabasePath or CampaignPersistence:PostgresConnectionString.");
        }

        var maxRetained = ParseOptionalInt(
            maxRetainedRaw,
            CheckpointProtocol.DefaultRetainedRevisionsPerCampaign,
            MaxRetainedRevisionsKey);

        if (resolvedProvider == CampaignPersistenceProviderKind.Sqlite)
        {
            if (hasPostgresSpecificSetting)
            {
                throw new InvalidOperationException(
                    "CampaignPersistence configuration is ambiguous: PostgreSQL settings cannot be combined with the SQLite provider.");
            }

            if (!hasDatabasePath)
            {
                throw new InvalidOperationException(
                    "CampaignPersistence:DatabasePath is required when CampaignPersistence:Provider is 'sqlite'.");
            }

            var busyTimeout = ParseOptionalInt(
                busyTimeoutRaw,
                CheckpointProtocol.DefaultBusyTimeoutMilliseconds,
                BusyTimeoutMillisecondsKey);

            var sqliteOptions = new CampaignPersistenceOptions(
                databasePath!,
                maxRetained,
                busyTimeout);
            return new CampaignPersistenceResolution(
                CampaignPersistenceProviderKind.Sqlite,
                sqliteOptions,
                null);
        }

        if (hasSqliteSpecificSetting)
        {
            throw new InvalidOperationException(
                "CampaignPersistence configuration is ambiguous: SQLite settings cannot be combined with the PostgreSQL provider.");
        }

        if (!hasPostgresConnectionString)
        {
            throw new InvalidOperationException(
                "CampaignPersistence:PostgresConnectionString is required when CampaignPersistence:Provider is 'postgresql'.");
        }

        var commandTimeout = ParseOptionalInt(
            commandTimeoutRaw,
            PostgresCampaignPersistenceOptions.DefaultCommandTimeoutSeconds,
            CommandTimeoutSecondsKey);

        var postgresOptions = new PostgresCampaignPersistenceOptions(
            postgresConnectionString!,
            postgresSchema,
            maxRetained,
            commandTimeout);
        return new CampaignPersistenceResolution(
            CampaignPersistenceProviderKind.PostgreSql,
            null,
            postgresOptions);
    }

    private static CampaignPersistenceProviderKind? ParseOptionalProvider(string? providerRaw)
    {
        if (providerRaw is null)
        {
            return null;
        }

        if (string.Equals(providerRaw, "sqlite", StringComparison.OrdinalIgnoreCase))
        {
            return CampaignPersistenceProviderKind.Sqlite;
        }

        if (string.Equals(providerRaw, "postgresql", StringComparison.OrdinalIgnoreCase)
            || string.Equals(providerRaw, "postgres", StringComparison.OrdinalIgnoreCase))
        {
            return CampaignPersistenceProviderKind.PostgreSql;
        }

        throw new InvalidOperationException(
            "CampaignPersistence:Provider is invalid. Supported values are 'sqlite' and 'postgresql'.");
    }

    private static int ParseOptionalInt(string? rawValue, int defaultValue, string keyName)
    {
        if (rawValue is null)
        {
            return defaultValue;
        }

        if (!int.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            throw new InvalidOperationException(
                $"CampaignPersistence:{keyName} must be a valid integer.");
        }

        return parsed;
    }
}
