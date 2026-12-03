using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Items;
using GameMechanics.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// <see cref="AttackOptions"/> and <see cref="DefenseOptions"/>: the attacks and defenses a
/// character can choose, built without any UI so the combat panels and NPC agents share them.
/// </summary>
[TestClass]
public class CombatOptionsTests : TestBase
{
    // Seeded templates (TestDataSeeder)
    private const int LongswordId = 10;
    private const int PistolId = 100;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
        => services.AddGameMechanics();

    private ICharacterItemDal ItemDal => Services!.GetRequiredService<ICharacterItemDal>();
    private IItemTemplateDal TemplateDal => Services!.GetRequiredService<IItemTemplateDal>();
    private ISkillDal SkillDal => Services!.GetRequiredService<ISkillDal>();

    /// <summary>
    /// A character with the standard skills plus Swords and Hand-to-Hand (unless
    /// <paramref name="trained"/> is false), 6 AP and 10 FAT.
    /// </summary>
    private async Task<CharacterEdit> CreateFighterAsync(bool trained = true)
    {
        var provider = InitServices();
        var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        var skillList = provider.GetRequiredService<IDataPortal<Reference.SkillList>>();
        var skillPortal = provider.GetRequiredService<IChildDataPortal<SkillEdit>>();
        if (trained)
        {
            await character.Skills.AddSkillAsync("Swords", skillList, skillPortal);
            await character.Skills.AddSkillAsync("Hand-to-Hand", skillList, skillPortal);
        }
        character.ActionPoints.Available = 6;
        character.Fatigue.Value = 10;
        return character;
    }

    private async Task<CharacterItem> EquippedAsync(int templateId, EquipmentSlot slot, string? customProperties = null) => new()
    {
        Id = Guid.NewGuid(),
        ItemTemplateId = templateId,
        Template = await TemplateDal.GetTemplateAsync(templateId),
        IsEquipped = true,
        EquippedSlot = slot,
        CustomProperties = customProperties
    };

    private static CharacterItem Shield(EquipmentSlot slot = EquipmentSlot.OffHand) => new()
    {
        Id = Guid.NewGuid(),
        ItemTemplateId = 9001,
        Template = new ItemTemplate
        {
            Id = 9001,
            Name = "Buckler",
            ItemType = ItemType.Shield,
            EquipmentSlot = EquipmentSlot.OffHand,
            ArmorAbsorption = "{\"Cutting\": 3}"
        },
        IsEquipped = true,
        EquippedSlot = slot
    };

    private static IEnumerable<EquippedItemInfo> Info(params CharacterItem[] items) =>
        items.Select(i => new EquippedItemInfo(i, i.Template!));

    private static int AS(CharacterEdit c, string skill) => SkillLookup.Find(c, skill)!.AbilityScore;

    #region Attack options

    [TestMethod]
    public async Task ForCharacterAsync_SwordEquipped_ListsSwordThenUnarmedAttacks()
    {
        var c = await CreateFighterAsync();

        var options = await AttackOptions.ForCharacterAsync(c, ItemDal, TemplateDal, SkillDal,
            [await EquippedAsync(LongswordId, EquipmentSlot.MainHand)]);

        CollectionAssert.AreEqual(new[] { "Longsword", "Punch", "Kick" }, options.MeleeWeapons.Select(w => w.Name).ToArray());
        Assert.IsTrue(options.HasWeaponEquipped);
        Assert.AreEqual(0, options.RangedWeapons.Count);
        Assert.AreEqual(AS(c, "Swords"), options.DefaultMeleeWeapon.SkillAS);
        Assert.AreEqual(AS(c, "Hand-to-Hand"), options.FindMeleeWeapon("punch")!.SkillAS);
    }

    [TestMethod]
    public async Task ForCharacterAsync_NothingEquipped_OnlyUnarmedAttacks()
    {
        var c = await CreateFighterAsync();

        var options = await AttackOptions.ForCharacterAsync(c, ItemDal, TemplateDal, SkillDal, []);

        Assert.IsFalse(options.HasWeaponEquipped);
        Assert.IsTrue(options.MeleeWeapons.All(w => w.IsVirtual));
        Assert.AreEqual("Punch", options.DefaultMeleeWeapon.Name);
    }

    [TestMethod]
    public async Task BuildMelee_DefaultWeapon_UsesTheWeaponsOwnSkillAndTemplate()
    {
        var c = await CreateFighterAsync();
        var options = await AttackOptions.ForCharacterAsync(c, ItemDal, TemplateDal, SkillDal,
            [await EquippedAsync(LongswordId, EquipmentSlot.MainHand)]);

        var data = options.BuildMelee();

        Assert.AreEqual(TargetingActionType.MeleeAttack, data.ActionType);
        Assert.AreEqual("Longsword", data.WeaponName);
        Assert.AreEqual("swords", data.SkillId);
        Assert.AreEqual(AS(c, "Swords"), data.SkillAS);
        Assert.AreEqual(LongswordId, data.WeaponTemplateId, "On-hit effects need the default weapon's template");
        Assert.IsTrue(data.UsePhysicality);
        Assert.AreEqual(AS(c, "Physicality"), data.PhysicalityAS);
        Assert.AreEqual(3, data.AvailableWeapons!.Count);
        Assert.IsNull(data.Range);
        Assert.IsNull(data.FireMode);
        Assert.AreEqual(ActionCostType.OneAPOneFat, data.ActionCostType);
    }

    [TestMethod]
    public async Task BuildMelee_OtherWeaponAndChoices_SwapsSkillAndAppliesChoices()
    {
        var c = await CreateFighterAsync();
        var options = await AttackOptions.ForCharacterAsync(c, ItemDal, TemplateDal, SkillDal,
            [await EquippedAsync(LongswordId, EquipmentSlot.MainHand)]);

        var data = options.BuildMelee(options.FindMeleeWeapon("Kick"), new AttackChoices
        {
            CostType = ActionCostType.TwoAP,
            APBoost = 1,
            FATBoost = 2,
            CalledShotLocation = HitLocation.Head,
            IsMoving = true,
            UsePhysicality = false
        });

        Assert.AreEqual("Kick", data.WeaponName);
        Assert.AreEqual(AS(c, "Hand-to-Hand"), data.SkillAS);
        Assert.AreEqual(ActionCostType.TwoAP, data.ActionCostType);
        Assert.AreEqual(1, data.APBoost);
        Assert.AreEqual(2, data.FATBoost);
        Assert.IsTrue(data.IsCalledShot);
        Assert.AreEqual(HitLocation.Head, data.CalledShotLocation);
        Assert.IsTrue(data.IsMoving);
        Assert.IsFalse(data.UsePhysicality);
        Assert.AreEqual(new ActionCost(3, 2), CombatService.GetAttackCost(data));
    }

    [TestMethod]
    public async Task With_PanelSwitchesWeapon_KeepsAttackerAndWeaponList()
    {
        // TargetingAttackerPanel rebuilds the initial data with the weapon picked in its dropdown
        var c = await CreateFighterAsync();
        var options = await AttackOptions.ForCharacterAsync(c, ItemDal, TemplateDal, SkillDal,
            [await EquippedAsync(LongswordId, EquipmentSlot.MainHand)]);
        var initial = options.BuildMelee();

        var data = initial.With(new AttackChoices(), options.FindMeleeWeapon("Punch"));

        Assert.AreEqual("Punch", data.WeaponName);
        Assert.AreEqual(options.FindMeleeWeapon("Punch")!.SkillId, data.SkillId);
        Assert.AreEqual(initial.AttackerCharacterId, data.AttackerCharacterId);
        Assert.AreSame(initial.AvailableWeapons, data.AvailableWeapons);
        Assert.AreEqual(initial.PhysicalityAS, data.PhysicalityAS);
    }

    [TestMethod]
    public async Task BuildRanged_LoadedPistol_CarriesAmmoWeaponItemAndDefaults()
    {
        var c = await CreateFighterAsync();
        await TemplateDal.SaveTemplateAsync(new ItemTemplate
        {
            Name = "9mm +P Rounds",
            ItemType = ItemType.Ammunition,
            CustomProperties = "{\"ammoType\":\"9mm+P\",\"damageModifier\":2,\"isLooseAmmo\":true}"
        });
        var pistol = await EquippedAsync(PistolId, EquipmentSlot.MainHand,
            "{\"loadedAmmo\":7,\"loadedAmmoType\":\"9mm+P\"}");
        var options = await AttackOptions.ForCharacterAsync(c, ItemDal, TemplateDal, SkillDal, [pistol]);

        var data = options.Build(TargetingActionType.RangedAttack);

        Assert.AreEqual(TargetingActionType.RangedAttack, data.ActionType);
        Assert.AreEqual("9mm Pistol", data.WeaponName);
        Assert.AreEqual(pistol.Id, data.WeaponItemId);
        Assert.AreEqual(PistolId, data.WeaponTemplateId);
        Assert.AreEqual(7, data.CurrentLoadedAmmo);
        Assert.AreEqual(2, data.AmmoDamageModifier, "The loaded round's damage modifier");
        Assert.AreEqual(RangeCategory.Medium, data.Range);
        Assert.AreEqual(FireMode.Single, data.FireMode);
        Assert.IsFalse(data.UsePhysicality);
        Assert.AreSame(options.RangedWeapons[0], options.FindRangedWeapon(pistol.Id.ToString()));
    }

    [TestMethod]
    public async Task ForCharacterAsync_UnlearnedWeaponSkills_UseLevelZero()
    {
        // GAME_RULES_SPECIFICATION.md "Untrained Skills": AS = attribute + 0 - 5
        var c = await CreateFighterAsync(trained: false);
        int dexAS = SkillEdit.GetAttributeBase(c, "DEX") - 5;   // Swords is DEX
        int strAS = SkillEdit.GetAttributeBase(c, "STR") - 5;   // Hand-to-Hand is STR

        var options = await AttackOptions.ForCharacterAsync(c, ItemDal, TemplateDal, SkillDal,
            [await EquippedAsync(LongswordId, EquipmentSlot.MainHand)]);
        var data = options.BuildMelee();

        Assert.AreEqual(dexAS, options.DefaultMeleeWeapon.SkillAS);
        Assert.AreEqual(strAS, options.FindMeleeWeapon("Punch")!.SkillAS);
        Assert.AreEqual("swords", data.SkillId);
        Assert.AreEqual("Swords", data.SkillName);
        Assert.AreEqual(dexAS, data.SkillAS);
    }

    [TestMethod]
    public async Task Resolve_LearnedSkill_IsLevelAboveUntrained()
    {
        var c = await CreateFighterAsync();
        var definitions = await SkillDal.GetAllSkillsAsync();
        var swords = SkillLookup.Find(c, "Swords")!;

        var resolved = SkillLookup.Resolve(c, "Swords", definitions)!;

        Assert.IsTrue(resolved.IsTrained);
        Assert.AreEqual(SkillEdit.GetAttributeBase(c, "DEX") + swords.Level - 5, resolved.AbilityScore);
        Assert.IsNull(SkillLookup.Resolve(c, "Basket Weaving", definitions), "Not learned and not defined");
    }

    [TestMethod]
    public async Task Build_RangedWithoutRangedWeapon_GivesEmptyAttack()
    {
        var c = await CreateFighterAsync();
        var options = await AttackOptions.ForCharacterAsync(c, ItemDal, TemplateDal, SkillDal,
            [await EquippedAsync(LongswordId, EquipmentSlot.MainHand)]);

        var data = options.Build(TargetingActionType.RangedAttack);

        Assert.AreEqual(TargetingActionType.RangedAttack, data.ActionType);
        Assert.AreEqual("", data.SkillId);
        Assert.IsNull(data.WeaponName);
    }

    #endregion

    #region Defense options

    [TestMethod]
    public async Task For_SwordInMainHand_ParriesWithSwordSkill()
    {
        var c = await CreateFighterAsync();

        var options = DefenseOptions.For(c, Info(await EquippedAsync(LongswordId, EquipmentSlot.MainHand)));

        Assert.AreEqual("Longsword", options.ParryWeaponName);
        Assert.AreEqual(AS(c, "Swords"), options.ParryAS);
        Assert.AreEqual(AS(c, "Dodge"), options.DodgeAS);
        CollectionAssert.AreEqual(new[] { DefenseType.Passive, DefenseType.Dodge, DefenseType.Parry },
            options.GetAvailable(TargetingActionType.MeleeAttack).ToArray());
        CollectionAssert.AreEqual(new[] { DefenseType.Passive, DefenseType.Dodge },
            options.GetAvailable(TargetingActionType.RangedAttack).ToArray(), "Parry only works against melee");
    }

    [TestMethod]
    public async Task For_OffHandWeapon_CanParry()
    {
        // The UI used to look only at the main hand, so an off-hand weapon parried at AS 0
        var c = await CreateFighterAsync();

        var options = DefenseOptions.For(c, Info(await EquippedAsync(LongswordId, EquipmentSlot.OffHand)));

        Assert.IsTrue(options.CanParry);
        Assert.AreEqual(AS(c, "Swords"), options.ParryAS);
    }

    [TestMethod]
    public async Task For_UnlearnedSkills_ParryAndShieldAtLevelZero()
    {
        var c = await CreateFighterAsync(trained: false);
        var definitions = (await SkillDal.GetAllSkillsAsync())
            .Append(new Skill { Id = "shield", Name = "Shield", PrimaryAttribute = "STR" });

        var options = DefenseOptions.For(c, Info(await EquippedAsync(LongswordId, EquipmentSlot.MainHand), Shield()), definitions);

        Assert.AreEqual(SkillEdit.GetAttributeBase(c, "DEX") - 5, options.ParryAS);
        Assert.AreEqual("Swords", options.ParrySkillName);
        Assert.AreEqual(SkillEdit.GetAttributeBase(c, "STR") - 5, options.ShieldAS);
    }

    [TestMethod]
    public async Task For_NoWeapon_CannotParry()
    {
        var c = await CreateFighterAsync();

        var options = DefenseOptions.For(c, []);

        Assert.IsFalse(options.HasParryWeapon);
        Assert.IsFalse(options.CanParry);
        Assert.AreEqual("Parry needs a melee weapon equipped.",
            options.Validate(new DefenseChoices { DefenseType = DefenseType.Parry }, TargetingActionType.MeleeAttack));
    }

    [TestMethod]
    public async Task For_ShieldEquipped_OffersShieldBlockAgainstAnyAttack()
    {
        var c = await CreateFighterAsync();

        var options = DefenseOptions.For(c, Info(Shield()));

        Assert.AreEqual("Buckler", options.ShieldName);
        Assert.IsTrue(options.CanShieldBlock);
        CollectionAssert.Contains(options.GetAvailable(TargetingActionType.MeleeAttack).ToList(), DefenseType.ShieldBlock);
        CollectionAssert.Contains(options.GetAvailable(TargetingActionType.RangedAttack).ToList(), DefenseType.ShieldBlock);
    }

    [TestMethod]
    [DataRow(1, 0, false, DisplayName = "1 AP, no FAT: can't pay")]
    [DataRow(1, 1, true, DisplayName = "1 AP + 1 FAT")]
    [DataRow(2, 0, false, DisplayName = "2 AP at FAT 0: can't act")]
    [DataRow(2, 1, true, DisplayName = "2 AP")]
    public async Task For_ApAndFat_DecideActiveDefenses(int ap, int fat, bool canActive)
    {
        var c = await CreateFighterAsync();
        c.ActionPoints.Available = ap;
        c.Fatigue.Value = fat;

        var options = DefenseOptions.For(c, Info(await EquippedAsync(LongswordId, EquipmentSlot.MainHand), Shield()));

        Assert.AreEqual(canActive, options.CanActiveDefense);
        Assert.AreEqual(canActive ? 4 : 1, options.GetAvailable(TargetingActionType.MeleeAttack).Count);
    }

    [TestMethod]
    public async Task For_MedicalAction_PassiveOnly()
    {
        var c = await CreateFighterAsync();

        var options = DefenseOptions.For(c, Info(await EquippedAsync(LongswordId, EquipmentSlot.MainHand)));

        CollectionAssert.AreEqual(new[] { DefenseType.Passive }, options.GetAvailable(TargetingActionType.Medical).ToArray());
    }

    [TestMethod]
    public async Task Validate_Choices_ChecksAvailabilityAndCost()
    {
        var c = await CreateFighterAsync();
        var options = DefenseOptions.For(c, Info(await EquippedAsync(LongswordId, EquipmentSlot.MainHand)));

        Assert.IsNull(options.Validate(new DefenseChoices { DefenseType = DefenseType.Dodge, APBoost = 2, FATBoost = 3 }, TargetingActionType.MeleeAttack));
        Assert.IsNull(options.Validate(new DefenseChoices(), TargetingActionType.RangedAttack));
        Assert.AreEqual("Parry only works against melee attacks.",
            options.Validate(new DefenseChoices { DefenseType = DefenseType.Parry }, TargetingActionType.RangedAttack));
        Assert.AreEqual("Shield block needs a shield equipped.",
            options.Validate(new DefenseChoices { DefenseType = DefenseType.ShieldBlock }, TargetingActionType.MeleeAttack));
        Assert.AreEqual("Passive defense can't be boosted.",
            options.Validate(new DefenseChoices { APBoost = 1 }, TargetingActionType.MeleeAttack));
        StringAssert.StartsWith(
            options.Validate(new DefenseChoices { DefenseType = DefenseType.Dodge, APBoost = 6 }, TargetingActionType.MeleeAttack),
            "The defense costs 7 AP + 1 FAT");
    }

    [TestMethod]
    public async Task Build_Choices_CarriesSkillsAndChoices()
    {
        var c = await CreateFighterAsync();
        c.DamageClass = 2;
        var options = DefenseOptions.For(c, Info(await EquippedAsync(LongswordId, EquipmentSlot.MainHand)));

        var data = options.Build(new DefenseChoices
        {
            DefenseType = DefenseType.Parry,
            CostType = ActionCostType.TwoAP,
            APBoost = 1,
            Cover = CoverType.Half,
            IsProne = true
        });

        Assert.AreEqual(DefenseType.Parry, data.DefenseType);
        Assert.AreEqual(ActionCostType.TwoAP, data.DefenseCostType);
        Assert.AreEqual(1, data.APBoost);
        Assert.AreEqual(AS(c, "Swords"), data.ParryAS);
        Assert.AreEqual(AS(c, "Dodge"), data.DodgeAS);
        Assert.AreEqual(2, data.DamageClass);
        Assert.AreEqual(CoverType.Half, data.Cover);
        Assert.IsTrue(data.IsProne);
        Assert.AreEqual(new ActionCost(3, 0), CombatService.GetDefenseCost(data));
    }

    [TestMethod]
    public async Task Build_Passive_DropsBoosts()
    {
        var c = await CreateFighterAsync();

        var data = DefenseOptions.For(c, []).Build(new DefenseChoices { APBoost = 2, FATBoost = 1 });

        Assert.AreEqual(0, data.APBoost);
        Assert.AreEqual(0, data.FATBoost);
        Assert.IsNull(CombatService.GetDefenseCost(data));
    }

    #endregion

    #region Stances

    private CombatService Combat => Services!.GetRequiredService<CombatService>();

    private static readonly ActionCost OneAPOneFat = ActionCost.For(ActionCostType.OneAPOneFat);

    [TestMethod]
    public async Task SetStance_ParryModeWithSwordInHand_PaysAndParriesWithItsSkill()
    {
        var c = await CreateFighterAsync();
        var options = DefenseOptions.For(c, Info(await EquippedAsync(LongswordId, EquipmentSlot.MainHand)));

        Combat.SetStance(c, CombatStance.ParryMode, options, OneAPOneFat);

        Assert.AreEqual(CombatStance.ParryMode, CombatStanceBehavior.GetStance(c));
        Assert.AreEqual(options.ParrySkillName, CombatStanceBehavior.GetParrySkillName(c));
        Assert.AreEqual(5, c.ActionPoints.Available);
        Assert.AreEqual(1, c.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    [DataRow(CombatStance.DodgeFocus)]
    [DataRow(CombatStance.BlockWithShield)]
    public async Task SetStance_FreeStanceFromParryMode_CostsNothingAndEndsParryMode(CombatStance stance)
    {
        var c = await CreateFighterAsync();
        var options = DefenseOptions.For(c, Info(await EquippedAsync(LongswordId, EquipmentSlot.MainHand), Shield()));
        Combat.SetStance(c, CombatStance.ParryMode, options, OneAPOneFat);

        Combat.SetStance(c, stance, options, OneAPOneFat);

        Assert.AreEqual(stance, CombatStanceBehavior.GetStance(c));
        Assert.IsFalse(CombatStanceBehavior.IsInParryMode(c));
        Assert.AreEqual(5, c.ActionPoints.Available, "Only parry mode cost anything");
    }

    [TestMethod]
    public async Task SetStance_Normal_ClearsTheStance()
    {
        var c = await CreateFighterAsync();
        Combat.SetStance(c, CombatStance.DodgeFocus, DefenseOptions.For(c, Info()), OneAPOneFat);

        Combat.SetStance(c, CombatStance.Normal, DefenseOptions.For(c, Info()), OneAPOneFat);

        Assert.AreEqual(CombatStance.Normal, CombatStanceBehavior.GetStance(c));
    }

    [TestMethod]
    public async Task StanceRefusal_ParryModeWithoutMeleeWeaponOrBlockWithoutShield_Refused()
    {
        var c = await CreateFighterAsync();
        var bare = DefenseOptions.For(c, Info()); // empty hands, no shield

        StringAssert.Contains(CombatService.StanceRefusal(c, CombatStance.ParryMode, bare, OneAPOneFat), "melee weapon");
        StringAssert.Contains(CombatService.StanceRefusal(c, CombatStance.BlockWithShield, bare, OneAPOneFat), "shield");
        Assert.ThrowsExactly<InvalidOperationException>(() => Combat.SetStance(c, CombatStance.ParryMode, bare, OneAPOneFat));
        Assert.AreEqual(CombatStance.Normal, CombatStanceBehavior.GetStance(c));
    }

    [TestMethod]
    public async Task StanceRefusal_ParryModeWithoutTheAP_Refused()
    {
        var c = await CreateFighterAsync();
        c.ActionPoints.Available = 0;
        var options = DefenseOptions.For(c, Info(await EquippedAsync(LongswordId, EquipmentSlot.MainHand)));

        StringAssert.Contains(CombatService.StanceRefusal(c, CombatStance.ParryMode, options, OneAPOneFat), "AP and FAT");
    }

    /// <summary>
    /// The stance picks the defense (as the Play page's Defend screen and the defense panel do),
    /// when that defense is available against the attack.
    /// </summary>
    [TestMethod]
    [DataRow(CombatStance.ParryMode, TargetingActionType.MeleeAttack, DefenseType.Parry)]
    [DataRow(CombatStance.ParryMode, TargetingActionType.RangedAttack, null, DisplayName = "No parry against ranged")]
    [DataRow(CombatStance.DodgeFocus, TargetingActionType.RangedAttack, DefenseType.Dodge)]
    [DataRow(CombatStance.BlockWithShield, TargetingActionType.MeleeAttack, DefenseType.ShieldBlock)]
    [DataRow(CombatStance.Normal, TargetingActionType.MeleeAttack, null)]
    public async Task PreferredDefense_Stance_PicksItsDefense(CombatStance stance, TargetingActionType attack, DefenseType? expected)
    {
        var c = await CreateFighterAsync();
        var equipped = Info(await EquippedAsync(LongswordId, EquipmentSlot.MainHand), Shield());
        Combat.SetStance(c, stance == CombatStance.Normal ? CombatStance.DodgeFocus : stance, DefenseOptions.For(c, equipped), OneAPOneFat);
        if (stance == CombatStance.Normal)
            Combat.SetStance(c, CombatStance.Normal, DefenseOptions.For(c, equipped), OneAPOneFat);

        Assert.AreEqual(expected, DefenseOptions.For(c, equipped).PreferredDefense(attack));
    }

    [TestMethod]
    public async Task PreferredDefense_DodgeFocusButCantPay_None()
    {
        var c = await CreateFighterAsync();
        Combat.SetStance(c, CombatStance.DodgeFocus, DefenseOptions.For(c, Info()), OneAPOneFat);
        c.ActionPoints.Available = 0;

        Assert.IsNull(DefenseOptions.For(c, Info()).PreferredDefense(TargetingActionType.MeleeAttack));
    }

    #endregion
}