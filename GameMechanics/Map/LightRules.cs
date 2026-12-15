using System.Globalization;
using GameMechanics.Messaging;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// The light on what an actor acts on, as the actor sees it (GAME_RULES_SPECIFICATION.md "Light and Darkness";
/// design/BATTLE_MAP.md "Light in the rules (stage 16)"): senses applied (low-light vision makes Dim Bright,
/// darkvision Dark Dim within its range, thermal sight sees a warm creature as Dim, a far sight that gathers
/// light makes Dim Bright in its cone). A target that is seen is never in the dark for its viewer (a sense that
/// sees it there makes it Dim); one only sensed within 1.5 m in the dark counts as <see cref="Unseen"/>
/// (BATTLE_MAP.md Questions #3).
/// </summary>
public enum MapSeenLight
{
    Bright,
    Dim,
    Dark,
    Unseen
}

/// <summary>A light modifier the rules suggest (a TV for an attack, an AS for a check), with why; 0 when none.</summary>
/// <param name="Value">The modifier: added to the attack's TV, or to the check's AS.</param>
/// <param name="Reason">Why, for screens and agents ("dim light on the target"); null when there is none.</param>
public sealed record LightModifier(int Value, string? Reason)
{
    /// <summary>No modifier.</summary>
    public static LightModifier None { get; } = new(0, null);

    /// <summary>"+1 TV (dim light on the target)" or "-4 AS (dark)"; empty when none.</summary>
    public string Describe(string unit) => Value == 0 && Reason == null
        ? string.Empty
        : $"{(Value >= 0 ? "+" : "")}{Value.ToString(CultureInfo.InvariantCulture)} {unit}{(Reason != null ? $" ({Reason})" : "")}";
}

/// <summary>
/// What the map says about the light for a skill check (<see cref="MapQueries.GetCheckLightAsync"/>): the light at
/// the actor's token (as it is, for stealth, and as the actor sees in it, for close work and noticing with no
/// target), the light on what is noticed (a target, as the actor sees it) and the noticing range modifier toward
/// it (<see cref="MapNoticing"/>). <see cref="Known"/> is false without a map or a token: then only a carried
/// light counts (stealth).
/// </summary>
public sealed record MapCheckLight
{
    /// <summary>No map, or no token: the map says nothing.</summary>
    public static MapCheckLight Unknown { get; } = new();

    /// <summary>Whether the map knows where the actor is.</summary>
    public bool Known { get; init; }

    /// <summary>The light at the actor's token as it is (what others see it in: stealth).</summary>
    public LightLevel AtActor { get; init; } = LightLevel.Bright;

    /// <summary>The light at the actor's token as the actor sees in it (close work; noticing with no target).</summary>
    public LightLevel ActorSeesIn { get; init; } = LightLevel.Bright;

    /// <summary>The light on what is noticed, as the actor sees it; null when no target was named.</summary>
    public MapSeenLight? Target { get; init; }

    /// <summary>The name of what is noticed (for the reason), when a target was named.</summary>
    public string? TargetName { get; init; }

    /// <summary>
    /// The noticing range modifier toward the target (0 or less: -1 AS per doubling past 25 m, halved when it moved
    /// this round, the distance divided by a far sight's magnification in its cone); 0 when it isn't seen.
    /// </summary>
    public int NoticingRange { get; init; }

    /// <summary>Meters to the target, edge to edge (for the reason); null when unknown or not seen.</summary>
    public double? TargetMeters { get; init; }
}

/// <summary>
/// A light modifier suggested for a skill check (<see cref="LightRules.ForCheck"/>), and whether reading is
/// impossible (a Reading skill in the dark: refused for players and NPC agents, the GM's call on the GM table).
/// </summary>
public sealed record SkillLightSuggestion(LightModifier Modifier, string? CantRead)
{
    /// <summary>Nothing suggested.</summary>
    public static SkillLightSuggestion None { get; } = new(LightModifier.None, null);
}

/// <summary>
/// Light in the rules (GAME_RULES_SPECIFICATION.md "Light and Darkness" "Modifiers" and "Unseen Targets and
/// Attackers"; Rocky 2026-12-07; the numbers are <see cref="GameRules"/>'): pure.
/// <list type="table">
/// <item>Ranged attack: dim +1 TV; unseen: firing blind at a spot, +4 TV.</item>
/// <item>Melee attack: unseen (in the dark, only sensed) +2 TV.</item>
/// <item>Noticing ("uses sight"): -2 AS dim, -4 AS dark; plus the range modifier toward a target that is seen.</item>
/// <item>Fine visual work: -1 AS dim, -4 AS dark; reading is impossible in the dark.</item>
/// <item>Stealth: +1 AS dim, +2 AS dark at the character; -2 AS instead while it carries a lit light.</item>
/// <item>An attacker the defender can't see: passive defense only (<see cref="Combat.DefenseOptions"/>).</item>
/// </list>
/// </summary>
public static class LightRules
{
    /// <summary>Whether a target in this light can't be seen for the rules (Dark or Unseen).</summary>
    public static bool IsUnseen(MapSeenLight light) => light is MapSeenLight.Dark or MapSeenLight.Unseen;

    /// <summary>A light level as a seen light (Dark stays Dark).</summary>
    public static MapSeenLight Seen(LightLevel level) => level switch
    {
        LightLevel.Bright => MapSeenLight.Bright,
        LightLevel.Dim => MapSeenLight.Dim,
        _ => MapSeenLight.Dark
    };

    /// <summary>
    /// The TV modifier for an attack of <paramref name="actionType"/> on a target in <paramref name="onTarget"/>
    /// as the attacker sees it: ranged dim +1, ranged unseen or <paramref name="firedBlind"/> +4 (firing blind),
    /// melee unseen +2; none for bright light or a medical action.
    /// </summary>
    public static LightModifier Attack(TargetingActionType actionType, MapSeenLight onTarget, bool firedBlind = false) =>
        actionType switch
        {
            TargetingActionType.RangedAttack when firedBlind || IsUnseen(onTarget) => new(GameRules.FiringBlindTV, "firing blind"),
            TargetingActionType.RangedAttack when onTarget == MapSeenLight.Dim => new(GameRules.DimRangedAttackTV, "dim light on the target"),
            TargetingActionType.MeleeAttack when firedBlind => new(GameRules.UnseenMeleeAttackTV, "striking blind at a spot"),
            TargetingActionType.MeleeAttack when IsUnseen(onTarget) => new(GameRules.UnseenMeleeAttackTV, "can't see the target"),
            _ => LightModifier.None
        };

    /// <summary>
    /// <see cref="Attack(TargetingActionType, MapSeenLight, bool)"/> for <paramref name="attack"/>: a power attack (stage 5a)
    /// is light-wise a melee strike by touch and a ranged shot at range.
    /// </summary>
    public static LightModifier Attack(TargetingAttackerData attack, MapSeenLight onTarget, bool firedBlind = false) =>
        Attack(KindForLight(attack), onTarget, firedBlind);

    private static TargetingActionType KindForLight(TargetingAttackerData attack) =>
        attack.PowerAttack is { } cast
            ? cast.Range <= 0 ? TargetingActionType.MeleeAttack : TargetingActionType.RangedAttack
            : attack.ActionType;

    /// <summary>
    /// The AS modifier the light suggests for a check with a skill of sight setting <paramref name="sight"/>
    /// (<see cref="SkillSightRules.Effective"/>), from what the map says (<paramref name="light"/>) and whether the
    /// character carries a lit light (<paramref name="carriesLight"/>, its own active effects' lights: stealth).
    /// </summary>
    public static SkillLightSuggestion ForCheck(SkillSight sight, MapCheckLight light, bool carriesLight)
    {
        switch (sight)
        {
            case SkillSight.Stealth:
                if (carriesLight)
                    return new(new(GameRules.StealthCarryingLightAS, "carrying a lit light"), null);
                if (!light.Known)
                    return SkillLightSuggestion.None;
                return light.AtActor switch
                {
                    LightLevel.Dim => new(new(GameRules.StealthDimAS, "dim light"), null),
                    LightLevel.Dark => new(new(GameRules.StealthDarkAS, "dark"), null),
                    _ => SkillLightSuggestion.None
                };
            case SkillSight.UsesSight:
                if (!light.Known)
                    return SkillLightSuggestion.None;
                return new(Noticing(light), null);
            case SkillSight.FineVisualWork:
            case SkillSight.Reading:
                if (!light.Known)
                    return SkillLightSuggestion.None;
                var fine = light.ActorSeesIn switch
                {
                    LightLevel.Dim => new LightModifier(GameRules.FineWorkDimAS, "dim light"),
                    LightLevel.Dark => new LightModifier(GameRules.FineWorkDarkAS, "dark"),
                    _ => LightModifier.None
                };
                return new(fine, sight == SkillSight.Reading && light.ActorSeesIn == LightLevel.Dark
                    ? "It's too dark to read." : null);
            default:
                return SkillLightSuggestion.None;
        }
    }

    // Noticing: the light on what is noticed (a target as the actor sees it, else where the actor is) and, for a
    // target that is seen, the range modifier
    private static LightModifier Noticing(MapCheckLight light)
    {
        var on = light.Target ?? Seen(light.ActorSeesIn);
        var name = light.TargetName;
        var (value, reason) = on switch
        {
            MapSeenLight.Dim => (GameRules.NoticingDimAS, name != null ? $"dim light on {name}" : "dim light"),
            MapSeenLight.Dark => (GameRules.NoticingDarkAS, name != null ? $"{name} is in the dark" : "dark"),
            MapSeenLight.Unseen => (GameRules.NoticingDarkAS, name != null ? $"can't see {name}: sound and touch only" : "dark"),
            _ => (0, (string?)null)
        };
        if (light.Target != null && !IsUnseen(on) && light.NoticingRange != 0)
        {
            var range = light.TargetMeters is { } m ? $"{m.ToString("0", CultureInfo.InvariantCulture)} m away" : "far away";
            value += light.NoticingRange;
            reason = reason == null ? range : $"{reason}, {range}";
        }
        return value == 0 && reason == null ? LightModifier.None : new LightModifier(value, reason);
    }
}
