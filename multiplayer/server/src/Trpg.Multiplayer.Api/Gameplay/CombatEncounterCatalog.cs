using System.Collections.ObjectModel;

namespace Trpg.Multiplayer.Api.Gameplay;

internal sealed record CombatEncounterDefinition(
    string EncounterId,
    string Label,
    IReadOnlyList<OpponentDefinition> Opponents);

internal sealed record CombatEncounterPickerItem(string EncounterId, string Label);

internal interface ICombatEncounterCatalog
{
    IReadOnlyList<CombatEncounterPickerItem> ListForHost();

    bool TryGet(string encounterId, out CombatEncounterDefinition? encounter);
}

internal sealed class CombatEncounterCatalog : ICombatEncounterCatalog
{
    private readonly IReadOnlyDictionary<string, CombatEncounterDefinition> encounters;
    private readonly IReadOnlyList<CombatEncounterPickerItem> pickerItems;

    public CombatEncounterCatalog(IEnumerable<CombatEncounterDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        var entries = definitions.ToArray();
        if (entries.Length == 0)
        {
            throw new ArgumentException("The Combat encounter catalog must contain at least one entry.", nameof(definitions));
        }

        var byId = new Dictionary<string, CombatEncounterDefinition>(StringComparer.Ordinal);
        var items = new List<CombatEncounterPickerItem>(entries.Length);
        foreach (var entry in entries)
        {
            Validate(entry);
            var canonical = entry with
            {
                Opponents = Array.AsReadOnly(entry.Opponents.ToArray())
            };
            if (!byId.TryAdd(canonical.EncounterId, canonical))
            {
                throw new ArgumentException($"Duplicate Combat encounter ID '{canonical.EncounterId}'.", nameof(definitions));
            }

            items.Add(new CombatEncounterPickerItem(canonical.EncounterId, canonical.Label));
        }

        encounters = new ReadOnlyDictionary<string, CombatEncounterDefinition>(byId);
        pickerItems = Array.AsReadOnly(items.ToArray());
    }

    public IReadOnlyList<CombatEncounterPickerItem> ListForHost() => pickerItems;

    public bool TryGet(string encounterId, out CombatEncounterDefinition? encounter) =>
        encounters.TryGetValue(encounterId, out encounter);

    public static CombatEncounterCatalog CreateBuiltIn() => new(
    [
        new CombatEncounterDefinition(
            "warehouse-ambush",
            "仓库伏击",
            [
                new OpponentDefinition(
                    "Cultist",
                    90,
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
                    new CombatWeaponProfile(
                        "knife",
                        "Knife",
                        new DiceExpression("1d4", 1, 4, 0),
                        false,
                        "melee_non_impaling"))
            ])
    ]);

    private static void Validate(CombatEncounterDefinition? encounter)
    {
        if (encounter is null
            || string.IsNullOrWhiteSpace(encounter.EncounterId)
            || encounter.EncounterId.Length > 80
            || encounter.EncounterId != encounter.EncounterId.Trim()
            || encounter.EncounterId.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
            || string.IsNullOrWhiteSpace(encounter.Label)
            || encounter.Label.Length > 100
            || encounter.Opponents is not { Count: > 0 and <= 15 })
        {
            throw new ArgumentException("A Combat encounter definition has an invalid ID, label, or opponent count.", nameof(encounter));
        }

        for (var index = 0; index < encounter.Opponents.Count; index++)
        {
            var opponent = encounter.Opponents[index];
            if (opponent is null
                || string.IsNullOrWhiteSpace(opponent.Label)
                || opponent.Dex is < 1 or > 100
                || opponent.Fighting is < 1 or > 100
                || opponent.Dodge is < 1 or > 100
                || opponent.AvailableResponses is not { Count: > 0 }
                || opponent.AvailableResponses.Any(response => !Enum.IsDefined(response))
                || opponent.ResponseAllowance < 0
                || !Enum.IsDefined(opponent.NpcResponsePolicy)
                || !opponent.AvailableResponses.Contains(opponent.NpcResponsePolicy)
                || opponent.CurrentHp <= 0
                || opponent.MaxHp < opponent.CurrentHp
                || !TryValidateDamageProfile(opponent))
            {
                throw new ArgumentException(
                    $"Combat encounter '{encounter.EncounterId}' contains an invalid opponent at index {index}.",
                    nameof(encounter));
            }
        }
    }

    private static bool TryValidateDamageProfile(OpponentDefinition opponent)
    {
        if (opponent.Str is < 1 or > 999
            || opponent.Siz is < 1 or > 999
            || opponent.FixedArmor is < 0 or > 99
            || opponent.Weapon?.Damage is null
            || string.IsNullOrWhiteSpace(opponent.Weapon.WeaponId)
            || string.IsNullOrWhiteSpace(opponent.Weapon.Label))
        {
            return false;
        }

        try
        {
            _ = CocCombatDamageRules.NormalizeWeapon(
                opponent.Weapon.WeaponId.Trim(),
                opponent.Weapon.Label.Trim(),
                opponent.Weapon.Damage.Text,
                opponent.Weapon.AddsDamageBonus,
                opponent.Weapon.Mode);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
