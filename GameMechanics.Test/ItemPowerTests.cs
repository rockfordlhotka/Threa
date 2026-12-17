using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Items;
using GameMechanics.Powers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Items' powers (design/POWERS.md "Built (stage 3d)"): an item effect's pool costs (its battery or charges), its drain while
/// on, and the triggers that switch it on by itself (hurt, low health, combat starting).
/// </summary>
[TestClass]
public class ItemPowerTests : TestBase
{
    private const long GameTime = 1_000_000;
    private static readonly string Battery = PowerPools.Item(ItemPoolKinds.Battery);
    private static readonly string Charges = PowerPools.Item(ItemPoolKinds.Charges);

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(Microsoft.Extensions.Logging.Abstractions.NullLogger<>));
        services.AddGameMechanics();
        GameMechanics.Messaging.InMemory.ServiceCollectionExtensions.AddInMemoryMessaging(services);
    }

    private sealed record Kit(ItemActivationService Service, ICharacterItemDal Items, int CharacterId);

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

    private static ItemEffectDefinition Toggle(string name, PowerSettings? power, int apCost = 0) => new()
    {
        Name = name, EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.WhileEquipped,
        IsToggleable = true, ToggleApCost = apCost, IsActive = true, Power = power
    };

    private static PowerSettings Costs(string pool, int amount) => new() { PoolCosts = [new PowerPoolCost { Pool = pool, Amount = amount }] };

    private async Task<CharacterItem> GiveAsync(Kit k, ItemTemplate template, EquipmentSlot? equippedIn = null)
    {
        template.IsActive = true;
        template = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(template);
        var item = await k.Items.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = k.CharacterId, StackSize = 1
        });
        if (equippedIn is { } slot)
            await k.Items.EquipItemAsync(item.Id, [slot]);
        return item;
    }

    private Task<CharacterItem> ImplantAsync(Kit k, int battery, params ItemEffectDefinition[] effects) =>
        GiveAsync(k, new ItemTemplate
        {
            Name = "Reflex booster", ItemType = ItemType.Jewelry, EquipmentSlot = EquipmentSlot.FingerLeft1, Effects = [.. effects],
            Pools = [new ItemPoolDefinition { Kind = ItemPoolKinds.Battery, Max = battery }]
        }, EquipmentSlot.FingerLeft1);

    private Task<CharacterEdit> FetchAsync(Kit k) =>
        Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(k.CharacterId);

    private async Task<long> PoolAsync(Kit k, CharacterItem item, string kind)
    {
        var stored = await k.Items.GetItemAsync(item.Id);
        var c = await FetchAsync(k);
        return ItemPowers.ItemPoolNow(c, stored, stored.Template!, kind);
    }

    #region Pool costs

    [TestMethod]
    public async Task Toggle_PowerWithBatteryCost_SpendsTheBattery()
    {
        var k = await SetupAsync();
        var implant = await ImplantAsync(k, 5, Toggle("Wired reflexes", Costs(Battery, 2)));

        var on = await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Activate, implant.Id));

        Assert.AreEqual(3, await PoolAsync(k, implant, ItemPoolKinds.Battery));
        StringAssert.Contains(on.Message, "2 battery");
        Assert.IsTrue((await FetchAsync(k)).Effects.Any(e => e.SourceItemId == implant.Id));
    }

    [TestMethod]
    public async Task Toggle_BatteryTooLow_RefusedAndNothingSpent()
    {
        var k = await SetupAsync();
        var implant = await ImplantAsync(k, 5, Toggle("Wired reflexes", Costs(Battery, 2)));
        await k.Items.SetPoolLevelAsync(implant.Id, ItemPoolKinds.Battery, new ItemPoolLevel { Current = 1, AsOfSeconds = GameTime });

        var refusal = await k.Service.RefusalAsync(await FetchAsync(k), new ActivationRequest(ActivationKind.Activate, implant.Id));

        StringAssert.Contains(refusal, "only 1 in its battery");
        Assert.AreEqual(1, await PoolAsync(k, implant, ItemPoolKinds.Battery));
    }

    [TestMethod]
    public async Task SwitchOff_CostsNoPool()
    {
        var k = await SetupAsync();
        var implant = await ImplantAsync(k, 5, Toggle("Wired reflexes", Costs(Battery, 2)));
        await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Activate, implant.Id));

        await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Deactivate, implant.Id));

        Assert.AreEqual(3, await PoolAsync(k, implant, ItemPoolKinds.Battery));
    }

    [TestMethod]
    public async Task Use_WandWithCharges_SpendsAChargeUntilEmpty()
    {
        var k = await SetupAsync();
        var wand = await GiveAsync(k, new ItemTemplate
        {
            Name = "Wand of light", ItemType = ItemType.Miscellaneous,
            Pools = [new ItemPoolDefinition { Kind = ItemPoolKinds.Charges, Max = 1 }],
            Effects = [new ItemEffectDefinition
            {
                Name = "Light", EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.OnUse, IsActive = true,
                DurationRounds = 10, Power = Costs(Charges, 1)
            }]
        });

        var used = await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Use, wand.Id));
        var refusal = await k.Service.RefusalAsync(await FetchAsync(k), new ActivationRequest(ActivationKind.Use, wand.Id));

        StringAssert.Contains(used.Message, "1 charges");
        Assert.AreEqual(0, await PoolAsync(k, wand, ItemPoolKinds.Charges));
        StringAssert.Contains(refusal, "charges is empty");
    }

    [TestMethod]
    public async Task Toggle_NoPowerSettings_PlaysAsBefore()
    {
        var k = await SetupAsync();
        var implant = await ImplantAsync(k, 5, Toggle("Glow", null));

        var on = await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Activate, implant.Id));

        Assert.AreEqual(5, await PoolAsync(k, implant, ItemPoolKinds.Battery));
        StringAssert.Contains(on.Message, "Vex turns Glow on (Reflex booster)");
    }

    [TestMethod]
    public void ItemPoolRefusal_NoItem_OnlyAnItemsPowerCan()
    {
        InitServices();
        var character = Services!.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);

        var refusal = ItemPowers.ItemPoolRefusal(character, null, null, ItemPoolKinds.Battery, 1, "Fire bolt");

        StringAssert.Contains(refusal, "only an item's power can");
    }

    #endregion

    #region Drain

    [TestMethod]
    public async Task Drain_SwitchedOn_LastsUntilThePoolCantPayAndWritesBackWhenOff()
    {
        var k = await SetupAsync();
        var power = Costs(Battery, 1);
        power.Lasting.DrainPool = Battery;
        power.Lasting.DrainAmount = 1;
        power.Lasting.DrainSeconds = 60;
        var implant = await ImplantAsync(k, 5, Toggle("Cloak", power));

        var on = await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Activate, implant.Id));
        var c = await FetchAsync(k);
        var effect = c.Effects.Single(e => e.SourceItemId == implant.Id);

        // 5 - 1 to switch on = 4 left, 1 a minute: 4 minutes
        Assert.AreEqual(GameTime + 4 * 60, effect.ExpiresAtEpochSeconds);
        StringAssert.Contains(on.Message, "draining 1 battery");

        // 2.5 minutes later it's switched off: 2 gone
        c.CurrentGameTimeSeconds = GameTime + 150;
        Assert.AreEqual(2, ItemPowers.ItemPoolNow(c, (await k.Items.GetItemAsync(implant.Id)), (await k.Items.GetItemAsync(implant.Id)).Template!, ItemPoolKinds.Battery));
        c = await c.SaveAsync();
        await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Deactivate, implant.Id));

        Assert.AreEqual(2, await PoolAsync(k, implant, ItemPoolKinds.Battery));
    }

    [TestMethod]
    public async Task Drain_TooLittleLeftToStayOn_Refused()
    {
        var k = await SetupAsync();
        var power = Costs(Battery, 1);
        power.Lasting.DrainPool = Battery;
        power.Lasting.DrainAmount = 2;
        power.Lasting.DrainSeconds = 60;
        var implant = await ImplantAsync(k, 2, Toggle("Cloak", power));

        var refusal = await k.Service.RefusalAsync(await FetchAsync(k), new ActivationRequest(ActivationKind.Activate, implant.Id));

        StringAssert.Contains(refusal, "too low to keep Cloak on");
    }

    private static PowerSettings Draining(int cost, int amount, int seconds, PowerTriggers triggers = PowerTriggers.None)
    {
        var power = Costs(Battery, cost);
        power.Lasting.DrainPool = Battery;
        power.Lasting.DrainAmount = amount;
        power.Lasting.DrainSeconds = seconds;
        power.Triggers = triggers;
        return power;
    }

    [TestMethod]
    public async Task Drain_RunDryInMemory_TriggerSeesTheEmptyPoolNotTheStoredOne()
    {
        var k = await SetupAsync();
        var implant = await ImplantAsync(k, 3, Toggle("Shield", Draining(1, 1, 3, PowerTriggers.Hurt)));
        await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Activate, implant.Id));
        var c = await FetchAsync(k);

        // 2 left after the cost, 1 every round: dry after 2 rounds, then hurt
        c.EndOfRound(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>(), new DeterministicDiceRoller());
        c.EndOfRound(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>(), new DeterministicDiceRoller());
        Assert.IsFalse(c.Effects.Any(e => e.SourceItemId == implant.Id), "run dry");
        var due = ItemPowers.Due(c, new ItemPowers.RoundHealth(10, 8, 10, 10, true)).Single();
        var line = await k.Service.TriggerAsync(c, due);
        c = await c.SaveAsync();

        StringAssert.Contains(line, "but doesn't");
        Assert.AreEqual(0, await PoolAsync(k, implant, ItemPoolKinds.Battery));
    }

    [TestMethod]
    public async Task Drain_AnotherCostFromTheSamePool_ComesOffTheDrain()
    {
        var k = await SetupAsync();
        var flashlight = await GiveAsync(k, new ItemTemplate
        {
            Name = "Flashlight", ItemType = ItemType.Jewelry, EquipmentSlot = EquipmentSlot.FingerLeft1,
            Pools = [new ItemPoolDefinition { Kind = ItemPoolKinds.Battery, Max = 20 }],
            Effects =
            [
                Toggle("Beam", Draining(0, 1, 60)),
                new ItemEffectDefinition
                {
                    Name = "Flash", EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.OnUse, IsActive = true,
                    DurationRounds = 1, Power = Costs(Battery, 5)
                }
            ]
        }, EquipmentSlot.FingerLeft1);
        await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Activate, flashlight.Id));

        await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Use, flashlight.Id));
        Assert.AreEqual(15, await PoolAsync(k, flashlight, ItemPoolKinds.Battery));
        var beam = (await FetchAsync(k)).Effects.Single(e => e.Name == "Beam");
        Assert.AreEqual(GameTime + 15 * 60, beam.ExpiresAtEpochSeconds, "it runs dry 5 minutes sooner");

        await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Deactivate, flashlight.Id, "Beam"));
        Assert.AreEqual(15, await PoolAsync(k, flashlight, ItemPoolKinds.Battery), "the write-back keeps the Flash paid");
    }

    [TestMethod]
    public async Task Drain_SecondDrainOnTheSamePool_Refused()
    {
        var k = await SetupAsync();
        var implant = await ImplantAsync(k, 10, Toggle("Cloak", Draining(0, 1, 60)), Toggle("Visor", Draining(0, 1, 60)));
        await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Activate, implant.Id, "Cloak"));

        var refusal = await k.Service.RefusalAsync(await FetchAsync(k), new ActivationRequest(ActivationKind.Activate, implant.Id, "Visor"));

        StringAssert.Contains(refusal, "already draining");
    }

    [TestMethod]
    public async Task Drain_GmSetsThePool_TheDrainGoesOnFromThere()
    {
        var k = await SetupAsync();
        var implant = await ImplantAsync(k, 10, Toggle("Cloak", Draining(0, 1, 60)));
        await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Activate, implant.Id));
        var c = await FetchAsync(k);

        var result = await Services!.GetRequiredService<ItemManagementService>().SetPoolAsync(c, implant.Id, ItemPoolKinds.Battery, 3);
        Assert.IsTrue(result.Success, result.ErrorMessage);
        c = await c.SaveAsync();

        Assert.AreEqual(GameTime + 3 * 60, c.Effects.Single().ExpiresAtEpochSeconds);
        Assert.AreEqual(3, await PoolAsync(k, implant, ItemPoolKinds.Battery));
    }

    [TestMethod]
    public async Task EndOfRound_OnlySelfInflictedFatigue_NotHurt()
    {
        var k = await SetupAsync();
        var c = await FetchAsync(k);
        c.Fatigue.AddSelfDamage(2);

        c.EndOfRound(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>(), new DeterministicDiceRoller());

        Assert.IsFalse(c.LastRoundHealth!.Hurt, "a power paid in FAT isn't being hurt");
        Assert.IsTrue(c.Fatigue.PendingSelfDamage <= c.Fatigue.PendingDamage);
        c.Fatigue.PendingDamage += 1;
        c.EndOfRound(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>(), new DeterministicDiceRoller());
        Assert.IsTrue(c.LastRoundHealth!.Hurt);
    }

    [DataTestMethod]
    [DataRow(0L, 5L)]
    [DataRow(59L, 5L)]
    [DataRow(60L, 4L)]
    [DataRow(600L, 0L)]
    public void DrainLevel_AnAmountGoneEachWholePeriod(long elapsed, long expected)
    {
        var drain = new ItemPowers.Drain(ItemPoolKinds.Battery, 1, 60, 5, 100);

        Assert.AreEqual(expected, ItemPowers.DrainLevel(drain, 100 + elapsed));
    }

    [TestMethod]
    public void Ended_RunDry_LeftAsOfWhenItExpired()
    {
        InitServices();
        var portal = Services!.GetRequiredService<IChildDataPortal<EffectRecord>>();
        var effect = portal.CreateChild(EffectType.ItemEffect, "Cloak", null, (int?)null, (string?)null);
        var drain = new ItemPowers.Drain(ItemPoolKinds.Battery, 2, 60, 5, 100);
        effect.SourceItemId = Guid.NewGuid();
        effect.ExpiresAtEpochSeconds = 100 + ItemPowers.Lasts(drain);
        effect.BehaviorState = ItemPowers.MarkDrain(null, drain);

        var ended = ItemPowers.Ended([effect], 10_000);

        Assert.AreEqual(1, ended.Count);
        Assert.AreEqual(1, ended[0].Level, "5 with 2 a minute: on 2 minutes, 1 left");
    }

    #endregion

    #region Triggers

    private static PowerSettings Triggered(PowerTriggers triggers, int lowAt = 3)
    {
        var power = Costs(Battery, 1);
        power.Triggers = triggers;
        power.LowHealthAt = lowAt;
        return power;
    }

    [DataTestMethod]
    [DataRow(PowerTriggers.Hurt, 10, 8, 10, 10, true, true)]
    [DataRow(PowerTriggers.Hurt, 10, 10, 10, 10, false, false)]
    [DataRow(PowerTriggers.LowHealth, 5, 3, 10, 10, true, true)]
    [DataRow(PowerTriggers.LowHealth, 3, 2, 10, 10, true, false)] // already low: no new crossing
    [DataRow(PowerTriggers.LowHealth, 10, 10, 6, 2, true, true)]
    [DataRow(PowerTriggers.CombatStarts, 10, 5, 10, 10, true, false)]
    public async Task Due_ByTheRoundsHealth(PowerTriggers trigger, int fatBefore, int fatAfter, int vitBefore, int vitAfter,
        bool hurt, bool expected)
    {
        var k = await SetupAsync();
        await ImplantAsync(k, 5, Toggle("Auto-injector", Triggered(trigger)));
        var c = await FetchAsync(k);

        var due = ItemPowers.Due(c, new ItemPowers.RoundHealth(fatBefore, fatAfter, vitBefore, vitAfter, hurt));

        Assert.AreEqual(expected, due.Count == 1);
    }

    [TestMethod]
    public async Task Due_CombatStarting_AndNotWhenAlreadyOn()
    {
        var k = await SetupAsync();
        var implant = await ImplantAsync(k, 5, Toggle("Combat mode", Triggered(PowerTriggers.CombatStarts)));
        var c = await FetchAsync(k);
        Assert.AreEqual(1, ItemPowers.Due(c, null, combatStarting: true).Count);

        await k.Service.ChangeAsync(k.CharacterId, new ActivationRequest(ActivationKind.Activate, implant.Id));

        Assert.AreEqual(0, ItemPowers.Due(await FetchAsync(k), null, combatStarting: true).Count);
    }

    [TestMethod]
    public async Task TriggerAsync_SwitchesOnFreeAndPaysThePool()
    {
        var k = await SetupAsync();
        var implant = await ImplantAsync(k, 5, Toggle("Auto-injector", Triggered(PowerTriggers.Hurt), apCost: 2));
        var c = await FetchAsync(k);
        var due = ItemPowers.Due(c, new ItemPowers.RoundHealth(10, 8, 10, 10, true)).Single();

        var line = await k.Service.TriggerAsync(c, due);
        c = await c.SaveAsync();

        StringAssert.Contains(line, "switches itself on");
        StringAssert.Contains(line, "hurt");
        Assert.AreEqual(6, c.ActionPoints.Available, "Free: no AP");
        Assert.IsTrue(c.Effects.Any(e => e.SourceItemId == implant.Id && e.Name == "Auto-injector"));
        Assert.AreEqual(4, await PoolAsync(k, implant, ItemPoolKinds.Battery));
    }

    [TestMethod]
    public async Task TriggerAsync_EmptyBattery_LogsAndStaysOff()
    {
        var k = await SetupAsync();
        var implant = await ImplantAsync(k, 5, Toggle("Auto-injector", Triggered(PowerTriggers.Hurt)));
        await k.Items.SetPoolLevelAsync(implant.Id, ItemPoolKinds.Battery, new ItemPoolLevel { Current = 0, AsOfSeconds = GameTime });
        var c = await FetchAsync(k);
        var due = ItemPowers.Due(c, new ItemPowers.RoundHealth(10, 8, 10, 10, true)).Single();

        var line = await k.Service.TriggerAsync(c, due);

        StringAssert.Contains(line, "but doesn't");
        Assert.IsFalse(c.Effects.Any(e => e.SourceItemId == implant.Id));
    }

    [TestMethod]
    public async Task EndOfRound_DamageLands_RecordsHurt()
    {
        var k = await SetupAsync();
        var c = await FetchAsync(k);
        c.Fatigue.PendingDamage = 2;

        c.EndOfRound(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>(), new DeterministicDiceRoller());

        Assert.IsNotNull(c.LastRoundHealth);
        Assert.IsTrue(c.LastRoundHealth!.Hurt);
    }

    [TestMethod]
    public async Task AdvanceTime_StopsAfterARoundThatSetsOffATrigger()
    {
        var k = await SetupAsync();
        await ImplantAsync(k, 5, Toggle("Auto-injector", Triggered(PowerTriggers.Hurt)));
        var c = await FetchAsync(k);
        c.Fatigue.PendingDamage = 1;
        var start = c.CurrentGameTimeSeconds;

        var advance = c.AdvanceTime(start + 60 * GameRules.SecondsPerRound,
            Services!.GetRequiredService<IChildDataPortal<EffectRecord>>(), new DeterministicDiceRoller());

        Assert.IsTrue(advance.StoppedForTrigger);
        Assert.AreEqual(start + GameRules.SecondsPerRound, c.CurrentGameTimeSeconds);
    }

    #endregion

    private async Task<Guid> SeatAtTableAsync(Kit k)
    {
        var tables = Services!.GetRequiredService<ITableDal>();
        var table = await tables.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Camp", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, CurrentRound = 1, IsInCombat = true
        });
        await tables.AddCharacterToTableAsync(new TableCharacter
        {
            TableId = table.Id, CharacterId = k.CharacterId, PlayerId = 42, JoinedAt = DateTime.UtcNow
        });
        return table.Id;
    }

    [TestMethod]
    public async Task TimeSystem_CombatStarts_SwitchesTheImplantOn()
    {
        var k = await SetupAsync();
        var implant = await ImplantAsync(k, 5, Toggle("Combat mode", Triggered(PowerTriggers.CombatStarts)));
        var tableId = await SeatAtTableAsync(k);

        var result = await Services!.GetRequiredService<GameMechanics.Time.TimeAdvancementService>()
            .ClearRoundStateAsync(tableId, combatStarting: true);

        Assert.AreEqual(0, result.Errors.Count, string.Join("; ", result.Errors));
        Assert.IsTrue((await FetchAsync(k)).Effects.Any(e => e.SourceItemId == implant.Id && e.Name == "Combat mode"));
        Assert.AreEqual(4, await PoolAsync(k, implant, ItemPoolKinds.Battery));
        Assert.IsTrue(result.Completions.Any(l => l.Message.Contains("switches itself on")));
    }

    [TestMethod]
    public async Task TimeSystem_RoundWithDamage_SwitchesTheHurtTriggerOn()
    {
        var k = await SetupAsync();
        var implant = await ImplantAsync(k, 5, Toggle("Auto-injector", Triggered(PowerTriggers.Hurt)));
        var tableId = await SeatAtTableAsync(k);
        var c = await FetchAsync(k);
        c.Fatigue.PendingDamage = 1;
        c = await c.SaveAsync();

        var result = await Services!.GetRequiredService<GameMechanics.Time.TimeAdvancementService>().AdvanceRoundsAsync(tableId, 1);

        Assert.AreEqual(0, result.Errors.Count, string.Join("; ", result.Errors));
        Assert.IsTrue((await FetchAsync(k)).Effects.Any(e => e.SourceItemId == implant.Id && e.Name == "Auto-injector"));
    }

    #region Settings

    [TestMethod]
    public void SettingsRefusal_Cases()
    {
        List<ItemPoolDefinition> pools = [new ItemPoolDefinition { Kind = ItemPoolKinds.Battery, Max = 5 }];

        Assert.IsNull(ItemPowers.SettingsRefusal(Costs(Battery, 1), pools, toggleable: true));
        StringAssert.Contains(ItemPowers.SettingsRefusal(Costs(Charges, 1), pools, true), "no charges pool");
        StringAssert.Contains(ItemPowers.SettingsRefusal(Costs("psi", 1), pools, true), "not \"psi\"");
        StringAssert.Contains(ItemPowers.SettingsRefusal(Triggered(PowerTriggers.Hurt), pools, toggleable: false), "switched on and off");
        var drain = Costs(Battery, 1);
        drain.Lasting.DrainPool = Battery;
        StringAssert.Contains(ItemPowers.SettingsRefusal(drain, pools, true), "how much and how often");
        var generic = Costs(Battery, 1);
        generic.GenericCost = 1;
        StringAssert.Contains(ItemPowers.SettingsRefusal(generic, pools, true), "generic points");
        Assert.IsNull(ItemPowers.SettingsRefusal(Costs(PowerPools.Mana("fire"), 1), pools, false));
        // Decision 51: the any-one-school mana is a cast's choice, not an item's - an item names its pools
        StringAssert.Contains(ItemPowers.SettingsRefusal(Costs(PowerPools.AnyMana, 1), pools, true), "names its pools");
    }

    [TestMethod]
    public async Task ItemTemplateEdit_KeepsAnEffectsPower()
    {
        var k = await SetupAsync();
        var implant = await ImplantAsync(k, 5, Toggle("Wired reflexes", Triggered(PowerTriggers.LowHealth, 2)));
        var stored = await k.Items.GetItemAsync(implant.Id);

        var edit = await Services!.GetRequiredService<IDataPortal<ItemTemplateEdit>>().FetchAsync(stored.ItemTemplateId);
        var power = edit.Effects.Single().Power;

        Assert.IsNotNull(power);
        Assert.AreEqual(PowerTriggers.LowHealth, power!.Triggers);
        Assert.AreEqual(2, power.LowHealthAt);
        Assert.AreEqual(Battery, power.PoolCosts.Single().Pool);
        Assert.IsTrue(edit.Effects.Single().IsValid, string.Join("; ", edit.Effects.Single().BrokenRulesCollection.Select(r => r.Description)));
    }

    #endregion
}
