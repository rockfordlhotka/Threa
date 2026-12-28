using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Map;
using GameMechanics.Player;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Battle map stage 4 (design/BATTLE_MAP.md "Universal VTT"): reading a Universal VTT file and
/// importing it as a new map or into one (re-import keeps what was added in Threa).
/// </summary>
[TestClass]
public class UniversalVttTests : TestBase
{
    private const int Gm = 10, OtherGm = 11, Player = 12;

    protected override void ConfigureAdditionalServices(IServiceCollection services) => services.AddGameMechanics();

    private IMapDal MapDal => Services!.GetRequiredService<IMapDal>();
    private MapImportService Import => Services!.GetRequiredService<MapImportService>();
    private IDataPortal<MapEdit> MapPortal => Services!.GetRequiredService<IDataPortal<MapEdit>>();

    private void Init() => InitServices(seedData: false);

    // A file as the exporters write it: an origin off zero, two walls, an object, a closed door,
    // an open portal (window), a light, ambient light and a PNG
    private static string File(int imageWidth = 400, int imageHeight = 300, string? imagePrefix = null, bool withGeometry = true)
    {
        var png = Convert.ToBase64String(MapImageHeaderTests.Png(imageWidth, imageHeight));
        object geometry = withGeometry
            ? new
            {
                line_of_sight = new[] { new[] { P(1, 1), P(5, 1), P(5, 4) } },
                objects_line_of_sight = new[] { new[] { P(2, 2), P(3, 2), P(3, 3), P(2, 3), P(2, 2) } },
                portals = new object[]
                {
                    new { position = P(3, 1), bounds = new[] { P(2.5, 1), P(3.5, 1) }, rotation = 0, closed = true, freestanding = false },
                    new { position = P(5, 2), bounds = new[] { P(5, 1.5), P(5, 2.5) }, rotation = 0, closed = false, freestanding = false }
                },
                lights = new[] { new { position = P(4, 3), range = 6.0, intensity = 1.0, color = "ffff8800", shadows = true } }
            }
            : new { line_of_sight = Array.Empty<object>(), objects_line_of_sight = Array.Empty<object>(), portals = Array.Empty<object>(), lights = Array.Empty<object>() };
        var json = JsonSerializer.Serialize(new
        {
            format = 0.3,
            resolution = new { map_origin = P(1, 0.5), map_size = new { x = 4, y = 3 }, pixels_per_grid = 100 },
            environment = new { baked_lighting = true, ambient_light = "80ffffff" },
            image = (imagePrefix ?? "") + png,
            some_tool_extension = new { anything = 1 }
        });
        // Merge the geometry sections in at the top level
        var doc = JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<string, JsonElement>>(json)!;
        foreach (var p in JsonSerializer.SerializeToElement(geometry).EnumerateObject())
            doc[p.Name] = p.Value;
        return JsonSerializer.Serialize(doc);
    }

    private static object P(double x, double y) => new { x, y };

    private static Stream StreamOf(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text));

    // ----- Reading -----

    [TestMethod]
    public async Task ParseAsync_FullFile_ReadsEverySection()
    {
        var map = await UniversalVtt.ParseAsync(StreamOf(File()));

        Assert.AreEqual(new UvttPoint(1, 0.5), map.Origin);
        Assert.AreEqual(4, map.WidthSquares);
        Assert.AreEqual(3, map.HeightSquares);
        Assert.AreEqual(100, map.PixelsPerGrid);
        Assert.AreEqual(1, map.Walls.Count);
        Assert.AreEqual(3, map.Walls[0].Count);
        Assert.AreEqual(1, map.ObjectWalls.Count);
        Assert.AreEqual(2, map.Portals.Count);
        Assert.IsTrue(map.Portals[0].Closed);
        Assert.IsFalse(map.Portals[1].Closed);
        Assert.AreEqual(1, map.Lights.Count);
        Assert.IsTrue(map.BakedLighting);
        Assert.AreEqual("80ffffff", map.AmbientLight);
        Assert.IsNotNull(MapImageHeader.Read(new MemoryStream(map.Image)));
    }

    [TestMethod]
    public async Task ParseAsync_DataUrlImage_IsRead()
    {
        var map = await UniversalVtt.ParseAsync(StreamOf(File(imagePrefix: "data:image/png;base64,")));
        Assert.AreEqual(MapImageHeader.Png, MapImageHeader.Read(new MemoryStream(map.Image))!.ContentType);
    }

    [TestMethod]
    [DataRow("not json at all", "isn't a Universal VTT")]
    [DataRow("{\"image\":\"AAAA\"}", "no grid")]
    [DataRow("{\"resolution\":{\"map_size\":{\"x\":4,\"y\":3},\"pixels_per_grid\":100}}", "no image")]
    [DataRow("{\"resolution\":{\"map_size\":{\"x\":4,\"y\":3}},\"image\":\"AAAA\"}", "incomplete")]
    [DataRow("{\"resolution\":{\"map_size\":{\"x\":4,\"y\":3},\"pixels_per_grid\":100},\"image\":\"not base64!\"}", "can't be read")]
    public async Task ParseAsync_BadFile_SaysWhy(string text, string reason)
    {
        var ex = await Assert.ThrowsAsync<UniversalVttFormatException>(() => UniversalVtt.ParseAsync(StreamOf(text)));
        StringAssert.Contains(ex.Message, reason);
    }

    [TestMethod]
    [DataRow("ffffffff", 1.0)]
    [DataRow("ff000000", 0.0)]
    [DataRow("80ffffff", 0.502)]
    [DataRow("ffffff", 1.0)]
    public void AmbientFromHex_Color_GivesLevel(string color, double expected)
    {
        Assert.AreEqual(expected, UniversalVtt.AmbientFromHex(color)!.Value, 0.001);
    }

    [TestMethod]
    [DataRow("ffff8800", "#FF8800")]
    [DataRow("#80112233", "#112233")]
    [DataRow("nonsense", null)]
    public void CssColor_FileColor_IsRrggbb(string color, string? expected)
    {
        Assert.AreEqual(expected, UniversalVtt.CssColor(color));
    }

    // ----- Putting it on a document -----

    [TestMethod]
    public async Task ApplyTo_NewDocument_PutsGridImageWallsDoorsLights()
    {
        var file = await UniversalVtt.ParseAsync(StreamOf(File()));
        var doc = MapEdit.NewDocument();

        var summary = UniversalVtt.ApplyTo(doc, file, imageId: 7, imageWidthPixels: 400, imageHeightPixels: 300, merged: false);

        Assert.AreEqual(4, doc.Grid.WidthSquares);
        Assert.AreEqual(3, doc.Grid.HeightSquares);
        Assert.AreEqual(100, doc.Grid.PixelsPerSquare);
        Assert.AreEqual(1.5, doc.Grid.MetersPerSquare);
        var background = doc.Images.Single();
        Assert.AreEqual(7, background.ImageId);
        Assert.AreEqual(4, background.Width);
        Assert.AreEqual(3, background.Height);

        Assert.AreEqual(2, summary.Walls);
        Assert.AreEqual(4, summary.ObjectWalls);
        Assert.AreEqual(1, summary.Doors);
        Assert.AreEqual(1, summary.Windows);
        Assert.AreEqual(1, summary.Lights);
        Assert.IsTrue(doc.Walls.All(w => w.Imported));

        // The origin (1, 0.5) is taken off
        var first = doc.Walls.First(w => !w.IsObject && w.Door == MapDoorKind.None && w.Sight == MapWallRestriction.Normal);
        Assert.AreEqual(0, first.A.X);
        Assert.AreEqual(0.5, first.A.Y);
        Assert.AreEqual(4, first.B.X);

        var door = doc.Walls.Single(w => w.Door == MapDoorKind.Door);
        Assert.AreEqual(MapDoorState.Closed, door.DoorState);
        var window = doc.Walls.Single(w => w.Sight == MapWallRestriction.None);
        Assert.AreEqual(MapWallRestriction.Normal, window.Move);
        Assert.AreEqual(MapWallRestriction.None, window.Light);

        var light = doc.Lights.Single();
        Assert.AreEqual(3, light.Position.X);
        Assert.AreEqual(2.5, light.Position.Y);
        Assert.AreEqual(6, light.DimRadius);
        Assert.AreEqual(3, light.BrightRadius);
        Assert.AreEqual("#FF8800", light.Color);
        Assert.IsTrue(doc.BakedLighting);
        Assert.AreEqual(0.502, doc.AmbientLight, 0.001);

        // Walls and lights each sit on a layer of their own kind
        Assert.AreEqual(MapLayerKind.Walls, doc.Layers.Single(l => l.Id == door.LayerId).Kind);
        Assert.AreEqual(MapLayerKind.Lights, doc.Layers.Single(l => l.Id == light.LayerId).Kind);
    }

    [TestMethod]
    public async Task ApplyTo_ReImport_ReplacesImportedKeepsThreaAdditions()
    {
        var file = await UniversalVtt.ParseAsync(StreamOf(File()));
        var doc = MapEdit.NewDocument();
        UniversalVtt.ApplyTo(doc, file, 7, 400, 300, merged: false);
        doc.Grid.MetersPerSquare = 3;
        var mine = new MapWallDto { Id = Guid.NewGuid(), LayerId = doc.Layers[0].Id, A = new() { X = 0, Y = 0 }, B = new() { X = 1, Y = 0 }, Door = MapDoorKind.Secret };
        doc.Walls.Add(mine);
        doc.Regions.Add(new MapRegionDto { Id = Guid.NewGuid(), Name = "Pit" });
        var layersBefore = doc.Layers.Count;

        var summary = UniversalVtt.ApplyTo(doc, file, 8, 400, 300, merged: true);

        Assert.IsTrue(summary.Merged);
        Assert.AreEqual(8, summary.ReplacedWalls);
        Assert.AreEqual(1, summary.ReplacedLights);
        Assert.AreEqual(9, doc.Walls.Count, "8 imported again + the secret door drawn in Threa");
        Assert.IsTrue(doc.Walls.Contains(mine));
        Assert.AreEqual(1, doc.Regions.Count);
        Assert.AreEqual(8, doc.Images.Single().ImageId, "the new image replaces the old background");
        Assert.AreEqual(3, doc.Grid.MetersPerSquare, "the scale set in Threa is kept");
        Assert.AreEqual(layersBefore, doc.Layers.Count, "no duplicate layers");
        StringAssert.Contains(summary.Describe(), "what was added in Threa is kept");
    }

    [TestMethod]
    public async Task ApplyTo_ReImport_KeepsGmEditsOnImportedWalls()
    {
        var file = await UniversalVtt.ParseAsync(StreamOf(File()));
        var doc = MapEdit.NewDocument();
        UniversalVtt.ApplyTo(doc, file, 7, 400, 300, merged: false);
        var door = doc.Walls.Single(w => w.Door == MapDoorKind.Door);
        door.Door = MapDoorKind.Secret;
        door.DoorState = MapDoorState.Locked;
        var crate = doc.Walls.First(w => w.IsObject);
        crate.Cover = MapWallCover.Half;
        crate.Move = MapWallRestriction.None;

        UniversalVtt.ApplyTo(doc, file, 8, 400, 300, merged: true);

        var doorAgain = doc.Walls.Single(w => w.Id == door.Id);
        Assert.AreEqual(MapDoorKind.Secret, doorAgain.Door);
        Assert.AreEqual(MapDoorState.Locked, doorAgain.DoorState);
        var crateAgain = doc.Walls.Single(w => w.Id == crate.Id);
        Assert.AreEqual(MapWallCover.Half, crateAgain.Cover);
        Assert.AreEqual(MapWallRestriction.None, crateAgain.Move);
        Assert.AreEqual(8, doc.Walls.Count);
        Assert.AreEqual(8, doc.Walls.Select(w => w.Id).Distinct().Count());
    }

    [TestMethod]
    public async Task ApplyTo_ReImport_ReplacesImportedRegionsAndKeepsTheRest()
    {
        // A Foundry scene put regions on the map; a Universal VTT file replaces the image and the
        // grid, so the imported regions go too and the ones drawn in Threa stay
        var file = await UniversalVtt.ParseAsync(StreamOf(File()));
        var doc = MapEdit.NewDocument();
        UniversalVtt.ApplyTo(doc, file, 7, 400, 300, merged: false);
        var imported = new MapRegionDto { Id = Guid.NewGuid(), Name = "Mud", Shape = MapRegionShape.Circle, Points = { new() { X = 1, Y = 1 } }, Radius = 2, Imported = true };
        var mine = new MapRegionDto { Id = Guid.NewGuid(), Name = "GM's pit", Shape = MapRegionShape.Circle, Points = { new() { X = 3, Y = 3 } }, Radius = 1 };
        doc.Regions.Add(imported);
        doc.Regions.Add(mine);
        // A trigger naming a region that is simply gone (not one that was removed) is left alone
        var unknownRegionId = Guid.NewGuid();
        mine.Triggers.Add(new MapRegionTriggerDto { MoveToRegionId = unknownRegionId });
        mine.Triggers.Add(new MapRegionTriggerDto { MoveToRegionId = imported.Id });
        imported.Triggers.Add(new MapRegionTriggerDto { MoveToRegionId = mine.Id });

        var summary = UniversalVtt.ApplyTo(doc, file, 8, 400, 300, merged: true);

        Assert.AreEqual(1, doc.Regions.Count);
        Assert.IsTrue(doc.Regions.Contains(mine));
        Assert.IsFalse(doc.Regions.Contains(imported));
        Assert.AreEqual(1, summary.ReplacedRegions);
        Assert.AreEqual(unknownRegionId, mine.Triggers[0].MoveToRegionId, "a trigger naming a region that is simply gone is left alone");
        Assert.IsNull(mine.Triggers[1].MoveToRegionId, "a trigger naming the removed imported region is cleared");
        StringAssert.Contains(summary.Describe(), "Replaced 8 imported walls and 1 imported light and 1 imported region; what was added in Threa is kept.");

        Assert.AreEqual(0, doc.Regions.Count(r => r.Imported));
    }

    [TestMethod]
    public async Task ApplyTo_MergedWithoutRegions_SaysOnlyWallsAndLights()
    {
        var file = await UniversalVtt.ParseAsync(StreamOf(File()));
        var doc = MapEdit.NewDocument();
        UniversalVtt.ApplyTo(doc, file, 7, 400, 300, merged: false);

        var summary = UniversalVtt.ApplyTo(doc, file, 8, 400, 300, merged: true);

        Assert.AreEqual(0, summary.ReplacedRegions);
        StringAssert.Contains(summary.Describe(), "Replaced 8 imported walls and 1 imported light; what was added in Threa is kept.");
    }

    [TestMethod]
    public async Task ApplyTo_NoGeometry_SaysToDrawWalls()
    {
        var file = await UniversalVtt.ParseAsync(StreamOf(File(withGeometry: false)));
        var doc = MapEdit.NewDocument();

        var summary = UniversalVtt.ApplyTo(doc, file, 7, 400, 300, merged: false);

        Assert.AreEqual(0, doc.Walls.Count);
        Assert.AreEqual(1, doc.Layers.Count, "no empty Walls or Lights layer");
        StringAssert.Contains(summary.Describe(), "draw them in Threa");
    }

    // ----- The import service -----

    [TestMethod]
    public async Task ImportAsync_NewMap_IsTheGmsWithItsImage()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        var result = await Import.ImportAsync(StreamOf(File()), null, "Chirfa level 1");
        Assert.IsTrue((await MapDal.GetMapAsync(result.MapId!.Value)).Document.GridFromFile);

        Assert.IsTrue(result.Success, result.Error);
        var stored = await MapDal.GetMapAsync(result.MapId!.Value);
        Assert.AreEqual(Gm, stored.OwnerPlayerId);
        Assert.AreEqual("Chirfa level 1", stored.Name);
        Assert.AreEqual(8, stored.Document.Walls.Count);
        var map = await MapPortal.FetchAsync(result.MapId.Value);
        Assert.AreEqual(400, map.BackgroundPixelWidth);
        Assert.IsTrue(map.SizeFitsImage);
    }

    [TestMethod]
    public async Task ImportAsync_IntoMap_KeepsWallsDrawnInThreaAndBumpsVersion()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);
        var first = await Import.ImportAsync(StreamOf(File()), null, "Keep");
        var stored = await MapDal.GetMapAsync(first.MapId!.Value);
        stored.Document.Walls.Add(new MapWallDto { Id = Guid.NewGuid(), A = new() { X = 0, Y = 0 }, B = new() { X = 1, Y = 1 } });
        await MapDal.SaveMapAsync(stored);
        var version = stored.Version;

        var again = await Import.ImportAsync(StreamOf(File(500, 300)), first.MapId, null);

        Assert.IsTrue(again.Success, again.Error);
        var after = await MapDal.GetMapAsync(first.MapId.Value);
        Assert.AreEqual(9, after.Document.Walls.Count);
        Assert.AreEqual(1, after.Document.Walls.Count(w => !w.Imported));
        Assert.AreEqual(version + 1, after.Version);
        Assert.AreEqual(5, after.Document.Images.Single().Width, "the new image's size");
    }

    [TestMethod]
    public async Task ImportAsync_Player_IsRefused()
    {
        Init();
        SignIn(Player, Roles.Player);
        var result = await Import.ImportAsync(StreamOf(File()), null, "Nope");
        Assert.AreEqual(MapImportService.NotAllowedMessage, result.Error);
    }

    [TestMethod]
    public async Task ImportAsync_IntoAnotherGmsMap_IsRefused()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);
        var mine = await Import.ImportAsync(StreamOf(File()), null, "Mine");

        SignIn(OtherGm, Roles.GameMaster);
        var result = await Import.ImportAsync(StreamOf(File()), mine.MapId, null);

        Assert.AreEqual(MapImportService.NotYourMapMessage, result.Error);
        Assert.AreEqual(Gm, (await MapDal.GetMapAsync(mine.MapId!.Value)).OwnerPlayerId);
    }

    [TestMethod]
    public async Task ImportAsync_IntoDeletedMap_StoresNoImage()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);
        var map = await Import.ImportAsync(StreamOf(File()), null, "Gone");
        await MapDal.DeleteMapAsync(map.MapId!.Value);

        var result = await Import.ImportAsync(StreamOf(File(640, 480)), map.MapId, null);

        // A GM is told they can't change it (as for a map that isn't theirs); an administrator that it's gone
        Assert.AreEqual(MapImportService.NotYourMapMessage, result.Error);
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(MapImageHeaderTests.Png(640, 480)));
        Assert.IsNull(await Services!.GetRequiredService<IMapImageDal>().GetInfoByHashAsync(hash, Gm));
    }

    [TestMethod]
    public async Task ImportAsync_BadFile_SaysWhyAndStoresNothing()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);
        var result = await Import.ImportAsync(StreamOf("{\"nope\":1}"), null, "Bad");
        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Error, "no grid");
        Assert.AreEqual(0, (await MapDal.GetMapsByOwnerAsync(Gm)).Count);
    }

    [TestMethod]
    public async Task ImportAsync_FileTooLarge_IsRefused()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);
        // Past the cap before the JSON even ends
        var bytes = new byte[UniversalVtt.MaxFileBytes + 1024];
        Array.Fill(bytes, (byte)'A');
        "{\"image\":\""u8.ToArray().CopyTo(bytes, 0);
        var big = new MemoryStream(bytes);

        var result = await Import.ImportAsync(big, null, "Big");

        Assert.AreEqual(MapImportService.TooLargeMessage, result.Error);
    }

    [TestMethod]
    public async Task ParseAsync_RealInkarnateExport_HasImageAndGridOnly()
    {
        // A real Inkarnate export (Chirfa level 1, 2026-12-06): set THREA_UVTT_SAMPLE to its path
        var path = Environment.GetEnvironmentVariable("THREA_UVTT_SAMPLE");
        if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path))
            Assert.Inconclusive("Set THREA_UVTT_SAMPLE to an Inkarnate .dd2vtt export to run this.");
        await using var stream = System.IO.File.OpenRead(path);

        var map = await UniversalVtt.ParseAsync(stream);

        Assert.AreEqual(40, map.WidthSquares);
        Assert.AreEqual(100, map.PixelsPerGrid);
        Assert.AreEqual(0, map.Walls.Count);
        var header = MapImageHeader.Read(new MemoryStream(map.Image))!;
        Assert.AreEqual(MapImageHeader.WebP, header.ContentType);
        Assert.AreEqual(4000, header.Width);
    }
}
