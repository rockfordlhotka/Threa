using Threa.Dal.Dto;

namespace GameMechanics.RollCalls;

/// <summary>
/// A called roll (design/CALLED_ROLLS.md, "The roll"): <c>AS + boost + 4dF+</c> vs the TV. It isn't an action, so no
/// multiple-action penalty and nothing counted; paying the boost is the caller's (<see cref="RollCallService"/>).
/// </summary>
public static class CalledRollResolver
{
    /// <summary>Rolls 4dF+ for a character with <paramref name="abilityScore"/> and the boost paid.</summary>
    public static CalledRoll Roll(int abilityScore, int boostAP, int boostFAT, int? targetValue, IDiceRoller dice,
        ResultTableType resultTable = ResultTableType.General) =>
        new(abilityScore, boostAP, boostFAT, dice.Roll4dFPlus(), targetValue, resultTable);
}
