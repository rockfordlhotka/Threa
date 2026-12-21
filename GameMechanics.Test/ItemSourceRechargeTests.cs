using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.GamePlay;
using GameMechanics.Items;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Powers;
using GameMechanics.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Items recharging from a limited outside source draw it down (design/POWERS.md "Built (stage 2d)", "Recharging from a
/// limited source"): what each pool gained is taken from the source as the table's clock moves, a source that runs low
/// gives what it has left, an unlimited one gives for nothing.
/// </summary>
[TestClass]
public class ItemSourceRechargeTests : TestBase
{
    private const long Start = 1_000_000;
    private const long Hour = 3_600;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();
    private ITableDal Tables => Services!.GetRequiredService<ITableDal>();
    private ICharacterItemDal Items => Services!.GetRequiredService<ICharacterItemDal>();

    private static ItemPoolDefinition Battery(int max = 10, int amount = 1, int seconds = 600, string? source = "grid") => new()
    {
        Kind = ItemPoolKinds.Battery, Max = max, Recharge = ItemPoolRecharge.OverTime,
        RechargeAmount = amount, RechargeSeconds = seconds, RechargeSource = source
    };

    private static PowerSourceState Limited(int current, int max = 100, long asOf = Start) =>
        new() { Max = max, Current = current, AsOfSeconds = asOf, LimitedSinceSeconds = asOf };

    private static CharacterItem Item(ItemPoolDefinition pool, int level, long asOf = Start, string name = "Lamp") => new()
    {
        Id = Guid.NewGuid(),
        Template = new ItemTemplate { Name = name, Pools = [pool] },
        Pools = new() { [pool.Kind] = ItemPools.Level(level, asOf) }
    };

    private CharacterEdit Character(int id, long now)
    {
        var character = Portal<CharacterEdit>().Create(42);
        character.Name = $"Character {id}";
        character.CurrentGameTimeSeconds = now;
        typeof(CharacterEdit).GetProperty(nameof(CharacterEdit.Id))!.GetSetMethod(true)?.Invoke(character, [id]);
        return character;
    }

    private static (CharacterEdit, IEnumerable<CharacterItem>) H(CharacterEdit character, params CharacterItem[] items) =>
        (character, items);

    // ----- the rules -----

    [TestMethod]
    public void ConnectedFrom_NoOutages_SecondsBack()
    {
        Assert.AreEqual(Start + 700, PowerSources.ConnectedFrom(null, Start + 1000, 300, Start));
        Assert.AreEqual(Start + 1000, PowerSources.ConnectedFrom(null, Start + 1000, 0, Start));
        Assert.AreEqual(Start, PowerSources.ConnectedFrom(null, Start + 100, 300, Start), "never before the floor");
    }

    [TestMethod]
    public void ConnectedFrom_WalksBackOverOutages()
    {
        List<SourceOutage> outages =
        [
            new() { From = Start + 800, Until = Start + 900 },
            new() { From = Start + 850, Until = Start + 950 }, // overlaps the first
            new() { From = Start + 500, Until = Start + 600 }
        ];
        // 950-1000 (50), then 600-800 (200): 250 connected from 600
        Assert.AreEqual(Start + 600, PowerSources.ConnectedFrom(outages, Start + 1000, 250, Start));
        // ...550: 250 by 500, past 500-600, then 300 before 500: from 200
        Assert.AreEqual(Start + 200, PowerSources.ConnectedFrom(outages, Start + 1000, 550, Start));
        Assert.AreEqual(550, PowerSources.ConnectedSeconds(outages, Start + 200, Start + 1000), "the other way round");
    }

    [TestMethod]
    public void WithAmount_MidPeriod_KeepsItsOwnRechargeUnderWay()
    {
        var state = new PowerSourceState { Max = 10, Current = 2, AsOfSeconds = Start, RechargeAmount = 1, RechargeSeconds = 600 };
        var drawn = PowerSources.WithAmount(state, 1, Start + 900); // 3 then (one period), 300 s into the next
        Assert.AreEqual(1, drawn.Current);
        Assert.AreEqual(Start + 600, drawn.AsOfSeconds);
        Assert.AreEqual(2, PowerSources.Current(drawn, Start + 1200), "the period under way still completes at +1200");
    }

    [TestMethod]
    public void Owed_MidPeriod_KeepsThePeriodUnderWay()
    {
        var pool = Battery();
        var item = Item(pool, 2);
        var owing = ItemSourceRecharge.Owed(item, pool, Start + 1500, null)!; // 2 periods, 300 s into the third
        Assert.AreEqual(2, owing.Before);
        Assert.AreEqual(2, owing.Owed);
        Assert.AreEqual(4, owing.Full.Current);
        Assert.AreEqual(Start + 1200, owing.Full.AsOfSeconds);

        Assert.IsNull(ItemSourceRecharge.Owed(item, pool, Start + 599, null), "nothing back yet");
        Assert.IsNull(ItemSourceRecharge.Owed(new CharacterItem { Template = item.Template }, pool, Start + Hour, null),
            "no level: full");
    }

    [TestMethod]
    public void Owed_ReachingFull_StoredAsOfNow()
    {
        var pool = Battery(max: 3);
        var owing = ItemSourceRecharge.Owed(Item(pool, 2), pool, Start + 1500, null)!;
        Assert.AreEqual(1, owing.Owed);
        Assert.AreEqual(3, owing.Full.Current);
        Assert.AreEqual(Start + 1500, owing.Full.AsOfSeconds);
    }

    [TestMethod]
    public void Settle_EnoughLeft_GivesAllAndDrawsTheSourceDown()
    {
        InitServices(seedData: false);
        var pool = Battery();
        var item = Item(pool, 0);
        var settlement = ItemSourceRecharge.Settle([H(Character(1, Start + Hour), item)],
            new Dictionary<string, PowerSourceState> { ["grid"] = Limited(20) }, Start + Hour);

        var draw = settlement.Draws.Single();
        Assert.AreEqual(6, draw.Owed);
        Assert.AreEqual(6, draw.Drawn);
        Assert.AreEqual(6, draw.Level.Current);
        Assert.AreEqual(14, settlement.Sources["grid"].Current);
        Assert.AreEqual(Start + Hour, settlement.Sources["grid"].AsOfSeconds);
        Assert.IsFalse(settlement.Short.Any());
    }

    [TestMethod]
    public void Settle_RunsLow_FirstComeFirstServedAndTheWaitIsLost()
    {
        InitServices(seedData: false);
        var pool = Battery();
        var first = Item(pool, 0, name: "First");
        var second = Item(pool, 0, name: "Second");
        var settlement = ItemSourceRecharge.Settle(
            [H(Character(2, Start + Hour), second), H(Character(1, Start + Hour), first)],
            new Dictionary<string, PowerSourceState> { ["grid"] = Limited(8) }, Start + Hour);

        var byName = settlement.Draws.ToDictionary(d => d.ItemName);
        Assert.AreEqual(6, byName["First"].Drawn, "character 1 first");
        Assert.AreEqual(2, byName["Second"].Drawn);
        Assert.AreEqual(2, byName["Second"].Level.Current);
        Assert.AreEqual(Start + Hour, byName["Second"].Level.AsOfSeconds, "the periods it waited don't come back (none under way: 3600 is 6 whole)");
        Assert.AreEqual(0, settlement.Sources["grid"].Current);
        Assert.AreEqual("Second", settlement.Short.Single().ItemName);
    }

    [TestMethod]
    public void Settle_EmptySource_ItemStoredAsOfNowSourceUntouched()
    {
        InitServices(seedData: false);
        var pool = Battery();
        var item = Item(pool, 1);
        var settlement = ItemSourceRecharge.Settle([H(Character(1, Start + Hour), item)],
            new Dictionary<string, PowerSourceState> { ["grid"] = Limited(0) }, Start + Hour);

        var draw = settlement.Draws.Single();
        Assert.AreEqual(0, draw.Drawn);
        Assert.AreEqual(1, draw.Level.Current);
        Assert.AreEqual(Start + Hour, draw.Level.AsOfSeconds);
        Assert.AreEqual(0, settlement.Sources.Count, "nothing drawn: the source's own recharge under way isn't disturbed");
    }

    [TestMethod]
    public void Settle_UnlimitedOrOtherSourceOrNoSource_NothingDrawn()
    {
        InitServices(seedData: false);
        var items = new[] { Item(Battery(source: "grid"), 0), Item(Battery(source: "solara"), 0), Item(Battery(source: null), 0) };
        var settlement = ItemSourceRecharge.Settle([H(Character(1, Start + Hour), items)],
            new Dictionary<string, PowerSourceState> { ["grid"] = new() { Outages = [] }, ["mana-well"] = Limited(5) }, Start + Hour);

        Assert.AreEqual(0, settlement.Draws.Count);
        Assert.AreEqual(0, settlement.Sources.Count);
    }

    [TestMethod]
    public void Settle_TableOutage_LeftOutOfWhatIsOwed()
    {
        InitServices(seedData: false);
        var state = Limited(20);
        state.Outages = [new SourceOutage { From = Start, Until = Start + 1800 }];
        var settlement = ItemSourceRecharge.Settle([H(Character(1, Start + Hour), Item(Battery(), 0))],
            new Dictionary<string, PowerSourceState> { ["grid"] = state }, Start + Hour);

        Assert.AreEqual(3, settlement.Draws.Single().Drawn, "only the half hour after the blackout");
        Assert.AreEqual(17, settlement.Sources["grid"].Current);
    }

    [TestMethod]
    public void Settle_Short_ThePeriodUnderWayCarriesOn()
    {
        InitServices(seedData: false);
        var settlement = ItemSourceRecharge.Settle([H(Character(1, Start + 1500), Item(Battery(), 0))],
            new Dictionary<string, PowerSourceState> { ["grid"] = Limited(1) }, Start + 1500);

        var draw = settlement.Draws.Single();
        Assert.AreEqual(1, draw.Drawn);
        Assert.AreEqual(1, draw.Level.Current);
        Assert.AreEqual(Start + 1200, draw.Level.AsOfSeconds, "300 s into the next period, as when given all");
    }

    [TestMethod]
    public void Settle_ShortOfFull_ThePeriodUnderWayCarriesOn()
    {
        InitServices(seedData: false);
        // 8/10 would reach full at +1500 (2 owed), the grid has 1: 9, and the 300 s into the third period are kept
        var settlement = ItemSourceRecharge.Settle([H(Character(1, Start + 1500), Item(Battery(), 8))],
            new Dictionary<string, PowerSourceState> { ["grid"] = Limited(1) }, Start + 1500);

        var draw = settlement.Draws.Single();
        Assert.AreEqual(9, draw.Level.Current);
        Assert.AreEqual(Start + 1200, draw.Level.AsOfSeconds);
    }

    [TestMethod]
    public void WithAmount_BeforeItsStoredTime_NotMovedBack()
    {
        var state = new PowerSourceState { Max = 10, Current = 5, AsOfSeconds = Start + Hour, RechargeAmount = 1, RechargeSeconds = 600 };
        Assert.AreEqual(Start + Hour, PowerSources.WithAmount(state, 4, Start).AsOfSeconds);
    }

    [TestMethod]
    public void Settle_BeforeTheSourceWasLimited_Free()
    {
        InitServices(seedData: false);
        var state = Limited(20);
        state.LimitedSinceSeconds = Start + 3000; // unlimited until then: the battery reached 5 for nothing
        var settlement = ItemSourceRecharge.Settle([H(Character(1, Start + Hour), Item(Battery(), 0))],
            new Dictionary<string, PowerSourceState> { ["grid"] = state }, Start + Hour);

        var draw = settlement.Draws.Single();
        Assert.AreEqual(1, draw.Owed, "only the period that ended at +3600");
        Assert.AreEqual(6, draw.Level.Current);
        Assert.AreEqual(19, settlement.Sources["grid"].Current);
    }

    [TestMethod]
    public void Settle_SourceLimitedWhileTheBatteryWasFull_NoDrop()
    {
        InitServices(seedData: false);
        // Stored empty on day 1 and full by day 5; the grid is limited (holding 5) on day 5
        var state = Limited(5, asOf: Start + 4 * 86_400);
        state.LimitedSinceSeconds = Start + 4 * 86_400;
        var settlement = ItemSourceRecharge.Settle([H(Character(1, Start + 4 * 86_400 + 3), Item(Battery(), 0))],
            new Dictionary<string, PowerSourceState> { ["grid"] = state }, Start + 4 * 86_400 + 3);

        Assert.AreEqual(0, settlement.Draws.Count, "nothing owed: it was full before the limit");
        Assert.AreEqual(0, settlement.Sources.Count);
    }

    [TestMethod]
    public void Settle_LimitedBeforeLimitedSinceWasKept_LimitedFromNow()
    {
        InitServices(seedData: false);
        // Stored before LimitedSinceSeconds existed (days ago): nothing from before now is drawn, and it's limited from now on
        var legacy = new PowerSourceState { Max = 100, Current = 20, AsOfSeconds = Start };
        var settlement = ItemSourceRecharge.Settle([H(Character(1, Start + 9 * 86_400), Item(Battery(), 0))],
            new Dictionary<string, PowerSourceState> { ["grid"] = legacy }, Start + 9 * 86_400);

        Assert.AreEqual(0, settlement.Draws.Count);
        Assert.AreEqual(20, settlement.Sources["grid"].Current);
        Assert.AreEqual(Start + 9 * 86_400, settlement.Sources["grid"].LimitedSinceSeconds, "stored so from now on");
    }

    [TestMethod]
    public void WithLimit_LimitedSince_EachTimeTheGmSetsIt()
    {
        var limited = PowerSources.WithLimit(null, 10, 5, 0, 0, Start)!;
        Assert.AreEqual(Start, limited.LimitedSinceSeconds);
        var changed = PowerSources.WithLimit(limited, 20, 20, 0, 0, Start + Hour)!;
        Assert.AreEqual(Start + Hour, changed.LimitedSinceSeconds, "the GM's amount stands: what came before is free");
        Assert.AreEqual(Start + Hour, PowerSources.WithLimit(changed, 20, 20, 1, 600, Start + 2 * Hour)!.LimitedSinceSeconds,
            "only the rate changed: what items owe it is kept");
        Assert.AreEqual(Start + Hour, PowerSources.WithAmount(changed, 3, Start + 2 * Hour).LimitedSinceSeconds);
        Assert.AreEqual(Start + Hour + 60, PowerSources.Shifted(changed, 60).LimitedSinceSeconds);
        var unlimited = PowerSources.WithLimit(changed, null, 0, 0, 0, Start + 2 * Hour);
        Assert.IsNull(unlimited?.LimitedSinceSeconds);
    }

    // ----- as the table's clock moves -----

    private async Task<(Guid TableId, int CharacterId, Guid ItemId)> SetupAsync(int level)
    {
        InitServices(seedData: false);
        var source = await Portal<PowerSourceEdit>().CreateAsync();
        source.Id = "grid";
        source.Name = "City grid";
        source.Tag = PowerTags.Powered;
        source = await source.SaveAsync();

        var character = Portal<CharacterEdit>().Create(42);
        character.Name = "Kai";
        character.CurrentGameTimeSeconds = Start;
        var characterId = (await character.SaveAsync()).Id;
        var table = Tables.GetBlank();
        table.Name = "Neon";
        table.GameMasterId = 42;
        table.Status = TableStatus.Active;
        table.StartTimeSeconds = Start;
        table = await Tables.SaveTableAsync(table);
        await Tables.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = characterId, PlayerId = 42 });

        var template = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Cyber arm", ItemType = ItemType.Implant, IsActive = true, Pools = [Battery()]
        });
        var item = await Items.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = characterId,
            Pools = new() { [ItemPoolKinds.Battery] = ItemPools.Level(level, Start) }
        });
        return (table.Id, characterId, item.Id);
    }

    [TestMethod]
    public async Task AdvanceTimeAsync_LimitedSourceShort_ItemGetsWhatIsLeft()
    {
        var (tableId, _, itemId) = await SetupAsync(level: 0);
        await Portal<PowerSourceStateSetter>().ExecuteAsync(tableId, "grid", 20, 4, 0, 0);

        var result = await Services!.GetRequiredService<TableTimeService>().AdvanceTimeAsync(tableId, (int)Hour);

        Assert.AreEqual(4, (await Items.GetItemAsync(itemId)).Pools![ItemPoolKinds.Battery].Current, "6 owed, 4 left");
        Assert.AreEqual(0, (await Tables.GetTableAsync(tableId)).Sources["grid"].Current);
        Assert.AreEqual(0, PowerSources.Current(result.Table.Source("grid"), result.Table.CurrentTimeSeconds),
            "the table handed back is read after the draw");
        Assert.IsTrue(result.Log.Any(l => l.Contains("City grid ran too low") && l.Contains("battery 4 of 6")), string.Join("\n", result.Log));

        // Nothing comes back while it's empty, even later
        await Services!.GetRequiredService<TableTimeService>().AdvanceTimeAsync(tableId, (int)Hour);
        Assert.AreEqual(4, (await Items.GetItemAsync(itemId)).Pools![ItemPoolKinds.Battery].Current);
    }

    [TestMethod]
    public async Task AdvanceRoundsAsync_RoundByRound_PeriodUnderWayCarriesOn()
    {
        var (tableId, _, itemId) = await SetupAsync(level: 0);
        await Portal<PowerSourceStateSetter>().ExecuteAsync(tableId, "grid", 20, 20, 0, 0);
        var time = Services!.GetRequiredService<TableTimeService>();

        // 600 s is 200 rounds: advanced a round at a time, the battery still gets its point, once
        for (var i = 0; i < 10; i++)
            await time.AdvanceRoundsAsync(tableId, 20);

        Assert.AreEqual(1, ItemPools.Current(await Items.GetItemAsync(itemId), Battery(), Start + 600));
        Assert.AreEqual(19, (await Tables.GetTableAsync(tableId)).Sources["grid"].Current);
    }

    [TestMethod]
    public async Task ChangeAsync_PaidBetweenAdvances_DrawsWhatItGainedFirst()
    {
        InitServices(seedData: false);
        var source = await Portal<PowerSourceEdit>().CreateAsync();
        source.Id = "grid";
        source.Name = "City grid";
        source.Tag = PowerTags.Powered;
        source = await source.SaveAsync();
        // Character and table an hour on; the grid limited since the start, 3 left
        var character = Portal<CharacterEdit>().Create(42);
        character.Name = "Kai";
        character.CurrentGameTimeSeconds = Start + Hour;
        var characterId = (await character.SaveAsync()).Id;
        var table = Tables.GetBlank();
        table.Name = "Neon";
        table.GameMasterId = 42;
        table.Status = TableStatus.Active;
        table.StartTimeSeconds = Start + Hour;
        table = await Tables.SaveTableAsync(table);
        await Tables.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = characterId, PlayerId = 42 });
        await Tables.SetPowerSourceStateAsync(table.Id, "grid",
            new PowerSourceState { Max = 20, Current = 3, AsOfSeconds = Start + Hour, LimitedSinceSeconds = Start });

        var template = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Reflex booster", ItemType = ItemType.Jewelry, EquipmentSlot = EquipmentSlot.FingerLeft1, IsActive = true,
            Pools = [Battery()],
            Effects = [new ItemEffectDefinition
            {
                Name = "Wired reflexes", EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.WhileEquipped,
                IsToggleable = true, IsActive = true,
                Power = new PowerSettings { PoolCosts = [new PowerPoolCost { Pool = PowerPools.Item(ItemPoolKinds.Battery), Amount = 2 }] }
            }]
        });
        var item = await Items.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = characterId, StackSize = 1,
            Pools = new() { [ItemPoolKinds.Battery] = ItemPools.Level(0, Start) }
        });
        await Items.EquipItemAsync(item.Id, [EquipmentSlot.FingerLeft1]);
        var activation = Services!.GetRequiredService<ItemActivationService>();

        // A check changes nothing stored
        Assert.IsNull(await activation.RefusalAsync(await Portal<CharacterEdit>().FetchAsync(characterId),
            new ActivationRequest(ActivationKind.Activate, item.Id)));
        Assert.AreEqual(3, (await Tables.GetTableAsync(table.Id)).Sources["grid"].Current);

        await activation.ChangeAsync(characterId, new ActivationRequest(ActivationKind.Activate, item.Id));

        // Owed 6, the grid gave its 3, and 2 were paid
        Assert.AreEqual(1, (await Items.GetItemAsync(item.Id)).Pools![ItemPoolKinds.Battery].Current);
        Assert.AreEqual(0, (await Tables.GetTableAsync(table.Id)).Sources["grid"].Current);
    }

    [TestMethod]
    public async Task AlignTableSources_ClockCaughtUp_TableStatesMoveWithIt()
    {
        var (tableId, characterId, _) = await SetupAsync(level: 0);
        // The table an hour on, the grid cut off for its last 10 minutes; the character's clock still at the start
        var table = await Tables.GetTableAsync(tableId);
        table.StartTimeSeconds = Start + Hour;
        await Tables.SaveTableAsync(table);
        await Tables.SetPowerSourceStateAsync(tableId, "grid", new PowerSourceState
        {
            Outages = [new SourceOutage { From = Start + Hour - 600, Until = Start + Hour + 600 }]
        });

        var character = await Portal<CharacterEdit>().FetchAsync(characterId);
        Assert.AreEqual(-Hour, character.TableClockOffset);
        Assert.AreEqual(Start - 600, character.TableSource("grid")!.Outages.Single().From, "on the lagging clock");

        character.CurrentGameTimeSeconds = Start + Hour;
        character.AlignTableSources(0);

        Assert.AreEqual(0, character.TableClockOffset);
        Assert.AreEqual(Start + Hour - 600, character.TableSource("grid")!.Outages.Single().From, "the table's moment again");
        Assert.IsTrue(character.IsCutOffFrom("grid"));
    }

    [TestMethod]
    public async Task AdvanceTimeAsync_UnlimitedSource_RechargesForNothing()
    {
        var (tableId, _, itemId) = await SetupAsync(level: 0);

        var result = await Services!.GetRequiredService<TableTimeService>().AdvanceTimeAsync(tableId, (int)Hour);

        Assert.IsFalse(result.Advancement!.SourcesChanged);
        Assert.AreEqual(6, ItemPools.Current(await Items.GetItemAsync(itemId), Battery(), Start + Hour));
        Assert.IsFalse((await Tables.GetTableAsync(tableId)).Sources.ContainsKey("grid"));
    }
}
