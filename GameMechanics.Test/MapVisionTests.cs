using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.GamePlay;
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
/// Battle map stage 5 (design/BATTLE_MAP.md "Vision and fog of war", "Built (stage 5)"): what each
/// viewer is sent of a scene by sight and light, exploration and last-seen markers, shared and
/// per-character vision, the GM's view-as and fog brush, and what goes with scenes, tables and
/// characters.
/// </summary>
[TestClass]
public class MapVisionTests : TestBase
{
    private const int Gm = 50, Alice = 101, Bob = 102;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private sealed record World(Guid TableId, int SceneId, int AlicePc, int BobPc, int Guard, int HiddenNpc);

    private ISceneDal SceneDal => Services!.GetRequiredService<ISceneDal>();
    private ITableDal TableDal => Services!.GetRequiredService<ITableDal>();
    private ISceneExplorationDal ExplorationDal => Services!.GetRequiredService<ISceneExplorationDal>();
    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();

    private void SignInAsGm() => SignIn(Gm, Roles.GameMaster);
    private void SignInAsPlayer(int id) => SignIn(id, Roles.Player);
    private static Task Denied(Func<Task> action) => Assert.ThrowsAsync<Csla.Security.SecurityException>(action);

    /// <summary>
    /// The GM's table with Alice's and Bob's characters, a guard (an NPC players see) and a hidden
    /// NPC, and a 20 × 10 scene (1.5 m squares) up at it, in daylight. Signed in as the GM.
    /// </summary>
    private async Task<World> SetupAsync()
    {
        InitServices(seedData: false);
        var portal = Portal<CharacterEdit>();
        async Task<int> NewCharacterAsync(int playerId, string name, bool npc = false, bool visible = true)
        {
            var c = portal.Create(playerId);
            c.Name = name;
            c.IsNpc = npc;
            c.VisibleToPlayers = visible;
            return (await c.SaveAsync()).Id;
        }
        var alice = await NewCharacterAsync(Alice, "Alia");
        var bob = await NewCharacterAsync(Bob, "Borin");
        var guard = await NewCharacterAsync(Gm, "Guard", npc: true);
        var hidden = await NewCharacterAsync(Gm, "Lurker", npc: true, visible: false);
        var table = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        foreach (var (id, playerId) in new[] { (alice, Alice), (bob, Bob), (guard, Gm), (hidden, Gm) })
            await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = id, PlayerId = playerId, JoinedAt = DateTime.UtcNow });

        SignInAsGm();
        var map = await Portal<MapEdit>().CreateAsync();
        map.Name = "Keep";
        map.WidthSquares = 20;
        map.HeightSquares = 10;
        map = await map.SaveAsync();
        var sceneId = (await Portal<SceneActivator>().ExecuteAsync(table.Id, SceneActivation.FromMap, map.Id)).SceneId!.Value;
        return new World(table.Id, sceneId, alice, bob, guard, hidden);
    }

    private async Task<Guid> PlaceAsync(World w, int characterId, double x, double y)
    {
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, characterId, x, y);
        return (await SceneDal.GetTokensAsync(w.SceneId)).Single(t => t.CharacterId == characterId).Id;
    }

    /// <summary>A wall down x = 6 splitting the map in two, with a closed door from y = 5 to 6. The door's id.</summary>
    private async Task<Guid> SplitWithDoorAsync(World w)
    {
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 6.0, 0, 6, 5 }, WallKind.Wall);
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 6.0, 5, 6, 6 }, WallKind.Door);
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 6.0, 6, 6, 10 }, WallKind.Wall);
        return (await SceneDal.GetSceneAsync(w.SceneId)).Document.Walls.Single(x => x.Door == MapDoorKind.Door).Id;
    }

    private async Task ChangeDocumentAsync(World w, Action<MapDocumentDto> change)
    {
        var scene = await SceneDal.GetSceneAsync(w.SceneId);
        change(scene.Document);
        await SceneDal.SaveSceneDocumentAsync(scene);
    }

    private async Task<SceneView> ViewAsync(int? player = null)
    {
        if (player is { } id)
            SignInAsPlayer(id);
        else
            SignInAsGm();
        var view = await Portal<SceneView>().FetchAsync(_tableId);
        SignInAsGm();
        return view;
    }

    private Guid _tableId;

    private static string[] Names(SceneView view) => view.Tokens!.Select(t => t.Name!).Order().ToArray();

    private async Task<World> SetupRoomsAsync()
    {
        var w = await SetupAsync();
        _tableId = w.TableId;
        return w;
    }

    // ----- Sight -----

    [TestMethod]
    public async Task SceneView_GuardBehindAWall_NotInThePlayersViewButInTheGms()
    {
        var w = await SetupRoomsAsync();
        await SplitWithDoorAsync(w);
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await PlaceAsync(w, w.Guard, 9.5, 5.5);

        var alice = await ViewAsync(Alice);
        var gm = await ViewAsync();

        CollectionAssert.AreEqual(new[] { "Alia" }, Names(alice));
        CollectionAssert.AreEqual(new[] { "Alia", "Guard" }, Names(gm));
        Assert.IsNotNull(alice.Fog);
        Assert.IsFalse(alice.Fog.Tint);
        Assert.IsTrue(alice.Fog.IsExplored(3, 5), "her side is explored");
        Assert.IsFalse(alice.Fog.IsExplored(9, 5), "the other side isn't");
        Assert.AreEqual(1, alice.Fog.Eyes.Count);
        Assert.IsTrue(gm.Fog!.Tint, "the GM gets the party's fog as a tint");
        Assert.AreEqual(0, gm.Fog.LastSeen.Count);
    }

    [TestMethod]
    public async Task SceneView_DoorOpened_RevealsTheGuard()
    {
        var w = await SetupRoomsAsync();
        var door = await SplitWithDoorAsync(w);
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await PlaceAsync(w, w.Guard, 9.5, 5.5);
        Assert.IsFalse(Names(await ViewAsync(Alice)).Contains("Guard"));

        await Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Open);

        var alice = await ViewAsync(Alice);
        CollectionAssert.AreEqual(new[] { "Alia", "Guard" }, Names(alice));
        Assert.IsTrue(alice.Fog!.IsExplored(9.5, 5.5), "seen through the door");
        Assert.IsFalse(alice.Fog.IsExplored(9.5, 1.5), "the corner beyond the door's view isn't");
    }

    [TestMethod]
    public async Task SceneView_Player_OnlySentTheDoorsTheyHaveSeen()
    {
        var w = await SetupRoomsAsync();
        await SplitWithDoorAsync(w);
        // A second door far off, out of sight behind the first wall
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 14.0, 0, 14, 10 }, WallKind.Door);
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);

        var alice = await ViewAsync(Alice);

        Assert.AreEqual(1, alice.Walls!.Count, "the door in her wall, not the one beyond it");
        Assert.AreEqual(6.0, alice.Walls[0].AX);
    }

    [TestMethod]
    public async Task SceneView_HiddenNpcInSight_NeverSentToPlayers()
    {
        var w = await SetupRoomsAsync();
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await PlaceAsync(w, w.HiddenNpc, 4.5, 5.5);
        await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = w.SceneId, Kind = SceneTokenKind.Object, Name = "Trap", Hidden = true, X = 3.5, Y = 5.5 });
        await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = w.SceneId, Kind = SceneTokenKind.Object, Name = "Crate", X = 3.5, Y = 4.5 });

        CollectionAssert.AreEqual(new[] { "Alia", "Crate" }, Names(await ViewAsync(Alice)));
        CollectionAssert.AreEqual(new[] { "Alia", "Crate", "Lurker", "Trap" }, Names(await ViewAsync()));
    }

    [TestMethod]
    public async Task SceneView_TablesAgent_KeepsTheGmLikeView()
    {
        var w = await SetupRoomsAsync();
        await SplitWithDoorAsync(w);
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await PlaceAsync(w, w.Guard, 9.5, 5.5);
        await PlaceAsync(w, w.HiddenNpc, 12.5, 5.5);

        SignInAsAgent(w.TableId);
        var view = await Portal<SceneView>().FetchAsync(w.TableId);

        CollectionAssert.AreEqual(new[] { "Alia", "Guard", "Lurker" }, Names(view));
        Assert.IsNull(view.Fog);
    }

    // ----- Shared and per-character -----

    [TestMethod]
    public async Task SceneView_SharedAndPerCharacter_PlayerSeesThePartysOrTheirOwn()
    {
        var w = await SetupRoomsAsync();
        await SplitWithDoorAsync(w);
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await PlaceAsync(w, w.BobPc, 12.5, 5.5);
        await PlaceAsync(w, w.Guard, 9.5, 2.5);

        var shared = await ViewAsync(Alice);
        Assert.AreEqual(SceneVisionMode.Shared, shared.VisionMode);
        CollectionAssert.AreEqual(new[] { "Alia", "Borin", "Guard" }, Names(shared));
        Assert.IsTrue(shared.Fog!.IsExplored(12.5, 5.5), "the party's exploration");
        Assert.AreEqual(2, shared.Fog.Eyes.Count);

        var updates = new List<MapUpdateMessage>();
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(w.TableId, updates.Add))
            await Portal<VisionModeSetter>().ExecuteAsync(w.TableId, SceneVisionMode.PerCharacter);
        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.VisionChanged));

        var own = await ViewAsync(Alice);
        Assert.AreEqual(SceneVisionMode.PerCharacter, own.VisionMode);
        CollectionAssert.AreEqual(new[] { "Alia" }, Names(own));
        Assert.IsFalse(own.Fog!.IsExplored(12.5, 5.5));
        CollectionAssert.AreEqual(new[] { "Borin", "Guard" }, Names(await ViewAsync(Bob)));

        // Nothing is lost switching back
        await Portal<VisionModeSetter>().ExecuteAsync(w.TableId, SceneVisionMode.Shared);
        CollectionAssert.AreEqual(new[] { "Alia", "Borin", "Guard" }, Names(await ViewAsync(Alice)));
    }

    [TestMethod]
    public async Task VisionModeSetter_Player_IsDenied()
    {
        var w = await SetupRoomsAsync();
        SignInAsPlayer(Alice);
        await Denied(() => Portal<VisionModeSetter>().ExecuteAsync(w.TableId, SceneVisionMode.PerCharacter));
        Assert.AreEqual(SceneVisionMode.Shared, (await SceneDal.GetSceneAsync(w.SceneId)).VisionMode);
    }

    // ----- Exploration -----

    [TestMethod]
    public async Task Exploration_PersistsAndUnions()
    {
        var w = await SetupRoomsAsync();
        var door = await SplitWithDoorAsync(w);
        var alice = await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await ViewAsync(Alice);

        // Through the door, which shuts behind her
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Open);
        await Portal<TokenMover>().ExecuteAsync(w.TableId, alice, 9.5, 5.5);
        await ViewAsync(Alice);
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Closed);
        var view = await ViewAsync(Alice);

        Assert.IsTrue(view.Fog!.IsExplored(2.5, 2.5), "the first room stays explored");
        Assert.IsTrue(view.Fog.IsExplored(15.5, 2.5), "the second room too");
        var row = (await ExplorationDal.GetExplorationAsync(w.SceneId)).Single(r => r.CharacterId == w.AlicePc);
        Assert.AreEqual((40, 20, 0.5), (row.Columns, row.Rows, row.CellSize), "a quarter square a bit");
        Assert.AreEqual(100, row.Mask.Length);
        var mask = FogMask.FromStored(row, FogMask.For(20, 10))!;
        Assert.AreEqual(40 * 20, mask.Count, "she has seen the whole map by now");
    }

    [TestMethod]
    public async Task Exploration_DashPastADoor_ExploresWhatWasSeenOnTheWay()
    {
        var w = await SetupRoomsAsync();
        var door = await SplitWithDoorAsync(w);
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Open);
        var alice = await PlaceAsync(w, w.AlicePc, 2.5, 9.5);
        Assert.IsFalse((await ViewAsync(Alice)).Fog!.IsExplored(15, 5.5), "the door's line misses it from here");

        // Past the open door in one move: from the middle of the way she saw straight through it
        SignInAsPlayer(Alice);
        await Portal<TokenMover>().ExecuteAsync(w.TableId, alice, 2.5, 0.5);
        var view = await ViewAsync(Alice);

        Assert.IsTrue(view.Fog!.IsExplored(15, 5.5));
        Assert.IsFalse(view.Fog.IsExplored(7, 9.5), "only what was in sight on the way: not right behind the wall");
    }

    // ----- Last seen -----

    [TestMethod]
    public async Task LastSeen_TokenMovesOutOfSight_MarkerUntilSeenAgain()
    {
        var w = await SetupRoomsAsync();
        var door = await SplitWithDoorAsync(w);
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        var guard = await PlaceAsync(w, w.Guard, 9.5, 5.5);
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Open);
        Assert.IsTrue(Names(await ViewAsync(Alice)).Contains("Guard"));

        // The guard steps out of the door's line
        await Portal<TokenMover>().ExecuteAsync(w.TableId, guard, 9.5, 1.5);
        var view = await ViewAsync(Alice);

        CollectionAssert.AreEqual(new[] { "Alia" }, Names(view), "its real position isn't sent");
        var marker = view.Fog!.LastSeen.Single();
        Assert.AreEqual((guard, "Guard", 9.5, 5.5), (marker.TokenId, marker.Name, marker.X, marker.Y));
        // Still there while she watches the empty spot
        Assert.AreEqual(1, (await ViewAsync(Alice)).Fog!.LastSeen.Count);
        Assert.AreEqual(0, (await ViewAsync()).Fog!.LastSeen.Count, "the GM sees the guard itself");

        await Portal<TokenMover>().ExecuteAsync(w.TableId, guard, 9.5, 5.5);
        view = await ViewAsync(Alice);
        Assert.IsTrue(Names(view).Contains("Guard"));
        Assert.AreEqual(0, view.Fog!.LastSeen.Count);
    }

    [TestMethod]
    public async Task LastSeen_SpotSeenAgainEmpty_MarkerGoes()
    {
        var w = await SetupRoomsAsync();
        var door = await SplitWithDoorAsync(w);
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        var guard = await PlaceAsync(w, w.Guard, 9.5, 5.5);
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Open);
        await ViewAsync(Alice);

        // The door shuts: she last saw the guard by the door
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Closed);
        Assert.AreEqual(1, (await ViewAsync(Alice)).Fog!.LastSeen.Count);
        // It sneaks off; she opens the door again and the spot is empty
        await Portal<TokenMover>().ExecuteAsync(w.TableId, guard, 9.5, 1.5);
        Assert.AreEqual(1, (await ViewAsync(Alice)).Fog!.LastSeen.Count, "she hasn't looked yet");
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Open);

        var view = await ViewAsync(Alice);
        Assert.AreEqual(0, view.Fog!.LastSeen.Count);
        CollectionAssert.AreEqual(new[] { "Alia" }, Names(view));
    }

    [TestMethod]
    public async Task LastSeen_Shared_MostRecentMarkerWins()
    {
        var w = await SetupRoomsAsync();
        var door = await SplitWithDoorAsync(w);
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await PlaceAsync(w, w.BobPc, 2.5, 4.5);
        var guard = await PlaceAsync(w, w.Guard, 9.5, 5.5);
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Open);
        await ViewAsync(Alice);
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Closed);
        await ViewAsync(Alice);

        // Later, Bob alone sees it somewhere else (Alice is moved away first)
        var table = await TableDal.GetTableAsync(w.TableId);
        table.CurrentRound = 5;
        await TableDal.SaveTableAsync(table);
        await Portal<TokenMover>().ExecuteAsync(w.TableId, (await SceneDal.GetTokensAsync(w.SceneId)).Single(t => t.CharacterId == w.AlicePc).Id, 0.5, 0.5);
        await Portal<TokenMover>().ExecuteAsync(w.TableId, guard, 9.5, 7.5);
        await Portal<TokenMover>().ExecuteAsync(w.TableId, (await SceneDal.GetTokensAsync(w.SceneId)).Single(t => t.CharacterId == w.BobPc).Id, 7.5, 7.5);
        await ViewAsync(Bob);
        await Portal<TokenMover>().ExecuteAsync(w.TableId, (await SceneDal.GetTokensAsync(w.SceneId)).Single(t => t.CharacterId == w.BobPc).Id, 2.5, 4.5);

        var marker = (await ViewAsync(Alice)).Fog!.LastSeen.Single();
        Assert.AreEqual((9.5, 7.5, 15L), (marker.X, marker.Y, marker.GameTime), "Bob's, five rounds later");
        Assert.AreEqual("5 rounds ago", SceneFogs.Ago(15));
    }

    // ----- Light -----

    [TestMethod]
    public async Task Darkness_GuardSeenOnlyNearbyOrInLight()
    {
        var w = await SetupRoomsAsync();
        await ChangeDocumentAsync(w, d => d.AmbientLight = 0);
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        var guard = await PlaceAsync(w, w.Guard, 9.5, 5.5);

        var dark = await ViewAsync(Alice);
        CollectionAssert.AreEqual(new[] { "Alia" }, Names(dark), "in the dark, 10 m off");
        Assert.IsFalse(dark.Fog!.AllLit);
        Assert.IsTrue(dark.Fog.IsExplored(3, 5.5), "she sees about her");
        Assert.IsFalse(dark.Fog.IsExplored(6, 5.5));

        await Portal<TokenMover>().ExecuteAsync(w.TableId, guard, 3.5, 5.5);
        Assert.IsTrue(Names(await ViewAsync(Alice)).Contains("Guard"), "right next to her");

        await Portal<TokenMover>().ExecuteAsync(w.TableId, guard, 9.5, 5.5);
        await ChangeDocumentAsync(w, d => d.Lights.Add(new MapLightDto
        {
            Id = Guid.NewGuid(), Position = new MapPointDto { X = 9.5, Y = 5.5 }, BrightRadius = 1, DimRadius = 2
        }));
        var lit = await ViewAsync(Alice);
        Assert.IsTrue(Names(lit).Contains("Guard"), "a lantern by it");
        Assert.IsTrue(lit.Fog!.IsLitNow(9.5, 5.5), "lit and in her sight");
        Assert.IsFalse(lit.Fog.IsLitNow(3, 5.5), "dark where she stands (seen in the dark only nearby)");
        Assert.AreEqual(1, lit.Lights!.Count, "its glow");
        Assert.IsTrue(lit.Fog.IsExplored(9.5, 5.5));
        Assert.IsFalse(lit.Fog.IsExplored(13.5, 5.5), "dark beyond its reach");
    }

    [TestMethod]
    public async Task Lights_BehindAWall_NotSentToThePlayer()
    {
        var w = await SetupRoomsAsync();
        await SplitWithDoorAsync(w);
        await ChangeDocumentAsync(w, d =>
        {
            d.AmbientLight = 0;
            d.Lights.Add(new MapLightDto { Id = Guid.NewGuid(), Position = new MapPointDto { X = 15, Y = 5 }, BrightRadius = 2, DimRadius = 4 });
        });
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);

        var alice = await ViewAsync(Alice);
        var gm = await ViewAsync();

        Assert.AreEqual(0, alice.Lights!.Count);
        Assert.IsFalse(alice.Fog!.IsLitNow(15, 5), "nothing of the lit room behind the wall is sent");
        Assert.IsNotNull(alice.Fog.LitNow);
        Assert.AreEqual(0, FogMask.FromStored(new SceneExplorationDto
        {
            Columns = alice.Fog.Columns, Rows = alice.Fog.Rows, CellSize = alice.Fog.CellSize, Mask = Convert.FromBase64String(alice.Fog.LitNow)
        }, FogMask.For(20, 10))!.Count);
        Assert.AreEqual(1, gm.Lights!.Count);
    }

    // Whether a glow is drawn at (x, y) squares, by the polygons it is cut to
    private static bool GlowsAt(SceneLightGlow glow, double x, double y) =>
        glow.Lit!.Any(p => MapGeometry.InPolygon(p.Chunk(2).Select(c => new MapPoint(c[0], c[1])).ToList(), new MapPoint(x, y)));

    [TestMethod]
    public async Task Lights_NextToAWall_GlowStopsAtIt()
    {
        // Rocky 2026-12-24: a light by a wall, in daylight; its glow was drawn as a whole circle, through the wall
        var w = await SetupRoomsAsync();
        var door = await SplitWithDoorAsync(w);
        await ChangeDocumentAsync(w, d =>
            d.Lights.Add(new MapLightDto { Id = Guid.NewGuid(), Position = new MapPointDto { X = 7, Y = 5.5 }, BrightRadius = 2, DimRadius = 4 }));

        var closed = (await ViewAsync()).Lights!.Single();
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Open);
        var open = (await ViewAsync()).Lights!.Single();

        Assert.IsTrue(GlowsAt(closed, 9, 5.5), "its own side");
        Assert.IsFalse(GlowsAt(closed, 5, 5.5), "through the closed door");
        Assert.IsFalse(GlowsAt(closed, 5.5, 3), "through the wall");
        Assert.IsTrue(GlowsAt(open, 5, 5.5), "through the open door");
        Assert.IsFalse(GlowsAt(open, 5.5, 3), "through the wall beside it");
    }

    [TestMethod]
    public async Task Lights_NothingInTheWayOrIgnoringWalls_GlowIsWhole()
    {
        var w = await SetupRoomsAsync();
        await SplitWithDoorAsync(w);
        await ChangeDocumentAsync(w, d =>
        {
            d.Lights.Add(new MapLightDto { Id = Guid.NewGuid(), Position = new MapPointDto { X = 14, Y = 5 }, BrightRadius = 2, DimRadius = 4 });
            d.Lights.Add(new MapLightDto { Id = Guid.NewGuid(), Position = new MapPointDto { X = 14, Y = 5 }, BrightRadius = 2, DimRadius = 4, Angle = 90, Rotation = 30 });
            d.Lights.Add(new MapLightDto { Id = Guid.NewGuid(), Position = new MapPointDto { X = 7, Y = 5 }, BrightRadius = 2, DimRadius = 4, BlockedByWalls = false });
        });

        var gm = await ViewAsync();

        Assert.AreEqual(3, gm.Lights!.Count);
        Assert.IsTrue(gm.Lights.All(l => l.Lit == null));
    }

    [TestMethod]
    public async Task Lights_CutByAWall_ThePlayerIsSentOnlyThePartInSight()
    {
        var w = await SetupRoomsAsync();
        var door = await SplitWithDoorAsync(w);
        await ChangeDocumentAsync(w, d =>
            d.Lights.Add(new MapLightDto { Id = Guid.NewGuid(), Position = new MapPointDto { X = 8, Y = 5.5 }, BrightRadius = 2, DimRadius = 5 }));
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Open);

        var view = await ViewAsync(Alice);
        var alice = view.Lights!.Single();
        var gm = (await ViewAsync()).Lights!.Single();

        Assert.IsTrue(GlowsAt(alice, 8, 5.5), "the light, through the door");
        Assert.IsTrue(GlowsAt(alice, 5, 5.5), "what comes through the door");
        Assert.IsTrue(GlowsAt(gm, 8, 3), "lit, on the other side");
        Assert.IsFalse(GlowsAt(alice, 8, 3), "the lit room round the corner isn't hers to know");
        // Everything she is sent is lit and in her sight
        var eye = view.Fog!.Eyes.Single();
        var sight = eye.Polygon.Chunk(2).Select(c => new MapPoint(c[0], c[1])).ToList();
        foreach (var (x, y) in alice.Lit!.SelectMany(p => p.Chunk(2)).Select(c => (c[0], c[1])))
        {
            Assert.IsLessThanOrEqualTo(5.01, Math.Sqrt((x - 8) * (x - 8) + (y - 5.5) * (y - 5.5)));
            // A hair nearer her (rounding)
            Assert.IsTrue(MapGeometry.InPolygon(sight, new MapPoint(x + (eye.X - x) * 0.001, y + (eye.Y - y) * 0.001)), $"({x}, {y}) in sight");
        }
    }

    [TestMethod]
    public async Task Lights_SmallPillarNearTheEdgeOfALargeLight_StillCutsItsGlow()
    {
        var w = await SetupRoomsAsync();
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 19.0, 4.9, 19, 5.1 }, WallKind.Wall);
        await ChangeDocumentAsync(w, d =>
            d.Lights.Add(new MapLightDto { Id = Guid.NewGuid(), Position = new MapPointDto { X = 1, Y = 5 }, BrightRadius = 10, DimRadius = 20 }));

        var glow = (await ViewAsync()).Lights!.Single();

        Assert.IsTrue(GlowsAt(glow, 18, 5));
        Assert.IsFalse(GlowsAt(glow, 20, 5), "its shadow");
    }

    [TestMethod]
    public async Task Lights_WholeMapShown_GlowStopsAtTheWall()
    {
        var w = await SetupRoomsAsync();
        await SplitWithDoorAsync(w);
        await ChangeDocumentAsync(w, d =>
            d.Lights.Add(new MapLightDto { Id = Guid.NewGuid(), Position = new MapPointDto { X = 7, Y = 5.5 }, BrightRadius = 2, DimRadius = 4 }));
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await SceneDal.SetPlayersSeeAllAsync(w.SceneId, true);

        var alice = (await ViewAsync(Alice)).Lights!.Single();

        Assert.IsTrue(GlowsAt(alice, 9, 3));
        Assert.IsFalse(GlowsAt(alice, 5, 5.5));
    }

    [TestMethod]
    public async Task Lights_BakedLighting_LightForVisionButAreNotDrawn()
    {
        var w = await SetupRoomsAsync();
        await ChangeDocumentAsync(w, d =>
        {
            d.AmbientLight = 0;
            d.BakedLighting = true;
            d.Lights.Add(new MapLightDto { Id = Guid.NewGuid(), Position = new MapPointDto { X = 9.5, Y = 5.5 }, BrightRadius = 1, DimRadius = 2 });
        });
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await PlaceAsync(w, w.Guard, 9.5, 5.5);

        var alice = await ViewAsync(Alice);

        Assert.IsTrue(Names(alice).Contains("Guard"));
        Assert.AreEqual(0, alice.Lights!.Count);
        Assert.AreEqual(0, (await ViewAsync()).Lights!.Count);
    }

    // ----- View as -----

    [TestMethod]
    public async Task ViewAs_GmSeesWhatThatCharacterSees_PlayersMayNot()
    {
        var w = await SetupRoomsAsync();
        await SplitWithDoorAsync(w);
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await PlaceAsync(w, w.BobPc, 12.5, 5.5);
        await PlaceAsync(w, w.Guard, 9.5, 2.5);
        await PlaceAsync(w, w.HiddenNpc, 13.5, 5.5);

        var asAlice = await Portal<SceneView>().FetchAsync(w.TableId, w.AlicePc);
        var asParty = await Portal<SceneView>().FetchAsync(w.TableId, SceneView.ViewAsParty);

        Assert.AreEqual(w.AlicePc, asAlice.ViewingAs);
        Assert.IsTrue(asAlice.IsGameMaster);
        CollectionAssert.AreEqual(new[] { "Alia" }, Names(asAlice), "her own sight, even with shared vision");
        Assert.IsFalse(asAlice.Fog!.Tint);
        CollectionAssert.AreEqual(new[] { "Alia", "Borin", "Guard" }, Names(asParty), "never the hidden NPC");
        CollectionAssert.AreEquivalent(new[] { "Alia", "Borin" }, (await ViewAsync()).Party!.Select(p => p.Name).ToArray());

        SignInAsPlayer(Alice);
        await Denied(() => Portal<SceneView>().FetchAsync(w.TableId, w.BobPc));
    }

    // ----- Fog brush -----

    [TestMethod]
    public async Task FogEditor_RevealHideAndReset()
    {
        var w = await SetupRoomsAsync();
        await SplitWithDoorAsync(w);
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await PlaceAsync(w, w.BobPc, 3.5, 5.5);
        await ViewAsync(Alice);

        await Portal<FogEditor>().ExecuteAsync(w.TableId, w.AlicePc, FogEditKind.Reveal, new[] { 14.0, 2, 16, 2 }, 1.0);
        await Portal<VisionModeSetter>().ExecuteAsync(w.TableId, SceneVisionMode.PerCharacter);
        Assert.IsTrue((await ViewAsync(Alice)).Fog!.IsExplored(15, 2), "revealed for her");
        Assert.IsFalse((await ViewAsync(Bob)).Fog!.IsExplored(15, 2), "not for Bob");

        await Portal<FogEditor>().ExecuteAsync(w.TableId, FogEditor.Party, FogEditKind.Reveal, new[] { 15.0, 8 }, 1.0);
        Assert.IsTrue((await ViewAsync(Bob)).Fog!.IsExplored(15, 8), "the party's");

        await Portal<FogEditor>().ExecuteAsync(w.TableId, FogEditor.Party, FogEditKind.Hide, new[] { 15.0, 2, 3, 5 }, 1.0);
        var alice = await ViewAsync(Alice);
        Assert.IsFalse(alice.Fog!.IsExplored(15, 2), "hidden again");
        Assert.IsTrue(alice.Fog.IsExplored(3, 5), "what she sees now comes back");

        await Portal<FogEditor>().ExecuteAsync(w.TableId, w.AlicePc);
        alice = await ViewAsync(Alice);
        Assert.IsFalse(alice.Fog!.IsExplored(15, 8), "forgotten");
        Assert.IsTrue(alice.Fog.IsExplored(3, 5));
        Assert.IsTrue((await ViewAsync(Bob)).Fog!.IsExplored(15, 8), "Bob's is his");
    }

    [TestMethod]
    public async Task FogEditor_UnknownKind_IsRefused()
    {
        var w = await SetupRoomsAsync();
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await Assert.ThrowsAsync<DataPortalException>(() =>
            Portal<FogEditor>().ExecuteAsync(w.TableId, FogEditor.Party, (FogEditKind)42, new[] { 1.0, 1 }, 1.0));
    }

    // ----- What a player may learn through the attack facts -----

    private MapQueries Queries => Services!.GetRequiredService<MapQueries>();

    [TestMethod]
    public async Task MapQueries_TargetHerCharacterDoesntSee_OnlyCantSee()
    {
        var w = await SetupRoomsAsync();
        await SplitWithDoorAsync(w);
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await PlaceAsync(w, w.Guard, 9.5, 5.5);

        SignInAsPlayer(Alice);
        var facts = await Queries.GetFactsAsync(w.TableId, w.AlicePc, w.Guard);
        SignInAsGm();
        var gmFacts = await Queries.GetFactsAsync(w.TableId, w.AlicePc, w.Guard);

        Assert.IsTrue(facts.Known);
        Assert.IsFalse(facts.CanSee);
        Assert.AreEqual((0.0, 0, Combat.CoverType.None), (facts.Meters, facts.RangeValue, facts.SuggestedCover), "no distance, no cover");
        Assert.AreEqual("can't see it", facts.Describe());
        // Stage 16: the refusal offers firing blind at a spot instead
        Assert.AreEqual("You can't see Guard: fire blind at a spot instead (where you last saw it, or a point on the map).",
            MapTargeting.Refusal(TargetingActionType.RangedAttack, facts, "Guard"));
        StringAssert.StartsWith(MapTargeting.Refusal(TargetingActionType.MeleeAttack, facts, "Guard"), "You can't see Guard:");
        Assert.IsTrue(gmFacts.CanSee, "the GM's facts are the map's");
        Assert.IsTrue(gmFacts.Meters > 0);
    }

    [TestMethod]
    public async Task MapQueries_SharedAndPerCharacter_PartysSightOrHerOwn()
    {
        var w = await SetupRoomsAsync();
        await SplitWithDoorAsync(w);
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await PlaceAsync(w, w.BobPc, 12.5, 5.5);
        await PlaceAsync(w, w.Guard, 9.5, 2.5);

        SignInAsPlayer(Alice);
        var shared = await Queries.GetFactsAsync(w.TableId, w.AlicePc, w.Guard);
        Assert.IsTrue(shared.CanSee, "Bob sees it: the party does");
        Assert.IsFalse(shared.HasLineOfSight, "but not from her: the map's own refusal");
        StringAssert.Contains(MapTargeting.Refusal(TargetingActionType.RangedAttack, shared, "Guard"), "no line of sight");

        SignInAsGm();
        await Portal<VisionModeSetter>().ExecuteAsync(w.TableId, SceneVisionMode.PerCharacter);
        SignInAsPlayer(Alice);
        Assert.IsFalse((await Queries.GetFactsAsync(w.TableId, w.AlicePc, w.Guard)).CanSee);
        SignInAsPlayer(Bob);
        var bobs = await Queries.GetFactsAsync(w.TableId, w.BobPc, w.Guard);
        Assert.IsTrue(bobs.CanSee && bobs.HasLineOfSight && bobs.Meters > 0);
    }

    [TestMethod]
    public async Task FogEditor_Player_IsDenied()
    {
        var w = await SetupRoomsAsync();
        SignInAsPlayer(Alice);
        await Denied(() => Portal<FogEditor>().ExecuteAsync(w.TableId, FogEditor.Party, FogEditKind.Reveal, new[] { 1.0, 1 }, 1.0));
        await Denied(() => Portal<FogEditor>().ExecuteAsync(w.TableId, w.AlicePc));
    }

    // ----- What goes with what -----

    [TestMethod]
    public async Task Exploration_GoesWithItsSceneTableAndCharacter()
    {
        var w = await SetupRoomsAsync();
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await PlaceAsync(w, w.BobPc, 3.5, 5.5);
        await ViewAsync(Alice);
        Assert.AreEqual(2, (await ExplorationDal.GetExplorationAsync(w.SceneId)).Count);

        await TableDal.RemoveCharacterFromTableAsync(w.TableId, w.BobPc);
        CollectionAssert.AreEqual(new[] { w.AlicePc }, (await ExplorationDal.GetExplorationAsync(w.SceneId)).Select(r => r.CharacterId).ToArray());

        await Services!.GetRequiredService<ICharacterDal>().DeleteCharacterAsync(w.AlicePc);
        Assert.AreEqual(0, (await ExplorationDal.GetExplorationAsync(w.SceneId)).Count);
    }

    [TestMethod]
    public async Task SceneVisionCache_SceneOrTableDeleted_Forgotten()
    {
        var w = await SetupRoomsAsync();
        var cache = Services!.GetRequiredService<SceneVisionCache>();
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await ViewAsync(Alice);
        Assert.IsTrue(cache.Holds(w.SceneId));

        await Portal<SceneDeleter>().ExecuteAsync(w.TableId, w.SceneId);
        Assert.IsFalse(cache.Holds(w.SceneId));

        var map = (await Services!.GetRequiredService<IMapDal>().GetMapsByOwnerAsync(Gm)).Single();
        var second = (await Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.FromMap, map.Id)).SceneId!.Value;
        await ViewAsync();
        Assert.IsTrue(cache.Holds(second));
        await Portal<TableEdit>().DeleteAsync(w.TableId);
        Assert.IsFalse(cache.Holds(second));
    }

    [TestMethod]
    public void Overlap_EdgesCrossWithNoCornerInside_Overlaps()
    {
        MapPoint[] across = [new(0, 1), new(3, 1), new(3, 2), new(0, 2)];
        MapPoint[] down = [new(1, 0), new(2, 0), new(2, 3), new(1, 3)];
        MapPoint[] apart = [new(5, 5), new(6, 5), new(6, 6), new(5, 6)];

        Assert.IsTrue(SceneFogs.Overlap(across, down));
        Assert.IsFalse(SceneFogs.Overlap(across, apart));
    }

    [TestMethod]
    public async Task Exploration_GoesWithTheSceneAndTheTable()
    {
        var w = await SetupRoomsAsync();
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await ViewAsync(Alice);
        await Portal<SceneDeleter>().ExecuteAsync(w.TableId, w.SceneId);
        Assert.AreEqual(0, (await ExplorationDal.GetExplorationAsync(w.SceneId)).Count);

        var map = (await Services!.GetRequiredService<IMapDal>().GetMapsByOwnerAsync(Gm)).Single();
        var second = (await Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.FromMap, map.Id)).SceneId!.Value;
        await PlaceAsync(w with { SceneId = second }, w.AlicePc, 2.5, 5.5);
        await ViewAsync(Alice);
        Assert.AreEqual(1, (await ExplorationDal.GetExplorationAsync(second)).Count);
        await TableDal.DeleteTableAsync(w.TableId);
        Assert.AreEqual(0, (await ExplorationDal.GetExplorationAsync(second)).Count);
    }

    // ----- The pieces -----

    [TestMethod]
    public void FogMask_LargeMap_CellsGrowToStayBounded()
    {
        Assert.AreEqual((40, 20, 0.5), Shape(FogMask.For(20, 10)));
        var huge = FogMask.For(2000, 2000);
        Assert.IsTrue(huge.Columns * huge.Rows <= FogMask.MaxCells);
        Assert.AreEqual(2.0, huge.CellSize);

        static (int, int, double) Shape(FogMask m) => (m.Columns, m.Rows, m.CellSize);
    }

    [TestMethod]
    public void FogMask_FillPolygon_SetsTheCellsWhoseMiddleIsInside()
    {
        var mask = FogMask.For(4, 4);

        mask.FillPolygon([new(1, 1), new(3, 1), new(3, 3), new(1, 3)]);

        Assert.AreEqual(16, mask.Count, "4 squares, 4 cells each");
        Assert.IsTrue(mask.AtSquares(1.1, 1.1));
        Assert.IsFalse(mask.AtSquares(0.9, 1.1));
        Assert.IsFalse(mask.AtSquares(3.1, 2));
    }

    [TestMethod]
    public void UpdateLastSeen_TokenGoneOrHidden_RecordDropped()
    {
        var token = Guid.NewGuid();
        var records = new List<SceneLastSeenDto> { new() { TokenId = token, X = 1, Y = 1, Visible = false, SpotHidden = true } };

        var changed = MapVision.UpdateLastSeen(records, new Dictionary<Guid, (double, double)>(), new HashSet<Guid>(), FogMask.For(4, 4), 9);

        Assert.IsTrue(changed);
        Assert.AreEqual(0, records.Count);
    }

    [TestMethod]
    public void Sees_DarknessRule_IgnoreLightSeesEverythingInSight()
    {
        var light = new MapLightField(0, [], []);
        var target = new MapFootprint(new MapPoint(20, 0));

        Assert.IsFalse(MapVision.Sees(new MapPoint(0, 0), target, [], light, DarknessRule.SeeOnlyNearby));
        Assert.IsTrue(MapVision.Sees(new MapPoint(0, 0), target, [], light, DarknessRule.IgnoreLight));
        Assert.IsTrue(MapVision.Sees(new MapPoint(0, 0), new MapFootprint(new MapPoint(1.9, 0)), [], light), "its edge is within 1.5 m");
    }

    [TestMethod]
    public void LightField_ConeLight_LightsOnlyItsCone()
    {
        // Pointing down the map (the document's 180: clockwise from up)
        var light = MapLightField.ToGeometry(new MapLightDto { Position = new MapPointDto { X = 5, Y = 5 }, BrightRadius = 2, DimRadius = 4, Angle = 90, Rotation = 180 }, 1);
        var field = new MapLightField(0, [light], []);

        Assert.AreEqual(LightLevel.Bright, field.LevelAt(new MapPoint(5, 6)));
        Assert.AreEqual(LightLevel.Dim, field.LevelAt(new MapPoint(5, 8)));
        Assert.AreEqual(LightLevel.Dark, field.LevelAt(new MapPoint(5, 4)), "behind it");
        Assert.AreEqual(LightLevel.Dark, field.LevelAt(new MapPoint(7, 5)), "beside it");
    }
}
