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
using GameMechanics.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Battle map stage 14 (design/BATTLE_MAP.md "Carried lights: items and effects"): an effect's light
/// (<see cref="EffectState.Light"/>, meters) on its character's token, aimed by the token's facing;
/// item lights through toggleable item effects (equipped only); hidden carriers' glow; fuel.
/// </summary>
[TestClass]
public class MapCarriedLightTests : TestBase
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
    private ICharacterItemDal ItemDal => Services!.GetRequiredService<ICharacterItemDal>();
    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();

    private void SignInAsGm() => SignIn(Gm, Roles.GameMaster);
    private void SignInAsPlayer(int id) => SignIn(id, Roles.Player);

    /// <summary>
    /// The GM's table (game time <see cref="Start"/>) with Alice's character and a guard, the GM's 20 × 10
    /// map (1.5 m squares) up at it in the dark, Alia at (2.5, 5.5) and the guard 3 squares (4.5 m) east
    /// of her at (5.5, 5.5): too far to see without light. Signed in as the GM.
    /// </summary>
    private async Task<World> SetupAsync(double metersPerSquare = 1.5)
    {
        InitServices(seedData: false);
        var portal = Portal<CharacterEdit>();
        async Task<int> NewCharacterAsync(int playerId, string name, bool npc = false)
        {
            var c = portal.Create(playerId);
            c.Name = name;
            c.IsNpc = npc;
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
        scene.Document.AmbientLight = 0;
        scene.Document.Grid.MetersPerSquare = metersPerSquare;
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
            SignInAsPlayer(id);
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

    private static string StateWith(EffectLightDto light) => new EffectState { Light = light }.Serialize();

    private static EffectLightDto Torchlight => new() { BrightMeters = 3, DimMeters = 6, Color = "#FFB45A", Flicker = true };

    /// <summary>A glowing effect on a character, from the GM's effect form (an hour).</summary>
    private Task GlowAsync(World w, int characterId, EffectLightDto light, string name = "Glowing") =>
        Portal<EffectSetter>().ExecuteAsync(w.TableId, characterId, (Guid?)null, EffectType.SpellEffect, name, "", StateWith(light), (long?)3600, true);

    private static ItemEffectDefinition LightToggle(EffectLightDto light, int apCost = 0) => new()
    {
        Name = "Lit", EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.WhileEquipped,
        IsToggleable = true, ToggleApCost = apCost, IsActive = true,
        BehaviorState = new ItemEffectState { Light = light }.Serialize()
    };

    /// <summary>A light item in <paramref name="characterId"/>'s inventory (not equipped).</summary>
    private async Task<CharacterItem> GiveAsync(int characterId, string name, ItemType type, int? burnSeconds, EffectLightDto light,
        int stack = 1, int apCost = 0)
    {
        var template = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = name, ItemType = type, EquipmentSlot = EquipmentSlot.MainHand, IsActive = true, IsStackable = stack > 1,
            MaxStackSize = Math.Max(1, stack), BurnSeconds = burnSeconds, Effects = [LightToggle(light, apCost)]
        });
        return await ItemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = characterId, StackSize = stack
        });
    }

    private Task EquipAsync(int characterId, Guid itemId, bool on = true) =>
        Services!.GetRequiredService<EquipmentService>().ChangeAsync(characterId,
            new EquipmentRequest(on ? EquipmentChangeKind.Equip : EquipmentChangeKind.Unequip, itemId), inCombat: false);

    private async Task<long> TableTimeAsync(World w) => (await Portal<TableEdit>().FetchAsync(w.TableId)).CurrentTimeSeconds;

    private async Task<ActivationOutcome> SwitchAsync(World w, int characterId, Guid itemId, bool on) =>
        await Services!.GetRequiredService<ItemActivationService>().ChangeAsync(characterId,
            new ActivationRequest(on ? ActivationKind.Activate : ActivationKind.Deactivate, itemId), tableTimeSeconds: await TableTimeAsync(w));

    private Task<CharacterEdit> FetchAsync(int characterId) => Portal<CharacterEdit>().FetchAsync(characterId);

    // ----- One light shape: meters to squares, facing -----

    [TestMethod]
    [DataRow(1.5, 2.0, 4.0)]
    [DataRow(2.0, 1.5, 3.0)]
    [DataRow(3.0, 1.0, 2.0)]
    public void ToMapLight_MetersOnTheMapsScale_ConvertedToSquares(double metersPerSquare, double bright, double dim)
    {
        var token = new SceneTokenDto { Id = Guid.NewGuid(), Kind = SceneTokenKind.Character, X = 4.5, Y = 3.5, Rotation = 90 };

        var light = CarriedLights.ToMapLight(token, Torchlight, metersPerSquare);
        var doc = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 20, MetersPerSquare = metersPerSquare } };
        token.Character = new SceneTokenCharacterDto { Lights = [Torchlight] };
        var geometry = CarriedLights.For(doc, token).Single();

        Assert.AreEqual((bright, dim), (light.BrightRadius, light.DimRadius), "6 m of dim light is 4 squares of 1.5 m");
        Assert.AreEqual((4.5, 3.5), (light.Position.X, light.Position.Y), "centered on the token");
        Assert.AreEqual(3.0, geometry.BrightRadius, 1e-9, "the geometry is in meters again");
        Assert.AreEqual(6.0, geometry.DimRadius, 1e-9);
        Assert.AreEqual((4.5 * metersPerSquare, 3.5 * metersPerSquare), (geometry.Position.X, geometry.Position.Y));
        Assert.IsTrue(geometry.Flicker && geometry.BlockedByWalls);
    }

    [TestMethod]
    [DataRow(90.0, 0.0, 0.0)]
    [DataRow(0.0, 0.0, 270.0)]
    [DataRow(90.0, 180.0, 180.0)]
    [DataRow(270.0, 90.0, 270.0)]
    [DataRow(270.0, 0.0, 180.0)]
    public void For_ConeCarriedByAToken_PointsTheWayItFacesTurnedByItsDirection(double facing, double direction, double geometryDegrees)
    {
        var doc = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 20, MetersPerSquare = 1 } };
        var token = new SceneTokenDto
        {
            Id = Guid.NewGuid(), Kind = SceneTokenKind.Character, X = 10, Y = 10, Rotation = facing,
            Character = new SceneTokenCharacterDto { Lights = [new EffectLightDto { BrightMeters = 4, DimMeters = 6, Angle = 60, Direction = direction }] }
        };

        var light = CarriedLights.For(doc, token).Single();
        var field = new MapLightField(0, [light], []);
        var ahead = new MapPoint(10, 10) + MapPoint.FromDegrees(geometryDegrees, 3);
        var behind = new MapPoint(10, 10) - MapPoint.FromDegrees(geometryDegrees, 3);

        Assert.AreEqual(MapFacing.ConeDirection(facing, direction), light.RotationDegrees, 1e-9);
        Assert.AreEqual(geometryDegrees, light.RotationDegrees, 1e-9);
        Assert.AreEqual(LightLevel.Bright, field.LevelAt(ahead), "where the cone points");
        Assert.AreEqual(LightLevel.Dark, field.LevelAt(behind), "behind the cone");
    }

    [TestMethod]
    public void For_ObjectTokenOrCharacterGone_CarriesNoLight()
    {
        var doc = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 20 } };
        var lit = new SceneTokenCharacterDto { Lights = [Torchlight, new EffectLightDto()] };

        Assert.AreEqual(1, CarriedLights.For(doc, new SceneTokenDto { Kind = SceneTokenKind.Character, Character = lit }).Count(), "a light with no radius lights nothing");
        Assert.AreEqual(0, CarriedLights.For(doc, new SceneTokenDto { Kind = SceneTokenKind.Character }).Count(), "its character is gone");
        Assert.AreEqual(0, CarriedLights.For(doc, new SceneTokenDto { Kind = SceneTokenKind.Object, Character = lit }).Count());
        Assert.IsTrue(CarriedLights.Any(new SceneTokenDto { Kind = SceneTokenKind.Character, Character = lit }));
    }

    // ----- The effect's light -----

    [TestMethod]
    public async Task EffectForm_Light_StoredAndReadBackWithTheOtherKeysKept()
    {
        InitServices(seedData: false);
        var form = new EffectForm
        {
            Name = "Glowing", EffectType = EffectType.SpellEffect, ASModifier = 1, BaseState = "{\"BehaviorTags\":[\"magic\"]}",
            Light = new EffectLightDto { BrightMeters = 4, DimMeters = 2, Color = "nope", Angle = 0, Direction = -90 }
        };

        var state = form.BehaviorState();
        var light = EffectLights.Of(state)!;
        var dal = Services!.GetRequiredService<IEffectTemplateDal>();
        var saved = await dal.SaveTemplateAsync(form.ToTemplateDto());
        var reread = EffectForm.FromTemplate(Portal<EffectTemplate>().Fetch((await dal.GetTemplateAsync(saved.Id))!));

        StringAssert.Contains(state, "\"BehaviorTags\"", "the behavior's own keys stay");
        Assert.AreEqual((4.0, 4.0), (light.BrightMeters, light.DimMeters), "dim is at least bright");
        Assert.AreEqual((EffectLights.DefaultColor, 360.0, 270.0), (light.Color, light.Angle, light.Direction));
        Assert.AreEqual(4.0, reread.Light!.BrightMeters);
        Assert.AreEqual(1, reread.ASModifier);

        form.Light = null;
        Assert.IsNull(EffectLights.Of(form.BehaviorState()), "the light taken off");
    }

    [TestMethod]
    public void ItemEffectState_Light_UnderTheKeyEveryEffectKindUses()
    {
        var state = new ItemEffectState { Light = Torchlight, BonusDamage = 0 }.Serialize();

        Assert.AreEqual(6.0, EffectLights.Of(state)!.DimMeters);
        Assert.AreEqual(6.0, EffectState.Deserialize(state).Light!.DimMeters);
        var templateKind = EffectLights.With("{\"ASModifier\":2}", Torchlight)!;
        Assert.AreEqual(2, EffectState.Deserialize(templateKind).ASModifier, "another kind's state keeps its own keys");
        Assert.IsNull(EffectLights.With(EffectLights.With(null, Torchlight), null), "nothing left");
        Assert.IsNull(EffectLights.Of("not json"));
    }

    [TestMethod]
    public void ItemEffectSummary_LightToggle_SaysWhatItGives()
    {
        var torch = LightToggle(Torchlight, apCost: 1);

        var text = ItemEffectSummary.WhatItDoes(torch.Trigger, torch.Name, torch.EffectType, null, torch.BehaviorState, false, true, 1);

        Assert.AreEqual("light 3/6 m, flickers · switchable (1 AP)", text);
    }

    // ----- A character token's lights on the map -----

    [TestMethod]
    public async Task SceneView_GlowingEffectOnAPlayerToken_LightsTheDarkScene()
    {
        var w = await SetupAsync();
        var dark = await ViewAsync(w, Alice);
        Assert.IsFalse(Names(dark).Contains("Guard"), "4.5 m away in the dark");
        Assert.AreEqual(0, dark.Lights!.Count);

        var updates = await CollectUpdatesAsync(w.TableId, () => GlowAsync(w, w.AlicePc, Torchlight));

        var lit = await ViewAsync(w, Alice);
        CollectionAssert.AreEqual(new[] { "Alia", "Guard" }, Names(lit), "her light reaches the guard");
        var glow = lit.Lights!.Single();
        Assert.AreEqual((2.5, 5.5, 2.0, 4.0), (glow.X, glow.Y, glow.BrightRadius, glow.DimRadius), "in squares, on her token");
        Assert.IsTrue(glow.Flicker);
        Assert.IsTrue(lit.Fog!.IsLitNow(4.25, 5.25));
        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.VisionChanged), "her light changed: the views relight");
    }

    [TestMethod]
    public async Task TokenTurner_ConeCarriedByTheToken_LightFollowsTheFacing()
    {
        var w = await SetupAsync();
        await Portal<TokenTurner>().ExecuteAsync(w.TableId, w.AliceToken, 90.0);
        await GlowAsync(w, w.AlicePc, new EffectLightDto { BrightMeters = 12, DimMeters = 24, Angle = 45 }, "Flashlight");
        Assert.IsTrue(Names(await ViewAsync(w, Alice)).Contains("Guard"), "facing east, at the guard");

        var updates = await CollectUpdatesAsync(w.TableId, () => Portal<TokenTurner>().ExecuteAsync(w.TableId, w.AliceToken, 270.0));

        var west = await ViewAsync(w, Alice);
        Assert.IsFalse(west.Tokens!.Any(t => t.Name == "Guard"), "facing west: the guard is in the dark behind her");
        Assert.AreEqual(180.0, west.Lights!.Single().RotationDegrees, 1e-9, "the glow points west");
        Assert.AreEqual(MapUpdateKind.TokensChanged, updates.Single().Kind, "a lit token's turn relights every view");
    }

    [TestMethod]
    public async Task SceneDal_TokensCharacter_OnlyActiveLightsNotExpiredByItsClock()
    {
        var w = await SetupAsync();
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await characterDal.GetCharacterAsync(w.AlicePc);
        CharacterEffect Effect(string state, bool active = true, long? expires = null) => new()
        {
            Id = Guid.NewGuid(), CharacterId = w.AlicePc, Name = "e", EffectType = EffectType.SpellEffect, IsActive = active,
            CustomProperties = state, CreatedAtEpochSeconds = Start, ExpiresAtEpochSeconds = expires
        };
        dto.Effects.Add(Effect(StateWith(new EffectLightDto { BrightMeters = 1, DimMeters = 2 })));
        dto.Effects.Add(Effect(StateWith(Torchlight), active: false));
        dto.Effects.Add(Effect(StateWith(Torchlight), expires: Start));
        dto.Effects.Add(Effect(StateWith(new EffectLightDto { BrightMeters = 5, DimMeters = 5 }), expires: Start + 60));
        dto.Effects.Add(Effect("not json"));
        dto.Effects.Add(Effect("{\"Light\":\"a string\"}"));
        dto.Effects.Add(Effect("{\"ASModifier\":2}"));
        await characterDal.SaveCharacterAsync(dto);

        var token = await SceneDal.GetTokenAsync(w.AliceToken);

        CollectionAssert.AreEqual(new[] { 2.0, 5.0 }, token!.Character!.Lights.Select(l => l.DimMeters).Order().ToArray());
        Assert.AreEqual(0, (await SceneDal.GetTokenAsync(w.GuardToken))!.Character!.Lights.Count);
    }

    // ----- Item lights: equipped and switched on -----

    [TestMethod]
    public async Task ItemActivation_TorchEquippedLitAndUnequipped_RelightsEachTime()
    {
        var w = await SetupAsync();
        var torch = await GiveAsync(w.AlicePc, "Torch", ItemType.Consumable, 3600, Torchlight, apCost: 1);

        await EquipAsync(w.AlicePc, torch.Id);
        Assert.IsFalse(Names(await ViewAsync(w, Alice)).Contains("Guard"), "equipping doesn't light it");

        var lighting = await CollectUpdatesAsync(w.TableId, async () =>
        {
            var outcome = await SwitchAsync(w, w.AlicePc, torch.Id, on: true);
            StringAssert.Contains(outcome.Message, "1 h of burn time");
        });
        Assert.IsTrue(lighting.Any(u => u.Kind == MapUpdateKind.VisionChanged));
        Assert.IsTrue(Names(await ViewAsync(w, Alice)).Contains("Guard"), "lit");
        Assert.AreEqual(5, (await FetchAsync(w.AlicePc)).ActionPoints.Available, "lighting it costs its ToggleApCost");

        await SwitchAsync(w, w.AlicePc, torch.Id, on: false);
        Assert.IsFalse(Names(await ViewAsync(w, Alice)).Contains("Guard"), "put out");

        await SwitchAsync(w, w.AlicePc, torch.Id, on: true);
        var unequipping = await CollectUpdatesAsync(w.TableId, () => EquipAsync(w.AlicePc, torch.Id, on: false));
        Assert.IsTrue(unequipping.Any(u => u.Kind == MapUpdateKind.VisionChanged));
        Assert.IsFalse(Names(await ViewAsync(w, Alice)).Contains("Guard"), "unequipping ends its light");
        Assert.IsFalse((await FetchAsync(w.AlicePc)).Effects.Any(e => e.SourceItemId == torch.Id));
    }

    [TestMethod]
    [DataRow(ItemType.Consumable, EquipmentSlot.MainHand, true, true)]
    [DataRow(ItemType.Tool, EquipmentSlot.Waist, true, true)]
    [DataRow(ItemType.Tool, EquipmentSlot.None, true, false)]
    [DataRow(ItemType.Tool, EquipmentSlot.MainHand, false, false)]
    [DataRow(ItemType.Weapon, EquipmentSlot.MainHand, false, true)]
    public void IsEquippable_LightOfAnyType_EquippableInItsSlot(ItemType type, EquipmentSlot slot, bool light, bool expected)
    {
        var template = new ItemTemplate { ItemType = type, EquipmentSlot = slot, Effects = light ? [LightToggle(Torchlight)] : [] };

        Assert.AreEqual(expected, EquipmentRules.IsEquippable(template));
    }

    [TestMethod]
    public async Task ItemActivation_NotEquipped_RefusedAndNothingLit()
    {
        var w = await SetupAsync();
        var lantern = await GiveAsync(w.AlicePc, "Lantern", ItemType.Miscellaneous, 7200, Torchlight);

        var refusal = await Services!.GetRequiredService<ItemActivationService>().RefusalAsync(
            await FetchAsync(w.AlicePc), new ActivationRequest(ActivationKind.Activate, lantern.Id));

        StringAssert.Contains(refusal, "isn't equipped");
    }

    // ----- Hidden carriers -----

    [TestMethod]
    public async Task SceneView_HiddenNpcCarriesALantern_PlayerGetsTheGlowNeverTheToken()
    {
        var w = await SetupAsync();
        await Portal<NpcVisibilitySetter>().ExecuteAsync(w.TableId, w.Guard, false);
        Assert.IsFalse((await ViewAsync(w, Alice)).Fog!.IsLitNow(4.25, 5.25));

        await GlowAsync(w, w.Guard, new EffectLightDto { BrightMeters = 4.5, DimMeters = 9 }, "Lantern");

        var view = await ViewAsync(w, Alice);
        CollectionAssert.AreEqual(new[] { "Alia" }, Names(view), "the hidden guard isn't sent");
        var glow = view.Lights!.Single();
        Assert.AreEqual((5.5, 5.5), (glow.X, glow.Y), "its glow is");
        Assert.IsTrue(view.Fog!.IsLitNow(4.25, 5.25), "and what it lights between them");
        Assert.IsFalse(view.Fog.LastSeen.Any(), "no marker for a token never shown");
    }

    [TestMethod]
    public async Task SceneView_ObjectLightHiddenByTheGmOrOnAHiddenLayer_LightsOnlyWhenItsLayerIsInPlay()
    {
        var w = await SetupAsync();
        var hidden = (await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, new ObjectTokenSpec
        {
            Name = "Brazier", X = 5.5, Y = 4.5, Hidden = true, LightBrightRadius = 2, LightDimRadius = 3
        })).TokenId;

        var byTheGm = await ViewAsync(w, Alice);
        Assert.IsFalse(byTheGm.Tokens!.Any(t => t.Id == hidden), "the object isn't sent");
        Assert.AreEqual(1, byTheGm.Lights!.Count, "hidden by the GM, it still lights");
        Assert.IsTrue(Names(byTheGm).Contains("Guard"));

        var layer = (await Portal<SceneLayerEditor>().ExecuteAsync(w.TableId, w.SceneId, MapLayerChange.AddLayer(MapLayerKind.Objects, "Later"))).Id;
        var spec = ObjectTokenSpec.From((await ViewAsync(w)).Tokens!.Single(t => t.Id == hidden));
        spec.LayerId = layer;
        await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, spec);

        var outOfPlay = await ViewAsync(w, Alice);
        Assert.AreEqual(0, outOfPlay.Lights!.Count, "a layer out of play lights nothing");
        Assert.IsFalse(Names(outOfPlay).Contains("Guard"));
    }

    // ----- NPC sight uses the same light -----

    [TestMethod]
    public async Task GetNpcSightAsync_PlayerCarriesALight_NpcSeesHer()
    {
        var w = await SetupAsync();
        using var scope = Services!.CreateScope();
        var visibility = scope.ServiceProvider.GetRequiredService<SceneVisibility>();
        async Task<bool> GuardSeesAliceAsync() =>
            (await visibility.GetNpcSightAsync(await SceneDal.GetSceneAsync(w.SceneId), await SceneDal.GetTokensAsync(w.SceneId), Start, w.Guard))!
                .Eye.Sees.Contains(w.AliceToken);

        Assert.IsFalse(await GuardSeesAliceAsync(), "she is in the dark");

        await GlowAsync(w, w.AlicePc, Torchlight, "Torch");

        Assert.IsTrue(await GuardSeesAliceAsync(), "her torch shows her to the guard");
    }

    // ----- Fuel -----

    [TestMethod]
    public async Task AdvanceTimeAsync_LanternRunsOut_LightGoesOutAndItIsEmpty()
    {
        var w = await SetupAsync();
        var lantern = await GiveAsync(w.AlicePc, "Lantern", ItemType.Miscellaneous, 120, Torchlight);
        await EquipAsync(w.AlicePc, lantern.Id);
        await SwitchAsync(w, w.AlicePc, lantern.Id, on: true);
        var lit = ItemFuel.LitEffect((await FetchAsync(w.AlicePc)).Effects, lantern.Id)!;
        Assert.AreEqual(120, lit.ExpiresAtEpochSeconds - lit.CreatedAtEpochSeconds, "it lasts as long as its fuel");

        var result = await Services!.GetRequiredService<TableTimeService>().AdvanceTimeAsync(w.TableId, 600);

        Assert.IsFalse((await FetchAsync(w.AlicePc)).Effects.Any(e => e.SourceItemId == lantern.Id), "it went out");
        Assert.AreEqual(0, (await ItemDal.GetItemAsync(lantern.Id)).BurnSeconds, "empty");
        Assert.IsTrue(result.Advancement!.ItemChanges.Contains("Alia's Lantern ran out"));
        Assert.IsTrue(result.Log.Contains("Alia's Lantern ran out"), "in the table's log");
        Assert.IsFalse(Names(await ViewAsync(w, Alice)).Contains("Guard"));
        var refusal = await Services!.GetRequiredService<ItemActivationService>().RefusalAsync(
            await FetchAsync(w.AlicePc), new ActivationRequest(ActivationKind.Activate, lantern.Id));
        StringAssert.Contains(refusal, "is empty");
    }

    [TestMethod]
    [DataRow(1, 0)]
    [DataRow(3, 2)]
    public async Task AdvanceTimeAsync_TorchBurnsOut_UsedUpOneFromItsStack(int stack, int left)
    {
        var w = await SetupAsync();
        var torch = await GiveAsync(w.AlicePc, "Torch", ItemType.Consumable, 60, Torchlight, stack: stack);
        await EquipAsync(w.AlicePc, torch.Id);
        await SwitchAsync(w, w.AlicePc, torch.Id, on: true);

        var result = await Services!.GetRequiredService<TableTimeService>().AdvanceRoundsAsync(w.TableId, 21);

        Assert.IsTrue(result.Advancement!.ItemChanges.Contains("Alia's Torch burned out"));
        var items = await ItemDal.GetCharacterItemsAsync(w.AlicePc);
        if (left == 0)
        {
            Assert.IsFalse(items.Any(i => i.Id == torch.Id), "the last torch is gone");
        }
        else
        {
            var rest = items.Single(i => i.Id == torch.Id);
            Assert.AreEqual(left, rest.StackSize);
            Assert.IsNull(rest.BurnSeconds, "the next one is a full torch");
        }
    }

    [TestMethod]
    public async Task ItemActivation_PutOutAfterAMinute_WritesBackWhatIsLeft()
    {
        var w = await SetupAsync();
        var lantern = await GiveAsync(w.AlicePc, "Lantern", ItemType.Miscellaneous, 600, Torchlight);
        await EquipAsync(w.AlicePc, lantern.Id);
        await SwitchAsync(w, w.AlicePc, lantern.Id, on: true);

        await Services!.GetRequiredService<TableTimeService>().AdvanceRoundsAsync(w.TableId, 20);
        Assert.AreEqual(540, ItemFuel.Remaining(await ItemDal.GetItemAsync(lantern.Id),
            (await ItemDal.GetItemAsync(lantern.Id)).Template, await FetchAsync(w.AlicePc)), "a minute burned while lit");
        await SwitchAsync(w, w.AlicePc, lantern.Id, on: false);

        Assert.AreEqual(540, (await ItemDal.GetItemAsync(lantern.Id)).BurnSeconds);
        await SwitchAsync(w, w.AlicePc, lantern.Id, on: true);
        var relit = ItemFuel.LitEffect((await FetchAsync(w.AlicePc)).Effects, lantern.Id)!;
        Assert.AreEqual(540, relit.ExpiresAtEpochSeconds - relit.CreatedAtEpochSeconds, "lit again, it lasts what was left");
    }

    [TestMethod]
    public async Task ItemPoolSetter_FuelEmptyLanternRefilledAndALitOneShortened_LastsWhatTheGmSet()
    {
        var w = await SetupAsync();
        var lantern = await GiveAsync(w.AlicePc, "Lantern", ItemType.Miscellaneous, 600, Torchlight);
        await ItemDal.SetPoolLevelAsync(lantern.Id, ItemPoolKinds.Fuel, new ItemPoolLevel { Current = 0 });
        await EquipAsync(w.AlicePc, lantern.Id);

        await Portal<ItemPoolSetter>().ExecuteAsync(w.TableId, w.AlicePc, lantern.Id, ItemPoolKinds.Fuel, 900);
        Assert.AreEqual(900, (await ItemDal.GetItemAsync(lantern.Id)).BurnSeconds, "refilled (more than a full one: the GM's call)");
        await SwitchAsync(w, w.AlicePc, lantern.Id, on: true);

        await Portal<ItemPoolSetter>().ExecuteAsync(w.TableId, w.AlicePc, lantern.Id, ItemPoolKinds.Fuel, 30);
        var lit = ItemFuel.LitEffect((await FetchAsync(w.AlicePc)).Effects, lantern.Id)!;
        Assert.AreEqual(Start + 30, lit.ExpiresAtEpochSeconds, "lit: it lasts that long from now");

        await Portal<ItemPoolSetter>().ExecuteAsync(w.TableId, w.AlicePc, lantern.Id, ItemPoolKinds.Fuel, 0);
        Assert.IsNull(ItemFuel.LitEffect((await FetchAsync(w.AlicePc)).Effects, lantern.Id), "0 puts it out");
        Assert.AreEqual(0, (await ItemDal.GetItemAsync(lantern.Id)).BurnSeconds);
    }

    [TestMethod]
    public async Task ItemPoolSetter_FuelItemThatDoesNotBurn_Refused()
    {
        var w = await SetupAsync();
        var ring = await GiveAsync(w.AlicePc, "Glow ring", ItemType.Jewelry, null, Torchlight);

        var refusal = await Assert.ThrowsAsync<DataPortalException>(() => Portal<ItemPoolSetter>().ExecuteAsync(w.TableId, w.AlicePc, ring.Id, ItemPoolKinds.Fuel, 60));

        StringAssert.Contains(refusal.BusinessExceptionMessage, "doesn't burn out");
    }

    // ----- Review round 1 -----

    [TestMethod]
    [DataRow(true, true)]
    [DataRow(false, false)]
    public async Task GivesLightWhenEquipped_ConsumableTemplate_OnlyWithAWornLight(bool light, bool expected)
    {
        InitServices(seedData: false);
        var saved = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Torch", ItemType = ItemType.Consumable, IsActive = true,
            Effects = light ? [LightToggle(Torchlight)] : [new ItemEffectDefinition { Name = "Smoky", EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.WhileEquipped, IsActive = true }]
        });

        var template = await Portal<ItemTemplateEdit>().FetchAsync(saved.Id);

        Assert.AreEqual(expected, template.GivesLightWhenEquipped, "the editor offers a light its slots");
    }

    [TestMethod]
    public async Task BurnMinutes_MoreThanTheMost_BrokenAndNeverOverflows()
    {
        InitServices(seedData: false);
        var template = await Portal<ItemTemplateEdit>().CreateAsync();
        template.Name = "Lantern";

        template.BurnMinutes = int.MaxValue;

        Assert.IsFalse(template.IsValid, "past the most burn time");
        template.BurnMinutes = ItemFuel.MaxBurnMinutes;
        Assert.IsFalse(template.BrokenRulesCollection.Any(r => r.Description.Contains("must be 0 to")), "the most is allowed");
        Assert.IsTrue(ItemFuel.MaxBurnSeconds > 0, "the most, in seconds, fits an int");
    }

    [TestMethod]
    [DataRow(EffectType.Buff)]
    [DataRow(EffectType.Poison)]
    [DataRow(EffectType.Drug)]
    [DataRow(EffectType.Wound)]
    public void OnTick_EffectKindThatRewritesItsState_KeepsTheLight(EffectType kind)
    {
        InitServices(seedData: false);
        var character = Portal<CharacterEdit>().Create(Alice);
        string state = kind switch
        {
            EffectType.Buff => new SpellBuffState
            {
                BuffName = "Witchfire", TotalDurationRounds = 10,
                Modifiers = [new BuffModifier { Type = BuffModifierType.AbilityScoreGlobal, Value = 1 }]
            }.Serialize(),
            EffectType.Poison => new PoisonState().Serialize(),
            EffectType.Drug => new DrugState().Serialize(),
            _ => new WoundState { SeriousWounds = 1 }.Serialize()
        };
        var effect = Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            kind, "Glowing thing", kind == EffectType.Wound ? "Torso" : null, (int?)10, EffectLights.With(state, Torchlight));
        character.Effects.AddEffect(effect);
        var before = effect.BehaviorState;

        effect.Behavior.OnTick(effect, character);

        Assert.AreEqual(6.0, EffectLights.Of(effect.BehaviorState)!.DimMeters, $"the light outlives the tick ({before} -> {effect.BehaviorState})");
    }

    [TestMethod]
    public async Task LitEffect_OnUseLightFromAFuelItem_NotTheFuelLight()
    {
        var w = await SetupAsync();
        var template = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Lantern", ItemType = ItemType.Tool, EquipmentSlot = EquipmentSlot.MainHand, IsActive = true, BurnSeconds = 600,
            Effects =
            [
                LightToggle(Torchlight),
                new ItemEffectDefinition
                {
                    Name = "Flare", EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.OnUse, IsActive = true, DurationRounds = 2,
                    BehaviorState = new ItemEffectState { Light = new EffectLightDto { BrightMeters = 9, DimMeters = 18 } }.Serialize()
                }
            ]
        });
        var lantern = await ItemDal.AddItemAsync(new CharacterItem { Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = w.AlicePc });
        await EquipAsync(w.AlicePc, lantern.Id);

        await Services!.GetRequiredService<ItemActivationService>().ChangeAsync(w.AlicePc, new ActivationRequest(ActivationKind.Use, lantern.Id),
            tableTimeSeconds: await TableTimeAsync(w));
        var flared = await FetchAsync(w.AlicePc);
        Assert.IsTrue(flared.Effects.Any(e => e.Name == "Flare" && e.SourceItemId == lantern.Id), "the flare is a timed light from the lantern");
        Assert.IsNull(ItemFuel.LitEffect(flared.Effects, lantern.Id), "but not its fuel light");

        var result = await Services!.GetRequiredService<TableTimeService>().AdvanceRoundsAsync(w.TableId, 5);

        Assert.IsFalse((await FetchAsync(w.AlicePc)).Effects.Any(e => e.Name == "Flare"), "the flare ran its course");
        Assert.IsNull((await ItemDal.GetItemAsync(lantern.Id)).BurnSeconds, "the lantern's oil is untouched");
        Assert.AreEqual(0, result.Advancement!.ItemChanges.Count);
    }

    [TestMethod]
    public async Task AdvanceRoundsAsync_LastTorchWithAPossessionEffectBurnsOut_ItsOtherEffectsGoWithIt()
    {
        var w = await SetupAsync();
        var saved = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Torch", ItemType = ItemType.Consumable, EquipmentSlot = EquipmentSlot.MainHand, IsActive = true, BurnSeconds = 30,
            Effects =
            [
                LightToggle(Torchlight),
                new ItemEffectDefinition { Name = "Smoky", EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.WhilePossessed, IsActive = true }
            ]
        });
        var character = await FetchAsync(w.AlicePc);
        var added = await Services!.GetRequiredService<ItemManagementService>().AddItemToInventoryAsync(character,
            new CharacterItem { Id = Guid.NewGuid(), ItemTemplateId = saved.Id, OwnerCharacterId = w.AlicePc });
        character = await character.SaveAsync();
        var torch = added.Item!;
        await EquipAsync(w.AlicePc, torch.Id);
        await SwitchAsync(w, w.AlicePc, torch.Id, on: true);
        Assert.IsTrue((await FetchAsync(w.AlicePc)).Effects.Any(e => e.Name == "Smoky"));

        await Services!.GetRequiredService<TableTimeService>().AdvanceRoundsAsync(w.TableId, 11);

        Assert.IsFalse((await ItemDal.GetCharacterItemsAsync(w.AlicePc)).Any(i => i.Id == torch.Id), "burnt away");
        Assert.IsFalse((await FetchAsync(w.AlicePc)).Effects.Any(e => e.SourceItemId == torch.Id), "nothing it gave is left behind");
    }

    [TestMethod]
    [DataRow(2, 1)]
    [DataRow(1, 0)]
    public async Task ItemPoolSetter_FuelUnlitTorchSetToZero_OneUsedUpAsWhenItBurnsOut(int stack, int left)
    {
        var w = await SetupAsync();
        var torch = await GiveAsync(w.AlicePc, "Torch", ItemType.Consumable, 3600, Torchlight, stack: stack);
        await ItemDal.SetPoolLevelAsync(torch.Id, ItemPoolKinds.Fuel, new ItemPoolLevel { Current = 1200 });

        await Portal<ItemPoolSetter>().ExecuteAsync(w.TableId, w.AlicePc, torch.Id, ItemPoolKinds.Fuel, 0);

        var items = await ItemDal.GetCharacterItemsAsync(w.AlicePc);
        if (left == 0)
        {
            Assert.IsFalse(items.Any(i => i.Id == torch.Id), "the last one is used up");
        }
        else
        {
            var rest = items.Single(i => i.Id == torch.Id);
            Assert.AreEqual((left, (int?)null), (rest.StackSize, rest.BurnSeconds), "one used up, the next full: not 0 on the whole stack");
        }
    }

    [TestMethod]
    public async Task ItemPoolSetter_FuelMoreThanTheMostBurnTime_Refused()
    {
        var w = await SetupAsync();
        var lantern = await GiveAsync(w.AlicePc, "Lantern", ItemType.Tool, 600, Torchlight);

        var refusal = await Assert.ThrowsAsync<DataPortalException>(() => Portal<ItemPoolSetter>().ExecuteAsync(w.TableId, w.AlicePc, lantern.Id, ItemPoolKinds.Fuel, ItemFuel.MaxBurnSeconds + 1));

        StringAssert.Contains(refusal.BusinessExceptionMessage, "at most");
        Assert.IsNull((await ItemDal.GetItemAsync(lantern.Id)).BurnSeconds);
    }

    [TestMethod]
    public async Task AfterCommit_ActionThrows_UnitCommitsAndTheOthersRun()
    {
        await SetupAsync();
        var db = Services!.GetRequiredService<Threa.Dal.Sqlite.SqliteDatabase>();
        var ran = new List<string>();

        await db.RunAsync(async () =>
        {
            db.AfterCommit(() => throw new InvalidOperationException("publish failed"));
            db.AfterCommit(() => ran.Add("second"));
            await ItemDal.GetCharacterItemsAsync(1);
            Assert.AreEqual(0, ran.Count, "not before the commit");
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.RunAsync(() =>
        {
            db.AfterCommit(() => ran.Add("rolled back"));
            throw new InvalidOperationException("the work failed");
        }));

        CollectionAssert.AreEqual(new[] { "second" }, ran, "a failing action neither fails the unit nor stops the rest; a rolled-back unit's never run");
    }

    // ----- Review round 2 -----

    [TestMethod]
    public async Task WriteBackFuelAsync_LitTorchHandedToAnother_OnlyItsTimeLeftWrittenBack()
    {
        var w = await SetupAsync();
        var torch = await GiveAsync(w.AlicePc, "Torch", ItemType.Consumable, 3600, Torchlight);
        await EquipAsync(w.AlicePc, torch.Id);
        await SwitchAsync(w, w.AlicePc, torch.Id, on: true);
        var items = Services!.GetRequiredService<ItemManagementService>();
        var alice = await FetchAsync(w.AlicePc);
        var guard = await FetchAsync(w.Guard);

        var handed = await items.TransferItemAsync(alice, guard, torch.Id);
        alice = await alice.SaveAsync();
        guard = await guard.SaveAsync();

        Assert.IsTrue(handed.Success, handed.ErrorMessage);
        var stored = await ItemDal.GetItemAsync(torch.Id);
        Assert.AreEqual((w.Guard, 3600), (stored.OwnerCharacterId, stored.BurnSeconds ?? -1), "the guard's now, with the time it had left");
        Assert.IsNull(ItemFuel.LitEffect(alice.Effects, torch.Id), "out on Alice");
    }

    [TestMethod]
    public async Task AdvanceRoundsAsync_LitTorchNowSomeoneElses_NeverBurntOutThroughTheOldOwner()
    {
        var w = await SetupAsync();
        var torch = await GiveAsync(w.AlicePc, "Torch", ItemType.Consumable, 30, Torchlight);
        await EquipAsync(w.AlicePc, torch.Id);
        await SwitchAsync(w, w.AlicePc, torch.Id, on: true);
        // The guard has it now (her light is still on her, as stored)
        var stored = await ItemDal.GetItemAsync(torch.Id);
        stored.OwnerCharacterId = w.Guard;
        await ItemDal.UpdateItemAsync(stored);

        var result = await Services!.GetRequiredService<TableTimeService>().AdvanceRoundsAsync(w.TableId, 11);

        Assert.IsNull(ItemFuel.LitEffect((await FetchAsync(w.AlicePc)).Effects, torch.Id), "her light ran out");
        var torchNow = (await ItemDal.GetCharacterItemsAsync(w.Guard)).SingleOrDefault(i => i.Id == torch.Id);
        Assert.IsNotNull(torchNow, "not used up through Alice's save");
        Assert.AreEqual(0, torchNow.BurnSeconds, "only the time it had left");
        Assert.IsFalse(result.Advancement!.ItemChanges.Any(c => c.Contains("burned out")));
    }

    private async Task<ItemTemplateEdit> TemplateEditAsync(int? burnSeconds, params ItemEffectDefinition[] effects)
    {
        var saved = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Lantern", ItemType = ItemType.Tool, EquipmentSlot = EquipmentSlot.MainHand, IsActive = true,
            BurnSeconds = burnSeconds, Effects = [.. effects]
        });
        return await Portal<ItemTemplateEdit>().FetchAsync(saved.Id);
    }

    [TestMethod]
    [DataRow(true, true, true)]
    [DataRow(true, false, false)]
    [DataRow(false, false, false)]
    public async Task BurnMinutes_WithOrWithoutASwitchableLight_ValidOnlyWithOne(bool light, bool switchable, bool valid)
    {
        InitServices(seedData: false);
        var effect = LightToggle(Torchlight);
        effect.IsToggleable = switchable;
        var template = await TemplateEditAsync(null, light ? [effect] : []);

        template.BurnMinutes = 60;

        Assert.AreEqual(valid, template.BrokenRulesCollection.All(r => r.Property != nameof(ItemTemplateEdit.BurnMinutes)),
            "a burn time burns only while a switchable light is lit");
    }

    [TestMethod]
    public async Task Update_UnrelatedEditOfA90SecondBurnTime_KeepsTheSeconds()
    {
        InitServices(seedData: false);
        var dal = Services!.GetRequiredService<IItemTemplateDal>();
        var template = await TemplateEditAsync(90, LightToggle(Torchlight));
        Assert.AreEqual(2, template.BurnMinutes, "shown rounded up");

        template.Name = "Old lantern";
        template = await template.SaveAsync();
        Assert.AreEqual(90, (await dal.GetTemplateAsync(template.Id)).BurnSeconds, "not grown to 120 s");

        template.BurnMinutes = 3;
        template = await template.SaveAsync();
        Assert.AreEqual(180, (await dal.GetTemplateAsync(template.Id)).BurnSeconds, "the GM's minutes once changed");
    }

    [TestMethod]
    public async Task EffectTemplates_NewDatabase_HasTheGlowingTemplateWithALight()
    {
        await SetupAsync();

        var glowing = (await Services!.GetRequiredService<IEffectTemplateDal>().GetAllTemplatesAsync()).Single(t => t.Name == "Glowing");

        Assert.IsTrue(glowing.IsSystem);
        Assert.AreEqual(EffectType.SpellEffect, glowing.EffectType);
        Assert.AreEqual(6.0, EffectLights.Of(glowing.StateJson)!.DimMeters);
    }
}
