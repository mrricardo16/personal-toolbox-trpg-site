using System.Collections.ObjectModel;

namespace Trpg.Multiplayer.Api.Characters;

public enum Coc7AttributeKey
{
    Str,
    Con,
    Siz,
    Dex,
    App,
    Int,
    Pow,
    Edu
}

public enum Coc7SkillBaseKind
{
    Fixed,
    HalfDex,
    Edu
}

public sealed record Coc7AttributeDefinition(
    Coc7AttributeKey Key,
    string Id,
    string Label,
    int MinValue,
    int MaxValue,
    int DiceCount,
    int DiceFaces,
    int DiceBonus);

public sealed record Coc7SkillDefinition(
    string Id,
    string Name,
    Coc7SkillBaseKind BaseKind,
    int FixedBase,
    string Category,
    bool Locked = false);

public sealed record Coc7FormulaTerm(Coc7AttributeKey Attribute, string AttributeId, int Multiplier);

public sealed record Coc7OccupationFormula(
    string Id,
    string Label,
    IReadOnlyList<Coc7FormulaTerm> Terms);

public sealed record Coc7OccupationChoiceGroup(
    string Label,
    int Choose,
    IReadOnlyList<string> Skills);

public sealed record Coc7OccupationDefinition(
    string Id,
    string Name,
    int CreditMin,
    int CreditMax,
    IReadOnlyList<Coc7OccupationFormula> Formulas,
    IReadOnlyList<string> FixedSkills,
    IReadOnlyList<Coc7OccupationChoiceGroup> ChoiceGroups,
    int FreeSkills);

/// <summary>
/// Faithful typed C# port of the frozen Single Player CoC7 character catalog
/// (<c>src/scenarios/library.js</c> and <c>src/state.js</c>).
/// </summary>
public static class Coc7Catalog
{
    public const int PointBuyTotal = 480;
    public const int PointBuyStep = 5;
    public const int LuckMin = 15;
    public const int LuckMax = 90;
    public const int LuckStep = 5;
    public const int AgeMin = 15;
    public const int AgeMax = 99;
    public const int MaxSanValue = 99;
    public const int DefaultOccupationSkillCap = 80;
    public const int DefaultNonOccupationSkillCap = 60;
    public const int Coc5CandidateCount = 5;
    public const string CreditRatingSkillId = "credit_rating";
    public const string CthulhuMythosSkillId = "cthulhu_mythos";
    public const string SpotHiddenSkillId = "spot_hidden";
    public const string RuntimeSpotHiddenCheckKey = "spotHidden";

    private static readonly Coc7OccupationFormula FormulaEdu4 = new(
        "edu4",
        "EDU × 4",
        Array.AsReadOnly([new Coc7FormulaTerm(Coc7AttributeKey.Edu, "edu", 4)]));

    private static readonly Coc7OccupationFormula FormulaEdu2Dex2 = new(
        "edu2dex2",
        "EDU × 2 + DEX × 2",
        Array.AsReadOnly(
        [
            new Coc7FormulaTerm(Coc7AttributeKey.Edu, "edu", 2),
            new Coc7FormulaTerm(Coc7AttributeKey.Dex, "dex", 2)
        ]));

    private static readonly Coc7OccupationFormula FormulaEdu2App2 = new(
        "edu2app2",
        "EDU × 2 + APP × 2",
        Array.AsReadOnly(
        [
            new Coc7FormulaTerm(Coc7AttributeKey.Edu, "edu", 2),
            new Coc7FormulaTerm(Coc7AttributeKey.App, "app", 2)
        ]));

    private static readonly Coc7OccupationFormula FormulaEdu2Str2 = new(
        "edu2str2",
        "EDU × 2 + STR × 2",
        Array.AsReadOnly(
        [
            new Coc7FormulaTerm(Coc7AttributeKey.Edu, "edu", 2),
            new Coc7FormulaTerm(Coc7AttributeKey.Str, "str", 2)
        ]));

    private static readonly IReadOnlyList<string> SocialChoiceSkills = Array.AsReadOnly(
    [
        "charm",
        "fast_talk",
        "intimidate",
        "persuade"
    ]);

    public static IReadOnlyList<Coc7AttributeDefinition> Attributes { get; } = Array.AsReadOnly(
    [
        new Coc7AttributeDefinition(Coc7AttributeKey.Str, "str", "力量 STR", 15, 90, 3, 6, 0),
        new Coc7AttributeDefinition(Coc7AttributeKey.Con, "con", "体质 CON", 15, 90, 3, 6, 0),
        new Coc7AttributeDefinition(Coc7AttributeKey.Siz, "siz", "体型 SIZ", 40, 90, 2, 6, 6),
        new Coc7AttributeDefinition(Coc7AttributeKey.Dex, "dex", "敏捷 DEX", 15, 90, 3, 6, 0),
        new Coc7AttributeDefinition(Coc7AttributeKey.App, "app", "外貌 APP", 15, 90, 3, 6, 0),
        new Coc7AttributeDefinition(Coc7AttributeKey.Int, "int", "智力 INT", 40, 90, 2, 6, 6),
        new Coc7AttributeDefinition(Coc7AttributeKey.Pow, "pow", "意志 POW", 15, 90, 3, 6, 0),
        new Coc7AttributeDefinition(Coc7AttributeKey.Edu, "edu", "教育 EDU", 40, 90, 2, 6, 6)
    ]);

    public static IReadOnlyList<Coc7SkillDefinition> Skills { get; } = Array.AsReadOnly(
    [
        new Coc7SkillDefinition("accounting", "会计", Coc7SkillBaseKind.Fixed, 5, "知识"),
        new Coc7SkillDefinition("anthropology", "人类学", Coc7SkillBaseKind.Fixed, 1, "知识"),
        new Coc7SkillDefinition("appraise", "估价", Coc7SkillBaseKind.Fixed, 5, "调查"),
        new Coc7SkillDefinition("archaeology", "考古学", Coc7SkillBaseKind.Fixed, 1, "知识"),
        new Coc7SkillDefinition("art_any", "艺术/手艺（自选）", Coc7SkillBaseKind.Fixed, 5, "技艺"),
        new Coc7SkillDefinition("art_literature", "艺术/手艺（文学）", Coc7SkillBaseKind.Fixed, 5, "技艺"),
        new Coc7SkillDefinition("art_photography", "艺术/手艺（摄影）", Coc7SkillBaseKind.Fixed, 5, "技艺"),
        new Coc7SkillDefinition("charm", "魅惑", Coc7SkillBaseKind.Fixed, 15, "社交"),
        new Coc7SkillDefinition("climb", "攀爬", Coc7SkillBaseKind.Fixed, 20, "行动"),
        new Coc7SkillDefinition("computer_use", "计算机使用", Coc7SkillBaseKind.Fixed, 5, "现代"),
        new Coc7SkillDefinition("credit_rating", "信用评级", Coc7SkillBaseKind.Fixed, 0, "社会"),
        new Coc7SkillDefinition("cthulhu_mythos", "克苏鲁神话", Coc7SkillBaseKind.Fixed, 0, "神话", Locked: true),
        new Coc7SkillDefinition("disguise", "乔装", Coc7SkillBaseKind.Fixed, 5, "社交"),
        new Coc7SkillDefinition("dodge", "闪避", Coc7SkillBaseKind.HalfDex, 0, "战斗"),
        new Coc7SkillDefinition("drive_auto", "汽车驾驶", Coc7SkillBaseKind.Fixed, 20, "行动"),
        new Coc7SkillDefinition("electrical_repair", "电气维修", Coc7SkillBaseKind.Fixed, 10, "技艺"),
        new Coc7SkillDefinition("fast_talk", "话术", Coc7SkillBaseKind.Fixed, 5, "社交"),
        new Coc7SkillDefinition("fighting_brawl", "斗殴", Coc7SkillBaseKind.Fixed, 25, "战斗"),
        new Coc7SkillDefinition("firearms_handgun", "射击（手枪）", Coc7SkillBaseKind.Fixed, 20, "战斗"),
        new Coc7SkillDefinition("firearms_rifle", "射击（步枪/霰弹枪）", Coc7SkillBaseKind.Fixed, 25, "战斗"),
        new Coc7SkillDefinition("first_aid", "急救", Coc7SkillBaseKind.Fixed, 30, "医疗"),
        new Coc7SkillDefinition("history", "历史", Coc7SkillBaseKind.Fixed, 5, "知识"),
        new Coc7SkillDefinition("intimidate", "恐吓", Coc7SkillBaseKind.Fixed, 15, "社交"),
        new Coc7SkillDefinition("jump", "跳跃", Coc7SkillBaseKind.Fixed, 20, "行动"),
        new Coc7SkillDefinition("law", "法律", Coc7SkillBaseKind.Fixed, 5, "知识"),
        new Coc7SkillDefinition("library_use", "图书馆使用", Coc7SkillBaseKind.Fixed, 20, "调查"),
        new Coc7SkillDefinition("listen", "聆听", Coc7SkillBaseKind.Fixed, 20, "调查"),
        new Coc7SkillDefinition("locksmith", "锁匠", Coc7SkillBaseKind.Fixed, 1, "技艺"),
        new Coc7SkillDefinition("mechanical_repair", "机械维修", Coc7SkillBaseKind.Fixed, 10, "技艺"),
        new Coc7SkillDefinition("medicine", "医学", Coc7SkillBaseKind.Fixed, 1, "医疗"),
        new Coc7SkillDefinition("natural_world", "博物学", Coc7SkillBaseKind.Fixed, 10, "知识"),
        new Coc7SkillDefinition("navigate", "导航", Coc7SkillBaseKind.Fixed, 10, "行动"),
        new Coc7SkillDefinition("occult", "神秘学", Coc7SkillBaseKind.Fixed, 5, "知识"),
        new Coc7SkillDefinition("operate_heavy_machinery", "操作重型机械", Coc7SkillBaseKind.Fixed, 1, "技艺"),
        new Coc7SkillDefinition("other_language", "外语（自选）", Coc7SkillBaseKind.Fixed, 1, "语言"),
        new Coc7SkillDefinition("own_language", "母语", Coc7SkillBaseKind.Edu, 0, "语言"),
        new Coc7SkillDefinition("persuade", "说服", Coc7SkillBaseKind.Fixed, 10, "社交"),
        new Coc7SkillDefinition("psychology", "心理学", Coc7SkillBaseKind.Fixed, 10, "调查"),
        new Coc7SkillDefinition("psychoanalysis", "精神分析", Coc7SkillBaseKind.Fixed, 1, "医疗"),
        new Coc7SkillDefinition("ride", "骑术", Coc7SkillBaseKind.Fixed, 5, "行动"),
        new Coc7SkillDefinition("science_biology", "科学（生物学）", Coc7SkillBaseKind.Fixed, 1, "科学"),
        new Coc7SkillDefinition("science_chemistry", "科学（化学）", Coc7SkillBaseKind.Fixed, 1, "科学"),
        new Coc7SkillDefinition("science_geology", "科学（地质学）", Coc7SkillBaseKind.Fixed, 1, "科学"),
        new Coc7SkillDefinition("science_pharmacy", "科学（药学）", Coc7SkillBaseKind.Fixed, 1, "科学"),
        new Coc7SkillDefinition("science_physics", "科学（物理学）", Coc7SkillBaseKind.Fixed, 1, "科学"),
        new Coc7SkillDefinition("sleight_of_hand", "妙手", Coc7SkillBaseKind.Fixed, 10, "技艺"),
        new Coc7SkillDefinition("spot_hidden", "侦查", Coc7SkillBaseKind.Fixed, 25, "调查"),
        new Coc7SkillDefinition("stealth", "潜行", Coc7SkillBaseKind.Fixed, 20, "行动"),
        new Coc7SkillDefinition("survival", "生存（自选环境）", Coc7SkillBaseKind.Fixed, 10, "行动"),
        new Coc7SkillDefinition("swim", "游泳", Coc7SkillBaseKind.Fixed, 20, "行动"),
        new Coc7SkillDefinition("throw", "投掷", Coc7SkillBaseKind.Fixed, 20, "行动"),
        new Coc7SkillDefinition("track", "追踪", Coc7SkillBaseKind.Fixed, 10, "调查")
    ]);

    public static IReadOnlyList<Coc7OccupationDefinition> Occupations { get; } = Array.AsReadOnly(
    [
        new Coc7OccupationDefinition(
            "archaeologist",
            "考古学家",
            10,
            40,
            Array.AsReadOnly([FormulaEdu4]),
            Array.AsReadOnly(
            [
                "appraise",
                "archaeology",
                "history",
                "other_language",
                "library_use",
                "spot_hidden",
                "mechanical_repair"
            ]),
            Array.AsReadOnly(
            [
                new Coc7OccupationChoiceGroup(
                    "选择 1 项",
                    1,
                    Array.AsReadOnly(["navigate", "science_geology"]))
            ]),
            0),
        new Coc7OccupationDefinition(
            "author",
            "作家",
            9,
            30,
            Array.AsReadOnly([FormulaEdu4]),
            Array.AsReadOnly(
            [
                "art_literature",
                "history",
                "library_use",
                "other_language",
                "own_language",
                "psychology"
            ]),
            Array.AsReadOnly(
            [
                new Coc7OccupationChoiceGroup(
                    "博物学或神秘学，选择 1 项",
                    1,
                    Array.AsReadOnly(["natural_world", "occult"]))
            ]),
            1),
        new Coc7OccupationDefinition(
            "cat_burglar",
            "飞贼",
            5,
            40,
            Array.AsReadOnly([FormulaEdu2Dex2]),
            Array.AsReadOnly(
            [
                "appraise",
                "climb",
                "listen",
                "locksmith",
                "sleight_of_hand",
                "stealth",
                "spot_hidden"
            ]),
            Array.AsReadOnly(
            [
                new Coc7OccupationChoiceGroup(
                    "维修技能，选择 1 项",
                    1,
                    Array.AsReadOnly(["electrical_repair", "mechanical_repair"]))
            ]),
            0),
        new Coc7OccupationDefinition(
            "dilettante",
            "富家子弟",
            50,
            99,
            Array.AsReadOnly([FormulaEdu2App2]),
            Array.AsReadOnly(
            [
                "art_any",
                "firearms_handgun",
                "other_language",
                "ride"
            ]),
            Array.AsReadOnly(
            [
                new Coc7OccupationChoiceGroup("社交技能，选择 1 项", 1, SocialChoiceSkills)
            ]),
            3),
        new Coc7OccupationDefinition(
            "explorer",
            "探险家",
            55,
            80,
            Array.AsReadOnly([FormulaEdu2App2, FormulaEdu2Dex2, FormulaEdu2Str2]),
            Array.AsReadOnly(
            [
                "firearms_rifle",
                "history",
                "jump",
                "natural_world",
                "navigate",
                "other_language",
                "survival"
            ]),
            Array.AsReadOnly(
            [
                new Coc7OccupationChoiceGroup(
                    "攀爬或游泳，选择 1 项",
                    1,
                    Array.AsReadOnly(["climb", "swim"]))
            ]),
            0),
        new Coc7OccupationDefinition(
            "journalist",
            "调查记者",
            9,
            30,
            Array.AsReadOnly([FormulaEdu4]),
            Array.AsReadOnly(
            [
                "art_photography",
                "history",
                "library_use",
                "own_language",
                "psychology"
            ]),
            Array.AsReadOnly(
            [
                new Coc7OccupationChoiceGroup("社交技能，选择 1 项", 1, SocialChoiceSkills)
            ]),
            2),
        new Coc7OccupationDefinition(
            "nurse",
            "护士",
            9,
            30,
            Array.AsReadOnly([FormulaEdu4]),
            Array.AsReadOnly(
            [
                "first_aid",
                "listen",
                "medicine",
                "psychology",
                "science_biology",
                "science_chemistry",
                "spot_hidden"
            ]),
            Array.AsReadOnly(
            [
                new Coc7OccupationChoiceGroup("社交技能，选择 1 项", 1, SocialChoiceSkills)
            ]),
            0),
        new Coc7OccupationDefinition(
            "private_investigator",
            "私家侦探",
            9,
            30,
            Array.AsReadOnly([FormulaEdu2Dex2, FormulaEdu2Str2]),
            Array.AsReadOnly(
            [
                "art_photography",
                "disguise",
                "law",
                "library_use",
                "psychology",
                "spot_hidden"
            ]),
            Array.AsReadOnly(
            [
                new Coc7OccupationChoiceGroup("社交技能，选择 1 项", 1, SocialChoiceSkills)
            ]),
            1),
        new Coc7OccupationDefinition(
            "professor",
            "教授",
            20,
            70,
            Array.AsReadOnly([FormulaEdu4]),
            Array.AsReadOnly(
            [
                "library_use",
                "other_language",
                "own_language",
                "psychology"
            ]),
            Array.Empty<Coc7OccupationChoiceGroup>(),
            4),
        new Coc7OccupationDefinition(
            "soldier",
            "士兵",
            9,
            30,
            Array.AsReadOnly([FormulaEdu2Dex2, FormulaEdu2Str2]),
            Array.AsReadOnly(
            [
                "dodge",
                "fighting_brawl",
                "firearms_rifle",
                "stealth",
                "survival"
            ]),
            Array.AsReadOnly(
            [
                new Coc7OccupationChoiceGroup(
                    "攀爬或游泳，选择 1 项",
                    1,
                    Array.AsReadOnly(["climb", "swim"])),
                new Coc7OccupationChoiceGroup(
                    "支援技能，选择 2 项",
                    2,
                    Array.AsReadOnly(["first_aid", "mechanical_repair", "other_language"]))
            ]),
            0),
        new Coc7OccupationDefinition(
            "custom",
            "自定义职业",
            0,
            99,
            Array.AsReadOnly([FormulaEdu4]),
            Array.Empty<string>(),
            Array.Empty<Coc7OccupationChoiceGroup>(),
            8)
    ]);

    public static IReadOnlyDictionary<string, Coc7SkillDefinition> SkillById { get; } =
        new ReadOnlyDictionary<string, Coc7SkillDefinition>(
            Skills.ToDictionary(skill => skill.Id, StringComparer.Ordinal));

    public static IReadOnlyDictionary<string, Coc7OccupationDefinition> OccupationById { get; } =
        new ReadOnlyDictionary<string, Coc7OccupationDefinition>(
            Occupations.ToDictionary(occupation => occupation.Id, StringComparer.Ordinal));

    public static bool TryGetSkill(string? skillId, out Coc7SkillDefinition? skill)
    {
        if (string.IsNullOrEmpty(skillId))
        {
            skill = null;
            return false;
        }

        return SkillById.TryGetValue(skillId, out skill);
    }

    public static bool TryGetOccupation(string? occupationId, out Coc7OccupationDefinition? occupation)
    {
        if (string.IsNullOrEmpty(occupationId))
        {
            occupation = null;
            return false;
        }

        return OccupationById.TryGetValue(occupationId, out occupation);
    }

    public static bool TryGetFormula(
        Coc7OccupationDefinition occupation,
        string? formulaId,
        out Coc7OccupationFormula? formula)
    {
        ArgumentNullException.ThrowIfNull(occupation);
        if (string.IsNullOrEmpty(formulaId))
        {
            formula = null;
            return false;
        }

        formula = occupation.Formulas.FirstOrDefault(
            candidate => string.Equals(candidate.Id, formulaId, StringComparison.Ordinal));
        return formula is not null;
    }

    public static int GetSkillBase(Coc7SkillDefinition skill, Coc7Attributes attributes)
    {
        ArgumentNullException.ThrowIfNull(skill);
        ArgumentNullException.ThrowIfNull(attributes);
        return skill.BaseKind switch
        {
            Coc7SkillBaseKind.HalfDex => attributes.Dex / 2,
            Coc7SkillBaseKind.Edu => attributes.Edu,
            _ => skill.FixedBase
        };
    }

    public static int GetSkillBase(string skillId, Coc7Attributes attributes)
    {
        if (!TryGetSkill(skillId, out var skill) || skill is null)
        {
            throw new ArgumentException($"Unknown CoC7 skill '{skillId}'.", nameof(skillId));
        }

        return GetSkillBase(skill, attributes);
    }

    public static int CalculateOccupationPoints(Coc7OccupationFormula formula, Coc7Attributes attributes)
    {
        ArgumentNullException.ThrowIfNull(formula);
        ArgumentNullException.ThrowIfNull(attributes);
        var total = 0;
        foreach (var term in formula.Terms)
        {
            total = checked(total + checked(attributes.Get(term.Attribute) * term.Multiplier));
        }

        return total;
    }

    public static int CalculateInterestPoints(Coc7Attributes attributes)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        return checked(attributes.Int * 2);
    }

    public static Coc7InitialDerivedStats ComputeInitialDerived(Coc7Attributes attributes)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        var maxHp = checked(attributes.Con + attributes.Siz) / 10;
        var initialSan = attributes.Pow;
        return new Coc7InitialDerivedStats(maxHp, maxHp, initialSan, MaxSanValue);
    }
}
