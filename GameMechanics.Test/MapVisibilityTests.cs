using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Effects;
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
/// Sight with no fixed cap and a scene's visibility (Rocky 2026-12-07, design/BATTLE_MAP.md "Visibility"):
/// sight reaches as far as the map; through fog, rain or a blizzard Bright things are seen out to the
/// visibility V, Dim ones to 0.6 V (Koschmieder), senses by the light they give, warmth to V; a light
/// source itself to V, at any distance in clear air (Allard); sensing within 1.5 m unchanged.
/// </summary>
[TestClass]
public class MapVisibilityTests : TestBase
{
    private const int Gm = 50, Alice = 101;
    private const long Start = 1_000_000;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private sealed record World(Guid TableId, int SceneId, int AlicePc, int Guard, Guid AliceToken, Guid GuardToken);

    private ISceneDal SceneDal => Services!.GetRequiredService<ISceneDal>();
    private ITableDal TableDal => Services!.GetRequiredService<ITableDal>();
    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();

    private void SignInAsGm() => SignIn(Gm, Roles.GameMaster);

    /// <summary>
    /// The GM's table with Alice's character and a guard NPC (shown to players), the GM's 20 × 10 map (1.5 m
    /// squares) up with ambient light <paramref name="ambient"/>, Alia at (2.5, 5.5) and the guard at
    /// (<paramref name="guardX"/>, 5.5). Signed in as the GM.
    /// </summary>
    private async Task<World> SetupAsync(double ambient, double guardX = 5.5)
    {
        InitServices(seedData: false);
        var portal = Portal<CharacterEdit>();
        async Task<int> NewCharacterAsync(int playerId, string name, bool npc = false)
        {
            var c = portal.Create(playerId);
            c.Name = name;
            c.IsNpc = npc;
            c.VisibleToPlayers = true;
            c.CurrentGameTimeSeconds = Start;
            return (await c.SaveAsync()).Id;
        }
        var alice = await NewCharacterAsync(Alice, "Alia");
        var guard = await NewCharacterAsync(Gm, "Guard", npc: true);
        var table = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, StartTimeSeconds = Start
        });
        foreach (var (id, playerId) in new[] { (alice, Alice), (guard, Gm) })
            await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = id, PlayerId = playerId, JoinedAt = DateTime.UtcNow });

        SignInAsGm();
        var map = await Portal<MapEdit>().CreateAsync();
        map.Name = "Moor";
        map.WidthSquares = 20;
        map.HeightSquares = 10;
        map = await map.SaveAsync();
        var sceneId = (await Portal<SceneActivator>().ExecuteAsync(table.Id, SceneActivation.FromMap, map.Id)).SceneId!.Value;
        var scene = await SceneDal.GetSceneAsync(sceneId);
        scene.Document.AmbientLight = ambient;
        scene.Document.Grid.MetersPerSquare = 1.5;
        await SceneDal.SaveSceneDocumentAsync(scene);
        await Portal<TokenPlacer>().ExecuteAsync(table.Id, alice, 2.5, 5.5);
        await Portal<TokenPlacer>().ExecuteAsync(table.Id, guard, guardX, 5.5);
        var tokens = await SceneDal.GetTokensAsync(sceneId);
        return new World(table.Id, sceneId, alice, guard,
            tokens.Single(t => t.CharacterId == alice).Id, tokens.Single(t => t.CharacterId == guard).Id);
    }

    private async Task<SceneView> ViewAsync(World w, int? player = null)
    {
        if (player is { } id)
            SignIn(id, Roles.Player);
        var view = await Portal<SceneView>().FetchAsync(w.TableId);
        SignInAsGm();
        return view;
    }

    private static string[] Names(SceneView view) => view.Tokens!.Select(t => t.Name!).Order().ToArray();

    private Task VisibilityAsync(World w, double meters) => Portal<SceneVisibilitySetter>().ExecuteAsync(w.TableId, meters);

    /// <summary>A light on a character from the GM's effect form (an hour).</summary>
    private Task LightAsync(World w, int characterId, EffectLightDto light) =>
        Portal<EffectSetter>().ExecuteAsync(w.TableId, characterId, (Guid?)null, EffectType.SpellEffect, "Lamp", "",
            new EffectState { Light = light }.Serialize(), (long?)3600, true);

    // A dim-only light: 3 m of dim light, no bright
    private static EffectLightDto DimLamp => new() { BrightMeters = 0, DimMeters = 3 };

    // ----- Geometry (pure) -----

    [TestMethod]
    [DataRow(null, 301.9)]
    [DataRow(40.0, 40.0)]
    [DataRow(0.5, 1.5)]
    public void SightRangeMeters_MapOrVisibility_TheLesser(double? visibility, double expected)
    {
        var doc = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 200, HeightSquares = 10, MetersPerSquare = 1.5 } };

        Assert.AreEqual(expected, MapVision.SightRangeMeters(doc, visibility), 0.1, "the map's diagonal and a square, or the visibility (never under 1.5 m)");
    }

    [TestMethod]
    public void See_ClearAir_LitTargetFarBeyondAHundredMetersIsSeen()
    {
        var lit = new MapLightField(1, [], []);

        var sighting = MapVision.See(new MapPoint(0, 0), new MapFootprint(new MapPoint(250, 0), 1), [], lit, MapSenses.None, MapTargetTraits.Plain);

        Assert.AreEqual(MapSighting.Seen, sighting, "no fixed sight cap");
    }

    [TestMethod]
    [DataRow(1.0, 45.0, MapSighting.Seen)]
    [DataRow(1.0, 55.0, MapSighting.Unseen)]
    [DataRow(0.5, 25.0, MapSighting.Seen)]
    [DataRow(0.5, 35.0, MapSighting.Unseen)]
    public void See_FiftyMetersVisibility_BrightToItDimToSixTenths(double ambient, double meters, MapSighting expected)
    {
        var light = new MapLightField(ambient, [], []) { VisibilityMeters = 50 };

        Assert.AreEqual(expected, MapVision.See(new MapPoint(0, 0), new MapFootprint(new MapPoint(meters, 0), 0.2), [], light,
            MapSenses.None, MapTargetTraits.Plain));
    }

    [TestMethod]
    [DataRow(0.0, 25.0, "darkvision", MapSighting.Seen)]
    [DataRow(0.0, 35.0, "darkvision", MapSighting.Unseen)]
    [DataRow(0.5, 45.0, "lowlight", MapSighting.Seen)]
    [DataRow(0.5, 45.0, "none", MapSighting.Unseen)]
    [DataRow(0.0, 45.0, "thermal", MapSighting.Seen)]
    [DataRow(0.0, 55.0, "thermal", MapSighting.Unseen)]
    public void See_FiftyMetersVisibilityWithSenses_EachByTheLightItGives(double ambient, double meters, string sense, MapSighting expected)
    {
        var light = new MapLightField(ambient, [], []) { VisibilityMeters = 50 };
        var senses = MapSenses.Of([sense switch
        {
            "darkvision" => new EffectVisionDto { DarkvisionMeters = 100 },
            "lowlight" => new EffectVisionDto { LowLight = true },
            "thermal" => new EffectVisionDto { Thermal = true },
            _ => new EffectVisionDto()
        }]);

        Assert.AreEqual(expected, MapVision.See(new MapPoint(0, 0), new MapFootprint(new MapPoint(meters, 0), 0.2), [], light,
            senses, new MapTargetTraits(false, Warm: true)));
    }

    [TestMethod]
    public void See_OneMeterVisibility_StillSensedWithinOnePointFiveMeters()
    {
        var light = new MapLightField(1, [], []) { VisibilityMeters = 1 };

        var sighting = MapVision.See(new MapPoint(0, 0), new MapFootprint(new MapPoint(1.3, 0), 0.2), [], light, MapSenses.None, MapTargetTraits.Plain);

        Assert.AreEqual(MapSighting.Sensed, sighting, "1.3 m away in thick smoke: not seen, but sensed");
    }

    [TestMethod]
    public void FillVisible_DimAmbientThroughTenMeters_CellsToSixMetersOnlyUnlessLowLight()
    {
        var shape = FogMask.For(20, 20);
        var light = new MapLightField(0.5, [], []) { VisibilityMeters = 10 };
        var bright = light.BrightCells(shape, 1);
        var eye = new MapPoint(0.25, 10.25);
        var sight = MapVision.SightPolygon(eye, [], 10);
        var plain = shape.Empty();
        var lowLight = shape.Empty();

        MapVision.FillVisible(plain, null, eye, sight, 1, null, MapSenses.None, null, null, null, bright, 10);
        MapVision.FillVisible(lowLight, null, eye, sight, 1, null, MapSenses.Of([new EffectVisionDto { LowLight = true }]), null, null, null, bright, 10);

        Assert.IsTrue(plain.AtSquares(5.25, 10.25), "5 m: within 0.6 of 10 m");
        Assert.IsFalse(plain.AtSquares(7.25, 10.25), "7 m: dim light isn't seen that far through it");
        Assert.IsTrue(lowLight.AtSquares(7.25, 10.25), "low-light vision: dim counts as bright, to 10 m");
        Assert.IsFalse(lowLight.AtSquares(11.25, 10.25));
    }

    [TestMethod]
    [DataRow(null, 80.0, true)]
    [DataRow(20.0, 18.0, true)]
    [DataRow(20.0, 22.0, false)]
    public void SeesSource_ClearOrFoggy_LightItselfSeenToTheVisibility(double? visibility, double meters, bool expected)
    {
        var lamp = new MapLight(new MapPoint(meters, 0), 0, 3);
        var light = new MapLightField(0, [lamp], []) { VisibilityMeters = visibility };
        var eye = new MapPoint(0, 0);

        Assert.AreEqual(expected, light.SeesSource(eye, new MapPolygon(MapVision.SightPolygon(eye, [], 200)), lamp));
    }

    // ----- The GM's setting -----

    [TestMethod]
    public async Task SceneVisibilitySetter_GmSetsAndClears_StoredBoundedAndPublished()
    {
        var w = await SetupAsync(1);
        var received = new List<MapUpdateMessage>();
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(w.TableId, received.Add))
            await VisibilityAsync(w, 40);

        Assert.AreEqual(40, (await SceneDal.GetSceneAsync(w.SceneId)).VisibilityMeters);
        Assert.IsTrue(received.Any(u => u.Kind == MapUpdateKind.VisionChanged));
        Assert.AreEqual(40, (await ViewAsync(w, Alice)).VisibilityMeters, "players are told");

        await VisibilityAsync(w, 0.2);
        Assert.AreEqual(MapVision.MinVisibilityMeters, (await SceneDal.GetSceneAsync(w.SceneId)).VisibilityMeters);
        await VisibilityAsync(w, 0);
        Assert.IsNull((await SceneDal.GetSceneAsync(w.SceneId)).VisibilityMeters, "0 is clear");

        SignIn(Alice, Roles.Player);
        await Assert.ThrowsAsync<Csla.Security.SecurityException>(() => VisibilityAsync(w, 10));
    }

    // ----- On a scene -----

    [TestMethod]
    public async Task SceneView_ThreeMetersOfFog_GuardBeyondItIsNotSent()
    {
        var w = await SetupAsync(1);
        Assert.IsTrue(Names(await ViewAsync(w, Alice)).Contains("Guard"), "clear: 4.5 m away in daylight");

        await VisibilityAsync(w, 3);

        var view = await ViewAsync(w, Alice);
        Assert.IsFalse(Names(view).Contains("Guard"), "4.5 m away in 3 m of fog");
        Assert.IsTrue(view.Fog!.AllLit, "daylight: the eye's polygon is what it sees");
        var eye = view.Fog.Eyes.Single();
        var farthest = Enumerable.Range(0, eye.Polygon.Length / 2).Max(i => Math.Sqrt(Math.Pow(eye.Polygon[2 * i] - eye.X, 2) + Math.Pow(eye.Polygon[2 * i + 1] - eye.Y, 2)));
        Assert.AreEqual(2.0, farthest, 0.01, "out to 3 m (2 squares) and no farther");
    }

    [TestMethod]
    public async Task SceneView_DarkWideMapClearAir_GuardByHisLampFarAwayIsSeen()
    {
        var w = await SetupAsync(0, guardX: 19.5);
        await LightAsync(w, w.Guard, new EffectLightDto { BrightMeters = 3, DimMeters = 6 });

        var view = await ViewAsync(w, Alice);

        Assert.IsTrue(Names(view).Contains("Guard"), "25.5 m away by his lamp: nothing caps sight");
        Assert.IsTrue(view.Fog!.IsLitNow(19.25, 5.25));
        Assert.AreEqual(0, view.Beacons!.Count, "what it lights is seen: no beacon needed");
    }

    [TestMethod]
    public async Task SceneView_FoggyNight_DistantLampSentAsABeaconOnly()
    {
        var w = await SetupAsync(0, guardX: 14.5);
        await LightAsync(w, w.Guard, DimLamp);
        await VisibilityAsync(w, 20);

        var view = await ViewAsync(w, Alice);

        var beacon = view.Beacons!.Single();
        Assert.AreEqual((14.5, 5.5), (beacon.X, beacon.Y), "the lamp 18 m off is seen through 20 m of fog");
        Assert.IsFalse(Names(view).Contains("Guard"), "not the guard carrying it");
        Assert.IsFalse(view.Fog!.IsLitNow(14.25, 5.25), "nor what it lights (dim: 12 m at most)");

        await VisibilityAsync(w, 10);
        Assert.AreEqual(0, (await ViewAsync(w, Alice)).Beacons!.Count, "beyond 10 m of fog the lamp is lost too");

        await VisibilityAsync(w, 0);
        var clear = await ViewAsync(w, Alice);
        Assert.IsTrue(Names(clear).Contains("Guard"), "clear: he's seen by his lamp");
        Assert.AreEqual(0, clear.Beacons!.Count);
    }

    // ----- Review round 2 -----

    /// <summary>A magical darkness band across the map from x = 3.5 to 4.5 squares (as the GM).</summary>
    private async Task DarknessBandAsync(World w)
    {
        var id = (await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionShape.Rectangle, new[] { 3.5, 0, 4.5, 10 }, 0.0)).RegionId;
        var region = (await SceneDal.GetSceneAsync(w.SceneId)).Document.Regions.Single(r => r.Id == id);
        region.Darkness = true;
        await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionJson.Serialize(region));
    }

    private Task SenseAsync(World w, int characterId, EffectVisionDto vision) =>
        Portal<EffectSetter>().ExecuteAsync(w.TableId, characterId, (Guid?)null, EffectType.SpellEffect, "Devil's sight", "",
            new EffectState { Vision = vision }.Serialize(), (long?)3600, true);

    [TestMethod]
    [DataRow(14.5, 0, 0)]
    [DataRow(7.5, 1, 0)]
    public async Task SceneView_PiercingDarkvisionPastADarknessBand_LampsOnlyWithinItsReach(double guardX, int glows, int beacons)
    {
        var w = await SetupAsync(0, guardX);
        await DarknessBandAsync(w);
        await LightAsync(w, w.Guard, DimLamp);
        await SenseAsync(w, w.AlicePc, new EffectVisionDto { DarkvisionMeters = 9, PiercesDarkness = true });

        var view = await ViewAsync(w, Alice);

        Assert.AreEqual(glows, view.Lights!.Count, "a lamp behind the darkness only within her darkvision's 9 m");
        Assert.AreEqual(beacons, view.Beacons!.Count, "18 m off behind the darkness: not seen at any distance through it");
    }

    [TestMethod]
    public async Task GetSurroundingsAsync_PiercingDarkvisionPastADarknessBand_FarLampNotListed()
    {
        var w = await SetupAsync(0, guardX: 14.5);
        await DarknessBandAsync(w);
        await LightAsync(w, w.AlicePc, DimLamp);
        await SenseAsync(w, w.Guard, new EffectVisionDto { DarkvisionMeters = 9, PiercesDarkness = true });

        var s = await Services!.GetRequiredService<NpcMapQueries>().GetSurroundingsAsync(w.TableId, w.Guard, "Guard");

        Assert.AreEqual(0, s.Lights.Count, "her lamp is 18 m off behind the darkness, past his 9 m");
    }

    [TestMethod]
    public async Task GetSurroundingsAsync_HisOwnLampAndASeenCarriers_NotListed()
    {
        var w = await SetupAsync(0, guardX: 14.5);
        await LightAsync(w, w.AlicePc, DimLamp);
        await LightAsync(w, w.Guard, DimLamp);
        await VisibilityAsync(w, 20);
        var queries = Services!.GetRequiredService<NpcMapQueries>();

        var foggy = await queries.GetSurroundingsAsync(w.TableId, w.Guard, "Guard");
        Assert.AreEqual((2.5, 5.5), (foggy.Lights.Single().X, foggy.Lights.Single().Y), "her lamp in the fog; not his own");

        await VisibilityAsync(w, 0);
        var clear = await queries.GetSurroundingsAsync(w.TableId, w.Guard, "Guard");
        Assert.AreEqual("Alia", clear.Sees.Single().Name);
        Assert.AreEqual(0, clear.Lights.Count, "he sees her: her lamp isn't listed apart");
    }

    [TestMethod]
    [DataRow(EquipmentSlot.Face, true)]
    [DataRow(EquipmentSlot.None, false)]
    public void IsEquippable_MiscellaneousGogglesWithDarkvision_EquippableInItsSlot(EquipmentSlot slot, bool expected)
    {
        var template = new ItemTemplate
        {
            ItemType = ItemType.Miscellaneous, EquipmentSlot = slot,
            Effects = [new ItemEffectDefinition
            {
                Name = "Darkvision", EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.WhileEquipped, IsActive = true,
                BehaviorState = new GameMechanics.Effects.Behaviors.ItemEffectState { Vision = new EffectVisionDto { DarkvisionMeters = 18 } }.Serialize()
            }]
        };

        Assert.AreEqual(expected, GameMechanics.Items.EquipmentRules.IsEquippable(template));
    }

    [TestMethod]
    public async Task GetSurroundingsAsync_FoggyNight_NpcSeesHerLampNotHer()
    {
        var w = await SetupAsync(0, guardX: 14.5);
        await LightAsync(w, w.AlicePc, DimLamp);
        await VisibilityAsync(w, 20);

        var s = await Services!.GetRequiredService<NpcMapQueries>().GetSurroundingsAsync(w.TableId, w.Guard, "Guard");

        Assert.AreEqual(0, s.Sees.Count, "she is beyond the dim limit");
        var lamp = s.Lights.Single();
        Assert.AreEqual((2.5, 5.5, 18.0), (lamp.X, lamp.Y, lamp.Meters));
        Assert.AreEqual("W", lamp.Compass);
    }
}
