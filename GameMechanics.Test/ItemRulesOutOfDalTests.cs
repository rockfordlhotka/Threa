using System;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Items;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// The equip and container rules live in <see cref="ItemManagementService"/>; the item DAL only
/// stores what it's told.
/// </summary>
[TestClass]
public class ItemRulesOutOfDalTests : TestBase
{
    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddGameMechanics();
    }

    private async Task<(ItemManagementService Service, ICharacterItemDal Items, CharacterEdit Character)> SetupAsync()
    {
        var provider = InitServices();
        var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.Name = "Vex";
        character = await character.SaveAsync();
        return (provider.GetRequiredService<ItemManagementService>(), provider.GetRequiredService<ICharacterItemDal>(), character);
    }

    private async Task<CharacterItem> GiveAsync(ICharacterItemDal items, int ownerId, ItemTemplate template)
    {
        template.IsActive = true;
        template = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(template);
        return await items.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = ownerId, StackSize = 1
        });
    }

    [TestMethod]
    public async Task MoveToContainerAsync_TargetIsNotAContainer_Refused()
    {
        var (service, items, c) = await SetupAsync();
        var sword = await GiveAsync(items, c.Id, new ItemTemplate { Name = "Sword", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand });
        var ring = await GiveAsync(items, c.Id, new ItemTemplate { Name = "Ring", ItemType = ItemType.Jewelry, EquipmentSlot = EquipmentSlot.FingerLeft1 });

        var result = await service.MoveToContainerAsync(c, sword.Id, ring.Id);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.ErrorMessage, "isn't a container");
        Assert.IsNull((await items.GetItemAsync(sword.Id)).ContainerItemId);
    }

    [TestMethod]
    public async Task MoveToContainerAsync_RefusedMove_LeavesAnEquippedItemEquipped()
    {
        var (service, items, c) = await SetupAsync();
        var sword = await GiveAsync(items, c.Id, new ItemTemplate { Name = "Sword", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand });
        Assert.IsTrue((await service.EquipItemAsync(c, sword.Id)).Success);
        var magazine = await GiveAsync(items, c.Id, new ItemTemplate { Name = "Magazine", ItemType = ItemType.AmmoContainer, IsContainer = true });

        var result = await service.MoveToContainerAsync(c, sword.Id, magazine.Id);

        Assert.IsFalse(result.Success, "Ammo containers load through Reload");
        Assert.IsTrue((await items.GetItemAsync(sword.Id)).IsEquipped, "Checked before the unequip, which used to happen first");
    }

    [TestMethod]
    public async Task MoveToContainerAsync_EquippedItemIntoABackpack_UnequippedAndStored()
    {
        var (service, items, c) = await SetupAsync();
        var sword = await GiveAsync(items, c.Id, new ItemTemplate { Name = "Sword", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand });
        Assert.IsTrue((await service.EquipItemAsync(c, sword.Id)).Success);
        var backpack = await GiveAsync(items, c.Id, new ItemTemplate { Name = "Backpack", ItemType = ItemType.Container, IsContainer = true });

        var result = await service.MoveToContainerAsync(c, sword.Id, backpack.Id);

        Assert.IsTrue(result.Success, result.ErrorMessage);
        var stored = await items.GetItemAsync(sword.Id);
        Assert.IsFalse(stored.IsEquipped);
        Assert.AreEqual(backpack.Id, stored.ContainerItemId);
    }

    [TestMethod]
    public async Task MoveToContainerAsync_ContainerIntoSomethingItHolds_Refused()
    {
        var (service, items, c) = await SetupAsync();
        var backpack = await GiveAsync(items, c.Id, new ItemTemplate { Name = "Backpack", ItemType = ItemType.Container, IsContainer = true });
        var pouch = await GiveAsync(items, c.Id, new ItemTemplate { Name = "Pouch", ItemType = ItemType.Container, IsContainer = true });
        Assert.IsTrue((await service.MoveToContainerAsync(c, pouch.Id, backpack.Id)).Success);

        var intoItself = await service.MoveToContainerAsync(c, backpack.Id, backpack.Id);
        var intoItsPouch = await service.MoveToContainerAsync(c, backpack.Id, pouch.Id);

        Assert.IsFalse(intoItself.Success);
        Assert.IsFalse(intoItsPouch.Success);
        StringAssert.Contains(intoItsPouch.ErrorMessage, "inside itself or something it holds");
        Assert.IsNull((await items.GetItemAsync(backpack.Id)).ContainerItemId);
    }

    [TestMethod]
    public async Task DalEquipItemAsync_StoresOnlyThatItem()
    {
        var (_, items, c) = await SetupAsync();
        var sword = await GiveAsync(items, c.Id, new ItemTemplate { Name = "Sword", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand });
        var dagger = await GiveAsync(items, c.Id, new ItemTemplate { Name = "Dagger", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand });
        await items.EquipItemAsync(sword.Id, [EquipmentSlot.MainHand]);

        await items.EquipItemAsync(dagger.Id, [EquipmentSlot.MainHand]);

        // Taking the slot from the sword is ItemManagementService's job (with curses and effects)
        Assert.IsTrue((await items.GetItemAsync(sword.Id)).IsEquipped);
        Assert.IsTrue((await items.GetItemAsync(dagger.Id)).IsEquipped);
    }
}
