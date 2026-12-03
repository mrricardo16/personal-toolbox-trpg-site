using System.Collections.ObjectModel;
using Trpg.Multiplayer.Api.Gameplay;

namespace Trpg.Multiplayer.Api.Characters;

/// <summary>
/// Adapter-ready mapping from immutable server-validated <see cref="ValidatedCharacterSheetV1"/>
/// to existing runtime <see cref="CharacterState"/>, <see cref="InitializeCharacterCommand"/>,
/// <see cref="CharacterHealthSetup"/>, and <see cref="CharacterHealthState"/> without modifying <see cref="GameCoordinator"/>.
/// </summary>
public static class CharacterRuntimeMapper
{
    public static string MapSkillIdToRuntimeCheckKey(string skillId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(skillId);
        return string.Equals(skillId, Coc7Catalog.SpotHiddenSkillId, StringComparison.Ordinal)
            ? Coc7Catalog.RuntimeSpotHiddenCheckKey
            : skillId;
    }

    /// <summary>
    /// Builds runtime check values for <see cref="CharacterState.CheckValues"/>:
    /// maps all 8 attributes by lowercase ID, maps <c>luck</c>, maps <c>spot_hidden</c> to <c>spotHidden</c>,
    /// and preserves all other canonical SP skill IDs.
    /// Zero-valued skills (such as locked <c>cthulhu_mythos</c> at 0 or <c>credit_rating</c> at 0 under custom)
    /// are preserved on <see cref="ValidatedCharacterSheetV1.Skills"/> but omitted here because unmodified
    /// <see cref="GameCoordinator"/> and <see cref="CocCheckResolutionEngine"/> require check targets in 1..100.
    /// </summary>
    public static IReadOnlyDictionary<string, int> BuildRuntimeCheckValues(ValidatedCharacterSheetV1 sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);

        var values = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var attribute in Coc7Catalog.Attributes)
        {
            var statValue = sheet.Attributes.Get(attribute.Key);
            AddCheckValue(values, attribute.Id, statValue);
        }

        AddCheckValue(values, "luck", sheet.Luck);

        foreach (var skill in sheet.Skills)
        {
            if (skill.FinalValue < 1)
            {
                continue;
            }

            var runtimeKey = MapSkillIdToRuntimeCheckKey(skill.SkillId);
            AddCheckValue(values, runtimeKey, skill.FinalValue);
        }

        return new ReadOnlyDictionary<string, int>(values);
    }

    /// <summary>
    /// Creates an initial campaign <see cref="CharacterHealthSetup"/> from server-derived initial HP and CON.
    /// Initial creation stats remain distinct from mutable runtime campaign health.
    /// </summary>
    public static CharacterHealthSetup BuildInitialHealthSetup(ValidatedCharacterSheetV1 sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        return new CharacterHealthSetup(
            CurrentHp: sheet.Derived.InitialHp,
            MaxHp: sheet.Derived.MaxHp,
            Con: sheet.Attributes.Con);
    }

    /// <summary>
    /// Creates a fresh runtime <see cref="CharacterHealthState"/> initialized from the validated creation sheet.
    /// Subsequent campaign damage/stabilization mutates this runtime health independently of the creation sheet.
    /// </summary>
    public static CharacterHealthState BuildInitialHealthState(ValidatedCharacterSheetV1 sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        return new CharacterHealthState(
            CurrentHp: sheet.Derived.InitialHp,
            MaxHp: sheet.Derived.MaxHp,
            Con: sheet.Attributes.Con,
            MajorWound: false,
            Unconscious: false,
            Dying: false,
            Dead: false,
            History: Array.Empty<HpDamageEvent>(),
            LastDamageEvent: null);
    }

    /// <summary>
    /// Adapts a validated character sheet into an <see cref="InitializeCharacterCommand"/>
    /// accepted directly by the unmodified <see cref="GameCoordinator.InitializeAsync"/>.
    /// Canonical <see cref="CharacterState.CharacterId"/> is assigned by the parent coordinator.
    /// </summary>
    public static InitializeCharacterCommand ToInitializeCharacterCommand(ValidatedCharacterSheetV1 sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        return new InitializeCharacterCommand(
            sheet.OwnerPlayerId,
            sheet.Profile.Name,
            BuildRuntimeCheckValues(sheet),
            BuildInitialHealthSetup(sheet));
    }

    /// <summary>
    /// Materializes a runtime <see cref="CharacterState"/> using a parent-assigned canonical <paramref name="canonicalCharacterId"/>.
    /// Enforces contract invariants: non-empty GUID and distinct from <see cref="ValidatedCharacterSheetV1.OwnerPlayerId"/>.
    /// </summary>
    public static CharacterState ToCharacterState(ValidatedCharacterSheetV1 sheet, Guid canonicalCharacterId)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        if (canonicalCharacterId == Guid.Empty)
        {
            throw new ArgumentException("Canonical CharacterId must be a non-empty GUID assigned by the server.", nameof(canonicalCharacterId));
        }

        if (canonicalCharacterId == sheet.OwnerPlayerId)
        {
            throw new ArgumentException("Canonical CharacterId must differ from OwnerPlayerId.", nameof(canonicalCharacterId));
        }

        return new CharacterState(
            canonicalCharacterId,
            sheet.OwnerPlayerId,
            sheet.Profile.Name,
            BuildRuntimeCheckValues(sheet),
            BuildInitialHealthState(sheet));
    }

    private static void AddCheckValue(Dictionary<string, int> values, string key, int value)
    {
        if (value is < 1 or > 100)
        {
            throw new InvalidOperationException($"Mapped runtime check value '{key}' ({value}) is outside valid range 1..100.");
        }

        if (!values.TryAdd(key, value))
        {
            throw new InvalidOperationException($"Duplicate runtime check key '{key}' encountered during character mapping.");
        }
    }
}
