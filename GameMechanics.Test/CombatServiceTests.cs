using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

[TestClass]
public class CombatServiceTests : TestBase
{
    protected override void ConfigureAdditionalServices(IServiceCollection services)
        => services.AddGameMechanics();

    private (CombatService service, CharacterEdit character) Setup()
    {
        var provider = InitServices();
        var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.ActionPoints.Available = 6;
        character.Fatigue.Value = 10;
        return (provider.GetRequiredService<CombatService>(), character);
    }

    private static TargetingInteraction Resolved(TargetingResolutionData resolution, TargetingAttackerData? attacker = null) => new()
    {
        AttackerId = 1,
        DefenderId = 2,
        AttackerData = attacker ?? new TargetingAttackerData(),
        State = TargetingState.Resolved,
        Resolution = resolution
    };

    #region Costs

    [TestMethod]
    [DataRow(ActionCostType.OneAPOneFat, 0, 0, 1, 1)]
    [DataRow(ActionCostType.TwoAP, 0, 0, 2, 0)]
    [DataRow(ActionCostType.OneAPOneFat, 2, 1, 3, 2)]
    public void PayAttackCost_CostTypeAndBoosts_ChargesApAndFat(
        ActionCostType costType, int apBoost, int fatBoost, int expectedAP, int expectedFAT)
    {
        var (service, c) = Setup();

        service.PayAttackCost(c, new TargetingAttackerData { ActionCostType = costType, APBoost = apBoost, FATBoost = fatBoost });

        Assert.AreEqual(6 - expectedAP, c.ActionPoints.Available);
        Assert.AreEqual(10 - expectedFAT, c.Fatigue.Value);
        Assert.AreEqual(1, c.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    public void RefundAttackCost_AfterPay_RestoresApFatAndActionCount()
    {
        var (service, c) = Setup();
        var data = new TargetingAttackerData { ActionCostType = ActionCostType.OneAPOneFat, APBoost = 1, FATBoost = 1 };

        service.PayAttackCost(c, data);
        service.RefundAttackCost(c, data);

        Assert.AreEqual(6, c.ActionPoints.Available);
        Assert.AreEqual(10, c.Fatigue.Value);
        Assert.AreEqual(0, c.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    [DataRow(DefenseType.Passive, false, false, DisplayName = "Passive defense is free")]
    [DataRow(DefenseType.Parry, true, false, DisplayName = "Parry in parry mode is free")]
    [DataRow(DefenseType.Parry, false, true, DisplayName = "Parry outside parry mode costs")]
    [DataRow(DefenseType.Dodge, false, true, DisplayName = "Dodge costs")]
    [DataRow(DefenseType.ShieldBlock, false, true, DisplayName = "Shield block costs")]
    public void PayDefenseCost_DefenseType_ChargesOnlyActiveDefense(DefenseType type, bool inParryMode, bool expectCharged)
    {
        var (service, c) = Setup();

        bool charged = service.PayDefenseCost(c, new TargetingDefenderData
        {
            DefenseType = type,
            IsInParryMode = inParryMode,
            DefenseCostType = ActionCostType.OneAPOneFat
        });

        Assert.AreEqual(expectCharged, charged);
        Assert.AreEqual(expectCharged ? 5 : 6, c.ActionPoints.Available);
        Assert.AreEqual(expectCharged ? 9 : 10, c.Fatigue.Value);
    }

    #endregion

    #region Defender equipment

    [TestMethod]
    public async Task AttachDefenderEquipmentAsync_UnlearnedArmorAndShield_UseLevelZero()
    {
        var (service, c) = Setup();
        var skillDal = Services!.GetRequiredService<ISkillDal>();
        await skillDal.SaveSkillAsync(new Skill { Id = "armor", Name = CombatService.ArmorSkillName, PrimaryAttribute = "END" });
        await skillDal.SaveSkillAsync(new Skill { Id = "shield", Name = CombatService.ShieldSkillName, PrimaryAttribute = "STR" });
        var data = new TargetingDefenderData();

        await service.AttachDefenderEquipmentAsync(c, data);

        // GAME_RULES_SPECIFICATION.md "Untrained Skills": AS = attribute + 0 - 5
        Assert.AreEqual(SkillEdit.GetAttributeBase(c, "END") - 5, data.ArmorAS);
        Assert.AreEqual(SkillEdit.GetAttributeBase(c, "STR") - 5, data.ShieldAS);
    }

    #endregion

    #region Applying a hit

    [TestMethod]
    public async Task ApplyHitAsync_Hit_AddsToPendingPoolsNotCurrentValues()
    {
        var (service, c) = Setup();
        int vit = c.Vitality.Value;

        var outcome = await service.ApplyHitAsync(c, Resolved(new TargetingResolutionData
        {
            IsHit = true,
            FATDamage = 4,
            VITDamage = 2
        }));

        Assert.IsTrue(outcome.Applied);
        Assert.AreEqual(4, c.Fatigue.PendingDamage);
        Assert.AreEqual(2, c.Vitality.PendingDamage);
        Assert.AreEqual(10, c.Fatigue.Value, "Damage is applied over time from the pending pools");
        Assert.AreEqual(vit, c.Vitality.Value);
    }

    [TestMethod]
    public async Task ApplyHitAsync_Miss_ChangesNothing()
    {
        var (service, c) = Setup();

        var outcome = await service.ApplyHitAsync(c, Resolved(new TargetingResolutionData { IsHit = false, FATDamage = 4 }));

        Assert.IsFalse(outcome.Applied);
        Assert.AreEqual(0, c.Fatigue.PendingDamage);
    }

    /// <summary>
    /// Pending damage goes through Fatigue.EndOfRound, so the FAT 0 rule applies:
    /// dropping to 0 spills the excess plus 2 into VIT.
    /// </summary>
    [TestMethod]
    public async Task ApplyHitAsync_DamageExceedsFat_EndOfRoundAppliesFatZeroRule()
    {
        var (service, c) = Setup();
        c.Vitality.Value = 4; // no natural FAT recovery
        c.Fatigue.Value = 1;

        await service.ApplyHitAsync(c, Resolved(new TargetingResolutionData { IsHit = true, FATDamage = 3 }));
        c.Fatigue.EndOfRound();

        Assert.AreEqual(0, c.Fatigue.Value);
        Assert.AreEqual(2 + 2, c.Vitality.PendingDamage, "2 excess + 2");
    }

    #endregion

    #region Attacker aftermath

    [TestMethod]
    public void ApplyAttackerAftermath_PhysicalityPenalty_AddsDebuff()
    {
        var (service, c) = Setup();
        int before = c.Effects.Count;

        var outcome = service.ApplyAttackerAftermath(c, Resolved(new TargetingResolutionData
        {
            IsHit = true,
            PhysicalityAVPenalty = -2,
            PhysicalityPenaltyRounds = 2,
            PhysicalityDescription = "Overexertion"
        }));

        Assert.AreEqual("Overexertion", outcome.PhysicalityPenaltyDescription);
        Assert.AreEqual(before + 1, c.Effects.Count);
    }

    [TestMethod]
    public void ApplyAttackerAftermath_NoPenalty_AddsNothing()
    {
        var (service, c) = Setup();
        int before = c.Effects.Count;

        var outcome = service.ApplyAttackerAftermath(c, Resolved(new TargetingResolutionData { IsHit = true }));

        Assert.IsNull(outcome.PhysicalityPenaltyDescription);
        Assert.AreEqual(before, c.Effects.Count);
    }

    [TestMethod]
    public async Task ConsumeAmmoAsync_RangedAttack_UpdatesWeaponAndMagazine()
    {
        var provider = InitServices();
        var service = provider.GetRequiredService<CombatService>();
        var itemDal = provider.GetRequiredService<ICharacterItemDal>();

        var magazine = await itemDal.AddItemAsync(new CharacterItem
        {
            ItemTemplateId = 10,
            OwnerCharacterId = 1,
            CustomProperties = AmmoContainerState.MergeIntoCustomProperties(null, new AmmoContainerState { LoadedAmmo = 30 })
        });
        var weapon = await itemDal.AddItemAsync(new CharacterItem
        {
            ItemTemplateId = 10,
            OwnerCharacterId = 1,
            CustomProperties = WeaponAmmoState.MergeIntoCustomProperties(null,
                new WeaponAmmoState { LoadedAmmo = 10, LoadedMagazineId = magazine.Id })
        });

        var interaction = Resolved(
            new TargetingResolutionData { IsHit = true, WeaponItemId = weapon.Id, AmmoRemaining = 7 },
            new TargetingAttackerData { ActionType = TargetingActionType.RangedAttack });

        int consumed = await service.ConsumeAmmoAsync(interaction);
        int again = await service.ConsumeAmmoAsync(interaction);

        Assert.AreEqual(3, consumed);
        Assert.AreEqual(0, again, "Recording the same result twice changes nothing");
        var storedWeapon = await itemDal.GetItemAsync(weapon.Id);
        var storedMagazine = await itemDal.GetItemAsync(magazine.Id);
        Assert.AreEqual(7, WeaponAmmoState.FromJson(storedWeapon!.CustomProperties).LoadedAmmo);
        Assert.AreEqual(27, AmmoContainerState.FromJson(storedMagazine!.CustomProperties).LoadedAmmo);
    }

    [TestMethod]
    public async Task ConsumeAmmoAsync_MeleeAttack_DoesNothing()
    {
        var provider = InitServices();
        var service = provider.GetRequiredService<CombatService>();

        int consumed = await service.ConsumeAmmoAsync(Resolved(
            new TargetingResolutionData { IsHit = true, WeaponItemId = Guid.NewGuid(), AmmoRemaining = 0 },
            new TargetingAttackerData { ActionType = TargetingActionType.MeleeAttack }));

        Assert.AreEqual(0, consumed);
    }

    #endregion
}
