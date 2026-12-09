using System.Text.Json;
using System.Text.Json.Serialization;
using GameMechanics.Effects.Behaviors;

namespace GameMechanics.Combat;

/// <summary>
/// How long an action takes (design/ACTIONS.md "How Long an Action Takes"): one action, a full round
/// (it takes effect at the end of the round) or N rounds. Stage 1 of issue #309 builds the rule
/// (<see cref="FullRoundActions"/>); stage 2 adds this setting to skills, items and ad hoc actions.
/// </summary>
public enum ActionTakes
{
    /// <summary>An ordinary action: it happens now, and the character may act again this round.</summary>
    OneAction,

    /// <summary>The whole round: nothing else this round, and it takes effect at the end of it.</summary>
    FullRound,

    /// <summary>Several rounds: the first is a full round, the rest are concentration.</summary>
    Rounds
}

/// <summary>What a full-round action is (<see cref="FullRoundActionPayload.Kind"/>).</summary>
public enum FullRoundActionKind
{
    /// <summary>A full-round sprint (MOVEMENT.md "Full-Round Sprint"): the movement happens during the round.</summary>
    Sprint,

    /// <summary>A rest (ACTION_POINTS.md "Rest Action"): its FAT recovery lands at the end of the round.</summary>
    Rest,

    /// <summary>Any other action (<see cref="CombatService.TakeLongAction"/>): it takes effect when it completes.</summary>
    Action
}

/// <summary>
/// The deferred action of a full-round action's concentration (<see cref="FullRoundActions"/>): what it
/// is and what it needs when it completes.
/// </summary>
public class FullRoundActionPayload
{
    [JsonPropertyName("kind")]
    public FullRoundActionKind Kind { get; set; }

    /// <summary>The action as people read it: "Rest", "Full-round sprint", "Light the torch".</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    /// <summary>The rounds it takes (1: a full round).</summary>
    [JsonPropertyName("rounds")]
    public int Rounds { get; set; } = 1;

    /// <summary>A rest's AP rested with: the FAT it recovers at the end of the round.</summary>
    [JsonPropertyName("restPoints")]
    public int RestPoints { get; set; }

    public string Serialize() => JsonSerializer.Serialize(this);

    public static FullRoundActionPayload? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<FullRoundActionPayload>(json);
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>
/// A full-round action running on a character (<see cref="FullRoundActions.Current"/>).
/// </summary>
/// <param name="Payload">What it is.</param>
/// <param name="Round">The round of it now, from 1.</param>
/// <param name="Rounds">The rounds it takes.</param>
public sealed record FullRoundActionInfo(FullRoundActionPayload Payload, int Round, int Rounds)
{
    /// <summary>The first round: the one whose AP it holds (later rounds of an N-round action are concentration).</summary>
    public bool IsFirstRound => Round <= 1;

    /// <summary>"Rest", "Full-round sprint", "Light the torch".</summary>
    public string Name => Payload.Name;

    /// <summary>"until the end of the round", or "round 2 of 3, until the end of round 3".</summary>
    public string Until => Rounds <= 1
        ? "until the end of the round"
        : $"round {Round} of {Rounds}, until the end of round {Rounds}";
}

/// <summary>
/// Actions that take a full round or longer (design/ACTIONS.md "How Long an Action Takes"; Rocky
/// 2026-12-07). One is a casting-time concentration of <see cref="ConcentrationType"/>, one round long
/// (N for an N-round action), carrying a <see cref="FullRoundActionPayload"/>. Starting one
/// (<see cref="CombatService"/>: Sprint with <see cref="SprintKind.FullRound"/>, Rest,
/// <see cref="CombatService.TakeLongAction"/>) is refused once the character has acted, bought back
/// time or spent AP this round (<see cref="Refusal"/>); it ends any other concentration and parry
/// mode, pays its cost and holds the rest of the round's AP (<see cref="ActionPoints.HoldRestOfRound"/>).
/// It takes effect when the concentration completes, at the end of its last round. Any removal of the
/// concentration spoils it: the held AP comes back (<see cref="ActionPoints.ReleaseHeld"/>), the cost
/// isn't refunded and the action doesn't happen. While the AP is held, other AP-paid actions are
/// refused (<see cref="HeldRefusal"/>); an active defense is allowed and spoils it
/// (<see cref="CombatService.CanPayActiveDefense"/>); free things still work.
/// </summary>
public static class FullRoundActions
{
    /// <summary>The concentration type (and deferred action type) of a full-round action.</summary>
    public const string ConcentrationType = "FullRoundAction";

    /// <summary>The full-round action running on <paramref name="character"/>, or null.</summary>
    public static FullRoundActionInfo? Current(CharacterEdit character) =>
        character.GetConcentrationEffect() is { } effect ? From(ConcentrationState.FromJson(effect.BehaviorState)) : null;

    /// <summary>The full-round action a concentration state is, or null when it's another kind of concentration.</summary>
    public static FullRoundActionInfo? From(ConcentrationState? state)
    {
        if (state?.ConcentrationType != ConcentrationType)
            return null;
        var payload = FullRoundActionPayload.FromJson(state.DeferredActionPayload) ?? new FullRoundActionPayload { Name = "Full-round action" };
        int rounds = System.Math.Max(1, state.TotalRequired);
        return new FullRoundActionInfo(payload, System.Math.Min(rounds, state.CurrentProgress + 1), rounds);
    }

    /// <summary>
    /// Whether the character's round is held by a full-round action: one is running in its first round and
    /// no AP is left outside the hold. (Combat ending gives the AP back, <see cref="ActionPoints.ClearRoundState"/>:
    /// then it isn't held, and an action taken ends the concentration as any action does.)
    /// </summary>
    public static bool IsHolding(CharacterEdit character) =>
        Current(character) is { IsFirstRound: true } && character.ActionPoints.Available == 0;

    /// <summary>
    /// Why a full-round action can't be started now, or null: the character must be able to act, and
    /// have taken no action, bought back no time and spent no AP this round (buy-backs are paid with
    /// <see cref="ActionPoints.Pay"/>, so they count as spent).
    /// </summary>
    /// <param name="what">The action, as the message says it: "a full-round sprint", "resting".</param>
    public static string? Refusal(CharacterEdit character, string what)
    {
        if (character.CannotActReason is { } cannotAct)
            return $"{cannotAct}: {character.Name} can't act.";
        if (character.ActionPoints.ActionsTakenThisRound > 0 || character.ActionPoints.Spent > 0)
            return $"{character.Name} has already acted or spent AP this round: {what} takes the whole round.";
        return null;
    }

    /// <summary>
    /// Why the character can't pay for another action: a full-round action holds its round
    /// (<see cref="IsHolding"/>), or null when that isn't why. Screens and services check it where they
    /// would say the character doesn't have the AP.
    /// </summary>
    public static string? HeldRefusal(CharacterEdit character) =>
        IsHolding(character) && Current(character) is { } action
            ? $"{character.Name} is taking {(action.Rounds <= 1 ? "a full-round action" : $"an action that takes {action.Rounds} rounds")} " +
              $"({action.Name}): drop it first, which spoils it."
            : null;

    /// <summary>The effect's name: "Full round: Rest", "3 rounds: Pick the lock".</summary>
    public static string EffectName(FullRoundActionPayload payload) =>
        payload.Rounds <= 1 ? $"Full round: {payload.Name}" : $"{payload.Rounds} rounds: {payload.Name}";

    /// <summary>The progress as the concentration shows it: "Rest: until the end of the round".</summary>
    public static string Describe(FullRoundActionInfo action) => $"{action.Name}: {action.Until}";
}
