using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Effects;
using GameMechanics.Effects.Behaviors;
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
/// Battle map stage 23 (design/BATTLE_MAP.md "Built (stage 23)"; Rocky 2026-12-08): a character's portrait
/// from another site is downloaded once (a fake site here) and stored as a map image; the map draws the copy;
/// a failed download keeps the URL; who may see the stored image is whoever may be shown the token.
/// </summary>
[TestClass]
public class MapPortraitTests : TestBase
{
    private const int Gm = 50, Alice = 101, Bob = 102, Stranger = 103;
    private const string AliaUrl = "https://img.example/alia.png";
    private const string LurkerUrl = "https://img.example/lurker.png";

    private FakeSite _site = new(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
    private readonly RecordedRequests _requests = new();

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
        // The fake site behind a fetcher that resolves its names to public addresses (the address
        // checks themselves are PortraitFetcherTests'), and the background asks recorded, not run
        var site = _site;
        services.AddSingleton(_ => new PortraitFetcher(site, (host, _) => Task.FromResult(host switch
        {
            "img.example" => new[] { IPAddress.Parse("93.184.216.34") },
            "inside.example" => new[] { IPAddress.Parse("10.1.2.3") },
            "boom.example" => throw new ArgumentException("The resolver fell over."),
            _ => Array.Empty<IPAddress>()
        })));
        services.AddSingleton<IPortraitDownloads>(_requests);
        // The image DAL with a hook before a portrait row is written (a race made to happen)
        services.AddScoped<IMapImageDal>(sp => new HookedImageDal(new Threa.Dal.Sqlite.MapImageDal(sp.GetRequiredService<Threa.Dal.Sqlite.SqliteDatabase>()), this));
    }

    private sealed record World(Guid TableId, int SceneId, int AlicePc, int BobPc, int HiddenNpc, int Plain);

    private ISceneDal SceneDal => Services!.GetRequiredService<ISceneDal>();
    private ITableDal TableDal => Services!.GetRequiredService<ITableDal>();
    private IMapImageDal ImageDal => Services!.GetRequiredService<IMapImageDal>();
    private ICharacterDal CharacterDal => Services!.GetRequiredService<ICharacterDal>();
    private PortraitStore Store => Services!.GetRequiredService<PortraitStore>();
    private MapImageService Images => Services!.GetRequiredService<MapImageService>();
    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();

    private void SignInAsGm() => SignIn(Gm, Roles.GameMaster);
    private void SignInAsPlayer(int id) => SignIn(id, Roles.Player);

    /// <summary>
    /// The GM's table with Alice's character (her portrait on img.example), Bob's, a hidden NPC with a
    /// portrait on img.example and a character with a portrait on this site; a 20 × 10 scene up. The fake
    /// site serves a PNG for every image. Signed in as the GM.
    /// </summary>
    private async Task<World> SetupAsync(Func<HttpRequestMessage, HttpResponseMessage>? site = null)
    {
        _site = new FakeSite(site ?? (_ => Png()));
        InitServices(seedData: false);
        var portal = Portal<CharacterEdit>();
        async Task<int> NewCharacterAsync(int playerId, string name, string imageUrl, bool npc = false, bool visible = true)
        {
            var c = portal.Create(playerId);
            c.Name = name;
            c.IsNpc = npc;
            c.VisibleToPlayers = visible;
            c.ImageUrl = imageUrl;
            return (await c.SaveAsync()).Id;
        }
        var alice = await NewCharacterAsync(Alice, "Alia", AliaUrl);
        var bob = await NewCharacterAsync(Bob, "Borin", "");
        var hidden = await NewCharacterAsync(Gm, "Lurker", LurkerUrl, npc: true, visible: false);
        var plain = await NewCharacterAsync(Gm, "Innkeeper", "/images/innkeeper.png", npc: true);
        var table = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        foreach (var (id, playerId) in new[] { (alice, Alice), (bob, Bob), (hidden, Gm), (plain, Gm) })
            await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = id, PlayerId = playerId, JoinedAt = DateTime.UtcNow });

        SignInAsGm();
        var map = await Portal<MapEdit>().CreateAsync();
        map.Name = "Keep";
        map.WidthSquares = 20;
        map.HeightSquares = 10;
        map = await map.SaveAsync();
        var sceneId = (await Portal<SceneActivator>().ExecuteAsync(table.Id, SceneActivation.FromMap, map.Id)).SceneId!.Value;
        _requests.Clear();
        return new World(table.Id, sceneId, alice, bob, hidden, plain);
    }

    private Task PlaceAsync(World w, int characterId, double x, double y) => Portal<TokenPlacer>().ExecuteAsync(w.TableId, characterId, x, y);

    private async Task<SceneView> ViewAsync(World w, int? player = null)
    {
        if (player is { } id)
            SignInAsPlayer(id);
        else
            SignInAsGm();
        try
        {
            return await Portal<SceneView>().FetchAsync(w.TableId);
        }
        finally
        {
            SignInAsGm();
        }
    }

    private static string? ImageOf(SceneView view, string name) => view.Tokens!.Single(t => t.Name == name).ImageUrl;

    private async Task<MapImageReadStatus> ReadAsAsync(int imageId, int? player)
    {
        if (player is { } id)
            SignInAsPlayer(id);
        else
            SignInAsGm();
        try
        {
            await using var read = await Images.ReadAsync(imageId);
            return read.Status;
        }
        finally
        {
            SignInAsGm();
        }
    }

    private static HttpResponseMessage Png() => new(HttpStatusCode.OK) { Content = new ByteArrayContent(MapImageHeaderTests.Png(96, 96)) };

    // ----- Downloading and storing -----

    [TestMethod]
    public async Task StoreAsync_PortraitOnAnotherSite_StoredAndTheMapDrawsTheCopy()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.AlicePc, 2.5, 2.5);
        Assert.AreEqual(AliaUrl, ImageOf(await ViewAsync(w), "Alia"), "the URL until it's stored");

        var updates = new List<MapUpdateMessage>();
        PortraitStoreResult result;
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(w.TableId, updates.Add))
            result = await Store.StoreAsync(w.AlicePc);

        Assert.AreEqual(PortraitStoreResult.Stored, result);
        var portrait = (await ImageDal.GetPortraitAsync(w.AlicePc))!;
        Assert.AreEqual(AliaUrl, portrait.SourceUrl);
        Assert.IsNotNull(portrait.ImageId);
        var image = (await ImageDal.GetInfoAsync(portrait.ImageId.Value))!;
        Assert.AreEqual((MapImageHeader.Png, 96, 96, Alice), (image.ContentType, image.Width, image.Height, image.UploadedByPlayerId),
            "a PNG, stored as her player's");
        Assert.AreEqual(MapImageService.UrlFor(portrait.ImageId.Value), ImageOf(await ViewAsync(w), "Alia"), "the GM's map draws the copy");
        Assert.AreEqual(MapImageService.UrlFor(portrait.ImageId.Value), ImageOf(await ViewAsync(w, Alice), "Alia"), "and hers");
        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.TokensChanged), "the maps fetch their views again");
        Assert.AreEqual(AliaUrl, (await CharacterDal.GetCharacterAsync(w.AlicePc)).ImageUrl, "the character keeps its URL");
    }

    [TestMethod]
    public async Task StoreAsync_AlreadyStored_NotDownloadedAgain()
    {
        var w = await SetupAsync();
        Assert.AreEqual(PortraitStoreResult.Stored, await Store.StoreAsync(w.AlicePc));

        Assert.AreEqual(PortraitStoreResult.AlreadyStored, await Store.StoreAsync(w.AlicePc));

        Assert.AreEqual(1, _site.Requests.Count);
    }

    [TestMethod]
    public async Task StoreAsync_UrlChanged_DownloadsTheNewOne()
    {
        var w = await SetupAsync();
        await Store.StoreAsync(w.AlicePc);
        var first = (await ImageDal.GetPortraitAsync(w.AlicePc))!.ImageId;
        var c = await Portal<CharacterEdit>().FetchAsync(w.AlicePc);
        c.ImageUrl = "https://img.example/alia-2.png";
        c = await c.SaveAsync();
        await PlaceAsync(w, w.AlicePc, 2.5, 2.5);
        Assert.AreEqual("https://img.example/alia-2.png", ImageOf(await ViewAsync(w), "Alia"), "the old copy isn't drawn for a new URL");

        Assert.AreEqual(PortraitStoreResult.Stored, await Store.StoreAsync(w.AlicePc));

        Assert.AreEqual(2, _site.Requests.Count);
        Assert.AreEqual("https://img.example/alia-2.png", (await ImageDal.GetPortraitAsync(w.AlicePc))!.SourceUrl);
        Assert.AreEqual(first, (await ImageDal.GetPortraitAsync(w.AlicePc))!.ImageId, "the same bytes: the same stored image");
    }

    [TestMethod]
    [DataRow("http://10.1.2.3/alia.png", DisplayName = "a private address")]
    [DataRow("http://inside.example/alia.png", DisplayName = "a name that resolves inside")]
    [DataRow("http://localhost/alia.png", DisplayName = "localhost")]
    [DataRow("https://img.example:8443/alia.png", DisplayName = "another port")]
    public async Task StoreAsync_RefusedAddress_KeepsTheUrlAndRecordsTheFailure(string url)
    {
        var w = await SetupAsync();
        var c = await Portal<CharacterEdit>().FetchAsync(w.AlicePc);
        c.ImageUrl = url;
        c = await c.SaveAsync();
        await PlaceAsync(w, w.AlicePc, 2.5, 2.5);

        Assert.AreEqual(PortraitStoreResult.Failed, await Store.StoreAsync(w.AlicePc));

        Assert.AreEqual(0, _site.Requests.Count, "nothing was sent");
        var portrait = (await ImageDal.GetPortraitAsync(w.AlicePc))!;
        Assert.IsNull(portrait.ImageId);
        Assert.AreEqual(url, ImageOf(await ViewAsync(w), "Alia"), "the token keeps the URL (initials, as before)");
        Assert.AreEqual(PortraitStoreResult.RecentlyFailed, await Store.StoreAsync(w.AlicePc), "not tried again at once");
    }

    [TestMethod]
    public async Task StoreAsync_NotAnImage_Failed()
    {
        var w = await SetupAsync(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>Pinterest</html>") });

        Assert.AreEqual(PortraitStoreResult.Failed, await Store.StoreAsync(w.AlicePc));

        Assert.IsNull((await ImageDal.GetPortraitAsync(w.AlicePc))!.ImageId);
    }

    [TestMethod]
    public async Task StoreAsync_SiteAnswersAnError_FailedAndTriedAgainOnlyLater()
    {
        var w = await SetupAsync(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        Assert.AreEqual(PortraitStoreResult.Failed, await Store.StoreAsync(w.AlicePc));
        Assert.AreEqual(PortraitStoreResult.RecentlyFailed, await Store.StoreAsync(w.AlicePc));

        // A day later it's tried again
        await ImageDal.SetPortraitAsync(new CharacterPortraitDto
        {
            CharacterId = w.AlicePc, SourceUrl = AliaUrl, AttemptedAt = DateTime.UtcNow - PortraitStore.RetryAfter - TimeSpan.FromMinutes(1)
        });
        Assert.AreEqual(PortraitStoreResult.Failed, await Store.StoreAsync(w.AlicePc));

        Assert.AreEqual(2, _site.Requests.Count);
    }

    [TestMethod]
    [DataRow("/images/innkeeper.png")]
    [DataRow("avatar.png")]
    [DataRow("")]
    [DataRow("data:image/png;base64,iVBORw0KGgo=")]
    public async Task StoreAsync_NotOnAnotherSite_NothingToDo(string url)
    {
        var w = await SetupAsync();
        var c = await Portal<CharacterEdit>().FetchAsync(w.AlicePc);
        c.ImageUrl = url;
        c = await c.SaveAsync();

        Assert.AreEqual(PortraitStoreResult.NotOutside, await Store.StoreAsync(w.AlicePc));

        Assert.AreEqual(0, _site.Requests.Count);
        Assert.IsNull(await ImageDal.GetPortraitAsync(w.AlicePc));
    }

    [TestMethod]
    public async Task StoreAsync_CharacterGone_NotFound()
    {
        await SetupAsync();

        Assert.AreEqual(PortraitStoreResult.NotFound, await Store.StoreAsync(99999));
    }

    [TestMethod]
    public async Task SetPortraitAsync_UrlNoLongerTheCharacters_WritesNothing()
    {
        // A download that finishes after the player changed the portrait is old news
        var w = await SetupAsync();

        var written = await ImageDal.SetPortraitAsync(new CharacterPortraitDto
        {
            CharacterId = w.AlicePc, SourceUrl = "https://img.example/old.png", ImageId = 1, AttemptedAt = DateTime.UtcNow
        });

        Assert.IsFalse(written);
        Assert.IsNull(await ImageDal.GetPortraitAsync(w.AlicePc));
        Assert.IsFalse(await ImageDal.SetPortraitAsync(new CharacterPortraitDto { CharacterId = 99999, SourceUrl = AliaUrl, AttemptedAt = DateTime.UtcNow }),
            "nor for a character that's gone");
    }

    [TestMethod]
    public async Task DeleteCharacterAsync_WithAStoredPortrait_ItsRowAndCopyGoWithIt()
    {
        var w = await SetupAsync();
        await Store.StoreAsync(w.AlicePc);
        var imageId = (await ImageDal.GetPortraitAsync(w.AlicePc))!.ImageId!.Value;
        Assert.IsTrue((await ImageDal.GetInfoAsync(imageId))!.PortraitCopy);

        await Portal<CharacterEdit>().DeleteAsync(w.AlicePc);

        Assert.IsNull(await ImageDal.GetPortraitAsync(w.AlicePc));
        Assert.IsNull(await ImageDal.GetInfoAsync(imageId), "the copy is nobody's now: deleted");
    }

    // ----- Copies aren't left behind (review of #328) -----

    // A site with a different picture per path (so different bytes)
    private static HttpResponseMessage PngPerPath(HttpRequestMessage request) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(MapImageHeaderTests.Png(64 + request.RequestUri!.AbsolutePath.Length, 64))
    };

    private async Task SetUrlAsync(int characterId, string url)
    {
        var c = await Portal<CharacterEdit>().FetchAsync(characterId);
        c.ImageUrl = url;
        c = await c.SaveAsync();
    }

    [TestMethod]
    public async Task StoreAsync_UrlChangedToAnotherPicture_OldCopyDeleted()
    {
        var w = await SetupAsync(PngPerPath);
        await Store.StoreAsync(w.AlicePc);
        var first = (await ImageDal.GetPortraitAsync(w.AlicePc))!.ImageId!.Value;
        await SetUrlAsync(w.AlicePc, "https://img.example/alia-the-second.png");

        Assert.AreEqual(PortraitStoreResult.Stored, await Store.StoreAsync(w.AlicePc));

        var second = (await ImageDal.GetPortraitAsync(w.AlicePc))!.ImageId!.Value;
        Assert.AreNotEqual(first, second);
        Assert.IsNull(await ImageDal.GetInfoAsync(first), "the old copy is deleted");
        Assert.IsNotNull(await ImageDal.GetInfoAsync(second));
    }

    [TestMethod]
    public async Task StoreAsync_UrlChangedAndTheDownloadFails_OldCopyDeletedToo()
    {
        var w = await SetupAsync(r => r.RequestUri!.AbsolutePath == "/alia.png" ? Png() : new HttpResponseMessage(HttpStatusCode.NotFound));
        await Store.StoreAsync(w.AlicePc);
        var first = (await ImageDal.GetPortraitAsync(w.AlicePc))!.ImageId!.Value;
        await SetUrlAsync(w.AlicePc, "https://img.example/gone.png");

        Assert.AreEqual(PortraitStoreResult.Failed, await Store.StoreAsync(w.AlicePc));

        Assert.IsNull(await ImageDal.GetInfoAsync(first));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("/images/alia.png")]
    public async Task StoreAsync_PortraitNoLongerAnotherSites_RowAndCopyRemoved(string url)
    {
        var w = await SetupAsync();
        await Store.StoreAsync(w.AlicePc);
        var imageId = (await ImageDal.GetPortraitAsync(w.AlicePc))!.ImageId!.Value;
        await SetUrlAsync(w.AlicePc, url);

        Assert.AreEqual(PortraitStoreResult.NotOutside, await Store.StoreAsync(w.AlicePc));

        Assert.IsNull(await ImageDal.GetPortraitAsync(w.AlicePc));
        Assert.IsNull(await ImageDal.GetInfoAsync(imageId));
    }

    [TestMethod]
    public async Task StoreAsync_CopySharedWithAnotherCharacter_KeptWhileItUsesIt()
    {
        var w = await SetupAsync();
        var second = Portal<CharacterEdit>().Create(Alice);
        second.Name = "Alia's twin";
        second.ImageUrl = AliaUrl;
        second = await second.SaveAsync();
        await Store.StoreAsync(w.AlicePc);
        await Store.StoreAsync(second.Id);
        var imageId = (await ImageDal.GetPortraitAsync(w.AlicePc))!.ImageId!.Value;
        Assert.AreEqual(imageId, (await ImageDal.GetPortraitAsync(second.Id))!.ImageId, "the same bytes, the same player: one image");

        await SetUrlAsync(w.AlicePc, "");
        await Store.StoreAsync(w.AlicePc);
        Assert.IsNotNull(await ImageDal.GetInfoAsync(imageId), "the twin still uses it");

        await Portal<CharacterEdit>().DeleteAsync(second.Id);
        Assert.IsNull(await ImageDal.GetInfoAsync(imageId), "nobody does now");
    }

    [TestMethod]
    public async Task StoreAsync_SameBytesUploadedForAMap_NeverDeleted()
    {
        // The GM's NPC's portrait copy, then the GM uploads the same picture as map art: an upload now
        var w = await SetupAsync();
        await PlaceAsync(w, w.HiddenNpc, 5.5, 2.5);
        await Store.StoreAsync(w.HiddenNpc);
        var imageId = (await ImageDal.GetPortraitAsync(w.HiddenNpc))!.ImageId!.Value;
        var upload = await Images.UploadAsync(new MemoryStream(MapImageHeaderTests.Png(96, 96)));
        Assert.AreEqual(imageId, upload.Image!.Id);
        Assert.IsFalse((await ImageDal.GetInfoAsync(imageId))!.PortraitCopy);

        await SetUrlAsync(w.HiddenNpc, "");
        await Store.StoreAsync(w.HiddenNpc);

        Assert.IsNotNull(await ImageDal.GetInfoAsync(imageId), "the GM's upload stays");
    }

    [TestMethod]
    public async Task StoreAsync_PortraitChangedWhileDownloading_NewCopyDeleted()
    {
        var w = await SetupAsync(request =>
        {
            // The player changes the portrait while it downloads
            var c = CharacterDal.GetCharacterAsync(_changeDuringDownload!.Value).GetAwaiter().GetResult();
            c.ImageUrl = "https://img.example/newer.png";
            CharacterDal.SaveCharacterAsync(c).GetAwaiter().GetResult();
            return Png();
        });
        _changeDuringDownload = w.AlicePc;
        var before = await ImageDal.GetPortraitCopyUsageAsync(Alice);

        Assert.AreEqual(PortraitStoreResult.Changed, await Store.StoreAsync(w.AlicePc));

        Assert.IsNull(await ImageDal.GetPortraitAsync(w.AlicePc), "nothing recorded");
        Assert.AreEqual(before.Count, (await ImageDal.GetPortraitCopyUsageAsync(Alice)).Count, "the copy it stored is deleted");
    }

    // The character whose portrait the site above changes while it answers
    private int? _changeDuringDownload;

    [TestMethod]
    public async Task StoreAsync_PlayerAtTheCopyCap_RefusedAndRecorded()
    {
        var w = await SetupAsync();
        for (var i = 0; i < PortraitStore.MaxCopiesPerPlayer; i++)
        {
            await ImageDal.AddOrGetAsync(new MapImageDto
            {
                Hash = $"copy-{i}", ContentType = MapImageHeader.Png, Width = 1, Height = 1, Length = 1,
                UploadedByPlayerId = Alice, PortraitCopy = true
            }, new MemoryStream([0]));
        }

        Assert.AreEqual(PortraitStoreResult.OverLimit, await Store.StoreAsync(w.AlicePc));

        Assert.AreEqual(0, _site.Requests.Count, "not downloaded");
        Assert.IsNull((await ImageDal.GetPortraitAsync(w.AlicePc))!.ImageId, "recorded as a failure");
        Assert.AreEqual(PortraitStoreResult.RecentlyFailed, await Store.StoreAsync(w.AlicePc));
    }

    // ----- Every failure is recorded (review of #328) -----

    [TestMethod]
    public async Task StoreAsync_BodyCutOffMidStream_RecordedAsAFailure()
    {
        var w = await SetupAsync(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new BrokenStream(MapImageHeaderTests.Png(96, 96)))
        });

        Assert.AreEqual(PortraitStoreResult.Failed, await Store.StoreAsync(w.AlicePc));

        var portrait = (await ImageDal.GetPortraitAsync(w.AlicePc))!;
        Assert.IsNull(portrait.ImageId);
        Assert.AreEqual(PortraitStoreResult.RecentlyFailed, await Store.StoreAsync(w.AlicePc), "not asked again every few minutes");
        Assert.AreEqual(1, _site.Requests.Count);
    }

    [TestMethod]
    public async Task StoreAsync_ResolverThrows_RecordedAsAFailure()
    {
        var w = await SetupAsync();
        await SetUrlAsync(w.AlicePc, "https://boom.example/alia.png");

        Assert.AreEqual(PortraitStoreResult.Failed, await Store.StoreAsync(w.AlicePc));

        Assert.IsNull((await ImageDal.GetPortraitAsync(w.AlicePc))!.ImageId);
        Assert.AreEqual(PortraitStoreResult.RecentlyFailed, await Store.StoreAsync(w.AlicePc));
    }

    [TestMethod]
    public async Task DeleteAsync_StoredPortraitImage_ItsPortraitRowsGo()
    {
        var w = await SetupAsync();
        await Store.StoreAsync(w.AlicePc);
        var imageId = (await ImageDal.GetPortraitAsync(w.AlicePc))!.ImageId!.Value;

        await ImageDal.DeleteAsync(imageId);

        Assert.IsNull(await ImageDal.GetPortraitAsync(w.AlicePc));
    }

    // ----- Asking for downloads -----

    [TestMethod]
    public async Task CharacterEdit_PortraitSetToAnotherSite_AskedForOnceSaved()
    {
        var w = await SetupAsync();
        var c = await Portal<CharacterEdit>().FetchAsync(w.BobPc);
        c.ImageUrl = "https://img.example/borin.png";

        c = await c.SaveAsync();

        CollectionAssert.AreEqual(new[] { (w.BobPc, "https://img.example/borin.png") }, _requests.Asked.ToArray());
        c.Name = "Borin the Bold";
        c = await c.SaveAsync();
        Assert.AreEqual(1, _requests.Asked.Count, "a save that doesn't change the portrait asks for nothing");
    }

    [TestMethod]
    public async Task CharacterEdit_NewCharacterWithAPortraitOnAnotherSite_AskedFor()
    {
        await SetupAsync();
        var c = Portal<CharacterEdit>().Create(Alice);
        c.Name = "Second";
        c.ImageUrl = "https://img.example/second.png";

        c = await c.SaveAsync();

        CollectionAssert.AreEqual(new[] { (c.Id, "https://img.example/second.png") }, _requests.Asked.ToArray());
    }

    [TestMethod]
    public async Task CharacterEdit_PortraitOnThisSite_NotAskedFor()
    {
        var w = await SetupAsync();
        var c = await Portal<CharacterEdit>().FetchAsync(w.BobPc);
        c.ImageUrl = "/images/borin.png";

        c = await c.SaveAsync();

        Assert.AreEqual(0, _requests.Asked.Count);
    }

    [TestMethod]
    public async Task SceneView_TokenWithAPortraitNotYetStored_AskedForInTheBackground()
    {
        // Characters that had a portrait from another site before stored portraits get theirs when a
        // scene with their token is viewed
        var w = await SetupAsync();
        await PlaceAsync(w, w.AlicePc, 2.5, 2.5);
        await PlaceAsync(w, w.HiddenNpc, 5.5, 2.5);
        await PlaceAsync(w, w.Plain, 8.5, 2.5);
        await PlaceAsync(w, w.BobPc, 11.5, 2.5);
        _requests.Clear();

        await ViewAsync(w);

        CollectionAssert.AreEquivalent(new[] { (w.AlicePc, AliaUrl), (w.HiddenNpc, LurkerUrl) }, _requests.Asked.ToArray(),
            "only portraits on another site; not one on this site, nor none");
        _requests.Clear();
        await Store.StoreAsync(w.AlicePc);
        await ViewAsync(w);
        CollectionAssert.AreEqual(new[] { (w.HiddenNpc, LurkerUrl) }, _requests.Asked.ToArray(), "a stored one isn't asked for again");
    }

    // ----- Who may see the stored image -----

    [TestMethod]
    public async Task ReadAsync_StoredPortrait_WhoeverMayBeShownTheToken()
    {
        var w = await SetupAsync();
        await Store.StoreAsync(w.AlicePc);
        var imageId = (await ImageDal.GetPortraitAsync(w.AlicePc))!.ImageId!.Value;

        Assert.AreEqual(MapImageReadStatus.Ok, await ReadAsAsync(imageId, Alice), "her own");
        Assert.AreEqual(MapImageReadStatus.Ok, await ReadAsAsync(imageId, null), "the GM");
        Assert.AreEqual(MapImageReadStatus.NotAllowed, await ReadAsAsync(imageId, Bob), "not on the map yet");
        Assert.AreEqual(MapImageReadStatus.NotAllowed, await ReadAsAsync(imageId, Stranger));

        await PlaceAsync(w, w.AlicePc, 2.5, 2.5);
        Assert.AreEqual(MapImageReadStatus.Ok, await ReadAsAsync(imageId, Bob), "her token is on the active scene at his table");
        Assert.AreEqual(MapImageReadStatus.NotAllowed, await ReadAsAsync(imageId, Stranger), "not at the table");

        SignInAsAgent(w.TableId);
        await using (var read = await Images.ReadAsync(imageId))
            Assert.AreEqual(MapImageReadStatus.Ok, read.Status, "the table's NPC agent");
        SignInAsGm();

        await Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.None, 0);
        Assert.AreEqual(MapImageReadStatus.NotAllowed, await ReadAsAsync(imageId, Bob), "the map was taken down");
    }

    [TestMethod]
    public async Task ReadAsync_HiddenNpcsPortrait_NotPlayers()
    {
        var w = await SetupAsync();
        await Store.StoreAsync(w.HiddenNpc);
        var imageId = (await ImageDal.GetPortraitAsync(w.HiddenNpc))!.ImageId!.Value;
        await PlaceAsync(w, w.HiddenNpc, 5.5, 2.5);
        await PlaceAsync(w, w.AlicePc, 6.5, 2.5);

        Assert.AreEqual(MapImageReadStatus.Ok, await ReadAsAsync(imageId, null), "the GM");
        Assert.AreEqual(MapImageReadStatus.NotAllowed, await ReadAsAsync(imageId, Alice), "players aren't shown its token");

        await Portal<NpcVisibilitySetter>().ExecuteAsync(w.TableId, w.HiddenNpc, true);
        await ViewAsync(w, Alice);
        Assert.AreEqual(MapImageReadStatus.Ok, await ReadAsAsync(imageId, Alice), "revealed, next to her: she has seen it");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReadAsync_HiddenNpcFoundBySearching_TheFindersPlayerOnly(bool wholeMap)
    {
        // Stage 22: a hidden NPC Alia found is shown to Alice as any other token, its portrait too
        var w = await SetupAsync();
        await Portal<VisionModeSetter>().ExecuteAsync(w.TableId, SceneVisionMode.PerCharacter);
        await PlaceAsync(w, w.AlicePc, 2.5, 2.5);
        await PlaceAsync(w, w.BobPc, 2.5, 4.5);
        await PlaceAsync(w, w.HiddenNpc, 4.5, 2.5);
        await Store.StoreAsync(w.HiddenNpc);
        var imageId = (await ImageDal.GetPortraitAsync(w.HiddenNpc))!.ImageId!.Value;
        if (wholeMap)
            await Portal<PlayersSeeAllSetter>().ExecuteAsync(w.TableId, true);
        Assert.AreEqual(MapImageReadStatus.NotAllowed, await ReadAsAsync(imageId, Alice), "hidden, not found");

        var token = (await SceneDal.GetTokensAsync(w.SceneId)).Single(t => t.CharacterId == w.HiddenNpc).Id;
        await Services!.GetRequiredService<ISceneExplorationDal>().AddFindsAsync([new SceneFindDto
        {
            SceneId = w.SceneId, CharacterId = w.AlicePc, Kind = SceneFindKind.Token, ThingId = token
        }]);
        Services!.GetRequiredService<SceneVisionCache>().FindsChanged(w.SceneId);

        Assert.IsTrue((await ViewAsync(w, Alice)).Tokens!.Any(t => t.Name == "Lurker"), "shown to her");
        Assert.AreEqual(MapImageReadStatus.Ok, await ReadAsAsync(imageId, Alice), "and its portrait");
        Assert.AreEqual(MapImageReadStatus.NotAllowed, await ReadAsAsync(imageId, Bob), "not Borin's find (per character)");
    }

    [TestMethod]
    public async Task ReadAsync_NpcInTheirFog_OnlyOnceShownOrSeen()
    {
        // Review of #328: an NPC players may see, but behind a wall from Alia, never seen
        var w = await SetupAsync();
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 6.0, 0, 6, 10 }, WallKind.Wall);
        await Portal<VisionModeSetter>().ExecuteAsync(w.TableId, SceneVisionMode.PerCharacter);
        await Portal<NpcVisibilitySetter>().ExecuteAsync(w.TableId, w.HiddenNpc, true);
        await PlaceAsync(w, w.AlicePc, 2.5, 2.5);
        await PlaceAsync(w, w.HiddenNpc, 10.5, 2.5);
        await Store.StoreAsync(w.HiddenNpc);
        var imageId = (await ImageDal.GetPortraitAsync(w.HiddenNpc))!.ImageId!.Value;
        Assert.IsFalse((await ViewAsync(w, Alice)).Tokens!.Any(t => t.Name == "Lurker"), "in her fog");

        Assert.AreEqual(MapImageReadStatus.NotAllowed, await ReadAsAsync(imageId, Alice), "not shown, never seen: not hers to fetch");

        await Portal<PlayersSeeAllSetter>().ExecuteAsync(w.TableId, true);
        Assert.AreEqual(MapImageReadStatus.Ok, await ReadAsAsync(imageId, Alice), "the whole map is shown");
        await Portal<PlayersSeeAllSetter>().ExecuteAsync(w.TableId, false);
        Assert.AreEqual(MapImageReadStatus.NotAllowed, await ReadAsAsync(imageId, Alice));

        // It walks round into her sight, then back behind the wall: she has seen it (its last-seen marker)
        await PlaceAsync(w, w.HiddenNpc, 4.5, 2.5);
        Assert.IsTrue((await ViewAsync(w, Alice)).Tokens!.Any(t => t.Name == "Lurker"));
        await PlaceAsync(w, w.HiddenNpc, 10.5, 2.5);
        Assert.AreEqual(MapImageReadStatus.Ok, await ReadAsAsync(imageId, Alice), "seen once, marked where she last saw it");
        Assert.AreEqual(MapImageReadStatus.NotAllowed, await ReadAsAsync(imageId, Bob), "Bob's character never saw it (per character)");
    }

    [TestMethod]
    public async Task ReadAsync_PortraitOfAnOldUrl_NoLongerItsCharacters()
    {
        var w = await SetupAsync();
        await Store.StoreAsync(w.AlicePc);
        var imageId = (await ImageDal.GetPortraitAsync(w.AlicePc))!.ImageId!.Value;
        await PlaceAsync(w, w.AlicePc, 2.5, 2.5);
        Assert.AreEqual(MapImageReadStatus.Ok, await ReadAsAsync(imageId, Bob));

        var c = await Portal<CharacterEdit>().FetchAsync(w.AlicePc);
        c.ImageUrl = "/images/alia.png";
        c = await c.SaveAsync();

        CollectionAssert.AreEqual(Array.Empty<int>(), (await ImageDal.GetUsesAsync(imageId)).PortraitCharacterIds);
        Assert.AreEqual(MapImageReadStatus.NotAllowed, await ReadAsAsync(imageId, Bob), "she uses another portrait now");
        Assert.AreEqual(MapImageReadStatus.Ok, await ReadAsAsync(imageId, Alice), "still hers to see: she's its uploader");
    }

    // ----- Review round 2 of #328 -----

    // Run once, just before the next portrait row is written
    private Func<CharacterPortraitDto, Task>? _beforeSetPortrait;

    [TestMethod]
    public async Task SetPortraitAsync_ImageGone_WritesNothing()
    {
        var w = await SetupAsync();

        Assert.IsFalse(await ImageDal.SetPortraitAsync(new CharacterPortraitDto
        {
            CharacterId = w.AlicePc, SourceUrl = AliaUrl, ImageId = 99999, AttemptedAt = DateTime.UtcNow
        }));
        Assert.IsNull(await ImageDal.GetPortraitAsync(w.AlicePc));
    }

    [TestMethod]
    public async Task StoreAsync_SharedCopyDeletedBeforeTheRowIsWritten_RecordedAsAFailureNotAMissingImage()
    {
        // Alia and her twin share one copy; the twin is deleted while Alia's download finishes
        var w = await SetupAsync();
        var twin = Portal<CharacterEdit>().Create(Alice);
        twin.Name = "Alia's twin";
        twin.ImageUrl = AliaUrl;
        twin = await twin.SaveAsync();
        await Store.StoreAsync(twin.Id);
        var shared = (await ImageDal.GetPortraitAsync(twin.Id))!.ImageId!.Value;
        _beforeSetPortrait = async _ =>
        {
            SignIn(42, Roles.Administrator, Roles.GameMaster, Roles.Player);
            await Portal<CharacterEdit>().DeleteAsync(twin.Id);
        };

        Assert.AreEqual(PortraitStoreResult.Failed, await Store.StoreAsync(w.AlicePc));

        Assert.IsNull(await ImageDal.GetInfoAsync(shared), "the copy went with the twin");
        var portrait = (await ImageDal.GetPortraitAsync(w.AlicePc))!;
        Assert.IsNull(portrait.ImageId, "recorded as a failure, not pointing at a missing image");
        await PlaceAsync(w, w.AlicePc, 2.5, 2.5);
        Assert.AreEqual(AliaUrl, ImageOf(await ViewAsync(w), "Alia"), "the token keeps the URL");
    }

    [TestMethod]
    public async Task StoreAsync_StoredCopyGone_NotStoredSoDownloadedAgain()
    {
        var w = await SetupAsync();
        await Store.StoreAsync(w.AlicePc);
        var first = (await ImageDal.GetPortraitAsync(w.AlicePc))!.ImageId!.Value;
        await PlaceAsync(w, w.AlicePc, 2.5, 2.5);
        // The image is gone, its row left (as a race could leave it)
        using (var connection = Services!.GetRequiredService<Threa.Dal.Sqlite.SqliteDatabase>().Open())
        using (var command = connection.CreateCommand($"DELETE FROM MapImages WHERE Id = {first}"))
            await command.ExecuteNonQueryAsync();

        Assert.AreEqual(AliaUrl, ImageOf(await ViewAsync(w), "Alia"), "the map doesn't draw a missing copy");
        _requests.Clear();
        await ViewAsync(w);
        CollectionAssert.Contains(_requests.Asked, (w.AlicePc, AliaUrl), "asked for again");

        Assert.AreEqual(PortraitStoreResult.Stored, await Store.StoreAsync(w.AlicePc));
        var second = (await ImageDal.GetPortraitAsync(w.AlicePc))!.ImageId!.Value;
        Assert.AreEqual(MapImageService.UrlFor(second), ImageOf(await ViewAsync(w), "Alia"));
    }

    [TestMethod]
    public async Task KeepAsUploadAsync_NoSuchImage_NotFound()
    {
        await SetupAsync();

        await Assert.ThrowsAsync<NotFoundException>(() => ImageDal.KeepAsUploadAsync(99999));
    }

    [TestMethod]
    public async Task ReadAsync_InvisibleTokenWithTheWholeMap_SameRuleAsTheMap()
    {
        // Review of #328: the portrait goes to whoever the map shows the token to (SceneView.WholeMapShows)
        var w = await SetupAsync();
        await Portal<VisionModeSetter>().ExecuteAsync(w.TableId, SceneVisionMode.PerCharacter);
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 6.0, 0, 6, 10 }, WallKind.Wall);
        await Portal<NpcVisibilitySetter>().ExecuteAsync(w.TableId, w.HiddenNpc, true);
        await PlaceAsync(w, w.AlicePc, 2.5, 2.5);
        await PlaceAsync(w, w.BobPc, 3.5, 2.5);
        await PlaceAsync(w, w.HiddenNpc, 10.5, 2.5);
        await Store.StoreAsync(w.HiddenNpc);
        var imageId = (await ImageDal.GetPortraitAsync(w.HiddenNpc))!.ImageId!.Value;
        await Portal<PlayersSeeAllSetter>().ExecuteAsync(w.TableId, true);
        await Portal<EffectSetter>().ExecuteAsync(w.TableId, w.HiddenNpc, (Guid?)null, EffectType.SpellEffect, "Invisibility", "",
            new EffectState { Vision = new EffectVisionDto { Invisible = true } }.Serialize(), (long?)3600, true);
        await Portal<EffectSetter>().ExecuteAsync(w.TableId, w.AlicePc, (Guid?)null, EffectType.SpellEffect, "See invisible", "",
            new EffectState { Vision = new EffectVisionDto { SeeInvisible = true } }.Serialize(), (long?)3600, true);

        var alice = await ViewAsync(w, Alice);
        var bob = await ViewAsync(w, Bob);

        Assert.IsTrue(alice.Tokens!.Any(t => t.Name == "Lurker"), "she sees invisible: shown on the whole map");
        Assert.AreEqual(MapImageReadStatus.Ok, await ReadAsAsync(imageId, Alice), "so its portrait is hers to fetch");
        Assert.IsFalse(bob.Tokens!.Any(t => t.Name == "Lurker"));
        Assert.AreEqual(MapImageReadStatus.NotAllowed, await ReadAsAsync(imageId, Bob), "not shown to Bob: nor its portrait");
    }
    // ----- Helpers -----

    /// <summary>The background asks, recorded instead of run.</summary>
    private sealed class RecordedRequests : IPortraitDownloads
    {
        public List<(int, string)> Asked { get; } = [];

        public void Clear() => Asked.Clear();

        public void Request(int characterId, string? imageUrl, bool portraitChanged = false) => Asked.Add((characterId, imageUrl ?? string.Empty));
    }

    /// <summary>The image DAL, running the test's hook (once) before a portrait row is written.</summary>
    private sealed class HookedImageDal(IMapImageDal inner, MapPortraitTests test) : IMapImageDal
    {
        public Task<MapImageDto> AddOrGetAsync(MapImageDto image, Stream content, CancellationToken cancellationToken = default) =>
            inner.AddOrGetAsync(image, content, cancellationToken);
        public Task<MapImageDto?> GetInfoAsync(int id) => inner.GetInfoAsync(id);
        public Task<MapImageDto?> GetInfoByHashAsync(string hash, int uploadedByPlayerId) => inner.GetInfoByHashAsync(hash, uploadedByPlayerId);
        public Task<Stream?> OpenReadAsync(int id) => inner.OpenReadAsync(id);
        public Task DeleteAsync(int id) => inner.DeleteAsync(id);
        public Task<MapImageUsesDto> GetUsesAsync(int imageId) => inner.GetUsesAsync(imageId);
        public Task<CharacterPortraitDto?> GetPortraitAsync(int characterId) => inner.GetPortraitAsync(characterId);
        public Task<bool> DeletePortraitAsync(int characterId, string sourceUrl) => inner.DeletePortraitAsync(characterId, sourceUrl);
        public Task<bool> DeleteUnreferencedAsync(int imageId, bool portraitCopyOnly) => inner.DeleteUnreferencedAsync(imageId, portraitCopyOnly);
        public Task KeepAsUploadAsync(int imageId) => inner.KeepAsUploadAsync(imageId);
        public Task<PortraitCopyUsageDto> GetPortraitCopyUsageAsync(int playerId, int? exceptImageId = null) =>
            inner.GetPortraitCopyUsageAsync(playerId, exceptImageId);

        public async Task<bool> SetPortraitAsync(CharacterPortraitDto portrait)
        {
            if (test._beforeSetPortrait is { } hook)
            {
                test._beforeSetPortrait = null;
                await hook(portrait);
            }
            return await inner.SetPortraitAsync(portrait);
        }
    }
    /// <summary>A body that gives its first bytes, then fails as a connection dropped mid-stream does.</summary>
    private sealed class BrokenStream(byte[] bytes) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_position >= bytes.Length / 2)
                throw new IOException("The connection was reset.");
            var n = Math.Min(count, bytes.Length / 2 - _position);
            Array.Copy(bytes, _position, buffer, offset, n);
            _position += n;
            return n;
        }
    }

    /// <summary>A site in memory: answers each request, records what was asked.</summary>
    private sealed class FakeSite(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }
}
