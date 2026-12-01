using System.Collections.Generic;
using System.Linq;
using GameMechanics.Combat;
using GameMechanics.Messaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GameMechanics.Test;

/// <summary>
/// SV 0 is a hit (GAME_RULES_SPECIFICATION.md: "SV ≥ 0 indicates a successful attack")
/// and the damage table maps SV 0 to 1d6÷3.
/// </summary>
[TestClass]
public class DamageResolverSvZeroTests
{
  private static ArmorInfo Plate(HitLocation location, int absorption) => new()
  {
    ItemId = "plate-1",
    Name = "Plate",
    CoveredLocations = [location],
    DamageClass = 1,
    Absorption = new() { { DamageType.Cutting, absorption } },
    CurrentDurability = 100,
    MaxDurability = 100,
    LayerOrder = 0
  };

  private static DamageRequest Request(int sv, params ArmorInfo[] armor) => new()
  {
    IncomingSV = sv,
    DamageType = DamageType.Cutting,
    DamageClass = 1,
    HitLocation = HitLocation.Torso,
    DefenderArmorAS = 8,
    ArmorPieces = armor.ToList()
  };

  [TestMethod]
  [DataRow(1, 1, DisplayName = "1d6 roll 1 -> 1 (minimum 1)")]
  [DataRow(3, 1, DisplayName = "1d6 roll 3 -> 1")]
  [DataRow(6, 2, DisplayName = "1d6 roll 6 -> 2")]
  public void Resolve_UnarmoredSvZero_DealsOneD6DividedBy3(int d6Roll, int expectedDamage)
  {
    var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0).QueueDiceRolls(d6Roll);
    var resolver = new DamageResolver(dice);

    var result = resolver.Resolve(Request(0));

    Assert.IsFalse(result.FullyAbsorbed);
    Assert.IsNotNull(result.DamageRoll);
    Assert.AreEqual(6, result.DamageRoll.DiceSpec.Sides);
    Assert.AreEqual(3, result.DamageRoll.DiceSpec.Divisor);
    Assert.AreEqual(expectedDamage, result.DamageRoll.DamageValue);
    Assert.AreEqual(expectedDamage, result.FatigueDamage);
    Assert.IsFalse(result.Summary.Contains("All damage absorbed"));
  }

  [TestMethod]
  public void Resolve_SvZeroArmorElsewhere_DealsDamage()
  {
    var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0).QueueDiceRolls(6);
    var resolver = new DamageResolver(dice);

    var result = resolver.Resolve(Request(0, Plate(HitLocation.LeftArm, 5)));

    Assert.IsFalse(result.FullyAbsorbed);
    Assert.AreEqual(2, result.FatigueDamage);
  }

  /// <summary>
  /// Armor bringing SV to exactly 0 is treated as fully absorbed (unchanged behaviour;
  /// the spec does not say otherwise, and SvMax treats "remaining SV 0" as stopped).
  /// </summary>
  [TestMethod]
  public void Resolve_ArmorAbsorbsToExactlyZero_FullyAbsorbed()
  {
    var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0).QueueDiceRolls(6);
    var resolver = new DamageResolver(dice);

    var result = resolver.Resolve(Request(3, Plate(HitLocation.Torso, 3)));

    Assert.AreEqual(0, result.PenetratingSV);
    Assert.IsTrue(result.FullyAbsorbed);
    Assert.AreEqual(0, result.FatigueDamage);
  }

  [TestMethod]
  public void Resolve_SvZeroOnArmoredLocation_FullyAbsorbed()
  {
    var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0).QueueDiceRolls(6);
    var resolver = new DamageResolver(dice);

    var result = resolver.Resolve(Request(0, Plate(HitLocation.Torso, 3)));

    Assert.IsTrue(result.FullyAbsorbed);
    Assert.AreEqual(0, result.FatigueDamage);
  }

  [TestMethod]
  public void Resolve_NegativeSv_NoDamage()
  {
    var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0).QueueDiceRolls(6);
    var resolver = new DamageResolver(dice);

    var result = resolver.Resolve(Request(-1));

    Assert.IsTrue(result.FullyAbsorbed);
    Assert.IsNull(result.DamageRoll);
  }

  [TestMethod]
  public void MultiDamageResolve_TypeAtSvZeroUnarmored_DealsDamage()
  {
    var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0).SetDefaults(diceResult: 6);
    var resolver = new MultiDamageResolver(dice);

    var request = new MultiDamageRequest
    {
      BaseSV = 2,
      WeaponDamage = new WeaponDamageProfile(new Dictionary<DamageType, int>
      {
        { DamageType.Cutting, 1 },
        { DamageType.Energy, -2 } // effective SV 0
      }),
      DamageClass = 1,
      HitLocation = HitLocation.Torso,
      DefenderArmorAS = 8,
      ArmorPieces = new List<ArmorInfo>()
    };

    var result = resolver.Resolve(request);

    var energy = result.PerTypeResults.SingleOrDefault(r => r.DamageType == DamageType.Energy);
    Assert.IsNotNull(energy);
    Assert.AreEqual(0, energy.IncomingSV);
    Assert.IsFalse(energy.FullyAbsorbed);
    Assert.AreEqual(2, energy.FatigueDamage);
  }

  [TestMethod]
  public void ResolveMeleeAttack_MultiTypeAtSvZero_IncludesSvZeroDamage()
  {
    // Skill 10 + roll 0 = AV 10 vs passive TV 8 -> SV 2; Cutting +2 -> SV 4, Energy -2 -> SV 0
    var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0);
    var attacker = new TargetingAttackerData
    {
      ActionType = TargetingActionType.MeleeAttack,
      SkillAS = 10,
      WeaponDamageClass = 1,
      UsePhysicality = false,
      WeaponDamageModifiers = new Dictionary<string, int> { { "Cutting", 2 }, { "Energy", -2 } }
    };
    var defender = new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 };

    var result = TargetingResolver.ResolveMeleeAttack(attacker, defender, dice);

    var sv4 = CombatResultTables.GetDamage(4);
    var sv0 = CombatResultTables.GetDamage(0);
    Assert.AreEqual(sv4.FatigueDamage + sv0.FatigueDamage, result.FATDamage);
    Assert.AreEqual(sv4.VitalityDamage + sv0.VitalityDamage, result.VITDamage);
  }
}
