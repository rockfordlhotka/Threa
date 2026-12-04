using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Items;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Changing equipment (EQUIPMENT_SYSTEM.md "Changing Equipment in Combat"), as the Play page's
/// inventory and an NPC agent's equip and unequip do it through <see cref="EquipmentService"/>:
/// free out of combat; in combat what's in hand, jewelry and skill chips are actions, other worn
/// gear can't be changed.
/// </summary>
[TestClass]
public class EquipmentServiceTests : TestBase
{
    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddGameMechanics();
    }

    private sealed record Gear(EquipmentService Service, ICharacterItemDal Items, int CharacterId,
        ItemTemplate Sword, ItemTemplate Dagger, ItemTemplate Shield, ItemTemplate Breastplate, ItemTemplate Ring,
        ItemTemplate Skillwire, ItemTemplate Chip, ItemTemplate Backpack);

    /// <summary>A saved character with 6 AP and 10 FAT, and the templates the tests hand it.</summary>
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
            await Template(new ItemTemplate { Name = "Sword", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand }),
            await Template(new ItemTemplate { Name = "Dagger", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand }),
            await Template(new ItemTemplate { Name = "Buckler", ItemType = ItemType.Shield, EquipmentSlot = EquipmentSlot.OffHand }),
            await Template(new ItemTemplate { Name = "Breastplate", ItemType = ItemType.Armor, EquipmentSlot = EquipmentSlot.Chest }),
            await Template(new ItemTemplate { Name = "Signet", ItemType = ItemType.Jewelry, EquipmentSlot = EquipmentSlot.FingerLeft1 }),
            await Template(new ItemTemplate
            {
                Name = "Skillwire", ItemType = ItemType.Implant, EquipmentSlot = EquipmentSlot.ImplantNeural,
                IsContainer = true, MaxChipSlots = 1
            }),
            await Template(new ItemTemplate { Name = "Pilot chip", ItemType = ItemType.SkillChip }),
            await Template(new ItemTemplate { Name = "Backpack", ItemType = ItemType.Container, IsContainer = true }));
    }

    private static async Task<CharacterItem> GiveAsync(Gear g, ItemTemplate template, EquipmentSlot? equippedIn = null,
        Guid? container = null)
    {
        var item = await g.Items.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = g.CharacterId, StackSize = 1,
            ContainerItemId = container
        });
        if (equippedIn is { } slot)
            await g.Items.EquipItemAsync(item.Id, [slot]);
        return item;
    }

    private Task<CharacterEdit> FetchAsync(Gear g) =>
        Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(g.CharacterId);

    [TestMethod]
    public async Task Equip_OutOfCombat_IsFree()
    {
        var g = await SetupAsync();
        var breastplate = await GiveAsync(g, g.Breastplate);

        var outcome = await g.Service.EquipAsync(g.CharacterId, breastplate.Id, null, inCombat: false);

        Assert.IsFalse(outcome.WasAction);
        Assert.IsTrue((await g.Items.GetItemAsync(breastplate.Id)).IsEquipped);
        var c = await FetchAsync(g);
        Assert.AreEqual(6, c.ActionPoints.Available);
        Assert.AreEqual(0, c.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    [DataRow(ActionCostType.OneAPOneFat, 5, 9, DisplayName = "1 AP + 1 FAT")]
    [DataRow(ActionCostType.TwoAP, 4, 10, DisplayName = "2 AP")]
    public async Task Equip_WeaponInCombat_IsAnAction(ActionCostType costType, int ap, int fat)
    {
        var g = await SetupAsync();
        var sword = await GiveAsync(g, g.Sword);

        var outcome = await g.Service.EquipAsync(g.CharacterId, sword.Id, null, inCombat: true, costType);

        Assert.IsTrue(outcome.WasAction);
        StringAssert.Contains(outcome.Message, "Vex equips Sword");
        Assert.AreEqual(EquipmentSlot.MainHand, (await g.Items.GetItemAsync(sword.Id)).EquippedSlot);
        var c = await FetchAsync(g);
        Assert.AreEqual(ap, c.ActionPoints.Available);
        Assert.AreEqual(fat, c.Fatigue.Value);
        Assert.AreEqual(1, c.ActionPoints.ActionsTakenThisRound, "Counts as an action");
    }

    [TestMethod]
    public async Task Equip_SwapInHandInCombat_OneActionStowsTheOld()
    {
        var g = await SetupAsync();
        var sword = await GiveAsync(g, g.Sword, EquipmentSlot.MainHand);
        var dagger = await GiveAsync(g, g.Dagger);

        await g.Service.EquipAsync(g.CharacterId, dagger.Id, EquipmentSlot.MainHand, inCombat: true);

        Assert.IsTrue((await g.Items.GetItemAsync(dagger.Id)).IsEquipped);
        Assert.IsFalse((await g.Items.GetItemAsync(sword.Id)).IsEquipped);
        Assert.AreEqual(5, (await FetchAsync(g)).ActionPoints.Available, "One action for the swap");
    }

    [TestMethod]
    public async Task Equip_OneHandedWeaponInOffHand_GoesInTheOffHand()
    {
        var g = await SetupAsync();
        var dagger = await GiveAsync(g, g.Dagger);

        await g.Service.EquipAsync(g.CharacterId, dagger.Id, EquipmentSlot.OffHand, inCombat: false);

        Assert.AreEqual(EquipmentSlot.OffHand, (await g.Items.GetItemAsync(dagger.Id)).EquippedSlot);
    }

    [TestMethod]
    public async Task Equip_ArmorInCombat_RefusedAndNothingChanges()
    {
        var g = await SetupAsync();
        var breastplate = await GiveAsync(g, g.Breastplate);

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => g.Service.EquipAsync(g.CharacterId, breastplate.Id, null, inCombat: true));

        StringAssert.Contains(ex.Message, "during combat");
        Assert.IsFalse((await g.Items.GetItemAsync(breastplate.Id)).IsEquipped);
        Assert.AreEqual(6, (await FetchAsync(g)).ActionPoints.Available);
    }

    [TestMethod]
    public async Task Equip_JewelryDisplacingArmorInCombat_Refused()
    {
        var g = await SetupAsync();
        var templates = Services!.GetRequiredService<IItemTemplateDal>();
        var gorget = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Gorget", ItemType = ItemType.Armor, EquipmentSlot = EquipmentSlot.Neck, IsActive = true
        });
        var amulet = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Amulet", ItemType = ItemType.Jewelry, EquipmentSlot = EquipmentSlot.Neck, IsActive = true
        });
        var worn = await GiveAsync(g, gorget, EquipmentSlot.Neck);
        var put = await GiveAsync(g, amulet);

        // Putting on jewelry is an action, but it would take the armor off mid-combat
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => g.Service.EquipAsync(g.CharacterId, put.Id, null, inCombat: true));

        StringAssert.Contains(ex.Message, "take off Gorget");
        Assert.IsFalse((await g.Items.GetItemAsync(put.Id)).IsEquipped);
        Assert.IsTrue((await g.Items.GetItemAsync(worn.Id)).IsEquipped);
    }

    [TestMethod]
    public async Task Unequip_RingInCombat_IsAnAction_ArmorIsRefused()
    {
        var g = await SetupAsync();
        var ring = await GiveAsync(g, g.Ring, EquipmentSlot.FingerLeft1);
        var breastplate = await GiveAsync(g, g.Breastplate, EquipmentSlot.Chest);

        var outcome = await g.Service.UnequipAsync(g.CharacterId, ring.Id, inCombat: true);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => g.Service.UnequipAsync(g.CharacterId, breastplate.Id, inCombat: true));

        Assert.IsTrue(outcome.WasAction);
        Assert.IsFalse((await g.Items.GetItemAsync(ring.Id)).IsEquipped);
        Assert.IsTrue((await g.Items.GetItemAsync(breastplate.Id)).IsEquipped);
        Assert.AreEqual(5, (await FetchAsync(g)).ActionPoints.Available);
    }

    [TestMethod]
    public async Task Equip_InCombatWithoutTheAP_Refused()
    {
        var g = await SetupAsync();
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await characterDal.GetCharacterAsync(g.CharacterId);
        dto.ActionPointAvailable = 0;
        await characterDal.SaveCharacterAsync(dto);
        var sword = await GiveAsync(g, g.Sword);

        var refusal = await g.Service.RefusalAsync(await FetchAsync(g),
            new EquipmentRequest(EquipmentChangeKind.Equip, sword.Id), inCombat: true);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => g.Service.EquipAsync(g.CharacterId, sword.Id, null, inCombat: true));

        StringAssert.Contains(refusal, "doesn't have the AP and FAT");
        Assert.IsFalse((await g.Items.GetItemAsync(sword.Id)).IsEquipped);
        Assert.IsNull(await g.Service.RefusalAsync(await FetchAsync(g),
            new EquipmentRequest(EquipmentChangeKind.Equip, sword.Id), inCombat: false), "Free out of combat");
    }

    [TestMethod]
    public async Task Equip_InCombat_EndsConcentration()
    {
        var g = await SetupAsync();
        var c = await FetchAsync(g);
        c.Effects.AddEffect(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Concentrating: Spell", null, (int?)null,
            ConcentrationBehavior.CreatePreUseSkillState("spell", "Spell", 3)));
        c = await c.SaveAsync();
        var sword = await GiveAsync(g, g.Sword);

        var outcome = await g.Service.EquipAsync(g.CharacterId, sword.Id, null, inCombat: true);

        Assert.IsNotNull(outcome.ConcentrationNote);
        Assert.IsNull((await FetchAsync(g)).GetConcentrationEffect());
    }

    [TestMethod]
    public async Task Equip_DisplacingACursedItem_RefusedAndNothingChanges()
    {
        var g = await SetupAsync();
        var sword = await GiveAsync(g, g.Sword, EquipmentSlot.MainHand);
        var c = await FetchAsync(g);
        c.Effects.AddEffect(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            new ItemEffectDefinition
            {
                EffectType = EffectType.ItemEffect, Name = "Dark Binding", Trigger = ItemEffectTrigger.WhileEquipped, IsCursed = true
            }, sword.Id));
        c = await c.SaveAsync();
        var dagger = await GiveAsync(g, g.Dagger);

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => g.Service.EquipAsync(g.CharacterId, dagger.Id, EquipmentSlot.MainHand, inCombat: false));

        StringAssert.Contains(ex.Message, "Dark Binding");
        Assert.IsTrue((await g.Items.GetItemAsync(sword.Id)).IsEquipped);
        Assert.IsFalse((await g.Items.GetItemAsync(dagger.Id)).IsEquipped);
    }

    [TestMethod]
    public async Task Equip_Swap_EndsTheDisplacedItemsEquipEffects()
    {
        var g = await SetupAsync();
        var sword = await GiveAsync(g, g.Sword, EquipmentSlot.MainHand);
        var c = await FetchAsync(g);
        c.Effects.AddEffect(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            new ItemEffectDefinition
            {
                EffectType = EffectType.ItemEffect, Name = "Keen Edge", Trigger = ItemEffectTrigger.WhileEquipped
            }, sword.Id));
        c = await c.SaveAsync();
        var dagger = await GiveAsync(g, g.Dagger);

        await g.Service.EquipAsync(g.CharacterId, dagger.Id, EquipmentSlot.MainHand, inCombat: false);

        Assert.IsFalse((await FetchAsync(g)).Effects.Any(e => e.SourceItemId == sword.Id),
            "The sword's equip effect ended with the swap");
    }

    [TestMethod]
    public async Task Equip_ItemInAContainer_TakenOutAndEquipped()
    {
        var g = await SetupAsync();
        var backpack = await GiveAsync(g, g.Backpack);
        var sword = await GiveAsync(g, g.Sword, container: backpack.Id);

        await g.Service.EquipAsync(g.CharacterId, sword.Id, null, inCombat: false);

        var stored = await g.Items.GetItemAsync(sword.Id);
        Assert.IsTrue(stored.IsEquipped);
        Assert.IsNull(stored.ContainerItemId);
    }

    [TestMethod]
    public async Task LoadChip_InCombat_IsAnAction_UnloadOutOfCombatIsFree()
    {
        var g = await SetupAsync();
        var skillwire = await GiveAsync(g, g.Skillwire, EquipmentSlot.ImplantNeural);
        var chip = await GiveAsync(g, g.Chip);

        var load = await g.Service.LoadChipAsync(g.CharacterId, chip.Id, null, inCombat: true);
        Assert.IsTrue(load.WasAction);
        Assert.AreEqual(skillwire.Id, (await g.Items.GetItemAsync(chip.Id)).ContainerItemId);
        Assert.AreEqual(5, (await FetchAsync(g)).ActionPoints.Available);

        var unload = await g.Service.UnloadChipAsync(g.CharacterId, chip.Id, inCombat: false);
        Assert.IsFalse(unload.WasAction);
        Assert.IsNull((await g.Items.GetItemAsync(chip.Id)).ContainerItemId);
        Assert.AreEqual(5, (await FetchAsync(g)).ActionPoints.Available);
    }

    [TestMethod]
    public async Task LoadChip_FullSkillwire_Refused()
    {
        var g = await SetupAsync();
        var skillwire = await GiveAsync(g, g.Skillwire, EquipmentSlot.ImplantNeural);
        await GiveAsync(g, g.Chip, container: skillwire.Id);
        var second = await GiveAsync(g, g.Chip);

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => g.Service.LoadChipAsync(g.CharacterId, second.Id, null, inCombat: true));

        StringAssert.Contains(ex.Message, "full");
        Assert.AreEqual(6, (await FetchAsync(g)).ActionPoints.Available, "Not paid");
    }

    [TestMethod]
    public async Task UnloadChip_ContainerGone_RefusedNotThrown()
    {
        var g = await SetupAsync();
        var chip = await GiveAsync(g, g.Chip, container: Guid.NewGuid());

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => g.Service.UnloadChipAsync(g.CharacterId, chip.Id, inCombat: false));

        StringAssert.Contains(ex.Message, "isn't in a Skillwire");
    }

    [TestMethod]
    public async Task Equip_ImplantInCombat_Refused_OutOfCombatAllowed()
    {
        var g = await SetupAsync();
        var skillwire = await GiveAsync(g, g.Skillwire);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => g.Service.EquipAsync(g.CharacterId, skillwire.Id, null, inCombat: true));
        await g.Service.EquipAsync(g.CharacterId, skillwire.Id, null, inCombat: false);

        Assert.AreEqual(EquipmentSlot.ImplantNeural, (await g.Items.GetItemAsync(skillwire.Id)).EquippedSlot);
    }
}
