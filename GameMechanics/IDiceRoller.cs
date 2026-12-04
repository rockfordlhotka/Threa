namespace GameMechanics;

/// <summary>
/// Abstraction for dice rolling, enabling dependency injection and testability.
/// </summary>
public interface IDiceRoller
{
  /// <summary>
  /// Rolls the specified number of dice of the given size.
  /// </summary>
  /// <param name="count">Number of dice to roll.</param>
  /// <param name="size">Number of sides per die.</param>
  /// <returns>The sum of all dice.</returns>
  int Roll(int count, int size);

  /// <summary>
  /// Rolls 4dF+ (exploding Fudge dice).
  /// On +4: Roll again, count only "+" results, add to total. Recurse if another +4.
  /// On -4: Roll again, count only "-" results, subtract from total. Recurse if another -4.
  /// </summary>
  /// <returns>The result of the 4dF+ roll.</returns>
  int Roll4dFPlus();

  /// <summary>
  /// Rolls a single Fudge die (-1, 0, or +1).
  /// </summary>
  /// <returns>-1, 0, or +1</returns>
  int RollFudge();
}

/// <summary>Rolls built from an <see cref="IDiceRoller"/>'s dice.</summary>
public static class DiceRollerExtensions
{
  /// <summary>Rolls 4dF (four Fudge dice, -4 to +4) without the 4dF+ explosion: a new character's attribute roll.</summary>
  public static int Roll4dF(this IDiceRoller dice) =>
    dice.RollFudge() + dice.RollFudge() + dice.RollFudge() + dice.RollFudge();
}
