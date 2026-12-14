using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.GamePlay;
using GameMechanics.Items;
using GameMechanics.Messaging.InMemory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Pools on items (design/POWERS.md "Built (stage 2c)"): a template's pools (a light's fuel, a battery, an
/// enchantment's charges), what each item holds (none stored: full), over-time recharge worked out from the
/// character's clock, and the GM's <see cref="ItemPoolSetter"/>. A light's fuel is the fuel pool (its burning:
/// MapCarriedLightTests).
/// </summary>
[TestClass]
public class ItemPoolTests : TestBase
{
    private const long Start = 1_000_000;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private ICharacterItemDal ItemDal => Services!.GetRequiredService<ICharacterItemDal>();
    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();

    private static ItemPoolDefinition Battery(int max, int rechargeAmount = 0, int rechargeSeconds = 0) => new()
    {
        Kind = ItemPoolKinds.Battery, Max = max,
        Recharge = rechargeSeconds > 0 ? ItemPoolRecharge.OverTime : ItemPoolRecharge.Never,
        RechargeAmount = rechargeAmount, RechargeSeconds = rechargeSeconds
    };

    /// <summary>A table (game time <see cref="Start"/>) with a character at it; the character's item has the template's pools.</summary>
    private async Task<(Guid TableId, int CharacterId, CharacterItem Item)> SetupAsync(params ItemPoolDefinition[] pools)
    {
        InitServices(seedData: false);
        var character = Portal<CharacterEdit>().Create(42);
        character.Name = "Alia";
        character.CurrentGameTimeSeconds = Start;
        var characterId = (await character.SaveAsync()).Id;

        var tables = Services!.GetRequiredService<ITableDal>();
        var table = tables.GetBlank();
        table.Name = "Keep";
        table.GameMasterId = 42;
        table.Status = TableStatus.Active;
        table.StartTimeSeconds = Start;
        table = await tables.SaveTableAsync(table);
        await tables.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = characterId, PlayerId = 42 });

        var template = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Cyber arm", ItemType = ItemType.Implant, IsActive = true, Pools = pools.ToList()
        });
        var item = await ItemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = characterId
        });
        return (table.Id, characterId, item);
    }

    [TestMethod]
    public void Current_NoLevel_Full()
    {
        Assert.AreEqual(5, ItemPools.Current(new CharacterItem(), Battery(5), Start));
    }

    [TestMethod]
    [DataRow(0L, 1L)]
    [DataRow(3599L, 1L)]
    [DataRow(3600L, 3L)]
    [DataRow(7200L, 5L)]
    [DataRow(36000L, 5L)]
    public void Current_OverTime_FillsByItsRateUpToFull(long elapsed, long expected)
    {
        var item = new CharacterItem();
        item.Pools[ItemPoolKinds.Battery] = new ItemPoolLevel { Current = 1, AsOfSeconds = Start };

        Assert.AreEqual(expected, ItemPools.Current(item, Battery(5, rechargeAmount: 2, rechargeSeconds: 3600), Start + elapsed));
    }

    [TestMethod]
    public void Current_NoRecharge_StaysWhereItWas()
    {
        var item = new CharacterItem();
        item.Pools[ItemPoolKinds.Battery] = new ItemPoolLevel { Current = 1, AsOfSeconds = Start };

        Assert.AreEqual(1, ItemPools.Current(item, Battery(5), Start + 999_999));
    }

    [TestMethod]
    public void Current_StoredPastFull_ReadsFullButFuelMayPassIt()
    {
        var item = new CharacterItem();
        item.Pools[ItemPoolKinds.Battery] = new ItemPoolLevel { Current = 8 };
        item.Pools[ItemPoolKinds.Fuel] = new ItemPoolLevel { Current = 900 };

        Assert.AreEqual(5, ItemPools.Current(item, Battery(5), Start), "the template's full amount was lowered since");
        Assert.AreEqual(900, ItemPools.Current(item, new ItemPoolDefinition { Kind = ItemPoolKinds.Fuel, Max = 600 }, Start));
    }

    [TestMethod]
    public void Refusal_BadPools_Refused()
    {
        Assert.IsNull(ItemPools.Refusal([Battery(5), new ItemPoolDefinition { Kind = ItemPoolKinds.Charges, Max = 3 }]));
        StringAssert.Contains(ItemPools.Refusal([new ItemPoolDefinition { Kind = "", Max = 3 }]), "needs a kind");
        StringAssert.Contains(ItemPools.Refusal([Battery(5), Battery(3)]), "one per kind");
        StringAssert.Contains(ItemPools.Refusal([Battery(0)]), "holds 1 to");
        StringAssert.Contains(ItemPools.Refusal([new ItemPoolDefinition { Kind = ItemPoolKinds.Battery, Max = 5, Recharge = ItemPoolRecharge.OverTime }]),
            "how much and how often");
        StringAssert.Contains(ItemPools.Refusal([new ItemPoolDefinition { Kind = "a\"b", Max = 5 }]), "quotes");
    }

    [TestMethod]
    public async Task ItemPoolSetter_Battery_SetAsOfTheCharactersClockAndRechargesFromThere()
    {
        var (tableId, characterId, item) = await SetupAsync(Battery(5, rechargeAmount: 1, rechargeSeconds: 600));

        await Portal<ItemPoolSetter>().ExecuteAsync(tableId, characterId, item.Id, ItemPoolKinds.Battery, 2);

        var stored = await ItemDal.GetItemAsync(item.Id);
        Assert.AreEqual(2, stored.Pools[ItemPoolKinds.Battery].Current);
        Assert.AreEqual(Start, stored.Pools[ItemPoolKinds.Battery].AsOfSeconds);
        var character = await Portal<CharacterEdit>().FetchAsync(characterId);
        Assert.AreEqual(2, ItemPools.Of(stored, stored.Template, character).Single().Current);
        character.CurrentGameTimeSeconds = Start + 1200;
        Assert.AreEqual(4, ItemPools.Of(stored, stored.Template, character).Single().Current, "two 10-minute recharges");
    }

    [TestMethod]
    public async Task ItemPoolSetter_PastFullOrNoSuchPool_Refused()
    {
        var (tableId, characterId, item) = await SetupAsync(Battery(5));

        var past = await Assert.ThrowsAsync<DataPortalException>(() =>
            Portal<ItemPoolSetter>().ExecuteAsync(tableId, characterId, item.Id, ItemPoolKinds.Battery, 6));
        StringAssert.Contains(past.BusinessExceptionMessage, "holds 0 to 5");
        var none = await Assert.ThrowsAsync<DataPortalException>(() =>
            Portal<ItemPoolSetter>().ExecuteAsync(tableId, characterId, item.Id, ItemPoolKinds.Charges, 1));
        StringAssert.Contains(none.BusinessExceptionMessage, "no charges pool");
    }

    [TestMethod]
    public async Task SetPoolLevel_OnePool_TheOthersKept()
    {
        var (_, _, item) = await SetupAsync(Battery(5), new ItemPoolDefinition { Kind = ItemPoolKinds.Fuel, Max = 600 });
        await ItemDal.SetPoolLevelAsync(item.Id, ItemPoolKinds.Fuel, new ItemPoolLevel { Current = 120 });

        await ItemDal.SetPoolLevelAsync(item.Id, ItemPoolKinds.Battery, new ItemPoolLevel { Current = 3, AsOfSeconds = Start });

        var stored = await ItemDal.GetItemAsync(item.Id);
        Assert.AreEqual(120, stored.BurnSeconds, "the fuel stays");
        Assert.AreEqual(3, stored.Pools[ItemPoolKinds.Battery].Current);

        await ItemDal.SetPoolLevelAsync(item.Id, ItemPoolKinds.Battery, null);
        stored = await ItemDal.GetItemAsync(item.Id);
        Assert.IsFalse(stored.Pools.ContainsKey(ItemPoolKinds.Battery), "no level: full");
        Assert.AreEqual(120, stored.BurnSeconds);
    }

    [TestMethod]
    public async Task CharacterItemEdit_Save_KeepsTheStoredPools()
    {
        var (_, _, item) = await SetupAsync(Battery(5));
        await ItemDal.SetPoolLevelAsync(item.Id, ItemPoolKinds.Battery, new ItemPoolLevel { Current = 2, AsOfSeconds = Start });
        var edit = await Portal<CharacterItemEdit>().FetchAsync(item.Id);

        edit.CustomName = "Old faithful";
        edit = await edit.SaveAsync();

        var stored = await ItemDal.GetItemAsync(item.Id);
        Assert.AreEqual("Old faithful", stored.CustomName);
        Assert.AreEqual(2, stored.Pools[ItemPoolKinds.Battery].Current);
    }

    [TestMethod]
    public async Task ItemTemplateEdit_PoolsAndBurnTime_SavedTogetherAndReadApart()
    {
        InitServices(seedData: false);
        var template = await Portal<ItemTemplateEdit>().CreateAsync();
        template.Name = "Charged wand";
        template.ItemType = ItemType.Jewelry;
        template.SetPools([new ItemPoolDefinition { Kind = " Charges ", Max = 7 }, Battery(3, 1, 3600)]);
        Assert.IsTrue(template.IsValid, string.Join("; ", template.BrokenRulesCollection.Select(r => r.Description)));

        template = await template.SaveAsync();
        var fetched = await Portal<ItemTemplateEdit>().FetchAsync(template.Id);

        var pools = fetched.GetPools();
        Assert.AreEqual(2, pools.Count);
        Assert.AreEqual(ItemPoolKinds.Charges, pools[0].Kind, "trimmed and lower case");
        Assert.AreEqual((ItemPoolRecharge.OverTime, 1, 3600), (pools[1].Recharge, pools[1].RechargeAmount, pools[1].RechargeSeconds));
        var dto = await Services!.GetRequiredService<IItemTemplateDal>().GetTemplateAsync(template.Id);
        Assert.AreEqual(2, dto.Pools.Count);
        Assert.IsNull(dto.BurnSeconds, "no burn time: no fuel pool");
    }

    [TestMethod]
    public async Task ItemTemplateEdit_DuplicateKind_Broken()
    {
        InitServices(seedData: false);
        var template = await Portal<ItemTemplateEdit>().CreateAsync();
        template.Name = "Wand";

        template.SetPools([Battery(3), Battery(4)]);

        Assert.IsTrue(template.BrokenRulesCollection.Any(r => r.Description.Contains("one per kind")));
    }
}
