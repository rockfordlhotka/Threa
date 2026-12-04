using System.Collections.Generic;
using System.Linq;

namespace GameMechanics.Combat;

/// <summary>
/// When an effect's bonus damage is dealt (Rocky 2026-12-04). It's always its own pass at the hit's
/// SV + the bonus, resolved against armor for its type; the condition says whether that pass happens.
/// </summary>
public enum BonusDamageCondition
{
    /// <summary>Always: the armor's rating for its type decides what gets through (a blaster bolt's blast).</summary>
    Always,

    /// <summary>Only if the weapon's own damage got through, armored target or not (venom on a blade).</summary>
    Penetrates,

    /// <summary>Only if there was armor at the hit location and the weapon's own damage got through it (anti-armor ammo).</summary>
    ArmorPenetrated,

    /// <summary>Only if there's no armor at the hit location (hollow-point).</summary>
    NoArmor
}

/// <summary>
/// Bonus damage of one type and condition for a hit (<see cref="Effects.AttackEffectService.BonusDamageFor"/>).
/// </summary>
public sealed record BonusDamagePart(DamageType Type, int Amount, BonusDamageCondition Condition = BonusDamageCondition.Always)
{
    /// <summary>E.g. "+2 Energy (always)".</summary>
    public override string ToString() => $"+{Amount} {Type} ({Items.ItemEffectSummary.Dealt(Condition)})";

    /// <summary>The parts, e.g. "+2 Energy (always), +1 Piercing (if the weapon gets through)"; empty for none.</summary>
    public static string Describe(IEnumerable<BonusDamagePart> parts) => string.Join(", ", parts);

    /// <summary>
    /// What a critical adds on top of <paramref name="normal"/> (the critical-only bonuses), from the
    /// bonus on a critical (<see cref="Effects.AttackEffectService.BonusDamageFor"/> with critical).
    /// </summary>
    public static IReadOnlyList<BonusDamagePart> CriticalExtra(IReadOnlyList<BonusDamagePart> normal, IReadOnlyList<BonusDamagePart> onCritical) =>
        onCritical
            .Select(c => c with { Amount = c.Amount - normal.Where(n => n.Type == c.Type && n.Condition == c.Condition).Sum(n => n.Amount) })
            .Where(c => c.Amount > 0)
            .ToList();
}
