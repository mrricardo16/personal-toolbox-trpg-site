using System.Text.Json;
using Trpg.Multiplayer.Api.Characters;
using Trpg.Multiplayer.Api.Gameplay;
using Trpg.Multiplayer.Api.Rooms;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Characters;

public sealed class CharacterMappingAndCodecTests
{
    private static readonly Guid RoomId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid OwnerPlayerId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    [Fact]
    public async Task RuntimeMapper_MapsSpotHiddenAndLowercaseAttributes_AndWorksWithUnmodifiedGameCoordinator()
    {
        var time = new FixedTestTimeProvider(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));
        var service = new Coc7CharacterCreationService(new Coc7RollTicketService(new SequenceDiceRoller(), time), time);
        var context = new CharacterCreationContext(RoomId, OwnerPlayerId);

        var validated = service.ValidateAndBuild(context, Coc7CharacterValidationTests.BuildValidPrivateInvestigatorPointBuyDraft()).Value!;

        var checkValues = CharacterRuntimeMapper.BuildRuntimeCheckValues(validated);
        Assert.Equal(80, checkValues["spotHidden"]);
        Assert.False(checkValues.ContainsKey("spot_hidden"));
        Assert.Equal(50, checkValues["str"]);
        Assert.Equal(50, checkValues["con"]);
        Assert.Equal(60, checkValues["siz"]);
        Assert.Equal(50, checkValues["dex"]);
        Assert.Equal(50, checkValues["app"]);
        Assert.Equal(70, checkValues["int"]);
        Assert.Equal(70, checkValues["pow"]);
        Assert.Equal(80, checkValues["edu"]);
        Assert.Equal(55, checkValues["luck"]);
        Assert.Equal(70, checkValues["library_use"]);
        Assert.Equal(60, checkValues["dodge"]);
        Assert.Equal(25, checkValues["fighting_brawl"]);
        Assert.Equal(20, checkValues["credit_rating"]);
        Assert.False(checkValues.ContainsKey("cthulhu_mythos")); // locked 0 omitted from 1..100 runtime CheckValues
        Assert.All(checkValues.Values, value => Assert.InRange(value, 1, 100));

        // Direct integration test against unmodified GameCoordinator
        var roomStore = new InMemoryRoomStore();
        var gameStore = new InMemoryGameStateStore();
        var roomCoordinator = new RoomCoordinator(roomStore);
        var hostPlayerId = Guid.NewGuid();
        var createdRoom = await roomCoordinator.CreateAsync(new CreateRoomCommand(hostPlayerId, "调查员房主", 4));
        Assert.True(createdRoom.IsSuccess);
        var room = createdRoom.Value!;

        var hostContext = new CharacterCreationContext(room.RoomId, hostPlayerId);
        var hostSheet = service.ValidateAndBuild(hostContext, Coc7CharacterValidationTests.BuildValidPrivateInvestigatorPointBuyDraft()).Value!;

        var gameCoordinator = new GameCoordinator(roomStore, gameStore);
        var initCommand = new InitializeGameCommand(
            room.RoomId,
            hostPlayerId,
            [CharacterRuntimeMapper.ToInitializeCharacterCommand(hostSheet)]);
        var initResult = await gameCoordinator.InitializeAsync(initCommand);
        Assert.True(initResult.IsSuccess);

        var runtimeCharacter = Assert.Single(initResult.Value!.Characters);
        Assert.NotEqual(Guid.Empty, runtimeCharacter.CharacterId);
        Assert.NotEqual(runtimeCharacter.OwnerPlayerId, runtimeCharacter.CharacterId);
        Assert.Equal(11, runtimeCharacter.Health.CurrentHp);
        Assert.Equal(11, runtimeCharacter.Health.MaxHp);
        Assert.Equal(50, runtimeCharacter.Health.Con);

        // Runtime HP mutation stays distinct from immutable creation sheet InitialHp
        var damaged = await gameCoordinator.ApplyDamageAsync(new ApplyDamageCommand(
            room.RoomId,
            runtimeCharacter.CharacterId,
            "evt-damage-1",
            Damage: 4));
        Assert.True(damaged.IsSuccess);
        Assert.Equal(7, damaged.Value!.Snapshot.Characters[0].Health!.CurrentHp);
        Assert.Equal(11, hostSheet.Derived.InitialHp);

        // Parent-assigned canonical identity validation on ToCharacterState
        Assert.Throws<ArgumentException>(() => CharacterRuntimeMapper.ToCharacterState(hostSheet, Guid.Empty));
        Assert.Throws<ArgumentException>(() => CharacterRuntimeMapper.ToCharacterState(hostSheet, hostSheet.OwnerPlayerId));

        var charStateA = CharacterRuntimeMapper.ToCharacterState(hostSheet, Guid.NewGuid());
        var charStateB = CharacterRuntimeMapper.ToCharacterState(hostSheet, Guid.NewGuid());
        Assert.NotEqual(charStateA.CharacterId, charStateB.CharacterId);
        Assert.Equal(hostSheet.OwnerPlayerId, charStateA.OwnerPlayerId);
    }

    [Fact]
    public void JsonCodec_ExportAndReimportPointBuy480_StripsDerivedAndOwnerFieldsAndValidatesAnew()
    {
        var time = new FixedTestTimeProvider(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));
        var service = new Coc7CharacterCreationService(new Coc7RollTicketService(new SequenceDiceRoller(), time), time);
        var context = new CharacterCreationContext(RoomId, OwnerPlayerId);

        var original = service.ValidateAndBuild(context, Coc7CharacterValidationTests.BuildValidPrivateInvestigatorPointBuyDraft()).Value!;
        var exportedJson = CharacterDraftJsonCodec.ExportDraftJson(original);

        Assert.DoesNotContain("ownerPlayerId", exportedJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("roomId", exportedJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("maxHp", exportedJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("currentHp", exportedJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("initialSan", exportedJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("coc5Selection", exportedJson, StringComparison.OrdinalIgnoreCase);

        var imported = CharacterDraftJsonCodec.ParseDraftJson(exportedJson);
        Assert.True(imported.IsSuccess);
        Assert.False(imported.Value!.ImportedFromLegacySp);

        var revalidated = service.ValidateAndBuild(context, imported.Value.Draft);
        Assert.True(revalidated.IsSuccess);
        Assert.Equal(original.Derived, revalidated.Value!.Derived);
        Assert.Equal(original.SkillPointPools, revalidated.Value.SkillPointPools);
    }

    [Fact]
    public void JsonCodec_ImportedCoc5DraftCannotBypassServerRollTicketPolicy()
    {
        var time = new FixedTestTimeProvider(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));
        var service = new Coc7CharacterCreationService(new Coc7RollTicketService(new SequenceDiceRoller(), time), time);
        var context = new CharacterCreationContext(RoomId, OwnerPlayerId);

        var forgedCoc5Draft = Coc7CharacterValidationTests.BuildValidPrivateInvestigatorPointBuyDraft() with
        {
            CreationMethod = CharacterSheetSchema.CreationMethodCoc5,
            Attributes = new Coc7Attributes(90, 90, 90, 90, 90, 90, 90, 90)
        };
        var json = CharacterDraftJsonCodec.ExportDraftJson(forgedCoc5Draft);
        var parsed = CharacterDraftJsonCodec.ParseDraftJson(json);
        Assert.True(parsed.IsSuccess);
        Assert.NotEmpty(parsed.Value!.Warnings);

        var validated = service.ValidateAndBuild(context, parsed.Value.Draft);
        Assert.False(validated.IsSuccess);
        Assert.Contains(validated.Errors, e => e.Code == CharacterValidationErrorCode.RollTicketRequired);
    }

    [Fact]
    public void JsonCodec_RejectsMalformedDangerousDuplicateSmuggledAndOversizedInputs()
    {
        Assert.Contains(
            CharacterDraftJsonCodec.ParseDraftJson("{not valid json").Errors,
            e => e.Code == CharacterValidationErrorCode.InvalidJsonPayload);

        Assert.Contains(
            CharacterDraftJsonCodec.ParseDraftJson("[]").Errors,
            e => e.Code == CharacterValidationErrorCode.InvalidJsonPayload);

        Assert.Contains(
            CharacterDraftJsonCodec.ParseDraftJson("{\"__proto__\":{},\"schemaVersion\":1}").Errors,
            e => e.Code == CharacterValidationErrorCode.DangerousJsonKey);

        Assert.Contains(
            CharacterDraftJsonCodec.ParseDraftJson("{\"schemaVersion\":1,\"schemaVersion\":1}").Errors,
            e => e.Code == CharacterValidationErrorCode.InvalidJsonPayload);

        var oversized = "{\"background\":\"" + new string('x', CharacterDraftJsonCodec.MaxJsonBytes + 10) + "\"}";
        Assert.Contains(
            CharacterDraftJsonCodec.ParseDraftJson(oversized).Errors,
            e => e.Code == CharacterValidationErrorCode.PayloadTooLarge);

        var validExport = CharacterDraftJsonCodec.ExportDraftJson(Coc7CharacterValidationTests.BuildValidPrivateInvestigatorPointBuyDraft());
        var smuggled = validExport.TrimEnd()[..^1] + ",\"ownerPlayerId\":\"44444444-4444-4444-4444-444444444444\"}";
        Assert.Contains(
            CharacterDraftJsonCodec.ParseDraftJson(smuggled).Errors,
            e => e.Code == CharacterValidationErrorCode.UnmappedJsonField);

        var smuggledHp = validExport.TrimEnd()[..^1] + ",\"currentHp\":99}";
        Assert.Contains(
            CharacterDraftJsonCodec.ParseDraftJson(smuggledHp).Errors,
            e => e.Code == CharacterValidationErrorCode.UnmappedJsonField);

        var stringAge = validExport.Replace("\"age\": 28", "\"age\": \"28\"", StringComparison.Ordinal);
        Assert.Contains(
            CharacterDraftJsonCodec.ParseDraftJson(stringAge).Errors,
            e => e.Code == CharacterValidationErrorCode.InvalidJsonPayload);
    }

    [Fact]
    public void JsonCodec_LegacySpConversion_ValidatesPointBuyAndBlocksLegacyCoc5Bypass()
    {
        var time = new FixedTestTimeProvider(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));
        var service = new Coc7CharacterCreationService(new Coc7RollTicketService(new SequenceDiceRoller(), time), time);
        var context = new CharacterCreationContext(RoomId, OwnerPlayerId);

        var legacyPointBuySave = JsonSerializer.Serialize(new
        {
            schemaVersion = 8,
            slotName = "旧单人存档",
            state = new
            {
                character = new
                {
                    system = "coc7",
                    name = "林婉清",
                    age = 26,
                    background = "单人旧卡转换测试。",
                    creationMethod = "pointbuy480",
                    hp = 999,
                    maxHp = 999,
                    san = 1,
                    maxSan = 99,
                    luck = 55,
                    occupationId = "private_investigator",
                    occupationFormulaId = "edu2dex2",
                    occupationChoices = new[] { "persuade", "listen" },
                    attributes = new { str = 50, con = 50, siz = 60, dex = 50, app = 50, @int = 70, pow = 70, edu = 80 },
                    skills = new object[]
                    {
                        new { id = "credit_rating", occupationPoints = 20, interestPoints = 0, value = 20 },
                        new { id = "spot_hidden", occupationPoints = 55, interestPoints = 0, value = 80 },
                        new { id = "library_use", occupationPoints = 50, interestPoints = 0, value = 70 },
                        new { id = "psychology", occupationPoints = 50, interestPoints = 0, value = 60 },
                        new { id = "law", occupationPoints = 45, interestPoints = 0, value = 50 },
                        new { id = "persuade", occupationPoints = 40, interestPoints = 0, value = 50 },
                        new { id = "dodge", occupationPoints = 0, interestPoints = 35, value = 60 },
                        new { id = "first_aid", occupationPoints = 0, interestPoints = 30, value = 60 },
                        new { id = "stealth", occupationPoints = 0, interestPoints = 35, value = 55 },
                        new { id = "mechanical_repair", occupationPoints = 0, interestPoints = 40, value = 50 }
                    }
                }
            }
        });

        var parsed = CharacterDraftJsonCodec.ParseDraftJson(legacyPointBuySave);
        Assert.True(parsed.IsSuccess);
        Assert.True(parsed.Value!.ImportedFromLegacySp);

        var validated = service.ValidateAndBuild(context, parsed.Value.Draft, importedFromLegacySp: parsed.Value.ImportedFromLegacySp);
        Assert.True(validated.IsSuccess);
        Assert.True(validated.Value!.Provenance.ImportedFromLegacySp);
        // Legacy forged hp=999 / san=1 ignored; recomputed from CON+SIZ and POW
        Assert.Equal(11, validated.Value.Derived.InitialHp);
        Assert.Equal(70, validated.Value.Derived.InitialSan);

        // Legacy coc5 character must NOT bypass server roll ticket requirement
        var legacyCoc5 = legacyPointBuySave.Replace("\"pointbuy480\"", "\"coc5\"", StringComparison.Ordinal);
        var parsedCoc5 = CharacterDraftJsonCodec.ParseDraftJson(legacyCoc5);
        Assert.True(parsedCoc5.IsSuccess);
        var coc5Result = service.ValidateAndBuild(context, parsedCoc5.Value!.Draft, importedFromLegacySp: true);
        Assert.False(coc5Result.IsSuccess);
        Assert.Contains(coc5Result.Errors, e => e.Code == CharacterValidationErrorCode.RollTicketRequired);
    }
}
