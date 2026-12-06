using System;

namespace GameMechanics.Combat;

/// <summary>
/// The hit a defense taken on the Play page's Defend screen (local play, no targeting exchange)
/// passes on to damage resolution: the SV against the defense's TV and, for a shield block, the
/// block's result, so the shield absorbs as it does in a targeted exchange
/// (<see cref="Messaging.TargetingResolver"/>, <see cref="MultiDamageResolver"/>).
/// </summary>
/// <param name="SV">AV - TV (0 or more: a hit).</param>
/// <param name="ShieldBlockSucceeded">The shield block's result, or null when the defense wasn't a shield block.</param>
/// <param name="ShieldBlockRV">The shield block's RV (roll - TV 8), or null when the defense wasn't a shield block.</param>
public readonly record struct LocalDefenseHit(int SV, bool? ShieldBlockSucceeded, int? ShieldBlockRV);

/// <summary>
/// The rules of a defense on the Play page's Defend screen, as a targeted exchange applies them
/// (COMBAT_SYSTEM.md "Defense Options").
/// </summary>
public static class LocalDefense
{
    /// <summary>Passive defense: TV = Dodge AS - 1, no roll.</summary>
    public static int PassiveTV(int dodgeAS) => dodgeAS - 1;

    /// <summary>
    /// The TV the attack is rolled against when the defender blocks with a shield: the block is
    /// rolled vs TV 8 and makes the shield absorb; it doesn't set the TV, so the attack is against
    /// the passive TV (COMBAT_SYSTEM.md "Active Defense: Shield Block").
    /// </summary>
    public static int ShieldBlockTV(int dodgeAS) => PassiveTV(dodgeAS);

    /// <summary>
    /// The hit from an attack of <paramref name="attackerAV"/> against a defense of
    /// <paramref name="tv"/>, or null when it misses (SV below 0). A shield block's result goes
    /// with the hit (success or failure, with its RV): damage resolution has the shield absorb on
    /// a success, and doesn't offer the block again.
    /// </summary>
    /// <param name="defenseless">
    /// The defender is dead (<see cref="CharacterEdit.IsDead"/>), as a targeted exchange's
    /// <see cref="Messaging.TargetingDefenderData.IsDefenseless"/>: the TV stands, but the attack
    /// hits (SV at least 0) and there is no shield block.
    /// </param>
    public static LocalDefenseHit? Hit(int attackerAV, int tv, ShieldBlockCheck? shieldBlock = null, bool defenseless = false)
    {
        int sv = attackerAV - tv;
        if (defenseless)
            return new LocalDefenseHit(Math.Max(0, sv), null, null);
        if (sv < 0)
            return null;
        return new LocalDefenseHit(sv, shieldBlock?.Succeeded, shieldBlock?.RV);
    }

    /// <summary>
    /// The hit from a ranged attack whose SV the attacker reports (<paramref name="rangedSV"/>, the
    /// attacker's screen worked it out against the ranged TV), or null when it misses (below 0).
    /// A shield block's result goes with it: a shield blocks ranged attacks too, as in a targeted
    /// exchange (<see cref="Messaging.TargetingResolver"/>), so the shield absorbs on a success.
    /// </summary>
    public static LocalDefenseHit? RangedHit(int rangedSV, ShieldBlockCheck? shieldBlock = null) =>
        rangedSV < 0 ? null : new LocalDefenseHit(rangedSV, shieldBlock?.Succeeded, shieldBlock?.RV);
}
