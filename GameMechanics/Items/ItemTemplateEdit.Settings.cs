using System;
using System.Collections.Generic;
using System.Text.Json;
using GameMechanics.Combat;
using Threa.Dal.Dto;

namespace GameMechanics.Items;

/// <summary>
/// The template's JSON settings read and written as the types combat reads them
/// (<see cref="WeaponDamageProfile"/>, <see cref="RangedWeaponProperties"/>, <see cref="AmmunitionProperties"/>,
/// <see cref="AmmoContainerProperties"/>, armor absorption), so the item editor has no schema of its own.
/// Writing through these keeps settings the editor doesn't show (an AP offset or SV max, a structured
/// on-hit effect, a penetration modifier...).
/// </summary>
public partial class ItemTemplateEdit
{
    /// <summary>
    /// The weapon's SV modifier per damage type: <see cref="WeaponDamage"/>, else the legacy single
    /// <see cref="DamageType"/>/<see cref="SVModifier"/> (fetch already turns those into WeaponDamage).
    /// </summary>
    public DamageTypeValues GetWeaponDamage() =>
        DamageTypeValues.From(WeaponDamageProfile.FromJson(WeaponDamage)
            ?? WeaponDamageProfile.FromLegacy(DamageType, SVModifier));

    /// <summary>
    /// Sets the weapon's SV modifiers. Each type's AP offset and SV max stay as they were. The legacy
    /// <see cref="DamageType"/>/<see cref="SVModifier"/> become the highest type and its modifier
    /// (attack options still read SVModifier next to the profile).
    /// </summary>
    public void SetWeaponDamage(DamageTypeValues damage)
    {
        var current = WeaponDamageProfile.FromJson(WeaponDamage);
        var entries = new Dictionary<Combat.DamageType, DamageTypeEntry>();
        foreach (var type in Enum.GetValues<Combat.DamageType>())
        {
            var old = current?.GetEntry(type) ?? new DamageTypeEntry(0);
            if (damage[type] != 0 || old.ApOffset != 0 || old.SvMax != null)
                entries[type] = old with { SvModifier = damage[type] };
        }

        var profile = new WeaponDamageProfile(entries);
        WeaponDamage = entries.Count > 0 ? profile.ToJson() : null;
        if (profile.HasDamage)
        {
            DamageType = profile.PrimaryDamageType.ToString();
            SVModifier = profile.PrimarySVModifier;
        }
        else
        {
            DamageType = string.Empty;
            SVModifier = 0;
        }
    }

    /// <summary>Armor absorption per damage type (<see cref="DefenderEquipment.ParseAbsorption"/>).</summary>
    public DamageTypeValues GetArmorAbsorption() =>
        DamageTypeValues.From(DefenderEquipment.ParseAbsorption(ArmorAbsorption));

    /// <summary>Sets armor absorption, every damage type listed.</summary>
    public void SetArmorAbsorption(DamageTypeValues absorption) =>
        ArmorAbsorption = JsonSerializer.Serialize(absorption.ToDictionary());

    /// <summary>
    /// The ranged weapon settings, or null when <see cref="CustomProperties"/> holds none. An older
    /// template without a ranged skill gets <see cref="RelatedSkill"/>, the skill combat uses for it
    /// (<c>AttackOptions</c>).
    /// </summary>
    public RangedWeaponProperties? GetRangedSettings()
    {
        var props = RangedWeaponProperties.FromJson(CustomProperties);
        if (props != null && string.IsNullOrWhiteSpace(props.RangedSkill) && !string.IsNullOrWhiteSpace(RelatedSkill))
            props.RangedSkill = RelatedSkill;
        return props;
    }

    /// <summary>Stores ranged weapon settings in <see cref="CustomProperties"/>.</summary>
    public void SetRangedSettings(RangedWeaponProperties props)
    {
        props.IsRangedWeapon = true;
        CustomProperties = props.ToJson();
    }

    /// <summary>
    /// The shot effect this ranged weapon (or weapon implant) plays when neither it nor its round names one, from
    /// its kind as it stands, with <paramref name="ranged"/> the editor's ranged settings (stage 25,
    /// <c>RangedWeaponKinds.Of</c>;
    /// the loaded round can still change it at play: an energy round, a round's own setting).
    /// </summary>
    public string DefaultShotEffect(RangedWeaponProperties? ranged) =>
        Map.MapEffectChoice.DefaultShot(RangedWeaponKinds.Of(WeaponType, RelatedSkill, DamageType, WeaponDamage, ranged, null));

    /// <summary>
    /// Whether a weapon of this type is a ranged one (bows, crossbows, firearms, thrown weapons, wands): a
    /// weapon or weapon implant of a ranged type has ranged settings, any other has none.
    /// </summary>
    public static bool IsRangedWeaponType(WeaponType type) =>
        type is WeaponType.Bow or WeaponType.Crossbow
            or WeaponType.Pistol or WeaponType.Rifle
            or WeaponType.Shotgun or WeaponType.SMG
            or WeaponType.Thrown or WeaponType.Wand;

    /// <summary>
    /// After the weapon type changed (a weapon's, or a weapon implant's, including to none): a ranged type
    /// keeps its ranged settings, or gets <paramref name="settings"/> when it has none (the editor's, kept
    /// from before the weapon was briefly given a melee type; the defaults when null); any other type has
    /// no ranged settings, so <see cref="CustomProperties"/> is cleared of them (combat would still treat
    /// the weapon as ranged).
    /// </summary>
    public void MatchRangedSettingsToWeaponType(RangedWeaponProperties? settings = null)
    {
        if (IsRangedWeaponType(WeaponType))
        {
            if (RangedWeaponProperties.FromJson(CustomProperties) == null)
                SetRangedSettings(settings ?? new RangedWeaponProperties());
        }
        else if (RangedWeaponProperties.FromJson(CustomProperties) != null)
        {
            CustomProperties = null;
        }
    }

    /// <summary>The ammunition settings, or null when <see cref="CustomProperties"/> holds none.</summary>
    public AmmunitionProperties? GetAmmoSettings() => AmmunitionProperties.FromJson(CustomProperties);

    /// <summary>Stores ammunition settings in <see cref="CustomProperties"/>.</summary>
    public void SetAmmoSettings(AmmunitionProperties props)
    {
        props.IsAmmunition = true;
        CustomProperties = props.ToJson();
    }

    /// <summary>The ammo container (magazine, quiver...) settings, or null when <see cref="CustomProperties"/> holds none.</summary>
    public AmmoContainerProperties? GetAmmoContainerSettings() => AmmoContainerProperties.FromJson(CustomProperties);

    /// <summary>Stores ammo container settings in <see cref="CustomProperties"/>.</summary>
    public void SetAmmoContainerSettings(AmmoContainerProperties props)
    {
        props.IsAmmoContainer = true;
        CustomProperties = props.ToJson();
    }
}
