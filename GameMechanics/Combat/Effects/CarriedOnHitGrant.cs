using System;

namespace GameMechanics.Combat.Effects;

/// <summary>
/// An on-hit effect the attacker brings to an attack (<see cref="AttackEffectService.CarriedGrants"/>):
/// the grant (its <see cref="AttackEffectGrant.CriticalOnly"/> and
/// <see cref="AttackEffectGrant.AppliesToAttacker"/> say when and to whom it applies), and the
/// equipped item it comes from (null and 0 for a buff), so the weapon in hand isn't counted twice.
/// <paramref name="OnlyWithThisWeapon"/>: an unarmed attack's (a template, not an item) effect for
/// the attacker, which applies only when the attack is made with that template.
/// <paramref name="FromWeaponItem"/>: it comes from an equipped weapon, whose bonus damage counts
/// only when the attack is made with it (<see cref="AttackEffectService.BonusDamageFor"/>).
/// </summary>
public sealed record CarriedOnHitGrant(AttackEffectGrant Grant, Guid? SourceItemId, int SourceTemplateId,
    bool OnlyWithThisWeapon = false, bool FromWeaponItem = false)
{
    /// <summary>
    /// Whether it comes from the weapon the attack is made with: the same item when the weapon in
    /// hand is known (<paramref name="weaponInHandItemId"/>), else the same template.
    /// </summary>
    public bool IsFromWeapon(Guid? weaponInHandItemId, int weaponTemplateId) =>
        SourceItemId.HasValue && (weaponInHandItemId is { } id && id != Guid.Empty
            ? SourceItemId.Value == id
            : weaponTemplateId > 0 && SourceTemplateId == weaponTemplateId);
}
