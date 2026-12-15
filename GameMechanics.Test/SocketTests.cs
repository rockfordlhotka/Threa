using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Combat.Effects;
using GameMechanics.Items;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Sockets (design/POWERS.md "Sockets", "Built (stage 4)"): the Skillwire generalized. What fits, socketing and taking out
/// through <see cref="EquipmentService"/>, permanent sockets, and what a socketed item passes through its equipped host.
/// </summary>
[TestClass]
public class SocketTests : TestBase
{
    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddGameMechanics();
    }

    #region What fits

    private static ItemTemplate Host(params ItemSocketDefinition[] sockets) =>
        new() { Name = "Runeblade", ItemType = ItemType.Weapon, Sockets = [.. sockets] };

    private static ItemSocketDefinition Group(int count, params string[] kinds) => new() { Count = count, Kinds = [.. kinds] };

    [TestMethod]
    [DataRow(new[] { "gem" }, true, DisplayName = "One gem: fits")]
    [DataRow(new[] { "gem", "gem", "rune" }, true, DisplayName = "Two gems and a rune: the gem-or-rune socket takes the rune")]
    [DataRow(new[] { "gem", "gem", "gem" }, true, DisplayName = "Three gems: one goes in the gem-or-rune socket")]
    [DataRow(new[] { "rune", "rune" }, false, DisplayName = "Two runes: one socket takes runes")]
    [DataRow(new[] { "chip" }, false, DisplayName = "A chip: not taken")]
    public void AllFit_MixedGroups(string[] kinds, bool fits)
    {
        var host = Host(Group(2, SocketKinds.Gem), Group(1, SocketKinds.Gem, SocketKinds.Rune));
        Assert.AreEqual(fits, ItemSockets.AllFit(host, kinds));
    }

    [TestMethod]
    public void AllFit_SpecificGroupUsedFirst()
    {
        // A rune then a gem: the gem must not take the gem-or-rune socket the rune needs
        var host = Host(Group(1, SocketKinds.Gem, SocketKinds.Rune), Group(1, SocketKinds.Gem));
        Assert.IsTrue(ItemSockets.AllFit(host, [SocketKinds.Gem, SocketKinds.Rune]));
    }

    [TestMethod]
    public void KindOf_SkillChip_IsAChipWithoutSayingSo()
    {
        Assert.AreEqual(SocketKinds.Chip, ItemSockets.KindOf(new ItemTemplate { ItemType = ItemType.SkillChip }));
        Assert.AreEqual(SocketKinds.Gem, ItemSockets.KindOf(new ItemTemplate { SocketKind = " Gem " }));
        Assert.IsNull(ItemSockets.KindOf(new ItemTemplate { ItemType = ItemType.Weapon }));
    }

    [TestMethod]
    public void MaxChipSlots_IsTheChipSocketGroup()
    {
        var skillwire = new ItemTemplate { MaxChipSlots = 3 };
        Assert.AreEqual(1, skillwire.Sockets.Count);
        Assert.AreEqual(3, skillwire.Sockets[0].Count);
        CollectionAssert.AreEqual(new[] { SocketKinds.Chip }, skillwire.Sockets[0].Kinds);
        skillwire.MaxChipSlots = null;
        Assert.AreEqual(0, skillwire.Sockets.Count);
    }

    [TestMethod]
    public void SettingsRefusal_KindBothPermanentAndRemovable_Refused()
    {
        var refusal = ItemSockets.SettingsRefusal([Group(1, SocketKinds.Rune) , new ItemSocketDefinition { Count = 1, Kinds = [SocketKinds.Rune], Permanent = true }]);
        StringAssert.Contains(refusal, "rune");
        Assert.IsNull(ItemSockets.SettingsRefusal([Group(1, SocketKinds.Gem), new ItemSocketDefinition { Count = 1, Kinds = [SocketKinds.Rune], Permanent = true }]));
        Assert.IsNotNull(ItemSockets.SettingsRefusal([Group(0, SocketKinds.Gem)]));
        Assert.IsNotNull(ItemSockets.SettingsRefusal([Group(1)]));
    }

    [TestMethod]
    public void InUse_SocketedInEquippedHost_Counts()
    {
        var hostTemplate = Host(Group(2, SocketKinds.Gem));
        var gemTemplate = new ItemTemplate { Name = "Ruby", SocketKind = SocketKinds.Gem };
        var sword = new CharacterItem { Id = Guid.NewGuid(), IsEquipped = true, Template = hostTemplate };
        var bag = new CharacterItem { Id = Guid.NewGuid(), Template = new ItemTemplate { Name = "Bag", IsContainer = true } };
        var inSword = new CharacterItem { Id = Guid.NewGuid(), ContainerItemId = sword.Id, Template = gemTemplate };
        var inBag = new CharacterItem { Id = Guid.NewGuid(), ContainerItemId = bag.Id, Template = gemTemplate };
        var items = new[] { sword, bag, inSword, inBag };

        var inUse = ItemSockets.InUse(items).Select(i => i.Id).ToList();

        CollectionAssert.AreEquivalent(new[] { sword.Id, inSword.Id }, inUse);
        Assert.AreSame(sword, ItemSockets.Wielded(inSword, items));
        Assert.IsFalse(ItemSockets.IsInUse(inBag, items));
        sword.IsEquipped = false;
        Assert.IsFalse(ItemSockets.IsInUse(inSword, items), "Its host put away, it isn't in use");
    }

    #endregion

    #region Socketing and taking out

    private sealed record Gear(EquipmentService Service, ICharacterItemDal Items, int CharacterId,
        ItemTemplate Sword, ItemTemplate Dagger, ItemTemplate Ruby, ItemTemplate Rune, ItemTemplate Shield);

    private async Task<Gear> SetupAsync()
    {
        var provider = InitServices();
        var templates = provider.GetRequiredService<IItemTemplateDal>();
        Task<ItemTemplate> Template(ItemTemplate t) { t.IsActive = true; return templates.SaveTemplateAsync(t); }

        var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.Name = "Vex";
        character = await character.SaveAsync();
        var characterDal = provider.GetRequiredService<ICharacterDal>();
        var dto = await characterDal.GetCharacterAsync(character.Id);
        dto.ActionPointMax = 10;
        dto.ActionPointAvailable = 6;
        dto.FatValue = 10;
        await characterDal.SaveCharacterAsync(dto);

        return new Gear(provider.GetRequiredService<EquipmentService>(), provider.GetRequiredService<ICharacterItemDal>(),
            character.Id,
            await Template(new ItemTemplate
            {
                Name = "Runeblade", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand,
                Sockets = [Group(1, SocketKinds.Gem), new ItemSocketDefinition { Count = 1, Kinds = [SocketKinds.Rune], Permanent = true }]
            }),
            await Template(new ItemTemplate { Name = "Dagger", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand }),
            await Template(new ItemTemplate
            {
                Name = "Ruby", ItemType = ItemType.Miscellaneous, SocketKind = SocketKinds.Gem,
                AttributeModifiers = [new ItemAttributeModifier { AttributeName = "STR", ModifierType = BonusType.FlatBonus, ModifierValue = 2 }],
                Effects =
                [
                    new ItemEffectDefinition { Name = "Ruby Glow", EffectType = EffectType.Buff, Trigger = ItemEffectTrigger.WhileEquipped, IsActive = true },
                    new ItemEffectDefinition { Name = "Searing", Trigger = ItemEffectTrigger.OnAttackWith, IsActive = true, DurationRounds = 2 }
                ]
            }),
            await Template(new ItemTemplate { Name = "Fire rune", ItemType = ItemType.Miscellaneous, SocketKind = SocketKinds.Rune }),
            await Template(new ItemTemplate { Name = "Buckler", ItemType = ItemType.Shield, EquipmentSlot = EquipmentSlot.OffHand }));
    }

    private static async Task<CharacterItem> GiveAsync(Gear g, ItemTemplate template, EquipmentSlot? equippedIn = null)
    {
        var item = await g.Items.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = g.CharacterId, StackSize = 1
        });
        if (equippedIn is { } slot)
            await g.Items.EquipItemAsync(item.Id, [slot]);
        return item;
    }

    private Task<CharacterEdit> FetchAsync(Gear g) =>
        Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(g.CharacterId);

    [TestMethod]
    public async Task Socket_GemInEquippedSword_WorksAsEquipped()
    {
        var g = await SetupAsync();
        var sword = await GiveAsync(g, g.Sword, EquipmentSlot.MainHand);
        var ruby = await GiveAsync(g, g.Ruby);
        int strBefore = (await FetchAsync(g)).GetEffectiveAttribute("STR");

        var outcome = await g.Service.SocketAsync(g.CharacterId, ruby.Id, sword.Id, inCombat: false);

        StringAssert.Contains(outcome.Message, "Vex sets Ruby in Runeblade");
        Assert.IsFalse(outcome.WasAction, "Free out of combat");
        Assert.AreEqual(sword.Id, (await g.Items.GetItemAsync(ruby.Id)).ContainerItemId);
        var c = await FetchAsync(g);
        Assert.IsTrue(c.Effects.Any(e => e.SourceItemId == ruby.Id && e.Name == "Ruby Glow"), "Its while-equipped effect is on");
        Assert.AreEqual(strBefore + 2, c.GetEffectiveAttribute("STR"), "Its bonus counts");
        Assert.IsTrue(c.GetEquippedItems()!.Any(e => e.Item.Id == ruby.Id));
    }

    [TestMethod]
    public async Task HostUnequippedAndEquipped_SocketedEffectsFollow()
    {
        var g = await SetupAsync();
        var sword = await GiveAsync(g, g.Sword, EquipmentSlot.MainHand);
        var ruby = await GiveAsync(g, g.Ruby);
        await g.Service.SocketAsync(g.CharacterId, ruby.Id, sword.Id, inCombat: false);

        await g.Service.UnequipAsync(g.CharacterId, sword.Id, inCombat: false);
        var c = await FetchAsync(g);
        Assert.IsFalse(c.Effects.Any(e => e.SourceItemId == ruby.Id), "The sword put away, the gem's effect ends");
        Assert.IsFalse(c.GetEquippedItems()!.Any(e => e.Item.Id == ruby.Id));

        await g.Service.EquipAsync(g.CharacterId, sword.Id, null, inCombat: false);
        Assert.IsTrue((await FetchAsync(g)).Effects.Any(e => e.SourceItemId == ruby.Id), "Drawn again, it's back");
    }

    [TestMethod]
    public async Task SwapHost_DaggerReplacesSword_GemEffectEnds()
    {
        var g = await SetupAsync();
        var sword = await GiveAsync(g, g.Sword, EquipmentSlot.MainHand);
        var dagger = await GiveAsync(g, g.Dagger);
        var ruby = await GiveAsync(g, g.Ruby);
        await g.Service.SocketAsync(g.CharacterId, ruby.Id, sword.Id, inCombat: false);

        await g.Service.EquipAsync(g.CharacterId, dagger.Id, EquipmentSlot.MainHand, inCombat: false);

        Assert.IsFalse((await FetchAsync(g)).Effects.Any(e => e.SourceItemId == ruby.Id));
    }

    [TestMethod]
    public async Task Socket_InCombat_IsAnAction_TakeOutToo()
    {
        var g = await SetupAsync();
        var sword = await GiveAsync(g, g.Sword, EquipmentSlot.MainHand);
        var ruby = await GiveAsync(g, g.Ruby);

        var set = await g.Service.SocketAsync(g.CharacterId, ruby.Id, null, inCombat: true);
        Assert.IsTrue(set.WasAction);
        Assert.AreEqual(5, (await FetchAsync(g)).ActionPoints.Available);

        var taken = await g.Service.UnsocketAsync(g.CharacterId, ruby.Id, inCombat: true);
        StringAssert.Contains(taken.Message, "takes Ruby out of Runeblade");
        Assert.IsNull((await g.Items.GetItemAsync(ruby.Id)).ContainerItemId);
        var c = await FetchAsync(g);
        Assert.AreEqual(4, c.ActionPoints.Available);
        Assert.IsFalse(c.Effects.Any(e => e.SourceItemId == ruby.Id), "Out of the socket, its effect ends");
    }

    [TestMethod]
    public async Task Socket_SocketFull_Refused()
    {
        var g = await SetupAsync();
        var sword = await GiveAsync(g, g.Sword);
        var first = await GiveAsync(g, g.Ruby);
        var second = await GiveAsync(g, g.Ruby);
        await g.Service.SocketAsync(g.CharacterId, first.Id, sword.Id, inCombat: false);

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => g.Service.SocketAsync(g.CharacterId, second.Id, sword.Id, inCombat: false));
        StringAssert.Contains(ex.Message, "no free socket");
    }

    [TestMethod]
    public async Task Socket_KindNotTaken_Refused()
    {
        var g = await SetupAsync();
        var shield = await GiveAsync(g, g.Shield);
        var ruby = await GiveAsync(g, g.Ruby);

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => g.Service.SocketAsync(g.CharacterId, ruby.Id, shield.Id, inCombat: false));
        StringAssert.Contains(ex.Message, "no sockets");
    }

    [TestMethod]
    public async Task PermanentSocket_RuneCantBeTakenOutOrDropped()
    {
        var g = await SetupAsync();
        var sword = await GiveAsync(g, g.Sword);
        var rune = await GiveAsync(g, g.Rune);
        await g.Service.SocketAsync(g.CharacterId, rune.Id, sword.Id, inCombat: false);

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => g.Service.UnsocketAsync(g.CharacterId, rune.Id, inCombat: false));
        StringAssert.Contains(ex.Message, "for good");

        var items = Services!.GetRequiredService<ItemManagementService>();
        var character = await FetchAsync(g);
        Assert.IsFalse((await items.MoveToContainerAsync(character, rune.Id, null)).Success);
        Assert.IsFalse((await items.RemoveItemFromInventoryAsync(character, rune.Id)).Success);
        Assert.AreEqual(sword.Id, (await g.Items.GetItemAsync(rune.Id)).ContainerItemId);
    }

    [TestMethod]
    public async Task DropHost_WhatsSocketedGoesWithIt_EffectsEnd()
    {
        var g = await SetupAsync();
        var sword = await GiveAsync(g, g.Sword, EquipmentSlot.MainHand);
        var ruby = await GiveAsync(g, g.Ruby);
        var rune = await GiveAsync(g, g.Rune);
        await g.Service.SocketAsync(g.CharacterId, ruby.Id, sword.Id, inCombat: false);
        await g.Service.SocketAsync(g.CharacterId, rune.Id, sword.Id, inCombat: false);
        var items = Services!.GetRequiredService<ItemManagementService>();
        var character = await FetchAsync(g);

        Assert.IsTrue((await items.RemoveItemFromInventoryAsync(character, sword.Id)).Success);
        character = await character.SaveAsync();

        var left = await g.Items.GetCharacterItemsAsync(g.CharacterId);
        Assert.AreEqual(0, left.Count, "The gem and the rune went with the sword");
        Assert.IsFalse((await FetchAsync(g)).Effects.Any(e => e.SourceItemId == ruby.Id));
    }

    [TestMethod]
    public async Task TransferHost_WhatsSocketedGoesWithIt()
    {
        var g = await SetupAsync();
        var sword = await GiveAsync(g, g.Sword, EquipmentSlot.MainHand);
        var rune = await GiveAsync(g, g.Rune);
        await g.Service.SocketAsync(g.CharacterId, rune.Id, sword.Id, inCombat: false);
        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var other = portal.Create(42);
        other.Name = "Bren";
        other = await other.SaveAsync();
        var items = Services!.GetRequiredService<ItemManagementService>();

        Assert.IsTrue((await items.TransferItemAsync(await FetchAsync(g), other, sword.Id)).Success);

        var moved = await g.Items.GetItemAsync(rune.Id);
        Assert.AreEqual(other.Id, moved.OwnerCharacterId);
        Assert.AreEqual(sword.Id, moved.ContainerItemId, "Still set in the sword");
    }

    [TestMethod]
    public async Task CursedGemInEquippedSword_HoldsTheSwordAndItself()
    {
        var g = await SetupAsync();
        var templates = Services!.GetRequiredService<IItemTemplateDal>();
        var cursed = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Bloodstone", ItemType = ItemType.Miscellaneous, SocketKind = SocketKinds.Gem, IsActive = true,
            Effects = [new ItemEffectDefinition { Name = "Bloodthirst", EffectType = EffectType.Debuff, Trigger = ItemEffectTrigger.WhileEquipped, IsCursed = true, IsActive = true }]
        });
        var sword = await GiveAsync(g, g.Sword, EquipmentSlot.MainHand);
        var stone = await GiveAsync(g, cursed);
        await g.Service.SocketAsync(g.CharacterId, stone.Id, sword.Id, inCombat: false);
        var items = Services!.GetRequiredService<ItemManagementService>();
        var character = await FetchAsync(g);

        Assert.IsFalse((await items.UnequipItemAsync(character, sword.Id)).Success, "The sword can't be put away");
        Assert.IsFalse((await items.RemoveItemFromInventoryAsync(character, sword.Id)).Success, "Nor dropped");
        Assert.IsFalse((await items.RemoveItemFromInventoryAsync(character, stone.Id)).Success, "Nor the stone itself");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => g.Service.UnsocketAsync(g.CharacterId, stone.Id, inCombat: false));
    }

    #endregion

    #region Through the host

    [TestMethod]
    public async Task CarriedGrants_GemInSword_GoesWithTheSwordOnly()
    {
        var g = await SetupAsync();
        var sword = await GiveAsync(g, g.Sword, EquipmentSlot.MainHand);
        var ruby = await GiveAsync(g, g.Ruby);
        await g.Service.SocketAsync(g.CharacterId, ruby.Id, sword.Id, inCombat: false);
        var c = await FetchAsync(g);
        var inventory = await Services!.GetRequiredService<IDataPortal<CharacterInventory>>().FetchAsync(g.CharacterId);

        var grants = AttackEffectService.CarriedGrants(c, inventory.InUse);

        var searing = grants.Single(gr => gr.Grant.EffectName == "Searing");
        Assert.AreEqual(sword.Id, searing.SourceItemId);
        Assert.IsTrue(searing.FromSocket);
        Assert.IsFalse(searing.OnWeaponTemplate, "Not on the sword's template: the attack carries it");
        Assert.IsTrue(searing.GoesWith(sword.Id, g.Sword.Id));
        Assert.IsFalse(searing.GoesWith(Guid.NewGuid(), g.Dagger.Id), "Not with an attack made with another weapon");
    }

    [TestMethod]
    public async Task Skillwire_ChipsGrantSkills_AsBefore()
    {
        var provider = InitServices();
        var templates = provider.GetRequiredService<IItemTemplateDal>();
        var itemDal = provider.GetRequiredService<ICharacterItemDal>();
        var skillwire = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Skillwire", ItemType = ItemType.Implant, EquipmentSlot = EquipmentSlot.ImplantNeural, IsActive = true, MaxChipSlots = 2
        });
        var chip = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Pilot chip", ItemType = ItemType.SkillChip, IsActive = true,
            SkillBonuses = [new ItemSkillBonus { SkillName = "Pilot", BonusType = BonusType.GrantSkill, BonusValue = 3 }]
        });
        var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.Name = "Ada";
        character = await character.SaveAsync();
        var wire = await itemDal.AddItemAsync(new CharacterItem { Id = Guid.NewGuid(), ItemTemplateId = skillwire.Id, OwnerCharacterId = character.Id });
        await itemDal.EquipItemAsync(wire.Id, [EquipmentSlot.ImplantNeural]);
        var pilot = await itemDal.AddItemAsync(new CharacterItem { Id = Guid.NewGuid(), ItemTemplateId = chip.Id, OwnerCharacterId = character.Id });

        await provider.GetRequiredService<EquipmentService>().SocketAsync(character.Id, pilot.Id, null, inCombat: false);

        var c = await provider.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(character.Id);
        Assert.AreEqual(3, c.GetChipGrantedSkills().Single(s => s.SkillName == "Pilot").SkillLevel);
    }

    #endregion
}
