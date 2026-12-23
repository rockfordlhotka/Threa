using System;

namespace GameMechanics.Combat;

/// <summary>
/// Information about an ammunition source (magazine or loose ammo) in inventory.
/// </summary>
public class AmmoSourceInfo
{
    /// <summary>
    /// The CharacterItem ID.
    /// </summary>
    public Guid ItemId { get; set; }

    /// <summary>
    /// Display name of the ammo source.
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// Type of ammo (e.g., "9mm", "Arrow").
    /// </summary>
    public string AmmoType { get; set; } = "";

    /// <summary>
    /// What a container holds, top first, e.g. "2 12 gauge slug, 3 Bird shot"
    /// (<see cref="LoadedRounds.Describe"/>); null for loose ammo or when no run has a known name.
    /// </summary>
    public string? Contents { get; set; }

    /// <summary>
    /// Current ammo count (rounds in magazine or stack size for loose ammo).
    /// </summary>
    public int CurrentAmmo { get; set; }

    /// <summary>
    /// Maximum capacity (for magazines) or 0 for loose ammo.
    /// </summary>
    public int Capacity { get; set; }

    /// <summary>
    /// Whether this is loose ammo (vs a magazine).
    /// </summary>
    public bool IsLooseAmmo { get; set; }

    /// <summary>
    /// What kind of container it is (<see cref="AmmoContainerType"/>), or null for loose ammo.
    /// </summary>
    public string? ContainerType { get; set; }

    /// <summary>
    /// Whether rounds are taken out of it to load a weapon and it stays with the character (a quiver, a clip, a
    /// speedloader), instead of it going into the weapon as a magazine does.
    /// </summary>
    public bool IsFeeder => !IsLooseAmmo && AmmoContainerType.IsFeeder(ContainerType);

    /// <summary>
    /// Damage modifier from this ammo type.
    /// </summary>
    public int DamageModifier { get; set; }

    /// <summary>
    /// Special effect (e.g., "Incendiary", "Hollow-Point").
    /// </summary>
    public string? SpecialEffect { get; set; }

    /// <summary>
    /// The containers it's stowed in ("Backpack › Pouch"), or null when it's not in one.
    /// </summary>
    public string? StowedIn { get; set; }

    /// <summary>
    /// Extra AP a reload from it costs to get it out of where it's stowed
    /// (<see cref="Items.ContainerRules.RetrievalAP"/>); 0 when it's within reach.
    /// </summary>
    public int RetrievalAP { get; set; }
}
