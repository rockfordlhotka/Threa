using System;

namespace Threa.Dal.Dto;

/// <summary>
/// How much a skill depends on sight, so how light changes a check with it (GAME_RULES_SPECIFICATION.md
/// "Light and Darkness" "Which Skills Light Affects"; design/BATTLE_MAP.md "Light in the rules (stage 16)").
/// A setting on the skill's definition that the GM can change (not a list in the rules). Combat skills
/// always count as <see cref="UsesSight"/>.
/// </summary>
public enum SkillSight
{
    /// <summary>Most physical, mental and social skills: light changes nothing.</summary>
    NotAffected = 0,

    /// <summary>Noticing (Awareness), aimed spells, attacks: -2 AS dim, -4 AS dark (the light on what is noticed).</summary>
    UsesSight = 1,

    /// <summary>Close work (lockpicking, first aid, repair, forgery): -1 AS dim, -4 AS dark (the light where the actor is).</summary>
    FineVisualWork = 2,

    /// <summary>Reading (and writing): fine visual work, and impossible in the dark.</summary>
    Reading = 3,

    /// <summary>Hiding and sneaking: +1 AS dim, +2 AS dark at the character, or -2 AS while it carries a lit light.</summary>
    Stealth = 4
}

/// <summary>
/// The sight settings existing skills get (schema migration 19; Rocky to confirm, design/BATTLE_MAP.md "Built
/// (stage 16)"): by the skill's id (the ones in data/skills.csv and data/standard-skills.tsv), else by its
/// category (Combat: uses sight; Crafting and Medical: fine visual work), else Not affected.
/// </summary>
public static class SkillSightDefaults
{
    /// <summary>The sight setting a skill gets when none was chosen for it.</summary>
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
}
