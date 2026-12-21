using System;
using System.Collections.Generic;
using System.IO;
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
/// Battle map stage 3 (design/BATTLE_MAP.md "Scene", "Tokens", "Server shape"): scenes at a table
/// (a snapshot of a library map), tokens placed, moved and removed, the view each viewer is sent,
/// who may see a scene's images, the live updates, and what goes when a table or character does.
/// </summary>
[TestClass]
public class MapSceneTests : TestBase
{
    private const int Gm = 50, OtherGm = 51, Alice = 101, Bob = 102, Stranger = 103;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private sealed record World(Guid TableId, int MapId, int ImageId, int AlicePc, int BobPc, int HiddenNpc, int VisibleNpc, int Elsewhere);

    private ISceneDal SceneDal => Services!.GetRequiredService<ISceneDal>();
    private ITableDal TableDal => Services!.GetRequiredService<ITableDal>();
    private IMapDal MapDal => Services!.GetRequiredService<IMapDal>();
    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();

    private void SignInAsGm(int id = Gm) => SignIn(id, Roles.GameMaster);
    private void SignInAsPlayer(int id) => SignIn(id, Roles.Player);
    private static Task Denied(Func<Task> action) => Assert.ThrowsAsync<Csla.Security.SecurityException>(action);
    private static async Task<string> RefusedAsync(Func<Task> action) =>
        (await Assert.ThrowsAsync<DataPortalException>(action)).BusinessExceptionMessage;

    /// <summary>
    /// The GM's table with Alice's and Bob's characters, a hidden NPC and a visible one; a character
    /// of Alice's not at it; the GM's 20 × 10 library map with a background image. Signed in as the GM.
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
        var hidden = await NewCharacterAsync(Gm, "Lurker", npc: true, visible: false);
        var visibleNpc = await NewCharacterAsync(Gm, "Innkeeper", npc: true);
        var elsewhere = await NewCharacterAsync(Alice, "Elsewhere");

        var table = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        foreach (var (id, playerId) in new[] { (alice, Alice), (bob, Bob), (hidden, Gm), (visibleNpc, Gm) })
            await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = id, PlayerId = playerId, JoinedAt = DateTime.UtcNow });

        SignInAsGm();
        var upload = await Services!.GetRequiredService<MapImageService>().UploadAsync(new MemoryStream(MapImageHeaderTests.Png(2000, 1000)));
        var map = await Portal<MapEdit>().CreateAsync();
        map.Name = "Crossroads";
        map.PixelsPerSquare = 100;
        map.SetBackgroundImage(upload.Image!.Id, 2000, 1000);
        map = await map.SaveAsync();
        return new World(table.Id, map.Id, upload.Image.Id, alice, bob, hidden, visibleNpc, elsewhere);
    }

    private async Task<int> ActivateAsync(World w) =>
        (await Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.FromMap, w.MapId)).SceneId!.Value;

    private async Task<Guid> TokenOfAsync(int sceneId, int characterId) =>
        (await SceneDal.GetTokensAsync(sceneId)).Single(t => t.CharacterId == characterId).Id;

    private async Task<List<MapUpdateMessage>> CollectUpdatesAsync(Guid tableId, Func<Task> action)
    {
        var received = new List<MapUpdateMessage>();
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(tableId, received.Add))
            await action();
        return received;
    }

    // ----- ISceneDal -----

    [TestMethod]
    public async Task AddSceneAsync_Scene_RoundTripsAndListsForTheTable()
    {
        var w = await SetupAsync();
        var doc = (await MapDal.GetMapAsync(w.MapId)).Document;

        var scene = await SceneDal.AddSceneAsync(new SceneDto { TableId = w.TableId, SourceMapId = w.MapId, Name = "Crossroads", Document = doc });
        await SceneDal.SetTokensLockedAsync(scene.Id, true);

        var loaded = await SceneDal.GetSceneAsync(scene.Id);
        Assert.AreEqual(w.TableId, loaded.TableId);
        Assert.AreEqual(w.MapId, loaded.SourceMapId);
        Assert.AreEqual(1, loaded.Version);
        Assert.IsTrue(loaded.TokensLocked);
        Assert.AreEqual(20, loaded.Document.Grid.WidthSquares);
        Assert.AreEqual(w.ImageId, loaded.Document.Images.Single().ImageId);
        var listed = (await SceneDal.GetScenesByTableAsync(w.TableId)).Single();
        Assert.AreEqual((scene.Id, "Crossroads", 20, 10), (listed.Id, listed.Name, listed.WidthSquares, listed.HeightSquares));
        CollectionAssert.AreEqual(new[] { w.TableId }, (await Services!.GetRequiredService<IMapImageDal>().GetUsesAsync(w.ImageId)).SceneTableIds);
        await Assert.ThrowsAsync<NotFoundException>(() => SceneDal.GetSceneAsync(scene.Id + 100));
        await Assert.ThrowsAsync<NotFoundException>(() => SceneDal.SetTokensLockedAsync(scene.Id + 100, true));
    }

    [TestMethod]
    public async Task AddTokenAsync_SecondTokenForTheSameCharacter_ThrowsDuplicateKey()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = sceneId, CharacterId = w.AlicePc, Name = "Alia", X = 1, Y = 1 });

        await Assert.ThrowsAsync<DuplicateKeyException>(() =>
            SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = sceneId, CharacterId = w.AlicePc, Name = "Alia", X = 2, Y = 2 }));
        // Object tokens have no character: any number
        await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = sceneId, Kind = SceneTokenKind.Object, Name = "Crate" });
        await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = sceneId, Kind = SceneTokenKind.Object, Name = "Crate" });
        Assert.HasCount(3, await SceneDal.GetTokensAsync(sceneId));
    }

    [TestMethod]
    public async Task GetTokensAsync_CharacterToken_ComesWithTheCharacterAsStoredNow()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        var token = await SceneDal.AddTokenAsync(new SceneTokenDto
        {
            SceneId = sceneId, CharacterId = w.HiddenNpc, Name = "Old name", X = 3.25, Y = 4.5, Elevation = 2, Rotation = 90, SizeMeters = 2, MovedThisRound = 1.5
        });

        var loaded = (await SceneDal.GetTokenAsync(token.Id))!;

        Assert.AreEqual((3.25, 4.5, 2.0, 90.0, 2.0, 1.5), (loaded.X, loaded.Y, loaded.Elevation, loaded.Rotation, loaded.SizeMeters, loaded.MovedThisRound));
        Assert.AreEqual("Lurker", loaded.Character!.Name);
        Assert.AreEqual(Gm, loaded.Character.PlayerId);
        Assert.IsTrue(loaded.Character.IsNpc);
        Assert.IsFalse(loaded.Character.VisibleToPlayers);
        Assert.IsNull(await SceneDal.GetTokenAsync(Guid.NewGuid()));
        await Assert.ThrowsAsync<NotFoundException>(() => SceneDal.MoveTokenAsync(Guid.NewGuid(), 1, 1));
    }

    [TestMethod]
    public async Task SetActiveSceneAsync_LaterSaveOfAnOlderTableCopy_KeepsTheActiveScene()
    {
        var w = await SetupAsync();
        var older = await TableDal.GetTableAsync(w.TableId);

        var sceneId = await ActivateAsync(w);
        older.Name = "Keep (renamed)";
        await TableDal.SaveTableAsync(older);

        var table = await TableDal.GetTableAsync(w.TableId);
        Assert.AreEqual(sceneId, table.ActiveSceneId);
        Assert.AreEqual("Keep (renamed)", table.Name);
        await Assert.ThrowsAsync<NotFoundException>(() => TableDal.SetActiveSceneAsync(Guid.NewGuid(), sceneId));
    }

    // ----- SceneActivator -----

    [TestMethod]
    public async Task SceneActivator_FromMap_IsASnapshotTheLibraryMapNoLongerChanges()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);

        var map = await Portal<MapEdit>().FetchAsync(w.MapId);
        map.Name = "Crossroads (redrawn)";
        map.WidthSquares = 5;
        map.MetersPerSquare = 3;
        map.ClearBackgroundImage();
        _ = await map.SaveAsync();

        var view = await Portal<SceneView>().FetchAsync(w.TableId);
        Assert.AreEqual(sceneId, view.SceneId);
        Assert.AreEqual("Crossroads", view.Name);
        Assert.AreEqual((20, 10, 1.5), (view.WidthSquares, view.HeightSquares, view.MetersPerSquare));
        Assert.AreEqual(MapImageService.UrlFor(w.ImageId), view.BackgroundUrl);
        Assert.AreEqual((0.0, 0.0, 20.0, 10.0), (view.BackgroundX, view.BackgroundY, view.BackgroundWidth, view.BackgroundHeight));
    }

    [TestMethod]
    public async Task SceneActivator_SceneAndNone_ReactivatesAndTakesTheMapDown()
    {
        var w = await SetupAsync();
        var first = await ActivateAsync(w);
        var second = await ActivateAsync(w);
        Assert.AreEqual(second, (await TableDal.GetTableAsync(w.TableId)).ActiveSceneId);

        await Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.Scene, first);
        Assert.AreEqual(first, (await TableDal.GetTableAsync(w.TableId)).ActiveSceneId);

        var none = await Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.None, 0);
        Assert.IsNull(none.SceneId);
        Assert.IsNull((await TableDal.GetTableAsync(w.TableId)).ActiveSceneId);
        Assert.IsFalse((await Portal<SceneView>().FetchAsync(w.TableId)).HasScene);
        var list = await Portal<SceneList>().FetchAsync(w.TableId);
        CollectionAssert.AreEqual(new[] { second, first }, list.Select(s => s.Id).ToArray());
    }

    [TestMethod]
    public async Task SceneActivator_AnotherTablesScene_IsRefused()
    {
        var w = await SetupAsync();
        var other = await TableDal.SaveTableAsync(new GameTable { Id = Guid.NewGuid(), Name = "Other", GameMasterId = Gm, CreatedAt = DateTime.UtcNow });
        var theirs = (await Portal<SceneActivator>().ExecuteAsync(other.Id, SceneActivation.FromMap, w.MapId)).SceneId!.Value;

        Assert.AreEqual(SceneMessages.SceneNotAtTable,
            await RefusedAsync(() => Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.Scene, theirs)));
        Assert.IsNull((await TableDal.GetTableAsync(w.TableId)).ActiveSceneId);
    }

    [TestMethod]
    public async Task SceneActivator_PlayerOtherGmOrAnotherGmsMap_AreDenied()
    {
        var w = await SetupAsync();

        SignInAsPlayer(Alice);
        await Denied(() => Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.FromMap, w.MapId));
        SignInAsGm(OtherGm);
        await Denied(() => Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.None, 0));

        // The table's GM can't put up a map that isn't theirs
        var theirMap = await Portal<MapEdit>().CreateAsync();
        theirMap.Name = "Not yours";
        theirMap = await theirMap.SaveAsync();
        SignInAsGm();
        var ex = await Assert.ThrowsAsync<DataPortalException>(() => Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.FromMap, theirMap.Id));
        Assert.IsInstanceOfType<Csla.Security.SecurityException>(ex.BusinessException);
        Assert.IsEmpty(await SceneDal.GetScenesByTableAsync(w.TableId));
    }

    // ----- TokenPlacer, TokenRemover -----

    [TestMethod]
    public async Task TokenPlacer_SameCharacterTwice_OneTokenAtTheLatestSpot()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);

        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.AlicePc, 2.5, 3.5);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.AlicePc, 7.5, 1.5);

        var token = (await SceneDal.GetTokensAsync(sceneId)).Single();
        // Stage 20: placed without a size of its own (0), so it takes its species' (a human's 1 m)
        Assert.AreEqual((w.AlicePc, "Alia", 7.5, 1.5, 0.0), (token.CharacterId!.Value, token.Name, token.X, token.Y, token.SizeMeters));
        Assert.AreEqual(1.0, MapTokenSize.Meters(token));
        Assert.AreEqual(SceneTokenKind.Character, token.Kind);
    }

    [TestMethod]
    public async Task TokenPlacer_OntoAnotherToken_GoesToTheNearestFreeSquare()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.AlicePc, 4.5, 4.5);

        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.VisibleNpc, 4.2, 4.7);
        // Placing Alia again where she stands keeps her there
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.AlicePc, 4.5, 4.5);

        var tokens = await SceneDal.GetTokensAsync(sceneId);
        var npc = tokens.Single(t => t.CharacterId == w.VisibleNpc);
        Assert.AreEqual((5.5, 4.5), (npc.X, npc.Y));
        var alia = tokens.Single(t => t.CharacterId == w.AlicePc);
        Assert.AreEqual((4.5, 4.5), (alia.X, alia.Y));
    }

    [TestMethod]
    public async Task TokenPlacer_CharacterNotAtTableOrNoScene_IsRefused()
    {
        var w = await SetupAsync();
        Assert.AreEqual(SceneMessages.NoActiveScene,
            await RefusedAsync(() => Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.AlicePc, 1.0, 1.0)));

        var sceneId = await ActivateAsync(w);
        Assert.AreEqual(GmCharacterChange.NotAtTable,
            await RefusedAsync(() => Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.Elsewhere, 1.0, 1.0)));
        Assert.IsEmpty(await SceneDal.GetTokensAsync(sceneId));

        SignInAsPlayer(Alice);
        await Denied(() => Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.AlicePc, 1.0, 1.0));
    }

    [TestMethod]
    public async Task TokenPlacer_Party_SpreadsThePlayerCharactersAroundThePoint()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        // Something already stands on the point
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.VisibleNpc, 5.5, 5.5);

        var placer = await Portal<TokenPlacer>().ExecuteAsync(w.TableId, 5.5, 5.5);

        Assert.AreEqual(2, placer.Placed);
        var tokens = await SceneDal.GetTokensAsync(sceneId);
        Assert.HasCount(3, tokens, "the two PCs and the NPC already there; the hidden NPC isn't placed");
        var alia = tokens.Single(t => t.CharacterId == w.AlicePc);
        var borin = tokens.Single(t => t.CharacterId == w.BobPc);
        // Alphabetical: Alia first, in the nearest free square (right of the point), Borin next
        Assert.AreEqual((6.5, 5.5), (alia.X, alia.Y));
        Assert.AreEqual((5.5, 6.5), (borin.X, borin.Y));
    }

    [TestMethod]
    public async Task TokenRemover_GmRemovesAToken_PlayerIsDenied()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.AlicePc, 1.5, 1.5);
        var tokenId = await TokenOfAsync(sceneId, w.AlicePc);

        SignInAsPlayer(Alice);
        await Denied(() => Portal<TokenRemover>().ExecuteAsync(w.TableId, tokenId));
        SignInAsGm();
        await Portal<TokenRemover>().ExecuteAsync(w.TableId, tokenId);
        await Portal<TokenRemover>().ExecuteAsync(w.TableId, tokenId);

        Assert.IsEmpty(await SceneDal.GetTokensAsync(sceneId));
    }

    [TestMethod]
    [DataRow(5.5, 5.5, 0, 10, 10, 5.5, 5.5)]     // its own square first
    [DataRow(0.2, 0.2, 0, 10, 10, 0.5, 0.5)]     // a corner: only squares on the map
    [DataRow(0.2, 0.2, 1, 10, 10, 1.5, 0.5)]     // then right, down, ...
    [DataRow(0.2, 0.2, 2, 10, 10, 0.5, 1.5)]
    [DataRow(0.2, 0.2, 3, 10, 10, 1.5, 1.5)]     // ... and the diagonals last
    public void Spread_AroundAPoint_NearestFreeSquaresOnTheMap(double x, double y, int index, int width, int height, double expectedX, double expectedY)
    {
        var spots = TokenLayout.Spread(new MapPoint(x, y), index + 1, width, height, []);

        Assert.AreEqual(new MapPoint(expectedX, expectedY), spots[index]);
    }

    [TestMethod]
    public void Spread_MoreTokensThanSquares_FillsTheMapAndStops()
    {
        var spots = TokenLayout.Spread(new MapPoint(1, 1), 10, 2, 2, [new MapPoint(0.5, 0.5)]);

        Assert.HasCount(3, spots);
        Assert.IsFalse(spots.Contains(new MapPoint(0.5, 0.5)));
        Assert.HasCount(3, spots.Distinct());
    }

    [TestMethod]
    [DataRow(1.0, MapGridKind.Square, true)]
    [DataRow(1.5, MapGridKind.Square, true)]
    [DataRow(2.0, MapGridKind.Square, true)]     // neighbours' middles 1 m apart edge to edge: within Range 1
    [DataRow(2.5, MapGridKind.Square, false)]
    [DataRow(5.0, MapGridKind.Square, false)]
    [DataRow(0.0, MapGridKind.Square, true)]     // unset: the default 1.5 m
    [DataRow(1.5, MapGridKind.None, false)]
    public void SnapsToSquares_BySquareSize_OnlySmallSquares(double metersPerSquare, MapGridKind kind, bool expected)
    {
        Assert.AreEqual(expected, TokenLayout.SnapsToSquares(metersPerSquare, kind));
    }

    [TestMethod]
    [DataRow(0, 4.2, 4.7)]       // the point itself, not its square's middle
    [DataRow(1, 4.5, 4.7)]       // then 1.5 m (0.3 of a 5 m square) to the right, ...
    [DataRow(2, 4.2, 5.0)]       // ... below
    [DataRow(3, 3.9, 4.7)]       // ... left
    public void Spread_OnBigSquares_FreePointsCloseTogether(int index, double expectedX, double expectedY)
    {
        var spots = TokenLayout.Spread(new MapPoint(4.2, 4.7), index + 1, 10, 10, [], metersPerSquare: 5);

        Assert.AreEqual(expectedX, spots[index].X, 1e-9);
        Assert.AreEqual(expectedY, spots[index].Y, 1e-9);
    }

    [TestMethod]
    public void Spread_OnBigSquares_SkipsTakenPointsAndStaysOnTheMap()
    {
        var spots = TokenLayout.Spread(new MapPoint(0, 0), 3, 10, 10, [new MapPoint(0, 0)], metersPerSquare: 5);

        // The corner is moved half a person (0.5 m, 0.1 of a 5 m square) inside the map, where the token at
        // (0, 0) is too near; then the points a step (0.3) from it
        Assert.AreEqual(0.4, spots[0].X, 1e-9);
        Assert.AreEqual(0.1, spots[0].Y, 1e-9);
        Assert.AreEqual(0.1, spots[1].X, 1e-9);
        Assert.AreEqual(0.4, spots[1].Y, 1e-9);
        Assert.AreEqual(0.4, spots[2].X, 1e-9);
        Assert.AreEqual(0.4, spots[2].Y, 1e-9);
        Assert.IsTrue(spots.All(p => p.X >= 0.1 - 1e-9 && p.Y >= 0.1 - 1e-9));
    }

    [TestMethod]
    public void Spread_OnBigSquares_AtTheEdge_StaysHalfAPersonInside()
    {
        var spots = TokenLayout.Spread(new MapPoint(10, 3), 1, 10, 10, [], metersPerSquare: 5);

        Assert.AreEqual(9.9, spots[0].X, 1e-9);
        Assert.AreEqual(3, spots[0].Y, 1e-9);
    }

    [TestMethod]
    public void Spread_OnBigSquares_ATokenNearerThanAStepTakesThePoint()
    {
        // 0.8 m off the point (0.16 of a 5 m square): two 1 m tokens there would overlap
        var spots = TokenLayout.Spread(new MapPoint(4.2, 4.7), 1, 10, 10, [new MapPoint(4.36, 4.7)], metersPerSquare: 5);

        Assert.AreNotEqual(new MapPoint(4.2, 4.7), spots[0]);
        Assert.IsGreaterThanOrEqualTo(0.3 - 1e-9, Math.Sqrt(Math.Pow(spots[0].X - 4.36, 2) + Math.Pow(spots[0].Y - 4.7, 2)));
    }

    [TestMethod]
    public void Spread_Gridless_FreePointsAStepApart()
    {
        var spots = TokenLayout.Spread(new MapPoint(4.2, 4.7), 2, 10, 10, [], metersPerSquare: 1.5, kind: MapGridKind.None);

        Assert.AreEqual(new MapPoint(4.2, 4.7), spots[0]);
        Assert.AreEqual(5.2, spots[1].X, 1e-9);
        Assert.AreEqual(4.7, spots[1].Y, 1e-9);
    }

    [TestMethod]
    public async Task TokenPlacer_PartyOnBigSquares_FreePointsCloseTogether()
    {
        var w = await SetupAsync();
        var map = await Portal<MapEdit>().FetchAsync(w.MapId);
        map.MetersPerSquare = 5;
        _ = await map.SaveAsync();
        var sceneId = await ActivateAsync(w);

        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, 5.2, 4.7);

        var tokens = await SceneDal.GetTokensAsync(sceneId);
        var alia = tokens.Single(t => t.CharacterId == w.AlicePc);
        var borin = tokens.Single(t => t.CharacterId == w.BobPc);
        // Alphabetical: Alia on the point itself (not its square's middle), Borin 1.5 m to the right
        Assert.AreEqual((5.2, 4.7), (alia.X, alia.Y));
        Assert.AreEqual(5.5, borin.X, 1e-9);
        Assert.AreEqual(4.7, borin.Y, 1e-9);
        Assert.IsFalse((await Portal<SceneView>().FetchAsync(w.TableId)).SnapTokens);
    }

    // ----- TokenMover -----

    [TestMethod]
    public async Task TokenMover_PlayerMovesOwnToken_NotSomeoneElses()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, 2.5, 2.5);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.VisibleNpc, 9.5, 9.5);
        var aliceToken = await TokenOfAsync(sceneId, w.AlicePc);
        var bobToken = await TokenOfAsync(sceneId, w.BobPc);
        var npcToken = await TokenOfAsync(sceneId, w.VisibleNpc);

        SignInAsPlayer(Alice);
        var moved = await Portal<TokenMover>().ExecuteAsync(w.TableId, aliceToken, 4.25, 6.75);
        await Denied(() => Portal<TokenMover>().ExecuteAsync(w.TableId, bobToken, 1.0, 1.0));
        await Denied(() => Portal<TokenMover>().ExecuteAsync(w.TableId, npcToken, 1.0, 1.0));
        SignInAsPlayer(Stranger);
        await Denied(() => Portal<TokenMover>().ExecuteAsync(w.TableId, aliceToken, 1.0, 1.0));

        Assert.AreEqual((4.25, 6.75), (moved.X, moved.Y));
        var stored = (await SceneDal.GetTokenAsync(aliceToken))!;
        Assert.AreEqual((4.25, 6.75), (stored.X, stored.Y));
        Assert.AreNotEqual(1.0, (await SceneDal.GetTokenAsync(bobToken))!.X);
    }

    [TestMethod]
    public async Task TokenMover_AnotherTablesTokenWithOwnCharacterId_IsDenied()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.AlicePc, 2.5, 2.5);
        var aliceToken = await TokenOfAsync(sceneId, w.AlicePc);
        var other = await TableDal.SaveTableAsync(new GameTable { Id = Guid.NewGuid(), Name = "Other", GameMasterId = OtherGm, CreatedAt = DateTime.UtcNow });

        SignInAsPlayer(Alice);
        await Denied(() => Portal<TokenMover>().ExecuteAsync(other.Id, aliceToken, 1.0, 1.0));
    }

    [TestMethod]
    public async Task TokenMover_Gm_MovesAnyToken()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.BobPc, 2.5, 2.5);
        var bobToken = await TokenOfAsync(sceneId, w.BobPc);

        await Portal<TokenMover>().ExecuteAsync(w.TableId, bobToken, 12.5, 8.5);

        Assert.AreEqual(12.5, (await SceneDal.GetTokenAsync(bobToken))!.X);
    }

    [TestMethod]
    public async Task TokenMover_Locked_RefusesPlayersNotTheGm()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.AlicePc, 2.5, 2.5);
        var aliceToken = await TokenOfAsync(sceneId, w.AlicePc);
        await Portal<TokenLockSetter>().ExecuteAsync(w.TableId, true);

        SignInAsPlayer(Alice);
        Assert.AreEqual(SceneMessages.TokensLocked,
            await RefusedAsync(() => Portal<TokenMover>().ExecuteAsync(w.TableId, aliceToken, 4.0, 4.0)));
        Assert.IsFalse((await Portal<SceneView>().FetchAsync(w.TableId)).Tokens!.Single(t => t.Id == aliceToken).CanMove);
        await Denied(() => Portal<TokenLockSetter>().ExecuteAsync(w.TableId, false));

        SignInAsGm();
        await Portal<TokenMover>().ExecuteAsync(w.TableId, aliceToken, 4.0, 4.0);
        await Portal<TokenLockSetter>().ExecuteAsync(w.TableId, false);
        SignInAsPlayer(Alice);
        await Portal<TokenMover>().ExecuteAsync(w.TableId, aliceToken, 5.0, 5.0);
        Assert.AreEqual(5.0, (await SceneDal.GetTokenAsync(aliceToken))!.X);
    }

    [TestMethod]
    [DataRow(-3.0, 4.0, 0.0, 4.0)]
    [DataRow(25.0, -1.0, 20.0, 0.0)]
    [DataRow(7.0, 99.0, 7.0, 10.0)]
    [DataRow(double.NaN, 3.0, 10.0, 3.0)]
    public async Task TokenMover_OffTheMap_IsKeptOnIt(double x, double y, double expectedX, double expectedY)
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.AlicePc, 2.5, 2.5);
        var aliceToken = await TokenOfAsync(sceneId, w.AlicePc);

        SignInAsPlayer(Alice);
        var moved = await Portal<TokenMover>().ExecuteAsync(w.TableId, aliceToken, x, y);

        Assert.AreEqual((expectedX, expectedY), (moved.X, moved.Y));
        var stored = (await SceneDal.GetTokenAsync(aliceToken))!;
        Assert.AreEqual((expectedX, expectedY), (stored.X, stored.Y));
    }

    [TestMethod]
    public async Task TokenMover_RemovedToken_IsRefusedWithAMessage()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.AlicePc, 2.5, 2.5);
        var aliceToken = await TokenOfAsync(sceneId, w.AlicePc);
        await Portal<TokenRemover>().ExecuteAsync(w.TableId, aliceToken);

        SignInAsPlayer(Alice);
        Assert.AreEqual(SceneMessages.TokenGone,
            await RefusedAsync(() => Portal<TokenMover>().ExecuteAsync(w.TableId, aliceToken, 4.0, 4.0)));
    }

    // ----- SceneView -----

    [TestMethod]
    public async Task SceneView_HiddenNpc_AbsentForPlayersPresentForTheGm()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, 2.5, 2.5);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.HiddenNpc, 8.5, 8.5);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.VisibleNpc, 9.5, 8.5);
        await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = sceneId, Kind = SceneTokenKind.Object, Name = "Trapdoor", Hidden = true, X = 1, Y = 1 });
        await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = sceneId, Kind = SceneTokenKind.Object, Name = "Crate", X = 1, Y = 2 });

        var gmView = await Portal<SceneView>().FetchAsync(w.TableId);
        SignInAsPlayer(Alice);
        var aliceView = await Portal<SceneView>().FetchAsync(w.TableId);
        var gmTokens = gmView.Tokens!;
        var aliceTokens = aliceView.Tokens!;

        Assert.IsTrue(gmView.IsGameMaster);
        CollectionAssert.AreEquivalent(new[] { "Alia", "Borin", "Crate", "Innkeeper", "Lurker", "Trapdoor" }, gmTokens.Select(t => t.Name).ToArray());
        CollectionAssert.AreEquivalent(new[] { "Lurker", "Trapdoor" }, gmTokens.Where(t => t.HiddenFromPlayers).Select(t => t.Name).ToArray());
        Assert.IsTrue(gmTokens.All(t => t.CanMove));

        Assert.IsFalse(aliceView.IsGameMaster);
        CollectionAssert.AreEquivalent(new[] { "Alia", "Borin", "Crate", "Innkeeper" }, aliceTokens.Select(t => t.Name).ToArray());
        var mine = aliceTokens.Single(t => t.IsMine);
        Assert.AreEqual(("Alia", true), (mine.Name, mine.CanMove));
        Assert.IsTrue(aliceTokens.Where(t => !t.IsMine).All(t => !t.CanMove));
    }

    [TestMethod]
    public async Task SceneView_NpcRevealed_PlayersSeeItsToken()
    {
        var w = await SetupAsync();
        await ActivateAsync(w);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.HiddenNpc, 8.5, 8.5);

        var updates = await CollectUpdatesAsync(w.TableId, () => Portal<NpcVisibilitySetter>().ExecuteAsync(w.TableId, w.HiddenNpc, true));

        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.TokensChanged), "map views are told to fetch again");
        // Bob's character is where it can see the NPC (stage 5: players are sent only what their characters see)
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.BobPc, 6.5, 8.5);
        SignInAsPlayer(Bob);
        CollectionAssert.AreEquivalent(new[] { "Borin", "Lurker" }, (await Portal<SceneView>().FetchAsync(w.TableId)).Tokens!.Select(t => t.Name).ToArray());
    }

    [TestMethod]
    public async Task SceneView_NpcToken_CarriesItsDisposition_NullForOthers()
    {
        var w = await SetupAsync();
        await ActivateAsync(w);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.VisibleNpc, 8.5, 8.5);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.AlicePc, 2.5, 2.5);

        // The GM turns the NPC friendly in play (design/NPC_DISPOSITION.md)
        await Portal<NpcDispositionSetter>().ExecuteAsync(w.TableId, w.VisibleNpc, NpcDisposition.Friendly);

        var view = await Portal<SceneView>().FetchAsync(w.TableId);
        var tokens = view.Tokens!;
        Assert.AreEqual("Friendly", tokens.Single(t => t.Name == "Innkeeper").Disposition);
        Assert.IsNull(tokens.Single(t => t.Name == "Alia").Disposition, "a player character's token has none");
    }

    [TestMethod]
    public async Task SceneView_TableMembersOnly()
    {
        var w = await SetupAsync();
        await ActivateAsync(w);

        SignInAsPlayer(Stranger);
        await Denied(() => Portal<SceneView>().FetchAsync(w.TableId));
        // Another game master (who may read tables in general) isn't a member of this one
        SignInAsGm(OtherGm);
        await Denied(() => Portal<SceneView>().FetchAsync(w.TableId));
        await Denied(() => Portal<SceneList>().FetchAsync(w.TableId));
        SignInAsPlayer(Bob);
        await Denied(() => Portal<SceneList>().FetchAsync(w.TableId));
        Assert.IsTrue((await Portal<SceneView>().FetchAsync(w.TableId)).HasScene);
    }

    [TestMethod]
    public async Task SceneView_TablesAgent_SeesEveryTokenAndMovesNone()
    {
        var w = await SetupAsync();
        await ActivateAsync(w);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.HiddenNpc, 8.5, 8.5);

        SignInAsAgent(w.TableId);
        var view = await Portal<SceneView>().FetchAsync(w.TableId);

        var token = view.Tokens!.Single();
        Assert.AreEqual("Lurker", token.Name);
        Assert.IsFalse(token.CanMove);
        Assert.IsFalse(view.IsGameMaster);
    }

    // ----- Images, pings, updates -----

    [TestMethod]
    public async Task ReadAsync_SceneImage_TableMembersMaySeeItOthersMayNot()
    {
        var w = await SetupAsync();
        var images = Services!.GetRequiredService<MapImageService>();
        SignInAsPlayer(Alice);
        Assert.AreEqual(MapImageReadStatus.NotAllowed, (await images.ReadAsync(w.ImageId)).Status, "no scene uses it yet");

        SignInAsGm();
        await ActivateAsync(w);

        SignInAsPlayer(Alice);
        await using (var read = await images.ReadAsync(w.ImageId))
            Assert.AreEqual(MapImageReadStatus.Ok, read.Status);
        SignInAsPlayer(Stranger);
        Assert.AreEqual(MapImageReadStatus.NotAllowed, (await images.ReadAsync(w.ImageId)).Status);
        SignInAsGm(OtherGm);
        Assert.AreEqual(MapImageReadStatus.NotAllowed, (await images.ReadAsync(w.ImageId)).Status);
    }

    /// <summary>
    /// Puts up a scene whose document has the map's background plus another image on a GM layer
    /// (players don't see it); returns that image's id. Signed in as the GM.
    /// </summary>
    private async Task<int> ActivateWithGmLayerImageAsync(World w, bool backgroundHidden = false)
    {
        var secret = await Services!.GetRequiredService<MapImageService>().UploadAsync(new MemoryStream(MapImageHeaderTests.Png(300, 300)));
        var doc = (await MapDal.GetMapAsync(w.MapId)).Document;
        if (backgroundHidden)
            doc.Layers.Single(l => l.Kind == MapLayerKind.Background).VisibleToPlayers = false;
        var gmLayer = new MapLayerDto { Id = Guid.NewGuid(), Name = "Secret room", Kind = MapLayerKind.Gm, VisibleToPlayers = false, Order = 5 };
        doc.Layers.Add(gmLayer);
        doc.Images.Add(new MapImagePlacementDto { Id = Guid.NewGuid(), LayerId = gmLayer.Id, ImageId = secret.Image!.Id, X = 1, Y = 1, Width = 3, Height = 3 });
        var scene = await SceneDal.AddSceneAsync(new SceneDto { TableId = w.TableId, SourceMapId = w.MapId, Name = "With secrets", Document = doc });
        await TableDal.SetActiveSceneAsync(w.TableId, scene.Id);
        return secret.Image.Id;
    }

    [TestMethod]
    public async Task ReadAsync_ImageOnAGmLayer_RefusedToPlayersAllowedToTheGm()
    {
        var w = await SetupAsync();
        var secretId = await ActivateWithGmLayerImageAsync(w);
        var images = Services!.GetRequiredService<MapImageService>();

        SignInAsPlayer(Alice);
        Assert.AreEqual(MapImageReadStatus.NotAllowed, (await images.ReadAsync(secretId)).Status);
        await using (var read = await images.ReadAsync(w.ImageId))
            Assert.AreEqual(MapImageReadStatus.Ok, read.Status, "the background is the players'");

        // Another GM who plays at the table is a player there
        SignIn(42, Roles.Administrator);
        var guest = Portal<CharacterEdit>().Create(OtherGm);
        guest.Name = "Guest";
        guest = await guest.SaveAsync();
        await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = w.TableId, CharacterId = guest.Id, PlayerId = OtherGm, JoinedAt = DateTime.UtcNow });
        SignInAsGm(OtherGm);
        Assert.AreEqual(MapImageReadStatus.NotAllowed, (await images.ReadAsync(secretId)).Status);

        // The table's GM (here also the uploader; the table's GM alone: the next test) and its agent
        SignInAsGm();
        await using (var read = await images.ReadAsync(secretId))
            Assert.AreEqual(MapImageReadStatus.Ok, read.Status);
        SignInAsAgent(w.TableId);
        await using (var read = await images.ReadAsync(secretId))
            Assert.AreEqual(MapImageReadStatus.Ok, read.Status, "the table's agent sees every layer");
    }

    [TestMethod]
    public async Task ReadAsync_SceneTakenDown_RefusedToPlayersAllowedToTheTablesGm()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        await Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.None, 0);
        // The image's uploader isn't the table's GM now: that GM reads it as the table's GM
        await TableDal.SaveTableAsync(await RetableAsync(w.TableId, OtherGm));
        var images = Services!.GetRequiredService<MapImageService>();

        SignInAsPlayer(Alice);
        Assert.AreEqual(MapImageReadStatus.NotAllowed, (await images.ReadAsync(w.ImageId)).Status);
        SignInAsGm(OtherGm);
        await using (var read = await images.ReadAsync(w.ImageId))
            Assert.AreEqual(MapImageReadStatus.Ok, read.Status);

        await Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.Scene, sceneId);
        SignInAsPlayer(Alice);
        await using (var read = await images.ReadAsync(w.ImageId))
            Assert.AreEqual(MapImageReadStatus.Ok, read.Status, "up again");
    }

    /// <summary>The table with another game master (the stored copy, ready to save).</summary>
    private async Task<GameTable> RetableAsync(Guid tableId, int gameMasterId)
    {
        var table = await TableDal.GetTableAsync(tableId);
        table.GameMasterId = gameMasterId;
        return table;
    }

    [TestMethod]
    public async Task SceneView_BackgroundOnALayerPlayersDontSee_NotSentToPlayers()
    {
        var w = await SetupAsync();
        await ActivateWithGmLayerImageAsync(w, backgroundHidden: true);

        Assert.AreEqual(MapImageService.UrlFor(w.ImageId), (await Portal<SceneView>().FetchAsync(w.TableId)).BackgroundUrl);
        SignInAsPlayer(Alice);
        // (CSLA gives an unset string property an empty string)
        Assert.IsTrue(string.IsNullOrEmpty((await Portal<SceneView>().FetchAsync(w.TableId)).BackgroundUrl));
        Assert.AreEqual(MapImageReadStatus.NotAllowed, (await Services!.GetRequiredService<MapImageService>().ReadAsync(w.ImageId)).Status);
    }

    [TestMethod]
    public async Task AddTokenAsync_ReusedTokenId_IsAnOperationFailureNotADuplicateCharacter()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        var token = await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = sceneId, Kind = SceneTokenKind.Object, Name = "Crate" });

        await Assert.ThrowsExactlyAsync<OperationFailedException>(() =>
            SceneDal.AddTokenAsync(new SceneTokenDto { Id = token.Id, SceneId = sceneId, CharacterId = w.AlicePc, Name = "Alia" }));
    }

    [TestMethod]
    public async Task SaveAsync_ImageSeenOnlyThroughATablesScene_CantGoOnTheirOwnMap()
    {
        var w = await SetupAsync();
        await ActivateAsync(w);
        // Another GM plays at this table
        SignIn(42, Roles.Administrator);
        var theirPc = Portal<CharacterEdit>().Create(OtherGm);
        theirPc.Name = "Guest";
        theirPc = await theirPc.SaveAsync();
        await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = w.TableId, CharacterId = theirPc.Id, PlayerId = OtherGm, JoinedAt = DateTime.UtcNow });

        SignInAsGm(OtherGm);
        await using (var read = await Services!.GetRequiredService<MapImageService>().ReadAsync(w.ImageId))
            Assert.AreEqual(MapImageReadStatus.Ok, read.Status, "they see it at the table");
        var map = await Portal<MapEdit>().CreateAsync();
        map.Name = "Copied";
        map.SetBackgroundImage(w.ImageId, 2000, 1000);

        var ex = await Assert.ThrowsAsync<DataPortalException>(() => map.SaveAsync());
        Assert.IsInstanceOfType<Csla.Security.SecurityException>(ex.BusinessException);
    }

    [TestMethod]
    public async Task GetUsesAsync_MapSavedChangedAndDeleted_IndexFollows()
    {
        var w = await SetupAsync();
        var imageDal = Services!.GetRequiredService<IMapImageDal>();
        CollectionAssert.AreEqual(new[] { Gm }, (await imageDal.GetUsesAsync(w.ImageId)).MapOwnerIds);

        var map = await Portal<MapEdit>().FetchAsync(w.MapId);
        map.ClearBackgroundImage();
        map = await map.SaveAsync();
        Assert.IsEmpty((await imageDal.GetUsesAsync(w.ImageId)).MapOwnerIds);

        map.SetBackgroundImage(w.ImageId, 2000, 1000);
        _ = await map.SaveAsync();
        await ActivateAsync(w);
        await Portal<MapEdit>().DeleteAsync(w.MapId);

        var uses = await imageDal.GetUsesAsync(w.ImageId);
        Assert.IsEmpty(uses.MapOwnerIds);
        CollectionAssert.AreEqual(new[] { w.TableId }, uses.SceneTableIds, "the scene keeps its own copy");
    }

    [TestMethod]
    public async Task Commands_PublishWhatChangedForTheTable()
    {
        var w = await SetupAsync();
        var sceneId = 0;
        Guid aliceToken = default;

        var updates = await CollectUpdatesAsync(w.TableId, async () =>
        {
            sceneId = await ActivateAsync(w);
            await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.AlicePc, 2.5, 2.5);
            aliceToken = await TokenOfAsync(sceneId, w.AlicePc);
            SignInAsPlayer(Alice);
            await Portal<TokenMover>().ExecuteAsync(w.TableId, aliceToken, 30.0, 3.5);
            await Portal<MapPinger>().ExecuteAsync(w.TableId, 4.0, 5.0);
            SignInAsGm();
            await Portal<TokenLockSetter>().ExecuteAsync(w.TableId, true);
            await Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.None, 0);
        });

        CollectionAssert.AreEqual(new[]
        {
            MapUpdateKind.SceneActivated, MapUpdateKind.TokensChanged, MapUpdateKind.TokenMoved,
            MapUpdateKind.Ping, MapUpdateKind.LockChanged, MapUpdateKind.SceneDeactivated
        }, updates.Select(u => u.Kind).ToArray());
        Assert.IsTrue(updates.All(u => u.TableId == w.TableId));
        var move = updates[2];
        Assert.AreEqual((aliceToken, 20.0, 3.5), (move.TokenId!.Value, move.X, move.Y), "where it ended up, on the map");
        var ping = updates[3];
        Assert.AreEqual(("Alia", Alice, 4.0, 5.0, sceneId), (ping.By, ping.ByPlayerId, ping.X, ping.Y, ping.SceneId!.Value));
    }

    [TestMethod]
    public async Task MapPinger_NotAMember_IsDenied()
    {
        var w = await SetupAsync();
        await ActivateAsync(w);

        SignInAsPlayer(Stranger);
        await Denied(() => Portal<MapPinger>().ExecuteAsync(w.TableId, 1.0, 1.0));
    }

    // ----- Cascades -----

    [TestMethod]
    public async Task DeleteTableAsync_TakesItsScenesTokensAndImageUses()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, 2.5, 2.5);

        await TableDal.DeleteTableAsync(w.TableId);

        await Assert.ThrowsAsync<NotFoundException>(() => SceneDal.GetSceneAsync(sceneId));
        Assert.IsEmpty(await SceneDal.GetTokensAsync(sceneId));
        Assert.IsEmpty((await Services!.GetRequiredService<IMapImageDal>().GetUsesAsync(w.ImageId)).SceneTableIds);
        Assert.IsNotNull(await MapDal.GetMapOwnerAsync(w.MapId), "the library map stays");
    }

    [TestMethod]
    public async Task DeleteCharacterAndLeaveTable_TakeTheCharactersTokens()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, 2.5, 2.5);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.VisibleNpc, 8.5, 8.5);

        await Services!.GetRequiredService<ICharacterDal>().DeleteCharacterAsync(w.AlicePc);
        await TableDal.RemoveCharacterFromTableAsync(w.TableId, w.BobPc);

        CollectionAssert.AreEqual(new[] { w.VisibleNpc }, (await SceneDal.GetTokensAsync(sceneId)).Select(t => t.CharacterId!.Value).ToArray());
    }

    [TestMethod]
    public async Task TableCharacterAttacher_PcMovesToAnotherTable_ItsTokenGoesAndTheOldTableIsTold()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.BobPc, 2.5, 2.5);
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var bob = await characterDal.GetCharacterAsync(w.BobPc);
        bob.IsPlayable = true;
        await characterDal.SaveCharacterAsync(bob);
        var other = await TableDal.SaveTableAsync(new GameTable { Id = Guid.NewGuid(), Name = "Other", GameMasterId = OtherGm, CreatedAt = DateTime.UtcNow });

        SignInAsPlayer(Bob);
        var updates = await CollectUpdatesAsync(w.TableId, async () =>
        {
            var attacher = await Portal<TableCharacterAttacher>().ExecuteAsync(w.BobPc, other.Id, Bob);
            Assert.IsTrue(attacher.Success, attacher.ErrorMessage);
        });

        Assert.IsEmpty(await SceneDal.GetTokensAsync(sceneId));
        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.TokensChanged));
    }

    [TestMethod]
    public async Task CharacterEditDelete_CharacterOnAMap_TheTableIsTold()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.VisibleNpc, 2.5, 2.5);

        var updates = await CollectUpdatesAsync(w.TableId, () => Portal<CharacterEdit>().DeleteAsync(w.VisibleNpc));

        Assert.IsEmpty(await SceneDal.GetTokensAsync(sceneId));
        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.TokensChanged));
    }

    [TestMethod]
    public async Task TableEditDelete_TableWithAScene_MapViewsAreTold()
    {
        var w = await SetupAsync();
        await ActivateAsync(w);

        var updates = await CollectUpdatesAsync(w.TableId, () => Portal<TableEdit>().DeleteAsync(w.TableId));

        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.SceneDeactivated));
    }

    [TestMethod]
    public async Task TokenMover_SceneNotUp_RefusesPlayersNotTheGm()
    {
        var w = await SetupAsync();
        var first = await ActivateAsync(w);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.AlicePc, 2.5, 2.5);
        var aliceToken = await TokenOfAsync(first, w.AlicePc);
        await ActivateAsync(w); // another scene is up now

        SignInAsPlayer(Alice);
        Assert.AreEqual(SceneMessages.SceneNotUp,
            await RefusedAsync(() => Portal<TokenMover>().ExecuteAsync(w.TableId, aliceToken, 4.5, 4.5)));
        SignInAsGm();
        await Portal<TokenMover>().ExecuteAsync(w.TableId, aliceToken, 4.5, 4.5);
        Assert.AreEqual(4.5, (await SceneDal.GetTokenAsync(aliceToken))!.X);
    }

    [TestMethod]
    public async Task ReadAsync_SceneImage_TheTablesAgentMaySeeItAnotherTablesMayNot()
    {
        var w = await SetupAsync();
        await ActivateAsync(w);
        var images = Services!.GetRequiredService<MapImageService>();

        SignInAsAgent(w.TableId);
        await using (var read = await images.ReadAsync(w.ImageId))
            Assert.AreEqual(MapImageReadStatus.Ok, read.Status);
        SignInAsAgent(Guid.NewGuid());
        Assert.AreEqual(MapImageReadStatus.NotAllowed, (await images.ReadAsync(w.ImageId)).Status);
    }

    [TestMethod]
    public async Task DeleteAsync_ImageUsedByMapAndScene_ItsUsesGoWithIt()
    {
        var w = await SetupAsync();
        await ActivateAsync(w);
        var imageDal = Services!.GetRequiredService<IMapImageDal>();

        await imageDal.DeleteAsync(w.ImageId);

        var uses = await imageDal.GetUsesAsync(w.ImageId);
        Assert.IsEmpty(uses.MapOwnerIds);
        Assert.IsEmpty(uses.SceneTableIds);
    }

    [TestMethod]
    public async Task SceneDeleter_ActiveScene_TableHasNoneAndTokensGo()
    {
        var w = await SetupAsync();
        var sceneId = await ActivateAsync(w);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, 2.5, 2.5);

        SignInAsPlayer(Alice);
        await Denied(() => Portal<SceneDeleter>().ExecuteAsync(w.TableId, sceneId));
        SignInAsGm();
        await Portal<SceneDeleter>().ExecuteAsync(w.TableId, sceneId);

        Assert.IsNull((await TableDal.GetTableAsync(w.TableId)).ActiveSceneId);
        Assert.IsEmpty(await SceneDal.GetTokensAsync(sceneId));
        Assert.IsEmpty(await SceneDal.GetScenesByTableAsync(w.TableId));
    }
}
