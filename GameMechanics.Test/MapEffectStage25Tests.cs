using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Batch;
using GameMechanics.Combat;
using GameMechanics.Effects;
using GameMechanics.GamePlay;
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
/// Battle map stage 25 (design/BATTLE_MAP.md "Decisions on #293", questions 46 and 47; "Built (stage
/// 25)"): a ranged weapon or round with no effect settings plays the default for its kind, explicit
/// settings still win; effect templates name a map effect that plays at the character's token when
/// the template is put on them (the GM's effect form, region triggers, the batch add), never failing
/// the change, and seen only as the token is.
/// </summary>
[TestClass]
public class MapEffectStage25Tests : TestBase
{
    private const int Gm = 42, Alice = 101;
    private bool _failingEffects;

    /// <summary>An effect service whose publishing always fails.</summary>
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

    /// <summary>The character DAL, except that saving the character the test names fails.</summary>
    private sealed class FailingCharacterDal(ICharacterDal inner, MapEffectStage25Tests test) : ICharacterDal
    {
        public Task<Character> SaveCharacterAsync(Character character) =>
            character.Id == test._failSaveFor
                ? throw new OperationFailedException("simulated save failure")
                : inner.SaveCharacterAsync(character);

        public Character GetBlank() => inner.GetBlank();
        public Task<List<Character>> GetCharactersAsync(int playerId) => inner.GetCharactersAsync(playerId);
        public Task<List<Character>> GetAllCharactersAsync() => inner.GetAllCharactersAsync();
        public Task<List<Character>> GetCharactersByIdsAsync(IEnumerable<int> ids) => inner.GetCharactersByIdsAsync(ids);
        public Task<List<Character>> GetNpcTemplatesAsync() => inner.GetNpcTemplatesAsync();
        public Task<List<Character>> GetArchivedNpcsAsync() => inner.GetArchivedNpcsAsync();
        public Task<Character> GetCharacterAsync(int id) => inner.GetCharacterAsync(id);
        public Task DeleteCharacterAsync(int id) => inner.DeleteCharacterAsync(id);
    }

    private int? _failSaveFor;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<IDiceRoller>(new DeterministicDiceRoller());
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
        if (_failingEffects)
            services.AddSingleton<IMapEffectService, FailingEffects>();
        // Registered last, so it replaces the SQLite character DAL
        services.AddTransient<ICharacterDal>(sp => new FailingCharacterDal(
            new Threa.Dal.Sqlite.CharacterDal(sp.GetRequiredService<Threa.Dal.Sqlite.SqliteDatabase>()), this));
    }

    private ISceneDal SceneDal => Services!.GetRequiredService<ISceneDal>();
    private ITableDal TableDal => Services!.GetRequiredService<ITableDal>();
    private IItemTemplateDal Templates => Services!.GetRequiredService<IItemTemplateDal>();
    private IEffectTemplateDal EffectTemplates => Services!.GetRequiredService<IEffectTemplateDal>();
    private MapEffectPublisher Publisher => Services!.GetRequiredService<MapEffectPublisher>();
    private IDataPortal<CharacterEdit> Characters => Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();
    private void SignInAsGm() => SignIn(Gm, GameMechanics.Player.Roles.GameMaster);

    private sealed record World(Guid TableId, int Shooter, int Target, int HiddenNpc, int Outsider);

    /// <summary>A table (GM 42) with Alice's shooter, a visible NPC, a hidden NPC; a character not at it.</summary>
    private async Task<World> SetupAsync(bool failingEffects = false)
    {
        _failingEffects = failingEffects;
        InitServices();
        async Task<int> NewAsync(int playerId, string name, bool npc = false, bool visible = true)
        {
            var c = Characters.Create(playerId);
            c.Name = name;
            c.IsNpc = npc;
            c.VisibleToPlayers = visible;
            return (await c.SaveAsync()).Id;
        }
        var shooter = await NewAsync(Alice, "Alia");
        var target = await NewAsync(Gm, "Brigand", npc: true);
        var hidden = await NewAsync(Gm, "Lurker", npc: true, visible: false);
        var outsider = await NewAsync(Gm, "Elsewhere", npc: true);
        var table = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        foreach (var (id, playerId) in new[] { (shooter, Alice), (target, Gm), (hidden, Gm) })
            await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = id, PlayerId = playerId, JoinedAt = DateTime.UtcNow });
        return new World(table.Id, shooter, target, hidden, outsider);
    }

    /// <summary>Puts up a 20 × 20 scene with these tokens (squares).</summary>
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

    private List<MapEffectMessage> Listen(Guid tableId, out IDisposable subscription)
    {
        var received = new List<MapEffectMessage>();
        subscription = Services!.GetRequiredService<IMapEffectService>().Subscribe(tableId, m => { lock (received) received.Add(m); });
        return received;
    }

    // ----- Which kind of ranged weapon (question 46) -----

    [TestMethod]
    [DataRow(WeaponType.Bow, "archery", false, "Arrow", "Projectile", RangedWeaponKind.Bow)]
    [DataRow(WeaponType.Crossbow, "crossbow-light", false, "Light bolt", "Projectile", RangedWeaponKind.Crossbow)]
    [DataRow(WeaponType.Pistol, "handgun", false, "9mm", "Bashing", RangedWeaponKind.Firearm)]
    [DataRow(WeaponType.Rifle, "rifle", false, "5mm", null, RangedWeaponKind.Firearm)]
    [DataRow(WeaponType.Shotgun, "shotgun", false, "12 gauge", null, RangedWeaponKind.Firearm)]
    [DataRow(WeaponType.SMG, "", false, "9mm", null, RangedWeaponKind.Firearm)]
    [DataRow(WeaponType.None, "throwing-light", true, null, "Cutting", RangedWeaponKind.Thrown)]
    [DataRow(WeaponType.Thrown, "throwing-heavy", false, null, null, RangedWeaponKind.Thrown)]
    [DataRow(WeaponType.Bow, "archery", true, null, null, RangedWeaponKind.Thrown)]
    [DataRow(WeaponType.None, "slingshot", false, "Stone", "Bashing", RangedWeaponKind.Thrown)]
    [DataRow(WeaponType.Pistol, "handgun", false, "blast", "Bashing", RangedWeaponKind.Energy)]
    [DataRow(WeaponType.Rifle, "rifle", false, "Laser cell", null, RangedWeaponKind.Energy)]
    [DataRow(WeaponType.Pistol, "handgun", false, "Cell", "Energy", RangedWeaponKind.Energy)]
    [DataRow(WeaponType.None, "Archery", false, null, null, RangedWeaponKind.Bow)]
    [DataRow(WeaponType.None, "crossbow-heavy", false, null, null, RangedWeaponKind.Crossbow)]
    [DataRow(WeaponType.None, "pistols", false, null, null, RangedWeaponKind.Firearm)]
    [DataRow(WeaponType.None, "", false, "Heavy bolt", null, RangedWeaponKind.Crossbow)]
    [DataRow(WeaponType.None, "", false, "Arrow", null, RangedWeaponKind.Bow)]
    [DataRow(WeaponType.None, "blowpipe", false, "Dart", null, RangedWeaponKind.Unknown)]
    // Whole words only (review round 2): "gun" in a longer word, "blast" among other words
    [DataRow(WeaponType.None, "blowgun", false, "Dart", null, RangedWeaponKind.Unknown)]
    [DataRow(WeaponType.None, "Speargun", false, "Spear", null, RangedWeaponKind.Unknown)]
    [DataRow(WeaponType.None, "", false, "Blasting cap", null, RangedWeaponKind.Unknown)]
    [DataRow(WeaponType.Rifle, "rifle", false, "Blast grenade", null, RangedWeaponKind.Firearm)]
    [DataRow(WeaponType.None, "shotguns", false, null, null, RangedWeaponKind.Firearm)]
    [DataRow(WeaponType.None, "Long-bow archery", false, null, null, RangedWeaponKind.Bow)]
    [DataRow(WeaponType.None, "elbow strike", false, null, null, RangedWeaponKind.Unknown)]
    [DataRow(WeaponType.Pistol, "handgun", false, "Blaster cell", null, RangedWeaponKind.Energy)]
    [DataRow(WeaponType.Pistol, "handgun", false, "BLAST", "Bashing", RangedWeaponKind.Energy)]
    [DataRow(WeaponType.Staff, "", false, null, null, RangedWeaponKind.Unknown)]
    public void Of_TemplateFields_TheKind(WeaponType weaponType, string skill, bool thrown, string? ammoType, string? damageType, RangedWeaponKind expected)
    {
        var template = new ItemTemplate { WeaponType = weaponType, DamageType = damageType };
        var ranged = new RangedWeaponProperties { IsRangedWeapon = true, RangedSkill = skill, IsThrown = thrown, AmmoType = ammoType };

        Assert.AreEqual(expected, RangedWeaponKinds.Of(template, ranged, null));
    }

    [TestMethod]
    public void Of_EnergyRoundBatteryOrEnergyDamage_Energy()
    {
        var pistol = new ItemTemplate { WeaponType = WeaponType.Pistol, RelatedSkill = "handgun" };
        var plain = new RangedWeaponProperties { IsRangedWeapon = true, AmmoType = "Cell" };

        Assert.AreEqual(RangedWeaponKind.Firearm, RangedWeaponKinds.Of(pistol, plain, null), "Nothing says energy");
        Assert.AreEqual(RangedWeaponKind.Energy, RangedWeaponKinds.Of(pistol, plain, new AmmunitionProperties { AmmoType = "Cell", IsEnergyAmmo = true }), "An energy round");
        Assert.AreEqual(RangedWeaponKind.Energy, RangedWeaponKinds.Of(pistol, new RangedWeaponProperties { IsRangedWeapon = true, ReloadType = "Battery" }, null), "A battery");
        Assert.AreEqual(RangedWeaponKind.Energy, RangedWeaponKinds.Of(pistol,
            new RangedWeaponProperties { IsRangedWeapon = true, DamageModifiers = new() { ["Energy"] = 4, ["Projectile"] = 1 } }, null), "Mainly energy damage");
        Assert.AreEqual(RangedWeaponKind.Energy, RangedWeaponKinds.Of(pistol, plain,
            new AmmunitionProperties { AmmoType = "Cell", DamageModifiers = new() { ["Energy"] = 6 } }), "The round's damage");
        ItemTemplate WithDamage(string json) => new() { WeaponType = WeaponType.Pistol, RelatedSkill = "handgun", WeaponDamage = json };
        Assert.AreEqual(RangedWeaponKind.Energy, RangedWeaponKinds.Of(WithDamage("{\"Energy\":3}"), plain, null), "The template's weapon damage");
        Assert.AreEqual(RangedWeaponKind.Firearm, RangedWeaponKinds.Of(WithDamage("{\"Bashing\":3,\"Energy\":0}"), plain, null),
            "An Energy entry of 0 isn't energy");
    }

    [TestMethod]
    [DataRow(RangedWeaponKind.Bow, MapEffectNames.Arrow)]
    [DataRow(RangedWeaponKind.Crossbow, MapEffectNames.Bolt)]
    [DataRow(RangedWeaponKind.Firearm, MapEffectNames.Tracer)]
    [DataRow(RangedWeaponKind.Energy, MapEffectNames.Beam)]
    [DataRow(RangedWeaponKind.Thrown, MapEffectNames.Thrown)]
    [DataRow(RangedWeaponKind.Unknown, MapEffectNames.Shot)]
    public void DefaultShot_Kind_ItsEffect(RangedWeaponKind kind, string expected) =>
        Assert.AreEqual(expected, MapEffectChoice.DefaultShot(kind));

    // ----- Defaults, and settings winning over them -----

    [TestMethod]
    public void Ranged_NoSettings_TheKindsDefaultAndThePlainImpact()
    {
        Assert.AreEqual((MapEffectNames.Arrow, MapEffectNames.Impact, (string?)null),
            MapEffectChoice.Ranged(new RangedWeaponProperties(), new AmmunitionProperties(), kind: RangedWeaponKind.Bow));
        Assert.AreEqual((MapEffectNames.Thrown, MapEffectNames.Explosion, (string?)null),
            MapEffectChoice.Ranged(null, null, area: true, kind: RangedWeaponKind.Thrown), "A grenade: thrown, then it explodes");
    }

    [TestMethod]
    public void Ranged_ExplicitSettings_WinOverTheKindsDefault()
    {
        var weapon = new RangedWeaponProperties { ShotEffect = "beam" };
        var round = new AmmunitionProperties { ShotEffect = "shot" };
        var silent = new AmmunitionProperties { ShotEffect = "none" };

        Assert.AreEqual(MapEffectNames.Beam, MapEffectChoice.Ranged(weapon, null, kind: RangedWeaponKind.Bow).Shot, "The weapon's setting");
        Assert.AreEqual(MapEffectNames.Shot, MapEffectChoice.Ranged(weapon, round, kind: RangedWeaponKind.Bow).Shot, "The round's over the weapon's");
        Assert.IsNull(MapEffectChoice.Ranged(null, silent, kind: RangedWeaponKind.Firearm).Shot, "\"none\" still plays nothing");
    }

    [TestMethod]
    public void BuildRanged_BowWithoutSettings_CarriesAnArrow_RifleWithASetting_KeepsIt()
    {
        InitServices();
        var character = Characters.Create(Alice);
        var bow = new ItemTemplate
        {
            Id = 9301, Name = "Long bow", ItemType = ItemType.Weapon, WeaponType = WeaponType.Bow, EquipmentSlot = EquipmentSlot.MainHand,
            DamageClass = 1, CustomProperties = new RangedWeaponProperties { IsRangedWeapon = true, RangedSkill = "archery", AmmoType = "Arrow", Capacity = 1 }.ToJson()
        };
        var rifle = new ItemTemplate
        {
            Id = 9302, Name = "Rifle", ItemType = ItemType.Weapon, WeaponType = WeaponType.Rifle, EquipmentSlot = EquipmentSlot.OffHand,
            DamageClass = 1, CustomProperties = new RangedWeaponProperties { IsRangedWeapon = true, RangedSkill = "rifle", AmmoType = "5mm", Capacity = 30, ShotEffect = "beam" }.ToJson()
        };
        var items = new List<CharacterItem>
        {
            new() { Id = Guid.NewGuid(), ItemTemplateId = bow.Id, Template = bow, IsEquipped = true, EquippedSlot = EquipmentSlot.MainHand,
                CustomProperties = "{\"loadedAmmo\":1,\"loadedAmmoType\":\"Arrow\"}" },
            new() { Id = Guid.NewGuid(), ItemTemplateId = rifle.Id, Template = rifle, IsEquipped = true, EquippedSlot = EquipmentSlot.OffHand,
                CustomProperties = "{\"loadedAmmo\":5,\"loadedAmmoType\":\"5mm\"}" }
        };
        var options = AttackOptions.ForCharacter(character, items, [bow, rifle]);

        var arrow = options.BuildRanged(options.RangedWeapons.Single(r => r.Name == "Long bow")).With(new AttackChoices());
        var beam = options.BuildRanged(options.RangedWeapons.Single(r => r.Name == "Rifle")).With(new AttackChoices());

        Assert.AreEqual(new MapShotEffects(MapEffectNames.Arrow, MapEffectNames.Impact, null, null), arrow.MapEffects);
        Assert.AreEqual(MapEffectNames.Beam, beam.MapEffects!.Shot, "The rifle's own setting wins over the tracer");
    }

    [TestMethod]
    public async Task ForExchangeAsync_AttackWithoutCarriedEffects_LooksUpTheKind()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, (w.Shooter, 1.5, 1.5), (w.Target, 8.5, 1.5));
        var crossbow = await Templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Heavy crossbow", ItemType = ItemType.Weapon, WeaponType = WeaponType.Crossbow, DamageClass = 1,
            CustomProperties = new RangedWeaponProperties { IsRangedWeapon = true, RangedSkill = "crossbow-heavy", AmmoType = "Heavy bolt" }.ToJson()
        });
        var attack = new TargetingAttackerData { ActionType = TargetingActionType.RangedAttack, SkillAS = 12, WeaponTemplateId = crossbow.Id };

        var hit = await Publisher.ForExchangeAsync(Resolved(w, attack, hit: true));
        var miss = await Publisher.ForExchangeAsync(Resolved(w, attack, hit: false));

        CollectionAssert.AreEqual(new[] { MapEffectNames.Bolt, MapEffectNames.Impact }, hit.Select(e => e.Effect).ToArray());
        CollectionAssert.AreEqual(new[] { MapEffectNames.Bolt, MapEffectNames.Miss }, miss.Select(e => e.Effect).ToArray(), "The miss stays as it was");
    }

    private static TargetingInteraction Resolved(World w, TargetingAttackerData attack, bool hit) => new()
    {
        TableId = w.TableId,
        AttackerId = w.Shooter,
        AttackerName = "Alia",
        DefenderId = w.Target,
        DefenderName = "Brigand",
        State = TargetingState.Resolved,
        AttackerData = attack,
        Resolution = new TargetingResolutionData { IsHit = hit }
    };

    [TestMethod]
    [DataRow(MapEffectNames.Arrow)]
    [DataRow(MapEffectNames.Bolt)]
    [DataRow(MapEffectNames.Tracer)]
    [DataRow(MapEffectNames.Thrown)]
    public void ForViewer_NewTravellingEffectFromAHiddenNpc_PlayerGetsNothing(string effect)
    {
        Guid alice = Guid.NewGuid(), hidden = Guid.NewGuid();
        var message = new MapEffectMessage { SceneId = 7, Effect = effect, From = new MapEffectPoint(5, 1, hidden), To = new MapEffectPoint(1, 1, alice) };

        Assert.IsTrue(MapEffectNames.Travels(effect));
        Assert.IsNull(MapEffectVisibility.ForViewer(message, 7, new HashSet<Guid> { alice }), "Where the hidden shooter stands never reaches the player");
        Assert.IsNotNull(MapEffectVisibility.ForViewer(message, 7, new HashSet<Guid> { alice, hidden }));
    }

    [TestMethod]
    public void AtAPoint_LeavesOutWhatTravelsAndNone()
    {
        var names = MapEffectNames.AtAPoint.Select(k => k.Name).ToList();

        CollectionAssert.IsSubsetOf(new[] { MapEffectNames.Impact, MapEffectNames.Explosion, MapEffectNames.Heal, MapEffectNames.Aura, MapEffectNames.Miss }, names);
        Assert.IsFalse(names.Any(MapEffectNames.Travels));
        CollectionAssert.DoesNotContain(names, MapEffectNames.None);
    }

    // ----- A hit effect plays at a point (review round 1) -----

    [TestMethod]
    public void ForImpact_PointEffectsAndNone()
    {
        var names = MapEffectNames.ForImpact.Select(k => k.Name).ToList();

        CollectionAssert.IsSubsetOf(new[] { MapEffectNames.Impact, MapEffectNames.Explosion, MapEffectNames.Aura, MapEffectNames.None }, names);
        Assert.IsFalse(names.Any(MapEffectNames.Travels), "The hit select offers nothing that travels");
    }

    [TestMethod]
    public void Ranged_HitEffectThatTravels_CountsAsUnset()
    {
        var weapon = new RangedWeaponProperties { IsRangedWeapon = true, ImpactEffect = "arrow" };
        Assert.AreEqual(MapEffectNames.Impact, MapEffectChoice.Ranged(weapon, null).Impact, "Stored before saving refused it: the default plays");

        var ammo = new AmmunitionProperties { IsAmmunition = true, ImpactEffect = "Beam" };
        weapon.ImpactEffect = "heal";
        Assert.AreEqual(MapEffectNames.Heal, MapEffectChoice.Ranged(weapon, ammo).Impact, "The round's travelling one is skipped, the weapon's used");
    }

    [TestMethod]
    [DataRow(false, "arrow", true)]
    [DataRow(false, "tracer", true)]
    [DataRow(true, "thrown", true)]
    [DataRow(true, "Beam", true)]
    [DataRow(false, "heal", false)]
    [DataRow(true, "none", false)]
    [DataRow(false, null, false)]
    public async Task ItemTemplate_HitEffect_ThatTravelsIsRefused(bool ammo, string? impact, bool refused)
    {
        InitServices();
        var template = await Portal<GameMechanics.Items.ItemTemplateEdit>().CreateAsync();
        template.Name = "Test";
        if (ammo)
        {
            template.ItemType = ItemType.Ammunition;
            template.SetAmmoSettings(new AmmunitionProperties { AmmoType = "Arrow", ImpactEffect = impact });
        }
        else
        {
            template.ItemType = ItemType.Weapon;
            template.WeaponType = WeaponType.Bow;
            template.SetRangedSettings(new RangedWeaponProperties { ImpactEffect = impact });
        }

        var broken = template.BrokenRulesCollection.Any(r => r.Description == MapEffectNames.ImpactTravels);

        Assert.AreEqual(refused, broken);
    }

    [TestMethod]
    [DataRow(ItemType.Weapon, WeaponType.Bow, MapEffectNames.Arrow)]
    [DataRow(ItemType.Implant, WeaponType.Pistol, MapEffectNames.Tracer)]
    [DataRow(ItemType.Implant, WeaponType.Crossbow, MapEffectNames.Bolt)]
    public async Task DefaultShotEffect_WeaponOrImplant_TheKindsDefault(ItemType itemType, WeaponType weaponType, string expected)
    {
        InitServices();
        var template = await Portal<GameMechanics.Items.ItemTemplateEdit>().CreateAsync();
        template.ItemType = itemType;
        template.WeaponType = weaponType;

        Assert.AreEqual(expected, template.DefaultShotEffect(new RangedWeaponProperties { IsRangedWeapon = true }));
    }

    // ----- Effect templates name a map effect (question 47) -----

    private static EffectTemplateDto NewTemplate(string name, string? mapEffect = null, string? color = null) => new()
    {
        Name = name, EffectType = EffectType.Buff, DurationType = DurationType.Rounds, DefaultDurationValue = 3,
        StateJson = "{}", MapEffect = mapEffect, MapEffectColor = color
    };

    [TestMethod]
    public async Task EffectTemplateCreator_MapEffect_StoredNormalizedAndRead()
    {
        InitServices();
        SignInAsGm();

        var id = (await Portal<EffectTemplateCreator>().ExecuteAsync(NewTemplate("Blessing", " Aura ", "B388FF"))).TemplateId;

        var stored = await EffectTemplates.GetTemplateAsync(id);
        Assert.AreEqual(("aura", "#b388ff"), (stored!.MapEffect, stored.MapEffectColor));
        var template = (await EffectTemplateList.GetAllAsync(Portal<EffectTemplateList>())).Single(t => t.Id == id);
        Assert.AreEqual(("aura", "#b388ff"), (template.MapEffect, template.MapEffectColor), "The library's read-only template carries it");
    }

    [TestMethod]
    [DataRow("arrow", null, EffectTemplateRules.BadMapEffect)]
    [DataRow("beam", null, EffectTemplateRules.BadMapEffect)]
    [DataRow("fire ball", null, EffectTemplateRules.BadMapEffect)]
    [DataRow("heal", "green", EffectTemplateRules.BadMapEffectColor)]
    public async Task EffectTemplateCreator_BadMapEffect_Refused(string effect, string? color, string message)
    {
        InitServices();
        SignInAsGm();

        var refused = await Assert.ThrowsAsync<DataPortalException>(() => Portal<EffectTemplateCreator>().ExecuteAsync(NewTemplate("Odd", effect, color)));

        Assert.AreEqual(message, refused.BusinessExceptionMessage);
    }

    [TestMethod]
    [DataRow(null, "#fff", null, null)]
    [DataRow("none", "#fff", null, null)]
    [DataRow("", null, null, null)]
    [DataRow("explosion", "", "explosion", null)]
    [DataRow("sparkle", null, "sparkle", null)]
    public void CheckMapEffect_NoneOrAName_StoredAs(string? effect, string? color, string? expectedEffect, string? expectedColor) =>
        Assert.AreEqual((expectedEffect, expectedColor), EffectTemplateRules.CheckMapEffect(effect, color));

    [TestMethod]
    public async Task EffectTemplateUpdater_ChangesAndClearsTheMapEffect()
    {
        InitServices();
        SignInAsGm();
        var id = (await Portal<EffectTemplateCreator>().ExecuteAsync(NewTemplate("Blessing", "aura"))).TemplateId;

        var change = NewTemplate("Blessing", "heal", "#0f0");
        change.Id = id;
        await Portal<EffectTemplateUpdater>().ExecuteAsync(change);
        Assert.AreEqual(("heal", "#0f0"), ((await EffectTemplates.GetTemplateAsync(id))!.MapEffect, (await EffectTemplates.GetTemplateAsync(id))!.MapEffectColor));

        var clear = NewTemplate("Blessing");
        clear.Id = id;
        await Portal<EffectTemplateUpdater>().ExecuteAsync(clear);
        Assert.IsNull((await EffectTemplates.GetTemplateAsync(id))!.MapEffect);
    }

    [TestMethod]
    public async Task EffectForm_FromATemplate_CarriesItsMapEffectBothWays()
    {
        InitServices();
        var dto = NewTemplate("Blessing", "aura", "#b388ff");
        dto.Id = 77;
        var template = await Portal<EffectTemplate>().FetchAsync(dto);

        var form = new EffectForm();
        form.ApplyTemplate(template);
        var back = form.ToTemplateDto();

        Assert.AreEqual(("aura", "#b388ff"), (form.MapEffect, form.MapEffectColor));
        Assert.AreEqual(("aura", "#b388ff"), (back.MapEffect, back.MapEffectColor));
    }

    // ----- Played when a template is put on someone -----

    private Task AddEffectAsync(World w, int characterId, string? mapEffect, string? color = null, Guid? effectId = null) =>
        Portal<EffectSetter>().ExecuteAsync(w.TableId, characterId, effectId, EffectType.Buff, "Blessing", "", "{}", (long?)30, true,
            (string?)null, mapEffect, color);

    [TestMethod]
    public async Task EffectSetter_NewEffectWithAMapEffect_PlaysAtTheTokenOnceSaved()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, (w.Shooter, 1.5, 1.5), (w.Target, 6.5, 3.5));
        var received = Listen(w.TableId, out var subscription);
        using var _ = subscription;
        SignInAsGm();

        await AddEffectAsync(w, w.Target, "aura", "#B388FF");

        Assert.IsTrue((await Characters.FetchAsync(w.Target)).Effects.Any(e => e.Name == "Blessing"));
        var played = received.Single();
        Assert.AreEqual(MapEffectNames.Aura, played.Effect);
        Assert.AreEqual(sceneId, played.SceneId);
        Assert.AreEqual((6.5, 3.5), (played.From!.X, played.From.Y));
        Assert.AreEqual(await TokenIdAsync(sceneId, w.Target), played.From.TokenId, "Anchored at the token: seen only by who sees it");
        Assert.IsNull(played.To);
        Assert.AreEqual("#b388ff", played.Color);
    }

    [TestMethod]
    public async Task EffectSetter_NothingToPlayOrNowhere_EffectStillAddedNothingPlayed()
    {
        var w = await SetupAsync();
        var received = Listen(w.TableId, out var subscription);
        using var _ = subscription;
        SignInAsGm();

        await AddEffectAsync(w, w.Target, "aura"); // no scene up
        await SceneAsync(w.TableId, (w.Shooter, 1.5, 1.5));
        await AddEffectAsync(w, w.Target, "aura"); // no token for it
        await AddEffectAsync(w, w.Shooter, "arrow"); // a name that travels
        await AddEffectAsync(w, w.Shooter, null); // none

        Assert.AreEqual(0, received.Count);
        Assert.IsTrue((await Characters.FetchAsync(w.Target)).Effects.Any(e => e.Name == "Blessing"), "Added all the same");
        Assert.IsTrue((await Characters.FetchAsync(w.Shooter)).Effects.Any(e => e.Name == "Blessing"));
    }

    [TestMethod]
    public async Task EffectSetter_ChangingAnEffect_PlaysNothing()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, (w.Target, 6.5, 3.5));
        SignInAsGm();
        await AddEffectAsync(w, w.Target, null);
        var id = (await Characters.FetchAsync(w.Target)).Effects.Single(e => e.Name == "Blessing").Id;
        var received = Listen(w.TableId, out var subscription);
        using var _ = subscription;

        await AddEffectAsync(w, w.Target, "aura", effectId: id);

        Assert.AreEqual(0, received.Count, "Only an effect put on someone plays");
    }

    [TestMethod]
    public async Task EffectSetter_Refused_PlaysNothing()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, (w.Outsider, 6.5, 3.5));
        var received = Listen(w.TableId, out var subscription);
        using var _ = subscription;
        SignInAsGm();

        await Assert.ThrowsAsync<DataPortalException>(() => AddEffectAsync(w, w.Outsider, "aura"));

        Assert.AreEqual(0, received.Count);
    }

    // Review round 1: inside an outer unit whose caller catches a failed part and commits the rest (as
    // SceneTriggers' Part() does), an effect whose save failed plays nothing
    [TestMethod]
    public async Task EffectSetter_SaveFailsInsideAnOuterUnitThatCommits_PlaysNothing()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, (w.Shooter, 1.5, 1.5), (w.Target, 6.5, 3.5));
        var received = Listen(w.TableId, out var subscription);
        using var _ = subscription;
        SignInAsGm();
        _failSaveFor = w.Target;

        Exception? caught = null;
        await Services!.GetRequiredService<IUnitOfWork>().RunAsync(async () =>
        {
            try
            {
                await AddEffectAsync(w, w.Target, "aura");
            }
            catch (Exception ex)
            {
                caught = ex; // the caller carries on, and the outer unit commits
            }
            await AddEffectAsync(w, w.Shooter, "heal");
        });

        Assert.IsNotNull(caught, "The save failed");
        _failSaveFor = null;
        Assert.IsFalse((await Characters.FetchAsync(w.Target)).Effects.Any(e => e.Name == "Blessing"), "Never saved");
        Assert.AreEqual(MapEffectNames.Heal, received.Single().Effect, "Only the effect that was saved plays");
        Assert.AreEqual(await TokenIdAsync(sceneId, w.Shooter), received.Single().From!.TokenId);
    }

    [TestMethod]
    public async Task EffectSetter_PublishingFails_EffectStillAdded()
    {
        var w = await SetupAsync(failingEffects: true);
        await SceneAsync(w.TableId, (w.Target, 6.5, 3.5));
        SignInAsGm();

        await AddEffectAsync(w, w.Target, "aura");

        Assert.IsTrue((await Characters.FetchAsync(w.Target)).Effects.Any(e => e.Name == "Blessing"), "Never fails the change");
        Assert.AreEqual(1, ((FailingEffects)Services!.GetRequiredService<IMapEffectService>()).Attempts, "It tried once the effect was saved");
    }

    // Review round 2: the batch's publish reads the scene once and builds each character's message from it
    [TestMethod]
    public async Task PlayTemplateEffectAsync_SeveralCharacters_OneMessageForEachWithAToken()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, (w.Shooter, 1.5, 1.5), (w.Target, 6.5, 3.5));
        var received = Listen(w.TableId, out var subscription);
        using var _ = subscription;

        await Publisher.PlayTemplateEffectAsync(w.TableId, [w.Shooter, w.Target, w.Outsider, w.Target], "Aura", "#FFD54F");
        await Publisher.PlayTemplateEffectAsync(w.TableId, [w.Shooter], "arrow", null);

        CollectionAssert.AreEquivalent(new[] { await TokenIdAsync(sceneId, w.Shooter), await TokenIdAsync(sceneId, w.Target) },
            received.Select(m => m.From!.TokenId).ToArray(), "One each; none without a token, none for a name that travels");
        Assert.IsTrue(received.All(m => m.SceneId == sceneId && m.Effect == MapEffectNames.Aura && m.Color == "#ffd54f"));
    }

    [TestMethod]
    public async Task OnCharacterAsync_HiddenNpc_OnlyForWhoWasSentItsToken()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, (w.Shooter, 1.5, 1.5), (w.HiddenNpc, 6.5, 3.5));

        var message = (await Publisher.OnCharacterAsync(w.TableId, w.HiddenNpc, "aura"))!;
        var aliceToken = await TokenIdAsync(sceneId, w.Shooter);
        var hiddenToken = await TokenIdAsync(sceneId, w.HiddenNpc);

        Assert.IsNull(MapEffectVisibility.ForViewer(message, sceneId, new HashSet<Guid> { aliceToken }), "A player isn't sent where the hidden NPC is");
        Assert.IsNotNull(MapEffectVisibility.ForViewer(message, sceneId, new HashSet<Guid> { aliceToken, hiddenToken }), "The GM is");
    }

    [TestMethod]
    public async Task BatchAddEffect_TemplatesMapEffect_PlaysForEachTokenThatGotIt()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, (w.Shooter, 1.5, 1.5), (w.Target, 6.5, 3.5));
        var received = Listen(w.TableId, out var subscription);
        using var _ = subscription;
        await Services!.GetRequiredService<ITimeEventPublisher>().ConnectAsync();
        SignInAsGm();

        var result = await Services!.GetRequiredService<BatchActionService>().AddEffectAsync(new BatchActionRequest
        {
            TableId = w.TableId,
            CharacterIds = [w.Shooter, w.Target, w.HiddenNpc],
            ActionType = BatchActionType.EffectAdd,
            EffectName = "Blessing",
            EffectType = EffectType.Buff,
            DurationSeconds = 30,
            BehaviorStateJson = "{}",
            MapEffect = "heal",
            MapEffectColor = "#0f0"
        });

        Assert.AreEqual(3, result.SuccessIds.Count);
        Assert.AreEqual(2, received.Count, "The hidden NPC has no token up: nothing for it");
        Assert.IsTrue(received.All(m => m.Effect == MapEffectNames.Heal && m.Color == "#0f0"));
    }
}
