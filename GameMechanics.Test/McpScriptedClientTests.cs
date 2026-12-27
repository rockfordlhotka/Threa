using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Csla;
using GameMechanics;
using GameMechanics.Agents;
using GameMechanics.Combat;
using GameMechanics.GamePlay;
using GameMechanics.Map;
using GameMechanics.Messaging;
using GameMechanics.Time;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NJsonSchema;
using Threa.Dal;
using Threa.Dal.Dto;
using Threa.Dal.Sqlite;
using Threa.Mcp;
using Threa.Services;

namespace GameMechanics.Test;

/// <summary>
/// Drives the real <c>/mcp</c> endpoint with a real MCP client over the real streamable-HTTP
/// transport: a table built by <see cref="DevTestTableService"/> (the dev test-table builder the
/// development-only endpoints use), an agent authenticating with the table's key, and the GM
/// answering the agent's proposals through the server's own <see cref="NpcProposalQueue"/>. The
/// script covers the whole loop a real agent runs - read the table, propose a batch of NPCs,
/// speak, open the door, move, set a stance, use a skill, then fight - with deterministic dice
/// and no LLM. Every wait is bounded, so a bug fails the test instead of hanging CI.
/// </summary>
[TestClass]
[DoNotParallelize]
public class McpScriptedClientTests
{
    private const string GmRole = GameMechanics.Player.Roles.GameMaster;

    private ThreaFactory _factory = null!;
    private DeterministicDiceRoller _dice = null!;
    private CancellationTokenSource _testTimeout = null!;

    /// <summary>The tools' output schemas from tools/list, by name: every call's structured content
    /// is validated against its tool's schema (what MCP clients do), in <see cref="CallRawAsync"/>.</summary>
    private readonly Dictionary<string, JsonSchema> _toolSchemas = new(StringComparer.Ordinal);

    [TestInitialize]
    public async Task InitializeAsync()
    {
        _factory = new ThreaFactory();
        _dice = _factory.Dice;
        _testTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        // The reference data the script needs (the species self-seed with the DAL; the skills
        // carry their sight settings); the dev table's own people come from the builder
        await new TestDataSeeder().SeedAllAsync(_factory.Services);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _testTimeout.Dispose();
        _factory.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    /// <summary>
    /// The scripted session: build the table, connect, read it, propose and get approved a batch
    /// of NPCs (and one rejected), do the GM-side setup, run the non-combat turns and the combat.
    /// </summary>
    [TestMethod]
    [Timeout(240_000)]
    public async Task ScriptedAgentRunsATableFromCreateToCombat()
    {
        // --- the table, through the dev builder the HTTP endpoints use (part 2 exercised too)
        DevTestTableResult table;
        using (var scope = _factory.Services.CreateScope())
        {
            var devTables = scope.ServiceProvider.GetRequiredService<DevTestTableService>();
            table = await devTables.CreateAsync(new DevTestTableOptions { PcCount = 3, WithScene = true }, _testTimeout.Token);
        }
        Assert.StartsWith(DevTestTableService.DevTableNamePrefix, table.TableName);
        Assert.StartsWith(DevTestTableService.DevGameMasterNamePrefix, table.GameMasterPlayerName);
        Assert.HasCount(3, table.PlayerCharacters);
        Assert.StartsWith(TableAgentKeyService.KeyPrefix, table.AgentKey);
        Assert.IsNotNull(table.SceneId);
        using (var scope = _factory.Services.CreateScope())
        {
            var tableDal = scope.ServiceProvider.GetRequiredService<ITableDal>();
            var stored = await tableDal.GetTableAsync(table.TableId);
            Assert.AreEqual(TableStatus.Active, stored.Status);
            Assert.AreEqual(table.GameMasterPlayerId, stored.GameMasterId);
            var roster = await tableDal.GetTableCharactersAsync(table.TableId);
            Assert.HasCount(3, roster);
        }

        // --- a client with the wrong key is refused before the endpoint ever sees a request
        {
            var bad = _factory.CreateClient();
            bad.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", "threa_00000000000000000000000000000000_notthekey");
            var response = await bad.PostAsync("/mcp",
                new StringContent("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"wrong-key","version":"1.0"}}}""",
                    Encoding.UTF8, "application/json"),
                _testTimeout.Token);
            Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        await using var mcp = await ConnectAsync(table.AgentKey);

        // --- 1. the tool list carries the names the agent guide promises
        {
            var tools = await mcp.ListToolsAsync(cancellationToken: _testTimeout.Token);
            var names = tools.Select(t => t.Name).ToList();
            foreach (var expected in new[]
                     {
                         "get_table_state", "get_npc", "get_npc_catalog", "create_npcs", "wait_for_npc_turn",
                         "attack", "defend", "say", "reveal", "move", "set_door", "set_stance", "use_skill",
                         "take_action", "propose_plan", "follow_plan", "cancel_plan", "report_status", "get_proposals", "get_table_log", "get_pending_attacks",
                     })
            {
                Assert.IsTrue(names.Contains(expected), $"tools/list is missing {expected}: {string.Join(", ", names)}");
            }
            // What Threa.NpcAgent reads of an NPC before it asks its model
            foreach (var (tool, idName) in Threa.NpcAgent.AgentRunner.NpcReads)
            {
                var required = tools.Single(t => t.Name == tool).JsonSchema.GetProperty("required").EnumerateArray().Select(r => r.GetString());
                CollectionAssert.AreEqual(new[] { idName }, required.ToList(), $"{tool} takes the NPC's id as {idName}");
            }
            await LoadToolSchemasAsync(tools);
        }

        // --- 2. the agent reads the table and the catalog
        int pc1Id, pc2Id, pc3Id;
        string pc1Name, pc2Name;
        {
            var state = await CallAsync<AgentTableState>(mcp, "get_table_state");
            Assert.AreEqual(table.TableId, state.TableId);
            Assert.AreEqual(table.TableName, state.Name);
            Assert.IsFalse(state.InCombat);
            Assert.HasCount(3, state.PlayerCharacters);
            pc1Id = state.PlayerCharacters[0].Id;
            pc2Id = state.PlayerCharacters[1].Id;
            pc3Id = state.PlayerCharacters[2].Id;
            pc1Name = state.PlayerCharacters[0].Name;
            pc2Name = state.PlayerCharacters[1].Name;
            Assert.IsTrue(table.PlayerCharacters.Select(p => p.Name).All(n => state.PlayerCharacters.Any(p => p.Name == n)));

            var overview = await CallAsync<AgentCatalog>(mcp, "get_npc_catalog", new Dictionary<string, object?> { ["section"] = "overview" });
            Assert.IsNotNull(overview.Species);
            Assert.IsTrue(overview.Species.Any(s => s.Name == "Human"), "the seeded species should be in the catalog");

            var skills = await CallAsync<AgentCatalog>(mcp, "get_npc_catalog", new Dictionary<string, object?> { ["section"] = "skills", ["search"] = "swords" });
            Assert.IsNotNull(skills.Skills);
            Assert.IsTrue(skills.Skills.Any(s => s.Name == "Swords"), "Swords should be in the skill catalog");

            var items = await CallAsync<AgentCatalog>(mcp, "get_npc_catalog", new Dictionary<string, object?> { ["section"] = "items", ["search"] = "sword" });
            Assert.IsNotNull(items.Items);
            Assert.IsTrue(items.Items.Any(i => i.Name == "Longsword"), "Longsword should be in the item catalog");

            // unfiltered: the seeded items without a weapon skill (armor, raw materials) come back
            // too - their weaponSkill is null, which the content must carry (the schema requires it)
            var allItems = await CallAsync<AgentCatalog>(mcp, "get_npc_catalog", new Dictionary<string, object?> { ["section"] = "items" });
            Assert.IsNotNull(allItems.Items);
            Assert.IsTrue(allItems.Items.Any(i => i.WeaponSkill is null),
                "the seeded items should include one without a weapon skill");
        }

        // --- 3. create_npcs: an approved batch (bandits + a leader) and a rejected one
        int bandit1Id, bandit2Id, bandit3Id, bossId;
        string bossName;
        {
            var archetypes = new List<NpcArchetypeSpec>
            {
                new()
                {
                    Name = "Bandit",
                    Species = "Human",
                    Tier = "Minion",
                    Count = 3,
                    Skills = [new SkillLevel { Skill = "Swords", Level = 2 }, new SkillLevel { Skill = "Dodge", Level = 2 }],
                    Items =
                    [
                        new ItemSpec { Item = "Longsword", Equip = true, Slot = "MainHand" },
                        new ItemSpec { Item = "Leather Armor", Equip = true },
                    ],
                    Disposition = "Hostile",
                    Vary = false,
                },
                new()
                {
                    Name = "Bandit Boss",
                    Species = "Human",
                    Tier = "Veteran",
                    Count = 1,
                    Skills =
                    [
                        new SkillLevel { Skill = "Swords", Level = 4 },
                        new SkillLevel { Skill = "Dodge", Level = 3 },
                        new SkillLevel { Skill = "Awareness", Level = 3 },
                    ],
                    Items = [new ItemSpec { Item = "Longsword", Equip = true, Slot = "MainHand" }],
                    Disposition = "Hostile",
                    Vary = false,
                },
            };

            // the call waits for the GM: start it, approve the pending proposal, await the call
            var createTask = CallAsync<NpcBatchGenerationResult>(mcp, "create_npcs",
                new Dictionary<string, object?> { ["archetypes"] = archetypes });
            var proposal = await WaitForProposalAsync(table.TableId, ProposalKind.CreateNpcs);
            Assert.IsTrue(_queue().Approve(proposal.Id));
            var created = await createTask;

            Assert.AreEqual("Done", created.Outcome);
            Assert.IsNotNull(created.Archetypes);
            Assert.HasCount(2, created.Archetypes);
            var bandits = created.Archetypes[0];
            var boss = created.Archetypes[1];
            Assert.IsNotNull(bandits.TemplateId);
            Assert.IsNotNull(boss.TemplateId);
            Assert.HasCount(3, bandits.SpawnedNpcs);
            Assert.AreEqual("Bandit 1", bandits.SpawnedNpcs[0].Name);
            Assert.AreEqual("Bandit 2", bandits.SpawnedNpcs[1].Name);
            Assert.AreEqual("Bandit 3", bandits.SpawnedNpcs[2].Name);
            Assert.HasCount(1, boss.SpawnedNpcs);
            Assert.AreEqual("Bandit Boss 1", boss.SpawnedNpcs[0].Name);
            bandit1Id = bandits.SpawnedNpcs[0].Id;
            bandit2Id = bandits.SpawnedNpcs[1].Id;
            bandit3Id = bandits.SpawnedNpcs[2].Id;
            bossId = boss.SpawnedNpcs[0].Id;
            bossName = boss.SpawnedNpcs[0].Name;

            // the NPCs exist at the table in the database, next to the three PCs
            using var scope = _factory.Services.CreateScope();
            var tableDal = scope.ServiceProvider.GetRequiredService<ITableDal>();
            var roster = await tableDal.GetTableCharactersAsync(table.TableId);
            Assert.HasCount(7, roster);
            Assert.IsTrue(new[] { bandit1Id, bandit2Id, bandit3Id, bossId }.All(id => roster.Any(r => r.CharacterId == id)));

            // the schema's own case: the spawned NPCs carry no wounds, effects or concentrating, and
            // the table is out of combat (timeline null) - the content must still match the schema
            var afterSpawn = await CallAsync<AgentTableState>(mcp, "get_table_state");
            Assert.HasCount(4, afterSpawn.Npcs);
            Assert.IsTrue(afterSpawn.Npcs.All(n => n.Wounds is null && n.Effects is null && n.Concentrating is null),
                "the fresh NPCs should carry no wounds, effects or concentrating");
            Assert.IsNull(afterSpawn.Timeline, "out of combat there is no round timeline");

            // a rejected batch: the GM rejects, the tool says so, nothing is created
            var rejectTask = CallAsync<NpcBatchGenerationResult>(mcp, "create_npcs",
                new Dictionary<string, object?>
                {
                    ["archetypes"] = new List<NpcArchetypeSpec>
                    {
                        new() { Name = "Reject Me", Species = "Human", Tier = "Minion", Count = 1, Vary = false },
                    },
                });
            var rejectProposal = await WaitForProposalAsync(table.TableId, ProposalKind.CreateNpcs);
            Assert.IsTrue(_queue().Reject(rejectProposal.Id));
            var rejected = await rejectTask;
            Assert.AreEqual("Rejected", rejected.Outcome);
            StringAssert.Contains(rejected.Message, "rejected");
            roster = await tableDal.GetTableCharactersAsync(table.TableId);
            Assert.HasCount(7, roster);
        }

        // --- 3-0. the GM page: the agent is there, says how it is, and carries out a private instruction
        {
            var desk = _factory.Services.GetRequiredService<NpcAgentDesk>();
            Assert.IsTrue(desk.Get(table.TableId).IsConnected);
            Assert.IsNull(desk.Instruct(table.TableId, "Bandits, look tough."));
            var told = await CallAsync<AgentTurnResult>(mcp, "wait_for_npc_turn", new Dictionary<string, object?> { ["waitMinutes"] = 1 });
            var need = told.Needs.Single(n => n.Kind == "Instruction");
            Assert.AreEqual("Bandits, look tough.", need.Message);
            await CallAsync<NpcAgentStatusTools.StatusReported>(mcp, "report_status", new Dictionary<string, object?>
            {
                ["model"] = "scripted", ["doing"] = "Testing", ["spentUsd"] = 0.5m, ["doneInstructions"] = new[] { need.InstructionId }
            });
            var now = desk.Get(table.TableId);
            Assert.AreEqual("scripted", now.Status!.Model);
            Assert.AreEqual(0.5m, now.Status.SpentUsd);
            Assert.IsTrue(now.Instructions.Single().IsDone);
        }

        // --- 3a. a plan: one approval, shown in the table state, and cancelled again
        {
            var planTask = CallAsync<AgentActionResult>(mcp, "propose_plan", new Dictionary<string, object?>
            {
                ["npcIds"] = new[] { bandit1Id, bandit2Id },
                ["goal"] = "Hold the gate",
                ["rules"] = new object[]
                {
                    new { @do = "Surrender", vitBelow = 50, say = "Enough!" },
                    new { @do = "attack", weapon = "Longsword", stayPut = true },
                },
                ["defense"] = "Parry",
            });
            var planProposal = await WaitForProposalAsync(table.TableId, ProposalKind.Plan);
            StringAssert.Contains(planProposal.Summary, "1. If VIT is below 50%: surrender (turns Neutral), saying \"Enough!\"");
            Assert.IsTrue(_queue().Approve(planProposal.Id));
            Assert.AreEqual("Done", (await planTask).Outcome);
            var planned = await CallAsync<AgentTableState>(mcp, "get_table_state");
            CollectionAssert.AreEquivalent(new[] { bandit1Id, bandit2Id }, planned.Npcs.Where(n => n.Plan == "Hold the gate").Select(n => n.Id).ToArray());
            var followed = await CallAsync<AgentPlanStep>(mcp, "follow_plan", new Dictionary<string, object?> { ["npcId"] = bandit1Id });
            Assert.AreEqual("NoPlan", followed.Outcome, "out of combat a plan waits");
            await CallAsync<Threa.Mcp.NpcAgentPlanTools.PlanCancelled>(mcp, "cancel_plan", new Dictionary<string, object?> { ["npcIds"] = new[] { bandit1Id, bandit2Id } });
            Assert.IsTrue((await CallAsync<AgentTableState>(mcp, "get_table_state")).Npcs.All(n => n.Plan is null));
        }

        // --- 3b. finding 5: a spawned NPC is hidden until the GM reveals it, and the agent can
        // ask - its own `reveal` proposal steps one out of hiding; a hidden NPC's `say` says so
        {
            var hidden = await CallAsync<AgentTableState>(mcp, "get_table_state");
            Assert.IsTrue(hidden.Npcs.All(n => !n.VisibleToPlayers), "spawned NPCs are hidden until revealed");

            // a hidden NPC's line is the GM's to see: the result says so, and points at reveal
            var hiddenSayTask = CallAsync<AgentActionResult>(mcp, "say",
                new Dictionary<string, object?> { ["npcId"] = bandit3Id, ["text"] = "The boss says meet your maker." });
            var hiddenSayProposal = await WaitForProposalAsync(table.TableId, ProposalKind.Speech);
            Assert.IsTrue(_queue().Approve(hiddenSayProposal.Id));
            var hiddenSaid = await hiddenSayTask;
            Assert.AreEqual("Done", hiddenSaid.Outcome, hiddenSaid.Message);
            StringAssert.Contains(hiddenSaid.Message, "Heard by the GM only",
                "a hidden NPC's line tells the agent the players didn't hear it");

            // reveal: a proposal; the GM approves; the NPC is visible to the players - the GM's own
            // reveal command, which brings its token back on the players' maps too
            var revealTask = CallAsync<AgentActionResult>(mcp, "reveal",
                new Dictionary<string, object?> { ["npcId"] = bandit3Id });
            var revealProposal = await WaitForProposalAsync(table.TableId, ProposalKind.Reveal);
            StringAssert.Contains(revealProposal.Summary, "steps out of hiding");
            Assert.IsTrue(_queue().Approve(revealProposal.Id));
            var revealed = await revealTask;
            Assert.AreEqual("Done", revealed.Outcome, revealed.Message);
            using (var scope = _factory.Services.CreateScope())
            {
                var characterDal = scope.ServiceProvider.GetRequiredService<ICharacterDal>();
                Assert.IsTrue((await characterDal.GetCharacterAsync(bandit3Id)).VisibleToPlayers,
                    "the GM-approved reveal made the NPC visible to the players");
            }

            // revealing it again is refused at once: it is already visible
            await Assert.ThrowsAsync<AssertFailedException>(
                () => CallAsync<AgentActionResult>(mcp, "reveal", new Dictionary<string, object?> { ["npcId"] = bandit3Id }));
        }

        // --- 4. the GM-side setup a real game needs: reveal the NPCs (Bandit 3 stepped out of hiding
        // through the agent's own proposal, 3b), put their tokens on the scene (the calls the GM pages
        // make), beside the first PC so the leader is in its reach
        using (var gm = NewGmScope(table.GameMasterPlayerId))
        {
            var sp = gm.ServiceProvider;
            var visibility = sp.GetRequiredService<IDataPortal<NpcVisibilitySetter>>();
            foreach (var npcId in new[] { bandit1Id, bandit2Id, bossId })
                await visibility.ExecuteAsync(table.TableId, npcId, true);

            var placer = sp.GetRequiredService<IDataPortal<TokenPlacer>>();
            // Bandit 1 stands by the door (inside the room), the others around it, the boss
            // one square east of the door - next to the first PC, outside the room
            await placer.ExecuteAsync(table.TableId, bandit1Id, 3.5, 1.5);
            await placer.ExecuteAsync(table.TableId, bandit2Id, 2.5, 1.5);
            await placer.ExecuteAsync(table.TableId, bandit3Id, 2.5, 2.5);
            await placer.ExecuteAsync(table.TableId, bossId, 5.5, 1.5);
        }

        // --- 5. the non-combat turns
        {
            // say: the GM approves, and the line reaches the table's log
            var sayTask = CallAsync<AgentActionResult>(mcp, "say",
                new Dictionary<string, object?> { ["npcId"] = bandit1Id, ["text"] = "Meet your maker!" });
            var sayProposal = await WaitForProposalAsync(table.TableId, ProposalKind.Speech);
            Assert.IsTrue(_queue().Approve(sayProposal.Id));
            var said = await sayTask;
            Assert.AreEqual("Done", said.Outcome);
            var log = await CallAsync<NpcAgentTools.TableLog>(mcp, "get_table_log",
                new Dictionary<string, object?> { ["max"] = 100 });
            Assert.IsTrue(log.Lines.Any(l => l.Category == "Speech" && l.Source == "Bandit 1"
                && l.Message.Contains("Meet your maker!")), "the spoken line should reach the table log");

            // set_door: done at once; the door's state changes in the database
            var door = await CallAsync<AgentActionResult>(mcp, "set_door",
                new Dictionary<string, object?> { ["npcId"] = bandit1Id, ["state"] = "Open" });
            Assert.AreEqual("Done", door.Outcome);
            using (var scope = _factory.Services.CreateScope())
            {
                var sceneDal = scope.ServiceProvider.GetRequiredService<ISceneDal>();
                var scene = await sceneDal.GetSceneAsync(table.SceneId!.Value);
                var doorWall = scene.Document.Walls.Single(w => w.Door == MapDoorKind.Door);
                Assert.AreEqual(MapDoorState.Open, doorWall.DoorState);
            }

            // move: done at once; the token ends up where the agent said (free, under 10 m)
            var moved = await CallAsync<AgentActionResult>(mcp, "move",
                new Dictionary<string, object?> { ["npcId"] = bandit2Id, ["x"] = 1.5, ["y"] = 3.5 });
            Assert.AreEqual("Done", moved.Outcome);
            using (var scope = _factory.Services.CreateScope())
            {
                var sceneDal = scope.ServiceProvider.GetRequiredService<ISceneDal>();
                var token = (await sceneDal.GetTokensAsync(table.SceneId!.Value)).Single(t => t.CharacterId == bandit2Id);
                Assert.AreEqual(1.5, token.X, 0.01);
                Assert.AreEqual(3.5, token.Y, 0.01);
            }

            // the fresh NPC carries no wounds, effects or concentrating: null in the content, matching
            // the schema's required properties (their types allow null)
            var freshSheet = await CallAsync<AgentNpcDetail>(mcp, "get_npc",
                new Dictionary<string, object?> { ["characterId"] = bossId });
            Assert.IsNull(freshSheet.Summary.Wounds);
            Assert.IsNull(freshSheet.Summary.Effects);
            Assert.IsNull(freshSheet.Summary.Concentrating);

            // set_stance: a proposal; the GM approves; the NPC's sheet carries the stance
            var stanceTask = CallAsync<AgentActionResult>(mcp, "set_stance",
                new Dictionary<string, object?> { ["npcId"] = bossId, ["stance"] = "DodgeFocus" });
            var stanceProposal = await WaitForProposalAsync(table.TableId, ProposalKind.Stance);
            Assert.IsTrue(_queue().Approve(stanceProposal.Id));
            var stanced = await stanceTask;
            Assert.AreEqual("Done", stanced.Outcome);
            var bossSheet = await CallAsync<AgentNpcDetail>(mcp, "get_npc",
                new Dictionary<string, object?> { ["characterId"] = bossId });
            Assert.AreEqual("DodgeFocus", bossSheet.Stance);

            // use_skill: a proposal; the GM approves; the result carries the roll
            _dice.Queue4dFPlusResults(4);
            var skillTask = CallAsync<AgentActionResult>(mcp, "use_skill",
                new Dictionary<string, object?> { ["npcId"] = bandit2Id, ["skill"] = "Swords", ["targetValue"] = 8 });
            var skillProposal = await WaitForProposalAsync(table.TableId, ProposalKind.SkillCheck);
            Assert.IsTrue(_queue().Approve(skillProposal.Id));
            var skill = await skillTask;
            Assert.AreEqual("Done", skill.Outcome);
            Assert.IsNotNull(skill.Check);

            // get_proposals: nothing is left waiting once the GM has decided everything
            var pending = await CallNodeAsync(mcp, "get_proposals");
            Assert.IsNotNull(pending!["pending"]);
            Assert.HasCount(0, pending["pending"]!.AsArray());
        }

        // --- 6. combat: the watcher wakes the agent, the leader attacks a PC (answered through
        // the server's own exchange services), then a PC attacks the boss and the agent defends
        using (var gm = NewGmScope(table.GameMasterPlayerId))
        {
            var time = gm.ServiceProvider.GetRequiredService<TableTimeService>();
            await time.StartCombatAsync(table.TableId);
        }

        string cursor;
        {
            var turn = await CallAsync<AgentTurnResult>(mcp, "wait_for_npc_turn",
                new Dictionary<string, object?> { ["waitMinutes"] = 1 });
            Assert.AreEqual("Decide", turn.Status);
            Assert.IsTrue(turn.InCombat);
            Assert.AreEqual(1, turn.Round);
            Assert.IsFalse(string.IsNullOrEmpty(turn.Cursor));
            Assert.IsTrue(turn.Needs.Any(n => n.Kind == "CombatStarted" && n.Message.Contains("combat")),
                "the first wait should report the combat start");
            cursor = turn.Cursor;
        }

        Guid pcInteractionId;
        {
            // the leader attacks the first PC: the GM approves and the attack is locked in - as a
            // plain call it returns at once with the exchange's id (finding 1: it no longer holds the
            // agent's round for the exchange). The PC's passive defense is answered through the same
            // services the Play page uses, with queued dice, and the result reaches the agent through
            // wait_for_npc_turn as an AttackResolved need carrying the exchange
            _dice.Queue4dFPlusResults(4);
            var attackTask = CallAsync<AgentActionResult>(mcp, "attack",
                new Dictionary<string, object?> { ["npcId"] = bossId, ["targetId"] = pc1Id, ["weapon"] = "Longsword" });
            var attackProposal = await WaitForProposalAsync(table.TableId, ProposalKind.Attack);
            Assert.IsTrue(_queue().Approve(attackProposal.Id));

            pcInteractionId = await WaitForInteractionAsync(table.TableId, pc1Id);

            // the attack came back at lock-in: done, the exchange's id, no result yet
            var attack = await attackTask;
            Assert.AreEqual("Done", attack.Outcome, attack.Message);
            Assert.IsNotNull(attack.InteractionId, "the result carries the exchange's id");
            Assert.AreEqual(pcInteractionId, attack.InteractionId.Value);
            Assert.IsNull(attack.Exchange, "the call returns at lock-in: wait_for_npc_turn carries the result");
            StringAssert.Contains(attack.Message, "locked in");

            // the PC's passive defense resolves the exchange on the server's side
            using var gm = NewGmScope(table.GameMasterPlayerId);
            var sp = gm.ServiceProvider;
            var characterPortal = sp.GetRequiredService<IDataPortal<CharacterEdit>>();
            var pc = await characterPortal.FetchAsync(pc1Id);
            var defenseOptions = await DefenseOptions.ForCharacterAsync(pc,
                sp.GetRequiredService<ICharacterItemDal>(), sp.GetRequiredService<ISkillDal>());
            var exchange = sp.GetRequiredService<ExchangePayments>();
            var lockIn = await exchange.LockInDefenseAsync(GmPrincipal(table.GameMasterPlayerId), pcInteractionId,
                defenseOptions.Build(new DefenseChoices { DefenseType = DefenseType.Passive }));
            Assert.IsTrue(lockIn.Confirmed, lockIn.Message);

            // the agent waits again (passing the cursor back) and the attack's result arrives as an
            // AttackResolved need, carrying the exchange the attack tool used to return
            var turn = await CallAsync<AgentTurnResult>(mcp, "wait_for_npc_turn",
                new Dictionary<string, object?> { ["cursor"] = cursor, ["waitMinutes"] = 1 });
            Assert.AreEqual("Decide", turn.Status);
            var resolved = turn.Needs.FirstOrDefault(n => n.Kind == "AttackResolved");
            Assert.IsNotNull(resolved, "the wait should report the attack's result: "
                + string.Join(", ", turn.Needs.Select(n => n.Kind)));
            Assert.IsTrue(resolved.NpcIds.Contains(bossId), "the result is the attacking NPC's");
            Assert.AreEqual(pcInteractionId, resolved.InteractionId);
            Assert.IsNotNull(resolved.Exchange, "the need carries the resolved exchange");
            Assert.IsTrue(resolved.Exchange!.IsHit, "the queued dice should make the attack hit");
            Assert.IsTrue(resolved.Exchange.Attacker == bossName);
            Assert.IsTrue(resolved.Exchange.Defender == pc1Name);
            Assert.AreEqual(pcInteractionId, resolved.Exchange.InteractionId);
            cursor = turn.Cursor;

            // the exchange's own settling applies the hit apart from the calls above (a detached
            // settle, retried until it lands): wait for the PC's pools to carry its damage, then the
            // table log shows the attack
            using var scope = _factory.Services.CreateScope();
            var characterDal = scope.ServiceProvider.GetRequiredService<ICharacterDal>();
            Threa.Dal.Dto.Character? storedPc = null;
            for (var i = 0; i < 100; i++)
            {
                storedPc = await characterDal.GetCharacterAsync(pc1Id);
                if (storedPc.FatValue < 15 || storedPc.VitValue < 15)
                    break;
                await Task.Delay(50);
            }
            Assert.IsTrue(storedPc!.FatValue <= 15 && storedPc.VitValue <= 15,
                $"the PC should carry its damage (FAT {storedPc.FatValue}, VIT {storedPc.VitValue})");
            var log = await CallAsync<NpcAgentTools.TableLog>(mcp, "get_table_log",
                new Dictionary<string, object?> { ["max"] = 100 });
            Assert.IsTrue(log.Lines.Any(l => l.Category == "Combat" && l.Message.Contains(pc1Name)
                    && l.Message.Contains(bossName)),
                "the table log should show the attack on the PC");
        }

        {
            // a PC attacks the boss; the watcher wakes the agent with the attack on its NPC
            Guid bossInteractionId;
            using (var gm = NewGmScope(table.GameMasterPlayerId))
            {
                var sp = gm.ServiceProvider;
                var characterPortal = sp.GetRequiredService<IDataPortal<CharacterEdit>>();
                var pc = await characterPortal.FetchAsync(pc1Id);
                var attackOptions = await AttackOptions.ForCharacterAsync(pc,
                    sp.GetRequiredService<ICharacterItemDal>(), sp.GetRequiredService<IItemTemplateDal>(),
                    sp.GetRequiredService<ISkillDal>());
                var attack = attackOptions.BuildMelee();
                var manager = sp.GetRequiredService<ITargetingInteractionManager>();
                var (interaction, _) = await manager.StartInteractionAsync(
                    table.TableId, pc.Id, pc.Name, bossId, bossName, attack);
                var exchange = sp.GetRequiredService<ExchangePayments>();
                var lockIn = await exchange.LockInAttackAsync(GmPrincipal(table.GameMasterPlayerId),
                    interaction.InteractionId, attack);
                Assert.IsTrue(lockIn.Confirmed, lockIn.Message);
                bossInteractionId = interaction.InteractionId;
            }

            // the agent waits again (passing the cursor back) and is woken by the attack on the boss
            var turn = await CallAsync<AgentTurnResult>(mcp, "wait_for_npc_turn",
                new Dictionary<string, object?> { ["cursor"] = cursor, ["waitMinutes"] = 1 });
            Assert.AreEqual("Decide", turn.Status);
            Assert.IsTrue(turn.Needs.Any(n => n.Kind == "Attacked" && n.NpcIds.Contains(bossId)),
                "the second wait should report the attack on the boss");

            // the agent sees the attack and defends with it (passively: it spent its AP attacking)
            var pending = await CallAsync<NpcAgentTools.PendingAttacks>(mcp, "get_pending_attacks");
            Assert.IsTrue(pending.Attacks.Any(a => a.InteractionId == bossInteractionId),
                "get_pending_attacks should list the attack on the boss");
            var defendTask = CallAsync<AgentActionResult>(mcp, "defend",
                new Dictionary<string, object?> { ["interactionId"] = bossInteractionId, ["defense"] = "Passive" });
            var defendProposal = await WaitForProposalAsync(table.TableId, ProposalKind.Defend);
            Assert.IsTrue(_queue().Approve(defendProposal.Id));
            var defended = await defendTask;
            Assert.AreEqual("Done", defended.Outcome);
            Assert.IsNotNull(defended.Exchange);
            Assert.AreEqual(bossInteractionId, defended.Exchange.InteractionId);

            // the exchange resolved on the server's side too
            using var scope = _factory.Services.CreateScope();
            var targeting = scope.ServiceProvider.GetRequiredService<ITargetingInteractionManager>();
            var resolved = targeting.GetInteraction(bossInteractionId);
            Assert.IsNotNull(resolved);
            Assert.AreEqual(TargetingState.Resolved, resolved.State);
        }
    }

    /// <summary>
    /// A waiting call with a progressToken stays alive (<see cref="NpcAgentProgress"/>): while
    /// wait_for_npc_turn waits for the table - nothing is new, so it holds the call open - the call
    /// sends an MCP progress notification about every ProgressInterval (shortened here so the test
    /// need not wait the real one) until a GM announcement wakes it. The wake's result is checked
    /// too: in combat it carries the round's stage (matching the tool's outputSchema).
    /// </summary>
    [TestMethod]
    [Timeout(120_000)]
    public async Task WaitingCallWithProgressTokenGetsProgressNotifications()
    {
        DevTestTableResult table;
        using (var scope = _factory.Services.CreateScope())
        {
            var devTables = scope.ServiceProvider.GetRequiredService<DevTestTableService>();
            table = await devTables.CreateAsync(new DevTestTableOptions { PcCount = 1, WithScene = false }, _testTimeout.Token);
        }

        // Start combat first: out of combat the first wait would have nothing new to report - a
        // cursorless wait's seeded view already holds combat:off, and a dev table's PCs are not news
        // - so it would hold the call open for the whole wait. In combat the combat itself is news
        // and the first wait answers at once.
        using (var gm = NewGmScope(table.GameMasterPlayerId))
        {
            var time = gm.ServiceProvider.GetRequiredService<TableTimeService>();
            await time.StartCombatAsync(table.TableId);
        }

        await using var mcp = await ConnectAsync(table.AgentKey);
        await LoadToolSchemasAsync(await mcp.ListToolsAsync(cancellationToken: _testTimeout.Token));

        // the first wait (no cursor) answers at once: in combat the table's state is news
        var first = await CallAsync<AgentTurnResult>(mcp, "wait_for_npc_turn",
            new Dictionary<string, object?> { ["waitMinutes"] = 1 });
        Assert.AreEqual("Decide", first.Status);
        Assert.IsTrue(first.InCombat);
        Assert.IsFalse(string.IsNullOrEmpty(first.Cursor));

        // the second wait, with the cursor, has nothing new to report: it holds the call open. While
        // it waits the call reports progress about every ProgressInterval; a GM announcement a moment
        // later wakes it - the announcement is news because the cursor holds the log's sequence.
        var notifications = new List<ModelContextProtocol.ProgressNotificationValue>();
        var gate = new object();
        IProgress<ModelContextProtocol.ProgressNotificationValue> progress =
            new Progress<ModelContextProtocol.ProgressNotificationValue>(value =>
            {
                lock (gate) notifications.Add(value);
            });
        var originalInterval = NpcAgentProgress.ProgressInterval;
        NpcAgentProgress.ProgressInterval = TimeSpan.FromMilliseconds(300);
        try
        {
            var waitTask = CallAsync<AgentTurnResult>(mcp, "wait_for_npc_turn",
                new Dictionary<string, object?> { ["cursor"] = first.Cursor, ["waitMinutes"] = 1 }, progress);

            // let the wait settle into its loop (a few progress beats by then), then announce
            await Task.Delay(TimeSpan.FromMilliseconds(900), _testTimeout.Token);
            _factory.Services.GetRequiredService<GameMechanics.Messaging.IActivityLogService>().Publish(
                new ActivityLogMessage
                {
                    TableId = table.TableId,
                    Message = "The wind picks up outside the tavern.",
                    Source = "GM",
                    Category = ActivityCategory.Announcement,
                    IsGmNarration = true,
                });

            var turn = await waitTask;
            Assert.AreEqual("Decide", turn.Status);
            Assert.IsTrue(turn.Needs.Any(n => n.Kind == "Announcement" && n.IsNew),
                "the GM's announcement should wake the wait");
            Assert.IsNotNull(turn.Stage, "in combat the wait carries the round's stage");

            lock (gate)
            {
                Assert.IsTrue(notifications.Count > 0,
                    "the waiting call should have sent at least one progress notification");
                Assert.IsTrue(notifications.Any(n => n.Message == NpcAgentProgress.WaitingForTableMessage),
                    "the notifications should say the call is waiting for the table");
                // Progress<T> reports on the thread pool, so arrival order isn't guaranteed: check the
                // values are distinct positive counts (the server increases it with each beat, as the MCP spec wants)
                var values = notifications.Select(n => n.Progress).ToList();
                Assert.AreEqual(values.Count, values.Distinct().Count(), "progress must increase with each notification (MCP spec)");
                Assert.IsTrue(values.All(v => v >= 1), "the beats count from 1");
            }
        }
        finally
        {
            NpcAgentProgress.ProgressInterval = originalInterval;
        }
    }

    /// <summary>
    /// The development-only endpoints over the factory's HttpClient: POST builds a table (the
    /// response carries the agent key and the MCP URL), DELETE removes it (204, then 404), and a
    /// table the builder did not make is refused.
    /// </summary>
    [TestMethod]
    [Timeout(120_000)]
    public async Task DevEndpoints_CreateAndRemoveATable()
    {
        var client = _factory.CreateClient();

        // POST with a body: two PCs, no scene
        var response = await client.PostAsync("/dev/test-tables",
            new StringContent("""{"pcCount": 2, "withScene": false}""", Encoding.UTF8, "application/json"),
            _testTimeout.Token);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        var tableId = Guid.Parse(json["tableId"]!.GetValue<string>());
        var agentKey = json["agentKey"]!.GetValue<string>();
        Assert.StartsWith(DevTestTableService.DevTableNamePrefix, json["tableName"]!.GetValue<string>());
        var gameMasterName = json["gameMaster"]!["name"]!.GetValue<string>();
        Assert.StartsWith(DevTestTableService.DevGameMasterNamePrefix, gameMasterName);
        // the login form takes the email: the answer carries each dev player's sign-in address
        Assert.AreEqual($"{gameMasterName}@dev.local", json["gameMaster"]!["email"]!.GetValue<string>());
        Assert.HasCount(2, json["playerCharacters"]!.AsArray());
        foreach (var pc in json["playerCharacters"]!.AsArray())
            Assert.AreEqual($"{pc!["name"]!.GetValue<string>()}@dev.local", pc!["email"]!.GetValue<string>());
        Assert.IsNull(json["sceneId"], "withScene false should leave the scene out");
        Assert.StartsWith(TableAgentKeyService.KeyPrefix, agentKey);
        Assert.AreEqual("/mcp", new Uri(json["mcpUrl"]!.GetValue<string>()).AbsolutePath);

        // the table exists, with its PCs at it and its key on it
        using (var scope = _factory.Services.CreateScope())
        {
            var tableDal = scope.ServiceProvider.GetRequiredService<ITableDal>();
            var stored = await tableDal.GetTableAsync(tableId);
            Assert.AreEqual(TableStatus.Active, stored.Status);
            Assert.HasCount(2, await tableDal.GetTableCharactersAsync(tableId));
            var agentKeys = scope.ServiceProvider.GetRequiredService<TableAgentKeyService>();
            Assert.AreEqual(tableId, await agentKeys.ValidateAsync(agentKey));
        }

        // DELETE: 204, the table is gone, and a second DELETE says so (404)
        var deleted = await client.DeleteAsync($"/dev/test-tables/{tableId}", _testTimeout.Token);
        Assert.AreEqual(HttpStatusCode.NoContent, deleted.StatusCode);
        using (var scope = _factory.Services.CreateScope())
        {
            var tableDal = scope.ServiceProvider.GetRequiredService<ITableDal>();
            await AssertMissingAsync<NotFoundException>(
                () => tableDal.GetTableAsync(tableId), "the table should be gone");
        }
        var again = await client.DeleteAsync($"/dev/test-tables/{tableId}", _testTimeout.Token);
        Assert.AreEqual(HttpStatusCode.NotFound, again.StatusCode);

        // a table the builder did not make is refused (400 with the message), and stays
        Guid plainId;
        using (var scope = _factory.Services.CreateScope())
        {
            var tableDal = scope.ServiceProvider.GetRequiredService<ITableDal>();
            var plain = await tableDal.SaveTableAsync(new GameTable
            {
                Id = Guid.NewGuid(), Name = "Keep", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
                Theme = GameSettings.Fantasy, Status = TableStatus.Active, CurrentRound = 1, StartTimeSeconds = 0,
            });
            plainId = plain.Id;
        }
        var refused = await client.DeleteAsync($"/dev/test-tables/{plainId}", _testTimeout.Token);
        Assert.AreEqual(HttpStatusCode.BadRequest, refused.StatusCode);
        StringAssert.Contains(await refused.Content.ReadAsStringAsync(), "not made by");
        using (var scope = _factory.Services.CreateScope())
        {
            var tableDal = scope.ServiceProvider.GetRequiredService<ITableDal>();
            Assert.IsNotNull(await tableDal.GetTableAsync(plainId));
        }
    }

    /// <summary>
    /// The builder's removal: it refuses tables it did not make, removes one it did with every
    /// trace of it (players, characters, templates), and reports an unknown table as missing.
    /// </summary>
    [TestMethod]
    [Timeout(120_000)]
    public async Task DevTableService_RemoveCleansUpAndRefusesOthers()
    {
        using var scope = _factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var devTables = sp.GetRequiredService<DevTestTableService>();
        var tableDal = sp.GetRequiredService<ITableDal>();
        var playerDal = sp.GetRequiredService<IPlayerDal>();
        var characterDal = sp.GetRequiredService<ICharacterDal>();

        // a dev table with a scene: created, then removed with everything it brought
        var made = await devTables.CreateAsync(new DevTestTableOptions { PcCount = 1, WithScene = true }, _testTimeout.Token);
        Assert.IsNotNull(made.SceneId);

        // its templates: spawn one NPC from a made batch through the generator's path is more than
        // this test needs - instead check the people and the table go, and the key with them
        var removal = await devTables.RemoveAsync(made.TableId, _testTimeout.Token);
        Assert.AreEqual(DevTestTableRemovalStatus.Removed, removal.Status);
        await AssertMissingAsync<NotFoundException>(
            () => tableDal.GetTableAsync(made.TableId), "the table should be gone");
        Assert.IsNull(await playerDal.GetPlayerAsync(made.GameMasterPlayerId), "the dev GM should be gone");
        foreach (var pc in made.PlayerCharacters)
        {
            Assert.IsNull(await playerDal.GetPlayerAsync(pc.PlayerId), "the dev PC player should be gone");
            await AssertMissingAsync<NotFoundException>(
                () => characterDal.GetCharacterAsync(pc.CharacterId), "the PC's character should be gone");
        }

        // an unknown table is reported missing, not removed
        var missing = await devTables.RemoveAsync(Guid.NewGuid(), _testTimeout.Token);
        Assert.AreEqual(DevTestTableRemovalStatus.TableNotFound, missing.Status);
    }

    /// <summary>
    /// The builder seats its PCs through the app's own join path (TableCharacterAttacher), not by
    /// adding roster rows directly (finding 1): every PC is activated (playable - the join path
    /// refuses the rest), at the table, carrying the table's setting and a first-played entry in
    /// its chronicle.
    /// </summary>
    [TestMethod]
    [Timeout(120_000)]
    public async Task DevTableService_Create_SeesPcsThroughTheJoinPath()
    {
        DevTestTableResult table;
        using (var scope = _factory.Services.CreateScope())
        {
            var devTables = scope.ServiceProvider.GetRequiredService<DevTestTableService>();
            table = await devTables.CreateAsync(
                new DevTestTableOptions { PcCount = 2, Theme = "SciFi", WithScene = false },
                _testTimeout.Token);
        }

        // the result carries each dev player's sign-in email (the login form takes the email), and
        // the mixed-case theme is stored in its canonical form
        Assert.AreEqual($"{table.GameMasterPlayerName}@dev.local", table.GameMasterEmail);
        foreach (var pc in table.PlayerCharacters)
            Assert.AreEqual($"{pc.PlayerName}@dev.local", pc.Email);

        using (var scope = _factory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var characterDal = sp.GetRequiredService<ICharacterDal>();
            var tableDal = sp.GetRequiredService<ITableDal>();
            var roster = await tableDal.GetTableCharactersAsync(table.TableId);
            Assert.HasCount(2, roster);
            foreach (var pc in table.PlayerCharacters)
            {
                var stored = await characterDal.GetCharacterAsync(pc.CharacterId);
                Assert.IsTrue(stored.IsPlayable, $"{pc.Name} should be playable (the builder activates it)");
                Assert.AreEqual(GameSettings.SciFi, stored.Setting, $"{pc.Name} should carry the table's setting");
                Assert.IsTrue(stored.Events.Any(e => e.Kind == CharacterEventKind.FirstPlayed),
                    $"{pc.Name}'s chronicle should record the first play");
                Assert.IsTrue(roster.Any(r => r.CharacterId == pc.CharacterId), $"{pc.Name} should be at the table");
            }
        }

        using (var scope = _factory.Services.CreateScope())
        {
            var devTables = scope.ServiceProvider.GetRequiredService<DevTestTableService>();
            var removal = await devTables.RemoveAsync(table.TableId, _testTimeout.Token);
            Assert.AreEqual(DevTestTableRemovalStatus.Removed, removal.Status);
        }
    }

    /// <summary>
    /// The endpoint's body handling (finding 2): a body sent with a non-JSON content type (what
    /// <c>curl -d</c> sends) is refused with 415, a body that is not JSON with 400 - never a 500 -
    /// and a request that sends nothing still builds a table with the defaults.
    /// </summary>
    [TestMethod]
    [Timeout(120_000)]
    public async Task DevEndpoints_BodyHandling()
    {
        var client = _factory.CreateClient();

        // the form content type curl -d sends: 415, not a 500
        var form = await client.PostAsync("/dev/test-tables",
            new StringContent("""{"pcCount":1}""", Encoding.UTF8, "application/x-www-form-urlencoded"),
            _testTimeout.Token);
        Assert.AreEqual(HttpStatusCode.UnsupportedMediaType, form.StatusCode);

        // a JSON content type with a body that is not JSON: 400
        var bad = await client.PostAsync("/dev/test-tables",
            new StringContent("""{"pcCount": """, Encoding.UTF8, "application/json"),
            _testTimeout.Token);
        Assert.AreEqual(HttpStatusCode.BadRequest, bad.StatusCode);

        // nothing sent: the defaults (3 PCs, fantasy, scene)
        var noBody = await client.PostAsync("/dev/test-tables", null, _testTimeout.Token);
        Assert.AreEqual(HttpStatusCode.OK, noBody.StatusCode);
        var json = JsonNode.Parse(await noBody.Content.ReadAsStringAsync())!;
        Assert.HasCount(3, json["playerCharacters"]!.AsArray());
        Assert.IsNotNull(json["sceneId"]);

        var tableId = Guid.Parse(json["tableId"]!.GetValue<string>());
        var deleted = await client.DeleteAsync($"/dev/test-tables/{tableId}", _testTimeout.Token);
        Assert.AreEqual(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    /// <summary>
    /// The theme in the POST body is matched case-insensitively ("Fantasy" works) and stored in its
    /// canonical form; a theme no setting carries is still refused (400), whatever its case.
    /// </summary>
    [TestMethod]
    [Timeout(120_000)]
    public async Task DevEndpoints_ThemeIsMatchedCaseInsensitively()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsync("/dev/test-tables",
            new StringContent("""{"pcCount": 1, "theme": "FaNtAsY", "withScene": false}""", Encoding.UTF8, "application/json"),
            _testTimeout.Token);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        var tableId = Guid.Parse(json["tableId"]!.GetValue<string>());

        using (var scope = _factory.Services.CreateScope())
        {
            var tableDal = scope.ServiceProvider.GetRequiredService<ITableDal>();
            var stored = await tableDal.GetTableAsync(tableId);
            Assert.AreEqual(GameSettings.Fantasy, stored.Theme, "the theme should be stored in its canonical form");
        }

        var deleted = await client.DeleteAsync($"/dev/test-tables/{tableId}", _testTimeout.Token);
        Assert.AreEqual(HttpStatusCode.NoContent, deleted.StatusCode);

        // a theme no setting carries is refused, whatever its case
        var bad = await client.PostAsync("/dev/test-tables",
            new StringContent("""{"pcCount": 1, "theme": "STEAMPUNK"}""", Encoding.UTF8, "application/json"),
            _testTimeout.Token);
        Assert.AreEqual(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    /// <summary>
    /// The builder's source check is loopback strictly (finding 7): a request from another address -
    /// the test middleware sets one from the header only it reads - is refused with 403 on both
    /// endpoints, and <see cref="DevTestTableEndpoints.AllowsSource"/> itself refuses the null a
    /// Unix-socket or named-pipe listener reports.
    /// </summary>
    [TestMethod]
    [Timeout(120_000)]
    public async Task DevEndpoints_RefuseNonLoopbackSource()
    {
        // the rule itself
        Assert.IsTrue(DevTestTableEndpoints.AllowsSource(IPAddress.Loopback));
        Assert.IsTrue(DevTestTableEndpoints.AllowsSource(IPAddress.Parse("127.0.0.1")));
        Assert.IsTrue(DevTestTableEndpoints.AllowsSource(IPAddress.IPv6Loopback));
        Assert.IsFalse(DevTestTableEndpoints.AllowsSource(IPAddress.Parse("203.0.113.7")));
        Assert.IsFalse(DevTestTableEndpoints.AllowsSource(null), "no address is not the loopback interface");

        // and a request from another address gets 403, both endpoints
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(LoopbackConnectionStartupFilter.RemoteAddressHeader, "203.0.113.7");
        var post = await client.PostAsync("/dev/test-tables",
            new StringContent("""{"pcCount": 1, "withScene": false}""", Encoding.UTF8, "application/json"),
            _testTimeout.Token);
        Assert.AreEqual(HttpStatusCode.Forbidden, post.StatusCode);
        var delete = await client.DeleteAsync($"/dev/test-tables/{Guid.NewGuid()}", _testTimeout.Token);
        Assert.AreEqual(HttpStatusCode.Forbidden, delete.StatusCode);
    }

    /// <summary>
    /// A <see cref="DevTestTableService.CreateAsync"/> that fails part-way leaves nothing behind
    /// (finding 3): a scene DAL failing at its first add - the builder's last step, after the
    /// players, characters, table, roster and key exist - and a cancellation part-way (the token
    /// cancelled while the first dev player is made) both clean up every devgm-/devpc- player,
    /// their characters and the [dev] table before they rethrow.
    /// </summary>
    [TestMethod]
    [Timeout(120_000)]
    public async Task DevTableService_Create_FailurePartWay_CleansUpEverything()
    {
        using var scope = _factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<SqliteDatabase>();
        var unitOfWork = sp.GetRequiredService<IUnitOfWork>();

        // the failing dependency: the scene the builder puts up last fails at its first add
        var failingTables = new DevTestTableService(
            sp.GetRequiredService<ITableDal>(),
            sp.GetRequiredService<IPlayerDal>(),
            sp.GetRequiredService<ICharacterDal>(),
            new FailingSceneDal(db),
            sp.GetRequiredService<TableAgentKeyService>(),
            sp.GetRequiredService<IServiceScopeFactory>(),
            unitOfWork);
        await AssertThrowsAsync<InvalidOperationException>(
            () => failingTables.CreateAsync(new DevTestTableOptions { PcCount = 2, WithScene = true }, _testTimeout.Token),
            "the failing scene DAL should fail the create");
        await AssertNoDevRemnantsAsync();

        // a cancellation part-way (during the first player's make) triggers the same cleanup
        using var cts = new CancellationTokenSource();
        var cancellingTables = new DevTestTableService(
            sp.GetRequiredService<ITableDal>(),
            new CancellingPlayerDal(db, cts),
            sp.GetRequiredService<ICharacterDal>(),
            sp.GetRequiredService<ISceneDal>(),
            sp.GetRequiredService<TableAgentKeyService>(),
            sp.GetRequiredService<IServiceScopeFactory>(),
            unitOfWork);
        await AssertThrowsAsync<OperationCanceledException>(
            () => cancellingTables.CreateAsync(new DevTestTableOptions { PcCount = 2, WithScene = false }, cts.Token),
            "the cancellation should fail the create");
        await AssertNoDevRemnantsAsync();
    }

    /// <summary>
    /// The builder's removal does not depend on the roster (findings 4 and 5): when every PC has
    /// left the table before the removal, the dev PCs still go (found through the dev players' own
    /// characters) and so do the batch's NPCs and templates.
    /// </summary>
    [TestMethod]
    [Timeout(120_000)]
    public async Task DevTableService_Remove_PcsLeftTheTable_BatchTemplatesStillGo()
    {
        using var scope = _factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var devTables = sp.GetRequiredService<DevTestTableService>();
        var tableDal = sp.GetRequiredService<ITableDal>();
        var playerDal = sp.GetRequiredService<IPlayerDal>();
        var characterDal = sp.GetRequiredService<ICharacterDal>();

        var made = await devTables.CreateAsync(new DevTestTableOptions { PcCount = 2, WithScene = false }, _testTimeout.Token);

        // a batch template and an NPC spawned from it, at the table (the generator's shape: the
        // template a character row, the NPC its SourceTemplateId)
        var templateId = await SaveNpcTemplateAsync(characterDal, "Dev Bandit");
        var npcId = await SaveSpawnedNpcAsync(characterDal, tableDal, made.TableId, "Dev Bandit 1", templateId);

        // every PC leaves the table before the removal: the roster no longer shows them
        foreach (var pc in made.PlayerCharacters)
            await tableDal.RemoveCharacterFromTableAsync(made.TableId, pc.CharacterId);

        var removal = await devTables.RemoveAsync(made.TableId, _testTimeout.Token);
        Assert.AreEqual(DevTestTableRemovalStatus.Removed, removal.Status);

        // the table and its people went, and so did the batch's NPC and template
        await AssertMissingAsync<NotFoundException>(
            () => tableDal.GetTableAsync(made.TableId), "the table should be gone");
        Assert.IsNull(await playerDal.GetPlayerAsync(made.GameMasterPlayerId), "the dev GM should be gone");
        foreach (var pc in made.PlayerCharacters)
        {
            Assert.IsNull(await playerDal.GetPlayerAsync(pc.PlayerId), "the dev PC player should be gone");
            await AssertMissingAsync<NotFoundException>(
                () => characterDal.GetCharacterAsync(pc.CharacterId), "the PC's character should be gone");
        }
        await AssertMissingAsync<NotFoundException>(
            () => characterDal.GetCharacterAsync(npcId), "the spawned NPC should be gone");
        await AssertMissingAsync<NotFoundException>(
            () => characterDal.GetCharacterAsync(templateId), "the batch's template should be gone");
    }

    /// <summary>
    /// An NPC the GM archived with <see cref="NpcArchiver"/> (off the table, but still a character)
    /// goes with the table too (finding 5): the removal finds it as a character made after the
    /// table's PCs, from one of the batch's templates, seated at no other table - and its template
    /// goes once no character left anywhere comes from it.
    /// </summary>
    [TestMethod]
    [Timeout(120_000)]
    public async Task DevTableService_Remove_ArchivedSpawnedNpcGoesToo()
    {
        using var scope = _factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var devTables = sp.GetRequiredService<DevTestTableService>();
        var tableDal = sp.GetRequiredService<ITableDal>();
        var characterDal = sp.GetRequiredService<ICharacterDal>();

        var made = await devTables.CreateAsync(new DevTestTableOptions { PcCount = 1, WithScene = false }, _testTimeout.Token);
        var templateId = await SaveNpcTemplateAsync(characterDal, "Dev Ghost");
        var npcId = await SaveSpawnedNpcAsync(characterDal, tableDal, made.TableId, "Dev Ghost 1", templateId);

        // the GM archives it (archived and off the table, the NpcArchiver's unit of work)
        using (var gm = NewGmScope(made.GameMasterPlayerId))
        {
            var archiver = gm.ServiceProvider.GetRequiredService<IDataPortal<NpcArchiver>>();
            _ = await archiver.ExecuteAsync(npcId, made.TableId);
        }
        using (var checkScope = _factory.Services.CreateScope())
        {
            var archived = await checkScope.ServiceProvider.GetRequiredService<ICharacterDal>().GetCharacterAsync(npcId);
            Assert.IsTrue(archived.IsArchived);
            var roster = await checkScope.ServiceProvider.GetRequiredService<ITableDal>().GetTableCharactersAsync(made.TableId);
            Assert.IsFalse(roster.Any(r => r.CharacterId == npcId), "the archived NPC is off the roster");
        }

        var removal = await devTables.RemoveAsync(made.TableId, _testTimeout.Token);
        Assert.AreEqual(DevTestTableRemovalStatus.Removed, removal.Status);

        await AssertMissingAsync<NotFoundException>(
            () => tableDal.GetTableAsync(made.TableId), "the table should be gone");
        await AssertMissingAsync<NotFoundException>(
            () => characterDal.GetCharacterAsync(npcId), "the archived NPC should be gone");
        await AssertMissingAsync<NotFoundException>(
            () => characterDal.GetCharacterAsync(templateId), "the template should be gone once its NPC went");
    }

    /// <summary>
    /// A template made before the table, which a batch at the table reused (reuseTemplateId), stays
    /// (finding 5): its id is below the floor the removal works from (ids only grow), so only the
    /// spawned NPC - not the template - goes with the table.
    /// </summary>
    [TestMethod]
    [Timeout(120_000)]
    public async Task DevTableService_Remove_ReusedTemplateStays()
    {
        using var scope = _factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var devTables = sp.GetRequiredService<DevTestTableService>();
        var tableDal = sp.GetRequiredService<ITableDal>();
        var characterDal = sp.GetRequiredService<ICharacterDal>();

        // the template exists before the table (another user made it earlier)
        var templateId = await SaveNpcTemplateAsync(characterDal, "Old Template");
        var made = await devTables.CreateAsync(new DevTestTableOptions { PcCount = 1, WithScene = false }, _testTimeout.Token);
        var npcId = await SaveSpawnedNpcAsync(characterDal, tableDal, made.TableId, "From Old Template", templateId);

        var removal = await devTables.RemoveAsync(made.TableId, _testTimeout.Token);
        Assert.AreEqual(DevTestTableRemovalStatus.Removed, removal.Status);

        await AssertMissingAsync<NotFoundException>(
            () => tableDal.GetTableAsync(made.TableId), "the table should be gone");
        await AssertMissingAsync<NotFoundException>(
            () => characterDal.GetCharacterAsync(npcId), "the NPC spawned from it should be gone");
        Assert.IsNotNull(await characterDal.GetCharacterAsync(templateId),
            "the template made before the table (reused by the batch) should stay");
    }

    // --- helpers --------------------------------------------------------------------------------

    /// <summary>Asserts the action throws <typeparamref name="T"/> (MSTest has no async throws assert).</summary>
    private static async Task AssertMissingAsync<T>(Func<Task> action, string because)
        where T : Exception
    {
        try
        {
            await action();
        }
        catch (T)
        {
            return;
        }
        Assert.Fail(because);
    }

    /// <summary>
    /// Asserts the action throws <typeparamref name="T"/> and returns it (this MSTest version has
    /// no async throws assert of its own, as <see cref="AssertMissingAsync"/> notes).
    /// </summary>
    private static async Task<T> AssertThrowsAsync<T>(Func<Task> action, string because)
        where T : Exception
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
            throw new AssertFailedException($"{because}: threw {ex.GetType().Name} instead: {ex.Message}", ex);
        }
        throw new AssertFailedException($"{because}: nothing was thrown.");
    }

    /// <summary>Asserts no trace of a dev test table remains: no devgm-/devpc- player, no devpc- character, no [dev] table.</summary>
    private async Task AssertNoDevRemnantsAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var players = await sp.GetRequiredService<IPlayerDal>().GetAllPlayersAsync();
        Assert.IsFalse(players.Any(p => p.Name.StartsWith(DevTestTableService.DevGameMasterNamePrefix, StringComparison.Ordinal)
                || p.Name.StartsWith("devpc-", StringComparison.Ordinal)),
            "no dev player should remain after the failed create");
        var characters = await sp.GetRequiredService<ICharacterDal>().GetAllCharactersAsync();
        Assert.IsFalse(characters.Any(c => c.Name.StartsWith("devpc-", StringComparison.Ordinal)),
            "no dev PC character should remain after the failed create");
        var tables = await sp.GetRequiredService<ITableDal>().GetActiveTablesAsync();
        Assert.IsFalse(tables.Any(t => t.Name.StartsWith(DevTestTableService.DevTableNamePrefix, StringComparison.Ordinal)),
            "no dev table should remain after the failed create");
    }

    /// <summary>An NPC template row, as the generator's batches store them (a character: IsNpc, IsTemplate).</summary>
    private static async Task<int> SaveNpcTemplateAsync(ICharacterDal characterDal, string name)
    {
        var saved = await characterDal.SaveCharacterAsync(new Character
        {
            Name = name,
            IsNpc = true,
            IsTemplate = true,
            Setting = GameSettings.Fantasy,
        });
        return saved.Id;
    }

    /// <summary>A spawned NPC row (as NpcSpawner saves it: IsNpc, not a template, from its template), seated at the table.</summary>
    private static async Task<int> SaveSpawnedNpcAsync(ICharacterDal characterDal, ITableDal tableDal, Guid tableId,
        string name, int templateId)
    {
        var saved = await characterDal.SaveCharacterAsync(new Character
        {
            Name = name,
            IsNpc = true,
            IsPlayable = true,
            SourceTemplateId = templateId,
            SourceTemplateName = "template",
            Setting = GameSettings.Fantasy,
        });
        await tableDal.AddCharacterToTableAsync(new TableCharacter
        {
            TableId = tableId, CharacterId = saved.Id, PlayerId = 0, JoinedAt = DateTime.UtcNow,
        });
        return saved.Id;
    }

    /// <summary>A scene DAL whose first add fails: the builder's last step, so a create fails part-way.</summary>
    private sealed class FailingSceneDal : SceneDal, ISceneDal
    {
        public FailingSceneDal(SqliteDatabase db) : base(db) { }

        // only the interface sees this one; every other member is the real DAL's
        Task<SceneDto> ISceneDal.AddSceneAsync(SceneDto scene) =>
            throw new InvalidOperationException("The scene DAL fails on purpose.");
    }

    /// <summary>A player DAL that cancels the caller's token once, while the first dev player is made.</summary>
    private sealed class CancellingPlayerDal : PlayerDal, IPlayerDal
    {
        private readonly CancellationTokenSource _cts;
        private bool _cancelled;

        public CancellingPlayerDal(SqliteDatabase db, CancellationTokenSource cts) : base(db) => _cts = cts;

        async Task<Threa.Dal.Dto.Player> IPlayerDal.SavePlayerAsync(Threa.Dal.Dto.Player player)
        {
            var saved = await base.SavePlayerAsync(player);
            if (!_cancelled)
            {
                _cancelled = true;
                _cts.Cancel();
            }
            return saved;
        }
    }

    private NpcProposalQueue _queue() => _factory.Services.GetRequiredService<NpcProposalQueue>();

    /// <summary>The dev GM's own principal, made the way GameMechanics makes it for its server work.</summary>
    private static ClaimsPrincipal GmPrincipal(int playerId) =>
        new(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, playerId.ToString(CultureInfo.InvariantCulture)),
                new Claim(ClaimTypes.Name, $"player{playerId}"),
                new Claim(ClaimTypes.Role, GmRole),
            ],
            "test"));

    /// <summary>A DI scope running as the dev table's game master (the builder's own pattern).</summary>
    private IServiceScope NewGmScope(int gameMasterPlayerId)
    {
        var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<Csla.ApplicationContext>().User = GmPrincipal(gameMasterPlayerId);
        return scope;
    }

    /// <summary>A real MCP client over the factory's in-memory transport, bearer-authenticated with the agent key.</summary>
    private async Task<McpClient> ConnectAsync(string agentKey)
    {
        var options = new HttpClientTransportOptions
        {
            Endpoint = new Uri(_factory.Server.BaseAddress, "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            Name = "scripted-client",
        };
        options.AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {agentKey}" };
        var transport = new HttpClientTransport(options, _factory.CreateClient(), NullLoggerFactory.Instance, ownsHttpClient: false);
        return await McpClient.CreateAsync(transport,
            new McpClientOptions { ClientInfo = new Implementation { Name = "scripted-client", Version = "1.0" } },
            NullLoggerFactory.Instance, _testTimeout.Token);
    }

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    /// <summary>Calls a tool and reads its structured content as <typeparamref name="T"/>; every call is bounded at 30 s.</summary>
    private async Task<T> CallAsync<T>(McpClient mcp, string tool, IReadOnlyDictionary<string, object?>? arguments = null,
        IProgress<ModelContextProtocol.ProgressNotificationValue>? progress = null)
    {
        var result = await CallRawAsync(mcp, tool, arguments, progress);
        var structured = result.StructuredContent
            ?? throw new AssertFailedException($"{tool} returned no structured content: {Describe(result)}");
        return structured.Deserialize<T>(WebJson)!;
    }

    /// <summary>Calls a tool and returns its structured content as a <see cref="JsonNode"/>.</summary>
    private async Task<JsonNode?> CallNodeAsync(McpClient mcp, string tool, IReadOnlyDictionary<string, object?>? arguments = null)
    {
        var result = await CallRawAsync(mcp, tool, arguments);
        return result.StructuredContent is { } structured ? JsonNode.Parse(structured.GetRawText()) : null;
    }

    /// <summary>
    /// Calls a tool, and validates its structured content against the tool's outputSchema from
    /// tools/list (LoadToolSchemasAsync) - the check MCP clients run (Claude Code refuses a result
    /// that doesn't match it) - so a content that omits a property the schema requires, or sends one
    /// of a type the schema doesn't allow, fails the test. Every step goes through here.
    /// </summary>
    private async Task<CallToolResult> CallRawAsync(McpClient mcp, string tool, IReadOnlyDictionary<string, object?>? arguments,
        IProgress<ModelContextProtocol.ProgressNotificationValue>? progress = null)
    {
        using var callTimeout = CancellationTokenSource.CreateLinkedTokenSource(_testTimeout.Token);
        callTimeout.CancelAfter(TimeSpan.FromSeconds(30));
        var result = await mcp.CallToolAsync(tool, arguments, progress, null, callTimeout.Token);
        if (result.IsError == true)
            throw new AssertFailedException($"{tool} failed: {Describe(result)}");
        if (result.StructuredContent is { } structured)
        {
            if (!_toolSchemas.TryGetValue(tool, out var schema))
                throw new AssertFailedException($"tools/list carried no outputSchema for {tool}.");
            var errors = schema.Validate(structured.GetRawText());
            if (errors.Count > 0)
                throw new AssertFailedException($"{tool}'s structuredContent does not match its outputSchema: " +
                    string.Join("; ", errors.Select(e => $"{e.Kind} at {e.Path}")));
        }
        return result;
    }

    /// <summary>Loads the tools' output schemas from tools/list, by name (see <see cref="CallRawAsync"/>).</summary>
    private async Task LoadToolSchemasAsync(IEnumerable<McpClientTool> tools)
    {
        foreach (var tool in tools)
        {
            if (tool.ReturnJsonSchema is { } schema)
                _toolSchemas[tool.Name] = await JsonSchema.FromJsonAsync(schema.GetRawText());
        }
    }

    private static string Describe(CallToolResult result) =>
        string.Join(" | ", result.Content.Select(block => block is TextContentBlock text ? text.Text : block.ToString() ?? ""));

    /// <summary>Polls the server's proposal queue until a pending proposal of the kind shows (bounded at 10 s).</summary>
    private async Task<NpcProposal> WaitForProposalAsync(Guid tableId, ProposalKind kind)
    {
        var queue = _queue();
        using var pollTimeout = CancellationTokenSource.CreateLinkedTokenSource(_testTimeout.Token);
        pollTimeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (true)
        {
            pollTimeout.Token.ThrowIfCancellationRequested();
            var match = queue.GetPending(tableId).FirstOrDefault(p => p.Kind == kind);
            if (match != null)
                return match;
            await Task.Delay(50, pollTimeout.Token);
        }
    }

    /// <summary>Polls the targeting manager until an open exchange defends the character (bounded at 10 s).</summary>
    private async Task<Guid> WaitForInteractionAsync(Guid tableId, int defenderId)
    {
        using var pollTimeout = CancellationTokenSource.CreateLinkedTokenSource(_testTimeout.Token);
        pollTimeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (true)
        {
            pollTimeout.Token.ThrowIfCancellationRequested();
            var open = _factory.Services.GetRequiredService<ITargetingInteractionManager>()
                .GetOpenInteractionsForTable(tableId);
            var match = open.FirstOrDefault(i => i.DefenderId == defenderId);
            if (match != null)
                return match.InteractionId;
            await Task.Delay(50, pollTimeout.Token);
        }
    }
}

/// <summary>
/// The web app under test: a fresh temp SQLite file (deleted afterwards, with its -wal/-shm),
/// the Development environment (the dev test-table endpoints exist there), deterministic dice the
/// script queues results on, and the OTLP exporter pointed nowhere so it cannot slow or fail the
/// test. The server's singletons (the proposal queue, the targeting manager) make parallel runs
/// unsafe, so the tests using this factory are not parallelized.
/// </summary>
public sealed class ThreaFactory : WebApplicationFactory<Program>
{
    /// <summary>The temp database file this factory's app runs against.</summary>
    public string DbPath { get; }

    /// <summary>The deterministic dice the whole app rolls through.</summary>
    public DeterministicDiceRoller Dice { get; } = new();

    public ThreaFactory() =>
        DbPath = Path.Combine(Path.GetTempPath(), $"mcp_scripted_{Guid.NewGuid():N}.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Sqlite"] = DbPath,
            // nowhere: the exporter's connection is refused at once instead of waiting for a
            // collector that is not there
            ["OpenTelemetry:OtlpEndpoint"] = "http://localhost:1",
        }));
        builder.ConfigureTestServices(services =>
        {
            // deterministic dice for the whole app (AddGameMechanics registers one with TryAdd)
            var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(IDiceRoller));
            if (descriptor != null)
                services.Remove(descriptor);
            services.AddSingleton(Dice);
            services.AddSingleton<IDiceRoller>(Dice);
            // the dev endpoints refuse anything not strictly from the loopback interface, and the
            // test host sends no address at all: this filter gives every request one (finding 7)
            services.AddSingleton<IStartupFilter, LoopbackConnectionStartupFilter>();
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
            return;
        // the pooled connections may still hold the file open until the pools go
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var path in new[] { DbPath, DbPath + "-wal", DbPath + "-shm" })
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (IOException)
            {
                // best effort: a leftover temp file fails nothing
            }
        }
    }
}


/// <summary>
/// The test host's connection filter (finding 7): WebApplicationFactory sends no
/// <see cref="Microsoft.AspNetCore.Http.Connection.RemoteIpAddress"/>, and the dev test-table
/// endpoints refuse anything that is not strictly from the loopback interface, so every request
/// gets the loopback address - unless it asks for another one with <see cref="RemoteAddressHeader"/>,
/// which only this test middleware reads (the 403 test sets it). Production code carries no test
/// exception: the endpoints only ever see an address like any real server's.
/// </summary>
public sealed class LoopbackConnectionStartupFilter : IStartupFilter
{
    /// <summary>The header a test request may carry to ask for another remote address.</summary>
    public const string RemoteAddressHeader = "X-Threa-Test-Remote-Address";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => application =>
    {
        application.Use(async (context, nextMiddleware) =>
        {
            if (context.Connection.RemoteIpAddress is null)
                context.Connection.RemoteIpAddress = IPAddress.Loopback;
            if (context.Request.Headers.TryGetValue(RemoteAddressHeader, out var requested)
                && IPAddress.TryParse(requested, out var address))
                context.Connection.RemoteIpAddress = address;
            await nextMiddleware();
        });
        next(application);
    };
}
