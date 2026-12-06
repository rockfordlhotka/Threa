using System;
using System.Collections.Generic;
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

/// <summary>
/// Targeted attacks resolve damage through shield, armor and the damage dice
/// (COMBAT_SYSTEM.md "Damage Resolution"), and applying the hit takes wounds and
/// wears the armor down.
/// </summary>
[TestClass]
public class TargetedArmorTests : TestBase
{
    protected override void ConfigureAdditionalServices(IServiceCollection services)
        => services.AddGameMechanics();

    // Skill 10 + roll 0 = AV 10 vs passive TV (Dodge 9 - 1) 8 -> SV 2
    private static TargetingAttackerData Sword(int svModifier = 2) => new()
    {
        ActionType = TargetingActionType.MeleeAttack,
        SkillAS = 10,
        WeaponName = "Sword",
        WeaponDamageClass = 1,
        DamageType = DamageType.Cutting,
        WeaponSVModifier = svModifier
    };

    private static ArmorInfo Armor(int cutting, params HitLocation[] covers) => new()
    {
        ItemId = Guid.NewGuid().ToString(),
        Name = "Chain mail",
        CoveredLocations = covers.Length > 0 ? covers : [HitLocation.Torso],
        Absorption = new() { [DamageType.Cutting] = cutting, [DamageType.Projectile] = 1 },
        CurrentDurability = 60,
        MaxDurability = 60
    };

    private static TargetingDefenderData Defender(params ArmorInfo[] armor) => new()
    {
        DefenseType = DefenseType.Passive,
        DodgeAS = 9,
        ArmorAS = 8, // armor roll 0 -> RV 0 -> no skill bonus
        Armor = [.. armor]
    };

    // Attack 4dF+ 0 (then 0 for the armor check); hit location d24 = 10 (torso), then damage dice
    private static DeterministicDiceRoller Dice(params int[] damageDice) =>
        new DeterministicDiceRoller().Queue4dFPlusResults(0).QueueDiceRolls([10, .. damageDice]);

    #region Resolver: armor

    [TestMethod]
    public void ResolveMeleeAttack_ArmorCoversHitLocation_AbsorbsBeforeDamageRoll()
    {
        var armor = Armor(cutting: 3);

        // SV 2 + 2 (weapon) = 4 Cutting; armor absorbs 3 -> SV 1 = 1d6÷2, rolled 4 -> 2 FAT
        var result = TargetingResolver.ResolveMeleeAttack(Sword(), Defender(armor), Dice(4));

        var cutting = result.DamageByType.Single();
        Assert.AreEqual(DamageType.Cutting, cutting.DamageType);
        Assert.AreEqual(4, cutting.IncomingSV);
        Assert.AreEqual(1, cutting.PenetratingSV);
        Assert.AreEqual(2, result.FATDamage);
        Assert.AreEqual(0, result.VITDamage);
        var step = result.AbsorptionSteps.Single();
        Assert.AreEqual(armor.ItemId, step.ItemId);
        Assert.AreEqual(3, step.DurabilityLost);
        Assert.AreEqual(60, armor.CurrentDurability, "The defender's data is not changed");
    }

    [TestMethod]
    public void ResolveMeleeAttack_ArmorOnOtherLocation_DoesNotAbsorb()
    {
        var result = TargetingResolver.ResolveMeleeAttack(
            Sword(), Defender(Armor(3, HitLocation.LeftLeg, HitLocation.RightLeg)), Dice(4));

        Assert.AreEqual(0, result.AbsorptionSteps.Count);
        Assert.AreEqual(4, result.DamageByType.Single().PenetratingSV);
    }

    [TestMethod]
    public void ResolveMeleeAttack_ArmorWithoutDurability_StillAbsorbs()
    {
        var armor = new ArmorInfo
        {
            ItemId = Guid.NewGuid().ToString(),
            Name = "Microweave pants",
            CoveredLocations = [HitLocation.Torso],
            Absorption = new() { [DamageType.Cutting] = 3 },
            HasDurability = false
        };

        var result = TargetingResolver.ResolveMeleeAttack(Sword(), Defender(armor), Dice(4));

        Assert.AreEqual(3, result.AbsorptionSteps.Single().TotalAbsorbed);
        Assert.AreEqual(0, result.AbsorptionSteps.Single().DurabilityLost);
    }

    [TestMethod]
    public void ResolveMeleeAttack_ArmorStopsHit_FullyAbsorbedNoDamage()
    {
        var result = TargetingResolver.ResolveMeleeAttack(Sword(), Defender(Armor(cutting: 8)), Dice());

        Assert.IsTrue(result.IsHit);
        Assert.IsTrue(result.FullyAbsorbed);
        Assert.AreEqual(0, result.FATDamage);
        Assert.AreEqual(0, result.VITDamage);
        Assert.AreEqual(0, result.WoundCount);
    }

    [TestMethod]
    public void ResolveMeleeAttack_ArmorSkillCheck_AddsAbsorptionToFirstLayer()
    {
        // Armor AS 12 + roll 0 - 8 = RV 4 -> +2 absorption: 3 + 2 = 5 absorbs all 4
        var defender = Defender(Armor(cutting: 3));
        defender.ArmorAS = 12;

        var result = TargetingResolver.ResolveMeleeAttack(Sword(), defender, Dice());

        Assert.AreEqual(2, result.AbsorptionSteps.Single().SkillBonus);
        Assert.IsTrue(result.FullyAbsorbed);
    }

    [TestMethod]
    public void ResolveRangedAttack_ProjectileAgainstArmor_UsesProjectileRating()
    {
        // Ranged base TV 8, AV 12 -> RV 4 -> SV 2, +6 weapon = SV 8 Projectile; armor rates Projectile 1 -> SV 7
        var attacker = new TargetingAttackerData
        {
            ActionType = TargetingActionType.RangedAttack,
            SkillAS = 12,
            WeaponDamageClass = 1,
            DamageType = DamageType.Projectile,
            WeaponSVModifier = 6,
            CurrentLoadedAmmo = 5
        };

        var result = TargetingResolver.ResolveRangedAttack(attacker, Defender(Armor(cutting: 9)), Dice(4, 4));

        var projectile = result.DamageByType.Single();
        Assert.AreEqual(DamageType.Projectile, projectile.DamageType);
        Assert.AreEqual(8, projectile.IncomingSV);
        Assert.AreEqual(7, projectile.PenetratingSV);
    }

    #endregion

    #region Resolver: shield block

    private static TargetingDefenderData ShieldBlocker(int shieldAS, int cuttingAbsorption = 3) => new()
    {
        DefenseType = DefenseType.ShieldBlock,
        DodgeAS = 9,
        ShieldAS = shieldAS,
        ArmorAS = 8,
        Shield = new ShieldInfo
        {
            ItemId = Guid.NewGuid().ToString(),
            Name = "Small wood shield",
            Absorption = new() { [DamageType.Cutting] = cuttingAbsorption },
            CurrentDurability = 50,
            MaxDurability = 50
        }
    };

    [TestMethod]
    public void ResolveMeleeAttack_ShieldBlockSucceeds_PassiveTVAndShieldAbsorbs()
    {
        // Attack 0, shield roll 0: Shield 10 + 0 = 10 vs 8 -> RV 2 -> +1 absorption (RV/2)
        var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0, 0).QueueDiceRolls(10, 6);

        var result = TargetingResolver.ResolveMeleeAttack(Sword(), ShieldBlocker(shieldAS: 10), dice);

        Assert.AreEqual(8, result.DefenderTV, "A shield block is rolled vs TV 8; the attack is against the passive TV");
        Assert.IsTrue(result.ShieldBlockSucceeded);
        Assert.AreEqual(2, result.ShieldBlockRV);
        var step = result.AbsorptionSteps.Single();
        Assert.IsTrue(step.IsShield);
        Assert.AreEqual(4, step.TotalAbsorbed, "3 rating + 1 block bonus");
        Assert.AreEqual(0, result.DamageByType.Single().PenetratingSV);
        Assert.AreEqual(2, result.FATDamage, "Absorbed to exactly 0 still deals the SV 0 minimum (6÷3)");
    }

    [TestMethod]
    public void ResolveMeleeAttack_ShieldBlockFails_ShieldDoesNotAbsorb()
    {
        // Shield 5 + 0 = 5 vs 8 -> RV -3
        var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0, 0).QueueDiceRolls(10, 4);

        var result = TargetingResolver.ResolveMeleeAttack(Sword(), ShieldBlocker(shieldAS: 5), dice);

        Assert.IsFalse(result.ShieldBlockSucceeded);
        Assert.AreEqual(-3, result.ShieldBlockRV);
        Assert.AreEqual(0, result.AbsorptionSteps.Count);
        Assert.AreEqual(4, result.DamageByType.Single().PenetratingSV);
    }

    [TestMethod]
    public void ResolveMeleeAttack_NoShieldBlock_NoShieldRoll()
    {
        var result = TargetingResolver.ResolveMeleeAttack(Sword(), Defender(), Dice(4));

        Assert.IsNull(result.ShieldBlockRV);
        Assert.IsFalse(result.ShieldBlockSucceeded);
    }

    #endregion

    #region MultiDamageResolver: +0 damage types

    private static MultiDamageRequest Request(WeaponDamageProfile profile, params ArmorInfo[] armor) => new()
    {
        BaseSV = 4,
        WeaponDamage = profile,
        HitLocation = HitLocation.Torso,
        DefenderArmorAS = 8,
        ArmorPieces = [.. armor]
    };

    [TestMethod]
    public void Resolve_OnlyZeroModifierType_ResolvesAsThatType()
    {
        var armor = new ArmorInfo
        {
            ItemId = "a",
            CoveredLocations = [HitLocation.Torso],
            Absorption = new() { [DamageType.Cutting] = 2 },
            CurrentDurability = 10,
            MaxDurability = 10
        };

        var result = new MultiDamageResolver(DeterministicDiceRoller.WithFixed4dFPlus(0))
            .Resolve(Request(WeaponDamageProfile.FromSingle(DamageType.Cutting, 0), armor));

        var only = result.PerTypeResults.Single();
        Assert.AreEqual(DamageType.Cutting, only.DamageType, "A Cutting +0 weapon is not Bashing");
        Assert.AreEqual(2, only.TotalAbsorbed);
    }

    [TestMethod]
    public void Resolve_ZeroModifierTypeWithApOffset_AppliesApOffset()
    {
        var armor = new ArmorInfo
        {
            ItemId = "a",
            CoveredLocations = [HitLocation.Torso],
            Absorption = new() { [DamageType.Piercing] = 3 },
            CurrentDurability = 10,
            MaxDurability = 10
        };
        var profile = new WeaponDamageProfile(new Dictionary<DamageType, DamageTypeEntry>
        {
            [DamageType.Piercing] = new DamageTypeEntry(0, 2, null)
        });

        var result = new MultiDamageResolver(DeterministicDiceRoller.WithFixed4dFPlus(0)).Resolve(Request(profile, armor));

        Assert.AreEqual(1, result.PerTypeResults.Single().TotalAbsorbed, "3 absorption - AP 2");
    }

    [TestMethod]
    public void Resolve_EmptyProfile_FallsBackToBashing()
    {
        var result = new MultiDamageResolver(DeterministicDiceRoller.WithFixed4dFPlus(0))
            .Resolve(Request(new WeaponDamageProfile()));

        Assert.AreEqual(DamageType.Bashing, result.PerTypeResults.Single().DamageType);
    }

    #endregion

    #region DefenderEquipment and DamageTypeNames

    private static CharacterItem Equipped(ItemTemplate template, params EquipmentSlot[] slots) => new()
    {
        Id = Guid.NewGuid(),
        Template = template,
        IsEquipped = true,
        EquippedSlot = slots[0],
        EquippedSlots = [.. slots]
    };

    [TestMethod]
    public void GetArmor_MultiSlotItem_CoversEverySlot()
    {
        var shirt = new ItemTemplate
        {
            Name = "Smartweave shirt",
            ItemType = ItemType.Armor,
            ArmorAbsorption = """{"Cutting": 6}""",
            HasDurability = true,
            MaxDurability = 70
        };

        var armor = DefenderEquipment.GetArmor([Equipped(shirt, EquipmentSlot.Chest, EquipmentSlot.ArmLeft, EquipmentSlot.ArmRight)]);

        CollectionAssert.AreEquivalent(
            new[] { HitLocation.Torso, HitLocation.LeftArm, HitLocation.RightArm },
            armor.Single().CoveredLocations);
        Assert.AreEqual(70, armor.Single().CurrentDurability);
    }

    [TestMethod]
    public void GetArmor_TemplateWithoutDurability_IsIntact()
    {
        var pants = new ItemTemplate
        {
            Name = "Microweave pants",
            ItemType = ItemType.Armor,
            ArmorAbsorption = """{"Cutting": 5}""",
            HasDurability = false,
            MaxDurability = 0
        };

        var armor = DefenderEquipment.GetArmor([Equipped(pants, EquipmentSlot.Legs)]).Single();

        Assert.IsFalse(armor.HasDurability);
        Assert.IsTrue(armor.IsIntact);
        Assert.AreEqual(0, armor.ReduceDurability(5));
    }

    [TestMethod]
    [DataRow(true, 60, 90, 60, 60, DisplayName = "Above the maximum: the maximum")]
    [DataRow(true, 60, -5, 0, 60, DisplayName = "Below 0: 0")]
    [DataRow(true, 60, null, 60, 60, DisplayName = "Unset: the maximum")]
    [DataRow(true, null, 4, 4, 10, DisplayName = "No maximum on the template: 10")]
    [DataRow(false, 50, 30, 0, 0, DisplayName = "No durability: none")]
    public void Durability_ItemAndTemplate_CurrentWithinZeroToMax(bool hasDurability, int? max, int? current, int expectedCurrent, int expectedMax)
    {
        var template = new ItemTemplate { Name = "Plate", ItemType = ItemType.Armor, ArmorAbsorption = """{"Cutting": 5}""", HasDurability = hasDurability, MaxDurability = max };
        var item = Equipped(template, EquipmentSlot.Chest);
        item.CurrentDurability = current;

        Assert.AreEqual((expectedCurrent, expectedMax), DefenderEquipment.Durability(item, template));
        var armor = DefenderEquipment.GetArmor([item]).Single();
        Assert.AreEqual((expectedCurrent, expectedMax), (armor.CurrentDurability, armor.MaxDurability), "Combat reads it the same way");
    }

    [TestMethod]
    public void GetShield_CurrentAboveMax_ClampedToMax()
    {
        var template = new ItemTemplate { Name = "Buckler", ItemType = ItemType.Shield, ArmorAbsorption = """{"Bashing": 3}""", HasDurability = true, MaxDurability = 40 };
        var item = Equipped(template, EquipmentSlot.OffHand);
        item.CurrentDurability = 55;

        Assert.AreEqual(40, DefenderEquipment.GetShield([item])!.CurrentDurability);
    }

    [TestMethod]
    public void GetArmorAndShield_MixedItems_SplitsShieldFromArmorAndSkipsNonArmor()
    {
        var shieldTemplate = new ItemTemplate { Name = "Buckler", ItemType = ItemType.Shield, ArmorAbsorption = """{"Bashing": 3}""", HasDurability = true, MaxDurability = 40 };
        var sword = new ItemTemplate { Name = "Sword", ItemType = ItemType.Weapon };
        var helmet = new ItemTemplate { Name = "Helmet", ItemType = ItemType.Armor, ArmorAbsorption = """{"Bashing": 2}""", HasDurability = true, MaxDurability = 30 };
        var items = new[]
        {
            Equipped(shieldTemplate, EquipmentSlot.OffHand),
            Equipped(sword, EquipmentSlot.MainHand),
            Equipped(helmet, EquipmentSlot.Head)
        };

        Assert.AreEqual("Helmet", DefenderEquipment.GetArmor(items).Single().Name);
        Assert.AreEqual("Buckler", DefenderEquipment.GetShield(items)?.Name);
    }

    [TestMethod]
    [DataRow("Cutting", DamageType.Cutting)]
    [DataRow("projectile", DamageType.Projectile)]
    [DataRow("Bludgeoning", DamageType.Bashing)]
    [DataRow("Slashing", DamageType.Cutting)]
    [DataRow("", DamageType.Bashing)]
    [DataRow("Psychic", DamageType.Bashing)]
    [DataRow("99", DamageType.Bashing)]
    public void DamageTypeNamesParse_Name_MapsToDamageType(string name, DamageType expected)
    {
        Assert.AreEqual(expected, DamageTypeNames.Parse(name));
    }

    #endregion

    #region CombatService: equipment and applying the hit

    private async Task<(CombatService combat, CharacterEdit defender, CharacterItem armor, CharacterItem pants)> SetupArmoredDefenderAsync()
    {
        var provider = InitServices();
        var templateDal = provider.GetRequiredService<IItemTemplateDal>();
        var itemDal = provider.GetRequiredService<ICharacterItemDal>();
        var defender = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);

        var mailTemplate = await templateDal.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Chain mail",
            ItemType = ItemType.Armor,
            EquipmentSlots = [EquipmentSlot.Chest],
            ArmorAbsorption = """{"Cutting": 3}""",
            HasDurability = true,
            MaxDurability = 60,
            IsActive = true
        });
        var pantsTemplate = await templateDal.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Microweave pants",
            ItemType = ItemType.Armor,
            EquipmentSlots = [EquipmentSlot.Legs],
            ArmorAbsorption = """{"Cutting": 5}""",
            HasDurability = false,
            IsActive = true
        });

        var armor = await itemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = mailTemplate.Id, OwnerCharacterId = defender.Id, StackSize = 1, CurrentDurability = 60
        });
        var pants = await itemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = pantsTemplate.Id, OwnerCharacterId = defender.Id, StackSize = 1
        });
        await itemDal.EquipItemAsync(armor.Id, [EquipmentSlot.Chest]);
        await itemDal.EquipItemAsync(pants.Id, [EquipmentSlot.Legs]);

        return (provider.GetRequiredService<CombatService>(), defender, armor, pants);
    }

    [TestMethod]
    public async Task AttachDefenderEquipmentAsync_EquippedArmor_FillsDefenderData()
    {
        var (combat, defender, armor, _) = await SetupArmoredDefenderAsync();
        var data = new TargetingDefenderData { DefenseType = DefenseType.Passive };

        await combat.AttachDefenderEquipmentAsync(defender, data);

        Assert.AreEqual(2, data.Armor.Count);
        var mail = data.Armor.Single(a => a.ItemId == armor.Id.ToString());
        CollectionAssert.AreEqual(new[] { HitLocation.Torso }, mail.CoveredLocations);
        Assert.AreEqual(60, mail.CurrentDurability);
        Assert.IsTrue(data.Armor.Single(a => a.Name == "Microweave pants").IsIntact);
        Assert.IsNull(data.Shield);
    }

    [TestMethod]
    public async Task ApplyHitAsync_ArmoredHit_AppliesDamageWoundsAndSavesDurability()
    {
        var (combat, defender, armor, _) = await SetupArmoredDefenderAsync();
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        var defenderData = new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 };
        await combat.AttachDefenderEquipmentAsync(defender, defenderData);
        defenderData.ArmorAS = 8;

        // SV 2 + 6 = 8 Cutting to the torso; chain mail absorbs 3 -> SV 5 = 1d12, rolled 9 -> 9 FAT, 8 VIT, 1 wound
        var attacker = Sword(svModifier: 6);
        var interaction = new TargetingInteraction
        {
            AttackerId = 1,
            DefenderId = defender.Id,
            AttackerData = attacker,
            DefenderData = defenderData,
            State = TargetingState.Resolved,
            Resolution = TargetingResolver.ResolveMeleeAttack(attacker, defenderData, Dice(9))
        };

        var outcome = await combat.ApplyHitAsync(defender, interaction);

        Assert.AreEqual(9, defender.Fatigue.PendingDamage);
        Assert.AreEqual(8, defender.Vitality.PendingDamage);
        Assert.AreEqual(1, outcome.Wounds);
        Assert.AreEqual(1, defender.Effects.Count(e => e.EffectType == EffectType.Wound && e.Location == "Torso"));
        Assert.AreEqual(57, (await itemDal.GetItemAsync(armor.Id))!.CurrentDurability);
        CollectionAssert.AreEqual(new[] { "Chain mail: 60 → 57" }, outcome.DurabilityChanges.ToArray());
    }

    [TestMethod]
    public async Task ApplyDurabilityLossAsync_LoadedItems_UpdatedToMatch()
    {
        var (combat, _, armor, _) = await SetupArmoredDefenderAsync();
        var loaded = new List<CharacterItem> { armor };

        await combat.ApplyDurabilityLossAsync(
            [new AbsorptionRecord { ItemId = armor.Id.ToString(), ItemName = "Chain mail", DurabilityLost = 4 }],
            loaded);

        Assert.AreEqual(56, loaded[0].CurrentDurability);
    }

    #endregion
}
