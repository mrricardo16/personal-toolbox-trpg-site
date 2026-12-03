using System.Text;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Persistence;
using Trpg.Multiplayer.Api.Rooms;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Persistence;

public sealed class CheckpointCodecAndAdapterTests
{
    [Fact]
    public void CaptureEncodeDecodeRestore_PreservesFullRepresentableCanonicalStateLosslessly()
    {
        var scenarioRef = new CheckpointScenarioRef(
            "harbor-warehouse",
            version: 2,
            PersistenceTestSamples.SampleScenarioSha256);
        var bundle = PersistenceTestSamples.CreateCanonicalBundle(
            includeCharacterSheets: true,
            scenarioRef: scenarioRef);

        var capture = CanonicalCheckpointAdapter.Capture(bundle.CaptureInput);
        Assert.True(capture.IsSuccess);
        Assert.NotNull(capture.Value);

        var encode1 = CheckpointCodec.Encode(capture.Value);
        var encode2 = CheckpointCodec.Encode(capture.Value);
        Assert.True(encode1.IsSuccess);
        Assert.True(encode2.IsSuccess);
        Assert.Equal(encode1.Value!.PayloadSha256, encode2.Value!.PayloadSha256);
        Assert.True(encode1.Value.AsSpan().SequenceEqual(encode2.Value.AsSpan()));

        var decoded = CheckpointCodec.DecodeAndVerify(encode1.Value.AsSpan(), encode1.Value.PayloadSha256);
        Assert.True(decoded.IsSuccess);
        Assert.NotNull(decoded.Value);

        var restored = CanonicalCheckpointAdapter.Restore(decoded.Value);
        Assert.True(restored.IsSuccess);
        Assert.NotNull(restored.Value);

        var state = restored.Value!;
        Assert.Equal(bundle.CampaignId, state.CampaignId);
        Assert.Equal(1, state.CheckpointRevision);
        Assert.NotNull(state.ScenarioRef);
        Assert.Equal("harbor-warehouse", state.ScenarioRef!.ScenarioId);
        Assert.Equal(2, state.ScenarioRef.Version);
        Assert.Equal(PersistenceTestSamples.SampleScenarioSha256, state.ScenarioRef.ContentSha256);

        // Room membership preserved; transient connection status & credential presence reset safely.
        Assert.Equal(bundle.Room.RoomId, state.Room.RoomId);
        Assert.Equal(bundle.Room.HostPlayerId, state.Room.HostPlayerId);
        Assert.Equal(bundle.Room.MaxPlayers, state.Room.MaxPlayers);
        Assert.Equal(bundle.Room.Status, state.Room.Status);
        Assert.Equal(bundle.Room.Revision, state.Room.Revision);
        Assert.Equal(bundle.Room.Players.Count, state.Room.Players.Count);
        for (var i = 0; i < bundle.Room.Players.Count; i++)
        {
            Assert.Equal(bundle.Room.Players[i].PlayerId, state.Room.Players[i].PlayerId);
            Assert.Equal(bundle.Room.Players[i].Nickname, state.Room.Players[i].Nickname);
            Assert.Equal(bundle.Room.Players[i].IsHost, state.Room.Players[i].IsHost);
            Assert.Equal(bundle.Room.Players[i].IsReady, state.Room.Players[i].IsReady);
            Assert.False(state.Room.Players[i].IsConnected);
        }

        Assert.NotNull(state.Room.AiConfiguration);
        Assert.Equal(RoomAiProviders.DeepSeek, state.Room.AiConfiguration!.Provider);
        Assert.Equal(RoomAiProviders.DeepSeekEndpoint, state.Room.AiConfiguration.Endpoint);
        Assert.Equal("deepseek-chat", state.Room.AiConfiguration.Model);
        Assert.False(state.Room.AiConfiguration.CredentialPresent);

        // Canonical game state preserved losslessly.
        Assert.Equal(bundle.GameState.RoomId, state.GameState.RoomId);
        Assert.Equal(bundle.GameState.Revision, state.GameState.Revision);
        Assert.Equal(bundle.GameState.Status, state.GameState.Status);
        Assert.Null(state.GameState.Combat);
        Assert.Equal(2, state.GameState.Characters.Count);

        var restoredCharA = state.GameState.Characters[0];
        Assert.Equal(bundle.CharAId, restoredCharA.CharacterId);
        Assert.Equal(bundle.PlayerAId, restoredCharA.OwnerPlayerId);
        Assert.NotEqual(restoredCharA.CharacterId, restoredCharA.OwnerPlayerId);
        Assert.Equal("林晚", restoredCharA.Name);
        Assert.Equal(70, restoredCharA.CheckValues["spotHidden"]);
        Assert.Equal(1, restoredCharA.Health.CurrentHp);
        Assert.Equal(12, restoredCharA.Health.MaxHp);
        Assert.Equal(60, restoredCharA.Health.Con);
        Assert.True(restoredCharA.Health.MajorWound);
        Assert.False(restoredCharA.Health.Unconscious);
        Assert.NotNull(restoredCharA.Health.Stabilized);
        Assert.Equal("successful_first_aid", restoredCharA.Health.Stabilized!.Reason);
        Assert.Equal(55, restoredCharA.Health.Stabilized.FirstAidTarget);
        Assert.Equal(28, restoredCharA.Health.Stabilized.FirstAidRoll);
        Assert.Single(restoredCharA.Health.TreatmentHistory);
        Assert.Single(restoredCharA.Health.History);
        Assert.NotNull(restoredCharA.Health.LastDamageEvent);
        Assert.Equal("dmg-warehouse-01", restoredCharA.Health.LastDamageEvent!.EventKey);
        Assert.Equal("brass-knuckles", restoredCharA.CombatLoadout.Weapon.WeaponId);
        Assert.Equal("1d3+1", restoredCharA.CombatLoadout.Weapon.Damage.Text);
        Assert.Equal(1, restoredCharA.CombatLoadout.FixedArmor);

        var restoredCharB = state.GameState.Characters[1];
        Assert.Equal(bundle.CharBId, restoredCharB.CharacterId);
        Assert.Equal(bundle.PlayerBId, restoredCharB.OwnerPlayerId);
        Assert.True(restoredCharB.Health.Dying);
        Assert.NotNull(restoredCharB.Health.DyingEpisode);
        Assert.Equal(2, restoredCharB.Health.DyingEpisode!.NextRoundOrdinal);
        Assert.True(restoredCharB.Health.DyingEpisode.RoundChecksManaged);
        Assert.Single(restoredCharB.Health.DyingEpisode.Checks);
        Assert.Equal(35, restoredCharB.Health.DyingEpisode.Checks[0].Roll);

        // LastCheck preserved.
        Assert.NotNull(state.GameState.LastCheck);
        Assert.Equal(bundle.GameState.LastCheck!.CheckId, state.GameState.LastCheck!.CheckId);
        Assert.Equal(bundle.GameState.LastCheck.Roll, state.GameState.LastCheck.Roll);

        // Private investigation attempts & exact ownership preserved.
        Assert.Equal(InvestigationDefinition.LoadingBaySceneId, state.GameState.Investigation.SceneId);
        Assert.Equal(2, state.GameState.Investigation.Attempts.Count);
        var playerAProjection = GameProjection.Build(state.GameState, bundle.PlayerAId, isHost: false);
        var playerBProjection = GameProjection.Build(state.GameState, bundle.PlayerBId, isHost: false);
        var hostProjection = GameProjection.Build(state.GameState, bundle.HostPlayerId, isHost: true);

        Assert.NotNull(playerAProjection.Investigation);
        var playerAClue = Assert.Single(playerAProjection.Investigation!.DiscoveredClues);
        Assert.Equal(InvestigationDefinition.ShippingNoteClueId, playerAClue.ClueId);
        Assert.NotNull(playerBProjection.Investigation);
        Assert.Empty(playerBProjection.Investigation!.DiscoveredClues);
        Assert.Null(hostProjection.Investigation);

        // Public narration history preserved with exact sequence boundary & entries.
        Assert.Equal(bundle.NarrativeHistory.RoomId, state.NarrativeHistory.RoomId);
        Assert.Equal(bundle.NarrativeHistory.Sequence, state.NarrativeHistory.Sequence);
        Assert.Equal(bundle.NarrativeHistory.Entries.Count, state.NarrativeHistory.Entries.Count);
        for (var i = 0; i < bundle.NarrativeHistory.Entries.Count; i++)
        {
            Assert.Equal(bundle.NarrativeHistory.Entries[i], state.NarrativeHistory.Entries[i]);
        }

        // Character sheet section preserved.
        var sheet = Assert.Single(state.CharacterSheets.Sheets);
        Assert.Equal(bundle.CharAId, sheet.CharacterId);
        Assert.Equal(bundle.PlayerAId, sheet.OwnerPlayerId);
        Assert.Equal(12, sheet.InitialHp);
        Assert.Equal(65, sheet.InitialSan);
        Assert.Equal(70, sheet.ComputedSkills["spot_hidden"]);
    }

    [Fact]
    public void EncodedPayload_ExcludesCredentialsTokensConnectionIdsAndTransientFlags()
    {
        var bundle = PersistenceTestSamples.CreateCanonicalBundle(includeCharacterSheets: true);
        var captured = CanonicalCheckpointAdapter.Capture(bundle.CaptureInput);
        Assert.True(captured.IsSuccess);

        var encoded = CheckpointCodec.Encode(captured.Value);
        Assert.True(encoded.IsSuccess);
        var json = Encoding.UTF8.GetString(encoded.Value!.ToByteArray());

        Assert.DoesNotContain("apiKey", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("credential", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("bearer", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sessionToken", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("inviteCode", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("connectionId", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("isConnected", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("rawResponse", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("inFlight", json, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    public void Capture_AnyCombatOrPendingCombatState_FailsClosedWithUnsupportedCombatState(
        bool combatActive,
        bool pendingExchange,
        bool pendingDamage)
    {
        var bundle = PersistenceTestSamples.CreateCanonicalBundle(
            includeCombat: true,
            combatActive: combatActive,
            combatPendingExchange: pendingExchange,
            combatPendingDamage: pendingDamage);

        var result = CanonicalCheckpointAdapter.Capture(bundle.CaptureInput);

        Assert.False(result.IsSuccess);
        Assert.Equal(CheckpointErrorCode.UnsupportedCombatState, result.Error);
        Assert.Equal(CheckpointErrorCodes.UnsupportedCombatState, result.ErrorCode);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Capture_InFlightAiOrPendingNarrativeDeclarations_FailsClosed(
        bool hasInFlightAi,
        bool hasPendingDeclarations)
    {
        var bundle = PersistenceTestSamples.CreateCanonicalBundle();
        var input = new CanonicalCheckpointCaptureInput(
            bundle.CampaignId,
            checkpointRevision: 1,
            PersistenceTestSamples.BaseUtc,
            PersistenceTestSamples.BaseUtc.AddMinutes(1),
            bundle.Room,
            bundle.GameState,
            bundle.NarrativeHistory,
            hasInFlightAiOperation: hasInFlightAi,
            hasPendingNarrativeDeclarations: hasPendingDeclarations);

        var result = CanonicalCheckpointAdapter.Capture(input);

        Assert.False(result.IsSuccess);
        Assert.Equal(CheckpointErrorCode.UnsupportedRuntimeState, result.Error);
        Assert.Equal(CheckpointErrorCodes.UnsupportedRuntimeState, result.ErrorCode);
    }

    [Fact]
    public void Restore_UnsupportedCombatStateOrUnrecognizedSceneOrAdditionalClues_FailsClosedWithoutSilentLoss()
    {
        // 1. Payload claiming combatStateKind = "active" fails closed on decode.
        var valid = PersistenceTestSamples.CreateValidEnvelope();
        var encoded = CheckpointCodec.Encode(valid);
        Assert.True(encoded.IsSuccess);
        var activeCombatJson = Encoding.UTF8.GetString(encoded.Value!.ToByteArray())
            .Replace("\"combatStateKind\":\"none\"", "\"combatStateKind\":\"active\"", StringComparison.Ordinal);
        var activeCombatBytes = Encoding.UTF8.GetBytes(activeCombatJson);
        var activeCombatDecoded = CheckpointCodec.DecodeAndVerify(
            activeCombatBytes,
            CheckpointCodec.ComputeSha256Hex(activeCombatBytes));
        Assert.False(activeCombatDecoded.IsSuccess);
        Assert.Equal(CheckpointErrorCode.UnsupportedCombatState, activeCombatDecoded.Error);

        // 2. Envelope with custom Phase 4A scene ID succeeds in codec but fails closed in legacy runtime adapter.
        var customSceneEnvelope = PersistenceTestSamples.CreateValidEnvelope(
            scenarioRef: new CheckpointScenarioRef("custom-case", 1, PersistenceTestSamples.SampleScenarioSha256),
            customSceneId: "lighthouse-top");
        var customSceneEncoded = CheckpointCodec.Encode(customSceneEnvelope);
        Assert.True(customSceneEncoded.IsSuccess);
        var customSceneRestore = CanonicalCheckpointAdapter.Restore(customSceneEnvelope);
        Assert.False(customSceneRestore.IsSuccess);
        Assert.Equal(CheckpointErrorCode.UnsupportedRuntimeState, customSceneRestore.Error);

        // 3. Envelope with additional Phase 4A owner clues fails closed in legacy restore unless explicitly opted in.
        var baseBundle = PersistenceTestSamples.CreateCanonicalBundle();
        var extraClue = new OwnerPrivateClueCheckpointRecord(
            baseBundle.PlayerAId,
            baseBundle.CharAId,
            InvestigationDefinition.LoadingBaySceneId,
            "hidden-ledger",
            "秘密账本",
            "记录了走私船的真实航线。",
            sourceCheckId: null,
            gameRevision: 5,
            discoveredAtUtc: PersistenceTestSamples.BaseUtc.AddMinutes(4));
        var extraClueInput = new CanonicalCheckpointCaptureInput(
            baseBundle.CampaignId,
            checkpointRevision: 1,
            PersistenceTestSamples.BaseUtc,
            PersistenceTestSamples.BaseUtc.AddMinutes(5),
            baseBundle.Room,
            baseBundle.GameState,
            baseBundle.NarrativeHistory,
            additionalOwnerClues: [extraClue]);
        var extraClueEnvelope = CanonicalCheckpointAdapter.Capture(extraClueInput);
        Assert.True(extraClueEnvelope.IsSuccess);

        var strictRestore = CanonicalCheckpointAdapter.Restore(extraClueEnvelope.Value, allowAdditionalOwnerClues: false);
        Assert.False(strictRestore.IsSuccess);
        Assert.Equal(CheckpointErrorCode.UnsupportedRuntimeState, strictRestore.Error);

        var optInRestore = CanonicalCheckpointAdapter.Restore(extraClueEnvelope.Value, allowAdditionalOwnerClues: true);
        Assert.True(optInRestore.IsSuccess);
        Assert.Single(optInRestore.Value!.AdditionalOwnerClues);
    }

    [Fact]
    public void Validator_RejectsOwnershipViolationsAndPlayerCharacterCollision()
    {
        var valid = PersistenceTestSamples.CreateValidEnvelope(includeCharacterSheets: true);
        var char0 = valid.CanonicalGame.Characters[0];
        var char1 = valid.CanonicalGame.Characters[1];

        // 1. CharacterId == OwnerPlayerId rejected.
        var sameIdChar = new CanonicalCharacterCheckpointRecord(
            char0.OwnerPlayerId,
            char0.OwnerPlayerId,
            char0.Name,
            char0.CheckValues,
            char0.Health,
            char0.CombatLoadout);
        var sameIdEnvelope = ReplaceCharacters(valid, [sameIdChar, char1]);
        Assert.Equal(CheckpointErrorCode.InvalidEnvelope, CheckpointValidator.Validate(sameIdEnvelope));

        // 2. CharacterId collides with another room member's PlayerId rejected.
        var crossMemberChar = new CanonicalCharacterCheckpointRecord(
            valid.RoomMembership.HostPlayerId,
            char0.OwnerPlayerId,
            char0.Name,
            char0.CheckValues,
            char0.Health,
            char0.CombatLoadout);
        var crossMemberEnvelope = ReplaceCharacters(valid, [crossMemberChar, char1]);
        Assert.Equal(CheckpointErrorCode.InvalidEnvelope, CheckpointValidator.Validate(crossMemberEnvelope));

        // 3. OwnerPlayerId not a member of RoomMembership rejected.
        var strangerOwnerChar = new CanonicalCharacterCheckpointRecord(
            char0.CharacterId,
            Guid.NewGuid(),
            char0.Name,
            char0.CheckValues,
            char0.Health,
            char0.CombatLoadout);
        var strangerEnvelope = ReplaceCharacters(valid, [strangerOwnerChar, char1]);
        Assert.Equal(CheckpointErrorCode.InvalidEnvelope, CheckpointValidator.Validate(strangerEnvelope));

        // 4. Private knowledge attempt claiming another player's character rejected.
        var attempt0 = valid.PrivateKnowledge.InvestigationAttempts[0];
        var forgedAttempt = new InvestigationAttemptCheckpointRecord(
            char1.OwnerPlayerId,
            char0.CharacterId,
            attempt0.ActionId,
            new GameCheckCheckpointRecord(
                attempt0.Check.CheckId,
                char1.OwnerPlayerId,
                char0.CharacterId,
                attempt0.Check.CheckKey,
                attempt0.Check.Target,
                attempt0.Check.Roll,
                attempt0.Check.SuccessLevel,
                attempt0.Check.Passed,
                attempt0.Check.GameRevision,
                attempt0.Check.CreatedAtUtc),
            attempt0.GameRevision,
            attempt0.DiscoveredClue,
            attempt0.CreatedAtUtc);
        var forgedKnowledgeEnvelope = new CheckpointEnvelope(
            valid.SchemaVersion,
            valid.CampaignId,
            valid.RoomId,
            valid.CheckpointRevision,
            valid.GameRevision,
            valid.RoomRevision,
            valid.CreatedAtUtc,
            valid.UpdatedAtUtc,
            valid.ScenarioRef,
            valid.RoomMembership,
            valid.CanonicalGame,
            valid.CharacterSheets,
            valid.ScenarioProgress,
            new PrivateKnowledgeCheckpointSection(
                CheckpointProtocol.PrivateKnowledgeSectionVersion,
                [forgedAttempt]),
            valid.PublicNarration);
        Assert.Equal(CheckpointErrorCode.InvalidEnvelope, CheckpointValidator.Validate(forgedKnowledgeEnvelope));

        // 5. Endpoint with embedded URL userinfo credentials rejected.
        var unsafeRoom = new RoomMembershipCheckpointSection(
            valid.RoomMembership.SectionVersion,
            valid.RoomMembership.RoomId,
            valid.RoomMembership.HostPlayerId,
            valid.RoomMembership.MaxPlayers,
            valid.RoomMembership.Status,
            valid.RoomMembership.RoomRevision,
            valid.RoomMembership.CreatedAtUtc,
            valid.RoomMembership.Players,
            new RoomAiConfigurationCheckpointRecord(
                RoomAiProviders.DeepSeek,
                "https://user:secret-token@api.deepseek.com/v1/chat/completions",
                "deepseek-chat"));
        var unsafeEndpointEnvelope = new CheckpointEnvelope(
            valid.SchemaVersion,
            valid.CampaignId,
            valid.RoomId,
            valid.CheckpointRevision,
            valid.GameRevision,
            valid.RoomRevision,
            valid.CreatedAtUtc,
            valid.UpdatedAtUtc,
            valid.ScenarioRef,
            unsafeRoom,
            valid.CanonicalGame,
            valid.CharacterSheets,
            valid.ScenarioProgress,
            valid.PrivateKnowledge,
            valid.PublicNarration);
        Assert.Equal(CheckpointErrorCode.InvalidEnvelope, CheckpointValidator.Validate(unsafeEndpointEnvelope));
    }

    [Fact]
    public void Codec_StrictParsing_RejectsUnknownFieldsDuplicateKeysStringNumbersUnknownSchemaAndOversizedPayload()
    {
        var valid = PersistenceTestSamples.CreateValidEnvelope();
        var encoded = CheckpointCodec.Encode(valid);
        Assert.True(encoded.IsSuccess);
        var validJson = Encoding.UTF8.GetString(encoded.Value!.ToByteArray());

        // Unknown injected credential field rejected.
        var injectedFieldJson = validJson.Insert(1, "\"apiKey\":\"sk-secret-123\",");
        Assert.Equal(
            CheckpointErrorCode.InvalidPayload,
            CheckpointCodec.Decode(Encoding.UTF8.GetBytes(injectedFieldJson)).Error);

        // Duplicate field rejected.
        var duplicateFieldJson = validJson.Replace(
            "\"schemaVersion\":1,",
            "\"schemaVersion\":1,\"schemaVersion\":1,",
            StringComparison.Ordinal);
        Assert.Equal(
            CheckpointErrorCode.InvalidPayload,
            CheckpointCodec.Decode(Encoding.UTF8.GetBytes(duplicateFieldJson)).Error);

        // String-encoded integer rejected.
        var stringNumberJson = validJson.Replace(
            "\"checkpointRevision\":1,",
            "\"checkpointRevision\":\"1\",",
            StringComparison.Ordinal);
        Assert.Equal(
            CheckpointErrorCode.InvalidPayload,
            CheckpointCodec.Decode(Encoding.UTF8.GetBytes(stringNumberJson)).Error);

        // Trailing data rejected.
        var trailingJson = validJson + "{}";
        Assert.Equal(
            CheckpointErrorCode.InvalidPayload,
            CheckpointCodec.Decode(Encoding.UTF8.GetBytes(trailingJson)).Error);

        // Unknown schemaVersion fails closed with UnsupportedSchemaVersion.
        var futureSchemaJson = validJson.Replace(
            "\"schemaVersion\":1,",
            "\"schemaVersion\":2,",
            StringComparison.Ordinal);
        Assert.Equal(
            CheckpointErrorCode.UnsupportedSchemaVersion,
            CheckpointCodec.Decode(Encoding.UTF8.GetBytes(futureSchemaJson)).Error);

        // Oversized payload fails closed with PayloadTooLarge.
        var oversized = new byte[CheckpointProtocol.MaxPayloadBytes + 1];
        Array.Fill(oversized, (byte)' ');
        Assert.Equal(CheckpointErrorCode.PayloadTooLarge, CheckpointCodec.Decode(oversized).Error);
    }

    [Fact]
    public void DefensiveImmutability_MutatingCallerCollectionsDoesNotAlterEnvelope()
    {
        var checkValues = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["spotHidden"] = 65
        };
        var flags = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["door"] = "locked"
        };
        var visited = new List<string> { "warehouse-office" };

        var charRecord = new CanonicalCharacterCheckpointRecord(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "调查员",
            checkValues,
            new CharacterHealthCheckpointRecord(10, 10, 50, false, false, null, null, null, [], [], null),
            new CharacterCombatLoadoutCheckpointRecord("unarmed", "徒手", "1d3", true, CheckpointProtocol.SupportedWeaponMode, 0));

        var scenarioProgress = new ScenarioProgressCheckpointSection(
            CheckpointProtocol.ScenarioProgressSectionVersion,
            "warehouse-office",
            visited,
            [],
            flags,
            tension: 0,
            progress: 0,
            endingId: null);

        // Mutate caller-owned collections after construction.
        checkValues["spotHidden"] = 1;
        checkValues["injected"] = 99;
        flags["door"] = "hacked";
        visited.Add("tampered-scene");

        Assert.Equal(65, charRecord.CheckValues["spotHidden"]);
        Assert.False(charRecord.CheckValues.ContainsKey("injected"));
        Assert.Equal("locked", scenarioProgress.Flags["door"]);
        Assert.Single(scenarioProgress.VisitedSceneIds);
    }

    [Fact]
    public void RecordToString_NeverExposesPayloadsCluesNarrativesEndpointsOrNicknames()
    {
        const string secretClueSentinel = "SECRET_CLUE_SENTINEL_9941";
        const string secretNarrativeSentinel = "SECRET_NARRATIVE_SENTINEL_8823";
        const string secretNicknameSentinel = "SECRET_NICKNAME_SENTINEL_7712";
        const string secretBackgroundSentinel = "SECRET_BACKGROUND_SENTINEL_6601";
        const string secretEndpointSentinel = "https://secret-endpoint-sentinel.example.com/v1/chat";

        var bundle = PersistenceTestSamples.CreateCanonicalBundle(includeCharacterSheets: true);
        var baseEnv = CanonicalCheckpointAdapter.Capture(bundle.CaptureInput).Value!;

        var players = new[]
        {
            new RoomMemberCheckpointRecord(bundle.HostPlayerId, secretNicknameSentinel, true, true),
            new RoomMemberCheckpointRecord(bundle.PlayerAId, "A", false, true),
            new RoomMemberCheckpointRecord(bundle.PlayerBId, "B", false, false)
        };
        var roomSection = new RoomMembershipCheckpointSection(
            1,
            baseEnv.RoomId,
            bundle.HostPlayerId,
            4,
            RoomStatus.Lobby,
            baseEnv.RoomRevision,
            baseEnv.CreatedAtUtc,
            players,
            new RoomAiConfigurationCheckpointRecord(RoomAiProviders.OpenAiCompatible, secretEndpointSentinel, "custom-model"));

        var sheet0 = baseEnv.CharacterSheets.Sheets[0];
        var sheetsSection = new CharacterSheetsCheckpointSection(
            1,
            [
                new CharacterSheetCheckpointRecord(
                    sheet0.CharacterId,
                    sheet0.OwnerPlayerId,
                    1,
                    sheet0.System,
                    new CharacterProfileCheckpointRecord(secretNicknameSentinel, 30, secretBackgroundSentinel),
                    sheet0.CreationMethod,
                    sheet0.Attributes,
                    sheet0.Luck,
                    sheet0.InitialHp,
                    sheet0.InitialSan,
                    sheet0.OccupationId,
                    sheet0.OccupationFormulaId,
                    sheet0.OccupationChoices,
                    sheet0.Allocations,
                    sheet0.ComputedSkills,
                    sheet0.OccupationPointsTotal,
                    sheet0.InterestPointsTotal,
                    sheet0.CreationProvenance)
            ]);

        var attempt0 = baseEnv.PrivateKnowledge.InvestigationAttempts[0];
        var privateSection = new PrivateKnowledgeCheckpointSection(
            1,
            [
                new InvestigationAttemptCheckpointRecord(
                    attempt0.PlayerId,
                    attempt0.CharacterId,
                    attempt0.ActionId,
                    attempt0.Check,
                    attempt0.GameRevision,
                    new DiscoveredClueCheckpointRecord(
                        "shipping-note",
                        "标题",
                        secretClueSentinel,
                        attempt0.Check.CheckId,
                        attempt0.GameRevision,
                        attempt0.CreatedAtUtc),
                    attempt0.CreatedAtUtc)
            ]);

        var narrationSection = new PublicNarrationCheckpointSection(
            1,
            1,
            [new PublicNarrationEntryCheckpointRecord(1, Guid.NewGuid(), baseEnv.GameRevision, secretNarrativeSentinel)]);

        var envelope = new CheckpointEnvelope(
            baseEnv.SchemaVersion,
            baseEnv.CampaignId,
            baseEnv.RoomId,
            baseEnv.CheckpointRevision,
            baseEnv.GameRevision,
            baseEnv.RoomRevision,
            baseEnv.CreatedAtUtc,
            baseEnv.UpdatedAtUtc,
            baseEnv.ScenarioRef,
            roomSection,
            baseEnv.CanonicalGame,
            sheetsSection,
            baseEnv.ScenarioProgress,
            privateSection,
            narrationSection);

        var encoded = CheckpointCodec.Encode(envelope);
        Assert.True(encoded.IsSuccess);

        var toStrings = new[]
        {
            envelope.ToString(),
            roomSection.ToString(),
            players[0].ToString(),
            roomSection.AiConfiguration!.ToString(),
            envelope.CanonicalGame.ToString(),
            envelope.CanonicalGame.Characters[0].ToString(),
            sheetsSection.ToString(),
            sheetsSection.Sheets[0].ToString(),
            sheetsSection.Sheets[0].Profile.ToString(),
            envelope.ScenarioProgress.ToString(),
            privateSection.ToString(),
            privateSection.InvestigationAttempts[0].ToString(),
            privateSection.InvestigationAttempts[0].DiscoveredClue!.ToString(),
            narrationSection.ToString(),
            narrationSection.Entries[0].ToString(),
            encoded.Value!.ToString(),
            encoded.ToString()
        };

        var sentinels = new[]
        {
            secretClueSentinel,
            secretNarrativeSentinel,
            secretNicknameSentinel,
            secretBackgroundSentinel,
            secretEndpointSentinel
        };

        foreach (var text in toStrings)
        {
            foreach (var sentinel in sentinels)
            {
                Assert.DoesNotContain(sentinel, text, StringComparison.Ordinal);
            }
        }
    }

    private static CheckpointEnvelope ReplaceCharacters(
        CheckpointEnvelope source,
        IReadOnlyList<CanonicalCharacterCheckpointRecord> characters) =>
        new(
            source.SchemaVersion,
            source.CampaignId,
            source.RoomId,
            source.CheckpointRevision,
            source.GameRevision,
            source.RoomRevision,
            source.CreatedAtUtc,
            source.UpdatedAtUtc,
            source.ScenarioRef,
            source.RoomMembership,
            new CanonicalGameCheckpointSection(
                source.CanonicalGame.SectionVersion,
                source.CanonicalGame.RoomId,
                source.CanonicalGame.GameRevision,
                source.CanonicalGame.Status,
                source.CanonicalGame.CreatedAtUtc,
                characters,
                source.CanonicalGame.LastCheck,
                source.CanonicalGame.CombatStateKind),
            CharacterSheetsCheckpointSection.Empty,
            source.ScenarioProgress,
            PrivateKnowledgeCheckpointSection.Empty,
            source.PublicNarration);
}
