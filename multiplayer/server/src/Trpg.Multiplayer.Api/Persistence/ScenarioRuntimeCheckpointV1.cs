using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Scenario;

namespace Trpg.Multiplayer.Api.Persistence;

internal sealed class ScenarioRuntimeCheckpointV1
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public ScenarioRuntimeCheckpointV1(
        int sectionVersion,
        string canonicalDefinition,
        string currentSceneId,
        long transitionCount,
        long progressionRevision,
        IReadOnlyList<ScenarioActionAttemptRecord> attempts,
        IReadOnlyList<ScenarioDiscoveredClueRecord> ownerClues,
        IReadOnlyList<string> triggeredPublicEventIds)
    {
        SectionVersion = sectionVersion;
        CanonicalDefinition = canonicalDefinition;
        CurrentSceneId = currentSceneId;
        TransitionCount = transitionCount;
        ProgressionRevision = progressionRevision;
        Attempts = Array.AsReadOnly(attempts?.ToArray() ?? throw new JsonException());
        OwnerClues = Array.AsReadOnly(ownerClues?.ToArray() ?? throw new JsonException());
        TriggeredPublicEventIds = Array.AsReadOnly(triggeredPublicEventIds?.ToArray() ?? throw new JsonException());
    }

    public int SectionVersion { get; }
    public string CanonicalDefinition { get; }
    public string CurrentSceneId { get; }
    public long TransitionCount { get; }
    public long ProgressionRevision { get; }
    public IReadOnlyList<ScenarioActionAttemptRecord> Attempts { get; }
    public IReadOnlyList<ScenarioDiscoveredClueRecord> OwnerClues { get; }
    public IReadOnlyList<string> TriggeredPublicEventIds { get; }

    internal static ScenarioRuntimeCheckpointV1 Capture(ScenarioGameState scenario)
    {
        var state = scenario.Progression;
        return new(1, Encoding.UTF8.GetString(ScenarioCanonicalSerializer.SerializeCanonicalUtf8(scenario.Package.Definition)),
            state.CurrentSceneId, state.TransitionCount, state.ProgressionRevision,
            state.Attempts, state.DiscoveredClues, state.TriggeredPublicEventIds);
    }

    internal ScenarioGameState Restore(DateTimeOffset importedAtUtc)
    {
        // The adapter validates the canonical definition, its hash and all progression records first.
        var parsed = ScenarioJsonImporter.ParseAndValidate(CanonicalDefinition);
        var reference = parsed.Ref!;
        var package = new ScenarioPackage(reference, parsed.Definition!, importedAtUtc, ImportedByPlayerId: null);
        var progression = new ScenarioProgressionState(reference, CurrentSceneId, TransitionCount,
            ProgressionRevision, Attempts, OwnerClues, TriggeredPublicEventIds);
        return new(package, progression);
    }

    internal void Write(Utf8JsonWriter writer) =>
        writer.WriteRawValue(JsonSerializer.SerializeToUtf8Bytes(this, JsonOptions));

    internal static ScenarioRuntimeCheckpointV1 Read(ref Utf8JsonReader reader)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var raw = document.RootElement.GetRawText();
        var result = JsonSerializer.Deserialize<ScenarioRuntimeCheckpointV1>(raw, JsonOptions) ?? throw new JsonException();
        // A single canonical encoding also rejects duplicated or omitted properties.
        return raw == JsonSerializer.Serialize(result, JsonOptions) ? result : throw new JsonException();
    }

    internal bool IsValid(CheckpointEnvelope envelope, IReadOnlyDictionary<Guid, Guid> owners)
    {
        if (SectionVersion != 1 || envelope.ScenarioRef is not { } pinned
            || string.IsNullOrEmpty(CanonicalDefinition)
            || Attempts.Count > ScenarioLimits.MaxTotalAttempts
            || OwnerClues.Count > Attempts.Count
            || TransitionCount is < 0 or > ScenarioLimits.MaxTransitions
            || ProgressionRevision != 1 + TransitionCount + Attempts.Count
            || ProgressionRevision > envelope.GameRevision)
        {
            return false;
        }

        var parsed = ScenarioJsonImporter.ParseAndValidate(CanonicalDefinition);
        if (parsed.Ref != new ScenarioRef(pinned.ScenarioId, pinned.Version, pinned.ContentSha256)
            || parsed.Definition is not { } definition
            || !definition.TryGetScene(CurrentSceneId, out _)
            || (TransitionCount == 0 && CurrentSceneId != definition.InitialSceneId)
            || CanonicalDefinition != Encoding.UTF8.GetString(ScenarioCanonicalSerializer.SerializeCanonicalUtf8(definition)))
        {
            return false;
        }

        var expectedClues = new List<ScenarioDiscoveredClueRecord>();
        var expectedEvents = new List<string>();
        var ownedClues = new HashSet<(Guid, string)>();
        var attempted = new HashSet<(Guid, string, string)>();
        var checks = new HashSet<Guid>();
        var events = new HashSet<string>(StringComparer.Ordinal);
        var resolutionEngine = new CocCheckResolutionEngine();
        long lastAttemptRevision = 1;
        foreach (var attempt in Attempts)
        {
            if (attempt is null || !owners.TryGetValue(attempt.CharacterId, out var owner) || owner != attempt.PlayerId
                || !definition.TryGetScene(attempt.SceneId, out var scene) || scene is null
                || !attempted.Add((owner, attempt.SceneId, attempt.ActionId))
                || attempt.SourceCheckId == Guid.Empty || !checks.Add(attempt.SourceCheckId)
                || attempt.ProgressionRevision <= lastAttemptRevision || attempt.ProgressionRevision > ProgressionRevision
                || !CheckpointValidator.IsUtc(attempt.RecordedAtUtc)
                || attempt.Target is < 1 or > 100 || attempt.Roll is < 1 or > 100)
            {
                return false;
            }

            var action = scene.Actions.SingleOrDefault(item => item.ActionId == attempt.ActionId);
            if (action is null || attempt.SkillId != action.SkillId || attempt.Difficulty != action.Difficulty
                || attempt.RuntimeCheckKey != ScenarioSkillCatalog.ToRuntimeCheckKey(action.SkillId))
            {
                return false;
            }

            var resolved = resolutionEngine.Resolve(new CheckResolutionInput(attempt.Target, action.Difficulty, 0, 0, attempt.Roll));
            if (resolved.Passed != attempt.Passed || resolved.SuccessLevel != attempt.SuccessLevel)
            {
                return false;
            }

            lastAttemptRevision = attempt.ProgressionRevision;
            if (attempt.Passed && action.PrivateClueReward is { } reward && ownedClues.Add((owner, reward.ClueId)))
            {
                expectedClues.Add(new(owner, attempt.CharacterId, attempt.SceneId, attempt.ActionId,
                    reward.ClueId, reward.Title, reward.Text, attempt.SourceCheckId, attempt.ProgressionRevision,
                    attempt.RecordedAtUtc));
            }

            if (attempt.Passed && action.GrantsPublicEventId is { } eventId && events.Add(eventId))
            {
                expectedEvents.Add(eventId);
            }
        }

        return expectedClues.SequenceEqual(OwnerClues) && expectedEvents.SequenceEqual(TriggeredPublicEventIds);
    }
}
