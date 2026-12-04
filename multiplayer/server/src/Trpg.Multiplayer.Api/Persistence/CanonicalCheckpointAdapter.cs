using Trpg.Multiplayer.Api.Ai.Narrative;
using Trpg.Multiplayer.Api.Ai.Proposals;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Rooms;
using Trpg.Multiplayer.Api.Scenario;

namespace Trpg.Multiplayer.Api.Persistence;

internal sealed class CanonicalCheckpointCaptureInput
{
    public CanonicalCheckpointCaptureInput(
        Guid campaignId,
        long checkpointRevision,
        DateTimeOffset createdAtUtc,
        DateTimeOffset updatedAtUtc,
        RoomSession room,
        MultiplayerGameState gameState,
        AiNarrativeHistory? narrativeHistory = null,
        CheckpointScenarioRef? scenarioRef = null,
        CharacterSheetsCheckpointSection? characterSheets = null,
        ScenarioProgressCheckpointSection? scenarioProgress = null,
        IEnumerable<OwnerPrivateClueCheckpointRecord>? additionalOwnerClues = null,
        bool hasInFlightAiOperation = false,
        bool hasPendingNarrativeDeclarations = false,
        bool omitProviderConfiguration = false,
        IReadOnlyDictionary<Guid, string>? recoveryVerifiers = null)
    {
        CampaignId = campaignId;
        CheckpointRevision = checkpointRevision;
        CreatedAtUtc = createdAtUtc;
        UpdatedAtUtc = updatedAtUtc;
        Room = room;
        GameState = gameState;
        NarrativeHistory = narrativeHistory;
        ScenarioRef = scenarioRef;
        CharacterSheets = characterSheets;
        ScenarioProgress = scenarioProgress;
        AdditionalOwnerClues = Array.AsReadOnly((additionalOwnerClues ?? []).ToArray());
        HasInFlightAiOperation = hasInFlightAiOperation;
        HasPendingNarrativeDeclarations = hasPendingNarrativeDeclarations;
        OmitProviderConfiguration = omitProviderConfiguration;
        RecoveryVerifiers = recoveryVerifiers;
    }

    public Guid CampaignId { get; }

    public long CheckpointRevision { get; }

    public DateTimeOffset CreatedAtUtc { get; }

    public DateTimeOffset UpdatedAtUtc { get; }

    public RoomSession Room { get; }

    public MultiplayerGameState GameState { get; }

    public AiNarrativeHistory? NarrativeHistory { get; }

    public CheckpointScenarioRef? ScenarioRef { get; }

    public CharacterSheetsCheckpointSection? CharacterSheets { get; }

    public ScenarioProgressCheckpointSection? ScenarioProgress { get; }

    public IReadOnlyList<OwnerPrivateClueCheckpointRecord> AdditionalOwnerClues { get; }

    public bool HasInFlightAiOperation { get; }

    public bool HasPendingNarrativeDeclarations { get; }

    public bool OmitProviderConfiguration { get; }

    public IReadOnlyDictionary<Guid, string>? RecoveryVerifiers { get; }

    public override string ToString() =>
        $"CanonicalCheckpointCaptureInput(CampaignId={CampaignId:D}, CheckpointRevision={CheckpointRevision}, HasInFlightAi={HasInFlightAiOperation}, HasPendingDecl={HasPendingNarrativeDeclarations})";
}

internal sealed class RestoredCanonicalCampaignState
{
    public RestoredCanonicalCampaignState(
        Guid campaignId,
        long checkpointRevision,
        DateTimeOffset createdAtUtc,
        DateTimeOffset updatedAtUtc,
        CheckpointScenarioRef? scenarioRef,
        RoomSession room,
        MultiplayerGameState gameState,
        AiNarrativeHistory narrativeHistory,
        CharacterSheetsCheckpointSection characterSheets,
        ScenarioProgressCheckpointSection scenarioProgress,
        IReadOnlyList<OwnerPrivateClueCheckpointRecord> additionalOwnerClues)
    {
        CampaignId = campaignId;
        CheckpointRevision = checkpointRevision;
        CreatedAtUtc = createdAtUtc;
        UpdatedAtUtc = updatedAtUtc;
        ScenarioRef = scenarioRef;
        Room = room;
        GameState = gameState;
        NarrativeHistory = narrativeHistory;
        CharacterSheets = characterSheets;
        ScenarioProgress = scenarioProgress;
        AdditionalOwnerClues = Array.AsReadOnly((additionalOwnerClues ?? []).ToArray());
    }

    public Guid CampaignId { get; }

    public long CheckpointRevision { get; }

    public DateTimeOffset CreatedAtUtc { get; }

    public DateTimeOffset UpdatedAtUtc { get; }

    public CheckpointScenarioRef? ScenarioRef { get; }

    public RoomSession Room { get; }

    public MultiplayerGameState GameState { get; }

    public AiNarrativeHistory NarrativeHistory { get; }

    public CharacterSheetsCheckpointSection CharacterSheets { get; }

    public ScenarioProgressCheckpointSection ScenarioProgress { get; }

    public IReadOnlyList<OwnerPrivateClueCheckpointRecord> AdditionalOwnerClues { get; }

    public override string ToString() =>
        $"RestoredCanonicalCampaignState(CampaignId={CampaignId:D}, RoomId={Room.RoomId:D}, CheckpointRevision={CheckpointRevision}, GameRevision={GameState.Revision}, RoomRevision={Room.Revision})";
}

/// <summary>
/// Typed server-internal adapter between existing canonical runtime state
/// (<see cref="RoomSession"/>, <see cref="MultiplayerGameState"/>, <see cref="AiNarrativeHistory"/>)
/// and <see cref="CheckpointEnvelope"/>.
/// Fails closed on any combat/pending/in-flight/unrepresentable state; never silently discards fields
/// and never persists credentials, session/invite tokens, connection IDs, or transient connection status.
/// </summary>
internal static class CanonicalCheckpointAdapter
{
    public static CheckpointOperationResult<CheckpointEnvelope> Capture(CanonicalCheckpointCaptureInput? input)
    {
        if (input is null || input.Room is null || input.GameState is null)
        {
            return CheckpointOperationResult<CheckpointEnvelope>.Failure(CheckpointErrorCode.InvalidRequest);
        }

        if (input.HasInFlightAiOperation || input.HasPendingNarrativeDeclarations)
        {
            return CheckpointOperationResult<CheckpointEnvelope>.Failure(CheckpointErrorCode.UnsupportedRuntimeState);
        }

        if (input.GameState.Combat is not null)
        {
            return CheckpointOperationResult<CheckpointEnvelope>.Failure(CheckpointErrorCode.UnsupportedCombatState);
        }

        if (input.Room.RoomId == Guid.Empty || input.Room.RoomId != input.GameState.RoomId)
        {
            return CheckpointOperationResult<CheckpointEnvelope>.Failure(CheckpointErrorCode.InvalidEnvelope);
        }

        if (!Enum.IsDefined(input.Room.Status) || !Enum.IsDefined(input.GameState.Status))
        {
            return CheckpointOperationResult<CheckpointEnvelope>.Failure(CheckpointErrorCode.UnsupportedRuntimeState);
        }

        var canonicalRoomKey = input.Room.RoomId.ToString("D");
        if (input.NarrativeHistory is not null
            && !string.Equals(input.NarrativeHistory.RoomId, canonicalRoomKey, StringComparison.Ordinal))
        {
            return CheckpointOperationResult<CheckpointEnvelope>.Failure(CheckpointErrorCode.InvalidEnvelope);
        }

        var roomSection = CaptureRoomMembership(input.Room, input.OmitProviderConfiguration, input.RecoveryVerifiers);
        var gameResult = CaptureCanonicalGame(input.GameState);
        if (!gameResult.IsSuccess)
        {
            return CheckpointOperationResult<CheckpointEnvelope>.Failure(gameResult.Error!.Value);
        }

        var investigation = input.GameState.Investigation;
        var scenario = input.GameState.Scenario;
        if (scenario is not null && (input.ScenarioRef?.ScenarioId != scenario.Package.Ref.ScenarioId
            || input.ScenarioRef.Version != scenario.Package.Ref.Version
            || input.ScenarioRef.ContentSha256 != scenario.Package.Ref.ContentSha256))
        {
            return CheckpointOperationResult<CheckpointEnvelope>.Failure(CheckpointErrorCode.InvalidEnvelope);
        }

        if (input.ScenarioProgress is not null
            && !string.Equals(input.ScenarioProgress.CurrentSceneId, investigation.SceneId, StringComparison.Ordinal))
        {
            return CheckpointOperationResult<CheckpointEnvelope>.Failure(CheckpointErrorCode.InvalidEnvelope);
        }

        var scenarioProgress = input.ScenarioProgress ?? new ScenarioProgressCheckpointSection(
            CheckpointProtocol.ScenarioProgressSectionVersion,
            investigation.SceneId,
            [investigation.SceneId],
            [],
            new Dictionary<string, string>(StringComparer.Ordinal),
            tension: 0,
            progress: 0,
            endingId: null);

        var privateKnowledge = CapturePrivateKnowledge(investigation, input.AdditionalOwnerClues);
        var publicNarration = CapturePublicNarration(input.NarrativeHistory);
        var characterSheets = input.CharacterSheets ?? CharacterSheetsCheckpointSection.Empty;

        var envelope = new CheckpointEnvelope(
            CheckpointProtocol.EnvelopeSchemaVersion,
            input.CampaignId,
            input.Room.RoomId,
            input.CheckpointRevision,
            input.GameState.Revision,
            input.Room.Revision,
            input.CreatedAtUtc.ToUniversalTime(),
            input.UpdatedAtUtc.ToUniversalTime(),
            input.ScenarioRef,
            roomSection,
            gameResult.Value!,
            characterSheets,
            scenarioProgress,
            privateKnowledge,
            publicNarration,
            scenario is null ? null : ScenarioRuntimeCheckpointV1.Capture(scenario));

        var validationError = CheckpointValidator.Validate(envelope);
        if (validationError is not null)
        {
            return CheckpointOperationResult<CheckpointEnvelope>.Failure(validationError.Value);
        }

        return CheckpointOperationResult<CheckpointEnvelope>.Success(envelope);
    }

    public static CheckpointOperationResult<RestoredCanonicalCampaignState> Restore(
        CheckpointEnvelope? envelope,
        bool allowAdditionalOwnerClues = false)
    {
        var validationError = CheckpointValidator.Validate(envelope);
        if (validationError is not null)
        {
            return CheckpointOperationResult<RestoredCanonicalCampaignState>.Failure(validationError.Value);
        }

        var validEnvelope = envelope!;
        if (!string.Equals(validEnvelope.CanonicalGame.CombatStateKind, CheckpointProtocol.CombatStateKindNone, StringComparison.Ordinal))
        {
            return CheckpointOperationResult<RestoredCanonicalCampaignState>.Failure(CheckpointErrorCode.UnsupportedCombatState);
        }

        if (!allowAdditionalOwnerClues && validEnvelope.PrivateKnowledge.AdditionalOwnerClues.Count > 0)
        {
            return CheckpointOperationResult<RestoredCanonicalCampaignState>.Failure(CheckpointErrorCode.UnsupportedRuntimeState);
        }

        if (!InvestigationDefinition.TryGetScene(validEnvelope.ScenarioProgress.CurrentSceneId, out _))
        {
            return CheckpointOperationResult<RestoredCanonicalCampaignState>.Failure(CheckpointErrorCode.UnsupportedRuntimeState);
        }

        var restoredRoom = RestoreRoomMembership(validEnvelope.RoomMembership);
        var restoredCharactersResult = RestoreCharacters(validEnvelope.CanonicalGame.Characters);
        if (!restoredCharactersResult.IsSuccess)
        {
            return CheckpointOperationResult<RestoredCanonicalCampaignState>.Failure(restoredCharactersResult.Error!.Value);
        }

        var restoredInvestigationResult = RestoreInvestigation(
            validEnvelope.ScenarioProgress.CurrentSceneId,
            validEnvelope.PrivateKnowledge.InvestigationAttempts);
        if (!restoredInvestigationResult.IsSuccess)
        {
            return CheckpointOperationResult<RestoredCanonicalCampaignState>.Failure(restoredInvestigationResult.Error!.Value);
        }

        var restoredNarrativeResult = RestoreNarrativeHistory(
            validEnvelope.RoomId,
            validEnvelope.PublicNarration);
        if (!restoredNarrativeResult.IsSuccess)
        {
            return CheckpointOperationResult<RestoredCanonicalCampaignState>.Failure(restoredNarrativeResult.Error!.Value);
        }

        var lastCheck = validEnvelope.CanonicalGame.LastCheck is { } check
            ? RestoreGameCheck(check)
            : null;

        var restoredGameState = new MultiplayerGameState(
            validEnvelope.CanonicalGame.RoomId,
            validEnvelope.CanonicalGame.GameRevision,
            validEnvelope.CanonicalGame.Status,
            validEnvelope.CanonicalGame.CreatedAtUtc,
            restoredCharactersResult.Value!,
            lastCheck,
            combat: null,
            restoredInvestigationResult.Value!,
            validEnvelope.ScenarioRuntime?.Restore(validEnvelope.CreatedAtUtc));

        return CheckpointOperationResult<RestoredCanonicalCampaignState>.Success(
            new RestoredCanonicalCampaignState(
                validEnvelope.CampaignId,
                validEnvelope.CheckpointRevision,
                validEnvelope.CreatedAtUtc,
                validEnvelope.UpdatedAtUtc,
                validEnvelope.ScenarioRef,
                restoredRoom,
                restoredGameState,
                restoredNarrativeResult.Value!,
                validEnvelope.CharacterSheets,
                validEnvelope.ScenarioProgress,
                validEnvelope.PrivateKnowledge.AdditionalOwnerClues));
    }

    private static RoomMembershipCheckpointSection CaptureRoomMembership(RoomSession room, bool omitProviderConfiguration,
        IReadOnlyDictionary<Guid, string>? recoveryVerifiers)
    {
        var players = new RoomMemberCheckpointRecord[room.Players.Count];
        for (var i = 0; i < room.Players.Count; i++)
        {
            var player = room.Players[i];
            // Transient live connection state (IsConnected) is intentionally excluded from durable checkpoints.
            players[i] = new RoomMemberCheckpointRecord(
                player.PlayerId,
                player.Nickname,
                player.IsHost,
                player.IsReady,
                recoveryVerifiers?.GetValueOrDefault(player.PlayerId));
        }

        // Only non-secret provider metadata is persisted; credentials and CredentialPresent are never persisted.
        RoomAiConfigurationCheckpointRecord? aiConfig = !omitProviderConfiguration && room.AiConfiguration is { } ai
            ? new RoomAiConfigurationCheckpointRecord(ai.Provider, ai.Endpoint, ai.Model)
            : null;

        return new RoomMembershipCheckpointSection(
            CheckpointProtocol.RoomMembershipSectionVersion,
            room.RoomId,
            room.HostPlayerId,
            room.MaxPlayers,
            room.Status,
            room.Revision,
            room.CreatedAt.ToUniversalTime(),
            players,
            aiConfig);
    }

    private static CheckpointOperationResult<CanonicalGameCheckpointSection> CaptureCanonicalGame(
        MultiplayerGameState gameState)
    {
        var characters = new CanonicalCharacterCheckpointRecord[gameState.Characters.Count];
        for (var i = 0; i < gameState.Characters.Count; i++)
        {
            var character = gameState.Characters[i];
            if (character.CombatLoadout is null
                || character.CombatLoadout.Weapon is null
                || !string.Equals(character.CombatLoadout.Weapon.Mode, CheckpointProtocol.SupportedWeaponMode, StringComparison.Ordinal))
            {
                return CheckpointOperationResult<CanonicalGameCheckpointSection>.Failure(CheckpointErrorCode.UnsupportedCombatState);
            }

            characters[i] = new CanonicalCharacterCheckpointRecord(
                character.CharacterId,
                character.OwnerPlayerId,
                character.Name,
                character.CheckValues,
                CaptureHealth(character.Health),
                new CharacterCombatLoadoutCheckpointRecord(
                    character.CombatLoadout.Weapon.WeaponId,
                    character.CombatLoadout.Weapon.Label,
                    character.CombatLoadout.Weapon.Damage.Text,
                    character.CombatLoadout.Weapon.AddsDamageBonus,
                    character.CombatLoadout.Weapon.Mode,
                    character.CombatLoadout.FixedArmor));
        }

        var lastCheck = gameState.LastCheck is { } check ? CaptureGameCheck(check) : null;

        return CheckpointOperationResult<CanonicalGameCheckpointSection>.Success(
            new CanonicalGameCheckpointSection(
                CheckpointProtocol.CanonicalGameSectionVersion,
                gameState.RoomId,
                gameState.Revision,
                gameState.Status,
                gameState.CreatedAt.ToUniversalTime(),
                characters,
                lastCheck,
                CheckpointProtocol.CombatStateKindNone));
    }

    private static CharacterHealthCheckpointRecord CaptureHealth(CharacterHealthState health)
    {
        DyingEpisodeCheckpointRecord? dyingEpisode = health.DyingEpisode is { } ep
            ? new DyingEpisodeCheckpointRecord(
                ep.SourceEventKey,
                ep.Checks.Select(c => new DyingCheckCheckpointRecord(
                    c.Ordinal,
                    c.Roll,
                    c.Target,
                    c.Success,
                    c.SourceId,
                    c.OccurredAt?.ToUniversalTime())),
                ep.NextRoundOrdinal,
                ep.RoundChecksManaged)
            : null;

        StabilizedConditionCheckpointRecord? stabilized = health.Stabilized is { } stab
            ? new StabilizedConditionCheckpointRecord(
                stab.SourceId,
                stab.Reason,
                stab.FirstAidTarget,
                stab.FirstAidRoll,
                stab.OccurredAt?.ToUniversalTime())
            : null;

        DeadConditionCheckpointRecord? deadCondition = health.DeadCondition is { } dead
            ? new DeadConditionCheckpointRecord(
                dead.SourceEventKey,
                dead.Reason,
                dead.OccurredAt?.ToUniversalTime())
            : null;

        var treatments = health.TreatmentHistory.Select(t => new TreatmentCheckpointRecord(
            t.SourceId,
            t.Target,
            t.Roll,
            t.Success,
            t.WithinHour,
            t.HpBefore,
            t.HpAfter,
            t.HealedHp,
            t.WasDying,
            t.WasUnconscious,
            t.StabilizedDying,
            t.RousedUnconscious,
            t.OccurredAt?.ToUniversalTime()));

        var damageHistory = health.History.Select(CaptureDamageEvent);
        var lastDamageEvent = health.LastDamageEvent is { } last ? CaptureDamageEvent(last) : null;

        return new CharacterHealthCheckpointRecord(
            health.CurrentHp,
            health.MaxHp,
            health.Con,
            health.MajorWound,
            health.Unconscious,
            dyingEpisode,
            stabilized,
            deadCondition,
            treatments,
            damageHistory,
            lastDamageEvent);
    }

    private static HpDamageEventCheckpointRecord CaptureDamageEvent(HpDamageEvent ev) => new(
        ev.EventKey,
        ev.Damage,
        ev.MajorWound,
        ev.InstantDeath,
        ev.ConCheck is { } check ? new HpConCheckCheckpointRecord(check.Roll, check.Target, check.Success) : null);

    private static GameCheckCheckpointRecord CaptureGameCheck(GameCheckRecord check) => new(
        check.CheckId,
        check.PlayerId,
        check.CharacterId,
        check.CheckKey,
        check.Target,
        check.Roll,
        check.SuccessLevel,
        check.Passed,
        check.GameRevision,
        check.CreatedAt.ToUniversalTime());

    private static PrivateKnowledgeCheckpointSection CapturePrivateKnowledge(
        InvestigationState investigation,
        IReadOnlyList<OwnerPrivateClueCheckpointRecord> additionalOwnerClues)
    {
        var attempts = new InvestigationAttemptCheckpointRecord[investigation.Attempts.Count];
        for (var i = 0; i < investigation.Attempts.Count; i++)
        {
            var attempt = investigation.Attempts[i];
            DiscoveredClueCheckpointRecord? clue = attempt.DiscoveredClue is { } discovered
                ? new DiscoveredClueCheckpointRecord(
                    discovered.ClueId,
                    discovered.Title,
                    discovered.Text,
                    discovered.SourceCheckId,
                    discovered.GameRevision,
                    discovered.DiscoveredAt.ToUniversalTime())
                : null;

            attempts[i] = new InvestigationAttemptCheckpointRecord(
                attempt.PlayerId,
                attempt.CharacterId,
                attempt.ActionId,
                CaptureGameCheck(attempt.Check),
                attempt.GameRevision,
                clue,
                attempt.CreatedAt.ToUniversalTime());
        }

        return new PrivateKnowledgeCheckpointSection(
            CheckpointProtocol.PrivateKnowledgeSectionVersion,
            attempts,
            additionalOwnerClues);
    }

    private static PublicNarrationCheckpointSection CapturePublicNarration(AiNarrativeHistory? history)
    {
        if (history is null)
        {
            return PublicNarrationCheckpointSection.Empty;
        }

        var entries = new PublicNarrationEntryCheckpointRecord[history.Entries.Count];
        for (var i = 0; i < history.Entries.Count; i++)
        {
            var entry = history.Entries[i];
            entries[i] = new PublicNarrationEntryCheckpointRecord(
                entry.Sequence,
                entry.RequestId,
                entry.BaseRevision,
                entry.Narrative);
        }

        return new PublicNarrationCheckpointSection(
            CheckpointProtocol.PublicNarrationSectionVersion,
            history.Sequence,
            entries);
    }

    private static RoomSession RestoreRoomMembership(RoomMembershipCheckpointSection section)
    {
        var players = new RoomPlayer[section.Players.Count];
        for (var i = 0; i < section.Players.Count; i++)
        {
            var member = section.Players[i];
            // Never restore active live connections on restart; members reconnect via parent resume flow.
            players[i] = new RoomPlayer(
                member.PlayerId,
                member.Nickname,
                member.IsHost,
                member.IsReady,
                IsConnected: false);
        }

        // Credentials are never persisted; CredentialPresent always restores as false until host re-enters key.
        RoomAiConfiguration? aiConfig = section.AiConfiguration is { } ai
            ? new RoomAiConfiguration(ai.Provider, ai.Endpoint, ai.Model, CredentialPresent: false)
            : null;

        return new RoomSession(
            section.RoomId,
            section.HostPlayerId,
            section.MaxPlayers,
            section.Status,
            section.RoomRevision,
            section.CreatedAtUtc,
            players,
            aiConfig);
    }

    private static CheckpointOperationResult<IReadOnlyList<CharacterState>> RestoreCharacters(
        IReadOnlyList<CanonicalCharacterCheckpointRecord> records)
    {
        var restored = new CharacterState[records.Count];
        for (var i = 0; i < records.Count; i++)
        {
            var record = records[i];
            CombatWeaponProfile weapon;
            try
            {
                weapon = CocCombatDamageRules.NormalizeWeapon(
                    record.CombatLoadout.WeaponId,
                    record.CombatLoadout.WeaponLabel,
                    record.CombatLoadout.DamageExpression,
                    record.CombatLoadout.AddsDamageBonus,
                    record.CombatLoadout.WeaponMode);
            }
            catch (NotSupportedException)
            {
                return CheckpointOperationResult<IReadOnlyList<CharacterState>>.Failure(
                    CheckpointErrorCode.UnsupportedCombatState);
            }
            catch (DiceExpressionRuleException)
            {
                return CheckpointOperationResult<IReadOnlyList<CharacterState>>.Failure(
                    CheckpointErrorCode.InvalidEnvelope);
            }

            var loadout = new CharacterCombatLoadout(weapon, record.CombatLoadout.FixedArmor);
            restored[i] = new CharacterState(
                record.CharacterId,
                record.OwnerPlayerId,
                record.Name,
                record.CheckValues,
                RestoreHealth(record.Health),
                loadout);
        }

        return CheckpointOperationResult<IReadOnlyList<CharacterState>>.Success(Array.AsReadOnly(restored));
    }

    private static CharacterHealthState RestoreHealth(CharacterHealthCheckpointRecord record)
    {
        DyingEpisodeState? dyingEpisode = record.DyingEpisode is { } ep
            ? new DyingEpisodeState(
                ep.SourceEventKey,
                Array.AsReadOnly(ep.Checks.Select(c => new DyingCheckRecord(
                    c.Ordinal,
                    c.Roll,
                    c.Target,
                    c.Success,
                    c.SourceId,
                    c.OccurredAtUtc)).ToArray()),
                ep.NextRoundOrdinal,
                ep.RoundChecksManaged)
            : null;

        StabilizedConditionState? stabilized = record.Stabilized is { } stab
            ? new StabilizedConditionState(
                stab.SourceId,
                stab.Reason,
                stab.FirstAidTarget,
                stab.FirstAidRoll,
                stab.OccurredAtUtc)
            : null;

        DeadConditionState? deadCondition = record.DeadCondition is { } dead
            ? new DeadConditionState(
                dead.SourceEventKey,
                dead.Reason,
                dead.OccurredAtUtc)
            : null;

        var treatments = Array.AsReadOnly(record.TreatmentHistory.Select(t => new TreatmentRecord(
            t.SourceId,
            t.Target,
            t.Roll,
            t.Success,
            t.WithinHour,
            t.HpBefore,
            t.HpAfter,
            t.HealedHp,
            t.WasDying,
            t.WasUnconscious,
            t.StabilizedDying,
            t.RousedUnconscious,
            t.OccurredAtUtc)).ToArray());

        var damageHistory = Array.AsReadOnly(record.DamageHistory.Select(RestoreDamageEvent).ToArray());
        var lastDamageEvent = record.LastDamageEvent is { } last ? RestoreDamageEvent(last) : null;

        return new CharacterHealthState(
            record.CurrentHp,
            record.MaxHp,
            record.Con,
            record.MajorWound,
            record.Unconscious,
            dyingEpisode,
            stabilized,
            deadCondition,
            treatments,
            damageHistory,
            lastDamageEvent);
    }

    private static HpDamageEvent RestoreDamageEvent(HpDamageEventCheckpointRecord record) => new(
        record.EventKey,
        record.Damage,
        record.MajorWound,
        record.InstantDeath,
        record.ConCheck is { } check ? new HpConCheck(check.Roll, check.Target, check.Success) : null);

    private static GameCheckRecord RestoreGameCheck(GameCheckCheckpointRecord check) => new(
        check.CheckId,
        check.PlayerId,
        check.CharacterId,
        check.CheckKey,
        check.Target,
        check.Roll,
        check.SuccessLevel,
        check.Passed,
        check.GameRevision,
        check.CreatedAtUtc);

    private static CheckpointOperationResult<InvestigationState> RestoreInvestigation(
        string currentSceneId,
        IReadOnlyList<InvestigationAttemptCheckpointRecord> attemptRecords)
    {
        var restoredAttempts = new InvestigationAttemptRecord[attemptRecords.Count];
        for (var i = 0; i < attemptRecords.Count; i++)
        {
            var attempt = attemptRecords[i];
            if (!InvestigationDefinition.TryGetAction(attempt.ActionId, out _))
            {
                return CheckpointOperationResult<InvestigationState>.Failure(
                    CheckpointErrorCode.UnsupportedRuntimeState);
            }

            DiscoveredClueRecord? clue = attempt.DiscoveredClue is { } discovered
                ? new DiscoveredClueRecord(
                    discovered.ClueId,
                    discovered.Title,
                    discovered.Text,
                    discovered.SourceCheckId,
                    discovered.GameRevision,
                    discovered.DiscoveredAtUtc)
                : null;

            restoredAttempts[i] = new InvestigationAttemptRecord(
                attempt.PlayerId,
                attempt.CharacterId,
                attempt.ActionId,
                RestoreGameCheck(attempt.Check),
                attempt.GameRevision,
                clue,
                attempt.CreatedAtUtc);
        }

        try
        {
            return CheckpointOperationResult<InvestigationState>.Success(
                new InvestigationState(currentSceneId, restoredAttempts));
        }
        catch (ArgumentException)
        {
            return CheckpointOperationResult<InvestigationState>.Failure(CheckpointErrorCode.InvalidEnvelope);
        }
    }

    private static CheckpointOperationResult<AiNarrativeHistory> RestoreNarrativeHistory(
        Guid roomId,
        PublicNarrationCheckpointSection section)
    {
        var roomKey = roomId.ToString("D");
        if (section.Entries.Count == 0)
        {
            return CheckpointOperationResult<AiNarrativeHistory>.Success(
                AiNarrativeHistory.CreateAtSequenceBoundary(roomKey, section.Sequence));
        }

        var initialSequence = section.Entries[0].Sequence - 1;
        var history = AiNarrativeHistory.CreateAtSequenceBoundary(roomKey, initialSequence);
        for (var i = 0; i < section.Entries.Count; i++)
        {
            var entry = section.Entries[i];
            var proposal = new AiNarrativeProposal(entry.RequestId, entry.BaseRevision, entry.Narrative);
            var append = history.TryAppend(proposal, history.Sequence, entry.BaseRevision);
            if (!append.IsSuccess)
            {
                return CheckpointOperationResult<AiNarrativeHistory>.Failure(CheckpointErrorCode.InvalidEnvelope);
            }

            history = append.History;
        }

        if (history.Sequence != section.Sequence)
        {
            return CheckpointOperationResult<AiNarrativeHistory>.Failure(CheckpointErrorCode.InvalidEnvelope);
        }

        return CheckpointOperationResult<AiNarrativeHistory>.Success(history);
    }
}
