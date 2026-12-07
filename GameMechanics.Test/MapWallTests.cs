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
/// Battle map stage 4 (design/BATTLE_MAP.md "Built (stage 4b)"): the wall editor on library maps
/// and scenes, moves stopped at walls and closed doors, doors opened and closed, and what a
/// player's view holds of the walls.
/// </summary>
[TestClass]
public class MapWallTests : TestBase
{
    private const int Gm = 50, OtherGm = 51, Alice = 101, Bob = 102, Stranger = 103;
    private const double Standoff = MapGeometry.WallStandoff / 1.5; // in squares, at 1.5 m a square

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private sealed record World(Guid TableId, int MapId, int AlicePc, int BobPc);

    private ISceneDal SceneDal => Services!.GetRequiredService<ISceneDal>();
    private ITableDal TableDal => Services!.GetRequiredService<ITableDal>();
    private IMapDal MapDal => Services!.GetRequiredService<IMapDal>();
    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();

    private void SignInAsGm(int id = Gm) => SignIn(id, Roles.GameMaster);
    private void SignInAsPlayer(int id) => SignIn(id, Roles.Player);
    private static Task Denied(Func<Task> action) => Assert.ThrowsAsync<Csla.Security.SecurityException>(action);
    private static async Task<string> RefusedAsync(Func<Task> action) =>
        (await Assert.ThrowsAsync<DataPortalException>(action)).BusinessExceptionMessage;

    /// <summary>The GM's table with Alice's and Bob's characters and the GM's 20 × 10 library map (1.5 m squares). Signed in as the GM.</summary>
    private async Task<World> SetupAsync()
    {
        InitServices(seedData: false);
        var portal = Portal<CharacterEdit>();
        async Task<int> NewCharacterAsync(int playerId, string name)
        {
            var c = portal.Create(playerId);
            c.Name = name;
            return (await c.SaveAsync()).Id;
        }
        var alice = await NewCharacterAsync(Alice, "Alia");
        var bob = await NewCharacterAsync(Bob, "Borin");
        var table = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        foreach (var (id, playerId) in new[] { (alice, Alice), (bob, Bob) })
            await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = id, PlayerId = playerId, JoinedAt = DateTime.UtcNow });

        SignInAsGm();
        var map = await Portal<MapEdit>().CreateAsync();
        map.Name = "Crossroads";
        map.WidthSquares = 20;
        map.HeightSquares = 10;
        map = await map.SaveAsync();
        return new World(table.Id, map.Id, alice, bob);
    }

    private async Task<int> ActivateAsync(World w) =>
        (await Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.FromMap, w.MapId)).SceneId!.Value;

    /// <summary>Draws one wall piece of <paramref name="kind"/> on the scene (as the GM) and returns its id.</summary>
    private async Task<Guid> DrawAsync(World w, int sceneId, WallKind kind, double ax, double ay, double bx, double by)
    {
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, sceneId, new[] { ax, ay, bx, by }, kind);
        return (await SceneDal.GetSceneAsync(sceneId)).Document.Walls.Last().Id;
    }

    private async Task<MapWallDto> SceneWallAsync(int sceneId, Guid wallId) =>
        (await SceneDal.GetSceneAsync(sceneId)).Document.Walls.Single(x => x.Id == wallId);

    /// <summary>Alice's token at (<paramref name="x"/>, <paramref name="y"/>) on the active scene.</summary>
    private async Task<Guid> PlaceAliceAsync(World w, int sceneId, double x, double y)
    {
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.AlicePc, x, y);
        return (await SceneDal.GetTokensAsync(sceneId)).Single(t => t.CharacterId == w.AlicePc).Id;
    }

    private async Task<List<MapUpdateMessage>> CollectUpdatesAsync(Guid tableId, Func<Task> action)
    {
        var received = new List<MapUpdateMessage>();
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(tableId, received.Add))
            await action();
        return received;
    }

    // ----- MapWallChanges -----

    [TestMethod]
    [DataRow(WallKind.Wall)]
    [DataRow(WallKind.Object)]
    [DataRow(WallKind.Door)]
    [DataRow(WallKind.SecretDoor)]
    [DataRow(WallKind.Window)]
    public void ApplyKind_EachKind_KindOfGivesItBack(WallKind kind)
    {
        var wall = new MapWallDto { Cover = MapWallCover.Half, IsObject = true };

        MapWallChanges.ApplyKind(wall, kind);

        Assert.AreEqual(kind, MapWallChanges.KindOf(wall));
        Assert.AreEqual(MapWallRestriction.Normal, wall.Move);
        Assert.AreEqual(kind == WallKind.Window ? MapWallRestriction.None : MapWallRestriction.Normal, wall.Sight);
        Assert.AreEqual(kind == WallKind.Object ? MapWallCover.Half : MapWallCover.None, wall.Cover);
    }

    [TestMethod]
    public void ApplyKind_SecretDoorRevealed_KeepsItsState()
    {
        var wall = new MapWallDto();
        MapWallChanges.ApplyKind(wall, WallKind.SecretDoor);
        wall.DoorState = MapDoorState.Locked;

        MapWallChanges.ApplyKind(wall, WallKind.Door);
        Assert.AreEqual(MapDoorState.Locked, wall.DoorState);
        MapWallChanges.ApplyKind(wall, WallKind.Wall);
        Assert.AreEqual(MapDoorState.Closed, wall.DoorState);
    }

    [TestMethod]
    public void MapWallMapping_ToGeometry_MetersAndSettings()
    {
        var doc = new MapDocumentDto { Grid = new MapGridDto { MetersPerSquare = 2 } };
        var id = Guid.NewGuid();
        doc.Walls.Add(new MapWallDto
        {
            Id = id, A = new MapPointDto { X = 1, Y = 2 }, B = new MapPointDto { X = 3, Y = 2 },
            Sight = MapWallRestriction.Limited, Light = MapWallRestriction.None, Direction = MapWallDirection.Left,
            Door = MapDoorKind.Secret, DoorState = MapDoorState.Locked, IsObject = true, Cover = MapWallCover.ThreeQuarters
        });

        var wall = MapWallMapping.ToGeometry(doc).Single();

        Assert.AreEqual((2.0, 4.0, 6.0, 4.0), (wall.A.X, wall.A.Y, wall.B.X, wall.B.Y));
        Assert.AreEqual(id.ToString(), wall.Id);
        Assert.AreEqual((WallRestriction.Normal, WallRestriction.Limited, WallRestriction.None), (wall.Move, wall.Sight, wall.Light));
        Assert.AreEqual((WallDirection.Left, DoorKind.Secret, DoorState.Locked), (wall.Direction, wall.Door, wall.DoorState));
        Assert.AreEqual(Combat.CoverType.ThreeQuarters, wall.Cover);
    }

    // ----- MapWallEditor (library maps) -----

    [TestMethod]
    public async Task MapWallEditor_OwnerDrawsALine_WallsOnTheWallsLayerNotImported()
    {
        var w = await SetupAsync();

        var result = await Portal<MapWallEditor>().ExecuteAsync(w.MapId, new[] { 5.0, 0.0, 5.0, 5.0, 8.0, 5.0, 8.0, 5.0 }, WallKind.Wall);

        Assert.AreEqual(2, result.Changed, "the zero-length last piece is skipped");
        var doc = (await MapDal.GetMapAsync(w.MapId)).Document;
        var layer = doc.Layers.Single(l => l.Kind == MapLayerKind.Walls);
        Assert.IsFalse(layer.VisibleToPlayers);
        Assert.HasCount(2, doc.Walls);
        Assert.IsTrue(doc.Walls.All(x => !x.Imported && x.LayerId == layer.Id && MapWallChanges.KindOf(x) == WallKind.Wall));
        Assert.AreEqual((5.0, 5.0, 8.0, 5.0), (doc.Walls[1].A.X, doc.Walls[1].A.Y, doc.Walls[1].B.X, doc.Walls[1].B.Y));
        var view = await Portal<LibraryMapView>().FetchAsync(w.MapId);
        Assert.HasCount(2, view.Walls!);
        Assert.AreEqual((20, 10), (view.WidthSquares, view.HeightSquares));
    }

    [TestMethod]
    public async Task MapWallEditor_PointsOffTheMapOrOnePoint_KeptOnItOrRefused()
    {
        var w = await SetupAsync();

        await Portal<MapWallEditor>().ExecuteAsync(w.MapId, new[] { -4.0, 3.0, 25.0, 12.0 }, WallKind.Window);

        var wall = (await MapDal.GetMapAsync(w.MapId)).Document.Walls.Single();
        Assert.AreEqual((0.0, 3.0, 20.0, 10.0), (wall.A.X, wall.A.Y, wall.B.X, wall.B.Y));
        Assert.AreEqual(WallKind.Window, MapWallChanges.KindOf(wall));
        Assert.AreEqual(WallMessages.NoWallPoints,
            await RefusedAsync(() => Portal<MapWallEditor>().ExecuteAsync(w.MapId, new[] { 2.0, 2.0, 2.0, 2.0 }, WallKind.Wall)));
    }

    [TestMethod]
    public async Task MapWallEditor_UpdateAndDelete_ChangeTheSettingsNotTheEnds()
    {
        var w = await SetupAsync();
        await Portal<MapWallEditor>().ExecuteAsync(w.MapId, new[] { 1.0, 1.0, 1.0, 4.0 }, WallKind.Wall);
        var stored = (await MapDal.GetMapAsync(w.MapId)).Document.Walls.Single();

        var settings = (await Portal<LibraryMapView>().FetchAsync(w.MapId)).Walls!.Single().ToSettings();
        MapWallChanges.ApplyKind(settings, WallKind.SecretDoor);
        settings.DoorState = MapDoorState.Locked;
        settings.Direction = MapWallDirection.Right;
        settings.A = new MapPointDto { X = 9, Y = 9 };
        await Portal<MapWallEditor>().ExecuteAsync(w.MapId, MapWallSettings.From(settings, MapDoorState.Closed));

        var changed = (await MapDal.GetMapAsync(w.MapId)).Document.Walls.Single();
        Assert.AreEqual((MapDoorKind.Secret, MapDoorState.Locked, MapWallDirection.Right), (changed.Door, changed.DoorState, changed.Direction));
        Assert.AreEqual((1.0, 1.0), (changed.A.X, changed.A.Y), "the editor changes settings, not ends");
        Assert.AreEqual(stored.LayerId, changed.LayerId);

        await Portal<MapWallEditor>().ExecuteAsync(w.MapId, stored.Id);
        Assert.IsEmpty((await MapDal.GetMapAsync(w.MapId)).Document.Walls);
        // Gone already: nothing to do; changing it is refused
        Assert.AreEqual(0, (await Portal<MapWallEditor>().ExecuteAsync(w.MapId, stored.Id)).Changed);
        Assert.AreEqual(WallMessages.WallGone, await RefusedAsync(() => Portal<MapWallEditor>().ExecuteAsync(w.MapId, MapWallSettings.From(settings, MapDoorState.Closed))));
    }

    [TestMethod]
    public async Task MapWallEditor_PlayerOrAnotherGm_AreDenied()
    {
        var w = await SetupAsync();

        SignInAsGm(OtherGm);
        await Denied(() => Portal<MapWallEditor>().ExecuteAsync(w.MapId, new[] { 1.0, 1.0, 2.0, 2.0 }, WallKind.Wall));
        await Denied(() => Portal<LibraryMapView>().FetchAsync(w.MapId));
        SignInAsPlayer(Alice);
        await Denied(() => Portal<MapWallEditor>().ExecuteAsync(w.MapId, Guid.NewGuid()));
        SignIn(999, Roles.Administrator);
        await Portal<MapWallEditor>().ExecuteAsync(w.MapId, new[] { 1.0, 1.0, 2.0, 2.0 }, WallKind.Wall);
        Assert.HasCount(1, (await MapDal.GetMapAsync(w.MapId)).Document.Walls);
    }

    [TestMethod]
    public async Task MapWallEditor_MapSettingsSavedAfterwards_WallsSurvive()
    {
        var w = await SetupAsync();
        await Portal<MapWallEditor>().ExecuteAsync(w.MapId, new[] { 1.0, 1.0, 1.0, 4.0 }, WallKind.Door);

        var map = await Portal<MapEdit>().FetchAsync(w.MapId);
        map.Name = "Crossroads at night";
        _ = await map.SaveAsync();

        Assert.AreEqual(WallKind.Door, MapWallChanges.KindOf((await MapDal.GetMapAsync(w.MapId)).Document.Walls.Single()));
    }

    // ----- SceneWallEditor -----

    [TestMethod]
    public async Task SceneWallEditor_EditsTheSceneNotTheLibraryMap_AndTheMapNotTheScene()
    {
        var w = await SetupAsync();
        await Portal<MapWallEditor>().ExecuteAsync(w.MapId, new[] { 2.0, 0.0, 2.0, 10.0 }, WallKind.Wall);
        var sceneId = await ActivateAsync(w);

        var updates = await CollectUpdatesAsync(w.TableId, () => DrawAsync(w, sceneId, WallKind.Door, 6, 0, 6, 1));
        await Portal<MapWallEditor>().ExecuteAsync(w.MapId, new[] { 9.0, 0.0, 9.0, 10.0 }, WallKind.Window);

        var mapWalls = (await MapDal.GetMapAsync(w.MapId)).Document.Walls;
        var sceneWalls = (await SceneDal.GetSceneAsync(sceneId)).Document.Walls;
        CollectionAssert.AreEqual(new[] { WallKind.Wall, WallKind.Window }, mapWalls.Select(MapWallChanges.KindOf).ToArray());
        CollectionAssert.AreEqual(new[] { WallKind.Wall, WallKind.Door }, sceneWalls.Select(MapWallChanges.KindOf).ToArray());
        Assert.AreEqual(mapWalls[0].Id, sceneWalls[0].Id, "the scene's copy keeps the map's wall ids");
        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.WallsChanged && u.SceneId == sceneId));

        // Deleting the scene's copy leaves the map's
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, sceneId, sceneWalls[0].Id);
        Assert.HasCount(1, (await SceneDal.GetSceneAsync(sceneId)).Document.Walls);
        Assert.HasCount(2, (await MapDal.GetMapAsync(w.MapId)).Document.Walls);
    }

    [TestMethod]
    public async Task SceneWallEditor_PlayerOtherGmOrAnotherTablesScene_AreDeniedOrRefused()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        var other = await TableDal.SaveTableAsync(new GameTable { Id = Guid.NewGuid(), Name = "Other", GameMasterId = Gm, CreatedAt = DateTime.UtcNow });
        var theirs = (await Portal<SceneActivator>().ExecuteAsync(other.Id, SceneActivation.FromMap, w.MapId)).SceneId!.Value;

        Assert.AreEqual(SceneMessages.SceneNotAtTable,
            await RefusedAsync(() => Portal<SceneWallEditor>().ExecuteAsync(w.TableId, theirs, new[] { 1.0, 1.0, 2.0, 1.0 }, WallKind.Wall)));
        SignInAsPlayer(Alice);
        await Denied(() => Portal<SceneWallEditor>().ExecuteAsync(w.TableId, sceneId, new[] { 1.0, 1.0, 2.0, 1.0 }, WallKind.Wall));
        SignInAsGm(OtherGm);
        await Denied(() => Portal<SceneWallEditor>().ExecuteAsync(w.TableId, sceneId, Guid.NewGuid()));
        Assert.IsEmpty((await SceneDal.GetSceneAsync(sceneId)).Document.Walls);
    }

    [TestMethod]
    public async Task SaveSceneDocumentAsync_StaleVersion_ThrowsConcurrency()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        var older = await SceneDal.GetSceneAsync(sceneId);
        await DrawAsync(w, sceneId, WallKind.Wall, 1, 1, 2, 1);

        older.Document.Walls.Clear();
        await Assert.ThrowsAsync<ConcurrencyException>(() => SceneDal.SaveSceneDocumentAsync(older));
        Assert.HasCount(1, (await SceneDal.GetSceneAsync(sceneId)).Document.Walls);
        older.Id = sceneId + 100;
        await Assert.ThrowsAsync<NotFoundException>(() => SceneDal.SaveSceneDocumentAsync(older));
    }

    // ----- TokenMover against walls -----

    [TestMethod]
    [DataRow(WallKind.Wall, WallMessages.WallInTheWay)]
    [DataRow(WallKind.Object, WallMessages.WallInTheWay)]
    [DataRow(WallKind.Window, WallMessages.WallInTheWay)]
    [DataRow(WallKind.Door, WallMessages.DoorClosed)]
    [DataRow(WallKind.SecretDoor, WallMessages.WallInTheWay)]
    public async Task TokenMover_PlayerThroughAWallOrClosedDoor_StopsShortWithTheMessage(WallKind kind, string message)
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        await DrawAsync(w, sceneId, kind, 5, 0, 5, 10);
        var aliceToken = await PlaceAliceAsync(w, sceneId, 2.5, 2.5);

        SignInAsPlayer(Alice);
        var moved = await Portal<TokenMover>().ExecuteAsync(w.TableId, aliceToken, 7.5, 2.5);

        Assert.IsTrue(moved.Blocked);
        Assert.AreEqual(message, moved.BlockedReason);
        Assert.AreEqual(5 - Standoff, moved.X, 1e-9);
        Assert.AreEqual(2.5, moved.Y, 1e-9);
        var stored = (await SceneDal.GetTokenAsync(aliceToken))!;
        Assert.AreEqual((moved.X, moved.Y), (stored.X, stored.Y));
    }

    [TestMethod]
    public async Task TokenMover_LockedDoor_SaysOnlyThatItIsClosed()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        var door = await DrawAsync(w, sceneId, WallKind.Door, 5, 0, 5, 10);
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Locked);
        var aliceToken = await PlaceAliceAsync(w, sceneId, 2.5, 2.5);

        SignInAsPlayer(Alice);
        var moved = await Portal<TokenMover>().ExecuteAsync(w.TableId, aliceToken, 7.5, 2.5);

        Assert.AreEqual(WallMessages.DoorClosed, moved.BlockedReason);
    }

    [TestMethod]
    public async Task TokenMover_OpenDoorOrNoWallOnThePath_GetsThere()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        var door = await DrawAsync(w, sceneId, WallKind.Door, 5, 0, 5, 10);
        await DrawAsync(w, sceneId, WallKind.Wall, 0, 6, 20, 6);
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Open);
        var aliceToken = await PlaceAliceAsync(w, sceneId, 2.5, 2.5);

        SignInAsPlayer(Alice);
        var moved = await Portal<TokenMover>().ExecuteAsync(w.TableId, aliceToken, 7.5, 2.5);

        Assert.IsFalse(moved.Blocked);
        Assert.AreEqual(string.Empty, moved.BlockedReason);
        Assert.AreEqual((7.5, 2.5), (moved.X, moved.Y));
    }

    [TestMethod]
    public async Task TokenMover_Gm_IgnoresWalls()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        await DrawAsync(w, sceneId, WallKind.Wall, 5, 0, 5, 10);
        var aliceToken = await PlaceAliceAsync(w, sceneId, 2.5, 2.5);

        var moved = await Portal<TokenMover>().ExecuteAsync(w.TableId, aliceToken, 7.5, 2.5);

        Assert.IsFalse(moved.Blocked);
        Assert.AreEqual(7.5, (await SceneDal.GetTokenAsync(aliceToken))!.X);
    }

    [TestMethod]
    public async Task TokenMover_StoppedMove_PublishesWhereItStopped()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        await DrawAsync(w, sceneId, WallKind.Wall, 5, 0, 5, 10);
        var aliceToken = await PlaceAliceAsync(w, sceneId, 2.5, 2.5);

        SignInAsPlayer(Alice);
        var updates = await CollectUpdatesAsync(w.TableId, () => Portal<TokenMover>().ExecuteAsync(w.TableId, aliceToken, 7.5, 2.5));

        var moved = updates.Single(u => u.Kind == MapUpdateKind.TokenMoved);
        Assert.AreEqual(5 - Standoff, moved.X, 1e-9);
    }

    // ----- DoorSetter -----

    [TestMethod]
    public async Task DoorSetter_PlayerNextToAnUnlockedDoor_OpensAndClosesIt()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        var door = await DrawAsync(w, sceneId, WallKind.Door, 5, 2, 5, 3);
        var aliceToken = await PlaceAliceAsync(w, sceneId, 4.5, 2.5);

        SignInAsPlayer(Alice);
        var updates = await CollectUpdatesAsync(w.TableId, () => Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Open));
        Assert.AreEqual(MapDoorState.Open, (await SceneWallAsync(sceneId, door)).DoorState);
        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.WallsChanged && u.SceneId == sceneId));

        // Through it, then shut behind
        var moved = await Portal<TokenMover>().ExecuteAsync(w.TableId, aliceToken, 5.5, 2.5);
        Assert.IsFalse(moved.Blocked);
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Closed);
        Assert.AreEqual(MapDoorState.Closed, (await SceneWallAsync(sceneId, door)).DoorState);
        Assert.AreEqual(WallMessages.DoorClosed, (await Portal<TokenMover>().ExecuteAsync(w.TableId, aliceToken, 3.5, 2.5)).BlockedReason);
    }

    [TestMethod]
    public async Task DoorSetter_TokenEdgeWithinReach_OpensFartherIsRefused()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        var door = await DrawAsync(w, sceneId, WallKind.Door, 5, 2, 5, 3);
        // A 1 m token: its edge is 0.5 m from its middle, so a middle 2.0 m from the door is in reach
        var aliceToken = await PlaceAliceAsync(w, sceneId, 0.5, 0.5);
        await Portal<TokenMover>().ExecuteAsync(w.TableId, aliceToken, 5 - 2.0 / 1.5, 2.5);

        SignInAsPlayer(Alice);
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Open);
        Assert.AreEqual(MapDoorState.Open, (await SceneWallAsync(sceneId, door)).DoorState);

        SignInAsGm();
        await Portal<TokenMover>().ExecuteAsync(w.TableId, aliceToken, 5 - 2.1 / 1.5, 2.5);
        SignInAsPlayer(Alice);
        Assert.AreEqual(WallMessages.TooFarFromDoor,
            await RefusedAsync(() => Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Closed)));
    }

    [TestMethod]
    public async Task DoorSetter_PlayerAndALockedSecretOrFarDoor_IsRefused()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        var locked = await DrawAsync(w, sceneId, WallKind.Door, 5, 2, 5, 3);
        var secret = await DrawAsync(w, sceneId, WallKind.SecretDoor, 4, 2, 4, 3);
        var far = await DrawAsync(w, sceneId, WallKind.Door, 15, 2, 15, 3);
        var wall = await DrawAsync(w, sceneId, WallKind.Wall, 4, 4, 5, 4);
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, locked, MapDoorState.Locked);

        SignInAsPlayer(Bob);
        Assert.AreEqual(WallMessages.NoTokenOnMap, await RefusedAsync(() => Portal<DoorSetter>().ExecuteAsync(w.TableId, far, MapDoorState.Open)));
        SignInAsGm();
        await PlaceAliceAsync(w, sceneId, 4.5, 2.5);
        SignInAsPlayer(Alice);
        Assert.AreEqual(WallMessages.DoorLocked, await RefusedAsync(() => Portal<DoorSetter>().ExecuteAsync(w.TableId, locked, MapDoorState.Open)));
        Assert.AreEqual(WallMessages.OnlyGmLocks, await RefusedAsync(() => Portal<DoorSetter>().ExecuteAsync(w.TableId, far, MapDoorState.Locked)));
        // A secret door isn't there for a player, nor is a wall a door
        Assert.AreEqual(WallMessages.DoorGone, await RefusedAsync(() => Portal<DoorSetter>().ExecuteAsync(w.TableId, secret, MapDoorState.Open)));
        Assert.AreEqual(WallMessages.DoorGone, await RefusedAsync(() => Portal<DoorSetter>().ExecuteAsync(w.TableId, wall, MapDoorState.Open)));
        Assert.AreEqual(WallMessages.TooFarFromDoor, await RefusedAsync(() => Portal<DoorSetter>().ExecuteAsync(w.TableId, far, MapDoorState.Open)));
        SignInAsPlayer(Stranger);
        await Denied(() => Portal<DoorSetter>().ExecuteAsync(w.TableId, far, MapDoorState.Open));

        var doc = (await SceneDal.GetSceneAsync(sceneId)).Document;
        Assert.AreEqual(MapDoorState.Locked, doc.Walls.Single(x => x.Id == locked).DoorState);
        Assert.IsTrue(doc.Walls.Where(x => x.Id != locked).All(x => x.DoorState == MapDoorState.Closed));
    }

    [TestMethod]
    public async Task DoorSetter_Gm_SetsAnyDoorAnywhereButNotAWall()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        var secret = await DrawAsync(w, sceneId, WallKind.SecretDoor, 15, 2, 15, 3);
        var wall = await DrawAsync(w, sceneId, WallKind.Wall, 4, 4, 5, 4);

        await Portal<DoorSetter>().ExecuteAsync(w.TableId, secret, MapDoorState.Locked);
        Assert.AreEqual(MapDoorState.Locked, (await SceneWallAsync(sceneId, secret)).DoorState);
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, secret, MapDoorState.Open);
        Assert.AreEqual(MapDoorState.Open, (await SceneWallAsync(sceneId, secret)).DoorState);
        Assert.AreEqual(WallMessages.NotADoor, await RefusedAsync(() => Portal<DoorSetter>().ExecuteAsync(w.TableId, wall, MapDoorState.Open)));
        Assert.AreEqual(WallMessages.DoorGone, await RefusedAsync(() => Portal<DoorSetter>().ExecuteAsync(w.TableId, Guid.NewGuid(), MapDoorState.Open)));
        // The library map's walls don't change
        Assert.IsEmpty((await MapDal.GetMapAsync(w.MapId)).Document.Walls);
    }

    [TestMethod]
    public async Task DoorSetter_SameState_PublishesNothing()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        var door = await DrawAsync(w, sceneId, WallKind.Door, 5, 2, 5, 3);
        var version = (await SceneDal.GetSceneAsync(sceneId)).Version;

        var updates = await CollectUpdatesAsync(w.TableId, () => Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Closed));

        Assert.IsEmpty(updates);
        Assert.AreEqual(version, (await SceneDal.GetSceneAsync(sceneId)).Version);
    }

    [TestMethod]
    public async Task DoorSetter_WallBetweenTokenAndDoor_IsRefused()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        var door = await DrawAsync(w, sceneId, WallKind.Door, 5, 2, 5, 3);
        // A wall from the door's lower end, with the token below it: near the door, but behind the wall
        await DrawAsync(w, sceneId, WallKind.Wall, 3, 3, 5, 3);
        var aliceToken = await PlaceAliceAsync(w, sceneId, 4.5, 3.5);

        SignInAsPlayer(Alice);
        Assert.AreEqual(WallMessages.DoorBehindWall,
            await RefusedAsync(() => Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Open)));

        // On the door's side of the wall it opens
        SignInAsGm();
        await Portal<TokenMover>().ExecuteAsync(w.TableId, aliceToken, 4.5, 2.5);
        SignInAsPlayer(Alice);
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Open);
        Assert.AreEqual(MapDoorState.Open, (await SceneWallAsync(sceneId, door)).DoorState);
    }

    [TestMethod]
    public async Task DoorSetter_TokensLocked_RefusesPlayersNotTheGm()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        var door = await DrawAsync(w, sceneId, WallKind.Door, 5, 2, 5, 3);
        await PlaceAliceAsync(w, sceneId, 4.5, 2.5);
        await Portal<TokenLockSetter>().ExecuteAsync(w.TableId, true);

        SignInAsPlayer(Alice);
        Assert.AreEqual(SceneMessages.TokensLocked,
            await RefusedAsync(() => Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Open)));
        SignInAsGm();
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Open);
        Assert.AreEqual(MapDoorState.Open, (await SceneWallAsync(sceneId, door)).DoorState);
    }

    [TestMethod]
    public async Task DoorSetter_DoorChanged_ThatFieldOnlyAndTheVersionStays()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        await DrawAsync(w, sceneId, WallKind.Wall, 1, 1, 2, 1);
        var door = await DrawAsync(w, sceneId, WallKind.Door, 5, 2, 5, 3);
        var before = await SceneDal.GetSceneAsync(sceneId);

        await Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Locked);

        var after = await SceneDal.GetSceneAsync(sceneId);
        Assert.AreEqual(before.Version, after.Version, "a door doesn't make the GM's editor conflict");
        Assert.AreEqual(MapDoorState.Locked, after.Document.Walls.Single(x => x.Id == door).DoorState);
        Assert.AreEqual(before.Document.Walls.Count, after.Document.Walls.Count);
        Assert.AreEqual(MapWallChanges.KindOf(before.Document.Walls[0]), MapWallChanges.KindOf(after.Document.Walls[0]));
        await Assert.ThrowsAsync<NotFoundException>(() => SceneDal.SetDoorStateAsync(sceneId, Guid.NewGuid(), MapDoorState.Open));
    }

    [TestMethod]
    public async Task SceneWallEditor_EditStartedBeforeAPlayerOpenedTheDoor_KeepsTheDoorOpen()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        var door = await DrawAsync(w, sceneId, WallKind.Door, 5, 2, 5, 3);
        await PlaceAliceAsync(w, sceneId, 4.5, 2.5);
        // The GM picks the door (closed) in the editor
        var settings = (await Portal<SceneView>().FetchAsync(w.TableId)).Walls!.Single().ToSettings();
        var startedFrom = settings.DoorState;

        SignInAsPlayer(Alice);
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Open);
        SignInAsGm();
        settings.Direction = MapWallDirection.Left;
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, sceneId, MapWallSettings.From(settings, startedFrom));

        var stored = await SceneWallAsync(sceneId, door);
        Assert.AreEqual(MapWallDirection.Left, stored.Direction);
        Assert.AreEqual(MapDoorState.Open, stored.DoorState, "the GM didn't change the state, so the player's opening stays");

        // A state the GM did change is applied
        settings.DoorState = MapDoorState.Locked;
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, sceneId, MapWallSettings.From(settings, startedFrom));
        Assert.AreEqual(MapDoorState.Locked, (await SceneWallAsync(sceneId, door)).DoorState);
    }

    // ----- SceneView -----

    [TestMethod]
    public async Task SceneView_Player_GetsOnlyOrdinaryDoorsWithLockedAsClosed()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        var door = await DrawAsync(w, sceneId, WallKind.Door, 5, 2, 5, 3);
        var locked = await DrawAsync(w, sceneId, WallKind.Door, 6, 2, 6, 3);
        await DrawAsync(w, sceneId, WallKind.SecretDoor, 7, 2, 7, 3);
        await DrawAsync(w, sceneId, WallKind.Wall, 8, 2, 8, 3);
        await DrawAsync(w, sceneId, WallKind.Window, 9, 2, 9, 3);
        await DrawAsync(w, sceneId, WallKind.Object, 10, 2, 10, 3);
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, locked, MapDoorState.Locked);
        // Where she sees them all (stage 5: a player is sent only the doors her character has seen)
        await PlaceAliceAsync(w, sceneId, 7.5, 6.5);

        var gmWalls = (await Portal<SceneView>().FetchAsync(w.TableId)).Walls!;
        SignInAsPlayer(Alice);
        var aliceWalls = (await Portal<SceneView>().FetchAsync(w.TableId)).Walls!;

        CollectionAssert.AreEquivalent(new[] { WallKind.Door, WallKind.Door, WallKind.SecretDoor, WallKind.Wall, WallKind.Window, WallKind.Object },
            gmWalls.Select(x => x.Kind).ToArray());
        Assert.AreEqual(MapDoorState.Locked, gmWalls.Single(x => x.Id == locked).DoorState);
        CollectionAssert.AreEquivalent(new[] { door, locked }, aliceWalls.Select(x => x.Id).ToArray());
        Assert.IsTrue(aliceWalls.All(x => x.Kind == WallKind.Door && x.DoorState == MapDoorState.Closed));
    }

    [TestMethod]
    public async Task SceneView_SecretDoorRevealedByTheGm_PlayersGetIt()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        var secret = await DrawAsync(w, sceneId, WallKind.SecretDoor, 7, 2, 7, 3);

        var settings = (await Portal<SceneView>().FetchAsync(w.TableId)).Walls!.Single().ToSettings();
        MapWallChanges.Reveal(settings);
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, sceneId, MapWallSettings.From(settings, settings.DoorState));
        await PlaceAliceAsync(w, sceneId, 7.5, 6.5);

        SignInAsPlayer(Alice);
        Assert.AreEqual(secret, (await Portal<SceneView>().FetchAsync(w.TableId)).Walls!.Single().Id);
    }

    [TestMethod]
    public async Task Reveal_SecretDoorWithItsOwnSettings_OnlyTheKindChanges()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        var secret = await DrawAsync(w, sceneId, WallKind.SecretDoor, 7, 2, 7, 3);
        var edit = (await Portal<SceneView>().FetchAsync(w.TableId)).Walls!.Single().ToSettings();
        edit.Sight = MapWallRestriction.Limited;
        edit.Light = MapWallRestriction.None;
        edit.Direction = MapWallDirection.Left;
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, sceneId, MapWallSettings.From(edit, MapDoorState.Closed));
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, secret, MapDoorState.Locked);

        var settings = (await Portal<SceneView>().FetchAsync(w.TableId)).Walls!.Single().ToSettings();
        MapWallChanges.Reveal(settings);
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, sceneId, MapWallSettings.From(settings, MapDoorState.Locked));

        var stored = await SceneWallAsync(sceneId, secret);
        Assert.AreEqual(MapDoorKind.Door, stored.Door);
        Assert.AreEqual((MapWallRestriction.Normal, MapWallRestriction.Limited, MapWallRestriction.None), (stored.Move, stored.Sight, stored.Light));
        Assert.AreEqual((MapWallDirection.Left, MapDoorState.Locked), (stored.Direction, stored.DoorState));
    }

    [TestMethod]
    public void Reveal_NotASecretDoor_LeftAsItIs()
    {
        var wall = new MapWallDto { Sight = MapWallRestriction.None, Light = MapWallRestriction.None };

        MapWallChanges.Reveal(wall);

        Assert.AreEqual(WallKind.Window, MapWallChanges.KindOf(wall));
    }
}
