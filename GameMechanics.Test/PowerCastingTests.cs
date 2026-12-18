using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Powers;
using GameMechanics.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Casting a power (design/POWERS.md "Stage 3a"): paid whatever the roll (the action, the named pools, the sources'
/// table state, the generic points), rolled against the power's TV, its effect or healing landing on the caster or a
/// willing character at the caster's table, a failure's penalty, sustaining, and casts that take a full round.
/// </summary>
[TestClass]
public class PowerCastingTests : TestBase
{
    private const long Start = 100_000;
    private static readonly string Fire = PowerPools.Mana("fire");
    private readonly DeterministicDiceRoller _dice = new DeterministicDiceRoller().SetDefaults();

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private IDataPortal<CharacterEdit> Characters => Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
    private ITableDal Tables => Services!.GetRequiredService<ITableDal>();
    private PowerCastingService Casting => Services!.GetRequiredService<PowerCastingService>();
    private PowerOfferService Offers => Services!.GetRequiredService<PowerOfferService>();
    private PowerOfferTracker OfferTracker => Services!.GetRequiredService<PowerOfferTracker>();

    // Stage 5c: what a cast on someone else puts on them waits for an answer; accepted (as the signed-in user, the GM here)
    private async Task<PowerOfferAnswer> AcceptAsync(Guid? offerId)
    {
        Assert.IsNotNull(offerId, "the cast is waiting for its target's answer");
        var answer = await Offers.AnswerAsync(offerId.Value, PowerOfferChoice.Accept);
        Assert.IsTrue(answer.Answered, answer.Message);
        return answer;
    }

    private int _templateId;
    private Guid _tableId;

    /// <summary>
    /// A table at <see cref="Start"/>, the effect template "Warded" (10 rounds), the power skill "Ward" with
    /// <paramref name="power"/>, and the caster Alia (player 42) at the table with Fire Mana 5 (a full pool) and Ward 3.
    /// </summary>
    private async Task<CharacterEdit> CasterAsync(Action<PowerSettings>? power = null, ActionTakes takes = ActionTakes.OneAction,
        int takesRounds = 0, int postUseRounds = 0, IReadOnlyList<(string Skill, int Level)>? moreSkills = null)
    {
        InitServices();
        var template = await Services!.GetRequiredService<IEffectTemplateDal>().SaveTemplateAsync(new EffectTemplateDto
        {
            Name = "Warded", EffectType = EffectType.Buff, DurationType = DurationType.Rounds, DefaultDurationValue = 10,
            StateJson = new EffectState().Serialize()
        });
        _templateId = template.Id;
        var settings = new PowerSettings
        {
            PoolCosts = [new PowerPoolCost { Pool = Fire, Amount = 2 }],
            Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 },
            Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Other, Range = 3 },
            Outcome = new PowerOutcome { EffectTemplateId = template.Id },
            Lasting = new PowerLasting { Kind = PowerLastingKind.Duration },
            Tags = [PowerTags.Magical]
        };
        power?.Invoke(settings);
        await Services!.GetRequiredService<ISkillDal>().SaveSkillAsync(new Skill
        {
            Id = "ward", Name = "Ward", Category = SkillCategory.Spell, PrimaryAttribute = "WIL", IsMagic = true,
            Untrained = 7, Trained = 4, Power = settings, Takes = takes, TakesRounds = takesRounds,
            PostUseConcentrationRounds = postUseRounds
        });

        var table = Tables.GetBlank();
        table.Name = "Keep";
        table.GameMasterId = 42;
        table.Status = TableStatus.Active;
        table.StartTimeSeconds = Start;
        table = await Tables.SaveTableAsync(table);
        _tableId = table.Id;

        var skills = new List<(string Skill, int Level)> { ("Fire Mana", 5), ("Ward", 3) };
        if (moreSkills != null)
            skills.AddRange(moreSkills);
        var caster = await CharacterAsync("Alia", 42, [.. skills]);
        return caster;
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

    /// <summary>Queues the 4dF+ roll that gives SV <paramref name="sv"/> for the caster's Ward against TV 8.</summary>
    private void RollFor(CharacterEdit caster, int sv, int boost = 0, int tv = 8) =>
        _dice.Queue4dFPlusResults(tv + sv - (PowerCasting.Find(caster, "ward")!.Skill.AbilityScore + boost));

    private static CastRequest Ward(int? targetId = null) => new()
    {
        SkillId = "ward",
        TargetId = targetId,
        Cost = ActionCost.For(ActionCostType.TwoAP)
    };

    // ----- the rules -----

    [TestMethod]
    public void FailPenaltyRounds_TwoPerNamedPointOnePerGenericTwoForAnX()
    {
        var power = new PowerSettings
        {
            PoolCosts = [new PowerPoolCost { Pool = Fire, Amount = 2 }, new PowerPoolCost { Pool = PowerPools.Source("solara"), Amount = 1 }],
            GenericCost = 3
        };
        Assert.AreEqual(2 * 3 + 3, PowerCasting.FailPenaltyRounds(power), "no X: 2 a named point plus the generic");

        power.VariableCost = true;
        Assert.AreEqual(2 * 3 + 3 + 2, PowerCasting.FailPenaltyRounds(power), "an X adds 2 (POWER_PRICING.md's fail line)");

        // The any-one-school mana (decision 51) counts as colored: 2 a point
        power.VariableCost = false;
        power.GenericCost = 0;
        power.PoolCosts = [new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 2 }];
        Assert.AreEqual(4, PowerCasting.FailPenaltyRounds(power));
    }

    [TestMethod]
    public void AnyManaAmount_TheAnySchoolCostsOnly()
    {
        var power = new PowerSettings
        {
            PoolCosts =
            [
                new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 2 },
                new PowerPoolCost { Pool = Fire, Amount = 1 },
                new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 0 }
            ]
        };
        Assert.AreEqual(2, PowerCasting.AnyManaAmount(power));
    }

    [TestMethod]
    [DataRow(PowerSustainTier.Minor, 1, 0)]
    [DataRow(PowerSustainTier.Moderate, 2, 0)]
    [DataRow(PowerSustainTier.Major, 1, 1)]
    [DataRow(PowerSustainTier.Epic, 2, 2)]
    public void SustainDrain_Tiers(PowerSustainTier tier, int fat, int vit) =>
        Assert.AreEqual((fat, vit), PowerCasting.SustainDrain(tier));

    [TestMethod]
    [DataRow(GenericPayment.TwoAP, 3, 6, 0)]
    [DataRow(GenericPayment.APAndFAT, 3, 3, 3)]
    [DataRow(GenericPayment.Mana, 3, 0, 0)]
    public void GenericCost_ByPayment(GenericPayment payment, int points, int ap, int fat) =>
        Assert.AreEqual(new ActionCost(ap, fat), PowerCasting.GenericCost(payment, points));

    [TestMethod]
    public void MapRefusal_OutOfRangeOrTouch()
    {
        var touch = new PowerSettings { Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Other, Range = 0 } };
        var ranged = new PowerSettings { Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Other, Range = 2 } };
        var near = new Map.MapTargetFacts { Known = true, Meters = 1, RangeValue = 0 };
        var far = new Map.MapTargetFacts { Known = true, Meters = 12, RangeValue = 3 };

        Assert.IsNull(PowerCasting.MapRefusal(Map.MapTargetFacts.Unknown, touch, "Ward", "Bo"));
        Assert.IsNull(PowerCasting.MapRefusal(near, touch, "Ward", "Bo"));
        StringAssert.Contains(PowerCasting.MapRefusal(far, touch, "Ward", "Bo"), "works by touch");
        StringAssert.Contains(PowerCasting.MapRefusal(far, ranged, "Ward", "Bo"), "out of range");
        StringAssert.Contains(PowerCasting.MapRefusal(far with { HasLineOfSight = false }, ranged, "Ward", "Bo"), "no line of sight");
    }

    // ----- casting -----

    [TestMethod]
    public async Task Cast_OnSelf_PaysAndPutsTheEffectOnTheCaster()
    {
        var alia = await CasterAsync();
        RollFor(alia, sv: 2);

        var outcome = await Casting.CastAsync(alia.Id, Ward());

        Assert.IsTrue(outcome.Succeeded);
        Assert.AreEqual(2, outcome.SuccessValue);
        StringAssert.Contains(outcome.Message, "Alia casts Ward");
        StringAssert.Contains(outcome.Message, "Warded on Alia");
        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(3, alia.Pool(Fire)!.Current, "2 mana spent");
        Assert.AreEqual(4, alia.ActionPoints.Available, "the action's 2 AP");
        Assert.AreEqual(1, alia.ActionPoints.ActionsTakenThisRound);
        var warded = alia.Effects.Single(e => e.Name == "Warded");
        Assert.AreEqual("Alia", warded.Source);
        Assert.AreEqual(Start, alia.CurrentGameTimeSeconds, "brought up to the table's clock");
        Assert.AreEqual(Start + 10 * GameRules.SecondsPerRound, warded.ExpiresAtEpochSeconds);
    }

    [TestMethod]
    public async Task Cast_Failure_PaidAndTheFailPenalty()
    {
        var alia = await CasterAsync();
        RollFor(alia, sv: -1);

        var outcome = await Casting.CastAsync(alia.Id, Ward());

        Assert.IsFalse(outcome.Succeeded);
        StringAssert.Contains(outcome.Message, "fails");
        StringAssert.Contains(outcome.Message, "-1 to all AS for 4 rounds");
        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(3, alia.Pool(Fire)!.Current, "spent whatever the roll");
        Assert.IsFalse(alia.Effects.Any(e => e.Name == "Warded"));
        var penalty = alia.Effects.Single(e => e.Name == "Ward failed");
        Assert.AreEqual(Start + 4 * GameRules.SecondsPerRound, penalty.ExpiresAtEpochSeconds);
    }

    [TestMethod]
    public async Task Cast_NoCheck_JustWorks()
    {
        var alia = await CasterAsync(p => p.Check.Kind = PowerCheckKind.None);

        var outcome = await Casting.CastAsync(alia.Id, Ward());

        Assert.IsTrue(outcome.Succeeded);
        StringAssert.Contains(outcome.Message, "no roll");
        Assert.IsTrue((await Characters.FetchAsync(alia.Id)).Effects.Any(e => e.Name == "Warded"));
    }

    [TestMethod]
    public async Task Cast_NotEnoughMana_RefusedAndNothingPaid()
    {
        var alia = await CasterAsync(p => p.PoolCosts[0].Amount = 6);

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Ward()));

        StringAssert.Contains(ex.Message, "has only 5");
        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(5, alia.Pool(Fire)!.Current);
        Assert.AreEqual(6, alia.ActionPoints.Available);
    }

    [TestMethod]
    public async Task Cast_GenericPoints_PaidWithAPOrMana()
    {
        var alia = await CasterAsync(p => { p.PoolCosts = []; p.GenericCost = 2; });

        RollFor(alia, sv: 0);
        await Casting.CastAsync(alia.Id, Ward() with { GenericPayment = GenericPayment.APAndFAT });
        var after = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(6 - 2 - 2, after.ActionPoints.Available, "2 AP for the action, 1 AP a generic point");
        Assert.AreEqual(alia.Fatigue.Value - 2, after.Fatigue.Value, "and 1 FAT a generic point");
        Assert.AreEqual(1, after.ActionPoints.ActionsTakenThisRound, "the generic points aren't an action");

        RollFor(after, sv: 0);
        await Casting.CastAsync(alia.Id, Ward() with { GenericPayment = GenericPayment.Mana, GenericPool = Fire, Cost = ActionCost.For(ActionCostType.OneAPOneFat) });
        after = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(3, after.Pool(Fire)!.Current, "the generic points from Fire Mana");
    }

    [TestMethod]
    public async Task Cast_GenericWithManaButNoPool_Refused()
    {
        var alia = await CasterAsync(p => { p.PoolCosts = []; p.GenericCost = 1; });

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() =>
            Casting.CastAsync(alia.Id, Ward() with { GenericPayment = GenericPayment.Mana }));

        StringAssert.Contains(ex.Message, "Pick the mana pool");
    }

    // ----- the any-one-school mana (decision 51, {M}: PowerPools.AnyMana) -----

    // The power asks 2 mana of any one school instead of a school's own
    private static void AnySchoolCost(PowerSettings power) =>
        power.PoolCosts = [new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 2 }];

    [TestMethod]
    public async Task Cast_AnySchoolMana_TheOnlySchoolThatCanPayItIsChosen()
    {
        // Fire Mana 5, Water Mana 1: only Fire can pay the 2, so it is the one chosen without a naming
        var alia = await CasterAsync(AnySchoolCost, moreSkills: [("Water Mana", 1)]);
        RollFor(alia, sv: 0);

        var outcome = await Casting.CastAsync(alia.Id, Ward());

        Assert.IsTrue(outcome.Succeeded);
        var after = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(3, after.Pool(Fire)!.Current, "the 2 came from Fire Mana");
        Assert.AreEqual(1, after.Pool(PowerPools.Mana("water"))!.Current, "Water Mana untouched");
    }

    [TestMethod]
    public async Task Cast_AnySchoolMana_TheChosenSchoolPaysIt()
    {
        var alia = await CasterAsync(AnySchoolCost, moreSkills: [("Water Mana", 5)]);
        RollFor(alia, sv: 0);

        var outcome = await Casting.CastAsync(alia.Id, Ward() with { AnySchool = "water" });

        Assert.IsTrue(outcome.Succeeded);
        var after = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(3, after.Pool(PowerPools.Mana("water"))!.Current, "the 2 came from Water Mana, as chosen");
        Assert.AreEqual(5, after.Pool(Fire)!.Current, "Fire Mana untouched");
    }

    [TestMethod]
    public async Task Cast_AnySchoolMana_MoreThanOneSchoolCanPayAndNoneChosen_RefusedAskingWhich()
    {
        var alia = await CasterAsync(AnySchoolCost, moreSkills: [("Water Mana", 5)]);

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Ward()));

        StringAssert.Contains(ex.Message, "Ward takes 2 mana of any one school: which school pays it?");
        StringAssert.Contains(ex.Message, "Fire Mana and Water Mana");
        var after = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(5, after.Pool(Fire)!.Current, "nothing is paid");
        Assert.AreEqual(6, after.ActionPoints.Available, "and nothing counted");
    }

    [TestMethod]
    public async Task Cast_AnySchoolMana_NoneCanPay_Refused()
    {
        var alia = await CasterAsync(AnySchoolCost, moreSkills: [("Water Mana", 1)]);
        alia = await Characters.FetchAsync(alia.Id);
        alia.SpendFromPool(Fire, 4);
        alia = await alia.SaveAsync();

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Ward()));

        StringAssert.Contains(ex.Message, "Ward takes 2 mana of any one school: none of your pools holds 2.");
        var after = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(1, after.Pool(Fire)!.Current, "nothing is paid");
        Assert.AreEqual(6, after.ActionPoints.Available);
    }

    [TestMethod]
    public async Task Cast_AnySchoolMana_TakesAFullRound_PaidWithTheChoiceWhenItStarts()
    {
        var alia = await CasterAsync(AnySchoolCost, takes: ActionTakes.FullRound, moreSkills: [("Water Mana", 5)]);

        var outcome = await Casting.CastAsync(alia.Id, Ward() with { AnySchool = "water" });

        Assert.IsTrue(outcome.Started);
        var after = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(3, after.Pool(PowerPools.Mana("water"))!.Current, "the 2 came from Water Mana, as chosen, when it started");
        Assert.AreEqual(5, after.Pool(Fire)!.Current, "Fire Mana untouched");

        // It completes with nothing more paid from the named pools (the cast resolver rolls and lands it)
        var action = FullRoundActions.Current(after)!;
        RollFor(after, sv: 2);
        var done = await Services!.GetRequiredService<FullRoundActionCompleter>()
            .CompleteAsync(after, action.Payload, null);
        StringAssert.Contains(done!.Line, "Alia's casting of Ward completes");
    }

    [TestMethod]
    public async Task Cast_AnySchoolMana_OnTopOfTheSameSchoolsOwnNamedCost()
    {
        // 1 Fire mana + {M} 2, paid from Fire as chosen: the one pool gives the 3
        var alia = await CasterAsync(p =>
        {
            p.PoolCosts = [new PowerPoolCost { Pool = Fire, Amount = 1 }, new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 2 }];
        }, moreSkills: [("Water Mana", 5)]);
        RollFor(alia, sv: 0);

        var outcome = await Casting.CastAsync(alia.Id, Ward() with { AnySchool = "fire" });

        Assert.IsTrue(outcome.Succeeded);
        var after = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(2, after.Pool(Fire)!.Current, "the named 1 and the any 2 both came from Fire Mana");
        Assert.AreEqual(5, after.Pool(PowerPools.Mana("water"))!.Current, "Water Mana untouched");
    }

    [TestMethod]
    public async Task Cast_AnySchoolMana_TheSchoolsOfferedByWhatTheyWouldPayInTotal()
    {
        // 1 Fire mana + {M} 2, and the caster has Fire 2 and Water 2: Fire would pay 3 in all (its named 1 and
        // the 2), more than it holds, so only Water can pay the 2 - and it is the one chosen without a naming
        var alia = await CasterAsync(p => p.PoolCosts =
            [
                new PowerPoolCost { Pool = Fire, Amount = 1 },
                new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 2 }
            ], moreSkills: [("Water Mana", 2)]);
        alia = await Characters.FetchAsync(alia.Id);
        alia.SpendFromPool(Fire, 3);
        alia = await alia.SaveAsync();

        // The cast screen's choice offers only Water (its pool holds what it would pay in total), and the one
        // school that can pay is chosen without a naming
        var stored = await Services!.GetRequiredService<ISkillDal>().GetSkillAsync("ward");
        var payment = AnySchoolPayment.For(stored!.Power!, Ward());
        var offered = PowerCasting.AnySchoolPools(alia, payment);
        CollectionAssert.AreEqual(new[] { PowerPools.Mana("water") }, offered.Select(p => p.Kind).ToArray(),
            "only Water's pool holds what it would pay in total");
        Assert.AreEqual("water", PowerCasting.AnySchoolOf(alia, payment, null), "Water is chosen without a naming");

        // And the cast goes through with no choice: Water pays the 2, Fire its named 1
        RollFor(alia, sv: 0);
        var outcome = await Casting.CastAsync(alia.Id, Ward());
        Assert.IsTrue(outcome.Succeeded, outcome.Message);
        var after = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(1, after.Pool(Fire)!.Current, "the named 1 came from Fire Mana");
        Assert.AreEqual(0, after.Pool(PowerPools.Mana("water"))!.Current, "the 2 any-one-school mana came from Water Mana");
    }

    [TestMethod]
    public async Task Cast_OnAnotherPlayersCharacter_WaitsForThemThenLandsWhenTheyAccept()
    {
        var alia = await CasterAsync(p =>
        {
            p.Outcome = new PowerOutcome { Healing = PowerHealing.AtOnceBySV, EffectTemplateId = _templateId };
        });
        var bo = await CharacterAsync("Bo", 43);
        bo.Fatigue.Value = bo.Fatigue.BaseValue - 5;
        bo.Vitality.Value = bo.Vitality.BaseValue - 5;
        bo = await bo.SaveAsync();
        // Alia's player only: Bo is someone else's
        RollFor(alia, sv: 4);
        SignIn(42, GameMechanics.Player.Roles.Player);

        var outcome = await Casting.CastAsync(alia.Id, Ward(bo.Id));

        Assert.IsFalse(outcome.TargetChanged, "nothing lands until Bo answers");
        StringAssert.Contains(outcome.Message, "waiting for Bo to accept or resist it");
        SignIn(42, GameMechanics.Player.Roles.Administrator);
        Assert.AreEqual(0, (await Characters.FetchAsync(bo.Id)).Fatigue.PendingHealing);

        // Bo's player sees it and accepts it
        SignIn(43, GameMechanics.Player.Roles.Player);
        var waiting = await Offers.GetWaitingForAsync(bo.Id, ownOnly: true);
        Assert.AreEqual(1, waiting.Count);
        Assert.AreEqual("Alia casts Ward on Bo: Warded; heals " + HealingTable.Amount(4) + " FAT and VIT.", waiting[0].Describe());
        var answer = await Offers.AnswerAsync(outcome.OfferId!.Value, PowerOfferChoice.Accept);

        Assert.IsTrue(answer.Answered, answer.Message);
        Assert.IsTrue(answer.TargetChanged);
        StringAssert.Contains(answer.Message, $"Bo accepts Alia's Ward: Warded on Bo; Bo heals {HealingTable.Amount(4)} FAT and VIT");
        SignIn(42, GameMechanics.Player.Roles.Administrator);
        bo = await Characters.FetchAsync(bo.Id);
        Assert.AreEqual(HealingTable.Amount(4), bo.Fatigue.PendingHealing);
        Assert.AreEqual(HealingTable.Amount(4), bo.Vitality.PendingHealing);
        Assert.AreEqual("Alia", bo.Effects.Single(e => e.Name == "Warded").Source);
        Assert.AreEqual(3, (await Characters.FetchAsync(alia.Id)).Pool(Fire)!.Current);
        Assert.AreEqual(0, OfferTracker.WaitingFor(bo.Id).Count, "answered once");
    }

    [TestMethod]
    public async Task ForCharacter_MayChangeThatCharacterOnly()
    {
        await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);
        // As ThreaPrincipal.ForCharacter makes it (internal to GameMechanics)
        var principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new System.Security.Claims.Claim(ThreaPrincipal.CharacterClaim, bo.Id.ToString())], "threa:server"));

        Assert.IsNull(ThreaPrincipal.PlayerId(principal));
        Assert.IsFalse(ThreaPrincipal.IsStaff(principal));
        Assert.IsTrue(AccessChecks.CanEditCharacter(principal, bo.Id, 43, false, []));
        Assert.IsFalse(AccessChecks.CanEditCharacter(principal, bo.Id + 1, 43, false, []));
    }

    [TestMethod]
    public async Task Cast_TargetNotAtTheTable_Refused()
    {
        var alia = await CasterAsync();
        var stranger = Characters.Create(42);
        stranger.Name = "Stranger";
        stranger = await stranger.SaveAsync();

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Ward(stranger.Id)));

        StringAssert.Contains(ex.Message, "isn't at Alia's table");
    }

    [TestMethod]
    public async Task Cast_SelfPowerOnAnother_Refused()
    {
        var alia = await CasterAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Self });
        var bo = await CharacterAsync("Bo", 42);

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Ward(bo.Id)));

        StringAssert.Contains(ex.Message, "works only on its caster");
    }

    [TestMethod]
    public async Task Cast_AttackOrUnwillingCheck_NotYet()
    {
        // Stage 7: a place's trigger makes no roll, so one rolled against its targets' defense waits for a later stage
        var alia = await CasterAsync(p =>
        {
            p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Place, AreaMeters = 3, PlaceSeconds = 60 };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Duration };
            p.Check.Kind = PowerCheckKind.TargetDefense;
        });
        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Ward()));
        StringAssert.Contains(ex.Message, "later stage");

        // Stage 5b: a resisted power is an attack, which needs what it is resisted with (and a target)
        alia = await CasterAsync(p => p.Check.Kind = PowerCheckKind.TargetResistance);
        ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Ward()));
        StringAssert.Contains(ex.Message, "resist");
    }

    [TestMethod]
    public async Task Cast_Sustained_CasterConcentratesAndBreakingItRemovesTheEffect()
    {
        var alia = await CasterAsync(p => p.Lasting = new PowerLasting { Kind = PowerLastingKind.Sustained, SustainTier = PowerSustainTier.Major });
        var bo = await CharacterAsync("Bo", 42);
        RollFor(alia, sv: 1);

        var outcome = await Casting.CastAsync(alia.Id, Ward(bo.Id));
        await AcceptAsync(outcome.OfferId);

        StringAssert.Contains(outcome.Message, "sustained for 1 FAT + 1 VIT a round");
        alia = await Characters.FetchAsync(alia.Id);
        bo = await Characters.FetchAsync(bo.Id);
        var concentration = alia.Effects.Single(e => e.EffectType == EffectType.Concentration);
        var state = ConcentrationState.FromJson(concentration.BehaviorState)!;
        Assert.AreEqual((1, 1), (state.FatDrainPerRound, state.VitDrainPerRound));
        var warded = bo.Effects.Single(e => e.Name == "Warded");
        Assert.IsNull(warded.ExpiresAtEpochSeconds, "lasts while sustained");
        Assert.AreEqual(concentration.Id, warded.SourceEffectId);

        ConcentrationBehavior.BreakConcentration(alia, "Dropped");
        LinkedEffectCleanup.Apply(alia, [bo]);
        Assert.IsFalse(bo.Effects.Any(e => e.Name == "Warded"));
    }

    [TestMethod]
    public async Task Cast_HealsLikeMedical_StartsTheCastersTreatment()
    {
        var alia = await CasterAsync(p => p.Outcome = new PowerOutcome { Healing = PowerHealing.LikeMedical }, postUseRounds: 3);
        var bo = await CharacterAsync("Bo", 42);
        RollFor(alia, sv: 4);

        var outcome = await Casting.CastAsync(alia.Id, Ward(bo.Id));

        StringAssert.Contains(outcome.Message, "in 3 rounds while Alia concentrates");
        alia = await Characters.FetchAsync(alia.Id);
        var state = ConcentrationState.FromJson(alia.Effects.Single(e => e.EffectType == EffectType.Concentration).BehaviorState)!;
        Assert.AreEqual("MedicalHealing", state.ConcentrationType);
    }

    [TestMethod]
    public async Task Cast_FromALimitedSource_DrawsTheTablesAmountDown()
    {
        var alia = await CasterAsync(p => p.PoolCosts = [new PowerPoolCost { Pool = PowerPools.Source("solara"), Amount = 3 }]);
        await Services!.GetRequiredService<IPowerSourceDal>().SaveSourceAsync(new PowerSource { Id = "solara", Name = "Solara" });
        await Tables.SetPowerSourceStateAsync(_tableId, "solara", new PowerSourceState { Max = 10, Current = 10, AsOfSeconds = Start });
        RollFor(alia, sv: 0);

        var outcome = await Casting.CastAsync(alia.Id, Ward());

        CollectionAssert.AreEqual(new[] { "solara" }, outcome.SourcesSpent.ToArray());
        var state = (await Tables.GetTableAsync(_tableId)).Sources["solara"];
        Assert.AreEqual(7, PowerSources.Current(state, Start));
    }

    [TestMethod]
    public async Task Cast_FromACutOffSource_Refused()
    {
        var alia = await CasterAsync(p => p.PoolCosts = [new PowerPoolCost { Pool = PowerPools.Source("solara"), Amount = 1 }]);
        await Services!.GetRequiredService<IPowerSourceDal>().SaveSourceAsync(new PowerSource { Id = "solara", Name = "Solara" });
        await Tables.SetPowerSourceStateAsync(_tableId, "solara", new PowerSourceState { Outages = [new SourceOutage { From = Start - 10 }] });

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Ward()));

        // Stage 11: the cast is refused by PowerSuppression.Refusal before anything is paid (design/POWERS.md
        // "Built (stage 11)"), naming the source it draws on by its name and where it is cut off (review finding 4)
        StringAssert.Contains(ex.Message, "draws on Solara, which is cut off here");
    }

    [TestMethod]
    public async Task Cast_TakesAFullRound_PaidNowLandsWhenItCompletes()
    {
        var alia = await CasterAsync(takes: ActionTakes.FullRound);
        var bo = await CharacterAsync("Bo", 42);

        var outcome = await Casting.CastAsync(alia.Id, Ward(bo.Id));

        Assert.IsTrue(outcome.Started);
        StringAssert.Contains(outcome.Message, "begins casting Ward on Bo (a full round)");
        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(3, alia.Pool(Fire)!.Current, "paid when it starts");
        Assert.IsTrue(FullRoundActions.IsHolding(alia));
        var action = FullRoundActions.Current(alia)!;
        Assert.AreEqual(FullRoundActionKind.Cast, action.Payload.Kind);

        bo = await Characters.FetchAsync(bo.Id);
        RollFor(alia, sv: 2);
        var done = await Services!.GetRequiredService<FullRoundActionCompleter>()
            .CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "Alia's casting of Ward on Bo completes");
        StringAssert.Contains(done!.Line, "waiting for Bo to accept or resist it");
        Assert.IsFalse(bo.Effects.Any(e => e.Name == "Warded"), "not before Bo answers");
        await AcceptAsync(OfferTracker.WaitingFor(bo.Id).Single().OfferId);
        bo = await Characters.FetchAsync(bo.Id);
        Assert.IsTrue(bo.Effects.Any(e => e.Name == "Warded"));
    }

    [TestMethod]
    public async Task Complete_TargetNotLoaded_NothingHappens()
    {
        var alia = await CasterAsync(takes: ActionTakes.FullRound);
        var bo = await CharacterAsync("Bo", 42);
        await Casting.CastAsync(alia.Id, Ward(bo.Id));
        alia = await Characters.FetchAsync(alia.Id);

        var done = await Services!.GetRequiredService<FullRoundActionCompleter>()
            .CompleteAsync(alia, FullRoundActions.Current(alia)!.Payload);

        StringAssert.Contains(done!.Line, "Bo isn't here: nothing happens");
    }

    [TestMethod]
    public async Task Cast_HarmfulEffectOnAnother_RefusedButOnSelfAllowed()
    {
        var alia = await CasterAsync(p => p.Check.Kind = PowerCheckKind.None);
        var templates = Services!.GetRequiredService<IEffectTemplateDal>();
        var template = await templates.GetTemplateAsync(_templateId);
        template!.EffectType = EffectType.Debuff;
        await templates.SaveTemplateAsync(template);
        var bo = await CharacterAsync("Bo", 42);

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Ward(bo.Id)));
        StringAssert.Contains(ex.Message, "unwilling target");

        var outcome = await Casting.CastAsync(alia.Id, Ward());
        Assert.IsTrue(outcome.Succeeded, "a debuff on yourself is your own choice");
    }

    [TestMethod]
    public async Task Cast_OnTheDead_Refused()
    {
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 42);
        bo.DiedAtGameTime = Start;
        bo = await bo.SaveAsync();

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Ward(bo.Id)));

        StringAssert.Contains(ex.Message, "Bo is dead");
    }

    [TestMethod]
    public async Task Cast_OnAHiddenNpc_RefusedForAPlayerAsNotThere()
    {
        // Task H finding 2: the staff rights are this table's rule - the table's own GM (by the player's id)
        // or its NPC agent, as MapQueries.SeesAllAsync reads them - so the cast is refused for one who is not
        // the table's GM: the table's GM is player 99 (at no table), and player 42 signs in with the Player
        // role, a player at the table
        var alia = await CasterAsync();
        var table = await Tables.GetTableAsync(_tableId);
        table.GameMasterId = 99;
        await Tables.SaveTableAsync(table);
        var spy = await CharacterAsync("Spy", 42);
        spy.IsNpc = true;
        spy.VisibleToPlayers = false;
        spy = await spy.SaveAsync();
        SignIn(42, GameMechanics.Player.Roles.Player);

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Ward(spy.Id)));

        StringAssert.Contains(ex.Message, "isn't at Alia's table");
    }

    [TestMethod]
    public async Task Complete_TargetDiedMeanwhile_NothingHappens()
    {
        var alia = await CasterAsync(takes: ActionTakes.FullRound);
        var bo = await CharacterAsync("Bo", 42);
        await Casting.CastAsync(alia.Id, Ward(bo.Id));
        alia = await Characters.FetchAsync(alia.Id);
        bo = await Characters.FetchAsync(bo.Id);
        bo.DiedAtGameTime = Start;

        var done = await Services!.GetRequiredService<FullRoundActionCompleter>()
            .CompleteAsync(alia, FullRoundActions.Current(alia)!.Payload, new Dictionary<int, CharacterEdit> { [bo.Id] = bo });

        StringAssert.Contains(done!.Line, "Bo is dead: nothing happens");
        Assert.IsFalse(bo.Effects.Any(e => e.Name == "Warded"));
    }

    [TestMethod]
    public async Task Complete_SustainedEffectGone_NothingToSustain()
    {
        var alia = await CasterAsync(p => p.Lasting = new PowerLasting { Kind = PowerLastingKind.Sustained }, takes: ActionTakes.FullRound);
        await Casting.CastAsync(alia.Id, Ward());
        alia = await Characters.FetchAsync(alia.Id);
        var payload = FullRoundActions.Current(alia)!.Payload;
        // The full-round action's concentration completes and goes, as the time system has it
        alia.Effects.RemoveEffect(alia.Effects.Single(e => e.EffectType == EffectType.Concentration).Id);
        await Services!.GetRequiredService<IEffectTemplateDal>().DeleteTemplateAsync(_templateId);
        RollFor(alia, sv: 1);

        var done = await Services!.GetRequiredService<FullRoundActionCompleter>().CompleteAsync(alia, payload);

        StringAssert.Contains(done!.Line, "its effect was deleted");
        StringAssert.Contains(done!.Line, "nothing to sustain");
        Assert.IsFalse(alia.Effects.Any(e => e.EffectType == EffectType.Concentration), "no drain for nothing");
    }
    // ----- powering and Drive (stage 3b) -----

    private IChildDataPortal<EffectRecord> EffectPortal => Services!.GetRequiredService<IChildDataPortal<EffectRecord>>();

    /// <summary>Queues the 4dF+ roll that gives SV <paramref name="sv"/> for <paramref name="character"/>'s Drive against <paramref name="tv"/>.</summary>
    private void DriveFor(CharacterEdit character, int sv, int tv = 8) =>
        _dice.Queue4dFPlusResults(tv + sv - SkillCheckContext.ForAnyone(character, PowerDrive.SkillName, PowerDrive.PrimaryAttribute).AbilityScore);

    private static void Powered(PowerSettings p, PowerPumpBuys buys, bool x = true, bool pump = true)
    {
        p.VariableCost = x;
        p.Pump = new PowerPump { Fatigue = pump, Buys = buys };
    }

    [TestMethod]
    [DataRow(1, 0)]
    [DataRow(3, 0)]
    [DataRow(4, 1)]
    [DataRow(9, 1)]
    [DataRow(10, 2)]
    [DataRow(14, 2)]
    [DataRow(15, 3)]
    [DataRow(19, 3)]
    [DataRow(20, 4)]
    [DataRow(30, 6)]
    public void WoundsForVitality_FollowsTheDamageTable(int vitality, int wounds) =>
        Assert.AreEqual(wounds, DamageTables.WoundsForVitality(vitality));

    [TestMethod]
    public async Task Drive_PaysOneAP_VitPending_FatAtOnce_TorsoWound()
    {
        var alia = await CasterAsync();
        alia.Fatigue.Value -= 8;
        var fat = alia.Fatigue.Value;
        DriveFor(alia, sv: 2);

        var result = PowerDrive.Drive(alia, 5, 0, _dice, EffectPortal);

        Assert.AreEqual(7, result.Fatigue, "N + SV");
        Assert.AreEqual(fat + 7, alia.Fatigue.Value, "at once");
        Assert.AreEqual(5, alia.Vitality.PendingDamage, "the VIT through the pool");
        Assert.AreEqual(5, alia.ActionPoints.Available, "1 AP");
        Assert.AreEqual(0, alia.ActionPoints.ActionsTakenThisRound, "not an action");
        Assert.AreEqual(1, result.Wounds);
        Assert.AreEqual(PowerDrive.WoundLocation, alia.Effects.Single(e => e.EffectType == EffectType.Wound).Location);
    }

    [TestMethod]
    public async Task Drive_BadRoll_NoFatButTheVitStillGoes()
    {
        var alia = await CasterAsync();
        var fat = alia.Fatigue.Value;
        DriveFor(alia, sv: -5, tv: 9);

        var result = PowerDrive.Drive(alia, 2, 1, _dice, EffectPortal);

        Assert.AreEqual(9, result.TV, "+1 for the Drive before it");
        Assert.AreEqual(0, result.Fatigue, "never below 0");
        Assert.AreEqual(fat, alia.Fatigue.Value);
        Assert.AreEqual(2, alia.Vitality.PendingDamage);
        Assert.IsFalse(alia.Effects.Any(e => e.EffectType == EffectType.Wound), "under 4 VIT, no wound");
    }

    [TestMethod]
    public async Task Drive_NoAPOrAtFatZero_Refused()
    {
        var alia = await CasterAsync();
        alia.ActionPoints.Available = 0;
        StringAssert.Contains(PowerDrive.Refusal(alia, 3), "no AP");
        alia.ActionPoints.Available = 2;
        alia.Fatigue.Value = 0;
        Assert.IsNotNull(PowerDrive.Refusal(alia, 3), "FAT 0: no action, Drive included");
        alia.Fatigue.Value = 5;
        StringAssert.Contains(PowerDrive.Refusal(alia, 0), "at least 1 VIT");
        Assert.IsNull(PowerDrive.Refusal(alia, 3));
    }

    [TestMethod]
    public async Task Cast_XInFat_GoesPendingAndBuysDuration()
    {
        var alia = await CasterAsync(p => Powered(p, PowerPumpBuys.Duration));
        var fat = alia.Fatigue.Value;
        RollFor(alia, sv: 1);

        var outcome = await Casting.CastAsync(alia.Id, Ward() with { X = 3 });

        StringAssert.Contains(outcome.Message, "X 3 (FAT)");
        StringAssert.Contains(outcome.Message, "Warded on Alia (+3 rounds)");
        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(fat, alia.Fatigue.Value, "not off current FAT");
        Assert.AreEqual(3, alia.Fatigue.PendingDamage, "into the pending pool");
        Assert.AreEqual(Start + 13 * GameRules.SecondsPerRound, alia.Effects.Single(e => e.Name == "Warded").ExpiresAtEpochSeconds);
    }

    [TestMethod]
    public async Task Cast_XSpentWhateverTheRoll_FromMana()
    {
        var alia = await CasterAsync(p => Powered(p, PowerPumpBuys.Duration));
        RollFor(alia, sv: -2);

        var outcome = await Casting.CastAsync(alia.Id, Ward() with { X = 2, XPool = Fire });

        Assert.IsFalse(outcome.Succeeded);
        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(1, alia.Pool(Fire)!.Current, "2 for the cost, 2 for X");
        Assert.AreEqual(0, alia.Fatigue.PendingDamage);
    }

    [TestMethod]
    public async Task Cast_XShortOfFatLeft_DrivesThenPays()
    {
        var alia = await CasterAsync(p => Powered(p, PowerPumpBuys.Duration));
        alia.Fatigue.Value -= 5;
        alia.Fatigue.PendingDamage = alia.Fatigue.Value - 1;
        alia = await alia.SaveAsync();
        DriveFor(alia, sv: 0);
        RollFor(alia, sv: 0);

        var outcome = await Casting.CastAsync(alia.Id, Ward() with { X = 4, DriveVitality = 3 });

        StringAssert.Contains(outcome.Message, "Drive 3 VIT");
        StringAssert.Contains(outcome.Message, "X 4 (FAT)");
        var after = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(alia.Fatigue.Value + 3, after.Fatigue.Value, "the Drive's FAT at once");
        Assert.AreEqual(alia.Fatigue.PendingDamage + 4, after.Fatigue.PendingDamage, "then X into the pool");
        Assert.AreEqual(3, after.Vitality.PendingDamage);
        Assert.AreEqual(6 - 2 - 1, after.ActionPoints.Available, "the action and the Drive's AP");
    }

    [TestMethod]
    public async Task Cast_XShortWithoutDrive_PaysWhatThereIs()
    {
        var alia = await CasterAsync(p => Powered(p, PowerPumpBuys.Duration));
        alia.Fatigue.PendingDamage = alia.Fatigue.Value - 2;
        alia = await alia.SaveAsync();
        RollFor(alia, sv: 0);

        var outcome = await Casting.CastAsync(alia.Id, Ward() with { X = 5 });

        StringAssert.Contains(outcome.Message, "X 2 of 5 (FAT ran short)");
        StringAssert.Contains(outcome.Message, "(+2 rounds)");
    }

    [TestMethod]
    public async Task Cast_PumpAfterSuccess_AddsHealing()
    {
        var alia = await CasterAsync(p =>
        {
            p.Outcome = new PowerOutcome { Healing = PowerHealing.AtOnceBySV };
            Powered(p, PowerPumpBuys.Healing, x: false);
        });
        alia.Vitality.Value -= 6;
        alia.Fatigue.Value -= 6;
        alia = await alia.SaveAsync();
        RollFor(alia, sv: 2);

        var outcome = await Casting.CastAsync(alia.Id, Ward() with { Pump = 2 });

        var healing = HealingTable.Amount(2) + 2;
        StringAssert.Contains(outcome.Message, "pumped 2 (FAT)");
        StringAssert.Contains(outcome.Message, $"Alia heals {healing} FAT and VIT");
        var after = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(Math.Min(6, healing), after.Vitality.PendingHealing);
        Assert.AreEqual(2, after.Fatigue.PendingDamage, "the pump into the pending pool");
    }

    [TestMethod]
    public async Task Cast_PumpOnAFailure_NothingPumped()
    {
        var alia = await CasterAsync(p => Powered(p, PowerPumpBuys.Duration));
        RollFor(alia, sv: -1);

        var outcome = await Casting.CastAsync(alia.Id, Ward() with { Pump = 3, DriveVitality = 5 });

        Assert.IsFalse(outcome.Succeeded);
        Assert.IsFalse(outcome.Message.Contains("pumped"));
        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(0, alia.Fatigue.PendingDamage);
        Assert.AreEqual(0, alia.Vitality.PendingDamage, "no Drive");
    }

    [TestMethod]
    public async Task Cast_PoweringItCantTake_Refused()
    {
        var plain = await CasterAsync();
        StringAssert.Contains((await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() =>
            Casting.CastAsync(plain.Id, Ward() with { X = 1 }))).Message, "no X");
        StringAssert.Contains((await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() =>
            Casting.CastAsync(plain.Id, Ward() with { Pump = 1 }))).Message, "can't be pumped");

        var damage = await CasterAsync(p => Powered(p, PowerPumpBuys.Damage));
        StringAssert.Contains((await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() =>
            Casting.CastAsync(damage.Id, Ward() with { X = 1 }))).Message, "later stage");
    }

    [TestMethod]
    public void BuysNow_RangeFromXOnly_DamageNotYet()
    {
        var power = new PowerSettings
        {
            Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Other, Range = 2 },
            Outcome = new PowerOutcome { EffectTemplateId = 1 },
            VariableCost = true,
            Pump = new PowerPump { Fatigue = true, Buys = PowerPumpBuys.Range | PowerPumpBuys.Damage | PowerPumpBuys.Duration }
        };
        Assert.AreEqual(PowerPumpBuys.Range | PowerPumpBuys.Duration, PowerCasting.BuysNow(power));
        Assert.AreEqual(PowerPumpBuys.Duration, PowerCasting.PumpBuysNow(power));
        Assert.AreEqual(5, PowerCasting.RangeWith(power, 3));

        var far = new Map.MapTargetFacts { Known = true, Meters = 40, RangeValue = 4 };
        StringAssert.Contains(PowerCasting.MapRefusal(far, power, "Ward", "Bo"), "out of range");
        Assert.IsNull(PowerCasting.MapRefusal(far, power, "Ward", "Bo", x: 2));
    }

    [TestMethod]
    public async Task Cast_TakesAFullRound_XPaidNowPumpWhenItCompletes()
    {
        var alia = await CasterAsync(p => Powered(p, PowerPumpBuys.Duration), takes: ActionTakes.FullRound);

        var outcome = await Casting.CastAsync(alia.Id, Ward() with { X = 1, Pump = 2 });

        StringAssert.Contains(outcome.Message, "X 1 (FAT)");
        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(1, alia.Fatigue.PendingDamage, "X paid when it starts");
        var action = FullRoundActions.Current(alia)!;
        Assert.AreEqual(1, action.Payload.Cast!.X);

        RollFor(alia, sv: 0);
        var done = await Services!.GetRequiredService<FullRoundActionCompleter>().CompleteAsync(alia, action.Payload, null);

        StringAssert.Contains(done!.Line, "pumped 2 (FAT)");
        StringAssert.Contains(done!.Line, "(+3 rounds)");
        Assert.AreEqual(3, alia.Fatigue.PendingDamage);
    }
    [TestMethod]
    public async Task Cast_DurationOnAnUntimedEffect_StaysUntilRemoved()
    {
        var alia = await CasterAsync(p => Powered(p, PowerPumpBuys.Duration));
        var template = await Services!.GetRequiredService<IEffectTemplateDal>().GetTemplateAsync(_templateId);
        template!.DefaultDurationValue = null;
        await Services!.GetRequiredService<IEffectTemplateDal>().SaveTemplateAsync(template);
        RollFor(alia, sv: 0);

        var outcome = await Casting.CastAsync(alia.Id, Ward() with { X = 3 });

        Assert.IsFalse(outcome.Message.Contains("+3 rounds"));
        alia = await Characters.FetchAsync(alia.Id);
        Assert.IsNull(alia.Effects.Single(e => e.Name == "Warded").ExpiresAtEpochSeconds, "not made temporary");
    }

    [TestMethod]
    public async Task Drive_AtFullFat_TakesPendingFatDamageOff()
    {
        var alia = await CasterAsync();
        var full = alia.Fatigue.BaseValue;
        alia.Fatigue.Value = full;
        alia.Fatigue.PendingDamage = full - 1;
        DriveFor(alia, sv: 1);

        PowerDrive.Drive(alia, 3, 0, _dice, EffectPortal);

        Assert.AreEqual(full, alia.Fatigue.Value, "never past full");
        Assert.AreEqual(full - 1 - 4, alia.Fatigue.PendingDamage, "the rest off the pending damage");
        Assert.AreEqual(5, PowerDrive.FatigueLeft(alia), "FAT left up by all 4");
    }

    [TestMethod]
    public async Task Complete_PumpDrivesWithTheAPTheCastingHeld()
    {
        var alia = await CasterAsync(p => Powered(p, PowerPumpBuys.Duration, x: false), takes: ActionTakes.FullRound);
        await Casting.CastAsync(alia.Id, Ward() with { Pump = 3, DriveVitality = 3 });
        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(0, alia.ActionPoints.Available, "held by the casting");
        alia.Fatigue.PendingDamage = alia.Fatigue.Value;
        var action = FullRoundActions.Current(alia)!;

        RollFor(alia, sv: 0);
        DriveFor(alia, sv: 0);
        var done = await Services!.GetRequiredService<FullRoundActionCompleter>().CompleteAsync(alia, action.Payload, null);

        StringAssert.Contains(done!.Line, "Drive 3 VIT");
        StringAssert.Contains(done!.Line, "pumped 3 (FAT)");
        Assert.AreEqual(3, alia.Vitality.PendingDamage);
    }
    // ----- action options (stage 3c) -----

    private static void FullCasting(PowerSettings p, int componentTemplateId = 0, int quantity = 1)
    {
        p.Requirements = new PowerRequirements
        {
            Gestures = true,
            Vocals = true,
            Components = componentTemplateId > 0 ? [new PowerComponent { ItemTemplateId = componentTemplateId, Quantity = quantity }] : []
        };
    }

    private async Task<int> ComponentTemplateAsync() =>
        (await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Bat guano", ItemType = ItemType.Miscellaneous, IsActive = true
        })).Id;

    private async Task GiveAsync(int characterId, int templateId, int count) =>
        await Services!.GetRequiredService<ICharacterItemDal>().AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = templateId, OwnerCharacterId = characterId, StackSize = count
        });

    private async Task<CharacterEdit> BlockAsync(CharacterEdit character, params string[] blocks)
    {
        var effect = EffectPortal.CreateChild(EffectType.Condition, "Gagged", null, (int?)null,
            new EffectState { BlocksRequirements = [.. blocks] }.Serialize());
        Assert.IsTrue(character.Effects.AddEffect(effect));
        return await character.SaveAsync();
    }

    [TestMethod]
    public void Options_ExtraTVOnlyForWhatThePowerHas()
    {
        var power = new PowerSettings { Requirements = new PowerRequirements { Gestures = true } };
        var request = new CastRequest { SkipGestures = true, SkipVocals = true, SkipComponents = true, FasterSteps = 2 };
        Assert.AreEqual(1 + 2, PowerOptions.ExtraTV(power, request), "no vocals or components to skip");
        Assert.IsTrue(PowerOptions.IsSubtle(power, request));
        Assert.IsFalse(PowerOptions.IsSubtle(power, new CastRequest()));
        Assert.IsFalse(PowerOptions.IsSubtle(new PowerSettings(), new CastRequest()), "nothing to skip: the GM's call");
    }

    [TestMethod]
    public async Task Cast_SkippingGesturesAndVocals_HigherTVAndSubtle()
    {
        var alia = await CasterAsync(p => FullCasting(p));
        var bo = await CharacterAsync("Bo", 42);
        RollFor(alia, sv: 1, tv: 10);

        var outcome = await Casting.CastAsync(alia.Id, Ward(bo.Id) with { SkipGestures = true, SkipVocals = true });

        Assert.IsTrue(outcome.Succeeded);
        Assert.AreEqual(1, outcome.SuccessValue, "against TV 8 + 2");
        StringAssert.Contains(outcome.Message, "no gestures, no vocals (+2 TV)");
        Assert.IsTrue(outcome.Subtle);
        var offer = OfferTracker.Get(outcome.OfferId!.Value)!;
        Assert.AreEqual("Someone casts Ward on Bo: Warded.", offer.Describe(), "the target isn't told who cast it");
        var answer = await AcceptAsync(outcome.OfferId);
        Assert.IsFalse(answer.Message.Contains("Alia"));
    }

    [TestMethod]
    public async Task Cast_FullCasting_NotSubtle()
    {
        var alia = await CasterAsync(p => FullCasting(p));
        RollFor(alia, sv: 0);

        var outcome = await Casting.CastAsync(alia.Id, Ward() with { SkipGestures = true });

        Assert.IsFalse(outcome.Subtle, "the vocals are heard");
        Assert.IsNull(outcome.PlayersMessage);
    }

    [TestMethod]
    public async Task Cast_BlockedVocals_RefusedUnlessSkipped()
    {
        var alia = await CasterAsync(p => FullCasting(p));
        alia = await BlockAsync(alia, PowerRequirementNames.Vocals);

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Ward()));
        StringAssert.Contains(ex.Message, "can't speak the words (Gagged): skip the vocals");

        RollFor(alia, sv: 0, tv: 9);
        var outcome = await Casting.CastAsync(alia.Id, Ward() with { SkipVocals = true });
        Assert.IsTrue(outcome.Succeeded);
    }

    [TestMethod]
    public async Task Cast_Components_UsedUpWhateverTheRoll()
    {
        int guano = 0;
        var alia = await CasterAsync();
        guano = await ComponentTemplateAsync();
        var skill = await Services!.GetRequiredService<ISkillDal>().GetSkillAsync("ward");
        FullCasting(skill!.Power!, guano, 2);
        await Services!.GetRequiredService<ISkillDal>().SaveSkillAsync(skill);
        alia = await Characters.FetchAsync(alia.Id);
        await GiveAsync(alia.Id, guano, 3);
        RollFor(alia, sv: -3);

        var outcome = await Casting.CastAsync(alia.Id, Ward());

        Assert.IsFalse(outcome.Succeeded);
        var left = (await Services!.GetRequiredService<ICharacterItemDal>().GetCharacterItemsAsync(alia.Id))
            .Where(i => i.ItemTemplateId == guano).Sum(i => i.StackSize);
        Assert.AreEqual(1, left);

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Ward()));
        StringAssert.Contains(ex.Message, "doesn't have 2 Bat guano to hand: skip the components");

        RollFor(await Characters.FetchAsync(alia.Id), sv: 0, tv: 9);
        outcome = await Casting.CastAsync(alia.Id, Ward() with { SkipComponents = true });
        StringAssert.Contains(outcome.Message, "no components (+1 TV)");
        left = (await Services!.GetRequiredService<ICharacterItemDal>().GetCharacterItemsAsync(alia.Id))
            .Where(i => i.ItemTemplateId == guano).Sum(i => i.StackSize);
        Assert.AreEqual(1, left, "skipped: none used");
    }

    [TestMethod]
    public async Task Cast_FasterDownTheLadder_OneActionAtHigherTV()
    {
        var alia = await CasterAsync(takes: ActionTakes.FullRound);
        RollFor(alia, sv: 0, tv: 9);

        var outcome = await Casting.CastAsync(alia.Id, Ward() with { FasterSteps = 1 });

        Assert.IsFalse(outcome.Started, "one action now");
        Assert.IsTrue(outcome.Succeeded);
        StringAssert.Contains(outcome.Message, "a step faster (+1 TV)");
    }

    [TestMethod]
    public async Task Cast_FasterButStillRounds_StartsForFewerRoundsAndRollsHigherWhenItCompletes()
    {
        var alia = await CasterAsync(takes: ActionTakes.Rounds, takesRounds: 3);

        var outcome = await Casting.CastAsync(alia.Id, Ward() with { FasterSteps = 1, SkipVocals = false });

        StringAssert.Contains(outcome.Message, "(2 rounds");
        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        Assert.AreEqual(1, action.Payload.Cast!.ExtraTV);
        RollFor(alia, sv: 0, tv: 9);
        var done = await Services!.GetRequiredService<FullRoundActionCompleter>().CompleteAsync(alia, action.Payload, null);
        StringAssert.Contains(done!.Line, "vs TV 9");
    }

    [TestMethod]
    public async Task Cast_OptionsOutOfRangeOrWithoutARoll_Refused()
    {
        var alia = await CasterAsync();
        StringAssert.Contains((await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() =>
            Casting.CastAsync(alia.Id, Ward() with { FasterSteps = 1 }))).Message, "already takes one action");

        var plain = await CasterAsync(p => { FullCasting(p); p.Check.Kind = PowerCheckKind.None; }, takes: ActionTakes.FullRound);
        StringAssert.Contains((await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() =>
            Casting.CastAsync(plain.Id, Ward() with { FasterSteps = 1 }))).Message, "can't be cast faster");
    }

    [TestMethod]
    public async Task Cast_NoRollWithVocalsBlocked_SkipsThem()
    {
        var alia = await CasterAsync(p => { FullCasting(p); p.Check.Kind = PowerCheckKind.None; });
        alia = await BlockAsync(alia, PowerRequirementNames.Vocals);

        var outcome = await Casting.CastAsync(alia.Id, Ward() with { SkipVocals = true });

        Assert.IsTrue(outcome.Succeeded);
    }

    [TestMethod]
    public async Task Cast_Subtle_EffectDoesNotNameItsSource()
    {
        var alia = await CasterAsync(p => FullCasting(p));
        var bo = await CharacterAsync("Bo", 42);
        RollFor(alia, sv: 0, tv: 10);

        var outcome = await Casting.CastAsync(alia.Id, Ward(bo.Id) with { SkipGestures = true, SkipVocals = true });
        await AcceptAsync(outcome.OfferId);

        bo = await Characters.FetchAsync(bo.Id);
        Assert.AreEqual(PowerCastResolver.UnknownSource, bo.Effects.Single(e => e.Name == "Warded").Source);
    }

    [TestMethod]
    public async Task Complete_SubtleCast_ConcentratingOnTheTimelineAndAnOfferNamingNoCaster()
    {
        var alia = await CasterAsync(p => FullCasting(p), takes: ActionTakes.FullRound);
        var bo = await CharacterAsync("Bo", 42);

        await Casting.CastAsync(alia.Id, Ward(bo.Id) with { SkipGestures = true, SkipVocals = true });

        alia = await Characters.FetchAsync(alia.Id);
        var action = FullRoundActions.Current(alia)!;
        Assert.AreEqual("Concentrating", action.Payload.Name, "the timeline doesn't say what it is");
        bo = await Characters.FetchAsync(bo.Id);
        RollFor(alia, sv: 0, tv: 10);
        await Services!.GetRequiredService<FullRoundActionCompleter>()
            .CompleteAsync(alia, action.Payload, new Dictionary<int, CharacterEdit> { [bo.Id] = bo });
        var offer = OfferTracker.WaitingFor(bo.Id).Single();
        Assert.IsTrue(offer.Subtle);
        Assert.AreEqual("Someone", offer.FromName);
    }

    [TestMethod]
    public async Task EffectForm_BlocksRequirements_RoundTrip()
    {
        await CasterAsync();
        var form = new EffectForm { Name = "Bound" };
        form.BlocksRequirements.Add(PowerRequirementNames.Gestures);
        var state = EffectState.Deserialize(form.BehaviorState());
        CollectionAssert.AreEqual(new[] { PowerRequirementNames.Gestures }, state.BlocksRequirements);

        var loaded = EffectForm.FromRecord(EffectPortal.CreateChild(EffectType.Condition, "Bound", null, (int?)null, form.BehaviorState()));
        Assert.IsTrue(loaded.BlocksRequirements.Contains(PowerRequirementNames.Gestures));
    }

    // ----- the RV scales (stage 5d) -----

    [TestMethod]
    public async Task Cast_ReadsRVe_EffectLastsItsDurationTimesRVe()
    {
        var alia = await CasterAsync(p => p.Outcome.Scale = PowerScale.RVe);
        RollFor(alia, sv: 6); // RVe 4

        var outcome = await Casting.CastAsync(alia.Id, Ward());

        StringAssert.Contains(outcome.Message, "40 rounds, RVe 4");
        var warded = (await Characters.FetchAsync(alia.Id)).Effects.Single(e => e.Name == "Warded");
        Assert.AreEqual(Start + 40 * GameRules.SecondsPerRound, warded.ExpiresAtEpochSeconds);
    }

    [TestMethod]
    public async Task Cast_FailsBadly_TheScalesBacklashToo()
    {
        var alia = await CasterAsync(p => p.Outcome.Scale = PowerScale.RVe);
        RollFor(alia, sv: -8);

        var outcome = await Casting.CastAsync(alia.Id, Ward());

        StringAssert.Contains(outcome.Message, "-1 to all AS for 4 rounds");
        StringAssert.Contains(outcome.Message, "-2 AV for 2 rounds");
        alia = await Characters.FetchAsync(alia.Id);
        var backlash = alia.Effects.Single(e => e.Name == "Ward backlash");
        Assert.AreEqual(Start + 2 * GameRules.SecondsPerRound, backlash.ExpiresAtEpochSeconds);
        Assert.IsTrue(alia.Effects.Any(e => e.Name == "Ward failed"), "beside the power's own fail penalty");
    }

    [TestMethod]
    public async Task Cast_FailsMildly_NoBacklash()
    {
        var alia = await CasterAsync();
        RollFor(alia, sv: -2);

        await Casting.CastAsync(alia.Id, Ward());

        Assert.IsFalse((await Characters.FetchAsync(alia.Id)).Effects.Any(e => e.Name == "Ward backlash"));
    }

    [TestMethod]
    public async Task Cast_ReadsRVr_Reported()
    {
        var alia = await CasterAsync(p => p.Outcome.Scale = PowerScale.RVr);
        RollFor(alia, sv: 8);

        var outcome = await Casting.CastAsync(alia.Id, Ward());

        StringAssert.Contains(outcome.Message, "RVr Great");
    }

    [TestMethod]
    public async Task Cast_OnSomeoneElse_ReadingOnTheCastersLine()
    {
        var alia = await CasterAsync(p => p.Outcome.Scale = PowerScale.RVr);
        var bo = await CharacterAsync("Bo", 43);
        RollFor(alia, sv: 8);

        var outcome = await Casting.CastAsync(alia.Id, Ward(bo.Id));

        StringAssert.Contains(outcome.Message, "waiting for Bo");
        StringAssert.Contains(outcome.Message, "RVr Great");
    }

    [TestMethod]
    public async Task Offer_HealsByRVe()
    {
        var alia = await CasterAsync(p =>
        {
            p.Outcome = new PowerOutcome { Healing = PowerHealing.AtOnceBySV, Scale = PowerScale.RVe };
        });
        var bo = await CharacterAsync("Bo", 43);
        bo.Fatigue.Value = bo.Fatigue.BaseValue - 8;
        bo = await bo.SaveAsync();
        RollFor(alia, sv: 8); // RVe 6; the healing table would give 8
        var outcome = await Casting.CastAsync(alia.Id, Ward(bo.Id));

        var offer = OfferTracker.Get(outcome.OfferId!.Value)!;
        Assert.AreEqual(6, offer.Healing);
        var answer = await AcceptAsync(outcome.OfferId!.Value);

        StringAssert.Contains(answer.Message, "heals 6 FAT and VIT");
        Assert.AreEqual(6, (await Characters.FetchAsync(bo.Id)).Fatigue.PendingHealing);
    }

    // ----- the targets' answer (stage 5c) -----

    private Messaging.ITargetingInteractionManager Targeting => Services!.GetRequiredService<Messaging.ITargetingInteractionManager>();
    private ExchangePayments Payments => Services!.GetRequiredService<ExchangePayments>();
    private System.Security.Principal.IPrincipal Caller => Services!.GetRequiredService<ApplicationContext>().User;

    private async Task<int> WilASAsync(int characterId) =>
        PowerResistance.AbilityScore(await Characters.FetchAsync(characterId), "WIL").AbilityScore;

    [TestMethod]
    [DataRow(-1, true)] // resistance 1 short of the cast's total: it takes hold
    [DataRow(1, false)] // resisted
    public async Task Offer_Resisted_IsAResistedPowerAttack(int overAV, bool takesHold)
    {
        var alia = await CasterAsync(p =>
        {
            p.Outcome = new PowerOutcome { Healing = PowerHealing.AtOnceBySV, EffectTemplateId = _templateId };
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Sustained, SustainTier = PowerSustainTier.Minor };
        });
        var bo = await CharacterAsync("Bo", 43);
        bo.Fatigue.Value = bo.Fatigue.BaseValue - 5;
        bo = await bo.SaveAsync();
        RollFor(alia, sv: 4);
        var outcome = await Casting.CastAsync(alia.Id, Ward(bo.Id));
        var av = 8 + 4;

        var answer = await Offers.AnswerAsync(outcome.OfferId!.Value, PowerOfferChoice.Resist);

        Assert.IsTrue(answer.Answered, answer.Message);
        StringAssert.Contains(answer.Message, $"resists Alia's Ward (WIL against AV {av})");
        var interaction = Targeting.GetInteraction(answer.InteractionId!.Value)!;
        Assert.IsTrue(interaction.AttackerConfirmed, "the cast is its side");
        var cast = interaction.AttackerData.PowerAttack!;
        Assert.AreEqual(av, cast.AV);
        Assert.AreEqual("WIL", cast.ResistWith);
        Assert.AreEqual("Warded", cast.EffectName);
        Assert.AreEqual(HealingTable.Amount(4), cast.Healing);

        _dice.Queue4dFPlusResults(av + overAV - await WilASAsync(bo.Id));
        Assert.IsTrue((await Payments.LockInDefenseAsync(Caller, interaction.InteractionId,
            new Messaging.TargetingDefenderData { DefenseType = DefenseType.Passive })).Confirmed);
        await Payments.ApplyHitAsync(Caller, interaction.InteractionId);
        await Payments.ApplyAttackerAftermathAsync(Caller, interaction.InteractionId);

        bo = await Characters.FetchAsync(bo.Id);
        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(takesHold, bo.Effects.Any(e => e.Name == "Warded"));
        Assert.AreEqual(takesHold ? HealingTable.Amount(4) : 0, bo.Fatigue.PendingHealing);
        Assert.AreEqual(takesHold, alia.Effects.Any(e => e.EffectType == EffectType.Concentration),
            "resisted, there is nothing to sustain");
        if (takesHold)
            Assert.AreEqual(alia.Effects.Single(e => e.EffectType == EffectType.Concentration).Id,
                bo.Effects.Single(e => e.Name == "Warded").SourceEffectId, "linked to the caster's concentration");
    }

    [TestMethod]
    public void ResistedAttack_RangeBoughtWithX_ReachesAsTheCastDid()
    {
        var offer = new PowerOffer
        {
            CasterId = 1, PowerName = "Ward", X = 2, Roll = new CastRoll(true, 1, ""),
            Power = new PowerSettings
            {
                Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Other, Range = 3 },
                Pump = new PowerPump { Buys = PowerPumpBuys.Range }
            }
        };

        var attack = PowerOfferService.ResistedAttack(offer);

        Assert.AreEqual(5, attack.PowerAttack!.Range);
        Assert.AreEqual(5, attack.Reach);
    }

    [TestMethod]
    public void Offer_FromAHiddenNpc_NamesNoCaster()
    {
        var offer = new PowerOffer { CasterName = "Shade", CasterHidden = true };
        Assert.AreEqual("Someone", offer.FromName);
        Assert.AreEqual("Shade", (offer with { CasterHidden = false }).FromName);
    }

    [TestMethod]
    public async Task Offer_AcceptedAfterTheCasterStoppedSustaining_Lapses()
    {
        var alia = await CasterAsync(p =>
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Sustained, SustainTier = PowerSustainTier.Minor });
        var bo = await CharacterAsync("Bo", 43);
        RollFor(alia, sv: 1);
        var outcome = await Casting.CastAsync(alia.Id, Ward(bo.Id));
        alia = await Characters.FetchAsync(alia.Id);
        Assert.IsTrue(alia.Effects.RemoveEffect(alia.Effects.Single(e => e.EffectType == EffectType.Concentration).Id));
        alia = await alia.SaveAsync();

        var answer = await Offers.AnswerAsync(outcome.OfferId!.Value, PowerOfferChoice.Accept);

        Assert.IsTrue(answer.Answered, answer.Message);
        StringAssert.Contains(answer.Message, "no longer sustained");
        Assert.IsFalse((await Characters.FetchAsync(bo.Id)).Effects.Any(e => e.Name == "Warded"));
        Assert.AreEqual(0, OfferTracker.WaitingFor(bo.Id).Count);
    }

    [TestMethod]
    public async Task Offer_ResistedAndCalledOff_EndsTheSustain()
    {
        var alia = await CasterAsync(p =>
            p.Lasting = new PowerLasting { Kind = PowerLastingKind.Sustained, SustainTier = PowerSustainTier.Minor });
        var bo = await CharacterAsync("Bo", 43);
        RollFor(alia, sv: 1);
        var outcome = await Casting.CastAsync(alia.Id, Ward(bo.Id));
        var answer = await Offers.AnswerAsync(outcome.OfferId!.Value, PowerOfferChoice.Resist);
        Assert.IsTrue(answer.Answered, answer.Message);

        await Payments.CancelAsync(answer.InteractionId!.Value, "The GM called it off.");

        // Ended apart from the call-off
        var sustained = true;
        for (var i = 0; i < 100 && sustained; i++)
        {
            await Task.Delay(50);
            sustained = (await Characters.FetchAsync(alia.Id)).Effects.Any(e => e.EffectType == EffectType.Concentration);
        }
        Assert.IsFalse(sustained, "nothing to sustain once the resisted power is called off");
    }

    [TestMethod]
    public async Task Offer_AnsweredByNeitherItsPlayerNorTheGm_Refused()
    {
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);
        RollFor(alia, sv: 1);
        var outcome = await Casting.CastAsync(alia.Id, Ward(bo.Id));

        SignIn(44, GameMechanics.Player.Roles.Player);
        var answer = await Offers.AnswerAsync(outcome.OfferId!.Value, PowerOfferChoice.Accept);
        var seen = await Offers.GetWaitingForAsync(bo.Id);

        Assert.IsFalse(answer.Answered);
        StringAssert.Contains(answer.Message, "Only Bo's player or the GM");
        Assert.AreEqual(0, seen.Count);
        Assert.AreEqual(1, OfferTracker.WaitingFor(bo.Id).Count, "still waiting");
    }

    [TestMethod]
    public async Task Offer_ForAnNpc_TheGmAnswers()
    {
        var alia = await CasterAsync();
        var guard = await CharacterAsync("Guard", 42);
        guard.IsNpc = true;
        guard.VisibleToPlayers = true;
        guard = await guard.SaveAsync();
        RollFor(alia, sv: 1);
        var outcome = await Casting.CastAsync(alia.Id, Ward(guard.Id));

        SignIn(42, GameMechanics.Player.Roles.Player); // the table's GM
        Assert.AreEqual(0, (await Offers.GetWaitingForAsync(guard.Id, ownOnly: true)).Count, "an NPC's offers aren't anyone's own");
        Assert.AreEqual(1, (await Offers.GetTableOffersAsync(_tableId)).Count);
        var answer = await Offers.AnswerAsync(outcome.OfferId!.Value, PowerOfferChoice.Accept);

        StringAssert.Contains(answer.Message, "The GM, for Guard, accepts Alia's Ward");
        SignIn(42, GameMechanics.Player.Roles.Administrator);
        Assert.IsTrue((await Characters.FetchAsync(guard.Id)).Effects.Any(e => e.Name == "Warded"));
    }

    [TestMethod]
    public async Task Offer_TargetLeftTheTable_LapsesAndTheSustainingEnds()
    {
        var alia = await CasterAsync(p => p.Lasting = new PowerLasting { Kind = PowerLastingKind.Sustained, SustainTier = PowerSustainTier.Minor });
        var bo = await CharacterAsync("Bo", 43);
        RollFor(alia, sv: 1);
        await Casting.CastAsync(alia.Id, Ward(bo.Id));
        Assert.IsTrue((await Characters.FetchAsync(alia.Id)).Effects.Any(e => e.EffectType == EffectType.Concentration));

        await Tables.RemoveCharacterFromTableAsync(_tableId, bo.Id);

        Assert.AreEqual(0, (await Offers.GetTableOffersAsync(_tableId)).Count);
        Assert.AreEqual(0, OfferTracker.WaitingFor(bo.Id).Count);
        Assert.IsFalse((await Characters.FetchAsync(alia.Id)).Effects.Any(e => e.EffectType == EffectType.Concentration));
    }

    [TestMethod]
    public async Task Offer_TargetDiedBeforeAccepting_NothingLands()
    {
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);
        RollFor(alia, sv: 1);
        var outcome = await Casting.CastAsync(alia.Id, Ward(bo.Id));
        bo = await Characters.FetchAsync(bo.Id);
        bo.DiedAtGameTime = Start;
        bo = await bo.SaveAsync();

        var answer = await AcceptAsync(outcome.OfferId);

        StringAssert.Contains(answer.Message, "Bo is dead: nothing lands");
        Assert.IsFalse((await Characters.FetchAsync(bo.Id)).Effects.Any(e => e.Name == "Warded"));
    }

    [TestMethod]
    public async Task Offer_HealingLikeTreatmentOnly_NothingToAnswer()
    {
        var alia = await CasterAsync(p => p.Outcome = new PowerOutcome { Healing = PowerHealing.LikeMedical }, postUseRounds: 3);
        var bo = await CharacterAsync("Bo", 43);
        RollFor(alia, sv: 2);

        var outcome = await Casting.CastAsync(alia.Id, Ward(bo.Id));

        Assert.IsNull(outcome.OfferId);
        Assert.AreEqual(0, OfferTracker.WaitingFor(bo.Id).Count);
        Assert.IsFalse(PowerOffers.Holds(new PowerSettings { Outcome = new PowerOutcome { Healing = PowerHealing.LikeMedical } }));
    }

    [TestMethod]
    public async Task Offer_OnYourself_LandsAtOnce()
    {
        var alia = await CasterAsync();
        RollFor(alia, sv: 1);

        var outcome = await Casting.CastAsync(alia.Id, Ward());

        Assert.IsNull(outcome.OfferId);
        Assert.IsTrue((await Characters.FetchAsync(alia.Id)).Effects.Any(e => e.Name == "Warded"));
    }
}
