using System;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// Noticing at range (GAME_RULES_SPECIFICATION.md "Noticing at Range"; design/BATTLE_MAP.md "Far sight"; Rocky
/// 2026-12-07: "like in real life, it is hard to see still things at 200 m, though motion makes a thing easier
/// to see"): the AS modifier for noticing something by sight at a distance. Pure; stage 16 adds it to the light
/// modifier (noticing -2 dim, -4 dark) in skill checks and the NPC agent's <c>get_surroundings</c>.
/// <list type="bullet">
/// <item>-1 AS per doubling of the distance past <see cref="FreeMeters"/>: -floor(log2(d / 25)) for d past 25 m
/// (under 50 m 0, 50 m -1, 100 m -2, 200 m -3, 400 m -4, 800 m -5);</item>
/// <item>a target that moved this round: half that, rounded toward 0 (100 m -1, 200 m -1, 400 m -2, 800 m -2);</item>
/// <item>far sight divides the distance by its magnification when the target is in its cone (7× binoculars: a
/// still person at 200 m counts as 28.6 m: 0).</item>
/// </list>
/// </summary>
public static class MapNoticing
{
    /// <summary>Up to this distance (meters) range doesn't make things harder to notice (<see cref="GameRules.NoticingFreeMeters"/>).</summary>
    public const double FreeMeters = GameRules.NoticingFreeMeters;

    // A distance this many doublings out is far beyond any map (and the loop's end)
    private const int MaxDoublings = 60;

    /// <summary>
    /// The noticing modifier (0 or less) for something <paramref name="meters"/> away (edge to edge), that
    /// moved this round or not, seen through <paramref name="magnification"/> (1: the naked eye).
    /// </summary>
    public static int RangeModifier(double meters, bool moved = false, double magnification = 1)
    {
        var doublings = Doublings(EffectiveMeters(meters, magnification));
        // Integer division rounds toward 0: -3 / 2 = -1
        return moved ? -doublings / 2 : -doublings;
    }

    /// <summary>The distance it counts as: <paramref name="meters"/> divided by <paramref name="magnification"/> (at least 1).</summary>
    public static double EffectiveMeters(double meters, double magnification = 1) =>
        Math.Max(0, double.IsFinite(meters) ? meters : double.MaxValue) / (double.IsFinite(magnification) && magnification > 1 ? magnification : 1);

    /// <summary>Whole doublings of the distance past <see cref="FreeMeters"/>: floor(log2(d / 25)), 0 under 50 m.</summary>
    public static int Doublings(double meters)
    {
        var doublings = 0;
        // Counted, not by Math.Log2: 50 m is exactly one doubling, whatever the floating point says
        for (var threshold = 2 * FreeMeters; meters >= threshold - 1e-9 && doublings < MaxDoublings; threshold *= 2)
            doublings++;
        return doublings;
    }

    /// <summary>
    /// The noticing modifier for <paramref name="viewer"/>'s character noticing <paramref name="target"/> on a
    /// scene with <paramref name="metersPerSquare"/>: the distance edge to edge, whether the target moved this
    /// round (<see cref="MapMovement.IsMoving"/>) and the viewer's far sight toward it
    /// (<see cref="MapSenses.MagnificationToward"/>: only when the target is in its cone, aimed by its facing).
    /// What stage 16 wires into skill checks and <c>get_surroundings</c>.
    /// </summary>
    public static int ModifierFor(SceneTokenDto viewer, SceneTokenDto target, double metersPerSquare)
    {
        var from = MapQueries.Footprint(viewer, metersPerSquare);
        var to = MapQueries.Footprint(target, metersPerSquare);
        return RangeModifier(MapGeometry.Distance(from, to), MapMovement.IsMoving(target.MovedThisRound),
            MagnificationToward(viewer, target, metersPerSquare));
    }

    /// <summary>
    /// How many times nearer <paramref name="target"/> looks to <paramref name="viewer"/>'s character: its far
    /// sight's magnification when the target's middle is in a far-sight cone (aimed by the viewer's facing), else 1.
    /// </summary>
    public static double MagnificationToward(SceneTokenDto viewer, SceneTokenDto target, double metersPerSquare) =>
        MapSenses.Of(viewer).MagnificationToward(
            new MapPoint(viewer.X * metersPerSquare, viewer.Y * metersPerSquare),
            new MapPoint(target.X * metersPerSquare, target.Y * metersPerSquare));
}
