using System.Text;
using System.Text.Json;
using Csla;
using GameMechanics.Map;
using GameMechanics.Player;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// The Foundry VTT scene importer (design/BATTLE_MAP.md "Foundry VTT scene JSON"): reading a
/// scene export (v9, v12 and v14 forms) and importing it as a new map or into one (a re-import
/// keeps what the GM set on the imported walls, lights and regions; Threa-drawn ones stay).
/// </summary>
[TestClass]
public class FoundrySceneTests : TestBase
{
    private const int Gm = 20, OtherGm = 21, Player = 22;

    protected override void ConfigureAdditionalServices(IServiceCollection services) => services.AddGameMechanics();

    private IMapDal MapDal => Services!.GetRequiredService<IMapDal>();
    private MapImportService Import => Services!.GetRequiredService<MapImportService>();
    private IMapImageDal ImageDal => Services!.GetRequiredService<IMapImageDal>();
    private IDataPortal<MapEdit> MapPortal => Services!.GetRequiredService<IDataPortal<MapEdit>>();

    private void Init() => InitServices(seedData: false);

    private static Stream StreamOf(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text));

    // A v12-style scene: 36 × 29 squares at 100 px, padding 0.25, one wall along the bottom edge
    // of the image, a light, a rectangle region and a PNG at twice the scene's resolution
    private static string Scene(string? extra = null, object? overrides = null)
    {
        var doc = new Dictionary<string, object?>
        {
            ["name"] = "Ground Floor",
            ["width"] = 3600,
            ["height"] = 2900,
            ["padding"] = 0.25,
            ["grid"] = new { type = 1, size = 100, distance = 5, units = "ft" },
            ["walls"] = new object[] { new { c = new[] { 900, 3700, 4500, 3700 }, move = 1, sight = 20, light = 20, dir = 0, door = 0, ds = 0 } },
            ["lights"] = new object[] { new { x = 1900, y = 2250, rotation = 0, walls = true, hidden = false, config = new { dim = 10, bright = 5, angle = 0, color = "ff8800" } } },
            ["regions"] = new object[] { new { name = "Mud", shapes = new object[] { new { type = "rectangle", x = 900, y = 800, width = 500, height = 300, rotation = 0 } } } },
            ["background"] = new { src = "scenes/ground/ground floor.webp" },
            ["environment"] = new { darknessLevel = 0.25, globalLight = new { enabled = true } }
        };
        if (overrides != null)
        {
            foreach (var property in JsonSerializer.SerializeToElement(overrides).EnumerateObject())
                doc[property.Name] = property.Value.ValueKind == JsonValueKind.Undefined ? null : property.Value.Deserialize<object>();
        }
        if (extra != null)
            doc["extra"] = extra;
        return JsonSerializer.Serialize(doc);
    }

    private static FoundryScene Parse(string text) => FoundryScene.ParseAsync(StreamOf(text)).GetAwaiter().GetResult();

    private static MapDocumentDto Apply(FoundryScene scene, int imageId = 7, int width = 7200, int height = 5800, bool hasImage = true, bool merged = false)
    {
        var doc = MapEdit.NewDocument();
        FoundryScene.ApplyTo(doc, scene, imageId, width, height, hasImage, merged);
        return doc;
    }

    // ----- Reading: the three versions -----

    [TestMethod]
    public async Task ParseAsync_V12Form_ReadsGridShiftDarkness()
    {
        var scene = await FoundryScene.ParseAsync(StreamOf(Scene()));

        Assert.AreEqual("Ground Floor", scene.Name);
        Assert.AreEqual(1, scene.GridType);
        Assert.AreEqual(100, scene.GridSize);
        Assert.AreEqual(5, scene.GridDistance);
        Assert.AreEqual("ft", scene.GridUnits);
        Assert.AreEqual(0.25, scene.Padding);
        Assert.AreEqual(3600, scene.Width);
        Assert.AreEqual(2900, scene.Height);
        Assert.AreEqual(0.25, scene.Darkness);
        Assert.IsTrue(scene.GlobalLight);
        Assert.AreEqual("ground floor.webp", scene.ImageName);
        Assert.AreEqual(1, scene.Walls.Count);
        Assert.AreEqual(1, scene.Lights.Count);
        Assert.AreEqual(1, scene.Regions.Count);
    }

    [TestMethod]
    public async Task ParseAsync_V9Form_ReadsFlatGridKeysAndImg()
    {
        var scene = Parse("{\"name\":\"Old\",\"width\":1000,\"height\":1000,\"grid\":50,\"gridType\":1,\"gridDistance\":5,\"gridUnits\":\"ft\",\"shiftX\":10,\"shiftY\":-20,\"darkness\":0.5,\"globalLight\":false,\"img\":\"scenes/old/map.png\",\"walls\":[],\"lights\":[]}");

        Assert.AreEqual(50, scene.GridSize);
        Assert.AreEqual(10, scene.ShiftX);
        Assert.AreEqual(-20, scene.ShiftY);
        Assert.AreEqual(0.5, scene.Darkness);
        Assert.IsFalse(scene.GlobalLight);
        Assert.AreEqual("map.png", scene.ImageName);
        Assert.AreEqual(0.25, scene.Padding, "the default padding");
    }

    [TestMethod]
    public async Task ParseAsync_V14Form_ReadsLevelsAndPicksInitialLevel()
    {
        var scene = Parse("""
            {"name":"Tower","width":2000,"height":2000,"grid":{"type":1,"size":100,"distance":5,"units":"ft"},
             "initialLevel":"l2","levels":[{"_id":"l1","name":"Ground","background":{"src":"a/ground.webp"}},{"_id":"l2","name":"Upper","background":{"src":"a/upper.webp"}}],
             "walls":[{"c":[0,0,100,0],"levels":["l1"]},{"c":[0,100,100,100],"levels":[]},{"c":[0,200,100,200],"levels":["l2","l3"]}],
             "lights":[{"x":50,"y":50,"levels":["l2"],"config":{"dim":10}},{"x":60,"y":60,"levels":["l1"],"config":{"dim":10}}],
             "regions":[{"name":"R","levels":["l1"],"shapes":[{"type":"circle","x":0,"y":0,"radius":50}]}],
             "tokens":[1,2],"tiles":[],"drawings":[],"notes":[],"sounds":[]}
            """);

        Assert.AreEqual("l2", scene.Level.Id);
        Assert.AreEqual("Upper", scene.Level.Name);
        Assert.AreEqual("upper.webp", scene.ImageName);
        Assert.AreEqual(2, scene.Levels.Count);
        Assert.AreEqual(2, scene.Walls.Count, "the every-level wall and the l2/l3 one stay, the l1 one goes");
        Assert.AreEqual(1, scene.Lights.Count);
        Assert.AreEqual(0, scene.Regions.Count);
        Assert.AreEqual(1, scene.LevelFilteredWalls);
        Assert.AreEqual(1, scene.LevelFilteredLights);
        Assert.AreEqual(1, scene.LevelFilteredRegions);
        Assert.AreEqual(2, scene.TokenCount);
    }

    [TestMethod]
    public async Task ParseAsync_SingleLevel_KeepsEverythingWithoutFiltering()
    {
        var scene = Parse("""
            {"width":1000,"height":1000,"grid":{"size":100},"levels":[{"_id":"only","name":"One"}],
             "walls":[{"c":[0,0,100,0],"levels":["other"]},{"c":[0,100,100,100]}],"lights":[]}
            """);

        Assert.AreEqual(1, scene.Levels.Count);
        Assert.AreEqual(2, scene.Walls.Count, "one level means no level filter");
        Assert.AreEqual(0, scene.LevelFilteredWalls);
    }

    [TestMethod]
    public async Task ParseAsync_MissingAndWrongKinds_AreLeftOutNotThrown()
    {
        var scene = Parse("""
            {"name":null,"width":1000,"height":1000,"grid":{"size":100,"type":null,"distance":"5","units":7},
             "padding":"0.5","shiftX":"20","darkness":"0.25",
             "walls":[{"c":[0,0,100,0]},{"c":"nope"},{"c":[0,0,100]},{"c":[0,0,100,100],"move":null,"sight":"10","light":true,"dir":"1","door":2,"ds":"2"},null,5],
             "lights":[{"x":10,"y":10,"config":{"dim":"10","bright":5,"color":7,"walls":null}},{"x":"20","y":30},null],
             "regions":[{"name":3,"shapes":[{"type":"rectangle","x":0,"y":0,"width":100,"height":100},{"type":"ring","x":0,"y":0,"radius":10},{"type":"rectangle","x":0,"y":0,"width":0,"height":0}]},null],
             "tokens":null,"tiles":{},"drawings":[1],"notes":"x","sounds":[]}
            """);

        Assert.AreEqual("ft", scene.GridUnits, "a wrong-kind units stays the default");
        Assert.AreEqual(5, scene.GridDistance, "a numeric string distance reads");
        Assert.AreEqual(0.5, scene.Padding);
        Assert.AreEqual(20, scene.ShiftX);
        Assert.AreEqual(0.25, scene.Darkness);
        Assert.AreEqual(2, scene.Walls.Count, "the malformed walls are left out");
        Assert.AreEqual(1, scene.Lights.Count);
        Assert.AreEqual(1, scene.Regions.Count);
        Assert.AreEqual(1, scene.DrawingCount);
        Assert.AreEqual(0, scene.SoundCount);
    }

    [TestMethod]
    [DataRow("not json at all")]
    [DataRow("[]")]
    [DataRow("{\"walls\":[]}")]
    [DataRow("{\"walls\":[],\"width\":0,\"height\":100}")]
    [DataRow("{\"walls\":[],\"width\":100,\"height\":-5}")]
    [DataRow("{\"walls\":{},\"width\":100,\"height\":100}")]
    public async Task ParseAsync_BadFile_SaysItIsNotAScene(string text)
    {
        var ex = await Assert.ThrowsAsync<FoundrySceneFormatException>(() => FoundryScene.ParseAsync(StreamOf(text)));
        StringAssert.Contains(ex.Message, "isn't a Foundry VTT scene");
    }

    [TestMethod]
    [DataRow("{\"walls\":[],\"width\":100,\"height\":100,\"grid\":\"abc\"}")]
    [DataRow("{\"walls\":[],\"width\":100,\"height\":100,\"grid\":{\"size\":0}}")]
    [DataRow("{\"walls\":[],\"width\":100,\"height\":100,\"grid\":{\"size\":-5}}")]
    public async Task ParseAsync_NoGridSize_SaysSo(string text)
    {
        var ex = await Assert.ThrowsAsync<FoundrySceneFormatException>(() => FoundryScene.ParseAsync(StreamOf(text)));
        StringAssert.Contains(ex.Message, "no grid size");
    }

    [TestMethod]
    public async Task ParseAsync_InvalidSurrogateNumberStrings_AreMissing()
    {
        // A lone surrogate makes JsonElement.GetString throw; every read goes through one safe read
        // that counts such a value as missing
        var scene = Parse("""
            {"width":1000,"height":1000,"padding":"\ud800","grid":{"size":100,"distance":"\ud800","units":"\ud800"},
             "walls":[],
             "lights":[{"x":10,"y":10,"config":{"dim":5,"color":"\ud800"}}],
             "regions":[{"name":"\ud800","shapes":[{"type":"\ud800","x":0,"y":0,"width":100,"height":100}]}]}
            """);

        Assert.AreEqual(0.25, scene.Padding, "the invalid surrogate counts as missing, never thrown");
        Assert.AreEqual(5, scene.GridDistance);
        Assert.AreEqual("ft", scene.GridUnits);
        Assert.AreEqual(1, scene.Lights.Count);
        Assert.IsNull(scene.Lights[0].Color);
        Assert.AreEqual(1, scene.Regions.Count, "an unknown kind is left out, not thrown for");
    }

    [TestMethod]
    public async Task ParseAsync_TrailingCommas_AreAllowed()
    {
        var scene = Parse("{\"width\":1000,\"height\":1000,\"grid\":{\"size\":100},\"walls\":[],\"lights\":[],}");
        Assert.AreEqual(1000, scene.Width);
    }

    // ----- Coordinates: padding, shift, scale, grid kind, units -----

    [TestMethod]
    public async Task ApplyTo_CheckedImage_NumbersLineUp()
    {
        // The checked example: 3600 × 2900, padding 0.25, size 100, no shift: sceneX 900, sceneY 800;
        // the wall [900, 3700, 4500, 3700] is the bottom edge of the image
        var doc = Apply(Parse(Scene()));

        Assert.AreEqual(36, doc.Grid.WidthSquares);
        Assert.AreEqual(29, doc.Grid.HeightSquares);
        Assert.AreEqual(200, doc.Grid.PixelsPerSquare, 1e-6, "the image is twice the scene's resolution");
        Assert.AreEqual(0, doc.Grid.OffsetX);
        Assert.AreEqual(0, doc.Grid.OffsetY);
        Assert.AreEqual(1.5, doc.Grid.MetersPerSquare, "5 ft is 1.5 m");
        var wall = doc.Walls.Single();
        Assert.AreEqual(0, wall.A.X, 1e-6);
        Assert.AreEqual(29, wall.A.Y, 1e-6);
        Assert.AreEqual(36, wall.B.X, 1e-6);
        Assert.AreEqual(29, wall.B.Y, 1e-6);
        var background = doc.Images.Single();
        Assert.AreEqual(0, background.X);
        Assert.AreEqual(0, background.Y);
        Assert.AreEqual(36, background.Width);
        Assert.AreEqual(29, background.Height);
        Assert.AreEqual(0.75, doc.AmbientLight, 1e-6, "1 - 0.25");
    }

    [TestMethod]
    public async Task ApplyTo_Shift_PlacesTheImageAtMinusTheOffset()
    {
        // The image is placed at (-OX / size, -OY / size): with a shift of 30 the grid corner is
        // 0.3 squares into the image, so the image starts at (-0.3, -0.3)
        var doc = Apply(Parse(Scene(overrides: new { shiftX = 30, shiftY = 30 })), width: 3600, height: 2900);
        var background = doc.Images.Single();
        Assert.AreEqual(-0.3, background.X, 1e-6);
        Assert.AreEqual(-0.3, background.Y, 1e-6);
        Assert.AreEqual(36, background.Width, 1e-6);
        Assert.AreEqual(29, background.Height, 1e-6);
    }

    [TestMethod]
    [DataRow(30, 30)]
    [DataRow(-30, -30)]
    [DataRow(60, -40)]
    [DataRow(50, 50)]
    public async Task ApplyTo_Shift_MovesTheGridCorner(double shift, double expectedOX)
    {
        // The first grid line inside the image (or the corner just outside it when that is at most
        // half a square away); the shift moves the scene and the grid together, so the wall at the
        // image's bottom edge stays at map y 29
        var doc = Apply(Parse(Scene(overrides: new { shiftX = shift, shiftY = shift })), width: 3600, height: 2900);
        Assert.AreEqual(expectedOX, doc.Grid.OffsetX, 1e-6);
        Assert.AreEqual(expectedOX, doc.Grid.OffsetY, 1e-6);
        var wall = doc.Walls.Single();
        Assert.AreEqual((900 - (900 - shift) - expectedOX) / 100, wall.A.X, 1e-6);
        Assert.AreEqual((3700 - (800 - shift) - expectedOX) / 100, wall.A.Y, 1e-6);
    }

    [TestMethod]
    public async Task ApplyTo_Padding_IsFoundrysOwnArithmetic()
    {
        // Foundry pads by multiplying with the inverse of the grid size, not by dividing: at width
        // 4200, size 150 and padding 0.25 that is 1050 * (1 / 150) = 7.000000000000001, so it pads
        // 8 squares (1200 px). Dividing would give exactly 7 and put everything half a square off
        var scene = Parse("""
            {"width":4200,"height":4200,"padding":0.25,"grid":{"size":150},
             "walls":[{"c":[0,0,4200,0]}]}
            """);
        var doc = Apply(scene, width: 4200, height: 4200);

        var wall = doc.Walls.Single();
        Assert.AreEqual(-8, wall.A.X, 1e-6, "the scene's own origin is 8 squares in from the image's left edge");
        Assert.AreEqual(-8, wall.A.Y, 1e-6, "and 8 squares down from its top, the same on the height");
        Assert.AreEqual(20, wall.B.X, 1e-6);
        Assert.AreEqual(28, doc.Grid.WidthSquares);
    }

    [TestMethod]
    public async Task ApplyTo_ImageAtTwiceTheResolution_ScalesTheGrid()
    {
        var doc = Apply(Parse(Scene()), imageId: 7, width: 7200, height: 5800);

        Assert.AreEqual(200, doc.Grid.PixelsPerSquare, 1e-6);
        Assert.AreEqual(0, doc.Grid.OffsetX, 1e-6);
        var background = doc.Images.Single();
        Assert.AreEqual(36, background.Width, 1e-6, "the placement stays in squares");
        Assert.AreEqual(29, background.Height, 1e-6);
        var wall = doc.Walls.Single();
        Assert.AreEqual(0, wall.A.X, 1e-6, "the wall's map coordinates do not change");
        Assert.AreEqual(29, wall.A.Y, 1e-6);
    }

    [TestMethod]
    public async Task ApplyTo_Gridless_HasNoGridAndNoOffset()
    {
        var doc = Apply(Parse(Scene(overrides: new { grid = new { type = 0, size = 100, distance = 5, units = "ft" } })));

        Assert.AreEqual(MapGridKind.None, doc.Grid.Kind);
        Assert.AreEqual(0, doc.Grid.OffsetX);
        Assert.AreEqual(0, doc.Grid.OffsetY);
        Assert.AreEqual(36, doc.Grid.WidthSquares);
        Assert.AreEqual(29, doc.Grid.HeightSquares);
    }

    [TestMethod]
    public async Task ApplyTo_Hex_HasNoGridAndTheSummarySaysSo()
    {
        var scene = Parse(Scene(overrides: new { grid = new { type = 2, size = 100, distance = 5, units = "ft" } }));
        var doc = Apply(scene);

        Assert.AreEqual(MapGridKind.None, doc.Grid.Kind);
        StringAssert.Contains(FoundryScene.ApplyTo(MapEdit.NewDocument(), scene, 7, 7200, 5800, true, false).Describe(),
            "Threa has no hex grid: the map has none. Check that the walls line up with the image.");
    }

    [TestMethod]
    [DataRow("ft", 5, 1.5)]
    [DataRow("feet", 5, 1.5)]
    [DataRow("foot", 1, 0.3)]
    [DataRow("m", 1, 1.0)]
    [DataRow("meters", 2, 2.0)]
    [DataRow("metre", 1, 1.0)]
    [DataRow("yd", 5, 4.5)]
    [DataRow("yards", 1, 0.9)]
    [DataRow("mi", 1, 1.5)]
    [DataRow("miles", 1, 1.5)]
    [DataRow("mi", 0.5, 750.0)]
    [DataRow("km", 1, 1000.0)]
    [DataRow("FT", 5, 1.5)]
    [DataRow("ft.", 5, 1.5)]
    [DataRow(" parsec ", 5, 1.5)]
    [DataRow("ft", 0.01, 1.5)]
    public async Task ApplyTo_GridUnits_SetMetersPerSquare(string units, double distance, double expected)
    {
        var scene = Parse(Scene(overrides: new { grid = new { type = 1, size = 100, distance, units } }));
        var doc = Apply(scene);
        Assert.AreEqual(expected, doc.Grid.MetersPerSquare, 1e-6);
    }

    [TestMethod]
    public async Task ApplyTo_IntoExistingMap_KeepsItsMetersPerSquare()
    {
        var scene = Parse(Scene(overrides: new { grid = new { type = 1, size = 100, distance = 1, units = "m" } }));
        var doc = MapEdit.NewDocument();
        doc.Grid.MetersPerSquare = 3;
        FoundryScene.ApplyTo(doc, scene, 7, 3600, 2900, true, merged: true);
        Assert.AreEqual(3, doc.Grid.MetersPerSquare);
    }

    // ----- Walls -----

    private static MapDocumentDto WallsDoc(string wallsJson, string grid = "{\"size\":100}")
    {
        var scene = Parse($"{{\"width\":1000,\"height\":1000,\"grid\":{grid},\"walls\":[{wallsJson}]}}");
        return Apply(scene, width: 1000, height: 1000);
    }

    [TestMethod]
    public async Task ApplyTo_WallMoveSightLight_MapToThreaRestrictions()
    {
        var doc = WallsDoc("""
            {"c":[0,0,100,0],"move":0,"sight":10,"light":20},
            {"c":[100,0,200,0],"move":1,"sight":20,"light":0},
            {"c":[200,0,300,0],"move":2,"sight":30,"light":40},
            {"c":[300,0,400,0],"move":1,"sight":0,"light":0}
            """);

        Assert.AreEqual(MapWallRestriction.None, doc.Walls[0].Move, "move 0 blocks nothing");
        Assert.AreEqual(MapWallRestriction.Limited, doc.Walls[0].Sight);
        Assert.AreEqual(MapWallRestriction.Normal, doc.Walls[0].Light);
        Assert.AreEqual(MapWallRestriction.Normal, doc.Walls[1].Move);
        Assert.AreEqual(MapWallRestriction.Normal, doc.Walls[1].Sight, "sight 20 is solid");
        Assert.AreEqual(MapWallRestriction.None, doc.Walls[1].Light, "light 0 lets light through");
        Assert.AreEqual(MapWallRestriction.Normal, doc.Walls[2].Sight, "sight 30 is solid, seen through from close by");
        Assert.AreEqual(MapWallRestriction.Normal, doc.Walls[2].Light);
        var window = doc.Walls[3];
        Assert.AreEqual(MapWallRestriction.Normal, window.Move, "a window blocks movement");
        Assert.AreEqual(MapWallRestriction.None, window.Sight, "a window lets sight through");
        Assert.AreEqual(MapWallRestriction.None, window.Light, "a window lets light through");
    }

    [TestMethod]
    public async Task ApplyTo_ZeroLengthWalls_AreLeftOut()
    {
        var doc = WallsDoc("""{"c":[100,100,100,100],"move":1},{"c":[200,200,300,200]}""");
        Assert.AreEqual(1, doc.Walls.Count);
    }

    [TestMethod]
    public async Task ApplyTo_WallMissingKeys_DefaultToSolid()
    {
        var doc = WallsDoc("""{"c":[0,0,100,0]}""");
        var wall = doc.Walls.Single();
        Assert.AreEqual(MapWallRestriction.Normal, wall.Move);
        Assert.AreEqual(MapWallRestriction.Normal, wall.Sight, "a wall with no sight key is solid");
        Assert.AreEqual(MapWallRestriction.Normal, wall.Light);
        Assert.AreEqual(MapWallDirection.Both, wall.Direction);
        Assert.AreEqual(MapDoorKind.None, wall.Door);
    }

    [TestMethod]
    public async Task ApplyTo_WallDirectionsAndDoors_MapToThreaKinds()
    {
        var doc = WallsDoc("""
            {"c":[0,0,100,0],"dir":1},
            {"c":[100,0,200,0],"dir":2},
            {"c":[200,0,300,0],"door":1,"ds":1},
            {"c":[300,0,400,0],"door":1},
            {"c":[400,0,500,0],"door":2,"ds":2}
            """);

        Assert.AreEqual(MapWallDirection.Left, doc.Walls[0].Direction);
        Assert.AreEqual(MapWallDirection.Right, doc.Walls[1].Direction);
        Assert.AreEqual(MapDoorKind.Door, doc.Walls[2].Door);
        Assert.AreEqual(MapDoorState.Open, doc.Walls[2].DoorState);
        Assert.AreEqual(MapDoorKind.Door, doc.Walls[3].Door);
        Assert.AreEqual(MapDoorState.Closed, doc.Walls[3].DoorState, "a door with no state is closed");
        Assert.AreEqual(MapDoorKind.Secret, doc.Walls[4].Door);
        Assert.AreEqual(MapDoorState.Locked, doc.Walls[4].DoorState);
    }

    [TestMethod]
    public async Task ApplyTo_Window_KeepsTheFilesLightRestriction()
    {
        var doc = WallsDoc("""
            {"c":[0,0,100,0],"move":1,"sight":0,"light":20},
            {"c":[100,0,200,0],"move":1,"sight":0,"light":10}
            """);

        Assert.AreEqual(MapWallRestriction.Normal, doc.Walls[0].Move, "a window blocks movement");
        Assert.AreEqual(MapWallRestriction.None, doc.Walls[0].Sight, "a window lets sight through");
        Assert.AreEqual(MapWallRestriction.Normal, doc.Walls[0].Light, "the file's light restriction stays");
        Assert.AreEqual(MapWallRestriction.Limited, doc.Walls[1].Light);
    }

    [TestMethod]
    public async Task ApplyTo_WallDirectionOutsideZeroToTwo_IsBoth()
    {
        var doc = WallsDoc("""
            {"c":[0,0,100,0],"dir":5},
            {"c":[100,0,200,0],"dir":-1}
            """);

        Assert.AreEqual(MapWallDirection.Both, doc.Walls[0].Direction, "a dir outside 0..2 is both ways");
        Assert.AreEqual(MapWallDirection.Both, doc.Walls[1].Direction);
    }

    [TestMethod]
    public async Task ApplyTo_SoundOnlyAndProximityWalls_AreCounted()
    {
        var scene = Parse("""
            {"width":1000,"height":1000,"grid":{"size":100},
             "walls":[{"c":[0,0,100,0],"move":0,"sight":0,"light":0},
                      {"c":[100,0,200,0],"sight":40},
                      {"c":[200,0,300,0],"sight":30,"door":1}]}
            """);
        var doc = Apply(scene, width: 1000, height: 1000);

        Assert.AreEqual(2, doc.Walls.Count, "the sound-only wall is left out");
        Assert.AreEqual(1, scene.SoundOnlyWalls);
        Assert.AreEqual(1, scene.ProximityWalls, "the sight-40 wall, the door one is not a proximity wall");
        var text = FoundryScene.ApplyTo(MapEdit.NewDocument(), scene, 7, 1000, 1000, true, false).Describe();
        StringAssert.Contains(text, "1 sound-only wall");
        StringAssert.Contains(text, "1 wall that is seen through from close by came in as solid");
    }

    // ----- Lights -----

    private static MapDocumentDto LightsDoc(string lightsJson, string grid = "{\"size\":100,\"distance\":5,\"units\":\"ft\"}")
    {
        var scene = Parse($"{{\"width\":1000,\"height\":1000,\"padding\":0,\"grid\":{grid},\"walls\":[],\"lights\":[{lightsJson}]}}");
        return Apply(scene, width: 1000, height: 1000);
    }

    [TestMethod]
    public async Task ApplyTo_LightRadii_AreInSquaresOfTheGridDistance()
    {
        var doc = LightsDoc("""{"x":1000,"y":1450,"config":{"dim":10,"bright":5}}""");
        var light = doc.Lights.Single();
        Assert.AreEqual(2, light.DimRadius, 1e-6, "10 px at 5 px a square");
        Assert.AreEqual(1, light.BrightRadius, 1e-6);
        Assert.AreEqual(10, light.Position.X, 1e-6);
        Assert.AreEqual(14.5, light.Position.Y, 1e-6);
    }

    [TestMethod]
    public async Task ApplyTo_LightDim_IsNeverSmallerThanBright()
    {
        var doc = LightsDoc("""{"x":0,"y":0,"config":{"dim":3,"bright":6}}""");
        var light = doc.Lights.Single();
        Assert.AreEqual(1.2, light.DimRadius, 1e-6);
        Assert.AreEqual(1.2, light.BrightRadius, 1e-6);
    }

    [TestMethod]
    public async Task ApplyTo_LightsWithNegativeOrZeroRadius_AreLeftOut()
    {
        var scene = Parse("""
            {"width":1000,"height":1000,"grid":{"size":100,"distance":5},
             "walls":[],
             "lights":[{"x":0,"y":0,"config":{"dim":10,"negative":true}},
                       {"x":100,"y":0,"config":{"dim":10,"luminosity":-1}},
                       {"x":200,"y":0,"config":{"dim":0,"bright":0}}]}
            """);
        var doc = Apply(scene, width: 1000, height: 1000);
        Assert.AreEqual(0, doc.Lights.Count);
        Assert.AreEqual(2, scene.DarknessSources);
        var text = FoundryScene.ApplyTo(MapEdit.NewDocument(), scene, 7, 1000, 1000, true, false).Describe();
        StringAssert.Contains(text, "2 darkness sources");
    }

    [TestMethod]
    public async Task ApplyTo_LightConeAndColor_MapToThrea()
    {
        var doc = LightsDoc("""
            {"x":0,"y":0,"rotation":90,"config":{"dim":10,"angle":90,"color":"ff0000"}},
            {"x":100,"y":0,"rotation":45,"config":{"dim":10,"angle":0}},
            {"x":200,"y":0,"config":{"dim":10,"color":"zzz"}},
            {"x":300,"y":0,"config":{"dim":10,"color":"#00ff00"}}
            """);

        var cone = doc.Lights[0];
        Assert.AreEqual(90, cone.Angle, 1e-6);
        Assert.AreEqual(270, cone.Rotation, 1e-6, "Foundry's 0 points down, Threa's up");
        Assert.AreEqual("#FF0000", cone.Color);
        Assert.AreEqual(360, doc.Lights[1].Angle, 1e-6, "a full light has no cone");
        Assert.AreEqual(0, doc.Lights[1].Rotation, 1e-6);
        Assert.AreEqual("#FFFFFF", doc.Lights[2].Color, "an unusable colour is white");
        Assert.AreEqual("#00FF00", doc.Lights[3].Color);
    }

    [TestMethod]
    public async Task ApplyTo_LightHiddenWallsAndAnimation_SetOnBlockedAndFlicker()
    {
        var doc = LightsDoc("""
            {"x":0,"y":0,"hidden":true,"walls":false,"config":{"dim":10}},
            {"x":100,"y":0,"config":{"dim":10,"animation":{"type":"torch"}}},
            {"x":200,"y":0,"config":{"dim":10,"animation":{"type":"ghost"}}},
            {"x":300,"y":0,"config":{"dim":10,"walls":false}}
            """);

        Assert.IsFalse(doc.Lights[0].On, "a hidden light is off");
        Assert.IsFalse(doc.Lights[0].BlockedByWalls, "the light's own walls flag is read");
        Assert.IsTrue(doc.Lights[1].Flicker, "a torch flickers");
        Assert.IsFalse(doc.Lights[2].Flicker);
        Assert.IsTrue(doc.Lights[1].BlockedByWalls, "the default blocks on walls");
        Assert.IsTrue(doc.Lights[3].BlockedByWalls, "a walls flag in the config is not the light's");
    }

    // ----- Regions -----

    private static MapDocumentDto RegionsDoc(string regionsJson)
    {
        var scene = Parse($"{{\"width\":1000,\"height\":1000,\"padding\":0,\"grid\":{{\"size\":100}},\"walls\":[],\"regions\":[{regionsJson}]}}");
        return Apply(scene, width: 1000, height: 1000);
    }

    // The GM sets the only region's terrain, as the region editor does
    private static void SetTerrain(MapDocumentDto doc, MapTerrain terrain)
    {
        var region = doc.Regions.Single();
        MapRegionChanges.Update(doc, new MapRegionDto { Id = region.Id, Name = region.Name, Notes = region.Notes, Terrain = terrain, Triggers = region.Triggers }, isScene: false);
    }

    private static object[] WalkCost(double? walk) => [new { type = "modifyMovementCost", system = new { difficulties = new { walk } } }];

    private static FoundryImportSummary ReImport(MapDocumentDto doc, FoundryScene scene) =>
        FoundryScene.ApplyTo(doc, scene, 7, 7200, 5800, true, merged: true);

    // The Scene() map with its Mud region carrying these behaviors, for the terrain re-import tests
    private static FoundryScene MudScene(object? behaviors) => Parse(Scene(overrides: new
    {
        regions = new object[] { new { name = "Mud", shapes = new object[] { new { type = "rectangle", x = 900, y = 800, width = 500, height = 300 } }, behaviors } }
    }));

    [TestMethod]
    public async Task ApplyTo_RegionShapes_MapToThreaShapes()
    {
        var doc = RegionsDoc("""
            {"name":"Mud","shapes":[{"type":"rectangle","x":100,"y":200,"width":500,"height":300}]},
            {"name":"Pit","shapes":[{"type":"circle","x":500,"y":500,"radius":250}]},
            {"name":"Pond","shapes":[{"type":"ellipse","x":500,"y":500,"radiusX":200,"radiusY":200}]},
            {"name":"Lake","shapes":[{"type":"ellipse","x":500,"y":500,"radiusX":200,"radiusY":100}]},
            {"name":"Field","shapes":[{"type":"polygon","points":[100,100,300,100,300,300]}]}
            """);

        var mud = doc.Regions.Single(r => r.Name == "Mud");
        Assert.AreEqual(MapRegionShape.Rectangle, mud.Shape);
        Assert.AreEqual(2, mud.Points.Count);
        Assert.AreEqual(1, mud.Points[0].X, 1e-6);
        Assert.AreEqual(2, mud.Points[0].Y, 1e-6);
        Assert.AreEqual(6, mud.Points[1].X, 1e-6);
        Assert.AreEqual(5, mud.Points[1].Y, 1e-6);

        var pit = doc.Regions.Single(r => r.Name == "Pit");
        Assert.AreEqual(MapRegionShape.Circle, pit.Shape);
        Assert.AreEqual(5, pit.Points[0].X, 1e-6);
        Assert.AreEqual(5, pit.Points[0].Y, 1e-6);
        Assert.AreEqual(2.5, pit.Radius, 1e-6);

        var pond = doc.Regions.Single(r => r.Name == "Pond");
        Assert.AreEqual(MapRegionShape.Circle, pond.Shape, "an ellipse with equal radii is a circle");

        var lake = doc.Regions.Single(r => r.Name == "Lake");
        Assert.AreEqual(MapRegionShape.Polygon, lake.Shape);
        Assert.AreEqual(32, lake.Points.Count, "32 corners");

        var field = doc.Regions.Single(r => r.Name == "Field");
        Assert.AreEqual(MapRegionShape.Polygon, field.Shape);
        Assert.AreEqual(3, field.Points.Count);
    }

    [TestMethod]
    public async Task ApplyTo_RegionRectangleAnchorAndRotation_PlaceTheCorners()
    {
        var doc = RegionsDoc("""
            {"name":"Anchored","shapes":[{"type":"rectangle","x":350,"y":350,"anchorX":0.5,"anchorY":0.5,"width":500,"height":300}]},
            {"name":"Turned","shapes":[{"type":"rectangle","x":100,"y":200,"width":500,"height":300,"rotation":90}]}
            """);

        var anchored = doc.Regions.Single(r => r.Name == "Anchored");
        Assert.AreEqual(MapRegionShape.Rectangle, anchored.Shape);
        Assert.AreEqual(1, anchored.Points[0].X, 1e-6, "the anchor is the centre, the corners are where the unanchored one's are");
        Assert.AreEqual(2, anchored.Points[0].Y, 1e-6);
        Assert.AreEqual(6, anchored.Points[1].X, 1e-6);
        Assert.AreEqual(5, anchored.Points[1].Y, 1e-6);

        var turned = doc.Regions.Single(r => r.Name == "Turned");
        Assert.AreEqual(MapRegionShape.Polygon, turned.Shape, "a turned rectangle is a polygon");
        Assert.AreEqual(4, turned.Points.Count);
        Assert.AreEqual(5, turned.Points[0].X, 1e-6, "the corner (100, 200) turned 90° about the centre (350, 350)");
        Assert.AreEqual(1, turned.Points[0].Y, 1e-6);
    }

    [TestMethod]
    public async Task ApplyTo_RegionHolesAndUnknownKinds_AreLeftOutAndCounted()
    {
        var scene = Parse("""
            {"width":1000,"height":1000,"grid":{"size":100},
             "walls":[],
             "regions":[{"name":"R","shapes":[{"type":"rectangle","x":0,"y":0,"width":100,"height":100,"hole":true},
                                              {"type":"ring","x":0,"y":0,"radius":10},
                                              {"type":"rectangle","x":400,"y":400,"width":100,"height":100}]}]}
            """);
        var doc = Apply(scene, width: 1000, height: 1000);

        Assert.AreEqual(1, doc.Regions.Count);
        Assert.AreEqual(2, scene.RegionShapes, "the ring and the hole are left out and counted");

        // A shape the map refuses (no area) is counted as left out too
        var refused = Parse("""{"width":1000,"height":1000,"padding":0,"grid":{"size":100},"walls":[],"regions":[{"name":"R","shapes":[{"type":"rectangle","x":100,"y":100,"width":0,"height":0}]}]}""");
        var refusedDoc = Apply(refused, width: 1000, height: 1000);
        Assert.AreEqual(0, refusedDoc.Regions.Count);
        StringAssert.Contains(FoundryScene.ApplyTo(MapEdit.NewDocument(), refused, 7, 1000, 1000, true, false).Describe(), "1 region shape");
        var text = FoundryScene.ApplyTo(MapEdit.NewDocument(), scene, 7, 1000, 1000, true, false).Describe();
        StringAssert.Contains(text, "2 region shapes");
    }

    [TestMethod]
    public async Task ApplyTo_RegionsPastTheMap_AreCutOffAtItsEdge()
    {
        // The map is 10 × 10 squares (1000 px at a 100 px grid, no padding)
        var doc = RegionsDoc("""
            {"name":"HalfOff","shapes":[{"type":"circle","x":-50,"y":500,"radius":200}]},
            {"name":"MiddleOn","shapes":[{"type":"circle","x":50,"y":500,"radius":200}]},
            {"name":"Corner","shapes":[{"type":"polygon","points":[-200,-100,300,-100,300,200,-200,200]}]},
            {"name":"Slope","shapes":[{"type":"polygon","points":[-200,300,200,300,200,700]}]},
            {"name":"Far","shapes":[{"type":"circle","x":5000,"y":5000,"radius":100}]},
            {"name":"Nowhere","shapes":[{"type":"polygon","points":[3000,3000,3500,3000,3500,3500]}]}
            """);

        Assert.AreEqual(4, doc.Regions.Count, "the two shapes that never reach the map are left out");
        var halfOff = doc.Regions.Single(r => r.Name == "HalfOff");
        Assert.AreEqual(MapRegionShape.Polygon, halfOff.Shape, "a circle whose middle is off the map is cut into a polygon");
        Assert.AreEqual(1.5, halfOff.Points.Max(p => p.X), 1e-6);
        var middleOn = doc.Regions.Single(r => r.Name == "MiddleOn");
        Assert.AreEqual(MapRegionShape.Circle, middleOn.Shape);
        Assert.AreEqual(2, middleOn.Radius, 1e-6);
        var corner = doc.Regions.Single(r => r.Name == "Corner");
        CollectionAssert.AreEquivalent(new[] { (0d, 0d), (3d, 0d), (3d, 2d), (0d, 2d) }, corner.Points.Select(p => (p.X, p.Y)).ToList());
        // The sloping side runs from (-2, 3) to (2, 7) and is cut where it crosses the edge, not bent
        var slope = doc.Regions.Single(r => r.Name == "Slope");
        CollectionAssert.AreEquivalent(new[] { (0d, 3d), (2d, 3d), (2d, 7d), (0d, 5d) }, slope.Points.Select(p => (p.X, p.Y)).ToList());

        foreach (var region in doc.Regions)
        {
            var (x, y) = RegionTriggers.Middle(region);
            Assert.IsTrue(x is >= 0 and <= 10 && y is >= 0 and <= 10, $"{region.Name}'s middle is off the map: ({x}, {y})");
            Assert.IsTrue(RegionTriggers.Inside(doc, region, x, y), $"{region.Name}'s middle is outside it");
        }

        var far = Parse("""
            {"width":1000,"height":1000,"padding":0,"grid":{"size":100},"walls":[],
             "regions":[{"name":"Far","shapes":[{"type":"circle","x":5000,"y":5000,"radius":100}]}]}
            """);
        var text = FoundryScene.ApplyTo(MapEdit.NewDocument(), far, 7, 1000, 1000, true, false).Describe();
        StringAssert.Contains(text, "1 region shape", "a circle that never reaches the map counts as left out");
    }

    [TestMethod]
    public async Task ApplyTo_RegionRectanglePastTheMap_IsClamped()
    {
        var doc = RegionsDoc("""
            {"name":"Edge","shapes":[{"type":"rectangle","x":-200,"y":-100,"width":500,"height":300}]}
            """);

        var edge = doc.Regions.Single();
        Assert.AreEqual(0, edge.Points[0].X, 1e-6, "a rectangle keeps MapRegionChanges.Add's clamping");
        Assert.AreEqual(0, edge.Points[0].Y, 1e-6);
        Assert.AreEqual(3, edge.Points[1].X, 1e-6);
        Assert.AreEqual(2, edge.Points[1].Y, 1e-6);
    }

    [TestMethod]
    public async Task ApplyTo_RegionPolygonClosingPoint_IsDroppedAndAReImportMatches()
    {
        var scene = Parse("""
            {"width":1000,"height":1000,"padding":0,"grid":{"size":100},"walls":[],
             "regions":[{"name":"Field","shapes":[{"type":"polygon","points":[100,100,300,100,300,200,100,100]}]}]}
            """);
        var doc = Apply(scene, width: 1000, height: 1000);

        var field = doc.Regions.Single();
        Assert.AreEqual(3, field.Points.Count, "the repeated closing point is dropped, as MapRegionChanges.Add drops it");
        var id = field.Id;

        var summary = FoundryScene.ApplyTo(doc, scene, 7, 1000, 1000, true, merged: true);
        Assert.AreEqual(1, doc.Regions.Count, "the re-import finds the region it replaces by its shape");
        Assert.AreEqual(id, doc.Regions.Single().Id);
        Assert.AreEqual(1, summary.ReplacedRegions);
    }

    [TestMethod]
    public async Task ApplyTo_RegionWithSeveralShapes_NumbersTheNames()
    {
        var doc = RegionsDoc("""
            {"name":"Mud","shapes":[{"type":"rectangle","x":0,"y":0,"width":100,"height":100},{"type":"circle","x":500,"y":500,"radius":50}]},
            {"shapes":[{"type":"rectangle","x":200,"y":200,"width":100,"height":100}]}
            """);

        Assert.AreEqual("Mud", doc.Regions[0].Name);
        Assert.AreEqual("Mud (2)", doc.Regions[1].Name);
        Assert.AreEqual("Region 3", doc.Regions[2].Name, "an unnamed region keeps the Region N name MapRegionChanges.Add gives it");
    }

    [TestMethod]
    public async Task ApplyTo_RegionEllipse_IsAPolygonTurnedAboutItsCenter()
    {
        var doc = RegionsDoc("""
            {"name":"Flat","shapes":[{"type":"ellipse","x":500,"y":500,"radiusX":300,"radiusY":150}]},
            {"name":"Turned","shapes":[{"type":"ellipse","x":500,"y":500,"radiusX":300,"radiusY":150,"rotation":90}]}
            """);

        var flat = doc.Regions.Single(r => r.Name == "Flat");
        Assert.AreEqual(MapRegionShape.Polygon, flat.Shape);
        Assert.AreEqual(32, flat.Points.Count);
        Assert.AreEqual(8, flat.Points[0].X, 1e-6, "the first corner is one radiusX east of the centre");
        Assert.AreEqual(5, flat.Points[0].Y, 1e-6);
        Assert.AreEqual(5, flat.Points[8].X, 1e-6, "the corner a quarter turn round is one radiusY south");
        Assert.AreEqual(6.5, flat.Points[8].Y, 1e-6);

        var turned = doc.Regions.Single(r => r.Name == "Turned");
        Assert.AreEqual(MapRegionShape.Polygon, turned.Shape);
        Assert.AreEqual(5, turned.Points[0].X, 1e-6, "the first corner turned 90° about the centre is one radiusX south");
        Assert.AreEqual(8, turned.Points[0].Y, 1e-6);
    }

    [TestMethod]
    public async Task ApplyTo_RegionLongName_IsCutToTheLimit()
    {
        var longName = new string('L', 90);
        var doc = RegionsDoc($"{{\"name\":\"{longName}\",\"shapes\":[{{\"type\":\"rectangle\",\"x\":0,\"y\":0,\"width\":100,\"height\":100}},{{\"type\":\"circle\",\"x\":500,\"y\":500,\"radius\":50}}]}}");

        Assert.AreEqual(longName[..MapRegionChanges.MaxNameLength], doc.Regions[0].Name);
        Assert.AreEqual($"{longName[..(MapRegionChanges.MaxNameLength - " (2)".Length)]} (2)", doc.Regions[1].Name);
        Assert.AreEqual(MapRegionChanges.MaxNameLength, doc.Regions[1].Name.Length, "the number fits by cutting the base name");
    }

    [TestMethod]
    public async Task ApplyTo_UnnamedRegionShapes_EachGetTheirOwnRegionN()
    {
        var doc = RegionsDoc("""
            {"shapes":[{"type":"rectangle","x":0,"y":0,"width":100,"height":100},
                       {"type":"circle","x":500,"y":500,"radius":50},
                       {"type":"rectangle","x":700,"y":700,"width":100,"height":100}]}
            """);

        Assert.AreEqual("Region 1", doc.Regions[0].Name);
        Assert.AreEqual("Region 2", doc.Regions[1].Name);
        Assert.AreEqual("Region 3", doc.Regions[2].Name);
    }

    [TestMethod]
    public async Task ParseAsync_RegionModifyMovementCostWalk2_IsDifficult()
    {
        // The behavior a real Foundry 13.348 export carries, whole
        var doc = RegionsDoc("""
            {"name":"Rubble","shapes":[{"type":"rectangle","x":0,"y":0,"width":100,"height":100}],
             "behaviors":[{"name":"Modify Movement Cost","type":"modifyMovementCost","_id":"rbmEKZgPCHu0XJeo",
              "system":{"difficulties":{"walk":2,"fly":1,"swim":1,"burrow":1}},"disabled":false,"flags":{}}]}
            """);

        Assert.AreEqual(MapTerrain.Difficult, doc.Regions.Single().Terrain, "walking is what counts, fly, swim and burrow are ignored");
    }

    [TestMethod]
    public async Task ParseAsync_RegionBehaviorsThatDoNotMakeGroundDifficult_LeaveItNormal()
    {
        // None of these throws, whatever the file holds
        var scene = Parse("""
            {"width":1000,"height":1000,"padding":0,"grid":{"size":100},"walls":[],"lights":[],
             "regions":[
              {"name":"Walk1","shapes":[{"type":"rectangle","x":0,"y":0,"width":80,"height":50}],
               "behaviors":[{"type":"modifyMovementCost","system":{"difficulties":{"walk":1}}}]},
              {"name":"Half","shapes":[{"type":"rectangle","x":120,"y":0,"width":80,"height":50}],
               "behaviors":[{"type":"modifyMovementCost","system":{"difficulties":{"walk":0.5}}}]},
              {"name":"Disabled","shapes":[{"type":"rectangle","x":240,"y":0,"width":80,"height":50}],
               "behaviors":[{"type":"modifyMovementCost","disabled":true,"system":{"difficulties":{"walk":5}}}]},
              {"name":"NoSystem","shapes":[{"type":"rectangle","x":360,"y":0,"width":80,"height":50}],
               "behaviors":[{"type":"modifyMovementCost"}]},
              {"name":"BadDifficulties","shapes":[{"type":"rectangle","x":480,"y":0,"width":80,"height":50}],
               "behaviors":[{"type":"modifyMovementCost","system":{"difficulties":5}}]},
              {"name":"WalkText","shapes":[{"type":"rectangle","x":600,"y":0,"width":80,"height":50}],
               "behaviors":[{"type":"modifyMovementCost","system":{"difficulties":{"walk":"abc"}}}]},
              {"name":"WalkNegative","shapes":[{"type":"rectangle","x":720,"y":0,"width":80,"height":50}],
               "behaviors":[{"type":"modifyMovementCost","system":{"difficulties":{"walk":-1}}}]},
              {"name":"WalkMissing","shapes":[{"type":"rectangle","x":840,"y":0,"width":80,"height":50}],
               "behaviors":[{"type":"modifyMovementCost","system":{"difficulties":{"fly":2}}}]},
              {"name":"Teleport","shapes":[{"type":"rectangle","x":0,"y":500,"width":80,"height":50}],
               "behaviors":[{"name":"Teleport","type":"teleportToken","system":{"target":{"x":0}}}]},
              {"name":"Fly3Walk1","shapes":[{"type":"rectangle","x":120,"y":500,"width":80,"height":50}],
               "behaviors":[{"type":"modifyMovementCost","system":{"difficulties":{"walk":1,"fly":3}}}]}
             ]}
            """);
        var doc = Apply(scene, width: 1000, height: 1000);

        foreach (var region in doc.Regions)
            Assert.AreEqual(MapTerrain.Normal, region.Terrain, $"{region.Name} stays Normal");
        Assert.AreEqual(7, scene.RegionBehaviorCount, "the disabled, malformed and other-type behaviors are counted as left out");
    }

    [TestMethod]
    public async Task ParseAsync_RegionSeveralBehaviors_TheWalkCostsMultiply()
    {
        var doc = RegionsDoc("""
            {"name":"Shallows","shapes":[{"type":"rectangle","x":0,"y":0,"width":100,"height":100}],
             "behaviors":[{"type":"modifyMovementCost","system":{"difficulties":{"walk":2}}},
                          {"type":"modifyMovementCost","system":{"difficulties":{"walk":0.5}}}]},
            {"name":"Mud","shapes":[{"type":"rectangle","x":200,"y":0,"width":100,"height":100}],
             "behaviors":[{"type":"modifyMovementCost","system":{"difficulties":{"walk":1.5}}},
                          {"type":"modifyMovementCost","system":{"difficulties":{"walk":1}}}]}
            """);

        Assert.AreEqual(MapTerrain.Normal, doc.Regions.Single(r => r.Name == "Shallows").Terrain, "2 × 0.5 is not above 1");
        Assert.AreEqual(MapTerrain.Difficult, doc.Regions.Single(r => r.Name == "Mud").Terrain);
    }

    [TestMethod]
    public async Task ParseAsync_RegionWalkNull_IsImpassable()
    {
        var scene = Parse("""
            {"width":1000,"height":1000,"padding":0,"grid":{"size":100},"walls":[],"lights":[],
             "regions":[{"name":"Pit","shapes":[{"type":"rectangle","x":0,"y":0,"width":100,"height":100}],
              "behaviors":[{"type":"modifyMovementCost","system":{"difficulties":{"walk":null}},"disabled":false,"flags":{}}]}]}
            """);
        var doc = Apply(scene, width: 1000, height: 1000);

        Assert.AreEqual(MapTerrain.Impassable, scene.Regions.Single().Terrain, "a null walk cost is impassable, as Foundry reads it");
        Assert.AreEqual(MapTerrain.Impassable, doc.Regions.Single().Terrain);
    }

    [TestMethod]
    [DataRow("""{"threa":{"terrain":"clear"}}""", MapTerrain.Clear, 0)]
    [DataRow("""{"threa":{"terrain":" Clear "}}""", MapTerrain.Clear, 0)]
    [DataRow("""{"threa":{"terrain":"lava"}}""", MapTerrain.Impassable, 1)]
    [DataRow("""{"threa":{"terrain":5}}""", MapTerrain.Impassable, 1)]
    [DataRow("""{"threa":{"terrain":"\ud800"}}""", MapTerrain.Impassable, 1)]
    [DataRow("""{"threa":{"terrain":["clear"]}}""", MapTerrain.Impassable, 1)]
    [DataRow("""{"threa":{"terrain":null}}""", MapTerrain.Impassable, 0)]
    [DataRow("""{"threa":{"notes":"x"}}""", MapTerrain.Impassable, 0)]
    [DataRow("""{"threa":"clear"}""", MapTerrain.Impassable, 0)]
    [DataRow("""{"other":{"terrain":"clear"}}""", MapTerrain.Impassable, 0)]
    [DataRow("""[]""", MapTerrain.Impassable, 0)]
    public void ApplyTo_RegionThreaTerrain_ClearOnlyAndABadValueIsReported(string flags, MapTerrain expected, int unknown)
    {
        var scene = Parse("""
            {"width":1000,"height":1000,"padding":0,"grid":{"size":100},"walls":[],"lights":[],
             "regions":[{"name":"Bridge","flags":FLAGS,"shapes":[{"type":"rectangle","x":0,"y":0,"width":100,"height":100}],
              "behaviors":[{"type":"modifyMovementCost","system":{"difficulties":{"walk":null}}}]}]}
            """.Replace("FLAGS", flags));
        var doc = MapEdit.NewDocument();
        var summary = FoundryScene.ApplyTo(doc, scene, 7, 1000, 1000, true, false);

        Assert.AreEqual(expected, doc.Regions.Single().Terrain);
        Assert.AreEqual(unknown, summary.UnknownTerrains);
        Assert.AreEqual(unknown > 0, summary.Describe().Contains("1 region has a flags.threa.terrain that isn't \"clear\", which was ignored."));
        StringAssert.Contains(summary.Describe(), expected == MapTerrain.Clear ? "1 region (1 clear)." : "1 region (1 impassable).");
    }

    [TestMethod]
    public async Task ApplyTo_RegionWithSeveralShapes_EachGetsTheTerrain()
    {
        var doc = RegionsDoc("""
            {"name":"Rubble","shapes":[{"type":"rectangle","x":0,"y":0,"width":100,"height":100},
                                       {"type":"circle","x":500,"y":500,"radius":50}],
             "behaviors":[{"type":"modifyMovementCost","system":{"difficulties":{"walk":2}}}]}
            """);

        Assert.AreEqual(2, doc.Regions.Count);
        foreach (var region in doc.Regions)
            Assert.AreEqual(MapTerrain.Difficult, region.Terrain, $"{region.Name} got its Foundry region's terrain");
    }

    // ----- Re-import: what the GM set stays -----

    [TestMethod]
    public async Task ApplyTo_ReImportedWalls_KeepIdAndGmSettings()
    {
        var scene = Parse(Scene());
        var doc = Apply(scene);
        var wall = doc.Walls.Single();
        var id = wall.Id;
        wall.Move = MapWallRestriction.Limited;
        wall.Cover = MapWallCover.Half;
        doc.Walls.Add(new MapWallDto
        {
            A = new MapPointDto { X = 1, Y = 1 },
            B = new MapPointDto { X = 2, Y = 2 },
            Imported = false
        });

        var summary = FoundryScene.ApplyTo(doc, scene, 7, 7200, 5800, true, merged: true);

        var kept = doc.Walls.Single(w => w.Id == id);
        Assert.AreEqual(MapWallRestriction.Limited, kept.Move, "the GM's change to the wall stays");
        Assert.AreEqual(MapWallCover.Half, kept.Cover);
        Assert.AreEqual(2, doc.Walls.Count, "the Threa-drawn wall stays beside it");
        Assert.AreEqual(1, summary.ReplacedWalls);
        Assert.IsFalse(doc.Walls.Single(w => w.Imported == false).Imported);
    }

    [TestMethod]
    public async Task ApplyTo_ReImportedLights_KeepIdPositionNameConeOnFlickerAndLayer()
    {
        var scene = Parse(Scene());
        var doc = Apply(scene);
        var light = doc.Lights.Single();
        var id = light.Id;
        var gmLayer = new MapLayerDto { Id = Guid.NewGuid(), Name = "GM lights", Kind = MapLayerKind.Lights, Order = 9 };
        doc.Layers.Add(gmLayer);
        light.Position = new MapPointDto { X = 3, Y = 4 };
        light.Name = "Campfire";
        light.On = false;
        light.Flicker = true;
        light.Angle = 45;
        light.Rotation = 10;
        light.LayerId = gmLayer.Id;

        var summary = FoundryScene.ApplyTo(doc, scene, 7, 7200, 5800, true, merged: true);

        var kept = doc.Lights.Single(l => l.Id == id);
        Assert.AreEqual(3, kept.Position.X, 1e-6, "the GM moved it, the file does not move it back");
        Assert.AreEqual(4, kept.Position.Y, 1e-6);
        Assert.AreEqual("Campfire", kept.Name);
        Assert.IsFalse(kept.On);
        Assert.IsTrue(kept.Flicker);
        Assert.AreEqual(45, kept.Angle, 1e-6);
        Assert.AreEqual(10, kept.Rotation, 1e-6);
        Assert.AreEqual(gmLayer.Id, kept.LayerId);
        Assert.AreEqual(1, summary.ReplacedLights);
    }

    [TestMethod]
    public async Task ApplyTo_ReImportedObjectWall_StaysAnObject()
    {
        // Cover only counts on an object wall, so a re-import must not turn the GM's crate back into
        // an ordinary wall
        var scene = Parse(Scene(overrides: new
        {
            walls = new object[] { new { c = new[] { 900, 3700, 4500, 3700 }, move = 1, sight = 0, light = 20 } }
        }));
        var doc = Apply(scene);
        var wall = doc.Walls.Single();
        wall.IsObject = true;
        wall.Cover = MapWallCover.Half;

        FoundryScene.ApplyTo(doc, scene, 7, 7200, 5800, true, merged: true);

        var kept = doc.Walls.Single();
        Assert.IsTrue(kept.IsObject);
        Assert.AreEqual(MapWallCover.Half, kept.Cover);
    }

    [TestMethod]
    public async Task ApplyTo_ReImportWithoutALightOrRegion_ClearsTriggersNamingThem()
    {
        var doc = Apply(Parse(Scene()));
        var light = doc.Lights.Single();
        var mud = doc.Regions.Single();
        var lookout = MapRegionChanges.Add(doc, MapRegionShape.Circle, [20, 20], 3);
        lookout.Triggers.Add(new MapRegionTriggerDto { LightId = light.Id, LightOn = true });
        lookout.Triggers.Add(new MapRegionTriggerDto { MoveToRegionId = mud.Id });

        // A re-import of the same scene without that light or region
        var scene = Parse(Scene(overrides: new { lights = Array.Empty<object>(), regions = Array.Empty<object>() }));
        FoundryScene.ApplyTo(doc, scene, 7, 7200, 5800, true, merged: true);

        Assert.AreEqual(1, doc.Regions.Count, "only the Threa-drawn region stays");
        var triggers = doc.Regions.Single().Triggers;
        Assert.AreEqual(2, triggers.Count);
        Assert.IsNull(triggers[0].LightId, "the gone light is no longer named");
        Assert.IsNull(triggers[1].MoveToRegionId, "the gone region is no longer named");
    }

    [TestMethod]
    public async Task ApplyTo_ReImportedRegions_KeepIdAndGmSettings()
    {
        var scene = Parse(Scene());
        var doc = Apply(scene);
        var region = doc.Regions.Single();
        var id = region.Id;
        region.Name = "The Mud";
        SetTerrain(doc, MapTerrain.Difficult);
        region.Notes = "sticky";
        region.Darkness = true;
        region.NoticeTV = 2;

        var summary = FoundryScene.ApplyTo(doc, scene, 7, 7200, 5800, true, merged: true);

        var kept = doc.Regions.Single();
        Assert.AreEqual(id, kept.Id);
        Assert.AreEqual("The Mud", kept.Name);
        Assert.AreEqual(MapTerrain.Difficult, kept.Terrain);
        Assert.AreEqual("sticky", kept.Notes);
        Assert.IsTrue(kept.Darkness);
        Assert.AreEqual(2, kept.NoticeTV);
        Assert.AreEqual(1, summary.ReplacedRegions);
    }

    [TestMethod]
    public void ApplyTo_ReImportedRegionTerrain_TheFilesTerrainStandsUnlessTheGmChangedIt()
    {
        var difficult = MudScene(WalkCost(2));
        var normal = MudScene(null);

        // Imported before the import read terrain, and never set by the GM
        var doc = Apply(normal);
        doc.Regions.Single().TerrainSetByGm = null;
        ReImport(doc, difficult);
        Assert.AreEqual(MapTerrain.Difficult, doc.Regions.Single().Terrain);

        // The file changed and the GM didn't, whatever else the GM set
        doc.Regions.Single().Notes = "sticky";
        SetTerrain(doc, MapTerrain.Difficult);
        var summary = ReImport(doc, normal);
        Assert.AreEqual(MapTerrain.Normal, doc.Regions.Single().Terrain);
        Assert.AreEqual(0, summary.KeptTerrain);

        // Imported before the import read terrain and difficult: only the GM can have set that
        var old = Apply(normal);
        old.Regions.Single().Terrain = MapTerrain.Difficult;
        old.Regions.Single().TerrainSetByGm = null;
        ReImport(old, normal);
        Assert.AreEqual(MapTerrain.Difficult, old.Regions.Single().Terrain);
    }

    [TestMethod]
    [DataRow(2.0, MapTerrain.Normal)]
    [DataRow(1.0, MapTerrain.Difficult)]
    public void ApplyTo_ReImportedRegionTerrain_KeepsWhatTheGmChanged(double walk, MapTerrain gms)
    {
        var scene = MudScene(WalkCost(walk));
        var other = MudScene(WalkCost(walk > 1 ? 1 : 2));
        var doc = Apply(scene);
        SetTerrain(doc, gms);

        var summary = ReImport(doc, scene);
        Assert.AreEqual(gms, doc.Regions.Single().Terrain);
        Assert.AreEqual(1, summary.KeptTerrain);
        StringAssert.Contains(summary.Describe(), "1 region kept the terrain it has in Threa, which isn't the file's.");

        // The file agreeing with the GM for a while doesn't make the terrain the file's
        Assert.AreEqual(0, ReImport(doc, other).KeptTerrain);
        ReImport(doc, scene);
        Assert.AreEqual(gms, doc.Regions.Single().Terrain);
    }

    [TestMethod]
    [DataRow(null, MapTerrain.Difficult)]
    [DataRow(1.0, MapTerrain.Impassable)]
    [DataRow(2.0, MapTerrain.Clear)]
    public void ApplyTo_ReImportedImpassableOrClearTerrain_TheGmsStays(double? walk, MapTerrain gms)
    {
        var scene = MudScene(WalkCost(walk));
        var doc = Apply(scene);
        SetTerrain(doc, gms);

        Assert.AreEqual(1, ReImport(doc, scene).KeptTerrain);
        Assert.AreEqual(gms, doc.Regions.Single().Terrain);
    }

    [TestMethod]
    public void Describe_HoleInARegionWithTerrain_SaysItIsTheSame()
    {
        static FoundryScene Swamp(string walk) => Parse($$$"""
            {"width":1000,"height":1000,"padding":0,"grid":{"size":100},"walls":[],"lights":[],
             "regions":[{"name":"Swamp","shapes":[{"type":"rectangle","x":0,"y":0,"width":500,"height":500},
                                                  {"type":"rectangle","x":100,"y":100,"width":100,"height":100,"hole":true}],
              "behaviors":[{"type":"modifyMovementCost","system":{"difficulties":{"walk":{{{walk}}} } } }]}]}
            """);

        var text = FoundryScene.ApplyTo(MapEdit.NewDocument(), Swamp("2"), 7, 1000, 1000, true, false).Describe();
        StringAssert.Contains(text, "1 region with its own terrain has a hole, which was left out: the ground inside it is the same.");

        text = FoundryScene.ApplyTo(MapEdit.NewDocument(), Swamp("null"), 7, 1000, 1000, true, false).Describe();
        StringAssert.Contains(text, "1 region with its own terrain has a hole");

        text = FoundryScene.ApplyTo(MapEdit.NewDocument(), Swamp("1"), 7, 1000, 1000, true, false).Describe();
        Assert.IsFalse(text.Contains("hole"), "a hole in normal ground changes nothing");
    }

    [TestMethod]
    public async Task ApplyTo_ReImportedSecretDoor_KeepsItsNoticeTVAndEnds()
    {
        var scene = Parse(Scene());
        var doc = Apply(scene);
        var wall = doc.Walls.Single();
        wall.Door = MapDoorKind.Secret;
        wall.NoticeTV = 14;
        // The GM's wall has its ends the other way round; the file brings them back the file's way
        wall.A = new MapPointDto { X = 36, Y = 29 };
        wall.B = new MapPointDto { X = 0, Y = 29 };

        FoundryScene.ApplyTo(doc, scene, 7, 7200, 5800, true, merged: true);

        var kept = doc.Walls.Single();
        Assert.AreEqual(14, kept.NoticeTV, "a secret door's search TV survives the re-import");
        Assert.AreEqual(36, kept.A.X, 1e-6, "the ends come from the old wall, so the direction still reads");
        Assert.AreEqual(29, kept.A.Y, 1e-6);
        Assert.AreEqual(0, kept.B.X, 1e-6);
        Assert.AreEqual(29, kept.B.Y, 1e-6);
    }

    [TestMethod]
    public void ApplyTo_ReImportedWallsBetweenTheSameEnds_EachKeepTheirOwnSettings()
    {
        // Real scenes have walls drawn twice, sometimes a door over a wall
        var scene = Parse(Scene(overrides: new
        {
            walls = new object[]
            {
                new { c = new[] { 900, 3700, 4500, 3700 }, move = 20, sight = 20, light = 20, dir = 0, door = 0, ds = 0 },
                new { c = new[] { 900, 3700, 4500, 3700 }, move = 20, sight = 20, light = 20, dir = 0, door = 1, ds = 0 }
            }
        }));
        var doc = Apply(scene);
        var ids = doc.Walls.Select(w => w.Id).ToList();
        doc.Walls[1].DoorState = MapDoorState.Locked;

        FoundryScene.ApplyTo(doc, scene, 7, 7200, 5800, true, merged: true);

        CollectionAssert.AreEqual(ids, doc.Walls.Select(w => w.Id).ToList());
        Assert.AreEqual(MapDoorKind.None, doc.Walls[0].Door);
        Assert.AreEqual(MapDoorKind.Door, doc.Walls[1].Door);
        Assert.AreEqual(MapDoorState.Locked, doc.Walls[1].DoorState);
    }

    [TestMethod]
    public void ApplyTo_ReImportedDoorOverADeletedWall_StaysTheDoor()
    {
        // The GM deletes the plain wall under a door and makes the door secret; the plain wall the
        // file brings back must not take the door's place
        var scene = Parse(Scene(overrides: new
        {
            walls = new object[]
            {
                new { c = new[] { 900, 3700, 4500, 3700 }, move = 20, sight = 20, light = 20, dir = 0, door = 0, ds = 0 },
                new { c = new[] { 900, 3700, 4500, 3700 }, move = 20, sight = 20, light = 20, dir = 0, door = 1, ds = 0 }
            }
        }));
        var doc = Apply(scene);
        var door = doc.Walls.Single(w => w.Door == MapDoorKind.Door);
        door.Door = MapDoorKind.Secret;
        doc.Walls.RemoveAll(w => w.Door == MapDoorKind.None);

        FoundryScene.ApplyTo(doc, scene, 7, 7200, 5800, true, merged: true);

        Assert.AreEqual(2, doc.Walls.Count);
        Assert.AreEqual(door.Id, doc.Walls.Single(w => w.Door == MapDoorKind.Secret).Id);
        Assert.AreEqual(0, doc.Walls.Count(w => w.Door == MapDoorKind.Door), "no ordinary door players would see");
    }

    [TestMethod]
    public void ApplyTo_ReImport_KeepsTheAmbientLight()
    {
        var scene = Parse(Scene(overrides: new { environment = new { darknessLevel = 0, globalLight = new { enabled = false } } }));
        var doc = MapEdit.NewDocument();
        var first = FoundryScene.ApplyTo(doc, scene, 0, 0, 0, hasImage: false, merged: true);
        Assert.AreEqual(1, doc.AmbientLight, 1e-6, "a first import takes the scene's");
        StringAssert.Contains(first.Describe(), "lower the ambient light");
        doc.AmbientLight = 0.1;

        var again = FoundryScene.ApplyTo(doc, scene, 7, 7200, 5800, true, merged: true).Describe();

        Assert.AreEqual(0.1, doc.AmbientLight, 1e-6);
        StringAssert.Contains(again, "Kept the map's ambient light.");
        Assert.IsFalse(again.Contains("lower the ambient light"), again);
    }

    [TestMethod]
    public async Task ApplyTo_ReImportedRegionTrigger_SurvivesGoneLightCleanup()
    {
        var scene = Parse(Scene());
        var doc = Apply(scene);
        var light = doc.Lights.Single();
        var mud = doc.Regions.Single();
        mud.Triggers.Add(new MapRegionTriggerDto { LightId = light.Id, LightOn = true });

        // A re-import that brings the region back but no light
        var without = Parse(Scene(overrides: new { lights = Array.Empty<object>() }));
        FoundryScene.ApplyTo(doc, without, 7, 7200, 5800, true, merged: true);

        Assert.AreEqual(1, doc.Regions.Count, "the kept imported region is back on the document");
        Assert.AreEqual(1, doc.Regions.Single().Triggers.Count);
        Assert.IsNull(doc.Regions.Single().Triggers[0].LightId, "the gone light is no longer named");
    }

    [TestMethod]
    public async Task ApplyTo_ReImport_LeavesThreaDrawnThingsAlone()
    {
        var scene = Parse(Scene());
        var doc = Apply(scene);
        doc.Regions.Add(new MapRegionDto { Name = "GM's area", Shape = MapRegionShape.Circle, Points = { new MapPointDto { X = 20, Y = 20 } }, Radius = 3 });
        doc.Lights.Add(new MapLightDto { Name = "GM's lamp", Position = new MapPointDto { X = 21, Y = 21 }, DimRadius = 2, BrightRadius = 1 });

        FoundryScene.ApplyTo(doc, scene, 7, 7200, 5800, true, merged: true);

        Assert.AreEqual(2, doc.Regions.Count, "the GM's region stays beside the imported one");
        Assert.AreEqual(2, doc.Lights.Count);
        Assert.IsTrue(doc.Regions.Single(r => r.Name == "GM's area") is { Imported: false });
    }

    // ----- The summary text -----

    [TestMethod]
    public async Task Describe_NewImportWithImage_ListsWhatCameIn()
    {
        var scene = Parse(Scene());
        var summary = FoundryScene.ApplyTo(MapEdit.NewDocument(), scene, 7, 7200, 5800, true, false);

        var text = summary.Describe();
        StringAssert.Contains(text, "Imported the image, grid, 1 wall, 1 light and 1 region.");
        Assert.IsFalse(summary.Merged);
        Assert.IsTrue(summary.HasImage);
        Assert.AreEqual("ground floor.webp", summary.ImageName);
    }

    [TestMethod]
    public async Task Describe_Reimport_SaysWhatWasReplaced()
    {
        var scene = Parse(Scene());
        var doc = Apply(scene);
        var summary = FoundryScene.ApplyTo(doc, scene, 7, 7200, 5800, true, merged: true);

        var text = summary.Describe();
        StringAssert.Contains(text, "Replaced 1 imported wall, 1 imported light and 1 imported region; what was added in Threa is kept.");
        Assert.IsTrue(summary.Merged);
    }

    [TestMethod]
    public async Task Describe_NoImage_AsksForTheUpload()
    {
        var scene = Parse(Scene());
        var text = FoundryScene.ApplyTo(MapEdit.NewDocument(), scene, 0, 0, 0, hasImage: false, merged: false).Describe();
        StringAssert.Contains(text, "Imported the grid, 1 wall, 1 light and 1 region.");
        StringAssert.Contains(text, "The file doesn't hold its image: import the .json again together with ground floor.webp.");

        var unnamed = Parse(Scene(overrides: new { background = (object?)null }));
        StringAssert.Contains(FoundryScene.ApplyTo(MapEdit.NewDocument(), unnamed, 0, 0, 0, false, false).Describe(),
            "The file doesn't hold its image: import the .json again together with its image.");
    }

    [TestMethod]
    public async Task Describe_LevelsHexLightAndLeftOuts_AreTold()
    {
        var scene = Parse("""
            {"name":"Tower","width":2000,"height":2000,"grid":{"type":2,"size":100,"distance":5,"units":"ft"},
             "initialLevel":"l2","levels":[{"_id":"l1","name":"Ground"},{"_id":"l2","name":"Upper"}],
             "walls":[{"c":[0,0,100,0]}],
             "tokens":[1,2,3],"tiles":[1],"drawings":[1,2],"notes":[1],"sounds":[1,2],
             "environment":{"darknessLevel":0.25,"globalLight":{"enabled":false}}}
            """);
        var text = FoundryScene.ApplyTo(MapEdit.NewDocument(), scene, 7, 1000, 1000, true, false).Describe();

        StringAssert.Contains(text, "Threa has no hex grid: the map has none. Check that the walls line up with the image.");
        StringAssert.Contains(text, "Imported the level \"Upper\" of 2; what is only on the others was left out.");
        StringAssert.Contains(text, "The scene's global light was off: lower the ambient light if places without a light should be dark.");
        StringAssert.Contains(text, "Left out: 3 tokens, 1 tile, 2 drawings, 1 note and 2 sounds.");
    }

    [TestMethod]
    public async Task Describe_LevelWithoutAName_SaysOneOfNLevels()
    {
        var scene = Parse("""
            {"width":2000,"height":2000,"grid":{"size":100},"initialLevel":"l2",
             "levels":[{"_id":"l1","name":"Ground"},{"_id":"l2"}],
             "walls":[{"c":[0,0,100,0],"levels":["l2"]}],
             "lights":[]}
            """);
        var text = FoundryScene.ApplyTo(MapEdit.NewDocument(), scene, 7, 1000, 1000, true, false).Describe();
        StringAssert.Contains(text, "Imported 1 of 2 levels; what is only on the others was left out.");
    }

    [TestMethod]
    public async Task Describe_ProximityWalls_ArePlural()
    {
        var scene = Parse("""
            {"width":1000,"height":1000,"grid":{"size":100},
             "walls":[{"c":[0,0,100,0],"sight":30},{"c":[100,0,200,0],"sight":40},
                      {"c":[200,0,300,0],"sight":30},{"c":[300,0,400,0],"sight":40},{"c":[400,0,500,0],"sight":30}],
             "lights":[]}
            """);
        var text = FoundryScene.ApplyTo(MapEdit.NewDocument(), scene, 7, 1000, 1000, true, false).Describe();
        StringAssert.Contains(text, "5 walls that are seen through from close by came in as solid.");
    }

    [TestMethod]
    public void Describe_DifficultRegion_SaysHowMany()
    {
        var scene = Parse("""
            {"width":1000,"height":1000,"padding":0,"grid":{"size":100},"walls":[],"lights":[],
             "regions":[{"name":"Rubble","shapes":[{"type":"rectangle","x":0,"y":0,"width":100,"height":100}],
              "behaviors":[{"type":"modifyMovementCost","system":{"difficulties":{"walk":2}}}]}]}
            """);
        var summary = FoundryScene.ApplyTo(MapEdit.NewDocument(), scene, 7, 1000, 1000, true, false);

        StringAssert.Contains(summary.Describe(), "1 region (1 difficult terrain).");
        Assert.AreEqual(1, summary.DifficultRegions);
        Assert.AreEqual(0, summary.ImpassableRegions);
    }

    [TestMethod]
    public void Describe_ImpassableRegions_AreCounted()
    {
        var one = Parse("""
            {"width":1000,"height":1000,"padding":0,"grid":{"size":100},"walls":[],"lights":[],
             "regions":[{"name":"Pit","shapes":[{"type":"rectangle","x":0,"y":0,"width":100,"height":100}],
              "behaviors":[{"type":"modifyMovementCost","system":{"difficulties":{"walk":null}}}]}]}
            """);
        var summary = FoundryScene.ApplyTo(MapEdit.NewDocument(), one, 7, 1000, 1000, true, false);

        StringAssert.Contains(summary.Describe(), "1 region (1 impassable).");
        Assert.IsFalse(summary.Describe().Contains("draw walls"));
        Assert.AreEqual(1, summary.ImpassableRegions);

        var two = Parse("""
            {"width":1000,"height":1000,"padding":0,"grid":{"size":100},"walls":[],"lights":[],
             "regions":[{"name":"Pit","shapes":[{"type":"rectangle","x":0,"y":0,"width":100,"height":100}],
              "behaviors":[{"type":"modifyMovementCost","system":{"difficulties":{"walk":null}}}]},
              {"name":"Mud","shapes":[{"type":"rectangle","x":400,"y":0,"width":100,"height":100}],
              "behaviors":[{"type":"modifyMovementCost","system":{"difficulties":{"walk":2}}}]},
              {"name":"Chasm","shapes":[{"type":"rectangle","x":200,"y":0,"width":100,"height":100}],
              "behaviors":[{"type":"modifyMovementCost","system":{"difficulties":{"walk":null}}}]}]}
            """);
        summary = FoundryScene.ApplyTo(MapEdit.NewDocument(), two, 7, 1000, 1000, true, false);

        StringAssert.Contains(summary.Describe(), "3 regions (1 difficult terrain, 2 impassable).");
        Assert.AreEqual(2, summary.ImpassableRegions);
    }

    [TestMethod]
    public void Describe_RegionBehaviors_CountsTheOnesTheImportDidNotRead()
    {
        var scene = Parse("""
            {"width":1000,"height":1000,"padding":0,"grid":{"size":100},"walls":[],"lights":[],
             "regions":[{"name":"Rubble","shapes":[{"type":"rectangle","x":0,"y":0,"width":100,"height":100}],
              "behaviors":[{"name":"Modify Movement Cost","type":"modifyMovementCost","system":{"difficulties":{"walk":2}}},
                           {"name":"Teleport","type":"teleportToken"},
                           {"name":"Modify Movement Cost","type":"modifyMovementCost","disabled":true,"system":{"difficulties":{"walk":5}}}]}]}
            """);
        var summary = FoundryScene.ApplyTo(MapEdit.NewDocument(), scene, 7, 1000, 1000, true, false);

        Assert.AreEqual(2, summary.RegionBehaviors, "the read behavior is not counted; the other two are");
        StringAssert.Contains(summary.Describe(), "2 region behaviors");
    }

    [TestMethod]
    public async Task Describe_ImageOfADifferentShape_Warns()
    {
        var scene = Parse(Scene());
        var text = FoundryScene.ApplyTo(MapEdit.NewDocument(), scene, 7, 7200, 3600, true, false).Describe();
        StringAssert.Contains(text, "The image isn't the scene's shape: check that the walls line up.");
    }

    [TestMethod]
    public async Task Describe_ImageShape_IsComparedRelatively()
    {
        var scene = Parse(Scene());
        // 7200x5800 is exactly twice the 3600x2900 scene: the same shape, more pixels
        var text = FoundryScene.ApplyTo(MapEdit.NewDocument(), scene, 7, 7200, 5800, true, false).Describe();
        Assert.IsFalse(text.Contains("The image isn't the scene's shape"), text);
        // within a percent of the scene's ratio is still the same shape
        text = FoundryScene.ApplyTo(MapEdit.NewDocument(), scene, 7, 7200, 5760, true, false).Describe();
        Assert.IsFalse(text.Contains("The image isn't the scene's shape"), text);
        // beyond that the image is a different shape
        text = FoundryScene.ApplyTo(MapEdit.NewDocument(), scene, 7, 7200, 5700, true, false).Describe();
        StringAssert.Contains(text, "The image isn't the scene's shape");
    }

    [TestMethod]
    public void ApplyTo_IntoAMapWithItsOwnAmbientLight_KeepsIt()
    {
        // No walls, lights or regions, so nothing else tells a second import from a first
        var scene = Parse(Scene(overrides: new { walls = Array.Empty<object>(), lights = Array.Empty<object>(), regions = Array.Empty<object>() }));
        var doc = MapEdit.NewDocument();
        doc.AmbientLight = 0.1;

        FoundryScene.ApplyTo(doc, scene, 7, 7200, 5800, true, merged: true);

        Assert.AreEqual(0.1, doc.AmbientLight, 1e-6);
    }

    [TestMethod]
    public void Describe_WallTurnedIntoADoorInTheFile_SaysTheMapsSettingsWereKept()
    {
        var doc = Apply(Parse(Scene()));
        var changed = Parse(Scene(overrides: new { walls = new object[] { new { c = new[] { 900, 3700, 4500, 3700 }, move = 20, sight = 20, light = 20, door = 1 } } }));

        var summary = FoundryScene.ApplyTo(doc, changed, 7, 7200, 5800, true, merged: true);

        Assert.AreEqual(1, summary.Walls, "counted as it is on the map");
        Assert.AreEqual(0, summary.Doors);
        StringAssert.Contains(summary.Describe(), "1 wall kept the settings it has in Threa, which aren't the file's.");
        var same = FoundryScene.ApplyTo(doc, Parse(Scene()), 7, 7200, 5800, true, merged: true);
        Assert.AreEqual(0, same.KeptWalls);
    }

    [TestMethod]
    public void Describe_SceneTooLargeOrWithoutAUsableScale_SaysSo()
    {
        var scene = Parse("""{"width":60000,"height":1000,"padding":0,"grid":{"size":50,"distance":1,"units":"league"},"walls":[]}""");
        var doc = MapEdit.NewDocument();

        var text = FoundryScene.ApplyTo(doc, scene, 7, 60000, 1000, true, false).Describe();

        Assert.AreEqual(MapEdit.MaxSquares, doc.Grid.WidthSquares);
        StringAssert.Contains(text, $"it was cut to {MapEdit.MaxSquares} squares a side.");
        StringAssert.Contains(text, "The scene's scale (1 league a square) can't be used");
        var usual = Usual(Parse(Scene()));
        Assert.IsFalse(usual.Contains("cut to") || usual.Contains("can't be used"), usual);

        static string Usual(FoundryScene s) => FoundryScene.ApplyTo(MapEdit.NewDocument(), s, 7, 7200, 5800, true, false).Describe();
    }

    [TestMethod]
    public void Describe_BakedLighting_SaysTheLightsAreNotDrawn()
    {
        var doc = MapEdit.NewDocument();
        doc.BakedLighting = true;

        var text = FoundryScene.ApplyTo(doc, Parse(Scene()), 7, 7200, 5800, true, merged: true).Describe();

        StringAssert.Contains(text, "its lights aren't drawn");
        Assert.IsTrue(doc.BakedLighting);
        Assert.IsFalse(FoundryScene.ApplyTo(MapEdit.NewDocument(), Parse(Scene()), 7, 7200, 5800, true, false).Describe().Contains("aren't drawn"));
    }

    [TestMethod]
    public async Task Describe_NoWalls_SaysToDrawThem()
    {
        var scene = Parse(Scene(overrides: new { walls = Array.Empty<object>() }));
        StringAssert.Contains(FoundryScene.ApplyTo(MapEdit.NewDocument(), scene, 7, 7200, 5800, true, false).Describe(),
            "The file has no walls: draw them in Threa.");
    }

    // ----- The import service -----

    private static Stream Png(int width, int height) => new MemoryStream(MapImageHeaderTests.Png(width, height));

    [TestMethod]
    public async Task ImportFoundryAsync_NewMap_IsTheGmsWithItsImage()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        var result = await Import.ImportFoundryAsync(StreamOf(Scene()), () => Png(7200, 5800), null, null, null);

        Assert.IsTrue(result.Success, result.Error);
        var stored = await MapDal.GetMapAsync(result.MapId!.Value);
        Assert.AreEqual(Gm, stored.OwnerPlayerId);
        Assert.AreEqual("Ground Floor", stored.Name, "the scene's name");
        Assert.AreEqual(1, stored.Document.Walls.Count);
        Assert.AreEqual(1, stored.Document.Lights.Count);
        Assert.AreEqual(1, stored.Document.Regions.Count);
        Assert.AreEqual(200, stored.Document.Grid.PixelsPerSquare, 1e-6, "the image is twice the scene's resolution");
        var map = await MapPortal.FetchAsync(result.MapId.Value);
        Assert.AreEqual(7200, map.BackgroundPixelWidth);
        Assert.IsTrue(map.SizeFitsImage);
    }

    [TestMethod]
    public async Task ImportFoundryAsync_PlainImageMap_IsImportedFromThenOn()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);
        var map = await MapPortal.CreateAsync();
        map.Name = "Plain";
        map = await map.SaveAsync();
        Assert.IsFalse((await MapPortal.FetchAsync(map.Id)).IsImported, "a map made here has its own grid");

        // Nothing but the grid: no wall, light or region marks the map as imported
        var bare = Scene(overrides: new { walls = Array.Empty<object>(), lights = Array.Empty<object>(), regions = Array.Empty<object>() });
        var result = await Import.ImportFoundryAsync(StreamOf(bare), () => Png(3600, 2900), map.Id, null, null);

        Assert.IsTrue(result.Success, result.Error);
        var imported = await MapPortal.FetchAsync(map.Id);
        Assert.IsTrue(imported.IsImported);
        imported.Name = "Renamed";
        imported = await imported.SaveAsync();
        Assert.IsTrue((await MapPortal.FetchAsync(map.Id)).IsImported, "a save keeps it");

        // Another image is lined up by hand, as on a map made here
        var upload = await Services!.GetRequiredService<MapImageService>().UploadAsync(Png(800, 600));
        imported = await MapPortal.FetchAsync(map.Id);
        imported.SetBackgroundImage(upload.Image!.Id, 800, 600);
        imported = await imported.SaveAsync();
        Assert.IsFalse((await MapPortal.FetchAsync(map.Id)).IsImported);
    }

    [TestMethod]
    public async Task FetchAsync_MapImportedBeforeTheGridWasMarked_IsImported()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);
        var result = await Import.ImportFoundryAsync(StreamOf(Scene()), () => Png(3600, 2900), null, null, null);
        var stored = await MapDal.GetMapAsync(result.MapId!.Value);
        stored.Document.GridFromFile = false;
        await MapDal.SaveMapAsync(stored);

        Assert.IsTrue((await MapPortal.FetchAsync(stored.Id)).IsImported);
    }

    [TestMethod]
    public async Task HasGridSizingError_OnlyForTheBoxesThatLineTheGridUp()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);
        var map = await MapPortal.CreateAsync();
        map.MetersPerSquare = 0;
        Assert.IsFalse(map.IsValid);
        Assert.IsFalse(map.HasGridSizingError, "no name and no scale aren't the sizing boxes'");

        map.PixelsPerSquare = 1;

        Assert.IsTrue(map.HasGridSizingError);
    }

    [TestMethod]
    public async Task ImportFoundryAsync_IntoMap_KeepsWallsDrawnInThreaAndBumpsVersion()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);
        var first = await Import.ImportFoundryAsync(StreamOf(Scene()), () => Png(3600, 2900), null, null, null);
        var stored = await MapDal.GetMapAsync(first.MapId!.Value);
        stored.Document.Walls.Add(new MapWallDto { Id = Guid.NewGuid(), A = new() { X = 0, Y = 0 }, B = new() { X = 1, Y = 1 } });
        await MapDal.SaveMapAsync(stored);
        var version = stored.Version;

        var again = await Import.ImportFoundryAsync(StreamOf(Scene()), () => Png(3600, 2900), first.MapId, null, null);

        Assert.IsTrue(again.Success, again.Error);
        var after = await MapDal.GetMapAsync(first.MapId.Value);
        Assert.AreEqual(2, after.Document.Walls.Count);
        Assert.AreEqual(1, after.Document.Walls.Count(w => !w.Imported));
        Assert.AreEqual(version + 1, after.Version);
        Assert.AreEqual(36, after.Document.Images.Single().Width, "the image is 36 squares wide");
    }

    [TestMethod]
    public async Task ImportFoundryAsync_NoImage_NewMapHasNoBackgroundAndSaysSo()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        var result = await Import.ImportFoundryAsync(StreamOf(Scene()), null, null, null, null);

        Assert.IsTrue(result.Success, result.Error);
        var stored = await MapDal.GetMapAsync(result.MapId!.Value);
        Assert.AreEqual(0, stored.Document.Images.Count);
        StringAssert.Contains(result.Summary!.Describe(), "The file doesn't hold its image: import the .json again together with ground floor.webp.");
    }

    [TestMethod]
    public async Task ImportFoundryAsync_NoImage_IntoMap_KeepsItsBackground()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);
        var first = await Import.ImportFoundryAsync(StreamOf(Scene()), () => Png(3600, 2900), null, null, null);
        var before = (await MapDal.GetMapAsync(first.MapId!.Value)).Document.Images.Single();

        var again = await Import.ImportFoundryAsync(StreamOf(Scene()), null, first.MapId, null, null);

        Assert.IsTrue(again.Success, again.Error);
        var after = (await MapDal.GetMapAsync(first.MapId.Value)).Document.Images.Single();
        Assert.AreEqual(before.ImageId, after.ImageId, "the map's own image is the scene's image");
        Assert.AreEqual(before.Width, after.Width);
        var text = again.Summary!.Describe();
        StringAssert.Contains(text, "Imported the grid, ");
        StringAssert.Contains(text, "Kept the map's image: if it isn't this scene's, import the .json again together with ground floor.webp.");
    }

    [TestMethod]
    public async Task ImportFoundryAsync_SceneWithoutAName_UsesTheFallbackName()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        var result = await Import.ImportFoundryAsync(StreamOf(Scene(overrides: new { name = (string?)null })), null, null, "Dungeon", "scene.json");

        Assert.IsTrue(result.Success, result.Error);
        Assert.AreEqual("Dungeon", (await MapDal.GetMapAsync(result.MapId!.Value)).Name);
    }

    [TestMethod]
    public async Task ImportFoundryAsync_Name_IsTheBoxElseTheScenesElseTheFiles()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        var box = await Import.ImportFoundryAsync(StreamOf(Scene()), null, null, "Box name", "scene.json");
        Assert.IsTrue(box.Success, box.Error);
        Assert.AreEqual("Box name", (await MapDal.GetMapAsync(box.MapId!.Value)).Name, "the name box wins");

        var scene = await Import.ImportFoundryAsync(StreamOf(Scene()), null, null, null, "scene.json");
        Assert.IsTrue(scene.Success, scene.Error);
        Assert.AreEqual("Ground Floor", (await MapDal.GetMapAsync(scene.MapId!.Value)).Name, "the scene's name beats the file's");

        var file = await Import.ImportFoundryAsync(StreamOf(Scene(overrides: new { name = (string?)null })), null, null, null, "scene.json");
        Assert.IsTrue(file.Success, file.Error);
        Assert.AreEqual("scene.json", (await MapDal.GetMapAsync(file.MapId!.Value)).Name, "the file's name is the last resort");
    }

    [TestMethod]
    public async Task ImportFoundryAsync_GlobalLightWithoutEnabled_IsUnknown()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        var scene = Parse("""
            {"width":1000,"height":1000,"grid":{"size":100},"walls":[],
             "environment":{"globalLight":{}}}
            """);
        Assert.IsNull(scene.GlobalLight, "an object without enabled says nothing");

        var result = await Import.ImportFoundryAsync(StreamOf("""
            {"width":1000,"height":1000,"grid":{"size":100},"walls":[],
             "environment":{"globalLight":{}}}
            """), null, null, null, null);
        Assert.IsTrue(result.Success, result.Error);
        StringAssert.Contains(result.Summary!.Describe(), "Imported the grid.");
    }

    [TestMethod]
    public async Task ImportFoundryAsync_V9GridAsANumericString_IsRead()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        var result = await Import.ImportFoundryAsync(StreamOf("""
            {"width":1000,"height":1000,"grid":"100","gridType":1,
             "gridDistance":5,"gridUnits":"ft","walls":[],"lights":[]}
            """), null, null, null, null);

        Assert.IsTrue(result.Success, result.Error);
        var stored = await MapDal.GetMapAsync(result.MapId!.Value);
        Assert.AreEqual(10, stored.Document.Grid.WidthSquares, "1000 px at a 100 px grid");
        Assert.AreEqual(100, stored.Document.Grid.PixelsPerSquare, 1e-6, "no image: the grid is the scene's");
    }

    [TestMethod]
    public async Task ImportFoundryAsync_InvalidSurrogateString_IsMissing()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        var result = await Import.ImportFoundryAsync(StreamOf("""
            {"name":"\ud800","width":1000,"height":1000,
             "grid":{"size":100},"walls":[],"lights":[]}
            """), null, null, null, "scene.json");

        Assert.IsTrue(result.Success, result.Error);
        Assert.AreEqual("scene.json", (await MapDal.GetMapAsync(result.MapId!.Value)).Name,
            "the string with the invalid surrogate counts as missing");
    }

    [TestMethod]
    public async Task ImportFoundryAsync_Background_IsTheFirstImageOnTheFirstBackgroundLayer()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        var first = await Import.ImportFoundryAsync(StreamOf(Scene()), () => Png(3600, 2900), null, null, null);
        var stored = await MapDal.GetMapAsync(first.MapId!.Value);
        var background = stored.Document.Images.Single();
        // A second Background layer above the first, with an image on it: the first layer's image is the one
        var otherLayer = new MapLayerDto { Id = Guid.NewGuid(), Name = "Upper background", Kind = MapLayerKind.Background, Order = stored.Document.Layers.Max(l => l.Order) + 1 };
        stored.Document.Layers.Add(otherLayer);
        stored.Document.Images.Add(new MapImagePlacementDto { Id = Guid.NewGuid(), LayerId = otherLayer.Id, ImageId = 999, X = 0, Y = 0, Width = 10, Height = 10 });
        await MapDal.SaveMapAsync(stored);

        var again = await Import.ImportFoundryAsync(StreamOf(Scene()), null, first.MapId, null, null);

        Assert.IsTrue(again.Success, again.Error);
        var after = (await MapDal.GetMapAsync(first.MapId.Value)).Document;
        Assert.AreEqual(background.ImageId, after.Images.Single(i => i.LayerId == background.LayerId).ImageId,
            "the first Background layer's image is the scene's");
        Assert.AreEqual(999, after.Images.Single(i => i.LayerId == otherLayer.Id).ImageId, "the other layer's image is left alone");
    }

    [TestMethod]
    public async Task ImportFoundryAsync_Player_IsRefused()
    {
        Init();
        SignIn(Player, Roles.Player);
        var result = await Import.ImportFoundryAsync(StreamOf(Scene()), () => Png(100, 100), null, null, null);
        Assert.AreEqual(MapImportService.NotAllowedMessage, result.Error);
    }

    [TestMethod]
    public async Task ImportFoundryAsync_IntoAnotherGmsMap_IsRefused()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);
        var mine = await Import.ImportFoundryAsync(StreamOf(Scene()), null, null, null, null);

        SignIn(OtherGm, Roles.GameMaster);
        var result = await Import.ImportFoundryAsync(StreamOf(Scene()), () => Png(100, 100), mine.MapId, null, null);

        Assert.AreEqual(MapImportService.NotYourMapMessage, result.Error);
        Assert.AreEqual(Gm, (await MapDal.GetMapAsync(mine.MapId!.Value)).OwnerPlayerId);
    }

    [TestMethod]
    public async Task ImportFoundryAsync_BadScene_SaysWhyAndStoresNothing()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        var result = await Import.ImportFoundryAsync(StreamOf("{\"nope\":1}"), () => Png(100, 100), null, null, null);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Error, "isn't a Foundry VTT scene");
        Assert.AreEqual(0, (await MapDal.GetMapsByOwnerAsync(Gm)).Count);
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(MapImageHeaderTests.Png(100, 100)));
        Assert.IsNull(await ImageDal.GetInfoByHashAsync(hash, Gm), "the image was never stored");
    }

    [TestMethod]
    public async Task ImportFoundryAsync_BadImage_StoresNothing()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        var result = await Import.ImportFoundryAsync(StreamOf(Scene()), () => StreamOf("not an image"), null, null, null);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Error, "image");
        Assert.AreEqual(0, (await MapDal.GetMapsByOwnerAsync(Gm)).Count);
    }

    [TestMethod]
    public async Task ImportFoundryAsync_FileTooLarge_IsRefused()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);
        var bytes = new byte[UniversalVtt.MaxFileBytes + 1024];
        Array.Fill(bytes, (byte)'A');
        "{\"width\":100,\"height\":100"u8.ToArray().CopyTo(bytes, 0);

        var result = await Import.ImportFoundryAsync(new MemoryStream(bytes), null, null, null, null);

        Assert.AreEqual(MapImportService.TooLargeMessage, result.Error);
    }

    // ----- The chooser -----

    [TestMethod]
    [DataRow(new string[] { "map.dd2vtt" }, 0, -1, false)]
    [DataRow(new string[] { "scene.json", "image.png" }, 0, 1, true)]
    [DataRow(new string[] { "scene.json" }, 0, -1, true)]
    [DataRow(new string[] { "SCENE.JSON", "Image.PNG" }, 0, 1, true)]
    public async Task Choose_ReadsThePickedFiles(string[] names, int mapIndex, int imageIndex, bool foundry)
    {
        var choice = MapImportFiles.Choose(names);
        Assert.IsTrue(choice.Success, choice.Error);
        Assert.AreEqual(mapIndex, choice.MapFileIndex);
        Assert.AreEqual(imageIndex < 0 ? null : imageIndex, choice.ImageFileIndex);
        Assert.AreEqual(foundry, choice.IsFoundryScene);
    }

    [TestMethod]
    [DataRow(new string[0], MapImportFiles.NoMapFileMessage)]
    [DataRow(new string[] { "notes.txt" }, MapImportFiles.NoMapFileMessage)]
    [DataRow(new string[] { "a.dd2vtt", "b.uvtt" }, MapImportFiles.TooManyMapFilesMessage)]
    [DataRow(new string[] { "scene.json", "a.png", "b.jpg" }, MapImportFiles.TooManyImagesMessage)]
    [DataRow(new string[] { "map.dd2vtt", "image.png" }, MapImportFiles.ImageWithVttMessage)]
    public async Task Choose_RefusesWithAMessage(string[] names, string message)
    {
        var choice = MapImportFiles.Choose(names);
        Assert.IsFalse(choice.Success);
        Assert.AreEqual(message, choice.Error);
        Assert.AreEqual(-1, choice.MapFileIndex);
    }
}
