using System;
using System.Collections.Generic;
using System.Linq;

namespace GameMechanics.Map;

/// <summary>
/// The map's geometry (design/BATTLE_MAP.md "Geometry"): distance, sight, cover, movement against
/// walls, areas. Pure and deterministic; everything is in meters. The map only states facts;
/// what they mean for an attack stays with the rules code.
/// </summary>
public static class MapGeometry
{
    /// <summary>The tolerance for comparing lengths and positions, in meters.</summary>
    public const double Epsilon = 1e-9;

    /// <summary>How many rays <see cref="Exposure"/> sends across a target by default.</summary>
    public const int DefaultExposureSamples = 9;

    /// <summary>How many straight pieces the edge of a sight or light radius is drawn with in
    /// <see cref="Visibility"/>.</summary>
    public const int VisibilityArcSegments = 64;

    /// <summary>How far short of a wall <see cref="PathBlocked"/> stops a token, in meters.</summary>
    public const double WallStandoff = 0.05;

    // Rays cast just either side of a wall end, so the sweep sees past the corner.
    private const double CornerOffsetRadians = 1e-5;

    /// <summary>
    /// The distance in meters between two tokens' edges: centers apart (with elevation), less
    /// both radii; 0 when they touch or overlap.
    /// </summary>
    public static double Distance(MapFootprint a, MapFootprint b)
    {
        var flat = a.Center.DistanceTo(b.Center);
        var height = a.Elevation - b.Elevation;
        var centers = Math.Sqrt(flat * flat + height * height);
        return Math.Max(0, centers - a.Radius - b.Radius);
    }

    /// <summary>
    /// What can be seen (or lit) from <paramref name="origin"/> out to <paramref name="maxRadius"/>
    /// meters: the visibility polygon, swept over the wall ends that restrict
    /// <paramref name="sense"/> (and the radius's edge), in order of angle. A Normal wall stops a
    /// ray; a ray passes one Limited wall and stops at a second. An empty list for a radius of 0.
    /// </summary>
    public static IReadOnlyList<MapPoint> Visibility(
        MapPoint origin, IEnumerable<MapWall> walls, double maxRadius, WallSense sense = WallSense.Sight)
    {
        if (maxRadius <= Epsilon)
            return [];
        // Walls wholly beyond the radius can't stop a ray inside it.
        var relevant = Restricting(walls, sense, origin)
            .Where(w => DistanceToSegment(origin, w.A, w.B) <= maxRadius + Epsilon)
            .ToList();

        var angles = new List<double>();
        for (int i = 0; i < VisibilityArcSegments; i++)
            angles.Add(-Math.PI + 2 * Math.PI * i / VisibilityArcSegments);
        var edge = new MapCircle(origin, maxRadius);
        foreach (var wall in relevant)
        {
            foreach (var end in new[] { wall.A, wall.B })
            {
                if ((end - origin).Length < Epsilon)
                    continue;
                var angle = Math.Atan2(end.Y - origin.Y, end.X - origin.X);
                angles.Add(angle - CornerOffsetRadians);
                angles.Add(angle);
                angles.Add(angle + CornerOffsetRadians);
            }
            foreach (var t in edge.EdgeCrossings(wall.A, wall.B))
            {
                var crossing = wall.A + (wall.B - wall.A) * t;
                angles.Add(Math.Atan2(crossing.Y - origin.Y, crossing.X - origin.X));
            }
        }

        var polygon = new List<MapPoint>(angles.Count);
        foreach (var angle in angles.Select(NormalizeAngle).Distinct().Order())
        {
            var end = origin + new MapPoint(Math.Cos(angle), Math.Sin(angle)) * maxRadius;
            var reach = Reach(origin, end, relevant, sense);
            polygon.Add(origin + (end - origin) * reach);
        }
        return polygon;
    }

    /// <summary>Whether <paramref name="point"/> lies in a polygon from <see cref="Visibility"/>
    /// (or any polygon), edge included.</summary>
    public static bool InPolygon(IReadOnlyList<MapPoint> polygon, MapPoint point) =>
        new MapPolygon(polygon).Contains(point);

    /// <summary>
    /// Whether <paramref name="point"/> can be seen from <paramref name="origin"/> (or reached by
    /// light, for <see cref="WallSense.Light"/>): the straight line between them isn't stopped by a
    /// wall that restricts <paramref name="sense"/>. A wall the point stands on doesn't hide it.
    /// </summary>
    public static bool IsClear(MapPoint origin, MapPoint point, IEnumerable<MapWall> walls, WallSense sense = WallSense.Sight) =>
        Reach(origin, point, Restricting(walls, sense, origin).ToList(), sense) >= 1 - Epsilon;

    /// <summary>
    /// Whether any part of <paramref name="target"/>'s footprint can be seen from the middle of
    /// <paramref name="viewer"/>'s (<see cref="Exposure"/> above 0).
    /// </summary>
    public static bool HasLineOfSight(MapFootprint viewer, MapFootprint target, IEnumerable<MapWall> walls) =>
        Exposure(viewer, target, walls).Fraction > 0;

    /// <summary>
    /// How much of <paramref name="target"/> is exposed to <paramref name="viewer"/>: rays from
    /// the middle of the viewer's footprint to <paramref name="samples"/> points spread across the
    /// target as the viewer sees it (its width at right angles to the line between them), the
    /// fraction that arrive past the sight walls, and the object walls with a cover value they
    /// cross on the way (arriving or not) before the target's near edge. See <see cref="MapCover.Suggest"/>.
    /// </summary>
    public static MapExposure Exposure(
        MapFootprint viewer, MapFootprint target, IEnumerable<MapWall> walls, int samples = DefaultExposureSamples)
    {
        samples = Math.Max(1, samples);
        var origin = viewer.Center;
        var wallList = walls as IReadOnlyList<MapWall> ?? walls.ToList();
        var relevant = Restricting(wallList, WallSense.Sight, origin).ToList();
        var coverWalls = wallList.Where(w => w.IsObject && w.Cover != Combat.CoverType.None).ToList();

        var direction = (target.Center - origin).Normalized();
        var across = new MapPoint(-direction.Y, direction.X);
        // Keep the outermost samples just inside the footprint's edge.
        var spread = target.Radius * 0.9;
        // An object counts only where it stands between the viewer and the target's near edge,
        // not alongside the target.
        var nearEdge = Math.Max(0, origin.DistanceTo(target.Center) - target.Radius);

        var arrived = 0;
        var crossed = new List<MapWall>();
        for (int i = 0; i < samples; i++)
        {
            var offset = samples == 1 ? 0 : -1 + 2.0 * i / (samples - 1);
            var point = target.Center + across * (spread * offset);
            var reach = Reach(origin, point, relevant, WallSense.Sight);
            if (reach >= 1 - Epsilon)
                arrived++;
            foreach (var wall in coverWalls)
            {
                if (crossed.Contains(wall))
                    continue;
                if (SegmentIntersection(origin, point, wall.A, wall.B) is { } hit
                    && hit.T > Epsilon && hit.T <= reach + Epsilon && hit.T < 1 - Epsilon
                    && hit.T * origin.DistanceTo(point) <= nearEdge + 1e-6)
                    crossed.Add(wall);
            }
        }
        return new MapExposure((double)arrived / samples, arrived, samples, crossed);
    }

    /// <summary>
    /// Checks a move along <paramref name="path"/> (the drag's waypoints, from where the token
    /// stands) against the walls and closed doors that stop movement. A token's middle moves; its
    /// footprint may brush a wall. Stopped, the token ends <see cref="WallStandoff"/> short of the
    /// first wall it would cross. A token whose middle is exactly on a wall line may step off it
    /// either way (nothing says which side it came from); placing keeps tokens off wall lines.
    /// </summary>
    public static MapPathCheck PathBlocked(IReadOnlyList<MapPoint> path, IEnumerable<MapWall> walls)
    {
        if (path.Count == 0)
            return new MapPathCheck(false, null, default, 0, 0);
        var wallList = walls.ToList();
        double travelled = 0;
        for (int i = 1; i < path.Count; i++)
        {
            var from = path[i - 1];
            var to = path[i];
            var length = from.DistanceTo(to);
            if (length < Epsilon)
                continue;

            MapWall? first = null;
            double firstT = double.MaxValue;
            foreach (var wall in Restricting(wallList, WallSense.Move, from))
            {
                if (SegmentIntersection(from, to, wall.A, wall.B) is { } hit
                    && hit.T > Epsilon && hit.T <= 1 + Epsilon && hit.T < firstT)
                {
                    first = wall;
                    firstT = hit.T;
                }
            }
            if (first is not null)
            {
                var stopAt = Math.Max(0, firstT * length - WallStandoff);
                var reachable = from + (to - from) * (stopAt / length);
                return new MapPathCheck(true, first, reachable, i - 1, travelled + stopAt);
            }
            travelled += length;
        }
        return new MapPathCheck(false, null, path[^1], Math.Max(0, path.Count - 2), travelled);
    }

    /// <summary>
    /// The tokens whose footprint overlaps <paramref name="shape"/> (an area template, a region).
    /// </summary>
    public static IEnumerable<T> TokensIn<T>(IMapShape shape, IEnumerable<T> tokens, Func<T, MapFootprint> footprint) =>
        tokens.Where(token =>
        {
            var f = footprint(token);
            return shape.Overlaps(f.Center, f.Radius);
        });

    /// <summary>
    /// The length of <paramref name="path"/> in meters, and how many of them lie in each of
    /// <paramref name="regions"/> (difficult terrain, a fog cloud). Regions the path doesn't
    /// enter aren't listed; running along a region's edge isn't entering it. Less than
    /// <paramref name="crackMeters"/> of difficult terrain next to clear ground doesn't count (<see cref="MapGround.CrackMeters"/>).
    /// </summary>
    public static MapPathLength PathLength(IReadOnlyList<MapPoint> path, IEnumerable<MapRegion> regions, double crackMeters = 0)
    {
        var regionList = regions.ToList();
        var difficult = regionList.Where(r => r.Terrain == TerrainKind.Difficult).Select(r => r.Shape).ToList();
        var clear = regionList.Where(r => r.Terrain == TerrainKind.Clear).Select(r => r.Shape).ToList();
        var inside = new double[regionList.Count];
        double total = 0;
        double difficultMeters = 0;
        for (int i = 1; i < path.Count; i++)
        {
            var a = path[i - 1];
            var b = path[i];
            var length = a.DistanceTo(b);
            if (length < Epsilon)
                continue;
            total += length;
            for (int r = 0; r < regionList.Count; r++)
            {
                var shape = regionList[r].Shape;
                var cuts = shape.EdgeCrossings(a, b).Append(0).Append(1).Order().ToList();
                for (int c = 1; c < cuts.Count; c++)
                {
                    var span = cuts[c] - cuts[c - 1];
                    if (span < Epsilon)
                        continue;
                    var middle = a + (b - a) * ((cuts[c] + cuts[c - 1]) / 2);
                    if (Inside(shape, middle))
                        inside[r] += span * length;
                }
            }
            difficultMeters += MetersInAny(a, b, difficult, clear, crackMeters);
        }
        var crossed = new List<MapRegionCrossing>();
        for (int r = 0; r < regionList.Count; r++)
        {
            if (inside[r] > Epsilon)
                crossed.Add(new MapRegionCrossing(regionList[r], inside[r]));
        }
        return new MapPathLength(total, crossed, difficultMeters);
    }

    // Strictly inside: a path running along a region's edge isn't in it.
    private static bool Inside(IMapShape shape, MapPoint point) => shape.Contains(point) && !shape.IsOnEdge(point);

    // The meters of segment a-b inside any of the shapes (overlaps counted once) and in none of `except`, edges
    // included; a piece shorter than the crack beside one of `except` counts as in it.
    private static double MetersInAny(MapPoint a, MapPoint b, IReadOnlyList<IMapShape> shapes, IReadOnlyList<IMapShape> except,
        double crackMeters)
    {
        if (shapes.Count == 0)
            return 0;
        var length = a.DistanceTo(b);
        var cuts = shapes.Concat(except).SelectMany(s => s.EdgeCrossings(a, b)).Append(0).Append(1).Order().ToList();
        double meters = 0;
        for (int c = 1; c < cuts.Count; c++)
        {
            var span = cuts[c] - cuts[c - 1];
            if (span < Epsilon)
                continue;
            var middle = a + (b - a) * ((cuts[c] + cuts[c - 1]) / 2);
            if (!shapes.Any(s => Inside(s, middle)) || except.Any(s => s.Contains(middle)))
                continue;
            if (span * length < crackMeters)
            {
                const double Hair = 1e-4;
                var along = (b - a) * (Hair / length);
                MapPoint before = a + (b - a) * cuts[c - 1] - along, after = a + (b - a) * cuts[c] + along;
                if (except.Any(s => s.Contains(before) || s.Contains(after)))
                    continue;
            }
            meters += span * length;
        }
        return meters;
    }

    /// <summary>The shortest distance from <paramref name="point"/> to the segment
    /// <paramref name="a"/>-<paramref name="b"/>.</summary>
    public static double DistanceToSegment(MapPoint point, MapPoint a, MapPoint b)
    {
        var ab = b - a;
        var lengthSquared = MapPoint.Dot(ab, ab);
        if (lengthSquared < Epsilon * Epsilon)
            return point.DistanceTo(a);
        var t = Math.Clamp(MapPoint.Dot(point - a, ab) / lengthSquared, 0, 1);
        return point.DistanceTo(a + ab * t);
    }

    /// <summary>
    /// Where segment p1-p2 meets segment q1-q2: <c>T</c> is how far along p1-p2 (0 to 1) and
    /// <c>U</c> how far along q1-q2; null when they don't meet or are parallel. Touching an end
    /// counts as meeting.
    /// </summary>
    public static (double T, double U)? SegmentIntersection(MapPoint p1, MapPoint p2, MapPoint q1, MapPoint q2)
    {
        var r = p2 - p1;
        var s = q2 - q1;
        var denominator = MapPoint.Cross(r, s);
        if (Math.Abs(denominator) < Epsilon)
            return null;
        var qp = q1 - p1;
        var t = MapPoint.Cross(qp, s) / denominator;
        var u = MapPoint.Cross(qp, r) / denominator;
        const double tolerance = 1e-9;
        if (t < -tolerance || t > 1 + tolerance || u < -tolerance || u > 1 + tolerance)
            return null;
        return (t, u);
    }

    /// <summary>
    /// The part of a visibility polygon <paramref name="full"/> from <paramref name="origin"/> (out to
    /// <paramref name="radius"/>, <see cref="Visibility"/>) inside a cone <paramref name="widthDegrees"/> wide
    /// pointing <paramref name="rotationDegrees"/> (0 = +X, clockwise): the origin, the cone's two edges as far
    /// as walls that restrict <paramref name="sense"/> let them reach, and the polygon's corners between them.
    /// The whole polygon for 360° or more. A cone light's area (stage 12) and a far sight's (design/BATTLE_MAP.md "Far sight").
    /// </summary>
    public static IReadOnlyList<MapPoint> Cone(MapPoint origin, IReadOnlyList<MapPoint> full, IEnumerable<MapWall> walls, WallSense sense,
        double radius, double rotationDegrees, double widthDegrees)
    {
        if (widthDegrees >= 360)
            return full;
        var width = Math.Max(0, widthDegrees);
        var start = rotationDegrees - width / 2;
        var restricting = Restricting(walls, sense, origin).ToList();
        MapPoint Edge(double degrees)
        {
            var end = origin + MapPoint.FromDegrees(degrees, radius);
            return origin + (end - origin) * Reach(origin, end, restricting, sense);
        }
        double From(MapPoint p)
        {
            var d = ((p - origin).Degrees - start) % 360;
            return d < 0 ? d + 360 : d;
        }
        var cone = new List<MapPoint> { origin, Edge(start) };
        cone.AddRange(full.Where(p => From(p) > 1e-6 && From(p) < width - 1e-6).OrderBy(From));
        cone.Add(Edge(start + width));
        return cone;
    }

    /// <summary>
    /// The part of polygon <paramref name="area"/> inside <paramref name="sight"/>, a polygon seen whole from
    /// <paramref name="eye"/> (<see cref="Visibility"/>'s or <see cref="Cone"/>'s): a piece for each of the
    /// triangles from the eye to one of its edges that meets the area. Pieces side by side share an edge; slivers
    /// are left out. Empty when they don't overlap.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<MapPoint>> Seen(IReadOnlyList<MapPoint> area, MapPoint eye, IReadOnlyList<MapPoint> sight)
    {
        const double sliver = 1e-4; // square meters
        var pieces = new List<IReadOnlyList<MapPoint>>();
        if (area.Count < 3 || sight.Count < 3)
            return pieces;
        // Fewer triangles: a wall's many rays end on one straight line
        sight = WithoutStraightPoints(sight);
        var (left, right) = (area.Min(p => p.X), area.Max(p => p.X));
        var (top, bottom) = (area.Min(p => p.Y), area.Max(p => p.Y));
        for (int i = 0, j = sight.Count - 1; i < sight.Count; j = i++)
        {
            var (a, b) = (sight[j], sight[i]);
            if (Math.Max(eye.X, Math.Max(a.X, b.X)) < left || Math.Min(eye.X, Math.Min(a.X, b.X)) > right
                || Math.Max(eye.Y, Math.Max(a.Y, b.Y)) < top || Math.Min(eye.Y, Math.Min(a.Y, b.Y)) > bottom)
                continue;
            var turn = MapPoint.Cross(a - eye, b - eye);
            if (Math.Abs(turn) / 2 < sliver)
                continue;
            if (turn < 0)
                (a, b) = (b, a);
            // Clipped to one side of the triangle after another (Sutherland-Hodgman: it only needs the
            // triangle to be convex, not the area)
            var piece = ClipToRightOf(ClipToRightOf(ClipToRightOf(area, eye, a), a, b), b, eye);
            if (PolygonArea(piece) >= sliver)
                pieces.Add(piece);
        }
        return pieces;
    }

    /// <summary>The same polygon without the points that lie on a straight line between their neighbors.</summary>
    public static IReadOnlyList<MapPoint> WithoutStraightPoints(IReadOnlyList<MapPoint> polygon)
    {
        var kept = new List<MapPoint>(polygon.Count);
        for (var i = 0; i < polygon.Count; i++)
        {
            var before = kept.Count > 0 ? kept[^1] : polygon[^1];
            var after = polygon[(i + 1) % polygon.Count];
            // On the line, and between them: a spike's tip is kept
            if (DistanceToSegment(polygon[i], before, after) > 1e-6)
                kept.Add(polygon[i]);
        }
        return kept.Count < 3 ? polygon : kept;
    }

    /// <summary>A polygon's area in square meters, whichever way round its points go.</summary>
    public static double PolygonArea(IReadOnlyList<MapPoint> polygon)
    {
        double twice = 0;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            twice += MapPoint.Cross(polygon[j] - polygon[0], polygon[i] - polygon[0]);
        return Math.Abs(twice) / 2;
    }

    // The part of the polygon on the right of the line from a to b (the map's Y grows downwards), the line included
    private static IReadOnlyList<MapPoint> ClipToRightOf(IReadOnlyList<MapPoint> polygon, MapPoint a, MapPoint b)
    {
        var kept = new List<MapPoint>(polygon.Count + 2);
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var (p, q) = (polygon[j], polygon[i]);
            var (sideP, sideQ) = (MapPoint.Cross(b - a, p - a), MapPoint.Cross(b - a, q - a));
            if ((sideP >= 0) != (sideQ >= 0))
                kept.Add(p + (q - p) * (sideP / (sideP - sideQ)));
            if (sideQ >= 0)
                kept.Add(q);
        }
        return kept;
    }

    /// <summary>The walls that restrict <paramref name="sense"/> for something at
    /// <paramref name="origin"/> (one-way walls only from their restricting side).</summary>
    internal static IEnumerable<MapWall> Restricting(IEnumerable<MapWall> walls, WallSense sense, MapPoint origin) =>
        walls.Where(w => w.RestrictionFor(sense) != WallRestriction.None && w.RestrictsFrom(origin));

    /// <summary>
    /// How far along the line from <paramref name="origin"/> to <paramref name="end"/> (0 to 1)
    /// a ray gets before a wall stops it: the first Normal wall, or the second Limited one
    /// (Limited walls met at the same spot, such as two pieces of one wall where they join,
    /// count once). 1 when nothing stops it.
    /// </summary>
    internal static double Reach(MapPoint origin, MapPoint end, IReadOnlyList<MapWall> restricting, WallSense sense)
    {
        if ((end - origin).Length < Epsilon)
            return 1;
        var hits = new List<(double T, WallRestriction Restriction)>();
        foreach (var wall in restricting)
        {
            if (SegmentIntersection(origin, end, wall.A, wall.B) is { } hit && hit.T > Epsilon)
                hits.Add((hit.T, wall.RestrictionFor(sense)));
        }
        if (hits.Count == 0)
            return 1;
        hits.Sort((x, y) => x.T.CompareTo(y.T));

        double? lastLimited = null;
        var limitedCount = 0;
        foreach (var (t, restriction) in hits)
        {
            // A wall the end point stands on doesn't hide it.
            if (t >= 1 - Epsilon)
                break;
            if (restriction == WallRestriction.Normal)
                return t;
            if (lastLimited is { } previous && t - previous < 1e-7)
                continue;
            lastLimited = t;
            if (++limitedCount >= 2)
                return t;
        }
        return 1;
    }

    private static double NormalizeAngle(double angle)
    {
        while (angle <= -Math.PI) angle += 2 * Math.PI;
        while (angle > Math.PI) angle -= 2 * Math.PI;
        return angle;
    }
}

/// <summary>What <see cref="MapGeometry.Exposure"/> found.</summary>
/// <param name="Fraction">The share of rays that arrived, 0 to 1.</param>
/// <param name="Arrived">How many rays arrived.</param>
/// <param name="Samples">How many rays were sent.</param>
/// <param name="ObjectWallsCrossed">The object walls with a cover value the rays crossed.</param>
public sealed record MapExposure(double Fraction, int Arrived, int Samples, IReadOnlyList<MapWall> ObjectWallsCrossed);

/// <summary>What <see cref="MapGeometry.PathBlocked"/> found.</summary>
/// <param name="Blocked">Whether a wall or closed door stops the move.</param>
/// <param name="Wall">The wall (or door) that stops it.</param>
/// <param name="Reachable">Where the token can get to: the end of the path, or just short of the wall.</param>
/// <param name="SegmentIndex">The piece of the path (from 0) the token stops on.</param>
/// <param name="ReachableMeters">How far the token gets along the path.</param>
public sealed record MapPathCheck(bool Blocked, MapWall? Wall, MapPoint Reachable, int SegmentIndex, double ReachableMeters);

/// <summary>The kind of ground a region is, for movement (MOVEMENT.md "Terrain"). Impassable ground stops a move
/// (<see cref="MapGround"/>); clear ground is a way over the rest.</summary>
public enum TerrainKind
{
    Normal,
    Difficult,
    Impassable,
    Clear
}

/// <summary>A region of the map, as far as geometry cares: its shape and its terrain.</summary>
public sealed record MapRegion(IMapShape Shape)
{
    public string Id { get; init; } = "";
    public TerrainKind Terrain { get; init; } = TerrainKind.Normal;
}

/// <summary>How many meters of a path lie in a region.</summary>
public sealed record MapRegionCrossing(MapRegion Region, double Meters);

/// <summary>What <see cref="MapGeometry.PathLength"/> found.</summary>
/// <param name="Meters">The path's length.</param>
/// <param name="Regions">The regions the path enters, with the meters in each.</param>
/// <param name="DifficultMeters">The meters in difficult terrain (where difficult regions overlap, once), those in clear ground left out.</param>
public sealed record MapPathLength(double Meters, IReadOnlyList<MapRegionCrossing> Regions, double DifficultMeters);
