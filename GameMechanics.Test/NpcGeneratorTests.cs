using System;
using System.Collections.Generic;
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
/// The NPC generator (design/NPC_AGENT_MCP.md "NPC generation"): the catalogs the agent reads,
/// the batch validation (every problem at once), and what an approved batch makes - one template
/// per archetype and the requested NPCs spawned from it, hidden - and what a rejected one makes
/// (nothing). The proposal waits for the GM like the agent's other proposals do.
/// </summary>
[TestClass]
public class NpcGeneratorTests : TestBase
{
    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private sealed record Scenario(Guid TableId, NpcGenerator Generator, NpcProposalQueue Queue);

    /// <summary>An active fantasy table (the agent signs in as its NPC agent, as in production).</summary>
    private async Task<Scenario> SetupAsync()
    {
        var provider = InitServices();
        var tableDal = provider.GetRequiredService<ITableDal>();
        var table = await tableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Generation", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, CurrentRound = 1
        });
        SignInAsAgent(table.Id);
        return new Scenario(table.Id, provider.GetRequiredService<NpcGenerator>(),
            provider.GetRequiredService<NpcProposalQueue>());
    }

    /// <summary>The table's GM (player 42, as the tests sign in by default): making a template takes the GM's rights.</summary>
    private void SignInAsGm() => SignIn(42,
        GameMechanics.Player.Roles.Administrator, GameMechanics.Player.Roles.GameMaster, GameMechanics.Player.Roles.Player);

    private static async Task<NpcProposal> WaitForProposalAsync(Scenario s)
    {
        for (int i = 0; i < 200; i++)
        {
            if (s.Queue.GetPending(s.TableId).FirstOrDefault() is { } p)
                return p;
            await Task.Delay(10);
        }
        throw new AssertFailedException("No proposal reached the GM.");
    }

    private static NpcBatchRequest Bandits(int count = 2, bool vary = false) => new()
    {
        Archetypes =
        [
            new NpcArchetypeSpec
            {
                Name = "Human Bandit",
                Species = "Human",
                Tier = "Regular",
                Count = count,
                Attributes = { ["STR"] = 12, ["DEX"] = 11 },
                Skills = [new SkillLevel { Skill = "Swords", Level = 4 }],
                Items = [new ItemSpec { Item = "Longsword", Equip = true, Slot = "MainHand" }],
                Money = new Dictionary<string, int> { ["GP"] = 12 },
                Vary = vary
            }
        ]
    };

    #region Catalog

    [TestMethod]
    public async Task Catalog_Overview_HasSettingCurrenciesTiersSpeciesAndCounts()
    {
        var s = await SetupAsync();

        var catalog = await s.Generator.GetCatalogAsync(s.TableId, null, null, null, null);

        Assert.AreEqual("overview", catalog.Section);
        Assert.AreEqual(GameSettings.Fantasy, catalog.Setting);
        Assert.IsNotNull(catalog.Currencies);
        CollectionAssert.Contains(catalog.Currencies.Select(c => c.Code).ToList(), "GP");
        Assert.AreEqual(5, catalog.Tiers!.Count);
        Assert.AreEqual("Minion", catalog.Tiers[0].Name);
        Assert.AreEqual(11, catalog.Tiers[0].AttributeMax);
        Assert.AreEqual(3, catalog.Tiers[0].SkillMax);
        Assert.AreEqual(15, catalog.Tiers[4].AttributeMax);
        Assert.AreEqual(8, catalog.Tiers[4].SkillMax);
        CollectionAssert.Contains(catalog.Species!.Select(sp => sp.Id).ToList(), "Human");
        Assert.IsTrue(catalog.SkillCount > 0);
        Assert.IsTrue(catalog.ItemCount > 0);
        Assert.IsTrue(catalog.TemplateCount >= 0);
    }

    [TestMethod]
    public async Task Catalog_SkillsAndItems_FilterAndLeaveOutVirtual()
    {
        var s = await SetupAsync();

        var skills = await s.Generator.GetCatalogAsync(s.TableId, "skills", "sword", null, null);
        Assert.IsTrue(skills.Skills!.Any(sk => sk.Name == "Swords"));
        Assert.IsTrue(skills.Skills!.All(sk => sk.Name.Contains("sword", StringComparison.OrdinalIgnoreCase)));

        var items = await s.Generator.GetCatalogAsync(s.TableId, "items", null, null, null);
        Assert.IsFalse(items.Items!.Any(i => i.Name == "Punch"), "Virtual item templates are not the agent's to give");
        CollectionAssert.Contains(items.Items.Select(i => i.Name).ToList(), "Longsword");
        Assert.IsTrue(items.ItemMatches >= items.Items.Count);

        // A bow is offered with the skill it's shot with, not the one for hitting someone with it
        await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Yew bow", ItemType = ItemType.Weapon, WeaponType = WeaponType.Bow, RelatedSkill = "hand-to-hand", IsActive = true,
            CustomProperties = new GameMechanics.Combat.RangedWeaponProperties { IsRangedWeapon = true, RangedSkill = "archery" }.ToJson()
        });
        var bows = await s.Generator.GetCatalogAsync(s.TableId, "items", "Yew bow", null, null);
        Assert.AreEqual("archery", bows.Items!.Single().WeaponSkill);

        var weapons = await s.Generator.GetCatalogAsync(s.TableId, "items", null, "Weapon", "melee");
        Assert.IsTrue(weapons.Items!.Count > 0);
        Assert.IsTrue(weapons.Items.All(i => i.ItemType == "Weapon" && i.Tags.Contains("melee")));

        var badType = await ThrowsAsync<AgentAccessException>(
            () => s.Generator.GetCatalogAsync(s.TableId, "items", null, "Gizmo", null));
        StringAssert.Contains(badType.Message, "itemType");
    }

    [TestMethod]
    public async Task Catalog_Templates_ListsTheGmsNpcTemplates()
    {
        var s = await SetupAsync();
        SignInAsGm();
        var creator = await MakeTemplateAsync("Bandit Template");
        SignInAsAgent(s.TableId);

        var catalog = await s.Generator.GetCatalogAsync(s.TableId, "templates", null, null, null);

        CollectionAssert.Contains(catalog.Templates!.Select(t => t.Id).ToList(), creator.CreatedTemplateId);
        var row = catalog.Templates.First(t => t.Id == creator.CreatedTemplateId);
        Assert.AreEqual("Bandit Template", row.Name);
        Assert.IsTrue(row.AgentControlled);
    }

    /// <summary>A saved NPC template to reuse, made through <see cref="NpcTemplateCreator"/> as the GM's save-as-template does.</summary>
    private async Task<NpcTemplateCreator> MakeTemplateAsync(string name)
    {
        var characters = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var source = characters.Create(42);
        source.Name = "Bandit";
        source.IsNpc = true;
        source = await source.SaveAsync();

        var creatorPortal = Services.GetRequiredService<IDataPortal<NpcTemplateCreator>>();
        var creator = creatorPortal.Create();
        creator.SourceCharacterId = source.Id;
        creator.TemplateName = name;
        return await creatorPortal.ExecuteAsync(creator);
    }

    #endregion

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

    #region Validation

    [TestMethod]
    public async Task Validation_ListsEveryProblemAtOnce()
    {
        var s = await SetupAsync();
        var request = new NpcBatchRequest
        {
            Archetypes =
            [
                new NpcArchetypeSpec
                {
                    Name = "Broken",
                    Species = "Unicorn",
                    Tier = "Minion",
                    Count = 1,
                    Names = ["A", "B"],
                    Attributes = { ["STR"] = 15, ["AGILITY"] = 10 },
                    Skills = [new SkillLevel { Skill = "Tax Audit", Level = 1 }],
                    Items = [new ItemSpec { Item = "Excalibur" }, new ItemSpec { Item = "Punch", Equip = true }],
                    Money = new Dictionary<string, int> { ["Platinum"] = 1 }
                }
            ]
        };

        var ex = await ThrowsAsync<AgentActionException>(
            () => s.Generator.ProposeNpcsAsync(s.TableId, request));

        StringAssert.Contains(ex.Message, "unknown species \"Unicorn\"");
        StringAssert.Contains(ex.Message, "unknown skill \"Tax Audit\"");
        StringAssert.Contains(ex.Message, "unknown item \"Excalibur\"");
        StringAssert.Contains(ex.Message, "STR 15 is outside the Minion tier's range");
        StringAssert.Contains(ex.Message, "\"AGILITY\" isn't one of the attributes");
        StringAssert.Contains(ex.Message, "Names has 2 names but Count is 1");
        StringAssert.Contains(ex.Message, "money code \"Platinum\"");
        Assert.IsFalse(s.Queue.GetPending(s.TableId).Any(), "Nothing is proposed when the batch has problems");
    }

    [TestMethod]
    public async Task Validation_UnknownTierAndLimitsAreRefused()
    {
        var s = await SetupAsync();

        var tier = await ThrowsAsync<AgentActionException>(() => s.Generator.ProposeNpcsAsync(s.TableId,
            new NpcBatchRequest { Archetypes = [new NpcArchetypeSpec { Name = "X", Species = "Human", Tier = "Godlike", Count = 1 }] }));
        StringAssert.Contains(tier.Message, "tier \"Godlike\"");

        var tooMany = await ThrowsAsync<AgentActionException>(() => s.Generator.ProposeNpcsAsync(s.TableId,
            new NpcBatchRequest { Archetypes = Enumerable.Range(1, 7).Select(i => new NpcArchetypeSpec { Name = $"X{i}", Species = "Human", Tier = "Minion", Count = 1 }).ToList() }));
        StringAssert.Contains(tooMany.Message, "1 to 6 archetypes");

        var tooManyNpcs = await ThrowsAsync<AgentActionException>(() => s.Generator.ProposeNpcsAsync(s.TableId,
            new NpcBatchRequest { Archetypes = [new NpcArchetypeSpec { Name = "X", Species = "Human", Tier = "Minion", Count = 31 }] }));
        StringAssert.Contains(tooManyNpcs.Message, "total 1 to 30");

        var skillLevel = await ThrowsAsync<AgentActionException>(() => s.Generator.ProposeNpcsAsync(s.TableId,
            new NpcBatchRequest { Archetypes = [new NpcArchetypeSpec { Name = "X", Species = "Human", Tier = "Minion", Count = 1, Skills = [new SkillLevel { Skill = "Swords", Level = 4 }] }] }));
        StringAssert.Contains(skillLevel.Message, "level 4 is outside the Minion tier's range");
    }

    [TestMethod]
    public async Task Validation_ReusableTemplateMustBeAnNpcTemplate()
    {
        var s = await SetupAsync();
        SignInAsGm();
        var characters = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var playerCharacter = characters.Create(42);
        playerCharacter.Name = "Guard";
        playerCharacter = await playerCharacter.SaveAsync();
        SignInAsAgent(s.TableId);

        var ex = await ThrowsAsync<AgentActionException>(() => s.Generator.ProposeNpcsAsync(s.TableId,
            new NpcBatchRequest { Archetypes = [new NpcArchetypeSpec { Name = "X", Count = 1, ReuseTemplateId = playerCharacter.Id }] }));
        StringAssert.Contains(ex.Message, "isn't an NPC template");

        var missing = await ThrowsAsync<AgentActionException>(() => s.Generator.ProposeNpcsAsync(s.TableId,
            new NpcBatchRequest { Archetypes = [new NpcArchetypeSpec { Name = "X", Count = 1, ReuseTemplateId = 999_999 }] }));
        StringAssert.Contains(missing.Message, "isn't an NPC template");
    }

    #endregion

    #region Approved and rejected

    [TestMethod]
    public async Task Approved_CreatesTheTemplateAndSpawnsHiddenNpcs()
    {
        var s = await SetupAsync();
        var provider = Services!;
        var characterDal = provider.GetRequiredService<ICharacterDal>();
        var itemDal = provider.GetRequiredService<ICharacterItemDal>();
        var tableDal = provider.GetRequiredService<ITableDal>();

        var task = s.Generator.ProposeNpcsAsync(s.TableId, Bandits(count: 2));
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.CreateNpcs, proposal.Kind);
        Assert.AreEqual(0, proposal.NpcId);
        Assert.AreEqual("New NPCs", proposal.NpcName);
        StringAssert.Contains(proposal.Summary, "Human Bandit ×2 (Regular, Human, Hostile, agent-run) - new template");
        StringAssert.Contains(proposal.Summary, "STR 12 DEX 11 END 10");
        StringAssert.Contains(proposal.Summary, "Skills: Swords 4");
        StringAssert.Contains(proposal.Summary, "Gear: Longsword (main hand); 12 GP");

        Assert.IsTrue(s.Queue.Approve(proposal.Id));
        var result = await task;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        StringAssert.Contains(result.Message, "Created 2 NPCs: Human Bandit 1, Human Bandit 2");
        var made = result.Archetypes!.Single();
        Assert.AreEqual("Human Bandit", made.Name);

        // The template: reusable, categorized, with the given stats, gear and money
        var template = await characterDal.GetCharacterAsync(made.TemplateId!.Value);
        Assert.IsTrue(template.IsNpc);
        Assert.IsTrue(template.IsTemplate);
        Assert.AreEqual("Generated", template.Category);
        Assert.AreEqual("Human Bandit", template.Name);
        Assert.AreEqual("Human", template.Species);
        Assert.AreEqual(2, template.DifficultyRating, "Regular is the second tier");
        Assert.AreEqual(NpcDisposition.Hostile, template.DefaultDisposition);
        Assert.IsTrue(template.AgentControlled);
        Assert.AreEqual(12, template.AttributeList.First(a => a.Name == "STR").BaseValue);
        Assert.AreEqual(11, template.AttributeList.First(a => a.Name == "DEX").BaseValue);
        Assert.AreEqual(10, template.AttributeList.First(a => a.Name == "INT").BaseValue, "A missing attribute is 10");
        Assert.AreEqual(4, template.Skills.First(sk => sk.Name == "Swords").Level);
        Assert.AreEqual(12, template.Wallet.First(w => w.CurrencyCode == "GP").Amount);
        var templateItems = await itemDal.GetCharacterItemsAsync(template.Id);
        var sword = templateItems.Single();
        Assert.IsTrue(sword.IsEquipped, "The longsword is equipped in its main hand");

        // The spawned NPCs: hidden, named, attached to the table, from the template
        CollectionAssert.AreEqual(new[] { "Human Bandit 1", "Human Bandit 2" }, made.SpawnedNpcs.Select(n => n.Name).ToArray());
        var atTable = await tableDal.GetTableCharactersAsync(s.TableId);
        foreach (var spawned in made.SpawnedNpcs)
        {
            var npc = await characterDal.GetCharacterAsync(spawned.Id);
            Assert.IsFalse(npc.VisibleToPlayers, "Spawned NPCs start hidden");
            Assert.IsTrue(npc.IsNpc);
            Assert.IsFalse(npc.IsTemplate);
            Assert.AreEqual(spawned.Name, npc.Name);
            Assert.IsTrue(npc.AgentControlled, "The spawned NPC copies the template's flag");
            Assert.AreEqual(made.TemplateId, npc.SourceTemplateId);
            Assert.AreEqual(NpcDisposition.Hostile, npc.DefaultDisposition);
            CollectionAssert.Contains(atTable.Select(tc => tc.CharacterId).ToList(), spawned.Id);
        }

        // One GM-only log line, as other agent actions post
        var log = provider.GetRequiredService<IActivityLogService>().GetRecent(s.TableId);
        var line = log.Single(m => m.Message.StartsWith("Created 2 NPCs"));
        Assert.IsTrue(line.GmOnly);
        Assert.AreEqual("GM", line.Source);
    }

    [TestMethod]
    public async Task Rejected_CreatesNothing()
    {
        var s = await SetupAsync();
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var before = (await characterDal.GetAllCharactersAsync()).Count;

        var task = s.Generator.ProposeNpcsAsync(s.TableId, Bandits());
        var proposal = await WaitForProposalAsync(s);
        Assert.IsTrue(s.Queue.Reject(proposal.Id));
        var result = await task;

        Assert.AreEqual("Rejected", result.Outcome, result.Message);
        StringAssert.Contains(result.Message, "The GM rejected");
        Assert.IsNull(result.Archetypes);
        Assert.AreEqual(before, (await characterDal.GetAllCharactersAsync()).Count, "Nothing is created");
    }

    [TestMethod]
    public async Task GmRun_Archetype_SpawnsGmRunNpcs()
    {
        var s = await SetupAsync();
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var request = Bandits(count: 1);
        request.Archetypes[0].AgentControlled = false;
        request.Archetypes[0].Disposition = "Friendly";

        var task = s.Generator.ProposeNpcsAsync(s.TableId, request);
        var proposal = await WaitForProposalAsync(s);
        StringAssert.Contains(proposal.Summary, "GM-run");
        Assert.IsTrue(s.Queue.Approve(proposal.Id));
        var result = await task;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var template = await characterDal.GetCharacterAsync(result.Archetypes![0].TemplateId!.Value);
        Assert.IsFalse(template.AgentControlled);
        Assert.AreEqual(NpcDisposition.Friendly, template.DefaultDisposition);
        var spawned = await characterDal.GetCharacterAsync(result.Archetypes[0].SpawnedNpcs[0].Id);
        Assert.IsFalse(spawned.AgentControlled);
        Assert.AreEqual(NpcDisposition.Friendly, spawned.DefaultDisposition);
    }

    [TestMethod]
    public async Task Reuse_SpawnsFromTheExistingTemplate()
    {
        var s = await SetupAsync();
        SignInAsGm();
        var creator = await MakeTemplateAsync("Bandit Template");
        Assert.IsTrue(creator.Success, creator.ErrorMessage);
        SignInAsAgent(s.TableId);
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var templatesBefore = (await characterDal.GetNpcTemplatesAsync()).Count;

        var request = new NpcBatchRequest
        {
            Archetypes =
            [
                new NpcArchetypeSpec
                {
                    Name = "Bandit Rerun",
                    ReuseTemplateId = creator.CreatedTemplateId,
                    Count = 2,
                    Names = ["Grish", "Ulf"],
                    Disposition = "Neutral",
                    AgentControlled = false
                }
            ]
        };
        var task = s.Generator.ProposeNpcsAsync(s.TableId, request);
        var proposal = await WaitForProposalAsync(s);
        StringAssert.Contains(proposal.Summary, "reusing template");
        Assert.IsTrue(s.Queue.Approve(proposal.Id));
        var result = await task;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var made = result.Archetypes!.Single();
        Assert.AreEqual(creator.CreatedTemplateId, made.TemplateId, "No new template is created");
        CollectionAssert.AreEqual(new[] { "Grish", "Ulf" }, made.SpawnedNpcs.Select(n => n.Name).ToArray());
        Assert.AreEqual(templatesBefore, (await characterDal.GetNpcTemplatesAsync()).Count);
        foreach (var spawned in made.SpawnedNpcs)
        {
            var npc = await characterDal.GetCharacterAsync(spawned.Id);
            Assert.IsFalse(npc.AgentControlled, "The spec's who-runs-it wins over the template's");
            Assert.AreEqual(NpcDisposition.Neutral, npc.DefaultDisposition);
            Assert.IsFalse(npc.VisibleToPlayers);
        }
    }

    [TestMethod]
    public async Task WeaponOptions_EachNpcGetsOneInTurn_InItsMainHand()
    {
        var s = await SetupAsync();
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        var itemTemplates = Services.GetRequiredService<IItemTemplateDal>();
        var longsword = (await itemTemplates.GetAllTemplatesAsync()).First(t => t.Name == "Longsword");
        var dagger = (await itemTemplates.GetAllTemplatesAsync()).First(t => t.Name == "Dagger");

        var request = Bandits(count: 2);
        request.Archetypes[0].WeaponOptions = ["Dagger", "Longsword"];
        var task = s.Generator.ProposeNpcsAsync(s.TableId, request);
        var proposal = await WaitForProposalAsync(s);
        Assert.IsTrue(s.Queue.Approve(proposal.Id));
        var result = await task;
        Assert.AreEqual("Done", result.Outcome, result.Message);

        var spawnedIds = result.Archetypes![0].SpawnedNpcs.Select(n => n.Id).ToArray();
        var expected = new[] { dagger.Id, longsword.Id };
        for (int i = 0; i < spawnedIds.Length; i++)
        {
            var items = await itemDal.GetCharacterItemsAsync(spawnedIds[i]);
            var inHand = items.Single(it => it.IsEquipped && it.EquippedSlot == EquipmentSlot.MainHand);
            Assert.AreEqual(expected[i], inHand.ItemTemplateId, $"NPC {i + 1} holds option {i + 1}");
            Assert.IsTrue(items.Count(it => it.ItemTemplateId == longsword.Id) >= 1, "The displaced weapon stays in the inventory");
        }
    }

    [TestMethod]
    public async Task Vary_KeepsEveryAttributeWithinTheTierRange()
    {
        var s = await SetupAsync();
        var characterDal = Services!.GetRequiredService<ICharacterDal>();

        var request = Bandits(count: 3, vary: true);
        request.Archetypes[0].Tier = "Boss";
        request.Archetypes[0].Attributes.Clear();
        foreach (var name in new[] { "STR", "DEX", "END", "INT", "ITT", "WIL", "PHY", "SOC" })
            request.Archetypes[0].Attributes[name] = 15;

        var task = s.Generator.ProposeNpcsAsync(s.TableId, request);
        var proposal = await WaitForProposalAsync(s);
        Assert.IsTrue(s.Queue.Approve(proposal.Id));
        var result = await task;
        Assert.AreEqual("Done", result.Outcome, result.Message);

        var template = await characterDal.GetCharacterAsync(result.Archetypes![0].TemplateId!.Value);
        Assert.IsTrue(template.AttributeList.All(a => a.BaseValue == 15), "The template keeps the spec's values");
        foreach (var spawned in result.Archetypes[0].SpawnedNpcs)
        {
            var npc = await characterDal.GetCharacterAsync(spawned.Id);
            Assert.IsTrue(npc.AttributeList.All(a => a.BaseValue >= 1 && a.BaseValue <= 15),
                $"{spawned.Name}: {string.Join(", ", npc.AttributeList.Select(a => $"{a.Name} {a.BaseValue}"))}");
        }
    }

    #endregion
}
