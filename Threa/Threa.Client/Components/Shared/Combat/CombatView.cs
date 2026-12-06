using GameMechanics;
using GameMechanics.Actions;
using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Items;
using Threa.Dal.Dto;

namespace Threa.Client.Components.Shared.Combat;

/// <summary>A standard skill as the combat content's skill tiles show it.</summary>
public record StandardSkillEntry(string Name, string PrimaryAttribute, int AbilityScore);

/// <summary>
/// What the combat content shows about a character: pools, armor, skill tiles, stance and whether an
/// action, a defense or a rest is possible now. Read-only; the rules are <see cref="ActionPoints"/>,
/// <see cref="CombatService"/> and <see cref="CombatStanceBehavior"/>.
/// </summary>
public static class CombatView
{
    // ---------- Pools and armor ----------

    public static int FatPercent(CharacterEdit? character) => character?.Fatigue.BaseValue > 0
        ? (int)((double)character.Fatigue.Value / character.Fatigue.BaseValue * 100) : 0;

    public static int VitPercent(CharacterEdit? character) => character?.Vitality.BaseValue > 0
        ? (int)((double)character.Vitality.Value / character.Vitality.BaseValue * 100) : 0;

    public static int WoundCount(CharacterEdit? character) =>
        character?.Effects?.Count(e => e.EffectType == EffectType.Wound) ?? 0;

    public static List<CharacterItem> ArmorPieces(IEnumerable<CharacterItem> equippedItems) => equippedItems
        .Where(i => i.Template?.ItemType == ItemType.Armor || i.Template?.ItemType == ItemType.Shield)
        .ToList();

    /// <summary>A piece's durability left, in percent (0 when its template has no maximum).</summary>
    public static int DurabilityPercent(CharacterItem piece) =>
        piece.Template?.MaxDurability is > 0 and var max && piece.CurrentDurability is { } current
            ? (int)((double)current / max * 100)
            : 0;

    public static string FormatHitLocation(HitLocation location) => location switch
    {
        HitLocation.Head => "Head",
        HitLocation.Torso => "Torso",
        HitLocation.LeftArm => "Left Arm",
        HitLocation.RightArm => "Right Arm",
        HitLocation.LeftLeg => "Left Leg",
        HitLocation.RightLeg => "Right Leg",
        _ => location.ToString()
    };

    // ---------- Skills ----------

    /// <summary>How the combat content groups a skill (attack skills, shield and armor AS).</summary>
    public static string SkillCategory(SkillEdit skill)
    {
        if (skill.ActionType == ActionType.Attack) return "Weapon";

        return skill.Name.ToLower() switch
        {
            "physicality" => "Attribute",
            "dodge" => "Defense",
            "shield" or "shield block" => "Shield",
            "sprint" or "run" => "Movement",
            _ => "Other"
        };
    }

    // The 8 fixed standard skills with their primary attributes.
    // Filtered by name so the list is always correct regardless of how Category is stored.
    private static readonly (string Name, string Attribute)[] StandardSkillDefinitions =
    {
        ("Awareness",   "ITT"),
        ("Bearing",     "PHY"),
        ("Dodge",       "DEX"),
        ("Drive",       "END"),
        ("Focus",       "WIL"),
        ("Influence",   "PHY"),
        ("Physicality", "STR"),
        ("Reasoning",   "INT"),
    };

    public static List<StandardSkillEntry> StandardSkills(CharacterEdit? character)
    {
        var result = new List<StandardSkillEntry>();

        foreach (var (name, attribute) in StandardSkillDefinitions)
        {
            var found = character?.Skills?.FirstOrDefault(s =>
                s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

            if (found != null)
            {
                result.Add(new StandardSkillEntry(found.Name, found.PrimaryAttribute, found.AbilityScore));
            }
            else if (character != null)
            {
                // Skill not yet on this character — compute AS from attribute (untrained level = attribute value)
                int attrBase = SkillEdit.GetAttributeBase(character, attribute);
                result.Add(new StandardSkillEntry(name, attribute, attrBase));
            }
            else
            {
                result.Add(new StandardSkillEntry(name, attribute, 0));
            }
        }

        return result;
    }

    /// <summary>Skills a loaded chip grants that the character hasn't learned.</summary>
    public static IEnumerable<GrantedSkillInfo> ChipOnlySkills(CharacterEdit? character) =>
        (character?.GetChipGrantedSkills() ?? Enumerable.Empty<GrantedSkillInfo>())
            .Where(g => !(character?.Skills?.Any(s => s.Name.Equals(g.SkillName, StringComparison.OrdinalIgnoreCase)) ?? false));

    // ---------- Acting, defending, resting ----------

    // Not passed out, FAT above 0, VIT above 1 (CharacterEdit.CanAct), and 1 AP + 1 FAT to spend
    public static bool CanAct(CharacterEdit? character) =>
        character != null &&
        character.ActionPoints.CanPay(ActionCostType.OneAPOneFat);

    /// <summary>An active defense (or entering parry mode) can be paid: 1 AP + 1 FAT, or 2 AP.</summary>
    public static bool CanActivelyDefend(CharacterEdit? character)
    {
        if (character == null) return false;
        return character.ActionPoints.CanPay(ActionCostType.OneAPOneFat) ||
               character.ActionPoints.CanPay(ActionCostType.TwoAP);
    }

    /// <summary>The stance chip that is active: "normal", "parry", "dodge" or "block".</summary>
    public static string ActiveStance(CharacterEdit? character)
    {
        if (character == null) return "normal";
        var stanceName = CombatStanceBehavior.GetActiveStanceName(character);
        return stanceName switch
        {
            CombatStanceBehavior.ParryModeName => "parry",
            CombatStanceBehavior.DodgeFocusName => "dodge",
            CombatStanceBehavior.BlockWithShieldName => "block",
            _ => "normal"
        };
    }

    public static string ParryModeChipTooltip(bool hasParryWeapon, bool canActivelyDefend)
    {
        if (!hasParryWeapon) return "Requires a melee weapon in hand";
        if (!canActivelyDefend) return "Not enough AP/FAT to enter Parry Mode";
        return "Free parry defenses (costs 1 AP + 1 FAT to enter)";
    }

    public static bool CanRest(CharacterEdit? character) =>
        character != null && CombatService.RestRefusal(character, 1) == null;

    public static string RestTitle(CharacterEdit? character)
    {
        if (character == null) return "";
        if (CanRest(character)) return "Rest instead of acting: each AP recovers 1 FAT";
        if (character.Fatigue.Value >= character.Fatigue.BaseValue) return "Fatigue is already at maximum";
        if (!character.ActionPoints.CanRest && character.ActionPoints.Available >= 1)
            return "You've already acted or spent AP this round";
        if (character.IsPassedOut) return "Passed out";
        return "Rest requires 1 AP";
    }

    /// <summary>Most AP worth resting with: no more than the character has, nor than the FAT they're missing.</summary>
    public static int MaxRestPoints(CharacterEdit? character) => character == null ? 1 :
        Math.Max(1, Math.Min(character.ActionPoints.Available,
            character.Fatigue.BaseValue - character.Fatigue.Value - character.Fatigue.PendingHealing));
}
