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
/// Far sight (design/BATTLE_MAP.md "Far sight", between stages 15 and 16; Rocky 2026-12-07): binoculars, a
/// spyglass, a scope or a far-sight spell is a sense in an effect's <c>Vision</c> key. Within its cone (aimed
/// by the token's facing) the scene's visibility reaches its fog reach times as far (or doesn't limit, for the
/// spell) and light gathering makes Dim Bright; in clear air nothing shown changes. Noticing at range
/// (GAME_RULES "Noticing at Range", <see cref="MapNoticing"/>): -1 AS per doubling past 25 m, halved for a
/// target that moved, the distance divided by the magnification in the cone.
/// </summary>
[TestClass]
public class MapFarSightTests : TestBase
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
    /// The GM's table with Alice's character and a guard NPC (shown to players), the GM's 40 × 10 map (1 m
    /// squares) up with ambient light <paramref name="ambient"/>, Alia at (2.5, 5.5) facing north and the guard
    /// at (<paramref name="guardX"/>, 5.5): by default 25 m east of her. Signed in as the GM.
    /// </summary>
    private async Task<World> SetupAsync(double ambient, double guardX = 27.5)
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
            Id = Guid.NewGuid(), Name = "Moor", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, StartTimeSeconds = Start
        });
        foreach (var (id, playerId) in new[] { (alice, Alice), (guard, Gm) })
            await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = id, PlayerId = playerId, JoinedAt = DateTime.UtcNow });

        SignInAsGm();
        var map = await Portal<MapEdit>().CreateAsync();
        map.Name = "Moor";
        map.WidthSquares = 40;
        map.HeightSquares = 10;
        map = await map.SaveAsync();
        var sceneId = (await Portal<SceneActivator>().ExecuteAsync(table.Id, SceneActivation.FromMap, map.Id)).SceneId!.Value;
        var scene = await SceneDal.GetSceneAsync(sceneId);
        scene.Document.AmbientLight = ambient;
        scene.Document.Grid.MetersPerSquare = 1;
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

    private Task TurnAsync(World w, Guid tokenId, double degrees) => Portal<TokenTurner>().ExecuteAsync(w.TableId, tokenId, degrees);

    private static EffectVisionDto Preset(string name) => EffectVision.Presets.Single(p => p.Name == name).Vision.Copy();

    /// <summary>A sight setting on a character from the GM's effect form (an hour).</summary>
    private Task SenseAsync(World w, int characterId, EffectVisionDto vision, string name = "Looking") =>
        Portal<EffectSetter>().ExecuteAsync(w.TableId, characterId, (Guid?)null, EffectType.SpellEffect, name, "",
            new EffectState { Vision = vision }.Serialize(), (long?)3600, true);

    private Task LightAsync(World w, int characterId, EffectLightDto light) =>
        Portal<EffectSetter>().ExecuteAsync(w.TableId, characterId, (Guid?)null, EffectType.SpellEffect, "Lamp", "",
            new EffectState { Light = light }.Serialize(), (long?)3600, true);

    // A senses' far sight as the token facing `facing` has it
    private static MapSenses Senses(EffectVisionDto vision, double facing) => MapSenses.Of([vision], facing);

    private static SceneTokenDto Token(double x, double y, double rotation = 0, EffectVisionDto? vision = null, double moved = 0) => new()
    {
        Id = Guid.NewGuid(), Kind = SceneTokenKind.Character, X = x, Y = y, Rotation = rotation, MovedThisRound = moved,
        Character = new SceneTokenCharacterDto { Vision = vision == null ? [] : [vision] }
    };

    // ----- Noticing at range (pure) -----

    [TestMethod]
    [DataRow(10.0, false, 1.0, 0)]
    [DataRow(25.0, false, 1.0, 0)]
    [DataRow(49.0, false, 1.0, 0)]
    [DataRow(50.0, false, 1.0, -1)]
    [DataRow(99.0, false, 1.0, -1)]
    [DataRow(100.0, false, 1.0, -2)]
    [DataRow(200.0, false, 1.0, -3)]
    [DataRow(400.0, false, 1.0, -4)]
    [DataRow(800.0, false, 1.0, -5)]
    [DataRow(1600.0, false, 1.0, -6)]
    [DataRow(50.0, true, 1.0, 0)]
    [DataRow(100.0, true, 1.0, -1)]
    [DataRow(200.0, true, 1.0, -1)]
    [DataRow(400.0, true, 1.0, -2)]
    [DataRow(800.0, true, 1.0, -2)]
    [DataRow(200.0, false, 7.0, 0)]
    [DataRow(400.0, false, 7.0, -1)]
    [DataRow(800.0, false, 7.0, -2)]
    [DataRow(800.0, true, 7.0, -1)]
    [DataRow(1600.0, false, 10.0, -2)]
    [DataRow(200.0, false, 0.5, -3)]
    public void RangeModifier_DistanceMovedAndMagnification_MinusOnePerDoublingPastTwentyFiveMeters(double meters, bool moved, double magnification, int expected)
    {
        Assert.AreEqual(expected, MapNoticing.RangeModifier(meters, moved, magnification));
    }

    [TestMethod]
    public void EffectiveMeters_BinocularsStillPersonAtTwoHundredMeters_CountsAsUnderOneDoubling()
    {
        var meters = MapNoticing.EffectiveMeters(200, 7);

        Assert.AreEqual(28.57, meters, 0.01, "past 25 m but under 50 m: 0 by the formula (an earlier message said -1)");
        Assert.AreEqual(0, MapNoticing.Doublings(meters));
    }

    [TestMethod]
    [DataRow(100.0, 0.0, 7.0)]
    [DataRow(100.0, 14.0, 7.0)]
    [DataRow(100.0, 16.0, 1.0)]
    [DataRow(0.0, 100.0, 1.0)]
    [DataRow(-100.0, 0.0, 1.0)]
    public void MagnificationToward_BinocularsFacingEast_OnlyInsideTheThirtyDegreeCone(double dx, double degreesOff, double expected)
    {
        var senses = Senses(Preset("Binoculars"), facing: 90);
        var target = dx == 0 ? new MapPoint(0, 100) : MapPoint.FromDegrees(dx > 0 ? degreesOff : 180, 100);

        Assert.AreEqual(expected, senses.MagnificationToward(new MapPoint(0, 0), target));
    }

    [TestMethod]
    public void MagnificationToward_SpyglassPointingBehind_FollowsItsDirectionFromFacing()
    {
        var spyglass = Preset("Spyglass");
        spyglass.FarSightDirection = 180;
        var senses = Senses(spyglass, facing: 0);

        Assert.AreEqual(10, senses.MagnificationToward(new MapPoint(0, 0), new MapPoint(0, 100)), "facing north, it looks south");
        Assert.AreEqual(1, senses.MagnificationToward(new MapPoint(0, 0), new MapPoint(0, -100)));
    }

    [TestMethod]
    public void ModifierFor_GuardTwoHundredMetersEast_BinocularsCountOnlyInTheCone()
    {
        var binoculars = Preset("Binoculars");
        var east = Token(200.5, 0.5);
        var north = Token(0.5, -199.5);
        var northMoving = Token(0.5, -199.5, moved: 5);

        var viewer = Token(0.5, 0.5, rotation: 90, vision: binoculars);

        Assert.AreEqual(0, MapNoticing.ModifierFor(viewer, east, 1), "≈199 m through ×7: under 50 m");
        Assert.AreEqual(-2, MapNoticing.ModifierFor(viewer, north, 1), "≈199 m by eye, out of the cone: two doublings (under 200 m)");
        Assert.AreEqual(-1, MapNoticing.ModifierFor(viewer, northMoving, 1), "it moved this round: half, toward 0");
        Assert.AreEqual(7, MapNoticing.MagnificationToward(viewer, east, 1));
        Assert.AreEqual(1, MapNoticing.MagnificationToward(Token(0.5, 0.5, rotation: 90), east, 1), "no far sight: the naked eye");
    }

    // ----- The setting (pure) -----

    [TestMethod]
    public void Normalize_FarSightOutOfBounds_KeptInBoundsAndClearedWithoutMagnification()
    {
        var wild = EffectVision.Normalize(new EffectVisionDto
        {
            FarSightMagnification = 1000, FarSightAngle = 0, FarSightDirection = 90, FarSightFogReach = 0.2, FarSightGathersLight = true
        });
        var none = EffectVision.Normalize(new EffectVisionDto { FarSightAngle = 30, FarSightFogReach = 2, FarSightIgnoresFog = true, LowLight = true });
        var cone = EffectVision.Normalize(new EffectVisionDto { FarSightMagnification = 7, FarSightAngle = 30, FarSightDirection = -90 });

        Assert.AreEqual((EffectVision.MaxMagnification, 360.0, 0.0, 1.0, true),
            (wild.FarSightMagnification, wild.FarSightAngle, wild.FarSightDirection, wild.FarSightFogReach, wild.FarSightGathersLight),
            "0 is all round (no direction); a fog reach under 1 is 1");
        Assert.IsFalse(none.HasFarSight);
        Assert.AreEqual((0.0, 0.0, false), (none.FarSightAngle, none.FarSightFogReach, none.FarSightIgnoresFog), "no magnification: no far sight");
        Assert.AreEqual(270, cone.FarSightDirection);
        Assert.IsNull(EffectVision.Of("{\"Vision\":{\"FarSightAngle\":30}}"), "a cone with no magnification does nothing");
    }

    [TestMethod]
    public void EffectVision_FormStateRoundTrip_FarSightKeptAndOnlyItsFieldsWritten()
    {
        var state = EffectState.ApplyFormSettings("{\"Other\":1}", new EffectState { Vision = Preset("Binoculars") });
        var darkvision = new EffectState { Vision = new EffectVisionDto { DarkvisionMeters = 18 } }.Serialize();

        var read = EffectVision.Of(state)!;
        Assert.AreEqual((7.0, 30.0, 1.5), (read.FarSightMagnification, read.FarSightAngle, read.FarSightFogReach));
        StringAssert.Contains(state, "\"Other\":1");
        Assert.IsFalse(darkvision.Contains("FarSight", StringComparison.Ordinal), "an effect without far sight stores none of its fields");
    }

    [TestMethod]
    [DataRow("Binoculars", "far sight ×7 in a 30° cone, fog reach ×1.5")]
    [DataRow("Spyglass", "far sight ×10 in a 15° cone, fog reach ×1.5")]
    [DataRow("Scope", "far sight ×4 in a 10° cone, fog reach ×1.2")]
    [DataRow("Far sight", "far sight ×10 all round, sees through fog")]
    public void ItemEffectSummary_FarSightPresets_SaysWhatTheyDo(string preset, string expected)
    {
        var state = new ItemEffectState { Vision = Preset(preset) }.Serialize();

        var text = ItemEffectSummary.WhatItDoes(ItemEffectTrigger.WhileEquipped, preset, EffectType.ItemEffect, null, state, false, false, 0);

        Assert.AreEqual(expected, text);
    }

    [TestMethod]
    public void SightKey_FarSightedTokenTurned_ChangesOnlyWhereItChangesSight()
    {
        var binoculars = Preset("Binoculars");
        var gathering = new EffectVisionDto { FarSightMagnification = 4, FarSightAngle = 20, FarSightGathersLight = true };
        var spell = Preset("Far sight");

        Assert.AreNotEqual(Senses(binoculars, 90).SightKey(20), Senses(binoculars, 270).SightKey(20), "in fog its cone turns with it");
        Assert.AreEqual(Senses(binoculars, 90).SightKey(null), Senses(binoculars, 270).SightKey(null), "clear air: nothing shown changes");
        Assert.AreEqual(MapSenses.None.SightKey(null), Senses(binoculars, 0).SightKey(null));
        Assert.AreNotEqual(Senses(gathering, 90).SightKey(null), Senses(gathering, 270).SightKey(null), "a glass that gathers light is kept in clear air");
        Assert.AreEqual(Senses(spell, 90).SightKey(20), Senses(spell, 270).SightKey(20), "all round: turning changes nothing");
        Assert.AreNotEqual(Senses(binoculars, 90).MagnificationToward(new MapPoint(0, 0), new MapPoint(100, 0)),
            Senses(binoculars, 270).MagnificationToward(new MapPoint(0, 0), new MapPoint(100, 0)), "its direction still counts for noticing");
        Assert.AreEqual(Senses(binoculars, 90), Senses(binoculars, 90), "equal senses compare equal");
    }

    [TestMethod]
    [DataRow(16.0, MapSighting.Unseen)]
    [DataRow(11.0, MapSighting.Seen)]
    public void See_DarkvisionThroughBinocularsInFog_NotExtendedByTheCone(double meters, MapSighting expected)
    {
        var light = new MapLightField(0, [], []) { VisibilityMeters = 20 };
        var senses = MapSenses.Of([Preset("Binoculars"), new EffectVisionDto { DarkvisionMeters = 18 }], 90);

        var sighting = MapVision.See(new MapPoint(0, 0), new MapFootprint(new MapPoint(meters, 0), 0.2), [], light, senses, new MapTargetTraits(false, false));

        Assert.AreEqual(expected, sighting, "darkvision's dim is seen to 0.6 of the scene's 20 m (12 m), cone or not");
    }

    [TestMethod]
    public void See_ThermalThroughBinocularsInFog_NotExtendedByTheCone()
    {
        var light = new MapLightField(0, [], []) { VisibilityMeters = 20 };
        var senses = MapSenses.Of([Preset("Binoculars"), new EffectVisionDto { Thermal = true }], 90);

        var sighting = MapVision.See(new MapPoint(0, 0), new MapFootprint(new MapPoint(25, 0), 0.2), [], light, senses, new MapTargetTraits(false, true));

        Assert.AreEqual(MapSighting.Unseen, sighting, "warmth is seen to the scene's 20 m, not the cone's 30 m");
    }

    // ----- Vision (pure) -----

    [TestMethod]
    [DataRow(90.0, MapSighting.Seen)]
    [DataRow(270.0, MapSighting.Unseen)]
    [DataRow(0.0, MapSighting.Unseen)]
    public void See_TwentyMetersFogBinoculars_GuardAtTwentyFiveMetersSeenOnlyInTheCone(double facing, MapSighting expected)
    {
        var light = new MapLightField(1, [], []) { VisibilityMeters = 20 };

        var sighting = MapVision.See(new MapPoint(0, 0), new MapFootprint(new MapPoint(25, 0), 1), [], light,
            Senses(Preset("Binoculars"), facing), MapTargetTraits.Plain);

        Assert.AreEqual(expected, sighting, "in the cone the 20 m fog reaches 30 m");
    }

    [TestMethod]
    public void See_FarSightSpellInFiveMetersOfSmoke_SeenFarAllRoundButNotThroughWalls()
    {
        var light = new MapLightField(0.5, [], []) { VisibilityMeters = 5 };
        var senses = Senses(Preset("Far sight"), 0);
        var wall = new MapWall(new MapPoint(-50, 20), new MapPoint(50, 20));

        Assert.AreEqual(MapSighting.Seen, MapVision.See(new MapPoint(0, 0), new MapFootprint(new MapPoint(-200, 0), 1), [], light, senses, MapTargetTraits.Plain),
            "200 m behind it, dimly lit, in smoke: the spell ignores the scene's fog");
        Assert.AreEqual(MapSighting.Unseen, MapVision.See(new MapPoint(0, 0), new MapFootprint(new MapPoint(0, 40), 1), [wall], light, senses, MapTargetTraits.Plain),
            "a wall still stops it");
        Assert.AreEqual(MapSighting.Unseen, MapVision.See(new MapPoint(0, 0), new MapFootprint(new MapPoint(-200, 0), 1), [], light, MapSenses.None, MapTargetTraits.Plain));
    }

    [TestMethod]
    [DataRow(true, 90.0, MapSighting.Seen)]
    [DataRow(true, 270.0, MapSighting.Unseen)]
    [DataRow(false, 90.0, MapSighting.Unseen)]
    public void See_DimMoorFiftyMetersVisibility_LightGatheringSeesDimToTheVisibilityInTheCone(bool gathers, double facing, MapSighting expected)
    {
        var light = new MapLightField(0.5, [], []) { VisibilityMeters = 50 };
        var glass = new EffectVisionDto { FarSightMagnification = 4, FarSightAngle = 20, FarSightFogReach = 1, FarSightGathersLight = gathers };

        var sighting = MapVision.See(new MapPoint(0, 0), new MapFootprint(new MapPoint(45, 0), 0.2), [], light, Senses(glass, facing), MapTargetTraits.Plain);

        Assert.AreEqual(expected, sighting, "dim is seen to 30 m; gathering light in the cone makes it bright, seen to 50 m");
    }

    [TestMethod]
    public void PerceivedToward_GatheringLightInTheCone_DimIsBrightOnlyThere()
    {
        var senses = Senses(new EffectVisionDto { FarSightMagnification = 4, FarSightAngle = 20, FarSightGathersLight = true }, 90);

        Assert.AreEqual(LightLevel.Bright, senses.PerceivedToward(LightLevel.Dim, new MapPoint(0, 0), new MapPoint(40, 0)));
        Assert.AreEqual(LightLevel.Dim, senses.PerceivedToward(LightLevel.Dim, new MapPoint(0, 0), new MapPoint(-40, 0)));
        Assert.AreEqual(LightLevel.Dark, senses.PerceivedToward(LightLevel.Dark, new MapPoint(0, 0), new MapPoint(40, 0)), "it gathers light, it doesn't make it");
    }

    // ----- On a scene -----

    [TestMethod]
    public async Task SceneView_TwentyMetersOfFogBinocularsRaised_GuardAt25MetersSeenUntilSheTurnsAway()
    {
        var w = await SetupAsync(1);
        await VisibilityAsync(w, 20);
        Assert.IsFalse(Names(await ViewAsync(w, Alice)).Contains("Guard"), "25 m off in 20 m of fog");

        await SenseAsync(w, w.AlicePc, Preset("Binoculars"));
        Assert.IsFalse(Names(await ViewAsync(w, Alice)).Contains("Guard"), "she faces north: he's out of the cone");

        await TurnAsync(w, w.AliceToken, 90);
        var looking = await ViewAsync(w, Alice);
        Assert.IsTrue(Names(looking).Contains("Guard"), "facing him, the fog reaches 30 m through the binoculars");
        Assert.AreEqual(2, looking.Fog!.Eyes.Count, "her sight and the cone");
        var cone = looking.Fog.Eyes[1];
        var farthest = Enumerable.Range(0, cone.Polygon.Length / 2).Max(i => Math.Sqrt(Math.Pow(cone.Polygon[2 * i] - cone.X, 2) + Math.Pow(cone.Polygon[2 * i + 1] - cone.Y, 2)));
        Assert.AreEqual(30, farthest, 0.01, "the cone reaches 30 m (squares of 1 m)");

        await TurnAsync(w, w.AliceToken, 270);
        var away = await ViewAsync(w, Alice);
        Assert.IsFalse(Names(away).Contains("Guard"), "turned away, he's lost");
        Assert.IsTrue(away.Fog!.LastSeen.Any(l => l.Name == "Guard"), "a marker where she last saw him");
    }

    [TestMethod]
    public async Task SceneView_ClearAirBinoculars_NothingShownChanges()
    {
        var w = await SetupAsync(1);
        var plain = await ViewAsync(w, Alice);
        await SenseAsync(w, w.AlicePc, Preset("Binoculars"));
        await TurnAsync(w, w.AliceToken, 90);

        var looking = await ViewAsync(w, Alice);

        Assert.IsTrue(Names(plain).Contains("Guard"), "clear air: no cap");
        Assert.AreEqual(1, looking.Fog!.Eyes.Count, "no cone drawn: in clear air far sight only matters for noticing");
    }

    [TestMethod]
    public async Task SceneView_FarSightSpellInSmoke_SeesTheGuardWhicheverWaySheFaces()
    {
        var w = await SetupAsync(1);
        await VisibilityAsync(w, 5);
        await SenseAsync(w, w.AlicePc, Preset("Far sight"), "Far sight");

        var view = await ViewAsync(w, Alice);

        Assert.IsTrue(Names(view).Contains("Guard"), "the spell isn't limited by the scene's fog, all round");
    }

    [TestMethod]
    public async Task SceneView_FoggyNightBinoculars_DistantLampSeenAsABeaconOnlyInTheCone()
    {
        var w = await SetupAsync(0);
        await LightAsync(w, w.Guard, new EffectLightDto { BrightMeters = 0, DimMeters = 3 });
        await VisibilityAsync(w, 20);
        Assert.AreEqual(0, (await ViewAsync(w, Alice)).Beacons!.Count, "the lamp 25 m off is past 20 m of fog");

        await SenseAsync(w, w.AlicePc, Preset("Binoculars"));
        await TurnAsync(w, w.AliceToken, 90);
        var looking = await ViewAsync(w, Alice);

        Assert.AreEqual((27.5, 5.5), (looking.Beacons!.Single().X, looking.Beacons!.Single().Y), "through the binoculars the lamp is seen to 30 m");
        Assert.IsFalse(Names(looking).Contains("Guard"), "not the guard: dim light is seen to 18 m in the cone");
    }

    [TestMethod]
    public async Task SceneView_DimLightGatheringGlass_CellsSeenFartherOnlyInTheCone()
    {
        var w = await SetupAsync(0.5, guardX: 37.5);
        await VisibilityAsync(w, 20);
        var before = await ViewAsync(w, Alice);
        Assert.IsFalse(before.Fog!.IsLitNow(18.25, 5.25), "dim light: 12 m");

        await SenseAsync(w, w.AlicePc, new EffectVisionDto { FarSightMagnification = 4, FarSightAngle = 20, FarSightFogReach = 1, FarSightGathersLight = true });
        await TurnAsync(w, w.AliceToken, 90);
        var looking = await ViewAsync(w, Alice);

        Assert.IsTrue(looking.Fog!.IsLitNow(18.25, 5.25), "15.75 m east, in the cone: dim counts as bright, seen to 20 m");
        Assert.IsFalse(looking.Fog.IsLitNow(15.25, 0.25), "13.8 m off, out of the 20° cone: dim light, 12 m");
        Assert.IsTrue(looking.Fog.IsLitNow(16.25, 5.25), "13.75 m off in the cone");
    }

    [TestMethod]
    public async Task SceneView_BinocularsItemRaisedAndLowered_ToggleCostsItsApAndSightFollows()
    {
        var w = await SetupAsync(1);
        await VisibilityAsync(w, 20);
        await TurnAsync(w, w.AliceToken, 90);
        var template = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Binoculars", ItemType = ItemType.Miscellaneous, EquipmentSlot = EquipmentSlot.Neck, IsActive = true,
            Effects = [new ItemEffectDefinition
            {
                Name = "Raised", EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.WhileEquipped,
                IsToggleable = true, ToggleApCost = 1, IsActive = true,
                BehaviorState = new ItemEffectState { Vision = Preset("Binoculars") }.Serialize()
            }]
        });
        var item = await Services!.GetRequiredService<ICharacterItemDal>().AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = w.AlicePc, StackSize = 1
        });
        Assert.IsTrue(EquipmentRules.IsEquippable(template), "a far-sight item is equippable whatever its type");

        await Services!.GetRequiredService<EquipmentService>().ChangeAsync(w.AlicePc, new EquipmentRequest(EquipmentChangeKind.Equip, item.Id), inCombat: false);
        Assert.IsFalse(Names(await ViewAsync(w, Alice)).Contains("Guard"), "equipped, not raised");

        var activation = Services!.GetRequiredService<ItemActivationService>();
        var time = (await Portal<TableEdit>().FetchAsync(w.TableId)).CurrentTimeSeconds;
        await activation.ChangeAsync(w.AlicePc, new ActivationRequest(ActivationKind.Activate, item.Id), tableTimeSeconds: time);
        Assert.AreEqual(5, (await Portal<CharacterEdit>().FetchAsync(w.AlicePc)).ActionPoints.Available, "raising them costs its ToggleApCost");
        Assert.IsTrue(Names(await ViewAsync(w, Alice)).Contains("Guard"), "raised toward him");

        await activation.ChangeAsync(w.AlicePc, new ActivationRequest(ActivationKind.Deactivate, item.Id), tableTimeSeconds: time);
        Assert.IsFalse(Names(await ViewAsync(w, Alice)).Contains("Guard"), "lowered");
    }

    [TestMethod]
    public async Task TokenTurner_FarSightedTokenInFog_EveryViewFetchesAgain()
    {
        var w = await SetupAsync(1);
        await SenseAsync(w, w.AlicePc, Preset("Binoculars"));
        await VisibilityAsync(w, 20);
        var received = new List<MapUpdateMessage>();
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(w.TableId, received.Add))
        {
            await TurnAsync(w, w.AliceToken, 90);
            await TurnAsync(w, w.GuardToken, 270);
        }

        Assert.AreEqual(MapUpdateKind.TokensChanged, received[0].Kind, "in fog her cone turned: what she sees changes");
        Assert.AreEqual(MapUpdateKind.TokenTurned, received[1].Kind, "the guard has none: a turn changes no one's sight");
    }

    [TestMethod]
    public async Task TokenTurner_FarSightedTokenInClearAir_OnlyTheTokenTurns()
    {
        var w = await SetupAsync(1);
        await SenseAsync(w, w.AlicePc, Preset("Binoculars"));
        var received = new List<MapUpdateMessage>();
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(w.TableId, received.Add))
            await TurnAsync(w, w.AliceToken, 90);

        Assert.AreEqual(MapUpdateKind.TokenTurned, received.Single().Kind, "clear air: nothing anyone is shown changes");
    }

    [TestMethod]
    public async Task SceneView_DarkvisionThroughBinocularsInFog_DarkCellsNotSeenFartherInTheCone()
    {
        var w = await SetupAsync(0);
        await VisibilityAsync(w, 20);
        await SenseAsync(w, w.AlicePc, Preset("Binoculars"));
        await SenseAsync(w, w.AlicePc, new EffectVisionDto { DarkvisionMeters = 18 }, "Darkvision");
        await TurnAsync(w, w.AliceToken, 90);

        var view = await ViewAsync(w, Alice);

        Assert.IsTrue(view.Fog!.IsLitNow(13.75, 5.25), "10.25 m east by darkvision (to 12 m in the fog)");
        Assert.IsFalse(view.Fog.IsLitNow(18.75, 5.25), "15.25 m east in the dark: the binoculars don't take darkvision farther");
        Assert.IsFalse(Names(view).Contains("Guard"), "nor see the guard 25 m off in the dark");
    }

    [TestMethod]
    public async Task SceneView_OverlappingConesInDimFog_CellsAgreeWithWhoIsShown()
    {
        var w = await SetupAsync(0.5);
        await VisibilityAsync(w, 20);
        // Binoculars reach 30 m in the fog; a narrow light-gathering glass makes dim bright: together, dim things to 30 m
        await SenseAsync(w, w.AlicePc, Preset("Binoculars"));
        await SenseAsync(w, w.AlicePc, new EffectVisionDto { FarSightMagnification = 2, FarSightAngle = 10, FarSightFogReach = 1, FarSightGathersLight = true }, "Night glass");
        await TurnAsync(w, w.AliceToken, 90);

        var view = await ViewAsync(w, Alice);

        Assert.IsTrue(Names(view).Contains("Guard"), "25 m off in both cones");
        Assert.IsTrue(view.Fog!.IsLitNow(27.25, 5.25), "and the cells where he stands are seen too");
        Assert.IsFalse(view.Fog.IsLitNow(27.25, 0.25), "25.3 m off at 12° (only the binoculars'): dim, 18 m");
    }

    [TestMethod]
    public async Task GetSurroundingsAsync_NpcWithASpyglassInFog_SeesHerOnlyTheWayHeLooks()
    {
        var w = await SetupAsync(1);
        await VisibilityAsync(w, 20);
        await SenseAsync(w, w.Guard, Preset("Spyglass"));
        var queries = Services!.GetRequiredService<NpcMapQueries>();

        var received = new List<MapUpdateMessage>();
        NpcSurroundings west, east;
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(w.TableId, received.Add))
        {
            await TurnAsync(w, w.GuardToken, 270);
            west = await queries.GetSurroundingsAsync(w.TableId, w.Guard, "Guard");
            await TurnAsync(w, w.GuardToken, 90);
            east = await queries.GetSurroundingsAsync(w.TableId, w.Guard, "Guard");
        }

        Assert.AreEqual("Alia", west.Sees.Single().Name, "looking west through the spyglass: the fog reaches 30 m");
        Assert.AreEqual(0, east.Sees.Count, "looking away: its own look is computed again");
        Assert.IsTrue(received.All(u => u.Kind == MapUpdateKind.TokenTurned), "an NPC's far sight changes no player's view: no refetch");
    }

    [TestMethod]
    public async Task MagnificationToward_NpcWithAScopeTurnedInClearAir_ReadsItsFacingNow()
    {
        var w = await SetupAsync(1);
        await SenseAsync(w, w.Guard, Preset("Scope"));
        await TurnAsync(w, w.GuardToken, 270);
        var visibility = Services!.GetRequiredService<SceneVisibility>();
        var scene = await SceneDal.GetSceneAsync(w.SceneId);
        var before = await visibility.GetNpcSightAsync(scene, await SceneDal.GetTokensAsync(w.SceneId), Start, w.Guard);

        await TurnAsync(w, w.GuardToken, 0);
        var tokens = await SceneDal.GetTokensAsync(w.SceneId);
        var after = await visibility.GetNpcSightAsync(await SceneDal.GetSceneAsync(w.SceneId), tokens, Start, w.Guard);
        var guardNow = tokens.Single(t => t.Id == w.GuardToken);
        var north = after!.Eye.Center + new MapPoint(0, -100);
        var west = after.Eye.Center + new MapPoint(-100, 0);

        Assert.AreSame(before, after, "clear air: the turn changes nothing it sees, so its look is the cached one");
        Assert.AreEqual(4, after.Eye.MagnificationToward(guardNow, north), "the scope now points north");
        Assert.AreEqual(1, after.Eye.MagnificationToward(guardNow, west), "and no longer west");
    }

    [TestMethod]
    public async Task EffectTemplates_NewDatabase_HasTheFarSightTemplates()
    {
        await SetupAsync(1);

        var templates = (await Services!.GetRequiredService<IEffectTemplateDal>().GetAllTemplatesAsync()).ToDictionary(t => t.Name);

        foreach (var name in new[] { "Binoculars", "Spyglass", "Scope", "Far sight" })
        {
            var vision = EffectVision.Of(templates[name].StateJson)!;
            var preset = EffectVision.Normalize(Preset(name));
            Assert.AreEqual((preset.FarSightMagnification, preset.FarSightAngle, preset.FarSightFogReach, preset.FarSightIgnoresFog),
                (vision.FarSightMagnification, vision.FarSightAngle, vision.FarSightFogReach, vision.FarSightIgnoresFog), name);
            Assert.IsTrue(templates[name].IsSystem, name);
        }
        Assert.AreEqual(EffectType.SpellEffect, templates["Far sight"].EffectType);
    }
}
