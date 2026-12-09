using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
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
/// Battle map stage 23 (design/BATTLE_MAP.md "Built (stage 23)"; Rocky 2026-12-08, question 34): the GM's
/// per-scene switch that shows players the whole map. No fog, every token the GM hasn't hidden, players
/// with no token too; the rules (attacks, refusals, NPCs' sight) still go by each character's own sight.
/// </summary>
[TestClass]
public class MapPlayersSeeAllTests : TestBase
{
    private const int Gm = 50, Alice = 101, Bob = 102;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private sealed record World(Guid TableId, int SceneId, int AlicePc, int BobPc, int Guard, int HiddenNpc);

    private ISceneDal SceneDal => Services!.GetRequiredService<ISceneDal>();
    private ITableDal TableDal => Services!.GetRequiredService<ITableDal>();
    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();

    private void SignInAsGm() => SignIn(Gm, Roles.GameMaster);
    private void SignInAsPlayer(int id) => SignIn(id, Roles.Player);

    /// <summary>
    /// The GM's table with Alice's and Bob's characters, a guard players may see and a hidden NPC; a 20 × 10
    /// scene up, split by a wall down x = 6 with a closed door (y 5 to 6); Alia west of it, the guard and the
    /// hidden NPC east, a hidden trap and a crate east too. Bob has no token. Per-character vision. Signed in as the GM.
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
        var guard = await NewCharacterAsync(Gm, "Guard", npc: true);
        var hidden = await NewCharacterAsync(Gm, "Lurker", npc: true, visible: false);
        var table = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        foreach (var (id, playerId) in new[] { (alice, Alice), (bob, Bob), (guard, Gm), (hidden, Gm) })
            await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = id, PlayerId = playerId, JoinedAt = DateTime.UtcNow });

        SignInAsGm();
        var map = await Portal<MapEdit>().CreateAsync();
        map.Name = "Keep";
        map.WidthSquares = 20;
        map.HeightSquares = 10;
        map = await map.SaveAsync();
        var sceneId = (await Portal<SceneActivator>().ExecuteAsync(table.Id, SceneActivation.FromMap, map.Id)).SceneId!.Value;
        await Portal<SceneWallEditor>().ExecuteAsync(table.Id, sceneId, new[] { 6.0, 0, 6, 5 }, WallKind.Wall);
        await Portal<SceneWallEditor>().ExecuteAsync(table.Id, sceneId, new[] { 6.0, 5, 6, 6 }, WallKind.Door);
        await Portal<SceneWallEditor>().ExecuteAsync(table.Id, sceneId, new[] { 6.0, 6, 6, 10 }, WallKind.Wall);
        // A second door far off, out of her sight
        await Portal<SceneWallEditor>().ExecuteAsync(table.Id, sceneId, new[] { 14.0, 0, 14, 10 }, WallKind.Door);
        await Portal<VisionModeSetter>().ExecuteAsync(table.Id, SceneVisionMode.PerCharacter);
        await Portal<TokenPlacer>().ExecuteAsync(table.Id, alice, 2.5, 5.5);
        await Portal<TokenPlacer>().ExecuteAsync(table.Id, guard, 9.5, 5.5);
        await Portal<TokenPlacer>().ExecuteAsync(table.Id, hidden, 10.5, 5.5);
        await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = sceneId, Kind = SceneTokenKind.Object, Name = "Trap", Hidden = true, X = 11.5, Y = 5.5 });
        await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = sceneId, Kind = SceneTokenKind.Object, Name = "Crate", X = 12.5, Y = 4.5 });
        return new World(table.Id, sceneId, alice, bob, guard, hidden);
    }

    private async Task<SceneView> ViewAsync(World w, int? player = null, int? viewAs = null)
    {
        if (player is { } id)
            SignInAsPlayer(id);
        else
            SignInAsGm();
        try
        {
            return viewAs is { } asWho ? await Portal<SceneView>().FetchAsync(w.TableId, asWho) : await Portal<SceneView>().FetchAsync(w.TableId);
        }
        finally
        {
            SignInAsGm();
        }
    }

    private static string[] Names(SceneView view) => view.Tokens!.Select(t => t.Name!).Order().ToArray();

    private Task ShowWholeMapAsync(World w, bool on = true) => Portal<PlayersSeeAllSetter>().ExecuteAsync(w.TableId, on);

    // ----- The switch -----

    [TestMethod]
    public async Task PlayersSeeAll_NewScene_Off()
    {
        var w = await SetupAsync();

        Assert.IsFalse((await SceneDal.GetSceneAsync(w.SceneId)).PlayersSeeAll);
        Assert.IsFalse((await ViewAsync(w, Alice)).PlayersSeeAll);
        CollectionAssert.AreEqual(new[] { "Alia" }, Names(await ViewAsync(w, Alice)), "her own sight: the wall hides the rest");
    }

    [TestMethod]
    public async Task PlayersSeeAllSetter_Gm_SetsItAndTheMapsFetchAgain()
    {
        var w = await SetupAsync();
        var updates = new List<MapUpdateMessage>();

        PlayersSeeAllSetter result;
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(w.TableId, updates.Add))
            result = await Portal<PlayersSeeAllSetter>().ExecuteAsync(w.TableId, true);

        Assert.IsTrue(result.Changed);
        Assert.IsTrue((await SceneDal.GetSceneAsync(w.SceneId)).PlayersSeeAll);
        Assert.AreEqual(MapUpdateKind.VisionChanged, updates.Single().Kind);
        Assert.AreEqual(w.SceneId, updates.Single().SceneId);
    }

    [TestMethod]
    public async Task PlayersSeeAllSetter_AlreadySo_NothingPublished()
    {
        var w = await SetupAsync();
        await ShowWholeMapAsync(w);
        var updates = new List<MapUpdateMessage>();

        PlayersSeeAllSetter result;
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(w.TableId, updates.Add))
            result = await Portal<PlayersSeeAllSetter>().ExecuteAsync(w.TableId, true);

        Assert.IsFalse(result.Changed);
        Assert.AreEqual(0, updates.Count);
    }

    [TestMethod]
    public async Task PlayersSeeAllSetter_Player_Denied()
    {
        var w = await SetupAsync();
        SignInAsPlayer(Alice);

        await Assert.ThrowsAsync<Csla.Security.SecurityException>(() => Portal<PlayersSeeAllSetter>().ExecuteAsync(w.TableId, true));
    }

    [TestMethod]
    public async Task PlayersSeeAllSetter_NoSceneUp_Refused()
    {
        var w = await SetupAsync();
        await Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.None, 0);

        await Assert.ThrowsAsync<DataPortalException>(() => Portal<PlayersSeeAllSetter>().ExecuteAsync(w.TableId, true));
    }

    [TestMethod]
    public async Task PlayersSeeAll_PerScene_AnotherSceneStartsOff()
    {
        var w = await SetupAsync();
        await ShowWholeMapAsync(w);
        var map = await Portal<MapEdit>().CreateAsync();
        map.Name = "Cellar";
        map.WidthSquares = 10;
        map.HeightSquares = 10;
        map = await map.SaveAsync();

        var cellar = (await Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.FromMap, map.Id)).SceneId!.Value;

        Assert.IsFalse((await SceneDal.GetSceneAsync(cellar)).PlayersSeeAll);
        Assert.IsTrue((await SceneDal.GetSceneAsync(w.SceneId)).PlayersSeeAll, "the first scene keeps its switch");
    }

    // ----- What players are shown -----

    [TestMethod]
    public async Task SceneView_PlayersSeeAll_NoFogAndEveryTokenTheGmHasntHidden()
    {
        var w = await SetupAsync();

        await ShowWholeMapAsync(w);

        var alice = await ViewAsync(w, Alice);
        Assert.IsTrue(alice.PlayersSeeAll);
        Assert.IsNull(alice.Fog, "no fog");
        CollectionAssert.AreEqual(new[] { "Alia", "Crate", "Guard" }, Names(alice), "the guard behind the wall too; never the hidden NPC or the hidden trap");
        Assert.AreEqual(2, alice.Walls!.Count, "every door players may see, the far one too");
        Assert.IsFalse(alice.Tokens!.Single(t => t.Name == "Guard").CanMove);
        Assert.IsTrue(alice.Tokens!.Single(t => t.Name == "Alia").CanMove);
    }

    [TestMethod]
    public async Task SceneView_PlayersSeeAll_PlayerWithNoTokenSeesTheMap()
    {
        var w = await SetupAsync();
        var before = await ViewAsync(w, Bob);
        Assert.AreEqual(0, before.Tokens!.Count, "per character, and no token: nothing");

        await ShowWholeMapAsync(w);

        var bob = await ViewAsync(w, Bob);
        Assert.IsNull(bob.Fog);
        CollectionAssert.AreEqual(new[] { "Alia", "Crate", "Guard" }, Names(bob));
    }

    [TestMethod]
    public async Task SceneView_PlayersSeeAllTurnedOff_FogAgainAndWhatTheySawIsKept()
    {
        var w = await SetupAsync();
        await ShowWholeMapAsync(w);
        await ViewAsync(w, Alice);

        await ShowWholeMapAsync(w, on: false);

        var alice = await ViewAsync(w, Alice);
        Assert.IsNotNull(alice.Fog);
        CollectionAssert.AreEqual(new[] { "Alia" }, Names(alice));
        Assert.IsFalse(alice.Fog.IsExplored(9.5, 5.5), "showing the map isn't exploring it: only what she saw is explored");
        Assert.IsTrue(alice.Fog.IsExplored(2.5, 5.5));
    }

    [TestMethod]
    public async Task SceneView_PlayersSeeAll_GmsOwnViewKeepsTheTintSeeAsShowsWhatPlayersAreShown()
    {
        var w = await SetupAsync();
        await ShowWholeMapAsync(w);

        var gm = await ViewAsync(w);
        var party = await ViewAsync(w, viewAs: SceneView.ViewAsParty);
        var asAlia = await ViewAsync(w, viewAs: w.AlicePc);

        CollectionAssert.AreEqual(new[] { "Alia", "Crate", "Guard", "Lurker", "Trap" }, Names(gm), "the GM sees everything as before");
        Assert.IsTrue(gm.Fog!.Tint, "with the party's sight as a tint");
        CollectionAssert.AreEqual(new[] { "Alia", "Crate", "Guard" }, Names(party), "the party's view is what players are shown (the table screen)");
        Assert.IsNull(party.Fog);
        // Review of #328: "See as" her is what her player is shown, the whole map too
        CollectionAssert.AreEqual(Names(await ViewAsync(w, Alice)), Names(asAlia), "seeing as her is what her player is shown");
        Assert.IsNull(asAlia.Fog);
        Assert.IsTrue(asAlia.PlayersSeeAll);
    }

    // ----- Invisibility (review of #328): the token's own state, not fog -----

    private Task EffectAsync(World w, int characterId, EffectVisionDto vision, string name) =>
        Portal<EffectSetter>().ExecuteAsync(w.TableId, characterId, (Guid?)null, EffectType.SpellEffect, name, "",
            new EffectState { Vision = vision }.Serialize(), (long?)3600, true);

    [TestMethod]
    public async Task SceneView_PlayersSeeAllInvisibleNpc_NotShownUnlessAnEyeSeesInvisible()
    {
        var w = await SetupAsync();
        await ShowWholeMapAsync(w);
        await EffectAsync(w, w.Guard, new EffectVisionDto { Invisible = true }, "Invisibility");

        CollectionAssert.AreEqual(new[] { "Alia", "Crate" }, Names(await ViewAsync(w, Alice)), "invisible: not where he stands");
        CollectionAssert.AreEqual(new[] { "Alia", "Crate" }, Names(await ViewAsync(w, Bob)), "nor to a player with no token");
        CollectionAssert.AreEqual(new[] { "Alia", "Crate" }, Names(await ViewAsync(w, viewAs: SceneView.ViewAsParty)), "nor as the party");
        Assert.IsTrue(Names(await ViewAsync(w)).Contains("Guard"), "the GM sees him");

        await EffectAsync(w, w.AlicePc, new EffectVisionDto { SeeInvisible = true }, "See invisible");

        CollectionAssert.AreEqual(new[] { "Alia", "Crate", "Guard" }, Names(await ViewAsync(w, Alice)), "her eyes see invisible: shown on the whole map");
        CollectionAssert.AreEqual(new[] { "Alia", "Crate" }, Names(await ViewAsync(w, Bob)), "per character: Bob has no such eye");
    }

    // ----- Glows (review of #328): never one that shows where a token they aren't sent is -----

    private static EffectLightDto Torchlight => new() { BrightMeters = 3, DimMeters = 6, Color = "#FFB45A" };

    private Task TorchAsync(World w, int characterId) =>
        Portal<EffectSetter>().ExecuteAsync(w.TableId, characterId, (Guid?)null, EffectType.SpellEffect, "Torch", "",
            new EffectState { Light = Torchlight }.Serialize(), (long?)3600, true);

    private static bool GlowAt(SceneView view, double x, double y) =>
        view.Lights!.Any(l => Math.Abs(l.X - x) < 0.01 && Math.Abs(l.Y - y) < 0.01);

    [TestMethod]
    public async Task SceneView_PlayersSeeAll_GlowsOnlyOfTokensTheyAreSentAndTheMapsOwn()
    {
        var w = await SetupAsync();
        await ShowWholeMapAsync(w);
        // The guard (players may see him) and the hidden NPC carry torches, behind the wall from Alia (the guard
        // far enough that his light doesn't reach her side: no glow she'd be sent anyway)
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.Guard, 13.5, 8.5);
        await TorchAsync(w, w.Guard);
        await TorchAsync(w, w.HiddenNpc);
        // A lamp on the map, and a GM's marker light on a GM layer
        var gmLayer = (await Portal<SceneLayerEditor>().ExecuteAsync(w.TableId, w.SceneId, MapLayerChange.AddLayer(MapLayerKind.Gm, "Traps"))).Id;
        await Portal<SceneLightEditor>().ExecuteAsync(w.TableId, w.SceneId, MapLightChange.Add(
            new MapLightDto { Position = new MapPointDto { X = 16.5, Y = 2.5 }, BrightRadius = 1, DimRadius = 2, Color = "#FFCC66" }));
        await Portal<SceneLightEditor>().ExecuteAsync(w.TableId, w.SceneId, MapLightChange.Add(
            new MapLightDto { Position = new MapPointDto { X = 17.5, Y = 8.5 }, BrightRadius = 1, DimRadius = 2, Color = "#FF0000", LayerId = gmLayer }));

        var alice = await ViewAsync(w, Alice);
        var gm = await ViewAsync(w);

        Assert.IsTrue(GlowAt(alice, 13.5, 8.5), "the guard's torch: she is shown him");
        Assert.IsFalse(GlowAt(alice, 10.5, 5.5), "never the hidden NPC's: it would show where he is");
        Assert.IsTrue(GlowAt(alice, 16.5, 2.5), "the map's own lamp");
        Assert.IsFalse(GlowAt(alice, 17.5, 8.5), "not a light on a GM layer");
        Assert.IsTrue(GlowAt(gm, 10.5, 5.5) && GlowAt(gm, 17.5, 8.5), "the GM sees every light");

        await EffectAsync(w, w.Guard, new EffectVisionDto { Invisible = true }, "Invisibility");
        Assert.IsFalse(GlowAt(await ViewAsync(w, Alice), 13.5, 8.5), "invisible now: not sent, nor his torch's glow");
    }

    [TestMethod]
    public async Task SceneView_PlayersSeeAllHiddenCarrierInSight_GlowAsWithoutTheSwitch()
    {
        // Rocky 2026-12-07: a hidden carrier's light is seen where its light reaches what they see
        var w = await SetupAsync();
        await TorchAsync(w, w.HiddenNpc);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.HiddenNpc, 3.5, 5.5);
        Assert.IsTrue(GlowAt(await ViewAsync(w, Alice), 3.5, 5.5), "without the switch: its glow, not its token");

        await ShowWholeMapAsync(w);

        var alice = await ViewAsync(w, Alice);
        Assert.IsTrue(GlowAt(alice, 3.5, 5.5), "the same with the whole map shown");
        Assert.IsFalse(alice.Tokens!.Any(t => t.Name == "Lurker"));
    }

    [TestMethod]
    public async Task SceneView_PlayersSeeAllInvisiblePlayerCharacter_ShownToItsPlayer()
    {
        var w = await SetupAsync();
        await ShowWholeMapAsync(w);

        await EffectAsync(w, w.AlicePc, new EffectVisionDto { Invisible = true }, "Invisibility");

        CollectionAssert.AreEqual(new[] { "Alia", "Crate", "Guard" }, Names(await ViewAsync(w, Alice)), "her own token");
        CollectionAssert.AreEqual(new[] { "Crate", "Guard" }, Names(await ViewAsync(w, Bob)), "not to Bob");
    }

    [TestMethod]
    public async Task SceneView_PlayersSeeAllWithHiddenNpcRevealed_Shown()
    {
        var w = await SetupAsync();
        await ShowWholeMapAsync(w);

        await Portal<NpcVisibilitySetter>().ExecuteAsync(w.TableId, w.HiddenNpc, true);

        CollectionAssert.AreEqual(new[] { "Alia", "Crate", "Guard", "Lurker" }, Names(await ViewAsync(w, Alice)));
    }

    // ----- The rules don't change -----

    [TestMethod]
    public async Task GetFactsAsync_PlayersSeeAll_TargetBehindTheWallStillUnseen()
    {
        var w = await SetupAsync();
        await ShowWholeMapAsync(w);
        Assert.IsTrue(Names(await ViewAsync(w, Alice)).Contains("Guard"), "she is shown the guard");

        SignInAsPlayer(Alice);
        var facts = await Services!.GetRequiredService<MapQueries>().GetFactsAsync(w.TableId, w.AlicePc, w.Guard);
        SignInAsGm();

        Assert.IsTrue(facts.Known);
        Assert.IsFalse(facts.CanSee, "her character doesn't see him: an attack goes by that");
        Assert.IsNotNull(MapTargeting.Refusal(TargetingActionType.RangedAttack, facts, "Guard"));
    }

    [TestMethod]
    public async Task GetFactsAsync_PlayersSeeAll_HiddenNpcStillUnknownToPlayers()
    {
        var w = await SetupAsync();
        await ShowWholeMapAsync(w);

        SignInAsPlayer(Alice);
        var facts = await Services!.GetRequiredService<MapQueries>().GetFactsAsync(w.TableId, w.AlicePc, w.HiddenNpc);
        SignInAsGm();

        Assert.IsFalse(facts.Known);
    }
}
