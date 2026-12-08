using System.Collections.Frozen;
using Trpg.Multiplayer.Api.Ai.Narrative;
using Trpg.Multiplayer.Api.Ai.Proposals;
using Trpg.Multiplayer.Api.Gameplay;

namespace Trpg.Multiplayer.Api.Persistence;

internal static class CheckpointProtocol
{
    public const int EnvelopeSchemaVersion = 1;
    public const int StorageSchemaVersion = 1;

    public const int RoomMembershipSectionVersion = 1;
    public const int CanonicalGameSectionVersion = 1;
    public const int CharacterSheetsSectionVersion = 1;
    public const int ScenarioProgressSectionVersion = 1;
    public const int PrivateKnowledgeSectionVersion = 1;
    public const int PublicNarrationSectionVersion = 1;

    public const string CombatStateKindNone = "none";
    public const string SupportedWeaponMode = "melee_non_impaling";
    public const string SupportedSheetSystem = "coc7";
    public const string CreationMethodPointBuy480 = "pointbuy480";
    public const string CreationMethodCoc5 = "coc5";

    public const int MaxPayloadBytes = 1024 * 1024;
    public const int MaxJsonDepth = 16;

    public const int MaxPlayers = 16;
    public const int MaxCharacters = 16;
    public const int MaxCharacterSheets = 16;
    public const int MaxCheckValuesPerCharacter = 128;
    public const int MaxSkillAllocationsPerSheet = 128;
    public const int MaxComputedSkillsPerSheet = 128;
    public const int MaxOccupationChoicesPerSheet = 16;
    public const int MaxDamageHistory = CharacterHealthState.HistoryLimit;
    public const int MaxTreatmentHistory = CharacterHealthState.TreatmentHistoryLimit;
    public const int MaxDyingChecks = CharacterHealthState.DyingCheckHistoryLimit;
    public const int MaxInvestigationAttempts = InvestigationDefinition.MaxTotalAttempts;
    public const int MaxAdditionalOwnerClues = 128;
    public const int MaxNarrativeEntries = AiNarrativeHistoryProtocol.MaxRetainedEntries;
    public const int MaxNarrativeLength = AiNarrativeProposalProtocol.MaxNarrativeLength;
    public const int MaxVisitedScenes = 64;
    public const int MaxCompletedScenes = 64;
    public const int MaxScenarioFlags = 128;

    public const int DefaultRetainedRevisionsPerCampaign = 8;
    public const int MaxRetainedRevisionsPerCampaign = 64;
    public const int DefaultBusyTimeoutMilliseconds = 5000;
    public const int MinBusyTimeoutMilliseconds = 100;
    public const int MaxBusyTimeoutMilliseconds = 30000;
    public const int MaxListCampaignsCount = 256;

    public const int MaxIdentifierLength = 80;
    public const int MaxNameLength = 100;
    public const int MaxLabelLength = 120;
    public const int MaxEndpointLength = 512;
    public const int MaxBackgroundLength = 2000;
    public const int MaxClueTitleLength = 200;
    public const int MaxClueTextLength = 2000;
    public const int MaxFlagValueLength = 256;
    public const int MaxEventKeyLength = 128;
    public const int MaxReasonLength = 80;
    public const int MaxSourceIdLength = 128;
    public const int Sha256HexLength = 64;
}

internal enum CheckpointErrorCode
{
    InvalidRequest,
    RecoveryProofRejected,
    RoomAlreadyActive,
    HostMustResume,
    InvalidEnvelope,
    InvalidPayload,
    PayloadTooLarge,
    UnsupportedSchemaVersion,
    UnsupportedCombatState,
    UnsupportedRuntimeState,
    NotFound,
    AlreadyExists,
    StaleCheckpointRevision,
    DataCorrupted,
    StorageSchemaIncompatible,
    StorageUnavailable,
    OperationCancelled
}

/// <summary>
/// Allowlisted fixed safe error codes and static messages for Phase 4B persistence operations.
/// Never includes raw payloads, SQL statements, file paths, secrets, tokens, or exception details.
/// </summary>
internal static class CheckpointErrorCodes
{
    public const string InvalidRequest = "checkpoint_invalid_request";
    public const string RecoveryProofRejected = "checkpoint_recovery_proof_rejected";
    public const string RoomAlreadyActive = "checkpoint_room_already_active";
    public const string HostMustResume = "checkpoint_host_must_resume";
    public const string InvalidEnvelope = "checkpoint_invalid_envelope";
    public const string InvalidPayload = "checkpoint_invalid_payload";
    public const string PayloadTooLarge = "checkpoint_payload_too_large";
    public const string UnsupportedSchemaVersion = "checkpoint_unsupported_schema_version";
    public const string UnsupportedCombatState = "checkpoint_unsupported_combat_state";
    public const string UnsupportedRuntimeState = "checkpoint_unsupported_runtime_state";
    public const string NotFound = "checkpoint_not_found";
    public const string AlreadyExists = "checkpoint_already_exists";
    public const string StaleCheckpointRevision = "checkpoint_stale_revision";
    public const string DataCorrupted = "checkpoint_data_corrupted";
    public const string StorageSchemaIncompatible = "checkpoint_storage_schema_incompatible";
    public const string StorageUnavailable = "checkpoint_storage_unavailable";
    public const string OperationCancelled = "checkpoint_operation_cancelled";

    public static IReadOnlySet<string> All { get; } = new[]
    {
        InvalidRequest,
        RecoveryProofRejected,
        RoomAlreadyActive,
        HostMustResume,
        InvalidEnvelope,
        InvalidPayload,
        PayloadTooLarge,
        UnsupportedSchemaVersion,
        UnsupportedCombatState,
        UnsupportedRuntimeState,
        NotFound,
        AlreadyExists,
        StaleCheckpointRevision,
        DataCorrupted,
        StorageSchemaIncompatible,
        StorageUnavailable,
        OperationCancelled
    }.ToFrozenSet(StringComparer.Ordinal);

    public static string ToWireCode(CheckpointErrorCode code) => code switch
    {
        CheckpointErrorCode.InvalidRequest => InvalidRequest,
        CheckpointErrorCode.RecoveryProofRejected => RecoveryProofRejected,
        CheckpointErrorCode.RoomAlreadyActive => RoomAlreadyActive,
        CheckpointErrorCode.HostMustResume => HostMustResume,
        CheckpointErrorCode.InvalidEnvelope => InvalidEnvelope,
        CheckpointErrorCode.InvalidPayload => InvalidPayload,
        CheckpointErrorCode.PayloadTooLarge => PayloadTooLarge,
        CheckpointErrorCode.UnsupportedSchemaVersion => UnsupportedSchemaVersion,
        CheckpointErrorCode.UnsupportedCombatState => UnsupportedCombatState,
        CheckpointErrorCode.UnsupportedRuntimeState => UnsupportedRuntimeState,
        CheckpointErrorCode.NotFound => NotFound,
        CheckpointErrorCode.AlreadyExists => AlreadyExists,
        CheckpointErrorCode.StaleCheckpointRevision => StaleCheckpointRevision,
        CheckpointErrorCode.DataCorrupted => DataCorrupted,
        CheckpointErrorCode.StorageSchemaIncompatible => StorageSchemaIncompatible,
        CheckpointErrorCode.StorageUnavailable => StorageUnavailable,
        CheckpointErrorCode.OperationCancelled => OperationCancelled,
        _ => InvalidRequest
    };

    public static string GetSafeMessage(CheckpointErrorCode code) => code switch
    {
        CheckpointErrorCode.InvalidRequest => "Persistence request parameters are invalid.",
        CheckpointErrorCode.RecoveryProofRejected => "The member recovery proof was rejected.",
        CheckpointErrorCode.RoomAlreadyActive => "The room or member session is already active.",
        CheckpointErrorCode.HostMustResume => "The host must reopen the campaign first.",
        CheckpointErrorCode.InvalidEnvelope => "Checkpoint envelope failed structural or invariant validation.",
        CheckpointErrorCode.InvalidPayload => "Checkpoint payload failed strict bounded decoding.",
        CheckpointErrorCode.PayloadTooLarge => "Checkpoint payload exceeds the maximum allowed UTF-8 byte limit.",
        CheckpointErrorCode.UnsupportedSchemaVersion => "Checkpoint schema or section version is not supported.",
        CheckpointErrorCode.UnsupportedCombatState => "Combat or pending combat state cannot be safely persisted or restored yet.",
        CheckpointErrorCode.UnsupportedRuntimeState => "Runtime state contains an unsupported or in-flight condition and was refused.",
        CheckpointErrorCode.NotFound => "Requested campaign checkpoint was not found.",
        CheckpointErrorCode.AlreadyExists => "A checkpoint already exists for this campaign.",
        CheckpointErrorCode.StaleCheckpointRevision => "Expected checkpoint revision does not match the committed revision.",
        CheckpointErrorCode.DataCorrupted => "Stored checkpoint data failed integrity verification or database validation.",
        CheckpointErrorCode.StorageSchemaIncompatible => "Campaign persistence database schema is incompatible with this server version.",
        CheckpointErrorCode.StorageUnavailable => "Campaign persistence storage is currently unavailable.",
        CheckpointErrorCode.OperationCancelled => "Persistence operation was cancelled.",
        _ => "Persistence operation failed."
    };
}

internal sealed class CheckpointOperationResult<T>
{
    private CheckpointOperationResult(
        T? value,
        CheckpointErrorCode? error,
        long? currentCheckpointRevision)
    {
        Value = value;
        Error = error;
        ErrorCode = error is { } code ? CheckpointErrorCodes.ToWireCode(code) : null;
        SafeMessage = error is { } messageCode ? CheckpointErrorCodes.GetSafeMessage(messageCode) : null;
        CurrentCheckpointRevision = currentCheckpointRevision;
    }

    public T? Value { get; }

    public CheckpointErrorCode? Error { get; }

    public string? ErrorCode { get; }

    public string? SafeMessage { get; }

    public long? CurrentCheckpointRevision { get; }

    public bool IsSuccess => Error is null;

    public static CheckpointOperationResult<T> Success(T value) =>
        new(value, null, null);

    public static CheckpointOperationResult<T> Failure(
        CheckpointErrorCode error,
        long? currentCheckpointRevision = null) =>
        new(default, error, currentCheckpointRevision);

    public override string ToString() => IsSuccess
        ? $"CheckpointOperationResult<{typeof(T).Name}>(Success)"
        : $"CheckpointOperationResult<{typeof(T).Name}>(Error={ErrorCode}, CurrentRevision={CurrentCheckpointRevision?.ToString() ?? "none"})";
}

internal sealed class CampaignPersistenceOptions
{
    public CampaignPersistenceOptions(
        string databasePath,
        int maxRetainedRevisionsPerCampaign = CheckpointProtocol.DefaultRetainedRevisionsPerCampaign,
        int busyTimeoutMilliseconds = CheckpointProtocol.DefaultBusyTimeoutMilliseconds)
    {
        if (string.IsNullOrWhiteSpace(databasePath)
            || databasePath.Trim().Length != databasePath.Length
            || databasePath.Contains(';', StringComparison.Ordinal)
            || databasePath.Contains('\0', StringComparison.Ordinal)
            || string.Equals(databasePath, ":memory:", StringComparison.OrdinalIgnoreCase)
            || !Path.IsPathFullyQualified(databasePath))
        {
            throw new ArgumentException(
                "DatabasePath must be a fully qualified local file path without connection-string separators.",
                nameof(databasePath));
        }

        if (maxRetainedRevisionsPerCampaign is < 1 or > CheckpointProtocol.MaxRetainedRevisionsPerCampaign)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxRetainedRevisionsPerCampaign),
                $"MaxRetainedRevisionsPerCampaign must be between 1 and {CheckpointProtocol.MaxRetainedRevisionsPerCampaign}.");
        }

        if (busyTimeoutMilliseconds is < CheckpointProtocol.MinBusyTimeoutMilliseconds or > CheckpointProtocol.MaxBusyTimeoutMilliseconds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(busyTimeoutMilliseconds),
                $"BusyTimeoutMilliseconds must be between {CheckpointProtocol.MinBusyTimeoutMilliseconds} and {CheckpointProtocol.MaxBusyTimeoutMilliseconds}.");
        }

        DatabasePath = Path.GetFullPath(databasePath);
        MaxRetainedRevisionsPerCampaign = maxRetainedRevisionsPerCampaign;
        BusyTimeoutMilliseconds = busyTimeoutMilliseconds;
    }

    public string DatabasePath { get; }

    public int MaxRetainedRevisionsPerCampaign { get; }

    public int BusyTimeoutMilliseconds { get; }

    public override string ToString() =>
        $"CampaignPersistenceOptions(MaxRetainedRevisions={MaxRetainedRevisionsPerCampaign}, BusyTimeoutMs={BusyTimeoutMilliseconds})";
}

internal sealed class EncodedCheckpointPayload
{
    private readonly byte[] _payloadUtf8;

    internal EncodedCheckpointPayload(byte[] payloadUtf8, string payloadSha256)
    {
        ArgumentNullException.ThrowIfNull(payloadUtf8);
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadSha256);

        _payloadUtf8 = (byte[])payloadUtf8.Clone();
        PayloadSha256 = payloadSha256;
    }

    public int PayloadBytes => _payloadUtf8.Length;

    public string PayloadSha256 { get; }

    public byte[] ToByteArray() => (byte[])_payloadUtf8.Clone();

    public ReadOnlySpan<byte> AsSpan() => _payloadUtf8;

    public override string ToString() =>
        $"EncodedCheckpointPayload(Bytes={PayloadBytes}, Sha256Length={PayloadSha256.Length})";
}

internal sealed class SavedCheckpointReceipt
{
    public SavedCheckpointReceipt(
        Guid campaignId,
        Guid roomId,
        long checkpointRevision,
        long gameRevision,
        long roomRevision,
        string payloadSha256,
        int payloadBytes,
        DateTimeOffset updatedAtUtc)
    {
        CampaignId = campaignId;
        RoomId = roomId;
        CheckpointRevision = checkpointRevision;
        GameRevision = gameRevision;
        RoomRevision = roomRevision;
        PayloadSha256 = payloadSha256;
        PayloadBytes = payloadBytes;
        UpdatedAtUtc = updatedAtUtc;
    }

    public Guid CampaignId { get; }

    public Guid RoomId { get; }

    public long CheckpointRevision { get; }

    public long GameRevision { get; }

    public long RoomRevision { get; }

    public string PayloadSha256 { get; }

    public int PayloadBytes { get; }

    public DateTimeOffset UpdatedAtUtc { get; }

    public override string ToString() =>
        $"SavedCheckpointReceipt(CampaignId={CampaignId:D}, RoomId={RoomId:D}, CheckpointRevision={CheckpointRevision}, GameRevision={GameRevision}, RoomRevision={RoomRevision}, Bytes={PayloadBytes})";
}

internal sealed class LoadedCampaignCheckpoint
{
    public LoadedCampaignCheckpoint(
        CheckpointEnvelope envelope,
        string payloadSha256,
        int payloadBytes)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadSha256);

        Envelope = envelope;
        PayloadSha256 = payloadSha256;
        PayloadBytes = payloadBytes;
    }

    public CheckpointEnvelope Envelope { get; }

    public string PayloadSha256 { get; }

    public int PayloadBytes { get; }

    public override string ToString() =>
        $"LoadedCampaignCheckpoint(CampaignId={Envelope.CampaignId:D}, CheckpointRevision={Envelope.CheckpointRevision}, Bytes={PayloadBytes})";
}

internal sealed class CampaignCheckpointMetadata
{
    public CampaignCheckpointMetadata(
        Guid campaignId,
        Guid roomId,
        int schemaVersion,
        long checkpointRevision,
        long gameRevision,
        long roomRevision,
        CheckpointScenarioRef? scenarioRef,
        DateTimeOffset createdAtUtc,
        DateTimeOffset updatedAtUtc,
        string payloadSha256,
        int payloadBytes)
    {
        CampaignId = campaignId;
        RoomId = roomId;
        SchemaVersion = schemaVersion;
        CheckpointRevision = checkpointRevision;
        GameRevision = gameRevision;
        RoomRevision = roomRevision;
        ScenarioRef = scenarioRef;
        CreatedAtUtc = createdAtUtc;
        UpdatedAtUtc = updatedAtUtc;
        PayloadSha256 = payloadSha256;
        PayloadBytes = payloadBytes;
    }

    public Guid CampaignId { get; }

    public Guid RoomId { get; }

    public int SchemaVersion { get; }

    public long CheckpointRevision { get; }

    public long GameRevision { get; }

    public long RoomRevision { get; }

    public CheckpointScenarioRef? ScenarioRef { get; }

    public DateTimeOffset CreatedAtUtc { get; }

    public DateTimeOffset UpdatedAtUtc { get; }

    public string PayloadSha256 { get; }

    public int PayloadBytes { get; }

    public override string ToString() =>
        $"CampaignCheckpointMetadata(CampaignId={CampaignId:D}, CheckpointRevision={CheckpointRevision}, GameRevision={GameRevision}, RoomRevision={RoomRevision}, Bytes={PayloadBytes})";
}
