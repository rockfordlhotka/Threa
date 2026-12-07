using System;
using System.Linq;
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

    #region Effect templates

    private static EffectTemplateDto NewTemplate(string name) => new()
    {
        Name = name, EffectType = EffectType.Buff, Description = "", Tags = "", CreatedAt = DateTime.UtcNow
    };

    [TestMethod]
    public async Task GameMaster_CreateEffectTemplate_AlwaysANewUserTemplate()
    {
        await SetupAsync();
        var dal = Services!.GetRequiredService<IEffectTemplateDal>();
        var existing = await dal.SaveTemplateAsync(NewTemplate("Keep me"));
        SignIn(Gm, Roles.GameMaster);

        // An id and the system flag in the request can't overwrite or protect anything
        var request = NewTemplate("Haste");
        request.Id = existing.Id;
        request.IsSystem = true;
        var created = await Portal<EffectTemplateCreator>().ExecuteAsync(request);

        Assert.AreNotEqual(existing.Id, created.TemplateId);
        var stored = await dal.GetTemplateAsync(created.TemplateId);
        Assert.AreEqual("Haste", stored!.Name);
        Assert.IsFalse(stored.IsSystem);
        Assert.AreEqual("Keep me", (await dal.GetTemplateAsync(existing.Id))!.Name);
    }

    [TestMethod]
    public async Task Player_EffectTemplateCreateAndDelete_Refused()
    {
        await SetupAsync();
        var dal = Services!.GetRequiredService<IEffectTemplateDal>();
        var template = await dal.SaveTemplateAsync(NewTemplate("Bless"));
        SignIn(Alice, Roles.Player);

        await Denied(() => Portal<EffectTemplateCreator>().ExecuteAsync(NewTemplate("Mine")));
        await Denied(() => Portal<EffectTemplateDeleter>().ExecuteAsync(template.Id));

        Assert.IsTrue((await dal.GetTemplateAsync(template.Id))!.IsActive, "Still in the library (the delete is soft)");
        _ = await Portal<EffectTemplateList>().FetchAsync();
    }

    [TestMethod]
    public async Task GameMaster_DeleteEffectTemplate_UserTemplateGoesSystemTemplateRefused()
    {
        await SetupAsync();
        var dal = Services!.GetRequiredService<IEffectTemplateDal>();
        var user = await dal.SaveTemplateAsync(NewTemplate("Bless"));
        var system = NewTemplate("Stunned");
        system.IsSystem = true;
        system = await dal.SaveTemplateAsync(system);
        SignIn(Gm, Roles.GameMaster);

        await Portal<EffectTemplateDeleter>().ExecuteAsync(user.Id);
        await Assert.ThrowsAsync<DataPortalException>(() => Portal<EffectTemplateDeleter>().ExecuteAsync(system.Id));

        Assert.IsTrue((await dal.GetTemplateAsync(user.Id)) is null or { IsActive: false });
        Assert.IsTrue((await dal.GetTemplateAsync(system.Id))!.IsActive);
    }

    [TestMethod]
    public async Task GameMaster_UpdateEffectTemplate_ChangesItKeepsSystemAndCreatedAt()
    {
        await SetupAsync();
        var dal = Services!.GetRequiredService<IEffectTemplateDal>();
        var system = NewTemplate("Stunned");
        system.IsSystem = true;
        system.StateJson = "{\"ASModifier\":-4,\"BehaviorTags\":[\"condition\"]}";
        system = await dal.SaveTemplateAsync(system);
        var created = (await dal.GetTemplateAsync(system.Id))!.CreatedAt;
        SignIn(Gm, Roles.GameMaster);

        var change = NewTemplate("  Dazed  ");
        change.Id = system.Id;
        change.EffectType = EffectType.Condition;
        change.DurationType = DurationType.Rounds;
        change.DefaultDurationValue = 2;
        change.StateJson = "{\"ASModifier\":-2,\"BehaviorTags\":[\"condition\"]}";
        change.NextEffect = new NextEffect { Name = "Groggy", EffectType = EffectType.Debuff, DurationSeconds = 30 };
        change.IsSystem = false;
        change.IsActive = false;
        await Portal<EffectTemplateUpdater>().ExecuteAsync(change);

        var stored = (await dal.GetTemplateAsync(system.Id))!;
        Assert.AreEqual("Dazed", stored.Name);
        Assert.AreEqual(2, stored.DefaultDurationValue);
        Assert.AreEqual(change.StateJson, stored.StateJson);
        Assert.AreEqual("Groggy", stored.NextEffect?.Name);
        Assert.IsTrue(stored.IsSystem, "A change can't make a standard template deletable");
        Assert.IsTrue(stored.IsActive, "A change can't delete it");
        Assert.AreEqual(created, stored.CreatedAt);
    }

    [TestMethod]
    public async Task GameMaster_UpdateEffectTemplate_DeletedNamelessOrUnknownTypeRefused()
    {
        await SetupAsync();
        var dal = Services!.GetRequiredService<IEffectTemplateDal>();
        var gone = await dal.SaveTemplateAsync(NewTemplate("Gone"));
        await dal.DeleteTemplateAsync(gone.Id);
        var kept = await dal.SaveTemplateAsync(NewTemplate("Kept"));
        SignIn(Gm, Roles.GameMaster);

        var deleted = await Assert.ThrowsAsync<DataPortalException>(() => Portal<EffectTemplateUpdater>().ExecuteAsync(gone));
        Assert.AreEqual(EffectTemplateRules.TemplateGone, deleted.BusinessExceptionMessage);
        var nameless = NewTemplate(" ");
        nameless.Id = kept.Id;
        await Assert.ThrowsAsync<DataPortalException>(() => Portal<EffectTemplateUpdater>().ExecuteAsync(nameless));
        var unknownType = NewTemplate("Odd");
        unknownType.Id = kept.Id;
        unknownType.EffectType = (EffectType)99;
        var refused = await Assert.ThrowsAsync<DataPortalException>(() => Portal<EffectTemplateUpdater>().ExecuteAsync(unknownType));
        Assert.AreEqual(EffectTemplateRules.UnknownType, refused.BusinessExceptionMessage);
        var unknownDuration = NewTemplate("Odd");
        unknownDuration.DurationType = (DurationType)99;
        await Assert.ThrowsAsync<DataPortalException>(() => Portal<EffectTemplateCreator>().ExecuteAsync(unknownDuration));
        // A long name (an item effect's) is fine
        var longName = new string('x', 120);
        var created = await Portal<EffectTemplateCreator>().ExecuteAsync(NewTemplate(longName));
        Assert.AreEqual(longName, (await dal.GetTemplateAsync(created.TemplateId))!.Name);

        Assert.AreEqual("Kept", (await dal.GetTemplateAsync(kept.Id))!.Name);
        Assert.IsFalse((await dal.GetTemplateAsync(gone.Id))!.IsActive);
    }

    [TestMethod]
    public async Task Player_UpdateEffectTemplate_Refused()
    {
        await SetupAsync();
        var dal = Services!.GetRequiredService<IEffectTemplateDal>();
        var template = await dal.SaveTemplateAsync(NewTemplate("Bless"));
        SignIn(Alice, Roles.Player);

        var change = NewTemplate("Curse");
        change.Id = template.Id;
        await Denied(() => Portal<EffectTemplateUpdater>().ExecuteAsync(change));

        Assert.AreEqual("Bless", (await dal.GetTemplateAsync(template.Id))!.Name);
    }

    [TestMethod]
    public async Task Anonymous_EffectTemplates_Refused()
    {
        await SetupAsync();
        SignOut();

        await Denied(() => Portal<EffectTemplateList>().FetchAsync());
    }

    #endregion

    #region NPC lifecycle and GM notes

    [TestMethod]
    public async Task TableGameMaster_ArchiveNpc_ArchivedAndOffTheTable()
    {
        var w = await SetupAsync();
        SignIn(Gm, Roles.GameMaster);

        await Portal<NpcArchiver>().ExecuteAsync(w.Npc, w.TableId);

        var stored = await Services!.GetRequiredService<ICharacterDal>().GetCharacterAsync(w.Npc);
        Assert.IsTrue(stored.IsArchived);
        var roster = await Services!.GetRequiredService<ITableDal>().GetTableCharactersAsync(w.TableId);
        Assert.IsFalse(roster.Exists(tc => tc.CharacterId == w.Npc));
    }

    [TestMethod]
    public async Task ArchiveNpc_PlayerCharacter_RefusedAndUnchanged()
    {
        var w = await SetupAsync();
        SignIn(Gm, Roles.GameMaster);

        await Assert.ThrowsAsync<DataPortalException>(() => Portal<NpcArchiver>().ExecuteAsync(w.AliceCharacter, w.TableId));

        var stored = await Services!.GetRequiredService<ICharacterDal>().GetCharacterAsync(w.AliceCharacter);
        Assert.IsFalse(stored.IsArchived);
        var roster = await Services!.GetRequiredService<ITableDal>().GetTableCharactersAsync(w.TableId);
        Assert.IsTrue(roster.Exists(tc => tc.CharacterId == w.AliceCharacter));
    }

    [TestMethod]
    public async Task NpcLifecycleAndGmNotes_NotTheTablesGameMaster_Refused()
    {
        var w = await SetupAsync();

        SignIn(Alice, Roles.Player);
        await Denied(() => Portal<NpcArchiver>().ExecuteAsync(w.Npc, w.TableId));
        await Denied(() => Portal<GmNotesUpdater>().ExecuteAsync(w.TableId, w.AliceCharacter, "mine now"));

        // Another game master: GM tools in general, but not someone else's table
        SignIn(Gm + 1, Roles.GameMaster);
        await Denied(() => Portal<NpcArchiver>().ExecuteAsync(w.Npc, w.TableId));
        await Denied(() => Portal<NpcRestorer>().ExecuteAsync(w.Npc, w.TableId));
        await Denied(() => Portal<GmNotesUpdater>().ExecuteAsync(w.TableId, w.AliceCharacter, "mine now"));

        var notes = await Services!.GetRequiredService<ITableDal>().GetGmNotesAsync(w.TableId, w.AliceCharacter);
        Assert.IsNull(notes);
    }

    [TestMethod]
    public async Task TableGameMaster_RestoreArchivedNpc_HiddenAndAtTheTable()
    {
        var w = await SetupAsync();
        SignIn(Gm, Roles.GameMaster);
        await Portal<NpcArchiver>().ExecuteAsync(w.Npc, w.TableId);
        var npc = await Portal<CharacterEdit>().FetchAsync(w.Npc);
        npc.VisibleToPlayers = true;
        npc = await npc.SaveAsync();

        await Portal<NpcRestorer>().ExecuteAsync(w.Npc, w.TableId);

        var stored = await Services!.GetRequiredService<ICharacterDal>().GetCharacterAsync(w.Npc);
        Assert.IsFalse(stored.IsArchived);
        Assert.IsFalse(stored.VisibleToPlayers, "Restored NPCs come back hidden");
        var roster = await Services!.GetRequiredService<ITableDal>().GetTableCharactersAsync(w.TableId);
        Assert.AreEqual(1, roster.FindAll(tc => tc.CharacterId == w.Npc).Count);
    }

    [TestMethod]
    public async Task RestoreNpc_NotArchived_Refused()
    {
        var w = await SetupAsync();
        SignIn(Gm, Roles.GameMaster);

        await Assert.ThrowsAsync<DataPortalException>(() => Portal<NpcRestorer>().ExecuteAsync(w.Npc, w.TableId));
    }

    [TestMethod]
    public async Task TableGameMaster_GmNotes_Saved()
    {
        var w = await SetupAsync();
        SignIn(Gm, Roles.GameMaster);

        await Portal<GmNotesUpdater>().ExecuteAsync(w.TableId, w.AliceCharacter, "owes the guild");

        var notes = await Services!.GetRequiredService<ITableDal>().GetGmNotesAsync(w.TableId, w.AliceCharacter);
        Assert.AreEqual("owes the guild", notes);
    }

    [TestMethod]
    public async Task GmNotes_CharacterNotAtTheTable_RefusedWithAReadableMessage()
    {
        var w = await SetupAsync();
        SignIn(Gm, Roles.GameMaster);

        var ex = await Assert.ThrowsAsync<DataPortalException>(() => Portal<GmNotesUpdater>().ExecuteAsync(w.TableId, w.BobCharacter, "who?"));

        Assert.AreEqual("This character is no longer at the table.", ex.BusinessExceptionMessage);
    }

    [TestMethod]
    public async Task GmNotesInfo_TheTablesGameMasterOnly()
    {
        var w = await SetupAsync();
        SignIn(Gm, Roles.GameMaster);
        await Portal<GmNotesUpdater>().ExecuteAsync(w.TableId, w.AliceCharacter, "owes the guild");

        Assert.AreEqual("owes the guild", (await Portal<GmNotesInfo>().FetchAsync(w.TableId, w.AliceCharacter)).Notes);

        // The player whose character it is, and a game master of another table
        SignIn(Alice, Roles.Player);
        await Denied(() => Portal<GmNotesInfo>().FetchAsync(w.TableId, w.AliceCharacter));
        SignIn(Gm + 1, Roles.GameMaster);
        await Denied(() => Portal<GmNotesInfo>().FetchAsync(w.TableId, w.AliceCharacter));
    }

    [TestMethod]
    public async Task ArchivedNpcList_StaffOnly_ListsArchivedNpcs()
    {
        var w = await SetupAsync();
        SignIn(Gm, Roles.GameMaster);
        await Portal<NpcArchiver>().ExecuteAsync(w.Npc, w.TableId);

        var archived = await Portal<GameMechanics.GameMaster.ArchivedNpcList>().FetchAsync();

        Assert.IsTrue(archived.Any(n => n.Id == w.Npc));
        Assert.IsFalse(archived.Any(n => n.Id == w.AliceCharacter));
        SignIn(Alice, Roles.Player);
        await Denied(() => Portal<GameMechanics.GameMaster.ArchivedNpcList>().FetchAsync());
    }

    [TestMethod]
    public async Task TableGameMaster_PassedOut_SetSavedAndCleared()
    {
        var w = await SetupAsync();
        SignIn(Gm, Roles.GameMaster);

        await Portal<PassedOutSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, true);
        var knockedOut = await Portal<CharacterEdit>().FetchAsync(w.AliceCharacter);
        Assert.IsTrue(knockedOut.IsPassedOut, "Saved with the character");
        Assert.IsTrue(knockedOut.PassedOutByGm, "A GM knock-out, saved");
        Assert.IsFalse(knockedOut.CanAct);

        await Portal<PassedOutSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, false);
        var broughtRound = await Portal<CharacterEdit>().FetchAsync(w.AliceCharacter);
        Assert.IsFalse(broughtRound.IsPassedOut);
        Assert.IsFalse(broughtRound.PassedOutByGm);
    }

    [TestMethod]
    public async Task PassedOut_PlayerOrOtherGameMasterOrNotAtTheTable_Refused()
    {
        var w = await SetupAsync();

        SignIn(Alice, Roles.Player);
        await Denied(() => Portal<PassedOutSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, true));
        SignIn(Gm + 1, Roles.GameMaster);
        await Denied(() => Portal<PassedOutSetter>().ExecuteAsync(w.TableId, w.AliceCharacter, true));

        SignIn(Gm, Roles.GameMaster);
        var ex = await Assert.ThrowsAsync<DataPortalException>(() => Portal<PassedOutSetter>().ExecuteAsync(w.TableId, w.BobCharacter, true));
        StringAssert.Contains(ex.BusinessExceptionMessage, "isn't at this table");
        Assert.IsFalse((await Portal<CharacterEdit>().FetchAsync(w.AliceCharacter)).IsPassedOut);
    }

    [TestMethod]
    public async Task TableGameMaster_ReviveDeadCharacter_AliveAtVitOneAndRecorded()
    {
        var w = await SetupAsync();
        var dead = await Portal<CharacterEdit>().FetchAsync(w.AliceCharacter);
        dead.Vitality.Value = 0;
        dead.Vitality.PendingDamage = 5;
        dead.CheckDeath();
        _ = await dead.SaveAsync();
        SignIn(Gm, Roles.GameMaster);

        await Portal<CharacterReviver>().ExecuteAsync(w.TableId, w.AliceCharacter, "healing potion", false);

        var revived = await Portal<CharacterEdit>().FetchAsync(w.AliceCharacter);
        Assert.IsFalse(revived.IsDead);
        Assert.AreEqual(CharacterReviver.RevivedVitality, revived.Vitality.Value);
        Assert.AreEqual(0, revived.Vitality.PendingDamage, "Or they'd die again at the end of the round");
        CollectionAssert.AreEqual(new[] { CharacterEventKind.Death, CharacterEventKind.Revival },
            revived.Events.Select(e => e.Kind).ToList(), "The death stays on record");
        StringAssert.Contains(revived.Events.Last().Description, "healing potion");
    }

    private async Task KillWithEffectsAsync(int characterId)
    {
        var dal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await dal.GetCharacterAsync(characterId);
        dto.VitValue = 0;
        dto.DiedAtGameTime = 1000;
        dto.Effects.Add(new CharacterEffect { Id = Guid.NewGuid(), CharacterId = characterId, EffectType = EffectType.Wound, Name = "Serious wound" });
        dto.Effects.Add(new CharacterEffect { Id = Guid.NewGuid(), CharacterId = characterId, EffectType = EffectType.Poison, Name = "Venom" });
        dto.Effects.Add(new CharacterEffect { Id = Guid.NewGuid(), CharacterId = characterId, EffectType = EffectType.Buff, Name = "Blessed" });
        await dal.SaveCharacterAsync(dto);
    }

    [TestMethod]
    public async Task TableGameMaster_ReviveClearingEffects_WoundsAndPoisonGoBuffsStay()
    {
        var w = await SetupAsync();
        await KillWithEffectsAsync(w.AliceCharacter);
        SignIn(Gm, Roles.GameMaster);

        await Portal<CharacterReviver>().ExecuteAsync(w.TableId, w.AliceCharacter, "resurrection", true);

        var revived = await Services!.GetRequiredService<ICharacterDal>().GetCharacterAsync(w.AliceCharacter);
        CollectionAssert.AreEqual(new[] { "Blessed" }, revived.Effects.Select(e => e.Name).ToList());
        StringAssert.Contains(revived.Events.Last().Description, "healed");
    }

    [TestMethod]
    public async Task TableGameMaster_ReviveKeepingEffects_EffectsStay()
    {
        var w = await SetupAsync();
        await KillWithEffectsAsync(w.AliceCharacter);
        SignIn(Gm, Roles.GameMaster);

        await Portal<CharacterReviver>().ExecuteAsync(w.TableId, w.AliceCharacter, null, false);

        var revived = await Services!.GetRequiredService<ICharacterDal>().GetCharacterAsync(w.AliceCharacter);
        Assert.AreEqual(3, revived.Effects.Count);
    }

    [TestMethod]
    public async Task LocalRevive_OwnerAwayFromTables_RevivedAndRecorded()
    {
        var w = await SetupAsync();
        await KillWithEffectsAsync(w.BobCharacter);
        SignIn(Bob, Roles.Player);

        await Portal<LocalCharacterReviver>().ExecuteAsync(w.BobCharacter, true);

        var revived = await Portal<CharacterEdit>().FetchAsync(w.BobCharacter);
        Assert.IsFalse(revived.IsDead);
        Assert.AreEqual(CharacterReviver.RevivedVitality, revived.Vitality.Value);
        StringAssert.Contains(revived.Events.Last().Description, "local play");
    }

    [TestMethod]
    public async Task LocalRevive_AtATableOrSomeoneElses_Refused()
    {
        var w = await SetupAsync();
        await KillWithEffectsAsync(w.AliceCharacter);
        await KillWithEffectsAsync(w.BobCharacter);

        SignIn(Alice, Roles.Player);
        var ex = await Assert.ThrowsAsync<DataPortalException>(() => Portal<LocalCharacterReviver>().ExecuteAsync(w.AliceCharacter, false));
        StringAssert.Contains(ex.BusinessExceptionMessage, "the GM revives them");
        await Denied(() => Portal<LocalCharacterReviver>().ExecuteAsync(w.BobCharacter, false));
    }

    [TestMethod]
    public async Task Revive_NotDeadOrNotTheTablesGameMaster_Refused()
    {
        var w = await SetupAsync();

        SignIn(Gm, Roles.GameMaster);
        var ex = await Assert.ThrowsAsync<DataPortalException>(() => Portal<CharacterReviver>().ExecuteAsync(w.TableId, w.AliceCharacter, null, false));
        StringAssert.Contains(ex.BusinessExceptionMessage, "isn't dead");

        SignIn(Alice, Roles.Player);
        await Denied(() => Portal<CharacterReviver>().ExecuteAsync(w.TableId, w.AliceCharacter, null, false));
        SignIn(Gm + 1, Roles.GameMaster);
        await Denied(() => Portal<CharacterReviver>().ExecuteAsync(w.TableId, w.AliceCharacter, null, false));
    }

    [TestMethod]
    public async Task AttachToTable_FirstTime_FirstPlayedRecordedOnce()
    {
        var w = await SetupAsync();
        var mine = await Portal<CharacterEdit>().FetchAsync(w.AliceCharacter);
        mine.Activate();
        mine.Notes = "ready to play"; // Activate loads the flag; a change makes the save write it
        _ = await mine.SaveAsync();
        SignIn(Alice, Roles.Player);

        var first = await Portal<TableCharacterAttacher>().ExecuteAsync(w.AliceCharacter, w.OtherTableId, Alice);
        Assert.IsTrue(first.Success, first.ErrorMessage);
        _ = await Portal<TableCharacterAttacher>().ExecuteAsync(w.AliceCharacter, w.TableId, Alice);

        var events = (await Portal<CharacterEdit>().FetchAsync(w.AliceCharacter)).Events;
        var firstPlayed = events.Single(e => e.Kind == CharacterEventKind.FirstPlayed);
        StringAssert.Contains(firstPlayed.Description, "Elsewhere", "The first table, not the second");
    }

    #endregion
}
