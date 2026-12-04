namespace Trpg.Multiplayer.Api.Characters;

public interface ICoc7CharacterCreationService
{
    CharacterOperationResult<ValidatedCharacterSheetV1> ValidateAndBuild(
        CharacterCreationContext context,
        CharacterSheetDraftV1 draft,
        Coc7HouseRules? houseRules = null,
        bool importedFromLegacySp = false);
}

/// <summary>
/// Server-authoritative CoC7 character validator and sheet builder.
/// Recomputes every derived stat, skill base, occupation/interest pool, cap, and final value from scratch;
/// never trusts client-computed derived fields or client-supplied ownership.
/// </summary>
public sealed class Coc7CharacterCreationService : ICoc7CharacterCreationService
{
    private readonly Coc7RollTicketService rollTicketService;
    private readonly TimeProvider timeProvider;

    public Coc7CharacterCreationService(
        Coc7RollTicketService rollTicketService,
        TimeProvider? timeProvider = null)
    {
        this.rollTicketService = rollTicketService ?? throw new ArgumentNullException(nameof(rollTicketService));
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    public CharacterOperationResult<ValidatedCharacterSheetV1> ValidateAndBuild(
        CharacterCreationContext context,
        CharacterSheetDraftV1 draft,
        Coc7HouseRules? houseRules = null,
        bool importedFromLegacySp = false)
    {
        if (context is null || context.RoomId == Guid.Empty || context.OwnerPlayerId == Guid.Empty)
        {
            return CharacterOperationResult<ValidatedCharacterSheetV1>.Failure(
                new CharacterValidationError(
                    CharacterValidationErrorCode.InvalidContext,
                    "缺少有效的房间或玩家身份上下文。"));
        }

        var rules = houseRules ?? Coc7HouseRules.Default;
        if (!rules.IsValid())
        {
            return CharacterOperationResult<ValidatedCharacterSheetV1>.Failure(
                new CharacterValidationError(
                    CharacterValidationErrorCode.InvalidHouseRules,
                    "技能上限房规必须在 1 到 99 之间。"));
        }

        if (draft is null)
        {
            return CharacterOperationResult<ValidatedCharacterSheetV1>.Failure(
                new CharacterValidationError(
                    CharacterValidationErrorCode.InvalidDraft,
                    "角色卡草案不能为空。"));
        }

        var envelopeErrors = ValidateEnvelopeAndProfile(draft, out var normalizedProfile);
        if (envelopeErrors.Count > 0)
        {
            return CharacterOperationResult<ValidatedCharacterSheetV1>.Failure(envelopeErrors);
        }

        var creationMethod = draft.CreationMethod;
        if (creationMethod is not (CharacterSheetSchema.CreationMethodPointBuy480 or CharacterSheetSchema.CreationMethodCoc5))
        {
            return CharacterOperationResult<ValidatedCharacterSheetV1>.Failure(
                new CharacterValidationError(
                    CharacterValidationErrorCode.UnsupportedCreationMethod,
                    $"不支持的创角方式：{creationMethod}。",
                    "creationMethod"));
        }

        if (draft.Attributes is null)
        {
            return CharacterOperationResult<ValidatedCharacterSheetV1>.Failure(
                new CharacterValidationError(
                    CharacterValidationErrorCode.InvalidDraft,
                    "缺少八项基础属性。",
                    "attributes"));
        }

        var attributeErrors = ValidateAttributesAndLuck(draft.Attributes, draft.Luck, creationMethod);
        if (attributeErrors.Count > 0)
        {
            return CharacterOperationResult<ValidatedCharacterSheetV1>.Failure(attributeErrors);
        }

        if (creationMethod == CharacterSheetSchema.CreationMethodCoc5)
        {
            if (draft.Coc5Selection is null)
            {
                return CharacterOperationResult<ValidatedCharacterSheetV1>.Failure(
                    new CharacterValidationError(
                        CharacterValidationErrorCode.RollTicketRequired,
                        "天命五选一模式必须提交服务端签发的五选一掷骰票据。",
                        "coc5Selection"));
            }

            if (draft.Coc5Selection.LuckTicketId is not null
                && draft.LuckTicketId is not null
                && draft.Coc5Selection.LuckTicketId != draft.LuckTicketId)
            {
                return CharacterOperationResult<ValidatedCharacterSheetV1>.Failure(
                    new CharacterValidationError(
                        CharacterValidationErrorCode.InvalidDraft,
                        "幸运掷骰票据引用冲突。",
                        "luckTicketId"));
            }

            var effectiveLuckTicketId = draft.Coc5Selection.LuckTicketId ?? draft.LuckTicketId;
            ValidatedCharacterSheetV1? builtSheet = null;
            var ticketResult = rollTicketService.VerifyAndConsumeCoc5(
                context,
                draft.Coc5Selection,
                draft.Attributes,
                draft.Luck,
                effectiveLuckTicketId,
                () =>
                {
                    var buildResult = ValidateOccupationAndBuildSheet(
                        context,
                        normalizedProfile!,
                        draft,
                        rules,
                        coc5TicketId: draft.Coc5Selection.TicketId,
                        coc5CandidateIndex: draft.Coc5Selection.CandidateIndex,
                        luckTicketId: effectiveLuckTicketId,
                        importedFromLegacySp: importedFromLegacySp);
                    if (!buildResult.IsSuccess)
                    {
                        return CharacterOperationResult<bool>.Failure(buildResult.Errors);
                    }

                    builtSheet = buildResult.Value;
                    return CharacterOperationResult<bool>.Success(true);
                });

            return ticketResult.IsSuccess && builtSheet is not null
                ? CharacterOperationResult<ValidatedCharacterSheetV1>.Success(builtSheet)
                : CharacterOperationResult<ValidatedCharacterSheetV1>.Failure(ticketResult.Errors);
        }

        // pointbuy480 path
        if (draft.Coc5Selection is not null)
        {
            return CharacterOperationResult<ValidatedCharacterSheetV1>.Failure(
                new CharacterValidationError(
                    CharacterValidationErrorCode.UnexpectedRollTicket,
                    "480 购点模式不接受天命五选一属性票据。",
                    "coc5Selection"));
        }

        if (draft.LuckTicketId is not null)
        {
            ValidatedCharacterSheetV1? builtSheet = null;
            var luckResult = rollTicketService.VerifyAndConsumeLuck(
                context,
                draft.LuckTicketId.Value,
                draft.Luck,
                () =>
                {
                    var buildResult = ValidateOccupationAndBuildSheet(
                        context,
                        normalizedProfile!,
                        draft,
                        rules,
                        coc5TicketId: null,
                        coc5CandidateIndex: null,
                        luckTicketId: draft.LuckTicketId,
                        importedFromLegacySp: importedFromLegacySp);
                    if (!buildResult.IsSuccess)
                    {
                        return CharacterOperationResult<bool>.Failure(buildResult.Errors);
                    }

                    builtSheet = buildResult.Value;
                    return CharacterOperationResult<bool>.Success(true);
                });

            return luckResult.IsSuccess && builtSheet is not null
                ? CharacterOperationResult<ValidatedCharacterSheetV1>.Success(builtSheet)
                : CharacterOperationResult<ValidatedCharacterSheetV1>.Failure(luckResult.Errors);
        }

        if (rules.RequireServerLuckRollForPointBuy)
        {
            return CharacterOperationResult<ValidatedCharacterSheetV1>.Failure(
                new CharacterValidationError(
                    CharacterValidationErrorCode.LuckTicketRequired,
                    "当前房间策略要求 480 购点模式的幸运值必须由服务端掷骰生成。",
                    "luckTicketId"));
        }

        return ValidateOccupationAndBuildSheet(
            context,
            normalizedProfile!,
            draft,
            rules,
            coc5TicketId: null,
            coc5CandidateIndex: null,
            luckTicketId: null,
            importedFromLegacySp: importedFromLegacySp);
    }

    internal ValidatedCharacterSheetV1? RebuildCheckpointSheet(CharacterCreationContext context, CharacterSheetDraftV1 draft)
    {
        // The checkpoint already records the server-validated roll outcomes. Live roll tickets are transient.
        if (ValidateEnvelopeAndProfile(draft, out var profile).Count > 0
            || ValidateAttributesAndLuck(draft.Attributes, draft.Luck, draft.CreationMethod).Count > 0)
        {
            return null;
        }

        return ValidateOccupationAndBuildSheet(context, profile!, draft, Coc7HouseRules.Default,
            coc5TicketId: null, coc5CandidateIndex: null, luckTicketId: null, importedFromLegacySp: false).Value;
    }

    private ValidatedCharacterSheetV1 BuildValidatedSheet(
        CharacterCreationContext context,
        CharacterProfileDraft normalizedProfile,
        CharacterSheetDraftV1 draft,
        Coc7OccupationDefinition occupation,
        Coc7OccupationFormula formula,
        IReadOnlyList<string> occupationChoices,
        IReadOnlyList<string> occupationSkillIds,
        IReadOnlyList<ComputedCoc7Skill> computedSkills,
        Coc7SkillPointPools pools,
        Guid? coc5TicketId,
        int? coc5CandidateIndex,
        Guid? luckTicketId,
        bool importedFromLegacySp)
    {
        var derived = Coc7Catalog.ComputeInitialDerived(draft.Attributes);
        var provenance = new CharacterCreationProvenance(
            draft.CreationMethod,
            timeProvider.GetUtcNow(),
            coc5TicketId,
            coc5CandidateIndex,
            luckTicketId,
            importedFromLegacySp);

        return new ValidatedCharacterSheetV1(
            context.RoomId,
            context.OwnerPlayerId,
            normalizedProfile,
            draft.CreationMethod,
            draft.Attributes,
            draft.Attributes.Total,
            draft.Luck,
            derived,
            occupation.Id,
            occupation.Name,
            formula.Id,
            formula.Label,
            occupation.CreditMin,
            occupation.CreditMax,
            occupationChoices,
            occupationSkillIds,
            computedSkills,
            pools,
            provenance);
    }

    private CharacterOperationResult<ValidatedCharacterSheetV1> ValidateOccupationAndBuildSheet(
        CharacterCreationContext context,
        CharacterProfileDraft normalizedProfile,
        CharacterSheetDraftV1 draft,
        Coc7HouseRules rules,
        Guid? coc5TicketId,
        int? coc5CandidateIndex,
        Guid? luckTicketId,
        bool importedFromLegacySp)
    {
        if (!Coc7Catalog.TryGetOccupation(draft.OccupationId, out var occupation) || occupation is null)
        {
            return CharacterOperationResult<ValidatedCharacterSheetV1>.Failure(
                new CharacterValidationError(
                    CharacterValidationErrorCode.UnknownOccupation,
                    $"未知职业模板：{draft.OccupationId}。",
                    "occupationId"));
        }

        if (!Coc7Catalog.TryGetFormula(occupation, draft.OccupationFormulaId, out var formula) || formula is null)
        {
            return CharacterOperationResult<ValidatedCharacterSheetV1>.Failure(
                new CharacterValidationError(
                    CharacterValidationErrorCode.UnknownOccupationFormula,
                    $"职业“{occupation.Name}”不支持公式：{draft.OccupationFormulaId}。",
                    "occupationFormulaId"));
        }

        var choiceErrors = ValidateOccupationChoices(occupation, draft.OccupationChoices, out var normalizedChoices, out var occupationSkillIds);
        if (choiceErrors.Count > 0)
        {
            return CharacterOperationResult<ValidatedCharacterSheetV1>.Failure(choiceErrors);
        }

        var skillResult = ValidateAndComputeSkills(
            draft.Attributes,
            occupation,
            formula,
            occupationSkillIds,
            draft.Allocations,
            rules);
        if (!skillResult.IsSuccess)
        {
            return CharacterOperationResult<ValidatedCharacterSheetV1>.Failure(skillResult.Errors);
        }

        var computedResult = skillResult.Value!;
        var sheet = BuildValidatedSheet(
            context,
            normalizedProfile,
            draft,
            occupation,
            formula,
            normalizedChoices,
            occupationSkillIds,
            computedResult.Skills,
            computedResult.Pools,
            coc5TicketId,
            coc5CandidateIndex,
            luckTicketId,
            importedFromLegacySp);
        return CharacterOperationResult<ValidatedCharacterSheetV1>.Success(sheet);
    }

    private static List<CharacterValidationError> ValidateEnvelopeAndProfile(
        CharacterSheetDraftV1 draft,
        out CharacterProfileDraft? normalizedProfile)
    {
        normalizedProfile = null;
        var errors = new List<CharacterValidationError>();

        if (draft.SchemaVersion != CharacterSheetSchema.CurrentVersion)
        {
            errors.Add(new CharacterValidationError(
                CharacterValidationErrorCode.UnsupportedSchemaVersion,
                $"不支持的角色卡 schemaVersion：{draft.SchemaVersion}，当前仅支持 {CharacterSheetSchema.CurrentVersion}。",
                "schemaVersion"));
        }

        if (!string.Equals(draft.System, CharacterSheetSchema.Coc7System, StringComparison.Ordinal))
        {
            errors.Add(new CharacterValidationError(
                CharacterValidationErrorCode.UnsupportedSystem,
                $"不支持的规则系统：{draft.System}，当前仅支持 {CharacterSheetSchema.Coc7System}。",
                "system"));
        }

        if (draft.Profile is null)
        {
            errors.Add(new CharacterValidationError(
                CharacterValidationErrorCode.InvalidDraft,
                "缺少角色档案信息。",
                "profile"));
            return errors;
        }

        var rawName = draft.Profile.Name ?? string.Empty;
        var trimmedName = rawName.Trim();
        if (trimmedName.Length == 0
            || trimmedName.Length > CharacterSheetSchema.MaxNameLength
            || ContainsDisallowedControlChars(trimmedName, allowNewlines: false))
        {
            errors.Add(new CharacterValidationError(
                CharacterValidationErrorCode.InvalidProfileName,
                $"角色姓名不能为空且长度不得超过 {CharacterSheetSchema.MaxNameLength} 个字符。",
                "profile.name"));
        }

        if (draft.Profile.Age is < Coc7Catalog.AgeMin or > Coc7Catalog.AgeMax)
        {
            errors.Add(new CharacterValidationError(
                CharacterValidationErrorCode.InvalidProfileAge,
                $"年龄必须是 {Coc7Catalog.AgeMin} 到 {Coc7Catalog.AgeMax} 之间的整数。",
                "profile.age"));
        }

        var background = draft.Profile.Background ?? string.Empty;
        if (background.Length > CharacterSheetSchema.MaxBackgroundLength
            || ContainsDisallowedControlChars(background, allowNewlines: true))
        {
            errors.Add(new CharacterValidationError(
                CharacterValidationErrorCode.InvalidProfileBackground,
                $"背景描述长度不得超过 {CharacterSheetSchema.MaxBackgroundLength} 个字符且不得包含非法控制字符。",
                "profile.background"));
        }

        if (errors.Count == 0)
        {
            normalizedProfile = new CharacterProfileDraft(trimmedName, draft.Profile.Age, background);
        }

        return errors;
    }

    private static List<CharacterValidationError> ValidateAttributesAndLuck(
        Coc7Attributes attributes,
        int luck,
        string creationMethod)
    {
        var errors = new List<CharacterValidationError>();
        var total = 0L;

        foreach (var definition in Coc7Catalog.Attributes)
        {
            var value = attributes.Get(definition.Key);
            if (value < definition.MinValue || value > definition.MaxValue)
            {
                errors.Add(new CharacterValidationError(
                    CharacterValidationErrorCode.InvalidAttributeRange,
                    $"{definition.Label} 必须在 {definition.MinValue} 到 {definition.MaxValue} 之间。",
                    $"attributes.{definition.Id}"));
            }
            else if (creationMethod == CharacterSheetSchema.CreationMethodPointBuy480
                     && value % Coc7Catalog.PointBuyStep != 0)
            {
                errors.Add(new CharacterValidationError(
                    CharacterValidationErrorCode.InvalidAttributeStep,
                    $"480 购点的 {definition.Label} 必须是 {Coc7Catalog.PointBuyStep} 的倍数。",
                    $"attributes.{definition.Id}"));
            }

            total += value;
        }

        if (creationMethod == CharacterSheetSchema.CreationMethodPointBuy480
            && total != Coc7Catalog.PointBuyTotal)
        {
            errors.Add(new CharacterValidationError(
                CharacterValidationErrorCode.InvalidPointBuyTotal,
                $"480 购点要求八项属性合计恰好为 {Coc7Catalog.PointBuyTotal}（不含幸运），当前为 {total}。",
                "attributes"));
        }

        if (luck < Coc7Catalog.LuckMin
            || luck > Coc7Catalog.LuckMax
            || luck % Coc7Catalog.LuckStep != 0)
        {
            errors.Add(new CharacterValidationError(
                CharacterValidationErrorCode.InvalidLuck,
                $"幸运 LUCK 必须是 {Coc7Catalog.LuckMin}～{Coc7Catalog.LuckMax} 之间 {Coc7Catalog.LuckStep} 的倍数。",
                "luck"));
        }

        return errors;
    }

    private static List<CharacterValidationError> ValidateOccupationChoices(
        Coc7OccupationDefinition occupation,
        IReadOnlyList<string>? rawChoices,
        out IReadOnlyList<string> normalizedChoices,
        out IReadOnlyList<string> occupationSkillIds)
    {
        normalizedChoices = Array.Empty<string>();
        occupationSkillIds = Array.Empty<string>();
        var errors = new List<CharacterValidationError>();
        var choices = rawChoices ?? Array.Empty<string>();
        var expectedCount = occupation.ChoiceGroups.Sum(group => group.Choose) + occupation.FreeSkills;

        if (choices.Count != expectedCount)
        {
            errors.Add(new CharacterValidationError(
                CharacterValidationErrorCode.InvalidOccupationChoiceCount,
                $"职业“{occupation.Name}”需要选择 {expectedCount} 项职业技能，当前提供了 {choices.Count} 项。",
                "occupationChoices"));
            return errors;
        }

        var usedSkills = new HashSet<string>(occupation.FixedSkills, StringComparer.Ordinal);
        var orderedChoices = new List<string>(expectedCount);
        var cursor = 0;

        for (var groupIndex = 0; groupIndex < occupation.ChoiceGroups.Count; groupIndex++)
        {
            var group = occupation.ChoiceGroups[groupIndex];
            var allowedGroupSkills = new HashSet<string>(group.Skills, StringComparer.Ordinal);
            for (var slot = 0; slot < group.Choose; slot++)
            {
                var skillId = choices[cursor];
                var field = $"occupationChoices[{cursor}]";
                cursor++;

                if (!Coc7Catalog.TryGetSkill(skillId, out var skillDef) || skillDef is null)
                {
                    errors.Add(new CharacterValidationError(
                        CharacterValidationErrorCode.UnknownSkill,
                        $"未知职业技能：{skillId}。",
                        field));
                    continue;
                }

                if (skillDef.Locked)
                {
                    errors.Add(new CharacterValidationError(
                        CharacterValidationErrorCode.LockedSkillNotAllowed,
                        "克苏鲁神话不可作为职业自选技能。",
                        field));
                    continue;
                }

                if (!allowedGroupSkills.Contains(skillId))
                {
                    errors.Add(new CharacterValidationError(
                        CharacterValidationErrorCode.InvalidOccupationChoiceGroupMember,
                        $"技能“{skillDef.Name}”不属于第 {groupIndex + 1} 组可选职业技能（{group.Label}）。",
                        field));
                    continue;
                }

                if (!usedSkills.Add(skillId))
                {
                    errors.Add(new CharacterValidationError(
                        CharacterValidationErrorCode.DuplicateOccupationSkill,
                        $"职业技能“{skillDef.Name}”与固定技能或其他已选技能重复。",
                        field));
                    continue;
                }

                orderedChoices.Add(skillId);
            }
        }

        for (var freeSlot = 0; freeSlot < occupation.FreeSkills; freeSlot++)
        {
            var skillId = choices[cursor];
            var field = $"occupationChoices[{cursor}]";
            cursor++;

            if (!Coc7Catalog.TryGetSkill(skillId, out var skillDef) || skillDef is null)
            {
                errors.Add(new CharacterValidationError(
                    CharacterValidationErrorCode.UnknownSkill,
                    $"未知职业技能：{skillId}。",
                    field));
                continue;
            }

            if (skillDef.Locked)
            {
                errors.Add(new CharacterValidationError(
                    CharacterValidationErrorCode.LockedSkillNotAllowed,
                    "克苏鲁神话已锁定，不可选作自由职业技能。",
                    field));
                continue;
            }

            if (string.Equals(skillId, Coc7Catalog.CreditRatingSkillId, StringComparison.Ordinal))
            {
                errors.Add(new CharacterValidationError(
                    CharacterValidationErrorCode.CreditRatingNotFreeChoice,
                    "信用评级已自动列为职业技能，不可再占用自由职业技能槽位。",
                    field));
                continue;
            }

            if (!usedSkills.Add(skillId))
            {
                errors.Add(new CharacterValidationError(
                    CharacterValidationErrorCode.DuplicateOccupationSkill,
                    $"自由职业技能“{skillDef.Name}”与固定技能或其他已选技能重复。",
                    field));
                continue;
            }

            orderedChoices.Add(skillId);
        }

        if (errors.Count == 0)
        {
            normalizedChoices = Array.AsReadOnly(orderedChoices.ToArray());
            var allOccupationSkills = new List<string>(occupation.FixedSkills.Count + orderedChoices.Count + 1);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in occupation.FixedSkills.Concat(orderedChoices).Append(Coc7Catalog.CreditRatingSkillId))
            {
                if (seen.Add(id))
                {
                    allOccupationSkills.Add(id);
                }
            }

            occupationSkillIds = Array.AsReadOnly(allOccupationSkills.ToArray());
        }

        return errors;
    }

    private static CharacterOperationResult<ComputedSkillsResult> ValidateAndComputeSkills(
        Coc7Attributes attributes,
        Coc7OccupationDefinition occupation,
        Coc7OccupationFormula formula,
        IReadOnlyList<string> occupationSkillIds,
        IReadOnlyList<SkillAllocationDraft>? allocations,
        Coc7HouseRules rules)
    {
        var errors = new List<CharacterValidationError>();
        if (allocations is null)
        {
            errors.Add(new CharacterValidationError(
                CharacterValidationErrorCode.InvalidDraft,
                "缺少技能点分配列表。",
                "allocations"));
            return CharacterOperationResult<ComputedSkillsResult>.Failure(errors);
        }

        var allocationBySkill = new Dictionary<string, SkillAllocationDraft>(StringComparer.Ordinal);
        for (var index = 0; index < allocations.Count; index++)
        {
            var entry = allocations[index];
            var field = $"allocations[{index}]";
            if (entry is null || string.IsNullOrWhiteSpace(entry.SkillId))
            {
                errors.Add(new CharacterValidationError(
                    CharacterValidationErrorCode.UnknownSkill,
                    "技能分配条目缺少有效的 skillId。",
                    field));
                continue;
            }

            if (!Coc7Catalog.TryGetSkill(entry.SkillId, out _))
            {
                errors.Add(new CharacterValidationError(
                    CharacterValidationErrorCode.UnknownSkill,
                    $"未知技能：{entry.SkillId}。",
                    field));
                continue;
            }

            if (!allocationBySkill.TryAdd(entry.SkillId, entry))
            {
                errors.Add(new CharacterValidationError(
                    CharacterValidationErrorCode.DuplicateSkillAllocation,
                    $"技能 {entry.SkillId} 在分配列表中重复出现。",
                    field));
                continue;
            }

            if (entry.OccupationPoints is < 0 or > 99 || entry.InterestPoints is < 0 or > 99)
            {
                errors.Add(new CharacterValidationError(
                    CharacterValidationErrorCode.InvalidSkillPointAmount,
                    $"技能 {entry.SkillId} 的投入点数必须为 0 到 99 之间的非负整数。",
                    field));
            }
        }

        if (errors.Count > 0)
        {
            return CharacterOperationResult<ComputedSkillsResult>.Failure(errors);
        }

        var occupationSkillSet = new HashSet<string>(occupationSkillIds, StringComparer.Ordinal);
        var occupationTotal = Coc7Catalog.CalculateOccupationPoints(formula, attributes);
        var interestTotal = Coc7Catalog.CalculateInterestPoints(attributes);
        var occupationSpent = 0;
        var interestSpent = 0;
        var computed = new List<ComputedCoc7Skill>(Coc7Catalog.Skills.Count);

        foreach (var definition in Coc7Catalog.Skills)
        {
            allocationBySkill.TryGetValue(definition.Id, out var allocation);
            var op = allocation?.OccupationPoints ?? 0;
            var ip = allocation?.InterestPoints ?? 0;
            var baseValue = Coc7Catalog.GetSkillBase(definition, attributes);
            var isOccupation = occupationSkillSet.Contains(definition.Id);

            if (definition.Locked && (op > 0 || ip > 0))
            {
                errors.Add(new CharacterValidationError(
                    CharacterValidationErrorCode.LockedSkillAllocation,
                    "克苏鲁神话在普通创角阶段已锁定，不能投入技能点。",
                    $"allocations.{definition.Id}"));
                continue;
            }

            if (!isOccupation && op > 0)
            {
                errors.Add(new CharacterValidationError(
                    CharacterValidationErrorCode.OccupationPointsOnNonOccupationSkill,
                    $"{definition.Name} 不是当前职业技能，不能投入职业技能点。",
                    $"allocations.{definition.Id}"));
                continue;
            }

            var cap = Math.Max(baseValue, isOccupation ? rules.OccupationSkillCap : rules.NonOccupationSkillCap);
            var finalValue = checked(baseValue + op + ip);
            if (finalValue > cap)
            {
                errors.Add(new CharacterValidationError(
                    CharacterValidationErrorCode.SkillExceedsCap,
                    $"{definition.Name} 最终值 {finalValue} 超过上限 {cap}。",
                    $"allocations.{definition.Id}"));
                continue;
            }

            occupationSpent = checked(occupationSpent + op);
            interestSpent = checked(interestSpent + ip);
            computed.Add(new ComputedCoc7Skill(
                definition.Id,
                definition.Name,
                definition.Category,
                baseValue,
                op,
                ip,
                finalValue,
                finalValue / 2,
                finalValue / 5,
                cap,
                isOccupation,
                definition.Locked));
        }

        if (errors.Count > 0)
        {
            return CharacterOperationResult<ComputedSkillsResult>.Failure(errors);
        }

        if (occupationSpent != occupationTotal)
        {
            errors.Add(new CharacterValidationError(
                CharacterValidationErrorCode.OccupationBudgetMismatch,
                $"职业技能点必须恰好分配完：已使用 {occupationSpent} / {occupationTotal}。",
                "allocations"));
        }

        if (interestSpent != interestTotal)
        {
            errors.Add(new CharacterValidationError(
                CharacterValidationErrorCode.InterestBudgetMismatch,
                $"个人兴趣点必须恰好分配完：已使用 {interestSpent} / {interestTotal}。",
                "allocations"));
        }

        var creditValue = computed.Single(skill => string.Equals(skill.SkillId, Coc7Catalog.CreditRatingSkillId, StringComparison.Ordinal)).FinalValue;
        if (creditValue < occupation.CreditMin || creditValue > occupation.CreditMax)
        {
            errors.Add(new CharacterValidationError(
                CharacterValidationErrorCode.CreditRatingOutOfRange,
                $"信用评级必须处于 {occupation.CreditMin}～{occupation.CreditMax}，当前为 {creditValue}。",
                "allocations.credit_rating"));
        }

        if (errors.Count > 0)
        {
            return CharacterOperationResult<ComputedSkillsResult>.Failure(errors);
        }

        var pools = new Coc7SkillPointPools(
            occupationTotal,
            occupationSpent,
            interestTotal,
            interestSpent,
            rules.OccupationSkillCap,
            rules.NonOccupationSkillCap);

        return CharacterOperationResult<ComputedSkillsResult>.Success(
            new ComputedSkillsResult(Array.AsReadOnly(computed.ToArray()), pools));
    }

    private sealed record ComputedSkillsResult(
        IReadOnlyList<ComputedCoc7Skill> Skills,
        Coc7SkillPointPools Pools);

    private static bool ContainsDisallowedControlChars(string value, bool allowNewlines)
    {
        foreach (var ch in value)
        {
            if (ch == '\u007F')
            {
                return true;
            }

            if (char.IsControl(ch))
            {
                if (allowNewlines && ch is '\r' or '\n' or '\t')
                {
                    continue;
                }

                return true;
            }
        }

        return false;
    }
}
