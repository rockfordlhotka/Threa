using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Actions;
using GameMechanics.Combat.Effects;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Messaging;
using Threa.Dal;

namespace GameMechanics.Combat;

/// <summary>
/// AP/FAT cost of an action (base cost plus boosts).
/// </summary>
public readonly record struct ActionCost(int AP, int FAT)
{
    /// <summary>
    /// An action's cost: 1 AP + 1 FAT, or 2 AP, plus any AP/FAT boost.
    /// </summary>
    public static ActionCost For(ActionCostType costType, int apBoost = 0, int fatBoost = 0) =>
        costType == ActionCostType.TwoAP
            ? new ActionCost(2 + apBoost, fatBoost)
            : new ActionCost(1 + apBoost, 1 + fatBoost);

    /// <summary>
    /// The cost an action screen offers first: 1 AP + 1 FAT when the character has both, else
    /// 2 AP when they have 2 AP, else 1 AP + 1 FAT (neither can be paid).
    /// </summary>
    public static ActionCostType DefaultType(int availableAP, int fatigue) =>
        availableAP >= 1 && fatigue >= 1 ? ActionCostType.OneAPOneFat
        : availableAP >= 2 ? ActionCostType.TwoAP
        : ActionCostType.OneAPOneFat;
}

/// <summary>
/// An action's roll (<see cref="CombatService.RollAction"/>).
/// </summary>
/// <param name="AbilityScore">The action's AS: skill AS + boost + multiple-action penalty.</param>
/// <param name="MultipleActionPenalty">The penalty included in the AS (0 or -1).</param>
/// <param name="Roll">The 4dF+ roll.</param>
public readonly record struct ActionRoll(int AbilityScore, int MultipleActionPenalty, int Roll)
{
    /// <summary>AS + roll: the AV of an attack, the TV of an active defense, the result of a check.</summary>
    public int Total => AbilityScore + Roll;
}

/// <summary>
/// What a skill or attribute check did (<see cref="CombatService.UseSkill"/>,
/// <see cref="CombatService.CheckAttribute"/>).
/// </summary>
/// <param name="Name">The skill or attribute checked.</param>
/// <param name="Roll">The roll, or null when the skill started pre-use concentration instead.</param>
/// <param name="TargetValue">The TV rolled against.</param>
/// <param name="StartedPreUseConcentration">The skill needs concentration first: it started, and
/// the roll comes when it completes (<see cref="CombatService.CompletePreUseSkill"/>).</param>
/// <param name="ConcentrationRounds">Rounds of the concentration started (pre-use, or post-use
/// after a success), or 0.</param>
/// <param name="ConcentrationNote">The concentration taking this action ended, or null.</param>
/// <param name="Light">The light's AS modifier included in the roll (stage 16), or null when none.</param>
/// <param name="TakesRounds">The check takes a full round (1) or N rounds (design/ACTIONS.md "How Long an Action
/// Takes"): it started a full-round action, and the roll comes when that completes; 0 when it was rolled now.</param>
public sealed record SkillCheckOutcome(
    string Name,
    ActionRoll? Roll,
    int TargetValue,
    bool StartedPreUseConcentration,
    int ConcentrationRounds,
    string? ConcentrationNote,
    Map.LightModifier? Light = null,
    int TakesRounds = 0)
{
    /// <summary>It started a full-round (or N-round) action, rolled when that completes.</summary>
    public bool StartedFullRoundAction => Roll == null && TakesRounds > 0;

    /// <summary>Roll total - TV; 0 when nothing was rolled.</summary>
    public int SuccessValue => Roll is { } r ? r.Total - TargetValue : 0;

    public bool Succeeded => Roll != null && SuccessValue >= 0;

    /// <summary>The result as the activity log shows it.</summary>
    public string Describe(string characterName) => Roll is not { } r
        ? StartedFullRoundAction
            ? $"{characterName}: begins {Name}, taking {ActionDuration.Describe(TakesRounds)} (rolled {ActionDuration.WhenItTakesEffect(TakesRounds)}" +
              (Light is { Value: not 0 } fullRoundLight ? $", {fullRoundLight.Describe("AS")}" : "") + ")"
            : $"{characterName}: begins concentrating to use {Name} ({ConcentrationRounds} rounds; rolled when complete" +
          (Light is { Value: not 0 } carried ? $", {carried.Describe("AS")}" : "") + ")"
        : $"{characterName}: {Name}{(Light is { Value: not 0 } light ? $" ({light.Describe("AS")})" : "")} AS {r.AbilityScore} + 4dF+ ({(r.Roll >= 0 ? "+" : "")}{r.Roll}) = {r.Total} vs TV {TargetValue} -> SV {(SuccessValue >= 0 ? "+" : "")}{SuccessValue}" +
          (ConcentrationRounds > 0 ? $"; concentrating {ConcentrationRounds} rounds" : "");

    /// <summary>
    /// The roll made when pre-use concentration completed (<see cref="CombatService.CompletePreUseSkill"/>), as the
    /// activity log shows it: "Alia's Lockpick, concentration complete (-4 AS (dark)): AS 10 + 4dF+ (+3) = 13 vs TV 10,
    /// success (SV +3)".
    /// </summary>
    /// <param name="completed">What completed: "concentration complete", or "takes effect" for a full-round action.</param>
    public string DescribeAfterConcentration(string characterName, string completed = "concentration complete") => Roll is not { } r
        ? $"{characterName}'s {Name}, {completed}: not rolled."
        : $"{characterName}'s {Name}, {completed}{(Light is { Value: not 0 } light ? $" ({light.Describe("AS")})" : "")}: " +
          $"AS {r.AbilityScore} + 4dF+ ({(r.Roll >= 0 ? "+" : "")}{r.Roll}) = {r.Total} vs TV {TargetValue}, " +
          $"{(Succeeded ? "success" : "failure")} (SV {(SuccessValue >= 0 ? "+" : "")}{SuccessValue})" +
          (ConcentrationRounds > 0 ? $"; concentrating {ConcentrationRounds} round{(ConcentrationRounds == 1 ? "" : "s")}" : "");
}

/// <summary>
/// What a completed pre-use concentration did (<see cref="CombatService.CompletePreUseSkill"/>).
/// </summary>
/// <param name="Message">For the activity log: the roll, or why it wasn't rolled.</param>
/// <param name="Outcome">The roll, or null when it wasn't rolled (the character can't act, or no longer has the skill).</param>
public sealed record PreUseSkillCompletion(string Message, SkillCheckOutcome? Outcome);

/// <summary>
/// A search's one noticing roll (<see cref="CombatService.Search"/>; design/BATTLE_MAP.md "Built (stage 22)").
/// </summary>
/// <param name="SkillName">The skill rolled (Awareness).</param>
/// <param name="Roll">Its AS (skill AS + boost + multiple-action penalty) and 4dF+.</param>
/// <param name="ConcentrationNote">The concentration taking this action ended, or null.</param>
public sealed record SearchRoll(string SkillName, ActionRoll Roll, string? ConcentrationNote);

/// <summary>
/// What applying a hit did to the defender.
/// </summary>
public sealed class HitOutcome
{
    /// <summary>
    /// What the exchange did to the defender's concentration, or null when they weren't
    /// concentrating (<see cref="CombatService.CheckConcentrationUnderAttack"/>).
    /// </summary>
    public string? ConcentrationNote { get; init; }

    public bool Applied { get; init; }
    public int FatigueDamage { get; init; }
    public int VitalityDamage { get; init; }
    public int Wounds { get; init; }
    /// <summary>Shield/armor durability changes, one line per item.</summary>
    public IReadOnlyList<string> DurabilityChanges { get; init; } = [];
    public IReadOnlyList<string> EffectsApplied { get; init; } = [];

    /// <summary>
    /// What a power's dispel removed from the defender when its hit landed (stage 11), each line logged on its
    /// own ("Dispel bolt removes Haste from Bo."), not as an on-hit effect (review finding 7).
    /// </summary>
    public IReadOnlyList<string> EffectsDispelled { get; init; } = [];

    /// <summary>A power's RV reading the app doesn't apply itself ("Sense: RVr Good", stage 5d), for the GM; null for none.</summary>
    public string? ScaleReading { get; init; }

    /// <summary>
    /// Lines for the GM's eyes only (the third review's finding 2), never the public "Warning: ..." line: a
    /// dispel's "still sustains" notes ("&lt;caster&gt; still sustains &lt;effect&gt;, which was dispelled: end
    /// it."), which <see cref="ExchangePayments.LogHit"/> logs GM-only. Empty when there are none.
    /// </summary>
    public IReadOnlyList<string> GmNotes { get; init; } = [];

    public string? Warning { get; init; }
}

/// <summary>
/// What a fixed amount of damage did (<see cref="CombatService.ApplyFixedDamageAsync"/>: a battle map
/// trigger's damage, stage 24).
/// </summary>
public sealed class FixedDamageOutcome
{
    public int FatigueDamage { get; init; }
    public int VitalityDamage { get; init; }
    public int Wounds { get; init; }
    public HitLocation Location { get; init; }

    /// <summary>The armor took all of it.</summary>
    public bool FullyAbsorbed { get; init; }

    /// <summary>Armor durability changes, one line per item.</summary>
    public IReadOnlyList<string> DurabilityChanges { get; init; } = [];

    /// <summary>The concentration it broke (it incapacitates), or null.</summary>
    public string? ConcentrationNote { get; init; }

    /// <summary>The damage resolution's breakdown (absorption, the damage roll).</summary>
    public string Summary { get; init; } = string.Empty;

    /// <summary>"3 FAT and 1 VIT damage and 1 wound(s) to Torso", "no damage (the armor took it all)" or "no damage".</summary>
    public string Dealt => FullyAbsorbed ? "no damage (the armor took it all)"
        : FatigueDamage + VitalityDamage + Wounds == 0 ? "no damage"
        : $"{FatigueDamage} FAT and {VitalityDamage} VIT damage" + (Wounds > 0 ? $" and {Wounds} wound(s) to {Location}" : "");
}

/// <summary>
/// What a resolved attack did to the attacker (Physicality penalty).
/// </summary>
public sealed class AttackerOutcome
{
    /// <summary>The concentration the attack ended, or null.</summary>
    public string? ConcentrationNote { get; init; }

    /// <summary>A successful medical action's treatment that started, or null.</summary>
    public string? TreatmentNote { get; init; }

    /// <summary>On-hit effects the attack put on the attacker itself (a self-buff, life-steal).</summary>
    public IReadOnlyList<string> EffectsApplied { get; init; } = [];

    /// <summary>Whether the attacker changed (save it).</summary>
    public bool Changed => ConcentrationNote != null || TreatmentNote != null || PhysicalityPenaltyDescription != null
        || EffectsApplied.Count > 0;

    public string? PhysicalityPenaltyDescription { get; init; }
}

/// <summary>
/// The state changes of a targeted combat exchange, independent of any UI: paying and
/// refunding action costs, applying a hit to the defender, and the attacker's aftermath
/// (ammo, Physicality penalty). <see cref="ITargetingInteractionManager"/> coordinates the
/// exchange and rolls the dice; this service changes the characters.
/// </summary>
/// <remarks>
/// Methods that take a <see cref="CharacterEdit"/> change it in memory and leave saving to
/// the caller, which usually holds the object for display.
/// </remarks>
public class CombatService
{
    private readonly IChildDataPortal<EffectRecord> _effectPortal;
    private readonly AttackEffectService _attackEffects;
    private readonly IItemTemplateDal _templateDal;
    private readonly IEffectTemplateDal _effectTemplates;
    private readonly ICharacterItemDal _itemDal;
    private readonly ISkillDal _skillDal;
    private readonly IDiceRoller _diceRoller;
    private readonly ApplicationContext _applicationContext;

    public CombatService(
        IChildDataPortal<EffectRecord> effectPortal,
        AttackEffectService attackEffects,
        IItemTemplateDal templateDal,
        ICharacterItemDal itemDal,
        ISkillDal skillDal,
        IDiceRoller diceRoller,
        ApplicationContext applicationContext,
        IEffectTemplateDal effectTemplates)
    {
        _effectTemplates = effectTemplates;
        _applicationContext = applicationContext;
        _effectPortal = effectPortal;
        _attackEffects = attackEffects;
        _templateDal = templateDal;
        _itemDal = itemDal;
        _skillDal = skillDal;
        _diceRoller = diceRoller;
    }

    #region Action costs

    /// <summary>
    /// Cost of an attack: 1 AP + 1 FAT, or 2 AP, plus any AP/FAT boost.
    /// </summary>
    public static ActionCost GetAttackCost(TargetingAttackerData data) =>
        GetCost(data.ActionCostType, data.APBoost, data.FATBoost);

    /// <summary>
    /// Cost of a defense, or null when it costs nothing. Dodge, shield block and a parry outside
    /// parry mode are actions: 1 AP + 1 FAT (or 2 AP) plus any boost. A parry in parry mode is
    /// free, but a boost on it is still paid (<see cref="IsFreeParryWithBoost"/>). A passive
    /// defense costs nothing.
    /// </summary>
    public static ActionCost? GetDefenseCost(TargetingDefenderData data)
    {
        // An instant cast as the defense (stage 5e) is paid as its cast, at lock-in, never refunded
        if (data.DefenseType == DefenseType.Power)
            return null;
        if (IsActiveDefense(data))
            return GetCost(data.DefenseCostType, data.APBoost, data.FATBoost);
        if (IsFreeParryWithBoost(data))
            return new ActionCost(data.APBoost, data.FATBoost);
        return null;
    }

    /// <summary>A defense that is an action (costs AP and counts as an action).</summary>
    public static bool IsActiveDefense(TargetingDefenderData data) =>
        data.DefenseType == DefenseType.Dodge ||
        data.DefenseType == DefenseType.ShieldBlock ||
        (data.DefenseType == DefenseType.Parry && !data.IsInParryMode);

    /// <summary>
    /// A parry in parry mode with a boost: the parry is free and not an action, but the boost's
    /// AP and FAT are paid.
    /// </summary>
    public static bool IsFreeParryWithBoost(TargetingDefenderData data) =>
        data.DefenseType == DefenseType.Parry && data.IsInParryMode && (data.APBoost > 0 || data.FATBoost > 0);

    private static ActionCost GetCost(ActionCostType costType, int apBoost, int fatBoost) =>
        ActionCost.For(costType, apBoost, fatBoost);

    /// <summary>
    /// Whether the attacker has the AP and FAT for the attack as it stands. Check before
    /// <see cref="PayAttackCost"/>: the character may have changed since the attack was built.
    /// </summary>
    public bool CanPayAttackCost(CharacterEdit attacker, TargetingAttackerData data) =>
        attacker.ActionPoints.CanPay(GetAttackCost(data));

    /// <summary>
    /// Whether the defender can make the defense as it stands (<see cref="DefenseRefusal"/> is
    /// null). Check before <see cref="PayDefenseCost"/>.
    /// </summary>
    public bool CanPayDefenseCost(CharacterEdit defender, TargetingDefenderData data) =>
        DefenseRefusal(defender, data) is null;

    /// <summary>
    /// Why the defender can't make the defense now, or null if they can: a free parry chosen
    /// while in parry mode when they no longer are (the defense was built from an older copy;
    /// choose again), or not enough AP or FAT for its cost (a passive defense is free).
    /// </summary>
    public static string? DefenseRefusal(CharacterEdit defender, TargetingDefenderData data)
    {
        if (data.DefenseType == DefenseType.Parry && data.IsInParryMode && !CombatStanceBehavior.IsInParryMode(defender))
            return $"{defender.Name} is no longer in parry mode: choose the defense again.";
        // An active defense may be paid from AP a full-round action holds (it spoils the action)
        if (GetDefenseCost(data) is { } cost &&
            !(IsActiveDefense(data) ? CanPayActiveDefense(defender, cost) : defender.ActionPoints.CanPay(cost)))
            return FullRoundActions.HeldRefusal(defender) ?? "Not enough AP or FAT left for this defense.";
        return null;
    }

    /// <summary>
    /// Whether the character can pay <paramref name="cost"/> for an active defense: as any action
    /// (<see cref="ActionPoints.CanPay(ActionCost)"/>), or out of the AP a full-round action holds this
    /// round (Rocky 2026-12-07: an active defense is allowed and spoils the action; design/ACTIONS.md
    /// "How Long an Action Takes"). The Defend screen's affordability and <see cref="DefenseRefusal"/> use it.
    /// </summary>
    public static bool CanPayActiveDefense(CharacterEdit character, ActionCost cost)
    {
        var ap = character.ActionPoints;
        if (ap.CanPay(cost))
            return true;
        return FullRoundActions.Current(character) is { IsFirstRound: true } && character.CanAct
            && ap.Available + ap.Locked >= cost.AP && character.Fatigue.Value >= cost.FAT;
    }

    /// <summary>
    /// The Defend screen's active defense spoils a full-round action holding the round (it breaks the
    /// concentration, which gives back the held AP, before the defense is paid). Returns what happened,
    /// or null when no full-round action holds the round. (A targeted exchange's defense is paid from
    /// the held AP instead, and breaks the concentration when it resolves.)
    /// </summary>
    public static string? SpoilFullRoundActionForDefense(CharacterEdit character)
    {
        if (FullRoundActions.Current(character) is not { IsFirstRound: true } action)
            return null;
        ConcentrationBehavior.BreakConcentration(character, "Chose active defense - full-round action spoiled");
        return $"{character.Name}'s {action.Name} is spoiled: an active defense is an action.";
    }

    /// <summary>
    /// Charges the attacker when they lock in their attack, which ends parry mode. Throws
    /// <see cref="InvalidOperationException"/> if they can't pay (<see cref="CanPayAttackCost"/>).
    /// </summary>
    public void PayAttackCost(CharacterEdit attacker, TargetingAttackerData data)
    {
        string? parryMode = CurrentParryMode(attacker);
        Charge(attacker, GetAttackCost(data));
        data.ParryModeSkillName = parryMode;
    }

    /// <summary>
    /// Gives back what <see cref="PayAttackCost"/> charged, when a confirmed attack is cancelled,
    /// and puts the attacker back in the parry mode the attack ended.
    /// </summary>
    public void RefundAttackCost(CharacterEdit attacker, TargetingAttackerData data)
    {
        Refund(attacker, GetAttackCost(data));
        RestoreParryMode(attacker, data.ParryModeSkillName);
    }

    /// <summary>
    /// Charges the defender for the defense: an active defense as an action (which ends parry
    /// mode, unless it's a parry), a free parry's boost as a cost that isn't an action. Returns
    /// false, and charges nothing, when the defense costs nothing. Throws
    /// <see cref="InvalidOperationException"/> if they can't pay (<see cref="CanPayDefenseCost"/>).
    /// </summary>
    public bool PayDefenseCost(CharacterEdit defender, TargetingDefenderData data)
    {
        if (DefenseRefusal(defender, data) is { } refusal)
            throw new InvalidOperationException(refusal);
        var cost = GetDefenseCost(data);
        if (cost is null) return false;
        if (IsActiveDefense(data))
        {
            bool endsParryMode = data.DefenseType != DefenseType.Parry;
            string? parryMode = endsParryMode ? CurrentParryMode(defender) : null;
            // Paid out of the AP a full-round action holds (it's spoiled when the exchange resolves:
            // CheckConcentrationUnderAttack, which gives back the rest)
            int fromHeld = defender.ActionPoints.CanPay(cost.Value) ? 0 : cost.Value.AP - defender.ActionPoints.Available;
            defender.ActionPoints.TakeFromHeld(fromHeld);
            Charge(defender, cost.Value, endsParryMode);
            data.ParryModeSkillName = parryMode;
            data.PaidFromHeldAP = fromHeld;
        }
        else
        {
            ChargeNonAction(defender, cost.Value);
        }
        return true;
    }

    /// <summary>
    /// Gives back what <see cref="PayDefenseCost"/> charged, and the parry mode a dodge or block
    /// ended. Returns false when the defense cost nothing.
    /// </summary>
    public bool RefundDefenseCost(CharacterEdit defender, TargetingDefenderData data)
    {
        var cost = GetDefenseCost(data);
        if (cost is null) return false;
        if (IsActiveDefense(data))
        {
            Refund(defender, cost.Value);
            if (data.DefenseType != DefenseType.Parry)
                RestoreParryMode(defender, data.ParryModeSkillName);
            // AP taken from a full-round action's hold goes back to it while the action still runs
            if (data.PaidFromHeldAP > 0 && FullRoundActions.Current(defender) is { IsFirstRound: true })
                defender.ActionPoints.ReturnToHeld(data.PaidFromHeldAP);
        }
        else
        {
            defender.ActionPoints.Refund(cost.Value);
        }
        return true;
    }

    /// <summary>
    /// Enters parry mode with <paramref name="weaponSkillName"/>: an action, paid with
    /// <paramref name="cost"/> (1 AP + 1 FAT, or 2 AP). Its parries are then free until the
    /// character takes another action. Throws <see cref="InvalidOperationException"/> if the
    /// character can't pay.
    /// </summary>
    public void EnterParryMode(CharacterEdit character, string weaponSkillName, ActionCost cost)
    {
        Charge(character, cost);
        CombatStanceBehavior.EnterParryMode(character, _effectPortal, weaponSkillName);
    }

    /// <summary>
    /// Why the character can't take up <paramref name="stance"/> now, or null if they can:
    /// already in it; parry mode needs a melee weapon in hand and its cost
    /// (<paramref name="parryModeCost"/>, an action); Block with Shield needs a shield.
    /// </summary>
    public static string? StanceRefusal(CharacterEdit character, CombatStance stance, DefenseOptions options, ActionCost parryModeCost)
    {
        if (CombatStanceBehavior.GetStance(character) == stance)
            return $"{character.Name} is already in {Describe(stance)}.";
        switch (stance)
        {
            case CombatStance.ParryMode when !options.HasParryWeapon:
                return $"{character.Name} needs a melee weapon in hand to enter parry mode.";
            case CombatStance.ParryMode when character.CannotActReason is { } cannotAct:
                return $"{cannotAct}: {character.Name} can't enter parry mode.";
            case CombatStance.ParryMode when !character.ActionPoints.CanPay(parryModeCost):
                return FullRoundActions.HeldRefusal(character)
                    ?? $"{character.Name} doesn't have the AP and FAT to enter parry mode ({parryModeCost.AP} AP + {parryModeCost.FAT} FAT).";
            case CombatStance.BlockWithShield when !options.HasShield:
                return $"{character.Name} needs a shield to block with.";
            default:
                return null;
        }
    }

    /// <summary>
    /// Changes the character's stance: Normal, Dodge Focus and Block with Shield are free; parry
    /// mode is an action paid with <paramref name="parryModeCost"/>, parrying with the melee
    /// weapon in hand (<paramref name="options"/>). Any change ends the stance before. Throws
    /// <see cref="InvalidOperationException"/> when <see cref="StanceRefusal"/> refuses it.
    /// </summary>
    public void SetStance(CharacterEdit character, CombatStance stance, DefenseOptions options, ActionCost parryModeCost)
    {
        if (StanceRefusal(character, stance, options, parryModeCost) is { } refusal)
            throw new InvalidOperationException(refusal);
        switch (stance)
        {
            case CombatStance.Normal:
                CombatStanceBehavior.ClearStance(character);
                break;
            case CombatStance.ParryMode:
                CombatStanceBehavior.ClearStance(character);
                EnterParryMode(character, options.ParrySkillName ?? "", parryModeCost);
                break;
            default:
                CombatStanceBehavior.EnterFreeStance(character, _effectPortal, stance);
                break;
        }
    }

    /// <summary>A stance as players read it: "Normal stance", "parry mode", "Dodge Focus", "Block with Shield".</summary>
    public static string Describe(CombatStance stance) => stance switch
    {
        CombatStance.ParryMode => "parry mode",
        CombatStance.DodgeFocus => CombatStanceBehavior.DodgeFocusName,
        CombatStance.BlockWithShield => CombatStanceBehavior.BlockWithShieldName,
        _ => "Normal stance"
    };

    // Refuses what the character can't pay: FAT can't be overdrawn (spending the last of it
    // floors at 0 with the FAT-0 penalty), so a refund of an overdrawn cost would give back
    // FAT that was never taken. Taking an action other than a parry ends parry mode
    // (COMBAT_SYSTEM.md "Active Defense: Parry").
    internal static void Charge(CharacterEdit character, ActionCost cost, bool endsParryMode = true)
    {
        if (!character.ActionPoints.CanPay(cost))
            throw new InvalidOperationException(CannotPay(character, cost));
        character.ActionPoints.PayAction(cost);
        if (endsParryMode)
            CombatStanceBehavior.EndParryMode(character);
    }

    // A cost that isn't an action (a free parry's boost): not counted, ends nothing
    private static void ChargeNonAction(CharacterEdit character, ActionCost cost)
    {
        if (!character.ActionPoints.CanPay(cost))
            throw new InvalidOperationException(CannotPay(character, cost));
        character.ActionPoints.Pay(cost);
    }

    /// <summary>
    /// Why the character can't pay <paramref name="cost"/>: a full-round action holds its round
    /// (<see cref="FullRoundActions.HeldRefusal"/>), or it doesn't have the AP and FAT. Call when
    /// <see cref="ActionPoints.CanPay(ActionCost)"/> fails.
    /// </summary>
    public static string CannotPay(CharacterEdit character, ActionCost cost) =>
        FullRoundActions.HeldRefusal(character)
        ?? $"{character.Name} doesn't have the AP and FAT for this ({cost.AP} AP + {cost.FAT} FAT).";

    private static void Refund(CharacterEdit character, ActionCost cost) =>
        character.ActionPoints.RefundAction(cost);

    // The weapon skill of the parry mode the character is in, or null
    private static string? CurrentParryMode(CharacterEdit character) =>
        CombatStanceBehavior.IsInParryMode(character) ? CombatStanceBehavior.GetParrySkillName(character) : null;

    // A cancelled action doesn't end parry mode: put back the parry mode the payment ended,
    // unless the character has taken up another stance since
    private void RestoreParryMode(CharacterEdit character, string? parryModeSkillName)
    {
        // null: not in parry mode when paid ("" is parry mode with a weapon that names no skill)
        if (parryModeSkillName is null || CombatStanceBehavior.GetActiveStanceName(character) != null)
            return;
        CombatStanceBehavior.EnterParryMode(character, _effectPortal, parryModeSkillName);
    }

    #endregion

    #region Actions outside a targeted exchange (the Play page's action modes)

    /// <summary>
    /// Pays for an action and returns the multiple-action penalty (0 or -1) read before it was
    /// counted, for an action whose roll is made elsewhere (e.g. a resolver). Taking the action
    /// ends parry mode. Throws <see cref="InvalidOperationException"/> if the character can't pay
    /// (<see cref="ActionPoints.CanPay(ActionCost)"/>).
    /// </summary>
    public int PayAction(CharacterEdit character, ActionCost cost)
    {
        int penalty = ActionAbilityScore.MultipleActionPenalty(character);
        Charge(character, cost);
        return penalty;
    }

    /// <summary>
    /// Takes an action that rolls against a TV: the action's AS is <paramref name="skillAS"/> +
    /// <paramref name="boost"/> + the multiple-action penalty (read before the action is counted,
    /// design/ACTIONS.md), then the cost is paid and 4dF+ rolled. Ends parry mode, unless
    /// <paramref name="isParry"/> (a paid parry outside parry mode). Throws
    /// <see cref="InvalidOperationException"/> if the character can't pay.
    /// </summary>
    /// <param name="skillAS">The skill AS (<see cref="SkillEdit.AbilityScore"/>) or
    /// <see cref="ActionAbilityScore.ForAttribute"/>, with any weapon AV modifier.</param>
    public ActionRoll RollAction(CharacterEdit character, int skillAS, ActionCost cost, int boost = 0, bool isParry = false)
    {
        int penalty = ActionAbilityScore.MultipleActionPenalty(character);
        Charge(character, cost, endsParryMode: !isParry);
        return new ActionRoll(skillAS + boost + penalty, penalty, _diceRoller.Roll4dFPlus());
    }

    /// <summary>
    /// A parry in parry mode: not an action (no multiple-action penalty, nothing counted), but a
    /// boost is paid (<paramref name="boostCost"/>, as a cost that isn't an action). Rolls
    /// <paramref name="parryAS"/> + <paramref name="boost"/> + 4dF+. Throws
    /// <see cref="InvalidOperationException"/> if the character can't pay the boost (or can't
    /// act).
    /// </summary>
    public ActionRoll RollFreeParry(CharacterEdit character, int parryAS, ActionCost boostCost, int boost = 0)
    {
        if (boostCost.AP > 0 || boostCost.FAT > 0)
            ChargeNonAction(character, boostCost);
        else if (!character.CanAct)
            throw new InvalidOperationException($"{character.Name} can't parry: {character.CannotActReason}.");
        return new ActionRoll(parryAS + boost, 0, _diceRoller.Roll4dFPlus());
    }

    /// <summary>
    /// An active shield block: pays for it (an action) and rolls Shield AS + boost + the
    /// multiple-action penalty + 4dF+ vs TV 8, the same roll as a targeted exchange's block.
    /// Throws <see cref="InvalidOperationException"/> if the defender can't pay.
    /// </summary>
    public ShieldBlockCheck ShieldBlock(CharacterEdit defender, int shieldAS, ActionCost cost, int boost = 0)
    {
        int penalty = PayAction(defender, cost);
        return CombatChecks.ShieldBlock(shieldAS + boost + penalty, _diceRoller);
    }

    /// <summary>
    /// Why the character can't use <paramref name="skill"/> now, or null: it can't act or pay, or
    /// it's already concentrating before using this skill (the roll comes when that completes).
    /// </summary>
    public static string? SkillCheckRefusal(CharacterEdit character, SkillCheckContext skill, ActionCost cost)
    {
        if (character.CannotActReason is { } cannotAct)
            return $"{cannotAct}: {character.Name} can't use a skill.";
        // A full-round or longer skill takes the whole round (design/ACTIONS.md "How Long an Action Takes")
        if (skill.TakesRounds > 0 && FullRoundActions.Refusal(character, LongActionWhat(skill.Name, skill.TakesRounds)) is { } fullRound)
            return fullRound;
        if (!character.ActionPoints.CanPay(cost))
            return CannotPay(character, cost);
        if (skill.PreUseConcentrationRounds > 0 && !string.IsNullOrEmpty(skill.SkillId) &&
            character.GetConcentrationEffect() is { } effect &&
            ConcentrationState.FromJson(effect.BehaviorState) is { ConcentrationType: "PreUseSkill" } state &&
            SkillUsePayload.FromJson(state.DeferredActionPayload)?.SkillId == skill.SkillId)
            return $"{character.Name} is already concentrating to use {skill.Name}; it's rolled when that completes.";
        return null;
    }

    /// <summary>
    /// Uses a skill (the Play page's skill check, an NPC agent's <c>use_skill</c>): an action, so it
    /// ends concentration (the Play page asks first). A skill that takes a full round or longer
    /// (<see cref="SkillCheckContext.TakesRounds"/>, design/ACTIONS.md "How Long an Action Takes") starts a
    /// full-round action instead of rolling (paid now, the round's other AP held), and the roll comes when it
    /// completes (<see cref="CompleteFullRoundCheck"/>). A skill with pre-use concentration starts it
    /// instead of rolling: the action and boost are paid now, and the roll comes when it completes
    /// (<see cref="CompletePreUseSkill"/>, with the TV, boost, multiple-action penalty and light
    /// carried in its <see cref="SkillUsePayload"/>). Otherwise it rolls the skill AS + boost
    /// + multiple-action penalty + 4dF+ vs <paramref name="targetValue"/>; a success with post-use
    /// concentration starts that. Throws <see cref="InvalidOperationException"/> when
    /// <see cref="SkillCheckRefusal"/> refuses it.
    /// </summary>
    /// <param name="light">The light's AS modifier (stage 16, <see cref="Map.LightRules.ForCheck"/>, as suggested or
    /// changed by the GM): added to the skill AS for the roll.</param>
    public SkillCheckOutcome UseSkill(CharacterEdit character, SkillCheckContext skill, int targetValue, ActionCost cost, int boost = 0,
        Map.LightModifier? light = null)
    {
        if (SkillCheckRefusal(character, skill, cost) is { } refusal)
            throw new InvalidOperationException(refusal);

        if (skill.TakesRounds > 0)
        {
            // It takes the whole round (or N), so nothing came before it: the penalty is 0, read as RollAction does
            int fullRoundPenalty = ActionAbilityScore.MultipleActionPenalty(character);
            var carried = light is { Value: not 0 } ? light : null;
            string? brokeFull = StartFullRoundAction(character, new FullRoundActionPayload
            {
                Kind = FullRoundActionKind.Check,
                Name = skill.Name,
                Rounds = skill.TakesRounds,
                Check = new SkillUsePayload
                {
                    SkillId = skill.SkillId,
                    SkillName = skill.Name,
                    TargetValue = targetValue,
                    Boost = boost,
                    MultipleActionPenalty = fullRoundPenalty,
                    LightModifier = carried?.Value ?? 0,
                    LightReason = carried?.Reason
                }
            }, () => Charge(character, cost));
            return new SkillCheckOutcome(skill.Name, null, targetValue, StartedPreUseConcentration: false,
                ConcentrationRounds: 0, ConcentrationNote: brokeFull, Light: carried, TakesRounds: skill.TakesRounds);
        }

        if (skill.PreUseConcentrationRounds > 0)
        {
            string? brokePre = EndConcentrationForAction(character, "Started new concentration");
            // The penalty as RollAction reads it (before the action is counted): the roll at completion takes it
            int penalty = ActionAbilityScore.MultipleActionPenalty(character);
            var preEffect = _effectPortal.CreateChild(Threa.Dal.Dto.EffectType.Concentration, $"Concentrating: {skill.Name}", null, (int?)null,
                ConcentrationBehavior.CreatePreUseSkillState(skillId: skill.SkillId, skillName: skill.Name,
                    concentrationRounds: skill.PreUseConcentrationRounds, light: light is { Value: not 0 } ? light : null,
                    targetValue: targetValue, boost: boost, multipleActionPenalty: penalty));
            // Started before it's paid: a concentration the effects refuse is neither paid nor reported as started
            if (!character.Effects.AddEffect(preEffect))
                throw new InvalidOperationException($"{character.Name} can't start concentrating on {skill.Name} now.");
            PayAction(character, cost);
            // A new pre-use check: the last one's result (or "interrupted") no longer answers for it
            character.LastConcentrationCheck = null;
            character.LastConcentrationCheckAt = null;
            // Stage 16: the light's modifier is carried on the deferred roll (SkillUsePayload.LightModifier)
            return new SkillCheckOutcome(skill.Name, null, targetValue, StartedPreUseConcentration: true,
                ConcentrationRounds: skill.PreUseConcentrationRounds, ConcentrationNote: brokePre,
                Light: light is { Value: not 0 } ? light : null);
        }

        string? broke = EndConcentrationForAction(character, "Took action");
        var roll = RollAction(character, skill.AbilityScore + (light?.Value ?? 0), cost, boost);
        int postRounds = roll.Total - targetValue >= 0 ? StartPostUseConcentration(character, skill) : 0;
        return new SkillCheckOutcome(skill.Name, roll, targetValue, StartedPreUseConcentration: false,
            ConcentrationRounds: postRounds, ConcentrationNote: broke, Light: light is { Value: not 0 } ? light : null);
    }

    /// <summary>
    /// The roll of a skill whose pre-use concentration just completed (the time system calls it, once, at
    /// the round the concentration completes): the skill's AS as it stands now
    /// (<see cref="SkillCheckContext.Find"/>: effects and wounds since the start count) + the boost, the
    /// multiple-action penalty and the light stored when it started (<see cref="SkillUsePayload"/>) +
    /// 4dF+ vs the stored TV. Nothing more is paid (the action and boost were paid at the start). A success
    /// with post-use concentration starts that, as <see cref="UseSkill"/> does. A character who can't act
    /// now (passed out, dead) or no longer has the skill isn't rolled. Either way the result is kept on the
    /// character (<see cref="CharacterEdit.LastConcentrationCheck"/>, where an NPC agent reads it).
    /// </summary>
    /// <param name="completed">What completed, as the message says it: "concentration complete" (pre-use), or
    /// "takes effect" (a full-round skill check, <see cref="CompleteFullRoundCheck"/>).</param>
    public PreUseSkillCompletion CompletePreUseSkill(CharacterEdit character, SkillUsePayload payload,
        string completed = "concentration complete")
    {
        var skill = (string.IsNullOrEmpty(payload.SkillId) ? null : SkillCheckContext.Find(character, payload.SkillId))
            ?? (string.IsNullOrEmpty(payload.SkillName) ? null : SkillCheckContext.Find(character, payload.SkillName));
        string skillName = skill?.Name ?? payload.SkillName;

        PreUseSkillCompletion completion;
        if (character.CannotActReason is { } cannotAct)
            completion = new($"{character.Name}'s {skillName}, {completed}: not rolled ({cannotAct}).", null);
        else if (skill == null)
            completion = new($"{character.Name}'s {skillName}, {completed}: not rolled ({character.Name} no longer has the skill).", null);
        else
        {
            var light = payload.LightModifier != 0 ? new Map.LightModifier(payload.LightModifier, payload.LightReason) : null;
            int targetValue = payload.TargetValue ?? GameRules.StandardTV;
            var roll = new ActionRoll(skill.AbilityScore + (light?.Value ?? 0) + payload.Boost + payload.MultipleActionPenalty,
                payload.MultipleActionPenalty, _diceRoller.Roll4dFPlus());
            int postRounds = roll.Total - targetValue >= 0 ? StartPostUseConcentration(character, skill) : 0;
            var outcome = new SkillCheckOutcome(skill.Name, roll, targetValue, StartedPreUseConcentration: false,
                ConcentrationRounds: postRounds, ConcentrationNote: null, Light: light);
            completion = new(outcome.DescribeAfterConcentration(character.Name, completed), outcome);
        }

        character.LastConcentrationCheck = completion.Message;
        character.LastConcentrationCheckAt = character.CurrentGameTimeSeconds;
        return completion;
    }

    /// <summary>
    /// The roll of a skill or attribute check that took a full round or longer (design/ACTIONS.md "How Long an
    /// Action Takes"), when its full-round action completes at the end of its last round (the time system and solo
    /// play call it, once, through <see cref="FullRoundActionCompleter"/>). A skill check is rolled as a completed
    /// pre-use concentration is (<see cref="CompletePreUseSkill"/>: the AS as it stands now, the boost, penalty, TV
    /// and light stored when it started); an attribute check rolls the attribute's AS now
    /// (<see cref="ActionAbilityScore.ForAttribute"/>) the same way. Nothing more is paid. A character who can't
    /// act now isn't rolled. The result is kept on the character (<see cref="CharacterEdit.LastConcentrationCheck"/>).
    /// </summary>
    public PreUseSkillCompletion CompleteFullRoundCheck(CharacterEdit character, FullRoundActionPayload payload)
    {
        var check = payload.Check ?? new SkillUsePayload { SkillName = payload.Name };
        if (string.IsNullOrEmpty(payload.Attribute))
            return CompletePreUseSkill(character, check, "takes effect");

        string name = string.IsNullOrWhiteSpace(check.SkillName) ? payload.Attribute : check.SkillName;
        PreUseSkillCompletion completion;
        if (character.CannotActReason is { } cannotAct)
            completion = new($"{character.Name}'s {name}, takes effect: not rolled ({cannotAct}).", null);
        else
        {
            int targetValue = check.TargetValue ?? GameRules.StandardTV;
            var roll = new ActionRoll(ActionAbilityScore.ForAttribute(character, payload.Attribute) + check.Boost + check.MultipleActionPenalty,
                check.MultipleActionPenalty, _diceRoller.Roll4dFPlus());
            var outcome = new SkillCheckOutcome(name == payload.Attribute ? name : $"{name} ({payload.Attribute})", roll, targetValue,
                StartedPreUseConcentration: false, ConcentrationRounds: 0, ConcentrationNote: null);
            completion = new(outcome.DescribeAfterConcentration(character.Name, "takes effect"), outcome);
        }
        character.LastConcentrationCheck = completion.Message;
        character.LastConcentrationCheckAt = character.CurrentGameTimeSeconds;
        return completion;
    }

    // A success's post-use concentration (UseSkill, CompletePreUseSkill): its rounds, or 0 when the skill has none
    private int StartPostUseConcentration(CharacterEdit character, SkillCheckContext skill)
    {
        if (skill.PostUseConcentrationRounds <= 0)
            return 0;
        // The skill's penalty rounds, 0 for none (an explicit config: without one the state's default penalty applies)
        var interruption = new InterruptionDebuffConfig
        {
            Name = $"{skill.Name} Concentration Broken",
            Description = $"Concentration on {skill.Name} was interrupted.",
            DurationRounds = Math.Max(0, skill.PostUseInterruptionPenaltyRounds),
            GlobalAsPenalty = -1
        };
        var postEffect = _effectPortal.CreateChild(Threa.Dal.Dto.EffectType.Concentration, $"Concentrating: {skill.Name}", null, (int?)null,
            ConcentrationBehavior.CreatePostUseSkillState(skillId: skill.SkillId, skillName: skill.Name,
                concentrationRounds: skill.PostUseConcentrationRounds, interruptionDebuff: interruption));
        return character.Effects.AddEffect(postEffect) ? skill.PostUseConcentrationRounds : 0;
    }

    /// <summary>
    /// An attribute check (the Play page's "Action", an NPC agent's <c>use_skill</c> with an
    /// attribute): an action that ends concentration, rolling the attribute's AS
    /// (<see cref="ActionAbilityScore.ForAttribute"/>) + boost + multiple-action penalty + 4dF+ vs
    /// <paramref name="targetValue"/>. One that takes a full round or longer (<paramref name="takesRounds"/>,
    /// the GM's ad hoc action: design/ACTIONS.md "How Long an Action Takes") starts a full-round action named
    /// <paramref name="name"/> instead, rolled when it completes (<see cref="CompleteFullRoundCheck"/>). Throws
    /// <see cref="InvalidOperationException"/> if the character can't act or pay.
    /// </summary>
    /// <param name="takesRounds">0 (one action, rolled now), 1 (a full round) or N rounds.</param>
    /// <param name="name">What the action is ("Climb the wall"), for a full-round one; the attribute when null.</param>
    public SkillCheckOutcome CheckAttribute(CharacterEdit character, string attribute, int targetValue, ActionCost cost, int boost = 0,
        int takesRounds = 0, string? name = null)
    {
        if (character.CannotActReason is { } cannotAct)
            throw new InvalidOperationException($"{cannotAct}: {character.Name} can't act.");
        string actionName = string.IsNullOrWhiteSpace(name) ? attribute : name.Trim();
        if (takesRounds > 0)
        {
            if (LongActionRefusal(character, actionName, takesRounds, cost) is { } refusal)
                throw new InvalidOperationException(refusal);
            int penalty = ActionAbilityScore.MultipleActionPenalty(character);
            string? brokeFull = StartFullRoundAction(character, new FullRoundActionPayload
            {
                Kind = FullRoundActionKind.Check,
                Name = actionName,
                Rounds = takesRounds,
                Attribute = attribute,
                Check = new SkillUsePayload { SkillName = actionName, TargetValue = targetValue, Boost = boost, MultipleActionPenalty = penalty }
            }, () => Charge(character, cost));
            return new SkillCheckOutcome(actionName == attribute ? attribute : $"{actionName} ({attribute})", null, targetValue,
                StartedPreUseConcentration: false, ConcentrationRounds: 0, ConcentrationNote: brokeFull, TakesRounds: takesRounds);
        }
        // Refuse before anything changes: an unaffordable check doesn't end concentration
        if (!character.ActionPoints.CanPay(cost))
            throw new InvalidOperationException(CannotPay(character, cost));
        string? broke = EndConcentrationForAction(character, "Took action");
        var roll = RollAction(character, ActionAbilityScore.ForAttribute(character, attribute), cost, boost);
        return new SkillCheckOutcome(attribute, roll, targetValue, StartedPreUseConcentration: false,
            ConcentrationRounds: 0, ConcentrationNote: broke);
    }

    /// <summary>
    /// Why <paramref name="healer"/> can't give medical treatment with <paramref name="skill"/> now,
    /// or null: it isn't a medical skill (First-Aid, Nursing, Doctor...), or the healer can't act or pay.
    /// </summary>
    public static string? TreatmentRefusal(CharacterEdit healer, SkillEdit skill, ActionCost cost)
    {
        if (!skill.IsMedicalSkill)
            return $"{skill.Name} isn't a medical skill.";
        if (healer.CannotActReason is { } cannotAct)
            return $"{cannotAct}: {healer.Name} can't treat anyone.";
        if (!healer.ActionPoints.CanPay(cost))
            return CannotPay(healer, cost);
        return null;
    }

    /// <summary>
    /// Medical treatment, as the Play page's Medical and an NPC agent's <c>treat</c> give it: an
    /// action that ends concentration, rolled with <see cref="MedicalResolver"/> (the skill AS +
    /// boost + multiple-action penalty + 4dF+ vs TV 8, plus the skill's SV bonus; the healing
    /// table gives the amount). A success on a patient at the table (the healer itself or another
    /// character) starts the healer's treatment concentration (the skill's post-use rounds, at least 1), and the patient
    /// is healed when it completes. A patient who isn't at the table
    /// (<paramref name="targetId"/> null) is reported for the GM to apply after those rounds. Throws
    /// <see cref="InvalidOperationException"/> when <see cref="TreatmentRefusal"/> refuses it.
    /// </summary>
    /// <param name="targetId">The patient's character id (the healer's own for self-treatment), or
    /// null for a patient who isn't at the table.</param>
    /// <param name="targetName">The patient's name, for the messages.</param>
    public TreatmentOutcome Treat(CharacterEdit healer, SkillEdit skill, int? targetId, string targetName, ActionCost cost, int boost = 0)
    {
        if (TreatmentRefusal(healer, skill, cost) is { } refusal)
            throw new InvalidOperationException(refusal);

        string? broke = EndConcentrationForAction(healer, "Started medical treatment");
        int penalty = PayAction(healer, cost);
        var check = new MedicalResolver(_diceRoller).ResolveCheck(new MedicalRequest
        {
            SkillDisplayName = skill.Name,
            AbilityScore = skill.AbilityScore,
            AttributeName = skill.PrimaryAttribute,
            ConcentrationRounds = Math.Max(1, skill.PostUseConcentrationRounds),
            IsMultipleAction = penalty < 0,
            Boost = boost,
            SvBonus = skill.SvBonus
        });

        bool self = targetId == healer.Id;
        bool atTable = targetId != null;
        string message;
        if (!check.Success)
        {
            message = $"{healer.Name}'s {skill.Name} treatment of {(self ? "themself" : targetName)} fails (SV {check.SuccessValue}).";
        }
        else if (atTable)
        {
            StartTreatment(healer, targetId!.Value, targetName, skill.Name, check.SuccessValue, check.ConcentrationRounds);
            message = $"{healer.Name} begins {skill.Name} treatment{(self ? "" : $" of {targetName}")} (SV {check.SuccessValue}, " +
                      $"{check.HealingAmount} healing in {check.ConcentrationRounds} rounds)";
        }
        else
        {
            message = $"{healer.Name} treats {targetName} with {skill.Name}: SV {check.SuccessValue} = " +
                      $"{check.HealingAmount} FAT/VIT healing (GM: apply it to {targetName} after {check.ConcentrationRounds} rounds)";
        }
        return new TreatmentOutcome(check, StartedConcentration: check.Success && atTable, message, broke);
    }

    // The healer's treatment concentration: when it completes, the time system heals the patient
    // (the healing table at this SV) and improves their worst wound
    internal void StartTreatment(CharacterEdit healer, int patientId, string patientName, string skillName, int sv, int rounds)
    {
        var effect = _effectPortal.CreateChild(Threa.Dal.Dto.EffectType.Concentration, $"Treating: {patientName}", null, (int?)null,
            ConcentrationBehavior.CreateMedicalHealingState(targetCharacterId: patientId, targetName: patientName,
                healerCharacterId: healer.Id, healerName: healer.Name, skillName: skillName,
                successValue: sv, concentrationRounds: Math.Max(1, rounds)));
        healer.Effects.AddEffect(effect);
    }

    /// <summary>
    /// Why the character can't search now (design/BATTLE_MAP.md "Built (stage 22)"), or null: it can't act, or can't
    /// pay <paramref name="cost"/> (a full-round action holding the round says so).
    /// </summary>
    public static string? SearchRefusal(CharacterEdit character, ActionCost cost)
    {
        if (character.CannotActReason is { } cannotAct)
            return $"{cannotAct}: {character.Name} can't search.";
        if (!character.ActionPoints.CanPay(cost))
            return CannotPay(character, cost);
        return null;
    }

    /// <summary>
    /// Search (design/BATTLE_MAP.md "Built (stage 22)"; Rocky 2026-12-08): an action paid with <paramref name="cost"/>
    /// (1 AP + 1 FAT or 2 AP, in or out of combat as a skill check is), ending concentration and parry mode, and ONE
    /// roll of <paramref name="awareness"/> (the standard skill as its tile checks it: AS + boost + the multiple-action
    /// penalty + 4dF+), which the map compares with each hidden thing (<see cref="Map.MapSearch"/>). The skill's own
    /// concentration and duration settings don't apply: a search is rolled now. Throws
    /// <see cref="InvalidOperationException"/> when <see cref="SearchRefusal"/> refuses it.
    /// </summary>
    public SearchRoll Search(CharacterEdit character, SkillCheckContext awareness, ActionCost cost, int boost = 0)
    {
        if (SearchRefusal(character, cost) is { } refusal)
            throw new InvalidOperationException(refusal);
        string? broke = EndConcentrationForAction(character, "Took action");
        var roll = RollAction(character, awareness.AbilityScore, cost, boost);
        return new SearchRoll(awareness.Name, roll, broke);
    }

    /// <summary>
    /// Ends the character's concentration because it's taking an action (CONCENTRATION_SYSTEM.md
    /// "Voluntary Breaking"). Returns what happened, or null when it wasn't concentrating.
    /// </summary>
    public static string? EndConcentrationForAction(CharacterEdit character, string reason)
    {
        if (!ConcentrationBehavior.IsConcentrating(character))
            return null;
        ConcentrationBehavior.BreakConcentration(character, reason);
        return $"{character.Name}'s concentration broke: taking an action.";
    }

    /// <summary>
    /// Why the character can't sprint now, or null (MOVEMENT.md "Sprint Action", "Full-Round
    /// Sprint"): it must be able to act and pay <paramref name="cost"/>; a full-round sprint also
    /// needs the whole round, so not after acting or spending AP this round. A character
    /// <paramref name="prone"/> on the battle map (stage 21) crawls and can't sprint: it stands up first.
    /// </summary>
    public static string? SprintRefusal(CharacterEdit character, SprintKind kind, ActionCost cost, bool prone = false)
    {
        if (character.CannotActReason is { } cannotAct)
            return $"{cannotAct}: {character.Name} can't sprint.";
        if (prone)
            return Map.MapMovement.ProneSprintRefusal(character.Name);
        if (kind == SprintKind.FullRound && FullRoundActions.Refusal(character, "a full-round sprint") is { } fullRound)
            return fullRound;
        if (!character.ActionPoints.CanPay(cost))
            return CannotPay(character, cost);
        return null;
    }

    /// <summary>
    /// The Sprint tile's tooltip: why the character can't sprint now (at the cost a screen offers
    /// first, <see cref="ActionCost.DefaultType"/>), or what a sprint does.
    /// </summary>
    public static string SprintTitle(CharacterEdit character) =>
        SprintRefusalAtDefaultCost(character) is { } refusal
            ? refusal
            : $"Sprint: up to {Sprinting.SprintMeters} m as an action, or {Sprinting.FullRoundMeters} m taking the whole round";

    /// <summary>Why the character can't take a sprint action at the cost a screen offers first
    /// (<see cref="ActionCost.DefaultType"/>), or null.</summary>
    public static string? SprintRefusalAtDefaultCost(CharacterEdit character) =>
        SprintRefusal(character, SprintKind.Sprint,
            ActionCost.For(ActionCost.DefaultType(character.ActionPoints.Available, character.Fatigue.Value)));

    /// <summary>
    /// Sprints, as the Play page's Sprint does (MOVEMENT.md): an action paid with
    /// <paramref name="cost"/> (1 AP + 1 FAT, or 2 AP) that ends concentration and parry mode.
    /// A sprint moves up to <see cref="Sprinting.SprintMeters"/>; a full-round sprint up to
    /// <see cref="Sprinting.FullRoundMeters"/> and is a full-round action
    /// (<see cref="FullRoundActions"/>): it holds the round's other AP, so the character can't act
    /// again this round, and an active defense spoils it (no more movement this round). Its
    /// movement still happens during the round. No roll: the distance is what the character may
    /// move (the map, when there is one, measures it). Throws <see cref="InvalidOperationException"/>
    /// when <see cref="SprintRefusal"/> refuses it (a character <paramref name="prone"/> on the battle map included).
    /// </summary>
    public SprintOutcome Sprint(CharacterEdit character, SprintKind kind, ActionCost cost, bool prone = false)
    {
        if (SprintRefusal(character, kind, cost, prone) is { } refusal)
            throw new InvalidOperationException(refusal);
        string? broke;
        if (kind == SprintKind.FullRound)
            broke = StartFullRoundAction(character,
                new FullRoundActionPayload { Kind = FullRoundActionKind.Sprint, Name = "Full-round sprint" },
                () => Charge(character, cost));
        else
        {
            broke = EndConcentrationForAction(character, "Sprinted");
            Charge(character, cost);
        }
        return new SprintOutcome(kind, Sprinting.Meters(kind), broke);
    }

    /// <summary>
    /// Why the character can't stand up from prone now, or null (battle map stage 21, MOVEMENT.md "Prone and
    /// Crouching"; Rocky 2026-12-08): it must be able to act and pay <paramref name="cost"/> (1 AP + 1 FAT, or 2 AP);
    /// the AP a full-round action holds can't pay it (<see cref="CannotPay"/>).
    /// </summary>
    public static string? StandUpRefusal(CharacterEdit character, ActionCost cost)
    {
        if (character.CannotActReason is { } cannotAct)
            return $"{cannotAct}: {character.Name} can't stand up.";
        if (!character.ActionPoints.CanPay(cost))
            return CannotPay(character, cost);
        return null;
    }

    /// <summary>
    /// Stands up from prone, in combat (battle map stage 21; Rocky 2026-12-08): an action paid with
    /// <paramref name="cost"/> (1 AP + 1 FAT, or 2 AP) that ends concentration and parry mode, as a sprint does. No
    /// roll. Dropping prone or crouching, and rising from a crouch, are free and never come here. Throws
    /// <see cref="InvalidOperationException"/> when <see cref="StandUpRefusal"/> refuses it.
    /// </summary>
    /// <returns>What it did to the concentration it ended, or null.</returns>
    public string? StandUp(CharacterEdit character, ActionCost cost)
    {
        if (StandUpRefusal(character, cost) is { } refusal)
            throw new InvalidOperationException(refusal);
        var broke = EndConcentrationForAction(character, "Stood up");
        Charge(character, cost);
        return broke;
    }

    /// <summary>
    /// Starts a full-round action (<see cref="FullRoundActions"/>; the caller has checked its refusal):
    /// it's an action, so it ends any other concentration and parry mode; its concentration is added,
    /// then <paramref name="pay"/> pays its cost, then the rest of the round's AP is held. Returns what
    /// it did to the concentration it ended, or null.
    /// </summary>
    internal string? StartFullRoundAction(CharacterEdit character, FullRoundActionPayload payload, Action pay)
    {
        string? broke = EndConcentrationForAction(character, $"Started {payload.Name}");
        CombatStanceBehavior.EndParryMode(character);
        var state = ConcentrationBehavior.CreateFullRoundActionState(payload);
        var effect = _effectPortal.CreateChild(Threa.Dal.Dto.EffectType.Concentration, FullRoundActions.EffectName(payload),
            null, (int?)null, state);
        effect.Description = ConcentrationBehavior.GetProgressDescription(ConcentrationState.FromJson(state)!);
        // Started before it's paid: a concentration the effects refuse is neither paid nor held
        if (!character.Effects.AddEffect(effect))
            throw new InvalidOperationException($"{character.Name} can't start {payload.Name} now.");
        pay();
        character.ActionPoints.HoldRestOfRound();
        return broke;
    }

    /// <summary>
    /// Why the character can't take <paramref name="name"/>, an action of <paramref name="rounds"/>
    /// rounds (1: a full round), now, or null (<see cref="FullRoundActions.Refusal"/>, then the cost).
    /// </summary>
    public static string? LongActionRefusal(CharacterEdit character, string name, int rounds, ActionCost cost)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "Name the action.";
        if (rounds < 1)
            return "An action takes at least one round.";
        if (FullRoundActions.Refusal(character, LongActionWhat(name, rounds)) is { } refusal)
            return refusal;
        if (!character.ActionPoints.CanPay(cost))
            return CannotPay(character, cost);
        return null;
    }

    /// <summary>
    /// Takes an action that takes a full round (<paramref name="rounds"/> 1) or several rounds
    /// (design/ACTIONS.md "How Long an Action Takes"): an action paid with <paramref name="cost"/> that
    /// ends concentration and parry mode and holds the round's other AP; it takes effect when its
    /// concentration completes at the end of its last round (the time system logs "X's name takes
    /// effect"). Later rounds of an N-round action are concentration: AP recovers as usual, and any
    /// action spoils it. Stage 2 wires skills, items and the GM's ad hoc actions to it. Throws
    /// <see cref="InvalidOperationException"/> when <see cref="LongActionRefusal"/> refuses it.
    /// </summary>
    /// <returns>What it did to the concentration it ended, or null.</returns>
    public string? TakeLongAction(CharacterEdit character, string name, int rounds, ActionCost cost) =>
        TakeLongAction(character, new FullRoundActionPayload { Kind = FullRoundActionKind.Action, Name = name.Trim(), Rounds = rounds }, cost);

    /// <summary>
    /// Takes the full-round (or N-round) action <paramref name="payload"/> describes (its name and rounds; what it
    /// carries out when it completes, <see cref="FullRoundActionCompleter"/>): refused as
    /// <see cref="LongActionRefusal"/> refuses it, else it ends concentration and parry mode, pays
    /// <paramref name="cost"/> and holds the round's other AP. Item activation uses it for a use or a toggle that
    /// takes a full round (<see cref="Items.ItemActivationService"/>).
    /// </summary>
    /// <param name="isAction">The cost is an action's (counted, <see cref="ActionPoints.PayAction"/>); false for a
    /// cost that isn't an action (an item effect's toggle AP, <see cref="ActionPoints.Pay"/>).</param>
    /// <returns>What it did to the concentration it ended, or null.</returns>
    public string? TakeLongAction(CharacterEdit character, FullRoundActionPayload payload, ActionCost cost, bool isAction = true)
    {
        if (LongActionRefusal(character, payload.Name, payload.Rounds, cost) is { } refusal)
            throw new InvalidOperationException(refusal);
        payload.Name = payload.Name.Trim();
        return StartFullRoundAction(character, payload, () =>
        {
            if (isAction)
                Charge(character, cost);
            else if (cost.AP > 0 || cost.FAT > 0)
                ChargeNonAction(character, cost);
        });
    }

    // How a full-round action's refusal names it: "Lockpick (a full-round action)", "Ritual (it takes 3 rounds)"
    internal static string LongActionWhat(string name, int rounds) =>
        rounds <= 1 ? $"{name} (a full-round action)" : $"{name} (it takes {rounds} rounds)";

    /// <summary>
    /// Why the character can't rest now, or null (ACTION_POINTS.md "Rest Action"): it must be
    /// conscious (0 FAT is fine: resting recovers it), not have acted or spent AP this round (<see cref="ActionPoints.CanRest"/>), have FAT
    /// to recover, and rest with 1 AP up to what it has.
    /// </summary>
    public static string? RestRefusal(CharacterEdit character, int ap)
    {
        // Resting recovers FAT, so a character at 0 FAT may rest; passed out or dead, it can't
        if (character.IsDead)
            return $"{character.Name} is dead.";
        if (character.IsPassedOut)
            return $"{character.Name} is passed out.";
        if (character.Fatigue.Value >= character.Fatigue.BaseValue)
            return $"{character.Name}'s fatigue is already at maximum.";
        if (!character.ActionPoints.CanRest)
            return $"{character.Name} has already acted or spent AP this round: resting is instead of acting.";
        if (ap < 1 || ap > character.ActionPoints.Available)
            return $"Rest with 1 to {character.ActionPoints.Available} AP.";
        return null;
    }

    /// <summary>
    /// Rests instead of acting, as the Play page's Rest and an NPC agent's rest do: a full-round
    /// action (<see cref="FullRoundActions"/>) paid with <paramref name="ap"/> AP (spent, not counted
    /// as an action, <see cref="ActionPoints.Rest"/>) that holds the round's other AP. Each AP rested
    /// recovers 1 FAT when it completes at the end of the round; an active defense, or dropping it,
    /// spoils it (no recovery, the AP rested stays spent). Resting ends concentration and parry mode.
    /// Throws <see cref="InvalidOperationException"/> when <see cref="RestRefusal"/> refuses it.
    /// </summary>
    /// <returns>What it did to the concentration it ended, or null.</returns>
    public string? Rest(CharacterEdit character, int ap)
    {
        if (RestRefusal(character, ap) is { } refusal)
            throw new InvalidOperationException(refusal);
        // ActionPoints.Rest pays and holds; StartFullRoundAction's hold then holds nothing more
        return StartFullRoundAction(character,
            new FullRoundActionPayload { Kind = FullRoundActionKind.Rest, Name = "Rest", RestPoints = ap },
            () => character.ActionPoints.Rest(ap));
    }

    /// <summary>
    /// The Physicality damage-bonus check of a melee attack (no cost). A poor result gives the
    /// attacker an AV penalty: apply it with <see cref="ApplyPhysicalityPenalty"/>.
    /// </summary>
    public PhysicalityCheck CheckPhysicality(int physicalityAS) =>
        CombatChecks.Physicality(physicalityAS, _diceRoller);

    #endregion

    #region Defender: equipment and applying a hit

    /// <summary>
    /// Fills in the defender's equipment for damage resolution: the armor and shield they
    /// have equipped, and their Armor and Shield skill AS (at level 0, attribute - 5, when they
    /// haven't learned the skill). Call before the defender confirms, so the resolution sees
    /// their current gear.
    /// </summary>
    public async Task AttachDefenderEquipmentAsync(CharacterEdit defender, TargetingDefenderData data)
    {
        // The dead don't defend: the attack hits
        data.IsDefenseless = defender.IsDead;
        var equipped = await _itemDal.GetEquippedItemsWithTemplatesAsync(defender.Id);
        data.Armor = DefenderEquipment.GetArmor(equipped);
        data.Shield = DefenderEquipment.GetShield(equipped);
        var skills = await _skillDal.GetAllSkillsAsync();
        data.ArmorAS = SkillLookup.Resolve(defender, ArmorSkillName, skills)?.AbilityScore ?? 0;
        data.ShieldAS = SkillLookup.Resolve(defender, ShieldSkillName, skills)?.AbilityScore ?? 0;
    }

    /// <summary>Name of the skill used for the armor skill check.</summary>
    public const string ArmorSkillName = "Armor";

    /// <summary>Name of the skill used for shield blocks.</summary>
    public const string ShieldSkillName = "Shield";

    /// <summary>
    /// Applies a resolved hit to the defender: the damage goes into the pending FAT/VIT
    /// pools (GAME_RULES_SPECIFICATION.md: "Damage is not applied instantly but accumulates
    /// in pending pools"), the wounds are taken at the hit location, the shield and armor
    /// lose the durability they absorbed (saved to the item records), and the weapon's and
    /// ammo's on-hit effects are applied. Does nothing for a miss. Call once per resolution.
    /// </summary>
    public async Task<HitOutcome> ApplyHitAsync(CharacterEdit defender, TargetingInteraction interaction)
    {
        var resolution = interaction.Resolution;
        if (resolution is null)
            return new HitOutcome();

        // Concentration (CONCENTRATION_SYSTEM.md "Concentration Checks"): against an attack, hit or
        // miss, an active defense breaks it and a passive defense checks it against the attacker's
        // AV. Being treated (a medical action) isn't an attack
        bool isAttack = interaction.AttackerData.ActionType is TargetingActionType.MeleeAttack or TargetingActionType.RangedAttack
            or TargetingActionType.PowerAttack;
        bool activeDefense = interaction.DefenderData is { DefenseType: not DefenseType.Passive };
        string? concentration = isAttack
            ? CheckConcentrationUnderAttack(defender, activeDefense,
                resolution.AttackerAV, resolution.IsHit ? resolution.FATDamage + resolution.VITDamage : 0)
            : null;
        if (!resolution.IsHit)
            return new HitOutcome { ConcentrationNote = concentration };

        // A ranged attack's rounds each wound at their own location (a burst can hit several)
        var wounds = resolution.Shots.Count > 0
            ? resolution.Shots.Where(s => s.IsHit).Select(s => (s.HitLocation, s.WoundCount))
            : [(resolution.HitLocation, resolution.WoundCount)];
        var durability = await ApplyDamageAsync(defender, resolution.FATDamage, resolution.VITDamage,
            wounds, resolution.AbsorptionSteps);

        // On-hit effects: once for a melee hit; once per hitting round of a ranged attack, each
        // with that round's location and penetration. A ranged critical is judged on the round's
        // RV (AV - TV, the roll's margin), as before ranged SV was halved
        var hits = resolution.Shots.Count > 0
            ? resolution.Shots.Where(s => s.IsHit)
                .Select(s => new OnHit(s.SuccessValue, s.RV, s.HitLocation, s.FATDamage > 0 || s.VITDamage > 0))
                .ToList()
            : [new OnHit(resolution.SuccessValue, resolution.SuccessValue, resolution.HitLocation,
                resolution.FATDamage > 0 || resolution.VITDamage > 0)];
        List<string> effects = [];
        List<string> dispelled = [];
        // The GM's eyes only (the third review's finding 2): a dispel's "still sustains" notes, logged GM-only,
        // never the public "Warning: ..." line
        List<string> gmNotes = [];
        string? warning = null;
        try
        {
            foreach (var hit in hits)
                effects.AddRange(await ApplyOnHitEffectsAsync(interaction.AttackerData, hit, defender));
        }
        catch (Exception ex)
        {
            // Non-fatal: the damage still applies
            warning = $"Could not apply weapon on-hit effects: {ex.Message}";
        }

        // Dispel (stage 11): what the power's tags remove goes off the target BEFORE the power's own effect is
        // added, as a cast's does (review finding 1: a dispel on the hit must not strip the effect it just put
        // on; suppressed or not; each removal ends what it is linked to as removing it by hand does)
        if (interaction.AttackerData.PowerAttack is { DispelTags: { Count: > 0 } } dispelling)
        {
            var dispel = Powers.PowerDispel.RemoveTagged(defender, dispelling.DispelTags);
            foreach (var name in dispel.Removed)
                dispelled.Add($"{dispelling.PowerName} removes {name} from {defender.Name}");
            // A sustained effect removed from a character it isn't on: the GM is told when its caster isn't
            // loaded here, as a sustained power's "nothing to sustain" tells (review finding 4) - on the GM's
            // channel only (the third review's finding 2)
            gmNotes.AddRange(dispel.GmNotes);
        }

        // A power attack's effect (stage 5a): from the power's template, as a cast on a willing target puts it on
        bool powerEffectLanded = false;
        if (interaction.AttackerData.PowerAttack is { EffectTemplateId: int templateId } cast)
        {
            var template = await _effectTemplates.GetTemplateAsync(templateId) is { IsActive: true } active ? active : null;
            if (template == null)
            {
                var deleted = $"{cast.PowerName}'s effect was deleted (GM: put it on by hand).";
                warning = warning == null ? deleted : $"{warning} {deleted}";
            }
            else
            {
                // Timed from the cast (the table's clock), as a cast on a willing target is; a target's clock lagging the
                // table's is brought up to it first
                if (defender.CurrentGameTimeSeconds < cast.CastAt)
                    defender.CurrentGameTimeSeconds = cast.CastAt;
                // (a sustained power resisted and not resisted, stage 5c, lasts while the caster sustains it)
                // Stage 5d: a power reading RVe or RVx lasts its template's duration that many times, by the hit's SV
                // (a resisted offer's by its cast's, as accepting would have given)
                var times = Powers.PowerScales.DurationTimes(cast.Scale, cast.ScaleSV ?? resolution.SuccessValue);
                // Stage 11: the effect carries the power's tags and the outside sources its cost drew on
                if (defender.Effects.AddEffect(Powers.PowerEffects.Create(_effectPortal, template, interaction.AttackerName,
                        cast.SustainId, defender.CurrentGameTimeSeconds, cast.DurationPoints, out _, times,
                        cast.PowerTags, cast.PowerSources)))
                {
                    effects.Add(template.Name);
                    powerEffectLanded = true;
                }
            }
        }
        // A sustained power with an effect that hit but didn't put it on (deleted, refused): the caster's aftermath can't
        // see that, so the GM is told
        if (interaction.AttackerData.PowerAttack is { SustainId: not null, EffectTemplateId: not null } sustained && !powerEffectLanded)
        {
            var nothing = $"{interaction.AttackerName} sustains {sustained.PowerName} with nothing to sustain (GM: end it).";
            warning = warning == null ? nothing : $"{warning} {nothing}";
        }
        // A healing power resisted and not resisted (stage 5c): its healing, as accepting it would have given (not to the dead)
        if (interaction.AttackerData.PowerAttack is { Healing: > 0 } healing && !defender.IsDead
            && HealingTable.ApplyAmount(defender, healing.Healing) is var healed and > 0)
            effects.Add($"heals {healed} FAT and VIT");
        // A reading the app doesn't apply itself (stage 5d): told, for the GM to apply (not an effect put on)
        string? scaleReading = interaction.AttackerData.PowerAttack is { ScaleReported: true } reported
            && Powers.PowerScales.Read(reported.Scale, reported.ScaleSV ?? resolution.SuccessValue) is { } reading
            ? $"{reported.PowerName} on {defender.Name}: {reading.Text}"
            : null;

        concentration = BreakConcentrationIfIncapacitated(defender) ?? concentration;

        return new HitOutcome
        {
            ConcentrationNote = concentration,
            Applied = true,
            FatigueDamage = resolution.FATDamage,
            VitalityDamage = resolution.VITDamage,
            Wounds = resolution.WoundCount,
            DurabilityChanges = durability,
            EffectsApplied = effects,
            EffectsDispelled = dispelled,
            ScaleReading = scaleReading,
            GmNotes = gmNotes,
            Warning = warning
        };
    }

    /// <summary>
    /// Applies resolved damage to the defender: FAT and VIT into the pending pools (applied at
    /// the end of the round), the wounds at the hit location, and the durability the shield and
    /// armor lost (saved to the item records). <see cref="ApplyHitAsync"/> uses it for a targeted
    /// hit; the Play page's damage resolution, which has no attacker or weapon to take on-hit
    /// effects from, calls it directly. Returns the durability lines
    /// (<see cref="ApplyDurabilityLossAsync"/>).
    /// </summary>
    public Task<IReadOnlyList<string>> ApplyDamageAsync(
        CharacterEdit defender,
        int fatigueDamage,
        int vitalityDamage,
        int wounds,
        HitLocation hitLocation,
        IEnumerable<AbsorptionRecord> absorptionSteps,
        IEnumerable<Threa.Dal.Dto.CharacterItem>? loadedItems = null) =>
        ApplyDamageAsync(defender, fatigueDamage, vitalityDamage, [(hitLocation, wounds)], absorptionSteps, loadedItems);

    private async Task<IReadOnlyList<string>> ApplyDamageAsync(
        CharacterEdit defender,
        int fatigueDamage,
        int vitalityDamage,
        IEnumerable<(HitLocation Location, int Count)> wounds,
        IEnumerable<AbsorptionRecord> absorptionSteps,
        IEnumerable<Threa.Dal.Dto.CharacterItem>? loadedItems = null)
    {
        defender.Fatigue.PendingDamage += Math.Max(0, fatigueDamage);
        defender.Vitality.PendingDamage += Math.Max(0, vitalityDamage);

        foreach (var (location, count) in wounds)
            for (int i = 0; i < count; i++)
                WoundBehavior.TakeWound(defender, location.ToString(), _effectPortal);

        return await ApplyDurabilityLossAsync(absorptionSteps, loadedItems);
    }

    /// <summary>
    /// Deals a fixed SV of one damage type at one location to <paramref name="target"/> through the
    /// damage path a hit takes (design/BATTLE_MAP.md "Built (stage 24)": a battle map trigger's damage):
    /// the target's equipped armor and Armor skill (<see cref="AttachDefenderEquipmentAsync"/>'s, no
    /// shield: nothing was blocked) in <see cref="MultiDamageResolver"/>, then <see cref="ApplyDamageAsync(CharacterEdit, int, int, int, HitLocation, IEnumerable{AbsorptionRecord}, IEnumerable{Threa.Dal.Dto.CharacterItem}?)"/>
    /// (pending pools, wounds, the armor's durability) and an incapacitating hit breaks concentration.
    /// No check is made for it; the damage path's own rolls (the armor check, the damage dice) are made.
    /// Changes <paramref name="target"/> in memory (the durability is written to the items); the caller saves it.
    /// </summary>
    public async Task<FixedDamageOutcome> ApplyFixedDamageAsync(CharacterEdit target, int sv, DamageType damageType, HitLocation location)
    {
        var defense = new TargetingDefenderData { DamageClass = Math.Max(1, target.DamageClass) };
        await AttachDefenderEquipmentAsync(target, defense);
        var result = new MultiDamageResolver(_diceRoller).Resolve(new MultiDamageRequest
        {
            BaseSV = Math.Max(0, sv),
            WeaponDamage = WeaponDamageProfile.FromSingle(damageType, 0),
            DamageClass = 1,
            TargetDamageClass = defense.DamageClass,
            HitLocation = location,
            DefenderArmorAS = defense.ArmorAS,
            ArmorPieces = defense.Armor
        });
        var absorption = result.PerTypeResults.SelectMany(r => r.AbsorptionSteps).ToList();
        var durability = await ApplyDamageAsync(target, result.TotalFatigueDamage, result.TotalVitalityDamage,
            result.TotalWounds, location, absorption);
        return new FixedDamageOutcome
        {
            FatigueDamage = result.TotalFatigueDamage,
            VitalityDamage = result.TotalVitalityDamage,
            Wounds = result.TotalWounds,
            Location = location,
            // Only when some armor really took it (no passes, or no armor at all, isn't absorbed)
            FullyAbsorbed = result.PerTypeResults.Count > 0 && result.FullyAbsorbed && absorption.Count > 0,
            DurabilityChanges = durability,
            ConcentrationNote = BreakConcentrationIfIncapacitated(target),
            Summary = result.Summary
        };
    }

    /// <summary>
    /// Takes the durability that shield/armor lost absorbing a hit off the item records
    /// (one update per item, however many damage types it absorbed). Returns a line per
    /// item changed, e.g. "Chain mail: 60 → 55" or "Buckler: 3 → 0 (broken)".
    /// </summary>
    /// <param name="absorptionSteps">Absorption records from damage resolution.</param>
    /// <param name="loadedItems">Item objects the caller keeps in memory (e.g. a page's
    /// equipped-item list); their CurrentDurability is updated to match.</param>
    public async Task<IReadOnlyList<string>> ApplyDurabilityLossAsync(
        IEnumerable<AbsorptionRecord> absorptionSteps,
        IEnumerable<Threa.Dal.Dto.CharacterItem>? loadedItems = null)
    {
        var changes = new List<string>();
        var lossByItem = absorptionSteps
            .Where(s => s.DurabilityLost > 0 && Guid.TryParse(s.ItemId, out _))
            .GroupBy(s => Guid.Parse(s.ItemId))
            .Select(g => (ItemId: g.Key, Name: g.First().ItemName, Lost: g.Sum(s => s.DurabilityLost)));

        foreach (var (itemId, name, lost) in lossByItem)
        {
            var item = await _itemDal.GetItemAsync(itemId);
            if (item is null)
                continue;

            int before = item.CurrentDurability ?? item.Template?.MaxDurability ?? 0;
            int after = Math.Max(0, before - lost);
            item.CurrentDurability = after;
            await _itemDal.UpdateItemAsync(item);
            foreach (var loaded in loadedItems?.Where(i => i.Id == itemId) ?? [])
                loaded.CurrentDurability = after;
            changes.Add($"{name}: {before} → {after}" + (after == 0 ? " (broken)" : ""));
        }

        return changes;
    }

    // One hit for on-hit effects: its SV, the margin a critical is judged on, where it landed and
    // whether any damage got through the armor
    private readonly record struct OnHit(int SuccessValue, int CriticalMargin, HitLocation Location, bool ArmorPenetrated);

    private async Task<List<string>> ApplyOnHitEffectsAsync(
        TargetingAttackerData attackerData, OnHit hit, CharacterEdit target)
    {
        // The weapon template's effects (a loaded round's come carried: LoadedAmmoGrants): the weapon item's
        // effective template when its item is known (an enchanted weapon plays as its enchantment says,
        // design/POWERS.md "Built (stage 9)"), else the template's own. The item's effective template only
        // when that item is the weapon the attack is made with (its template is the attack's): the item in
        // hand can be another weapon's (WeaponItemId is what ammo tracking reads), and another weapon's
        // enchantment must not answer for this attack.
        Threa.Dal.Dto.ItemTemplate? weaponTemplate = null;
        if (attackerData.WeaponInHandItemId is { } weaponItemId)
        {
            try
            {
                var weapon = await _itemDal.GetItemAsync(weaponItemId);
                if (weapon.ItemTemplateId == attackerData.WeaponTemplateId)
                    weaponTemplate = weapon.Template;
            }
            catch (NotFoundException)
            {
                // The weapon is gone: the template's own, below
            }
        }
        weaponTemplate ??= attackerData.WeaponTemplateId > 0
            ? await _templateDal.GetTemplateAsync(attackerData.WeaponTemplateId)
            : null;
        var context = new AttackEffectContext
        {
            Attacker = null,
            Target = target,
            WeaponTemplate = weaponTemplate,
            AttackSV = hit.SuccessValue,
            HitLocation = hit.Location,
            IsCriticalHit = AttackEffectContext.IsCritical(hit.CriticalMargin),
            BaseDamageType = attackerData.DamageType,
            ArmorWasPenetrated = hit.ArmorPenetrated,
            ArmorDamageClass = null,
            ShieldDamageClass = null,
            TargetDamageClass = 0
        };

        // The weapon's effects (the attacker isn't loaded here: its own effects come carried)
        var collected = await _attackEffects.CollectAttackEffectsAsync(context);

        // The attacker's buffs' and equipped items' effects for the target, carried in the attack
        // (the weapon in hand's came from its template above)
        foreach (var carried in attackerData.CarriedOnHitGrants)
        {
            var grant = carried.Grant;
            if (grant.IsDamageOnly || grant.AppliesToAttacker || (grant.CriticalOnly && !context.IsCriticalHit)
                // Another weapon's (the other hand's, or its round) doesn't go with this attack
                || !carried.GoesWith(attackerData.WeaponInHandItemId, attackerData.WeaponTemplateId)
                // The weapon in hand's own come from its template above (its loaded round's and socketed gems' don't)
                || (carried.IsFromWeapon(attackerData.WeaponInHandItemId, attackerData.WeaponTemplateId) && carried.OnWeaponTemplate)
                || !AttackEffectService.ShouldTargetEffectApply(grant, context))
                continue;
            collected.AddTargetEffect(grant, grant.Source ?? "Attacker");
        }
        if (collected.TargetEffects.Count == 0)
            return [];

        // Effects for the attacker are applied by its own side (ApplyAttackerAftermath)
        await _attackEffects.ApplyEffectsAsync(collected, target, attacker: null!);
        // Bonus damage was already resolved with the hit; only real effects are reported
        return collected.TargetEffects.Where(e => !e.Grant.IsDamageOnly).Select(e => e.Grant.EffectName).ToList();
    }

    /// <summary>
    /// The on-hit effects for the attacker itself (a self-buff, life-steal) from a resolved attack
    /// that hit: the ones it carried from its buffs and equipped items (the weapon's included);
    /// critical-only ones when a hit was critical. Applied to <paramref name="attacker"/> in memory.
    /// </summary>
    private List<string> ApplyAttackerOnHitEffects(CharacterEdit attacker, TargetingInteraction interaction)
    {
        if (interaction.Resolution is not { IsHit: true } resolution
            || interaction.AttackerData.ActionType is not (TargetingActionType.MeleeAttack or TargetingActionType.RangedAttack))
            return [];
        bool critical = resolution.Shots.Count > 0
            ? resolution.Shots.Any(s => s.IsHit && AttackEffectContext.IsCritical(s.RV))
            : AttackEffectContext.IsCritical(resolution.SuccessValue);

        var applied = new List<string>();
        foreach (var carried in interaction.AttackerData.CarriedOnHitGrants)
        {
            var grant = carried.Grant;
            if (!grant.AppliesToAttacker || (grant.CriticalOnly && !critical)
                || !carried.GoesWith(interaction.AttackerData.WeaponInHandItemId, interaction.AttackerData.WeaponTemplateId))
                continue;
            if (_attackEffects.ApplyGrant(grant, attacker, grant.Source ?? "On hit"))
                applied.Add(grant.EffectName);
        }
        return applied;
    }

    #endregion

    #region Attacker: aftermath of a resolved attack

    /// <summary>
    /// Applies the attacker's side of a resolved attack: the end of its concentration, a medical
    /// action's treatment, the on-hit effects for the attacker itself, and the AV penalty debuff
    /// from a poor Physicality check (melee). Call once per resolution (not again when the result is
    /// re-published with DamageAccepted). Ammo is handled by <see cref="ConsumeAmmoAsync"/>.
    /// </summary>
    public AttackerOutcome ApplyAttackerAftermath(CharacterEdit attacker, TargetingInteraction interaction)
    {
        // An attack (or treating someone) is an action: it ends the actor's concentration
        // (CONCENTRATION_SYSTEM.md "Voluntary Breaking"), when it resolves, so a cancelled one doesn't
        string? concentration = null;
        // A power attack was an action when it was cast (it ended concentration then); its resolving isn't another
        if (interaction.Resolution != null && interaction.AttackerData.ActionType != TargetingActionType.PowerAttack
            && ConcentrationBehavior.IsConcentrating(attacker))
        {
            ConcentrationBehavior.BreakConcentration(attacker, "Took an action - concentration broken");
            string acting = interaction.AttackerData.ActionType == TargetingActionType.Medical ? "treating someone" : "attacking";
            concentration = $"{attacker.Name}'s concentration broke: {acting} is an action.";
        }

        // A successful medical action: the medic treats the patient, as the Play page's Medical
        // does (the healing comes when the treatment's concentration completes)
        string? treatment = null;
        if (interaction.AttackerData.ActionType == TargetingActionType.Medical && interaction.Resolution is { IsHit: true } healed)
        {
            var data = interaction.AttackerData;
            StartTreatment(attacker, interaction.DefenderId, interaction.DefenderName, data.SkillName, healed.SuccessValue, data.TreatmentRounds);
            var amount = ResultTables.GetResult(healed.SuccessValue, Threa.Dal.Dto.ResultTableType.Healing);
            treatment = $"{attacker.Name} begins {data.SkillName} treatment of {interaction.DefenderName} " +
                        $"(SV {healed.SuccessValue}, {(amount.IsSuccess ? amount.EffectValue : 0)} healing in {Math.Max(1, data.TreatmentRounds)} rounds)";
        }

        // The attacker's own on-hit effects (a self-buff, life-steal) from a hit
        var effects = ApplyAttackerOnHitEffects(attacker, interaction);

        // A sustained power its target resisted (stage 5c) that didn't take hold, or that has no effect to sustain: nothing
        // to sustain
        if (interaction.AttackerData.PowerAttack is { SustainId: Guid sustainId } sustainedCast
            && (interaction.Resolution is { IsHit: false } || sustainedCast.EffectTemplateId == null)
            && Powers.PowerCastResolver.DropSustain(attacker, sustainId) is { } dropped)
            concentration = concentration == null ? $"{attacker.Name}: {dropped}." : $"{concentration} {dropped}.";

        if (interaction.Resolution is not { PhysicalityAVPenalty: < 0 } res)
            return new AttackerOutcome { ConcentrationNote = concentration, TreatmentNote = treatment, EffectsApplied = effects };

        bool applied = ApplyPhysicalityPenalty(
            attacker, res.PhysicalityAVPenalty, res.PhysicalityPenaltyRounds, res.PhysicalityDescription);
        return new AttackerOutcome
        {
            ConcentrationNote = concentration,
            TreatmentNote = treatment,
            EffectsApplied = effects,
            PhysicalityPenaltyDescription = applied ? res.PhysicalityDescription : null
        };
    }

    /// <summary>
    /// What an attack does to a concentrating defender (CONCENTRATION_SYSTEM.md "Concentration
    /// Checks"): an active defense is an action and breaks concentration; a passive defense makes
    /// a check, Focus AS + 4dF+ vs the attacker's AV, at -1 per 2 points of damage dealt, and a
    /// failure breaks it. Hit or miss. Returns what happened, or null when the defender wasn't
    /// concentrating. A full-round action (<see cref="FullRoundActions"/>) is checked the same way: a
    /// failure spoils it (Rocky 2026-12-08).
    /// </summary>
    public string? CheckConcentrationUnderAttack(CharacterEdit defender, bool activeDefense, int attackerAV, int damageDealt)
        => CheckConcentrationCore(defender, activeDefense, attackerAV, damageDealt);

    /// <summary>
    /// Breaks the defender's concentration when the pending damage will deplete FAT or VIT
    /// (incapacitated, CONCENTRATION_SYSTEM.md "Involuntary Breaking"), even after a passive
    /// check held it. Call after the damage is in the pending pools. Returns what happened, or null.
    /// </summary>
    public static string? BreakConcentrationIfIncapacitated(CharacterEdit defender)
    {
        if (!ConcentrationBehavior.IsConcentrating(defender) ||
            (defender.Fatigue.Value > defender.Fatigue.PendingDamage && defender.Vitality.Value > defender.Vitality.PendingDamage))
            return null;
        ConcentrationBehavior.BreakConcentration(defender, "Incapacitated - concentration broken");
        return $"{defender.Name}'s concentration broke: the damage incapacitates them.";
    }

    private string? CheckConcentrationCore(CharacterEdit defender, bool activeDefense, int attackerAV, int damageDealt)
    {
        if (!ConcentrationBehavior.IsConcentrating(defender))
            return null;

        if (activeDefense)
        {
            ConcentrationBehavior.BreakConcentration(defender, "Chose active defense - concentration broken");
            return $"{defender.Name}'s concentration broke: an active defense is an action.";
        }

        // A full-round action is concentration like any other: a failed Focus check spoils it (Rocky 2026-12-08);
        // the message says so, as the held AP comes back and the action doesn't happen
        var fullRound = FullRoundActions.Current(defender);
        var check = defender.CheckConcentration(attackerAV, Math.Max(0, damageDealt), _diceRoller);
        string penalty = check.DamagePenalty < 0 ? $" ({check.DamagePenalty} for damage)" : "";
        if (check.Success)
            return $"{defender.Name} keeps concentrating: Focus {check.Result}{penalty} vs AV {attackerAV}.";
        return fullRound != null
            ? $"{defender.Name}'s {fullRound.Name} is spoiled: Focus {check.Result}{penalty} vs AV {attackerAV}."
            : $"{defender.Name}'s concentration broke: Focus {check.Result}{penalty} vs AV {attackerAV}.";
    }

    /// <summary>
    /// Gives the attacker the "Overexertion" AV penalty of a poor Physicality check
    /// (<see cref="PhysicalityBonusResult.AttackerAVPenalty"/> for
    /// <see cref="PhysicalityBonusResult.PenaltyDurationRounds"/>). Returns false, and changes
    /// nothing, when there is no penalty.
    /// </summary>
    public bool ApplyPhysicalityPenalty(CharacterEdit attacker, int avPenalty, int rounds, string? description) =>
        DebuffBehavior.ApplyPhysicalityPenalty(attacker, _effectPortal, avPenalty, rounds, description) != null;

    /// <summary>
    /// Records the ammo a resolved ranged attack used: sets the weapon's loaded ammo to what
    /// the resolution says is left, and takes the rounds used out of the loaded magazine.
    /// Saves the item records directly. Returns the rounds consumed (0 if nothing changed).
    /// </summary>
    /// <remarks>
    /// The exchange authorized the attacker when the attack was locked in, and the result may
    /// arrive on a message callback, so this doesn't check the caller again; it only changes
    /// the attacker's own weapon and magazine.
    /// </remarks>
    public Task<int> ConsumeAmmoAsync(TargetingInteraction interaction)
    {
        var resolution = interaction.Resolution;
        if (interaction.AttackerData.ActionType != TargetingActionType.RangedAttack || resolution is null)
            return Task.FromResult(0);

        return RecordAmmoAsync(interaction.AttackerId, resolution.WeaponItemId, resolution.AmmoRemaining);
    }

    /// <summary>
    /// Records the ammo a ranged attack outside a targeted exchange used (the Play page's
    /// ranged attack): sets the weapon's loaded ammo to <paramref name="ammoRemaining"/>, and
    /// takes the rounds used out of the loaded magazine. The caller must be allowed to change
    /// the attacker (<see cref="Security.AccessChecks"/>, as for any item change), and only the
    /// attacker's own weapon and magazine change. Returns the rounds consumed (0 if nothing
    /// changed or the caller isn't allowed).
    /// </summary>
    public async Task<int> ConsumeAmmoAsync(int attackerId, Guid weaponItemId, int ammoRemaining)
    {
        if (!await Security.AccessChecks.CanAccessCharacterAsync(_applicationContext, attackerId, write: true))
            return 0;
        return await RecordAmmoAsync(attackerId, weaponItemId, ammoRemaining);
    }

    // Sets the weapon's loaded ammo and takes the rounds used out of its loaded magazine; only
    // items that belong to the attacker change
    private async Task<int> RecordAmmoAsync(int attackerId, Guid weaponItemId, int ammoRemaining)
    {
        if (weaponItemId == Guid.Empty)
            return 0;

        var weapon = await _itemDal.GetItemAsync(weaponItemId);
        if (weapon is null || weapon.OwnerCharacterId != attackerId)
            return 0;

        var ammoState = WeaponAmmoState.FromJson(weapon.CustomProperties);
        int consumed = ammoState.LoadedAmmo - ammoRemaining;
        ammoState.LoadedAmmo = ammoRemaining;
        weapon.CustomProperties = WeaponAmmoState.MergeIntoCustomProperties(weapon.CustomProperties, ammoState);
        await _itemDal.UpdateItemAsync(weapon);

        // Rounds moved out of the magazine at the reload are no longer in its count
        if (ammoState.LoadedMagazineId.HasValue && !ammoState.MagazineRoundsMoved && consumed > 0)
        {
            var magazine = await _itemDal.GetItemAsync(ammoState.LoadedMagazineId.Value);
            if (magazine != null && magazine.OwnerCharacterId == attackerId)
            {
                var magazineState = AmmoContainerState.FromJson(magazine.CustomProperties);
                magazineState.LoadedAmmo = Math.Max(0, magazineState.LoadedAmmo - consumed);
                magazine.CustomProperties = AmmoContainerState.MergeIntoCustomProperties(magazine.CustomProperties, magazineState);
                await _itemDal.UpdateItemAsync(magazine);
            }
        }

        return Math.Max(0, consumed);
    }

    #endregion
}
