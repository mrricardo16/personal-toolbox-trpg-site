using Trpg.Multiplayer.Api.Characters;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Characters;

public sealed class Coc7CharacterValidationTests
{
    private static readonly CharacterCreationContext DefaultContext = new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"),
        Guid.Parse("22222222-2222-2222-2222-222222222222"));

    // Standard SP 480 point-buy sample: 50+50+60+50+50+70+70+80 = 480 (luck excluded)
    private static readonly Coc7Attributes SamplePointBuy480 = new(
        Str: 50,
        Con: 50,
        Siz: 60,
        Dex: 50,
        App: 50,
        Int: 70,
        Pow: 70,
        Edu: 80);

    private static Coc7CharacterCreationService CreateService(DateTimeOffset? now = null)
    {
        var timeProvider = new FixedTestTimeProvider(now ?? new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero));
        var tickets = new Coc7RollTicketService(new SequenceDiceRoller(), timeProvider);
        return new Coc7CharacterCreationService(tickets, timeProvider);
    }

    [Fact]
    public void PointBuy480_ValidDraft_ComputesDerivedPoolsAndAll52Skills()
    {
        var service = CreateService();
        // private_investigator + edu2dex2: EDU(80)*2 + DEX(50)*2 = 260 occupation pts; INT(70)*2 = 140 interest pts
        var draft = BuildValidPrivateInvestigatorPointBuyDraft();

        var result = service.ValidateAndBuild(DefaultContext, draft);

        Assert.True(result.IsSuccess);
        var sheet = result.Value!;
        Assert.Equal(1, sheet.SchemaVersion);
        Assert.Equal("coc7", sheet.System);
        Assert.Equal(DefaultContext.RoomId, sheet.RoomId);
        Assert.Equal(DefaultContext.OwnerPlayerId, sheet.OwnerPlayerId);
        Assert.Equal("沈默", sheet.Profile.Name);
        Assert.Equal(28, sheet.Profile.Age);
        Assert.Equal(480, sheet.AttributeTotal);
        Assert.Equal(55, sheet.Luck);
        Assert.Equal(11, sheet.Derived.MaxHp); // floor((50+60)/10)
        Assert.Equal(11, sheet.Derived.InitialHp);
        Assert.Equal(70, sheet.Derived.InitialSan);
        Assert.Equal(99, sheet.Derived.MaxSan);
        Assert.Equal(52, sheet.Skills.Count);
        Assert.Equal(260, sheet.SkillPointPools.OccupationTotal);
        Assert.Equal(260, sheet.SkillPointPools.OccupationSpent);
        Assert.Equal(140, sheet.SkillPointPools.InterestTotal);
        Assert.Equal(140, sheet.SkillPointPools.InterestSpent);
        Assert.Equal(80, sheet.SkillPointPools.OccupationCap);
        Assert.Equal(60, sheet.SkillPointPools.NonOccupationCap);

        var spotHidden = sheet.Skills.Single(s => s.SkillId == "spot_hidden");
        Assert.Equal(25, spotHidden.BaseValue);
        Assert.Equal(55, spotHidden.OccupationPoints);
        Assert.Equal(80, spotHidden.FinalValue);
        Assert.Equal(40, spotHidden.HardTarget);
        Assert.Equal(16, spotHidden.ExtremeTarget);
        Assert.True(spotHidden.IsOccupationSkill);

        var dodge = sheet.Skills.Single(s => s.SkillId == "dodge");
        Assert.Equal(25, dodge.BaseValue);
        Assert.Equal(35, dodge.InterestPoints);
        Assert.Equal(60, dodge.FinalValue);

        var mythos = sheet.Skills.Single(s => s.SkillId == "cthulhu_mythos");
        Assert.Equal(0, mythos.FinalValue);
        Assert.True(mythos.Locked);
    }

    [Theory]
    [InlineData(45, 50, 60, 50, 50, 70, 70, 80, CharacterValidationErrorCode.InvalidPointBuyTotal)]
    [InlineData(55, 50, 60, 50, 50, 70, 70, 80, CharacterValidationErrorCode.InvalidPointBuyTotal)]
    [InlineData(52, 48, 60, 50, 50, 70, 70, 80, CharacterValidationErrorCode.InvalidAttributeStep)]
    [InlineData(10, 90, 60, 50, 50, 70, 70, 80, CharacterValidationErrorCode.InvalidAttributeRange)]
    [InlineData(50, 50, 35, 75, 50, 70, 70, 80, CharacterValidationErrorCode.InvalidAttributeRange)]
    [InlineData(50, 50, 60, 50, 50, 35, 95, 90, CharacterValidationErrorCode.InvalidAttributeRange)]
    public void PointBuy480_InvalidAttributes_Rejected(
        int str, int con, int siz, int dex, int app, int intelligence, int pow, int edu,
        CharacterValidationErrorCode expectedError)
    {
        var service = CreateService();
        var draft = BuildValidPrivateInvestigatorPointBuyDraft() with
        {
            Attributes = new Coc7Attributes(str, con, siz, dex, app, intelligence, pow, edu)
        };

        var result = service.ValidateAndBuild(DefaultContext, draft);

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, e => e.Code == expectedError);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(95)]
    [InlineData(53)]
    public void Luck_OutOfBoundsOrNonMultipleOf5_Rejected(int badLuck)
    {
        var service = CreateService();
        var draft = BuildValidPrivateInvestigatorPointBuyDraft() with { Luck = badLuck };

        var result = service.ValidateAndBuild(DefaultContext, draft);

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, e => e.Code == CharacterValidationErrorCode.InvalidLuck);
    }

    [Fact]
    public void BaseAboveCap_PreservedWhenZeroAllocated_RejectedWhenIncreased()
    {
        var service = CreateService();
        // edu = 90 -> own_language base = 90 > default occupationCap(80) and nonOccupationCap(60)
        // 480 total: 40+50+60+50+50+70+70+90 = 480
        var highEduAttrs = new Coc7Attributes(Str: 40, Con: 50, Siz: 60, Dex: 50, App: 50, Int: 70, Pow: 70, Edu: 90);
        // private_investigator edu2dex2 = 90*2 + 50*2 = 280; interest = 140
        var allocations = new SkillAllocationDraft[]
        {
            new("credit_rating", 25, 0),
            new("art_photography", 55, 0),
            new("disguise", 50, 0),
            new("law", 50, 0),
            new("library_use", 50, 0),
            new("spot_hidden", 50, 0),
            // Interest = 140
            new("dodge", 0, 35),
            new("listen", 0, 40),
            new("first_aid", 0, 30),
            new("stealth", 0, 35)
        };

        var validDraft = BuildValidPrivateInvestigatorPointBuyDraft() with
        {
            Attributes = highEduAttrs,
            Allocations = allocations
        };

        var ok = service.ValidateAndBuild(DefaultContext, validDraft);
        Assert.True(ok.IsSuccess);
        var ownLang = ok.Value!.Skills.Single(s => s.SkillId == "own_language");
        Assert.Equal(90, ownLang.BaseValue);
        Assert.Equal(90, ownLang.FinalValue);
        Assert.Equal(90, ownLang.EffectiveCap);

        // Adding even 1 interest point to own_language (90 + 1 = 91 > effectiveCap 90) must fail
        var overCapDraft = validDraft with
        {
            Allocations = allocations
                .Select(a => a.SkillId == "stealth" ? a with { InterestPoints = 34 } : a)
                .Append(new SkillAllocationDraft("own_language", 0, 1))
                .ToArray()
        };

        var failed = service.ValidateAndBuild(DefaultContext, overCapDraft);
        Assert.False(failed.IsSuccess);
        Assert.Contains(failed.Errors, e => e.Code == CharacterValidationErrorCode.SkillExceedsCap);
    }

    [Fact]
    public void LockedMythosAndCreditBoundsAndCaps_EnforcedStrictly()
    {
        var service = CreateService();
        var baseDraft = BuildValidPrivateInvestigatorPointBuyDraft();

        // 1. Allocating interest points into locked cthulhu_mythos -> rejected
        var mythosDraft = baseDraft with
        {
            Allocations = baseDraft.Allocations
                .Select(a => a.SkillId == "stealth" ? a with { InterestPoints = a.InterestPoints - 5 } : a)
                .Append(new SkillAllocationDraft("cthulhu_mythos", 0, 5))
                .ToArray()
        };
        var mythosResult = service.ValidateAndBuild(DefaultContext, mythosDraft);
        Assert.False(mythosResult.IsSuccess);
        Assert.Contains(mythosResult.Errors, e => e.Code == CharacterValidationErrorCode.LockedSkillAllocation);

        // 2. Picking cthulhu_mythos as free choice -> rejected
        var mythosChoiceDraft = baseDraft with
        {
            OccupationChoices = ["persuade", "cthulhu_mythos"]
        };
        var mythosChoiceResult = service.ValidateAndBuild(DefaultContext, mythosChoiceDraft);
        Assert.False(mythosChoiceResult.IsSuccess);
        Assert.Contains(mythosChoiceResult.Errors, e => e.Code == CharacterValidationErrorCode.LockedSkillNotAllowed);

        // 3. Picking credit_rating as free choice -> rejected
        var creditChoiceDraft = baseDraft with
        {
            OccupationChoices = ["persuade", "credit_rating"]
        };
        var creditChoiceResult = service.ValidateAndBuild(DefaultContext, creditChoiceDraft);
        Assert.False(creditChoiceResult.IsSuccess);
        Assert.Contains(creditChoiceResult.Errors, e => e.Code == CharacterValidationErrorCode.CreditRatingNotFreeChoice);

        // 4. Credit rating below occupation min (private_investigator requires 9..30) -> rejected
        var lowCreditDraft = baseDraft with
        {
            Allocations = baseDraft.Allocations
                .Select(a => a.SkillId switch
                {
                    "credit_rating" => new SkillAllocationDraft("credit_rating", 8, 0),
                    "law" => new SkillAllocationDraft("law", a.OccupationPoints + 12, 0),
                    _ => a
                })
                .ToArray()
        };
        var lowCreditResult = service.ValidateAndBuild(DefaultContext, lowCreditDraft);
        Assert.False(lowCreditResult.IsSuccess);
        Assert.Contains(lowCreditResult.Errors, e => e.Code == CharacterValidationErrorCode.CreditRatingOutOfRange);

        // 5. Occupation points on a non-occupation skill -> rejected
        var nonOccDraft = baseDraft with
        {
            Allocations = baseDraft.Allocations
                .Select(a => a.SkillId == "law" ? a with { OccupationPoints = a.OccupationPoints - 10 } : a)
                .Append(new SkillAllocationDraft("swim", 10, 0))
                .ToArray()
        };
        var nonOccResult = service.ValidateAndBuild(DefaultContext, nonOccDraft);
        Assert.False(nonOccResult.IsSuccess);
        Assert.Contains(nonOccResult.Errors, e => e.Code == CharacterValidationErrorCode.OccupationPointsOnNonOccupationSkill);

        // 6. Non-occupation skill exceeding 60 cap (stealth base 20 + 41 = 61) -> rejected
        var overNonOccCapDraft = baseDraft with
        {
            Allocations = baseDraft.Allocations
                .Select(a => a.SkillId switch
                {
                    "stealth" => new SkillAllocationDraft("stealth", 0, 41),
                    "dodge" => new SkillAllocationDraft("dodge", 0, 29),
                    _ => a
                })
                .ToArray()
        };
        var overNonOccResult = service.ValidateAndBuild(DefaultContext, overNonOccCapDraft);
        Assert.False(overNonOccResult.IsSuccess);
        Assert.Contains(overNonOccResult.Errors, e => e.Code == CharacterValidationErrorCode.SkillExceedsCap);
    }

    [Fact]
    public void SoldierChoiceGroups_ValidatesMembershipOrderAndDuplicates()
    {
        var service = CreateService();
        // Soldier choice groups: [0] choose 1 from [climb, swim]; [1] choose 2 from [first_aid, mechanical_repair, other_language]
        var soldierBase = BuildValidPrivateInvestigatorPointBuyDraft() with
        {
            OccupationId = "soldier",
            OccupationFormulaId = "edu2str2", // 80*2 + 50*2 = 260
            OccupationChoices = ["climb", "first_aid", "mechanical_repair"],
            Allocations =
            [
                new("credit_rating", 20, 0),
                new("dodge", 55, 0),
                new("fighting_brawl", 55, 0),
                new("firearms_rifle", 55, 0),
                new("stealth", 45, 0),
                new("climb", 30, 0),
                // Interest = 140
                new("spot_hidden", 0, 35),
                new("listen", 0, 40),
                new("psychology", 0, 40),
                new("navigate", 0, 25)
            ]
        };

        Assert.True(service.ValidateAndBuild(DefaultContext, soldierBase).IsSuccess);

        // Wrong group order (first_aid placed in group 0 which only allows climb/swim)
        var wrongGroup = soldierBase with { OccupationChoices = ["first_aid", "climb", "mechanical_repair"] };
        var wrongGroupResult = service.ValidateAndBuild(DefaultContext, wrongGroup);
        Assert.False(wrongGroupResult.IsSuccess);
        Assert.Contains(wrongGroupResult.Errors, e => e.Code == CharacterValidationErrorCode.InvalidOccupationChoiceGroupMember);

        // Duplicate choice inside group 1
        var dupChoice = soldierBase with { OccupationChoices = ["climb", "first_aid", "first_aid"] };
        var dupResult = service.ValidateAndBuild(DefaultContext, dupChoice);
        Assert.False(dupResult.IsSuccess);
        Assert.Contains(dupResult.Errors, e => e.Code == CharacterValidationErrorCode.DuplicateOccupationSkill);

        // Wrong choice count
        var shortChoice = soldierBase with { OccupationChoices = ["climb", "first_aid"] };
        var shortResult = service.ValidateAndBuild(DefaultContext, shortChoice);
        Assert.False(shortResult.IsSuccess);
        Assert.Contains(shortResult.Errors, e => e.Code == CharacterValidationErrorCode.InvalidOccupationChoiceCount);
    }

    [Fact]
    public void DuplicateUnknownNegativeOverflowAndBudgetMismatches_Rejected()
    {
        var service = CreateService();
        var baseDraft = BuildValidPrivateInvestigatorPointBuyDraft();

        // Duplicate skill in allocations
        var dupAlloc = baseDraft with
        {
            Allocations = baseDraft.Allocations.Append(new SkillAllocationDraft("law", 0, 0)).ToArray()
        };
        Assert.Contains(
            service.ValidateAndBuild(DefaultContext, dupAlloc).Errors,
            e => e.Code == CharacterValidationErrorCode.DuplicateSkillAllocation);

        // Unknown skill in allocations
        var unknownAlloc = baseDraft with
        {
            Allocations = baseDraft.Allocations.Append(new SkillAllocationDraft("teleportation", 0, 0)).ToArray()
        };
        Assert.Contains(
            service.ValidateAndBuild(DefaultContext, unknownAlloc).Errors,
            e => e.Code == CharacterValidationErrorCode.UnknownSkill);

        // Negative points
        var negativeAlloc = baseDraft with
        {
            Allocations = baseDraft.Allocations.Append(new SkillAllocationDraft("jump", 0, -5)).ToArray()
        };
        Assert.Contains(
            service.ValidateAndBuild(DefaultContext, negativeAlloc).Errors,
            e => e.Code == CharacterValidationErrorCode.InvalidSkillPointAmount);

        // Overflow points
        var overflowAlloc = baseDraft with
        {
            Allocations = baseDraft.Allocations.Append(new SkillAllocationDraft("jump", 0, int.MaxValue)).ToArray()
        };
        Assert.Contains(
            service.ValidateAndBuild(DefaultContext, overflowAlloc).Errors,
            e => e.Code == CharacterValidationErrorCode.InvalidSkillPointAmount);

        // Unspent occupation budget
        var unspentOcc = baseDraft with
        {
            Allocations = baseDraft.Allocations
                .Select(a => a.SkillId == "law" ? a with { OccupationPoints = a.OccupationPoints - 5 } : a)
                .ToArray()
        };
        Assert.Contains(
            service.ValidateAndBuild(DefaultContext, unspentOcc).Errors,
            e => e.Code == CharacterValidationErrorCode.OccupationBudgetMismatch);

        // Unspent interest budget
        var unspentInt = baseDraft with
        {
            Allocations = baseDraft.Allocations
                .Select(a => a.SkillId == "dodge" ? a with { InterestPoints = a.InterestPoints - 5 } : a)
                .ToArray()
        };
        Assert.Contains(
            service.ValidateAndBuild(DefaultContext, unspentInt).Errors,
            e => e.Code == CharacterValidationErrorCode.InterestBudgetMismatch);
    }

    [Fact]
    public void ProfileAndContextBounds_EnforcedStrictly()
    {
        var service = CreateService();
        var baseDraft = BuildValidPrivateInvestigatorPointBuyDraft();

        // Empty context GUIDs rejected
        Assert.Contains(
            service.ValidateAndBuild(new CharacterCreationContext(Guid.Empty, DefaultContext.OwnerPlayerId), baseDraft).Errors,
            e => e.Code == CharacterValidationErrorCode.InvalidContext);
        Assert.Contains(
            service.ValidateAndBuild(new CharacterCreationContext(DefaultContext.RoomId, Guid.Empty), baseDraft).Errors,
            e => e.Code == CharacterValidationErrorCode.InvalidContext);

        // Name too long / empty
        var emptyName = baseDraft with { Profile = baseDraft.Profile with { Name = "   " } };
        Assert.Contains(
            service.ValidateAndBuild(DefaultContext, emptyName).Errors,
            e => e.Code == CharacterValidationErrorCode.InvalidProfileName);

        var longName = baseDraft with { Profile = baseDraft.Profile with { Name = new string('林', 81) } };
        Assert.Contains(
            service.ValidateAndBuild(DefaultContext, longName).Errors,
            e => e.Code == CharacterValidationErrorCode.InvalidProfileName);

        // Age out of bounds
        var youngAge = baseDraft with { Profile = baseDraft.Profile with { Age = 14 } };
        Assert.Contains(
            service.ValidateAndBuild(DefaultContext, youngAge).Errors,
            e => e.Code == CharacterValidationErrorCode.InvalidProfileAge);

        // Background > 2000 chars rejected
        var hugeBg = baseDraft with { Profile = baseDraft.Profile with { Background = new string('案', 2001) } };
        Assert.Contains(
            service.ValidateAndBuild(DefaultContext, hugeBg).Errors,
            e => e.Code == CharacterValidationErrorCode.InvalidProfileBackground);
    }

    internal static CharacterSheetDraftV1 BuildValidPrivateInvestigatorPointBuyDraft() => new(
        SchemaVersion: 1,
        System: "coc7",
        Profile: new CharacterProfileDraft("沈默", 28, "曾任巡捕房文书，擅长档案追踪与现场勘察。"),
        CreationMethod: CharacterSheetSchema.CreationMethodPointBuy480,
        Attributes: SamplePointBuy480,
        Luck: 55,
        OccupationId: "private_investigator",
        OccupationFormulaId: "edu2dex2", // 80*2 + 50*2 = 260
        OccupationChoices: ["persuade", "listen"],
        Allocations:
        [
            new("credit_rating", 20, 0),
            new("spot_hidden", 55, 0),      // 25 + 55 = 80
            new("library_use", 50, 0),      // 20 + 50 = 70
            new("psychology", 50, 0),       // 10 + 50 = 60
            new("law", 45, 0),              // 5 + 45 = 50
            new("persuade", 40, 0),         // 10 + 40 = 50 -> total op = 260
            // Interest = 70*2 = 140
            new("dodge", 0, 35),            // 25 + 35 = 60
            new("first_aid", 0, 30),        // 30 + 30 = 60
            new("stealth", 0, 35),          // 20 + 35 = 55
            new("mechanical_repair", 0, 40) // 10 + 40 = 50 -> total ip = 140
        ]);
}
