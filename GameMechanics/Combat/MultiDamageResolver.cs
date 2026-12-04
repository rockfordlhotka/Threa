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

    // The weapon's own passes: the first ones (bonus types of their own are added after them)
    int weaponPasses = damageTypes.Count;
    bool armored = request.ArmorPieces.Any(a => a.IsIntact && a.CoversLocation(request.HitLocation));

    // Bonus damage known to apply before anything is resolved (Always; NoArmor at an unarmored
    // location): onto the weapon's modifier for that type, else a pass of its own
    var afterWeapon = new List<BonusDamagePart>();
    foreach (var part in request.BonusDamage)
    {
      if (part.Amount == 0)
        continue;
      switch (part.Condition)
      {
        case BonusDamageCondition.NoArmor when armored:
          continue;
        case BonusDamageCondition.ArmorPenetrated when !armored:
          continue;
        case BonusDamageCondition.Penetrates or BonusDamageCondition.ArmorPenetrated:
          afterWeapon.Add(part);
          continue;
      }
      int at = damageTypes.FindIndex(t => t.Key == part.Type);
      if (at >= 0)
        damageTypes[at] = new KeyValuePair<DamageType, int>(part.Type, damageTypes[at].Value + part.Amount);
      else
        damageTypes.Add(new KeyValuePair<DamageType, int>(part.Type, part.Amount));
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

    bool weaponGotThrough = false;
    for (int i = 0; i < damageTypes.Count; i++)
    {
      var result = ResolvePass(damageTypes[i].Key, damageTypes[i].Value);
      if (result != null && i < weaponPasses && !result.FullyAbsorbed)
        weaponGotThrough = true;
    }

    // Bonus damage that needs the weapon's damage to get through: its own pass, if it did
    if (weaponGotThrough)
    {
      foreach (var group in afterWeapon.GroupBy(p => p.Type))
        ResolvePass(group.Key, group.Sum(p => p.Amount));
    }

    return new MultiDamageResolutionResult
    {
      PerTypeResults = perTypeResults,
      ArmorSkillRoll = armorRoll,
      ArmorSkillRV = armorRV,
      ArmorSkillBonus = armorBonus
    };

    DamageResolutionResult? ResolvePass(DamageType type, int modifier)
    {
      int effectiveSV = request.BaseSV + modifier;
      // SV 0 is still a hit (damage table: SV 0 = 1d6÷3)
      if (effectiveSV < 0)
        return null;

      var entry = request.WeaponDamage.GetEntry(type);

      var damageRequest = new DamageRequest
      {
        IncomingSV = effectiveSV,
        DamageType = type,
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

      // The shared armor skill bonus applies to the first armor layer of each type's pass.
      // Shield/armor durability is consumed cumulatively via the shared clones.
      var result = _damageResolver.Resolve(damageRequest, armorBonus, armorRoll, armorRV);
      perTypeResults.Add(result);
      return result;
    }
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
