namespace Threa.Dal.Dto;

/// <summary>
/// A character's pool of a resource its powers spend (design/POWERS.md "Pools", stage 2): mana of one school
/// first. Saved with the character. Its max isn't stored: it is the level of <see cref="MaxSkillId"/> (a school's
/// mana skill), so it follows the skill.
/// </summary>
public class CharacterPool
{
    /// <summary>The pool's kind, as GameMechanics' PowerPools names it ("mana:fire").</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>How much is in it.</summary>
    public int Current { get; set; }

    /// <summary>The skill whose level is the pool's max (the school's mana skill).</summary>
    public string MaxSkillId { get; set; } = string.Empty;
}
