namespace GameMechanics.Combat;

/// <summary>
/// A shield block roll: Shield AS (+ boost + multiple-action penalty) + 4dF+ vs TV 8
/// (COMBAT_SYSTEM.md "Active Defense: Shield Block").
/// </summary>
/// <param name="AbilityScore">The block's AS, boost and multiple-action penalty included.</param>
/// <param name="Roll">The 4dF+ roll.</param>
public readonly record struct ShieldBlockCheck(int AbilityScore, int Roll)
{
    public int Total => AbilityScore + Roll;
    public int RV => Total - CombatChecks.ShieldBlockTV;
    public bool Succeeded => RV >= 0;
}

/// <summary>
/// A Physicality damage-bonus check: Physicality AS + 4dF+ vs TV 8, read on the RVS chart
/// (GAME_RULES_SPECIFICATION.md "Physicality and Damage Bonus").
/// </summary>
/// <param name="AbilityScore">The attacker's Physicality AS.</param>
/// <param name="Roll">The 4dF+ roll.</param>
/// <param name="Bonus">The chart's result: an SV bonus, or an AV penalty for some rounds.</param>
public readonly record struct PhysicalityCheck(int AbilityScore, int Roll, PhysicalityBonusResult Bonus)
{
    public int RV => AbilityScore + Roll - CombatChecks.PhysicalityTV;
}

/// <summary>
/// The fixed-TV checks of combat, shared by the targeted exchange (<see cref="Messaging.TargetingResolver"/>)
/// and the Play page's own action modes (through <see cref="CombatService"/>).
/// </summary>
public static class CombatChecks
{
    /// <summary>TV for a shield block roll.</summary>
    public const int ShieldBlockTV = GameRules.StandardTV;

    /// <summary>TV for the Physicality damage-bonus check.</summary>
    public const int PhysicalityTV = GameRules.StandardTV;

    /// <summary>
    /// Rolls a shield block. <paramref name="abilityScore"/> is the Shield AS with any boost and
    /// the multiple-action penalty already added.
    /// </summary>
    public static ShieldBlockCheck ShieldBlock(int abilityScore, IDiceRoller diceRoller) =>
        new(abilityScore, diceRoller.Roll4dFPlus());

    /// <summary>Rolls the Physicality damage-bonus check and reads its result.</summary>
    public static PhysicalityCheck Physicality(int physicalityAS, IDiceRoller diceRoller)
    {
        int roll = diceRoller.Roll4dFPlus();
        return new PhysicalityCheck(physicalityAS, roll,
            CombatResultTables.GetPhysicalityBonus(physicalityAS + roll - PhysicalityTV));
    }
}
