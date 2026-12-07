using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Combat.Effects;
using GameMechanics.Effects;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// On-hit effects carry their next effect (Rocky 2026-12-06): the timed effect an attack puts on
/// the target or the attacker starts its next effect when it runs its course, as an On Use effect's
/// does (design/EFFECTS_SYSTEM.md "When an Effect Ends: the Next Effect"), whichever way it came:
/// the weapon's template, the loaded round, the attacker's equipped items or buffs.
/// </summary>
[TestClass]
public class OnHitNextEffectTests : TestBase
{
    private const long Start = 10_000;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddGameMechanics();
    }

    private (CombatService Service, CharacterEdit Character) Setup()
    {
        var provider = InitServices();
        var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.CurrentGameTimeSeconds = Start;
        return (provider.GetRequiredService<CombatService>(), character);
    }

    // What the venom leaves behind when it wears off
    private static NextEffect Weakness() => new()
    {
        EffectType = EffectType.Debuff, Name = "Weakness", Description = "Shaky after the venom", DurationSeconds = 9,
        BehaviorState = new EffectState { ASModifier = -1 }.Serialize()
    };

    // A 2-round effect for the target (or the attacker), with a next effect
    private static ItemEffectDefinition Venom(string name = "Venom", bool toAttacker = false) => new()
    {
        Name = name, EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.OnAttackWith, IsActive = true,
        DurationRounds = 2, ArmorRule = ArmorInteractionRule.IgnoreArmor,
        BehaviorState = toAttacker ? new ItemEffectState { AppliesToAttacker = true }.Serialize() : null,
        NextEffect = Weakness()
    };

    private static TargetingInteraction Hit(TargetingAttackerData attacker) => new()
    {
        AttackerId = 1,
        DefenderId = 2,
        AttackerData = attacker,
        State = TargetingState.Resolved,
        Resolution = new TargetingResolutionData { IsHit = true, SuccessValue = 2, FATDamage = 2 }
    };

    // The effect runs its course 2 rounds after the hit: the next effect starts then, on the same character
    private static void AssertNextEffectFollows(CharacterEdit character, string effectName)
    {
        var effect = character.Effects.Single(e => e.Name == effectName);
        Assert.AreEqual("Weakness", effect.NextEffect?.Name, "The effect put on carries its next effect");

        character.Effects.EndOfRound(Start + 3);
        Assert.IsFalse(character.Effects.HasEffect("Weakness"), "Still running");

        character.Effects.EndOfRound(Start + 6);
        Assert.IsFalse(character.Effects.HasEffect(effectName), "It ran its course");
        var weakness = character.Effects.Single(e => e.Name == "Weakness");
        Assert.AreEqual(Start + 6, weakness.CreatedAtEpochSeconds, "Timed from when the effect ended");
        Assert.AreEqual(Start + 15, weakness.ExpiresAtEpochSeconds);
        Assert.AreEqual(EffectType.Debuff, weakness.EffectType);
    }

    [TestMethod]
    public async Task ApplyHitAsync_WeaponsOnAttackEffectWithANextEffect_StartsOnTheTargetWhenItRunsOut()
    {
        var (service, defender) = Setup();
        var sword = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Venom Blade", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand, IsActive = true,
            Effects = [Venom()]
        });

        // The weapon's effects are read from its template at the defender's side
        var outcome = await service.ApplyHitAsync(defender, Hit(new TargetingAttackerData
        {
            ActionType = TargetingActionType.MeleeAttack, WeaponTemplateId = sword.Id
        }));

        CollectionAssert.Contains(outcome.EffectsApplied.ToList(), "Venom");
        AssertNextEffectFollows(defender, "Venom");
    }

    [TestMethod]
    public async Task ApplyHitAsync_EffectRemovedEarly_NoNextEffect()
    {
        var (service, defender) = Setup();
        var sword = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Venom Blade", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand, IsActive = true,
            Effects = [Venom()]
        });
        await service.ApplyHitAsync(defender, Hit(new TargetingAttackerData
        {
            ActionType = TargetingActionType.MeleeAttack, WeaponTemplateId = sword.Id
        }));

        // Cured before it ran its course
        defender.Effects.RemoveEffect(defender.Effects.Single(e => e.Name == "Venom").Id);
        defender.Effects.EndOfRound(Start + 6);

        Assert.IsFalse(defender.Effects.HasEffect("Weakness"));
    }

    [TestMethod]
    public async Task ApplyHitAsync_EquippedItemsEffectCarriedIntoTheAttack_KeepsItsNextEffect()
    {
        var (service, defender) = Setup();
        var attacker = Services!.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        var ring = new ItemTemplate
        {
            Id = 910, Name = "Ring of Venom", ItemType = ItemType.Jewelry, EquipmentSlot = EquipmentSlot.FingerLeft1, IsActive = true,
            Effects = [Venom()]
        };
        var item = new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = ring.Id, OwnerCharacterId = attacker.Id, IsEquipped = true,
            EquippedSlot = EquipmentSlot.FingerLeft1, EquippedSlots = [EquipmentSlot.FingerLeft1], Template = ring
        };

        // Taken when the attack is built and carried in it, as the live attack is
        var options = await AttackOptions.ForCharacterAsync(attacker, Services!.GetRequiredService<ICharacterItemDal>(),
            Services!.GetRequiredService<IItemTemplateDal>(), Services!.GetRequiredService<ISkillDal>(), [item]);
        var attack = options.BuildMelee().With(new AttackChoices { IsMoving = true });
        Assert.AreEqual("Weakness", attack.CarriedOnHitGrants.Single(c => c.Grant.EffectName == "Venom").Grant.NextEffect?.Name);

        await service.ApplyHitAsync(defender, Hit(attack));

        AssertNextEffectFollows(defender, "Venom");
    }

    [TestMethod]
    public async Task ApplyHitAsync_LoadedRoundsItemEffect_KeepsItsNextEffect()
    {
        var (service, defender) = Setup();
        Guid rifle = Guid.NewGuid();
        var round = new ItemTemplate { Name = "Venom Dart", ItemType = ItemType.Ammunition, Effects = [Venom()] };

        await service.ApplyHitAsync(defender, Hit(new TargetingAttackerData
        {
            ActionType = TargetingActionType.RangedAttack,
            WeaponItemId = rifle,
            CarriedOnHitGrants = AttackEffectService.LoadedAmmoGrants(round, rifle, 0)
        }));

        AssertNextEffectFollows(defender, "Venom");
    }

    [TestMethod]
    public async Task ApplyHitAsync_RoundsStructuredOnHitEffect_NextEffectKeptInItsSettings()
    {
        var (service, defender) = Setup();
        Guid rifle = Guid.NewGuid();
        // The round's settings are JSON (the item template's custom properties)
        var settings = new AmmunitionProperties
        {
            IsAmmunition = true, AmmoType = "Dart",
            OnHitEffect = new AttackEffectGrant
            {
                EffectName = "Venom", EffectType = EffectType.Debuff, DurationRounds = 2,
                ArmorRule = ArmorInteractionRule.IgnoreArmor, NextEffect = Weakness()
            }
        };
        var round = new ItemTemplate { Name = "Venom Dart", ItemType = ItemType.Ammunition, CustomProperties = settings.ToJson() };

        await service.ApplyHitAsync(defender, Hit(new TargetingAttackerData
        {
            ActionType = TargetingActionType.RangedAttack,
            WeaponItemId = rifle,
            CarriedOnHitGrants = AttackEffectService.LoadedAmmoGrants(round, rifle, 0)
        }));

        AssertNextEffectFollows(defender, "Venom");
    }

    [TestMethod]
    public async Task ApplyHitAsync_BuffsOnHitEffect_NextEffectKeptInTheBuffsState()
    {
        var (service, defender) = Setup();
        var attacker = Services!.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        attacker.CurrentGameTimeSeconds = Start;
        var onHit = new AttackEffectGrant
        {
            EffectName = "Venom", EffectType = EffectType.Debuff, DurationRounds = 2,
            ArmorRule = ArmorInteractionRule.IgnoreArmor, NextEffect = Weakness()
        };
        // The buff keeps its on-hit effect in its behavior state (JSON)
        var buffState = SpellBuffState.CreateAttackBuff(name: "Venom Strike", durationRounds: 50, onHitEffect: onHit);
        var buff = Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Buff, "Venom Strike", (string?)null, (long?)150, buffState.Serialize(), Start);
        Assert.IsTrue(attacker.Effects.AddEffect(buff));

        var carried = AttackEffectService.CarriedGrants(attacker, []);
        Assert.AreEqual("Weakness", carried.Single(c => c.Grant.EffectName == "Venom").Grant.NextEffect?.Name);

        await service.ApplyHitAsync(defender, Hit(new TargetingAttackerData
        {
            ActionType = TargetingActionType.MeleeAttack, CarriedOnHitGrants = carried
        }));

        AssertNextEffectFollows(defender, "Venom");
    }

    [TestMethod]
    public async Task ApplyAttackerAftermath_EffectForTheAttacker_StartsItsNextEffectOnTheAttacker()
    {
        var (service, attacker) = Setup();
        var blade = new ItemTemplate
        {
            Id = 911, Name = "Berserker Blade", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand, IsActive = true,
            Effects = [Venom("Battle Fury", toAttacker: true)]
        };
        var item = new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = blade.Id, OwnerCharacterId = attacker.Id, IsEquipped = true,
            EquippedSlot = EquipmentSlot.MainHand, EquippedSlots = [EquipmentSlot.MainHand], Template = blade
        };
        var options = await AttackOptions.ForCharacterAsync(attacker, Services!.GetRequiredService<ICharacterItemDal>(),
            Services!.GetRequiredService<IItemTemplateDal>(), Services!.GetRequiredService<ISkillDal>(), [item]);
        var attack = options.BuildMelee(options.FindMeleeWeapon("Berserker Blade"));

        var outcome = service.ApplyAttackerAftermath(attacker, Hit(attack));

        CollectionAssert.Contains(outcome.EffectsApplied.ToList(), "Battle Fury");
        AssertNextEffectFollows(attacker, "Battle Fury");
    }

    [TestMethod]
    public void ApplyAttackerAftermath_UnarmedAttacksEffectForTheAttacker_KeepsItsNextEffect()
    {
        var (service, attacker) = Setup();
        var kick = new ItemTemplate
        {
            Id = 77, Name = "Kick", ItemType = ItemType.Weapon, IsActive = true,
            Effects = [Venom("Adrenaline", toAttacker: true)]
        };

        service.ApplyAttackerAftermath(attacker, Hit(new TargetingAttackerData
        {
            ActionType = TargetingActionType.MeleeAttack, WeaponTemplateId = 77,
            CarriedOnHitGrants = AttackEffectService.UnarmedAttackerGrants([kick])
        }));

        AssertNextEffectFollows(attacker, "Adrenaline");
    }
}
