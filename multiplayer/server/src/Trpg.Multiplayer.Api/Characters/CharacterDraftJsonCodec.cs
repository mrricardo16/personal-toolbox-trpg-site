using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Trpg.Multiplayer.Api.Characters;

public sealed record ImportedCharacterDraft(
    CharacterSheetDraftV1 Draft,
    bool ImportedFromLegacySp,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Safe bounded JSON codec for exporting and importing versioned <see cref="CharacterSheetDraftV1"/> drafts,
/// plus explicit conversion from legacy Single Player CoC7 character/save JSON.
/// Export never emits server tickets, owner/room IDs, or derived stats; import never trusts or fabricates
/// server roll tickets and always requires full server re-validation.
/// </summary>
public static class CharacterDraftJsonCodec
{
    public const int MaxJsonBytes = 65_536;
    public const int MaxJsonDepth = 16;

    private static readonly HashSet<string> DangerousKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "__proto__",
        "prototype",
        "constructor"
    };

    private static readonly HashSet<string> AllowedDraftRootKeys = new(StringComparer.Ordinal)
    {
        "schemaVersion",
        "system",
        "profile",
        "creationMethod",
        "attributes",
        "luck",
        "occupationId",
        "occupationFormulaId",
        "occupationChoices",
        "allocations"
    };

    private static readonly HashSet<string> AllowedProfileKeys = new(StringComparer.Ordinal)
    {
        "name",
        "age",
        "background"
    };

    private static readonly HashSet<string> AllowedAttributeKeys = new(StringComparer.Ordinal)
    {
        "str",
        "con",
        "siz",
        "dex",
        "app",
        "int",
        "pow",
        "edu"
    };

    private static readonly HashSet<string> AllowedAllocationKeys = new(StringComparer.Ordinal)
    {
        "skillId",
        "occupationPoints",
        "interestPoints"
    };

    private static readonly JsonWriterOptions ExportWriterOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// Exports a clean, portable <see cref="CharacterSheetDraftV1"/> JSON document without derived HP/SAN,
    /// computed skill totals, owner/room identities, or server roll tickets.
    /// </summary>
    public static string ExportDraftJson(CharacterSheetDraftV1 draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(draft.Profile);
        ArgumentNullException.ThrowIfNull(draft.Attributes);

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, ExportWriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", CharacterSheetSchema.CurrentVersion);
            writer.WriteString("system", CharacterSheetSchema.Coc7System);

            writer.WriteStartObject("profile");
            writer.WriteString("name", draft.Profile.Name ?? string.Empty);
            writer.WriteNumber("age", draft.Profile.Age);
            writer.WriteString("background", draft.Profile.Background ?? string.Empty);
            writer.WriteEndObject();

            writer.WriteString("creationMethod", draft.CreationMethod ?? string.Empty);

            writer.WriteStartObject("attributes");
            writer.WriteNumber("str", draft.Attributes.Str);
            writer.WriteNumber("con", draft.Attributes.Con);
            writer.WriteNumber("siz", draft.Attributes.Siz);
            writer.WriteNumber("dex", draft.Attributes.Dex);
            writer.WriteNumber("app", draft.Attributes.App);
            writer.WriteNumber("int", draft.Attributes.Int);
            writer.WriteNumber("pow", draft.Attributes.Pow);
            writer.WriteNumber("edu", draft.Attributes.Edu);
            writer.WriteEndObject();

            writer.WriteNumber("luck", draft.Luck);
            writer.WriteString("occupationId", draft.OccupationId ?? string.Empty);
            writer.WriteString("occupationFormulaId", draft.OccupationFormulaId ?? string.Empty);

            writer.WriteStartArray("occupationChoices");
            foreach (var choice in draft.OccupationChoices ?? Array.Empty<string>())
            {
                writer.WriteStringValue(choice ?? string.Empty);
            }

            writer.WriteEndArray();

            writer.WriteStartArray("allocations");
            foreach (var allocation in (draft.Allocations ?? Array.Empty<SkillAllocationDraft>()).Where(item => item is not null && (item.OccupationPoints != 0 || item.InterestPoints != 0)))
            {
                writer.WriteStartObject();
                writer.WriteString("skillId", allocation.SkillId);
                writer.WriteNumber("occupationPoints", allocation.OccupationPoints);
                writer.WriteNumber("interestPoints", allocation.InterestPoints);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    public static string ExportDraftJson(ValidatedCharacterSheetV1 sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        var draft = new CharacterSheetDraftV1(
            CharacterSheetSchema.CurrentVersion,
            CharacterSheetSchema.Coc7System,
            sheet.Profile,
            sheet.CreationMethod,
            sheet.Attributes,
            sheet.Luck,
            sheet.OccupationId,
            sheet.OccupationFormulaId,
            sheet.OccupationChoices,
            sheet.Skills
                .Where(skill => skill.OccupationPoints > 0 || skill.InterestPoints > 0)
                .Select(skill => new SkillAllocationDraft(skill.SkillId, skill.OccupationPoints, skill.InterestPoints))
                .ToArray());
        return ExportDraftJson(draft);
    }

    /// <summary>
    /// Parses a versioned <see cref="CharacterSheetDraftV1"/> JSON document strictly (rejecting unknown fields,
    /// dangerous keys, duplicate keys, string-encoded numbers, and oversized payloads).
    /// </summary>
    public static CharacterOperationResult<ImportedCharacterDraft> ParseDraftJson(
        string json,
        bool allowLegacySpConversion = true)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return CharacterOperationResult<ImportedCharacterDraft>.Failure(
                new CharacterValidationError(
                    CharacterValidationErrorCode.InvalidJsonPayload,
                    "导入的 JSON 内容不能为空。"));
        }

        var byteCount = Encoding.UTF8.GetByteCount(json);
        if (byteCount > MaxJsonBytes)
        {
            return CharacterOperationResult<ImportedCharacterDraft>.Failure(
                new CharacterValidationError(
                    CharacterValidationErrorCode.PayloadTooLarge,
                    $"导入的 JSON 超过最大体积限制（{MaxJsonBytes} 字节）。"));
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(
                json,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = MaxJsonDepth
                });
        }
        catch (JsonException)
        {
            return CharacterOperationResult<ImportedCharacterDraft>.Failure(
                new CharacterValidationError(
                    CharacterValidationErrorCode.InvalidJsonPayload,
                    "无法解析 JSON，请检查语法与嵌套深度。"));
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return CharacterOperationResult<ImportedCharacterDraft>.Failure(
                    new CharacterValidationError(
                        CharacterValidationErrorCode.InvalidJsonPayload,
                        "角色卡 JSON 顶层必须是对象。"));
            }

            var safetyError = InspectElementSafety(root);
            if (safetyError is not null)
            {
                return CharacterOperationResult<ImportedCharacterDraft>.Failure(safetyError);
            }

            if (LooksLikeLegacySpPayload(root))
            {
                if (!allowLegacySpConversion)
                {
                    return CharacterOperationResult<ImportedCharacterDraft>.Failure(
                        new CharacterValidationError(
                            CharacterValidationErrorCode.UnsupportedSchemaVersion,
                            "当前未启用旧版单人角色卡格式转换。"));
                }

                return ConvertLegacySpElement(root);
            }

            return ParseStrictV1Element(root);
        }
    }

    private static bool LooksLikeLegacySpPayload(JsonElement root)
    {
        // Legacy SP save envelope: { schemaVersion: 1..8, state: { character: { system: "coc7", ... } } }
        if (root.TryGetProperty("state", out var stateElem)
            && stateElem.ValueKind == JsonValueKind.Object
            && stateElem.TryGetProperty("character", out var charElem)
            && charElem.ValueKind == JsonValueKind.Object)
        {
            return true;
        }

        // Standalone legacy SP character: no schemaVersion, has system == "coc7" and skills array (instead of profile/allocations)
        if (!root.TryGetProperty("schemaVersion", out _)
            && root.TryGetProperty("system", out var systemElem)
            && systemElem.ValueKind == JsonValueKind.String
            && string.Equals(systemElem.GetString(), CharacterSheetSchema.Coc7System, StringComparison.Ordinal)
            && (root.TryGetProperty("skills", out _) || root.TryGetProperty("name", out _)))
        {
            return true;
        }

        return false;
    }

    private static CharacterOperationResult<ImportedCharacterDraft> ParseStrictV1Element(JsonElement root)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (!AllowedDraftRootKeys.Contains(property.Name))
            {
                return CharacterOperationResult<ImportedCharacterDraft>.Failure(
                    new CharacterValidationError(
                        CharacterValidationErrorCode.UnmappedJsonField,
                        $"草案 JSON 包含不受支持或禁止伪造的字段：{property.Name}。",
                        property.Name));
            }
        }

        if (!TryReadStrictInt32(root, "schemaVersion", out var schemaVersion))
        {
            return InvalidField("schemaVersion", "缺少或无效的 schemaVersion 整数。");
        }

        if (!TryReadRequiredString(root, "system", out var system))
        {
            return InvalidField("system", "缺少有效的 system 字符串。");
        }

        if (!root.TryGetProperty("profile", out var profileElem) || profileElem.ValueKind != JsonValueKind.Object)
        {
            return InvalidField("profile", "缺少有效的 profile 对象。");
        }

        foreach (var prop in profileElem.EnumerateObject())
        {
            if (!AllowedProfileKeys.Contains(prop.Name))
            {
                return CharacterOperationResult<ImportedCharacterDraft>.Failure(
                    new CharacterValidationError(
                        CharacterValidationErrorCode.UnmappedJsonField,
                        $"profile 包含未定义字段：{prop.Name}。",
                        $"profile.{prop.Name}"));
            }
        }

        if (!TryReadRequiredString(profileElem, "name", out var name)
            || !TryReadStrictInt32(profileElem, "age", out var age)
            || !TryReadStringOrEmpty(profileElem, "background", out var background))
        {
            return InvalidField("profile", "profile 字段格式无效。");
        }

        if (!TryReadRequiredString(root, "creationMethod", out var creationMethod))
        {
            return InvalidField("creationMethod", "缺少有效的 creationMethod 字符串。");
        }

        if (!root.TryGetProperty("attributes", out var attrsElem) || attrsElem.ValueKind != JsonValueKind.Object)
        {
            return InvalidField("attributes", "缺少有效的 attributes 对象。");
        }

        foreach (var prop in attrsElem.EnumerateObject())
        {
            if (!AllowedAttributeKeys.Contains(prop.Name))
            {
                return CharacterOperationResult<ImportedCharacterDraft>.Failure(
                    new CharacterValidationError(
                        CharacterValidationErrorCode.UnmappedJsonField,
                        $"attributes 包含未定义字段：{prop.Name}。",
                        $"attributes.{prop.Name}"));
            }
        }

        if (!TryReadAttributes(attrsElem, out var attributes))
        {
            return InvalidField("attributes", "八项基础属性必须全部为整数。");
        }

        if (!TryReadStrictInt32(root, "luck", out var luck))
        {
            return InvalidField("luck", "luck 必须是整数。");
        }

        if (!TryReadRequiredString(root, "occupationId", out var occupationId)
            || !TryReadRequiredString(root, "occupationFormulaId", out var occupationFormulaId))
        {
            return InvalidField("occupationId", "缺少有效的职业或职业公式标识。");
        }

        if (!TryReadStringList(root, "occupationChoices", out var occupationChoices))
        {
            return InvalidField("occupationChoices", "occupationChoices 必须是字符串数组。");
        }

        if (!root.TryGetProperty("allocations", out var allocsElem) || allocsElem.ValueKind != JsonValueKind.Array)
        {
            return InvalidField("allocations", "allocations 必须是数组。");
        }

        var allocations = new List<SkillAllocationDraft>();
        var allocIndex = 0;
        foreach (var item in allocsElem.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                return InvalidField($"allocations[{allocIndex}]", "技能分配条目必须是对象。");
            }

            foreach (var prop in item.EnumerateObject())
            {
                if (!AllowedAllocationKeys.Contains(prop.Name))
                {
                    return CharacterOperationResult<ImportedCharacterDraft>.Failure(
                        new CharacterValidationError(
                            CharacterValidationErrorCode.UnmappedJsonField,
                            $"技能分配条目包含未定义字段：{prop.Name}。",
                            $"allocations[{allocIndex}].{prop.Name}"));
                }
            }

            if (!TryReadRequiredString(item, "skillId", out var skillId)
                || !TryReadStrictInt32(item, "occupationPoints", out var op)
                || !TryReadStrictInt32(item, "interestPoints", out var ip))
            {
                return InvalidField($"allocations[{allocIndex}]", "技能分配条目必须包含字符串 skillId 与整数点数。");
            }

            allocations.Add(new SkillAllocationDraft(skillId, op, ip));
            allocIndex++;
        }

        var draft = new CharacterSheetDraftV1(
            schemaVersion,
            system,
            new CharacterProfileDraft(name, age, background),
            creationMethod,
            attributes!,
            luck,
            occupationId,
            occupationFormulaId,
            Array.AsReadOnly(occupationChoices!),
            Array.AsReadOnly(allocations.ToArray()),
            Coc5Selection: null,
            LuckTicketId: null);

        var warnings = new List<string>();
        if (string.Equals(creationMethod, CharacterSheetSchema.CreationMethodCoc5, StringComparison.Ordinal))
        {
            warnings.Add("导入的草案使用天命五选一（coc5）方式，不含服务端掷骰票据；需向服务端重新掷骰并选择候选组，或切换为 480 购点后方可提交。");
        }

        return CharacterOperationResult<ImportedCharacterDraft>.Success(
            new ImportedCharacterDraft(draft, ImportedFromLegacySp: false, Array.AsReadOnly(warnings.ToArray())));
    }

    private static CharacterOperationResult<ImportedCharacterDraft> ConvertLegacySpElement(JsonElement root)
    {
        var source = root;
        if (root.TryGetProperty("state", out var stateElem)
            && stateElem.ValueKind == JsonValueKind.Object
            && stateElem.TryGetProperty("character", out var charElem)
            && charElem.ValueKind == JsonValueKind.Object)
        {
            if (!TryReadStrictInt32(root, "schemaVersion", out var saveVersion) || saveVersion is < 1 or > 8)
            {
                return InvalidField("schemaVersion", "不支持的旧版单人存档 schemaVersion（仅支持 1～8）。");
            }

            source = charElem;
        }

        if (!TryReadRequiredString(source, "system", out var system)
            || !string.Equals(system, CharacterSheetSchema.Coc7System, StringComparison.Ordinal))
        {
            return CharacterOperationResult<ImportedCharacterDraft>.Failure(
                new CharacterValidationError(
                    CharacterValidationErrorCode.UnsupportedSystem,
                    "旧版导入仅支持 system=coc7 的角色卡。",
                    "system"));
        }

        if (!TryReadRequiredString(source, "name", out var name)
            || !TryReadStrictInt32(source, "age", out var age)
            || !TryReadStringOrEmpty(source, "background", out var background))
        {
            return InvalidField("profile", "旧版角色卡缺少有效的姓名、年龄或背景字段。");
        }

        if (!source.TryGetProperty("attributes", out var attrsElem)
            || attrsElem.ValueKind != JsonValueKind.Object
            || !TryReadAttributes(attrsElem, out var attributes))
        {
            return InvalidField("attributes", "旧版角色卡缺少有效的八项基础属性。");
        }

        if (!TryReadStrictInt32(source, "luck", out var luck))
        {
            return InvalidField("luck", "旧版角色卡缺少有效的整数幸运值。");
        }

        var creationMethod = TryReadRequiredString(source, "creationMethod", out var rawMethod)
            ? rawMethod
            : CharacterSheetSchema.CreationMethodCoc5;
        if (!TryReadRequiredString(source, "occupationId", out var occupationId)
            || !TryReadRequiredString(source, "occupationFormulaId", out var occupationFormulaId))
        {
            return InvalidField("occupationId", "旧版角色卡缺少职业或职业公式字段。");
        }

        if (!TryReadStringList(source, "occupationChoices", out var occupationChoices))
        {
            return InvalidField("occupationChoices", "旧版角色卡职业自选技能格式无效。");
        }

        if (!source.TryGetProperty("skills", out var skillsElem) || skillsElem.ValueKind != JsonValueKind.Array)
        {
            return InvalidField("skills", "旧版角色卡缺少 skills 数组。");
        }

        var allocations = new List<SkillAllocationDraft>();
        var idx = 0;
        foreach (var item in skillsElem.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                return InvalidField($"skills[{idx}]", "旧版技能条目必须是对象。");
            }

            if (!TryReadRequiredString(item, "id", out var skillId))
            {
                return InvalidField($"skills[{idx}].id", "旧版技能条目缺少 id。");
            }

            var hasOp = item.TryGetProperty("occupationPoints", out _);
            var hasIp = item.TryGetProperty("interestPoints", out _);
            if (!hasOp && !hasIp)
            {
                return InvalidField($"skills[{idx}]", "旧版技能条目缺少 occupationPoints / interestPoints，无法安全转换。");
            }

            if (!TryReadStrictInt32(item, "occupationPoints", out var op)
                || !TryReadStrictInt32(item, "interestPoints", out var ip))
            {
                return InvalidField($"skills[{idx}]", "旧版技能点数必须为整数。");
            }

            if (op != 0 || ip != 0)
            {
                allocations.Add(new SkillAllocationDraft(skillId, op, ip));
            }

            idx++;
        }

        var draft = new CharacterSheetDraftV1(
            CharacterSheetSchema.CurrentVersion,
            CharacterSheetSchema.Coc7System,
            new CharacterProfileDraft(name, age, background),
            creationMethod,
            attributes!,
            luck,
            occupationId,
            occupationFormulaId,
            Array.AsReadOnly(occupationChoices!),
            Array.AsReadOnly(allocations.ToArray()),
            Coc5Selection: null,
            LuckTicketId: null);

        var warnings = new List<string>
        {
            "已从旧版单人 CoC7 格式转换为 CharacterSheetV1 草案；所有衍生属性、当前 HP/SAN 与技能总值已剥离，将由服务端重新校验计算。"
        };
        if (string.Equals(creationMethod, CharacterSheetSchema.CreationMethodCoc5, StringComparison.Ordinal))
        {
            warnings.Add("旧版单人掷骰属性（coc5）不可绕过服务端创角策略；需重新请求服务端五选一掷骰，或调整为合法 480 购点后提交。");
        }

        return CharacterOperationResult<ImportedCharacterDraft>.Success(
            new ImportedCharacterDraft(draft, ImportedFromLegacySp: true, Array.AsReadOnly(warnings.ToArray())));
    }

    private static CharacterValidationError? InspectElementSafety(JsonElement element)
    {
        var stack = new Stack<JsonElement>();
        stack.Push(element);
        var visitedNodes = 0;

        while (stack.Count > 0)
        {
            visitedNodes++;
            if (visitedNodes > 4096)
            {
                return new CharacterValidationError(
                    CharacterValidationErrorCode.PayloadTooLarge,
                    "导入 JSON 节点数量超出限制。");
            }

            var current = stack.Pop();
            if (current.ValueKind == JsonValueKind.Object)
            {
                var seenKeys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in current.EnumerateObject())
                {
                    if (DangerousKeys.Contains(property.Name))
                    {
                        return new CharacterValidationError(
                            CharacterValidationErrorCode.DangerousJsonKey,
                            $"导入 JSON 包含危险键名：{property.Name}。",
                            property.Name);
                    }

                    if (!seenKeys.Add(property.Name))
                    {
                        return new CharacterValidationError(
                            CharacterValidationErrorCode.InvalidJsonPayload,
                            $"导入 JSON 包含重复键名：{property.Name}。",
                            property.Name);
                    }

                    stack.Push(property.Value);
                }
            }
            else if (current.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in current.EnumerateArray())
                {
                    stack.Push(item);
                }
            }
        }

        return null;
    }

    private static bool TryReadAttributes(JsonElement element, out Coc7Attributes? attributes)
    {
        attributes = null;
        if (!TryReadStrictInt32(element, "str", out var str)
            || !TryReadStrictInt32(element, "con", out var con)
            || !TryReadStrictInt32(element, "siz", out var siz)
            || !TryReadStrictInt32(element, "dex", out var dex)
            || !TryReadStrictInt32(element, "app", out var app)
            || !TryReadStrictInt32(element, "int", out var intelligence)
            || !TryReadStrictInt32(element, "pow", out var pow)
            || !TryReadStrictInt32(element, "edu", out var edu))
        {
            return false;
        }

        attributes = new Coc7Attributes(str, con, siz, dex, app, intelligence, pow, edu);
        return true;
    }

    private static bool TryReadStrictInt32(JsonElement obj, string name, out int value)
    {
        value = 0;
        return obj.TryGetProperty(name, out var prop)
               && prop.ValueKind == JsonValueKind.Number
               && prop.TryGetInt32(out value);
    }

    private static bool TryReadRequiredString(JsonElement obj, string name, out string value)
    {
        value = string.Empty;
        if (!obj.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = prop.GetString() ?? string.Empty;
        return true;
    }

    private static bool TryReadStringOrEmpty(JsonElement obj, string name, out string value)
    {
        value = string.Empty;
        if (!obj.TryGetProperty(name, out var prop))
        {
            return true;
        }

        if (prop.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = prop.GetString() ?? string.Empty;
        return true;
    }

    private static bool TryReadStringList(JsonElement obj, string name, out string[]? values)
    {
        values = null;
        if (!obj.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var list = new List<string>();
        foreach (var item in prop.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            list.Add(item.GetString() ?? string.Empty);
        }

        values = list.ToArray();
        return true;
    }

    private static CharacterOperationResult<ImportedCharacterDraft> InvalidField(string field, string message) =>
        CharacterOperationResult<ImportedCharacterDraft>.Failure(
            new CharacterValidationError(
                CharacterValidationErrorCode.InvalidJsonPayload,
                message,
                field));
}
