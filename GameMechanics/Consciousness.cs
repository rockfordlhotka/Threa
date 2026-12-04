using System;
using System.Collections.Generic;
using Threa.Dal.Dto;

namespace GameMechanics;

/// <summary>What the end-of-round consciousness check did.</summary>
public enum ConsciousnessChange
{
    /// <summary>Nothing changed (stayed conscious, or stayed out).</summary>
    None,
    /// <summary>The character passed out.</summary>
    PassedOut,
    /// <summary>The character came to.</summary>
    CameTo
}

/// <summary>
/// The result of the end-of-round consciousness check.
/// </summary>
/// <param name="Change">What changed.</param>
/// <param name="TV">The Focus roll's TV, or null if no roll was made.</param>
/// <param name="AbilityScore">The character's Focus AS, when rolled.</param>
/// <param name="Roll">The 4dF+ roll, when rolled.</param>
public sealed record ConsciousnessResult(ConsciousnessChange Change, int? TV = null, int AbilityScore = 0, int Roll = 0)
{
    /// <summary>Nothing to check (healthy and awake).</summary>
    public static readonly ConsciousnessResult Unchanged = new(ConsciousnessChange.None);

    /// <summary>A line for the activity log, or null when nothing changed.</summary>
    public string? Describe(string characterName)
    {
        var roll = TV is { } tv ? $" (Focus {AbilityScore} + {Roll} = {AbilityScore + Roll} vs TV {tv})" : "";
        return Change switch
        {
            ConsciousnessChange.PassedOut => $"{characterName} passes out{roll}",
            ConsciousnessChange.CameTo => $"{characterName} comes to{roll}",
            _ => null
        };
    }
}

/// <summary>
/// Passing out and coming to at low FAT or VIT (GAME_RULES_SPECIFICATION.md, "Low fatigue
/// effects" and "Low vitality effects"), checked at the end of each round:
/// <list type="bullet">
/// <item>FAT 0 or VIT 1 (or less): the character passes out, with no roll.</item>
/// <item>FAT 3 / 2 / 1 needs Focus vs TV 5 / 7 / 12 to stay conscious, VIT 3 / 2 needs TV 7 / 12;
/// with both low, one roll against the higher TV. A failed roll: the character passes out.</item>
/// <item>A passed-out character comes to once FAT and VIT are both 4 or more; until then, a
/// successful Focus roll at the same TV brings them round (none possible at FAT 0 or VIT 1).</item>
/// <item>A character the GM knocked out (<see cref="CharacterEdit.PassedOutByGm"/>) stays out until
/// the GM brings them round: none of the above wakes them.</item>
/// </list>
/// A passed-out character can't act (<see cref="CharacterEdit.CanAct"/>). The GM can also set or
/// clear it at any time (<see cref="GamePlay.PassedOutSetter"/>).
/// </summary>
public static class Consciousness
{
    /// <summary>Name of the skill rolled.</summary>
    public const string SkillName = "Focus";

    /// <summary>Focus's attribute (WIL), for a character who hasn't learned the skill.</summary>
    public const string FocusAttribute = "WIL";

    /// <summary>TV to stay conscious (or come to) at this FAT, or null if no roll is needed.</summary>
    public static int? TVForFatigue(int fat) => fat switch
    {
        3 => 5,
        2 => 7,
        1 => 12,
        _ => null
    };

    /// <summary>TV to stay conscious (or come to) at this VIT, or null if no roll is needed.</summary>
    public static int? TVForVitality(int vit) => vit switch
    {
        3 => 7,
        2 => 12,
        _ => null
    };

    /// <summary>
    /// TV of the Focus roll the character's FAT and VIT call for (the higher of the two), or
    /// null if neither is low enough to need one.
    /// </summary>
    public static int? RequiredTV(CharacterEdit character)
    {
        var fat = TVForFatigue(character.Fatigue.Value);
        var vit = TVForVitality(character.Vitality.Value);
        return fat is null ? vit : vit is null ? fat : Math.Max(fat.Value, vit.Value);
    }

    /// <summary>Whether FAT or VIT is so low that the character is out with no roll (FAT 0, VIT 1).</summary>
    public static bool IsKnockedOut(CharacterEdit character) =>
        character.Fatigue.Value <= 0 || character.Vitality.Value <= 1;

    /// <summary>
    /// The end-of-round check: may pass the character out, or bring them round. Call after the
    /// round's pending damage and healing have been applied.
    /// </summary>
    public static ConsciousnessResult EndOfRound(CharacterEdit character, IDiceRoller dice,
        IEnumerable<Skill>? skillDefinitions = null)
    {
        if (!character.IsPassedOut)
        {
            if (IsKnockedOut(character))
                return PassOut(character, new ConsciousnessResult(ConsciousnessChange.PassedOut));
            if (RequiredTV(character) is not { } tv)
                return ConsciousnessResult.Unchanged;
            var (focusAS, roll) = RollFocus(character, dice, skillDefinitions);
            return focusAS + roll >= tv
                ? ConsciousnessResult.Unchanged
                : PassOut(character, new ConsciousnessResult(ConsciousnessChange.PassedOut, tv, focusAS, roll));
        }

        if (character.PassedOutByGm || IsKnockedOut(character))
            return ConsciousnessResult.Unchanged;
        if (RequiredTV(character) is not { } comeToTV)
            return ComeTo(character, new ConsciousnessResult(ConsciousnessChange.CameTo));
        var (asNow, rolled) = RollFocus(character, dice, skillDefinitions);
        return asNow + rolled >= comeToTV
            ? ComeTo(character, new ConsciousnessResult(ConsciousnessChange.CameTo, comeToTV, asNow, rolled))
            : ConsciousnessResult.Unchanged;
    }

    private static ConsciousnessResult PassOut(CharacterEdit character, ConsciousnessResult result)
    {
        character.IsPassedOut = true;
        character.PassedOutByGm = false;
        return result;
    }

    private static ConsciousnessResult ComeTo(CharacterEdit character, ConsciousnessResult result)
    {
        character.IsPassedOut = false;
        character.PassedOutByGm = false;
        return result;
    }

    /// <summary>
    /// The character's Focus AS with its low-pool penalties; level 0 (WIL - 5) if it hasn't
    /// learned Focus. Used for staying conscious and for concentration checks.
    /// </summary>
    public static int FocusAbilityScore(CharacterEdit character, IEnumerable<Skill>? skillDefinitions = null) =>
        SkillLookup.Resolve(character, SkillName, skillDefinitions)?.AbilityScore
            ?? SkillLookup.GetUntrainedAbilityScore(character, SkillName, FocusAttribute);

    private static (int AbilityScore, int Roll) RollFocus(CharacterEdit character, IDiceRoller dice,
        IEnumerable<Skill>? skillDefinitions) =>
        (FocusAbilityScore(character, skillDefinitions), dice.Roll4dFPlus());
}
