using Microsoft.Extensions.Logging;
using Trpg.Multiplayer.Api.Ai.Narrative;
using Trpg.Multiplayer.Api.Ai.Proposals;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Persistence;
using Trpg.Multiplayer.Api.Rooms;

namespace Trpg.Multiplayer.Api.Tests.Persistence;

internal sealed class TempSqliteDatabaseScope : IDisposable
{
    public TempSqliteDatabaseScope(string prefix = "trpg-phase4b")
    {
        TempDirectory = Path.Combine(
            Path.GetTempPath(),
            $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(TempDirectory);
        DatabasePath = Path.Combine(TempDirectory, "campaigns.sqlite");
    }

    public string TempDirectory { get; }

    public string DatabasePath { get; }

    public CampaignPersistenceOptions CreateOptions(
        int maxRetainedRevisionsPerCampaign = CheckpointProtocol.DefaultRetainedRevisionsPerCampaign,
        int busyTimeoutMilliseconds = CheckpointProtocol.DefaultBusyTimeoutMilliseconds) =>
        new(DatabasePath, maxRetainedRevisionsPerCampaign, busyTimeoutMilliseconds);

    public SqliteCampaignCheckpointRepository CreateRepository(
        int maxRetainedRevisionsPerCampaign = CheckpointProtocol.DefaultRetainedRevisionsPerCampaign,
        ILogger<SqliteCampaignCheckpointRepository>? logger = null) =>
        new(CreateOptions(maxRetainedRevisionsPerCampaign), logger);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(TempDirectory))
            {
                Directory.Delete(TempDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup for OS temp directories.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup for OS temp directories.
        }
    }
}

internal sealed class CapturingLogger<T> : ILogger<T>
{
    private readonly object _sync = new();
    private readonly List<string> _messages = [];

    public IReadOnlyList<string> Messages
    {
        get
        {
            lock (_sync)
            {
                return _messages.ToArray();
            }
        }
    }

    public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        var formatted = formatter(state, exception);
        lock (_sync)
        {
            _messages.Add(formatted);
        }
    }

    private sealed class NullScope : IDisposable
    {
        public static NullScope Instance { get; } = new();

        public void Dispose()
        {
        }
    }
}

internal static class PersistenceTestSamples
{
    public const string SampleScenarioSha256 =
        "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    public static readonly DateTimeOffset BaseUtc =
        new(2026, 12, 2, 8, 0, 0, TimeSpan.Zero);

    public static CanonicalSampleBundle CreateCanonicalBundle(
        Guid? campaignId = null,
        Guid? roomId = null,
        long checkpointRevision = 1,
        long roomRevision = 3,
        long gameRevision = 5,
        bool includeCombat = false,
        bool combatActive = true,
        bool combatPendingExchange = false,
        bool combatPendingDamage = false,
        bool includeCharacterSheets = false,
        CheckpointScenarioRef? scenarioRef = null,
        string? customSceneId = null,
        IReadOnlyList<OwnerPrivateClueCheckpointRecord>? additionalOwnerClues = null)
    {
        var cid = campaignId ?? Guid.NewGuid();
        var rid = roomId ?? Guid.NewGuid();
        var hostPlayerId = Guid.NewGuid();
        var playerAId = Guid.NewGuid();
        var playerBId = Guid.NewGuid();
        var charAId = Guid.NewGuid();
        var charBId = Guid.NewGuid();

        var room = new RoomSession(
            rid,
            hostPlayerId,
            maxPlayers: 4,
            RoomStatus.Lobby,
            roomRevision,
            BaseUtc,
            [
                new RoomPlayer(hostPlayerId, "守秘人主机", IsHost: true, IsReady: true, IsConnected: true),
                new RoomPlayer(playerAId, "林晚", IsHost: false, IsReady: true, IsConnected: true),
                new RoomPlayer(playerBId, "沈舟", IsHost: false, IsReady: false, IsConnected: true)
            ],
            new RoomAiConfiguration(
                RoomAiProviders.DeepSeek,
                RoomAiProviders.DeepSeekEndpoint,
                "deepseek-chat",
                CredentialPresent: true));

        var damageEvent = new HpDamageEvent(
            "dmg-warehouse-01",
            Damage: 6,
            MajorWound: true,
            InstantDeath: false,
            new HpConCheck(Roll: 42, Target: 60, Success: true));

        var treatment = new TreatmentRecord(
            SourceId: "first-aid-01",
            Target: 55,
            Roll: 28,
            Success: true,
            WithinHour: true,
            HpBefore: 0,
            HpAfter: 1,
            HealedHp: 1,
            WasDying: true,
            WasUnconscious: true,
            StabilizedDying: true,
            RousedUnconscious: true,
            OccurredAt: BaseUtc.AddMinutes(5));

        var charAHealth = new CharacterHealthState(
            currentHp: 1,
            maxHp: 12,
            con: 60,
            majorWound: true,
            unconscious: false,
            dyingEpisode: null,
            stabilized: new StabilizedConditionState(
                SourceId: "first-aid-01",
                Reason: "successful_first_aid",
                FirstAidTarget: 55,
                FirstAidRoll: 28,
                OccurredAt: BaseUtc.AddMinutes(5)),
            deadCondition: null,
            treatmentHistory: [treatment],
            history: [damageEvent],
            lastDamageEvent: damageEvent);

        var dyingCheck = new DyingCheckRecord(
            Ordinal: 1,
            Roll: 35,
            Target: 50,
            Success: true,
            SourceId: "dying-round-1",
            OccurredAt: BaseUtc.AddMinutes(4));

        var charBHealth = new CharacterHealthState(
            currentHp: 0,
            maxHp: 11,
            con: 50,
            majorWound: true,
            unconscious: true,
            dyingEpisode: new DyingEpisodeState(
                SourceEventKey: "dmg-crate-01",
                Checks: [dyingCheck],
                NextRoundOrdinal: 2,
                RoundChecksManaged: true),
            stabilized: null,
            deadCondition: null,
            treatmentHistory: [],
            history: [new HpDamageEvent("dmg-crate-01", 6, true, false, new HpConCheck(72, 50, false))],
            lastDamageEvent: new HpDamageEvent("dmg-crate-01", 6, true, false, new HpConCheck(72, 50, false)));

        var customWeapon = CocCombatDamageRules.NormalizeWeapon(
            "brass-knuckles",
            "指虎",
            "1d3+1",
            addsDamageBonus: true,
            CheckpointProtocol.SupportedWeaponMode);

        var charA = new CharacterState(
            charAId,
            playerAId,
            "林晚",
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["spotHidden"] = 70,
                ["dex"] = 65,
                ["fighting_brawl"] = 50,
                ["dodge"] = 35,
                ["str"] = 55,
                ["siz"] = 60,
                ["con"] = 60
            },
            charAHealth,
            new CharacterCombatLoadout(customWeapon, FixedArmor: 1));

        var charB = new CharacterState(
            charBId,
            playerBId,
            "沈舟",
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["spotHidden"] = 55,
                ["dex"] = 55,
                ["fighting_brawl"] = 45,
                ["dodge"] = 30,
                ["str"] = 50,
                ["siz"] = 55,
                ["con"] = 50
            },
            charBHealth);

        var lastCheck = new GameCheckRecord(
            Guid.NewGuid(),
            playerAId,
            charAId,
            "spotHidden",
            Target: 70,
            Roll: 31,
            SuccessLevel: "hard",
            Passed: true,
            GameRevision: 2,
            CreatedAt: BaseUtc.AddMinutes(1));

        var clueCheckId = Guid.NewGuid();
        var clueAttempt = new InvestigationAttemptRecord(
            playerAId,
            charAId,
            InvestigationDefinition.SearchDeskActionId,
            new GameCheckRecord(
                clueCheckId,
                playerAId,
                charAId,
                InvestigationDefinition.SearchDeskCheckKey,
                Target: 70,
                Roll: 24,
                SuccessLevel: "hard",
                Passed: true,
                GameRevision: 3,
                CreatedAt: BaseUtc.AddMinutes(2)),
            GameRevision: 3,
            new DiscoveredClueRecord(
                InvestigationDefinition.ShippingNoteClueId,
                InvestigationDefinition.ShippingNoteClueTitle,
                InvestigationDefinition.ShippingNoteClueText,
                clueCheckId,
                GameRevision: 3,
                DiscoveredAt: BaseUtc.AddMinutes(2)),
            CreatedAt: BaseUtc.AddMinutes(2));

        var failedAttemptCheckId = Guid.NewGuid();
        var failedAttempt = new InvestigationAttemptRecord(
            playerBId,
            charBId,
            InvestigationDefinition.SearchCratesActionId,
            new GameCheckRecord(
                failedAttemptCheckId,
                playerBId,
                charBId,
                InvestigationDefinition.SearchCratesCheckKey,
                Target: 55,
                Roll: 49,
                SuccessLevel: "regular",
                Passed: false,
                GameRevision: 5,
                CreatedAt: BaseUtc.AddMinutes(3)),
            GameRevision: 5,
            DiscoveredClue: null,
            CreatedAt: BaseUtc.AddMinutes(3));

        var investigation = new InvestigationState(
            InvestigationDefinition.LoadingBaySceneId,
            [clueAttempt, failedAttempt]);

        CombatSession? combat = includeCombat
            ? CreateSampleCombat(charA, combatActive, combatPendingExchange, combatPendingDamage)
            : null;

        var gameState = new MultiplayerGameState(
            rid,
            gameRevision,
            MultiplayerGameStatus.Active,
            BaseUtc,
            [charA, charB],
            lastCheck,
            combat,
            investigation);

        var narrativeHistory = AiNarrativeHistory.CreateAtSequenceBoundary(rid.ToString("D"), 10);
        narrativeHistory = narrativeHistory.TryAppend(
            new AiNarrativeProposal(Guid.NewGuid(), 3, "办公室的吊灯在夜风中微微晃动。"),
            expectedHistorySequence: 10,
            currentGameRevision: 3).History;
        narrativeHistory = narrativeHistory.TryAppend(
            new AiNarrativeProposal(Guid.NewGuid(), 5, "装卸区弥漫着潮湿的木屑和海盐味。"),
            expectedHistorySequence: 11,
            currentGameRevision: 5).History;

        var sheets = includeCharacterSheets
            ? new CharacterSheetsCheckpointSection(
                CheckpointProtocol.CharacterSheetsSectionVersion,
                [
                    new CharacterSheetCheckpointRecord(
                        charAId,
                        playerAId,
                        sheetSchemaVersion: 1,
                        CheckpointProtocol.SupportedSheetSystem,
                        new CharacterProfileCheckpointRecord("林晚", 27, "曾任码头档案管理员。"),
                        CheckpointProtocol.CreationMethodPointBuy480,
                        new CharacterAttributesCheckpointRecord(
                            str: 55,
                            con: 60,
                            siz: 60,
                            dex: 65,
                            app: 55,
                            @int: 70,
                            pow: 65,
                            edu: 50),
                        luck: 60,
                        initialHp: 12,
                        initialSan: 65,
                        occupationId: "detective",
                        occupationFormulaId: "edu_x2_dex_x2",
                        occupationChoices: ["spot_hidden", "library_use"],
                        allocations:
                        [
                            new SkillAllocationCheckpointRecord("spot_hidden", 45, 0),
                            new SkillAllocationCheckpointRecord("library_use", 30, 10)
                        ],
                        computedSkills: new Dictionary<string, int>(StringComparer.Ordinal)
                        {
                            ["spot_hidden"] = 70,
                            ["library_use"] = 60
                        },
                        occupationPointsTotal: 230,
                        interestPointsTotal: 140,
                        creationProvenance: "server_pointbuy480")
                ])
            : CharacterSheetsCheckpointSection.Empty;

        var effectiveSceneId = customSceneId ?? InvestigationDefinition.LoadingBaySceneId;
        var scenarioProgress = new ScenarioProgressCheckpointSection(
            CheckpointProtocol.ScenarioProgressSectionVersion,
            effectiveSceneId,
            customSceneId is null
                ? [InvestigationDefinition.SceneId, InvestigationDefinition.LoadingBaySceneId]
                : ["intro-hall", effectiveSceneId],
            customSceneId is null
                ? [InvestigationDefinition.SceneId]
                : ["intro-hall"],
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["warehouse_door"] = "unlocked"
            },
            tension: 2,
            progress: 40,
            endingId: null);

        var captureInput = new CanonicalCheckpointCaptureInput(
            cid,
            checkpointRevision,
            BaseUtc,
            BaseUtc.AddMinutes(checkpointRevision * 5),
            room,
            gameState,
            narrativeHistory,
            scenarioRef,
            sheets,
            customSceneId is null ? scenarioProgress : null,
            additionalOwnerClues);

        return new CanonicalSampleBundle(
            cid,
            rid,
            hostPlayerId,
            playerAId,
            playerBId,
            charAId,
            charBId,
            room,
            gameState,
            narrativeHistory,
            sheets,
            scenarioProgress,
            captureInput);
    }

    public static CheckpointEnvelope CreateValidEnvelope(
        Guid? campaignId = null,
        Guid? roomId = null,
        long checkpointRevision = 1,
        long roomRevision = 3,
        long gameRevision = 5,
        bool includeCharacterSheets = true,
        CheckpointScenarioRef? scenarioRef = null,
        string? customSceneId = null,
        IReadOnlyList<OwnerPrivateClueCheckpointRecord>? additionalOwnerClues = null)
    {
        var bundle = CreateCanonicalBundle(
            campaignId: campaignId,
            roomId: roomId,
            checkpointRevision: checkpointRevision,
            roomRevision: roomRevision,
            gameRevision: gameRevision,
            includeCharacterSheets: includeCharacterSheets,
            scenarioRef: scenarioRef,
            customSceneId: null,
            additionalOwnerClues: additionalOwnerClues);

        var captured = CanonicalCheckpointAdapter.Capture(bundle.CaptureInput);
        if (!captured.IsSuccess || captured.Value is null)
        {
            throw new InvalidOperationException($"Sample envelope creation failed: {captured.ErrorCode}");
        }

        if (customSceneId is null)
        {
            return captured.Value;
        }

        var baseEnv = captured.Value;
        var customProgress = new ScenarioProgressCheckpointSection(
            CheckpointProtocol.ScenarioProgressSectionVersion,
            customSceneId,
            ["intro-hall", customSceneId],
            ["intro-hall"],
            new Dictionary<string, string>(StringComparer.Ordinal) { ["route"] = "dockside" },
            tension: 3,
            progress: 65,
            endingId: null);

        return new CheckpointEnvelope(
            baseEnv.SchemaVersion,
            baseEnv.CampaignId,
            baseEnv.RoomId,
            baseEnv.CheckpointRevision,
            baseEnv.GameRevision,
            baseEnv.RoomRevision,
            baseEnv.CreatedAtUtc,
            baseEnv.UpdatedAtUtc,
            baseEnv.ScenarioRef,
            baseEnv.RoomMembership,
            baseEnv.CanonicalGame,
            baseEnv.CharacterSheets,
            customProgress,
            baseEnv.PrivateKnowledge,
            baseEnv.PublicNarration);
    }

    public static CheckpointEnvelope AdvanceRevision(
        CheckpointEnvelope previous,
        long nextCheckpointRevision,
        long? nextGameRevision = null,
        long? nextRoomRevision = null,
        Guid? nextRoomId = null,
        string? appendedNarrative = null)
    {
        var roomId = nextRoomId ?? previous.RoomId;
        var gameRevision = nextGameRevision ?? previous.GameRevision;
        var roomRevision = nextRoomRevision ?? previous.RoomRevision;

        var roomSection = new RoomMembershipCheckpointSection(
            previous.RoomMembership.SectionVersion,
            roomId,
            previous.RoomMembership.HostPlayerId,
            previous.RoomMembership.MaxPlayers,
            previous.RoomMembership.Status,
            roomRevision,
            previous.RoomMembership.CreatedAtUtc,
            previous.RoomMembership.Players,
            previous.RoomMembership.AiConfiguration);

        var gameSection = new CanonicalGameCheckpointSection(
            previous.CanonicalGame.SectionVersion,
            roomId,
            gameRevision,
            previous.CanonicalGame.Status,
            previous.CanonicalGame.CreatedAtUtc,
            previous.CanonicalGame.Characters,
            previous.CanonicalGame.LastCheck,
            previous.CanonicalGame.CombatStateKind);

        var narrationSection = previous.PublicNarration;
        if (!string.IsNullOrWhiteSpace(appendedNarrative))
        {
            var nextSeq = previous.PublicNarration.Sequence + 1;
            var entries = previous.PublicNarration.Entries
                .Append(new PublicNarrationEntryCheckpointRecord(
                    nextSeq,
                    Guid.NewGuid(),
                    gameRevision,
                    appendedNarrative))
                .TakeLast(CheckpointProtocol.MaxNarrativeEntries)
                .ToArray();
            narrationSection = new PublicNarrationCheckpointSection(
                previous.PublicNarration.SectionVersion,
                nextSeq,
                entries);
        }

        return new CheckpointEnvelope(
            previous.SchemaVersion,
            previous.CampaignId,
            roomId,
            nextCheckpointRevision,
            gameRevision,
            roomRevision,
            previous.CreatedAtUtc,
            previous.UpdatedAtUtc.AddMinutes(1),
            previous.ScenarioRef,
            roomSection,
            gameSection,
            previous.CharacterSheets,
            previous.ScenarioProgress,
            previous.PrivateKnowledge,
            narrationSection);
    }

    private static CombatSession CreateSampleCombat(
        CharacterState investigator,
        bool active,
        bool pendingExchange,
        bool pendingDamage)
    {
        var invId = new CombatParticipantId($"char-{investigator.CharacterId:N}");
        var npcId = new CombatParticipantId("npc-1");
        var invDamageProfile = new CombatDamageProfile(
            55,
            60,
            CocCombatDamageRules.DeriveDamageBonus(55, 60),
            investigator.CombatLoadout.Weapon,
            investigator.CombatLoadout.FixedArmor);
        var npcDamageProfile = new CombatDamageProfile(
            60,
            60,
            CocCombatDamageRules.DeriveDamageBonus(60, 60),
            CocCombatDamageRules.NormalizeWeapon("club", "棍棒", "1d6", true, CheckpointProtocol.SupportedWeaponMode),
            0);

        var participants = new[]
        {
            CombatSessionState.CreateParticipant(
                invId,
                investigator.CharacterId,
                investigator.OwnerPlayerId,
                investigator.Name,
                "investigator",
                "investigator",
                65,
                50,
                35,
                [CombatResponse.Dodge, CombatResponse.FightBack],
                1,
                true,
                invDamageProfile,
                null,
                null),
            CombatSessionState.CreateParticipant(
                npcId,
                null,
                null,
                "邪教徒",
                "npc",
                "opposition",
                70,
                45,
                30,
                [CombatResponse.Dodge],
                1,
                active,
                npcDamageProfile,
                new OpponentVitalityState(active ? 10 : 0, 10),
                CombatResponse.Dodge)
        };

        PendingCombatExchange? pending = pendingExchange
            ? CombatSessionState.CreatePendingExchange(
                "ex-1",
                round: 1,
                turnIndex: 0,
                npcId,
                invId,
                investigator.OwnerPlayerId,
                [CombatResponse.Dodge, CombatResponse.FightBack],
                responseCountBefore: 0,
                createdRevision: 5,
                createdAt: BaseUtc.AddMinutes(4))
            : null;

        var dispositions = new Dictionary<string, DamageDispositionState>(StringComparer.Ordinal);
        if (pendingDamage)
        {
            dispositions["ex-dmg-1"] = new DamageDispositionState(
                new DamageDispositionData("ex-dmg-1", invId, npcId, CombatDamageMode.Regular, 5),
                DamageDispositionStatus.Pending,
                null);
        }

        return new CombatSession(
            Guid.NewGuid(),
            Active: active,
            Round: 1,
            TurnIndex: 0,
            Order: [npcId, invId],
            Participants: participants,
            ResponseCounts: new Dictionary<string, int>(StringComparer.Ordinal),
            ActionCounts: new Dictionary<string, int>(StringComparer.Ordinal),
            PendingExchange: pending,
            LastExchange: null,
            History: [],
            DamageDispositions: dispositions,
            DyingSchedule: new Dictionary<Guid, DyingScheduleState>(),
            StartedAt: BaseUtc.AddMinutes(4),
            EndedAt: active ? null : BaseUtc.AddMinutes(6),
            EndReason: active ? null : "opposition_defeated",
            EncounterId: "warehouse-ambush");
    }
}

internal sealed record CanonicalSampleBundle(
    Guid CampaignId,
    Guid RoomId,
    Guid HostPlayerId,
    Guid PlayerAId,
    Guid PlayerBId,
    Guid CharAId,
    Guid CharBId,
    RoomSession Room,
    MultiplayerGameState GameState,
    AiNarrativeHistory NarrativeHistory,
    CharacterSheetsCheckpointSection CharacterSheets,
    ScenarioProgressCheckpointSection ScenarioProgress,
    CanonicalCheckpointCaptureInput CaptureInput);
