using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Powers;
using GameMechanics.Security;
using GameMechanics.Skills;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Rituals as powers (design/POWERS.md decisions 52, 59, 60; stage 8b): a power whose timing is an extended
/// action. Its power is gathered over the steps, its TV priced as any casting but uncapped; it is begun (not cast)
/// as an extended action, its steps pay its pool costs and gather its components, and completing it delivers its
/// outcome as the power's (a Self cast on the leader, an offer for someone else, or - an attack, area, chain or
/// place, or a check against the target - reported for the GM to apply).
/// </summary>
[TestClass]
public class RitualTests : TestBase
{
    private const long Start = 2_000_000;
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
    private IExtendedActionDal Actions => Services!.GetRequiredService<IExtendedActionDal>();
    private ExtendedActionService Extended => Services!.GetRequiredService<ExtendedActionService>();
    private PowerCastingService Casting => Services!.GetRequiredService<PowerCastingService>();
    private PowerOfferTracker OfferTracker => Services!.GetRequiredService<PowerOfferTracker>();
    private IEffectTemplateDal Templates => Services!.GetRequiredService<IEffectTemplateDal>();
    private IDataPortal<SkillDefinitionEdit> SkillDefs => Services!.GetRequiredService<IDataPortal<SkillDefinitionEdit>>();
    private IActivityLogService ActivityLog => Services!.GetRequiredService<IActivityLogService>();

    private Guid _tableId;
    private int _templateId;

    /// <summary>
    /// A table at <see cref="Start"/>, the effect template "Warded" (10 rounds), the ritual power skill "Ward"
    /// with <paramref name="power"/>, and the caster Alia (player 42, the table's GM) at the table with Fire Mana 5.
    /// </summary>
    private async Task<CharacterEdit> RitualTableAsync(Action<PowerSettings>? power = null,
        string skillId = "ward", string skillName = "Ward")
    {
        InitServices();
        var template = await Templates.SaveTemplateAsync(new EffectTemplateDto
        {
            Name = "Warded", EffectType = EffectType.Buff, DurationType = DurationType.Rounds,
            DefaultDurationValue = 10, StateJson = new EffectState().Serialize()
        });
        _templateId = template.Id;
        var settings = new PowerSettings
        {
            Ritual = new PowerRitual(),
            PoolCosts = [new PowerPoolCost { Pool = Fire, Amount = 2 }],
            Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 },
            Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Self, Range = 0 },
            Outcome = new PowerOutcome { EffectTemplateId = template.Id },
            Lasting = new PowerLasting { Kind = PowerLastingKind.Duration },
            Tags = [PowerTags.Magical]
        };
        power?.Invoke(settings);
        await Services!.GetRequiredService<ISkillDal>().SaveSkillAsync(new Skill
        {
            Id = skillId, Name = skillName, Category = SkillCategory.Spell, PrimaryAttribute = "WIL", IsMagic = true,
            Untrained = 7, Trained = 4, Power = settings
        });
        var table = Tables.GetBlank();
        table.Name = "Keep";
        table.GameMasterId = 42;
        table.Status = TableStatus.Active;
        table.StartTimeSeconds = Start;
        _tableId = (await Tables.SaveTableAsync(table)).Id;
        return await CharacterAsync("Alia", 42, ("Fire Mana", 5), (skillName, 3));
    }

    private async Task<CharacterEdit> CharacterAsync(string name, int playerId, params (string Skill, int Level)[] skills)
    {
        var character = Characters.Create(playerId);
        character.Name = name;
        foreach (var (skillName, level) in skills)
        {
            var skill = await character.Skills.AddSkillAsync(skillName,
                Services!.GetRequiredService<IDataPortal<Reference.SkillList>>(),
                Services!.GetRequiredService<IChildDataPortal<SkillEdit>>());
            skill.Level = level;
        }
        character = await character.SaveAsync();
        await Tables.AddCharacterToTableAsync(new TableCharacter
            { TableId = _tableId, CharacterId = character.Id, PlayerId = playerId, CharacterName = name });
        character = await Characters.FetchAsync(character.Id);
        character.ActionPoints.Available = 6;
        return await character.SaveAsync();
    }

    /// <summary>Queues the 4dF+ roll that gives the step's SV <paramref name="sv"/> against the step TV.</summary>
    private void RollStep(int characterId, string skillName, int sv, int stepTv, int boost = 0)
    {
        var character = Characters.FetchAsync(characterId).GetAwaiter().GetResult();
        var context = SkillCheckContext.Find(character, skillName)!;
        var penalty = ActionAbilityScore.MultipleActionPenalty(character);
        _dice.Queue4dFPlusResults(stepTv + sv - (context.AbilityScore + boost + penalty));
    }

    private List<ActivityLogMessage> LoggedFrom(Guid tableId)
    {
        var log = new List<ActivityLogMessage>();
        ActivityLog.Subscribe(tableId, m => log.Add(m));
        return log;
    }

    private static string Broken(Csla.Core.BusinessBase target) => target.BrokenRulesCollection.ToString();

    // ----- the settings (rule 1, 2): a ritual's TV and reach are uncapped; it takes no generic cost, no X -----

    private async Task<SkillDefinitionEdit> NewSpellAsync(string id = "ritual-test")
    {
        InitServices(seedData: false);
        var skill = await SkillDefs.CreateAsync();
        skill.Id = id;
        skill.Name = "Ritual Test";
        skill.PrimaryAttribute = "INT";
        skill.Category = SkillCategory.Spell;
        return skill;
    }

    [TestMethod]
    public async Task Settings_RitualTvUncappedOthersCapped()
    {
        var skill = await NewSpellAsync();
        var power = skill.Power;
        power.CheckKind = PowerCheckKind.FixedTV;
        power.Delivery = PowerDeliveryKind.Self;

        // A non-ritual's fixed TV is capped at MaxPowerTV (decision 52)
        power.IsRitual = false;
        power.CheckTV = GameRules.MaxPowerTV + 1;
        StringAssert.Contains(Broken(power), "between 1 and");
        power.CheckTV = 8;
        Assert.IsTrue(power.IsValid, Broken(power));

        // A ritual's TV is priced as any casting but isn't capped (decision 59); the minimum of 1 stays
        power.IsRitual = true;
        power.CheckTV = GameRules.MaxPowerTV + 1;
        Assert.IsTrue(power.IsValid, Broken(power));
        power.CheckTV = 0;
        StringAssert.Contains(Broken(power), "at least 1");
        power.CheckTV = 8;
        Assert.IsTrue(power.IsValid, Broken(power));
    }

    [TestMethod]
    public async Task Settings_RitualReachUncapped()
    {
        var skill = await NewSpellAsync();
        var power = skill.Power;
        power.CheckKind = PowerCheckKind.FixedTV;
        power.CheckTV = 8;
        power.Delivery = PowerDeliveryKind.Other;
        power.Range = 0;

        // A non-ritual's range past 10 km (MaxPowerRangeValue) is a ritual's (decision 52)
        power.IsRitual = false;
        power.Range = GameRules.MaxPowerRangeValue + 1;
        StringAssert.Contains(Broken(power), "ritual");
        power.Range = 0;
        Assert.IsTrue(power.IsValid, Broken(power));

        // A ritual's range isn't capped
        power.IsRitual = true;
        power.Range = GameRules.MaxPowerRangeValue + 50;
        Assert.IsTrue(power.IsValid, Broken(power));
    }

    [TestMethod]
    public async Task Settings_RitualRefusesGenericCostAndX()
    {
        var skill = await NewSpellAsync();
        var power = skill.Power;
        power.CheckKind = PowerCheckKind.FixedTV;
        power.CheckTV = 8;
        power.Delivery = PowerDeliveryKind.Self;
        power.IsRitual = true;
        Assert.IsTrue(power.IsValid, Broken(power));

        power.GenericCost = 2;
        StringAssert.Contains(Broken(power), "no generic cost");
        power.GenericCost = 0;
        power.VariableCost = true;
        StringAssert.Contains(Broken(power), "no X");
        power.VariableCost = false;
        Assert.IsTrue(power.IsValid, Broken(power));
    }

    // ----- casting a ritual is refused: it is begun as an extended action (rule 4) -----

    [TestMethod]
    public async Task CastingARitualIsRefused()
    {
        var alia = await RitualTableAsync();
        var power = PowerCasting.Find(alia, "ward")!;
        Assert.IsTrue(PowerCasting.IsRitual(power.Power));
        StringAssert.Contains(PowerCasting.NotYet(power) ?? string.Empty, "is a ritual: begin it as an extended action");

        var request = new CastRequest { SkillId = "ward", Cost = ActionCost.For(ActionCostType.TwoAP) };
        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, request));
        StringAssert.Contains(ex.Message, "is a ritual");
    }

    // ----- beginning one (rule 4): the action is set up from the power and the caster joins it at once -----

    [TestMethod]
    public async Task BeginRitual_CreatesTheActionFromThePowerAndJoinsTheCaster()
    {
        var alia = await RitualTableAsync();
        var log = LoggedFrom(_tableId);

        var action = await Extended.BeginRitualAsync(alia.Id, "ward", null);
        var stored = await Actions.GetAsync(action.Id);

        Assert.AreEqual(ExtendedActionStatus.Running, stored.Status);
        Assert.AreEqual(ExtendedActionKind.Ritual, stored.Kind);
        Assert.AreEqual("Ward", stored.Name);
        CollectionAssert.AreEqual(new[] { "Ward" }, stored.Skills.ToArray());
        Assert.AreEqual(8, stored.StepTV, "the ritual's step TV");
        Assert.AreEqual(0, stored.StepTVRise);
        Assert.AreEqual(60, stored.StepSeconds);
        Assert.AreEqual(1, stored.RiskPerFailure);
        Assert.AreEqual(8, stored.TV, "the power's check TV is the ritual's TV");
        Assert.AreEqual("ward", stored.PowerSkillId);
        Assert.AreEqual(alia.Id, stored.LeaderId);
        Assert.AreEqual(alia.Id, stored.TargetId, "a Self ritual's target is the caster");
        Assert.AreEqual(alia.Name, stored.TargetName);
        Assert.IsFalse(stored.HideTV, "the TV is shown");
        Assert.IsTrue(stored.RuinedByBreak);
        Assert.AreEqual(2, stored.StepCosts.Single(c => c.Pool == Fire).Amount, "the power's pool cost is each step's");
        Assert.IsTrue(stored.Participants.Any(p => p.CharacterId == alia.Id), "the caster joins at once");
        Assert.IsTrue(log.Any(m => m.Message == "Alia begins the ritual Ward."), "the begin line");
    }

    [TestMethod]
    public async Task BeginRitual_AStepPaysThePowersPoolCost()
    {
        var alia = await RitualTableAsync();
        var action = await Extended.BeginRitualAsync(alia.Id, "ward", null);

        RollStep(alia.Id, "Ward", sv: 0, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Ward" });

        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(3, alia.Pool(Fire)!.Current, "2 of the 5 Fire spent on the step");
    }

    [TestMethod]
    public async Task BeginRitual_OtherTargetMustBeAtTheTableAndAlive()
    {
        var alia = await RitualTableAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Other, Range = 3 });

        // No target named for an Other ritual: refused
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginRitualAsync(alia.Id, "ward", null));
        StringAssert.Contains(ex.Message, "pick who it is begun for");

        // Someone not at the table: refused
        var loner = Characters.Create(45);
        loner.Name = "Loner";
        loner = await loner.SaveAsync();
        ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginRitualAsync(alia.Id, "ward", loner.Id));
        StringAssert.Contains(ex.Message, "isn't at the table");
    }

    [TestMethod]
    public async Task BeginRitual_NonRitualPowerIsRefused()
    {
        var alia = await RitualTableAsync(p => p.Ritual = null);
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginRitualAsync(alia.Id, "ward", null));
        StringAssert.Contains(ex.Message, "isn't a ritual");
    }

    // ----- completing one (rule 5): the outcome is the cast's, delivered as the power's -----

    [TestMethod]
    public async Task CompleteSelfRitual_PutsTheEffectOnTheLeader_PowerHeldBuysDuration()
    {
        var alia = await RitualTableAsync(p => p.Pump = new PowerPump { Fatigue = false, Buys = PowerPumpBuys.Duration });
        var action = await Extended.BeginRitualAsync(alia.Id, "ward", null);

        // One step: SV 8 joins the running AV (8 vs TV 8, SV 0), and 3 power is poured in
        RollStep(alia.Id, "Ward", sv: 8, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Ward", Power = 3 });
        var log = LoggedFrom(_tableId);

        await Extended.CompleteAsLeaderAsync(action.Id, alia.Id);

        alia = await Characters.FetchAsync(alia.Id);
        Assert.IsTrue(alia.Effects.Any(e => e.Name == "Warded"), "the effect is on the leader");
        Assert.IsTrue(log.Any(m => m.Message.Contains("+3 rounds")), "the power held bought 3 rounds of it");
    }

    [TestMethod]
    public async Task CompleteSelfRitualAFailure_AppliesTheFailPenalty()
    {
        var alia = await RitualTableAsync();
        var action = await Extended.BeginRitualAsync(alia.Id, "ward", null);

        // One bad step: the running AV stays under the TV, so the outcome fails
        RollStep(alia.Id, "Ward", sv: -1, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Ward" });

        await Extended.CompleteAsLeaderAsync(action.Id, alia.Id);

        alia = await Characters.FetchAsync(alia.Id);
        Assert.IsFalse(alia.Effects.Any(e => e.Name == "Warded"), "nothing lands");
        Assert.IsTrue(alia.Effects.Any(e => e.Name == "Ward failed"), "the leader gets the fail penalty");
    }

    [TestMethod]
    public async Task CompleteOtherRitual_MakesAnOfferForTheTarget()
    {
        var alia = await RitualTableAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Other, Range = 3 });
        var bo = await CharacterAsync("Bo", 43);
        var action = await Extended.BeginRitualAsync(alia.Id, "ward", bo.Id);
        Assert.AreEqual(bo.Id, action.TargetId);

        // A good step so the outcome succeeds
        RollStep(alia.Id, "Ward", sv: 8, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Ward" });

        await Extended.CompleteAsLeaderAsync(action.Id, alia.Id);

        Assert.IsTrue(OfferTracker.ForTable(_tableId).Any(o => o.TargetId == bo.Id && o.CasterId == alia.Id),
            "the offer waits for Bo to accept or resist it");
    }

    [TestMethod]
    public async Task CompleteAsLeader_OnlyTheLeader()
    {
        var alia = await RitualTableAsync();
        var action = await Extended.BeginRitualAsync(alia.Id, "ward", null);
        var bo = await CharacterAsync("Bo", 43);
        await Extended.JoinAsync(action.Id, bo.Id);

        // Bo works on it but isn't its leader: refused
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.CompleteAsLeaderAsync(action.Id, bo.Id));
        StringAssert.Contains(ex.Message, "Only Alia can complete");

        // Alia is the leader: it completes
        var completed = await Extended.CompleteAsLeaderAsync(action.Id, alia.Id);
        Assert.AreEqual(ExtendedActionStatus.Completed, completed.Status);
    }

    [TestMethod]
    public async Task CompleteAttackRitual_ReportsForTheGmOnly()
    {
        var alia = await RitualTableAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Attack, Range = 3 });
        var action = await Extended.BeginRitualAsync(alia.Id, "ward", null);

        RollStep(alia.Id, "Ward", sv: 8, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Ward" });
        var log = LoggedFrom(_tableId);

        await Extended.CompleteAsync(action.Id);

        alia = await Characters.FetchAsync(alia.Id);
        Assert.IsFalse(alia.Effects.Any(e => e.Name == "Warded"), "nothing is delivered: the GM applies the outcome");
        Assert.IsTrue(log.Any(m => m.Message.Contains("reported for the GM to apply")), "the line says so");
    }
}
