using System;

namespace Threa.Client.Components.Pages.GamePlay;

/// <summary>
/// Data returned when a ranged attack is completed.
/// </summary>
public class RangedAttackCompleteData
{
    /// <summary>
    /// Message to log.
    /// </summary>
    public string Message { get; set; } = "";

    /// <summary>
    /// The CharacterItem ID of the weapon used.
    /// </summary>
    public Guid WeaponItemId { get; set; }

    /// <summary>
    /// Amount of ammo consumed.
    /// </summary>
    public int AmmoConsumed { get; set; }

    /// <summary>
    /// Ammo remaining after the attack.
    /// </summary>
    public int AmmoRemaining { get; set; }
}
