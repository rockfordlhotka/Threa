using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameMechanics.Combat;
using GameMechanics.Map;
using Threa.Dal.Dto;

namespace GameMechanics.Powers;

/// <summary>How a power's generic points are paid (decision 31): each with mana from any school, 2 AP, or 1 AP + 1 FAT.</summary>
public enum GenericPayment
{
    /// <summary>2 AP a point (a cost that isn't an action).</summary>
    TwoAP = 0,

    /// <summary>1 AP + 1 FAT a point (a cost that isn't an action).</summary>
    APAndFAT = 1,

    /// <summary>1 mana a point, from the pool <see cref="CastRequest.GenericPool"/> (any school's).</summary>
    Mana = 2
}

/// <summary>A cast as the caster asks for it (design/POWERS.md "Stage 3a").</summary>
public sealed record CastRequest
{
    /// <summary>The power: the skill whose definition has power settings.</summary>
    public string SkillId { get; init; } = "";

    /// <summary>Whom it is cast on: a character at the caster's table, or null (or the caster's id) for the caster.</summary>
    public int? TargetId { get; init; }

    /// <summary>The action's cost (1 AP + 1 FAT or 2 AP) with any boost bought.</summary>
    public ActionCost Cost { get; init; } = ActionCost.For(ActionCostType.OneAPOneFat);

    /// <summary>The boost bought with the action's cost (added to the AS).</summary>
    public int Boost { get; init; }

    /// <summary>How the power's generic points are paid.</summary>
    public GenericPayment GenericPayment { get; init; } = GenericPayment.TwoAP;

    /// <summary>The mana pool (<c>"mana:fire"</c>) generic points come from with <see cref="GenericPayment.Mana"/>.</summary>
    public string? GenericPool { get; init; }

    /// <summary>The school (its id) the power's any-one-school mana (<c>mana:any</c>, decision 51) is paid from: the
    /// caster chooses ONE school for all of it, on top of whatever that school's own named cost takes. Null: the one
    /// school that can pay it is chosen, and <see cref="PowerCasting.AnySchoolRefusal"/> says why when none can or more
    /// than one can and none was named.</summary>
    public string? AnySchool { get; init; }

    /// <summary>The cost's X (decision 40): power chosen and paid before the roll, spent whatever the roll.</summary>
    public int X { get; init; }

    /// <summary>The mana pool X is paid from (any school's), or null for FAT (into the pending pool).</summary>
    public string? XPool { get; init; }

    /// <summary>Straight FAT pumped after a success (decision 32): up to this much, if the roll succeeds.</summary>
    public int Pump { get; init; }

    /// <summary>The mana pool the pump is paid from, or null for FAT.</summary>
    public string? PumpPool { get; init; }

    /// <summary>The VIT each Drive turns into FAT when FAT left runs short of X or the pump (0: never Drive).</summary>
    public int DriveVitality { get; init; }

    /// <summary>The most Drives the cast may make in all (each 1 AP, and +1 TV after the first).</summary>
    public int MaxDrives { get; init; } = 1;

    /// <summary>Skip the power's gestures (+1 TV, decision 36).</summary>
    public bool SkipGestures { get; init; }

    /// <summary>Skip the power's vocals (+1 TV).</summary>
    public bool SkipVocals { get; init; }

    /// <summary>Skip the power's components (+1 TV): none are used up.</summary>
    public bool SkipComponents { get; init; }

    /// <summary>Steps down the time ladder (decision 37: n rounds → ... → a full round → one action), +1 TV each.</summary>
    public int FasterSteps { get; init; }

    /// <summary>
    /// An area (stage 6): where a circle's middle is placed, or where a cone or line from the caster points, on the battle
    /// map; null without a map (the area then catches <see cref="TargetIds"/>).
    /// </summary>
    public CastArea? Area { get; init; }

    /// <summary>
    /// A chain's targets in the order it reaches them (stage 6), or, without a battle map, whom an area catches. Unused
    /// for one target (<see cref="TargetId"/>).
    /// </summary>
    public IReadOnlyList<int> TargetIds { get; init; } = [];
}

/// <summary>
/// Where an area is aimed on the battle map (stage 6): <paramref name="AtCharacterId"/>'s token, or else the spot
/// (<paramref name="X"/>, <paramref name="Y"/>) in squares.
/// </summary>
public sealed record CastArea(double X = 0, double Y = 0, int? AtCharacterId = null);

/// <summary>A power the character can cast: its skill (level 1 or more), the skill's definition and its power settings.</summary>
public sealed record CastablePower(SkillEdit Skill, Skill Definition, PowerSettings Power)
{
    public string Name => Skill.Name;

    /// <summary>The rounds casting it takes (0 one action, 1 a full round, N rounds: <see cref="ActionDuration.Rounds"/>).</summary>
    public int TakesRounds => ActionDuration.Rounds(Definition.Takes, Definition.TakesRounds);
}

/// <summary>
/// The deferred cast of a power that takes a full round or longer (<see cref="FullRoundActionKind.Cast"/>): what it
/// needs when it completes. Everything was paid when it started.
/// </summary>
public class CastPayload
{
    [JsonPropertyName("skillId")]
    public string SkillId { get; set; } = "";

    [JsonPropertyName("skillName")]
    public string SkillName { get; set; } = "";

    /// <summary>The target's character id (the caster's own for itself).</summary>
    [JsonPropertyName("targetId")]
    public int TargetId { get; set; }

    [JsonPropertyName("targetName")]
    public string TargetName { get; set; } = "";

    [JsonPropertyName("boost")]
    public int Boost { get; set; }

    /// <summary>The multiple-action penalty read before the action was paid.</summary>
    [JsonPropertyName("multipleActionPenalty")]
    public int MultipleActionPenalty { get; set; }

    /// <summary>The fail penalty's rounds (<see cref="PowerCasting.FailPenaltyRounds"/>), as paid.</summary>
    [JsonPropertyName("failRounds")]
    public int FailRounds { get; set; }

    /// <summary>The X paid when it started (power it adds when it lands).</summary>
    [JsonPropertyName("x")]
    public int X { get; set; }

    /// <summary>The FAT to pump when it succeeds (<see cref="CastRequest.Pump"/>), and where from.</summary>
    [JsonPropertyName("pump")]
    public int Pump { get; set; }

    [JsonPropertyName("pumpPool")]
    public string? PumpPool { get; set; }

    [JsonPropertyName("driveVitality")]
    public int DriveVitality { get; set; }

    [JsonPropertyName("maxDrives")]
    public int MaxDrives { get; set; }

    /// <summary>The TV the cast's action options added (<see cref="PowerOptions.ExtraTV"/>).</summary>
    [JsonPropertyName("extraTV")]
    public int ExtraTV { get; set; }

    /// <summary>A subtle cast (decision 39): its lines are the GM's only.</summary>
    [JsonPropertyName("subtle")]
    public bool Subtle { get; set; }

    /// <summary>What players see of a subtle cast once it completes (<see cref="PowerCastResolver.SeenOf"/>), set by
    /// <see cref="PowerCastResolver.CompleteAsync"/> for the time system to log; not stored.</summary>
    [JsonIgnore]
    public string? SeenLine { get; set; }

    /// <summary>The Drives already made for this cast (paying X): the next is that much harder.</summary>
    [JsonPropertyName("drivesMade")]
    public int DrivesMade { get; set; }

    /// <summary>An area's, a chain's or a place's aim when the cast started (stage 10c): the same inputs the
    /// cast-now path plans from (<see cref="CastArea"/>). Null for a cast on one target.</summary>
    [JsonPropertyName("area")]
    public CastAreaPayload? Area { get; set; }

    /// <summary>A chain's targets in the order the chain reaches them, or an area's targets without a battle
    /// map, when the cast started (stage 6): what the completion re-plans from. Empty for a cast on one target.</summary>
    [JsonPropertyName("targetIds")]
    public List<int> TargetIds { get; set; } = [];

    /// <summary>The school the any-one-school mana (decision 51) was actually paid from when the cast started:
    /// the one <see cref="PowerCasting.AnySchoolOf"/> settled on. Null without any-school mana. The school's
    /// color decides the damage type when it sets one (decision 51, design/POWERS.md "Built (stage 10c)").</summary>
    [JsonPropertyName("anySchool")]
    public string? AnySchool { get; set; }

    /// <summary>Whether the cast started with staff rights - the table's GM's or an administrator's, or its
    /// NPC agent's (the agent acts for the GM) - rather than a player's own (stage 10c):
    /// the completion re-plans an area's, a chain's or a place's aim with the equivalent rights, so a hidden
    /// NPC the cast reaches stays a target it reaches, as it was when the cast started. False for a cast a
    /// player started with their own rights, and for one stored before this (optional, so stored casts stay
    /// readable).</summary>
    [JsonPropertyName("staffRights")]
    public bool StaffRights { get; set; }

    /// <summary>The table the cast started at: the table whose GM's, an administrator's
    /// or its NPC agent's rights the cast started with (<see cref="StaffRights"/>). The completion's staff
    /// map rights are scoped to it - they read that table's map with them, and no token of any other.
    /// <see cref="Guid.Empty"/> for a cast started with no table, and for one stored before this
    /// (optional, so stored casts stay readable).</summary>
    [JsonPropertyName("staffTableId")]
    public Guid StaffTableId { get; set; }

    /// <summary>The table the cast started at (stage 10c): the completion - its exchange, its re-planned
    /// targets, its region and its clock - runs at that table, wherever the caster is listed by then (a
    /// caster can be listed at more than one table), and the caster off it by the completion is told to the
    /// GM, as when the caster left the table. <see cref="Guid.Empty"/> for a cast started with no table, and
    /// for one stored before this (optional, so stored casts stay readable): the completion then takes the
    /// caster's first table, as it did before.</summary>
    [JsonPropertyName("tableId")]
    public Guid TableId { get; set; }

    public string Serialize() => JsonSerializer.Serialize(this);
}

/// <summary>A cast's area aim as a full-round cast stores it (stage 10c): the spot's squares, or the character
/// whose token it is aimed at - the same inputs <see cref="CastOnCasterAsync"/> and the completion plan from.</summary>
public class CastAreaPayload
{
    [JsonPropertyName("x")]
    public double X { get; set; }

    [JsonPropertyName("y")]
    public double Y { get; set; }

    [JsonPropertyName("atCharacterId")]
    public int? AtCharacterId { get; set; }

    /// <summary>The aim a request carries, as the payload stores it; null without one.</summary>
    public static CastAreaPayload? From(CastArea? area) =>
        area == null ? null : new CastAreaPayload { X = area.X, Y = area.Y, AtCharacterId = area.AtCharacterId };

    /// <summary>The aim back, as the cast-now path has it.</summary>
    public CastArea ToArea() => new(X, Y, AtCharacterId);
}

/// <summary>Why a power can't be cast (a rule's refusal, for the player to read); nothing was paid.</summary>
public sealed class PowerCastRefusedException(string message) : InvalidOperationException(message);

/// <summary>What a cast came to.</summary>
/// <param name="Message">For the caster's player and the table's log.</param>
/// <param name="Started">A cast that takes a full round or longer started: it lands when it completes.</param>
/// <param name="Succeeded">Whether it worked (null: started, not rolled yet; or not rolled at all).</param>
/// <param name="SuccessValue">The roll's SV (0 without a check), or null when nothing was rolled.</param>
/// <param name="ConcentrationNote">The concentration the cast ended, or null.</param>
/// <param name="TargetId">The target's character id (the caster's own for itself).</param>
/// <param name="TargetChanged">Whether something landed on a target other than the caster (its page reloads).</param>
/// <param name="SourcesSpent">Outside sources whose table state the cast drew down (their cards reload).</param>
/// <param name="GmOnly">Whether the table's log line is the GM's only (an NPC players can't see is involved).</param>
/// <param name="Subtle">A subtle cast (decision 39): <see cref="Message"/> is the GM's only, and the table's log gets
/// <see cref="PlayersMessage"/>, which doesn't name the caster.</param>
public sealed record PowerCastOutcome(string Message, bool Started, bool? Succeeded, int? SuccessValue,
    string? ConcentrationNote, int TargetId, bool TargetChanged, IReadOnlyList<string> SourcesSpent, bool GmOnly = false,
    bool Subtle = false)
{
    /// <summary>A subtle cast's line for the players (null otherwise): what can be seen, without the caster.</summary>
    public string? PlayersMessage { get; init; }

    /// <summary>
    /// A power attack that succeeded (stage 5a): the targeted exchange it started, which its target defends in; null
    /// otherwise (or when it couldn't be started: the message says so).
    /// </summary>
    public Guid? InteractionId { get; init; }

    /// <summary>
    /// A success on someone else that isn't an attack (stage 5c): the offer waiting for its target to accept or resist it;
    /// null otherwise.
    /// </summary>
    public Guid? OfferId { get; init; }

    /// <summary>An area's or a chain's success (stage 6): the exchanges it started, one per target it attacks.</summary>
    public IReadOnlyList<Guid> InteractionIds { get; init; } = [];

    /// <summary>An area's or a chain's success (stage 6): the offers waiting for its targets' answers, one per target.</summary>
    public IReadOnlyList<Guid> OfferIds { get; init; } = [];

    /// <summary>
    /// A line for the GM's eyes only (stage 6): an area's or a chain's targets the players aren't shown, which
    /// <see cref="Message"/> leaves out; null when there are none.
    /// </summary>
    public string? GmMessage { get; init; }
}

/// <summary>
/// What a power's (or a ritual step's) any-one-school mana (decision 51) asks of the one school that pays it: the
/// <c>mana:any</c> points, and what else that school would pay on top of them - the power's (or the step's) own
/// named cost on its mana, and the generic points when they are paid with that school's mana (as
/// <see cref="PowerCasting.PoolSpends"/> merges them). A school's pool has to hold the whole of it to pay
/// (<see cref="PowerCasting.AnySchoolPools"/>), so the cast screens' choices and the payment agree.
/// </summary>
public sealed record AnySchoolPayment
{
    /// <summary>The mana:any points; 0 without any-school mana.</summary>
    public int AnyAmount { get; init; }

    /// <summary>The power's (or the step's) pool costs: the school that pays the any-school mana also pays the
    /// costs on its own mana.</summary>
    public IReadOnlyList<PowerPoolCost> Costs { get; init; } = [];

    /// <summary>The generic points paid with mana from <see cref="GenericPool"/>; 0 when they aren't paid with mana.</summary>
    public int GenericPoints { get; init; }

    /// <summary>The pool the generic points come from (<c>"mana:fire"</c>); null when they aren't paid with mana.</summary>
    public string? GenericPool { get; init; }

    /// <summary>What a cast asks, as <paramref name="request"/> pays it.</summary>
    public static AnySchoolPayment For(PowerSettings power, CastRequest request) => new()
    {
        AnyAmount = PowerCasting.AnyManaAmount(power),
        Costs = power.PoolCosts,
        GenericPoints = request.GenericPayment == GenericPayment.Mana ? Math.Max(0, power.GenericCost) : 0,
        GenericPool = request.GenericPayment == GenericPayment.Mana ? request.GenericPool : null
    };

    /// <summary>What a ritual step asks: its step costs merged the one way <see cref="ExtendedActions.StepSpends"/>
    /// pays them (a step's generic points are none).</summary>
    public static AnySchoolPayment ForSteps(IEnumerable<PowerPoolCost> mergedCosts) => new()
    {
        AnyAmount = PowerCasting.AnyManaAmount(mergedCosts),
        Costs = mergedCosts.ToList()
    };

    /// <summary>What a school (its id) would pay in total if it paid the any-school mana: its own named cost, the
    /// any-school points, and the generic points when they come from its mana.</summary>
    public int TotalFor(string? schoolId)
    {
        var total = Math.Max(0, AnyAmount);
        if (schoolId == null)
            return total;
        total += Costs.Where(c => c.Amount > 0
                && string.Equals(PowerPools.SchoolOf(c.Pool), schoolId, StringComparison.Ordinal))
            .Sum(c => c.Amount);
        if (GenericPoints > 0 && string.Equals(PowerPools.SchoolOf(GenericPool ?? ""), schoolId, StringComparison.Ordinal))
            total += GenericPoints;
        return total;
    }
}

/// <summary>
/// Casting a power (design/POWERS.md "Stage 3a"; decisions 3-5, 8, 9, 31, 50, 73 and 75): what can be cast, on whom,
/// what it costs and what a failure costs. <see cref="PowerCastingService"/> runs a cast on the stored characters;
/// <see cref="PowerCastResolver"/> rolls it and lands what it does.
/// </summary>
public static class PowerCasting
{
    /// <summary>The powers <paramref name="character"/> can cast: skills at level 1 or more whose definition has power settings.</summary>
    public static IReadOnlyList<CastablePower> Powers(CharacterEdit character) =>
        (character.Skills ?? Enumerable.Empty<SkillEdit>())
            .Where(s => s.Level >= 1)
            .Select(s => (skill: s, definition: character.SkillDefinitions.FirstOrDefault(d => d.Id == s.Id)))
            .Where(p => p.definition?.Power != null)
            .Select(p => new CastablePower(p.skill, p.definition!, p.definition!.Power!))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>The power with skill id <paramref name="skillId"/> the character can cast, or null.</summary>
    public static CastablePower? Find(CharacterEdit character, string skillId) =>
        Powers(character).FirstOrDefault(p => p.Skill.Id == skillId);

    /// <summary>
    /// Whether <paramref name="power"/> is an attack (stage 5a, decision 55): cast, then defended against through the
    /// targeted exchange (<see cref="Messaging.TargetingActionType.PowerAttack"/>), the cast's total its AV. An attack
    /// delivery, or a power cast on someone else that is rolled against the target's defense or (stage 5b) resistance.
    /// </summary>
    public static bool IsAttack(PowerSettings power) =>
        power.Delivery.Kind == PowerDeliveryKind.Attack
        || power.Delivery.Kind is PowerDeliveryKind.Other or PowerDeliveryKind.Area or PowerDeliveryKind.Chain
            && power.Check.Kind is PowerCheckKind.TargetDefense or PowerCheckKind.TargetResistance;

    /// <summary>
    /// Whether <paramref name="power"/> reaches many targets with one cast (design/POWERS.md "Built (stage 6)"): an area, or
    /// a chain. Each target gets what one target of the same power gets (an exchange, or an offer).
    /// </summary>
    public static bool IsMultiTarget(PowerSettings power) =>
        power.Delivery.Kind is PowerDeliveryKind.Area or PowerDeliveryKind.Chain;

    /// <summary>
    /// Whether <paramref name="power"/> is cast on a place (design/POWERS.md "Built (stage 7)"): it draws a scene region
    /// whose trigger does the power to whoever is in it, for a while.
    /// </summary>
    public static bool IsPlace(PowerSettings power) => power.Delivery.Kind == PowerDeliveryKind.Place;

    // A place (stage 7): what its region's trigger can't do yet, or null. It lasts a while; it is rolled against a fixed
    // TV only (a trigger makes no roll of its own); its effect and damage are the trigger's, so no healing
    private static string? PlaceNotYet(CastablePower power)
    {
        var settings = power.Power;
        if (!(settings.Delivery.AreaMeters > 0))
            return $"{power.Name} is a place with no size: the GM sets it in the skill editor.";
        if (settings.Lasting.Kind is PowerLastingKind.Instant or PowerLastingKind.Toggle)
            return $"{power.Name} is a place that doesn't last: give it a duration or sustain it (a moment's blast is an area).";
        if (settings.Lasting.Kind == PowerLastingKind.Duration && !(settings.Delivery.PlaceSeconds > 0))
            return $"{power.Name} is a place with no duration: the GM sets how long it lasts in the skill editor.";
        if (settings.Check.Kind is PowerCheckKind.TargetDefense or PowerCheckKind.TargetResistance)
            return $"{power.Name} is a place rolled against its targets' {(settings.Check.Kind == PowerCheckKind.TargetDefense ? "defense" : "resistance")}: a place's trigger makes no roll, so that comes in a later stage.";
        if (settings.Outcome.Healing != PowerHealing.None)
            return $"{power.Name} is a place that heals: healing in a place comes in a later stage.";
        if (settings.Outcome.EffectTemplateId == null && string.IsNullOrWhiteSpace(settings.Outcome.DamageType)
            && !settings.Delivery.PlaceDarkness && settings.Delivery.PlaceTerrain == MapTerrain.Normal)
            return $"{power.Name} is a place that does nothing: give it an effect, damage, darkness or terrain.";
        foreach (var cost in settings.PoolCosts.Where(c => c.Amount > 0))
            if (PowerPools.SchoolOf(cost.Pool) == null && PowerPools.SourceOf(cost.Pool) == null)
                return $"{power.Name}'s cost from {PowerPools.Describe(cost.Pool)} can't be paid yet.";
        return null;
    }

    /// <summary>The battle map's area template shape for an area's <paramref name="shape"/>.</summary>
    public static MapTemplateKind TemplateKind(PowerAreaShape shape) => shape switch
    {
        PowerAreaShape.Cone => MapTemplateKind.Cone,
        PowerAreaShape.Line => MapTemplateKind.Line,
        _ => MapTemplateKind.Circle
    };

    /// <summary>
    /// The warning when an area catches its own caster (design/POWERS.md "Built (stage 6)": warned, never refused), in the
    /// cast's line and on the Magic tab before casting.
    /// </summary>
    public static string CaughtWarning(string casterName, string powerName) =>
        $"{casterName} is caught in their own {powerName} too";

    /// <summary>Names in a sentence: "Bo", "Bo and Cy", "Bo, Cy and Dee".</summary>
    public static string JoinNames(IEnumerable<string> names)
    {
        var list = names.ToList();
        return list.Count switch
        {
            0 => "no one",
            1 => list[0],
            _ => $"{string.Join(", ", list.Take(list.Count - 1))} and {list[^1]}"
        };
    }

    /// <summary>
    /// Whether <paramref name="power"/>'s target resists it instead of defending (stage 5b): an attack whose check is
    /// against the target's resistance (<see cref="PowerCheck.ResistWith"/>; <see cref="PowerResistance"/>).
    /// </summary>
    public static bool IsResisted(PowerSettings power) =>
        IsAttack(power) && power.Check.Kind == PowerCheckKind.TargetResistance;

    /// <summary>
    /// Whether <paramref name="power"/> is a ritual (design/POWERS.md decision 59): its timing is an extended
    /// action, so it isn't cast - it is begun as one (<c>ExtendedActionService.BeginRitualAsync</c>, stage 8b).
    /// </summary>
    public static bool IsRitual(PowerSettings power) => power.Ritual != null;

    /// <summary>
    /// Whether a ritual power delivers its own outcome when it completes (stage 8b's default): a Self or Other
    /// delivery with a check that isn't against the target's defense or resistance. A ritual whose delivery is an
    /// attack, an area, a chain or a place, or whose check is against the target's defense or resistance, can still
    /// be begun (it's an extended action all the same), but its outcome is reported for the GM to apply, as stage
    /// 8a reports.
    /// </summary>
    public static bool RitualDelivers(PowerSettings power) =>
        power.Delivery.Kind is PowerDeliveryKind.Self or PowerDeliveryKind.Other
        && power.Check.Kind is not (PowerCheckKind.TargetDefense or PowerCheckKind.TargetResistance);

    /// <summary>Why a power like this can't be cast on this path yet (a later stage builds it), or null.</summary>
    public static string? NotYet(CastablePower power)
    {
        var settings = power.Power;
        if (IsRitual(settings))
            return $"{power.Name} is a ritual: begin it as an extended action.";
        if (IsPlace(settings))
            return PlaceNotYet(power);
        if (IsMultiTarget(settings))
        {
            // One cast on many targets (stage 6): what one caster's concentration can't do for many comes later
            if (settings.Lasting.Kind == PowerLastingKind.Sustained)
                return $"{power.Name} reaches many targets: sustaining an area or a chain comes in a later stage.";
            if (settings.Outcome.Healing == PowerHealing.LikeMedical)
                return $"{power.Name} reaches many targets: healing them like treatment (the caster's one concentration) can't be.";
            if (settings.Delivery.Kind == PowerDeliveryKind.Area && !(settings.Delivery.AreaMeters > 0))
                return $"{power.Name} is an area with no size: the GM sets it in the skill editor.";
            if (settings.Delivery.Kind == PowerDeliveryKind.Chain
                && (settings.Delivery.ChainJumps < 1 || !(settings.Delivery.ChainMeters > 0)))
                return $"{power.Name} is a chain with no jumps: the GM sets how many and how far in the skill editor.";
        }
        if (IsAttack(settings))
        {
            if (settings.Check.Kind == PowerCheckKind.None)
                return $"{power.Name} is an attack: it needs a casting roll (its total is what the target defends against).";
            if (IsResisted(settings) && string.IsNullOrWhiteSpace(settings.Check.ResistWith))
                return $"{power.Name} is resisted, but doesn't say with what.";
            if (settings.Outcome.Healing != PowerHealing.None)
                return $"{power.Name} is an attack: an attack doesn't heal.";
            if (settings.Lasting.Kind == PowerLastingKind.Sustained)
                return $"{power.Name} is a sustained attack: that comes in a later stage.";
            // A dispel is something the hit does too (design/POWERS.md "Built (stage 11)"; review finding 2):
            // an attack whose outcome carries dispel tags is not one that would do nothing
            if (string.IsNullOrWhiteSpace(settings.Outcome.DamageType) && settings.Outcome.EffectTemplateId == null
                && settings.Outcome.Scale == PowerScale.None && settings.Outcome.DispelTags.Count == 0)
                return $"{power.Name} is an attack with neither damage, an effect nor a reading: it would do nothing on a hit.";
        }
        else
        {
            if (settings.Check.Kind is PowerCheckKind.TargetDefense or PowerCheckKind.TargetResistance)
                return $"{power.Name} is rolled against its target's {(settings.Check.Kind == PowerCheckKind.TargetDefense ? "defense" : "resistance")}: only a power cast on someone else can be.";
            if (!string.IsNullOrWhiteSpace(settings.Outcome.DamageType))
                return $"{power.Name} does damage: only an attack can (its target defends).";
        }
        if (settings.Outcome.Healing == PowerHealing.LikeMedical && settings.Lasting.Kind == PowerLastingKind.Sustained)
            return $"{power.Name} can't both heal like treatment and be sustained: each is the caster's concentration.";
        foreach (var cost in settings.PoolCosts.Where(c => c.Amount > 0))
            if (PowerPools.SchoolOf(cost.Pool) == null && PowerPools.SourceOf(cost.Pool) == null)
                return $"{power.Name}'s cost from {PowerPools.Describe(cost.Pool)} can't be paid yet.";
        return null;
    }

    /// <summary>
    /// Why <paramref name="power"/>, an attack (<see cref="IsAttack"/>), can't be cast as <paramref name="request"/> asks
    /// on its target, or null: never on the caster, not subtly (its target sees who attacks it). A cast that takes a
    /// full round or longer is cast as any full-round cast is (stage 10c): started and paid now, rolled and landed
    /// when the casting completes.
    /// </summary>
    public static string? AttackRefusal(CastablePower power, CastRequest request, bool targetIsCaster)
    {
        if (IsMultiTarget(power.Power))
        {
            // An area or a chain (stage 6): its targets picked as it is cast
            if (IsAttack(power.Power) && PowerOptions.IsSubtle(power.Power, request))
                return $"{power.Name} is an attack, which its targets see coming: it can't be cast subtly.";
            return null;
        }
        if (!IsAttack(power.Power))
            return null;
        if (targetIsCaster)
            return $"{power.Name} is an attack: pick its target.";
        if (PowerOptions.IsSubtle(power.Power, request))
            return $"{power.Name} is an attack, which its target sees coming: it can't be cast subtly.";
        return null;
    }

    /// <summary>
    /// Whether what <paramref name="power"/> does can be seen (Rocky, 2026-12-16: "players should only see areas that have
    /// a visible element - like fog, fire, etc."; silence isn't): a place of darkness always (its darkness is seen), else
    /// its <see cref="PowerOutcome.Visible"/> (<b>(default)</b> on: the GM turns it off for a silence). Only a visible
    /// power's place is drawn on players' maps (<c>SceneView.Places</c>) and its area's explosion or chain's beams played
    /// for them; the GM sees them all.
    /// </summary>
    public static bool IsVisible(PowerSettings power) =>
        (power.Delivery?.PlaceDarkness ?? false) || (power.Outcome?.Visible ?? true);

    /// <summary>
    /// The damage type a cast's SV damage is (decision 51, design/POWERS.md "Built (stage 10c)"): a power that deals
    /// SV damage (<see cref="PowerOutcome.DamageType"/> set) and asks for mana of any one school (<c>mana:any</c>) takes
    /// the damage type of the school that actually paid it when that school sets one
    /// (<see cref="MagicSchoolDefinition.DamageType"/>); otherwise the power's own. An inactive school's color sets
    /// nothing (the power's own type stands, as the screens - which list the active schools only - read it).
    /// <paramref name="paidSchool"/> is the school <see cref="AnySchoolOf"/> settled on; null without any-school mana,
    /// which leaves a power without <c>mana:any</c> unchanged (its own damage type stands, whatever school's mana it
    /// was paid with).
    /// </summary>
    public static string? DamageTypeFor(PowerSettings power, string? paidSchool,
        IReadOnlyList<MagicSchoolDefinition> schools)
    {
        var own = string.IsNullOrWhiteSpace(power.Outcome.DamageType) ? null : power.Outcome.DamageType.Trim();
        if (own == null || AnyManaAmount(power) <= 0 || string.IsNullOrWhiteSpace(paidSchool))
            return own;
        var school = School(paidSchool, schools);
        return string.IsNullOrWhiteSpace(school?.DamageType) ? own : school!.DamageType!.Trim();
    }

    /// <summary>The color that decided a cast's damage type for the log line ("life's color"), or null when the
    /// power's own damage type stands (no any-school mana, none paid, or the paid school sets no damage type).</summary>
    public static string? DamageColorNote(PowerSettings power, string? paidSchool,
        IReadOnlyList<MagicSchoolDefinition> schools)
    {
        if (string.IsNullOrWhiteSpace(paidSchool) || AnyManaAmount(power) <= 0
            || string.IsNullOrWhiteSpace(power.Outcome.DamageType))
            return null;
        var school = School(paidSchool, schools);
        // The color decided nothing when it gives the power's own type
        return string.IsNullOrWhiteSpace(school?.DamageType)
            || string.Equals(school!.DamageType.Trim(), power.Outcome.DamageType!.Trim(), StringComparison.OrdinalIgnoreCase)
            ? null : $"{school.Name.ToLowerInvariant()}'s color";
    }

    /// <summary>What an attack's, an area's or a chain's log line says of its damage when the color paid for
    /// `mana:any` decided its type, as the place's line names it
    /// (<see cref="PowerCastingService.PlaceWhat"/>): "Piercing damage (life's color)". Null when the color decided
    /// nothing - no any-school mana, none paid, or the paid school sets no damage type - and the line stays as it
    /// was.</summary>
    public static string? DamageColorPhrase(string? damageType, string? colorNote) =>
        colorNote == null || string.IsNullOrWhiteSpace(damageType)
            ? null
            : $"{damageType.Trim()} damage ({colorNote})";

    // Only an active school's color decides: the screens list the active schools only, so an
    // inactive school's color sets nothing here either - the power's own damage type stands
    private static MagicSchoolDefinition? School(string schoolId, IReadOnlyList<MagicSchoolDefinition> schools) =>
        schools.FirstOrDefault(s => s.IsActive && string.Equals(s.Id, schoolId, StringComparison.OrdinalIgnoreCase));

    /// <summary>The damage a power attack's hit adds to its SV: the power's base (decision 61) and the power poured in
    /// that buys damage (decision 54, +1 a point); 0 for a power without SV damage.</summary>
    public static int DamageBonus(PowerSettings power, int points)
    {
        if (string.IsNullOrWhiteSpace(power.Outcome.DamageType))
            return 0;
        var poured = BuysNow(power).HasFlag(PowerPumpBuys.Damage) ? Math.Max(0, points) : 0;
        // ½ a point for an area, a chain (stage 6) and a place (stage 7), whose power is spread, rounded down
        return Math.Max(0, power.Outcome.BaseDamage) + (IsMultiTarget(power) || IsPlace(power) ? poured / 2 : poured);
    }

    /// <summary>
    /// Whether an effect of this type harms whoever it is put on (a wound, a condition, a poison, a disease, a debuff):
    /// on anyone but the caster, that is an unwilling target, which waits for stage 5 (decision 75).
    /// </summary>
    public static bool IsHarmful(EffectType type) =>
        type is EffectType.Wound or EffectType.Condition or EffectType.Poison or EffectType.Disease or EffectType.Debuff;

    /// <summary>Why <paramref name="power"/>'s effect can't go on someone else yet (a harmful one), or null.</summary>
    public static string? HarmfulRefusal(CastablePower power, EffectTemplateDto? template, bool targetIsCaster) =>
        !targetIsCaster && template != null && IsHarmful(template.EffectType)
            ? $"{power.Name} puts {template.Name} on its target: on someone else that is an unwilling target, which comes in a later stage."
            : null;

    /// <summary>What the generic points cost in AP and FAT (a cost that isn't an action; nothing with mana).</summary>
    public static ActionCost GenericCost(GenericPayment payment, int points) => payment switch
    {
        GenericPayment.TwoAP => new ActionCost(2 * Math.Max(0, points), 0),
        GenericPayment.APAndFAT => new ActionCost(Math.Max(0, points), Math.Max(0, points)),
        _ => new ActionCost(0, 0)
    };

    /// <summary>
    /// What the cast takes from each named pool kind: the power's costs, and its generic points from
    /// <see cref="CastRequest.GenericPool"/> when they are paid with mana. Sources (<c>source:&lt;id&gt;</c>) included.
    /// The any-one-school mana (decision 51) comes from <see cref="AnySchoolOf"/>'s school - the one
    /// <paramref name="request"/> names, or the one of the character's pools that can pay it - merged into that
    /// school's cost, so it is paid the one way the named mana costs are.
    /// </summary>
    public static IReadOnlyDictionary<string, int> PoolSpends(CharacterEdit caster, PowerSettings power, CastRequest request)
    {
        var spends = new Dictionary<string, int>(StringComparer.Ordinal);
        var anySchool = AnySchoolOf(caster, AnySchoolPayment.For(power, request), request.AnySchool);
        foreach (var cost in power.PoolCosts.Where(c => c.Amount > 0))
        {
            var pool = anySchool != null && PowerPools.IsAnyMana(cost.Pool) ? PowerPools.Mana(anySchool) : cost.Pool;
            spends[pool] = spends.GetValueOrDefault(pool) + cost.Amount;
        }
        if (power.GenericCost > 0 && request.GenericPayment == GenericPayment.Mana && !string.IsNullOrEmpty(request.GenericPool))
            spends[request.GenericPool] = spends.GetValueOrDefault(request.GenericPool) + power.GenericCost;
        return spends;
    }

    /// <summary>The mana a power asks of any one school (decision 51, its <c>mana:any</c> costs): 0 without.</summary>
    public static int AnyManaAmount(PowerSettings power) => AnyManaAmount(power.PoolCosts);

    /// <summary>The mana a set of pool costs asks of any one school (decision 51): 0 without.</summary>
    public static int AnyManaAmount(IEnumerable<PowerPoolCost> costs) =>
        costs.Where(c => c.Amount > 0 && PowerPools.IsAnyMana(c.Pool)).Sum(c => c.Amount);

    /// <summary>The character's school pools that can pay the any-one-school mana now (decision 51): each holds
    /// what it would pay in total - its own named cost, the any-school points and the generic points when they come
    /// from its mana (<see cref="AnySchoolPayment.TotalFor"/>) - for the cast screen's choice.</summary>
    public static IReadOnlyList<PoolState> AnySchoolPools(CharacterEdit character, AnySchoolPayment payment) =>
        character.Pools.Where(p => p.SchoolId != null && p.Current >= payment.TotalFor(p.SchoolId)).ToList();

    /// <summary>
    /// The school a cast's (or a step's) any-one-school mana (decision 51) comes from: the one <paramref name="chosen"/>
    /// names, or - without one and exactly one of the character's school pools holding what it would pay in total -
    /// that one; null when the pools don't settle it (none can pay, or more than one can and none was named:
    /// <see cref="AnySchoolRefusal"/> says why). Null without any-school mana.
    /// </summary>
    public static string? AnySchoolOf(CharacterEdit character, AnySchoolPayment payment, string? chosen)
    {
        if (payment.AnyAmount <= 0)
            return null;
        if (!string.IsNullOrEmpty(chosen))
            return chosen;
        var pools = AnySchoolPools(character, payment);
        return pools.Count == 1 ? pools[0].SchoolId : null;
    }

    /// <summary>
    /// Why the any-one-school mana (decision 51) can't be settled as asked, or null: the amount is 0, or a school is
    /// named (it is paid as that school's own pool, checked with it); none of the character's school pools holds what
    /// it would pay in total; or more than one can and none was named, the message asking which.
    /// <paramref name="what"/> names the power or the action. Refused before anything is paid, as the other pool
    /// refusals are.
    /// </summary>
    public static string? AnySchoolRefusal(CharacterEdit character, string what, AnySchoolPayment payment, string? chosen)
    {
        if (payment.AnyAmount <= 0 || !string.IsNullOrEmpty(chosen))
            return null;
        var pools = AnySchoolPools(character, payment);
        return pools.Count switch
        {
            0 => $"{what} takes {payment.AnyAmount} mana of any one school: none of your pools holds {payment.AnyAmount}.",
            // Exactly one can pay: it is the one chosen without a naming (AnySchoolOf)
            1 => null,
            _ => $"{what} takes {payment.AnyAmount} mana of any one school: which school pays it? {JoinNames(pools.Select(p => p.Name))}"
        };
    }

    /// <summary>
    /// The fail penalty's rounds (decision 50, POWER_PRICING.md): 2 per point from a named pool (a school's mana, the
    /// any-one-school pool or a source) + 1 per generic point + 2 for an X (the power's cost is variable); -1 AS to
    /// everything for that many rounds.
    /// </summary>
    public static int FailPenaltyRounds(PowerSettings power) =>
        2 * power.PoolCosts.Where(c => c.Amount > 0).Sum(c => c.Amount) + Math.Max(0, power.GenericCost)
        + (power.VariableCost ? 2 : 0);

    /// <summary>A sustained power's drain each round (decision 9): minor 1 FAT, moderate 2 FAT, major 1 FAT + 1 VIT, epic 2 FAT + 2 VIT.</summary>
    public static (int Fatigue, int Vitality) SustainDrain(PowerSustainTier tier) => tier switch
    {
        PowerSustainTier.Moderate => (2, 0),
        PowerSustainTier.Major => (1, 1),
        PowerSustainTier.Epic => (2, 2),
        _ => (1, 0)
    };

    /// <summary>
    /// Why <paramref name="caster"/> can't cast <paramref name="power"/> as <paramref name="request"/> asks now, or null.
    /// </summary>
    /// <param name="targetIsCaster">Whether it is cast on the caster itself.</param>
    /// <param name="sourceRefusal">Why an amount can't be drawn from an outside source (its id, the amount), or null:
    /// the service asks the table's state as stored; a page the character's as loaded
    /// (<see cref="CharacterEdit.SourceSpendRefusal"/>).</param>
    /// <param name="sourceName">An outside source's display name by its id, where one is known (the sources the cast
    /// already loads), for the cut-off refusal to say it by name (review finding 4); null: the source by its id only.</param>
    public static string? Refusal(CharacterEdit caster, CastablePower power, CastRequest request, bool targetIsCaster,
        Func<string, int, string?>? sourceRefusal = null, Func<string, string?>? sourceName = null)
    {
        if (NotYet(power) is { } notYet)
            return notYet;
        if (caster.CannotActReason is { } cannotAct)
            return $"{cannotAct}: {caster.Name} can't cast {power.Name}.";
        // Suppressed on the character (stage 11): a power carrying a suppressed tag, or drawing on a source cut
        // off for it, can't be activated - nothing of the cast is paid
        if (PowerSuppression.Refusal(caster, power.Name, power.Power, sourceName) is { } suppressed)
            return suppressed;
        if (power.Power.Delivery.Kind == PowerDeliveryKind.Self && !targetIsCaster)
            return $"{power.Name} works only on its caster.";
        if (AttackRefusal(power, request, targetIsCaster) is { } attack)
            return attack;
        if (GenericPoolRefusal(power, request) is { } genericPool)
            return genericPool;
        if (PoweringRefusal(power, request) is { } powering)
            return powering;
        return PaymentRefusal(caster, power, request, sourceRefusal);
    }

    /// <summary>
    /// Why <paramref name="caster"/> can't cast <paramref name="power"/> as a reaction now (design/POWERS.md "Built (stage
    /// 5e)": as its defense, or to counter someone else's power), or null: an instant with a roll, cast as one action with
    /// no X, pump or Drive (nothing for them to buy), and paid as any cast.
    /// </summary>
    /// <param name="sourceRefusal">As for <see cref="Refusal"/>.</param>
    /// <param name="sourceName">As for <see cref="Refusal"/>.</param>
    public static string? ReactionRefusal(CharacterEdit caster, CastablePower power, CastRequest request,
        Func<string, int, string?>? sourceRefusal = null, Func<string, string?>? sourceName = null)
    {
        if (!PowerReactions.IsReaction(power.Power))
            return power.Power.Speed != PowerSpeed.Instant
                ? $"{power.Name} isn't an instant: only an instant can be cast as a reaction."
                : IsMultiTarget(power.Power) || IsPlace(power.Power)
                    ? $"{power.Name} reaches {(IsPlace(power.Power) ? "a place" : "many targets")}: a reaction is one defense or one counter."
                    : $"{power.Name} has no roll: a reaction is its roll.";
        if (caster.CannotActReason is { } cannotAct)
            return $"{cannotAct}: {caster.Name} can't cast {power.Name}.";
        // Suppressed on the character (stage 11), as a cast is: nothing of the reaction is paid
        if (PowerSuppression.Refusal(caster, power.Name, power.Power, sourceName) is { } suppressed)
            return suppressed;
        if (request.X != 0 || request.Pump != 0 || request.DriveVitality != 0 || request.FasterSteps != 0)
            return $"{power.Name} cast as a reaction takes no X, pump, Drive or faster casting.";
        if (power.TakesRounds > 0)
            return $"{power.Name} takes a full round or longer: a reaction is one action.";
        return PaymentRefusal(caster, power, request, sourceRefusal);
    }

    private static string? GenericPoolRefusal(CastablePower power, CastRequest request) =>
        power.Power.GenericCost > 0 && request.GenericPayment == GenericPayment.Mana
        && PowerPools.SchoolOf(request.GenericPool ?? "") == null
            ? $"Pick the mana pool {power.Name}'s generic points come from."
            : null;

    /// <summary>
    /// Whether <paramref name="request"/>'s boost is what its action's cost pays for: the action (1 AP + 1 FAT or 2 AP)
    /// plus 1 AP or 1 FAT for each point of boost, never a boost not paid for.
    /// </summary>
    public static bool BoostMatchesCost(CastRequest request)
    {
        if (request.Boost < 0)
            return false;
        var (ap, fat) = (request.Cost.AP, request.Cost.FAT);
        return ap >= 1 && fat >= 1 && ap - 1 + fat - 1 == request.Boost
            || ap >= 2 && ap - 2 + fat == request.Boost;
    }

    // Why the cast can't be paid as asked (its generic points' pool, its action options, its pools and sources, its AP
    // and FAT), or null: Refusal's and ReactionRefusal's common part
    private static string? PaymentRefusal(CharacterEdit caster, CastablePower power, CastRequest request,
        Func<string, int, string?>? sourceRefusal)
    {
        if (GenericPoolRefusal(power, request) is { } genericPool)
            return genericPool;
        if (!BoostMatchesCost(request))
            return "The cast's boost doesn't match what its action pays (1 AP + 1 FAT or 2 AP, then 1 AP or 1 FAT a point).";
        if (PowerOptions.Refusal(caster, power, request) is { } options)
            return options;
        if (AnySchoolRefusal(caster, power.Name, AnySchoolPayment.For(power.Power, request), request.AnySchool) is { } anySchool)
            return anySchool;

        foreach (var (pool, amount) in PoolSpends(caster, power.Power, request))
        {
            if (PowerPools.SourceOf(pool) is { } sourceId)
            {
                var refusal = sourceRefusal != null
                    ? sourceRefusal(sourceId, amount)
                    : caster.SourceSpendRefusal(sourceId, sourceId, amount);
                if (refusal != null)
                    return refusal;
            }
            else if (caster.PoolSpendRefusal(pool, amount) is { } poolRefusal)
                return poolRefusal;
        }

        var rounds = PowerOptions.RoundsWith(power, request.FasterSteps);
        if (rounds > 0
            && FullRoundActions.Refusal(caster, CombatService.LongActionWhat(power.Name, rounds)) is { } fullRound)
            return fullRound;
        var total = TotalCost(power.Power, request);
        if (!caster.ActionPoints.CanPay(total))
            return CombatService.CannotPay(caster, total);
        return null;
    }

    /// <summary>
    /// What a point of power buys for <paramref name="power"/> on this path now (decision 54 and Rocky 2026-12-14): of
    /// its <see cref="PowerPump.Buys"/>, healing for a power that heals at once, duration for an effect that isn't
    /// sustained, range for a power cast on someone else, damage for an attack with SV damage (stage 5a).
    /// </summary>
    public static PowerPumpBuys BuysNow(PowerSettings power)
    {
        var now = PowerPumpBuys.None;
        // Damage: an attack's, and a place's trigger's (stage 7: its fixed SV)
        if ((IsAttack(power) || IsPlace(power)) && !string.IsNullOrWhiteSpace(power.Outcome.DamageType))
            now |= PowerPumpBuys.Damage;
        if (power.Outcome.Healing == PowerHealing.AtOnceBySV)
            now |= PowerPumpBuys.Healing;
        // Duration: an effect put on by the cast; a place's trigger puts its effect on for the template's own time
        if (power.Outcome.EffectTemplateId != null && power.Lasting.Kind != PowerLastingKind.Sustained && !IsPlace(power))
            now |= PowerPumpBuys.Duration;
        // Range: one target's, a circle's middle (an area's or a place's), a chain's first target (stage 6); not a cone's or
        // line's length
        if (power.Delivery.Kind is PowerDeliveryKind.Other or PowerDeliveryKind.Attack or PowerDeliveryKind.Chain
            || power.Delivery.Kind is PowerDeliveryKind.Area or PowerDeliveryKind.Place
                && power.Delivery.AreaShape == PowerAreaShape.Circle)
            now |= PowerPumpBuys.Range;
        return power.Pump.Buys & now;
    }

    /// <summary>What pumped FAT buys now: <see cref="BuysNow"/> without range (the cast has already reached).</summary>
    public static PowerPumpBuys PumpBuysNow(PowerSettings power) => BuysNow(power) & ~PowerPumpBuys.Range;

    /// <summary>Why the request's X, pump or Drive can't be, or null (decisions 32, 40, 53 and 74).</summary>
    public static string? PoweringRefusal(CastablePower power, CastRequest request)
    {
        var settings = power.Power;
        if (request.X < 0 || request.Pump < 0 || request.DriveVitality < 0 || request.MaxDrives < 0)
            return "Power, Drive and the number of Drives can't be below 0.";
        if (request.X > 0)
        {
            if (!settings.VariableCost)
                return $"{power.Name} has no X in its cost.";
            if (BuysNow(settings) == PowerPumpBuys.None)
                return $"What X buys for {power.Name} ({DescribeBuys(settings.Pump.Buys)}) comes in a later stage.";
            if (PowerPaying.PoolRefusal(request.XPool) is { } xPool)
                return xPool;
        }
        if (request.Pump > 0)
        {
            if (!settings.Pump.Fatigue)
                return $"{power.Name} can't be pumped.";
            if (PumpBuysNow(settings) == PowerPumpBuys.None)
                return $"What pumping buys for {power.Name} ({DescribeBuys(settings.Pump.Buys)}) comes in a later stage.";
            if (PowerPaying.PoolRefusal(request.PumpPool) is { } pumpPool)
                return pumpPool;
        }
        return null;
    }

    /// <summary>
    /// The FAT and VIT a power that heals at once gives at <paramref name="sv"/>: RVe when it reads RVe (stage 5d), else the
    /// healing table; plus <paramref name="extra"/> (power poured in that buys healing). 0 for none.
    /// </summary>
    public static int HealingAtOnce(PowerSettings power, int sv, int extra = 0)
    {
        var amount = PowerScales.HealsByScale(power.Outcome.Scale)
            ? Math.Max(0, Reference.ResultValues.GetResult(sv).RVe)
            : HealingTable.Amount(sv);
        return amount + Math.Max(0, extra);
    }

    /// <summary>The power's reach with <paramref name="x"/> points of X (range buys +1 a point, decision 40).</summary>
    public static int RangeWith(PowerSettings power, int x) =>
        BuysNow(power).HasFlag(PowerPumpBuys.Range) && x > 0
            ? Math.Min(GameRules.MaxPowerRangeValue, power.Delivery.Range + x)
            : power.Delivery.Range;

    /// <summary>What a point of power buys, in words: "duration, healing".</summary>
    public static string DescribeBuys(PowerPumpBuys buys) =>
        buys == PowerPumpBuys.None
            ? "nothing"
            : string.Join(", ", Enum.GetValues<PowerPumpBuys>().Where(b => b != PowerPumpBuys.None && buys.HasFlag(b))
                .Select(b => b.ToString().ToLowerInvariant()));

    /// <summary>The AP and FAT the cast takes in all: the action (with its boost) and the generic points.</summary>
    public static ActionCost TotalCost(PowerSettings power, CastRequest request)
    {
        var generic = GenericCost(request.GenericPayment, power.GenericCost);
        return new ActionCost(request.Cost.AP + generic.AP, request.Cost.FAT + generic.FAT);
    }

    /// <summary>
    /// Why the battle map refuses casting <paramref name="power"/> on <paramref name="targetName"/>, or null when it
    /// doesn't or doesn't know (no map, a token missing, the caster itself): the target must be seen, with a line of
    /// sight, and within the power's range value (range 0, touch: within reach, as a medical action).
    /// </summary>
    /// <param name="x">The X paid: range buys +1 range value a point (<see cref="RangeWith"/>).</param>
    public static string? MapRefusal(MapTargetFacts facts, CastablePower power, string targetName, int x = 0) =>
        MapRefusal(facts, power.Power, power.Name, targetName, x);

    /// <inheritdoc cref="MapRefusal(MapTargetFacts, CastablePower, string, int)"/>
    public static string? MapRefusal(MapTargetFacts facts, PowerSettings power, string powerName, string targetName, int x = 0)
    {
        if (!facts.Known)
            return null;
        if (!facts.CanSee)
            return $"You can't see {targetName}.";
        if (!facts.HasLineOfSight)
            return $"{targetName} can't be reached from here: the map shows no line of sight.";
        var meters = facts.Meters.ToString("0.#", CultureInfo.InvariantCulture);
        var range = RangeWith(power, x);
        if (range <= 0)
            return facts.InReach(GameRules.MeleeReach)
                ? null
                : $"{targetName} is out of reach: {meters} m away; {powerName} works by touch ({MeleeReach.Describe(GameRules.MeleeReach)}).";
        return facts.RangeValue > range
            ? $"{targetName} is out of range: {meters} m away (Range {facts.RangeValue}); {powerName} reaches Range {range}."
            : null;
    }

    /// <summary>The cost in words, for the cast screen: "2 fire mana + 1 generic", the any-one-school mana
    /// (decision 51) as "2 any one school".</summary>
    public static string DescribeCost(CharacterEdit character, PowerSettings power)
    {
        var parts = power.PoolCosts.Where(c => c.Amount > 0)
            .Select(c => PowerPools.IsAnyMana(c.Pool)
                ? $"{c.Amount} any one school"
                : $"{c.Amount} {character.Pool(c.Pool)?.Name ?? PowerPools.Describe(c.Pool)}")
            .ToList();
        if (power.GenericCost > 0)
            parts.Add($"{power.GenericCost} generic");
        if (power.VariableCost)
            parts.Add("X");
        return parts.Count == 0 ? "no points" : string.Join(" + ", parts);
    }

    /// <summary>What the cast's roll is against, in words: "TV 8", "no roll", or "against the target's
    /// defense"/"against the target's resistance" - a check against the target's defense or resistance
    /// (stage 5a, 5b) has no fixed TV of its own (task C finding 7).</summary>
    public static string DescribeCheck(PowerSettings power) => power.Check.Kind switch
    {
        PowerCheckKind.None => "no roll",
        PowerCheckKind.TargetDefense => "against the target's defense",
        PowerCheckKind.TargetResistance => "against the target's resistance",
        _ => $"TV {power.Check.TV}"
    };

    /// <summary>Whom it reaches, in words: "self", "touch", "Range 3", an area's shape, a chain's jumps.</summary>
    public static string DescribeReach(PowerSettings power)
    {
        var reach = power.Delivery.Kind switch
        {
            PowerDeliveryKind.Self => "self",
            PowerDeliveryKind.Other when power.Delivery.Range <= 0 => "touch",
            PowerDeliveryKind.Other => $"Range {power.Delivery.Range}",
            PowerDeliveryKind.Attack when power.Delivery.Range <= 0 => "an attack by touch",
            PowerDeliveryKind.Attack => $"an attack at Range {power.Delivery.Range}",
            PowerDeliveryKind.Area => DescribeArea(power),
            PowerDeliveryKind.Chain => DescribeChain(power),
            _ => power.Delivery.Kind.ToString()
        };
        return power.VariableCost && BuysNow(power).HasFlag(PowerPumpBuys.Range) ? $"{reach}, +1 range per X" : reach;
    }

    /// <summary>An area in words: "an area 8 m across at Range 3", "a cone 12 m long", "a line 12 m long".</summary>
    private static string DescribeArea(PowerSettings power)
    {
        var size = power.Delivery.AreaMeters ?? 0;
        var length = size.ToString("0.#", CultureInfo.InvariantCulture);
        return power.Delivery.AreaShape switch
        {
            PowerAreaShape.Cone => $"a cone {length} m long",
            PowerAreaShape.Line => $"a line {length} m long",
            _ => power.Delivery.Range <= 0
                ? $"an area {(size * 2).ToString("0.#", CultureInfo.InvariantCulture)} m across within reach"
                : $"an area {(size * 2).ToString("0.#", CultureInfo.InvariantCulture)} m across at Range {power.Delivery.Range}"
        };
    }

    /// <summary>A chain in words: "a chain of up to 4 targets, 10 m a jump, the first at Range 3".</summary>
    private static string DescribeChain(PowerSettings power)
    {
        var targets = 1 + power.Delivery.ChainJumps;
        var meters = (power.Delivery.ChainMeters ?? 0).ToString("0.#", CultureInfo.InvariantCulture);
        return power.Delivery.Range <= 0
            ? $"a chain of up to {targets} targets, {meters} m a jump, the first by touch"
            : $"a chain of up to {targets} targets, {meters} m a jump, the first at Range {power.Delivery.Range}";
    }

    internal static string Signed(int value) => value >= 0 ? $"+{value}" : value.ToString(CultureInfo.InvariantCulture);
}
