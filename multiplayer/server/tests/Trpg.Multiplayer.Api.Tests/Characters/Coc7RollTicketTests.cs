using Trpg.Multiplayer.Api.Characters;
using Trpg.Multiplayer.Api.Gameplay;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Characters;

public sealed class Coc7RollTicketTests
{
    private static readonly Guid RoomA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid RoomB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid Player1 = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Player2 = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public void IssueCoc5RollSet_UsesExactSpDiceFormulasAndOrder_AndAuthorizesSingleUseSelection()
    {
        var time = new FixedTestTimeProvider(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
        var dice = new SequenceDiceRoller(BuildDeterministic5SetsDice());
        var tickets = new Coc7RollTicketService(dice, time);
        var service = new Coc7CharacterCreationService(tickets, time);
        var context = new CharacterCreationContext(RoomA, Player1);

        var issued = tickets.IssueCoc5RollSet(context);
        Assert.True(issued.IsSuccess);
        var snapshot = issued.Value!;
        Assert.Equal(5, snapshot.Candidates.Count);
        Assert.Equal(45, dice.DiceRequests.Count); // 5 candidates * 9 rolls

        // Candidate 0 rolls: str=3+3+4=10(*5=50), con=3+3+4=10(50), siz=3+3+6=12(60),
        // dex=3+3+4=10(50), app=3+3+4=10(50), int=4+4+6=14(70), pow=4+5+5=14(70), edu=5+5+6=16(80), luck=3+4+4=11(55)
        var candidate0 = snapshot.Candidates[0];
        Assert.Equal(new Coc7Attributes(50, 50, 60, 50, 50, 70, 70, 80), candidate0.Attributes);
        Assert.Equal(55, candidate0.Luck);
        Assert.Equal(480, candidate0.AttributeTotal);

        var draft = Coc7CharacterValidationTests.BuildValidPrivateInvestigatorPointBuyDraft() with
        {
            CreationMethod = CharacterSheetSchema.CreationMethodCoc5,
            Attributes = candidate0.Attributes,
            Luck = candidate0.Luck,
            Coc5Selection = new Coc5TicketSelection(snapshot.TicketId, CandidateIndex: 0)
        };

        var created = service.ValidateAndBuild(context, draft);
        Assert.True(created.IsSuccess);
        Assert.Equal(snapshot.TicketId, created.Value!.Provenance.Coc5TicketId);
        Assert.Equal(0, created.Value.Provenance.Coc5CandidateIndex);
        Assert.Null(created.Value.Provenance.LuckTicketId);

        // Single-use enforcement: second submission with same ticket must fail
        var reused = service.ValidateAndBuild(context, draft);
        Assert.False(reused.IsSuccess);
        Assert.Contains(reused.Errors, e => e.Code == CharacterValidationErrorCode.RollTicketAlreadyUsed);
    }

    [Fact]
    public void Coc5Ticket_FailedSheetValidationDoesNotBurnTicket_TamperedStatsRejected()
    {
        var time = new FixedTestTimeProvider(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
        var tickets = new Coc7RollTicketService(new SequenceDiceRoller(BuildDeterministic5SetsDice()), time);
        var service = new Coc7CharacterCreationService(tickets, time);
        var context = new CharacterCreationContext(RoomA, Player1);

        var snapshot = tickets.IssueCoc5RollSet(context).Value!;
        var candidate = snapshot.Candidates[0];

        // 1. Tampered attribute (str edited from 50 to 55) rejected without burning ticket
        var tamperedDraft = Coc7CharacterValidationTests.BuildValidPrivateInvestigatorPointBuyDraft() with
        {
            CreationMethod = CharacterSheetSchema.CreationMethodCoc5,
            Attributes = candidate.Attributes with { Str = 55 },
            Luck = candidate.Luck,
            Coc5Selection = new Coc5TicketSelection(snapshot.TicketId, CandidateIndex: 0)
        };
        var tamperedResult = service.ValidateAndBuild(context, tamperedDraft);
        Assert.False(tamperedResult.IsSuccess);
        Assert.Contains(tamperedResult.Errors, e => e.Code == CharacterValidationErrorCode.RolledStatsTampered);

        // 2. Skill allocation mistake fails without burning ticket
        var badSkillDraft = Coc7CharacterValidationTests.BuildValidPrivateInvestigatorPointBuyDraft() with
        {
            CreationMethod = CharacterSheetSchema.CreationMethodCoc5,
            Attributes = candidate.Attributes,
            Luck = candidate.Luck,
            Coc5Selection = new Coc5TicketSelection(snapshot.TicketId, CandidateIndex: 0),
            Allocations = []
        };
        var badSkillResult = service.ValidateAndBuild(context, badSkillDraft);
        Assert.False(badSkillResult.IsSuccess);
        Assert.Contains(badSkillResult.Errors, e => e.Code == CharacterValidationErrorCode.OccupationBudgetMismatch);

        // 3. Corrected submission still succeeds once, then consumes ticket
        var validDraft = Coc7CharacterValidationTests.BuildValidPrivateInvestigatorPointBuyDraft() with
        {
            CreationMethod = CharacterSheetSchema.CreationMethodCoc5,
            Attributes = candidate.Attributes,
            Luck = candidate.Luck,
            Coc5Selection = new Coc5TicketSelection(snapshot.TicketId, CandidateIndex: 0)
        };
        Assert.True(service.ValidateAndBuild(context, validDraft).IsSuccess);
        Assert.Contains(
            service.ValidateAndBuild(context, validDraft).Errors,
            e => e.Code == CharacterValidationErrorCode.RollTicketAlreadyUsed);
    }

    [Fact]
    public void Coc5AndLuckTickets_EnforceRoomAndPlayerOwnership_StaleSupersede_AndExpiration()
    {
        var time = new FixedTestTimeProvider(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
        var dice = new SequenceDiceRoller(BuildDeterministic5SetsDice()
            .Concat(BuildDeterministic5SetsDice())
            .Concat(new[] { new[] { 6, 5, 5 }, new[] { 4, 4, 4 } })
            .ToArray());
        var tickets = new Coc7RollTicketService(dice, time, new Coc7RollTicketOptions(TimeSpan.FromMinutes(10)));
        var service = new Coc7CharacterCreationService(tickets, time);

        var ownerContext = new CharacterCreationContext(RoomA, Player1);
        var otherPlayerContext = new CharacterCreationContext(RoomA, Player2);
        var otherRoomContext = new CharacterCreationContext(RoomB, Player1);

        var firstTicket = tickets.IssueCoc5RollSet(ownerContext).Value!;
        var candidate0 = firstTicket.Candidates[0];
        var firstDraft = Coc7CharacterValidationTests.BuildValidPrivateInvestigatorPointBuyDraft() with
        {
            CreationMethod = CharacterSheetSchema.CreationMethodCoc5,
            Attributes = candidate0.Attributes,
            Luck = candidate0.Luck,
            Coc5Selection = new Coc5TicketSelection(firstTicket.TicketId, CandidateIndex: 0)
        };

        // Other player in same room -> unauthorized
        var wrongPlayer = service.ValidateAndBuild(otherPlayerContext, firstDraft);
        Assert.False(wrongPlayer.IsSuccess);
        Assert.Contains(wrongPlayer.Errors, e => e.Code == CharacterValidationErrorCode.RollTicketUnauthorized);

        // Same player in different room -> unauthorized
        var wrongRoom = service.ValidateAndBuild(otherRoomContext, firstDraft);
        Assert.False(wrongRoom.IsSuccess);
        Assert.Contains(wrongRoom.Errors, e => e.Code == CharacterValidationErrorCode.RollTicketUnauthorized);

        // Re-rolling supersedes first ticket -> stale
        var secondTicket = tickets.IssueCoc5RollSet(ownerContext).Value!;
        var supersededResult = service.ValidateAndBuild(ownerContext, firstDraft);
        Assert.False(supersededResult.IsSuccess);
        Assert.Contains(supersededResult.Errors, e => e.Code == CharacterValidationErrorCode.RollTicketStale);

        // Independent luck roll + expiry
        var luckTicket1 = tickets.IssueLuckRoll(ownerContext).Value!;
        Assert.Equal(80, luckTicket1.Luck); // (6+5+5)*5 = 80
        var luckTicket2 = tickets.IssueLuckRoll(ownerContext).Value!;
        Assert.Equal(60, luckTicket2.Luck); // (4+4+4)*5 = 60

        // Superseded luck ticket rejected as stale
        var staleLuckDraft = firstDraft with
        {
            Luck = luckTicket1.Luck,
            Coc5Selection = new Coc5TicketSelection(secondTicket.TicketId, 0, luckTicket1.TicketId)
        };
        Assert.Contains(
            service.ValidateAndBuild(ownerContext, staleLuckDraft).Errors,
            e => e.Code == CharacterValidationErrorCode.LuckTicketStale);

        // Advance time past 10-minute TTL -> secondTicket expires (stale)
        time.Advance(TimeSpan.FromMinutes(11));
        var expiredDraft = firstDraft with
        {
            Luck = luckTicket2.Luck,
            Coc5Selection = new Coc5TicketSelection(secondTicket.TicketId, 0, luckTicket2.TicketId)
        };
        Assert.Contains(
            service.ValidateAndBuild(ownerContext, expiredDraft).Errors,
            e => e.Code == CharacterValidationErrorCode.RollTicketStale);
    }

    [Fact]
    public void IndependentLuckRoll_WorksWithCoc5AndPointBuy_AndIsolatedAcrossServiceInstances()
    {
        var time = new FixedTestTimeProvider(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
        var diceA = new SequenceDiceRoller(BuildDeterministic5SetsDice()
            .Concat(new[] { new[] { 5, 5, 5 }, new[] { 4, 5, 5 } })
            .ToArray());
        var ticketsA = new Coc7RollTicketService(diceA, time);
        var ticketsB = new Coc7RollTicketService(new SequenceDiceRoller(), time);
        var serviceA = new Coc7CharacterCreationService(ticketsA, time);
        var serviceB = new Coc7CharacterCreationService(ticketsB, time);
        var context = new CharacterCreationContext(RoomA, Player1);

        var coc5 = ticketsA.IssueCoc5RollSet(context).Value!;
        var luckForCoc5 = ticketsA.IssueLuckRoll(context).Value!;
        Assert.Equal(75, luckForCoc5.Luck);

        var coc5Draft = Coc7CharacterValidationTests.BuildValidPrivateInvestigatorPointBuyDraft() with
        {
            CreationMethod = CharacterSheetSchema.CreationMethodCoc5,
            Attributes = coc5.Candidates[0].Attributes,
            Luck = luckForCoc5.Luck,
            Coc5Selection = new Coc5TicketSelection(coc5.TicketId, 0, luckForCoc5.TicketId)
        };

        // No mutable global leak: serviceB cannot see serviceA's ticket
        var isolatedCheck = serviceB.ValidateAndBuild(context, coc5Draft);
        Assert.False(isolatedCheck.IsSuccess);
        Assert.Contains(isolatedCheck.Errors, e => e.Code == CharacterValidationErrorCode.RollTicketNotFound);

        // serviceA accepts and consumes both tickets atomically
        var createdCoc5 = serviceA.ValidateAndBuild(context, coc5Draft);
        Assert.True(createdCoc5.IsSuccess);
        Assert.Equal(75, createdCoc5.Value!.Luck);
        Assert.Equal(luckForCoc5.TicketId, createdCoc5.Value.Provenance.LuckTicketId);

        // PointBuy480 with RequireServerLuckRollForPointBuy = true
        var pointBuyDraftNoTicket = Coc7CharacterValidationTests.BuildValidPrivateInvestigatorPointBuyDraft();
        var strictRules = new Coc7HouseRules(RequireServerLuckRollForPointBuy: true);
        Assert.Contains(
            serviceA.ValidateAndBuild(context, pointBuyDraftNoTicket, strictRules).Errors,
            e => e.Code == CharacterValidationErrorCode.LuckTicketRequired);

        var luckForPointBuy = ticketsA.IssueLuckRoll(context).Value!;
        Assert.Equal(70, luckForPointBuy.Luck);
        var pointBuyWithLuck = pointBuyDraftNoTicket with
        {
            Luck = luckForPointBuy.Luck,
            LuckTicketId = luckForPointBuy.TicketId
        };
        var createdPointBuy = serviceA.ValidateAndBuild(context, pointBuyWithLuck, strictRules);
        Assert.True(createdPointBuy.IsSuccess);
        Assert.Equal(luckForPointBuy.TicketId, createdPointBuy.Value!.Provenance.LuckTicketId);

        // Reusing pointBuy luck ticket fails
        Assert.Contains(
            serviceA.ValidateAndBuild(context, pointBuyWithLuck, strictRules).Errors,
            e => e.Code == CharacterValidationErrorCode.LuckTicketAlreadyUsed);
    }

    private static int[][] BuildDeterministic5SetsDice()
    {
        var sets = new List<int[]>();
        for (var i = 0; i < 5; i++)
        {
            // str(3d6), con(3d6), siz(2d6), dex(3d6), app(3d6), int(2d6), pow(3d6), edu(2d6), luck(3d6)
            sets.Add([3, 3, 4]); // 50
            sets.Add([3, 3, 4]); // 50
            sets.Add([3, 3]);    // (6+6)*5 = 60
            sets.Add([3, 3, 4]); // 50
            sets.Add([3, 3, 4]); // 50
            sets.Add([4, 4]);    // (8+6)*5 = 70
            sets.Add([4, 5, 5]); // 70
            sets.Add([5, 5]);    // (10+6)*5 = 80
            sets.Add([3, 4, 4]); // 55
        }

        return sets.ToArray();
    }
}

internal sealed class SequenceDiceRoller : IDiceRoller
{
    private readonly Queue<int[]> rolls;

    public SequenceDiceRoller(params int[][] sequences)
    {
        rolls = new Queue<int[]>(sequences);
    }

    public List<DiceRollRequest> DiceRequests { get; } = [];

    public PercentileDiceRoll RollPercentile(int bonusDice, int penaltyDice) =>
        new(50, [50]);

    public GenericDiceRoll RollDice(DiceRollRequest request)
    {
        DiceRequests.Add(request);
        if (rolls.Count == 0)
        {
            var fallback = Enumerable.Repeat(3, request.Count).ToArray();
            return new GenericDiceRoll(request.Count, request.Faces, Array.AsReadOnly(fallback), fallback.Sum());
        }

        var next = rolls.Dequeue();
        if (next.Length != request.Count)
        {
            throw new InvalidOperationException($"Expected {request.Count} dice, test queue had {next.Length}.");
        }

        return new GenericDiceRoll(request.Count, request.Faces, Array.AsReadOnly(next), next.Sum());
    }
}

internal sealed class FixedTestTimeProvider : TimeProvider
{
    private DateTimeOffset current;

    public FixedTestTimeProvider(DateTimeOffset start)
    {
        current = start;
    }

    public void Advance(TimeSpan delta) => current = current.Add(delta);

    public override DateTimeOffset GetUtcNow() => current;
}
