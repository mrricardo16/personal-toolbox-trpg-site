using System.Collections.ObjectModel;
using Trpg.Multiplayer.Api.Gameplay;

namespace Trpg.Multiplayer.Api.Scenario;

public sealed record ScenarioActionAttemptRecord(
    Guid PlayerId,
    Guid CharacterId,
    string SceneId,
    string ActionId,
    Guid SourceCheckId,
    string SkillId,
    string RuntimeCheckKey,
    string Difficulty,
    int Target,
    int Roll,
    string SuccessLevel,
    bool Passed,
    long ProgressionRevision,
    DateTimeOffset RecordedAtUtc);

public sealed record ScenarioDiscoveredClueRecord(
    Guid OwnerPlayerId,
    Guid CharacterId,
    string SceneId,
    string ActionId,
    string ClueId,
    string Title,
    string Text,
    Guid SourceCheckId,
    long ProgressionRevision,
    DateTimeOffset DiscoveredAtUtc);

/// <summary>
/// Server-authoritative check outcome supplied to ScenarioProgressionEngine.
/// Never rolls dice and never accepts client-claimed outcomes.
/// </summary>
public sealed record ScenarioServerCheckOutcome(
    Guid CheckId,
    Guid PlayerId,
    Guid CharacterId,
    string RuntimeCheckKey,
    string Difficulty,
    int Target,
    int Roll,
    string SuccessLevel,
    bool Passed,
    DateTimeOffset ResolvedAtUtc);

/// <summary>
/// Adapts the existing multiplayer server check contracts (GameCheckRecord + CheckResolutionResult)
/// into a validated ScenarioServerCheckOutcome for parent integration.
/// </summary>
public static class ScenarioCheckOutcomeAdapter
{
    public static bool TryFromServerCheck(
        GameCheckRecord? checkRecord,
        CheckResolutionResult? resolution,
        out ScenarioServerCheckOutcome? outcome)
    {
        outcome = null;
        if (checkRecord is null
            || resolution is null
            || checkRecord.CheckId == Guid.Empty
            || checkRecord.PlayerId == Guid.Empty
            || checkRecord.CharacterId == Guid.Empty
            || string.IsNullOrWhiteSpace(checkRecord.CheckKey)
            || !CheckDifficulty.IsSupported(resolution.Difficulty)
            || checkRecord.Target is < 1 or > 100
            || checkRecord.Roll is < 1 or > 100
            || checkRecord.Target != resolution.Target
            || checkRecord.Roll != resolution.Roll
            || checkRecord.Passed != resolution.Passed
            || !string.Equals(checkRecord.SuccessLevel, resolution.SuccessLevel, StringComparison.Ordinal))
        {
            return false;
        }

        outcome = new ScenarioServerCheckOutcome(
            checkRecord.CheckId,
            checkRecord.PlayerId,
            checkRecord.CharacterId,
            checkRecord.CheckKey,
            resolution.Difficulty,
            resolution.Target,
            resolution.Roll,
            resolution.SuccessLevel,
            resolution.Passed,
            checkRecord.CreatedAt);
        return true;
    }

    public static ScenarioServerCheckOutcome FromServerCheck(
        GameCheckRecord checkRecord,
        CheckResolutionResult resolution)
    {
        if (!TryFromServerCheck(checkRecord, resolution, out var outcome) || outcome is null)
        {
            throw new ArgumentException("Server check record and check resolution result are inconsistent or invalid.");
        }

        return outcome;
    }
}

/// <summary>
/// Independent immutable room-bound scenario progression state.
/// Parent integration attaches this state under canonical game state and RoomMutationDeliveryGate.
/// </summary>
public sealed class ScenarioProgressionState
{
    private readonly HashSet<(string SceneId, string ActionId, Guid PlayerId)> attemptedKeys;
    private readonly HashSet<(Guid OwnerPlayerId, string ClueId)> ownedClueKeys;
    private readonly HashSet<string> triggeredPublicEventSet;
    private readonly IReadOnlyDictionary<Guid, IReadOnlyList<ScenarioActionAttemptRecord>> attemptsByPlayer;
    private readonly IReadOnlyDictionary<Guid, IReadOnlyList<ScenarioDiscoveredClueRecord>> cluesByPlayer;

    public ScenarioProgressionState(
        ScenarioRef scenarioRef,
        string currentSceneId,
        long transitionCount,
        long progressionRevision,
        IEnumerable<ScenarioActionAttemptRecord>? attempts,
        IEnumerable<ScenarioDiscoveredClueRecord>? discoveredClues,
        IEnumerable<string>? triggeredPublicEventIds)
    {
        if (!ScenarioRef.IsValid(scenarioRef))
        {
            throw new ArgumentException("ScenarioRef is invalid.", nameof(scenarioRef));
        }

        if (!ScenarioIdentifiers.IsValidId(currentSceneId))
        {
            throw new ArgumentException("CurrentSceneId is invalid.", nameof(currentSceneId));
        }

        if (transitionCount < 0 || transitionCount > ScenarioLimits.MaxTransitions)
        {
            throw new ArgumentOutOfRangeException(nameof(transitionCount));
        }

        if (progressionRevision < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(progressionRevision));
        }

        var attemptArray = (attempts ?? []).ToArray();
        if (attemptArray.Length > ScenarioLimits.MaxTotalAttempts)
        {
            throw new ArgumentOutOfRangeException(nameof(attempts));
        }

        var localAttemptedKeys = new HashSet<(string SceneId, string ActionId, Guid PlayerId)>();
        var localAttemptsByPlayer = new Dictionary<Guid, List<ScenarioActionAttemptRecord>>();
        foreach (var attempt in attemptArray)
        {
            ArgumentNullException.ThrowIfNull(attempt);
            if (!localAttemptedKeys.Add((attempt.SceneId, attempt.ActionId, attempt.PlayerId)))
            {
                throw new ArgumentException(
                    $"Duplicate attempt for player '{attempt.PlayerId}', scene '{attempt.SceneId}', action '{attempt.ActionId}'.",
                    nameof(attempts));
            }

            if (!localAttemptsByPlayer.TryGetValue(attempt.PlayerId, out var list))
            {
                list = [];
                localAttemptsByPlayer[attempt.PlayerId] = list;
            }

            list.Add(attempt);
        }

        var clueArray = (discoveredClues ?? []).ToArray();
        var localOwnedClues = new HashSet<(Guid OwnerPlayerId, string ClueId)>();
        var localCluesByPlayer = new Dictionary<Guid, List<ScenarioDiscoveredClueRecord>>();
        foreach (var clue in clueArray)
        {
            ArgumentNullException.ThrowIfNull(clue);
            if (!localOwnedClues.Add((clue.OwnerPlayerId, clue.ClueId)))
            {
                throw new ArgumentException(
                    $"Duplicate clue '{clue.ClueId}' for player '{clue.OwnerPlayerId}'.",
                    nameof(discoveredClues));
            }

            if (!localCluesByPlayer.TryGetValue(clue.OwnerPlayerId, out var list))
            {
                list = [];
                localCluesByPlayer[clue.OwnerPlayerId] = list;
            }

            list.Add(clue);
        }

        var eventArray = (triggeredPublicEventIds ?? []).ToArray();
        var localEvents = new HashSet<string>(StringComparer.Ordinal);
        foreach (var eventId in eventArray)
        {
            if (!ScenarioIdentifiers.IsValidId(eventId) || !localEvents.Add(eventId))
            {
                throw new ArgumentException($"Invalid or duplicate public event ID '{eventId}'.", nameof(triggeredPublicEventIds));
            }
        }

        ScenarioRef = scenarioRef;
        CurrentSceneId = currentSceneId;
        TransitionCount = transitionCount;
        ProgressionRevision = progressionRevision;
        Attempts = new ReadOnlyCollection<ScenarioActionAttemptRecord>(attemptArray);
        DiscoveredClues = new ReadOnlyCollection<ScenarioDiscoveredClueRecord>(clueArray);
        TriggeredPublicEventIds = new ReadOnlyCollection<string>(eventArray);

        attemptedKeys = localAttemptedKeys;
        ownedClueKeys = localOwnedClues;
        triggeredPublicEventSet = localEvents;
        attemptsByPlayer = new ReadOnlyDictionary<Guid, IReadOnlyList<ScenarioActionAttemptRecord>>(
            localAttemptsByPlayer.ToDictionary(
                entry => entry.Key,
                entry => (IReadOnlyList<ScenarioActionAttemptRecord>)new ReadOnlyCollection<ScenarioActionAttemptRecord>(entry.Value)));
        cluesByPlayer = new ReadOnlyDictionary<Guid, IReadOnlyList<ScenarioDiscoveredClueRecord>>(
            localCluesByPlayer.ToDictionary(
                entry => entry.Key,
                entry => (IReadOnlyList<ScenarioDiscoveredClueRecord>)new ReadOnlyCollection<ScenarioDiscoveredClueRecord>(entry.Value)));
    }

    public ScenarioRef ScenarioRef { get; }

    public string CurrentSceneId { get; }

    public long TransitionCount { get; }

    public long ProgressionRevision { get; }

    public IReadOnlyList<ScenarioActionAttemptRecord> Attempts { get; }

    public IReadOnlyList<ScenarioDiscoveredClueRecord> DiscoveredClues { get; }

    public IReadOnlyList<string> TriggeredPublicEventIds { get; }

    public bool HasAttempted(Guid playerId, string sceneId, string actionId) =>
        attemptedKeys.Contains((sceneId, actionId, playerId));

    public bool HasClue(Guid playerId, string clueId) =>
        ownedClueKeys.Contains((playerId, clueId));

    public bool HasPublicEvent(string eventId) =>
        triggeredPublicEventSet.Contains(eventId);

    public IReadOnlyList<ScenarioActionAttemptRecord> GetAttemptsForPlayer(Guid playerId) =>
        attemptsByPlayer.TryGetValue(playerId, out var list)
            ? list
            : Array.Empty<ScenarioActionAttemptRecord>();

    public IReadOnlyList<ScenarioDiscoveredClueRecord> GetCluesForPlayer(Guid playerId) =>
        cluesByPlayer.TryGetValue(playerId, out var list)
            ? list
            : Array.Empty<ScenarioDiscoveredClueRecord>();
}

public enum ScenarioProgressionErrorCode
{
    Unauthorized,
    ScenarioRefMismatch,
    InvalidIntent,
    StaleProgressionRevision,
    StaleTransitionCount,
    StaleScene,
    ScenarioAlreadyEnded,
    InvalidAction,
    AlreadyAttempted,
    AttemptCapacityReached,
    CheckOutcomeMismatch,
    InvalidExit,
    ExitNotAvailable,
    TransitionLimitReached
}

public sealed record ScenarioActionAttemptCommand(
    ScenarioCallerContext Caller,
    Guid CharacterId,
    long ExpectedProgressionRevision,
    string ExpectedSceneId,
    string ActionId,
    ScenarioServerCheckOutcome CheckOutcome,
    DateTimeOffset? RecordedAtUtc = null);

public sealed record ScenarioTransitionCommand(
    ScenarioCallerContext Caller,
    Guid CharacterId,
    long ExpectedProgressionRevision,
    long ExpectedTransitionCount,
    string ExpectedSceneId,
    string ExitId);

public sealed class ScenarioProgressionMutationResult
{
    private ScenarioProgressionMutationResult(
        ScenarioProgressionState? state,
        ScenarioDiscoveredClueRecord? grantedPrivateClue,
        string? triggeredPublicEventId,
        ScenarioProgressionErrorCode? error,
        long? currentProgressionRevision,
        long? currentTransitionCount)
    {
        State = state;
        GrantedPrivateClue = grantedPrivateClue;
        TriggeredPublicEventId = triggeredPublicEventId;
        Error = error;
        CurrentProgressionRevision = currentProgressionRevision;
        CurrentTransitionCount = currentTransitionCount;
    }

    public ScenarioProgressionState? State { get; }

    public ScenarioDiscoveredClueRecord? GrantedPrivateClue { get; }

    public string? TriggeredPublicEventId { get; }

    public ScenarioProgressionErrorCode? Error { get; }

    public long? CurrentProgressionRevision { get; }

    public long? CurrentTransitionCount { get; }

    public bool IsSuccess => Error is null;

    public static ScenarioProgressionMutationResult Success(
        ScenarioProgressionState state,
        ScenarioDiscoveredClueRecord? grantedPrivateClue = null,
        string? triggeredPublicEventId = null) =>
        new(state, grantedPrivateClue, triggeredPublicEventId, null, null, null);

    public static ScenarioProgressionMutationResult Failure(
        ScenarioProgressionErrorCode error,
        long? currentProgressionRevision = null,
        long? currentTransitionCount = null) =>
        new(null, null, null, error, currentProgressionRevision, currentTransitionCount);
}

public sealed class ScenarioViewerProjectionResult
{
    private ScenarioViewerProjectionResult(
        ScenarioViewerProjection? projection,
        ScenarioProgressionErrorCode? error)
    {
        Projection = projection;
        Error = error;
    }

    public ScenarioViewerProjection? Projection { get; }

    public ScenarioProgressionErrorCode? Error { get; }

    public bool IsSuccess => Error is null;

    public static ScenarioViewerProjectionResult Success(ScenarioViewerProjection projection) =>
        new(projection, null);

    public static ScenarioViewerProjectionResult Failure(ScenarioProgressionErrorCode error) =>
        new(null, error);
}

public interface IScenarioProgressionEngine
{
    ScenarioProgressionState CreateInitialState(ScenarioPackage package);

    ScenarioProgressionMutationResult ApplyActionAttempt(
        ScenarioPackage package,
        ScenarioProgressionState state,
        ScenarioActionAttemptCommand command);

    ScenarioProgressionMutationResult ApplySceneTransition(
        ScenarioPackage package,
        ScenarioProgressionState state,
        ScenarioTransitionCommand command);

    ScenarioViewerProjectionResult BuildViewerProjection(
        ScenarioPackage package,
        ScenarioProgressionState state,
        ScenarioCallerContext viewer,
        bool viewerHasEligibleCharacter = true,
        bool combatActive = false);
}

public sealed class ScenarioProgressionEngine : IScenarioProgressionEngine
{
    private readonly int maxTransitions;
    private readonly int maxTotalAttempts;

    public ScenarioProgressionEngine(
        int maxTransitions = ScenarioLimits.MaxTransitions,
        int maxTotalAttempts = ScenarioLimits.MaxTotalAttempts)
    {
        if (maxTransitions is < 1 or > ScenarioLimits.MaxTransitions)
        {
            throw new ArgumentOutOfRangeException(nameof(maxTransitions));
        }

        if (maxTotalAttempts is < 1 or > ScenarioLimits.MaxTotalAttempts)
        {
            throw new ArgumentOutOfRangeException(nameof(maxTotalAttempts));
        }

        this.maxTransitions = maxTransitions;
        this.maxTotalAttempts = maxTotalAttempts;
    }

    public ScenarioProgressionState CreateInitialState(ScenarioPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        return new ScenarioProgressionState(
            package.Ref,
            package.Definition.InitialSceneId,
            transitionCount: 0,
            progressionRevision: 1,
            attempts: [],
            discoveredClues: [],
            triggeredPublicEventIds: []);
    }

    public ScenarioProgressionMutationResult ApplyActionAttempt(
        ScenarioPackage package,
        ScenarioProgressionState state,
        ScenarioActionAttemptCommand command)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(command);

        if (command.Caller is null
            || !command.Caller.IsAuthenticatedMember
            || command.Caller.RoomId == Guid.Empty
            || command.Caller.PlayerId == Guid.Empty)
        {
            return ScenarioProgressionMutationResult.Failure(ScenarioProgressionErrorCode.Unauthorized);
        }

        if (package.Ref != state.ScenarioRef)
        {
            return ScenarioProgressionMutationResult.Failure(ScenarioProgressionErrorCode.ScenarioRefMismatch);
        }

        if (command.CharacterId == Guid.Empty
            || command.ExpectedProgressionRevision < 1
            || !ScenarioIdentifiers.IsValidId(command.ExpectedSceneId)
            || !ScenarioIdentifiers.IsValidId(command.ActionId)
            || command.CheckOutcome is null)
        {
            return ScenarioProgressionMutationResult.Failure(ScenarioProgressionErrorCode.InvalidIntent);
        }

        if (state.ProgressionRevision != command.ExpectedProgressionRevision)
        {
            return ScenarioProgressionMutationResult.Failure(
                ScenarioProgressionErrorCode.StaleProgressionRevision,
                state.ProgressionRevision,
                state.TransitionCount);
        }

        if (!package.Definition.TryGetScene(state.CurrentSceneId, out var currentScene) || currentScene is null)
        {
            return ScenarioProgressionMutationResult.Failure(ScenarioProgressionErrorCode.ScenarioRefMismatch);
        }

        if (currentScene.IsEnding)
        {
            return ScenarioProgressionMutationResult.Failure(ScenarioProgressionErrorCode.ScenarioAlreadyEnded);
        }

        if (!string.Equals(state.CurrentSceneId, command.ExpectedSceneId, StringComparison.Ordinal))
        {
            return ScenarioProgressionMutationResult.Failure(
                ScenarioProgressionErrorCode.StaleScene,
                state.ProgressionRevision,
                state.TransitionCount);
        }

        var action = currentScene.Actions.FirstOrDefault(
            candidate => string.Equals(candidate.ActionId, command.ActionId, StringComparison.Ordinal));
        if (action is null)
        {
            return ScenarioProgressionMutationResult.Failure(ScenarioProgressionErrorCode.InvalidAction);
        }

        if (state.HasAttempted(command.Caller.PlayerId, currentScene.SceneId, action.ActionId))
        {
            return ScenarioProgressionMutationResult.Failure(ScenarioProgressionErrorCode.AlreadyAttempted);
        }

        if (state.Attempts.Count >= maxTotalAttempts)
        {
            return ScenarioProgressionMutationResult.Failure(ScenarioProgressionErrorCode.AttemptCapacityReached);
        }

        var check = command.CheckOutcome;
        var expectedRuntimeCheckKey = ScenarioSkillCatalog.ToRuntimeCheckKey(action.SkillId);
        if (check.CheckId == Guid.Empty
            || check.PlayerId != command.Caller.PlayerId
            || check.CharacterId != command.CharacterId
            || !string.Equals(check.RuntimeCheckKey, expectedRuntimeCheckKey, StringComparison.Ordinal)
            || !string.Equals(check.Difficulty, action.Difficulty, StringComparison.Ordinal)
            || check.Target is < 1 or > 100
            || check.Roll is < 1 or > 100
            || !CheckDifficulty.IsSupported(check.Difficulty))
        {
            return ScenarioProgressionMutationResult.Failure(ScenarioProgressionErrorCode.CheckOutcomeMismatch);
        }

        var nextRevision = checked(state.ProgressionRevision + 1);
        var recordedAt = command.RecordedAtUtc ?? check.ResolvedAtUtc;
        var attemptRecord = new ScenarioActionAttemptRecord(
            command.Caller.PlayerId,
            command.CharacterId,
            currentScene.SceneId,
            action.ActionId,
            check.CheckId,
            action.SkillId,
            expectedRuntimeCheckKey,
            action.Difficulty,
            check.Target,
            check.Roll,
            check.SuccessLevel,
            check.Passed,
            nextRevision,
            recordedAt);

        var nextAttempts = Append(state.Attempts, attemptRecord);

        ScenarioDiscoveredClueRecord? grantedClue = null;
        IReadOnlyList<ScenarioDiscoveredClueRecord> nextClues = state.DiscoveredClues;
        if (check.Passed
            && action.PrivateClueReward is not null
            && !state.HasClue(command.Caller.PlayerId, action.PrivateClueReward.ClueId))
        {
            grantedClue = new ScenarioDiscoveredClueRecord(
                command.Caller.PlayerId,
                command.CharacterId,
                currentScene.SceneId,
                action.ActionId,
                action.PrivateClueReward.ClueId,
                action.PrivateClueReward.Title,
                action.PrivateClueReward.Text,
                check.CheckId,
                nextRevision,
                recordedAt);
            nextClues = Append(state.DiscoveredClues, grantedClue);
        }

        string? triggeredEventId = null;
        IReadOnlyList<string> nextEvents = state.TriggeredPublicEventIds;
        if (check.Passed
            && action.GrantsPublicEventId is not null
            && !state.HasPublicEvent(action.GrantsPublicEventId))
        {
            triggeredEventId = action.GrantsPublicEventId;
            nextEvents = Append(state.TriggeredPublicEventIds, triggeredEventId);
        }

        // Never auto-transition: CurrentSceneId and TransitionCount remain unchanged.
        var nextState = new ScenarioProgressionState(
            state.ScenarioRef,
            state.CurrentSceneId,
            state.TransitionCount,
            nextRevision,
            nextAttempts,
            nextClues,
            nextEvents);

        return ScenarioProgressionMutationResult.Success(nextState, grantedClue, triggeredEventId);
    }

    public ScenarioProgressionMutationResult ApplySceneTransition(
        ScenarioPackage package,
        ScenarioProgressionState state,
        ScenarioTransitionCommand command)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(command);

        if (command.Caller is null
            || !command.Caller.IsAuthenticatedMember
            || command.Caller.RoomId == Guid.Empty
            || command.Caller.PlayerId == Guid.Empty)
        {
            return ScenarioProgressionMutationResult.Failure(ScenarioProgressionErrorCode.Unauthorized);
        }

        if (package.Ref != state.ScenarioRef)
        {
            return ScenarioProgressionMutationResult.Failure(ScenarioProgressionErrorCode.ScenarioRefMismatch);
        }

        if (command.CharacterId == Guid.Empty
            || command.ExpectedProgressionRevision < 1
            || command.ExpectedTransitionCount < 0
            || !ScenarioIdentifiers.IsValidId(command.ExpectedSceneId)
            || !ScenarioIdentifiers.IsValidId(command.ExitId))
        {
            return ScenarioProgressionMutationResult.Failure(ScenarioProgressionErrorCode.InvalidIntent);
        }

        if (state.ProgressionRevision != command.ExpectedProgressionRevision)
        {
            return ScenarioProgressionMutationResult.Failure(
                ScenarioProgressionErrorCode.StaleProgressionRevision,
                state.ProgressionRevision,
                state.TransitionCount);
        }

        if (state.TransitionCount != command.ExpectedTransitionCount)
        {
            return ScenarioProgressionMutationResult.Failure(
                ScenarioProgressionErrorCode.StaleTransitionCount,
                state.ProgressionRevision,
                state.TransitionCount);
        }

        if (!package.Definition.TryGetScene(state.CurrentSceneId, out var currentScene) || currentScene is null)
        {
            return ScenarioProgressionMutationResult.Failure(ScenarioProgressionErrorCode.ScenarioRefMismatch);
        }

        if (currentScene.IsEnding)
        {
            return ScenarioProgressionMutationResult.Failure(ScenarioProgressionErrorCode.ScenarioAlreadyEnded);
        }

        if (!string.Equals(state.CurrentSceneId, command.ExpectedSceneId, StringComparison.Ordinal))
        {
            return ScenarioProgressionMutationResult.Failure(
                ScenarioProgressionErrorCode.StaleScene,
                state.ProgressionRevision,
                state.TransitionCount);
        }

        if (state.TransitionCount >= maxTransitions)
        {
            return ScenarioProgressionMutationResult.Failure(ScenarioProgressionErrorCode.TransitionLimitReached);
        }

        var exit = currentScene.Exits.FirstOrDefault(
            candidate => string.Equals(candidate.ExitId, command.ExitId, StringComparison.Ordinal));
        if (exit is null)
        {
            return ScenarioProgressionMutationResult.Failure(ScenarioProgressionErrorCode.InvalidExit);
        }

        if (!AreExitPrerequisitesSatisfied(exit, state))
        {
            return ScenarioProgressionMutationResult.Failure(ScenarioProgressionErrorCode.ExitNotAvailable);
        }

        if (!package.Definition.TryGetScene(exit.TargetSceneId, out _))
        {
            return ScenarioProgressionMutationResult.Failure(ScenarioProgressionErrorCode.ScenarioRefMismatch);
        }

        var nextState = new ScenarioProgressionState(
            state.ScenarioRef,
            exit.TargetSceneId,
            checked(state.TransitionCount + 1),
            checked(state.ProgressionRevision + 1),
            state.Attempts,
            state.DiscoveredClues,
            state.TriggeredPublicEventIds);

        return ScenarioProgressionMutationResult.Success(nextState);
    }

    public ScenarioViewerProjectionResult BuildViewerProjection(
        ScenarioPackage package,
        ScenarioProgressionState state,
        ScenarioCallerContext viewer,
        bool viewerHasEligibleCharacter = true,
        bool combatActive = false)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(state);

        if (viewer is null
            || !viewer.IsAuthenticatedMember
            || viewer.RoomId == Guid.Empty
            || viewer.PlayerId == Guid.Empty)
        {
            return ScenarioViewerProjectionResult.Failure(ScenarioProgressionErrorCode.Unauthorized);
        }

        if (package.Ref != state.ScenarioRef
            || !package.Definition.TryGetScene(state.CurrentSceneId, out var currentScene)
            || currentScene is null)
        {
            return ScenarioViewerProjectionResult.Failure(ScenarioProgressionErrorCode.ScenarioRefMismatch);
        }

        var publicNpcs = currentScene.Npcs
            .Select(npc => new ScenarioViewerNpcSnapshot(
                npc.NpcId,
                npc.Name,
                npc.PublicDescriptor,
                npc.Attitude))
            .ToArray();

        var sceneSnapshot = new ScenarioViewerSceneSnapshot(
            currentScene.SceneId,
            currentScene.Title,
            currentScene.PublicDescription,
            currentScene.IsEnding,
            currentScene.EndingOutcome,
            currentScene.EndingSummary,
            new ReadOnlyCollection<ScenarioViewerNpcSnapshot>(publicNpcs));

        IReadOnlyList<ScenarioViewerActionSnapshot> availableActions;
        if (!combatActive && !currentScene.IsEnding && viewerHasEligibleCharacter && state.Attempts.Count < maxTotalAttempts)
        {
            availableActions = new ReadOnlyCollection<ScenarioViewerActionSnapshot>(
                currentScene.Actions
                    .Where(action => !state.HasAttempted(viewer.PlayerId, currentScene.SceneId, action.ActionId))
                    .Select(action => new ScenarioViewerActionSnapshot(
                        action.ActionId,
                        action.Label,
                        action.SkillId,
                        ScenarioSkillCatalog.ToRuntimeCheckKey(action.SkillId),
                        action.Difficulty))
                    .ToArray());
        }
        else
        {
            availableActions = Array.Empty<ScenarioViewerActionSnapshot>();
        }

        // Hide locked exits completely: omit any exit whose public event prerequisites are unmet.
        IReadOnlyList<ScenarioViewerExitSnapshot> availableExits;
        if (!combatActive && !currentScene.IsEnding && viewerHasEligibleCharacter && state.TransitionCount < maxTransitions)
        {
            availableExits = new ReadOnlyCollection<ScenarioViewerExitSnapshot>(
                currentScene.Exits
                    .Where(exit => AreExitPrerequisitesSatisfied(exit, state))
                    .Select(exit => new ScenarioViewerExitSnapshot(
                        exit.ExitId,
                        exit.Label,
                        exit.TargetSceneId))
                    .ToArray());
        }
        else
        {
            availableExits = Array.Empty<ScenarioViewerExitSnapshot>();
        }

        var triggeredEvents = new List<ScenarioPublicEventSnapshot>(state.TriggeredPublicEventIds.Count);
        foreach (var eventId in state.TriggeredPublicEventIds)
        {
            if (package.Definition.TryGetPublicEvent(eventId, out var publicEvent) && publicEvent is not null)
            {
                triggeredEvents.Add(new ScenarioPublicEventSnapshot(
                    publicEvent.EventId,
                    publicEvent.Label,
                    publicEvent.PublicSummary));
            }
        }

        var viewerAttempts = state.GetAttemptsForPlayer(viewer.PlayerId);
        var latestAttempt = viewerAttempts.Count > 0 ? viewerAttempts[^1] : null;
        ScenarioViewerAttemptSnapshot? lastAttemptSnapshot = null;
        if (latestAttempt is not null)
        {
            var actionLabel = ResolveActionLabel(package.Definition, latestAttempt.SceneId, latestAttempt.ActionId);
            lastAttemptSnapshot = new ScenarioViewerAttemptSnapshot(
                latestAttempt.SceneId,
                latestAttempt.ActionId,
                actionLabel,
                latestAttempt.CharacterId,
                latestAttempt.SourceCheckId,
                latestAttempt.SkillId,
                latestAttempt.RuntimeCheckKey,
                latestAttempt.Difficulty,
                latestAttempt.Target,
                latestAttempt.Roll,
                latestAttempt.SuccessLevel,
                latestAttempt.Passed,
                latestAttempt.ProgressionRevision);
        }

        var viewerClues = state.GetCluesForPlayer(viewer.PlayerId)
            .Select(clue => new ScenarioViewerClueSnapshot(
                clue.ClueId,
                clue.SceneId,
                clue.Title,
                clue.Text,
                clue.SourceCheckId))
            .ToArray();

        var projection = new ScenarioViewerProjection(
            package.Ref,
            package.Definition.Title,
            ScenarioProjectionMapper.ToBriefingSnapshot(package.Definition.Briefing),
            state.ProgressionRevision,
            state.TransitionCount,
            sceneSnapshot,
            availableActions,
            availableExits,
            new ReadOnlyCollection<ScenarioPublicEventSnapshot>(triggeredEvents),
            lastAttemptSnapshot,
            new ReadOnlyCollection<ScenarioViewerClueSnapshot>(viewerClues));

        return ScenarioViewerProjectionResult.Success(projection);
    }

    private static bool AreExitPrerequisitesSatisfied(
        ScenarioExitDefinition exit,
        ScenarioProgressionState state)
    {
        foreach (var requiredEventId in exit.RequiredPublicEventIds)
        {
            if (!state.HasPublicEvent(requiredEventId))
            {
                return false;
            }
        }

        return true;
    }

    private static string ResolveActionLabel(ScenarioDefinition definition, string sceneId, string actionId)
    {
        if (definition.TryGetScene(sceneId, out var scene) && scene is not null)
        {
            var action = scene.Actions.FirstOrDefault(item => string.Equals(item.ActionId, actionId, StringComparison.Ordinal));
            if (action is not null)
            {
                return action.Label;
            }
        }

        return actionId;
    }

    private static IReadOnlyList<T> Append<T>(IReadOnlyList<T> source, T item)
    {
        var next = new T[source.Count + 1];
        for (var i = 0; i < source.Count; i++)
        {
            next[i] = source[i];
        }

        next[source.Count] = item;
        return new ReadOnlyCollection<T>(next);
    }
}
