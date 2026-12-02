namespace Trpg.Multiplayer.Api.Ai.Scheduling;

/// <summary>
/// Internal synchronized in-memory batch scheduler and request lifecycle state machine
/// for room-scoped public player action declarations.
/// </summary>
/// <remarks>
/// Trust boundary and Phase 3H caller obligations:
/// <list type="bullet">
/// <item>
/// <description>
/// This component does NOT authenticate callers, check room membership, check character ownership
/// or turn eligibility, read game state, or call AI providers. Phase 3H callers MUST authenticate
/// the player, verify room existence, membership, character ownership/eligibility, and supply the
/// exact canonical revision under the existing room mutation gate before calling this scheduler.
/// </description>
/// </item>
/// <item>
/// <description>
/// Completing a request with an exact token does NOT authorize publishing narrative output.
/// Phase 3H callers MUST re-check room existence, membership, and exact canonical revision under
/// the room mutation gate before applying or broadcasting any AI output.
/// </description>
/// </item>
/// <item>
/// <description>
/// This narrow MVP performs no automatic clock-based expiration or background timers.
/// Phase 3H callers MUST explicitly cancel in-flight requests on provider timeout and call
/// <see cref="RemoveRoom"/> when a room closes.
/// </description>
/// </item>
/// <item>
/// <description>
/// <see cref="RemoveRoom"/> clears per-room high-watermark and terminal metadata without retaining
/// unbounded tombstones. After removal, Phase 3H callers MUST re-authenticate and verify room
/// existence and canonical revision before issuing any subsequent call for that room identifier.
/// </description>
/// </item>
/// </list>
/// </remarks>
internal interface IAiNarrativeBatchScheduler
{
    int TrackedRoomCount { get; }

    AiBatchSubmitResult SubmitDeclaration(
        string roomId,
        long baseRevision,
        string playerId,
        string characterId,
        string actionText);

    AiBatchSealResult SealBatch(string roomId, long expectedBaseRevision);

    AiRequestTransitionResult CompleteRequest(string roomId, Guid requestId, long baseRevision);

    AiRequestTransitionResult CompleteRequest(AiNarrativeRequestToken token);

    AiRequestTransitionResult FailRequest(
        string roomId,
        Guid requestId,
        long baseRevision,
        AiRequestFailureReason failureReason = AiRequestFailureReason.ProviderError);

    AiRequestTransitionResult FailRequest(
        AiNarrativeRequestToken token,
        AiRequestFailureReason failureReason = AiRequestFailureReason.ProviderError);

    AiRequestTransitionResult CancelRequest(string roomId, Guid requestId, long baseRevision);

    AiRequestTransitionResult CancelRequest(AiNarrativeRequestToken token);

    AiRevisionInvalidationResult InvalidateRevision(string roomId, long canonicalRevision);

    AiRoomRemovalResult RemoveRoom(string roomId);

    AiRoomSchedulerSnapshot? TryGetRoomSnapshot(string roomId);
}
