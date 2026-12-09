using System;

namespace GameMechanics.Map;

/// <summary>
/// A point on a map, in meters from the map's top-left corner. X grows to the right and Y grows
/// downwards, as on the screen and in the map formats (design/BATTLE_MAP.md "Coordinates and scale").
/// Also used as a vector.
/// </summary>
public readonly record struct MapPoint(double X, double Y)
{
    public static MapPoint operator +(MapPoint a, MapPoint b) => new(a.X + b.X, a.Y + b.Y);
    public static MapPoint operator -(MapPoint a, MapPoint b) => new(a.X - b.X, a.Y - b.Y);
    public static MapPoint operator *(MapPoint a, double k) => new(a.X * k, a.Y * k);

    /// <summary>The length of this point taken as a vector.</summary>
    public double Length => Math.Sqrt(X * X + Y * Y);

    /// <summary>The straight-line distance to <paramref name="other"/>.</summary>
    public double DistanceTo(MapPoint other) => (this - other).Length;

    /// <summary>The 2D cross product (z of the 3D one). On the map (Y down) a positive value
    /// means <paramref name="b"/> turns clockwise from <paramref name="a"/>.</summary>
    public static double Cross(MapPoint a, MapPoint b) => a.X * b.Y - a.Y * b.X;

    public static double Dot(MapPoint a, MapPoint b) => a.X * b.X + a.Y * b.Y;

    /// <summary>This vector at length 1 (zero stays zero).</summary>
    public MapPoint Normalized()
    {
        var length = Length;
        return length < MapGeometry.Epsilon ? default : new MapPoint(X / length, Y / length);
    }

    /// <summary>The unit vector at <paramref name="degrees"/>: 0 points right (+X) and the angle
    /// grows clockwise on the map (towards +Y).</summary>
    public static MapPoint FromDegrees(double degrees, double length = 1)
    {
        var radians = degrees * Math.PI / 180;
        return new MapPoint(Math.Cos(radians) * length, Math.Sin(radians) * length);
    }

    /// <summary>The direction of this vector in degrees, as <see cref="FromDegrees"/> measures it
    /// (-180 to 180).</summary>
    public double Degrees => Math.Atan2(Y, X) * 180 / Math.PI;
}

/// <summary>
/// What a token takes up on the map: a circle of <see cref="SizeMeters"/> diameter around
/// <see cref="Center"/>, at <see cref="Elevation"/> meters above the ground. Elevation counts in
/// distance only; walls are taken to be taller than anything on the map.
/// </summary>
public readonly record struct MapFootprint(MapPoint Center, double SizeMeters = MapFootprint.HumanSize, double Elevation = 0)
{
    /// <summary>The footprint of a human-sized (Medium) token: 1 m across (<see cref="GameRules.MediumFootprintMeters"/>).</summary>
    public const double HumanSize = GameRules.MediumFootprintMeters;

    public double Radius => Math.Max(0, SizeMeters) / 2;
}
