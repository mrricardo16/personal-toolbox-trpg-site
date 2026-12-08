using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Trpg.Multiplayer.Api.Persistence;

/// <summary>
/// Shared provider-agnostic schema constants, entity mapping, integrity verification,
/// and sanitized failure logging used by both SQLite and PostgreSQL checkpoint repositories.
/// </summary>
internal static class CampaignCheckpointStorageSupport
{
    public const string SchemaMetadataTable = "persistence_schema_metadata";
    public const string CampaignCheckpointsTable = "campaign_checkpoints";
    public const string CampaignCheckpointRevisionsTable = "campaign_checkpoint_revisions";

    public static readonly string[] RequiredTables =
    [
        SchemaMetadataTable,
        CampaignCheckpointsTable,
        CampaignCheckpointRevisionsTable
    ];

    public static readonly IReadOnlyDictionary<string, string[]> RequiredColumns =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [SchemaMetadataTable] =
            [
                "id",
                "schema_version",
                "initialized_at_utc"
            ],
            [CampaignCheckpointsTable] =
            [
                "campaign_id",
                "room_id",
                "schema_version",
                "checkpoint_revision",
                "game_revision",
                "room_revision",
                "scenario_id",
                "scenario_version",
                "scenario_sha256",
                "created_at_utc",
                "updated_at_utc",
                "payload_utf8",
                "payload_sha256",
                "payload_bytes"
            ],
            [CampaignCheckpointRevisionsTable] =
            [
                "campaign_id",
                "checkpoint_revision",
                "room_id",
                "schema_version",
                "game_revision",
                "room_revision",
                "created_at_utc",
                "updated_at_utc",
                "payload_utf8",
                "payload_sha256",
                "payload_bytes"
            ]
        };

    public static CheckpointOperationResult<EncodedCheckpointPayload> ValidateAndEncodeSave(
        CheckpointEnvelope? envelope,
        long expectedCheckpointRevision)
    {
        if (envelope is null || expectedCheckpointRevision < 0)
        {
            return CheckpointOperationResult<EncodedCheckpointPayload>.Failure(CheckpointErrorCode.InvalidRequest);
        }

        var encodedResult = CheckpointCodec.Encode(envelope);
        if (!encodedResult.IsSuccess)
        {
            return CheckpointOperationResult<EncodedCheckpointPayload>.Failure(encodedResult.Error!.Value);
        }

        long expectedNextRevision;
        try
        {
            expectedNextRevision = checked(expectedCheckpointRevision + 1);
        }
        catch (OverflowException)
        {
            return CheckpointOperationResult<EncodedCheckpointPayload>.Failure(CheckpointErrorCode.InvalidRequest);
        }

        if (envelope.CheckpointRevision != expectedNextRevision)
        {
            return CheckpointOperationResult<EncodedCheckpointPayload>.Failure(CheckpointErrorCode.InvalidRequest);
        }

        return encodedResult;
    }

    public static CampaignCheckpointEntity CreateLatestEntity(
        CheckpointEnvelope envelope,
        EncodedCheckpointPayload encoded,
        string campaignIdKey,
        string roomIdKey,
        string createdAtText,
        string updatedAtText) =>
        new()
        {
            CampaignId = campaignIdKey,
            RoomId = roomIdKey,
            SchemaVersion = envelope.SchemaVersion,
            CheckpointRevision = envelope.CheckpointRevision,
            GameRevision = envelope.GameRevision,
            RoomRevision = envelope.RoomRevision,
            ScenarioId = envelope.ScenarioRef?.ScenarioId,
            ScenarioVersion = envelope.ScenarioRef?.Version,
            ScenarioSha256 = envelope.ScenarioRef?.ContentSha256,
            CreatedAtUtc = createdAtText,
            UpdatedAtUtc = updatedAtText,
            PayloadUtf8 = encoded.ToByteArray(),
            PayloadSha256 = encoded.PayloadSha256,
            PayloadBytes = encoded.PayloadBytes
        };

    public static void ApplyLatestEntityUpdate(
        CampaignCheckpointEntity existing,
        CheckpointEnvelope envelope,
        EncodedCheckpointPayload encoded,
        string roomIdKey,
        string createdAtText,
        string updatedAtText)
    {
        existing.RoomId = roomIdKey;
        existing.SchemaVersion = envelope.SchemaVersion;
        existing.CheckpointRevision = envelope.CheckpointRevision;
        existing.GameRevision = envelope.GameRevision;
        existing.RoomRevision = envelope.RoomRevision;
        existing.ScenarioId = envelope.ScenarioRef?.ScenarioId;
        existing.ScenarioVersion = envelope.ScenarioRef?.Version;
        existing.ScenarioSha256 = envelope.ScenarioRef?.ContentSha256;
        existing.CreatedAtUtc = createdAtText;
        existing.UpdatedAtUtc = updatedAtText;
        existing.PayloadUtf8 = encoded.ToByteArray();
        existing.PayloadSha256 = encoded.PayloadSha256;
        existing.PayloadBytes = encoded.PayloadBytes;
    }

    public static CampaignCheckpointRevisionEntity CreateRevisionEntity(
        CheckpointEnvelope envelope,
        EncodedCheckpointPayload encoded,
        string campaignIdKey,
        string roomIdKey,
        string createdAtText,
        string updatedAtText) =>
        new()
        {
            CampaignId = campaignIdKey,
            CheckpointRevision = envelope.CheckpointRevision,
            RoomId = roomIdKey,
            SchemaVersion = envelope.SchemaVersion,
            GameRevision = envelope.GameRevision,
            RoomRevision = envelope.RoomRevision,
            CreatedAtUtc = createdAtText,
            UpdatedAtUtc = updatedAtText,
            PayloadUtf8 = encoded.ToByteArray(),
            PayloadSha256 = encoded.PayloadSha256,
            PayloadBytes = encoded.PayloadBytes
        };

    public static SavedCheckpointReceipt CreateSavedReceipt(
        CheckpointEnvelope envelope,
        EncodedCheckpointPayload encoded) =>
        new(
            envelope.CampaignId,
            envelope.RoomId,
            envelope.CheckpointRevision,
            envelope.GameRevision,
            envelope.RoomRevision,
            encoded.PayloadSha256,
            encoded.PayloadBytes,
            envelope.UpdatedAtUtc);

    public static CheckpointErrorCode? VerifyStoredRowIntegrityQuick(CampaignCheckpointEntity row)
    {
        if (row.PayloadUtf8 is null
            || row.PayloadUtf8.Length == 0
            || row.PayloadBytes != row.PayloadUtf8.Length
            || row.PayloadUtf8.Length > CheckpointProtocol.MaxPayloadBytes
            || !CheckpointValidator.IsLowercaseHexSha256(row.PayloadSha256))
        {
            return CheckpointErrorCode.DataCorrupted;
        }

        var actualSha = CheckpointCodec.ComputeSha256Hex(row.PayloadUtf8);
        if (!FixedTimeEqualsSha(actualSha, row.PayloadSha256))
        {
            return CheckpointErrorCode.DataCorrupted;
        }

        if (row.SchemaVersion != CheckpointProtocol.EnvelopeSchemaVersion)
        {
            return CheckpointErrorCode.UnsupportedSchemaVersion;
        }

        return null;
    }

    public static CheckpointOperationResult<LoadedCampaignCheckpoint> VerifyAndMaterializeLatestRow(
        CampaignCheckpointEntity row,
        Guid expectedCampaignId)
    {
        if (row.PayloadUtf8 is null
            || row.PayloadUtf8.Length == 0
            || row.PayloadBytes != row.PayloadUtf8.Length)
        {
            return CheckpointOperationResult<LoadedCampaignCheckpoint>.Failure(CheckpointErrorCode.DataCorrupted);
        }

        var decoded = CheckpointCodec.DecodeAndVerify(row.PayloadUtf8, row.PayloadSha256);
        if (!decoded.IsSuccess)
        {
            return CheckpointOperationResult<LoadedCampaignCheckpoint>.Failure(decoded.Error!.Value);
        }

        var envelope = decoded.Value!;
        if (!string.Equals(row.CampaignId, expectedCampaignId.ToString("D"), StringComparison.Ordinal)
            || envelope.CampaignId != expectedCampaignId
            || !string.Equals(row.RoomId, envelope.RoomId.ToString("D"), StringComparison.Ordinal)
            || row.SchemaVersion != envelope.SchemaVersion
            || row.CheckpointRevision != envelope.CheckpointRevision
            || row.GameRevision != envelope.GameRevision
            || row.RoomRevision != envelope.RoomRevision
            || !string.Equals(row.CreatedAtUtc, FormatUtc(envelope.CreatedAtUtc), StringComparison.Ordinal)
            || !string.Equals(row.UpdatedAtUtc, FormatUtc(envelope.UpdatedAtUtc), StringComparison.Ordinal)
            || !ScenarioMetadataMatches(row.ScenarioId, row.ScenarioVersion, row.ScenarioSha256, envelope.ScenarioRef))
        {
            return CheckpointOperationResult<LoadedCampaignCheckpoint>.Failure(CheckpointErrorCode.DataCorrupted);
        }

        return CheckpointOperationResult<LoadedCampaignCheckpoint>.Success(
            new LoadedCampaignCheckpoint(envelope, row.PayloadSha256, row.PayloadBytes));
    }

    public static CheckpointOperationResult<LoadedCampaignCheckpoint> VerifyAndMaterializeRevisionRow(
        CampaignCheckpointRevisionEntity row,
        Guid expectedCampaignId,
        long expectedRevision)
    {
        if (row.PayloadUtf8 is null
            || row.PayloadUtf8.Length == 0
            || row.PayloadBytes != row.PayloadUtf8.Length)
        {
            return CheckpointOperationResult<LoadedCampaignCheckpoint>.Failure(CheckpointErrorCode.DataCorrupted);
        }

        var decoded = CheckpointCodec.DecodeAndVerify(row.PayloadUtf8, row.PayloadSha256);
        if (!decoded.IsSuccess)
        {
            return CheckpointOperationResult<LoadedCampaignCheckpoint>.Failure(decoded.Error!.Value);
        }

        var envelope = decoded.Value!;
        if (!string.Equals(row.CampaignId, expectedCampaignId.ToString("D"), StringComparison.Ordinal)
            || envelope.CampaignId != expectedCampaignId
            || row.CheckpointRevision != expectedRevision
            || envelope.CheckpointRevision != expectedRevision
            || !string.Equals(row.RoomId, envelope.RoomId.ToString("D"), StringComparison.Ordinal)
            || row.SchemaVersion != envelope.SchemaVersion
            || row.GameRevision != envelope.GameRevision
            || row.RoomRevision != envelope.RoomRevision
            || !string.Equals(row.CreatedAtUtc, FormatUtc(envelope.CreatedAtUtc), StringComparison.Ordinal)
            || !string.Equals(row.UpdatedAtUtc, FormatUtc(envelope.UpdatedAtUtc), StringComparison.Ordinal))
        {
            return CheckpointOperationResult<LoadedCampaignCheckpoint>.Failure(CheckpointErrorCode.DataCorrupted);
        }

        return CheckpointOperationResult<LoadedCampaignCheckpoint>.Success(
            new LoadedCampaignCheckpoint(envelope, row.PayloadSha256, row.PayloadBytes));
    }

    public static bool TryParseMetadataRow(
        CampaignMetadataRow row,
        out CampaignCheckpointMetadata? metadata)
    {
        metadata = null;
        if (!TryParseCanonicalGuid(row.CampaignId, out var campaignId)
            || !TryParseCanonicalGuid(row.RoomId, out var roomId)
            || campaignId == Guid.Empty
            || roomId == Guid.Empty
            || campaignId == roomId
            || row.CheckpointRevision <= 0
            || row.GameRevision <= 0
            || row.RoomRevision <= 0
            || row.PayloadBytes is <= 0 or > CheckpointProtocol.MaxPayloadBytes
            || !CheckpointValidator.IsLowercaseHexSha256(row.PayloadSha256)
            || !TryParseUtc(row.CreatedAtUtc, out var createdAtUtc)
            || !TryParseUtc(row.UpdatedAtUtc, out var updatedAtUtc)
            || updatedAtUtc < createdAtUtc)
        {
            return false;
        }

        CheckpointScenarioRef? scenarioRef = null;
        var hasAnyScenario = row.ScenarioId is not null || row.ScenarioVersion.HasValue || row.ScenarioSha256 is not null;
        if (hasAnyScenario)
        {
            if (row.ScenarioId is null || !row.ScenarioVersion.HasValue || row.ScenarioSha256 is null)
            {
                return false;
            }

            var candidate = new CheckpointScenarioRef(row.ScenarioId, row.ScenarioVersion.Value, row.ScenarioSha256);
            if (!CheckpointValidator.IsValidScenarioRef(candidate))
            {
                return false;
            }

            scenarioRef = candidate;
        }

        metadata = new CampaignCheckpointMetadata(
            campaignId,
            roomId,
            row.SchemaVersion,
            row.CheckpointRevision,
            row.GameRevision,
            row.RoomRevision,
            scenarioRef,
            createdAtUtc,
            updatedAtUtc,
            row.PayloadSha256,
            row.PayloadBytes);
        return true;
    }

    public static string FormatUtc(DateTimeOffset timestamp) =>
        timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    public static async Task TryRollbackAsync(DbTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }
        catch (Exception)
        {
            // Rollback failure must never mask the primary fixed error or leak raw storage details.
        }
    }

    public static CheckpointOperationResult<T> Fail<T>(
        ILogger? logger,
        CheckpointErrorCode error,
        long? currentCheckpointRevision = null,
        Guid? campaignId = null)
    {
        // Log only fixed safe codes and structural IDs; never log payloads, secrets, paths, connection strings, or exception text.
        if (logger is not null)
        {
            var wireCode = CheckpointErrorCodes.ToWireCode(error);
            if (campaignId.HasValue && campaignId.Value != Guid.Empty)
            {
                logger.LogWarning(
                    "Campaign persistence operation failed with code {ErrorCode} for campaign {CampaignId}.",
                    wireCode,
                    campaignId.Value);
            }
            else
            {
                logger.LogWarning(
                    "Campaign persistence operation failed with code {ErrorCode}.",
                    wireCode);
            }
        }

        return CheckpointOperationResult<T>.Failure(error, currentCheckpointRevision);
    }

    private static bool ScenarioMetadataMatches(
        string? scenarioId,
        int? scenarioVersion,
        string? scenarioSha256,
        CheckpointScenarioRef? scenarioRef)
    {
        if (scenarioRef is null)
        {
            return scenarioId is null && !scenarioVersion.HasValue && scenarioSha256 is null;
        }

        return string.Equals(scenarioId, scenarioRef.ScenarioId, StringComparison.Ordinal)
            && scenarioVersion == scenarioRef.Version
            && string.Equals(scenarioSha256, scenarioRef.ContentSha256, StringComparison.Ordinal);
    }

    private static bool TryParseCanonicalGuid(string? text, out Guid value)
    {
        value = Guid.Empty;
        return !string.IsNullOrEmpty(text)
            && Guid.TryParseExact(text, "D", out value)
            && string.Equals(text, value.ToString("D"), StringComparison.Ordinal);
    }

    private static bool TryParseUtc(string? text, out DateTimeOffset value)
    {
        value = default;
        return !string.IsNullOrEmpty(text)
            && DateTimeOffset.TryParseExact(
                text,
                "O",
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out value)
            && value.Offset == TimeSpan.Zero;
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

    internal sealed record CampaignMetadataRow(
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
        int PayloadBytes);
}
