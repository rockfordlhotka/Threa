using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Agents;
using GameMechanics.Effects;
using GameMechanics.Combat;
using GameMechanics.Messaging;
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

        var table = await Services!.GetRequiredService<ITableDal>().SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, CurrentRound = 1, IsInCombat = inCombat,
            StartTimeSeconds = Start
        });

        var brigand = await CharacterAsync("Brigand", table.Id, isNpc: true,
            [("Fire Mana", 5), ("Ward", 3), ("Shadowbolt", 3), ("Great Rite", 3), ("Bolt", 3)]);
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
        });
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
}
