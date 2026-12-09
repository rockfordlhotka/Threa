using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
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
/// Battle map stage 24 (design/BATTLE_MAP.md "Decisions on #293", questions 39 and 40; "Built (stage
/// 24)"): a trigger's stairs to another scene of the table (always the GM's prompt; the token moved
/// there, one token per character per scene; the scene put up if the GM asks), a trigger's fixed
/// damage through the damage path (armor absorbs; the GM sees what was dealt; the table as players
/// could see it), and doors and layers a trigger changes in the table's log.
/// </summary>
[TestClass]
public class MapTriggerActionTests : TestBase
{
    private const int Gm = 50, Alice = 101;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        // The damage path's own rolls (the armor check, the damage dice) are fixed
        services.AddSingleton<IDiceRoller>(new DeterministicDiceRoller().SetDefaults(0, 3));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private sealed record World(Guid TableId, int SceneId, int CellarId, int AlicePc, int Npc, int HiddenNpc, Guid AliceToken);

    private ISceneDal SceneDal => Services!.GetRequiredService<ISceneDal>();
    private ITableDal TableDal => Services!.GetRequiredService<ITableDal>();
    private TriggerPromptQueue Prompts => Services!.GetRequiredService<TriggerPromptQueue>();
    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();

    private void SignInAsGm() => SignIn(Gm, Roles.GameMaster);

    /// <summary>
    /// The GM's table (Alice's character, a visible NPC and a hidden one) with two scenes: "Field" (20 × 10,
    /// up at the table, Alice's token at (2.5, 2.5)) and "Cellar" (10 × 8, made earlier). Signed in as the GM.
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
        var npc = await NewCharacterAsync(Gm, "Goblin", npc: true);
        var hidden = await NewCharacterAsync(Gm, "Lurker", npc: true, visible: false);
        var table = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        foreach (var (id, playerId) in new[] { (alice, Alice), (npc, Gm), (hidden, Gm) })
            await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = id, PlayerId = playerId, JoinedAt = DateTime.UtcNow });

        SignInAsGm();
        async Task<int> MapAsync(string name, int width, int height)
        {
            var map = await Portal<MapEdit>().CreateAsync();
            map.Name = name;
            map.WidthSquares = width;
            map.HeightSquares = height;
            return (await map.SaveAsync()).Id;
        }
        var cellar = (await Portal<SceneActivator>().ExecuteAsync(table.Id, SceneActivation.FromMap, await MapAsync("Cellar", 10, 8))).SceneId!.Value;
        var sceneId = (await Portal<SceneActivator>().ExecuteAsync(table.Id, SceneActivation.FromMap, await MapAsync("Field", 20, 10))).SceneId!.Value;
        await Portal<TokenPlacer>().ExecuteAsync(table.Id, alice, 2.5, 2.5);
        var aliceToken = (await SceneDal.GetTokensAsync(sceneId)).Single(t => t.CharacterId == alice).Id;
        return new World(table.Id, sceneId, cellar, alice, npc, hidden, aliceToken);
    }

    private async Task<Guid> PlaceAsync(World w, int characterId, double x, double y)
    {
        SignInAsGm();
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, characterId, x, y);
        return (await SceneDal.GetTokensAsync(w.SceneId)).Single(t => t.CharacterId == characterId).Id;
    }

    /// <summary>A band across the Field from x = 5 to x = 7 with <paramref name="triggers"/>, as the GM; the region as stored.</summary>
    private async Task<MapRegionDto> BandAsync(World w, params MapRegionTriggerDto[] triggers)
    {
        SignInAsGm();
        var id = (await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionShape.Rectangle, new[] { 5.0, 0, 7, 10 }, 0.0)).RegionId;
        var region = (await SceneDal.GetSceneAsync(w.SceneId)).Document.Regions.Single(r => r.Id == id);
        region.Name = "Stair well";
        region.Triggers = [.. triggers];
        await Portal<SceneRegionEditor>().ExecuteAsync(w.TableId, w.SceneId, MapRegionJson.Serialize(region));
        return (await SceneDal.GetSceneAsync(w.SceneId)).Document.Regions.Single(r => r.Id == id);
    }

    private static MapRegionTriggerDto Trigger(bool automatic = false) =>
        new() { Id = Guid.NewGuid(), When = MapTriggerWhen.TokenEnters, Automatic = automatic };

    private static MapRegionTriggerDto Stairs(World w, double x = 3.5, double y = 4.5, bool automatic = false)
    {
        var t = Trigger(automatic);
        t.MoveToSceneId = w.CellarId;
        t.MoveToScenePoint = new MapPointDto { X = x, Y = y };
        return t;
    }

    private static MapRegionTriggerDto Damage(int sv, string type = "Bashing", string? location = null, bool automatic = false)
    {
        var t = Trigger(automatic);
        t.DamageSV = sv;
        t.DamageType = type;
        t.DamageLocation = location;
        return t;
    }

    private async Task MoveAsAliceAsync(World w, double x, double y)
    {
        SignIn(Alice, Roles.Player);
        await Portal<TokenMover>().ExecuteAsync(w.TableId, w.AliceToken, x, y);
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

    private async Task<TriggerResolver> ApplyAsync(World w, bool activateScene = false)
    {
        SignInAsGm();
        var prompt = Prompts.GetPending(w.TableId).Single(p => !p.IsNotice);
        return await Portal<TriggerResolver>().ExecuteAsync(w.TableId, prompt.Id, true, activateScene);
    }

    // ----- Cleaning what the editor sends -----

    [TestMethod]
    public void Update_Stairs_KeptOnlyForAnotherSceneOfTheTable()
    {
        var doc = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 10 } };
        var region = MapRegionChanges.Add(doc, MapRegionShape.Rectangle, [5, 0, 7, 10], 0);
        var landing = MapRegionChanges.Add(doc, MapRegionShape.Circle, [15, 5], 1);
        var edit = MapRegionJson.Copy(region);
        var toCellar = new MapRegionTriggerDto
        {
            Id = Guid.NewGuid(), MoveToSceneId = 7, MoveToSceneName = "typed by the page", MoveToScenePoint = new MapPointDto { X = 40, Y = -2 },
            MoveToRegionId = landing.Id
        };
        var toStranger = new MapRegionTriggerDto { Id = Guid.NewGuid(), MoveToSceneId = 99, MoveToRegionId = landing.Id };
        edit.Triggers = [toCellar, toStranger];
        TriggerSceneInfo? Scenes(int id) => id == 7 ? new TriggerSceneInfo("Cellar", 10, 8) : null;

        var onScene = MapRegionChanges.Update(doc, edit, isScene: true, Scenes);

        var stairs = onScene.Triggers[0];
        Assert.AreEqual(7, stairs.MoveToSceneId);
        Assert.AreEqual("Cellar", stairs.MoveToSceneName, "the stored scene's name, not the page's");
        Assert.AreEqual(10, stairs.MoveToScenePoint!.X, "kept on the other scene");
        Assert.AreEqual(0, stairs.MoveToScenePoint.Y);
        Assert.IsNull(stairs.MoveToRegionId, "stairs instead of a move on this scene");
        Assert.IsNull(onScene.Triggers[1].MoveToSceneId, "not one of the table's scenes");
        Assert.AreEqual(landing.Id, onScene.Triggers[1].MoveToRegionId);

        var onLibraryMap = MapRegionChanges.Update(doc, edit, isScene: false, Scenes);
        Assert.IsNull(onLibraryMap.Triggers[0].MoveToSceneId, "a library map has no scenes");
    }

    [TestMethod]
    [DataRow(50, "Cutting", "LeftLeg", 30, "Cutting", "LeftLeg")]
    [DataRow(1, "piercing", null, 1, "Piercing", "Torso")]
    [DataRow(4, "Lava", "Tail", 4, "Bashing", "Torso")]
    [DataRow(0, "Cutting", "Head", null, null, null)]
    [DataRow(-3, "Cutting", "Head", null, null, null)]
    public void Update_Damage_IsCleaned(int sv, string type, string? location, int? keptSv, string? keptType, string? keptLocation)
    {
        var doc = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 10 } };
        var region = MapRegionChanges.Add(doc, MapRegionShape.Circle, [5, 5], 2);
        var edit = MapRegionJson.Copy(region);
        edit.Triggers = [new MapRegionTriggerDto { Id = Guid.NewGuid(), DamageSV = sv, DamageType = type, DamageLocation = location }];

        var trigger = MapRegionChanges.Update(doc, edit, isScene: false).Triggers.Single();

        Assert.AreEqual(keptSv, trigger.DamageSV);
        Assert.AreEqual(keptType, trigger.DamageType);
        Assert.AreEqual(keptLocation, trigger.DamageLocation);
    }

    [TestMethod]
    public void Update_NoDamage_DropsTypeAndLocation()
    {
        var doc = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 10 } };
        var region = MapRegionChanges.Add(doc, MapRegionShape.Circle, [5, 5], 2);
        var edit = MapRegionJson.Copy(region);
        edit.Triggers = [new MapRegionTriggerDto { Id = Guid.NewGuid(), DamageType = "Cutting", DamageLocation = "Head" }];

        var trigger = MapRegionChanges.Update(doc, edit, isScene: false).Triggers.Single();

        Assert.IsNull(trigger.DamageSV);
        Assert.IsNull(trigger.DamageType);
        Assert.IsNull(trigger.DamageLocation);
        Assert.IsFalse(RegionTriggers.HasActions(trigger));
    }

    [TestMethod]
    public void Describe_DamageAndStairs()
    {
        var t = new MapRegionTriggerDto
        {
            DamageSV = 4, DamageType = "Cutting", DamageLocation = "LeftLeg",
            MoveToSceneId = 7, MoveToSceneName = "Cellar", MoveToScenePoint = new MapPointDto { X = 3.5, Y = 4.5 }
        };

        var parts = RegionTriggers.Describe(new MapDocumentDto(), t, "Alia");

        CollectionAssert.Contains(parts, "deal Alia SV 4 Cutting (LeftLeg) damage");
        CollectionAssert.Contains(parts, "take Alia to the scene Cellar at (3.5, 4.5)");
        Assert.IsTrue(RegionTriggers.HasActions(t));
    }

    [TestMethod]
    [DataRow(MapDoorKind.Door, MapDoorState.Closed, MapDoorState.Open, TriggerLog.DoorOpens)]
    [DataRow(MapDoorKind.Door, MapDoorState.Locked, MapDoorState.Open, TriggerLog.DoorOpens)]
    [DataRow(MapDoorKind.Door, MapDoorState.Open, MapDoorState.Closed, TriggerLog.DoorCloses)]
    [DataRow(MapDoorKind.Door, MapDoorState.Open, MapDoorState.Locked, TriggerLog.DoorCloses)]
    [DataRow(MapDoorKind.Door, MapDoorState.Closed, MapDoorState.Locked, null)]
    [DataRow(MapDoorKind.Door, MapDoorState.Open, MapDoorState.Open, null)]
    [DataRow(MapDoorKind.Secret, MapDoorState.Closed, MapDoorState.Open, null)]
    [DataRow(MapDoorKind.Shutter, MapDoorState.Closed, MapDoorState.Open, TriggerLog.ShutterOpens)]
    [DataRow(MapDoorKind.Shutter, MapDoorState.Open, MapDoorState.Closed, TriggerLog.ShutterCloses)]
    public void DoorChange_TellsOnlyWhatPlayersSeeChange(MapDoorKind kind, MapDoorState before, MapDoorState after, string? expected)
    {
        Assert.AreEqual(expected, TriggerLog.DoorChange(kind, before, after));
    }

    // ----- Stairs -----

    [TestMethod]
    public async Task Stairs_EvenAutomatic_AsksTheGm()
    {
        var w = await SetupAsync();
        await BandAsync(w, Stairs(w, automatic: true));

        await MoveAsAliceAsync(w, 6, 2.5);

        var prompt = Prompts.GetPending(w.TableId).Single();
        Assert.IsFalse(prompt.IsNotice, "stairs always ask the GM");
        Assert.AreEqual(w.CellarId, prompt.ToSceneId);
        Assert.AreEqual("Cellar", prompt.ToSceneName);
        StringAssert.Contains(prompt.Summary, "another scene: you confirm");
        CollectionAssert.Contains(prompt.Actions.ToList(), "take Alia to the scene Cellar at (3.5, 4.5)");
        Assert.AreEqual(w.SceneId, (await SceneDal.GetTokenAsync(w.AliceToken))!.SceneId, "nothing until the GM applies it");
    }

    [TestMethod]
    public async Task Stairs_Apply_TakesTheTokenToTheOtherScene()
    {
        var w = await SetupAsync();
        await BandAsync(w, Stairs(w));
        await MoveAsAliceAsync(w, 6, 2.5);

        TriggerResolver? resolver = null;
        var log = await CollectLogAsync(w.TableId, async () => resolver = await ApplyAsync(w));

        StringAssert.Contains(resolver!.Done, "took Alia to the scene Cellar");
        Assert.IsNull(await SceneDal.GetTokenAsync(w.AliceToken), "it is gone from the scene it left");
        var there = (await SceneDal.GetTokensAsync(w.CellarId)).Single(t => t.CharacterId == w.AlicePc);
        Assert.AreEqual(3.5, there.X, 1e-9);
        Assert.AreEqual(4.5, there.Y, 1e-9);
        Assert.AreEqual(SceneTokenKind.Character, there.Kind);
        // The table isn't told where (another scene's name can give the map away)
        CollectionAssert.Contains(log, "Alia sets something off: Alia left the map.");
        Assert.IsFalse(log.Any(m => m.Contains("Cellar") || m.Contains("Stair well")), string.Join(" | ", log));
        Assert.AreEqual(w.SceneId, (await TableDal.GetTableAsync(w.TableId)).ActiveSceneId, "the Field stays up unless the GM asks");
        Assert.IsNull(resolver.ActivatedSceneId);
    }

    [TestMethod]
    public async Task Stairs_CharacterAlreadyThere_MovesThatToken()
    {
        var w = await SetupAsync();
        // Alia was in the Cellar before: her token there stays hers
        SignInAsGm();
        await Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.Scene, w.CellarId);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.AlicePc, 8.5, 1.5);
        var cellarToken = (await SceneDal.GetTokensAsync(w.CellarId)).Single(t => t.CharacterId == w.AlicePc).Id;
        await Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.Scene, w.SceneId);
        await BandAsync(w, Stairs(w));
        await MoveAsAliceAsync(w, 6, 2.5);
        // This round's movement on the Field, and a stale one on the Cellar token
        await SceneDal.SetRoundMovementAsync(w.AliceToken, 4.5, TokenRoundSprint.Sprint, true);
        await SceneDal.SetRoundMovementAsync(cellarToken, 1, TokenRoundSprint.None, false);

        await ApplyAsync(w);

        var there = (await SceneDal.GetTokensAsync(w.CellarId)).Single(t => t.CharacterId == w.AlicePc);
        Assert.AreEqual(cellarToken, there.Id, "one token per character per scene: that one moved");
        Assert.AreEqual(4.5, there.MovedThisRound, 1e-9, "the round's movement goes with her");
        Assert.AreEqual(TokenRoundSprint.Sprint, there.RoundSprint);
        Assert.IsTrue(there.RoundDifficultTerrain);
        Assert.AreEqual(3.5, there.X, 1e-9);
        Assert.AreEqual(4.5, there.Y, 1e-9);
        Assert.IsFalse((await SceneDal.GetTokensAsync(w.SceneId)).Any(t => t.CharacterId == w.AlicePc));
    }

    [TestMethod]
    public async Task Stairs_NewToken_KeepsTheRoundsMovement()
    {
        var w = await SetupAsync();
        await BandAsync(w, Stairs(w));
        await MoveAsAliceAsync(w, 6, 2.5);
        await SceneDal.SetRoundMovementAsync(w.AliceToken, 7.5, TokenRoundSprint.FullRound, true);

        await ApplyAsync(w);

        var there = (await SceneDal.GetTokensAsync(w.CellarId)).Single(t => t.CharacterId == w.AlicePc);
        Assert.AreEqual(7.5, there.MovedThisRound, 1e-9, "taking the stairs doesn't reset the round's metering");
        Assert.AreEqual(TokenRoundSprint.FullRound, there.RoundSprint);
        Assert.IsTrue(there.RoundDifficultTerrain);
    }

    [TestMethod]
    public async Task Stairs_NewToken_KeepsThePosture()
    {
        var w = await SetupAsync();
        await BandAsync(w, Stairs(w));
        await MoveAsAliceAsync(w, 6, 2.5);
        await SceneDal.SetTokenPostureAsync(w.AliceToken, TokenPosture.Prone);

        await ApplyAsync(w);

        var there = (await SceneDal.GetTokensAsync(w.CellarId)).Single(t => t.CharacterId == w.AlicePc);
        Assert.AreEqual(TokenPosture.Prone, there.Posture, "a prone character arrives prone (no free stand-up)");
    }

    [TestMethod]
    public async Task Stairs_CharacterAlreadyThere_TakesTheArrivingPosture()
    {
        var w = await SetupAsync();
        SignInAsGm();
        await Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.Scene, w.CellarId);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.AlicePc, 8.5, 1.5);
        var cellarToken = (await SceneDal.GetTokensAsync(w.CellarId)).Single(t => t.CharacterId == w.AlicePc).Id;
        await SceneDal.SetTokenPostureAsync(cellarToken, TokenPosture.Crouching);
        await Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.Scene, w.SceneId);
        await BandAsync(w, Stairs(w));
        await MoveAsAliceAsync(w, 6, 2.5);
        await SceneDal.SetTokenPostureAsync(w.AliceToken, TokenPosture.Prone);

        await ApplyAsync(w);

        var there = (await SceneDal.GetTokenAsync(cellarToken))!;
        Assert.AreEqual(TokenPosture.Prone, there.Posture, "the token there takes the posture she arrives with, not its stale one");
    }

    [TestMethod]
    public async Task Stairs_TokenGoneFromTheScene_TheGmIsTold()
    {
        var w = await SetupAsync();
        await BandAsync(w, Stairs(w));
        await MoveAsAliceAsync(w, 6, 2.5);
        SignInAsGm();
        await Portal<TokenRemover>().ExecuteAsync(w.TableId, w.AliceToken);

        var resolver = await ApplyAsync(w);

        StringAssert.Contains(resolver.Done, "weren't taken to the other scene (they are no longer on this scene)");
        Assert.IsFalse((await SceneDal.GetTokensAsync(w.CellarId)).Any());
    }

    [TestMethod]
    public async Task Stairs_PutUp_KeepsOtherStairsToThatScene_DropsTheRest_AndSaysHowMany()
    {
        var w = await SetupAsync();
        // Stairs and a GM-confirmed damage on the same band: Alia and the goblin each set off both
        await BandAsync(w, Stairs(w), Damage(2));
        await MoveAsAliceAsync(w, 6, 2.5);
        var goblin = await PlaceAsync(w, w.Npc, 2.5, 6.5);
        SignInAsGm();
        await Portal<TokenMover>().ExecuteAsync(w.TableId, goblin, 6.0, 6.5);
        var pending = Prompts.GetPending(w.TableId);
        Assert.AreEqual(4, pending.Count);
        var aliaStairs = pending.Single(p => p.ToSceneId != null && p.TokenIds.Contains(w.AliceToken));
        var goblinStairs = pending.Single(p => p.ToSceneId != null && p.TokenIds.Contains(goblin));
        Assert.AreEqual(2, Prompts.WouldDrop(w.TableId, w.CellarId, aliaStairs.Id), "the two damage prompts; the goblin's stairs stay");

        var resolver = await Portal<TriggerResolver>().ExecuteAsync(w.TableId, aliaStairs.Id, true, true);

        Assert.AreEqual(w.CellarId, resolver.ActivatedSceneId);
        StringAssert.Contains(resolver.Done, "(2 other trigger prompts or notices were dropped with the old map)");
        var left = Prompts.GetPending(w.TableId);
        Assert.AreEqual(goblinStairs.Id, left.Single().Id, "stairs to the scene now up still make sense");

        // The goblin can still follow her down
        await Portal<TriggerResolver>().ExecuteAsync(w.TableId, goblinStairs.Id, true, false);
        var cellar = await SceneDal.GetTokensAsync(w.CellarId);
        Assert.IsTrue(cellar.Any(t => t.CharacterId == w.AlicePc) && cellar.Any(t => t.CharacterId == w.Npc));
    }

    [TestMethod]
    public async Task Stairs_AppliedAfterItsSceneWasTakenDown_OnlyTheStairsAreTaken()
    {
        var w = await SetupAsync();
        // One trigger with stairs, damage and a message to the table: Alia and the goblin each set it off
        var trap = Stairs(w);
        trap.DamageSV = 2;
        trap.DamageType = "Bashing";
        trap.Message = "The floor gives way!";
        trap.MessageTo = MapTriggerMessageTo.Table;
        await BandAsync(w, trap);
        await MoveAsAliceAsync(w, 6, 2.5);
        var goblin = await PlaceAsync(w, w.Npc, 2.5, 6.5);
        SignInAsGm();
        await Portal<TokenMover>().ExecuteAsync(w.TableId, goblin, 6.0, 6.5);
        var pending = Prompts.GetPending(w.TableId);
        var aliaStairs = pending.Single(p => p.TokenIds.Contains(w.AliceToken));
        var goblinStairs = pending.Single(p => p.TokenIds.Contains(goblin));
        var first = await Portal<TriggerResolver>().ExecuteAsync(w.TableId, aliaStairs.Id, true, true);
        Assert.AreEqual(w.CellarId, first.ActivatedSceneId);
        Assert.IsFalse(first.Failed);

        TriggerResolver? second = null;
        var log = await CollectLogAsync(w.TableId, async () =>
            second = await Portal<TriggerResolver>().ExecuteAsync(w.TableId, goblinStairs.Id, true, false));

        // The stairs are taken: the goblin follows her down
        Assert.IsTrue((await SceneDal.GetTokensAsync(w.CellarId)).Any(t => t.CharacterId == w.Npc));
        Assert.IsFalse((await SceneDal.GetTokensAsync(w.SceneId)).Any(t => t.CharacterId == w.Npc));
        StringAssert.Contains(second!.Done, "took Goblin to the scene Cellar");
        // The rest is for a map players no longer see: not done, not logged, and the GM is told
        StringAssert.Contains(second.Done, SceneTriggers.SkippedOffMap);
        Assert.IsFalse(second.Done!.Contains("dealt"), second.Done);
        Assert.IsFalse(second.Failed, "skipping isn't a failure");
        var npc = await CharacterAsync(w.Npc);
        Assert.AreEqual(0, npc.Fatigue.PendingDamage + npc.Vitality.PendingDamage, "no damage on the old map");
        Assert.IsFalse(log.Any(m => m.Contains("The floor gives way") || m.Contains("takes")), string.Join(" | ", log));
    }

    // ----- What the GM's page shows as an error (Failed) -----

    [TestMethod]
    public async Task Failed_StairsToADeletedScene_IsAFailure()
    {
        var w = await SetupAsync();
        await BandAsync(w, Stairs(w));
        await MoveAsAliceAsync(w, 6, 2.5);
        SignInAsGm();
        await Portal<SceneDeleter>().ExecuteAsync(w.TableId, w.CellarId);

        var resolver = await ApplyAsync(w);

        StringAssert.Contains(resolver.Done, "weren't taken to the other scene");
        Assert.IsTrue(resolver.Failed, "a \"weren't\" is as much a failure as a \"wasn't\"");
        Assert.AreEqual(w.SceneId, (await SceneDal.GetTokenAsync(w.AliceToken))!.SceneId);
    }

    [TestMethod]
    public async Task Failed_TokenGoneFromTheScene_IsAFailure_ASuccessIsNot()
    {
        var w = await SetupAsync();
        await BandAsync(w, Stairs(w), Damage(2));
        await MoveAsAliceAsync(w, 6, 2.5);
        SignInAsGm();
        var damage = Prompts.GetPending(w.TableId).Single(p => p.ToSceneId == null);
        var done = await Portal<TriggerResolver>().ExecuteAsync(w.TableId, damage.Id, true, false);
        Assert.IsFalse(done.Failed, done.Done);
        await Portal<TokenRemover>().ExecuteAsync(w.TableId, w.AliceToken);

        var resolver = await ApplyAsync(w);

        Assert.IsTrue(resolver.Failed, resolver.Done);
    }

    [TestMethod]
    public void Failed_RunIsFailedWhenAnyPartIs()
    {
        Assert.IsFalse(new TriggerRun([new TriggerOutcome("moved Alia", "Alia moved")], "Alia").Failed);
        Assert.IsTrue(new TriggerRun([new TriggerOutcome("moved Alia", null), new TriggerOutcome("the door wasn't changed", null, Failed: true)], "").Failed);
    }

    [TestMethod]
    public async Task Stairs_ApplyAndPutUp_MakesThatSceneActive()
    {
        var w = await SetupAsync();
        await BandAsync(w, Stairs(w));
        await MoveAsAliceAsync(w, 6, 2.5);
        var updates = new List<MapUpdateMessage>();

        TriggerResolver resolver;
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(w.TableId, updates.Add))
            resolver = await ApplyAsync(w, activateScene: true);

        Assert.AreEqual(w.CellarId, resolver.ActivatedSceneId);
        Assert.AreEqual(w.CellarId, (await TableDal.GetTableAsync(w.TableId)).ActiveSceneId);
        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.SceneActivated && u.SceneId == w.CellarId));
        StringAssert.Contains(resolver.Done, "put that scene up at the table");
    }

    [TestMethod]
    public async Task Stairs_NpcToken_GoesAsAPlayerCharactersDoes_HiddenStaysHidden()
    {
        var w = await SetupAsync();
        await BandAsync(w, Stairs(w));
        var lurker = await PlaceAsync(w, w.HiddenNpc, 2.5, 6.5);

        SignInAsGm();
        var log = await CollectLogAsync(w.TableId, async () =>
        {
            await Portal<TokenMover>().ExecuteAsync(w.TableId, lurker, 6.0, 6.5);
            await ApplyAsync(w);
        });

        var there = (await SceneDal.GetTokensAsync(w.CellarId)).Single(t => t.CharacterId == w.HiddenNpc);
        Assert.IsFalse(SceneView.PlayersSee(there), "its character is still hidden from players");
        Assert.AreEqual(0, log.Count, "players don't see it: nothing to tell");
    }

    [TestMethod]
    public async Task Stairs_SceneDeleted_TheTokenStays()
    {
        var w = await SetupAsync();
        await BandAsync(w, Stairs(w));
        await MoveAsAliceAsync(w, 6, 2.5);
        SignInAsGm();
        await Portal<SceneDeleter>().ExecuteAsync(w.TableId, w.CellarId);

        var resolver = await ApplyAsync(w, activateScene: true);

        StringAssert.Contains(resolver.Done, "weren't taken to the other scene");
        StringAssert.Contains(resolver.Done, SceneTriggers.StairsGone);
        Assert.AreEqual(w.SceneId, (await SceneDal.GetTokenAsync(w.AliceToken))!.SceneId);
        Assert.AreEqual(w.SceneId, (await TableDal.GetTableAsync(w.TableId)).ActiveSceneId);
    }

    [TestMethod]
    public async Task Stairs_SceneEditor_RefusesAnotherTablesScene()
    {
        var w = await SetupAsync();
        var otherTable = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Elsewhere", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        var map = await Portal<MapEdit>().CreateAsync();
        map.Name = "Tower";
        map.WidthSquares = 5;
        map.HeightSquares = 5;
        map = await map.SaveAsync();
        var tower = (await Portal<SceneActivator>().ExecuteAsync(otherTable.Id, SceneActivation.FromMap, map.Id)).SceneId!.Value;
        var t = Trigger();
        t.MoveToSceneId = tower;
        var mine = Stairs(w);

        var region = await BandAsync(w, t, mine);

        Assert.IsNull(region.Triggers[0].MoveToSceneId, "another table's scene");
        Assert.AreEqual(w.CellarId, region.Triggers[1].MoveToSceneId);
        Assert.AreEqual("Cellar", region.Triggers[1].MoveToSceneName);
    }

    // ----- Damage -----

    [TestMethod]
    public async Task Damage_Automatic_GoesThroughTheDamagePath_AndIsLogged()
    {
        var w = await SetupAsync();
        await BandAsync(w, Damage(4, automatic: true));

        var log = await CollectLogAsync(w.TableId, () => MoveAsAliceAsync(w, 6, 2.5));

        var alia = await CharacterAsync(w.AlicePc);
        var fat = alia.Fatigue.PendingDamage;
        var vit = alia.Vitality.PendingDamage;
        Assert.IsTrue(fat + vit > 0, "into the pending pools, as a hit");
        var notice = Prompts.GetPending(w.TableId).Single();
        Assert.IsTrue(notice.IsNotice, "automatic: done at once");
        var dealt = notice.Actions.Single(a => a.StartsWith("dealt Alia SV 4 Bashing (Torso): "));
        Assert.IsFalse(dealt.Contains("armor"), "no armor: nothing is said to have absorbed it");
        StringAssert.Contains(dealt, $"{fat} FAT and {vit} VIT damage");
        var line = log.Single(m => m.StartsWith("Alia sets something off: "));
        StringAssert.Contains(line, $"Alia takes {fat} FAT and {vit} VIT damage");
    }

    [TestMethod]
    public async Task Damage_ArmorAbsorbs_WhereItCovers()
    {
        var w = await SetupAsync();
        var templates = Services!.GetRequiredService<IItemTemplateDal>();
        var items = Services!.GetRequiredService<ICharacterItemDal>();
        var plate = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Breastplate", ItemType = ItemType.Armor, EquipmentSlot = EquipmentSlot.Chest,
            ArmorAbsorption = """{"Bashing": 12}""", HasDurability = true, MaxDurability = 40, IsActive = true
        });
        var worn = await items.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = plate.Id, OwnerCharacterId = w.AlicePc, StackSize = 1, CurrentDurability = 40
        });
        await items.EquipItemAsync(worn.Id, [EquipmentSlot.Chest]);
        await BandAsync(w, Damage(4, automatic: true), Damage(4, location: "LeftLeg", automatic: true));

        await MoveAsAliceAsync(w, 6, 2.5);

        var actions = Prompts.GetPending(w.TableId).SelectMany(p => p.Actions).ToList();
        var torso = actions.Single(a => a.StartsWith("dealt Alia SV 4 Bashing (Torso): "));
        StringAssert.Contains(torso, "no damage (the armor took it all)");
        StringAssert.Contains(torso, "Breastplate: 40 → ");
        Assert.IsTrue((await items.GetItemAsync(worn.Id))!.CurrentDurability < 40, "the armor lost what it absorbed");
        var leg = actions.Single(a => a.StartsWith("dealt Alia SV 4 Bashing (LeftLeg): "));
        StringAssert.Contains(leg, "VIT damage", "the breastplate doesn't cover the leg");
    }

    [TestMethod]
    public async Task Damage_ToAnNpc_GmConfirms_ShowsOnTheNpc_AndTheGmSeesWhatWasDealt()
    {
        var w = await SetupAsync();
        await BandAsync(w, Damage(3, "Cutting", "RightArm"));
        var goblin = await PlaceAsync(w, w.Npc, 2.5, 6.5);
        SignInAsGm();
        await Portal<TokenMover>().ExecuteAsync(w.TableId, goblin, 6.0, 6.5);
        var prompt = Prompts.GetPending(w.TableId).Single();
        CollectionAssert.Contains(prompt.Actions.ToList(), "deal Goblin SV 3 Cutting (RightArm) damage");
        Assert.AreEqual(0, (await CharacterAsync(w.Npc)).Fatigue.PendingDamage, "nothing until the GM applies it");

        TriggerResolver? resolver = null;
        var log = await CollectLogAsync(w.TableId, async () => resolver = await ApplyAsync(w));

        var npc = await CharacterAsync(w.Npc);
        Assert.IsTrue(npc.Fatigue.PendingDamage + npc.Vitality.PendingDamage > 0, "on the NPC as any damage is");
        StringAssert.Contains(resolver!.Done, "dealt Goblin SV 3 Cutting (RightArm): ");
        StringAssert.Contains(log.Single(), $"Goblin takes {npc.Fatigue.PendingDamage} FAT and {npc.Vitality.PendingDamage} VIT damage");
    }

    [TestMethod]
    public async Task Damage_HiddenNpc_NotNamedToTheTable()
    {
        var w = await SetupAsync();
        await BandAsync(w, Damage(3, automatic: true));
        var lurker = await PlaceAsync(w, w.HiddenNpc, 2.5, 6.5);
        SignInAsGm();
        await Portal<TokenMover>().ExecuteAsync(w.TableId, lurker, 6.0, 6.5);

        var log = await CollectLogAsync(w.TableId, () => ApplyAsync(w));

        Assert.AreEqual(0, log.Count, string.Join(" | ", log));
        var lurkerNow = await CharacterAsync(w.HiddenNpc);
        Assert.IsTrue(lurkerNow.Fatigue.PendingDamage + lurkerNow.Vitality.PendingDamage > 0);
    }

    // ----- Doors and layers in the table's log -----

    [TestMethod]
    public async Task Log_DoorThePartyHasSeen_OpensAndCloses()
    {
        var w = await SetupAsync();
        SignInAsGm();
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 12.0, 0, 12, 1 }, WallKind.Door);
        var door = (await SceneDal.GetSceneAsync(w.SceneId)).Document.Walls.Single().Id;
        var open = Trigger(automatic: true);
        open.DoorId = door;
        open.DoorState = MapDoorState.Open;
        var close = Trigger(automatic: true);
        close.When = MapTriggerWhen.TokenLeaves;
        close.DoorId = door;
        close.DoorState = MapDoorState.Closed;
        await BandAsync(w, open, close);

        var log = await CollectLogAsync(w.TableId, async () =>
        {
            await MoveAsAliceAsync(w, 6, 2.5);
            await MoveAsAliceAsync(w, 2.5, 2.5);
        });

        CollectionAssert.AreEqual(new[] { TriggerLog.DoorOpens, TriggerLog.DoorCloses }, log, string.Join(" | ", log));
    }

    [TestMethod]
    public async Task Log_DoorThePartyHasNotSeen_OrASecretOne_NotTold()
    {
        var w = await SetupAsync();
        SignInAsGm();
        // A wall across the map at x = 10: the door at x = 15 is out of sight and never explored
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 10.0, 0, 10, 10 }, WallKind.Wall);
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 15.0, 0, 15, 1 }, WallKind.Door);
        await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, new[] { 4.0, 8, 4, 9 }, WallKind.SecretDoor);
        var walls = (await SceneDal.GetSceneAsync(w.SceneId)).Document.Walls;
        var hidden = walls.Single(x => x.Door == MapDoorKind.Door).Id;
        var secret = walls.Single(x => x.Door == MapDoorKind.Secret).Id;
        var openFar = Trigger(automatic: true);
        openFar.DoorId = hidden;
        openFar.DoorState = MapDoorState.Open;
        var openSecret = Trigger(automatic: true);
        openSecret.DoorId = secret;
        openSecret.DoorState = MapDoorState.Open;
        await BandAsync(w, openFar, openSecret);

        var log = await CollectLogAsync(w.TableId, () => MoveAsAliceAsync(w, 6, 2.5));

        Assert.AreEqual(0, log.Count, string.Join(" | ", log));
        var doors = (await SceneDal.GetSceneAsync(w.SceneId)).Document.Walls.Where(x => x.Door != MapDoorKind.None);
        Assert.IsTrue(doors.All(d => d.DoorState == MapDoorState.Open), "both opened; only the GM is told");
    }

    [TestMethod]
    public async Task Log_LayerRevealedOrHidden_TheSceneChanges_NeverNamed()
    {
        var w = await SetupAsync();
        SignInAsGm();
        var vault = (await Portal<SceneLayerEditor>().ExecuteAsync(w.TableId, w.SceneId, MapLayerChange.AddLayer(MapLayerKind.Overlay, "Secret vault"))).Id;
        var roof = (await Portal<SceneLayerEditor>().ExecuteAsync(w.TableId, w.SceneId, MapLayerChange.AddLayer(MapLayerKind.Overlay, "Roof"))).Id;
        await Portal<LayerRevealer>().ExecuteAsync(w.TableId, roof, true);
        var trigger = Trigger(automatic: true);
        trigger.RevealLayerId = vault;
        trigger.HideLayerId = roof;
        await BandAsync(w, trigger);

        var log = await CollectLogAsync(w.TableId, () => MoveAsAliceAsync(w, 6, 2.5));

        CollectionAssert.AreEqual(new[] { TriggerLog.SceneChanges }, log, "said once, without the layers' names");
        var actions = Prompts.GetPending(w.TableId).Single().Actions;
        CollectionAssert.Contains(actions.ToList(), "revealed the layer Secret vault");
    }
}
