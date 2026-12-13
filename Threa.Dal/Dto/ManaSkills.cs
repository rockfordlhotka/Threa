namespace Threa.Dal.Dto;

/// <summary>
/// A school's mana gathering skill (design/POWERS.md decisions 13 and 15): its level is the school's max mana,
/// and it's rolled to gather mana. The one place such a skill is made, for the seed (migration 26) and for a
/// school the GM adds.
/// </summary>
public static class ManaSkills
{
    /// <summary>A GM-added school's mana skill attribute until the GM changes it.</summary>
    public const string DefaultAttribute = "WIL";

    /// <summary>The skill id a school's mana skill gets when the school names none.</summary>
    public static string IdFor(string schoolId) => $"{schoolId}-mana";

    /// <summary>
    /// The Mana category, a magic skill at the Mana Recovery difficulty (SKILL_PROGRESSION.md: typical 6), read on
    /// the Mana Recovery table against TV 6. (Threa.Dal can't reach GameMechanics' GameRules, so the numbers are
    /// written here: the difficulties are SKILL_PROGRESSION.md's, the TV the old mana recovery doc's.)
    /// </summary>
    public static Skill Create(string skillId, string schoolName, string primaryAttribute) => new()
    {
        Id = skillId,
        Name = $"{schoolName} Mana",
        Description = $"Gathering {schoolName} mana. Its level is the most {schoolName} mana you can hold.",
        Category = SkillCategory.Mana,
        IsMagic = true,
        Trained = 6,
        Untrained = 9,
        PrimaryAttribute = primaryAttribute,
        TargetValueType = TargetValueType.Fixed,
        DefaultTV = 6,
        ResultTable = ResultTableType.ManaRecovery
    };
}
