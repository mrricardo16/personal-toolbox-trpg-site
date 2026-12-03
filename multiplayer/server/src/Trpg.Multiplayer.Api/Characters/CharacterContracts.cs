using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

namespace Trpg.Multiplayer.Api.Characters;

public static class CharacterSheetSchema
{
    public const int CurrentVersion = 1;
    public const string Coc7System = "coc7";
    public const string CreationMethodPointBuy480 = "pointbuy480";
    public const string CreationMethodCoc5 = "coc5";
    public const int MaxNameLength = 80;
    public const int MaxBackgroundLength = 2000;
}

/// <summary>
/// Trusted server-side ownership and room binding context supplied exclusively by authenticated server adapters.
/// Never deserialized from client payloads.
/// </summary>
public sealed record CharacterCreationContext(Guid RoomId, Guid OwnerPlayerId);

public sealed record Coc7HouseRules(
    int OccupationSkillCap = Coc7Catalog.DefaultOccupationSkillCap,
    int NonOccupationSkillCap = Coc7Catalog.DefaultNonOccupationSkillCap,
    bool RequireServerLuckRollForPointBuy = false)
{
    public static Coc7HouseRules Default { get; } = new();

    public bool IsValid() =>
        OccupationSkillCap is >= 1 and <= 99
        && NonOccupationSkillCap is >= 1 and <= 99;
}

public sealed record Coc7Attributes(
    int Str,
    int Con,
    int Siz,
    int Dex,
    int App,
    int Int,
    int Pow,
    int Edu)
{
    [JsonIgnore]
    public int Total => checked(Str + Con + Siz + Dex + App + Int + Pow + Edu);

    public int Get(Coc7AttributeKey key) => key switch
    {
        Coc7AttributeKey.Str => Str,
        Coc7AttributeKey.Con => Con,
        Coc7AttributeKey.Siz => Siz,
        Coc7AttributeKey.Dex => Dex,
        Coc7AttributeKey.App => App,
        Coc7AttributeKey.Int => Int,
        Coc7AttributeKey.Pow => Pow,
        Coc7AttributeKey.Edu => Edu,
        _ => throw new ArgumentOutOfRangeException(nameof(key))
    };
}

public sealed record CharacterProfileDraft(string Name, int Age, string Background);

public sealed record SkillAllocationDraft(string SkillId, int OccupationPoints, int InterestPoints);

public sealed record Coc5TicketSelection(Guid TicketId, int CandidateIndex, Guid? LuckTicketId = null);

public sealed record CharacterSheetDraftV1(
    int SchemaVersion,
    string System,
    CharacterProfileDraft Profile,
    string CreationMethod,
    Coc7Attributes Attributes,
    int Luck,
    string OccupationId,
    string OccupationFormulaId,
    IReadOnlyList<string> OccupationChoices,
    IReadOnlyList<SkillAllocationDraft> Allocations,
    Coc5TicketSelection? Coc5Selection = null,
    Guid? LuckTicketId = null);

public sealed record Coc7InitialDerivedStats(
    int InitialHp,
    int MaxHp,
    int InitialSan,
    int MaxSan);

public sealed record ComputedCoc7Skill(
    string SkillId,
    string Name,
    string Category,
    int BaseValue,
    int OccupationPoints,
    int InterestPoints,
    int FinalValue,
    int HardTarget,
    int ExtremeTarget,
    int EffectiveCap,
    bool IsOccupationSkill,
    bool Locked);

public sealed record Coc7SkillPointPools(
    int OccupationTotal,
    int OccupationSpent,
    int InterestTotal,
    int InterestSpent,
    int OccupationCap,
    int NonOccupationCap);

public sealed record CharacterCreationProvenance(
    string CreationMethod,
    DateTimeOffset ValidatedAtUtc,
    Guid? Coc5TicketId,
    int? Coc5CandidateIndex,
    Guid? LuckTicketId,
    bool ImportedFromLegacySp = false);

public sealed class ValidatedCharacterSheetV1
{
    public ValidatedCharacterSheetV1(
        Guid roomId,
        Guid ownerPlayerId,
        CharacterProfileDraft profile,
        string creationMethod,
        Coc7Attributes attributes,
        int attributeTotal,
        int luck,
        Coc7InitialDerivedStats derived,
        string occupationId,
        string occupationName,
        string occupationFormulaId,
        string occupationFormulaLabel,
        int creditMin,
        int creditMax,
        IEnumerable<string> occupationChoices,
        IEnumerable<string> occupationSkillIds,
        IEnumerable<ComputedCoc7Skill> skills,
        Coc7SkillPointPools skillPointPools,
        CharacterCreationProvenance provenance)
    {
        SchemaVersion = CharacterSheetSchema.CurrentVersion;
        System = CharacterSheetSchema.Coc7System;
        RoomId = roomId;
        OwnerPlayerId = ownerPlayerId;
        Profile = profile;
        CreationMethod = creationMethod;
        Attributes = attributes;
        AttributeTotal = attributeTotal;
        Luck = luck;
        Derived = derived;
        OccupationId = occupationId;
        OccupationName = occupationName;
        OccupationFormulaId = occupationFormulaId;
        OccupationFormulaLabel = occupationFormulaLabel;
        CreditMin = creditMin;
        CreditMax = creditMax;
        OccupationChoices = new ReadOnlyCollection<string>(occupationChoices.ToArray());
        OccupationSkillIds = new ReadOnlyCollection<string>(occupationSkillIds.ToArray());
        Skills = new ReadOnlyCollection<ComputedCoc7Skill>(skills.ToArray());
        SkillPointPools = skillPointPools;
        Provenance = provenance;
    }

    public int SchemaVersion { get; }

    public string System { get; }

    public Guid RoomId { get; }

    public Guid OwnerPlayerId { get; }

    public CharacterProfileDraft Profile { get; }

    public string CreationMethod { get; }

    public Coc7Attributes Attributes { get; }

    public int AttributeTotal { get; }

    public int Luck { get; }

    public Coc7InitialDerivedStats Derived { get; }

    public string OccupationId { get; }

    public string OccupationName { get; }

    public string OccupationFormulaId { get; }

    public string OccupationFormulaLabel { get; }

    public int CreditMin { get; }

    public int CreditMax { get; }

    public IReadOnlyList<string> OccupationChoices { get; }

    public IReadOnlyList<string> OccupationSkillIds { get; }

    public IReadOnlyList<ComputedCoc7Skill> Skills { get; }

    public Coc7SkillPointPools SkillPointPools { get; }

    public CharacterCreationProvenance Provenance { get; }
}

public sealed record Coc5CandidateSet(
    int Index,
    Coc7Attributes Attributes,
    int Luck,
    int AttributeTotal);

public sealed record Coc5RollTicketSnapshot(
    Guid TicketId,
    Guid RoomId,
    Guid OwnerPlayerId,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    IReadOnlyList<Coc5CandidateSet> Candidates);

public sealed record LuckRollTicketSnapshot(
    Guid TicketId,
    Guid RoomId,
    Guid OwnerPlayerId,
    int Luck,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc);

public enum CharacterValidationErrorCode
{
    InvalidContext,
    InvalidHouseRules,
    InvalidDraft,
    UnsupportedSchemaVersion,
    UnsupportedSystem,
    InvalidProfileName,
    InvalidProfileAge,
    InvalidProfileBackground,
    UnsupportedCreationMethod,
    InvalidAttributeRange,
    InvalidAttributeStep,
    InvalidPointBuyTotal,
    InvalidLuck,
    RollTicketRequired,
    RollTicketNotFound,
    RollTicketUnauthorized,
    RollTicketStale,
    RollTicketAlreadyUsed,
    InvalidCandidateIndex,
    RolledStatsTampered,
    UnexpectedRollTicket,
    LuckTicketRequired,
    LuckTicketNotFound,
    LuckTicketUnauthorized,
    LuckTicketStale,
    LuckTicketAlreadyUsed,
    LuckTampered,
    UnknownOccupation,
    UnknownOccupationFormula,
    InvalidOccupationChoiceCount,
    UnknownSkill,
    DuplicateOccupationSkill,
    InvalidOccupationChoiceGroupMember,
    LockedSkillNotAllowed,
    CreditRatingNotFreeChoice,
    DuplicateSkillAllocation,
    InvalidSkillPointAmount,
    LockedSkillAllocation,
    OccupationPointsOnNonOccupationSkill,
    SkillExceedsCap,
    OccupationBudgetMismatch,
    InterestBudgetMismatch,
    CreditRatingOutOfRange,
    InvalidJsonPayload,
    DangerousJsonKey,
    UnmappedJsonField,
    PayloadTooLarge,
    RollTicketCapacityExceeded
}

public sealed record CharacterValidationError(
    CharacterValidationErrorCode Code,
    string Message,
    string? Field = null);

public sealed class CharacterOperationResult<T>
{
    private CharacterOperationResult(T? value, IReadOnlyList<CharacterValidationError> errors)
    {
        Value = value;
        Errors = errors;
    }

    public T? Value { get; }

    public IReadOnlyList<CharacterValidationError> Errors { get; }

    public bool IsSuccess => Errors.Count == 0 && Value is not null;

    public static CharacterOperationResult<T> Success(T value) =>
        new(value, Array.Empty<CharacterValidationError>());

    public static CharacterOperationResult<T> Failure(params CharacterValidationError[] errors) =>
        new(default, Array.AsReadOnly(errors));

    public static CharacterOperationResult<T> Failure(IEnumerable<CharacterValidationError> errors) =>
        new(default, Array.AsReadOnly(errors.ToArray()));
}
