using System.Collections.ObjectModel;

namespace Trpg.Multiplayer.Api.Scenario;

public sealed record ScenarioSkillDescriptor(string SkillId, string RuntimeCheckKey, string DisplayNameZh);

/// <summary>
/// Authoritative Single Player CoC 7e skill ID catalog and explicit runtime check-key adapter.
/// Matches COC_SKILL_DEFINITIONS in frozen src/scenarios/library.js and Phase 4A-4C shared contract.
/// </summary>
public static class ScenarioSkillCatalog
{
    private static readonly IReadOnlyDictionary<string, ScenarioSkillDescriptor> SkillsById =
        new ReadOnlyDictionary<string, ScenarioSkillDescriptor>(
            new ScenarioSkillDescriptor[]
            {
                new("accounting", "accounting", "会计"),
                new("anthropology", "anthropology", "人类学"),
                new("appraise", "appraise", "估价"),
                new("archaeology", "archaeology", "考古学"),
                new("art_any", "art_any", "艺术/手艺（自选）"),
                new("art_literature", "art_literature", "艺术/手艺（文学）"),
                new("art_photography", "art_photography", "艺术/手艺（摄影）"),
                new("charm", "charm", "魅惑"),
                new("climb", "climb", "攀爬"),
                new("computer_use", "computer_use", "计算机使用"),
                new("credit_rating", "credit_rating", "信用评级"),
                new("cthulhu_mythos", "cthulhu_mythos", "克苏鲁神话"),
                new("disguise", "disguise", "乔装"),
                new("dodge", "dodge", "闪避"),
                new("drive_auto", "drive_auto", "汽车驾驶"),
                new("electrical_repair", "electrical_repair", "电气维修"),
                new("fast_talk", "fast_talk", "话术"),
                new("fighting_brawl", "fighting_brawl", "斗殴"),
                new("firearms_handgun", "firearms_handgun", "射击（手枪）"),
                new("firearms_rifle", "firearms_rifle", "射击（步枪/霰弹枪）"),
                new("first_aid", "first_aid", "急救"),
                new("history", "history", "历史"),
                new("intimidate", "intimidate", "恐吓"),
                new("jump", "jump", "跳跃"),
                new("law", "law", "法律"),
                new("library_use", "library_use", "图书馆使用"),
                new("listen", "listen", "聆听"),
                new("locksmith", "locksmith", "锁匠"),
                new("mechanical_repair", "mechanical_repair", "机械维修"),
                new("medicine", "medicine", "医学"),
                new("natural_world", "natural_world", "博物学"),
                new("navigate", "navigate", "导航"),
                new("occult", "occult", "神秘学"),
                new("operate_heavy_machinery", "operate_heavy_machinery", "操作重型机械"),
                new("other_language", "other_language", "外语（自选）"),
                new("own_language", "own_language", "母语"),
                new("persuade", "persuade", "说服"),
                new("psychology", "psychology", "心理学"),
                new("psychoanalysis", "psychoanalysis", "精神分析"),
                new("ride", "ride", "骑术"),
                new("science_biology", "science_biology", "科学（生物学）"),
                new("science_chemistry", "science_chemistry", "科学（化学）"),
                new("science_geology", "science_geology", "科学（地质学）"),
                new("science_pharmacy", "science_pharmacy", "科学（药学）"),
                new("science_physics", "science_physics", "科学（物理学）"),
                new("sleight_of_hand", "sleight_of_hand", "妙手"),
                new("spot_hidden", "spotHidden", "侦查"),
                new("stealth", "stealth", "潜行"),
                new("survival", "survival", "生存（自选环境）"),
                new("swim", "swim", "游泳"),
                new("throw", "throw", "投掷"),
                new("track", "track", "追踪")
            }.ToDictionary(item => item.SkillId, StringComparer.Ordinal));

    public static IReadOnlyCollection<string> AllSkillIds => SkillsById.Keys.ToArray();

    public static bool IsValidSkillId(string? skillId) =>
        skillId is not null && SkillsById.ContainsKey(skillId);

    public static bool TryGetSkill(string? skillId, out ScenarioSkillDescriptor? descriptor)
    {
        if (skillId is not null && SkillsById.TryGetValue(skillId, out var found))
        {
            descriptor = found;
            return true;
        }

        descriptor = null;
        return false;
    }

    public static string ToRuntimeCheckKey(string skillId)
    {
        if (!SkillsById.TryGetValue(skillId, out var descriptor))
        {
            throw new ArgumentException($"Unsupported CoC 7e skill ID '{skillId}'.", nameof(skillId));
        }

        return descriptor.RuntimeCheckKey;
    }
}
