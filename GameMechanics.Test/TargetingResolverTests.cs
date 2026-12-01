using System.Linq;
using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Tests for TargetingResolver (the attacker/defender targeting workflow).
/// </summary>
[TestClass]
public class TargetingResolverTests : TestBase
{
  // Passive defense: TV = Dodge AS - 1 = 8. Attacker skill 10 + roll 0 = AV 10 -> SV 2.
  private static TargetingDefenderData PassiveDefender() => new()
  {
    DefenseType = DefenseType.Passive,
    DodgeAS = 9
  };

  private static TargetingAttackerData MeleeAttacker(int physicalityAS, bool usePhysicality = true) => new()
  {
    ActionType = TargetingActionType.MeleeAttack,
    SkillAS = 10,
    WeaponDamageClass = 1,
    UsePhysicality = usePhysicality,
    PhysicalityAS = physicalityAS
  };

  #region Physicality damage bonus

  /// <summary>
  /// Spec: "Roll: Physicality AS + 4dF+ vs TV 8; RV = Physicality Roll - 8",
  /// then apply the RVS chart (positive RV adds SV, negative RV costs the attacker AV).
  /// </summary>
  [TestMethod]
  [DataRow(12, 0, 4, 2, 0, 0, DisplayName = "AS 12, roll 0: RV 4 -> +2 SV")]
  [DataRow(10, 0, 2, 1, 0, 0, DisplayName = "AS 10, roll 0: RV 2 -> +1 SV")]
  [DataRow(8, 0, 0, 0, 0, 0, DisplayName = "AS 8, roll 0: RV 0 -> no effect")]
  [DataRow(4, 1, -3, 0, -1, 1, DisplayName = "AS 4, roll +1: RV -3 -> -1 AV for 1 round")]
  [DataRow(2, -3, -9, 0, -3, 3, DisplayName = "AS 2, roll -3: RV -9 -> -3 AV for 3 rounds")]
  [DataRow(1, -1, -8, 0, -2, 2, DisplayName = "AS 1, roll -1: RV -8 -> -2 AV for 2 rounds")]
  public void ResolveMeleeAttack_PhysicalityCheck_UsesPhysicalityASAndRvsChart(
    int physicalityAS, int physicalityRoll, int expectedRV, int expectedSVBonus, int expectedAVPenalty, int expectedRounds)
  {
    var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0, physicalityRoll);

    var result = TargetingResolver.ResolveMeleeAttack(MeleeAttacker(physicalityAS), PassiveDefender(), dice);

    Assert.IsTrue(result.IsHit);
    Assert.AreEqual(expectedRV, result.PhysicalityRV);
    Assert.AreEqual(expectedSVBonus, result.PhysicalitySVBonus);
    Assert.AreEqual(2 + expectedSVBonus, result.SuccessValue);
    Assert.AreEqual(expectedAVPenalty, result.PhysicalityAVPenalty);
    Assert.AreEqual(expectedRounds, result.PhysicalityPenaltyRounds);
  }

  [TestMethod]
  public void ResolveMeleeAttack_PhysicalityBonus_IncreasesDamage()
  {
    // Base SV 2 -> 3 FAT. Physicality AS 12 + 0 = RV 4 -> +2 SV -> SV 4 -> 5 FAT / 1 VIT.
    var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0, 0);

    var result = TargetingResolver.ResolveMeleeAttack(MeleeAttacker(12), PassiveDefender(), dice);

    var expected = CombatResultTables.GetDamage(4);
    Assert.AreEqual(expected.FatigueDamage, result.FATDamage);
    Assert.AreEqual(expected.VitalityDamage, result.VITDamage);
  }

  [TestMethod]
  public void ResolveMeleeAttack_Miss_NoPhysicalityCheck()
  {
    // Roll -5 -> AV 5 vs TV 8 -> miss
    var dice = new DeterministicDiceRoller().Queue4dFPlusResults(-5, 4);

    var result = TargetingResolver.ResolveMeleeAttack(MeleeAttacker(12), PassiveDefender(), dice);

    Assert.IsFalse(result.IsHit);
    Assert.IsNull(result.PhysicalityRV);
    Assert.AreEqual(0, result.PhysicalityAVPenalty);
  }

  [TestMethod]
  public void ResolveMeleeAttack_PhysicalityNotUsed_NoPhysicalityCheck()
  {
    var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0, 4);

    var result = TargetingResolver.ResolveMeleeAttack(MeleeAttacker(12, usePhysicality: false), PassiveDefender(), dice);

    Assert.IsTrue(result.IsHit);
    Assert.IsNull(result.PhysicalityRV);
    Assert.AreEqual(2, result.SuccessValue);
  }

  [TestMethod]
  public void ApplyPhysicalityPenalty_NegativePenalty_AddsAttackDebuff()
  {
    var provider = InitServices();
    var dp = provider.GetRequiredService<Csla.IDataPortal<CharacterEdit>>();
    var effectPortal = provider.GetRequiredService<Csla.IChildDataPortal<EffectRecord>>();
    var c = dp.Create(42);

    var debuff = DebuffBehavior.ApplyPhysicalityPenalty(c, effectPortal, -2, 2, "Off-balance: -2 AV for 2 rounds");

    Assert.IsNotNull(debuff);
    var added = c.Effects.Single(e => e.EffectType == EffectType.Debuff);
    Assert.AreEqual(-2, DebuffState.Deserialize(added.BehaviorState).AttackPenalty);
    Assert.AreEqual("Physicality Check", added.Source);
  }

  [TestMethod]
  public void ApplyPhysicalityPenalty_NoPenalty_AddsNothing()
  {
    var provider = InitServices();
    var dp = provider.GetRequiredService<Csla.IDataPortal<CharacterEdit>>();
    var effectPortal = provider.GetRequiredService<Csla.IChildDataPortal<EffectRecord>>();
    var c = dp.Create(42);

    var debuff = DebuffBehavior.ApplyPhysicalityPenalty(c, effectPortal, 0, 0, null);

    Assert.IsNull(debuff);
    Assert.IsFalse(c.Effects.Any(e => e.EffectType == EffectType.Debuff));
  }

  #endregion

  #region Ranged ammo modifier

  private static TargetingAttackerData RangedAttacker(int weaponSV, int ammoModifier, int damageClass = 1) => new()
  {
    ActionType = TargetingActionType.RangedAttack,
    SkillAS = 10,
    WeaponSVModifier = weaponSV,
    AmmoDamageModifier = ammoModifier,
    WeaponDamageClass = damageClass,
    CurrentLoadedAmmo = 5
  };

  /// <summary>
  /// Ammo damage modifier is an SV modifier (FirearmAttackResolver: sv = base + RV/2 + ammo),
  /// not an addition to the weapon's damage class.
  /// </summary>
  [TestMethod]
  [DataRow(0, 0, 2, DisplayName = "No modifiers: SV 2")]
  [DataRow(1, 0, 3, DisplayName = "Weapon +1: SV 3")]
  [DataRow(0, 2, 4, DisplayName = "Ammo +2: SV 4")]
  [DataRow(1, 2, 5, DisplayName = "Weapon +1, ammo +2: SV 5")]
  [DataRow(0, -1, 1, DisplayName = "Ammo -1: SV 1")]
  public void ResolveRangedAttack_AmmoDamageModifier_AddsToSV(int weaponSV, int ammoModifier, int expectedEffectiveSV)
  {
    // Base TV 8 (no range), skill 10 + roll 0 = AV 10 -> SV 2
    var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0);

    var result = TargetingResolver.ResolveRangedAttack(RangedAttacker(weaponSV, ammoModifier), new TargetingDefenderData(), dice);

    var expected = CombatResultTables.GetDamage(expectedEffectiveSV);
    Assert.IsTrue(result.IsHit);
    Assert.AreEqual(1, result.DamageClass);
    Assert.AreEqual(expected.FatigueDamage, result.FATDamage);
    Assert.AreEqual(expected.VitalityDamage, result.VITDamage);
  }

  [TestMethod]
  public void ResolveRangedAttack_AmmoDamageModifier_DoesNotChangeDamageClass()
  {
    var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0);

    var result = TargetingResolver.ResolveRangedAttack(RangedAttacker(0, 3, damageClass: 2), new TargetingDefenderData(), dice);

    Assert.AreEqual(2, result.DamageClass);
  }

  #endregion
}
