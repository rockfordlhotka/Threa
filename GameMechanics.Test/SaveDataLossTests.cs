using Csla;
using GameMechanics.Items;
using GameMechanics.Reference;
using GameMechanics.Skills;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Regression tests for saves that wiped stored data the business object does not carry.
/// The SQLite DALs replace a record's whole JSON on save, so an Update that builds a fresh
/// DTO from only the exposed properties loses everything else.
/// </summary>
[TestClass]
public partial class SaveDataLossTests : TestBase
{
    #region ItemTemplateEdit

    [TestMethod]
    public async Task ItemTemplateEditUpdate_DescriptionChanged_KeepsSkillBonusesAndAttributeModifiers()
    {
        var provider = InitServices();
        var dal = provider.GetRequiredService<IItemTemplateDal>();
        var dp = provider.GetRequiredService<IDataPortal<ItemTemplateEdit>>();

        var stored = await dal.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Lockpicking Chip",
            Description = "Original description",
            ItemType = ItemType.SkillChip,
            SkillBonuses =
            [
                new ItemSkillBonus { SkillName = "Lockpicking", BonusType = BonusType.GrantSkill, BonusValue = 3 }
            ],
            AttributeModifiers =
            [
                new ItemAttributeModifier { AttributeName = "DEX", ModifierType = BonusType.FlatBonus, ModifierValue = 1 }
            ]
        });

        var edit = await dp.FetchAsync(stored.Id);
        edit.Description = "Edited description";
        edit = await edit.SaveAsync();

        var reloaded = await dal.GetTemplateAsync(stored.Id);
        Assert.AreEqual("Edited description", reloaded.Description);
        Assert.AreEqual(1, reloaded.SkillBonuses.Count, "Skill bonuses must survive the save");
        Assert.AreEqual("Lockpicking", reloaded.SkillBonuses[0].SkillName);
        Assert.AreEqual(BonusType.GrantSkill, reloaded.SkillBonuses[0].BonusType);
        Assert.AreEqual(3m, reloaded.SkillBonuses[0].BonusValue);
        Assert.AreEqual(1, reloaded.AttributeModifiers.Count, "Attribute modifiers must survive the save");
        Assert.AreEqual("DEX", reloaded.AttributeModifiers[0].AttributeName);
    }

    [TestMethod]
    public async Task ItemTemplateEditUpdate_SkillwireEdited_KeepsMaxChipSlots()
    {
        var provider = InitServices();
        var dal = provider.GetRequiredService<IItemTemplateDal>();
        var dp = provider.GetRequiredService<IDataPortal<ItemTemplateEdit>>();

        var stored = await dal.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Test Skillwire",
            ItemType = ItemType.Implant,
            IsContainer = true,
            ContainerMaxWeight = 1m,
            MaxChipSlots = 4
        });

        var edit = await dp.FetchAsync(stored.Id);
        edit.Value = 5000;
        edit = await edit.SaveAsync();

        var reloaded = await dal.GetTemplateAsync(stored.Id);
        Assert.AreEqual(5000, reloaded.Value);
        Assert.AreEqual(4, reloaded.MaxChipSlots, "MaxChipSlots must survive the save");
    }

    #endregion

    #region SkillDefinitionEdit

    [TestMethod]
    public async Task SkillDefinitionEditUpdate_DescriptionChanged_KeepsUnexposedFields()
    {
        var provider = InitServices();
        var dal = provider.GetRequiredService<ISkillDal>();
        var dp = provider.GetRequiredService<IDataPortal<SkillDefinitionEdit>>();

        await dal.SaveSkillAsync(new Skill
        {
            Id = "test-fireball",
            Name = "Test Fireball",
            Description = "Original",
            Category = SkillCategory.Spell,
            IsMagic = true,
            PrimaryAttribute = "INT",
            Untrained = 7,
            Trained = 5,
            ImageUrl = "/images/fireball.png",
            CooldownType = CooldownType.Fixed,
            CooldownSeconds = 30,
            ManaRequirements =
            [
                new SkillManaRequirement { SkillId = "test-fireball", MagicSchool = MagicSchool.Fire, MinimumMana = 2 }
            ]
        });

        var edit = await dp.FetchAsync("test-fireball");
        edit.Description = "Edited";
        edit = await edit.SaveAsync();

        var reloaded = await dal.GetSkillAsync("test-fireball");
        Assert.IsNotNull(reloaded);
        Assert.AreEqual("Edited", reloaded.Description);
        Assert.AreEqual("/images/fireball.png", reloaded.ImageUrl);
        Assert.AreEqual(CooldownType.Fixed, reloaded.CooldownType);
        Assert.AreEqual(30, reloaded.CooldownSeconds);
        Assert.IsNotNull(reloaded.ManaRequirements);
        Assert.AreEqual(1, reloaded.ManaRequirements.Count);
        Assert.AreEqual(MagicSchool.Fire, reloaded.ManaRequirements[0].MagicSchool);
        Assert.AreEqual(2, reloaded.ManaRequirements[0].MinimumMana);
    }

    #endregion

    #region SpeciesEdit

    [TestMethod]
    public async Task SpeciesEditUpdate_OrcDescriptionChanged_KeepsSocModifier()
    {
        var provider = InitServices();
        var dal = provider.GetRequiredService<ISpeciesDal>();
        var dp = provider.GetRequiredService<IDataPortal<SpeciesEdit>>();

        // SpeciesDal is a static in-memory list; restore Orc afterwards
        var original = await dal.GetSpeciesAsync("Orc");
        try
        {
            var edit = await dp.FetchAsync("Orc");
            Assert.AreEqual(-1, edit.SocModifier, "SOC modifier should load");

            edit.Description = original.Description + " (edited)";
            edit = await edit.SaveAsync();

            var reloaded = await dal.GetSpeciesAsync("Orc");
            var soc = reloaded.AttributeModifiers.FirstOrDefault(m => m.AttributeName == "SOC");
            Assert.IsNotNull(soc, "SOC modifier must survive the save");
            Assert.AreEqual(-1, soc.Modifier);
            Assert.AreEqual(2, reloaded.AttributeModifiers.First(m => m.AttributeName == "STR").Modifier);
        }
        finally
        {
            await dal.SaveSpeciesAsync(original);
        }
    }

    #endregion
}
