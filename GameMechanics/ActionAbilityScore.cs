namespace GameMechanics;

/// <summary>
/// The ability score an action rolls with (design/ACTIONS.md "Apply Modifiers"), in one place.
/// </summary>
/// <remarks>
/// <para>The <b>skill AS</b> is <see cref="SkillEdit.AbilityScore"/>: attribute (with the low-pool
/// penalties) + skill level − 5 + equipped items' skill bonus + chip bonus + active effects (wounds
/// included). Nothing is added on top of it again.</para>
/// <para>An <b>action's AS</b> is the skill AS (or <see cref="ForAttribute"/> for an action with no
/// skill) + boost + <see cref="MultipleActionPenalty"/>. Read the penalty <b>before</b> counting the
/// action (<c>ActionsTakenThisRound += 1</c>), or the round's first action is penalized too.</para>
/// </remarks>
public static class ActionAbilityScore
{
    /// <summary>
    /// −1 when the character has already acted this round, else 0. Not cumulative: the 2nd, 3rd and
    /// later actions all take −1.
    /// </summary>
    public static int MultipleActionPenalty(CharacterEdit character) =>
        character.ActionPoints.ActionsTakenThisRound > 0 ? -1 : 0;

    /// <summary>
    /// The AS of an action that uses an attribute and no skill (skill level 0): the attribute, with
    /// the low-pool penalties, − 5, plus active effects (wounds included).
    /// </summary>
    public static int ForAttribute(CharacterEdit character, string attribute)
    {
        var baseAS = SkillEdit.GetAttributeBase(character, attribute) - 5;
        return baseAS + character.Effects.GetAbilityScoreModifier(string.Empty, attribute, baseAS);
    }
}
