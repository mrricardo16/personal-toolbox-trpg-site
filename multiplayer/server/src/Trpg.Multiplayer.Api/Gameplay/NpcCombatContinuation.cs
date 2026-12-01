namespace Trpg.Multiplayer.Api.Gameplay;

internal static class CombatContinuationStateValidator
{
    internal static ValidatedNpcCombatTurn ValidateNpcTurn(MultiplayerGameState state)
    {
        var participantsById = ValidateActiveStructure(state);
        var session = state.Combat!;
        var currentNpc = participantsById[session.Order[session.TurnIndex].Value];
        EnsureNpcShape(currentNpc, "current actor");

        var legalTargets = session.Order
            .Select(participantId => participantsById[participantId.Value])
            .Where(participant => participant.Active)
            .Where(participant => participant.Side != currentNpc.Side)
            .Where(participant => participant.Kind == "investigator")
            .ToArray();

        return new ValidatedNpcCombatTurn(state, session, currentNpc, legalTargets);
    }

    internal static IReadOnlyDictionary<string, CombatParticipantState> ValidateActiveStructure(MultiplayerGameState state)
    {
        // 修改时间：2026-09-17 17:52:51
        // 修改说明：复用活动战斗结构、调查员唯一映射及防御响应校验，阻止损坏状态进入 NPC 提交。
        // 修改原因：避免提交无法回应的交换，以及字符重复导致非专用异常；不改变玩家转换或合法 NPC 规则。
        ArgumentNullException.ThrowIfNull(state);

        var session = state.Combat
            ?? throw new NpcCombatContinuationInvariantException("NPC continuation requires a Combat session.");
        if (!session.Active)
        {
            throw new NpcCombatContinuationInvariantException("NPC continuation requires active Combat.");
        }

        ValidateOrder(session);
        if (session.TurnIndex < 0 || session.TurnIndex >= session.Order.Count)
        {
            throw new NpcCombatContinuationInvariantException("Canonical Combat turn index is invalid.");
        }

        var participantsById = session.Participants.ToDictionary(participant => participant.ParticipantId.Value, StringComparer.Ordinal);
        ValidateParticipantShapes(state, session, participantsById);

        var currentActor = participantsById[session.Order[session.TurnIndex].Value];
        if (!currentActor.Active)
        {
            throw new NpcCombatContinuationInvariantException("Canonical current Combat actor is inactive.");
        }

        return participantsById;
    }

    private static void ValidateOrder(CombatSession session)
    {
        if (session.Order.Count == 0 || session.Order.Select(participantId => participantId.Value).Distinct(StringComparer.Ordinal).Count() != session.Order.Count)
        {
            throw new NpcCombatContinuationInvariantException("Canonical Combat order is missing or contains duplicate participants.");
        }

        if (session.Participants.Select(participant => participant.ParticipantId.Value).Distinct(StringComparer.Ordinal).Count() != session.Participants.Count)
        {
            throw new NpcCombatContinuationInvariantException("Canonical Combat participants contain duplicate identities.");
        }

        var orderIds = session.Order.Select(participantId => participantId.Value).ToHashSet(StringComparer.Ordinal);
        var participantIds = session.Participants.Select(participant => participant.ParticipantId.Value).ToHashSet(StringComparer.Ordinal);
        if (!orderIds.SetEquals(participantIds))
        {
            throw new NpcCombatContinuationInvariantException("Canonical Combat order and participants are inconsistent.");
        }
    }

    private static void ValidateParticipantShapes(
        MultiplayerGameState state,
        CombatSession session,
        IReadOnlyDictionary<string, CombatParticipantState> participantsById)
    {
        var investigatorCharacterIds = new HashSet<Guid>();
        foreach (var participantId in session.Order)
        {
            var participant = participantsById[participantId.Value];
            if (participant.Kind == "opponent")
            {
                EnsureNpcShape(participant, "Combat participant");
                continue;
            }

            if (participant.Kind != "investigator")
            {
                throw new NpcCombatContinuationInvariantException("Canonical Combat participant kind is invalid.");
            }

            EnsureInvestigatorShape(participant, "Combat participant");
            var canonicalCharacters = state.Characters
                .Where(character => character.CharacterId == participant.CharacterId)
                .Take(2)
                .ToArray();
            if (!investigatorCharacterIds.Add(participant.CharacterId!.Value)
                || canonicalCharacters.Length != 1
                || canonicalCharacters[0].OwnerPlayerId != participant.OwnerPlayerId)
            {
                throw new NpcCombatContinuationInvariantException("Canonical investigator owner or unique character identity is inconsistent.");
            }
        }

        if (!session.Participants.Any(participant => participant.Active
            && participant.Kind == "investigator" && participant.Side == "investigator"))
        {
            throw new NpcCombatContinuationInvariantException("Active Combat has no active participant on the investigator side.");
        }
    }

    private static void EnsureNpcShape(CombatParticipantState participant, string role)
    {
        if (participant.Kind != "opponent" || participant.Side != "opponent" || participant.CharacterId is not null || participant.OwnerPlayerId is not null)
        {
            throw new NpcCombatContinuationInvariantException($"Canonical {role} has an invalid NPC shape.");
        }
    }

    private static void EnsureInvestigatorShape(CombatParticipantState participant, string role)
    {
        if (participant.Kind != "investigator" || participant.Side != "investigator"
            || participant.CharacterId is null || participant.OwnerPlayerId is null
            || participant.OpponentVitality is not null || participant.NpcResponsePolicy is not null)
        {
            throw new NpcCombatContinuationInvariantException($"Canonical {role} has an invalid investigator shape.");
        }

        if (participant.AvailableResponses is not { Count: > 0 }
            || participant.AvailableResponses.Any(response => !Enum.IsDefined(response)))
        {
            throw new NpcCombatContinuationInvariantException($"Canonical {role} has invalid defender responses.");
        }
    }
}

internal sealed class NpcCombatTurnDriver
{
    internal NpcCombatTurnDecision Select(ValidatedNpcCombatTurn turn)
    {
        ArgumentNullException.ThrowIfNull(turn);

        var target = turn.LegalTargets.FirstOrDefault();
        return target is null
            ? new NpcCombatTurnDecision(NpcCombatActionKind.Pass, turn.CurrentNpc.ParticipantId.Value, null)
            : new NpcCombatTurnDecision(
                NpcCombatActionKind.BeginOpposedExchange,
                turn.CurrentNpc.ParticipantId.Value,
                target.ParticipantId.Value);
    }
}

internal sealed class CombatContinuationCoordinator(
    IInternalNpcCombatTurnExecutor executor,
    NpcCombatTurnDriver driver) : ICombatContinuationCoordinator
{
    private readonly IInternalNpcCombatTurnExecutor executor = executor;
    private readonly NpcCombatTurnDriver driver = driver;

    public Task<CombatContinuationOutcome> ContinueAsync(MultiplayerGameState entryState) =>
        ContinueAsync(entryState, null);

    public async Task<CombatContinuationOutcome> ContinueAsync(
        MultiplayerGameState entryState,
        Func<MultiplayerGameState, Task>? checkpoint = null)
    {
        ArgumentNullException.ThrowIfNull(entryState);

        var maxActions = entryState.Combat?.Order.Count ?? 0;
        var currentState = entryState;
        var automaticActions = 0;

        while (true)
        {
            EnsureNoPendingDamage(currentState);

            if (currentState.Combat is not { Active: true } session)
            {
                return new CombatContinuationOutcome(
                    currentState,
                    CombatContinuationStatus.CombatEnded,
                    automaticActions);
            }

            var participantsById = CombatContinuationStateValidator.ValidateActiveStructure(currentState);
            ValidatePendingExchange(currentState, participantsById);

            if (session.PendingExchange is not null)
            {
                return new CombatContinuationOutcome(
                    currentState,
                    CombatContinuationStatus.WaitingForPlayerResponse,
                    automaticActions);
            }

            var currentActor = participantsById[session.Order[session.TurnIndex].Value];
            if (currentActor.Kind == "investigator")
            {
                return new CombatContinuationOutcome(
                    currentState,
                    automaticActions == 0
                        ? CombatContinuationStatus.NoChange
                        : CombatContinuationStatus.Advanced,
                    automaticActions);
            }

            var validatedTurn = CombatContinuationStateValidator.ValidateNpcTurn(currentState);
            var decision = driver.Select(validatedTurn);
            if (decision.Kind != NpcCombatActionKind.BeginOpposedExchange
                || decision.TargetParticipantId is null)
            {
                throw new NpcCombatContinuationInvariantException(
                    "A valid active NPC turn must have an investigator target.");
            }

            if (automaticActions >= maxActions)
            {
                throw new NpcCombatContinuationInvariantException(
                    "NPC continuation exceeded its canonical action bound.");
            }

            GameResult<BeginOpposedExchangeResult> result;
            try
            {
                result = await executor.BeginNpcOpposedExchangeAsync(new BeginNpcOpposedExchangeCommand(
                    currentState.RoomId,
                    currentState.Revision,
                    decision.NpcParticipantId,
                    decision.TargetParticipantId));
            }
            catch (CommittedCombatTransitionException exception)
            {
                ValidateBeginResult(
                    currentState,
                    session,
                    decision,
                    exception.State);
                throw;
            }

            if (!result.IsSuccess || !result.Changed || result.Value is null)
            {
                throw new NpcCombatContinuationInvariantException(
                    "NPC Begin did not return a successful changed state.");
            }

            var previousState = currentState;
            var returnedState = result.Value.State;
            ValidateBeginResult(
                previousState,
                session,
                decision,
                returnedState);

            currentState = returnedState;
            automaticActions++;
            if (checkpoint is not null)
            {
                await checkpoint(currentState);
            }
        }
    }

    private static void EnsureNoPendingDamage(MultiplayerGameState state)
    {
        if (state.Combat?.DamageDispositions.Values.Any(disposition => disposition.Status == DamageDispositionStatus.Pending) is true)
        {
            throw new NpcCombatContinuationInvariantException(
                "NPC continuation cannot proceed while combat damage is pending.");
        }
    }

    private static void ValidatePendingExchange(
        MultiplayerGameState state,
        IReadOnlyDictionary<string, CombatParticipantState> participantsById)
    {
        var session = state.Combat!;
        var pending = session.PendingExchange;
        if (pending is null)
        {
            return;
        }

        var currentId = session.Order[session.TurnIndex].Value;
        if (string.IsNullOrWhiteSpace(pending.ExchangeId)
            || session.DamageDispositions.ContainsKey(pending.ExchangeId)
            || pending.Round < 1
            || pending.Round != session.Round
            || pending.TurnIndex != session.TurnIndex
            || pending.AttackerParticipantId.Value != currentId
            || pending.AttackerParticipantId == pending.DefenderParticipantId
            || !participantsById.TryGetValue(pending.AttackerParticipantId.Value, out var attacker)
            || !participantsById.TryGetValue(pending.DefenderParticipantId.Value, out var defender)
            || !attacker.Active
            || attacker.Side == defender.Side
            || defender.Kind != "investigator"
            || !defender.Active
            || defender.OwnerPlayerId is null
            || pending.DefenderOwnerPlayerId != defender.OwnerPlayerId
            || pending.AvailableResponses is not { Count: > 0 }
            || pending.AvailableResponses.Any(response => !Enum.IsDefined(response))
            || !pending.AvailableResponses.SequenceEqual(defender.AvailableResponses)
            || pending.ResponseCountBefore < 0
            || pending.ResponseCountBefore != session.ResponseCounts.GetValueOrDefault(defender.ParticipantId.Value))
        {
            throw new NpcCombatContinuationInvariantException(
                "Canonical pending exchange does not match the active attacker, defender, owner, and response state.");
        }
    }

    private static void ValidateBeginResult(
        MultiplayerGameState previousState,
        CombatSession previousSession,
        NpcCombatTurnDecision decision,
        MultiplayerGameState returnedState)
    {
        EnsureNoPendingDamage(returnedState);

        if (returnedState.RoomId != previousState.RoomId
            || returnedState.Combat?.CombatId != previousSession.CombatId
            || returnedState.Revision != previousState.Revision + 1
            || returnedState.Combat is not { Active: true } returnedSession)
        {
            throw new NpcCombatContinuationInvariantException(
                "NPC Begin returned a state with invalid combat identity or turn progression.");
        }

        var participantsById = CombatContinuationStateValidator.ValidateActiveStructure(returnedState);
        if (returnedSession.Round != previousSession.Round
            || returnedSession.TurnIndex != previousSession.TurnIndex
            || returnedSession.Order[returnedSession.TurnIndex].Value != decision.NpcParticipantId)
        {
            throw new NpcCombatContinuationInvariantException(
                "NPC Begin returned a state with invalid combat identity or turn progression.");
        }

        ValidatePendingExchange(returnedState, participantsById);
        var pending = returnedSession.PendingExchange
            ?? throw new NpcCombatContinuationInvariantException(
                "NPC Begin returned without a pending human response.");
        if (!participantsById.TryGetValue(decision.TargetParticipantId!, out var defender))
        {
            throw new NpcCombatContinuationInvariantException(
                "NPC Begin returned without the selected investigator target.");
        }

        if (participantsById[decision.NpcParticipantId].Kind != "opponent"
            || pending.AttackerParticipantId.Value != decision.NpcParticipantId
            || pending.DefenderParticipantId.Value != decision.TargetParticipantId
            || pending.DefenderOwnerPlayerId != defender.OwnerPlayerId
            || !pending.AvailableResponses.SequenceEqual(defender.AvailableResponses)
            || pending.ResponseCountBefore != previousSession.ResponseCounts.GetValueOrDefault(decision.TargetParticipantId)
            || pending.CreatedRevision != previousState.Revision)
        {
            throw new NpcCombatContinuationInvariantException(
                "NPC Begin returned a pending exchange with invalid attacker, defender, owner, response, or revision data.");
        }
    }
}
