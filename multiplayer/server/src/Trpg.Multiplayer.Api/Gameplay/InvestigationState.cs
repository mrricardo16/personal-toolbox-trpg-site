using System.Collections.ObjectModel;

namespace Trpg.Multiplayer.Api.Gameplay;

internal sealed record AuthoredInvestigationAction(
    string ActionId,
    string Label,
    string CheckKey,
    string Difficulty,
    int BonusDice,
    int PenaltyDice,
    string ClueId,
    string ClueTitle,
    string ClueText);

internal static class InvestigationDefinition
{
    internal const int MaxAttempts = 16;
    internal const string SceneId = "warehouse-office";
    internal const string SearchDeskActionId = "search-desk";
    internal const string SearchDeskActionLabel = "Search the desk";
    internal const string SearchDeskCheckKey = "spotHidden";
    internal const string SearchDeskDifficulty = "hard";
    internal const string ShippingNoteClueId = "shipping-note";
    internal const string ShippingNoteClueTitle = "Shipping Note";
    internal const string ShippingNoteClueText = "A shipment note points to a late-night delivery.";

    internal static AuthoredInvestigationAction SearchDesk { get; } = new(
        SearchDeskActionId,
        SearchDeskActionLabel,
        SearchDeskCheckKey,
        SearchDeskDifficulty,
        BonusDice: 0,
        PenaltyDice: 0,
        ShippingNoteClueId,
        ShippingNoteClueTitle,
        ShippingNoteClueText);

    internal static bool TryGetAction(string? actionId, out AuthoredInvestigationAction? action)
    {
        if (string.Equals(actionId, SearchDesk.ActionId, StringComparison.Ordinal))
        {
            action = SearchDesk;
            return true;
        }

        action = null;
        return false;
    }

    internal static bool TryGetEligibleTarget(
        CharacterState character,
        AuthoredInvestigationAction action,
        out int target)
    {
        target = 0;
        if (character.Health.Dead
            || character.Health.Unconscious
            || character.Health.Dying
            || character.Health.CurrentHp <= 0)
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
    public static InvestigationState Empty { get; } = new(InvestigationDefinition.SceneId, []);

    internal InvestigationState(string sceneId, IEnumerable<InvestigationAttemptRecord> attempts)
    {
        SceneId = string.IsNullOrWhiteSpace(sceneId)
            ? InvestigationDefinition.SceneId
            : sceneId;

        var copiedAttempts = (attempts ?? []).ToArray();
        if (copiedAttempts.Length > InvestigationDefinition.MaxAttempts)
        {
            throw new ArgumentOutOfRangeException(
                nameof(attempts),
                $"Investigation attempts cannot exceed {InvestigationDefinition.MaxAttempts}.");
        }

        var byPlayer = new Dictionary<Guid, InvestigationAttemptRecord>(copiedAttempts.Length);
        foreach (var attempt in copiedAttempts)
        {
            ArgumentNullException.ThrowIfNull(attempt);
            if (!byPlayer.TryAdd(attempt.PlayerId, attempt))
            {
                throw new ArgumentException(
                    $"Duplicate investigation attempt for player '{attempt.PlayerId}'.",
                    nameof(attempts));
            }
        }

        Attempts = new ReadOnlyCollection<InvestigationAttemptRecord>(copiedAttempts);
        AttemptsByPlayer = new ReadOnlyDictionary<Guid, InvestigationAttemptRecord>(byPlayer);
    }

    public string SceneId { get; }

    internal IReadOnlyList<InvestigationAttemptRecord> Attempts { get; }

    internal IReadOnlyDictionary<Guid, InvestigationAttemptRecord> AttemptsByPlayer { get; }

    internal bool HasAttempted(Guid playerId) => AttemptsByPlayer.ContainsKey(playerId);

    internal InvestigationState WithAttempt(InvestigationAttemptRecord attempt)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        if (HasAttempted(attempt.PlayerId))
        {
            throw new InvalidOperationException("Player has already attempted investigation.");
        }

        if (Attempts.Count >= InvestigationDefinition.MaxAttempts)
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

internal sealed class InvestigationCommitInvariantException(string message, Exception? innerException = null) : Exception(message, innerException);
