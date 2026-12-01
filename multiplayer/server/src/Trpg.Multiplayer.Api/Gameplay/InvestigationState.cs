using System.Collections.ObjectModel;

namespace Trpg.Multiplayer.Api.Gameplay;

internal sealed record AuthoredInvestigationAction(
    string SceneId,
    string ActionId,
    string Label,
    string CheckKey,
    string Difficulty,
    int BonusDice,
    int PenaltyDice,
    string ClueId,
    string ClueTitle,
    string ClueText);

internal sealed record AuthoredInvestigationExit(
    string ExitId,
    string Label,
    string FromSceneId,
    string DestinationSceneId);

internal sealed record AuthoredInvestigationScene(
    string SceneId,
    AuthoredInvestigationAction Action,
    IReadOnlyList<AuthoredInvestigationExit> Exits);

internal static class InvestigationDefinition
{
    internal const int MaxAttempts = 16;
    internal const int MaxTotalAttempts = 32;
    internal const string SceneId = "warehouse-office";
    internal const string LoadingBaySceneId = "loading-bay";
    internal const string SearchDeskActionId = "search-desk";
    internal const string SearchDeskActionLabel = "Search the desk";
    internal const string SearchDeskCheckKey = "spotHidden";
    internal const string SearchDeskDifficulty = "hard";
    internal const string ShippingNoteClueId = "shipping-note";
    internal const string ShippingNoteClueTitle = "Shipping Note";
    internal const string ShippingNoteClueText = "A shipment note points to a late-night delivery.";
    internal const string ToLoadingBayExitId = "to-loading-bay";
    internal const string ToLoadingBayExitLabel = "Move to Loading Bay";
    internal const string SearchCratesActionId = "search-crates";
    internal const string SearchCratesActionLabel = "Search the crates";
    internal const string SearchCratesCheckKey = "spotHidden";
    internal const string SearchCratesDifficulty = "hard";
    internal const string CrateMarkingClueId = "crate-marking";
    internal const string CrateMarkingClueTitle = "Crate Marking";
    internal const string CrateMarkingClueText = "A crate bears a chalk mark identifying the next shipment.";

    internal static AuthoredInvestigationAction SearchDesk { get; } = new(
        SceneId,
        SearchDeskActionId,
        SearchDeskActionLabel,
        SearchDeskCheckKey,
        SearchDeskDifficulty,
        BonusDice: 0,
        PenaltyDice: 0,
        ShippingNoteClueId,
        ShippingNoteClueTitle,
        ShippingNoteClueText);

    internal static AuthoredInvestigationAction SearchCrates { get; } = new(
        LoadingBaySceneId,
        SearchCratesActionId,
        SearchCratesActionLabel,
        SearchCratesCheckKey,
        SearchCratesDifficulty,
        BonusDice: 0,
        PenaltyDice: 0,
        CrateMarkingClueId,
        CrateMarkingClueTitle,
        CrateMarkingClueText);

    internal static AuthoredInvestigationExit ToLoadingBay { get; } = new(
        ToLoadingBayExitId,
        ToLoadingBayExitLabel,
        SceneId,
        LoadingBaySceneId);

    internal static AuthoredInvestigationScene WarehouseOffice { get; } = new(
        SceneId,
        SearchDesk,
        Array.AsReadOnly([ToLoadingBay]));

    internal static AuthoredInvestigationScene LoadingBay { get; } = new(
        LoadingBaySceneId,
        SearchCrates,
        Array.Empty<AuthoredInvestigationExit>());

    internal static bool TryGetScene(string? sceneId, out AuthoredInvestigationScene? scene)
    {
        if (string.Equals(sceneId, WarehouseOffice.SceneId, StringComparison.Ordinal))
        {
            scene = WarehouseOffice;
            return true;
        }

        if (string.Equals(sceneId, LoadingBay.SceneId, StringComparison.Ordinal))
        {
            scene = LoadingBay;
            return true;
        }

        scene = null;
        return false;
    }

    internal static bool TryGetAction(string? actionId, out AuthoredInvestigationAction? action)
    {
        if (string.Equals(actionId, SearchDesk.ActionId, StringComparison.Ordinal))
        {
            action = SearchDesk;
            return true;
        }

        if (string.Equals(actionId, SearchCrates.ActionId, StringComparison.Ordinal))
        {
            action = SearchCrates;
            return true;
        }

        action = null;
        return false;
    }

    internal static bool TryGetActionForScene(
        string? sceneId,
        string? actionId,
        out AuthoredInvestigationAction? action)
    {
        if (TryGetScene(sceneId, out var scene)
            && scene is not null
            && string.Equals(actionId, scene.Action.ActionId, StringComparison.Ordinal))
        {
            action = scene.Action;
            return true;
        }

        action = null;
        return false;
    }

    internal static bool TryGetExit(string? exitId, out AuthoredInvestigationExit? exit)
    {
        if (string.Equals(exitId, ToLoadingBay.ExitId, StringComparison.Ordinal))
        {
            exit = ToLoadingBay;
            return true;
        }

        exit = null;
        return false;
    }

    internal static bool TryGetExitForScene(
        string? sceneId,
        string? exitId,
        out AuthoredInvestigationExit? exit)
    {
        if (TryGetScene(sceneId, out var scene) && scene is not null)
        {
            foreach (var candidate in scene.Exits)
            {
                if (string.Equals(exitId, candidate.ExitId, StringComparison.Ordinal))
                {
                    exit = candidate;
                    return true;
                }
            }
        }

        exit = null;
        return false;
    }

    internal static bool IsCharacterHealthyForInvestigation(CharacterState character) =>
        !character.Health.Dead
        && !character.Health.Unconscious
        && !character.Health.Dying
        && character.Health.CurrentHp > 0;

    internal static bool TryGetEligibleTarget(
        CharacterState character,
        AuthoredInvestigationAction action,
        out int target)
    {
        target = 0;
        if (!IsCharacterHealthyForInvestigation(character))
        {
            return false;
        }

        if (!character.CheckValues.TryGetValue(action.CheckKey, out var value)
            || value is < 1 or > 100)
        {
            return false;
        }

        target = value;
        return true;
    }
}

internal sealed record DiscoveredClueRecord(
    string ClueId,
    string Title,
    string Text,
    Guid SourceCheckId,
    long GameRevision,
    DateTimeOffset DiscoveredAt);

internal sealed record InvestigationAttemptRecord(
    Guid PlayerId,
    Guid CharacterId,
    string ActionId,
    GameCheckRecord Check,
    long GameRevision,
    DiscoveredClueRecord? DiscoveredClue,
    DateTimeOffset CreatedAt);

public sealed class InvestigationState
{
    private readonly IReadOnlyDictionary<Guid, IReadOnlyList<InvestigationAttemptRecord>> attemptsByPlayer;
    private readonly HashSet<(Guid PlayerId, string ActionId)> attemptedPlayerActions;
    private readonly HashSet<(Guid PlayerId, string SceneId)> attemptedPlayerScenes;
    private readonly IReadOnlyDictionary<string, int> attemptCountsByScene;

    public static InvestigationState Empty { get; } = new(InvestigationDefinition.SceneId, []);

    internal InvestigationState(string sceneId, IEnumerable<InvestigationAttemptRecord> attempts)
    {
        if (!InvestigationDefinition.TryGetScene(sceneId, out var currentScene) || currentScene is null)
        {
            throw new ArgumentException($"Unrecognized investigation scene '{sceneId}'.", nameof(sceneId));
        }

        SceneId = currentScene.SceneId;

        var copiedAttempts = (attempts ?? []).ToArray();
        if (copiedAttempts.Length > InvestigationDefinition.MaxTotalAttempts)
        {
            throw new ArgumentOutOfRangeException(
                nameof(attempts),
                $"Investigation attempts cannot exceed {InvestigationDefinition.MaxTotalAttempts} in total.");
        }

        var byPlayer = new Dictionary<Guid, List<InvestigationAttemptRecord>>();
        var playerActions = new HashSet<(Guid PlayerId, string ActionId)>();
        var playerScenes = new HashSet<(Guid PlayerId, string SceneId)>();
        var countsByScene = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var attempt in copiedAttempts)
        {
            ArgumentNullException.ThrowIfNull(attempt);
            if (!InvestigationDefinition.TryGetAction(attempt.ActionId, out var action) || action is null)
            {
                throw new ArgumentException(
                    $"Unrecognized investigation action '{attempt.ActionId}'.",
                    nameof(attempts));
            }

            if (!playerActions.Add((attempt.PlayerId, action.ActionId)))
            {
                throw new ArgumentException(
                    $"Duplicate investigation attempt for player '{attempt.PlayerId}' and action '{action.ActionId}'.",
                    nameof(attempts));
            }

            if (!playerScenes.Add((attempt.PlayerId, action.SceneId)))
            {
                throw new ArgumentException(
                    $"Duplicate investigation attempt for player '{attempt.PlayerId}' in scene '{action.SceneId}'.",
                    nameof(attempts));
            }

            var sceneCount = countsByScene.GetValueOrDefault(action.SceneId) + 1;
            if (sceneCount > InvestigationDefinition.MaxAttempts)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(attempts),
                    $"Investigation attempts in scene '{action.SceneId}' cannot exceed {InvestigationDefinition.MaxAttempts}.");
            }

            countsByScene[action.SceneId] = sceneCount;

            if (!byPlayer.TryGetValue(attempt.PlayerId, out var playerList))
            {
                playerList = [];
                byPlayer[attempt.PlayerId] = playerList;
            }

            playerList.Add(attempt);
        }

        Attempts = new ReadOnlyCollection<InvestigationAttemptRecord>(copiedAttempts);
        attemptsByPlayer = new ReadOnlyDictionary<Guid, IReadOnlyList<InvestigationAttemptRecord>>(
            byPlayer.ToDictionary(
                entry => entry.Key,
                entry => (IReadOnlyList<InvestigationAttemptRecord>)new ReadOnlyCollection<InvestigationAttemptRecord>(entry.Value)));
        attemptedPlayerActions = playerActions;
        attemptedPlayerScenes = playerScenes;
        attemptCountsByScene = new ReadOnlyDictionary<string, int>(countsByScene);
    }

    public string SceneId { get; }

    internal IReadOnlyList<InvestigationAttemptRecord> Attempts { get; }

    internal bool HasAttempted(Guid playerId, string actionId) =>
        attemptedPlayerActions.Contains((playerId, actionId));

    internal bool HasAttemptedInScene(Guid playerId, string sceneId) =>
        attemptedPlayerScenes.Contains((playerId, sceneId));

    internal int CountAttemptsInScene(string sceneId) =>
        attemptCountsByScene.GetValueOrDefault(sceneId);

    internal IReadOnlyList<InvestigationAttemptRecord> GetAttemptsForPlayer(Guid playerId) =>
        attemptsByPlayer.TryGetValue(playerId, out var list)
            ? list
            : Array.Empty<InvestigationAttemptRecord>();

    internal InvestigationState WithAttempt(InvestigationAttemptRecord attempt)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        if (!InvestigationDefinition.TryGetActionForScene(SceneId, attempt.ActionId, out var action) || action is null)
        {
            throw new InvalidOperationException(
                $"Action '{attempt.ActionId}' is not authored for current scene '{SceneId}'.");
        }

        if (HasAttempted(attempt.PlayerId, action.ActionId) || HasAttemptedInScene(attempt.PlayerId, SceneId))
        {
            throw new InvalidOperationException("Player has already attempted investigation in this scene.");
        }

        if (CountAttemptsInScene(SceneId) >= InvestigationDefinition.MaxAttempts
            || Attempts.Count >= InvestigationDefinition.MaxTotalAttempts)
        {
            throw new InvalidOperationException("Investigation attempt capacity reached.");
        }

        var next = new InvestigationAttemptRecord[Attempts.Count + 1];
        for (var index = 0; index < Attempts.Count; index++)
        {
            next[index] = Attempts[index];
        }

        next[Attempts.Count] = attempt;
        return new InvestigationState(SceneId, next);
    }

    internal InvestigationState WithScene(string destinationSceneId)
    {
        if (!InvestigationDefinition.TryGetScene(destinationSceneId, out var destinationScene) || destinationScene is null)
        {
            throw new ArgumentException($"Unrecognized destination scene '{destinationSceneId}'.", nameof(destinationSceneId));
        }

        return new InvestigationState(destinationScene.SceneId, Attempts);
    }
}

internal sealed record InvestigationSearchCommand(
    Guid RoomId,
    Guid PlayerId,
    long ExpectedGameRevision,
    Guid CharacterId,
    string ActionId);

internal enum InvestigationSearchErrorCode
{
    InvalidIntent,
    RoomNotFound,
    RoomClosed,
    NotMember,
    GameNotFound,
    CharacterNotFound,
    CharacterNotOwned,
    StaleGameRevision,
    CombatActive,
    CharacterNotEligible,
    AlreadyAttempted,
    CapacityReached,
    ConsistencyFailure
}

internal sealed class InvestigationSearchResult
{
    private InvestigationSearchResult(
        GameSnapshot? snapshot,
        InvestigationSearchErrorCode? error,
        long? currentGameRevision)
    {
        Snapshot = snapshot;
        Error = error;
        CurrentGameRevision = currentGameRevision;
    }

    public GameSnapshot? Snapshot { get; }

    public InvestigationSearchErrorCode? Error { get; }

    public long? CurrentGameRevision { get; }

    public bool IsSuccess => Error is null;

    public static InvestigationSearchResult Success(GameSnapshot snapshot) => new(snapshot, null, null);

    public static InvestigationSearchResult Failure(
        InvestigationSearchErrorCode error,
        long? currentGameRevision = null) => new(null, error, currentGameRevision);
}

internal sealed record InvestigationTravelCommand(
    Guid RoomId,
    Guid PlayerId,
    long ExpectedGameRevision,
    Guid CharacterId,
    string ExitId);

internal enum InvestigationTravelErrorCode
{
    InvalidIntent,
    RoomNotFound,
    RoomClosed,
    NotMember,
    GameNotFound,
    CharacterNotFound,
    CharacterNotOwned,
    StaleGameRevision,
    CombatActive,
    CharacterNotEligible,
    StateConflict,
    ConsistencyFailure
}

internal sealed class InvestigationTravelResult
{
    private InvestigationTravelResult(
        GameSnapshot? snapshot,
        InvestigationTravelErrorCode? error,
        long? currentGameRevision)
    {
        Snapshot = snapshot;
        Error = error;
        CurrentGameRevision = currentGameRevision;
    }

    public GameSnapshot? Snapshot { get; }

    public InvestigationTravelErrorCode? Error { get; }

    public long? CurrentGameRevision { get; }

    public bool IsSuccess => Error is null;

    public static InvestigationTravelResult Success(GameSnapshot snapshot) => new(snapshot, null, null);

    public static InvestigationTravelResult Failure(
        InvestigationTravelErrorCode error,
        long? currentGameRevision = null) => new(null, error, currentGameRevision);
}

internal sealed class InvestigationCommitInvariantException(string message, Exception? innerException = null) : Exception(message, innerException);
