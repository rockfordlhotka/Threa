using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GameMechanics.Combat;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GameMechanics.Test;

/// <summary>
/// Stage 19: how <see cref="TargetingInteractionManager"/> applies its <see cref="IExchangeResolutionCheck"/> (the map's
/// facts at resolution): read once outside the exchange's lock, applied under it to the sides exactly as they resolve;
/// a call-off is decided and made in that one step; a side unconfirmed while the facts are read isn't rolled (its
/// re-confirm resolves it). Never resolved unchecked.
/// </summary>
[TestClass]
public class ExchangeResolutionCheckTests
{
    private static readonly Guid TableId = Guid.NewGuid();

    private static TargetingInteractionManager Manager(IExchangeResolutionCheck check, IDiceRoller? dice = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddInMemoryMessaging();
        var provider = services.BuildServiceProvider();
        return new TargetingInteractionManager(provider.GetRequiredService<ITimeEventPublisher>(), dice ?? new RandomDiceRoller(),
            NullLogger<TargetingInteractionManager>.Instance, check);
    }

    private static TargetingAttackerData Sword() => new()
    {
        ActionType = TargetingActionType.MeleeAttack, SkillAS = 10, WeaponName = "Sword", WeaponDamageClass = 1,
        ActionCostType = ActionCostType.OneAPOneFat
    };

    private static TargetingDefenderData Passive() => new() { DefenseType = DefenseType.Passive, DodgeAS = 9 };

    private static TargetingDefenderData Dodge() =>
        new() { DefenseType = DefenseType.Dodge, DodgeAS = 11, DefenseCostType = ActionCostType.OneAPOneFat };

    /// <summary>An exchange with the attack confirmed and a passive defense given, not confirmed: confirming it resolves.</summary>
    private static async Task<TargetingInteraction> ExchangeAsync(TargetingInteractionManager manager)
    {
        var (interaction, _) = await manager.StartInteractionAsync(TableId, 1, "Ligo", 2, "Brigand", Sword());
        await manager.ConfirmAttackerAsync(interaction.InteractionId);
        await manager.UpdateDefenderDataAsync(interaction.InteractionId, Passive());
        return interaction;
    }

    /// <summary>The defense confirmed: both sides are, so the exchange resolves (the check read on the way).</summary>
    private static Task ConfirmDefenseAsync(TargetingInteractionManager manager, TargetingInteraction interaction, TargetingDefenderData? defense = null) =>
        manager.UpdateDefenderDataAsync(interaction.InteractionId, defense ?? interaction.DefenderData!, isConfirmed: true);

    /// <summary>A check whose reads are given by <see cref="Read"/>.</summary>
    private sealed class FakeCheck : IExchangeResolutionCheck
    {
        public Func<int, TargetingInteraction, TargetingAttackerData, Task<ExchangeResolutionRule?>> Read { get; set; } =
            (_, _, _) => Task.FromResult<ExchangeResolutionRule?>(null);

        public int Reads => _reads;
        private int _reads;

        public Task<ExchangeResolutionRule?> ReadAsync(TargetingInteraction interaction, TargetingAttackerData attack) =>
            Read(Interlocked.Increment(ref _reads), interaction, attack);
    }

    private const string OutOfReach = "Brigand is out of reach. (The map was read again as the exchange resolved.)";

    private static ExchangeResolutionRule CallOff() => (a, d) => new ExchangeAtResolution(a, d, [], OutOfReach, "Brigand is 6.5 m away.");

    private static ExchangeResolutionRule NoChange() => (_, _) => null;

    // Two resolves at once (the defender's lock-in and the end of the round, say), one reading a call-off and the other
    // not, and a cancel by hand: whatever lands first decides, and everyone sees that one outcome (a resolve never reports
    // a resolved exchange as called off; the reason and flag are the outcome's own)
    [TestMethod]
    public async Task Resolve_ConcurrentResolvesAndCancel_OneOutcomeEveryoneSees()
    {
        for (int run = 0; run < 40; run++)
        {
            var check = new FakeCheck();
            var firstReading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool firstCallsOff = run % 2 == 0;
            check.Read = async (n, _, _) =>
            {
                if (n == 1)
                {
                    firstReading.TrySetResult();
                    await gate.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    return firstCallsOff ? CallOff() : NoChange();
                }
                return firstCallsOff ? NoChange() : CallOff();
            };
            var manager = Manager(check);
            var interaction = await ExchangeAsync(manager);
            var changes = new List<TargetingChange>();
            manager.InteractionChanged += (_, e) => { lock (changes) changes.Add(e.Change); };
            var id = interaction.InteractionId;

            var first = Task.Run(() => ConfirmDefenseAsync(manager, interaction)); // resolves: read 1 waits at the gate
            await firstReading.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var second = Task.Run(() => manager.ResolveInteractionAsync(id));
            var cancel = Task.Run(() => manager.CancelAsync(id, "Ligo called it off"));
            gate.SetResult();
            await first;
            var secondResult = await second;
            await cancel;

            lock (changes)
                Assert.AreEqual(1, changes.Count(c => c is TargetingChange.Resolved or TargetingChange.Cancelled),
                    $"Run {run}: one outcome ({string.Join(", ", changes)})");
            if (interaction.State == TargetingState.Resolved)
            {
                Assert.IsNotNull(secondResult, $"Run {run}: a resolved exchange is never reported as called off");
                Assert.AreSame(interaction.Resolution, secondResult);
                Assert.IsNull(interaction.CancelReason);
                Assert.IsFalse(interaction.CalledOffAtResolution);
            }
            else
            {
                Assert.AreEqual(TargetingState.Cancelled, interaction.State);
                Assert.IsNull(secondResult, $"Run {run}");
                Assert.IsNull(interaction.Resolution);
                Assert.AreEqual(interaction.CalledOffAtResolution ? OutOfReach : "Ligo called it off", interaction.CancelReason,
                    $"Run {run}: the reason goes with the flag");
            }
        }
    }

    // The call-off is made in the step that decides it: by the time the resolve returns, the exchange is cancelled with
    // its reason, and a resolve right after sees it
    [TestMethod]
    public async Task Resolve_CalledOff_CancelledWithTheReasonInTheSameStep()
    {
        var check = new FakeCheck { Read = (_, _, _) => Task.FromResult<ExchangeResolutionRule?>(CallOff()) };
        var manager = Manager(check);
        var interaction = await ExchangeAsync(manager);
        var seen = new List<(TargetingState State, string? Reason, bool AtResolution)>();
        manager.InteractionChanged += (_, e) => seen.Add((e.Interaction.State, e.Interaction.CancelReason, e.Interaction.CalledOffAtResolution));

        await ConfirmDefenseAsync(manager, interaction);

        CollectionAssert.AreEqual(new[] { (TargetingState.Cancelled, (string?)OutOfReach, true) }, seen);
        Assert.IsNull(await manager.ResolveInteractionAsync(interaction.InteractionId), "Cancelled: no roll");
        Assert.AreEqual(1, check.Reads, "Nothing read for a finished exchange");
    }

    // A defense unconfirmed (and so refunded) while the facts were read isn't rolled: no free dodge. Confirming it
    // again resolves the exchange, with the defense as it is then
    [TestMethod]
    public async Task Resolve_DefenseUnconfirmedWhileRead_NotRolledUntilConfirmedAgain()
    {
        var check = new FakeCheck();
        var manager = Manager(check);
        var interaction = await ExchangeAsync(manager);
        var dodge = Dodge();
        TargetingDefenderData? ruleSaw = null;
        check.Read = async (n, i, _) =>
        {
            if (n == 1)
                await manager.UpdateDefenderDataAsync(i.InteractionId, dodge); // changed, not confirmed
            return (a, d) => { ruleSaw = d; return null; };
        };

        await ConfirmDefenseAsync(manager, interaction, Passive());

        Assert.IsNull(interaction.Resolution, "Not rolled");
        Assert.IsFalse(interaction.State is TargetingState.Resolved or TargetingState.Cancelled);
        Assert.IsNull(ruleSaw, "Nothing checked either");

        await ConfirmDefenseAsync(manager, interaction, dodge);

        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        Assert.AreSame(dodge, ruleSaw, "The rule was applied to the defense that resolved");
        Assert.AreSame(dodge, interaction.DefenderData);
    }

    // The same for the attack: unconfirmed while the facts were read, not rolled (no free attack); its re-confirm resolves
    [TestMethod]
    public async Task Resolve_AttackUnconfirmedWhileRead_NotRolledUntilConfirmedAgain()
    {
        var check = new FakeCheck();
        var manager = Manager(check);
        var interaction = await ExchangeAsync(manager);
        check.Read = async (n, i, attack) =>
        {
            if (n == 1)
                await manager.UpdateAttackerDataAsync(i.InteractionId, attack); // unlocked
            return NoChange();
        };

        await ConfirmDefenseAsync(manager, interaction);

        Assert.IsNull(interaction.Resolution, "Not rolled");
        Assert.IsFalse(interaction.AttackerConfirmed);

        await manager.ConfirmAttackerAsync(interaction.InteractionId);

        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        Assert.AreEqual(2, check.Reads);
    }

    // An attack replaced (and locked in again) while the facts were read: that lock-in resolves it with the rule applied
    // to the attack as it is; the first resolve then finds it resolved and returns that result
    [TestMethod]
    public async Task Resolve_AttackReplacedWhileRead_TheRuleIsAppliedToTheAttackAsItIs()
    {
        var check = new FakeCheck();
        var manager = Manager(check);
        var interaction = await ExchangeAsync(manager);
        var replacement = Sword();
        var ruleSaw = new List<TargetingAttackerData>();
        var resolved = 0;
        manager.InteractionChanged += (_, e) => { if (e.Change == TargetingChange.Resolved) resolved++; };
        check.Read = async (n, i, _) =>
        {
            if (n == 1)
                await manager.UpdateAttackerDataAsync(i.InteractionId, replacement, isConfirmed: true);
            return (a, d) => { ruleSaw.Add(a); return new ExchangeAtResolution(a, d, ["Ligo moved: -2 AV"]); };
        };

        await ConfirmDefenseAsync(manager, interaction);

        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        Assert.AreEqual(1, resolved, "Rolled once");
        CollectionAssert.AreEqual(new[] { replacement }, ruleSaw, "Checked once, on the attack that resolved");
        CollectionAssert.AreEqual(new[] { "Ligo moved: -2 AV" }, interaction.Resolution!.MapChanges);
    }

    // A map that can't be read (the read throws) resolves the exchange as its sides left it, as before maps
    [TestMethod]
    public async Task Resolve_ReadFails_ResolvesAsItIs()
    {
        var check = new FakeCheck { Read = (_, _, _) => throw new InvalidOperationException("no map") };
        var manager = Manager(check);
        var interaction = await ExchangeAsync(manager);

        await ConfirmDefenseAsync(manager, interaction);

        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        Assert.AreEqual(0, interaction.Resolution!.MapChanges.Count);
    }

    // A read that fails isn't "no map facts": with the attack replaced meanwhile (its own lock-in still reading), it still
    // resolves as it is (logged), never read again and never called off as "kept changing"
    [TestMethod]
    public async Task Resolve_ReadFailsWhileAttackReplaced_ResolvesAsItIsWithoutReadingAgain()
    {
        var check = new FakeCheck();
        var manager = Manager(check);
        var interaction = await ExchangeAsync(manager);
        var replacement = Sword();
        var secondReading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? relock = null;
        var outcomes = new List<TargetingChange>();
        manager.InteractionChanged += (_, e) => { lock (outcomes) if (e.Change is TargetingChange.Resolved or TargetingChange.Cancelled) outcomes.Add(e.Change); };
        check.Read = async (n, i, _) =>
        {
            if (n == 1)
            {
                // The attack is replaced and locked in again; its own resolve is reading when this read fails
                relock = Task.Run(() => manager.UpdateAttackerDataAsync(i.InteractionId, replacement, isConfirmed: true));
                await secondReading.Task.WaitAsync(TimeSpan.FromSeconds(5));
                throw new InvalidOperationException("no map");
            }
            if (n == 2)
            {
                secondReading.TrySetResult();
                await gate.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            return null;
        };

        await ConfirmDefenseAsync(manager, interaction);

        Assert.AreEqual(TargetingState.Resolved, interaction.State, "Resolved as it is, not called off");
        Assert.IsFalse(interaction.CalledOffAtResolution);
        Assert.AreSame(replacement, interaction.AttackerData, "With the attack as it is");
        Assert.AreEqual(2, check.Reads, "The failed read isn't followed by another");

        gate.SetResult();
        await relock!;
        lock (outcomes)
            CollectionAssert.AreEqual(new[] { TargetingChange.Resolved }, outcomes, "One outcome");
    }
}
