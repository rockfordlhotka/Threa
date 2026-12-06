namespace GameMechanics.Combat;

/// <summary>
/// The rules of a ranged shot that both ranged paths use: the targeted exchange
/// (<see cref="Messaging.TargetingResolver"/>) and the Play page's ranged attack
/// (<see cref="FirearmAttackResolver"/>). design/COMBAT_SYSTEM.md "Ranged Attack" and
/// "Fire Modes".
/// </summary>
public static class RangedFire
{
    /// <summary>Burst fire: the first round is at TV +1.</summary>
    public const int BurstTVModifier = 1;

    /// <summary>Suppression fire is at TV +3.</summary>
    public const int SuppressionTVModifier = 3;

    /// <summary>
    /// The SV a hitting round deals before the weapon's base SV and the ammo's damage
    /// modifier are added: half the RV (AV - TV), rounded down. A miss (RV &lt; 0) has none.
    /// </summary>
    public static int SuccessValue(int rv) => rv < 0 ? 0 : rv / 2;

    /// <summary>
    /// The TV modifier for a round of <paramref name="fireMode"/>: burst +1 for the first round
    /// and +1 more for each round after it; suppression +3; single shot 0.
    /// </summary>
    /// <param name="shotNumber">The round within a burst, from 1.</param>
    public static int TVModifier(FireMode fireMode, int shotNumber = 1) => fireMode switch
    {
        FireMode.Burst => BurstTVModifier + (shotNumber - 1),
        FireMode.Suppression => SuppressionTVModifier,
        _ => 0
    };

    /// <summary>
    /// The fire mode's TV modifier for an attack's first round (<see cref="TVModifier"/>). An
    /// area-of-effect attack fires one round at the area whatever mode is chosen, so it has none.
    /// </summary>
    public static int AttackTVModifier(FireMode fireMode, bool isAOE) =>
        isAOE ? 0 : TVModifier(fireMode);

    /// <summary>
    /// Rounds a shot uses: the burst size, the suppressive rounds, or 1 (never fewer than 1, so a
    /// weapon saved with a size of 0 still uses what it fires).
    /// </summary>
    public static int AmmoUsed(FireMode fireMode, int burstSize, int suppressiveRounds) => fireMode switch
    {
        FireMode.Burst => System.Math.Max(1, burstSize),
        FireMode.Suppression => System.Math.Max(1, suppressiveRounds),
        _ => 1
    };

    /// <summary>
    /// Rounds fired at the target, each resolved as its own hit: the burst size for a burst, else 1.
    /// </summary>
    public static int RoundsAtTarget(FireMode fireMode, int burstSize) =>
        fireMode == FireMode.Burst ? AmmoUsed(fireMode, burstSize, 0) : 1;
}
