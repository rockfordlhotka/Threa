using System.Collections.Generic;

namespace Threa.Dal.Dto;

/// <summary>
/// What a power is and does (design/POWERS.md "A power's settings"): kept on a skill definition (spells; later
/// psionic powers and prayers) and, once item powers move onto the activation path, on an item effect
/// definition. Nothing here may assume a power is magical, spends a pool, comes from a school or is a skill
/// (decision 1). How long it takes is the owner's own <c>Takes</c> setting (a phase, a full round, n rounds).
/// </summary>
public class PowerSettings
{
    /// <summary>What it takes from pools, each by pool kind (mana of a school: <c>"mana:fire"</c>).</summary>
    public List<PowerPoolCost> PoolCosts { get; set; } = [];

    /// <summary>
    /// Generic mana: each point paid with any school's mana, or 2 AP, or 1 AP + 1 FAT (decision 31).
    /// </summary>
    public int GenericCost { get; set; }

    /// <summary>
    /// Whether the cost has a variable X (decision 40): power the caster chooses and pays before the roll, in colorless
    /// mana (any school's) or FAT, never AP (decision 53), spent whatever the roll. What it buys is <see cref="PowerPump.Buys"/>.
    /// </summary>
    public bool VariableCost { get; set; }

    /// <summary>Instant (takes a phase; can be a reaction) or sorcery (your own action only).</summary>
    public PowerSpeed Speed { get; set; } = PowerSpeed.Sorcery;

    /// <summary>The full casting's extras; each can be skipped for +1 TV (decision 36).</summary>
    public PowerRequirements Requirements { get; set; } = new();

    /// <summary>What its roll is against, if anything.</summary>
    public PowerCheck Check { get; set; } = new();

    /// <summary>Whom or where it reaches.</summary>
    public PowerDelivery Delivery { get; set; } = new();

    /// <summary>What it does when it succeeds.</summary>
    public PowerOutcome Outcome { get; set; } = new();

    /// <summary>Straight FAT pumped after a success, and what it buys.</summary>
    public PowerPump Pump { get; set; } = new();

    /// <summary>
    /// A ritual (design/POWERS.md decisions 59-60): the power's timing is an extended action - its power is gathered
    /// over the steps, and its TV is priced as any casting but isn't capped (decisions 52, 59). Null: not a ritual.
    /// The power's own fields keep their meaning: its check's <see cref="PowerCheck.TV"/> is the ritual's TV (the
    /// outcome is running AV - TV), its named pool costs are each step's costs, paid by whoever takes the step, and
    /// its <see cref="PowerRequirements.Components"/> are each step's components. Its generic cost and X are not used
    /// by a ritual.
    /// </summary>
    public PowerRitual? Ritual { get; set; }

    /// <summary>How long what it does lasts.</summary>
    public PowerLasting Lasting { get; set; } = new();

    /// <summary>What kind of power it is (<c>magical</c>, <c>psionic</c>, <c>divine</c>, <c>powered</c>): what can suppress it.</summary>
    public List<string> Tags { get; set; } = [];

    /// <summary>
    /// An item's switchable power only (decision 18): what switches it on by itself besides its wearer's hand (hurt, low
    /// health, combat starting). Free when it does, but its pool costs are paid.
    /// </summary>
    public PowerTriggers Triggers { get; set; } = PowerTriggers.None;

    /// <summary>For <see cref="PowerTriggers.LowHealth"/>: FAT or VIT falling to this or below switches it on (default 3).</summary>
    public int LowHealthAt { get; set; } = 3;
}

/// <summary>What switches an item's power on by itself (decision 18).</summary>
[System.Flags]
public enum PowerTriggers
{
    None = 0,

    /// <summary>Its wearer took FAT or VIT damage this round (checked at the end of the round, once it lands).</summary>
    Hurt = 1,

    /// <summary>Its wearer's FAT or VIT fell to <see cref="PowerSettings.LowHealthAt"/> or below this round.</summary>
    LowHealth = 2,

    /// <summary>Combat started at its wearer's table.</summary>
    CombatStarts = 4
}

/// <summary>Points taken from one pool kind.</summary>
public class PowerPoolCost
{
    /// <summary>The pool kind: <c>"mana:&lt;school id&gt;"</c> for a school's mana.</summary>
    public string Pool { get; set; } = string.Empty;

    public int Amount { get; set; }
}

/// <summary>When a power can be activated.</summary>
public enum PowerSpeed
{
    /// <summary>Your own action only (a normal spell, n rounds unless cast faster).</summary>
    Sorcery = 0,

    /// <summary>Takes a phase; can be cast in any phase you act in and as a reaction (a defense, a counter).</summary>
    Instant = 1
}

/// <summary>The full casting's extras besides its time.</summary>
public class PowerRequirements
{
    public bool Gestures { get; set; }

    public bool Vocals { get; set; }

    /// <summary>Items used up by the casting.</summary>
    public List<PowerComponent> Components { get; set; } = [];
}

/// <summary>An item a casting uses up.</summary>
public class PowerComponent
{
    /// <summary>The item template the component is.</summary>
    public int ItemTemplateId { get; set; }

    public int Quantity { get; set; } = 1;
}

/// <summary>What a power's roll is against.</summary>
public enum PowerCheckKind
{
    /// <summary>No roll: it just works (an item's power).</summary>
    None = 0,

    /// <summary>A skill roll against a fixed TV (yourself, an ally, an object).</summary>
    FixedTV = 1,

    /// <summary>Against an unwilling target's defense, as an attack is.</summary>
    TargetDefense = 2,

    /// <summary>Against an unwilling target's resistance roll.</summary>
    TargetResistance = 3
}

public class PowerCheck
{
    public PowerCheckKind Kind { get; set; } = PowerCheckKind.FixedTV;

    /// <summary>The TV of a fixed-TV check (default GameRules.StandardTV, 8; Threa.Dal can't reach GameRules).</summary>
    public int TV { get; set; } = 8;

    /// <summary>The attribute (e.g. <c>WIL</c>) or skill a target resists with.</summary>
    public string? ResistWith { get; set; }

    /// <summary>
    /// An item's power only (design/POWERS.md stage 5e): the wielder's skill (a name or id) its fixed-TV check is rolled
    /// with, or null: an item power without one has no roll. A cast always rolls its own skill.
    /// </summary>
    public string? Skill { get; set; }
}

/// <summary>Whom or where a power reaches.</summary>
public enum PowerDeliveryKind
{
    Self = 0,

    /// <summary>Someone else, by touch or at range.</summary>
    Other = 1,

    /// <summary>An attack, through the targeted exchange.</summary>
    Attack = 2,

    /// <summary>Everyone in an area.</summary>
    Area = 3,

    /// <summary>A place (a scene region).</summary>
    Place = 4,

    /// <summary>Several targets in turn: the caster picks them in order, each next one within ChainMeters of the one before (design/POWERS.md stage 6).</summary>
    Chain = 5
}

public class PowerDelivery
{
    public PowerDeliveryKind Kind { get; set; } = PowerDeliveryKind.Self;

    /// <summary>A range value as a weapon's (0: touch).</summary>
    public int Range { get; set; }

    /// <summary>The area's or place's size in meters: a circle's radius, a cone's or line's length.</summary>
    public double? AreaMeters { get; set; }

    /// <summary>An area's shape (design/POWERS.md stage 6).</summary>
    public PowerAreaShape AreaShape { get; set; } = PowerAreaShape.Circle;

    /// <summary>A chain: how many more targets after the first.</summary>
    public int ChainJumps { get; set; }

    /// <summary>A chain: the longest jump, meters, from one target to the next.</summary>
    public double? ChainMeters { get; set; }

    /// <summary>A place: when it acts on someone in it (design/POWERS.md stage 7).</summary>
    public PowerPlaceWhen PlaceWhen { get; set; }

    /// <summary>A place: how long a place with a duration lasts, in game seconds.</summary>
    public int? PlaceSeconds { get; set; }

    /// <summary>A place: the terrain it makes difficult (a web, a bog).</summary>
    public MapTerrain PlaceTerrain { get; set; }

    /// <summary>A place: whether it is magical darkness.</summary>
    public bool PlaceDarkness { get; set; }
}

/// <summary>The shape an area takes (design/POWERS.md stage 6).</summary>
public enum PowerAreaShape
{
    /// <summary>A circle of the area's radius, its middle placed within the power's range.</summary>
    Circle = 0,

    /// <summary>A 60° cone from the caster, the area's size its length.</summary>
    Cone = 1,

    /// <summary>A line 1 m wide from the caster, the area's size its length.</summary>
    Line = 2
}

/// <summary>When a power on a place acts on someone in it (design/POWERS.md stage 7).</summary>
public enum PowerPlaceWhen
{
    /// <summary>As they come in, and as a round ends with them inside.</summary>
    EntersOrEndsRound = 0,

    /// <summary>As they come in.</summary>
    Enters = 1,

    /// <summary>As a round ends with them inside.</summary>
    EndsRoundInside = 2
}

/// <summary>How a healing power heals.</summary>
public enum PowerHealing
{
    None = 0,

    /// <summary>At once, by the SV.</summary>
    AtOnceBySV = 1,

    /// <summary>Like medical treatment: heals when a concentration completes.</summary>
    LikeMedical = 2
}

public class PowerOutcome
{
    /// <summary>The effect template put on the target, if any.</summary>
    public int? EffectTemplateId { get; set; }

    /// <summary>The damage type of SV damage (a <c>DamageType</c> name), if it does damage.</summary>
    public string? DamageType { get; set; }

    /// <summary>
    /// The power's own base damage, free like a weapon's (decision 61): added to the hit's SV (with the power poured in,
    /// decision 54) before armor, as a weapon's SV modifier is. Only with <see cref="DamageType"/>.
    /// </summary>
    public int BaseDamage { get; set; }

    /// <summary>
    /// Not used: the skill check tables were never read for a power. Its outcome reads an RV scale instead
    /// (<see cref="Scale"/>, stage 5d); a stored value is ignored.
    /// </summary>
    public ResultTableType? ResultTable { get; set; }

    /// <summary>
    /// The RV scale its outcome reads from the SV (design/POWERS.md stage 5d, decisions 42 and 45): RVs damage, an RVe or
    /// RVx duration or RVe healing, or a value reported for the GM to apply.
    /// </summary>
    public PowerScale Scale { get; set; } = PowerScale.None;

    public PowerHealing Healing { get; set; } = PowerHealing.None;

    /// <summary>
    /// Whether what it does can be seen (Rocky, 2026-12-16: fire, fog, darkness; not silence): only a visible power's
    /// place is drawn on players' maps and its area's or chain's map effects played for them
    /// (<c>GameMechanics.Powers.PowerCasting.IsVisible</c>; a place of darkness always is). Visible by default, and for
    /// powers stored before it was kept: the GM turns it off for a silence.
    /// </summary>
    public bool Visible { get; set; } = true;

    /// <summary>
    /// Dispel (design/POWERS.md "Built (stage 11)"): the tags of the effects this power removes from its targets
    /// when it lands (Self/Other, an attack's hit, an area's or chain's targets, an accepted offer's): every effect
    /// on the target carrying any of the tags goes, suppressed or not, and each removal ends what it is linked to
    /// as removing it by hand does (<c>GameMechanics.Powers.PowerDispel</c>). The power may also put on an effect
    /// template as usual. Effects with no tags stay, and a place is not ended by a dispel (the GM ends it), nor is
    /// an enchantment removed from an item. Empty: the power dispels nothing.
    /// </summary>
    public List<string> DispelTags { get; set; } = [];
}

/// <summary>
/// The RV scales of Rocky's "RV values" chart a power's outcome reads (design/POWERS.md stage 5d; the numbers are
/// <c>GameMechanics.Reference.ResultValues</c>).
/// </summary>
public enum PowerScale
{
    /// <summary>None: damage is the hit's SV (like a weapon), healing the healing table, durations the template's.</summary>
    None = 0,

    /// <summary>The rating in words (Fair, Good, Great, Superb...), reported.</summary>
    RVr = 1,

    /// <summary>An SV adjustment: an attack's damage SV is RVs + its base damage.</summary>
    RVs = 2,

    /// <summary>An armor or shield value (an AV bonus), reported.</summary>
    RVa = 3,

    /// <summary>An amount or a count: a timed effect lasts its template's duration times RVe; healing at once heals RVe.</summary>
    RVe = 4,

    /// <summary>Exponential (1, 2, 4, 8...): sizes and quantities; a timed effect lasts its template's duration times RVx.</summary>
    RVx = 5
}

/// <summary>What power (X before the roll, pumped FAT after a success) buys, a point at a time.</summary>
[System.Flags]
public enum PowerPumpBuys
{
    None = 0,

    /// <summary>+1 damage against one target, ½ for an area (decision 54).</summary>
    Damage = 1,

    /// <summary>+1 of the effect's duration unit (rounds, minutes...).</summary>
    Duration = 2,

    /// <summary>+1 range value (X only: the cast must reach before it is rolled).</summary>
    Range = 4,

    /// <summary>+1 FAT and VIT healing.</summary>
    Healing = 8
}

public class PowerPump
{
    /// <summary>Whether straight FAT can be pumped after a success (with Drive rolls turning VIT into FAT).</summary>
    public bool Fatigue { get; set; }

    /// <summary>What a point of power buys: pumped FAT and the cost's X (<see cref="PowerSettings.VariableCost"/>).</summary>
    public PowerPumpBuys Buys { get; set; } = PowerPumpBuys.None;

    /// <summary>How much each pumped FAT buys, in the GM's words.</summary>
    public string? Description { get; set; }
}

/// <summary>
/// A ritual's settings (design/POWERS.md decisions 59-60): a ritual is a power whose timing is an extended action;
/// its steps roll against the step TV, and the outcome is the running AV against the ritual's TV (the power's own
/// check TV). The numbers are the extended action's step settings; <see cref="PowerRitual"/> null on
/// <see cref="PowerSettings.Ritual"/>: the power is not a ritual.
/// </summary>
public class PowerRitual
{
    /// <summary>The TV a step is rolled against (default the standard TV 8, decision 60).</summary>
    public int StepTV { get; set; } = 8;

    /// <summary>How much the step TV rises after each step taken (0: it doesn't; decision 60).</summary>
    public int StepTVRise { get; set; }

    /// <summary>How long one step takes in game seconds (default 60, a minute).</summary>
    public int StepSeconds { get; set; } = 60;

    /// <summary>How much risk a failed step adds (default 1; decision 27's track).</summary>
    public int RiskPerFailure { get; set; } = 1;

    /// <summary>How much risk each multiple of the power held adds (decisions 27 and 60): every time the power
    /// the risk reads passes another multiple of it, the risk rises by 1 (outside-source power counted twice).
    /// 0: the power adds no risk. Default 5; a setting stored before this field reads 5 (a property initializer
    /// with System.Text.Json).</summary>
    public int PowerPerRisk { get; set; } = 5;
}

/// <summary>How long what a power does lasts.</summary>
public enum PowerLastingKind
{
    Instant = 0,

    /// <summary>For its effect's duration.</summary>
    Duration = 1,

    /// <summary>While the caster's concentration holds, draining each round.</summary>
    Sustained = 2,

    /// <summary>Switched on until switched off (an item's).</summary>
    Toggle = 3
}

/// <summary>A sustained power's drain per round (the concentration doc's tiers).</summary>
public enum PowerSustainTier
{
    /// <summary>1 FAT a round.</summary>
    Minor = 0,

    /// <summary>2 FAT a round.</summary>
    Moderate = 1,

    /// <summary>1 FAT + 1 VIT a round.</summary>
    Major = 2,

    /// <summary>2 FAT + 2 VIT a round.</summary>
    Epic = 3
}

public class PowerLasting
{
    public PowerLastingKind Kind { get; set; } = PowerLastingKind.Instant;

    public PowerSustainTier SustainTier { get; set; } = PowerSustainTier.Minor;

    /// <summary>
    /// An item's switchable power: the pool it drains while on (<c>"item:battery"</c>), or null for none. It drains
    /// <see cref="DrainAmount"/> every <see cref="DrainSeconds"/> of game time and switches off when the pool can't pay.
    /// </summary>
    public string? DrainPool { get; set; }

    public int DrainAmount { get; set; }

    public int DrainSeconds { get; set; }
}
