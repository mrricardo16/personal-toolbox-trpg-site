namespace Trpg.Multiplayer.Api.Persistence;

/// <summary>
/// Server-internal persistence boundary for durable campaign checkpoints.
/// Never exposed directly as an HTTP endpoint and never returns raw unvalidated client JSON.
/// Parent integration must enforce room/player authentication and room-gate serialization around calls.
/// </summary>
internal interface ICampaignCheckpointRepository
{
    Task<CheckpointOperationResult<bool>> InitializeAsync(CancellationToken cancellationToken = default);

    Task<CheckpointOperationResult<SavedCheckpointReceipt>> SaveAsync(
        CheckpointEnvelope envelope,
        long expectedCheckpointRevision,
        CancellationToken cancellationToken = default);

    Task<CheckpointOperationResult<LoadedCampaignCheckpoint>> LoadLatestAsync(
        Guid campaignId,
        CancellationToken cancellationToken = default);

    Task<CheckpointOperationResult<LoadedCampaignCheckpoint>> LoadRevisionAsync(
        Guid campaignId,
        long checkpointRevision,
        CancellationToken cancellationToken = default);

    Task<CheckpointOperationResult<IReadOnlyList<CampaignCheckpointMetadata>>> ListCampaignsAsync(
        int maxCount = 64,
        CancellationToken cancellationToken = default);
}
