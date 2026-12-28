using System;
using System.Collections.Generic;
using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// The ground that can't be walked on (design/BATTLE_MAP.md "Impassable and clear ground"): the impassable
/// regions in play, less what a clear region (a bridge) covers. It stops a player's or an NPC agent's move at its
/// edge and nothing else: sight, light, cover and reach go across it, and the GM, triggers and powers can put a
/// token in it. A token inside may walk out, but no farther in. Everything is in meters.
/// </summary>
public sealed class MapGround
{
    /// <summary>Ground that can be walked on everywhere.</summary>
    public static readonly MapGround Open = new([], 0, 0);

    /// <summary>
    /// How wide a gap between two regions may be, in meters, and still be one of drawing: regions are stored to a
    /// thousandth of a square, so a bridge can end a hair short of the edge it was drawn to. Impassable or difficult
    /// ground narrower than this next to clear ground is stepped over, and a gap this narrow between two impassable
    /// regions is no way through.
    /// </summary>
    public static double CrackMeters(double metersPerSquare) => Math.Max(0.01, 0.003 * metersPerSquare);

    // Just past an edge
    private const double Hair = 1e-4;

    // A way out behind a wall is no way out: looked at in pieces this long, this far to either side of the edge
    private const double ExitPieceMeters = 0.5;
    private const double ExitReachMeters = 0.1;

    // Around a point where impassable regions may touch
    private const int RingPoints = 16;

    // How often a way out is checked for going farther in, and by how much it may
    private const double StepMeters = 0.25;
    private const double DepthSlack = 0.01;

    private const int CirclePieces = 64;

    private readonly record struct Area(IMapShape Shape, double MinX, double MinY, double MaxX, double MaxY)
    {
        public bool Near(double minX, double minY, double maxX, double maxY) =>
            MinX <= maxX && MaxX >= minX && MinY <= maxY && MaxY >= minY;
    }

    private readonly List<Area> _impassable = [];
    private readonly List<Area> _clear = [];
    private readonly double _width, _height, _crack;
    private readonly IReadOnlyList<MapWall> _walls;
    private List<(MapPoint A, MapPoint B)>? _exits;

    /// <param name="regions">The regions that count; only impassable and clear ones matter.</param>
    /// <param name="widthMeters">The map's width: past it there is no way out of impassable ground.</param>
    /// <param name="heightMeters">The map's height.</param>
    /// <param name="walls">The map's walls: one along the edge of impassable ground leaves no way out there.</param>
    /// <param name="metersPerSquare">The size of a square, for <see cref="CrackMeters"/>.</param>
    public MapGround(IEnumerable<MapRegion> regions, double widthMeters, double heightMeters,
        IReadOnlyList<MapWall>? walls = null, double metersPerSquare = 1)
    {
        _width = widthMeters;
        _height = heightMeters;
        _walls = walls ?? [];
        _crack = CrackMeters(metersPerSquare);
        foreach (var region in regions)
        {
            if (region.Terrain is not (TerrainKind.Impassable or TerrainKind.Clear) || AreaOf(region.Shape) is not { } area)
                continue;
            (region.Terrain == TerrainKind.Clear ? _clear : _impassable).Add(area);
        }
    }

    /// <summary>The ground of a document: its regions in play (<see cref="MapLayers.RegionsInPlay"/>).</summary>
    public static MapGround Of(MapDocumentDto doc)
    {
        var regions = MapMovement.RegionsOf(doc, MapTerrain.Impassable, MapTerrain.Clear);
        if (!regions.Any(r => r.Terrain == TerrainKind.Impassable))
            return Open;
        var mps = MapWallMapping.MetersPerSquare(doc);
        return new MapGround(regions, doc.Grid.WidthSquares * mps, doc.Grid.HeightSquares * mps,
            MapWallMapping.ToGeometry(doc), mps);
    }

    /// <summary>Whether all of it can be walked on.</summary>
    public bool IsOpen => _impassable.Count == 0;

    /// <summary>Whether <paramref name="point"/> is in impassable ground (its edge isn't; the seam of two regions is).</summary>
    public bool Contains(MapPoint point) =>
        !IsOpen && (Ring(point, Hair).All(Blocked) || Ring(point, _crack / 2).All(Blocked));

    /// <summary>
    /// Checks a move along <paramref name="path"/> (from where the token stands): it ends
    /// <see cref="MapGeometry.WallStandoff"/> short of the first impassable ground it would enter. From inside, it
    /// may go out, or nearer to the way out, and ends where it would get farther in than it began.
    /// </summary>
    public MapGroundCheck Check(IReadOnlyList<MapPoint> path)
    {
        if (path.Count == 0)
            return new MapGroundCheck(false, default, 0, 0);
        var free = new MapGroundCheck(false, path[^1], Math.Max(0, path.Count - 2), MapPathfinding.Length(path));
        if (IsOpen)
            return free;

        var leaving = Contains(path[0]);
        var deepest = leaving ? Depth(path[0]) + DepthSlack : 0;
        // No way out at all: there is nowhere to walk to
        if (double.IsInfinity(deepest))
            return new MapGroundCheck(true, path[0], 0, 0);
        double travelled = 0;
        for (var i = 1; i < path.Count; i++)
        {
            var from = path[i - 1];
            var way = path[i] - from;
            var length = way.Length;
            if (length < MapGeometry.Epsilon)
                continue;
            // The ground at a point of the path is what lies to both sides of it: a path along an edge isn't in the
            // region, and one along the seam of two impassable regions is
            var along = way * (Hair / length);
            var across = new MapPoint(-way.Y, way.X) * (_crack / 2 / length);
            bool BlockedAt(double t) => Blocked(from + way * t + across) && Blocked(from + way * t - across);
            MapGroundCheck StopAt(double meters) =>
                new(true, from + way * (meters / length), i - 1, travelled + meters);

            // The pieces of the leg, the blocked ones next to each other as one
            var pieces = new List<(double Start, double End, bool Blocked)>();
            var cuts = Cuts(from, path[i]);
            for (var c = 1; c < cuts.Count; c++)
            {
                var blocked = BlockedAt((cuts[c - 1] + cuts[c]) / 2);
                if (blocked && pieces.Count > 0 && pieces[^1].Blocked)
                    pieces[^1] = pieces[^1] with { End = cuts[c] };
                else
                    pieces.Add((cuts[c - 1], cuts[c], blocked));
            }
            for (var p = 0; p < pieces.Count; p++)
            {
                var (start, end, blocked) = pieces[p];
                if (!blocked)
                {
                    leaving = false;
                    // Between two impassable regions that meet at a corner there is no way through, nor a place to stand
                    if ((p == pieces.Count - 1 || !pieces[p + 1].Blocked) && Pinched(from + way * end))
                        return StopAt(Math.Max(start * length, end * length - MapGeometry.WallStandoff));
                    continue;
                }
                if (leaving)
                {
                    var steps = (int)Math.Ceiling((end - start) * length / StepMeters);
                    var last = start;
                    for (var s = 1; s <= steps; s++)
                    {
                        var t = start + (end - start) * s / steps;
                        if (Depth(from + way * t) > deepest)
                            return StopAt(last * length);
                        last = t;
                    }
                    continue;
                }
                var crack = p < pieces.Count - 1 && (end - start) * length < _crack
                    && (InClear(from + way * start - along) || InClear(from + way * end + along));
                if (!crack)
                    return StopAt(Math.Max(0, start * length - MapGeometry.WallStandoff));
            }
            travelled += length;
        }
        return free;
    }

    /// <summary>The edges of the regions it is made of, as segments (a circle's as a polygon's), for a search that
    /// only has to look closely near them.</summary>
    public IEnumerable<(MapPoint A, MapPoint B)> Edges() =>
        _impassable.Concat(_clear).SelectMany(a => EdgesOf(a.Shape));

    // Strictly inside an impassable region and not in a clear one (whose edge is clear)
    private bool Blocked(MapPoint p) =>
        _impassable.Any(a => a.Near(p.X, p.Y, p.X, p.Y) && a.Shape.Contains(p) && !a.Shape.IsOnEdge(p))
        && !InClear(p);

    private bool InClear(MapPoint p) => _clear.Any(a => a.Near(p.X, p.Y, p.X, p.Y) && a.Shape.Contains(p));

    private static IEnumerable<MapPoint> Ring(MapPoint point, double radius) =>
        Enumerable.Range(0, RingPoints).Select(i => point + MapPoint.FromDegrees((i + 0.5) * 360 / RingPoints, radius));

    // Whether impassable regions meet at a corner here, so that the open ground around it is in two parts or more
    // (next to clear ground it isn't: a hair between a bridge and an edge looks the same)
    private bool Pinched(MapPoint point)
    {
        var ring = Ring(point, _crack / 2).ToList();
        var blocked = ring.Select(Blocked).ToList();
        return Enumerable.Range(0, RingPoints).Count(i => blocked[i] && !blocked[(i + 1) % RingPoints]) > 1
            && !InClear(point) && !ring.Any(InClear);
    }

    // Where a segment crosses the regions' edges, in order, its ends included
    private List<double> Cuts(MapPoint a, MapPoint b)
    {
        double minX = Math.Min(a.X, b.X) - Hair, minY = Math.Min(a.Y, b.Y) - Hair;
        double maxX = Math.Max(a.X, b.X) + Hair, maxY = Math.Max(a.Y, b.Y) + Hair;
        var least = MapGeometry.Epsilon / Math.Max(a.DistanceTo(b), MapGeometry.Epsilon);
        var cuts = new List<double> { 0 };
        foreach (var t in _impassable.Concat(_clear).Where(s => s.Near(minX, minY, maxX, maxY))
                     .SelectMany(s => s.Shape.EdgeCrossings(a, b)).Order())
            if (t - cuts[^1] > least && 1 - t > least)
                cuts.Add(t);
        cuts.Add(1);
        return cuts;
    }

    // How far a point in impassable ground is from the nearest way out (0 outside it; infinite: there is none)
    private double Depth(MapPoint point)
    {
        if (!Contains(point))
            return 0;
        _exits ??= Exits();
        return _exits.Count == 0 ? double.PositiveInfinity
            : _exits.Min(e => MapGeometry.DistanceToSegment(point, e.A, e.B));
    }

    // The parts of the edges with impassable ground on one side and, on the map and not behind a wall, ground to
    // walk on at the other
    private List<(MapPoint A, MapPoint B)> Exits()
    {
        bool OnMap(MapPoint p) => p.X >= 0 && p.Y >= 0 && p.X <= _width && p.Y <= _height;
        var exits = new List<(MapPoint, MapPoint)>();
        foreach (var area in _impassable.Concat(_clear))
        {
            foreach (var (a, b) in EdgesOf(area.Shape))
            {
                var length = a.DistanceTo(b);
                if (length < MapGeometry.Epsilon)
                    continue;
                // A circle's pieces are chords: its edge is outside their middles
                var cuts = area.Shape is MapCircle ? [0, 1] : Cuts(a, b);
                for (var c = 1; c < cuts.Count; c++)
                {
                    var parts = Math.Max(1, (int)Math.Ceiling((cuts[c] - cuts[c - 1]) * length / ExitPieceMeters));
                    for (var i = 0; i < parts; i++)
                    {
                        var start = cuts[c - 1] + (cuts[c] - cuts[c - 1]) * i / parts;
                        var end = cuts[c - 1] + (cuts[c] - cuts[c - 1]) * (i + 1) / parts;
                        var middle = a + (b - a) * ((start + end) / 2);
                        var outward = new MapPoint(-(b - a).Y, (b - a).X) * (1 / length);
                        if (area.Shape is MapCircle circle)
                        {
                            outward = (middle - circle.Center).Normalized();
                            middle = circle.Center + outward * circle.Radius;
                        }
                        if (Blocked(middle + outward * Hair))
                            outward *= -1;
                        if (!Blocked(middle + outward * Hair) && Blocked(middle - outward * Hair)
                            && !Blocked(middle + outward * _crack) && OnMap(middle + outward * Hair)
                            && !MapGeometry.PathBlocked([middle - outward * ExitReachMeters, middle + outward * ExitReachMeters], _walls).Blocked)
                            exits.Add((a + (b - a) * start, a + (b - a) * end));
                    }
                }
            }
        }
        return exits;
    }

    private static IEnumerable<(MapPoint A, MapPoint B)> EdgesOf(IMapShape shape)
    {
        var points = shape switch
        {
            MapCircle circle => Enumerable.Range(0, CirclePieces)
                .Select(i => circle.Center + MapPoint.FromDegrees(i * 360.0 / CirclePieces, circle.Radius)).ToList(),
            MapPolygon polygon => polygon.Points,
            _ => []
        };
        for (var i = 0; i < points.Count; i++)
            yield return (points[i], points[(i + 1) % points.Count]);
    }

    private static Area? AreaOf(IMapShape shape) => shape switch
    {
        MapCircle c => new Area(c, c.Center.X - c.Radius, c.Center.Y - c.Radius, c.Center.X + c.Radius, c.Center.Y + c.Radius),
        MapPolygon { Points.Count: >= 3 } p => new Area(p, p.Points.Min(q => q.X), p.Points.Min(q => q.Y),
            p.Points.Max(q => q.X), p.Points.Max(q => q.Y)),
        _ => null
    };
}

/// <summary>What <see cref="MapGround.Check"/> found.</summary>
/// <param name="Blocked">Whether impassable ground stops the move.</param>
/// <param name="Reachable">Where the token can get to: the end of the path, or just short of the edge.</param>
/// <param name="SegmentIndex">The piece of the path (from 0) the token stops on.</param>
/// <param name="ReachableMeters">How far the token gets along the path.</param>
public sealed record MapGroundCheck(bool Blocked, MapPoint Reachable, int SegmentIndex, double ReachableMeters);
