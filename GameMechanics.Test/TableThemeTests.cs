using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.GamePlay;
using GameMechanics.Player;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// A table's theme is the setting of every character at it (<see cref="TableThemeSetter"/>,
/// <see cref="TableSetting"/>), and switching it loses nobody's money: the wallet keeps both
/// settings' currencies and pages show the current one's (<see cref="CharacterEdit.CurrentWallet"/>).
/// </summary>
[TestClass]
public class TableThemeTests : TestBase
{
    private const int Alice = 101, Gm = 42;

    private sealed record World(int AliceCharacter, int Elsewhere, Guid TableId);

    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();
    private Task<CharacterEdit> LoadAsync(int id) => Portal<CharacterEdit>().FetchAsync(id);

    /// <summary>Alice's fantasy character with 7 gold at the GM's fantasy table; another character not at it.</summary>
    private async Task<World> SetupAsync()
    {
        InitServices(seedData: false);
        _ = Services!.GetRequiredService<IPlayerDal>();
        var portal = Portal<CharacterEdit>();
        var alice = portal.Create(Alice);
        alice.Name = "Alice's";
        alice.Setting = GameSettings.Fantasy;
        alice.Wallet.SetAmount(FantasyGold, 7);
        alice = await alice.SaveAsync();
        var elsewhere = portal.Create(Alice); elsewhere.Name = "Elsewhere"; elsewhere = await elsewhere.SaveAsync();

        var tableDal = Services!.GetRequiredService<ITableDal>();
        var table = await tableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        await tableDal.AddCharacterToTableAsync(new TableCharacter
        {
            TableId = table.Id, CharacterId = alice.Id, PlayerId = Alice, JoinedAt = DateTime.UtcNow
        });
        SignIn(Gm, Roles.GameMaster);
        return new World(alice.Id, elsewhere.Id, table.Id);
    }

    private static string FantasyGold => CurrencyProviderFactory.GetProvider(GameSettings.Fantasy).Denominations
        .Single(d => d.Code.Equals("gp", StringComparison.OrdinalIgnoreCase)).Code;

    [TestMethod]
    public async Task TableThemeSetter_ToSciFi_TableAndItsCharactersTakeIt()
    {
        var w = await SetupAsync();

        var result = await Portal<TableThemeSetter>().ExecuteAsync(w.TableId, GameSettings.SciFi);

        Assert.AreEqual(1, result.CharactersChanged);
        Assert.AreEqual(GameSettings.SciFi, (await Services!.GetRequiredService<ITableDal>().GetTableAsync(w.TableId)).Theme);
        Assert.AreEqual(GameSettings.SciFi, (await LoadAsync(w.AliceCharacter)).Setting);
        Assert.AreEqual(GameSettings.Fantasy, (await LoadAsync(w.Elsewhere)).Setting, "Not at the table");
    }

    [TestMethod]
    public async Task TableThemeSetter_ThereAndBack_NoMoneyIsLost()
    {
        var w = await SetupAsync();
        var gold = FantasyGold;
        Assert.AreEqual(7, (await LoadAsync(w.AliceCharacter)).Wallet.GetAmount(gold));

        await Portal<TableThemeSetter>().ExecuteAsync(w.TableId, GameSettings.SciFi);
        var scifi = await LoadAsync(w.AliceCharacter);

        var sciFiCodes = CurrencyProviderFactory.GetProvider(GameSettings.SciFi).Denominations.Select(d => d.Code).ToList();
        CollectionAssert.AreEqual(sciFiCodes, scifi.CurrentWallet.Select(e => e.CurrencyCode).ToList(),
            "The pages show the sci-fi currencies");
        Assert.IsTrue(scifi.CurrentWallet.All(e => e.Amount == 0));
        Assert.AreEqual(7, scifi.Wallet.GetAmount(gold), "The gold is kept");
        Assert.IsFalse(scifi.IsDirty, "The new currencies were stored with the switch: loading doesn't change it");

        await Portal<TableThemeSetter>().ExecuteAsync(w.TableId, GameSettings.Fantasy);
        var back = await LoadAsync(w.AliceCharacter);

        Assert.AreEqual(GameSettings.Fantasy, back.Setting);
        Assert.AreEqual(7, back.CurrentWallet.Single(e => e.CurrencyCode == gold).Amount, "Switching back brings the gold back");
    }

    [TestMethod]
    public async Task TableThemeSetter_CoinsStillInTheLegacyFields_KeptThroughTheSwitch()
    {
        var w = await SetupAsync();
        // An older character: an empty stored wallet, its coins in the legacy fields
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var stored = await characterDal.GetCharacterAsync(w.AliceCharacter);
        stored.Wallet.Clear();
#pragma warning disable CS0612, CS0618 // the legacy fields are the point of the test
        stored.GoldCoins = 5;
#pragma warning restore CS0612, CS0618
        await characterDal.SaveCharacterAsync(stored);
        var gold = FantasyGold;

        await Portal<TableThemeSetter>().ExecuteAsync(w.TableId, GameSettings.SciFi);
        var scifi = await LoadAsync(w.AliceCharacter);
        Assert.AreEqual(5, scifi.Wallet.GetAmount(gold), "Migrated though the setting is sci-fi now");
        scifi.Name = "Alice's, saved in sci-fi";
        scifi = await scifi.SaveAsync(); // from here the stored wallet is read, not the legacy fields

        await Portal<TableThemeSetter>().ExecuteAsync(w.TableId, GameSettings.Fantasy);

        Assert.AreEqual(5, (await LoadAsync(w.AliceCharacter)).CurrentWallet.Single(e => e.CurrencyCode == gold).Amount);
    }

    [TestMethod]
    public async Task TableThemeSetter_PlayerOrAnotherTablesGm_Refused()
    {
        var w = await SetupAsync();

        foreach (var (who, role) in new[] { (Alice, Roles.Player), (Gm + 1, Roles.GameMaster) })
        {
            SignIn(who, role);
            await Assert.ThrowsAsync<Csla.Security.SecurityException>(
                () => Portal<TableThemeSetter>().ExecuteAsync(w.TableId, GameSettings.SciFi));
        }
        SignIn(Gm, Roles.GameMaster);
        Assert.AreEqual(GameSettings.Fantasy, (await LoadAsync(w.AliceCharacter)).Setting);
    }

    [TestMethod]
    public async Task TableThemeSetter_UnknownTheme_RefusedAndNothingChanges()
    {
        var w = await SetupAsync();

        await Assert.ThrowsAsync<DataPortalException>(() => Portal<TableThemeSetter>().ExecuteAsync(w.TableId, "steampunk"));

        Assert.AreEqual(GameSettings.Fantasy, (await Services!.GetRequiredService<ITableDal>().GetTableAsync(w.TableId)).Theme);
    }

    [TestMethod]
    public async Task Setting_ChangedInMemory_KeepsTheOldMoneyAndAddsTheNewCurrencies()
    {
        var w = await SetupAsync();
        var alice = await LoadAsync(w.AliceCharacter);
        var gold = FantasyGold;

        alice.Setting = GameSettings.SciFi;

        Assert.AreEqual(7, alice.Wallet.GetAmount(gold));
        Assert.AreEqual(CurrencyProviderFactory.GetProvider(GameSettings.SciFi).Denominations.Count(), alice.CurrentWallet.Count);
        Assert.IsFalse(alice.CurrentWallet.Any(e => e.CurrencyCode == gold));
    }

    [TestMethod]
    public async Task TableCharacterAttacher_SciFiTable_CharacterTakesItsTheme()
    {
        var w = await SetupAsync();
        var tableDal = Services!.GetRequiredService<ITableDal>();
        var scifiTable = await tableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Station", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.SciFi, Status = TableStatus.Active
        });

        var elsewhere = await LoadAsync(w.Elsewhere);
        elsewhere.Activate();
        elsewhere.Name = "Elsewhere, active"; // Activate alone doesn't make it dirty
        elsewhere = await elsewhere.SaveAsync();

        var attach = await Portal<TableCharacterAttacher>().ExecuteAsync(w.Elsewhere, scifiTable.Id, Alice);

        Assert.IsTrue(attach.Success, attach.ErrorMessage);
        Assert.AreEqual(GameSettings.SciFi, (await LoadAsync(w.Elsewhere)).Setting);
    }
}
