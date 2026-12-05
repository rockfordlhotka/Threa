using System;
using System.Collections.Generic;
using System.Linq;
using GameMechanics.Effects.Behaviors;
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
    private static MultiDamageResolutionResult Resolve(int baseSV, WeaponDamageProfile weapon, IReadOnlyList<BonusDamagePart> bonus, List<ArmorInfo>? armor = null) =>
        new MultiDamageResolver(new DeterministicDiceRoller()).Resolve(new MultiDamageRequest
        {
            BaseSV = baseSV,
            WeaponDamage = weapon,
            BonusDamage = bonus,
            HitLocation = HitLocation.Torso,
            ArmorPieces = armor ?? []
        });

    private static int Sum(IReadOnlyList<BonusDamagePart> bonus, DamageType type) =>
        bonus.Where(b => b.Type == type).Sum(b => b.Amount);

    // Torso armor that stops a Cutting SV 7 outright, or lets it through; no Energy rating
    private static List<ArmorInfo>? Armor(string armor) => armor switch
    {
        "none" => null,
        _ => [new ArmorInfo
        {
            Name = "Plate", CoveredLocations = [HitLocation.Torso], HasDurability = false,
            Absorption = new() { [DamageType.Cutting] = armor == "stops" ? 30 : 1 }
        }]
    };

    [TestMethod]
    [DataRow(BonusDamageCondition.Always, "none", true)]
    [DataRow(BonusDamageCondition.Always, "stops", true, DisplayName = "Always: the blaster's blast lands even when the bolt is soaked")]
    [DataRow(BonusDamageCondition.Penetrates, "none", true)]
    [DataRow(BonusDamageCondition.Penetrates, "through", true)]
    [DataRow(BonusDamageCondition.Penetrates, "stops", false, DisplayName = "Penetrates: venom needs the blade through")]
    [DataRow(BonusDamageCondition.ArmorPenetrated, "none", false, DisplayName = "Armor penetrated: nothing special on a soft target")]
    [DataRow(BonusDamageCondition.ArmorPenetrated, "through", true)]
    [DataRow(BonusDamageCondition.ArmorPenetrated, "stops", false)]
    [DataRow(BonusDamageCondition.NoArmor, "none", true)]
    [DataRow(BonusDamageCondition.NoArmor, "through", false, DisplayName = "No armor: hollow-point against armor")]
    public void Resolve_BonusCondition_DecidesWhetherItsPassHappens(BonusDamageCondition condition, string armor, bool energyPass)
    {
        var result = Resolve(3, WeaponDamageProfile.FromSingle(DamageType.Cutting, 4),
            [new(DamageType.Energy, 2, condition)], Armor(armor));

        Assert.AreEqual(energyPass, result.PerTypeResults.Any(r => r.DamageType == DamageType.Energy));
        Assert.AreEqual(armor == "stops", result.PerTypeResults.Single(r => r.DamageType == DamageType.Cutting).FullyAbsorbed);
        if (energyPass)
            Assert.AreEqual(5, result.PerTypeResults.Single(r => r.DamageType == DamageType.Energy).IncomingSV);
    }

    [TestMethod]
    public void Resolve_PenetratingBonusOfTheWeaponsType_IsAPassAfterTheWeapons()
    {
        var result = Resolve(3, WeaponDamageProfile.FromSingle(DamageType.Cutting, 4),
            [new(DamageType.Cutting, 2, BonusDamageCondition.Penetrates)]);

        CollectionAssert.AreEqual(new[] { 7, 5 }, result.PerTypeResults.Select(r => r.IncomingSV).ToArray(),
            "Whether it applies isn't known until the weapon's damage is resolved");
    }

    [TestMethod]
    public void Resolve_BonusTypeOfItsOwn_DoesNotCountAsTheWeaponGettingThrough()
    {
        // An always-on Energy pass gets through the armor's 0 Energy; the Cutting is stopped, so
        // the venom (penetrating only) isn't dealt
        var result = Resolve(3, WeaponDamageProfile.FromSingle(DamageType.Cutting, 4),
            [new(DamageType.Energy, 2), new(DamageType.Piercing, 1, BonusDamageCondition.Penetrates)], Armor("stops"));

        Assert.IsFalse(result.PerTypeResults.Single(r => r.DamageType == DamageType.Energy).FullyAbsorbed);
        Assert.IsFalse(result.PerTypeResults.Any(r => r.DamageType == DamageType.Piercing));
    }

    [TestMethod]
    public void UnarmedAttackerGrants_EditorsBonusDamage_ReadWithItsTypeAndCondition()
    {
        var state = new ItemEffectState { BonusDamage = 3, BonusDamageType = DamageType.Bashing, BonusDamageCondition = BonusDamageCondition.ArmorPenetrated };
        var punch = new ItemTemplate
        {
            Id = 77, Name = "Power Punch",
            Effects = [new ItemEffectDefinition { Name = "Shock", Trigger = ItemEffectTrigger.OnAttackWith, IsActive = true, BehaviorState = state.Serialize() }]
        };

        var grant = AttackEffectService.UnarmedAttackerGrants([punch]).Single().Grant;

        Assert.AreEqual(3, grant.BonusDamage);
        Assert.AreEqual(DamageType.Bashing, grant.BonusDamageType);
        Assert.AreEqual(BonusDamageCondition.ArmorPenetrated, grant.BonusDamageCondition);
    }

    [TestMethod]
    public void ItemEffectState_WithoutBonus_WritesNoBonusFields()
    {
        StringAssert.DoesNotMatch(new ItemEffectState().Serialize(),
            new System.Text.RegularExpressions.Regex("bonus", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
    }

    [TestMethod]
    [DataRow(false, true, DisplayName = "The editor's state with only bonus damage: damage, no effect record")]
    [DataRow(true, false, DisplayName = "With a modifier: an effect too")]
    public void IsDamageOnly_EditorsState_OnlyWithoutModifiers(bool withModifier, bool damageOnly)
    {
        var state = new ItemEffectState { BonusDamage = 2, BonusDamageType = DamageType.Energy, BonusDamageCondition = BonusDamageCondition.Always };
        if (withModifier)
            state.Modifiers.Add(new BuffModifier { Type = BuffModifierType.Attribute, Target = "STR", Value = -1 });

        Assert.AreEqual(damageOnly, new AttackEffectGrant { EffectName = "Flame", BonusDamage = 2, BehaviorState = state.Serialize() }.IsDamageOnly);
    }

    [TestMethod]
    public void LocalDamageResolution_NoExtraDamage_OnePass()
    {
        var hit = new DamageRequest { IncomingSV = 3, DamageType = DamageType.Cutting, HitLocation = HitLocation.Torso };

        var passes = LocalDamageResolution.Resolve(new DeterministicDiceRoller(), hit, []);

        Assert.AreEqual(1, passes.Count);
        Assert.AreEqual(DamageType.Cutting, passes[0].DamageType);
    }

    [TestMethod]
    public void LocalDamageResolution_ExtraDamage_TheWeaponsPassFirstThenItsOwn()
    {
        var hit = new DamageRequest { IncomingSV = 3, DamageType = DamageType.Cutting, HitLocation = HitLocation.Torso };

        var passes = LocalDamageResolution.Resolve(new DeterministicDiceRoller(), hit,
            [new(DamageType.Energy, 2), new(DamageType.Cutting, 1)]);

        Assert.AreEqual(2, passes.Count);
        Assert.AreEqual((DamageType.Cutting, 4), (passes[0].DamageType, passes[0].IncomingSV), "The weapon's, with its own type's extra");
        Assert.AreEqual((DamageType.Energy, 5), (passes[1].DamageType, passes[1].IncomingSV));
    }

    [TestMethod]
    public void Describe_Parts_InPlainWords()
    {
        Assert.AreEqual("+2 Energy (always), +1 Piercing (if the weapon gets through)",
            BonusDamagePart.Describe([new(DamageType.Energy, 2), new(DamageType.Piercing, 1, BonusDamageCondition.Penetrates)]));
        Assert.AreEqual("", BonusDamagePart.Describe([]));
    }

    [TestMethod]
    public void CriticalExtra_CriticalOnlyBonuses_OnlyWhatACriticalAdds()
    {
        IReadOnlyList<BonusDamagePart> normal = [new(DamageType.Energy, 2)];
        IReadOnlyList<BonusDamagePart> onCritical = [new(DamageType.Energy, 5), new(DamageType.Cutting, 1, BonusDamageCondition.Penetrates)];

        var extra = BonusDamagePart.CriticalExtra(normal, onCritical);

        CollectionAssert.AreEqual(
            new[] { new BonusDamagePart(DamageType.Energy, 3), new BonusDamagePart(DamageType.Cutting, 1, BonusDamageCondition.Penetrates) },
            extra.ToArray());
        Assert.AreEqual(0, BonusDamagePart.CriticalExtra(normal, normal).Count, "No critical-only bonus: nothing extra");
    }

    [TestMethod]
    public void Resolve_BonusOfAnotherType_ItsOwnPassAtTheHitsSvPlusTheBonus()
    {
        var result = Resolve(3, WeaponDamageProfile.FromSingle(DamageType.Cutting, 4), [new(DamageType.Energy, 2)]);

        Assert.AreEqual(2, result.PerTypeResults.Count);
        Assert.AreEqual(7, result.PerTypeResults.Single(r => r.DamageType == DamageType.Cutting).IncomingSV);
        Assert.AreEqual(5, result.PerTypeResults.Single(r => r.DamageType == DamageType.Energy).IncomingSV);
    }

    [TestMethod]
    public void Resolve_BonusOfTheWeaponsType_AddsToItsModifier()
    {
        var result = Resolve(3, WeaponDamageProfile.FromSingle(DamageType.Cutting, 4), [new(DamageType.Cutting, 2)]);

        Assert.AreEqual(9, result.PerTypeResults.Single().IncomingSV, "One Cutting pass at 3 + 4 + 2");
    }

    [TestMethod]
    public void Resolve_PlusZeroWeaponWithABonus_KeepsTheWeaponsType()
    {
        // A Cutting +0 sword deals Cutting at the base SV; a bonus type mustn't make it "the only non-zero type"
        var result = Resolve(3, WeaponDamageProfile.FromSingle(DamageType.Cutting, 0), [new(DamageType.Energy, 2)]);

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
    [DataRow(false, 6, DisplayName = "Not a critical: the critical-only bonus doesn't count")]
    [DataRow(true, 9, DisplayName = "Critical: it does")]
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
                // An effect for the attacker: its extra damage still hits the target
                new CarriedOnHitGrant(Bonus(4, DamageType.Energy, toAttacker: true), null, 0),
                // An unarmed attack's bonus counts only when the attack is made with it
                new CarriedOnHitGrant(Bonus(6, DamageType.Bashing), null, 99, OnlyWithThisWeapon: true)
            ]
        };

        var bonus = AttackEffectService.BonusDamageFor(attack, critical);

        Assert.AreEqual(energy, Sum(bonus, DamageType.Energy));
        Assert.IsFalse(bonus.Any(b => b.Type == DamageType.Bashing));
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

        Assert.AreEqual(energy, Sum(bonus, DamageType.Energy));
        Assert.AreEqual(1, Sum(bonus, DamageType.Bashing));
    }

    [TestMethod]
    [DataRow(true, 4, DisplayName = "Fired from the gun it's loaded in")]
    [DataRow(false, 0, DisplayName = "Another gun's shot")]
    public void BonusDamageFor_LoadedRound_OnlyWithAShotFromItsWeapon(bool fromThatGun, int bashing)
    {
        Guid launcher = Guid.NewGuid();
        var state = new ItemEffectState { BonusDamage = 4, BonusDamageType = DamageType.Bashing, BonusDamageCondition = BonusDamageCondition.ArmorPenetrated };
        var heat = new ItemTemplate
        {
            Name = "HEAT round", ItemType = ItemType.Ammunition,
            Effects = [new ItemEffectDefinition { Name = "Behind-armor blast", Trigger = ItemEffectTrigger.OnAttackWith, IsActive = true, BehaviorState = state.Serialize() }]
        };
        var attack = new TargetingAttackerData
        {
            ActionType = TargetingActionType.RangedAttack,
            WeaponTemplateId = 50,
            WeaponItemId = fromThatGun ? launcher : Guid.NewGuid(),
            CarriedOnHitGrants = AttackEffectService.LoadedAmmoGrants(heat, launcher, 50)
        };

        var bonus = AttackEffectService.BonusDamageFor(attack, critical: false);

        Assert.AreEqual(bashing, Sum(bonus, DamageType.Bashing));
        if (fromThatGun)
            Assert.AreEqual(BonusDamageCondition.ArmorPenetrated, bonus.Single().Condition);
    }

    [TestMethod]
    public void BonusDamageFor_SpecialAmmo_CountsItsBonusButNotTheAmmoModifier()
    {
        // The round loaded in the gun, with a special effect and a damage modifier (already in the ranged SV)
        Guid gun = Guid.NewGuid();
        var round = new ItemTemplate
        {
            Name = "9mm hollow-point", ItemType = ItemType.Ammunition,
            CustomProperties = """{"ammoType":"9mm","specialEffect":"Hollow-Point","damageModifier":3}"""
        };
        var attack = new TargetingAttackerData
        {
            ActionType = TargetingActionType.RangedAttack,
            WeaponTemplateId = 5, WeaponItemId = gun,
            AmmoDamageModifier = 3,
            CarriedOnHitGrants = AttackEffectService.LoadedAmmoGrants(round, gun, 5)
        };

        var bonus = AttackEffectService.BonusDamageFor(attack, critical: false);

        Assert.AreEqual(new BonusDamagePart(DamageType.Projectile, 2, BonusDamageCondition.NoArmor), bonus.Single(),
            "Hollow-point: increased damage to unarmored targets");
    }

    [TestMethod]
    public void LoadedAmmoGrants_RoundsStructuredOnHitEffect_CarriedWithItsBonus()
    {
        // The ammunition settings' structured on-hit effect (it takes precedence over the special effect)
        var round = new ItemTemplate
        {
            Name = "Venom dart", ItemType = ItemType.Ammunition,
            CustomProperties = """{"ammoType":"dart","specialEffect":"Shock","onHitEffect":{"effectName":"Venom","bonusDamage":2,"bonusDamageType":4,"durationRounds":3}}"""
        };

        var carried = AttackEffectService.LoadedAmmoGrants(round, Guid.NewGuid(), 5).Single();

        Assert.AreEqual("Venom", carried.Grant.EffectName);
        Assert.AreEqual("Venom dart", carried.Grant.Source);
        Assert.IsTrue(carried.FromLoadedAmmo);
    }

    [TestMethod]
    [DataRow("Hollow-Point", "Expanded Wound")]
    [DataRow("shock", "Shocked")]
    [DataRow("Armor-Piercing", null, DisplayName = "Armor-piercing: the penetration modifier, no effect")]
    [DataRow("Tracer", null)]
    [DataRow("", null)]
    public void ParseSpecialEffect_Names_TheOneReading(string name, string? effect)
    {
        Assert.AreEqual(effect, AmmunitionProperties.ParseSpecialEffect(name, "Ammo")?.EffectName);
    }

    [TestMethod]
    public void KnownSpecialEffects_EveryNameParses()
    {
        foreach (var (name, _) in AmmunitionProperties.KnownSpecialEffects)
            Assert.IsTrue(name is "Armor-Piercing" or "Tracer" || AmmunitionProperties.ParseSpecialEffect(name, "Ammo") != null, name);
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
