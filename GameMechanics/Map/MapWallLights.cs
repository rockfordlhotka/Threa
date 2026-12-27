using System;
using System.Collections.Generic;
using System.Linq;

namespace GameMechanics.Map;

/// <summary>
/// Lights placed exactly on a wall's line (design/BATTLE_MAP.md "A light on a wall"). Such a light is a fixture on
/// one side of the wall: it is put just off the wall on that side, so that everything that asks what it lights
/// finds the wall in the way of the other side. A cone shines on the side it points to. A round light shines on
/// the more enclosed side (a room rather than the open ground or the rock outside it), leaving out spaces too
/// small to be a room or a corridor (the inside of a pillar, or of a thick wall drawn as two lines), and on an
/// object's outline outward. That is a guess: the GM moves the light a little off the wall to choose.
/// </summary>
public static class MapWallLights
{
    /// <summary>
    /// A light this near a wall's line is on it, in squares (positions are kept to a thousandth). The canvas
    /// uses the same (threa-map.js, onWall).
    /// </summary>
    private const double OnTheLine = 0.002;

    /// <summary>How far off the wall it is put, in squares.</summary>
    private const double Off = 0.02;

    /// <summary>Walls nearer in direction than this are one (two pieces of a wall drawn over each other).</summary>
    private const double SameDegrees = 1;

    /// <summary>A gap between two walls narrower than this isn't a side to shine on.</summary>
    private const double NarrowestDegrees = 12;

    /// <summary>
    /// A side less deep than this straight ahead (within <see cref="AheadDegrees"/>) is no room, in squares: a
    /// corridor one square wide is one, the inside of a thinner wall isn't.
    /// </summary>
    private const double RoomDepth = 0.9;

    /// <summary>Nor is a place smaller than this, in square squares (the inside of a pillar of one square).</summary>
    private const double RoomArea = 2.5;

    private const double AheadDegrees = 30;

    /// <summary>How many lines are looked along to tell how enclosed a side is.</summary>
    private const int Rays = 36;

    /// <summary>Sides this near in size (a share) are alike: a wall standing free, say.</summary>
    private const double Alike = 0.02;

    /// <summary>
    /// The light as it shines: unchanged, unless it is on a wall that stops light and parts its surroundings.
    /// At the free end of a wall it still lights all round. The side doesn't depend on how far the light reaches,
    /// nor on doors (they count as closed), so neither ever makes it change sides.
    /// </summary>
    /// <param name="walls">The scene's walls in play, in meters.</param>
    /// <param name="allWalls">
    /// All its walls, in play or not: what the sides are compared by, so showing or hiding a layer elsewhere
    /// doesn't make it change sides either.
    /// </param>
    /// <param name="width">The map's width in meters.</param>
    /// <param name="height">The map's height in meters.</param>
    public static MapLight OffTheWall(MapLight light, IReadOnlyList<MapWall> walls, IReadOnlyList<MapWall> allWalls,
        double metersPerSquare, double width, double height)
    {
        if (!light.BlockedByWalls)
            return light;
        var at = light.Position;
        var near = OnTheLine * metersPerSquare;
        var on = walls.Where(w => w.Light != WallRestriction.None && MapGeometry.DistanceToSegment(at, w.A, w.B) <= near).ToList();
        if (on.Count == 0)
            return light;

        // A wall that ends as near as the light is put off the wall meets it there too: the light mustn't land on it
        var ends = 1.5 * Off * metersPerSquare;
        var sides = Sides(at, on.Concat(walls.Where(w => w.Light != WallRestriction.None
            && Math.Min(at.DistanceTo(w.A), at.DistanceTo(w.B)) <= ends)), ends);
        if (sides.Count == 0)
            return light;
        MapLight On((double From, double Width) side) =>
            light with { Position = at + MapPoint.FromDegrees(side.From + side.Width / 2, Off * metersPerSquare) };

        if (light.AngleDegrees < 360)
        {
            foreach (var side in sides)
            {
                var into = Turn(light.RotationDegrees - side.From);
                if (into > SameDegrees && into < side.Width - SameDegrees)
                    return On(side);
            }
        }

        var closed = allWalls.Where(w => w.Light != WallRestriction.None)
            .Select(w => w with { DoorState = DoorState.Closed, Direction = WallDirection.Both }).ToList();
        var far = Math.Sqrt(width * width + height * height);
        var looks = sides.Select(s => (Light: On(s), Look: Look(On(s).Position, s, closed, far))).ToList();
        var rooms = looks.Where(l => l.Look.Depth >= RoomDepth * metersPerSquare
            && l.Look.Area >= RoomArea * metersPerSquare * metersPerSquare).ToList();
        // On an object's outline (a pillar, furniture): outward
        if (rooms.Count == 0 || on.Any(w => w.IsObject))
            return looks.MaxBy(l => l.Look.Area).Light;
        // The smallest; of sides alike, the one towards the middle of the map (never off its edge)
        var smallest = rooms.Min(l => l.Look.Area);
        var middle = new MapPoint(width / 2, height / 2);
        return rooms.Where(l => l.Look.Area <= smallest * (1 + Alike)).MinBy(l => l.Light.Position.DistanceTo(middle)).Light;
    }

    // How big the place on a side is, about, as far as the walls let one look from there, and how deep straight ahead
    private static (double Area, double Depth) Look(MapPoint from, (double From, double Width) side, IReadOnlyList<MapWall> walls, double far)
    {
        double squares = 0, depth = 0;
        for (var i = 0; i < Rays; i++)
        {
            var into = side.Width * (i + 0.5) / Rays;
            var reach = far * MapGeometry.Reach(from, from + MapPoint.FromDegrees(side.From + into, far), walls, WallSense.Light);
            squares += reach * reach;
            if (Math.Abs(into - side.Width / 2) <= AheadDegrees)
                depth = Math.Max(depth, reach);
        }
        return (squares / 2 * (side.Width / Rays) * Math.PI / 180, depth);
    }

    // The gaps between the walls that meet at the point, going round: where each starts and how wide it is (degrees).
    // None when fewer than two walls lead away from it (the free end of one)
    private static List<(double From, double Width)> Sides(MapPoint at, IEnumerable<MapWall> meeting, double near)
    {
        var angles = new List<double>();
        foreach (var wall in meeting)
        {
            foreach (var end in new[] { wall.A, wall.B })
            {
                if (at.DistanceTo(end) > near)
                    angles.Add(Turn((end - at).Degrees));
            }
        }
        angles.Sort();
        var walled = new List<double>();
        foreach (var angle in angles)
        {
            if (walled.Count == 0 || angle - walled[^1] > SameDegrees && walled[0] + 360 - angle > SameDegrees)
                walled.Add(angle);
        }
        if (walled.Count < 2)
            return [];
        return walled.Select((from, i) => (From: from, Width: (i + 1 < walled.Count ? walled[i + 1] : walled[0] + 360) - from))
            .Where(s => s.Width >= NarrowestDegrees).ToList();
    }

    // An angle as 0 to 360
    private static double Turn(double degrees)
    {
        var d = degrees % 360;
        return d < 0 ? d + 360 : d;
    }
}