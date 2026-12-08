using Npgsql;

namespace Trpg.Multiplayer.Api.Persistence;

/// <summary>
/// Validated opt-in PostgreSQL persistence options.
/// Never exposes raw connection strings or credentials in <see cref="ToString"/> or validation errors.
/// </summary>
internal sealed class PostgresCampaignPersistenceOptions
{
    public const string DefaultSchema = "public";
    public const int DefaultCommandTimeoutSeconds = 15;
    public const int MinCommandTimeoutSeconds = 1;
    public const int MaxCommandTimeoutSeconds = 120;
    public const int MaxSchemaIdentifierLength = 63;

    private readonly string _normalizedConnectionString;

    public PostgresCampaignPersistenceOptions(
        string connectionString,
        string? schema = null,
        int maxRetainedRevisionsPerCampaign = CheckpointProtocol.DefaultRetainedRevisionsPerCampaign,
        int commandTimeoutSeconds = DefaultCommandTimeoutSeconds)
    {
        if (string.IsNullOrWhiteSpace(connectionString)
            || connectionString.Contains('\0', StringComparison.Ordinal)
            || connectionString.Contains('\r', StringComparison.Ordinal)
            || connectionString.Contains('\n', StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "PostgresConnectionString must be a non-empty single-line PostgreSQL connection string.",
                nameof(connectionString));
        }

        if (maxRetainedRevisionsPerCampaign is < 1 or > CheckpointProtocol.MaxRetainedRevisionsPerCampaign)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxRetainedRevisionsPerCampaign),
                $"MaxRetainedRevisionsPerCampaign must be between 1 and {CheckpointProtocol.MaxRetainedRevisionsPerCampaign}.");
        }

        if (commandTimeoutSeconds is < MinCommandTimeoutSeconds or > MaxCommandTimeoutSeconds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(commandTimeoutSeconds),
                $"CommandTimeoutSeconds must be between {MinCommandTimeoutSeconds} and {MaxCommandTimeoutSeconds}.");
        }

        if (schema is not null && !IsValidTargetSchema(schema))
        {
            throw new ArgumentException(
                "PostgresSchema must be a valid lowercase non-system PostgreSQL schema identifier.",
                nameof(schema));
        }

        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (Exception)
        {
            // Never propagate parser exception text or inner exceptions that may echo connection string secrets.
            throw new ArgumentException(
                "PostgresConnectionString is not a valid PostgreSQL connection string.",
                nameof(connectionString));
        }

        if (string.IsNullOrWhiteSpace(builder.Host))
        {
            throw new ArgumentException(
                "PostgresConnectionString must specify a PostgreSQL Host.",
                nameof(connectionString));
        }

        if (string.IsNullOrWhiteSpace(builder.Database))
        {
            throw new ArgumentException(
                "PostgresConnectionString must specify a PostgreSQL Database.",
                nameof(connectionString));
        }

        string effectiveSchema;
        if (!string.IsNullOrEmpty(builder.SearchPath))
        {
            if (!IsValidTargetSchema(builder.SearchPath))
            {
                throw new ArgumentException(
                    "PostgresConnectionString SearchPath must be a single valid lowercase non-system PostgreSQL schema identifier.",
                    nameof(connectionString));
            }

            if (schema is not null && !string.Equals(schema, builder.SearchPath, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    "PostgreSQL schema configuration is ambiguous between PostgresSchema and SearchPath in the connection string.",
                    nameof(schema));
            }

            effectiveSchema = builder.SearchPath;
        }
        else
        {
            effectiveSchema = schema ?? DefaultSchema;
        }

        builder.SearchPath = effectiveSchema;
        builder.CommandTimeout = commandTimeoutSeconds;
        builder.IncludeErrorDetail = false;
        builder.PersistSecurityInfo = false;

        _normalizedConnectionString = builder.ConnectionString;
        Schema = effectiveSchema;
        MaxRetainedRevisionsPerCampaign = maxRetainedRevisionsPerCampaign;
        CommandTimeoutSeconds = commandTimeoutSeconds;
    }

    public string Schema { get; }

    public int MaxRetainedRevisionsPerCampaign { get; }

    public int CommandTimeoutSeconds { get; }

    internal string GetConnectionString() => _normalizedConnectionString;

    public static bool IsValidTargetSchema(string? schema)
    {
        if (string.IsNullOrEmpty(schema) || schema.Length > MaxSchemaIdentifierLength)
        {
            return false;
        }

        if (schema.StartsWith("pg_", StringComparison.Ordinal)
            || string.Equals(schema, "information_schema", StringComparison.Ordinal))
        {
            return false;
        }

        var first = schema[0];
        if (first is not (>= 'a' and <= 'z') && first != '_')
        {
            return false;
        }

        for (var i = 1; i < schema.Length; i++)
        {
            var c = schema[i];
            var valid = (c is >= 'a' and <= 'z')
                || (c is >= '0' and <= '9')
                || c == '_';
            if (!valid)
            {
                return false;
            }
        }

        return true;
    }

    public override string ToString() =>
        $"PostgresCampaignPersistenceOptions(Schema={Schema}, MaxRetainedRevisions={MaxRetainedRevisionsPerCampaign}, CommandTimeoutSeconds={CommandTimeoutSeconds})";
}
