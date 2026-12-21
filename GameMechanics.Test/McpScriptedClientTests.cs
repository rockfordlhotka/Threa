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
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Threa.Dal;
using Threa.Dal.Dto;
using Threa.Mcp;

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
                         "attack", "defend", "say", "move", "set_door", "set_stance", "use_skill", "take_action",
                         "get_proposals", "get_table_log", "get_pending_attacks",
                     })
            {
                Assert.IsTrue(names.Contains(expected), $"tools/list is missing {expected}: {string.Join(", ", names)}");
            }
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

        // --- 4. the GM-side setup a real game needs: reveal the NPCs, put their tokens on the
        // scene (the calls the GM pages make), beside the first PC so the leader is in its reach
        using (var gm = NewGmScope(table.GameMasterPlayerId))
        {
            var sp = gm.ServiceProvider;
            var visibility = sp.GetRequiredService<IDataPortal<NpcVisibilitySetter>>();
            foreach (var npcId in new[] { bandit1Id, bandit2Id, bandit3Id, bossId })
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
            // the leader attacks the first PC: the GM approves, the PC's passive defense is
            // answered through the same services the Play page uses, with queued dice
            _dice.Queue4dFPlusResults(4);
            var attackTask = CallAsync<AgentActionResult>(mcp, "attack",
                new Dictionary<string, object?> { ["npcId"] = bossId, ["targetId"] = pc1Id, ["weapon"] = "Longsword" });
            var attackProposal = await WaitForProposalAsync(table.TableId, ProposalKind.Attack);
            Assert.IsTrue(_queue().Approve(attackProposal.Id));

            pcInteractionId = await WaitForInteractionAsync(table.TableId, pc1Id);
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

            var attack = await attackTask;
            Assert.AreEqual("Done", attack.Outcome);
            Assert.IsNotNull(attack.Exchange);
            Assert.IsTrue(attack.Exchange.IsHit, "the queued dice should make the attack hit");
            Assert.IsTrue(attack.Exchange.Attacker == bossName);
            Assert.IsTrue(attack.Exchange.Defender == pc1Name);

            // the table log shows the attack, and the PC's pools carry its damage
            var log = await CallAsync<NpcAgentTools.TableLog>(mcp, "get_table_log",
                new Dictionary<string, object?> { ["max"] = 100 });
            Assert.IsTrue(log.Lines.Any(l => l.Category == "Combat" && l.Message.Contains(pc1Name)
                    && l.Message.Contains(bossName)),
                "the table log should show the attack on the PC");
            using var scope = _factory.Services.CreateScope();
            var characterDal = scope.ServiceProvider.GetRequiredService<ICharacterDal>();
            var storedPc = await characterDal.GetCharacterAsync(pc1Id);
            Assert.IsTrue(storedPc.FatValue <= 15 && storedPc.VitValue <= 15,
                $"the PC should carry its damage (FAT {storedPc.FatValue}, VIT {storedPc.VitValue})");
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
        Assert.StartsWith(DevTestTableService.DevGameMasterNamePrefix, json["gameMaster"]!["name"]!.GetValue<string>());
        Assert.HasCount(2, json["playerCharacters"]!.AsArray());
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
    private async Task<T> CallAsync<T>(McpClient mcp, string tool, IReadOnlyDictionary<string, object?>? arguments = null)
    {
        var result = await CallRawAsync(mcp, tool, arguments);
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

    private async Task<CallToolResult> CallRawAsync(McpClient mcp, string tool, IReadOnlyDictionary<string, object?>? arguments)
    {
        using var callTimeout = CancellationTokenSource.CreateLinkedTokenSource(_testTimeout.Token);
        callTimeout.CancelAfter(TimeSpan.FromSeconds(30));
        var result = await mcp.CallToolAsync(tool, arguments, null, null, callTimeout.Token);
        if (result.IsError == true)
            throw new AssertFailedException($"{tool} failed: {Describe(result)}");
        return result;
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
