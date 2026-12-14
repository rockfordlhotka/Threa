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

    private int _templateId;
    private Guid _tableId;

    /// <summary>
    /// A table at <see cref="Start"/>, the effect template "Warded" (10 rounds), the power skill "Ward" with
    /// <paramref name="power"/>, and the caster Alia (player 42) at the table with Fire Mana 5 (a full pool) and Ward 3.
    /// </summary>
    private async Task<CharacterEdit> CasterAsync(Action<PowerSettings>? power = null, ActionTakes takes = ActionTakes.OneAction,
        int takesRounds = 0, int postUseRounds = 0)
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

        var caster = await CharacterAsync("Alia", 42, ("Fire Mana", 5), ("Ward", 3));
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
    public void FailPenaltyRounds_TwoPerNamedPointOnePerGeneric()
    {
        var power = new PowerSettings
        {
            PoolCosts = [new PowerPoolCost { Pool = Fire, Amount = 2 }, new PowerPoolCost { Pool = PowerPools.Source("solara"), Amount = 1 }],
            GenericCost = 3
        };
        Assert.AreEqual(2 * 3 + 3, PowerCasting.FailPenaltyRounds(power));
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

    [TestMethod]
    public async Task Cast_OnAnotherPlayersCharacter_LandsOnThemAsTheCastersPlayer()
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
        SignIn(42, GameMechanics.Player.Roles.Player);
        RollFor(alia, sv: 4);

        var outcome = await Casting.CastAsync(alia.Id, Ward(bo.Id));

        Assert.IsTrue(outcome.TargetChanged);
        StringAssert.Contains(outcome.Message, "on Bo");
        StringAssert.Contains(outcome.Message, $"Bo heals {HealingTable.Amount(4)} FAT and VIT");
        SignIn(42, GameMechanics.Player.Roles.Administrator);
        bo = await Characters.FetchAsync(bo.Id);
        Assert.AreEqual(HealingTable.Amount(4), bo.Fatigue.PendingHealing);
        Assert.AreEqual(HealingTable.Amount(4), bo.Vitality.PendingHealing);
        Assert.AreEqual("Alia", bo.Effects.Single(e => e.Name == "Warded").Source);
        Assert.AreEqual(3, (await Characters.FetchAsync(alia.Id)).Pool(Fire)!.Current);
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
        var alia = await CasterAsync(p => p.Delivery.Kind = PowerDeliveryKind.Attack);
        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Ward()));
        StringAssert.Contains(ex.Message, "later stage");

        alia = await CasterAsync(p => p.Check.Kind = PowerCheckKind.TargetResistance);
        ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Ward()));
        StringAssert.Contains(ex.Message, "unwilling target");
    }

    [TestMethod]
    public async Task Cast_Sustained_CasterConcentratesAndBreakingItRemovesTheEffect()
    {
        var alia = await CasterAsync(p => p.Lasting = new PowerLasting { Kind = PowerLastingKind.Sustained, SustainTier = PowerSustainTier.Major });
        var bo = await CharacterAsync("Bo", 42);
        RollFor(alia, sv: 1);

        var outcome = await Casting.CastAsync(alia.Id, Ward(bo.Id));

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

        StringAssert.Contains(ex.Message, "Solara is cut off here");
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

        StringAssert.Contains(done, "Alia's casting of Ward on Bo completes");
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

        StringAssert.Contains(done, "Bo isn't here: nothing happens");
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
        var alia = await CasterAsync();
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

        StringAssert.Contains(done, "Bo is dead: nothing happens");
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

        StringAssert.Contains(done, "its effect was deleted");
        StringAssert.Contains(done, "nothing to sustain");
        Assert.IsFalse(alia.Effects.Any(e => e.EffectType == EffectType.Concentration), "no drain for nothing");
    }
}
