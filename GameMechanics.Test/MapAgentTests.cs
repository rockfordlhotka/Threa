using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Agents;
using GameMechanics.Map;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Battle map stage 10 (design/BATTLE_MAP.md "NPC agents (MCP)", "Built (stage 10)"): an NPC's own
/// sight and last-seen markers (<c>get_surroundings</c>), its moves (<c>move</c>, made at once since Rocky
/// 2026-12-07, with a GM-only notice: the way round walls, into reach, metered with a sprint when needed)
/// and attacks on targets it doesn't see refused.
/// </summary>
[TestClass]
public class MapAgentTests : TestBase
{
    private const double Mps = 1.5;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private ISceneDal SceneDal => Services!.GetRequiredService<ISceneDal>();
    private ITableDal TableDal => Services!.GetRequiredService<ITableDal>();
    private ISceneExplorationDal ExplorationDal => Services!.GetRequiredService<ISceneExplorationDal>();
    private NpcAgentActions Actions => Services!.GetRequiredService<NpcAgentActions>();
    private NpcProposalQueue Queue => Services!.GetRequiredService<NpcProposalQueue>();

    private sealed record World(Guid TableId, int Goblin, int Alia, int Borin);

    /// <summary>
    /// An active table (in combat when <paramref name="combat"/>) with a Goblin NPC (6 AP, 10 FAT) and
    /// two player characters, Alia and Borin; no map up. Signed in as the table's NPC agent.
    /// </summary>
    private async Task<World> SetupAsync(bool combat = true)
    {
        InitServices();
        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        async Task<int> NewAsync(string name, bool npc)
        {
            var c = portal.Create(42);
            c.Name = name;
            c.IsNpc = npc;
            return (await c.SaveAsync()).Id;
        }
        var goblin = await NewAsync("Goblin", npc: true);
        var alia = await NewAsync("Alia", npc: false);
        var borin = await NewAsync("Borin", npc: false);
        var table = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, IsInCombat = combat, CurrentRound = 1,
            StartTimeSeconds = 1_000_000
        });
        foreach (var id in new[] { goblin, alia, borin })
            await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = id, PlayerId = 42, JoinedAt = DateTime.UtcNow });
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await characterDal.GetCharacterAsync(goblin);
        // Max AP comes from total skill levels
        dto.Skills[0].Level += 200;
        dto.ActionPointMax = 10;
        dto.ActionPointAvailable = 6;
        dto.FatValue = 10;
        await characterDal.SaveCharacterAsync(dto);
        Actions.PollInterval = TimeSpan.FromMilliseconds(10);
        SignInAsAgent(table.Id);
        return new World(table.Id, goblin, alia, borin);
    }

    /// <summary>Puts up a 20 × 20 scene (1.5 m squares) with these walls and tokens (positions in squares).</summary>
    private Task<int> SceneAsync(Guid tableId, IEnumerable<MapWallDto> walls, params (int CharacterId, double X, double Y)[] tokens) =>
        SceneWithSquaresAsync(tableId, Mps, walls, tokens);

    /// <summary><see cref="SceneAsync"/> with squares of <paramref name="metersPerSquare"/>.</summary>
    private async Task<int> SceneWithSquaresAsync(Guid tableId, double metersPerSquare, IEnumerable<MapWallDto> walls,
        params (int CharacterId, double X, double Y)[] tokens)
    {
        var scene = await SceneDal.AddSceneAsync(new SceneDto
        {
            TableId = tableId,
            Name = "Keep",
            Document = new MapDocumentDto
            {
                Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 20, MetersPerSquare = metersPerSquare },
                Walls = walls.ToList()
            }
        });
        foreach (var (id, x, y) in tokens)
            await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = id, Name = $"#{id}", X = x, Y = y });
        await TableDal.SetActiveSceneAsync(tableId, scene.Id);
        return scene.Id;
    }

    private static MapWallDto Wall(double ax, double ay, double bx, double by) =>
        new() { Id = Guid.NewGuid(), A = new() { X = ax, Y = ay }, B = new() { X = bx, Y = by } };

    private static MapWallDto Door(double ax, double ay, double bx, double by, MapDoorState state) =>
        new() { Id = Guid.NewGuid(), A = new() { X = ax, Y = ay }, B = new() { X = bx, Y = by }, Door = MapDoorKind.Door, DoorState = state };

    private static MapWallDto Door(Guid id, double ax, double ay, double bx, double by, MapDoorState state,
        MapDoorKind kind = MapDoorKind.Door) =>
        new() { Id = id, A = new() { X = ax, Y = ay }, B = new() { X = bx, Y = by }, Door = kind, DoorState = state };

    // The room with a door of this id in its east wall (a secret one when asked)
    private static List<MapWallDto> RoomWith(Guid doorId, MapDoorState state, MapDoorKind kind = MapDoorKind.Door) =>
    [
        Wall(0, 0, 4, 0), Wall(0, 4, 4, 4), Wall(0, 0, 0, 4),
        Wall(4, 0, 4, 1.5), Wall(4, 2.5, 4, 4),
        Door(doorId, 4, 1.5, 4, 2.5, state, kind)
    ];

    // A closed room from (0, 0) to (4, 4) squares, its east wall a door in the middle (y 1.5 to 2.5)
    private static List<MapWallDto> Room(MapDoorState? door) =>
    [
        Wall(0, 0, 4, 0), Wall(0, 4, 4, 4), Wall(0, 0, 0, 4),
        Wall(4, 0, 4, 1.5), Wall(4, 2.5, 4, 4),
        door is { } state ? Door(4, 1.5, 4, 2.5, state) : Wall(4, 1.5, 4, 2.5)
    ];

    private async Task<SceneTokenDto> TokenOfAsync(int sceneId, int characterId) =>
        (await SceneDal.GetTokensAsync(sceneId)).Single(t => t.CharacterId == characterId);

    private TriggerPromptQueue Prompts => Services!.GetRequiredService<TriggerPromptQueue>();

    /// <summary>The Goblin's move, made at once (Rocky 2026-12-07): no proposal waits for the GM.</summary>
    private async Task<AgentActionResult> MoveNowAsync(World w, NpcMoveRequest request, int? npcId = null)
    {
        var result = await Actions.MoveAsync(w.TableId, npcId ?? w.Goblin, request, null);
        Assert.AreEqual(0, Queue.GetPending(w.TableId).Count, "Not a proposal: nothing waits for the GM");
        Assert.IsNull(result.ProposalId);
        return result;
    }

    /// <summary>The GM's notices of the agent's moves (the map panel's notices, GM only).</summary>
    private List<TriggerPrompt> MoveNotices(World w) =>
        Prompts.GetPending(w.TableId).Where(p => p.IsNotice && p.Summary.Contains("(agent) moved")).ToList();

    private async Task<CharacterEdit> GoblinAsync(World w) =>
        await Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(w.Goblin);

    // ----- get_surroundings -----

    [TestMethod]
    public async Task GetSurroundings_NoMapUp_SaysSo()
    {
        var w = await SetupAsync();

        var s = await Actions.GetSurroundingsAsync(w.TableId, w.Goblin);

        Assert.IsFalse(s.OnMap);
        StringAssert.Contains(s.Message, "no battle map");
    }

    [TestMethod]
    public async Task GetSurroundings_NoToken_SaysSo()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, [], (w.Alia, 5.5, 1.5));

        var s = await Actions.GetSurroundingsAsync(w.TableId, w.Goblin);

        Assert.IsFalse(s.OnMap);
        StringAssert.Contains(s.Message, "Goblin has no token");
    }

    [TestMethod]
    public async Task GetSurroundings_SeenTokens_WithDistanceBearingAndReach_NotThoseBehindWalls()
    {
        var w = await SetupAsync();
        // Alia 4 squares east (6 m between middles, 5 m edge to edge); Borin behind a wall to the south
        await SceneAsync(w.TableId, [Wall(0, 4, 20, 4)], (w.Goblin, 1.5, 1.5), (w.Alia, 5.5, 1.5), (w.Borin, 1.5, 6.5));

        var s = await Actions.GetSurroundingsAsync(w.TableId, w.Goblin);

        Assert.IsTrue(s.OnMap);
        Assert.IsTrue(s.InCombat);
        Assert.AreEqual((1.5, 1.5), (s.X, s.Y));
        var alia = s.Sees.Single();
        Assert.AreEqual(w.Alia, alia.CharacterId);
        Assert.AreEqual("PlayerCharacter", alia.Kind);
        Assert.AreEqual(5.0, alia.Meters, 1e-9);
        Assert.AreEqual(3, alia.RangeValue, "√5 rounded up");
        Assert.AreEqual(90, alia.Bearing);
        Assert.AreEqual("E", alia.Compass);
        Assert.AreEqual("None", alia.Cover);
        Assert.IsFalse(alia.InMeleeReach);
        Assert.AreEqual(0, s.LastSeen.Count, "Borin was never seen: no marker, no position");
        Assert.AreEqual(4, s.Movement!.LimitMeters);
        Assert.AreEqual(4.0, s.Movement.LeftMeters, 1e-9);
        Assert.AreEqual("Sprint", s.Movement.NextSprint);
        Assert.AreEqual(9, s.Movement.SprintLimitMeters);
        Assert.IsNull(s.Movement.SprintRefusal);
    }

    [TestMethod]
    public async Task GetSurroundings_TargetSlipsOutOfSight_LastSeenWhereItWas_NotWhereItIs()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, [Wall(0, 4, 20, 4)], (w.Goblin, 1.5, 1.5), (w.Alia, 5.5, 1.5));
        Assert.AreEqual(1, (await Actions.GetSurroundingsAsync(w.TableId, w.Goblin)).Sees.Count);

        // Alia goes behind the wall, and time passes
        await SceneDal.MoveTokenAsync((await TokenOfAsync(sceneId, w.Alia)).Id, 9.5, 8.5);
        var table = await TableDal.GetTableAsync(w.TableId);
        table.CurrentRound += 2;
        await TableDal.SaveTableAsync(table);
        var s = await Actions.GetSurroundingsAsync(w.TableId, w.Goblin);

        Assert.AreEqual(0, s.Sees.Count);
        var marker = s.LastSeen.Single();
        Assert.AreEqual(w.Alia, marker.CharacterId);
        Assert.AreEqual((5.5, 1.5), (marker.X, marker.Y), "where it was last seen, not where it is");
        Assert.AreEqual(90, marker.Bearing);
        Assert.AreEqual(6, marker.SecondsAgo);
        Assert.AreEqual("2 rounds ago", marker.Ago);
        // The NPC's record is its own: the party's views never use it
        Assert.IsFalse((await ExplorationDal.GetExplorationAsync(sceneId)).Any(r => r.CharacterId == w.Goblin));
        Assert.AreEqual(w.Goblin, (await ExplorationDal.GetExplorationAsync(sceneId, npcs: true)).Single().CharacterId);
    }

    [TestMethod]
    public async Task GetSurroundings_HiddenNpcAndDark_SeenOnlyWhereItCanSee()
    {
        var w = await SetupAsync();
        // In the dark it sees only 1.5 m round it: Alia next to it, not Borin further off
        var scene = await SceneDal.AddSceneAsync(new SceneDto
        {
            TableId = w.TableId, Name = "Cellar",
            Document = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 20, MetersPerSquare = Mps }, AmbientLight = 0 }
        });
        foreach (var (id, x) in new[] { (w.Goblin, 1.5), (w.Alia, 2.5), (w.Borin, 6.5) })
            await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = id, Name = "t", X = x, Y = 1.5 });
        await TableDal.SetActiveSceneAsync(w.TableId, scene.Id);

        var s = await Actions.GetSurroundingsAsync(w.TableId, w.Goblin);

        Assert.AreEqual(w.Alia, s.Sees.Single().CharacterId);
        Assert.IsTrue(s.Sees.Single().InMeleeReach);
    }

    [TestMethod]
    public async Task GetSurroundings_Doors_TheOnesItSees()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, Room(MapDoorState.Closed), (w.Goblin, 1.5, 1.5));

        var s = await Actions.GetSurroundingsAsync(w.TableId, w.Goblin);

        var door = s.Doors.Single();
        Assert.AreEqual("Closed", door.State);
        Assert.AreEqual((4.0, 2.0), (door.X, door.Y));
        Assert.AreEqual("E", NpcMapQueries.Compass(door.Bearing));
    }

    [TestMethod]
    public async Task GetSurroundings_NotTheTablesNpc_Refused()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5));

        await Assert.ThrowsAsync<AgentAccessException>(() => Actions.GetSurroundingsAsync(w.TableId, w.Alia));
    }

    // ----- set_door -----

    /// <summary>The agent's door use, made at once (as a move is): no proposal waits for the GM.</summary>
    private async Task<AgentActionResult> SetDoorNowAsync(World w, MapDoorState state, Guid? door = null)
    {
        var result = await Actions.SetDoorAsync(w.TableId, w.Goblin, state, door);
        Assert.AreEqual(nameof(AgentActionOutcome.Done), result.Outcome, result.Message);
        Assert.IsNull(result.ProposalId);
        Assert.IsEmpty(Queue.GetPending(w.TableId), "Not a proposal: nothing waits for the GM");
        return result;
    }

    private async Task<MapDoorState> DoorStateAsync(int sceneId, Guid doorId) =>
        (await SceneDal.GetSceneAsync(sceneId)).Document.Walls.Single(x => x.Id == doorId).DoorState;

    [TestMethod]
    public async Task SetDoor_AClosedDoorInReach_OpenedAndClosedAtOnce_LogsTheLine()
    {
        var w = await SetupAsync();
        var doorId = Guid.NewGuid();
        var sceneId = await SceneAsync(w.TableId, RoomWith(doorId, MapDoorState.Closed), (w.Goblin, 3.5, 2.0));
        var lines = new List<ActivityLogMessage>();
        var updates = new List<MapUpdateMessage>();
        using (Services!.GetRequiredService<IActivityLogService>().Subscribe(w.TableId, lines.Add))
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(w.TableId, updates.Add))
        {
            var opened = await SetDoorNowAsync(w, MapDoorState.Open);
            Assert.AreEqual("Goblin opens the door.", opened.Message);
            Assert.AreEqual(MapDoorState.Open, await DoorStateAsync(sceneId, doorId));
            var closed = await SetDoorNowAsync(w, MapDoorState.Closed);
            Assert.AreEqual("Goblin closes the door.", closed.Message);
            Assert.AreEqual(MapDoorState.Closed, await DoorStateAsync(sceneId, doorId));
            // Already in that state: the result says so, nothing changes, nothing new is logged
            var again = await SetDoorNowAsync(w, MapDoorState.Closed);
            StringAssert.Contains(again.Message, "already closed");
        }

        Assert.AreEqual(2, lines.Count, string.Join(" | ", lines.Select(l => l.Message)));
        Assert.AreEqual("Goblin opens the door.", lines[0].Message);
        Assert.AreEqual("Goblin closes the door.", lines[1].Message);
        Assert.IsTrue(lines.All(l => l.Source == "Goblin"));
        Assert.IsTrue(lines.All(l => !l.GmOnly), "a visible NPC's door use is the table's");
        Assert.IsTrue(updates.Count(u => u.Kind == MapUpdateKind.WallsChanged && u.SceneId == sceneId) >= 2,
            "the table's map views redraw");
        Assert.AreEqual(6, (await GoblinAsync(w)).ActionPoints.Available, "Free: no AP");
    }

    [TestMethod]
    public async Task SetDoor_TooFar_Refused_NamedAndNearestSaysSo()
    {
        var w = await SetupAsync();
        var doorId = Guid.NewGuid();
        var sceneId = await SceneAsync(w.TableId, RoomWith(doorId, MapDoorState.Closed), (w.Goblin, 1.5, 1.5));

        var nearest = await Assert.ThrowsAsync<AgentActionException>(() =>
            Actions.SetDoorAsync(w.TableId, w.Goblin, MapDoorState.Open, null));
        StringAssert.Contains(nearest.Message, "can't reach any door");

        var named = await Assert.ThrowsAsync<AgentActionException>(() =>
            Actions.SetDoorAsync(w.TableId, w.Goblin, MapDoorState.Open, doorId));
        StringAssert.Contains(named.Message, "too far");

        Assert.AreEqual(MapDoorState.Closed, await DoorStateAsync(sceneId, doorId));
        Assert.IsEmpty(Queue.GetPending(w.TableId));
    }

    [TestMethod]
    public async Task SetDoor_LockedDoor_Refused()
    {
        var w = await SetupAsync();
        var doorId = Guid.NewGuid();
        var sceneId = await SceneAsync(w.TableId, RoomWith(doorId, MapDoorState.Locked), (w.Goblin, 3.5, 2.0));

        var ex = await Assert.ThrowsAsync<AgentActionException>(() =>
            Actions.SetDoorAsync(w.TableId, w.Goblin, MapDoorState.Open, null));

        StringAssert.Contains(ex.Message, "locked");
        StringAssert.Contains(ex.Message, "only the GM can unlock it");
        Assert.AreEqual(MapDoorState.Locked, await DoorStateAsync(sceneId, doorId));
    }

    [TestMethod]
    public async Task SetDoor_LockedState_Refused()
    {
        var w = await SetupAsync();
        var doorId = Guid.NewGuid();
        await SceneAsync(w.TableId, RoomWith(doorId, MapDoorState.Closed), (w.Goblin, 3.5, 2.0));

        var ex = await Assert.ThrowsAsync<AgentActionException>(() =>
            Actions.SetDoorAsync(w.TableId, w.Goblin, MapDoorState.Locked, null));

        Assert.AreEqual(WallMessages.OnlyGmLocks, ex.Message);
    }

    [TestMethod]
    public async Task SetDoor_SecretDoorItSees_Opens()
    {
        var w = await SetupAsync();
        var doorId = Guid.NewGuid();
        var sceneId = await SceneAsync(w.TableId, RoomWith(doorId, MapDoorState.Closed, MapDoorKind.Secret), (w.Goblin, 3.5, 2.0));

        var result = await SetDoorNowAsync(w, MapDoorState.Open);

        Assert.AreEqual("Goblin opens the door.", result.Message);
        Assert.AreEqual(MapDoorState.Open, await DoorStateAsync(sceneId, doorId));
    }

    [TestMethod]
    public async Task SetDoor_HiddenNpc_TheLineIsGmOnly()
    {
        var w = await SetupAsync();
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await characterDal.GetCharacterAsync(w.Goblin);
        dto.VisibleToPlayers = false;
        await characterDal.SaveCharacterAsync(dto);
        await SceneAsync(w.TableId, RoomWith(Guid.NewGuid(), MapDoorState.Closed), (w.Goblin, 3.5, 2.0));

        var lines = new List<ActivityLogMessage>();
        using (Services!.GetRequiredService<IActivityLogService>().Subscribe(w.TableId, lines.Add))
            await SetDoorNowAsync(w, MapDoorState.Open);

        Assert.AreEqual("Goblin opens the door.", lines.Single().Message);
        Assert.IsTrue(lines.Single().GmOnly, "a hidden NPC's door use is the GM's to see");
    }

    [TestMethod]
    public async Task SetDoor_TokensLocked_Refused()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, RoomWith(Guid.NewGuid(), MapDoorState.Closed), (w.Goblin, 3.5, 2.0));
        SignIn(42, GameMechanics.Player.Roles.GameMaster);
        await Services!.GetRequiredService<IDataPortal<TokenLockSetter>>().ExecuteAsync(w.TableId, true);
        SignInAsAgent(w.TableId);

        var ex = await Assert.ThrowsAsync<AgentActionException>(() =>
            Actions.SetDoorAsync(w.TableId, w.Goblin, MapDoorState.Open, null));

        Assert.AreEqual(SceneMessages.TokensLocked, ex.Message);
    }

    [TestMethod]
    public async Task SetDoor_InCombatNpcCantAct_Refused()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, RoomWith(Guid.NewGuid(), MapDoorState.Closed), (w.Goblin, 3.5, 2.0));
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await characterDal.GetCharacterAsync(w.Goblin);
        dto.IsPassedOut = true;
        await characterDal.SaveCharacterAsync(dto);

        var ex = await Assert.ThrowsAsync<AgentActionException>(() =>
            Actions.SetDoorAsync(w.TableId, w.Goblin, MapDoorState.Open, null));

        StringAssert.Contains(ex.Message, "Goblin is passed out");
        StringAssert.Contains(ex.Message, "can't open or close a door");
    }

    [TestMethod]
    public async Task SetDoor_DeadNpcOutOfCombat_Refused()
    {
        var w = await SetupAsync(combat: false);
        await SceneAsync(w.TableId, RoomWith(Guid.NewGuid(), MapDoorState.Closed), (w.Goblin, 3.5, 2.0));
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await characterDal.GetCharacterAsync(w.Goblin);
        dto.IsPassedOut = true;
        await characterDal.SaveCharacterAsync(dto);

        var ex = await Assert.ThrowsAsync<AgentActionException>(() =>
            Actions.SetDoorAsync(w.TableId, w.Goblin, MapDoorState.Open, null));

        StringAssert.Contains(ex.Message, "Goblin is passed out: it can't open or close a door");
    }

    [TestMethod]
    public async Task SetDoor_ADoorItDoesntSee_Refused()
    {
        var w = await SetupAsync();
        // The room's door is 2.5 m off in the dark: the Goblin doesn't see it, so it can't name it
        var scene = await SceneDal.AddSceneAsync(new SceneDto
        {
            TableId = w.TableId, Name = "Cell",
            Document = new MapDocumentDto
            {
                Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 20, MetersPerSquare = Mps }, AmbientLight = 0,
                Walls = RoomWith(Guid.NewGuid(), MapDoorState.Closed)
            }
        });
        await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = w.Goblin, Name = "g", X = 1.5, Y = 1.5 });
        await TableDal.SetActiveSceneAsync(w.TableId, scene.Id);

        var ex = await Assert.ThrowsAsync<AgentActionException>(() =>
            Actions.SetDoorAsync(w.TableId, w.Goblin, MapDoorState.Open, null));
        StringAssert.Contains(ex.Message, "can't reach any door");

        var named = await Assert.ThrowsAsync<AgentActionException>(() =>
            Actions.SetDoorAsync(w.TableId, w.Goblin, MapDoorState.Open,
                scene.Document.Walls.Single(x => x.Door == MapDoorKind.Door).Id));
        StringAssert.Contains(named.Message, "doesn't see that door");
    }

    // ----- move -----

    [TestMethod]
    public async Task Move_TowardSeenTarget_MovesAtOnceIntoReach_Metered()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 4.5, 1.5));

        var result = await MoveNowAsync(w, new NpcMoveRequest { TowardCharacterId = w.Alia });

        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.AreEqual("Goblin moved toward Alia (3 m, now within reach), now at (3.5, 1.5). Moved 3 of 4 m this round.", result.Message);
        var token = await TokenOfAsync(sceneId, w.Goblin);
        Assert.AreEqual((3.5, 1.5), (token.X, token.Y));
        Assert.AreEqual(3.0, token.MovedThisRound, 1e-9, "metered like a player's move");
        var goblin = await GoblinAsync(w);
        Assert.AreEqual(6, goblin.ActionPoints.Available, "free positioning costs nothing");
    }

    [TestMethod]
    public async Task Move_PastFreePositioning_SprintPaidByTheNpc()
    {
        var w = await SetupAsync();
        // Into Alia's reach is 6 squares: 9 m
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 8.5, 1.5));

        var result = await MoveNowAsync(w, new NpcMoveRequest { TowardCharacterId = w.Alia });

        Assert.AreEqual("Done", result.Outcome, result.Message);
        StringAssert.Contains(result.Message, "(9 m, now within reach)");
        StringAssert.Contains(result.Message, "it sprinted");
        StringAssert.Contains(result.Message, "Moved 9 of 9 m this round");
        var token = await TokenOfAsync(sceneId, w.Goblin);
        Assert.AreEqual((7.5, 1.5), (token.X, token.Y));
        Assert.AreEqual(TokenRoundSprint.Sprint, token.RoundSprint);
        var goblin = await GoblinAsync(w);
        Assert.AreEqual(5, goblin.ActionPoints.Available);
        Assert.AreEqual(9, goblin.Fatigue.Value);
        StringAssert.Contains(MoveNotices(w).Single().Actions.Single(), "sprinted (1 AP + 1 FAT)");
    }

    [TestMethod]
    public async Task Move_PastASprint_StopsShort_SaysAFullRoundSprintWouldGoFurther()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 19.5, 1.5));

        var result = await MoveNowAsync(w, new NpcMoveRequest { TowardCharacterId = w.Alia });

        StringAssert.Contains(result.Message, "Goblin moved toward Alia (9 m), now at (7.5, 1.5); 16.5 m short of the whole way");
        StringAssert.Contains(result.Message, "sprint \"fullround\" would allow 25 m this round");
        StringAssert.Contains(result.Message, "it sprinted");
        Assert.AreEqual(7.5, (await TokenOfAsync(sceneId, w.Goblin)).X);
    }

    [TestMethod]
    public async Task Move_FullRoundSprintAllowed_TakesItAndStopsShort()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 19.5, 1.5));

        var result = await MoveNowAsync(w, new NpcMoveRequest { TowardCharacterId = w.Alia, Sprint = NpcSprintPolicy.FullRound });

        StringAssert.Contains(result.Message, "(24 m), now at (17.5, 1.5); 1.5 m short of the whole way");
        StringAssert.Contains(result.Message, "it took a full-round sprint");
        var token = await TokenOfAsync(sceneId, w.Goblin);
        Assert.AreEqual(TokenRoundSprint.FullRound, token.RoundSprint);
        StringAssert.Contains(MoveNotices(w).Single().Actions.Single(), "full-round sprint (1 AP + 1 FAT)");
    }

    [TestMethod]
    public async Task Move_NoMovementLeftThisRound_Refused()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 19.5, 1.5));
        await MoveNowAsync(w, new NpcMoveRequest { TowardCharacterId = w.Alia });

        // Its sprint's 9 m are spent, and it may not sprint again
        var ex = await Assert.ThrowsAsync<AgentActionException>(() =>
            Actions.MoveAsync(w.TableId, w.Goblin, new NpcMoveRequest { TowardCharacterId = w.Alia }, null));

        StringAssert.Contains(ex.Message, "Goblin has no movement left this round (9 of 9 m");
        Assert.AreEqual(7.5, (await TokenOfAsync(sceneId, w.Goblin)).X, "the refused move moves nothing");
        Assert.AreEqual(5, (await GoblinAsync(w)).ActionPoints.Available, "nor pays anything more");
        Assert.AreEqual(1, MoveNotices(w).Single().Times, "the GM is told of the move made only");
    }

    [TestMethod]
    public async Task Move_TwoAtOnceForOneNpc_TheSecondPlansFromWhereTheFirstLeftIt()
    {
        var w = await SetupAsync();
        // Into Alia's reach is 9 m: the first move sprints there; the second, run after it, finds it already in reach
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 8.5, 1.5));
        async Task<string> MoveAsync()
        {
            try
            {
                return (await Actions.MoveAsync(w.TableId, w.Goblin, new NpcMoveRequest { TowardCharacterId = w.Alia }, null)).Outcome;
            }
            catch (AgentActionException ex)
            {
                return ex.Message;
            }
        }

        var outcomes = await Task.WhenAll(MoveAsync(), MoveAsync());

        Assert.AreEqual(1, outcomes.Count(o => o == "Done"), string.Join(" | ", outcomes));
        StringAssert.Contains(outcomes.Single(o => o != "Done"), "already within reach of Alia");
        var token = await TokenOfAsync(sceneId, w.Goblin);
        Assert.AreEqual((7.5, 1.5), (token.X, token.Y));
        Assert.AreEqual(9.0, token.MovedThisRound, 1e-9, "metered once");
        Assert.AreEqual(5, (await GoblinAsync(w)).ActionPoints.Available, "one sprint paid");
        Assert.AreEqual(1, MoveNotices(w).Single().Times);
        Assert.IsFalse(NpcAgentActions.HasMoveGate(w.TableId, w.Goblin), "the gate goes once no move holds it");
    }

    [TestMethod]
    public async Task Move_NoticeMerged_KeepsItsId_GmsOkStillDismissesIt()
    {
        var w = await SetupAsync(combat: false);
        await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5));
        await MoveNowAsync(w, new NpcMoveRequest { ToX = 4.5, ToY = 1.5 });
        var first = MoveNotices(w).Single().Id;

        await MoveNowAsync(w, new NpcMoveRequest { ToX = 4.5, ToY = 4.5 });

        var merged = MoveNotices(w).Single();
        Assert.AreEqual(first, merged.Id, "the GM's OK on the notice they see still finds it");
        Assert.AreEqual(2, merged.Times);
        SignIn(42, GameMechanics.Player.Roles.GameMaster);
        await Services!.GetRequiredService<IDataPortal<TriggerResolver>>().ExecuteAsync(w.TableId, first, false);
        Assert.AreEqual(0, MoveNotices(w).Count);
    }

    [TestMethod]
    public async Task Move_AutomaticTriggerMovesItOn_ResultSaysWhereItIsNow()
    {
        var w = await SetupAsync(combat: false);
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5));
        // A teleport pad on the way: entering it moves the token to (12.5, 8.5)
        var scene = await SceneDal.GetSceneAsync(sceneId);
        scene.Document.Regions.Add(new MapRegionDto
        {
            Id = Guid.NewGuid(), Name = "Pad", Shape = MapRegionShape.Rectangle,
            Points = [new() { X = 4, Y = 0 }, new() { X = 6, Y = 3 }],
            Triggers = [new MapRegionTriggerDto { Id = Guid.NewGuid(), When = MapTriggerWhen.TokenEnters, Automatic = true, MoveToPoint = new() { X = 12.5, Y = 8.5 } }]
        });
        await SceneDal.SaveSceneDocumentAsync(scene);

        var result = await MoveNowAsync(w, new NpcMoveRequest { ToX = 5.5, ToY = 1.5 });

        var token = await TokenOfAsync(sceneId, w.Goblin);
        Assert.AreEqual((12.5, 8.5), (token.X, token.Y), "the pad moved it on");
        StringAssert.Contains(result.Message, "now at (12.5, 8.5)");
        StringAssert.Contains(MoveNotices(w).Single().Actions.Single(), "now at (12.5, 8.5)");
    }

    [TestMethod]
    public async Task Move_StoppedBeforeItsFirstStep_SaysItDidntMove()
    {
        var w = await SetupAsync(combat: false);
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5));
        // A stop region whose edge is right in front of it: stopped where it stands
        var scene = await SceneDal.GetSceneAsync(sceneId);
        scene.Document.Regions.Add(new MapRegionDto
        {
            Id = Guid.NewGuid(), Name = "Pit", Shape = MapRegionShape.Rectangle,
            Points = [new() { X = 1.55, Y = 0 }, new() { X = 6, Y = 3 }],
            Triggers = [new MapRegionTriggerDto { Id = Guid.NewGuid(), When = MapTriggerWhen.TokenEnters, StopToken = true }]
        });
        await SceneDal.SaveSceneDocumentAsync(scene);

        var result = await MoveNowAsync(w, new NpcMoveRequest { ToX = 5.5, ToY = 1.5 });

        Assert.AreEqual($"Goblin didn't move to (5.5, 1.5): {RegionMessages.Stopped}", result.Message);
        var token = await TokenOfAsync(sceneId, w.Goblin);
        Assert.AreEqual(1.5, token.X, 0.05, "short of the edge: a hair's breadth at most");
        StringAssert.StartsWith(MoveNotices(w).Single().Actions.Single(), "tried to move to (5.5, 1.5), but was stopped where it stood at (1.5, 1.5)");
    }

    [TestMethod]
    [DataRow(1.5, 1.5, 4.5, 1.5, "east ")]
    [DataRow(1.5, 4.5, 1.5, 1.5, "north ")]
    [DataRow(2.5, 2.5, 2.5, 2.5, "")]
    public void Heading_FromTo_CompassWordOrNothingWhenItDidntMove(double fx, double fy, double tx, double ty, string heading) =>
        Assert.AreEqual(heading, NpcAgentActions.Heading(new MapPoint(fx, fy), new MapPoint(tx, ty)));

    [TestMethod]
    public async Task Move_InCombatNpcCantAct_Refused()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 8.5, 1.5));
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await characterDal.GetCharacterAsync(w.Goblin);
        dto.IsPassedOut = true;
        await characterDal.SaveCharacterAsync(dto);

        var ex = await Assert.ThrowsAsync<AgentActionException>(() =>
            Actions.MoveAsync(w.TableId, w.Goblin, new NpcMoveRequest { TowardCharacterId = w.Alia }, null));

        StringAssert.Contains(ex.Message, "Goblin can't move this round");
        Assert.AreEqual(1.5, (await TokenOfAsync(sceneId, w.Goblin)).X);
        Assert.AreEqual(0, MoveNotices(w).Count, "nothing moved: the GM isn't told of a move");
    }

    [TestMethod]
    public async Task Move_PlayerCharacter_Refused_TokenNotMoved()
    {
        var w = await SetupAsync(combat: false);
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 5.5, 1.5));

        await Assert.ThrowsAsync<AgentAccessException>(() =>
            Actions.MoveAsync(w.TableId, w.Alia, new NpcMoveRequest { ToX = 8.5, ToY = 1.5 }, null));

        var alia = await TokenOfAsync(sceneId, w.Alia);
        Assert.AreEqual((5.5, 1.5), (alia.X, alia.Y));
        Assert.AreEqual(0, MoveNotices(w).Count);
    }

    [TestMethod]
    public async Task Move_GmNotice_SaysHowFarWhichWayAndWhatItPaid_MergedPerNpc()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 8.5, 1.5));

        await MoveNowAsync(w, new NpcMoveRequest { TowardCharacterId = w.Alia });
        var notice = MoveNotices(w).Single();
        Assert.AreEqual("Goblin (agent) moved", notice.Summary);
        Assert.AreEqual("9 m east toward Alia, now within reach, sprinted (1 AP + 1 FAT)", notice.Actions.Single());

        // Out of combat, a second move: the same notice, the move added to it
        var table = await TableDal.GetTableAsync(w.TableId);
        table.IsInCombat = false;
        await TableDal.SaveTableAsync(table);
        await MoveNowAsync(w, new NpcMoveRequest { ToX = 7.5, ToY = 5.5, Facing = 180 });
        notice = MoveNotices(w).Single();
        Assert.AreEqual(2, notice.Times);
        Assert.AreEqual("6 m south to (7.5, 5.5), faces S (180°)", notice.Actions[^1]);
    }

    [TestMethod]
    public async Task Move_HiddenNpc_GmNoticeOnly_NothingInTheTablesLog()
    {
        var w = await SetupAsync();
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await characterDal.GetCharacterAsync(w.Goblin);
        dto.VisibleToPlayers = false;
        await characterDal.SaveCharacterAsync(dto);
        await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 8.5, 1.5));

        var lines = new List<string>();
        using (Services!.GetRequiredService<GameMechanics.Messaging.IActivityLogService>().Subscribe(w.TableId, m => lines.Add(m.Message)))
            await MoveNowAsync(w, new NpcMoveRequest { TowardCharacterId = w.Alia });

        Assert.AreEqual(0, lines.Count, "players read the table's log: " + string.Join(" | ", lines));
        StringAssert.Contains(MoveNotices(w).Single().Actions.Single(), "sprinted");
    }

    [TestMethod]
    public async Task Move_VisibleNpcSprints_TheTablesLogHasOnlyTheSprint()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 8.5, 1.5));

        var lines = new List<string>();
        using (Services!.GetRequiredService<GameMechanics.Messaging.IActivityLogService>().Subscribe(w.TableId, m => lines.Add(m.Message)))
            await MoveNowAsync(w, new NpcMoveRequest { TowardCharacterId = w.Alia });

        Assert.IsTrue(lines.Any(l => l.Contains("Goblin sprints")), string.Join(" | ", lines));
        Assert.IsFalse(lines.Any(l => l.Contains("(agent)")), "the GM's line isn't the table's");
    }

    [TestMethod]
    public async Task Move_NoSprint_StopsWhereTheRoundsMovementEnds_OnASquare()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 12.5, 1.5));

        var result = await MoveNowAsync(w, new NpcMoveRequest { TowardCharacterId = w.Alia, Sprint = NpcSprintPolicy.None });

        Assert.AreEqual("Done", result.Outcome, result.Message);
        StringAssert.Contains(result.Message, "(3 m), now at (3.5, 1.5); 12 m short of the whole way (it doesn't sprint");
        var token = await TokenOfAsync(sceneId, w.Goblin);
        Assert.AreEqual((3.5, 1.5), (token.X, token.Y), "4 m allowed: the last whole square within it");
        Assert.AreEqual(6, (await GoblinAsync(w)).ActionPoints.Available);
    }

    [TestMethod]
    public async Task Move_ToAPointBehindAWall_GoesAroundIt()
    {
        var w = await SetupAsync(combat: false);
        // A wall from the top edge down to y 4 between the Goblin and the point
        var sceneId = await SceneAsync(w.TableId, [Wall(3, 0, 3, 4)], (w.Goblin, 1.5, 1.5));

        var result = await MoveNowAsync(w, new NpcMoveRequest { ToX = 5.5, ToY = 1.5 });

        StringAssert.Contains(result.Message, "Goblin moved to (5.5, 1.5)");
        Assert.AreEqual("Done", result.Outcome, result.Message);
        var token = await TokenOfAsync(sceneId, w.Goblin);
        Assert.AreEqual((5.5, 1.5), (token.X, token.Y));
        Assert.AreEqual(0, token.MovedThisRound, "out of combat nothing is metered");
    }

    [TestMethod]
    public async Task Move_RoundAWallIntoAStopRegion_TriggerFires_StopsAtTheEdgeOnTheSecondLeg()
    {
        var w = await SetupAsync(combat: false);
        var sceneId = await SceneAsync(w.TableId, [Wall(3, 0, 3, 4)], (w.Goblin, 1.5, 1.5));
        // A trap round the corner, on the way's second leg
        var scene = await SceneDal.GetSceneAsync(sceneId);
        scene.Document.Regions.Add(new MapRegionDto
        {
            Id = Guid.NewGuid(), Name = "Pit trap", Shape = MapRegionShape.Rectangle,
            Points = [new() { X = 4, Y = 0 }, new() { X = 7, Y = 3 }],
            Triggers = [new MapRegionTriggerDto { Id = Guid.NewGuid(), When = MapTriggerWhen.TokenEnters, StopToken = true }]
        });
        await SceneDal.SaveSceneDocumentAsync(scene);

        var result = await MoveNowAsync(w, new NpcMoveRequest { ToX = 5.5, ToY = 1.5 });

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var token = await TokenOfAsync(sceneId, w.Goblin);
        // Told as a player's move is told: where it stopped, never the region or the trap
        StringAssert.Contains(result.Message, $"but stopped at ({MapMovement.M(token.X)}, {MapMovement.M(token.Y)}) after ");
        StringAssert.Contains(result.Message, $" m: {RegionMessages.Stopped}");
        Assert.IsFalse(result.Message.Contains("Pit"), result.Message);
        var stored = await SceneDal.GetSceneAsync(sceneId);
        Assert.IsFalse(RegionTriggers.Inside(stored.Document, stored.Document.Regions[0], token.X, token.Y), "stopped at the edge");
        Assert.IsTrue(token.X > 3, "past the wall, on the second leg");
        // The GM gets the trigger's prompt as for a player, and the move's notice
        StringAssert.Contains(Prompts.GetPending(w.TableId).Single(p => !p.IsNotice).Summary, "stopped at the edge");
        StringAssert.Contains(MoveNotices(w).Single().Actions.Single(), "stopped at");
    }

    [TestMethod]
    public async Task Move_ToATakenSquare_NamesOnlyWhoTheNpcSees()
    {
        var w = await SetupAsync();
        // Borin in sight; Alia behind a wall
        await SceneAsync(w.TableId, [Wall(0, 4, 20, 4)], (w.Goblin, 1.5, 1.5), (w.Borin, 5.5, 1.5), (w.Alia, 5.5, 8.5));

        var seen = await Assert.ThrowsAsync<AgentActionException>(() =>
            Actions.MoveAsync(w.TableId, w.Goblin, new NpcMoveRequest { ToX = 5.5, ToY = 1.5 }, null));
        var unseen = await Assert.ThrowsAsync<AgentActionException>(() =>
            Actions.MoveAsync(w.TableId, w.Goblin, new NpcMoveRequest { ToX = 5.5, ToY = 8.5 }, null));

        Assert.AreEqual("Borin is there.", seen.Message);
        Assert.AreEqual("That square is taken.", unseen.Message, "an unseen token isn't named");
    }

    [TestMethod]
    public async Task Move_OutOfADarkRoom_ADoorItDoesntSee_NotNamed()
    {
        var w = await SetupAsync();
        // The room's door is 2.5 m off in the dark: the Goblin doesn't see it, so it isn't told of it
        var scene = await SceneDal.AddSceneAsync(new SceneDto
        {
            TableId = w.TableId, Name = "Cell",
            Document = new MapDocumentDto
            {
                Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 20, MetersPerSquare = Mps }, AmbientLight = 0,
                Walls = Room(MapDoorState.Closed)
            }
        });
        await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = w.Goblin, Name = "g", X = 1.5, Y = 1.5 });
        await TableDal.SetActiveSceneAsync(w.TableId, scene.Id);

        var ex = await Assert.ThrowsAsync<AgentActionException>(() =>
            Actions.MoveAsync(w.TableId, w.Goblin, new NpcMoveRequest { ToX = 6.5, ToY = 2 }, null));

        StringAssert.Contains(ex.Message, "can't find a way there");
        Assert.IsFalse(ex.Message.Contains("door"), ex.Message);
    }

    [TestMethod]
    [DataRow(0L, "just now")]
    [DataRow(3L, "1 round ago")]
    [DataRow(120L, "2 minutes ago")]
    [DataRow(3600L, "1 hour ago")]
    [DataRow(7300L, "2 hours ago")]
    public void Ago_Seconds_Words(long seconds, string words) => Assert.AreEqual(words, NpcMapQueries.Ago(seconds));

    [TestMethod]
    public async Task Move_OutOfAClosedRoom_ThroughALockedDoor_Refused()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, Room(MapDoorState.Locked), (w.Goblin, 1.5, 1.5));

        var ex = await Assert.ThrowsAsync<AgentActionException>(() =>
            Actions.MoveAsync(w.TableId, w.Goblin, new NpcMoveRequest { ToX = 6.5, ToY = 2 }, null));

        StringAssert.Contains(ex.Message, "a closed door is in the way");
        Assert.AreEqual(0, Queue.GetPending(w.TableId).Count, "Nothing goes to the GM");
    }

    [TestMethod]
    public async Task Move_ThroughAnOpenDoor_Allowed_NoWayWithoutOne_Refused()
    {
        var w = await SetupAsync(combat: false);
        await SceneAsync(w.TableId, Room(door: null), (w.Goblin, 1.5, 1.5));

        var ex = await Assert.ThrowsAsync<AgentActionException>(() =>
            Actions.MoveAsync(w.TableId, w.Goblin, new NpcMoveRequest { ToX = 6.5, ToY = 2 }, null));
        StringAssert.Contains(ex.Message, "can't find a way there");

        var w2 = await SetupAsync(combat: false);
        var sceneId = await SceneAsync(w2.TableId, Room(MapDoorState.Open), (w2.Goblin, 1.5, 1.5));
        var result = await MoveNowAsync(w2, new NpcMoveRequest { ToX = 6.5, ToY = 3.5 });
        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.AreEqual((6.5, 3.5), ((await TokenOfAsync(sceneId, w2.Goblin)).X, (await TokenOfAsync(sceneId, w2.Goblin)).Y));
    }

    [TestMethod]
    public async Task Move_NoMapUp_Refused()
    {
        var w = await SetupAsync();

        var ex = await Assert.ThrowsAsync<AgentActionException>(() =>
            Actions.MoveAsync(w.TableId, w.Goblin, new NpcMoveRequest { ToX = 2, ToY = 2 }, null));

        StringAssert.Contains(ex.Message, "no battle map");
    }

    [TestMethod]
    public async Task Move_TowardOneItHasNeverSeen_Refused_TowardOneItLostSight_GoesToWhereItWas()
    {
        var w = await SetupAsync(combat: false);
        var sceneId = await SceneAsync(w.TableId, [Wall(0, 4, 20, 4)], (w.Goblin, 1.5, 1.5), (w.Alia, 5.5, 1.5), (w.Borin, 1.5, 8.5));

        var never = await Assert.ThrowsAsync<AgentActionException>(() =>
            Actions.MoveAsync(w.TableId, w.Goblin, new NpcMoveRequest { TowardCharacterId = w.Borin }, null));
        StringAssert.Contains(never.Message, "doesn't see Borin");

        await Actions.GetSurroundingsAsync(w.TableId, w.Goblin);
        await SceneDal.MoveTokenAsync((await TokenOfAsync(sceneId, w.Alia)).Id, 9.5, 8.5);
        var result = await MoveNowAsync(w, new NpcMoveRequest { TowardCharacterId = w.Alia });

        StringAssert.Contains(result.Message, "toward where it last saw Alia");
        Assert.AreEqual("Done", result.Outcome, result.Message);
        var token = await TokenOfAsync(sceneId, w.Goblin);
        Assert.AreEqual((5.5, 1.5), (token.X, token.Y), "to the last-seen spot, not to where Alia is");
    }

    [TestMethod]
    public async Task Move_GmLockedTokens_Refused()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5));
        await SceneDal.SetTokensLockedAsync(sceneId, true);

        var ex = await Assert.ThrowsAsync<AgentActionException>(() =>
            Actions.MoveAsync(w.TableId, w.Goblin, new NpcMoveRequest { ToX = 2.5, ToY = 1.5 }, null));

        Assert.AreEqual(SceneMessages.TokensLocked, ex.Message);
        var token = await TokenOfAsync(sceneId, w.Goblin);
        Assert.AreEqual((1.5, 1.5), (token.X, token.Y));
        Assert.AreEqual(0, MoveNotices(w).Count);
    }

    [TestMethod]
    public async Task TokenMover_Agent_MovesItsNpcsNotPlayerCharacters()
    {
        var w = await SetupAsync(combat: false);
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 5.5, 1.5));
        var mover = Services!.GetRequiredService<IDataPortal<TokenMover>>();

        var moved = await mover.ExecuteAsync(w.TableId, (await TokenOfAsync(sceneId, w.Goblin)).Id, new[] { new MapPoint(2.5, 1.5) });
        Assert.IsTrue(moved.Moved);

        var aliaToken = (await TokenOfAsync(sceneId, w.Alia)).Id;
        await Assert.ThrowsAsync<Csla.Security.SecurityException>(() =>
            mover.ExecuteAsync(w.TableId, aliaToken, new[] { new MapPoint(6.5, 1.5) }));
    }

    [TestMethod]
    public async Task Move_TowardTarget_InACorridor_NeverEndsOnItsToken_NoFreeSquareRefused()
    {
        var w = await SetupAsync();
        // A corridor one square high, closed at x 5: Borin stands before Alia, so no free square is in her reach
        List<MapWallDto> corridor = [Wall(0, 1, 5, 1), Wall(0, 2, 5, 2), Wall(0, 1, 0, 2), Wall(5, 1, 5, 2)];
        await SceneAsync(w.TableId, corridor, (w.Goblin, 0.5, 1.5), (w.Borin, 3.5, 1.5), (w.Alia, 4.5, 1.5));

        var ex = await Assert.ThrowsAsync<AgentActionException>(() =>
            Actions.MoveAsync(w.TableId, w.Goblin, new NpcMoveRequest { TowardCharacterId = w.Alia }, null));

        StringAssert.Contains(ex.Message, "can't get within reach of Alia");
        Assert.AreEqual(0, Queue.GetPending(w.TableId).Count);
    }

    [TestMethod]
    public async Task Move_CutShortOntoAnotherToken_StopsOnAFreeSquare()
    {
        var w = await SetupAsync();
        // 4 m of free positioning ends on the second square, where Borin stands
        var sceneId = await SceneAsync(w.TableId, [Wall(0, 3, 20, 3)], (w.Goblin, 1.5, 1.5), (w.Borin, 3.5, 1.5), (w.Alia, 12.5, 1.5));

        var result = await MoveNowAsync(w, new NpcMoveRequest { TowardCharacterId = w.Alia, Sprint = NpcSprintPolicy.None });

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var token = await TokenOfAsync(sceneId, w.Goblin);
        Assert.AreNotEqual((3.5, 1.5), (token.X, token.Y), "not on Borin's square");
        Assert.IsTrue(token.X > 1.5, "it still moved on");
    }

    [TestMethod]
    public async Task Move_DifficultTerrainOnlyFurtherOn_TheWalkedPartGetsTheFullAllowance()
    {
        var w = await SetupAsync();
        var scene = await SceneDal.AddSceneAsync(new SceneDto
        {
            TableId = w.TableId, Name = "Marsh",
            Document = new MapDocumentDto
            {
                Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 20, MetersPerSquare = Mps },
                Regions = [new MapRegionDto { Shape = MapRegionShape.Rectangle, Terrain = MapTerrain.Difficult, Points = [new() { X = 8, Y = 0 }, new() { X = 10, Y = 4 }] }]
            }
        });
        await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = w.Goblin, Name = "g", X = 1.5, Y = 1.5 });
        await TableDal.SetActiveSceneAsync(w.TableId, scene.Id);

        var result = await MoveNowAsync(w, new NpcMoveRequest { ToX = 12.5, ToY = 1.5, Sprint = NpcSprintPolicy.None });

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var token = await TokenOfAsync(scene.Id, w.Goblin);
        Assert.AreEqual((3.5, 1.5), (token.X, token.Y), "4 m, not the 1 m difficult terrain would allow");
        Assert.IsFalse(token.RoundDifficultTerrain);
    }

    [TestMethod]
    public async Task GetSurroundings_LooksOverTime_LostTokenDatesFromTheLastLookThatSawIt()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, [Wall(0, 4, 20, 4)], (w.Goblin, 1.5, 1.5), (w.Alia, 5.5, 1.5));
        async Task AtRoundAsync(int round)
        {
            var table = await TableDal.GetTableAsync(w.TableId);
            table.CurrentRound = round;
            await TableDal.SaveTableAsync(table);
        }

        Assert.AreEqual(1, (await Actions.GetSurroundingsAsync(w.TableId, w.Goblin)).Sees.Count); // T = 0
        await AtRoundAsync(21);                                                                     // T = 60 s, nothing moved
        Assert.AreEqual(1, (await Actions.GetSurroundingsAsync(w.TableId, w.Goblin)).Sees.Count);
        await SceneDal.MoveTokenAsync((await TokenOfAsync(sceneId, w.Alia)).Id, 9.5, 8.5);
        await AtRoundAsync(24);                                                                     // T = 69 s
        var s = await Actions.GetSurroundingsAsync(w.TableId, w.Goblin);

        Assert.AreEqual(9, s.LastSeen.Single().SecondsAgo, "last seen at the 60 s look, not the first");
        Assert.AreEqual("3 rounds ago", s.LastSeen.Single().Ago);
    }

    [TestMethod]
    public async Task FogEditor_AnNpc_Refused_ItsMemoryStaysItsOwn()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 5.5, 1.5));
        await Actions.GetSurroundingsAsync(w.TableId, w.Goblin);

        SignIn(42, GameMechanics.Player.Roles.GameMaster);
        var fog = Services!.GetRequiredService<IDataPortal<FogEditor>>();
        var ex = await Assert.ThrowsAsync<DataPortalException>(() =>
            fog.ExecuteAsync(w.TableId, w.Goblin, FogEditKind.Reveal, new[] { 5.0, 5 }, 1.0));
        Assert.AreEqual(FogEditor.NpcsNotBrushed, ex.BusinessExceptionMessage);
        await fog.ExecuteAsync(w.TableId, FogEditor.Party, FogEditKind.Reset, new[] { 1.0, 1 }, 1.0);

        var npcRow = (await ExplorationDal.GetExplorationAsync(sceneId, npcs: true)).Single();
        Assert.AreEqual(w.Goblin, npcRow.CharacterId);
        Assert.AreEqual(1, npcRow.LastSeen.Count, "the party's reset leaves the NPC's memory alone");
        // A row's IsNpc never changes, whoever saves it
        await ExplorationDal.SaveExplorationAsync(new SceneExplorationDto { SceneId = sceneId, CharacterId = w.Goblin, IsNpc = false, Mask = npcRow.Mask, Columns = npcRow.Columns, Rows = npcRow.Rows, CellSize = npcRow.CellSize });
        Assert.IsTrue((await ExplorationDal.GetExplorationAsync(sceneId, npcs: true)).Single().IsNpc);
        Assert.IsFalse((await ExplorationDal.GetExplorationAsync(sceneId)).Any(r => r.CharacterId == w.Goblin));
    }

    // ----- attack -----

    [TestMethod]
    public async Task Attack_TargetInTheDark_TheNpcDoesntSeeIt_Refused()
    {
        var w = await SetupAsync();
        // Open ground in the dark: a line of sight, but the Goblin sees only 1.5 m round it
        var scene = await SceneDal.AddSceneAsync(new SceneDto
        {
            TableId = w.TableId, Name = "Cellar",
            Document = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 20, MetersPerSquare = Mps }, AmbientLight = 0 }
        });
        await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = w.Goblin, Name = "g", X = 1.5, Y = 1.5 });
        await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = w.Alia, Name = "a", X = 4.5, Y = 1.5 });
        await TableDal.SetActiveSceneAsync(w.TableId, scene.Id);
        // In range, in line of sight
        await GiveGoblinBowAsync(w);

        var ex = await Assert.ThrowsAsync<AgentActionException>(() => Actions.AttackAsync(w.TableId, w.Goblin, w.Alia, "Straight bow", null));

        StringAssert.Contains(ex.Message, "Goblin can't see Alia");
        StringAssert.Contains(ex.Message, "GM can allow it");
        Assert.AreEqual(0, Queue.GetPending(w.TableId).Count);
    }

    // ----- Stage 17: reach (Rocky 2026-12-08) -----

    /// <summary>Gives the Goblin a loaded bow.</summary>
    private async Task GiveGoblinBowAsync(World w)
    {
        var bow = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Straight bow", ItemType = ItemType.Weapon, WeaponType = WeaponType.Bow, EquipmentSlot = EquipmentSlot.MainHand,
            Range = 7, DamageClass = 1, DamageType = "Piercing", IsActive = true,
            CustomProperties = "{\"isRangedWeapon\":true,\"rangedSkill\":\"Bows\",\"shortRange\":4,\"mediumRange\":5,\"longRange\":6,\"extremeRange\":7,\"capacity\":1}"
        });
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        var item = await itemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = bow.Id, OwnerCharacterId = w.Goblin, StackSize = 1, CustomProperties = "{\"loadedAmmo\":1}"
        });
        await itemDal.EquipItemAsync(item.Id, [EquipmentSlot.MainHand]);
    }

    /// <summary>Gives the Goblin a melee weapon in <paramref name="slot"/> (a spear reaches Range 2).</summary>
    private async Task GiveGoblinAsync(World w, string name, int reach, EquipmentSlot slot = EquipmentSlot.MainHand)
    {
        var template = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = name, ItemType = ItemType.Weapon, WeaponType = reach > 1 ? WeaponType.Polearm : WeaponType.Sword, Reach = reach,
            EquipmentSlot = slot, RelatedSkill = reach > 1 ? "Polearms" : "Swords", DamageClass = 1, DamageType = "Piercing", IsActive = true
        });
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        var item = await itemDal.AddItemAsync(new CharacterItem { Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = w.Goblin, StackSize = 1 });
        await itemDal.EquipItemAsync(item.Id, [slot]);
    }

    private async Task<NpcProposal> ProposalAsync(World w, Task<AgentActionResult> call)
    {
        for (int i = 0; i < 200; i++)
        {
            if (call.IsFaulted)
                await call;
            if (Queue.GetPending(w.TableId).FirstOrDefault() is { } proposal)
                return proposal;
            await Task.Delay(10);
        }
        throw new AssertFailedException("No proposal reached the GM.");
    }

    [TestMethod]
    [DataRow(false, 1, 1.25, false)]
    [DataRow(true, 2, 4.25, true)]
    public async Task GetSurroundings_LongestMeleeReach_InMeleeReachByIt(bool spear, int reach, double reachMeters, bool inReach)
    {
        var w = await SetupAsync();
        // Alia 3 squares east: 3.5 m edge to edge
        await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 4.5, 1.5));
        await GiveGoblinAsync(w, "Short sword", 1);
        if (spear)
            await GiveGoblinAsync(w, "Spear", 2, EquipmentSlot.OffHand);

        var s = await Actions.GetSurroundingsAsync(w.TableId, w.Goblin);

        Assert.AreEqual(reach, s.MeleeReach);
        Assert.AreEqual(reachMeters, s.MeleeReachMeters, 1e-9);
        Assert.AreEqual(inReach, s.Sees.Single().InMeleeReach);
    }

    [TestMethod]
    public async Task Move_TowardWithASpear_StopsWithinItsReach()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 6.5, 1.5));
        await GiveGoblinAsync(w, "Spear", 2);

        var result = await MoveNowAsync(w, new NpcMoveRequest { TowardCharacterId = w.Alia });

        Assert.AreEqual("Done", result.Outcome, result.Message);
        StringAssert.Contains(result.Message, "(3 m, now within reach), now at (3.5, 1.5)");
        Assert.AreEqual((3.5, 1.5), ((await TokenOfAsync(sceneId, w.Goblin)).X, (await TokenOfAsync(sceneId, w.Goblin)).Y),
            "4.25 m reach: it stops 3.5 m from Alia, not next to her");
    }

    [TestMethod]
    public async Task Move_TowardWithASpear_AlreadyWithinItsReach_Refused()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 4.5, 1.5));
        await GiveGoblinAsync(w, "Spear", 2);

        var ex = await Assert.ThrowsAsync<AgentActionException>(() => Actions.MoveAsync(w.TableId, w.Goblin, new NpcMoveRequest { TowardCharacterId = w.Alia }, null));

        StringAssert.Contains(ex.Message, "already within reach of Alia");
    }

    // Reach is distance only (stage 17): on 3 m squares no square's middle is within Range 1 of a token in the middle of
    // its own (a neighbour beside it is 2 m away, edge to edge), so the last step goes straight toward the target
    [TestMethod]
    [DataRow(4.5, 1.5, DisplayName = "In line")]
    [DataRow(4.5, 3.5, DisplayName = "Diagonally")]
    [DataRow(1.5, 5.5, DisplayName = "Straight down")]
    public async Task Move_TowardOnThreeMeterSquares_EndsWithinReachOffTheSquares(double x, double y)
    {
        var w = await SetupAsync(combat: false);
        var sceneId = await SceneWithSquaresAsync(w.TableId, 3.0, [], (w.Goblin, 1.5, 1.5), (w.Alia, x, y));

        var result = await MoveNowAsync(w, new NpcMoveRequest { TowardCharacterId = w.Alia });

        Assert.AreEqual("Done", result.Outcome, result.Message);
        StringAssert.Contains(result.Message, "now within reach");
        var facts = await Services!.GetRequiredService<MapQueries>().GetFactsAsync(w.TableId, w.Goblin, w.Alia);
        Assert.IsTrue(facts.InReach(1), $"{facts.Meters} m");
        Assert.AreEqual(1.0, facts.Meters, 1e-6, "Straight toward her, stopping at Range 1's 1 m");
        var token = await TokenOfAsync(sceneId, w.Goblin);
        static bool Middle(double v) => Math.Abs(v - Math.Floor(v) - 0.5) < 1e-6;
        Assert.IsFalse(Middle(token.X) && Middle(token.Y), $"Not a square's middle: ({token.X}, {token.Y})");
    }

    [TestMethod]
    public async Task Move_TowardOnThreeMeterSquares_RoundAWall_EndsWithinReachInSight()
    {
        var w = await SetupAsync(combat: false);
        // A railing between them (it stops movement, not sight), from the top edge down to y 3 (squares): the way goes
        // round its end
        var railing = Wall(3, 0, 3, 3);
        railing.Sight = MapWallRestriction.None;
        railing.Light = MapWallRestriction.None;
        var sceneId = await SceneWithSquaresAsync(w.TableId, 3.0, [railing], (w.Goblin, 1.5, 1.5), (w.Alia, 5.5, 1.5));

        var result = await MoveNowAsync(w, new NpcMoveRequest { TowardCharacterId = w.Alia });

        Assert.AreEqual("Done", result.Outcome, result.Message);
        StringAssert.Contains(result.Message, "now within reach");
        var facts = await Services!.GetRequiredService<MapQueries>().GetFactsAsync(w.TableId, w.Goblin, w.Alia);
        Assert.IsTrue(facts.InReach(1), $"{facts.Meters} m");
        Assert.IsTrue(facts.HasLineOfSight);
        Assert.IsTrue((await TokenOfAsync(sceneId, w.Goblin)).X > 3, "Round the wall, on her side of it");
    }

    [TestMethod]
    public async Task Move_TowardOnThreeMeterSquares_WithASpear_ASquaresMiddleInReachWins()
    {
        var w = await SetupAsync(combat: false);
        var sceneId = await SceneWithSquaresAsync(w.TableId, 3.0, [], (w.Goblin, 1.5, 1.5), (w.Alia, 5.5, 1.5));
        await GiveGoblinAsync(w, "Spear", 2);

        var result = await MoveNowAsync(w, new NpcMoveRequest { TowardCharacterId = w.Alia });

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var token = await TokenOfAsync(sceneId, w.Goblin);
        Assert.AreEqual((4.5, 1.5), (token.X, token.Y), "Range 2 (4.25 m) takes in the square beside her (2 m): its middle");
    }

    // On 1.5 m squares a square's middle within reach is still where it stops (as before stage 17's exact last step)
    [TestMethod]
    [DataRow(4.5, 1.5, 3.5, 1.5)]
    [DataRow(5.5, 4.5, 4.5, 3.5)]
    public async Task Move_TowardOnOneAndAHalfMeterSquares_StopsOnASquaresMiddle(double x, double y, double endX, double endY)
    {
        var w = await SetupAsync(combat: false);
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, x, y));

        var result = await MoveNowAsync(w, new NpcMoveRequest { TowardCharacterId = w.Alia });

        Assert.AreEqual("Done", result.Outcome, result.Message);
        StringAssert.Contains(result.Message, "now within reach");
        var token = await TokenOfAsync(sceneId, w.Goblin);
        Assert.AreEqual((endX, endY), (token.X, token.Y));
    }

    [TestMethod]
    public void ReachPoints_StraightTowardTheTarget_AtTheReachThenNearer()
    {
        var target = new MapFootprint(new MapPoint(10, 0), 1.0);

        var points = NpcMapQueries.ReachPoints(new MapPoint(0, 0), 0.5, target, 1).ToList();

        CollectionAssert.AreEqual(new[] { 8.0, 8.5, 10 - 1 - MapMovement.ToleranceMeters }, points.Select(p => Math.Round(p.X, 9)).ToArray());
        Assert.IsTrue(points.All(p => p.Y == 0));
        Assert.AreEqual(0, NpcMapQueries.ReachPoints(new MapPoint(9, 0), 0.5, target, 1).Count(), "Already that near");
    }

    /// <summary>Impassable ground on the scene, from (<paramref name="x0"/>, <paramref name="y0"/>) to the other corner (squares).</summary>
    private async Task ChasmAsync(int sceneId, double x0, double y0, double x1, double y1)
    {
        var scene = await SceneDal.GetSceneAsync(sceneId);
        scene.Document.Regions.Add(new MapRegionDto
        {
            Id = Guid.NewGuid(), Shape = MapRegionShape.Rectangle, Terrain = MapTerrain.Impassable,
            Points = [new() { X = x0, Y = y0 }, new() { X = x1, Y = y1 }]
        });
        await SceneDal.SaveSceneDocumentAsync(scene);
    }

    [TestMethod]
    public async Task Move_ImpassableGroundInTheWay_GoesRoundIt()
    {
        var w = await SetupAsync(combat: false);
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5));
        await ChasmAsync(sceneId, 3, 0, 5, 6);

        var result = await MoveNowAsync(w, new NpcMoveRequest { ToX = 7.5, ToY = 1.5 });

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var token = await TokenOfAsync(sceneId, w.Goblin);
        Assert.AreEqual((7.5, 1.5), (token.X, token.Y));
    }

    [TestMethod]
    public async Task Move_NoWayOverImpassableGround_SaysTheGroundCantBeCrossed()
    {
        var w = await SetupAsync(combat: false);
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 7.5, 1.5));
        await ChasmAsync(sceneId, 3, 0, 5, 20);

        var to = await Assert.ThrowsAsync<AgentActionException>(() => MoveNowAsync(w, new NpcMoveRequest { ToX = 7.5, ToY = 5.5 }));
        Assert.AreEqual("Goblin can't get there: the ground in the way can't be crossed.", to.Message);

        var toward = await Assert.ThrowsAsync<AgentActionException>(() => MoveNowAsync(w, new NpcMoveRequest { TowardCharacterId = w.Alia }));
        Assert.AreEqual("Goblin can't get within reach of Alia: the ground in the way can't be crossed.", toward.Message);
    }

    [TestMethod]
    public async Task Move_ImpassableGroundAndAClosedDoor_NamesBoth()
    {
        var w = await SetupAsync(combat: false);
        var sceneId = await SceneAsync(w.TableId,
            [Wall(2.5, 0, 2.5, 1), Door(2.5, 1, 2.5, 2, MapDoorState.Closed), Wall(2.5, 2, 2.5, 20)], (w.Goblin, 1.5, 1.5));
        await ChasmAsync(sceneId, 3, 0, 5, 20);

        var refused = await Assert.ThrowsAsync<AgentActionException>(() => MoveNowAsync(w, new NpcMoveRequest { ToX = 7.5, ToY = 5.5 }));

        Assert.AreEqual("Goblin can't get there: there is ground that can't be crossed and a closed door in the way.", refused.Message);
    }

    [TestMethod]
    public async Task Move_ChasmThatHurtsNpcsWithABridge_GoesOverTheBridge()
    {
        var w = await SetupAsync(combat: false);
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5));
        await ChasmAsync(sceneId, 3, 0, 5, 20);
        var scene = await SceneDal.GetSceneAsync(sceneId);
        scene.Document.Regions[^1].Triggers.Add(new MapRegionTriggerDto
        {
            Id = Guid.NewGuid(), When = MapTriggerWhen.TokenEnters, Automatic = true, StopToken = true, Message = "Falls"
        });
        scene.Document.Regions.Add(new MapRegionDto
        {
            Id = Guid.NewGuid(), Shape = MapRegionShape.Rectangle, Terrain = MapTerrain.Clear,
            Points = [new() { X = 3, Y = 5 }, new() { X = 5, Y = 6 }]
        });
        await SceneDal.SaveSceneDocumentAsync(scene);

        var result = await MoveNowAsync(w, new NpcMoveRequest { ToX = 7.5, ToY = 1.5 });

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var token = await TokenOfAsync(sceneId, w.Goblin);
        Assert.AreEqual((7.5, 1.5), (token.X, token.Y));
    }

    [TestMethod]
    public async Task Attack_AcrossANarrowGap_ASpearReachesAndNothingElseChanges()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 4.5, 1.5));
        await GiveGoblinAsync(w, "Spear", 2);
        var queries = Services!.GetRequiredService<MapQueries>();
        var before = await queries.GetFactsAsync(w.TableId, w.Goblin, w.Alia);
        await ChasmAsync(sceneId, 2.2, 0, 3.8, 20);

        var after = await queries.GetFactsAsync(w.TableId, w.Goblin, w.Alia);
        Assert.IsTrue(after.InReach(2));
        Assert.AreEqual(before, after);
        var attack = Actions.AttackAsync(w.TableId, w.Goblin, w.Alia, null, new AttackChoices { UsePhysicality = false });
        var proposal = await ProposalAsync(w, attack);
        StringAssert.Contains(proposal.Summary, "Goblin attacks Alia with Spear");
        Queue.Reject(proposal.Id);
        await attack;
    }

    [TestMethod]
    public async Task Attack_NoWeaponNamed_TheOneThatReaches()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 4.5, 1.5));
        await GiveGoblinAsync(w, "Short sword", 1);
        await GiveGoblinAsync(w, "Spear", 2, EquipmentSlot.OffHand);

        var attack = Actions.AttackAsync(w.TableId, w.Goblin, w.Alia, null, new AttackChoices { UsePhysicality = false });
        var proposal = await ProposalAsync(w, attack);

        StringAssert.Contains(proposal.Summary, "Goblin attacks Alia with Spear");
        Queue.Reject(proposal.Id);
        await attack;
    }

    [TestMethod]
    public async Task Attack_WeaponThatDoesNotReachNamed_RefusedNamingIt()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 4.5, 1.5));
        await GiveGoblinAsync(w, "Short sword", 1);
        await GiveGoblinAsync(w, "Spear", 2, EquipmentSlot.OffHand);

        var ex = await Assert.ThrowsAsync<AgentActionException>(() => Actions.AttackAsync(w.TableId, w.Goblin, w.Alia, "Short sword", null));

        Assert.AreEqual("Alia is out of reach: 3.5 m away; the Short sword reaches Range 1 (1 m). (The GM can allow it from the GM table.)", ex.Message);
        Assert.AreEqual(0, Queue.GetPending(w.TableId).Count);
    }

    [TestMethod]
    public async Task Attack_ArcherWithNoWeaponNamed_RefusalSaysToNameTheBow()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 4.5, 1.5));
        await GiveGoblinBowAsync(w);

        var ex = await Assert.ThrowsAsync<AgentActionException>(() => Actions.AttackAsync(w.TableId, w.Goblin, w.Alia, null, null));

        StringAssert.Contains(ex.Message, "out of reach");
        StringAssert.Contains(ex.Message, "to shoot, name the weapon: Straight bow.");
        Assert.AreEqual(0, Queue.GetPending(w.TableId).Count);

        // The same when it fires blind at a spot
        ex = await Assert.ThrowsAsync<AgentActionException>(
            () => Actions.AttackAsync(w.TableId, w.Goblin, 0, null, null, at: new MapPoint(4.5, 1.5)));
        StringAssert.Contains(ex.Message, "to shoot, name the weapon: Straight bow.");
    }

    [TestMethod]
    public async Task Attack_ArcherWithNoWeaponNamedAndNoShot_RefusalDoesNotSuggestTheBow()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, [Wall(3, 0, 3, 4)], (w.Goblin, 1.5, 1.5), (w.Alia, 4.5, 1.5));
        await GiveGoblinBowAsync(w);

        var ex = await Assert.ThrowsAsync<AgentActionException>(() => Actions.AttackAsync(w.TableId, w.Goblin, w.Alia, null, null));

        Assert.IsFalse(ex.Message.Contains("to shoot"), ex.Message);
        Assert.AreEqual(0, Queue.GetPending(w.TableId).Count);
    }

    private async Task TeachGoblinFirstAidAsync(World w)
    {
        var goblin = await GoblinAsync(w);
        await goblin.Skills.AddSkillAsync("First-Aid", Services!.GetRequiredService<IDataPortal<Reference.SkillList>>(),
            Services!.GetRequiredService<IChildDataPortal<SkillEdit>>());
        _ = await goblin.SaveAsync();
    }

    [TestMethod]
    public async Task Treat_PatientOutOfReach_RefusedBeforeTheGmSeesIt()
    {
        var w = await SetupAsync();
        SignIn(42, GameMechanics.Player.Roles.GameMaster);
        await TeachGoblinFirstAidAsync(w);
        SignInAsAgent(w.TableId);
        // Alia two squares east: 2 m edge to edge, past Range 1
        await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 3.5, 1.5));

        var ex = await Assert.ThrowsAsync<AgentActionException>(
            () => Actions.TreatAsync(w.TableId, w.Goblin, w.Alia, null, ActionCostType.OneAPOneFat, 0, 0));

        Assert.AreEqual("Alia is out of reach: 2 m away; a medical action needs the patient within Range 1 (1 m). " +
                        "(The GM can allow it from the GM table.)", ex.Message);
        Assert.AreEqual(0, Queue.GetPending(w.TableId).Count);
    }

    [TestMethod]
    public async Task Treat_PatientBehindAWall_Refused()
    {
        var w = await SetupAsync();
        SignIn(42, GameMechanics.Player.Roles.GameMaster);
        await TeachGoblinFirstAidAsync(w);
        SignInAsAgent(w.TableId);
        await SceneAsync(w.TableId, [Wall(2, 0, 2, 4)], (w.Goblin, 1.5, 1.5), (w.Alia, 2.5, 1.5));

        var ex = await Assert.ThrowsAsync<AgentActionException>(
            () => Actions.TreatAsync(w.TableId, w.Goblin, w.Alia, null, ActionCostType.OneAPOneFat, 0, 0));

        StringAssert.Contains(ex.Message, "no line of sight");
    }

    [TestMethod]
    [DataRow(true, DisplayName = "A diagonal neighbour (1.12 m): in reach")]
    [DataRow(false, DisplayName = "Itself, far from anyone: never refused")]
    public async Task Treat_InReachOrItself_GoesToTheGm(bool other)
    {
        var w = await SetupAsync();
        SignIn(42, GameMechanics.Player.Roles.GameMaster);
        await TeachGoblinFirstAidAsync(w);
        SignInAsAgent(w.TableId);
        await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 2.5, 2.5));

        var treat = Actions.TreatAsync(w.TableId, w.Goblin, other ? w.Alia : w.Goblin, null, ActionCostType.OneAPOneFat, 0, 0);
        var proposal = await ProposalAsync(w, treat);

        StringAssert.Contains(proposal.Summary, other ? "Goblin treats Alia" : "Goblin treats itself");
        Queue.Reject(proposal.Id);
        Assert.AreEqual("Rejected", (await treat).Outcome);
    }

    [TestMethod]
    public async Task Treat_NoMapUp_NeverRefusedByTheMap()
    {
        var w = await SetupAsync();
        SignIn(42, GameMechanics.Player.Roles.GameMaster);
        await TeachGoblinFirstAidAsync(w);
        SignInAsAgent(w.TableId);

        var treat = Actions.TreatAsync(w.TableId, w.Goblin, w.Alia, null, ActionCostType.OneAPOneFat, 0, 0);
        var proposal = await ProposalAsync(w, treat);

        Queue.Reject(proposal.Id);
        Assert.AreEqual("Rejected", (await treat).Outcome);
    }

    // ----- hazards: the lair's traps (get_surroundings' Hazards, move stepping round them) -----

    /// <summary>Adds a region to a scene's document (points in squares), as the GM's map editor does.</summary>
    private async Task<int> WithRegionAsync(int sceneId, MapRegionDto region)
    {
        var scene = await SceneDal.GetSceneAsync(sceneId);
        scene.Document.Regions.Add(region);
        await SceneDal.SaveSceneDocumentAsync(scene);
        return sceneId;
    }

    private static MapRegionDto Region(string name, double x0, double y0, double x1, double y1,
        params MapRegionTriggerDto[] triggers) => new()
    {
        Id = Guid.NewGuid(), Name = name, Shape = MapRegionShape.Rectangle,
        Points = [new() { X = x0, Y = y0 }, new() { X = x1, Y = y1 }], Triggers = triggers.ToList()
    };

    private static MapRegionTriggerDto Trigger(MapTriggerWhen when, MapTriggerWho who = MapTriggerWho.Anyone) =>
        new() { Id = Guid.NewGuid(), When = when, Who = who };

    private NpcMapQueries Maps => Services!.GetRequiredService<NpcMapQueries>();

    [TestMethod]
    public async Task GetSurroundings_Hazards_ListsTheTrapsAndNotARegionOnlyTheGMFires()
    {
        var w = await SetupAsync(combat: false);
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 12.5, 12.5));
        // A pressure plate on the way, and a region the GM fires by hand only
        await WithRegionAsync(sceneId, Region("Pressure plate", 4, 0, 6, 3, Trigger(MapTriggerWhen.TokenEnters)));
        await WithRegionAsync(sceneId, Region("The vault", 10, 10, 14, 14, Trigger(MapTriggerWhen.Manual)));

        var s = await Actions.GetSurroundingsAsync(w.TableId, w.Goblin);

        Assert.IsTrue(s.OnMap);
        var hazard = s.Hazards.Single();
        Assert.AreEqual("Pressure plate", hazard.Name);
        Assert.AreEqual((5, 1.5), (hazard.X, hazard.Y), "its middle, in squares");
        Assert.AreEqual("Anyone", hazard.FiresOn);
        Assert.IsTrue(hazard.HurtsNpcs, "it fires on an NPC");
        Assert.IsFalse(hazard.Inside, "the NPC stands clear of it");
        Assert.AreEqual(90, hazard.Bearing);
        Assert.AreEqual("E", hazard.Compass);
        Assert.IsGreaterThan(0.0, hazard.Meters, "edge to edge from the NPC's token");
        Assert.IsNull(hazard.Notes, "the GM wrote no notes on it");
    }

    [TestMethod]
    public async Task GetSurroundings_Hazards_FiresOnAndNotesAsTheGmSetThem()
    {
        var w = await SetupAsync(combat: false);
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5));
        var scene = await SceneDal.GetSceneAsync(sceneId);
        var region = Region("Pit", 1, 1, 2, 2, Trigger(MapTriggerWhen.TokenEndsRoundInside, MapTriggerWho.NpcsOnly));
        region.Notes = "A pit under the tile";
        await WithRegionAsync(sceneId, region);

        var s = await Maps.GetSurroundingsAsync(w.TableId, w.Goblin, "Goblin");

        var hazard = s.Hazards.Single();
        Assert.IsTrue(hazard.Inside, "the NPC stands in it");
        Assert.AreEqual(0.0, hazard.Meters, 1e-9, "0 when it stands inside");
        Assert.AreEqual("NpcsOnly", hazard.FiresOn);
        Assert.IsTrue(hazard.HurtsNpcs);
        Assert.AreEqual("A pit under the tile", hazard.Notes);
    }

    [TestMethod]
    public async Task GetSurroundings_Hazards_ADisarmedOrSpentTrapIsNotAHazard()
    {
        var w = await SetupAsync(combat: false);
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5));
        // A plate the GM has disarmed and a once-only one that has fired: neither could fire again, so
        // neither is a hazard (the checks RegionTriggers.Fires makes)
        var disarmed = Region("Disarmed plate", 4, 0, 6, 3, Trigger(MapTriggerWhen.TokenEnters));
        disarmed.Triggers[0].Armed = false;
        var spent = Region("Spent plate", 8, 0, 10, 3, Trigger(MapTriggerWhen.TokenEnters));
        spent.Triggers[0].OnceOnly = true;
        spent.Triggers[0].Fired = true;
        await WithRegionAsync(sceneId, disarmed);
        await WithRegionAsync(sceneId, spent);
        await WithRegionAsync(sceneId, Region("Pressure plate", 12, 0, 14, 3, Trigger(MapTriggerWhen.TokenEnters)));

        var s = await Maps.GetSurroundingsAsync(w.TableId, w.Goblin, "Goblin");

        var hazard = s.Hazards.Single();
        Assert.AreEqual("Pressure plate", hazard.Name, "Only the trap that could still fire is listed");
    }

    [TestMethod]
    public async Task Move_PastATrapThatFiresOnNpcs_GoesRoundIt()
    {
        var w = await SetupAsync(combat: false);
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 8.5, 1.5));
        // A pressure plate right across the straight way to Alia
        await WithRegionAsync(sceneId, Region("Pressure plate", 4, 0, 6, 3, Trigger(MapTriggerWhen.TokenEnters)));

        var plan = await Maps.PlanMoveAsync(w.TableId, w.Goblin, "Goblin",
            new NpcMoveRequest { TowardCharacterId = w.Alia }, _ => null);

        Assert.IsNull(plan.Refusal, plan.Refusal);
        Assert.IsTrue(plan.AroundWalls, "the way goes round the plate");
        var result = await MoveNowAsync(w, new NpcMoveRequest { TowardCharacterId = w.Alia });
        Assert.AreEqual("Done", result.Outcome, result.Message);
        var token = await TokenOfAsync(sceneId, w.Goblin);
        Assert.AreEqual(7.5, token.X, 0.05, "within reach of Alia");
    }

    [TestMethod]
    public async Task Move_TheOnlyWayIsThroughATrap_RefusedSaysSo_ThroughTrapsGoesThrough()
    {
        var w = await SetupAsync(combat: false);
        var sceneId = await SceneAsync(w.TableId,
            [Wall(0, 0, 20, 0), Wall(0, 3, 20, 3)], (w.Goblin, 1.5, 1.5), (w.Alia, 10.5, 1.5));
        // The corridor's only crossing is a plate that fires on whoever enters
        await WithRegionAsync(sceneId, Region("Pressure plate", 4, 0, 6, 3, Trigger(MapTriggerWhen.TokenEnters)));

        var plan = await Maps.PlanMoveAsync(w.TableId, w.Goblin, "Goblin",
            new NpcMoveRequest { TowardCharacterId = w.Alia }, _ => null);

        Assert.IsNotNull(plan.Refusal);
        StringAssert.Contains(plan.Refusal, "Pressure plate");
        StringAssert.Contains(plan.Refusal, "throughTraps: true");

        var through = await MoveNowAsync(w, new NpcMoveRequest { TowardCharacterId = w.Alia, ThroughTraps = true });
        Assert.AreEqual("Done", through.Outcome, through.Message);
        Assert.AreEqual(9.5, (await TokenOfAsync(sceneId, w.Goblin)).X, 0.05);
    }

    [TestMethod]
    public async Task Move_ATrapThatFiresOnlyOnPcs_IsWalkedOver()
    {
        var w = await SetupAsync(combat: false);
        var sceneId = await SceneAsync(w.TableId,
            [Wall(0, 0, 20, 0), Wall(0, 3, 20, 3)], (w.Goblin, 1.5, 1.5), (w.Alia, 10.5, 1.5));
        // The PCs' side's trap: safe for the NPCs, and a place to lure them over
        await WithRegionAsync(sceneId, Region("Pressure plate", 4, 0, 6, 3,
            Trigger(MapTriggerWhen.TokenEnters, MapTriggerWho.PcsOnly)));

        var plan = await Maps.PlanMoveAsync(w.TableId, w.Goblin, "Goblin",
            new NpcMoveRequest { TowardCharacterId = w.Alia }, _ => null);

        Assert.IsNull(plan.Refusal, plan.Refusal);
        Assert.IsFalse(plan.AroundWalls, "straight over it: it is safe for them");
        Assert.AreEqual("Done", (await MoveNowAsync(w, new NpcMoveRequest { TowardCharacterId = w.Alia })).Outcome);
    }

    [TestMethod]
    public async Task Move_ADisarmedOrSpentTrapOnTheWay_IsNotSteppedRound()
    {
        var w = await SetupAsync(combat: false);
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 12.5, 1.5));
        // Plates right across the straight way, one disarmed and one spent: neither could fire, so
        // neither is a hazard and the way is not planned round them
        var disarmed = Region("Disarmed plate", 4, 0, 6, 3, Trigger(MapTriggerWhen.TokenEnters));
        disarmed.Triggers[0].Armed = false;
        var spent = Region("Spent plate", 7, 0, 9, 3, Trigger(MapTriggerWhen.TokenEnters));
        spent.Triggers[0].OnceOnly = true;
        spent.Triggers[0].Fired = true;
        await WithRegionAsync(sceneId, disarmed);
        await WithRegionAsync(sceneId, spent);

        var plan = await Maps.PlanMoveAsync(w.TableId, w.Goblin, "Goblin",
            new NpcMoveRequest { TowardCharacterId = w.Alia }, _ => null);

        Assert.IsNull(plan.Refusal, plan.Refusal);
        Assert.IsFalse(plan.AroundWalls, "A trap that can't fire is not in the way: it walks straight over");
    }

    [TestMethod]
    public async Task Move_TowardATargetStandingInATrap_StopsAtItsEdgeNotAcrossIt()
    {
        var w = await SetupAsync(combat: false);
        // Alia stands in the pit; the Goblin's way to her keeps the pit's outline in the way (review
        // finding 4: the goal exclusion read a toward goal's point - her own middle - as a place the NPC
        // had to go, and walked it across the pit)
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Alia, 5.5, 1.5));
        var pit = Region("Pit", 4, 0, 6, 3, Trigger(MapTriggerWhen.TokenEnters));
        await WithRegionAsync(sceneId, pit);

        var plan = await Maps.PlanMoveAsync(w.TableId, w.Goblin, "Goblin",
            new NpcMoveRequest { TowardCharacterId = w.Alia }, _ => null);

        Assert.IsNull(plan.Refusal, plan.Refusal);
        Assert.IsTrue(plan.EndsInReach, "it stops within reach of Alia");
        var doc = (await SceneDal.GetSceneAsync(sceneId)).Document;
        Assert.IsTrue(plan.Path.All(p => !RegionTriggers.Inside(doc, pit, p.X, p.Y)), "the way never enters the pit");

        Assert.AreEqual("Done", (await MoveNowAsync(w, new NpcMoveRequest { TowardCharacterId = w.Alia })).Outcome);
        var token = await TokenOfAsync(sceneId, w.Goblin);
        Assert.IsFalse(RegionTriggers.Inside(doc, pit, token.X, token.Y), "it stands at the pit's edge, not across it");
    }

    // ----- MapPathfinding -----

    private static readonly IReadOnlyList<MapWall> NoWalls = [];

    [TestMethod]
    public void FindPath_NothingInTheWay_StraightLine()
    {
        var path = MapPathfinding.FindPath(new MapPoint(1, 1), new MapPathGoal { Point = new MapPoint(10, 4) }, NoWalls, 1, 20, 20);

        CollectionAssert.AreEqual(new[] { new MapPoint(1, 1), new MapPoint(10, 4) }, path!.ToArray());
    }

    [TestMethod]
    public void FindPath_WallInTheWay_GoesRoundItsEnd_Straightened()
    {
        var wall = new MapWall(new MapPoint(5, 0), new MapPoint(5, 8));

        var path = MapPathfinding.FindPath(new MapPoint(2.5, 2.5), new MapPathGoal { Point = new MapPoint(8.5, 2.5) }, [wall], 1, 20, 20)!;

        Assert.IsTrue(path.Count is > 2 and < 6, $"{path.Count} points");
        Assert.IsTrue(path.Any(p => p.Y > 8), "round the wall's end");
        Assert.IsFalse(MapGeometry.PathBlocked(path, [wall]).Blocked);
        Assert.AreEqual(new MapPoint(8.5, 2.5), path[^1]);
    }

    [TestMethod]
    public void FindPath_ClosedIn_Null()
    {
        MapWall W(double ax, double ay, double bx, double by) => new(new MapPoint(ax, ay), new MapPoint(bx, by));
        var box = new[] { W(0, 0, 4, 0), W(4, 0, 4, 4), W(4, 4, 0, 4), W(0, 4, 0, 0) };

        Assert.IsNull(MapPathfinding.FindPath(new MapPoint(1.5, 1.5), new MapPathGoal { Point = new MapPoint(8.5, 8.5) }, box, 1, 20, 20));
    }

    [TestMethod]
    public void Search_GivesUpPastItsBudget_ButAWholeSmallMapIsCertain()
    {
        var wall = new MapWall(new MapPoint(5, 0), new MapPoint(5, 18));
        MapWall W(double ax, double ay, double bx, double by) => new(new MapPoint(ax, ay), new MapPoint(bx, by));
        var box = new[] { W(0, 0, 4, 0), W(4, 0, 4, 4), W(4, 4, 0, 4), W(0, 4, 0, 0) };

        var limited = MapPathfinding.Search(new MapPoint(2.5, 2.5), new MapPathGoal { Point = new MapPoint(8.5, 2.5) }, [wall], 1, 20, 20, maxExpanded: 5);
        var closedIn = MapPathfinding.Search(new MapPoint(1.5, 1.5), new MapPathGoal { Point = new MapPoint(8.5, 8.5) }, box, 1, 20, 20);

        Assert.IsNull(limited.Path);
        Assert.IsTrue(limited.GaveUp);
        Assert.IsNull(closedIn.Path);
        Assert.IsFalse(closedIn.GaveUp, "searched the whole map: there is no way");
    }

    [TestMethod]
    public void Cut_OntoATakenSquare_ANearbyFreeOneInstead()
    {
        var path = new[] { new MapPoint(0.75, 0.75), new MapPoint(15.75, 0.75) };

        var cut = MapPathfinding.Cut(path, 4, NoWalls, 1.5, 20, 20, free: p => p != new MapPoint(3.75, 0.75));

        Assert.AreEqual(new MapPoint(3.75, 2.25), cut[^1]);
    }

    [TestMethod]
    public void Cut_BetweenPoints_EndsOnASquaresMiddleWithinTheMeters()
    {
        var path = new[] { new MapPoint(0.75, 0.75), new MapPoint(15.75, 0.75) };

        var cut = MapPathfinding.Cut(path, 4, NoWalls, 1.5, 20, 20);

        Assert.AreEqual(new MapPoint(3.75, 0.75), cut[^1], "two squares (3 m): the third would be 4.5 m");
    }

    [TestMethod]
    [DataRow(0.0, -1.0, 0, "N")]
    [DataRow(1.0, 0.0, 90, "E")]
    [DataRow(0.0, 1.0, 180, "S")]
    [DataRow(-1.0, -1.0, 315, "NW")]
    public void Bearing_ClockwiseFromNorthUpTheMap(double dx, double dy, int bearing, string compass)
    {
        var b = NpcMapQueries.Bearing(new MapPoint(5, 5), new MapPoint(5 + dx, 5 + dy));

        Assert.AreEqual(bearing, b);
        Assert.AreEqual(compass, NpcMapQueries.Compass(b));
    }
}
