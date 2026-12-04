using System.Collections.Generic;

namespace GameMechanics.Combat;

/// <summary>
/// Resolves a hit entered by hand on the Play page's Damage Resolution (local play, no targeting
/// exchange): the weapon's damage and the extra damage the attacker reported from its effects.
/// </summary>
public static class LocalDamageResolution
{
    /// <summary>
    /// The passes of a hit: the weapon's first (<paramref name="hit"/>), then each extra damage type
    /// whose condition holds, as a targeted hit is resolved (<see cref="MultiDamageResolver"/>: one
    /// armor check, a pass per type against armor; extra damage of the weapon's type adds to its
    /// roll). With no extra damage, the one pass of <see cref="DamageResolver"/>.
    /// </summary>
    public static IReadOnlyList<DamageResolutionResult> Resolve(IDiceRoller dice, DamageRequest hit, IReadOnlyList<BonusDamagePart> extra)
    {
        if (extra.Count == 0)
            return [new DamageResolver(dice).Resolve(hit)];

        return new MultiDamageResolver(dice).Resolve(new MultiDamageRequest
        {
            BaseSV = hit.IncomingSV,
            WeaponDamage = WeaponDamageProfile.FromSingle(hit.DamageType, 0),
            BonusDamage = extra,
            DamageClass = hit.DamageClass,
            TargetDamageClass = hit.TargetDamageClass,
            HitLocation = hit.HitLocation,
            DefenderArmorAS = hit.DefenderArmorAS,
            ArmorPieces = hit.ArmorPieces,
            Shield = hit.Shield,
            ShieldBlockSucceeded = hit.ShieldBlockSucceeded,
            ShieldBlockRV = hit.ShieldBlockRV
        }).PerTypeResults;
    }
}
