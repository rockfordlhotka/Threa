using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.GamePlay;
using GameMechanics.Items;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Powers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Outside sources (design/POWERS.md decision 23, "Built (stage 2d)"): the staff's library, how a source stands at a
/// table (unlimited by default; a limit shared and recharging on the table's clock; cut off for a time or until
/// restored), a character cut off alone, drawing on one (stage 3's calls), and item pools recharging from one only while
/// it's connected.
/// </summary>
[TestClass]
public class PowerSourceTests : TestBase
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

    private async Task<PowerSourceEdit> SourceAsync(string id, string name)
    {
        var source = await Portal<PowerSourceEdit>().CreateAsync();
        source.Id = id;
        source.Name = name;
        source.Tag = PowerTags.Divine;
        return await source.SaveAsync();
    }

    /// <summary>A table at game time <see cref="Start"/> with a character at it, and the source "solara".</summary>
    private async Task<(Guid TableId, int CharacterId)> SetupAsync()
    {
        InitServices(seedData: false);
        await SourceAsync("solara", "Solara");
        var character = Portal<CharacterEdit>().Create(42);
        character.Name = "Brother Tam";
        character.CurrentGameTimeSeconds = Start;
        var characterId = (await character.SaveAsync()).Id;
        var table = Tables.GetBlank();
        table.Name = "Temple";
        table.GameMasterId = 42;
        table.Status = TableStatus.Active;
        table.StartTimeSeconds = Start;
        table = await Tables.SaveTableAsync(table);
        await Tables.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = characterId, PlayerId = 42 });
        return (table.Id, characterId);
    }

    private async Task AdvanceTableAsync(Guid tableId, long seconds)
    {
        var table = await Tables.GetTableAsync(tableId);
        table.StartTimeSeconds += seconds;
        await Tables.SaveTableAsync(table);
    }

    // ----- the rules -----

    [TestMethod]
    public void Current_NoStateOrNoLimit_Unlimited()
    {
        Assert.IsNull(PowerSources.Current(null, Start));
        Assert.IsNull(PowerSources.Current(new PowerSourceState(), Start));
        Assert.IsNull(PowerSources.SpendRefusal("Solara", null, null, 1000, Start));
    }

    [TestMethod]
    public void Current_LimitedWithRecharge_ComesBackUpToTheLimit()
    {
        var state = new PowerSourceState { Max = 10, Current = 2, AsOfSeconds = Start, RechargeAmount = 1, RechargeSeconds = 600 };
        Assert.AreEqual(2, PowerSources.Current(state, Start + 599));
        Assert.AreEqual(5, PowerSources.Current(state, Start + 1800));
        Assert.AreEqual(10, PowerSources.Current(state, Start + 100 * Hour));
    }

    [TestMethod]
    public void Spend_Limited_TakesItsAmountAsOfNow()
    {
        var state = new PowerSourceState { Max = 10, Current = 4, AsOfSeconds = Start };
        Assert.IsNotNull(PowerSources.SpendRefusal("Solara", state, null, 5, Start));
        var spent = PowerSources.Spend("Solara", state, null, 3, Start + 60)!;
        Assert.AreEqual(1, spent.Current);
        Assert.AreEqual(Start + 60, spent.AsOfSeconds);
        Assert.AreEqual(4, state.Current, "the state given isn't changed");
    }

    [DataTestMethod]
    [DataRow(true, false, "cut off here")]
    [DataRow(false, true, "cut off from this character")]
    public void SpendRefusal_CutOff_Refused(bool table, bool character, string expected)
    {
        var outage = new List<SourceOutage> { new() { From = Start - 10 } };
        var state = table ? new PowerSourceState { Outages = outage } : null;
        var refusal = PowerSources.SpendRefusal("Solara", state, character ? outage : null, 1, Start);
        StringAssert.Contains(refusal, expected);
    }

    [TestMethod]
    public void CutOff_ForATime_EndsOnItsOwn()
    {
        var outages = PowerSources.CutOff(null, Start, Start + Hour);
        Assert.IsNotNull(outages.At(Start + Hour - 1));
        Assert.IsNull(outages.At(Start + Hour));
    }

    [TestMethod]
    public void Restore_EndsTheOutageNowAndKeepsIt()
    {
        var outages = PowerSources.Restore(PowerSources.CutOff(null, Start, null), Start + Hour);
        Assert.AreEqual(1, outages.Count, "kept: an item recharging over it leaves it out");
        Assert.AreEqual(Start + Hour, outages[0].Until);
        Assert.IsNull(outages.At(Start + Hour));
    }

    [TestMethod]
    public void CutOff_KeepsOnlyTheNewest()
    {
        List<SourceOutage> outages = [];
        for (var i = 0; i < PowerSources.OutagesKept + 5; i++)
            outages = PowerSources.CutOff(outages, Start + i * 10, Start + i * 10 + 5);
        Assert.AreEqual(PowerSources.OutagesKept, outages.Count);
        Assert.AreEqual(Start + 50, outages[0].From);
    }

    [TestMethod]
    public void ConnectedSeconds_LeavesOutOverlappingOutages()
    {
        List<SourceOutage> outages =
        [
            new() { From = Start + 100, Until = Start + 200 },
            new() { From = Start + 150, Until = Start + 300 },
            new() { From = Start + 900 }
        ];
        // 0-1000: 100-300 and 900-1000 cut off
        Assert.AreEqual(700, PowerSources.ConnectedSeconds(outages, Start, Start + 1000));
        Assert.AreEqual(1000, PowerSources.ConnectedSeconds(null, Start, Start + 1000));
    }

    [DataTestMethod]
    [DataRow(0, 0, 0, 0, false)]
    [DataRow(10, 11, 0, 0, true)]
    [DataRow(10, 5, 1, 0, true)]
    [DataRow(10, 5, 1, 60, false)]
    public void LimitRefusal_LimitAmountAndRate_RefusedWhenInvalid(int max, int current, int amount, int seconds, bool refused)
    {
        Assert.AreEqual(refused, PowerSources.LimitRefusal(max == 0 ? null : max, current, amount, seconds) != null);
    }

    [TestMethod]
    public void ItemPool_RechargingFromASource_OnlyWhileConnected()
    {
        var battery = new ItemPoolDefinition
        {
            Kind = ItemPoolKinds.Battery, Max = 10, Recharge = ItemPoolRecharge.OverTime,
            RechargeAmount = 1, RechargeSeconds = 600, RechargeSource = "grid"
        };
        var item = new CharacterItem { Pools = new() { [ItemPoolKinds.Battery] = ItemPools.Level(0, Start) } };
        List<SourceOutage> blackout = [new() { From = Start, Until = Start + Hour }];

        Assert.AreEqual(4, ItemPools.Current(item, battery, Start + Hour + 2400, blackout), "only the 40 minutes after the blackout");
        Assert.AreEqual(10, ItemPools.Current(item, battery, Start + Hour + 2400), "no outages: as an ordinary over-time pool");
    }

    [TestMethod]
    public void ItemPools_Refusal_ASourceOnlyOverTime()
    {
        Assert.IsNotNull(ItemPools.Refusal([new ItemPoolDefinition { Kind = ItemPoolKinds.Battery, Max = 5, RechargeSource = "grid" }]));
        Assert.IsNotNull(ItemPools.Refusal([new ItemPoolDefinition
        {
            Kind = ItemPoolKinds.Battery, Max = 5, Recharge = ItemPoolRecharge.OverTime, RechargeAmount = 1, RechargeSeconds = 60, RechargeSource = "a\"b"
        }]));
    }

    // ----- the library -----

    [TestMethod]
    public async Task Library_SaveFetchList()
    {
        InitServices(seedData: false);
        await SourceAsync("plane-of-fire", "Plane of Fire");
        await SourceAsync("grid", "City grid");

        var list = await Portal<PowerSourceList>().FetchAsync();
        CollectionAssert.AreEqual(new[] { "City grid", "Plane of Fire" }, list.Select(s => s.Name).ToArray());
        var fetched = await Portal<PowerSourceEdit>().FetchAsync("grid");
        Assert.AreEqual(PowerTags.Divine, fetched.Tag);
    }

    [TestMethod]
    public async Task Library_DuplicateOrBadId_Refused()
    {
        InitServices(seedData: false);
        await SourceAsync("grid", "City grid");
        await Assert.ThrowsAsync<DataPortalException>(() => SourceAsync("grid", "Another grid"));

        var bad = await Portal<PowerSourceEdit>().CreateAsync();
        bad.Id = "a:b";
        bad.Name = "Bad";
        Assert.IsFalse(bad.IsValid);
    }

    [TestMethod]
    public async Task Library_Delete_RefusedWhileNamedAndCascadesOtherwise()
    {
        var (tableId, characterId) = await SetupAsync();
        await Portal<PowerSourceCutOffSetter>().ExecuteAsync(tableId, "solara", true, 0L);
        await Portal<CharacterSourceCutOffSetter>().ExecuteAsync(tableId, characterId, "solara", true, 0L);
        var template = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Holy symbol", ItemType = ItemType.Miscellaneous, IsActive = true,
            Pools = [new() { Kind = ItemPoolKinds.Charges, Max = 3, Recharge = ItemPoolRecharge.OverTime, RechargeAmount = 1, RechargeSeconds = 86_400, RechargeSource = "solara" }]
        });

        var ex = await Assert.ThrowsAsync<DataPortalException>(() => Portal<PowerSourceEdit>().DeleteAsync("solara"));
        StringAssert.Contains(ex.BusinessExceptionMessage, "Holy symbol");

        template.Pools = [];
        await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(template);
        await Portal<PowerSourceEdit>().DeleteAsync("solara");

        Assert.IsNull(await Services!.GetRequiredService<IPowerSourceDal>().GetSourceAsync("solara"));
        Assert.IsFalse((await Tables.GetTableAsync(tableId)).Sources.ContainsKey("solara"));
        Assert.AreEqual(0, (await Portal<CharacterEdit>().FetchAsync(characterId)).SourceCutOffs("solara").Count);
    }

    // ----- at a table -----

    [TestMethod]
    public async Task StateSetter_LimitKeptByTableSaveAndShownToTheCharacter()
    {
        var (tableId, characterId) = await SetupAsync();
        await Portal<PowerSourceStateSetter>().ExecuteAsync(tableId, "solara", 10, 4, 1, 600);

        var table = await Portal<TableEdit>().FetchAsync(tableId);
        Assert.AreEqual(4, PowerSources.Current(table.Source("solara"), table.CurrentTimeSeconds));
        table.Name = "The Temple";
        table = await table.SaveAsync();
        Assert.AreEqual(10, (await Tables.GetTableAsync(tableId)).Sources["solara"].Max, "a table save keeps it");

        var character = await Portal<CharacterEdit>().FetchAsync(characterId);
        Assert.AreEqual(10, character.TableSource("solara")!.Max);
        StringAssert.Contains(character.SourceSpendRefusal("solara", "Solara", 5), "only 4");

        // Unlimited again: nothing left to keep
        await Portal<PowerSourceStateSetter>().ExecuteAsync(tableId, "solara", PowerSourceStateSetter.Unlimited, 0, 0, 0);
        Assert.IsFalse((await Tables.GetTableAsync(tableId)).Sources.ContainsKey("solara"));
    }

    [TestMethod]
    public async Task StateSetter_UnknownSourceOrBadLimit_Refused()
    {
        var (tableId, _) = await SetupAsync();
        await Assert.ThrowsAsync<DataPortalException>(() => Portal<PowerSourceStateSetter>().ExecuteAsync(tableId, "nowhere", 10, 4, 0, 0));
        await Assert.ThrowsAsync<DataPortalException>(() => Portal<PowerSourceStateSetter>().ExecuteAsync(tableId, "solara", 10, 11, 0, 0));
    }

    [TestMethod]
    public async Task CutOffSetter_ForAnHour_ThenOverOnTheTablesClock()
    {
        var (tableId, characterId) = await SetupAsync();
        await Portal<PowerSourceCutOffSetter>().ExecuteAsync(tableId, "solara", true, Hour);

        Assert.IsTrue((await Portal<CharacterEdit>().FetchAsync(characterId)).IsCutOffFrom("solara"));
        await AdvanceTableAsync(tableId, Hour);
        var table = await Tables.GetTableAsync(tableId);
        Assert.IsNull(table.Sources["solara"].Outages.At(CharacterChronicle.TableTime(table)));
    }

    [TestMethod]
    public async Task CutOffSetter_RestoreEndsIt()
    {
        var (tableId, characterId) = await SetupAsync();
        await Portal<PowerSourceCutOffSetter>().ExecuteAsync(tableId, "solara", true, 0L);
        await AdvanceTableAsync(tableId, Hour);
        await Portal<PowerSourceCutOffSetter>().ExecuteAsync(tableId, "solara", false, 0L);

        var state = (await Tables.GetTableAsync(tableId)).Sources["solara"];
        Assert.AreEqual(Start + Hour, state.Outages.Single().Until);
    }

    [TestMethod]
    public async Task CharacterCutOff_OnlyThatCharacterAndSavedWithIt()
    {
        var (tableId, characterId) = await SetupAsync();
        await Portal<CharacterSourceCutOffSetter>().ExecuteAsync(tableId, characterId, "solara", true, 0L);

        var character = await Portal<CharacterEdit>().FetchAsync(characterId);
        Assert.IsTrue(character.IsCutOffFrom("solara"));
        StringAssert.Contains(character.SourceSpendRefusal("solara", "Solara", 1), "from this character");
        Assert.IsNull(PowerSources.CutOffAt((await Tables.GetTableAsync(tableId)).Sources.GetValueOrDefault("solara")?.Outages, null, Start),
            "the table's isn't touched");

        // A save of the character keeps it (clone on save)
        character.Name = "Brother Tam the Fallen";
        character = await character.SaveAsync();
        Assert.IsTrue(character.IsCutOffFrom("solara"));

        await Portal<CharacterSourceCutOffSetter>().ExecuteAsync(tableId, characterId, "solara", false, 0L);
        Assert.IsFalse((await Portal<CharacterEdit>().FetchAsync(characterId)).IsCutOffFrom("solara"));
    }

    [TestMethod]
    public async Task ItemPools_Of_UsesTheTablesOutages()
    {
        var (tableId, characterId) = await SetupAsync();
        var battery = new ItemPoolDefinition
        {
            Kind = ItemPoolKinds.Battery, Max = 10, Recharge = ItemPoolRecharge.OverTime,
            RechargeAmount = 1, RechargeSeconds = 600, RechargeSource = "solara"
        };
        var template = new ItemTemplate { Name = "Relic", Pools = [battery] };
        var item = new CharacterItem { Pools = new() { [ItemPoolKinds.Battery] = ItemPools.Level(0, Start) } };
        await Portal<PowerSourceCutOffSetter>().ExecuteAsync(tableId, "solara", true, Hour);

        var character = await Portal<CharacterEdit>().FetchAsync(characterId);
        character.CurrentGameTimeSeconds = Start + Hour + 1800;
        Assert.AreEqual(3, ItemPools.Of(item, template, character).Single().Current);
    }

    // ----- review fixes -----

    [TestMethod]
    public async Task TableSource_CharacterClockBehind_ReadOnTheSameMoment()
    {
        var (tableId, characterId) = await SetupAsync();
        // The table moves on an hour while the character's clock stays behind (it's synced as time passes)
        await AdvanceTableAsync(tableId, Hour);
        await Portal<PowerSourceCutOffSetter>().ExecuteAsync(tableId, "solara", true, 600L);

        var character = await Portal<CharacterEdit>().FetchAsync(characterId);
        Assert.AreEqual(Start, character.CurrentGameTimeSeconds, "the character's clock lags");
        Assert.IsTrue(character.IsCutOffFrom("solara"), "cut off now at the table is cut off now for the character");
        StringAssert.Contains(character.SourceSpendRefusal("solara", "Solara", 1), "cut off here");
        Assert.AreEqual(Start, character.TableSource("solara")!.Outages.Single().From);
    }

    [TestMethod]
    public async Task Library_SaveAfterDeletedElsewhere_NotFoundNotRecreated()
    {
        InitServices(seedData: false);
        var source = await SourceAsync("grid", "City grid");
        await Portal<PowerSourceEdit>().DeleteAsync("grid");

        source.Description = "Brownouts at night";
        await Assert.ThrowsAsync<DataPortalException>(() => source.SaveAsync());
        Assert.IsNull(await Services!.GetRequiredService<IPowerSourceDal>().GetSourceAsync("grid"));
    }

    [TestMethod]
    public async Task Library_DeleteCascade_StaleCharacterCopyCantSaveItBack()
    {
        var (tableId, characterId) = await SetupAsync();
        await Portal<CharacterSourceCutOffSetter>().ExecuteAsync(tableId, characterId, "solara", true, 0L);
        var stale = await Portal<CharacterEdit>().FetchAsync(characterId);

        await Portal<PowerSourceEdit>().DeleteAsync("solara");

        stale.Name = "Brother Tam the Elder";
        await Assert.ThrowsAsync<DataPortalException>(() => stale.SaveAsync());
        Assert.AreEqual(0, (await Portal<CharacterEdit>().FetchAsync(characterId)).SourceCutOffs("solara").Count);
    }

    [DataTestMethod]
    [DataRow(30L, "30 s")]
    [DataRow(600L, "10 min")]
    [DataRow(9_000L, "2 h 30 min")]
    [DataRow(90_000L, "1 d 1 h")]
    [DataRow(86_400L, "1 d")]
    public void DescribeSeconds_LargestUnitThenTheRest(long seconds, string expected)
    {
        Assert.AreEqual(expected, PowerSources.DescribeSeconds(seconds));
    }
}
