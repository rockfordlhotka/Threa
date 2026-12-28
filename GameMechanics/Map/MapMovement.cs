using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GameMechanics.Actions;
using GameMechanics.Combat;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// Movement in rounds on the battle map (design/BATTLE_MAP.md "Movement", "Built (stage 8)";
/// MOVEMENT.md "Combat Movement (Per Round)", "Difficult Terrain"): how far a token may move this
/// round, and whether a move fits. In combat a round allows 4 m of free positioning; a sprint action
/// raises the round's limit to 9 m and a full-round sprint to 25 m. Sprints don't add up: the
/// round's limit is the highest sprint taken. A move whose path crosses difficult terrain has a limit
/// one range category lower (4 m → 1 m, 9 m → 4 m, 25 m → 16 m), and the round's whole movement must
/// fit in it.
/// </summary>
public static class MapMovement
{
    /// <summary>Slack on a limit, for rounding: 4.005 m fits in 4 m.</summary>
    public const double ToleranceMeters = 0.01;

    /// <summary>How far a token must have moved this round to count as moving (a nudge isn't).</summary>
    public const double MovingThresholdMeters = 0.1;

    /// <summary>Whether a token that has moved <paramref name="movedThisRound"/> meters this round is moving.</summary>
    public static bool IsMoving(double movedThisRound) => movedThisRound >= MovingThresholdMeters;

    /// <summary>Why a token's character can't move under its own power now (dead, passed out, no
    /// FAT, VIT 1 or less: <see cref="CharacterEdit.CannotActReasonFor"/>), or null.</summary>
    public static string? CannotActReason(SceneTokenCharacterDto character) =>
        CharacterEdit.CannotActReasonFor(character.Name, character.IsDead, character.IsPassedOut, character.FatValue, character.VitValue);

    /// <summary>The range value a round allows with <paramref name="sprint"/> (Range 2, 3 or 5).</summary>
    public static int RangeOf(TokenRoundSprint sprint) => sprint switch
    {
        TokenRoundSprint.Sprint => Movement.SprintActionRange,
        TokenRoundSprint.FullRound => Movement.FullRoundSprintRange,
        _ => Movement.FreePositioningRange
    };

    /// <summary>How far a round with <paramref name="sprint"/> allows (meters = range²); one range
    /// category less through <paramref name="difficult"/> terrain. A <paramref name="prone"/> token crawls
    /// (stage 21): <see cref="GameRules.CrawlMetersPerRound"/> whatever the sprint or terrain.</summary>
    public static int LimitMeters(TokenRoundSprint sprint, bool difficult = false, bool prone = false) =>
        prone ? GameRules.CrawlMetersPerRound : Movement.RangeToMeters(RangeOf(sprint) - (difficult ? 1 : 0));

    /// <summary>"Standing", "Crouching", "Prone".</summary>
    public static string Describe(TokenPosture posture) => posture switch
    {
        TokenPosture.Crouching => "Crouching",
        TokenPosture.Prone => "Prone",
        _ => "Standing"
    };

    /// <summary>
    /// Why a prone token (its character called <paramref name="name"/>) can't sprint (stage 21: a prone character
    /// crawls; it stands up first), for the map's refusals.
    /// </summary>
    public static string ProneSprintRefusal(string name) =>
        $"{(string.IsNullOrWhiteSpace(name) ? "This character" : name)} is prone and can't sprint: crawling allows " +
        $"{GameRules.CrawlMetersPerRound} m a round. Standing up (an action: 1 AP + 1 FAT, or 2 AP) comes first.";

    /// <summary>The token's record of a sprint the character took.</summary>
    public static TokenRoundSprint From(SprintKind kind) =>
        kind == SprintKind.FullRound ? TokenRoundSprint.FullRound : TokenRoundSprint.Sprint;

    /// <summary>The sprint that gives <paramref name="sprint"/> (null for none).</summary>
    public static SprintKind? KindOf(TokenRoundSprint sprint) => sprint switch
    {
        TokenRoundSprint.Sprint => SprintKind.Sprint,
        TokenRoundSprint.FullRound => SprintKind.FullRound,
        _ => null
    };

    /// <summary>
    /// Whether a move of <paramref name="meters"/> fits in the round of a character who has moved
    /// <paramref name="movedSoFar"/> meters with <paramref name="sprint"/> taken; with
    /// <paramref name="difficult"/>, the move's path crosses difficult terrain. When it doesn't fit,
    /// says why and which sprint would make it fit (none when not even a full-round sprint would, or
    /// the character has already taken it). A <paramref name="prone"/> token's limit is the crawl's, and no sprint is offered.
    /// </summary>
    public static MapMoveAllowance Check(string name, double movedSoFar, double meters, TokenRoundSprint sprint, bool difficult,
        bool prone = false)
    {
        var total = Math.Max(0, movedSoFar) + Math.Max(0, meters);
        var limit = LimitMeters(sprint, difficult, prone);
        if (total <= limit + ToleranceMeters)
            return new MapMoveAllowance(true, total, limit, TokenRoundSprint.None, null);

        var who = string.IsNullOrWhiteSpace(name) ? "This character" : name;
        // Stage 21: a prone token crawls, and no sprint helps; standing up does (what it moved still counts)
        if (prone)
            return new MapMoveAllowance(false, total, limit, TokenRoundSprint.None,
                $"{who} is prone: crawling allows {limit} m a round" +
                (movedSoFar > ToleranceMeters ? $" ({M(movedSoFar)} m moved this round, and this move is {M(meters)} m)." : $", and this move is {MUp(meters)} m.") +
                " No sprint while prone: stand up first (an action: 1 AP + 1 FAT, or 2 AP); what it has moved this round still counts.");

        var needed = new[] { TokenRoundSprint.Sprint, TokenRoundSprint.FullRound }
            .Where(s => s > sprint && total <= LimitMeters(s, difficult) + ToleranceMeters)
            .DefaultIfEmpty(TokenRoundSprint.None)
            .First();

        var text = movedSoFar > ToleranceMeters
            ? $"{who} has moved {M(movedSoFar)} m this round and this move is {M(meters)} m: {MUp(total)} m is more than "
            : $"This move is {MUp(meters)} m, more than ";
        text += $"the {limit} m {Allows(sprint)} allows{(difficult ? " through difficult terrain" : "")}.";
        text += needed switch
        {
            TokenRoundSprint.Sprint =>
                $" A sprint (an action: 1 AP + 1 FAT, or 2 AP) allows {LimitMeters(TokenRoundSprint.Sprint, difficult)} m this round.",
            TokenRoundSprint.FullRound =>
                $" A full-round sprint (1 AP + 1 FAT, or 2 AP, and no other action this round) allows {LimitMeters(TokenRoundSprint.FullRound, difficult)} m this round.",
            _ => sprint == TokenRoundSprint.FullRound
                ? string.Empty
                : $" Not even a full-round sprint ({LimitMeters(TokenRoundSprint.FullRound, difficult)} m) allows that this round."
        };
        return new MapMoveAllowance(false, total, limit, needed, text);
    }

    /// <summary>"free positioning", "a sprint", "a full-round sprint".</summary>
    public static string Allows(TokenRoundSprint sprint) => sprint switch
    {
        TokenRoundSprint.Sprint => "a sprint",
        TokenRoundSprint.FullRound => "a full-round sprint",
        _ => "free positioning"
    };

    /// <summary>
    /// The difficult-terrain regions of a document in meters (the geometry's <see cref="MapRegion"/>s),
    /// for <see cref="MapGeometry.PathLength"/>. The regions in play count (<see cref="MapLayers.RegionsInPlay"/>). A region with too few points for its shape is skipped.
    /// </summary>
    public static IReadOnlyList<MapRegion> DifficultRegions(MapDocumentDto doc) => RegionsOf(doc, MapTerrain.Difficult);

    /// <summary>The regions of a document in play that have one of the <paramref name="terrains"/>, in meters.</summary>
    internal static IReadOnlyList<MapRegion> RegionsOf(MapDocumentDto doc, params MapTerrain[] terrains)
    {
        var mps = MapWallMapping.MetersPerSquare(doc);
        var result = new List<MapRegion>();
        foreach (var region in MapLayers.RegionsInPlay(doc).Where(r => terrains.Contains(r.Terrain)))
        {
            if (Shape(region, mps) is { } shape)
                result.Add(new MapRegion(shape) { Id = region.Id.ToString(), Terrain = KindOf(region.Terrain) });
        }
        return result;
    }

    private static TerrainKind KindOf(MapTerrain terrain) => terrain switch
    {
        MapTerrain.Difficult => TerrainKind.Difficult,
        MapTerrain.Impassable => TerrainKind.Impassable,
        MapTerrain.Clear => TerrainKind.Clear,
        _ => TerrainKind.Normal
    };

    /// <summary>"difficult terrain", "impassable ground", "clear ground"; null for normal ground.</summary>
    public static string? Describe(MapTerrain terrain) => terrain switch
    {
        MapTerrain.Difficult => "difficult terrain",
        MapTerrain.Impassable => "impassable ground",
        MapTerrain.Clear => "clear ground",
        _ => null
    };

    /// <summary>A stored region's shape in meters, or null when it has too few points.</summary>
    public static IMapShape? Shape(MapRegionDto region, double metersPerSquare)
    {
        var points = region.Points.Select(p => new MapPoint(p.X * metersPerSquare, p.Y * metersPerSquare)).ToList();
        switch (region.Shape)
        {
            case MapRegionShape.Circle:
                return points.Count >= 1 && region.Radius > 0 ? new MapCircle(points[0], region.Radius * metersPerSquare) : null;
            case MapRegionShape.Rectangle:
                if (points.Count < 2)
                    return null;
                double x0 = Math.Min(points[0].X, points[1].X), y0 = Math.Min(points[0].Y, points[1].Y);
                return MapShapes.Rectangle(x0, y0, Math.Abs(points[1].X - points[0].X), Math.Abs(points[1].Y - points[0].Y));
            default:
                return points.Count >= 3 ? new MapPolygon(points) : null;
        }
    }

    /// <summary>A path's length in meters and whether it crosses difficult terrain that no clear region covers (squares in, meters out).</summary>
    public static (double Meters, bool Difficult) Measure(MapDocumentDto doc, IReadOnlyList<(double X, double Y)> path)
    {
        var mps = MapWallMapping.MetersPerSquare(doc);
        var meters = path.Select(p => new MapPoint(p.X * mps, p.Y * mps)).ToList();
        var length = MapGeometry.PathLength(meters, RegionsOf(doc, MapTerrain.Difficult, MapTerrain.Clear),
            MapGround.CrackMeters(mps));
        return (length.Meters, length.DifficultMeters > MapGeometry.Epsilon);
    }

    /// <summary>"3.2" (meters, one decimal at most).</summary>
    public static string M(double meters) => meters.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>Meters rounded up to 0.1 ("4.1" for 4.04), so a total past a limit never reads as
    /// the limit itself.</summary>
    public static string MUp(double meters) =>
        (Math.Ceiling(meters * 10 - 1e-6) / 10).ToString("0.#", CultureInfo.InvariantCulture);
}

/// <summary>What <see cref="MapMovement.Check"/> found.</summary>
/// <param name="Allowed">The move fits in the round.</param>
/// <param name="TotalMeters">The round's movement with this move.</param>
/// <param name="LimitMeters">The round's limit for this move (difficult terrain counted).</param>
/// <param name="SprintNeeded">When it doesn't fit: the lowest sprint, above the one taken, that would
/// make it fit (<see cref="TokenRoundSprint.None"/>: none would).</param>
/// <param name="Refusal">When it doesn't fit: why, and what a sprint would give.</param>
public sealed record MapMoveAllowance(bool Allowed, double TotalMeters, int LimitMeters, TokenRoundSprint SprintNeeded, string? Refusal);
