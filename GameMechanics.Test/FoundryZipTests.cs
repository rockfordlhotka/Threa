using System.IO.Compression;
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
/// The Foundry zip import (design/BATTLE_MAP.md "Foundry VTT scene JSON"): a zip the GM picks
/// holds scene exports (.json) and their images; the scenes are listed with the image each gets or
/// why it has none, and importing one gives the same map as the two loose files give.
/// </summary>
[TestClass]
public class FoundryZipTests : TestBase
{
    private const int Gm = 20, Player = 22;

    protected override void ConfigureAdditionalServices(IServiceCollection services) => services.AddGameMechanics();

    private IMapDal MapDal => Services!.GetRequiredService<IMapDal>();
    private MapImportService Import => Services!.GetRequiredService<MapImportService>();

    private void Init() => InitServices(seedData: false);

    private static Stream StreamOf(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text));
    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);
    private static byte[] Png(int width = 3600, int height = 2900) => MapImageHeaderTests.Png(width, height);

    // A v12-style scene: 36 × 29 squares at 100 px, one wall, naming its image by path
    private static string Scene(string? imageSrc = null, string? name = "Ground Floor") => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["name"] = name,
        ["width"] = 3600,
        ["height"] = 2900,
        ["padding"] = 0.25,
        ["grid"] = new { type = 1, size = 100, distance = 5, units = "ft" },
        ["walls"] = new object[] { new { c = new[] { 900, 3700, 4500, 3700 }, move = 1, sight = 20, light = 20, dir = 0, door = 0, ds = 0 } },
        ["lights"] = Array.Empty<object>(),
        ["background"] = imageSrc == null ? null : new { src = imageSrc }
    });

    // A zip built in memory from (path, content) entries
    private static byte[] Zip(params (string Path, byte[] Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in entries)
            {
                var entry = archive.CreateEntry(path);
                using var entryStream = entry.Open();
                entryStream.Write(content);
            }
        }
        return stream.ToArray();
    }

    // The GM opens a zip the service accepts
    private async Task<FoundryZip> OpenAsync(byte[] zip)
    {
        var open = await Import.OpenFoundryZipAsync(new MemoryStream(zip));
        Assert.IsTrue(open.Success, open.Error);
        return open.Zip!;
    }

    // The error for a zip the service refuses
    private async Task<string?> OpenErrorAsync(byte[] zip)
    {
        var open = await Import.OpenFoundryZipAsync(new MemoryStream(zip));
        Assert.IsFalse(open.Success);
        Assert.IsNull(open.Zip);
        return open.Error;
    }

    // ----- The scenes and their images -----

    [TestMethod]
    public async Task OpenFoundryZipAsync_SceneAndImageAtTheTopLevel_ListsTheSceneWithItsImage()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        await using var zip = await OpenAsync(Zip(
            ("scene.json", Text(Scene("ground floor.webp"))),
            ("ground floor.webp", Png(7200, 5800))));

        var scene = zip.Scenes.Single();
        Assert.AreEqual("Ground Floor", scene.Name);
        Assert.AreEqual("scene.json", scene.Path);
        Assert.AreEqual("ground floor.webp", scene.ImagePath);
        Assert.IsNull(scene.Error);
    }

    [TestMethod]
    public async Task OpenFoundryZipAsync_SceneAndImageInAFolder_ListsThemByTheirPaths()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        await using var zip = await OpenAsync(Zip(
            ("scenes/ground.json", Text(Scene("scenes/ground/ground floor.webp"))),
            ("scenes/ground/ground floor.webp", Png(7200, 5800)),
            ("scenes/ground/notes.txt", Text("the GM's notes"))));

        var scene = zip.Scenes.Single();
        Assert.AreEqual("Ground Floor", scene.Name);
        Assert.AreEqual("scenes/ground.json", scene.Path);
        Assert.AreEqual("scenes/ground/ground floor.webp", scene.ImagePath);
        Assert.IsNull(scene.Error);
    }

    [TestMethod]
    public async Task OpenFoundryZipAsync_SceneWithoutAName_ShowsTheFileName()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        await using var zip = await OpenAsync(Zip(("scenes/ground.json", Text("""
            {"width":1000,"height":1000,"grid":{"size":100},"walls":[]}
            """))));

        var scene = zip.Scenes.Single();
        Assert.AreEqual("ground", scene.Name, "the file name without its extension");
        Assert.IsNull(scene.ImagePath);
        Assert.IsNull(scene.Error, "a scene naming no image in a zip without one imports without one");
    }

    [TestMethod]
    public async Task OpenFoundryZipAsync_ImageNamedByTheScene_WinsAmongSeveralIgnoringCase()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        await using var zip = await OpenAsync(Zip(
            ("scene.json", Text(Scene("map.png"))),
            ("other.png", Png()),
            ("MAP.PNG", Png()),
            ("notes.txt", Text("x"))));

        var scene = zip.Scenes.Single();
        Assert.AreEqual("MAP.PNG", scene.ImagePath, "the name matches ignoring case");
        Assert.IsNull(scene.Error);
    }

    [TestMethod]
    public async Task OpenFoundryZipAsync_TheOnlyImage_GoesToTheScenesThatDoNotNameIt()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        await using var zip = await OpenAsync(Zip(
            ("a.json", Text(Scene())),
            ("b.json", Text(Scene("gone.webp"))),
            ("shared.png", Png())));

        Assert.AreEqual(2, zip.Scenes.Count);
        Assert.AreEqual("shared.png", zip.Scenes[0].ImagePath, "the scene names no image: the zip's only one");
        Assert.IsNull(zip.Scenes[0].Error);
        Assert.AreEqual("shared.png", zip.Scenes[1].ImagePath, "the scene's own image isn't there, but the zip holds one image");
        Assert.IsNull(zip.Scenes[1].Error);
    }

    [TestMethod]
    public async Task OpenFoundryZipAsync_SameImageNameInTwoFolders_TheScenesOwnFolderWins()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        await using var zip = await OpenAsync(Zip(
            ("a/a.json", Text(Scene("map.png"))),
            ("c/c.json", Text(Scene("map.png"))),
            ("a/map.png", Png()),
            ("b/map.png", Png())));

        Assert.AreEqual("a/map.png", zip.Scenes[0].ImagePath, "the match in the scene's own folder");
        Assert.IsNull(zip.Scenes[0].Error);
        Assert.IsNull(zip.Scenes[1].ImagePath);
        Assert.AreEqual("The zip holds several images named map.png.", zip.Scenes[1].Error,
            "the folder match leaves none, so there are several");
    }

    [TestMethod]
    public async Task OpenFoundryZipAsync_TheOnlyImageNamedByAnotherScene_TheOtherSceneGetsAnError()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        await using var zip = await OpenAsync(Zip(
            ("a.json", Text(Scene("map.png"))),
            ("b.json", Text(Scene())),
            ("map.png", Png())));

        Assert.AreEqual("map.png", zip.Scenes[0].ImagePath, "the scene that names it");
        Assert.IsNull(zip.Scenes[0].Error);
        Assert.IsNull(zip.Scenes[1].ImagePath);
        Assert.AreEqual("The scene names no image, and the zip's only image is another scene's.", zip.Scenes[1].Error);
    }

    [TestMethod]
    public async Task OpenFoundryZipAsync_SameImageNameInTwoFolders_TheScenesPathForItDecides()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        await using var zip = await OpenAsync(Zip(
            ("attic.json", Text(Scene("worlds/house/attic%20rooms/map.webp?v=2"))),
            ("cellar.json", Text(Scene("worlds/house/Cellar/map.webp"))),
            ("map.webp", Png()),
            ("attic rooms/map.webp", Png()),
            ("cellar/map.webp", Png())));

        Assert.AreEqual("attic rooms/map.webp", zip.Scenes[0].ImagePath);
        Assert.AreEqual("cellar/map.webp", zip.Scenes[1].ImagePath, "not the one next to the .json");
    }

    [TestMethod]
    public async Task OpenFoundryZipAsync_ImageOfAKindThreaDoesNotTake_SaysSo()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        await using var zip = await OpenAsync(Zip(
            ("scene.json", Text(Scene("map.avif"))),
            ("map.avif", Text("x")),
            ("thumbnail.png", Png())));

        var scene = zip.Scenes.Single();
        Assert.IsNull(scene.ImagePath, "the thumbnail doesn't stand in for it");
        Assert.AreEqual("The scene's image (map.avif) isn't a PNG, JPEG or WebP image.", scene.Error);
    }

    // ----- What the zip doesn't hold -----

    [TestMethod]
    public async Task OpenFoundryZipAsync_NoScene_SaysSo()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        Assert.AreEqual("That zip holds no Foundry scene.",
            await OpenErrorAsync(Zip(("notes.txt", Text("x")), ("image.png", Png()))));
    }

    [TestMethod]
    public async Task OpenFoundryZipAsync_JsonRefusedForAnotherReason_ShowsThatReason()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        Assert.AreEqual("The scene has no grid size.",
            await OpenErrorAsync(Zip(("broken.json", Text("""{"walls":[],"width":100,"height":100,"grid":{"size":0}}""")))));
    }

    [TestMethod]
    public async Task OpenFoundryZipAsync_ASceneThatCannotBeUsed_IsListedWithItsReason()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        await using var zip = await OpenAsync(Zip(
            ("broken.json", Text("""{"walls":[],"width":100,"height":100,"grid":{"size":0}}""")),
            ("scene.json", Text(Scene()))));

        Assert.AreEqual(2, zip.Scenes.Count, "so the other one isn't imported as if it were alone");
        Assert.AreEqual("broken", zip.Scenes[0].Name);
        var result = await Import.ImportFoundryZipAsync(zip, zip.Scenes[0], null, null);
        Assert.AreEqual("The scene has no grid size.", result.Error);
    }

    [TestMethod]
    public async Task OpenFoundryZipAsync_JsonThatIsNotAScene_IsSkipped()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        await using var zip = await OpenAsync(Zip(
            ("notes.json", Text("""{"a":1}""")),
            ("scene.json", Text(Scene()))));

        var scene = zip.Scenes.Single();
        Assert.AreEqual("scene.json", scene.Path);
    }

    [TestMethod]
    public async Task OpenFoundryZipAsync_SceneNamingAnImageTheZipLacks_SaysSo()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        await using var zip = await OpenAsync(Zip(
            ("scene.json", Text(Scene("x.webp"))),
            ("a.png", Png()),
            ("b.jpg", Png())));

        var scene = zip.Scenes.Single();
        Assert.IsNull(scene.ImagePath);
        Assert.AreEqual("The zip doesn't hold the scene's image (x.webp).", scene.Error);
    }

    [TestMethod]
    public async Task OpenFoundryZipAsync_SeveralScenes_AreListedInPathOrder()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        await using var zip = await OpenAsync(Zip(
            ("b.json", Text(Scene(name: "Beta"))),
            ("a.json", Text(Scene(name: "Alpha"))),
            ("dir/c.json", Text(Scene(name: "Gamma")))));

        CollectionAssert.AreEqual(new[] { "a.json", "b.json", "dir/c.json" }, zip.Scenes.Select(scene => scene.Path).ToArray());
        CollectionAssert.AreEqual(new[] { "Alpha", "Beta", "Gamma" }, zip.Scenes.Select(scene => scene.Name).ToArray());
    }

    // ----- Zips the import refuses -----

    [TestMethod]
    public async Task OpenFoundryZipAsync_ModuleZip_SaysFoundryModulesArentSupported()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        Assert.AreEqual("That zip is a Foundry module (module.json): Foundry modules aren't supported.",
            await OpenErrorAsync(Zip(("module.json", Text("""{"name":"my-module","version":1}""")), ("scripts/x.js", Text("//")))));
    }

    [TestMethod]
    public async Task OpenFoundryZipAsync_UniversalVttZip_SaysToUnzipItAndImportItAlone()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        Assert.AreEqual("That zip holds a Universal VTT file (map.dd2vtt): unzip it and import the file on its own.",
            await OpenErrorAsync(Zip(("map.dd2vtt", Text("""{"resolution":{"map_size":{"x":10,"y":10}}}""")))));
    }

    [TestMethod]
    public async Task OpenFoundryZipAsync_CorruptZip_SaysItCannotBeRead()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        Assert.AreEqual(FoundryZip.NotReadableMessage, await OpenErrorAsync(Text("this is not a zip at all")));

        // A zip whose scene entry's bytes are scrambled: reading the entry fails
        var bytes = Zip(("scene.json", Text(Scene())));
        for (var i = 40; i < Math.Min(bytes.Length, 64); i++)
            bytes[i] ^= 0xFF;
        Assert.AreEqual(FoundryZip.NotReadableMessage, await OpenErrorAsync(bytes));
    }

    [TestMethod]
    [DataRow("pack.zip")]
    [DataRow("archive.7z")]
    [DataRow("data.tar.gz")]
    [DataRow("backup.rar")]
    [DataRow("PACK.ZIP")]
    public async Task OpenFoundryZipAsync_NestedArchive_IsRefused(string name)
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        Assert.AreEqual($"That zip holds another archive ({name}): unzip it and import what it holds on its own.",
            await OpenErrorAsync(Zip(("scene.json", Text(Scene())), (name, Text("not really")))));
    }

    [TestMethod]
    public async Task OpenFoundryZipAsync_EncryptedEntry_IsRefused()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        Assert.AreEqual(FoundryZip.EncryptedMessage, await OpenErrorAsync(EncryptedZip()));
    }

    // A zip holding one stored entry whose general purpose bit flag (0x0001, "encrypted") is set in
    // both the local and the central directory headers: ZipArchive reports it encrypted
    private static byte[] EncryptedZip()
    {
        var name = "secret.txt"u8.ToArray();
        var data = "hello"u8.ToArray();
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        // The local file header
        writer.Write(0x04034b50u);
        writer.Write((ushort)20);    // version needed
        writer.Write((ushort)1);     // flags: encrypted
        writer.Write((ushort)0);     // stored
        writer.Write((ushort)0);     // time
        writer.Write((ushort)0);     // date
        writer.Write((uint)0);       // crc
        writer.Write((uint)data.Length);
        writer.Write((uint)data.Length);
        writer.Write((ushort)name.Length);
        writer.Write((ushort)0);     // extra
        writer.Write(name);
        writer.Write(data);
        var centralOffset = stream.Position;
        // The central directory entry
        writer.Write(0x02014b50u);
        writer.Write((ushort)20);    // version made by
        writer.Write((ushort)20);    // version needed
        writer.Write((ushort)1);     // flags: encrypted
        writer.Write((ushort)0);     // stored
        writer.Write((ushort)0);     // time
        writer.Write((ushort)0);     // date
        writer.Write((uint)0);       // crc
        writer.Write((uint)data.Length);
        writer.Write((uint)data.Length);
        writer.Write((ushort)name.Length);
        writer.Write((ushort)0);     // extra
        writer.Write((ushort)0);     // comment
        writer.Write((ushort)0);     // disk start
        writer.Write((ushort)0);     // internal attributes
        writer.Write((uint)0);       // external attributes
        writer.Write((uint)0);       // local header offset
        writer.Write(name);
        var centralSize = (uint)(stream.Position - centralOffset);
        // The end of central directory
        writer.Write(0x06054b50u);
        writer.Write((ushort)0);     // disk
        writer.Write((ushort)0);     // disk with the central directory
        writer.Write((ushort)1);     // entries on this disk
        writer.Write((ushort)1);     // entries
        writer.Write(centralSize);
        writer.Write((uint)centralOffset);
        writer.Write((ushort)0);     // comment
        return stream.ToArray();
    }

    [TestMethod]
    public async Task OpenFoundryZipAsync_TooManyEntries_IsRefused()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        var entries = Enumerable.Range(0, FoundryZip.MaxEntries + 1)
            .Select(i => ($"file{i:D4}.txt", Text("x"))).ToArray();
        Assert.AreEqual(FoundryZip.TooManyEntriesMessage, await OpenErrorAsync(Zip(entries)));
    }

    [TestMethod]
    public async Task OpenFoundryZipAsync_HugeDirectory_IsRefusedWhateverCountItStates()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        // 1.5 MB of directory, and an end record that says it holds one entry
        var bytes = Zip([.. Enumerable.Range(0, 20_000).Select(i => ($"a-rather-long-file-name-{i:D6}.txt", Array.Empty<byte>()))]);
        bytes[^14] = bytes[^12] = 1;
        bytes[^13] = bytes[^11] = 0;
        Assert.AreEqual(FoundryZip.TooManyEntriesMessage, await OpenErrorAsync(bytes));
    }

    [TestMethod]
    public async Task OpenFoundryZipAsync_SceneJsonOverTheLimit_IsRefused()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        // A scene JSON over the map file limit that compresses to next to nothing
        var filler = new string('A', (int)UniversalVtt.MaxFileBytes + 1024);
        var json = $"{{\"name\":\"Big\",\"width\":1000,\"height\":1000,\"grid\":{{\"size\":100}},\"walls\":[],\"extra\":\"{filler}\"}}";
        Assert.AreEqual(MapImportService.TooLargeMessage, await OpenErrorAsync(Zip(("big.json", Text(json)))));
    }

    [TestMethod]
    public async Task OpenFoundryZipAsync_JsonFilesOverTheLimitTogether_IsRefused()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        // Each is under the map file limit and none is a scene: what is read still counts
        var big = Text($"{{\"extra\":\"{new string('A', 40 * 1024 * 1024)}\"}}");
        Assert.AreEqual(FoundryZip.ScenesTooLargeMessage,
            await OpenErrorAsync(Zip(("a.json", big), ("b.json", big), ("c.json", big), ("scene.json", Text(Scene())))));
    }

    [TestMethod]
    public async Task ImportFoundryZipAsync_ImageOverTheLimit_StoresNothing()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);
        var bigImage = new byte[MapImageService.MaxBytes + 1];
        Array.Fill(bigImage, (byte)'B');

        await using var zip = await OpenAsync(Zip(("scene.json", Text(Scene())), ("big.png", bigImage)));
        var scene = zip.Scenes.Single();
        Assert.AreEqual("big.png", scene.ImagePath, "the zip's only image");

        var result = await Import.ImportFoundryZipAsync(zip, scene, null, null);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Error, MapImageService.TooLargeMessage);
        Assert.AreEqual(0, (await MapDal.GetMapsByOwnerAsync(Gm)).Count, "no map was saved");
    }

    // ----- Entry paths -----

    [TestMethod]
    public async Task OpenFoundryZipAsync_DotDotEntry_IsIgnored()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        await using var zip = await OpenAsync(Zip(
            ("scene.json", Text(Scene())),
            ("../outside.png", Png()),
            ("inside.png", Png())));

        var scene = zip.Scenes.Single();
        Assert.AreEqual("inside.png", scene.ImagePath, "the ../ entry is ignored, so inside.png is the only image");
    }

    [TestMethod]
    public async Task OpenFoundryZipAsync_MacOsAndHiddenFiles_AreIgnored()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        await using var zip = await OpenAsync(Zip(
            ("scene.json", Text(Scene("ground floor.webp"))),
            ("ground floor.webp", Png()),
            ("__MACOSX/scene.json", Text(Scene(name: "Junk"))),
            ("__MACOSX/._scene.json", Text("x")),
            (".hidden.png", Png()),
            (".DS_Store", Text("x")),
            ("folder/", Text(""))));

        var scene = zip.Scenes.Single();
        Assert.AreEqual("Ground Floor", scene.Name);
        Assert.AreEqual("ground floor.webp", scene.ImagePath);
    }

    [TestMethod]
    public async Task OpenFoundryZipAsync_BackslashPaths_AreReadAsSlashes()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        await using var zip = await OpenAsync(Zip(
            (@"scenes\ground.json", Text(Scene("scenes/ground/ground.webp"))),
            (@"scenes\ground\ground.webp", Png())));

        var scene = zip.Scenes.Single();
        Assert.AreEqual("scenes/ground.json", scene.Path);
        Assert.AreEqual("scenes/ground/ground.webp", scene.ImagePath);

        // The import opens the entry by its normalized path
        var result = await Import.ImportFoundryZipAsync(zip, scene, null, null);
        Assert.IsTrue(result.Success, result.Error);
    }

    // ----- Who may -----

    [TestMethod]
    public async Task OpenFoundryZipAsync_Player_IsRefused()
    {
        Init();
        SignIn(Player, Roles.Player);

        var open = await Import.OpenFoundryZipAsync(new MemoryStream(Zip(("scene.json", Text(Scene())))));

        Assert.AreEqual(MapImportService.NotAllowedMessage, open.Error);
        Assert.IsNull(open.Zip);
    }

    [TestMethod]
    public async Task ImportFoundryZipAsync_Player_IsRefused()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);
        await using var zip = await OpenAsync(Zip(("scene.json", Text(Scene("ground floor.webp"))), ("ground floor.webp", Png())));

        SignIn(Player, Roles.Player);
        var result = await Import.ImportFoundryZipAsync(zip, zip.Scenes[0], null, null);

        Assert.AreEqual(MapImportService.NotAllowedMessage, result.Error);
    }

    // ----- The same map as the two loose files -----

    [TestMethod]
    public async Task ImportFoundryZipAsync_NewAndReImported_IsTheMapTheLooseFilesMake()
    {
        Init();
        SignIn(Gm, Roles.GameMaster);

        // The loose files: a new map, then a re-import into it
        var loose = await Import.ImportFoundryAsync(StreamOf(Scene("scenes/ground/ground floor.webp")), () => new MemoryStream(Png(7200, 5800)), null, null, null);
        Assert.IsTrue(loose.Success, loose.Error);
        var looseAgain = await Import.ImportFoundryAsync(StreamOf(Scene("scenes/ground/ground floor.webp")), () => new MemoryStream(Png(7200, 5800)), loose.MapId, null, null);
        Assert.IsTrue(looseAgain.Success, looseAgain.Error);

        // The same scene and image in a zip: the same two imports
        await using var zip = await OpenAsync(Zip(
            ("scenes/ground.json", Text(Scene("scenes/ground/ground floor.webp"))),
            ("scenes/ground/ground floor.webp", Png(7200, 5800))));
        var zipped = await Import.ImportFoundryZipAsync(zip, zip.Scenes[0], null, null);
        Assert.IsTrue(zipped.Success, zipped.Error);
        var zippedAgain = await Import.ImportFoundryZipAsync(zip, zip.Scenes[0], zipped.MapId, null);
        Assert.IsTrue(zippedAgain.Success, zippedAgain.Error);

        var looseMap = await MapDal.GetMapAsync(looseAgain.MapId!.Value);
        var zipMap = await MapDal.GetMapAsync(zippedAgain.MapId!.Value);
        Assert.AreEqual("Ground Floor", zipMap.Name);
        Assert.AreEqual(JsonOf(looseMap.Document), JsonOf(zipMap.Document), "the documents are the same, random ids aside");
    }

    // The document as JSON, every Guid-shaped string (the random ids) made one value
    private static string JsonOf(MapDocumentDto document) => Normalize(JsonSerializer.SerializeToElement(document)).ToString();

    private static JsonElement Normalize(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => JsonSerializer.SerializeToElement(
            element.EnumerateObject().ToDictionary(property => property.Name, property => Normalize(property.Value))),
        JsonValueKind.Array => JsonSerializer.SerializeToElement(element.EnumerateArray().Select(Normalize).ToList()),
        JsonValueKind.String when element.GetString() is { } text && Guid.TryParseExact(text, "D", out _) =>
            JsonSerializer.SerializeToElement("00000000-0000-0000-0000-000000000000"),
        _ => element
    };

    // ----- The chooser -----

    [TestMethod]
    [DataRow("dungeon.zip")]
    [DataRow("DUNGEON.ZIP")]
    public void Choose_ZipAlone_IsASuccessfulChoice(string name)
    {
        var choice = MapImportFiles.Choose([name]);
        Assert.IsTrue(choice.Success, choice.Error);
        Assert.AreEqual(0, choice.MapFileIndex);
        Assert.IsNull(choice.ImageFileIndex);
        Assert.IsTrue(choice.IsZip);
        Assert.IsFalse(choice.IsFoundryScene);
    }

    [TestMethod]
    [DataRow(new string[] { "dungeon.zip", "ground floor.webp" }, MapImportFiles.ZipWithOthersMessage)]
    [DataRow(new string[] { "dungeon.zip", "other.zip" }, MapImportFiles.ZipWithOthersMessage)]
    [DataRow(new string[] { "scene.json", "dungeon.zip" }, MapImportFiles.ZipWithOthersMessage)]
    public void Choose_ZipWithAnyOtherFile_IsRefused(string[] names, string message)
    {
        var choice = MapImportFiles.Choose(names);
        Assert.IsFalse(choice.Success);
        Assert.AreEqual(message, choice.Error);
        Assert.AreEqual(-1, choice.MapFileIndex);
    }
}
