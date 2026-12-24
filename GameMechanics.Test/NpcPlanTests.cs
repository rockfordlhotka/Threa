using Csla;
using GameMechanics.Agents;
using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Items;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// NPC plans (design/NPC_AGENT_MCP.md "15. NPC plans"): the GM approves a plan once, and following it
/// does what it says, only that, without another proposal.
/// </summary>
[TestClass]
public class NpcPlanTests : TestBase
{
    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private T Get<T>() where T : notnull => Services!.GetRequiredService<T>();

    private NpcPlans Plans => Get<NpcPlans>();
    private NpcPlanBook Book => Get<NpcPlanBook>();
    private NpcProposalQueue Queue => Get<NpcProposalQueue>();
    private ITargetingInteractionManager Targeting => Get<ITargetingInteractionManager>();

    private sealed record World(Guid TableId, int Guard, int Archer, int Alia, int Borin);

    private static readonly NpcPlanRule AttackNearest = new() { Do = NpcPlanAction.Attack };

    /// <summary>A table in combat, in phase P of round 1: two NPCs against Alia and Borin, all with 6 AP and 10 FAT.</summary>
    private async Task<World> SetupAsync(bool phaseP = true)
    {
        InitServices();
        var portal = Get<IDataPortal<CharacterEdit>>();
        var characters = Get<ICharacterDal>();
        var tables = Get<ITableDal>();
        var table = await tables.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Gate", GameMasterId = 42, CreatedAt = DateTime.UtcNow, Theme = GameSettings.Fantasy,
            Status = TableStatus.Active, IsInCombat = true, CurrentRound = 1, StartTimeSeconds = 1_000_000
        });
        async Task<int> AddAsync(string name, bool npc)
        {
            var c = portal.Create(42);
            c.Name = name;
            c.IsNpc = npc;
            var id = (await c.SaveAsync()).Id;
            var dto = await characters.GetCharacterAsync(id);
            dto.Skills[0].Level += 200; // max AP comes from total skill levels
            dto.ActionPointMax = 10;
            dto.ActionPointAvailable = 6;
            dto.FatValue = 10;
            await characters.SaveCharacterAsync(dto);
            await tables.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = id, PlayerId = 42, JoinedAt = DateTime.UtcNow });
            return id;
        }
        var world = new World(table.Id, await AddAsync("Guard", true), await AddAsync("Archer", true), await AddAsync("Alia", false), await AddAsync("Borin", false));
        Get<NpcAgentActions>().PollInterval = TimeSpan.FromMilliseconds(10);
        if (phaseP)
            PhaseP(world, 1);
        SignInAsAgent(table.Id);
        return world;
    }

    private void PhaseP(World w, int round)
    {
        var tracker = Get<RoundPhaseTracker>();
        tracker.CallForBuyBacks(w.TableId, round);
        tracker.CloseBuyBacks(w.TableId, round);
        tracker.PlayNextPhase(w.TableId, round);
        Assert.AreEqual(0, tracker.Get(w.TableId, round).CurrentPhase);
    }

    /// <summary>Puts up an open 40 × 40 map of 1.5 m squares.</summary>
    private async Task<int> MapAsync(World w, params (int CharacterId, double X, double Y)[] tokens)
    {
        var scenes = Get<ISceneDal>();
        var scene = await scenes.AddSceneAsync(new SceneDto
        {
            TableId = w.TableId, Name = "Gate",
            Document = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 40, HeightSquares = 40, MetersPerSquare = 1.5 } }
        });
        foreach (var (id, x, y) in tokens)
            await scenes.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = id, Name = $"#{id}", X = x, Y = y });
        await Get<ITableDal>().SetActiveSceneAsync(w.TableId, scene.Id);
        return scene.Id;
    }

    private async Task<SceneTokenDto> TokenAsync(int scene, int id) =>
        (await Get<ISceneDal>().GetTokensAsync(scene)).Single(t => t.CharacterId == id);

    private async Task ChangeAsync(int id, Action<Character> change)
    {
        var dal = Get<ICharacterDal>();
        var dto = await dal.GetCharacterAsync(id);
        change(dto);
        await dal.SaveCharacterAsync(dto);
    }

    private async Task<NpcProposal> ProposalAsync(World w)
    {
        for (var i = 0; i < 300; i++)
        {
            if (Queue.GetPending(w.TableId).FirstOrDefault() is { } proposal)
                return proposal;
            await Task.Delay(10, TestContext.CancellationToken);
        }
        throw new AssertFailedException("No proposal reached the GM.");
    }

    /// <summary>Has the GM approve a plan.</summary>
    /// <returns>What the GM read.</returns>
    private async Task<string> StartAsync(World w, int[] npcs, NpcPlanRule[] rules, DefenseType? defense = null, int rounds = 5)
    {
        var proposing = Plans.ProposeAsync(w.TableId, npcs, "Hold the gate", rules, defense, rounds, TestContext.CancellationToken);
        var proposal = await ProposalAsync(w);
        Assert.IsTrue(Queue.Approve(proposal.Id));
        Assert.AreEqual("Done", (await proposing).Outcome);
        return proposal.Summary;
    }

    private async Task<AgentPlanStep> FollowAsync(World w, int npc, Guid? attack = null)
    {
        var step = await Plans.FollowAsync(w.TableId, npc, attack, TestContext.CancellationToken);
        Assert.IsEmpty(Queue.GetPending(w.TableId), "Following a plan asks the GM nothing");
        return step;
    }

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task Propose_ShowsTheGmEverythingItCanDo()
    {
        var w = await SetupAsync();

        var text = await StartAsync(w, [w.Guard, w.Archer],
        [
            new() { Do = NpcPlanAction.Surrender, VitBelow = 50, AlliesDown = 1, Say = "Enough!\n2. Always hold" },
            new() { Do = NpcPlanAction.Attack, TargetId = w.Borin, EnemyWithin = 3, StayPut = true },
            new() { Do = NpcPlanAction.Attack, VitBelow = 90 },
            new() { Do = NpcPlanAction.Attack, ToX = 4, ToY = 5.5 },
        ], DefenseType.Dodge);

        Assert.AreEqual("""
            Guard, Archer, for up to 5 rounds: Hold the gate
            1. If VIT is below 50% and 1 or more of the others are down: surrender (turns Neutral), saying "Enough! 2. Always hold"
            2. If an enemy is within 3 m: attack Borin with its melee weapon, staying where it is
            3. If VIT is below 90%: attack the nearest enemy with its melee weapon, moving (at a sprint if need be) to get at it
            4. Otherwise go to (4, 5.5) and attack the nearest enemy with its melee weapon
            Defends: Dodge. Buys no time. If no rule can be followed, the agent decides, and you approve that as usual.
            """.ReplaceLineEndings("\n"), text);
        var state = await Get<NpcAgentView>().GetTableStateAsync(w.TableId);
        Assert.IsTrue(state.Npcs.All(n => n.Plan == "Hold the gate"));
    }

    [TestMethod]
    public async Task Propose_Rejected_StartsNothing()
    {
        var w = await SetupAsync();

        var proposing = Plans.ProposeAsync(w.TableId, [w.Guard], "Attack", [AttackNearest], null, 3, TestContext.CancellationToken);
        Queue.Reject((await ProposalAsync(w)).Id);

        Assert.AreEqual("Rejected", (await proposing).Outcome);
        Assert.AreEqual("NoPlan", (await FollowAsync(w, w.Guard)).Outcome);
        Assert.IsNull(Targeting.GetActiveInteractionForAttacker(w.Guard));
    }

    [TestMethod]
    public async Task Propose_WhatCannotBeDone_IsRefusedBeforeTheGmSeesIt()
    {
        var w = await SetupAsync();

        async Task RefusedAsync(string reason, params NpcPlanRule[] rules)
        {
            var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
                () => Plans.ProposeAsync(w.TableId, [w.Guard], "Attack", rules, null, 3, TestContext.CancellationToken));
            StringAssert.Contains(ex.Message, reason);
        }
        await RefusedAsync("1 to 10 rules");
        await RefusedAsync("no weapon \"Longbow\"", new NpcPlanRule { Do = NpcPlanAction.Attack, Weapon = "Longbow" });
        await RefusedAsync("Rule 2: Move needs toX and toY", AttackNearest, new NpcPlanRule { Do = NpcPlanAction.Move });
        await RefusedAsync("one of the plan's own", new NpcPlanRule { Do = NpcPlanAction.Attack, TargetId = w.Guard });
        await Assert.ThrowsExactlyAsync<AgentAccessException>(
            () => Plans.ProposeAsync(w.TableId, [w.Alia], "Attack", [AttackNearest], null, 3, TestContext.CancellationToken));
        Assert.IsEmpty(Queue.GetPending(w.TableId));
    }

    [TestMethod]
    public async Task Follow_Attack_IsMadeAtOnceAndOnceAPhase()
    {
        var w = await SetupAsync();
        await StartAsync(w, [w.Guard, w.Archer], [AttackNearest]);

        var step = await FollowAsync(w, w.Guard);

        Assert.AreEqual("Done", step.Outcome, step.Message);
        var attack = Targeting.GetActiveInteractionForAttacker(w.Guard);
        Assert.IsTrue(attack!.AttackerConfirmed);
        StringAssert.Contains((await FollowAsync(w, w.Guard)).Message, "has acted");
        Assert.AreEqual(5, (await Get<ICharacterDal>().GetCharacterAsync(w.Guard)).ActionPointAvailable);
        // Without a map they spread over the enemies
        await FollowAsync(w, w.Archer);
        Assert.AreNotEqual(attack.DefenderId, Targeting.GetActiveInteractionForAttacker(w.Archer)!.DefenderId);
        StringAssert.Contains(Book.ForTable(w.TableId).Single().LastStep, "Archer attacks");
    }

    [TestMethod]
    public async Task Follow_WhatThePlanDoesNotCover_StillGoesToTheGm()
    {
        var w = await SetupAsync();
        await StartAsync(w, [w.Guard], [AttackNearest]);

        var say = Get<NpcAgentActions>().SayAsync(w.TableId, w.Guard, "Halt!", null, TestContext.CancellationToken);
        Queue.Reject((await ProposalAsync(w)).Id);
        Assert.AreEqual("Rejected", (await say).Outcome);

        // Its own attack too, when it isn't the plan that makes it
        var attack = Get<NpcAgentActions>().AttackAsync(w.TableId, w.Guard, w.Alia, null, null, TestContext.CancellationToken);
        Queue.Reject((await ProposalAsync(w)).Id);
        Assert.AreEqual("Rejected", (await attack).Outcome);
    }

    [TestMethod]
    public async Task Follow_BadlyHurt_SurrendersAndLeavesThePlan()
    {
        var w = await SetupAsync();
        await StartAsync(w, [w.Guard, w.Archer], [new() { Do = NpcPlanAction.Surrender, VitBelow = 50, Say = "Enough!" }, AttackNearest]);
        await ChangeAsync(w.Guard, c => c.VitPendingDamage = c.VitValue - 1);

        var step = await FollowAsync(w, w.Guard);

        Assert.AreEqual("Done", step.Outcome, step.Message);
        StringAssert.Contains(step.Message, "Enough!");
        Assert.AreEqual(NpcDisposition.Neutral, (await Get<ICharacterDal>().GetCharacterAsync(w.Guard)).DefaultDisposition);
        Assert.IsNull(Book.For(w.TableId, w.Guard));
        Assert.AreEqual("Archer", Book.ForTable(w.TableId).Single().Following.Single());
        Assert.IsNotNull(Book.For(w.TableId, w.Archer));
    }

    [TestMethod]
    public async Task Follow_ChangedSides_EndsThePlanForIt()
    {
        var w = await SetupAsync();
        await StartAsync(w, [w.Guard], [AttackNearest]);
        await ChangeAsync(w.Guard, c => c.DefaultDisposition = NpcDisposition.Friendly);

        Assert.AreEqual("NoPlan", (await FollowAsync(w, w.Guard)).Outcome);
        Assert.IsNull(Targeting.GetActiveInteractionForAttacker(w.Guard));
        Assert.IsEmpty(Book.ForTable(w.TableId));
    }

    [TestMethod]
    public async Task Follow_StoppedByTheGm_DoesNothing()
    {
        var w = await SetupAsync();
        await StartAsync(w, [w.Guard], [AttackNearest]);

        Book.Stop(Book.ForTable(w.TableId).Single().Plan);

        Assert.AreEqual("NoPlan", (await FollowAsync(w, w.Guard)).Outcome);
        Assert.IsNull(Targeting.GetActiveInteractionForAttacker(w.Guard));
    }

    [TestMethod]
    public async Task Propose_CombatEndsBeforeTheGmDecides_StartsNothing()
    {
        var w = await SetupAsync();
        var proposing = Plans.ProposeAsync(w.TableId, [w.Guard], "Attack", [AttackNearest], null, 3, TestContext.CancellationToken);
        var proposal = await ProposalAsync(w);

        Book.StopAll(w.TableId);
        Queue.Approve(proposal.Id);

        Assert.AreEqual("Failed", (await proposing).Outcome);
        Assert.IsEmpty(Book.ForTable(w.TableId));
    }

    [TestMethod]
    public async Task Follow_NamedTargetGaveUp_LeavesItAlone()
    {
        var w = await SetupAsync();
        await StartAsync(w, [w.Guard], [AttackNearest with { TargetId = w.Archer }]);
        await ChangeAsync(w.Archer, c => c.DefaultDisposition = NpcDisposition.Neutral);

        var step = await FollowAsync(w, w.Guard);

        Assert.AreEqual("AskAgent", step.Outcome);
        StringAssert.Contains(step.Message, "Neutral now");
        Assert.IsNull(Targeting.GetActiveInteractionForAttacker(w.Guard));
    }

    [TestMethod]
    public async Task Follow_RuleCannotBeDone_KeepsItsLineForWhenItCan()
    {
        var w = await SetupAsync();
        await StartAsync(w, [w.Guard], [AttackNearest with { Say = "Have at you!" }]);
        await ChangeAsync(w.Alia, c => c.IsPassedOut = true);
        await ChangeAsync(w.Borin, c => c.IsPassedOut = true);
        Assert.AreEqual("AskAgent", (await FollowAsync(w, w.Guard)).Outcome);

        await ChangeAsync(w.Borin, c => c.IsPassedOut = false);

        StringAssert.Contains((await FollowAsync(w, w.Guard)).Message, "Have at you!");
    }

    [TestMethod]
    public async Task Follow_RoundsOver_EndsThePlan()
    {
        var w = await SetupAsync();
        await StartAsync(w, [w.Guard], [new() { Do = NpcPlanAction.Flee, AfterRounds = 1 }, new() { Do = NpcPlanAction.Hold }], rounds: 2);
        var tables = Get<ITableDal>();
        async Task RoundAsync(int round)
        {
            var table = await tables.GetTableAsync(w.TableId);
            table.CurrentRound = round;
            await tables.SaveTableAsync(table);
            PhaseP(w, round);
        }

        StringAssert.Contains((await FollowAsync(w, w.Guard)).Message, "holds");
        await RoundAsync(2);
        StringAssert.Contains((await FollowAsync(w, w.Guard)).Message, "holds"); // no map to flee on
        await RoundAsync(3);
        Assert.AreEqual("NoPlan", (await FollowAsync(w, w.Guard)).Outcome);
        Assert.IsEmpty(Book.ForTable(w.TableId));
    }

    [TestMethod]
    public async Task Follow_NoRuleFits_AsksTheAgentAndKeepsTheTurn()
    {
        var w = await SetupAsync();
        await StartAsync(w, [w.Guard], [new() { Do = NpcPlanAction.Attack, FatBelow = 50 }, new() { Do = NpcPlanAction.Reload }]);

        var step = await FollowAsync(w, w.Guard);
        Assert.AreEqual("AskAgent", step.Outcome);
        StringAssert.Contains(step.Message, "rule 2:");

        await ChangeAsync(w.Guard, c => c.FatValue = 4);
        Assert.AreEqual("Done", (await FollowAsync(w, w.Guard)).Outcome);
    }

    [TestMethod]
    public async Task Follow_BuyBackCall_DeclaresNone()
    {
        var w = await SetupAsync(phaseP: false);
        await StartAsync(w, [w.Guard], [AttackNearest]);
        var tracker = Get<RoundPhaseTracker>();
        tracker.CallForBuyBacks(w.TableId, 1);

        Assert.AreEqual("Done", (await FollowAsync(w, w.Guard)).Outcome);

        CollectionAssert.Contains(tracker.Get(w.TableId, 1).DeclaredCharacterIds.ToList(), w.Guard);
        Assert.IsNull(Targeting.GetActiveInteractionForAttacker(w.Guard));
    }

    [TestMethod]
    public async Task Follow_Attacked_DefendsAsThePlanSaysOrPassively()
    {
        var w = await SetupAsync();
        await StartAsync(w, [w.Guard, w.Archer], [new() { Do = NpcPlanAction.Hold }], DefenseType.Dodge);
        await ChangeAsync(w.Archer, c => c.IsPassedOut = true);

        async Task<TargetingInteraction> AttackedAsync(int npc, string name)
        {
            SignIn(42, GameMechanics.Player.Roles.Administrator, GameMechanics.Player.Roles.GameMaster);
            var attacker = await Get<IDataPortal<CharacterEdit>>().FetchAsync(w.Alia);
            var options = await AttackOptions.ForCharacterAsync(attacker, Get<ICharacterItemDal>(), Get<IItemTemplateDal>(), Get<ISkillDal>());
            var data = options.BuildMelee(null, new AttackChoices());
            var (interaction, _) = await Targeting.StartInteractionAsync(w.TableId, w.Alia, "Alia", npc, name, data);
            await Get<TargetedExchange>().LockInAttackAsync(interaction.InteractionId, data);
            SignInAsAgent(w.TableId);
            var step = await FollowAsync(w, npc, interaction.InteractionId);
            Assert.AreEqual("Done", step.Outcome, step.Message);
            return interaction;
        }

        Assert.AreEqual(DefenseType.Dodge, (await AttackedAsync(w.Guard, "Guard")).DefenderData!.DefenseType);
        Assert.AreEqual(DefenseType.Passive, (await AttackedAsync(w.Archer, "Archer")).DefenderData!.DefenseType);
    }

    [TestMethod]
    public async Task Follow_MeleeOnTheMap_ClosesInOnTheNearestAndStrikes()
    {
        var w = await SetupAsync();
        await StartAsync(w, [w.Guard], [AttackNearest]);
        var scene = await MapAsync(w, (w.Guard, 10.5, 10.5), (w.Alia, 30.5, 10.5), (w.Borin, 13.5, 10.5));

        var step = await FollowAsync(w, w.Guard);

        Assert.AreEqual("Done", step.Outcome, step.Message);
        Assert.AreEqual(w.Borin, Targeting.GetActiveInteractionForAttacker(w.Guard)!.DefenderId);
        Assert.IsGreaterThan(10.6, (await TokenAsync(scene, w.Guard)).X);
    }

    [TestMethod]
    public async Task Follow_NamedWeaponShorterThanAnother_ClosesInForThatOne()
    {
        var w = await SetupAsync();
        var spear = await Get<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Long Spear", ItemType = ItemType.Weapon, WeaponType = WeaponType.Polearm, EquipmentSlot = EquipmentSlot.MainHand,
            RelatedSkill = "Polearms", DamageClass = 1, DamageType = "Piercing", IsActive = true, Reach = 2
        });
        var item = await Get<ICharacterItemDal>().AddItemAsync(new CharacterItem { Id = Guid.NewGuid(), ItemTemplateId = spear.Id, OwnerCharacterId = w.Guard, StackSize = 1 });
        await Get<ICharacterItemDal>().EquipItemAsync(item.Id, [EquipmentSlot.MainHand]);
        await StartAsync(w, [w.Guard], [AttackNearest with { Weapon = "Punch" }]);
        var scene = await MapAsync(w, (w.Guard, 10.5, 10.5), (w.Alia, 13.0, 10.5));

        var step = await FollowAsync(w, w.Guard);

        Assert.AreEqual("Done", step.Outcome, step.Message);
        Assert.IsGreaterThan(10.6, (await TokenAsync(scene, w.Guard)).X, step.Message);
        Assert.AreEqual(w.Alia, Targeting.GetActiveInteractionForAttacker(w.Guard)!.DefenderId);
    }

    [TestMethod]
    public async Task Follow_TooFarToStrike_SprintsCloser()
    {
        var w = await SetupAsync();
        await StartAsync(w, [w.Guard], [AttackNearest]);
        var scene = await MapAsync(w, (w.Guard, 10.5, 10.5), (w.Alia, 30.5, 10.5));

        var step = await FollowAsync(w, w.Guard);

        Assert.AreEqual("Done", step.Outcome, step.Message);
        Assert.IsNull(Targeting.GetActiveInteractionForAttacker(w.Guard));
        Assert.IsGreaterThan(14.0, (await TokenAsync(scene, w.Guard)).X);
    }

    [TestMethod]
    public async Task Follow_StayPut_NeverLeavesItsPlace()
    {
        var w = await SetupAsync();
        await StartAsync(w, [w.Guard], [AttackNearest with { StayPut = true }, new() { Do = NpcPlanAction.Hold }]);
        var scene = await MapAsync(w, (w.Guard, 10.5, 10.5), (w.Alia, 13.5, 10.5));

        StringAssert.Contains((await FollowAsync(w, w.Guard)).Message, "holds");
        Assert.AreEqual(10.5, (await TokenAsync(scene, w.Guard)).X);
    }

    [TestMethod]
    public async Task Follow_Flee_GetsAwayFromTheNearestEnemy()
    {
        var w = await SetupAsync();
        await StartAsync(w, [w.Guard], [new() { Do = NpcPlanAction.Flee, EnemyWithin = 5 }, new() { Do = NpcPlanAction.Hold, EnemySeen = false }]);
        // Its back to the map's edge: it can only get away sideways
        var scene = await MapAsync(w, (w.Guard, 0.5, 10.5), (w.Alia, 2.5, 10.5));

        var step = await FollowAsync(w, w.Guard);

        Assert.AreEqual("Done", step.Outcome, step.Message);
        var token = await TokenAsync(scene, w.Guard);
        Assert.IsGreaterThan(4.0, Math.Abs(token.Y - 10.5), step.Message);
    }

    [TestMethod]
    public async Task Follow_RangedWeapon_ShootsFromAfarAndReloadsWhenEmpty()
    {
        var w = await SetupAsync();
        await ArmAsync(w.Archer, loaded: 1);
        await StartAsync(w, [w.Archer], [new() { Do = NpcPlanAction.Reload, OutOfAmmo = true }, new() { Do = NpcPlanAction.Attack, Weapon = "Revolver" }]);
        var scene = await MapAsync(w, (w.Archer, 10.5, 10.5), (w.Alia, 16.5, 10.5));

        var step = await FollowAsync(w, w.Archer);

        Assert.AreEqual("Done", step.Outcome, step.Message);
        Assert.AreEqual("Revolver", Targeting.GetActiveInteractionForAttacker(w.Archer)!.AttackerData.WeaponName);
        Assert.AreEqual(10.5, (await TokenAsync(scene, w.Archer)).X);

        var tables = Get<ITableDal>();
        var table = await tables.GetTableAsync(w.TableId);
        table.CurrentRound = 2;
        await tables.SaveTableAsync(table);
        PhaseP(w, 2);
        var item = (await Get<ICharacterItemDal>().GetCharacterItemsAsync(w.Archer)).Single(i => i.CustomProperties?.Contains("oaded") == true);
        item.CustomProperties = WeaponAmmoState.MergeIntoCustomProperties(item.CustomProperties, new WeaponAmmoState { LoadedAmmo = 0 });
        await Get<ICharacterItemDal>().UpdateItemAsync(item);
        step = await FollowAsync(w, w.Archer);
        Assert.AreEqual("Done", step.Outcome, step.Message);
        StringAssert.Contains(step.Message, "reload");

        // Loading it round by round takes rounds: it goes on, not over again
        var before = (await Get<ICharacterDal>().GetCharacterAsync(w.Archer)).ActionPointAvailable;
        table = await tables.GetTableAsync(w.TableId);
        table.CurrentRound = 3;
        await tables.SaveTableAsync(table);
        PhaseP(w, 3);
        StringAssert.Contains((await FollowAsync(w, w.Archer)).Message, "goes on reloading");
        Assert.AreEqual(before, (await Get<ICharacterDal>().GetCharacterAsync(w.Archer)).ActionPointAvailable);
    }

    [TestMethod]
    public async Task EndCombat_EndsThePlans()
    {
        var w = await SetupAsync();
        await StartAsync(w, [w.Guard], [AttackNearest]);
        SignIn(42, GameMechanics.Player.Roles.Administrator, GameMechanics.Player.Roles.GameMaster);

        await Get<TableTimeService>().EndCombatAsync(w.TableId);

        Assert.IsEmpty(Book.ForTable(w.TableId));
    }

    [TestMethod]
    public async Task Start_NewPlan_TakesThePlaceOfTheOldForItsNpcs()
    {
        var w = await SetupAsync();
        await StartAsync(w, [w.Guard, w.Archer], [AttackNearest]);
        await StartAsync(w, [w.Guard], [new() { Do = NpcPlanAction.Hold }]);

        StringAssert.Contains((await FollowAsync(w, w.Guard)).Message, "holds");
        Assert.HasCount(2, Book.ForTable(w.TableId));
        Assert.AreEqual("1 NPC stopped following a plan.", Plans.Cancel(w.TableId, [w.Guard]));
        Assert.AreEqual("Archer", Book.ForTable(w.TableId).Single().Following.Single());
    }

    private async Task ArmAsync(int npc, int loaded)
    {
        var templates = Get<IItemTemplateDal>();
        var items = Get<ICharacterItemDal>();
        var gun = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Revolver", ItemType = ItemType.Weapon, WeaponType = WeaponType.Pistol, EquipmentSlot = EquipmentSlot.OffHand,
            RelatedSkill = "Pistols", DamageClass = 2, DamageType = "Piercing", IsActive = true,
            CustomProperties = """{"isRangedWeapon":true,"ammoType":"9mm","capacity":6,"reloadType":"SingleRound","acceptsLooseAmmo":true,"shortRange":10,"mediumRange":20,"longRange":30,"extremeRange":40}"""
        });
        var rounds = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "9mm rounds", ItemType = ItemType.Ammunition, IsStackable = true, MaxStackSize = 100, IsActive = true,
            CustomProperties = """{"isAmmunition":true,"ammoType":"9mm"}"""
        });
        var weapon = await items.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = gun.Id, OwnerCharacterId = npc, StackSize = 1,
            CustomProperties = WeaponAmmoState.MergeIntoCustomProperties(null, new WeaponAmmoState { LoadedAmmo = loaded, LoadedAmmoType = "9mm" })
        });
        await items.EquipItemAsync(weapon.Id, [EquipmentSlot.OffHand]);
        await items.AddItemAsync(new CharacterItem { Id = Guid.NewGuid(), ItemTemplateId = rounds.Id, OwnerCharacterId = npc, StackSize = 10 });
    }
}
