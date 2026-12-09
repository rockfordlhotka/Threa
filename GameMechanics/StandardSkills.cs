using System.Collections.Generic;
using System.Linq;

namespace GameMechanics;

/// <summary>
/// The eight standard skills (GAME_RULES_SPECIFICATION.md "Core Attributes"), which every character
/// can use: at its level when learned, at level 0 (attribute - 5) when not.
/// </summary>
public static class StandardSkills
{
    /// <summary>
    /// The standard skills by name, with the attribute each uses (as the skill definitions,
    /// data/standard-skills.tsv, have them). The definitions win when the character has them.
    /// </summary>
    public static IReadOnlyList<(string Name, string PrimaryAttribute)> All { get; } =
    [
        ("Awareness", "ITT"),
        ("Bearing", "SOC"),
        ("Dodge", "DEX/ITT"),
        ("Drive", "WIL/END"),
        ("Focus", "WIL"),
        ("Influence", "PHY"),
        ("Physicality", "STR"),
        ("Reasoning", "INT"),
    ];

    /// <summary>
    /// Each standard skill as a skill check uses it (<see cref="SkillCheckContext.ForAnyone"/>):
    /// a learned or chip-granted one with its id and concentration, an unlearned one at level 0.
    /// </summary>
    public static IReadOnlyList<SkillCheckContext> CheckContexts(CharacterEdit character) =>
        All.Select(s => SkillCheckContext.ForAnyone(character, s.Name, s.PrimaryAttribute)).ToList();

    /// <summary>The Awareness skill as its tile checks it (<see cref="SkillCheckContext.ForAnyone"/>): what a Search rolls (stage 22).</summary>
    public static SkillCheckContext Awareness(CharacterEdit character) =>
        SkillCheckContext.ForAnyone(character, All[0].Name, All[0].PrimaryAttribute);
}
