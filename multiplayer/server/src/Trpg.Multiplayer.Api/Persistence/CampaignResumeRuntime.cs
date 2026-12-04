using System.Collections.Concurrent;
using Trpg.Multiplayer.Api.Ai.Runtime;
using Trpg.Multiplayer.Api.Characters;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Realtime;
using Trpg.Multiplayer.Api.Rooms;
using Trpg.Multiplayer.Api.Scenario;

namespace Trpg.Multiplayer.Api.Persistence;

internal sealed class CampaignResumeRuntime(
    IRoomStore rooms,
    IGameStateStore games,
    RoomCharacterSheetStore sheets,
    RoomScenarioCatalog scenarios,
    AiNarrativeRuntimeOrchestrator narrative,
    Coc7CharacterCreationService characterCreation,
    CampaignCheckpointRuntime checkpoints,
    MemberRecoveryProofs recoveryProofs,
    IPlayerSessionStore sessions,
    IInviteCodeRegistry inviteCodes)
{
    private readonly ConcurrentDictionary<Guid, HashSet<Guid>> unclaimedMembers = new();

    internal void RemoveRoomUnderGate(Guid roomId) => unclaimedMembers.TryRemove(roomId, out _);

    internal async Task<CheckpointOperationResult<RoomJoinedResponse>> ResumeUnderGateAsync(
        Guid campaignId, Guid roomId, Guid playerId, string proof, ICampaignCheckpointRepository repository,
        CancellationToken cancellationToken)
    {
        var loaded = await repository.LoadLatestAsync(campaignId, cancellationToken);
        if (!loaded.IsSuccess)
        {
            return Fail(loaded.Error == CheckpointErrorCode.NotFound
                ? CheckpointErrorCode.RecoveryProofRejected : loaded.Error!.Value);
        }

        var envelope = loaded.Value!.Envelope;
        var member = envelope.RoomMembership.Players.SingleOrDefault(candidate => candidate.PlayerId == playerId);
        if (envelope.CampaignId != campaignId || envelope.RoomId != roomId || member is null
            || !MemberRecoveryProofs.Matches(proof, member.RecoveryVerifier))
        {
            return Fail(CheckpointErrorCode.RecoveryProofRejected);
        }

        var summary = checkpoints.GetSummaryUnderGate(roomId);
        var isActive = rooms.TryGet(roomId, out var activeRoom);
        if (isActive && (summary?.CampaignId != campaignId
            || !unclaimedMembers.TryGetValue(roomId, out var unclaimed) || !unclaimed.Contains(playerId)
            || !activeRoom!.Players.Any(player => player.PlayerId == playerId && player.IsHost == member.IsHost)))
        {
            return Fail(CheckpointErrorCode.RoomAlreadyActive);
        }

        if (isActive && summary!.CheckpointRevision != envelope.CheckpointRevision)
        {
            return Fail(CheckpointErrorCode.StaleCheckpointRevision);
        }

        if (!isActive && !member.IsHost)
        {
            return Fail(CheckpointErrorCode.HostMustResume);
        }

        if (envelope.CheckpointRevision == long.MaxValue || envelope.RoomMembership.Status == RoomStatus.Closed
            || (envelope.ScenarioRef is null) != (envelope.ScenarioRuntime is null)
            || envelope.RoomMembership.Players.Any(player => player.RecoveryVerifier is null)
            || !HasSupportedProgress(envelope.ScenarioProgress))
        {
            return Fail(CheckpointErrorCode.UnsupportedRuntimeState);
        }

        var freshProof = MemberRecoveryProofs.Generate(roomId, playerId);
        var verifier = MemberRecoveryProofs.Verifier(freshProof);
        var membership = envelope.RoomMembership;
        var now = DateTimeOffset.UtcNow;
        var next = new CheckpointEnvelope(envelope.SchemaVersion, campaignId, roomId, envelope.CheckpointRevision + 1,
            envelope.GameRevision, envelope.RoomRevision, envelope.CreatedAtUtc,
            now > envelope.UpdatedAtUtc ? now : envelope.UpdatedAtUtc,
            envelope.ScenarioRef,
            new(membership.SectionVersion, roomId, membership.HostPlayerId, membership.MaxPlayers, membership.Status,
                membership.RoomRevision, membership.CreatedAtUtc,
                membership.Players.Select(player => player.PlayerId == playerId
                    ? new RoomMemberCheckpointRecord(playerId, player.Nickname, player.IsHost, player.IsReady, verifier)
                    : player), membership.AiConfiguration),
            envelope.CanonicalGame, envelope.CharacterSheets, envelope.ScenarioProgress, envelope.PrivateKnowledge,
            envelope.PublicNarration, envelope.ScenarioRuntime);

        if (isActive)
        {
            return await ClaimAsync(activeRoom!, member, freshProof, next, repository, cancellationToken);
        }

        var restored = CanonicalCheckpointAdapter.Restore(envelope);
        if (!restored.IsSuccess)
        {
            return Fail(restored.Error!.Value);
        }

        var state = restored.Value!;
        var restoredSheets = RebuildSheets(state);
        if (restoredSheets is null || games.Exists(roomId))
        {
            return Fail(CheckpointErrorCode.UnsupportedRuntimeState);
        }

        return await OpenAsync(state, restoredSheets, member, freshProof, next, repository, cancellationToken);
    }

    private async Task<CheckpointOperationResult<RoomJoinedResponse>> OpenAsync(
        RestoredCanonicalCampaignState state, IReadOnlyList<ValidatedCharacterSheetV1> restoredSheets,
        RoomMemberCheckpointRecord member, string proof, CheckpointEnvelope next,
        ICampaignCheckpointRepository repository, CancellationToken cancellationToken)
    {
        var room = state.Room;
        var roomId = room.RoomId;
        var sheetsAdded = false;
        var pinAdded = false;
        var narrativeAdded = false;
        var gameAdded = false;
        var roomAdded = false;
        var claimsAdded = false;
        var committed = false;
        try
        {
            // No valid bearer exists for this room during staging. All room mutations use this room gate.
            sheetsAdded = sheets.TryRestoreRoom(roomId, restoredSheets);
            pinAdded = sheetsAdded && state.GameState.Scenario is { } scenario && scenarios.TryRestorePinned(roomId, scenario.Package);
            narrativeAdded = sheetsAdded && (state.GameState.Scenario is null || pinAdded)
                && narrative.TryRestoreCheckpointUnderGate(room, state.GameState.Revision, state.NarrativeHistory);
            gameAdded = narrativeAdded && games.TryAdd(state.GameState);
            roomAdded = gameAdded && rooms.TryAdd(room);
            claimsAdded = roomAdded && unclaimedMembers.TryAdd(roomId, room.Players.Select(player => player.PlayerId).ToHashSet());
            if (!claimsAdded)
            {
                return Fail(CheckpointErrorCode.RoomAlreadyActive);
            }

            var result = await ClaimAsync(room, member, proof, next, repository, cancellationToken);
            committed = result.IsSuccess;
            return result;
        }
        finally
        {
            if (!committed)
            {
                if (claimsAdded) RemoveRoomUnderGate(roomId);
                if (roomAdded) rooms.TryRemove(roomId, out _);
                if (gameAdded) games.TryRemove(roomId, out _);
                if (narrativeAdded) narrative.RemoveRestoredCheckpointUnderGate(roomId);
                if (pinAdded) scenarios.RemoveRoom(roomId);
                if (sheetsAdded) sheets.RemoveRoom(roomId);
            }
        }
    }

    private async Task<CheckpointOperationResult<RoomJoinedResponse>> ClaimAsync(
        RoomSession room, RoomMemberCheckpointRecord member, string proof,
        CheckpointEnvelope next, ICampaignCheckpointRepository repository, CancellationToken cancellationToken)
    {
        var token = sessions.Create(member.PlayerId, room.RoomId, member.IsHost);
        var committed = false;
        try
        {
            var response = new RoomJoinedResponse(member.PlayerId, token, RoomSnapshotMapper.ToSnapshot(room, inviteCodes), proof);
            var saved = await repository.SaveAsync(next, next.CheckpointRevision - 1, cancellationToken);
            if (!saved.IsSuccess)
            {
                return CheckpointOperationResult<RoomJoinedResponse>.Failure(saved.Error!.Value, saved.CurrentCheckpointRevision);
            }

            committed = true;
            unclaimedMembers[room.RoomId].Remove(member.PlayerId);
            foreach (var player in next.RoomMembership.Players)
            {
                recoveryProofs.Set(room.RoomId, player.PlayerId, player.RecoveryVerifier!);
            }

            checkpoints.UpdateAfterResume(next);
            return CheckpointOperationResult<RoomJoinedResponse>.Success(response);
        }
        finally
        {
            if (!committed)
            {
                sessions.Remove(token);
            }
        }
    }

    private ValidatedCharacterSheetV1[]? RebuildSheets(RestoredCanonicalCampaignState state)
    {
        var records = state.CharacterSheets.Sheets;
        if ((records.Count > 0 || state.ScenarioRef is not null) && records.Count != state.GameState.Characters.Count)
        {
            return null;
        }

        var result = new List<ValidatedCharacterSheetV1>();
        foreach (var record in records)
        {
            var attrs = record.Attributes;
            var draft = new CharacterSheetDraftV1(record.SheetSchemaVersion, record.System,
                new(record.Profile.Name, record.Profile.Age, record.Profile.Background), record.CreationMethod,
                new(attrs.Str, attrs.Con, attrs.Siz, attrs.Dex, attrs.App, attrs.Int, attrs.Pow, attrs.Edu),
                record.Luck, record.OccupationId, record.OccupationFormulaId, record.OccupationChoices,
                record.Allocations.Select(item => new SkillAllocationDraft(item.SkillId, item.OccupationPoints, item.InterestPoints)).ToArray());
            var sheet = characterCreation.RebuildCheckpointSheet(new(state.Room.RoomId, record.OwnerPlayerId), draft);
            var character = state.GameState.Characters.Single(item => item.CharacterId == record.CharacterId);
            if (sheet is null || sheet.Derived.InitialHp != record.InitialHp || sheet.Derived.InitialSan != record.InitialSan
                || sheet.Derived.MaxHp != character.Health.MaxHp || character.Name != sheet.Profile.Name
                || sheet.SkillPointPools.OccupationTotal != record.OccupationPointsTotal
                || sheet.SkillPointPools.InterestTotal != record.InterestPointsTotal
                || sheet.Skills.Count != record.ComputedSkills.Count
                || sheet.Skills.Any(skill => record.ComputedSkills.GetValueOrDefault(skill.SkillId, -1) != skill.FinalValue))
            {
                return null;
            }

            var checks = CharacterRuntimeMapper.BuildRuntimeCheckValues(sheet);
            if (checks.Count != character.CheckValues.Count
                || checks.Any(pair => character.CheckValues.GetValueOrDefault(pair.Key, -1) != pair.Value))
            {
                return null;
            }

            result.Add(sheet);
        }

        return result.ToArray();
    }

    private static bool HasSupportedProgress(ScenarioProgressCheckpointSection progress) =>
        progress.VisitedSceneIds.SequenceEqual([progress.CurrentSceneId])
        && progress.CompletedSceneIds.Count == 0 && progress.Flags.Count == 0
        && progress.Tension == 0 && progress.Progress == 0 && progress.EndingId is null;

    private static CheckpointOperationResult<RoomJoinedResponse> Fail(CheckpointErrorCode code) =>
        CheckpointOperationResult<RoomJoinedResponse>.Failure(code);
}
