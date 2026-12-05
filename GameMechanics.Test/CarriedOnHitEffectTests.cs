using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Combat.Effects;
using GameMechanics.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// On-hit effects the attacker brings from its buffs and equipped items
/// (<see cref="AttackEffectService.CarriedGrants"/>, carried in
/// <see cref="TargetingAttackerData.CarriedOnHitGrants"/>): the defender's side applies the ones for
/// the target, the attacker's aftermath the ones for the attacker. Before, the defender's side passed
/// no attacker, so none of them ever applied.
/// </summary>
[TestClass]
public class CarriedOnHitEffectTests : TestBase
{
    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddGameMechanics();
    }

    private (CombatService Service, CharacterEdit Character) Setup()
    {
        var provider = InitServices();
        return (provider.GetRequiredService<CombatService>(), provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42));
    }

    private static AttackEffectGrant Grant(string name, bool criticalOnly = false, bool toAttacker = false) => new()
    {
        EffectName = name, EffectType = EffectType.Debuff, DurationRounds = 2, Source = "Ring of Venom",
        CriticalOnly = criticalOnly, AppliesToAttacker = toAttacker
    };

    private static TargetingInteraction Hit(int sv, TargetingAttackerData attacker, bool isHit = true) => new()
    {
        AttackerId = 1,
        DefenderId = 2,
        AttackerData = attacker,
        State = TargetingState.Resolved,
        Resolution = new TargetingResolutionData { IsHit = isHit, SuccessValue = sv, FATDamage = isHit ? 2 : 0 }
    };

    private static TargetingAttackerData Melee(int weaponTemplateId, params CarriedOnHitGrant[] carried) => new()
    {
        ActionType = TargetingActionType.MeleeAttack,
        WeaponTemplateId = weaponTemplateId,
        CarriedOnHitGrants = [.. carried]
    };

    [TestMethod]
    public async Task ApplyHitAsync_EffectCarriedFromAnEquippedItem_AppliedToTheTarget()
    {
        var (service, defender) = Setup();

        var outcome = await service.ApplyHitAsync(defender,
            Hit(2, Melee(0, new CarriedOnHitGrant(Grant("Venom"), Guid.NewGuid(), 500))));

        CollectionAssert.Contains(outcome.EffectsApplied.ToList(), "Venom");
        Assert.IsTrue(defender.Effects.Any(e => e.Name == "Venom"));
    }

    [TestMethod]
    public async Task ApplyHitAsync_EffectWithADuration_TimedFromTheTargetsClock()
    {
        var (service, defender) = Setup();
        defender.CurrentGameTimeSeconds = 10_000;

        await service.ApplyHitAsync(defender, Hit(2, Melee(0, new CarriedOnHitGrant(Grant("Venom"), Guid.NewGuid(), 500))));

        // 2 rounds from now, not from game time 0 (which would have it gone at once)
        var venom = defender.Effects.Single(e => e.Name == "Venom");
        Assert.AreEqual(10_006L, venom.ExpiresAtEpochSeconds);
        Assert.IsFalse(venom.IsExpired(10_003));
    }

    [TestMethod]
    [DataRow(true, true, DisplayName = "A shot from the rifle: its round's effect applied")]
    [DataRow(false, false, DisplayName = "A shot from another gun: not")]
    public async Task ApplyHitAsync_LoadedRoundsEffect_OnlyWithAShotFromItsWeapon(bool fromRifle, bool applied)
    {
        var (service, defender) = Setup();
        Guid rifle = Guid.NewGuid(), pistol = Guid.NewGuid();
        var round = new ItemTemplate
        {
            Name = "Venom Dart", ItemType = ItemType.Ammunition,
            Effects = [new ItemEffectDefinition { Name = "Venom", Trigger = ItemEffectTrigger.OnAttackWith, IsActive = true, DurationRounds = 2, ArmorRule = ArmorInteractionRule.IgnoreArmor }]
        };
        var attack = new TargetingAttackerData
        {
            ActionType = TargetingActionType.RangedAttack,
            WeaponItemId = fromRifle ? rifle : pistol,
            CarriedOnHitGrants = AttackEffectService.LoadedAmmoGrants(round, rifle, 0)
        };

        var outcome = await service.ApplyHitAsync(defender, Hit(2, attack));

        Assert.AreEqual(applied, outcome.EffectsApplied.Contains("Venom"));
    }

    [TestMethod]
    [DataRow(true, true, DisplayName = "A shot from the gun it's loaded in: Burning")]
    [DataRow(false, false, DisplayName = "Another gun's shot: no")]
    public async Task ApplyHitAsync_LoadedRoundsSpecialEffect_OnTheTargetOnlyFromItsGun(bool fromThatGun, bool applied)
    {
        var (service, defender) = Setup();
        Guid gun = Guid.NewGuid();
        var round = new ItemTemplate
        {
            Name = "Incendiary round", ItemType = ItemType.Ammunition,
            CustomProperties = """{"ammoType":"12mm","specialEffect":"Incendiary"}"""
        };
        var attack = new TargetingAttackerData
        {
            ActionType = TargetingActionType.RangedAttack,
            WeaponItemId = fromThatGun ? gun : Guid.NewGuid(),
            CarriedOnHitGrants = AttackEffectService.LoadedAmmoGrants(round, gun, 0)
        };

        var outcome = await service.ApplyHitAsync(defender, Hit(2, attack));

        Assert.AreEqual(applied, outcome.EffectsApplied.Contains("Burning"));
        if (applied)
            Assert.AreEqual("Incendiary round", defender.Effects.Single(e => e.Name == "Burning").Source, "Named after the round");
    }

    [TestMethod]
    public async Task ApplyHitAsync_CarriedFromTheWeaponInHand_NotAppliedTwice()
    {
        var (service, defender) = Setup();
        var sword = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Sword", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand, IsActive = true
        });

        // The weapon's own effects come from its template; its carried copy is skipped
        var outcome = await service.ApplyHitAsync(defender,
            Hit(2, Melee(sword.Id, new CarriedOnHitGrant(Grant("Venom"), Guid.NewGuid(), sword.Id))));

        Assert.AreEqual(0, outcome.EffectsApplied.Count);
        Assert.IsNull(outcome.Warning);
    }

    [TestMethod]
    [DataRow("other dagger", false, DisplayName = "The dagger in the other hand: not this attack's (Rocky 2026-12-04)")]
    [DataRow("dagger in hand", false, DisplayName = "The dagger in hand: from its template, not again")]
    [DataRow("ring", true, DisplayName = "A ring: with any attack")]
    public async Task ApplyHitAsync_CarriedFromAnEquippedItem_OnlyAWeaponTheAttackIsMadeWith(string source, bool applied)
    {
        var (service, defender) = Setup();
        var dagger = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Dagger", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand, IsActive = true
        });
        Guid inHand = Guid.NewGuid(), offHand = Guid.NewGuid();
        var carried = source switch
        {
            "other dagger" => new CarriedOnHitGrant(Grant("Venom"), offHand, dagger.Id, FromWeaponItem: true),
            "dagger in hand" => new CarriedOnHitGrant(Grant("Venom"), inHand, dagger.Id, FromWeaponItem: true),
            _ => new CarriedOnHitGrant(Grant("Venom"), Guid.NewGuid(), 500)
        };
        var attack = new TargetingAttackerData
        {
            ActionType = TargetingActionType.MeleeAttack,
            WeaponTemplateId = dagger.Id,
            MeleeWeaponItemId = inHand,
            CarriedOnHitGrants = [carried]
        };

        var outcome = await service.ApplyHitAsync(defender, Hit(2, attack));

        Assert.AreEqual(applied, outcome.EffectsApplied.Contains("Venom"));
    }

    [TestMethod]
    [DataRow(true, true, DisplayName = "Attacking with the sword: its self-buff")]
    [DataRow(false, false, DisplayName = "Attacking with the dagger in the other hand: not the sword's")]
    public void ApplyAttackerAftermath_EquippedWeaponsOwnEffect_OnlyWhenAttackingWithIt(bool withSword, bool applied)
    {
        var (service, attacker) = Setup();
        Guid sword = Guid.NewGuid(), dagger = Guid.NewGuid();
        var attack = new TargetingAttackerData
        {
            ActionType = TargetingActionType.MeleeAttack,
            WeaponTemplateId = withSword ? 10 : 20,
            MeleeWeaponItemId = withSword ? sword : dagger,
            CarriedOnHitGrants = [new CarriedOnHitGrant(Grant("Battle Fury", toAttacker: true), sword, 10, FromWeaponItem: true)]
        };

        service.ApplyAttackerAftermath(attacker, Hit(2, attack));

        Assert.AreEqual(applied, attacker.Effects.Any(e => e.Name == "Battle Fury"));
    }

    [TestMethod]
    [DataRow(77, true, DisplayName = "Attacking with that unarmed attack")]
    [DataRow(78, false, DisplayName = "Attacking with another")]
    public void ApplyAttackerAftermath_UnarmedAttacksOwnEffect_OnlyWithThatAttack(int weaponTemplateId, bool applied)
    {
        var (service, attacker) = Setup();

        service.ApplyAttackerAftermath(attacker,
            Hit(2, Melee(weaponTemplateId, new CarriedOnHitGrant(Grant("Chi", toAttacker: true), null, 77, OnlyWithThisWeapon: true))));

        Assert.AreEqual(applied, attacker.Effects.Any(e => e.Name == "Chi"));
    }

    [TestMethod]
    public async Task AttackOptions_MeleeWeapon_AttackKnowsTheItemInHand()
    {
        var (_, attacker) = Setup();
        var sword = new ItemTemplate { Id = 901, Name = "Sword", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand, IsActive = true };
        var item = new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = sword.Id, OwnerCharacterId = attacker.Id, IsEquipped = true,
            EquippedSlot = EquipmentSlot.MainHand, EquippedSlots = [EquipmentSlot.MainHand], Template = sword
        };

        var options = await AttackOptions.ForCharacterAsync(attacker, Services!.GetRequiredService<ICharacterItemDal>(),
            Services!.GetRequiredService<IItemTemplateDal>(), Services!.GetRequiredService<ISkillDal>(), [item]);
        var attack = options.BuildMelee(options.FindMeleeWeapon("Sword"));

        Assert.AreEqual(item.Id, attack.MeleeWeaponItemId);
        Assert.AreEqual(item.Id, attack.WeaponInHandItemId);
        Assert.AreEqual(Guid.Empty, attack.WeaponItemId, "Ammo tracking's weapon id stays unset for melee");
    }

    [TestMethod]
    public async Task AttackOptions_BonusDamage_TheLocalAttackCanReportIt()
    {
        var (_, attacker) = Setup();
        var state = new GameMechanics.Effects.Behaviors.ItemEffectState
        {
            BonusDamage = 2, BonusDamageType = DamageType.Energy, BonusDamageCondition = BonusDamageCondition.Always
        };
        var ring = new ItemTemplate
        {
            Id = 902, Name = "Ember Ring", ItemType = ItemType.Jewelry, EquipmentSlot = EquipmentSlot.FingerLeft1, IsActive = true,
            Effects = [new ItemEffectDefinition { Name = "Embers", Trigger = ItemEffectTrigger.OnAttackWith, IsActive = true, BehaviorState = state.Serialize() }]
        };
        var item = new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = ring.Id, OwnerCharacterId = attacker.Id, IsEquipped = true,
            EquippedSlot = EquipmentSlot.FingerLeft1, EquippedSlots = [EquipmentSlot.FingerLeft1], Template = ring
        };

        var options = await AttackOptions.ForCharacterAsync(attacker, Services!.GetRequiredService<ICharacterItemDal>(),
            Services!.GetRequiredService<IItemTemplateDal>(), Services!.GetRequiredService<ISkillDal>(), [item]);

        Assert.AreEqual("+2 Energy (always)", BonusDamagePart.Describe(options.BonusDamage(options.DefaultMeleeWeapon, critical: false)));
    }

    [TestMethod]
    public void EditorsAttackerEffect_OnAHit_PutOnTheAttackerAndItsExtraDamageHitsTheTarget()
    {
        var (service, attacker) = Setup();
        var state = new GameMechanics.Effects.Behaviors.ItemEffectState
        {
            AppliesToAttacker = true, BonusDamage = 2, BonusDamageType = DamageType.Energy,
            BonusDamageCondition = BonusDamageCondition.Always,
            Modifiers = [new GameMechanics.Effects.Behaviors.BuffModifier { Type = GameMechanics.Effects.Behaviors.BuffModifierType.Attribute, Target = "STR", Value = 1 }]
        };
        var bite = new ItemTemplate
        {
            Id = 77, Name = "Vampiric Bite", ItemType = ItemType.Weapon, IsActive = true,
            Effects = [new ItemEffectDefinition
            {
                Name = "Blood Rush", Trigger = ItemEffectTrigger.OnAttackWith, IsActive = true, DurationRounds = 2,
                EffectType = EffectType.ItemEffect, BehaviorState = state.Serialize()
            }]
        };
        var attack = Melee(77, [.. AttackEffectService.UnarmedAttackerGrants([bite])]);

        service.ApplyAttackerAftermath(attacker, Hit(2, attack));

        Assert.IsTrue(attacker.Effects.Any(e => e.Name == "Blood Rush"), "The attacker's effect");
        Assert.AreEqual(2, AttackEffectService.BonusDamageFor(attack, critical: false).Single(b => b.Type == DamageType.Energy).Amount,
            "Its extra damage still goes to the target");
    }

    [TestMethod]
    [DataRow(2, false, DisplayName = "Not a critical")]
    [DataRow(GameRules.CriticalSuccessValue, true, DisplayName = "Critical")]
    public async Task ApplyHitAsync_CriticalOnlyCarriedEffect_OnlyOnACritical(int sv, bool applied)
    {
        var (service, defender) = Setup();

        var outcome = await service.ApplyHitAsync(defender,
            Hit(sv, Melee(0, new CarriedOnHitGrant(Grant("Bleed", criticalOnly: true), Guid.NewGuid(), 500))));

        Assert.AreEqual(applied, outcome.EffectsApplied.Contains("Bleed"));
    }

    [TestMethod]
    public async Task ApplyHitAsync_EffectForTheAttacker_NotPutOnTheTarget()
    {
        var (service, defender) = Setup();

        var outcome = await service.ApplyHitAsync(defender,
            Hit(2, Melee(0, new CarriedOnHitGrant(Grant("Bloodlust", toAttacker: true), null, 0))));

        Assert.AreEqual(0, outcome.EffectsApplied.Count);
        Assert.IsFalse(defender.Effects.Any(e => e.Name == "Bloodlust"));
    }

    [TestMethod]
    [DataRow(true, DisplayName = "Hit")]
    [DataRow(false, DisplayName = "Miss")]
    public void ApplyAttackerAftermath_EffectForTheAttacker_OnlyOnAHit(bool isHit)
    {
        var (service, attacker) = Setup();

        var outcome = service.ApplyAttackerAftermath(attacker,
            Hit(2, Melee(0, new CarriedOnHitGrant(Grant("Bloodlust", toAttacker: true), null, 0)), isHit));

        Assert.AreEqual(isHit, attacker.Effects.Any(e => e.Name == "Bloodlust"));
        Assert.AreEqual(isHit, outcome.Changed);
        if (isHit)
            CollectionAssert.AreEqual(new[] { "Bloodlust" }, outcome.EffectsApplied.ToArray());
    }

    [TestMethod]
    public async Task AttackOptions_EquippedItemEffects_CarriedIntoTheAttackAndKeptWhenChoicesChange()
    {
        var (_, attacker) = Setup();
        var ring = new ItemTemplate
        {
            Id = 900, Name = "Ring of Venom", ItemType = ItemType.Jewelry, EquipmentSlot = EquipmentSlot.FingerLeft1, IsActive = true,
            Effects =
            [
                new ItemEffectDefinition { Name = "Venom", EffectType = EffectType.Debuff, Trigger = ItemEffectTrigger.OnAttackWith, DurationRounds = 2, IsActive = true },
                new ItemEffectDefinition { Name = "Bleed", EffectType = EffectType.Debuff, Trigger = ItemEffectTrigger.OnCritical, DurationRounds = 2, IsActive = true },
                new ItemEffectDefinition { Name = "Glow", EffectType = EffectType.Buff, Trigger = ItemEffectTrigger.WhileEquipped, IsActive = true }
            ]
        };
        var item = new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = ring.Id, OwnerCharacterId = attacker.Id, IsEquipped = true,
            EquippedSlot = EquipmentSlot.FingerLeft1, EquippedSlots = [EquipmentSlot.FingerLeft1], Template = ring
        };

        var options = await AttackOptions.ForCharacterAsync(attacker, Services!.GetRequiredService<ICharacterItemDal>(),
            Services!.GetRequiredService<IItemTemplateDal>(), Services!.GetRequiredService<ISkillDal>(), [item]);
        var attack = options.BuildMelee().With(new AttackChoices { IsMoving = true });

        var carried = attack.CarriedOnHitGrants;
        Assert.AreEqual(2, carried.Count, "On Attack With and On Critical, not While Equipped");
        Assert.IsFalse(carried.Single(c => c.Grant.EffectName == "Venom").Grant.CriticalOnly);
        Assert.IsTrue(carried.Single(c => c.Grant.EffectName == "Bleed").Grant.CriticalOnly);
        Assert.IsTrue(carried.All(c => c.SourceItemId == item.Id));
    }
}
