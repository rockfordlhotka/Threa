using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Effects;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Items;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Activating items (ITEM_EFFECTS_SYSTEM.md "Activating Items"), as the Play page and an NPC agent
/// do through <see cref="ItemActivationService"/>: toggleable effects of any equipped item (a cost,
/// not an action) and using an item (an action that applies its On Use effects).
/// </summary>
[TestClass]
public class ItemActivationServiceTests : TestBase
{
    private const long GameTime = 1_000_000;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddGameMechanics();
    }

    private sealed record Kit(ItemActivationService Service, ICharacterItemDal Items, int CharacterId);

    /// <summary>A saved character with 6 AP and 10 FAT at game time <see cref="GameTime"/>.</summary>
    private async Task<Kit> SetupAsync()
    {
        var provider = InitServices();
        var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.Name = "Vex";
        character.CurrentGameTimeSeconds = GameTime;
        character = await character.SaveAsync();
        var characterDal = provider.GetRequiredService<ICharacterDal>();
        var dto = await characterDal.GetCharacterAsync(character.Id);
        dto.ActionPointMax = 10;
        dto.ActionPointAvailable = 6;
        dto.FatValue = 10;
        await characterDal.SaveCharacterAsync(dto);
        return new Kit(provider.GetRequiredService<ItemActivationService>(), provider.GetRequiredService<ICharacterItemDal>(), character.Id);
    }

    private static ItemEffectDefinition Toggle(string name, int apCost) => new()
    {
        Name = name, EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.WhileEquipped,
        IsToggleable = true, ToggleApCost = apCost, IsActive = true
    };

    private async Task<CharacterItem> GiveAsync(Kit k, ItemTemplate template, int stack = 1, EquipmentSlot? equippedIn = null)
    {
        template.IsActive = true;
        template = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(template);
        var item = await k.Items.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = k.CharacterId, StackSize = stack
        });
        if (equippedIn is { } slot)
            await k.Items.EquipItemAsync(item.Id, [slot]);
        return item;
    }

    private Task<CharacterEdit> FetchAsync(Kit k) =>
        Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(k.CharacterId);

    private Task<CharacterItem> RingAsync(Kit k, params ItemEffectDefinition[] effects) =>
        GiveAsync(k, new ItemTemplate
        {
            Name = "Ring of Shadows", ItemType = ItemType.Jewelry, EquipmentSlot = EquipmentSlot.FingerLeft1, Effects = [.. effects]
        }, equippedIn: EquipmentSlot.FingerLeft1);

    #region Toggles

    [TestMethod]
    public async Task Toggle_FreeEffectOnAnEquippedRing_OnAndOffAtNoCost()
    {
        var k = await SetupAsync();
        var ring = await RingAsync(k, Toggle("Shadowstep", 0));

        var on = await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Activate, ring.Id));
        var afterOn = await FetchAsync(k);
        var off = await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Deactivate, ring.Id));
        var afterOff = await FetchAsync(k);

        Assert.IsFalse(on.WasAction);
        StringAssert.Contains(on.Message, "Vex turns Shadowstep on (Ring of Shadows)");
        Assert.IsTrue(afterOn.Effects.Any(e => e.SourceItemId == ring.Id && e.Name == "Shadowstep"));
        Assert.IsFalse(afterOff.Effects.Any(e => e.SourceItemId == ring.Id));
        Assert.AreEqual(6, afterOff.ActionPoints.Available);
        StringAssert.Contains(off.Message, "off");
    }

    [TestMethod]
    public async Task Toggle_PaidEffect_PaysTheApButIsNotAnAction()
    {
        var k = await SetupAsync();
        var ring = await RingAsync(k, Toggle("Wired reflexes", 1));
        var c = await FetchAsync(k);
        c.Effects.AddEffect(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Concentrating: Spell", null, (int?)null,
            ConcentrationBehavior.CreatePreUseSkillState("spell", "Spell", 3)));
        c = await c.SaveAsync();

        await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Activate, ring.Id));

        c = await FetchAsync(k);
        Assert.AreEqual(5, c.ActionPoints.Available, "1 AP");
        Assert.AreEqual(10, c.Fatigue.Value);
        Assert.AreEqual(0, c.ActionPoints.ActionsTakenThisRound, "Not an action");
        Assert.IsNotNull(c.GetConcentrationEffect(), "Concentration goes on");
    }

    [TestMethod]
    public async Task Toggle_ItemNotEquipped_Refused()
    {
        var k = await SetupAsync();
        var visor = await GiveAsync(k, new ItemTemplate
        {
            Name = "Thermal visor", ItemType = ItemType.Clothing, EquipmentSlot = EquipmentSlot.Face, Effects = [Toggle("Thermal", 0)]
        });

        var refusal = await k.Service.RefusalAsync(await FetchAsync(k), new ActivationRequest(ActivationKind.Activate, visor.Id));

        StringAssert.Contains(refusal, "isn't equipped");
    }

    [TestMethod]
    public async Task Toggle_SeveralEffects_NeedsTheName()
    {
        var k = await SetupAsync();
        var ring = await RingAsync(k, Toggle("Shadowstep", 0), Toggle("Glow", 0));

        var unnamed = await k.Service.RefusalAsync(await FetchAsync(k), new ActivationRequest(ActivationKind.Activate, ring.Id));
        await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Activate, ring.Id, "glow"));

        StringAssert.Contains(unnamed, "Name the effect");
        var c = await FetchAsync(k);
        Assert.IsTrue(c.Effects.Any(e => e.Name == "Glow"));
        Assert.IsFalse(c.Effects.Any(e => e.Name == "Shadowstep"));
    }

    [TestMethod]
    public async Task Toggle_WithoutTheAp_Refused()
    {
        var k = await SetupAsync();
        var ring = await RingAsync(k, Toggle("Overdrive", 7));

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Activate, ring.Id)));

        StringAssert.Contains(ex.Message, "7 AP");
        Assert.IsFalse((await FetchAsync(k)).Effects.Any(e => e.SourceItemId == ring.Id));
    }

    [TestMethod]
    public async Task Toggle_AlreadyOn_Refused()
    {
        var k = await SetupAsync();
        var ring = await RingAsync(k, Toggle("Shadowstep", 0));
        await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Activate, ring.Id));

        var refusal = await k.Service.RefusalAsync(await FetchAsync(k), new ActivationRequest(ActivationKind.Activate, ring.Id));

        StringAssert.Contains(refusal, "already on");
    }

    #endregion

    #region Use

    private static ItemTemplate Stim(params ItemEffectDefinition[] effects) => new()
    {
        Name = "Combat stim", ItemType = ItemType.Consumable, IsStackable = true, MaxStackSize = 10, Effects = [.. effects]
    };

    private static ItemEffectDefinition OnUse(string name, int? rounds) => new()
    {
        Name = name, EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.OnUse, DurationRounds = rounds, IsActive = true
    };

    [TestMethod]
    public async Task Use_Consumable_IsAnAction_AppliesTimedEffect_UsesOneUp()
    {
        var k = await SetupAsync();
        var stim = await GiveAsync(k, Stim(OnUse("Adrenaline", 5)), stack: 2);

        var outcome = await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Use, stim.Id));

        Assert.IsTrue(outcome.WasAction);
        StringAssert.Contains(outcome.Message, "Vex uses Combat stim: Adrenaline (5 rounds) (1 AP + 1 FAT)");
        var c = await FetchAsync(k);
        var effect = c.Effects.Single(e => e.Name == "Adrenaline");
        Assert.AreEqual(GameTime + 5 * GameRules.SecondsPerRound, effect.ExpiresAtEpochSeconds, "Timed from the character's clock");
        Assert.IsNull(effect.SourceItemId, "Outlives the used-up item");
        Assert.AreEqual(5, c.ActionPoints.Available);
        Assert.AreEqual(9, c.Fatigue.Value);
        Assert.AreEqual(1, c.ActionPoints.ActionsTakenThisRound);
        Assert.AreEqual(1, (await k.Items.GetItemAsync(stim.Id)).StackSize);
    }

    [TestMethod]
    public async Task Use_CharacterClockBehindTheTable_TimedFromTheTable()
    {
        var k = await SetupAsync();
        var c = await FetchAsync(k);
        c.CurrentGameTimeSeconds = 0; // a newly spawned NPC's clock
        c = await c.SaveAsync();
        var stim = await GiveAsync(k, Stim(OnUse("Adrenaline", 5)));

        await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Use, stim.Id),
            tableTimeSeconds: GameTime + 300);

        c = await FetchAsync(k);
        Assert.AreEqual(GameTime + 300, c.CurrentGameTimeSeconds, "Clock brought up to the table's");
        Assert.AreEqual(GameTime + 300 + 5 * GameRules.SecondsPerRound, c.Effects.Single(e => e.Name == "Adrenaline").ExpiresAtEpochSeconds);
    }

    [TestMethod]
    public async Task Use_LastOne_ItemIsGone()
    {
        var k = await SetupAsync();
        var stim = await GiveAsync(k, Stim(OnUse("Adrenaline", 5)));

        await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Use, stim.Id), ActionCostType.TwoAP);

        await Assert.ThrowsExactlyAsync<NotFoundException>(() => k.Items.GetItemAsync(stim.Id));
        Assert.AreEqual(4, (await FetchAsync(k)).ActionPoints.Available, "2 AP");
    }

    [TestMethod]
    public async Task Use_NoRecordedEffects_StillUsedUpForTheGm()
    {
        var k = await SetupAsync();
        var potion = await GiveAsync(k, Stim(), stack: 3);

        var outcome = await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Use, potion.Id));

        StringAssert.Contains(outcome.Message, "the GM applies it");
        Assert.AreEqual(2, (await k.Items.GetItemAsync(potion.Id)).StackSize);
    }

    [TestMethod]
    public async Task Use_EndsConcentration()
    {
        var k = await SetupAsync();
        var c = await FetchAsync(k);
        c.Effects.AddEffect(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Concentrating: Spell", null, (int?)null,
            ConcentrationBehavior.CreatePreUseSkillState("spell", "Spell", 3)));
        c = await c.SaveAsync();
        var stim = await GiveAsync(k, Stim(OnUse("Adrenaline", 5)));

        var outcome = await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Use, stim.Id));

        Assert.IsNotNull(outcome.ConcentrationNote);
        Assert.IsNull((await FetchAsync(k)).GetConcentrationEffect());
    }

    [TestMethod]
    public async Task Use_NotUsable_Refused()
    {
        var k = await SetupAsync();
        var sword = await GiveAsync(k, new ItemTemplate { Name = "Sword", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand });

        var refusal = await k.Service.RefusalAsync(await FetchAsync(k), new ActivationRequest(ActivationKind.Use, sword.Id));

        StringAssert.Contains(refusal, "can't be used");
    }

    [TestMethod]
    public async Task Use_WithoutTheApAndFat_RefusedAndNothingChanges()
    {
        var k = await SetupAsync();
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await characterDal.GetCharacterAsync(k.CharacterId);
        dto.ActionPointAvailable = 0;
        await characterDal.SaveCharacterAsync(dto);
        var stim = await GiveAsync(k, Stim(OnUse("Adrenaline", 5)), stack: 2);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Use, stim.Id)));

        Assert.AreEqual(2, (await k.Items.GetItemAsync(stim.Id)).StackSize);
        Assert.IsFalse((await FetchAsync(k)).Effects.Any(e => e.Name == "Adrenaline"));
    }

    #endregion

    [TestMethod]
    public async Task EquipEffectWithADuration_TimedFromTheCharactersClock()
    {
        var k = await SetupAsync();
        var timed = new ItemEffectDefinition
        {
            Name = "Warm-up", EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.WhileEquipped, DurationRounds = 10, IsActive = true
        };
        var ring = await GiveAsync(k, new ItemTemplate
        {
            Name = "Band", ItemType = ItemType.Jewelry, EquipmentSlot = EquipmentSlot.FingerLeft1, Effects = [timed]
        });
        var c = await FetchAsync(k);

        await Services!.GetRequiredService<ItemManagementService>().EquipItemAsync(c, ring.Id);

        var effect = c.Effects.Single(e => e.Name == "Warm-up");
        Assert.AreEqual(GameTime + 10 * GameRules.SecondsPerRound, effect.ExpiresAtEpochSeconds,
            "Was counted from game time 0, so already expired");
    }
}
