using System;
using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics.Combat;

/// <summary>
/// What kind of ranged weapon something is, for what its shot looks like on the battle map
/// (design/BATTLE_MAP.md "Decisions on #293", question 46; "Built (stage 25)"). Not a rule: nothing
/// in combat reads it.
/// </summary>
public enum RangedWeaponKind
{
    /// <summary>Nothing says (the plain shot).</summary>
    Unknown,
    Bow,
    Crossbow,
    Firearm,
    /// <summary>A laser, a blaster, a plasma gun.</summary>
    Energy,
    /// <summary>A thrown knife, axe, javelin or grenade; a sling's stone.</summary>
    Thrown
}

/// <summary>
/// The one place that works out a ranged weapon's <see cref="RangedWeaponKind"/> from what its item
/// template already has (no setting of its own): its ranged settings, its weapon type, its skill and
/// its ammunition. In this order, the first that says wins:
/// <list type="number">
/// <item>thrown: the ranged settings say it's thrown, or its weapon type is Thrown;</item>
/// <item>energy: the loaded round is energy ammunition, the weapon runs on a battery, its main damage
/// type (the ranged settings' per-type modifiers, the template's weapon damage or damage type) or the
/// round's is Energy, or its ammo type names one ("energy", "laser", "plasma", "blast");</item>
/// <item>the weapon type: Bow, Crossbow; Pistol, Rifle, Shotgun or SMG a firearm;</item>
/// <item>the skill (the ranged skill, else the related skill): "crossbow"; "bow" or "archery";
/// "throw" or "sling"; "gun", "pistol", "rifle", "smg" or "firearm";</item>
/// <item>the ammo type (the weapon's, else the round's): "bolt" a crossbow, "arrow" a bow;</item>
/// <item>otherwise unknown.</item>
/// </list>
/// </summary>
public static class RangedWeaponKinds
{
    private static readonly string[] EnergyAmmoWords = ["energy", "laser", "plasma", "blast"];
    private static readonly string[] FirearmSkillWords = ["gun", "pistol", "rifle", "smg", "firearm"];

    /// <summary>
    /// The kind of a ranged weapon with <paramref name="template"/> and its ranged settings
    /// <paramref name="weapon"/>, loaded with a round with <paramref name="ammo"/>'s settings (each
    /// may be null).
    /// </summary>
    public static RangedWeaponKind Of(ItemTemplate? template, RangedWeaponProperties? weapon, AmmunitionProperties? ammo) =>
        Of(template?.WeaponType ?? WeaponType.None, template?.RelatedSkill, template?.DamageType, template?.WeaponDamage, weapon, ammo);

    /// <summary>
    /// As the other overload, from the template's fields (the item editor's, before it's saved):
    /// its weapon type, related skill, damage type and weapon damage JSON.
    /// </summary>
    public static RangedWeaponKind Of(WeaponType weaponType, string? relatedSkill, string? damageType, string? weaponDamageJson,
        RangedWeaponProperties? weapon, AmmunitionProperties? ammo)
    {
        if (weapon?.IsThrown == true || weaponType == WeaponType.Thrown)
            return RangedWeaponKind.Thrown;
        if (IsEnergy(damageType, weaponDamageJson, weapon, ammo))
            return RangedWeaponKind.Energy;

        switch (weaponType)
        {
            case WeaponType.Bow:
                return RangedWeaponKind.Bow;
            case WeaponType.Crossbow:
                return RangedWeaponKind.Crossbow;
            case WeaponType.Pistol or WeaponType.Rifle or WeaponType.Shotgun or WeaponType.SMG:
                return RangedWeaponKind.Firearm;
        }

        var skill = (!string.IsNullOrWhiteSpace(weapon?.RangedSkill) ? weapon!.RangedSkill : relatedSkill)?.ToLowerInvariant() ?? "";
        if (skill.Contains("crossbow"))
            return RangedWeaponKind.Crossbow;
        if (skill.Contains("bow") || skill.Contains("archery"))
            return RangedWeaponKind.Bow;
        if (skill.Contains("throw") || skill.Contains("sling"))
            return RangedWeaponKind.Thrown;
        if (FirearmSkillWords.Any(skill.Contains))
            return RangedWeaponKind.Firearm;

        var ammoType = (!string.IsNullOrWhiteSpace(weapon?.AmmoType) ? weapon!.AmmoType : ammo?.AmmoType)?.ToLowerInvariant() ?? "";
        if (ammoType.Contains("bolt"))
            return RangedWeaponKind.Crossbow;
        if (ammoType.Contains("arrow"))
            return RangedWeaponKind.Bow;
        return RangedWeaponKind.Unknown;
    }

    private static bool IsEnergy(string? damageType, string? weaponDamageJson, RangedWeaponProperties? weapon, AmmunitionProperties? ammo)
    {
        if (ammo?.IsEnergyAmmo == true)
            return true;
        if (string.Equals(weapon?.ReloadType, "Battery", StringComparison.OrdinalIgnoreCase))
            return true;
        if (MainlyEnergy(weapon?.GetWeaponDamageProfile()) || MainlyEnergy(ammo?.GetWeaponDamageProfile())
            || MainlyEnergy(WeaponDamageProfile.FromJson(weaponDamageJson)))
            return true;
        if (!string.IsNullOrWhiteSpace(damageType) && DamageTypeNames.Parse(damageType) == DamageType.Energy)
            return true;
        foreach (var type in new[] { weapon?.AmmoType, ammo?.AmmoType })
        {
            var lower = type?.ToLowerInvariant() ?? "";
            if (EnergyAmmoWords.Any(lower.Contains))
                return true;
        }
        return false;
    }

    // Energy is the type with the highest modifier, and it has one
    private static bool MainlyEnergy(WeaponDamageProfile? profile) =>
        profile is { HasDamage: true } p && p.PrimaryDamageType == DamageType.Energy && p.PrimarySVModifier > 0;
}
