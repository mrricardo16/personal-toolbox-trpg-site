namespace Trpg.Multiplayer.Api.Ai.Scheduling;

/// <summary>
/// Safe, allowlisted error codes returned by <see cref="AiNarrativeBatchScheduler"/>.
/// Error codes and messages never include raw action text, secrets, or room/player/character/request identifiers.
/// </summary>
internal static class AiBatchSchedulerErrorCodes
{
    public const string InvalidRoomId = "invalid_room_id";
    public const string InvalidBaseRevision = "invalid_base_revision";
    public const string InvalidPlayerId = "invalid_player_id";
    public const string InvalidCharacterId = "invalid_character_id";
    public const string InvalidActionText = "invalid_action_text";
    public const string ActionTextTooLarge = "action_text_too_large";
    public const string InvalidRequestId = "invalid_request_id";
    public const string InvalidFailureReason = "invalid_failure_reason";
    public const string RoomCapacityExceeded = "room_capacity_exceeded";
    public const string StaleRevision = "stale_revision";
    public const string RequestInFlight = "request_in_flight";
    public const string DuplicatePlayerDeclaration = "duplicate_player_declaration";
    public const string DuplicateCharacterDeclaration = "duplicate_character_declaration";
    public const string BatchPlayerCapacityExceeded = "batch_player_capacity_exceeded";
    public const string BatchTextCapacityExceeded = "batch_text_capacity_exceeded";
    public const string EmptyBatch = "empty_batch";
    public const string RevisionMismatch = "revision_mismatch";
    public const string RoomNotFound = "room_not_found";
    public const string NoActiveRequest = "no_active_request";
    public const string RequestTokenMismatch = "request_token_mismatch";
    public const string RequestAlreadyTerminal = "request_already_terminal";
    public const string RequestInvalidated = "request_invalidated";

    public static string GetSafeMessage(string errorCode) => errorCode switch
    {
        InvalidRoomId => "Room identifier is invalid.",
        InvalidBaseRevision => "Canonical base revision must be positive.",
        InvalidPlayerId => "Player identifier is invalid.",
        InvalidCharacterId => "Character identifier is invalid.",
        InvalidActionText => "Action text must be non-blank valid UTF-8.",
        ActionTextTooLarge => "Action text exceeds the maximum allowed UTF-8 byte limit.",
        InvalidRequestId => "Request identifier is invalid.",
        InvalidFailureReason => "Failure reason is not allowlisted.",
        RoomCapacityExceeded => "Scheduler room tracking capacity has been reached.",
        StaleRevision => "Canonical revision is stale.",
        RequestInFlight => "An AI narrative request is already in flight for this room.",
        DuplicatePlayerDeclaration => "Player already submitted a declaration for the current batch.",
        DuplicateCharacterDeclaration => "Character already has a declaration in the current batch.",
        BatchPlayerCapacityExceeded => "Batch player and character capacity has been reached.",
        BatchTextCapacityExceeded => "Batch total UTF-8 text capacity would be exceeded.",
        EmptyBatch => "Cannot seal an empty action batch.",
        RevisionMismatch => "Collecting batch did not match the expected canonical revision and was discarded.",
        RoomNotFound => "Room is not tracked by the scheduler.",
        NoActiveRequest => "No active in-flight request exists for this room.",
        RequestTokenMismatch => "Request token does not match the active in-flight request.",
        RequestAlreadyTerminal => "Request has already reached a terminal state.",
        RequestInvalidated => "Request was invalidated by a canonical revision advance.",
        _ => "Scheduler operation was rejected."
    };
}
