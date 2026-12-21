using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Agents;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// The agent-controlled flag (design/NPC_AGENT_MCP.md "NPC generation"): a character JSON stored
/// before the flag reads as agent-run; the spawner and the save-as-template copy it; a GM-run NPC
/// is not the agent's to act for (its actions are refused, its reads stay allowed), the table state
/// says who runs each NPC, and the turn watcher never wakes the agent for one.
/// </summary>
[TestClass]
public class NpcAgentRunTests : TestBase
{
    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private sealed record Scenario(Guid TableId, int NpcId, NpcAgentActions Actions, NpcAgentView View);

    /// <summary>An active table with one NPC (optionally run by the GM) and one player character.</summary>
    private async Task<Scenario> SetupAsync(bool agentControlled = true)
    {
        var provider = InitServices();
        var tableDal = provider.GetRequiredService<ITableDal>();
        var table = await tableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Run Tests", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, CurrentRound = 1
        });

        var characters = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var npc = characters.Create(42);
        npc.Name = "Brigand";
        npc.IsNpc = true;
        npc.AgentControlled = agentControlled;
        npc = await npc.SaveAsync();
        var guard = characters.Create(42);
        guard.Name = "Guard";
        guard = await guard.SaveAsync();
        foreach (var id in new[] { npc.Id, guard.Id })
        {
            await tableDal.AddCharacterToTableAsync(new TableCharacter
            {
                TableId = table.Id, CharacterId = id, PlayerId = 42, JoinedAt = DateTime.UtcNow
            });
        }

        // The actions run as the table's NPC agent, as in production
        SignInAsAgent(table.Id);
        return new Scenario(table.Id, npc.Id, provider.GetRequiredService<NpcAgentActions>(),
            provider.GetRequiredService<NpcAgentView>());
    }

    [TestMethod]
    public void CharacterJson_WithoutTheFlag_ReadsAsAgentRun()
    {
        // Characters are stored as JSON; a row stored before the flag has no such property
        var character = System.Text.Json.JsonSerializer.Deserialize<Character>(
            """{"Id":5,"Name":"Bandit","IsNpc":true,"IsTemplate":false}""");

        Assert.IsNotNull(character);
        Assert.IsTrue(character!.AgentControlled, "A missing AgentControlled reads as true: the agent runs it");
    }

    [TestMethod]
    public async Task SpawnerAndTemplateCreator_CopyAgentControlled()
    {
        var provider = InitServices();
        var tableDal = provider.GetRequiredService<ITableDal>();
        var table = await tableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Copy Tests", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        var characterDal = provider.GetRequiredService<ICharacterDal>();
        var characters = provider.GetRequiredService<IDataPortal<CharacterEdit>>();

        // A GM-run NPC saved as a template: the template and its spawns are GM-run too
        var gmRun = characters.Create(42);
        gmRun.Name = "Sheriff";
        gmRun.IsNpc = true;
        gmRun.AgentControlled = false;
        gmRun = await gmRun.SaveAsync();
        var gmTemplate = await SaveAsTemplateAsync(provider, gmRun.Id, "Sheriff Template");
        var storedTemplate = await characterDal.GetCharacterAsync(gmTemplate);
        Assert.IsFalse(storedTemplate.AgentControlled);
        Assert.IsFalse((await SpawnAsync(provider, table.Id, storedTemplate.Id, "Sheriff 1")).AgentControlled);

        // An agent-run NPC: the template and its spawns are agent-run
        var agentRun = characters.Create(42);
        agentRun.Name = "Brigand";
        agentRun.IsNpc = true;
        agentRun = await agentRun.SaveAsync();
        var agentTemplate = await SaveAsTemplateAsync(provider, agentRun.Id, "Brigand Template");
        var storedAgentTemplate = await characterDal.GetCharacterAsync(agentTemplate);
        Assert.IsTrue(storedAgentTemplate.AgentControlled);
        Assert.IsTrue((await SpawnAsync(provider, table.Id, storedAgentTemplate.Id, "Brigand 1")).AgentControlled);
    }

    private static async Task<int> SaveAsTemplateAsync(IServiceProvider provider, int sourceId, string name)
    {
        var creatorPortal = provider.GetRequiredService<IDataPortal<NpcTemplateCreator>>();
        var creator = creatorPortal.Create();
        creator.SourceCharacterId = sourceId;
        creator.TemplateName = name;
        creator = await creatorPortal.ExecuteAsync(creator);
        Assert.IsTrue(creator.Success, creator.ErrorMessage);
        return creator.CreatedTemplateId;
    }

    private static async Task<Character> SpawnAsync(IServiceProvider provider, Guid tableId, int templateId, string name)
    {
        var spawnerPortal = provider.GetRequiredService<IDataPortal<NpcSpawner>>();
        var spawner = spawnerPortal.Create();
        spawner.TemplateId = templateId;
        spawner.TableId = tableId;
        spawner.Name = name;
        spawner = await spawnerPortal.ExecuteAsync(spawner);
        Assert.IsTrue(spawner.Success, spawner.ErrorMessage);
        return await provider.GetRequiredService<ICharacterDal>().GetCharacterAsync(spawner.SpawnedCharacterId);
    }

    /// <summary>The exception <paramref name="action"/> throws of type <typeparamref name="T"/> (the test framework's async one is not in this version).</summary>
    private static async Task<T> ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try
        {
            await action();
        }
        catch (T ex)
        {
            return ex;
        }
        catch (Exception ex)
        {
            Assert.Fail($"Expected {typeof(T).Name}, got {ex.GetType().Name}: {ex.Message}");
            throw;
        }
        Assert.Fail($"Expected {typeof(T).Name}.");
        throw new AssertFailedException($"Expected {typeof(T).Name}.");
    }

    [TestMethod]
    public async Task ActionForGmRunNpc_Refused_ReadsStayAllowed()
    {
        var s = await SetupAsync(agentControlled: false);

        // Every action for a GM-run NPC is refused: it isn't the agent's
        var say = await ThrowsAsync<AgentAccessException>(
            () => s.Actions.SayAsync(s.TableId, s.NpcId, "Anyone there?", null));
        StringAssert.Contains(say.Message, "is run by the GM, not the agent.");
        var stance = await ThrowsAsync<AgentAccessException>(
            () => s.Actions.SetDispositionAsync(s.TableId, s.NpcId, NpcDisposition.Neutral, null));
        StringAssert.Contains(stance.Message, "is run by the GM, not the agent.");

        // Reads stay allowed: the agent may still look at a GM-run NPC
        var detail = await s.View.GetNpcAsync(s.TableId, s.NpcId);
        Assert.AreEqual("Brigand", detail.Summary.Name);
        var weapons = await s.Actions.GetWeaponNamesAsync(s.TableId, s.NpcId);
        Assert.IsNotNull(weapons);
    }

    [TestMethod]
    public async Task ActionForAgentRunNpc_IsProposedNotRefused()
    {
        var s = await SetupAsync(agentControlled: true);
        var queue = Services!.GetRequiredService<NpcProposalQueue>();

        var task = s.Actions.SetDispositionAsync(s.TableId, s.NpcId, NpcDisposition.Friendly, "test");
        NpcProposal? proposal = null;
        for (int i = 0; i < 200 && proposal == null; i++)
        {
            proposal = queue.GetPending(s.TableId).FirstOrDefault();
            if (proposal == null)
                await Task.Delay(10);
        }

        // An agent-run NPC's action is proposed to the GM, not refused
        Assert.IsNotNull(proposal, "The action reached the GM as a proposal");
        queue.Reject(proposal.Id);
        var result = await task;
        Assert.AreEqual("Rejected", result.Outcome, result.Message);
    }

    [TestMethod]
    public async Task TableState_SaysWhoRunsEachNpc()
    {
        var s = await SetupAsync(agentControlled: false);

        var state = await s.View.GetTableStateAsync(s.TableId);

        var npc = state.Npcs.Single(n => n.Id == s.NpcId);
        Assert.IsFalse(npc.AgentControlled, "The GM-run NPC says so");

        // The table's character list carries the flag too: false for player characters
        var list = await Services!.GetRequiredService<IDataPortal<GameMechanics.GamePlay.TableCharacterList>>().FetchAsync(s.TableId);
        var playerRow = list.Single(c => !c.IsNpc);
        Assert.IsFalse(playerRow.AgentControlled, "A player character is not the agent's");
    }

    [TestMethod]
    public async Task TurnWatcher_RollCallForGmRunNpc_DoesntWakeTheAgent()
    {
        var s = await SetupAsync(agentControlled: false);
        var watcher = Services!.GetRequiredService<NpcTurnWatcher>();
        watcher.PollInterval = TimeSpan.FromMilliseconds(10);
        var rollCalls = Services.GetRequiredService<GameMechanics.RollCalls.RollCallService>();

        // The GM calls for a roll from the GM-run NPC: the agent is never woken for it
        SignIn(42, GameMechanics.Player.Roles.Administrator, GameMechanics.Player.Roles.GameMaster);
        await rollCalls.CallAsync(new GameMechanics.RollCalls.RollCallRequest(s.TableId, "WIL", [s.NpcId]));
        SignInAsAgent(s.TableId);

        var result = await watcher.WaitAsync(s.TableId, null, TimeSpan.FromMilliseconds(300));

        Assert.AreEqual("TimedOut", result.Status, "A call for a GM-run NPC is not the agent's to answer");
    }
}
