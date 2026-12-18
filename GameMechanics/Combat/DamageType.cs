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
    /// Whether <paramref name="name"/> is one of the game's damage types (case-insensitive, common synonyms
    /// included - the same names <see cref="Parse"/> reads). A school's color damage type is checked with it
    /// (decision 51, stage 10c): null or one of these, nothing else.
    /// </summary>
    public static bool IsKnown(string? name)
    {
      if (string.IsNullOrWhiteSpace(name))
        return false;
      var trimmed = name.Trim();
      if (System.Enum.TryParse<DamageType>(trimmed, ignoreCase: true, out var parsed) &&
          System.Enum.IsDefined(parsed))
        return true;
      return trimmed.ToLowerInvariant() is "bludgeoning" or "blunt" or "crushing" or "slashing"
        or "puncture" or "stabbing" or "ballistic" or "bullet";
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