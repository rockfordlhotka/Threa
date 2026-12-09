using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Agents;
using GameMechanics.Combat;
using GameMechanics.GamePlay;
using GameMechanics.Items;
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
/// Battle map stage 7 (design/BATTLE_MAP.md "Using positions in the rules", "Built (stage 7)"): the
/// facts <see cref="MapQueries"/> reads from a table's active scene, what
/// <see cref="AttackOptions.WithMap"/> fills in and refuses, the GM's "allow anyway", NPC agents'
/// refusals, the defender's suggested cover and area templates.
/// </summary>
[TestClass]
public class MapCombatTests : TestBase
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
    private MapQueries Queries => Services!.GetRequiredService<MapQueries>();

    private sealed record World(Guid TableId, int Archer, int Target, int Other);

    /// <summary>A table with three characters (an archer, a target, another), no map up.</summary>
    private async Task<World> SetupAsync()
    {
        InitServices();
        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        async Task<int> NewAsync(string name)
        {
            var c = portal.Create(42);
            c.Name = name;
            return (await c.SaveAsync()).Id;
        }
        var archer = await NewAsync("Archer");
        var target = await NewAsync("Target");
        var other = await NewAsync("Other");
        var table = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Field", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        foreach (var id in new[] { archer, target, other })
            await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = id, PlayerId = 42, JoinedAt = DateTime.UtcNow });
        return new World(table.Id, archer, target, other);
    }

    /// <summary>Puts up a 60 × 20 scene (1.5 m squares) with these walls and tokens (positions in squares).</summary>
    private Task<int> SceneAsync(Guid tableId, IEnumerable<MapWallDto> walls, params (int CharacterId, double X, double Y)[] tokens) =>
        SceneOnGridAsync(tableId, walls, Mps, tokens);

    private async Task<int> SceneOnGridAsync(Guid tableId, IEnumerable<MapWallDto> walls, double metersPerSquare, params (int CharacterId, double X, double Y)[] tokens)
    {
        var scene = await SceneDal.AddSceneAsync(new SceneDto
        {
            TableId = tableId,
            Name = "Field",
            Document = new MapDocumentDto
            {
                Grid = new MapGridDto { WidthSquares = 60, HeightSquares = 20, MetersPerSquare = metersPerSquare },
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

    // ----- MapQueries -----

    [TestMethod]
    public async Task GetFactsAsync_NoActiveScene_Unknown()
    {
        var w = await SetupAsync();

        var facts = await Queries.GetFactsAsync(w.TableId, w.Archer, w.Target);

        Assert.IsFalse(facts.Known);
        Assert.AreEqual("", facts.Describe());
    }

    [TestMethod]
    public async Task GetFactsAsync_TargetHasNoToken_Unknown()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, [], (w.Archer, 1.5, 1.5));

        Assert.IsFalse((await Queries.GetFactsAsync(w.TableId, w.Archer, w.Target)).Known);
        Assert.IsFalse((await Queries.GetFactsAsync(w.TableId, w.Target, w.Archer)).Known, "An attacker without a token knows nothing either");
    }

    [TestMethod]
    public async Task GetFactsAsync_OpenGround_EdgeToEdgeMetersAndRangeRoundedUp()
    {
        var w = await SetupAsync();
        // 11 squares apart = 16.5 m between middles, 15.5 m edge to edge (Range 4); 12 squares = 17 m (Range 5)
        await SceneAsync(w.TableId, [], (w.Archer, 1.5, 1.5), (w.Target, 12.5, 1.5), (w.Other, 13.5, 1.5));

        var facts = await Queries.GetFactsAsync(w.TableId, w.Archer, [w.Target, w.Other]);

        Assert.IsTrue(facts[w.Target].Known);
        Assert.AreEqual(15.5, facts[w.Target].Meters, 1e-9);
        Assert.AreEqual(4, facts[w.Target].RangeValue);
        Assert.AreEqual(17.0, facts[w.Other].Meters, 1e-9);
        Assert.AreEqual(5, facts[w.Other].RangeValue, "17 m is past Range 4's 16 m: round up");
        Assert.IsTrue(facts[w.Target].HasLineOfSight);
        Assert.AreEqual(CoverType.None, facts[w.Target].SuggestedCover);
        Assert.IsFalse(facts[w.Target].InReach());
        Assert.AreEqual("15.5 m (Range 4), in sight", facts[w.Target].Describe());
    }

    [TestMethod]
    public async Task GetFactsAsync_WallBetween_NoLineOfSight()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, [Wall(5, 0, 5, 10)], (w.Archer, 1.5, 1.5), (w.Target, 8.5, 1.5), (w.Other, 1.5, 12.5));

        var facts = await Queries.GetFactsAsync(w.TableId, w.Archer, [w.Target, w.Other]);

        Assert.IsFalse(facts[w.Target].HasLineOfSight);
        Assert.AreEqual(CoverType.Full, facts[w.Target].SuggestedCover);
        Assert.IsTrue(facts[w.Other].HasLineOfSight, "A target the wall isn't in front of is seen");
    }

    [TestMethod]
    public async Task GetFactsAsync_OpenDoorInTheWall_SeenThrough()
    {
        var w = await SetupAsync();
        var door = Wall(5, 0, 5, 10);
        door.Door = MapDoorKind.Door;
        door.DoorState = MapDoorState.Open;
        await SceneAsync(w.TableId, [door], (w.Archer, 1.5, 1.5), (w.Target, 8.5, 1.5));

        Assert.IsTrue((await Queries.GetFactsAsync(w.TableId, w.Archer, w.Target)).HasLineOfSight);
    }

    [TestMethod]
    public async Task GetFactsAsync_LowWallNextToTheTarget_SuggestsItsCover()
    {
        var w = await SetupAsync();
        // A crate edge (an object that doesn't block sight) a quarter meter in front of the target
        var crate = Wall(12, 0, 12, 3);
        crate.IsObject = true;
        crate.Sight = MapWallRestriction.None;
        crate.Cover = MapWallCover.Half;
        await SceneAsync(w.TableId, [crate], (w.Archer, 1.5, 1.5), (w.Target, 12.5, 1.5));

        var facts = await Queries.GetFactsAsync(w.TableId, w.Archer, w.Target);

        Assert.IsTrue(facts.HasLineOfSight);
        Assert.AreEqual(CoverType.Half, facts.SuggestedCover);
        Assert.AreEqual("15.5 m (Range 4), half cover", facts.Describe());
    }

    [TestMethod]
    public async Task GetFactsAsync_OneAndAHalfMeterSquares_ReachIsDistanceOnly()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, [], (w.Archer, 1.5, 1.5), (w.Target, 2.5, 2.5), (w.Other, 3.5, 1.5));

        var facts = await Queries.GetFactsAsync(w.TableId, w.Archer, [w.Target, w.Other]);

        Assert.AreEqual(1.5 * Math.Sqrt(2) - 1, facts[w.Target].Meters, 1e-9, "Diagonal neighbours: 1.12 m edge to edge");
        Assert.IsTrue(facts[w.Target].InReach(1), "1.12 m is within Range 1's 1 m and the 0.25 m tolerance");
        Assert.AreEqual(2.0, facts[w.Other].Meters, 1e-9);
        Assert.IsFalse(facts[w.Other].InReach(1), "Two squares away is out of Range 1");
        Assert.IsTrue(facts[w.Other].InReach(2), "...and within Range 2 (4 m)");
    }

    // Stage 17 (Rocky 2026-12-08): reach is distance only, edge to edge, with the 0.25 m tolerance
    [TestMethod]
    [DataRow(0.0, 1, true)]
    [DataRow(1.0, 1, true)]
    [DataRow(1.12, 1, true)]
    [DataRow(1.25, 1, true)]
    [DataRow(1.3, 1, false)]
    [DataRow(2.0, 1, false)]
    [DataRow(2.0, 2, true)]
    [DataRow(4.0, 2, true)]
    [DataRow(4.25, 2, true)]
    [DataRow(4.3, 2, false)]
    [DataRow(4.25, 5, true)]   // past the longest reach there is: Range 2
    [DataRow(4.3, 5, false)]
    [DataRow(1.25, 0, true)]   // below Range 1: Range 1
    [DataRow(1.3, 0, false)]
    public void InReach_MetersAndReach_RangeValueWithTolerance(double meters, int reach, bool inReach) =>
        Assert.AreEqual(inReach, MeleeReach.InReach(meters, reach));

    [TestMethod]
    [DataRow(1, 1.25)]
    [DataRow(2, 4.25)]
    public void Meters_Reach_RangeValuesMetersPlusTolerance(int reach, double expected) =>
        Assert.AreEqual(expected, MeleeReach.Meters(reach), 1e-9);

    [TestMethod]
    public async Task GetFactsAsync_ThreeMeterSquares_NeighboursNoLongerAlwaysInReach()
    {
        var w = await SetupAsync();
        // A neighbour beside (2 m edge to edge), one diagonal (3.24 m), one two squares away (5 m)
        await SceneOnGridAsync(w.TableId, [], 3, (w.Archer, 1.5, 1.5), (w.Target, 2.5, 2.5), (w.Other, 2.5, 1.5));

        var facts = await Queries.GetFactsAsync(w.TableId, w.Archer, [w.Target, w.Other]);

        Assert.AreEqual(2.0, facts[w.Other].Meters, 1e-9);
        Assert.IsFalse(facts[w.Other].InReach(1), "Squares that touch aren't in reach for that alone: 2 m is past Range 1");
        Assert.IsTrue(facts[w.Other].InReach(2));
        Assert.AreEqual(3 * Math.Sqrt(2) - 1, facts[w.Target].Meters, 1e-9);
        Assert.IsFalse(facts[w.Target].InReach(1), "A diagonal neighbour on 3 m squares");
        Assert.IsTrue(facts[w.Target].InReach(2), "...is within a spear's Range 2");
    }

    [TestMethod]
    public void InReach_UnknownOrUnseen_False()
    {
        Assert.IsFalse(MapTargetFacts.Unknown.InReach(2));
        Assert.IsFalse(MapTargetFacts.Unseen(attackerMoving: false).InReach(2));
    }

    // ----- Who may ask -----

    private const int Gm = 42, Alice = 101, Bob = 102;

    /// <summary>A table (GM 42) with Alice's PC, a visible NPC and a hidden NPC on the map, in a row.</summary>
    private async Task<(Guid TableId, int AlicePc, int VisibleNpc, int HiddenNpc)> PlayerSetupAsync()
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
        var alice = await NewAsync(Alice, "Alia");
        var visible = await NewAsync(Gm, "Innkeeper", npc: true);
        var hidden = await NewAsync(Gm, "Lurker", npc: true, visible: false);
        var table = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        foreach (var (id, playerId) in new[] { (alice, Alice), (visible, Gm), (hidden, Gm) })
            await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = id, PlayerId = playerId, JoinedAt = DateTime.UtcNow });
        await SceneAsync(table.Id, [], (alice, 1.5, 1.5), (visible, 3.5, 1.5), (hidden, 5.5, 1.5));
        return (table.Id, alice, visible, hidden);
    }

    [TestMethod]
    public async Task GetFactsAsync_PlayerAtTheTable_HiddenNpcIsUnknown()
    {
        var (tableId, alice, visible, hidden) = await PlayerSetupAsync();
        SignIn(Alice, GameMechanics.Player.Roles.Player);

        var facts = await Queries.GetFactsAsync(tableId, alice, [visible, hidden]);
        var fromHidden = await Queries.GetFactsAsync(tableId, hidden, alice);

        Assert.IsTrue(facts[visible].Known);
        Assert.IsFalse(facts[hidden].Known, "A player isn't told where a hidden NPC is");
        Assert.IsFalse(fromHidden.Known, "...nor from it");
    }

    [TestMethod]
    public async Task GetFactsAsync_GameMaster_SeesTheHiddenNpc()
    {
        var (tableId, alice, _, hidden) = await PlayerSetupAsync();
        SignIn(Gm, GameMechanics.Player.Roles.GameMaster);

        Assert.IsTrue((await Queries.GetFactsAsync(tableId, alice, hidden)).Known);
    }

    [TestMethod]
    public async Task GetFactsAsync_NotAtTheTable_Refused()
    {
        var (tableId, alice, visible, _) = await PlayerSetupAsync();
        SignIn(Bob, GameMechanics.Player.Roles.Player);

        await Assert.ThrowsAsync<Csla.Security.SecurityException>(() => Queries.GetFactsAsync(tableId, alice, visible));
    }

    // ----- AttackOptions.WithMap -----

    private static MapTargetFacts Facts(double meters, bool sight = true, CoverType cover = CoverType.None) => new()
    {
        Known = true,
        Meters = meters,
        RangeValue = MapRange.RangeValue(meters),
        HasLineOfSight = sight,
        SuggestedCover = sight ? cover : CoverType.Full
    };

    /// <summary>Attack options with a straight bow (range values 4/5/6/7, COMBAT_SYSTEM.md) and a sword.</summary>
    private AttackOptions BowAndSword()
    {
        InitServices();
        var character = Services!.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        var bow = new ItemTemplate
        {
            Id = 9101, Name = "Straight bow", ItemType = ItemType.Weapon, WeaponType = WeaponType.Bow,
            EquipmentSlot = EquipmentSlot.MainHand, Range = 7, DamageClass = 1, DamageType = "Piercing",
            CustomProperties = "{\"isRangedWeapon\":true,\"rangedSkill\":\"Bows\",\"shortRange\":4,\"mediumRange\":5,\"longRange\":6,\"extremeRange\":7,\"capacity\":1}"
        };
        var sword = new ItemTemplate
        {
            Id = 9102, Name = "Short sword", ItemType = ItemType.Weapon, WeaponType = WeaponType.Sword,
            EquipmentSlot = EquipmentSlot.OffHand, RelatedSkill = "Swords", DamageClass = 1, DamageType = "Cutting"
        };
        var items = new List<CharacterItem>
        {
            new() { Id = Guid.NewGuid(), ItemTemplateId = bow.Id, Template = bow, IsEquipped = true, EquippedSlot = EquipmentSlot.MainHand, CustomProperties = "{\"loadedAmmo\":1}" },
            new() { Id = Guid.NewGuid(), ItemTemplateId = sword.Id, Template = sword, IsEquipped = true, EquippedSlot = EquipmentSlot.OffHand }
        };
        return AttackOptions.ForCharacter(character, items, [bow, sword]);
    }

    [TestMethod]
    [DataRow(15.5, RangeCategory.Short)]
    [DataRow(17.0, RangeCategory.Medium)]
    [DataRow(30.0, RangeCategory.Long)]
    [DataRow(49.0, RangeCategory.Extreme)]
    public void WithMap_RangedAttack_FillsTheRangeCategoryFromTheWeapon(double meters, RangeCategory expected)
    {
        var options = BowAndSword();

        var attack = options.WithMap(options.Build(TargetingActionType.RangedAttack), Facts(meters), "Target");

        Assert.AreEqual(expected, attack.Range);
        Assert.AreEqual(expected, attack.MapRangeCategory);
        Assert.IsNull(attack.MapRefusal);
        Assert.IsFalse(attack.IsRefusedByMap);
        Assert.AreEqual(meters, attack.Map!.Meters);
    }

    [TestMethod]
    public void WithMap_MapDoesNotKnow_AttackUnchanged()
    {
        var options = BowAndSword();
        var ranged = options.Build(TargetingActionType.RangedAttack);
        var melee = options.BuildMelee();

        Assert.AreSame(ranged, options.WithMap(ranged, MapTargetFacts.Unknown, "Target"));
        Assert.AreSame(melee, options.WithMap(melee, null, "Target"));
        Assert.AreEqual(RangeCategory.Medium, ranged.Range, "Without a map: medium, as before");
        Assert.IsNull(ranged.Map);
    }

    [TestMethod]
    public void WithMap_RangeChosenByTheAttacker_KeptButFactsCarried()
    {
        var options = BowAndSword();
        var chosen = options.BuildRanged(options.RangedWeapons[0], new AttackChoices { Range = RangeCategory.Long });

        var attack = options.WithMap(chosen, Facts(15.5), "Target", fillRange: false);

        Assert.AreEqual(RangeCategory.Long, attack.Range);
        Assert.AreEqual(RangeCategory.Short, attack.MapRangeCategory);
    }

    [TestMethod]
    public void WithMap_AttackerChangesRangeOnThePanel_TheMapsFactsStay()
    {
        var options = BowAndSword();
        var attack = options.WithMap(options.Build(TargetingActionType.RangedAttack), Facts(15.5), "Target");

        // TargetingAttackerPanel rebuilds the attack from the initial data with its choices
        var edited = attack.With(new AttackChoices { Range = RangeCategory.Medium, APBoost = 1 });

        Assert.AreEqual(RangeCategory.Medium, edited.Range);
        Assert.AreEqual(RangeCategory.Short, edited.MapRangeCategory);
        Assert.AreSame(attack.Map, edited.Map);
    }

    [TestMethod]
    public void WithMap_BeyondExtreme_RefusedWithTheReason()
    {
        var options = BowAndSword();

        var attack = options.WithMap(options.Build(TargetingActionType.RangedAttack), Facts(57.5), "Target");

        Assert.AreEqual(RangeCategory.OutOfRange, attack.MapRangeCategory);
        Assert.AreEqual(RangeCategory.Extreme, attack.Range, "If the GM allows it, it's shot at Extreme range");
        Assert.IsTrue(attack.IsRefusedByMap);
        StringAssert.Contains(attack.MapRefusal, "out of range");
        StringAssert.Contains(attack.MapRefusal, "Straight bow's Extreme range (7)");
    }

    [TestMethod]
    public void WithMap_NoLineOfSight_RefusesRangedAndMelee()
    {
        var options = BowAndSword();

        var ranged = options.WithMap(options.Build(TargetingActionType.RangedAttack), Facts(10, sight: false), "Target");
        var melee = options.WithMap(options.BuildMelee(), Facts(0.5, sight: false), "Target");

        StringAssert.Contains(ranged.MapRefusal, "no line of sight");
        StringAssert.Contains(melee.MapRefusal, "no line of sight");
    }

    [TestMethod]
    [DataRow(1.12, false)]
    [DataRow(2.0, true)]
    public void WithMap_Melee_RefusedOutOfReach(double meters, bool refused)
    {
        var options = BowAndSword();

        var attack = options.WithMap(options.BuildMelee(), Facts(meters), "Target");

        Assert.AreEqual(refused, attack.IsRefusedByMap);
        Assert.IsNull(attack.Range, "Melee has no range category");
        if (refused)
            StringAssert.Contains(attack.MapRefusal, "out of reach");
    }

    [TestMethod]
    public void AllowedByGm_RefusedAttack_GoesAheadAndStaysAllowedThroughPanelEdits()
    {
        var options = BowAndSword();
        var refused = options.WithMap(options.Build(TargetingActionType.RangedAttack), Facts(57.5), "Target");

        var allowed = refused.AllowedByGm();
        var edited = allowed.With(new AttackChoices { Range = RangeCategory.Long });

        Assert.IsFalse(allowed.IsRefusedByMap);
        Assert.IsTrue(allowed.MapOverride);
        Assert.AreEqual(refused.MapRefusal, allowed.MapRefusal, "The reason is still shown");
        Assert.AreEqual(RangeCategory.Extreme, allowed.Range);
        Assert.IsTrue(edited.MapOverride);
        Assert.AreEqual(RangeCategory.Long, edited.Range);
    }

    // ----- Stage 17: reach -----

    /// <summary>Attack options with a short sword (Reach 1) in the main hand and a spear (Reach 2) in the other.</summary>
    private AttackOptions SwordAndSpear()
    {
        InitServices();
        var character = Services!.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        var sword = new ItemTemplate
        {
            Id = 9111, Name = "Short sword", ItemType = ItemType.Weapon, WeaponType = WeaponType.Sword,
            EquipmentSlot = EquipmentSlot.MainHand, RelatedSkill = "Swords", DamageClass = 1, DamageType = "Cutting"
        };
        var spear = new ItemTemplate
        {
            Id = 9112, Name = "Spear", ItemType = ItemType.Weapon, WeaponType = WeaponType.Polearm, Reach = 2,
            EquipmentSlot = EquipmentSlot.OffHand, RelatedSkill = "Polearms", DamageClass = 1, DamageType = "Piercing"
        };
        var items = new List<CharacterItem>
        {
            new() { Id = Guid.NewGuid(), ItemTemplateId = sword.Id, Template = sword, IsEquipped = true, EquippedSlot = EquipmentSlot.MainHand },
            new() { Id = Guid.NewGuid(), ItemTemplateId = spear.Id, Template = spear, IsEquipped = true, EquippedSlot = EquipmentSlot.OffHand }
        };
        return AttackOptions.ForCharacter(character, items, [sword, spear]);
    }

    [TestMethod]
    public void ForCharacter_MeleeWeapons_CarryTheirTemplatesReach()
    {
        var options = SwordAndSpear();

        Assert.AreEqual(1, options.FindMeleeWeapon("Short sword")!.Reach);
        Assert.AreEqual(2, options.FindMeleeWeapon("Spear")!.Reach);
        Assert.AreEqual(2, options.LongestMeleeReach);
        Assert.AreEqual(2, options.BuildMelee(options.FindMeleeWeapon("Spear")).Reach, "The attack carries its weapon's reach");
        Assert.AreEqual(1, options.BuildMedical().Reach, "A medical action reaches Range 1");
    }

    [TestMethod]
    [DataRow("Short sword", 1.25, false)]
    [DataRow("Short sword", 1.3, true)]
    [DataRow("Spear", 1.3, false)]
    [DataRow("Spear", 4.25, false)]
    [DataRow("Spear", 4.3, true)]
    public void WithMap_MeleeWeapon_RefusedBeyondItsReach(string weapon, double meters, bool refused)
    {
        var options = SwordAndSpear();

        var attack = options.WithMap(options.BuildMelee(options.FindMeleeWeapon(weapon)), Facts(meters), "Target");

        Assert.AreEqual(refused, attack.IsRefusedByMap);
        if (refused)
            StringAssert.Contains(attack.MapRefusal, $"the {weapon} reaches Range {(weapon == "Spear" ? 2 : 1)}");
    }

    [TestMethod]
    public void With_PanelSwitchesToAWeaponThatDoesNotReach_RefusedAgainAndBackAgain()
    {
        var options = SwordAndSpear();
        var spear = options.FindMeleeWeapon("Spear")!;
        var sword = options.FindMeleeWeapon("Short sword")!;
        var attack = options.WithMap(options.BuildMelee(spear), Facts(3), "Brute");
        Assert.IsFalse(attack.IsRefusedByMap);

        // TargetingAttackerPanel rebuilds the attack with the weapon chosen there
        var withSword = attack.With(new AttackChoices(), sword);
        var backToSpear = withSword.With(new AttackChoices(), spear);

        Assert.IsTrue(withSword.IsRefusedByMap);
        Assert.AreEqual("Brute is out of reach: 3 m away; the Short sword reaches Range 1 (1 m).", withSword.MapRefusal);
        Assert.AreEqual(1, withSword.Reach);
        Assert.IsFalse(backToSpear.IsRefusedByMap);
        Assert.AreEqual(2, backToSpear.Reach);
    }

    [TestMethod]
    public void With_GmAllowedAttackSwitchedToAShorterWeapon_StaysAllowed()
    {
        var options = SwordAndSpear();
        var allowed = options.WithMap(options.BuildMelee(options.FindMeleeWeapon("Short sword")), Facts(3), "Brute").AllowedByGm();

        var edited = allowed.With(new AttackChoices(), options.FindMeleeWeapon("Short sword"));

        Assert.IsFalse(edited.IsRefusedByMap);
        Assert.IsTrue(edited.MapOverride);
    }

    [TestMethod]
    public void With_NoLineOfSight_SwitchingWeaponsKeepsThatRefusal()
    {
        var options = SwordAndSpear();
        var attack = options.WithMap(options.BuildMelee(options.FindMeleeWeapon("Short sword")), Facts(0.5, sight: false), "Brute");

        var edited = attack.With(new AttackChoices(), options.FindMeleeWeapon("Spear"));

        StringAssert.Contains(edited.MapRefusal, "no line of sight");
    }

    [TestMethod]
    [DataRow(1.0, "Short sword")]
    [DataRow(3.0, "Spear")]
    [DataRow(6.0, "Short sword")]   // nothing reaches: the default, which the map then refuses
    public void MeleeWeaponFor_Facts_TheDefaultWhenItReachesElseOneThatDoes(double meters, string expected)
    {
        var options = SwordAndSpear();

        Assert.AreEqual(expected, options.MeleeWeaponFor(Facts(meters)).Name);
    }

    [TestMethod]
    public void MeleeWeaponFor_NoMap_TheChosenOne()
    {
        var options = SwordAndSpear();
        var spear = options.FindMeleeWeapon("Spear")!;

        Assert.AreSame(options.DefaultMeleeWeapon, options.MeleeWeaponFor(null));
        Assert.AreSame(spear, options.MeleeWeaponFor(MapTargetFacts.Unknown, spear));
        Assert.AreSame(spear, options.MeleeWeaponFor(Facts(1), spear), "The chosen weapon when it reaches");
    }

    [TestMethod]
    [DataRow(true, WeaponType.Unarmed, 2, 1)]   // unarmed reaches 1 whatever is stored
    [DataRow(false, WeaponType.Unarmed, 2, 1)]
    [DataRow(true, WeaponType.None, 2, 1)]      // a virtual attack (Punch, Kick)
    [DataRow(false, WeaponType.Polearm, 2, 2)]
    [DataRow(false, WeaponType.Sword, 1, 1)]
    [DataRow(false, WeaponType.Polearm, 7, 2)]  // no farther than Range 2
    [DataRow(false, WeaponType.Sword, 0, 1)]
    public void Of_Template_ItsReachUnarmedOne(bool isVirtual, WeaponType type, int stored, int expected) =>
        Assert.AreEqual(expected, MeleeReach.Of(new ItemTemplate { IsVirtual = isVirtual, WeaponType = type, Reach = stored }));

    [TestMethod]
    public void Longest_EquippedItems_TheLongestMeleeReachUnarmedOne()
    {
        var sword = new ItemTemplate { Name = "Sword", ItemType = ItemType.Weapon, WeaponType = WeaponType.Sword, RelatedSkill = "Swords" };
        var pike = new ItemTemplate { Name = "Pike", ItemType = ItemType.Weapon, WeaponType = WeaponType.Polearm, Reach = 2, RelatedSkill = "Polearms" };
        CharacterItem Held(ItemTemplate t, EquipmentSlot slot) => new() { Id = Guid.NewGuid(), Template = t, IsEquipped = true, EquippedSlot = slot };

        Assert.AreEqual(1, MeleeReach.Longest(Array.Empty<CharacterItem>()), "Unarmed");
        Assert.AreEqual(1, MeleeReach.Longest([Held(sword, EquipmentSlot.MainHand)]));
        Assert.AreEqual(2, MeleeReach.Longest([Held(sword, EquipmentSlot.MainHand), Held(pike, EquipmentSlot.OffHand)]));
        Assert.AreEqual(1, MeleeReach.Longest([Held(pike, EquipmentSlot.Back)]), "A pike slung on the back isn't in hand");
    }

    // ----- Stage 17: medical reach (Rocky 2026-12-08) -----

    [TestMethod]
    [DataRow(0.0, false)]
    [DataRow(1.25, false)]
    [DataRow(1.3, true)]
    [DataRow(40.0, true)]
    public void WithMap_MedicalAction_RefusedBeyondRangeOne(double meters, bool refused)
    {
        var options = SwordAndSpear();

        var medical = options.WithMap(options.BuildMedical(), Facts(meters), "Alia");

        Assert.AreEqual(refused, medical.IsRefusedByMap);
        Assert.AreEqual(meters, medical.Map!.Meters, "The facts are carried");
        if (refused)
            Assert.AreEqual($"Alia is out of reach: {meters.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} m away; " +
                            "a medical action needs the patient within Range 1 (1 m).", medical.MapRefusal);
    }

    [TestMethod]
    public void WithMap_MedicalAction_NoLineOfSightOrUnseen_Refused()
    {
        var options = SwordAndSpear();

        var walled = options.WithMap(options.BuildMedical(), Facts(0.5, sight: false), "Alia");
        var unseen = options.WithMap(options.BuildMedical(), MapTargetFacts.Unseen(false), "Alia");

        StringAssert.Contains(walled.MapRefusal, "no line of sight");
        StringAssert.StartsWith(unseen.MapRefusal, "You can't see Alia");
    }

    [TestMethod]
    public void WithMap_MedicalActionWithoutAMap_Unchanged()
    {
        var options = SwordAndSpear();
        var medical = options.BuildMedical();

        Assert.AreSame(medical, options.WithMap(medical, MapTargetFacts.Unknown, "Alia"));
        Assert.IsNull(MapTargeting.MedicalRefusal(MapTargetFacts.Unknown, "Alia"));
    }

    [TestMethod]
    public void AllowedByGm_MedicalActionOutOfReach_GoesAhead()
    {
        var options = SwordAndSpear();
        var refused = options.WithMap(options.BuildMedical(), Facts(6), "Alia");

        var allowed = refused.AllowedByGm();

        Assert.IsTrue(refused.IsRefusedByMap);
        Assert.IsFalse(allowed.IsRefusedByMap);
        Assert.AreEqual(TargetingActionType.Medical, allowed.ActionType);
        Assert.AreEqual(CoverType.None, MapTargeting.DefenderCover(allowed), "No cover against a medical action");
        Assert.AreEqual(0, MapTargeting.DefenderLightTV(allowed));
    }

    [TestMethod]
    [DataRow(1.0)]
    [DataRow(6.0)]
    public void WithMapAndAllowedByGm_MedicalAction_KeepSvBonusAndTreatmentRounds(double meters)
    {
        var options = SwordAndSpear();
        var built = options.BuildMedical();
        var medical = new TargetingAttackerData
        {
            ActionType = TargetingActionType.Medical,
            SkillId = "first-aid",
            SkillName = "First Aid",
            SkillAS = 12,
            MedicalSvBonus = 2,
            TreatmentRounds = 5,
            AttackerCharacterId = built.AttackerCharacterId
        };

        var mapped = options.WithMap(medical, Facts(meters), "Alia");
        var allowed = mapped.AllowedByGm();

        foreach (var data in new[] { mapped, allowed })
        {
            Assert.AreEqual(2, data.MedicalSvBonus);
            Assert.AreEqual(5, data.TreatmentRounds);
        }
    }

    /// <summary>Attack options with one bow whose ranged settings are <paramref name="customProperties"/>.</summary>
    private AttackOptions BowWith(string customProperties)
    {
        InitServices();
        var character = Services!.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        var bow = new ItemTemplate
        {
            Id = 9103, Name = "Odd bow", ItemType = ItemType.Weapon, WeaponType = WeaponType.Bow,
            EquipmentSlot = EquipmentSlot.MainHand, DamageClass = 1, DamageType = "Piercing", CustomProperties = customProperties
        };
        var item = new CharacterItem { Id = Guid.NewGuid(), ItemTemplateId = bow.Id, Template = bow, IsEquipped = true, EquippedSlot = EquipmentSlot.MainHand, CustomProperties = "{\"loadedAmmo\":1}" };
        return AttackOptions.ForCharacter(character, [item], [bow]);
    }

    [TestMethod]
    [DataRow("{\"isRangedWeapon\":true,\"ammoType\":\"Arrow\"}")]
    [DataRow("{\"isRangedWeapon\":true,\"rangeShort\":10,\"rangeMedium\":25,\"rangeLong\":50,\"rangeExtreme\":100}")]
    public void WithMap_WeaponRangesNotSet_NoCategoryAndNeverOutOfRange(string settings)
    {
        var options = BowWith(settings);
        Assert.IsFalse(options.RangedWeapons[0].HasRanges);

        var far = options.WithMap(options.Build(TargetingActionType.RangedAttack), Facts(500), "Target");
        var hidden = options.WithMap(options.Build(TargetingActionType.RangedAttack), Facts(10, sight: false), "Target");

        Assert.IsNull(far.MapRangeCategory);
        Assert.AreEqual(RangeCategory.Medium, far.Range, "Left as without a map");
        Assert.IsFalse(far.IsRefusedByMap);
        Assert.IsTrue(far.Map!.Known, "The facts still show");
        StringAssert.Contains(hidden.MapRefusal, "no line of sight", "Line of sight still counts");
    }

    [TestMethod]
    public void WithMap_OnlyShortRangeSet_TheRestFollowTheRules()
    {
        // COMBAT_SYSTEM.md "Weapon Range Categories": Medium = Short + 1, Long + 2, Extreme + 3
        var options = BowWith("{\"isRangedWeapon\":true,\"shortRange\":4}");
        var bow = options.RangedWeapons[0];

        Assert.AreEqual((4, 5, 6, 7), (bow.ShortRange, bow.MediumRange, bow.LongRange, bow.ExtremeRange));
        Assert.AreEqual(RangeCategory.Long, options.WithMap(options.Build(TargetingActionType.RangedAttack), Facts(36), "Target").Range);
        Assert.IsTrue(options.WithMap(options.Build(TargetingActionType.RangedAttack), Facts(50), "Target").IsRefusedByMap);
    }

    [TestMethod]
    [DataRow(0, 0, 0, 0, 0, 0, 0, 0)]
    [DataRow(4, 5, 6, 7, 4, 5, 6, 7)]
    [DataRow(4, 0, 0, 0, 4, 5, 6, 7)]
    [DataRow(4, 6, 0, 9, 4, 6, 7, 9)]
    [DataRow(0, 5, 6, 7, 0, 0, 0, 0)]
    public void NormalizedRanges_Settings_RangeValuesWithTheRulesDefaults(int s, int m, int l, int e, int es, int em, int el, int ee) =>
        Assert.AreEqual((es, em, el, ee), new RangedWeaponProperties { ShortRange = s, MediumRange = m, LongRange = l, ExtremeRange = e }.NormalizedRanges());

    [TestMethod]
    [DataRow(0, null)]
    [DataRow(7, null)]
    [DataRow(12, null)]
    [DataRow(13, "That's 169 m: these are range values, not meters (meters = value²).")]
    [DataRow(60, "That's 3600 m: these are range values, not meters (meters = value²).")]
    public void RangeUnitsWarning_RangeValue_WarnsPastTwelve(int rangeValue, string? expected) =>
        Assert.AreEqual(expected, RangedWeaponProperties.RangeUnitsWarning(rangeValue));

    // ----- NPC agents -----

    /// <summary>The world's table in combat, with the archer as an NPC that can pay for an attack; signed in as its agent.</summary>
    private async Task<(World World, NpcAgentActions Actions, NpcProposalQueue Queue)> AgentSetupAsync()
    {
        var w = await SetupAsync();
        var table = await TableDal.GetTableAsync(w.TableId);
        table.IsInCombat = true;
        table.CurrentRound = 1;
        await TableDal.SaveTableAsync(table);
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var npc = await characterDal.GetCharacterAsync(w.Archer);
        npc.IsNpc = true;
        // Max AP comes from total skill levels
        npc.Skills[0].Level += 200;
        npc.ActionPointMax = 10;
        npc.ActionPointAvailable = 6;
        npc.FatValue = 10;
        await characterDal.SaveCharacterAsync(npc);
        var actions = Services!.GetRequiredService<NpcAgentActions>();
        actions.PollInterval = TimeSpan.FromMilliseconds(10);
        SignInAsAgent(w.TableId);
        return (w, actions, Services!.GetRequiredService<NpcProposalQueue>());
    }

    [TestMethod]
    public async Task AgentAttack_MeleeOutOfReachOnTheMap_Refused()
    {
        var (w, actions, queue) = await AgentSetupAsync();
        await SceneAsync(w.TableId, [], (w.Archer, 1.5, 1.5), (w.Target, 5.5, 1.5));

        var ex = await Assert.ThrowsAsync<AgentActionException>(() => actions.AttackAsync(w.TableId, w.Archer, w.Target, null, null));

        StringAssert.Contains(ex.Message, "out of reach");
        StringAssert.Contains(ex.Message, "GM can allow it");
        Assert.AreEqual(0, queue.GetPending(w.TableId).Count, "Nothing goes to the GM");
    }

    [TestMethod]
    public async Task AgentAttack_NoLineOfSightOnTheMap_Refused()
    {
        var (w, actions, _) = await AgentSetupAsync();
        await SceneAsync(w.TableId, [Wall(2, 0, 2, 4)], (w.Archer, 1.5, 1.5), (w.Target, 2.5, 1.5));

        var ex = await Assert.ThrowsAsync<AgentActionException>(() => actions.AttackAsync(w.TableId, w.Archer, w.Target, null, null));

        StringAssert.Contains(ex.Message, "no line of sight");
    }

    [TestMethod]
    public async Task AgentAttack_DiagonalNeighbour_ProposedWithTheMapsFacts()
    {
        var (w, actions, queue) = await AgentSetupAsync();
        await SceneAsync(w.TableId, [], (w.Archer, 1.5, 1.5), (w.Target, 2.5, 2.5));

        var attack = actions.AttackAsync(w.TableId, w.Archer, w.Target, null, new AttackChoices { UsePhysicality = false });
        NpcProposal? proposal = null;
        for (int i = 0; i < 200 && proposal == null; i++)
        {
            if (attack.IsFaulted)
                await attack;
            proposal = queue.GetPending(w.TableId).FirstOrDefault();
            if (proposal == null)
                await Task.Delay(10);
        }

        Assert.IsNotNull(proposal, "The attack reached the GM");
        StringAssert.Contains(proposal.Summary, "on the map 1.1 m (Range 2)");
        Assert.IsTrue(queue.Reject(proposal.Id));
        Assert.AreEqual("Rejected", (await attack).Outcome);
    }

    [TestMethod]
    public async Task AgentAttack_MeleeAfterMovingThisRound_NotMoving()
    {
        var (w, actions, queue) = await AgentSetupAsync();
        var sceneId = await SceneAsync(w.TableId, [], (w.Archer, 1.5, 1.5), (w.Target, 2.5, 1.5));
        var sceneDal = Services!.GetRequiredService<ISceneDal>();
        var archerToken = (await sceneDal.GetTokensAsync(sceneId)).Single(t => t.CharacterId == w.Archer);
        await sceneDal.SetRoundMovementAsync(archerToken.Id, 3, TokenRoundSprint.None); // closed in this round

        var attack = actions.AttackAsync(w.TableId, w.Archer, w.Target, null, new AttackChoices { UsePhysicality = false });
        NpcProposal? proposal = null;
        for (int i = 0; i < 200 && proposal == null; i++)
        {
            if (attack.IsFaulted)
                await attack;
            proposal = queue.GetPending(w.TableId).FirstOrDefault();
            if (proposal == null)
                await Task.Delay(10);
        }

        Assert.IsNotNull(proposal);
        Assert.IsFalse(proposal.Summary.Contains("moving"), "closing in and striking is ordinary melee: " + proposal.Summary);
        queue.Reject(proposal.Id);
        await attack;
    }

    [TestMethod]
    public async Task AgentAttack_NoMap_AsBefore()
    {
        var (w, actions, queue) = await AgentSetupAsync();

        var attack = actions.AttackAsync(w.TableId, w.Archer, w.Target, null, new AttackChoices { UsePhysicality = false });
        NpcProposal? proposal = null;
        for (int i = 0; i < 200 && proposal == null; i++)
        {
            if (attack.IsFaulted)
                await attack;
            proposal = queue.GetPending(w.TableId).FirstOrDefault();
            if (proposal == null)
                await Task.Delay(10);
        }

        Assert.IsNotNull(proposal);
        Assert.IsFalse(proposal.Summary.Contains("on the map"));
        queue.Reject(proposal.Id);
        await attack;
    }

    // ----- The defender's cover -----

    [TestMethod]
    [DataRow(TargetingActionType.RangedAttack, CoverType.Half, CoverType.Half)]
    [DataRow(TargetingActionType.RangedAttack, CoverType.ThreeQuarters, CoverType.ThreeQuarters)]
    [DataRow(TargetingActionType.RangedAttack, CoverType.Full, CoverType.ThreeQuarters)]
    [DataRow(TargetingActionType.MeleeAttack, CoverType.Half, CoverType.None)]
    public void DefenderCover_MapSuggestion_RangedOnly(TargetingActionType type, CoverType suggested, CoverType expected)
    {
        var attack = new TargetingAttackerData { ActionType = type }
            .WithMap(Facts(10, sight: suggested != CoverType.Full, cover: suggested), null, null);

        Assert.AreEqual(expected, MapTargeting.DefenderCover(attack));
    }

    [TestMethod]
    public void DefenderCover_NoMap_None() =>
        Assert.AreEqual(CoverType.None, MapTargeting.DefenderCover(new TargetingAttackerData { ActionType = TargetingActionType.RangedAttack }));

    // ----- Area templates -----

    private sealed record Spot(string Name, double X, double Y, double Size = 1.0);

    private static string[] Inside(MapTemplate template, params Spot[] spots) =>
        template.TokensIn(spots, s => (s.X, s.Y, s.Size), Mps).Select(s => s.Name).ToArray();

    [TestMethod]
    public void TokensIn_GrenadeCircle_ListsFootprintsThatOverlap()
    {
        // A 3 m circle around (10, 10) squares: 2 squares out (3 m) overlaps, 3.5 squares (5.25 m) doesn't
        var grenade = new MapTemplate(MapTemplateKind.Circle, 10, 10, 10, 10, 3);

        CollectionAssert.AreEqual(new[] { "Centre", "Edge" }, Inside(grenade,
            new Spot("Centre", 10, 10), new Spot("Edge", 12, 10), new Spot("Away", 13.5, 10)));
    }

    [TestMethod]
    public void TokensIn_Cone_OnlyTheWayItPoints()
    {
        // A 60° cone 9 m long from (1, 5) towards +X
        var cone = new MapTemplate(MapTemplateKind.Cone, 1, 5, 2, 5, 9);

        CollectionAssert.AreEqual(new[] { "Ahead" }, Inside(cone,
            new Spot("Ahead", 5, 5), new Spot("Behind", -3, 5), new Spot("Aside", 3, 10)));
    }

    [TestMethod]
    public void TokensIn_Line_ItsWidthOnly()
    {
        // A 12 m line, 1 m wide, from (1, 5) towards +X
        var line = new MapTemplate(MapTemplateKind.Line, 1, 5, 9, 5, 12, WidthMeters: 1);

        CollectionAssert.AreEqual(new[] { "OnIt", "Brushing" }, Inside(line,
            new Spot("OnIt", 5, 5), new Spot("Brushing", 6, 5.6), new Spot("Beside", 6, 6.5), new Spot("Past", 10, 5)));
    }

    [TestMethod]
    public async Task TokensIn_SceneView_TheViewersTokens()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, [], (w.Archer, 5.5, 5.5), (w.Target, 6.5, 5.5), (w.Other, 20.5, 5.5));
        var view = await Services!.GetRequiredService<IDataPortal<SceneView>>().FetchAsync(w.TableId);

        var inside = new MapTemplate(MapTemplateKind.Circle, 6, 5.5, 6, 5.5, 3).TokensIn(view);

        CollectionAssert.AreEquivalent(new int?[] { w.Archer, w.Target }, inside.Select(t => t.CharacterId).ToArray());
    }
}
