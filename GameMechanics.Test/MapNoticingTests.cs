using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Batch;
using GameMechanics.Combat;
using GameMechanics.GamePlay;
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
/// Battle map stage 22, noticing (design/BATTLE_MAP.md "Decisions on #293", Noticing; "Built (stage 22)"): notice TVs
/// on secret doors, trap regions and hidden tokens; Search (paid as an action, one Awareness roll compared with each
/// hidden thing within 4 m in sight, with the light's modifier); what is found shown to the finder's player (the party
/// with Shared vision); a found secret door used as a door; the refusals; the stored finds and their cascades.
/// </summary>
[TestClass]
public class MapNoticingTests : TestBase
{
    private const int Gm = 42, Alice = 101, Bob = 102;
    private const long Start = 1_000_000;
    private const double Mps = 1.5;

    private readonly DeterministicDiceRoller _dice = new();

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private sealed record World(Guid TableId, int SceneId, int AlicePc, int BobPc, int Guard);

    private ISceneDal SceneDal => Services!.GetRequiredService<ISceneDal>();
    private ITableDal TableDal => Services!.GetRequiredService<ITableDal>();
    private ICharacterDal CharacterDal => Services!.GetRequiredService<ICharacterDal>();
    private ISceneExplorationDal ExplorationDal => Services!.GetRequiredService<ISceneExplorationDal>();
    private MapSearch Search => Services!.GetRequiredService<MapSearch>();
    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();

    private void SignInAsGm() => SignIn(Gm, Roles.GameMaster);
    private void SignInAsPlayer(int id) => SignIn(id, Roles.Player);

    private static async Task<string> RefusedAsync(Func<Task> action) =>
        (await Assert.ThrowsAsync<DataPortalException>(action)).BusinessExceptionMessage;

    /// <summary>
    /// The GM's table with Alice's Alia, Bob's Borin and a Guard NPC hidden from players (6 AP, 10 FAT each), a 20 × 10
    /// map (1.5 m squares) up in <paramref name="ambient"/> light with <paramref name="mode"/> vision: Alia at (2.5, 5.5);
    /// Borin and the guard aren't placed. Signed in as the GM.
    /// </summary>
    private async Task<World> SetupAsync(double ambient = 1, SceneVisionMode mode = SceneVisionMode.PerCharacter)
    {
        InitServices(seedData: false);
        var portal = Portal<CharacterEdit>();
        async Task<int> NewCharacterAsync(int playerId, string name, bool npc = false)
        {
            var c = portal.Create(playerId);
            c.Name = name;
            c.IsNpc = npc;
            c.VisibleToPlayers = !npc;
            c.CurrentGameTimeSeconds = Start;
            var id = (await c.SaveAsync()).Id;
            var dto = await CharacterDal.GetCharacterAsync(id);
            dto.ActionPointMax = 10;
            dto.ActionPointAvailable = 6;
            dto.FatValue = 10;
            dto.VitValue = 10;
            await CharacterDal.SaveCharacterAsync(dto);
            return id;
        }
        var alice = await NewCharacterAsync(Alice, "Alia");
        var bob = await NewCharacterAsync(Bob, "Borin");
        var guard = await NewCharacterAsync(Gm, "Guard", npc: true);
        var table = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = Gm, CreatedAt = DateTime.UtcNow, IsInCombat = true, CurrentRound = 1,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, StartTimeSeconds = Start
        });
        foreach (var (id, playerId) in new[] { (alice, Alice), (bob, Bob), (guard, Gm) })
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
        scene.Document.Grid.MetersPerSquare = Mps;
        await SceneDal.SaveSceneDocumentAsync(scene);
        await Portal<VisionModeSetter>().ExecuteAsync(table.Id, mode);
        await Portal<TokenPlacer>().ExecuteAsync(table.Id, alice, 2.5, 5.5);
        return new World(table.Id, sceneId, alice, bob, guard);
    }

    private async Task ChangeDocumentAsync(World w, Action<MapDocumentDto> change)
    {
        var scene = await SceneDal.GetSceneAsync(w.SceneId);
        change(scene.Document);
        await SceneDal.SaveSceneDocumentAsync(scene);
    }

    /// <summary>A secret door from (x, 5) to (x, 6) with this notice TV; its id.</summary>
    private async Task<Guid> SecretDoorAsync(World w, double x, int? noticeTV)
    {
        var id = Guid.Empty;
        await ChangeDocumentAsync(w, d =>
        {
            var door = MapWallChanges.AddLine(d, [x, 5, x, 6], WallKind.SecretDoor).Single();
            door.NoticeTV = noticeTV;
            id = door.Id;
        });
        return id;
    }

    /// <summary>A trap region "Pit" over (3.5, 4)-(5, 7) with this notice TV; its id.</summary>
    private async Task<Guid> PitAsync(World w, int? noticeTV)
    {
        var id = Guid.Empty;
        await ChangeDocumentAsync(w, d =>
        {
            var region = MapRegionChanges.Add(d, MapRegionShape.Rectangle, [3.5, 4, 5, 7], 0);
            region.Name = "Pit";
            region.NoticeTV = noticeTV;
            id = region.Id;
        });
        return id;
    }

    private async Task<Guid> PlaceAsync(World w, int characterId, double x, double y)
    {
        SignInAsGm();
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, characterId, x, y);
        return (await SceneDal.GetTokensAsync(w.SceneId)).Single(t => t.CharacterId == characterId).Id;
    }

    /// <summary>Alia's Awareness AS as her tile checks it.</summary>
    private async Task<int> AwarenessAsync(World w) =>
        StandardSkills.Awareness(await Portal<CharacterEdit>().FetchAsync(w.AlicePc)).AbilityScore;

    /// <summary>Alice searches for Alia (1 AP + 1 FAT) with a 4dF+ roll of <paramref name="roll"/>.</summary>
    private async Task<SearchOutcome> AliceSearchesAsync(World w, int roll = 0, ActionCost? cost = null)
    {
        _dice.Queue4dFPlusResults(roll);
        SignInAsPlayer(Alice);
        try
        {
            return await Search.SearchAsync(w.TableId, w.AlicePc, cost ?? ActionCost.For(ActionCostType.OneAPOneFat));
        }
        finally
        {
            SignInAsGm();
        }
    }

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

    // ----- Notice TVs -----

    [TestMethod]
    [DataRow(null, null)]
    [DataRow(0, 1)]
    [DataRow(-3, 1)]
    [DataRow(8, 8)]
    [DataRow(30, 30)]
    [DataRow(99, 30)]
    public void CleanNoticeTV_GmsValue_KeptWithinBounds(int? given, int? expected)
    {
        Assert.AreEqual(expected, MapSearch.CleanNoticeTV(given));
    }

    [TestMethod]
    public void Update_SecretDoor_KeepsItsNoticeTVAndAPlainDoorDropsIt()
    {
        var doc = new MapDocumentDto();
        var secret = MapWallChanges.AddLine(doc, [1, 1, 1, 2], WallKind.SecretDoor).Single();
        var settings = MapWallSettings.From(secret, secret.DoorState);
        settings.NoticeTV = 40;

        MapWallChanges.Update(doc, settings.ToWall(), settings.StateEditStartedFrom);
        Assert.AreEqual(GameRules.MaxNoticeTV, doc.Walls.Single().NoticeTV, "kept within bounds");

        settings.NoticeTV = 9;
        settings.Door = MapDoorKind.Door;
        MapWallChanges.Update(doc, settings.ToWall(), settings.StateEditStartedFrom);
        Assert.IsNull(doc.Walls.Single().NoticeTV, "only a secret door has one");
    }

    [TestMethod]
    public void Reveal_SecretDoor_AnOrdinaryDoorWithoutItsTV()
    {
        var doc = new MapDocumentDto();
        var secret = MapWallChanges.AddLine(doc, [1, 1, 1, 2], WallKind.SecretDoor).Single();
        secret.NoticeTV = 9;

        MapWallChanges.Reveal(secret);

        Assert.AreEqual(MapDoorKind.Door, secret.Door);
        Assert.IsNull(secret.NoticeTV, "kept only while secret, as Update does");
    }

    [TestMethod]
    public void AsFound_SecretDoor_AnOrdinaryDoorWithoutItsTV()
    {
        var doc = new MapDocumentDto();
        var secret = MapWallChanges.AddLine(doc, [1, 1, 1, 2], WallKind.SecretDoor).Single();
        secret.NoticeTV = 9;

        var found = MapWallChanges.AsFound(secret);

        Assert.AreEqual(MapDoorKind.Door, found.Door);
        Assert.IsNull(found.NoticeTV);
        Assert.AreEqual(secret.Id, found.Id);
        Assert.AreEqual(MapDoorKind.Secret, secret.Door, "the stored wall stays secret");
    }

    [TestMethod]
    public void Update_Region_KeepsItsNoticeTVWithinBounds()
    {
        var doc = new MapDocumentDto();
        var region = MapRegionChanges.Add(doc, MapRegionShape.Rectangle, [1, 1, 3, 3], 0);
        var settings = MapRegionJson.Copy(region);
        settings.NoticeTV = 0;

        MapRegionChanges.Update(doc, settings, isScene: true);
        Assert.AreEqual(GameRules.MinNoticeTV, doc.Regions.Single().NoticeTV);

        settings.NoticeTV = null;
        MapRegionChanges.Update(doc, settings, isScene: true);
        Assert.IsNull(doc.Regions.Single().NoticeTV, "none: only the GM reveals it");
    }

    [TestMethod]
    public async Task TokenNoticeSetter_Gm_SetsAndClampsAndPlayersCant()
    {
        var w = await SetupAsync();
        var guard = await PlaceAsync(w, w.Guard, 4.5, 5.5);

        var set = await Portal<TokenNoticeSetter>().ExecuteAsync(w.TableId, guard, (int?)99);

        Assert.AreEqual(GameRules.MaxNoticeTV, set.NoticeTV);
        Assert.AreEqual(GameRules.MaxNoticeTV, (await SceneDal.GetTokenAsync(guard))!.NoticeTV);
        Assert.AreEqual(GameRules.MaxNoticeTV, (await ViewAsync(w)).Tokens!.Single(t => t.Name == "Guard").NoticeTV, "the GM sees it");
        await Portal<TokenNoticeSetter>().ExecuteAsync(w.TableId, guard, (int?)null);
        Assert.IsNull((await SceneDal.GetTokenAsync(guard))!.NoticeTV);

        SignInAsPlayer(Alice);
        await Assert.ThrowsAsync<Csla.Security.SecurityException>(() => Portal<TokenNoticeSetter>().ExecuteAsync(w.TableId, guard, (int?)5));
    }

    // ----- Search: what it can find -----

    [TestMethod]
    public async Task SearchAsync_SecretDoorInReachTVReached_FoundAndAnOrdinaryDoorForHerOnly()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.BobPc, 15.5, 5.5);
        var tv = await AwarenessAsync(w) + 1;
        var door = await SecretDoorAsync(w, 3.8, tv);

        var outcome = await AliceSearchesAsync(w, roll: 1);

        Assert.IsTrue(outcome.Made);
        var check = outcome.Checks.Single();
        Assert.AreEqual(door, check.Thing.Id);
        Assert.AreEqual(SceneFindKind.Door, check.Thing.Kind);
        Assert.AreEqual(tv, check.AV, "the roll's total, no light modifier in bright light");
        Assert.IsTrue(check.Found);
        Assert.AreEqual("Alia searches and finds a secret door.", outcome.Message);
        StringAssert.Contains(outcome.GmLine, $"TV {tv}: AV {tv}, found");
        var aliceDoor = (await ViewAsync(w, Alice)).Walls!.SingleOrDefault(x => x.Id == door);
        Assert.IsNotNull(aliceDoor, "her player sees it");
        Assert.AreEqual(WallKind.Door, aliceDoor.Kind, "as an ordinary door");
        Assert.IsNull(aliceDoor.NoticeTV);
        Assert.IsFalse((await ViewAsync(w, Bob)).Walls!.Any(x => x.Id == door), "per-character vision: not Bob's");
        Assert.AreEqual(WallKind.SecretDoor, (await ViewAsync(w)).Walls!.Single(x => x.Id == door).Kind, "the GM still sees a secret door");
    }

    [TestMethod]
    public async Task SearchAsync_SharedVision_TheWholePartySeesWhatSheFound()
    {
        var w = await SetupAsync(mode: SceneVisionMode.Shared);
        await PlaceAsync(w, w.BobPc, 15.5, 5.5);
        var door = await SecretDoorAsync(w, 3.8, await AwarenessAsync(w));

        Assert.IsTrue((await AliceSearchesAsync(w)).Found.Any());

        Assert.AreEqual(WallKind.Door, (await ViewAsync(w, Bob)).Walls!.Single(x => x.Id == door).Kind);
    }

    [TestMethod]
    public async Task SearchAsync_TVNotReached_MissedAndNothingRecorded()
    {
        var w = await SetupAsync();
        var tv = await AwarenessAsync(w) + 1;
        var door = await SecretDoorAsync(w, 3.8, tv);

        var outcome = await AliceSearchesAsync(w, roll: 0);

        Assert.IsTrue(outcome.Made);
        Assert.IsFalse(outcome.Checks.Single().Found);
        Assert.AreEqual("Alia searches and finds nothing.", outcome.Message);
        StringAssert.Contains(outcome.GmLine, $"TV {tv}: AV {tv - 1}, missed");
        Assert.AreEqual(0, (await ExplorationDal.GetFindsAsync(w.SceneId)).Count);
        Assert.IsFalse((await ViewAsync(w, Alice)).Walls!.Any(x => x.Id == door));
    }

    [TestMethod]
    [DataRow(7.0, "out of reach: 6 m from her token's edge")]
    [DataRow(3.8, "no notice TV: only the GM reveals it")]
    public async Task SearchAsync_DoorItCantFind_NothingToCompare(double x, string why)
    {
        var w = await SetupAsync();
        await SecretDoorAsync(w, x, x == 3.8 ? null : 1);

        var outcome = await AliceSearchesAsync(w);

        Assert.IsTrue(outcome.Made, "paid and rolled all the same");
        Assert.AreEqual(0, outcome.Checks.Count, why);
        StringAssert.Contains(outcome.GmLine, "nothing hidden with a notice TV within 4 m in sight");
    }

    [TestMethod]
    public async Task SearchAsync_SecretDoorBehindAWall_NotInSight()
    {
        var w = await SetupAsync();
        await ChangeDocumentAsync(w, d => MapWallChanges.AddLine(d, [3.5, 0, 3.5, 10], WallKind.Wall));
        await SecretDoorAsync(w, 3.8, 1);

        Assert.AreEqual(0, (await AliceSearchesAsync(w)).Checks.Count);
    }

    [TestMethod]
    public async Task SearchAsync_AlreadyFound_NotComparedAgain()
    {
        var w = await SetupAsync();
        await SecretDoorAsync(w, 3.8, 1);
        Assert.IsTrue((await AliceSearchesAsync(w)).Found.Any());

        var again = await AliceSearchesAsync(w);

        Assert.AreEqual(0, again.Checks.Count);
        Assert.AreEqual(1, (await ExplorationDal.GetFindsAsync(w.SceneId)).Count);
    }

    [TestMethod]
    public async Task SearchAsync_TrapRegion_FoundOutlineForHerPlayerOnly()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.BobPc, 15.5, 5.5);
        var pit = await PitAsync(w, await AwarenessAsync(w));

        var outcome = await AliceSearchesAsync(w);

        Assert.AreEqual("Alia searches and finds a trap.", outcome.Message);
        StringAssert.Contains(outcome.GmLine, "Pit TV");
        var found = (await ViewAsync(w, Alice)).FoundRegions!.Single();
        Assert.AreEqual(pit, found.Id);
        Assert.AreEqual(MapRegionShape.Rectangle, found.Shape);
        Assert.AreEqual(0, (await ViewAsync(w, Bob)).FoundRegions!.Count);
        Assert.AreEqual(0, (await ViewAsync(w)).FoundRegions!.Count, "the GM's region tools show every region");
    }

    [TestMethod]
    public async Task SearchAsync_HiddenNpc_ShownToHerPlayerAsFound()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.BobPc, 15.5, 5.5);
        var guard = await PlaceAsync(w, w.Guard, 4.5, 5.5);
        await Portal<TokenNoticeSetter>().ExecuteAsync(w.TableId, guard, (int?)await AwarenessAsync(w));
        Assert.IsFalse((await ViewAsync(w, Alice)).Tokens!.Any(t => t.Name == "Guard"), "hidden before");

        var outcome = await AliceSearchesAsync(w);

        Assert.AreEqual("Alia searches and finds Guard.", outcome.Message);
        var seen = (await ViewAsync(w, Alice)).Tokens!.Single(t => t.Name == "Guard");
        Assert.IsTrue(seen.Found);
        Assert.IsFalse(seen.HiddenFromPlayers);
        Assert.IsNull(seen.NoticeTV, "players never get the TV");
        Assert.IsFalse((await ViewAsync(w, Bob)).Tokens!.Any(t => t.Name == "Guard"));
    }

    [TestMethod]
    public async Task SearchAsync_VisibleNpc_NotAHiddenThing()
    {
        var w = await SetupAsync();
        var guard = await PlaceAsync(w, w.Guard, 4.5, 5.5);
        await Portal<TokenNoticeSetter>().ExecuteAsync(w.TableId, guard, (int?)1);
        await Portal<NpcVisibilitySetter>().ExecuteAsync(w.TableId, w.Guard, true);

        Assert.AreEqual(0, (await AliceSearchesAsync(w)).Checks.Count);
    }

    [TestMethod]
    public async Task SearchAsync_DimLight_MinusTwoOnEachThingsAV()
    {
        var w = await SetupAsync(ambient: 0.5);
        var tv = await AwarenessAsync(w);
        await SecretDoorAsync(w, 3.8, tv);

        var outcome = await AliceSearchesAsync(w, roll: 1);

        var check = outcome.Checks.Single();
        Assert.AreEqual(-2, check.Thing.Light.Value);
        Assert.AreEqual(tv - 1, check.AV, "AS + 1 - 2");
        Assert.IsFalse(check.Found);
        StringAssert.Contains(outcome.GmLine, "-2 AS");
    }

    [TestMethod]
    public async Task SearchAsync_SeveralThings_OneRollComparedWithEach()
    {
        var w = await SetupAsync();
        var awareness = await AwarenessAsync(w);
        await SecretDoorAsync(w, 3.8, awareness);
        await PitAsync(w, awareness + 3);

        var outcome = await AliceSearchesAsync(w, roll: 0);

        Assert.AreEqual(2, outcome.Checks.Count);
        Assert.AreEqual(1, outcome.Checks.Select(c => c.AV).Distinct().Count(), "one roll");
        CollectionAssert.AreEquivalent(new[] { SceneFindKind.Door }, outcome.Found.Select(f => f.Kind).ToArray());
    }

    // ----- Search: paying and refusals -----

    [TestMethod]
    [DataRow(false, 5, 9)]
    [DataRow(true, 4, 10)]
    public async Task SearchAsync_Paid_AsAnActionWithTheCostChosen(bool twoAP, int ap, int fat)
    {
        var w = await SetupAsync();

        var outcome = await AliceSearchesAsync(w, cost: twoAP ? ActionCost.For(ActionCostType.TwoAP) : ActionCost.For(ActionCostType.OneAPOneFat));

        Assert.IsTrue(outcome.Made);
        var alia = await CharacterDal.GetCharacterAsync(w.AlicePc);
        Assert.AreEqual(ap, alia.ActionPointAvailable);
        Assert.AreEqual(fat, alia.FatValue);
        Assert.AreEqual(1, alia.ActionsTakenThisRound);
    }

    [TestMethod]
    public async Task SearchAsync_CantPay_RefusedAndNothingPaid()
    {
        var w = await SetupAsync();
        var dto = await CharacterDal.GetCharacterAsync(w.AlicePc);
        dto.ActionPointAvailable = 0;
        await CharacterDal.SaveCharacterAsync(dto);

        var outcome = await AliceSearchesAsync(w);

        Assert.IsFalse(outcome.Made);
        Assert.IsNotNull(outcome.Refusal);
        Assert.AreEqual(10, (await CharacterDal.GetCharacterAsync(w.AlicePc)).FatValue);
    }

    [TestMethod]
    public async Task SearchAsync_NoTokenOnTheMap_Refused()
    {
        var w = await SetupAsync();
        SignInAsPlayer(Bob);

        var outcome = await Search.SearchAsync(w.TableId, w.BobPc, ActionCost.For(ActionCostType.OneAPOneFat));

        Assert.AreEqual(WallMessages.NoTokenOnMap, outcome.Refusal);
    }

    [TestMethod]
    public async Task SearchAsync_Npc_Refused()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.Guard, 4.5, 5.5);

        var outcome = await Search.SearchAsync(w.TableId, w.Guard, ActionCost.For(ActionCostType.OneAPOneFat));

        Assert.AreEqual(MapSearch.NpcsDontSearch, outcome.Refusal);
    }

    [TestMethod]
    public async Task SearchAsync_NoMapUp_Refused()
    {
        var w = await SetupAsync();
        var other = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Inn", GameMasterId = Gm, CreatedAt = DateTime.UtcNow, Theme = GameSettings.Fantasy,
            Status = TableStatus.Active, StartTimeSeconds = Start
        });
        await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = other.Id, CharacterId = w.BobPc, PlayerId = Bob, JoinedAt = DateTime.UtcNow });
        SignInAsPlayer(Bob);

        var outcome = await Search.SearchAsync(other.Id, w.BobPc, ActionCost.For(ActionCostType.OneAPOneFat));

        Assert.AreEqual(MapSearch.NoMap, outcome.Refusal);
    }

    [TestMethod]
    public async Task SearchAsync_CharacterNotAtTheTable_Refused()
    {
        var w = await SetupAsync();
        var other = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Inn", GameMasterId = Gm, CreatedAt = DateTime.UtcNow, Theme = GameSettings.Fantasy,
            Status = TableStatus.Active, StartTimeSeconds = Start
        });
        SignInAsPlayer(Alice);

        var outcome = await Search.SearchAsync(other.Id, w.AlicePc, ActionCost.For(ActionCostType.OneAPOneFat));

        Assert.AreEqual(MapSearch.NotAtTable, outcome.Refusal);
    }

    [TestMethod]
    public async Task SearchAsync_TableGone_RefusedNotThrown()
    {
        var w = await SetupAsync();
        SignInAsPlayer(Alice);

        var outcome = await Search.SearchAsync(Guid.NewGuid(), w.AlicePc, ActionCost.For(ActionCostType.OneAPOneFat));

        Assert.AreEqual(MapSearch.NotAtTable, outcome.Refusal);
        SignInAsGm();
    }

    [TestMethod]
    public async Task SearchAsync_AnotherPlayersCharacter_Denied()
    {
        var w = await SetupAsync();
        SignInAsPlayer(Bob);

        await Assert.ThrowsAsync<Csla.Security.SecurityException>(() => Search.SearchAsync(w.TableId, w.AlicePc, ActionCost.For(ActionCostType.OneAPOneFat)));
    }

    // ----- A found secret door is a door -----

    [TestMethod]
    public async Task DoorSetter_FoundSecretDoor_HerPlayerOpensItOthersCant()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.BobPc, 2.5, 6.5);
        var door = await SecretDoorAsync(w, 3.8, 1);
        SignInAsPlayer(Alice);
        Assert.AreEqual(WallMessages.DoorGone, await RefusedAsync(() => Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Open)),
            "not before it's found");
        SignInAsGm();
        Assert.IsTrue((await AliceSearchesAsync(w)).Found.Any());

        SignInAsPlayer(Bob);
        Assert.AreEqual(WallMessages.DoorGone, await RefusedAsync(() => Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Open)),
            "per-character vision: Borin didn't find it");
        SignInAsPlayer(Alice);
        await Portal<DoorSetter>().ExecuteAsync(w.TableId, door, MapDoorState.Open);

        SignInAsGm();
        Assert.AreEqual(MapDoorState.Open, (await SceneDal.GetSceneAsync(w.SceneId)).Document.Walls.Single(x => x.Id == door).DoorState);
    }

    [TestMethod]
    public async Task SearchAsync_LongSecretDoorBetweenSamplePoints_FoundAtItsNearestPoint()
    {
        // 4.4 m off a 30 m door (3.9 m from her 1 m token's edge), half way between two points 3 m apart (4.65 m away): only its nearest point is within reach
        var w = await SetupAsync();
        var alia = (await SceneDal.GetTokensAsync(w.SceneId)).Single(t => t.CharacterId == w.AlicePc);
        await SceneDal.MoveTokenAsync(alia.Id, 2, 5.5);
        var id = Guid.Empty;
        await ChangeDocumentAsync(w, d =>
        {
            var door = MapWallChanges.AddLine(d, [0, 8.43, 20, 8.43], WallKind.SecretDoor).Single();
            door.NoticeTV = 1;
            id = door.Id;
        });

        var outcome = await AliceSearchesAsync(w);

        Assert.AreEqual(id, outcome.Checks.Single().Thing.Id);
        Assert.IsTrue(outcome.Checks.Single().Thing.Meters <= GameRules.SearchMeters);
    }

    // ----- A find is shown everywhere the token is (stage 22 review) -----

    [TestMethod]
    public async Task CanReadMapImage_FoundHiddenObjectsArt_TheFindersPlayerOnly()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.BobPc, 15.5, 5.5);
        var image = (await Services!.GetRequiredService<MapImageService>().UploadAsync(new MemoryStream(MapImageHeaderTests.Png(100, 100)))).Image!.Id;
        var chest = (await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, new ObjectTokenSpec { Name = "Chest", X = 4.5, Y = 5.5, ImageId = image, Hidden = true })).TokenId;
        await Portal<TokenNoticeSetter>().ExecuteAsync(w.TableId, chest, (int?)1);
        Assert.AreEqual(MapImageReadStatus.NotAllowed, await ReadImageAsync(Alice, image), "hidden: not before it's found");

        Assert.AreEqual("Alia searches and finds Chest.", (await AliceSearchesAsync(w)).Message);

        var shown = (await ViewAsync(w, Alice)).Tokens!.Single(t => t.Id == chest);
        Assert.AreEqual(MapImageService.UrlFor(image), shown.ImageUrl);
        Assert.AreEqual(MapImageReadStatus.Ok, await ReadImageAsync(Alice, image), "the art of what she found");
        Assert.AreEqual(MapImageReadStatus.NotAllowed, await ReadImageAsync(Bob, image), "per-character vision: not Borin's find");
    }

    private async Task<MapImageReadStatus> ReadImageAsync(int player, int imageId)
    {
        SignInAsPlayer(player);
        try
        {
            await using var read = await Services!.GetRequiredService<MapImageService>().ReadAsync(imageId);
            return read.Status;
        }
        finally
        {
            SignInAsGm();
        }
    }

    [TestMethod]
    public async Task GetFactsAsync_FoundHiddenNpc_FullFactsForTheFindersSideOnly()
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.BobPc, 2.5, 7.5);
        var guard = await PlaceAsync(w, w.Guard, 4.5, 5.5);
        await Portal<TokenNoticeSetter>().ExecuteAsync(w.TableId, guard, (int?)1);
        var queries = Services!.GetRequiredService<MapQueries>();
        SignInAsPlayer(Alice);
        Assert.IsFalse((await queries.GetFactsAsync(w.TableId, w.AlicePc, w.Guard)).Known, "hidden: nothing known before");
        SignInAsGm();

        Assert.IsTrue((await AliceSearchesAsync(w)).Found.Any());

        SignInAsPlayer(Alice);
        var facts = await queries.GetFactsAsync(w.TableId, w.AlicePc, w.Guard);
        Assert.IsTrue(facts.Known, "found: a target like any other");
        Assert.IsFalse(facts.TargetUnseen);
        Assert.IsTrue(facts.Meters > 0);
        Assert.AreEqual(MapSeenLight.Bright, (await queries.GetCheckLightAsync(w.TableId, w.AlicePc, w.Guard, "Guard")).Target);
        CollectionAssert.AreEqual(new[] { w.Guard }, (await queries.FoundCharacterIdsAsync(w.TableId, w.AlicePc)).ToArray());
        SignInAsPlayer(Bob);
        Assert.IsFalse((await queries.GetFactsAsync(w.TableId, w.BobPc, w.Guard)).Known, "per-character vision: not Borin's find");
        Assert.AreEqual(MapSeenLight.Unseen, (await queries.GetCheckLightAsync(w.TableId, w.BobPc, w.Guard, "Guard")).Target);
        Assert.AreEqual(0, (await queries.FoundCharacterIdsAsync(w.TableId, w.BobPc)).Count);
        SignInAsGm();
    }

    [TestMethod]
    public async Task FoundCharacterIdsAsync_AnotherPlayersCharacter_DeniedButTheGmMay()
    {
        var w = await SetupAsync();
        var guard = await PlaceAsync(w, w.Guard, 4.5, 5.5);
        await Portal<TokenNoticeSetter>().ExecuteAsync(w.TableId, guard, (int?)1);
        Assert.IsTrue((await AliceSearchesAsync(w)).Found.Any());
        var queries = Services!.GetRequiredService<MapQueries>();

        SignInAsPlayer(Bob);
        await Assert.ThrowsAsync<Csla.Security.SecurityException>(() => queries.FoundCharacterIdsAsync(w.TableId, w.AlicePc),
            "Bob is at the table but can't learn what Alia found");
        SignInAsGm();
        CollectionAssert.AreEqual(new[] { w.Guard }, (await queries.FoundCharacterIdsAsync(w.TableId, w.AlicePc)).ToArray());
    }

    [TestMethod]
    public async Task SceneView_WholeMapShown_FoundHiddenNpcAndSecretDoorStillShown()
    {
        var w = await SetupAsync();
        var guard = await PlaceAsync(w, w.Guard, 2.5, 3.5);
        await Portal<TokenNoticeSetter>().ExecuteAsync(w.TableId, guard, (int?)1);
        var door = await SecretDoorAsync(w, 3.8, 1);
        Assert.AreEqual(2, (await AliceSearchesAsync(w)).Found.Count());

        await Portal<PlayersSeeAllSetter>().ExecuteAsync(w.TableId, true);

        var hers = await ViewAsync(w, Alice);
        Assert.IsTrue(hers.Tokens!.Single(t => t.Id == guard).Found, "found: shown with the whole map as without it");
        Assert.AreEqual(WallKind.Door, hers.Walls!.Single(x => x.Id == door).Kind);
        var his = await ViewAsync(w, Bob);
        Assert.IsFalse(his.Tokens!.Any(t => t.Id == guard), "per-character vision: not Borin's find");
        Assert.IsFalse(his.Walls!.Any(x => x.Id == door));
    }

    [TestMethod]
    public async Task GetFactsAsync_FoundHiddenNpcInTheWay_CountsAndNamedForTheFindersSideWhoeverAsks()
    {
        // Stage 18 with stage 22: a hidden NPC is never in the way in anyone's facts, unless the attacker's side found it
        var w = await SetupAsync();
        await PlaceAsync(w, w.BobPc, 7.5, 5.5);
        var guard = await PlaceAsync(w, w.Guard, 4.5, 5.5);
        await Portal<TokenNoticeSetter>().ExecuteAsync(w.TableId, guard, (int?)1);
        var queries = Services!.GetRequiredService<MapQueries>();
        SignInAsPlayer(Alice);
        Assert.AreEqual(0, (await queries.GetFactsAsync(w.TableId, w.AlicePc, w.BobPc)).InTheWay.Count, "hidden: not in the way");
        SignInAsGm();
        Assert.AreEqual(0, (await queries.GetFactsAsync(w.TableId, w.AlicePc, w.BobPc)).InTheWay.Count, "nor for the GM");

        Assert.IsTrue((await AliceSearchesAsync(w)).Found.Any());

        SignInAsPlayer(Alice);
        var hers = (await queries.GetFactsAsync(w.TableId, w.AlicePc, w.BobPc)).InTheWay.Single();
        Assert.AreEqual(w.Guard, hers.CharacterId);
        Assert.IsTrue(hers.Named, "found and seen: named");
        SignInAsGm();
        Assert.AreEqual(w.Guard, (await queries.GetFactsAsync(w.TableId, w.AlicePc, w.BobPc)).InTheWay.Single().CharacterId,
            "the GM building Alia's attack gets the same facts");
        SignInAsPlayer(Bob);
        Assert.AreEqual(0, (await queries.GetFactsAsync(w.TableId, w.BobPc, w.AlicePc)).InTheWay.Count,
            "per-character vision: not Borin's find");
        SignInAsGm();
    }

    [TestMethod]
    public async Task MapUpAsync_MapUpOrNot_WhetherTheSearchTileShows()
    {
        var w = await SetupAsync();
        SignInAsPlayer(Alice);
        Assert.IsTrue(await Search.MapUpAsync(w.TableId));
        SignInAsGm();
        await Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.None, 0);
        SignInAsPlayer(Alice);
        Assert.IsFalse(await Search.MapUpAsync(w.TableId));
        SignInAsPlayer(999);
        Assert.IsFalse(await Search.MapUpAsync(w.TableId), "not at the table");
        SignInAsGm();
    }

    // ----- Hidden again: finds are forgotten (stage 22 review) -----

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task NpcHiddenAgain_ByTheGm_FindsForgotten(bool batch)
    {
        var w = await SetupAsync();
        var guard = await PlaceAsync(w, w.Guard, 4.5, 5.5);
        await Portal<TokenNoticeSetter>().ExecuteAsync(w.TableId, guard, (int?)1);
        Assert.IsTrue((await AliceSearchesAsync(w)).Found.Any());
        await Portal<NpcVisibilitySetter>().ExecuteAsync(w.TableId, w.Guard, true);
        Assert.AreEqual(1, (await ExplorationDal.GetFindsAsync(w.SceneId)).Count, "revealed: nothing forgotten yet");

        if (batch)
            await Services!.GetRequiredService<BatchActionService>().ToggleVisibilityAsync(
                new BatchActionRequest { TableId = w.TableId, CharacterIds = [w.Guard], VisibilityTarget = false });
        else
            await Portal<NpcVisibilitySetter>().ExecuteAsync(w.TableId, w.Guard, false);

        Assert.AreEqual(0, (await ExplorationDal.GetFindsAsync(w.SceneId)).Count);
        Assert.IsFalse((await ViewAsync(w, Alice)).Tokens!.Any(t => t.Name == "Guard"), "hidden again: a search must find it again");
        Assert.AreEqual(1, (await AliceSearchesAsync(w)).Checks.Count, "and can");
    }

    [TestMethod]
    public async Task ObjectHiddenAgain_ByTheGm_FindsForgotten()
    {
        var w = await SetupAsync();
        var chest = (await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, new ObjectTokenSpec { Name = "Chest", X = 4.5, Y = 5.5, Hidden = true })).TokenId;
        await Portal<TokenNoticeSetter>().ExecuteAsync(w.TableId, chest, (int?)1);
        Assert.IsTrue((await AliceSearchesAsync(w)).Found.Any());
        var spec = ObjectTokenSpec.From((await ViewAsync(w)).Tokens!.Single(t => t.Id == chest));
        spec.Name = "Old chest";
        await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, spec);
        Assert.AreEqual(1, (await ExplorationDal.GetFindsAsync(w.SceneId)).Count, "edited while hidden: still found");

        spec.Hidden = false;
        await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, spec);
        spec.Hidden = true;
        await Portal<ObjectTokenEditor>().ExecuteAsync(w.TableId, spec);

        Assert.AreEqual(0, (await ExplorationDal.GetFindsAsync(w.SceneId)).Count);
        Assert.IsFalse((await ViewAsync(w, Alice)).Tokens!.Any(t => t.Id == chest));
    }

    [TestMethod]
    public async Task DoorMadeSecretAgain_ByTheGm_FindsForgotten()
    {
        var w = await SetupAsync();
        var door = await SecretDoorAsync(w, 3.8, 1);
        Assert.IsTrue((await AliceSearchesAsync(w)).Found.Any());
        async Task SetKindAsync(MapDoorKind kind)
        {
            var wall = (await SceneDal.GetSceneAsync(w.SceneId)).Document.Walls.Single(x => x.Id == door);
            var settings = MapWallSettings.From(wall, wall.DoorState);
            settings.Door = kind;
            settings.NoticeTV = 1;
            await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, w.SceneId, settings);
        }
        await SetKindAsync(MapDoorKind.Secret);
        Assert.AreEqual(1, (await ExplorationDal.GetFindsAsync(w.SceneId)).Count, "edited while secret: still found");

        await SetKindAsync(MapDoorKind.Door);
        await SetKindAsync(MapDoorKind.Secret);

        Assert.AreEqual(0, (await ExplorationDal.GetFindsAsync(w.SceneId)).Count);
        Assert.IsFalse((await ViewAsync(w, Alice)).Walls!.Any(x => x.Id == door));
    }

    [TestMethod]
    public async Task DoorMadeSecretAgain_TwoScenesFromOneMap_OnlyThatScenesFindsForgotten()
    {
        var w = await SetupAsync();
        var mapId = (await SceneDal.GetSceneAsync(w.SceneId)).SourceMapId!.Value;
        await Portal<MapWallEditor>().ExecuteAsync(mapId, new double[] { 3.8, 5, 3.8, 6 }, WallKind.SecretDoor);
        var first = (await Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.FromMap, mapId)).SceneId!.Value;
        var second = (await Portal<SceneActivator>().ExecuteAsync(w.TableId, SceneActivation.FromMap, mapId)).SceneId!.Value;
        var door = (await SceneDal.GetSceneAsync(first)).Document.Walls.Single(x => x.Door == MapDoorKind.Secret).Id;
        Assert.AreEqual(door, (await SceneDal.GetSceneAsync(second)).Document.Walls.Single(x => x.Door == MapDoorKind.Secret).Id,
            "scenes from one map share wall ids");
        foreach (var sceneId in new[] { first, second })
            await ExplorationDal.AddFindsAsync([new SceneFindDto { SceneId = sceneId, CharacterId = w.AlicePc, Kind = SceneFindKind.Door, ThingId = door, GameTime = Start }]);
        async Task SetKindAsync(MapDoorKind kind)
        {
            var wall = (await SceneDal.GetSceneAsync(first)).Document.Walls.Single(x => x.Id == door);
            var settings = MapWallSettings.From(wall, wall.DoorState);
            settings.Door = kind;
            settings.NoticeTV = 1;
            await Portal<SceneWallEditor>().ExecuteAsync(w.TableId, first, settings);
        }

        await SetKindAsync(MapDoorKind.Door);
        await SetKindAsync(MapDoorKind.Secret);

        Assert.AreEqual(0, (await ExplorationDal.GetFindsAsync(first)).Count, "secret again on this scene: forgotten");
        Assert.AreEqual(door, (await ExplorationDal.GetFindsAsync(second)).Single().ThingId, "the other scene's find is left alone");
    }

    // ----- The finds are kept with the scene's cached vision (stage 22 review) -----

    [TestMethod]
    public async Task GetAsync_DoorFound_SameStateWithTheNewFinds()
    {
        var w = await SetupAsync();
        var door = await SecretDoorAsync(w, 3.8, 1);
        var visibility = Services!.GetRequiredService<SceneVisibility>();
        var before = await visibility.GetAsync(await SceneDal.GetSceneAsync(w.SceneId), await SceneDal.GetTokensAsync(w.SceneId), Start);

        Assert.IsTrue((await AliceSearchesAsync(w, cost: ActionCost.For(ActionCostType.TwoAP))).Found.Any());

        var after = await visibility.GetAsync(await SceneDal.GetSceneAsync(w.SceneId), await SceneDal.GetTokensAsync(w.SceneId), Start);
        Assert.AreSame(before, after, "a found door changes what a view adds, not what is seen: nothing computed again");
        Assert.IsTrue(after.Finds.Known([w.AlicePc], false, SceneFindKind.Door).Contains(door), "with the finds as they are now");
        Assert.AreEqual(WallKind.Door, (await ViewAsync(w, Alice)).Walls!.Single(x => x.Id == door).Kind);
    }

    [TestMethod]
    public async Task GetAsync_FindsCached_ReadAgainOnceChanged()
    {
        var w = await SetupAsync();
        var visibility = Services!.GetRequiredService<SceneVisibility>();
        var cache = Services!.GetRequiredService<SceneVisionCache>();
        async Task<SceneVision> GetAsync() =>
            await visibility.GetAsync(await SceneDal.GetSceneAsync(w.SceneId), await SceneDal.GetTokensAsync(w.SceneId), Start);
        Assert.IsFalse((await GetAsync()).Finds.Any);
        var region = Guid.NewGuid();
        await ExplorationDal.AddFindsAsync([new SceneFindDto { SceneId = w.SceneId, CharacterId = w.AlicePc, Kind = SceneFindKind.Region, ThingId = region, GameTime = Start }]);

        Assert.IsFalse((await GetAsync()).Finds.Any, "kept with the scene: not read on each view");
        cache.FindsChanged(w.SceneId);
        Assert.IsTrue((await GetAsync()).Finds.Known([w.AlicePc], false, SceneFindKind.Region).Contains(region), "read again once changed");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task FogEditor_Reset_ForgetsTheirFinds(bool party)
    {
        var w = await SetupAsync();
        await PlaceAsync(w, w.BobPc, 2.5, 7.5);
        await SecretDoorAsync(w, 3.8, 1);
        Assert.IsTrue((await AliceSearchesAsync(w)).Found.Any());
        await ExplorationDal.AddFindsAsync([new SceneFindDto { SceneId = w.SceneId, CharacterId = w.BobPc, Kind = SceneFindKind.Region, ThingId = Guid.NewGuid(), GameTime = Start }]);

        await Portal<FogEditor>().ExecuteAsync(w.TableId, party ? FogEditor.Party : w.AlicePc);

        var left = await ExplorationDal.GetFindsAsync(w.SceneId);
        if (party)
            Assert.AreEqual(0, left.Count);
        else
            Assert.AreEqual(w.BobPc, left.Single().CharacterId, "only hers");
    }

    // ----- What is stored -----

    [TestMethod]
    public async Task Finds_SceneOrCharacterDeleted_DeletedWithIt()
    {
        var w = await SetupAsync();
        await ExplorationDal.AddFindsAsync([
            new SceneFindDto { SceneId = w.SceneId, CharacterId = w.AlicePc, Kind = SceneFindKind.Door, ThingId = Guid.NewGuid(), GameTime = Start },
            new SceneFindDto { SceneId = w.SceneId, CharacterId = w.BobPc, Kind = SceneFindKind.Token, ThingId = Guid.NewGuid(), GameTime = Start }
        ]);
        Assert.AreEqual(2, (await ExplorationDal.GetFindsAsync(w.SceneId)).Count);

        await CharacterDal.DeleteCharacterAsync(w.BobPc);
        Assert.AreEqual(w.AlicePc, (await ExplorationDal.GetFindsAsync(w.SceneId)).Single().CharacterId);

        await SceneDal.DeleteSceneAsync(w.SceneId);
        Assert.AreEqual(0, (await ExplorationDal.GetFindsAsync(w.SceneId)).Count);
    }

    [TestMethod]
    public async Task AddFindsAsync_SameFindTwice_KeptOnce()
    {
        var w = await SetupAsync();
        var find = new SceneFindDto { SceneId = w.SceneId, CharacterId = w.AlicePc, Kind = SceneFindKind.Region, ThingId = Guid.NewGuid(), GameTime = Start };

        await ExplorationDal.AddFindsAsync([find]);
        await ExplorationDal.AddFindsAsync([find]);

        var stored = (await ExplorationDal.GetFindsAsync(w.SceneId)).Single();
        Assert.AreEqual(find.ThingId, stored.ThingId);
        Assert.AreEqual(SceneFindKind.Region, stored.Kind);
    }

    [TestMethod]
    [DataRow(true, 2)]
    [DataRow(false, 1)]
    public void Known_SharedOrNot_TheirFindsOrTheParty(bool shared, int expected)
    {
        var finds = SceneFinds.Of([
            new SceneFindDto { SceneId = 1, CharacterId = 1, Kind = SceneFindKind.Door, ThingId = Guid.NewGuid() },
            new SceneFindDto { SceneId = 1, CharacterId = 2, Kind = SceneFindKind.Door, ThingId = Guid.NewGuid() },
            new SceneFindDto { SceneId = 1, CharacterId = 1, Kind = SceneFindKind.Token, ThingId = Guid.NewGuid() }
        ]);

        Assert.AreEqual(expected, finds.Known([1], shared, SceneFindKind.Door).Count);
    }
}
