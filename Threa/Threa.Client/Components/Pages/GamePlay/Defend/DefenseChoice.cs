using GameMechanics;
using GameMechanics.Combat;
using Threa.Dal.Dto;

namespace Threa.Client.Components.Pages.GamePlay.Defend;

/// <summary>The defenses the Defend screen offers.</summary>
public enum DefenseTypeOption { Passive, Dodge, EnterParry, Parry, ShieldBlock }

/// <summary>
/// The defense chosen on the Defend screen (<c>DefendMode</c>), with what it costs, the AS it rolls
/// and whether the character can take it. Read-only over the choice and the character as they are
/// now: <c>DefendMode</c> keeps the state and builds a new one when it needs it. The rules
/// themselves are <see cref="ActionPoints"/>, <see cref="ActionCost"/> and <see cref="SkillLookup"/>.
/// </summary>
public sealed record DefenseChoice(
    CharacterEdit? Character,
    DefenseTypeOption Type,
    bool IsInParryMode,
    ActionCostType CostType,
    int Boost,
    int BoostAPCost,
    int BoostFATCost,
    int ShieldSkillAS,
    string WeaponSkillName,
    int WeaponSkillAS,
    IReadOnlyList<Skill>? SkillDefinitions)
{
    public bool RequiresCost => Type switch
    {
        DefenseTypeOption.Passive => false,
        DefenseTypeOption.Parry when IsInParryMode => false, // Free while in parry mode (a boost is still paid)
        _ => true
    };

    // A parry in parry mode: free, but a boost on it is paid
    public bool IsFreeParry => Type == DefenseTypeOption.Parry && IsInParryMode;

    public string TypeName => Type switch
    {
        DefenseTypeOption.Passive => "Passive",
        DefenseTypeOption.Dodge => "Active Dodge",
        DefenseTypeOption.EnterParry => "Enter Parry Mode",
        DefenseTypeOption.Parry => IsInParryMode ? "Parry (Free)" : "Parry",
        DefenseTypeOption.ShieldBlock => "Shield Block",
        _ => "Unknown"
    };

    public int DodgeAS
    {
        get
        {
            var dodgeSkill = Character?.Skills.FirstOrDefault(s =>
                s.Name.Equals("Dodge", StringComparison.OrdinalIgnoreCase));
            return dodgeSkill?.AbilityScore ?? 0;
        }
    }

    public int BaseAS => Type switch
    {
        DefenseTypeOption.Passive => DodgeAS,
        DefenseTypeOption.Dodge => DodgeAS,
        DefenseTypeOption.Parry => ParryAS,
        DefenseTypeOption.ShieldBlock => ShieldSkillAS,
        _ => 0
    };

    // The current AS (level 0 when not learned) of the melee weapon in hand's skill, as a
    // targeted parry uses (DefenseOptions); WeaponSkillAS is that skill's AS from the page
    public int ParryAS
    {
        get
        {
            if (Character == null) return 0;
            return SkillLookup.Resolve(Character, WeaponSkillName, SkillDefinitions)?.AbilityScore ?? WeaponSkillAS;
        }
    }

    public ActionCost Cost => ActionCost.For(CostType, BoostAPCost, BoostFATCost);

    public ActionCost BoostCost => new(BoostAPCost, BoostFATCost);

    public int MultiActionPenalty => Character?.ActionPoints.MultiActionPenalty ?? 0;

    // The skill AS already includes effects; the multiple-action penalty applies to a defense that
    // is an action (costs AP), not to passive defense
    public int EffectiveAS => BaseAS + Boost + (RequiresCost ? MultiActionPenalty : 0);

    public int PassiveTV => DodgeAS - 1;

    public int AvailableAPForBoost
    {
        get
        {
            if (!RequiresCost) return Character?.ActionPoints.Available ?? 0;
            var baseCost = CostType == ActionCostType.TwoAP ? 2 : 1;
            return Math.Max(0, (Character?.ActionPoints.Available ?? 0) - baseCost);
        }
    }

    public int AvailableFATForBoost
    {
        get
        {
            if (!RequiresCost) return Character?.Fatigue.Value ?? 0;
            var baseCost = CostType == ActionCostType.OneAPOneFat ? 1 : 0;
            return Math.Max(0, (Character?.Fatigue.Value ?? 0) - baseCost);
        }
    }

    public string CostDisplayText
    {
        get
        {
            if (!RequiresCost) return Type == DefenseTypeOption.Parry ? "None (Free; a boost is paid)" : "None (Free)";
            return CostType switch
            {
                ActionCostType.OneAPOneFat => "1 AP + 1 FAT",
                ActionCostType.TwoAP => "2 AP",
                _ => "Unknown"
            };
        }
    }

    public string BoostCostDisplay
    {
        get
        {
            if (Boost == 0) return "None";
            if (BoostFATCost > 0)
                return $"{BoostAPCost} AP + {BoostFATCost} FAT (+{Boost} AS)";
            return $"{BoostAPCost} AP (+{Boost} AS)";
        }
    }

    public bool CanAct
    {
        get
        {
            if (Character == null) return false;
            return Character.ActionPoints.CanPay(CostType, BoostAPCost, BoostFATCost) &&
                   !Character.IsPassedOut;
        }
    }

    /// <summary>
    /// Checks if the character has enough resources to perform any active defense.
    /// This is used to disable active defense options in the UI when the character
    /// doesn't have enough AP/FAT, while still allowing passive defense.
    /// </summary>
    public bool CanPerformActiveDefense
    {
        get
        {
            if (Character == null) return false;
            // Need at least 1 AP and 1 FAT (for 1AP+1FAT cost) OR 2 AP (for 2AP cost)
            return !Character.IsPassedOut &&
                   ((Character.ActionPoints.Available >= 1 && Character.Fatigue.Value >= 1) ||
                    Character.ActionPoints.Available >= 2);
        }
    }

    public bool CanDefend
    {
        get
        {
            if (Character == null) return false;
            if (Type == DefenseTypeOption.Parry && IsInParryMode)
                return Character.ActionPoints.CanPay(BoostCost);
            if (!RequiresCost) return !Character.IsPassedOut;
            return CanAct;
        }
    }
}
