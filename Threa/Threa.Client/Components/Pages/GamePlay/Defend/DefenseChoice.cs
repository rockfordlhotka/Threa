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

    // The current Dodge AS (level 0 when not learned: attribute - 5), as a targeted defense uses
    // (DefenseOptions)
    public int DodgeAS
    {
        get
        {
            if (Character == null) return 0;
            return SkillLookup.Resolve(Character, "Dodge", SkillDefinitions)?.AbilityScore ?? 0;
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

    public int PassiveTV => LocalDefense.PassiveTV(DodgeAS);

    /// <summary>The TV the attack is against with a shield block: the passive TV (the block makes the shield absorb).</summary>
    public int ShieldBlockAttackTV => LocalDefense.ShieldBlockTV(DodgeAS);

    public int AvailableAPForBoost
    {
        get
        {
            if (!RequiresCost) return Character?.ActionPoints.Available ?? 0;
            var baseCost = CostType == ActionCostType.TwoAP ? 2 : 1;
            return Math.Max(0, ActiveDefenseAP - baseCost);
        }
    }

    // The AP an active defense can be paid from: the available AP, and the AP a full-round action
    // holds this round (the defense spoils it, CombatService.CanPayActiveDefense)
    public int ActiveDefenseAP => Character == null ? 0
        : Character.ActionPoints.Available
          + (FullRoundActions.Current(Character) is { IsFirstRound: true } ? Character.ActionPoints.Locked : 0);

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

    // Whether the character can pay for the chosen active defense with its boost (CanPay includes
    // CharacterEdit.CanAct: not dead or passed out, FAT above 0, VIT above 1)
    public bool CanAct => Character?.ActionPoints.CanPay(CostType, BoostAPCost, BoostFATCost) == true;

    /// <summary>
    /// Whether the character can pay for the chosen active defense with its boost, counting the AP a
    /// full-round action holds (an active defense is allowed and spoils it: <see cref="CombatService.CanPayActiveDefense"/>).
    /// </summary>
    public bool CanPayDefense => Character != null && CombatService.CanPayActiveDefense(Character, Cost);

    /// <summary>
    /// Whether the character can take an active defense at all (an action: 1 AP + 1 FAT, or
    /// 2 AP, and <see cref="CharacterEdit.CanAct"/>; the AP a full-round action holds counts).
    /// Disables the active defenses in the UI; passive defense stays.
    /// </summary>
    public bool CanPerformActiveDefense =>
        Character != null &&
        (CombatService.CanPayActiveDefense(Character, ActionCost.For(ActionCostType.OneAPOneFat))
         || CombatService.CanPayActiveDefense(Character, ActionCost.For(ActionCostType.TwoAP)));

    /// <summary>
    /// Whether the character can enter parry mode: an action, not a defense, so the AP a full-round action
    /// holds doesn't count (<see cref="EnterParryUnavailableText"/> says why not).
    /// </summary>
    public bool CanEnterParryMode =>
        Character != null &&
        (Character.ActionPoints.CanPay(ActionCostType.OneAPOneFat) || Character.ActionPoints.CanPay(ActionCostType.TwoAP));

    /// <summary>Why parry mode can't be entered: a full-round action holds the round, or as for an active defense.</summary>
    public string EnterParryUnavailableText =>
        (Character != null ? FullRoundActions.HeldRefusal(Character) : null) ?? ActiveDefenseUnavailableText;

    /// <summary>Whether an active defense now would spoil the full-round action holding the round.</summary>
    public bool SpoilsFullRoundAction => Character != null && FullRoundActions.Current(Character) is { IsFirstRound: true };

    /// <summary>The character is dead: no defense, any attack hits (<see cref="LocalDefense.Hit"/>).</summary>
    public bool IsDefenseless => Character?.IsDead == true;

    /// <summary>Why the character can't act (<see cref="CharacterEdit.CannotActReason"/>), or null.</summary>
    public string? CannotActReason => Character?.CannotActReason;

    /// <summary>Why the active defenses are disabled: the character can't act, or can't pay.</summary>
    public string ActiveDefenseUnavailableText =>
        CannotActReason is { } reason ? $"{reason}: passive defense only." : "Requires AP and FAT to perform active defense.";

    public bool CanDefend
    {
        get
        {
            if (Character == null) return false;
            if (Type == DefenseTypeOption.Parry && IsInParryMode)
                return Character.ActionPoints.CanPay(BoostCost);
            // Passive defense needs no action: a character who can't act (passed out, FAT 0,
            // VIT 1) still defends passively (GAME_RULES_SPECIFICATION.md "Passing out and coming
            // to"); the dead take it as defenseless (IsDefenseless: any attack hits)
            if (!RequiresCost) return true;
            return CanPayDefense;
        }
    }
}
