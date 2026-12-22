using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Agents;
using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// NPC agents' actions as GM-approved proposals (design/NPC_AGENT_MCP.md, stage 4): nothing
/// happens until the GM approves, then the exchange or declaration runs as the GM page runs it.
/// </summary>
[TestClass]
public class NpcAgentActionTests : TestBase
{
    private DeterministicDiceRoller _dice = new();
    private GatedDiceRoller _gate = new(new DeterministicDiceRoller());

    /// <summary>
    /// The test's dice, which can hold the next 4dF+ roll until released: a resolution then waits
    /// inside the manager's lock on the exchange, as a slow one would.
    /// </summary>
    private sealed class GatedDiceRoller(IDiceRoller inner) : IDiceRoller
    {
        public ManualResetEventSlim? HoldNextRoll;
        public readonly ManualResetEventSlim Rolling = new();

        public int Roll(int count, int size) => inner.Roll(count, size);
        public int RollFudge() => inner.RollFudge();
        public int Roll4dFPlus()
        {
            if (Interlocked.Exchange(ref HoldNextRoll, null) is { } hold)
            {
                Rolling.Set();
                hold.Wait(TimeSpan.FromSeconds(10));
            }
            return inner.Roll4dFPlus();
        }
    }

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<IDiceRoller>(_gate = new GatedDiceRoller(_dice));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private sealed record Scenario(Guid TableId, int Brigand, int Guard, NpcAgentActions Actions, NpcProposalQueue Queue,
        ITargetingInteractionManager Targeting, CombatService Combat);

    /// <summary>
    /// An active table - in combat unless <paramref name="inCombat"/> says otherwise - with a
    /// Brigand NPC (Swords, an arming sword in hand) and a Guard player character, both with 6 AP
    /// and 10 FAT.
    /// </summary>
    private async Task<Scenario> SetupAsync(bool inCombat = true)
    {
        _dice = new DeterministicDiceRoller();
        var provider = InitServices();
        var tableDal = provider.GetRequiredService<ITableDal>();
        var table = await tableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Ambush", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, CurrentRound = 1, IsInCombat = inCombat,
            StartTimeSeconds = 1_000_000
        });

        var sword = await provider.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Arming sword", ItemType = ItemType.Weapon, WeaponType = WeaponType.Sword,
            EquipmentSlot = EquipmentSlot.MainHand, RelatedSkill = "Swords", DamageClass = 1,
            DamageType = "Cutting", SVModifier = 2, IsActive = true
        });

        var characters = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var brigand = characters.Create(42);
        brigand.Name = "Brigand";
        brigand.IsNpc = true;
        await brigand.Skills.AddSkillAsync("Swords",
            provider.GetRequiredService<IDataPortal<Reference.SkillList>>(),
            provider.GetRequiredService<IChildDataPortal<SkillEdit>>());
        brigand = await brigand.SaveAsync();
        var guard = characters.Create(42);
        guard.Name = "Guard";
        guard = await guard.SaveAsync();

        var characterDal = provider.GetRequiredService<ICharacterDal>();
        foreach (var id in new[] { brigand.Id, guard.Id })
        {
            // Max AP comes from total skill levels; set the pools on the saved rows
            var dto = await characterDal.GetCharacterAsync(id);
            dto.Skills[0].Level += 200;
            dto.ActionPointMax = 10;
            dto.ActionPointAvailable = 6;
            dto.FatValue = 10;
            await characterDal.SaveCharacterAsync(dto);
            await tableDal.AddCharacterToTableAsync(new TableCharacter
            {
                TableId = table.Id, CharacterId = id, PlayerId = 42, JoinedAt = DateTime.UtcNow
            });
        }

        var itemDal = provider.GetRequiredService<ICharacterItemDal>();
        var swordItem = await itemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = sword.Id, OwnerCharacterId = brigand.Id, StackSize = 1
        });
        await itemDal.EquipItemAsync(swordItem.Id, [EquipmentSlot.MainHand]);

        var actions = provider.GetRequiredService<NpcAgentActions>();
        actions.PollInterval = TimeSpan.FromMilliseconds(10);

        // The setup ran as an administrator; the actions run as the table's NPC agent, as in production
        SignInAsAgent(table.Id);
        return new Scenario(table.Id, brigand.Id, guard.Id, actions, provider.GetRequiredService<NpcProposalQueue>(),
            provider.GetRequiredService<ITargetingInteractionManager>(), provider.GetRequiredService<CombatService>());
    }

    private Task<CharacterEdit> FetchAsync(int id) =>
        Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(id);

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

    #region Attack

    [TestMethod]
    public async Task Attack_GmApproves_PlayerDefends_ResolvesAndCharges()
    {
        var s = await SetupAsync();
        var noPhysicality = new AttackChoices { UsePhysicality = false };

        var attack = s.Actions.AttackAsync(s.TableId, s.Brigand, s.Guard, "Arming sword", noPhysicality, waitForResult: true);
        var proposal = await WaitForProposalAsync(s);
        StringAssert.Contains(proposal.Summary, "Brigand attacks Guard with Arming sword");
        Assert.IsNull(s.Targeting.GetActiveInteractionForAttacker(s.Brigand), "Nothing happens before the GM approves");

        Assert.IsTrue(s.Queue.Approve(proposal.Id));
        var interaction = await WaitForAttackAsync(s, s.Brigand);

        // The player defends passively: script an SV 2 hit, location 10, damage roll 6
        var guard = await FetchAsync(s.Guard);
        var defenseOptions = await DefenseOptions.ForCharacterAsync(guard,
            Services!.GetRequiredService<ICharacterItemDal>(), Services!.GetRequiredService<ISkillDal>());
        int passiveTV = defenseOptions.DodgeAS - 1;
        _dice.Queue4dFPlusResults(2 + passiveTV - interaction.AttackerData.SkillAS).QueueDiceRolls(10, 6);
        var defense = defenseOptions.Build(new DefenseChoices { DefenseType = DefenseType.Passive });
        await s.Combat.AttachDefenderEquipmentAsync(guard, defense);
        await s.Targeting.UpdateDefenderDataAsync(interaction.InteractionId, defense, isConfirmed: true);

        var result = await attack;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.IsTrue(result.Exchange!.IsHit);
        Assert.AreEqual(2, result.Exchange.SuccessValue);
        Assert.AreEqual("Arming sword", result.Exchange.Weapon);
        var brigand = await FetchAsync(s.Brigand);
        Assert.AreEqual(5, brigand.ActionPoints.Available, "Attack: 1 AP + 1 FAT, saved");
        Assert.AreEqual(9, brigand.Fatigue.Value);
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count);
    }

    [TestMethod]
    public async Task Attack_GmRejects_NothingHappens()
    {
        var s = await SetupAsync();

        var attack = s.Actions.AttackAsync(s.TableId, s.Brigand, s.Guard, null, null);
        var proposal = await WaitForProposalAsync(s);
        Assert.IsTrue(s.Queue.Reject(proposal.Id));
        var result = await attack;

        Assert.AreEqual("Rejected", result.Outcome);
        Assert.IsNull(s.Targeting.GetActiveInteractionForAttacker(s.Brigand));
        Assert.AreEqual(6, (await FetchAsync(s.Brigand)).ActionPoints.Available);
    }

    [TestMethod]
    public async Task Attack_AgentCancelsWhileWaitingForGm_ProposalWithdrawn()
    {
        var s = await SetupAsync();
        using var cts = new CancellationTokenSource();

        var attack = s.Actions.AttackAsync(s.TableId, s.Brigand, s.Guard, null, null, cts.Token);
        var proposal = await WaitForProposalAsync(s);
        cts.Cancel();

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => attack);
        Assert.AreEqual(ProposalStatus.Withdrawn, proposal.Status);
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count);
        Assert.IsFalse(s.Queue.Approve(proposal.Id), "A withdrawn proposal can't be approved");
    }

    [TestMethod]
    public async Task Attack_AgentCancelsAfterApproval_ExchangeCancelledAndRefunded()
    {
        var s = await SetupAsync();
        using var cts = new CancellationTokenSource();

        var attack = s.Actions.AttackAsync(s.TableId, s.Brigand, s.Guard, null, null, cts.Token, waitForResult: true);
        s.Queue.Approve((await WaitForProposalAsync(s)).Id);
        var interaction = await WaitForAttackAsync(s, s.Brigand);
        cts.Cancel();

        await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => attack);
        Assert.AreEqual(TargetingState.Cancelled, interaction.State);
        var brigand = await FetchAsync(s.Brigand);
        Assert.AreEqual(6, brigand.ActionPoints.Available, "Refunded");
        Assert.AreEqual(10, brigand.Fatigue.Value);
    }

    /// <summary>
    /// The target (or the GM) calls the NPC's attack off after it was paid: the cost comes back,
    /// and so does the parry mode paying for it ended.
    /// </summary>
    [TestMethod]
    public async Task Attack_CancelledByTheTarget_RefundedAndParryModeKept()
    {
        var s = await SetupAsync();
        SignIn(1, "Administrator");
        var brigand = await FetchAsync(s.Brigand);
        brigand.ActionPoints.Available = 7;
        brigand.Fatigue.Value = 11;
        s.Combat.EnterParryMode(brigand, "Swords", ActionCost.For(ActionCostType.OneAPOneFat));
        brigand = await brigand.SaveAsync();
        SignInAsAgent(s.TableId);

        var attack = s.Actions.AttackAsync(s.TableId, s.Brigand, s.Guard, null, null, waitForResult: true);
        s.Queue.Approve((await WaitForProposalAsync(s)).Id);
        var interaction = await WaitForAttackAsync(s, s.Brigand);
        await s.Targeting.CancelAsync(interaction.InteractionId, "The Guard ran off");

        var result = await attack;
        Assert.AreEqual("Cancelled", result.Outcome, result.Message);
        brigand = await FetchAsync(s.Brigand);
        Assert.AreEqual(6, brigand.ActionPoints.Available, "Refunded: only the parry mode's own cost stays paid");
        Assert.AreEqual(10, brigand.Fatigue.Value);
        Assert.IsTrue(CombatStanceBehavior.IsInParryMode(brigand), "A cancelled attack doesn't end parry mode");
    }

    /// <summary>
    /// Nobody defends within the exchange timeout: the attack is called off (it can't resolve
    /// later on a refunded payment) and its cost given back.
    /// </summary>
    /// <summary>
    /// The exchange resolves just as the agent stops waiting (its cancel comes too late): the
    /// attack stands, and the agent reports it and applies the attacker's side.
    /// </summary>
    [TestMethod]
    public async Task Attack_ResolvesAsTheAgentStopsWaiting_DoneWithTheResult()
    {
        var s = await SetupAsync();
        s.Actions.ExchangeTimeout = TimeSpan.FromMilliseconds(300);

        var attack = s.Actions.AttackAsync(s.TableId, s.Brigand, s.Guard, null, new AttackChoices { UsePhysicality = false },
            waitForResult: true);
        s.Queue.Approve((await WaitForProposalAsync(s)).Id);
        var interaction = await WaitForAttackAsync(s, s.Brigand);

        // The defender locks in; the resolution holds its roll (inside the exchange's lock) past the
        // agent's timeout, so the agent's cancel waits for it and finds the exchange resolved
        using var hold = new ManualResetEventSlim();
        _gate.HoldNextRoll = hold;
        var defend = Task.Run(() => s.Targeting.UpdateDefenderDataAsync(interaction.InteractionId,
            new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 30 }, isConfirmed: true));
        Assert.IsTrue(_gate.Rolling.Wait(TimeSpan.FromSeconds(5)), "The resolution started");
        await Task.Delay(800);
        hold.Set();
        await defend;
        var result = await attack;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        var brigand = await FetchAsync(s.Brigand);
        Assert.AreEqual(5, brigand.ActionPoints.Available, "The attack stays paid");
        Assert.AreEqual(9, brigand.Fatigue.Value);
        var applied = await Services!.GetRequiredService<ExchangePayments>().ApplyAttackerAftermathAsync(
            Services!.GetRequiredService<Csla.ApplicationContext>().User, interaction.InteractionId);
        Assert.AreEqual(ResultStatus.AlreadyApplied, applied.Status, "The agent applied the attacker's side");
    }

    /// <summary>
    /// The attacker never locks in within the exchange timeout: the NPC's defense stays locked in
    /// (and paid), so the attack can still resolve; the agent says so.
    /// </summary>
    [TestMethod]
    public async Task Defend_AttackerNeverLocksIn_DefenseStaysLockedIn()
    {
        var s = await SetupAsync();
        s.Actions.ExchangeTimeout = TimeSpan.FromMilliseconds(300);
        var guard = await FetchAsync(s.Guard);
        var attackOptions = await AttackOptions.ForCharacterAsync(guard, Services!.GetRequiredService<ICharacterItemDal>(),
            Services!.GetRequiredService<IItemTemplateDal>(), Services!.GetRequiredService<ISkillDal>());
        var (interaction, _) = await s.Targeting.StartInteractionAsync(s.TableId, s.Guard, "Guard", s.Brigand, "Brigand",
            attackOptions.BuildMelee(null, new AttackChoices { UsePhysicality = false }));

        var defend = s.Actions.DefendAsync(s.TableId, interaction.InteractionId, new DefenseChoices { DefenseType = DefenseType.Dodge });
        s.Queue.Approve((await WaitForProposalAsync(s)).Id);
        var result = await defend;

        Assert.AreEqual("Withdrawn", result.Outcome, result.Message);
        StringAssert.Contains(result.Message, "defense stays locked in");
        Assert.IsTrue(interaction.DefenderConfirmed, "Still locked in: the attack can resolve");
        Assert.AreNotEqual(TargetingState.Cancelled, interaction.State);
        var brigand = await FetchAsync(s.Brigand);
        Assert.AreEqual(5, brigand.ActionPoints.Available, "The dodge stays paid");

        // The attacker locks in later: the exchange resolves on the paid dodge
        _dice.Queue4dFPlusResults(-4, 4);
        await s.Targeting.ConfirmAttackerAsync(interaction.InteractionId);
        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        Assert.AreEqual(5, (await FetchAsync(s.Brigand)).ActionPoints.Available);
    }

    [TestMethod]
    public async Task Attack_NobodyDefendsInTime_CalledOffAndRefunded()
    {
        var s = await SetupAsync();
        s.Actions.ExchangeTimeout = TimeSpan.FromMilliseconds(300);

        var attack = s.Actions.AttackAsync(s.TableId, s.Brigand, s.Guard, null, null, waitForResult: true);
        s.Queue.Approve((await WaitForProposalAsync(s)).Id);
        var interaction = await WaitForAttackAsync(s, s.Brigand);
        var result = await attack;

        Assert.AreEqual("Cancelled", result.Outcome, result.Message);
        Assert.AreEqual(TargetingState.Cancelled, interaction.State);
        var brigand = await FetchAsync(s.Brigand);
        Assert.AreEqual(6, brigand.ActionPoints.Available, "Refunded");
        Assert.AreEqual(10, brigand.Fatigue.Value);
    }

    /// <summary>
    /// Waits (bounded) for the exchange's detached settling to land: the stored character once the
    /// predicate holds. Nothing waits for an attack's exchange any more (finding 1): the settling
    /// runs apart from the calls, and a test reads its result from the stored character.
    /// </summary>
    private async Task<Character> WaitForStoredAsync(int characterId, Func<Character, bool> landed)
    {
        var dal = Services!.GetRequiredService<ICharacterDal>();
        Character character;
        for (var i = 0; i < 100; i++)
        {
            character = await dal.GetCharacterAsync(characterId);
            if (landed(character))
                return character;
            await Task.Delay(50);
        }
        return await dal.GetCharacterAsync(characterId);
    }

    /// <summary>
    /// Finding 1: a plain attack call must not hold the agent's round for the exchange. The call
    /// returns at lock-in (paid, confirmed) with the exchange's id; the result arrives through
    /// wait_for_npc_turn once, as an AttackResolved need carrying the exchange - and the attacker's
    /// aftermath is applied by the exchange's own settling, exactly once, though no call waits for it.
    /// </summary>
    [TestMethod]
    public async Task Attack_NoWait_ReturnsAtLockIn_TheWatcherReportsTheResultOnce()
    {
        var s = await SetupAsync();
        var noPhysicality = new AttackChoices { UsePhysicality = false };

        var attack = s.Actions.AttackAsync(s.TableId, s.Brigand, s.Guard, "Arming sword", noPhysicality);
        var proposal = await WaitForProposalAsync(s);
        Assert.IsTrue(s.Queue.Approve(proposal.Id));
        var interaction = await WaitForAttackAsync(s, s.Brigand);

        var result = await attack;
        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.IsNull(result.Exchange, "the call returns at lock-in: the result comes through wait_for_npc_turn");
        Assert.AreEqual(interaction.InteractionId, result.InteractionId);
        StringAssert.Contains(result.Message, "locked in");
        StringAssert.Contains(result.Message, "wait_for_npc_turn reports the result");

        // The target defends passively: the exchange resolves on the server's side
        var guard = await FetchAsync(s.Guard);
        var defenseOptions = await DefenseOptions.ForCharacterAsync(guard,
            Services!.GetRequiredService<ICharacterItemDal>(), Services!.GetRequiredService<ISkillDal>());
        int passiveTV = defenseOptions.DodgeAS - 1;
        _dice.Queue4dFPlusResults(2 + passiveTV - interaction.AttackerData.SkillAS).QueueDiceRolls(10, 6);
        var defense = defenseOptions.Build(new DefenseChoices { DefenseType = DefenseType.Passive });
        await s.Combat.AttachDefenderEquipmentAsync(guard, defense);
        await s.Targeting.UpdateDefenderDataAsync(interaction.InteractionId, defense, isConfirmed: true);

        // The watcher reports the result once, carrying the exchange the tool used to return
        var watcher = Services!.GetRequiredService<NpcTurnWatcher>();
        var turn = await watcher.WaitAsync(s.TableId, null, TimeSpan.FromSeconds(10), CancellationToken.None);
        var resolved = turn.Needs.First(n => n.Kind == "AttackResolved");
        Assert.IsTrue(resolved.NpcIds.Contains(s.Brigand), "the result is the attacking NPC's");
        Assert.AreEqual(interaction.InteractionId, resolved.InteractionId);
        Assert.IsNotNull(resolved.Exchange, "the need carries the resolved exchange");
        Assert.IsTrue(resolved.Exchange!.IsHit, "the scripted dice should make the attack hit");
        Assert.AreEqual(interaction.InteractionId, resolved.Exchange.InteractionId);

        // The attacker's aftermath - applied by the exchange's own settling, though no call waits for
        // it - lands exactly once: 1 AP + 1 FAT for the attack, and no more
        var brigand = await WaitForStoredAsync(s.Brigand, c => c.ActionPointAvailable == 5 && c.FatValue == 9);
        Assert.AreEqual(5, brigand.ActionPointAvailable, "Attack: 1 AP + 1 FAT, once");
        Assert.AreEqual(9, brigand.FatValue);
        await Task.Delay(300);
        brigand = await Services!.GetRequiredService<ICharacterDal>().GetCharacterAsync(s.Brigand);
        Assert.AreEqual(5, brigand.ActionPointAvailable, "the aftermath is applied exactly once");
        Assert.AreEqual(9, brigand.FatValue);

        // Reported once: the next wait doesn't report it again, however old its cursor
        var again = await watcher.WaitAsync(s.TableId, turn.Cursor, TimeSpan.FromMilliseconds(300), CancellationToken.None);
        Assert.AreEqual("TimedOut", again.Status);
        Assert.IsFalse(again.Needs.Any(n => n.Kind is "AttackResolved" or "AttackCancelled"),
            "the result is reported once");
    }

    /// <summary>
    /// Finding 1: a called-off exchange is reported too - as an AttackCancelled need, its cost
    /// refunded (the exchange's own settling gives it back, though no call waits for it).
    /// </summary>
    [TestMethod]
    public async Task Attack_NoWait_CancelledTheWatcherReportsItAndRefunds()
    {
        var s = await SetupAsync();

        var attack = s.Actions.AttackAsync(s.TableId, s.Brigand, s.Guard, null, null);
        var proposal = await WaitForProposalAsync(s);
        Assert.IsTrue(s.Queue.Approve(proposal.Id));
        var interaction = await WaitForAttackAsync(s, s.Brigand);
        var result = await attack;
        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.AreEqual(interaction.InteractionId, result.InteractionId);

        // The target (or the GM) calls it off: the watcher reports it, the cost comes back
        await s.Targeting.CancelAsync(interaction.InteractionId, "The Guard ran off");
        var turn = await Services!.GetRequiredService<NpcTurnWatcher>()
            .WaitAsync(s.TableId, null, TimeSpan.FromSeconds(10), CancellationToken.None);
        var cancelled = turn.Needs.First(n => n.Kind == "AttackCancelled");
        Assert.AreEqual(interaction.InteractionId, cancelled.InteractionId);
        StringAssert.Contains(cancelled.Message, "called off");

        var brigand = await WaitForStoredAsync(s.Brigand, c => c.ActionPointAvailable == 6 && c.FatValue == 10);
        Assert.AreEqual(6, brigand.ActionPointAvailable, "Refunded");
        Assert.AreEqual(10, brigand.FatValue);
    }

    /// <summary>
    /// Finding 5: a wait that reads an attack result and is then dropped (its cursor never used) must
    /// not lose the result. The next wait with the OLD cursor still reports it; the wait with the
    /// dropped wait's (new) cursor shows it was delivered, so it isn't repeated.
    /// </summary>
    [TestMethod]
    public async Task Attack_ResultReadByADroppedWait_StillReportedToTheOldCursor_NotToTheNew()
    {
        var s = await SetupAsync();
        var noPhysicality = new AttackChoices { UsePhysicality = false };

        var attack = s.Actions.AttackAsync(s.TableId, s.Brigand, s.Guard, "Arming sword", noPhysicality);
        var proposal = await WaitForProposalAsync(s);
        Assert.IsTrue(s.Queue.Approve(proposal.Id));
        var interaction = await WaitForAttackAsync(s, s.Brigand);
        var attackResult = await attack;
        Assert.AreEqual("Done", attackResult.Outcome, attackResult.Message);

        // The target defends passively: the exchange resolves (the scripted dice make the attack hit)
        var guard = await FetchAsync(s.Guard);
        var defenseOptions = await DefenseOptions.ForCharacterAsync(guard,
            Services!.GetRequiredService<ICharacterItemDal>(), Services!.GetRequiredService<ISkillDal>());
        int passiveTV = defenseOptions.DodgeAS - 1;
        _dice.Queue4dFPlusResults(2 + passiveTV - interaction.AttackerData.SkillAS).QueueDiceRolls(10, 6);
        var defense = defenseOptions.Build(new DefenseChoices { DefenseType = DefenseType.Passive });
        await s.Combat.AttachDefenderEquipmentAsync(guard, defense);
        await s.Targeting.UpdateDefenderDataAsync(interaction.InteractionId, defense, isConfirmed: true);

        var watcher = Services!.GetRequiredService<NpcTurnWatcher>();

        // A wait reads the result, then is dropped: its cursor is never used again
        var first = await watcher.WaitAsync(s.TableId, null, TimeSpan.FromSeconds(10), CancellationToken.None);
        var resolvedFirst = first.Needs.First(n => n.Kind == "AttackResolved");
        Assert.IsTrue(resolvedFirst.IsNew);
        Assert.AreEqual(interaction.InteractionId, resolvedFirst.InteractionId);

        // The next wait with the OLD cursor (the dropped wait started from null) still reports it:
        // reading it didn't deliver it, so the tracker still holds it
        var old = await watcher.WaitAsync(s.TableId, null, TimeSpan.FromSeconds(10), CancellationToken.None);
        var resolvedOld = old.Needs.FirstOrDefault(n => n.Kind == "AttackResolved");
        Assert.IsNotNull(resolvedOld,
            "the dropped wait's cursor was never used, so the old cursor still sees the result as new: " + old.Status);

        // With the dropped wait's cursor it was delivered: not repeated (and now forgotten)
        var again = await watcher.WaitAsync(s.TableId, first.Cursor, TimeSpan.FromMilliseconds(300), CancellationToken.None);
        Assert.IsFalse(again.Needs.Any(n => n.Kind == "AttackResolved"),
            "the new cursor shows the result was delivered, so it isn't repeated: " + again.Status);
    }

    [TestMethod]
    public async Task Attack_UnknownWeapon_RefusedWithTheWeaponList()
    {
        var s = await SetupAsync();

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.AttackAsync(s.TableId, s.Brigand, s.Guard, "Halberd", null));

        StringAssert.Contains(ex.Message, "Arming sword");
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count, "The GM never sees it");
    }

    [TestMethod]
    public async Task Attack_ByAPlayerCharacter_Refused()
    {
        var s = await SetupAsync();

        await Assert.ThrowsExactlyAsync<AgentAccessException>(
            () => s.Actions.AttackAsync(s.TableId, s.Guard, s.Brigand, null, null));
    }

    [TestMethod]
    public async Task Attack_SecondWhileFirstPending_Refused()
    {
        var s = await SetupAsync();
        var first = s.Actions.AttackAsync(s.TableId, s.Brigand, s.Guard, null, null);
        var proposal = await WaitForProposalAsync(s);

        await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.AttackAsync(s.TableId, s.Brigand, s.Guard, null, null));

        s.Queue.Reject(proposal.Id);
        await first;
    }

    [TestMethod]
    public async Task GetWeaponNames_ListsMeleeWeapons()
    {
        var s = await SetupAsync();

        var names = await s.Actions.GetWeaponNamesAsync(s.TableId, s.Brigand);

        Assert.AreEqual("Arming sword", names[0]);
    }

    #endregion

    #region Skill checks

    [TestMethod]
    public async Task UseSkill_GmApproves_RollsChargesAndLogs()
    {
        var s = await SetupAsync();
        _dice.Queue4dFPlusResults(0);

        var check = s.Actions.UseSkillAsync(s.TableId, s.Brigand, "Swords", null, 8, ActionCostType.OneAPOneFat, 0, 0);
        var proposal = await WaitForProposalAsync(s);
        StringAssert.Contains(proposal.Summary, "Brigand uses Swords");
        StringAssert.Contains(proposal.Summary, "vs TV 8");
        Assert.AreEqual(ProposalKind.SkillCheck, proposal.Kind);
        s.Queue.Approve(proposal.Id);
        var result = await check;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.IsNotNull(result.Check);
        Assert.AreEqual(8, result.Check.TargetValue);
        Assert.AreEqual(result.Check.Total - 8, result.Check.SuccessValue);
        var brigand = await FetchAsync(s.Brigand);
        Assert.AreEqual(5, brigand.ActionPoints.Available, "A skill check is an action: 1 AP + 1 FAT");
        Assert.AreEqual(9, brigand.Fatigue.Value);
    }

    [TestMethod]
    public async Task UseSkill_AttributeCheck_RollsTheAttribute()
    {
        var s = await SetupAsync();
        _dice.Queue4dFPlusResults(0);

        var check = s.Actions.UseSkillAsync(s.TableId, s.Brigand, null, "dex", 6, ActionCostType.TwoAP, 1, 0);
        var proposal = await WaitForProposalAsync(s);
        StringAssert.Contains(proposal.Summary, "makes a DEX check");
        s.Queue.Approve(proposal.Id);
        var result = await check;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.AreEqual("DEX", result.Check!.Name);
        var brigand = await FetchAsync(s.Brigand);
        Assert.AreEqual(ActionAbilityScore.ForAttribute(brigand, "DEX") + 1, result.Check.AbilityScore, "AS + the boost");
        Assert.AreEqual(3, brigand.ActionPoints.Available, "2 AP + 1 AP boost");
    }

    [TestMethod]
    [DataRow("Basket weaving", null, "no skill", DisplayName = "Unknown skill")]
    [DataRow(null, "LUCK", "isn't an attribute", DisplayName = "Unknown attribute")]
    [DataRow("Swords", "DEX", "not both", DisplayName = "Both a skill and an attribute")]
    [DataRow(null, null, "not both", DisplayName = "Neither")]
    public async Task UseSkill_BadRequest_RefusedBeforeTheGmSeesIt(string? skill, string? attribute, string reason)
    {
        var s = await SetupAsync();

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.UseSkillAsync(s.TableId, s.Brigand, skill, attribute, 8, ActionCostType.OneAPOneFat, 0, 0));

        StringAssert.Contains(ex.Message, reason);
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count);
    }

    [TestMethod]
    public async Task UseSkill_TablePausedBeforeApproval_FailedAndNotCharged()
    {
        var s = await SetupAsync();
        var check = s.Actions.UseSkillAsync(s.TableId, s.Brigand, "Swords", null, 8, ActionCostType.OneAPOneFat, 0, 0);
        var proposal = await WaitForProposalAsync(s);
        var tableDal = Services!.GetRequiredService<ITableDal>();
        var table = await tableDal.GetTableAsync(s.TableId);
        table.Status = TableStatus.Paused;
        await tableDal.SaveTableAsync(table);

        s.Queue.Approve(proposal.Id);
        var result = await check;

        Assert.AreEqual("Failed", result.Outcome, result.Message);
        Assert.AreEqual(6, (await FetchAsync(s.Brigand)).ActionPoints.Available);
    }

    #endregion

    [TestMethod]
    [DataRow(false, true, DisplayName = "A hidden NPC's start is the GM's only")]
    [DataRow(true, false, DisplayName = "An NPC the players see: the table's")]
    public async Task UseSkill_NpcStartsPreUseConcentration_StartLineGmOnlyWhenHidden(bool visible, bool gmOnly)
    {
        var s = await SetupAsync();
        SignIn(42, GameMechanics.Player.Roles.Administrator, GameMechanics.Player.Roles.GameMaster);
        await Services!.GetRequiredService<ISkillDal>().SaveSkillAsync(new Skill
        {
            Id = "scrying", Name = "Scrying", Category = SkillCategory.Other, PrimaryAttribute = "ITT",
            RequiresPreUseConcentration = true, PreUseConcentrationRounds = 2
        });
        var brigand = await FetchAsync(s.Brigand);
        brigand.VisibleToPlayers = visible;
        await brigand.Skills.AddSkillAsync("Scrying", Services!.GetRequiredService<IDataPortal<Reference.SkillList>>(),
            Services!.GetRequiredService<IChildDataPortal<SkillEdit>>());
        _ = await brigand.SaveAsync();
        SignInAsAgent(s.TableId);
        var log = new List<ActivityLogMessage>();
        Services!.GetRequiredService<IActivityLogService>().Subscribe(s.TableId, log.Add);

        var check = s.Actions.UseSkillAsync(s.TableId, s.Brigand, "Scrying", null, 8, ActionCostType.OneAPOneFat, 0, 0);
        s.Queue.Approve((await WaitForProposalAsync(s)).Id);
        var result = await check;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.IsTrue(result.Check!.StartedConcentration);
        Assert.AreEqual(gmOnly, log.Single(m => m.Message.Contains("begins concentrating to use Scrying")).GmOnly);
        StringAssert.Contains(result.Message, "get_npc's LastConcentrationCheck has the result");
    }

    [TestMethod]
    public async Task UseSkill_GmHidesNpcBeforeApproving_StartAndConcentrationLinesGmOnly()
    {
        var s = await SetupAsync();
        SignIn(42, GameMechanics.Player.Roles.Administrator, GameMechanics.Player.Roles.GameMaster);
        await Services!.GetRequiredService<ISkillDal>().SaveSkillAsync(new Skill
        {
            Id = "scrying", Name = "Scrying", Category = SkillCategory.Other, PrimaryAttribute = "ITT",
            RequiresPreUseConcentration = true, PreUseConcentrationRounds = 2
        });
        var brigand = await FetchAsync(s.Brigand);
        await brigand.Skills.AddSkillAsync("Scrying", Services!.GetRequiredService<IDataPortal<Reference.SkillList>>(),
            Services!.GetRequiredService<IChildDataPortal<SkillEdit>>());
        // Already concentrating on something else: starting ends it (a concentration note)
        brigand.Effects.AddEffect(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Concentrating: Ward", null, (int?)null, ConcentrationBehavior.CreateSustainedConcentrationState("Ward")));
        _ = await brigand.SaveAsync();
        SignInAsAgent(s.TableId);
        var log = new List<ActivityLogMessage>();
        Services!.GetRequiredService<IActivityLogService>().Subscribe(s.TableId, log.Add);

        var check = s.Actions.UseSkillAsync(s.TableId, s.Brigand, "Scrying", null, 8, ActionCostType.OneAPOneFat, 0, 0);
        var proposal = await WaitForProposalAsync(s);
        // The GM hides the NPC while the proposal waits
        SignIn(42, GameMechanics.Player.Roles.Administrator, GameMechanics.Player.Roles.GameMaster);
        var hidden = await FetchAsync(s.Brigand);
        hidden.VisibleToPlayers = false;
        _ = await hidden.SaveAsync();
        SignInAsAgent(s.TableId);
        s.Queue.Approve(proposal.Id);
        var result = await check;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.IsTrue(log.Single(m => m.Message.Contains("begins concentrating to use Scrying")).GmOnly,
            "Hidden at approval: the start line is the GM's");
        var note = log.Single(m => m.Message == "Brigand's concentration broke: taking an action.");
        Assert.IsTrue(note.GmOnly, "...and so is the note that its other concentration ended");
    }

    #region Named actions (take_action)

    [TestMethod]
    public async Task TakeAction_OneActionWithAnAttribute_RollsChargesAndLogs()
    {
        var s = await SetupAsync();
        _dice.Queue4dFPlusResults(0);

        var action = s.Actions.TakeActionAsync(s.TableId, s.Brigand, "Bar the door", 0, "STR", 8,
            ActionCostType.OneAPOneFat, 0, 0);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Action, proposal.Kind);
        StringAssert.Contains(proposal.Summary, "Brigand: Bar the door (STR vs TV 8");
        s.Queue.Approve(proposal.Id);
        var result = await action;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.IsNotNull(result.Check);
        Assert.AreEqual("Bar the door (STR)", result.Check.Name);
        Assert.AreEqual(8, result.Check.TargetValue);
        Assert.AreEqual(result.Check.Total - 8, result.Check.SuccessValue);
        Assert.AreEqual(0, result.Check.TakesRounds, "One action: rolled now");
        var brigand = await FetchAsync(s.Brigand);
        Assert.AreEqual(5, brigand.ActionPoints.Available, "An action: 1 AP + 1 FAT");
        Assert.AreEqual(9, brigand.Fatigue.Value);
        var log = Services!.GetRequiredService<IActivityLogService>().GetRecent(s.TableId, 0, 50);
        var line = log.Single(m => m.Message.Contains("Bar the door"));
        StringAssert.Contains(line.Message, "Brigand: Bar the door (STR) AS");
        StringAssert.Contains(line.Message, "vs TV 8");
        Assert.IsFalse(line.GmOnly, "A visible NPC's action is the table's");
    }

    [TestMethod]
    public async Task TakeAction_FullRoundWithNoAttribute_StartsAndHoldsTheRound()
    {
        var s = await SetupAsync();

        var action = s.Actions.TakeActionAsync(s.TableId, s.Brigand, "Light the torch", 1, null, 8,
            ActionCostType.OneAPOneFat, 0, 0);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Action, proposal.Kind);
        StringAssert.Contains(proposal.Summary, "Brigand: Light the torch (no roll, takes a full round");
        s.Queue.Approve(proposal.Id);
        var result = await action;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.IsNotNull(result.Check);
        Assert.AreEqual(1, result.Check.TakesRounds, "Nothing rolled yet: it takes a full round");
        Assert.IsNull(result.Check.Roll);
        Assert.IsTrue(result.Check.StartedConcentration);
        var brigand = await FetchAsync(s.Brigand);
        Assert.AreEqual(0, brigand.ActionPoints.Available, "It holds the round's other AP");
        Assert.IsNotNull(brigand.GetConcentrationEffect(), "The action's concentration is on");
        var log = Services!.GetRequiredService<IActivityLogService>().GetRecent(s.TableId, 0, 50);
        StringAssert.Contains(log.Single(m => m.Message.Contains("Light the torch")).Message,
            "Brigand: begins Light the torch, taking a full round (takes effect at the end of the round)");
        // Review finding 2: the result reads as separate sentences - the no-roll line ends with a period
        // before the appended note
        StringAssert.Contains(result.Message, "(takes effect at the end of the round). It's Brigand's only action this round",
            result.Message);
    }

    [TestMethod]
    public async Task TakeAction_FullRoundWithAnAttribute_StartsAndIsRolledWhenItCompletes()
    {
        var s = await SetupAsync();

        var action = s.Actions.TakeActionAsync(s.TableId, s.Brigand, "Force the lock", 2, "STR", 10,
            ActionCostType.OneAPOneFat, 0, 0);
        var proposal = await WaitForProposalAsync(s);
        StringAssert.Contains(proposal.Summary, "STR vs TV 10, takes 2 rounds");
        s.Queue.Approve(proposal.Id);
        var result = await action;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.AreEqual(2, result.Check!.TakesRounds);
        Assert.IsNull(result.Check.Roll);
        var brigand = await FetchAsync(s.Brigand);
        var running = FullRoundActions.Current(brigand);
        Assert.IsNotNull(running, "The action's concentration is on");
        Assert.AreEqual(FullRoundActionKind.Check, running!.Payload.Kind, "A check rolled when it completes");
        Assert.AreEqual(2, running.Rounds);
        // Review finding 1: the table's log carries the screen's line only - the agent's note about get_npc
        // goes to the result message, so players never see tool wording
        var log = Services!.GetRequiredService<IActivityLogService>().GetRecent(s.TableId, 0, 50);
        var line = log.Single(m => m.Message.Contains("Force the lock"));
        Assert.IsFalse(line.Message.Contains("get_npc"), "The published line doesn't mention get_npc");
        StringAssert.Contains(result.Message, "get_npc's LastConcentrationCheck has the result", result.Message);
    }

    [TestMethod]
    [DataRow("", "Name the action")]
    [DataRow("   ", "Name the action")]
    [DataRow("xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx", "at most 80")]
    [DataRow(null, "Name the action")]
    public async Task TakeAction_BadName_RefusedBeforeTheGmSeesIt(string? name, string reason)
    {
        var s = await SetupAsync();

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.TakeActionAsync(s.TableId, s.Brigand, name ?? "", 0, "STR", 8, ActionCostType.OneAPOneFat, 0, 0));

        StringAssert.Contains(ex.Message, reason);
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count);
    }

    [TestMethod]
    [DataRow("LUCK", "isn't an attribute")]
    [DataRow(null, "needs an attribute")]
    public async Task TakeAction_BadAttribute_RefusedBeforeTheGmSeesIt(string? attribute, string reason)
    {
        var s = await SetupAsync();

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.TakeActionAsync(s.TableId, s.Brigand, "Bar the door", 0, attribute, 8, ActionCostType.OneAPOneFat, 0, 0));

        StringAssert.Contains(ex.Message, reason);
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count);
    }

    [TestMethod]
    public async Task TakeAction_BoostWithoutAnAttribute_Refused()
    {
        var s = await SetupAsync();

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.TakeActionAsync(s.TableId, s.Brigand, "Bar the door", 1, null, 8, ActionCostType.OneAPOneFat, 1, 0));

        StringAssert.Contains(ex.Message, "boost");
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count);
    }

    [TestMethod]
    public async Task TakeAction_CanNotPay_RefusedBeforeTheGmSeesIt()
    {
        var s = await SetupAsync();
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await characterDal.GetCharacterAsync(s.Brigand);
        dto.ActionPointAvailable = 0;
        await characterDal.SaveCharacterAsync(dto);

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.TakeActionAsync(s.TableId, s.Brigand, "Bar the door", 0, "STR", 8, ActionCostType.OneAPOneFat, 0, 0));

        StringAssert.Contains(ex.Message, "doesn't have the AP and FAT for this");
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count);

        // A full-round action is refused the same way (the screen's LongActionRefusal)
        var full = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.TakeActionAsync(s.TableId, s.Brigand, "Light the torch", 1, null, 8, ActionCostType.OneAPOneFat, 0, 0));
        StringAssert.Contains(full.Message, "doesn't have the AP and FAT for this");
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count);
    }

    [TestMethod]
    public async Task TakeAction_GmRejects_NothingHappens()
    {
        var s = await SetupAsync();

        var action = s.Actions.TakeActionAsync(s.TableId, s.Brigand, "Bar the door", 0, "STR", 8, ActionCostType.OneAPOneFat, 0, 0);
        var proposal = await WaitForProposalAsync(s);
        Assert.IsTrue(s.Queue.Reject(proposal.Id));
        var result = await action;

        Assert.AreEqual("Rejected", result.Outcome);
        var brigand = await FetchAsync(s.Brigand);
        Assert.AreEqual(6, brigand.ActionPoints.Available, "Nothing was paid");
        Assert.AreEqual(10, brigand.Fatigue.Value);
        Assert.IsNull(brigand.GetConcentrationEffect());
    }

    [TestMethod]
    public async Task TakeAction_TablePausedBeforeApproval_FailedAndNotCharged()
    {
        var s = await SetupAsync();
        var action = s.Actions.TakeActionAsync(s.TableId, s.Brigand, "Bar the door", 0, "STR", 8, ActionCostType.OneAPOneFat, 0, 0);
        var proposal = await WaitForProposalAsync(s);
        var tableDal = Services!.GetRequiredService<ITableDal>();
        var table = await tableDal.GetTableAsync(s.TableId);
        table.Status = TableStatus.Paused;
        await tableDal.SaveTableAsync(table);
        s.Queue.Approve(proposal.Id);
        var result = await action;

        Assert.AreEqual("Failed", result.Outcome, result.Message);
        StringAssert.Contains(result.Message, "Approved, but");
        Assert.AreEqual(6, (await FetchAsync(s.Brigand)).ActionPoints.Available);
    }

    #endregion

    #region Medical treatment

    // Teaches the Brigand First-Aid (medical, 2 rounds of treatment)
    private async Task TeachBrigandFirstAidAsync(Scenario s)
    {
        await Services!.GetRequiredService<ISkillDal>().SaveSkillAsync(new Skill
        {
            Id = "first-aid", Name = "First-Aid", Category = SkillCategory.Medical, PrimaryAttribute = "INT",
            RequiresPostUseConcentration = true, PostUseConcentrationRounds = 2
        });
        var brigand = await FetchAsync(s.Brigand);
        await brigand.Skills.AddSkillAsync("First-Aid", Services!.GetRequiredService<IDataPortal<Reference.SkillList>>(),
            Services!.GetRequiredService<IChildDataPortal<SkillEdit>>());
        _ = await brigand.SaveAsync();
    }

    [TestMethod]
    public async Task Treat_GmApprovesSelfTreatment_RollsChargesAndStartsTreating()
    {
        var s = await SetupAsync();
        await TeachBrigandFirstAidAsync(s);
        _dice.Queue4dFPlusResults(20);

        var treat = s.Actions.TreatAsync(s.TableId, s.Brigand, s.Brigand, null, ActionCostType.OneAPOneFat, 0, 0);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Medical, proposal.Kind);
        StringAssert.Contains(proposal.Summary, "Brigand treats itself with First-Aid");
        s.Queue.Approve(proposal.Id);
        var result = await treat;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.IsTrue(result.Check!.Succeeded);
        Assert.IsTrue(result.Check.StartedConcentration);
        Assert.AreEqual(2, result.Check.ConcentrationRounds);
        Assert.IsTrue(result.Check.Healing > 0);
        var brigand = await FetchAsync(s.Brigand);
        Assert.AreEqual("Treating: Brigand", brigand.GetConcentrationEffect()?.Name);
        Assert.AreEqual(5, brigand.ActionPoints.Available, "Treatment is an action: 1 AP + 1 FAT");
    }

    [TestMethod]
    public async Task Treat_AnotherCharacter_StartsTreatingThem()
    {
        var s = await SetupAsync();
        await TeachBrigandFirstAidAsync(s);
        _dice.Queue4dFPlusResults(20);

        var treat = s.Actions.TreatAsync(s.TableId, s.Brigand, s.Guard, "first-aid", ActionCostType.TwoAP, 0, 0);
        var proposal = await WaitForProposalAsync(s);
        StringAssert.Contains(proposal.Summary, "Brigand treats Guard with First-Aid");
        s.Queue.Approve(proposal.Id);
        var result = await treat;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.IsTrue(result.Check!.StartedConcentration);
        StringAssert.Contains(result.Message, "treatment of Guard");
        Assert.AreEqual("Treating: Guard", (await FetchAsync(s.Brigand)).GetConcentrationEffect()?.Name);
    }

    [TestMethod]
    [DataRow(false, null, "no medical skill", DisplayName = "No medical skill")]
    [DataRow(true, "Swords", "isn't a medical skill", DisplayName = "Not a medical skill")]
    [DataRow(true, "Surgery", "no skill \"Surgery\". Its medical skills: First-Aid", DisplayName = "Unknown skill")]
    public async Task Treat_CannotTreat_RefusedBeforeTheGmSeesIt(bool knowsFirstAid, string? skill, string reason)
    {
        var s = await SetupAsync();
        if (knowsFirstAid)
            await TeachBrigandFirstAidAsync(s);
        s.Actions.DecisionTimeout = TimeSpan.FromSeconds(2); // a proposal that got through fails the test, not hangs it

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.TreatAsync(s.TableId, s.Brigand, s.Brigand, skill, ActionCostType.OneAPOneFat, 0, 0));

        StringAssert.Contains(ex.Message, reason);
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count);
    }

    [TestMethod]
    public async Task Treat_PatientNotAtTheTable_Refused()
    {
        var s = await SetupAsync();
        await TeachBrigandFirstAidAsync(s);
        s.Actions.DecisionTimeout = TimeSpan.FromSeconds(2);

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.TreatAsync(s.TableId, s.Brigand, 98765, null, ActionCostType.OneAPOneFat, 0, 0));

        StringAssert.Contains(ex.Message, "isn't at your table");
    }

    #endregion

    #region Rest, reload and unload

    // New characters roll their attributes, so FAT's base value is 7 to 23: at 5 the Brigand has FAT to recover
    private async Task TireBrigandAsync(Scenario s)
    {
        var brigand = await FetchAsync(s.Brigand);
        brigand.Fatigue.Value = 5;
        _ = await brigand.SaveAsync();
    }

    [TestMethod]
    public async Task Rest_GmApproves_StartsTheRestAndHoldsTheRound()
    {
        var s = await SetupAsync();
        await TireBrigandAsync(s);

        var rest = s.Actions.RestAsync(s.TableId, s.Brigand, 2);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Rest, proposal.Kind);
        StringAssert.Contains(proposal.Summary, "Brigand rests with 2 AP");
        s.Queue.Approve(proposal.Id);
        var result = await rest;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var brigand = await FetchAsync(s.Brigand);
        // 1 FAT per AP rested comes when the rest (a full-round action, saved) completes at the end of the round
        Assert.AreEqual(0, brigand.Fatigue.PendingHealing);
        Assert.AreEqual(2, FullRoundActions.Current(brigand)?.Payload.RestPoints);
        Assert.AreEqual(0, brigand.ActionPoints.Available, "The round's other AP is held");
        Assert.AreEqual(4, brigand.ActionPoints.Locked);
        Assert.AreEqual(5, brigand.Fatigue.Value, "Nothing is paid");
    }

    [TestMethod]
    public async Task Rest_AlreadyActed_RefusedBeforeTheGmSeesIt()
    {
        var s = await SetupAsync();
        await TireBrigandAsync(s);
        var brigand = await FetchAsync(s.Brigand);
        brigand.ActionPoints.PayAction(ActionCost.For(ActionCostType.OneAPOneFat));
        brigand = await brigand.SaveAsync();

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(() => s.Actions.RestAsync(s.TableId, s.Brigand, 1));

        StringAssert.Contains(ex.Message, "already acted");
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count);
    }

    /// <summary>
    /// Gives the Brigand an equipped 9mm pistol (magazine-fed, 15 rounds, <paramref name="loaded"/>
    /// loaded) or revolver (loose rounds, 6), a 15-round magazine with <paramref name="magazineRounds"/>
    /// and a stack of <paramref name="looseRounds"/> loose 9mm rounds (none when 0).
    /// <paramref name="pistolTakesLoose"/>: the pistol takes loose rounds as well as magazines.
    /// </summary>
    private async Task<(Guid Weapon, Guid Magazine, Guid? Loose)> ArmBrigandAsync(Scenario s, bool revolver, int loaded,
        int magazineRounds, int looseRounds, bool pistolTakesLoose = false)
    {
        var templates = Services!.GetRequiredService<IItemTemplateDal>();
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        var gun = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = revolver ? "Revolver" : "Pistol", ItemType = ItemType.Weapon, WeaponType = WeaponType.Pistol,
            EquipmentSlot = EquipmentSlot.OffHand, RelatedSkill = "Pistols", DamageClass = 2, DamageType = "Piercing",
            IsActive = true,
            CustomProperties = revolver
                ? "{\"isRangedWeapon\":true,\"ammoType\":\"9mm\",\"capacity\":6,\"reloadType\":\"SingleRound\",\"acceptsLooseAmmo\":true}"
                : "{\"isRangedWeapon\":true,\"ammoType\":\"9mm\",\"capacity\":15,\"reloadType\":\"Magazine\"" +
                  (pistolTakesLoose ? ",\"acceptsLooseAmmo\":true}" : "}")
        });
        var magTemplate = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "9mm magazine", ItemType = ItemType.AmmoContainer, IsActive = true,
            CustomProperties = "{\"ammoType\":\"9mm\",\"capacity\":15}"
        });
        var roundsTemplate = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "9mm rounds", ItemType = ItemType.Ammunition, IsStackable = true, MaxStackSize = 100, IsActive = true,
            CustomProperties = "{\"isAmmunition\":true,\"ammoType\":\"9mm\"}"
        });

        var weapon = await itemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = gun.Id, OwnerCharacterId = s.Brigand, StackSize = 1,
            CustomProperties = WeaponAmmoState.MergeIntoCustomProperties(null,
                new WeaponAmmoState { LoadedAmmo = loaded, LoadedAmmoType = loaded > 0 ? "9mm" : null })
        });
        await itemDal.EquipItemAsync(weapon.Id, [EquipmentSlot.OffHand]);
        var magazine = await itemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = magTemplate.Id, OwnerCharacterId = s.Brigand, StackSize = 1,
            CustomProperties = AmmoContainerState.MergeIntoCustomProperties(null,
                new AmmoContainerState { LoadedAmmo = magazineRounds, AmmoType = "9mm" })
        });
        Guid? loose = null;
        if (looseRounds > 0)
            loose = (await itemDal.AddItemAsync(new CharacterItem
            {
                Id = Guid.NewGuid(), ItemTemplateId = roundsTemplate.Id, OwnerCharacterId = s.Brigand, StackSize = looseRounds
            })).Id;
        return (weapon.Id, magazine.Id, loose);
    }

    [TestMethod]
    public async Task GetAmmo_PistolAndMagazine_ListsWhatFits()
    {
        var s = await SetupAsync();
        await ArmBrigandAsync(s, revolver: false, loaded: 3, magazineRounds: 15, looseRounds: 20);

        var ammo = await s.Actions.GetAmmoAsync(s.TableId, s.Brigand);

        var pistol = ammo.Single();
        Assert.AreEqual("Pistol", pistol.Weapon);
        Assert.AreEqual(3, pistol.Loaded);
        Assert.AreEqual(15, pistol.Capacity);
        var fit = pistol.Fits.Single(); // loose rounds don't fit a magazine-fed pistol
        Assert.IsTrue(fit.IsMagazine);
        Assert.AreEqual(12, fit.ReloadLoads);
        Assert.AreEqual(0, fit.ConcentrationRounds);
    }

    [TestMethod]
    public async Task Reload_Magazine_LoadsAtOnceAndCharges()
    {
        var s = await SetupAsync();
        var (weapon, magazine, _) = await ArmBrigandAsync(s, revolver: false, loaded: 3, magazineRounds: 15, looseRounds: 0);

        var reload = s.Actions.ReloadAsync(s.TableId, s.Brigand, null, null, ActionCostType.OneAPOneFat);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Reload, proposal.Kind);
        StringAssert.Contains(proposal.Summary, "reloads Pistol with 12 round(s) from 9mm magazine");
        s.Queue.Approve(proposal.Id);
        var result = await reload;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        var weaponState = WeaponAmmoState.FromJson((await itemDal.GetItemAsync(weapon))!.CustomProperties);
        Assert.AreEqual(15, weaponState.LoadedAmmo);
        Assert.AreEqual(magazine, weaponState.LoadedMagazineId);
        Assert.AreEqual(3, AmmoContainerState.FromJson((await itemDal.GetItemAsync(magazine))!.CustomProperties).LoadedAmmo);
        var brigand = await FetchAsync(s.Brigand);
        Assert.AreEqual(5, brigand.ActionPoints.Available, "A reload is an action: 1 AP + 1 FAT");
        Assert.AreEqual(9, brigand.Fatigue.Value);
    }

    [TestMethod]
    [DataRow(true, DisplayName = "From a quiver, which stays with the character")]
    [DataRow(false, DisplayName = "A loose arrow")]
    public async Task Reload_Bow_NocksOneArrow(bool quiver)
    {
        var s = await SetupAsync();
        var templates = Services!.GetRequiredService<IItemTemplateDal>();
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        var bow = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Long bow", ItemType = ItemType.Weapon, WeaponType = WeaponType.Bow, EquipmentSlot = EquipmentSlot.OffHand,
            DamageClass = 1, DamageType = "Projectile", IsActive = true,
            CustomProperties = new RangedWeaponProperties
            {
                IsRangedWeapon = true, RangedSkill = "Bows", AmmoType = "Arrow", Capacity = 1, ReloadType = "SingleRound", AcceptsLooseAmmo = true
            }.ToJson()
        });
        var ammo = await templates.SaveTemplateAsync(quiver
            ? new ItemTemplate
            {
                Name = "Arrow quiver", ItemType = ItemType.AmmoContainer, IsActive = true,
                CustomProperties = new AmmoContainerProperties { AmmoType = "Arrow", Capacity = 12, ContainerType = "Quiver" }.ToJson()
            }
            : new ItemTemplate
            {
                Name = "Arrow", ItemType = ItemType.Ammunition, IsStackable = true, MaxStackSize = 20, IsActive = true,
                CustomProperties = new AmmunitionProperties { IsAmmunition = true, AmmoType = "Arrow" }.ToJson()
            });
        var bowItem = await itemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = bow.Id, OwnerCharacterId = s.Brigand, StackSize = 1
        });
        await itemDal.EquipItemAsync(bowItem.Id, [EquipmentSlot.OffHand]);
        var ammoItem = await itemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = ammo.Id, OwnerCharacterId = s.Brigand, StackSize = quiver ? 1 : 12,
            CustomProperties = quiver
                ? AmmoContainerState.MergeIntoCustomProperties(null, new AmmoContainerState { LoadedAmmo = 12, AmmoType = "Arrow" })
                : null
        });

        var reload = s.Actions.ReloadAsync(s.TableId, s.Brigand, null, null, ActionCostType.OneAPOneFat);
        s.Queue.Approve((await WaitForProposalAsync(s)).Id);
        var result = await reload;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var state = WeaponAmmoState.FromJson((await itemDal.GetItemAsync(bowItem.Id)).CustomProperties);
        Assert.AreEqual(1, state.LoadedAmmo);
        Assert.AreEqual("Arrow", state.LoadedAmmoType, "A shot reads the round's modifiers by the type loaded");
        Assert.IsNull(state.LoadedMagazineId, "Nothing is in the bow but the arrow");
        var left = await itemDal.GetItemAsync(ammoItem.Id);
        Assert.AreEqual(11, quiver ? AmmoContainerState.FromJson(left.CustomProperties).LoadedAmmo : left.StackSize);
    }

    [TestMethod]
    public async Task Reload_NoAmmoNamed_PrefersAMagazineOverMoreLooseRounds()
    {
        var s = await SetupAsync();
        await ArmBrigandAsync(s, revolver: false, loaded: 0, magazineRounds: 10, looseRounds: 30, pistolTakesLoose: true);

        var reload = s.Actions.ReloadAsync(s.TableId, s.Brigand, null, null, ActionCostType.OneAPOneFat);
        var proposal = await WaitForProposalAsync(s);
        s.Queue.Reject(proposal.Id);
        await reload;

        StringAssert.Contains(proposal.Summary, "with 10 round(s) from 9mm magazine", "A magazine swap is immediate");
    }

    /// <summary>
    /// Stows the Brigand's item in containers nested outermost first (name, retrieval AP each).
    /// </summary>
    private async Task StowAsync(Scenario s, Guid itemId, params (string Name, int RetrievalAP)[] containers)
    {
        var templates = Services!.GetRequiredService<IItemTemplateDal>();
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        Guid? parent = null;
        foreach (var (name, retrievalAP) in containers)
        {
            var template = await templates.SaveTemplateAsync(new ItemTemplate
            {
                Name = name, ItemType = ItemType.Container, IsContainer = true, IsActive = true,
                ContainerRetrievalAP = retrievalAP
            });
            var bag = await itemDal.AddItemAsync(new CharacterItem
            {
                Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = s.Brigand, StackSize = 1
            });
            if (parent is { } outer)
                await itemDal.MoveToContainerAsync(bag.Id, outer);
            parent = bag.Id;
        }
        await itemDal.MoveToContainerAsync(itemId, parent);
    }

    [TestMethod]
    public async Task GetAmmo_MagazineInAPouchInABackpack_SaysWhereAndTheAddedUpRetrievalAP()
    {
        var s = await SetupAsync();
        var (_, magazine, _) = await ArmBrigandAsync(s, revolver: false, loaded: 3, magazineRounds: 15, looseRounds: 0);
        await StowAsync(s, magazine, ("Backpack", 1), ("Pouch", 1));

        var fit = (await s.Actions.GetAmmoAsync(s.TableId, s.Brigand)).Single().Fits.Single();

        Assert.AreEqual("Backpack › Pouch", fit.StowedIn);
        Assert.AreEqual(2, fit.RetrievalAP, "Each container's retrieval AP adds up");
    }

    [TestMethod]
    public async Task Reload_MagazineInABackpack_PaysTheRetrievalAP()
    {
        var s = await SetupAsync();
        var (weapon, magazine, _) = await ArmBrigandAsync(s, revolver: false, loaded: 3, magazineRounds: 15, looseRounds: 0);
        await StowAsync(s, magazine, ("Backpack", 1));

        var reload = s.Actions.ReloadAsync(s.TableId, s.Brigand, null, null, ActionCostType.OneAPOneFat);
        var proposal = await WaitForProposalAsync(s);
        s.Queue.Approve(proposal.Id);
        var result = await reload;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        StringAssert.Contains(result.Message, "9mm magazine (from Backpack)");
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        Assert.AreEqual(15, WeaponAmmoState.FromJson((await itemDal.GetItemAsync(weapon))!.CustomProperties).LoadedAmmo,
            "A stowed magazine is used for the reload");
        Assert.IsNull((await itemDal.GetItemAsync(magazine)).ContainerItemId, "Swapped in: it's out of the backpack");
        var brigand = await FetchAsync(s.Brigand);
        Assert.AreEqual(4, brigand.ActionPoints.Available, "1 AP + 1 FAT, and 1 AP to get it out of the backpack");
        Assert.AreEqual(9, brigand.Fatigue.Value);
    }

    [TestMethod]
    public async Task Reload_MagazineInABelt_CostsNoMore()
    {
        var s = await SetupAsync();
        var (_, magazine, _) = await ArmBrigandAsync(s, revolver: false, loaded: 3, magazineRounds: 15, looseRounds: 0);
        await StowAsync(s, magazine, ("Magazine belt", 0));

        var reload = s.Actions.ReloadAsync(s.TableId, s.Brigand, null, null, ActionCostType.OneAPOneFat);
        s.Queue.Approve((await WaitForProposalAsync(s)).Id);
        var result = await reload;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.AreEqual(5, (await FetchAsync(s.Brigand)).ActionPoints.Available, "Within reach: just the action");
    }

    [TestMethod]
    public async Task Reload_StowedMagazineWithoutTheAPToGetItOut_RefusedBeforeTheGmSeesIt()
    {
        var s = await SetupAsync();
        var (_, magazine, _) = await ArmBrigandAsync(s, revolver: false, loaded: 3, magazineRounds: 15, looseRounds: 0);
        await StowAsync(s, magazine, ("Backpack", 2));
        var brigand = await FetchAsync(s.Brigand);
        brigand.ActionPoints.Available = 2;
        brigand = await brigand.SaveAsync();
        s.Actions.DecisionTimeout = TimeSpan.FromSeconds(2);

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.ReloadAsync(s.TableId, s.Brigand, null, null, ActionCostType.OneAPOneFat));

        StringAssert.Contains(ex.Message, "including 2 AP to get 9mm magazine out of Backpack");
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count);
    }

    [TestMethod]
    public async Task Reload_NoAmmoNamed_OfMagazinesThatLoadAsMuchPrefersTheOneWithinReach()
    {
        var s = await SetupAsync();
        var (_, stowed, _) = await ArmBrigandAsync(s, revolver: false, loaded: 0, magazineRounds: 15, looseRounds: 0);
        await StowAsync(s, stowed, ("Backpack", 1));
        // A second, less full magazine at hand
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        var stowedItem = await itemDal.GetItemAsync(stowed);
        var atHand = await itemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = stowedItem.ItemTemplateId, OwnerCharacterId = s.Brigand, StackSize = 1,
            CustomName = "Belt magazine",
            CustomProperties = AmmoContainerState.MergeIntoCustomProperties(null,
                new AmmoContainerState { LoadedAmmo = 15, AmmoType = "9mm" })
        });

        var reload = s.Actions.ReloadAsync(s.TableId, s.Brigand, null, null, ActionCostType.OneAPOneFat);
        var proposal = await WaitForProposalAsync(s);
        s.Queue.Reject(proposal.Id);
        await reload;

        StringAssert.Contains(proposal.Summary, "from Belt magazine", "Both fill the pistol: the one that costs nothing to get out");
    }

    [TestMethod]
    public async Task Reload_NoAmmoNamed_AFullStowedMagazineBeatsANearlyEmptyOneAtHand()
    {
        var s = await SetupAsync();
        var (_, stowed, _) = await ArmBrigandAsync(s, revolver: false, loaded: 0, magazineRounds: 15, looseRounds: 0);
        await StowAsync(s, stowed, ("Backpack", 1));
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        var stowedItem = await itemDal.GetItemAsync(stowed);
        await itemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = stowedItem.ItemTemplateId, OwnerCharacterId = s.Brigand, StackSize = 1,
            CustomName = "Belt magazine",
            CustomProperties = AmmoContainerState.MergeIntoCustomProperties(null,
                new AmmoContainerState { LoadedAmmo = 1, AmmoType = "9mm" })
        });

        var reload = s.Actions.ReloadAsync(s.TableId, s.Brigand, null, null, ActionCostType.OneAPOneFat);
        var proposal = await WaitForProposalAsync(s);
        s.Queue.Reject(proposal.Id);
        await reload;

        StringAssert.Contains(proposal.Summary, "with 15 round(s) from 9mm magazine", "1 AP more for 15 rounds instead of 1");
    }

    [TestMethod]
    public async Task Reload_LooseRounds_StartsConcentrationWithoutMovingAmmo()
    {
        var s = await SetupAsync();
        var (weapon, _, loose) = await ArmBrigandAsync(s, revolver: true, loaded: 1, magazineRounds: 0, looseRounds: 20);

        var reload = s.Actions.ReloadAsync(s.TableId, s.Brigand, "revolver", "9mm rounds", ActionCostType.TwoAP);
        var proposal = await WaitForProposalAsync(s);
        StringAssert.Contains(proposal.Summary, "5 round(s)");
        StringAssert.Contains(proposal.Summary, "2 round(s) of concentration");
        s.Queue.Approve(proposal.Id);
        var result = await reload;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var brigand = await FetchAsync(s.Brigand);
        var concentration = brigand.GetConcentrationEffect();
        Assert.IsNotNull(concentration);
        Assert.AreEqual("Reloading Revolver", concentration.Name);
        Assert.AreEqual(4, brigand.ActionPoints.Available, "2 AP");
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        Assert.AreEqual(1, WeaponAmmoState.FromJson((await itemDal.GetItemAsync(weapon))!.CustomProperties).LoadedAmmo,
            "The rounds move when the concentration completes");
        Assert.AreEqual(20, (await itemDal.GetItemAsync(loose!.Value))!.StackSize);
    }

    [TestMethod]
    [DataRow(15, 15, "already full", DisplayName = "Weapon full")]
    [DataRow(3, 0, "no ammo that fits", DisplayName = "Empty magazine")]
    public async Task Reload_CannotReload_RefusedBeforeTheGmSeesIt(int loaded, int magazineRounds, string reason)
    {
        var s = await SetupAsync();
        await ArmBrigandAsync(s, revolver: false, loaded, magazineRounds, looseRounds: 0);

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.ReloadAsync(s.TableId, s.Brigand, null, null, ActionCostType.OneAPOneFat));

        StringAssert.Contains(ex.Message, reason);
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count);
    }

    [TestMethod]
    public async Task Reload_UnknownWeapon_ListsTheRangedWeapons()
    {
        var s = await SetupAsync();
        await ArmBrigandAsync(s, revolver: false, loaded: 3, magazineRounds: 15, looseRounds: 0);

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.ReloadAsync(s.TableId, s.Brigand, "Arming sword", null, ActionCostType.OneAPOneFat));

        StringAssert.Contains(ex.Message, "no ranged weapon \"Arming sword\": Pistol");
    }

    [TestMethod]
    public async Task Reload_MagazineEmptiedBeforeApproval_FailedAndNotCharged()
    {
        var s = await SetupAsync();
        var (weapon, magazine, _) = await ArmBrigandAsync(s, revolver: false, loaded: 3, magazineRounds: 15, looseRounds: 0);
        var reload = s.Actions.ReloadAsync(s.TableId, s.Brigand, null, null, ActionCostType.OneAPOneFat);
        var proposal = await WaitForProposalAsync(s);

        // Meanwhile the magazine is emptied
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        var mag = (await itemDal.GetItemAsync(magazine))!;
        mag.CustomProperties = AmmoContainerState.MergeIntoCustomProperties(mag.CustomProperties,
            new AmmoContainerState { LoadedAmmo = 0, AmmoType = "9mm" });
        await itemDal.UpdateItemAsync(mag);
        s.Queue.Approve(proposal.Id);
        var result = await reload;

        Assert.AreEqual("Failed", result.Outcome, result.Message);
        Assert.AreEqual(6, (await FetchAsync(s.Brigand)).ActionPoints.Available);
        Assert.AreEqual(3, WeaponAmmoState.FromJson((await itemDal.GetItemAsync(weapon))!.CustomProperties).LoadedAmmo);
    }

    [TestMethod]
    public async Task Unload_OneRound_TakesItOutIntoLooseAmmo()
    {
        var s = await SetupAsync();
        var (weapon, _, loose) = await ArmBrigandAsync(s, revolver: true, loaded: 4, magazineRounds: 0, looseRounds: 10);

        var unload = s.Actions.UnloadAsync(s.TableId, s.Brigand, null, 1, ActionCostType.OneAPOneFat);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Unload, proposal.Kind);
        s.Queue.Approve(proposal.Id);
        var result = await unload;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        Assert.AreEqual(3, WeaponAmmoState.FromJson((await itemDal.GetItemAsync(weapon))!.CustomProperties).LoadedAmmo);
        Assert.AreEqual(11, (await itemDal.GetItemAsync(loose!.Value))!.StackSize);
        Assert.AreEqual(5, (await FetchAsync(s.Brigand)).ActionPoints.Available);
    }

    [TestMethod]
    public async Task Unload_WeaponWithoutLoadedAmmoType_ReturnsTheRoundAsTheTypeItTakes()
    {
        var s = await SetupAsync();
        var (weapon, _, loose) = await ArmBrigandAsync(s, revolver: true, loaded: 4, magazineRounds: 0, looseRounds: 10);
        // Older data: the weapon's loaded rounds have no recorded type
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        var stored = await itemDal.GetItemAsync(weapon);
        stored.CustomProperties = "{\"loadedAmmo\":4}";
        await itemDal.UpdateItemAsync(stored);

        var unload = s.Actions.UnloadAsync(s.TableId, s.Brigand, null, 1, ActionCostType.OneAPOneFat);
        s.Queue.Approve((await WaitForProposalAsync(s)).Id);
        var result = await unload;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.AreEqual(11, (await itemDal.GetItemAsync(loose!.Value)).StackSize, "The round goes back into the 9mm stack");
    }

    [TestMethod]
    public async Task Unload_NoLooseAmmoItemForItsType_RefusedBeforeTheGmSeesIt()
    {
        var s = await SetupAsync();
        var (weapon, _, _) = await ArmBrigandAsync(s, revolver: true, loaded: 4, magazineRounds: 0, looseRounds: 0);
        // Rounds of a type with no loose-ammo item anywhere: one taken out would vanish
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        var stored = await itemDal.GetItemAsync(weapon);
        stored.CustomProperties = "{\"loadedAmmo\":4,\"loadedAmmoType\":\"Plasma\"}";
        await itemDal.UpdateItemAsync(stored);
        s.Actions.DecisionTimeout = TimeSpan.FromSeconds(2); // a proposal that got through fails the test, not hangs it

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.UnloadAsync(s.TableId, s.Brigand, null, 1, ActionCostType.OneAPOneFat));

        StringAssert.Contains(ex.Message, "no loose Plasma");
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count);
    }

    // The Play page's weapon and ammo lists, as it loaded them
    private async Task<(CharacterEdit Npc, RangedWeaponInfo Weapon, AmmoSourceInfo Magazine, WeaponReloadService Service)>
        LoadPlayPageAmmoAsync(Scenario s, Guid magazine)
    {
        var npc = await FetchAsync(s.Brigand);
        var options = await AttackOptions.ForCharacterAsync(npc, Services!.GetRequiredService<ICharacterItemDal>(),
            Services!.GetRequiredService<IItemTemplateDal>(), Services!.GetRequiredService<ISkillDal>());
        var service = Services!.GetRequiredService<WeaponReloadService>();
        var sources = await service.GetAmmoSourcesAsync(npc.Id, options.RangedWeapons.Select(w => w.ItemId));
        return (npc, options.RangedWeapons.Single(), sources.Single(x => x.ItemId == magazine), service);
    }

    [TestMethod]
    public async Task WeaponReloadService_Reload_PlansFromStoredCountsAndMovesOnlyWhenAsked()
    {
        var s = await SetupAsync();
        var (weapon, magazine, _) = await ArmBrigandAsync(s, revolver: false, loaded: 3, magazineRounds: 15, looseRounds: 0);
        var (npc, gun, mag, service) = await LoadPlayPageAmmoAsync(s, magazine);
        // Meanwhile the weapon was loaded to 14 elsewhere: the screen still says 3
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        var stored = await itemDal.GetItemAsync(weapon);
        stored.CustomProperties = WeaponAmmoState.MergeIntoCustomProperties(stored.CustomProperties,
            new WeaponAmmoState { LoadedAmmo = 14, LoadedAmmoType = "9mm" });
        await itemDal.UpdateItemAsync(stored);

        var outcome = await service.ReloadAsync(npc, gun, mag, ActionCost.For(ActionCostType.OneAPOneFat), inCombat: true);

        Assert.AreEqual(1, outcome.Rounds, "Planned from the stored 14, not the screen's 3");
        Assert.AreEqual(14, WeaponAmmoState.FromJson((await itemDal.GetItemAsync(weapon)).CustomProperties).LoadedAmmo,
            "Nothing moves until the payment is saved");
        Assert.AreEqual(15, AmmoContainerState.FromJson((await itemDal.GetItemAsync(magazine)).CustomProperties).LoadedAmmo);

        await service.MoveAmmoAsync(npc, outcome);

        Assert.AreEqual(15, WeaponAmmoState.FromJson((await itemDal.GetItemAsync(weapon)).CustomProperties).LoadedAmmo);
        Assert.AreEqual(14, AmmoContainerState.FromJson((await itemDal.GetItemAsync(magazine)).CustomProperties).LoadedAmmo);
        Assert.AreEqual(15, gun.LoadedAmmo, "The screen's lists show what was saved");
        Assert.AreEqual(14, mag.CurrentAmmo);
    }

    [TestMethod]
    public async Task Unload_AllRounds_StartsConcentration()
    {
        var s = await SetupAsync();
        await ArmBrigandAsync(s, revolver: true, loaded: 4, magazineRounds: 0, looseRounds: 0);

        var unload = s.Actions.UnloadAsync(s.TableId, s.Brigand, "Revolver", null, ActionCostType.OneAPOneFat);
        var proposal = await WaitForProposalAsync(s);
        StringAssert.Contains(proposal.Summary, "unloads 4 round(s) from Revolver");
        s.Queue.Approve(proposal.Id);
        var result = await unload;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.AreEqual("Unloading Revolver", (await FetchAsync(s.Brigand)).GetConcentrationEffect()?.Name);
    }

    [TestMethod]
    public async Task Reload_OutOfCombat_FreeProposalAndCostsNothing()
    {
        var s = await SetupAsync(inCombat: false);
        var (weapon, magazine, _) = await ArmBrigandAsync(s, revolver: false, loaded: 3, magazineRounds: 15, looseRounds: 0);

        var reload = s.Actions.ReloadAsync(s.TableId, s.Brigand, null, null, ActionCostType.OneAPOneFat);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Reload, proposal.Kind);
        StringAssert.Contains(proposal.Summary, "reloads Pistol with 12 round(s) from 9mm magazine");
        StringAssert.Contains(proposal.Summary, "free out of combat");
        s.Queue.Approve(proposal.Id);
        var result = await reload;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        Assert.AreEqual(15, WeaponAmmoState.FromJson((await itemDal.GetItemAsync(weapon))!.CustomProperties).LoadedAmmo);
        Assert.AreEqual(3, AmmoContainerState.FromJson((await itemDal.GetItemAsync(magazine))!.CustomProperties).LoadedAmmo);
        var brigand = await FetchAsync(s.Brigand);
        Assert.AreEqual(6, brigand.ActionPoints.Available, "Out of combat, reloading costs no AP");
        Assert.AreEqual(10, brigand.Fatigue.Value, "Out of combat, reloading costs no FAT");
        Assert.AreEqual(0, brigand.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    public async Task Reload_OutOfCombat_StowedSourceCostsNoRetrievalAP()
    {
        var s = await SetupAsync(inCombat: false);
        var (weapon, magazine, _) = await ArmBrigandAsync(s, revolver: false, loaded: 3, magazineRounds: 15, looseRounds: 0);
        await StowAsync(s, magazine, ("Backpack", 2));

        var reload = s.Actions.ReloadAsync(s.TableId, s.Brigand, null, null, ActionCostType.OneAPOneFat);
        var proposal = await WaitForProposalAsync(s);
        StringAssert.Contains(proposal.Summary, "free out of combat");
        s.Queue.Approve(proposal.Id);
        var result = await reload;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        Assert.AreEqual(15, WeaponAmmoState.FromJson((await itemDal.GetItemAsync(weapon))!.CustomProperties).LoadedAmmo);
        Assert.AreEqual(6, (await FetchAsync(s.Brigand)).ActionPoints.Available,
            "Out of combat the reload costs nothing, the AP to get the magazine out included");
    }

    [TestMethod]
    public async Task Reload_OutOfCombat_ACharacterThatCannotActIsRefused()
    {
        var s = await SetupAsync(inCombat: false);
        var (weapon, magazine, _) = await ArmBrigandAsync(s, revolver: false, loaded: 3, magazineRounds: 15, looseRounds: 0);
        // Out at FAT 0 the character can't act ("has no FAT left"). The can't-act check applies in and
        // out of combat (finding 2), so the free out-of-combat reload is refused too - only the
        // AP/FAT payment check is skipped out of combat, not the character's ability to act
        var brigand = await FetchAsync(s.Brigand);
        brigand.Fatigue.Value = 0;
        brigand = await brigand.SaveAsync();

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.ReloadAsync(s.TableId, s.Brigand, null, null, ActionCostType.OneAPOneFat));

        StringAssert.Contains(ex.Message, "can't reload");
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count, "the GM never sees a proposal");
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        Assert.AreEqual(3, WeaponAmmoState.FromJson((await itemDal.GetItemAsync(weapon))!.CustomProperties).LoadedAmmo,
            "nothing was loaded");
    }

    [TestMethod]
    public async Task Unload_OutOfCombat_FreeProposalAndCostsNothing()
    {
        var s = await SetupAsync(inCombat: false);
        var (weapon, _, loose) = await ArmBrigandAsync(s, revolver: true, loaded: 4, magazineRounds: 0, looseRounds: 10);

        var unload = s.Actions.UnloadAsync(s.TableId, s.Brigand, null, 1, ActionCostType.OneAPOneFat);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Unload, proposal.Kind);
        StringAssert.Contains(proposal.Summary, "unloads 1 round(s) from Revolver");
        StringAssert.Contains(proposal.Summary, "free out of combat");
        s.Queue.Approve(proposal.Id);
        var result = await unload;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        Assert.AreEqual(3, WeaponAmmoState.FromJson((await itemDal.GetItemAsync(weapon))!.CustomProperties).LoadedAmmo);
        Assert.AreEqual(11, (await itemDal.GetItemAsync(loose!.Value))!.StackSize);
        var brigand = await FetchAsync(s.Brigand);
        Assert.AreEqual(6, brigand.ActionPoints.Available, "Out of combat, unloading costs no AP");
        Assert.AreEqual(10, brigand.Fatigue.Value, "Out of combat, unloading costs no FAT");
    }

    [TestMethod]
    public async Task Reload_OutOfCombat_LooseRoundsCompleteWithoutAP()
    {
        var s = await SetupAsync(inCombat: false);
        var (weapon, _, loose) = await ArmBrigandAsync(s, revolver: true, loaded: 1, magazineRounds: 0, looseRounds: 20);

        var reload = s.Actions.ReloadAsync(s.TableId, s.Brigand, "revolver", "9mm rounds", ActionCostType.OneAPOneFat);
        var proposal = await WaitForProposalAsync(s);
        StringAssert.Contains(proposal.Summary, "free out of combat");
        StringAssert.Contains(proposal.Summary, "2 round(s) of concentration");
        s.Queue.Approve(proposal.Id);
        var result = await reload;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var brigand = await FetchAsync(s.Brigand);
        Assert.AreEqual(6, brigand.ActionPoints.Available, "No AP paid to start the load");
        Assert.AreEqual(10, brigand.Fatigue.Value, "No FAT paid to start the load");
        Assert.AreEqual("Reloading Revolver", brigand.GetConcentrationEffect()?.Name);
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        Assert.AreEqual(1, WeaponAmmoState.FromJson((await itemDal.GetItemAsync(weapon))!.CustomProperties).LoadedAmmo,
            "The rounds move when the concentration completes");

        // The load still takes the game time it takes (3 rounds per game round), and completes
        // without AP: the rounds move, and no action was taken for them
        SignIn(42, GameMechanics.Player.Roles.Administrator, GameMechanics.Player.Roles.GameMaster);
        var time = Services!.GetRequiredService<GameMechanics.Time.TableTimeService>();
        var advanced = await time.AdvanceRoundsAsync(s.TableId, 2);
        Assert.IsNotNull(advanced.Advancement);
        Assert.AreEqual(0, advanced.Advancement!.Errors.Count, string.Join("; ", advanced.Advancement.Errors));

        Assert.AreEqual(6, WeaponAmmoState.FromJson((await itemDal.GetItemAsync(weapon))!.CustomProperties).LoadedAmmo,
            "The 5 remaining rounds loaded over the 2 rounds");
        Assert.AreEqual(15, (await itemDal.GetItemAsync(loose!.Value))!.StackSize);
        var after = await FetchAsync(s.Brigand);
        Assert.AreEqual(0, after.ActionPoints.ActionsTakenThisRound, "The load cost no action");
        Assert.AreEqual(0, after.ActionPoints.Spent);
        Assert.IsNull(after.GetConcentrationEffect(), "The load completed");
    }

    // The Play page's reload and unload, out of combat: the same service the screens run, with the
    // table's combat state (Rocky 2026-12-22: loading and unloading cost nothing out of combat)
    [TestMethod]
    public async Task WeaponReloadService_OutOfCombat_ReloadAndUnloadCostNothing()
    {
        var s = await SetupAsync(inCombat: false);
        var (_, magazine, _) = await ArmBrigandAsync(s, revolver: false, loaded: 3, magazineRounds: 15, looseRounds: 0);
        var (npc, gun, mag, service) = await LoadPlayPageAmmoAsync(s, magazine);

        var outcome = await service.ReloadAsync(npc, gun, mag, ActionCost.For(ActionCostType.OneAPOneFat), inCombat: false);
        await service.MoveAmmoAsync(npc, outcome);

        Assert.AreEqual(15, gun.LoadedAmmo);
        Assert.AreEqual(6, npc.ActionPoints.Available, "Out of combat, reloading costs no AP");
        Assert.AreEqual(10, npc.Fatigue.Value, "Out of combat, reloading costs no FAT");
        Assert.IsNull(outcome.ConcentrationNote, "It ended no concentration: it isn't an action");

        var unloaded = await service.UnloadAsync(npc, gun, 1, ActionCost.For(ActionCostType.OneAPOneFat), inCombat: false);
        await service.MoveAmmoAsync(npc, unloaded);

        Assert.AreEqual(14, gun.LoadedAmmo);
        Assert.AreEqual(6, npc.ActionPoints.Available, "Out of combat, unloading costs no AP");
        Assert.AreEqual(10, npc.Fatigue.Value, "Out of combat, unloading costs no FAT");
    }

    #endregion

    #region Stance

    [TestMethod]
    public async Task SetStance_ParryModeGmApproves_PaysAndEntersParryMode()
    {
        var s = await SetupAsync();

        var change = s.Actions.SetStanceAsync(s.TableId, s.Brigand, CombatStance.ParryMode, ActionCostType.OneAPOneFat);
        var proposal = await WaitForProposalAsync(s);
        StringAssert.Contains(proposal.Summary, "Brigand enters parry mode with Arming sword");
        Assert.AreEqual(ProposalKind.Stance, proposal.Kind);
        s.Queue.Approve(proposal.Id);
        var result = await change;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var brigand = await FetchAsync(s.Brigand);
        Assert.IsTrue(CombatStanceBehavior.IsInParryMode(brigand));
        Assert.AreEqual("Swords", CombatStanceBehavior.GetParrySkillName(brigand));
        Assert.AreEqual(5, brigand.ActionPoints.Available, "Entering parry mode is an action: 1 AP + 1 FAT");
        Assert.AreEqual(9, brigand.Fatigue.Value);
    }

    /// <summary>
    /// The table paused while the proposal waited for the GM: approved, but not taken up and not
    /// charged.
    /// </summary>
    [TestMethod]
    public async Task SetStance_TablePausedBeforeApproval_FailedAndNotCharged()
    {
        var s = await SetupAsync();
        var change = s.Actions.SetStanceAsync(s.TableId, s.Brigand, CombatStance.ParryMode, ActionCostType.OneAPOneFat);
        var proposal = await WaitForProposalAsync(s);
        var tableDal = Services!.GetRequiredService<ITableDal>();
        var table = await tableDal.GetTableAsync(s.TableId);
        table.Status = TableStatus.Paused;
        await tableDal.SaveTableAsync(table);

        s.Queue.Approve(proposal.Id);
        var result = await change;

        Assert.AreEqual("Failed", result.Outcome, result.Message);
        var brigand = await FetchAsync(s.Brigand);
        Assert.AreEqual(CombatStance.Normal, CombatStanceBehavior.GetStance(brigand));
        Assert.AreEqual(6, brigand.ActionPoints.Available);
    }
    [TestMethod]
    public async Task SetStance_DodgeFocus_FreeAndSetsTheStance()
    {
        var s = await SetupAsync();

        var change = s.Actions.SetStanceAsync(s.TableId, s.Brigand, CombatStance.DodgeFocus, ActionCostType.OneAPOneFat);
        s.Queue.Approve((await WaitForProposalAsync(s)).Id);
        var result = await change;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var brigand = await FetchAsync(s.Brigand);
        Assert.AreEqual(CombatStance.DodgeFocus, CombatStanceBehavior.GetStance(brigand));
        Assert.AreEqual(6, brigand.ActionPoints.Available);
    }

    [TestMethod]
    [DataRow(CombatStance.BlockWithShield, "shield", DisplayName = "No shield to block with")]
    [DataRow(CombatStance.Normal, "already", DisplayName = "Already in Normal stance")]
    public async Task SetStance_CantTakeItUp_RefusedBeforeTheGmSeesIt(CombatStance stance, string reason)
    {
        var s = await SetupAsync();

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.SetStanceAsync(s.TableId, s.Brigand, stance, ActionCostType.OneAPOneFat));

        StringAssert.Contains(ex.Message, reason);
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count);
    }

    [TestMethod]
    public async Task SetStance_ParryModeWithoutAMeleeWeapon_Refused()
    {
        var s = await SetupAsync();
        SignIn(1, "Administrator");
        var guard = await FetchAsync(s.Guard);
        guard.IsNpc = true;
        guard = await guard.SaveAsync();
        SignInAsAgent(s.TableId);

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.SetStanceAsync(s.TableId, s.Guard, CombatStance.ParryMode, ActionCostType.OneAPOneFat));

        StringAssert.Contains(ex.Message, "melee weapon");
    }

    /// <summary>
    /// As on a player's defense panel, the NPC's stance picks the defense when the agent names none:
    /// in parry mode against a melee attack, a free parry.
    /// </summary>
    [TestMethod]
    public async Task GetPreferredDefense_InParryModeAgainstMelee_Parry()
    {
        var s = await SetupAsync();
        var change = s.Actions.SetStanceAsync(s.TableId, s.Brigand, CombatStance.ParryMode, ActionCostType.OneAPOneFat);
        s.Queue.Approve((await WaitForProposalAsync(s)).Id);
        await change;

        var guard = await FetchAsync(s.Guard);
        var attackOptions = await AttackOptions.ForCharacterAsync(guard, Services!.GetRequiredService<ICharacterItemDal>(),
            Services!.GetRequiredService<IItemTemplateDal>(), Services!.GetRequiredService<ISkillDal>());
        var attack = attackOptions.BuildMelee(null, new AttackChoices { UsePhysicality = false });
        var (interaction, _) = await s.Targeting.StartInteractionAsync(s.TableId, s.Guard, "Guard", s.Brigand, "Brigand", attack);

        Assert.AreEqual(DefenseType.Parry, await s.Actions.GetPreferredDefenseAsync(s.TableId, interaction.InteractionId, new DefenseChoices()));
    }

    /// <summary>
    /// The stance's defense is the default only if it can be made with the agent's other choices:
    /// Dodge Focus with "2AP" when the NPC has 1 AP left falls back to asking or Passive.
    /// </summary>
    [TestMethod]
    public async Task GetPreferredDefense_StanceDefenseUnaffordableWithChosenCost_None()
    {
        var s = await SetupAsync();
        var change = s.Actions.SetStanceAsync(s.TableId, s.Brigand, CombatStance.DodgeFocus, ActionCostType.OneAPOneFat);
        s.Queue.Approve((await WaitForProposalAsync(s)).Id);
        await change;
        SignIn(1, "Administrator");
        var brigand = await FetchAsync(s.Brigand);
        brigand.ActionPoints.Available = 1;
        brigand = await brigand.SaveAsync();
        SignInAsAgent(s.TableId);

        var guard = await FetchAsync(s.Guard);
        var attackOptions = await AttackOptions.ForCharacterAsync(guard, Services!.GetRequiredService<ICharacterItemDal>(),
            Services!.GetRequiredService<IItemTemplateDal>(), Services!.GetRequiredService<ISkillDal>());
        var attack = attackOptions.BuildMelee(null, new AttackChoices { UsePhysicality = false });
        var (interaction, _) = await s.Targeting.StartInteractionAsync(s.TableId, s.Guard, "Guard", s.Brigand, "Brigand", attack);

        Assert.AreEqual(DefenseType.Dodge,
            await s.Actions.GetPreferredDefenseAsync(s.TableId, interaction.InteractionId, new DefenseChoices()));
        Assert.IsNull(await s.Actions.GetPreferredDefenseAsync(s.TableId, interaction.InteractionId,
            new DefenseChoices { CostType = ActionCostType.TwoAP }));
    }

    #endregion

    #region Disposition

    /// <summary>
    /// The agent proposes a switch (design/NPC_DISPOSITION.md), the GM approves, and the NPC's
    /// disposition is saved (the service's log line names the agent and the GM's approval).
    /// </summary>
    [TestMethod]
    public async Task SetDisposition_GmApproves_SavesTheDisposition()
    {
        var s = await SetupAsync();

        var change = s.Actions.SetDispositionAsync(s.TableId, s.Brigand, NpcDisposition.Friendly, "It surrenders");
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Disposition, proposal.Kind);
        StringAssert.Contains(proposal.Summary, "Brigand turns Friendly: It surrenders");
        s.Queue.Approve(proposal.Id);
        var result = await change;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        StringAssert.Contains(result.Message, "Brigand is now Friendly");
        Assert.AreEqual(NpcDisposition.Friendly, (await FetchAsync(s.Brigand)).DefaultDisposition);
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count);
    }

    [TestMethod]
    public async Task SetDisposition_WithoutAReason_TheProposalSaysTheTurnAlone()
    {
        var s = await SetupAsync();

        var change = s.Actions.SetDispositionAsync(s.TableId, s.Brigand, NpcDisposition.Neutral, null);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual("Brigand turns Neutral", proposal.Summary);
        s.Queue.Reject(proposal.Id);
        var result = await change;

        Assert.AreEqual("Rejected", result.Outcome);
        Assert.AreEqual(NpcDisposition.Hostile, (await FetchAsync(s.Brigand)).DefaultDisposition, "rejected: nothing changed");
    }

    [TestMethod]
    public async Task SetDisposition_GmRejects_NothingChanges()
    {
        var s = await SetupAsync();

        var change = s.Actions.SetDispositionAsync(s.TableId, s.Brigand, NpcDisposition.Friendly, "It is persuaded");
        var proposal = await WaitForProposalAsync(s);
        Assert.IsTrue(s.Queue.Reject(proposal.Id));
        var result = await change;

        Assert.AreEqual("Rejected", result.Outcome);
        StringAssert.Contains(result.Message, "Brigand turns Friendly");
        Assert.AreEqual(NpcDisposition.Hostile, (await FetchAsync(s.Brigand)).DefaultDisposition);
    }

    [TestMethod]
    public async Task SetDisposition_DeadNpc_Refused()
    {
        var s = await SetupAsync();
        SignIn(1, "Administrator");
        var brigand = await FetchAsync(s.Brigand);
        brigand.DiedAtGameTime = 1_000_000;
        brigand = await brigand.SaveAsync();
        SignInAsAgent(s.TableId);

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.SetDispositionAsync(s.TableId, s.Brigand, NpcDisposition.Friendly, null));

        StringAssert.Contains(ex.Message, "dead");
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count, "nothing queued for the GM");
    }

    [TestMethod]
    public async Task SetDisposition_AlreadyThatDisposition_Refused()
    {
        var s = await SetupAsync();
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await characterDal.GetCharacterAsync(s.Brigand);
        dto.DefaultDisposition = NpcDisposition.Friendly;
        await characterDal.SaveCharacterAsync(dto);

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.SetDispositionAsync(s.TableId, s.Brigand, NpcDisposition.Friendly, null));

        StringAssert.Contains(ex.Message, "already Friendly");
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count, "nothing queued for the GM");
    }

    #endregion

    #region Speech

    /// <summary>
    /// The agent proposes a line of speech (design/NPC_AGENT_MCP.md stage 9), the GM approves, and
    /// the table's log carries it: the NPC's own name as its source, the Speech category, and - for
    /// an NPC the players can't see - GM-only.
    /// </summary>
    [TestMethod]
    public async Task Say_GmApproves_PublishesTheLine()
    {
        var s = await SetupAsync();
        var log = Services!.GetRequiredService<IActivityLogService>();

        var say = s.Actions.SayAsync(s.TableId, s.Brigand, "Stand and deliver!", s.Guard);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Speech, proposal.Kind);
        Assert.AreEqual("Brigand says to Guard: \"Stand and deliver!\"", proposal.Summary);
        s.Queue.Approve(proposal.Id);
        var result = await say;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var line = log.GetRecent(s.TableId).Single(m => m.Category == ActivityCategory.Speech);
        Assert.AreEqual("Brigand", line.Source);
        Assert.AreEqual("To Guard: \"Stand and deliver!\"", line.Message);
        Assert.IsFalse(line.GmOnly, "a visible NPC's line is the table's");
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count);
    }

    [TestMethod]
    public async Task Say_WithoutAnAddressee_TheLineIsTheNpcAlone()
    {
        var s = await SetupAsync();
        var log = Services!.GetRequiredService<IActivityLogService>();

        var say = s.Actions.SayAsync(s.TableId, s.Brigand, "You're surrounded.", null);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual("Brigand says: \"You're surrounded.\"", proposal.Summary);
        s.Queue.Approve(proposal.Id);
        var result = await say;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var line = log.GetRecent(s.TableId).Single(m => m.Category == ActivityCategory.Speech);
        Assert.AreEqual("\"You're surrounded.\"", line.Message);
    }

    [TestMethod]
    public async Task Say_HiddenNpc_TheLineIsGmOnly()
    {
        var s = await SetupAsync();
        // The GM hides the Brigand from the players (its token leaves a player's SceneView)
        SignIn(1, "Administrator");
        var brigand = await FetchAsync(s.Brigand);
        brigand.VisibleToPlayers = false;
        brigand = await brigand.SaveAsync();
        SignInAsAgent(s.TableId);
        var log = Services!.GetRequiredService<IActivityLogService>();

        var say = s.Actions.SayAsync(s.TableId, s.Brigand, "You'll never take me alive.", null);
        var proposal = await WaitForProposalAsync(s);
        s.Queue.Approve(proposal.Id);
        var result = await say;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var line = log.GetRecent(s.TableId).Single(m => m.Category == ActivityCategory.Speech);
        Assert.IsTrue(line.GmOnly, "a hidden NPC is heard only by the GM");
        // Finding 5: the result says so, and points at reveal
        StringAssert.Contains(result.Message, "Heard by the GM only: Brigand is hidden");
        StringAssert.Contains(result.Message, "propose reveal first");
    }

    [TestMethod]
    public async Task Say_GmRejects_PublishesNothing()
    {
        var s = await SetupAsync();
        var log = Services!.GetRequiredService<IActivityLogService>();

        var say = s.Actions.SayAsync(s.TableId, s.Brigand, "Have mercy!", null);
        var proposal = await WaitForProposalAsync(s);
        Assert.IsTrue(s.Queue.Reject(proposal.Id));
        var result = await say;

        Assert.AreEqual("Rejected", result.Outcome);
        StringAssert.Contains(result.Message, "Brigand says: \"Have mercy!\"");
        Assert.IsFalse(log.GetRecent(s.TableId).Any(m => m.Category == ActivityCategory.Speech),
            "nothing reached the table's log");
    }

    [TestMethod]
    public async Task Say_DeadNpc_Refused()
    {
        var s = await SetupAsync();
        SignIn(1, "Administrator");
        var brigand = await FetchAsync(s.Brigand);
        brigand.DiedAtGameTime = 1_000_000;
        brigand = await brigand.SaveAsync();
        SignInAsAgent(s.TableId);

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.SayAsync(s.TableId, s.Brigand, "Any last words?", null));

        StringAssert.Contains(ex.Message, "can't speak");
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count, "nothing queued for the GM");
    }

    [TestMethod]
    public async Task Say_AddresseeNotAtTheTable_Refused()
    {
        var s = await SetupAsync();

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.SayAsync(s.TableId, s.Brigand, "Hello?", 9999));

        StringAssert.Contains(ex.Message, "isn't at this table");
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count, "nothing queued for the GM");
    }

    [TestMethod]
    public async Task Say_SecondLineWhileOneWaits_RefusedByTheQueue()
    {
        var s = await SetupAsync();

        var first = s.Actions.SayAsync(s.TableId, s.Brigand, "First line.", null);
        var proposal = await WaitForProposalAsync(s);

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.SayAsync(s.TableId, s.Brigand, "Second line.", null));

        StringAssert.Contains(ex.Message, "already has a line of speech waiting");
        s.Queue.Reject(proposal.Id);
        var result = await first;
        Assert.AreEqual("Rejected", result.Outcome);
    }

    #endregion

    #region Reveal

    /// <summary>
    /// Finding 5: a spawned NPC is hidden until the GM reveals it, and the agent can ask - its
    /// approved `reveal` proposal runs the GM's own reveal command (NpcVisibilitySetter).
    /// </summary>
    [TestMethod]
    public async Task Reveal_HiddenNpc_GmApproves_MadeVisibleToThePlayers()
    {
        var s = await SetupAsync();
        // The GM hides the Brigand from the players, as a spawn is hidden until revealed
        SignIn(1, "Administrator");
        var brigand = await FetchAsync(s.Brigand);
        brigand.VisibleToPlayers = false;
        brigand = await brigand.SaveAsync();
        SignInAsAgent(s.TableId);

        var reveal = s.Actions.RevealAsync(s.TableId, s.Brigand);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Reveal, proposal.Kind);
        Assert.AreEqual("Brigand steps out of hiding: propose making Brigand visible to the players", proposal.Summary);
        s.Queue.Approve(proposal.Id);
        var result = await reveal;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        StringAssert.Contains(result.Message, "visible to the players");
        SignIn(1, "Administrator");
        Assert.IsTrue((await FetchAsync(s.Brigand)).VisibleToPlayers, "the GM's reveal command ran");
    }

    [TestMethod]
    public async Task Reveal_VisibleNpc_RefusedAtOnce()
    {
        var s = await SetupAsync();

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.RevealAsync(s.TableId, s.Brigand));

        StringAssert.Contains(ex.Message, "already visible");
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count, "nothing queued for the GM");
    }

    [TestMethod]
    public async Task Reveal_GmRejects_TheNpcStaysHidden()
    {
        var s = await SetupAsync();
        SignIn(1, "Administrator");
        var brigand = await FetchAsync(s.Brigand);
        brigand.VisibleToPlayers = false;
        brigand = await brigand.SaveAsync();
        SignInAsAgent(s.TableId);

        var reveal = s.Actions.RevealAsync(s.TableId, s.Brigand);
        var proposal = await WaitForProposalAsync(s);
        Assert.IsTrue(s.Queue.Reject(proposal.Id));
        var result = await reveal;

        Assert.AreEqual("Rejected", result.Outcome, result.Message);
        SignIn(1, "Administrator");
        Assert.IsFalse((await FetchAsync(s.Brigand)).VisibleToPlayers, "still hidden");
    }

    /// <summary>
    /// Finding 7: the reveal's description says a dead NPC is refused, so it is - at once (a dead NPC
    /// cannot step out of hiding), not queued for the GM.
    /// </summary>
    [TestMethod]
    public async Task Reveal_DeadNpc_RefusedAtOnce()
    {
        var s = await SetupAsync();
        SignIn(1, "Administrator");
        var brigand = await FetchAsync(s.Brigand);
        brigand.VisibleToPlayers = false;
        brigand.DiedAtGameTime = 1;
        brigand = await brigand.SaveAsync();
        SignInAsAgent(s.TableId);

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.RevealAsync(s.TableId, s.Brigand));

        StringAssert.Contains(ex.Message, "dead");
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count, "the GM never sees it");
    }

    /// <summary>
    /// Finding 7: the NPC dies while the proposal waits - on approval the fresh state decides again,
    /// so a dead NPC is refused then too (the result says so), not revealed.
    /// </summary>
    [TestMethod]
    public async Task Reveal_NpcDiesWhileProposalWaits_FailedOnApproval()
    {
        var s = await SetupAsync();
        SignIn(1, "Administrator");
        var brigand = await FetchAsync(s.Brigand);
        brigand.VisibleToPlayers = false;
        brigand = await brigand.SaveAsync();
        SignInAsAgent(s.TableId);

        var reveal = s.Actions.RevealAsync(s.TableId, s.Brigand);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Reveal, proposal.Kind);

        // The GM kills the Brigand while the proposal waits
        SignIn(1, "Administrator");
        brigand = await FetchAsync(s.Brigand);
        brigand.DiedAtGameTime = 1;
        brigand = await brigand.SaveAsync();
        SignInAsAgent(s.TableId);
        s.Queue.Approve(proposal.Id);
        var result = await reveal;

        Assert.AreEqual("Failed", result.Outcome, result.Message);
        StringAssert.Contains(result.Message, "dead");
        SignIn(1, "Administrator");
        Assert.IsFalse((await FetchAsync(s.Brigand)).VisibleToPlayers, "a dead NPC is not revealed");
    }

    #endregion

    #region Defend

    [TestMethod]
    public async Task Defend_GmApproves_DodgeResolvesAndChargesTheNpc()
    {
        var s = await SetupAsync();

        // The player attacks the Brigand unarmed and locks in
        var guard = await FetchAsync(s.Guard);
        var attackOptions = await AttackOptions.ForCharacterAsync(guard, Services!.GetRequiredService<ICharacterItemDal>(),
            Services!.GetRequiredService<IItemTemplateDal>(), Services!.GetRequiredService<ISkillDal>());
        var attack = attackOptions.BuildMelee(null, new AttackChoices { UsePhysicality = false });
        var (interaction, _) = await s.Targeting.StartInteractionAsync(s.TableId, s.Guard, "Guard", s.Brigand, "Brigand", attack);
        await s.Targeting.ConfirmAttackerAsync(interaction.InteractionId);

        var defenses = await s.Actions.GetDefensesAsync(s.TableId, interaction.InteractionId);
        CollectionAssert.Contains(defenses.ToList(), DefenseType.Dodge);

        // A clear miss: attack roll -4, dodge roll +4
        _dice.Queue4dFPlusResults(-4, 4);
        var defend = s.Actions.DefendAsync(s.TableId, interaction.InteractionId, new DefenseChoices { DefenseType = DefenseType.Dodge });
        var proposal = await WaitForProposalAsync(s);
        StringAssert.Contains(proposal.Summary, "Brigand defends against Guard's");
        Assert.IsFalse(interaction.DefenderConfirmed);

        s.Queue.Approve(proposal.Id);
        var result = await defend;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.IsFalse(result.Exchange!.IsHit);
        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        var brigand = await FetchAsync(s.Brigand);
        Assert.AreEqual(5, brigand.ActionPoints.Available, "Dodge: 1 AP + 1 FAT");
        Assert.AreEqual(9, brigand.Fatigue.Value);
    }

    [TestMethod]
    public async Task Defend_UnknownAttack_Refused()
    {
        var s = await SetupAsync();

        await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.DefendAsync(s.TableId, Guid.NewGuid(), new DefenseChoices()));
    }

    #endregion

    #region Declarations

    [TestMethod]
    public async Task BuyBack_GmApproves_Declared()
    {
        var s = await SetupAsync();
        var phases = Services!.GetRequiredService<RoundPhaseService>();
        await phases.CallForBuyBacksAsync(s.TableId);

        var declare = s.Actions.BuyBackAsync(s.TableId, s.Brigand, 2, ActionCostType.OneAPOneFat);
        var proposal = await WaitForProposalAsync(s);
        StringAssert.Contains(proposal.Summary, "buys back 2 phases, acting at P−2");
        s.Queue.Approve(proposal.Id);
        var result = await declare;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var state = await phases.GetAsync(s.TableId);
        CollectionAssert.Contains(state!.DeclaredCharacterIds.ToList(), s.Brigand);
    }

    [TestMethod]
    public async Task BuyBack_NotCalled_Refused()
    {
        var s = await SetupAsync();

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.BuyBackAsync(s.TableId, s.Brigand, 1, ActionCostType.OneAPOneFat));
        StringAssert.Contains(ex.Message, "aren't being called");
    }

    [TestMethod]
    public async Task BuyBack_CallClosedBeforeApproval_Failed()
    {
        var s = await SetupAsync();
        var phases = Services!.GetRequiredService<RoundPhaseService>();
        await phases.CallForBuyBacksAsync(s.TableId);

        var declare = s.Actions.BuyBackAsync(s.TableId, s.Brigand, 1, ActionCostType.OneAPOneFat);
        var proposal = await WaitForProposalAsync(s);
        await phases.CloseBuyBacksAsync(s.TableId);
        s.Queue.Approve(proposal.Id);

        Assert.AreEqual("Failed", (await declare).Outcome);
    }

    [TestMethod]
    public async Task BuyForward_HeldAction_Declared()
    {
        var s = await SetupAsync();
        var phases = Services!.GetRequiredService<RoundPhaseService>();
        await phases.CallForBuyBacksAsync(s.TableId);
        await phases.CloseBuyBacksAsync(s.TableId);
        await phases.PlayNextPhaseAsync(s.TableId);
        await phases.CallForBuyForwardsAsync(s.TableId);

        var declare = s.Actions.BuyForwardAsync(s.TableId, s.Brigand, PhaseSlotKind.Held, ActionCostType.OneAPOneFat);
        var proposal = await WaitForProposalAsync(s);
        StringAssert.Contains(proposal.Summary, "acts in P+1 with its held regular action");
        s.Queue.Approve(proposal.Id);

        Assert.AreEqual("Done", (await declare).Outcome);
    }

    #endregion

    #region Equipment

    /// <summary>Gives the Brigand a dagger and a breastplate, neither equipped.</summary>
    private async Task<(Guid Dagger, Guid Breastplate)> GiveBrigandGearAsync(Scenario s)
    {
        var templates = Services!.GetRequiredService<IItemTemplateDal>();
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        var dagger = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Dagger", ItemType = ItemType.Weapon, WeaponType = WeaponType.Dagger,
            EquipmentSlot = EquipmentSlot.MainHand, RelatedSkill = "Swords", DamageClass = 1, IsActive = true
        });
        var breastplate = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Breastplate", ItemType = ItemType.Armor, EquipmentSlot = EquipmentSlot.Chest, IsActive = true
        });
        var daggerItem = await itemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = dagger.Id, OwnerCharacterId = s.Brigand, StackSize = 1
        });
        var breastplateItem = await itemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = breastplate.Id, OwnerCharacterId = s.Brigand, StackSize = 1
        });
        return (daggerItem.Id, breastplateItem.Id);
    }

    private async Task EndCombatAsync(Scenario s)
    {
        var tableDal = Services!.GetRequiredService<ITableDal>();
        var table = await tableDal.GetTableAsync(s.TableId);
        table.IsInCombat = false;
        await tableDal.SaveTableAsync(table);
    }

    [TestMethod]
    public async Task GetInventory_ListsEquippedAndCarried_WithTheCombatRule()
    {
        var s = await SetupAsync();
        var (dagger, breastplate) = await GiveBrigandGearAsync(s);

        var items = await s.Actions.GetInventoryAsync(s.TableId, s.Brigand);

        var sword = items.Single(i => i.Name == "Arming sword");
        CollectionAssert.AreEqual(new[] { "MainHand" }, sword.EquippedIn.ToArray());
        Assert.AreEqual("Action", sword.InCombat);
        var armor = items.Single(i => i.Id == breastplate);
        Assert.AreEqual(0, armor.EquippedIn.Count);
        CollectionAssert.AreEqual(new[] { "Chest" }, armor.Fits.ToArray());
        Assert.AreEqual("NotInCombat", armor.InCombat);
        Assert.IsTrue(items.Any(i => i.Id == dagger));
    }

    [TestMethod]
    public async Task Equip_GmApprovesInCombat_DrawsIntoTheOffHandAndPays()
    {
        var s = await SetupAsync();
        var (dagger, _) = await GiveBrigandGearAsync(s);

        var equip = s.Actions.EquipAsync(s.TableId, s.Brigand, "dagger", EquipmentSlot.OffHand, ActionCostType.OneAPOneFat);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Equip, proposal.Kind);
        StringAssert.Contains(proposal.Summary, "Brigand equips Dagger (OffHand) (1 AP + 1 FAT)");
        Assert.IsFalse((await Services!.GetRequiredService<ICharacterItemDal>().GetItemAsync(dagger)).IsEquipped,
            "Nothing happens before the GM approves");
        s.Queue.Approve(proposal.Id);
        var result = await equip;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var stored = await Services!.GetRequiredService<ICharacterItemDal>().GetItemAsync(dagger);
        Assert.AreEqual(EquipmentSlot.OffHand, stored.EquippedSlot);
        var brigand = await FetchAsync(s.Brigand);
        Assert.AreEqual(5, brigand.ActionPoints.Available);
        Assert.AreEqual(9, brigand.Fatigue.Value);
        Assert.AreEqual(1, brigand.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    public async Task Equip_ArmorInCombat_RefusedBeforeTheGmSeesIt()
    {
        var s = await SetupAsync();
        await GiveBrigandGearAsync(s);

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.EquipAsync(s.TableId, s.Brigand, "Breastplate", null, ActionCostType.OneAPOneFat));

        StringAssert.Contains(ex.Message, "during combat");
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count);
    }

    [TestMethod]
    public async Task Equip_ArmorOutOfCombat_FreeOnApproval()
    {
        var s = await SetupAsync();
        var (_, breastplate) = await GiveBrigandGearAsync(s);
        await EndCombatAsync(s);

        var equip = s.Actions.EquipAsync(s.TableId, s.Brigand, breastplate.ToString(), null, ActionCostType.OneAPOneFat);
        var proposal = await WaitForProposalAsync(s);
        StringAssert.Contains(proposal.Summary, "(free, out of combat)");
        s.Queue.Approve(proposal.Id);
        var result = await equip;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        Assert.IsTrue((await Services!.GetRequiredService<ICharacterItemDal>().GetItemAsync(breastplate)).IsEquipped);
        Assert.AreEqual(6, (await FetchAsync(s.Brigand)).ActionPoints.Available);
    }

    [TestMethod]
    public async Task Unequip_GmApprovesInCombat_StowsTheSword()
    {
        var s = await SetupAsync();

        var unequip = s.Actions.UnequipAsync(s.TableId, s.Brigand, "Arming sword", ActionCostType.TwoAP);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Unequip, proposal.Kind);
        s.Queue.Approve(proposal.Id);
        var result = await unequip;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var items = await Services!.GetRequiredService<ICharacterItemDal>().GetCharacterItemsAsync(s.Brigand);
        Assert.IsFalse(items.Single(i => i.Template?.Name == "Arming sword").IsEquipped);
        Assert.AreEqual(4, (await FetchAsync(s.Brigand)).ActionPoints.Available, "2 AP");
    }

    [TestMethod]
    public async Task Equip_CombatStartsBeforeApproval_CheckedAgainWithFreshState()
    {
        var s = await SetupAsync();
        var (_, breastplate) = await GiveBrigandGearAsync(s);
        await EndCombatAsync(s);

        var equip = s.Actions.EquipAsync(s.TableId, s.Brigand, "Breastplate", null, ActionCostType.OneAPOneFat);
        var proposal = await WaitForProposalAsync(s);
        var tableDal = Services!.GetRequiredService<ITableDal>();
        var table = await tableDal.GetTableAsync(s.TableId);
        table.IsInCombat = true;
        await tableDal.SaveTableAsync(table);
        s.Queue.Approve(proposal.Id);
        var result = await equip;

        Assert.AreEqual("Failed", result.Outcome);
        StringAssert.Contains(result.Message, "during combat");
        Assert.IsFalse((await Services!.GetRequiredService<ICharacterItemDal>().GetItemAsync(breastplate)).IsEquipped);
    }

    [TestMethod]
    public async Task Equip_UnknownItem_RefusedWithAPointer()
    {
        var s = await SetupAsync();

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.EquipAsync(s.TableId, s.Brigand, "Halberd", null, ActionCostType.OneAPOneFat));

        StringAssert.Contains(ex.Message, "get_inventory");
    }

    #endregion

    #region Item activation

    /// <summary>Gives the Brigand an equipped ring with a free toggle and 2 stims with a 5-round On Use effect.</summary>
    private async Task<(Guid Ring, Guid Stim)> GiveBrigandActivatablesAsync(Scenario s)
    {
        var templates = Services!.GetRequiredService<IItemTemplateDal>();
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();
        var ring = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Ring of Shadows", ItemType = ItemType.Jewelry, EquipmentSlot = EquipmentSlot.FingerLeft1, IsActive = true,
            Effects = [new ItemEffectDefinition
            {
                Name = "Shadowstep", EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.WhileEquipped,
                IsToggleable = true, ToggleApCost = 1, IsActive = true
            }]
        });
        var stim = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Combat stim", ItemType = ItemType.Consumable, IsStackable = true, MaxStackSize = 10, IsActive = true,
            Effects = [new ItemEffectDefinition
            {
                Name = "Adrenaline", EffectType = EffectType.ItemEffect, Trigger = ItemEffectTrigger.OnUse, DurationRounds = 5, IsActive = true
            }]
        });
        var ringItem = await itemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = ring.Id, OwnerCharacterId = s.Brigand, StackSize = 1
        });
        await itemDal.EquipItemAsync(ringItem.Id, [EquipmentSlot.FingerLeft1]);
        var stimItem = await itemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = stim.Id, OwnerCharacterId = s.Brigand, StackSize = 2
        });
        return (ringItem.Id, stimItem.Id);
    }

    [TestMethod]
    public async Task GetInventory_ShowsTogglesAndUsableItems()
    {
        var s = await SetupAsync();
        var (ring, stim) = await GiveBrigandActivatablesAsync(s);

        var items = await s.Actions.GetInventoryAsync(s.TableId, s.Brigand);

        var toggle = items.Single(i => i.Id == ring).Toggles.Single();
        Assert.AreEqual("Shadowstep", toggle.Effect);
        Assert.AreEqual(1, toggle.ApCost);
        Assert.IsFalse(toggle.IsOn);
        Assert.IsTrue(items.Single(i => i.Id == stim).Usable);
        Assert.IsFalse(items.Single(i => i.Name == "Arming sword").Usable);
    }

    [TestMethod]
    public async Task ToggleEffect_GmApproves_TurnsItOnAndPaysTheAp()
    {
        var s = await SetupAsync();
        var (ring, _) = await GiveBrigandActivatablesAsync(s);

        var toggle = s.Actions.ToggleEffectAsync(s.TableId, s.Brigand, "Ring of Shadows", null, on: true);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.Toggle, proposal.Kind);
        StringAssert.Contains(proposal.Summary, "Brigand turns Shadowstep of Ring of Shadows on (1 AP)");
        s.Queue.Approve(proposal.Id);
        var result = await toggle;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var brigand = await FetchAsync(s.Brigand);
        Assert.IsTrue(brigand.Effects.Any(e => e.SourceItemId == ring && e.Name == "Shadowstep"));
        Assert.AreEqual(5, brigand.ActionPoints.Available);
        Assert.AreEqual(0, brigand.ActionPoints.ActionsTakenThisRound, "A toggle isn't an action");
    }

    [TestMethod]
    public async Task UseItem_GmApproves_AppliesTheEffectAndUsesOneUp()
    {
        var s = await SetupAsync();
        var (_, stim) = await GiveBrigandActivatablesAsync(s);

        var use = s.Actions.UseItemAsync(s.TableId, s.Brigand, "combat stim", ActionCostType.OneAPOneFat);
        var proposal = await WaitForProposalAsync(s);
        Assert.AreEqual(ProposalKind.UseItem, proposal.Kind);
        StringAssert.Contains(proposal.Summary, "Brigand uses Combat stim (1 AP + 1 FAT)");
        s.Queue.Approve(proposal.Id);
        var result = await use;

        Assert.AreEqual("Done", result.Outcome, result.Message);
        var brigand = await FetchAsync(s.Brigand);
        // The NPC's clock hadn't caught up with the table's (1,000,000 + round 1): the effect runs from the table's time
        Assert.AreEqual(1_000_003 + 5 * GameRules.SecondsPerRound, brigand.Effects.Single(e => e.Name == "Adrenaline").ExpiresAtEpochSeconds);
        Assert.AreEqual(5, brigand.ActionPoints.Available);
        Assert.AreEqual(9, brigand.Fatigue.Value);
        Assert.AreEqual(1, (await Services!.GetRequiredService<ICharacterItemDal>().GetItemAsync(stim)).StackSize);
    }

    [TestMethod]
    public async Task UseItem_NotUsable_RefusedBeforeTheGmSeesIt()
    {
        var s = await SetupAsync();

        var ex = await Assert.ThrowsExactlyAsync<AgentActionException>(
            () => s.Actions.UseItemAsync(s.TableId, s.Brigand, "Arming sword", ActionCostType.OneAPOneFat));

        StringAssert.Contains(ex.Message, "can't be used");
        Assert.AreEqual(0, s.Queue.GetPending(s.TableId).Count);
    }

    #endregion
}