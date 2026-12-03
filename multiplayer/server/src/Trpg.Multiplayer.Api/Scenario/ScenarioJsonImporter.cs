using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Trpg.Multiplayer.Api.Gameplay;

namespace Trpg.Multiplayer.Api.Scenario;

/// <summary>
/// Produces deterministic canonical UTF-8 JSON and lower-case SHA-256 digests for validated scenarios.
/// Unordered ID-keyed collections/sets (scenes, publicEvents, requiredPublicEventIds, themes, recommendedSkills)
/// are sorted ordinally; authored display arrays (briefing facts/objectives, scene actions/exits/npcs)
/// preserve intentional authored order.
/// </summary>
public static class ScenarioCanonicalSerializer
{
    private static readonly JsonWriterOptions CanonicalWriterOptions = new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        SkipValidation = false
    };

    public static byte[] SerializeCanonicalUtf8(ScenarioDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, CanonicalWriterOptions))
        {
            WriteDefinition(writer, definition);
        }

        return stream.ToArray();
    }

    public static string ComputeContentSha256(ScenarioDefinition definition)
    {
        var canonicalBytes = SerializeCanonicalUtf8(definition);
        var hash = SHA256.HashData(canonicalBytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void WriteDefinition(Utf8JsonWriter writer, ScenarioDefinition definition)
    {
        writer.WriteStartObject();

        writer.WritePropertyName("briefing");
        WriteBriefing(writer, definition.Briefing);

        writer.WriteString("initialSceneId", definition.InitialSceneId);

        if (definition.KeeperGuide is not null)
        {
            writer.WriteString("keeperGuide", definition.KeeperGuide);
        }

        writer.WritePropertyName("metadata");
        WriteMetadata(writer, definition.Metadata);

        writer.WritePropertyName("publicEvents");
        writer.WriteStartArray();
        foreach (var publicEvent in definition.PublicEvents.OrderBy(item => item.EventId, StringComparer.Ordinal))
        {
            writer.WriteStartObject();
            writer.WriteString("eventId", publicEvent.EventId);
            writer.WriteString("label", publicEvent.Label);
            writer.WriteString("publicSummary", publicEvent.PublicSummary);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        writer.WriteString("scenarioId", definition.ScenarioId);

        writer.WritePropertyName("scenes");
        writer.WriteStartArray();
        foreach (var scene in definition.Scenes.OrderBy(item => item.SceneId, StringComparer.Ordinal))
        {
            WriteScene(writer, scene);
        }

        writer.WriteEndArray();

        writer.WriteNumber("schemaVersion", definition.SchemaVersion);
        writer.WriteString("system", definition.System);
        writer.WriteString("title", definition.Title);
        writer.WriteNumber("version", definition.Version);

        writer.WriteEndObject();
    }

    private static void WriteMetadata(Utf8JsonWriter writer, ScenarioMetadata metadata)
    {
        writer.WriteStartObject();
        if (metadata.Difficulty is not null)
        {
            writer.WriteString("difficulty", metadata.Difficulty);
        }

        if (metadata.Era is not null)
        {
            writer.WriteString("era", metadata.Era);
        }

        if (metadata.EstimatedMinutes.HasValue)
        {
            writer.WriteNumber("estimatedMinutes", metadata.EstimatedMinutes.Value);
        }

        writer.WritePropertyName("recommendedSkills");
        writer.WriteStartArray();
        foreach (var skillId in metadata.RecommendedSkills.OrderBy(item => item, StringComparer.Ordinal))
        {
            writer.WriteStringValue(skillId);
        }

        writer.WriteEndArray();

        writer.WritePropertyName("themes");
        writer.WriteStartArray();
        foreach (var theme in metadata.Themes.OrderBy(item => item, StringComparer.Ordinal))
        {
            writer.WriteStringValue(theme);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteBriefing(Utf8JsonWriter writer, ScenarioBriefing briefing)
    {
        writer.WriteStartObject();
        if (briefing.ContentNote is not null)
        {
            writer.WriteString("contentNote", briefing.ContentNote);
        }

        if (briefing.Era is not null)
        {
            writer.WriteString("era", briefing.Era);
        }

        writer.WritePropertyName("knownFacts");
        writer.WriteStartArray();
        foreach (var fact in briefing.KnownFacts)
        {
            writer.WriteStringValue(fact);
        }

        writer.WriteEndArray();

        writer.WritePropertyName("objectives");
        writer.WriteStartArray();
        foreach (var objective in briefing.Objectives)
        {
            writer.WriteStringValue(objective);
        }

        writer.WriteEndArray();

        writer.WriteString("opening", briefing.Opening);
        writer.WriteString("playerRole", briefing.PlayerRole);
        writer.WriteString("premise", briefing.Premise);

        if (briefing.Subtitle is not null)
        {
            writer.WriteString("subtitle", briefing.Subtitle);
        }

        writer.WriteEndObject();
    }

    private static void WriteScene(Utf8JsonWriter writer, ScenarioSceneDefinition scene)
    {
        writer.WriteStartObject();

        writer.WritePropertyName("actions");
        writer.WriteStartArray();
        foreach (var action in scene.Actions)
        {
            writer.WriteStartObject();
            writer.WriteString("actionId", action.ActionId);
            writer.WriteString("difficulty", action.Difficulty);
            if (action.GrantsPublicEventId is not null)
            {
                writer.WriteString("grantsPublicEventId", action.GrantsPublicEventId);
            }

            writer.WriteString("label", action.Label);
            if (action.PrivateClueReward is not null)
            {
                writer.WritePropertyName("privateClueReward");
                writer.WriteStartObject();
                writer.WriteString("clueId", action.PrivateClueReward.ClueId);
                writer.WriteString("text", action.PrivateClueReward.Text);
                writer.WriteString("title", action.PrivateClueReward.Title);
                writer.WriteEndObject();
            }

            writer.WriteString("skillId", action.SkillId);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        if (scene.EndingOutcome is not null)
        {
            writer.WriteString("endingOutcome", scene.EndingOutcome);
        }

        if (scene.EndingSummary is not null)
        {
            writer.WriteString("endingSummary", scene.EndingSummary);
        }

        writer.WritePropertyName("exits");
        writer.WriteStartArray();
        foreach (var exit in scene.Exits)
        {
            writer.WriteStartObject();
            writer.WriteString("exitId", exit.ExitId);
            writer.WriteString("label", exit.Label);
            writer.WritePropertyName("requiredPublicEventIds");
            writer.WriteStartArray();
            foreach (var eventId in exit.RequiredPublicEventIds.OrderBy(item => item, StringComparer.Ordinal))
            {
                writer.WriteStringValue(eventId);
            }

            writer.WriteEndArray();
            writer.WriteString("targetSceneId", exit.TargetSceneId);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        writer.WriteBoolean("isEnding", scene.IsEnding);

        if (scene.KeeperNotes is not null)
        {
            writer.WriteString("keeperNotes", scene.KeeperNotes);
        }

        writer.WritePropertyName("npcs");
        writer.WriteStartArray();
        foreach (var npc in scene.Npcs)
        {
            writer.WriteStartObject();
            if (npc.Attitude is not null)
            {
                writer.WriteString("attitude", npc.Attitude);
            }

            if (npc.KeeperNotes is not null)
            {
                writer.WriteString("keeperNotes", npc.KeeperNotes);
            }

            writer.WriteString("name", npc.Name);
            writer.WriteString("npcId", npc.NpcId);
            writer.WriteString("publicDescriptor", npc.PublicDescriptor);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        writer.WriteString("publicDescription", scene.PublicDescription);
        writer.WriteString("sceneId", scene.SceneId);
        writer.WriteString("title", scene.Title);
        writer.WriteEndObject();
    }
}

/// <summary>
/// Strict bounded UTF-8 JSON v1 importer and validator for structured CoC 7e scenarios.
/// </summary>
public static class ScenarioJsonImporter
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly string[] ForbiddenExecutableFragments =
    [
        "<script",
        "</script",
        "<iframe",
        "<object",
        "<embed",
        "<svg",
        "<style",
        "javascript:",
        "vbscript:",
        "data:text/html",
        "{{",
        "}}",
        "${"
    ];

    public static ScenarioImportParseResult ParseAndValidate(string json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return ScenarioImportParseResult.Failure(
                ScenarioValidationErrorCode.EmptyPayload,
                "$",
                "Scenario JSON payload cannot be empty.");
        }

        byte[] utf8Bytes;
        try
        {
            utf8Bytes = StrictUtf8.GetBytes(json);
        }
        catch (EncoderFallbackException)
        {
            return ScenarioImportParseResult.Failure(
                ScenarioValidationErrorCode.InvalidUtf8,
                "$",
                "Scenario JSON payload contains invalid Unicode surrogate sequences.");
        }

        return ParseAndValidate(utf8Bytes);
    }

    public static ScenarioImportParseResult ParseAndValidate(byte[] utf8Bytes) =>
        ParseAndValidate(utf8Bytes.AsSpan());

    public static ScenarioImportParseResult ParseAndValidate(ReadOnlyMemory<byte> utf8Bytes) =>
        ParseAndValidate(utf8Bytes.Span);

    public static ScenarioImportParseResult ParseAndValidate(ReadOnlySpan<byte> utf8Bytes)
    {
        if (utf8Bytes.IsEmpty)
        {
            return ScenarioImportParseResult.Failure(
                ScenarioValidationErrorCode.EmptyPayload,
                "$",
                "Scenario JSON payload cannot be empty.");
        }

        if (utf8Bytes.Length > ScenarioLimits.MaxImportBytes)
        {
            return ScenarioImportParseResult.Failure(
                ScenarioValidationErrorCode.PayloadTooLarge,
                "$",
                $"Scenario JSON payload exceeds the {ScenarioLimits.MaxImportBytes}-byte limit.");
        }

        try
        {
            _ = StrictUtf8.GetCharCount(utf8Bytes);
        }
        catch (DecoderFallbackException)
        {
            return ScenarioImportParseResult.Failure(
                ScenarioValidationErrorCode.InvalidUtf8,
                "$",
                "Scenario payload is not valid UTF-8.");
        }

        if (utf8Bytes.Length >= 3 && utf8Bytes[0] == 0xEF && utf8Bytes[1] == 0xBB && utf8Bytes[2] == 0xBF)
        {
            return ScenarioImportParseResult.Failure(
                ScenarioValidationErrorCode.MalformedJson,
                "$",
                "Scenario JSON payload must not contain a UTF-8 BOM.");
        }

        var structuralError = ValidateJsonStructure(utf8Bytes);
        if (structuralError is not null)
        {
            return ScenarioImportParseResult.Failure(structuralError.Code, structuralError.Path, structuralError.Message);
        }

        var parseOutcome = ParseRootObject(utf8Bytes);
        if (!parseOutcome.IsSuccess)
        {
            return parseOutcome;
        }

        var definition = parseOutcome.Definition!;
        var semanticError = ValidateDefinition(definition);
        if (semanticError is not null)
        {
            return ScenarioImportParseResult.Failure(semanticError.Code, semanticError.Path, semanticError.Message);
        }

        // Hash ONLY after full validation succeeds.
        var sha256 = ScenarioCanonicalSerializer.ComputeContentSha256(definition);
        var scenarioRef = new ScenarioRef(definition.ScenarioId, definition.Version, sha256);
        return ScenarioImportParseResult.Success(scenarioRef, definition);
    }

    private static ScenarioValidationError? ValidateJsonStructure(ReadOnlySpan<byte> utf8Bytes)
    {
        var options = new JsonReaderOptions
        {
            MaxDepth = 64,
            CommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false
        };

        var reader = new Utf8JsonReader(utf8Bytes, options);
        var objectKeyStacks = new Stack<HashSet<string>>();
        var sawRoot = false;

        try
        {
            while (reader.Read())
            {
                if (reader.CurrentDepth > ScenarioLimits.MaxJsonDepth)
                {
                    return new ScenarioValidationError(
                        ScenarioValidationErrorCode.MaxDepthExceeded,
                        "$",
                        $"JSON nesting depth exceeds the maximum of {ScenarioLimits.MaxJsonDepth}.");
                }

                if (!sawRoot)
                {
                    sawRoot = true;
                    if (reader.TokenType != JsonTokenType.StartObject)
                    {
                        return new ScenarioValidationError(
                            ScenarioValidationErrorCode.InvalidType,
                            "$",
                            "Scenario JSON root must be an object.");
                    }
                }

                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject:
                        if (reader.CurrentDepth + 1 > ScenarioLimits.MaxJsonDepth)
                        {
                            return new ScenarioValidationError(
                                ScenarioValidationErrorCode.MaxDepthExceeded,
                                "$",
                                $"JSON nesting depth exceeds the maximum of {ScenarioLimits.MaxJsonDepth}.");
                        }

                        objectKeyStacks.Push(new HashSet<string>(StringComparer.Ordinal));
                        break;

                    case JsonTokenType.StartArray:
                        if (reader.CurrentDepth + 1 > ScenarioLimits.MaxJsonDepth)
                        {
                            return new ScenarioValidationError(
                                ScenarioValidationErrorCode.MaxDepthExceeded,
                                "$",
                                $"JSON nesting depth exceeds the maximum of {ScenarioLimits.MaxJsonDepth}.");
                        }

                        break;

                    case JsonTokenType.PropertyName:
                        var key = reader.GetString() ?? string.Empty;
                        if (objectKeyStacks.Count == 0 || !objectKeyStacks.Peek().Add(key))
                        {
                            return new ScenarioValidationError(
                                ScenarioValidationErrorCode.DuplicateProperty,
                                $"$.{key}",
                                $"Duplicate JSON property '{key}' is not allowed.");
                        }

                        break;

                    case JsonTokenType.EndObject:
                        if (objectKeyStacks.Count > 0)
                        {
                            objectKeyStacks.Pop();
                        }

                        if (objectKeyStacks.Count == 0 && reader.CurrentDepth == 0)
                        {
                            if (reader.Read())
                            {
                                return new ScenarioValidationError(
                                    ScenarioValidationErrorCode.MalformedJson,
                                    "$",
                                    "Unexpected trailing tokens after scenario JSON object.");
                            }

                            return null;
                        }

                        break;
                }
            }
        }
        catch (JsonException)
        {
            if (reader.CurrentDepth >= ScenarioLimits.MaxJsonDepth)
            {
                return new ScenarioValidationError(
                    ScenarioValidationErrorCode.MaxDepthExceeded,
                    "$",
                    $"JSON nesting depth exceeds the maximum of {ScenarioLimits.MaxJsonDepth}.");
            }

            return new ScenarioValidationError(
                ScenarioValidationErrorCode.MalformedJson,
                "$",
                "Scenario payload is not valid strict JSON.");
        }

        return sawRoot
            ? null
            : new ScenarioValidationError(
                ScenarioValidationErrorCode.EmptyPayload,
                "$",
                "Scenario JSON payload cannot be empty.");
    }

    private static ScenarioImportParseResult ParseRootObject(ReadOnlySpan<byte> utf8Bytes)
    {
        var reader = new Utf8JsonReader(
            utf8Bytes,
            new JsonReaderOptions
            {
                MaxDepth = ScenarioLimits.MaxJsonDepth,
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false
            });

        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return ScenarioImportParseResult.Failure(
                ScenarioValidationErrorCode.InvalidType,
                "$",
                "Scenario JSON root must be an object.");
        }

        int? schemaVersion = null;
        string? scenarioId = null;
        int? version = null;
        string? title = null;
        string? system = null;
        ScenarioMetadata? metadata = null;
        ScenarioBriefing? briefing = null;
        string? keeperGuide = null;
        string? initialSceneId = null;
        List<ScenarioPublicEventDefinition>? publicEvents = null;
        List<ScenarioSceneDefinition>? scenes = null;

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var propertyName = reader.GetString()!;
            reader.Read();

            switch (propertyName)
            {
                case "schemaVersion":
                    if (!TryReadStrictInt32(ref reader, "$.schemaVersion", out var parsedSchemaVersion, out var schemaErr))
                    {
                        return Failure(schemaErr!);
                    }

                    schemaVersion = parsedSchemaVersion;
                    break;

                case "scenarioId":
                    if (!TryReadRequiredString(ref reader, "$.scenarioId", out var parsedScenarioId, out var idErr))
                    {
                        return Failure(idErr!);
                    }

                    scenarioId = parsedScenarioId;
                    break;

                case "version":
                    if (!TryReadStrictInt32(ref reader, "$.version", out var parsedVersion, out var verErr))
                    {
                        return Failure(verErr!);
                    }

                    version = parsedVersion;
                    break;

                case "title":
                    if (!TryReadRequiredString(ref reader, "$.title", out var parsedTitle, out var titleErr))
                    {
                        return Failure(titleErr!);
                    }

                    title = parsedTitle;
                    break;

                case "system":
                    if (!TryReadRequiredString(ref reader, "$.system", out var parsedSystem, out var sysErr))
                    {
                        return Failure(sysErr!);
                    }

                    system = parsedSystem;
                    break;

                case "metadata":
                    if (reader.TokenType == JsonTokenType.Null)
                    {
                        metadata = ScenarioMetadata.Empty;
                        break;
                    }

                    if (!TryReadMetadata(ref reader, out var parsedMeta, out var metaErr))
                    {
                        return Failure(metaErr!);
                    }

                    metadata = parsedMeta;
                    break;

                case "briefing":
                    if (!TryReadBriefing(ref reader, out var parsedBriefing, out var briefingErr))
                    {
                        return Failure(briefingErr!);
                    }

                    briefing = parsedBriefing;
                    break;

                case "keeperGuide":
                    if (!TryReadOptionalString(ref reader, "$.keeperGuide", out var parsedGuide, out var guideErr))
                    {
                        return Failure(guideErr!);
                    }

                    keeperGuide = parsedGuide;
                    break;

                case "initialSceneId":
                    if (!TryReadRequiredString(ref reader, "$.initialSceneId", out var parsedInitScene, out var initErr))
                    {
                        return Failure(initErr!);
                    }

                    initialSceneId = parsedInitScene;
                    break;

                case "publicEvents":
                    if (!TryReadPublicEvents(ref reader, out var parsedEvents, out var eventsErr))
                    {
                        return Failure(eventsErr!);
                    }

                    publicEvents = parsedEvents;
                    break;

                case "scenes":
                    if (!TryReadScenes(ref reader, out var parsedScenes, out var scenesErr))
                    {
                        return Failure(scenesErr!);
                    }

                    scenes = parsedScenes;
                    break;

                default:
                    return ScenarioImportParseResult.Failure(
                        ScenarioValidationErrorCode.UnknownProperty,
                        $"$.{propertyName}",
                        $"Unknown scenario property '{propertyName}'.");
            }
        }

        if (!schemaVersion.HasValue)
        {
            return ScenarioImportParseResult.Failure(
                ScenarioValidationErrorCode.UnsupportedSchemaVersion,
                "$.schemaVersion",
                "Missing required 'schemaVersion'.");
        }

        if (schemaVersion.Value != ScenarioLimits.SchemaVersion)
        {
            return ScenarioImportParseResult.Failure(
                ScenarioValidationErrorCode.UnsupportedSchemaVersion,
                "$.schemaVersion",
                $"Unsupported schemaVersion {schemaVersion.Value}; expected {ScenarioLimits.SchemaVersion}.");
        }

        if (scenarioId is null)
        {
            return ScenarioImportParseResult.Failure(
                ScenarioValidationErrorCode.InvalidIdentifier,
                "$.scenarioId",
                "Missing required 'scenarioId'.");
        }

        if (!version.HasValue)
        {
            return ScenarioImportParseResult.Failure(
                ScenarioValidationErrorCode.InvalidVersion,
                "$.version",
                "Missing required 'version'.");
        }

        if (title is null)
        {
            return ScenarioImportParseResult.Failure(
                ScenarioValidationErrorCode.InvalidType,
                "$.title",
                "Missing required 'title'.");
        }

        if (system is null)
        {
            return ScenarioImportParseResult.Failure(
                ScenarioValidationErrorCode.UnsupportedSystem,
                "$.system",
                "Missing required 'system'.");
        }

        if (briefing is null)
        {
            return ScenarioImportParseResult.Failure(
                ScenarioValidationErrorCode.InvalidType,
                "$.briefing",
                "Missing required 'briefing'.");
        }

        if (initialSceneId is null)
        {
            return ScenarioImportParseResult.Failure(
                ScenarioValidationErrorCode.InvalidReference,
                "$.initialSceneId",
                "Missing required 'initialSceneId'.");
        }

        if (scenes is null)
        {
            return ScenarioImportParseResult.Failure(
                ScenarioValidationErrorCode.InvalidType,
                "$.scenes",
                "Missing required 'scenes'.");
        }

        var eventList = publicEvents ?? [];
        var seenEventIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < eventList.Count; i++)
        {
            var ev = eventList[i];
            if (!ScenarioIdentifiers.IsValidId(ev.EventId))
            {
                return ScenarioImportParseResult.Failure(
                    ScenarioValidationErrorCode.InvalidIdentifier,
                    $"$.publicEvents[{i}].eventId",
                    $"Invalid public event ID '{ev.EventId}'.");
            }

            if (!seenEventIds.Add(ev.EventId))
            {
                return ScenarioImportParseResult.Failure(
                    ScenarioValidationErrorCode.DuplicateIdentifier,
                    $"$.publicEvents[{i}].eventId",
                    $"Duplicate public event ID '{ev.EventId}'.");
            }
        }

        var seenSceneIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < scenes.Count; i++)
        {
            var scene = scenes[i];
            if (!ScenarioIdentifiers.IsValidId(scene.SceneId))
            {
                return ScenarioImportParseResult.Failure(
                    ScenarioValidationErrorCode.InvalidIdentifier,
                    $"$.scenes[{i}].sceneId",
                    $"Invalid scene ID '{scene.SceneId}'.");
            }

            if (!seenSceneIds.Add(scene.SceneId))
            {
                return ScenarioImportParseResult.Failure(
                    ScenarioValidationErrorCode.DuplicateIdentifier,
                    $"$.scenes[{i}].sceneId",
                    $"Duplicate scene ID '{scene.SceneId}'.");
            }
        }

        var definition = new ScenarioDefinition(
            schemaVersion.Value,
            scenarioId,
            version.Value,
            title,
            system,
            metadata ?? ScenarioMetadata.Empty,
            briefing,
            keeperGuide,
            initialSceneId,
            eventList,
            scenes);

        return ScenarioImportParseResult.Success(new ScenarioRef(scenarioId, version.Value, new string('0', 64)), definition);
    }

    private static bool TryReadMetadata(
        ref Utf8JsonReader reader,
        out ScenarioMetadata? metadata,
        out ScenarioValidationError? error)
    {
        metadata = null;
        error = null;
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            error = new ScenarioValidationError(
                ScenarioValidationErrorCode.InvalidType,
                "$.metadata",
                "'metadata' must be an object or null.");
            return false;
        }

        string? era = null;
        string? difficulty = null;
        List<string> themes = [];
        int? estimatedMinutes = null;
        List<string> recommendedSkills = [];

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = reader.GetString()!;
            reader.Read();

            switch (prop)
            {
                case "era":
                    if (!TryReadOptionalString(ref reader, "$.metadata.era", out era, out error))
                    {
                        return false;
                    }

                    break;

                case "difficulty":
                    if (!TryReadOptionalString(ref reader, "$.metadata.difficulty", out difficulty, out error))
                    {
                        return false;
                    }

                    break;

                case "themes":
                    if (!TryReadStringList(ref reader, "$.metadata.themes", ScenarioLimits.MaxMetadataThemes, out themes, out error))
                    {
                        return false;
                    }

                    break;

                case "estimatedMinutes":
                    if (reader.TokenType == JsonTokenType.Null)
                    {
                        estimatedMinutes = null;
                        break;
                    }

                    if (!TryReadStrictInt32(ref reader, "$.metadata.estimatedMinutes", out var mins, out error))
                    {
                        return false;
                    }

                    estimatedMinutes = mins;
                    break;

                case "recommendedSkills":
                    if (!TryReadStringList(
                            ref reader,
                            "$.metadata.recommendedSkills",
                            ScenarioLimits.MaxMetadataRecommendedSkills,
                            out recommendedSkills,
                            out error))
                    {
                        return false;
                    }

                    break;

                default:
                    error = new ScenarioValidationError(
                        ScenarioValidationErrorCode.UnknownProperty,
                        $"$.metadata.{prop}",
                        $"Unknown metadata property '{prop}'.");
                    return false;
            }
        }

        metadata = new ScenarioMetadata(era, difficulty, themes, estimatedMinutes, recommendedSkills);
        return true;
    }

    private static bool TryReadBriefing(
        ref Utf8JsonReader reader,
        out ScenarioBriefing? briefing,
        out ScenarioValidationError? error)
    {
        briefing = null;
        error = null;
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            error = new ScenarioValidationError(
                ScenarioValidationErrorCode.InvalidType,
                "$.briefing",
                "'briefing' must be an object.");
            return false;
        }

        string? subtitle = null;
        string? era = null;
        string? playerRole = null;
        string? premise = null;
        List<string>? knownFacts = null;
        List<string>? objectives = null;
        string? opening = null;
        string? contentNote = null;

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = reader.GetString()!;
            reader.Read();

            switch (prop)
            {
                case "subtitle":
                    if (!TryReadOptionalString(ref reader, "$.briefing.subtitle", out subtitle, out error))
                    {
                        return false;
                    }

                    break;

                case "era":
                    if (!TryReadOptionalString(ref reader, "$.briefing.era", out era, out error))
                    {
                        return false;
                    }

                    break;

                case "playerRole":
                    if (!TryReadRequiredString(ref reader, "$.briefing.playerRole", out playerRole, out error))
                    {
                        return false;
                    }

                    break;

                case "premise":
                    if (!TryReadRequiredString(ref reader, "$.briefing.premise", out premise, out error))
                    {
                        return false;
                    }

                    break;

                case "knownFacts":
                    if (!TryReadStringList(
                            ref reader,
                            "$.briefing.knownFacts",
                            ScenarioLimits.MaxBriefingKnownFacts,
                            out var parsedKnownFacts,
                            out error))
                    {
                        return false;
                    }

                    knownFacts = parsedKnownFacts;
                    break;

                case "objectives":
                    if (!TryReadStringList(
                            ref reader,
                            "$.briefing.objectives",
                            ScenarioLimits.MaxBriefingObjectives,
                            out var parsedObjectives,
                            out error))
                    {
                        return false;
                    }

                    objectives = parsedObjectives;
                    break;

                case "opening":
                    if (!TryReadRequiredString(ref reader, "$.briefing.opening", out opening, out error))
                    {
                        return false;
                    }

                    break;

                case "contentNote":
                    if (!TryReadOptionalString(ref reader, "$.briefing.contentNote", out contentNote, out error))
                    {
                        return false;
                    }

                    break;

                default:
                    error = new ScenarioValidationError(
                        ScenarioValidationErrorCode.UnknownProperty,
                        $"$.briefing.{prop}",
                        $"Unknown briefing property '{prop}'.");
                    return false;
            }
        }

        if (playerRole is null || premise is null || knownFacts is null || objectives is null || opening is null)
        {
            error = new ScenarioValidationError(
                ScenarioValidationErrorCode.InvalidType,
                "$.briefing",
                "Briefing requires 'playerRole', 'premise', 'knownFacts', 'objectives', and 'opening'.");
            return false;
        }

        briefing = new ScenarioBriefing(
            subtitle,
            era,
            playerRole,
            premise,
            knownFacts,
            objectives,
            opening,
            contentNote);
        return true;
    }

    private static bool TryReadPublicEvents(
        ref Utf8JsonReader reader,
        out List<ScenarioPublicEventDefinition>? events,
        out ScenarioValidationError? error)
    {
        events = null;
        error = null;
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            error = new ScenarioValidationError(
                ScenarioValidationErrorCode.InvalidType,
                "$.publicEvents",
                "'publicEvents' must be an array.");
            return false;
        }

        var list = new List<ScenarioPublicEventDefinition>();
        var index = 0;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (list.Count >= ScenarioLimits.MaxPublicEvents)
            {
                error = new ScenarioValidationError(
                    ScenarioValidationErrorCode.ListLimitExceeded,
                    "$.publicEvents",
                    $"Public events cannot exceed {ScenarioLimits.MaxPublicEvents}.");
                return false;
            }

            var itemPath = $"$.publicEvents[{index}]";
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                error = new ScenarioValidationError(
                    ScenarioValidationErrorCode.InvalidType,
                    itemPath,
                    "Each public event must be an object.");
                return false;
            }

            string? eventId = null;
            string? label = null;
            string? publicSummary = null;

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var prop = reader.GetString()!;
                reader.Read();
                switch (prop)
                {
                    case "eventId":
                        if (!TryReadRequiredString(ref reader, $"{itemPath}.eventId", out eventId, out error))
                        {
                            return false;
                        }

                        break;

                    case "label":
                        if (!TryReadRequiredString(ref reader, $"{itemPath}.label", out label, out error))
                        {
                            return false;
                        }

                        break;

                    case "publicSummary":
                        if (!TryReadRequiredString(ref reader, $"{itemPath}.publicSummary", out publicSummary, out error))
                        {
                            return false;
                        }

                        break;

                    default:
                        error = new ScenarioValidationError(
                            ScenarioValidationErrorCode.UnknownProperty,
                            $"{itemPath}.{prop}",
                            $"Unknown public event property '{prop}'.");
                        return false;
                }
            }

            if (eventId is null || label is null || publicSummary is null)
            {
                error = new ScenarioValidationError(
                    ScenarioValidationErrorCode.InvalidType,
                    itemPath,
                    "Public event requires 'eventId', 'label', and 'publicSummary'.");
                return false;
            }

            list.Add(new ScenarioPublicEventDefinition(eventId, label, publicSummary));
            index++;
        }

        events = list;
        return true;
    }

    private static bool TryReadScenes(
        ref Utf8JsonReader reader,
        out List<ScenarioSceneDefinition>? scenes,
        out ScenarioValidationError? error)
    {
        scenes = null;
        error = null;
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            error = new ScenarioValidationError(
                ScenarioValidationErrorCode.InvalidType,
                "$.scenes",
                "'scenes' must be an array.");
            return false;
        }

        var list = new List<ScenarioSceneDefinition>();
        var index = 0;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (list.Count >= ScenarioLimits.MaxScenes)
            {
                error = new ScenarioValidationError(
                    ScenarioValidationErrorCode.ListLimitExceeded,
                    "$.scenes",
                    $"Scene count cannot exceed {ScenarioLimits.MaxScenes}.");
                return false;
            }

            var itemPath = $"$.scenes[{index}]";
            if (!TryReadScene(ref reader, itemPath, out var scene, out error))
            {
                return false;
            }

            list.Add(scene!);
            index++;
        }

        scenes = list;
        return true;
    }

    private static bool TryReadScene(
        ref Utf8JsonReader reader,
        string path,
        out ScenarioSceneDefinition? scene,
        out ScenarioValidationError? error)
    {
        scene = null;
        error = null;
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            error = new ScenarioValidationError(
                ScenarioValidationErrorCode.InvalidType,
                path,
                "Each scene must be an object.");
            return false;
        }

        string? sceneId = null;
        string? title = null;
        string? publicDescription = null;
        bool isEnding = false;
        string? endingOutcome = null;
        string? endingSummary = null;
        List<ScenarioActionDefinition> actions = [];
        List<ScenarioExitDefinition> exits = [];
        List<ScenarioNpcDefinition> npcs = [];
        string? keeperNotes = null;

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = reader.GetString()!;
            reader.Read();

            switch (prop)
            {
                case "sceneId":
                    if (!TryReadRequiredString(ref reader, $"{path}.sceneId", out sceneId, out error))
                    {
                        return false;
                    }

                    break;

                case "title":
                    if (!TryReadRequiredString(ref reader, $"{path}.title", out title, out error))
                    {
                        return false;
                    }

                    break;

                case "publicDescription":
                    if (!TryReadRequiredString(ref reader, $"{path}.publicDescription", out publicDescription, out error))
                    {
                        return false;
                    }

                    break;

                case "isEnding":
                    if (reader.TokenType is not (JsonTokenType.True or JsonTokenType.False))
                    {
                        error = new ScenarioValidationError(
                            ScenarioValidationErrorCode.InvalidType,
                            $"{path}.isEnding",
                            "'isEnding' must be a boolean.");
                        return false;
                    }

                    isEnding = reader.GetBoolean();
                    break;

                case "endingOutcome":
                    if (!TryReadOptionalString(ref reader, $"{path}.endingOutcome", out endingOutcome, out error))
                    {
                        return false;
                    }

                    break;

                case "endingSummary":
                    if (!TryReadOptionalString(ref reader, $"{path}.endingSummary", out endingSummary, out error))
                    {
                        return false;
                    }

                    break;

                case "actions":
                    if (!TryReadActions(ref reader, $"{path}.actions", out actions, out error))
                    {
                        return false;
                    }

                    break;

                case "exits":
                    if (!TryReadExits(ref reader, $"{path}.exits", out exits, out error))
                    {
                        return false;
                    }

                    break;

                case "npcs":
                    if (!TryReadNpcs(ref reader, $"{path}.npcs", out npcs, out error))
                    {
                        return false;
                    }

                    break;

                case "keeperNotes":
                    if (!TryReadOptionalString(ref reader, $"{path}.keeperNotes", out keeperNotes, out error))
                    {
                        return false;
                    }

                    break;

                default:
                    error = new ScenarioValidationError(
                        ScenarioValidationErrorCode.UnknownProperty,
                        $"{path}.{prop}",
                        $"Unknown scene property '{prop}'.");
                    return false;
            }
        }

        if (sceneId is null || title is null || publicDescription is null)
        {
            error = new ScenarioValidationError(
                ScenarioValidationErrorCode.InvalidType,
                path,
                "Scene requires 'sceneId', 'title', and 'publicDescription'.");
            return false;
        }

        scene = new ScenarioSceneDefinition(
            sceneId,
            title,
            publicDescription,
            isEnding,
            endingOutcome,
            endingSummary,
            actions,
            exits,
            npcs,
            keeperNotes);
        return true;
    }

    private static bool TryReadActions(
        ref Utf8JsonReader reader,
        string path,
        out List<ScenarioActionDefinition> actions,
        out ScenarioValidationError? error)
    {
        actions = [];
        error = null;
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            error = new ScenarioValidationError(
                ScenarioValidationErrorCode.InvalidType,
                path,
                "'actions' must be an array.");
            return false;
        }

        var index = 0;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (actions.Count >= ScenarioLimits.MaxActionsPerScene)
            {
                error = new ScenarioValidationError(
                    ScenarioValidationErrorCode.ListLimitExceeded,
                    path,
                    $"Scene actions cannot exceed {ScenarioLimits.MaxActionsPerScene}.");
                return false;
            }

            var itemPath = $"{path}[{index}]";
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                error = new ScenarioValidationError(
                    ScenarioValidationErrorCode.InvalidType,
                    itemPath,
                    "Each action must be an object.");
                return false;
            }

            string? actionId = null;
            string? label = null;
            string? skillId = null;
            string? difficulty = null;
            ScenarioClueRewardDefinition? privateClueReward = null;
            string? grantsPublicEventId = null;

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var prop = reader.GetString()!;
                reader.Read();
                switch (prop)
                {
                    case "actionId":
                        if (!TryReadRequiredString(ref reader, $"{itemPath}.actionId", out actionId, out error))
                        {
                            return false;
                        }

                        break;

                    case "label":
                        if (!TryReadRequiredString(ref reader, $"{itemPath}.label", out label, out error))
                        {
                            return false;
                        }

                        break;

                    case "skillId":
                        if (!TryReadRequiredString(ref reader, $"{itemPath}.skillId", out skillId, out error))
                        {
                            return false;
                        }

                        break;

                    case "difficulty":
                        if (!TryReadRequiredString(ref reader, $"{itemPath}.difficulty", out difficulty, out error))
                        {
                            return false;
                        }

                        break;

                    case "privateClueReward":
                        if (reader.TokenType == JsonTokenType.Null)
                        {
                            privateClueReward = null;
                            break;
                        }

                        if (!TryReadClueReward(ref reader, $"{itemPath}.privateClueReward", out privateClueReward, out error))
                        {
                            return false;
                        }

                        break;

                    case "grantsPublicEventId":
                        if (!TryReadOptionalString(ref reader, $"{itemPath}.grantsPublicEventId", out grantsPublicEventId, out error))
                        {
                            return false;
                        }

                        break;

                    default:
                        error = new ScenarioValidationError(
                            ScenarioValidationErrorCode.UnknownProperty,
                            $"{itemPath}.{prop}",
                            $"Unknown action property '{prop}'.");
                        return false;
                }
            }

            if (actionId is null || label is null || skillId is null || difficulty is null)
            {
                error = new ScenarioValidationError(
                    ScenarioValidationErrorCode.InvalidType,
                    itemPath,
                    "Action requires 'actionId', 'label', 'skillId', and 'difficulty'.");
                return false;
            }

            actions.Add(new ScenarioActionDefinition(
                actionId,
                label,
                skillId,
                difficulty,
                privateClueReward,
                grantsPublicEventId));
            index++;
        }

        return true;
    }

    private static bool TryReadClueReward(
        ref Utf8JsonReader reader,
        string path,
        out ScenarioClueRewardDefinition? clueReward,
        out ScenarioValidationError? error)
    {
        clueReward = null;
        error = null;
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            error = new ScenarioValidationError(
                ScenarioValidationErrorCode.InvalidType,
                path,
                "'privateClueReward' must be an object or null.");
            return false;
        }

        string? clueId = null;
        string? title = null;
        string? text = null;

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = reader.GetString()!;
            reader.Read();
            switch (prop)
            {
                case "clueId":
                    if (!TryReadRequiredString(ref reader, $"{path}.clueId", out clueId, out error))
                    {
                        return false;
                    }

                    break;

                case "title":
                    if (!TryReadRequiredString(ref reader, $"{path}.title", out title, out error))
                    {
                        return false;
                    }

                    break;

                case "text":
                    if (!TryReadRequiredString(ref reader, $"{path}.text", out text, out error))
                    {
                        return false;
                    }

                    break;

                default:
                    error = new ScenarioValidationError(
                        ScenarioValidationErrorCode.UnknownProperty,
                        $"{path}.{prop}",
                        $"Unknown privateClueReward property '{prop}'.");
                    return false;
            }
        }

        if (clueId is null || title is null || text is null)
        {
            error = new ScenarioValidationError(
                ScenarioValidationErrorCode.InvalidType,
                path,
                "'privateClueReward' requires 'clueId', 'title', and 'text'.");
            return false;
        }

        clueReward = new ScenarioClueRewardDefinition(clueId, title, text);
        return true;
    }

    private static bool TryReadExits(
        ref Utf8JsonReader reader,
        string path,
        out List<ScenarioExitDefinition> exits,
        out ScenarioValidationError? error)
    {
        exits = [];
        error = null;
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            error = new ScenarioValidationError(
                ScenarioValidationErrorCode.InvalidType,
                path,
                "'exits' must be an array.");
            return false;
        }

        var index = 0;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (exits.Count >= ScenarioLimits.MaxExitsPerScene)
            {
                error = new ScenarioValidationError(
                    ScenarioValidationErrorCode.ListLimitExceeded,
                    path,
                    $"Scene exits cannot exceed {ScenarioLimits.MaxExitsPerScene}.");
                return false;
            }

            var itemPath = $"{path}[{index}]";
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                error = new ScenarioValidationError(
                    ScenarioValidationErrorCode.InvalidType,
                    itemPath,
                    "Each exit must be an object.");
                return false;
            }

            string? exitId = null;
            string? label = null;
            string? targetSceneId = null;
            List<string> requiredPublicEventIds = [];

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var prop = reader.GetString()!;
                reader.Read();
                switch (prop)
                {
                    case "exitId":
                        if (!TryReadRequiredString(ref reader, $"{itemPath}.exitId", out exitId, out error))
                        {
                            return false;
                        }

                        break;

                    case "label":
                        if (!TryReadRequiredString(ref reader, $"{itemPath}.label", out label, out error))
                        {
                            return false;
                        }

                        break;

                    case "targetSceneId":
                        if (!TryReadRequiredString(ref reader, $"{itemPath}.targetSceneId", out targetSceneId, out error))
                        {
                            return false;
                        }

                        break;

                    case "requiredPublicEventIds":
                        if (reader.TokenType == JsonTokenType.Null)
                        {
                            requiredPublicEventIds = [];
                            break;
                        }

                        if (!TryReadStringList(
                                ref reader,
                                $"{itemPath}.requiredPublicEventIds",
                                ScenarioLimits.MaxRequiredEventsPerExit,
                                out requiredPublicEventIds,
                                out error))
                        {
                            return false;
                        }

                        break;

                    default:
                        error = new ScenarioValidationError(
                            ScenarioValidationErrorCode.UnknownProperty,
                            $"{itemPath}.{prop}",
                            $"Unknown exit property '{prop}'.");
                        return false;
                }
            }

            if (exitId is null || label is null || targetSceneId is null)
            {
                error = new ScenarioValidationError(
                    ScenarioValidationErrorCode.InvalidType,
                    itemPath,
                    "Exit requires 'exitId', 'label', and 'targetSceneId'.");
                return false;
            }

            exits.Add(new ScenarioExitDefinition(exitId, label, targetSceneId, requiredPublicEventIds));
            index++;
        }

        return true;
    }

    private static bool TryReadNpcs(
        ref Utf8JsonReader reader,
        string path,
        out List<ScenarioNpcDefinition> npcs,
        out ScenarioValidationError? error)
    {
        npcs = [];
        error = null;
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            error = new ScenarioValidationError(
                ScenarioValidationErrorCode.InvalidType,
                path,
                "'npcs' must be an array.");
            return false;
        }

        var index = 0;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (npcs.Count >= ScenarioLimits.MaxNpcsPerScene)
            {
                error = new ScenarioValidationError(
                    ScenarioValidationErrorCode.ListLimitExceeded,
                    path,
                    $"Scene NPCs cannot exceed {ScenarioLimits.MaxNpcsPerScene}.");
                return false;
            }

            var itemPath = $"{path}[{index}]";
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                error = new ScenarioValidationError(
                    ScenarioValidationErrorCode.InvalidType,
                    itemPath,
                    "Each NPC must be an object.");
                return false;
            }

            string? npcId = null;
            string? name = null;
            string? publicDescriptor = null;
            string? attitude = null;
            string? keeperNotes = null;

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var prop = reader.GetString()!;
                reader.Read();
                switch (prop)
                {
                    case "npcId":
                        if (!TryReadRequiredString(ref reader, $"{itemPath}.npcId", out npcId, out error))
                        {
                            return false;
                        }

                        break;

                    case "name":
                        if (!TryReadRequiredString(ref reader, $"{itemPath}.name", out name, out error))
                        {
                            return false;
                        }

                        break;

                    case "publicDescriptor":
                        if (!TryReadRequiredString(ref reader, $"{itemPath}.publicDescriptor", out publicDescriptor, out error))
                        {
                            return false;
                        }

                        break;

                    case "attitude":
                        if (!TryReadOptionalString(ref reader, $"{itemPath}.attitude", out attitude, out error))
                        {
                            return false;
                        }

                        break;

                    case "keeperNotes":
                        if (!TryReadOptionalString(ref reader, $"{itemPath}.keeperNotes", out keeperNotes, out error))
                        {
                            return false;
                        }

                        break;

                    default:
                        error = new ScenarioValidationError(
                            ScenarioValidationErrorCode.UnknownProperty,
                            $"{itemPath}.{prop}",
                            $"Unknown NPC property '{prop}'.");
                        return false;
                }
            }

            if (npcId is null || name is null || publicDescriptor is null)
            {
                error = new ScenarioValidationError(
                    ScenarioValidationErrorCode.InvalidType,
                    itemPath,
                    "NPC requires 'npcId', 'name', and 'publicDescriptor'.");
                return false;
            }

            npcs.Add(new ScenarioNpcDefinition(npcId, name, publicDescriptor, attitude, keeperNotes));
            index++;
        }

        return true;
    }

    private static bool TryReadStringList(
        ref Utf8JsonReader reader,
        string path,
        int maxCount,
        out List<string> values,
        out ScenarioValidationError? error)
    {
        values = [];
        error = null;
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            error = new ScenarioValidationError(
                ScenarioValidationErrorCode.InvalidType,
                path,
                $"'{path}' must be an array of strings.");
            return false;
        }

        var index = 0;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (values.Count >= maxCount)
            {
                error = new ScenarioValidationError(
                    ScenarioValidationErrorCode.ListLimitExceeded,
                    path,
                    $"'{path}' cannot exceed {maxCount} items.");
                return false;
            }

            if (reader.TokenType != JsonTokenType.String)
            {
                error = new ScenarioValidationError(
                    ScenarioValidationErrorCode.InvalidType,
                    $"{path}[{index}]",
                    "Array item must be a string.");
                return false;
            }

            values.Add(reader.GetString()!);
            index++;
        }

        return true;
    }

    private static bool TryReadRequiredString(
        ref Utf8JsonReader reader,
        string path,
        out string? value,
        out ScenarioValidationError? error)
    {
        value = null;
        error = null;
        if (reader.TokenType != JsonTokenType.String)
        {
            error = new ScenarioValidationError(
                ScenarioValidationErrorCode.InvalidType,
                path,
                $"'{path}' must be a string.");
            return false;
        }

        value = reader.GetString();
        return true;
    }

    private static bool TryReadOptionalString(
        ref Utf8JsonReader reader,
        string path,
        out string? value,
        out ScenarioValidationError? error)
    {
        value = null;
        error = null;
        if (reader.TokenType == JsonTokenType.Null)
        {
            return true;
        }

        if (reader.TokenType != JsonTokenType.String)
        {
            error = new ScenarioValidationError(
                ScenarioValidationErrorCode.InvalidType,
                path,
                $"'{path}' must be a string or null.");
            return false;
        }

        value = reader.GetString();
        return true;
    }

    private static bool TryReadStrictInt32(
        ref Utf8JsonReader reader,
        string path,
        out int value,
        out ScenarioValidationError? error)
    {
        value = 0;
        error = null;
        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out value))
        {
            error = new ScenarioValidationError(
                ScenarioValidationErrorCode.InvalidType,
                path,
                $"'{path}' must be an exact 32-bit integer.");
            return false;
        }

        return true;
    }

    private static ScenarioValidationError? ValidateDefinition(ScenarioDefinition definition)
    {
        if (definition.SchemaVersion != ScenarioLimits.SchemaVersion)
        {
            return new ScenarioValidationError(
                ScenarioValidationErrorCode.UnsupportedSchemaVersion,
                "$.schemaVersion",
                $"Unsupported schemaVersion {definition.SchemaVersion}.");
        }

        if (!ScenarioIdentifiers.IsValidId(definition.ScenarioId))
        {
            return new ScenarioValidationError(
                ScenarioValidationErrorCode.InvalidIdentifier,
                "$.scenarioId",
                "scenarioId must be 1-80 ASCII letters, digits, '-' or '_'.");
        }

        if (definition.Version < 1 || definition.Version > ScenarioLimits.MaxVersion)
        {
            return new ScenarioValidationError(
                ScenarioValidationErrorCode.InvalidVersion,
                "$.version",
                $"version must be between 1 and {ScenarioLimits.MaxVersion}.");
        }

        if (!string.Equals(definition.System, ScenarioLimits.SupportedSystem, StringComparison.Ordinal))
        {
            return new ScenarioValidationError(
                ScenarioValidationErrorCode.UnsupportedSystem,
                "$.system",
                $"Unsupported rule system '{definition.System}'; expected '{ScenarioLimits.SupportedSystem}'.");
        }

        var error = ValidateRequiredText(definition.Title, "$.title", ScenarioLimits.MaxTitleLength, allowNewlines: false)
            ?? ValidateOptionalText(definition.KeeperGuide, "$.keeperGuide", ScenarioLimits.MaxKeeperGuideLength, allowNewlines: true)
            ?? ValidateMetadata(definition.Metadata)
            ?? ValidateBriefing(definition.Briefing);
        if (error is not null)
        {
            return error;
        }

        if (definition.PublicEvents.Count > ScenarioLimits.MaxPublicEvents)
        {
            return new ScenarioValidationError(
                ScenarioValidationErrorCode.ListLimitExceeded,
                "$.publicEvents",
                $"Public events cannot exceed {ScenarioLimits.MaxPublicEvents}.");
        }

        for (var i = 0; i < definition.PublicEvents.Count; i++)
        {
            var ev = definition.PublicEvents[i];
            error = ValidateRequiredText(ev.Label, $"$.publicEvents[{i}].label", ScenarioLimits.MaxShortTextLength, allowNewlines: false)
                ?? ValidateRequiredText(ev.PublicSummary, $"$.publicEvents[{i}].publicSummary", ScenarioLimits.MaxBriefingItemLength, allowNewlines: false);
            if (error is not null)
            {
                return error;
            }
        }

        if (definition.Scenes.Count == 0 || definition.Scenes.Count > ScenarioLimits.MaxScenes)
        {
            return new ScenarioValidationError(
                ScenarioValidationErrorCode.ListLimitExceeded,
                "$.scenes",
                $"Scenario must define between 1 and {ScenarioLimits.MaxScenes} scenes.");
        }

        if (!ScenarioIdentifiers.IsValidId(definition.InitialSceneId)
            || !definition.TryGetScene(definition.InitialSceneId, out var initialScene)
            || initialScene is null)
        {
            return new ScenarioValidationError(
                ScenarioValidationErrorCode.InvalidReference,
                "$.initialSceneId",
                $"initialSceneId '{definition.InitialSceneId}' does not match any scene.");
        }

        if (initialScene.IsEnding)
        {
            return new ScenarioValidationError(
                ScenarioValidationErrorCode.InvalidEndingConfiguration,
                "$.initialSceneId",
                "initialSceneId cannot point to an ending scene.");
        }

        var seenActionIds = new HashSet<string>(StringComparer.Ordinal);
        var seenClueIds = new HashSet<string>(StringComparer.Ordinal);
        var seenExitIds = new HashSet<string>(StringComparer.Ordinal);
        var endingCount = 0;
        var totalActions = 0;
        var totalExits = 0;
        var totalNpcs = 0;

        for (var sceneIndex = 0; sceneIndex < definition.Scenes.Count; sceneIndex++)
        {
            var scene = definition.Scenes[sceneIndex];
            var scenePath = $"$.scenes[{sceneIndex}]";

            error = ValidateRequiredText(scene.Title, $"{scenePath}.title", ScenarioLimits.MaxTitleLength, allowNewlines: false)
                ?? ValidateRequiredText(scene.PublicDescription, $"{scenePath}.publicDescription", ScenarioLimits.MaxLongTextLength, allowNewlines: true)
                ?? ValidateOptionalText(scene.KeeperNotes, $"{scenePath}.keeperNotes", ScenarioLimits.MaxLongTextLength, allowNewlines: true);
            if (error is not null)
            {
                return error;
            }

            if (scene.IsEnding)
            {
                endingCount++;
                if (endingCount > ScenarioLimits.MaxEndings)
                {
                    return new ScenarioValidationError(
                        ScenarioValidationErrorCode.ListLimitExceeded,
                        scenePath,
                        $"Ending count cannot exceed {ScenarioLimits.MaxEndings}.");
                }

                if (!ScenarioEndingOutcomes.IsSupported(scene.EndingOutcome))
                {
                    return new ScenarioValidationError(
                        ScenarioValidationErrorCode.InvalidEndingConfiguration,
                        $"{scenePath}.endingOutcome",
                        "Ending scene requires 'endingOutcome' of 'resolved', 'partial', or 'failure'.");
                }

                error = ValidateRequiredText(
                    scene.EndingSummary,
                    $"{scenePath}.endingSummary",
                    ScenarioLimits.MaxMediumTextLength,
                    allowNewlines: true);
                if (error is not null)
                {
                    return new ScenarioValidationError(
                        ScenarioValidationErrorCode.InvalidEndingConfiguration,
                        error.Path,
                        error.Message);
                }

                if (scene.Actions.Count > 0 || scene.Exits.Count > 0)
                {
                    return new ScenarioValidationError(
                        ScenarioValidationErrorCode.InvalidEndingConfiguration,
                        scenePath,
                        "Ending scene cannot define actions or exits.");
                }
            }
            else
            {
                if (scene.EndingOutcome is not null || scene.EndingSummary is not null)
                {
                    return new ScenarioValidationError(
                        ScenarioValidationErrorCode.InvalidEndingConfiguration,
                        scenePath,
                        "Non-ending scene cannot specify 'endingOutcome' or 'endingSummary'.");
                }

                if (scene.Exits.Count == 0)
                {
                    return new ScenarioValidationError(
                        ScenarioValidationErrorCode.NonTerminalDeadEnd,
                        $"{scenePath}.exits",
                        $"Non-ending scene '{scene.SceneId}' has no exits.");
                }
            }

            totalActions += scene.Actions.Count;
            if (totalActions > ScenarioLimits.MaxTotalActions)
            {
                return new ScenarioValidationError(
                    ScenarioValidationErrorCode.ListLimitExceeded,
                    $"{scenePath}.actions",
                    $"Total scenario actions cannot exceed {ScenarioLimits.MaxTotalActions}.");
            }

            for (var actionIndex = 0; actionIndex < scene.Actions.Count; actionIndex++)
            {
                var action = scene.Actions[actionIndex];
                var actionPath = $"{scenePath}.actions[{actionIndex}]";
                if (!ScenarioIdentifiers.IsValidId(action.ActionId))
                {
                    return new ScenarioValidationError(
                        ScenarioValidationErrorCode.InvalidIdentifier,
                        $"{actionPath}.actionId",
                        $"Invalid action ID '{action.ActionId}'.");
                }

                if (!seenActionIds.Add(action.ActionId))
                {
                    return new ScenarioValidationError(
                        ScenarioValidationErrorCode.DuplicateIdentifier,
                        $"{actionPath}.actionId",
                        $"Duplicate action ID '{action.ActionId}'.");
                }

                error = ValidateRequiredText(action.Label, $"{actionPath}.label", ScenarioLimits.MaxShortTextLength, allowNewlines: false);
                if (error is not null)
                {
                    return error;
                }

                if (!ScenarioSkillCatalog.IsValidSkillId(action.SkillId))
                {
                    return new ScenarioValidationError(
                        ScenarioValidationErrorCode.InvalidSkillId,
                        $"{actionPath}.skillId",
                        $"Action skillId '{action.SkillId}' is not a valid Single Player CoC 7e skill ID.");
                }

                if (!CheckDifficulty.IsSupported(action.Difficulty))
                {
                    return new ScenarioValidationError(
                        ScenarioValidationErrorCode.InvalidDifficulty,
                        $"{actionPath}.difficulty",
                        $"Action difficulty '{action.Difficulty}' must be 'regular', 'hard', or 'extreme'.");
                }

                if (action.PrivateClueReward is not null)
                {
                    var clue = action.PrivateClueReward;
                    if (!ScenarioIdentifiers.IsValidId(clue.ClueId))
                    {
                        return new ScenarioValidationError(
                            ScenarioValidationErrorCode.InvalidIdentifier,
                            $"{actionPath}.privateClueReward.clueId",
                            $"Invalid clue ID '{clue.ClueId}'.");
                    }

                    if (!seenClueIds.Add(clue.ClueId))
                    {
                        return new ScenarioValidationError(
                            ScenarioValidationErrorCode.DuplicateIdentifier,
                            $"{actionPath}.privateClueReward.clueId",
                            $"Duplicate clue ID '{clue.ClueId}'.");
                    }

                    error = ValidateRequiredText(clue.Title, $"{actionPath}.privateClueReward.title", ScenarioLimits.MaxShortTextLength, allowNewlines: false)
                        ?? ValidateRequiredText(clue.Text, $"{actionPath}.privateClueReward.text", ScenarioLimits.MaxMediumTextLength, allowNewlines: true);
                    if (error is not null)
                    {
                        return error;
                    }
                }

                if (action.GrantsPublicEventId is not null)
                {
                    if (!ScenarioIdentifiers.IsValidId(action.GrantsPublicEventId)
                        || !definition.TryGetPublicEvent(action.GrantsPublicEventId, out _))
                    {
                        return new ScenarioValidationError(
                            ScenarioValidationErrorCode.InvalidReference,
                            $"{actionPath}.grantsPublicEventId",
                            $"grantsPublicEventId '{action.GrantsPublicEventId}' does not reference a declared public event.");
                    }
                }
            }

            totalExits += scene.Exits.Count;
            if (totalExits > ScenarioLimits.MaxTotalExits)
            {
                return new ScenarioValidationError(
                    ScenarioValidationErrorCode.ListLimitExceeded,
                    $"{scenePath}.exits",
                    $"Total scenario exits cannot exceed {ScenarioLimits.MaxTotalExits}.");
            }

            for (var exitIndex = 0; exitIndex < scene.Exits.Count; exitIndex++)
            {
                var exit = scene.Exits[exitIndex];
                var exitPath = $"{scenePath}.exits[{exitIndex}]";
                if (!ScenarioIdentifiers.IsValidId(exit.ExitId))
                {
                    return new ScenarioValidationError(
                        ScenarioValidationErrorCode.InvalidIdentifier,
                        $"{exitPath}.exitId",
                        $"Invalid exit ID '{exit.ExitId}'.");
                }

                if (!seenExitIds.Add(exit.ExitId))
                {
                    return new ScenarioValidationError(
                        ScenarioValidationErrorCode.DuplicateIdentifier,
                        $"{exitPath}.exitId",
                        $"Duplicate exit ID '{exit.ExitId}'.");
                }

                error = ValidateRequiredText(exit.Label, $"{exitPath}.label", ScenarioLimits.MaxShortTextLength, allowNewlines: false);
                if (error is not null)
                {
                    return error;
                }

                if (!definition.TryGetScene(exit.TargetSceneId, out _))
                {
                    return new ScenarioValidationError(
                        ScenarioValidationErrorCode.InvalidReference,
                        $"{exitPath}.targetSceneId",
                        $"Exit targetSceneId '{exit.TargetSceneId}' does not match any scene.");
                }

                if (string.Equals(exit.TargetSceneId, scene.SceneId, StringComparison.Ordinal))
                {
                    return new ScenarioValidationError(
                        ScenarioValidationErrorCode.InvalidReference,
                        $"{exitPath}.targetSceneId",
                        $"Exit '{exit.ExitId}' cannot target its own scene '{scene.SceneId}'.");
                }

                var seenRequiredEvents = new HashSet<string>(StringComparer.Ordinal);
                for (var reqIndex = 0; reqIndex < exit.RequiredPublicEventIds.Count; reqIndex++)
                {
                    var reqEventId = exit.RequiredPublicEventIds[reqIndex];
                    if (!ScenarioIdentifiers.IsValidId(reqEventId)
                        || !definition.TryGetPublicEvent(reqEventId, out _))
                    {
                        return new ScenarioValidationError(
                            ScenarioValidationErrorCode.InvalidReference,
                            $"{exitPath}.requiredPublicEventIds[{reqIndex}]",
                            $"Exit prerequisite '{reqEventId}' must reference a declared public event ID.");
                    }

                    if (!seenRequiredEvents.Add(reqEventId))
                    {
                        return new ScenarioValidationError(
                            ScenarioValidationErrorCode.DuplicateIdentifier,
                            $"{exitPath}.requiredPublicEventIds[{reqIndex}]",
                            $"Duplicate prerequisite public event ID '{reqEventId}'.");
                    }
                }
            }

            totalNpcs += scene.Npcs.Count;
            if (totalNpcs > ScenarioLimits.MaxTotalNpcs)
            {
                return new ScenarioValidationError(
                    ScenarioValidationErrorCode.ListLimitExceeded,
                    $"{scenePath}.npcs",
                    $"Total scenario NPCs cannot exceed {ScenarioLimits.MaxTotalNpcs}.");
            }

            var seenNpcIdsInScene = new HashSet<string>(StringComparer.Ordinal);
            for (var npcIndex = 0; npcIndex < scene.Npcs.Count; npcIndex++)
            {
                var npc = scene.Npcs[npcIndex];
                var npcPath = $"{scenePath}.npcs[{npcIndex}]";
                if (!ScenarioIdentifiers.IsValidId(npc.NpcId))
                {
                    return new ScenarioValidationError(
                        ScenarioValidationErrorCode.InvalidIdentifier,
                        $"{npcPath}.npcId",
                        $"Invalid NPC ID '{npc.NpcId}'.");
                }

                if (!seenNpcIdsInScene.Add(npc.NpcId))
                {
                    return new ScenarioValidationError(
                        ScenarioValidationErrorCode.DuplicateIdentifier,
                        $"{npcPath}.npcId",
                        $"Duplicate NPC ID '{npc.NpcId}' in scene '{scene.SceneId}'.");
                }

                error = ValidateRequiredText(npc.Name, $"{npcPath}.name", ScenarioLimits.MaxShortTextLength, allowNewlines: false)
                    ?? ValidateRequiredText(npc.PublicDescriptor, $"{npcPath}.publicDescriptor", ScenarioLimits.MaxMediumTextLength, allowNewlines: true)
                    ?? ValidateOptionalText(npc.Attitude, $"{npcPath}.attitude", ScenarioLimits.MaxShortTextLength, allowNewlines: false)
                    ?? ValidateOptionalText(npc.KeeperNotes, $"{npcPath}.keeperNotes", ScenarioLimits.MaxLongTextLength, allowNewlines: true);
                if (error is not null)
                {
                    return error;
                }
            }
        }

        if (endingCount == 0)
        {
            return new ScenarioValidationError(
                ScenarioValidationErrorCode.InvalidEndingConfiguration,
                "$.scenes",
                "Scenario must declare at least one explicit ending scene.");
        }

        return ValidateGraph(definition);
    }

    private static ScenarioValidationError? ValidateMetadata(ScenarioMetadata metadata)
    {
        var error = ValidateOptionalText(metadata.Era, "$.metadata.era", ScenarioLimits.MaxShortTextLength, allowNewlines: false)
            ?? ValidateOptionalText(metadata.Difficulty, "$.metadata.difficulty", 40, allowNewlines: false);
        if (error is not null)
        {
            return error;
        }

        if (metadata.EstimatedMinutes.HasValue
            && (metadata.EstimatedMinutes.Value < ScenarioLimits.MinEstimatedMinutes
                || metadata.EstimatedMinutes.Value > ScenarioLimits.MaxEstimatedMinutes))
        {
            return new ScenarioValidationError(
                ScenarioValidationErrorCode.InvalidType,
                "$.metadata.estimatedMinutes",
                $"estimatedMinutes must be between {ScenarioLimits.MinEstimatedMinutes} and {ScenarioLimits.MaxEstimatedMinutes}.");
        }

        var seenThemes = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < metadata.Themes.Count; i++)
        {
            var theme = metadata.Themes[i];
            error = ValidateRequiredText(theme, $"$.metadata.themes[{i}]", 40, allowNewlines: false);
            if (error is not null)
            {
                return error;
            }

            if (!seenThemes.Add(theme))
            {
                return new ScenarioValidationError(
                    ScenarioValidationErrorCode.DuplicateIdentifier,
                    $"$.metadata.themes[{i}]",
                    $"Duplicate theme '{theme}'.");
            }
        }

        var seenSkills = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < metadata.RecommendedSkills.Count; i++)
        {
            var skillId = metadata.RecommendedSkills[i];
            if (!ScenarioSkillCatalog.IsValidSkillId(skillId))
            {
                return new ScenarioValidationError(
                    ScenarioValidationErrorCode.InvalidSkillId,
                    $"$.metadata.recommendedSkills[{i}]",
                    $"Recommended skill '{skillId}' is not a valid CoC 7e skill ID.");
            }

            if (!seenSkills.Add(skillId))
            {
                return new ScenarioValidationError(
                    ScenarioValidationErrorCode.DuplicateIdentifier,
                    $"$.metadata.recommendedSkills[{i}]",
                    $"Duplicate recommended skill '{skillId}'.");
            }
        }

        return null;
    }

    private static ScenarioValidationError? ValidateBriefing(ScenarioBriefing briefing)
    {
        var error = ValidateOptionalText(briefing.Subtitle, "$.briefing.subtitle", ScenarioLimits.MaxShortTextLength, allowNewlines: false)
            ?? ValidateOptionalText(briefing.Era, "$.briefing.era", ScenarioLimits.MaxTitleLength, allowNewlines: false)
            ?? ValidateRequiredText(briefing.PlayerRole, "$.briefing.playerRole", ScenarioLimits.MaxMediumTextLength, allowNewlines: true)
            ?? ValidateRequiredText(briefing.Premise, "$.briefing.premise", ScenarioLimits.MaxMediumTextLength, allowNewlines: true)
            ?? ValidateRequiredText(briefing.Opening, "$.briefing.opening", ScenarioLimits.MaxMediumTextLength, allowNewlines: true)
            ?? ValidateOptionalText(briefing.ContentNote, "$.briefing.contentNote", ScenarioLimits.MaxBriefingItemLength, allowNewlines: false);
        if (error is not null)
        {
            return error;
        }

        if (briefing.Objectives.Count == 0)
        {
            return new ScenarioValidationError(
                ScenarioValidationErrorCode.ListLimitExceeded,
                "$.briefing.objectives",
                "Briefing must include at least one objective.");
        }

        for (var i = 0; i < briefing.KnownFacts.Count; i++)
        {
            error = ValidateRequiredText(
                briefing.KnownFacts[i],
                $"$.briefing.knownFacts[{i}]",
                ScenarioLimits.MaxBriefingItemLength,
                allowNewlines: false);
            if (error is not null)
            {
                return error;
            }
        }

        for (var i = 0; i < briefing.Objectives.Count; i++)
        {
            error = ValidateRequiredText(
                briefing.Objectives[i],
                $"$.briefing.objectives[{i}]",
                ScenarioLimits.MaxBriefingItemLength,
                allowNewlines: false);
            if (error is not null)
            {
                return error;
            }
        }

        return null;
    }

    private static ScenarioValidationError? ValidateGraph(ScenarioDefinition definition)
    {
        // 1. Forward reachability from initialSceneId over all exits (cycles safe).
        var reachable = new HashSet<string>(StringComparer.Ordinal);
        var forwardQueue = new Queue<string>();
        reachable.Add(definition.InitialSceneId);
        forwardQueue.Enqueue(definition.InitialSceneId);

        while (forwardQueue.Count > 0)
        {
            var currentId = forwardQueue.Dequeue();
            if (!definition.TryGetScene(currentId, out var current) || current is null)
            {
                continue;
            }

            foreach (var exit in current.Exits)
            {
                if (reachable.Add(exit.TargetSceneId))
                {
                    forwardQueue.Enqueue(exit.TargetSceneId);
                }
            }
        }

        foreach (var scene in definition.Scenes)
        {
            if (!reachable.Contains(scene.SceneId))
            {
                return new ScenarioValidationError(
                    ScenarioValidationErrorCode.UnreachableScene,
                    "$.scenes",
                    $"Scene '{scene.SceneId}' is not reachable from initialSceneId '{definition.InitialSceneId}'.");
            }
        }

        // 2. Reverse reachability from endings over ALL exits (detects nonterminal dead-ends and inescapable cycles).
        var reverseAll = BuildReverseAdjacency(definition, unconditionalOnly: false);
        var canReachAnyEnding = ReverseBfsFromEndings(definition, reverseAll);
        foreach (var scene in definition.Scenes)
        {
            if (!scene.IsEnding && !canReachAnyEnding.Contains(scene.SceneId))
            {
                return new ScenarioValidationError(
                    ScenarioValidationErrorCode.NonTerminalDeadEnd,
                    "$.scenes",
                    $"Non-ending scene '{scene.SceneId}' cannot reach any explicit ending.");
            }
        }

        // 3. Fail-forward invariant: every non-ending scene (including initialSceneId) must have
        // an unconditional path to an ending without requiring any successful check / public event.
        var reverseUnconditional = BuildReverseAdjacency(definition, unconditionalOnly: true);
        var canReachEndingUnconditionally = ReverseBfsFromEndings(definition, reverseUnconditional);
        foreach (var scene in definition.Scenes)
        {
            if (!scene.IsEnding && !canReachEndingUnconditionally.Contains(scene.SceneId))
            {
                return new ScenarioValidationError(
                    ScenarioValidationErrorCode.FailForwardPathMissing,
                    "$.scenes",
                    $"Non-ending scene '{scene.SceneId}' lacks an unconditional fail-forward path to an ending.");
            }
        }

        return null;
    }

    private static Dictionary<string, List<string>> BuildReverseAdjacency(
        ScenarioDefinition definition,
        bool unconditionalOnly)
    {
        var reverse = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var scene in definition.Scenes)
        {
            foreach (var exit in scene.Exits)
            {
                if (unconditionalOnly && exit.RequiredPublicEventIds.Count > 0)
                {
                    continue;
                }

                if (!reverse.TryGetValue(exit.TargetSceneId, out var predecessors))
                {
                    predecessors = [];
                    reverse[exit.TargetSceneId] = predecessors;
                }

                predecessors.Add(scene.SceneId);
            }
        }

        return reverse;
    }

    private static HashSet<string> ReverseBfsFromEndings(
        ScenarioDefinition definition,
        Dictionary<string, List<string>> reverseAdjacency)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        foreach (var scene in definition.Scenes)
        {
            if (scene.IsEnding && visited.Add(scene.SceneId))
            {
                queue.Enqueue(scene.SceneId);
            }
        }

        while (queue.Count > 0)
        {
            var currentId = queue.Dequeue();
            if (!reverseAdjacency.TryGetValue(currentId, out var predecessors))
            {
                continue;
            }

            foreach (var predecessor in predecessors)
            {
                if (visited.Add(predecessor))
                {
                    queue.Enqueue(predecessor);
                }
            }
        }

        return visited;
    }

    private static ScenarioValidationError? ValidateRequiredText(
        string? value,
        string path,
        int maxLength,
        bool allowNewlines)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return new ScenarioValidationError(
                ScenarioValidationErrorCode.TextLimitExceeded,
                path,
                $"'{path}' must be non-empty plain text.");
        }

        return ValidateTextCore(value, path, maxLength, allowNewlines);
    }

    private static ScenarioValidationError? ValidateOptionalText(
        string? value,
        string path,
        int maxLength,
        bool allowNewlines)
    {
        if (value is null)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            return new ScenarioValidationError(
                ScenarioValidationErrorCode.TextLimitExceeded,
                path,
                $"Optional text field '{path}' must be null or non-whitespace plain text.");
        }

        return ValidateTextCore(value, path, maxLength, allowNewlines);
    }

    private static ScenarioValidationError? ValidateTextCore(
        string value,
        string path,
        int maxLength,
        bool allowNewlines)
    {
        if (value.Length > maxLength)
        {
            return new ScenarioValidationError(
                ScenarioValidationErrorCode.TextLimitExceeded,
                path,
                $"'{path}' exceeds maximum length of {maxLength} characters.");
        }

        foreach (var ch in value)
        {
            if (ch == '\n')
            {
                if (!allowNewlines)
                {
                    return new ScenarioValidationError(
                        ScenarioValidationErrorCode.UnsafeTextContent,
                        path,
                        $"Single-line field '{path}' cannot contain newline characters.");
                }

                continue;
            }

            if (ch < 0x20
                || ch == 0x7F
                || (ch >= '\u202A' && ch <= '\u202E')
                || (ch >= '\u2066' && ch <= '\u2069'))
            {
                return new ScenarioValidationError(
                    ScenarioValidationErrorCode.UnsafeTextContent,
                    path,
                    $"'{path}' contains disallowed control characters.");
            }
        }

        foreach (var fragment in ForbiddenExecutableFragments)
        {
            if (value.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                return new ScenarioValidationError(
                    ScenarioValidationErrorCode.UnsafeTextContent,
                    path,
                    $"'{path}' contains disallowed executable, HTML, or template syntax.");
            }
        }

        for (var i = 0; i < value.Length - 1; i++)
        {
            if (value[i] == '<')
            {
                var next = value[i + 1];
                if ((next >= 'a' && next <= 'z')
                    || (next >= 'A' && next <= 'Z')
                    || next is '/' or '!' or '?')
                {
                    return new ScenarioValidationError(
                        ScenarioValidationErrorCode.UnsafeTextContent,
                        path,
                        $"'{path}' contains disallowed HTML markup.");
                }
            }
        }

        return null;
    }

    private static ScenarioImportParseResult Failure(ScenarioValidationError error) =>
        ScenarioImportParseResult.Failure(error.Code, error.Path, error.Message);
}
