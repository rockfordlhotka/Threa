using Csla;
using GameMechanics.Combat;
using GameMechanics.Combat.Effects;
using GameMechanics.Items;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Linq;
using System.Threading.Tasks;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// ItemTemplateEdit's JSON settings as the item editor reads and writes them (no schema of its own).
/// </summary>
[TestClass]
public class ItemTemplateSettingsTests : TestBase
{
    private async Task<ItemTemplateEdit> NewTemplateAsync()
    {
        var provider = InitServices();
        return await provider.GetRequiredService<IDataPortal<ItemTemplateEdit>>().CreateAsync();
    }

    [TestMethod]
    public async Task SetWeaponDamage_ReadsBack_AndSetsLegacyPrimary()
    {
        var template = await NewTemplateAsync();

        template.SetWeaponDamage(new DamageTypeValues { Cutting = 4, Energy = 2 });

        var read = template.GetWeaponDamage();
        Assert.AreEqual(4, read.Cutting);
        Assert.AreEqual(2, read.Energy);
        Assert.AreEqual(0, read.Bashing);
        Assert.AreEqual("Cutting", template.DamageType);
        Assert.AreEqual(4, template.SVModifier);
    }

    [TestMethod]
    public async Task SetWeaponDamage_KeepsApOffsetAndSvMax()
    {
        var template = await NewTemplateAsync();
        template.WeaponDamage = """{"Cutting": {"sv": 4, "ap": 5, "svMax": 8}, "Energy": {"sv": 0, "ap": 2}}""";

        var damage = template.GetWeaponDamage();
        Assert.AreEqual(4, damage.Cutting);
        damage.Cutting = 6;
        template.SetWeaponDamage(damage);

        var profile = WeaponDamageProfile.FromJson(template.WeaponDamage)!;
        Assert.AreEqual(new DamageTypeEntry(6, 5, 8), profile.GetEntry(DamageType.Cutting));
        Assert.AreEqual(new DamageTypeEntry(0, 2, null), profile.GetEntry(DamageType.Energy));
    }

    [TestMethod]
    public async Task SetWeaponDamage_AllZero_ClearsDamage()
    {
        var template = await NewTemplateAsync();
        template.SetWeaponDamage(new DamageTypeValues { Bashing = 3 });

        template.SetWeaponDamage(new DamageTypeValues());

        Assert.IsTrue(string.IsNullOrEmpty(template.WeaponDamage));
        Assert.AreEqual(string.Empty, template.DamageType);
        Assert.AreEqual(0, template.SVModifier);
        Assert.IsTrue(template.GetWeaponDamage().IsEmpty);
    }

    [TestMethod]
    public async Task GetWeaponDamage_LegacySingleType_Read()
    {
        var template = await NewTemplateAsync();
        template.WeaponDamage = null;
        template.DamageType = "Piercing";
        template.SVModifier = 5;

        Assert.AreEqual(5, template.GetWeaponDamage().Piercing);
    }

    [TestMethod]
    public async Task ArmorAbsorption_RoundTrips_EveryTypeListed()
    {
        var template = await NewTemplateAsync();

        template.SetArmorAbsorption(new DamageTypeValues { Cutting = 5, Piercing = 4 });

        Assert.AreEqual("""{"Bashing":0,"Cutting":5,"Piercing":4,"Projectile":0,"Energy":0}""", template.ArmorAbsorption);
        var read = template.GetArmorAbsorption();
        Assert.AreEqual(5, read.Cutting);
        Assert.AreEqual(4, read.Piercing);
    }

    [TestMethod]
    public async Task GetArmorAbsorption_BadJson_IsZero()
    {
        var template = await NewTemplateAsync();
        template.ArmorAbsorption = "not json";

        Assert.IsTrue(template.GetArmorAbsorption().IsEmpty);
    }

    [TestMethod]
    public async Task GetRangedSettings_NoRangedSkill_UsesRelatedSkill()
    {
        var template = await NewTemplateAsync();
        template.RelatedSkill = "archery";
        template.CustomProperties = """{"isRangedWeapon":true,"ammoType":"Arrow"}""";

        var props = template.GetRangedSettings();

        Assert.IsNotNull(props);
        Assert.AreEqual("archery", props.RangedSkill);
    }

    [TestMethod]
    public async Task GetRangedSettings_NotRanged_IsNull()
    {
        var template = await NewTemplateAsync();
        template.CustomProperties = """{"ammoType":"9mm","damageModifier":5}""";

        Assert.IsNull(template.GetRangedSettings());
    }

    [TestMethod]
    public async Task RangedSettings_Damage_SetsPerTypeAndBaseSV()
    {
        var template = await NewTemplateAsync();
        var props = new RangedWeaponProperties { IsRangedWeapon = true, AmmoType = "9mm", Capacity = 15, ChamberCapacity = 1 };

        props.SetDamage(new DamageTypeValues { Projectile = 3, Energy = 1 });
        template.SetRangedSettings(props);

        var read = template.GetRangedSettings()!;
        Assert.AreEqual(3, read.BaseSVModifier, "combat adds the highest modifier");
        Assert.AreEqual(3, read.GetDamageValues().Projectile);
        Assert.AreEqual(1, read.GetDamageValues().Energy);
        Assert.IsFalse(template.CustomProperties!.Contains("TotalCapacity"), "computed value isn't stored");
    }

    [TestMethod]
    [DataRow(WeaponType.Bow, true)]
    [DataRow(WeaponType.Crossbow, true)]
    [DataRow(WeaponType.Pistol, true)]
    [DataRow(WeaponType.Rifle, true)]
    [DataRow(WeaponType.Shotgun, true)]
    [DataRow(WeaponType.SMG, true)]
    [DataRow(WeaponType.Thrown, true)]
    [DataRow(WeaponType.Wand, true)]
    [DataRow(WeaponType.None, false)]
    [DataRow(WeaponType.Sword, false)]
    [DataRow(WeaponType.Dagger, false)]
    [DataRow(WeaponType.Unarmed, false)]
    public void IsRangedWeaponType_ByType(WeaponType type, bool ranged)
    {
        Assert.AreEqual(ranged, ItemTemplateEdit.IsRangedWeaponType(type));
    }

    [TestMethod]
    public async Task MatchRangedSettingsToWeaponType_RangedToMelee_ClearsRangedSettings()
    {
        var template = await NewTemplateAsync();
        template.ItemType = ItemType.Weapon;
        template.WeaponType = WeaponType.Rifle;
        template.SetRangedSettings(new RangedWeaponProperties { AmmoType = "5mm", Capacity = 30 });

        template.WeaponType = WeaponType.Sword;
        template.MatchRangedSettingsToWeaponType();

        Assert.IsNull(template.GetRangedSettings(), "a melee weapon isn't treated as ranged");
        Assert.IsTrue(string.IsNullOrEmpty(template.CustomProperties));
    }

    [TestMethod]
    public async Task MatchRangedSettingsToWeaponType_MeleeToRanged_StoresGivenSettingsOrDefaults()
    {
        var template = await NewTemplateAsync();
        template.ItemType = ItemType.Weapon;
        template.WeaponType = WeaponType.Pistol;

        template.MatchRangedSettingsToWeaponType();
        var defaults = template.GetRangedSettings();
        Assert.IsNotNull(defaults);
        Assert.AreEqual(new RangedWeaponProperties().ReloadType, defaults.ReloadType);

        // Briefly melee, then ranged again: the editor's settings come back
        var kept = new RangedWeaponProperties { AmmoType = "9mm", Capacity = 15 };
        template.WeaponType = WeaponType.Mace;
        template.MatchRangedSettingsToWeaponType(kept);
        template.WeaponType = WeaponType.Pistol;
        template.MatchRangedSettingsToWeaponType(kept);

        var read = template.GetRangedSettings()!;
        Assert.AreEqual("9mm", read.AmmoType);
        Assert.AreEqual(15, read.Capacity);
    }

    [TestMethod]
    public async Task MatchRangedSettingsToWeaponType_RangedToRanged_KeepsStoredSettings()
    {
        var template = await NewTemplateAsync();
        template.ItemType = ItemType.Weapon;
        template.WeaponType = WeaponType.Pistol;
        template.SetRangedSettings(new RangedWeaponProperties { AmmoType = "9mm", Capacity = 15 });

        template.WeaponType = WeaponType.SMG;
        template.MatchRangedSettingsToWeaponType(new RangedWeaponProperties { AmmoType = "other" });

        Assert.AreEqual("9mm", template.GetRangedSettings()!.AmmoType);
    }

    [TestMethod]
    public async Task MatchRangedSettingsToWeaponType_ImplantNoLongerWeapon_ClearsRangedSettings()
    {
        var template = await NewTemplateAsync();
        template.ItemType = ItemType.Implant;
        template.WeaponType = WeaponType.Pistol;
        template.MatchRangedSettingsToWeaponType(new RangedWeaponProperties { AmmoType = "9mm", Capacity = 10 });
        Assert.AreEqual(10, template.GetRangedSettings()!.Capacity, "a ranged implant weapon has ranged settings");

        template.WeaponType = WeaponType.None;
        template.MatchRangedSettingsToWeaponType();

        Assert.IsNull(template.GetRangedSettings());
    }

    [TestMethod]
    public async Task MatchRangedSettingsToWeaponType_MeleeWithOtherSettings_LeavesThem()
    {
        var template = await NewTemplateAsync();
        template.CustomProperties = """{"ammoType":"9mm","damageModifier":5}""";
        template.WeaponType = WeaponType.Sword;

        template.MatchRangedSettingsToWeaponType();

        Assert.AreEqual("""{"ammoType":"9mm","damageModifier":5}""", template.CustomProperties);
    }

    [TestMethod]
    public void RangedSettings_LegacyModifier_ReadsAsProjectile()
    {
        var props = RangedWeaponProperties.FromJson("""{"isRangedWeapon":true,"baseSVModifier":5}""")!;

        Assert.AreEqual(5, props.GetDamageValues().Projectile);
    }

    [TestMethod]
    public async Task AmmoSettings_Edit_KeepsSettingsTheEditorDoesNotShow()
    {
        var template = await NewTemplateAsync();
        template.ItemType = ItemType.Ammunition;
        template.CustomProperties = new AmmunitionProperties
        {
            AmmoType = "9mm",
            DamageModifier = 5,
            PenetrationModifier = 2,
            IsEnergyAmmo = true,
            OnHitEffect = AttackEffectGrant.CreateDotEffect("Burning", 2, DamageType.Energy, 3, "9mm")
        }.ToJson();

        var props = template.GetAmmoSettings()!;
        props.AccuracyModifier = 1;
        template.SetAmmoSettings(props);

        var read = AmmunitionProperties.FromJson(template.CustomProperties)!;
        Assert.AreEqual(1, read.AccuracyModifier);
        Assert.AreEqual(2, read.PenetrationModifier);
        Assert.IsTrue(read.IsEnergyAmmo);
        Assert.IsTrue(read.IsAmmunition);
        Assert.IsNotNull(read.OnHitEffect);
        Assert.AreEqual("Burning", read.OnHitEffect.EffectName);
    }

    [TestMethod]
    public void AmmoSettings_Damage_SetsPerTypeAndSum()
    {
        var props = new AmmunitionProperties { AmmoType = "12mm" };

        props.SetDamage(new DamageTypeValues { Projectile = 6, Energy = 2 });

        Assert.AreEqual(8, props.DamageModifier, "a ranged hit adds the sum");
        Assert.AreEqual(6, props.DamageModifiers!["Projectile"]);
        Assert.AreEqual(2, props.DamageModifiers["Energy"]);
        Assert.IsFalse(props.DamageModifiers.ContainsKey("Bashing"));
    }

    [TestMethod]
    public void AmmoSettings_LegacyModifier_ReadsAsProjectile()
    {
        var props = AmmunitionProperties.FromJson("""{"ammoType":"9mm","damageModifier":5}""")!;

        Assert.AreEqual(5, props.GetDamageValues().Projectile);
    }

    [TestMethod]
    public async Task AmmoContainerSettings_RoundTrip()
    {
        var template = await NewTemplateAsync();

        template.SetAmmoContainerSettings(new AmmoContainerProperties
        {
            IsAmmoContainer = false,
            AmmoType = "5mm",
            Capacity = 30,
            ContainerType = AmmoContainerType.Magazine,
            AllowedAmmoTypes = "5mm,5mm AP"
        });

        var read = template.GetAmmoContainerSettings()!;
        Assert.IsTrue(read.IsAmmoContainer);
        Assert.AreEqual(30, read.Capacity);
        Assert.IsTrue(read.CanHoldAmmoType("5mm AP"));
    }

    [TestMethod]
    public async Task Settings_SaveAndFetch_Persist()
    {
        var provider = InitServices();
        var dp = provider.GetRequiredService<IDataPortal<ItemTemplateEdit>>();
        var template = await dp.CreateAsync();
        template.Name = "Test pistol";
        template.ItemType = ItemType.Weapon;
        template.WeaponType = WeaponType.Pistol;
        template.EquipmentSlot = EquipmentSlot.MainHand;
        var props = new RangedWeaponProperties { IsRangedWeapon = true, RangedSkill = "handgun", AmmoType = "9mm", Capacity = 15 };
        props.SetDamage(new DamageTypeValues { Projectile = 2 });
        template.SetRangedSettings(props);
        template.SetWeaponDamage(new DamageTypeValues { Bashing = 1 });

        template = await template.SaveAsync();
        var loaded = await dp.FetchAsync(template.Id);

        var ranged = loaded.GetRangedSettings()!;
        Assert.AreEqual("handgun", ranged.RangedSkill);
        Assert.AreEqual(15, ranged.Capacity);
        Assert.AreEqual(2, ranged.BaseSVModifier);
        Assert.AreEqual(1, loaded.GetWeaponDamage().Bashing);
    }

    // ----- Stage 17: a melee weapon's reach -----

    [TestMethod]
    public async Task Reach_NewTemplate_RangeOne()
    {
        var template = await NewTemplateAsync();

        Assert.AreEqual(1, template.Reach);
    }

    [TestMethod]
    [DataRow(0, false)]
    [DataRow(1, true)]
    [DataRow(2, true)]
    [DataRow(3, false)]
    public async Task Reach_Value_OnlyRangeOneOrTwo(int reach, bool valid)
    {
        var template = await NewTemplateAsync();

        template.Reach = reach;

        Assert.AreEqual(valid, !template.BrokenRulesCollection.Any(r => r.Property == nameof(ItemTemplateEdit.Reach)));
    }

    [TestMethod]
    public async Task Reach_SaveAndFetch_PersistsAndCombatReadsIt()
    {
        var provider = InitServices();
        var dp = provider.GetRequiredService<IDataPortal<ItemTemplateEdit>>();
        var template = await dp.CreateAsync();
        template.Name = "Pike";
        template.ItemType = ItemType.Weapon;
        template.WeaponType = WeaponType.Polearm;
        template.EquipmentSlot = EquipmentSlot.MainHand;
        template.Reach = 2;

        template = await template.SaveAsync();
        var loaded = await dp.FetchAsync(template.Id);
        var stored = await provider.GetRequiredService<Threa.Dal.IItemTemplateDal>().GetTemplateAsync(template.Id);

        Assert.AreEqual(2, loaded.Reach);
        Assert.AreEqual(2, stored!.Reach);
        Assert.AreEqual(2, MeleeReach.Of(stored));
        loaded.Reach = 1;
        loaded = await loaded.SaveAsync();
        Assert.AreEqual(1, (await dp.FetchAsync(loaded.Id)).Reach, "an update writes it too");
    }
}
