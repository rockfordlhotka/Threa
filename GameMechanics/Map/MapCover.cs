using System;
using GameMechanics.Combat;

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
}
