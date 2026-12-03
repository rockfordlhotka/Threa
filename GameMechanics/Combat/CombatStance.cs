namespace GameMechanics.Combat;

/// <summary>
/// A character's combat stance (one at a time; COMBAT_SYSTEM.md "Combat Stances"). Kept as a
/// CombatStance effect on the character (<see cref="Effects.Behaviors.CombatStanceBehavior"/>).
/// </summary>
public enum CombatStance
{
    /// <summary>No stance: every defense is chosen as it comes.</summary>
    Normal,

    /// <summary>Parry mode: entered as an action; parries are free while in it.</summary>
    ParryMode,

    /// <summary>Dodge focus: dodge is the preferred defense (free to take up).</summary>
    DodgeFocus,

    /// <summary>Block with shield: shield block is the preferred defense (free; needs a shield).</summary>
    BlockWithShield
}
