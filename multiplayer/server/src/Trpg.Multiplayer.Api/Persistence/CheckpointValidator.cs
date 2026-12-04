using System.Collections.Frozen;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Rooms;

namespace Trpg.Multiplayer.Api.Persistence;

internal static class CheckpointValidator
{
    private static readonly FrozenSet<string> ValidSuccessLevels = new[]
    {
        "critical",
        "extreme",
        "hard",
        "regular",
        "failure",
        "fumble"
    }.ToFrozenSet(StringComparer.Ordinal);

    public static CheckpointErrorCode? Validate(CheckpointEnvelope? envelope)
    {
        if (envelope is null)
        {
            return CheckpointErrorCode.InvalidEnvelope;
        }

        if (envelope.SchemaVersion != CheckpointProtocol.EnvelopeSchemaVersion)
        {
            return CheckpointErrorCode.UnsupportedSchemaVersion;
        }

        if (envelope.CampaignId == Guid.Empty
            || envelope.RoomId == Guid.Empty
            || envelope.CampaignId == envelope.RoomId
            || envelope.CheckpointRevision <= 0
            || envelope.GameRevision <= 0
            || envelope.RoomRevision <= 0
            || !IsUtc(envelope.CreatedAtUtc)
            || !IsUtc(envelope.UpdatedAtUtc)
            || envelope.UpdatedAtUtc < envelope.CreatedAtUtc)
        {
            return CheckpointErrorCode.InvalidEnvelope;
        }

        if (envelope.ScenarioRef is not null && !IsValidScenarioRef(envelope.ScenarioRef))
        {
            return CheckpointErrorCode.InvalidEnvelope;
        }

        if (envelope.RoomMembership is null
            || envelope.CanonicalGame is null
            || envelope.CharacterSheets is null
            || envelope.ScenarioProgress is null
            || envelope.PrivateKnowledge is null
            || envelope.PublicNarration is null)
        {
            return CheckpointErrorCode.InvalidEnvelope;
        }

        if (envelope.RoomMembership.SectionVersion != CheckpointProtocol.RoomMembershipSectionVersion
            || envelope.CanonicalGame.SectionVersion != CheckpointProtocol.CanonicalGameSectionVersion
            || envelope.CharacterSheets.SectionVersion != CheckpointProtocol.CharacterSheetsSectionVersion
            || envelope.ScenarioProgress.SectionVersion != CheckpointProtocol.ScenarioProgressSectionVersion
            || envelope.PrivateKnowledge.SectionVersion != CheckpointProtocol.PrivateKnowledgeSectionVersion
            || envelope.PublicNarration.SectionVersion != CheckpointProtocol.PublicNarrationSectionVersion)
        {
            return CheckpointErrorCode.UnsupportedSchemaVersion;
        }

        var roomError = ValidateRoomMembership(envelope, out var memberIds);
        if (roomError is not null)
        {
            return roomError;
        }

        var gameError = ValidateCanonicalGame(envelope, memberIds, out var characterOwners);
        if (gameError is not null)
        {
            return gameError;
        }

        var sheetsError = ValidateCharacterSheets(envelope.CharacterSheets, memberIds, characterOwners);
        if (sheetsError is not null)
        {
            return sheetsError;
        }

        var scenarioError = ValidateScenarioProgress(envelope.ScenarioProgress);
        if (scenarioError is not null)
        {
            return scenarioError;
        }

        var knowledgeError = ValidatePrivateKnowledge(
            envelope.PrivateKnowledge,
            envelope.GameRevision,
            memberIds,
            characterOwners);
        if (knowledgeError is not null)
        {
            return knowledgeError;
        }

        return envelope.ScenarioRuntime is { } runtime && !runtime.IsValid(envelope, characterOwners)
            ? CheckpointErrorCode.InvalidEnvelope
            : ValidatePublicNarration(envelope.PublicNarration, envelope.GameRevision);
    }

    public static bool IsValidScenarioRef(CheckpointScenarioRef scenarioRef) =>
        IsAsciiIdentifier(scenarioRef.ScenarioId, CheckpointProtocol.MaxIdentifierLength)
        && scenarioRef.Version >= 1
        && IsLowercaseHexSha256(scenarioRef.ContentSha256);

    public static bool IsLowercaseHexSha256(string? value)
    {
        if (value is null || value.Length != CheckpointProtocol.Sha256HexLength)
        {
            return false;
        }

        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            var isDigit = c is >= '0' and <= '9';
            var isLowerHex = c is >= 'a' and <= 'f';
            if (!isDigit && !isLowerHex)
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsAsciiIdentifier(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || value.Length > maxLength)
        {
            return false;
        }

        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            var valid = (c is >= 'a' and <= 'z')
                || (c is >= 'A' and <= 'Z')
                || (c is >= '0' and <= '9')
                || c == '-'
                || c == '_';
            if (!valid)
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsUtc(DateTimeOffset timestamp) => timestamp.Offset == TimeSpan.Zero;

    private static CheckpointErrorCode? ValidateRoomMembership(
        CheckpointEnvelope envelope,
        out HashSet<Guid> memberIds)
    {
        memberIds = new HashSet<Guid>();
        var room = envelope.RoomMembership;
        if (room.RoomId != envelope.RoomId
            || room.RoomRevision != envelope.RoomRevision
            || room.HostPlayerId == Guid.Empty
            || !Enum.IsDefined(room.Status)
            || !IsUtc(room.CreatedAtUtc)
            || room.MaxPlayers is < 1 or > CheckpointProtocol.MaxPlayers
            || room.Players.Count is < 1 or > CheckpointProtocol.MaxPlayers
            || room.Players.Count > room.MaxPlayers)
        {
            return CheckpointErrorCode.InvalidEnvelope;
        }

        var hostMatches = 0;
        for (var i = 0; i < room.Players.Count; i++)
        {
            var player = room.Players[i];
            if (player is null
                || player.PlayerId == Guid.Empty
                || !memberIds.Add(player.PlayerId)
                || (player.RecoveryVerifier is not null && !IsLowercaseHexSha256(player.RecoveryVerifier))
                || !IsBoundedNonWhitespace(player.Nickname, CheckpointProtocol.MaxNameLength))
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }

            if (player.IsHost)
            {
                if (player.PlayerId != room.HostPlayerId)
                {
                    return CheckpointErrorCode.InvalidEnvelope;
                }

                hostMatches++;
            }
            else if (player.PlayerId == room.HostPlayerId)
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }
        }

        if (hostMatches != 1)
        {
            return CheckpointErrorCode.InvalidEnvelope;
        }

        if (room.AiConfiguration is not null)
        {
            var ai = room.AiConfiguration;
            if (ai.Provider is not RoomAiProviders.DeepSeek and not RoomAiProviders.OpenAiCompatible)
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }

            if (!IsBoundedNonWhitespace(ai.Model, CheckpointProtocol.MaxLabelLength)
                || !IsSafeHttpsEndpoint(ai.Endpoint))
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }
        }

        return null;
    }

    private static CheckpointErrorCode? ValidateCanonicalGame(
        CheckpointEnvelope envelope,
        HashSet<Guid> memberIds,
        out Dictionary<Guid, Guid> characterOwners)
    {
        characterOwners = new Dictionary<Guid, Guid>();
        var game = envelope.CanonicalGame;
        if (game.RoomId != envelope.RoomId
            || game.GameRevision != envelope.GameRevision
            || !IsUtc(game.CreatedAtUtc))
        {
            return CheckpointErrorCode.InvalidEnvelope;
        }

        if (!Enum.IsDefined(game.Status))
        {
            return CheckpointErrorCode.UnsupportedRuntimeState;
        }

        if (!string.Equals(game.CombatStateKind, CheckpointProtocol.CombatStateKindNone, StringComparison.Ordinal))
        {
            return CheckpointErrorCode.UnsupportedCombatState;
        }

        if (game.Characters.Count is < 1 or > CheckpointProtocol.MaxCharacters)
        {
            return CheckpointErrorCode.InvalidEnvelope;
        }

        var seenOwners = new HashSet<Guid>();
        for (var i = 0; i < game.Characters.Count; i++)
        {
            var character = game.Characters[i];
            if (character is null
                || character.CharacterId == Guid.Empty
                || character.OwnerPlayerId == Guid.Empty
                || character.CharacterId == character.OwnerPlayerId
                || memberIds.Contains(character.CharacterId)
                || !memberIds.Contains(character.OwnerPlayerId)
                || !seenOwners.Add(character.OwnerPlayerId)
                || !characterOwners.TryAdd(character.CharacterId, character.OwnerPlayerId)
                || !IsBoundedNonWhitespace(character.Name, CheckpointProtocol.MaxNameLength))
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }

            if (character.CheckValues.Count is < 1 or > CheckpointProtocol.MaxCheckValuesPerCharacter)
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }

            foreach (var pair in character.CheckValues)
            {
                if (!IsBoundedNonWhitespace(pair.Key, CheckpointProtocol.MaxIdentifierLength)
                    || pair.Value is < 1 or > 100)
                {
                    return CheckpointErrorCode.InvalidEnvelope;
                }
            }

            var healthError = ValidateHealth(character.Health);
            if (healthError is not null)
            {
                return healthError;
            }

            var loadoutError = ValidateCombatLoadout(character.CombatLoadout);
            if (loadoutError is not null)
            {
                return loadoutError;
            }
        }

        if (game.LastCheck is not null)
        {
            var checkError = ValidateGameCheck(game.LastCheck, envelope.GameRevision, memberIds, characterOwners);
            if (checkError is not null)
            {
                return checkError;
            }
        }

        return null;
    }

    private static CheckpointErrorCode? ValidateHealth(CharacterHealthCheckpointRecord? health)
    {
        if (health is null
            || health.MaxHp < 1
            || health.CurrentHp < 0
            || health.CurrentHp > health.MaxHp
            || health.Con is < 0 or > 100
            || health.DamageHistory.Count > CheckpointProtocol.MaxDamageHistory
            || health.TreatmentHistory.Count > CheckpointProtocol.MaxTreatmentHistory)
        {
            return CheckpointErrorCode.InvalidEnvelope;
        }

        var isDead = health.DeadCondition is not null;
        var isDying = health.DyingEpisode is not null;
        var isStabilized = health.Stabilized is not null;
        if (isDead && (isDying || isStabilized || health.Unconscious))
        {
            return CheckpointErrorCode.InvalidEnvelope;
        }

        if (isDying && isStabilized)
        {
            return CheckpointErrorCode.InvalidEnvelope;
        }

        if (health.DyingEpisode is not null)
        {
            var ep = health.DyingEpisode;
            if ((ep.SourceEventKey is not null && !IsBoundedNonWhitespace(ep.SourceEventKey, CheckpointProtocol.MaxEventKeyLength))
                || ep.NextRoundOrdinal < 1
                || ep.Checks.Count > CheckpointProtocol.MaxDyingChecks)
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }

            for (var i = 0; i < ep.Checks.Count; i++)
            {
                var check = ep.Checks[i];
                if (check is null
                    || check.Ordinal < 1
                    || check.Roll is < 1 or > 100
                    || check.Target is < 0 or > 100
                    || (check.SourceId is not null && !IsBoundedNonWhitespace(check.SourceId, CheckpointProtocol.MaxSourceIdLength))
                    || (check.OccurredAtUtc.HasValue && !IsUtc(check.OccurredAtUtc.Value)))
                {
                    return CheckpointErrorCode.InvalidEnvelope;
                }
            }
        }

        if (health.Stabilized is not null)
        {
            var stab = health.Stabilized;
            if ((stab.SourceId is not null && !IsBoundedNonWhitespace(stab.SourceId, CheckpointProtocol.MaxSourceIdLength))
                || !IsBoundedNonWhitespace(stab.Reason, CheckpointProtocol.MaxReasonLength)
                || (stab.FirstAidTarget.HasValue && stab.FirstAidTarget.Value is < 1 or > 100)
                || (stab.FirstAidRoll.HasValue && stab.FirstAidRoll.Value is < 1 or > 100)
                || (stab.OccurredAtUtc.HasValue && !IsUtc(stab.OccurredAtUtc.Value)))
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }
        }

        if (health.DeadCondition is not null)
        {
            var dead = health.DeadCondition;
            if ((dead.SourceEventKey is not null && !IsBoundedNonWhitespace(dead.SourceEventKey, CheckpointProtocol.MaxEventKeyLength))
                || !IsBoundedNonWhitespace(dead.Reason, CheckpointProtocol.MaxReasonLength)
                || (dead.OccurredAtUtc.HasValue && !IsUtc(dead.OccurredAtUtc.Value)))
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }
        }

        for (var i = 0; i < health.TreatmentHistory.Count; i++)
        {
            var t = health.TreatmentHistory[i];
            if (t is null
                || (t.SourceId is not null && !IsBoundedNonWhitespace(t.SourceId, CheckpointProtocol.MaxSourceIdLength))
                || t.Target is < 1 or > 100
                || t.Roll is < 1 or > 100
                || t.HpBefore < 0
                || t.HpAfter < 0
                || t.HealedHp < 0
                || (t.OccurredAtUtc.HasValue && !IsUtc(t.OccurredAtUtc.Value)))
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }
        }

        for (var i = 0; i < health.DamageHistory.Count; i++)
        {
            if (!IsValidDamageEvent(health.DamageHistory[i]))
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }
        }

        if (health.LastDamageEvent is not null && !IsValidDamageEvent(health.LastDamageEvent))
        {
            return CheckpointErrorCode.InvalidEnvelope;
        }

        return null;
    }

    private static bool IsValidDamageEvent(HpDamageEventCheckpointRecord? item)
    {
        if (item is null
            || !IsBoundedNonWhitespace(item.EventKey, CheckpointProtocol.MaxEventKeyLength)
            || item.Damage <= 0)
        {
            return false;
        }

        if (item.ConCheck is not null)
        {
            var c = item.ConCheck;
            if (c.Roll is < 1 or > 100 || c.Target is < 0 or > 100)
            {
                return false;
            }
        }

        return true;
    }

    private static CheckpointErrorCode? ValidateCombatLoadout(CharacterCombatLoadoutCheckpointRecord? loadout)
    {
        if (loadout is null
            || !IsBoundedNonWhitespace(loadout.WeaponId, CheckpointProtocol.MaxIdentifierLength)
            || !IsBoundedNonWhitespace(loadout.WeaponLabel, CheckpointProtocol.MaxLabelLength)
            || loadout.FixedArmor < 0)
        {
            return CheckpointErrorCode.InvalidEnvelope;
        }

        if (!string.Equals(loadout.WeaponMode, CheckpointProtocol.SupportedWeaponMode, StringComparison.Ordinal))
        {
            return CheckpointErrorCode.UnsupportedCombatState;
        }

        try
        {
            var parsed = DiceExpressionParser.Parse(loadout.DamageExpression);
            if (!string.Equals(parsed.Text, loadout.DamageExpression, StringComparison.Ordinal))
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }
        }
        catch (DiceExpressionRuleException)
        {
            return CheckpointErrorCode.InvalidEnvelope;
        }

        return null;
    }

    private static CheckpointErrorCode? ValidateCharacterSheets(
        CharacterSheetsCheckpointSection section,
        HashSet<Guid> memberIds,
        Dictionary<Guid, Guid> characterOwners)
    {
        if (section.Sheets.Count > CheckpointProtocol.MaxCharacterSheets)
        {
            return CheckpointErrorCode.InvalidEnvelope;
        }

        var seenCharacters = new HashSet<Guid>();
        var seenOwners = new HashSet<Guid>();
        for (var i = 0; i < section.Sheets.Count; i++)
        {
            var sheet = section.Sheets[i];
            if (sheet is null)
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }

            if (sheet.SheetSchemaVersion != 1)
            {
                return CheckpointErrorCode.UnsupportedSchemaVersion;
            }

            if (!string.Equals(sheet.System, CheckpointProtocol.SupportedSheetSystem, StringComparison.Ordinal))
            {
                return CheckpointErrorCode.UnsupportedRuntimeState;
            }

            if (sheet.CharacterId == Guid.Empty
                || sheet.OwnerPlayerId == Guid.Empty
                || sheet.CharacterId == sheet.OwnerPlayerId
                || !memberIds.Contains(sheet.OwnerPlayerId)
                || !characterOwners.TryGetValue(sheet.CharacterId, out var expectedOwner)
                || expectedOwner != sheet.OwnerPlayerId
                || !seenCharacters.Add(sheet.CharacterId)
                || !seenOwners.Add(sheet.OwnerPlayerId))
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }

            if (sheet.Profile is null
                || !IsBoundedNonWhitespace(sheet.Profile.Name, CheckpointProtocol.MaxNameLength)
                || sheet.Profile.Age is < 1 or > 120
                || sheet.Profile.Background is null
                || sheet.Profile.Background.Length > CheckpointProtocol.MaxBackgroundLength)
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }

            if (sheet.CreationMethod is not CheckpointProtocol.CreationMethodPointBuy480
                and not CheckpointProtocol.CreationMethodCoc5)
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }

            var attr = sheet.Attributes;
            if (attr is null
                || !IsAttributeInRange(attr.Str)
                || !IsAttributeInRange(attr.Con)
                || !IsAttributeInRange(attr.Siz)
                || !IsAttributeInRange(attr.Dex)
                || !IsAttributeInRange(attr.App)
                || !IsAttributeInRange(attr.Int)
                || !IsAttributeInRange(attr.Pow)
                || !IsAttributeInRange(attr.Edu))
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }

            var expectedInitialHp = (attr.Con + attr.Siz) / 10;
            if (expectedInitialHp < 1
                || sheet.InitialHp != expectedInitialHp
                || sheet.InitialSan != attr.Pow
                || sheet.Luck is < 0 or > 100
                || sheet.OccupationPointsTotal is < 0 or > 2000
                || sheet.InterestPointsTotal is < 0 or > 2000
                || !IsAsciiIdentifier(sheet.OccupationId, CheckpointProtocol.MaxIdentifierLength)
                || !IsAsciiIdentifier(sheet.OccupationFormulaId, CheckpointProtocol.MaxIdentifierLength)
                || !IsBoundedNonWhitespace(sheet.CreationProvenance, CheckpointProtocol.MaxIdentifierLength))
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }

            if (sheet.OccupationChoices.Count > CheckpointProtocol.MaxOccupationChoicesPerSheet
                || sheet.Allocations.Count > CheckpointProtocol.MaxSkillAllocationsPerSheet
                || sheet.ComputedSkills.Count > CheckpointProtocol.MaxComputedSkillsPerSheet)
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }

            for (var c = 0; c < sheet.OccupationChoices.Count; c++)
            {
                if (!IsAsciiIdentifier(sheet.OccupationChoices[c], CheckpointProtocol.MaxIdentifierLength))
                {
                    return CheckpointErrorCode.InvalidEnvelope;
                }
            }

            var allocatedSkills = new HashSet<string>(StringComparer.Ordinal);
            for (var a = 0; a < sheet.Allocations.Count; a++)
            {
                var alloc = sheet.Allocations[a];
                if (alloc is null
                    || !IsAsciiIdentifier(alloc.SkillId, CheckpointProtocol.MaxIdentifierLength)
                    || !allocatedSkills.Add(alloc.SkillId)
                    || alloc.OccupationPoints is < 0 or > 100
                    || alloc.InterestPoints is < 0 or > 100)
                {
                    return CheckpointErrorCode.InvalidEnvelope;
                }
            }

            foreach (var skill in sheet.ComputedSkills)
            {
                if (!IsAsciiIdentifier(skill.Key, CheckpointProtocol.MaxIdentifierLength)
                    || skill.Value is < 0 or > 100)
                {
                    return CheckpointErrorCode.InvalidEnvelope;
                }
            }
        }

        return null;
    }

    private static CheckpointErrorCode? ValidateScenarioProgress(ScenarioProgressCheckpointSection progress)
    {
        if (!IsAsciiIdentifier(progress.CurrentSceneId, CheckpointProtocol.MaxIdentifierLength)
            || progress.VisitedSceneIds.Count is < 1 or > CheckpointProtocol.MaxVisitedScenes
            || progress.CompletedSceneIds.Count > CheckpointProtocol.MaxCompletedScenes
            || progress.Flags.Count > CheckpointProtocol.MaxScenarioFlags
            || progress.Tension is < 0 or > 100
            || progress.Progress is < 0 or > 100)
        {
            return CheckpointErrorCode.InvalidEnvelope;
        }

        if (progress.EndingId is not null && !IsAsciiIdentifier(progress.EndingId, CheckpointProtocol.MaxIdentifierLength))
        {
            return CheckpointErrorCode.InvalidEnvelope;
        }

        var visitedSet = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < progress.VisitedSceneIds.Count; i++)
        {
            var sceneId = progress.VisitedSceneIds[i];
            if (!IsAsciiIdentifier(sceneId, CheckpointProtocol.MaxIdentifierLength)
                || !visitedSet.Add(sceneId))
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }
        }

        if (!visitedSet.Contains(progress.CurrentSceneId))
        {
            return CheckpointErrorCode.InvalidEnvelope;
        }

        var completedSet = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < progress.CompletedSceneIds.Count; i++)
        {
            var sceneId = progress.CompletedSceneIds[i];
            if (!IsAsciiIdentifier(sceneId, CheckpointProtocol.MaxIdentifierLength)
                || !completedSet.Add(sceneId)
                || !visitedSet.Contains(sceneId))
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }
        }

        foreach (var pair in progress.Flags)
        {
            if (!IsAsciiIdentifier(pair.Key, CheckpointProtocol.MaxIdentifierLength)
                || pair.Value is null
                || pair.Value.Length > CheckpointProtocol.MaxFlagValueLength)
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }
        }

        return null;
    }

    private static CheckpointErrorCode? ValidatePrivateKnowledge(
        PrivateKnowledgeCheckpointSection section,
        long envelopeGameRevision,
        HashSet<Guid> memberIds,
        Dictionary<Guid, Guid> characterOwners)
    {
        if (section.InvestigationAttempts.Count > CheckpointProtocol.MaxInvestigationAttempts
            || section.AdditionalOwnerClues.Count > CheckpointProtocol.MaxAdditionalOwnerClues)
        {
            return CheckpointErrorCode.InvalidEnvelope;
        }

        var seenPlayerActions = new HashSet<(Guid PlayerId, string ActionId)>();
        for (var i = 0; i < section.InvestigationAttempts.Count; i++)
        {
            var attempt = section.InvestigationAttempts[i];
            if (attempt is null
                || attempt.PlayerId == Guid.Empty
                || attempt.CharacterId == Guid.Empty
                || !memberIds.Contains(attempt.PlayerId)
                || !characterOwners.TryGetValue(attempt.CharacterId, out var expectedOwner)
                || expectedOwner != attempt.PlayerId
                || !IsAsciiIdentifier(attempt.ActionId, CheckpointProtocol.MaxIdentifierLength)
                || !seenPlayerActions.Add((attempt.PlayerId, attempt.ActionId))
                || attempt.GameRevision <= 0
                || attempt.GameRevision > envelopeGameRevision
                || !IsUtc(attempt.CreatedAtUtc)
                || attempt.Check is null)
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }

            var checkError = ValidateGameCheck(attempt.Check, envelopeGameRevision, memberIds, characterOwners);
            if (checkError is not null)
            {
                return checkError;
            }

            if (attempt.Check.PlayerId != attempt.PlayerId
                || attempt.Check.CharacterId != attempt.CharacterId
                || attempt.Check.GameRevision != attempt.GameRevision)
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }

            if (attempt.DiscoveredClue is not null)
            {
                var clue = attempt.DiscoveredClue;
                if (!IsAsciiIdentifier(clue.ClueId, CheckpointProtocol.MaxIdentifierLength)
                    || !IsBoundedNonWhitespace(clue.Title, CheckpointProtocol.MaxClueTitleLength)
                    || !IsBoundedNonWhitespace(clue.Text, CheckpointProtocol.MaxClueTextLength)
                    || clue.SourceCheckId != attempt.Check.CheckId
                    || clue.GameRevision != attempt.GameRevision
                    || !IsUtc(clue.DiscoveredAtUtc))
                {
                    return CheckpointErrorCode.InvalidEnvelope;
                }
            }
        }

        var seenOwnerClues = new HashSet<(Guid OwnerPlayerId, string ClueId)>();
        for (var i = 0; i < section.AdditionalOwnerClues.Count; i++)
        {
            var clue = section.AdditionalOwnerClues[i];
            if (clue is null
                || clue.OwnerPlayerId == Guid.Empty
                || clue.CharacterId == Guid.Empty
                || !memberIds.Contains(clue.OwnerPlayerId)
                || !characterOwners.TryGetValue(clue.CharacterId, out var expectedOwner)
                || expectedOwner != clue.OwnerPlayerId
                || !IsAsciiIdentifier(clue.SceneId, CheckpointProtocol.MaxIdentifierLength)
                || !IsAsciiIdentifier(clue.ClueId, CheckpointProtocol.MaxIdentifierLength)
                || !seenOwnerClues.Add((clue.OwnerPlayerId, clue.ClueId))
                || !IsBoundedNonWhitespace(clue.Title, CheckpointProtocol.MaxClueTitleLength)
                || !IsBoundedNonWhitespace(clue.Text, CheckpointProtocol.MaxClueTextLength)
                || (clue.SourceCheckId.HasValue && clue.SourceCheckId.Value == Guid.Empty)
                || clue.GameRevision <= 0
                || clue.GameRevision > envelopeGameRevision
                || !IsUtc(clue.DiscoveredAtUtc))
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }
        }

        return null;
    }

    private static CheckpointErrorCode? ValidatePublicNarration(
        PublicNarrationCheckpointSection section,
        long envelopeGameRevision)
    {
        if (section.Sequence < 0 || section.Entries.Count > CheckpointProtocol.MaxNarrativeEntries)
        {
            return CheckpointErrorCode.InvalidEnvelope;
        }

        if (section.Entries.Count == 0)
        {
            return null;
        }

        var seenRequests = new HashSet<Guid>();
        for (var i = 0; i < section.Entries.Count; i++)
        {
            var entry = section.Entries[i];
            if (entry is null
                || entry.Sequence <= 0
                || entry.RequestId == Guid.Empty
                || !seenRequests.Add(entry.RequestId)
                || entry.BaseRevision <= 0
                || entry.BaseRevision > envelopeGameRevision
                || !IsBoundedNonWhitespace(entry.Narrative, CheckpointProtocol.MaxNarrativeLength))
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }

            if (i > 0 && entry.Sequence != section.Entries[i - 1].Sequence + 1)
            {
                return CheckpointErrorCode.InvalidEnvelope;
            }
        }

        if (section.Entries[^1].Sequence != section.Sequence)
        {
            return CheckpointErrorCode.InvalidEnvelope;
        }

        return null;
    }

    private static CheckpointErrorCode? ValidateGameCheck(
        GameCheckCheckpointRecord check,
        long envelopeGameRevision,
        HashSet<Guid> memberIds,
        Dictionary<Guid, Guid> characterOwners)
    {
        if (check.CheckId == Guid.Empty
            || check.PlayerId == Guid.Empty
            || check.CharacterId == Guid.Empty
            || !memberIds.Contains(check.PlayerId)
            || !characterOwners.TryGetValue(check.CharacterId, out var expectedOwner)
            || expectedOwner != check.PlayerId
            || !IsBoundedNonWhitespace(check.CheckKey, CheckpointProtocol.MaxIdentifierLength)
            || check.Target is < 1 or > 100
            || check.Roll is < 1 or > 100
            || !ValidSuccessLevels.Contains(check.SuccessLevel)
            || check.GameRevision <= 0
            || check.GameRevision > envelopeGameRevision
            || !IsUtc(check.CreatedAtUtc))
        {
            return CheckpointErrorCode.InvalidEnvelope;
        }

        return null;
    }

    private static bool IsAttributeInRange(int value) => value is >= 1 and <= 100;

    private static bool IsBoundedNonWhitespace(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maxLength;

    private static bool IsSafeHttpsEndpoint(string? endpoint)
    {
        if (!IsBoundedNonWhitespace(endpoint, CheckpointProtocol.MaxEndpointLength))
        {
            return false;
        }

        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrEmpty(uri.UserInfo)
            && !string.IsNullOrWhiteSpace(uri.Host);
    }
}
