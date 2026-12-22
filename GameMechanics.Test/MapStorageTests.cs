using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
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
/// Battle map stage 2 (design/BATTLE_MAP.md "Map", "Images"): the map library's storage, the map
/// images (stored once per hash, streamed), the upload checks, and who may do what.
/// </summary>
[TestClass]
public class MapStorageTests : TestBase
{
    private const int Gm = 10, OtherGm = 11, Player = 12, Admin = 13;

    protected override void ConfigureAdditionalServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services) =>
        services.AddGameMechanics();

    private IMapDal MapDal => Services!.GetRequiredService<IMapDal>();
    private IMapImageDal ImageDal => Services!.GetRequiredService<IMapImageDal>();
    private MapImageService ImageService => Services!.GetRequiredService<MapImageService>();
    private IDataPortal<MapEdit> MapPortal => Services!.GetRequiredService<IDataPortal<MapEdit>>();
    private IDataPortal<MapList> ListPortal => Services!.GetRequiredService<IDataPortal<MapList>>();

    private void Init() => InitServices(seedData: false);
    private void SignInAsGm(int id = Gm) => SignIn(id, Roles.GameMaster);
    private void SignInAsPlayer() => SignIn(Player, Roles.Player);
    private void SignInAsAdmin() => SignIn(Admin, Roles.Administrator);

    private static Task Denied(Func<Task> action) => Assert.ThrowsAsync<Csla.Security.SecurityException>(action);

    private async Task<MapEdit> NewMapAsync(string name)
    {
        var map = await MapPortal.CreateAsync();
        map.Name = name;
        return await map.SaveAsync();
    }

    private static MapImageDto ImageInfo(byte[] bytes, int uploadedBy = Gm) => new()
    {
        Hash = Convert.ToHexStringLower(SHA256.HashData(bytes)),
        ContentType = MapImageHeader.Png,
        Width = 100,
        Height = 50,
        Length = bytes.Length,
        UploadedByPlayerId = uploadedBy
    };

    private static async Task<byte[]> ReadAllAsync(Stream stream)
    {
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        return copy.ToArray();
    }

    // ----- IMapDal -----

    [TestMethod]
    public async Task SaveMapAsync_NewMap_RoundTripsDocument()
    {
        Init();
        var layerId = Guid.NewGuid();
        var map = new MapDto
        {
            OwnerPlayerId = Gm,
            Name = "Chirfa level 1",
            Document = new MapDocumentDto
            {
                Grid = new MapGridDto { WidthSquares = 40, HeightSquares = 30, PixelsPerSquare = 100, OffsetX = 12.5, MetersPerSquare = 1.5 },
                AmbientLight = 0.25,
                BakedLighting = true,
                Layers = [new MapLayerDto { Id = layerId, Name = "Walls", Kind = MapLayerKind.Walls, VisibleToPlayers = false, Order = 3 }],
                Walls = [new MapWallDto { Id = Guid.NewGuid(), LayerId = layerId, A = new() { X = 1, Y = 2 }, B = new() { X = 3, Y = 2 }, Door = MapDoorKind.Secret, DoorState = MapDoorState.Locked, Sight = MapWallRestriction.Limited, Cover = MapWallCover.ThreeQuarters }],
                Lights = [new MapLightDto { Id = Guid.NewGuid(), LayerId = layerId, Position = new() { X = 5, Y = 5 }, BrightRadius = 4, DimRadius = 8, Color = "#FFCC88", Angle = 90, Rotation = 45, On = false }],
                Regions = [new MapRegionDto { Id = Guid.NewGuid(), LayerId = layerId, Name = "Pit", Shape = MapRegionShape.Circle, Points = [new() { X = 7, Y = 7 }], Radius = 1.5, Terrain = MapTerrain.Difficult }],
                Notes = [new MapNoteDto { Id = Guid.NewGuid(), LayerId = layerId, Position = new() { X = 1, Y = 1 }, Text = "Trap here" }]
            }
        };

        var saved = await MapDal.SaveMapAsync(map);
        var loaded = await MapDal.GetMapAsync(saved.Id);

        Assert.IsTrue(saved.Id > 0);
        Assert.AreEqual(1, loaded.Version);
        Assert.AreEqual("Chirfa level 1", loaded.Name);
        Assert.AreEqual(Gm, loaded.OwnerPlayerId);
        Assert.AreEqual(40, loaded.Document.Grid.WidthSquares);
        Assert.AreEqual(12.5, loaded.Document.Grid.OffsetX);
        Assert.AreEqual(0.25, loaded.Document.AmbientLight);
        Assert.IsTrue(loaded.Document.BakedLighting);
        Assert.AreEqual(MapDoorKind.Secret, loaded.Document.Walls[0].Door);
        Assert.AreEqual(MapDoorState.Locked, loaded.Document.Walls[0].DoorState);
        Assert.AreEqual(MapWallRestriction.Limited, loaded.Document.Walls[0].Sight);
        Assert.AreEqual(MapWallCover.ThreeQuarters, loaded.Document.Walls[0].Cover);
        Assert.AreEqual(3, loaded.Document.Walls[0].B.X);
        Assert.IsFalse(loaded.Document.Lights[0].On);
        Assert.AreEqual("#FFCC88", loaded.Document.Lights[0].Color);
        Assert.AreEqual(MapRegionShape.Circle, loaded.Document.Regions[0].Shape);
        Assert.AreEqual(MapTerrain.Difficult, loaded.Document.Regions[0].Terrain);
        Assert.AreEqual("Trap here", loaded.Document.Notes[0].Text);
    }

    [TestMethod]
    public async Task SaveMapAsync_StaleVersion_ThrowsConcurrencyException()
    {
        Init();
        var saved = await MapDal.SaveMapAsync(new MapDto { OwnerPlayerId = Gm, Name = "Keep" });
        var first = await MapDal.GetMapAsync(saved.Id);
        var second = await MapDal.GetMapAsync(saved.Id);

        first.Name = "Keep (first)";
        await MapDal.SaveMapAsync(first);
        second.Name = "Keep (second)";

        await Assert.ThrowsAsync<ConcurrencyException>(() => MapDal.SaveMapAsync(second));
        Assert.AreEqual("Keep (first)", (await MapDal.GetMapAsync(saved.Id)).Name);
        Assert.AreEqual(2, (await MapDal.GetMapAsync(saved.Id)).Version);
    }

    [TestMethod]
    public async Task SaveMapAsync_DeletedMap_ThrowsNotFound()
    {
        Init();
        var saved = await MapDal.SaveMapAsync(new MapDto { OwnerPlayerId = Gm, Name = "Keep" });
        await MapDal.DeleteMapAsync(saved.Id);

        await Assert.ThrowsAsync<NotFoundException>(() => MapDal.SaveMapAsync(saved));
        await Assert.ThrowsAsync<NotFoundException>(() => MapDal.GetMapAsync(saved.Id));
        Assert.IsNull(await MapDal.GetMapOwnerAsync(saved.Id));
    }

    [TestMethod]
    public async Task GetMapsByOwnerAsync_TwoOwners_ReturnsOnlyTheOwnersByName()
    {
        Init();
        await MapDal.SaveMapAsync(new MapDto { OwnerPlayerId = Gm, Name = "tavern", Document = new() { Grid = new() { WidthSquares = 12, HeightSquares = 9 } } });
        await MapDal.SaveMapAsync(new MapDto { OwnerPlayerId = OtherGm, Name = "Other's" });
        await MapDal.SaveMapAsync(new MapDto { OwnerPlayerId = Gm, Name = "Bridge" });

        var maps = await MapDal.GetMapsByOwnerAsync(Gm);

        CollectionAssert.AreEqual(new[] { "Bridge", "tavern" }, maps.Select(m => m.Name).ToArray());
        Assert.AreEqual(12, maps[1].WidthSquares);
        Assert.AreEqual(9, maps[1].HeightSquares);
    }

    [TestMethod]
    public async Task GetUsesAsync_ImagePlaced_ReturnsOwnersOfMapsUsingIt()
    {
        Init();
        var doc = MapEdit.NewDocument();
        doc.Images.Add(new MapImagePlacementDto { Id = Guid.NewGuid(), LayerId = doc.Layers[0].Id, ImageId = 7 });
        await MapDal.SaveMapAsync(new MapDto { OwnerPlayerId = OtherGm, Name = "Uses 7", Document = doc });
        await MapDal.SaveMapAsync(new MapDto { OwnerPlayerId = Gm, Name = "No image" });

        CollectionAssert.AreEqual(new[] { OtherGm }, (await ImageDal.GetUsesAsync(7)).MapOwnerIds);
        Assert.IsEmpty((await ImageDal.GetUsesAsync(8)).MapOwnerIds);
    }

    // ----- IMapImageDal -----

    [TestMethod]
    public async Task AddOrGetAsync_SameHashTwice_StoresOnce()
    {
        Init();
        var bytes = MapImageHeaderTests.Png(100, 50);

        var first = await ImageDal.AddOrGetAsync(ImageInfo(bytes), new MemoryStream(bytes));
        var second = await ImageDal.AddOrGetAsync(ImageInfo(bytes), new MemoryStream(bytes));
        var otherGms = await ImageDal.AddOrGetAsync(ImageInfo(bytes, uploadedBy: OtherGm), new MemoryStream(bytes));

        Assert.AreEqual(first.Id, second.Id);
        Assert.AreNotEqual(first.Id, otherGms.Id, "stored once per hash and uploader");
        Assert.AreEqual(OtherGm, otherGms.UploadedByPlayerId);
        await using var stream = await ImageDal.OpenReadAsync(first.Id);
        Assert.IsNotNull(stream);
        CollectionAssert.AreEqual(bytes, await ReadAllAsync(stream));
    }

    [TestMethod]
    public async Task AddOrGetAsync_LargeImage_StreamsBytesIntact()
    {
        Init();
        var bytes = new byte[3 * 1024 * 1024 + 17];
        new Random(5).NextBytes(bytes);

        var stored = await ImageDal.AddOrGetAsync(ImageInfo(bytes), new MemoryStream(bytes));
        await using var stream = await ImageDal.OpenReadAsync(stored.Id);

        Assert.AreEqual(bytes.LongLength, stream!.Length);
        CollectionAssert.AreEqual(bytes, await ReadAllAsync(stream));
        Assert.AreEqual(bytes.LongLength, (await ImageDal.GetInfoAsync(stored.Id))!.Length);
    }

    [TestMethod]
    public async Task AddOrGetAsync_FewerBytesThanLength_StoresNothing()
    {
        Init();
        var bytes = MapImageHeaderTests.Png(100, 50);
        var info = ImageInfo(bytes);
        info.Length = bytes.Length + 10;

        await Assert.ThrowsAsync<OperationFailedException>(() => ImageDal.AddOrGetAsync(info, new MemoryStream(bytes)));
        Assert.IsNull(await ImageDal.GetInfoByHashAsync(info.Hash, info.UploadedByPlayerId));
    }

    [TestMethod]
    public async Task OpenReadAsync_NoSuchImage_ReturnsNull()
    {
        Init();
        Assert.IsNull(await ImageDal.OpenReadAsync(12345));
        Assert.IsNull(await ImageDal.GetInfoAsync(12345));
    }

    // ----- MapImageService -----

    [TestMethod]
    [DataRow("png")]
    [DataRow("jpeg")]
    [DataRow("webp")]
    public async Task UploadAsync_Image_StoresItWithTypeAndSize(string kind)
    {
        Init();
        SignInAsGm();
        var (bytes, type) = kind switch
        {
            "png" => (MapImageHeaderTests.Png(4000, 3000), MapImageHeader.Png),
            "jpeg" => (MapImageHeaderTests.Jpeg(4000, 3000), MapImageHeader.Jpeg),
            _ => (MapImageHeaderTests.WebPLossy(4000, 3000), MapImageHeader.WebP)
        };

        var result = await ImageService.UploadAsync(new MemoryStream(bytes));

        Assert.IsTrue(result.Success, result.Error);
        Assert.IsFalse(result.AlreadyStored);
        var stored = (await ImageDal.GetInfoAsync(result.Image!.Id))!;
        Assert.AreEqual(type, stored.ContentType);
        Assert.AreEqual(4000, stored.Width);
        Assert.AreEqual(3000, stored.Height);
        Assert.AreEqual(Gm, stored.UploadedByPlayerId);
        Assert.AreEqual(Convert.ToHexStringLower(SHA256.HashData(bytes)), stored.Hash);
    }

    [TestMethod]
    public async Task UploadAsync_SameImageTwice_ReturnsTheStoredOne()
    {
        Init();
        SignInAsGm();
        var bytes = MapImageHeaderTests.Png(640, 480);
        var first = await ImageService.UploadAsync(new MemoryStream(bytes));

        var second = await ImageService.UploadAsync(new MemoryStream(bytes));

        Assert.IsTrue(second.AlreadyStored);
        Assert.AreEqual(first.Image!.Id, second.Image!.Id);
    }

    [TestMethod]
    public async Task UploadAsync_SameImageByAnotherGm_IsTheirsToUse()
    {
        Init();
        SignInAsGm();
        var bytes = MapImageHeaderTests.Png(640, 480);
        var first = await ImageService.UploadAsync(new MemoryStream(bytes));

        SignInAsGm(OtherGm);
        var second = await ImageService.UploadAsync(new MemoryStream(bytes));

        Assert.IsTrue(second.Success, second.Error);
        Assert.IsFalse(second.AlreadyStored, "another GM's copy doesn't count as theirs");
        Assert.AreNotEqual(first.Image!.Id, second.Image!.Id);
        await using var read = await ImageService.ReadAsync(second.Image.Id);
        Assert.AreEqual(MapImageReadStatus.Ok, read.Status);
    }

    [TestMethod]
    public async Task UploadAsync_NotAnImage_IsRefused()
    {
        Init();
        SignInAsGm();
        var result = await ImageService.UploadAsync(new MemoryStream("GIF89a.........."u8.ToArray()));

        Assert.IsFalse(result.Success);
        Assert.AreEqual(MapImageService.NotAnImageMessage, result.Error);
    }

    [TestMethod]
    public async Task UploadAsync_Empty_IsRefused()
    {
        Init();
        SignInAsGm();
        var result = await ImageService.UploadAsync(new MemoryStream());
        Assert.AreEqual(MapImageService.EmptyMessage, result.Error);
    }

    [TestMethod]
    [DataRow(8193, 100)]
    [DataRow(100, 8193)]
    public async Task UploadAsync_MoreThanMaxPixels_IsRefused(int width, int height)
    {
        Init();
        SignInAsGm();
        var result = await ImageService.UploadAsync(new MemoryStream(MapImageHeaderTests.WebPExtended(width, height)));
        Assert.AreEqual(MapImageService.TooManyPixelsMessage, result.Error);
    }

    [TestMethod]
    public async Task UploadAsync_MaxPixels_IsStored()
    {
        Init();
        SignInAsGm();
        var result = await ImageService.UploadAsync(new MemoryStream(MapImageHeaderTests.Png(8192, 8192)));
        Assert.IsTrue(result.Success, result.Error);
    }

    [TestMethod]
    public async Task UploadAsync_MoreThanMaxBytes_IsRefused()
    {
        Init();
        SignInAsGm();
        var bytes = new byte[MapImageService.MaxBytes + 1];
        MapImageHeaderTests.Png(100, 100).CopyTo(bytes, 0);

        var result = await ImageService.UploadAsync(new MemoryStream(bytes));

        Assert.AreEqual(MapImageService.TooLargeMessage, result.Error);
    }

    [TestMethod]
    public async Task UploadAsync_PlayerWhoIsNotGm_IsRefused()
    {
        Init();
        SignInAsPlayer();
        var result = await ImageService.UploadAsync(new MemoryStream(MapImageHeaderTests.Png(10, 10)));
        Assert.AreEqual(MapImageService.NotAllowedMessage, result.Error);
    }

    [TestMethod]
    public async Task ReadAsync_WhoMaySee_UploaderMapOwnerAndAdmin()
    {
        Init();
        SignInAsGm();
        var bytes = MapImageHeaderTests.Png(300, 200);
        var imageId = (await ImageService.UploadAsync(new MemoryStream(bytes))).Image!.Id;

        // The uploader
        await using (var read = await ImageService.ReadAsync(imageId))
        {
            Assert.AreEqual(MapImageReadStatus.Ok, read.Status);
            CollectionAssert.AreEqual(bytes, await ReadAllAsync(read.Content!));
            Assert.AreEqual(MapImageHeader.Png, read.Info!.ContentType);
        }

        // Another GM, until a map of theirs uses it
        SignInAsGm(OtherGm);
        Assert.AreEqual(MapImageReadStatus.NotAllowed, (await ImageService.ReadAsync(imageId)).Status);
        var doc = MapEdit.NewDocument();
        doc.Images.Add(new MapImagePlacementDto { Id = Guid.NewGuid(), LayerId = doc.Layers[0].Id, ImageId = imageId });
        await MapDal.SaveMapAsync(new MapDto { OwnerPlayerId = OtherGm, Name = "Theirs", Document = doc });
        await using (var read = await ImageService.ReadAsync(imageId))
            Assert.AreEqual(MapImageReadStatus.Ok, read.Status);

        // A player, an administrator, nobody
        SignInAsPlayer();
        Assert.AreEqual(MapImageReadStatus.NotAllowed, (await ImageService.ReadAsync(imageId)).Status);
        SignInAsAdmin();
        await using (var read = await ImageService.ReadAsync(imageId))
            Assert.AreEqual(MapImageReadStatus.Ok, read.Status);
        SignOut();
        Assert.AreEqual(MapImageReadStatus.NotSignedIn, (await ImageService.ReadAsync(imageId)).Status);
        SignInAsGm();
        Assert.AreEqual(MapImageReadStatus.NotFound, (await ImageService.ReadAsync(imageId + 100)).Status);
    }

    // ----- MapEdit and MapList -----

    [TestMethod]
    public async Task CreateAsync_PlayerWhoIsNotGm_IsDenied()
    {
        Init();
        SignInAsPlayer();
        await Denied(() => MapPortal.CreateAsync());
    }

    [TestMethod]
    public async Task SaveAsync_NewMap_HasBackgroundLayerAndDefaults()
    {
        Init();
        SignInAsGm();

        var map = await NewMapAsync("  Tavern  ");
        var stored = await MapDal.GetMapAsync(map.Id);

        Assert.AreEqual("Tavern", stored.Name);
        Assert.AreEqual(Gm, stored.OwnerPlayerId);
        Assert.HasCount(1, stored.Document.Layers);
        Assert.AreEqual(MapLayerKind.Background, stored.Document.Layers[0].Kind);
        Assert.AreEqual(1.5, stored.Document.Grid.MetersPerSquare);
        Assert.AreEqual(MapGridKind.Square, stored.Document.Grid.Kind);
        Assert.AreEqual(1.0, stored.Document.AmbientLight);
        Assert.IsEmpty(stored.Document.Images);
    }

    [TestMethod]
    public async Task SaveAsync_NoName_IsNotSavable()
    {
        Init();
        SignInAsGm();
        var map = await MapPortal.CreateAsync();
        Assert.IsFalse(map.IsSavable);
    }

    [TestMethod]
    public async Task SaveAsync_BackgroundAndGrid_RoundTripsAndPlacesImageInSquares()
    {
        Init();
        SignInAsGm();
        var upload = await ImageService.UploadAsync(new MemoryStream(MapImageHeaderTests.Png(4000, 3000)));
        var map = await NewMapAsync("Chirfa");

        map.PixelsPerSquare = 100;
        map.OffsetX = 50;
        map.OffsetY = 0;
        map.SetBackgroundImage(upload.Image!.Id, upload.Image.Width, upload.Image.Height);
        map.MetersPerSquare = 3;
        map.AmbientLight = 0.4;
        map = await map.SaveAsync();

        var fetched = await MapPortal.FetchAsync(map.Id);
        Assert.AreEqual(upload.Image.Id, fetched.BackgroundImageId);
        Assert.AreEqual(4000, fetched.BackgroundPixelWidth);
        Assert.AreEqual(3000, fetched.BackgroundPixelHeight);
        Assert.AreEqual(40, fetched.WidthSquares); // (4000 - 50) / 100 rounded up
        Assert.AreEqual(30, fetched.HeightSquares);
        Assert.AreEqual(3, fetched.MetersPerSquare);
        Assert.AreEqual(0.4, fetched.AmbientLight);
        Assert.AreEqual((120.0, 90.0), fetched.SizeInMeters);

        var doc = (await MapDal.GetMapAsync(map.Id)).Document;
        var placement = doc.Images.Single();
        Assert.AreEqual(doc.Layers.Single(l => l.Kind == MapLayerKind.Background).Id, placement.LayerId);
        Assert.AreEqual(-0.5, placement.X);
        Assert.AreEqual(0, placement.Y);
        Assert.AreEqual(40, placement.Width);
        Assert.AreEqual(30, placement.Height);
    }

    [TestMethod]
    public async Task SaveAsync_ImportedBackgroundPlacementIsKeptWhileTheGridIsUnchanged()
    {
        // An import places the image at the scene's own size in squares, which is not exactly the
        // image's shape when the two differ; saving the map must not undo that
        Init();
        SignInAsGm();
        var upload = await ImageService.UploadAsync(new MemoryStream(MapImageHeaderTests.Png(3600, 2900)));
        var map = await NewMapAsync("Foundry scene");
        map.PixelsPerSquare = 100;
        map.SetBackgroundImage(upload.Image!.Id, 3600, 2900);
        map = await map.SaveAsync();

        var stored = await MapDal.GetMapAsync(map.Id);
        var placement = stored.Document.Images.Single();
        placement.X = 0.5;
        placement.Y = 1.25;
        placement.Width = 36;
        placement.Height = 28.4;
        placement.Rotation = 90;
        await MapDal.SaveMapAsync(stored);

        var fetched = await MapPortal.FetchAsync(map.Id);
        fetched.Name = "Renamed";
        fetched = await fetched.SaveAsync();

        var after = (await MapDal.GetMapAsync(fetched.Id)).Document.Images.Single();
        Assert.AreEqual(0.5, after.X);
        Assert.AreEqual(1.25, after.Y);
        Assert.AreEqual(36, after.Width);
        Assert.AreEqual(28.4, after.Height);
        Assert.AreEqual(90, after.Rotation);

        // Setting the image again places it again, even when it is the same one
        fetched.SetBackgroundImage(upload.Image.Id, 3600, 2900);
        fetched = await fetched.SaveAsync();
        var again = (await MapDal.GetMapAsync(fetched.Id)).Document.Images.Single();
        Assert.AreEqual(0, again.X);
        Assert.AreEqual(29, again.Height);
        Assert.IsFalse(fetched.IsDirty);

        // Changing the grid recomputes it
        fetched.PixelsPerSquare = 200;
        fetched = await fetched.SaveAsync();
        var rescaled = (await MapDal.GetMapAsync(fetched.Id)).Document.Images.Single();
        Assert.AreEqual(0, rescaled.X);
        Assert.AreEqual(0, rescaled.Y);
        Assert.AreEqual(18, rescaled.Width);
        Assert.AreEqual(14.5, rescaled.Height);
        Assert.AreEqual(0, rescaled.Rotation);
    }

    [TestMethod]
    public async Task SaveAsync_ClearBackground_RemovesThePlacement()
    {
        Init();
        SignInAsGm();
        var upload = await ImageService.UploadAsync(new MemoryStream(MapImageHeaderTests.Png(1000, 1000)));
        var map = await NewMapAsync("Bridge");
        map.SetBackgroundImage(upload.Image!.Id, 1000, 1000);
        map = await map.SaveAsync();

        map.ClearBackgroundImage();
        map = await map.SaveAsync();

        Assert.IsEmpty((await MapDal.GetMapAsync(map.Id)).Document.Images);
        Assert.IsNull((await MapPortal.FetchAsync(map.Id)).BackgroundImageId);
    }

    [TestMethod]
    public async Task SaveAsync_KeepsWhatThisObjectDoesNotCarry()
    {
        Init();
        SignInAsGm();
        var map = await NewMapAsync("Keep");
        // A later stage's walls, saved around this copy
        var stored = await MapDal.GetMapAsync(map.Id);
        stored.Document.Walls.Add(new MapWallDto { Id = Guid.NewGuid(), LayerId = stored.Document.Layers[0].Id });
        await MapDal.SaveMapAsync(stored);
        map = await MapPortal.FetchAsync(map.Id);

        map.Name = "Keep (renamed)";
        map = await map.SaveAsync();

        var after = await MapDal.GetMapAsync(map.Id);
        Assert.AreEqual("Keep (renamed)", after.Name);
        Assert.HasCount(1, after.Document.Walls);
    }

    [TestMethod]
    public async Task SaveAsync_ChangedElsewhereSinceLoaded_IsRefused()
    {
        Init();
        SignInAsGm();
        var map = await NewMapAsync("Keep");
        var first = await MapPortal.FetchAsync(map.Id);
        var second = await MapPortal.FetchAsync(map.Id);
        first.Name = "First";
        _ = await first.SaveAsync();
        second.Name = "Second";

        var ex = await Assert.ThrowsAsync<DataPortalException>(() => second.SaveAsync());

        Assert.IsInstanceOfType<ConcurrencyException>(ex.BusinessException);
        Assert.AreEqual("First", (await MapDal.GetMapAsync(map.Id)).Name);
    }

    [TestMethod]
    public async Task FetchAndDelete_AnotherGmsMap_AreDenied()
    {
        Init();
        SignInAsGm();
        var map = await NewMapAsync("Mine");

        SignInAsGm(OtherGm);
        await Denied(() => MapPortal.FetchAsync(map.Id));
        await Denied(() => MapPortal.DeleteAsync(map.Id));
        Assert.IsNotNull(await MapDal.GetMapOwnerAsync(map.Id));

        SignInAsPlayer();
        await Denied(() => MapPortal.FetchAsync(map.Id));
    }

    [TestMethod]
    public async Task FetchAsync_Administrator_IsAllowed()
    {
        Init();
        SignInAsGm();
        var map = await NewMapAsync("Mine");

        SignInAsAdmin();
        var fetched = await MapPortal.FetchAsync(map.Id);
        Assert.AreEqual("Mine", fetched.Name);
        fetched.Name = "Admin's edit";
        Assert.IsTrue(fetched.IsSavable);
    }

    [TestMethod]
    public async Task SaveAsync_LoadedByOwnerThenOwnerLosesGmRole_IsNotSavable()
    {
        Init();
        SignInAsGm();
        var map = await NewMapAsync("Mine");
        map.Name = "Changed";
        Assert.IsTrue(map.IsSavable);

        SignIn(Gm, Roles.Player);
        Assert.IsFalse(map.IsSavable);
    }

    [TestMethod]
    public async Task DeleteAsync_Owner_RemovesMapAndKeepsImage()
    {
        Init();
        SignInAsGm();
        var upload = await ImageService.UploadAsync(new MemoryStream(MapImageHeaderTests.Png(500, 500)));
        var map = await NewMapAsync("Gone");
        map.SetBackgroundImage(upload.Image!.Id, 500, 500);
        map = await map.SaveAsync();

        await MapPortal.DeleteAsync(map.Id);

        Assert.IsNull(await MapDal.GetMapOwnerAsync(map.Id));
        Assert.IsNotNull(await ImageDal.GetInfoAsync(upload.Image.Id));
    }

    [TestMethod]
    public async Task SaveAsync_AnotherGmsImage_IsRefused()
    {
        Init();
        SignInAsGm(OtherGm);
        var theirs = await ImageService.UploadAsync(new MemoryStream(MapImageHeaderTests.Png(64, 64)));

        SignInAsGm();
        var map = await NewMapAsync("Mine");
        map.SetBackgroundImage(theirs.Image!.Id, 64, 64);

        var ex = await Assert.ThrowsAsync<DataPortalException>(() => map.SaveAsync());
        Assert.IsInstanceOfType<Csla.Security.SecurityException>(ex.BusinessException);
    }

    [TestMethod]
    public async Task MapList_ReturnsTheCallersMapsOnly()
    {
        Init();
        SignInAsGm();
        await NewMapAsync("Mine B");
        await NewMapAsync("Mine A");
        SignInAsGm(OtherGm);
        await NewMapAsync("Theirs");

        SignInAsGm();
        var list = await ListPortal.FetchAsync();

        CollectionAssert.AreEqual(new[] { "Mine A", "Mine B" }, list.Select(m => m.Name).ToArray());
    }

    [TestMethod]
    public async Task MapList_PlayerWhoIsNotGm_IsDenied()
    {
        Init();
        SignInAsPlayer();
        await Denied(() => ListPortal.FetchAsync());
    }

    [TestMethod]
    [DataRow(4000, 0.0, 100.0, 40)]
    [DataRow(4000, 50.0, 100.0, 40)]
    [DataRow(4001, 0.0, 100.0, 41)]
    [DataRow(1000, 0.0, 70.0, 15)]
    public async Task FitGridToImage_ImageSizeOffsetAndScale_GivesSquaresCovering(int pixels, double offset, double pps, int expected)
    {
        Init();
        SignInAsGm();
        var map = await MapPortal.CreateAsync();
        map.PixelsPerSquare = pps;
        map.OffsetX = offset;

        map.SetBackgroundImage(1, pixels, pixels);

        Assert.AreEqual(expected, map.WidthSquares);
    }

    [TestMethod]
    public async Task SizeFitsImage_SizeSetByHand_IsFalse()
    {
        Init();
        SignInAsGm();
        var map = await MapPortal.CreateAsync();
        map.PixelsPerSquare = 100;
        map.SetBackgroundImage(1, 4000, 3000);
        Assert.IsTrue(map.SizeFitsImage);

        map.WidthSquares = 30;

        Assert.IsFalse(map.SizeFitsImage);
        map.FitGridToImage();
        Assert.IsTrue(map.SizeFitsImage);
    }
}
