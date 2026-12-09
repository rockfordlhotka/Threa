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
    /// a character down: dead or passed out (default; for Rocky: they lie on the floor), nor one lying prone (stage 21,
    /// Rocky 2026-12-08: a prone token gives no cover from people; a crouching one still does). The one place that says
    /// who stands, so the facts and the GM's line on a miss (<see cref="MapQueries.EveryoneInTheWayAsync"/>) both leave
    /// a prone person out. A token on a layer out of play would be left out too, but only object tokens are on layers
    /// (character tokens are always on the Tokens layer). Whether the attacker's side sees it doesn't matter: it is in
    /// the way whether seen or not.
    /// </summary>
    public static bool StandsInTheWay(SceneTokenDto token) =>
        token.Kind == SceneTokenKind.Character && token.CharacterId != null
        && token.Posture != TokenPosture.Prone
        && token.Character is { IsDead: false, IsPassedOut: false };

    /// <summary>
    /// Whether <paramref name="person"/>'s footprint is in the line of fire from <paramref name="attacker"/> to
    /// <paramref name="target"/>: the segment between the two middles passes within <see cref="PersonInTheWayRadiusShare"/>
    /// of its radius (strictly: touching the edge isn't crossing it). Flat, as <see cref="MapGeometry.Exposure"/> is:
    /// elevation doesn't count (default; for Rocky).
    /// </summary>
    public static bool InLineOfFire(MapFootprint attacker, MapFootprint target, MapFootprint person) =>
        InLineOfFire(attacker.Center, target.Center, person);

    // The person's footprint is crossed by the segment from `from` to `to`
    private static bool InLineOfFire(MapPoint from, MapPoint to, MapFootprint person) =>
        MapGeometry.DistanceToSegment(person.Center, from, to) < person.Radius * PersonInTheWayRadiusShare - MapGeometry.Epsilon;

    /// <summary>
    /// Where the line of fire from <paramref name="from"/> toward <paramref name="to"/> ends: at the first wall that stops
    /// sight on the way (the walls of <see cref="MapGeometry.Exposure"/>: a Normal wall, the second Limited one; an open
    /// door stops nothing), else at <paramref name="to"/>. Nobody past that point is in the way: a person in the next room
    /// isn't, behind the wall the line runs into.
    /// </summary>
    public static MapPoint LineOfFireEnd(MapPoint from, MapPoint to, IReadOnlyList<MapWall> walls)
    {
        var restricting = MapGeometry.Restricting(walls, WallSense.Sight, from).ToList();
        var reach = Math.Clamp(MapGeometry.Reach(from, to, restricting, WallSense.Sight), 0, 1);
        return from + (to - from) * reach;
    }

    /// <summary>
    /// Whether a person in the line of fire counts toward the cover the map suggests and its note (stage 18, review): a
    /// token players are shown (<see cref="SceneView.PlayersSee(SceneTokenDto, MapDocumentDto)"/>). An NPC the GM hid never
    /// does, in anyone's facts (a GM's, an NPC agent's or a player's): the facts of an attack on or by a player character
    /// reach that player's panels, and "someone in the way" would give the ambush away. One rule whoever builds the attack,
    /// even an attack between two NPCs (the GM can set the cover by hand). Only the GM's line on a miss names it, read
    /// from the scene at resolution (<see cref="MapQueries.EveryoneInTheWayAsync"/>).
    /// </summary>
    public static bool CountsInTheWay(SceneTokenDto token, MapDocumentDto doc) => SceneView.PlayersSee(token, doc);

    /// <summary>
    /// <see cref="CountsInTheWay(SceneTokenDto, MapDocumentDto)"/> for an attack whose attacker's side found the hidden
    /// tokens <paramref name="found"/> by searching (stage 22, <see cref="SceneFinds.FoundTokens"/>): a found hidden NPC is
    /// shown to that side (<see cref="SceneView.ShownTo"/>), so it counts in the way as any shown token. Worked out from
    /// the attacker's side whoever builds the attack (<see cref="MapQueries"/>), so the GM and the player get the same facts.
    /// </summary>
    public static bool CountsInTheWay(SceneTokenDto token, MapDocumentDto doc, IReadOnlySet<Guid> found) =>
        SceneView.ShownTo(token, doc, found);

    /// <summary>
    /// The people in the line of fire from <paramref name="attacker"/> to <paramref name="target"/> among
    /// <paramref name="tokens"/> (a scene's) against <paramref name="walls"/> (the scene's, in meters): every other token
    /// that <see cref="StandsInTheWay"/>, that <paramref name="counts"/> (<see cref="CountsInTheWay"/> for the facts; null:
    /// everyone, for the GM's line on a miss) and whose footprint the line crosses before a wall stops it
    /// (<see cref="InLineOfFire"/>, <see cref="LineOfFireEnd"/>), nearest the attacker first. <paramref name="named"/> says
    /// whether the attacker's side may be told who one is (else it is "someone").
    /// </summary>
    public static IReadOnlyList<MapPersonInTheWay> PeopleInTheWay(IEnumerable<SceneTokenDto> tokens, SceneTokenDto attacker,
        SceneTokenDto target, double metersPerSquare, IReadOnlyList<MapWall> walls, Func<SceneTokenDto, bool> named,
        Func<SceneTokenDto, bool>? counts) =>
        PeopleInTheWay(tokens, attacker, MapQueries.Footprint(target, metersPerSquare), target.CharacterId, metersPerSquare, walls, named, counts);

    /// <summary>
    /// <see cref="PeopleInTheWay(IEnumerable{SceneTokenDto}, SceneTokenDto, SceneTokenDto, double, IReadOnlyList{MapWall}, Func{SceneTokenDto, bool}, Func{SceneTokenDto, bool})"/>
    /// toward a footprint <paramref name="to"/> (a target's, or a spot fired at blind), leaving out the attacker and
    /// <paramref name="targetCharacterId"/>'s token.
    /// </summary>
    public static IReadOnlyList<MapPersonInTheWay> PeopleInTheWay(IEnumerable<SceneTokenDto> tokens, SceneTokenDto attacker,
        MapFootprint to, int? targetCharacterId, double metersPerSquare, IReadOnlyList<MapWall> walls,
        Func<SceneTokenDto, bool> named, Func<SceneTokenDto, bool>? counts)
    {
        var from = MapQueries.Footprint(attacker, metersPerSquare).Center;
        var candidates = tokens
            .Where(t => t.Id != attacker.Id && t.CharacterId != attacker.CharacterId
                        && (targetCharacterId == null || t.CharacterId != targetCharacterId) && StandsInTheWay(t)
                        && (counts == null || counts(t)))
            .Select(t => (Token: t, Footprint: MapQueries.Footprint(t, metersPerSquare)))
            .Where(p => InLineOfFire(from, to.Center, p.Footprint))
            .ToList();
        if (candidates.Count == 0)
            return [];
        // Cut at the first wall on the way (only worked out when someone is near the line)
        var end = LineOfFireEnd(from, to.Center, walls);
        return candidates
            .Where(p => InLineOfFire(from, end, p.Footprint))
            .OrderBy(p => p.Footprint.Center.DistanceTo(from))
            .Select(p => new MapPersonInTheWay(p.Token.CharacterId!.Value, NameOf(p.Token), named(p.Token)))
            .ToList();
    }

    // A character token's name as the map shows it (SceneView's rule): its character's, else the token's
    private static string NameOf(SceneTokenDto token) =>
        token.Character is { Name: { Length: > 0 } name } ? name : token.Name;

    /// <summary>
    /// The cover with people in the line of fire (Rocky 2026-12-08): the higher of the walls' cover and ½ cover when
    /// anyone is in the way (they don't add). Full (no line of sight) stays Full.
    /// </summary>
    public static CoverType WithPeople(CoverType walls, bool anyoneInTheWay) =>
        anyoneInTheWay && walls < PersonCover ? PersonCover : walls;

    /// <summary>
    /// "Bram in the way", "Goblin, Goblin and someone in the way", "2 people in the way": each person once (two
    /// characters of one name both listed); those the attacker's side may not be told about are "someone", or "N people"
    /// for more than one. Empty for nobody.
    /// </summary>
    public static string InTheWayText(IReadOnlyList<MapPersonInTheWay> people)
    {
        var shown = people.DistinctBy(p => p.CharacterId).ToList();
        if (shown.Count == 0)
            return string.Empty;
        var names = shown.Where(p => p.Named).Select(p => p.Name).ToList();
        var unnamed = shown.Count(p => !p.Named);
        if (unnamed == 1)
            names.Add("someone");
        else if (unnamed > 1)
            names.Add($"{unnamed} people");
        return $"{JoinNames(names)} in the way";
    }

    /// <summary>
    /// The GM's line when a ranged attack misses with someone in the line of fire (Rocky 2026-12-08: every round of a
    /// burst missed, or the single shot): "Alia's shot missed; Bram was in the line of fire: your call." The
    /// <paramref name="people"/> are everyone in the way as the scene stands at resolution, an NPC the GM hid too
    /// (<see cref="MapQueries.EveryoneInTheWayAsync"/>, read server-side: the line is GM-only). Null when it isn't that:
    /// not ranged, not resolved, a hit or nobody in the way. Nothing is rolled or applied: the GM decides.
    /// </summary>
    public static string? MissLine(TargetingInteraction interaction, IReadOnlyList<MapPersonInTheWay> people)
    {
        if (!IsMissedShot(interaction) || people.Count == 0)
            return null;
        var what = interaction.Resolution!.Shots.Count > 1 ? "burst" : "shot";
        return $"{interaction.AttackerName}'s {what} missed; {InLineOfFireText(people)}: your call.";
    }

    /// <summary>Whether <paramref name="interaction"/> is a resolved ranged attack that missed: the single shot, or every
    /// round of a burst (when the GM's line on a miss is worth reading the scene for).</summary>
    public static bool IsMissedShot(TargetingInteraction interaction) =>
        interaction.AttackerData.ActionType == TargetingActionType.RangedAttack
        && interaction.Resolution is { } resolution && !resolution.IsHit && !resolution.Shots.Any(s => s.IsHit);

    /// <summary>"Bram was in the line of fire", "Bram and Cara were in the line of fire", naming everyone: for the GM
    /// only. Empty for nobody.</summary>
    public static string InLineOfFireText(IReadOnlyList<MapPersonInTheWay> people)
    {
        var names = people.DistinctBy(p => p.CharacterId).Select(p => p.Name).ToList();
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
/// line on a miss names everyone). In the facts only people who count (<see cref="MapCover.CountsInTheWay"/>: never an
/// NPC the GM hid).
/// </summary>
public sealed record MapPersonInTheWay(int CharacterId, string Name, bool Named);
