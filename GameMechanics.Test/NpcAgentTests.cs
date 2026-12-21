using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Agents;
using GameMechanics.GamePlay;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// The table agent key (bearer token for the MCP endpoint) and what an agent running the
/// table's NPCs can read through <see cref="NpcAgentView"/>.
/// </summary>
[TestClass]
public class NpcAgentTests : TestBase
{
    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private async Task<Guid> AddTableAsync(TableStatus status = TableStatus.Active)
    {
        var table = await Services!.GetRequiredService<ITableDal>().SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(),
            Name = "Ambush",
            GameMasterId = 42,
            CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy,
            Status = status,
            CurrentRound = 1
        });
        return table.Id;
    }

    private async Task<int> AddCharacterAsync(Guid tableId, string name, bool isNpc)
    {
        var dp = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var character = dp.Create(42);
        character.Name = name;
        character.IsNpc = isNpc;
        character = await character.SaveAsync();

        await Services!.GetRequiredService<ITableDal>().AddCharacterToTableAsync(new TableCharacter
        {
            TableId = tableId,
            CharacterId = character.Id,
            PlayerId = 42,
            JoinedAt = DateTime.UtcNow
        });
        return character.Id;
    }

    #region Agent key

    [TestMethod]
    public async Task ValidateAsync_IssuedKey_ReturnsTable()
    {
        InitServices(seedData: false);
        var keys = Services!.GetRequiredService<TableAgentKeyService>();
        var tableId = await AddTableAsync();

        var key = await keys.CreateKeyAsync(tableId);

        StringAssert.StartsWith(key, $"threa_{tableId:N}_");
        Assert.AreEqual(tableId, await keys.ValidateAsync(key));
        Assert.IsNotNull(await keys.GetKeyCreatedAtAsync(tableId));
    }

    [TestMethod]
    public async Task ValidateAsync_KeyNotStored_HashOnly()
    {
        InitServices(seedData: false);
        var keys = Services!.GetRequiredService<TableAgentKeyService>();
        var tableId = await AddTableAsync();

        var key = await keys.CreateKeyAsync(tableId);

        var stored = await Services!.GetRequiredService<ITableDal>().GetTableAsync(tableId);
        Assert.IsNotNull(stored.AgentKeyHash);
        // The key is threa_{table id, 32 hex}_{secret}; the secret is base64url, which can itself
        // contain '_', so it's everything after the table id (not Split('_')[2], which can be a
        // fragment or empty, and "" is contained in any string)
        var secret = key[(TableAgentKeyService.KeyPrefix.Length + 32 + 1)..];
        Assert.AreEqual(43, secret.Length, "32 random bytes in base64url");
        Assert.IsFalse(stored.AgentKeyHash.Contains(secret), "The secret must not be stored");
        Assert.IsFalse(stored.AgentKeyHash.Contains(key), "The key must not be stored");
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("threa_")]
    [DataRow("not-a-key")]
    [DataRow("threa_00000000000000000000000000000000_secret")]
    public async Task ValidateAsync_MalformedOrUnknownKey_ReturnsNull(string? key)
    {
        InitServices(seedData: false);
        var keys = Services!.GetRequiredService<TableAgentKeyService>();
        await keys.CreateKeyAsync(await AddTableAsync());

        Assert.IsNull(await keys.ValidateAsync(key));
    }

    [TestMethod]
    public async Task ValidateAsync_WrongSecret_ReturnsNull()
    {
        InitServices(seedData: false);
        var keys = Services!.GetRequiredService<TableAgentKeyService>();
        var tableId = await AddTableAsync();
        var key = await keys.CreateKeyAsync(tableId);

        Assert.IsNull(await keys.ValidateAsync(key[..^1] + (key[^1] == 'A' ? 'B' : 'A')));
    }

    [TestMethod]
    public async Task ValidateAsync_OtherTablesId_ReturnsNull()
    {
        InitServices(seedData: false);
        var keys = Services!.GetRequiredService<TableAgentKeyService>();
        var first = await AddTableAsync();
        var second = await AddTableAsync();
        var key = await keys.CreateKeyAsync(first);
        await keys.CreateKeyAsync(second);

        // The first table's secret under the second table's id
        var forged = key.Replace(first.ToString("N"), second.ToString("N"));

        Assert.IsNull(await keys.ValidateAsync(forged));
    }

    [TestMethod]
    public async Task CreateKeyAsync_Again_ReplacesOldKey()
    {
        InitServices(seedData: false);
        var keys = Services!.GetRequiredService<TableAgentKeyService>();
        var tableId = await AddTableAsync();
        var old = await keys.CreateKeyAsync(tableId);

        var current = await keys.CreateKeyAsync(tableId);

        Assert.IsNull(await keys.ValidateAsync(old));
        Assert.AreEqual(tableId, await keys.ValidateAsync(current));
    }

    [TestMethod]
    public async Task RevokeKeyAsync_IssuedKey_KeyRefused()
    {
        InitServices(seedData: false);
        var keys = Services!.GetRequiredService<TableAgentKeyService>();
        var tableId = await AddTableAsync();
        var key = await keys.CreateKeyAsync(tableId);

        await keys.RevokeKeyAsync(tableId);

        Assert.IsNull(await keys.ValidateAsync(key));
        Assert.IsNull(await keys.GetKeyCreatedAtAsync(tableId));
    }

    [TestMethod]
    public async Task ValidateAsync_TableEnded_ReturnsNull()
    {
        InitServices(seedData: false);
        var keys = Services!.GetRequiredService<TableAgentKeyService>();
        var tableId = await AddTableAsync(TableStatus.Ended);

        Assert.IsNull(await keys.ValidateAsync(await keys.CreateKeyAsync(tableId)));
    }

    [TestMethod]
    public async Task TableEditSave_AfterKeyIssued_KeepsKey()
    {
        InitServices(seedData: false);
        var keys = Services!.GetRequiredService<TableAgentKeyService>();
        var tableId = await AddTableAsync();
        var key = await keys.CreateKeyAsync(tableId);

        // The GM page saves the table through TableEdit, which doesn't carry the key
        var portal = Services!.GetRequiredService<IDataPortal<TableEdit>>();
        var table = await portal.FetchAsync(tableId);
        table.Theme = GameSettings.SciFi;
        _ = await portal.UpdateAsync(table);

        Assert.AreEqual(tableId, await keys.ValidateAsync(key));
    }

    #endregion

    #region View

    [TestMethod]
    public async Task GetTableStateAsync_NpcsAndPlayers_SplitsThem()
    {
        InitServices();
        var tableId = await AddTableAsync();
        var npcId = await AddCharacterAsync(tableId, "Bandit", isNpc: true);
        var pcId = await AddCharacterAsync(tableId, "Hero", isNpc: false);

        var state = await Services!.GetRequiredService<NpcAgentView>().GetTableStateAsync(tableId);

        Assert.AreEqual("Ambush", state.Name);
        Assert.AreEqual(npcId, state.Npcs.Single().Id);
        Assert.AreEqual("Bandit", state.Npcs.Single().Name);
        Assert.AreEqual(pcId, state.PlayerCharacters.Single().Id);
        Assert.AreEqual(0, state.PendingAttacksOnNpcs);
        Assert.IsNull(state.Timeline, "No round timeline outside combat");
    }

    [TestMethod]
    public async Task GetTableStateAsync_InCombat_ShowsTheRoundTimeline()
    {
        InitServices();
        var tableId = await AddTableAsync();
        var npcId = await AddCharacterAsync(tableId, "Bandit", isNpc: true);
        var pcId = await AddCharacterAsync(tableId, "Hero", isNpc: false);
        await Services!.GetRequiredService<TableTimeService>().StartCombatAsync(tableId);

        // Phase 0 with the declarations hidden: the agent sees only which NPCs have declared
        var tracker = Services!.GetRequiredService<RoundPhaseTracker>();
        tracker.CallForBuyBacks(tableId, 1);
        tracker.DeclareBuyBack(tableId, 1, new BuyBackDeclaration(npcId, 1, ActionCostType.OneAPOneFat));
        tracker.DeclareBuyBack(tableId, 1, new BuyBackDeclaration(pcId, 2, ActionCostType.OneAPOneFat));
        var view = Services!.GetRequiredService<NpcAgentView>();

        var declaring = (await view.GetTableStateAsync(tableId)).Timeline!;
        Assert.AreEqual("BuyBackCall", declaring.Stage);
        CollectionAssert.AreEqual(new[] { npcId }, declaring.NpcsDeclared.ToArray());
        Assert.AreEqual(0, declaring.Schedule.Count);

        tracker.CloseBuyBacks(tableId, 1);
        tracker.PlayNextPhase(tableId, 1);
        var playing = (await view.GetTableStateAsync(tableId)).Timeline!;

        Assert.AreEqual("Timeline", playing.Stage);
        Assert.AreEqual("P-2", playing.CurrentPhase);
        Assert.AreEqual("P-1", playing.NextPhase);
        Assert.IsTrue(playing.Schedule.Any(s => s.Phase == "P-1" && s.Name == "Bandit" && s.Kind == "BoughtBack"));
        Assert.IsTrue(playing.Schedule.Any(s => s.Phase == "P-2" && s.Name == "Hero"));
    }

    [TestMethod]
    public async Task GetNpcAsync_Npc_ReturnsSheet()
    {
        InitServices();
        var tableId = await AddTableAsync();
        var npcId = await AddCharacterAsync(tableId, "Bandit", isNpc: true);

        var npc = await Services!.GetRequiredService<NpcAgentView>().GetNpcAsync(tableId, npcId);

        Assert.AreEqual("Bandit", npc.Summary.Name);
        Assert.IsTrue(npc.Attributes.Any(a => a.Name == "STR"));
        Assert.IsTrue(npc.Skills.Count > 0);
    }

    [TestMethod]
    public async Task GetNpcAsync_GmNotes_AliasesNotesAndTemplateNotes()
    {
        InitServices();
        var tableId = await AddTableAsync();
        var npcId = await AddCharacterAsync(tableId, "Bandit", isNpc: true);
        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var bandit = await portal.FetchAsync(npcId);
        bandit.Aliases = "Red Bill, the road's tax";
        bandit.Notes = "Runs for the guild, not the duke.";
        bandit.TemplateNotes = "Tactics: fight from the rocks; flee at half wounds.";
        bandit = await bandit.SaveAsync();

        var npc = await Services!.GetRequiredService<NpcAgentView>().GetNpcAsync(tableId, npcId);

        Assert.AreEqual("Red Bill, the road's tax", npc.Aliases);
        Assert.AreEqual("Runs for the guild, not the duke.", npc.Notes);
        Assert.AreEqual("Tactics: fight from the rocks; flee at half wounds.", npc.TemplateNotes);
    }

    [TestMethod]
    public async Task GetNpcAsync_NoNotes_Null()
    {
        InitServices();
        var tableId = await AddTableAsync();
        var npcId = await AddCharacterAsync(tableId, "Bandit", isNpc: true);

        var npc = await Services!.GetRequiredService<NpcAgentView>().GetNpcAsync(tableId, npcId);

        Assert.IsNull(npc.Aliases);
        Assert.IsNull(npc.Notes);
        Assert.IsNull(npc.TemplateNotes);
    }

    [TestMethod]
    public async Task GetNpcAsync_SpawnedNpc_TemplateNotesFallBackToTheSourceTemplate()
    {
        InitServices();
        var tableId = await AddTableAsync();
        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var template = portal.Create(42);
        template.Name = "Bandit template";
        template.IsNpc = true;
        template.IsTemplate = true;
        template.TemplateNotes = "Spawn at the crossroads at night.";
        template = await template.SaveAsync();

        // The NPC as NpcSpawner makes it: SourceTemplateId set, TemplateNotes cleared, the GM's
        // session notes in Notes
        var npcId = await AddCharacterAsync(tableId, "Bandit", isNpc: true);
        var bandit = await portal.FetchAsync(npcId);
        bandit.SourceTemplateId = template.Id;
        bandit.Notes = "Met Alia's party at the crossroads.";
        bandit = await bandit.SaveAsync();
        var view = Services!.GetRequiredService<NpcAgentView>();

        var npc = await view.GetNpcAsync(tableId, npcId);
        Assert.AreEqual("Spawn at the crossroads at night.", npc.TemplateNotes, "The source template's notes");
        Assert.AreEqual("Met Alia's party at the crossroads.", npc.Notes);

        // A deleted template just gives null (a read failure too)
        await Services!.GetRequiredService<ICharacterDal>().DeleteCharacterAsync(template.Id);
        Assert.IsNull((await view.GetNpcAsync(tableId, npcId)).TemplateNotes);
    }

    [TestMethod]
    public async Task GetNpcAsync_NpcWithAManaSkill_ItsPowerPools()
    {
        InitServices();
        var tableId = await AddTableAsync();
        var npcId = await AddCharacterAsync(tableId, "Hedge witch", isNpc: true);
        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var witch = await portal.FetchAsync(npcId);
        var skill = await witch.Skills.AddSkillAsync("Dark Mana", Services!.GetRequiredService<IDataPortal<Reference.SkillList>>(),
            Services!.GetRequiredService<IChildDataPortal<SkillEdit>>());
        skill.Level = 3;
        witch = await witch.SaveAsync();

        var npc = await Services!.GetRequiredService<NpcAgentView>().GetNpcAsync(tableId, npcId);

        var pool = npc.PowerPools!.Single();
        Assert.AreEqual(("mana:dark", "Dark Mana", 3), (pool.Kind, pool.Name, pool.Max));
    }
    [TestMethod]
    public async Task GetNpcAsync_PlayerCharacter_Refused()
    {
        InitServices();
        var tableId = await AddTableAsync();
        var pcId = await AddCharacterAsync(tableId, "Hero", isNpc: false);
        var view = Services!.GetRequiredService<NpcAgentView>();

        await Assert.ThrowsExactlyAsync<AgentAccessException>(() => view.GetNpcAsync(tableId, pcId));
    }

    [TestMethod]
    public async Task GetNpcAsync_NpcAtAnotherTable_Refused()
    {
        InitServices();
        var tableId = await AddTableAsync();
        var otherTable = await AddTableAsync();
        var npcId = await AddCharacterAsync(otherTable, "Bandit", isNpc: true);
        var view = Services!.GetRequiredService<NpcAgentView>();

        await Assert.ThrowsExactlyAsync<AgentAccessException>(() => view.GetNpcAsync(tableId, npcId));
    }

    [TestMethod]
    public async Task ObservePlayerCharacterAsync_PlayerCharacter_AppearanceAndVisibleGearOnly()
    {
        InitServices();
        var tableId = await AddTableAsync();
        var pcId = await AddCharacterAsync(tableId, "Hero", isNpc: false);

        var dp = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var pc = await dp.FetchAsync(pcId);
        pc.Height = "6'2\"";
        pc.Weight = "190 lb";
        pc.HairDescription = "Red, braided";
        pc.SkinDescription = "Weathered";
        pc.Description = "Green eyes, a scar across the chin";
        pc.Notes = "Secretly the heir";
        _ = await pc.SaveAsync();

        var items = Services!.GetRequiredService<ICharacterItemDal>();
        await items.AddItemAsync(new CharacterItem
        {
            ItemTemplateId = 10, // Longsword
            OwnerCharacterId = pcId,
            IsEquipped = true,
            EquippedSlot = EquipmentSlot.MainHand,
            EquippedSlots = [EquipmentSlot.MainHand]
        });
        await items.AddItemAsync(new CharacterItem
        {
            ItemTemplateId = 10,
            CustomName = "Hidden implant",
            OwnerCharacterId = pcId,
            IsEquipped = true,
            EquippedSlot = EquipmentSlot.ImplantNeural,
            EquippedSlots = [EquipmentSlot.ImplantNeural]
        });

        var seen = await Services!.GetRequiredService<NpcAgentView>().ObservePlayerCharacterAsync(tableId, pcId);

        Assert.AreEqual("Hero", seen.Name);
        Assert.AreEqual("6'2\"", seen.Height);
        Assert.AreEqual("190 lb", seen.Weight);
        Assert.AreEqual("Red, braided", seen.Hair);
        Assert.AreEqual("Weathered", seen.Skin);
        Assert.AreEqual("Green eyes, a scar across the chin", seen.Description);
        Assert.AreEqual(EquipmentSlot.MainHand.ToString(), seen.VisibleGear.Single().Slot, "Implants must not be visible");
    }

    [TestMethod]
    public async Task ObservePlayerCharacterAsync_Npc_Refused()
    {
        InitServices();
        var tableId = await AddTableAsync();
        var npcId = await AddCharacterAsync(tableId, "Bandit", isNpc: true);
        var view = Services!.GetRequiredService<NpcAgentView>();

        await Assert.ThrowsExactlyAsync<AgentAccessException>(() => view.ObservePlayerCharacterAsync(tableId, npcId));
    }

    [TestMethod]
    public async Task GetPendingAttacksAsync_PlayerAttacksNpc_ListsIt()
    {
        InitServices();
        var tableId = await AddTableAsync();
        var npcId = await AddCharacterAsync(tableId, "Bandit", isNpc: true);
        var pcId = await AddCharacterAsync(tableId, "Hero", isNpc: false);
        var targeting = Services!.GetRequiredService<ITargetingInteractionManager>();

        var (interaction, _) = await targeting.StartInteractionAsync(tableId, pcId, "Hero", npcId, "Bandit",
            new TargetingAttackerData { ActionType = TargetingActionType.MeleeAttack, WeaponName = "Longsword" });

        var view = Services!.GetRequiredService<NpcAgentView>();
        var attack = (await view.GetPendingAttacksAsync(tableId)).Single();
        Assert.AreEqual(interaction.InteractionId, attack.InteractionId);
        Assert.AreEqual("Hero", attack.AttackerName);
        Assert.AreEqual("Longsword", attack.WeaponName);
        Assert.AreEqual(1, (await view.GetTableStateAsync(tableId)).PendingAttacksOnNpcs);

        await targeting.CancelAsync(interaction.InteractionId);
        Assert.AreEqual(0, (await view.GetPendingAttacksAsync(tableId)).Count);
    }

    #endregion
}
