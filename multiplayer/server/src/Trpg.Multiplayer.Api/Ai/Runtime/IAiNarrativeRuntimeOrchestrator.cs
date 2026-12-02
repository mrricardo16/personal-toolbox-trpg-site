namespace Trpg.Multiplayer.Api.Ai.Runtime;

/// <summary>
/// Internal server-side narrative orchestration core composing room/game authoritative snapshots,
/// <see cref="Rooms.RoomMutationDeliveryGate"/> serialization, Phase 3E context building,
/// Phase 3F batch scheduling, Phase 3D proposal validation, and Phase 3G immutable narrative history.
/// </summary>
internal interface IAiNarrativeRuntimeOrchestrator
{
    Task<AiNarrativeRuntimeResult<AiNarrativeViewerProjection>> GetProjectionAsync(
        Guid roomId,
        Guid viewerPlayerId,
        string? sessionToken = null);

    Task<AiNarrativeRuntimeResult<AiNarrativeViewerProjection>> DeclareActionAsync(
        DeclareNarrativeActionCommand command);

    Task<AiNarrativeRuntimeResult<AiNarrativeGenerateOutcome>> GenerateAsync(
        GenerateNarrativeCommand command,
        CancellationToken cancellationToken = default);

    Task<AiNarrativeLifecycleResult> HandleMembershipChangedAsync(Guid roomId);

    Task<AiNarrativeLifecycleResult> HandleGameRevisionChangedAsync(Guid roomId, long canonicalGameRevision);

    Task<AiNarrativeLifecycleResult> HandleRoomClosedAsync(Guid roomId);
}
