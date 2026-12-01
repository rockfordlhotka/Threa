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
    // ItemManagementService / ItemEffectService, as registered by the web app
    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddGameMechanics();
    }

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

    // Seeded "Subdermal Armor Weave": one non-toggleable WhileEquipped effect
    private const int SubdermalArmorTemplateId = 200;
    // Seeded "Wired Reflexes Mk.I": a toggleable WhileEquipped effect (needs explicit activation)
    private const int WiredReflexesTemplateId = 201;

    /// <summary>
    /// Builds a source character the way the GM would in the UI: items added and equipped
    /// through <see cref="ItemManagementService"/>, which applies their item effects.
    /// One armor weave is worn, a second one is only carried, and a toggleable implant is
    /// installed but switched off.
    /// </summary>
    private static async Task<int> CreateNpcSourceWithEffectItemsAsync(IServiceProvider provider)
    {
        var dp = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var itemService = provider.GetRequiredService<ItemManagementService>();
        var character = dp.Create(42);
        character.Name = "Street Samurai";
        character = await character.SaveAsync();

        var worn = await itemService.AddItemToInventoryAsync(character,
            new CharacterItem { ItemTemplateId = SubdermalArmorTemplateId, OwnerCharacterId = character.Id });
        Assert.IsTrue(worn.Success, worn.ErrorMessage);
        var equip = await itemService.EquipItemAsync(character, worn.Item!.Id);
        Assert.IsTrue(equip.Success, equip.ErrorMessage);

        var carried = await itemService.AddItemToInventoryAsync(character,
            new CharacterItem { ItemTemplateId = SubdermalArmorTemplateId, OwnerCharacterId = character.Id });
        Assert.IsTrue(carried.Success, carried.ErrorMessage);

        var reflexes = await itemService.AddItemToInventoryAsync(character,
            new CharacterItem { ItemTemplateId = WiredReflexesTemplateId, OwnerCharacterId = character.Id });
        Assert.IsTrue(reflexes.Success, reflexes.ErrorMessage);
        var equipReflexes = await itemService.EquipItemAsync(character, reflexes.Item!.Id);
        Assert.IsTrue(equipReflexes.Success, equipReflexes.ErrorMessage);

        character = await character.SaveAsync();
        var sourceEffect = character.Effects.Single();
        Assert.AreEqual(worn.Item.Id, sourceEffect.SourceItemId, "Precondition: equipping applied the armor effect");
        return character.Id;
    }

    /// <summary>
    /// The copy must look as if the GM had equipped the copied items: the worn armor's
    /// effect exactly once, tied to the copied armor (not the source's), and nothing from
    /// the carried armor or the switched-off toggleable implant.
    /// </summary>
    private static async Task AssertEquippedItemEffectsAsync(IServiceProvider provider, int characterId, int sourceId)
    {
        var dal = provider.GetRequiredService<ICharacterDal>();
        var itemDal = provider.GetRequiredService<ICharacterItemDal>();
        var items = await itemDal.GetCharacterItemsAsync(characterId);
        var sourceItemIds = (await itemDal.GetCharacterItemsAsync(sourceId)).Select(i => i.Id).ToHashSet();
        var wornArmor = items.Single(i => i.ItemTemplateId == SubdermalArmorTemplateId && i.IsEquipped);
        Assert.IsTrue(items.Single(i => i.ItemTemplateId == WiredReflexesTemplateId).IsEquipped);

        var character = await dal.GetCharacterAsync(characterId);
        Assert.AreEqual(1, character.Effects.Count,
            "Only the worn armor's while-equipped effect applies: " +
            string.Join(", ", character.Effects.Select(e => $"{e.Name}@{e.SourceItemId}")));
        var effect = character.Effects.Single();
        Assert.AreEqual("Subdermal Armor", effect.Name);
        Assert.AreEqual(ItemEffectTrigger.WhileEquipped, effect.ItemEffectTrigger);
        Assert.AreEqual(wornArmor.Id, effect.SourceItemId, "Effect is tied to the copied item");
        Assert.IsFalse(sourceItemIds.Contains(effect.SourceItemId!.Value), "Effect must not point at the source's item");

        // The business object sees the same thing the game uses
        var edit = await provider.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(characterId);
        Assert.AreEqual(1, edit.Effects.GetEffectsFromItem(wornArmor.Id).Count());
    }

    [TestMethod]
    public async Task NpcTemplateCreatorExecute_SourceWearsEffectItem_TemplateGetsEffectOnCopiedItem()
    {
        var provider = InitServices();
        var sourceId = await CreateNpcSourceWithEffectItemsAsync(provider);

        var creatorPortal = provider.GetRequiredService<IDataPortal<NpcTemplateCreator>>();
        var creator = creatorPortal.Create();
        creator.SourceCharacterId = sourceId;
        creator.TemplateName = "Samurai Template";
        creator = await creatorPortal.ExecuteAsync(creator);

        Assert.IsTrue(creator.Success, creator.ErrorMessage);
        await AssertEquippedItemEffectsAsync(provider, creator.CreatedTemplateId, sourceId);
    }

    [TestMethod]
    public async Task NpcSpawnerExecute_TemplateWearsEffectItem_NpcGetsEffectOnCopiedItem()
    {
        var provider = InitServices();
        var tableDal = provider.GetRequiredService<ITableDal>();
        var sourceId = await CreateNpcSourceWithEffectItemsAsync(provider);

        var creatorPortal = provider.GetRequiredService<IDataPortal<NpcTemplateCreator>>();
        var creator = creatorPortal.Create();
        creator.SourceCharacterId = sourceId;
        creator.TemplateName = "Samurai Template";
        creator = await creatorPortal.ExecuteAsync(creator);
        Assert.IsTrue(creator.Success, creator.ErrorMessage);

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
        spawner.Name = "Samurai 1";
        spawner = await spawnerPortal.ExecuteAsync(spawner);

        Assert.IsTrue(spawner.Success, spawner.ErrorMessage);
        await AssertEquippedItemEffectsAsync(provider, spawner.SpawnedCharacterId, creator.CreatedTemplateId);
    }

    #endregion
}
