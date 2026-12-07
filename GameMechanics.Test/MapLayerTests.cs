using System;
using System.Collections.Generic;
using System.IO;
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
/// Battle map stage 6 (design/BATTLE_MAP.md "Layers", "Built (stage 6)"): the GM's layer list on
/// library maps and scenes, revealing and hiding layers (a hidden layer's art, walls, lights, regions
/// and object tokens are out of play for players), object tokens and GM notes.
/// </summary>
[TestClass]
public class MapLayerTests : TestBase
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
    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();

    private void SignInAsGm() => SignIn(Gm, Roles.GameMaster);
    private void SignInAsPlayer(int id) => SignIn(id, Roles.Player);
    private static Task Denied(Func<Task> action) => Assert.ThrowsAsync<Csla.Security.SecurityException>(action);

    /// <summary>
    /// The GM's table with Alice's character and a guard, and a 20 × 10 scene (1.5 m squares) up at
    /// it, in daylight. Signed in as the GM.
    /// </summary>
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
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, characterId, x, y);
        return (await SceneDal.GetTokensAsync(w.SceneId)).Single(t => t.CharacterId == characterId).Id;
    }

    private async Task<Guid> SceneChangeAsync(World w, MapLayerChange change) =>
        (await Portal<SceneLayerEditor>().ExecuteAsync(w.TableId, w.SceneId, change)).Id;

    private async Task<Guid> AddLayerAsync(World w, MapLayerKind kind, string name) =>
        await SceneChangeAsync(w, MapLayerChange.AddLayer(kind, name));

    private async Task<MapDocumentDto> DocAsync(World w) => (await SceneDal.GetSceneAsync(w.SceneId)).Document;

    private async Task<SceneView> ViewAsync(World w, int? player = null)
    {
        if (player is { } id)
            SignInAsPlayer(id);
        var view = await Portal<SceneView>().FetchAsync(w.TableId);
        SignInAsGm();
        return view;
    }

    private async Task<int> UploadAsync(int width = 300, int height = 200) =>
        (await Services!.GetRequiredService<MapImageService>().UploadAsync(new MemoryStream(MapImageHeaderTests.Png(width, height)))).Image!.Id;

    private async Task<MapImageReadStatus> ReadImageAsPlayerAsync(int imageId)
    {
        SignInAsPlayer(Alice);
        try
        {
            await using var read = await Services!.GetRequiredService<MapImageService>().ReadAsync(imageId);
            return read.Status;
        }
        finally
        {
            SignInAsGm();
        }
    }

    private static string[] Names(SceneView view) => view.Tokens!.Select(t => t.Name!).Order().ToArray();

    // ----- The layer list -----

    [TestMethod]
    public async Task SceneLayerEditor_AddRenameMoveDelete_ChangesTheScenesLayers()
    {
        var w = await SetupAsync();

        var secret = await AddLayerAsync(w, MapLayerKind.Overlay, "  Secret room ");
        var notes = await AddLayerAsync(w, MapLayerKind.Gm, "");
        var doc = await DocAsync(w);
        var layer = doc.Layers.Single(l => l.Id == secret);
        Assert.AreEqual("Secret room", layer.Name);
        Assert.IsFalse(layer.VisibleToPlayers, "a new layer starts hidden: the GM prepares it, then reveals it");
        Assert.AreEqual("GM notes", doc.Layers.Single(l => l.Id == notes).Name);
        Assert.IsTrue(layer.Order > doc.Layers.Single(l => l.Kind == MapLayerKind.Background).Order, "drawn over the background");

        await SceneChangeAsync(w, MapLayerChange.RenameLayer(secret, "Vault"));
        await SceneChangeAsync(w, MapLayerChange.MoveLayer(notes, -10));
        doc = await DocAsync(w);
        Assert.AreEqual("Vault", doc.Layers.Single(l => l.Id == secret).Name);
        Assert.AreEqual(notes, doc.Layers.OrderBy(l => l.Order).First().Id, "moved to the bottom");

        await SceneChangeAsync(w, MapLayerChange.DeleteLayer(secret));
        Assert.IsFalse((await DocAsync(w)).Layers.Any(l => l.Id == secret));
        // Deleting one already gone does nothing
        Assert.AreEqual(0, (await Portal<SceneLayerEditor>().ExecuteAsync(w.TableId, w.SceneId, MapLayerChange.DeleteLayer(secret))).Changed);
    }

    [TestMethod]
    public async Task SceneLayerEditor_StructuralLayers_CantBeAddedDeletedOrRevealed()
    {
        var w = await SetupAsync();
        var background = (await DocAsync(w)).Layers.Single(l => l.Kind == MapLayerKind.Background).Id;
        var gmLayer = await AddLayerAsync(w, MapLayerKind.Gm, "Traps");

        await Assert.ThrowsAsync<DataPortalException>(() => AddLayerAsync(w, MapLayerKind.Walls, "More walls"));
        await Assert.ThrowsAsync<DataPortalException>(() => SceneChangeAsync(w, MapLayerChange.DeleteLayer(background)));
        await Assert.ThrowsAsync<DataPortalException>(() => Portal<LayerRevealer>().ExecuteAsync(w.TableId, background, false));
        var ex = await Assert.ThrowsAsync<DataPortalException>(() => Portal<LayerRevealer>().ExecuteAsync(w.TableId, gmLayer, true));
        StringAssert.Contains(ex.GetBaseException().Message, "never shown to players");
    }

    [TestMethod]
    public async Task LayerCommands_PlayersAndOtherGms_Denied()
    {
        var w = await SetupAsync();
        var layer = await AddLayerAsync(w, MapLayerKind.Overlay, "Roof");

        SignInAsPlayer(Alice);
        await Denied(() => Portal<SceneLayerEditor>().ExecuteAsync(w.TableId, w.SceneId, MapLayerChange.AddLayer(MapLayerKind.Overlay, "Mine")));
        await Denied(() => Portal<LayerRevealer>().ExecuteAsync(w.TableId, layer, true));
        await Denied(() => Portal<MapLayerEditor>().ExecuteAsync(w.MapId, MapLayerChange.AddLayer(MapLayerKind.Overlay, "Mine")));
        await Denied(() => Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, new ObjectTokenSpec { Name = "Chest", X = 2, Y = 2 }));
        SignIn(OtherGm, Roles.GameMaster);
        await Denied(() => Portal<SceneLayerEditor>().ExecuteAsync(w.TableId, w.SceneId, MapLayerChange.AddLayer(MapLayerKind.Overlay, "Mine")));
        await Denied(() => Portal<LayerRevealer>().ExecuteAsync(w.TableId, layer, true));
        await Denied(() => Portal<MapLayerEditor>().ExecuteAsync(w.MapId, MapLayerChange.AddLayer(MapLayerKind.Overlay, "Mine")));
    }

    [TestMethod]
    public async Task MapLayerEditor_OnALibraryMap_ChangesTheMapNotItsScenes()
    {
        var w = await SetupAsync();
        var image = await UploadAsync(200, 100);

        var layer = (await Portal<MapLayerEditor>().ExecuteAsync(w.MapId, MapLayerChange.AddLayer(MapLayerKind.Overlay, "Roof"))).Id;
        await Portal<MapLayerEditor>().ExecuteAsync(w.MapId, MapLayerChange.SetLayerVisible(layer, true));
        await Portal<MapLayerEditor>().ExecuteAsync(w.MapId, MapLayerChange.AddImage(layer, image, 2, 3));
        await Portal<MapLayerEditor>().ExecuteAsync(w.MapId, MapLayerChange.AddNote(Guid.Empty, 4, 4, "Trap here"));

        var map = await Services!.GetRequiredService<IMapDal>().GetMapAsync(w.MapId);
        Assert.IsTrue(map.Document.Layers.Single(l => l.Id == layer).VisibleToPlayers);
        var placed = map.Document.Images.Single(i => i.LayerId == layer);
        Assert.AreEqual(2.0, placed.Width, "its own size at 100 px a square");
        Assert.AreEqual(1.0, placed.Height);
        Assert.AreEqual("Trap here", map.Document.Notes.Single().Text);
        Assert.AreEqual(MapLayerKind.Gm, map.Document.Layers.Single(l => l.Id == map.Document.Notes.Single().LayerId).Kind, "notes go on a GM layer, made if missing");
        Assert.IsFalse((await DocAsync(w)).Layers.Any(l => l.Id == layer), "the scene made earlier keeps its own layers");

        var view = await Portal<LibraryMapView>().FetchAsync(w.MapId);
        Assert.AreEqual(1, view.Overlays!.Count);
        Assert.AreEqual(1, view.Notes!.Count);
        Assert.IsTrue(view.Layers!.Any(l => l.Name == "Roof" && l.Images == 1));
    }

    [TestMethod]
    public async Task MapLayerEditor_SomeoneElsesImage_Refused()
    {
        var w = await SetupAsync();
        SignIn(OtherGm, Roles.GameMaster);
        var theirs = await UploadAsync();
        SignInAsGm();
        var layer = (await Portal<MapLayerEditor>().ExecuteAsync(w.MapId, MapLayerChange.AddLayer(MapLayerKind.Overlay, "Roof"))).Id;

        var ex = await Assert.ThrowsAsync<DataPortalException>(() => Portal<MapLayerEditor>().ExecuteAsync(w.MapId, MapLayerChange.AddImage(layer, theirs, 0, 0)));
        Assert.IsInstanceOfType<Csla.Security.SecurityException>(ex.GetBaseException());
    }

    // ----- Reveal -----

    [TestMethod]
    public async Task LayerRevealer_HiddenLayer_RevealsItAndPublishesOnce()
    {
        var w = await SetupAsync();
        var layer = await AddLayerAsync(w, MapLayerKind.Overlay, "Secret room");
        var received = new List<MapUpdateMessage>();
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(w.TableId, received.Add))
        {
            Assert.IsTrue((await Portal<LayerRevealer>().ExecuteAsync(w.TableId, layer, true)).Changed);
            Assert.IsFalse((await Portal<LayerRevealer>().ExecuteAsync(w.TableId, layer, true)).Changed, "already revealed");
        }

        Assert.IsTrue((await DocAsync(w)).Layers.Single(l => l.Id == layer).VisibleToPlayers);
        Assert.AreEqual(1, received.Count, "once, for the change");
        Assert.AreEqual(MapUpdateKind.LayersChanged, received[0].Kind);
        Assert.AreEqual(w.SceneId, received[0].SceneId);
    }

    [TestMethod]
    public async Task SceneView_HiddenLayersArt_NotSentToPlayersAndRefused()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        var image = await UploadAsync();
        var layer = await AddLayerAsync(w, MapLayerKind.Overlay, "Secret room");
        await SceneChangeAsync(w, MapLayerChange.AddImage(layer, image, 3, 3));

        var hidden = await ViewAsync(w, Alice);
        var gm = await ViewAsync(w);
        Assert.AreEqual(0, hidden.Overlays!.Count);
        Assert.AreEqual(1, gm.Overlays!.Count, "the GM sees it, marked");
        Assert.IsTrue(gm.Overlays[0].HiddenFromPlayers);
        Assert.AreEqual(MapImageReadStatus.NotAllowed, await ReadImageAsPlayerAsync(image));

        await Portal<LayerRevealer>().ExecuteAsync(w.TableId, layer, true);

        var shown = await ViewAsync(w, Alice);
        Assert.AreEqual(1, shown.Overlays!.Count);
        Assert.AreEqual(MapImageService.UrlFor(image), shown.Overlays[0].Url);
        Assert.IsFalse(shown.Overlays[0].HiddenFromPlayers);
        Assert.AreEqual(MapImageReadStatus.Ok, await ReadImageAsPlayerAsync(image));
    }

    [TestMethod]
    public async Task TokenMover_WallOnAHiddenLayer_DoesntBlockUntilRevealed()
    {
        var w = await SetupAsync();
        var token = await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await PlaceAsync(w, w.Guard, 9.5, 5.5);
        var rubble = await AddLayerAsync(w, MapLayerKind.Overlay, "After the explosion");
        // A wall right across the map at x = 6, on the hidden layer
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 6.0, 0, 6, 10 }, WallKind.Wall, rubble);
        Assert.AreEqual(rubble, (await DocAsync(w)).Walls.Single().LayerId, "drawn on the chosen layer");

        var before = await ViewAsync(w, Alice);
        CollectionAssert.AreEqual(new[] { "Alia", "Guard" }, Names(before), "nothing hides the guard");
        Assert.IsFalse((await ViewAsync(w)).Walls!.Single().InPlay, "the GM sees it out of play");
        SignInAsPlayer(Alice);
        var through = await Portal<TokenMover>().ExecuteAsync(w.TableId, token, 8.5, 5.5);
        SignInAsGm();
        Assert.IsFalse(through.Blocked, "she walks through where the wall would be");
        Assert.AreEqual(8.5, through.X);

        await Portal<TokenMover>().ExecuteAsync(w.TableId, token, 2.5, 5.5);
        await Portal<LayerRevealer>().ExecuteAsync(w.TableId, rubble, true);

        CollectionAssert.AreEqual(new[] { "Alia" }, Names(await ViewAsync(w, Alice)), "the rubble hides the guard now");
        SignInAsPlayer(Alice);
        var blocked = await Portal<TokenMover>().ExecuteAsync(w.TableId, token, 8.5, 5.5);
        SignInAsGm();
        Assert.IsTrue(blocked.Blocked);
        Assert.IsTrue(blocked.X < 6);
    }

    [TestMethod]
    public async Task DoorSetter_DoorOnAHiddenLayer_NotThereForPlayers()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.AlicePc, 5.5, 5.5);
        var secret = await AddLayerAsync(w, MapLayerKind.Overlay, "Secret room");
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 6.0, 5, 6, 6 }, WallKind.Door, secret);
        var door = (await DocAsync(w)).Walls.Single().Id;

        Assert.AreEqual(0, (await ViewAsync(w, Alice)).Walls!.Count);
        SignInAsPlayer(Alice);
        var ex = await Assert.ThrowsAsync<DataPortalException>(() => Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Open));
        SignInAsGm();
        StringAssert.Contains(ex.GetBaseException().Message, WallMessages.DoorGone);

        await Portal<LayerRevealer>().ExecuteAsync(w.TableId, secret, true);
        Assert.AreEqual(1, (await ViewAsync(w, Alice)).Walls!.Count);
        SignInAsPlayer(Alice);
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Open);
        SignInAsGm();
        Assert.AreEqual(MapDoorState.Open, (await DocAsync(w)).Walls.Single().DoorState);
    }

    [TestMethod]
    public async Task SceneView_LightOnAHiddenLayer_LightsNothing()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await PlaceAsync(w, w.Guard, 9.5, 5.5);
        var lamps = await AddLayerAsync(w, MapLayerKind.Overlay, "Lamps lit");
        var scene = await SceneDal.GetSceneAsync(w.SceneId);
        scene.Document.AmbientLight = 0;
        scene.Document.Lights.Add(new MapLightDto { Id = Guid.NewGuid(), LayerId = lamps, Position = new MapPointDto { X = 9.5, Y = 5.5 }, BrightRadius = 1, DimRadius = 2 });
        await SceneDal.SaveSceneDocumentAsync(scene);

        var dark = await ViewAsync(w, Alice);
        CollectionAssert.AreEqual(new[] { "Alia" }, Names(dark), "the lamp's layer is out of play: dark by the guard");
        Assert.AreEqual(0, dark.Lights!.Count);

        await Portal<LayerRevealer>().ExecuteAsync(w.TableId, lamps, true);

        var lit = await ViewAsync(w, Alice);
        CollectionAssert.AreEqual(new[] { "Alia", "Guard" }, Names(lit));
        Assert.AreEqual(1, lit.Lights!.Count);
    }

    // ----- Object tokens -----

    [TestMethod]
    public async Task ObjectTokenEditor_FromAnItem_PlacedOnAnObjectsLayerAndChanged()
    {
        var w = await SetupAsync();
        var template = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate { Name = "Iron chest" });

        var id = (await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId,
            new ObjectTokenSpec { ItemTemplateId = template.Id, X = 4.5, Y = 4.5, SizeMeters = 1.2 })).TokenId;

        var token = (await SceneDal.GetTokenAsync(id))!;
        Assert.AreEqual(SceneTokenKind.Object, token.Kind);
        Assert.AreEqual("Iron chest", token.Name, "the item's name");
        Assert.AreEqual(template.Id, token.ItemTemplateId);
        Assert.AreEqual(1.2, token.SizeMeters);
        var layer = (await DocAsync(w)).Layers.Single(l => l.Id == token.LayerId);
        Assert.AreEqual(MapLayerKind.Objects, layer.Kind, "the scene's Objects layer, made for it");
        Assert.IsTrue(layer.VisibleToPlayers);

        // Changed: hidden on its own, renamed, a light
        var spec = ObjectTokenSpec.From((await ViewAsync(w)).Tokens!.Single(t => t.Id == id));
        spec.Name = "Chest";
        spec.Hidden = true;
        spec.LightBrightRadius = 1;
        spec.LightDimRadius = 3;
        await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, spec);
        token = (await SceneDal.GetTokenAsync(id))!;
        Assert.AreEqual("Chest", token.Name);
        Assert.IsTrue(token.Hidden);
        Assert.AreEqual(3.0, token.Light!.DimRadius);
        Assert.AreEqual(4.5, token.X, "it moves with the token mover, not here");
    }

    [TestMethod]
    public async Task SceneView_ObjectTokensHiddenOrOnAHiddenLayer_NotSentToPlayers()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        var ambush = await AddLayerAsync(w, MapLayerKind.Objects, "Ambush");
        await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, new ObjectTokenSpec { Name = "Chest", X = 4.5, Y = 5.5 });
        await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, new ObjectTokenSpec { Name = "Trap", X = 4.5, Y = 4.5, Hidden = true });
        await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, new ObjectTokenSpec { Name = "Barricade", X = 5.5, Y = 5.5, LayerId = ambush });

        CollectionAssert.AreEqual(new[] { "Alia", "Chest" }, Names(await ViewAsync(w, Alice)));
        var gm = await ViewAsync(w);
        CollectionAssert.AreEqual(new[] { "Alia", "Barricade", "Chest", "Trap" }, Names(gm));
        Assert.IsTrue(gm.Tokens!.Single(t => t.Name == "Barricade").HiddenFromPlayers, "its layer is hidden");

        await Portal<LayerRevealer>().ExecuteAsync(w.TableId, ambush, true);

        CollectionAssert.AreEqual(new[] { "Alia", "Barricade", "Chest" }, Names(await ViewAsync(w, Alice)));
    }

    [TestMethod]
    public async Task SceneView_ObjectTokenOutOfSight_NotSent()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 6.0, 0, 6, 10 }, WallKind.Wall);
        await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, new ObjectTokenSpec { Name = "Chest", X = 9.5, Y = 5.5 });

        CollectionAssert.AreEqual(new[] { "Alia" }, Names(await ViewAsync(w, Alice)), "behind the wall");
    }

    [TestMethod]
    public async Task SceneView_TorchObjectToken_LightsTheDark()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        var guard = await PlaceAsync(w, w.Guard, 9.5, 5.5);
        var scene = await SceneDal.GetSceneAsync(w.SceneId);
        scene.Document.AmbientLight = 0;
        await SceneDal.SaveSceneDocumentAsync(scene);
        Assert.IsFalse(Names(await ViewAsync(w, Alice)).Contains("Guard"));

        var torch = (await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId,
            new ObjectTokenSpec { Name = "Torch", X = 9.5, Y = 4.5, LightBrightRadius = 1, LightDimRadius = 2 })).TokenId;

        var lit = await ViewAsync(w, Alice);
        CollectionAssert.AreEqual(new[] { "Alia", "Guard", "Torch" }, Names(lit), "the torch lights the guard (and itself)");
        Assert.AreEqual(1, lit.Lights!.Count, "its glow");

        // Put out where it stands, then lit again
        var spec = ObjectTokenSpec.From((await ViewAsync(w)).Tokens!.Single(t => t.Id == torch));
        spec.LightBrightRadius = spec.LightDimRadius = 0;
        await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, spec);
        Assert.IsFalse(Names(await ViewAsync(w, Alice)).Contains("Guard"), "put out");
        spec.LightBrightRadius = 1;
        spec.LightDimRadius = 2;
        await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, spec);
        Assert.IsTrue(Names(await ViewAsync(w, Alice)).Contains("Guard"), "lit again");

        // Carried off: moving the torch moves its light
        await Portal<TokenMover>().ExecuteAsync(w.TableId, torch, 17.5, 1.5);
        Assert.IsFalse(Names(await ViewAsync(w, Alice)).Contains("Guard"), "dark by the guard again");
        _ = guard;
    }

    [TestMethod]
    public async Task ReadAsync_ObjectTokensPicture_PlayersOnlyWhileTheySeeTheToken()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        var image = await UploadAsync(100, 100);
        var id = (await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, new ObjectTokenSpec { Name = "Chest", X = 4.5, Y = 5.5, ImageId = image })).TokenId;

        Assert.AreEqual(MapImageService.UrlFor(image), (await ViewAsync(w, Alice)).Tokens!.Single(t => t.Id == id).ImageUrl);
        Assert.AreEqual(MapImageReadStatus.Ok, await ReadImageAsPlayerAsync(image));

        var spec = ObjectTokenSpec.From((await ViewAsync(w)).Tokens!.Single(t => t.Id == id));
        spec.Hidden = true;
        await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, spec);
        Assert.AreEqual(MapImageReadStatus.NotAllowed, await ReadImageAsPlayerAsync(image));
    }

    [TestMethod]
    public async Task SceneLayerEditor_DeleteLayer_TakesItsArtWallsAndObjectTokens()
    {
        var w = await SetupAsync();
        var image = await UploadAsync();
        var layer = await AddLayerAsync(w, MapLayerKind.Objects, "Camp");
        await SceneChangeAsync(w, MapLayerChange.AddImage(layer, image, 1, 1));
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 3.0, 3, 4, 3 }, WallKind.Object, layer);
        await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, new ObjectTokenSpec { Name = "Tent", X = 2.5, Y = 2.5, LayerId = layer });
        await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, new ObjectTokenSpec { Name = "Crate", X = 6.5, Y = 2.5 });

        await SceneChangeAsync(w, MapLayerChange.DeleteLayer(layer));

        var doc = await DocAsync(w);
        Assert.AreEqual(0, doc.Images.Count(i => i.LayerId == layer));
        Assert.AreEqual(0, doc.Walls.Count);
        CollectionAssert.AreEqual(new[] { "Crate" }, (await SceneDal.GetTokensAsync(w.SceneId)).Select(t => t.Name).ToArray());
    }

    // ----- GM notes -----

    [TestMethod]
    public async Task SceneView_GmNotes_NeverSentToPlayers()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.AlicePc, 2.5, 5.5);
        var noteId = await SceneChangeAsync(w, MapLayerChange.AddNote(Guid.Empty, 3, 5, "The floor gives way here"));
        await SceneChangeAsync(w, MapLayerChange.UpdateNote(noteId, 3.5, 5, "The floor gives way here (DC 12)"));

        var gm = await ViewAsync(w);
        Assert.AreEqual("The floor gives way here (DC 12)", gm.Notes!.Single().Text);
        Assert.AreEqual(3.5, gm.Notes!.Single().X);
        Assert.IsTrue(gm.Layers!.Any(l => l.Kind == MapLayerKind.Gm && l.Notes == 1));
        var alice = await ViewAsync(w, Alice);
        Assert.AreEqual(0, alice.Notes!.Count);
        Assert.AreEqual(0, alice.Layers!.Count, "players aren't sent the layers either (their names give things away)");
        var asParty = await Portal<SceneView>().FetchAsync(w.TableId, SceneView.ViewAsParty);
        Assert.AreEqual(0, asParty.Notes!.Count, "the GM seeing as the party sees none");

        await SceneChangeAsync(w, MapLayerChange.DeleteNote(noteId));
        Assert.AreEqual(0, (await ViewAsync(w)).Notes!.Count);
    }

    [TestMethod]
    public async Task ObjectTokenEditor_PictureSomeoneElseUploaded_KeptWhenHiddenButNotNewlyUsed()
    {
        var w = await SetupAsync();
        SignIn(OtherGm, Roles.GameMaster);
        var theirs = await UploadAsync(100, 100);
        var another = await UploadAsync(120, 100);
        SignInAsGm();
        // An object whose picture another GM uploaded (put there some other way)
        var token = await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = w.SceneId, Kind = SceneTokenKind.Object, Name = "Idol", ImageId = theirs, X = 3.5, Y = 3.5 });

        var spec = ObjectTokenSpec.From((await ViewAsync(w)).Tokens!.Single(t => t.Id == token.Id));
        spec.Hidden = true;
        spec.Name = "Cursed idol";
        await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, spec);

        var stored = (await SceneDal.GetTokenAsync(token.Id))!;
        Assert.IsTrue(stored.Hidden);
        Assert.AreEqual("Cursed idol", stored.Name);
        Assert.AreEqual(theirs, stored.ImageId, "its picture stays");
        spec.ImageId = another;
        var ex = await Assert.ThrowsAsync<DataPortalException>(() => Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, spec));
        Assert.IsInstanceOfType<Csla.Security.SecurityException>(ex.GetBaseException(), "a new picture must be one the GM may use");
    }

    [TestMethod]
    public async Task SceneLayerEditor_ChangesOnlyTheGmSees_NotPublishedToTheTable()
    {
        var w = await SetupAsync();
        var image = await UploadAsync();
        var received = new List<MapUpdateMessage>();
        Guid layer;
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(w.TableId, received.Add))
        {
            layer = await AddLayerAsync(w, MapLayerKind.Overlay, "Secret room");
            await SceneChangeAsync(w, MapLayerChange.RenameLayer(layer, "Vault"));
            await SceneChangeAsync(w, MapLayerChange.AddImage(layer, image, 2, 2));
            var note = await Portal<SceneLayerEditor>().ExecuteAsync(w.TableId, w.SceneId, MapLayerChange.AddNote(Guid.Empty, 3, 3, "Trap"));
            Assert.IsFalse(note.Published);
            Assert.AreEqual(0, received.Count, "a hidden layer, its art, a rename and a note change nothing players see");

            var reveal = await Portal<SceneLayerEditor>().ExecuteAsync(w.TableId, w.SceneId, MapLayerChange.SetLayerVisible(layer, true));
            Assert.IsTrue(reveal.Published);
            await SceneChangeAsync(w, MapLayerChange.UpdateImage((await DocAsync(w)).Images.Single(i => i.LayerId == layer).Id, layer, 4, 4, 3, 2, 0));
        }
        Assert.AreEqual(2, received.Count, "the reveal, and art players see moved");
        Assert.IsTrue(received.All(m => m.Kind == MapUpdateKind.LayersChanged));
    }

    [TestMethod]
    public async Task SetVisibleAsync_SceneGone_SaysTheMapIsGone()
    {
        var w = await SetupAsync();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => SceneLayerReveal.SetVisibleAsync(SceneDal, w.SceneId + 1000, Guid.NewGuid(), true));
        Assert.AreEqual(LayerMessages.SceneGone, ex.Message);
    }

    // A rectangle region at (5, 0)-(7, 10) on the scene with one trigger, written straight into the
    // document (as an older or imported one could be, past the editor's checks)
    private async Task<(Guid Region, Guid Trigger)> StoreRegionAsync(World w, MapRegionTriggerDto trigger)
    {
        var scene = await SceneDal.GetSceneAsync(w.SceneId);
        var region = new MapRegionDto
        {
            Id = Guid.NewGuid(), LayerId = Guid.Empty, Name = "Band", Shape = MapRegionShape.Rectangle,
            Points = [new MapPointDto { X = 5, Y = 0 }, new MapPointDto { X = 7, Y = 10 }],
            Triggers = [trigger]
        };
        scene.Document.Regions.Add(region);
        await SceneDal.SaveSceneDocumentAsync(scene);
        return (region.Id, trigger.Id);
    }

    [TestMethod]
    public async Task TriggerFirer_HidesALayerThatCantBeHidden_TellsTheGm()
    {
        var w = await SetupAsync();
        var background = (await DocAsync(w)).Layers.Single(l => l.Kind == MapLayerKind.Background).Id;
        var roof = await AddLayerAsync(w, MapLayerKind.Overlay, "Roof");
        var (region, trigger) = await StoreRegionAsync(w, new MapRegionTriggerDto
        {
            Id = Guid.NewGuid(), When = MapTriggerWhen.Manual, Armed = true, HideLayerId = background, RevealLayerId = roof
        });

        var fired = await Portal<TriggerFirer>().ExecuteAsync(w.TableId, region, trigger);

        StringAssert.Contains(fired.Done, LayerMessages.NotForTriggers);
        StringAssert.Contains(fired.Done, "revealed the layer Roof", "the other layer is still done");
        Assert.IsTrue((await DocAsync(w)).Layers.Single(l => l.Id == background).VisibleToPlayers, "the background stays");
    }

    [TestMethod]
    public async Task SceneRegionEditor_TriggerOnALayerThatCantBeRevealed_DropsIt()
    {
        var w = await SetupAsync();
        var doc = await DocAsync(w);
        var background = doc.Layers.Single(l => l.Kind == MapLayerKind.Background).Id;
        var roof = await AddLayerAsync(w, MapLayerKind.Overlay, "Roof");
        var id = (await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionShape.Circle, new[] { 5.0, 5 }, 2.0)).RegionId;
        var region = (await DocAsync(w)).Regions.Single(r => r.Id == id);
        region.Triggers = [new MapRegionTriggerDto { Id = Guid.NewGuid(), When = MapTriggerWhen.Manual, HideLayerId = background, RevealLayerId = roof }];

        await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionJson.Serialize(region));

        var stored = (await DocAsync(w)).Regions.Single(r => r.Id == id).Triggers.Single();
        Assert.IsNull(stored.HideLayerId, "the background isn't revealed or hidden");
        Assert.AreEqual(roof, stored.RevealLayerId);
    }

    [TestMethod]
    public async Task SceneLayerEditor_DeleteLayer_ClearsTriggersPointingAtItAndPublishesRegions()
    {
        var w = await SetupAsync();
        var vault = await AddLayerAsync(w, MapLayerKind.Overlay, "Vault");
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 9.0, 4, 9, 5 }, WallKind.Door, vault);
        var door = (await DocAsync(w)).Walls.Single().Id;
        await StoreRegionAsync(w, new MapRegionTriggerDto
        {
            Id = Guid.NewGuid(), When = MapTriggerWhen.Manual, RevealLayerId = vault, HideLayerId = vault, DoorId = door
        });
        var received = new List<MapUpdateMessage>();
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(w.TableId, received.Add))
            await SceneChangeAsync(w, MapLayerChange.DeleteLayer(vault));

        var trigger = (await DocAsync(w)).Regions.Single().Triggers.Single();
        Assert.IsNull(trigger.RevealLayerId);
        Assert.IsNull(trigger.HideLayerId);
        Assert.IsNull(trigger.DoorId, "its door went with the layer");
        Assert.IsTrue(received.Any(m => m.Kind == MapUpdateKind.RegionsChanged), "the GM's region editor fetches again");
    }

    [TestMethod]
    public void NpcMaySee_ObjectOnAHiddenOrGmLayer_No()
    {
        var doc = new MapDocumentDto();
        var hidden = new MapLayerDto { Id = Guid.NewGuid(), Kind = MapLayerKind.Objects, VisibleToPlayers = false };
        var gm = new MapLayerDto { Id = Guid.NewGuid(), Kind = MapLayerKind.Gm, VisibleToPlayers = false };
        var shown = new MapLayerDto { Id = Guid.NewGuid(), Kind = MapLayerKind.Objects, VisibleToPlayers = true };
        doc.Layers.AddRange([hidden, gm, shown]);
        SceneTokenDto Object(Guid layer) => new() { Id = Guid.NewGuid(), Kind = SceneTokenKind.Object, Name = "Crate", LayerId = layer };

        Assert.IsFalse(SceneVisibility.NpcMaySee(Object(hidden.Id), doc), "out of play for everybody");
        Assert.IsFalse(SceneVisibility.NpcMaySee(Object(gm.Id), doc));
        Assert.IsTrue(SceneVisibility.NpcMaySee(Object(shown.Id), doc));
    }

    [TestMethod]
    public void PlanMove_RegionOnAHiddenLayer_DoesntTriggerUntilRevealed()
    {
        var doc = new MapDocumentDto();
        doc.Grid.WidthSquares = 20;
        doc.Grid.HeightSquares = 10;
        var ambush = new MapLayerDto { Id = Guid.NewGuid(), Name = "Ambush", Kind = MapLayerKind.Overlay, VisibleToPlayers = false };
        doc.Layers.Add(ambush);
        doc.Regions.Add(new MapRegionDto
        {
            Id = Guid.NewGuid(), LayerId = ambush.Id, Name = "Tripwire", Shape = MapRegionShape.Rectangle,
            Points = [new MapPointDto { X = 5, Y = 0 }, new MapPointDto { X = 7, Y = 10 }],
            Triggers = [new MapRegionTriggerDto { Id = Guid.NewGuid(), When = MapTriggerWhen.TokenEnters }]
        });
        var token = new SceneTokenDto
        {
            Id = Guid.NewGuid(), Kind = SceneTokenKind.Character, CharacterId = 1, X = 2.5, Y = 5.5,
            Character = new SceneTokenCharacterDto { Name = "Alia" }
        };

        Assert.AreEqual(0, RegionTriggers.PlanMove(doc, token, 2.5, 5.5, 9.5, 5.5, stops: true).Hits.Count, "out of play: nothing fires");
        ambush.VisibleToPlayers = true;
        Assert.AreEqual(1, RegionTriggers.PlanMove(doc, token, 2.5, 5.5, 9.5, 5.5, stops: true).Hits.Count, "revealed: it fires");
    }

    [TestMethod]
    public async Task MapLayers_InPlay_OnlyHiddenOverlayAndObjectLayersAreOut()
    {
        var doc = new MapDocumentDto();
        MapLayerDto Layer(MapLayerKind kind, bool visible)
        {
            var layer = new MapLayerDto { Id = Guid.NewGuid(), Kind = kind, VisibleToPlayers = visible };
            doc.Layers.Add(layer);
            return layer;
        }
        Assert.IsFalse(MapLayers.InPlay(Layer(MapLayerKind.Overlay, false)));
        Assert.IsFalse(MapLayers.InPlay(Layer(MapLayerKind.Objects, false)));
        Assert.IsTrue(MapLayers.InPlay(Layer(MapLayerKind.Overlay, true)));
        Assert.IsTrue(MapLayers.InPlay(Layer(MapLayerKind.Walls, false)), "the Walls layer is never drawn; its walls count");
        Assert.IsTrue(MapLayers.InPlay(Layer(MapLayerKind.Gm, false)), "a GM layer's trap regions work");
        Assert.IsTrue(MapLayers.InPlay(doc, Guid.NewGuid()), "a layer the document doesn't have");
        Assert.IsTrue(MapLayers.InPlay(doc, null));
        var gm = Layer(MapLayerKind.Gm, false);
        Assert.IsFalse(MapLayers.ArtShownToPlayers(doc, gm.Id));
        Assert.IsFalse(MapLayers.ObjectShownToPlayers(doc, gm.Id));
        Assert.IsFalse(MapLayers.DoorShownToPlayers(doc, gm.Id));
    }
}
