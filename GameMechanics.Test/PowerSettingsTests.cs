using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Magic;
using GameMechanics.Powers;
using GameMechanics.Skills;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// design/POWERS.md stage 1: a power's settings on a skill definition (<see cref="PowerSettingsEdit"/>), the
/// schools' mana skills and the fifth school (migration 26), and a new school getting its mana skill.
/// </summary>
[TestClass]
public class PowerSettingsTests : TestBase
{
    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddGameMechanics();
    }

    private IDataPortal<SkillDefinitionEdit> Skills => Services!.GetRequiredService<IDataPortal<SkillDefinitionEdit>>();

    private async Task<SkillDefinitionEdit> NewSpellAsync(string id = "ember-dart")
    {
        InitServices(seedData: false);
        var skill = await Skills.CreateAsync();
        skill.Id = id;
        skill.Name = "Ember Dart";
        skill.PrimaryAttribute = "INT";
        skill.Category = SkillCategory.Spell;
        return skill;
    }

    private static string Broken(Csla.Core.BusinessBase target) => target.BrokenRulesCollection.ToString();

    // === Settings on a skill ===

    [TestMethod]
    public async Task Save_SpellWithEverySetting_FetchedBackTheSame()
    {
        var skill = await NewSpellAsync();
        var costs = Services!.GetRequiredService<IChildDataPortal<PowerCostEdit>>();
        var components = Services!.GetRequiredService<IChildDataPortal<PowerComponentEdit>>();
        var power = skill.Power;
        power.PoolCosts.AddCost(PowerPools.Mana("fire"), 2, costs);
        power.PoolCosts.AddCost(PowerPools.Mana("light"), 1, costs);
        power.GenericCost = 1;
        power.Speed = PowerSpeed.Instant;
        power.Gestures = true;
        power.Vocals = true;
        power.Components.AddComponent(7, 2, components);
        power.CheckKind = PowerCheckKind.TargetResistance;
        power.ResistWith = "WIL";
        power.Delivery = PowerDeliveryKind.Area;
        power.Range = 3;
        power.AreaMeters = 4;
        power.EffectTemplateId = 9;
        power.DamageType = "Energy";
        power.BaseDamage = 4;
        power.Scale = PowerScale.RVe;
        power.Healing = PowerHealing.AtOnceBySV;
        power.PumpFatigue = true;
        power.PumpBuys = PowerPumpBuys.Damage | PowerPumpBuys.Range;
        power.VariableCost = true;
        power.PumpDescription = "+1 SV damage";
        power.Lasting = PowerLastingKind.Sustained;
        power.SustainTier = PowerSustainTier.Major;
        power.SetTag(PowerTags.Divine, true);
        Assert.IsTrue(skill.IsSavable, Broken(skill) + Broken(power));

        skill = await skill.SaveAsync();
        var loaded = await Skills.FetchAsync("ember-dart");

        var p = loaded.Power;
        CollectionAssert.AreEqual(new[] { "mana:fire 2", "mana:light 1" }, p.PoolCosts.Select(c => $"{c.Pool} {c.Amount}").ToArray());
        Assert.AreEqual("fire", p.PoolCosts[0].School);
        Assert.AreEqual(1, p.GenericCost);
        Assert.AreEqual(PowerSpeed.Instant, p.Speed);
        Assert.IsTrue(p.Gestures && p.Vocals);
        Assert.AreEqual("7x2", $"{p.Components.Single().ItemTemplateId}x{p.Components.Single().Quantity}");
        Assert.AreEqual(PowerCheckKind.TargetResistance, p.CheckKind);
        Assert.AreEqual("WIL", p.ResistWith);
        Assert.AreEqual(PowerDeliveryKind.Area, p.Delivery);
        Assert.AreEqual(3, p.Range);
        Assert.AreEqual(4, p.AreaMeters);
        Assert.AreEqual(9, p.EffectTemplateId);
        Assert.AreEqual("Energy", p.DamageType);
        Assert.AreEqual(4, p.BaseDamage);
        Assert.AreEqual(PowerScale.RVe, p.Scale);
        Assert.AreEqual(PowerHealing.AtOnceBySV, p.Healing);
        Assert.IsTrue(p.PumpFatigue);
        Assert.AreEqual(PowerPumpBuys.Damage | PowerPumpBuys.Range, p.PumpBuys);
        Assert.IsTrue(p.VariableCost);
        Assert.AreEqual("+1 SV damage", p.PumpDescription);
        Assert.AreEqual(PowerLastingKind.Sustained, p.Lasting);
        Assert.AreEqual(PowerSustainTier.Major, p.SustainTier);
        CollectionAssert.AreEquivalent(new[] { PowerTags.Magical, PowerTags.Divine }, p.Tags.ToArray());
    }

    [TestMethod]
    public async Task Save_SpellWithDispelTags_FetchedBackTheSame()
    {
        // Stage 11 (design/POWERS.md "Built (stage 11)"): the skill editor's Dispels boxes give and take the
        // power's dispel tags (PowerSettingsEdit.SetDispelTag); they are saved with the settings
        var skill = await NewSpellAsync();
        var power = skill.Power;
        power.SetDispelTag(PowerTags.Magical, true);
        power.SetDispelTag(PowerTags.Powered, true);
        power.SetDispelTag(PowerTags.Magical, false);
        CollectionAssert.AreEqual(new[] { PowerTags.Powered }, power.DispelTags.ToArray());
        Assert.IsTrue(skill.IsSavable, Broken(skill) + Broken(power));

        skill = await skill.SaveAsync();
        var loaded = await Skills.FetchAsync("ember-dart");

        CollectionAssert.AreEqual(new[] { PowerTags.Powered }, loaded.Power.DispelTags.ToArray());
        Assert.IsTrue(loaded.Power.HasDispelTag(PowerTags.Powered));
        Assert.IsFalse(loaded.Power.HasDispelTag(PowerTags.Magical));
    }

    [TestMethod]
    public async Task DispelTags_StoredInCanonicalPowerTagNames()
    {
        // Review finding 8: the dispel tags are stored in their canonical PowerTags names - the comparison is
        // case-insensitive, and what is read, set and loaded is normalized (PowerTags.Clean), so the rule and
        // a dispel's matching agree whatever case the tag was given in
        var skill = await NewSpellAsync();
        var power = skill.Power;
        power.SetDispelTag("MAGICAL", true);
        power.SetDispelTag("Divine", true);
        CollectionAssert.AreEqual(new[] { PowerTags.Magical, PowerTags.Divine }, power.DispelTags.ToArray());
        Assert.IsTrue(power.HasDispelTag("magicAL"));
        Assert.IsTrue(power.HasDispelTag("DIVINE"));
        Assert.IsFalse(power.HasDispelTag(PowerTags.Powered));

        // An unknown tag is still refused by the rule, as before
        power.SetDispelTag("plasma", true);
        Assert.IsFalse(skill.IsSavable, "an unknown dispel tag is not a tag: the known tags are the PowerTags");
        power.SetDispelTag("plasma", false);
        Assert.IsTrue(skill.IsSavable, Broken(skill) + Broken(power));

        skill = await skill.SaveAsync();
        var loaded = await Skills.FetchAsync("ember-dart");
        CollectionAssert.AreEqual(new[] { PowerTags.Magical, PowerTags.Divine }, loaded.Power.DispelTags.ToArray());
        Assert.IsTrue(loaded.Power.HasDispelTag("magical"));

        // Settings stored with a non-canonical tag (before the normalization) are normalized on load too
        await Services!.GetRequiredService<ISkillDal>().SaveSkillAsync(new Skill
        {
            Id = "loose-tag", Name = "Loose Tag", Category = SkillCategory.Spell, PrimaryAttribute = "INT",
            IsMagic = true, Untrained = 5, Trained = 3,
            Power = new PowerSettings { Outcome = new PowerOutcome { DispelTags = ["MAGICAL"] } }
        });
        var reloaded = await Skills.FetchAsync("loose-tag");
        CollectionAssert.AreEqual(new[] { PowerTags.Magical }, reloaded.Power.DispelTags.ToArray());
    }

    [TestMethod]
    public async Task Category_MadeASpell_GetsTheMagicalTag()
    {
        var skill = await NewSpellAsync();

        CollectionAssert.AreEqual(new[] { PowerTags.Magical }, skill.Power.Tags.ToArray());
    }

    [TestMethod]
    public async Task Save_SkillThatIsntAPower_StoresNoPowerSettings()
    {
        var skill = await NewSpellAsync();
        skill.Power.GenericCost = 2;
        skill.Category = SkillCategory.Knowledge;

        skill = await skill.SaveAsync();

        var stored = await Services!.GetRequiredService<ISkillDal>().GetSkillAsync("ember-dart");
        Assert.IsNull(stored!.Power);
        Assert.AreEqual(0, (await Skills.FetchAsync("ember-dart")).Power.GenericCost, "fetched with fresh settings");
    }

    [TestMethod]
    public async Task Takes_InstantThatTakesAFullRound_Refused()
    {
        var skill = await NewSpellAsync();
        skill.Takes = ActionTakes.FullRound;
        Assert.IsTrue(skill.IsValid, "a sorcery may take rounds");

        skill.Power.Speed = PowerSpeed.Instant;

        StringAssert.Contains(Broken(skill), "An instant takes a phase");
        skill.Takes = ActionTakes.OneAction;
        Assert.IsTrue(skill.IsValid, Broken(skill));
    }

    // === The settings' rules ===

    [TestMethod]
    public async Task Rules_EachBadSetting_Refused()
    {
        var skill = await NewSpellAsync();
        var power = skill.Power;

        power.GenericCost = -1;
        Assert.IsFalse(power.IsValid, "generic cost below 0");
        power.GenericCost = 0;

        power.CheckKind = PowerCheckKind.TargetResistance;
        StringAssert.Contains(Broken(power), "resists with");
        power.ResistWith = "END";
        Assert.IsTrue(power.IsValid, Broken(power));

        power.CheckKind = PowerCheckKind.FixedTV;
        power.CheckTV = 0;
        StringAssert.Contains(Broken(power), "fixed TV");
        // Decision 55: a check against the target's defense rolls the casting TV first (stage 5a)
        power.CheckKind = PowerCheckKind.TargetDefense;
        StringAssert.Contains(Broken(power), "casting TV");
        power.CheckKind = PowerCheckKind.FixedTV;
        power.CheckTV = 8;

        power.BaseDamage = -1;
        Assert.IsFalse(power.IsValid, "base damage below 0");
        power.BaseDamage = 0;

        power.Delivery = PowerDeliveryKind.Place;
        StringAssert.Contains(Broken(power), "size in meters");
        power.AreaMeters = 6;
        // Stage 7: a place lasts a while
        StringAssert.Contains(Broken(power), "lasts a while");
        power.Lasting = PowerLastingKind.Sustained;
        Assert.IsTrue(power.IsValid, Broken(power));

        // Decision 52: past range 100 (10 km), for the range or an area's radius, is a ritual
        power.Range = GameRules.MaxPowerRangeValue + 1;
        StringAssert.Contains(Broken(power), "ritual");
        power.Range = GameRules.MaxPowerRangeValue;
        Assert.IsTrue(power.IsValid, Broken(power));
        // Self has no range (the editor hides it), so a range left over can't block the save
        power.Delivery = PowerDeliveryKind.Self;
        power.Range = GameRules.MaxPowerRangeValue + 50;
        Assert.IsTrue(power.IsValid, Broken(power));
        power.Delivery = PowerDeliveryKind.Place;
        StringAssert.Contains(Broken(power), "ritual");
        power.Range = GameRules.MaxPowerRangeValue;
        power.AreaMeters = 10_001;
        StringAssert.Contains(Broken(power), "ritual");
        power.AreaMeters = 10_000;
        Assert.IsTrue(power.IsValid, Broken(power));
        power.AreaMeters = 6;

        power.PumpFatigue = true;
        StringAssert.Contains(Broken(power), "a point of power buys");
        power.PumpBuys = PowerPumpBuys.Duration;
        Assert.IsTrue(power.IsValid, Broken(power));

        // An X alone needs it too
        power.PumpFatigue = false;
        power.PumpBuys = PowerPumpBuys.None;
        Assert.IsTrue(power.IsValid, Broken(power));
        power.VariableCost = true;
        StringAssert.Contains(Broken(power), "a point of power buys");
        power.PumpBuys = PowerPumpBuys.Healing;
        Assert.IsTrue(power.IsValid, Broken(power));
    }

    [TestMethod]
    public async Task Rules_CostWithNoSchoolOrNoAmount_Refused()
    {
        var skill = await NewSpellAsync();
        var cost = skill.Power.PoolCosts.AddCost(string.Empty, 0, Services!.GetRequiredService<IChildDataPortal<PowerCostEdit>>());

        Assert.IsFalse(skill.IsSavable);
        StringAssert.Contains(Broken(cost), "Pick the school");
        StringAssert.Contains(Broken(cost), "at least 1");
        cost.School = "water";
        cost.Amount = 1;
        Assert.IsTrue(skill.IsSavable, Broken(cost));
        Assert.AreEqual("mana:water", cost.Pool);
    }

    [TestMethod]
    public async Task Category_SpellWithAnUnfinishedCostMadeKnowledge_SettingsResetAndSavable()
    {
        var skill = await NewSpellAsync();
        skill.Power.PoolCosts.AddCost(string.Empty, 1, Services!.GetRequiredService<IChildDataPortal<PowerCostEdit>>());
        skill.Power.Speed = PowerSpeed.Instant;
        Assert.IsFalse(skill.IsValid);

        skill.Category = SkillCategory.Knowledge;

        Assert.IsTrue(skill.IsValid, Broken(skill) + Broken(skill.Power));
        Assert.AreEqual(0, skill.Power.PoolCosts.Count);
        Assert.AreEqual(PowerSpeed.Sorcery, skill.Power.Speed);
        Assert.AreEqual(0, skill.Power.Tags.Count);
    }

    [TestMethod]
    [DataRow("mana:fire", "fire")]
    [DataRow("mana:", null)]
    [DataRow("battery", null)]
    public void SchoolOf_PoolKind_TheSchoolOrNone(string pool, string? school)
    {
        Assert.AreEqual(school, PowerPools.SchoolOf(pool));
    }

    // === Schools and their mana skills ===

    [TestMethod]
    [DataRow("fire", "Fire Mana", "END/WIL")]
    [DataRow("water", "Water Mana", "INT/ITT")]
    [DataRow("light", "Light Mana", "WIL/SOC")]
    [DataRow("life", "Life Mana", "STR/ITT")]
    [DataRow("dark", "Dark Mana", "INT/PHY")]
    public async Task Schema_EachCoreSchool_HasItsManaSkill(string school, string name, string attributes)
    {
        InitServices(seedData: false);
        var stored = await Services!.GetRequiredService<IMagicSchoolDal>().GetSchoolAsync(school);
        var skill = await Services!.GetRequiredService<ISkillDal>().GetSkillAsync(stored!.ManaSkillId);

        Assert.IsTrue(stored.IsCore);
        Assert.IsNotNull(skill);
        Assert.AreEqual(name, skill.Name);
        Assert.AreEqual(attributes, skill.PrimaryAttribute);
        Assert.AreEqual(SkillCategory.Mana, skill.Category);
        Assert.AreEqual(ResultTableType.ManaRecovery, skill.ResultTable);
    }

    [TestMethod]
    public async Task Insert_NewSchool_GetsItsManaSkill()
    {
        InitServices(seedData: false);
        var school = await Services!.GetRequiredService<IDataPortal<MagicSchoolDefinitionEdit>>().CreateAsync();
        school.Id = "storm";
        school.Name = "Storm";

        school = await school.SaveAsync();

        Assert.AreEqual("storm-mana", school.ManaSkillId);
        var skill = await Services!.GetRequiredService<ISkillDal>().GetSkillAsync("storm-mana");
        Assert.AreEqual("Storm Mana", skill!.Name);
        Assert.AreEqual(ManaSkills.DefaultAttribute, skill.PrimaryAttribute);
        Assert.AreEqual(SkillCategory.Mana, skill.Category);
    }

    [TestMethod]
    public async Task Insert_NewSchoolNamingASkillThatExists_KeepsThatSkill()
    {
        InitServices(seedData: false);
        var skills = Services!.GetRequiredService<ISkillDal>();
        await skills.SaveSkillAsync(new Skill { Id = "tide-gathering", Name = "Tide Gathering", Category = SkillCategory.Mana, PrimaryAttribute = "ITT" });
        var school = await Services!.GetRequiredService<IDataPortal<MagicSchoolDefinitionEdit>>().CreateAsync();
        school.Id = "tide";
        school.Name = "Tide";
        school.ManaSkillId = "tide-gathering";

        school = await school.SaveAsync();

        Assert.AreEqual("ITT", (await skills.GetSkillAsync("tide-gathering"))!.PrimaryAttribute);
        Assert.IsNull(await skills.GetSkillAsync("tide-mana"));
    }

    [TestMethod]
    public async Task Create_SchoolWithNoIdOrName_NotSavable()
    {
        InitServices(seedData: false);
        var school = await Services!.GetRequiredService<IDataPortal<MagicSchoolDefinitionEdit>>().CreateAsync();
        StringAssert.Contains(Broken(school), "needs an id");
        StringAssert.Contains(Broken(school), "needs a name");

        school.Id = "storm";
        school.Name = "Storm";

        Assert.IsTrue(school.IsSavable, Broken(school));
    }

    [TestMethod]
    public async Task Update_SchoolGivenANewManaSkillId_GetsThatSkill()
    {
        InitServices(seedData: false);
        var portal = Services!.GetRequiredService<IDataPortal<MagicSchoolDefinitionEdit>>();
        var school = await portal.CreateAsync();
        school.Id = "storm";
        school.Name = "Storm";
        school = await school.SaveAsync();

        school.ManaSkillId = "storm-gathering";
        school = await school.SaveAsync();

        var skill = await Services!.GetRequiredService<ISkillDal>().GetSkillAsync("storm-gathering");
        Assert.AreEqual("Storm Mana", skill!.Name);
        Assert.AreEqual(SkillCategory.Mana, skill.Category);
    }

    [TestMethod]
    public async Task Delete_SchoolThatIsntCore_Deleted()
    {
        InitServices(seedData: false);
        var portal = Services!.GetRequiredService<IDataPortal<MagicSchoolDefinitionEdit>>();
        var school = await portal.CreateAsync();
        school.Id = "storm";
        school.Name = "Storm";
        school = await school.SaveAsync();

        await portal.DeleteAsync("storm");

        Assert.IsNull(await Services!.GetRequiredService<IMagicSchoolDal>().GetSchoolAsync("storm"));
        await Assert.ThrowsAsync<DataPortalException>(() => portal.DeleteAsync("fire"), "a core school stays");
    }
}
