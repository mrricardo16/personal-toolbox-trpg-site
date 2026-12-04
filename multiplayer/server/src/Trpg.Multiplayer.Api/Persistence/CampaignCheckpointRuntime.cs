using System.Collections.Concurrent;
using Trpg.Multiplayer.Api.Ai.Runtime;
using Trpg.Multiplayer.Api.Characters;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Rooms;
using Trpg.Multiplayer.Api.Scenario;

namespace Trpg.Multiplayer.Api.Persistence;

internal sealed class CampaignCheckpointRuntime(
    IGameStateStore games,
    GameCoordinator gameCoordinator,
    RoomCharacterSheetStore sheets,
    RoomScenarioCatalog scenarios,
    AiNarrativeRuntimeOrchestrator narrative,
    CombatStartOperationStore combatStarts,
    MemberRecoveryProofs recoveryProofs)
{
    private readonly ConcurrentDictionary<Guid, CheckpointSummary> summaries = new();

    internal CheckpointSummary? GetSummaryUnderGate(Guid roomId) => summaries.GetValueOrDefault(roomId);

    internal void RemoveRoom(Guid roomId) => summaries.TryRemove(roomId, out _);

    internal void UpdateAfterResume(CheckpointEnvelope envelope) => summaries[envelope.RoomId] = new(
        envelope.CampaignId, envelope.CheckpointRevision, envelope.GameRevision, envelope.RoomRevision,
        envelope.CreatedAtUtc, envelope.UpdatedAtUtc);

    internal async Task<CheckpointOperationResult<CheckpointSummary>> SaveUnderGateAsync(
        RoomSession room, ICampaignCheckpointRepository repository, long expectedRevision, CancellationToken cancellationToken)
    {
        var previous = GetSummaryUnderGate(room.RoomId);
        var currentRevision = previous?.CheckpointRevision ?? 0;
        if (expectedRevision != currentRevision)
        {
            return CheckpointOperationResult<CheckpointSummary>.Failure(CheckpointErrorCode.StaleCheckpointRevision, currentRevision);
        }

        if (expectedRevision == long.MaxValue || !games.TryGet(room.RoomId, out var game) || game is null
            || gameCoordinator.HasInvestigationConsistencyFailure(room.RoomId))
        {
            return CheckpointOperationResult<CheckpointSummary>.Failure(CheckpointErrorCode.UnsupportedRuntimeState);
        }

        if (game.Combat is not null || combatStarts.HasUnresolvedOperation(room.RoomId))
        {
            return CheckpointOperationResult<CheckpointSummary>.Failure(CheckpointErrorCode.UnsupportedCombatState);
        }

        var pinned = scenarios.GetPinned(room.RoomId)?.Ref;
        if (pinned != game.Scenario?.Package.Ref)
        {
            return CheckpointOperationResult<CheckpointSummary>.Failure(CheckpointErrorCode.UnsupportedRuntimeState);
        }

        var verifiers = new Dictionary<Guid, string>();
        foreach (var player in room.Players)
        {
            if (recoveryProofs.Get(room.RoomId, player.PlayerId) is not { } verifier)
            {
                return CheckpointOperationResult<CheckpointSummary>.Failure(CheckpointErrorCode.UnsupportedRuntimeState);
            }

            verifiers.Add(player.PlayerId, verifier);
        }

        var (history, pendingAi, pendingDeclarations) = narrative.CaptureForCheckpointUnderGate(room.RoomId);
        var sheetSection = CaptureSheets(room, game);
        if (sheetSection is null)
        {
            return CheckpointOperationResult<CheckpointSummary>.Failure(CheckpointErrorCode.UnsupportedRuntimeState);
        }

        var now = DateTimeOffset.UtcNow;
        var campaignId = previous?.CampaignId ?? Guid.NewGuid();
        var createdAt = previous?.CreatedAtUtc ?? now;
        if (previous is not null && now < previous.UpdatedAtUtc)
        {
            now = previous.UpdatedAtUtc;
        }

        var envelope = CanonicalCheckpointAdapter.Capture(new(
            campaignId, expectedRevision + 1, createdAt, now, room, game, history,
            pinned is null ? null : new CheckpointScenarioRef(pinned.ScenarioId, pinned.Version, pinned.ContentSha256),
            sheetSection, hasInFlightAiOperation: pendingAi, hasPendingNarrativeDeclarations: pendingDeclarations,
            omitProviderConfiguration: true, recoveryVerifiers: verifiers));
        if (!envelope.IsSuccess)
        {
            return CheckpointOperationResult<CheckpointSummary>.Failure(envelope.Error!.Value);
        }

        var saved = await repository.SaveAsync(envelope.Value!, expectedRevision, cancellationToken);
        if (!saved.IsSuccess)
        {
            return CheckpointOperationResult<CheckpointSummary>.Failure(saved.Error!.Value, saved.CurrentCheckpointRevision);
        }

        var receipt = saved.Value!;
        var summary = new CheckpointSummary(receipt.CampaignId, receipt.CheckpointRevision,
            receipt.GameRevision, receipt.RoomRevision, createdAt, receipt.UpdatedAtUtc);
        summaries[room.RoomId] = summary;
        return CheckpointOperationResult<CheckpointSummary>.Success(summary);
    }

    private CharacterSheetsCheckpointSection? CaptureSheets(RoomSession room, MultiplayerGameState game)
    {
        var records = new List<CharacterSheetCheckpointRecord>();
        var roomSheets = sheets.ForMembers(room);
        if ((roomSheets.Length > 0 || game.Scenario is not null) && roomSheets.Length != game.Characters.Count)
        {
            return null;
        }

        foreach (var sheet in roomSheets)
        {
            var character = game.Characters.SingleOrDefault(item => item.OwnerPlayerId == sheet.OwnerPlayerId);
            var checkValues = CharacterRuntimeMapper.BuildRuntimeCheckValues(sheet);
            if (character is null || sheet.RoomId != room.RoomId || character.Name != sheet.Profile.Name
                || character.Health.MaxHp != sheet.Derived.MaxHp
                || character.CheckValues.Count != checkValues.Count
                || checkValues.Any(pair => !character.CheckValues.TryGetValue(pair.Key, out var value) || value != pair.Value))
            {
                return null;
            }

            var profile = sheet.Profile;
            var attrs = sheet.Attributes;
            records.Add(new CharacterSheetCheckpointRecord(
                character.CharacterId, sheet.OwnerPlayerId, sheet.SchemaVersion, sheet.System,
                new(profile.Name, profile.Age, profile.Background), sheet.CreationMethod,
                new(attrs.Str, attrs.Con, attrs.Siz, attrs.Dex, attrs.App, attrs.Int, attrs.Pow, attrs.Edu),
                sheet.Luck, sheet.Derived.InitialHp, sheet.Derived.InitialSan, sheet.OccupationId,
                sheet.OccupationFormulaId, sheet.OccupationChoices,
                sheet.Skills.Where(skill => skill.OccupationPoints != 0 || skill.InterestPoints != 0)
                    .Select(skill => new SkillAllocationCheckpointRecord(skill.SkillId, skill.OccupationPoints, skill.InterestPoints))
                    .ToArray(),
                sheet.Skills.ToDictionary(skill => skill.SkillId, skill => skill.FinalValue, StringComparer.Ordinal),
                sheet.SkillPointPools.OccupationTotal, sheet.SkillPointPools.InterestTotal,
                sheet.Provenance.CreationMethod));
        }

        return new(CheckpointProtocol.CharacterSheetsSectionVersion, records);
    }
}

internal sealed record CheckpointSummary(
    Guid CampaignId, long CheckpointRevision, long GameRevision, long RoomRevision,
    DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc);
