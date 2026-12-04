using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Rooms;

namespace Trpg.Multiplayer.Api.Persistence;

/// <summary>
/// Strict bounded canonical UTF-8 JSON codec for <see cref="CheckpointEnvelope"/>.
/// Uses explicit <see cref="Utf8JsonWriter"/> and <see cref="Utf8JsonReader"/> without generic object graph serialization.
/// </summary>
internal static class CheckpointCodec
{
    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private static readonly JsonReaderOptions StrictReaderOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = CheckpointProtocol.MaxJsonDepth
    };

    private static readonly JsonWriterOptions CanonicalWriterOptions = new()
    {
        Indented = false,
        SkipValidation = false
    };

    public static string ComputeSha256Hex(ReadOnlySpan<byte> payloadUtf8)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(payloadUtf8, hash);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static CheckpointOperationResult<EncodedCheckpointPayload> Encode(CheckpointEnvelope? envelope)
    {
        var validationError = CheckpointValidator.Validate(envelope);
        if (validationError is not null)
        {
            return CheckpointOperationResult<EncodedCheckpointPayload>.Failure(validationError.Value);
        }

        var buffer = new ArrayBufferWriter<byte>(4096);
        using (var writer = new Utf8JsonWriter(buffer, CanonicalWriterOptions))
        {
            WriteEnvelope(writer, envelope!);
            writer.Flush();
        }

        var written = buffer.WrittenSpan;
        if (written.Length == 0)
        {
            return CheckpointOperationResult<EncodedCheckpointPayload>.Failure(CheckpointErrorCode.InvalidPayload);
        }

        if (written.Length > CheckpointProtocol.MaxPayloadBytes)
        {
            return CheckpointOperationResult<EncodedCheckpointPayload>.Failure(CheckpointErrorCode.PayloadTooLarge);
        }

        var sha256 = ComputeSha256Hex(written);
        return CheckpointOperationResult<EncodedCheckpointPayload>.Success(
            new EncodedCheckpointPayload(written.ToArray(), sha256));
    }

    public static CheckpointOperationResult<CheckpointEnvelope> Decode(ReadOnlySpan<byte> payloadUtf8)
    {
        if (payloadUtf8.Length == 0)
        {
            return CheckpointOperationResult<CheckpointEnvelope>.Failure(CheckpointErrorCode.InvalidPayload);
        }

        if (payloadUtf8.Length > CheckpointProtocol.MaxPayloadBytes)
        {
            return CheckpointOperationResult<CheckpointEnvelope>.Failure(CheckpointErrorCode.PayloadTooLarge);
        }

        try
        {
            _ = StrictUtf8.GetCharCount(payloadUtf8);
        }
        catch (DecoderFallbackException)
        {
            return CheckpointOperationResult<CheckpointEnvelope>.Failure(CheckpointErrorCode.DataCorrupted);
        }

        try
        {
            var envelope = ParseEnvelope(payloadUtf8);
            var validationError = CheckpointValidator.Validate(envelope);
            if (validationError is not null)
            {
                return CheckpointOperationResult<CheckpointEnvelope>.Failure(validationError.Value);
            }

            return CheckpointOperationResult<CheckpointEnvelope>.Success(envelope);
        }
        catch (CodecParseException ex)
        {
            return CheckpointOperationResult<CheckpointEnvelope>.Failure(ex.ErrorCode);
        }
        catch (JsonException)
        {
            return CheckpointOperationResult<CheckpointEnvelope>.Failure(CheckpointErrorCode.InvalidPayload);
        }
    }

    public static CheckpointOperationResult<CheckpointEnvelope> DecodeAndVerify(
        ReadOnlySpan<byte> payloadUtf8,
        string? expectedSha256)
    {
        if (payloadUtf8.Length == 0 || !CheckpointValidator.IsLowercaseHexSha256(expectedSha256))
        {
            return CheckpointOperationResult<CheckpointEnvelope>.Failure(CheckpointErrorCode.DataCorrupted);
        }

        if (payloadUtf8.Length > CheckpointProtocol.MaxPayloadBytes)
        {
            return CheckpointOperationResult<CheckpointEnvelope>.Failure(CheckpointErrorCode.PayloadTooLarge);
        }

        var actualSha256 = ComputeSha256Hex(payloadUtf8);
        if (!FixedTimeEqualsAscii(actualSha256, expectedSha256!))
        {
            return CheckpointOperationResult<CheckpointEnvelope>.Failure(CheckpointErrorCode.DataCorrupted);
        }

        var decoded = Decode(payloadUtf8);
        if (!decoded.IsSuccess)
        {
            return decoded.Error is CheckpointErrorCode.UnsupportedSchemaVersion
                or CheckpointErrorCode.UnsupportedCombatState
                or CheckpointErrorCode.UnsupportedRuntimeState
                or CheckpointErrorCode.PayloadTooLarge
                ? decoded
                : CheckpointOperationResult<CheckpointEnvelope>.Failure(CheckpointErrorCode.DataCorrupted);
        }

        return decoded;
    }

    private static bool FixedTimeEqualsAscii(string left, string right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        Span<byte> leftBytes = stackalloc byte[CheckpointProtocol.Sha256HexLength];
        Span<byte> rightBytes = stackalloc byte[CheckpointProtocol.Sha256HexLength];
        Encoding.ASCII.GetBytes(left, leftBytes);
        Encoding.ASCII.GetBytes(right, rightBytes);
        return CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    // -------------------------------------------------------------------------
    // Canonical Writer
    // -------------------------------------------------------------------------

    private static void WriteEnvelope(Utf8JsonWriter writer, CheckpointEnvelope envelope)
    {
        writer.WriteStartObject();
        writer.WriteNumber("schemaVersion", envelope.SchemaVersion);
        writer.WriteString("campaignId", envelope.CampaignId.ToString("D"));
        writer.WriteString("roomId", envelope.RoomId.ToString("D"));
        writer.WriteNumber("checkpointRevision", envelope.CheckpointRevision);
        writer.WriteNumber("gameRevision", envelope.GameRevision);
        writer.WriteNumber("roomRevision", envelope.RoomRevision);
        writer.WriteString("createdAtUtc", FormatUtc(envelope.CreatedAtUtc));
        writer.WriteString("updatedAtUtc", FormatUtc(envelope.UpdatedAtUtc));

        writer.WritePropertyName("scenarioRef");
        if (envelope.ScenarioRef is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            WriteScenarioRef(writer, envelope.ScenarioRef);
        }

        writer.WritePropertyName("roomMembership");
        WriteRoomMembership(writer, envelope.RoomMembership);

        writer.WritePropertyName("canonicalGame");
        WriteCanonicalGame(writer, envelope.CanonicalGame);

        writer.WritePropertyName("characterSheets");
        WriteCharacterSheets(writer, envelope.CharacterSheets);

        writer.WritePropertyName("scenarioProgress");
        WriteScenarioProgress(writer, envelope.ScenarioProgress);

        writer.WritePropertyName("privateKnowledge");
        WritePrivateKnowledge(writer, envelope.PrivateKnowledge);

        writer.WritePropertyName("publicNarration");
        WritePublicNarration(writer, envelope.PublicNarration);

        if (envelope.ScenarioRuntime is { } runtime)
        {
            writer.WritePropertyName("scenarioRuntime");
            runtime.Write(writer);
        }

        writer.WriteEndObject();
    }

    private static void WriteScenarioRef(Utf8JsonWriter writer, CheckpointScenarioRef scenarioRef)
    {
        writer.WriteStartObject();
        writer.WriteString("scenarioId", scenarioRef.ScenarioId);
        writer.WriteNumber("version", scenarioRef.Version);
        writer.WriteString("contentSha256", scenarioRef.ContentSha256);
        writer.WriteEndObject();
    }

    private static void WriteRoomMembership(Utf8JsonWriter writer, RoomMembershipCheckpointSection section)
    {
        writer.WriteStartObject();
        writer.WriteNumber("sectionVersion", section.SectionVersion);
        writer.WriteString("roomId", section.RoomId.ToString("D"));
        writer.WriteString("hostPlayerId", section.HostPlayerId.ToString("D"));
        writer.WriteNumber("maxPlayers", section.MaxPlayers);
        writer.WriteString("status", section.Status.ToString());
        writer.WriteNumber("roomRevision", section.RoomRevision);
        writer.WriteString("createdAtUtc", FormatUtc(section.CreatedAtUtc));

        writer.WriteStartArray("players");
        for (var i = 0; i < section.Players.Count; i++)
        {
            var player = section.Players[i];
            writer.WriteStartObject();
            writer.WriteString("playerId", player.PlayerId.ToString("D"));
            writer.WriteString("nickname", player.Nickname);
            writer.WriteBoolean("isHost", player.IsHost);
            writer.WriteBoolean("isReady", player.IsReady);
            if (player.RecoveryVerifier is { } verifier)
            {
                writer.WriteString("recoveryVerifier", verifier);
            }
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        writer.WritePropertyName("aiConfiguration");
        if (section.AiConfiguration is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            writer.WriteStartObject();
            writer.WriteString("provider", section.AiConfiguration.Provider);
            writer.WriteString("endpoint", section.AiConfiguration.Endpoint);
            writer.WriteString("model", section.AiConfiguration.Model);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }

    private static void WriteCanonicalGame(Utf8JsonWriter writer, CanonicalGameCheckpointSection section)
    {
        writer.WriteStartObject();
        writer.WriteNumber("sectionVersion", section.SectionVersion);
        writer.WriteString("roomId", section.RoomId.ToString("D"));
        writer.WriteNumber("gameRevision", section.GameRevision);
        writer.WriteString("status", section.Status.ToString());
        writer.WriteString("createdAtUtc", FormatUtc(section.CreatedAtUtc));
        writer.WriteString("combatStateKind", section.CombatStateKind);

        writer.WriteStartArray("characters");
        for (var i = 0; i < section.Characters.Count; i++)
        {
            var character = section.Characters[i];
            writer.WriteStartObject();
            writer.WriteString("characterId", character.CharacterId.ToString("D"));
            writer.WriteString("ownerPlayerId", character.OwnerPlayerId.ToString("D"));
            writer.WriteString("name", character.Name);

            writer.WritePropertyName("checkValues");
            WriteSortedIntMap(writer, character.CheckValues);

            writer.WritePropertyName("health");
            WriteHealth(writer, character.Health);

            writer.WritePropertyName("combatLoadout");
            WriteCombatLoadout(writer, character.CombatLoadout);

            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        writer.WritePropertyName("lastCheck");
        if (section.LastCheck is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            WriteGameCheck(writer, section.LastCheck);
        }

        writer.WriteEndObject();
    }

    private static void WriteHealth(Utf8JsonWriter writer, CharacterHealthCheckpointRecord health)
    {
        writer.WriteStartObject();
        writer.WriteNumber("currentHp", health.CurrentHp);
        writer.WriteNumber("maxHp", health.MaxHp);
        writer.WriteNumber("con", health.Con);
        writer.WriteBoolean("majorWound", health.MajorWound);
        writer.WriteBoolean("unconscious", health.Unconscious);

        writer.WritePropertyName("dyingEpisode");
        if (health.DyingEpisode is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            var ep = health.DyingEpisode;
            writer.WriteStartObject();
            WriteNullableString(writer, "sourceEventKey", ep.SourceEventKey);
            writer.WriteStartArray("checks");
            for (var i = 0; i < ep.Checks.Count; i++)
            {
                var check = ep.Checks[i];
                writer.WriteStartObject();
                writer.WriteNumber("ordinal", check.Ordinal);
                writer.WriteNumber("roll", check.Roll);
                writer.WriteNumber("target", check.Target);
                writer.WriteBoolean("success", check.Success);
                WriteNullableString(writer, "sourceId", check.SourceId);
                WriteNullableUtc(writer, "occurredAtUtc", check.OccurredAtUtc);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteNumber("nextRoundOrdinal", ep.NextRoundOrdinal);
            writer.WriteBoolean("roundChecksManaged", ep.RoundChecksManaged);
            writer.WriteEndObject();
        }

        writer.WritePropertyName("stabilized");
        if (health.Stabilized is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            var stab = health.Stabilized;
            writer.WriteStartObject();
            WriteNullableString(writer, "sourceId", stab.SourceId);
            writer.WriteString("reason", stab.Reason);
            WriteNullableInt(writer, "firstAidTarget", stab.FirstAidTarget);
            WriteNullableInt(writer, "firstAidRoll", stab.FirstAidRoll);
            WriteNullableUtc(writer, "occurredAtUtc", stab.OccurredAtUtc);
            writer.WriteEndObject();
        }

        writer.WritePropertyName("deadCondition");
        if (health.DeadCondition is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            var dead = health.DeadCondition;
            writer.WriteStartObject();
            WriteNullableString(writer, "sourceEventKey", dead.SourceEventKey);
            writer.WriteString("reason", dead.Reason);
            WriteNullableUtc(writer, "occurredAtUtc", dead.OccurredAtUtc);
            writer.WriteEndObject();
        }

        writer.WriteStartArray("treatmentHistory");
        for (var i = 0; i < health.TreatmentHistory.Count; i++)
        {
            var t = health.TreatmentHistory[i];
            writer.WriteStartObject();
            WriteNullableString(writer, "sourceId", t.SourceId);
            writer.WriteNumber("target", t.Target);
            writer.WriteNumber("roll", t.Roll);
            writer.WriteBoolean("success", t.Success);
            writer.WriteBoolean("withinHour", t.WithinHour);
            writer.WriteNumber("hpBefore", t.HpBefore);
            writer.WriteNumber("hpAfter", t.HpAfter);
            writer.WriteNumber("healedHp", t.HealedHp);
            writer.WriteBoolean("wasDying", t.WasDying);
            writer.WriteBoolean("wasUnconscious", t.WasUnconscious);
            writer.WriteBoolean("stabilizedDying", t.StabilizedDying);
            writer.WriteBoolean("rousedUnconscious", t.RousedUnconscious);
            WriteNullableUtc(writer, "occurredAtUtc", t.OccurredAtUtc);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        writer.WriteStartArray("damageHistory");
        for (var i = 0; i < health.DamageHistory.Count; i++)
        {
            WriteDamageEvent(writer, health.DamageHistory[i]);
        }

        writer.WriteEndArray();

        writer.WritePropertyName("lastDamageEvent");
        if (health.LastDamageEvent is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            WriteDamageEvent(writer, health.LastDamageEvent);
        }

        writer.WriteEndObject();
    }

    private static void WriteDamageEvent(Utf8JsonWriter writer, HpDamageEventCheckpointRecord ev)
    {
        writer.WriteStartObject();
        writer.WriteString("eventKey", ev.EventKey);
        writer.WriteNumber("damage", ev.Damage);
        writer.WriteBoolean("majorWound", ev.MajorWound);
        writer.WriteBoolean("instantDeath", ev.InstantDeath);
        writer.WritePropertyName("conCheck");
        if (ev.ConCheck is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            writer.WriteStartObject();
            writer.WriteNumber("roll", ev.ConCheck.Roll);
            writer.WriteNumber("target", ev.ConCheck.Target);
            writer.WriteBoolean("success", ev.ConCheck.Success);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }

    private static void WriteCombatLoadout(Utf8JsonWriter writer, CharacterCombatLoadoutCheckpointRecord loadout)
    {
        writer.WriteStartObject();
        writer.WriteString("weaponId", loadout.WeaponId);
        writer.WriteString("weaponLabel", loadout.WeaponLabel);
        writer.WriteString("damageExpression", loadout.DamageExpression);
        writer.WriteBoolean("addsDamageBonus", loadout.AddsDamageBonus);
        writer.WriteString("weaponMode", loadout.WeaponMode);
        writer.WriteNumber("fixedArmor", loadout.FixedArmor);
        writer.WriteEndObject();
    }

    private static void WriteGameCheck(Utf8JsonWriter writer, GameCheckCheckpointRecord check)
    {
        writer.WriteStartObject();
        writer.WriteString("checkId", check.CheckId.ToString("D"));
        writer.WriteString("playerId", check.PlayerId.ToString("D"));
        writer.WriteString("characterId", check.CharacterId.ToString("D"));
        writer.WriteString("checkKey", check.CheckKey);
        writer.WriteNumber("target", check.Target);
        writer.WriteNumber("roll", check.Roll);
        writer.WriteString("successLevel", check.SuccessLevel);
        writer.WriteBoolean("passed", check.Passed);
        writer.WriteNumber("gameRevision", check.GameRevision);
        writer.WriteString("createdAtUtc", FormatUtc(check.CreatedAtUtc));
        writer.WriteEndObject();
    }

    private static void WriteCharacterSheets(Utf8JsonWriter writer, CharacterSheetsCheckpointSection section)
    {
        writer.WriteStartObject();
        writer.WriteNumber("sectionVersion", section.SectionVersion);
        writer.WriteStartArray("sheets");
        for (var i = 0; i < section.Sheets.Count; i++)
        {
            var sheet = section.Sheets[i];
            writer.WriteStartObject();
            writer.WriteNumber("sheetSchemaVersion", sheet.SheetSchemaVersion);
            writer.WriteString("system", sheet.System);
            writer.WriteString("characterId", sheet.CharacterId.ToString("D"));
            writer.WriteString("ownerPlayerId", sheet.OwnerPlayerId.ToString("D"));

            writer.WritePropertyName("profile");
            writer.WriteStartObject();
            writer.WriteString("name", sheet.Profile.Name);
            writer.WriteNumber("age", sheet.Profile.Age);
            writer.WriteString("background", sheet.Profile.Background);
            writer.WriteEndObject();

            writer.WriteString("creationMethod", sheet.CreationMethod);

            writer.WritePropertyName("attributes");
            writer.WriteStartObject();
            writer.WriteNumber("str", sheet.Attributes.Str);
            writer.WriteNumber("con", sheet.Attributes.Con);
            writer.WriteNumber("siz", sheet.Attributes.Siz);
            writer.WriteNumber("dex", sheet.Attributes.Dex);
            writer.WriteNumber("app", sheet.Attributes.App);
            writer.WriteNumber("int", sheet.Attributes.Int);
            writer.WriteNumber("pow", sheet.Attributes.Pow);
            writer.WriteNumber("edu", sheet.Attributes.Edu);
            writer.WriteEndObject();

            writer.WriteNumber("luck", sheet.Luck);
            writer.WriteNumber("initialHp", sheet.InitialHp);
            writer.WriteNumber("initialSan", sheet.InitialSan);
            writer.WriteString("occupationId", sheet.OccupationId);
            writer.WriteString("occupationFormulaId", sheet.OccupationFormulaId);

            writer.WriteStartArray("occupationChoices");
            for (var c = 0; c < sheet.OccupationChoices.Count; c++)
            {
                writer.WriteStringValue(sheet.OccupationChoices[c]);
            }

            writer.WriteEndArray();

            writer.WriteStartArray("allocations");
            for (var a = 0; a < sheet.Allocations.Count; a++)
            {
                var alloc = sheet.Allocations[a];
                writer.WriteStartObject();
                writer.WriteString("skillId", alloc.SkillId);
                writer.WriteNumber("occupationPoints", alloc.OccupationPoints);
                writer.WriteNumber("interestPoints", alloc.InterestPoints);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            writer.WritePropertyName("computedSkills");
            WriteSortedIntMap(writer, sheet.ComputedSkills);

            writer.WriteNumber("occupationPointsTotal", sheet.OccupationPointsTotal);
            writer.WriteNumber("interestPointsTotal", sheet.InterestPointsTotal);
            writer.WriteString("creationProvenance", sheet.CreationProvenance);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteScenarioProgress(Utf8JsonWriter writer, ScenarioProgressCheckpointSection section)
    {
        writer.WriteStartObject();
        writer.WriteNumber("sectionVersion", section.SectionVersion);
        writer.WriteString("currentSceneId", section.CurrentSceneId);

        writer.WriteStartArray("visitedSceneIds");
        for (var i = 0; i < section.VisitedSceneIds.Count; i++)
        {
            writer.WriteStringValue(section.VisitedSceneIds[i]);
        }

        writer.WriteEndArray();

        writer.WriteStartArray("completedSceneIds");
        for (var i = 0; i < section.CompletedSceneIds.Count; i++)
        {
            writer.WriteStringValue(section.CompletedSceneIds[i]);
        }

        writer.WriteEndArray();

        writer.WritePropertyName("flags");
        WriteSortedStringMap(writer, section.Flags);

        writer.WriteNumber("tension", section.Tension);
        writer.WriteNumber("progress", section.Progress);
        WriteNullableString(writer, "endingId", section.EndingId);
        writer.WriteEndObject();
    }

    private static void WritePrivateKnowledge(Utf8JsonWriter writer, PrivateKnowledgeCheckpointSection section)
    {
        writer.WriteStartObject();
        writer.WriteNumber("sectionVersion", section.SectionVersion);

        writer.WriteStartArray("investigationAttempts");
        for (var i = 0; i < section.InvestigationAttempts.Count; i++)
        {
            var attempt = section.InvestigationAttempts[i];
            writer.WriteStartObject();
            writer.WriteString("playerId", attempt.PlayerId.ToString("D"));
            writer.WriteString("characterId", attempt.CharacterId.ToString("D"));
            writer.WriteString("actionId", attempt.ActionId);
            writer.WritePropertyName("check");
            WriteGameCheck(writer, attempt.Check);
            writer.WriteNumber("gameRevision", attempt.GameRevision);
            writer.WritePropertyName("discoveredClue");
            if (attempt.DiscoveredClue is null)
            {
                writer.WriteNullValue();
            }
            else
            {
                var clue = attempt.DiscoveredClue;
                writer.WriteStartObject();
                writer.WriteString("clueId", clue.ClueId);
                writer.WriteString("title", clue.Title);
                writer.WriteString("text", clue.Text);
                writer.WriteString("sourceCheckId", clue.SourceCheckId.ToString("D"));
                writer.WriteNumber("gameRevision", clue.GameRevision);
                writer.WriteString("discoveredAtUtc", FormatUtc(clue.DiscoveredAtUtc));
                writer.WriteEndObject();
            }

            writer.WriteString("createdAtUtc", FormatUtc(attempt.CreatedAtUtc));
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        writer.WriteStartArray("additionalOwnerClues");
        for (var i = 0; i < section.AdditionalOwnerClues.Count; i++)
        {
            var clue = section.AdditionalOwnerClues[i];
            writer.WriteStartObject();
            writer.WriteString("ownerPlayerId", clue.OwnerPlayerId.ToString("D"));
            writer.WriteString("characterId", clue.CharacterId.ToString("D"));
            writer.WriteString("sceneId", clue.SceneId);
            writer.WriteString("clueId", clue.ClueId);
            writer.WriteString("title", clue.Title);
            writer.WriteString("text", clue.Text);
            if (clue.SourceCheckId.HasValue)
            {
                writer.WriteString("sourceCheckId", clue.SourceCheckId.Value.ToString("D"));
            }
            else
            {
                writer.WriteNull("sourceCheckId");
            }

            writer.WriteNumber("gameRevision", clue.GameRevision);
            writer.WriteString("discoveredAtUtc", FormatUtc(clue.DiscoveredAtUtc));
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WritePublicNarration(Utf8JsonWriter writer, PublicNarrationCheckpointSection section)
    {
        writer.WriteStartObject();
        writer.WriteNumber("sectionVersion", section.SectionVersion);
        writer.WriteNumber("sequence", section.Sequence);

        writer.WriteStartArray("entries");
        for (var i = 0; i < section.Entries.Count; i++)
        {
            var entry = section.Entries[i];
            writer.WriteStartObject();
            writer.WriteNumber("sequence", entry.Sequence);
            writer.WriteString("requestId", entry.RequestId.ToString("D"));
            writer.WriteNumber("baseRevision", entry.BaseRevision);
            writer.WriteString("narrative", entry.Narrative);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteSortedIntMap(Utf8JsonWriter writer, IReadOnlyDictionary<string, int> map)
    {
        writer.WriteStartObject();
        var keys = map.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        for (var i = 0; i < keys.Length; i++)
        {
            var key = keys[i];
            writer.WriteNumber(key, map[key]);
        }

        writer.WriteEndObject();
    }

    private static void WriteSortedStringMap(Utf8JsonWriter writer, IReadOnlyDictionary<string, string> map)
    {
        writer.WriteStartObject();
        var keys = map.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        for (var i = 0; i < keys.Length; i++)
        {
            var key = keys[i];
            writer.WriteString(key, map[key]);
        }

        writer.WriteEndObject();
    }

    private static void WriteNullableString(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
        }
        else
        {
            writer.WriteString(name, value);
        }
    }

    private static void WriteNullableInt(Utf8JsonWriter writer, string name, int? value)
    {
        if (value.HasValue)
        {
            writer.WriteNumber(name, value.Value);
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    private static void WriteNullableUtc(Utf8JsonWriter writer, string name, DateTimeOffset? value)
    {
        if (value.HasValue)
        {
            writer.WriteString(name, FormatUtc(value.Value));
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    private static string FormatUtc(DateTimeOffset timestamp) =>
        timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    // -------------------------------------------------------------------------
    // Strict Schema-Directed Reader
    // -------------------------------------------------------------------------

    private static CheckpointEnvelope ParseEnvelope(ReadOnlySpan<byte> payloadUtf8)
    {
        var reader = new Utf8JsonReader(payloadUtf8, StrictReaderOptions);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        int? schemaVersion = null;
        Guid? campaignId = null;
        Guid? roomId = null;
        long? checkpointRevision = null;
        long? gameRevision = null;
        long? roomRevision = null;
        DateTimeOffset? createdAtUtc = null;
        DateTimeOffset? updatedAtUtc = null;
        var hasScenarioRef = false;
        ScenarioRuntimeCheckpointV1? scenarioRuntime = null;
        CheckpointScenarioRef? scenarioRef = null;
        RoomMembershipCheckpointSection? roomMembership = null;
        CanonicalGameCheckpointSection? canonicalGame = null;
        CharacterSheetsCheckpointSection? characterSheets = null;
        ScenarioProgressCheckpointSection? scenarioProgress = null;
        PrivateKnowledgeCheckpointSection? privateKnowledge = null;
        PublicNarrationCheckpointSection? publicNarration = null;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                break;
            }

            var prop = ReadUniquePropertyName(ref reader, seen);
            ReadNextOrThrow(ref reader);

            switch (prop)
            {
                case "schemaVersion":
                    schemaVersion = ReadInt32(ref reader);
                    if (schemaVersion != CheckpointProtocol.EnvelopeSchemaVersion)
                    {
                        throw new CodecParseException(CheckpointErrorCode.UnsupportedSchemaVersion);
                    }

                    break;
                case "campaignId":
                    campaignId = ReadCanonicalGuid(ref reader);
                    break;
                case "roomId":
                    roomId = ReadCanonicalGuid(ref reader);
                    break;
                case "checkpointRevision":
                    checkpointRevision = ReadInt64(ref reader);
                    break;
                case "gameRevision":
                    gameRevision = ReadInt64(ref reader);
                    break;
                case "roomRevision":
                    roomRevision = ReadInt64(ref reader);
                    break;
                case "createdAtUtc":
                    createdAtUtc = ReadUtcTimestamp(ref reader);
                    break;
                case "updatedAtUtc":
                    updatedAtUtc = ReadUtcTimestamp(ref reader);
                    break;
                case "scenarioRef":
                    hasScenarioRef = true;
                    scenarioRef = reader.TokenType == JsonTokenType.Null ? null : ReadScenarioRef(ref reader);
                    break;
                case "roomMembership":
                    roomMembership = ReadRoomMembership(ref reader);
                    break;
                case "scenarioRuntime":
                    scenarioRuntime = ScenarioRuntimeCheckpointV1.Read(ref reader);
                    break;
                case "canonicalGame":
                    canonicalGame = ReadCanonicalGame(ref reader);
                    break;
                case "characterSheets":
                    characterSheets = ReadCharacterSheets(ref reader);
                    break;
                case "scenarioProgress":
                    scenarioProgress = ReadScenarioProgress(ref reader);
                    break;
                case "privateKnowledge":
                    privateKnowledge = ReadPrivateKnowledge(ref reader);
                    break;
                case "publicNarration":
                    publicNarration = ReadPublicNarration(ref reader);
                    break;
                default:
                    throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }
        }

        if (reader.Read())
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        if (schemaVersion is null
            || campaignId is null
            || roomId is null
            || checkpointRevision is null
            || gameRevision is null
            || roomRevision is null
            || createdAtUtc is null
            || updatedAtUtc is null
            || !hasScenarioRef
            || roomMembership is null
            || canonicalGame is null
            || characterSheets is null
            || scenarioProgress is null
            || privateKnowledge is null
            || publicNarration is null)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return new CheckpointEnvelope(
            schemaVersion.Value,
            campaignId.Value,
            roomId.Value,
            checkpointRevision.Value,
            gameRevision.Value,
            roomRevision.Value,
            createdAtUtc.Value,
            updatedAtUtc.Value,
            scenarioRef,
            roomMembership,
            canonicalGame,
            characterSheets,
            scenarioProgress,
            privateKnowledge,
            publicNarration,
            scenarioRuntime);
    }

    private static CheckpointScenarioRef ReadScenarioRef(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartObject);
        string? scenarioId = null;
        int? version = null;
        string? contentSha256 = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = ReadUniquePropertyName(ref reader, seen);
            ReadNextOrThrow(ref reader);
            switch (prop)
            {
                case "scenarioId":
                    scenarioId = ReadRequiredString(ref reader);
                    break;
                case "version":
                    version = ReadInt32(ref reader);
                    break;
                case "contentSha256":
                    contentSha256 = ReadRequiredString(ref reader);
                    break;
                default:
                    throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }
        }

        if (scenarioId is null || version is null || contentSha256 is null)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return new CheckpointScenarioRef(scenarioId, version.Value, contentSha256);
    }

    private static RoomMembershipCheckpointSection ReadRoomMembership(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartObject);
        int? sectionVersion = null;
        Guid? roomId = null;
        Guid? hostPlayerId = null;
        int? maxPlayers = null;
        RoomStatus? status = null;
        long? roomRevision = null;
        DateTimeOffset? createdAtUtc = null;
        List<RoomMemberCheckpointRecord>? players = null;
        var hasAiConfig = false;
        RoomAiConfigurationCheckpointRecord? aiConfig = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = ReadUniquePropertyName(ref reader, seen);
            ReadNextOrThrow(ref reader);
            switch (prop)
            {
                case "sectionVersion":
                    sectionVersion = ReadInt32(ref reader);
                    if (sectionVersion != CheckpointProtocol.RoomMembershipSectionVersion)
                    {
                        throw new CodecParseException(CheckpointErrorCode.UnsupportedSchemaVersion);
                    }

                    break;
                case "roomId":
                    roomId = ReadCanonicalGuid(ref reader);
                    break;
                case "hostPlayerId":
                    hostPlayerId = ReadCanonicalGuid(ref reader);
                    break;
                case "maxPlayers":
                    maxPlayers = ReadInt32(ref reader);
                    break;
                case "status":
                    var statusText = ReadRequiredString(ref reader);
                    if (!Enum.TryParse<RoomStatus>(statusText, ignoreCase: false, out var parsedStatus)
                        || !Enum.IsDefined(parsedStatus))
                    {
                        throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
                    }

                    status = parsedStatus;
                    break;
                case "roomRevision":
                    roomRevision = ReadInt64(ref reader);
                    break;
                case "createdAtUtc":
                    createdAtUtc = ReadUtcTimestamp(ref reader);
                    break;
                case "players":
                    players = ReadRoomPlayers(ref reader);
                    break;
                case "aiConfiguration":
                    hasAiConfig = true;
                    aiConfig = reader.TokenType == JsonTokenType.Null ? null : ReadAiConfiguration(ref reader);
                    break;
                default:
                    throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }
        }

        if (sectionVersion is null
            || roomId is null
            || hostPlayerId is null
            || maxPlayers is null
            || status is null
            || roomRevision is null
            || createdAtUtc is null
            || players is null
            || !hasAiConfig)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return new RoomMembershipCheckpointSection(
            sectionVersion.Value,
            roomId.Value,
            hostPlayerId.Value,
            maxPlayers.Value,
            status.Value,
            roomRevision.Value,
            createdAtUtc.Value,
            players,
            aiConfig);
    }

    private static List<RoomMemberCheckpointRecord> ReadRoomPlayers(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartArray);
        var list = new List<RoomMemberCheckpointRecord>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (list.Count >= CheckpointProtocol.MaxPlayers)
            {
                throw new CodecParseException(CheckpointErrorCode.InvalidEnvelope);
            }

            ExpectToken(ref reader, JsonTokenType.StartObject);
            Guid? playerId = null;
            string? nickname = null;
            bool? isHost = null;
            bool? isReady = null;
            string? recoveryVerifier = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var prop = ReadUniquePropertyName(ref reader, seen);
                ReadNextOrThrow(ref reader);
                switch (prop)
                {
                    case "playerId":
                        playerId = ReadCanonicalGuid(ref reader);
                        break;
                    case "nickname":
                        nickname = ReadRequiredString(ref reader);
                        break;
                    case "isHost":
                        isHost = ReadBool(ref reader);
                        break;
                    case "isReady":
                        isReady = ReadBool(ref reader);
                        break;
                    case "recoveryVerifier":
                        recoveryVerifier = ReadRequiredString(ref reader);
                        break;
                    default:
                        throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
                }
            }

            if (playerId is null || nickname is null || isHost is null || isReady is null)
            {
                throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }

            list.Add(new RoomMemberCheckpointRecord(playerId.Value, nickname, isHost.Value, isReady.Value, recoveryVerifier));
        }

        return list;
    }

    private static RoomAiConfigurationCheckpointRecord ReadAiConfiguration(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartObject);
        string? provider = null;
        string? endpoint = null;
        string? model = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = ReadUniquePropertyName(ref reader, seen);
            ReadNextOrThrow(ref reader);
            switch (prop)
            {
                case "provider":
                    provider = ReadRequiredString(ref reader);
                    break;
                case "endpoint":
                    endpoint = ReadRequiredString(ref reader);
                    break;
                case "model":
                    model = ReadRequiredString(ref reader);
                    break;
                default:
                    throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }
        }

        if (provider is null || endpoint is null || model is null)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return new RoomAiConfigurationCheckpointRecord(provider, endpoint, model);
    }

    private static CanonicalGameCheckpointSection ReadCanonicalGame(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartObject);
        int? sectionVersion = null;
        Guid? roomId = null;
        long? gameRevision = null;
        MultiplayerGameStatus? status = null;
        DateTimeOffset? createdAtUtc = null;
        string? combatStateKind = null;
        List<CanonicalCharacterCheckpointRecord>? characters = null;
        var hasLastCheck = false;
        GameCheckCheckpointRecord? lastCheck = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = ReadUniquePropertyName(ref reader, seen);
            ReadNextOrThrow(ref reader);
            switch (prop)
            {
                case "sectionVersion":
                    sectionVersion = ReadInt32(ref reader);
                    if (sectionVersion != CheckpointProtocol.CanonicalGameSectionVersion)
                    {
                        throw new CodecParseException(CheckpointErrorCode.UnsupportedSchemaVersion);
                    }

                    break;
                case "roomId":
                    roomId = ReadCanonicalGuid(ref reader);
                    break;
                case "gameRevision":
                    gameRevision = ReadInt64(ref reader);
                    break;
                case "status":
                    var statusText = ReadRequiredString(ref reader);
                    if (!Enum.TryParse<MultiplayerGameStatus>(statusText, ignoreCase: false, out var parsedStatus)
                        || !Enum.IsDefined(parsedStatus))
                    {
                        throw new CodecParseException(CheckpointErrorCode.UnsupportedRuntimeState);
                    }

                    status = parsedStatus;
                    break;
                case "createdAtUtc":
                    createdAtUtc = ReadUtcTimestamp(ref reader);
                    break;
                case "combatStateKind":
                    combatStateKind = ReadRequiredString(ref reader);
                    if (!string.Equals(combatStateKind, CheckpointProtocol.CombatStateKindNone, StringComparison.Ordinal))
                    {
                        throw new CodecParseException(CheckpointErrorCode.UnsupportedCombatState);
                    }

                    break;
                case "characters":
                    characters = ReadCanonicalCharacters(ref reader);
                    break;
                case "lastCheck":
                    hasLastCheck = true;
                    lastCheck = reader.TokenType == JsonTokenType.Null ? null : ReadGameCheck(ref reader);
                    break;
                default:
                    throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }
        }

        if (sectionVersion is null
            || roomId is null
            || gameRevision is null
            || status is null
            || createdAtUtc is null
            || combatStateKind is null
            || characters is null
            || !hasLastCheck)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return new CanonicalGameCheckpointSection(
            sectionVersion.Value,
            roomId.Value,
            gameRevision.Value,
            status.Value,
            createdAtUtc.Value,
            characters,
            lastCheck,
            combatStateKind);
    }

    private static List<CanonicalCharacterCheckpointRecord> ReadCanonicalCharacters(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartArray);
        var list = new List<CanonicalCharacterCheckpointRecord>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (list.Count >= CheckpointProtocol.MaxCharacters)
            {
                throw new CodecParseException(CheckpointErrorCode.InvalidEnvelope);
            }

            ExpectToken(ref reader, JsonTokenType.StartObject);
            Guid? characterId = null;
            Guid? ownerPlayerId = null;
            string? name = null;
            Dictionary<string, int>? checkValues = null;
            CharacterHealthCheckpointRecord? health = null;
            CharacterCombatLoadoutCheckpointRecord? combatLoadout = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var prop = ReadUniquePropertyName(ref reader, seen);
                ReadNextOrThrow(ref reader);
                switch (prop)
                {
                    case "characterId":
                        characterId = ReadCanonicalGuid(ref reader);
                        break;
                    case "ownerPlayerId":
                        ownerPlayerId = ReadCanonicalGuid(ref reader);
                        break;
                    case "name":
                        name = ReadRequiredString(ref reader);
                        break;
                    case "checkValues":
                        checkValues = ReadIntMap(
                            ref reader,
                            CheckpointProtocol.MaxCheckValuesPerCharacter,
                            StringComparer.OrdinalIgnoreCase);
                        break;
                    case "health":
                        health = ReadHealth(ref reader);
                        break;
                    case "combatLoadout":
                        combatLoadout = ReadCombatLoadout(ref reader);
                        break;
                    default:
                        throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
                }
            }

            if (characterId is null
                || ownerPlayerId is null
                || name is null
                || checkValues is null
                || health is null
                || combatLoadout is null)
            {
                throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }

            list.Add(new CanonicalCharacterCheckpointRecord(
                characterId.Value,
                ownerPlayerId.Value,
                name,
                checkValues,
                health,
                combatLoadout));
        }

        return list;
    }

    private static CharacterHealthCheckpointRecord ReadHealth(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartObject);
        int? currentHp = null;
        int? maxHp = null;
        int? con = null;
        bool? majorWound = null;
        bool? unconscious = null;
        var hasDyingEpisode = false;
        DyingEpisodeCheckpointRecord? dyingEpisode = null;
        var hasStabilized = false;
        StabilizedConditionCheckpointRecord? stabilized = null;
        var hasDeadCondition = false;
        DeadConditionCheckpointRecord? deadCondition = null;
        List<TreatmentCheckpointRecord>? treatmentHistory = null;
        List<HpDamageEventCheckpointRecord>? damageHistory = null;
        var hasLastDamageEvent = false;
        HpDamageEventCheckpointRecord? lastDamageEvent = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = ReadUniquePropertyName(ref reader, seen);
            ReadNextOrThrow(ref reader);
            switch (prop)
            {
                case "currentHp":
                    currentHp = ReadInt32(ref reader);
                    break;
                case "maxHp":
                    maxHp = ReadInt32(ref reader);
                    break;
                case "con":
                    con = ReadInt32(ref reader);
                    break;
                case "majorWound":
                    majorWound = ReadBool(ref reader);
                    break;
                case "unconscious":
                    unconscious = ReadBool(ref reader);
                    break;
                case "dyingEpisode":
                    hasDyingEpisode = true;
                    dyingEpisode = reader.TokenType == JsonTokenType.Null ? null : ReadDyingEpisode(ref reader);
                    break;
                case "stabilized":
                    hasStabilized = true;
                    stabilized = reader.TokenType == JsonTokenType.Null ? null : ReadStabilizedCondition(ref reader);
                    break;
                case "deadCondition":
                    hasDeadCondition = true;
                    deadCondition = reader.TokenType == JsonTokenType.Null ? null : ReadDeadCondition(ref reader);
                    break;
                case "treatmentHistory":
                    treatmentHistory = ReadTreatmentHistory(ref reader);
                    break;
                case "damageHistory":
                    damageHistory = ReadDamageHistory(ref reader);
                    break;
                case "lastDamageEvent":
                    hasLastDamageEvent = true;
                    lastDamageEvent = reader.TokenType == JsonTokenType.Null ? null : ReadDamageEvent(ref reader);
                    break;
                default:
                    throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }
        }

        if (currentHp is null
            || maxHp is null
            || con is null
            || majorWound is null
            || unconscious is null
            || !hasDyingEpisode
            || !hasStabilized
            || !hasDeadCondition
            || treatmentHistory is null
            || damageHistory is null
            || !hasLastDamageEvent)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return new CharacterHealthCheckpointRecord(
            currentHp.Value,
            maxHp.Value,
            con.Value,
            majorWound.Value,
            unconscious.Value,
            dyingEpisode,
            stabilized,
            deadCondition,
            treatmentHistory,
            damageHistory,
            lastDamageEvent);
    }

    private static DyingEpisodeCheckpointRecord ReadDyingEpisode(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartObject);
        var hasSourceEventKey = false;
        string? sourceEventKey = null;
        List<DyingCheckCheckpointRecord>? checks = null;
        int? nextRoundOrdinal = null;
        bool? roundChecksManaged = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = ReadUniquePropertyName(ref reader, seen);
            ReadNextOrThrow(ref reader);
            switch (prop)
            {
                case "sourceEventKey":
                    hasSourceEventKey = true;
                    sourceEventKey = ReadNullableString(ref reader);
                    break;
                case "checks":
                    checks = ReadDyingChecks(ref reader);
                    break;
                case "nextRoundOrdinal":
                    nextRoundOrdinal = ReadInt32(ref reader);
                    break;
                case "roundChecksManaged":
                    roundChecksManaged = ReadBool(ref reader);
                    break;
                default:
                    throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }
        }

        if (!hasSourceEventKey || checks is null || nextRoundOrdinal is null || roundChecksManaged is null)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return new DyingEpisodeCheckpointRecord(sourceEventKey, checks, nextRoundOrdinal.Value, roundChecksManaged.Value);
    }

    private static List<DyingCheckCheckpointRecord> ReadDyingChecks(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartArray);
        var list = new List<DyingCheckCheckpointRecord>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (list.Count >= CheckpointProtocol.MaxDyingChecks)
            {
                throw new CodecParseException(CheckpointErrorCode.InvalidEnvelope);
            }

            ExpectToken(ref reader, JsonTokenType.StartObject);
            int? ordinal = null;
            int? roll = null;
            int? target = null;
            bool? success = null;
            var hasSourceId = false;
            string? sourceId = null;
            var hasOccurredAtUtc = false;
            DateTimeOffset? occurredAtUtc = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var prop = ReadUniquePropertyName(ref reader, seen);
                ReadNextOrThrow(ref reader);
                switch (prop)
                {
                    case "ordinal":
                        ordinal = ReadInt32(ref reader);
                        break;
                    case "roll":
                        roll = ReadInt32(ref reader);
                        break;
                    case "target":
                        target = ReadInt32(ref reader);
                        break;
                    case "success":
                        success = ReadBool(ref reader);
                        break;
                    case "sourceId":
                        hasSourceId = true;
                        sourceId = ReadNullableString(ref reader);
                        break;
                    case "occurredAtUtc":
                        hasOccurredAtUtc = true;
                        occurredAtUtc = ReadNullableUtcTimestamp(ref reader);
                        break;
                    default:
                        throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
                }
            }

            if (ordinal is null
                || roll is null
                || target is null
                || success is null
                || !hasSourceId
                || !hasOccurredAtUtc)
            {
                throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }

            list.Add(new DyingCheckCheckpointRecord(
                ordinal.Value,
                roll.Value,
                target.Value,
                success.Value,
                sourceId,
                occurredAtUtc));
        }

        return list;
    }

    private static StabilizedConditionCheckpointRecord ReadStabilizedCondition(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartObject);
        var hasSourceId = false;
        string? sourceId = null;
        string? reason = null;
        var hasTarget = false;
        int? target = null;
        var hasRoll = false;
        int? roll = null;
        var hasOccurredAtUtc = false;
        DateTimeOffset? occurredAtUtc = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = ReadUniquePropertyName(ref reader, seen);
            ReadNextOrThrow(ref reader);
            switch (prop)
            {
                case "sourceId":
                    hasSourceId = true;
                    sourceId = ReadNullableString(ref reader);
                    break;
                case "reason":
                    reason = ReadRequiredString(ref reader);
                    break;
                case "firstAidTarget":
                    hasTarget = true;
                    target = ReadNullableInt32(ref reader);
                    break;
                case "firstAidRoll":
                    hasRoll = true;
                    roll = ReadNullableInt32(ref reader);
                    break;
                case "occurredAtUtc":
                    hasOccurredAtUtc = true;
                    occurredAtUtc = ReadNullableUtcTimestamp(ref reader);
                    break;
                default:
                    throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }
        }

        if (!hasSourceId || reason is null || !hasTarget || !hasRoll || !hasOccurredAtUtc)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return new StabilizedConditionCheckpointRecord(sourceId, reason, target, roll, occurredAtUtc);
    }

    private static DeadConditionCheckpointRecord ReadDeadCondition(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartObject);
        var hasSourceEventKey = false;
        string? sourceEventKey = null;
        string? reason = null;
        var hasOccurredAtUtc = false;
        DateTimeOffset? occurredAtUtc = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = ReadUniquePropertyName(ref reader, seen);
            ReadNextOrThrow(ref reader);
            switch (prop)
            {
                case "sourceEventKey":
                    hasSourceEventKey = true;
                    sourceEventKey = ReadNullableString(ref reader);
                    break;
                case "reason":
                    reason = ReadRequiredString(ref reader);
                    break;
                case "occurredAtUtc":
                    hasOccurredAtUtc = true;
                    occurredAtUtc = ReadNullableUtcTimestamp(ref reader);
                    break;
                default:
                    throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }
        }

        if (!hasSourceEventKey || reason is null || !hasOccurredAtUtc)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return new DeadConditionCheckpointRecord(sourceEventKey, reason, occurredAtUtc);
    }

    private static List<TreatmentCheckpointRecord> ReadTreatmentHistory(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartArray);
        var list = new List<TreatmentCheckpointRecord>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (list.Count >= CheckpointProtocol.MaxTreatmentHistory)
            {
                throw new CodecParseException(CheckpointErrorCode.InvalidEnvelope);
            }

            ExpectToken(ref reader, JsonTokenType.StartObject);
            var hasSourceId = false;
            string? sourceId = null;
            int? target = null;
            int? roll = null;
            bool? success = null;
            bool? withinHour = null;
            int? hpBefore = null;
            int? hpAfter = null;
            int? healedHp = null;
            bool? wasDying = null;
            bool? wasUnconscious = null;
            bool? stabilizedDying = null;
            bool? rousedUnconscious = null;
            var hasOccurredAtUtc = false;
            DateTimeOffset? occurredAtUtc = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var prop = ReadUniquePropertyName(ref reader, seen);
                ReadNextOrThrow(ref reader);
                switch (prop)
                {
                    case "sourceId":
                        hasSourceId = true;
                        sourceId = ReadNullableString(ref reader);
                        break;
                    case "target":
                        target = ReadInt32(ref reader);
                        break;
                    case "roll":
                        roll = ReadInt32(ref reader);
                        break;
                    case "success":
                        success = ReadBool(ref reader);
                        break;
                    case "withinHour":
                        withinHour = ReadBool(ref reader);
                        break;
                    case "hpBefore":
                        hpBefore = ReadInt32(ref reader);
                        break;
                    case "hpAfter":
                        hpAfter = ReadInt32(ref reader);
                        break;
                    case "healedHp":
                        healedHp = ReadInt32(ref reader);
                        break;
                    case "wasDying":
                        wasDying = ReadBool(ref reader);
                        break;
                    case "wasUnconscious":
                        wasUnconscious = ReadBool(ref reader);
                        break;
                    case "stabilizedDying":
                        stabilizedDying = ReadBool(ref reader);
                        break;
                    case "rousedUnconscious":
                        rousedUnconscious = ReadBool(ref reader);
                        break;
                    case "occurredAtUtc":
                        hasOccurredAtUtc = true;
                        occurredAtUtc = ReadNullableUtcTimestamp(ref reader);
                        break;
                    default:
                        throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
                }
            }

            if (!hasSourceId
                || target is null
                || roll is null
                || success is null
                || withinHour is null
                || hpBefore is null
                || hpAfter is null
                || healedHp is null
                || wasDying is null
                || wasUnconscious is null
                || stabilizedDying is null
                || rousedUnconscious is null
                || !hasOccurredAtUtc)
            {
                throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }

            list.Add(new TreatmentCheckpointRecord(
                sourceId,
                target.Value,
                roll.Value,
                success.Value,
                withinHour.Value,
                hpBefore.Value,
                hpAfter.Value,
                healedHp.Value,
                wasDying.Value,
                wasUnconscious.Value,
                stabilizedDying.Value,
                rousedUnconscious.Value,
                occurredAtUtc));
        }

        return list;
    }

    private static List<HpDamageEventCheckpointRecord> ReadDamageHistory(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartArray);
        var list = new List<HpDamageEventCheckpointRecord>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (list.Count >= CheckpointProtocol.MaxDamageHistory)
            {
                throw new CodecParseException(CheckpointErrorCode.InvalidEnvelope);
            }

            list.Add(ReadDamageEvent(ref reader));
        }

        return list;
    }

    private static HpDamageEventCheckpointRecord ReadDamageEvent(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartObject);
        string? eventKey = null;
        int? damage = null;
        bool? majorWound = null;
        bool? instantDeath = null;
        var hasConCheck = false;
        HpConCheckCheckpointRecord? conCheck = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = ReadUniquePropertyName(ref reader, seen);
            ReadNextOrThrow(ref reader);
            switch (prop)
            {
                case "eventKey":
                    eventKey = ReadRequiredString(ref reader);
                    break;
                case "damage":
                    damage = ReadInt32(ref reader);
                    break;
                case "majorWound":
                    majorWound = ReadBool(ref reader);
                    break;
                case "instantDeath":
                    instantDeath = ReadBool(ref reader);
                    break;
                case "conCheck":
                    hasConCheck = true;
                    conCheck = reader.TokenType == JsonTokenType.Null ? null : ReadConCheck(ref reader);
                    break;
                default:
                    throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }
        }

        if (eventKey is null || damage is null || majorWound is null || instantDeath is null || !hasConCheck)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return new HpDamageEventCheckpointRecord(eventKey, damage.Value, majorWound.Value, instantDeath.Value, conCheck);
    }

    private static HpConCheckCheckpointRecord ReadConCheck(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartObject);
        int? roll = null;
        int? target = null;
        bool? success = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = ReadUniquePropertyName(ref reader, seen);
            ReadNextOrThrow(ref reader);
            switch (prop)
            {
                case "roll":
                    roll = ReadInt32(ref reader);
                    break;
                case "target":
                    target = ReadInt32(ref reader);
                    break;
                case "success":
                    success = ReadBool(ref reader);
                    break;
                default:
                    throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }
        }

        if (roll is null || target is null || success is null)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return new HpConCheckCheckpointRecord(roll.Value, target.Value, success.Value);
    }

    private static CharacterCombatLoadoutCheckpointRecord ReadCombatLoadout(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartObject);
        string? weaponId = null;
        string? weaponLabel = null;
        string? damageExpression = null;
        bool? addsDamageBonus = null;
        string? weaponMode = null;
        int? fixedArmor = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = ReadUniquePropertyName(ref reader, seen);
            ReadNextOrThrow(ref reader);
            switch (prop)
            {
                case "weaponId":
                    weaponId = ReadRequiredString(ref reader);
                    break;
                case "weaponLabel":
                    weaponLabel = ReadRequiredString(ref reader);
                    break;
                case "damageExpression":
                    damageExpression = ReadRequiredString(ref reader);
                    break;
                case "addsDamageBonus":
                    addsDamageBonus = ReadBool(ref reader);
                    break;
                case "weaponMode":
                    weaponMode = ReadRequiredString(ref reader);
                    break;
                case "fixedArmor":
                    fixedArmor = ReadInt32(ref reader);
                    break;
                default:
                    throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }
        }

        if (weaponId is null
            || weaponLabel is null
            || damageExpression is null
            || addsDamageBonus is null
            || weaponMode is null
            || fixedArmor is null)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return new CharacterCombatLoadoutCheckpointRecord(
            weaponId,
            weaponLabel,
            damageExpression,
            addsDamageBonus.Value,
            weaponMode,
            fixedArmor.Value);
    }

    private static GameCheckCheckpointRecord ReadGameCheck(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartObject);
        Guid? checkId = null;
        Guid? playerId = null;
        Guid? characterId = null;
        string? checkKey = null;
        int? target = null;
        int? roll = null;
        string? successLevel = null;
        bool? passed = null;
        long? gameRevision = null;
        DateTimeOffset? createdAtUtc = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = ReadUniquePropertyName(ref reader, seen);
            ReadNextOrThrow(ref reader);
            switch (prop)
            {
                case "checkId":
                    checkId = ReadCanonicalGuid(ref reader);
                    break;
                case "playerId":
                    playerId = ReadCanonicalGuid(ref reader);
                    break;
                case "characterId":
                    characterId = ReadCanonicalGuid(ref reader);
                    break;
                case "checkKey":
                    checkKey = ReadRequiredString(ref reader);
                    break;
                case "target":
                    target = ReadInt32(ref reader);
                    break;
                case "roll":
                    roll = ReadInt32(ref reader);
                    break;
                case "successLevel":
                    successLevel = ReadRequiredString(ref reader);
                    break;
                case "passed":
                    passed = ReadBool(ref reader);
                    break;
                case "gameRevision":
                    gameRevision = ReadInt64(ref reader);
                    break;
                case "createdAtUtc":
                    createdAtUtc = ReadUtcTimestamp(ref reader);
                    break;
                default:
                    throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }
        }

        if (checkId is null
            || playerId is null
            || characterId is null
            || checkKey is null
            || target is null
            || roll is null
            || successLevel is null
            || passed is null
            || gameRevision is null
            || createdAtUtc is null)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return new GameCheckCheckpointRecord(
            checkId.Value,
            playerId.Value,
            characterId.Value,
            checkKey,
            target.Value,
            roll.Value,
            successLevel,
            passed.Value,
            gameRevision.Value,
            createdAtUtc.Value);
    }

    private static CharacterSheetsCheckpointSection ReadCharacterSheets(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartObject);
        int? sectionVersion = null;
        List<CharacterSheetCheckpointRecord>? sheets = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = ReadUniquePropertyName(ref reader, seen);
            ReadNextOrThrow(ref reader);
            switch (prop)
            {
                case "sectionVersion":
                    sectionVersion = ReadInt32(ref reader);
                    if (sectionVersion != CheckpointProtocol.CharacterSheetsSectionVersion)
                    {
                        throw new CodecParseException(CheckpointErrorCode.UnsupportedSchemaVersion);
                    }

                    break;
                case "sheets":
                    sheets = ReadSheetArray(ref reader);
                    break;
                default:
                    throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }
        }

        if (sectionVersion is null || sheets is null)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return new CharacterSheetsCheckpointSection(sectionVersion.Value, sheets);
    }

    private static List<CharacterSheetCheckpointRecord> ReadSheetArray(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartArray);
        var list = new List<CharacterSheetCheckpointRecord>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (list.Count >= CheckpointProtocol.MaxCharacterSheets)
            {
                throw new CodecParseException(CheckpointErrorCode.InvalidEnvelope);
            }

            ExpectToken(ref reader, JsonTokenType.StartObject);
            int? sheetSchemaVersion = null;
            string? system = null;
            Guid? characterId = null;
            Guid? ownerPlayerId = null;
            CharacterProfileCheckpointRecord? profile = null;
            string? creationMethod = null;
            CharacterAttributesCheckpointRecord? attributes = null;
            int? luck = null;
            int? initialHp = null;
            int? initialSan = null;
            string? occupationId = null;
            string? occupationFormulaId = null;
            List<string>? occupationChoices = null;
            List<SkillAllocationCheckpointRecord>? allocations = null;
            Dictionary<string, int>? computedSkills = null;
            int? occupationPointsTotal = null;
            int? interestPointsTotal = null;
            string? creationProvenance = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var prop = ReadUniquePropertyName(ref reader, seen);
                ReadNextOrThrow(ref reader);
                switch (prop)
                {
                    case "sheetSchemaVersion":
                        sheetSchemaVersion = ReadInt32(ref reader);
                        if (sheetSchemaVersion != 1)
                        {
                            throw new CodecParseException(CheckpointErrorCode.UnsupportedSchemaVersion);
                        }

                        break;
                    case "system":
                        system = ReadRequiredString(ref reader);
                        break;
                    case "characterId":
                        characterId = ReadCanonicalGuid(ref reader);
                        break;
                    case "ownerPlayerId":
                        ownerPlayerId = ReadCanonicalGuid(ref reader);
                        break;
                    case "profile":
                        profile = ReadCharacterProfile(ref reader);
                        break;
                    case "creationMethod":
                        creationMethod = ReadRequiredString(ref reader);
                        break;
                    case "attributes":
                        attributes = ReadCharacterAttributes(ref reader);
                        break;
                    case "luck":
                        luck = ReadInt32(ref reader);
                        break;
                    case "initialHp":
                        initialHp = ReadInt32(ref reader);
                        break;
                    case "initialSan":
                        initialSan = ReadInt32(ref reader);
                        break;
                    case "occupationId":
                        occupationId = ReadRequiredString(ref reader);
                        break;
                    case "occupationFormulaId":
                        occupationFormulaId = ReadRequiredString(ref reader);
                        break;
                    case "occupationChoices":
                        occupationChoices = ReadStringArray(ref reader, CheckpointProtocol.MaxOccupationChoicesPerSheet);
                        break;
                    case "allocations":
                        allocations = ReadSkillAllocations(ref reader);
                        break;
                    case "computedSkills":
                        computedSkills = ReadIntMap(
                            ref reader,
                            CheckpointProtocol.MaxComputedSkillsPerSheet,
                            StringComparer.Ordinal);
                        break;
                    case "occupationPointsTotal":
                        occupationPointsTotal = ReadInt32(ref reader);
                        break;
                    case "interestPointsTotal":
                        interestPointsTotal = ReadInt32(ref reader);
                        break;
                    case "creationProvenance":
                        creationProvenance = ReadRequiredString(ref reader);
                        break;
                    default:
                        throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
                }
            }

            if (sheetSchemaVersion is null
                || system is null
                || characterId is null
                || ownerPlayerId is null
                || profile is null
                || creationMethod is null
                || attributes is null
                || luck is null
                || initialHp is null
                || initialSan is null
                || occupationId is null
                || occupationFormulaId is null
                || occupationChoices is null
                || allocations is null
                || computedSkills is null
                || occupationPointsTotal is null
                || interestPointsTotal is null
                || creationProvenance is null)
            {
                throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }

            list.Add(new CharacterSheetCheckpointRecord(
                characterId.Value,
                ownerPlayerId.Value,
                sheetSchemaVersion.Value,
                system,
                profile,
                creationMethod,
                attributes,
                luck.Value,
                initialHp.Value,
                initialSan.Value,
                occupationId,
                occupationFormulaId,
                occupationChoices,
                allocations,
                computedSkills,
                occupationPointsTotal.Value,
                interestPointsTotal.Value,
                creationProvenance));
        }

        return list;
    }

    private static CharacterProfileCheckpointRecord ReadCharacterProfile(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartObject);
        string? name = null;
        int? age = null;
        string? background = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = ReadUniquePropertyName(ref reader, seen);
            ReadNextOrThrow(ref reader);
            switch (prop)
            {
                case "name":
                    name = ReadRequiredString(ref reader);
                    break;
                case "age":
                    age = ReadInt32(ref reader);
                    break;
                case "background":
                    background = ReadRequiredString(ref reader);
                    break;
                default:
                    throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }
        }

        if (name is null || age is null || background is null)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return new CharacterProfileCheckpointRecord(name, age.Value, background);
    }

    private static CharacterAttributesCheckpointRecord ReadCharacterAttributes(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartObject);
        int? str = null;
        int? con = null;
        int? siz = null;
        int? dex = null;
        int? app = null;
        int? intelligence = null;
        int? pow = null;
        int? edu = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = ReadUniquePropertyName(ref reader, seen);
            ReadNextOrThrow(ref reader);
            switch (prop)
            {
                case "str":
                    str = ReadInt32(ref reader);
                    break;
                case "con":
                    con = ReadInt32(ref reader);
                    break;
                case "siz":
                    siz = ReadInt32(ref reader);
                    break;
                case "dex":
                    dex = ReadInt32(ref reader);
                    break;
                case "app":
                    app = ReadInt32(ref reader);
                    break;
                case "int":
                    intelligence = ReadInt32(ref reader);
                    break;
                case "pow":
                    pow = ReadInt32(ref reader);
                    break;
                case "edu":
                    edu = ReadInt32(ref reader);
                    break;
                default:
                    throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }
        }

        if (str is null
            || con is null
            || siz is null
            || dex is null
            || app is null
            || intelligence is null
            || pow is null
            || edu is null)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return new CharacterAttributesCheckpointRecord(
            str.Value,
            con.Value,
            siz.Value,
            dex.Value,
            app.Value,
            intelligence.Value,
            pow.Value,
            edu.Value);
    }

    private static List<SkillAllocationCheckpointRecord> ReadSkillAllocations(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartArray);
        var list = new List<SkillAllocationCheckpointRecord>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (list.Count >= CheckpointProtocol.MaxSkillAllocationsPerSheet)
            {
                throw new CodecParseException(CheckpointErrorCode.InvalidEnvelope);
            }

            ExpectToken(ref reader, JsonTokenType.StartObject);
            string? skillId = null;
            int? occPoints = null;
            int? intPoints = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var prop = ReadUniquePropertyName(ref reader, seen);
                ReadNextOrThrow(ref reader);
                switch (prop)
                {
                    case "skillId":
                        skillId = ReadRequiredString(ref reader);
                        break;
                    case "occupationPoints":
                        occPoints = ReadInt32(ref reader);
                        break;
                    case "interestPoints":
                        intPoints = ReadInt32(ref reader);
                        break;
                    default:
                        throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
                }
            }

            if (skillId is null || occPoints is null || intPoints is null)
            {
                throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }

            list.Add(new SkillAllocationCheckpointRecord(skillId, occPoints.Value, intPoints.Value));
        }

        return list;
    }

    private static ScenarioProgressCheckpointSection ReadScenarioProgress(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartObject);
        int? sectionVersion = null;
        string? currentSceneId = null;
        List<string>? visitedSceneIds = null;
        List<string>? completedSceneIds = null;
        Dictionary<string, string>? flags = null;
        int? tension = null;
        int? progress = null;
        var hasEndingId = false;
        string? endingId = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = ReadUniquePropertyName(ref reader, seen);
            ReadNextOrThrow(ref reader);
            switch (prop)
            {
                case "sectionVersion":
                    sectionVersion = ReadInt32(ref reader);
                    if (sectionVersion != CheckpointProtocol.ScenarioProgressSectionVersion)
                    {
                        throw new CodecParseException(CheckpointErrorCode.UnsupportedSchemaVersion);
                    }

                    break;
                case "currentSceneId":
                    currentSceneId = ReadRequiredString(ref reader);
                    break;
                case "visitedSceneIds":
                    visitedSceneIds = ReadStringArray(ref reader, CheckpointProtocol.MaxVisitedScenes);
                    break;
                case "completedSceneIds":
                    completedSceneIds = ReadStringArray(ref reader, CheckpointProtocol.MaxCompletedScenes);
                    break;
                case "flags":
                    flags = ReadStringMap(ref reader, CheckpointProtocol.MaxScenarioFlags);
                    break;
                case "tension":
                    tension = ReadInt32(ref reader);
                    break;
                case "progress":
                    progress = ReadInt32(ref reader);
                    break;
                case "endingId":
                    hasEndingId = true;
                    endingId = ReadNullableString(ref reader);
                    break;
                default:
                    throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }
        }

        if (sectionVersion is null
            || currentSceneId is null
            || visitedSceneIds is null
            || completedSceneIds is null
            || flags is null
            || tension is null
            || progress is null
            || !hasEndingId)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return new ScenarioProgressCheckpointSection(
            sectionVersion.Value,
            currentSceneId,
            visitedSceneIds,
            completedSceneIds,
            flags,
            tension.Value,
            progress.Value,
            endingId);
    }

    private static PrivateKnowledgeCheckpointSection ReadPrivateKnowledge(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartObject);
        int? sectionVersion = null;
        List<InvestigationAttemptCheckpointRecord>? attempts = null;
        List<OwnerPrivateClueCheckpointRecord>? additionalClues = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = ReadUniquePropertyName(ref reader, seen);
            ReadNextOrThrow(ref reader);
            switch (prop)
            {
                case "sectionVersion":
                    sectionVersion = ReadInt32(ref reader);
                    if (sectionVersion != CheckpointProtocol.PrivateKnowledgeSectionVersion)
                    {
                        throw new CodecParseException(CheckpointErrorCode.UnsupportedSchemaVersion);
                    }

                    break;
                case "investigationAttempts":
                    attempts = ReadInvestigationAttempts(ref reader);
                    break;
                case "additionalOwnerClues":
                    additionalClues = ReadAdditionalOwnerClues(ref reader);
                    break;
                default:
                    throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }
        }

        if (sectionVersion is null || attempts is null || additionalClues is null)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return new PrivateKnowledgeCheckpointSection(sectionVersion.Value, attempts, additionalClues);
    }

    private static List<InvestigationAttemptCheckpointRecord> ReadInvestigationAttempts(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartArray);
        var list = new List<InvestigationAttemptCheckpointRecord>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (list.Count >= CheckpointProtocol.MaxInvestigationAttempts)
            {
                throw new CodecParseException(CheckpointErrorCode.InvalidEnvelope);
            }

            ExpectToken(ref reader, JsonTokenType.StartObject);
            Guid? playerId = null;
            Guid? characterId = null;
            string? actionId = null;
            GameCheckCheckpointRecord? check = null;
            long? gameRevision = null;
            var hasDiscoveredClue = false;
            DiscoveredClueCheckpointRecord? discoveredClue = null;
            DateTimeOffset? createdAtUtc = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var prop = ReadUniquePropertyName(ref reader, seen);
                ReadNextOrThrow(ref reader);
                switch (prop)
                {
                    case "playerId":
                        playerId = ReadCanonicalGuid(ref reader);
                        break;
                    case "characterId":
                        characterId = ReadCanonicalGuid(ref reader);
                        break;
                    case "actionId":
                        actionId = ReadRequiredString(ref reader);
                        break;
                    case "check":
                        check = ReadGameCheck(ref reader);
                        break;
                    case "gameRevision":
                        gameRevision = ReadInt64(ref reader);
                        break;
                    case "discoveredClue":
                        hasDiscoveredClue = true;
                        discoveredClue = reader.TokenType == JsonTokenType.Null ? null : ReadDiscoveredClue(ref reader);
                        break;
                    case "createdAtUtc":
                        createdAtUtc = ReadUtcTimestamp(ref reader);
                        break;
                    default:
                        throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
                }
            }

            if (playerId is null
                || characterId is null
                || actionId is null
                || check is null
                || gameRevision is null
                || !hasDiscoveredClue
                || createdAtUtc is null)
            {
                throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }

            list.Add(new InvestigationAttemptCheckpointRecord(
                playerId.Value,
                characterId.Value,
                actionId,
                check,
                gameRevision.Value,
                discoveredClue,
                createdAtUtc.Value));
        }

        return list;
    }

    private static DiscoveredClueCheckpointRecord ReadDiscoveredClue(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartObject);
        string? clueId = null;
        string? title = null;
        string? text = null;
        Guid? sourceCheckId = null;
        long? gameRevision = null;
        DateTimeOffset? discoveredAtUtc = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = ReadUniquePropertyName(ref reader, seen);
            ReadNextOrThrow(ref reader);
            switch (prop)
            {
                case "clueId":
                    clueId = ReadRequiredString(ref reader);
                    break;
                case "title":
                    title = ReadRequiredString(ref reader);
                    break;
                case "text":
                    text = ReadRequiredString(ref reader);
                    break;
                case "sourceCheckId":
                    sourceCheckId = ReadCanonicalGuid(ref reader);
                    break;
                case "gameRevision":
                    gameRevision = ReadInt64(ref reader);
                    break;
                case "discoveredAtUtc":
                    discoveredAtUtc = ReadUtcTimestamp(ref reader);
                    break;
                default:
                    throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }
        }

        if (clueId is null
            || title is null
            || text is null
            || sourceCheckId is null
            || gameRevision is null
            || discoveredAtUtc is null)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return new DiscoveredClueCheckpointRecord(
            clueId,
            title,
            text,
            sourceCheckId.Value,
            gameRevision.Value,
            discoveredAtUtc.Value);
    }

    private static List<OwnerPrivateClueCheckpointRecord> ReadAdditionalOwnerClues(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartArray);
        var list = new List<OwnerPrivateClueCheckpointRecord>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (list.Count >= CheckpointProtocol.MaxAdditionalOwnerClues)
            {
                throw new CodecParseException(CheckpointErrorCode.InvalidEnvelope);
            }

            ExpectToken(ref reader, JsonTokenType.StartObject);
            Guid? ownerPlayerId = null;
            Guid? characterId = null;
            string? sceneId = null;
            string? clueId = null;
            string? title = null;
            string? text = null;
            var hasSourceCheckId = false;
            Guid? sourceCheckId = null;
            long? gameRevision = null;
            DateTimeOffset? discoveredAtUtc = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var prop = ReadUniquePropertyName(ref reader, seen);
                ReadNextOrThrow(ref reader);
                switch (prop)
                {
                    case "ownerPlayerId":
                        ownerPlayerId = ReadCanonicalGuid(ref reader);
                        break;
                    case "characterId":
                        characterId = ReadCanonicalGuid(ref reader);
                        break;
                    case "sceneId":
                        sceneId = ReadRequiredString(ref reader);
                        break;
                    case "clueId":
                        clueId = ReadRequiredString(ref reader);
                        break;
                    case "title":
                        title = ReadRequiredString(ref reader);
                        break;
                    case "text":
                        text = ReadRequiredString(ref reader);
                        break;
                    case "sourceCheckId":
                        hasSourceCheckId = true;
                        sourceCheckId = reader.TokenType == JsonTokenType.Null ? null : ReadCanonicalGuid(ref reader);
                        break;
                    case "gameRevision":
                        gameRevision = ReadInt64(ref reader);
                        break;
                    case "discoveredAtUtc":
                        discoveredAtUtc = ReadUtcTimestamp(ref reader);
                        break;
                    default:
                        throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
                }
            }

            if (ownerPlayerId is null
                || characterId is null
                || sceneId is null
                || clueId is null
                || title is null
                || text is null
                || !hasSourceCheckId
                || gameRevision is null
                || discoveredAtUtc is null)
            {
                throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }

            list.Add(new OwnerPrivateClueCheckpointRecord(
                ownerPlayerId.Value,
                characterId.Value,
                sceneId,
                clueId,
                title,
                text,
                sourceCheckId,
                gameRevision.Value,
                discoveredAtUtc.Value));
        }

        return list;
    }

    private static PublicNarrationCheckpointSection ReadPublicNarration(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartObject);
        int? sectionVersion = null;
        long? sequence = null;
        List<PublicNarrationEntryCheckpointRecord>? entries = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = ReadUniquePropertyName(ref reader, seen);
            ReadNextOrThrow(ref reader);
            switch (prop)
            {
                case "sectionVersion":
                    sectionVersion = ReadInt32(ref reader);
                    if (sectionVersion != CheckpointProtocol.PublicNarrationSectionVersion)
                    {
                        throw new CodecParseException(CheckpointErrorCode.UnsupportedSchemaVersion);
                    }

                    break;
                case "sequence":
                    sequence = ReadInt64(ref reader);
                    break;
                case "entries":
                    entries = ReadNarrationEntries(ref reader);
                    break;
                default:
                    throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }
        }

        if (sectionVersion is null || sequence is null || entries is null)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return new PublicNarrationCheckpointSection(sectionVersion.Value, sequence.Value, entries);
    }

    private static List<PublicNarrationEntryCheckpointRecord> ReadNarrationEntries(ref Utf8JsonReader reader)
    {
        ExpectToken(ref reader, JsonTokenType.StartArray);
        var list = new List<PublicNarrationEntryCheckpointRecord>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (list.Count >= CheckpointProtocol.MaxNarrativeEntries)
            {
                throw new CodecParseException(CheckpointErrorCode.InvalidEnvelope);
            }

            ExpectToken(ref reader, JsonTokenType.StartObject);
            long? sequence = null;
            Guid? requestId = null;
            long? baseRevision = null;
            string? narrative = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var prop = ReadUniquePropertyName(ref reader, seen);
                ReadNextOrThrow(ref reader);
                switch (prop)
                {
                    case "sequence":
                        sequence = ReadInt64(ref reader);
                        break;
                    case "requestId":
                        requestId = ReadCanonicalGuid(ref reader);
                        break;
                    case "baseRevision":
                        baseRevision = ReadInt64(ref reader);
                        break;
                    case "narrative":
                        narrative = ReadRequiredString(ref reader);
                        break;
                    default:
                        throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
                }
            }

            if (sequence is null || requestId is null || baseRevision is null || narrative is null)
            {
                throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
            }

            list.Add(new PublicNarrationEntryCheckpointRecord(
                sequence.Value,
                requestId.Value,
                baseRevision.Value,
                narrative));
        }

        return list;
    }

    private static Dictionary<string, int> ReadIntMap(
        ref Utf8JsonReader reader,
        int maxEntries,
        StringComparer keyComparer)
    {
        ExpectToken(ref reader, JsonTokenType.StartObject);
        var map = new Dictionary<string, int>(keyComparer);
        var seen = new HashSet<string>(keyComparer);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (map.Count >= maxEntries)
            {
                throw new CodecParseException(CheckpointErrorCode.InvalidEnvelope);
            }

            var key = ReadUniquePropertyName(ref reader, seen);
            ReadNextOrThrow(ref reader);
            map[key] = ReadInt32(ref reader);
        }

        return map;
    }

    private static Dictionary<string, string> ReadStringMap(ref Utf8JsonReader reader, int maxEntries)
    {
        ExpectToken(ref reader, JsonTokenType.StartObject);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (map.Count >= maxEntries)
            {
                throw new CodecParseException(CheckpointErrorCode.InvalidEnvelope);
            }

            var key = ReadUniquePropertyName(ref reader, seen);
            ReadNextOrThrow(ref reader);
            map[key] = ReadRequiredString(ref reader);
        }

        return map;
    }

    private static List<string> ReadStringArray(ref Utf8JsonReader reader, int maxItems)
    {
        ExpectToken(ref reader, JsonTokenType.StartArray);
        var list = new List<string>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (list.Count >= maxItems)
            {
                throw new CodecParseException(CheckpointErrorCode.InvalidEnvelope);
            }

            list.Add(ReadRequiredString(ref reader));
        }

        return list;
    }

    private static string ReadUniquePropertyName(ref Utf8JsonReader reader, HashSet<string> seen)
    {
        ExpectToken(ref reader, JsonTokenType.PropertyName);
        var name = reader.GetString()
            ?? throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        if (!seen.Add(name))
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return name;
    }

    private static void ReadNextOrThrow(ref Utf8JsonReader reader)
    {
        if (!reader.Read())
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }
    }

    private static void ExpectToken(ref Utf8JsonReader reader, JsonTokenType expected)
    {
        if (reader.TokenType != expected)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }
    }

    private static int ReadInt32(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out var value))
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return value;
    }

    private static int? ReadNullableInt32(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        return ReadInt32(ref reader);
    }

    private static long ReadInt64(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt64(out var value))
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return value;
    }

    private static bool ReadBool(ref Utf8JsonReader reader) => reader.TokenType switch
    {
        JsonTokenType.True => true,
        JsonTokenType.False => false,
        _ => throw new CodecParseException(CheckpointErrorCode.InvalidPayload)
    };

    private static string ReadRequiredString(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return reader.GetString()
            ?? throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
    }

    private static string? ReadNullableString(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        return ReadRequiredString(ref reader);
    }

    private static Guid ReadCanonicalGuid(ref Utf8JsonReader reader)
    {
        var text = ReadRequiredString(ref reader);
        if (!Guid.TryParseExact(text, "D", out var guid)
            || !string.Equals(text, guid.ToString("D"), StringComparison.Ordinal))
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return guid;
    }

    private static DateTimeOffset ReadUtcTimestamp(ref Utf8JsonReader reader)
    {
        var text = ReadRequiredString(ref reader);
        if (!DateTimeOffset.TryParseExact(
                text,
                "O",
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var timestamp)
            || timestamp.Offset != TimeSpan.Zero)
        {
            throw new CodecParseException(CheckpointErrorCode.InvalidPayload);
        }

        return timestamp;
    }

    private static DateTimeOffset? ReadNullableUtcTimestamp(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        return ReadUtcTimestamp(ref reader);
    }

    private sealed class CodecParseException(CheckpointErrorCode errorCode) : Exception
    {
        public CheckpointErrorCode ErrorCode { get; } = errorCode;
    }
}
