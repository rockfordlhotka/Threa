using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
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
/// Battle map stage 12 (design/BATTLE_MAP.md "Lighting": "Placing and switching map lights", "Windows"):
/// the Light tool's changes on library maps and scenes, switching a light at the table, the region
/// trigger that turns a light on or off, cones on object tokens, and frosted and shuttered windows.
/// </summary>
[TestClass]
public class MapLightTests : TestBase
{
    private const int Gm = 50, OtherGm = 51, Alice = 101;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private sealed record World(Guid TableId, int MapId, int SceneId, int AlicePc, int Guard);

    private ISceneDal SceneDal => Services!.GetRequiredService<ISceneDal>();
    private ITableDal TableDal => Services!.GetRequiredService<ITableDal>();
    private IMapDal MapDal => Services!.GetRequiredService<IMapDal>();
    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();

    private void SignInAsGm(int id = Gm) => SignIn(id, Roles.GameMaster);
    private void SignInAsPlayer(int id) => SignIn(id, Roles.Player);
    private static Task Denied(Func<Task> action) => Assert.ThrowsAsync<Csla.Security.SecurityException>(action);
    private static async Task<string> RefusedAsync(Func<Task> action) =>
        (await Assert.ThrowsAsync<DataPortalException>(action)).BusinessExceptionMessage;

    /// <summary>The GM's table with Alice's character and a guard, and the GM's 20 × 10 map (1.5 m squares) up at it, in daylight. Signed in as the GM.</summary>
    private async Task<World> SetupAsync()
    {
        InitServices(seedData: false);
        var portal = Portal<CharacterEdit>();
        async Task<int> NewCharacterAsync(int playerId, string name, bool npc = false)
        {
            var c = portal.Create(playerId);
            c.Name = name;
            c.IsNpc = npc;
            return (await c.SaveAsync()).Id;
        }
        var alice = await NewCharacterAsync(Alice, "Alia");
        var guard = await NewCharacterAsync(Gm, "Guard", npc: true);
        var table = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        foreach (var (id, playerId) in new[] { (alice, Alice), (guard, Gm) })
            await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = id, PlayerId = playerId, JoinedAt = DateTime.UtcNow });

        SignInAsGm();
        var map = await Portal<MapEdit>().CreateAsync();
        map.Name = "Keep";
        map.WidthSquares = 20;
        map.HeightSquares = 10;
        map = await map.SaveAsync();
        var sceneId = (await Portal<SceneActivator>().ExecuteAsync(table.Id, SceneActivation.FromMap, map.Id)).SceneId!.Value;
        return new World(table.Id, map.Id, sceneId, alice, guard);
    }

    private async Task<Guid> PlaceAsync(World w, int characterId, double x, double y)
    {
        SignInAsGm();
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, characterId, x, y);
        return (await SceneDal.GetTokensAsync(w.SceneId)).Single(t => t.CharacterId == characterId).Id;
    }

    private async Task<MapDocumentDto> SceneDocAsync(World w) => (await SceneDal.GetSceneAsync(w.SceneId)).Document;

    private async Task DarkAsync(World w)
    {
        var scene = await SceneDal.GetSceneAsync(w.SceneId);
        scene.Document.AmbientLight = 0;
        await SceneDal.SaveSceneDocumentAsync(scene);
    }

    private async Task<SceneView> ViewAsync(World w, int? player = null)
    {
        if (player is { } id)
            SignInAsPlayer(id);
        var view = await Portal<SceneView>().FetchAsync(w.TableId);
        SignInAsGm();
        return view;
    }

    private static string[] Names(SceneView view) => view.Tokens!.Select(t => t.Name!).Order().ToArray();

    private static MapLightDto Lamp(double x, double y, double bright = 1, double dim = 2) =>
        new() { Position = new MapPointDto { X = x, Y = y }, BrightRadius = bright, DimRadius = dim, Color = "#FFCC66" };

    private async Task<Guid> AddSceneLightAsync(World w, MapLightDto light) =>
        (await Portal<SceneLightEditor>().ExecuteAsync(w.TableId, w.SceneId, MapLightChange.Add(light))).LightId;

    private async Task<List<MapUpdateMessage>> CollectUpdatesAsync(Guid tableId, Func<Task> action)
    {
        var received = new List<MapUpdateMessage>();
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(tableId, received.Add))
            await action();
        return received;
    }

    private async Task<List<string>> CollectLogAsync(Guid tableId, Func<Task> action)
    {
        var received = new List<string>();
        using (Services!.GetRequiredService<IActivityLogService>().Subscribe(tableId, m => received.Add(m.Message)))
            await action();
        return received;
    }

    // ----- Windows: the kinds and the geometry -----

    [TestMethod]
    [DataRow(WallKind.FrostedWindow, MapDoorKind.None, MapWallRestriction.Normal, MapWallRestriction.None)]
    [DataRow(WallKind.ShutteredWindow, MapDoorKind.Shutter, MapWallRestriction.Normal, MapWallRestriction.Normal)]
    public void ApplyKind_WindowKinds_PresetsAndKindOfGivesItBack(WallKind kind, MapDoorKind door, MapWallRestriction sight, MapWallRestriction light)
    {
        var wall = new MapWallDto();

        MapWallChanges.ApplyKind(wall, kind);

        Assert.AreEqual(kind, MapWallChanges.KindOf(wall));
        Assert.AreEqual((MapWallRestriction.Normal, sight, light, door), (wall.Move, wall.Sight, wall.Light, wall.Door));
    }

    [TestMethod]
    public void ApplyKind_DoorMadeShutters_KeepsItsState()
    {
        var wall = new MapWallDto();
        MapWallChanges.ApplyKind(wall, WallKind.Door);
        wall.DoorState = MapDoorState.Locked;

        MapWallChanges.ApplyKind(wall, WallKind.ShutteredWindow);

        Assert.AreEqual(MapDoorState.Locked, wall.DoorState);
        Assert.AreEqual(MapDoorKind.Shutter, MapWallChanges.DoorOf(WallKind.ShutteredWindow));
        Assert.AreEqual("Shutters", MapWallChanges.DoorName(WallKind.ShutteredWindow));
    }

    [TestMethod]
    [DataRow(DoorState.Closed, false)]
    [DataRow(DoorState.Locked, false)]
    [DataRow(DoorState.Open, true)]
    public void Shutters_OpenOrClosed_SightAndLightPassOnlyOpen_MovementNever(DoorState state, bool open)
    {
        var shutters = new MapWall(new MapPoint(5, 0), new MapPoint(5, 10)) { Door = DoorKind.Shutter, DoorState = state };
        MapWall[] walls = [shutters];
        var inside = new MapPoint(2, 5);
        var outside = new MapPoint(8, 5);

        Assert.AreEqual(open, MapGeometry.IsClear(inside, outside, walls, WallSense.Sight));
        Assert.AreEqual(open, MapGeometry.IsClear(inside, outside, walls, WallSense.Light));
        Assert.IsTrue(MapGeometry.PathBlocked([inside, outside], walls).Blocked, "climbing through is the GM's call");
        Assert.AreEqual(open ? LightLevel.Bright : LightLevel.Dark,
            MapLighting.LightFrom(new MapLight(inside, 10, 12), outside, walls), "a lit room behind open shutters lights the street");
    }

    [TestMethod]
    public void FrostedWindow_LightPassesSightDoesNot()
    {
        var doc = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 10, HeightSquares = 10, MetersPerSquare = 1 } };
        var wall = new MapWallDto { Id = Guid.NewGuid(), A = new MapPointDto { X = 5, Y = 0 }, B = new MapPointDto { X = 5, Y = 10 } };
        MapWallChanges.ApplyKind(wall, WallKind.FrostedWindow);
        doc.Walls.Add(wall);
        var walls = MapWallMapping.ToGeometry(doc);

        Assert.IsFalse(MapGeometry.IsClear(new MapPoint(2, 5), new MapPoint(8, 5), walls, WallSense.Sight));
        Assert.AreEqual(LightLevel.Bright, MapLighting.LightFrom(new MapLight(new MapPoint(2, 5), 10, 12), new MapPoint(8, 5), walls));
        Assert.IsTrue(MapGeometry.PathBlocked([new MapPoint(2, 5), new MapPoint(8, 5)], walls).Blocked);
    }

    // ----- A light on a wall's line -----

    // 20 × 20 squares of 1 m: a 6 × 6 room from (5, 5) to (11, 11), and a wall between
    private static MapDocumentDto Room(params double[][] more)
    {
        var doc = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 20, MetersPerSquare = 1 }, AmbientLight = 0 };
        foreach (var w in new[] { new[] { 5.0, 5, 11, 5 }, [11.0, 5, 11, 11], [11.0, 11, 5, 11], [5.0, 11, 5, 5] }.Concat(more))
            doc.Walls.Add(new MapWallDto { Id = Guid.NewGuid(), A = new MapPointDto { X = w[0], Y = w[1] }, B = new MapPointDto { X = w[2], Y = w[3] } });
        return doc;
    }

    private static MapLightField FieldWith(MapDocumentDto doc, MapLightDto light)
    {
        doc.Layers.Clear();
        doc.Lights.Clear();
        doc.Lights.Add(light);
        return MapLightField.For(doc, MapWallMapping.ToGeometry(doc));
    }

    [TestMethod]
    [DataRow(8.0, 5.0, DisplayName = "in the middle of a wall")]
    [DataRow(5.0, 5.0, DisplayName = "in a corner")]
    [DataRow(11.0, 8.0, DisplayName = "on the wall across")]
    public void LightOnAWall_LightsTheRoomNotTheOutside(double x, double y)
    {
        var field = FieldWith(Room(), Lamp(x, y, 4, 8));

        Assert.IsTrue(field.IsLit(new MapPoint(8, 8)), "the room");
        foreach (var outside in new[] { new MapPoint(8, 4), new MapPoint(4, 8), new MapPoint(4, 4), new MapPoint(12, 8) })
            Assert.IsFalse(field.IsLit(outside), $"outside at {outside}");
    }

    [TestMethod]
    [DataRow(0.0, 4.0, 6.0)]
    [DataRow(180.0, 6.0, 4.0)]
    public void ConeOnAWall_LightsTheSideItPointsTo(double rotation, double litY, double darkY)
    {
        var light = Lamp(8, 5, 4, 8);
        light.Angle = 90;
        light.Rotation = rotation;

        var field = FieldWith(Room(), light);

        Assert.IsTrue(field.IsLit(new MapPoint(8, litY)));
        Assert.IsFalse(field.IsLit(new MapPoint(8, darkY)));
    }

    [TestMethod]
    public void LightOnAPillarsEdge_ShinesOutward()
    {
        // A pillar of one square in the room
        var field = FieldWith(Room([7, 7, 8, 7], [8, 7, 8, 8], [8, 8, 7, 8], [7, 8, 7, 7]), Lamp(7.5, 7, 4, 8));

        Assert.IsTrue(field.IsLit(new MapPoint(7.5, 6)));
        Assert.IsFalse(field.IsLit(new MapPoint(7.5, 7.5)), "inside the pillar");
        Assert.IsFalse(field.IsLit(new MapPoint(7.5, 10)), "its shadow");
    }

    [TestMethod]
    public void LightOnAWall_DoorOpened_StaysOnItsSide_OnAnOpenDoorLightsBoth()
    {
        var doc = Room();
        var door = doc.Walls[0];
        door.Door = MapDoorKind.Door;
        door.DoorState = MapDoorState.Open;

        var field = FieldWith(doc, Lamp(11, 8, 4, 8));
        Assert.IsTrue(field.IsLit(new MapPoint(8, 8)));
        Assert.IsFalse(field.IsLit(new MapPoint(12, 8)));

        field = FieldWith(doc, Lamp(8, 5, 4, 8));
        Assert.IsTrue(field.IsLit(new MapPoint(8, 4)));
        Assert.IsTrue(field.IsLit(new MapPoint(8, 6)));
    }

    [TestMethod]
    public void LightAtAWallsFreeEndOrIgnoringWallsOrOnGlass_LightsAllRound()
    {
        var doc = Room([15, 0, 15, 4]);
        var field = FieldWith(doc, Lamp(15, 4, 1, 2));
        Assert.IsTrue(field.IsLit(new MapPoint(14, 3)));
        Assert.IsTrue(field.IsLit(new MapPoint(16, 3)));

        var ghost = Lamp(8, 5, 4, 8);
        ghost.BlockedByWalls = false;
        field = FieldWith(doc, ghost);
        Assert.IsTrue(field.IsLit(new MapPoint(8, 4)) && field.IsLit(new MapPoint(8, 6)));

        doc.Walls[0].Light = MapWallRestriction.None;
        field = FieldWith(doc, Lamp(8, 5, 4, 8));
        Assert.IsTrue(field.IsLit(new MapPoint(8, 4)) && field.IsLit(new MapPoint(8, 6)));
    }

    private static MapDocumentDto Walled(int size, double metersPerSquare, params double[][] walls)
    {
        var doc = Room(walls);
        doc.Walls.RemoveRange(0, 4);
        doc.Grid.WidthSquares = doc.Grid.HeightSquares = size;
        doc.Grid.MetersPerSquare = metersPerSquare;
        return doc;
    }

    private static double[][] Box(double left, double top, double right, double bottom) =>
        [[left, top, right, top], [right, top, right, bottom], [right, bottom, left, bottom], [left, bottom, left, top]];

    [TestMethod]
    [DataRow(15.0, 5.0, 15.0, 6.0, 15.0, 4.0)]
    [DataRow(15.0, 25.0, 15.0, 24.0, 15.0, 26.0)]
    [DataRow(5.0, 15.0, 6.0, 15.0, 4.0, 15.0)]
    [DataRow(25.0, 15.0, 24.0, 15.0, 26.0, 15.0)]
    public void LightOnAHallsWall_HallLargerThanItsReach_LightsTheHall(double x, double y, double inX, double inY, double outX, double outY)
    {
        // The review of this change: each side within its reach is the same half circle
        var field = FieldWith(Walled(80, 1, Box(5, 5, 25, 25)), Lamp(x, y, 2, 4));

        Assert.IsTrue(field.IsLit(new MapPoint(inX, inY)), "the hall");
        Assert.IsFalse(field.IsLit(new MapPoint(outX, outY)), "outside");
    }

    [TestMethod]
    [DataRow(0.25)]
    [DataRow(0.75)]
    public void LightOnAThickWallDrawnAsTwoLines_LightsTheRoomNotTheInsideOfTheWall(double thick)
    {
        var doc = Walled(40, 1, [.. Box(10, 10, 20, 20), .. Box(10 - thick, 10 - thick, 20 + thick, 20 + thick)]);

        var field = FieldWith(doc, Lamp(15, 10, 4, 8));

        Assert.IsTrue(field.IsLit(new MapPoint(15, 12)), "the room");
        Assert.IsFalse(field.IsLit(new MapPoint(15, 10 - thick / 2)), "inside the wall");
    }

    [TestMethod]
    public void LightOnASmallRoomsWallOrCorner_LightsTheRoom()
    {
        for (var at = 1; at < 17; at++)
        {
            foreach (var (dx, dy) in new[] { (1, 0), (1, 2), (0, 1), (2, 1), (0, 0), (2, 2) })
            {
                var field = FieldWith(Walled(20, 1.5, Box(at, at, at + 2, at + 2)), Lamp(at + dx, at + dy, 3, 6));
                Assert.IsTrue(field.IsLit(new MapPoint((at + 1) * 1.5, (at + 1) * 1.5)), $"2 x 2 room at {at}, lamp at +{dx}, +{dy}");
            }
        }
    }

    [TestMethod]
    [DataRow(1.0)]
    [DataRow(2.0)]
    [DataRow(4.0)]
    public void LightInASharpCorner_LightsTheRoom_HoweverFarItReaches(double reach)
    {
        var field = FieldWith(Walled(20, 1, [5, 5, 12, 5], [12, 5, 12, 12], [12, 12, 5, 5]), Lamp(5, 5, reach / 2, reach));

        Assert.IsTrue(field.IsLit(new MapPoint(5.8, 5.3)));
        Assert.IsFalse(field.IsLit(new MapPoint(4.5, 5)));
    }

    [TestMethod]
    public void LightOnANarrowCorridorsWall_LightsTheCorridor()
    {
        var field = FieldWith(Walled(20, 1.5, [2, 5, 18, 5], [2, 6, 18, 6]), Lamp(8, 5, 2, 4));

        Assert.IsTrue(field.IsLit(new MapPoint(9 * 1.5, 5.5 * 1.5)), "the corridor, one square wide");
        Assert.IsFalse(field.IsLit(new MapPoint(8 * 1.5, 4 * 1.5)), "the rock");
    }

    [TestMethod]
    public void LightOnAnObjectsOutline_ShinesOutward()
    {
        var doc = Walled(30, 1, [.. Box(2, 2, 22, 22), .. Box(7, 7, 10, 10)]);
        foreach (var wall in doc.Walls.Skip(4))
            wall.IsObject = true;

        var field = FieldWith(doc, Lamp(8, 7, 3, 6));

        Assert.IsTrue(field.IsLit(new MapPoint(8, 5)), "the hall");
        Assert.IsFalse(field.IsLit(new MapPoint(8, 8)), "inside the block");
    }

    [TestMethod]
    public void LightOnAWall_LayerShownElsewhere_StaysOnItsSide()
    {
        // A house, and a smaller yard against its wall on an overlay
        var doc = Walled(40, 1, [.. Box(10, 10, 20, 20), .. Box(13, 6, 17, 10)]);
        var overlay = new MapLayerDto { Id = Guid.NewGuid(), Name = "Yard", Kind = MapLayerKind.Overlay };
        foreach (var wall in doc.Walls.Skip(4))
            wall.LayerId = overlay.Id;
        doc.Lights.Add(Lamp(15, 10, 3, 6));
        doc.Layers.Add(overlay);

        bool LightsTheHouse(bool shown)
        {
            overlay.VisibleToPlayers = shown;
            Assert.AreEqual(shown ? 8 : 4, MapWallMapping.ToGeometry(doc).Count);
            return MapLightField.For(doc, MapWallMapping.ToGeometry(doc)).IsLit(new MapPoint(15, 12));
        }

        Assert.AreEqual(LightsTheHouse(false), LightsTheHouse(true));
    }

    [TestMethod]
    public void LightWhereAWallEndsJustShortOfAnother_LightsOneRoom()
    {
        var doc = Walled(20, 1, [.. Box(2, 5, 14, 11), [8, 5.01, 8, 11]]);

        var field = FieldWith(doc, Lamp(8, 5, 3, 6));

        Assert.IsTrue(field.IsLit(new MapPoint(6, 7)) ^ field.IsLit(new MapPoint(10, 7)));
    }

    [TestMethod]
    public void LightOnTheMapsEdgeWall_ShinesOntoTheMap()
    {
        var field = FieldWith(Walled(20, 1, [0, 0, 20, 0]), Lamp(10, 0, 3, 6));

        Assert.IsTrue(field.IsLit(new MapPoint(10, 2)));
    }

    [TestMethod]
    [DataRow(1.0)]
    [DataRow(3.0)]
    public void LightOnADiagonalWall_StoredToAThousandth_StillLightsTheRoom(double metersPerSquare)
    {
        // A three-sided room; the lamp is rounded off the long side's line, to either side of it
        foreach (var x in new[] { 9.999, 10, 10.001 })
        {
            var field = FieldWith(Walled(40, metersPerSquare, [0, 0, 20, 7], [20, 7, 20, 0], [20, 0, 0, 0]), Lamp(x, 3.5, 3, 6));

            Assert.IsTrue(field.IsLit(new MapPoint(10 * metersPerSquare, 2 * metersPerSquare)), $"the room, from {x}");
            Assert.IsFalse(field.IsLit(new MapPoint(10 * metersPerSquare, 5 * metersPerSquare)), $"outside, from {x}");
        }
    }

    // ----- MapLightChanges -----

    [TestMethod]
    public void MapLightChanges_Add_KeepsValuesInBoundsOnTheLightsLayer()
    {
        var doc = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 10 } };
        var light = Lamp(30, -2, bright: 500, dim: 3);
        light.Color = "not a color";
        light.Angle = 0;
        light.Rotation = -90;
        light.Name = "  Brazier  ";
        light.Flicker = true;

        var (changed, id, _) = MapLightChanges.Apply(doc, MapLightChange.Add(light));

        Assert.AreEqual(1, changed);
        var stored = doc.Lights.Single();
        Assert.AreEqual(id, stored.Id);
        Assert.AreEqual("Brazier", stored.Name);
        Assert.AreEqual((20.0, 0.0), (stored.Position.X, stored.Position.Y), "kept on the map");
        Assert.AreEqual((MapLightChanges.MaxRadius, MapLightChanges.MaxRadius), (stored.BrightRadius, stored.DimRadius), "dim is at least bright");
        Assert.AreEqual("#FFFFFF", stored.Color);
        Assert.AreEqual(360.0, stored.Angle, "0 is all round");
        Assert.AreEqual(270.0, stored.Rotation);
        Assert.IsTrue(stored.Flicker && stored.On && stored.BlockedByWalls && !stored.Imported);
        var layer = doc.Layers.Single(l => l.Id == stored.LayerId);
        Assert.AreEqual(MapLayerKind.Lights, layer.Kind);
        Assert.IsFalse(layer.VisibleToPlayers, "lights aren't drawn for players, their effect is");
    }

    [TestMethod]
    public void MapLightChanges_Update_KeepsAnOnOffSwitchedMeanwhile()
    {
        var doc = new MapDocumentDto();
        var (_, id, _) = MapLightChanges.Apply(doc, MapLightChange.Add(Lamp(2, 2)));
        var copy = MapLightInfo.For(doc).Single().ToSettings();
        // Switched off at the table after the GM picked it
        doc.Lights.Single().On = false;
        copy.DimRadius = 5;

        MapLightChanges.Apply(doc, MapLightChange.Update(copy, onEditStartedFrom: true, rotationEditStartedFrom: 0));

        Assert.AreEqual(5.0, doc.Lights.Single().DimRadius);
        Assert.IsFalse(doc.Lights.Single().On, "the edit didn't touch on/off: the switch stays");

        copy.On = false;
        MapLightChanges.Apply(doc, MapLightChange.Update(copy, onEditStartedFrom: true, rotationEditStartedFrom: 0));
        copy.On = true;
        MapLightChanges.Apply(doc, MapLightChange.Update(copy, onEditStartedFrom: false, rotationEditStartedFrom: 0));
        Assert.IsTrue(doc.Lights.Single().On, "the GM switched it in the edit");
        Assert.AreEqual(id, doc.Lights.Single().Id);
    }

    [TestMethod]
    public void MapLightChanges_UpdateFromACopyReadBeforeADragOrAim_KeepsWhereItIsAndPoints()
    {
        var doc = new MapDocumentDto();
        var (_, id, _) = MapLightChanges.Apply(doc, MapLightChange.Add(Lamp(2, 2)));
        var copy = MapLightInfo.For(doc).Single().ToSettings();
        // Dragged and aimed on the canvas after the GM picked it
        MapLightChanges.Apply(doc, MapLightChange.Move(id, 8, 6));
        MapLightChanges.Apply(doc, MapLightChange.Aim(id, 90));
        copy.Name = "Brazier";

        MapLightChanges.Apply(doc, MapLightChange.Update(copy, onEditStartedFrom: true, rotationEditStartedFrom: 0));

        var light = doc.Lights.Single();
        Assert.AreEqual(("Brazier", 8.0, 6.0, 90.0), (light.Name, light.Position.X, light.Position.Y, light.Rotation));

        copy.Rotation = 180;
        MapLightChanges.Apply(doc, MapLightChange.Update(copy, onEditStartedFrom: true, rotationEditStartedFrom: 0));
        Assert.AreEqual(180.0, doc.Lights.Single().Rotation, "the GM turned it in the edit");
    }

    [TestMethod]
    public void MapLightChanges_MoveAimDelete_DeleteClearsTriggers()
    {
        var doc = new MapDocumentDto();
        var (_, id, _) = MapLightChanges.Apply(doc, MapLightChange.Add(Lamp(2, 2)));
        var trigger = new MapRegionTriggerDto { Id = Guid.NewGuid(), LightId = id };
        doc.Regions.Add(new MapRegionDto { Id = Guid.NewGuid(), Triggers = [trigger] });

        MapLightChanges.Apply(doc, MapLightChange.Move(id, 7.25, 3.5));
        MapLightChanges.Apply(doc, MapLightChange.Aim(id, 450));
        Assert.AreEqual((7.25, 3.5, 90.0), (doc.Lights.Single().Position.X, doc.Lights.Single().Position.Y, doc.Lights.Single().Rotation));

        var (changed, _, cleared) = MapLightChanges.Apply(doc, MapLightChange.Delete(id));
        Assert.AreEqual(1, changed);
        Assert.IsTrue(cleared);
        Assert.IsNull(trigger.LightId);
        Assert.AreEqual(0, MapLightChanges.Apply(doc, MapLightChange.Delete(id)).Changed, "already gone");
        Assert.ThrowsExactly<InvalidOperationException>(() => MapLightChanges.Apply(doc, MapLightChange.Move(id, 1, 1)));
    }

    [TestMethod]
    public void MapLightChanges_LayerThatTakesNoLights_Refused()
    {
        var doc = new MapDocumentDto();
        var background = new MapLayerDto { Id = Guid.NewGuid(), Kind = MapLayerKind.Background, Name = "Background" };
        var gm = new MapLayerDto { Id = Guid.NewGuid(), Kind = MapLayerKind.Gm, Name = "GM" };
        doc.Layers.AddRange([background, gm]);
        var light = Lamp(2, 2);
        light.LayerId = background.Id;

        var refused = Assert.ThrowsExactly<InvalidOperationException>(() => MapLightChanges.Apply(doc, MapLightChange.Add(light)));
        Assert.AreEqual(LightMessages.NotForLights, refused.Message);

        light.LayerId = gm.Id;
        MapLightChanges.Apply(doc, MapLightChange.Add(light));
        Assert.AreEqual(gm.Id, doc.Lights.Single().LayerId, "a GM layer's light works (as its walls do)");
    }

    // ----- MapLightEditor (library maps) -----

    [TestMethod]
    public async Task MapLightEditor_Owner_AddsChangesAndDeletes_OtherGmDenied()
    {
        var w = await SetupAsync();
        var lamp = Lamp(4.5, 4.5);
        lamp.Angle = 60;
        lamp.Rotation = 180;

        var id = (await Portal<MapLightEditor>().ExecuteAsync(w.MapId, MapLightChange.Add(lamp))).LightId;

        var view = await Portal<LibraryMapView>().FetchAsync(w.MapId);
        var info = view.Lights!.Single();
        Assert.AreEqual((id, 4.5, 60.0, 180.0), (info.Id, info.X, info.Angle, info.Rotation));
        var settings = info.ToSettings();
        settings.Name = "Lantern";
        settings.Flicker = true;
        await Portal<MapLightEditor>().ExecuteAsync(w.MapId, MapLightChange.Update(settings, info.On, info.Rotation));
        var stored = (await MapDal.GetMapAsync(w.MapId)).Document.Lights.Single();
        Assert.AreEqual(("Lantern", true), (stored.Name, stored.Flicker));

        SignInAsGm(OtherGm);
        await Denied(() => Portal<MapLightEditor>().ExecuteAsync(w.MapId, MapLightChange.Delete(id)));

        SignInAsGm();
        await Portal<MapLightEditor>().ExecuteAsync(w.MapId, MapLightChange.Delete(id));
        Assert.IsEmpty((await MapDal.GetMapAsync(w.MapId)).Document.Lights);
    }

    [TestMethod]
    public async Task MapLightEditor_ImportedLight_ChangedStaysImported_ReimportKeepsTheGmsSettings()
    {
        var w = await SetupAsync();
        var file = new UniversalVttMap
        {
            WidthSquares = 20, HeightSquares = 10, PixelsPerGrid = 100,
            Lights = [new UvttLight(new UvttPoint(3, 3), 4, 1, "ffffcc66", true)]
        };
        var map = await MapDal.GetMapAsync(w.MapId);
        UniversalVtt.ApplyTo(map.Document, file, 1, 2000, 1000, merged: false);
        await MapDal.SaveMapAsync(map);
        var imported = (await Portal<LibraryMapView>().FetchAsync(w.MapId)).Lights!.Single();
        Assert.IsTrue(imported.Imported);

        var settings = imported.ToSettings();
        settings.Name = "Brazier";
        settings.Angle = 90;
        settings.On = false;
        await Portal<MapLightEditor>().ExecuteAsync(w.MapId, MapLightChange.Update(settings, true, imported.Rotation));
        var changed = (await MapDal.GetMapAsync(w.MapId)).Document.Lights.Single();
        Assert.IsTrue(changed.Imported, "a re-import still replaces it");

        map = await MapDal.GetMapAsync(w.MapId);
        UniversalVtt.ApplyTo(map.Document, file, 1, 2000, 1000, merged: true);
        var again = map.Document.Lights.Single();
        Assert.AreEqual(imported.Id, again.Id, "the same place: the same light (a trigger names it)");
        Assert.AreEqual(("Brazier", 90.0, false), (again.Name, again.Angle, again.On));
        Assert.AreEqual(2.0, again.BrightRadius, "the file's radii");
    }

    [TestMethod]
    public async Task Reimport_MovedImportedLight_KeepsItsIdAndPlace_GoneOneClearsTriggers()
    {
        var w = await SetupAsync();
        var file = new UniversalVttMap
        {
            WidthSquares = 20, HeightSquares = 10, PixelsPerGrid = 100,
            Lights = [new UvttLight(new UvttPoint(3, 3), 4, 1, "ffffcc66", true), new UvttLight(new UvttPoint(12, 6), 2, 1, "ffffffff", true)]
        };
        var map = await MapDal.GetMapAsync(w.MapId);
        UniversalVtt.ApplyTo(map.Document, file, 1, 2000, 1000, merged: false);
        await MapDal.SaveMapAsync(map);
        var lights = (await MapDal.GetMapAsync(w.MapId)).Document.Lights;
        var moved = lights.Single(l => l.Position.X == 3).Id;
        var dropped = lights.Single(l => l.Position.X == 12).Id;
        await Portal<MapLightEditor>().ExecuteAsync(w.MapId, MapLightChange.Move(moved, 5.5, 4.5));
        map = await MapDal.GetMapAsync(w.MapId);
        map.Document.Regions.Add(new MapRegionDto
        {
            Id = Guid.NewGuid(),
            Triggers = [new MapRegionTriggerDto { Id = Guid.NewGuid(), LightId = moved }, new MapRegionTriggerDto { Id = Guid.NewGuid(), LightId = dropped }]
        });

        // The file again, without the second light
        UniversalVtt.ApplyTo(map.Document, new UniversalVttMap
        {
            WidthSquares = 20, HeightSquares = 10, PixelsPerGrid = 100,
            Lights = [new UvttLight(new UvttPoint(3, 3), 4, 1, "ffffcc66", true)]
        }, 1, 2000, 1000, merged: true);

        var again = map.Document.Lights.Single();
        Assert.AreEqual(moved, again.Id, "moved by the GM, still the file's light");
        Assert.AreEqual((5.5, 4.5), (again.Position.X, again.Position.Y), "where the GM put it");
        Assert.AreEqual((3.0, 3.0), (again.ImportedAt!.X, again.ImportedAt.Y));
        var triggers = map.Document.Regions.Single().Triggers;
        Assert.AreEqual(moved, triggers[0].LightId);
        Assert.IsNull(triggers[1].LightId, "the file no longer has that light");
    }

    [TestMethod]
    public void Reimport_LegacyImportedLightMoved_KeepsItsId()
    {
        var doc = new MapDocumentDto();
        var file = new UniversalVttMap { WidthSquares = 20, HeightSquares = 10, PixelsPerGrid = 100, Lights = [new UvttLight(new UvttPoint(3, 3), 4, 1, "ffffcc66", true)] };
        UniversalVtt.ApplyTo(doc, file, 1, 2000, 1000, merged: false);
        var light = doc.Lights.Single();
        // Imported before the file's position was kept
        light.ImportedAt = null;

        MapLightChanges.Apply(doc, MapLightChange.Move(light.Id, 9, 7));
        Assert.AreEqual((3.0, 3.0), (light.ImportedAt!.X, light.ImportedAt.Y), "backfilled from where it was");
        UniversalVtt.ApplyTo(doc, file, 1, 2000, 1000, merged: true);

        var again = doc.Lights.Single();
        Assert.AreEqual(light.Id, again.Id);
        Assert.AreEqual((9.0, 7.0), (again.Position.X, again.Position.Y));
    }

    [TestMethod]
    public void Reimport_TwoImportedLightsAtOnePlace_BothKeepTheirIds()
    {
        var doc = new MapDocumentDto();
        var file = new UniversalVttMap
        {
            WidthSquares = 20, HeightSquares = 10, PixelsPerGrid = 100,
            Lights = [new UvttLight(new UvttPoint(3, 3), 4, 1, "ffffcc66", true), new UvttLight(new UvttPoint(3, 3), 2, 1, "ff0000ff", true)]
        };
        UniversalVtt.ApplyTo(doc, file, 1, 2000, 1000, merged: false);
        var ids = doc.Lights.Select(l => l.Id).ToList();
        doc.Lights[1].Name = "Blue";

        UniversalVtt.ApplyTo(doc, file, 1, 2000, 1000, merged: true);

        CollectionAssert.AreEqual(ids, doc.Lights.Select(l => l.Id).ToList());
        Assert.AreEqual("Blue", doc.Lights[1].Name);
    }

    [TestMethod]
    public void Describe_ShuttersTrigger_WordedAsShutters()
    {
        var doc = new MapDocumentDto();
        var shutters = new MapWallDto { Id = Guid.NewGuid() };
        MapWallChanges.ApplyKind(shutters, WallKind.ShutteredWindow);
        doc.Walls.Add(shutters);

        var parts = RegionTriggers.Describe(doc, new MapRegionTriggerDto { DoorId = shutters.Id, DoorState = MapDoorState.Locked }, "Alia");

        CollectionAssert.AreEqual(new[] { "bar the shutters" }, parts);
        Assert.AreEqual("opened the shutters", MapWallChanges.DoorDone(MapDoorKind.Shutter, MapDoorState.Open));
        Assert.AreEqual("locked the door", MapWallChanges.DoorDone(MapDoorKind.Door, MapDoorState.Locked));
        Assert.AreEqual("barred", MapWallChanges.DoorStateName(MapDoorKind.Shutter, MapDoorState.Locked));
    }

    // ----- SceneLightEditor and LightSetter -----

    [TestMethod]
    public async Task SceneLightEditor_ChangesTheSceneNotItsMap_AndRelights()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await PlaceAsync(w, w.Guard, 9.5, 5.5);
        await DarkAsync(w);
        Assert.IsFalse(Names(await ViewAsync(w, Alice)).Contains("Guard"));

        Guid id = Guid.Empty;
        var updates = await CollectUpdatesAsync(w.TableId, async () => id = await AddSceneLightAsync(w, Lamp(9.5, 4.5)));

        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.VisionChanged && u.SceneId == w.SceneId));
        Assert.IsEmpty((await MapDal.GetMapAsync(w.MapId)).Document.Lights, "the library map keeps its own");
        var lit = await ViewAsync(w, Alice);
        CollectionAssert.AreEqual(new[] { "Alia", "Guard" }, Names(lit));
        Assert.AreEqual(1, lit.Lights!.Count);
        Assert.IsEmpty(lit.MapLights!, "players never get the lights' settings");
        Assert.AreEqual(id, (await ViewAsync(w)).MapLights!.Single().Id);

        // Moved away
        await Portal<SceneLightEditor>().ExecuteAsync(w.TableId, w.SceneId, MapLightChange.Move(id, 15.5, 1.5));
        Assert.IsFalse(Names(await ViewAsync(w, Alice)).Contains("Guard"));
    }

    [TestMethod]
    public async Task SceneLightEditor_Player_Denied()
    {
        var w = await SetupAsync();
        SignInAsPlayer(Alice);
        await Denied(() => Portal<SceneLightEditor>().ExecuteAsync(w.TableId, w.SceneId, MapLightChange.Add(Lamp(1, 1))));
        await Denied(() => Portal<LightSetter>().ExecuteAsync(w.TableId, Guid.NewGuid(), true));
    }

    [TestMethod]
    public async Task LightSetter_Gm_SwitchesInPlace_TheVersionStays()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await PlaceAsync(w, w.Guard, 9.5, 5.5);
        await DarkAsync(w);
        var id = await AddSceneLightAsync(w, Lamp(9.5, 4.5));
        var version = (await SceneDal.GetSceneAsync(w.SceneId)).Version;

        var updates = await CollectUpdatesAsync(w.TableId, () => Portal<LightSetter>().ExecuteAsync(w.TableId, id, false));

        var scene = await SceneDal.GetSceneAsync(w.SceneId);
        Assert.IsFalse(scene.Document.Lights.Single().On);
        Assert.AreEqual(version, scene.Version, "set in place: an editor holding the scene can still save");
        Assert.AreEqual(MapUpdateKind.VisionChanged, updates.Single().Kind);
        var dark = await ViewAsync(w, Alice);
        Assert.IsFalse(Names(dark).Contains("Guard"));
        Assert.AreEqual(0, dark.Lights!.Count);
        Assert.IsFalse((await ViewAsync(w)).MapLights!.Single().On, "the GM still has it, off");

        // Switching it to what it is publishes nothing
        Assert.IsEmpty(await CollectUpdatesAsync(w.TableId, () => Portal<LightSetter>().ExecuteAsync(w.TableId, id, false)));
        await Portal<LightSetter>().ExecuteAsync(w.TableId, id, true);
        Assert.IsTrue(Names(await ViewAsync(w, Alice)).Contains("Guard"));
        Assert.AreEqual(LightMessages.LightGone, await RefusedAsync(() => Portal<LightSetter>().ExecuteAsync(w.TableId, Guid.NewGuid(), true)));
    }

    [TestMethod]
    public async Task SetLightOnAsync_NoSuchLight_NotFound()
    {
        var w = await SetupAsync();
        await Assert.ThrowsAsync<NotFoundException>(() => SceneDal.SetLightOnAsync(w.SceneId, Guid.NewGuid(), false));
    }

    [TestMethod]
    public async Task DeleteLayer_LightOnIt_GoesAndTriggersStopNamingIt()
    {
        var w = await SetupAsync();
        var lamps = (await Portal<SceneLayerEditor>().ExecuteAsync(w.TableId, w.SceneId, MapLayerChange.AddLayer(MapLayerKind.Overlay, "Lamps"))).Id;
        var lamp = Lamp(4, 4);
        lamp.LayerId = lamps;
        var id = await AddSceneLightAsync(w, lamp);
        var scene = await SceneDal.GetSceneAsync(w.SceneId);
        scene.Document.Regions.Add(new MapRegionDto { Id = Guid.NewGuid(), Triggers = [new MapRegionTriggerDto { Id = Guid.NewGuid(), LightId = id }] });
        await SceneDal.SaveSceneDocumentAsync(scene);

        await Portal<SceneLayerEditor>().ExecuteAsync(w.TableId, w.SceneId, MapLayerChange.DeleteLayer(lamps));

        var doc = await SceneDocAsync(w);
        Assert.IsEmpty(doc.Lights);
        Assert.IsNull(doc.Regions.Single().Triggers.Single().LightId);
    }

    // ----- Region triggers: turn a light on or off -----

    [TestMethod]
    public async Task Trigger_TurnsALightOn_TheLogDoesNotNameIt()
    {
        var w = await SetupAsync();
        var aliceToken = await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await PlaceAsync(w, w.Guard, 9.5, 5.5);
        await DarkAsync(w);
        var lamp = Lamp(9.5, 4.5);
        lamp.Name = "Brazier";
        lamp.On = false;
        var lightId = await AddSceneLightAsync(w, lamp);
        var regionId = (await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionShape.Rectangle, new[] { 3.0, 0, 4, 10 }, 0.0)).RegionId;
        var region = (await SceneDocAsync(w)).Regions.Single(r => r.Id == regionId);
        region.Triggers = [new MapRegionTriggerDto { Id = Guid.NewGuid(), Automatic = true, LightId = lightId, LightOn = true }];
        await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionJson.Serialize(region));
        var stored = (await SceneDocAsync(w)).Regions.Single().Triggers.Single();
        Assert.AreEqual((lightId, true), (stored.LightId, stored.LightOn), "kept by the editor");
        CollectionAssert.Contains(RegionTriggers.Describe(await SceneDocAsync(w), stored, "Alia"), "turn the light Brazier on");
        Assert.IsFalse(Names(await ViewAsync(w, Alice)).Contains("Guard"));

        SignInAsPlayer(Alice);
        var log = await CollectLogAsync(w.TableId, () => Portal<TokenMover>().ExecuteAsync(w.TableId, aliceToken, 4.5, 5.5));

        Assert.IsTrue((await SceneDocAsync(w)).Lights.Single().On);
        Assert.IsFalse(log.Any(m => m.Contains("light", StringComparison.OrdinalIgnoreCase) || m.Contains("Brazier")), string.Join(" | ", log));
        Assert.IsTrue(Names(await ViewAsync(w, Alice)).Contains("Guard"), "the players see what it lights");
    }

    [TestMethod]
    public async Task Trigger_LightAlreadyAsItSays_ReportsNothing()
    {
        var w = await SetupAsync();
        var lightId = await AddSceneLightAsync(w, Lamp(9.5, 4.5));
        var regionId = (await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionShape.Rectangle, new[] { 3.0, 0, 4, 10 }, 0.0)).RegionId;
        var region = (await SceneDocAsync(w)).Regions.Single(r => r.Id == regionId);
        var triggerId = Guid.NewGuid();
        region.Triggers = [new MapRegionTriggerDto { Id = triggerId, When = MapTriggerWhen.Manual, LightId = lightId, LightOn = true }];
        await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionJson.Serialize(region));

        List<MapUpdateMessage> updates = [];
        TriggerFirer? fired = null;
        updates = await CollectUpdatesAsync(w.TableId, async () => fired = await Portal<TriggerFirer>().ExecuteAsync(w.TableId, regionId, triggerId));

        Assert.IsFalse((fired!.Done ?? string.Empty).Contains("light"), fired.Done);
        Assert.IsFalse(updates.Any(u => u.Kind == MapUpdateKind.VisionChanged), "nothing changed");

        await Portal<LightSetter>().ExecuteAsync(w.TableId, lightId, false);
        fired = await Portal<TriggerFirer>().ExecuteAsync(w.TableId, regionId, triggerId);
        StringAssert.Contains(fired.Done, "turned the light on");
        Assert.IsTrue((await SceneDocAsync(w)).Lights.Single().On);
    }

    [TestMethod]
    public async Task RegionEditor_LightThatIsNotThere_Dropped()
    {
        var w = await SetupAsync();
        var regionId = (await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionShape.Rectangle, new[] { 3.0, 0, 4, 10 }, 0.0)).RegionId;
        var region = (await SceneDocAsync(w)).Regions.Single(r => r.Id == regionId);
        region.Triggers = [new MapRegionTriggerDto { Id = Guid.NewGuid(), LightId = Guid.NewGuid() }];

        await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionJson.Serialize(region));

        Assert.IsNull((await SceneDocAsync(w)).Regions.Single().Triggers.Single().LightId);
    }

    // ----- Object tokens' cones -----

    [TestMethod]
    public void TokenLight_Cone_AimedByTheTokensRotation()
    {
        var doc = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 20, MetersPerSquare = 1 }, AmbientLight = 0 };
        var token = new SceneTokenDto
        {
            Id = Guid.NewGuid(), Kind = SceneTokenKind.Object, X = 10, Y = 10, Rotation = 90,
            Light = new SceneTokenLightDto { BrightRadius = 4, DimRadius = 6, Angle = 60, Flicker = true }
        };

        var light = MapLightField.TokenLight(doc, token)!;
        var field = new MapLightField(0, [light], []);

        Assert.AreEqual((60.0, 0.0), (light.AngleDegrees, light.RotationDegrees), "90° clockwise from up is east: the geometry's 0");
        Assert.IsTrue(light.Flicker);
        Assert.AreEqual(LightLevel.Bright, field.LevelAt(new MapPoint(13, 10)), "east, in the cone");
        Assert.AreEqual(LightLevel.Dark, field.LevelAt(new MapPoint(7, 10)), "west, behind it");
        Assert.AreEqual(LightLevel.Dark, field.LevelAt(new MapPoint(10, 13)), "south, outside the cone");
    }

    [TestMethod]
    public async Task ObjectTokenEditor_ConeTurned_RelightsTheScene()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await PlaceAsync(w, w.Guard, 9.5, 5.5);
        await DarkAsync(w);
        // A lantern beside the guard, its shutter open to the north (away from the guard)
        var lantern = (await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, new ObjectTokenSpec
        {
            Name = "Lantern", X = 9.5, Y = 7.5, LightBrightRadius = 2, LightDimRadius = 3, LightAngle = 40, Rotation = 180, LightFlicker = true
        })).TokenId;
        var token = (await SceneDal.GetTokenAsync(lantern))!;
        Assert.AreEqual((40.0, true, 180.0), (token.Light!.Angle, token.Light.Flicker, token.Rotation));
        Assert.IsFalse(Names(await ViewAsync(w, Alice)).Contains("Guard"), "pointing south, away from the guard");

        var spec = ObjectTokenSpec.From((await ViewAsync(w)).Tokens!.Single(t => t.Id == lantern));
        Assert.AreEqual(180.0, spec.Rotation);
        spec.Rotation = -360;
        await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, spec);

        Assert.AreEqual(0.0, (await SceneDal.GetTokenAsync(lantern))!.Rotation, "north, stored in [0, 360)");
        var lit = await ViewAsync(w, Alice);
        Assert.IsTrue(Names(lit).Contains("Guard"), "turned to the guard: the cached light is worked out again");
        Assert.IsTrue(lit.Lights!.Single().Flicker);
    }

    [TestMethod]
    public async Task TokenTurner_ObjectTokenWithACone_RelightsTheScene()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await PlaceAsync(w, w.Guard, 9.5, 5.5);
        await DarkAsync(w);
        // A lantern below the guard, its shutter open to the south (away from him)
        var lantern = (await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, new ObjectTokenSpec
        {
            Name = "Lantern", X = 9.5, Y = 7.5, LightBrightRadius = 2, LightDimRadius = 3, LightAngle = 40, Rotation = 180
        })).TokenId;
        Assert.IsFalse(Names(await ViewAsync(w, Alice)).Contains("Guard"));

        // Stage 13: the GM turns it on the map
        var updates = await CollectUpdatesAsync(w.TableId, () => Portal<TokenTurner>().ExecuteAsync(w.TableId, lantern, 0.0));

        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.TokensChanged), "every view fetches its light again");
        Assert.IsTrue(Names(await ViewAsync(w, Alice)).Contains("Guard"), "turned to the guard: the cone lights him");
    }

    // ----- Shutters at the table -----

    /// <summary>A wall down x = 6 with shutters from y = 5 to 6; Alice at (5.5, 5.5), the guard beyond at (9.5, 5.5).</summary>
    private async Task<Guid> ShuttersAsync(World w)
    {
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 6.0, 0, 6, 5 }, WallKind.Wall);
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 6.0, 6, 6, 10 }, WallKind.Wall);
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 6.0, 5, 6, 6 }, WallKind.ShutteredWindow);
        await PlaceAsync(w, w.AlicePc, 5.5, 5.5);
        await PlaceAsync(w, w.Guard, 9.5, 5.5);
        return (await SceneDocAsync(w)).Walls.Single(x => x.Door == MapDoorKind.Shutter).Id;
    }

    [TestMethod]
    public async Task Shutters_PlayerOpensThem_SeesThrough_CannotClimbThrough()
    {
        var w = await SetupAsync();
        var shutters = await ShuttersAsync(w);
        var closed = await ViewAsync(w, Alice);
        Assert.IsFalse(Names(closed).Contains("Guard"));
        var sent = closed.Walls!.Single();
        Assert.AreEqual((shutters, WallKind.ShutteredWindow), (sent.Id, sent.Kind), "players get shutters to use, as doors");

        SignInAsPlayer(Alice);
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, shutters, MapDoorState.Open);

        Assert.IsTrue(Names(await ViewAsync(w, Alice)).Contains("Guard"), "seen through the open shutters");
        SignInAsPlayer(Alice);
        var aliceToken = (await SceneDal.GetTokensAsync(w.SceneId)).Single(t => t.CharacterId == w.AlicePc).Id;
        var move = await Portal<TokenMover>().ExecuteAsync(w.TableId, aliceToken, 8.5, 5.5);
        Assert.IsTrue(move.Blocked, "movement is blocked either way");
        Assert.IsTrue((await SceneDal.GetTokenAsync(aliceToken))!.X < 6);
    }

    [TestMethod]
    public async Task Shutters_Barred_PlayerRefused_GmOpens()
    {
        var w = await SetupAsync();
        var shutters = await ShuttersAsync(w);
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, shutters, MapDoorState.Locked);

        SignInAsPlayer(Alice);
        Assert.AreEqual(WallMessages.ShuttersBarred, await RefusedAsync(() => Portal<DoorSetter>().ExecuteAsync(w.TableId, shutters, MapDoorState.Open)));
        Assert.AreEqual(WallMessages.OnlyGmLocks, await RefusedAsync(() => Portal<DoorSetter>().ExecuteAsync(w.TableId, shutters, MapDoorState.Locked)));

        SignInAsGm();
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, shutters, MapDoorState.Open);
        Assert.AreEqual(MapDoorState.Open, (await SceneDocAsync(w)).Walls.Single(x => x.Id == shutters).DoorState);
    }

    [TestMethod]
    public async Task Shutters_TokensLocked_PlayerRefused()
    {
        var w = await SetupAsync();
        var shutters = await ShuttersAsync(w);
        await Portal<TokenLockSetter>().ExecuteAsync(w.TableId, true);

        SignInAsPlayer(Alice);
        Assert.AreEqual(SceneMessages.TokensLocked, await RefusedAsync(() => Portal<DoorSetter>().ExecuteAsync(w.TableId, shutters, MapDoorState.Open)));
    }

    [TestMethod]
    public async Task FrostedWindow_DaylightBeyond_NotSeenThrough()
    {
        var w = await SetupAsync();
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 6.0, 0, 6, 10 }, WallKind.FrostedWindow);
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await PlaceAsync(w, w.Guard, 9.5, 5.5);

        var view = await ViewAsync(w, Alice);

        Assert.IsFalse(Names(view).Contains("Guard"));
        Assert.IsEmpty(view.Walls!, "players aren't sent windows (the art shows them)");
    }
}
