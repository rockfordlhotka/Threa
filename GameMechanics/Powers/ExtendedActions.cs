using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics.Powers;

/// <summary>
/// Extended actions (design/POWERS.md "Extended actions: rituals, hacking and other long undertakings", decision 25;
/// stage 8a): one mechanic for rituals, hacking, crafting projects and other long undertakings at a game table.
/// Participants (characters at the table) take steps, each a roll of a skill against the step TV whose SV (good or
/// bad) adds to the action's running AV; the outcome is SV = running AV - the action's TV (decision 26). The rules
/// and the arithmetic live here so tests can check them; the changes at a table live in <see cref="ExtendedActionService"/>.
/// </summary>
public static class ExtendedActions
{
    /// <summary>The concentration's type (<see cref="Effects.Behaviors.ConcentrationState.ConcentrationType"/>): a
    /// sustained type with no FAT or VIT drain, held while the participant takes part in the action.</summary>
    public const string ConcentrationType = "ExtendedAction";

    /// <summary>The table update published after a change (<c>TableUpdateMessage.UpdateType</c>): pages read the
    /// table's extended actions again.</summary>
    public const string UpdateType = "ExtendedActionChanged";

    /// <summary>The concentration effect's name: "Ritual: Ward of the Keep". Whoever rolls, the step's line at the
    /// table always shows the step TV; only the action's final TV can be hidden (decision 25).</summary>
    public static string ConcentrationName(ExtendedAction action) => $"{action.Kind}: {action.Name}";

    /// <summary>The kind in words, for the table's lines: "ritual", "hack", "crafting project", "extended action".</summary>
    public static string KindWord(ExtendedActionKind kind) => kind switch
    {
        ExtendedActionKind.Ritual => "ritual",
        ExtendedActionKind.Hack => "hack",
        ExtendedActionKind.Craft => "crafting project",
        _ => "extended action"
    };

    /// <summary>Whether a broken concentration ruins the kind by default (decision 28): a ritual's does, the
    /// other kinds' don't (a break just drops that participant).</summary>
    public static bool RuinedByBreakDefault(ExtendedActionKind kind) => kind == ExtendedActionKind.Ritual;

    /// <summary>The settings a new action of <paramref name="kind"/> starts with (the defaults marked (default) in
    /// design/POWERS.md "Extended actions"): the standard TV 8 for the step and the action, a step a minute, 1 risk
    /// per failed step, and <see cref="RuinedByBreakDefault"/>.</summary>
    public static ExtendedActionSettings Defaults(ExtendedActionKind kind) => new()
    {
        StepTV = GameRules.StandardTV,
        StepTVRise = 0,
        TV = GameRules.StandardTV,
        StepSeconds = GameRules.SecondsPerMinute,
        RiskPerFailure = 1,
        RuinedByBreak = RuinedByBreakDefault(kind)
    };

    /// <summary>Why the GM's settings can't be, or null: no name, a negative number, or a step that takes no time.</summary>
    public static string? SettingsRefusal(ExtendedActionSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Name))
            return "Give the extended action a name.";
        if (settings.StepTV < 0 || settings.TV < 0)
            return "A TV can't be negative.";
        if (settings.StepTVRise < 0)
            return "The step TV doesn't fall with each step.";
        if (settings.StepSeconds < 1)
            return "One step takes at least a second of game time.";
        if (settings.RiskPerFailure < 0)
            return "The risk can't be negative.";
        if (settings.PowerPerRisk < 0)
            return "The risk per power held can't be negative.";
        return null;
    }

    /// <summary>
    /// The step's pool costs merged by pool: two costs on one pool are one cost of the sum, checked and paid as
    /// one, in first-seen order. Costs of 0 or less drop out.
    /// </summary>
    public static List<PowerPoolCost> MergeStepCosts(IEnumerable<PowerPoolCost> costs)
    {
        var merged = new List<PowerPoolCost>();
        foreach (var cost in costs)
        {
            if (cost.Amount <= 0)
                continue;
            var existing = merged.FirstOrDefault(c => c.Pool == cost.Pool);
            if (existing == null)
                merged.Add(new PowerPoolCost { Pool = cost.Pool, Amount = cost.Amount });
            else
                existing.Amount += cost.Amount;
        }
        return merged;
    }

    /// <summary>The step's any-one-school mana (decision 51): its <c>mana:any</c> costs' total, 0 without.</summary>
    public static int AnyManaAmount(ExtendedAction action) => PowerCasting.AnyManaAmount(MergeStepCosts(action.StepCosts));

    /// <summary>What the step costs ask of the one school that pays their any-one-school mana (decision 51): the
    /// <c>mana:any</c> points plus what that school would pay on top of them, its own named cost among them
    /// (<see cref="AnySchoolPayment"/>).</summary>
    public static AnySchoolPayment Payment(ExtendedAction action) =>
        AnySchoolPayment.ForSteps(MergeStepCosts(action.StepCosts));

    /// <summary>
    /// What a step's payment draws on, by pool kind (stage 8b): the step's pool costs - a school's mana and an
    /// outside source together, two costs on one pool one cost of the sum (MergeStepCosts) - plus the power poured
    /// in from an outside source (all or nothing; FAT and mana power is paid by <see cref="PowerPaying.Pay"/>,
    /// never here). The any-one-school mana (decision 51) comes from <see cref="PowerCasting.AnySchoolOf"/>'s school -
    /// the one <paramref name="request"/> names, or the one of the character's pools that can pay it - merged into
    /// that school's cost. The one plan for it is <see cref="PowerPoolPayment.PlanAsync"/>'s; an item pool in a cost is
    /// left in, as the plan refuses it (a participant's step can't spend an item pool). Empty when the step draws
    /// on nothing.
    /// </summary>
    public static Dictionary<string, int> StepSpends(ExtendedAction action, ExtendedActionStepRequest request,
        GameMechanics.CharacterEdit character)
    {
        var spends = new Dictionary<string, int>(StringComparer.Ordinal);
        var anySchool = PowerCasting.AnySchoolOf(character, Payment(action), request.AnySchool);
        foreach (var cost in MergeStepCosts(action.StepCosts))
        {
            var pool = anySchool != null && PowerPools.IsAnyMana(cost.Pool) ? PowerPools.Mana(anySchool) : cost.Pool;
            spends[pool] = spends.GetValueOrDefault(pool) + cost.Amount;
        }
        if (request.Power > 0 && PowerPools.SourceOf(request.PowerPool ?? string.Empty) is { })
        {
            var pool = request.PowerPool!;
            spends[pool] = spends.GetValueOrDefault(pool) + request.Power;
        }
        return spends;
    }

    /// <summary>The components a step uses up, quantity by item template (decision 30).</summary>
    public static IReadOnlyDictionary<int, int> Components(ExtendedAction action) =>
        (action.StepComponents ?? [])
            .Where(c => c.ItemTemplateId > 0 && c.Quantity > 0)
            .GroupBy(c => c.ItemTemplateId)
            .ToDictionary(g => g.Key, g => g.Sum(c => c.Quantity));

    /// <summary>Whether the action's steps have components to use up: then skipping them is the step's +1 TV option
    /// (decision 60, as the casting options are).</summary>
    public static bool HasComponents(ExtendedAction action) => Components(action).Count > 0;

    /// <summary>The TV a step is rolled against now: the step TV plus the rise for each step already taken
    /// (opposition), plus the casting option's +1 when the step's components were skipped (decision 60).</summary>
    public static int StepTVNow(ExtendedAction action, bool skippedComponents = false) =>
        action.StepTV + action.StepTVRise * action.Steps.Count + (skippedComponents && HasComponents(action) ? GameRules.PowerOptionTV : 0);

    /// <summary>Seconds until <paramref name="participant"/> can take their next step (the action's step time after
    /// their last one on the table's clock), 0 when they can step now or have never stepped.</summary>
    public static long NextStepIn(ExtendedAction action, ExtendedActionParticipant participant, long now)
    {
        if (participant.LastStepAtSeconds is not { } last)
            return 0;
        long left = last + action.StepSeconds - now;
        return left > 0 ? left : 0;
    }

    /// <summary>The outcome's SV: the running AV against the action's TV (decision 26).</summary>
    public static int OutcomeSV(ExtendedAction action) => action.RunningAV - action.TV;

    /// <summary>The power the risk is read from (decisions 27 and 60): the power held plus the power from outside
    /// sources, which counts twice - once in the power held, once more here (tapping another dimension is wilder
    /// than your own mana).</summary>
    public static int RiskPower(int powerHeld, int sourcePowerHeld) => powerHeld + sourcePowerHeld;

    /// <summary>How much risk the power held adds on a step (decisions 27 and 60): every time the power the risk
    /// reads (<see cref="RiskPower"/>) passes another multiple of <paramref name="powerPerRisk"/>, the risk rises
    /// by 1 - the rise from what the action held before to what it holds after the step. 0 or less: the power adds
    /// no risk.</summary>
    public static int PowerRiskRise(int oldPowerHeld, int oldSourcePowerHeld, int newPowerHeld, int newSourcePowerHeld,
        int powerPerRisk)
    {
        if (powerPerRisk <= 0)
            return 0;
        return RiskPower(newPowerHeld, newSourcePowerHeld) / powerPerRisk
             - RiskPower(oldPowerHeld, oldSourcePowerHeld) / powerPerRisk;
    }

    /// <summary>Whether leaving the action before it ends ruins it (decision 28): a ruin-on-break action's leaving
    /// is a break of it. The leaving screen warns with this.</summary>
    public static bool LeavingRuins(ExtendedAction action) =>
        action.Status == ExtendedActionStatus.Running && action.RuinedByBreak;

    /// <summary>Why an action that isn't running can't be changed, or null while it runs.</summary>
    public static string? NotRunningRefusal(ExtendedAction action) => action.Status switch
    {
        ExtendedActionStatus.Running => null,
        ExtendedActionStatus.Completed => $"{action.Name} is complete.",
        ExtendedActionStatus.Ruined => $"{action.Name} is ruined.",
        ExtendedActionStatus.Abandoned => $"{action.Name} was abandoned.",
        _ => null
    };

    /// <summary>
    /// Why <paramref name="character"/> can't take a step in <paramref name="action"/> now, or null: they can't act,
    /// their last step was less than the step time ago, the skill isn't one of the action's (when it lists some) or
    /// they can't check it, the step's payment can't be paid (<paramref name="stepPayment"/>: its pool costs - mana
    /// and outside sources together - and the power poured in from a source, planned the one way,
    /// <see cref="PowerPoolPayment"/>), power is poured into a non-ritual (decision 59) or from a pool power isn't
    /// paid in, or the action's cost and boost can't be paid. The components on hand are checked by the service (it
    /// reads the items).
    /// </summary>
    public static string? StepRefusal(ExtendedAction action, ExtendedActionParticipant participant, CharacterEdit character,
        ExtendedActionStepRequest request, long now, PoolPayment? stepPayment = null)
    {
        if (request.Boost < 0)
            return "A boost can't be negative.";
        if (request.Power < 0)
            return "The power poured into a step can't be negative.";
        if (character.CannotActReason is { } cannotAct)
            return $"{cannotAct}: {character.Name} can't take a step in {action.Name}.";
        long nextStepIn = NextStepIn(action, participant, now);
        if (nextStepIn > 0)
            return $"{character.Name} can't take another step in {action.Name} for {Wait(nextStepIn)}.";
        if (string.IsNullOrWhiteSpace(request.Skill))
            return "Pick a skill for the step.";
        var skill = request.Skill.Trim();
        if (action.Skills.Count > 0 && !action.Skills.Any(s => s.Equals(skill, StringComparison.OrdinalIgnoreCase)))
            return $"{skill} isn't one of {action.Name}'s skills.";
        if (SkillCheckContext.Find(character, skill) == null)
            return $"{character.Name} can't check {skill}.";
        // The step's payment: its pool costs (two on one pool are one cost of the sum, MergeStepCosts) and the
        // power poured in from an outside source, planned the one way (PowerPoolPayment) and checked as one,
        // before anything is paid (as a cast's pools are); the any-one-school mana (decision 51) is settled first,
        // as a cast's is
        if (PowerCasting.AnySchoolRefusal(character, action.Name, Payment(action), request.AnySchool) is { } anySchool)
            return anySchool;
        if (stepPayment?.Refusal() is { } poolRefusal)
            return poolRefusal;
        if (request.Power > 0)
        {
            if (action.Kind != ExtendedActionKind.Ritual)
                return "Only a ritual can gather power in its steps.";
            // A ritual's step may also draw its power from an outside source (stage 8b, Rocky 2026-12-17), paid through
            // the step's payment above; a cast's X and pump stay mana or FAT (PowerPaying.PoolRefusal)
            if (PowerPools.SourceOf(request.PowerPool ?? "") == null
                && PowerPaying.PoolRefusal(request.PowerPool) != null)
                return "Power is paid in mana, an outside source or FAT.";
        }
        var actionCost = Combat.ActionCost.For(request.CostType, request.Boost);
        if (!character.ActionPoints.CanPay(actionCost))
            return Combat.CombatService.CannotPay(character, actionCost);
        return null;
    }

    /// <summary>The step's line at the table: "Alia takes a step in Ward of the Keep: Ritual Magic 12 + 2 = 14 vs
    /// TV 9, SV +5; AV 11." (the step TV is always shown; the power poured in - "7 power from the Plane of Fire"
    /// when it came from an outside source, <paramref name="powerSourceName"/> - and the skipped components read
    /// after the SV).</summary>
    public static string StepLine(ExtendedAction action, string characterName, string skillName, int abilityScore,
        int roll, int tv, int sv, int powerAdded, bool skippedComponents, int runningAV, string? powerSourceName = null)
    {
        var roll_ = $"{characterName} takes a step in {action.Name}: {skillName} {abilityScore} " +
                    $"{(roll < 0 ? "-" : "+")} {Math.Abs(roll)} = {abilityScore + roll} vs TV {tv}, SV {Signed(sv)}";
        var notes = new List<string>();
        if (powerAdded > 0)
            notes.Add(powerSourceName != null ? $"{powerAdded} power from the {powerSourceName}" : $"{powerAdded} power poured in");
        if (skippedComponents && HasComponents(action))
            notes.Add($"components skipped (+{GameRules.PowerOptionTV} TV)");
        return notes.Count == 0
            ? $"{roll_}; AV {runningAV}."
            : $"{roll_}, {string.Join(", ", notes)}; AV {runningAV}.";
    }

    /// <summary>The ruin line: "The ritual Ward of the Keep is ruined: Alia's concentration broke."</summary>
    public static string RuinLine(ExtendedAction action, string reason) =>
        $"The {KindWord(action.Kind)} {action.Name} is ruined: {reason}.";

    /// <summary>The GM's line for a ruined action (decision 27): the power held and the risk, the backlash the
    /// GM's to decide; null when there's neither. Power from outside sources is named when some came from them:
    /// "Ward of the Keep holds 12 power (4 from the Plane of Fire), risk 5: the backlash is the GM's to decide."</summary>
    public static string? BacklashLine(ExtendedAction action)
    {
        if (action.PowerHeld <= 0 && action.Risk <= 0)
            return null;
        var held = $"{action.PowerHeld} power";
        if (action.SourcePowerHeld > 0 && SourcePowerBreakdown(action) is { } from)
            held += $" ({from})";
        return $"{action.Name} holds {held}, risk {action.Risk}: the backlash is the GM's to decide.";
    }

    // Where the power from outside sources came from, by source in first-poured order: "4 from the Plane of
    // Fire", and two sources "2 from the Plane of Fire, 2 from the Void"
    private static string? SourcePowerBreakdown(ExtendedAction action)
    {
        var amounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var step in action.Steps)
        {
            if (step.PowerSourceName is not { } name || step.PowerAdded <= 0)
                continue;
            if (!amounts.ContainsKey(name))
                order.Add(name);
            amounts[name] = amounts.GetValueOrDefault(name) + step.PowerAdded;
        }
        return order.Count == 0 ? null : string.Join(", ", order.Select(name => $"{amounts[name]} from the {name}"));
    }

    /// <summary>The completion line: "Ward of the Keep is complete: AV 23 vs TV 15, SV +8.", plus a ritual's power
    /// held (" 7 power held.").</summary>
    public static string CompleteLine(ExtendedAction action)
    {
        var line = $"{action.Name} is complete: AV {action.RunningAV} vs TV {action.TV}, SV {Signed(OutcomeSV(action))}.";
        return action.Kind == ExtendedActionKind.Ritual && action.PowerHeld > 0 ? $"{line} {action.PowerHeld} power held." : line;
    }

    /// <summary>What a ritual begun from a power's completion line says when its outcome isn't delivered itself
    /// (stage 8b): a ritual that doesn't deliver in this stage (an attack, an area, a chain or a place delivery, or a
    /// check against the target's defense or resistance), or a leader or target gone - the GM applies it, as stage
    /// 8a reports.</summary>
    public const string ReportedForGm = "reported for the GM to apply";

    /// <summary>
    /// The completion line for a ritual begun from a power (stage 8b): the outcome is the cast's - "Ward of the
    /// Keep is complete: AV 23 vs TV 15, SV +8, 7 power: &lt;what landed&gt;." - with the power held and the parts
    /// the cast resolver returns (<see cref="PowerCastResolver.Describe"/> style). <paramref name="what"/> null: the
    /// outcome isn't delivered itself, so the line says it's <see cref="ReportedForGm"/> (rule 3). No parts but
    /// delivered: the line ends at the power held (or at the SV, with none held).
    /// </summary>
    public static string RitualCompleteLine(ExtendedAction action, IReadOnlyList<string>? what)
    {
        var line = $"{action.Name} is complete: AV {action.RunningAV} vs TV {action.TV}, SV {Signed(OutcomeSV(action))}";
        if (action.PowerHeld > 0)
            line += $", {action.PowerHeld} power";
        return what switch
        {
            null => $"{line}: {ReportedForGm}.",
            { Count: > 0 } => $"{line}: {string.Join("; ", what)}.",
            _ => $"{line}."
        };
    }

    /// <summary>The begin line for a ritual started from a power (stage 8b): "Alia begins the ritual Ward of the
    /// Keep."</summary>
    public static string BeginLine(ExtendedAction action, string characterName) =>
        $"{characterName} begins the {KindWord(action.Kind)} {action.Name}.";

    /// <summary>The abandoned line: "Ward of the Keep is abandoned."</summary>
    public static string AbandonLine(ExtendedAction action) => $"{action.Name} is abandoned.";

    /// <summary>An SV in words: "+5", "-3", "0".</summary>
    public static string Signed(int value) => value > 0 ? $"+{value}" : value.ToString(CultureInfo.InvariantCulture);

    /// <summary>How long to wait, in words: "40 seconds", "2 minutes", "1 hour 30 minutes".</summary>
    public static string Wait(long seconds)
    {
        if (seconds >= 3600)
        {
            var hours = seconds / 3600;
            var minutes = seconds % 3600 / 60;
            var hourText = $"{hours} hour{(hours == 1 ? "" : "s")}";
            return minutes == 0 ? hourText : $"{hourText} {minutes} minute{(minutes == 1 ? "" : "s")}";
        }
        if (seconds >= 60)
        {
            var minutes = seconds / 60;
            return $"{minutes} minute{(minutes == 1 ? "" : "s")}";
        }
        return $"{seconds} second{(seconds == 1 ? "" : "s")}";
    }
}
