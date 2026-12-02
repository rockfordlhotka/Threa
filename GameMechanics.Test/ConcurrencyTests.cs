using Csla;
using GameMechanics.Agents;
using GameMechanics.GamePlay;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Threading.Tasks;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Optimistic concurrency: a character or table saved from a copy loaded before someone else's
/// save is refused instead of overwriting that save.
/// </summary>
[TestClass]
public class ConcurrencyTests : TestBase
{
    // ---- DAL ----

    [TestMethod]
    public async Task SaveCharacterAsync_StaleCopy_ThrowsConcurrencyAndKeepsNewerSave()
    {
        InitServices(seedData: false);
        var dal = Services!.GetRequiredService<ICharacterDal>();
        var created = await dal.SaveCharacterAsync(new Character { PlayerId = 1, Name = "Thorn" });
        Assert.AreEqual(1, created.Version);
        var first = await dal.GetCharacterAsync(created.Id);
        var second = await dal.GetCharacterAsync(created.Id);

        first.Notes = "first";
        await dal.SaveCharacterAsync(first);
        Assert.AreEqual(2, first.Version, "a save returns the new version");

        second.Notes = "second";
        var ex = await Assert.ThrowsExactlyAsync<ConcurrencyException>(() => dal.SaveCharacterAsync(second));
        StringAssert.Contains(ex.Message, "Thorn");
        Assert.AreEqual("first", (await dal.GetCharacterAsync(created.Id)).Notes);
    }

    [TestMethod]
    public async Task SaveCharacterAsync_SavedTwiceFromReturnedCopy_Succeeds()
    {
        InitServices(seedData: false);
        var dal = Services!.GetRequiredService<ICharacterDal>();
        var character = await dal.SaveCharacterAsync(new Character { PlayerId = 1, Name = "Thorn" });

        character.Notes = "a";
        await dal.SaveCharacterAsync(character);
        character.Notes = "b";
        await dal.SaveCharacterAsync(character);

        var stored = await dal.GetCharacterAsync(character.Id);
        Assert.AreEqual("b", stored.Notes);
        Assert.AreEqual(3, stored.Version);
    }

    [TestMethod]
    public async Task SaveTableAsync_StaleCopy_ThrowsConcurrency()
    {
        InitServices(seedData: false);
        var dal = Services!.GetRequiredService<ITableDal>();
        var table = await dal.SaveTableAsync(new GameTable { Id = Guid.NewGuid(), Name = "Friday game", GameMasterId = 42 });
        var first = await dal.GetTableAsync(table.Id);
        var second = await dal.GetTableAsync(table.Id);

        first.Description = "first";
        await dal.SaveTableAsync(first);
        second.Description = "second";

        await Assert.ThrowsExactlyAsync<ConcurrencyException>(() => dal.SaveTableAsync(second));
        Assert.AreEqual("first", (await dal.GetTableAsync(table.Id)).Description);
    }

    // ---- Business objects ----

    [TestMethod]
    public async Task CharacterEditSave_StoredCharacterChangedSinceFetch_RefusedWithConcurrencyError()
    {
        InitServices();
        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var character = portal.Create(42);
        character.Name = "Thorn";
        character = await character.SaveAsync();
        var page = await portal.FetchAsync(character.Id);

        // Someone else saves the character (a command, the GM's modal, round processing)
        var other = await portal.FetchAsync(character.Id);
        other.Notes = "from the GM";
        other = await other.SaveAsync();

        page.Notes = "from the player";
        var ex = await Assert.ThrowsExactlyAsync<DataPortalException>(() => page.SaveAsync());
        Assert.IsInstanceOfType<ConcurrencyException>(ex.BusinessException);
        Assert.AreEqual("from the GM", (await portal.FetchAsync(character.Id)).Notes);
    }

    [TestMethod]
    public async Task CharacterEditSave_SavedRepeatedly_EachSaveCarriesTheNewVersion()
    {
        InitServices();
        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var character = portal.Create(42);
        character.Name = "Thorn";
        character = await character.SaveAsync();

        for (var i = 0; i < 3; i++)
        {
            character.Notes = $"save {i}";
            character = await character.SaveAsync();
        }

        Assert.AreEqual("save 2", (await portal.FetchAsync(character.Id)).Notes);
        Assert.AreEqual(4, character.Version);
    }

    [TestMethod]
    public async Task NarrativeCommand_AfterOwnerLoaded_OwnerReloadsAndSaves()
    {
        InitServices();
        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var character = portal.Create(42);
        character.Name = "Thorn";
        character = await character.SaveAsync();

        // The command changes the stored character; the owner reloads (ChangeAndReloadAsync)
        await Services!.GetRequiredService<IDataPortal<CharacterNarrativeUpdater>>()
            .ExecuteAsync(character.Id, NarrativeField.Notes, "from the command");
        character = await portal.FetchAsync(character.Id);
        character.Name = "Thorn the Bold";
        character = await character.SaveAsync();

        var stored = await portal.FetchAsync(character.Id);
        Assert.AreEqual("from the command", stored.Notes);
        Assert.AreEqual("Thorn the Bold", stored.Name);
    }

    [TestMethod]
    public async Task TableEditSave_AgentKeyIssuedSinceFetch_RefusedAndKeyKept()
    {
        InitServices();
        var portal = Services!.GetRequiredService<IDataPortal<TableEdit>>();
        var table = await portal.CreateAsync();
        table.Name = "Friday game";
        table = await portal.UpdateAsync(table);
        var gmPage = await portal.FetchAsync(table.Id);

        await ActivatorUtilities.CreateInstance<TableAgentKeyService>(Services!).CreateKeyAsync(table.Id);

        gmPage.Description = "stale edit";
        var ex = await Assert.ThrowsExactlyAsync<DataPortalException>(() => portal.UpdateAsync(gmPage));
        Assert.IsInstanceOfType<ConcurrencyException>(ex.BusinessException);
        Assert.IsNotNull((await Services!.GetRequiredService<ITableDal>().GetTableAsync(table.Id)).AgentKeyHash);

        var reloaded = await portal.FetchAsync(table.Id);
        reloaded.Description = "fresh edit";
        reloaded = await portal.UpdateAsync(reloaded);
        Assert.AreEqual("fresh edit", (await portal.FetchAsync(table.Id)).Description);
    }
}
