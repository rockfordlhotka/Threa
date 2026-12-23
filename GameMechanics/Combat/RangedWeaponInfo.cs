using System;

namespace GameMechanics.Combat;

/// <summary>
/// An equipped ranged weapon a character can attack with (see <see cref="AttackOptions"/>).
/// </summary>
public class RangedWeaponInfo
{
    /// <summary>
    /// The CharacterItem ID.
    /// </summary>
    public Guid ItemId { get; set; }

    /// <summary>What a shot plays on the battle map (the loaded round's settings, else the weapon's; stage 11).</summary>
    public Map.MapShotEffects? MapEffects { get; set; }

    /// <summary>
    /// The ItemTemplate ID of the weapon. Used to fetch on-hit effects.
    /// </summary>
    public int TemplateId { get; set; }

    /// <summary>
    /// Weapon name.
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// The ranged skill name for this weapon.
    /// </summary>
    public string SkillName { get; set; } = "";

    /// <summary>
    /// The character's skill AS for this weapon type.
    /// </summary>
    public int SkillAS { get; set; }

    /// <summary>
    /// Weapon's AV modifier (quality, magic, etc.).
    /// </summary>
    public int WeaponAVModifier { get; set; }

    /// <summary>
    /// Damage type the weapon deals (armor absorbs per type).
    /// </summary>
    public DamageType DamageType { get; set; } = DamageType.Projectile;

    /// <summary>
    /// Weapon damage class (1 = personal weapons).
    /// </summary>
    public int DamageClass { get; set; } = 1;

    /// <summary>
    /// Base SV modifier for damage.
    /// </summary>
    public int BaseSV { get; set; }

    /// <summary>
    /// Currently loaded ammo count.
    /// </summary>
    public int LoadedAmmo { get; set; }

    /// <summary>
    /// Maximum ammo capacity.
    /// </summary>
    public int Capacity { get; set; }

    /// <summary>
    /// Ammo type currently loaded.
    /// </summary>
    public string? LoadedAmmoType { get; set; }

    /// <summary>
    /// The name of the template the round on top is found as (design/RANGED_WEAPONS_SCIFI.md
    /// "Mixed Rounds"); null when nothing is loaded or the kind isn't known.
    /// </summary>
    public string? LoadedRoundName { get; set; }

    /// <summary>
    /// What is loaded, top first, e.g. "2 12 gauge slug, 3 Bird shot"
    /// (<see cref="LoadedRounds.Describe"/>); null when no run has a known name.
    /// </summary>
    public string? LoadedContents { get; set; }

    /// <summary>
    /// Ammo type the weapon accepts (from weapon properties).
    /// Used for reload filtering.
    /// </summary>
    public string? AcceptedAmmoType { get; set; }

    /// <summary>
    /// How the weapon is reloaded (Magazine, SingleRound, Cylinder, etc.).
    /// Used to filter compatible ammo sources.
    /// </summary>
    public string ReloadType { get; set; } = "Magazine";

    /// <summary>
    /// Whether the weapon can accept loose ammo directly (arrows, individual rounds).
    /// </summary>
    public bool AcceptsLooseAmmo { get; set; }

    /// <summary>
    /// ID of the currently loaded magazine (if any).
    /// </summary>
    public Guid? LoadedMagazineId { get; set; }

    /// <summary>
    /// Damage modifier from special ammo.
    /// </summary>
    public int AmmoDamageModifier { get; set; }



    /// <summary>
    /// Whether the weapon can be dodged (thrown, arrows).
    /// </summary>
    public bool IsDodgeable { get; set; }

    /// <summary>
    /// Supported fire modes.
    /// </summary>
    public bool SupportsSingle { get; set; } = true;
    public bool SupportsBurst { get; set; }
    public bool SupportsSuppression { get; set; }

    /// <summary>
    /// Number of rounds in a burst (for burst fire mode).
    /// </summary>
    public int BurstSize { get; set; } = 3;

    /// <summary>
    /// Number of rounds for suppressive fire.
    /// </summary>
    public int SuppressiveRounds { get; set; } = 10;

    /// <summary>Whether the weapon can fire in <paramref name="mode"/>.</summary>
    public bool Supports(FireMode mode) => mode switch
    {
        FireMode.Single => SupportsSingle,
        FireMode.Burst => SupportsBurst,
        FireMode.Suppression => SupportsSuppression,
        _ => false
    };

    /// <summary>
    /// The fire mode to use with this weapon: <paramref name="preferred"/> if the weapon supports
    /// it, else the first it supports (single, burst, suppression), else single.
    /// </summary>
    public FireMode FireModeOrDefault(FireMode preferred)
    {
        if (Supports(preferred)) return preferred;
        foreach (var mode in new[] { FireMode.Single, FireMode.Burst, FireMode.Suppression })
        {
            if (Supports(mode)) return mode;
        }
        return FireMode.Single;
    }

    // ========== AOE Properties (from weapon or loaded ammo) ==========

    /// <summary>
    /// Whether the weapon is currently AOE capable (from weapon or loaded ammo).
    /// </summary>
    public bool IsAOECapable { get; set; }

    /// <summary>
    /// Effective blast radius in meters (from weapon or ammo).
    /// </summary>
    public int BlastRadius { get; set; }

    /// <summary>
    /// Blast falloff type: "Linear", "Steep", or "Flat".
    /// </summary>
    public string? BlastFalloff { get; set; }

    /// <summary>
    /// Whether the AOE comes from ammo (true) or the weapon itself (false).
    /// </summary>
    public bool AOEFromAmmo { get; set; }

    /// <summary>
    /// Direct hit bonus SV for primary target.
    /// </summary>
    public int DirectHitBonus { get; set; }

    /// <summary>
    /// The weapon's range categories as <b>range values</b> (COMBAT_SYSTEM.md "Weapon Range
    /// Categories": meters = value², a Straight bow is 4/5/6/7), from its ranged settings
    /// (<see cref="RangedWeaponProperties.NormalizedRanges"/>). 0 when the weapon has none set: its
    /// ranges are unknown (<see cref="HasRanges"/>).
    /// </summary>
    public int ShortRange { get; set; }
    /// <inheritdoc cref="ShortRange"/>
    public int MediumRange { get; set; }
    /// <inheritdoc cref="ShortRange"/>
    public int LongRange { get; set; }
    /// <inheritdoc cref="ShortRange"/>
    public int ExtremeRange { get; set; }

    /// <summary>Whether the weapon's range values are set (a Short Range above 0): the battle map can
    /// only work out a range category, or refuse a shot as out of range, when they are.</summary>
    public bool HasRanges => ShortRange > 0 && ExtremeRange > 0;
}
