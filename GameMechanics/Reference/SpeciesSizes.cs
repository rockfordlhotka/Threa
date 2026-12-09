using System;
using System.Collections.Generic;
using GameMechanics.Combat;

namespace GameMechanics.Reference;

/// <summary>
/// A species' size (design/BATTLE_MAP.md "Decisions on #293", "Token size"; Rocky 2026-12-08): the rules'
/// <see cref="TargetSize"/>, Medium (<see cref="TargetSize.Normal"/>) by default, set in the species editor.
/// It gives a character's token its footprint on the battle map (<see cref="FootprintMeters"/>) and the
/// target size TV modifier against a ranged attack on the character (<see cref="RangeModifiers.GetSizeModifier"/>,
/// filled in by <see cref="DefenseOptions"/>).
/// </summary>
public static class SpeciesSizes
{
    /// <summary>The sizes, smallest first, for pickers.</summary>
    public static IReadOnlyList<TargetSize> All { get; } =
        [TargetSize.Tiny, TargetSize.Small, TargetSize.Normal, TargetSize.Large, TargetSize.Huge];

    /// <summary>
    /// A stored size (<see cref="Threa.Dal.Dto.Species.Size"/>): a size's name, any case, "Medium" for Normal.
    /// Null, empty or a name that isn't a size reads as Normal (species stored before sizes existed).
    /// </summary>
    public static TargetSize Parse(string? stored)
    {
        var text = stored?.Trim();
        if (string.IsNullOrEmpty(text))
            return TargetSize.Normal;
        if (text.Equals("Medium", StringComparison.OrdinalIgnoreCase))
            return TargetSize.Normal;
        // Names only: a number isn't a size
        return !char.IsDigit(text[0]) && text[0] != '-' && Enum.TryParse<TargetSize>(text, ignoreCase: true, out var size)
            && Enum.IsDefined(size)
            ? size
            : TargetSize.Normal;
    }

    /// <summary>How a size is stored (its name).</summary>
    public static string Store(TargetSize size) => (Enum.IsDefined(size) ? size : TargetSize.Normal).ToString();

    /// <summary>A size's name as people read it: Normal is "Medium".</summary>
    public static string Name(TargetSize size) => size switch
    {
        TargetSize.Tiny => "Tiny",
        TargetSize.Small => "Small",
        TargetSize.Large => "Large",
        TargetSize.Huge => "Huge",
        _ => "Medium"
    };

    /// <summary>
    /// The footprint across of a token of this size, in meters (Rocky 2026-12-08): Tiny 0.5, Small 0.75,
    /// Medium 1, Large 2, Huge 3.
    /// </summary>
    public static double FootprintMeters(TargetSize size) => size switch
    {
        TargetSize.Tiny => 0.5,
        TargetSize.Small => 0.75,
        TargetSize.Large => 2.0,
        TargetSize.Huge => 3.0,
        _ => 1.0
    };

    /// <summary>A size as a picker shows it: "Large (2 m, -1 TV)".</summary>
    public static string Describe(TargetSize size)
    {
        var tv = RangeModifiers.GetSizeModifier(size);
        var meters = FootprintMeters(size).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        return tv == 0 ? $"{Name(size)} ({meters} m)" : $"{Name(size)} ({meters} m, {(tv > 0 ? "+" : "")}{tv} TV)";
    }
}
