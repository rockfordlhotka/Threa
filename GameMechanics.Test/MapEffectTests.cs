using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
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
/// Battle map stage 11 (design/BATTLE_MAP.md "Effects", "Built (stage 11)"): which map effects a
/// resolved exchange publishes, who is sent them, the effect names on item templates, the GM's
/// "Play effect" on an area template, and that an effect never fails the exchange.
/// </summary>
[TestClass]
public class MapEffectTests : TestBase
{
    private const int Gm = 42, Alice = 101;
    private DeterministicDiceRoller _dice = new();
    private bool _failingEffects;

    /// <summary>An effect service whose publishing always fails (the map is broken somehow).</summary>
    private sealed class FailingEffects : IMapEffectService
    {
        public int Attempts;
        public void Publish(MapEffectMessage message)
        {
            Attempts++;
            throw new InvalidOperationException("The map is down.");
        }
        public IDisposable Subscribe(Guid tableId, Action<MapEffectMessage> onMessage) => throw new NotSupportedException();
    }

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
        if (_failingEffects)
            services.AddSingleton<IMapEffectService, FailingEffects>();
    }

    private ISceneDal SceneDal => Services!.GetRequiredService<ISceneDal>();
    private ITableDal TableDal => Services!.GetRequiredService<ITableDal>();
    private MapEffectPublisher Publisher => Services!.GetRequiredService<MapEffectPublisher>();
    private IDataPortal<CharacterEdit> Characters => Services!.GetRequiredService<IDataPortal<CharacterEdit>>();

    private sealed record World(Guid TableId, int Shooter, int Target, int HiddenNpc);

    /// <summary>A table (GM 42) with Alice's shooter, a visible NPC target and a hidden NPC; no map up.</summary>
    private async Task<World> SetupAsync(DeterministicDiceRoller? dice = null, bool failingEffects = false)
    {
        _dice = dice ?? new DeterministicDiceRoller();
        _failingEffects = failingEffects;
        InitServices();
        async Task<int> NewAsync(int playerId, string name, bool npc = false, bool visible = true)
        {
            var c = Characters.Create(playerId);
            c.Name = name;
            c.IsNpc = npc;
            c.VisibleToPlayers = visible;
            var id = (await c.SaveAsync()).Id;
            var dal = Services!.GetRequiredService<ICharacterDal>();
            var dto = await dal.GetCharacterAsync(id);
            dto.ActionPointMax = 10;
            dto.ActionPointAvailable = 6;
            dto.FatValue = 10;
            await dal.SaveCharacterAsync(dto);
            return id;
        }
        var shooter = await NewAsync(Alice, "Alia");
        var target = await NewAsync(Gm, "Brigand", npc: true);
        var hidden = await NewAsync(Gm, "Lurker", npc: true, visible: false);
        var table = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        foreach (var (id, playerId) in new[] { (shooter, Alice), (target, Gm), (hidden, Gm) })
            await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = id, PlayerId = playerId, JoinedAt = DateTime.UtcNow });
        return new World(table.Id, shooter, target, hidden);
    }

    /// <summary>Puts up a 20 × 20 scene (1.5 m squares) with these tokens (squares).</summary>
    private async Task<int> SceneAsync(Guid tableId, params (int CharacterId, double X, double Y)[] tokens)
    {
        var scene = await SceneDal.AddSceneAsync(new SceneDto
        {
            TableId = tableId,
            Name = "Yard",
            Document = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 20, MetersPerSquare = 1.5 } }
        });
        foreach (var (id, x, y) in tokens)
            await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = id, Name = $"#{id}", X = x, Y = y });
        await TableDal.SetActiveSceneAsync(tableId, scene.Id);
        return scene.Id;
    }

    private async Task<Guid> TokenIdAsync(int sceneId, int characterId) =>
        (await SceneDal.GetTokensAsync(sceneId)).Single(t => t.CharacterId == characterId).Id;

    private static TargetingInteraction Resolved(World w, TargetingAttackerData attack, bool hit, int? defenderId = null) => new()
    {
        TableId = w.TableId,
        AttackerId = w.Shooter,
        AttackerName = "Alia",
        DefenderId = defenderId ?? w.Target,
        DefenderName = "Brigand",
        State = TargetingState.Resolved,
        AttackerData = attack,
        Resolution = new TargetingResolutionData { IsHit = hit }
    };

    private static TargetingAttackerData Pistol(int templateId = 0, Guid itemId = default) => new()
    {
        ActionType = TargetingActionType.RangedAttack,
        SkillAS = 12,
        WeaponName = "Pistol",
        WeaponTemplateId = templateId,
        WeaponItemId = itemId,
        CurrentLoadedAmmo = 5
    };

    private static TargetingAttackerData Sword() => new()
    {
        ActionType = TargetingActionType.MeleeAttack,
        SkillAS = 12,
        WeaponName = "Sword",
        WeaponDamageClass = 1,
        ActionCostType = ActionCostType.OneAPOneFat
    };

    // ----- What a resolved exchange plays -----

    [TestMethod]
    public async Task ForExchangeAsync_RangedHit_ShotFromAttackerToTargetThenImpact()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, (w.Shooter, 1.5, 1.5), (w.Target, 8.5, 1.5));

        var effects = await Publisher.ForExchangeAsync(Resolved(w, Pistol(), hit: true));

        CollectionAssert.AreEqual(new[] { MapEffectNames.Shot, MapEffectNames.Impact }, effects.Select(e => e.Effect).ToArray());
        var shot = effects[0];
        Assert.AreEqual(sceneId, shot.SceneId);
        Assert.AreEqual(w.TableId, shot.TableId);
        Assert.AreEqual((1.5, 1.5), (shot.From!.X, shot.From.Y));
        Assert.AreEqual((8.5, 1.5), (shot.To!.X, shot.To.Y));
        Assert.AreEqual(await TokenIdAsync(sceneId, w.Shooter), shot.From.TokenId, "Anchored at the shooter's token");
        Assert.AreEqual(await TokenIdAsync(sceneId, w.Target), shot.To.TokenId);
        Assert.IsNull(effects[1].From, "The impact is on the target only");
        Assert.AreEqual((8.5, 1.5), (effects[1].To!.X, effects[1].To!.Y));
        Assert.IsNull(shot.Color, "The defaults have the effect's own color");
    }

    [TestMethod]
    public async Task ForExchangeAsync_RangedMiss_ShotThenMissMarker()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, (w.Shooter, 1.5, 1.5), (w.Target, 8.5, 1.5));

        var effects = await Publisher.ForExchangeAsync(Resolved(w, Pistol(), hit: false));

        CollectionAssert.AreEqual(new[] { MapEffectNames.Shot, MapEffectNames.Miss }, effects.Select(e => e.Effect).ToArray());
        Assert.IsNotNull(effects[1].From, "The miss knows where the shot came from (to land past the target)");
    }

    [TestMethod]
    public async Task ForExchangeAsync_MeleeHit_ImpactOnTheTarget()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, (w.Shooter, 1.5, 1.5), (w.Target, 2.5, 1.5));

        var effects = await Publisher.ForExchangeAsync(Resolved(w, Sword(), hit: true));

        Assert.AreEqual(1, effects.Count);
        Assert.AreEqual(MapEffectNames.Impact, effects[0].Effect);
        Assert.AreEqual((2.5, 1.5), (effects[0].To!.X, effects[0].To!.Y));
    }

    [TestMethod]
    public async Task ForExchangeAsync_MeleeMiss_Nothing()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, (w.Shooter, 1.5, 1.5), (w.Target, 2.5, 1.5));

        Assert.AreEqual(0, (await Publisher.ForExchangeAsync(Resolved(w, Sword(), hit: false))).Count);
    }

    [TestMethod]
    public async Task ForExchangeAsync_MedicalSuccess_HealOnThePatient()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, (w.Shooter, 1.5, 1.5), (w.Target, 2.5, 1.5));
        var medical = new TargetingAttackerData { ActionType = TargetingActionType.Medical, SkillAS = 10 };

        var success = await Publisher.ForExchangeAsync(Resolved(w, medical, hit: true));
        var failure = await Publisher.ForExchangeAsync(Resolved(w, medical, hit: false));

        Assert.AreEqual(1, success.Count);
        Assert.AreEqual(MapEffectNames.Heal, success[0].Effect);
        Assert.AreEqual((2.5, 1.5), (success[0].From!.X, success[0].From!.Y), "On the patient");
        Assert.AreEqual(0, failure.Count);
    }

    [TestMethod]
    public async Task ForExchangeAsync_NoActiveScene_Nothing()
    {
        var w = await SetupAsync();

        Assert.AreEqual(0, (await Publisher.ForExchangeAsync(Resolved(w, Pistol(), hit: true))).Count);
    }

    [TestMethod]
    public async Task ForExchangeAsync_TargetHasNoToken_Nothing()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, (w.Shooter, 1.5, 1.5));

        Assert.AreEqual(0, (await Publisher.ForExchangeAsync(Resolved(w, Pistol(), hit: true))).Count);
        Assert.AreEqual(0, (await Publisher.ForExchangeAsync(Resolved(w, Sword(), hit: true))).Count);
    }

    [TestMethod]
    public async Task ForExchangeAsync_AttackWithoutCarriedEffects_LooksUpRoundThenWeaponThenDefault()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, (w.Shooter, 1.5, 1.5), (w.Target, 8.5, 1.5));
        var templates = Services!.GetRequiredService<IItemTemplateDal>();
        var blaster = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Blaster", ItemType = ItemType.Weapon, WeaponType = WeaponType.Pistol, DamageClass = 1,
            CustomProperties = new RangedWeaponProperties { IsRangedWeapon = true, ShotEffect = "beam", EffectColor = "#ff0000", AmmoType = "Cell" }.ToJson()
        });
        await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Overcharged cell", ItemType = ItemType.Ammunition,
            CustomProperties = new AmmunitionProperties { IsAmmunition = true, AmmoType = "Cell", ImpactEffect = "explosion", EffectColor = "4fc3f7" }.ToJson()
        });
        var item = await Services!.GetRequiredService<ICharacterItemDal>().AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = blaster.Id, OwnerCharacterId = w.Shooter,
            CustomProperties = "{\"loadedAmmo\":5,\"loadedAmmoType\":\"Cell\"}"
        });

        var effects = await Publisher.ForExchangeAsync(Resolved(w, Pistol(blaster.Id, item.Id), hit: true));

        CollectionAssert.AreEqual(new[] { "beam", "explosion" }, effects.Select(e => e.Effect).ToArray(), "The weapon's shot, the round's impact");
        Assert.IsTrue(effects.All(e => e.Color == "#4fc3f7"), "The round's color, normalized");
        Assert.AreEqual(GameRules.DefaultMetersPerSquare, effects[1].Radius, "An explosion with no blast radius set covers a square");
    }

    [TestMethod]
    public async Task ForExchangeAsync_AttackerHasNoToken_OnlyTheTargetsEffect()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, (w.Target, 8.5, 1.5));

        var rangedHit = await Publisher.ForExchangeAsync(Resolved(w, Pistol(), hit: true));
        var rangedMiss = await Publisher.ForExchangeAsync(Resolved(w, Pistol(), hit: false));
        var meleeHit = await Publisher.ForExchangeAsync(Resolved(w, Sword(), hit: true));

        CollectionAssert.AreEqual(new[] { MapEffectNames.Impact }, rangedHit.Select(e => e.Effect).ToArray(), "No shot without its start");
        CollectionAssert.AreEqual(new[] { MapEffectNames.Miss }, rangedMiss.Select(e => e.Effect).ToArray());
        Assert.IsNull(rangedMiss[0].From);
        CollectionAssert.AreEqual(new[] { MapEffectNames.Impact }, meleeHit.Select(e => e.Effect).ToArray());
    }

    [TestMethod]
    public async Task ForExchangeAsync_CarriedEffects_UsedAsTakenWhenTheAttackWasBuilt()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, (w.Shooter, 1.5, 1.5), (w.Target, 8.5, 1.5));
        var attack = new TargetingAttackerData
        {
            ActionType = TargetingActionType.RangedAttack,
            SkillAS = 12,
            MapEffects = new MapShotEffects("beam", "explosion", "#00FF00", 4.5)
        };

        var effects = await Publisher.ForExchangeAsync(Resolved(w, attack, hit: true));

        CollectionAssert.AreEqual(new[] { "beam", "explosion" }, effects.Select(e => e.Effect).ToArray());
        Assert.IsTrue(effects.All(e => e.Color == "#00ff00"));
        Assert.AreEqual(4.5, effects[1].Radius);
    }

    [TestMethod]
    public void BuildRanged_LoadedRoundWithEffects_CarriesTheMapEffects()
    {
        InitServices();
        var character = Characters.Create(42);
        var blaster = new ItemTemplate
        {
            Id = 9201, Name = "Blaster", ItemType = ItemType.Weapon, WeaponType = WeaponType.Pistol,
            EquipmentSlot = EquipmentSlot.MainHand, DamageClass = 1, DamageType = "Energy",
            CustomProperties = new RangedWeaponProperties { IsRangedWeapon = true, AmmoType = "Cell", Capacity = 10, ShotEffect = "beam" }.ToJson()
        };
        var cell = new ItemTemplate
        {
            Id = 9202, Name = "Overcharged cell", ItemType = ItemType.Ammunition,
            CustomProperties = new AmmunitionProperties { IsAmmunition = true, AmmoType = "Cell", IsAOE = true, BlastRadius = 3, EffectColor = "#4fc3f7" }.ToJson()
        };
        var items = new List<CharacterItem>
        {
            new() { Id = Guid.NewGuid(), ItemTemplateId = blaster.Id, Template = blaster, IsEquipped = true, EquippedSlot = EquipmentSlot.MainHand,
                CustomProperties = "{\"loadedAmmo\":5,\"loadedAmmoType\":\"Cell\"}" }
        };
        var options = AttackOptions.ForCharacter(character, items, [blaster, cell]);

        var attack = options.BuildRanged(options.RangedWeapons[0]).With(new AttackChoices());

        Assert.AreEqual(new MapShotEffects("beam", MapEffectNames.Explosion, "#4fc3f7", 3), attack.MapEffects,
            "The weapon's shot, the area round's explosion and color, its radius; kept through the panel's edits");
    }
    // ----- Choosing and naming -----

    [TestMethod]
    public void Ranged_UnsetNoneOrArea_DefaultsNothingOrExplosion()
    {
        Assert.AreEqual((MapEffectNames.Shot, MapEffectNames.Impact, (string?)null), MapEffectChoice.Ranged(null, null));
        var silent = new RangedWeaponProperties { ShotEffect = "none" };
        Assert.AreEqual(((string?)null, MapEffectNames.Impact, (string?)null), MapEffectChoice.Ranged(silent, null), "\"none\" plays nothing");
        Assert.AreEqual(MapEffectNames.Explosion, MapEffectChoice.Ranged(null, null, area: true).Impact, "An area round explodes");
        var bogus = new AmmunitionProperties { ShotEffect = "<script>", EffectColor = "red" };
        Assert.AreEqual((MapEffectNames.Shot, MapEffectNames.Impact, (string?)null), MapEffectChoice.Ranged(null, bogus), "Bad names and colors are ignored");
    }

    [TestMethod]
    [DataRow(" Explosion ", "explosion")]
    [DataRow("muzzle-flash", "muzzle-flash")]
    [DataRow("fire ball", null)]
    [DataRow("", null)]
    [DataRow("javascript:alert(1)", null)]
    public void Normalize_Input_LowerCaseNameOrNull(string input, string? expected) => Assert.AreEqual(expected, MapEffectNames.Normalize(input));

    [TestMethod]
    [DataRow("#ABC", "#abc")]
    [DataRow("4fc3f7", "#4fc3f7")]
    [DataRow("red", null)]
    [DataRow("#12345", null)]
    [DataRow("#123456;background:url(x)", null)]
    public void NormalizeColor_Input_CssHexOrNull(string input, string? expected) => Assert.AreEqual(expected, MapEffectNames.NormalizeColor(input));

    // ----- Who is sent it -----

    private static readonly Guid AliceToken = Guid.NewGuid(), NpcToken = Guid.NewGuid(), HiddenToken = Guid.NewGuid();

    private static MapEffectMessage Shot(Guid from, Guid to) => new()
    {
        SceneId = 7,
        Effect = MapEffectNames.Shot,
        From = new MapEffectPoint(1, 1, from),
        To = new MapEffectPoint(5, 1, to)
    };

    [TestMethod]
    public void ForViewer_ShotAtAHiddenNpc_PlayerGetsNothingGmGetsIt()
    {
        var message = Shot(AliceToken, HiddenToken);
        var player = new HashSet<Guid> { AliceToken, NpcToken };
        var gm = new HashSet<Guid> { AliceToken, NpcToken, HiddenToken };

        Assert.IsNull(MapEffectVisibility.ForViewer(message, 7, player), "The hidden NPC's square never reaches a player");
        Assert.AreSame(message, MapEffectVisibility.ForViewer(message, 7, gm));
    }

    [TestMethod]
    [DataRow(MapEffectNames.Shot)]
    [DataRow(MapEffectNames.Beam)]
    [DataRow(MapEffectNames.MuzzleFlash)]
    public void ForViewer_TravellingEffectFromAHiddenNpc_PlayerGetsNothing(string effect)
    {
        var player = new HashSet<Guid> { AliceToken, NpcToken };
        var shot = Shot(HiddenToken, AliceToken);

        // Its impact or miss still plays at the target; the shot itself would look like a hit
        Assert.IsNull(MapEffectVisibility.ForViewer(new MapEffectMessage { SceneId = 7, Effect = effect, From = shot.From, To = shot.To }, 7, player));
    }

    [TestMethod]
    public void ForViewer_MissFromAHiddenNpc_PlayerGetsOnlyTheEndAtTheirToken()
    {
        var player = new HashSet<Guid> { AliceToken, NpcToken };
        var miss = new MapEffectMessage { SceneId = 7, Effect = MapEffectNames.Miss, From = new MapEffectPoint(5, 1, HiddenToken), To = new MapEffectPoint(1, 1, AliceToken) };

        var seen = MapEffectVisibility.ForViewer(miss, 7, player);

        Assert.IsNotNull(seen);
        Assert.IsNull(seen.From, "Where the hidden NPC stands isn't sent");
        Assert.AreEqual(AliceToken, seen.To!.TokenId);
    }

    [TestMethod]
    public void ForViewer_AnotherScene_Nothing() =>
        Assert.IsNull(MapEffectVisibility.ForViewer(Shot(AliceToken, NpcToken), 8, new HashSet<Guid> { AliceToken, NpcToken }));

    [TestMethod]
    public void ForViewer_BarePoint_FollowsThePointTest()
    {
        var blast = new MapEffectMessage { SceneId = 7, Effect = MapEffectNames.Explosion, From = new MapEffectPoint(3, 3), Radius = 3 };
        var none = new HashSet<Guid>();

        Assert.IsNotNull(MapEffectVisibility.ForViewer(blast, 7, none), "Without vision every table member sees it");
        Assert.IsNull(MapEffectVisibility.ForViewer(blast, 7, none, (x, y) => x > 10), "With a point test (stage 5), only where seen");
    }

    [TestMethod]
    public void PointSeenBy_Fog_InSightAndLitOrNearInTheDark()
    {
        // One eye at (2, 2) seeing the square (0, 0)-(4, 4); everything lit
        var eye = new SceneFogEye(1, 2, 2, [0, 0, 4, 0, 4, 4, 0, 4], 1);
        var lit = new SceneFog(false, 0.5, 40, 40, "", [eye], AllLit: true, LitNow: null, []);
        var seen = MapEffectVisibility.PointSeenBy(lit)!;
        Assert.IsTrue(seen(3, 3), "In the sight polygon");
        Assert.IsFalse(seen(8, 8), "Out of sight");

        // In the dark (nothing lit in sight): only within the darkness radius
        var dark = new SceneFog(false, 0.5, 40, 40, "", [eye], AllLit: false, LitNow: Convert.ToBase64String(new byte[200]), []);
        var inDark = MapEffectVisibility.PointSeenBy(dark)!;
        Assert.IsFalse(inDark(3.5, 3.5), "In the polygon but dark");
        Assert.IsTrue(inDark(2.5, 2.5), "Within a square of the eye");

        Assert.IsNull(MapEffectVisibility.PointSeenBy(lit with { Tint = true }), "The GM's tint sees everything");
        Assert.IsNull(MapEffectVisibility.PointSeenBy(null));
    }

    [TestMethod]
    public void ForViewer_BlastJustBehindAWallNearTheEyeInTheDark_Dropped()
    {
        // The eye at (2, 2) with a 1-square darkness radius; a wall at x = 2.4 cuts its sight polygon
        var eye = new SceneFogEye(1, 2, 2, [0, 0, 2.4, 0, 2.4, 4, 0, 4], 1);
        var dark = new SceneFog(false, 0.5, 40, 40, "", [eye], AllLit: false, LitNow: Convert.ToBase64String(new byte[200]), []);
        var seen = MapEffectVisibility.PointSeenBy(dark)!;
        var blast = new MapEffectMessage { SceneId = 7, Effect = MapEffectNames.Explosion, From = new MapEffectPoint(2.8, 2), Radius = 0.3 };

        Assert.IsFalse(seen(2.8, 2), "Within the darkness radius, but behind the wall");
        Assert.IsNull(MapEffectVisibility.ForViewer(blast, 7, new HashSet<Guid>(), seen, 1.5));
        Assert.IsTrue(seen(2.2, 2), "On the eye's side of the wall, within the radius");
    }

    [TestMethod]
    public void ForViewer_FoggedViewer_BlastSeenByItsMiddleOrItsEdge()
    {
        var eye = new SceneFogEye(1, 2, 2, [0, 0, 4, 0, 4, 4, 0, 4], 0);
        var fog = new SceneFog(false, 0.5, 40, 40, "", [eye], AllLit: true, LitNow: null, []);
        var seen = MapEffectVisibility.PointSeenBy(fog);
        MapEffectMessage Blast(double x, double radius) => new() { SceneId = 7, Effect = MapEffectNames.Explosion, From = new MapEffectPoint(x, 2), Radius = radius };
        var none = new HashSet<Guid>();

        Assert.IsNotNull(MapEffectVisibility.ForViewer(Blast(3, 1), 7, none, seen, 1.5), "Its middle in sight");
        Assert.IsNotNull(MapEffectVisibility.ForViewer(Blast(6, 6), 7, none, seen, 1.5), "Out of sight, but it reaches into the room (6 m = 4 squares)");
        Assert.IsNull(MapEffectVisibility.ForViewer(Blast(12, 3), 7, none, seen, 1.5), "Out of sight and too small to reach");
    }

    // ----- The exchange publishes them, and they never fail it -----

    private static async Task WaitUntilAsync(Func<bool> condition, int ms = 5000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (!condition() && DateTime.UtcNow < end)
            await Task.Delay(20);
    }

    [TestMethod]
    public async Task LockInDefenseAsync_ExchangeResolvesWithAHit_ImpactPublishedOnce()
    {
        // Attack 4dF+ = 0 against a passive defense: a hit (as ExchangePaymentsTests' sword)
        var w = await SetupAsync(new DeterministicDiceRoller().Queue4dFPlusResults(0).QueueDiceRolls(10, 7));
        await SceneAsync(w.TableId, (w.Shooter, 1.5, 1.5), (w.Target, 2.5, 1.5));
        var received = new List<MapEffectMessage>();
        using var _ = Services!.GetRequiredService<IMapEffectService>().Subscribe(w.TableId, m => { lock (received) received.Add(m); });
        var payments = Services!.GetRequiredService<ExchangePayments>();
        var caller = Services!.GetRequiredService<ApplicationContext>().User;
        var (interaction, _) = await Services!.GetRequiredService<ITargetingInteractionManager>()
            .StartInteractionAsync(w.TableId, w.Shooter, "Alia", w.Target, "Brigand", Sword());

        await payments.LockInAttackAsync(caller, interaction.InteractionId);
        await payments.LockInDefenseAsync(caller, interaction.InteractionId, new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 });
        await payments.SettleAsync(interaction.InteractionId);
        var again = await payments.ApplyHitAsync(caller, interaction.InteractionId);
        // Published apart from the exchange (at resolution): wait for it, and that nothing more comes
        await WaitUntilAsync(() => { lock (received) return received.Count > 0; });
        await Task.Delay(200);

        Assert.AreEqual(ResultStatus.AlreadyApplied, again.Status);
        lock (received)
        {
            Assert.AreEqual(1, received.Count, "Once, when it resolved");
            Assert.AreEqual(MapEffectNames.Impact, received[0].Effect);
        }
    }

    [TestMethod]
    public async Task LockInDefenseAsync_PublishingFails_HitStillApplied()
    {
        var w = await SetupAsync(new DeterministicDiceRoller().Queue4dFPlusResults(0).QueueDiceRolls(10, 7), failingEffects: true);
        await SceneAsync(w.TableId, (w.Shooter, 1.5, 1.5), (w.Target, 2.5, 1.5));
        var payments = Services!.GetRequiredService<ExchangePayments>();
        var caller = Services!.GetRequiredService<ApplicationContext>().User;
        var (interaction, _) = await Services!.GetRequiredService<ITargetingInteractionManager>()
            .StartInteractionAsync(w.TableId, w.Shooter, "Alia", w.Target, "Brigand", Sword());
        await payments.LockInAttackAsync(caller, interaction.InteractionId);
        await payments.LockInDefenseAsync(caller, interaction.InteractionId, new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 });

        var applied = await payments.ApplyHitAsync(caller, interaction.InteractionId);

        Assert.AreNotEqual(ResultStatus.Unavailable, applied.Status);
        Assert.IsTrue(applied.Outcome!.Applied, "The hit landed");
        Assert.AreEqual(7, (await Characters.FetchAsync(w.Target)).Fatigue.PendingDamage);
        var effects = (FailingEffects)Services!.GetRequiredService<IMapEffectService>();
        await WaitUntilAsync(() => effects.Attempts > 0);
        Assert.AreEqual(1, effects.Attempts, "It tried, and the failure stayed with the map");
    }

    // ----- The GM's "Play effect" on a template -----

    [TestMethod]
    public async Task MapEffectPlayer_GameMaster_PublishesTheBlastClampedToTheMap()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, (w.Shooter, 1.5, 1.5));
        var received = new List<MapEffectMessage>();
        using var _ = Services!.GetRequiredService<IMapEffectService>().Subscribe(w.TableId, received.Add);
        SignIn(Gm, GameMechanics.Player.Roles.GameMaster);

        await Services!.GetRequiredService<IDataPortal<MapEffectPlayer>>().ExecuteAsync(w.TableId, "Explosion", 25.0, 4.0, 3.0, "");

        Assert.AreEqual(1, received.Count);
        Assert.AreEqual(MapEffectNames.Explosion, received[0].Effect);
        Assert.AreEqual(sceneId, received[0].SceneId);
        Assert.AreEqual((20.0, 4.0), (received[0].From!.X, received[0].From!.Y), "Kept on the 20-square map");
        Assert.IsNull(received[0].From!.TokenId);
        Assert.AreEqual(3.0, received[0].Radius);
    }

    [TestMethod]
    public async Task MapEffectPlayer_Player_Refused()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, (w.Shooter, 1.5, 1.5));
        SignIn(Alice, GameMechanics.Player.Roles.Player);

        await Assert.ThrowsAsync<Csla.Security.SecurityException>(() =>
            Services!.GetRequiredService<IDataPortal<MapEffectPlayer>>().ExecuteAsync(w.TableId, "explosion", 4.0, 4.0, 3.0, ""));
    }

    [TestMethod]
    public void BlastOf_CircleOrCone_MiddleOrHalfwayAlong()
    {
        var circle = new MapTemplate(MapTemplateKind.Circle, 4, 4, 4, 4, 3);
        var cone = new MapTemplate(MapTemplateKind.Cone, 2, 2, 6, 2, 6);

        Assert.AreEqual((4.0, 4.0, 3.0), MapEffectPlayer.BlastOf(circle, 1.5));
        Assert.AreEqual((4.0, 2.0, 3.0), MapEffectPlayer.BlastOf(cone, 1.5), "3 m along is 2 squares; half the length as the radius");
    }

    // ----- Item template settings -----

    [TestMethod]
    public async Task SetRangedSettings_EffectNames_RoundTripThroughSaveAndFetch()
    {
        await SetupAsync();
        var portal = Services!.GetRequiredService<IDataPortal<ItemTemplateEdit>>();
        var gun = await portal.CreateAsync();
        gun.Name = "Tracer rifle";
        gun.ItemType = ItemType.Weapon;
        gun.WeaponType = WeaponType.Rifle;
        gun.SetRangedSettings(new RangedWeaponProperties { ShortRange = 6, ShotEffect = "beam", ImpactEffect = "explosion", EffectColor = "#4fc3f7" });
        gun = await gun.SaveAsync();

        var fetched = (await portal.FetchAsync(gun.Id)).GetRangedSettings()!;
        Assert.AreEqual(("beam", "explosion", "#4fc3f7"), (fetched.ShotEffect, fetched.ImpactEffect, fetched.EffectColor));
        Assert.AreEqual(6, fetched.ShortRange, "The other settings stay");

        var ammo = new AmmunitionProperties { AmmoType = "Arrow", ShotEffect = "shot", EffectColor = "#00ff00" };
        var read = AmmunitionProperties.FromJson(ammo.ToJson())!;
        Assert.AreEqual(("shot", (string?)null, "#00ff00"), (read.ShotEffect, read.ImpactEffect, read.EffectColor));
        StringAssert.DoesNotMatch(new RangedWeaponProperties { IsRangedWeapon = true }.ToJson(), new System.Text.RegularExpressions.Regex("Effect"),
            "Unset effects aren't written");
    }
}
