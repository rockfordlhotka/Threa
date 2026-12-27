using System;
using System.Collections.Generic;
using System.Linq;

namespace GameMechanics.Map;

/// <summary>
/// Lights placed exactly on a wall's line (design/BATTLE_MAP.md "A light on a wall"). Such a light is a fixture on
/// one side of the wall: it is put just off the wall on that side, so that everything that asks what it lights
/// finds the wall in the way of the other side. A cone shines on the side it points to. A round light shines on
/// the more enclosed side (a room rather than the open ground or the rock outside it), leaving out places too
/// small to be a room (the inside of a pillar, or of a thick wall drawn as two lines).
/// </summary>
public static class MapWallLights
{
    /// <summary>A light this near a wall's line is on it, in meters.</summary>
    private const double OnTheLine = 0.001;

    /// <summary>How far off the wall it is put, in meters.</summary>
    private const double Off = 0.02;

    /// <summary>Walls nearer in direction than this are one (two pieces of a wall drawn over each other).</summary>
    private const double SameDegrees = 1;

    /// <summary>A gap between two walls narrower than this isn't a side to shine on.</summary>
    private const double NarrowestDegrees = 10;

    /// <summary>A side where it would light less than this many squares, or less than this share of its circle, is no room.</summary>
    private const double RoomSquares = 4, RoomShare = 0.2;

    /// <summary>
    /// The light as it shines: unchanged, unless it is on a wall that stops light and parts its surroundings.
    /// At the free end of a wall it still lights all round. Doors count as closed in picking the side, so
    /// opening one never makes the light change sides.
    /// </summary>
    public static MapLight OffTheWall(MapLight light, IReadOnlyList<MapWall> walls, double metersPerSquare)
    {
        if (!light.BlockedByWalls || light.Reach <= MapGeometry.Epsilon)
            return light;
        var at = light.Position;
        if (!walls.Any(w => w.Light != WallRestriction.None && MapGeometry.DistanceToSegment(at, w.A, w.B) <= OnTheLine))
            return light;

        var closed = walls.Where(w => w.Light != WallRestriction.None).Select(w => w with { DoorState = DoorState.Closed }).ToList();
        var sides = Sides(at, closed);
        if (sides.Count == 0)
            return light;
        if (light.AngleDegrees < 360)
        {
            foreach (var (from, width) in sides)
            {
                var into = Turn(light.RotationDegrees - from);
                if (into > SameDegrees && into < width - SameDegrees)
                    return Moved(light, from, width);
            }
        }

        var circle = Math.PI * light.Reach * light.Reach;
        var room = Math.Min(RoomSquares * metersPerSquare * metersPerSquare, RoomShare * circle);
        var candidates = sides.Select(s => Moved(light, s.From, s.Width))
            .Select(l => (Light: l, Area: MapGeometry.PolygonArea(MapGeometry.Visibility(l.Position, closed, l.Reach, WallSense.Light))))
            .ToList();
        var rooms = candidates.Where(c => c.Area >= room).ToList();
        return rooms.Count > 0 ? rooms.MinBy(c => c.Area).Light : candidates.MaxBy(c => c.Area).Light;
    }

    // The gaps between the walls that meet at the point, going round: where each starts and how wide it is (degrees).
    // None when fewer than two walls lead away from it (the free end of one)
    private static List<(double From, double Width)> Sides(MapPoint at, IEnumerable<MapWall> walls)
    {
        var angles = new List<double>();
        foreach (var wall in walls.Where(w => MapGeometry.DistanceToSegment(at, w.A, w.B) <= OnTheLine))
        {
            foreach (var end in new[] { wall.A, wall.B })
            {
                if (at.DistanceTo(end) > OnTheLine)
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
        return walled.Select((from, i) => (from, i + 1 < walled.Count ? walled[i + 1] - from : walled[0] + 360 - from))
            .Where(s => s.Item2 >= NarrowestDegrees).ToList();
    }

    private static MapLight Moved(MapLight light, double from, double width) =>
        light with { Position = light.Position + MapPoint.FromDegrees(from + width / 2, Off) };

    // An angle as 0 to 360
    private static double Turn(double degrees)
    {
        var d = degrees % 360;
        return d < 0 ? d + 360 : d;
    }
}