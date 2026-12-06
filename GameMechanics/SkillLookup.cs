using System;
using System.Collections.Generic;
using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics;

/// <summary>
/// A skill as an action uses it: the character's own skill, or the skill at level 0 when
/// they haven't learned it.
/// </summary>
/// <param name="Id">Skill id.</param>
/// <param name="Name">Skill name.</param>
/// <param name="AbilityScore">AS for the action.</param>
/// <param name="IsTrained">Whether the character has the skill.</param>
/// <param name="PrimaryAttribute">The attribute (or attributes, "DEX/ITT") the AS is from.</param>
public sealed record ResolvedSkill(string Id, string Name, int AbilityScore, bool IsTrained, string PrimaryAttribute = "");

/// <summary>
/// Finds the skills an action calls for (a weapon's related skill, Dodge, Shield, Armor).
/// Item templates name skills by id or by name, so both are matched. A skill the character
/// doesn't have is used at level 0: AS = attribute - 5 (GAME_RULES_SPECIFICATION.md
/// "Untrained Skills").
/// </summary>
public static class SkillLookup
{
    /// <summary>
    /// The character's skill, by id then by name (case-insensitive), or null.
    /// </summary>
    public static SkillEdit? Find(CharacterEdit character, string? idOrName)
    {
        if (string.IsNullOrWhiteSpace(idOrName))
            return null;
        return character.Skills.FirstOrDefault(s => s.Id.Equals(idOrName, StringComparison.OrdinalIgnoreCase))
            ?? character.Skills.FirstOrDefault(s => s.Name.Equals(idOrName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The skill for an action: the character's own, or, from <paramref name="definitions"/>
    /// (by default the ones the character was fetched with, <see cref="CharacterEdit.SkillDefinitions"/>),
    /// the skill at level 0. Null when the character doesn't have it and it isn't defined.
    /// </summary>
    public static ResolvedSkill? Resolve(CharacterEdit character, string? idOrName, IEnumerable<Skill>? definitions = null)
    {
        var skill = Find(character, idOrName);
        if (skill != null)
            return new ResolvedSkill(skill.Id, skill.Name, skill.AbilityScore, IsTrained: true, skill.PrimaryAttribute);

        var definition = FindDefinition(definitions ?? character.SkillDefinitions, idOrName);
        if (definition == null || string.IsNullOrWhiteSpace(definition.PrimaryAttribute))
            return null;
        return new ResolvedSkill(definition.Id, definition.Name,
            GetUntrainedAbilityScore(character, definition.Name, definition.PrimaryAttribute), IsTrained: false,
            definition.PrimaryAttribute);
    }

    /// <summary>
    /// AS of a skill the character hasn't learned: level 0 (attribute + 0 - 5), or the
    /// level of a loaded skill chip that grants it, with effect modifiers.
    /// </summary>
    public static int GetUntrainedAbilityScore(CharacterEdit character, string skillName, string primaryAttribute) =>
        GetAbilityScore(character, skillName, primaryAttribute, character.GetChipSkillLevelBonus(skillName, 0));

    /// <summary>
    /// AS of a skill granted only by a skill chip (the character hasn't learned it):
    /// attribute + chip level - 5, with effect modifiers (IMPLANTS_SYSTEM.md).
    /// </summary>
    public static int GetChipSkillAbilityScore(CharacterEdit character, Items.GrantedSkillInfo granted) =>
        GetAbilityScore(character, granted.SkillName, granted.PrimaryAttribute, granted.SkillLevel);

    /// <summary>
    /// AS = attribute + level - 5 + equipped items' skill bonus + effect modifiers, as
    /// <see cref="SkillEdit.AbilityScore"/> computes it for a learned skill.
    /// </summary>
    public static int GetAbilityScore(CharacterEdit character, string skillName, string primaryAttribute, int level)
    {
        int baseAS = level - 5 + character.GetSkillItemBonus(skillName) + SkillEdit.GetAttributeBase(character, primaryAttribute);
        return baseAS + character.Effects.GetAbilityScoreModifier(skillName, primaryAttribute, baseAS);
    }

    private static Skill? FindDefinition(IEnumerable<Skill>? definitions, string? idOrName)
    {
        if (definitions == null || string.IsNullOrWhiteSpace(idOrName))
            return null;
        var list = definitions as IReadOnlyCollection<Skill> ?? definitions.ToList();
        return list.FirstOrDefault(d => d.Id.Equals(idOrName, StringComparison.OrdinalIgnoreCase))
            ?? list.FirstOrDefault(d => d.Name.Equals(idOrName, StringComparison.OrdinalIgnoreCase));
    }
}
