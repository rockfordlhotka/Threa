using System;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Items;
using GameMechanics.Player;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// ItemManagementService is the only way pages change items: it checks the caller may change the
/// character, that the item is that character's, and keeps owner/equip/container state for the
/// operations that apply curses and item effects.
/// </summary>
[TestClass]
public class ItemManagementAuthorizationTests : TestBase
{
    private const int Alice = 101, Bob = 102;
    private const int SwordTemplateId = 10; // seeded Longsword (MainHand)

    protected override void ConfigureAdditionalServices(IServiceCollection services) => services.AddGameMechanics();

    private ItemManagementService Service => Services!.GetRequiredService<ItemManagementService>();
    private ICharacterItemDal ItemDal => Services!.GetRequiredService<ICharacterItemDal>();

    private async Task<CharacterEdit> CharacterOfAsync(int playerId, string name)
    {
        var character = Services!.GetRequiredService<IDataPortal<CharacterEdit>>().Create(playerId);
        character.Name = name;
        return await character.SaveAsync();
    }

    private Task<CharacterItem> SwordForAsync(CharacterEdit owner, int stackSize = 1) =>
        ItemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = SwordTemplateId, OwnerCharacterId = owner.Id, StackSize = stackSize
        });

    [TestMethod]
    public async Task Player_SomeoneElsesCharacter_EveryItemChangeRefusedAndNothingChanges()
    {
        InitServices();
        var bobs = await CharacterOfAsync(Bob, "Bob's");
        var sword = await SwordForAsync(bobs, stackSize: 3);
        SignIn(Alice, Roles.Player);

        var refusals = new[]
        {
            await Service.AddItemToInventoryAsync(bobs, new CharacterItem { Id = Guid.NewGuid(), ItemTemplateId = SwordTemplateId, OwnerCharacterId = bobs.Id }),
            await Service.EquipItemAsync(bobs, sword.Id),
            await Service.RemoveItemFromInventoryAsync(bobs, sword.Id),
            await Service.MoveToContainerAsync(bobs, sword.Id, null),
            await Service.UpdateItemAsync(bobs.Id, new CharacterItem { Id = sword.Id, OwnerCharacterId = bobs.Id, StackSize = 99 }),
        };

        foreach (var result in refusals)
        {
            Assert.IsFalse(result.Success);
            Assert.AreEqual(ItemManagementService.NotAllowedMessage, result.ErrorMessage);
        }
        var stored = await ItemDal.GetItemAsync(sword.Id);
        Assert.AreEqual(3, stored.StackSize);
        Assert.IsFalse(stored.IsEquipped);
        Assert.AreEqual(1, (await ItemDal.GetCharacterItemsAsync(bobs.Id)).Count);
    }

    [TestMethod]
    public async Task Player_OwnCharacterWithSomeoneElsesItem_Refused()
    {
        InitServices();
        var alices = await CharacterOfAsync(Alice, "Alice's");
        var bobs = await CharacterOfAsync(Bob, "Bob's");
        var bobsSword = await SwordForAsync(bobs);
        SignIn(Alice, Roles.Player);

        var equip = await Service.EquipItemAsync(alices, bobsSword.Id);
        var update = await Service.UpdateItemAsync(alices.Id, new CharacterItem { Id = bobsSword.Id, OwnerCharacterId = alices.Id, StackSize = 5 });
        var add = await Service.AddItemToInventoryAsync(alices, new CharacterItem { Id = Guid.NewGuid(), ItemTemplateId = SwordTemplateId, OwnerCharacterId = bobs.Id });

        Assert.IsFalse(equip.Success);
        Assert.IsFalse(update.Success);
        Assert.IsFalse(add.Success);
        var stored = await ItemDal.GetItemAsync(bobsSword.Id);
        Assert.AreEqual(bobs.Id, stored.OwnerCharacterId);
        Assert.IsFalse(stored.IsEquipped);
        Assert.AreEqual(1, stored.StackSize);
    }

    [TestMethod]
    public async Task MoveToContainerAsync_SomeoneElsesContainer_RefusedBeforeUnequipping()
    {
        InitServices();
        var alices = await CharacterOfAsync(Alice, "Alice's");
        var bobs = await CharacterOfAsync(Bob, "Bob's");
        var sword = await SwordForAsync(alices);
        var bobsThing = await SwordForAsync(bobs);
        SignIn(Alice, Roles.Player);
        Assert.IsTrue((await Service.EquipItemAsync(alices, sword.Id)).Success);

        var result = await Service.MoveToContainerAsync(alices, sword.Id, bobsThing.Id);

        Assert.IsFalse(result.Success);
        var stored = await ItemDal.GetItemAsync(sword.Id);
        Assert.IsTrue(stored.IsEquipped, "Refused before anything changed");
        Assert.IsNull(stored.ContainerItemId);
    }

    [TestMethod]
    public async Task UpdateItemAsync_OwnItem_ChangesAmountsOnly()
    {
        InitServices();
        var alices = await CharacterOfAsync(Alice, "Alice's");
        var bobs = await CharacterOfAsync(Bob, "Bob's");
        var sword = await SwordForAsync(alices, stackSize: 2);
        SignIn(Alice, Roles.Player);

        var result = await Service.UpdateItemAsync(alices.Id, new CharacterItem
        {
            Id = sword.Id,
            OwnerCharacterId = bobs.Id,
            IsEquipped = true,
            EquippedSlots = [EquipmentSlot.MainHand],
            ContainerItemId = Guid.NewGuid(),
            StackSize = 4,
            CustomName = "Renamed",
            CurrentDurability = 1,
            CustomProperties = "{\"LoadedAmmo\":7}"
        });

        Assert.IsTrue(result.Success, result.ErrorMessage);
        var stored = await ItemDal.GetItemAsync(sword.Id);
        Assert.AreEqual(4, stored.StackSize);
        Assert.AreEqual("{\"LoadedAmmo\":7}", stored.CustomProperties);
        Assert.AreEqual(alices.Id, stored.OwnerCharacterId);
        Assert.IsFalse(stored.IsEquipped);
        Assert.IsNull(stored.ContainerItemId);
        Assert.IsNull(stored.CustomName, "A page's older copy can't rename it");
        Assert.AreEqual(sword.CurrentDurability, stored.CurrentDurability);
    }

    [TestMethod]
    public async Task UpdateItemAsync_StackUsedUp_DeletesUnlessEquipped()
    {
        InitServices();
        var alices = await CharacterOfAsync(Alice, "Alice's");
        var loose = await SwordForAsync(alices, stackSize: 2);
        var held = await SwordForAsync(alices);
        SignIn(Alice, Roles.Player);
        Assert.IsTrue((await Service.EquipItemAsync(alices, held.Id)).Success);

        var usedUp = await Service.UpdateItemAsync(alices.Id, new CharacterItem { Id = loose.Id, OwnerCharacterId = alices.Id, StackSize = 0 });
        var equipped = await Service.UpdateItemAsync(alices.Id, new CharacterItem { Id = held.Id, OwnerCharacterId = alices.Id, StackSize = 0 });

        Assert.IsTrue(usedUp.Success, usedUp.ErrorMessage);
        Assert.IsFalse(equipped.Success);
        var remaining = await ItemDal.GetCharacterItemsAsync(alices.Id);
        Assert.AreEqual(1, remaining.Count);
        Assert.AreEqual(held.Id, remaining[0].Id);
    }

    [TestMethod]
    public async Task GameMaster_AnyCharacter_ItemChangesAllowed()
    {
        InitServices();
        var bobs = await CharacterOfAsync(Bob, "Bob's");
        var sword = await SwordForAsync(bobs);
        SignIn(42 + 7, Roles.GameMaster);

        var update = await Service.UpdateItemAsync(bobs.Id, new CharacterItem { Id = sword.Id, OwnerCharacterId = bobs.Id, StackSize = 2 });
        var equip = await Service.EquipItemAsync(bobs, sword.Id);

        Assert.IsTrue(update.Success, update.ErrorMessage);
        Assert.IsTrue(equip.Success, equip.ErrorMessage);
    }
}
