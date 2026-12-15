using System;
using System.Collections.Generic;
using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics.Powers;

/// <summary>
/// A target's resistance to a power (design/POWERS.md "Built (stage 5b)", decision 55): a power whose check is against
/// the target's resistance is cast against its casting TV, then the target rolls what it resists with (an attribute
/// such as <c>WIL</c>, or a skill) and SV = the cast's total - that roll, as a defense is.
/// </summary>
public static class PowerResistance
{
    /// <summary>
    /// Whether <paramref name="resistWith"/> names an attribute or a skill in <paramref name="definitions"/> (by id or
    /// name): a power resisted with anything else is refused when cast, so a typo never quietly resists at AS 0.
    /// </summary>
    public static bool IsKnown(string? resistWith, IEnumerable<Skill> definitions)
    {
        var code = resistWith?.Trim();
        if (string.IsNullOrEmpty(code))
            return false;
        return Skills.AttributeValidationRule.ValidAttributes.Any(a => a.Equals(code, StringComparison.OrdinalIgnoreCase))
            || definitions.Any(d => d.Id.Equals(code, StringComparison.OrdinalIgnoreCase)
                || d.Name.Equals(code, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The target's AS with <paramref name="resistWith"/> and how it reads: an attribute by its code
    /// (<see cref="ActionAbilityScore.ForAttribute"/>, attribute - 5 with effects), else a skill by id or name (its AS, or
    /// level 0 when the target doesn't have it, <see cref="SkillLookup.Resolve"/>). A skill nobody defines (casting refuses
    /// one, <see cref="IsKnown"/>) resists at AS 0.
    /// </summary>
    public static (int AbilityScore, string Name) AbilityScore(CharacterEdit target, string resistWith)
    {
        var code = resistWith.Trim();
        if (Skills.AttributeValidationRule.ValidAttributes.FirstOrDefault(a => a.Equals(code, StringComparison.OrdinalIgnoreCase))
            is { } attribute)
            return (ActionAbilityScore.ForAttribute(target, attribute), attribute);
        if (SkillLookup.Resolve(target, code) is { } skill)
            return (skill.AbilityScore, skill.Name);
        return (0, code);
    }
}
