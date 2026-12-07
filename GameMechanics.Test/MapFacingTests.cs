using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Agents;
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
/// Battle map stage 13 (design/BATTLE_MAP.md "Facing (stage 13)"): <see cref="TokenTurner"/> (a player
/// their own character's token, the GM any, the table's agent its NPCs'; refused while locked; free),
/// a move keeping the facing, the facing in the viewer's <see cref="SceneView"/>, and the NPC agent's
/// <c>turn</c>, <c>move</c> with a facing and <c>get_surroundings</c>' facings.
/// </summary>
[TestClass]
public class MapFacingTests : TestBase
{
    private const int Gm = 50, Alice = 101, Bob = 102;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
        // The real TokenTurner portal, made to fail as not allowed while FailTurns is set (a turn
        // refused after an agent's approved move)
        services.AddTransient<IDataPortal<TokenTurner>>(sp =>
            RefusingPortal.Wrap(ActivatorUtilities.CreateInstance<DataPortal<TokenTurner>>(sp), () => FailTurns));
    }

    private bool FailTurns;

    /// <summary>Forwards every call to the real portal, or fails it with a SecurityException while told to.</summary>
    public class RefusingPortal : DispatchProxy
    {
        private object _inner = null!;
        private Func<bool> _fail = null!;

        public static IDataPortal<TokenTurner> Wrap(IDataPortal<TokenTurner> inner, Func<bool> fail)
        {
            var proxy = Create<IDataPortal<TokenTurner>, RefusingPortal>();
            var self = (RefusingPortal)(object)proxy;
            self._inner = inner;
            self._fail = fail;
            return proxy;
        }

        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            if (_fail() && method!.ReturnType == typeof(Task<TokenTurner>))
                return Task.FromException<TokenTurner>(new Csla.Security.SecurityException("Not allowed to turn it."));
            try
            {
                return method!.Invoke(_inner, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }
    }

    private sealed record World(Guid TableId, int SceneId, int AlicePc, int BobPc, int Goblin,
        Guid AliceToken, Guid BobToken, Guid GoblinToken);

    private ISceneDal SceneDal => Services!.GetRequiredService<ISceneDal>();
    private ITableDal TableDal => Services!.GetRequiredService<ITableDal>();
    private NpcAgentActions Actions => Services!.GetRequiredService<NpcAgentActions>();
    private NpcProposalQueue Queue => Services!.GetRequiredService<NpcProposalQueue>();
    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();

    private void SignInAsGm() => SignIn(Gm, Roles.GameMaster);
    private void SignInAsPlayer(int id) => SignIn(id, Roles.Player);
    private static Task Denied(Func<Task> action) => Assert.ThrowsAsync<Csla.Security.SecurityException>(action);
    private static async Task<string> RefusedAsync(Func<Task> action) =>
        (await Assert.ThrowsAsync<DataPortalException>(action)).BusinessExceptionMessage;

    /// <summary>
    /// The GM's active table with Alice's Alia, Bob's Borin and a Goblin NPC (6 AP, 10 FAT), all on an
    /// open 20 × 10 scene (1.5 m squares): Alia at (2.5, 2.5), Borin at (6.5, 2.5), the Goblin at (2.5, 6.5),
    /// every one facing north. Signed in as the GM.
    /// </summary>
    private async Task<World> SetupAsync(bool combat = false)
    {
        InitServices(seedData: false);
        var portal = Portal<CharacterEdit>();
        async Task<int> NewCharacterAsync(int playerId, string name, bool npc = false)
        {
            var c = portal.Create(playerId);
            c.Name = name;
            c.IsNpc = npc;
            c.ActionPoints.Available = 6;
            c.Fatigue.Value = 10;
            return (await c.SaveAsync()).Id;
        }
        var alice = await NewCharacterAsync(Alice, "Alia");
        var bob = await NewCharacterAsync(Bob, "Borin");
        var goblin = await NewCharacterAsync(Gm, "Goblin", npc: true);
        var table = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, IsInCombat = combat, CurrentRound = 1,
            StartTimeSeconds = 1_000_000
        });
        foreach (var (id, playerId) in new[] { (alice, Alice), (bob, Bob), (goblin, Gm) })
            await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = id, PlayerId = playerId, JoinedAt = DateTime.UtcNow });
        var scene = await SceneDal.AddSceneAsync(new SceneDto
        {
            TableId = table.Id,
            Name = "Field",
            Document = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 10, MetersPerSquare = 1.5 } }
        });
        async Task<Guid> PlaceAsync(int id, double x, double y) =>
            (await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = id, Name = $"#{id}", X = x, Y = y })).Id;
        var aliceToken = await PlaceAsync(alice, 2.5, 2.5);
        var bobToken = await PlaceAsync(bob, 6.5, 2.5);
        var goblinToken = await PlaceAsync(goblin, 2.5, 6.5);
        await TableDal.SetActiveSceneAsync(table.Id, scene.Id);
        Actions.PollInterval = TimeSpan.FromMilliseconds(10);
        SignInAsGm();
        return new World(table.Id, scene.Id, alice, bob, goblin, aliceToken, bobToken, goblinToken);
    }

    private async Task<double> FacingAsync(Guid token) => (await SceneDal.GetTokenAsync(token))!.Rotation;

    private Task<TokenTurner> TurnAsync(World w, Guid token, double degrees) =>
        Portal<TokenTurner>().ExecuteAsync(w.TableId, token, degrees);

    private async Task<List<MapUpdateMessage>> RecordAsync(World w, Func<Task> action)
    {
        var received = new List<MapUpdateMessage>();
        using (Services!.GetRequiredService<IMapUpdateService>().Subscribe(w.TableId, received.Add))
            await action();
        return received;
    }

    // ----- MapFacing -----

    [TestMethod]
    [DataRow(0.0, 0.0)]
    [DataRow(90.0, 90.0)]
    [DataRow(360.0, 0.0)]
    [DataRow(-90.0, 270.0)]
    [DataRow(450.0, 90.0)]
    [DataRow(-720.5, 359.5)]
    [DataRow(double.NaN, 0.0)]
    public void Normalize_AnyDegrees_ZeroTo360(double degrees, double expected) =>
        Assert.AreEqual(expected, MapFacing.Normalize(degrees), 1e-9);

    [TestMethod]
    [DataRow("90", 90.0)]
    [DataRow("-45", 315.0)]
    [DataRow("135°", 135.0)]
    [DataRow("N", 0.0)]
    [DataRow("ne", 45.0)]
    [DataRow("South-West", 225.0)]
    [DataRow("west", 270.0)]
    public void Parse_DegreesOrCompass_Facing(string text, double expected) =>
        Assert.AreEqual(expected, MapFacing.Parse(text)!.Value, 1e-9);

    [TestMethod]
    [DataRow("")]
    [DataRow("sideways")]
    [DataRow("NaN")]
    public void Parse_Nonsense_Null(string text) => Assert.IsNull(MapFacing.Parse(text));

    [TestMethod]
    public void ConeDirection_FacingAndRelative_GeometryDegrees()
    {
        // The geometry's 0 is +X (east), clockwise on the map: facing north is -90 (270)
        Assert.AreEqual(270.0, MapFacing.ConeDirection(0), 1e-9);
        Assert.AreEqual(0.0, MapFacing.ConeDirection(90), 1e-9);
        Assert.AreEqual(90.0, MapFacing.ConeDirection(180), 1e-9);
        // A light pointing back over the shoulder of a token facing east points west
        Assert.AreEqual(180.0, MapFacing.ConeDirection(90, 180), 1e-9);
        Assert.AreEqual(90.0, MapFacing.Of(new SceneTokenDto { Rotation = -270 }), 1e-9);
    }

    // ----- TokenTurner -----

    [TestMethod]
    public async Task TokenTurner_OwnToken_TurnsAndPublishes()
    {
        var w = await SetupAsync();
        SignInAsPlayer(Alice);
        TokenTurner turned = null!;
        var updates = await RecordAsync(w, async () => turned = await TurnAsync(w, w.AliceToken, 90));

        Assert.IsTrue(turned.Turned);
        Assert.AreEqual(90.0, turned.Rotation);
        Assert.AreEqual(90.0, await FacingAsync(w.AliceToken));
        var update = updates.Single();
        Assert.AreEqual(MapUpdateKind.TokenTurned, update.Kind);
        Assert.AreEqual((w.AliceToken, 90.0, (int?)w.SceneId), (update.TokenId!.Value, update.Rotation, update.SceneId));
        // The viewer's own view has it
        Assert.AreEqual(90.0, (await Portal<SceneView>().FetchAsync(w.TableId)).Tokens!.Single(t => t.Id == w.AliceToken).Rotation);
    }

    [TestMethod]
    public async Task TokenTurner_SameFacing_NothingChangedOrPublished()
    {
        var w = await SetupAsync();
        await TurnAsync(w, w.AliceToken, 45);
        TokenTurner turned = null!;
        var updates = await RecordAsync(w, async () => turned = await TurnAsync(w, w.AliceToken, 405));
        Assert.IsFalse(turned.Turned);
        Assert.AreEqual(45.0, turned.Rotation);
        Assert.IsEmpty(updates);
    }

    [TestMethod]
    public async Task TokenTurner_GmAnyToken_TurnsNormalized()
    {
        var w = await SetupAsync();
        await TurnAsync(w, w.BobToken, -90);
        await TurnAsync(w, w.GoblinToken, 450);
        Assert.AreEqual(270.0, await FacingAsync(w.BobToken));
        Assert.AreEqual(90.0, await FacingAsync(w.GoblinToken));
    }

    [TestMethod]
    public async Task TokenTurner_OtherPlayersToken_Refused()
    {
        var w = await SetupAsync();
        SignInAsPlayer(Alice);
        await Denied(() => TurnAsync(w, w.BobToken, 90));
        await Denied(() => TurnAsync(w, w.GoblinToken, 90));
        Assert.AreEqual(0.0, await FacingAsync(w.BobToken));
        Assert.AreEqual(0.0, await FacingAsync(w.GoblinToken));
        // Bob can't turn Alia either; a player at another table nothing
        SignInAsPlayer(Bob);
        await Denied(() => TurnAsync(w, w.AliceToken, 90));
        SignInAsPlayer(999);
        await Denied(() => TurnAsync(w, w.AliceToken, 90));
    }

    [TestMethod]
    public async Task TokenTurner_Locked_RefusedForPlayersAndAgentNotGm()
    {
        var w = await SetupAsync();
        await Portal<TokenLockSetter>().ExecuteAsync(w.TableId, true);

        SignInAsPlayer(Alice);
        Assert.AreEqual(SceneMessages.TokensLocked, await RefusedAsync(() => TurnAsync(w, w.AliceToken, 90)));
        SignInAsAgent(w.TableId);
        Assert.AreEqual(SceneMessages.TokensLocked, await RefusedAsync(() => TurnAsync(w, w.GoblinToken, 90)));
        Assert.AreEqual(0.0, await FacingAsync(w.AliceToken));
        Assert.AreEqual(0.0, await FacingAsync(w.GoblinToken));

        SignInAsGm();
        await TurnAsync(w, w.AliceToken, 180);
        Assert.AreEqual(180.0, await FacingAsync(w.AliceToken));
    }

    [TestMethod]
    public async Task TokenTurner_InCombat_FreeAndNeverMetered()
    {
        var w = await SetupAsync(combat: true);
        SignInAsPlayer(Alice);
        for (var i = 1; i <= 8; i++)
            await TurnAsync(w, w.AliceToken, i * 45);
        var token = (await SceneDal.GetTokenAsync(w.AliceToken))!;
        Assert.AreEqual(0.0, token.Rotation);
        Assert.AreEqual(0.0, token.MovedThisRound, "Turning isn't movement");
        var alia = await Portal<CharacterEdit>().FetchAsync(w.AlicePc);
        Assert.AreEqual(6, alia.ActionPoints.Available, "Turning costs nothing");
        Assert.AreEqual(0, alia.ActionPoints.ActionsTakenThisRound, "Turning isn't an action");
    }

    [TestMethod]
    public async Task TokenTurner_InCombatCharacterCantAct_RefusedForPlayerNotGm()
    {
        var w = await SetupAsync(combat: true);
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await characterDal.GetCharacterAsync(w.AlicePc);
        dto.IsPassedOut = true;
        await characterDal.SaveCharacterAsync(dto);

        SignInAsPlayer(Alice);
        StringAssert.Contains(await RefusedAsync(() => TurnAsync(w, w.AliceToken, 90)), "can't be turned");
        SignInAsGm();
        await TurnAsync(w, w.AliceToken, 90);
        Assert.AreEqual(90.0, await FacingAsync(w.AliceToken));
    }

    [TestMethod]
    public async Task TokenTurner_TokenOnAnotherTable_Refused()
    {
        var w = await SetupAsync();
        var other = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Elsewhere", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        Assert.AreEqual(SceneMessages.TokenGone, await RefusedAsync(() => Portal<TokenTurner>().ExecuteAsync(other.Id, w.AliceToken, 90.0)));
    }

    [TestMethod]
    public async Task TokenTurner_ObjectTokenWithALight_RefetchesTheViews()
    {
        var w = await SetupAsync();
        var torch = (await SceneDal.AddTokenAsync(new SceneTokenDto
        {
            SceneId = w.SceneId, Kind = SceneTokenKind.Object, Name = "Lantern", X = 9.5, Y = 5.5,
            Light = new SceneTokenLightDto { BrightRadius = 2, DimRadius = 4 }
        })).Id;
        var updates = await RecordAsync(w, () => TurnAsync(w, torch, 90));
        Assert.AreEqual(90.0, await FacingAsync(torch));
        Assert.AreEqual(MapUpdateKind.TokensChanged, updates.Single().Kind, "Its light turns with it: every view fetches again");
    }

    // ----- Moves keep facing -----

    [TestMethod]
    public async Task TokenMover_Move_KeepsFacing()
    {
        var w = await SetupAsync(combat: true);
        SignInAsPlayer(Alice);
        await TurnAsync(w, w.AliceToken, 135);
        // A side-step (one square east) and a step back: still facing south-east
        await Portal<TokenMover>().ExecuteAsync(w.TableId, w.AliceToken, 3.5, 2.5);
        await Portal<TokenMover>().ExecuteAsync(w.TableId, w.AliceToken, 3.5, 1.5);
        var token = (await SceneDal.GetTokenAsync(w.AliceToken))!;
        Assert.AreEqual((3.5, 1.5), (token.X, token.Y));
        Assert.AreEqual(135.0, token.Rotation);

        SignInAsGm();
        await Portal<TokenMover>().ExecuteAsync(w.TableId, w.AliceToken, 8.5, 8.5);
        Assert.AreEqual(135.0, await FacingAsync(w.AliceToken), "The GM's move keeps it too");
    }

    // ----- NPC agents -----

    [TestMethod]
    public async Task AgentTurn_Degrees_TurnsAtOnceWithoutProposal()
    {
        var w = await SetupAsync();
        SignInAsAgent(w.TableId);
        var result = await Actions.TurnAsync(w.TableId, w.Goblin, 270, null);
        Assert.AreEqual(nameof(AgentActionOutcome.Done), result.Outcome);
        Assert.IsNull(result.ProposalId);
        StringAssert.Contains(result.Message, "W (270°)");
        Assert.AreEqual(270.0, await FacingAsync(w.GoblinToken));
        Assert.IsEmpty(Queue.GetPending(w.TableId));

        // Again: already facing that way
        StringAssert.Contains((await Actions.TurnAsync(w.TableId, w.Goblin, 270, null)).Message, "already faces");
    }

    [TestMethod]
    public async Task AgentTurn_TowardASeenCharacter_FacesIt()
    {
        var w = await SetupAsync();
        SignInAsAgent(w.TableId);
        // The Goblin at (2.5, 6.5); Alia straight north at (2.5, 2.5), Borin north-east at (6.5, 2.5)
        await Actions.TurnAsync(w.TableId, w.Goblin, 180, null);
        var result = await Actions.TurnAsync(w.TableId, w.Goblin, null, w.AlicePc);
        StringAssert.Contains(result.Message, "toward Alia");
        Assert.AreEqual(0.0, await FacingAsync(w.GoblinToken));
        await Actions.TurnAsync(w.TableId, w.Goblin, null, w.BobPc);
        Assert.AreEqual(45.0, await FacingAsync(w.GoblinToken));
    }

    [TestMethod]
    public async Task AgentTurn_TowardAnUnseenCharacter_Refused()
    {
        var w = await SetupAsync();
        // A wall between the Goblin and Borin's column; the Goblin has never seen Borin
        var scene = await SceneDal.GetSceneAsync(w.SceneId);
        scene.Document.Walls.Add(new MapWallDto { Id = Guid.NewGuid(), A = new() { X = 4, Y = 0 }, B = new() { X = 4, Y = 10 } });
        await SceneDal.SaveSceneDocumentAsync(scene);
        SignInAsAgent(w.TableId);
        var ex = await Assert.ThrowsAsync<AgentActionException>(() => Actions.TurnAsync(w.TableId, w.Goblin, null, w.BobPc));
        StringAssert.Contains(ex.Message, "doesn't see Borin");
        Assert.AreEqual(0.0, await FacingAsync(w.GoblinToken));
    }

    [TestMethod]
    public async Task AgentTurn_Locked_Refused()
    {
        var w = await SetupAsync();
        await Portal<TokenLockSetter>().ExecuteAsync(w.TableId, true);
        SignInAsAgent(w.TableId);
        var ex = await Assert.ThrowsAsync<AgentActionException>(() => Actions.TurnAsync(w.TableId, w.Goblin, 90, null));
        Assert.AreEqual(SceneMessages.TokensLocked, ex.Message);
        Assert.AreEqual(0.0, await FacingAsync(w.GoblinToken));
    }

    [TestMethod]
    public async Task AgentTurn_NotItsNpc_Refused()
    {
        var w = await SetupAsync();
        SignInAsAgent(w.TableId);
        await Assert.ThrowsAsync<AgentAccessException>(() => Actions.TurnAsync(w.TableId, w.AlicePc, 90, null));
        // Nor through the command: the agent turns its table's NPCs only
        await Denied(() => TurnAsync(w, w.AliceToken, 90));
        Assert.AreEqual(0.0, await FacingAsync(w.AliceToken));
    }

    private async Task<(string Summary, AgentActionResult Result)> MoveApprovedAsync(World w, NpcMoveRequest request, double facingBefore = 0)
    {
        var move = Actions.MoveAsync(w.TableId, w.Goblin, request, null);
        NpcProposal? proposal = null;
        for (var i = 0; i < 300 && proposal == null; i++)
        {
            proposal = Queue.GetPending(w.TableId).FirstOrDefault();
            if (proposal == null)
                await Task.Delay(10);
        }
        Assert.IsNotNull(proposal, "No proposal reached the GM.");
        Assert.AreEqual(facingBefore, await FacingAsync(w.GoblinToken), "Nothing turns before the GM approves");
        Assert.IsTrue(Queue.Approve(proposal.Id));
        return (proposal.Summary, await move);
    }

    [TestMethod]
    public async Task AgentMove_WithFacing_MovesThenFaces()
    {
        var w = await SetupAsync();
        SignInAsAgent(w.TableId);
        var (summary, result) = await MoveApprovedAsync(w, new NpcMoveRequest { ToX = 4.5, ToY = 6.5, Facing = 90 });
        StringAssert.Contains(summary, "then faces E (90°)");
        Assert.AreEqual(nameof(AgentActionOutcome.Done), result.Outcome, result.Message);
        StringAssert.Contains(result.Message, "It faces E (90°)");
        var token = (await SceneDal.GetTokenAsync(w.GoblinToken))!;
        Assert.AreEqual((4.5, 6.5, 90.0), (token.X, token.Y, token.Rotation));
    }

    [TestMethod]
    public async Task AgentMove_WithoutFacing_KeepsFacing()
    {
        var w = await SetupAsync();
        SignInAsAgent(w.TableId);
        await Actions.TurnAsync(w.TableId, w.Goblin, 225, null);
        var (_, result) = await MoveApprovedAsync(w, new NpcMoveRequest { ToX = 5.5, ToY = 6.5 }, facingBefore: 225);
        Assert.AreEqual(nameof(AgentActionOutcome.Done), result.Outcome, result.Message);
        var token = (await SceneDal.GetTokenAsync(w.GoblinToken))!;
        Assert.AreEqual((5.5, 6.5, 225.0), (token.X, token.Y, token.Rotation));
    }

    [TestMethod]
    public async Task AgentMove_TurnNotAllowedAfterMove_DoneSaysItCouldntTurn()
    {
        var w = await SetupAsync();
        SignInAsAgent(w.TableId);
        FailTurns = true;
        var (_, result) = await MoveApprovedAsync(w, new NpcMoveRequest { ToX = 4.5, ToY = 6.5, Facing = 90 });
        Assert.AreEqual(nameof(AgentActionOutcome.Done), result.Outcome, result.Message);
        StringAssert.Contains(result.Message, "It couldn't turn: it isn't allowed to turn that token.");
        var token = (await SceneDal.GetTokenAsync(w.GoblinToken))!;
        Assert.AreEqual((4.5, 6.5, 0.0), (token.X, token.Y, token.Rotation), "The move stands; the facing doesn't change");
    }

    [TestMethod]
    public async Task AgentTurn_TurnNotAllowed_AgentActionException()
    {
        var w = await SetupAsync();
        SignInAsAgent(w.TableId);
        FailTurns = true;
        var ex = await Assert.ThrowsAsync<AgentActionException>(() => Actions.TurnAsync(w.TableId, w.Goblin, 90, null));
        Assert.AreEqual("Goblin can't turn: it isn't allowed to turn that token.", ex.Message);
    }

    [TestMethod]
    public async Task GetSurroundings_NoMapOrNoToken_FacingNull()
    {
        var w = await SetupAsync();
        await SceneDal.RemoveTokenAsync(w.GoblinToken);
        SignInAsAgent(w.TableId);
        var noToken = await Actions.GetSurroundingsAsync(w.TableId, w.Goblin);
        Assert.IsFalse(noToken.OnMap);
        Assert.IsNull(noToken.Facing);
        Assert.IsNull(noToken.FacingCompass);

        await TableDal.SetActiveSceneAsync(w.TableId, null);
        var noMap = await Actions.GetSurroundingsAsync(w.TableId, w.Goblin);
        Assert.IsFalse(noMap.OnMap);
        Assert.IsNull(noMap.Facing);
    }

    [TestMethod]
    public async Task GetSurroundings_OnMap_ReportsFacings()
    {
        var w = await SetupAsync();
        await TurnAsync(w, w.AliceToken, 180);
        SignInAsAgent(w.TableId);
        await Actions.TurnAsync(w.TableId, w.Goblin, 315, null);
        var surroundings = await Actions.GetSurroundingsAsync(w.TableId, w.Goblin);
        Assert.IsTrue(surroundings.OnMap);
        Assert.AreEqual(((int?)315, "NW"), (surroundings.Facing, surroundings.FacingCompass));
        var alia = surroundings.Sees.Single(s => s.CharacterId == w.AlicePc);
        Assert.AreEqual((180, "S"), (alia.Facing, alia.FacingCompass));
    }
}
