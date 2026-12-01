using System.Collections.Generic;

namespace GameMechanics.Combat
{
  /// <summary>
  /// Result of damage resolution after defense sequence.
  /// </summary>
  public class DamageResolutionResult
  {
    /// <summary>
    /// The original incoming SV from the attack.
    /// </summary>
    public int IncomingSV { get; init; }

    /// <summary>
    /// The hit location struck.
    /// </summary>
    public HitLocation HitLocation { get; init; }

    /// <summary>
    /// The damage type of the attack.
    /// </summary>
    public DamageType DamageType { get; init; }

    /// <summary>
    /// The damage class of the attack.
    /// </summary>
    public int DamageClass { get; init; }

    /// <summary>
    /// The armor skill check roll (4dF+).
    /// </summary>
    public int ArmorSkillRoll { get; init; }

    /// <summary>
    /// The armor skill RV (roll + AS - 8).
    /// </summary>
    public int ArmorSkillRV { get; init; }

    /// <summary>
    /// Bonus absorption from armor skill check.
    /// </summary>
    public int ArmorSkillBonus { get; init; }

    /// <summary>
    /// Records of each absorption step (shield, then armor layers).
    /// </summary>
    public List<AbsorptionRecord> AbsorptionSteps { get; init; } = new();

    /// <summary>
    /// Total SV absorbed by all defenses, in the attack's damage class.
    /// </summary>
    public int TotalAbsorbed { get; init; }

    /// <summary>
    /// Final SV after all absorption (penetrating damage).
    /// </summary>
    public int PenetratingSV { get; init; }

    /// <summary>
    /// The damage class <see cref="PenetratingSV"/> is in: the last shield/armor layer's
    /// class, or the attack's when nothing absorbed.
    /// </summary>
    public int PenetratingDamageClass { get; init; } = 1;

    /// <summary>
    /// The target's damage class the damage was rolled in.
    /// </summary>
    public int TargetDamageClass { get; init; } = 1;

    /// <summary>
    /// The SV the damage was rolled at: <see cref="PenetratingSV"/> scaled from
    /// <see cref="PenetratingDamageClass"/> to <see cref="TargetDamageClass"/>.
    /// </summary>
    public int DamageSV { get; init; }

    /// <summary>
    /// The damage dice roll result (new dice-based system).
    /// </summary>
    public DamageRollResult? DamageRoll { get; init; }

    /// <summary>
    /// The final damage result based on penetrating SV (legacy, for compatibility).
    /// </summary>
    public DamageResult FinalDamage { get; init; } = DamageResult.None;

    /// <summary>
    /// Whether a wound was caused.
    /// </summary>
    public bool CausedWound => DamageRoll?.Wounds > 0 || FinalDamage.CausesWound;

    /// <summary>
    /// Number of wounds inflicted.
    /// </summary>
    public int WoundCount => DamageRoll?.Wounds ?? (FinalDamage.CausesWound ? 1 : 0);

    /// <summary>
    /// FAT damage to apply.
    /// </summary>
    public int FatigueDamage => DamageRoll?.FatigueDamage ?? FinalDamage.FatigueDamage;

    /// <summary>
    /// VIT damage to apply.
    /// </summary>
    public int VitalityDamage => DamageRoll?.VitalityDamage ?? FinalDamage.VitalityDamage;

    /// <summary>
    /// Whether all damage was absorbed (no damage roll). Note an unarmored
    /// SV 0 hit still deals damage (SV 0 = 1d6÷3), so this is not simply PenetratingSV &lt;= 0.
    /// </summary>
    public bool FullyAbsorbed => DamageRoll == null;

    /// <summary>
    /// Human-readable summary.
    /// </summary>
    public string Summary { get; init; } = string.Empty;
  }
}
