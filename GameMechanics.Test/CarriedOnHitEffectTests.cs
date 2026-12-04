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
