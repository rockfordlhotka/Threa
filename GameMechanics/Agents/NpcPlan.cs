using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using GameMechanics.Combat;
using Threa.Dal.Dto;

namespace GameMechanics.Agents;

/// <summary>What a rule of an NPC plan has the NPC do.</summary>
public enum NpcPlanAction
{
    /// <summary>Attacks an enemy, closing in first when it has to and may.</summary>
    Attack,
    /// <summary>Moves to a point on the map.</summary>
    Move,
    /// <summary>Moves away from the nearest enemy.</summary>
    Flee,
    /// <summary>Does nothing this turn.</summary>
    Hold,
    /// <summary>Reloads a ranged weapon.</summary>
    Reload,
    /// <summary>Rests instead of acting, to recover fatigue.</summary>
    Rest,
    /// <summary>Gives up: its disposition becomes Neutral, and the plan ends for it.</summary>
    Surrender,
    /// <summary>The agent decides this turn itself.</summary>
    AskAgent
}

/// <summary>
/// One rule of an NPC plan (design/NPC_AGENT_MCP.md "15. NPC plans"): when every condition given
/// holds, the NPC does <see cref="Do"/>. A rule without conditions always holds.
/// </summary>
public sealed record NpcPlanRule
{
    [Description("What the NPC does: Attack, Move (to toX/toY), Flee (away from the nearest enemy), Hold, Reload, Rest, " +
                 "Surrender (turns Neutral; the plan ends for it) or AskAgent (you decide that turn yourself).")]
    public required NpcPlanAction Do { get; init; }

    [Description("Condition: its VIT, damage about to land counted, is below this percentage of its maximum. VIT is real injury.")]
    public int? VitBelow { get; init; }

    [Description("Condition: its FAT, damage about to land counted, is below this percentage of its maximum. " +
                 "FAT falls with blows, and with its own actions.")]
    public int? FatBelow { get; init; }

    [Description("Condition: an enemy it sees is within this many meters (needs a battle map).")]
    public double? EnemyWithin { get; init; }

    [Description("Condition: true, it sees an enemy; false, it sees none.")]
    public bool? EnemySeen { get; init; }

    [Description("Condition: true, the ranged weapon (weapon, or all it has) is empty; false, it is loaded.")]
    public bool? OutOfAmmo { get; init; }

    [Description("Condition: at least this many of the plan's other NPCs are dead or passed out.")]
    public int? AlliesDown { get; init; }

    [Description("Condition: this many rounds of the plan have gone by.")]
    public int? AfterRounds { get; init; }

    [Description("For Attack: the weapon, by name (get_npc); left out: melee with what it has in hand. For Reload and " +
                 "outOfAmmo: the ranged weapon; left out: the one it has.")]
    public string? Weapon { get; init; }

    [Description("For Attack: the character to attack; left out: the nearest enemy it sees.")]
    public int? TargetId { get; init; }

    [Description("For Attack: true, it never leaves its place. Otherwise it closes in for melee, and goes after a target it has lost sight of.")]
    public bool StayPut { get; init; }

    [Description("For Move: where to, in squares. For Attack: the post it goes to first, and attacks from.")]
    public double? ToX { get; init; }

    public double? ToY { get; init; }

    [Description("A line it says as it does this, in character. Said once in the whole plan, by the first NPC that uses the rule.")]
    public string? Say { get; init; }

    internal bool HasPost => ToX is not null && ToY is not null;
}

/// <summary>One of a plan's NPCs, and the side it was on when the GM approved the plan.</summary>
public sealed record NpcPlanMember(int Id, string Name, NpcDisposition Disposition);

/// <summary>
/// What some NPCs do for the next rounds (design/NPC_AGENT_MCP.md "15. NPC plans"): the GM approves it
/// once, and Threa carries it out (<see cref="NpcPlans.FollowAsync"/>) without asking the GM or the
/// agent's model about each action. It never changes: another plan takes its place.
/// </summary>
public sealed record NpcPlan
{
    public const int MaxNpcs = 20;
    public const int MaxRules = 10;
    public const int MaxRounds = 20;
    public const int MaxGoalLength = 200;

    public Guid Id { get; } = Guid.NewGuid();
    public required Guid TableId { get; init; }
    public required IReadOnlyList<NpcPlanMember> Npcs { get; init; }
    public required string Goal { get; init; }

    /// <summary>In order: the first that holds and can be done is what an NPC does.</summary>
    public required IReadOnlyList<NpcPlanRule> Rules { get; init; }

    /// <summary>The NPCs its rules name as targets, and the side each was on when the plan was proposed.</summary>
    public IReadOnlyDictionary<int, NpcDisposition> TargetNpcs { get; init; } = new Dictionary<int, NpcDisposition>();

    /// <summary>How it defends (Passive when it can't); null: as its stance says, else Passive.</summary>
    public DefenseType? Defense { get; init; }

    /// <summary>How many rounds it is good for, from the first one it is followed in.</summary>
    public required int Rounds { get; init; }

    public string NpcNames => string.Join(", ", Npcs.Select(n => n.Name));

    /// <summary>The whole plan in words, for the GM to approve: everything it can do is in here.</summary>
    /// <param name="nameOf">The name of a character at the table.</param>
    public string Describe(Func<int, string> nameOf)
    {
        var lines = new List<string> { $"{NpcNames}, for up to {Rounds} round{(Rounds == 1 ? "" : "s")}: {Goal}" };
        lines.AddRange(Rules.Select((rule, i) => $"{i + 1}. {Describe(rule, i == 0, nameOf)}"));
        lines.Add($"Defends: {(Defense is { } defense ? defense.ToString() : "as its stance says, else Passive")}. " +
                  "Buys no time. If no rule can be followed, the agent decides, and you approve that as usual.");
        return string.Join("\n", lines);
    }

    private static string Describe(NpcPlanRule rule, bool isFirst, Func<int, string> nameOf)
    {
        var when = new List<string>();
        if (rule.VitBelow is { } vit)
            when.Add($"VIT is below {vit}%");
        if (rule.FatBelow is { } fat)
            when.Add($"FAT is below {fat}%");
        if (rule.EnemyWithin is { } meters)
            when.Add($"an enemy is within {meters:0.#} m");
        if (rule.EnemySeen is { } seen)
            when.Add(seen ? "it sees an enemy" : "it sees no enemy");
        if (rule.OutOfAmmo is { } empty)
            when.Add($"{rule.Weapon ?? "its ranged weapon"} is {(empty ? "empty" : "loaded")}");
        if (rule.AlliesDown is { } down)
            when.Add($"{down} or more of the others are down");
        if (rule.AfterRounds is { } rounds)
            when.Add($"{rounds} round{(rounds == 1 ? " has" : "s have")} gone by");

        var post = rule.HasPost ? $"({rule.ToX:0.#}, {rule.ToY:0.#})" : null;
        var what = rule.Do switch
        {
            NpcPlanAction.Attack =>
                (post != null ? $"go to {post} and " : "") +
                $"attack {(rule.TargetId is { } id ? nameOf(id) : "the nearest enemy")} " +
                $"with {rule.Weapon ?? "its melee weapon"}" +
                (post != null ? "" : rule.StayPut ? ", staying where it is" : ", moving (at a sprint if need be) to get at it"),
            NpcPlanAction.Move => $"move to {post}",
            NpcPlanAction.Flee => "flee from the nearest enemy",
            NpcPlanAction.Hold => "hold",
            NpcPlanAction.Reload => $"reload {rule.Weapon ?? "its ranged weapon"}",
            NpcPlanAction.Rest => "rest",
            NpcPlanAction.Surrender => "surrender (turns Neutral)",
            _ => "ask the agent"
        };
        var say = string.IsNullOrWhiteSpace(rule.Say) ? "" : $", saying \"{rule.Say}\"";
        return when.Count == 0 ? $"{(isFirst ? "Always" : "Otherwise")} {what}{say}" : $"If {string.Join(" and ", when)}: {what}{say}";
    }
}
