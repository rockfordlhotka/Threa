using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Map;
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
/// Powers on a place, the players' picture (design/POWERS.md "Built (stage 7)", the follow-up): a scene view carries the
/// places (regions a power drew) its viewer may see, as a shape and a label: the GM's every one; a player's only those
/// their side sees some part of now; never another region, a trigger or the GM's data; a hidden caster's name kept out.
/// </summary>
[TestClass]
public class ScenePlaceViewTests : TestBase
{
    private const int Gm = 42, Alice = 101, Bob = 102;
    private const long Start = 1_000_000;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<IDiceRoller>(new DeterministicDiceRoller());
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private sealed record World(Guid TableId, int SceneId, int AlicePc, int BobPc);

    private ISceneDal SceneDal => Services!.GetRequiredService<ISceneDal>();
    private ITableDal TableDal => Services!.GetRequiredService<ITableDal>();
    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();

    private void SignInAsGm() => SignIn(Gm, Roles.GameMaster);

    /// <summary>
    /// The GM's table with Alice's Alia and Bob's Borin, a 20 × 10 map in full light with per-character vision, a wall
    /// down x = 10 (Alia sees nothing past it), Alia at (2.5, 5.5) and Borin not placed. Signed in as the GM.
    /// </summary>
    private async Task<World> SetupAsync()
    {
        InitServices(seedData: false);
        async Task<int> NewCharacterAsync(int playerId, string name)
        {
            var c = Portal<CharacterEdit>().Create(playerId);
            c.Name = name;
            c.CurrentGameTimeSeconds = Start;
            return (await c.SaveAsync()).Id;
        }
        var alia = await NewCharacterAsync(Alice, "Alia");
        var borin = await NewCharacterAsync(Bob, "Borin");
        var table = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, StartTimeSeconds = Start
        });
        foreach (var (id, playerId) in new[] { (alia, Alice), (borin, Bob) })
            await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = id, PlayerId = playerId, JoinedAt = DateTime.UtcNow });

        SignInAsGm();
        var map = await Portal<MapEdit>().CreateAsync();
        map.Name = "Keep";
        map.WidthSquares = 20;
        map.HeightSquares = 10;
        map = await map.SaveAsync();
        var sceneId = (await Portal<SceneActivator>().ExecuteAsync(table.Id, SceneActivation.FromMap, map.Id)).SceneId!.Value;
        var w = new World(table.Id, sceneId, alia, borin);
        await ChangeDocumentAsync(w, d =>
        {
            d.AmbientLight = 1;
            MapWallChanges.AddLine(d, [10, 0, 10, 10], WallKind.Wall);
        });
        await Portal<VisionModeSetter>().ExecuteAsync(table.Id, SceneVisionMode.PerCharacter);
        await Portal<TokenPlacer>().ExecuteAsync(table.Id, alia, 2.5, 5.5);
        return w;
    }

    private async Task ChangeDocumentAsync(World w, Action<MapDocumentDto> change)
    {
        var scene = await SceneDal.GetSceneAsync(w.SceneId);
        change(scene.Document);
        await SceneDal.SaveSceneDocumentAsync(scene);
    }

    /// <summary>A place (a region a power drew) of Alia's "Fire Field": a circle of 1 square at (x, y); its id.</summary>
    private async Task<Guid> PlaceAsync(World w, double x, double y, bool gmOnly = false, bool darkness = false, string? name = null,
        bool visible = true)
    {
        var id = Guid.Empty;
        await ChangeDocumentAsync(w, d =>
        {
            var region = MapRegionChanges.Add(d, MapRegionShape.Circle, [x, y], 1);
            region.Name = name ?? "Alia's Fire Field";
            region.Darkness = darkness;
            region.Power = new MapRegionPowerDto
            {
                CasterId = w.AlicePc, CasterName = "Alia", PowerName = "Fire Field", EndsAtSeconds = Start + 60, GmOnly = gmOnly,
                Visible = visible
            };
            region.Triggers.Add(new MapRegionTriggerDto { Id = Guid.NewGuid(), When = MapTriggerWhen.TokenEnters, Automatic = true, Armed = true });
            id = region.Id;
        });
        return id;
    }

    /// <summary>A trap region "Pit" (no power) over (4, 7)-(6, 9); its id.</summary>
    private async Task<Guid> PitAsync(World w)
    {
        var id = Guid.Empty;
        await ChangeDocumentAsync(w, d =>
        {
            var region = MapRegionChanges.Add(d, MapRegionShape.Rectangle, [4, 7, 6, 9], 0);
            region.Name = "Pit";
            id = region.Id;
        });
        return id;
    }

    private async Task<SceneView> ViewAsync(World w, int? player = null)
    {
        if (player is { } id)
            SignIn(id, Roles.Player);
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

    [TestMethod]
    public async Task Player_SeesAPlaceTheirCharacterSees_ShapeAndLabelOnly()
    {
        var w = await SetupAsync();
        var fire = await PlaceAsync(w, 5.5, 5.5);

        var place = (await ViewAsync(w, Alice)).Places!.Single();

        Assert.AreEqual(fire, place.Id);
        Assert.AreEqual(MapRegionShape.Circle, place.Shape);
        Assert.AreEqual(5.5, place.Points.Single().X, 1e-9);
        Assert.AreEqual(1, place.Radius, 1e-9);
        Assert.AreEqual("Alia's Fire Field", place.Label);
        Assert.IsFalse(place.Darkness);
        // Only the shape and its label: nothing of its triggers, its caster's id, its end or its concentration
        CollectionAssert.AreEquivalent(
            new[] { nameof(ScenePlace.Id), nameof(ScenePlace.Shape), nameof(ScenePlace.Points), nameof(ScenePlace.Radius), nameof(ScenePlace.Label), nameof(ScenePlace.Darkness) },
            typeof(ScenePlace).GetProperties().Select(p => p.Name).Where(n => n != "EqualityContract").ToList());
    }

    [TestMethod]
    public async Task Player_PlaceOutOfSight_NotSent()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, 15, 5); // past the wall

        Assert.AreEqual(0, (await ViewAsync(w, Alice)).Places!.Count);
    }

    [TestMethod]
    public async Task Player_PlacePartlyInSight_Sent()
    {
        var w = await SetupAsync();
        await ChangeDocumentAsync(w, d =>
        {
            var region = MapRegionChanges.Add(d, MapRegionShape.Rectangle, [8, 4, 12, 7], 0);
            region.Name = "Alia's Web";
            region.Power = new MapRegionPowerDto { CasterId = w.AlicePc, CasterName = "Alia", PowerName = "Web" };
        });

        Assert.AreEqual("Alia's Web", (await ViewAsync(w, Alice)).Places!.Single().Label, "its near part is in sight");
    }

    [TestMethod]
    public async Task Player_WithNoCharacterOnTheScene_SeesNoPlace()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, 5.5, 5.5);

        Assert.AreEqual(0, (await ViewAsync(w, Bob)).Places!.Count, "per-character vision: Borin isn't placed");
    }

    [TestMethod]
    public async Task Player_OtherRegions_NeverSent()
    {
        var w = await SetupAsync();
        await PitAsync(w);
        var fire = await PlaceAsync(w, 5.5, 5.5);

        var view = await ViewAsync(w, Alice);

        Assert.AreEqual(fire, view.Places!.Single().Id, "the pit in plain sight isn't a place");
        Assert.AreEqual(0, view.FoundRegions!.Count);
    }

    [TestMethod]
    public async Task Player_HiddenCaster_LabelIsThePowerOnly()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, 5.5, 5.5, gmOnly: true, name: "Guard's Fire Field");

        Assert.AreEqual("Fire Field", (await ViewAsync(w, Alice)).Places!.Single().Label);
        Assert.AreEqual("Fire Field", (await ViewAsync(w)).Places!.Single().Label, "the GM's picture says the same; the GM's region tools have the rest");
    }

    [TestMethod]
    public async Task ViewAsGm_PlacesInAndOutOfSight_SeesEveryPlace()
    {
        var w = await SetupAsync();
        await PitAsync(w);
        var near = await PlaceAsync(w, 5.5, 5.5);
        var far = await PlaceAsync(w, 15, 5);

        CollectionAssert.AreEquivalent(new[] { near, far }, (await ViewAsync(w)).Places!.Select(p => p.Id).ToList());
    }

    [TestMethod]
    public async Task ViewAsPlayer_WholeMapShown_SeesEveryPlace()
    {
        var w = await SetupAsync();
        await PitAsync(w);
        var near = await PlaceAsync(w, 5.5, 5.5);
        var far = await PlaceAsync(w, 15, 5);
        await Portal<PlayersSeeAllSetter>().ExecuteAsync(w.TableId, true);

        CollectionAssert.AreEquivalent(new[] { near, far }, (await ViewAsync(w, Bob)).Places!.Select(p => p.Id).ToList());
    }

    [TestMethod]
    public async Task ViewAsPlayer_PlaceGone_NoLongerSent()
    {
        var w = await SetupAsync();
        var fire = await PlaceAsync(w, 5.5, 5.5);
        Assert.AreEqual(1, (await ViewAsync(w, Alice)).Places!.Count);

        await ChangeDocumentAsync(w, d => d.Regions.RemoveAll(r => r.Id == fire));

        Assert.AreEqual(0, (await ViewAsync(w, Alice)).Places!.Count);
    }

    [TestMethod]
    public async Task Player_DarknessPlace_SentAsDarkness()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, 5.5, 5.5, darkness: true, name: "Alia's Darkness");

        var view = await ViewAsync(w, Alice);

        Assert.IsTrue(view.Places!.Single().Darkness, "no one sees into it, but its edge is in sight; the canvas draws only its outline");
    }

    [TestMethod]
    public async Task Player_DarknessPlaceOutOfSight_NotSent()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, 15, 5, darkness: true, name: "Alia's Darkness");

        Assert.AreEqual(0, (await ViewAsync(w, Alice)).Places!.Count);
    }

    [TestMethod]
    public async Task Player_StandingInADarknessPlace_Sent()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, 2.5, 5.5, darkness: true, name: "Guard's Darkness"); // over Alia, 1 square around her

        Assert.AreEqual("Guard's Darkness", (await ViewAsync(w, Alice)).Places!.Single().Label, "she sees nothing of it, but knows she is in it");
    }

    [TestMethod]
    public async Task Player_DarknessLineSeenFromItsLongSide_Sent()
    {
        var w = await SetupAsync();
        // A thin darkness line from (5, 2) to (5, 9), two thirds of a square wide, across Alia's view
        await ChangeDocumentAsync(w, d =>
        {
            var region = MapRegionChanges.Add(d, MapRegionShape.Polygon, [4.7, 2, 5.3, 2, 5.3, 9, 4.7, 9], 0);
            region.Name = "Alia's Dark Wall";
            region.Darkness = true;
            region.Power = new MapRegionPowerDto { CasterId = w.AlicePc, CasterName = "Alia", PowerName = "Dark Wall" };
        });

        Assert.AreEqual("Alia's Dark Wall", (await ViewAsync(w, Alice)).Places!.Single().Label);
    }

    [TestMethod]
    public async Task EditPlace_GmDeletesIt_EveryViewReloads()
    {
        var w = await SetupAsync();
        var fire = await PlaceAsync(w, 5.5, 5.5);
        var updates = new System.Collections.Generic.List<GameMechanics.Messaging.MapUpdateMessage>();
        using var subscription = Services!.GetRequiredService<GameMechanics.Messaging.IMapUpdateService>().Subscribe(w.TableId, updates.Add);

        await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, fire);

        Assert.IsTrue(updates.Any(u => u.Kind == GameMechanics.Messaging.MapUpdateKind.VisionChanged), "players are drawn places, not regions");
    }

    [TestMethod]
    public async Task Player_InvisiblePlaceInSight_NotSent()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, 5.5, 5.5, visible: false, name: "Alia's Silence");

        Assert.AreEqual(0, (await ViewAsync(w, Alice)).Places!.Count, "Rocky 2026-12-16: a silence isn't seen");
        Assert.AreEqual(1, (await ViewAsync(w)).Places!.Count, "the GM sees it");
    }

    [TestMethod]
    public async Task ViewAsPlayer_WholeMapShown_InvisiblePlaceNotSent()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, 5.5, 5.5, visible: false, name: "Alia's Silence");
        await Portal<PlayersSeeAllSetter>().ExecuteAsync(w.TableId, true);

        Assert.AreEqual(0, (await ViewAsync(w, Bob)).Places!.Count);
    }

    [TestMethod]
    public async Task Player_StandingInAnInvisiblePlace_NotSent()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, 2.5, 5.5, visible: false, name: "Guard's Silence");

        Assert.AreEqual(0, (await ViewAsync(w, Alice)).Places!.Count, "what it does to her is in the log, not on the map");
    }

    [TestMethod]
    public async Task Player_InvisiblePlaceMadeDarkness_Sent()
    {
        var w = await SetupAsync();
        // The GM ticked Darkness on a silence's region afterwards: darkness is always seen
        await PlaceAsync(w, 5.5, 5.5, visible: false, darkness: true, name: "Alia's Silence");

        Assert.AreEqual(1, (await ViewAsync(w, Alice)).Places!.Count);
    }
}