using System;
using System.Collections.Generic;
using System.Linq;
using GameMechanics.Combat;
using GameMechanics.Messaging;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// The cover a map suggests for a ranged attack (design/BATTLE_MAP.md "Cover"). The GM can change
/// it; the thresholds are tuning values, set here only.
/// </summary>
public static class MapCover
{
    /// <summary>Less than this share of the target exposed is three-quarters cover.</summary>
    public const double ThreeQuartersBelow = 0.25;

    /// <summary>Less than this share exposed (and at least <see cref="ThreeQuartersBelow"/>) is half cover.</summary>
    public const double HalfBelow = 0.75;

    /// <summary>An object is "next to" a token when it is this close to the token's edge, in meters.</summary>
    public const double NextToMeters = 1.0;

    /// <summary>
    /// Cover from people (stage 18, design/BATTLE_MAP.md "Built (stage 18)"): a person is in the line of fire when the
    /// straight line from the attacker's middle to the target's middle passes within this share of the person's
    /// footprint radius of its middle. 1 is the whole footprint (a line that only grazes its edge counts); lower it so
    /// that only a line nearer the middle does. The one tuning value of the rule.
    /// </summary>
    public const double PersonInTheWayRadiusShare = 1.0;

    /// <summary>The cover a person in the line of fire gives the target (Rocky 2026-12-08: ½ cover, +1 TV).</summary>
    public const CoverType PersonCover = CoverType.Half;

    /// <summary>
    /// The suggested cover for <paramref name="target"/> against <paramref name="attacker"/>, from
    /// <paramref name="exposure"/> (<see cref="MapGeometry.Exposure"/>): nothing exposed is Full
    /// (no line of sight); under a quarter ThreeQuarters; under three quarters Half; else None.
    /// An object wall with a cover value that the rays cross gives at least that cover when the
    /// target is next to it and the attacker isn't (the low-wall rule).
    /// </summary>
    public static CoverType Suggest(MapExposure exposure, MapFootprint attacker, MapFootprint target)
    {
        var cover = exposure.Fraction <= 0 ? CoverType.Full
            : exposure.Fraction < ThreeQuartersBelow ? CoverType.ThreeQuarters
            : exposure.Fraction < HalfBelow ? CoverType.Half
            : CoverType.None;
        if (cover == CoverType.Full)
            return cover;

        foreach (var wall in exposure.ObjectWallsCrossed)
        {
            var targetNext = EdgeDistance(target, wall) <= NextToMeters;
            var attackerNext = EdgeDistance(attacker, wall) <= NextToMeters;
            if (targetNext && !attackerNext && wall.Cover > cover)
                cover = wall.Cover;
        }
        return cover;
    }

    private static double EdgeDistance(MapFootprint token, MapWall wall) =>
        Math.Max(0, MapGeometry.DistanceToSegment(token.Center, wall.A, wall.B) - token.Radius);

    /// <summary>
    /// Whether a token can be in the line of fire (stage 18; Rocky 2026-12-08: "a standing character"): a character
    /// token whose character is still there, standing. Object tokens never are (their cover is the object walls'), nor
    /// a character down: dead or passed out (default; for Rocky: they lie on the floor). The one place that says who
    /// stands: stage 21's Prone posture (a prone token doesn't block) belongs here. A token on a layer out of play
    /// would be left out too, but only object tokens are on layers (character tokens are always on the Tokens
    /// layer). Whether the attacker's side sees it doesn't matter: it is in the way whether seen or not.
    /// </summary>
    public static bool StandsInTheWay(SceneTokenDto token) =>
        token.Kind == SceneTokenKind.Character && token.CharacterId != null
        && token.Character is { IsDead: false, IsPassedOut: false };

    /// <summary>
    /// Whether <paramref name="person"/>'s footprint is in the line of fire from <paramref name="attacker"/> to
    /// <paramref name="target"/>: the segment between the two middles passes within <see cref="PersonInTheWayRadiusShare"/>
    /// of its radius (strictly: touching the edge isn't crossing it). Flat, as <see cref="MapGeometry.Exposure"/> is:
    /// elevation doesn't count (default; for Rocky).
    /// </summary>
    public static bool InLineOfFire(MapFootprint attacker, MapFootprint target, MapFootprint person) =>
        MapGeometry.DistanceToSegment(person.Center, attacker.Center, target.Center)
            < person.Radius * PersonInTheWayRadiusShare - MapGeometry.Epsilon;

    /// <summary>
    /// The people in the line of fire from <paramref name="attacker"/> to <paramref name="target"/> among
    /// <paramref name="tokens"/> (a scene's): every other token that <see cref="StandsInTheWay"/> and whose footprint
    /// <see cref="InLineOfFire"/>, nearest the attacker first. <paramref name="named"/> says whether the attacker's side
    /// may be told who one is (else it is "someone").
    /// </summary>
    public static IReadOnlyList<MapPersonInTheWay> PeopleInTheWay(IEnumerable<SceneTokenDto> tokens, SceneTokenDto attacker,
        SceneTokenDto target, double metersPerSquare, Func<SceneTokenDto, bool> named) =>
        PeopleInTheWay(tokens, attacker, MapQueries.Footprint(target, metersPerSquare), target.CharacterId, metersPerSquare, named);

    /// <summary>
    /// <see cref="PeopleInTheWay(IEnumerable{SceneTokenDto}, SceneTokenDto, SceneTokenDto, double, Func{SceneTokenDto, bool})"/>
    /// toward a footprint <paramref name="to"/> (a target's, or a spot fired at blind), leaving out the attacker and
    /// <paramref name="targetCharacterId"/>'s token.
    /// </summary>
    public static IReadOnlyList<MapPersonInTheWay> PeopleInTheWay(IEnumerable<SceneTokenDto> tokens, SceneTokenDto attacker,
        MapFootprint to, int? targetCharacterId, double metersPerSquare, Func<SceneTokenDto, bool> named)
    {
        var from = MapQueries.Footprint(attacker, metersPerSquare);
        return tokens
            .Where(t => t.Id != attacker.Id && t.CharacterId != attacker.CharacterId
                        && (targetCharacterId == null || t.CharacterId != targetCharacterId) && StandsInTheWay(t))
            .Select(t => (Token: t, Footprint: MapQueries.Footprint(t, metersPerSquare)))
            .Where(p => InLineOfFire(from, to, p.Footprint))
            .OrderBy(p => p.Footprint.Center.DistanceTo(from.Center))
            .Select(p => new MapPersonInTheWay(p.Token.CharacterId!.Value, p.Token.Character!.Name, named(p.Token)))
            .ToList();
    }

    /// <summary>
    /// The cover with people in the line of fire (Rocky 2026-12-08): the higher of the walls' cover and ½ cover when
    /// anyone is in the way (they don't add). Full (no line of sight) stays Full.
    /// </summary>
    public static CoverType WithPeople(CoverType walls, bool anyoneInTheWay) =>
        anyoneInTheWay && walls < PersonCover ? PersonCover : walls;

    /// <summary>
    /// "Bram in the way", "Bram and someone in the way", "someone in the way" (people the attacker's side may not be
    /// told about are "someone", once); empty for nobody.
    /// </summary>
    public static string InTheWayText(IReadOnlyList<MapPersonInTheWay> people)
    {
        if (people.Count == 0)
            return string.Empty;
        var names = people.Where(p => p.Named).Select(p => p.Name).Distinct().ToList();
        if (people.Any(p => !p.Named))
            names.Add("someone");
        return $"{JoinNames(names)} in the way";
    }

    /// <summary>
    /// The GM's line when a ranged attack with someone in the line of fire misses (Rocky 2026-12-08: every round of a
    /// burst missed, or the single shot): "Alia's shot missed; Bram was in the line of fire: your call." Names everyone
    /// (the line is GM-only). Null when it isn't that: not ranged, a hit, no map facts or nobody in the way. Nothing is
    /// rolled or applied: the GM decides.
    /// </summary>
    public static string? MissLine(TargetingInteraction interaction)
    {
        var attack = interaction.AttackerData;
        if (attack.ActionType != TargetingActionType.RangedAttack || interaction.Resolution is not { } resolution
            || attack.Map is not { Known: true, InTheWay.Count: > 0 } facts)
            return null;
        if (resolution.IsHit || resolution.Shots.Any(s => s.IsHit))
            return null;
        var what = resolution.Shots.Count > 1 ? "burst" : "shot";
        return $"{interaction.AttackerName}'s {what} missed; {InLineOfFireText(facts.InTheWay)}: your call.";
    }

    /// <summary>"Bram was in the line of fire", "Bram and Cara were in the line of fire", naming everyone: for the GM
    /// only. Empty for nobody.</summary>
    public static string InLineOfFireText(IReadOnlyList<MapPersonInTheWay> people)
    {
        var names = people.Select(p => p.Name).Distinct().ToList();
        return names.Count == 0 ? string.Empty
            : $"{JoinNames(names)} {(names.Count == 1 ? "was" : "were")} in the line of fire";
    }

    /// <summary>"Bram", "Bram and Cara", "Bram, Cara and Dev".</summary>
    private static string JoinNames(IReadOnlyList<string> names) => names.Count switch
    {
        0 => string.Empty,
        1 => names[0],
        _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1]
    };
}

/// <summary>
/// Someone in the line of fire of an attack (stage 18, <see cref="MapCover.PeopleInTheWay"/>): their character and
/// name, and whether the attacker's side may be told who they are (<paramref name="Named"/>: else "someone"; the GM's
/// line on a miss names everyone).
/// </summary>
public sealed record MapPersonInTheWay(int CharacterId, string Name, bool Named);
