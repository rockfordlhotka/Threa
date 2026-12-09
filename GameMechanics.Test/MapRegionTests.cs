using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Csla;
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
/// Battle map stage 9 (design/BATTLE_MAP.md "Regions and triggers", "Built (stage 9)"): the region
/// editor on library maps and scenes, enter and leave along a move's path, stop triggers, the
/// filters (once only, PCs/NPCs only, armed), the GM's prompts (apply, ignore), automatic triggers,
/// manual firing, the end of a round inside a region, and players never being sent regions.
/// </summary>
[TestClass]
public class MapRegionTests : TestBase
{
    private const int Gm = 50, OtherGm = 51, Alice = 101, Bob = 102;
    private const double Standoff = RegionTriggers.StopStandoffMeters / 1.5; // in squares, at 1.5 m a square

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private sealed record World(Guid TableId, int MapId, int SceneId, int AlicePc, int BobPc, int Npc, int HiddenNpc, Guid AliceToken, int ProneId);

    private ISceneDal SceneDal => Services!.GetRequiredService<ISceneDal>();
    private ITableDal TableDal => Services!.GetRequiredService<ITableDal>();
    private TriggerPromptQueue Prompts => Services!.GetRequiredService<TriggerPromptQueue>();
    private TableTimeService Time => Services!.GetRequiredService<TableTimeService>();
    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();

    private void SignInAsGm(int id = Gm) => SignIn(id, Roles.GameMaster);
    private void SignInAsPlayer(int id) => SignIn(id, Roles.Player);
    private static Task Denied(Func<Task> action) => Assert.ThrowsAsync<Csla.Security.SecurityException>(action);
    private static async Task<string> RefusedAsync(Func<Task> action) =>
        (await Assert.ThrowsAsync<DataPortalException>(action)).BusinessExceptionMessage;

    /// <summary>
    /// The GM's table (Alice's and Bob's characters, a visible NPC and a hidden one) with the GM's
    /// 20 × 10 map (1.5 m squares) up, Alice's token at (2.5, 2.5), and a "Prone" effect template.
    /// Signed in as the GM.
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
            c.ActionPoints.Available = 6;
            c.Fatigue.Value = 10;
            return (await c.SaveAsync()).Id;
        }
        var alice = await NewCharacterAsync(Alice, "Alia");
        var bob = await NewCharacterAsync(Bob, "Borin");
        var npc = await NewCharacterAsync(Gm, "Goblin", npc: true);
        var hidden = await NewCharacterAsync(Gm, "Lurker", npc: true, visible: false);
        var table = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        foreach (var (id, playerId) in new[] { (alice, Alice), (bob, Bob), (npc, Gm), (hidden, Gm) })
            await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = id, PlayerId = playerId, JoinedAt = DateTime.UtcNow });
        var prone = await Services!.GetRequiredService<IEffectTemplateDal>().SaveTemplateAsync(new EffectTemplateDto
        {
            Name = "Prone", EffectType = EffectType.Condition, Description = "Down on the ground",
            DurationType = DurationType.Rounds, DefaultDurationValue = 2
        });

        SignInAsGm();
        var map = await Portal<MapEdit>().CreateAsync();
        map.Name = "Field";
        map.WidthSquares = 20;
        map.HeightSquares = 10;
        map = await map.SaveAsync();
        var sceneId = (await Portal<SceneActivator>().ExecuteAsync(table.Id, SceneActivation.FromMap, map.Id)).SceneId!.Value;
        await Portal<TokenPlacer>().ExecuteAsync(table.Id, alice, 2.5, 2.5);
        var aliceToken = (await SceneDal.GetTokensAsync(sceneId)).Single(t => t.CharacterId == alice).Id;
        return new World(table.Id, map.Id, sceneId, alice, bob, npc, hidden, aliceToken, prone.Id);
    }

    private async Task<Guid> PlaceAsync(World w, int characterId, double x, double y)
    {
        SignInAsGm();
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, characterId, x, y);
        return (await SceneDal.GetTokensAsync(w.SceneId)).Single(t => t.CharacterId == characterId).Id;
    }

    private async Task<MapRegionDto> SceneRegionAsync(World w, Guid regionId) =>
        (await SceneDal.GetSceneAsync(w.SceneId)).Document.Regions.Single(r => r.Id == regionId);

    /// <summary>
    /// A band across the map from x = 5 to x = 7 (squares) on the scene, as the GM, with
    /// <paramref name="triggers"/>; returns the region as stored.
    /// </summary>
    private async Task<MapRegionDto> BandAsync(World w, params MapRegionTriggerDto[] triggers)
    {
        SignInAsGm();
        var id = (await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionShape.Rectangle, new[] { 5.0, 0, 7, 10 }, 0.0)).RegionId;
        var region = await SceneRegionAsync(w, id);
        region.Name = "Pit trap";
        region.Triggers = [.. triggers];
        await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionJson.Serialize(region));
        return await SceneRegionAsync(w, id);
    }

    private static MapRegionTriggerDto Trigger(MapTriggerWhen when = MapTriggerWhen.TokenEnters) => new() { Id = Guid.NewGuid(), When = when };

    private async Task<TokenMover> MoveAsAliceAsync(World w, double x, double y)
    {
        SignInAsPlayer(Alice);
        return await Portal<TokenMover>().ExecuteAsync(w.TableId, w.AliceToken, x, y);
    }

    private async Task<CharacterEdit> CharacterAsync(int id)
    {
        SignInAsGm();
        return await Portal<CharacterEdit>().FetchAsync(id);
    }

    private async Task<List<string>> CollectLogAsync(Guid tableId, Func<Task> action)
    {
        var received = new List<string>();
        using (Services!.GetRequiredService<IActivityLogService>().Subscribe(tableId, m => received.Add(m.Message)))
            await action();
        return received;
    }

    private async Task<List<MapUpdateMessage>> CollectUpdatesAsync(Guid tableId, Func<Task> action)
    {
        var received = new List<MapUpdateMessage>();
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(tableId, received.Add))
            await action();
        return received;
    }

    // ----- MapRegionChanges -----

    [TestMethod]
    public void Add_Rectangle_CornersInOrder()
    {
        var doc = new MapDocumentDto();

        var region = MapRegionChanges.Add(doc, MapRegionShape.Rectangle, [7, 8, 3, 2], 0);

        Assert.AreEqual(3, region.Points[0].X);
        Assert.AreEqual(2, region.Points[0].Y);
        Assert.AreEqual(7, region.Points[1].X);
        Assert.AreEqual(8, region.Points[1].Y);
        Assert.AreEqual("Region 1", region.Name);
        var layer = doc.Layers.Single(l => l.Id == region.LayerId);
        Assert.AreEqual(MapLayerKind.Regions, layer.Kind);
        Assert.IsFalse(layer.VisibleToPlayers);
    }

    [TestMethod]
    public void Add_NoArea_Refused()
    {
        var doc = new MapDocumentDto();

        Assert.ThrowsExactly<InvalidOperationException>(() => MapRegionChanges.Add(doc, MapRegionShape.Rectangle, [2, 2, 2, 5], 0));
        Assert.ThrowsExactly<InvalidOperationException>(() => MapRegionChanges.Add(doc, MapRegionShape.Circle, [2, 2], 0));
        Assert.ThrowsExactly<InvalidOperationException>(() => MapRegionChanges.Add(doc, MapRegionShape.Polygon, [0, 0, 1, 1, 2, 2], 0));
        Assert.AreEqual(0, doc.Regions.Count);
    }

    [TestMethod]
    public void Update_KeepsFiredState_AndCleansTriggers()
    {
        var doc = new MapDocumentDto();
        var region = MapRegionChanges.Add(doc, MapRegionShape.Circle, [5, 5], 2);
        var trigger = Trigger();
        trigger.OnceOnly = true;
        region.Triggers.Add(trigger);
        trigger.Fired = true;
        var edit = MapRegionJson.Copy(region);
        edit.Triggers[0].Fired = false;
        edit.Triggers[0].Message = "  Click.  ";
        edit.Triggers[0].DoorId = Guid.NewGuid(); // not a door on this map
        edit.Triggers.Add(new MapRegionTriggerDto { When = (MapTriggerWhen)42 });

        MapRegionChanges.Update(doc, edit, isScene: true);

        Assert.IsTrue(doc.Regions[0].Triggers[0].Fired, "an edit from an old copy doesn't re-arm it");
        Assert.AreEqual("Click.", doc.Regions[0].Triggers[0].Message);
        Assert.IsNull(doc.Regions[0].Triggers[0].DoorId);
        Assert.AreNotEqual(Guid.Empty, doc.Regions[0].Triggers[1].Id);
        Assert.AreEqual(MapTriggerWhen.TokenEnters, doc.Regions[0].Triggers[1].When);
        Assert.IsTrue(MapRegionChanges.Rearm(doc, region.Id));
        Assert.IsFalse(doc.Regions[0].Triggers[0].Fired);
    }

    [TestMethod]
    public void OldDocument_TriggerWithOnlyAnId_ReadsArmedOnEntry()
    {
        var json = "{\"Regions\":[{\"Id\":\"" + Guid.NewGuid() + "\",\"Shape\":2,\"Points\":[{\"X\":1,\"Y\":1},{\"X\":3,\"Y\":3}],\"Triggers\":[{\"Id\":\"" + Guid.NewGuid() + "\"}]}]}";

        var doc = JsonSerializer.Deserialize<MapDocumentDto>(json)!;

        var trigger = doc.Regions[0].Triggers[0];
        Assert.IsTrue(trigger.Armed);
        Assert.AreEqual(MapTriggerWhen.TokenEnters, trigger.When);
        Assert.IsFalse(trigger.Automatic);
        Assert.IsFalse(RegionTriggers.HasActions(trigger));
    }

    // ----- Crossings -----

    [TestMethod]
    public void Crossings_ThroughABand_EntersThenLeaves()
    {
        var doc = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 10 } };
        MapRegionChanges.Add(doc, MapRegionShape.Rectangle, [5, 0, 7, 10], 0);

        var crossings = RegionTriggers.Crossings(doc, [(2.5, 2.5), (9.5, 2.5)]);

        Assert.AreEqual(2, crossings.Count);
        Assert.IsTrue(crossings[0].Enters);
        Assert.AreEqual(5, crossings[0].X, 1e-9);
        Assert.AreEqual(2.5 * 1.5, crossings[0].Meters, 1e-9);
        Assert.IsFalse(crossings[1].Enters);
        Assert.AreEqual(7, crossings[1].X, 1e-9);
    }

    [TestMethod]
    public void Crossings_AlongTheEdge_Nothing()
    {
        var doc = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 10 } };
        MapRegionChanges.Add(doc, MapRegionShape.Rectangle, [5, 0, 7, 10], 0);

        Assert.AreEqual(0, RegionTriggers.Crossings(doc, [(5, 1), (5, 8)]).Count);
    }

    [TestMethod]
    public void Crossings_IntoACircleAndStopping_EntersOnly()
    {
        var doc = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 10 } };
        MapRegionChanges.Add(doc, MapRegionShape.Circle, [10, 5], 2);

        var crossings = RegionTriggers.Crossings(doc, [(2.5, 5), (10, 5)]);

        Assert.AreEqual(1, crossings.Count);
        Assert.IsTrue(crossings[0].Enters);
        Assert.AreEqual(8, crossings[0].X, 1e-9);
    }

    // ----- Region editor commands -----

    [TestMethod]
    public async Task SceneRegionEditor_Gm_DrawsChangesAndDeletes()
    {
        var w = await SetupAsync();

        List<MapUpdateMessage> updates = [];
        var region = await BandAsync(w);
        updates = await CollectUpdatesAsync(w.TableId, async () =>
        {
            region.Notes = "Spikes at the bottom";
            region.Terrain = MapTerrain.Difficult;
            region.Triggers = [Trigger()];
            await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionJson.Serialize(region));
        });

        var stored = await SceneRegionAsync(w, region.Id);
        Assert.AreEqual("Spikes at the bottom", stored.Notes);
        Assert.AreEqual(MapTerrain.Difficult, stored.Terrain);
        Assert.AreEqual(1, stored.Triggers.Count);
        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.RegionsChanged));
        // The library map doesn't change
        Assert.AreEqual(0, (await Services!.GetRequiredService<IMapDal>().GetMapAsync(w.MapId)).Document.Regions.Count);

        await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, region.Id);
        Assert.AreEqual(0, (await SceneDal.GetSceneAsync(w.SceneId)).Document.Regions.Count);
    }

    [TestMethod]
    public async Task SceneRegionEditor_PlayerOrOtherGm_Denied()
    {
        var w = await SetupAsync();

        SignInAsPlayer(Alice);
        await Denied(() => Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionShape.Circle, new[] { 5.0, 5 }, 2.0));
        await Denied(() => Portal<SceneRegions>().FetchAsync(w.TableId));
        await Denied(() => Portal<TriggerFirer>().ExecuteAsync(w.TableId, Guid.NewGuid(), Guid.NewGuid()));
        await Denied(() => Portal<TriggerResolver>().ExecuteAsync(w.TableId, Guid.NewGuid(), true));
        SignInAsGm(OtherGm);
        await Denied(() => Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionShape.Circle, new[] { 5.0, 5 }, 2.0));
        Assert.AreEqual(0, (await SceneDal.GetSceneAsync(w.SceneId)).Document.Regions.Count);
    }

    [TestMethod]
    public async Task MapRegionEditor_Owner_DrawsAndChanges_OtherGmDenied()
    {
        var w = await SetupAsync();

        var id = (await Portal<MapRegionEditor>().ExecuteAsync(w.MapId, MapRegionShape.Polygon, new[] { 1.0, 1, 4, 1, 4, 4, 1, 4 }, 0.0)).RegionId;
        var regions = (await Portal<LibraryMapRegions>().FetchAsync(w.MapId)).Regions();
        var region = regions.Single(r => r.Id == id);
        region.Name = "Shrine";
        region.Triggers = [Trigger(MapTriggerWhen.Manual)];
        await Portal<MapRegionEditor>().ExecuteAsync(w.MapId, MapRegionJson.Serialize(region));

        var stored = (await Services!.GetRequiredService<IMapDal>().GetMapAsync(w.MapId)).Document.Regions.Single();
        Assert.AreEqual("Shrine", stored.Name);
        Assert.AreEqual(MapTriggerWhen.Manual, stored.Triggers.Single().When);

        SignInAsGm(OtherGm);
        await Denied(() => Portal<MapRegionEditor>().ExecuteAsync(w.MapId, id));
        await Denied(() => Portal<LibraryMapRegions>().FetchAsync(w.MapId));
    }

    [TestMethod]
    public async Task Players_NeverGetRegions()
    {
        var w = await SetupAsync();
        await BandAsync(w, Trigger());

        SignInAsPlayer(Alice);
        var view = await Portal<SceneView>().FetchAsync(w.TableId);

        Assert.IsTrue(view.HasScene);
        // Nothing in a SceneView carries regions or triggers, but the outlines of trap regions a player's
        // characters found by searching (stage 22: never a name, notes or triggers), and none were found here
        Assert.IsFalse(typeof(SceneView).GetProperties().Any(p => (p.Name.Contains("Region") && p.Name != nameof(SceneView.FoundRegions)) || p.Name.Contains("Trigger")));
        Assert.AreEqual(0, view.FoundRegions!.Count);
        CollectionAssert.AreEquivalent(new[] { "Id", "Shape", "Points", "Radius", "EqualityContract" },
            typeof(SceneFoundRegion).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Select(p => p.Name).ToArray());
        await Denied(() => Portal<SceneRegions>().FetchAsync(w.TableId));
    }

    // ----- Firing on moves -----

    [TestMethod]
    public async Task Move_ThroughARegion_FiresEnterAndLeave()
    {
        var w = await SetupAsync();
        var region = await BandAsync(w, Trigger(MapTriggerWhen.TokenEnters), Trigger(MapTriggerWhen.TokenLeaves));

        var mover = await MoveAsAliceAsync(w, 9.5, 2.5);

        Assert.AreEqual(9.5, mover.X);
        var prompts = Prompts.GetPending(w.TableId);
        Assert.AreEqual(2, prompts.Count);
        Assert.AreEqual(region.Triggers[0].Id, prompts[0].TriggerId);
        Assert.AreEqual(MapTriggerWhen.TokenEnters, prompts[0].When);
        Assert.AreEqual(MapTriggerWhen.TokenLeaves, prompts[1].When);
        StringAssert.Contains(prompts[0].Summary, "Alia entered Pit trap");
    }

    [TestMethod]
    public async Task Move_StopTrigger_StopsAtTheEdge()
    {
        var w = await SetupAsync();
        var stop = Trigger();
        stop.StopToken = true;
        await BandAsync(w, stop);

        var mover = await MoveAsAliceAsync(w, 9.5, 2.5);

        Assert.AreEqual(5 - Standoff, mover.X, 1e-6);
        Assert.AreEqual(2.5, mover.Y, 1e-6);
        Assert.AreEqual(RegionMessages.Stopped, mover.BlockedReason);
        Assert.AreEqual(5 - Standoff, (await SceneDal.GetTokenAsync(w.AliceToken))!.X, 1e-6);
        StringAssert.Contains(Prompts.GetPending(w.TableId).Single().Summary, "stopped at the edge");
    }

    [TestMethod]
    public async Task Move_StopTriggerInCombat_MetersOnlyTheWayToTheEdge()
    {
        var w = await SetupAsync();
        Assert.IsTrue((await Time.StartCombatAsync(w.TableId)).Changed);
        var stop = Trigger();
        stop.StopToken = true;
        await BandAsync(w, stop);

        // 10.5 m would be past free positioning; stopped at the edge it is 3.7 m
        var mover = await MoveAsAliceAsync(w, 9.5, 2.5);

        Assert.IsTrue(mover.Moved, mover.Refusal);
        Assert.AreEqual((5 - Standoff - 2.5) * 1.5, mover.MovedThisRound, 1e-6);
    }

    [TestMethod]
    public async Task Move_ByTheGm_FiresButIsNotStopped()
    {
        var w = await SetupAsync();
        var stop = Trigger();
        stop.StopToken = true;
        await BandAsync(w, stop);

        SignInAsGm();
        var mover = await Portal<TokenMover>().ExecuteAsync(w.TableId, w.AliceToken, 9.5, 2.5);

        Assert.AreEqual(9.5, mover.X);
        Assert.AreEqual(1, Prompts.GetPending(w.TableId).Count);
    }

    [TestMethod]
    public async Task Move_OnceOnly_FiresOnce()
    {
        var w = await SetupAsync();
        var once = Trigger();
        once.OnceOnly = true;
        once.Automatic = true;
        once.Message = "A tile clicks.";
        var region = await BandAsync(w, once);

        var log = await CollectLogAsync(w.TableId, async () =>
        {
            await MoveAsAliceAsync(w, 6, 2.5);
            await MoveAsAliceAsync(w, 2.5, 2.5);
            await MoveAsAliceAsync(w, 6, 2.5);
        });

        Assert.AreEqual(1, log.Count(m => m == "A tile clicks."));
        Assert.IsTrue((await SceneRegionAsync(w, region.Id)).Triggers.Single().Fired);

        // Re-armed by the GM, it fires again
        SignInAsGm();
        await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, region.Id, true);
        log = await CollectLogAsync(w.TableId, async () =>
        {
            await MoveAsAliceAsync(w, 2.5, 2.5);
            await MoveAsAliceAsync(w, 6, 2.5);
        });
        Assert.AreEqual(1, log.Count(m => m == "A tile clicks."));
    }

    [TestMethod]
    [DataRow(MapTriggerWho.PcsOnly, false)]
    [DataRow(MapTriggerWho.NpcsOnly, true)]
    [DataRow(MapTriggerWho.Anyone, true)]
    public async Task Move_WhoFilter_NpcFiresOnlyWhenMeant(MapTriggerWho who, bool fires)
    {
        var w = await SetupAsync();
        var trigger = Trigger();
        trigger.Who = who;
        await BandAsync(w, trigger);
        var goblin = await PlaceAsync(w, w.Npc, 2.5, 6.5);

        SignInAsGm();
        await Portal<TokenMover>().ExecuteAsync(w.TableId, goblin, 6.0, 6.5);

        Assert.AreEqual(fires ? 1 : 0, Prompts.GetPending(w.TableId).Count);
    }

    [TestMethod]
    public async Task Move_PcsOnly_PlayerCharacterFires_NpcsOnly_DoesNot()
    {
        var w = await SetupAsync();
        var pcs = Trigger();
        pcs.Who = MapTriggerWho.PcsOnly;
        var npcs = Trigger();
        npcs.Who = MapTriggerWho.NpcsOnly;
        await BandAsync(w, pcs, npcs);

        await MoveAsAliceAsync(w, 6, 2.5);

        Assert.AreEqual(pcs.Id, Prompts.GetPending(w.TableId).Single().TriggerId);
    }

    [TestMethod]
    public async Task Move_Disarmed_DoesNotFire_ButTheGmCanFireItByHand()
    {
        var w = await SetupAsync();
        var trigger = Trigger();
        trigger.Armed = false;
        trigger.StopToken = true;
        trigger.EffectTemplateId = w.ProneId;
        trigger.EffectName = "Prone";
        var region = await BandAsync(w, trigger);

        var mover = await MoveAsAliceAsync(w, 6, 2.5);

        Assert.AreEqual(6, mover.X);
        Assert.AreEqual(0, Prompts.GetPending(w.TableId).Count);

        SignInAsGm();
        var fired = await Portal<TriggerFirer>().ExecuteAsync(w.TableId, region.Id, region.Triggers[0].Id);
        StringAssert.Contains(fired.Done, "put Prone on Alia");
        Assert.IsTrue((await CharacterAsync(w.AlicePc)).Effects.Any(e => e.Name == "Prone"));
    }

    // ----- Prompts -----

    [TestMethod]
    public async Task Prompt_Apply_RunsTheActions()
    {
        var w = await SetupAsync();
        var trap = Trigger();
        trap.StopToken = true;
        trap.EffectTemplateId = w.ProneId;
        trap.EffectName = "Prone";
        trap.Message = "You fall!";
        trap.MessageTo = MapTriggerMessageTo.Player;
        trap.GmNote = "2d6 falling damage";
        await BandAsync(w, trap);
        await MoveAsAliceAsync(w, 9.5, 2.5);
        var prompt = Prompts.GetPending(w.TableId).Single();
        CollectionAssert.Contains(prompt.Actions.ToList(), "put Prone on Alia");
        Assert.AreEqual("2d6 falling damage", prompt.GmNote);
        Assert.IsFalse((await CharacterAsync(w.AlicePc)).Effects.Any(e => e.Name == "Prone"), "nothing until the GM applies it");

        SignInAsGm();
        TriggerResolver? resolver = null;
        var updates = await CollectUpdatesAsync(w.TableId, async () =>
            resolver = await Portal<TriggerResolver>().ExecuteAsync(w.TableId, prompt.Id, true));

        StringAssert.Contains(resolver!.Done, "put Prone on Alia");
        var effect = (await CharacterAsync(w.AlicePc)).Effects.Single(e => e.Name == "Prone");
        // The GM's effect command path: the template's type and duration, from the GM
        Assert.AreEqual(EffectType.Condition, effect.EffectType);
        Assert.AreEqual("GM", effect.Source);
        Assert.AreEqual(2 * GameRules.SecondsPerRound, effect.ExpiresAtEpochSeconds - effect.CreatedAtEpochSeconds);
        var message = updates.Single(u => u.Kind == MapUpdateKind.TriggerMessage);
        Assert.AreEqual("You fall!", message.Text);
        Assert.AreEqual(w.AliceToken, message.TokenId);
        Assert.AreEqual(0, Prompts.GetPending(w.TableId).Count);
        Assert.AreEqual(TriggerResolver.PromptGone, await RefusedAsync(() => Portal<TriggerResolver>().ExecuteAsync(w.TableId, prompt.Id, true)));
    }

    [TestMethod]
    public async Task Prompt_Ignore_DoesNothing()
    {
        var w = await SetupAsync();
        var trap = Trigger();
        trap.EffectTemplateId = w.ProneId;
        trap.EffectName = "Prone";
        await BandAsync(w, trap);
        await MoveAsAliceAsync(w, 6, 2.5);
        var prompt = Prompts.GetPending(w.TableId).Single();

        SignInAsGm();
        var resolver = await Portal<TriggerResolver>().ExecuteAsync(w.TableId, prompt.Id, false);

        Assert.AreEqual(string.Empty, resolver.Done);
        Assert.AreEqual(0, Prompts.GetPending(w.TableId).Count);
        Assert.IsFalse((await CharacterAsync(w.AlicePc)).Effects.Any(e => e.Name == "Prone"));
    }

    [TestMethod]
    public async Task Prompt_SameTriggerAndToken_WaitsOnce()
    {
        var w = await SetupAsync();
        await BandAsync(w, Trigger());

        await MoveAsAliceAsync(w, 6, 2.5);
        await MoveAsAliceAsync(w, 2.5, 2.5);
        await MoveAsAliceAsync(w, 6, 2.5);

        Assert.AreEqual(1, Prompts.GetPending(w.TableId).Count);
    }

    // ----- Automatic -----

    [TestMethod]
    public async Task Automatic_AppliesAtOnce_AndLogs()
    {
        var w = await SetupAsync();
        var trap = Trigger();
        trap.Automatic = true;
        trap.EffectTemplateId = w.ProneId;
        trap.EffectName = "Prone";
        await BandAsync(w, trap);

        var log = await CollectLogAsync(w.TableId, () => MoveAsAliceAsync(w, 6, 2.5));

        Assert.IsTrue((await CharacterAsync(w.AlicePc)).Effects.Any(e => e.Name == "Prone"));
        // The table reads what it saw happen; the GM's panel gets the whole of it, as a notice
        CollectionAssert.Contains(log, "Alia sets something off: Prone on Alia.");
        var notice = Prompts.GetPending(w.TableId).Single();
        Assert.IsTrue(notice.IsNotice);
        StringAssert.Contains(notice.Summary, "Alia entered Pit trap (automatic)");
        CollectionAssert.Contains(notice.Actions.ToList(), "put Prone on Alia");
        SignInAsGm();
        await Portal<TriggerResolver>().ExecuteAsync(w.TableId, notice.Id, true);
        Assert.AreEqual(1, (await CharacterAsync(w.AlicePc)).Effects.Count(e => e.Name == "Prone"), "dismissing a notice applies nothing again");
        Assert.AreEqual(0, Prompts.GetPending(w.TableId).Count);
    }

    [TestMethod]
    public async Task Automatic_TemplateNamesAMapEffect_PlaysAtTheTokenOnceApplied()
    {
        // Stage 25 (design/BATTLE_MAP.md "Built (stage 25)"): the template's map effect at the character's token
        var w = await SetupAsync();
        var templates = Services!.GetRequiredService<IEffectTemplateDal>();
        var prone = (await templates.GetTemplateAsync(w.ProneId))!;
        prone.MapEffect = "impact";
        prone.MapEffectColor = "#ff0000";
        await templates.SaveTemplateAsync(prone);
        var trap = Trigger();
        trap.Automatic = true;
        trap.EffectTemplateId = w.ProneId;
        trap.EffectName = "Prone";
        await BandAsync(w, trap);
        var received = new List<MapEffectMessage>();
        using var _ = Services!.GetRequiredService<IMapEffectService>().Subscribe(w.TableId, m => { lock (received) received.Add(m); });

        await MoveAsAliceAsync(w, 6, 2.5);

        Assert.IsTrue((await CharacterAsync(w.AlicePc)).Effects.Any(e => e.Name == "Prone"));
        var played = received.Single();
        Assert.AreEqual(("impact", "#ff0000"), (played.Effect, played.Color));
        Assert.AreEqual(w.AliceToken, played.From!.TokenId, "At Alia's token, seen only by who sees it");
        var token = (await SceneDal.GetTokensAsync(w.SceneId)).Single(t => t.Id == w.AliceToken);
        Assert.AreEqual((token.X, token.Y), (played.From.X, played.From.Y), "Where the token stands once moved");
    }

    [TestMethod]
    public async Task Log_NeverNamesTheRegion_NorAPlayersMessage()
    {
        var w = await SetupAsync();
        var auto = Trigger();
        auto.Automatic = true;
        auto.Message = "Only you hear the whisper.";
        auto.MessageTo = MapTriggerMessageTo.Player;
        auto.EffectTemplateId = w.ProneId;
        auto.EffectName = "Prone";
        var confirm = Trigger(MapTriggerWhen.TokenLeaves);
        confirm.EffectTemplateId = w.ProneId;
        confirm.EffectName = "Prone";
        var region = await BandAsync(w, auto, confirm);

        var log = await CollectLogAsync(w.TableId, async () =>
        {
            await MoveAsAliceAsync(w, 6, 2.5);   // the automatic one
            await MoveAsAliceAsync(w, 9.5, 2.5); // the GM-confirmed one, on leaving
            SignInAsGm();
            var prompt = Prompts.GetPending(w.TableId).Single(p => !p.IsNotice);
            await Portal<TriggerResolver>().ExecuteAsync(w.TableId, prompt.Id, true);
            await PlaceAsync(w, w.BobPc, 6.5, 6.5);
            await Portal<TriggerFirer>().ExecuteAsync(w.TableId, region.Id, auto.Id);
        });

        Assert.IsFalse(log.Any(m => m.Contains("Pit trap")), string.Join(" | ", log));
        Assert.IsFalse(log.Any(m => m.Contains("whisper")), string.Join(" | ", log));
        CollectionAssert.Contains(log, "Alia sets something off: Prone on Alia.");
        CollectionAssert.Contains(log, "Something happens: Prone on Borin.");
        // The GM's notice has the whole of it
        StringAssert.Contains(string.Join(" | ", Prompts.GetPending(w.TableId).SelectMany(p => p.Actions)), "told Alia's player \"Only you hear the whisper.\"");
    }

    [TestMethod]
    public void Delete_ClearsMovesToTheDeletedRegion()
    {
        var doc = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 10 } };
        var landing = MapRegionChanges.Add(doc, MapRegionShape.Circle, [15, 5], 1);
        var pit = MapRegionChanges.Add(doc, MapRegionShape.Rectangle, [5, 0, 7, 10], 0);
        pit.Triggers.Add(new MapRegionTriggerDto { Id = Guid.NewGuid(), MoveToRegionId = landing.Id });

        Assert.IsTrue(MapRegionChanges.Delete(doc, landing.Id));

        Assert.IsNull(doc.Regions.Single().Triggers.Single().MoveToRegionId);
    }

    [TestMethod]
    public async Task Automatic_HiddenNpc_AsksTheGmInstead()
    {
        var w = await SetupAsync();
        var trap = Trigger();
        trap.Automatic = true;
        trap.Message = "Something screams.";
        await BandAsync(w, trap);
        var lurker = await PlaceAsync(w, w.HiddenNpc, 2.5, 6.5);

        SignInAsGm();
        var log = await CollectLogAsync(w.TableId, () => Portal<TokenMover>().ExecuteAsync(w.TableId, lurker, 6.0, 6.5));

        Assert.AreEqual(0, log.Count);
        StringAssert.Contains(Prompts.GetPending(w.TableId).Single().Summary, "players don't see");
    }

    [TestMethod]
    public async Task Automatic_DoorLayerAndMove()
    {
        var w = await SetupAsync();
        SignInAsGm();
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 12.0, 0, 12, 1 }, WallKind.Door);
        var scene = await SceneDal.GetSceneAsync(w.SceneId);
        var door = scene.Document.Walls.Single().Id;
        // A revealed overlay (stage 6: only overlay and object layers are revealed and hidden)
        var background = (await Portal<SceneLayerEditor>().ExecuteAsync(w.TableId, w.SceneId, MapLayerChange.AddLayer(MapLayerKind.Overlay, "Roof"))).Id;
        await Portal<LayerRevealer>().ExecuteAsync(w.TableId, background, true);
        // The landing spot: a circle around (15.5, 7.5)
        var landing = (await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionShape.Circle, new[] { 15.5, 7.5 }, 1.0)).RegionId;
        var trap = Trigger();
        trap.Automatic = true;
        trap.DoorId = door;
        trap.DoorState = MapDoorState.Open;
        trap.HideLayerId = background;
        trap.MoveToRegionId = landing;
        await BandAsync(w, trap);

        await MoveAsAliceAsync(w, 6, 2.5);

        scene = await SceneDal.GetSceneAsync(w.SceneId);
        Assert.AreEqual(MapDoorState.Open, scene.Document.Walls.Single().DoorState);
        Assert.IsFalse(scene.Document.Layers.Single(l => l.Id == background).VisibleToPlayers);
        var token = (await SceneDal.GetTokenAsync(w.AliceToken))!;
        Assert.AreEqual(15.5, token.X, 1e-9);
        Assert.AreEqual(7.5, token.Y, 1e-9);
    }

    // ----- Round end -----

    [TestMethod]
    public async Task RoundEnd_TokenInside_Fires()
    {
        var w = await SetupAsync();
        var trigger = Trigger(MapTriggerWhen.TokenEndsRoundInside);
        await BandAsync(w, trigger);
        await PlaceAsync(w, w.BobPc, 15.5, 2.5); // outside

        await Time.AdvanceRoundsAsync(w.TableId);
        Assert.AreEqual(0, Prompts.GetPending(w.TableId).Count, "nobody inside yet");

        await MoveAsAliceAsync(w, 6, 2.5);
        Assert.AreEqual(0, Prompts.GetPending(w.TableId).Count, "entering isn't ending the round inside");
        SignInAsGm();
        await Time.AdvanceRoundsAsync(w.TableId);

        var prompt = Prompts.GetPending(w.TableId).Single();
        CollectionAssert.AreEqual(new[] { w.AliceToken }, prompt.TokenIds.ToArray());
        Assert.AreEqual(MapTriggerWhen.TokenEndsRoundInside, prompt.When);
        StringAssert.Contains(prompt.Summary, "Alia ended the round in Pit trap");
    }
    [TestMethod]
    public async Task RoundEnd_AutomaticEffect_CharacterClockStaysWithTheTable()
    {
        var w = await SetupAsync();
        var trigger = Trigger(MapTriggerWhen.TokenEndsRoundInside);
        trigger.Automatic = true;
        trigger.EffectTemplateId = w.ProneId;
        trigger.EffectName = "Prone";
        await BandAsync(w, trigger);
        await MoveAsAliceAsync(w, 6, 2.5);

        SignInAsGm();
        await Time.AdvanceRoundsAsync(w.TableId);

        var table = await TableDal.GetTableAsync(w.TableId);
        var alia = await CharacterAsync(w.AlicePc);
        var prone = alia.Effects.Single(e => e.Name == "Prone");
        Assert.AreEqual(CharacterChronicle.TableTime(table), alia.CurrentGameTimeSeconds, "the trigger's effect doesn't put the character a round ahead");
        Assert.AreEqual(CharacterChronicle.TableTime(table), prone.CreatedAtEpochSeconds, "the effect starts at the table's time");
    }

    // ----- Second review -----

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Log_TokenThePartyDoesntSee_IsNotNamed(bool behindAWall)
    {
        var w = await SetupAsync();
        SignInAsGm();
        if (behindAWall)
            await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 10.0, 0, 10, 10 }, WallKind.Wall);
        var goblin = await PlaceAsync(w, w.Npc, 12.5, 6.5);
        var id = (await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionShape.Rectangle, new[] { 14.0, 0, 16, 10 }, 0.0)).RegionId;
        var region = await SceneRegionAsync(w, id);
        var trigger = Trigger();
        trigger.Automatic = true;
        trigger.EffectTemplateId = w.ProneId;
        trigger.EffectName = "Prone";
        region.Triggers = [trigger];
        await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionJson.Serialize(region));

        SignInAsGm();
        var log = await CollectLogAsync(w.TableId, () => Portal<TokenMover>().ExecuteAsync(w.TableId, goblin, 15.0, 6.5));

        Assert.IsTrue((await CharacterAsync(w.Npc)).Effects.Any(e => e.Name == "Prone"));
        if (behindAWall)
            Assert.IsFalse(log.Any(m => m.Contains("Goblin")), string.Join(" | ", log));
        else
            CollectionAssert.Contains(log, "Goblin sets something off: Prone on Goblin.");
        CollectionAssert.Contains(Prompts.GetPending(w.TableId).Single().Actions.ToList(), "put Prone on Goblin");
    }

    [TestMethod]
    public async Task RoundEnd_ThreeTokensInside_OneFiringSceneWidePartsOnce()
    {
        var w = await SetupAsync();
        var trigger = Trigger(MapTriggerWhen.TokenEndsRoundInside);
        trigger.Automatic = true;
        trigger.Message = "The floor shakes.";
        trigger.EffectTemplateId = w.ProneId;
        trigger.EffectName = "Prone";
        var confirm = Trigger(MapTriggerWhen.TokenEndsRoundInside);
        confirm.GmNote = "Everyone inside: Dodge check";
        await BandAsync(w, trigger, confirm);
        await PlaceAsync(w, w.BobPc, 6.5, 3.5);
        await PlaceAsync(w, w.Npc, 5.5, 6.5);
        await MoveAsAliceAsync(w, 5.5, 1.5);

        SignInAsGm();
        var log = await CollectLogAsync(w.TableId, () => Time.AdvanceRoundsAsync(w.TableId));

        Assert.AreEqual(1, log.Count(m => m == "The floor shakes."), string.Join(" | ", log));
        foreach (var id in new[] { w.AlicePc, w.BobPc, w.Npc })
            Assert.AreEqual(1, (await CharacterAsync(id)).Effects.Count(e => e.Name == "Prone"));
        var pending = Prompts.GetPending(w.TableId);
        Assert.AreEqual(1, pending.Count(p => p.IsNotice), "one notice for the automatic trigger's firing");
        var prompt = pending.Single(p => !p.IsNotice);
        Assert.AreEqual(3, prompt.TokenIds.Count, "one prompt for the three tokens");
    }

    [TestMethod]
    public async Task Notices_OfOneTrigger_AreMerged()
    {
        var w = await SetupAsync();
        var trigger = Trigger();
        trigger.Automatic = true;
        trigger.Message = "Click.";
        await BandAsync(w, trigger);

        await MoveAsAliceAsync(w, 6, 2.5);
        await MoveAsAliceAsync(w, 2.5, 2.5);
        await MoveAsAliceAsync(w, 6, 2.5);

        var notice = Prompts.GetPending(w.TableId).Single();
        Assert.IsTrue(notice.IsNotice);
        Assert.AreEqual(2, notice.Times);
        Assert.AreEqual(2, notice.Actions.Count);
    }

    [TestMethod]
    public async Task Prompts_GoWhenTheMapIsTakenDownOrTheSceneDeleted()
    {
        var w = await SetupAsync();
        await BandAsync(w, Trigger());
        await MoveAsAliceAsync(w, 6, 2.5);
        Assert.AreEqual(1, Prompts.GetPending(w.TableId).Count);

        SignInAsGm();
        await Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.None, 0);
        Assert.AreEqual(0, Prompts.GetPending(w.TableId).Count);

        await Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.Scene, w.SceneId);
        await MoveAsAliceAsync(w, 2.5, 2.5);
        await MoveAsAliceAsync(w, 6, 2.5);
        Assert.AreEqual(1, Prompts.GetPending(w.TableId).Count);
        SignInAsGm();
        await Portal<SceneDeleter>().ExecuteAsync(w.TableId, w.SceneId);
        Assert.AreEqual(0, Prompts.GetPending(w.TableId).Count);
    }

    [TestMethod]
    public async Task Move_SpendingAOnceOnlyTrigger_TellsTheGmsRegionViews()
    {
        var w = await SetupAsync();
        var once = Trigger();
        once.OnceOnly = true;
        await BandAsync(w, once);

        var updates = await CollectUpdatesAsync(w.TableId, () => MoveAsAliceAsync(w, 6, 2.5));

        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.RegionsChanged));
    }

    [TestMethod]
    public void Middle_ConcavePolygon_IsInsideIt()
    {
        // A C: its centroid falls in the gap
        var region = new MapRegionDto
        {
            Shape = MapRegionShape.Polygon,
            Points = [new() { X = 0, Y = 0 }, new() { X = 6, Y = 0 }, new() { X = 6, Y = 1 }, new() { X = 1, Y = 1 },
                new() { X = 1, Y = 5 }, new() { X = 6, Y = 5 }, new() { X = 6, Y = 6 }, new() { X = 0, Y = 6 }]
        };
        var doc = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 10, HeightSquares = 10 }, Regions = [region] };

        var (x, y) = RegionTriggers.Middle(region);

        Assert.IsTrue(RegionTriggers.Inside(doc, region, x, y), $"({x}, {y})");
    }
}