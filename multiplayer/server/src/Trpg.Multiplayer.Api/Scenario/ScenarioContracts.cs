using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

namespace Trpg.Multiplayer.Api.Scenario;

public static class ScenarioLimits
{
    public const int SchemaVersion = 1;
    public const string SupportedSystem = "coc7";
    public const int MaxImportBytes = 512 * 1024;
    public const int MaxJsonDepth = 24;

    public const int MinIdLength = 1;
    public const int MaxIdLength = 80;
    public const int Sha256HexLength = 64;
    public const int MaxVersion = 1_000_000;

    public const int MaxScenes = 64;
    public const int MaxEndings = 16;
    public const int MaxActionsPerScene = 16;
    public const int MaxTotalActions = 256;
    public const int MaxExitsPerScene = 12;
    public const int MaxTotalExits = 256;
    public const int MaxNpcsPerScene = 12;
    public const int MaxTotalNpcs = 256;
    public const int MaxPublicEvents = 32;
    public const int MaxRequiredEventsPerExit = 8;
    public const int MaxBriefingKnownFacts = 16;
    public const int MaxBriefingObjectives = 12;
    public const int MaxMetadataThemes = 8;
    public const int MaxMetadataRecommendedSkills = 12;
    public const int MinEstimatedMinutes = 10;
    public const int MaxEstimatedMinutes = 1440;

    public const int MaxTitleLength = 120;
    public const int MaxShortTextLength = 160;
    public const int MaxBriefingItemLength = 400;
    public const int MaxMediumTextLength = 1200;
    public const int MaxLongTextLength = 2400;
    public const int MaxKeeperGuideLength = 4000;

    public const int DefaultMaxDistinctScenarios = 64;
    public const int DefaultMaxVersionsPerScenario = 16;
    public const int DefaultMaxTotalPackages = 256;
    public const int DefaultMaxPinnedRooms = 512;

    public const int MaxTransitions = 256;
    public const int MaxTotalAttempts = 512;
}

public static class ScenarioEndingOutcomes
{
    public const string Resolved = "resolved";
    public const string Partial = "partial";
    public const string Failure = "failure";

    public static bool IsSupported(string? value) =>
        value is Resolved or Partial or Failure;
}

public sealed record ScenarioRef(
    [property: JsonPropertyName("scenarioId")] string ScenarioId,
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("contentSha256")] string ContentSha256)
{
    public static bool IsValid(ScenarioRef? value) =>
        value is not null
        && ScenarioIdentifiers.IsValidId(value.ScenarioId)
        && value.Version >= 1
        && value.Version <= ScenarioLimits.MaxVersion
        && ScenarioIdentifiers.IsValidLowerHexSha256(value.ContentSha256);
}

public static class ScenarioIdentifiers
{
    private static readonly HashSet<string> ForbiddenIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "__proto__",
        "prototype",
        "constructor"
    };

    public static bool IsValidId(string? value)
    {
        if (string.IsNullOrEmpty(value)
            || value.Length < ScenarioLimits.MinIdLength
            || value.Length > ScenarioLimits.MaxIdLength
            || ForbiddenIds.Contains(value))
        {
            return false;
        }

        foreach (var ch in value)
        {
            var isAllowed = (ch >= 'a' && ch <= 'z')
                || (ch >= 'A' && ch <= 'Z')
                || (ch >= '0' && ch <= '9')
                || ch == '-'
                || ch == '_';
            if (!isAllowed)
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsValidLowerHexSha256(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length != ScenarioLimits.Sha256HexLength)
        {
            return false;
        }

        foreach (var ch in value)
        {
            var isHex = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f');
            if (!isHex)
            {
                return false;
            }
        }

        return true;
    }
}

public sealed class ScenarioMetadata
{
    public ScenarioMetadata(
        string? era,
        string? difficulty,
        IEnumerable<string>? themes,
        int? estimatedMinutes,
        IEnumerable<string>? recommendedSkills)
    {
        Era = era;
        Difficulty = difficulty;
        Themes = new ReadOnlyCollection<string>((themes ?? []).ToArray());
        EstimatedMinutes = estimatedMinutes;
        RecommendedSkills = new ReadOnlyCollection<string>((recommendedSkills ?? []).ToArray());
    }

    public static ScenarioMetadata Empty { get; } = new(null, null, [], null, []);

    public string? Era { get; }

    public string? Difficulty { get; }

    public IReadOnlyList<string> Themes { get; }

    public int? EstimatedMinutes { get; }

    public IReadOnlyList<string> RecommendedSkills { get; }
}

public sealed class ScenarioBriefing
{
    public ScenarioBriefing(
        string? subtitle,
        string? era,
        string playerRole,
        string premise,
        IEnumerable<string> knownFacts,
        IEnumerable<string> objectives,
        string opening,
        string? contentNote)
    {
        Subtitle = subtitle;
        Era = era;
        PlayerRole = playerRole;
        Premise = premise;
        KnownFacts = new ReadOnlyCollection<string>((knownFacts ?? []).ToArray());
        Objectives = new ReadOnlyCollection<string>((objectives ?? []).ToArray());
        Opening = opening;
        ContentNote = contentNote;
    }

    public string? Subtitle { get; }

    public string? Era { get; }

    public string PlayerRole { get; }

    public string Premise { get; }

    public IReadOnlyList<string> KnownFacts { get; }

    public IReadOnlyList<string> Objectives { get; }

    public string Opening { get; }

    public string? ContentNote { get; }
}

public sealed record ScenarioPublicEventDefinition(
    string EventId,
    string Label,
    string PublicSummary);

public sealed record ScenarioNpcDefinition(
    string NpcId,
    string Name,
    string PublicDescriptor,
    string? Attitude,
    string? KeeperNotes);

public sealed record ScenarioClueRewardDefinition(
    string ClueId,
    string Title,
    string Text);

public sealed record ScenarioActionDefinition(
    string ActionId,
    string Label,
    string SkillId,
    string Difficulty,
    ScenarioClueRewardDefinition? PrivateClueReward,
    string? GrantsPublicEventId);

public sealed class ScenarioExitDefinition
{
    public ScenarioExitDefinition(
        string exitId,
        string label,
        string targetSceneId,
        IEnumerable<string>? requiredPublicEventIds)
    {
        ExitId = exitId;
        Label = label;
        TargetSceneId = targetSceneId;
        RequiredPublicEventIds = new ReadOnlyCollection<string>((requiredPublicEventIds ?? []).ToArray());
    }

    public string ExitId { get; }

    public string Label { get; }

    public string TargetSceneId { get; }

    public IReadOnlyList<string> RequiredPublicEventIds { get; }
}

public sealed class ScenarioSceneDefinition
{
    public ScenarioSceneDefinition(
        string sceneId,
        string title,
        string publicDescription,
        bool isEnding,
        string? endingOutcome,
        string? endingSummary,
        IEnumerable<ScenarioActionDefinition>? actions,
        IEnumerable<ScenarioExitDefinition>? exits,
        IEnumerable<ScenarioNpcDefinition>? npcs,
        string? keeperNotes)
    {
        SceneId = sceneId;
        Title = title;
        PublicDescription = publicDescription;
        IsEnding = isEnding;
        EndingOutcome = endingOutcome;
        EndingSummary = endingSummary;
        Actions = new ReadOnlyCollection<ScenarioActionDefinition>((actions ?? []).ToArray());
        Exits = new ReadOnlyCollection<ScenarioExitDefinition>((exits ?? []).ToArray());
        Npcs = new ReadOnlyCollection<ScenarioNpcDefinition>((npcs ?? []).ToArray());
        KeeperNotes = keeperNotes;
    }

    public string SceneId { get; }

    public string Title { get; }

    public string PublicDescription { get; }

    public bool IsEnding { get; }

    public string? EndingOutcome { get; }

    public string? EndingSummary { get; }

    public IReadOnlyList<ScenarioActionDefinition> Actions { get; }

    public IReadOnlyList<ScenarioExitDefinition> Exits { get; }

    public IReadOnlyList<ScenarioNpcDefinition> Npcs { get; }

    public string? KeeperNotes { get; }
}

public sealed class ScenarioDefinition
{
    private readonly IReadOnlyDictionary<string, ScenarioSceneDefinition> scenesById;
    private readonly IReadOnlyDictionary<string, ScenarioPublicEventDefinition> publicEventsById;

    public ScenarioDefinition(
        int schemaVersion,
        string scenarioId,
        int version,
        string title,
        string system,
        ScenarioMetadata metadata,
        ScenarioBriefing briefing,
        string? keeperGuide,
        string initialSceneId,
        IEnumerable<ScenarioPublicEventDefinition> publicEvents,
        IEnumerable<ScenarioSceneDefinition> scenes)
    {
        SchemaVersion = schemaVersion;
        ScenarioId = scenarioId;
        Version = version;
        Title = title;
        System = system;
        Metadata = metadata;
        Briefing = briefing;
        KeeperGuide = keeperGuide;
        InitialSceneId = initialSceneId;

        var eventArray = (publicEvents ?? []).ToArray();
        var sceneArray = (scenes ?? []).ToArray();
        PublicEvents = new ReadOnlyCollection<ScenarioPublicEventDefinition>(eventArray);
        Scenes = new ReadOnlyCollection<ScenarioSceneDefinition>(sceneArray);
        publicEventsById = new ReadOnlyDictionary<string, ScenarioPublicEventDefinition>(
            eventArray.ToDictionary(item => item.EventId, StringComparer.Ordinal));
        scenesById = new ReadOnlyDictionary<string, ScenarioSceneDefinition>(
            sceneArray.ToDictionary(item => item.SceneId, StringComparer.Ordinal));
    }

    public int SchemaVersion { get; }

    public string ScenarioId { get; }

    public int Version { get; }

    public string Title { get; }

    public string System { get; }

    public ScenarioMetadata Metadata { get; }

    public ScenarioBriefing Briefing { get; }

    public string? KeeperGuide { get; }

    public string InitialSceneId { get; }

    public IReadOnlyList<ScenarioPublicEventDefinition> PublicEvents { get; }

    public IReadOnlyList<ScenarioSceneDefinition> Scenes { get; }

    public bool TryGetScene(string? sceneId, out ScenarioSceneDefinition? scene)
    {
        if (sceneId is not null && scenesById.TryGetValue(sceneId, out var found))
        {
            scene = found;
            return true;
        }

        scene = null;
        return false;
    }

    public bool TryGetPublicEvent(string? eventId, out ScenarioPublicEventDefinition? publicEvent)
    {
        if (eventId is not null && publicEventsById.TryGetValue(eventId, out var found))
        {
            publicEvent = found;
            return true;
        }

        publicEvent = null;
        return false;
    }
}

public sealed record ScenarioPackage(
    ScenarioRef Ref,
    ScenarioDefinition Definition,
    DateTimeOffset ImportedAtUtc,
    Guid? ImportedByPlayerId);

public enum ScenarioValidationErrorCode
{
    EmptyPayload,
    PayloadTooLarge,
    InvalidUtf8,
    MalformedJson,
    MaxDepthExceeded,
    DuplicateProperty,
    UnknownProperty,
    InvalidType,
    UnsupportedSchemaVersion,
    UnsupportedSystem,
    InvalidIdentifier,
    InvalidVersion,
    TextLimitExceeded,
    UnsafeTextContent,
    ListLimitExceeded,
    DuplicateIdentifier,
    InvalidReference,
    InvalidSkillId,
    InvalidDifficulty,
    InvalidEndingConfiguration,
    UnreachableScene,
    NonTerminalDeadEnd,
    FailForwardPathMissing
}

public sealed record ScenarioValidationError(
    ScenarioValidationErrorCode Code,
    string Path,
    string Message);

public sealed class ScenarioImportParseResult
{
    private ScenarioImportParseResult(
        ScenarioRef? scenarioRef,
        ScenarioDefinition? definition,
        ScenarioValidationError? error)
    {
        Ref = scenarioRef;
        Definition = definition;
        Error = error;
    }

    public ScenarioRef? Ref { get; }

    public ScenarioDefinition? Definition { get; }

    public ScenarioValidationError? Error { get; }

    public bool IsSuccess => Error is null;

    public static ScenarioImportParseResult Success(ScenarioRef scenarioRef, ScenarioDefinition definition) =>
        new(scenarioRef, definition, null);

    public static ScenarioImportParseResult Failure(
        ScenarioValidationErrorCode code,
        string path,
        string message) =>
        new(null, null, new ScenarioValidationError(code, path, message));
}

public enum ScenarioCatalogErrorCode
{
    Unauthorized,
    HostRequired,
    ValidationFailed,
    VersionConflict,
    CatalogCapacityReached,
    ScenarioNotFound,
    ContentHashMismatch,
    RoomAlreadyPinned,
    InvalidScenarioRef
}

public sealed record ScenarioCatalogError(
    ScenarioCatalogErrorCode Code,
    ScenarioValidationError? ValidationError = null);

public sealed class ScenarioCatalogResult<T>
{
    private ScenarioCatalogResult(T? value, ScenarioCatalogError? error, bool wasAlreadyPresent)
    {
        Value = value;
        Error = error;
        WasAlreadyPresent = wasAlreadyPresent;
    }

    public T? Value { get; }

    public ScenarioCatalogError? Error { get; }

    public bool WasAlreadyPresent { get; }

    public bool IsSuccess => Error is null;

    public static ScenarioCatalogResult<T> Success(T value, bool wasAlreadyPresent = false) =>
        new(value, null, wasAlreadyPresent);

    public static ScenarioCatalogResult<T> Failure(
        ScenarioCatalogErrorCode code,
        ScenarioValidationError? validationError = null) =>
        new(default, new ScenarioCatalogError(code, validationError), false);
}

// Public & Author-Preview DTOs (NEVER contain keeperGuide, keeperNotes, or private clue text).

public sealed record ScenarioMetadataSnapshot(
    [property: JsonPropertyName("era")] string? Era,
    [property: JsonPropertyName("difficulty")] string? Difficulty,
    [property: JsonPropertyName("themes")] IReadOnlyList<string> Themes,
    [property: JsonPropertyName("estimatedMinutes")] int? EstimatedMinutes,
    [property: JsonPropertyName("recommendedSkills")] IReadOnlyList<string> RecommendedSkills);

public sealed record ScenarioBriefingSnapshot(
    [property: JsonPropertyName("subtitle")] string? Subtitle,
    [property: JsonPropertyName("era")] string? Era,
    [property: JsonPropertyName("playerRole")] string PlayerRole,
    [property: JsonPropertyName("premise")] string Premise,
    [property: JsonPropertyName("knownFacts")] IReadOnlyList<string> KnownFacts,
    [property: JsonPropertyName("objectives")] IReadOnlyList<string> Objectives,
    [property: JsonPropertyName("opening")] string Opening,
    [property: JsonPropertyName("contentNote")] string? ContentNote);

public sealed record ScenarioPublicSummary(
    [property: JsonPropertyName("ref")] ScenarioRef Ref,
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("system")] string System,
    [property: JsonPropertyName("metadata")] ScenarioMetadataSnapshot Metadata,
    [property: JsonPropertyName("briefing")] ScenarioBriefingSnapshot Briefing,
    [property: JsonPropertyName("sceneCount")] int SceneCount,
    [property: JsonPropertyName("endingCount")] int EndingCount);

public sealed record ScenarioAuthorActionSummary(
    [property: JsonPropertyName("actionId")] string ActionId,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("skillId")] string SkillId,
    [property: JsonPropertyName("runtimeCheckKey")] string RuntimeCheckKey,
    [property: JsonPropertyName("difficulty")] string Difficulty,
    [property: JsonPropertyName("hasPrivateClueReward")] bool HasPrivateClueReward,
    [property: JsonPropertyName("grantsPublicEventId")] string? GrantsPublicEventId);

public sealed record ScenarioAuthorExitSummary(
    [property: JsonPropertyName("exitId")] string ExitId,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("targetSceneId")] string TargetSceneId,
    [property: JsonPropertyName("requiredPublicEventIds")] IReadOnlyList<string> RequiredPublicEventIds);

public sealed record ScenarioAuthorNpcSummary(
    [property: JsonPropertyName("npcId")] string NpcId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("publicDescriptor")] string PublicDescriptor,
    [property: JsonPropertyName("attitude")] string? Attitude,
    [property: JsonPropertyName("hasKeeperNotes")] bool HasKeeperNotes);

public sealed record ScenarioAuthorSceneSummary(
    [property: JsonPropertyName("sceneId")] string SceneId,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("isEnding")] bool IsEnding,
    [property: JsonPropertyName("endingOutcome")] string? EndingOutcome,
    [property: JsonPropertyName("hasKeeperNotes")] bool HasKeeperNotes,
    [property: JsonPropertyName("actions")] IReadOnlyList<ScenarioAuthorActionSummary> Actions,
    [property: JsonPropertyName("exits")] IReadOnlyList<ScenarioAuthorExitSummary> Exits,
    [property: JsonPropertyName("npcs")] IReadOnlyList<ScenarioAuthorNpcSummary> Npcs);

public sealed record ScenarioAuthorImportPreview(
    [property: JsonPropertyName("ref")] ScenarioRef Ref,
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
    [property: JsonPropertyName("wasAlreadyPresent")] bool WasAlreadyPresent,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("system")] string System,
    [property: JsonPropertyName("initialSceneId")] string InitialSceneId,
    [property: JsonPropertyName("hasKeeperGuide")] bool HasKeeperGuide,
    [property: JsonPropertyName("metadata")] ScenarioMetadataSnapshot Metadata,
    [property: JsonPropertyName("briefing")] ScenarioBriefingSnapshot Briefing,
    [property: JsonPropertyName("sceneCount")] int SceneCount,
    [property: JsonPropertyName("endingCount")] int EndingCount,
    [property: JsonPropertyName("actionCount")] int ActionCount,
    [property: JsonPropertyName("exitCount")] int ExitCount,
    [property: JsonPropertyName("publicEventCount")] int PublicEventCount,
    [property: JsonPropertyName("privateClueCount")] int PrivateClueCount,
    [property: JsonPropertyName("scenes")] IReadOnlyList<ScenarioAuthorSceneSummary> Scenes);

// Viewer runtime projection DTOs (strictly current scene public facts, unlocked exits, own clues/attempts).

public sealed record ScenarioViewerNpcSnapshot(
    [property: JsonPropertyName("npcId")] string NpcId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("publicDescriptor")] string PublicDescriptor,
    [property: JsonPropertyName("attitude")] string? Attitude);

public sealed record ScenarioViewerActionSnapshot(
    [property: JsonPropertyName("actionId")] string ActionId,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("skillId")] string SkillId,
    [property: JsonPropertyName("runtimeCheckKey")] string RuntimeCheckKey,
    [property: JsonPropertyName("difficulty")] string Difficulty);

public sealed record ScenarioViewerExitSnapshot(
    [property: JsonPropertyName("exitId")] string ExitId,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("targetSceneId")] string TargetSceneId);

public sealed record ScenarioPublicEventSnapshot(
    [property: JsonPropertyName("eventId")] string EventId,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("publicSummary")] string PublicSummary);

public sealed record ScenarioViewerClueSnapshot(
    [property: JsonPropertyName("clueId")] string ClueId,
    [property: JsonPropertyName("sceneId")] string SceneId,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("sourceCheckId")] Guid SourceCheckId);

public sealed record ScenarioViewerAttemptSnapshot(
    [property: JsonPropertyName("sceneId")] string SceneId,
    [property: JsonPropertyName("actionId")] string ActionId,
    [property: JsonPropertyName("actionLabel")] string ActionLabel,
    [property: JsonPropertyName("characterId")] Guid CharacterId,
    [property: JsonPropertyName("checkId")] Guid CheckId,
    [property: JsonPropertyName("skillId")] string SkillId,
    [property: JsonPropertyName("runtimeCheckKey")] string RuntimeCheckKey,
    [property: JsonPropertyName("difficulty")] string Difficulty,
    [property: JsonPropertyName("target")] int Target,
    [property: JsonPropertyName("roll")] int Roll,
    [property: JsonPropertyName("successLevel")] string SuccessLevel,
    [property: JsonPropertyName("passed")] bool Passed,
    [property: JsonPropertyName("progressionRevision")] long ProgressionRevision);

public sealed record ScenarioViewerSceneSnapshot(
    [property: JsonPropertyName("sceneId")] string SceneId,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("publicDescription")] string PublicDescription,
    [property: JsonPropertyName("isEnding")] bool IsEnding,
    [property: JsonPropertyName("endingOutcome")] string? EndingOutcome,
    [property: JsonPropertyName("endingSummary")] string? EndingSummary,
    [property: JsonPropertyName("npcs")] IReadOnlyList<ScenarioViewerNpcSnapshot> Npcs);

public sealed record ScenarioViewerProjection(
    [property: JsonPropertyName("scenarioRef")] ScenarioRef ScenarioRef,
    [property: JsonPropertyName("scenarioTitle")] string ScenarioTitle,
    [property: JsonPropertyName("briefing")] ScenarioBriefingSnapshot Briefing,
    [property: JsonPropertyName("progressionRevision")] long ProgressionRevision,
    [property: JsonPropertyName("transitionCount")] long TransitionCount,
    [property: JsonPropertyName("currentScene")] ScenarioViewerSceneSnapshot CurrentScene,
    [property: JsonPropertyName("availableActions")] IReadOnlyList<ScenarioViewerActionSnapshot> AvailableActions,
    [property: JsonPropertyName("availableExits")] IReadOnlyList<ScenarioViewerExitSnapshot> AvailableExits,
    [property: JsonPropertyName("triggeredPublicEvents")] IReadOnlyList<ScenarioPublicEventSnapshot> TriggeredPublicEvents,
    [property: JsonPropertyName("viewerLastAttempt")] ScenarioViewerAttemptSnapshot? ViewerLastAttempt,
    [property: JsonPropertyName("viewerDiscoveredClues")] IReadOnlyList<ScenarioViewerClueSnapshot> ViewerDiscoveredClues);
