using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using GameMechanics.GamePlay;
using GameMechanics.Map;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Player;
using GameMechanics.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Battle map stage 8 (design/BATTLE_MAP.md "Movement", "Built (stage 8)"): moves metered by the
/// round in combat, the sprint offered and paid with the move, the Play page's sprint raising the
/// round's limit, round end clearing it, difficult terrain, and leaving an opponent's reach.
/// </summary>
[TestClass]
public class MapMovementTests : TestBase
{
    private const int Gm = 50, Alice = 101, Bob = 102;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
        services.AddSingleton<ITimeEventPublisher>(sp =>
            _publisher = new FlakyPublisher(ActivatorUtilities.CreateInstance<InMemoryTimeEventPublisher>(sp)));
    }

    private FlakyPublisher? _publisher;

    /// <summary>The in-memory publisher, which can be made to fail character updates.</summary>
    private sealed class FlakyPublisher(ITimeEventPublisher inner) : ITimeEventPublisher
    {
        public volatile bool FailCharacterUpdates;

        public Task PublishCharacterUpdateAsync(CharacterUpdateMessage message, System.Threading.CancellationToken cancellationToken = default) =>
            FailCharacterUpdates ? throw new InvalidOperationException("The message bus is down.") : inner.PublishCharacterUpdateAsync(message, cancellationToken);

        public Task PublishTargetingUpdateAsync(TargetingUpdateMessage message, System.Threading.CancellationToken cancellationToken = default) => inner.PublishTargetingUpdateAsync(message, cancellationToken);
        public Task PublishTargetingResultAsync(TargetingResultMessage message, System.Threading.CancellationToken cancellationToken = default) => inner.PublishTargetingResultAsync(message, cancellationToken);
        public Task PublishTimeEventAsync(TimeEventMessage message, System.Threading.CancellationToken cancellationToken = default) => inner.PublishTimeEventAsync(message, cancellationToken);
        public Task PublishTimeSkipAsync(TimeSkipMessage message, System.Threading.CancellationToken cancellationToken = default) => inner.PublishTimeSkipAsync(message, cancellationToken);
        public Task PublishCombatStateAsync(CombatStateMessage message, System.Threading.CancellationToken cancellationToken = default) => inner.PublishCombatStateAsync(message, cancellationToken);
        public Task PublishTableUpdateAsync(TableUpdateMessage message, System.Threading.CancellationToken cancellationToken = default) => inner.PublishTableUpdateAsync(message, cancellationToken);
        public Task PublishJoinRequestAsync(JoinRequestMessage message, System.Threading.CancellationToken cancellationToken = default) => inner.PublishJoinRequestAsync(message, cancellationToken);
        public Task PublishCharactersUpdatedAsync(CharactersUpdatedMessage message, System.Threading.CancellationToken cancellationToken = default) => inner.PublishCharactersUpdatedAsync(message, cancellationToken);
        public Task PublishTargetingRequestAsync(TargetingRequestMessage message, System.Threading.CancellationToken cancellationToken = default) => inner.PublishTargetingRequestAsync(message, cancellationToken);
        public Task PublishTargetingResponseAsync(TargetingResponseMessage message, System.Threading.CancellationToken cancellationToken = default) => inner.PublishTargetingResponseAsync(message, cancellationToken);
        public Task PublishTargetingCancelledAsync(TargetingCancelledMessage message, System.Threading.CancellationToken cancellationToken = default) => inner.PublishTargetingCancelledAsync(message, cancellationToken);
        public Task ConnectAsync(System.Threading.CancellationToken cancellationToken = default) => inner.ConnectAsync(cancellationToken);
        public bool IsConnected => inner.IsConnected;
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    private sealed record World(Guid TableId, int SceneId, int AlicePc, int BobPc, int Npc, int HiddenNpc, Guid AliceToken);

    private ISceneDal SceneDal => Services!.GetRequiredService<ISceneDal>();
    private ITableDal TableDal => Services!.GetRequiredService<ITableDal>();
    private TableTimeService Time => Services!.GetRequiredService<TableTimeService>();
    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();

    private void SignInAsGm() => SignIn(Gm, Roles.GameMaster);
    private void SignInAsPlayer(int id) => SignIn(id, Roles.Player);
    private static async Task<string> RefusedAsync(Func<Task> action) =>
        (await Assert.ThrowsAsync<DataPortalException>(action)).BusinessExceptionMessage;

    /// <summary>
    /// The GM's table (Alice's and Bob's characters, a visible NPC and a hidden one, each with 6 AP
    /// and 10 FAT) with the GM's 20 × 10 map (1.5 m squares) up and Alice's token at (2.5, 2.5).
    /// Signed in as the GM; in combat when <paramref name="combat"/>.
    /// </summary>
    private async Task<World> SetupAsync(bool combat = true)
    {
        InitServices(seedData: false);
        var portal = Portal<CharacterEdit>();
        async Task<int> NewCharacterAsync(int playerId, string name, bool npc = false, bool visible = true)
        {
            var c = portal.Create(playerId);
            c.Name = name;
            c.IsNpc = npc;
            c.VisibleToPlayers = visible;
            c.ActionPoints.Available = 6;
            c.Fatigue.Value = 10;
            return (await c.SaveAsync()).Id;
        }
        var alice = await NewCharacterAsync(Alice, "Alia");
        var bob = await NewCharacterAsync(Bob, "Borin");
        var npc = await NewCharacterAsync(Gm, "Goblin", npc: true);
        var hidden = await NewCharacterAsync(Gm, "Lurker", npc: true, visible: false);
        var table = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        foreach (var (id, playerId) in new[] { (alice, Alice), (bob, Bob), (npc, Gm), (hidden, Gm) })
            await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = id, PlayerId = playerId, JoinedAt = DateTime.UtcNow });

        SignInAsGm();
        var map = await Portal<MapEdit>().CreateAsync();
        map.Name = "Field";
        map.WidthSquares = 20;
        map.HeightSquares = 10;
        map = await map.SaveAsync();
        var sceneId = (await Portal<SceneActivator>().ExecuteAsync(table.Id, SceneActivation.FromMap, map.Id)).SceneId!.Value;
        await Portal<TokenPlacer>().ExecuteAsync(table.Id, alice, 2.5, 2.5);
        var aliceToken = (await SceneDal.GetTokensAsync(sceneId)).Single(t => t.CharacterId == alice).Id;
        if (combat)
            Assert.IsTrue((await Time.StartCombatAsync(table.Id)).Changed);
        return new World(table.Id, sceneId, alice, bob, npc, hidden, aliceToken);
    }

    private async Task<SceneTokenDto> TokenAsync(Guid id) => (await SceneDal.GetTokenAsync(id))!;

    private async Task<Guid> PlaceAsync(World w, int characterId, double x, double y)
    {
        SignInAsGm();
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, characterId, x, y);
        return (await SceneDal.GetTokensAsync(w.SceneId)).Single(t => t.CharacterId == characterId).Id;
    }

    private Task<TokenMover> MoveAsync(World w, Guid token, double x, double y) =>
        Portal<TokenMover>().ExecuteAsync(w.TableId, token, x, y);

    private Task<TokenMover> SprintAndMoveAsync(World w, Guid token, double x, double y, SprintKind kind,
        ActionCostType cost = ActionCostType.OneAPOneFat) =>
        Portal<TokenMover>().ExecuteAsync(w.TableId, token, x, y, kind, cost);

    private async Task<CharacterEdit> CharacterAsync(int id)
    {
        SignInAsGm();
        return await Portal<CharacterEdit>().FetchAsync(id);
    }

    private async Task<List<string>> CollectLogAsync(Guid tableId, Func<Task> action)
    {
        var lines = new List<string>();
        using (Services!.GetRequiredService<IActivityLogService>().Subscribe(tableId, m => lines.Add(m.Message)))
            await action();
        return lines;
    }

    // ----- MapMovement -----

    [TestMethod]
    [DataRow(TokenRoundSprint.None, false, 4)]
    [DataRow(TokenRoundSprint.Sprint, false, 9)]
    [DataRow(TokenRoundSprint.FullRound, false, 25)]
    [DataRow(TokenRoundSprint.None, true, 1)]
    [DataRow(TokenRoundSprint.Sprint, true, 4)]
    [DataRow(TokenRoundSprint.FullRound, true, 16)]
    public void LimitMeters_SprintAndTerrain_OneRangeCategoryLessInDifficultTerrain(TokenRoundSprint sprint, bool difficult, int meters) =>
        Assert.AreEqual(meters, MapMovement.LimitMeters(sprint, difficult));

    [TestMethod]
    [DataRow(0.0, 4.0, TokenRoundSprint.None, true, TokenRoundSprint.None)]
    [DataRow(3.0, 3.0, TokenRoundSprint.None, false, TokenRoundSprint.Sprint)]
    [DataRow(3.0, 9.0, TokenRoundSprint.None, false, TokenRoundSprint.FullRound)]
    [DataRow(6.0, 3.0, TokenRoundSprint.Sprint, true, TokenRoundSprint.None)]
    [DataRow(6.0, 4.5, TokenRoundSprint.Sprint, false, TokenRoundSprint.FullRound)]
    [DataRow(20.0, 6.0, TokenRoundSprint.FullRound, false, TokenRoundSprint.None)]
    [DataRow(0.0, 30.0, TokenRoundSprint.None, false, TokenRoundSprint.None)]
    public void Check_RoundTotal_AllowedOrTheSprintThatWould(double moved, double meters, TokenRoundSprint sprint, bool allowed, TokenRoundSprint needed)
    {
        var check = MapMovement.Check("Alia", moved, meters, sprint, difficult: false);

        Assert.AreEqual(allowed, check.Allowed);
        Assert.AreEqual(needed, check.SprintNeeded);
        Assert.AreEqual(allowed, check.Refusal == null);
    }

    [TestMethod]
    public void Check_PastFreePositioning_SaysHowFarAndWhatASprintGives()
    {
        var check = MapMovement.Check("Alia", 3, 3, TokenRoundSprint.None, difficult: false);

        StringAssert.Contains(check.Refusal, "Alia has moved 3 m this round");
        StringAssert.Contains(check.Refusal, "6 m is more than the 4 m free positioning allows");
        StringAssert.Contains(check.Refusal, "A sprint (an action: 1 AP + 1 FAT, or 2 AP) allows 9 m");
    }

    [TestMethod]
    public void DifficultRegions_Shapes_InMeters()
    {
        var doc = new MapDocumentDto { Grid = new MapGridDto { MetersPerSquare = 2 } };
        doc.Regions.Add(new MapRegionDto { Shape = MapRegionShape.Rectangle, Terrain = MapTerrain.Difficult, Points = [new() { X = 3, Y = 1 }, new() { X = 1, Y = 3 }] });
        doc.Regions.Add(new MapRegionDto { Shape = MapRegionShape.Circle, Terrain = MapTerrain.Difficult, Points = [new() { X = 10, Y = 10 }], Radius = 1 });
        doc.Regions.Add(new MapRegionDto { Shape = MapRegionShape.Polygon, Terrain = MapTerrain.Normal, Points = [new() { X = 0, Y = 0 }, new() { X = 1, Y = 0 }, new() { X = 0, Y = 1 }] });

        var regions = MapMovement.DifficultRegions(doc);

        Assert.HasCount(2, regions);
        Assert.IsTrue(regions[0].Shape.Contains(new MapPoint(4, 4)), "the rectangle from (2, 2) m to (6, 6) m");
        Assert.IsFalse(regions[0].Shape.Contains(new MapPoint(7, 4)));
        Assert.IsTrue(regions[1].Shape.Contains(new MapPoint(21.5, 20)), "the circle, 2 m round (20, 20) m");
    }

    // ----- Metering -----

    [TestMethod]
    public async Task TokenMover_OutOfCombat_FreeAndUnmetered()
    {
        var w = await SetupAsync(combat: false);
        SignInAsPlayer(Alice);

        var moved = await MoveAsync(w, w.AliceToken, 15.5, 2.5);

        Assert.IsTrue(moved.Moved);
        Assert.AreEqual(15.5, moved.X, 1e-9);
        Assert.AreEqual(0, moved.LimitMeters);
        Assert.AreEqual(0, (await TokenAsync(w.AliceToken)).MovedThisRound);
    }

    [TestMethod]
    public async Task TokenMover_InCombat_RecordsTheMetersMoved()
    {
        var w = await SetupAsync();
        SignInAsPlayer(Alice);

        var moved = await MoveAsync(w, w.AliceToken, 4.5, 2.5);

        Assert.IsTrue(moved.Moved);
        Assert.AreEqual(3.0, moved.MovedThisRound, 1e-9);
        Assert.AreEqual(4, moved.LimitMeters);
        Assert.AreEqual(3.0, (await TokenAsync(w.AliceToken)).MovedThisRound, 1e-9);
    }

    [TestMethod]
    public async Task TokenMover_PastFreePositioning_RefusedWithASprintOffered()
    {
        var w = await SetupAsync();
        SignInAsPlayer(Alice);
        await MoveAsync(w, w.AliceToken, 4.5, 2.5);

        var refused = await MoveAsync(w, w.AliceToken, 6.5, 2.5);

        Assert.IsFalse(refused.Moved);
        StringAssert.Contains(refused.Refusal, "Alia has moved 3 m this round");
        StringAssert.Contains(refused.Refusal, "allows 9 m");
        Assert.AreEqual(TokenRoundSprint.Sprint, refused.SprintOffer);
        Assert.AreEqual(string.Empty, refused.SprintOfferRefusal);
        Assert.AreEqual(ActionCostType.OneAPOneFat, refused.SprintCostType);
        Assert.AreEqual(4.5, refused.X, 1e-9, "the token stays where it was");
        var token = await TokenAsync(w.AliceToken);
        Assert.AreEqual(4.5, token.X, 1e-9);
        Assert.AreEqual(3.0, token.MovedThisRound, 1e-9);
        Assert.AreEqual(6, (await CharacterAsync(w.AlicePc)).ActionPoints.Available, "nothing paid");
    }

    [TestMethod]
    public async Task TokenMover_SprintAndMove_PaysOnceAndAllowsUpToNine()
    {
        var w = await SetupAsync();
        SignInAsPlayer(Alice);
        await MoveAsync(w, w.AliceToken, 4.5, 2.5);

        List<string> log = [];
        log = await CollectLogAsync(w.TableId, async () =>
        {
            var sprinted = await SprintAndMoveAsync(w, w.AliceToken, 6.5, 2.5, SprintKind.Sprint);
            Assert.IsTrue(sprinted.Moved);
            Assert.AreEqual(6.0, sprinted.MovedThisRound, 1e-9);
            Assert.AreEqual(9, sprinted.LimitMeters);
        });
        Assert.IsTrue(log.Any(l => l.Contains("Alia sprints (up to 9 m)")), string.Join(" | ", log));

        var alia = await CharacterAsync(w.AlicePc);
        Assert.AreEqual(5, alia.ActionPoints.Available);
        Assert.AreEqual(9, alia.Fatigue.Value);
        Assert.AreEqual(1, alia.ActionPoints.ActionsTakenThisRound);
        Assert.AreEqual(TokenRoundSprint.Sprint, (await TokenAsync(w.AliceToken)).RoundSprint);

        // Up to 9 m in all without paying again
        SignInAsPlayer(Alice);
        var more = await MoveAsync(w, w.AliceToken, 8.5, 2.5);
        Assert.IsTrue(more.Moved);
        Assert.AreEqual(9.0, more.MovedThisRound, 1e-9);
        Assert.AreEqual(5, (await CharacterAsync(w.AlicePc)).ActionPoints.Available, "paid once");

        // Past 9 m: a full-round sprint would do it, but Alia has acted (the sprint)
        SignInAsPlayer(Alice);
        var past = await MoveAsync(w, w.AliceToken, 9.5, 2.5);
        Assert.IsFalse(past.Moved);
        Assert.AreEqual(TokenRoundSprint.FullRound, past.SprintOffer);
        StringAssert.Contains(past.SprintOfferRefusal, "takes the whole round");
    }

    [TestMethod]
    public async Task TokenMover_SprintWhenTheMoveFits_NotCharged()
    {
        var w = await SetupAsync();
        SignInAsPlayer(Alice);

        var moved = await SprintAndMoveAsync(w, w.AliceToken, 4.5, 2.5, SprintKind.Sprint);

        Assert.IsTrue(moved.Moved);
        Assert.AreEqual(4, moved.LimitMeters);
        Assert.AreEqual(6, (await CharacterAsync(w.AlicePc)).ActionPoints.Available);
        Assert.AreEqual(TokenRoundSprint.None, (await TokenAsync(w.AliceToken)).RoundSprint);
    }

    [TestMethod]
    public async Task TokenMover_FullRoundSprint_BeforeActing_MovesUpToTwentyFive()
    {
        var w = await SetupAsync();
        SignInAsPlayer(Alice);

        var refused = await MoveAsync(w, w.AliceToken, 10.5, 2.5); // 12 m
        Assert.IsFalse(refused.Moved);
        Assert.AreEqual(TokenRoundSprint.FullRound, refused.SprintOffer);
        Assert.AreEqual(string.Empty, refused.SprintOfferRefusal);

        var sprinted = await SprintAndMoveAsync(w, w.AliceToken, 10.5, 2.5, SprintKind.FullRound, ActionCostType.TwoAP);

        Assert.IsTrue(sprinted.Moved);
        Assert.AreEqual(25, sprinted.LimitMeters);
        var alia = await CharacterAsync(w.AlicePc);
        Assert.AreEqual(0, alia.ActionPoints.Available, "the round's other AP is held");
        Assert.IsTrue(alia.ActionPoints.Locked > 0);
        Assert.AreEqual(TokenRoundSprint.FullRound, (await TokenAsync(w.AliceToken)).RoundSprint);
    }

    [TestMethod]
    public async Task TokenMover_FullRoundSprintSpoiled_NoMoreMovementThisRound()
    {
        // A full-round sprint is a full-round action (#309): spoiled (here dropped; an active defense
        // does the same), its movement stops, though the round's 25 m limit is still recorded
        var w = await SetupAsync();
        SignInAsPlayer(Alice);
        Assert.IsTrue((await SprintAndMoveAsync(w, w.AliceToken, 10.5, 2.5, SprintKind.FullRound, ActionCostType.TwoAP)).Moved);
        SignInAsPlayer(Alice);
        Assert.IsTrue((await MoveAsync(w, w.AliceToken, 12.5, 2.5)).Moved, "while it runs, the sprint's movement goes on");

        var alia = await CharacterAsync(w.AlicePc);
        ConcentrationBehavior.BreakConcentration(alia, "Dropped");
        _ = await alia.SaveAsync();
        SignInAsPlayer(Alice);

        var message = await RefusedAsync(() => MoveAsync(w, w.AliceToken, 14.5, 2.5));

        StringAssert.Contains(message, "Alia's full-round sprint was spoiled: no more movement this round");
        Assert.AreEqual(12.5, (await TokenAsync(w.AliceToken)).X, 1e-9);
    }

    [TestMethod]
    public async Task TokenMover_FullRoundSprintAfterActing_RefusedAndNothingChanges()
    {
        var w = await SetupAsync();
        var alia = await CharacterAsync(w.AlicePc);
        alia.ActionPoints.PayAction(ActionCost.For(ActionCostType.TwoAP));
        _ = await alia.SaveAsync();
        SignInAsPlayer(Alice);

        var refused = await MoveAsync(w, w.AliceToken, 10.5, 2.5);
        StringAssert.Contains(refused.SprintOfferRefusal, "takes the whole round");
        var message = await RefusedAsync(() => SprintAndMoveAsync(w, w.AliceToken, 10.5, 2.5, SprintKind.FullRound));

        StringAssert.Contains(message, "takes the whole round");
        Assert.AreEqual(4, (await CharacterAsync(w.AlicePc)).ActionPoints.Available, "only the earlier action paid");
        var token = await TokenAsync(w.AliceToken);
        Assert.AreEqual(2.5, token.X, 1e-9);
        Assert.AreEqual(0, token.MovedThisRound);
    }

    [TestMethod]
    public async Task TokenMover_SprintThatStillFallsShort_UndoesThePayment()
    {
        var w = await SetupAsync();
        SignInAsPlayer(Alice);

        // 12 m needs a full-round sprint; a sprint action (9 m) isn't enough
        var message = await RefusedAsync(() => SprintAndMoveAsync(w, w.AliceToken, 10.5, 2.5, SprintKind.Sprint));

        StringAssert.Contains(message, "the 9 m a sprint allows");
        Assert.AreEqual(6, (await CharacterAsync(w.AlicePc)).ActionPoints.Available);
        Assert.AreEqual(TokenRoundSprint.None, (await TokenAsync(w.AliceToken)).RoundSprint);
    }

    [TestMethod]
    public async Task TokenMover_Gm_NeverMeteredOrCharged_NpcMovesRecorded()
    {
        var w = await SetupAsync();
        var goblin = await PlaceAsync(w, w.Npc, 12.5, 6.5);

        var pc = await MoveAsync(w, w.AliceToken, 18.5, 2.5); // 24 m
        var npc = await MoveAsync(w, goblin, 14.5, 6.5);

        Assert.IsTrue(pc.Moved);
        Assert.AreEqual(0, (await TokenAsync(w.AliceToken)).MovedThisRound, "the GM placing a PC isn't the PC moving");
        Assert.AreEqual(3.0, (await TokenAsync(goblin)).MovedThisRound, 1e-9, "the GM moving an NPC is the NPC moving");
        Assert.AreEqual(0, npc.LimitMeters, "never metered");
        Assert.AreEqual(6, (await CharacterAsync(w.AlicePc)).ActionPoints.Available);
    }

    [TestMethod]
    public async Task TokenMover_WallStopsTheMove_MetersToWhereItStopped()
    {
        var w = await SetupAsync();
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 4.0, 0.0, 4.0, 10.0 }, WallKind.Wall);
        SignInAsPlayer(Alice);

        // A 6 m drop past a wall 2.25 m away: stopped at the wall, within free positioning
        var moved = await MoveAsync(w, w.AliceToken, 6.5, 2.5);

        Assert.IsTrue(moved.Moved);
        Assert.IsTrue(moved.Blocked);
        Assert.AreEqual((moved.X - 2.5) * 1.5, moved.MovedThisRound, 1e-6);
        Assert.IsTrue(moved.MovedThisRound < 2.25);
    }

    // ----- The Play page's Sprint -----

    [TestMethod]
    public async Task TokenSprintRecorder_SprintTile_RaisesTheRoundsLimit()
    {
        var w = await SetupAsync();
        SignInAsPlayer(Alice);

        var recorded = await Portal<TokenSprintRecorder>().ExecuteAsync(w.AlicePc, w.TableId, SprintKind.Sprint);

        Assert.IsTrue(recorded.Recorded);
        Assert.AreEqual(TokenRoundSprint.Sprint, (await TokenAsync(w.AliceToken)).RoundSprint);
        SignInAsPlayer(Alice);
        var moved = await MoveAsync(w, w.AliceToken, 6.5, 2.5); // 6 m
        Assert.IsTrue(moved.Moved);
        Assert.AreEqual(9, moved.LimitMeters);
    }

    [TestMethod]
    public async Task TokenSprintRecorder_SprintsDontAddUp_TheHighestStays()
    {
        var w = await SetupAsync();
        SignInAsPlayer(Alice);

        await Portal<TokenSprintRecorder>().ExecuteAsync(w.AlicePc, w.TableId, SprintKind.FullRound);
        await Portal<TokenSprintRecorder>().ExecuteAsync(w.AlicePc, w.TableId, SprintKind.Sprint);

        Assert.AreEqual(TokenRoundSprint.FullRound, (await TokenAsync(w.AliceToken)).RoundSprint);
    }

    [TestMethod]
    public async Task TokenSprintRecorder_OutOfCombatOrNoToken_RecordsNothing()
    {
        var w = await SetupAsync(combat: false);
        SignInAsPlayer(Alice);
        Assert.IsFalse((await Portal<TokenSprintRecorder>().ExecuteAsync(w.AlicePc, w.TableId, SprintKind.Sprint)).Recorded);

        SignInAsGm();
        await Time.StartCombatAsync(w.TableId);
        SignInAsPlayer(Bob);
        Assert.IsFalse((await Portal<TokenSprintRecorder>().ExecuteAsync(w.BobPc, w.TableId, SprintKind.Sprint)).Recorded, "Borin has no token");
    }

    [TestMethod]
    public async Task TokenSprintRecorder_SomeoneElsesCharacter_Denied()
    {
        var w = await SetupAsync();
        SignInAsPlayer(Bob);

        await Assert.ThrowsAsync<Csla.Security.SecurityException>(() =>
            Portal<TokenSprintRecorder>().ExecuteAsync(w.AlicePc, w.TableId, SprintKind.FullRound));
    }

    // ----- Round end -----

    private async Task<World> MovedAndSprintedAsync()
    {
        var w = await SetupAsync();
        SignInAsPlayer(Alice);
        await SprintAndMoveAsync(w, w.AliceToken, 6.5, 2.5, SprintKind.Sprint);
        var token = await TokenAsync(w.AliceToken);
        Assert.AreEqual(6.0, token.MovedThisRound, 1e-9);
        Assert.AreEqual(TokenRoundSprint.Sprint, token.RoundSprint);
        SignInAsGm();
        return w;
    }

    private async Task AssertClearedAsync(World w)
    {
        var token = await TokenAsync(w.AliceToken);
        Assert.AreEqual(0, token.MovedThisRound);
        Assert.AreEqual(TokenRoundSprint.None, token.RoundSprint);
    }

    [TestMethod]
    public async Task AdvanceRoundsAsync_RoundEnds_ClearsTheRoundsMovement()
    {
        var w = await MovedAndSprintedAsync();

        var updates = new List<MapUpdateMessage>();
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(w.TableId, updates.Add))
            await Time.AdvanceRoundsAsync(w.TableId);

        await AssertClearedAsync(w);
        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.TokensChanged), "the map views fetch the tokens again");
        // A fresh 4 m
        SignInAsPlayer(Alice);
        var moved = await MoveAsync(w, w.AliceToken, 9.0, 2.5);
        Assert.IsTrue(moved.Moved);
        Assert.AreEqual(4, moved.LimitMeters);
    }

    [TestMethod]
    public async Task AdvanceTimeAsync_TimeSkip_ClearsTheRoundsMovement()
    {
        var w = await MovedAndSprintedAsync();

        await Time.AdvanceTimeAsync(w.TableId, 60);

        await AssertClearedAsync(w);
    }

    [TestMethod]
    public async Task EndCombatAsync_MovedAndSprinted_ClearsTheRoundsMovement()
    {
        var w = await MovedAndSprintedAsync();

        await Time.EndCombatAsync(w.TableId);

        await AssertClearedAsync(w);
    }

    [TestMethod]
    public async Task StartAndEndCombatAsync_NothingMoved_MapViewsStillFetchAgain()
    {
        var w = await SetupAsync(combat: false);

        var updates = new List<MapUpdateMessage>();
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(w.TableId, updates.Add))
        {
            await Time.StartCombatAsync(w.TableId);
            await Time.EndCombatAsync(w.TableId);
        }

        Assert.AreEqual(2, updates.Count(u => u.Kind == MapUpdateKind.TokensChanged), "they show the round's movement only in combat");
    }

    [TestMethod]
    public async Task StartCombatAsync_LeftoverMovement_StartsFromNothing()
    {
        var w = await SetupAsync(combat: false);
        await SceneDal.SetRoundMovementAsync(w.AliceToken, 7, TokenRoundSprint.FullRound);

        await Time.StartCombatAsync(w.TableId);

        await AssertClearedAsync(w);
    }

    [TestMethod]
    public async Task ClearRoundMovementAsync_TwoTables_ClearsOnlyThatTablesScenes()
    {
        var w = await SetupAsync();
        var other = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Elsewhere", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        var otherScene = await SceneDal.AddSceneAsync(new SceneDto { TableId = other.Id, Name = "There" });
        var otherToken = await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = otherScene.Id, Name = "Crate", Kind = SceneTokenKind.Object, MovedThisRound = 2 });
        await SceneDal.SetRoundMovementAsync(w.AliceToken, 3, TokenRoundSprint.Sprint);

        Assert.AreEqual(1, await SceneDal.ClearRoundMovementAsync(w.TableId));

        await AssertClearedAsync(w);
        Assert.AreEqual(2, (await TokenAsync(otherToken.Id)).MovedThisRound);
    }

    // ----- Difficult terrain -----

    [TestMethod]
    public async Task TokenMover_ThroughDifficultTerrain_LimitOneRangeCategoryLess()
    {
        var w = await SetupAsync();
        var scene = await SceneDal.GetSceneAsync(w.SceneId);
        scene.Document.Regions.Add(new MapRegionDto
        {
            Id = Guid.NewGuid(), Name = "Mud", Shape = MapRegionShape.Rectangle, Terrain = MapTerrain.Difficult,
            Points = [new() { X = 3, Y = 0 }, new() { X = 5, Y = 10 }]
        });
        await SceneDal.SaveSceneDocumentAsync(scene);
        SignInAsPlayer(Alice);

        // 3 m through the mud: past the 1 m free positioning allows there; a sprint allows 4 m
        var refused = await MoveAsync(w, w.AliceToken, 4.5, 2.5);
        Assert.IsFalse(refused.Moved);
        StringAssert.Contains(refused.Refusal, "the 1 m free positioning allows through difficult terrain");
        Assert.AreEqual(TokenRoundSprint.Sprint, refused.SprintOffer);

        // The same 3 m the other way, on firm ground, is free
        var firm = await MoveAsync(w, w.AliceToken, 0.5, 2.5);
        Assert.IsTrue(firm.Moved);
    }

    // ----- Impassable ground -----

    private async Task<Guid> ChasmAsync(World w, params MapRegionTriggerDto[] triggers)
    {
        var scene = await SceneDal.GetSceneAsync(w.SceneId);
        var chasm = new MapRegionDto
        {
            Id = Guid.NewGuid(), Name = "Chasm", Shape = MapRegionShape.Rectangle, Terrain = MapTerrain.Impassable,
            Points = [new() { X = 4, Y = 0 }, new() { X = 8, Y = 10 }], Triggers = [.. triggers]
        };
        scene.Document.Regions.Add(chasm);
        await SceneDal.SaveSceneDocumentAsync(scene);
        return chasm.Id;
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task TokenMover_IntoImpassableGround_StopsAtTheEdgeAndSaysWhy(bool combat)
    {
        var w = await SetupAsync(combat);
        await ChasmAsync(w, new MapRegionTriggerDto { Id = Guid.NewGuid(), Automatic = true, RevealLayerId = null, Message = "You fall." });
        SignInAsPlayer(Alice);

        // A 15 m drag, but only the 2.2 m to the edge are walked and metered
        var moved = await MoveAsync(w, w.AliceToken, 12.5, 2.5);

        Assert.IsTrue(moved.Moved, moved.Refusal);
        Assert.AreEqual("The ground there can't be crossed.", moved.BlockedReason);
        Assert.AreEqual(4 - MapGeometry.WallStandoff / 1.5, moved.X, 0.001);
        if (combat)
            Assert.AreEqual(2.2, moved.MovedThisRound, 0.01);
    }

    [TestMethod]
    [DataRow(MapTerrain.Impassable)]
    [DataRow(MapTerrain.Difficult)]
    public async Task TokenMover_TheGmsMove_IntoAnyGround(MapTerrain terrain)
    {
        var w = await SetupAsync();
        var id = await ChasmAsync(w);
        var scene = await SceneDal.GetSceneAsync(w.SceneId);
        scene.Document.Regions.Single(r => r.Id == id).Terrain = terrain;
        await SceneDal.SaveSceneDocumentAsync(scene);

        var moved = await MoveAsync(w, w.AliceToken, 6.5, 2.5);

        Assert.AreEqual((6.5, 2.5), (moved.X, moved.Y));
        Assert.AreEqual(string.Empty, moved.BlockedReason);

        // And its player can walk it out
        SignInAsPlayer(Alice);
        var stay = await MoveAsync(w, w.AliceToken, 6.0, 2.5);
        Assert.AreEqual(terrain == MapTerrain.Impassable ? "The ground there can't be crossed." : string.Empty, stay.BlockedReason);
    }

    [TestMethod]
    public async Task TokenMover_InsideImpassableGround_WalksOut()
    {
        var w = await SetupAsync();
        await ChasmAsync(w);
        await MoveAsync(w, w.AliceToken, 5.0, 2.5);
        SignInAsPlayer(Alice);

        var moved = await MoveAsync(w, w.AliceToken, 3.0, 2.5);

        Assert.AreEqual((3.0, 2.5), (moved.X, moved.Y));
        Assert.AreEqual(string.Empty, moved.BlockedReason);
    }

    [TestMethod]
    public async Task TokenMover_TriggerThatMovesTheToken_PutsItInside()
    {
        var w = await SetupAsync(combat: false);
        var chasm = await ChasmAsync(w);
        var scene = await SceneDal.GetSceneAsync(w.SceneId);
        scene.Document.Regions.Add(new MapRegionDto
        {
            Id = Guid.NewGuid(), Name = "Loose rock", Shape = MapRegionShape.Rectangle, Points = [new() { X = 3, Y = 2 }, new() { X = 4, Y = 3 }],
            Triggers = [new MapRegionTriggerDto { Id = Guid.NewGuid(), Automatic = true, MoveToRegionId = chasm }]
        });
        await SceneDal.SaveSceneDocumentAsync(scene);
        SignInAsPlayer(Alice);

        await MoveAsync(w, w.AliceToken, 3.5, 2.5);

        var token = await TokenAsync(w.AliceToken);
        Assert.IsTrue(token.X is > 4 and < 8, $"in the chasm, at ({token.X}, {token.Y})");
    }

    // ----- Leaving reach -----

    [TestMethod]
    public async Task TokenMover_LeavesAnOpponentsReach_LoggedForTheGm()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.Npc, 3.5, 2.5);       // next to Alia
        await PlaceAsync(w, w.HiddenNpc, 2.5, 3.5); // next to her too, but players don't see it
        await PlaceAsync(w, w.BobPc, 2.5, 1.5);     // a friend
        SignInAsPlayer(Alice);

        var log = await CollectLogAsync(w.TableId, () => MoveAsync(w, w.AliceToken, 0.5, 2.5));

        Assert.IsTrue(log.Contains("Alia leaves Goblin's reach (may allow an opportunity attack, GM's call)."), string.Join(" | ", log));
        Assert.IsFalse(log.Any(l => l.Contains("Lurker")), "a hidden NPC's name isn't put in the table's log");
        Assert.IsFalse(log.Any(l => l.Contains("Borin")), "not an opponent");
    }

    [TestMethod]
    public async Task TokenMover_StaysInReach_NothingLogged()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.Npc, 3.5, 2.5);
        SignInAsPlayer(Alice);

        var log = await CollectLogAsync(w.TableId, () => MoveAsync(w, w.AliceToken, 2.5, 3.5)); // still diagonal to it

        Assert.IsFalse(log.Any(l => l.Contains("reach")), string.Join(" | ", log));
    }

    /// <summary>Gives <paramref name="characterId"/> a spear (Reach 2) in hand, or one slung on its back.</summary>
    private async Task GiveSpearAsync(int characterId, EquipmentSlot slot = EquipmentSlot.MainHand)
    {
        var spear = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Spear", ItemType = ItemType.Weapon, WeaponType = WeaponType.Polearm, Reach = 2,
            EquipmentSlots = [EquipmentSlot.MainHand, EquipmentSlot.Back], RelatedSkill = "Polearms", DamageClass = 1, IsActive = true
        });
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        var item = await itemDal.AddItemAsync(new CharacterItem { Id = Guid.NewGuid(), ItemTemplateId = spear.Id, OwnerCharacterId = characterId, StackSize = 1 });
        await itemDal.EquipItemAsync(item.Id, [slot]);
    }

    // Stage 17: an opponent's reach is the longest of its equipped melee weapons (a spear: Range 2, 4.25 m edge to edge)
    [TestMethod]
    [DataRow(true, 1.5, true)]    // 3.5 m to 5 m: out of the spear's reach
    [DataRow(true, 2.0, false)]   // 3.5 m to 4.25 m: still within it
    [DataRow(false, 1.5, false)]  // unarmed: 3.5 m was never within its reach
    public async Task TokenMover_LeavesASpearmansReach_ByItsWeaponsReach(bool spear, double toX, bool logged)
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.Npc, 5.5, 2.5); // 3 squares east of Alia: 3.5 m edge to edge
        if (spear)
            await GiveSpearAsync(w.Npc);
        SignInAsPlayer(Alice);

        var log = await CollectLogAsync(w.TableId, () => MoveAsync(w, w.AliceToken, toX, 2.5));

        Assert.AreEqual(logged, log.Contains("Alia leaves Goblin's reach (may allow an opportunity attack, GM's call)."), string.Join(" | ", log));
    }

    [TestMethod]
    public async Task TokenMover_SpearSlungOnTheBack_NotInHand_ReachOne()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.Npc, 5.5, 2.5);
        await GiveSpearAsync(w.Npc, EquipmentSlot.Back);
        SignInAsPlayer(Alice);

        var log = await CollectLogAsync(w.TableId, () => MoveAsync(w, w.AliceToken, 1.5, 2.5));

        Assert.IsFalse(log.Any(l => l.Contains("reach")), string.Join(" | ", log));
    }

    [TestMethod]
    public async Task TokenMover_LeavesADiagonalNeighbour_InRangeOneByTheTolerance_Logged()
    {
        // Reach is distance only: on 1.5 m squares a diagonal neighbour is 1.12 m away, within Range 1's 1 m with the
        // 0.25 m tolerance, so leaving it is logged
        var w = await SetupAsync();
        await PlaceAsync(w, w.Npc, 3.5, 3.5);
        SignInAsPlayer(Alice);

        var log = await CollectLogAsync(w.TableId, () => MoveAsync(w, w.AliceToken, 1.5, 2.5));

        Assert.IsTrue(log.Contains("Alia leaves Goblin's reach (may allow an opportunity attack, GM's call)."), string.Join(" | ", log));
    }

    [TestMethod]
    public async Task TokenMover_CrossedDifficultTerrainEarlierThisRound_LowerLimitForLaterMoves()
    {
        var w = await SetupAsync();
        await MudAsync(w, 2.0, 2.4); // a strip of mud
        SignInAsPlayer(Alice);

        // 0.9 m across the strip: within the 1 m the mud allows
        var first = await MoveAsync(w, w.AliceToken, 1.9, 2.5);
        Assert.IsTrue(first.Moved);
        Assert.AreEqual(1, first.LimitMeters);
        Assert.IsTrue((await TokenAsync(w.AliceToken)).RoundDifficultTerrain);

        // Then 2.7 m on firm ground: the round crossed the mud, so 3.6 m is past its 1 m
        var then = await MoveAsync(w, w.AliceToken, 0.1, 2.5);
        Assert.IsFalse(then.Moved);
        StringAssert.Contains(then.Refusal, "the 1 m free positioning allows through difficult terrain");
        Assert.AreEqual(TokenRoundSprint.Sprint, then.SprintOffer, "a sprint allows 4 m in difficult terrain");
    }

    [TestMethod]
    public async Task TokenMover_IntoDifficultTerrainAfterFirmGround_CheckedAgainstTheRoundsTotal()
    {
        var w = await SetupAsync();
        await MudAsync(w, 6, 8);
        SignInAsPlayer(Alice);

        // 3 m on firm ground: free positioning (4 m)
        Assert.IsTrue((await MoveAsync(w, w.AliceToken, 4.5, 2.5)).Moved);
        Assert.IsFalse((await TokenAsync(w.AliceToken)).RoundDifficultTerrain);

        // A short step into the mud: 5.4 m this round, past the 1 m the mud allows
        var into = await MoveAsync(w, w.AliceToken, 6.1, 2.5);
        Assert.IsFalse(into.Moved);
        StringAssert.Contains(into.Refusal, "through difficult terrain");
        Assert.AreEqual(TokenRoundSprint.FullRound, into.SprintOffer, "past the 4 m a sprint allows there; a full-round sprint allows 16 m");
        Assert.IsFalse((await TokenAsync(w.AliceToken)).RoundDifficultTerrain, "a refused move records nothing");
    }

    [TestMethod]
    public async Task TokenMover_CharacterCantAct_PlayerRefusedGmMovesIt()
    {
        var w = await SetupAsync();
        var alia = await CharacterAsync(w.AlicePc);
        alia.IsPassedOut = true;
        _ = await alia.SaveAsync();
        SignInAsPlayer(Alice);

        var message = await RefusedAsync(() => MoveAsync(w, w.AliceToken, 3.5, 2.5));

        StringAssert.Contains(message, "Alia is passed out");
        Assert.AreEqual(2.5, (await TokenAsync(w.AliceToken)).X, 1e-9);
        SignInAsGm();
        Assert.IsTrue((await MoveAsync(w, w.AliceToken, 3.5, 2.5)).Moved, "the GM can still move the token");
    }

    [TestMethod]
    public async Task TokenMover_CharacterUpdateFailsAfterTheSprint_MoveStillMadeAndPublished()
    {
        var w = await SetupAsync();
        SignInAsPlayer(Alice);
        await MoveAsync(w, w.AliceToken, 4.5, 2.5);
        _publisher!.FailCharacterUpdates = true;

        var updates = new List<MapUpdateMessage>();
        TokenMover sprinted;
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(w.TableId, updates.Add))
            sprinted = await SprintAndMoveAsync(w, w.AliceToken, 6.5, 2.5, SprintKind.Sprint);

        Assert.IsTrue(sprinted.Moved);
        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.TokenMoved && u.TokenId == w.AliceToken), "the map views still hear of the move");
        Assert.AreEqual(6.5, (await TokenAsync(w.AliceToken)).X, 1e-9);
        Assert.AreEqual(5, (await CharacterAsync(w.AlicePc)).ActionPoints.Available);
    }

    [TestMethod]
    public async Task TokenMover_LeavesTheReachOfOneWhoCantActOrIsntAnOpponent_NothingLogged()
    {
        var w = await SetupAsync();
        var goblin = await CharacterAsync(w.Npc);
        goblin.IsPassedOut = true;
        _ = await goblin.SaveAsync();
        var lurker = await CharacterAsync(w.HiddenNpc);
        lurker.VisibleToPlayers = true;
        lurker.DefaultDisposition = NpcDisposition.Neutral;
        _ = await lurker.SaveAsync();
        await PlaceAsync(w, w.Npc, 3.5, 2.5);
        await PlaceAsync(w, w.HiddenNpc, 2.5, 3.5);
        SignInAsPlayer(Alice);

        var log = await CollectLogAsync(w.TableId, () => MoveAsync(w, w.AliceToken, 0.5, 2.5));

        Assert.IsFalse(log.Any(l => l.Contains("reach")), string.Join(" | ", log));
    }

    private async Task MudAsync(World w, double fromX, double toX)
    {
        var scene = await SceneDal.GetSceneAsync(w.SceneId);
        scene.Document.Regions.Add(new MapRegionDto
        {
            Id = Guid.NewGuid(), Name = "Mud", Shape = MapRegionShape.Rectangle, Terrain = MapTerrain.Difficult,
            Points = [new() { X = fromX, Y = 0 }, new() { X = toX, Y = 10 }]
        });
        await SceneDal.SaveSceneDocumentAsync(scene);
    }

    // ----- Moving flags -----

    [TestMethod]
    public async Task GetFactsAsync_TokensMovedThisRound_SayWhoIsMoving()
    {
        var w = await SetupAsync();
        var goblin = await PlaceAsync(w, w.Npc, 8.5, 2.5);
        SignInAsPlayer(Alice);
        await MoveAsync(w, w.AliceToken, 4.5, 2.5);

        var queries = Services!.GetRequiredService<MapQueries>();
        var aliceAttacks = await queries.GetFactsAsync(w.TableId, w.AlicePc, w.Npc);
        Assert.IsTrue(aliceAttacks.AttackerMoving);
        Assert.IsFalse(aliceAttacks.TargetMoving);

        SignInAsGm();
        await MoveAsync(w, goblin, 9.5, 2.5); // the GM moving the NPC
        var goblinAttacks = await Services!.GetRequiredService<MapQueries>().GetFactsAsync(w.TableId, w.Npc, w.AlicePc);
        Assert.IsTrue(goblinAttacks.AttackerMoving);
        Assert.IsTrue(goblinAttacks.TargetMoving);

        // A new round: nobody has moved
        await Time.AdvanceRoundsAsync(w.TableId);
        var nextRound = await Services!.GetRequiredService<MapQueries>().GetFactsAsync(w.TableId, w.Npc, w.AlicePc);
        Assert.IsFalse(nextRound.AttackerMoving);
        Assert.IsFalse(nextRound.TargetMoving);
    }

    [TestMethod]
    public async Task GetFactsAsync_TokenNudged_NotMoving()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.Npc, 8.5, 2.5);
        await SceneDal.SetRoundMovementAsync(w.AliceToken, 0.05, TokenRoundSprint.None);
        SignInAsPlayer(Alice);

        var facts = await Services!.GetRequiredService<MapQueries>().GetFactsAsync(w.TableId, w.AlicePc, w.Npc);

        Assert.IsFalse(facts.AttackerMoving, "a nudge isn't moving");
    }

    [TestMethod]
    public void WithMap_RangedAttackerMoved_MovingFilledInAndTheAttackerCanChangeIt()
    {
        var facts = new MapTargetFacts { Known = true, Meters = 6, RangeValue = 3, AttackerMoving = true };
        var attack = new TargetingAttackerData { ActionType = TargetingActionType.RangedAttack };

        var filled = attack.WithMap(facts, null, null);
        Assert.IsTrue(filled.IsMoving, "-2 AV, filled in");
        Assert.IsTrue(filled.IsMovingFromMap);

        var changed = filled.With(new AttackChoices { IsMoving = false });
        Assert.IsFalse(changed.IsMoving, "the attacker can change it");
        Assert.IsFalse(attack.WithMap(facts with { AttackerMoving = false }, null, null).IsMoving);
    }

    [TestMethod]
    public void WithMap_MeleeAttackerMoved_NotMoving()
    {
        var facts = new MapTargetFacts { Known = true, Meters = 0.5, RangeValue = 1, AttackerMoving = true };

        var filled = new TargetingAttackerData { ActionType = TargetingActionType.MeleeAttack }.WithMap(facts, null, null);

        Assert.IsFalse(filled.IsMoving, "closing in and striking is ordinary melee");
    }

    [TestMethod]
    public void WithMap_NotFillingMoving_AnExplicitNotMovingWins()
    {
        var facts = new MapTargetFacts { Known = true, Meters = 6, RangeValue = 3, AttackerMoving = true };

        var said = new TargetingAttackerData { ActionType = TargetingActionType.RangedAttack }.WithMap(facts, null, null, fillMoving: false);

        Assert.IsFalse(said.IsMoving);
        Assert.IsFalse(said.IsMovingFromMap);
    }

    [TestMethod]
    [DataRow(3.0, 1.04, "4.1 m is more than the 4 m")]
    [DataRow(3.0, 1.5, "4.5 m is more than the 4 m")]
    public void Check_TotalJustPastTheLimit_NeverReadsAsTheLimit(double moved, double meters, string expected) =>
        StringAssert.Contains(MapMovement.Check("Alia", moved, meters, TokenRoundSprint.None, difficult: false).Refusal, expected);

    [TestMethod]
    [DataRow(TargetingActionType.RangedAttack, true, true)]
    [DataRow(TargetingActionType.RangedAttack, false, false)]
    [DataRow(TargetingActionType.MeleeAttack, true, false)]
    public void DefenderMoving_TargetMoved_RangedOnly(TargetingActionType actionType, bool targetMoved, bool expected)
    {
        var attack = new TargetingAttackerData { ActionType = actionType }
            .WithMap(new MapTargetFacts { Known = true, Meters = 3, RangeValue = 2, TargetMoving = targetMoved }, null, null);

        Assert.AreEqual(expected, MapTargeting.DefenderMoving(attack));
        Assert.IsFalse(MapTargeting.DefenderMoving(new TargetingAttackerData { ActionType = actionType }), "no map, no default");
    }

    // ----- What a viewer is sent -----

    [TestMethod]
    public async Task SceneView_InCombat_HasTheRoundsMovement()
    {
        var w = await SetupAsync();
        SignInAsPlayer(Alice);
        await SprintAndMoveAsync(w, w.AliceToken, 6.5, 2.5, SprintKind.Sprint);

        var view = await Portal<SceneView>().FetchAsync(w.TableId);

        Assert.IsTrue(view.IsInCombat);
        var mine = view.Tokens!.Single(t => t.IsMine);
        Assert.AreEqual(6.0, mine.MovedThisRound, 1e-9);
        Assert.AreEqual(TokenRoundSprint.Sprint, mine.RoundSprint);
        Assert.AreEqual(9, mine.RoundLimitMeters);
    }
}
