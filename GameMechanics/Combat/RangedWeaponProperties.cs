using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameMechanics.Combat;

/// <summary>
/// Strongly-typed properties for ranged weapons stored in ItemTemplate.CustomProperties.
/// </summary>
public class RangedWeaponProperties : Map.IMapEffectSettings
{
    // ========== Battle map effects (design/BATTLE_MAP.md "Effects"; null: the default) ==========

    /// <summary>The map effect a shot plays from the attacker to the target (<see cref="Map.MapEffectNames"/>; null: shot).</summary>
    [JsonPropertyName("shotEffect")]
    public string? ShotEffect { get; set; }

    /// <summary>The map effect a hit plays on the target (null: impact).</summary>
    [JsonPropertyName("impactEffect")]
    public string? ImpactEffect { get; set; }

    /// <summary>The effects' color, CSS hex (null: the effect's own).</summary>
    [JsonPropertyName("effectColor")]
    public string? EffectColor { get; set; }

    /// <summary>Whether this item is a ranged weapon.</summary>
    [JsonPropertyName("isRangedWeapon")]
    public bool IsRangedWeapon { get; set; }

    /// <summary>
    /// Whether this is a thrown weapon where the weapon itself is consumed when thrown.
    /// Examples: throwing knife, javelin, shuriken, grenade.
    /// When true, the weapon should be stackable and throwing consumes one from the stack.
    /// Capacity/AmmoType are ignored for thrown weapons.
    /// </summary>
    [JsonPropertyName("isThrown")]
    public bool IsThrown { get; set; }

    /// <summary>
    /// The skill used when firing/throwing this weapon at range.
    /// Examples: "Archery" for bows, "Pistols" for handguns, "Throwing - Light" for throwing knives.
    /// The melee skill is stored in ItemTemplate.RelatedSkill.
    /// </summary>
    [JsonPropertyName("rangedSkill")]
    public string? RangedSkill { get; set; }

    /// <summary>
    /// The top of the Short range category, as a <b>range value</b>, not meters (COMBAT_SYSTEM.md
    /// "Weapon Range Categories": meters = value², so a Straight bow's 4 is 16 m). 0: not set.
    /// </summary>
    [JsonPropertyName("shortRange")]
    public int ShortRange { get; set; }

    /// <summary>The top of the Medium range category, as a range value (usually Short + 1). 0: not set.</summary>
    [JsonPropertyName("mediumRange")]
    public int MediumRange { get; set; }

    /// <summary>The top of the Long range category, as a range value (usually Short + 2). 0: not set.</summary>
    [JsonPropertyName("longRange")]
    public int LongRange { get; set; }

    /// <summary>The top of the Extreme range category, as a range value (usually Short + 3): beyond it
    /// the weapon can't reach. 0: not set.</summary>
    [JsonPropertyName("extremeRange")]
    public int ExtremeRange { get; set; }

    /// <summary>A range value above this (144 m) is more likely meters typed in by mistake: the
    /// item editor warns (not refuses; a sniper rifle may reach 11 or 12).</summary>
    public const int UnusualRangeValue = 12;

    /// <summary>The item editor's warning for a range value that looks like meters, or null.</summary>
    public static string? RangeUnitsWarning(int rangeValue) =>
        rangeValue > UnusualRangeValue
            ? $"That's {(long)rangeValue * rangeValue} m: these are range values, not meters (meters = value²)."
            : null;

    /// <summary>
    /// The four range values with the rules' defaults filled in (COMBAT_SYSTEM.md "Weapon Range
    /// Categories": Medium = Short + 1, Long = Short + 2, Extreme = Short + 3, each at least one
    /// past the one before), or all 0 when Short Range isn't set: the ranges are unknown, and the
    /// battle map neither fills in a category nor refuses a shot as out of range.
    /// </summary>
    public (int Short, int Medium, int Long, int Extreme) NormalizedRanges()
    {
        if (ShortRange <= 0)
            return (0, 0, 0, 0);
        var medium = MediumRange > ShortRange ? MediumRange : ShortRange + 1;
        var longRange = LongRange > medium ? LongRange : medium + 1;
        var extreme = ExtremeRange > longRange ? ExtremeRange : longRange + 1;
        return (ShortRange, medium, longRange, extreme);
    }

    /// <summary>Magazine/internal capacity (not including chamber).</summary>
    [JsonPropertyName("capacity")]
    public int Capacity { get; set; }

    /// <summary>Chamber capacity (typically 0 or 1).</summary>
    [JsonPropertyName("chamberCapacity")]
    public int ChamberCapacity { get; set; }

    /// <summary>How the weapon is reloaded.</summary>
    [JsonPropertyName("reloadType")]
    public string ReloadType { get; set; } = "Magazine";

    /// <summary>Whether the weapon can accept loose ammo directly (arrows, individual rounds).</summary>
    [JsonPropertyName("acceptsLooseAmmo")]
    public bool AcceptsLooseAmmo { get; set; }

    /// <summary>Type of ammunition this weapon uses (9mm, .45, Arrow, etc.).</summary>
    [JsonPropertyName("ammoType")]
    public string? AmmoType { get; set; }

    /// <summary>Available fire modes for this weapon.</summary>
    [JsonPropertyName("fireModes")]
    public List<string> FireModes { get; set; } = new() { "Single" };

    /// <summary>Number of rounds in a burst (for burst fire mode).</summary>
    [JsonPropertyName("burstSize")]
    public int BurstSize { get; set; } = 3;

    /// <summary>Number of rounds for suppressive fire.</summary>
    [JsonPropertyName("suppressiveRounds")]
    public int SuppressiveRounds { get; set; } = 10;

    /// <summary>Whether targets can attempt to dodge this weapon's attacks.</summary>
    [JsonPropertyName("isDodgeable")]
    public bool IsDodgeable { get; set; }

    /// <summary>Base SV modifier added to successful hits (legacy single-type).</summary>
    [JsonPropertyName("baseSVModifier")]
    public int BaseSVModifier { get; set; }

    /// <summary>Alias for BaseSVModifier for compatibility.</summary>
    [JsonPropertyName("damageModifier")]
    public int DamageModifier { get => BaseSVModifier; set => BaseSVModifier = value; }

    /// <summary>
    /// Per-damage-type SV modifiers for this ranged weapon.
    /// Format: {"Projectile": 4, "Energy": 2}
    /// When set, takes precedence over BaseSVModifier.
    /// </summary>
    [JsonPropertyName("damageModifiers")]
    public Dictionary<string, int>? DamageModifiers { get; set; }

    /// <summary>AV modifier from weapon quality (positive = more accurate).</summary>
    [JsonPropertyName("accuracyModifier")]
    public int AccuracyModifier { get; set; }

    // ========== Inherent AOE Properties (for grenades, rockets, etc.) ==========

    /// <summary>Whether the weapon itself causes area of effect damage (e.g., grenade, rocket).</summary>
    [JsonPropertyName("isInherentAOE")]
    public bool IsInherentAOE { get; set; }

    /// <summary>Default blast radius in meters (used if ammo doesn't specify).</summary>
    [JsonPropertyName("defaultBlastRadius")]
    public int DefaultBlastRadius { get; set; }

    /// <summary>Default blast falloff: "Linear", "Steep", or "Flat" (used if ammo doesn't specify).</summary>
    [JsonPropertyName("defaultBlastFalloff")]
    public string? DefaultBlastFalloff { get; set; }

    /// <summary>Total capacity including chamber.</summary>
    [JsonIgnore]
    public int TotalCapacity => Capacity + ChamberCapacity;

    /// <summary>
    /// The SV modifier per damage type, as the item editor shows them: the per-type modifiers,
    /// else the one legacy modifier as Projectile (the same reading as <see cref="GetWeaponDamageProfile"/>).
    /// </summary>
    public DamageTypeValues GetDamageValues() => DamageTypeValues.From(GetWeaponDamageProfile());

    /// <summary>
    /// Sets the per-type SV modifiers, and <see cref="BaseSVModifier"/> to the highest of them (never
    /// below 0): a ranged hit's SV adds that one number (<c>AttackOptions</c>, <c>RangedFire</c>).
    /// </summary>
    public void SetDamage(DamageTypeValues damage)
    {
        DamageModifiers = damage.ToNonZeroDictionary();
        BaseSVModifier = Math.Max(0, damage.Max);
    }

    /// <summary>
    /// Gets a WeaponDamageProfile from per-type modifiers or legacy single-type modifier.
    /// </summary>
    public WeaponDamageProfile? GetWeaponDamageProfile()
    {
        if (DamageModifiers != null && DamageModifiers.Count > 0)
        {
            var modifiers = new Dictionary<DamageType, int>();
            foreach (var kv in DamageModifiers)
            {
                if (Enum.TryParse<DamageType>(kv.Key, ignoreCase: true, out var dt))
                    modifiers[dt] = kv.Value;
            }
            if (modifiers.Count > 0)
                return new WeaponDamageProfile(modifiers);
        }

        // Fall back to legacy single modifier (applied to Projectile by default)
        if (BaseSVModifier != 0)
            return WeaponDamageProfile.FromSingle(DamageType.Projectile, BaseSVModifier);

        return null;
    }

    /// <summary>
    /// Gets the parsed reload type enum.
    /// </summary>
    public ReloadType GetReloadType()
    {
        return ReloadType?.ToLowerInvariant() switch
        {
            "none" => Combat.ReloadType.None,
            "magazine" => Combat.ReloadType.Magazine,
            "singleround" => Combat.ReloadType.SingleRound,
            "cylinder" => Combat.ReloadType.Cylinder,
            "belt" => Combat.ReloadType.Belt,
            "battery" => Combat.ReloadType.Battery,
            _ => Combat.ReloadType.Magazine
        };
    }

    /// <summary>
    /// Gets the available fire modes as enums.
    /// Note: AOE is no longer a fire mode - it's determined by weapon/ammo properties.
    /// </summary>
    public IEnumerable<FireMode> GetFireModes()
    {
        foreach (var mode in FireModes)
        {
            var fireMode = mode?.ToLowerInvariant() switch
            {
                "single" => FireMode.Single,
                "burst" => FireMode.Burst,
                "suppression" => FireMode.Suppression,
                "aoe" => (FireMode?)null, // Skip legacy AOE entries - it's now a property
                _ => FireMode.Single
            };
            if (fireMode.HasValue)
                yield return fireMode.Value;
        }
    }

    /// <summary>
    /// Checks if a specific fire mode is available.
    /// </summary>
    public bool HasFireMode(FireMode mode)
    {
        var modeName = mode.ToString();
        return FireModes.Any(m => m.Equals(modeName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The skill an attack with <paramref name="template"/> uses first: a ranged weapon's <see cref="RangedSkill"/>
    /// (its <see cref="Threa.Dal.Dto.ItemTemplate.RelatedSkill"/> is only for hitting someone with it in melee: a bow's
    /// is hand to hand), any other weapon's related skill, or a ranged weapon's without a ranged skill.
    /// </summary>
    public static string? AttackSkill(Threa.Dal.Dto.ItemTemplate template) =>
        FromJson(template.CustomProperties)?.RangedSkill is { } ranged && !string.IsNullOrWhiteSpace(ranged)
            ? ranged
            : template.RelatedSkill;

    /// <summary>
    /// Deserializes from JSON string.
    /// </summary>
    public static RangedWeaponProperties? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            var props = JsonSerializer.Deserialize<RangedWeaponProperties>(json);
            return props?.IsRangedWeapon == true ? props : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Serializes to JSON string.
    /// </summary>
    public string ToJson()
    {
        return JsonSerializer.Serialize(this, new JsonSerializerOptions
        {
            WriteIndented = false,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        });
    }
}
