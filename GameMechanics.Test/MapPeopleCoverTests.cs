using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Agents;
using GameMechanics.Combat;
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
/// Battle map stage 18, cover from people (design/BATTLE_MAP.md "Built (stage 18)"; Rocky 2026-12-08): a standing
/// character in the line of fire gives the target ½ cover against a ranged attack, the higher of it and the walls';
/// the suggestion names whom the attacker's side may know; a miss past someone gives the GM a GM-only line.
/// </summary>
[TestClass]
public class MapPeopleCoverTests : TestBase
{
    private const double Mps = 1.5;
    private const int Gm = 42, Alice = 101;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private ISceneDal SceneDal => Services!.GetRequiredService<ISceneDal>();
    private ITableDal TableDal => Services!.GetRequiredService<ITableDal>();
    private MapQueries Queries => Services!.GetRequiredService<MapQueries>();

    /// <summary>Alia (Alice's PC), Bram (a PC), the Innkeeper (an NPC players see), the Lurker (an NPC hidden from
    /// players) and a Goblin (an NPC), at a table with no map up.</summary>
    private sealed record World(Guid TableId, int Alia, int Bram, int Innkeeper, int Lurker, int Goblin);

    private async Task<World> SetupAsync()
    {
        InitServices();
        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        async Task<int> NewAsync(int playerId, string name, bool npc = false, bool visible = true)
        {
            var c = portal.Create(playerId);
            c.Name = name;
            c.IsNpc = npc;
            c.VisibleToPlayers = visible;
            return (await c.SaveAsync()).Id;
        }
        var alia = await NewAsync(Alice, "Alia");
        var bram = await NewAsync(Alice, "Bram");
        var innkeeper = await NewAsync(Gm, "Innkeeper", npc: true);
        var lurker = await NewAsync(Gm, "Lurker", npc: true, visible: false);
        var goblin = await NewAsync(Gm, "Goblin", npc: true);
        var table = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        foreach (var (id, playerId) in new[] { (alia, Alice), (bram, Alice), (innkeeper, Gm), (lurker, Gm), (goblin, Gm) })
            await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = id, PlayerId = playerId, JoinedAt = DateTime.UtcNow });
        return new World(table.Id, alia, bram, innkeeper, lurker, goblin);
    }

    /// <summary>Puts up a 30 × 20 scene (1.5 m squares) with these walls and tokens (positions in squares).</summary>
    private async Task<int> SceneAsync(Guid tableId, IEnumerable<MapWallDto> walls, params (int CharacterId, double X, double Y)[] tokens)
    {
        var scene = await SceneDal.AddSceneAsync(new SceneDto
        {
            TableId = tableId,
            Name = "Yard",
            Document = new MapDocumentDto
            {
                Grid = new MapGridDto { WidthSquares = 30, HeightSquares = 20, MetersPerSquare = Mps },
                Walls = walls.ToList()
            }
        });
        foreach (var (id, x, y) in tokens)
            await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = id, Name = $"#{id}", X = x, Y = y });
        await TableDal.SetActiveSceneAsync(tableId, scene.Id);
        return scene.Id;
    }

    // ----- The geometry -----

    // Attacker at (0, 0), target at (10, 0) (meters); a 1 m person (radius 0.5) at (x, y)
    [TestMethod]
    [DataRow(5.0, 0.0, true, DisplayName = "Squarely in the middle")]
    [DataRow(5.0, 0.4, true, DisplayName = "Off the line, the line still crosses the footprint")]
    [DataRow(5.0, 0.5, false, DisplayName = "The line touches the edge: not crossing")]
    [DataRow(5.0, 0.8, false, DisplayName = "Beside the line")]
    [DataRow(11.0, 0.0, false, DisplayName = "Behind the target")]
    [DataRow(-1.0, 0.0, false, DisplayName = "Behind the attacker")]
    [DataRow(9.0, 0.3, true, DisplayName = "Just in front of the target")]
    public void InLineOfFire_PersonAt_CrossedWhenTheLineBetweenMiddlesCrossesItsFootprint(double x, double y, bool crossed) =>
        Assert.AreEqual(crossed, MapCover.InLineOfFire(
            new MapFootprint(new MapPoint(0, 0), 1), new MapFootprint(new MapPoint(10, 0), 1), new MapFootprint(new MapPoint(x, y), 1)));

    [TestMethod]
    public void InLineOfFire_BigPerson_ItsWholeFootprintCounts() =>
        // A Huge ogre (3 m) whose middle is 1.4 m off the line is still in the way
        Assert.IsTrue(MapCover.InLineOfFire(
            new MapFootprint(new MapPoint(0, 0), 1), new MapFootprint(new MapPoint(10, 0), 1), new MapFootprint(new MapPoint(5, 1.4), 3)));

    [TestMethod]
    [DataRow(CoverType.None, false, CoverType.None)]
    [DataRow(CoverType.None, true, CoverType.Half)]
    [DataRow(CoverType.Half, true, CoverType.Half)]
    [DataRow(CoverType.ThreeQuarters, true, CoverType.ThreeQuarters)]
    [DataRow(CoverType.Full, true, CoverType.Full)]
    public void WithPeople_WallsCover_TheHigherNotAdded(CoverType walls, bool anyone, CoverType expected) =>
        Assert.AreEqual(expected, MapCover.WithPeople(walls, anyone));

    [TestMethod]
    public void StandsInTheWay_TokenKinds_OnlyStandingCharacters()
    {
        SceneTokenDto Character(bool dead = false, bool out_ = false) => new()
        {
            Kind = SceneTokenKind.Character, CharacterId = 1,
            Character = new SceneTokenCharacterDto { Name = "Bram", IsDead = dead, IsPassedOut = out_ }
        };
        Assert.IsTrue(MapCover.StandsInTheWay(Character()));
        Assert.IsFalse(MapCover.StandsInTheWay(Character(dead: true)), "The dead lie on the floor");
        Assert.IsFalse(MapCover.StandsInTheWay(Character(out_: true)), "...and so do the passed out");
        Assert.IsFalse(MapCover.StandsInTheWay(new SceneTokenDto { Kind = SceneTokenKind.Object, Name = "Crate" }), "Objects' cover is the object walls'");
        Assert.IsFalse(MapCover.StandsInTheWay(new SceneTokenDto { Kind = SceneTokenKind.Character, CharacterId = 1 }), "A character that is gone");
    }

    // Stage 21 (Rocky 2026-12-08): a prone token gives no cover from people; a crouching one still stands in the way
    [TestMethod]
    [DataRow(TokenPosture.Standing, true)]
    [DataRow(TokenPosture.Crouching, true)]
    [DataRow(TokenPosture.Prone, false)]
    public void StandsInTheWay_Posture_ProneNever(TokenPosture posture, bool stands) =>
        Assert.AreEqual(stands, MapCover.StandsInTheWay(new SceneTokenDto
        {
            Kind = SceneTokenKind.Character, CharacterId = 1, Posture = posture,
            Character = new SceneTokenCharacterDto { Name = "Bram" }
        }));

    [TestMethod]
    public void InTheWayText_NamedAndUnnamed_EachPersonOnce()
    {
        Assert.AreEqual("", MapCover.InTheWayText([]));
        Assert.AreEqual("Bram in the way", MapCover.InTheWayText([new(1, "Bram", true)]));
        Assert.AreEqual("someone in the way", MapCover.InTheWayText([new(1, "Lurker", false)]));
        Assert.AreEqual("2 people in the way", MapCover.InTheWayText([new(1, "Lurker", false), new(2, "Shade", false)]));
        Assert.AreEqual("Bram, Cara and someone in the way",
            MapCover.InTheWayText([new(1, "Bram", true), new(2, "Lurker", false), new(3, "Cara", true)]));
        Assert.AreEqual("Goblin and Goblin in the way", MapCover.InTheWayText([new(1, "Goblin", true), new(2, "Goblin", true)]),
            "Two characters of one name are two people");
    }

    [TestMethod]
    public void InLineOfFireText_TwoOfOneName_BothAndWere() =>
        Assert.AreEqual("Goblin and Goblin were in the line of fire",
            MapCover.InLineOfFireText([new(1, "Goblin", true), new(2, "Goblin", false)]));

    // ----- The facts -----

    [TestMethod]
    public async Task GetFactsAsync_PlayerShootsPastAnNpc_HalfCoverNamingIt()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, [], (w.Alia, 1.5, 1.5), (w.Innkeeper, 5.5, 1.5), (w.Goblin, 10.5, 1.5));
        SignIn(Alice, GameMechanics.Player.Roles.Player);

        var facts = await Queries.GetFactsAsync(w.TableId, w.Alia, w.Goblin);

        Assert.AreEqual(CoverType.Half, facts.SuggestedCover);
        Assert.AreEqual(w.Innkeeper, facts.InTheWay.Single().CharacterId);
        Assert.IsTrue(facts.InTheWay.Single().Named);
        Assert.AreEqual("12.5 m (Range 4), half cover (Innkeeper in the way)", facts.Describe());
    }

    // Review (round 2): one rule, whoever builds the attack: an NPC the GM hid never adds cover or a note to any facts
    // ("someone in the way" would give the ambush away, and the GM's or an agent's attack on a player character reaches
    // that player's panels). It isn't in InTheWay at all; only the GM's line on a miss, read from the scene at
    // resolution, names it (ExchangePaymentsTests). An attack between two NPCs doesn't count it either (documented:
    // facts don't know who will read them)
    [TestMethod]
    [DataRow("Player", "Alia", "Goblin", DisplayName = "A player's attack")]
    [DataRow("Gm", "Alia", "Goblin", DisplayName = "The GM builds a player's attack")]
    [DataRow("Gm", "Goblin", "Alia", DisplayName = "The GM builds an NPC's attack on a player character")]
    [DataRow("Agent", "Goblin", "Alia", DisplayName = "The agent builds an NPC's attack on a player character")]
    [DataRow("Gm", "Goblin", "Innkeeper", DisplayName = "The GM: NPC against NPC")]
    [DataRow("Agent", "Goblin", "Innkeeper", DisplayName = "The agent: NPC against NPC")]
    public async Task GetFactsAsync_GmHiddenNpcInTheWay_NoCoverNoNoteWhoeverBuildsIt(string caller, string attackerName, string targetName)
    {
        var w = await SetupAsync();
        int Id(string name) => name switch { "Alia" => w.Alia, "Goblin" => w.Goblin, _ => w.Innkeeper };
        await SceneAsync(w.TableId, [], (Id(attackerName), 1.5, 1.5), (w.Lurker, 5.5, 1.5), (Id(targetName), 10.5, 1.5));
        switch (caller)
        {
            case "Player": SignIn(Alice, GameMechanics.Player.Roles.Player); break;
            case "Gm": SignIn(Gm, GameMechanics.Player.Roles.GameMaster); break;
            default: SignInAsAgent(w.TableId); break;
        }

        var facts = await Queries.GetFactsAsync(w.TableId, Id(attackerName), Id(targetName));

        Assert.IsTrue(facts.Known);
        Assert.AreEqual(CoverType.None, facts.SuggestedCover, "No cover from a token players aren't shown");
        Assert.AreEqual(0, facts.InTheWay.Count, "Nothing about the Lurker in the facts");
        Assert.AreEqual("", facts.CoverNote);
        Assert.AreEqual("12.5 m (Range 4), in sight", facts.Describe());
    }

    // Review (round 2): a player's facts hold nothing at all about the hidden NPC: not its id, not its name
    [TestMethod]
    public async Task GetFactsAsync_GmHiddenNpcInTheWay_APlayersFactsSayNothingOfIt()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, [], (w.Alia, 1.5, 1.5), (w.Lurker, 5.5, 1.5), (w.Goblin, 10.5, 1.5));
        SignIn(Alice, GameMechanics.Player.Roles.Player);

        var facts = await Queries.GetFactsAsync(w.TableId, w.Alia, w.Goblin);

        var json = System.Text.Json.JsonSerializer.Serialize(facts);
        Assert.IsFalse(json.Contains("Lurker"), json);
        Assert.IsFalse(json.Contains($"\"CharacterId\":{w.Lurker}"), json);
        Assert.AreEqual(0, facts.InTheWay.Count);
    }

    // Review: a character players are shown but Alia doesn't see (invisible) still counts, as "someone": a real clue
    [TestMethod]
    public async Task GetFactsAsync_InvisiblePersonInTheWay_SomeoneForThePlayer()
    {
        var w = await SetupAsync();
        // (Not Bram: with Shared vision the party knows where its own members are)
        await SceneAsync(w.TableId, [], (w.Alia, 1.5, 1.5), (w.Innkeeper, 5.5, 1.5), (w.Goblin, 10.5, 1.5));
        await Services!.GetRequiredService<IDataPortal<GameMechanics.GamePlay.EffectSetter>>().ExecuteAsync(w.TableId, w.Innkeeper, (Guid?)null,
            EffectType.SpellEffect, "Invisibility", "", new GameMechanics.Effects.EffectState { Vision = new EffectVisionDto { Invisible = true } }.Serialize(), (long?)3600, true);
        SignIn(Alice, GameMechanics.Player.Roles.Player);

        var facts = await Queries.GetFactsAsync(w.TableId, w.Alia, w.Goblin);

        Assert.AreEqual(CoverType.Half, facts.SuggestedCover);
        Assert.AreEqual("(someone in the way)", facts.CoverNote, facts.Describe());
        Assert.IsFalse(facts.Describe().Contains("Innkeeper"), facts.Describe());
    }

    // Review: the line of fire ends at the first wall it runs into; nobody past it (in the next room) is in the way. A
    // doorway (y 5.6 to 7) between the rooms; the wall below it covers the line to a Goblin at y 5.5 (three-quarters)
    [TestMethod]
    [DataRow(5.5, 10.5, false, DisplayName = "Line into the wall: Bram behind it, in the next room, isn't in the way")]
    [DataRow(6.0, 10.5, true, DisplayName = "Line through the doorway: Bram on it in the next room is")]
    [DataRow(5.5, 5.5, true, DisplayName = "Line into the wall: Bram before it is")]
    public async Task GetFactsAsync_WallBetweenRooms_OnlyPeopleBeforeTheWallCount(double y, double bramX, bool inTheWay)
    {
        var w = await SetupAsync();
        MapWallDto Wall(double y0, double y1) => new() { Id = Guid.NewGuid(), A = new() { X = 8, Y = y0 }, B = new() { X = 8, Y = y1 } };
        await SceneAsync(w.TableId, [Wall(0, 5.6), Wall(7, 20)], (w.Alia, 2.5, y), (w.Bram, bramX, y), (w.Goblin, 12.5, y));

        var facts = await Queries.GetFactsAsync(w.TableId, w.Alia, w.Goblin);

        Assert.IsTrue(facts.HasLineOfSight, "The Goblin is seen, through the doorway");
        Assert.AreEqual(inTheWay, facts.InTheWay.Any(p => p.Name == "Bram"), string.Join(", ", facts.InTheWay));
    }

    [TestMethod]
    public async Task GetFactsAsync_NpcShootsPastAPlayerCharacter_Named()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Bram, 5.5, 1.5), (w.Alia, 10.5, 1.5));
        SignInAsAgent(w.TableId);

        var facts = await Queries.GetFactsAsync(w.TableId, w.Goblin, w.Alia);

        Assert.AreEqual("(Bram in the way)", facts.CoverNote);
    }

    // Review: an NPC attacker names only whom its own eye sees, as get_surroundings does (an invisible PC is "someone")
    [TestMethod]
    public async Task GetFactsAsync_NpcShootsPastAnInvisiblePc_Someone()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Bram, 5.5, 1.5), (w.Alia, 10.5, 1.5));
        await Services!.GetRequiredService<IDataPortal<GameMechanics.GamePlay.EffectSetter>>().ExecuteAsync(w.TableId, w.Bram, (Guid?)null,
            EffectType.SpellEffect, "Invisibility", "", new GameMechanics.Effects.EffectState { Vision = new EffectVisionDto { Invisible = true } }.Serialize(), (long?)3600, true);
        SignInAsAgent(w.TableId);

        var facts = await Queries.GetFactsAsync(w.TableId, w.Goblin, w.Alia);

        Assert.AreEqual("(someone in the way)", facts.CoverNote);
    }

    // Review: a low wall alone already gives the target ½ cover: the people aren't its reason, so they aren't named
    [TestMethod]
    public async Task GetFactsAsync_LowWallGivesHalfAlready_PeopleNotCredited()
    {
        var w = await SetupAsync();
        var crate = new MapWallDto
        {
            Id = Guid.NewGuid(), A = new() { X = 10, Y = 0 }, B = new() { X = 10, Y = 3 },
            IsObject = true, Sight = MapWallRestriction.None, Cover = MapWallCover.Half
        };
        await SceneAsync(w.TableId, [crate], (w.Alia, 1.5, 1.5), (w.Bram, 5.5, 1.5), (w.Goblin, 10.5, 1.5));

        var facts = await Queries.GetFactsAsync(w.TableId, w.Alia, w.Goblin);

        Assert.AreEqual(CoverType.Half, facts.SuggestedCover);
        Assert.AreEqual(CoverType.Half, facts.WallCover);
        Assert.AreEqual("Bram", facts.InTheWay.Single().Name, "He is still in the line of fire (the GM's line on a miss)");
        Assert.AreEqual("", facts.CoverNote);
        Assert.AreEqual("12.5 m (Range 4), half cover", facts.Describe());
    }

    // Review: a character with no name is called by its token's name, as the map shows it
    [TestMethod]
    public void PeopleInTheWay_CharacterWithoutAName_TheTokensName()
    {
        SceneTokenDto Token(int id, double x, string tokenName, string characterName) => new()
        {
            Id = Guid.NewGuid(), Kind = SceneTokenKind.Character, CharacterId = id, Name = tokenName, X = x, Y = 1,
            Character = new SceneTokenCharacterDto { Name = characterName }
        };
        var attacker = Token(1, 1, "A", "Alia");
        var target = Token(3, 9, "G", "Goblin");

        var people = MapCover.PeopleInTheWay([attacker, Token(2, 5, "Shadow", ""), target], attacker, target, 1.5, [], _ => true, counts: null);

        Assert.AreEqual("Shadow", people.Single().Name);
    }

    [TestMethod]
    public async Task GetFactsAsync_NobodyOnTheLine_NoCover()
    {
        var w = await SetupAsync();
        // Bram a square off the line (1.5 m beside it: his 0.5 m radius doesn't reach); the Innkeeper beyond the target
        await SceneAsync(w.TableId, [], (w.Alia, 1.5, 1.5), (w.Bram, 5.5, 2.5), (w.Goblin, 10.5, 1.5), (w.Innkeeper, 12.5, 1.5));

        var facts = await Queries.GetFactsAsync(w.TableId, w.Alia, w.Goblin);

        Assert.AreEqual(CoverType.None, facts.SuggestedCover);
        Assert.AreEqual(0, facts.InTheWay.Count);
        Assert.AreEqual("", facts.CoverNote);
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task GetFactsAsync_PersonDown_DoesntBlock(bool dead, bool passedOut)
    {
        var w = await SetupAsync();
        var dal = Services!.GetRequiredService<ICharacterDal>();
        var bram = await dal.GetCharacterAsync(w.Bram);
        if (dead)
            bram.DiedAtGameTime = 1;
        bram.IsPassedOut = passedOut;
        await dal.SaveCharacterAsync(bram);
        await SceneAsync(w.TableId, [], (w.Alia, 1.5, 1.5), (w.Bram, 5.5, 1.5), (w.Goblin, 10.5, 1.5));

        var facts = await Queries.GetFactsAsync(w.TableId, w.Alia, w.Goblin);

        Assert.AreEqual(CoverType.None, facts.SuggestedCover);
        Assert.AreEqual(0, facts.InTheWay.Count);
    }

    [TestMethod]
    [DataRow(TokenPosture.Prone, false, DisplayName = "Prone: not in the way")]
    [DataRow(TokenPosture.Crouching, true, DisplayName = "Crouching: still in the way")]
    public async Task GetFactsAsync_PersonByPosture_ProneDoesntBlock(TokenPosture posture, bool inTheWay)
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, [], (w.Alia, 1.5, 1.5), (w.Bram, 5.5, 1.5), (w.Goblin, 10.5, 1.5));
        var bram = (await SceneDal.GetTokensAsync(sceneId)).Single(t => t.CharacterId == w.Bram);
        await SceneDal.SetTokenPostureAsync(bram.Id, posture);

        var facts = await Queries.GetFactsAsync(w.TableId, w.Alia, w.Goblin);

        Assert.AreEqual(inTheWay ? CoverType.Half : CoverType.None, facts.SuggestedCover);
        Assert.AreEqual(inTheWay ? 1 : 0, facts.InTheWay.Count);
    }

    [TestMethod]
    public async Task GetFactsAsync_WallsGiveThreeQuarters_TheWallsWin()
    {
        var w = await SetupAsync();
        // A sight-blocking wall end hides most of the Goblin (stage 7's exposure), and Bram stands in the way too
        var wall = new MapWallDto { Id = Guid.NewGuid(), A = new() { X = 9, Y = 0 }, B = new() { X = 9, Y = 1.65 } };
        await SceneAsync(w.TableId, [wall], (w.Alia, 1.5, 1.5), (w.Bram, 5.5, 1.5), (w.Goblin, 10.5, 1.5));
        var walls = MapQueries.Facts(new MapFootprint(new MapPoint(1.5 * Mps, 1.5 * Mps), 1), new MapFootprint(new MapPoint(10.5 * Mps, 1.5 * Mps), 1),
            MapWallMapping.ToGeometry(new MapDocumentDto { Grid = new MapGridDto { MetersPerSquare = Mps }, Walls = [wall] }));
        Assert.AreEqual(CoverType.ThreeQuarters, walls.SuggestedCover, "The wall alone");

        var facts = await Queries.GetFactsAsync(w.TableId, w.Alia, w.Goblin);

        Assert.AreEqual(CoverType.ThreeQuarters, facts.SuggestedCover, "½ cover from Bram doesn't add to the wall's ¾");
        Assert.AreEqual("Bram", facts.InTheWay.Single().Name, "He is still in the line of fire (the GM's line on a miss)");
        Assert.AreEqual("", facts.CoverNote, "The cover isn't his");
        StringAssert.Contains(facts.Describe(), "three-quarters cover");
    }

    [TestMethod]
    public async Task GetFactsAsync_SeveralInTheWay_NearestFirst()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, [], (w.Alia, 1.5, 1.5), (w.Innkeeper, 8.5, 1.5), (w.Bram, 4.5, 1.5), (w.Goblin, 10.5, 1.5));

        var facts = await Queries.GetFactsAsync(w.TableId, w.Alia, w.Goblin);

        CollectionAssert.AreEqual(new[] { "Bram", "Innkeeper" }, facts.InTheWay.Select(p => p.Name).ToArray());
        Assert.AreEqual("(Bram and Innkeeper in the way)", facts.CoverNote);
    }

    [TestMethod]
    public async Task PlanBlindAttackAsync_SomeoneInTheWayOfTheSpot_TargetsCoverAndTheGmsNames()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, [], (w.Alia, 1.5, 1.5), (w.Bram, 5.5, 1.5), (w.Goblin, 10.5, 1.5));
        SignIn(Gm, GameMechanics.Player.Roles.GameMaster);

        var atGoblin = await Queries.PlanBlindAttackAsync(w.TableId, w.Alia, new MapPoint(10.5, 1.5));
        var atNothing = await Queries.PlanBlindAttackAsync(w.TableId, w.Alia, new MapPoint(14.5, 1.5));

        Assert.AreEqual(w.Goblin, atGoblin.TargetCharacterId);
        Assert.AreEqual(CoverType.Half, atGoblin.Facts.SuggestedCover, "The Goblin's cover against the shot");
        Assert.AreEqual("Bram", atGoblin.Facts.InTheWay.Single().Name);
        Assert.IsNull(atNothing.TargetCharacterId);
        Assert.AreEqual(CoverType.None, atNothing.Facts.SuggestedCover, "Nobody there to have cover");
        CollectionAssert.AreEqual(new[] { "Bram", "Goblin" }, atNothing.Facts.InTheWay.Select(p => p.Name).ToArray(),
            "...but Bram and the Goblin are in the line of fire to the spot past him (the GM's notice)");
    }

    [TestMethod]
    public async Task FireBlindMissAsync_ShotPastSomeoneHitsNothing_TheGmsNoticeNamesThem()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, [], (w.Alia, 1.5, 1.5), (w.Lurker, 5.5, 1.5));
        var dal = Services!.GetRequiredService<ICharacterDal>();
        var alia = await dal.GetCharacterAsync(w.Alia);
        alia.ActionPointMax = 10;
        alia.ActionPointAvailable = 6;
        alia.FatValue = 10;
        await dal.SaveCharacterAsync(alia);
        var spot = new MapPoint(10.5, 1.5);
        var blind = await Queries.PlanBlindAttackAsync(w.TableId, w.Alia, spot);
        Assert.AreEqual(0, blind.Facts.InTheWay.Count, "The Lurker is hidden from players: never in the attack's facts");
        var shot = new TargetingAttackerData
        {
            ActionType = TargetingActionType.RangedAttack, SkillAS = 10, WeaponName = "Bow",
            ActionCostType = ActionCostType.OneAPOneFat, CurrentLoadedAmmo = 1, Map = blind.Facts, BlindSpot = spot
        };

        var result = await Services!.GetRequiredService<TargetedExchange>()
            .FireBlindMissAsync(w.TableId, w.Alia, "Alia", shot, MapQueries.SpotText(spot));

        Assert.IsTrue(result.Done, result.Message);
        var notice = Services!.GetRequiredService<TriggerPromptQueue>().GetPending(w.TableId).Single();
        StringAssert.Contains(notice.Summary, "nothing is there, so the attack misses. Lurker was in the line of fire. Your call");
    }

    // Stage 21: the GM's line on a miss (read from the scene at resolution) leaves a prone person out too
    [TestMethod]
    public async Task FireBlindMissAsync_ShotOverSomeoneProne_TheGmsNoticeDoesntNameThem()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, [], (w.Alia, 1.5, 1.5), (w.Lurker, 5.5, 1.5));
        var lurker = (await SceneDal.GetTokensAsync(sceneId)).Single(t => t.CharacterId == w.Lurker);
        await SceneDal.SetTokenPostureAsync(lurker.Id, TokenPosture.Prone);
        var dal = Services!.GetRequiredService<ICharacterDal>();
        var alia = await dal.GetCharacterAsync(w.Alia);
        alia.ActionPointMax = 10;
        alia.ActionPointAvailable = 6;
        alia.FatValue = 10;
        await dal.SaveCharacterAsync(alia);
        var spot = new MapPoint(10.5, 1.5);
        var blind = await Queries.PlanBlindAttackAsync(w.TableId, w.Alia, spot);
        var shot = new TargetingAttackerData
        {
            ActionType = TargetingActionType.RangedAttack, SkillAS = 10, WeaponName = "Bow",
            ActionCostType = ActionCostType.OneAPOneFat, CurrentLoadedAmmo = 1, Map = blind.Facts, BlindSpot = spot
        };

        var result = await Services!.GetRequiredService<TargetedExchange>()
            .FireBlindMissAsync(w.TableId, w.Alia, "Alia", shot, MapQueries.SpotText(spot));

        Assert.IsTrue(result.Done, result.Message);
        var notice = Services!.GetRequiredService<TriggerPromptQueue>().GetPending(w.TableId).Single();
        StringAssert.Contains(notice.Summary, "nothing is there, so the attack misses.");
        Assert.IsFalse(notice.Summary.Contains("Lurker"), notice.Summary);
    }

    // ----- The attack and the defense -----

    private static TargetingAttackerData Shot(TargetingActionType type, MapTargetFacts facts) =>
        new() { ActionType = type, WeaponName = "Bow", Map = facts };

    private static MapTargetFacts InTheWay(CoverType walls, params MapPersonInTheWay[] people) =>
        new MapTargetFacts { Known = true, Meters = 12, RangeValue = 4, SuggestedCover = walls }.WithPeople(people);

    [TestMethod]
    [DataRow(TargetingActionType.RangedAttack, CoverType.None, CoverType.Half, "(Bram in the way)")]
    [DataRow(TargetingActionType.RangedAttack, CoverType.ThreeQuarters, CoverType.ThreeQuarters, "")]
    [DataRow(TargetingActionType.MeleeAttack, CoverType.None, CoverType.None, "")]
    public void DefenderCover_PersonInTheWay_HalfCoverWithItsNote(TargetingActionType type, CoverType walls, CoverType expected, string note)
    {
        var attack = Shot(type, InTheWay(walls, new MapPersonInTheWay(2, "Bram", true)));

        Assert.AreEqual(expected, MapTargeting.DefenderCover(attack));
        Assert.AreEqual(note, MapTargeting.DefenderCoverNote(attack));
    }

    // ----- The GM's line on a miss -----

    private static TargetingInteraction Resolved(TargetingAttackerData attack, bool hit, params bool[] shots) => new()
    {
        TableId = Guid.NewGuid(),
        AttackerId = 1,
        AttackerName = "Alia",
        DefenderId = 3,
        DefenderName = "Goblin",
        AttackerData = attack,
        State = TargetingState.Resolved,
        Resolution = new TargetingResolutionData
        {
            IsHit = hit,
            Shots = shots.Select((h, i) => new RangedShotResult { ShotNumber = i + 1, RV = h ? 1 : -1 }).ToList()
        }
    };

    private static TargetingAttackerData RangedShot => new() { ActionType = TargetingActionType.RangedAttack, WeaponName = "Bow" };

    [TestMethod]
    public void MissLine_SingleShotMissedPastBram_NamesHimForTheGm() =>
        Assert.AreEqual("Alia's shot missed; Bram was in the line of fire: your call.",
            MapCover.MissLine(Resolved(RangedShot, false, false), [new MapPersonInTheWay(2, "Bram", true)]));

    [TestMethod]
    public void MissLine_BurstMissedPastTwo_NamesEveryoneEvenUnnamed() =>
        Assert.AreEqual("Alia's burst missed; Bram and Lurker were in the line of fire: your call.",
            MapCover.MissLine(Resolved(RangedShot, false, false, false, false),
                [new MapPersonInTheWay(2, "Bram", true), new MapPersonInTheWay(4, "Lurker", false)]));

    [TestMethod]
    [DataRow(TargetingActionType.RangedAttack, true, false, DisplayName = "A hit")]
    [DataRow(TargetingActionType.RangedAttack, false, true, DisplayName = "A burst with one round hitting")]
    [DataRow(TargetingActionType.MeleeAttack, false, false, DisplayName = "Melee")]
    public void MissLine_NotAMissedShot_None(TargetingActionType type, bool hit, bool oneRoundHits)
    {
        var attack = new TargetingAttackerData { ActionType = type, WeaponName = "Bow" };
        var interaction = type == TargetingActionType.RangedAttack
            ? Resolved(attack, hit, false, oneRoundHits, false)
            : Resolved(attack, hit);

        Assert.IsFalse(MapCover.IsMissedShot(interaction));
        Assert.IsNull(MapCover.MissLine(interaction, [new MapPersonInTheWay(2, "Bram", true)]));
    }

    [TestMethod]
    public void MissLine_NobodyInTheWay_None() =>
        Assert.IsNull(MapCover.MissLine(Resolved(RangedShot, false, false), []));

    // ----- NPC agents -----

    [TestMethod]
    public async Task GetSurroundings_SomeoneInTheNpcsLineOfFire_CoverAndWhoInTheWay()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Bram, 5.5, 1.5), (w.Alia, 10.5, 1.5), (w.Innkeeper, 5.5, 6.5));
        SignInAsAgent(w.TableId);

        var s = await Services!.GetRequiredService<NpcAgentActions>().GetSurroundingsAsync(w.TableId, w.Goblin);

        var alia = s.Sees.Single(t => t.CharacterId == w.Alia);
        Assert.AreEqual("Half", alia.Cover);
        Assert.AreEqual("Bram in the way", alia.InTheWay);
        var innkeeper = s.Sees.Single(t => t.CharacterId == w.Innkeeper);
        Assert.AreEqual("None", innkeeper.Cover);
        Assert.IsNull(innkeeper.InTheWay);
    }

    // Review (round 2): get_surroundings names only whom the NPC sees, as its attack's facts do: Bram, only sensed beside
    // the Goblin in the dark, is "someone" (Alia lit by her torch is seen)
    [TestMethod]
    public async Task GetSurroundings_PersonOnlySensedInTheWay_Someone()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Bram, 2.5, 1.5), (w.Alia, 10.5, 1.5));
        var scene = await SceneDal.GetSceneAsync(sceneId);
        scene.Document.AmbientLight = 0;
        await SceneDal.SaveSceneDocumentAsync(scene);
        await Services!.GetRequiredService<IDataPortal<GameMechanics.GamePlay.EffectSetter>>().ExecuteAsync(w.TableId, w.Alia, (Guid?)null,
            EffectType.SpellEffect, "Torch", "", new GameMechanics.Effects.EffectState { Light = new EffectLightDto { BrightMeters = 3, DimMeters = 6 } }.Serialize(), (long?)3600, true);
        SignInAsAgent(w.TableId);

        var s = await Services!.GetRequiredService<NpcAgentActions>().GetSurroundingsAsync(w.TableId, w.Goblin);
        var facts = await Queries.GetFactsAsync(w.TableId, w.Goblin, w.Alia);

        Assert.IsTrue(s.Sees.Single(t => t.CharacterId == w.Bram).OnlySensed, "The setup: Bram only sensed");
        var alia = s.Sees.Single(t => t.CharacterId == w.Alia);
        Assert.IsFalse(alia.OnlySensed, "The setup: Alia seen by her torch");
        Assert.AreEqual("Half", alia.Cover);
        Assert.AreEqual("someone in the way", alia.InTheWay);
        Assert.AreEqual("(someone in the way)", facts.CoverNote, "The attack's facts say the same");
    }

    // Review (round 2): the same rule as the attack facts': an NPC the GM hid gives the NPC's target no cover
    [TestMethod]
    public async Task GetSurroundings_GmHiddenNpcInTheWay_NoCover()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, [], (w.Goblin, 1.5, 1.5), (w.Lurker, 5.5, 1.5), (w.Alia, 10.5, 1.5));
        SignInAsAgent(w.TableId);

        var s = await Services!.GetRequiredService<NpcAgentActions>().GetSurroundingsAsync(w.TableId, w.Goblin);

        var alia = s.Sees.Single(t => t.CharacterId == w.Alia);
        Assert.AreEqual("None", alia.Cover);
        Assert.IsNull(alia.InTheWay);
    }
}
