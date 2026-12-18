using System;
using System.Collections.Generic;

namespace Threa.Dal.Dto;

/// <summary>What kind of extended action it is (design/POWERS.md decision 25).</summary>
public enum ExtendedActionKind
{
    /// <summary>A ritual: a power whose timing is an extended action (decisions 59-60). Its steps can pour in power.</summary>
    Ritual,

    /// <summary>Hacking a system (the hack example in design/POWERS.md "Extended actions").</summary>
    Hack,

    /// <summary>A crafting project, enchanting, an implant installation.</summary>
    Craft,

    /// <summary>Any other long undertaking.</summary>
    Other
}

/// <summary>How an extended action stands.</summary>
public enum ExtendedActionStatus
{
    /// <summary>Running: participants take steps.</summary>
    Running,

    /// <summary>Completed: the GM completed it; the outcome is SV = running AV - the action's TV (decision 26).</summary>
    Completed,

    /// <summary>Ruined: a broken concentration (decision 28) or the GM ruined it.</summary>
    Ruined,

    /// <summary>Abandoned by the GM: nothing else happens.</summary>
    Abandoned
}

/// <summary>
/// An extended action at a game table (design/POWERS.md "Extended actions: rituals, hacking and other long
/// undertakings", decision 25): rituals, hacking, crafting projects and other long undertakings. Participants
/// (characters at the table) take steps, each a roll of a skill against the step TV whose SV (good or bad) adds
/// to the action's running AV; the outcome is SV = running AV - the action's TV (decision 26). Kept as one JSON
/// row per action (migration 31); the rules are GameMechanics' <c>ExtendedActions</c>/<c>ExtendedActionService</c>.
/// </summary>
public class ExtendedAction
{
    public int Id { get; set; }

    /// <summary>The table it lives at.</summary>
    public Guid TableId { get; set; }

    public string Name { get; set; } = string.Empty;

    public ExtendedActionKind Kind { get; set; }

    public ExtendedActionStatus Status { get; set; } = ExtendedActionStatus.Running;

    /// <summary>The skills its steps may roll (names); a participant picks one of them for each step. Empty: any skill the participant has.</summary>
    public List<string> Skills { get; set; } = [];

    /// <summary>The TV a step is rolled against (default the standard TV 8, GameRules.StandardTV), rising by
    /// <see cref="StepTVRise"/> after each step taken (opposition, decision 26).</summary>
    public int StepTV { get; set; } = 8;

    /// <summary>How much the step TV rises after each step taken (0: it doesn't).</summary>
    public int StepTVRise { get; set; }

    /// <summary>The action's TV: the outcome is SV = running AV - this (decision 26) (default the standard TV 8).</summary>
    public int TV { get; set; } = 8;

    /// <summary>How long one step takes in game seconds (default 60, a minute).</summary>
    public int StepSeconds { get; set; } = 60;

    /// <summary>The pool costs of each step (e.g. 1 of <c>"mana:fire"</c>), paid by whoever takes the step from their own pool.</summary>
    public List<PowerPoolCost> StepCosts { get; set; } = [];

    /// <summary>The components each step uses up, from the stepping character's items (decision 30).</summary>
    public List<PowerComponent> StepComponents { get; set; } = [];

    /// <summary>How much risk a failed step adds (default 1). What the risk does as it rises is the GM's call (decision 27).</summary>
    public int RiskPerFailure { get; set; } = 1;

    /// <summary>How much risk each multiple of the power held adds (decisions 27 and 60): every time the power
    /// the risk reads (<see cref="SourcePowerHeld"/> counted twice with <see cref="PowerHeld"/>) passes another
    /// multiple of <see cref="PowerPerRisk"/>, the risk rises by 1. 0: the power adds no risk. Default 5; a row
    /// stored before this setting reads 5 (a property initializer with System.Text.Json).</summary>
    public int PowerPerRisk { get; set; } = 5;

    /// <summary>The risk track: what failed steps have added (decision 27's track, the GM's to decide on).</summary>
    public int Risk { get; set; }

    /// <summary>Whether the action's TV is hidden from players (the players' view leaves it out).</summary>
    public bool HideTV { get; set; }

    /// <summary>Whether a broken concentration ruins the action (decision 28; true for a ritual by default).</summary>
    public bool RuinedByBreak { get; set; }

    /// <summary>The running AV: each step's SV, good or bad, adds to it (decision 26).</summary>
    public int RunningAV { get; set; }

    /// <summary>The power held: what ritual steps have poured in (decision 59; no cap). Power from outside
    /// sources counts toward it like any other (and once more toward the risk, <see cref="PowerPerRisk"/>).</summary>
    public int PowerHeld { get; set; }

    /// <summary>How much of the power held came from outside sources (power drawn on them by the steps):
    /// counted twice toward the risk - once in <see cref="PowerHeld"/>, once more here (decisions 27 and 60).</summary>
    public int SourcePowerHeld { get; set; }

    /// <summary>The power skill a ritual was begun from (design/POWERS.md "Built (stage 8b)"), or null: a ritual
    /// the GM set up (stage 8a), whose outcome is reported for the GM to apply.</summary>
    public string? PowerSkillId { get; set; }

    /// <summary>The ritual's leader: who began it (the caster) and may complete it, or null (a GM's ritual).</summary>
    public int? LeaderId { get; set; }

    /// <summary>Whom the ritual is for: the caster for a Self ritual, the chosen character for an Other one
    /// (stage 8b), or null.</summary>
    public int? TargetId { get; set; }

    /// <summary>The target's name when the ritual was begun, for the screens.</summary>
    public string? TargetName { get; set; }

    /// <summary>Who takes part, in joining order.</summary>
    public List<ExtendedActionParticipant> Participants { get; set; } = [];

    /// <summary>The steps taken, in order.</summary>
    public List<ExtendedActionStep> Steps { get; set; } = [];

    /// <summary>Whose next step the GM has called for (decision 29); cleared when that character steps.</summary>
    public int? CalledCharacterId { get; set; }

    /// <summary>How many times the GM has called for a step (decision 29): each new call raises it, so a key
    /// built from it changes only when the GM makes a new call - not when a step is taken or another
    /// participant steps (the NPC agent's turn watcher keys the CalledStep need on it, NpcTurnWatcher). A row
    /// stored before it reads 0 (System.Text.Json leaves a missing property at its default); no migration: the row is JSON.</summary>
    public int CallCount { get; set; }

    /// <summary>The table's game time when the action was set up.</summary>
    public long StartedAtSeconds { get; set; }

    /// <summary>The table's game time when it ended (ruined, completed or abandoned), if it has.</summary>
    public long? EndedAtSeconds { get; set; }

    /// <summary>The outcome's SV (running AV - the action's TV), set when it completes.</summary>
    public int? OutcomeSV { get; set; }

    /// <summary>The GM's note on the outcome, for the record.</summary>
    public string? EndNote { get; set; }

    /// <summary>What an enchanting action binds (design/POWERS.md "Built (stage 9)"): the item the power
    /// goes into, the feed, the recharge and the use override. Set: the action binds on completing instead
    /// of delivering a power's outcome (stage 8b's ritual does).</summary>
    public ExtendedActionEnchanting? Enchanting { get; set; }

    /// <summary>The gem move the action is (design/POWERS.md decision 24, "Built (stage 9)"): an enchanted
    /// gem moving to another host or out of its socket, risking the enchantment.</summary>
    public ExtendedActionGemMove? GemMove { get; set; }
}

/// <summary>
/// What an enchanting extended action binds (design/POWERS.md decision 24, "Built (stage 9)"): a power
/// (by its skill) into one of the enchanter's items, with its charges or an outside source.
/// </summary>
public class ExtendedActionEnchanting
{
    /// <summary>The item the power is bound into.</summary>
    public Guid ItemId { get; set; }

    /// <summary>The item's name when the enchanting was begun, for the lines.</summary>
    public string ItemName { get; set; } = string.Empty;

    /// <summary>The power's skill (its id).</summary>
    public string SkillId { get; set; } = string.Empty;

    /// <summary>The outside source the enchantment draws on, or null: it holds charges.</summary>
    public string? SourceId { get; set; }

    /// <summary>How a charged enchantment's charges come back (never by default).</summary>
    public ItemPoolRecharge Recharge { get; set; }

    /// <summary>How much comes back each <see cref="RechargeSeconds"/> (over time).</summary>
    public int RechargeAmount { get; set; }

    /// <summary>Every how many game seconds (over time).</summary>
    public int RechargeSeconds { get; set; }

    /// <summary>The source a charged enchantment's charges recharge from, or null.</summary>
    public string? RechargeSource { get; set; }

    /// <summary>The requested use override (null: the power's lasting decides).</summary>
    public EnchantUse? Use { get; set; }
}

/// <summary>
/// The gem move an extended action is (design/POWERS.md decision 24, "Built (stage 9)"): every socket
/// change of an enchanted item - setting it into a socket, taking it out, or moving it from one host to
/// another - is the process, and it risks the enchantment.
/// </summary>
public class ExtendedActionGemMove
{
    /// <summary>The enchanted gem (the socketed item) being moved.</summary>
    public Guid GemId { get; set; }

    /// <summary>The gem's name when the move was begun, for the lines.</summary>
    public string GemName { get; set; } = string.Empty;

    /// <summary>The socket the gem is in when the move is begun, or null: it isn't in one.</summary>
    public Guid? FromHostId { get; set; }

    /// <summary>The socket's name when the move was begun, for the lines.</summary>
    public string? FromHostName { get; set; }

    /// <summary>The host the gem moves to, or null: out into the inventory.</summary>
    public Guid? ToHostId { get; set; }

    /// <summary>The host's name when the move was begun, for the lines.</summary>
    public string? ToHostName { get; set; }
}

/// <summary>
/// A character taking part in an extended action. The character holds the action's concentration
/// (GameMechanics' <c>ExtendedActions</c> concentration type); a break of it is a break of the action (decision 28).
/// </summary>
public class ExtendedActionParticipant
{
    public int CharacterId { get; set; }

    /// <summary>The character's name when they joined, for the table's lines.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Their concentration effect's id (the extended action's concentration, held while the action runs).</summary>
    public Guid ConcentrationId { get; set; }

    /// <summary>The table's game time when they joined.</summary>
    public long JoinedAtSeconds { get; set; }

    /// <summary>The table's game time of their last step, if they have taken one.</summary>
    public long? LastStepAtSeconds { get; set; }
}

/// <summary>One step taken in an extended action: a roll of a skill against the step TV.</summary>
public class ExtendedActionStep
{
    public int CharacterId { get; set; }

    public string CharacterName { get; set; } = string.Empty;

    /// <summary>The skill rolled (as <c>SkillCheckContext.Find</c> resolved it).</summary>
    public string Skill { get; set; } = string.Empty;

    /// <summary>The step's AS: the skill's, plus the boost and the multiple-action penalty.</summary>
    public int AbilityScore { get; set; }

    /// <summary>The 4dF+ roll.</summary>
    public int Roll { get; set; }

    /// <summary>The TV the step was rolled against (the step TV with its rise, plus the skipped components' +1).</summary>
    public int TV { get; set; }

    /// <summary>AS + roll - TV: added to the action's running AV, good or bad (decision 26).</summary>
    public int SV { get; set; }

    /// <summary>The table's game time the step was taken at.</summary>
    public long AtSeconds { get; set; }

    /// <summary>Whether the step's components were skipped for +1 TV (decision 60).</summary>
    public bool SkippedComponents { get; set; }

    /// <summary>How much power the step poured in (a ritual's, decision 59).</summary>
    public int PowerAdded { get; set; }

    /// <summary>The outside source the step's power came from, by name (null: the power came from the
    /// character's own mana or FAT), for the step's line and a ruin's backlash line.</summary>
    public string? PowerSourceName { get; set; }

    /// <summary>Whether the GM rolled the step for the character (as a called roll; decision 29).</summary>
    public bool ByGm { get; set; }
}
