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

        if (!session.Participants.Any(participant => participant.Active && participant.Kind == "investigator"))
        {
            throw new NpcCombatContinuationInvariantException("Active Combat has no active investigator.");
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
        if (participant.Kind != "investigator" || participant.Side != "investigator" || participant.CharacterId is null || participant.OwnerPlayerId is null)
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
