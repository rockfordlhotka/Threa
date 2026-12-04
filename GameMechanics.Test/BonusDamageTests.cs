using System;
using System.Collections.Generic;
using System.Linq;
using GameMechanics.Combat;
using GameMechanics.Combat.Effects;
using GameMechanics.Messaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Bonus damage (Rocky 2026-12-04): an effect's "+M Energy" on a sword that deals S Cutting is a
/// second damage type at the hit's SV + M, with its own damage roll, resolved against armor
/// separately; the same type adds to the weapon's modifier.
/// </summary>
[TestClass]
public class BonusDamageTests
{
    private static MultiDamageResolutionResult Resolve(int baseSV, WeaponDamageProfile weapon, Dictionary<DamageType, int> bonus) =>
        new MultiDamageResolver(new DeterministicDiceRoller()).Resolve(new MultiDamageRequest
        {
            BaseSV = baseSV,
            WeaponDamage = weapon,
            BonusDamage = bonus,
            HitLocation = HitLocation.Torso
        });

    [TestMethod]
    public void Resolve_BonusOfAnotherType_ItsOwnPassAtTheHitsSvPlusTheBonus()
    {
        var result = Resolve(3, WeaponDamageProfile.FromSingle(DamageType.Cutting, 4), new() { [DamageType.Energy] = 2 });

        Assert.AreEqual(2, result.PerTypeResults.Count);
        Assert.AreEqual(7, result.PerTypeResults.Single(r => r.DamageType == DamageType.Cutting).IncomingSV);
        Assert.AreEqual(5, result.PerTypeResults.Single(r => r.DamageType == DamageType.Energy).IncomingSV);
    }

    [TestMethod]
    public void Resolve_BonusOfTheWeaponsType_AddsToItsModifier()
    {
        var result = Resolve(3, WeaponDamageProfile.FromSingle(DamageType.Cutting, 4), new() { [DamageType.Cutting] = 2 });

        Assert.AreEqual(9, result.PerTypeResults.Single().IncomingSV, "One Cutting pass at 3 + 4 + 2");
    }

    [TestMethod]
    public void Resolve_PlusZeroWeaponWithABonus_KeepsTheWeaponsType()
    {
        // A Cutting +0 sword deals Cutting at the base SV; a bonus type mustn't make it "the only non-zero type"
        var result = Resolve(3, WeaponDamageProfile.FromSingle(DamageType.Cutting, 0), new() { [DamageType.Energy] = 2 });

        Assert.AreEqual(3, result.PerTypeResults.Single(r => r.DamageType == DamageType.Cutting).IncomingSV);
        Assert.AreEqual(5, result.PerTypeResults.Single(r => r.DamageType == DamageType.Energy).IncomingSV);
    }

    private static AttackEffectGrant Bonus(int damage, DamageType type, bool criticalOnly = false, bool toAttacker = false)
    {
        var grant = AttackEffectGrant.CreateBonusDamage(damage, type, "Flame");
        grant.CriticalOnly = criticalOnly;
        grant.AppliesToAttacker = toAttacker;
        return grant;
    }

    [TestMethod]
    [DataRow(false, 2, DisplayName = "Not a critical: the critical-only bonus doesn't count")]
    [DataRow(true, 5, DisplayName = "Critical: it does")]
    public void BonusDamageFor_CarriedGrants_CountedByTheirRules(bool critical, int energy)
    {
        var attack = new TargetingAttackerData
        {
            ActionType = TargetingActionType.MeleeAttack,
            WeaponTemplateId = 10,
            CarriedOnHitGrants =
            [
                new CarriedOnHitGrant(Bonus(2, DamageType.Energy), Guid.NewGuid(), 10),
                new CarriedOnHitGrant(Bonus(3, DamageType.Energy, criticalOnly: true), null, 0),
                new CarriedOnHitGrant(Bonus(4, DamageType.Energy, toAttacker: true), null, 0),
                // An unarmed attack's bonus counts only when the attack is made with it
                new CarriedOnHitGrant(Bonus(6, DamageType.Bashing), null, 99, OnlyWithThisWeapon: true)
            ]
        };

        var bonus = AttackEffectService.BonusDamageFor(attack, critical);

        Assert.AreEqual(energy, bonus.GetValueOrDefault(DamageType.Energy));
        Assert.IsFalse(bonus.ContainsKey(DamageType.Bashing));
    }

    [TestMethod]
    [DataRow(true, 2, DisplayName = "The flaming sword in hand: its bonus counts")]
    [DataRow(false, 0, DisplayName = "The flaming sword in the other hand: not this attack's damage")]
    public void BonusDamageFor_EquippedWeapon_OnlyWhenTheAttackIsMadeWithIt(bool attackWithSword, int energy)
    {
        Guid sword = Guid.NewGuid(), dagger = Guid.NewGuid();
        var attack = new TargetingAttackerData
        {
            ActionType = TargetingActionType.MeleeAttack,
            WeaponTemplateId = attackWithSword ? 10 : 20,
            MeleeWeaponItemId = attackWithSword ? sword : dagger,
            CarriedOnHitGrants =
            [
                new CarriedOnHitGrant(Bonus(2, DamageType.Energy), sword, 10, FromWeaponItem: true),
                // A ring's bonus counts with any attack
                new CarriedOnHitGrant(Bonus(1, DamageType.Bashing), Guid.NewGuid(), 30)
            ]
        };

        var bonus = AttackEffectService.BonusDamageFor(attack, critical: false);

        Assert.AreEqual(energy, bonus.GetValueOrDefault(DamageType.Energy));
        Assert.AreEqual(1, bonus.GetValueOrDefault(DamageType.Bashing));
    }

    [TestMethod]
    public void BonusDamageFor_SpecialAmmo_CountsItsBonusButNotTheAmmoModifier()
    {
        var attack = new TargetingAttackerData
        {
            ActionType = TargetingActionType.RangedAttack,
            AmmoSpecialEffect = "Hollow-Point",
            AmmoDamageModifier = 3 // already in the ranged SV
        };

        var bonus = AttackEffectService.BonusDamageFor(attack, critical: false);

        Assert.AreEqual(1, bonus.Count);
        Assert.AreEqual(2, bonus[DamageType.Projectile]);
    }

    [TestMethod]
    public void ResolveMeleeAttack_CarriedBonus_AddsAnEnergyPass()
    {
        var attack = new TargetingAttackerData
        {
            ActionType = TargetingActionType.MeleeAttack,
            SkillAS = 20,
            DamageType = DamageType.Cutting,
            WeaponSVModifier = 4,
            WeaponDamageClass = 1,
            CarriedOnHitGrants = [new CarriedOnHitGrant(Bonus(2, DamageType.Energy), null, 0)]
        };
        var defender = new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 0, DamageClass = 1 };

        var result = TargetingResolver.ResolveMeleeAttack(attack, defender, new DeterministicDiceRoller());

        Assert.IsTrue(result.IsHit);
        var energy = result.DamageByType.Single(r => r.DamageType == DamageType.Energy);
        var cutting = result.DamageByType.Single(r => r.DamageType == DamageType.Cutting);
        Assert.AreEqual(cutting.IncomingSV - 4 + 2, energy.IncomingSV, "The hit's SV + the bonus, beside the sword's own pass");
    }

    [TestMethod]
    public void IsDamageOnly_BonusWithoutDuration_IsNotAnEffect()
    {
        Assert.IsTrue(AttackEffectGrant.CreateBonusDamage(2, DamageType.Energy, "Flame").IsDamageOnly);
        Assert.IsFalse(new AttackEffectGrant { EffectName = "Burning", BonusDamage = 2, DurationRounds = 3 }.IsDamageOnly,
            "With a duration it's an effect too");
        Assert.IsTrue(new AttackEffectGrant { EffectName = "Flame", BonusDamage = 2, BehaviorState = """{"bonusDamage":2,"bonusDamageType":"Energy"}""" }.IsDamageOnly,
            "An item effect's state holding only its bonus damage");
        Assert.IsFalse(new AttackEffectGrant { EffectName = "Hex", BonusDamage = 2, BehaviorState = """{"bonusDamage":2,"modifiers":[]}""" }.IsDamageOnly,
            "A state with more than the bonus damage is an effect too");
    }
}
