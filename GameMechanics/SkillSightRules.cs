using System;
using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics;

/// <summary>
/// A skill's sight setting as checks read it (GAME_RULES_SPECIFICATION.md "Which Skills Light Affects";
/// design/BATTLE_MAP.md "Light in the rules (stage 16)"): the setting on the skill's definition (the GM's
/// skill editor), combat skills always Uses sight.
/// </summary>
public static class SkillSightRules
{
    /// <summary>The setting a check uses: combat skills count as Uses sight whatever the definition says.</summary>
    public static SkillSight Effective(SkillSight sight, SkillCategory category) =>
        category == SkillCategory.Combat ? SkillSight.UsesSight : sight;

    /// <summary>
    /// The sight setting of <paramref name="character"/>'s skill <paramref name="idOrName"/>: its definition's
    /// (<see cref="CharacterEdit.SkillDefinitions"/>, by id, else by name), else the default a skill of that id
    /// and category gets (<see cref="SkillSightDefaults"/>, for a character loaded without definitions).
    /// </summary>
    public static SkillSight Of(CharacterEdit character, string? idOrName, string? name, SkillCategory category)
    {
        var definitions = character.SkillDefinitions;
        var definition = (!string.IsNullOrEmpty(idOrName)
                ? definitions.FirstOrDefault(d => d.Id.Equals(idOrName, StringComparison.OrdinalIgnoreCase))
                : null)
            ?? (!string.IsNullOrEmpty(name)
                ? definitions.FirstOrDefault(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                : null);
        if (definition != null)
            return Effective(definition.Sight, definition.Category);
        return Effective(SkillSightDefaults.For(idOrName, name, category), category);
    }

    /// <summary>The setting's name in the GM's skill editor.</summary>
    public static string Label(SkillSight sight) => sight switch
    {
        SkillSight.UsesSight => "Uses sight",
        SkillSight.FineVisualWork => "Fine visual work",
        SkillSight.Reading => "Reading",
        SkillSight.Stealth => "Stealth",
        _ => "Not affected"
    };

    /// <summary>What the setting does, for the GM's skill editor.</summary>
    public static string Hint(SkillSight sight) => sight switch
    {
        SkillSight.UsesSight => "Noticing, aimed spells: -2 AS in dim light, -4 AS in the dark (the light on what is noticed).",
        SkillSight.FineVisualWork => "Close work (lockpicking, first aid, repair): -1 AS in dim light, -4 AS in the dark (the light where the character is).",
        SkillSight.Reading => "As fine visual work, and impossible in the dark.",
        SkillSight.Stealth => "Hiding, sneaking: +1 AS in dim light, +2 AS in the dark; -2 AS while carrying a lit light.",
        _ => "Light changes nothing."
    };
}
