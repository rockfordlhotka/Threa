using System;
using System.Collections.Generic;
using System.Linq;

namespace GameMechanics.Map;

/// <summary>
/// An area on the map: an area template (a grenade's circle, a cone, a line) or a region's shape.
/// Shapes are flat: elevation doesn't count.
/// </summary>
public interface IMapShape
{
    /// <summary>Whether <paramref name="point"/> is inside the shape (the edge counts as inside).</summary>
    bool Contains(MapPoint point);

    /// <summary>Whether <paramref name="point"/> lies on the shape's edge.</summary>
    bool IsOnEdge(MapPoint point);

    /// <summary>Whether a circle (a token's footprint) overlaps the shape, edge included.</summary>
    bool Overlaps(MapPoint center, double radius);

    /// <summary>Where the segment from <paramref name="a"/> to <paramref name="b"/> crosses the
    /// shape's edge, as fractions of the way along it (0 to 1), in any order.</summary>
    IEnumerable<double> EdgeCrossings(MapPoint a, MapPoint b);
}

/// <summary>A circle.</summary>
public sealed record MapCircle(MapPoint Center, double Radius) : IMapShape
{
    public bool Contains(MapPoint point) => point.DistanceTo(Center) <= Radius + MapGeometry.Epsilon;

    public bool IsOnEdge(MapPoint point) => Math.Abs(point.DistanceTo(Center) - Radius) <= MapGeometry.Epsilon;

    public bool Overlaps(MapPoint center, double radius) =>
        center.DistanceTo(Center) <= Radius + Math.Max(0, radius) + MapGeometry.Epsilon;

    public IEnumerable<double> EdgeCrossings(MapPoint a, MapPoint b)
    {
        // |a + t(b - a) - c|² = r²
        var d = b - a;
        var f = a - Center;
        var qa = MapPoint.Dot(d, d);
        if (qa < MapGeometry.Epsilon)
            yield break;
        var qb = 2 * MapPoint.Dot(f, d);
        var qc = MapPoint.Dot(f, f) - Radius * Radius;
        var discriminant = qb * qb - 4 * qa * qc;
        if (discriminant < 0)
            yield break;
        var root = Math.Sqrt(discriminant);
        foreach (var t in new[] { (-qb - root) / (2 * qa), (-qb + root) / (2 * qa) })
        {
            if (t >= 0 && t <= 1)
                yield return t;
        }
    }
}

/// <summary>A polygon: rectangles, cones and lines are polygons too (<see cref="MapShapes"/>).
/// The points go round the outline in either direction; the last joins back to the first.</summary>
public sealed record MapPolygon(IReadOnlyList<MapPoint> Points) : IMapShape
{
    public bool Contains(MapPoint point)
    {
        var points = Points;
        if (points.Count < 3)
            return false;
        var inside = false;
        for (int i = 0, j = points.Count - 1; i < points.Count; j = i++)
        {
            var pi = points[i];
            var pj = points[j];
            if (MapGeometry.DistanceToSegment(point, pj, pi) <= MapGeometry.Epsilon)
                return true;
            if ((pi.Y > point.Y) != (pj.Y > point.Y)
                && point.X < (pj.X - pi.X) * (point.Y - pi.Y) / (pj.Y - pi.Y) + pi.X)
                inside = !inside;
        }
        return inside;
    }

    public bool IsOnEdge(MapPoint point) =>
        Points.Count >= 3 && Edges().Any(edge => MapGeometry.DistanceToSegment(point, edge.A, edge.B) <= MapGeometry.Epsilon);

    public bool Overlaps(MapPoint center, double radius)
    {
        if (Points.Count < 3)
            return false;
        if (Contains(center))
            return true;
        var r = Math.Max(0, radius) + MapGeometry.Epsilon;
        return Edges().Any(edge => MapGeometry.DistanceToSegment(center, edge.A, edge.B) <= r);
    }

    public IEnumerable<double> EdgeCrossings(MapPoint a, MapPoint b)
    {
        if (Points.Count < 3)
            yield break;
        foreach (var (p, q) in Edges())
        {
            if (MapGeometry.SegmentIntersection(a, b, p, q) is { } hit && hit.T >= 0 && hit.T <= 1)
                yield return hit.T;
        }
    }

    private IEnumerable<(MapPoint A, MapPoint B)> Edges()
    {
        for (int i = 0; i < Points.Count; i++)
            yield return (Points[i], Points[(i + 1) % Points.Count]);
    }
}

/// <summary>
/// Builds the polygon shapes the map uses for areas: rectangles, cones and lines.
/// </summary>
public static class MapShapes
{
    /// <summary>How many straight pieces the arc of a cone is drawn with.</summary>
    public const int ConeArcSegments = 16;

    /// <summary>A rectangle from its top-left corner.</summary>
    public static MapPolygon Rectangle(double x, double y, double width, double height) =>
        new([new(x, y), new(x + width, y), new(x + width, y + height), new(x, y + height)]);

    /// <summary>
    /// A cone (a flamethrower, a breath) from <paramref name="origin"/>, pointing at
    /// <paramref name="directionDegrees"/> (<see cref="MapPoint.FromDegrees"/>), <paramref name="angleDegrees"/>
    /// wide in all and <paramref name="length"/> meters long. The arc is a polygon of
    /// <see cref="ConeArcSegments"/> pieces whose corners lie on the arc.
    /// </summary>
    public static MapPolygon Cone(MapPoint origin, double directionDegrees, double angleDegrees, double length)
    {
        var angle = Math.Clamp(angleDegrees, 0, 360);
        var points = new List<MapPoint>(ConeArcSegments + 2);
        if (angle < 360)
            points.Add(origin);
        var start = directionDegrees - angle / 2;
        var pieces = angle < 360 ? ConeArcSegments : ConeArcSegments * 2;
        var lastIndex = angle < 360 ? pieces : pieces - 1;
        for (int i = 0; i <= lastIndex; i++)
            points.Add(origin + MapPoint.FromDegrees(start + angle * i / pieces, length));
        return new MapPolygon(points);
    }

    /// <summary>A line (a beam, a lightning bolt) from <paramref name="start"/> to
    /// <paramref name="end"/>, <paramref name="width"/> meters wide.</summary>
    public static MapPolygon Line(MapPoint start, MapPoint end, double width)
    {
        var direction = (end - start).Normalized();
        var half = new MapPoint(-direction.Y, direction.X) * (Math.Max(0, width) / 2);
        return new MapPolygon([start + half, end + half, end - half, start - half]);
    }
}
