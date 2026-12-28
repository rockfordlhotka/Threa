using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects;
using GameMechanics.Map;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Powers;
using GameMechanics.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Powers on a place (design/POWERS.md "Built (stage 7)", decision 11): a cast draws a scene region whose automatic
/// trigger does the power to whoever is in it, and the table's clock takes it away when it runs out or its concentration
/// is gone.
/// </summary>
[TestClass]
public class PowerPlaceTests : TestBase
{
    private const long Start = 100_000;
    private const double Mps = 1.5;
    private static readonly string Fire = PowerPools.Mana("fire");
    private readonly DeterministicDiceRoller _dice = new DeterministicDiceRoller().SetDefaults();

    /// <summary>Records the map effects published.</summary>
    private sealed class CapturedEffects : IMapEffectService
    {
        public List<MapEffectMessage> Published { get; } = [];
        public void Publish(MapEffectMessage message) => Published.Add(message);
        public IDisposable Subscribe(Guid tableId, Action<MapEffectMessage> onMessage) => throw new NotSupportedException();
    }

    private readonly CapturedEffects _effects = new();

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
        services.AddSingleton<IMapEffectService>(_effects);
    }

    private IDataPortal<CharacterEdit> Characters => Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
    private ITableDal Tables => Services!.GetRequiredService<ITableDal>();
    private ISceneDal Scenes => Services!.GetRequiredService<ISceneDal>();
    private PowerCastingService Casting => Services!.GetRequiredService<PowerCastingService>();
    private TableTimeService Clock => Services!.GetRequiredService<TableTimeService>();

    private Guid _tableId;
    private int _sceneId;
    private int ScorchedId { get; set; }

    /// <summary>
    /// A table (GM 42), the effect template "Scorched" (a debuff, 3 rounds), the power "Fire Field" (2 fire mana, TV 8, a
    /// place: a circle of 3 m radius at Range 3, lasting 1 minute, Scorched and Energy damage base 2 on whoever is in it,
    /// as <paramref name="power"/> changes it), and the caster Alia (of <paramref name="playerId"/>) with Fire Mana 5 and
    /// Fire Field 3.
    /// </summary>
    private async Task<CharacterEdit> CasterAsync(Action<PowerSettings>? power = null, int playerId = 42)
    {
        InitServices();
        var templates = Services!.GetRequiredService<IEffectTemplateDal>();
        var scorched = await templates.SaveTemplateAsync(new EffectTemplateDto
        {
            Name = "Scorched", EffectType = EffectType.Debuff, DurationType = DurationType.Rounds, DefaultDurationValue = 3,
            StateJson = new EffectState().Serialize()
        });
        ScorchedId = scorched.Id;
        var settings = new PowerSettings
        {
            PoolCosts = [new PowerPoolCost { Pool = Fire, Amount = 2 }],
            Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 },
            Delivery = new PowerDelivery
            {
                Kind = PowerDeliveryKind.Place, Range = 3, AreaMeters = 3, PlaceSeconds = 60
            },
            Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2, EffectTemplateId = scorched.Id },
            Lasting = new PowerLasting { Kind = PowerLastingKind.Duration },
            Tags = [PowerTags.Magical]
        };
        power?.Invoke(settings);
        await Services!.GetRequiredService<ISkillDal>().SaveSkillAsync(new Skill
        {
            Id = "field", Name = "Fire Field", Category = SkillCategory.Spell, PrimaryAttribute = "WIL", IsMagic = true,
            Untrained = 7, Trained = 4, Power = settings
        });

        var table = Tables.GetBlank();
        table.Name = "Keep";
        table.GameMasterId = 42;
        table.Status = TableStatus.Active;
        table.StartTimeSeconds = Start;
        table = await Tables.SaveTableAsync(table);
        _tableId = table.Id;

        return await CharacterAsync("Alia", playerId, ("Fire Mana", 5), ("Fire Field", 3));
    }

    private async Task<CharacterEdit> CharacterAsync(string name, int playerId, params (string Skill, int Level)[] skills)
    {
        var character = Characters.Create(playerId);
        character.Name = name;
        foreach (var (skillName, level) in skills)
        {
            var skill = await character.Skills.AddSkillAsync(skillName, Services!.GetRequiredService<IDataPortal<Reference.SkillList>>(),
                Services!.GetRequiredService<IChildDataPortal<SkillEdit>>());
            skill.Level = level;
        }
        character = await character.SaveAsync();
        await Tables.AddCharacterToTableAsync(new TableCharacter { TableId = _tableId, CharacterId = character.Id, PlayerId = playerId, CharacterName = name });
        character = await Characters.FetchAsync(character.Id);
        character.ActionPoints.Available = 6;
        return await character.SaveAsync();
    }

    /// <summary>Puts up a 60 × 20 scene (1.5 m squares) with these tokens (positions in squares).</summary>
    private async Task SceneAsync(params (int CharacterId, double X, double Y)[] tokens)
    {
        var scene = await Scenes.AddSceneAsync(new SceneDto
        {
            TableId = _tableId,
            Name = "Field",
            Document = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 60, HeightSquares = 20, MetersPerSquare = Mps } }
        });
        foreach (var (id, x, y) in tokens)
            await Scenes.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = id, Name = $"#{id}", X = x, Y = y });
        await Tables.SetActiveSceneAsync(_tableId, scene.Id);
        _sceneId = scene.Id;
    }

    /// <summary>Alia at (2, 2); Bo at (5, 2), 4.5 m off; Cy well off at (14, 2).</summary>
    private async Task<(CharacterEdit Alia, CharacterEdit Bo, CharacterEdit Cy)> FieldAsync(Action<PowerSettings>? power = null)
    {
        var alia = await CasterAsync(power);
        var bo = await CharacterAsync("Bo", 43);
        var cy = await CharacterAsync("Cy", 44);
        await SceneAsync((alia.Id, 2, 2), (bo.Id, 5, 2), (cy.Id, 14, 2));
        return (alia, bo, cy);
    }

    private void CastTotal(CharacterEdit caster, int total) =>
        _dice.Queue4dFPlusResults(total - PowerCasting.Find(caster, "field")!.Skill.AbilityScore);

    private static CastRequest Field(CastArea? area) => new()
    {
        SkillId = "field",
        Area = area,
        Cost = ActionCost.For(ActionCostType.TwoAP)
    };

    private async Task<List<MapRegionDto>> PlacesAsync() =>
        (await Scenes.GetSceneAsync(_sceneId)).Document.Regions.Where(r => r.Power != null).ToList();

    // ----- casting -----

    [TestMethod]
    public async Task Cast_Place_DrawsARegionWhoseTriggersDoThePower()
    {
        var (alia, bo, _) = await FieldAsync();
        CastTotal(alia, 12); // SV 4

        var outcome = await Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id)));

        Assert.IsTrue(outcome.Succeeded, outcome.Message);
        var region = (await PlacesAsync()).Single();
        Assert.AreEqual("Alia's Fire Field", region.Name);
        Assert.AreEqual(MapRegionShape.Circle, region.Shape);
        Assert.AreEqual(5, region.Points[0].X, 1e-9);
        Assert.AreEqual(2, region.Radius, 1e-9, "3 m on 1.5 m squares");
        Assert.AreEqual(alia.Id, region.Power!.CasterId);
        Assert.AreEqual(Start + 60, region.Power.EndsAtSeconds);
        CollectionAssert.AreEquivalent(new[] { MapTriggerWhen.TokenEnters, MapTriggerWhen.TokenEndsRoundInside },
            region.Triggers.Select(t => t.When).ToList());
        Assert.IsTrue(region.Triggers.All(t => t.Automatic && t.Armed && t.Who == MapTriggerWho.Anyone));
        Assert.IsTrue(region.Triggers.All(t => t.EffectTemplateId == ScorchedId));
        // The cast's SV 4 + base 2, fixed as it is cast (stage 24's damage: armor absorbs)
        Assert.IsTrue(region.Triggers.All(t => t.DamageSV == 6 && t.DamageType == "Energy"));
        StringAssert.Contains(outcome.Message, "for 1 minute");
        // Paid once, as any cast
        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(3, alia.Pool(Fire)!.Current);
    }

    [TestMethod]
    public async Task Cast_Place_WhoeverIsInItIsActedOnAtOnce()
    {
        var (alia, bo, cy) = await FieldAsync();
        CastTotal(alia, 12);

        await Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id)));

        bo = await Characters.FetchAsync(bo.Id);
        Assert.IsTrue(bo.Effects.Any(e => e.Name == "Scorched"), "Bo is in it");
        Assert.IsTrue(bo.Fatigue.PendingDamage + bo.Vitality.PendingDamage > 0, "and takes its damage");
        cy = await Characters.FetchAsync(cy.Id);
        Assert.IsFalse(cy.Effects.Any(e => e.Name == "Scorched"), "Cy is well off");
    }

    [TestMethod]
    public async Task Cast_PlaceOfDifficultTerrainWithDamage_DoesBoth()
    {
        var (alia, bo, _) = await FieldAsync(p => p.Delivery.PlaceTerrain = MapTerrain.Difficult);
        CastTotal(alia, 12);

        await Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id)));

        bo = await Characters.FetchAsync(bo.Id);
        Assert.IsTrue(bo.Fatigue.PendingDamage + bo.Vitality.PendingDamage > 0);
        Assert.IsTrue(MapMovement.Measure((await Scenes.GetSceneAsync(_sceneId)).Document, [(2, 2), (5, 2)]).Difficult);
    }

    [TestMethod]
    public async Task Cast_PlaceOfImpassableGround_StopsMovesUntilItEndsAndLetsOutWhoIsIn()
    {
        var (alia, bo, _) = await FieldAsync(p => p.Delivery.PlaceTerrain = MapTerrain.Impassable);
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id)));

        StringAssert.Contains(outcome.Message, "impassable ground");
        var doc = (await Scenes.GetSceneAsync(_sceneId)).Document;
        Assert.AreEqual(WallMessages.GroundInTheWay, MapMoves.Walk(doc, [(1, 2), (9, 2)]).Reason);
        Assert.IsNull(MapMoves.Walk(doc, [(5, 2), (9, 2)]).Reason, "Bo, caught in the middle of it, walks out");
        Assert.IsTrue((await Characters.FetchAsync(bo.Id)).Effects.Any(e => e.Name == "Scorched"), "it acts on Bo at once");

        await Clock.AdvanceTimeAsync(_tableId, 60);

        doc = (await Scenes.GetSceneAsync(_sceneId)).Document;
        Assert.IsNull(MapMoves.Walk(doc, [(1, 2), (9, 2)]).Reason);
    }

    [TestMethod]
    public async Task Cast_PlaceActingOnlyAtARoundsEnd_ActsWhenTheRoundEnds()
    {
        var (alia, bo, _) = await FieldAsync(p => p.Delivery.PlaceWhen = PowerPlaceWhen.EndsRoundInside);
        CastTotal(alia, 12);

        await Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id)));
        Assert.IsFalse((await Characters.FetchAsync(bo.Id)).Effects.Any(e => e.Name == "Scorched"), "not as it is cast");

        await Clock.AdvanceRoundsAsync(_tableId);

        Assert.IsTrue((await Characters.FetchAsync(bo.Id)).Effects.Any(e => e.Name == "Scorched"));
    }

    [TestMethod]
    public async Task Cast_PlaceSucceeds_PlaysAnExplosionOverIt()
    {
        var (alia, bo, _) = await FieldAsync();
        CastTotal(alia, 12);

        await Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id)));

        var blast = _effects.Published.Single(m => m.Effect == MapEffectNames.Explosion);
        Assert.AreEqual(5, blast.From!.X, 1e-9);
    }

    [TestMethod]
    public async Task Cast_InvisiblePlace_NotOnPlayersMaps()
    {
        // A silence: only an effect on whoever is in it, set not visible (Rocky 2026-12-16: it isn't seen)
        var (alia, bo, _) = await FieldAsync(p => { p.Outcome.DamageType = null; p.Outcome.BaseDamage = 0; p.Outcome.Visible = false; });
        CastTotal(alia, 12);

        await Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id)));

        Assert.IsFalse((await PlacesAsync()).Single().Power!.Visible);
        var doc = (await Scenes.GetSceneAsync(_sceneId)).Document;
        Assert.AreEqual(0, ScenePlaces.For(doc, gm: false).Count, "never drawn on a player's map, the whole map shown or not");
        Assert.AreEqual(1, ScenePlaces.For(doc, gm: true).Count, "the GM's map has it");
        Assert.IsTrue(_effects.Published.Single(m => m.Effect == MapEffectNames.Explosion).GmOnly, "its cast plays on the GM's map only");
    }

    [TestMethod]
    public async Task Cast_PlaceWithoutDamage_VisibleByDefault()
    {
        // A web: no damage, but seen (visible unless the GM says otherwise)
        var (alia, bo, _) = await FieldAsync(p => { p.Outcome.DamageType = null; p.Outcome.BaseDamage = 0; });
        CastTotal(alia, 12);

        await Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id)));

        Assert.AreEqual(1, ScenePlaces.For((await Scenes.GetSceneAsync(_sceneId)).Document, gm: false).Count);
        Assert.IsFalse(_effects.Published.Single(m => m.Effect == MapEffectNames.Explosion).GmOnly);
    }

    [TestMethod]
    public async Task Trigger_InvisiblePlace_PlaysNoEffectAtTheToken()
    {
        var (alia, bo, _) = await FieldAsync(p => p.Outcome.Visible = false);
        await GiveScorchedAMapEffectAsync();
        CastTotal(alia, 12);

        await Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id)));

        Assert.IsTrue((await Characters.FetchAsync(bo.Id)).Effects.Any(e => e.Name == "Scorched"), "it still acts on Bo");
        Assert.IsFalse(_effects.Published.Any(m => m.Effect == MapEffectNames.Aura),
            "nothing at Bo's token gives away where the unseen place starts");
    }

    [TestMethod]
    public async Task Trigger_VisiblePlace_PlaysTheEffectAtTheToken()
    {
        var (alia, bo, _) = await FieldAsync();
        await GiveScorchedAMapEffectAsync();
        CastTotal(alia, 12);

        await Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id)));

        Assert.IsTrue(_effects.Published.Any(m => m.Effect == MapEffectNames.Aura));
    }

    private async Task GiveScorchedAMapEffectAsync()
    {
        var templates = Services!.GetRequiredService<IEffectTemplateDal>();
        var scorched = await templates.GetTemplateAsync(ScorchedId);
        scorched!.MapEffect = MapEffectNames.Aura;
        await templates.SaveTemplateAsync(scorched);
    }

    [TestMethod]
    public async Task Cast_DarknessPlaceSetInvisible_StillVisible()
    {
        var (alia, bo, _) = await FieldAsync(p => { p.Delivery.PlaceDarkness = true; p.Outcome.Visible = false; });
        CastTotal(alia, 12);

        await Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id)));

        Assert.IsTrue((await PlacesAsync()).Single().Power!.Visible, "darkness is seen");
    }

    [TestMethod]
    public async Task Cast_PlaceFails_NothingDrawn()
    {
        var (alia, bo, _) = await FieldAsync();
        CastTotal(alia, 7);

        var outcome = await Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id)));

        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual(0, (await PlacesAsync()).Count);
        Assert.IsFalse(_effects.Published.Any());
        Assert.AreEqual(3, (await Characters.FetchAsync(alia.Id)).Pool(Fire)!.Current, "a failed cast still spends");
    }

    [TestMethod]
    public async Task Cast_PlaceOutOfRange_RefusedAndNothingPaid()
    {
        var (alia, _, cy) = await FieldAsync();

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(
            () => Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: cy.Id))));

        StringAssert.Contains(ex.Message, "out of range");
        Assert.AreEqual(5, (await Characters.FetchAsync(alia.Id)).Pool(Fire)!.Current);
    }

    [TestMethod]
    public async Task Cast_PlaceCone_DrawsAPolygonFromTheCaster()
    {
        var (alia, bo, _) = await FieldAsync(p =>
        {
            p.Delivery.AreaShape = PowerAreaShape.Cone;
            p.Delivery.AreaMeters = 9;
        });
        CastTotal(alia, 12);

        await Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id)));

        var region = (await PlacesAsync()).Single();
        Assert.AreEqual(MapRegionShape.Polygon, region.Shape);
        Assert.IsTrue(region.Points.Count >= 3);
        Assert.IsTrue(RegionTriggers.Inside((await Scenes.GetSceneAsync(_sceneId)).Document, region, 5, 2), "Bo's square is in it");
    }

    [TestMethod]
    public async Task Cast_PlaceOfDarknessAndDifficultGround_TheRegionCarriesThem()
    {
        var (alia, bo, _) = await FieldAsync(p =>
        {
            p.Outcome = new PowerOutcome();
            p.Delivery.PlaceDarkness = true;
            p.Delivery.PlaceTerrain = MapTerrain.Difficult;
        });
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Field(new CastArea(X: 5, Y: 2)));

        var region = (await PlacesAsync()).Single();
        Assert.IsTrue(region.Darkness);
        Assert.AreEqual(MapTerrain.Difficult, region.Terrain);
        StringAssert.Contains(outcome.Message, "magical darkness");
    }

    [TestMethod]
    public async Task Cast_PlaceWithoutAMap_TheGmIsToldToApplyItByHand()
    {
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id)));

        Assert.IsTrue(outcome.Succeeded);
        StringAssert.Contains(outcome.GmMessage, "no battle map");
        StringAssert.Contains(outcome.GmMessage, "around Bo");
        Assert.IsFalse((await Characters.FetchAsync(bo.Id)).Effects.Any(e => e.Name == "Scorched"));
    }

    [TestMethod]
    public async Task Cast_SubtlePlace_TheRegionDoesntNameItsCaster()
    {
        var (alia, bo, _) = await FieldAsync(p => p.Requirements = new PowerRequirements { Gestures = true });
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id)) with { SkipGestures = true });

        Assert.IsTrue(outcome.Subtle);
        Assert.AreEqual("Fire Field", (await PlacesAsync()).Single().Name);
        Assert.IsNotNull(outcome.PlayersMessage);
        Assert.IsFalse(outcome.PlayersMessage!.Contains("Alia"), outcome.PlayersMessage);
    }

    [TestMethod]
    public async Task Cast_CircleOverItsCaster_CaughtWithAWarning()
    {
        var (alia, _, _) = await FieldAsync();
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: alia.Id)));

        StringAssert.Contains(outcome.Message, PowerCasting.CaughtWarning("Alia", "Fire Field"));
        Assert.IsTrue((await Characters.FetchAsync(alia.Id)).Effects.Any(e => e.Name == "Scorched"));
    }

    // ----- how long it lasts -----

    [TestMethod]
    public async Task Place_WithADuration_EndsWhenTheTableClockReachesIt()
    {
        var (alia, bo, _) = await FieldAsync(p => p.Delivery.PlaceSeconds = 6);
        CastTotal(alia, 12);
        await Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id)));

        await Clock.AdvanceRoundsAsync(_tableId);
        Assert.AreEqual(1, (await PlacesAsync()).Count, "3 of its 6 seconds gone");
        await Clock.AdvanceRoundsAsync(_tableId);

        Assert.AreEqual(0, (await PlacesAsync()).Count);
    }

    [TestMethod]
    public async Task Place_WithADuration_ATimeSkipPastItEndsIt()
    {
        var (alia, bo, _) = await FieldAsync();
        CastTotal(alia, 12);
        await Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id)));

        await Clock.AdvanceTimeAsync(_tableId, 3600);

        Assert.AreEqual(0, (await PlacesAsync()).Count);
    }

    [TestMethod]
    public async Task Place_DrawnAndEnded_EveryViewReloads()
    {
        var (alia, bo, _) = await FieldAsync();
        var updates = new List<MapUpdateMessage>();
        using var subscription = Services!.GetRequiredService<IMapUpdateService>().Subscribe(_tableId, updates.Add);
        CastTotal(alia, 12);

        await Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id)));
        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.VisionChanged), "players' views carry the new place (SceneView.Places)");
        Assert.AreEqual("Alia's Fire Field", ScenePlaces.For((await Scenes.GetSceneAsync(_sceneId)).Document, gm: false).Single().Label,
            "its region, on the hidden Regions layer, is still a place in play");
        updates.Clear();

        await Clock.AdvanceTimeAsync(_tableId, 3600);

        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.VisionChanged), "and drop it when it ends");
    }

    [TestMethod]
    public async Task Place_Sustained_LastsWhileTheConcentrationHolds()
    {
        var (alia, bo, _) = await FieldAsync(p => p.Lasting = new PowerLasting
        {
            Kind = PowerLastingKind.Sustained, SustainTier = PowerSustainTier.Minor
        });
        CastTotal(alia, 12);
        var outcome = await Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id)));
        StringAssert.Contains(outcome.Message, "while it is sustained");
        alia = await Characters.FetchAsync(alia.Id);
        var concentration = alia.Effects.Single(e => e.EffectType == EffectType.Concentration);
        Assert.AreEqual(concentration.Id, (await PlacesAsync()).Single().Power!.SustainId);

        await Clock.AdvanceRoundsAsync(_tableId);
        Assert.AreEqual(1, (await PlacesAsync()).Count, "still held");

        // Alia drops it
        alia = await Characters.FetchAsync(alia.Id);
        alia.Effects.RemoveEffect(alia.Effects.Single(e => e.EffectType == EffectType.Concentration).Id);
        alia = await alia.SaveAsync();
        await Clock.AdvanceRoundsAsync(_tableId);

        Assert.AreEqual(0, (await PlacesAsync()).Count);
    }

    [TestMethod]
    public async Task Place_TheGmsOwnRegions_AreNeverEndedByTheClock()
    {
        var (alia, _, _) = await FieldAsync();
        var scene = await Scenes.GetSceneAsync(_sceneId);
        MapRegionChanges.Add(scene.Document, MapRegionShape.Circle, [10, 10], 2);
        await Scenes.SaveSceneDocumentAsync(scene);

        await Clock.AdvanceTimeAsync(_tableId, 3600);

        Assert.AreEqual(1, (await Scenes.GetSceneAsync(_sceneId)).Document.Regions.Count);
    }

    // ----- the rules -----

    [TestMethod]
    [DataRow(PowerLastingKind.Instant)]
    [DataRow(PowerLastingKind.Toggle)]
    public async Task Cast_PlaceThatDoesntLast_Refused(PowerLastingKind lasting)
    {
        var (alia, bo, _) = await FieldAsync(p => p.Lasting = new PowerLasting { Kind = lasting });

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(
            () => Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id))));

        StringAssert.Contains(ex.Message, "doesn't last");
    }

    [TestMethod]
    public async Task Cast_PlaceRolledAgainstDefense_Refused()
    {
        var (alia, bo, _) = await FieldAsync(p => p.Check = new PowerCheck { Kind = PowerCheckKind.TargetDefense, TV = 8 });

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(
            () => Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id))));

        StringAssert.Contains(ex.Message, "makes no roll");
    }

    [TestMethod]
    public async Task Cast_SustainedPlaceWhoseEffectHasNoDuration_Refused()
    {
        var (alia, bo, _) = await FieldAsync(p => p.Lasting = new PowerLasting { Kind = PowerLastingKind.Sustained });
        var templates = Services!.GetRequiredService<IEffectTemplateDal>();
        var scorched = await templates.GetTemplateAsync(ScorchedId);
        scorched!.DurationType = DurationType.Permanent;
        await templates.SaveTemplateAsync(scorched);

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(
            () => Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id))));

        StringAssert.Contains(ex.Message, "would outlast the place");
    }

    [TestMethod]
    public async Task Cast_PlaceByACasterAheadOfTheTable_EndsOnTheTablesClock()
    {
        var (alia, bo, _) = await FieldAsync(p => p.Delivery.PlaceSeconds = 6);
        alia.CurrentGameTimeSeconds = Start + 30;
        alia = await alia.SaveAsync();
        CastTotal(alia, 12);

        await Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id)));

        Assert.AreEqual(Start + 6, (await PlacesAsync()).Single().Power!.EndsAtSeconds);
    }

    [TestMethod]
    public async Task Cast_PlaceClearOfItsCaster_NoWarning()
    {
        var (alia, bo, _) = await FieldAsync();
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Field(new CastArea(AtCharacterId: bo.Id)));

        Assert.IsFalse(outcome.Message.Contains("caught in"), outcome.Message);
    }

    [TestMethod]
    public void DamageSV_CastsSVPlusBasePlusHalfThePowerPoured()
    {
        var power = new PowerSettings
        {
            VariableCost = true,
            Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Place, AreaMeters = 3, PlaceSeconds = 60 },
            Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2 },
            Pump = new PowerPump { Buys = PowerPumpBuys.Damage }
        };

        Assert.AreEqual(4 + 2 + 2, PowerPlaces.DamageSV(power, 4, 5));
        Assert.AreEqual(2, PowerPlaces.DamageSV(power, -3, 0), "a bare success still deals its base");
        power.Outcome.DamageType = null;
        Assert.IsNull(PowerPlaces.DamageSV(power, 4, 5));
    }

    [TestMethod]
    public void IsReaction_APlace_IsNot()
    {
        var power = new PowerSettings
        {
            Speed = PowerSpeed.Instant,
            Check = new PowerCheck { Kind = PowerCheckKind.FixedTV },
            Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Place, AreaMeters = 3 }
        };

        Assert.IsFalse(PowerReactions.IsReaction(power));
    }
}
