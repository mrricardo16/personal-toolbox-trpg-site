using System.Text.Json;
using Trpg.Multiplayer.Api.Gameplay;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Gameplay;

public sealed class CombatEncounterCatalogTests
{
    [Fact]
    public void ListForHostReturnsOnlyStableIdAndLabel()
    {
        var catalog = new CombatEncounterCatalog(
        [
            Encounter("second", "Second"),
            Encounter("first", "First")
        ]);

        var items = catalog.ListForHost();
        Assert.Equal(["second", "first"], items.Select(item => item.EncounterId));
        Assert.Equal(["Second", "First"], items.Select(item => item.Label));
        Assert.Equal(
            "{\"encounterId\":\"second\",\"label\":\"Second\"}",
            JsonSerializer.Serialize(items[0], new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Fact]
    public void ConstructorRejectsDuplicateEncounterIds()
    {
        Assert.Throws<ArgumentException>(() => new CombatEncounterCatalog(
        [
            Encounter("same", "One"),
            Encounter("same", "Two")
        ]));
    }

    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(101, 1, 1)]
    [InlineData(10, 0, 1)]
    public void ConstructorRejectsInvalidOpponentProfiles(int dex, int str, int hp)
    {
        var opponent = ValidOpponent() with { Dex = dex, Str = str, CurrentHp = hp };

        Assert.Throws<ArgumentException>(() => new CombatEncounterCatalog(
        [
            new CombatEncounterDefinition("invalid", "Invalid", [opponent])
        ]));
    }

    [Fact]
    public void ConstructorAllowsDamageStatsThrough999AndRejects1000()
    {
        var maximum = ValidOpponent() with { Str = 999, Siz = 999 };
        var catalog = new CombatEncounterCatalog(
        [
            new CombatEncounterDefinition("maximum", "Maximum", [maximum])
        ]);

        Assert.True(catalog.TryGet("maximum", out _));
        Assert.Throws<ArgumentException>(() => new CombatEncounterCatalog(
        [
            new CombatEncounterDefinition("too-high-str", "Too High STR", [maximum with { Str = 1000 }])
        ]));
        Assert.Throws<ArgumentException>(() => new CombatEncounterCatalog(
        [
            new CombatEncounterDefinition("too-high-siz", "Too High SIZ", [maximum with { Siz = 1000 }])
        ]));
    }

    [Fact]
    public void ConstructorRejectsEncounterThatExceedsParticipantLimit()
    {
        var opponents = Enumerable.Range(0, 16)
            .Select(index => ValidOpponent() with { Label = $"Opponent {index}" })
            .ToArray();

        Assert.Throws<ArgumentException>(() => new CombatEncounterCatalog(
        [
            new CombatEncounterDefinition("too-many", "Too Many", opponents)
        ]));
    }

    [Fact]
    public void TryGetReturnsCanonicalDefinitionWithoutExposingItInPickerItem()
    {
        var encounter = Encounter("one", "One");
        var catalog = new CombatEncounterCatalog([encounter]);

        Assert.True(catalog.TryGet("one", out var resolved));
        Assert.Equal(encounter.EncounterId, resolved!.EncounterId);
        Assert.Equal(encounter.Label, resolved.Label);
        Assert.Equal(encounter.Opponents, resolved.Opponents);
        Assert.False(catalog.TryGet("missing", out _));
    }

    private static CombatEncounterDefinition Encounter(string id, string label) =>
        new(id, label, [ValidOpponent()]);

    private static OpponentDefinition ValidOpponent() => new(
        "Cultist",
        50,
        45,
        35,
        [CombatResponse.Dodge, CombatResponse.FightBack],
        1,
        CombatResponse.Dodge,
        50,
        50,
        10,
        10,
        0,
        new CombatWeaponProfile("knife", "Knife", new DiceExpression("1d4", 1, 4, 0), false, "melee_non_impaling"));
}
