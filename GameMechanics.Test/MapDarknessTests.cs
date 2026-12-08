using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Effects;
using GameMechanics.Effects.Behaviors;
using GameMechanics.GamePlay;
using GameMechanics.Items;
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
/// Battle map stage 15 (design/BATTLE_MAP.md "Darkness, invisibility and senses"): magical darkness from
/// regions and effects (Dark inside, lights inside swallowed, its edge stopping sight; a viewer inside
/// sees only 1.5 m), invisibility (never seen unless the viewer sees invisible; its light still glows),
/// senses (low-light vision, darkvision, thermal sight with the cold flag, seeing invisible), what is only
/// sensed, NPC sight, and the vision state relighting when they change.
/// </summary>
[TestClass]
public class MapDarknessTests : TestBase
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
    /// The GM's table with Alice's character and a guard NPC (shown to players), the GM's 20 × 10 map
    /// (1.5 m squares) up at it with ambient light <paramref name="ambient"/>, Alia at (2.5, 5.5) and the
    /// guard 3 squares (4.5 m) east of her at (5.5, 5.5). Signed in as the GM.
    /// </summary>
    private async Task<World> SetupAsync(double ambient)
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
            var id = (await c.SaveAsync()).Id;
            var characterDal = Services!.GetRequiredService<ICharacterDal>();
            var dto = await characterDal.GetCharacterAsync(id);
            dto.ActionPointMax = 10;
            dto.ActionPointAvailable = 6;
            dto.FatValue = 10;
            dto.VitValue = 10;
            await characterDal.SaveCharacterAsync(dto);
            return id;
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
        map.Name = "Keep";
        map.WidthSquares = 20;
        map.HeightSquares = 10;
        map = await map.SaveAsync();
        var sceneId = (await Portal<SceneActivator>().ExecuteAsync(table.Id, SceneActivation.FromMap, map.Id)).SceneId!.Value;
        var scene = await SceneDal.GetSceneAsync(sceneId);
        scene.Document.AmbientLight = ambient;
        scene.Document.Grid.MetersPerSquare = 1.5;
        await SceneDal.SaveSceneDocumentAsync(scene);
        await Portal<TokenPlacer>().ExecuteAsync(table.Id, alice, 2.5, 5.5);
        await Portal<TokenPlacer>().ExecuteAsync(table.Id, guard, 5.5, 5.5);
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

    private async Task<List<MapUpdateMessage>> CollectUpdatesAsync(Guid tableId, Func<Task> action)
    {
        var received = new List<MapUpdateMessage>();
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(tableId, received.Add))
            await action();
        return received;
    }

    /// <summary>An effect from the GM's effect form (an hour) with these sight settings (and a light).</summary>
    private Task EffectAsync(World w, int characterId, EffectVisionDto? vision, string name, EffectLightDto? light = null) =>
        Portal<EffectSetter>().ExecuteAsync(w.TableId, characterId, (Guid?)null, EffectType.SpellEffect, name, "",
            new EffectState { Vision = vision, Light = light }.Serialize(), (long?)3600, true);

    /// <summary>A magical darkness region, a rectangle between the corners (squares), drawn by the GM.</summary>
    private async Task<Guid> DarknessRegionAsync(World w, double x0, double y0, double x1, double y1, bool darkness = true)
    {
        var id = (await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionShape.Rectangle, new[] { x0, y0, x1, y1 }, 0.0)).RegionId;
        var region = (await SceneDal.GetSceneAsync(w.SceneId)).Document.Regions.Single(r => r.Id == id);
        region.Darkness = darkness;
        await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionJson.Serialize(region));
        return id;
    }

    private async Task<SceneVision> VisionAsync(World w)
    {
        using var scope = Services!.CreateScope();
        var visibility = scope.ServiceProvider.GetRequiredService<SceneVisibility>();
        return await visibility.GetAsync(await SceneDal.GetSceneAsync(w.SceneId), await SceneDal.GetTokensAsync(w.SceneId), Start);
    }

    private async Task<SceneNpcSight> GuardSightAsync(World w)
    {
        using var scope = Services!.CreateScope();
        var visibility = scope.ServiceProvider.GetRequiredService<SceneVisibility>();
        return (await visibility.GetNpcSightAsync(await SceneDal.GetSceneAsync(w.SceneId), await SceneDal.GetTokensAsync(w.SceneId), Start, w.Guard))!;
    }

    private static EffectLightDto Torchlight => new() { BrightMeters = 3, DimMeters = 6, Color = "#FFB45A", Flicker = true };

    // ----- Geometry: darkness zones (pure) -----

    // A lit 30 m square with a darkness band from x = 10 to 14 m, full height
    private static (MapLightField Light, List<MapWall> Walls) LitWithBand(IEnumerable<MapLight>? lights = null, double ambient = 1)
    {
        var zones = new List<MapPolygon> { MapShapes.Rectangle(10, 0, 4, 30) };
        var walls = MapDarkness.EdgeWalls(zones).ToList();
        return (new MapLightField(ambient, lights ?? [], walls, zones), walls);
    }

    [TestMethod]
    public void See_DarknessBetweenViewerAndALitTarget_BlocksSightThroughIt()
    {
        var (light, walls) = LitWithBand();
        var target = new MapFootprint(new MapPoint(20, 15), 1);

        var through = MapVision.See(new MapPoint(5, 15), target, walls, light, MapSenses.None, MapTargetTraits.Plain);
        var besideIt = MapVision.See(new MapPoint(20, 5), target, walls, light, MapSenses.None, MapTargetTraits.Plain);

        Assert.AreEqual(MapSighting.Unseen, through, "its edge stops sight as a wall does");
        Assert.AreEqual(MapSighting.Seen, besideIt, "on the same side, the light shows it");
    }

    [TestMethod]
    public void LevelAt_InsideDarkness_DarkWhateverLightsReachIt()
    {
        var lamp = new MapLight(new MapPoint(8, 15), 10, 20) { BlockedByWalls = false };
        var (light, _) = LitWithBand([lamp]);

        Assert.AreEqual(LightLevel.Dark, light.LevelAt(new MapPoint(12, 15)), "bright ambient light and a lamp that ignores walls: still Dark");
        Assert.AreEqual(LightLevel.Bright, light.LevelAt(new MapPoint(8, 15)));
        Assert.IsFalse(light.AllLit, "a scene with darkness isn't all lit");
        Assert.IsTrue(light.InDarkness(new MapPoint(10, 3)), "the edge counts as inside");
    }

    [TestMethod]
    public void MapLightField_LightInsideDarkness_IsSwallowed()
    {
        var inside = new MapLight(new MapPoint(12, 15), 5, 10);
        var outside = new MapLight(new MapPoint(20, 15), 2, 3);
        var (light, _) = LitWithBand([inside, outside], ambient: 0);

        Assert.AreEqual(1, light.Lights.Count(), "the light inside lights nothing and isn't drawn");
        Assert.AreEqual(LightLevel.Dark, light.LevelAt(new MapPoint(8, 15)), "its reach out of the darkness is gone too");
        Assert.AreEqual(LightLevel.Bright, light.LevelAt(new MapPoint(21, 15)));
    }

    [TestMethod]
    public void MapLightField_LightOutsideDarkness_StopsAtItsEdge()
    {
        var lamp = new MapLight(new MapPoint(8, 15), 3, 10);
        var (light, _) = LitWithBand([lamp], ambient: 0);

        Assert.AreEqual(LightLevel.Bright, light.LevelAt(new MapPoint(9.5, 15)));
        Assert.AreEqual(LightLevel.Dark, light.LevelAt(new MapPoint(15, 15)), "beyond the band, the edge stopped the light");
    }

    [TestMethod]
    public void FillVisible_ViewerInsideDarkness_SeesOnlyWithinOnePointFiveMeters()
    {
        var zones = new List<MapPolygon> { MapShapes.Rectangle(0, 0, 15, 15) };
        var walls = MapDarkness.EdgeWalls(zones).ToList();
        var light = new MapLightField(1, [], walls, zones);
        var shape = FogMask.For(20, 10);
        var dark = MapDarkness.Cells(zones, shape, 1.5);
        var lit = light.LitCells(shape, 1.5, dark);
        var eye = new MapPoint(3.75, 8.25);
        var visible = shape.Empty();

        MapVision.FillVisible(visible, null, eye, MapVision.SightPolygon(eye, walls, 60), 1.5, lit, MapSenses.None, dark, null);

        Assert.IsTrue(visible.AtSquares(2.75, 5.25), "1 m away");
        Assert.IsFalse(visible.AtSquares(4.25, 5.25), "2.25 m away: nothing");
        Assert.IsFalse(visible.AtSquares(14.25, 5.25), "the lit room outside: not seen from inside");
        Assert.IsTrue(visible.Count <= 16, "a small circle");
    }

    [TestMethod]
    public void See_ViewerInsideDarkness_SensesOnlyWithinOnePointFiveMeters()
    {
        var (light, walls) = LitWithBand();

        var near = MapVision.See(new MapPoint(11, 15), new MapFootprint(new MapPoint(12.5, 15), 1), walls, light, MapSenses.None, MapTargetTraits.Plain);
        var far = MapVision.See(new MapPoint(11, 15), new MapFootprint(new MapPoint(13.5, 22), 1), walls, light, MapSenses.None, MapTargetTraits.Plain);
        var outside = MapVision.See(new MapPoint(11, 15), new MapFootprint(new MapPoint(20, 15), 1), walls, light, MapSenses.None, MapTargetTraits.Plain);

        Assert.AreEqual(MapSighting.Sensed, near, "within 1.5 m: sensed, unseen for the rules");
        Assert.AreEqual(MapSighting.Unseen, far);
        Assert.AreEqual(MapSighting.Unseen, outside, "a lit target outside isn't seen from inside");
    }

    // ----- Geometry: senses (pure) -----

    private static readonly MapLightField DarkField = new(0, [], []);

    [TestMethod]
    [DataRow(3.0, 6.0, MapSighting.Seen)]
    [DataRow(9.0, 6.0, MapSighting.Unseen)]
    [DataRow(9.0, 0.0, MapSighting.Unseen)]
    [DataRow(1.0, 0.0, MapSighting.Sensed)]
    [DataRow(1.0, 6.0, MapSighting.Seen)]
    public void See_DarkvisionInTheDark_SeesWithinItsRange(double meters, double darkvision, MapSighting expected)
    {
        var senses = MapSenses.Of([new EffectVisionDto { DarkvisionMeters = darkvision }]);
        // Footprint 0.2 m across, its middle `meters` + 0.1 away: its near point `meters` away
        var target = new MapFootprint(new MapPoint(10 + meters + 0.1, 10), 0.2);

        Assert.AreEqual(expected, MapVision.See(new MapPoint(10, 10), target, [], DarkField, senses, MapTargetTraits.Plain));
    }

    [TestMethod]
    public void See_ThermalSight_SeesWarmCharactersNotColdOnesOrThings()
    {
        var senses = MapSenses.Of([new EffectVisionDto { Thermal = true }]);
        var target = new MapFootprint(new MapPoint(40, 10), 1);

        Assert.AreEqual(MapSighting.Seen, MapVision.See(new MapPoint(10, 10), target, [], DarkField, senses, new MapTargetTraits(false, Warm: true)));
        Assert.AreEqual(MapSighting.Unseen, MapVision.See(new MapPoint(10, 10), target, [], DarkField, senses, new MapTargetTraits(false, Warm: false)),
            "an undead or a robot (cold), or an object");
        Assert.AreEqual(MapSighting.Unseen, MapVision.See(new MapPoint(10, 10), target, [], DarkField, MapSenses.None, new MapTargetTraits(false, true)),
            "without thermal sight it's dark");
    }

    [TestMethod]
    public void See_InvisibleTarget_UnseenUnlessTheViewerSeesInvisible()
    {
        var lit = new MapLightField(1, [], []);
        var target = new MapFootprint(new MapPoint(11, 10), 1);
        var invisible = new MapTargetTraits(Invisible: true, Warm: true);

        Assert.AreEqual(MapSighting.Unseen, MapVision.See(new MapPoint(10, 10), target, [], lit, MapSenses.None, invisible), "even in bright light, even adjacent");
        Assert.AreEqual(MapSighting.Seen, MapVision.See(new MapPoint(10, 10), target, [], lit, MapSenses.Of([new EffectVisionDto { SeeInvisible = true }]), invisible));
        Assert.AreEqual(MapSighting.Unseen, MapVision.See(new MapPoint(10, 10), target, [], lit, MapSenses.Of([new EffectVisionDto { Thermal = true }]), invisible),
            "thermal sight doesn't see invisible");
    }

    [TestMethod]
    public void See_InvisibleCreatureBetween_BlocksNothing()
    {
        var lit = new MapLightField(1, [], []);
        // Sight never looks at tokens as obstacles: the one behind is seen whatever stands between
        var behind = new MapFootprint(new MapPoint(14, 10), 1);

        Assert.AreEqual(MapSighting.Seen, MapVision.See(new MapPoint(10, 10), behind, [], lit, MapSenses.None, MapTargetTraits.Plain));
    }

    [TestMethod]
    public void See_SensesIntoMagicalDarkness_OnlyWhenTheEffectSaysSo()
    {
        var (light, walls) = LitWithBand(ambient: 0);
        var inside = new MapFootprint(new MapPoint(12, 15), 1);
        var beyond = new MapFootprint(new MapPoint(16, 15), 1);
        var eye = new MapPoint(7, 15);
        var plain = MapSenses.Of([new EffectVisionDto { DarkvisionMeters = 18, Thermal = true }]);
        var piercing = MapSenses.Of([new EffectVisionDto { DarkvisionMeters = 18, PiercesDarkness = true }]);
        var piercingThermal = MapSenses.Of([new EffectVisionDto { Thermal = true, PiercesDarkness = true }]);
        var warm = new MapTargetTraits(false, true);

        Assert.AreEqual(MapSighting.Unseen, MapVision.See(eye, inside, walls, light, plain, warm), "darkvision and thermal sight don't see into it");
        Assert.AreEqual(MapSighting.Seen, MapVision.See(eye, inside, walls, light, piercing, warm), "darkvision that pierces it does");
        Assert.AreEqual(MapSighting.Seen, MapVision.See(eye, beyond, walls, light, piercing, warm), "and through it, within its range");
        Assert.AreEqual(MapSighting.Seen, MapVision.See(eye, beyond, walls, light, piercingThermal, warm), "piercing thermal sight sees a warm creature beyond");
        Assert.AreEqual(MapSighting.Unseen, MapVision.See(eye, beyond, walls, light, piercingThermal, MapTargetTraits.Plain), "not a thing");
    }

    [TestMethod]
    [DataRow(LightLevel.Dim, 5.0, false, 0.0, true, LightLevel.Bright)]
    [DataRow(LightLevel.Dim, 5.0, false, 0.0, false, LightLevel.Dim)]
    [DataRow(LightLevel.Dark, 5.0, false, 6.0, false, LightLevel.Dim)]
    [DataRow(LightLevel.Dark, 5.0, false, 6.0, true, LightLevel.Dim)]
    [DataRow(LightLevel.Dark, 8.0, false, 6.0, true, LightLevel.Dark)]
    [DataRow(LightLevel.Dark, 5.0, true, 6.0, true, LightLevel.Dark)]
    [DataRow(LightLevel.Bright, 50.0, false, 0.0, true, LightLevel.Bright)]
    public void Perceived_LowLightAndDarkvision_ChangeTheLightItSeesIn(LightLevel level, double meters, bool magical, double darkvision,
        bool lowLight, LightLevel expected)
    {
        var senses = MapSenses.Of([new EffectVisionDto { LowLight = lowLight, DarkvisionMeters = darkvision }]);

        Assert.AreEqual(expected, senses.Perceived(level, meters, magical));
    }

    [TestMethod]
    public void FillVisible_Darkvision_CellsWithinItsRangeButNotInMagicalDarkness()
    {
        var zones = new List<MapPolygon> { MapShapes.Rectangle(9, 0, 3, 15) };
        var walls = MapDarkness.EdgeWalls(zones).ToList();
        var light = new MapLightField(0, [], walls, zones);
        var shape = FogMask.For(20, 10);
        var dark = MapDarkness.Cells(zones, shape, 1.5);
        var lit = light.LitCells(shape, 1.5, dark);
        var eye = new MapPoint(3.75, 8.25);
        var senses = MapSenses.Of([new EffectVisionDto { DarkvisionMeters = 9 }]);
        var visible = shape.Empty();
        var seesLit = shape.Empty();

        MapVision.FillVisible(visible, seesLit, eye, MapVision.SightPolygon(eye, walls, 60), 1.5, lit, senses, dark, null);

        Assert.IsTrue(seesLit.AtSquares(5.25, 5.25), "4.5 m away in the dark: seen by darkvision");
        Assert.IsFalse(visible.AtSquares(6.25, 5.25), "inside the darkness: not");
        Assert.IsFalse(visible.AtSquares(9.25, 5.25), "beyond it: not");
    }

    [TestMethod]
    public void MapSenses_Of_TheBestOfEachEffect()
    {
        var senses = MapSenses.Of([
            new EffectVisionDto { DarkvisionMeters = 9, PiercesDarkness = true },
            new EffectVisionDto { DarkvisionMeters = 18, LowLight = true },
            new EffectVisionDto { Thermal = true }
        ]);

        Assert.AreEqual(new MapSenses(true, 18, 9, true, false, false), senses, "the 9 m darkvision pierces darkness; the 18 m doesn't");
    }

    // ----- The setting on effects -----

    [TestMethod]
    public void EffectVision_FormStateRoundTrip_KeepsOtherKeysAndBounds()
    {
        var state = EffectState.ApplyFormSettings("{\"BehaviorTags\":[\"x\"],\"Other\":1}",
            new EffectState { Vision = new EffectVisionDto { DarkvisionMeters = 900, PiercesDarkness = true } });
        var read = EffectVision.Of(state)!;

        Assert.AreEqual(EffectVision.MaxMeters, read.DarkvisionMeters, "kept in bounds");
        Assert.IsTrue(read.PiercesDarkness);
        StringAssert.Contains(state, "\"Other\":1");
        Assert.IsNull(EffectVision.Of(EffectVision.With(state, null)), "removed");
        Assert.IsNull(EffectVision.Of("{\"Vision\":{\"PiercesDarkness\":true}}"), "a flag with no sense does nothing");
        var form = new EffectForm { Name = "Unseen", Vision = new EffectVisionDto { Invisible = true } };
        Assert.IsTrue(EffectVision.Of(form.BehaviorState())!.Invisible, "the effect form writes it");
    }

    [TestMethod]
    public void ItemEffectSummary_DarkvisionGoggles_SaysWhatItDoes()
    {
        var state = new ItemEffectState { Vision = new EffectVisionDto { DarkvisionMeters = 18, LowLight = true } }.Serialize();

        var text = ItemEffectSummary.WhatItDoes(ItemEffectTrigger.WhileEquipped, "Goggles", EffectType.ItemEffect, null, state, false, false, 0);

        Assert.AreEqual("low-light vision, darkvision 18 m", text);
    }

    [TestMethod]
    public async Task EffectTemplates_NewDatabase_HasTheSightTemplates()
    {
        await SetupAsync(1);

        var templates = (await Services!.GetRequiredService<IEffectTemplateDal>().GetAllTemplatesAsync()).ToDictionary(t => t.Name);

        Assert.AreEqual(4.5, EffectVision.Of(templates["Darkness"].StateJson)!.DarknessMeters);
        Assert.IsTrue(EffectVision.Of(templates["Invisibility"].StateJson)!.Invisible);
        Assert.IsTrue(EffectVision.Of(templates["Low-light vision"].StateJson)!.LowLight);
        Assert.AreEqual(18, EffectVision.Of(templates["Darkvision"].StateJson)!.DarkvisionMeters);
        Assert.IsTrue(EffectVision.Of(templates["Thermal sight"].StateJson)!.Thermal);
        Assert.IsTrue(EffectVision.Of(templates["See invisible"].StateJson)!.SeeInvisible);
        Assert.IsTrue(new[] { "Darkness", "Invisibility", "Darkvision" }.All(n => templates[n].IsSystem));
    }

    [TestMethod]
    public async Task GetTokensAsync_CharacterWithSightEffects_ReadsThemAndTheColdFlag()
    {
        var w = await SetupAsync(1);
        await EffectAsync(w, w.Guard, new EffectVisionDto { DarkvisionMeters = 18 }, "Darkvision");
        await EffectAsync(w, w.Guard, new EffectVisionDto { Invisible = true }, "Invisibility");
        var guard = await Portal<CharacterEdit>().FetchAsync(w.Guard);
        guard.IsCold = true;
        guard = await guard.SaveAsync();

        var token = (await SceneDal.GetTokensAsync(w.SceneId)).Single(t => t.Id == w.GuardToken);

        Assert.AreEqual(2, token.Character!.Vision.Count);
        Assert.IsTrue(token.Character.IsCold);
        Assert.AreEqual(new MapTargetTraits(true, false), MapTargetTraits.Of(token));
        Assert.AreEqual(18, MapSenses.Of(token).DarkvisionMeters);
    }

    // ----- Darkness on a scene -----

    [TestMethod]
    public async Task SceneView_DarknessRegionAcrossALitRoom_HidesWhatIsBehindIt()
    {
        var w = await SetupAsync(1);
        CollectionAssert.AreEqual(new[] { "Alia", "Guard" }, Names(await ViewAsync(w, Alice)));

        var updates = await CollectUpdatesAsync(w.TableId, () => DarknessRegionAsync(w, 3.5, 0, 4.5, 10));

        var view = await ViewAsync(w, Alice);
        CollectionAssert.AreEqual(new[] { "Alia" }, Names(view), "the darkness band stops sight to the guard");
        Assert.IsTrue(view.Fog!.IsLitNow(3.25, 5.25), "this side is lit");
        Assert.IsFalse(view.Fog.IsLitNow(4.25, 5.25), "inside it is dark");
        Assert.IsFalse(view.Fog.IsLitNow(6.25, 5.25), "and nothing beyond is seen");
        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.VisionChanged), "everyone's view relights");
        Assert.AreEqual("Guard", view.Fog.LastSeen.Single().Name, "she saw him there before the darkness came");
    }

    [TestMethod]
    public async Task SceneView_DarknessRegionTurnedOff_SightGoesThroughAgain()
    {
        var w = await SetupAsync(1);
        var region = await DarknessRegionAsync(w, 3.5, 0, 4.5, 10);
        Assert.IsFalse(Names(await ViewAsync(w, Alice)).Contains("Guard"));

        var dto = (await SceneDal.GetSceneAsync(w.SceneId)).Document.Regions.Single(r => r.Id == region);
        dto.Darkness = false;
        var updates = await CollectUpdatesAsync(w.TableId, () => Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionJson.Serialize(dto)));

        Assert.IsTrue(Names(await ViewAsync(w, Alice)).Contains("Guard"));
        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.VisionChanged));
    }

    [TestMethod]
    public async Task SceneView_HiddenNpcWithATorchInDarkness_NoGlowIsSent()
    {
        var w = await SetupAsync(0);
        await Portal<NpcVisibilitySetter>().ExecuteAsync(w.TableId, w.Guard, false);
        await EffectAsync(w, w.Guard, null, "Torch", Torchlight);
        Assert.AreEqual(1, (await ViewAsync(w, Alice)).Lights!.Count, "a hidden carrier's light glows");

        await DarknessRegionAsync(w, 4.5, 3.5, 6.5, 7.5);

        var view = await ViewAsync(w, Alice);
        Assert.AreEqual(0, view.Lights!.Count, "a light inside magical darkness is swallowed");
        Assert.IsFalse(view.Fog!.IsLitNow(4.25, 5.25), "and lights nothing outside it");
        Assert.AreEqual(0, (await ViewAsync(w)).Lights!.Count, "not even for the GM: it lights nothing");
    }

    [TestMethod]
    public async Task SceneView_ViewerInsideDarkness_SeesNothingBeyondOnePointFiveMeters()
    {
        var w = await SetupAsync(1);
        await DarknessRegionAsync(w, 1.5, 4.5, 3.5, 6.5);

        var vision = await VisionAsync(w);
        var eye = vision.Eyes[w.AlicePc];

        Assert.IsTrue(eye.VisibleNow.AtSquares(2.25, 5.25), "where she stands");
        Assert.IsFalse(eye.VisibleNow.AtSquares(4.25, 5.25), "the lit room outside: nothing");
        Assert.IsFalse(eye.SeesLit.Any, "nothing by light");
        Assert.IsFalse(eye.Sees.Contains(w.GuardToken));
    }

    [TestMethod]
    public async Task SceneView_DarknessEffectOnTheGuard_MovesWithHisToken()
    {
        var w = await SetupAsync(1);
        await EffectAsync(w, w.Guard, new EffectVisionDto { DarknessMeters = 2 }, "Darkness", Torchlight);

        var view = await ViewAsync(w, Alice);
        CollectionAssert.AreEqual(new[] { "Alia" }, Names(view), "inside his own darkness he isn't seen");
        Assert.IsFalse(view.Fog!.IsLitNow(5.25, 5.25));
        Assert.AreEqual(0, view.Lights!.Count, "his torch is swallowed");

        await Portal<TokenMover>().ExecuteAsync(w.TableId, w.GuardToken, 15.5, 5.5);

        var moved = await ViewAsync(w, Alice);
        Assert.IsTrue(moved.Fog!.IsLitNow(5.25, 5.25), "where he was is lit again");
        Assert.IsFalse(moved.Fog.IsLitNow(15.25, 5.25), "the darkness went with him");
        Assert.IsFalse(Names(moved).Contains("Guard"));
    }

    // ----- Invisibility -----

    [TestMethod]
    public async Task SceneView_InvisibleNpc_NotSentUnlessThePlayerSeesInvisible()
    {
        var w = await SetupAsync(1);
        await EffectAsync(w, w.Guard, new EffectVisionDto { Invisible = true }, "Invisibility");

        var view = await ViewAsync(w, Alice);
        CollectionAssert.AreEqual(new[] { "Alia" }, Names(view), "in bright light, 4.5 m away: not sent");
        Assert.IsTrue((await ViewAsync(w)).Tokens!.Single(t => t.Id == w.GuardToken).IsInvisible, "the GM sees him, marked invisible");

        await EffectAsync(w, w.AlicePc, new EffectVisionDto { SeeInvisible = true }, "See invisible");

        CollectionAssert.AreEqual(new[] { "Alia", "Guard" }, Names(await ViewAsync(w, Alice)));
    }

    [TestMethod]
    public async Task SceneView_InvisibleNpcCarriesATorch_TheGlowIsStillSent()
    {
        var w = await SetupAsync(0);
        await EffectAsync(w, w.Guard, new EffectVisionDto { Invisible = true }, "Invisibility", Torchlight);

        var view = await ViewAsync(w, Alice);

        CollectionAssert.AreEqual(new[] { "Alia" }, Names(view));
        Assert.AreEqual((5.5, 5.5), (view.Lights!.Single().X, view.Lights!.Single().Y), "a torch floating in the dark");
        Assert.IsTrue(view.Fog!.IsLitNow(4.25, 5.25));
    }

    [TestMethod]
    public async Task SceneView_NpcTurnsInvisible_StopsBeingSeenWhereHeStood()
    {
        var w = await SetupAsync(1);
        Assert.IsTrue(Names(await ViewAsync(w, Alice)).Contains("Guard"));

        await EffectAsync(w, w.Guard, new EffectVisionDto { Invisible = true }, "Invisibility");

        var view = await ViewAsync(w, Alice);
        Assert.IsFalse(Names(view).Contains("Guard"));
        var marker = view.Fog!.LastSeen.Single();
        Assert.AreEqual(("Guard", 5.5, 5.5), (marker.Name, marker.X, marker.Y), "last seen where he vanished");
    }

    // ----- Senses -----

    [TestMethod]
    public async Task SceneView_DarkvisionInTheDark_SheSeesTheGuardNearHer()
    {
        var w = await SetupAsync(0);
        Assert.IsFalse(Names(await ViewAsync(w, Alice)).Contains("Guard"), "4.5 m away in the dark");

        var updates = await CollectUpdatesAsync(w.TableId, () => EffectAsync(w, w.AlicePc, new EffectVisionDto { DarkvisionMeters = 6 }, "Darkvision"));

        var view = await ViewAsync(w, Alice);
        CollectionAssert.AreEqual(new[] { "Alia", "Guard" }, Names(view));
        Assert.IsFalse(view.Tokens!.Single(t => t.Id == w.GuardToken).OnlySensed, "seen, not only sensed");
        Assert.IsTrue(view.Fog!.IsLitNow(5.25, 5.25), "the floor 4.5 m away is drawn as seen");
        Assert.IsFalse(view.Fog.IsLitNow(8.25, 5.25), "9 m away isn't");
        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.VisionChanged), "a sense starting relights the map");
    }

    [TestMethod]
    public async Task SceneView_ThermalSight_SeesTheWarmGuardNotAColdOne()
    {
        var w = await SetupAsync(0);
        await EffectAsync(w, w.AlicePc, new EffectVisionDto { Thermal = true }, "Thermal sight");

        var warm = await ViewAsync(w, Alice);
        Assert.IsTrue(Names(warm).Contains("Guard"), "a warm body in the dark");
        Assert.IsFalse(warm.Fog!.IsLitNow(5.25, 5.25), "but not the map's detail");

        var guard = await Portal<CharacterEdit>().FetchAsync(w.Guard);
        guard.IsCold = true;
        var updates = await CollectUpdatesAsync(w.TableId, async () => guard = await guard.SaveAsync());

        Assert.IsFalse(Names(await ViewAsync(w, Alice)).Contains("Guard"), "an undead guard gives off no heat");
        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.VisionChanged), "the cold flag relights the map");
    }

    [TestMethod]
    public async Task SceneView_GuardWithinOnePointFiveMetersInTheDark_ShownButOnlySensed()
    {
        var w = await SetupAsync(0);
        await Portal<TokenMover>().ExecuteAsync(w.TableId, w.GuardToken, 3.5, 5.5);

        var view = await ViewAsync(w, Alice);
        var guard = view.Tokens!.Single(t => t.Id == w.GuardToken);
        Assert.IsTrue(guard.OnlySensed, "sensed near her in the dark, unseen for the rules");
        Assert.IsTrue((await VisionAsync(w)).Eyes[w.AlicePc].Sensed.Contains(w.GuardToken));

        await EffectAsync(w, w.AlicePc, null, "Torch", Torchlight);

        Assert.IsFalse((await ViewAsync(w, Alice)).Tokens!.Single(t => t.Id == w.GuardToken).OnlySensed, "by her torch she sees him");
    }

    [TestMethod]
    public async Task GetAsync_SensesChange_TheVisionStateIsComputedAgain()
    {
        var w = await SetupAsync(0);
        var before = await VisionAsync(w);
        Assert.AreSame(before, await VisionAsync(w), "nothing changed: the same computed state");

        await EffectAsync(w, w.AlicePc, new EffectVisionDto { DarkvisionMeters = 6 }, "Darkvision");

        var after = await VisionAsync(w);
        Assert.AreNotSame(before, after);
        Assert.AreEqual(6, after.Eyes[w.AlicePc].Senses.DarkvisionMeters);
        Assert.IsTrue(after.Eyes[w.AlicePc].Sees.Contains(w.GuardToken));

        await EffectAsync(w, w.Guard, new EffectVisionDto { Invisible = true }, "Invisibility");

        Assert.IsFalse((await VisionAsync(w)).Eyes[w.AlicePc].Sees.Contains(w.GuardToken), "his turning invisible is a new state too");
    }

    [TestMethod]
    public async Task SceneView_GmViewsAsTheCharacter_SeesWithHerSenses()
    {
        var w = await SetupAsync(0);
        await EffectAsync(w, w.AlicePc, new EffectVisionDto { DarkvisionMeters = 6 }, "Darkvision");

        var asAlia = await Portal<SceneView>().FetchAsync(w.TableId, w.AlicePc);

        CollectionAssert.AreEqual(new[] { "Alia", "Guard" }, Names(asAlia));
        Assert.IsTrue(asAlia.Fog!.IsLitNow(5.25, 5.25));
    }

    // ----- What the canvas draws whole (review round 1) -----

    [TestMethod]
    public async Task SceneView_DarkvisionWithATorch_DarkvisionCellsAreDrawnWhole()
    {
        var w = await SetupAsync(0);
        await EffectAsync(w, w.AlicePc, new EffectVisionDto { DarkvisionMeters = 18 }, "Darkvision", Torchlight);

        var view = await ViewAsync(w, Alice);

        Assert.AreEqual(1, view.Lights!.Count, "her torch glows");
        Assert.IsTrue(view.Fog!.IsLitNow(8.25, 5.25), "8.6 m away, past the torch: seen by darkvision");
        Assert.IsTrue(view.Fog.IsLitWhole(8.25, 5.25), "so it isn't cut to the torch's circle");
    }

    [TestMethod]
    public async Task SceneView_DaylightWithDarknessAndALantern_LitCellsAreDrawnWhole()
    {
        var w = await SetupAsync(1);
        await DarknessRegionAsync(w, 15, 0, 17, 10);
        await EffectAsync(w, w.AlicePc, null, "Lantern", Torchlight);

        var view = await ViewAsync(w, Alice);

        Assert.AreEqual(1, view.Lights!.Count);
        Assert.IsFalse(view.Fog!.AllLit, "darkness on the map: lit cells are sent");
        Assert.IsTrue(view.Fog.IsLitWhole(12.25, 5.25), "daylight far from the lantern isn't cut to its circle");
        Assert.AreEqual(view.Fog.LitNow, view.Fog.LitWhole, "all of it is the ambient light's");
    }

    [TestMethod]
    public async Task SceneView_SensesPierceDarkness_LightsBeyondItAreSent()
    {
        var w = await SetupAsync(0);
        await DarknessRegionAsync(w, 3.5, 0, 4.5, 10);
        await EffectAsync(w, w.Guard, null, "Torch", Torchlight);
        await EffectAsync(w, w.AlicePc, new EffectVisionDto { DarkvisionMeters = 18 }, "Darkvision");
        Assert.AreEqual(0, (await ViewAsync(w, Alice)).Lights!.Count, "the band hides his torch from her");

        await EffectAsync(w, w.AlicePc, new EffectVisionDto { DarkvisionMeters = 18, PiercesDarkness = true }, "Devil's sight");

        var view = await ViewAsync(w, Alice);
        Assert.AreEqual(1, view.Lights!.Count, "her sight goes through the darkness: his torch's glow is sent");
        Assert.IsTrue(Names(view).Contains("Guard"));
    }

    [TestMethod]
    public async Task IsCold_PlayerOnTheirOwnCharacter_CantSetIt()
    {
        var w = await SetupAsync(1);
        SignIn(Alice, Roles.Player);
        var mine = await Portal<CharacterEdit>().FetchAsync(w.AlicePc);

        Assert.IsFalse(mine.CanEditIsCold());
        Assert.IsFalse(mine.CanWriteProperty(CharacterEdit.IsColdProperty));
        Assert.Throws<Csla.Security.SecurityException>(() => mine.IsCold = true);
        SignInAsGm();
        var asGm = await Portal<CharacterEdit>().FetchAsync(w.AlicePc);
        Assert.IsTrue(asGm.CanWriteProperty(CharacterEdit.IsColdProperty), "the GM can");
    }

    // ----- NPC sight -----

    [TestMethod]
    public async Task GetNpcSightAsync_InvisibleOrBehindDarkness_TheGuardDoesntSeeHer()
    {
        var w = await SetupAsync(1);
        Assert.IsTrue((await GuardSightAsync(w)).Eye.Sees.Contains(w.AliceToken));

        await EffectAsync(w, w.AlicePc, new EffectVisionDto { Invisible = true }, "Invisibility");
        Assert.IsFalse((await GuardSightAsync(w)).Eye.Sees.Contains(w.AliceToken), "invisible");

        await EffectAsync(w, w.Guard, new EffectVisionDto { SeeInvisible = true }, "See invisible");
        Assert.IsTrue((await GuardSightAsync(w)).Eye.Sees.Contains(w.AliceToken), "unless he sees invisible");

        await DarknessRegionAsync(w, 3.5, 0, 4.5, 10);
        Assert.IsFalse((await GuardSightAsync(w)).Eye.Sees.Contains(w.AliceToken), "magical darkness between them");
    }

    [TestMethod]
    public async Task GetSurroundingsAsync_InvisibleOrDarkHiddenCharacters_AreNotListed()
    {
        var w = await SetupAsync(0);
        var queries = Services!.GetRequiredService<NpcMapQueries>();
        await EffectAsync(w, w.Guard, new EffectVisionDto { DarkvisionMeters = 9 }, "Darkvision");
        Assert.AreEqual("Alia", (await queries.GetSurroundingsAsync(w.TableId, w.Guard, "Guard")).Sees.Single().Name, "his darkvision shows her");

        await EffectAsync(w, w.AlicePc, new EffectVisionDto { DarknessMeters = 1.5 }, "Darkness");

        var s = await queries.GetSurroundingsAsync(w.TableId, w.Guard, "Guard");
        Assert.AreEqual(0, s.Sees.Count, "inside her darkness she isn't seen");
        Assert.AreEqual((2.5, 5.5), (s.LastSeen.Single().X, s.LastSeen.Single().Y), "only where he last saw her");

        await Portal<TokenMover>().ExecuteAsync(w.TableId, w.AliceToken, 4.3, 5.5);
        var near = await queries.GetSurroundingsAsync(w.TableId, w.Guard, "Guard");
        Assert.IsFalse(near.Sees.Any(), "her footprint 1.3 m from him, but across her darkness's edge: not sensed either");
    }

    [TestMethod]
    public async Task GetSurroundingsAsync_PlayerNextToHimInTheDark_ListedAsOnlySensed()
    {
        var w = await SetupAsync(0);
        await Portal<TokenMover>().ExecuteAsync(w.TableId, w.AliceToken, 4.5, 5.5);

        var s = await Services!.GetRequiredService<NpcMapQueries>().GetSurroundingsAsync(w.TableId, w.Guard, "Guard");

        Assert.IsTrue(s.Sees.Single().OnlySensed);
    }
}
