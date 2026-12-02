using System;
using System.Collections.Generic;
using Threa.Dal.Dto;

namespace GameMechanics;

/// <summary>
/// A Focus roll a character at low FAT or VIT had to make to act.
/// </summary>
/// <param name="TV">The target value (the higher of the FAT and VIT requirements).</param>
/// <param name="AbilityScore">The character's Focus AS.</param>
/// <param name="Roll">The 4dF+ roll.</param>
public sealed record FocusCheckResult(int TV, int AbilityScore, int Roll)
{
    /// <summary>Action value: Focus AS + roll.</summary>
    public int AV => AbilityScore + Roll;

    /// <summary>Whether the roll met the TV.</summary>
    public bool Success => AV >= TV;

    /// <summary>One line for a result display or the activity log.</summary>
    public string Describe(string characterName) => Success
        ? $"{characterName} pushes through (Focus {AbilityScore} + {Roll} = {AV} vs TV {TV})"
        : $"{characterName} fails the Focus roll to act (Focus {AbilityScore} + {Roll} = {AV} vs TV {TV}); the action fails, its cost is spent";
}

/// <summary>
/// The Focus roll to act at low FAT or VIT (GAME_RULES_SPECIFICATION.md, "Low fatigue effects"
/// and "Low vitality effects"): FAT 3 / 2 / 1 needs Focus vs TV 5 / 7 / 12, VIT 3 / 2 needs
/// TV 7 / 12. With both low, one roll against the higher TV. A failed roll means the action
/// fails, but its cost is still spent and it still counts as the round's action.
/// </summary>
public static class FocusToAct
{
    /// <summary>Name of the skill rolled.</summary>
    public const string SkillName = "Focus";

    /// <summary>Focus's attribute (WIL), for a character who hasn't learned the skill.</summary>
    public const string FocusAttribute = "WIL";

    /// <summary>TV the character must make with Focus to act at this FAT, or null if none.</summary>
    public static int? RequiredForFatigue(int fat) => fat switch
    {
        3 => 5,
        2 => 7,
        1 => 12,
        _ => null
    };

    /// <summary>TV the character must make with Focus to act at this VIT, or null if none.</summary>
    public static int? RequiredForVitality(int vit) => vit switch
    {
        3 => 7,
        2 => 12,
        _ => null
    };

    /// <summary>
    /// TV of the Focus roll the character needs to act now, or null if they don't need one.
    /// Read it before paying the action's cost (like the action's AS).
    /// </summary>
    public static int? RequiredTV(CharacterEdit character)
    {
        var fat = RequiredForFatigue(character.Fatigue.Value);
        var vit = RequiredForVitality(character.Vitality.Value);
        return fat is null ? vit : vit is null ? fat : Math.Max(fat.Value, vit.Value);
    }

    /// <summary>
    /// Rolls Focus against <paramref name="tv"/>. The Focus AS is the character's (at level 0,
    /// WIL - 5, if they haven't learned it), low-pool attribute penalties included.
    /// </summary>
    public static FocusCheckResult Roll(CharacterEdit character, int tv, IDiceRoller dice,
        IEnumerable<Skill>? skillDefinitions = null)
    {
        int focusAS = SkillLookup.Resolve(character, SkillName, skillDefinitions)?.AbilityScore
            ?? SkillLookup.GetUntrainedAbilityScore(character, SkillName, FocusAttribute);
        return new FocusCheckResult(tv, focusAS, dice.Roll4dFPlus());
    }
}

/// <summary>
/// The start of an action (<see cref="ActionPoints.StartAction"/>): its cost was paid and, at
/// low FAT or VIT, a Focus roll made. If <see cref="Succeeded"/> is false the action fails.
/// </summary>
public sealed class ActionAttempt
{
    /// <summary>The Focus roll, or null when none was needed.</summary>
    public FocusCheckResult? Focus { get; init; }

    /// <summary>Whether the character gets to act (no Focus roll needed, or it succeeded).</summary>
    public bool Succeeded => Focus?.Success ?? true;
}
