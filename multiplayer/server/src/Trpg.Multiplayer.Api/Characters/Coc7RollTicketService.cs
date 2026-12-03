using Trpg.Multiplayer.Api.Gameplay;

namespace Trpg.Multiplayer.Api.Characters;

public sealed record Coc7RollTicketOptions(
    TimeSpan TicketTtl,
    int MaxStoredTickets = 2048)
{
    public static Coc7RollTicketOptions Default { get; } = new(TimeSpan.FromMinutes(30), 2048);
}

public interface ICoc7RollTicketService
{
    CharacterOperationResult<Coc5RollTicketSnapshot> IssueCoc5RollSet(CharacterCreationContext context);

    CharacterOperationResult<LuckRollTicketSnapshot> IssueLuckRoll(CharacterCreationContext context);

    void ClearRoom(Guid roomId);
}

internal sealed record AuthorizedCoc5Roll(
    Guid TicketId,
    int CandidateIndex,
    Coc7Attributes Attributes,
    int CandidateLuck,
    Guid? LuckTicketId,
    int AuthorizedLuck);

internal sealed record AuthorizedLuckRoll(
    Guid TicketId,
    int Luck);

/// <summary>
/// Per-instance, thread-safe, bounded ticket authority for server-rolled CoC7 attribute sets and independent luck rolls.
/// Tickets are bound to trusted (RoomId, OwnerPlayerId), expire via injected <see cref="TimeProvider"/>,
/// become stale when superseded by a newer roll, and are atomically single-use.
/// </summary>
public sealed class Coc7RollTicketService : ICoc7RollTicketService
{
    private readonly object gate = new();
    private readonly IDiceRoller diceRoller;
    private readonly TimeProvider timeProvider;
    private readonly TimeSpan ticketTtl;
    private readonly int maxStoredTickets;
    private readonly Dictionary<Guid, StoredCoc5Ticket> coc5Tickets = new();
    private readonly Dictionary<Guid, StoredLuckTicket> luckTickets = new();
    private readonly Dictionary<(Guid RoomId, Guid OwnerPlayerId), Guid> latestCoc5ByOwner = new();
    private readonly Dictionary<(Guid RoomId, Guid OwnerPlayerId), Guid> latestLuckByOwner = new();

    public Coc7RollTicketService(
        IDiceRoller? diceRoller = null,
        TimeProvider? timeProvider = null,
        Coc7RollTicketOptions? options = null)
    {
        this.diceRoller = diceRoller ?? new SecureDiceRoller();
        this.timeProvider = timeProvider ?? TimeProvider.System;
        var resolved = options ?? Coc7RollTicketOptions.Default;
        if (resolved.TicketTtl <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Ticket TTL must be positive.");
        }

        if (resolved.MaxStoredTickets < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxStoredTickets must be at least 2.");
        }

        ticketTtl = resolved.TicketTtl;
        maxStoredTickets = resolved.MaxStoredTickets;
    }

    public CharacterOperationResult<Coc5RollTicketSnapshot> IssueCoc5RollSet(CharacterCreationContext context)
    {
        if (!IsValidContext(context))
        {
            return CharacterOperationResult<Coc5RollTicketSnapshot>.Failure(
                new CharacterValidationError(
                    CharacterValidationErrorCode.InvalidContext,
                    "缺少有效的房间或玩家身份上下文。"));
        }

        var now = timeProvider.GetUtcNow();
        lock (gate)
        {
            PruneIfNeededLocked(now);
            var ownerKey = (context.RoomId, context.OwnerPlayerId);
            if (!latestCoc5ByOwner.ContainsKey(ownerKey)
                && CountActiveTicketsLocked(now) >= maxStoredTickets)
            {
                return CharacterOperationResult<Coc5RollTicketSnapshot>.Failure(
                    new CharacterValidationError(
                        CharacterValidationErrorCode.RollTicketCapacityExceeded,
                        "服务端掷骰票据池已满，请稍后再试。"));
            }

            if (latestCoc5ByOwner.TryGetValue(ownerKey, out var previousId)
                && coc5Tickets.TryGetValue(previousId, out var previousTicket)
                && !previousTicket.Consumed)
            {
                previousTicket.Superseded = true;
            }

            var candidates = new Coc5CandidateSet[Coc7Catalog.Coc5CandidateCount];
            for (var index = 0; index < candidates.Length; index++)
            {
                candidates[index] = RollCandidateSet(index);
            }

            var ticketId = Guid.NewGuid();
            var expiresAt = now.Add(ticketTtl);
            var stored = new StoredCoc5Ticket(
                ticketId,
                context.RoomId,
                context.OwnerPlayerId,
                now,
                expiresAt,
                Array.AsReadOnly(candidates));
            coc5Tickets[ticketId] = stored;
            latestCoc5ByOwner[ownerKey] = ticketId;
            PruneIfNeededLocked(now);

            return CharacterOperationResult<Coc5RollTicketSnapshot>.Success(
                new Coc5RollTicketSnapshot(
                    ticketId,
                    context.RoomId,
                    context.OwnerPlayerId,
                    now,
                    expiresAt,
                    stored.Candidates));
        }
    }

    public CharacterOperationResult<LuckRollTicketSnapshot> IssueLuckRoll(CharacterCreationContext context)
    {
        if (!IsValidContext(context))
        {
            return CharacterOperationResult<LuckRollTicketSnapshot>.Failure(
                new CharacterValidationError(
                    CharacterValidationErrorCode.InvalidContext,
                    "缺少有效的房间或玩家身份上下文。"));
        }

        var now = timeProvider.GetUtcNow();
        lock (gate)
        {
            PruneIfNeededLocked(now);
            var ownerKey = (context.RoomId, context.OwnerPlayerId);
            if (!latestLuckByOwner.ContainsKey(ownerKey)
                && CountActiveTicketsLocked(now) >= maxStoredTickets)
            {
                return CharacterOperationResult<LuckRollTicketSnapshot>.Failure(
                    new CharacterValidationError(
                        CharacterValidationErrorCode.RollTicketCapacityExceeded,
                        "服务端掷骰票据池已满，请稍后再试。"));
            }

            if (latestLuckByOwner.TryGetValue(ownerKey, out var previousId)
                && luckTickets.TryGetValue(previousId, out var previousTicket)
                && !previousTicket.Consumed)
            {
                previousTicket.Superseded = true;
            }

            var luck = RollLuckValue();
            var ticketId = Guid.NewGuid();
            var expiresAt = now.Add(ticketTtl);
            var stored = new StoredLuckTicket(
                ticketId,
                context.RoomId,
                context.OwnerPlayerId,
                luck,
                now,
                expiresAt);
            luckTickets[ticketId] = stored;
            latestLuckByOwner[ownerKey] = ticketId;
            PruneIfNeededLocked(now);

            return CharacterOperationResult<LuckRollTicketSnapshot>.Success(
                new LuckRollTicketSnapshot(
                    ticketId,
                    context.RoomId,
                    context.OwnerPlayerId,
                    luck,
                    now,
                    expiresAt));
        }
    }

    public void ClearRoom(Guid roomId)
    {
        if (roomId == Guid.Empty)
        {
            return;
        }

        lock (gate)
        {
            foreach (var key in coc5Tickets.Where(pair => pair.Value.RoomId == roomId).Select(pair => pair.Key).ToArray())
            {
                coc5Tickets.Remove(key);
            }

            foreach (var key in luckTickets.Where(pair => pair.Value.RoomId == roomId).Select(pair => pair.Key).ToArray())
            {
                luckTickets.Remove(key);
            }

            foreach (var key in latestCoc5ByOwner.Keys.Where(owner => owner.RoomId == roomId).ToArray())
            {
                latestCoc5ByOwner.Remove(key);
            }

            foreach (var key in latestLuckByOwner.Keys.Where(owner => owner.RoomId == roomId).ToArray())
            {
                latestLuckByOwner.Remove(key);
            }
        }
    }

    internal CharacterOperationResult<AuthorizedCoc5Roll> VerifyAndConsumeCoc5(
        CharacterCreationContext context,
        Coc5TicketSelection selection,
        Coc7Attributes submittedAttributes,
        int submittedLuck,
        Guid? effectiveLuckTicketId,
        Func<CharacterOperationResult<bool>> validateRemainingSheet)
    {
        var now = timeProvider.GetUtcNow();
        lock (gate)
        {
            if (selection.TicketId == Guid.Empty)
            {
                return CharacterOperationResult<AuthorizedCoc5Roll>.Failure(
                    new CharacterValidationError(
                        CharacterValidationErrorCode.RollTicketRequired,
                        "天命五选一模式必须提供服务端签发的掷骰票据。",
                        "coc5Selection.ticketId"));
            }

            if (selection.CandidateIndex is < 0 or >= Coc7Catalog.Coc5CandidateCount)
            {
                return CharacterOperationResult<AuthorizedCoc5Roll>.Failure(
                    new CharacterValidationError(
                        CharacterValidationErrorCode.InvalidCandidateIndex,
                        "所选候选属性组索引无效（必须在 0 到 4 之间）。",
                        "coc5Selection.candidateIndex"));
            }

            if (!coc5Tickets.TryGetValue(selection.TicketId, out var coc5Ticket))
            {
                return CharacterOperationResult<AuthorizedCoc5Roll>.Failure(
                    new CharacterValidationError(
                        CharacterValidationErrorCode.RollTicketNotFound,
                        "未找到对应的服务端属性掷骰票据。",
                        "coc5Selection.ticketId"));
            }

            if (coc5Ticket.RoomId != context.RoomId || coc5Ticket.OwnerPlayerId != context.OwnerPlayerId)
            {
                return CharacterOperationResult<AuthorizedCoc5Roll>.Failure(
                    new CharacterValidationError(
                        CharacterValidationErrorCode.RollTicketUnauthorized,
                        "该属性掷骰票据不属于当前房间或当前玩家。",
                        "coc5Selection.ticketId"));
            }

            if (coc5Ticket.Consumed)
            {
                return CharacterOperationResult<AuthorizedCoc5Roll>.Failure(
                    new CharacterValidationError(
                        CharacterValidationErrorCode.RollTicketAlreadyUsed,
                        "该属性掷骰票据已被使用，不可重复提交。",
                        "coc5Selection.ticketId"));
            }

            if (coc5Ticket.Superseded || now >= coc5Ticket.ExpiresAtUtc)
            {
                return CharacterOperationResult<AuthorizedCoc5Roll>.Failure(
                    new CharacterValidationError(
                        CharacterValidationErrorCode.RollTicketStale,
                        "该属性掷骰票据已过期或已被新的掷骰替换，请使用最新结果。",
                        "coc5Selection.ticketId"));
            }

            var candidate = coc5Ticket.Candidates[selection.CandidateIndex];
            if (submittedAttributes != candidate.Attributes)
            {
                return CharacterOperationResult<AuthorizedCoc5Roll>.Failure(
                    new CharacterValidationError(
                        CharacterValidationErrorCode.RolledStatsTampered,
                        "提交的基础属性与服务端签发的候选组不一致，禁止客户端篡改骰点结果。",
                        "attributes"));
            }

            StoredLuckTicket? luckTicket = null;
            int expectedLuck;
            if (effectiveLuckTicketId is not null)
            {
                var luckCheck = ValidateLuckTicketLocked(context, effectiveLuckTicketId.Value, submittedLuck, now, out luckTicket);
                if (luckCheck is not null)
                {
                    return CharacterOperationResult<AuthorizedCoc5Roll>.Failure(luckCheck);
                }

                expectedLuck = luckTicket!.Luck;
            }
            else
            {
                if (submittedLuck != candidate.Luck)
                {
                    return CharacterOperationResult<AuthorizedCoc5Roll>.Failure(
                        new CharacterValidationError(
                            CharacterValidationErrorCode.LuckTampered,
                            "提交的幸运值与服务端候选组不一致，如需更换请重新向服务端掷幸运。",
                            "luck"));
                }

                expectedLuck = candidate.Luck;
            }

            var sheetValidation = validateRemainingSheet();
            if (!sheetValidation.IsSuccess)
            {
                return CharacterOperationResult<AuthorizedCoc5Roll>.Failure(sheetValidation.Errors);
            }

            coc5Ticket.Consumed = true;
            if (luckTicket is not null)
            {
                luckTicket.Consumed = true;
            }

            return CharacterOperationResult<AuthorizedCoc5Roll>.Success(
                new AuthorizedCoc5Roll(
                    coc5Ticket.TicketId,
                    selection.CandidateIndex,
                    candidate.Attributes,
                    candidate.Luck,
                    luckTicket?.TicketId,
                    expectedLuck));
        }
    }

    internal CharacterOperationResult<AuthorizedLuckRoll> VerifyAndConsumeLuck(
        CharacterCreationContext context,
        Guid luckTicketId,
        int submittedLuck,
        Func<CharacterOperationResult<bool>> validateRemainingSheet)
    {
        var now = timeProvider.GetUtcNow();
        lock (gate)
        {
            var error = ValidateLuckTicketLocked(context, luckTicketId, submittedLuck, now, out var luckTicket);
            if (error is not null)
            {
                return CharacterOperationResult<AuthorizedLuckRoll>.Failure(error);
            }

            var sheetValidation = validateRemainingSheet();
            if (!sheetValidation.IsSuccess)
            {
                return CharacterOperationResult<AuthorizedLuckRoll>.Failure(sheetValidation.Errors);
            }

            luckTicket!.Consumed = true;
            return CharacterOperationResult<AuthorizedLuckRoll>.Success(
                new AuthorizedLuckRoll(luckTicket.TicketId, luckTicket.Luck));
        }
    }

    private CharacterValidationError? ValidateLuckTicketLocked(
        CharacterCreationContext context,
        Guid luckTicketId,
        int submittedLuck,
        DateTimeOffset now,
        out StoredLuckTicket? ticket)
    {
        ticket = null;
        if (luckTicketId == Guid.Empty)
        {
            return new CharacterValidationError(
                CharacterValidationErrorCode.LuckTicketRequired,
                "幸运掷骰票据标识无效。",
                "luckTicketId");
        }

        if (!luckTickets.TryGetValue(luckTicketId, out var stored))
        {
            return new CharacterValidationError(
                CharacterValidationErrorCode.LuckTicketNotFound,
                "未找到对应的服务端幸运掷骰票据。",
                "luckTicketId");
        }

        if (stored.RoomId != context.RoomId || stored.OwnerPlayerId != context.OwnerPlayerId)
        {
            return new CharacterValidationError(
                CharacterValidationErrorCode.LuckTicketUnauthorized,
                "该幸运掷骰票据不属于当前房间或当前玩家。",
                "luckTicketId");
        }

        if (stored.Consumed)
        {
            return new CharacterValidationError(
                CharacterValidationErrorCode.LuckTicketAlreadyUsed,
                "该幸运掷骰票据已被使用，不可重复提交。",
                "luckTicketId");
        }

        if (stored.Superseded || now >= stored.ExpiresAtUtc)
        {
            return new CharacterValidationError(
                CharacterValidationErrorCode.LuckTicketStale,
                "该幸运掷骰票据已过期或已被新的掷骰替换，请使用最新结果。",
                "luckTicketId");
        }

        if (submittedLuck != stored.Luck)
        {
            return new CharacterValidationError(
                CharacterValidationErrorCode.LuckTampered,
                "提交的幸运值与服务端掷骰票据不一致。",
                "luck");
        }

        ticket = stored;
        return null;
    }

    private Coc5CandidateSet RollCandidateSet(int index)
    {
        // Exact Single Player rollCocAttributeSet() field order:
        // str, con, siz, dex, app, int, pow, edu, luck.
        var str = Roll3d6Times5();
        var con = Roll3d6Times5();
        var siz = Roll2d6Plus6Times5();
        var dex = Roll3d6Times5();
        var app = Roll3d6Times5();
        var intelligence = Roll2d6Plus6Times5();
        var pow = Roll3d6Times5();
        var edu = Roll2d6Plus6Times5();
        var luck = RollLuckValue();
        var attributes = new Coc7Attributes(str, con, siz, dex, app, intelligence, pow, edu);
        return new Coc5CandidateSet(index, attributes, luck, attributes.Total);
    }

    private int Roll3d6Times5()
    {
        var roll = diceRoller.RollDice(new DiceRollRequest(3, 6));
        return checked(roll.Total * 5);
    }

    private int Roll2d6Plus6Times5()
    {
        var roll = diceRoller.RollDice(new DiceRollRequest(2, 6));
        return checked((roll.Total + 6) * 5);
    }

    private int RollLuckValue() => Roll3d6Times5();

    private int CountActiveTicketsLocked(DateTimeOffset now)
    {
        var activeCoc5 = coc5Tickets.Values.Count(ticket => !ticket.Consumed && !ticket.Superseded && now < ticket.ExpiresAtUtc);
        var activeLuck = luckTickets.Values.Count(ticket => !ticket.Consumed && !ticket.Superseded && now < ticket.ExpiresAtUtc);
        return activeCoc5 + activeLuck;
    }

    private void PruneIfNeededLocked(DateTimeOffset now)
    {
        var totalEntries = coc5Tickets.Count + luckTickets.Count;
        if (totalEntries <= maxStoredTickets)
        {
            return;
        }

        var toRemove = totalEntries - maxStoredTickets;
        var inactive = coc5Tickets.Values
            .Where(ticket => ticket.Consumed || ticket.Superseded || now >= ticket.ExpiresAtUtc)
            .Select(ticket => (IsCoc5: true, ticket.TicketId, ticket.IssuedAtUtc))
            .Concat(luckTickets.Values
                .Where(ticket => ticket.Consumed || ticket.Superseded || now >= ticket.ExpiresAtUtc)
                .Select(ticket => (IsCoc5: false, ticket.TicketId, ticket.IssuedAtUtc)))
            .OrderBy(entry => entry.IssuedAtUtc)
            .Take(toRemove)
            .ToArray();

        foreach (var entry in inactive)
        {
            if (entry.IsCoc5)
            {
                coc5Tickets.Remove(entry.TicketId);
            }
            else
            {
                luckTickets.Remove(entry.TicketId);
            }
        }
    }

    private static bool IsValidContext(CharacterCreationContext? context) =>
        context is not null
        && context.RoomId != Guid.Empty
        && context.OwnerPlayerId != Guid.Empty;

    private sealed class StoredCoc5Ticket(
        Guid ticketId,
        Guid roomId,
        Guid ownerPlayerId,
        DateTimeOffset issuedAtUtc,
        DateTimeOffset expiresAtUtc,
        IReadOnlyList<Coc5CandidateSet> candidates)
    {
        public Guid TicketId { get; } = ticketId;

        public Guid RoomId { get; } = roomId;

        public Guid OwnerPlayerId { get; } = ownerPlayerId;

        public DateTimeOffset IssuedAtUtc { get; } = issuedAtUtc;

        public DateTimeOffset ExpiresAtUtc { get; } = expiresAtUtc;

        public IReadOnlyList<Coc5CandidateSet> Candidates { get; } = candidates;

        public bool Consumed { get; set; }

        public bool Superseded { get; set; }
    }

    private sealed class StoredLuckTicket(
        Guid ticketId,
        Guid roomId,
        Guid ownerPlayerId,
        int luck,
        DateTimeOffset issuedAtUtc,
        DateTimeOffset expiresAtUtc)
    {
        public Guid TicketId { get; } = ticketId;

        public Guid RoomId { get; } = roomId;

        public Guid OwnerPlayerId { get; } = ownerPlayerId;

        public int Luck { get; } = luck;

        public DateTimeOffset IssuedAtUtc { get; } = issuedAtUtc;

        public DateTimeOffset ExpiresAtUtc { get; } = expiresAtUtc;

        public bool Consumed { get; set; }

        public bool Superseded { get; set; }
    }
}
