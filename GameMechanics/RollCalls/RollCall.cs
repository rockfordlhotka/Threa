using System;
using System.Collections.Generic;
using System.Linq;
using GameMechanics.Actions;
using Threa.Dal.Dto;

namespace GameMechanics.RollCalls;

/// <summary>Where a character stands in a call for a roll (design/CALLED_ROLLS.md).</summary>
public enum RollCallAnswerStatus
{
    /// <summary>Asked, not answered yet.</summary>
    Waiting,
    /// <summary>Rolled (by the player, the GM or the NPC's agent).</summary>
    Rolled,
    /// <summary>Not rolled: dead, passed out, or the skill needs concentration for this character.</summary>
    Skipped,
    /// <summary>The GM closed the call before an answer came.</summary>
    NoAnswer,
    /// <summary>The GM cancelled the call before an answer came.</summary>
    Cancelled
}

/// <summary>Who made a called roll.</summary>
public enum RollCallRoller
{
    Player,
    GameMaster,
    Agent
}

/// <summary>
/// What a call asks for: a skill (by name, rolled by each character as <see cref="SkillCheckContext.ForAnyone"/>
/// gives it) or an attribute (<see cref="ActionAbilityScore.ForAttribute"/>).
/// </summary>
/// <param name="Name">The skill's name, or the attribute's code (STR, DEX, ...).</param>
/// <param name="PrimaryAttribute">The skill's attribute (for a level-0 roll), or the attribute's code.</param>
/// <param name="ResultTable">How the SV reads (the skill definition's result table; General for an attribute).</param>
public sealed record RollCallSubject(string Name, string PrimaryAttribute, bool IsAttribute,
    ResultTableType ResultTable = ResultTableType.General)
{
    /// <summary>The attributes a call can ask for, by code, with their names.</summary>
    public static IReadOnlyList<(string Code, string Label)> Attributes { get; } =
    [
        ("STR", "Strength"),
        ("DEX", "Dexterity"),
        ("END", "Endurance"),
        ("INT", "Intelligence"),
        ("ITT", "Intuition"),
        ("WIL", "Willpower"),
        ("PHY", "Physical beauty"),
        ("SOC", "Social standing")
    ];

    /// <summary>An attribute by its code (STR, DEX, ...), or null.</summary>
    public static RollCallSubject? ForAttribute(string code)
    {
        var match = Attributes.FirstOrDefault(a => a.Code.Equals(code, StringComparison.OrdinalIgnoreCase));
        return match.Code == null ? null : new RollCallSubject(match.Code, match.Code, IsAttribute: true);
    }

    /// <summary>How the call names it: the skill's name, or "Strength (STR)".</summary>
    public string DisplayName => IsAttribute
        ? $"{Attributes.FirstOrDefault(a => a.Code == Name).Label ?? Name} ({Name})"
        : Name;
}

/// <summary>
/// A called roll as rolled: <c>AS + boost + 4dF+</c> vs the TV (no multiple-action penalty: it isn't an action).
/// </summary>
/// <param name="AbilityScore">The character's AS for the skill or attribute (wounds and effects included).</param>
/// <param name="Dice">The 4dF+ roll.</param>
/// <param name="TargetValue">The TV, or null when the call has none (or it is hidden from whoever reads this).</param>
public sealed record CalledRoll(int AbilityScore, int BoostAP, int BoostFAT, int Dice, int? TargetValue,
    ResultTableType ResultTable = ResultTableType.General)
{
    /// <summary>+1 AS per AP or FAT spent on the boost.</summary>
    public int Boost => BoostAP + BoostFAT;

    /// <summary>The roll's total (the AV).</summary>
    public int Total => AbilityScore + Boost + Dice;

    /// <summary>Total − TV, or null without a TV.</summary>
    public int? SuccessValue => TargetValue is int tv ? Total - tv : null;

    /// <summary>What the SV means on the skill's result table, or null without a TV.</summary>
    public ResultInterpretation? Result => SuccessValue is int sv ? ResultTables.GetResult(sv, ResultTable) : null;

    /// <summary>The roll without its TV (a hidden TV, as players see it).</summary>
    public CalledRoll WithoutTargetValue() => this with { TargetValue = null };

    /// <summary>"AS 11 + 2 boost + 4dF+ (+1) = 14", then " vs TV 8 → SV +6 (Success)" when there's a TV.</summary>
    public string Describe()
    {
        string text = $"AS {AbilityScore}{(Boost > 0 ? $" + {Boost} boost" : "")} + 4dF+ ({Dice:+0;-0;+0}) = {Total}";
        if (SuccessValue is int sv)
            text += $" vs TV {TargetValue} → SV {sv:+0;-0;0} ({Result!.Label})";
        return text;
    }
}

/// <summary>One character's place in a call.</summary>
/// <param name="PlayerId">The character's owner (a player's character is answered by that player).</param>
/// <param name="HiddenFromPlayers">An NPC the players can't see (<see cref="Messaging.ActivityLogVisibility"/>).</param>
/// <param name="Reason">Why it was skipped.</param>
public sealed record RollCallAnswer(
    int CharacterId,
    string CharacterName,
    int PlayerId,
    bool IsNpc,
    bool HiddenFromPlayers,
    RollCallAnswerStatus Status,
    CalledRoll? Roll = null,
    RollCallRoller? RolledBy = null,
    string? Reason = null);

/// <summary>
/// The GM's call for a roll at a table (design/CALLED_ROLLS.md), as <see cref="RollCallTracker"/> holds it.
/// </summary>
/// <param name="TargetValue">The TV, or null: the GM judges the total.</param>
/// <param name="HideTargetValue">Players don't see the TV, and only the GM sees the SV.</param>
/// <param name="Note">The GM's words to the players, shown with the call.</param>
/// <param name="CalledAtRound">The table's round when the call was made.</param>
/// <param name="IsClosed">No more answers are taken (everyone answered, or the GM closed or cancelled it).</param>
public sealed record RollCall(
    Guid CallId,
    Guid TableId,
    RollCallSubject Subject,
    int? TargetValue,
    bool HideTargetValue,
    string? Note,
    int CalledAtRound,
    DateTime CalledAt,
    IReadOnlyList<RollCallAnswer> Answers,
    bool IsClosed = false,
    bool IsCancelled = false,
    DateTime? ClosedAt = null)
{
    /// <summary>The character's place in this call, or null when they weren't called.</summary>
    public RollCallAnswer? AnswerFor(int characterId) => Answers.FirstOrDefault(a => a.CharacterId == characterId);

    /// <summary>Whether the call still waits for this character's roll.</summary>
    public bool IsWaitingFor(int characterId) =>
        !IsClosed && AnswerFor(characterId)?.Status == RollCallAnswerStatus.Waiting;

    /// <summary>"Focus (TV 8)", "Focus" with no TV, or with the TV hidden for players.</summary>
    public string Describe(bool forPlayers) =>
        TargetValue is int tv && !(forPlayers && HideTargetValue)
            ? $"{Subject.DisplayName} (TV {tv})"
            : Subject.DisplayName;

    /// <summary>
    /// The call as the players at the table may see it: no TV or SV when the TV is hidden, and no NPCs the players
    /// can't see, except <paramref name="answering"/> (a hidden NPC's agent sees its own NPC's place).
    /// </summary>
    public RollCall AsSeenByPlayers(int? answering = null) => !HideTargetValue && Answers.All(a => !a.HiddenFromPlayers)
        ? this
        : this with
        {
            TargetValue = HideTargetValue ? null : TargetValue,
            Answers = Answers
                .Where(a => !a.HiddenFromPlayers || a.CharacterId == answering)
                .Select(a => HideTargetValue && a.Roll != null ? a with { Roll = a.Roll.WithoutTargetValue() } : a)
                .ToList()
        };
}
