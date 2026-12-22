using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Agents;
using GameMechanics.Effects;
using GameMechanics.Combat;
using GameMechanics.Messaging;
using GameMechanics.Items;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Powers;
using GameMechanics.Reference;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// NPC agents using powers (design/NPC_AGENT_MCP.md "7. Powers"; design/POWERS.md "Built (stage 12)"):
/// through the same services a player's Magic tab uses, as GM-approved proposals like <c>attack</c> —
/// no second casting path. Nothing happens until the GM approves; a refusal that stops a proposal
/// comes back at once, before anything is queued (a default).
/// </summary>
[TestClass]
public class NpcAgentPowerTests : TestBase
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

    private sealed record Scenario(Guid TableId, int Brigand, int Guard, int Acolyte, NpcAgentActions Actions,
        NpcProposalQueue Queue, NpcAgentView View, ITargetingInteractionManager Targeting, PowerCastingService Casting);

    private int _templateId;

    /// <summary>
    /// A table ("Keep", GM 42), the effect template "Warded", the skills Fire Mana, Ward (sorcery: 2 fire mana,
    /// fixed TV 8, its effect), Shadowbolt (an instant: 1 fire mana) and Great Rite (a ritual), and at the table
    /// Brigand (an NPC with all of them, 6 AP and 10 FAT), Guard (a player character of 42 with Fire Mana) and
    /// Acolyte (an NPC with Ward but no Fire Mana, so its Ward can't be paid).
    /// </summary>
    private async Task<Scenario> SetupAsync(bool inCombat = false)
    {
        InitServices();
        var template = await Services!.GetRequiredService<IEffectTemplateDal>().SaveTemplateAsync(new EffectTemplateDto
        {
            Name = "Warded", EffectType = EffectType.Buff, DurationType = DurationType.Rounds, DefaultDurationValue = 10,
            StateJson = new EffectState().Serialize()
        });
        _templateId = template.Id;

        var skills = Services!.GetRequiredService<ISkillDal>();
        await skills.SaveSkillAsync(new Skill
        {
            Id = "ward", Name = "Ward", Category = SkillCategory.Spell, PrimaryAttribute = "WIL", IsMagic = true,
            Untrained = 7, Trained = 4,
            Power = new PowerSettings
            {
                PoolCosts = [new PowerPoolCost { Pool = Fire, Amount = 2 }],
                Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 },
                Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Self, Range = 0 },
                Outcome = new PowerOutcome { EffectTemplateId = template.Id },
                Lasting = new PowerLasting { Kind = PowerLastingKind.Duration },
                Tags = [PowerTags.Magical]
            }
        });
        await skills.SaveSkillAsync(new Skill
        {
            Id = "shadowbolt", Name = "Shadowbolt", Category = SkillCategory.Spell, PrimaryAttribute = "WIL", IsMagic = true,
            Untrained = 7, Trained = 4,
            Power = new PowerSettings
            {
                Speed = PowerSpeed.Instant,
                PoolCosts = [new PowerPoolCost { Pool = Fire, Amount = 1 }],
                Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 },
                Outcome = new PowerOutcome { EffectTemplateId = template.Id },
                Lasting = new PowerLasting { Kind = PowerLastingKind.Duration }
            }
        });
        await skills.SaveSkillAsync(new Skill
        {
            Id = "great-rite", Name = "Great Rite", Category = SkillCategory.Spell, PrimaryAttribute = "WIL", IsMagic = true,
            Untrained = 7, Trained = 4,
            Power = new PowerSettings
            {
                Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 },
                Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Self, Range = 0 },
                Ritual = new PowerRitual(),
                Outcome = new PowerOutcome { EffectTemplateId = template.Id },
                Lasting = new PowerLasting { Kind = PowerLastingKind.Duration }
            }
        });

        await skills.SaveSkillAsync(new Skill
        {
            Id = "bolt", Name = "Bolt", Category = SkillCategory.Spell, PrimaryAttribute = "WIL", IsMagic = true,
            Untrained = 7, Trained = 4,
            Power = new PowerSettings
            {
                PoolCosts = [new PowerPoolCost { Pool = Fire, Amount = 1 }],
                Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 },
                Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Attack, Range = 3 },
                Outcome = new PowerOutcome { DamageType = "Fire", BaseDamage = 1 },
                Lasting = new PowerLasting { Kind = PowerLastingKind.Instant }
            }
        });
        await skills.SaveSkillAsync(new Skill
        {
            Id = "beacon", Name = "Beacon", Category = SkillCategory.Spell, PrimaryAttribute = "WIL", IsMagic = true,
            Untrained = 7, Trained = 4,
            Power = new PowerSettings
            {
                PoolCosts = [new PowerPoolCost { Pool = Fire, Amount = 1 }],
                Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 },
                Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Other, Range = 3 },
                Outcome = new PowerOutcome { EffectTemplateId = template.Id },
                Lasting = new PowerLasting { Kind = PowerLastingKind.Duration }
            }
        });
        await skills.SaveSkillAsync(new Skill
        {
            Id = "flexbolt", Name = "FlexBolt", Category = SkillCategory.Spell, PrimaryAttribute = "WIL", IsMagic = true,
            Untrained = 7, Trained = 4,
            Power = new PowerSettings
            {
                Speed = PowerSpeed.Instant,
                // {M}: the any-one-school mana (decision 51), paid from the school the caster names
                PoolCosts = [new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 1 }],
                Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 },
                Outcome = new PowerOutcome { EffectTemplateId = template.Id },
                Lasting = new PowerLasting { Kind = PowerLastingKind.Duration }
            }
        });

        var table = await Services!.GetRequiredService<ITableDal>().SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, CurrentRound = 1, IsInCombat = inCombat,
            StartTimeSeconds = Start
        });

        var brigand = await CharacterAsync("Brigand", table.Id, isNpc: true,
            [("Fire Mana", 5), ("Ward", 3), ("Shadowbolt", 3), ("Great Rite", 3), ("Bolt", 3), ("FlexBolt", 3)]);
        var guard = await CharacterAsync("Guard", table.Id, isNpc: false, [("Fire Mana", 5), ("Ward", 3), ("Beacon", 3)]);
        var acolyte = await CharacterAsync("Acolyte", table.Id, isNpc: true, [("Ward", 3)]);

        var actions = Services!.GetRequiredService<NpcAgentActions>();
        actions.PollInterval = TimeSpan.FromMilliseconds(10);

        // The setup ran as an administrator; the actions run as the table's NPC agent, as in production
        SignInAsAgent(table.Id);
        return new Scenario(table.Id, brigand.Id, guard.Id, acolyte.Id, actions,
            Services!.GetRequiredService<NpcProposalQueue>(), Services!.GetRequiredService<NpcAgentView>(),
            Services!.GetRequiredService<ITargetingInteractionManager>(), Services!.GetRequiredService<PowerCastingService>());
    }

    private async Task<CharacterEdit> CharacterAsync(string name, Guid tableId, bool isNpc,
        params (string Skill, int Level)[] skills)
    {
        var characters = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var character = characters.Create(42);
        character.Name = name;
        character.IsNpc = isNpc;
        foreach (var (skillName, level) in skills)
        {
            var skill = await character.Skills.AddSkillAsync(skillName,
                Services!.GetRequiredService<IDataPortal<Reference.SkillList>>(),
                Services!.GetRequiredService<IChildDataPortal<SkillEdit>>());
            skill.Level = level;
        }
        character = await character.SaveAsync();
        await Services!.GetRequiredService<ITableDal>().AddCharacterToTableAsync(new TableCharacter
        {
            TableId = tableId, CharacterId = character.Id, PlayerId = 42, CharacterName = name
        });
        character = await characters.FetchAsync(character.Id);
        character.ActionPoints.Available = 6;
        character.Fatigue.Value = 10;
        return await character.SaveAsync();
    }

    private Task<CharacterEdit> FetchAsync(int id) =>
        Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(id);

    private async Task<int> BrigandPoolAsync(Scenario s) =>
        (await FetchAsync(s.Brigand)).Pool(Fire)!.Current;

    private static async Task<TargetingInteraction> WaitForAttackAsync(Scenario s, int attackerId)
    {
        for (int i = 0; i < 200; i++)
        {
            if (s.Targeting.GetActiveInteractionForAttacker(attackerId) is { AttackerConfirmed: true } interaction)
                return interaction;
            await Task.Delay(10);
        }
        throw new AssertFailedException("The attack never started.");
    }

    private static async Task<NpcProposal> WaitForProposalAsync(Scenario s)
    {
        for (int i = 0; i < 200; i++)
        {
            if (s.Queue.GetPending(s.TableId).FirstOrDefault() is { } p)
                return p;
            await Task.Delay(10);
        }
        throw new AssertFailedException("No proposal reached the GM.");
    }

    private static async Task<NpcProposal> WaitForProposalAsync(Scenario s, ProposalKind kind)
    {
        for (int i = 0; i < 200; i++)
        {
            if (s.Queue.GetPending(s.TableId).FirstOrDefault(p => p.Kind == kind) is { } p)
                return p;
            await Task.Delay(10);
        }
        throw new AssertFailedException($"No {kind} proposal reached the GM.");
    }


    // ----- activate_power -----

    [TestMethod]
    public async Task ActivatePower_ProposesThenCastsThroughTheCastingService()
    {
        var s = await SetupAsync();
        var before = await BrigandPoolAsync(s);
        Assert.AreEqual(5, before, "Fire Mana 5 is a full pool");

        var cast = s.Actions.ActivatePowerAsync(s.TableId, s.Brigand, new NpcAgentActions.AgentPowerCast
        {
            Skill = "ward", CostType = ActionCostType.TwoAP
        });

        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Power, proposal.Kind);
        StringAssert.Contains(proposal.Summary, "Brigand casts Ward");
        Assert.AreEqual(before, await BrigandPoolAsync(s), "Nothing is paid before the GM approves");

        s.Queue.Approve(proposal.Id);
        var result = await cast;
        Assert.AreEqual("Done", result.Outcome, result.Message);
        StringAssert.Contains(result.Message, "Ward");
        Assert.AreEqual(before - 2, await BrigandPoolAsync(s), "The cast paid its fire mana");
        var brigand = await FetchAsync(s.Brigand);
        Assert.AreEqual(4, brigand.ActionPoints.Available, "The cast paid its action (2 AP)");
        Assert.AreEqual(10, brigand.Fatigue.Value, "2 AP pays no FAT");
    }

    [TestMethod]
    public async Task ActivatePower_PowerAttack_waitsForItsExchange()
    {
        var s = await SetupAsync(inCombat: true);
        var brigand = await FetchAsync(s.Brigand);
        _dice.Queue4dFPlusResults(8 - PowerCasting.Find(brigand, "bolt")!.Skill.AbilityScore); // the cast succeeds (SV 0)
        var before = await BrigandPoolAsync(s);

        var cast = s.Actions.ActivatePowerAsync(s.TableId, s.Brigand, new NpcAgentActions.AgentPowerCast
        {
            Skill = "bolt", TargetId = s.Guard
        }, waitForResult: true);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Power, proposal.Kind);
        StringAssert.Contains(proposal.Summary, "Brigand casts Bolt at Guard");
        s.Queue.Approve(proposal.Id);

        // The attack's exchange: the attacker is confirmed at the cast; Guard (its player) answers it
        var interaction = await WaitForAttackAsync(s, s.Brigand);
        SignIn(42);
        await s.Targeting.UpdateDefenderDataAsync(interaction.InteractionId,
            new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 30 }, isConfirmed: true);

        var result = await cast;
        Assert.AreEqual("Done", result.Outcome, result.Message);
        StringAssert.Contains(result.Message, "Bolt");
        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        Assert.AreEqual(before - 1, await BrigandPoolAsync(s), "The cast paid its fire mana");
    }

    [TestMethod]
    public async Task ActivatePower_UnknownPower_RefusedAtOnceNothingQueued()
    {
        var s = await SetupAsync();
        await Assert.ThrowsExactlyAsync<AgentActionException>(() => s.Actions.ActivatePowerAsync(s.TableId, s.Brigand,
            new NpcAgentActions.AgentPowerCast { Skill = "no-such-power" }));
        Assert.IsNull(s.Queue.GetPending(s.TableId).FirstOrDefault(), "The refusal comes back before anything is queued");
    }

    [TestMethod]
    public async Task ActivatePower_NoPoolToPayWith_RefusedBeforeTheGmSeesIt()
    {
        var s = await SetupAsync();
        // Acolyte knows Ward but has no Fire Mana: its 2 fire mana can't be paid
        await Assert.ThrowsExactlyAsync<AgentActionException>(() => s.Actions.ActivatePowerAsync(s.TableId, s.Acolyte,
            new NpcAgentActions.AgentPowerCast { Skill = "ward" }));
        Assert.IsNull(s.Queue.GetPending(s.TableId).FirstOrDefault(), "The refusal comes back before anything is queued");
    }

    [TestMethod]
    public async Task ActivatePower_GmRejects_TheCastIsNotMade()
    {
        var s = await SetupAsync();
        var before = await BrigandPoolAsync(s);
        var cast = s.Actions.ActivatePowerAsync(s.TableId, s.Brigand, new NpcAgentActions.AgentPowerCast { Skill = "ward" });
        var proposal = await WaitForProposalAsync(s);
        s.Queue.Reject(proposal.Id);
        var result = await cast;
        Assert.AreEqual("Rejected", result.Outcome, result.Message);
        Assert.AreEqual(before, await BrigandPoolAsync(s), "A rejected cast pays nothing");
    }

    [TestMethod]
    public async Task ActivatePower_Ritual_beginsItAsAnExtendedAction()
    {
        var s = await SetupAsync();
        var begin = s.Actions.ActivatePowerAsync(s.TableId, s.Brigand, new NpcAgentActions.AgentPowerCast { Skill = "Great Rite" });
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Power, proposal.Kind);
        StringAssert.Contains(proposal.Summary, "begins the ritual Great Rite");
        s.Queue.Approve(proposal.Id);
        var result = await begin;
        Assert.AreEqual("Done", result.Outcome, result.Message);
        StringAssert.Contains(result.Message, "extended action");
        var action = (await Services!.GetRequiredService<ExtendedActionService>().GetForTableAsync(s.TableId)).Single();
        Assert.AreEqual(ExtendedActionKind.Ritual, action.Kind);
        StringAssert.Contains(action.Name, "Great Rite");
        Assert.IsTrue(action.Participants.Any(p => p.CharacterId == s.Brigand), "The caster joins at once");
    }

    // ----- recover_pool -----

    [TestMethod]
    public async Task RecoverPool_OutOfCombat_proposesThenStartsGathering()
    {
        var s = await SetupAsync();
        var brigand = await FetchAsync(s.Brigand);
        brigand.SetPool(Fire, 3); // a full pool is refused: gathering brings mana back
        brigand = await brigand.SaveAsync();
        _dice.Queue4dFPlusResults(GameRules.ManaGatheringTV
            - ManaGathering.AbilityScore(brigand, brigand.Pool(Fire)!)!.Value);

        var gather = s.Actions.RecoverPoolAsync(s.TableId, s.Brigand, "fire");
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Gather, proposal.Kind);
        StringAssert.Contains(proposal.Summary, "gathers Fire Mana");
        s.Queue.Approve(proposal.Id);
        var result = await gather;
        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.IsTrue(ManaGathering.IsGathering(await FetchAsync(s.Brigand)), "The concentration is on");
    }

    [TestMethod]
    public async Task RecoverPool_InCombat_refusedAtOnce()
    {
        var s = await SetupAsync(inCombat: true);
        await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.RecoverPoolAsync(s.TableId, s.Brigand, "mana:fire"));
        Assert.IsNull(s.Queue.GetPending(s.TableId).FirstOrDefault(), "The refusal comes back before anything is queued");
    }

    // ----- join_extended_action and take_step -----

    [TestMethod]
    public async Task JoinAndTakeStep_WorkTheRitualAsProposals()
    {
        var s = await SetupAsync();
        // The GM begins the ritual (as the GM page does: the caster joins at once), then the agent has
        // another NPC join it and the caster take a step in it
        SignIn(42);
        var begun = await Services!.GetRequiredService<ExtendedActionService>().BeginRitualAsync(s.Brigand, "great-rite", null);
        SignInAsAgent(s.TableId);

        var join = s.Actions.JoinExtendedActionAsync(s.TableId, s.Acolyte, begun.Id);

        var joinProposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.ExtendedStep, joinProposal.Kind);
        StringAssert.Contains(joinProposal.Summary, "joins");
        s.Queue.Approve(joinProposal.Id);
        var joined = await join;
        Assert.AreEqual("Done", joined.Outcome, joined.Message);
        Assert.IsTrue((await Services!.GetRequiredService<IExtendedActionDal>().GetAsync(begun.Id))
            .Participants.Any(p => p.CharacterId == s.Acolyte), "The joiner takes part");

        var before = await BrigandPoolAsync(s);
        var step = s.Actions.TakeExtendedStepAsync(s.TableId, s.Brigand, begun.Id, "Great Rite",
            ActionCostType.OneAPOneFat, 0, false, 1, "fire", null);
        var stepProposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.ExtendedStep, stepProposal.Kind);
        StringAssert.Contains(stepProposal.Summary, "takes a step in");
        StringAssert.Contains(stepProposal.Summary, "pouring 1 into it");
        s.Queue.Approve(stepProposal.Id);
        var stepped = await step;
        Assert.AreEqual("Done", stepped.Outcome, stepped.Message);

        var action = await Services!.GetRequiredService<IExtendedActionDal>().GetAsync(begun.Id);
        Assert.AreEqual(1, action.Steps.Count);
        Assert.AreEqual(1, action.PowerHeld, "The step poured its power in");
        Assert.AreEqual(before - 1, await BrigandPoolAsync(s), "The poured power came from fire mana");
    }

    // ----- leave_extended_action and complete_extended_action -----

    [TestMethod]
    public async Task LeaveExtendedAction_TheNpcLeavesAndItsConcentrationComesOff()
    {
        var s = await SetupAsync();
        // A crafting project the GM sets up (not a ritual: a break doesn't ruin it), the Acolyte joining it
        SignIn(42);
        var begun = await Services!.GetRequiredService<ExtendedActionService>().CreateAsync(s.TableId,
            new ExtendedActionSettings { Name = "the workshop", Kind = ExtendedActionKind.Craft, StepSeconds = 60 });
        var join = s.Actions.JoinExtendedActionAsync(s.TableId, s.Acolyte, begun.Id);
        s.Queue.Approve((await WaitForProposalAsync(s)).Id);
        Assert.AreEqual("Done", (await join).Outcome);

        var leave = s.Actions.LeaveExtendedActionAsync(s.TableId, s.Acolyte, begun.Id);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.LeaveExtended, proposal.Kind, "Review finding 9: leave has its own kind");
        StringAssert.Contains(proposal.Summary, "Acolyte leaves the workshop");
        Assert.IsFalse(proposal.Summary.Contains("ruins"), proposal.Summary);
        s.Queue.Approve(proposal.Id);

        Assert.AreEqual("Done", (await leave).Outcome);
        var action = await Services!.GetRequiredService<IExtendedActionDal>().GetAsync(begun.Id);
        Assert.IsFalse(action.Participants.Any(p => p.CharacterId == s.Acolyte), "It is out of the action");
        Assert.AreEqual(ExtendedActionStatus.Running, action.Status, "A craft's isn't ruined by a leaving");
    }

    [TestMethod]
    public async Task LeaveExtendedAction_LeavingARitualWarnsThatItRuinsIt()
    {
        var s = await SetupAsync();
        SignIn(42);
        var begun = await Services!.GetRequiredService<ExtendedActionService>().BeginRitualAsync(s.Brigand, "great-rite", null);
        SignInAsAgent(s.TableId);
        var join = s.Actions.JoinExtendedActionAsync(s.TableId, s.Acolyte, begun.Id);
        s.Queue.Approve((await WaitForProposalAsync(s)).Id);
        await join;

        var leave = s.Actions.LeaveExtendedActionAsync(s.TableId, s.Acolyte, begun.Id);
        var proposal = await WaitForProposalAsync(s);
        StringAssert.Contains(proposal.Summary, "leaving ruins it");
        s.Queue.Approve(proposal.Id);

        Assert.AreEqual("Done", (await leave).Outcome);
        var action = await Services!.GetRequiredService<IExtendedActionDal>().GetAsync(begun.Id);
        Assert.AreEqual(ExtendedActionStatus.Ruined, action.Status, "A ritual's is ruined by a break");
    }

    [TestMethod]
    public async Task LeaveExtendedAction_NotInIt_RefusedBeforeTheGmSeesIt()
    {
        var s = await SetupAsync();
        SignIn(42);
        var begun = await Services!.GetRequiredService<ExtendedActionService>().CreateAsync(s.TableId,
            new ExtendedActionSettings { Name = "the workshop", Kind = ExtendedActionKind.Craft, StepSeconds = 60 });
        SignInAsAgent(s.TableId);

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.LeaveExtendedActionAsync(s.TableId, s.Acolyte, begun.Id));

        StringAssert.Contains(ex.Message, "Acolyte isn't working on the workshop");
        Assert.IsNull(s.Queue.GetPending(s.TableId).FirstOrDefault(), "Nothing waits for the GM");
    }

    [TestMethod]
    public async Task CompleteExtendedAction_TheLeaderCompletesItsRitual()
    {
        var s = await SetupAsync();
        // The Brigand begins the ritual (it is its leader) and its own agent completes it
        SignIn(42);
        var begun = await Services!.GetRequiredService<ExtendedActionService>().BeginRitualAsync(s.Brigand, "great-rite", null);
        SignInAsAgent(s.TableId);
        Assert.AreEqual(s.Brigand, (await Services!.GetRequiredService<IExtendedActionDal>().GetAsync(begun.Id)).LeaderId);

        var complete = s.Actions.CompleteExtendedActionAsync(s.TableId, s.Brigand, begun.Id);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.CompleteExtended, proposal.Kind, "Review finding 9: complete has its own kind");
        StringAssert.Contains(proposal.Summary, "Brigand completes Great Rite as its leader");
        s.Queue.Approve(proposal.Id);

        Assert.AreEqual("Done", (await complete).Outcome);
        Assert.AreEqual(ExtendedActionStatus.Completed,
            (await Services!.GetRequiredService<IExtendedActionDal>().GetAsync(begun.Id)).Status);
    }

    [TestMethod]
    public async Task CompleteExtendedAction_NotTheLeader_RefusedBeforeTheGmSeesIt()
    {
        var s = await SetupAsync();
        SignIn(42);
        var begun = await Services!.GetRequiredService<ExtendedActionService>().BeginRitualAsync(s.Brigand, "great-rite", null);
        SignInAsAgent(s.TableId);

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.CompleteExtendedActionAsync(s.TableId, s.Acolyte, begun.Id));

        StringAssert.Contains(ex.Message, "isn't its leader");
        Assert.IsNull(s.Queue.GetPending(s.TableId).FirstOrDefault(), "Nothing waits for the GM");
        Assert.AreEqual(ExtendedActionStatus.Running,
            (await Services!.GetRequiredService<IExtendedActionDal>().GetAsync(begun.Id)).Status);
    }

    [TestMethod]
    public async Task CompleteExtendedAction_LeaderNoLongerTakingPart_RefusedBeforeTheGmSeesIt()
    {
        var s = await SetupAsync();
        // Review finding 7: the leader's concentration dropped them from the action (as CompleteCoreAsync
        // refuses it): the agent says so at once, before the GM sees the proposal
        SignIn(42);
        var begun = await Services!.GetRequiredService<ExtendedActionService>().BeginRitualAsync(s.Brigand, "great-rite", null);
        var dal = Services!.GetRequiredService<IExtendedActionDal>();
        var action = await dal.GetAsync(begun.Id);
        action.Participants.RemoveAll(p => p.CharacterId == s.Brigand);
        await dal.UpdateAsync(action);
        SignInAsAgent(s.TableId);

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.CompleteExtendedActionAsync(s.TableId, s.Brigand, begun.Id));

        StringAssert.Contains(ex.Message, "Brigand is no longer taking part in");
        Assert.IsNull(s.Queue.GetPending(s.TableId).FirstOrDefault(), "Nothing waits for the GM");
        Assert.AreEqual(ExtendedActionStatus.Running, (await dal.GetAsync(begun.Id)).Status);
    }

    [TestMethod]
    public async Task LeaveExtendedAction_APendingStepDoesntBlockIt()
    {
        var s = await SetupAsync();
        // Review finding 9: leave and complete shared ExtendedStep with take_step and join, and the queue
        // holds one pending proposal per NPC per kind - a step waiting for the GM blocked a leave. They
        // have their own kinds now, so the leave goes up beside the step
        SignIn(42);
        var begun = await Services!.GetRequiredService<ExtendedActionService>().BeginRitualAsync(s.Brigand, "great-rite", null);
        SignInAsAgent(s.TableId);

        var step = s.Actions.TakeExtendedStepAsync(s.TableId, s.Brigand, begun.Id, "Great Rite",
            ActionCostType.OneAPOneFat, 0, false, 0, null, null);
        var stepProposal = await WaitForProposalAsync(s, ProposalKind.ExtendedStep);

        var leave = s.Actions.LeaveExtendedActionAsync(s.TableId, s.Brigand, begun.Id);
        var leaveProposal = await WaitForProposalAsync(s, ProposalKind.LeaveExtended);
        StringAssert.Contains(leaveProposal.Summary, "leaving ruins it");
        s.Queue.Approve(leaveProposal.Id);

        Assert.AreEqual("Done", (await leave).Outcome);
        Assert.AreEqual(ExtendedActionStatus.Ruined,
            (await Services!.GetRequiredService<IExtendedActionDal>().GetAsync(begun.Id)).Status,
            "The Brigand led the ritual: a break ruins it");
    }

    // ----- a reaction: defend with an instant, and counter_power -----

    [TestMethod]
    public async Task Defend_WithAnInstant_paysTheCastAtLockIn()
    {
        var s = await SetupAsync(inCombat: true);

        // Guard attacks Brigand (as the attacker's player); the agent answers with an instant as the defense
        SignIn(42);
        var guard = await FetchAsync(s.Guard);
        var attackOptions = await AttackOptions.ForCharacterAsync(guard, Services!.GetRequiredService<ICharacterItemDal>(),
            Services!.GetRequiredService<IItemTemplateDal>(), Services!.GetRequiredService<ISkillDal>());
        var attackData = attackOptions.BuildMelee(null, new AttackChoices { UsePhysicality = false });
        var (interaction, _) = await s.Targeting.StartInteractionAsync(s.TableId, s.Guard, "Guard", s.Brigand, "Brigand",
            attackData);
        // The attacker locks the attack in: an instant cast as the defense is cast once the attack is locked in,
        // so the exchange resolves on it at once
        await s.Targeting.UpdateAttackerDataAsync(interaction.InteractionId, attackData, isConfirmed: true);
        SignInAsAgent(s.TableId);

        var attack = (await s.View.GetPendingAttacksAsync(s.TableId)).Single();
        Assert.IsNotNull(attack.Reactions);
        Assert.IsTrue(attack.Reactions!.Any(r => r.SkillId == "shadowbolt"),
            "get_pending_attacks lists the instants the NPC can cast as the defense");

        var before = await BrigandPoolAsync(s);
        var defend = s.Actions.DefendAsync(s.TableId, interaction.InteractionId,
            new DefenseChoices { DefenseType = DefenseType.Power }, "shadowbolt");
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Defend, proposal.Kind);
        StringAssert.Contains(proposal.Summary, "by casting Shadowbolt");
        s.Queue.Approve(proposal.Id);
        var result = await defend;

        // Both sides locked in: the exchange resolved on the instant, and its cast was paid at the lock-in
        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.AreEqual(before - 1, await BrigandPoolAsync(s), "The instant was paid as its cast at lock-in");
    }

    [TestMethod]
    public async Task CounterPower_CountersAnOfferWithAnInstant()
    {
        var s = await SetupAsync();

        // Guard (the GM, player 42) casts Beacon on Brigand: the offer waits for Brigand's answer
        SignIn(42);
        var guard = await FetchAsync(s.Guard);
        _dice.Queue4dFPlusResults(8 - PowerCasting.Find(guard, "beacon")!.Skill.AbilityScore);
        var cast = await s.Casting.CastAsync(s.Guard, new CastRequest
        {
            SkillId = "beacon", TargetId = s.Brigand, Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsTrue(cast.Succeeded ?? false, cast.Message);
        Assert.IsNotNull(cast.OfferId, "The cast on someone else waits for its target's answer");

        SignInAsAgent(s.TableId);
        var detail = await s.View.GetNpcAsync(s.TableId, s.Brigand);
        var counterable = detail.Counters!.Single();
        Assert.AreEqual("Offer", counterable.Kind);
        Assert.AreEqual(cast.OfferId.Value, counterable.Id);
        Assert.AreEqual("Guard", counterable.CasterName);
        Assert.AreEqual("Beacon", counterable.PowerName);

        var before = await BrigandPoolAsync(s);
        var counter = s.Actions.CounterPowerAsync(s.TableId, s.Brigand, CounterableKind.Offer, cast.OfferId.Value,
            "shadowbolt", ActionCostType.OneAPOneFat, 0, GenericPayment.TwoAP, null, null, false, false, false);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Counter, proposal.Kind);
        StringAssert.Contains(proposal.Summary, "counters Guard's Beacon on Brigand with Shadowbolt");
        s.Queue.Approve(proposal.Id);
        var result = await counter;
        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.AreEqual(before - 1, await BrigandPoolAsync(s), "The counter paid its fire mana");
    }

    // ----- what the agent sees -----

    [TestMethod]
    public async Task GetNpc_listsTheNpcsPowers()
    {
        var s = await SetupAsync();
        var detail = await s.View.GetNpcAsync(s.TableId, s.Brigand);
        Assert.IsNotNull(detail.Powers);
        var ward = detail.Powers!.Single(p => p.Id == "ward");
        Assert.AreEqual("Ward", ward.Name);
        Assert.AreEqual("2 Fire Mana", ward.Cost);
        Assert.AreEqual("TV 8", ward.Check);
        Assert.AreEqual("Sorcery", ward.Speed);
        Assert.IsFalse(ward.Ritual);
        Assert.IsNull(ward.NotCastable, "A full pool pays it");
        var bolt = detail.Powers!.Single(p => p.Id == "shadowbolt");
        Assert.AreEqual("Instant (a reaction: a defense, a counter)", bolt.Speed);
        var rite = detail.Powers!.Single(p => p.Id == "great-rite");
        Assert.IsTrue(rite.Ritual, "A ritual is begun as an extended action, not cast");
        Assert.IsNull(rite.NotCastable);

        // Acolyte knows Ward but has no Fire Mana: its power says why it can't be cast now
        var acolyte = await s.View.GetNpcAsync(s.TableId, s.Acolyte);
        Assert.IsFalse(string.IsNullOrEmpty(acolyte.Powers!.Single(p => p.Id == "ward").NotCastable));
    }

    [TestMethod]
    public async Task GetTableState_listsTheRunningExtendedActions()
    {
        var s = await SetupAsync();
        SignIn(42);
        var begun = await Services!.GetRequiredService<ExtendedActionService>().BeginRitualAsync(s.Brigand, "great-rite", null);
        SignInAsAgent(s.TableId);

        var state = await s.View.GetTableStateAsync(s.TableId);
        var action = state.ExtendedActions!.Single();
        Assert.AreEqual(begun.Id, action.Id);
        StringAssert.Contains(action.Name, "Great Rite");
        Assert.IsTrue(action.Participants.Any(p => p.CharacterId == s.Brigand));
    }

    [TestMethod]
    public void AgentItemPoolEvery_saysTheRateExactly()
    {
        Assert.AreEqual("1 every 10 min", AgentItemPool.Every(1, 600));
        Assert.AreEqual("1 every 1 min 30 s", AgentItemPool.Every(1, 90));
        Assert.AreEqual("2 every 1 h 30 s", AgentItemPool.Every(2, 3630));
        Assert.AreEqual("3 every 45 s", AgentItemPool.Every(3, 45));
    }

    [TestMethod]
    public async Task GetInventory_listsTheItemsPoolsAndPowerCost()
    {
        var s = await SetupAsync();
        var template = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Charge blade", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand, IsActive = true,
            Pools = [new ItemPoolDefinition { Kind = ItemPoolKinds.Charges, Max = 5 }],
            Effects =
            [
                new ItemEffectDefinition
                {
                    Name = "Keen edge", EffectType = EffectType.Buff, IsActive = true,
                    Power = new PowerSettings
                    {
                        PoolCosts = [new PowerPoolCost { Pool = Fire, Amount = 1 }],
                        Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 6 },
                        Outcome = new PowerOutcome { EffectTemplateId = _templateId },
                        Lasting = new PowerLasting { Kind = PowerLastingKind.Duration }
                    }
                }
            ]
        });
        await Services!.GetRequiredService<ICharacterItemDal>().AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = s.Brigand, StackSize = 1
        });

        var inventory = await s.Actions.GetInventoryAsync(s.TableId, s.Brigand);
        var item = inventory.Single(i => i.Name == "Charge blade");
        var pool = item.Pools!.Single();
        Assert.AreEqual("item:charges", pool.Kind);
        Assert.AreEqual(5L, pool.Current);
        Assert.AreEqual(5, pool.Max);
        StringAssert.Contains(item.PowerCost!, "Keen edge");
        StringAssert.Contains(item.PowerCost!, "Fire Mana");
    }

    [TestMethod]
    public async Task GetNpc_ItemPoolRecharge_saysHowItRechargesAndFromWhichSource()
    {
        var s = await SetupAsync();
        await Services!.GetRequiredService<IPowerSourceDal>().SaveSourceAsync(new PowerSource
        {
            Id = "city-grid", Name = "City grid", Tag = "powered"
        });
        var template = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Storm gauntlets", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand, IsActive = true,
            Pools =
            [
                new ItemPoolDefinition
                {
                    Kind = ItemPoolKinds.Battery, Max = 5, Recharge = ItemPoolRecharge.OverTime,
                    RechargeAmount = 1, RechargeSeconds = 600, RechargeSource = "city-grid"
                },
                new ItemPoolDefinition { Kind = ItemPoolKinds.Charges, Max = 3 }
            ]
        });
        await Services!.GetRequiredService<ICharacterItemDal>().AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = s.Brigand, StackSize = 1
        });
        SignInAsAgent(s.TableId);

        var detail = await s.View.GetNpcAsync(s.TableId, s.Brigand);
        var battery = detail.ItemPools!.Single(p => p.Kind == "item:battery");
        Assert.IsNotNull(battery.Recharge);
        StringAssert.Contains(battery.Recharge!, "every");
        StringAssert.Contains(battery.Recharge!, "City grid", "The source is said by its name");
        Assert.AreEqual("city-grid", battery.RechargeSource);
        var charges = detail.ItemPools!.Single(p => p.Kind == "item:charges");
        Assert.IsNull(charges.Recharge, "A pool that never recharges says nothing about it");
        Assert.IsNull(charges.RechargeSource);
    }

    [TestMethod]
    public async Task GetNpc_ItemPowerSourceCost_putsTheSourceInSourcesWithWhatDrawsOnIt()
    {
        var s = await SetupAsync();
        await Services!.GetRequiredService<IPowerSourceDal>().SaveSourceAsync(new PowerSource
        {
            Id = "ley-line", Name = "Ley line", Tag = "magical"
        });
        var template = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Ley focus", ItemType = ItemType.Jewelry, EquipmentSlot = EquipmentSlot.FingerLeft1, IsActive = true,
            Effects =
            [
                new ItemEffectDefinition
                {
                    Name = "Channel", EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.WhileEquipped,
                    IsToggleable = true, IsActive = true,
                    Power = new PowerSettings
                    {
                        PoolCosts = [new PowerPoolCost { Pool = PowerPools.Source("ley-line"), Amount = 1 }]
                    }
                }
            ]
        });
        await Services!.GetRequiredService<ICharacterItemDal>().AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = s.Brigand, StackSize = 1
        });
        // The table limits the source and sets how it recharges, as the GM does
        await Services!.GetRequiredService<ITableDal>().SetPowerSourceStateAsync(s.TableId, "ley-line",
            new PowerSourceState { Max = 10, Current = 8, AsOfSeconds = Start, RechargeAmount = 2, RechargeSeconds = 3600 });
        SignInAsAgent(s.TableId);

        var detail = await s.View.GetNpcAsync(s.TableId, s.Brigand);
        var source = detail.Sources!.Single(src => src.Id == "ley-line");
        Assert.AreEqual("Ley line", source.Name);
        Assert.IsTrue(source.DrawnBy!.Contains("item power: Ley focus - Channel"),
            "An item power's cost draws on the source, so the agent sees what draws on it");
        Assert.AreEqual("2 every 1 h", source.Recharge, "The table's state recharge in words");
    }

    [TestMethod]
    public async Task GetInventory_ToggleNotNow_saysWhyItCouldNotBeSwitchedOn()
    {
        var s = await SetupAsync();
        var template = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Cyber arm", ItemType = ItemType.Clothing, EquipmentSlot = EquipmentSlot.ArmRight, IsActive = true,
            Pools = [new ItemPoolDefinition { Kind = ItemPoolKinds.Battery, Max = 5 }],
            Effects =
            [
                new ItemEffectDefinition
                {
                    Name = "Wired reflexes", EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.WhileEquipped,
                    IsToggleable = true, IsActive = true,
                    Power = new PowerSettings
                    {
                        PoolCosts = [new PowerPoolCost { Pool = PowerPools.Item(ItemPoolKinds.Battery), Amount = 1 }]
                    }
                }
            ]
        });
        var leg = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Cyber leg", ItemType = ItemType.Clothing, EquipmentSlot = EquipmentSlot.Legs, IsActive = true,
            Pools = [new ItemPoolDefinition { Kind = ItemPoolKinds.Battery, Max = 5 }],
            Effects =
            [
                new ItemEffectDefinition
                {
                    Name = "Wired reflexes", EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.WhileEquipped,
                    IsToggleable = true, IsActive = true,
                    Power = new PowerSettings
                    {
                        PoolCosts = [new PowerPoolCost { Pool = PowerPools.Item(ItemPoolKinds.Battery), Amount = 1 }]
                    }
                }
            ]
        });
        var items = Services!.GetRequiredService<ICharacterItemDal>();
        var empty = await items.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = s.Brigand, StackSize = 1,
            Pools = new() { [ItemPoolKinds.Battery] = ItemPools.Level(0, 0) }
        });
        var full = await items.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = leg.Id, OwnerCharacterId = s.Brigand, StackSize = 1
        });
        // Both worn: the empty arm's toggle can't be paid, the full leg's can
        var management = Services!.GetRequiredService<ItemManagementService>();
        var brigand = await FetchAsync(s.Brigand);
        Assert.IsTrue((await management.EquipItemAsync(brigand, empty.Id)).Success);
        Assert.IsTrue((await management.EquipItemAsync(brigand, full.Id)).Success);
        SignInAsAgent(s.TableId);

        var inventory = await s.Actions.GetInventoryAsync(s.TableId, s.Brigand);
        var arm = inventory.Single(i => i.Name == "Cyber arm");
        var armToggle = arm.Toggles.Single();
        Assert.IsFalse(armToggle.IsOn);
        Assert.IsNotNull(armToggle.NotNow, "The empty battery can't pay the toggle");
        var legItem = inventory.Single(i => i.Name == "Cyber leg");
        Assert.IsNull(legItem.Toggles.Single().NotNow, "A full battery pays the toggle");
    }

    [TestMethod]
    public async Task GetInventory_UseNotNow_saysWhyTheItemCouldNotBeUsed()
    {
        var s = await SetupAsync();
        var template = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Overcharge staff", ItemType = ItemType.Weapon, EquipmentSlot = EquipmentSlot.MainHand, IsActive = true,
            Pools = [new ItemPoolDefinition { Kind = ItemPoolKinds.Charges, Max = 5 }],
            Effects =
            [
                new ItemEffectDefinition
                {
                    Name = "Overcharge", EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.OnUse,
                    IsActive = true,
                    Power = new PowerSettings
                    {
                        PoolCosts = [new PowerPoolCost { Pool = PowerPools.Item(ItemPoolKinds.Charges), Amount = 1 }]
                    }
                }
            ]
        });
        var items = Services!.GetRequiredService<ICharacterItemDal>();
        var empty = await items.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = s.Brigand, StackSize = 1,
            Pools = new() { [ItemPoolKinds.Charges] = ItemPools.Level(0, 0) }
        });
        var full = await items.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = s.Brigand, StackSize = 1
        });
        SignInAsAgent(s.TableId);

        var inventory = await s.Actions.GetInventoryAsync(s.TableId, s.Brigand);
        var emptyItem = inventory.Single(i => i.Id == empty.Id);
        Assert.IsTrue(emptyItem.Usable);
        Assert.IsNotNull(emptyItem.UseNotNow, "The empty charges can't pay the use");
        var fullItem = inventory.Single(i => i.Id == full.Id);
        Assert.IsNull(fullItem.UseNotNow, "Full charges pay the use");
    }

    // ----- task B: the review findings on the agent's powers (1-5 and 10) -----

    [TestMethod]
    public async Task Defend_WithAnInstant_Boosted_TheBoostsGoOnTheCast()
    {
        var s = await SetupAsync(inCombat: true);

        // Guard attacks Brigand (as the attacker's player); the agent answers with a boosted instant as the defense
        SignIn(42);
        var guard = await FetchAsync(s.Guard);
        var attackOptions = await AttackOptions.ForCharacterAsync(guard, Services!.GetRequiredService<ICharacterItemDal>(),
            Services!.GetRequiredService<IItemTemplateDal>(), Services!.GetRequiredService<ISkillDal>());
        var attackData = attackOptions.BuildMelee(null, new AttackChoices { UsePhysicality = false });
        var (interaction, _) = await s.Targeting.StartInteractionAsync(s.TableId, s.Guard, "Guard", s.Brigand, "Brigand",
            attackData);
        // The attacker locks the attack in: an instant cast as the defense is cast once the attack is locked in
        await s.Targeting.UpdateAttackerDataAsync(interaction.InteractionId, attackData, isConfirmed: true);
        SignInAsAgent(s.TableId);

        // Review finding 1: a boosted power defense was always refused - the rebuilt DefenseChoices kept the
        // boosts (DefenseOptions.Validate refuses a Power defense with boosts of its own); as TargetingDefenderPanel
        // builds it, the boosts are the cast's, not the defense's
        var before = await BrigandPoolAsync(s);
        var defend = s.Actions.DefendAsync(s.TableId, interaction.InteractionId,
            new DefenseChoices
            {
                DefenseType = DefenseType.Power, CostType = ActionCostType.OneAPOneFat, APBoost = 1, FATBoost = 1
            },
            "shadowbolt");
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Defend, proposal.Kind);
        // The boosts show on the cast's cost: 1 AP + 1 FAT for the action, +1 AP and +1 FAT for the boosts
        StringAssert.Contains(proposal.Summary, "by casting Shadowbolt (2 AP + 2 FAT, as its cast)");
        s.Queue.Approve(proposal.Id);
        var result = await defend;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var after = await FetchAsync(s.Brigand);
        Assert.AreEqual(before - 1, await BrigandPoolAsync(s), "The instant was paid as its cast at lock-in");
        Assert.AreEqual(4, after.ActionPoints.Available, "The cast paid 1 AP + 1 AP of boost");
        Assert.IsLessThanOrEqualTo(8, after.Fatigue.Value, "The cast paid 1 FAT + 1 FAT of boost");
    }

    [TestMethod]
    public async Task Defend_WithAnInstant_AnySchoolMana_PaysFromTheNamedSchool()
    {
        var s = await SetupAsync(inCombat: true);

        // Guard attacks Brigand (as the attacker's player); the agent answers with an instant whose {M} it names a school for
        SignIn(42);
        var guard = await FetchAsync(s.Guard);
        var attackOptions = await AttackOptions.ForCharacterAsync(guard, Services!.GetRequiredService<ICharacterItemDal>(),
            Services!.GetRequiredService<IItemTemplateDal>(), Services!.GetRequiredService<ISkillDal>());
        var attackData = attackOptions.BuildMelee(null, new AttackChoices { UsePhysicality = false });
        var (interaction, _) = await s.Targeting.StartInteractionAsync(s.TableId, s.Guard, "Guard", s.Brigand, "Brigand",
            attackData);
        await s.Targeting.UpdateAttackerDataAsync(interaction.InteractionId, attackData, isConfirmed: true);
        SignInAsAgent(s.TableId);

        // Review finding 4: defend's anySchool, resolved with ResolveSchool into the cast's AnySchool, as
        // counter_power does - FlexBolt's {M} is paid from the school it names
        var before = await BrigandPoolAsync(s);
        var defend = s.Actions.DefendAsync(s.TableId, interaction.InteractionId,
            new DefenseChoices { DefenseType = DefenseType.Power }, "flexbolt", "fire");
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Defend, proposal.Kind);
        s.Queue.Approve(proposal.Id);
        var result = await defend;
        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.AreEqual(before - 1, await BrigandPoolAsync(s), "The instant's {M} was paid from the school it named");
    }

    [TestMethod]
    public async Task TakeStep_PouredPowerFromASource_PaysFromTheSource_NotMangled()
    {
        var s = await SetupAsync();
        // Review finding 2: a pool kind was mangled into a mana kind ("source:solara" became
        // "mana:source:solara"), so the step poured from a pool that doesn't exist and the power never came in
        await Services!.GetRequiredService<IPowerSourceDal>().SaveSourceAsync(new PowerSource
        {
            Id = "solara", Name = "Solara", Tag = PowerTags.Magical
        });
        SignIn(42);
        var begun = await Services!.GetRequiredService<ExtendedActionService>().BeginRitualAsync(s.Brigand, "great-rite", null);
        SignInAsAgent(s.TableId);

        var before = await BrigandPoolAsync(s);
        var step = s.Actions.TakeExtendedStepAsync(s.TableId, s.Brigand, begun.Id, "Great Rite",
            ActionCostType.OneAPOneFat, 0, false, 1, "source:solara", null);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.ExtendedStep, proposal.Kind);
        s.Queue.Approve(proposal.Id);
        var result = await step;
        Assert.AreEqual("Done", result.Outcome, result.Message);

        var action = await Services!.GetRequiredService<IExtendedActionDal>().GetAsync(begun.Id);
        Assert.AreEqual(1, action.PowerHeld, "The power poured in came from the source");
        Assert.AreEqual(before, await BrigandPoolAsync(s), "The source paid it, not fire mana");
    }

    [TestMethod]
    public async Task TakeStep_PouredPowerInFat_PaysFromFat_NotMangled()
    {
        var s = await SetupAsync();
        SignIn(42);
        var begun = await Services!.GetRequiredService<ExtendedActionService>().BeginRitualAsync(s.Brigand, "great-rite", null);
        SignInAsAgent(s.TableId);

        // Review finding 2: "fat" is the kind the Play page's pool selects use for FAT; the cast request's FAT
        // pool is null. Both stay FAT, not a mana pool kind
        var step = s.Actions.TakeExtendedStepAsync(s.TableId, s.Brigand, begun.Id, "Great Rite",
            ActionCostType.OneAPOneFat, 0, false, 1, "fat", null);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.ExtendedStep, proposal.Kind);
        s.Queue.Approve(proposal.Id);
        var result = await step;
        Assert.AreEqual("Done", result.Outcome, result.Message);

        var action = await Services!.GetRequiredService<IExtendedActionDal>().GetAsync(begun.Id);
        Assert.AreEqual(1, action.PowerHeld, "The FAT choice paid it from FAT");
    }

    [TestMethod]
    public async Task TakeStep_PouredPowerWithoutAPool_PaysFromFat()
    {
        var s = await SetupAsync();
        SignIn(42);
        var begun = await Services!.GetRequiredService<ExtendedActionService>().BeginRitualAsync(s.Brigand, "great-rite", null);
        SignInAsAgent(s.TableId);

        // Review finding 2: an empty pool is the agent leaving it out - null, FAT
        var step = s.Actions.TakeExtendedStepAsync(s.TableId, s.Brigand, begun.Id, "Great Rite",
            ActionCostType.OneAPOneFat, 0, false, 1, "", null);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.ExtendedStep, proposal.Kind);
        s.Queue.Approve(proposal.Id);
        var result = await step;
        Assert.AreEqual("Done", result.Outcome, result.Message);

        var action = await Services!.GetRequiredService<IExtendedActionDal>().GetAsync(begun.Id);
        Assert.AreEqual(1, action.PowerHeld, "The step poured its power in, paid in FAT");
    }

    [TestMethod]
    public async Task Wait_CalledStep_TakenAndCalledAgain_WakesAgain()
    {
        var s = await SetupAsync();
        // Review finding 3: the CalledStep key counted nothing per call, so a second call for the same NPC's
        // step was the same key already in the cursor - the agent was never woken again. (Task C finding 6:
        // the key now counts the GM's calls themselves, ExtendedAction.CallCount, not the steps taken.)
        SignIn(42);
        var extended = Services!.GetRequiredService<ExtendedActionService>();
        var begun = await extended.BeginRitualAsync(s.Brigand, "great-rite", null);
        await extended.CallStepAsync(begun.Id, s.Brigand);

        var watcher = Services!.GetRequiredService<NpcTurnWatcher>();
        var first = await watcher.PeekAsync(s.TableId);
        var call = first.Needs.Single(n => n.Kind == "CalledStep");
        Assert.IsTrue(call.IsNew);

        // The step is taken (the GM's call clears when he steps); the GM calls again: a new key, new
        await extended.TakeStepAsync(begun.Id, s.Brigand,
            new ExtendedActionStepRequest { Skill = "Great Rite", CostType = ActionCostType.OneAPOneFat });
        await extended.CallStepAsync(begun.Id, s.Brigand);

        var second = await watcher.PeekAsync(s.TableId, first.Cursor);
        var again = second.Needs.Single(n => n.Kind == "CalledStep");
        Assert.IsTrue(again.IsNew, "Each new call is new (the key counts the GM's calls, ExtendedAction.CallCount)");
    }

    [TestMethod]
    public async Task RecoverPool_SchoolNamedDifferently_ResolvesAgainstThePools()
    {
        var s = await SetupAsync();
        // Review finding 10: a school whose id differs from its name ("pyro", "Flames", its mana skill
        // "Flames Mana") - a bare name or id is resolved against the NPC's pools (SchoolId or Name,
        // case-insensitive) before building the mana kind, as ResolveSchool does
        await Services!.GetRequiredService<IMagicSchoolDal>().SaveSchoolAsync(new MagicSchoolDefinition
        {
            Id = "pyro", Name = "Flames", ManaSkillId = "pyro-mana", IsActive = true, DisplayOrder = 9
        });
        await Services!.GetRequiredService<ISkillDal>().SaveSkillAsync(new Skill
        {
            Id = "pyro-mana", Name = "Flames Mana", Category = SkillCategory.Mana, IsMagic = true,
            Untrained = 7, Trained = 4, PrimaryAttribute = "WIL"
        });

        async Task GatherAsync(string name, string pool)
        {
            // The character is made as the administrator (the setup ran as one); the action runs as the agent
            SignIn(42, GameMechanics.Player.Roles.Administrator, GameMechanics.Player.Roles.GameMaster,
                GameMechanics.Player.Roles.Player);
            var pyro = await CharacterAsync(name, s.TableId, isNpc: true, ("Flames Mana", 2));
            pyro.SetPool("mana:pyro", 1); // a full pool is refused: gathering brings mana back
            pyro = await pyro.SaveAsync();
            SignInAsAgent(s.TableId);
            _dice.Queue4dFPlusResults(GameRules.ManaGatheringTV
                - ManaGathering.AbilityScore(pyro, pyro.Pool("mana:pyro")!)!.Value);
            var gather = s.Actions.RecoverPoolAsync(s.TableId, pyro.Id, pool);
            var proposal = await WaitForProposalAsync(s);
            Assert.AreEqual(ProposalKind.Gather, proposal.Kind);
            StringAssert.Contains(proposal.Summary, "gathers Flames Mana");
            s.Queue.Approve(proposal.Id);
            var result = await gather;
            Assert.AreEqual("Done", result.Outcome, result.Message);
            Assert.IsTrue(ManaGathering.IsGathering(await FetchAsync(pyro.Id)), "\"{pool}\": the concentration is on");
        }

        await GatherAsync("Pyro", "Flames Mana"); // the pool's name (its mana skill's)
        await GatherAsync("Pyra", "pyro"); // the school's id
        await GatherAsync("Pyri", "PYRO"); // the school's id, case-insensitive
    }

    [TestMethod]
    public async Task Defend_WithAnInstant_TheInstantRefusalComesBeforeTheQueue()
    {
        var s = await SetupAsync(inCombat: true);

        // Guard attacks Brigand (as the attacker's player); the attacker locks the attack in
        SignIn(42);
        var guard = await FetchAsync(s.Guard);
        var attackOptions = await AttackOptions.ForCharacterAsync(guard, Services!.GetRequiredService<ICharacterItemDal>(),
            Services!.GetRequiredService<IItemTemplateDal>(), Services!.GetRequiredService<ISkillDal>());
        var attackData = attackOptions.BuildMelee(null, new AttackChoices { UsePhysicality = false });
        var (interaction, _) = await s.Targeting.StartInteractionAsync(s.TableId, s.Guard, "Guard", s.Brigand, "Brigand",
            attackData);
        await s.Targeting.UpdateAttackerDataAsync(interaction.InteractionId, attackData, isConfirmed: true);
        SignInAsAgent(s.TableId);

        // Task C finding 1: the instant's refusal is checked before the GM sees the proposal, as counter_power
        // does - Brigand has no fire mana left for Shadowbolt's 1, so the defense comes back at once
        var brigand = await FetchAsync(s.Brigand);
        brigand.SetPool(Fire, 0);
        brigand = await brigand.SaveAsync();

        await Assert.ThrowsExactlyAsync<AgentActionException>(() => s.Actions.DefendAsync(s.TableId,
            interaction.InteractionId, new DefenseChoices { DefenseType = DefenseType.Power }, "shadowbolt"));
        Assert.IsNull(s.Queue.GetPending(s.TableId).FirstOrDefault(), "The refusal comes back before anything is queued");

        // With the mana back, the same defense proposes (the pre-check passes)
        brigand = await FetchAsync(s.Brigand);
        brigand.SetPool(Fire, 1);
        brigand = await brigand.SaveAsync();
        var defend = s.Actions.DefendAsync(s.TableId, interaction.InteractionId,
            new DefenseChoices { DefenseType = DefenseType.Power }, "shadowbolt");
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Defend, proposal.Kind);
        s.Queue.Reject(proposal.Id);
        var result = await defend;
        Assert.AreEqual("Rejected", result.Outcome, result.Message);
    }

    [TestMethod]
    public async Task Powers_ApprovedButTheTableIsNoLongerActive_FailsNotThrows()
    {
        var s = await SetupAsync();
        // A full pool is refused for gathering: bring it down first (as RecoverPool's own test does)
        var brigand = await FetchAsync(s.Brigand);
        brigand.SetPool(Fire, 3);
        brigand = await brigand.SaveAsync();

        // Guard (the GM, player 42) casts Beacon on Brigand: the offer waits, and the agent can counter it
        SignIn(42);
        var guard = await FetchAsync(s.Guard);
        _dice.Queue4dFPlusResults(8 - PowerCasting.Find(guard, "beacon")!.Skill.AbilityScore);
        var cast = await s.Casting.CastAsync(s.Guard, new CastRequest
        {
            SkillId = "beacon", TargetId = s.Brigand, Cost = ActionCost.For(ActionCostType.TwoAP)
        });
        Assert.IsNotNull(cast.OfferId, "The cast on someone else waits for its target's answer");
        SignInAsAgent(s.TableId);

        // Three proposals for the same NPC - a gathering, a counter and a cast (different kinds, so all queue)
        var gather = s.Actions.RecoverPoolAsync(s.TableId, s.Brigand, "fire");
        var gatherProposal = await WaitForProposalAsync(s, ProposalKind.Gather);
        var counter = s.Actions.CounterPowerAsync(s.TableId, s.Brigand, CounterableKind.Offer, cast.OfferId!.Value,
            "shadowbolt", ActionCostType.OneAPOneFat, 0, GenericPayment.TwoAP, null, null, false, false, false);
        var counterProposal = await WaitForProposalAsync(s, ProposalKind.Counter);
        var activate = s.Actions.ActivatePowerAsync(s.TableId, s.Brigand, new NpcAgentActions.AgentPowerCast
        {
            Skill = "ward", CostType = ActionCostType.TwoAP
        });
        var activateProposal = await WaitForProposalAsync(s, ProposalKind.Power);

        // The table ends before the GM approves: each tool's post-approval re-check meets the ended table
        // (RequireActiveTableAsync refuses it, as it does a gone one - the data portal wraps a fetch's
        // failures, the shared Gone helper sees them). Task C finding 2: the powers tools' one shared filter
        // comes back Failed "Approved, but ..." - before it, the table's move came out of recover_pool and
        // counter_power (and activate_power) as an unhandled exception
        SignIn(42);
        var table = await Services!.GetRequiredService<ITableDal>().GetTableAsync(s.TableId);
        table.Status = TableStatus.Ended;
        await Services!.GetRequiredService<ITableDal>().SaveTableAsync(table);

        s.Queue.Approve(gatherProposal.Id);
        var gatherResult = await gather;
        Assert.AreEqual("Failed", gatherResult.Outcome, gatherResult.Message);
        StringAssert.Contains(gatherResult.Message, "Approved, but");

        s.Queue.Approve(counterProposal.Id);
        var counterResult = await counter;
        Assert.AreEqual("Failed", counterResult.Outcome, counterResult.Message);
        StringAssert.Contains(counterResult.Message, "Approved, but");

        s.Queue.Approve(activateProposal.Id);
        var activateResult = await activate;
        Assert.AreEqual("Failed", activateResult.Outcome, activateResult.Message);
        StringAssert.Contains(activateResult.Message, "Approved, but");
    }

    // A battle map up with Brigand at one corner and Guard at (guardX, guardY), as the table's active scene
    // (task C finding 3: the agent's map pre-check reads the table's facts as the cast reads them)
    private async Task SceneUpAsync(Scenario s, double guardX, double guardY)
    {
        var sceneDal = Services!.GetRequiredService<ISceneDal>();
        var scene = await sceneDal.AddSceneAsync(new SceneDto
        {
            TableId = s.TableId,
            Name = "Keep",
            Document = new MapDocumentDto
            {
                Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 20, MetersPerSquare = 2 }
            }
        });
        await sceneDal.AddTokenAsync(new SceneTokenDto
            { SceneId = scene.Id, CharacterId = s.Brigand, Name = "Brigand", X = 1.5, Y = 1.5 });
        await sceneDal.AddTokenAsync(new SceneTokenDto
            { SceneId = scene.Id, CharacterId = s.Guard, Name = "Guard", X = guardX, Y = guardY });
        await Services!.GetRequiredService<ITableDal>().SetActiveSceneAsync(s.TableId, scene.Id);
    }

    [TestMethod]
    public async Task ActivatePower_TargetOutOfRange_RefusedBeforeTheQueue()
    {
        var s = await SetupAsync();
        await SceneUpAsync(s, 15.5, 15.5);

        // Task C finding 3: the map pre-check refuses what the cast would refuse - Guard is far beyond Bolt's
        // Range 3, so the agent gets the refusal at once and nothing is queued (as attack refuses out-of-reach)
        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(() => s.Actions.ActivatePowerAsync(s.TableId,
            s.Brigand, new NpcAgentActions.AgentPowerCast { Skill = "bolt", TargetId = s.Guard }));
        StringAssert.Contains(ex.Message, "out of range");
        Assert.IsNull(s.Queue.GetPending(s.TableId).FirstOrDefault(), "The refusal comes back before anything is queued");

        // With Guard within range the same cast is proposed (the pre-check passes and the GM decides)
        await SceneUpAsync(s, 3.5, 1.5);
        var cast = s.Actions.ActivatePowerAsync(s.TableId, s.Brigand,
            new NpcAgentActions.AgentPowerCast { Skill = "bolt", TargetId = s.Guard });
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Power, proposal.Kind);
        s.Queue.Reject(proposal.Id);
        var result = await cast;
        Assert.AreEqual("Rejected", result.Outcome, result.Message);
    }

    [TestMethod]
    public async Task ActivatePower_TargetNotAtTheTable_RefusedBeforeTheQueue()
    {
        var s = await SetupAsync();

        // The character is made as the administrator (the setup ran as one), and not at the table
        SignIn(42, GameMechanics.Player.Roles.Administrator, GameMechanics.Player.Roles.GameMaster,
            GameMechanics.Player.Roles.Player);
        var stranger = Services!.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        stranger.Name = "Stranger";
        stranger.IsNpc = true;
        stranger = await stranger.SaveAsync();
        SignInAsAgent(s.TableId);

        // Task C finding 3: the target checks as the cast makes them - a character not at the table is refused
        // before the GM sees anything (the cast itself would refuse it at approval, after the pool was paid)
        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(() => s.Actions.ActivatePowerAsync(s.TableId,
            s.Brigand, new NpcAgentActions.AgentPowerCast { Skill = "bolt", TargetId = stranger.Id }));
        StringAssert.Contains(ex.Message, "isn't at");
        Assert.IsNull(s.Queue.GetPending(s.TableId).FirstOrDefault(), "The refusal comes back before anything is queued");
    }

    [TestMethod]
    public async Task ActivatePower_DeadTarget_RefusedBeforeTheQueue()
    {
        var s = await SetupAsync();

        SignIn(42, GameMechanics.Player.Roles.Administrator, GameMechanics.Player.Roles.GameMaster,
            GameMechanics.Player.Roles.Player);
        var victim = await CharacterAsync("Victim", s.TableId, isNpc: true);
        victim.DiedAtGameTime = 1;
        victim = await victim.SaveAsync();
        SignInAsAgent(s.TableId);

        // Task C finding 3: as the cast checks it - a dead target is refused before the GM sees anything
        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(() => s.Actions.ActivatePowerAsync(s.TableId,
            s.Brigand, new NpcAgentActions.AgentPowerCast { Skill = "bolt", TargetId = victim.Id }));
        StringAssert.Contains(ex.Message, "is dead");
        Assert.IsNull(s.Queue.GetPending(s.TableId).FirstOrDefault(), "The refusal comes back before anything is queued");
    }

    [TestMethod]
    public async Task TakeStep_SkillById_WorksWithTheActionSkillList()
    {
        var s = await SetupAsync();
        // The GM begins the ritual (its skill list holds the power's name, "Great Rite")
        SignIn(42);
        var begun = await Services!.GetRequiredService<ExtendedActionService>().BeginRitualAsync(s.Brigand,
            "great-rite", null);
        SignInAsAgent(s.TableId);
        CollectionAssert.Contains(
            (await Services!.GetRequiredService<IExtendedActionDal>().GetAsync(begun.Id)).Skills, "Great Rite");

        // Task C finding 5: the step's skill resolves by id or name, as the tool's description says - the id
        // resolves to the skill and is compared with the action's skill list by its name
        var step = s.Actions.TakeExtendedStepAsync(s.TableId, s.Brigand, begun.Id, "great-rite",
            ActionCostType.OneAPOneFat, 0, false, 0, null, null);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.ExtendedStep, proposal.Kind);
        StringAssert.Contains(proposal.Summary, "takes a step in");
        StringAssert.Contains(proposal.Summary, "Great Rite", "the summary names the resolved skill");
        s.Queue.Approve(proposal.Id);
        var result = await step;
        Assert.AreEqual("Done", result.Outcome, result.Message);

        var stored = await Services!.GetRequiredService<IExtendedActionDal>().GetAsync(begun.Id);
        Assert.AreEqual(1, stored.Steps.Count);
        Assert.AreEqual("Great Rite", stored.Steps[^1].Skill, "the step is recorded under the skill's name");

        // A skill the action doesn't list is still refused - by its id as by its name - before anything is queued
        await Assert.ThrowsExactlyAsync<AgentActionException>(() => s.Actions.TakeExtendedStepAsync(s.TableId,
            s.Brigand, begun.Id, "shadowbolt", ActionCostType.OneAPOneFat, 0, false, 0, null, null));
        await Assert.ThrowsExactlyAsync<AgentActionException>(() => s.Actions.TakeExtendedStepAsync(s.TableId,
            s.Brigand, begun.Id, "Shadowbolt", ActionCostType.OneAPOneFat, 0, false, 0, null, null));
        Assert.IsNull(s.Queue.GetPending(s.TableId).FirstOrDefault(), "The refusal comes back before anything is queued");
    }

    [TestMethod]
    public async Task Wait_CalledStep_TwoCallsWithoutAStep_EachIsNewAndAnotherStepIsNot()
    {
        var s = await SetupAsync();
        // Task C finding 6: the CalledStep key counts the GM's calls (ExtendedAction.CallCount), so it changes
        // only when the GM makes a new call - not when a step is taken by anyone
        SignIn(42, GameMechanics.Player.Roles.Administrator, GameMechanics.Player.Roles.GameMaster,
            GameMechanics.Player.Roles.Player);
        var extended = Services!.GetRequiredService<ExtendedActionService>();
        var begun = await extended.BeginRitualAsync(s.Brigand, "great-rite", null);
        // Another participant who can take a step in it (Brigand is the one called for)
        var initiate = await CharacterAsync("Initiate", s.TableId, isNpc: true, ("Great Rite", 3));
        await extended.JoinAsync(begun.Id, initiate.Id);
        await extended.CallStepAsync(begun.Id, s.Brigand);

        var watcher = Services!.GetRequiredService<NpcTurnWatcher>();
        var first = await watcher.PeekAsync(s.TableId);
        var call = first.Needs.Single(n => n.Kind == "CalledStep");
        Assert.IsTrue(call.IsNew, "The GM's call is new");

        // The GM calls for the same NPC's step again without a step taken between: a new call is new
        await extended.CallStepAsync(begun.Id, s.Brigand);
        var second = await watcher.PeekAsync(s.TableId, first.Cursor);
        Assert.IsTrue(second.Needs.Single(n => n.Kind == "CalledStep").IsNew,
            "Each new call is new (the key counts the GM's calls, ExtendedAction.CallCount)");

        // Another participant steps (the call on Brigand stands): the call didn't change, so it isn't new again
        await extended.TakeStepAsync(begun.Id, initiate.Id,
            new ExtendedActionStepRequest { Skill = "Great Rite", CostType = ActionCostType.OneAPOneFat });
        var third = await watcher.PeekAsync(s.TableId, second.Cursor);
        Assert.IsFalse(third.Needs.Any(n => n.Kind == "CalledStep" && n.IsNew),
            "A step taken by another participant doesn't make the call new (the old key counted the steps)");

        // The called NPC steps: the call clears, and the next call is new again
        await extended.TakeStepAsync(begun.Id, s.Brigand,
            new ExtendedActionStepRequest { Skill = "Great Rite", CostType = ActionCostType.OneAPOneFat });
        await extended.CallStepAsync(begun.Id, s.Brigand);
        var fourth = await watcher.PeekAsync(s.TableId, third.Cursor);
        Assert.IsTrue(fourth.Needs.Single(n => n.Kind == "CalledStep").IsNew, "The call after the step is new");
    }
}
