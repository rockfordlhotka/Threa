using System;
using Threa.Dal.Dto;

namespace GameMechanics;

/// <summary>
/// The sight setting a skill gets when none was chosen for it (design/BATTLE_MAP.md "Built (stage 16)"; Rocky to
/// confirm): by the skill's id (the ones in data/skills.csv and data/standard-skills.tsv), else by its category
/// (Combat: uses sight; Crafting and Medical: fine visual work), else Not affected. Used for new skills (the GM's
/// skill editor, Threa.Admin's import) and characters loaded without definitions. Schema migration 19 keeps its own
/// frozen copy of this mapping, so changing it here doesn't change what that migration wrote.
/// </summary>
public static class SkillSightDefaults
{
    /// <summary>The sight setting a skill of this id, name and category gets by default.</summary>
    public static SkillSight For(string? id, string? name, SkillCategory category)
    {
        var key = (id ?? string.Empty).Trim().ToLowerInvariant();
        switch (key)
        {
            case "awareness":
            case "tracking":
                return SkillSight.UsesSight;
            case "hiding":
            case "silent-movement":
                return SkillSight.Stealth;
            case "lockpick":
            case "traps":
            case "cartography":
            case "first-aid":
            case "nursing":
            case "doctor":
                return SkillSight.FineVisualWork;
        }
        if (key.StartsWith("reading", StringComparison.Ordinal) || key.StartsWith("writing", StringComparison.Ordinal))
            return SkillSight.Reading;
        if (key.StartsWith("medical-", StringComparison.Ordinal))
            return SkillSight.FineVisualWork;
        return category switch
        {
            SkillCategory.Combat => SkillSight.UsesSight,
            SkillCategory.Crafting => SkillSight.FineVisualWork,
            SkillCategory.Medical => SkillSight.FineVisualWork,
            _ => SkillSight.NotAffected
        };
    }

    /// <summary>Gives <paramref name="skill"/> its default sight setting (a skill that is new to the database).</summary>
    public static Skill Apply(Skill skill)
    {
        skill.Sight = For(skill.Id, skill.Name, skill.Category);
        return skill;
    }
}
