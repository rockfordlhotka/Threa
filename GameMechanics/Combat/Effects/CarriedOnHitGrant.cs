using System;

namespace GameMechanics.Combat.Effects;

/// <summary>
/// An on-hit effect the attacker brings to an attack (<see cref="AttackEffectService.CarriedGrants"/>):
/// the grant (its <see cref="AttackEffectGrant.CriticalOnly"/> and
/// <see cref="AttackEffectGrant.AppliesToAttacker"/> say when and to whom it applies), and the
/// equipped item it comes from (null and 0 for a buff), so the weapon in hand isn't counted twice.
/// </summary>
public sealed record CarriedOnHitGrant(AttackEffectGrant Grant, Guid? SourceItemId, int SourceTemplateId)
{
    /// <summary>Whether it comes from the weapon the attack is made with.</summary>
    public bool IsFromWeapon(Guid weaponItemId, int weaponTemplateId) =>
        SourceItemId.HasValue && (weaponItemId != Guid.Empty
            ? SourceItemId.Value == weaponItemId
            : weaponTemplateId > 0 && SourceTemplateId == weaponTemplateId);
}
