using GameMechanics.Actions;

namespace GameMechanics.Combat;

/// <summary>The two sprints of MOVEMENT.md "Combat Movement (Per Round)".</summary>
public enum SprintKind
{
    /// <summary>An action (1 AP + 1 FAT, or 2 AP): up to Range 3, 9 m. Other actions may go with it.</summary>
    Sprint,

    /// <summary>The whole round: up to Range 5, 25 m, and nothing else this round.</summary>
    FullRound
}

/// <summary>
/// How far each sprint goes (MOVEMENT.md: Distance = Range², a sprint Range 3, a full-round sprint
/// Range 5; free positioning, Range 2, needs no action).
/// </summary>
public static class Sprinting
{
    /// <summary>Free positioning in a round: 4 m, no action.</summary>
    public static int FreeMeters => Movement.RangeToMeters(Movement.FreePositioningRange);

    /// <summary>A sprint action: 9 m.</summary>
    public static int SprintMeters => Movement.RangeToMeters(Movement.SprintActionRange);

    /// <summary>A full-round sprint: 25 m.</summary>
    public static int FullRoundMeters => Movement.RangeToMeters(Movement.FullRoundSprintRange);

    /// <summary>How far <paramref name="kind"/> lets the character move this round.</summary>
    public static int Meters(SprintKind kind) => kind == SprintKind.FullRound ? FullRoundMeters : SprintMeters;

    /// <summary>The sprint's name, as screens and the activity log show it.</summary>
    public static string Describe(SprintKind kind) => kind == SprintKind.FullRound ? "full-round sprint" : "sprint";
}

/// <summary>What <see cref="CombatService.Sprint"/> did.</summary>
/// <param name="Kind">The sprint taken.</param>
/// <param name="Meters">How far the character may move this round with it.</param>
/// <param name="ConcentrationNote">The concentration sprinting ended, or null.</param>
public sealed record SprintOutcome(SprintKind Kind, int Meters, string? ConcentrationNote)
{
    /// <summary>The sprint as the activity log shows it.</summary>
    public string Describe(string characterName) => Kind == SprintKind.FullRound
        ? $"{characterName} sprints all round (up to {Meters} m); no other action this round."
        : $"{characterName} sprints (up to {Meters} m).";
}
