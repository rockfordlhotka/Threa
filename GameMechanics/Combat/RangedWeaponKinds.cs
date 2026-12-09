using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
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
/// round's is Energy, or its ammo type has the word "energy", "laser", "plasma" or "blaster", or is just "blast";</item>
/// <item>the weapon type: Bow, Crossbow; Pistol, Rifle, Shotgun or SMG a firearm;</item>
/// <item>the skill (the ranged skill, else the related skill): "crossbow"; "bow", "longbow", "shortbow" or
/// "archery"; "throw", "throwing", "thrown", "sling" or "slingshot"; "gun", "handgun", "shotgun", "pistol",
/// "rifle", "smg" or "firearm" (and plurals);</item>
/// <item>the ammo type (the weapon's, else the round's): "bolt" a crossbow, "arrow" a bow;</item>
/// <item>otherwise unknown.</item>
/// </list>
/// Each is a whole word of the name (split on anything but letters, case ignored): a blowgun or a speargun isn't
/// a firearm, a blasting cap or a blast grenade isn't energy.
/// </summary>
public static class RangedWeaponKinds
{
    // Whole words only (a name split on anything but letters), so a blowgun or a speargun isn't a firearm and a
    // blasting cap or a blast grenade isn't energy (stage 25 review)
    private static readonly HashSet<string> EnergyAmmoWords = ["energy", "laser", "lasers", "plasma", "blaster", "blasters"];
    // An ammo type that is just "blast" (the live Hand blaster's, its only energy sign) is energy too; a word
    // among others ("Blast grenade") isn't
    private const string BlastAmmoType = "blast";
    private static readonly HashSet<string> CrossbowSkillWords = ["crossbow", "crossbows"];
    private static readonly HashSet<string> BowSkillWords = ["bow", "bows", "longbow", "shortbow", "archery"];
    private static readonly HashSet<string> ThrownSkillWords = ["throw", "throwing", "thrown", "sling", "slings", "slingshot"];
    private static readonly HashSet<string> FirearmSkillWords =
        ["gun", "guns", "handgun", "handguns", "shotgun", "shotguns", "pistol", "pistols", "rifle", "rifles", "smg", "firearm", "firearms"];
    private static readonly HashSet<string> BoltAmmoWords = ["bolt", "bolts"];
    private static readonly HashSet<string> ArrowAmmoWords = ["arrow", "arrows"];

    // A name's words: lower case, split on anything but letters
    private static string[] Words(string? text) =>
        string.IsNullOrWhiteSpace(text) ? [] : Regex.Split(text.ToLowerInvariant(), "[^a-z]+").Where(w => w.Length > 0).ToArray();

    private static bool HasWord(string? text, HashSet<string> words) => Words(text).Any(words.Contains);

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

        var skill = !string.IsNullOrWhiteSpace(weapon?.RangedSkill) ? weapon!.RangedSkill : relatedSkill;
        if (HasWord(skill, CrossbowSkillWords))
            return RangedWeaponKind.Crossbow;
        if (HasWord(skill, BowSkillWords))
            return RangedWeaponKind.Bow;
        if (HasWord(skill, ThrownSkillWords))
            return RangedWeaponKind.Thrown;
        if (HasWord(skill, FirearmSkillWords))
            return RangedWeaponKind.Firearm;

        var ammoType = !string.IsNullOrWhiteSpace(weapon?.AmmoType) ? weapon!.AmmoType : ammo?.AmmoType;
        if (HasWord(ammoType, BoltAmmoWords))
            return RangedWeaponKind.Crossbow;
        if (HasWord(ammoType, ArrowAmmoWords))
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
            var words = Words(type);
            if (words.Any(EnergyAmmoWords.Contains) || words is [BlastAmmoType])
                return true;
        }
        return false;
    }

    // Energy is the type with the highest modifier, and it has one
    private static bool MainlyEnergy(WeaponDamageProfile? profile) =>
        profile is { HasDamage: true } p && p.PrimaryDamageType == DamageType.Energy && p.PrimarySVModifier > 0;
}
