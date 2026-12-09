using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;
using Csla;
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
/// Stage 19 (Rocky 2026-12-08, design/BATTLE_MAP.md "Map facts at resolution"): when a targeted exchange resolves, the
/// battle map's facts are taken again from where the tokens are now. An attacker who moved since is moving (-2 AV), a
/// defender who moved is moving (+2 TV), the range category and the cover follow the map; a value a side changed by
/// hand stays theirs; out of reach, beyond Extreme or out of sight calls the exchange off and refunds it (unless the GM
/// allowed it); the result says what changed.
/// </summary>
/// <remarks>1.5 m squares, Medium (1 m) tokens: Ligo at (1.5, 1.5), the Brigand 4 squares east (5 m between the edges,
/// Range 3: a Bow's Short range, 4/5/6/7, TV 6).</remarks>
[TestClass]
public class MapResolutionTests : TestBase
{
    private const int PlayerId = 7;
    private const double Mps = 1.5;
    private static readonly Guid TableId = Guid.NewGuid();
    private DeterministicDiceRoller _dice = new();
    private int _sceneId;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private IDataPortal<CharacterEdit> Characters => Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
    private ExchangePayments Payments => Services!.GetRequiredService<ExchangePayments>();
    private ITargetingInteractionManager Targeting => Services!.GetRequiredService<ITargetingInteractionManager>();
    private IPrincipal Caller => Services!.GetRequiredService<ApplicationContext>().User;
    private ISceneDal Scenes => Services!.GetRequiredService<ISceneDal>();
    private MapQueries Queries => Services!.GetRequiredService<MapQueries>();

    // Every attack below misses (4dF+ -10), so nothing but the AV and TV is rolled
    private void Init(params int[] attackRolls)
    {
        _dice = new DeterministicDiceRoller().Queue4dFPlusResults(attackRolls.Length > 0 ? attackRolls : [-10]);
        InitServices(seedData: false);
        Payments.RetryInterval = TimeSpan.FromMilliseconds(50);
    }

    /// <summary>A stored character with 6 AP and 10 FAT (an NPC, or player 7's character; an NPC the GM hid with
    /// <paramref name="hidden"/>).</summary>
    private async Task<int> CharacterAsync(string name, bool isNpc, bool hidden = false)
    {
        var character = Characters.Create(isNpc ? 42 : PlayerId);
        character.Name = name;
        character.IsNpc = isNpc;
        character = await character.SaveAsync();
        var dal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await dal.GetCharacterAsync(character.Id);
        dto.ActionPointMax = 10;
        dto.ActionPointAvailable = 6;
        dto.FatValue = 10;
        if (hidden)
            dto.VisibleToPlayers = false;
        await dal.SaveCharacterAsync(dto);
        return character.Id;
    }

    private async Task<(int AP, int FAT)> PoolsAsync(int id)
    {
        var stored = await Characters.FetchAsync(id);
        return (stored.ActionPoints.Available, stored.Fatigue.Value);
    }

    /// <summary>Ligo (a player character), the Brigand and Bram (NPCs) at an active table in combat, with a scene up.</summary>
    private async Task<(int Ligo, int Brigand, int Bram)> TableAsync(double brigandX = 5.5, double bramX = 3.5, double bramY = 8.5,
        int widthSquares = 60, bool brigandHidden = false, params MapWallDto[] walls)
    {
        var ligo = await CharacterAsync("Ligo", isNpc: false);
        var brigand = await CharacterAsync("Brigand", isNpc: true, hidden: brigandHidden);
        var bram = await CharacterAsync("Bram", isNpc: true);
        var tables = Services!.GetRequiredService<ITableDal>();
        await tables.SaveTableAsync(new GameTable
        {
            Id = TableId, Name = "Resolution", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, CurrentRound = 1, IsInCombat = true, StartTimeSeconds = 0
        });
        foreach (var id in new[] { ligo, brigand, bram })
            await tables.AddCharacterToTableAsync(new TableCharacter { TableId = TableId, CharacterId = id, PlayerId = 42, JoinedAt = DateTime.UtcNow });
        var scene = await Scenes.AddSceneAsync(new SceneDto
        {
            TableId = TableId,
            Name = "Yard",
            Document = new MapDocumentDto
            {
                Grid = new MapGridDto { WidthSquares = widthSquares, HeightSquares = 20, MetersPerSquare = Mps },
                Walls = walls.ToList()
            }
        });
        _sceneId = scene.Id;
        await Scenes.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = ligo, Name = "Ligo", X = 1.5, Y = 1.5 });
        await Scenes.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = brigand, Name = "Brigand", X = brigandX, Y = 1.5 });
        await Scenes.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = bram, Name = "Bram", X = bramX, Y = bramY });
        await tables.SetActiveSceneAsync(TableId, scene.Id);
        return (ligo, brigand, bram);
    }

    private async Task MoveAsync(int characterId, double x, double y)
    {
        var token = (await Scenes.GetTokensAsync(_sceneId)).Single(t => t.CharacterId == characterId);
        await Scenes.MoveTokenAsync(token.Id, x, y);
    }

    private async Task SetMovedAsync(int characterId, double meters)
    {
        var token = (await Scenes.GetTokensAsync(_sceneId)).Single(t => t.CharacterId == characterId);
        await Scenes.SetRoundMovementAsync(token.Id, meters, TokenRoundSprint.None);
    }

    private static readonly WeaponRanges BowRanges = new() { Short = 4, Medium = 5, Long = 6, Extreme = 7 };

    /// <summary>A shot with a Bow (AS 10), built with the map's facts as AttackOptions.WithMap builds it.</summary>
    private static TargetingAttackerData Bow(MapTargetFacts facts, string targetName = "Brigand")
    {
        var attack = new TargetingAttackerData
        {
            ActionType = TargetingActionType.RangedAttack, SkillAS = 10, WeaponName = "Bow", WeaponDamageClass = 1,
            ActionCostType = ActionCostType.OneAPOneFat, CurrentLoadedAmmo = 1, RangeValues = BowRanges
        };
        var category = BowRanges.CategoryAt(facts.RangeValue);
        return attack.WithMap(facts, category, MapTargeting.Refusal(TargetingActionType.RangedAttack, facts, targetName, category),
            targetName: targetName);
    }

    /// <summary>A sword swing (AS 10), built with the map's facts.</summary>
    private static TargetingAttackerData Sword(MapTargetFacts facts)
    {
        var attack = new TargetingAttackerData
        {
            ActionType = TargetingActionType.MeleeAttack, SkillAS = 10, WeaponName = "Sword", WeaponDamageClass = 1,
            ActionCostType = ActionCostType.OneAPOneFat
        };
        return attack.WithMap(facts, null, MapTargeting.Refusal(TargetingActionType.MeleeAttack, facts, "Brigand", weaponName: "Sword"),
            targetName: "Brigand");
    }

    /// <summary>A passive defense (Dodge AS 9) at what the map suggests, as the defense panel starts it.</summary>
    private static TargetingDefenderData Passive(TargetingAttackerData attack) => new()
    {
        DefenseType = DefenseType.Passive,
        DodgeAS = 9,
        Cover = MapTargeting.DefenderCover(attack),
        IsMoving = MapTargeting.DefenderMoving(attack),
        LightTV = MapTargeting.DefenderLightTV(attack)
    };

    private async Task<Guid> StartAsync(int attacker, int defender, TargetingAttackerData attack)
    {
        var (interaction, _) = await Targeting.StartInteractionAsync(TableId, attacker, "Ligo", defender, "Brigand", attack);
        return interaction.InteractionId;
    }

    /// <summary>Both sides locked in (the attack first): the exchange resolves, or is called off.</summary>
    private async Task<(TargetingInteraction Interaction, LockInResult Defense)> ResolveAsync(Guid id, TargetingDefenderData defense)
    {
        var attack = await Payments.LockInAttackAsync(Caller, id);
        Assert.IsTrue(attack.Confirmed, attack.Message);
        var lockIn = await Payments.LockInDefenseAsync(Caller, id, defense);
        return (Targeting.GetInteraction(id)!, lockIn);
    }

    #region Moving

    [TestMethod]
    [DataRow(false, 6, DisplayName = "Nobody moved: Short range, TV 6")]
    [DataRow(true, 8, DisplayName = "The Brigand stepped along: +2 TV")]
    public async Task Resolve_RangedDefenderMovedSinceBuilt_PlusTwoTVAndSaysSo(bool moves, int tv)
    {
        Init();
        var (ligo, brigand, _) = await TableAsync();
        var attack = Bow(await Queries.GetFactsAsync(TableId, ligo, brigand));
        var id = await StartAsync(ligo, brigand, attack);
        if (moves)
            await MoveAsync(brigand, 6.5, 1.5); // still Short (6.5 m, Range 3)

        var (interaction, _) = await ResolveAsync(id, Passive(attack));

        var result = interaction.Resolution!;
        Assert.AreEqual(tv, result.DefenderTV);
        Assert.AreEqual(moves, interaction.DefenderData!.IsMoving);
        if (moves)
        {
            CollectionAssert.AreEqual(new[] { "Brigand moved: +2 TV" }, result.MapChanges);
            StringAssert.Contains(result.DefenseBreakdown, "+ 2 (moving)");
            StringAssert.Contains(result.DefenseBreakdown, "on the map at resolution: Brigand moved: +2 TV");
        }
        else
            Assert.AreEqual(0, result.MapChanges.Count);
    }

    [TestMethod]
    public async Task Resolve_RangedAttackerMovedSinceBuilt_MinusTwoAV()
    {
        Init(-10);
        var (ligo, brigand, _) = await TableAsync();
        var attack = Bow(await Queries.GetFactsAsync(TableId, ligo, brigand));
        Assert.IsFalse(attack.IsMoving, "Not moving when built");
        var id = await StartAsync(ligo, brigand, attack);
        await Payments.LockInAttackAsync(Caller, id);
        await MoveAsync(ligo, 2.5, 1.5); // a step toward him: Range 2, still Short

        var (interaction, _) = await ResolveAsync(id, Passive(attack));

        var result = interaction.Resolution!;
        Assert.AreEqual(10 - 2 - 10, result.AttackerAV, "-2 AV for moving");
        Assert.IsTrue(interaction.AttackerData.IsMoving);
        CollectionAssert.AreEqual(new[] { "Ligo moved: -2 AV" }, result.MapChanges);
        StringAssert.Contains(result.AttackBreakdown, "- 2 (moving)");
        StringAssert.Contains(result.AttackBreakdown, "on the map at resolution: Ligo moved: -2 AV");
    }

    // A move away and back (the token's round movement grew, its place didn't change) is still a move
    [TestMethod]
    public async Task Resolve_DefenderMovedAwayAndBack_CountsAsMoving()
    {
        Init();
        var (ligo, brigand, _) = await TableAsync();
        var attack = Bow(await Queries.GetFactsAsync(TableId, ligo, brigand));
        var id = await StartAsync(ligo, brigand, attack);
        await SetMovedAsync(brigand, 3);

        var (interaction, _) = await ResolveAsync(id, Passive(attack));

        Assert.AreEqual(8, interaction.Resolution!.DefenderTV);
    }

    // A melee attack: moving is a ranged modifier (closing in and striking is ordinary melee)
    [TestMethod]
    public async Task Resolve_MeleeDefenderShuffledWithinReach_NothingChanges()
    {
        Init();
        var (ligo, brigand, _) = await TableAsync(brigandX: 2.5);
        var attack = Sword(await Queries.GetFactsAsync(TableId, ligo, brigand));
        Assert.IsFalse(attack.IsRefusedByMap, attack.MapRefusal);
        var id = await StartAsync(ligo, brigand, attack);
        await MoveAsync(brigand, 2.5, 2.2);

        var (interaction, _) = await ResolveAsync(id, Passive(attack));

        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        Assert.AreEqual(0, interaction.Resolution!.MapChanges.Count);
        Assert.IsFalse(interaction.DefenderData!.IsMoving);
    }

    #endregion

    #region Range and cover

    [TestMethod]
    public async Task Resolve_DefenderMovedFarther_RangeCategoryFollowsTheMap()
    {
        Init();
        var (ligo, brigand, _) = await TableAsync();
        var attack = Bow(await Queries.GetFactsAsync(TableId, ligo, brigand));
        Assert.AreEqual(RangeCategory.Short, attack.Range);
        var id = await StartAsync(ligo, brigand, attack);
        await MoveAsync(brigand, 14.5, 1.5); // 18.5 m: Range 5, Medium

        var (interaction, _) = await ResolveAsync(id, Passive(attack));

        var result = interaction.Resolution!;
        Assert.AreEqual(RangeCategory.Medium, interaction.AttackerData.Range);
        Assert.AreEqual(8 + 2, result.DefenderTV, "Medium (TV 8), moving");
        CollectionAssert.AreEquivalent(new[] { "now at Medium range (TV 8)", "Brigand moved: +2 TV" }, result.MapChanges);
        StringAssert.Contains(result.DefenseBreakdown, "Medium range (8)");
    }

    // The attacker chose Long by hand: it stays theirs, whatever the map says now
    [TestMethod]
    public async Task Resolve_RangeSetByHand_StaysTheAttackers()
    {
        Init();
        var (ligo, brigand, _) = await TableAsync();
        var attack = Bow(await Queries.GetFactsAsync(TableId, ligo, brigand)).With(new AttackChoices { Range = RangeCategory.Long });
        var id = await StartAsync(ligo, brigand, attack);
        await MoveAsync(brigand, 14.5, 1.5);

        var (interaction, _) = await ResolveAsync(id, Passive(attack));

        Assert.AreEqual(RangeCategory.Long, interaction.AttackerData.Range);
        Assert.AreEqual(10 + 2, interaction.Resolution!.DefenderTV, "Long (TV 10), moving");
        CollectionAssert.AreEqual(new[] { "Brigand moved: +2 TV" }, interaction.Resolution.MapChanges);
    }

    [TestMethod]
    public async Task Resolve_SomeoneSteppedIntoTheLineOfFire_HalfCoverNamingThem()
    {
        Init();
        var (ligo, brigand, bram) = await TableAsync();
        var attack = Bow(await Queries.GetFactsAsync(TableId, ligo, brigand));
        Assert.AreEqual(CoverType.None, MapTargeting.DefenderCover(attack));
        var id = await StartAsync(ligo, brigand, attack);
        await MoveAsync(bram, 3.5, 1.5); // between them

        var (interaction, _) = await ResolveAsync(id, Passive(attack));

        var result = interaction.Resolution!;
        Assert.AreEqual(CoverType.Half, interaction.DefenderData!.Cover);
        Assert.AreEqual(6 + 1, result.DefenderTV, "Short, half cover");
        CollectionAssert.AreEqual(new[] { "cover now half (Bram in the way)" }, result.MapChanges);
        StringAssert.Contains(result.DefenseBreakdown, "+ 1 (Half cover)");
    }

    // A value the defender changed by hand stays theirs: cover they gave themselves, moving they unticked
    [TestMethod]
    public async Task Resolve_DefenseChangedByHand_StaysTheDefenders()
    {
        Init();
        var (ligo, brigand, bram) = await TableAsync();
        await SetMovedAsync(brigand, 2); // he had moved before the attack: the map ticks "moving"
        var attack = Bow(await Queries.GetFactsAsync(TableId, ligo, brigand));
        Assert.IsTrue(MapTargeting.DefenderMoving(attack));
        var defense = Passive(attack);
        defense = new TargetingDefenderData
        {
            DefenseType = DefenseType.Passive, DodgeAS = 9, Cover = CoverType.ThreeQuarters, IsMoving = false,
            LightTV = defense.LightTV
        };
        var id = await StartAsync(ligo, brigand, attack);
        await MoveAsync(bram, 3.5, 1.5);
        await MoveAsync(brigand, 6.5, 1.5);

        var (interaction, _) = await ResolveAsync(id, defense);

        Assert.AreEqual(CoverType.ThreeQuarters, interaction.DefenderData!.Cover, "His three-quarters, not the map's half");
        Assert.IsFalse(interaction.DefenderData.IsMoving, "He unticked moving");
        Assert.AreEqual(6 + 2, interaction.Resolution!.DefenderTV, "Short, three-quarters cover");
        Assert.AreEqual(0, interaction.Resolution.MapChanges.Count);
    }

    // The attacker (an NPC agent's explicit moving: false) said it isn't moving although the map said it had moved
    [TestMethod]
    public async Task Resolve_AttackerUntickedMoving_StaysTheAttackers()
    {
        Init(-10);
        var (ligo, brigand, _) = await TableAsync();
        await SetMovedAsync(ligo, 2);
        var attack = Bow(await Queries.GetFactsAsync(TableId, ligo, brigand));
        Assert.IsTrue(attack.IsMoving);
        attack = attack.With(new AttackChoices { IsMoving = false });
        var id = await StartAsync(ligo, brigand, attack);
        await MoveAsync(ligo, 2.5, 1.5);

        var (interaction, _) = await ResolveAsync(id, Passive(attack));

        Assert.AreEqual(10 - 10, interaction.Resolution!.AttackerAV);
        Assert.AreEqual(0, interaction.Resolution.MapChanges.Count);
    }

    #endregion

    #region Posture (stage 21)

    private async Task SetPostureAsync(int characterId, TokenPosture posture)
    {
        var token = (await Scenes.GetTokensAsync(_sceneId)).Single(t => t.CharacterId == characterId);
        await Scenes.SetTokenPostureAsync(token.Id, posture);
    }

    /// <summary>The defense built with the token lying <paramref name="atDefense"/> and locked in first (with it lying
    /// <paramref name="atLockIn"/>, when given), then the token lies <paramref name="atResolution"/>, then the attack is
    /// locked in: the exchange resolves.</summary>
    private async Task<TargetingInteraction> DefendThenResolveAsync(int ligo, int brigand, TargetingAttackerData attack,
        TokenPosture atDefense, TokenPosture atResolution, Func<TargetingDefenderData, TargetingDefenderData>? byHand = null,
        TokenPosture? atLockIn = null)
    {
        var id = await StartAsync(ligo, brigand, attack);
        await SetPostureAsync(brigand, atDefense);
        var defense = Passive(attack);
        // As the defense panel starts it: prone/crouching from the token as it lies when the defense is built, and the
        // posture they came from (stage 19: MapPostureBuiltFrom)
        defense = new TargetingDefenderData
        {
            DefenseType = defense.DefenseType, DodgeAS = defense.DodgeAS, Cover = defense.Cover, IsMoving = defense.IsMoving,
            LightTV = defense.LightTV,
            IsProne = MapTargeting.DefenderProne(attack, atDefense), IsCrouching = MapTargeting.DefenderCrouching(attack, atDefense),
            MapPostureBuiltFrom = MapTargeting.DefenderPosture(attack, atDefense)
        };
        if (byHand != null)
            defense = byHand(defense);
        if (atLockIn is { } lying)
            await SetPostureAsync(brigand, lying);
        var lockIn = await Payments.LockInDefenseAsync(Caller, id, defense);
        Assert.IsTrue(lockIn.Confirmed, lockIn.Message);
        await SetPostureAsync(brigand, atResolution);
        var attackLockIn = await Payments.LockInAttackAsync(Caller, id);
        Assert.IsTrue(attackLockIn.Confirmed, attackLockIn.Message);
        return Targeting.GetInteraction(id)!;
    }

    // Rocky 2026-12-08 (#332 review): a map-filled prone/crouching follows the defender's token as it lies at resolution,
    // ranged only; the change is said
    [TestMethod]
    [DataRow(TokenPosture.Standing, TokenPosture.Prone, true, false, "Brigand is now prone: +2 TV", DisplayName = "Dropped prone after defending: +2 TV")]
    [DataRow(TokenPosture.Standing, TokenPosture.Crouching, false, true, "Brigand is now crouching: +2 TV", DisplayName = "Crouched after defending")]
    [DataRow(TokenPosture.Prone, TokenPosture.Standing, false, false, "Brigand is now standing: no +2 TV for prone or crouching", DisplayName = "Prone when defending (filled in then), stood up since")]
    [DataRow(TokenPosture.Prone, TokenPosture.Prone, true, false, null, DisplayName = "Still prone: nothing changes")]
    public async Task Resolve_RangedDefenderPostureChanged_MapFilledPostureFollows(TokenPosture atDefense, TokenPosture atResolution,
        bool prone, bool crouching, string? change)
    {
        Init();
        var (ligo, brigand, _) = await TableAsync();
        var attack = Bow(await Queries.GetFactsAsync(TableId, ligo, brigand)); // built with the Brigand standing

        var interaction = await DefendThenResolveAsync(ligo, brigand, attack, atDefense, atResolution);

        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        Assert.AreEqual(prone, interaction.DefenderData!.IsProne);
        Assert.AreEqual(crouching, interaction.DefenderData.IsCrouching);
        Assert.AreEqual(6 + (prone || crouching ? 2 : 0), interaction.Resolution!.DefenderTV, "Short range, +2 lying low");
        if (change is null)
            Assert.AreEqual(0, interaction.Resolution.MapChanges.Count, string.Join(" | ", interaction.Resolution.MapChanges));
        else
            CollectionAssert.AreEqual(new[] { change }, interaction.Resolution.MapChanges);
    }

    // Prone ticked by hand (the token standing) stays the defender's, whatever the token does
    [TestMethod]
    public async Task Resolve_PostureSetByHand_StaysTheDefenders()
    {
        Init();
        var (ligo, brigand, _) = await TableAsync();
        var attack = Bow(await Queries.GetFactsAsync(TableId, ligo, brigand));

        var interaction = await DefendThenResolveAsync(ligo, brigand, attack, TokenPosture.Standing, TokenPosture.Crouching,
            d => new TargetingDefenderData { DefenseType = d.DefenseType, DodgeAS = d.DodgeAS, IsProne = true });

        Assert.IsTrue(interaction.DefenderData!.IsProne);
        Assert.IsFalse(interaction.DefenderData.IsCrouching);
        Assert.AreEqual(0, interaction.Resolution!.MapChanges.Count);
    }

    // Review of #333: prone unticked by hand while the token lay prone (the default it was filled in from) stays
    // unticked, though it equals what the attack's facts (built with the Brigand standing) would have filled in
    [TestMethod]
    public async Task Resolve_ProneUntickedByHandWhileProne_StaysTheDefenders()
    {
        Init();
        var (ligo, brigand, _) = await TableAsync();
        var attack = Bow(await Queries.GetFactsAsync(TableId, ligo, brigand)); // built with the Brigand standing

        var interaction = await DefendThenResolveAsync(ligo, brigand, attack, TokenPosture.Prone, TokenPosture.Prone,
            d => new TargetingDefenderData { DefenseType = d.DefenseType, DodgeAS = d.DodgeAS, IsProne = false });

        Assert.IsFalse(interaction.DefenderData!.IsProne);
        Assert.AreEqual(0, interaction.Resolution!.MapChanges.Count, string.Join(" | ", interaction.Resolution.MapChanges));
        Assert.AreEqual(6, interaction.Resolution.DefenderTV);
    }

    // Review round 3 of #333: the defense's posture is the map's when it matches the token as it lay when the defense was
    // BUILT (the panel opening), not when it was locked in: filled in prone, the Brigand stands before locking in and
    // stays up, so the +2 goes (and the other way round)
    [TestMethod]
    [DataRow(TokenPosture.Prone, TokenPosture.Standing, false, "Brigand is now standing: no +2 TV for prone or crouching",
        DisplayName = "Filled in prone, stood up before lock-in: no +2")]
    [DataRow(TokenPosture.Standing, TokenPosture.Prone, true, "Brigand is now prone: +2 TV",
        DisplayName = "Filled in standing, dropped prone before lock-in: +2")]
    public async Task Resolve_PostureChangedBetweenBuildAndLockIn_FollowsTheTokenFromWhatItWasBuiltFrom(TokenPosture atBuild,
        TokenPosture atLockInAndAfter, bool prone, string change)
    {
        Init();
        var (ligo, brigand, _) = await TableAsync();
        var attack = Bow(await Queries.GetFactsAsync(TableId, ligo, brigand));

        var interaction = await DefendThenResolveAsync(ligo, brigand, attack, atBuild, atLockInAndAfter, atLockIn: atLockInAndAfter);

        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        Assert.AreEqual(prone, interaction.DefenderData!.IsProne);
        Assert.AreEqual(6 + (prone ? 2 : 0), interaction.Resolution!.DefenderTV);
        CollectionAssert.AreEqual(new[] { change }, interaction.Resolution.MapChanges);
    }

    private async Task SetAmbientLightAsync(double ambient)
    {
        var scene = await Scenes.GetSceneAsync(_sceneId);
        scene.Document.AmbientLight = ambient;
        await Scenes.SaveSceneDocumentAsync(scene);
    }

    // Review of #333: the defense locked in before the attack (in the dark: +2, filled in from the attack's facts as
    // built). A lamp is lit, the attack's lock-in reads the facts again (lit: no modifier). The defense's +2 is still the
    // map's (recorded at its lock-in), so at resolution it follows the light now
    [TestMethod]
    public async Task Resolve_MeleeDefenseLockedInBeforeTheAttacksReRead_ItsLightFollowsTheMap()
    {
        Init();
        var (ligo, brigand, _) = await TableAsync(brigandX: 2.5);
        await SetAmbientLightAsync(0);
        var attack = Sword(await Queries.GetFactsAsync(TableId, ligo, brigand));
        var defense = Passive(attack);
        Assert.AreEqual(2, defense.LightTV, "In the dark, only sensed: +2 melee");
        var id = await StartAsync(ligo, brigand, attack);
        Assert.IsTrue((await Payments.LockInDefenseAsync(Caller, id, defense)).Confirmed);
        await SetAmbientLightAsync(1);

        Assert.IsTrue((await Payments.LockInAttackAsync(Caller, id)).Confirmed);

        var interaction = Targeting.GetInteraction(id)!;
        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        Assert.AreEqual(0, interaction.DefenderData!.LightTV);
        CollectionAssert.AreEqual(new[] { "no light modifier now" }, interaction.Resolution!.MapChanges);
    }

    // Posture is a ranged modifier: a melee attack's defense is as it was
    [TestMethod]
    public async Task Resolve_MeleeDefenderDroppedProne_NothingChanges()
    {
        Init();
        var (ligo, brigand, _) = await TableAsync(brigandX: 2.5);
        var attack = Sword(await Queries.GetFactsAsync(TableId, ligo, brigand));

        var interaction = await DefendThenResolveAsync(ligo, brigand, attack, TokenPosture.Standing, TokenPosture.Prone);

        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        Assert.IsFalse(interaction.DefenderData!.IsProne);
        Assert.AreEqual(0, interaction.Resolution!.MapChanges.Count);
    }

    #endregion

    #region Called off

    [TestMethod]
    [DataRow(false, DisplayName = "Out of reach: called off, both sides refunded")]
    [DataRow(true, DisplayName = "The GM allowed it: it resolves")]
    public async Task Resolve_MeleeTargetSteppedOutOfReach_CalledOffAndRefundedUnlessTheGmAllowedIt(bool allowedByGm)
    {
        Init();
        var (ligo, brigand, _) = await TableAsync(brigandX: 2.5);
        var attack = Sword(await Queries.GetFactsAsync(TableId, ligo, brigand));
        if (allowedByGm)
            attack = attack.AllowedByGm();
        var id = await StartAsync(ligo, brigand, attack);
        await Payments.LockInAttackAsync(Caller, id); // still beside him: locks in
        Assert.AreEqual((5, 9), await PoolsAsync(ligo));
        await MoveAsync(brigand, 6.5, 1.5);
        var log = WatchLog();

        var lockIn = await Payments.LockInDefenseAsync(Caller, id, new TargetingDefenderData
        {
            DefenseType = DefenseType.Dodge, DodgeAS = 9, DefenseCostType = ActionCostType.OneAPOneFat
        });

        var interaction = Targeting.GetInteraction(id)!;
        if (allowedByGm)
        {
            Assert.AreEqual(TargetingState.Resolved, interaction.State);
            return;
        }
        Assert.AreEqual(TargetingState.Cancelled, interaction.State);
        Assert.IsTrue(interaction.CalledOffAtResolution);
        Assert.AreEqual("Brigand is out of reach: the Sword reaches Range 1 (1 m). (The map was read again as the exchange resolved.)",
            interaction.CancelReason);
        Assert.AreEqual(LockInStatus.Ended, lockIn.Status);
        Assert.IsTrue(lockIn.RefundOwed, "The dodge this lock-in paid for is owed back (the settling gives it)");
        StringAssert.Contains(lockIn.Message, "out of reach");
        await Payments.SettleAsync(id);
        Assert.AreEqual((6, 10), await PoolsAsync(ligo), "The attack is refunded");
        Assert.AreEqual((6, 10), await PoolsAsync(brigand), "...and the dodge");
        lock (log)
            Assert.IsTrue(log.Any(l => l.StartsWith("Ligo's attack on Brigand was called off: Brigand is out of reach")),
                string.Join(" | ", log));
    }

    // Review round 3 of #333: the call-off's log lines come after the books, so a log subscriber that throws (a page's
    // handler) can't skip the refunds
    [TestMethod]
    public async Task Resolve_CalledOffWithALogSubscriberThatThrows_BothSidesStillRefunded()
    {
        Init();
        var (ligo, brigand, _) = await TableAsync(brigandX: 2.5);
        var attack = Sword(await Queries.GetFactsAsync(TableId, ligo, brigand));
        var id = await StartAsync(ligo, brigand, attack);
        Assert.IsTrue((await Payments.LockInAttackAsync(Caller, id)).Confirmed);
        await MoveAsync(brigand, 6.5, 1.5);
        using var failing = Services!.GetRequiredService<IActivityLogService>().Subscribe(TableId, m =>
        {
            if (m.Message.Contains("called off"))
                throw new InvalidOperationException("A page's log handler failed");
        });

        var lockIn = await Payments.LockInDefenseAsync(Caller, id, new TargetingDefenderData
        {
            DefenseType = DefenseType.Dodge, DodgeAS = 9, DefenseCostType = ActionCostType.OneAPOneFat
        });

        Assert.AreEqual(LockInStatus.Ended, lockIn.Status, lockIn.Message);
        Assert.IsTrue(Targeting.GetInteraction(id)!.CalledOffAtResolution);
        Assert.IsTrue(lockIn.RefundOwed);
        await Payments.SettleAsync(id);
        Assert.AreEqual((6, 10), await PoolsAsync(ligo), "The attack is refunded");
        Assert.AreEqual((6, 10), await PoolsAsync(brigand), "...and the dodge");
    }

    // Review round 3 of #333: out of sight is the attacker's side's sight, as building allows a target (with Shared vision,
    // the party's). In the dark Ligo can't see the Brigand, but Alia, beside him, senses him: the shot is built. Alia walks
    // off: nobody on Ligo's side sees or senses him any more, so it is called off; while she stays, it resolves
    [TestMethod]
    [DataRow(true, DisplayName = "Alia walks off: called off, out of sight")]
    [DataRow(false, DisplayName = "Alia stays beside him: resolves")]
    public async Task Resolve_TargetOnlyThePartySaw_CalledOffWhenThePartyLosesIt(bool aliaLeaves)
    {
        Init();
        var (ligo, brigand, _) = await TableAsync(brigandX: 10.5);
        var alia = await CharacterAsync("Alia", isNpc: false);
        await Services!.GetRequiredService<ITableDal>().AddCharacterToTableAsync(
            new TableCharacter { TableId = TableId, CharacterId = alia, PlayerId = PlayerId, JoinedAt = DateTime.UtcNow });
        await Scenes.AddTokenAsync(new SceneTokenDto { SceneId = _sceneId, CharacterId = alia, Name = "Alia", X = 9.5, Y = 1.5 });
        await SetAmbientLightAsync(0);
        var facts = await Queries.GetFactsAsync(TableId, ligo, brigand);
        Assert.AreNotEqual(MapSighting.Unseen, facts.TargetSighting, "The party senses him (Alia beside him)");
        var attack = Bow(facts);
        Assert.IsFalse(attack.IsRefusedByMap, attack.MapRefusal);
        var id = await StartAsync(ligo, brigand, attack);
        if (aliaLeaves)
            await MoveAsync(alia, 9.5, 15.5);

        var (interaction, _) = await ResolveAsync(id, Passive(attack));

        if (aliaLeaves)
        {
            Assert.AreEqual(TargetingState.Cancelled, interaction.State);
            Assert.AreEqual("Ligo can't see Brigand any more. (The map was read again as the exchange resolved.)", interaction.CancelReason);
        }
        else
            Assert.AreEqual(TargetingState.Resolved, interaction.State, interaction.CancelReason);
    }

    [TestMethod]
    [DataRow(false, DisplayName = "Beyond Extreme: called off")]
    [DataRow(true, DisplayName = "The GM allowed it: shot at Extreme")]
    public async Task Resolve_RangedTargetBeyondExtreme_CalledOffUnlessTheGmAllowedIt(bool allowedByGm)
    {
        Init();
        var (ligo, brigand, _) = await TableAsync();
        var attack = Bow(await Queries.GetFactsAsync(TableId, ligo, brigand));
        if (allowedByGm)
            attack = attack.AllowedByGm();
        var id = await StartAsync(ligo, brigand, attack);
        await MoveAsync(brigand, 40, 1.5); // 56.75 m: Range 8, beyond the Bow's Extreme 7

        var (interaction, lockIn) = await ResolveAsync(id, Passive(attack));

        if (!allowedByGm)
        {
            Assert.AreEqual(TargetingState.Cancelled, interaction.State);
            StringAssert.StartsWith(interaction.CancelReason, "Brigand is out of range: beyond the Bow's Extreme range.");
            StringAssert.Contains(lockIn.Message, "out of range");
            await Payments.SettleAsync(id);
            Assert.AreEqual((6, 10), await PoolsAsync(ligo), "Refunded");
            return;
        }
        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        Assert.AreEqual(RangeCategory.Extreme, interaction.AttackerData.Range);
        CollectionAssert.Contains(interaction.Resolution!.MapChanges, "now at Extreme range (TV 12)");
    }

    // A call-off's reason reaches both sides' players and the table's log, and a player mustn't learn where a token they
    // don't see is (an NPC in the fog, one the GM hid): it never gives a distance. The GM gets the numbers in a GM-only line
    [TestMethod]
    [DataRow(false, DisplayName = "An NPC players are shown")]
    [DataRow(true, DisplayName = "An NPC the GM hid")]
    public async Task Resolve_CalledOff_ReasonGivesNoDistanceTheGmLineDoes(bool hidden)
    {
        Init();
        var (ligo, brigand, _) = await TableAsync(brigandHidden: hidden);
        var attack = Bow(await Queries.GetFactsAsync(TableId, brigand, ligo), targetName: "Ligo");
        Assert.IsFalse(attack.IsRefusedByMap, attack.MapRefusal);
        var (started, _) = await Targeting.StartInteractionAsync(TableId, brigand, "Brigand", ligo, "Ligo", attack);
        var id = started.InteractionId;
        await MoveAsync(ligo, 40, 1.5); // Ligo runs off: 50.75 m from the Brigand, beyond the Bow's Extreme
        var log = WatchLog(withGmOnly: true);

        var (interaction, _) = await ResolveAsync(id, Passive(attack));

        Assert.AreEqual(TargetingState.Cancelled, interaction.State);
        Assert.AreEqual("Ligo is out of range: beyond the Bow's Extreme range. (The map was read again as the exchange resolved.)",
            interaction.CancelReason);
        lock (log)
        {
            var players = log.Where(l => !l.StartsWith("[GM] ")).ToList();
            Assert.IsTrue(players.Any(l => l.Contains("was called off: Ligo is out of range")), string.Join(" | ", log));
            Assert.IsFalse(players.Any(l => l.Contains(" m ") || l.Contains("Range 8")), string.Join(" | ", players));
            CollectionAssert.Contains(log, "[GM] Brigand's attack on Ligo, called off on the map: Ligo is 50.8 m away (Range 8); the Bow's Extreme range is 7.");
        }
    }

    [TestMethod]
    public async Task Resolve_TargetSteppedBehindAWall_CalledOffOutOfSight()
    {
        Init();
        var wall = new MapWallDto { Id = Guid.NewGuid(), A = new() { X = 8, Y = 0 }, B = new() { X = 8, Y = 6 } };
        var (ligo, brigand, _) = await TableAsync(walls: wall);
        var attack = Bow(await Queries.GetFactsAsync(TableId, ligo, brigand));
        Assert.IsFalse(attack.IsRefusedByMap, attack.MapRefusal);
        var id = await StartAsync(ligo, brigand, attack);
        await MoveAsync(brigand, 10.5, 1.5);

        var (interaction, _) = await ResolveAsync(id, Passive(attack));

        Assert.AreEqual(TargetingState.Cancelled, interaction.State);
        StringAssert.StartsWith(interaction.CancelReason, "Brigand can't be seen from here: the map shows no line of sight.");
        await Payments.SettleAsync(id);
        Assert.AreEqual((6, 10), await PoolsAsync(ligo));
    }

    // Firing blind at a spot keeps its own rules: nothing is taken again
    [TestMethod]
    public async Task Resolve_FiredBlindAtASpot_KeepsItsOwnRules()
    {
        Init();
        var (ligo, brigand, _) = await TableAsync();
        var attack = Bow(await Queries.GetFactsAsync(TableId, ligo, brigand)).AimedBlindAt(new MapPoint(5.5, 1.5));
        var id = await StartAsync(ligo, brigand, attack);
        await MoveAsync(brigand, 40, 1.5);

        var (interaction, _) = await ResolveAsync(id, Passive(attack));

        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        Assert.AreEqual(0, interaction.Resolution!.MapChanges.Count);
    }

    #endregion

    #region End of round

    // The round ends with the attack locked in and the defense never answered: it resolves against a passive defense
    // with the map's facts as they are then
    [TestMethod]
    public async Task EndOfRoundAsync_DefenderMovedMeanwhile_ResolvesWithTheMapNow()
    {
        Init();
        var (ligo, brigand, _) = await TableAsync();
        var attack = Bow(await Queries.GetFactsAsync(TableId, ligo, brigand));
        var id = await StartAsync(ligo, brigand, attack);
        await Payments.LockInAttackAsync(Caller, id);
        await MoveAsync(brigand, 14.5, 1.5);

        var lines = await Payments.EndOfRoundAsync(Caller, TableId);

        var interaction = Targeting.GetInteraction(id)!;
        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        Assert.AreEqual(8 + 2, interaction.Resolution!.DefenderTV, "Medium, moving");
        CollectionAssert.AreEquivalent(new[] { "now at Medium range (TV 8)", "Brigand moved: +2 TV" }, interaction.Resolution.MapChanges);
        StringAssert.Contains(lines.Single(), "passive defense");
    }

    [TestMethod]
    public async Task EndOfRoundAsync_DefenderOutOfRangeNow_CalledOffAndRefunded()
    {
        Init();
        var (ligo, brigand, _) = await TableAsync();
        var attack = Bow(await Queries.GetFactsAsync(TableId, ligo, brigand));
        var id = await StartAsync(ligo, brigand, attack);
        await Payments.LockInAttackAsync(Caller, id);
        await MoveAsync(brigand, 40, 1.5);
        var log = WatchLog();

        var lines = await Payments.EndOfRoundAsync(Caller, TableId);

        var interaction = Targeting.GetInteraction(id)!;
        Assert.AreEqual(TargetingState.Cancelled, interaction.State);
        Assert.IsTrue(interaction.CalledOffAtResolution);
        Assert.AreEqual((6, 10), await PoolsAsync(ligo), "Refunded before the round moves on");
        Assert.AreEqual(0, lines.Count, "Logged once, with the reason");
        lock (log)
            Assert.AreEqual(1, log.Count(l => l.Contains("was called off: Brigand is out of range")), string.Join(" | ", log));
    }

    #endregion

    #region The rule (MapResolution.Apply)

    private static MapTargetFacts Facts(int rangeValue = 3, MapSeenLight light = MapSeenLight.Bright, bool attackerMoving = false,
        bool targetMoving = false, MapSighting sighting = MapSighting.Seen) => new()
    {
        Known = true, Meters = rangeValue * rangeValue, RangeValue = rangeValue, TargetLight = light,
        AttackerMoving = attackerMoving, TargetMoving = targetMoving, TargetSighting = sighting
    };

    [TestMethod]
    [DataRow(MapSeenLight.Dim, MapSeenLight.Bright, 0, "no light modifier now", DisplayName = "Dim, then lit: +1 goes")]
    [DataRow(MapSeenLight.Bright, MapSeenLight.Dim, 1, "light now +1 TV (dim light on the target)", DisplayName = "Lit, then dim: +1")]
    [DataRow(MapSeenLight.Bright, MapSeenLight.Unseen, 4, "light now +4 TV (firing blind)", DisplayName = "Only sensed now (in the dark): +4")]
    public void Apply_LightOnTheTargetChanged_TheMapsLightFollows(MapSeenLight then, MapSeenLight now, int lightTV, string change)
    {
        var attack = Bow(Facts(light: then));
        var resolved = MapResolution.Apply(attack, Passive(attack),
            Facts(light: now, sighting: now == MapSeenLight.Unseen ? MapSighting.Sensed : MapSighting.Seen),
            false, false, "Ligo", "Brigand");

        Assert.IsNotNull(resolved);
        Assert.IsNull(resolved.CallOff);
        Assert.AreEqual(lightTV, resolved.Defense.LightTV);
        CollectionAssert.AreEqual(new[] { change }, resolved.Changes.ToList());
    }

    private static MapTargetFacts Beside(MapSeenLight light) =>
        Facts(rangeValue: 1, light: light, sighting: light == MapSeenLight.Unseen ? MapSighting.Sensed : MapSighting.Seen) with { Meters = 0.5 };

    // Melee: the facts are read again at lock-in (WithMeleeFacts, for the reach), which replaces the attack's Map. The
    // defense's light is the map's when it equals the default from the one set of facts it was filled in from (recorded
    // at its lock-in; unrecorded, the attack's facts now): that light follows the map
    [TestMethod]
    public void Apply_MeleeLightFilledFromTheFactsNow_FollowsTheMap()
    {
        var built = Sword(Beside(MapSeenLight.Unseen)); // in the dark, only sensed: +2 TV
        var lockedIn = built.WithMeleeFacts(Beside(MapSeenLight.Dim)); // a lamp lit meanwhile: no melee modifier
        var defense = Passive(lockedIn);
        Assert.AreEqual(0, defense.LightTV);

        var resolved = MapResolution.Apply(lockedIn, defense, Beside(MapSeenLight.Unseen), false, false, "Ligo", "Brigand");

        Assert.IsNotNull(resolved, "The map's light, not one set by hand");
        Assert.AreEqual(2, resolved.Defense.LightTV);
        CollectionAssert.AreEqual(new[] { "light now +2 TV (can't see the target)" }, resolved.Changes.ToList());
    }

    // Review of #333: a light set back by hand to what an older set of facts would have filled in (the build's, before
    // the lock-in's re-read) is the defender's, not the map's: it stays
    [TestMethod]
    public void Apply_MeleeLightSetByHandToTheBuildsDefault_Stays()
    {
        var built = Sword(Beside(MapSeenLight.Unseen)); // +2 when built
        var lockedIn = built.WithMeleeFacts(Beside(MapSeenLight.Dim)); // 0 when read again
        var filled = Passive(lockedIn);
        var byHand = new TargetingDefenderData { DefenseType = filled.DefenseType, DodgeAS = filled.DodgeAS, LightTV = 2 };

        Assert.IsNull(MapResolution.Apply(lockedIn, byHand, Beside(MapSeenLight.Bright), false, false, "Ligo", "Brigand"));
    }

    // A light set by hand to a value no map would give stays
    [TestMethod]
    public void Apply_MeleeLightSetByHand_Stays()
    {
        var attack = Sword(Beside(MapSeenLight.Bright)).WithMeleeFacts(Beside(MapSeenLight.Bright));
        var defense = new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9, LightTV = 3 };

        Assert.IsNull(MapResolution.Apply(attack, defense, Beside(MapSeenLight.Unseen), false, false, "Ligo", "Brigand"));
    }

    [TestMethod]
    public void Apply_TargetNeitherSeenNorSensedNow_CalledOffOutOfSight()
    {
        var attack = Bow(Facts());

        var resolved = MapResolution.Apply(attack, Passive(attack), Facts(light: MapSeenLight.Unseen, sighting: MapSighting.Unseen),
            false, false, "Ligo", "Brigand");

        Assert.IsNotNull(resolved);
        StringAssert.StartsWith(resolved.CallOff, "Ligo can't see Brigand any more.");
    }

    [TestMethod]
    [DataRow(false, false, 0, DisplayName = "Nobody moved: nothing")]
    [DataRow(true, false, 1, DisplayName = "The attacker moved")]
    [DataRow(false, true, 1, DisplayName = "The defender moved")]
    [DataRow(true, true, 2, DisplayName = "Both moved")]
    public void Apply_MovedSince_TheMovingFlagsFollow(bool attackerMoved, bool defenderMoved, int changes)
    {
        var attack = Bow(Facts());

        var resolved = MapResolution.Apply(attack, Passive(attack), Facts(), attackerMoved, defenderMoved, "Ligo", "Brigand");

        Assert.AreEqual(changes, resolved?.Changes.Count ?? 0);
        if (resolved != null)
        {
            Assert.AreEqual(attackerMoved, resolved.Attack.IsMoving);
            Assert.AreEqual(defenderMoved, resolved.Defense.IsMoving);
        }
    }

    // A medical action whose patient walked out of Range 1 is called off; nothing else changes for one
    [TestMethod]
    public void Apply_MedicalPatientOutOfReach_CalledOff()
    {
        var near = Facts(rangeValue: 1) with { Meters = 0.5 };
        var attack = new TargetingAttackerData { ActionType = TargetingActionType.Medical, SkillName = "First aid" }
            .WithMap(near, null, null, targetName: "Brigand");

        var resolved = MapResolution.Apply(attack, new TargetingDefenderData(), Facts(rangeValue: 3), true, true, "Ligo", "Brigand");

        Assert.IsNotNull(resolved);
        StringAssert.StartsWith(resolved.CallOff, "Brigand is out of reach: a medical action needs the patient within Range 1 (1 m).");
        Assert.AreEqual("Brigand is 9 m away, edge to edge.", resolved.GmDetail, "The numbers for the GM only");
        Assert.IsNull(MapResolution.Apply(attack, new TargetingDefenderData(), near, true, true, "Ligo", "Brigand"), "In reach: as it is");
    }

    [TestMethod]
    public void Apply_NoMapWhenBuiltOrNow_AsItIs()
    {
        var plain = new TargetingAttackerData { ActionType = TargetingActionType.RangedAttack, CurrentLoadedAmmo = 1 };
        Assert.IsNull(MapResolution.Apply(plain, new TargetingDefenderData(), Facts(), true, true, "Ligo", "Brigand"), "Built without a map");
        var attack = Bow(Facts());
        Assert.IsNull(MapResolution.Apply(attack, Passive(attack), MapTargetFacts.Unknown, true, true, "Ligo", "Brigand"), "No map now");
    }

    #endregion

    /// <summary>The activity log lines published for the table, in order.</summary>
    private List<string> WatchLog(bool withGmOnly = false)
    {
        var lines = new List<string>();
        Services!.GetRequiredService<IActivityLogService>().Subscribe(TableId, m =>
        {
            lock (lines)
                lines.Add(withGmOnly && m.GmOnly ? $"[GM] {m.Message}" : m.Message);
        });
        return lines;
    }
}
