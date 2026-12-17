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
        string skillId = "ward", string skillName = "Ward",
        IReadOnlyList<(string Skill, int Level)>? moreSkills = null)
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
        var skills = new List<(string Skill, int Level)> { ("Fire Mana", 5), (skillName, 3) };
        if (moreSkills != null)
            skills.AddRange(moreSkills);
        return await CharacterAsync("Alia", 42, [.. skills]);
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

    /// <summary>A character at the table, an NPC or not (the roster's line, as <see cref="CharacterAsync"/> adds it).</summary>
    private async Task<int> NpcAtTableAsync(string name, bool visible)
    {
        var npc = Characters.Create(42);
        npc.Name = name;
        npc.IsNpc = true;
        npc.IsTemplate = false;
        npc.VisibleToPlayers = visible;
        npc = await npc.SaveAsync();
        await Tables.AddCharacterToTableAsync(new TableCharacter
        {
            TableId = _tableId, CharacterId = npc.Id, PlayerId = 42, CharacterName = name
        });
        return npc.Id;
    }

    /// <summary>A hidden NPC at the table with the skills and levels, as <see cref="CharacterAsync"/> adds one.</summary>
    private async Task<int> HiddenNpcAsync(string name, params (string Skill, int Level)[] skills)
    {
        var npc = Characters.Create(42);
        npc.Name = name;
        npc.IsNpc = true;
        npc.IsTemplate = false;
        npc.VisibleToPlayers = false;
        foreach (var (skillName, level) in skills)
        {
            var skill = await npc.Skills.AddSkillAsync(skillName,
                Services!.GetRequiredService<IDataPortal<Reference.SkillList>>(),
                Services!.GetRequiredService<IChildDataPortal<SkillEdit>>());
            skill.Level = level;
        }
        npc = await npc.SaveAsync();
        await Tables.AddCharacterToTableAsync(new TableCharacter
            { TableId = _tableId, CharacterId = npc.Id, PlayerId = 42, CharacterName = name });
        npc = await Characters.FetchAsync(npc.Id);
        npc.ActionPoints.Available = 6;
        return (await npc.SaveAsync()).Id;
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
        Assert.AreEqual(5, stored.PowerPerRisk, "the ritual's PowerPerRisk default");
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
    public async Task BeginRitual_TakesTheRitualsPowerPerRisk()
    {
        // Stage 8b (decisions 27, 60): the ritual's PowerPerRisk is the action it begins
        var alia = await RitualTableAsync(p => p.Ritual = new PowerRitual { PowerPerRisk = 3 });
        var action = await Extended.BeginRitualAsync(alia.Id, "ward", null);
        Assert.AreEqual(3, (await Actions.GetAsync(action.Id)).PowerPerRisk);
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

    // ----- the any-one-school mana in a step's cost (decision 51, {M}) -----

    [TestMethod]
    public async Task BeginRitual_AnySchoolStepCost_PaidFromTheChosenSchool()
    {
        var alia = await RitualTableAsync(
            p => p.PoolCosts = [new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 2 }],
            moreSkills: [("Water Mana", 3)]);
        var action = await Extended.BeginRitualAsync(alia.Id, "ward", null);

        RollStep(alia.Id, "Ward", sv: 0, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Ward", AnySchool = "water" });

        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(1, alia.Pool(PowerPools.Mana("water"))!.Current, "2 of the 3 Water spent on the step, as chosen");
        Assert.AreEqual(5, alia.Pool(Fire)!.Current, "Fire Mana untouched");
    }

    [TestMethod]
    public async Task BeginRitual_AnySchoolStepCost_TheOnlySchoolThatCanPayIsChosen()
    {
        // Water Mana 1 cannot pay the 2: Fire is the one chosen without a naming
        var alia = await RitualTableAsync(
            p => p.PoolCosts = [new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 2 }],
            moreSkills: [("Water Mana", 1)]);
        var action = await Extended.BeginRitualAsync(alia.Id, "ward", null);

        RollStep(alia.Id, "Ward", sv: 0, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Ward" });

        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(3, alia.Pool(Fire)!.Current, "the 2 came from Fire Mana");
        Assert.AreEqual(1, alia.Pool(PowerPools.Mana("water"))!.Current, "Water Mana untouched");
    }

    [TestMethod]
    public async Task BeginRitual_AnySchoolStepCost_MoreThanOneSchoolCanPay_RefusedAskingWhich()
    {
        var alia = await RitualTableAsync(
            p => p.PoolCosts = [new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 2 }],
            moreSkills: [("Water Mana", 3)]);
        var action = await Extended.BeginRitualAsync(alia.Id, "ward", null);

        RollStep(alia.Id, "Ward", sv: 0, stepTv: 8);
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Ward" }));

        StringAssert.Contains(ex.Message, "Ward takes 2 mana of any one school: which school pays it?");
        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(5, alia.Pool(Fire)!.Current, "nothing is paid");
    }

    [TestMethod]
    public async Task BeginRitual_OtherTargetMustBeAtTheTableAndAlive()
    {
        var alia = await RitualTableAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Other, Range = 3 });

        // No target named for an Other ritual: refused
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginRitualAsync(alia.Id, "ward", null));
        StringAssert.Contains(ex.Message, "pick who it is begun for");

        // Someone not at the table: refused, as a cast refuses it - the same line, so a player learns no names
        var loner = Characters.Create(45);
        loner.Name = "Loner";
        loner = await loner.SaveAsync();
        ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginRitualAsync(alia.Id, "ward", loner.Id));
        StringAssert.Contains(ex.Message, "isn't at Alia's table");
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
    // ----- the review findings (task E) -----

    [TestMethod]
    public async Task Settings_RitualSaysWhatAPointOfPowerBuys()
    {
        // Finding 1: a ritual's power poured in buys what the pump buys (decision 59), so the ritual says what a
        // point buys, and its settings keep it - not dropped as an ordinary power that doesn't pump's is
        InitServices(seedData: false);
        var skill = await SkillDefs.CreateAsync();
        skill.Id = "ritual-buys";
        skill.Name = "Ritual Buys";
        skill.PrimaryAttribute = "INT";
        skill.Category = SkillCategory.Spell;
        var power = skill.Power;
        power.CheckKind = PowerCheckKind.FixedTV;
        power.CheckTV = 8;
        power.Delivery = PowerDeliveryKind.Self;
        power.IsRitual = true;
        power.PumpBuys = PowerPumpBuys.Duration;
        power.PumpDescription = "a round each";
        Assert.IsTrue(power.IsValid, Broken(power));
        _ = await skill.SaveAsync();

        var stored = await Services!.GetRequiredService<ISkillDal>().GetSkillAsync("ritual-buys");
        Assert.AreEqual(PowerPumpBuys.Duration, stored!.Power!.Pump!.Buys,
            "the ritual's Buys are kept, as a pumped power's or an X's are");
        Assert.AreEqual("a round each", stored.Power!.Pump!.Description);

        // An ordinary power that neither pumps nor takes an X says nothing, and its unasked-for Buys drop
        var plain = await SkillDefs.CreateAsync();
        plain.Id = "plain-buys";
        plain.Name = "Plain";
        plain.PrimaryAttribute = "INT";
        plain.Category = SkillCategory.Spell;
        plain.Power.CheckKind = PowerCheckKind.FixedTV;
        plain.Power.CheckTV = 8;
        plain.Power.Delivery = PowerDeliveryKind.Self;
        plain.Power.PumpBuys = PowerPumpBuys.Duration;
        _ = await plain.SaveAsync();
        var storedPlain = await Services!.GetRequiredService<ISkillDal>().GetSkillAsync("plain-buys");
        Assert.AreEqual(PowerPumpBuys.None, storedPlain!.Power!.Pump!.Buys,
            "an ordinary power that doesn't pump takes no X says nothing, and its Buys drop");
    }

    [TestMethod]
    public async Task BeginRitual_HiddenNpcTargetIsRefusedForAPlayerAndItsLinesAreGmOnly()
    {
        // Finding 2: a hidden NPC target is refused for a player as a cast refuses it (the same "isn't at" line,
        // so no name is learned; dead is checked only after), unless the caller is staff - and a hidden NPC
        // target's completion and offer lines are the GM's only
        var alia = await RitualTableAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Other, Range = 3 });
        var shade = await NpcAtTableAsync("Shade", visible: false);
        var deadShade = await NpcAtTableAsync("Dead Shade", visible: false);
        var deadRow = await Characters.FetchAsync(deadShade);
        deadRow.DiedAtGameTime = Start;
        deadRow = await deadRow.SaveAsync();
        // A player character of their own to begin the ritual with (the table's GM, Alia, is staff); the
        // Fire Mana skill, as Alia has, so the step can pay the ritual's pool cost
        var caster = await CharacterAsync("Caster", 45, ("Fire Mana", 5), ("Ward", 3));

        SignIn(45, GameMechanics.Player.Roles.Player);

        // A hidden NPC at the table is refused for a player, as one not at the table is
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginRitualAsync(caster.Id, "ward", shade));
        StringAssert.Contains(ex.Message, "isn't at");
        Assert.IsFalse((await Actions.GetForTableAsync(_tableId)).Any(), "no action is left behind");

        // An unknown id is the same refusal
        ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginRitualAsync(caster.Id, "ward", 999_999));
        StringAssert.Contains(ex.Message, "isn't at");

        // Dead is checked only after: a dead hidden NPC is still "isn't at" for a player, not "is dead"
        ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginRitualAsync(caster.Id, "ward", deadShade));
        StringAssert.Contains(ex.Message, "isn't at");

        // The table's GM is staff: it may begin for the hidden NPC, and the completion and offer are the GM's only
        SignIn(42, GameMechanics.Player.Roles.Administrator, GameMechanics.Player.Roles.GameMaster,
            GameMechanics.Player.Roles.Player);
        var log = LoggedFrom(_tableId);
        var action = await Extended.BeginRitualAsync(caster.Id, "ward", shade);

        RollStep(caster.Id, "Ward", sv: 8, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, caster.Id, new ExtendedActionStepRequest { Skill = "Ward" });
        await Extended.CompleteAsLeaderAsync(action.Id, caster.Id);

        var completion = log.Single(m => m.Message.Contains("is complete"));
        Assert.IsTrue(completion.GmOnly, "a hidden NPC target's completion line is the GM's only");
        var offer = OfferTracker.ForTable(_tableId).Single(o => o.TargetId == shade);
        Assert.IsTrue(offer.GmOnly, "and its offer is the GM's only");
    }

    [TestMethod]
    public async Task BeginRitual_AFailingBeginLeavesNoActionBehind()
    {
        // Finding 3: a failed begin leaves no saved action with no participant in it
        var alia = await RitualTableAsync();

        // The caster can't act: the begin is refused, and no action is left behind
        alia = await Characters.FetchAsync(alia.Id);
        alia.IsPassedOut = true;
        alia = await alia.SaveAsync();
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginRitualAsync(alia.Id, "ward", null));
        StringAssert.Contains(ex.Message, "can't begin");
        Assert.IsFalse((await Actions.GetForTableAsync(_tableId)).Any(), "no action is left behind");

        // The caster can act again but is already in its first ritual: the second begin is refused, and again no
        // second action is left behind
        alia = await Characters.FetchAsync(alia.Id);
        alia.IsPassedOut = false;
        alia = await alia.SaveAsync();
        await Extended.BeginRitualAsync(alia.Id, "ward", null);
        ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.BeginRitualAsync(alia.Id, "ward", null));
        StringAssert.Contains(ex.Message, "already taking part");
        Assert.AreEqual(1, (await Actions.GetForTableAsync(_tableId)).Count, "no second action is left behind");
    }

    [TestMethod]
    public async Task Settings_RitualStepCostsAreOwnPoolsOrSources_NotItems()
    {
        // Finding 4 (task E), lifted for stage 8b: a ritual's pool costs are each step's, and a step pays the
        // stepping character's own pools (a school's mana) and the table's outside sources (drawn on through
        // PowerPoolPayment); an item's pool is still not one - a participant's step can't spend it
        var skill = await NewSpellAsync();
        var power = skill.Power;
        power.CheckKind = PowerCheckKind.FixedTV;
        power.CheckTV = 8;
        power.Delivery = PowerDeliveryKind.Self;
        power.IsRitual = true;
        var costs = Services!.GetRequiredService<IChildDataPortal<PowerCostEdit>>();

        // A school's mana is a participant's own pool: a ritual's step cost may be one
        power.PoolCosts.AddCost(PowerPools.Mana("fire"), 2, costs);
        Assert.IsTrue(power.IsValid, Broken(power));

        // An outside source's pool may be one too (stage 8b: the step draws on the table's state)
        var sourceCost = power.PoolCosts.AddCost(PowerPools.Source("leyline"), 2, costs);
        Assert.IsTrue(power.IsValid, Broken(power));
        power.PoolCosts.Remove(sourceCost);

        // But not an item's pool
        var itemCost = power.PoolCosts.AddCost(PowerPools.Item("battery"), 2, costs);
        StringAssert.Contains(Broken(power), "own pools");
        power.PoolCosts.Remove(itemCost);
        Assert.IsTrue(power.IsValid, Broken(power));

        // An ordinary power may take them (its activation pays outside sources and items itself)
        power.IsRitual = false;
        Assert.IsTrue(power.IsValid, Broken(power));
    }

    [TestMethod]
    public async Task Settings_RitualsPowerPerRisk_IsTheExtendedActions()
    {
        // Stage 8b (decisions 27, 60): a ritual's PowerPerRisk is the action's - the risk rises by 1 at every
        // multiple of the power held (outside-source power counted twice), 0 adding none
        var skill = await NewSpellAsync();
        var power = skill.Power;
        power.CheckKind = PowerCheckKind.FixedTV;
        power.CheckTV = 8;
        power.Delivery = PowerDeliveryKind.Self;
        power.IsRitual = true;
        Assert.AreEqual(5, power.RitualPowerPerRisk, "the default");
        Assert.IsTrue(power.IsValid, Broken(power));

        power.RitualPowerPerRisk = 3;
        Assert.IsTrue(power.IsValid, Broken(power));
        _ = await skill.SaveAsync();
        var stored = await Services!.GetRequiredService<ISkillDal>().GetSkillAsync(skill.Id);
        Assert.AreEqual(3, stored!.Power!.Ritual!.PowerPerRisk, "stored");

        // The begin carries it to the action it creates
        power.RitualPowerPerRisk = -1;
        Assert.IsFalse(power.IsValid, "it can't be negative");
    }

    [TestMethod]
    public async Task CompleteOtherRitual_TargetLeftTheTable_ReportsForTheGm()
    {
        // Finding 5: the Other target left the table since the begin: the outcome is reported for the GM, not offered
        var alia = await RitualTableAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Other, Range = 3 });
        var bo = await CharacterAsync("Bo", 43);
        var action = await Extended.BeginRitualAsync(alia.Id, "ward", bo.Id);

        // A good step so the outcome would succeed
        RollStep(alia.Id, "Ward", sv: 8, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Ward" });

        // Bo leaves the table before the completion
        await Tables.RemoveCharacterFromTableAsync(_tableId, bo.Id);
        var log = LoggedFrom(_tableId);

        await Extended.CompleteAsLeaderAsync(action.Id, alia.Id);

        Assert.IsFalse(OfferTracker.ForTable(_tableId).Any(o => o.TargetId == bo.Id), "no offer is made");
        Assert.IsTrue(log.Any(m => m.Message.Contains("reported for the GM to apply")),
            "the outcome is reported for the GM to apply");
    }

    // ----- the review findings (task G) -----

    [TestMethod]
    public async Task Complete_HiddenNpcLeadersCompletionIsGmOnly()
    {
        // Finding 1: a hidden NPC leader's completion line is the GM's only on every path - the offer (a hidden
        // leader for a target the players see) and the reported-for-the-GM one (an attack ritual)
        var alia = await RitualTableAsync(p => p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Other, Range = 3 });
        // An attack ritual for the reported-for-the-GM path
        await Services!.GetRequiredService<ISkillDal>().SaveSkillAsync(new Skill
        {
            Id = "blast", Name = "Blast", Category = SkillCategory.Spell, PrimaryAttribute = "WIL", IsMagic = true,
            Untrained = 7, Trained = 4,
            Power = new PowerSettings
            {
                Ritual = new PowerRitual(),
                PoolCosts = [new PowerPoolCost { Pool = Fire, Amount = 2 }],
                Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 },
                Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Attack, Range = 3 },
                Outcome = new PowerOutcome { EffectTemplateId = _templateId },
                Lasting = new PowerLasting { Kind = PowerLastingKind.Instant },
                Tags = [PowerTags.Magical]
            }
        });
        var shade = await HiddenNpcAsync("Shade", ("Fire Mana", 5), ("Ward", 3), ("Blast", 3));
        var bo = await CharacterAsync("Bo", 43);
        var log = LoggedFrom(_tableId);

        // The hidden NPC leads an Other ritual for a target the players see: the offer waits for Bo, and the
        // completion line is the GM's only - the target being visible says nothing about the leader
        var action = await Extended.BeginRitualAsync(shade, "ward", bo.Id);
        RollStep(shade, "Ward", sv: 8, stepTv: 8);
        await Extended.TakeStepAsync(action.Id, shade, new ExtendedActionStepRequest { Skill = "Ward" });
        await Extended.CompleteAsLeaderAsync(action.Id, shade);

        var completion = log.Single(m => m.Message.Contains("is complete"));
        Assert.IsTrue(completion.GmOnly, "a hidden NPC leader's completion line is the GM's only");
        Assert.IsTrue(OfferTracker.ForTable(_tableId).Any(o => o.TargetId == bo.Id), "the offer waits for Bo");

        // An attack ritual's outcome is reported for the GM: the completion line is still the GM's only
        var attack = await Extended.BeginRitualAsync(shade, "blast", null);
        RollStep(shade, "Blast", sv: 8, stepTv: 8);
        await Extended.TakeStepAsync(attack.Id, shade, new ExtendedActionStepRequest { Skill = "Blast" });
        await Extended.CompleteAsLeaderAsync(attack.Id, shade);

        var reported = log.Where(m => m.Message.Contains("is complete")).Last();
        StringAssert.Contains(reported.Message, "reported for the GM to apply", "the attack ritual's outcome is reported");
        Assert.IsTrue(reported.GmOnly, "a hidden NPC leader's reported line is the GM's only too");
    }

    [TestMethod]
    public async Task Settings_ChangingACostsPoolReRunsTheRitualRule()
    {
        // Finding 2: the ritual rule re-runs when an existing cost row's pool changes - the CollectionChanged
        // re-check was lost on CSLA's clone on save and never fired for a row's own change
        var skill = await NewSpellAsync();
        var power = skill.Power;
        power.CheckKind = PowerCheckKind.FixedTV;
        power.CheckTV = 8;
        power.Delivery = PowerDeliveryKind.Self;
        power.IsRitual = true;
        var costs = Services!.GetRequiredService<IChildDataPortal<PowerCostEdit>>();
        var cost = power.PoolCosts.AddCost(PowerPools.Mana("fire"), 2, costs);
        Assert.IsTrue(power.IsValid, Broken(power));

        // The row's pool becomes an item's: the rule re-runs on the child change, and the settings are invalid
        cost.Pool = PowerPools.Item("battery");
        Assert.IsFalse(power.IsValid, "changing a cost row's pool re-runs the ritual rule");
        StringAssert.Contains(Broken(power), "own pools");

        // Back to a school's mana, and it is valid again
        cost.Pool = PowerPools.Mana("fire");
        Assert.IsTrue(power.IsValid, Broken(power));
    }

    [TestMethod]
    public async Task CompleteAsLeader_LeaderNoLongerTakingPartIsRefused()
    {
        // Finding 4: a leader who left the action can't complete it any more; the GM still can
        var alia = await RitualTableAsync();
        var action = await Extended.BeginRitualAsync(alia.Id, "ward", null);

        // The GM takes the ruin-on-break off, so leaving doesn't ruin the action
        var stored = await Actions.GetAsync(action.Id);
        await Extended.UpdateSettingsAsync(action.Id, new ExtendedActionSettings
        {
            Name = stored.Name,
            Kind = stored.Kind,
            Skills = [.. stored.Skills],
            StepTV = stored.StepTV,
            StepTVRise = stored.StepTVRise,
            TV = stored.TV,
            StepSeconds = stored.StepSeconds,
            StepCosts = [.. stored.StepCosts],
            StepComponents = [.. stored.StepComponents],
            RiskPerFailure = stored.RiskPerFailure,
            PowerPerRisk = stored.PowerPerRisk,
            HideTV = stored.HideTV,
            RuinedByBreak = false
        });

        // Alia leaves: the action goes on without her
        await Extended.LeaveAsync(action.Id, alia.Id);

        // She can't complete it any more
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.CompleteAsLeaderAsync(action.Id, alia.Id));
        StringAssert.Contains(ex.Message, "Alia is no longer taking part in Ward");

        // The GM still can
        var completed = await Extended.CompleteAsync(action.Id);
        Assert.AreEqual(ExtendedActionStatus.Completed, completed.Status);
    }
}
