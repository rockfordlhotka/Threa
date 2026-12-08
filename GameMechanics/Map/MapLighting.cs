using System;
using System.Collections.Generic;
using System.Linq;

namespace GameMechanics.Map;

/// <summary>How much light falls on a point. What it does to an action isn't decided yet
/// (design/BATTLE_MAP.md "Rules gaps"): the map only reports it.</summary>
public enum LightLevel
{
    Dark,
    Dim,
    Bright
}

/// <summary>
/// A light source (design/BATTLE_MAP.md "Model"): bright out to <see cref="BrightRadius"/>, dim
/// beyond it out to <see cref="DimRadius"/>, in a cone <see cref="AngleDegrees"/> wide pointing at
/// <see cref="RotationDegrees"/> (360 lights all round).
/// </summary>
public sealed record MapLight(MapPoint Position, double BrightRadius, double DimRadius)
{
    public string Id { get; init; } = "";
    public double AngleDegrees { get; init; } = 360;
    public double RotationDegrees { get; init; }

    /// <summary>Whether walls that restrict light stop it (a light can be set to ignore them).</summary>
    public bool BlockedByWalls { get; init; } = true;

    public bool On { get; init; } = true;

    /// <summary>The light's color as 6 hex digits (RRGGBB), for drawing only.</summary>
    public string? Color { get; init; }

    /// <summary>Fire: drawn flickering (for drawing only; the light it gives doesn't change).</summary>
    public bool Flicker { get; init; }

    /// <summary>How far the light reaches at all: the larger of the two radii.</summary>
    public double Reach => Math.Max(BrightRadius, DimRadius);
}

/// <summary>
/// Light on the map: the scene's ambient light plus the lights that reach a point.
/// </summary>
public static class MapLighting
{
    /// <summary>Ambient light at or above this (0 dark to 1 daylight) is bright.</summary>
    public const double AmbientBright = 0.75;

    /// <summary>Ambient light at or above this, and below <see cref="AmbientBright"/>, is dim.</summary>
    public const double AmbientDim = 0.25;

    /// <summary>The light level the scene's ambient light gives everywhere.</summary>
    public static LightLevel Ambient(double ambientLight) =>
        ambientLight >= AmbientBright ? LightLevel.Bright
        : ambientLight >= AmbientDim ? LightLevel.Dim
        : LightLevel.Dark;

    /// <summary>
    /// The light at <paramref name="point"/>: the brighter of the ambient light and every light that
    /// is on and reaches it (within its radius and cone, and not stopped by a wall that restricts
    /// light, unless the light ignores walls).
    /// </summary>
    public static LightLevel LightAt(
        MapPoint point, double ambientLight, IEnumerable<MapLight> lights, IEnumerable<MapWall> walls)
    {
        var level = Ambient(ambientLight);
        if (level == LightLevel.Bright)
            return level;
        var wallList = walls as IReadOnlyList<MapWall> ?? walls.ToList();
        foreach (var light in lights)
        {
            var from = LightFrom(light, point, wallList);
            if (from > level)
                level = from;
            if (level == LightLevel.Bright)
                break;
        }
        return level;
    }

    /// <summary>The light <paramref name="light"/> alone gives <paramref name="point"/>.</summary>
    public static LightLevel LightFrom(MapLight light, MapPoint point, IEnumerable<MapWall> walls)
    {
        if (!light.On)
            return LightLevel.Dark;
        var distance = light.Position.DistanceTo(point);
        if (distance > light.Reach + MapGeometry.Epsilon)
            return LightLevel.Dark;
        if (!InCone(light, point))
            return LightLevel.Dark;
        if (light.BlockedByWalls && !MapGeometry.IsClear(light.Position, point, walls, WallSense.Light))
            return LightLevel.Dark;
        return light.BrightRadius > MapGeometry.Epsilon && distance <= light.BrightRadius + MapGeometry.Epsilon ? LightLevel.Bright : LightLevel.Dim;
    }

    internal static bool InCone(MapLight light, MapPoint point)
    {
        if (light.AngleDegrees >= 360)
            return true;
        var toPoint = point - light.Position;
        if (toPoint.Length < MapGeometry.Epsilon)
            return true;
        var difference = Math.Abs(toPoint.Degrees - light.RotationDegrees) % 360;
        if (difference > 180)
            difference = 360 - difference;
        return difference <= Math.Max(0, light.AngleDegrees) / 2 + 1e-9;
    }
}
