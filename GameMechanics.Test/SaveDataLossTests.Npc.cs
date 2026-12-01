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

public partial class SaveDataLossTests : TestBase
{
    #region NPC templates and spawning

    private static async Task<(int sourceId, Guid backpackId)> CreateNpcSourceAsync(
        IDataPortal<CharacterEdit> dp, ICharacterItemDal itemDal)
    {
        var character = dp.Create(42);
        character.Name = "Bandit";
        character.AttributeList.First(a => a.Name == "STR").BaseValue = 13;
        character = await character.SaveAsync();

        var backpack = await itemDal.AddItemAsync(new CharacterItem
        {
            ItemTemplateId = 30, // Large Backpack
            OwnerCharacterId = character.Id,
            IsEquipped = true,
            EquippedSlot = EquipmentSlot.Back,
            EquippedSlots = [EquipmentSlot.Back]
        });
        await itemDal.AddItemAsync(new CharacterItem
        {
            ItemTemplateId = 10, // Longsword
            OwnerCharacterId = character.Id,
            ContainerItemId = backpack.Id,
            CustomName = "Stolen blade"
        });
        return (character.Id, backpack.Id);
    }

    private static void AssertCopiedItems(List<CharacterItem> copies, Guid sourceBackpackId)
    {
        Assert.AreEqual(2, copies.Count, "Both items should be copied");
        var backpack = copies.Single(i => i.ItemTemplateId == 30);
        var sword = copies.Single(i => i.ItemTemplateId == 10);
        Assert.AreNotEqual(sourceBackpackId, backpack.Id, "Copies get new instance ids");
        Assert.IsTrue(backpack.IsEquipped);
        Assert.AreEqual(EquipmentSlot.Back, backpack.EquippedSlot);
        Assert.AreEqual(backpack.Id, sword.ContainerItemId, "Container nesting points at the copied container");
        Assert.AreEqual("Stolen blade", sword.CustomName);
    }

    [TestMethod]
    public async Task NpcTemplateCreatorExecute_SourceHasItems_CopiesItemsAndAttributeBaseValues()
    {
        var provider = InitServices();
        var dp = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var dal = provider.GetRequiredService<ICharacterDal>();
        var itemDal = provider.GetRequiredService<ICharacterItemDal>();
        var (sourceId, backpackId) = await CreateNpcSourceAsync(dp, itemDal);

        var creatorPortal = provider.GetRequiredService<IDataPortal<NpcTemplateCreator>>();
        var creator = creatorPortal.Create();
        creator.SourceCharacterId = sourceId;
        creator.TemplateName = "Bandit Template";
        creator = await creatorPortal.ExecuteAsync(creator);

        Assert.IsTrue(creator.Success, creator.ErrorMessage);
        var template = await dal.GetCharacterAsync(creator.CreatedTemplateId);
        Assert.AreEqual(13, template.AttributeList.First(a => a.Name == "STR").BaseValue,
            "Attribute BaseValue must be copied");
        AssertCopiedItems(await itemDal.GetCharacterItemsAsync(creator.CreatedTemplateId), backpackId);
        Assert.AreEqual(2, (await itemDal.GetCharacterItemsAsync(sourceId)).Count, "Source keeps its items");
    }

    [TestMethod]
    public async Task NpcSpawnerExecute_TemplateHasItems_CopiesItemsAndAttributeBaseValues()
    {
        var provider = InitServices();
        var dp = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var dal = provider.GetRequiredService<ICharacterDal>();
        var itemDal = provider.GetRequiredService<ICharacterItemDal>();
        var tableDal = provider.GetRequiredService<ITableDal>();
        var (sourceId, _) = await CreateNpcSourceAsync(dp, itemDal);

        var creatorPortal = provider.GetRequiredService<IDataPortal<NpcTemplateCreator>>();
        var creator = creatorPortal.Create();
        creator.SourceCharacterId = sourceId;
        creator.TemplateName = "Bandit Template";
        creator = await creatorPortal.ExecuteAsync(creator);
        Assert.IsTrue(creator.Success, creator.ErrorMessage);
        var templateId = creator.CreatedTemplateId;
        var templateBackpackId = (await itemDal.GetCharacterItemsAsync(templateId)).Single(i => i.ItemTemplateId == 30).Id;

        var table = await tableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(),
            Name = "Test Table",
            GameMasterId = 42,
            CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy
        });

        var spawnerPortal = provider.GetRequiredService<IDataPortal<NpcSpawner>>();
        var spawner = spawnerPortal.Create();
        spawner.TemplateId = templateId;
        spawner.TableId = table.Id;
        spawner.Name = "Bandit 1";
        spawner = await spawnerPortal.ExecuteAsync(spawner);

        Assert.IsTrue(spawner.Success, spawner.ErrorMessage);
        var npc = await dal.GetCharacterAsync(spawner.SpawnedCharacterId);
        Assert.AreEqual(13, npc.AttributeList.First(a => a.Name == "STR").BaseValue,
            "Attribute BaseValue must be copied");
        AssertCopiedItems(await itemDal.GetCharacterItemsAsync(spawner.SpawnedCharacterId), templateBackpackId);
        Assert.AreEqual(2, (await itemDal.GetCharacterItemsAsync(templateId)).Count, "Template keeps its items");
    }

    [TestMethod]
    public async Task NpcTemplateCreatorAndSpawner_SkillHasConcentrationSettings_CopiesThem()
    {
        var provider = InitServices();
        var dp = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var dal = provider.GetRequiredService<ICharacterDal>();
        var itemDal = provider.GetRequiredService<ICharacterItemDal>();
        var tableDal = provider.GetRequiredService<ITableDal>();
        var (sourceId, _) = await CreateNpcSourceAsync(dp, itemDal);

        // Give one stored skill settings the old hand-written copies dropped
        var source = await dal.GetCharacterAsync(sourceId);
        var skill = source.Skills.First();
        skill.RequiresPreUseConcentration = true;
        skill.RequiresPostUseConcentration = true;
        skill.PostUseInterruptionPenaltyRounds = 3;
        await dal.SaveCharacterAsync(source);

        var creatorPortal = provider.GetRequiredService<IDataPortal<NpcTemplateCreator>>();
        var creator = creatorPortal.Create();
        creator.SourceCharacterId = sourceId;
        creator.TemplateName = "Bandit Template";
        creator = await creatorPortal.ExecuteAsync(creator);
        Assert.IsTrue(creator.Success, creator.ErrorMessage);

        var templateSkill = (await dal.GetCharacterAsync(creator.CreatedTemplateId)).Skills.Single(s => s.Id == skill.Id);
        Assert.IsTrue(templateSkill.RequiresPreUseConcentration);
        Assert.IsTrue(templateSkill.RequiresPostUseConcentration);
        Assert.AreEqual(3, templateSkill.PostUseInterruptionPenaltyRounds);

        var table = await tableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(),
            Name = "Test Table",
            GameMasterId = 42,
            CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy
        });
        var spawnerPortal = provider.GetRequiredService<IDataPortal<NpcSpawner>>();
        var spawner = spawnerPortal.Create();
        spawner.TemplateId = creator.CreatedTemplateId;
        spawner.TableId = table.Id;
        spawner.Name = "Bandit 1";
        spawner = await spawnerPortal.ExecuteAsync(spawner);
        Assert.IsTrue(spawner.Success, spawner.ErrorMessage);

        var npcSkill = (await dal.GetCharacterAsync(spawner.SpawnedCharacterId)).Skills.Single(s => s.Id == skill.Id);
        Assert.IsTrue(npcSkill.RequiresPreUseConcentration);
        Assert.IsTrue(npcSkill.RequiresPostUseConcentration);
        Assert.AreEqual(3, npcSkill.PostUseInterruptionPenaltyRounds);
    }

    #endregion
}
