using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Agents;
using GameMechanics.Combat;
using GameMechanics.Effects;
using GameMechanics.Effects.Behaviors;
using GameMechanics.GamePlay;
using GameMechanics.Items;
using GameMechanics.Map;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Player;
using GameMechanics.Skills;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Battle map stage 16, light in the rules (design/BATTLE_MAP.md "Light in the rules (stage 16)";
/// GAME_RULES_SPECIFICATION.md "Light and Darkness", "Noticing at Range"): every row of Rocky's table, unseen and
/// sensed targets, firing blind (hit and miss), passive-only defense against an unseen attacker, the skills' sight
/// setting and its suggestions, stealth with a lit light, noticing at range with motion and magnification, and the
/// NPC agent's paths.
/// </summary>
[TestClass]
public class MapLightRulesTests : TestBase
{
    private const int Gm = 42, Alice = 101, Bob = 102;
    private const long Start = 1_000_000;
    private const double Mps = 1.5;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private sealed record World(Guid TableId, int SceneId, int AlicePc, int BobPc, int Guard, Guid AliceToken, Guid GuardToken);

    private ISceneDal SceneDal => Services!.GetRequiredService<ISceneDal>();
    private ITableDal TableDal => Services!.GetRequiredService<ITableDal>();
    private MapQueries Queries => Services!.GetRequiredService<MapQueries>();
    private NpcAgentActions Actions => Services!.GetRequiredService<NpcAgentActions>();
    private NpcProposalQueue Queue => Services!.GetRequiredService<NpcProposalQueue>();
    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();

    private void SignInAsGm() => SignIn(Gm, Roles.GameMaster);

    /// <summary>
    /// The GM's table (in combat) with Alice's Alia, Bob's Borin and a Guard NPC (shown to players; 6 AP, 10 FAT each), a
    /// <paramref name="width"/> × 10 map (1.5 m squares) up with ambient light <paramref name="ambient"/>: Alia at (2.5,
    /// 5.5), the guard at (<paramref name="guardX"/>, 5.5); Borin isn't placed. Signed in as the GM.
    /// </summary>
    private async Task<World> SetupAsync(double ambient, double guardX = 5.5, int width = 20)
    {
        InitServices();
        var portal = Portal<CharacterEdit>();
        async Task<int> NewCharacterAsync(int playerId, string name, bool npc = false)
        {
            var c = portal.Create(playerId);
            c.Name = name;
            c.IsNpc = npc;
            c.VisibleToPlayers = true;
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
        map.WidthSquares = width;
        map.HeightSquares = 10;
        map = await map.SaveAsync();
        var sceneId = (await Portal<SceneActivator>().ExecuteAsync(table.Id, SceneActivation.FromMap, map.Id)).SceneId!.Value;
        var scene = await SceneDal.GetSceneAsync(sceneId);
        scene.Document.AmbientLight = ambient;
        scene.Document.Grid.MetersPerSquare = Mps;
        await SceneDal.SaveSceneDocumentAsync(scene);
        await Portal<TokenPlacer>().ExecuteAsync(table.Id, alice, 2.5, 5.5);
        await Portal<TokenPlacer>().ExecuteAsync(table.Id, guard, guardX, 5.5);
        var tokens = await SceneDal.GetTokensAsync(sceneId);
        Actions.PollInterval = TimeSpan.FromMilliseconds(10);
        return new World(table.Id, sceneId, alice, bob, guard,
            tokens.Single(t => t.CharacterId == alice).Id, tokens.Single(t => t.CharacterId == guard).Id);
    }

    private async Task SetAmbientAsync(World w, double ambient)
    {
        var scene = await SceneDal.GetSceneAsync(w.SceneId);
        scene.Document.AmbientLight = ambient;
        await SceneDal.SaveSceneDocumentAsync(scene);
    }

    private async Task AddWallAsync(World w, double ax, double ay, double bx, double by)
    {
        var scene = await SceneDal.GetSceneAsync(w.SceneId);
        scene.Document.Walls.Add(new MapWallDto { Id = Guid.NewGuid(), A = new() { X = ax, Y = ay }, B = new() { X = bx, Y = by } });
        await SceneDal.SaveSceneDocumentAsync(scene);
    }

    /// <summary>An effect from the GM's effect form (an hour) with these sight settings and light.</summary>
    private Task EffectAsync(World w, int characterId, EffectVisionDto? vision, EffectLightDto? light = null) =>
        Portal<EffectSetter>().ExecuteAsync(w.TableId, characterId, (Guid?)null, EffectType.SpellEffect, "Sense", "",
            new EffectState { Vision = vision, Light = light }.Serialize(), (long?)3600, true);

    private Task<CharacterEdit> FetchAsync(int id) => Portal<CharacterEdit>().FetchAsync(id);

    private async Task<NpcProposal> WaitForProposalAsync(Guid tableId)
    {
        for (var i = 0; i < 300; i++)
        {
            if (Queue.GetPending(tableId).FirstOrDefault() is { } p)
                return p;
            await Task.Delay(10);
        }
        throw new AssertFailedException("No proposal reached the GM.");
    }

    /// <summary>A loaded straight bow (range values 4/5/6/7) in the character's main hand.</summary>
    private async Task GiveBowAsync(int characterId)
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
            Id = Guid.NewGuid(), ItemTemplateId = bow.Id, OwnerCharacterId = characterId, StackSize = 1, CustomProperties = "{\"loadedAmmo\":1}"
        });
        await itemDal.EquipItemAsync(item.Id, [EquipmentSlot.MainHand]);
    }

    private static EffectLightDto Torchlight => new() { BrightMeters = 3, DimMeters = 6, Color = "#FFB45A", Flicker = true };

    // ----- The rules table (pure) -----

    [TestMethod]
    [DataRow(TargetingActionType.RangedAttack, MapSeenLight.Bright, false, 0)]
    [DataRow(TargetingActionType.RangedAttack, MapSeenLight.Dim, false, 1)]
    [DataRow(TargetingActionType.RangedAttack, MapSeenLight.Dark, false, 4)]
    [DataRow(TargetingActionType.RangedAttack, MapSeenLight.Unseen, false, 4)]
    [DataRow(TargetingActionType.RangedAttack, MapSeenLight.Bright, true, 4)]
    [DataRow(TargetingActionType.MeleeAttack, MapSeenLight.Bright, false, 0)]
    [DataRow(TargetingActionType.MeleeAttack, MapSeenLight.Dim, false, 0)]
    [DataRow(TargetingActionType.MeleeAttack, MapSeenLight.Dark, false, 2)]
    [DataRow(TargetingActionType.MeleeAttack, MapSeenLight.Unseen, false, 2)]
    [DataRow(TargetingActionType.MeleeAttack, MapSeenLight.Bright, true, 2)]
    [DataRow(TargetingActionType.Medical, MapSeenLight.Unseen, false, 0)]
    public void Attack_LightOnTheTarget_SuggestsTheTableRowsTV(TargetingActionType type, MapSeenLight light, bool blind, int expected)
    {
        var modifier = LightRules.Attack(type, light, blind);

        Assert.AreEqual(expected, modifier.Value);
        Assert.AreEqual(expected != 0, modifier.Reason != null);
    }

    [TestMethod]
    [DataRow(SkillSight.UsesSight, LightLevel.Bright, 0, false)]
    [DataRow(SkillSight.UsesSight, LightLevel.Dim, -2, false)]
    [DataRow(SkillSight.UsesSight, LightLevel.Dark, -4, false)]
    [DataRow(SkillSight.FineVisualWork, LightLevel.Bright, 0, false)]
    [DataRow(SkillSight.FineVisualWork, LightLevel.Dim, -1, false)]
    [DataRow(SkillSight.FineVisualWork, LightLevel.Dark, -4, false)]
    [DataRow(SkillSight.Reading, LightLevel.Dim, -1, false)]
    [DataRow(SkillSight.Reading, LightLevel.Dark, -4, true)]
    [DataRow(SkillSight.Stealth, LightLevel.Bright, 0, false)]
    [DataRow(SkillSight.Stealth, LightLevel.Dim, 1, false)]
    [DataRow(SkillSight.Stealth, LightLevel.Dark, 2, false)]
    [DataRow(SkillSight.NotAffected, LightLevel.Dark, 0, false)]
    public void ForCheck_SightSettingAndLight_SuggestsTheTableRowsAS(SkillSight sight, LightLevel level, int expected, bool cantRead)
    {
        var light = new MapCheckLight { Known = true, AtActor = level, ActorSeesIn = level };

        var suggestion = LightRules.ForCheck(sight, light, carriesLight: false);

        Assert.AreEqual(expected, suggestion.Modifier.Value);
        Assert.AreEqual(cantRead, suggestion.CantRead != null);
    }

    [TestMethod]
    [DataRow(LightLevel.Bright)]
    [DataRow(LightLevel.Dim)]
    [DataRow(LightLevel.Dark)]
    public void ForCheck_StealthCarryingALitLight_MinusTwoWhateverTheLight(LightLevel level)
    {
        var suggestion = LightRules.ForCheck(SkillSight.Stealth, new MapCheckLight { Known = true, AtActor = level, ActorSeesIn = level }, carriesLight: true);

        Assert.AreEqual(-2, suggestion.Modifier.Value);
        Assert.AreEqual("carrying a lit light", suggestion.Modifier.Reason);
    }

    [TestMethod]
    public void ForCheck_NoMap_OnlyACarriedLightCounts()
    {
        Assert.AreEqual(-2, LightRules.ForCheck(SkillSight.Stealth, MapCheckLight.Unknown, carriesLight: true).Modifier.Value);
        Assert.AreEqual(0, LightRules.ForCheck(SkillSight.Stealth, MapCheckLight.Unknown, carriesLight: false).Modifier.Value);
        Assert.AreEqual(0, LightRules.ForCheck(SkillSight.UsesSight, MapCheckLight.Unknown, carriesLight: false).Modifier.Value);
        Assert.IsNull(LightRules.ForCheck(SkillSight.Reading, MapCheckLight.Unknown, carriesLight: false).CantRead);
    }

    [TestMethod]
    public void ForCheck_NoticingATarget_TheLightOnItPlusItsRange()
    {
        var here = new MapCheckLight { Known = true, AtActor = LightLevel.Dark, ActorSeesIn = LightLevel.Dark, TargetName = "Guard" };

        var dim = LightRules.ForCheck(SkillSight.UsesSight, here with { Target = MapSeenLight.Dim, NoticingRange = -2, TargetMeters = 104 }, false);
        var bright = LightRules.ForCheck(SkillSight.UsesSight, here with { Target = MapSeenLight.Bright, NoticingRange = -1, TargetMeters = 60 }, false);
        var unseen = LightRules.ForCheck(SkillSight.UsesSight, here with { Target = MapSeenLight.Unseen, NoticingRange = -3 }, false);

        Assert.AreEqual(-4, dim.Modifier.Value, "dim -2 and the range -2");
        Assert.AreEqual("dim light on Guard, 104 m away", dim.Modifier.Reason);
        Assert.AreEqual(-1, bright.Modifier.Value, "in bright light only the range");
        Assert.AreEqual(-4, unseen.Modifier.Value, "unseen: sound and touch only, no range by sight");
        StringAssert.Contains(unseen.Modifier.Reason, "can't see Guard");
    }

    [TestMethod]
    [DataRow("awareness", "Awareness", SkillCategory.Standard, SkillSight.UsesSight)]
    [DataRow("dodge", "Dodge", SkillCategory.Standard, SkillSight.NotAffected)]
    [DataRow("hiding", "Hiding", SkillCategory.Movement, SkillSight.Stealth)]
    [DataRow("silent-movement", "Silent movement", SkillCategory.Movement, SkillSight.Stealth)]
    [DataRow("lockpick", "Lockpick", SkillCategory.Other, SkillSight.FineVisualWork)]
    [DataRow("first-aid", "First aid", SkillCategory.Medical, SkillSight.FineVisualWork)]
    [DataRow("medical-surgeon", "Medical (surgeon)", SkillCategory.Other, SkillSight.FineVisualWork)]
    [DataRow("forgery", "Forgery", SkillCategory.Crafting, SkillSight.FineVisualWork)]
    [DataRow("reading-already-speak", "Reading (already speak)", SkillCategory.Knowledge, SkillSight.Reading)]
    [DataRow("writing-already-read", "Writing (already read)", SkillCategory.Knowledge, SkillSight.Reading)]
    [DataRow("archery", "Archery", SkillCategory.Combat, SkillSight.UsesSight)]
    [DataRow("tracking", "Tracking", SkillCategory.Other, SkillSight.UsesSight)]
    [DataRow("conning", "Conning", SkillCategory.Social, SkillSight.NotAffected)]
    [DataRow("fire-bolt", "Fire Bolt", SkillCategory.Spell, SkillSight.NotAffected)]
    public void SkillSightDefaults_ExistingSkills_GetTheirSetting(string id, string name, SkillCategory category, SkillSight expected) =>
        Assert.AreEqual(expected, SkillSightDefaults.For(id, name, category));

    [TestMethod]
    public void Effective_CombatSkill_AlwaysUsesSight()
    {
        Assert.AreEqual(SkillSight.UsesSight, SkillSightRules.Effective(SkillSight.NotAffected, SkillCategory.Combat));
        Assert.AreEqual(SkillSight.Stealth, SkillSightRules.Effective(SkillSight.Stealth, SkillCategory.Movement));
    }

    // ----- The light a viewer sees a target in (pure) -----

    private static readonly MapPoint Eye = new(0, 0);
    private static readonly MapFootprint Target = new(new MapPoint(6, 0));

    [TestMethod]
    public void LightOn_LightAndSenses_TheLightTheViewerSeesItIn()
    {
        var bright = new MapLightField(1, [], []);
        var dim = new MapLightField(0.5, [], []);
        var dark = new MapLightField(0, [], []);
        var lowLight = new MapSenses(true, 0, 0, false, false, false);
        var darkvision = new MapSenses(false, 18, 0, false, false, false);

        Assert.AreEqual(MapSeenLight.Bright, MapVision.LightOn(Eye, Target, [], bright, MapSenses.None, MapSighting.Seen));
        Assert.AreEqual(MapSeenLight.Dim, MapVision.LightOn(Eye, Target, [], dim, MapSenses.None, MapSighting.Seen));
        Assert.AreEqual(MapSeenLight.Bright, MapVision.LightOn(Eye, Target, [], dim, lowLight, MapSighting.Seen), "low-light vision: dim counts as bright");
        Assert.AreEqual(MapSeenLight.Dim, MapVision.LightOn(Eye, Target, [], dark, darkvision, MapSighting.Seen), "darkvision: dark counts as dim");
        Assert.AreEqual(MapSeenLight.Dim, MapVision.LightOn(Eye, Target, [], dark, MapSenses.None, MapSighting.Seen), "seen in the dark (thermal sight): dim");
        Assert.AreEqual(MapSeenLight.Unseen, MapVision.LightOn(Eye, Target, [], bright, MapSenses.None, MapSighting.Sensed), "only sensed: unseen for the rules");
        Assert.AreEqual(MapSeenLight.Unseen, MapVision.LightOn(Eye, Target, [], bright, MapSenses.None, MapSighting.Unseen));
    }

    // ----- Defense against an unseen attacker; the light in the resolution (pure) -----

    [TestMethod]
    public void AgainstUnseenAttacker_ActiveDefenses_OnlyPassive()
    {
        InitServices(seedData: false);
        var character = Portal<CharacterEdit>().Create(Gm);
        var options = DefenseOptions.For(character, [], []);
        Assert.IsTrue(options.GetAvailable(TargetingActionType.MeleeAttack).Contains(DefenseType.Dodge), "a character who can pay may dodge");

        var unseen = options.AgainstUnseenAttacker();

        CollectionAssert.AreEqual(new[] { DefenseType.Passive }, unseen.GetAvailable(TargetingActionType.MeleeAttack).ToArray());
        CollectionAssert.AreEqual(new[] { DefenseType.Passive }, unseen.GetAvailable(TargetingActionType.RangedAttack).ToArray());
        Assert.AreEqual(DefenseOptions.UnseenAttackerReason,
            unseen.Validate(new DefenseChoices { DefenseType = DefenseType.Dodge }, TargetingActionType.MeleeAttack));
        Assert.IsNull(unseen.Validate(new DefenseChoices { DefenseType = DefenseType.Passive, LightTV = 2 }, TargetingActionType.MeleeAttack));
        Assert.IsFalse(options.AttackerUnseen, "the options it came from are unchanged");
    }

    [TestMethod]
    public void ResolveMeleeAttack_UnseenTargetLightTV_RaisesTheTVByTwo()
    {
        var attack = new TargetingAttackerData { ActionType = TargetingActionType.MeleeAttack, SkillAS = 10, WeaponDamageClass = 1 };
        var seen = new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 6 };
        var unseen = new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 6, LightTV = 2 };

        var plain = TargetingResolver.ResolveMeleeAttack(attack, seen, DeterministicDiceRoller.WithFixed4dFPlus(0));
        var dark = TargetingResolver.ResolveMeleeAttack(attack, unseen, DeterministicDiceRoller.WithFixed4dFPlus(0));

        Assert.AreEqual(plain.DefenderTV + 2, dark.DefenderTV);
        StringAssert.Contains(dark.DefenseBreakdown, "+ 2 (light)");
    }

    [TestMethod]
    public void ResolveRangedAttack_DimLightAndHalfCover_TheyStack()
    {
        var attack = new TargetingAttackerData
        {
            ActionType = TargetingActionType.RangedAttack, SkillAS = 10, WeaponDamageClass = 1, Range = RangeCategory.Short,
            FireMode = FireMode.Single, CurrentLoadedAmmo = 1
        };
        var open = new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 6 };
        var both = new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 6, Cover = CoverType.Half, LightTV = 1 };

        var plain = TargetingResolver.ResolveRangedAttack(attack, open, DeterministicDiceRoller.WithFixed4dFPlus(0));
        var stacked = TargetingResolver.ResolveRangedAttack(attack, both, DeterministicDiceRoller.WithFixed4dFPlus(0));

        Assert.AreEqual(plain.DefenderTV + 2, stacked.DefenderTV, "half cover +1 and dim light +1");
        StringAssert.Contains(stacked.DefenseBreakdown, "(Half cover)");
        StringAssert.Contains(stacked.DefenseBreakdown, "+ 1 (light)");
    }

    [TestMethod]
    public void SuggestedLight_FiredBlind_FourRangedTwoMelee()
    {
        var spot = new MapPoint(4, 4);
        var ranged = new TargetingAttackerData { ActionType = TargetingActionType.RangedAttack }.AimedBlindAt(spot);
        var melee = new TargetingAttackerData { ActionType = TargetingActionType.MeleeAttack }.AimedBlindAt(spot);

        Assert.IsTrue(ranged.FiredBlind);
        Assert.AreEqual(4, MapTargeting.DefenderLightTV(ranged));
        Assert.AreEqual(2, MapTargeting.DefenderLightTV(melee));
        Assert.AreEqual(spot, ranged.With(new AttackChoices { APBoost = 1 }).BlindSpot, "the panel's edits keep the spot");
        Assert.AreEqual(0, MapTargeting.DefenderLightTV(new TargetingAttackerData { ActionType = TargetingActionType.RangedAttack }), "no map: none");
    }

    // ----- Map facts: the light on the target as the attacker sees it -----

    [TestMethod]
    public async Task GetFactsAsync_TargetInDimLight_RangedSuggestsPlusOne()
    {
        var w = await SetupAsync(ambient: 0.5);
        SignIn(Alice, Roles.Player);

        var facts = await Queries.GetFactsAsync(w.TableId, w.AlicePc, w.Guard);

        Assert.AreEqual(MapSeenLight.Dim, facts.TargetLight);
        Assert.AreEqual(LightLevel.Dim, facts.TargetLightLevel);
        Assert.AreEqual(LightLevel.Dim, facts.AttackerLightLevel);
        StringAssert.Contains(facts.Describe(), "dim light");
        var ranged = new TargetingAttackerData { ActionType = TargetingActionType.RangedAttack }.WithMap(facts, null, null);
        var melee = new TargetingAttackerData { ActionType = TargetingActionType.MeleeAttack }.WithMap(facts, null, null);
        Assert.AreEqual(new LightModifier(1, "dim light on the target"), MapTargeting.SuggestedLight(ranged));
        Assert.AreEqual(0, MapTargeting.DefenderLightTV(melee), "melee in dim light: none");
    }

    [TestMethod]
    public async Task GetFactsAsync_BrightLight_NoLightModifier()
    {
        var w = await SetupAsync(ambient: 1);

        var facts = await Queries.GetFactsAsync(w.TableId, w.AlicePc, w.Guard);

        Assert.AreEqual(MapSeenLight.Bright, facts.TargetLight);
        Assert.AreEqual(0, MapTargeting.DefenderLightTV(new TargetingAttackerData { ActionType = TargetingActionType.RangedAttack, Map = facts }));
    }

    [TestMethod]
    public async Task GetFactsAsync_LowLightVisionInDimLight_CountsAsBright()
    {
        var w = await SetupAsync(ambient: 0.5);
        await EffectAsync(w, w.AlicePc, new EffectVisionDto { LowLight = true });

        var facts = await Queries.GetFactsAsync(w.TableId, w.AlicePc, w.Guard);

        Assert.AreEqual(MapSeenLight.Bright, facts.TargetLight);
    }

    [TestMethod]
    public async Task GetFactsAsync_GuardOnlySensedInTheDark_UnseenMeleePlusTwoRangedPlusFour()
    {
        var w = await SetupAsync(ambient: 0, guardX: 3.5);
        SignIn(Alice, Roles.Player);

        var facts = await Queries.GetFactsAsync(w.TableId, w.AlicePc, w.Guard);

        Assert.IsTrue(facts.CanSee, "she is shown him (she senses him)");
        Assert.AreEqual(MapSeenLight.Unseen, facts.TargetLight, "only sensed: unseen for the rules (Questions #3)");
        Assert.IsTrue(facts.TargetUnseen);
        Assert.AreEqual(2, MapTargeting.DefenderLightTV(new TargetingAttackerData { ActionType = TargetingActionType.MeleeAttack, Map = facts }));
        Assert.AreEqual(4, MapTargeting.DefenderLightTV(new TargetingAttackerData { ActionType = TargetingActionType.RangedAttack, Map = facts }));
        Assert.IsNull(MapTargeting.Refusal(TargetingActionType.MeleeAttack, facts, "Guard"), "a sensed target can be struck");
    }

    [TestMethod]
    public async Task GetFactsAsync_GuardUnseenInTheDark_RefusedWithFiringBlindOffered()
    {
        var w = await SetupAsync(ambient: 0);
        SignIn(Alice, Roles.Player);

        var facts = await Queries.GetFactsAsync(w.TableId, w.AlicePc, w.Guard);

        Assert.IsFalse(facts.CanSee);
        Assert.AreEqual(MapSeenLight.Unseen, facts.TargetLight);
        StringAssert.Contains(MapTargeting.Refusal(TargetingActionType.RangedAttack, facts, "Guard"), "fire blind at a spot");
    }

    [TestMethod]
    public async Task LastSeenSpotAsync_GuardLostInTheDark_WhereSheLastSawHim()
    {
        var w = await SetupAsync(ambient: 1);
        SignIn(Alice, Roles.Player);
        Assert.IsNull(await Queries.LastSeenSpotAsync(w.TableId, w.AlicePc, w.Guard), "seen now: no marker");

        SignInAsGm();
        await SetAmbientAsync(w, 0);
        SignIn(Alice, Roles.Player);
        var spot = await Queries.LastSeenSpotAsync(w.TableId, w.AlicePc, w.Guard);

        Assert.AreEqual(new MapPoint(5.5, 5.5), spot);
    }

    // ----- Firing blind -----

    [TestMethod]
    public async Task PlanBlindAttackAsync_SpotOnTheGuard_HeIsTheTarget()
    {
        // The GM (who sees every token) is told who is there; a player isn't (review round 1, below)
        var w = await SetupAsync(ambient: 0);

        var blind = await Queries.PlanBlindAttackAsync(w.TableId, w.AlicePc, new MapPoint(5.6, 5.4));

        Assert.IsTrue(blind.Known);
        Assert.IsNull(blind.Refusal);
        Assert.AreEqual(w.Guard, blind.TargetCharacterId);
        Assert.AreEqual("Guard", blind.TargetName);
        Assert.AreEqual(MapSeenLight.Unseen, blind.Facts.TargetLight);
        Assert.AreEqual(MapRange.RangeValue(blind.Facts.Meters), blind.Facts.RangeValue);
    }

    [TestMethod]
    public async Task PlanBlindAttackAsync_NothingAtTheSpot_NoTarget()
    {
        var w = await SetupAsync(ambient: 0);

        var blind = await Queries.PlanBlindAttackAsync(w.TableId, w.AlicePc, new MapPoint(9.5, 5.5));

        Assert.IsTrue(blind.Known);
        Assert.IsNull(blind.TargetCharacterId);
    }

    [TestMethod]
    public async Task PlanBlindAttackAsync_WallInTheWayOrOffTheMap_Refused()
    {
        var w = await SetupAsync(ambient: 0);
        await AddWallAsync(w, 4, 0, 4, 10);

        var behind = await Queries.PlanBlindAttackAsync(w.TableId, w.AlicePc, new MapPoint(5.5, 5.5));
        var off = await Queries.PlanBlindAttackAsync(w.TableId, w.AlicePc, new MapPoint(50, 5));

        StringAssert.Contains(behind.Refusal, "A wall is in the way");
        StringAssert.Contains(off.Refusal, "isn't on the map");
    }

    [TestMethod]
    public async Task AimBlind_SpotOutOfMeleeReach_RefusedAsAnyAttack()
    {
        var w = await SetupAsync(ambient: 0);
        var alia = await FetchAsync(w.AlicePc);
        var options = AttackOptions.ForCharacter(alia, [], []);

        var blind = await Queries.PlanBlindAttackAsync(w.TableId, w.AlicePc, new MapPoint(5.5, 5.5));
        var attack = options.AimBlind(options.BuildMelee(), blind, new MapPoint(5.5, 5.5));

        Assert.IsTrue(attack.FiredBlind);
        Assert.IsTrue(attack.IsRefusedByMap);
        StringAssert.Contains(attack.MapRefusal, "out of reach");
    }

    [TestMethod]
    public async Task FireBlindMissAsync_NothingThere_PaidLoggedAndTheGmIsTold()
    {
        var w = await SetupAsync(ambient: 0);
        var spot = new MapPoint(3.5, 5.5);
        var blind = await Queries.PlanBlindAttackAsync(w.TableId, w.AlicePc, spot);
        Assert.IsNull(blind.TargetCharacterId);
        var alia = await FetchAsync(w.AlicePc);
        var options = AttackOptions.ForCharacter(alia, [], []);
        var attack = options.AimBlind(options.BuildMelee(), blind, spot);
        Assert.IsFalse(attack.IsRefusedByMap);
        var logged = new List<string>();
        using var _ = Services!.GetRequiredService<IActivityLogService>().Subscribe(w.TableId, m => logged.Add(m.Message));

        SignIn(Alice, Roles.Player);
        var result = await Services!.GetRequiredService<TargetedExchange>()
            .FireBlindMissAsync(w.TableId, w.AlicePc, "Alia", attack, MapQueries.SpotText(spot));

        SignInAsGm();
        Assert.IsTrue(result.Done, result.Message);
        StringAssert.StartsWith(result.Message, "Alia strikes blind");
        StringAssert.EndsWith(result.Message, "and hits nothing.");
        var after = await FetchAsync(w.AlicePc);
        Assert.AreEqual(5, after.ActionPoints.Available, "the attack was made: 1 AP");
        Assert.AreEqual(9, after.Fatigue.Value, "and 1 FAT");
        Assert.IsTrue(logged.Contains(result.Message!), "the table's log has it");
        var notice = Services!.GetRequiredService<TriggerPromptQueue>().GetPending(w.TableId).Single();
        Assert.IsTrue(notice.IsNotice);
        StringAssert.Contains(notice.Summary, "at (3.5, 5.5): nothing is there");
    }

    // ----- Defending against an attacker the defender doesn't see -----

    [TestMethod]
    public async Task AttackerUnseenAsync_GuardInTheDark_PassiveOnlyForHer()
    {
        var w = await SetupAsync(ambient: 0);

        Assert.IsTrue(await Queries.AttackerUnseenAsync(w.TableId, w.AlicePc, w.Guard));

        await SetAmbientAsync(w, 1);
        Assert.IsFalse(await Queries.AttackerUnseenAsync(w.TableId, w.AlicePc, w.Guard), "in the light she sees him");
    }

    [TestMethod]
    public async Task AttackerUnseenAsync_SharedVisionBorinSeesHim_StillHerOwnSight()
    {
        var w = await SetupAsync(ambient: 0);
        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.BobPc, 12.5, 5.5);
        await EffectAsync(w, w.BobPc, new EffectVisionDto { DarkvisionMeters = 18 });
        await SceneDal.SetVisionModeAsync(w.SceneId, SceneVisionMode.Shared);

        SignIn(Alice, Roles.Player);
        var facts = await Queries.GetFactsAsync(w.TableId, w.AlicePc, w.Guard);
        var unseen = await Queries.AttackerUnseenAsync(w.TableId, w.AlicePc, w.Guard);

        Assert.IsTrue(facts.CanSee, "the party (Borin's darkvision) shows her the guard");
        Assert.IsTrue(unseen, "but she defends as her own sight allows (Questions #4)");
    }

    // ----- Skill checks: the light at the character, noticing at range -----

    [TestMethod]
    public async Task GetCheckLightAsync_DarkAndDarkvision_TheLightSheSeesIn()
    {
        var w = await SetupAsync(ambient: 0);
        SignIn(Alice, Roles.Player);
        var dark = await Queries.GetCheckLightAsync(w.TableId, w.AlicePc);
        SignInAsGm();
        await EffectAsync(w, w.AlicePc, new EffectVisionDto { DarkvisionMeters = 18 });
        SignIn(Alice, Roles.Player);
        var darkvision = await Queries.GetCheckLightAsync(w.TableId, w.AlicePc);

        Assert.AreEqual((true, LightLevel.Dark, LightLevel.Dark), (dark.Known, dark.AtActor, dark.ActorSeesIn));
        Assert.AreEqual(-4, LightRules.ForCheck(SkillSight.UsesSight, dark, false).Modifier.Value, "Use Skill in the dark suggests -4");
        Assert.AreEqual(2, LightRules.ForCheck(SkillSight.Stealth, dark, false).Modifier.Value);
        Assert.AreEqual((LightLevel.Dark, LightLevel.Dim), (darkvision.AtActor, darkvision.ActorSeesIn), "darkvision: dark counts as dim for her, not for others");
        Assert.AreEqual(-1, LightRules.ForCheck(SkillSight.FineVisualWork, darkvision, false).Modifier.Value);
        Assert.IsNull(LightRules.ForCheck(SkillSight.Reading, darkvision, false).CantRead, "she can read by darkvision");
    }

    [TestMethod]
    public async Task GetCheckLightAsync_NoticingAFarGuard_RangeModifierHalvedWhenHeMoved()
    {
        var w = await SetupAsync(ambient: 1, guardX: 72.5, width: 100);

        var still = await Queries.GetCheckLightAsync(w.TableId, w.AlicePc, w.Guard, "Guard");
        await SceneDal.SetRoundMovementAsync(w.GuardToken, 3, TokenRoundSprint.None);
        var moved = await Queries.GetCheckLightAsync(w.TableId, w.AlicePc, w.Guard, "Guard");

        Assert.AreEqual(MapSeenLight.Bright, still.Target);
        Assert.AreEqual(104, Math.Round(still.TargetMeters!.Value), "edge to edge");
        Assert.AreEqual(-2, still.NoticingRange, "104 m: two doublings past 25 m");
        Assert.AreEqual(-1, moved.NoticingRange, "he moved this round: half, toward 0");
        var suggestion = LightRules.ForCheck(SkillSight.UsesSight, still, false);
        Assert.AreEqual(new LightModifier(-2, "104 m away"), suggestion.Modifier);
    }

    [TestMethod]
    public async Task GetCheckLightAsync_NoticingThroughBinoculars_OnlyFacingHim()
    {
        var w = await SetupAsync(ambient: 1, guardX: 72.5, width: 100);
        await EffectAsync(w, w.AlicePc, new EffectVisionDto { FarSightMagnification = 7, FarSightAngle = 30, FarSightFogReach = 1.5 });
        await SceneDal.TurnTokenAsync(w.AliceToken, 0);
        var away = await Queries.GetCheckLightAsync(w.TableId, w.AlicePc, w.Guard, "Guard");

        await SceneDal.TurnTokenAsync(w.AliceToken, 90);
        var toward = await Queries.GetCheckLightAsync(w.TableId, w.AlicePc, w.Guard, "Guard");

        Assert.AreEqual(-2, away.NoticingRange, "facing north: the binoculars look elsewhere");
        Assert.AreEqual(0, toward.NoticingRange, "facing him: 104 m / 7 is under 50 m");
    }

    [TestMethod]
    public async Task GetCheckLightAsync_PlayerNamesAGuardSheDoesntSee_UnseenAndNoDistance()
    {
        var w = await SetupAsync(ambient: 0);
        SignIn(Alice, Roles.Player);

        var light = await Queries.GetCheckLightAsync(w.TableId, w.AlicePc, w.Guard, "Guard");

        Assert.AreEqual(MapSeenLight.Unseen, light.Target);
        Assert.IsNull(light.TargetMeters, "nothing about where he is");
        Assert.AreEqual(-4, LightRules.ForCheck(SkillSight.UsesSight, light, false).Modifier.Value);
    }

    [TestMethod]
    public async Task Stealth_CarryingALitTorch_MinusTwoInTheDark()
    {
        var w = await SetupAsync(ambient: 0);
        await EffectAsync(w, w.AlicePc, null, Torchlight);
        var alia = await FetchAsync(w.AlicePc);

        var light = await Queries.GetCheckLightAsync(w.TableId, w.AlicePc);
        var suggestion = LightRules.ForCheck(SkillSight.Stealth, light, EffectLights.On(alia).Count > 0);

        Assert.AreEqual(LightLevel.Bright, light.AtActor, "her own torch lights her");
        Assert.AreEqual(new LightModifier(-2, "carrying a lit light"), suggestion.Modifier);
    }

    [TestMethod]
    public async Task SkillCheckContext_SeededDefinitions_CarryTheSightSetting()
    {
        var w = await SetupAsync(ambient: 0);
        var alia = await FetchAsync(w.AlicePc);

        var awareness = SkillCheckContext.ForAnyone(alia, "Awareness", "ITT");
        var focus = SkillCheckContext.ForAnyone(alia, "Focus", "WIL");

        Assert.AreEqual(SkillSight.UsesSight, awareness.Sight);
        Assert.AreEqual(SkillSight.NotAffected, focus.Sight);
    }

    [TestMethod]
    public async Task UseSkill_LightModifier_InTheRollAndTheLog()
    {
        var w = await SetupAsync(ambient: 0);
        var alia = await FetchAsync(w.AlicePc);
        var awareness = SkillCheckContext.ForAnyone(alia, "Awareness", "ITT");
        var combat = Services!.GetRequiredService<CombatService>();

        var outcome = combat.UseSkill(alia, awareness, 8, ActionCost.For(ActionCostType.OneAPOneFat), 0, new LightModifier(-4, "dark"));

        Assert.AreEqual(awareness.AbilityScore - 4, outcome.Roll!.Value.AbilityScore);
        StringAssert.Contains(outcome.Describe("Alia"), "Awareness (-4 AS (dark)) AS");
    }

    // ----- NPC agents -----

    [TestMethod]
    public async Task GetSurroundings_DimLightAndSensed_ReportsTheLight()
    {
        var w = await SetupAsync(ambient: 0.5);
        SignInAsAgent(w.TableId);
        var dim = await Actions.GetSurroundingsAsync(w.TableId, w.Guard);

        SignInAsGm();
        await SetAmbientAsync(w, 0);
        await SceneDal.MoveTokenAsync(w.AliceToken, 4.5, 5.5);
        SignInAsAgent(w.TableId);
        var dark = await Actions.GetSurroundingsAsync(w.TableId, w.Guard);

        Assert.AreEqual("Dim", dim.LightHere);
        Assert.AreEqual("Dim", dim.Sees.Single(s => s.CharacterId == w.AlicePc).Light);
        Assert.AreEqual(0, dim.Sees.Single(s => s.CharacterId == w.AlicePc).NoticingModifier);
        var sensed = dark.Sees.Single(s => s.CharacterId == w.AlicePc);
        Assert.IsTrue(sensed.OnlySensed);
        Assert.AreEqual("Unseen", sensed.Light);
        Assert.AreEqual(("Dark", "Dark"), (dark.LightHere, dark.SeesInHere));
    }

    [TestMethod]
    public async Task AgentAttack_TargetOnlySensed_ProposedAtPlusTwo()
    {
        var w = await SetupAsync(ambient: 0, guardX: 3.5);
        SignInAsAgent(w.TableId);

        var attack = Actions.AttackAsync(w.TableId, w.Guard, w.AlicePc, null, null);
        var proposal = await WaitForProposalAsync(w.TableId);
        Queue.Reject(proposal.Id);
        await attack;

        StringAssert.Contains(proposal.Summary, "+2 TV (can't see the target)");
    }

    [TestMethod]
    public async Task AgentAttack_TargetNotSeenAtAll_RefusedWithWhereItLastSawHer()
    {
        var w = await SetupAsync(ambient: 1);
        await GiveBowAsync(w.Guard);
        SignInAsAgent(w.TableId);
        await Actions.GetSurroundingsAsync(w.TableId, w.Guard);
        SignInAsGm();
        await SetAmbientAsync(w, 0);
        SignInAsAgent(w.TableId);

        var ex = await Assert.ThrowsAsync<AgentActionException>(() => Actions.AttackAsync(w.TableId, w.Guard, w.AlicePc, "Straight bow", null));

        StringAssert.Contains(ex.Message, "fire blind at a spot instead");
        StringAssert.Contains(ex.Message, "it last saw Alia at (2.5, 5.5)");
        Assert.AreEqual(0, Queue.GetPending(w.TableId).Count);
    }

    [TestMethod]
    public async Task AgentAttack_FireBlindAtAnEmptySpot_MissesAndTheGmIsTold()
    {
        var w = await SetupAsync(ambient: 0);
        SignInAsAgent(w.TableId);

        var attack = Actions.AttackAsync(w.TableId, w.Guard, 0, null, null, default, new MapPoint(6.5, 5.5));
        var proposal = await WaitForProposalAsync(w.TableId);
        Assert.IsTrue(Queue.Approve(proposal.Id));
        var result = await attack;

        SignInAsGm();
        StringAssert.Contains(proposal.Summary, "strikes blind at (6.5, 5.5)");
        StringAssert.Contains(proposal.Summary, "nothing is there: it will miss");
        Assert.AreEqual(nameof(AgentActionOutcome.Done), result.Outcome, result.Message);
        StringAssert.Contains(result.Message, "and hits nothing. (Nothing was at (6.5, 5.5).)");
        Assert.AreEqual(5, (await FetchAsync(w.Guard)).ActionPoints.Available);
        Assert.IsTrue(Services!.GetRequiredService<TriggerPromptQueue>().GetPending(w.TableId).Any(p => p.IsNotice && p.Summary.Contains("nothing is there")));
    }

    [TestMethod]
    public async Task AgentAttack_FireBlindAtHerSpot_TheExchangeStartsAgainstHerAtPlusTwo()
    {
        var w = await SetupAsync(ambient: 0, guardX: 3.5);
        SignInAsAgent(w.TableId);

        var attack = Actions.AttackAsync(w.TableId, w.Guard, 0, null, null, default, new MapPoint(2.5, 5.5));
        var proposal = await WaitForProposalAsync(w.TableId);
        Queue.Reject(proposal.Id);
        await attack;

        StringAssert.Contains(proposal.Summary, "Alia is there");
        StringAssert.Contains(proposal.Summary, "+2 TV (striking blind at a spot)");
    }

    [TestMethod]
    public async Task AgentDefend_AttackerUnseen_OnlyPassive()
    {
        var w = await SetupAsync(ambient: 0);
        var (interaction, _) = await Services!.GetRequiredService<ITargetingInteractionManager>().StartInteractionAsync(
            w.TableId, w.AlicePc, "Alia", w.Guard, "Guard",
            new TargetingAttackerData { ActionType = TargetingActionType.RangedAttack, AttackerCharacterId = w.AlicePc }.AimedBlindAt(new MapPoint(5.5, 5.5)));
        SignInAsAgent(w.TableId);

        var defenses = await Actions.GetDefensesAsync(w.TableId, interaction.InteractionId);
        var light = await Actions.GetSuggestedLightAsync(w.TableId, interaction.InteractionId);

        CollectionAssert.AreEqual(new[] { DefenseType.Passive }, defenses.ToArray());
        Assert.AreEqual(4, light, "a shot fired blind: +4 TV");
    }

    [TestMethod]
    public async Task AgentUseSkill_AwarenessInTheDark_TheProposalSaysMinusFour()
    {
        var w = await SetupAsync(ambient: 0);
        SignInAsAgent(w.TableId);

        var check = Actions.UseSkillAsync(w.TableId, w.Guard, "Awareness", null, 8, ActionCostType.OneAPOneFat, 0, 0);
        var proposal = await WaitForProposalAsync(w.TableId);
        Queue.Reject(proposal.Id);
        await check;

        StringAssert.Contains(proposal.Summary, "-4 AS (dark)");
    }

    [TestMethod]
    public async Task AgentUseSkill_NoticingAFarGuardInDimLight_LightAndRange()
    {
        var w = await SetupAsync(ambient: 0.5, guardX: 72.5, width: 100);
        SignInAsAgent(w.TableId);

        var check = Actions.UseSkillAsync(w.TableId, w.Guard, "Awareness", null, 8, ActionCostType.OneAPOneFat, 0, 0, default, w.AlicePc);
        var proposal = await WaitForProposalAsync(w.TableId);
        Queue.Reject(proposal.Id);
        await check;

        StringAssert.Contains(proposal.Summary, "-4 AS (dim light on Alia, 104 m away)");
    }

    // ----- Review round 1 -----

    [TestMethod]
    public async Task SkillDefinitionEdit_NewSkill_SightFollowsItsCategoryUntilTheGmPicksAndRoundTrips()
    {
        InitServices(seedData: false);
        var portal = Portal<SkillDefinitionEdit>();

        var skill = await portal.CreateAsync();
        skill.Id = "test-forging";
        skill.Name = "Forging";
        skill.PrimaryAttribute = "STR";
        skill.Category = SkillCategory.Crafting;
        Assert.AreEqual(SkillSight.FineVisualWork, skill.Sight, "a new crafting skill: fine visual work");
        skill.Category = SkillCategory.Combat;
        Assert.AreEqual(SkillSight.UsesSight, skill.Sight, "it follows the category until the GM picks one");
        skill.Sight = SkillSight.Stealth;
        skill.Category = SkillCategory.Movement;
        Assert.AreEqual(SkillSight.Stealth, skill.Sight, "the GM's pick stays");
        skill = await skill.SaveAsync();

        var stored = await Services!.GetRequiredService<ISkillDal>().GetSkillAsync("test-forging");
        Assert.AreEqual(SkillSight.Stealth, stored!.Sight, "saved");
        var fetched = await portal.FetchAsync("test-forging");
        Assert.AreEqual(SkillSight.Stealth, fetched.Sight, "fetched");
        fetched.Sight = SkillSight.Reading;
        fetched = await fetched.SaveAsync();
        Assert.AreEqual(SkillSight.Reading, (await Services!.GetRequiredService<ISkillDal>().GetSkillAsync("test-forging"))!.Sight, "changed and saved again");
    }

    [TestMethod]
    public void Apply_NewSkillFromAnImport_GetsTheDefaultSight()
    {
        var skill = SkillSightDefaults.Apply(new Skill { Id = "lockpick", Name = "Lockpick", Category = SkillCategory.Other });

        Assert.AreEqual(SkillSight.FineVisualWork, skill.Sight);
    }

    [TestMethod]
    public async Task For_CharacterAndSkill_TheDefinitionsSettingWinsOverTheDefault()
    {
        var w = await SetupAsync(ambient: 1);
        var dal = Services!.GetRequiredService<ISkillDal>();
        var awareness = await dal.GetSkillAsync("awareness");
        awareness!.Sight = SkillSight.NotAffected;
        await dal.SaveSkillAsync(awareness);
        var alia = await FetchAsync(w.AlicePc);
        var own = SkillLookup.Find(alia, "Awareness");
        Assert.IsNotNull(own, "she has Awareness");

        var picked = SkillCheckContext.For(alia, own);

        Assert.AreEqual(SkillSight.NotAffected, picked.Sight, "the GM's setting on the definition, as Use Skill's picker uses it");
        Assert.AreEqual(SkillSight.UsesSight, SkillCheckContext.For(own).Sight, "the default by id alone");
        Assert.AreEqual(SkillSight.NotAffected, SkillCheckContext.Find(alia, "Awareness")!.Sight, "as NPC agents and the tiles find it");
    }

    private async Task HideGuardAsync(World w)
    {
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var guard = await characterDal.GetCharacterAsync(w.Guard);
        guard.VisibleToPlayers = false;
        await characterDal.SaveCharacterAsync(guard);
    }

    [TestMethod]
    public async Task PlanBlindAttackAsync_PlayerFiresAtAHiddenNpc_IsNotToldWhoIsThere()
    {
        var w = await SetupAsync(ambient: 0);
        await HideGuardAsync(w);
        SignIn(Alice, Roles.Player);

        var blind = await Queries.PlanBlindAttackAsync(w.TableId, w.AlicePc, new MapPoint(5.5, 5.5));

        Assert.IsTrue(blind.Known);
        Assert.IsNull(blind.TargetCharacterId, "a player isn't told who is there");
        Assert.IsNull(blind.TargetName);
        SignInAsGm();
        Assert.AreEqual(w.Guard, (await Queries.PlanBlindAttackAsync(w.TableId, w.AlicePc, new MapPoint(5.5, 5.5))).TargetCharacterId, "the GM is");
    }

    [TestMethod]
    public async Task FireAsync_PlayerFiresBlindAtAHiddenNpc_TheExchangeStartsAgainstHim()
    {
        var w = await SetupAsync(ambient: 0);
        await HideGuardAsync(w);
        var alia = await FetchAsync(w.AlicePc);
        var options = AttackOptions.ForCharacter(alia, [], []);
        SignIn(Alice, Roles.Player);
        var spot = new MapPoint(3.5, 5.5);
        await SceneDal.MoveTokenAsync(w.GuardToken, 3.5, 5.5);
        var attack = options.AimBlind(options.BuildMelee(), await Queries.PlanBlindAttackAsync(w.TableId, w.AlicePc, spot), spot);

        var outcome = await Services!.GetRequiredService<BlindAttacks>().FireAsync(w.TableId, w.AlicePc, "Alia", attack, spot);

        Assert.IsNull(outcome.Refusal, outcome.Refusal);
        Assert.IsTrue(outcome.Started);
        Assert.AreEqual(w.Guard, outcome.Interaction!.DefenderId);
        Assert.IsTrue(outcome.Interaction.AttackerData.FiredBlind);
        Assert.AreEqual(2, MapTargeting.DefenderLightTV(outcome.Interaction.AttackerData), "struck blind: +2");
    }

    [TestMethod]
    public async Task FireAsync_SomeoneElsesCharacter_Refused()
    {
        var w = await SetupAsync(ambient: 0);
        var alia = await FetchAsync(w.AlicePc);
        var options = AttackOptions.ForCharacter(alia, [], []);
        var spot = new MapPoint(3.5, 5.5);
        var attack = options.AimBlind(options.BuildMelee(), await Queries.PlanBlindAttackAsync(w.TableId, w.AlicePc, spot), spot);
        SignIn(Bob, Roles.Player);

        await Assert.ThrowsAsync<Csla.Security.SecurityException>(() =>
            Services!.GetRequiredService<BlindAttacks>().FireAsync(w.TableId, w.AlicePc, "Alia", attack, spot));
    }

    [TestMethod]
    public async Task FireAsync_NobodyAtTheSpot_TheAttackMissesAndIsPaid()
    {
        var w = await SetupAsync(ambient: 0);
        var alia = await FetchAsync(w.AlicePc);
        var options = AttackOptions.ForCharacter(alia, [], []);
        var spot = new MapPoint(3.5, 5.5);
        var attack = options.AimBlind(options.BuildMelee(), await Queries.PlanBlindAttackAsync(w.TableId, w.AlicePc, spot), spot);
        SignIn(Alice, Roles.Player);

        var outcome = await Services!.GetRequiredService<BlindAttacks>().FireAsync(w.TableId, w.AlicePc, "Alia", attack, spot);

        SignInAsGm();
        Assert.IsTrue(outcome.Missed);
        StringAssert.EndsWith(outcome.Message, "and hits nothing.");
        Assert.AreEqual(5, (await FetchAsync(w.AlicePc)).ActionPoints.Available);
    }

    [TestMethod]
    public async Task AttackerUnseenAsync_HiddenNpcAttackerInTheDark_PassiveOnlyForThePlayer()
    {
        var w = await SetupAsync(ambient: 0);
        await HideGuardAsync(w);
        SignIn(Alice, Roles.Player);

        var dark = await Queries.AttackerUnseenAsync(w.TableId, w.AlicePc, w.Guard);
        SignInAsGm();
        await SetAmbientAsync(w, 1);
        SignIn(Alice, Roles.Player);
        var lit = await Queries.AttackerUnseenAsync(w.TableId, w.AlicePc, w.Guard);

        Assert.IsTrue(dark, "a hidden NPC in the dark: she can't see him, so passive only");
        Assert.IsFalse(lit, "in the light her own sight sees him, hidden from the players' screens or not");
    }

    [TestMethod]
    public async Task AgentAttack_FireBlindAtATokenNotAtTheTable_ProposedAgainstIt()
    {
        var w = await SetupAsync(ambient: 0, guardX: 3.5);
        var stranger = Portal<CharacterEdit>().Create(Gm);
        stranger.Name = "Stranger";
        stranger.IsNpc = true;
        var strangerId = (await stranger.SaveAsync()).Id;
        await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = w.SceneId, CharacterId = strangerId, Name = "Stranger", X = 4.5, Y = 5.5 });
        SignInAsAgent(w.TableId);

        var attack = Actions.AttackAsync(w.TableId, w.Guard, 0, null, null, default, new MapPoint(4.5, 5.5));
        var proposal = await WaitForProposalAsync(w.TableId);
        Queue.Reject(proposal.Id);
        await attack;

        StringAssert.Contains(proposal.Summary, "Stranger is there");
        Assert.AreEqual(strangerId, proposal.TargetId);
    }

    [TestMethod]
    public async Task AgentUseSkill_LightChangesBeforeApproval_RolledWithTheApprovedModifier()
    {
        var w = await SetupAsync(ambient: 0);
        SignInAsAgent(w.TableId);

        var check = Actions.UseSkillAsync(w.TableId, w.Guard, "Awareness", null, 8, ActionCostType.OneAPOneFat, 0, 0);
        var proposal = await WaitForProposalAsync(w.TableId);
        SignInAsGm();
        await SetAmbientAsync(w, 1);
        SignInAsAgent(w.TableId);
        Assert.IsTrue(Queue.Approve(proposal.Id));
        var result = await check;

        Assert.AreEqual(nameof(AgentActionOutcome.Done), result.Outcome, result.Message);
        StringAssert.Contains(result.Message, "(-4 AS (dark))", "rolled with the approved -4");
        StringAssert.Contains(result.Message, "The light changed since the proposal (the map now suggests no light modifier)");
    }

    // ----- Review round 2 -----

    [TestMethod]
    public async Task FireAsync_GmAllowsABlindShotThroughAWall_TheExchangeStartsAgainstWhoeverIsThere()
    {
        var w = await SetupAsync(ambient: 0);
        await AddWallAsync(w, 4, 0, 4, 10);
        await GiveBowAsync(w.AlicePc);
        var alia = await FetchAsync(w.AlicePc);
        var inventory = await Portal<CharacterInventory>().FetchAsync(w.AlicePc);
        var catalog = await Portal<ItemTemplateCatalog>().FetchAsync();
        var options = AttackOptions.ForCharacter(alia, inventory.Equipped.ToList(), catalog.Templates);
        var spot = new MapPoint(5.5, 5.5);

        var blind = await Queries.PlanBlindAttackAsync(w.TableId, w.AlicePc, spot);
        var attack = options.AimBlind(options.Build(TargetingActionType.RangedAttack), blind, spot);
        Assert.IsTrue(attack.IsRefusedByMap, "a wall is in the way");
        Assert.AreEqual(w.Guard, blind.TargetCharacterId, "the refusal still says who is there (to the GM)");

        var outcome = await Services!.GetRequiredService<BlindAttacks>().FireAsync(w.TableId, w.AlicePc, "Alia", attack.AllowedByGm(), spot);

        Assert.IsTrue(outcome.Started, outcome.Refusal ?? outcome.Message);
        Assert.AreEqual(w.Guard, outcome.Interaction!.DefenderId);
    }

    [TestMethod]
    public async Task LockInDefenseAsync_ActiveDefenseAgainstAnUnseenAttacker_RefusedPassiveConfirmed()
    {
        var w = await SetupAsync(ambient: 0);
        var (interaction, _) = await Services!.GetRequiredService<ITargetingInteractionManager>().StartInteractionAsync(
            w.TableId, w.Guard, "Guard", w.AlicePc, "Alia",
            new TargetingAttackerData { ActionType = TargetingActionType.RangedAttack, AttackerCharacterId = w.Guard, CurrentLoadedAmmo = 1 });
        var options = DefenseOptions.For(await FetchAsync(w.AlicePc));
        var exchange = Services!.GetRequiredService<TargetedExchange>();
        SignIn(Alice, Roles.Player);

        var dodge = await exchange.LockInDefenseAsync(interaction.InteractionId, options.Build(new DefenseChoices { DefenseType = DefenseType.Dodge }));
        var passive = await exchange.LockInDefenseAsync(interaction.InteractionId, options.Build(new DefenseChoices { DefenseType = DefenseType.Passive }));

        Assert.AreEqual(LockInStatus.Refused, dodge.Status);
        Assert.AreEqual(DefenseOptions.UnseenAttackerReason, dodge.Message);
        Assert.AreEqual(LockInStatus.Confirmed, passive.Status, passive.Message);
        SignInAsGm();
        Assert.AreEqual(6, (await FetchAsync(w.AlicePc)).ActionPoints.Available, "nothing was paid for the refused dodge");
    }

    [TestMethod]
    public async Task UseSkill_PreUseConcentrationInTheDark_TheLightGoesWithTheDeferredRoll()
    {
        var w = await SetupAsync(ambient: 0);
        var alia = await FetchAsync(w.AlicePc);
        var skill = new SkillCheckContext("Scrying", "ITT", 10, SkillId: "scrying", PreUseConcentrationRounds: 2, Sight: SkillSight.UsesSight);
        var combat = Services!.GetRequiredService<CombatService>();

        var outcome = combat.UseSkill(alia, skill, 8, ActionCost.For(ActionCostType.OneAPOneFat), 0, new LightModifier(-4, "dark"));

        Assert.IsTrue(outcome.StartedPreUseConcentration);
        StringAssert.Contains(outcome.Describe("Alia"), "rolled when complete, -4 AS (dark)");
        var state = ConcentrationState.FromJson(alia.GetConcentrationEffect()!.BehaviorState)!;
        var payload = SkillUsePayload.FromJson(state.DeferredActionPayload)!;
        Assert.AreEqual((-4, "dark"), (payload.LightModifier, payload.LightReason));
        Assert.AreEqual(8, payload.TargetValue, "The TV goes with the deferred roll too");
    }

    [TestMethod]
    public async Task LastSeenSpotAsync_PlayerAsksAboutAHiddenNpc_Nothing()
    {
        var w = await SetupAsync(ambient: 1);
        SignIn(Alice, Roles.Player);
        await Queries.GetFactsAsync(w.TableId, w.AlicePc, w.Guard);
        SignInAsGm();
        await SetAmbientAsync(w, 0);
        await HideGuardAsync(w);
        SignIn(Alice, Roles.Player);

        var spot = await Queries.LastSeenSpotAsync(w.TableId, w.AlicePc, w.Guard);

        Assert.IsNull(spot, "a token players aren't shown: nothing, as GetFactsAsync");
    }

    [TestMethod]
    public async Task PlanBlindAttackAsync_PlayerAsksFromAHiddenNpcsPosition_NoFacts()
    {
        var w = await SetupAsync(ambient: 0);
        await HideGuardAsync(w);
        SignIn(Alice, Roles.Player);

        var blind = await Queries.PlanBlindAttackAsync(w.TableId, w.Guard, new MapPoint(2.5, 5.5));

        Assert.IsFalse(blind.Known);
        Assert.IsNotNull(blind.Refusal);
        Assert.AreEqual(MapTargetFacts.Unknown, blind.Facts, "no distance from where the hidden guard stands");
    }

    [TestMethod]
    public async Task GetFactsAsync_GmReadsAnNpcsFacts_ItsMemoryIsUnchanged()
    {
        var w = await SetupAsync(ambient: 1);
        var exploration = Services!.GetRequiredService<ISceneExplorationDal>();

        var facts = await Queries.GetFactsAsync(w.TableId, w.Guard, w.AlicePc);
        var unseen = await Queries.AttackerUnseenAsync(w.TableId, w.Guard, w.AlicePc);

        Assert.AreEqual(MapSeenLight.Bright, facts.TargetLight, "the guard sees her");
        Assert.IsFalse(unseen);
        Assert.IsFalse((await exploration.GetExplorationAsync(w.SceneId, npcs: true)).Any(r => r.CharacterId == w.Guard),
            "only the NPC's agent's looks record what it saw");
    }
}
