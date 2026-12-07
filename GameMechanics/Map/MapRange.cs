using System;

namespace GameMechanics.Map;

/// <summary>
/// Distances on the map as Threa's range values (COMBAT_SYSTEM.md, MOVEMENT.md: Distance = Range²,
/// so Range 4 is 16 m). design/BATTLE_MAP.md "Range and reach".
/// </summary>
public static class MapRange
{
    // Floating-point slack, so 16.0000000001 m is still Range 4.
    private const double Slack = 1e-9;

    /// <summary>
    /// The range value of a distance for a weapon: √meters rounded **up** (Rocky 2026-12-06): a
    /// distance past a range value's meters is the next range value (17 m is Range 5, past a
    /// bow's Short Range of 4). 0 for no distance (or an unknown one, NaN). <see cref="Actions.Movement.MetersToRange"/>
    /// rounds down; this is the weapon conversion.
    /// </summary>
    public static int RangeValue(double meters)
    {
        if (double.IsNaN(meters) || meters <= Slack)
            return 0;
        var range = Math.Ceiling(Math.Sqrt(meters) - Slack);
        return range >= int.MaxValue ? int.MaxValue : (int)range;
    }

    /// <summary>The meters a range value covers (Range²).</summary>
    public static double Meters(int rangeValue) => rangeValue <= 0 ? 0 : (double)rangeValue * rangeValue;
}
