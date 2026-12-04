using System.Collections.ObjectModel;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Rooms;

namespace Trpg.Multiplayer.Api.Persistence;

internal sealed class CheckpointScenarioRef
{
    public CheckpointScenarioRef(string scenarioId, int version, string contentSha256)
    {
        ScenarioId = scenarioId;
        Version = version;
        ContentSha256 = contentSha256;
    }

    public string ScenarioId { get; }

    public int Version { get; }

    public string ContentSha256 { get; }

    public override string ToString() =>
        $"CheckpointScenarioRef(Version={Version}, ScenarioIdLength={ScenarioId?.Length ?? 0}, Sha256Length={ContentSha256?.Length ?? 0})";
}

/// <summary>
/// Versioned server-controlled checkpoint envelope persisted atomically in SQLite.
/// Contains explicit typed sections rather than client projections or generic object graphs.
/// Never stores API credentials, bearer/session/invite tokens, connection IDs, raw provider responses,
/// in-flight AI operations, or unvalidated client JSON.
/// </summary>
internal sealed class CheckpointEnvelope
{
    public CheckpointEnvelope(
        int schemaVersion,
        Guid campaignId,
        Guid roomId,
        long checkpointRevision,
        long gameRevision,
        long roomRevision,
        DateTimeOffset createdAtUtc,
        DateTimeOffset updatedAtUtc,
        CheckpointScenarioRef? scenarioRef,
        RoomMembershipCheckpointSection roomMembership,
        CanonicalGameCheckpointSection canonicalGame,
        CharacterSheetsCheckpointSection characterSheets,
        ScenarioProgressCheckpointSection scenarioProgress,
        PrivateKnowledgeCheckpointSection privateKnowledge,
        PublicNarrationCheckpointSection publicNarration,
        ScenarioRuntimeCheckpointV1? scenarioRuntime = null)
    {
        SchemaVersion = schemaVersion;
        CampaignId = campaignId;
        RoomId = roomId;
        CheckpointRevision = checkpointRevision;
        GameRevision = gameRevision;
        RoomRevision = roomRevision;
        CreatedAtUtc = createdAtUtc;
        UpdatedAtUtc = updatedAtUtc;
        ScenarioRef = scenarioRef;
        RoomMembership = roomMembership;
        CanonicalGame = canonicalGame;
        CharacterSheets = characterSheets;
        ScenarioProgress = scenarioProgress;
        PrivateKnowledge = privateKnowledge;
        PublicNarration = publicNarration;
        ScenarioRuntime = scenarioRuntime;
    }

    public int SchemaVersion { get; }

    public Guid CampaignId { get; }

    public Guid RoomId { get; }

    public long CheckpointRevision { get; }

    public long GameRevision { get; }

    public long RoomRevision { get; }

    public DateTimeOffset CreatedAtUtc { get; }

    public DateTimeOffset UpdatedAtUtc { get; }

    public CheckpointScenarioRef? ScenarioRef { get; }

    public RoomMembershipCheckpointSection RoomMembership { get; }

    public CanonicalGameCheckpointSection CanonicalGame { get; }

    public CharacterSheetsCheckpointSection CharacterSheets { get; }

    public ScenarioProgressCheckpointSection ScenarioProgress { get; }

    public PrivateKnowledgeCheckpointSection PrivateKnowledge { get; }

    public PublicNarrationCheckpointSection PublicNarration { get; }

    public ScenarioRuntimeCheckpointV1? ScenarioRuntime { get; }

    public override string ToString() =>
        $"CheckpointEnvelope(SchemaVersion={SchemaVersion}, CampaignId={CampaignId:D}, RoomId={RoomId:D}, CheckpointRevision={CheckpointRevision}, GameRevision={GameRevision}, RoomRevision={RoomRevision}, HasScenarioRef={ScenarioRef is not null})";
}

internal sealed class RoomMemberCheckpointRecord
{
    public RoomMemberCheckpointRecord(Guid playerId, string nickname, bool isHost, bool isReady, string? recoveryVerifier = null)
    {
        PlayerId = playerId;
        Nickname = nickname;
        IsHost = isHost;
        IsReady = isReady;
        RecoveryVerifier = recoveryVerifier;
    }

    public Guid PlayerId { get; }

    public string Nickname { get; }

    public bool IsHost { get; }

    public bool IsReady { get; }

    public string? RecoveryVerifier { get; }

    public override string ToString() =>
        $"RoomMemberCheckpointRecord(PlayerId={PlayerId:D}, IsHost={IsHost}, IsReady={IsReady})";
}

internal sealed class RoomAiConfigurationCheckpointRecord
{
    public RoomAiConfigurationCheckpointRecord(string provider, string endpoint, string model)
    {
        Provider = provider;
        Endpoint = endpoint;
        Model = model;
    }

    public string Provider { get; }

    public string Endpoint { get; }

    public string Model { get; }

    public override string ToString() =>
        $"RoomAiConfigurationCheckpointRecord(ProviderLength={Provider?.Length ?? 0}, EndpointLength={Endpoint?.Length ?? 0}, ModelLength={Model?.Length ?? 0})";
}

internal sealed class RoomMembershipCheckpointSection
{
    public RoomMembershipCheckpointSection(
        int sectionVersion,
        Guid roomId,
        Guid hostPlayerId,
        int maxPlayers,
        RoomStatus status,
        long roomRevision,
        DateTimeOffset createdAtUtc,
        IEnumerable<RoomMemberCheckpointRecord>? players,
        RoomAiConfigurationCheckpointRecord? aiConfiguration = null)
    {
        SectionVersion = sectionVersion;
        RoomId = roomId;
        HostPlayerId = hostPlayerId;
        MaxPlayers = maxPlayers;
        Status = status;
        RoomRevision = roomRevision;
        CreatedAtUtc = createdAtUtc;
        Players = Array.AsReadOnly((players ?? []).ToArray());
        AiConfiguration = aiConfiguration;
    }

    public int SectionVersion { get; }

    public Guid RoomId { get; }

    public Guid HostPlayerId { get; }

    public int MaxPlayers { get; }

    public RoomStatus Status { get; }

    public long RoomRevision { get; }

    public DateTimeOffset CreatedAtUtc { get; }

    public IReadOnlyList<RoomMemberCheckpointRecord> Players { get; }

    public RoomAiConfigurationCheckpointRecord? AiConfiguration { get; }

    public override string ToString() =>
        $"RoomMembershipCheckpointSection(Version={SectionVersion}, RoomId={RoomId:D}, Status={Status}, RoomRevision={RoomRevision}, PlayerCount={Players.Count}, HasAiConfig={AiConfiguration is not null})";
}

internal sealed class HpConCheckCheckpointRecord
{
    public HpConCheckCheckpointRecord(int roll, int target, bool success)
    {
        Roll = roll;
        Target = target;
        Success = success;
    }

    public int Roll { get; }

    public int Target { get; }

    public bool Success { get; }

    public override string ToString() =>
        $"HpConCheckCheckpointRecord(Roll={Roll}, Target={Target}, Success={Success})";
}

internal sealed class HpDamageEventCheckpointRecord
{
    public HpDamageEventCheckpointRecord(
        string eventKey,
        int damage,
        bool majorWound,
        bool instantDeath,
        HpConCheckCheckpointRecord? conCheck)
    {
        EventKey = eventKey;
        Damage = damage;
        MajorWound = majorWound;
        InstantDeath = instantDeath;
        ConCheck = conCheck;
    }

    public string EventKey { get; }

    public int Damage { get; }

    public bool MajorWound { get; }

    public bool InstantDeath { get; }

    public HpConCheckCheckpointRecord? ConCheck { get; }

    public override string ToString() =>
        $"HpDamageEventCheckpointRecord(Damage={Damage}, MajorWound={MajorWound}, InstantDeath={InstantDeath})";
}

internal sealed class DyingCheckCheckpointRecord
{
    public DyingCheckCheckpointRecord(
        int ordinal,
        int roll,
        int target,
        bool success,
        string? sourceId,
        DateTimeOffset? occurredAtUtc)
    {
        Ordinal = ordinal;
        Roll = roll;
        Target = target;
        Success = success;
        SourceId = sourceId;
        OccurredAtUtc = occurredAtUtc;
    }

    public int Ordinal { get; }

    public int Roll { get; }

    public int Target { get; }

    public bool Success { get; }

    public string? SourceId { get; }

    public DateTimeOffset? OccurredAtUtc { get; }

    public override string ToString() =>
        $"DyingCheckCheckpointRecord(Ordinal={Ordinal}, Success={Success})";
}

internal sealed class DyingEpisodeCheckpointRecord
{
    public DyingEpisodeCheckpointRecord(
        string? sourceEventKey,
        IEnumerable<DyingCheckCheckpointRecord>? checks,
        int nextRoundOrdinal,
        bool roundChecksManaged)
    {
        SourceEventKey = sourceEventKey;
        Checks = Array.AsReadOnly((checks ?? []).ToArray());
        NextRoundOrdinal = nextRoundOrdinal;
        RoundChecksManaged = roundChecksManaged;
    }

    public string? SourceEventKey { get; }

    public IReadOnlyList<DyingCheckCheckpointRecord> Checks { get; }

    public int NextRoundOrdinal { get; }

    public bool RoundChecksManaged { get; }

    public override string ToString() =>
        $"DyingEpisodeCheckpointRecord(CheckCount={Checks.Count}, NextRoundOrdinal={NextRoundOrdinal}, Managed={RoundChecksManaged})";
}

internal sealed class StabilizedConditionCheckpointRecord
{
    public StabilizedConditionCheckpointRecord(
        string? sourceId,
        string reason,
        int? firstAidTarget,
        int? firstAidRoll,
        DateTimeOffset? occurredAtUtc)
    {
        SourceId = sourceId;
        Reason = reason;
        FirstAidTarget = firstAidTarget;
        FirstAidRoll = firstAidRoll;
        OccurredAtUtc = occurredAtUtc;
    }

    public string? SourceId { get; }

    public string Reason { get; }

    public int? FirstAidTarget { get; }

    public int? FirstAidRoll { get; }

    public DateTimeOffset? OccurredAtUtc { get; }

    public override string ToString() =>
        $"StabilizedConditionCheckpointRecord(HasOccurredAt={OccurredAtUtc.HasValue})";
}

internal sealed class DeadConditionCheckpointRecord
{
    public DeadConditionCheckpointRecord(
        string? sourceEventKey,
        string reason,
        DateTimeOffset? occurredAtUtc)
    {
        SourceEventKey = sourceEventKey;
        Reason = reason;
        OccurredAtUtc = occurredAtUtc;
    }

    public string? SourceEventKey { get; }

    public string Reason { get; }

    public DateTimeOffset? OccurredAtUtc { get; }

    public override string ToString() =>
        $"DeadConditionCheckpointRecord(HasOccurredAt={OccurredAtUtc.HasValue})";
}

internal sealed class TreatmentCheckpointRecord
{
    public TreatmentCheckpointRecord(
        string? sourceId,
        int target,
        int roll,
        bool success,
        bool withinHour,
        int hpBefore,
        int hpAfter,
        int healedHp,
        bool wasDying,
        bool wasUnconscious,
        bool stabilizedDying,
        bool rousedUnconscious,
        DateTimeOffset? occurredAtUtc)
    {
        SourceId = sourceId;
        Target = target;
        Roll = roll;
        Success = success;
        WithinHour = withinHour;
        HpBefore = hpBefore;
        HpAfter = hpAfter;
        HealedHp = healedHp;
        WasDying = wasDying;
        WasUnconscious = wasUnconscious;
        StabilizedDying = stabilizedDying;
        RousedUnconscious = rousedUnconscious;
        OccurredAtUtc = occurredAtUtc;
    }

    public string? SourceId { get; }

    public int Target { get; }

    public int Roll { get; }

    public bool Success { get; }

    public bool WithinHour { get; }

    public int HpBefore { get; }

    public int HpAfter { get; }

    public int HealedHp { get; }

    public bool WasDying { get; }

    public bool WasUnconscious { get; }

    public bool StabilizedDying { get; }

    public bool RousedUnconscious { get; }

    public DateTimeOffset? OccurredAtUtc { get; }

    public override string ToString() =>
        $"TreatmentCheckpointRecord(Success={Success}, HealedHp={HealedHp})";
}

internal sealed class CharacterHealthCheckpointRecord
{
    public CharacterHealthCheckpointRecord(
        int currentHp,
        int maxHp,
        int con,
        bool majorWound,
        bool unconscious,
        DyingEpisodeCheckpointRecord? dyingEpisode,
        StabilizedConditionCheckpointRecord? stabilized,
        DeadConditionCheckpointRecord? deadCondition,
        IEnumerable<TreatmentCheckpointRecord>? treatmentHistory,
        IEnumerable<HpDamageEventCheckpointRecord>? damageHistory,
        HpDamageEventCheckpointRecord? lastDamageEvent)
    {
        CurrentHp = currentHp;
        MaxHp = maxHp;
        Con = con;
        MajorWound = majorWound;
        Unconscious = unconscious;
        DyingEpisode = dyingEpisode;
        Stabilized = stabilized;
        DeadCondition = deadCondition;
        TreatmentHistory = Array.AsReadOnly((treatmentHistory ?? []).ToArray());
        DamageHistory = Array.AsReadOnly((damageHistory ?? []).ToArray());
        LastDamageEvent = lastDamageEvent;
    }

    public int CurrentHp { get; }

    public int MaxHp { get; }

    public int Con { get; }

    public bool MajorWound { get; }

    public bool Unconscious { get; }

    public DyingEpisodeCheckpointRecord? DyingEpisode { get; }

    public StabilizedConditionCheckpointRecord? Stabilized { get; }

    public DeadConditionCheckpointRecord? DeadCondition { get; }

    public IReadOnlyList<TreatmentCheckpointRecord> TreatmentHistory { get; }

    public IReadOnlyList<HpDamageEventCheckpointRecord> DamageHistory { get; }

    public HpDamageEventCheckpointRecord? LastDamageEvent { get; }

    public override string ToString() =>
        $"CharacterHealthCheckpointRecord(CurrentHp={CurrentHp}, MaxHp={MaxHp}, MajorWound={MajorWound}, Dying={DyingEpisode is not null}, Dead={DeadCondition is not null})";
}

internal sealed class CharacterCombatLoadoutCheckpointRecord
{
    public CharacterCombatLoadoutCheckpointRecord(
        string weaponId,
        string weaponLabel,
        string damageExpression,
        bool addsDamageBonus,
        string weaponMode,
        int fixedArmor)
    {
        WeaponId = weaponId;
        WeaponLabel = weaponLabel;
        DamageExpression = damageExpression;
        AddsDamageBonus = addsDamageBonus;
        WeaponMode = weaponMode;
        FixedArmor = fixedArmor;
    }

    public string WeaponId { get; }

    public string WeaponLabel { get; }

    public string DamageExpression { get; }

    public bool AddsDamageBonus { get; }

    public string WeaponMode { get; }

    public int FixedArmor { get; }

    public override string ToString() =>
        $"CharacterCombatLoadoutCheckpointRecord(FixedArmor={FixedArmor}, AddsDamageBonus={AddsDamageBonus})";
}

internal sealed class CanonicalCharacterCheckpointRecord
{
    public CanonicalCharacterCheckpointRecord(
        Guid characterId,
        Guid ownerPlayerId,
        string name,
        IReadOnlyDictionary<string, int>? checkValues,
        CharacterHealthCheckpointRecord health,
        CharacterCombatLoadoutCheckpointRecord combatLoadout)
    {
        CharacterId = characterId;
        OwnerPlayerId = ownerPlayerId;
        Name = name;
        CheckValues = DefensiveCopyMap(checkValues, StringComparer.OrdinalIgnoreCase);
        Health = health;
        CombatLoadout = combatLoadout;
    }

    public Guid CharacterId { get; }

    public Guid OwnerPlayerId { get; }

    public string Name { get; }

    public IReadOnlyDictionary<string, int> CheckValues { get; }

    public CharacterHealthCheckpointRecord Health { get; }

    public CharacterCombatLoadoutCheckpointRecord CombatLoadout { get; }

    public override string ToString() =>
        $"CanonicalCharacterCheckpointRecord(CharacterId={CharacterId:D}, OwnerPlayerId={OwnerPlayerId:D}, CheckValueCount={CheckValues.Count})";

    private static ReadOnlyDictionary<string, int> DefensiveCopyMap(
        IReadOnlyDictionary<string, int>? source,
        StringComparer comparer)
    {
        var copy = new Dictionary<string, int>(comparer);
        if (source is not null)
        {
            foreach (var pair in source)
            {
                if (pair.Key is not null)
                {
                    copy[pair.Key] = pair.Value;
                }
            }
        }

        return new ReadOnlyDictionary<string, int>(copy);
    }
}

internal sealed class GameCheckCheckpointRecord
{
    public GameCheckCheckpointRecord(
        Guid checkId,
        Guid playerId,
        Guid characterId,
        string checkKey,
        int target,
        int roll,
        string successLevel,
        bool passed,
        long gameRevision,
        DateTimeOffset createdAtUtc)
    {
        CheckId = checkId;
        PlayerId = playerId;
        CharacterId = characterId;
        CheckKey = checkKey;
        Target = target;
        Roll = roll;
        SuccessLevel = successLevel;
        Passed = passed;
        GameRevision = gameRevision;
        CreatedAtUtc = createdAtUtc;
    }

    public Guid CheckId { get; }

    public Guid PlayerId { get; }

    public Guid CharacterId { get; }

    public string CheckKey { get; }

    public int Target { get; }

    public int Roll { get; }

    public string SuccessLevel { get; }

    public bool Passed { get; }

    public long GameRevision { get; }

    public DateTimeOffset CreatedAtUtc { get; }

    public override string ToString() =>
        $"GameCheckCheckpointRecord(CheckId={CheckId:D}, GameRevision={GameRevision}, Passed={Passed})";
}

internal sealed class CanonicalGameCheckpointSection
{
    public CanonicalGameCheckpointSection(
        int sectionVersion,
        Guid roomId,
        long gameRevision,
        MultiplayerGameStatus status,
        DateTimeOffset createdAtUtc,
        IEnumerable<CanonicalCharacterCheckpointRecord>? characters,
        GameCheckCheckpointRecord? lastCheck,
        string combatStateKind = CheckpointProtocol.CombatStateKindNone)
    {
        SectionVersion = sectionVersion;
        RoomId = roomId;
        GameRevision = gameRevision;
        Status = status;
        CreatedAtUtc = createdAtUtc;
        Characters = Array.AsReadOnly((characters ?? []).ToArray());
        LastCheck = lastCheck;
        CombatStateKind = combatStateKind;
    }

    public int SectionVersion { get; }

    public Guid RoomId { get; }

    public long GameRevision { get; }

    public MultiplayerGameStatus Status { get; }

    public DateTimeOffset CreatedAtUtc { get; }

    public IReadOnlyList<CanonicalCharacterCheckpointRecord> Characters { get; }

    public GameCheckCheckpointRecord? LastCheck { get; }

    public string CombatStateKind { get; }

    public override string ToString() =>
        $"CanonicalGameCheckpointSection(Version={SectionVersion}, RoomId={RoomId:D}, GameRevision={GameRevision}, CharacterCount={Characters.Count}, HasLastCheck={LastCheck is not null}, CombatStateKind={CombatStateKind})";
}

internal sealed class CharacterProfileCheckpointRecord
{
    public CharacterProfileCheckpointRecord(string name, int age, string background)
    {
        Name = name;
        Age = age;
        Background = background;
    }

    public string Name { get; }

    public int Age { get; }

    public string Background { get; }

    public override string ToString() =>
        $"CharacterProfileCheckpointRecord(Age={Age}, NameLength={Name?.Length ?? 0}, BackgroundLength={Background?.Length ?? 0})";
}

internal sealed class CharacterAttributesCheckpointRecord
{
    public CharacterAttributesCheckpointRecord(
        int str,
        int con,
        int siz,
        int dex,
        int app,
        int @int,
        int pow,
        int edu)
    {
        Str = str;
        Con = con;
        Siz = siz;
        Dex = dex;
        App = app;
        Int = @int;
        Pow = pow;
        Edu = edu;
    }

    public int Str { get; }

    public int Con { get; }

    public int Siz { get; }

    public int Dex { get; }

    public int App { get; }

    public int Int { get; }

    public int Pow { get; }

    public int Edu { get; }

    public override string ToString() =>
        $"CharacterAttributesCheckpointRecord(Str={Str}, Con={Con}, Siz={Siz}, Dex={Dex}, Pow={Pow})";
}

internal sealed class SkillAllocationCheckpointRecord
{
    public SkillAllocationCheckpointRecord(string skillId, int occupationPoints, int interestPoints)
    {
        SkillId = skillId;
        OccupationPoints = occupationPoints;
        InterestPoints = interestPoints;
    }

    public string SkillId { get; }

    public int OccupationPoints { get; }

    public int InterestPoints { get; }

    public override string ToString() =>
        $"SkillAllocationCheckpointRecord(OccupationPoints={OccupationPoints}, InterestPoints={InterestPoints})";
}

internal sealed class CharacterSheetCheckpointRecord
{
    public CharacterSheetCheckpointRecord(
        Guid characterId,
        Guid ownerPlayerId,
        int sheetSchemaVersion,
        string system,
        CharacterProfileCheckpointRecord profile,
        string creationMethod,
        CharacterAttributesCheckpointRecord attributes,
        int luck,
        int initialHp,
        int initialSan,
        string occupationId,
        string occupationFormulaId,
        IEnumerable<string>? occupationChoices,
        IEnumerable<SkillAllocationCheckpointRecord>? allocations,
        IReadOnlyDictionary<string, int>? computedSkills,
        int occupationPointsTotal,
        int interestPointsTotal,
        string creationProvenance)
    {
        CharacterId = characterId;
        OwnerPlayerId = ownerPlayerId;
        SheetSchemaVersion = sheetSchemaVersion;
        System = system;
        Profile = profile;
        CreationMethod = creationMethod;
        Attributes = attributes;
        Luck = luck;
        InitialHp = initialHp;
        InitialSan = initialSan;
        OccupationId = occupationId;
        OccupationFormulaId = occupationFormulaId;
        OccupationChoices = Array.AsReadOnly((occupationChoices ?? []).ToArray());
        Allocations = Array.AsReadOnly((allocations ?? []).ToArray());
        ComputedSkills = DefensiveCopySkills(computedSkills);
        OccupationPointsTotal = occupationPointsTotal;
        InterestPointsTotal = interestPointsTotal;
        CreationProvenance = creationProvenance;
    }

    public Guid CharacterId { get; }

    public Guid OwnerPlayerId { get; }

    public int SheetSchemaVersion { get; }

    public string System { get; }

    public CharacterProfileCheckpointRecord Profile { get; }

    public string CreationMethod { get; }

    public CharacterAttributesCheckpointRecord Attributes { get; }

    public int Luck { get; }

    public int InitialHp { get; }

    public int InitialSan { get; }

    public string OccupationId { get; }

    public string OccupationFormulaId { get; }

    public IReadOnlyList<string> OccupationChoices { get; }

    public IReadOnlyList<SkillAllocationCheckpointRecord> Allocations { get; }

    public IReadOnlyDictionary<string, int> ComputedSkills { get; }

    public int OccupationPointsTotal { get; }

    public int InterestPointsTotal { get; }

    public string CreationProvenance { get; }

    public override string ToString() =>
        $"CharacterSheetCheckpointRecord(CharacterId={CharacterId:D}, OwnerPlayerId={OwnerPlayerId:D}, SchemaVersion={SheetSchemaVersion}, SkillCount={ComputedSkills.Count})";

    private static ReadOnlyDictionary<string, int> DefensiveCopySkills(IReadOnlyDictionary<string, int>? source)
    {
        var copy = new Dictionary<string, int>(StringComparer.Ordinal);
        if (source is not null)
        {
            foreach (var pair in source)
            {
                if (pair.Key is not null)
                {
                    copy[pair.Key] = pair.Value;
                }
            }
        }

        return new ReadOnlyDictionary<string, int>(copy);
    }
}

internal sealed class CharacterSheetsCheckpointSection
{
    public static CharacterSheetsCheckpointSection Empty { get; } =
        new(CheckpointProtocol.CharacterSheetsSectionVersion, []);

    public CharacterSheetsCheckpointSection(
        int sectionVersion,
        IEnumerable<CharacterSheetCheckpointRecord>? sheets)
    {
        SectionVersion = sectionVersion;
        Sheets = Array.AsReadOnly((sheets ?? []).ToArray());
    }

    public int SectionVersion { get; }

    public IReadOnlyList<CharacterSheetCheckpointRecord> Sheets { get; }

    public override string ToString() =>
        $"CharacterSheetsCheckpointSection(Version={SectionVersion}, SheetCount={Sheets.Count})";
}

internal sealed class ScenarioProgressCheckpointSection
{
    public ScenarioProgressCheckpointSection(
        int sectionVersion,
        string currentSceneId,
        IEnumerable<string>? visitedSceneIds,
        IEnumerable<string>? completedSceneIds,
        IReadOnlyDictionary<string, string>? flags,
        int tension,
        int progress,
        string? endingId)
    {
        SectionVersion = sectionVersion;
        CurrentSceneId = currentSceneId;
        VisitedSceneIds = Array.AsReadOnly((visitedSceneIds ?? []).ToArray());
        CompletedSceneIds = Array.AsReadOnly((completedSceneIds ?? []).ToArray());
        Flags = DefensiveCopyFlags(flags);
        Tension = tension;
        Progress = progress;
        EndingId = endingId;
    }

    public int SectionVersion { get; }

    public string CurrentSceneId { get; }

    public IReadOnlyList<string> VisitedSceneIds { get; }

    public IReadOnlyList<string> CompletedSceneIds { get; }

    public IReadOnlyDictionary<string, string> Flags { get; }

    public int Tension { get; }

    public int Progress { get; }

    public string? EndingId { get; }

    public override string ToString() =>
        $"ScenarioProgressCheckpointSection(Version={SectionVersion}, VisitedCount={VisitedSceneIds.Count}, CompletedCount={CompletedSceneIds.Count}, FlagCount={Flags.Count}, Tension={Tension}, Progress={Progress}, HasEnding={EndingId is not null})";

    private static ReadOnlyDictionary<string, string> DefensiveCopyFlags(IReadOnlyDictionary<string, string>? source)
    {
        var copy = new Dictionary<string, string>(StringComparer.Ordinal);
        if (source is not null)
        {
            foreach (var pair in source)
            {
                if (pair.Key is not null)
                {
                    copy[pair.Key] = pair.Value;
                }
            }
        }

        return new ReadOnlyDictionary<string, string>(copy);
    }
}

internal sealed class DiscoveredClueCheckpointRecord
{
    public DiscoveredClueCheckpointRecord(
        string clueId,
        string title,
        string text,
        Guid sourceCheckId,
        long gameRevision,
        DateTimeOffset discoveredAtUtc)
    {
        ClueId = clueId;
        Title = title;
        Text = text;
        SourceCheckId = sourceCheckId;
        GameRevision = gameRevision;
        DiscoveredAtUtc = discoveredAtUtc;
    }

    public string ClueId { get; }

    public string Title { get; }

    public string Text { get; }

    public Guid SourceCheckId { get; }

    public long GameRevision { get; }

    public DateTimeOffset DiscoveredAtUtc { get; }

    public override string ToString() =>
        $"DiscoveredClueCheckpointRecord(SourceCheckId={SourceCheckId:D}, GameRevision={GameRevision})";
}

internal sealed class InvestigationAttemptCheckpointRecord
{
    public InvestigationAttemptCheckpointRecord(
        Guid playerId,
        Guid characterId,
        string actionId,
        GameCheckCheckpointRecord check,
        long gameRevision,
        DiscoveredClueCheckpointRecord? discoveredClue,
        DateTimeOffset createdAtUtc)
    {
        PlayerId = playerId;
        CharacterId = characterId;
        ActionId = actionId;
        Check = check;
        GameRevision = gameRevision;
        DiscoveredClue = discoveredClue;
        CreatedAtUtc = createdAtUtc;
    }

    public Guid PlayerId { get; }

    public Guid CharacterId { get; }

    public string ActionId { get; }

    public GameCheckCheckpointRecord Check { get; }

    public long GameRevision { get; }

    public DiscoveredClueCheckpointRecord? DiscoveredClue { get; }

    public DateTimeOffset CreatedAtUtc { get; }

    public override string ToString() =>
        $"InvestigationAttemptCheckpointRecord(PlayerId={PlayerId:D}, CharacterId={CharacterId:D}, GameRevision={GameRevision}, HasClue={DiscoveredClue is not null})";
}

internal sealed class OwnerPrivateClueCheckpointRecord
{
    public OwnerPrivateClueCheckpointRecord(
        Guid ownerPlayerId,
        Guid characterId,
        string sceneId,
        string clueId,
        string title,
        string text,
        Guid? sourceCheckId,
        long gameRevision,
        DateTimeOffset discoveredAtUtc)
    {
        OwnerPlayerId = ownerPlayerId;
        CharacterId = characterId;
        SceneId = sceneId;
        ClueId = clueId;
        Title = title;
        Text = text;
        SourceCheckId = sourceCheckId;
        GameRevision = gameRevision;
        DiscoveredAtUtc = discoveredAtUtc;
    }

    public Guid OwnerPlayerId { get; }

    public Guid CharacterId { get; }

    public string SceneId { get; }

    public string ClueId { get; }

    public string Title { get; }

    public string Text { get; }

    public Guid? SourceCheckId { get; }

    public long GameRevision { get; }

    public DateTimeOffset DiscoveredAtUtc { get; }

    public override string ToString() =>
        $"OwnerPrivateClueCheckpointRecord(OwnerPlayerId={OwnerPlayerId:D}, CharacterId={CharacterId:D}, GameRevision={GameRevision})";
}

internal sealed class PrivateKnowledgeCheckpointSection
{
    public static PrivateKnowledgeCheckpointSection Empty { get; } =
        new(CheckpointProtocol.PrivateKnowledgeSectionVersion, [], []);

    public PrivateKnowledgeCheckpointSection(
        int sectionVersion,
        IEnumerable<InvestigationAttemptCheckpointRecord>? investigationAttempts,
        IEnumerable<OwnerPrivateClueCheckpointRecord>? additionalOwnerClues = null)
    {
        SectionVersion = sectionVersion;
        InvestigationAttempts = Array.AsReadOnly((investigationAttempts ?? []).ToArray());
        AdditionalOwnerClues = Array.AsReadOnly((additionalOwnerClues ?? []).ToArray());
    }

    public int SectionVersion { get; }

    public IReadOnlyList<InvestigationAttemptCheckpointRecord> InvestigationAttempts { get; }

    public IReadOnlyList<OwnerPrivateClueCheckpointRecord> AdditionalOwnerClues { get; }

    public override string ToString() =>
        $"PrivateKnowledgeCheckpointSection(Version={SectionVersion}, AttemptCount={InvestigationAttempts.Count}, AdditionalClueCount={AdditionalOwnerClues.Count})";
}

internal sealed class PublicNarrationEntryCheckpointRecord
{
    public PublicNarrationEntryCheckpointRecord(
        long sequence,
        Guid requestId,
        long baseRevision,
        string narrative)
    {
        Sequence = sequence;
        RequestId = requestId;
        BaseRevision = baseRevision;
        Narrative = narrative;
    }

    public long Sequence { get; }

    public Guid RequestId { get; }

    public long BaseRevision { get; }

    public string Narrative { get; }

    public override string ToString() =>
        $"PublicNarrationEntryCheckpointRecord(Sequence={Sequence}, RequestId={RequestId:D}, BaseRevision={BaseRevision}, NarrativeLength={Narrative?.Length ?? 0})";
}

internal sealed class PublicNarrationCheckpointSection
{
    public static PublicNarrationCheckpointSection Empty { get; } =
        new(CheckpointProtocol.PublicNarrationSectionVersion, 0, []);

    public PublicNarrationCheckpointSection(
        int sectionVersion,
        long sequence,
        IEnumerable<PublicNarrationEntryCheckpointRecord>? entries)
    {
        SectionVersion = sectionVersion;
        Sequence = sequence;
        Entries = Array.AsReadOnly((entries ?? []).ToArray());
    }

    public int SectionVersion { get; }

    public long Sequence { get; }

    public IReadOnlyList<PublicNarrationEntryCheckpointRecord> Entries { get; }

    public override string ToString() =>
        $"PublicNarrationCheckpointSection(Version={SectionVersion}, Sequence={Sequence}, EntryCount={Entries.Count})";
}
