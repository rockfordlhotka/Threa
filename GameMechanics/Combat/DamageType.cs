namespace GameMechanics.Combat
{
  /// <summary>
  /// Types of damage in combat.
  /// Armor absorption values are defined per damage type.
  /// </summary>
  public enum DamageType
  {
    /// <summary>
    /// Impact damage from blunt weapons (maces, clubs, fists).
    /// </summary>
    Bashing,

    /// <summary>
    /// Slashing damage from edged weapons (swords, axes).
    /// </summary>
    Cutting,

    /// <summary>
    /// Puncture damage from pointed weapons (daggers, spears).
    /// </summary>
    Piercing,

    /// <summary>
    /// Ranged projectile damage (arrows, bolts, bullets).
    /// </summary>
    Projectile,

    /// <summary>
    /// Magical or technological energy damage (fire, lightning, plasma).
    /// </summary>
    Energy
  }

  /// <summary>
  /// Reads damage type names as stored on item templates and weapon options.
  /// </summary>
  public static class DamageTypeNames
  {
    /// <summary>
    /// Whether <paramref name="name"/> is one of the game's five damage type names (case-insensitive, and
    /// nothing else: not a synonym <see cref="Parse"/> also reads, not an enum's numeric value - "1" would
    /// parse as Cutting). A school's color damage type is checked with it (decision 51, stage 10c): null or
    /// one of these five, nothing else; the school edit stores the canonical name (task C finding 6).
    /// </summary>
    public static bool IsKnown(string? name)
    {
      if (string.IsNullOrWhiteSpace(name))
        return false;
      var trimmed = name.Trim();
      return System.Array.Exists(System.Enum.GetNames<DamageType>(),
        n => string.Equals(n, trimmed, System.StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Parses a damage type name (case-insensitive), accepting common synonyms
    /// ("Bludgeoning"/"Blunt" = Bashing, "Slashing" = Cutting, "Puncture" = Piercing,
    /// "Ballistic" = Projectile). Returns <paramref name="fallback"/> for an empty or
    /// unknown name.
    /// </summary>
    public static DamageType Parse(string? name, DamageType fallback = DamageType.Bashing)
    {
      if (string.IsNullOrWhiteSpace(name))
        return fallback;
      if (System.Enum.TryParse<DamageType>(name.Trim(), ignoreCase: true, out var parsed) &&
          System.Enum.IsDefined(parsed))
        return parsed;

      return name.Trim().ToLowerInvariant() switch
      {
        "bludgeoning" or "blunt" or "crushing" => DamageType.Bashing,
        "slashing" => DamageType.Cutting,
        "puncture" or "stabbing" => DamageType.Piercing,
        "ballistic" or "bullet" => DamageType.Projectile,
        _ => fallback
      };
    }
  }
}