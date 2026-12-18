using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Agents;
using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Map;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Player;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Battle map stage 21 (design/BATTLE_MAP.md "Prone and crouching (stage 21)"; Rocky 2026-12-08): a token's posture
/// (<see cref="TokenPostureSetter"/>: who may move it may set it; going down and rising from a crouch free, standing up
/// from prone an action in combat through <see cref="CombatService.StandUp"/>), crawling (1 m a round, no sprint:
/// <see cref="MapMovement"/>, <see cref="TokenMover"/>), the defense's prone / crouching filled in from the map
/// (<see cref="MapTargeting.DefenderProne"/>), and the NPC agent's <c>set_posture</c>, <c>get_surroundings</c> and
/// <c>move</c> while prone.
/// </summary>
[TestClass]
public class MapPostureTests : TestBase
{
    private const int Gm = 50, Alice = 101, Bob = 102;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private sealed record World(Guid TableId, int SceneId, int AlicePc, int BobPc, int Goblin,
        Guid AliceToken, Guid BobToken, Guid GoblinToken);

    private ISceneDal SceneDal => Services!.GetRequiredService<ISceneDal>();
    private ITableDal TableDal => Services!.GetRequiredService<ITableDal>();
    private NpcAgentActions Actions => Services!.GetRequiredService<NpcAgentActions>();
    private NpcProposalQueue Queue => Services!.GetRequiredService<NpcProposalQueue>();
    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();

    private void SignInAsGm() => SignIn(Gm, Roles.GameMaster);
    private void SignInAsPlayer(int id) => SignIn(id, Roles.Player);
    private static Task Denied(Func<Task> action) => Assert.ThrowsAsync<Csla.Security.SecurityException>(action);
    private static async Task<string> RefusedAsync(Func<Task> action) =>
        (await Assert.ThrowsAsync<DataPortalException>(action)).BusinessExceptionMessage;

    /// <summary>
    /// The GM's active table with Alice's Alia, Bob's Borin and a Goblin NPC (6 AP, 10 FAT each), all standing on an
    /// open 20 × 10 scene (1.5 m squares): Alia at (2.5, 2.5), Borin at (6.5, 2.5), the Goblin at (2.5, 6.5). Signed in
    /// as the GM.
    /// </summary>
    private async Task<World> SetupAsync(bool combat = false)
    {
        InitServices(seedData: false);
        var portal = Portal<CharacterEdit>();
        async Task<int> NewCharacterAsync(int playerId, string name, bool npc = false)
        {
            var c = portal.Create(playerId);
            c.Name = name;
            c.IsNpc = npc;
            c.ActionPoints.Available = 6;
            c.Fatigue.Value = 10;
            return (await c.SaveAsync()).Id;
        }
        var alice = await NewCharacterAsync(Alice, "Alia");
        var bob = await NewCharacterAsync(Bob, "Borin");
        var goblin = await NewCharacterAsync(Gm, "Goblin", npc: true);
        var table = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, IsInCombat = combat, CurrentRound = 1,
            StartTimeSeconds = 1_000_000
        });
        foreach (var (id, playerId) in new[] { (alice, Alice), (bob, Bob), (goblin, Gm) })
            await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = id, PlayerId = playerId, JoinedAt = DateTime.UtcNow });
        var scene = await SceneDal.AddSceneAsync(new SceneDto
        {
            TableId = table.Id,
            Name = "Field",
            Document = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 10, MetersPerSquare = 1.5 } }
        });
        async Task<Guid> PlaceAsync(int id, double x, double y) =>
            (await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = id, Name = $"#{id}", X = x, Y = y })).Id;
        var aliceToken = await PlaceAsync(alice, 2.5, 2.5);
        var bobToken = await PlaceAsync(bob, 6.5, 2.5);
        var goblinToken = await PlaceAsync(goblin, 2.5, 6.5);
        await TableDal.SetActiveSceneAsync(table.Id, scene.Id);
        Actions.PollInterval = TimeSpan.FromMilliseconds(10);
        SignInAsGm();
        return new World(table.Id, scene.Id, alice, bob, goblin, aliceToken, bobToken, goblinToken);
    }

    private async Task<TokenPosture> PostureAsync(Guid token) => (await SceneDal.GetTokenAsync(token))!.Posture;

    private Task<TokenPostureSetter> SetAsync(World w, Guid token, TokenPosture posture) =>
        Portal<TokenPostureSetter>().ExecuteAsync(w.TableId, token, posture);

    private Task<TokenPostureSetter> SetPayingAsync(World w, Guid token, TokenPosture posture, ActionCostType cost) =>
        Portal<TokenPostureSetter>().ExecuteAsync(w.TableId, token, posture, cost);

    private Task<CharacterEdit> FetchAsync(int id) => Portal<CharacterEdit>().FetchAsync(id);

    private async Task<List<MapUpdateMessage>> RecordAsync(World w, Func<Task> action)
    {
        var received = new List<MapUpdateMessage>();
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(w.TableId, received.Add))
            await action();
        return received;
    }

    // ----- MapMovement: crawling -----

    [TestMethod]
    [DataRow(TokenRoundSprint.None, false, false, 4)]
    [DataRow(TokenRoundSprint.Sprint, false, false, 9)]
    [DataRow(TokenRoundSprint.None, false, true, 1)]
    [DataRow(TokenRoundSprint.Sprint, false, true, 1)]
    [DataRow(TokenRoundSprint.FullRound, false, true, 1)]
    [DataRow(TokenRoundSprint.None, true, true, 1)]
    public void LimitMeters_Prone_CrawlsOneMeter(TokenRoundSprint sprint, bool difficult, bool prone, int expected) =>
        Assert.AreEqual(expected, MapMovement.LimitMeters(sprint, difficult, prone));

    [TestMethod]
    [DataRow(0.0, 1.0, true)]
    [DataRow(0.5, 0.5, true)]
    [DataRow(0.0, 1.5, false)]
    [DataRow(0.8, 0.5, false)]
    public void Check_Prone_OneMeterAndNoSprintOffered(double movedSoFar, double meters, bool allowed)
    {
        var check = MapMovement.Check("Alia", movedSoFar, meters, TokenRoundSprint.None, false, prone: true);
        Assert.AreEqual(allowed, check.Allowed);
        Assert.AreEqual(1, check.LimitMeters);
        Assert.AreEqual(TokenRoundSprint.None, check.SprintNeeded, "No sprint while prone");
        if (!allowed)
        {
            StringAssert.Contains(check.Refusal, "Alia is prone: crawling allows 1 m a round");
            StringAssert.Contains(check.Refusal, "stand up first");
        }
    }

    [TestMethod]
    public void Check_StoodUpAfterCrawling_MovedStillCounts()
    {
        // Crawled 1 m, then stood up: 3 m more fits the 4 m of free positioning, 3.5 m needs a sprint
        Assert.IsTrue(MapMovement.Check("Alia", 1, 3, TokenRoundSprint.None, false, prone: false).Allowed);
        var past = MapMovement.Check("Alia", 1, 3.5, TokenRoundSprint.None, false, prone: false);
        Assert.IsFalse(past.Allowed);
        Assert.AreEqual(TokenRoundSprint.Sprint, past.SprintNeeded);
    }

    // ----- Storage and the view -----

    [TestMethod]
    public async Task SceneDal_Posture_StoredAndRead()
    {
        var w = await SetupAsync();
        Assert.AreEqual(TokenPosture.Standing, await PostureAsync(w.AliceToken), "A token stands until changed");
        await SceneDal.SetTokenPostureAsync(w.AliceToken, TokenPosture.Crouching);
        Assert.AreEqual(TokenPosture.Crouching, await PostureAsync(w.AliceToken));
        var added = await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = w.SceneId, Name = "Rock", Kind = SceneTokenKind.Object, X = 9, Y = 9 });
        Assert.AreEqual(TokenPosture.Standing, await PostureAsync(added.Id));
        await Assert.ThrowsAsync<NotFoundException>(() => SceneDal.SetTokenPostureAsync(Guid.NewGuid(), TokenPosture.Prone));
    }

    [TestMethod]
    public async Task SceneView_ProneToken_PostureAndCrawlLimit()
    {
        var w = await SetupAsync(combat: true);
        await SetAsync(w, w.AliceToken, TokenPosture.Prone);
        SignInAsPlayer(Alice);
        var view = await Portal<SceneView>().FetchAsync(w.TableId);
        var alia = view.Tokens!.Single(t => t.Id == w.AliceToken);
        Assert.AreEqual(TokenPosture.Prone, alia.Posture);
        Assert.AreEqual(1, alia.RoundLimitMeters);
        Assert.AreEqual(TokenPosture.Standing, view.Tokens!.Single(t => t.Id == w.BobToken).Posture);
        Assert.AreEqual(4, view.Tokens!.Single(t => t.Id == w.BobToken).RoundLimitMeters);
    }

    // ----- TokenPostureSetter: rights and refusals -----

    [TestMethod]
    public async Task TokenPostureSetter_OwnTokenDropsProneInCombat_FreeAndPublished()
    {
        var w = await SetupAsync(combat: true);
        SignInAsPlayer(Alice);
        TokenPostureSetter set = null!;
        var updates = await RecordAsync(w, async () => set = await SetAsync(w, w.AliceToken, TokenPosture.Prone));

        Assert.IsTrue(set.Changed);
        Assert.IsFalse(set.Paid);
        Assert.IsFalse(set.ActionNeeded);
        Assert.AreEqual(TokenPosture.Prone, set.Posture);
        Assert.AreEqual(TokenPosture.Prone, await PostureAsync(w.AliceToken));
        var update = updates.Single();
        Assert.AreEqual((MapUpdateKind.TokensChanged, (int?)w.SceneId), (update.Kind, update.SceneId));
        var alia = await FetchAsync(w.AlicePc);
        Assert.AreEqual(6, alia.ActionPoints.Available, "Going down is free");
        Assert.AreEqual(0, alia.ActionPoints.ActionsTakenThisRound, "Going down isn't an action");
    }

    [TestMethod]
    [DataRow(TokenPosture.Standing, TokenPosture.Crouching)]
    [DataRow(TokenPosture.Crouching, TokenPosture.Standing)]
    [DataRow(TokenPosture.Crouching, TokenPosture.Prone)]
    [DataRow(TokenPosture.Standing, TokenPosture.Prone)]
    public async Task TokenPostureSetter_FreeChangesInCombat_NotCharged(TokenPosture from, TokenPosture to)
    {
        var w = await SetupAsync(combat: true);
        await SceneDal.SetTokenPostureAsync(w.AliceToken, from);
        SignInAsPlayer(Alice);
        var set = await SetAsync(w, w.AliceToken, to);
        Assert.IsTrue(set.Changed);
        Assert.IsFalse(set.ActionNeeded);
        Assert.AreEqual(to, await PostureAsync(w.AliceToken));
        Assert.AreEqual(6, (await FetchAsync(w.AlicePc)).ActionPoints.Available);
    }

    [TestMethod]
    public async Task TokenPostureSetter_SamePosture_NothingChangedOrPublished()
    {
        var w = await SetupAsync();
        await SetAsync(w, w.AliceToken, TokenPosture.Crouching);
        TokenPostureSetter set = null!;
        var updates = await RecordAsync(w, async () => set = await SetAsync(w, w.AliceToken, TokenPosture.Crouching));
        Assert.IsFalse(set.Changed);
        Assert.AreEqual(TokenPosture.Crouching, set.Posture);
        Assert.IsEmpty(updates);
    }

    [TestMethod]
    public async Task TokenPostureSetter_OtherPlayersToken_Refused()
    {
        var w = await SetupAsync();
        SignInAsPlayer(Alice);
        await Denied(() => SetAsync(w, w.BobToken, TokenPosture.Prone));
        await Denied(() => SetAsync(w, w.GoblinToken, TokenPosture.Prone));
        SignInAsPlayer(999);
        await Denied(() => SetAsync(w, w.AliceToken, TokenPosture.Prone));
        Assert.AreEqual(TokenPosture.Standing, await PostureAsync(w.BobToken));
        Assert.AreEqual(TokenPosture.Standing, await PostureAsync(w.AliceToken));
    }

    [TestMethod]
    public async Task TokenPostureSetter_Locked_RefusedForPlayersAndAgentNotGm()
    {
        var w = await SetupAsync();
        await Portal<TokenLockSetter>().ExecuteAsync(w.TableId, true);
        SignInAsPlayer(Alice);
        Assert.AreEqual(SceneMessages.TokensLocked, await RefusedAsync(() => SetAsync(w, w.AliceToken, TokenPosture.Prone)));
        SignInAsAgent(w.TableId);
        Assert.AreEqual(SceneMessages.TokensLocked, await RefusedAsync(() => SetAsync(w, w.GoblinToken, TokenPosture.Prone)));
        Assert.AreEqual(TokenPosture.Standing, await PostureAsync(w.AliceToken));

        SignInAsGm();
        await SetAsync(w, w.AliceToken, TokenPosture.Prone);
        Assert.AreEqual(TokenPosture.Prone, await PostureAsync(w.AliceToken));
    }

    [TestMethod]
    public async Task TokenPostureSetter_ObjectToken_Refused()
    {
        var w = await SetupAsync();
        var rock = (await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = w.SceneId, Kind = SceneTokenKind.Object, Name = "Rock", X = 9.5, Y = 5.5 })).Id;
        Assert.AreEqual(TokenPostureSetter.NotACharacter, await RefusedAsync(() => SetAsync(w, rock, TokenPosture.Prone)));
    }

    [TestMethod]
    public async Task TokenPostureSetter_InCombatCharacterCantAct_RefusedForPlayerNotGm()
    {
        var w = await SetupAsync(combat: true);
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await characterDal.GetCharacterAsync(w.AlicePc);
        dto.IsPassedOut = true;
        await characterDal.SaveCharacterAsync(dto);

        SignInAsPlayer(Alice);
        StringAssert.Contains(await RefusedAsync(() => SetAsync(w, w.AliceToken, TokenPosture.Crouching)), "can't change posture");
        SignInAsGm();
        await SetAsync(w, w.AliceToken, TokenPosture.Prone);
        Assert.AreEqual(TokenPosture.Prone, await PostureAsync(w.AliceToken));
    }

    // ----- Standing up from prone -----

    [TestMethod]
    public async Task TokenPostureSetter_StandUpInCombatWithoutCost_ActionNeededNothingChanged()
    {
        var w = await SetupAsync(combat: true);
        await SceneDal.SetTokenPostureAsync(w.AliceToken, TokenPosture.Prone);
        SignInAsPlayer(Alice);
        TokenPostureSetter set = null!;
        var updates = await RecordAsync(w, async () => set = await SetAsync(w, w.AliceToken, TokenPosture.Standing));

        Assert.IsTrue(set.ActionNeeded);
        Assert.IsFalse(set.Changed);
        Assert.AreEqual(string.Empty, set.ActionRefusal);
        Assert.AreEqual(ActionCostType.OneAPOneFat, set.CostType);
        Assert.AreEqual(TokenPosture.Prone, await PostureAsync(w.AliceToken));
        Assert.IsEmpty(updates);
        Assert.AreEqual(6, (await FetchAsync(w.AlicePc)).ActionPoints.Available);
    }

    [TestMethod]
    [DataRow(ActionCostType.OneAPOneFat, 5, 9, TokenPosture.Standing)]
    [DataRow(ActionCostType.TwoAP, 4, 10, TokenPosture.Standing)]
    [DataRow(ActionCostType.OneAPOneFat, 5, 9, TokenPosture.Crouching)]
    public async Task TokenPostureSetter_StandUpInCombatWithCost_PaidAsAnAction(ActionCostType cost, int ap, int fat, TokenPosture to)
    {
        var w = await SetupAsync(combat: true);
        await SceneDal.SetTokenPostureAsync(w.AliceToken, TokenPosture.Prone);
        SignInAsPlayer(Alice);
        var set = await SetPayingAsync(w, w.AliceToken, to, cost);

        Assert.IsTrue(set.Changed);
        Assert.IsTrue(set.Paid);
        Assert.AreEqual(to, await PostureAsync(w.AliceToken));
        var alia = await FetchAsync(w.AlicePc);
        Assert.AreEqual(ap, alia.ActionPoints.Available);
        Assert.AreEqual(fat, alia.Fatigue.Value);
        Assert.AreEqual(1, alia.ActionPoints.ActionsTakenThisRound, "Standing up is an action");
    }

    [TestMethod]
    public async Task TokenPostureSetter_FreeChangeGivenACost_NotCharged()
    {
        var w = await SetupAsync(combat: true);
        SignInAsPlayer(Alice);
        var set = await SetPayingAsync(w, w.AliceToken, TokenPosture.Prone, ActionCostType.TwoAP);
        Assert.IsFalse(set.Paid);
        Assert.AreEqual(6, (await FetchAsync(w.AlicePc)).ActionPoints.Available);
    }

    [TestMethod]
    public async Task TokenPostureSetter_StandUpOutOfCombatOrByGm_Free()
    {
        var w = await SetupAsync();
        await SceneDal.SetTokenPostureAsync(w.AliceToken, TokenPosture.Prone);
        SignInAsPlayer(Alice);
        var set = await SetAsync(w, w.AliceToken, TokenPosture.Standing);
        Assert.IsTrue(set.Changed);
        Assert.IsFalse(set.Paid);
        Assert.AreEqual(TokenPosture.Standing, await PostureAsync(w.AliceToken));

        // The GM's changes are never charged, in combat too
        var table = await TableDal.GetTableAsync(w.TableId);
        table.IsInCombat = true;
        await TableDal.SaveTableAsync(table);
        await SceneDal.SetTokenPostureAsync(w.GoblinToken, TokenPosture.Prone);
        SignInAsGm();
        set = await SetAsync(w, w.GoblinToken, TokenPosture.Standing);
        Assert.IsTrue(set.Changed);
        Assert.IsFalse(set.ActionNeeded);
        Assert.AreEqual(6, (await FetchAsync(w.Goblin)).ActionPoints.Available);
    }

    [TestMethod]
    public async Task TokenPostureSetter_StandUpCantPay_RefusedNothingChanged()
    {
        var w = await SetupAsync(combat: true);
        await SceneDal.SetTokenPostureAsync(w.AliceToken, TokenPosture.Prone);
        var alia = await FetchAsync(w.AlicePc);
        alia.ActionPoints.Available = 0;
        _ = await alia.SaveAsync();
        SignInAsPlayer(Alice);

        var offer = await SetAsync(w, w.AliceToken, TokenPosture.Standing);
        Assert.IsTrue(offer.ActionNeeded);
        StringAssert.Contains(offer.ActionRefusal, "doesn't have the AP");
        StringAssert.Contains(await RefusedAsync(() => SetPayingAsync(w, w.AliceToken, TokenPosture.Standing, ActionCostType.OneAPOneFat)),
            "doesn't have the AP");
        Assert.AreEqual(TokenPosture.Prone, await PostureAsync(w.AliceToken));
    }

    [TestMethod]
    public async Task TokenPostureSetter_StandUpWhileAFullRoundActionHoldsTheAp_Refused()
    {
        var w = await SetupAsync(combat: true);
        await SceneDal.SetTokenPostureAsync(w.AliceToken, TokenPosture.Prone);
        var alia = await FetchAsync(w.AlicePc);
        // Rest is refused at maximum fatigue and standing is refused at no FAT left, while the rolled fatigue
        // base varies run to run: put Alia's FAT squarely between the two so the setup rest and the stand-up
        // both get past their fatigue checks. This test is about the AP hold, not the fatigue value
        alia.Fatigue.Value = 1;
        Services!.GetRequiredService<CombatService>().Rest(alia, 1);
        _ = await alia.SaveAsync();
        SignInAsPlayer(Alice);

        var refusal = await RefusedAsync(() => SetPayingAsync(w, w.AliceToken, TokenPosture.Standing, ActionCostType.OneAPOneFat));
        var held = FullRoundActions.HeldRefusal(await FetchAsync(w.AlicePc));
        Assert.IsNotNull(held);
        Assert.AreEqual(held, refusal);
        Assert.AreEqual(TokenPosture.Prone, await PostureAsync(w.AliceToken));
    }

    [TestMethod]
    public void StandUp_EndsParryModeAndConcentration()
    {
        InitServices(seedData: false);
        var c = Portal<CharacterEdit>().Create(Alice);
        c.Name = "Alia";
        c.ActionPoints.Available = 6;
        c.Fatigue.Value = 10;
        var effects = Services!.GetRequiredService<IChildDataPortal<EffectRecord>>();
        CombatStanceBehavior.EnterParryMode(c, effects, "Swords");
        c.Effects.AddEffect(effects.CreateChild(EffectType.Concentration, "Concentrating: Spell", null, (int?)null,
            ConcentrationBehavior.CreatePreUseSkillState("spell", "Spell", 3)));

        var broke = Services!.GetRequiredService<CombatService>().StandUp(c, ActionCost.For(ActionCostType.OneAPOneFat));

        Assert.IsNotNull(broke);
        Assert.IsFalse(ConcentrationBehavior.IsConcentrating(c));
        Assert.IsFalse(CombatStanceBehavior.IsInParryMode(c));
        Assert.AreEqual(5, c.ActionPoints.Available);
        Assert.AreEqual(1, c.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    public void StandUpRefusal_PassedOut_CantStandUp()
    {
        InitServices(seedData: false);
        var c = Portal<CharacterEdit>().Create(Alice);
        c.Name = "Alia";
        c.ActionPoints.Available = 6;
        c.Fatigue.Value = 10;
        c.IsPassedOut = true;
        StringAssert.Contains(CombatService.StandUpRefusal(c, ActionCost.For(ActionCostType.OneAPOneFat)), "can't stand up");
    }

    // ----- TokenMover: crawling -----

    [TestMethod]
    public async Task TokenMover_ProneWithinOneMeter_Moves()
    {
        var w = await SetupAsync(combat: true);
        await SceneDal.SetTokenPostureAsync(w.AliceToken, TokenPosture.Prone);
        SignInAsPlayer(Alice);
        // Half a square: 0.75 m
        var moved = await Portal<TokenMover>().ExecuteAsync(w.TableId, w.AliceToken, 3.0, 2.5);
        Assert.IsTrue(moved.Moved, moved.Refusal);
        Assert.AreEqual(1, moved.LimitMeters);
        Assert.AreEqual(0.75, moved.MovedThisRound, 1e-9);
    }

    [TestMethod]
    public async Task TokenMover_PronePastOneMeter_RefusedWithoutSprintOffer()
    {
        var w = await SetupAsync(combat: true);
        await SceneDal.SetTokenPostureAsync(w.AliceToken, TokenPosture.Prone);
        SignInAsPlayer(Alice);
        // One square: 1.5 m
        var refused = await Portal<TokenMover>().ExecuteAsync(w.TableId, w.AliceToken, 3.5, 2.5);
        Assert.IsFalse(refused.Moved);
        StringAssert.Contains(refused.Refusal, "Alia is prone: crawling allows 1 m a round");
        Assert.AreEqual(TokenRoundSprint.None, refused.SprintOffer, "No sprint offered while prone");
        Assert.AreEqual(1, refused.LimitMeters);
        var token = (await SceneDal.GetTokenAsync(w.AliceToken))!;
        Assert.AreEqual((2.5, 2.5, 0.0), (token.X, token.Y, token.MovedThisRound));
    }

    [TestMethod]
    public async Task TokenMover_ProneWithASprint_RefusedNothingPaid()
    {
        var w = await SetupAsync(combat: true);
        await SceneDal.SetTokenPostureAsync(w.AliceToken, TokenPosture.Prone);
        SignInAsPlayer(Alice);
        var refusal = await RefusedAsync(() => Portal<TokenMover>().ExecuteAsync(w.TableId, w.AliceToken, 5.5, 2.5, SprintKind.Sprint, ActionCostType.OneAPOneFat));
        Assert.AreEqual(MapMovement.ProneSprintRefusal("Alia"), refusal);
        Assert.AreEqual(6, (await FetchAsync(w.AlicePc)).ActionPoints.Available);
        Assert.AreEqual(TokenRoundSprint.None, (await SceneDal.GetTokenAsync(w.AliceToken))!.RoundSprint);
    }

    [TestMethod]
    public async Task TokenMover_StandsUpAfterCrawling_MovedCountsAgainstTheNormalLimit()
    {
        var w = await SetupAsync(combat: true);
        await SceneDal.SetTokenPostureAsync(w.AliceToken, TokenPosture.Prone);
        SignInAsPlayer(Alice);
        Assert.IsTrue((await Portal<TokenMover>().ExecuteAsync(w.TableId, w.AliceToken, 3.0, 2.5)).Moved, "crawls 0.75 m");
        await SetPayingAsync(w, w.AliceToken, TokenPosture.Standing, ActionCostType.OneAPOneFat);
        // 0.75 m crawled + 3 m (two squares) = 3.75 m: fits the 4 m
        var walked = await Portal<TokenMover>().ExecuteAsync(w.TableId, w.AliceToken, 5.0, 2.5);
        Assert.IsTrue(walked.Moved, walked.Refusal);
        Assert.AreEqual(4, walked.LimitMeters);
        Assert.AreEqual(3.75, walked.MovedThisRound, 1e-9);
        // Another half square (0.75 m) would be 4.5 m: past free positioning, and now a sprint is offered
        var past = await Portal<TokenMover>().ExecuteAsync(w.TableId, w.AliceToken, 5.5, 2.5);
        Assert.IsFalse(past.Moved);
        Assert.AreEqual(TokenRoundSprint.Sprint, past.SprintOffer);
    }

    [TestMethod]
    public async Task TokenMover_ProneOutOfCombat_Unmetered()
    {
        var w = await SetupAsync();
        await SceneDal.SetTokenPostureAsync(w.AliceToken, TokenPosture.Prone);
        SignInAsPlayer(Alice);
        Assert.IsTrue((await Portal<TokenMover>().ExecuteAsync(w.TableId, w.AliceToken, 9.5, 2.5)).Moved);
    }

    // ----- The defense -----

    [TestMethod]
    [DataRow(TargetingActionType.RangedAttack, TokenPosture.Prone, true, false)]
    [DataRow(TargetingActionType.RangedAttack, TokenPosture.Crouching, false, true)]
    [DataRow(TargetingActionType.RangedAttack, TokenPosture.Standing, false, false)]
    [DataRow(TargetingActionType.MeleeAttack, TokenPosture.Prone, false, false)]
    [DataRow(TargetingActionType.MeleeAttack, TokenPosture.Crouching, false, false)]
    [DataRow(TargetingActionType.Medical, TokenPosture.Prone, false, false)]
    public void DefenderPosture_FromTheMap_RangedOnly(TargetingActionType actionType, TokenPosture posture, bool prone, bool crouching)
    {
        var attack = new TargetingAttackerData { ActionType = actionType }
            .WithMap(new MapTargetFacts { Known = true, Meters = 3, RangeValue = 2, TargetPosture = posture }, null, null);
        Assert.AreEqual(prone, MapTargeting.DefenderProne(attack));
        Assert.AreEqual(crouching, MapTargeting.DefenderCrouching(attack));
        var noMap = new TargetingAttackerData { ActionType = actionType };
        Assert.IsFalse(MapTargeting.DefenderProne(noMap), "no map, no default");
        Assert.IsFalse(MapTargeting.DefenderCrouching(noMap));
    }

    // Review: the defense starts at the defender's token as it stands when the defense is built, not as the attack's facts
    // had it (an NPC that drops prone after seeing the attack gets the +2); with nothing read now, the facts
    [TestMethod]
    [DataRow(TargetingActionType.RangedAttack, TokenPosture.Standing, TokenPosture.Prone, true, false)]
    [DataRow(TargetingActionType.RangedAttack, TokenPosture.Prone, TokenPosture.Standing, false, false)]
    [DataRow(TargetingActionType.RangedAttack, TokenPosture.Prone, TokenPosture.Crouching, false, true)]
    [DataRow(TargetingActionType.RangedAttack, TokenPosture.Prone, null, true, false)]
    [DataRow(TargetingActionType.MeleeAttack, TokenPosture.Standing, TokenPosture.Prone, false, false)]
    public void DefenderPosture_AsTheTokenStandsNow_OverTheAttacksFacts(TargetingActionType actionType, TokenPosture built,
        TokenPosture? now, bool prone, bool crouching)
    {
        var attack = new TargetingAttackerData { ActionType = actionType }
            .WithMap(new MapTargetFacts { Known = true, Meters = 3, RangeValue = 2, TargetPosture = built }, null, null);
        Assert.AreEqual(prone, MapTargeting.DefenderProne(attack, now));
        Assert.AreEqual(crouching, MapTargeting.DefenderCrouching(attack, now));
    }

    [TestMethod]
    public async Task GetFacts_TargetPosture_FromItsToken()
    {
        var w = await SetupAsync(combat: true);
        await SceneDal.SetTokenPostureAsync(w.BobToken, TokenPosture.Prone);
        await SceneDal.SetTokenPostureAsync(w.GoblinToken, TokenPosture.Crouching);
        SignInAsPlayer(Alice);
        var facts = await Services!.GetRequiredService<MapQueries>().GetFactsAsync(w.TableId, w.AlicePc, [w.BobPc, w.Goblin]);
        Assert.AreEqual(TokenPosture.Prone, facts[w.BobPc].TargetPosture);
        Assert.AreEqual(TokenPosture.Crouching, facts[w.Goblin].TargetPosture);
        Assert.AreEqual(TokenPosture.Prone, await Services!.GetRequiredService<MapQueries>().PostureOfAsync(w.TableId, w.BobPc));
        Assert.AreEqual(TokenPosture.Standing, await Services!.GetRequiredService<MapQueries>().PostureOfAsync(w.TableId, w.AlicePc));
    }

    // ----- NPC agents -----

    [TestMethod]
    public async Task AgentSetPosture_DropProne_FreeAtOnceAndSurroundingsSayIt()
    {
        var w = await SetupAsync(combat: true);
        SignInAsAgent(w.TableId);
        var result = await Actions.SetPostureAsync(w.TableId, w.Goblin, TokenPosture.Prone, null);
        Assert.AreEqual(nameof(AgentActionOutcome.Done), result.Outcome);
        Assert.IsNull(result.ProposalId);
        Assert.IsEmpty(Queue.GetPending(w.TableId));
        StringAssert.Contains(result.Message, "prone now (free)");
        StringAssert.Contains(result.Message, "crawls");
        Assert.AreEqual(TokenPosture.Prone, await PostureAsync(w.GoblinToken));
        Assert.AreEqual(6, (await FetchAsync(w.Goblin)).ActionPoints.Available);

        var around = await Actions.GetSurroundingsAsync(w.TableId, w.Goblin);
        Assert.AreEqual("Prone", around.Posture);
        Assert.IsTrue(around.Movement!.Prone);
        Assert.AreEqual(1, around.Movement.LimitMeters);
        Assert.IsNull(around.Movement.NextSprint, "No sprint while prone");
        Assert.AreEqual("Standing", around.Sees.Single(s => s.CharacterId == w.AlicePc).Posture);

        StringAssert.Contains((await Actions.SetPostureAsync(w.TableId, w.Goblin, TokenPosture.Prone, null)).Message, "already prone");
    }

    [TestMethod]
    public async Task AgentSetPosture_StandUpInCombat_PaysTheAction()
    {
        var w = await SetupAsync(combat: true);
        await SceneDal.SetTokenPostureAsync(w.GoblinToken, TokenPosture.Prone);
        SignInAsAgent(w.TableId);
        var result = await Actions.SetPostureAsync(w.TableId, w.Goblin, TokenPosture.Standing, ActionCostType.TwoAP);
        StringAssert.Contains(result.Message, "stood up: an action (2 AP)");
        Assert.AreEqual(TokenPosture.Standing, await PostureAsync(w.GoblinToken));
        var goblin = await FetchAsync(w.Goblin);
        Assert.AreEqual(4, goblin.ActionPoints.Available);
        Assert.AreEqual(1, goblin.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    public async Task AgentSetPosture_LockedOrNotItsNpc_Refused()
    {
        var w = await SetupAsync();
        SignInAsAgent(w.TableId);
        await Assert.ThrowsAsync<AgentAccessException>(() => Actions.SetPostureAsync(w.TableId, w.AlicePc, TokenPosture.Prone, null));
        await Denied(() => SetAsync(w, w.AliceToken, TokenPosture.Prone));
        SignInAsGm();
        await Portal<TokenLockSetter>().ExecuteAsync(w.TableId, true);
        SignInAsAgent(w.TableId);
        var ex = await Assert.ThrowsAsync<AgentActionException>(() => Actions.SetPostureAsync(w.TableId, w.Goblin, TokenPosture.Prone, null));
        Assert.AreEqual(SceneMessages.TokensLocked, ex.Message);
        Assert.AreEqual(TokenPosture.Standing, await PostureAsync(w.GoblinToken));
    }

    [TestMethod]
    public async Task AgentMove_Prone_CrawlsOneMeterNoSprint()
    {
        var w = await SetupAsync(combat: true);
        await SceneDal.SetTokenPostureAsync(w.GoblinToken, TokenPosture.Prone);
        SignInAsAgent(w.TableId);
        var result = await Actions.MoveAsync(w.TableId, w.Goblin, new NpcMoveRequest { ToX = 8.5, ToY = 6.5 }, null);
        Assert.AreEqual(nameof(AgentActionOutcome.Done), result.Outcome, result.Message);
        StringAssert.Contains(result.Message, "it is prone");
        var token = (await SceneDal.GetTokenAsync(w.GoblinToken))!;
        Assert.IsTrue(token.MovedThisRound <= 1 + MapMovement.ToleranceMeters, $"crawled {token.MovedThisRound} m");
        Assert.IsTrue(token.MovedThisRound > 0);
        Assert.AreEqual(TokenRoundSprint.None, token.RoundSprint, "No sprint while prone");
        Assert.AreEqual(6, (await FetchAsync(w.Goblin)).ActionPoints.Available);
    }

    [TestMethod]
    public async Task AgentDefend_DroppedProneAfterTheAttack_DefenseStartsProne()
    {
        var w = await SetupAsync(combat: true);
        // Alia aims at the goblin while it stands
        SignInAsPlayer(Alice);
        var attack = new TargetingAttackerData { ActionType = TargetingActionType.RangedAttack, WeaponName = "Bow" }
            .WithMap(await Services!.GetRequiredService<MapQueries>().GetFactsAsync(w.TableId, w.AlicePc, w.Goblin), null, null);
        Assert.IsFalse(MapTargeting.DefenderProne(attack), "standing when the attack was built");
        var (interaction, _) = await Services!.GetRequiredService<ITargetingInteractionManager>()
            .StartInteractionAsync(w.TableId, w.AlicePc, "Alia", w.Goblin, "Goblin", attack);
        // ...then it drops prone before defending
        SignInAsAgent(w.TableId);
        await Actions.SetPostureAsync(w.TableId, w.Goblin, TokenPosture.Prone, null);

        var (prone, crouching, _) = await Actions.GetSuggestedPostureAsync(w.TableId, interaction.InteractionId);

        Assert.IsTrue(prone, "+2 TV: it is prone now");
        Assert.IsFalse(crouching);
    }

    // ----- Sprinting while prone (review: refused by CombatService, not only the page) -----

    [TestMethod]
    public async Task SprintRefusal_Prone_Refused()
    {
        var w = await SetupAsync(combat: true);
        var alia = await FetchAsync(w.AlicePc);
        var cost = ActionCost.For(ActionCostType.OneAPOneFat);
        Assert.AreEqual(MapMovement.ProneSprintRefusal("Alia"), CombatService.SprintRefusal(alia, SprintKind.Sprint, cost, prone: true));
        Assert.IsNull(CombatService.SprintRefusal(alia, SprintKind.Sprint, cost));
        var ex = Assert.Throws<InvalidOperationException>(() =>
            Services!.GetRequiredService<CombatService>().Sprint(alia, SprintKind.FullRound, cost, prone: true));
        Assert.AreEqual(MapMovement.ProneSprintRefusal("Alia"), ex.Message);
        Assert.AreEqual(6, alia.ActionPoints.Available, "nothing paid");
    }

    [TestMethod]
    public async Task TokenSprintRecorder_ProneToken_RecordsNothing()
    {
        var w = await SetupAsync(combat: true);
        await SceneDal.SetTokenPostureAsync(w.AliceToken, TokenPosture.Prone);
        SignInAsPlayer(Alice);
        Assert.IsFalse((await Portal<TokenSprintRecorder>().ExecuteAsync(w.AlicePc, w.TableId, SprintKind.Sprint)).Recorded);
        Assert.AreEqual(TokenRoundSprint.None, (await SceneDal.GetTokenAsync(w.AliceToken))!.RoundSprint,
            "a sprint it couldn't take doesn't raise the limit once it stands");
    }

    [TestMethod]
    public async Task PassiveDefense_ProneTargetOnTheMap_ProneFilledIn()
    {
        var w = await SetupAsync(combat: true);
        await SceneDal.SetTokenPostureAsync(w.BobToken, TokenPosture.Prone);
        // A ranged attack built with the map's facts: the defense (the panel's, the agent's, the passive one a round's
        // end settles) starts prone
        var attack = new TargetingAttackerData { ActionType = TargetingActionType.RangedAttack }
            .WithMap(await Services!.GetRequiredService<MapQueries>().GetFactsAsync(w.TableId, w.AlicePc, w.BobPc), null, null);
        Assert.IsTrue(MapTargeting.DefenderProne(attack));
        var data = DefenseOptions.None.Build(new DefenseChoices
        {
            DefenseType = DefenseType.Passive,
            IsProne = MapTargeting.DefenderProne(attack),
            IsCrouching = MapTargeting.DefenderCrouching(attack)
        });
        Assert.IsTrue(data.IsProne);
        Assert.IsFalse(data.IsCrouching);
    }
}
