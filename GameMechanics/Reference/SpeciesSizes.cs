using System;
using System.Collections.Generic;
using System.Linq;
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
    /// The sizes' names for people and agents: "Tiny, Small, Medium (or Normal), Large or Huge" (what
    /// <see cref="TryParseName"/> takes).
    /// </summary>
    public const string NameList = "Tiny, Small, Medium (or Normal), Large or Huge";

    /// <summary>
    /// The footprints, for descriptions that must be constants (the NPC agent's MCP tools): <see cref="FootprintMeters"/>
    /// written out (a test holds it to <see cref="FootprintListText"/>).
    /// </summary>
    public const string FootprintList = "Tiny 0.5 m, Small 0.75, Medium 1, Large 2, Huge 3";

    /// <summary>
    /// The target size TV modifiers against a ranged attack, for descriptions that must be constants:
    /// <see cref="RangeModifiers.GetSizeModifier"/> written out (a test holds it to <see cref="TvListText"/>).
    /// </summary>
    public const string TvList = "Tiny +2, Small +1, Large -1, Huge -2 TV";

    /// <summary>
    /// A size given by name: Tiny, Small, Normal or Medium, Large or Huge, any case, trimmed. Nothing else is a
    /// size (not a number, not "+1": <see cref="Enum.TryParse{TEnum}(string, bool, out TEnum)"/> would take those).
    /// </summary>
    public static bool TryParseName(string? text, out TargetSize size)
    {
        size = TargetSize.Normal;
        var name = text?.Trim();
        if (string.IsNullOrEmpty(name))
            return false;
        if (name.Equals("Medium", StringComparison.OrdinalIgnoreCase))
            return true;
        foreach (var candidate in All)
        {
            if (name.Equals(candidate.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                size = candidate;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// A stored size (<see cref="Threa.Dal.Dto.Species.Size"/>): a size's name (<see cref="TryParseName"/>).
    /// Null, empty or anything that isn't a size's name reads as Normal (species stored before sizes existed).
    /// </summary>
    public static TargetSize Parse(string? stored) =>
        TryParseName(stored, out var size) ? size : TargetSize.Normal;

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
    /// The footprint across of a token of this size, in meters (Rocky 2026-12-08; the
    /// <see cref="GameRules"/> footprint constants: Tiny 0.5, Small 0.75, Medium 1, Large 2, Huge 3).
    /// </summary>
    public static double FootprintMeters(TargetSize size) => size switch
    {
        TargetSize.Tiny => GameRules.TinyFootprintMeters,
        TargetSize.Small => GameRules.SmallFootprintMeters,
        TargetSize.Large => GameRules.LargeFootprintMeters,
        TargetSize.Huge => GameRules.HugeFootprintMeters,
        _ => GameRules.MediumFootprintMeters
    };

    /// <summary>A size as a picker shows it: "Large (2 m, -1 TV)".</summary>
    public static string Describe(TargetSize size)
    {
        var tv = RangeModifiers.GetSizeModifier(size);
        var meters = Meters(size);
        return tv == 0 ? $"{Name(size)} ({meters} m)" : $"{Name(size)} ({meters} m, {Signed(tv)} TV)";
    }

    /// <summary><see cref="FootprintList"/> as the rules give it now.</summary>
    public static string FootprintListText() =>
        string.Join(", ", All.Select((size, i) => i == 0 ? $"{Name(size)} {Meters(size)} m" : $"{Name(size)} {Meters(size)}"));

    /// <summary><see cref="TvList"/> as the rules give it now (Medium, 0, left out).</summary>
    public static string TvListText() =>
        string.Join(", ", All.Where(size => RangeModifiers.GetSizeModifier(size) != 0)
            .Select(size => $"{Name(size)} {Signed(RangeModifiers.GetSizeModifier(size))}")) + " TV";

    private static string Meters(TargetSize size) =>
        FootprintMeters(size).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    private static string Signed(int value) => value > 0 ? $"+{value}" : value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
