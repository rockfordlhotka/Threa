using System;
using System.Threading.Tasks;
using Csla;
using GameMechanics.GamePlay;
using GameMechanics.Items;
using GameMechanics.Player;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// The authorization rules on the business objects (GameMechanics/Security): players reach only
/// their own characters, game masters reach every character, an NPC agent reads its table and
/// changes only its NPCs, and nobody acts as someone else.
/// </summary>
[TestClass]
public class AuthorizationTests : TestBase
{
    private const int Alice = 101, Bob = 102, Gm = 42;

    private sealed record World(int AliceCharacter, int BobCharacter, int Npc, Guid TableId, Guid OtherTableId);

    /// <summary>Alice's and Bob's characters; Alice's and an NPC at the GM's table; another table.</summary>
    private async Task<World> SetupAsync()
    {
        InitServices(seedData: false);
        _ = Services!.GetRequiredService<IPlayerDal>(); // creates the Players table the table queries join
        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var alice = portal.Create(Alice); alice.Name = "Alice's"; alice = await alice.SaveAsync();
        var bob = portal.Create(Bob); bob.Name = "Bob's"; bob = await bob.SaveAsync();
        var npc = portal.Create(Gm); npc.Name = "Goblin"; npc.IsNpc = true; npc = await npc.SaveAsync();

        var tableDal = Services!.GetRequiredService<ITableDal>();
        var table = await tableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        var other = await tableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Elsewhere", GameMasterId = 77, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        foreach (var (id, playerId) in new[] { (alice.Id, Alice), (npc.Id, Gm) })
            await tableDal.AddCharacterToTableAsync(new TableCharacter
            {
                TableId = table.Id, CharacterId = id, PlayerId = playerId, JoinedAt = DateTime.UtcNow
            });
        return new World(alice.Id, bob.Id, npc.Id, table.Id, other.Id);
    }

    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();

    /// <summary>The call is refused by an authorization rule (not some other failure).</summary>
    private static Task Denied(Func<Task> action) => Assert.ThrowsAsync<Csla.Security.SecurityException>(action);

    #region Characters

    [TestMethod]
    public async Task Player_OwnCharacter_FetchAndSave()
    {
        var w = await SetupAsync();
        SignIn(Alice, Roles.Player);

        var mine = await Portal<CharacterEdit>().FetchAsync(w.AliceCharacter);
        mine.Notes = "mine";
        mine = await mine.SaveAsync();

        Assert.AreEqual("mine", mine.Notes);
    }

    [TestMethod]
    public async Task Player_SomeoneElsesCharacter_FetchDeleteAndCreateRefused()
    {
        var w = await SetupAsync();
        SignIn(Alice, Roles.Player);

        await Denied(() => Portal<CharacterEdit>().FetchAsync(w.BobCharacter));
        await Denied(() => Portal<CharacterEdit>().DeleteAsync(w.BobCharacter));
        await Denied(() => Portal<CharacterEdit>().CreateAsync(Bob));
        await Denied(() => Portal<CharacterNarrativeUpdater>().ExecuteAsync(w.BobCharacter, NarrativeField.Notes, "hacked"));
    }

    [TestMethod]
    public async Task Player_SavingSomeoneElsesLoadedCharacter_Refused()
    {
        // Loaded by a GM, then saved by a player (e.g. a stale object handed to the wrong page)
        var w = await SetupAsync();
        var bobs = await Portal<CharacterEdit>().FetchAsync(w.BobCharacter);
        SignIn(Alice, Roles.Player);

        bobs.Notes = "hacked";
        await Denied(() => bobs.SaveAsync());
        Assert.IsFalse(bobs.IsSavable, "The edit rule shows in IsSavable too");
    }

    [TestMethod]
    public async Task GameMaster_AnyCharacter_FetchAndSave()
    {
        var w = await SetupAsync();
        SignIn(Gm + 1, Roles.GameMaster);

        var bobs = await Portal<CharacterEdit>().FetchAsync(w.BobCharacter);
        bobs.Notes = "awarded XP";
        _ = await bobs.SaveAsync();
        var template = await Portal<CharacterEdit>().CreateAsync(0);
        Assert.AreEqual(0, template.PlayerId, "GMs create NPCs and templates for nobody");
    }

    [TestMethod]
    public async Task Anonymous_Characters_Refused()
    {
        var w = await SetupAsync();
        SignOut();

        await Denied(() => Portal<CharacterEdit>().FetchAsync(w.AliceCharacter));
    }

    #endregion

    #region NPC agent

    [TestMethod]
    public async Task Agent_ItsTable_ReadsAndEditsItsNpcsOnly()
    {
        var w = await SetupAsync();
        SignInAsAgent(w.TableId);

        var pc = await Portal<CharacterEdit>().FetchAsync(w.AliceCharacter);   // observe a player character
        var npc = await Portal<CharacterEdit>().FetchAsync(w.Npc);
        npc.Notes = "agent was here";
        _ = await npc.SaveAsync();
        _ = await Portal<TableEdit>().FetchAsync(w.TableId);
        _ = await Portal<TableCharacterList>().FetchAsync(w.TableId);

        pc.Notes = "agent was here";
        await Denied(() => pc.SaveAsync());
    }

    [TestMethod]
    public async Task Agent_NpcAlsoAtAnotherTable_StillEditsIt()
    {
        // The edit rule checks every table the NPC is at, not just one of them
        var w = await SetupAsync();
        await Services!.GetRequiredService<ITableDal>().AddCharacterToTableAsync(new TableCharacter
        {
            TableId = w.OtherTableId, CharacterId = w.Npc, PlayerId = Gm, JoinedAt = DateTime.UtcNow
        });
        SignInAsAgent(w.OtherTableId);

        var npc = await Portal<CharacterEdit>().FetchAsync(w.Npc);
        npc.Notes = "second table's agent";
        _ = await npc.SaveAsync();
    }

    [TestMethod]
    public async Task Agent_OtherTablesAndCharacters_Refused()
    {
        var w = await SetupAsync();
        SignInAsAgent(w.TableId);

        await Denied(() => Portal<CharacterEdit>().FetchAsync(w.BobCharacter));
        await Denied(() => Portal<TableEdit>().FetchAsync(w.OtherTableId));
        await Denied(() => Portal<TableCharacterList>().FetchAsync(w.OtherTableId));
    }

    #endregion

    #region Tables

    [TestMethod]
    public async Task Player_TableTheyPlayAt_ReadButNotChange()
    {
        var w = await SetupAsync();
        SignIn(Alice, Roles.Player);

        var table = await Portal<TableEdit>().FetchAsync(w.TableId);
        _ = await Portal<TableCharacterList>().FetchAsync(w.TableId);
        table.Name = "Mine now";
        await Denied(() => table.SaveAsync());
    }

    [TestMethod]
    public async Task Player_TableTheyDontPlayAt_Refused()
    {
        var w = await SetupAsync();
        SignIn(Bob, Roles.Player);

        await Denied(() => Portal<TableEdit>().FetchAsync(w.TableId));
        await Denied(() => Portal<TableCharacterList>().FetchAsync(w.TableId));
    }

    [TestMethod]
    public async Task GameMaster_SomeoneElsesTable_ReadButNotChange()
    {
        var w = await SetupAsync();
        SignIn(Gm + 1, Roles.GameMaster);

        var table = await Portal<TableEdit>().FetchAsync(w.TableId);
        table.Name = "Mine now";
        await Denied(() => table.SaveAsync());
        await Denied(() => Portal<PendingRequestCountFetcher>().ExecuteAsync(w.TableId));
    }

    #endregion

    #region Acting as someone else

    [TestMethod]
    public async Task Player_ActingAsAnotherPlayer_Refused()
    {
        var w = await SetupAsync();
        SignIn(Alice, Roles.Player);

        await Denied(() => Portal<CharacterList>().FetchAsync(Bob));
        await Denied(() => Portal<PlayerEdit>().FetchAsync(Bob));
        await Denied(() => Portal<TableCharacterAttacher>().ExecuteAsync(w.BobCharacter, w.TableId, Bob));
        await Denied(() => Portal<JoinRequestProcessor>().ExecuteAsync(Guid.NewGuid(), true, Gm));
        _ = await Portal<CharacterList>().FetchAsync(Alice);
    }

    [TestMethod]
    public async Task Player_GmAndAdminTools_Refused()
    {
        await SetupAsync();
        SignIn(Alice, Roles.Player);

        await Denied(() => Portal<ItemTemplateEdit>().CreateAsync());
        await Denied(() => Portal<AdminUserList>().FetchAsync());
        await Denied(() => Portal<TableEdit>().CreateAsync());
    }

    #endregion
}
