using System.Collections.Generic;
using System.Linq;

namespace GameMechanics.Combat;

/// <summary>
/// Resolves damage for attacks with multiple simultaneous damage types.
/// Rolls armor skill check once, then processes each damage type independently
/// through shield/armor absorption.
/// </summary>
public class MultiDamageResolver
{
  private const int ArmorSkillTV = GameRules.StandardTV;

  private readonly DamageResolver _damageResolver;
  private readonly IDiceRoller _diceRoller;

  public MultiDamageResolver(IDiceRoller diceRoller)
  {
    _diceRoller = diceRoller;
    _damageResolver = new DamageResolver(diceRoller);
  }

  /// <summary>
  /// Resolves an attack's damage, one pass per damage type the weapon deals.
  /// </summary>
  /// <remarks>
  /// In a profile with non-zero modifiers, a +0 entry means "none of this type" and is
  /// skipped. A profile whose entries are all +0 is a weapon dealing those types at the base
  /// SV (a Cutting +0 sword deals Cutting, with its AP offset / SV max), not Bashing; only a
  /// profile with no entries falls back to Bashing. The request's shield and armor are
  /// cloned, so the caller's objects are never changed; durability loss is reported in the
  /// absorption records.
  /// </remarks>
  public MultiDamageResolutionResult Resolve(MultiDamageRequest request)
  {
    var damageTypes = request.WeaponDamage.GetNonZeroTypes().ToList();
    if (damageTypes.Count == 0)
      damageTypes = request.WeaponDamage.GetAll().ToList();
    if (damageTypes.Count == 0)
      damageTypes.Add(new KeyValuePair<DamageType, int>(DamageType.Bashing, 0));

    // Bonus damage: onto the weapon's modifier for that type, else a pass of its own
    foreach (var (bonusType, bonus) in request.BonusDamage)
    {
      if (bonus == 0)
        continue;
      int at = damageTypes.FindIndex(t => t.Key == bonusType);
      if (at >= 0)
        damageTypes[at] = new KeyValuePair<DamageType, int>(bonusType, damageTypes[at].Value + bonus);
      else
        damageTypes.Add(new KeyValuePair<DamageType, int>(bonusType, bonus));
    }

    // Roll armor skill check ONCE for all damage types
    int armorRoll = _diceRoller.Roll4dFPlus();
    int armorTotal = request.DefenderArmorAS + armorRoll;
    int armorRV = armorTotal - ArmorSkillTV;
    int armorBonus = CalculateArmorSkillBonus(armorRV);

    // Clone shield/armor so durability consumption is shared across types
    var shieldClone = request.Shield?.Clone();
    var armorClones = request.ArmorPieces.Select(a => a.Clone()).ToList();

    var perTypeResults = new List<DamageResolutionResult>();

    foreach (var typeEntry in damageTypes)
    {
      int effectiveSV = request.BaseSV + typeEntry.Value;
      // SV 0 is still a hit (damage table: SV 0 = 1d6÷3)
      if (effectiveSV < 0)
        continue;

      var entry = request.WeaponDamage.GetEntry(typeEntry.Key);

      var damageRequest = new DamageRequest
      {
        IncomingSV = effectiveSV,
        DamageType = typeEntry.Key,
        DamageClass = request.DamageClass,
        TargetDamageClass = request.TargetDamageClass,
        HitLocation = request.HitLocation,
        DefenderArmorAS = request.DefenderArmorAS,
        ShieldBlockSucceeded = request.ShieldBlockSucceeded,
        ShieldBlockRV = request.ShieldBlockRV,
        Shield = shieldClone,
        ArmorPieces = armorClones,
        ApOffset = entry.ApOffset,
        SvMax = entry.SvMax
      };

      var result = _damageResolver.Resolve(damageRequest, armorBonus, armorRoll, armorRV);
      perTypeResults.Add(result);

      // The shared armor skill bonus applies to the first armor layer of each type's pass.
      // Shield/armor durability is consumed cumulatively via the shared clones.
    }

    return new MultiDamageResolutionResult
    {
      PerTypeResults = perTypeResults,
      ArmorSkillRoll = armorRoll,
      ArmorSkillRV = armorRV,
      ArmorSkillBonus = armorBonus
    };
  }

  private static int CalculateArmorSkillBonus(int rv)
  {
    return rv switch
    {
      <= -9 => -3,
      -8 or -7 => -2,
      -6 or -5 => -2,
      -4 or -3 => -1,
      >= -2 and <= 1 => 0,
      2 or 3 => 1,
      >= 4 and <= 7 => 2,
      >= 8 and <= 11 => 3,
      >= 12 => 4
    };
  }
}
