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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Areas and chains (design/POWERS.md "Built (stage 6)", decisions 10, 54 and 76): one cast, paid and rolled once; on a
/// success each target an area catches, or a chain reaches, gets its own exchange (rolled against its defense or
/// resistance) or its own offer, as one target would.
/// </summary>
[TestClass]
public class PowerAreaTests : TestBase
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
    private PowerOfferTracker Offers => Services!.GetRequiredService<PowerOfferTracker>();
    private ITargetingInteractionManager Targeting => Services!.GetRequiredService<ITargetingInteractionManager>();

    private Guid _tableId;

    /// <summary>
    /// A table (GM 42), the effect templates "Scorched" (a debuff) and "Blessed" (a buff), the power "Blast" (2 fire mana,
    /// TV 8, rolled against its targets' defense, Energy damage base 3, an area of 3 m radius at Range 3, as
    /// <paramref name="power"/> changes it), and the caster Alia (of <paramref name="playerId"/>) with Fire Mana 5 and
    /// Blast 3.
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
        var blessed = await templates.SaveTemplateAsync(new EffectTemplateDto
        {
            Name = "Blessed", EffectType = EffectType.Buff, DurationType = DurationType.Rounds, DefaultDurationValue = 3,
            StateJson = new EffectState().Serialize()
        });
        BlessedId = blessed.Id;
        var settings = new PowerSettings
        {
            PoolCosts = [new PowerPoolCost { Pool = Fire, Amount = 2 }],
            Check = new PowerCheck { Kind = PowerCheckKind.TargetDefense, TV = 8 },
            Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Area, Range = 3, AreaMeters = 3 },
            Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 3, EffectTemplateId = scorched.Id },
            Lasting = new PowerLasting { Kind = PowerLastingKind.Instant },
            Tags = [PowerTags.Magical]
        };
        power?.Invoke(settings);
        await Services!.GetRequiredService<ISkillDal>().SaveSkillAsync(new Skill
        {
            Id = "blast", Name = "Blast", Category = SkillCategory.Spell, PrimaryAttribute = "WIL", IsMagic = true,
            Untrained = 7, Trained = 4, Power = settings
        });

        var table = Tables.GetBlank();
        table.Name = "Keep";
        table.GameMasterId = 42;
        table.Status = TableStatus.Active;
        table.StartTimeSeconds = Start;
        table = await Tables.SaveTableAsync(table);
        _tableId = table.Id;

        return await CharacterAsync("Alia", playerId, ("Fire Mana", 5), ("Blast", 3));
    }

    private int BlessedId { get; set; }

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

    /// <summary>Puts up a 60 × 20 scene (1.5 m squares) with these walls and tokens (positions in squares).</summary>
    private async Task SceneAsync(IEnumerable<MapWallDto> walls, params (int CharacterId, double X, double Y)[] tokens)
    {
        var scene = await Scenes.AddSceneAsync(new SceneDto
        {
            TableId = _tableId,
            Name = "Field",
            Document = new MapDocumentDto
            {
                Grid = new MapGridDto { WidthSquares = 60, HeightSquares = 20, MetersPerSquare = Mps },
                Walls = walls.ToList()
            }
        });
        foreach (var (id, x, y) in tokens)
            await Scenes.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = id, Name = $"#{id}", X = x, Y = y });
        await Tables.SetActiveSceneAsync(_tableId, scene.Id);
    }

    private static MapWallDto Wall(double ax, double ay, double bx, double by) =>
        new() { Id = Guid.NewGuid(), A = new() { X = ax, Y = ay }, B = new() { X = bx, Y = by } };

    private void CastTotal(CharacterEdit caster, int total) =>
        _dice.Queue4dFPlusResults(total - PowerCasting.Find(caster, "blast")!.Skill.AbilityScore);

    private static CastRequest Blast(CastArea? area = null, params int[] targetIds) => new()
    {
        SkillId = "blast",
        Area = area,
        TargetIds = targetIds,
        Cost = ActionCost.For(ActionCostType.TwoAP)
    };

    private IReadOnlyList<TargetingInteraction> Exchanges(PowerCastOutcome outcome) =>
        outcome.InteractionIds.Select(id => Targeting.GetInteraction(id)!).ToList();

    /// <summary>Alia at (2, 2); Bo at (6, 2), 6 m off; Cy beside Bo at (7.5, 2); Dee well off at (14, 2).</summary>
    private async Task<(CharacterEdit Alia, CharacterEdit Bo, CharacterEdit Cy, CharacterEdit Dee)> FieldAsync(
        Action<PowerSettings>? power = null, IEnumerable<MapWallDto>? walls = null)
    {
        var alia = await CasterAsync(power);
        var bo = await CharacterAsync("Bo", 43);
        var cy = await CharacterAsync("Cy", 44);
        var dee = await CharacterAsync("Dee", 45);
        await SceneAsync(walls ?? [], (alia.Id, 2, 2), (bo.Id, 6, 2), (cy.Id, 7.5, 2), (dee.Id, 14, 2));
        return (alia, bo, cy, dee);
    }

    // ----- areas -----

    [TestMethod]
    public async Task Cast_AreaAtACharacter_EachCaughtTargetGetsItsOwnExchangeWithTheOneTotal()
    {
        var (alia, bo, cy, _) = await FieldAsync();
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Blast(new CastArea(AtCharacterId: bo.Id)));

        Assert.IsTrue(outcome.Succeeded, outcome.Message);
        var exchanges = Exchanges(outcome);
        CollectionAssert.AreEquivalent(new[] { bo.Id, cy.Id }, exchanges.Select(e => e.DefenderId).ToList());
        Assert.IsTrue(exchanges.All(e => e.AttackerConfirmed && e.AttackerData.PowerAttack!.AV == 12));
        StringAssert.Contains(outcome.Message, "defend against AV 12");
        // One cast: the mana and the action paid once
        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(3, alia.Pool(Fire)!.Current);
        Assert.AreEqual(4, alia.ActionPoints.Available);
    }

    [TestMethod]
    public async Task Cast_AreaHits_EachTargetsExchangeIsBuiltWithoutTheCastersMapFacts()
    {
        var (alia, bo, _, _) = await FieldAsync();
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Blast(new CastArea(AtCharacterId: bo.Id)));

        // The area reached them, not the caster's line: nothing for the map to read again at resolution
        Assert.IsTrue(Exchanges(outcome).All(e => e.AttackerData.Map == null || !e.AttackerData.Map.Known));
    }

    [TestMethod]
    public async Task Cast_AreaSucceeds_PlaysAnExplosionOverItself()
    {
        var (alia, bo, _, _) = await FieldAsync();
        CastTotal(alia, 12);

        await Casting.CastAsync(alia.Id, Blast(new CastArea(AtCharacterId: bo.Id)));

        var blast = _effects.Published.Single(m => m.Effect == MapEffectNames.Explosion);
        Assert.AreEqual(6, blast.From!.X, 1e-9);
        Assert.AreEqual(3, blast.Radius!.Value, 1e-9);
    }

    [TestMethod]
    public async Task Cast_AreaAroundTheCaster_CasterNotCaught()
    {
        var (alia, _, _, _) = await FieldAsync(p => p.Delivery.AreaMeters = 30);
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Blast(new CastArea(X: 3, Y: 2)));

        Assert.IsFalse(Exchanges(outcome).Any(e => e.DefenderId == alia.Id));
        Assert.AreEqual(3, outcome.InteractionIds.Count);
    }

    [TestMethod]
    public async Task Cast_AreaWallBetweenItsMiddleAndATarget_ThatTargetIsntCaught()
    {
        // A wall between Bo (6, 2) and Cy (7.5, 2)
        var (alia, bo, cy, _) = await FieldAsync(walls: [Wall(6.9, 0, 6.9, 10)]);
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Blast(new CastArea(AtCharacterId: bo.Id)));

        CollectionAssert.AreEqual(new[] { bo.Id }, Exchanges(outcome).Select(e => e.DefenderId).ToList());
    }

    [TestMethod]
    public async Task Cast_AreaPlacedOutOfRange_RefusedAndNothingPaid()
    {
        var (alia, _, _, dee) = await FieldAsync();

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(
            () => Casting.CastAsync(alia.Id, Blast(new CastArea(AtCharacterId: dee.Id))));

        StringAssert.Contains(ex.Message, "out of range");
        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(5, alia.Pool(Fire)!.Current);
        Assert.AreEqual(6, alia.ActionPoints.Available);
    }

    [TestMethod]
    public async Task Cast_AreaWithNoOneInIt_CastAndSpentAll_TheSame()
    {
        var (alia, _, _, _) = await FieldAsync();
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Blast(new CastArea(X: 2, Y: 6)));

        Assert.IsTrue(outcome.Succeeded);
        Assert.AreEqual(0, outcome.InteractionIds.Count);
        StringAssert.Contains(outcome.Message, "catches no one");
        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(3, alia.Pool(Fire)!.Current);
    }

    [TestMethod]
    public async Task Cast_AreaFails_NoExchanges()
    {
        var (alia, bo, _, _) = await FieldAsync();
        CastTotal(alia, 7);

        var outcome = await Casting.CastAsync(alia.Id, Blast(new CastArea(AtCharacterId: bo.Id)));

        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual(0, outcome.InteractionIds.Count);
        Assert.IsFalse(_effects.Published.Any());
    }

    [TestMethod]
    public async Task Cast_AreaPowerPouredIn_AddsHalfAPointOfDamageEach()
    {
        var (alia, bo, _, _) = await FieldAsync(p =>
        {
            p.VariableCost = true;
            p.Pump.Buys = PowerPumpBuys.Damage;
        });
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Blast(new CastArea(AtCharacterId: bo.Id)) with { X = 5 });

        // Base 3 + 5 / 2 (decision 54: ½ for an area)
        Assert.IsTrue(Exchanges(outcome).All(e => e.AttackerData.PowerAttack!.DamageBonus == 5));
    }

    [TestMethod]
    public async Task Cast_AreaCone_CatchesWhoIsAlongItFromTheCaster()
    {
        var alia = await CasterAsync(p =>
        {
            p.Delivery.AreaShape = PowerAreaShape.Cone;
            p.Delivery.AreaMeters = 9;
        });
        var bo = await CharacterAsync("Bo", 43);
        var cy = await CharacterAsync("Cy", 44);
        var behind = await CharacterAsync("Behind", 45);
        await SceneAsync([], (alia.Id, 4, 2), (bo.Id, 8, 2), (cy.Id, 9.5, 2), (behind.Id, 1, 2));
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Blast(new CastArea(AtCharacterId: bo.Id)));

        CollectionAssert.AreEquivalent(new[] { bo.Id, cy.Id }, Exchanges(outcome).Select(e => e.DefenderId).ToList());
    }

    [TestMethod]
    public async Task Cast_AreaWithoutAMap_TheTargetsNamedAreCaught()
    {
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);
        var cy = await CharacterAsync("Cy", 44);
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Blast(null, bo.Id, cy.Id));

        CollectionAssert.AreEquivalent(new[] { bo.Id, cy.Id }, Exchanges(outcome).Select(e => e.DefenderId).ToList());
    }

    [TestMethod]
    public async Task Cast_AreaWithoutAMapOrTargets_Refused()
    {
        var alia = await CasterAsync();

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Blast()));

        StringAssert.Contains(ex.Message, "name whom Blast catches");
    }

    [TestMethod]
    public async Task Cast_AreaForAllies_EachTargetGetsAnOffer()
    {
        var (alia, bo, cy, _) = await FieldAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Outcome = new PowerOutcome { EffectTemplateId = BlessedId };
        });
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Blast(new CastArea(AtCharacterId: bo.Id)));

        Assert.AreEqual(2, outcome.OfferIds.Count);
        CollectionAssert.AreEquivalent(new[] { bo.Id, cy.Id }, Offers.ForTable(_tableId).Select(o => o.TargetId).ToList());
        Assert.AreEqual(0, outcome.InteractionIds.Count);
        StringAssert.Contains(outcome.Message, "waiting for");
    }

    [TestMethod]
    public async Task Cast_AreaByAPlayer_AHiddenNpcInItIsLeftToTheGm()
    {
        var alia = await CasterAsync(playerId: 43);
        var bo = await CharacterAsync("Bo", 44);
        var spy = await CharacterAsync("Spy", 42);
        spy.IsNpc = true;
        spy.VisibleToPlayers = false;
        spy = await spy.SaveAsync();
        await SceneAsync([], (alia.Id, 2, 2), (bo.Id, 6, 2), (spy.Id, 7.5, 2));
        CastTotal(alia, 12);
        SignIn(43, GameMechanics.Player.Roles.Player);

        var outcome = await Casting.CastAsync(alia.Id, Blast(new CastArea(AtCharacterId: bo.Id)));

        CollectionAssert.AreEqual(new[] { bo.Id }, Exchanges(outcome).Select(e => e.DefenderId).ToList());
        Assert.IsFalse(outcome.Message.Contains("Spy"), outcome.Message);
        StringAssert.Contains(outcome.GmMessage, "Spy");
    }

    [TestMethod]
    public async Task Cast_AreaSustained_Refused()
    {
        var (alia, bo, _, _) = await FieldAsync(p => p.Lasting = new PowerLasting { Kind = PowerLastingKind.Sustained });

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(
            () => Casting.CastAsync(alia.Id, Blast(new CastArea(AtCharacterId: bo.Id))));

        StringAssert.Contains(ex.Message, "sustaining an area");
    }

    // ----- chains -----

    private static void Chain(PowerSettings p, int jumps, double meters)
    {
        p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Chain, Range = 3, ChainJumps = jumps, ChainMeters = meters };
    }

    [TestMethod]
    public async Task Cast_Chain_EachTargetInTurnGetsItsOwnExchange()
    {
        var (alia, bo, cy, dee) = await FieldAsync(p => Chain(p, 2, 10));
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Blast(null, bo.Id, cy.Id, dee.Id));

        Assert.IsTrue(outcome.Succeeded, outcome.Message);
        CollectionAssert.AreEqual(new[] { bo.Id, cy.Id, dee.Id }, Exchanges(outcome).Select(e => e.DefenderId).ToList());
        Assert.IsTrue(Exchanges(outcome).All(e => e.AttackerData.PowerAttack!.AV == 12));
        // A beam from link to link
        Assert.AreEqual(3, _effects.Published.Count(m => m.Effect == MapEffectNames.Beam));
    }

    [TestMethod]
    public async Task Cast_ChainJumpTooFar_RefusedAndNothingPaid()
    {
        var (alia, bo, cy, dee) = await FieldAsync(p => Chain(p, 2, 3));

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(
            () => Casting.CastAsync(alia.Id, Blast(null, bo.Id, cy.Id, dee.Id)));

        StringAssert.Contains(ex.Message, "can't jump from Cy to Dee");
        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(5, alia.Pool(Fire)!.Current);
    }

    [TestMethod]
    public async Task Cast_ChainThroughAWall_Refused()
    {
        var (alia, bo, cy, _) = await FieldAsync(p => Chain(p, 2, 10), walls: [Wall(6.9, 0, 6.9, 10)]);

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(
            () => Casting.CastAsync(alia.Id, Blast(null, bo.Id, cy.Id)));

        StringAssert.Contains(ex.Message, "a wall is in the way");
    }

    [TestMethod]
    public async Task Cast_ChainFirstTargetOutOfRange_Refused()
    {
        var (alia, _, _, dee) = await FieldAsync(p => Chain(p, 2, 10));

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Blast(null, dee.Id)));

        StringAssert.Contains(ex.Message, "out of range");
    }

    [TestMethod]
    public async Task Cast_ChainTooManyTargets_Refused()
    {
        var (alia, bo, cy, dee) = await FieldAsync(p => Chain(p, 1, 10));

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(
            () => Casting.CastAsync(alia.Id, Blast(null, bo.Id, cy.Id, dee.Id)));

        StringAssert.Contains(ex.Message, "at most 2 targets");
    }

    [TestMethod]
    public async Task Cast_ChainTwiceOnOneTarget_Refused()
    {
        var (alia, bo, cy, _) = await FieldAsync(p => Chain(p, 3, 10));

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(
            () => Casting.CastAsync(alia.Id, Blast(null, bo.Id, cy.Id, bo.Id)));

        StringAssert.Contains(ex.Message, "each target once");
    }

    [TestMethod]
    public async Task Cast_ChainOnItsCaster_Refused()
    {
        var (alia, bo, _, _) = await FieldAsync(p => Chain(p, 3, 10));

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(
            () => Casting.CastAsync(alia.Id, Blast(null, bo.Id, alia.Id)));

        StringAssert.Contains(ex.Message, "doesn't reach its own caster");
    }

    [TestMethod]
    public async Task Cast_ChainWithoutAMap_TheTargetsNamedInTurn()
    {
        var alia = await CasterAsync(p => Chain(p, 2, 3));
        var bo = await CharacterAsync("Bo", 43);
        var cy = await CharacterAsync("Cy", 44);
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Blast(null, cy.Id, bo.Id));

        CollectionAssert.AreEqual(new[] { cy.Id, bo.Id }, Exchanges(outcome).Select(e => e.DefenderId).ToList());
    }

    [TestMethod]
    public async Task Cast_SubtleChainForAllies_PlaysNoBeams()
    {
        var (alia, bo, cy, _) = await FieldAsync(p =>
        {
            Chain(p, 2, 10);
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Outcome = new PowerOutcome { EffectTemplateId = BlessedId };
            p.Requirements = new PowerRequirements { Gestures = true };
        });
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Blast(null, bo.Id, cy.Id) with { SkipGestures = true });

        Assert.IsTrue(outcome.Subtle);
        Assert.AreEqual(2, outcome.OfferIds.Count);
        Assert.IsFalse(_effects.Published.Any(), "a subtle cast's beams would point at its caster");
    }

    [TestMethod]
    public async Task Cast_AreaWithNothingToOffer_SaysWhomItReachesNotWaiting()
    {
        var (alia, bo, _, _) = await FieldAsync(p =>
        {
            p.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 };
            p.Outcome = new PowerOutcome { Scale = PowerScale.RVr };
        });
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Blast(new CastArea(AtCharacterId: bo.Id)));

        Assert.AreEqual(0, outcome.OfferIds.Count);
        Assert.IsFalse(outcome.Message.Contains("waiting for"), outcome.Message);
        StringAssert.Contains(outcome.Message, "on Bo and Cy");
    }

    // ----- the rules -----

    [TestMethod]
    public void DamageBonus_AreaAndChain_HalfAPointOfPower()
    {
        var power = new PowerSettings
        {
            Check = new PowerCheck { Kind = PowerCheckKind.TargetDefense },
            Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Area, AreaMeters = 3 },
            Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 2 },
            Pump = new PowerPump { Buys = PowerPumpBuys.Damage }
        };

        Assert.AreEqual(4, PowerCasting.DamageBonus(power, 5));
        power.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Chain, ChainJumps = 2, ChainMeters = 5 };
        Assert.AreEqual(4, PowerCasting.DamageBonus(power, 5));
        power.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Attack };
        Assert.AreEqual(7, PowerCasting.DamageBonus(power, 5));
    }

    [TestMethod]
    public void BuysNow_RangeForACircleAndAChain_NotACone()
    {
        var power = new PowerSettings
        {
            VariableCost = true,
            Check = new PowerCheck { Kind = PowerCheckKind.TargetDefense },
            Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Area, AreaMeters = 3 },
            Outcome = new PowerOutcome { DamageType = "Energy" },
            Pump = new PowerPump { Buys = PowerPumpBuys.Range }
        };

        Assert.IsTrue(PowerCasting.BuysNow(power).HasFlag(PowerPumpBuys.Range));
        power.Delivery.AreaShape = PowerAreaShape.Cone;
        Assert.IsFalse(PowerCasting.BuysNow(power).HasFlag(PowerPumpBuys.Range));
        power.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Chain, ChainJumps = 1, ChainMeters = 3 };
        Assert.IsTrue(PowerCasting.BuysNow(power).HasFlag(PowerPumpBuys.Range));
    }

    [TestMethod]
    public void IsAttack_AnAreaAgainstDefenseOrResistance_AnAreaForAlliesIsnt()
    {
        var power = new PowerSettings
        {
            Check = new PowerCheck { Kind = PowerCheckKind.TargetResistance, ResistWith = "WIL" },
            Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Area, AreaMeters = 3 }
        };

        Assert.IsTrue(PowerCasting.IsAttack(power));
        Assert.IsTrue(PowerCasting.IsResisted(power));
        power.Check = new PowerCheck { Kind = PowerCheckKind.FixedTV };
        Assert.IsFalse(PowerCasting.IsAttack(power));
        Assert.IsTrue(PowerCasting.IsMultiTarget(power));
    }
}
