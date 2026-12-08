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
