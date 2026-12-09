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
/// a call-off is decided and made in that one step; an attack replaced while it is read is read again, and called off if
/// it keeps changing. Never resolved unchecked.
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

    /// <summary>An exchange with both sides given (neither confirmed, so nothing resolves until asked).</summary>
    private static async Task<TargetingInteraction> ExchangeAsync(TargetingInteractionManager manager)
    {
        var (interaction, _) = await manager.StartInteractionAsync(TableId, 1, "Ligo", 2, "Brigand", Sword());
        await manager.UpdateDefenderDataAsync(interaction.InteractionId, Passive());
        return interaction;
    }

    /// <summary>A check whose reads are given by <see cref="Read"/>, after waiting for <see cref="Gate"/> when set.</summary>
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

    private static ExchangeResolutionRule CallOff() => (a, d) => new ExchangeAtResolution(a, d, [], OutOfReach);

    // Two resolves at once (the defender's lock-in and the end of the round, say), one reading a call-off and the other
    // not, and a cancel by hand: whatever lands first decides, and everyone sees that one outcome (a resolve never reports
    // a resolved exchange as called off, the reason and flag are the outcome's own)
    [TestMethod]
    public async Task Resolve_ConcurrentResolvesAndCancel_OneOutcomeEveryoneSees()
    {
        for (int run = 0; run < 40; run++)
        {
            var check = new FakeCheck();
            var bothRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int arrived = 0;
            check.Read = async (n, _, _) =>
            {
                if (Interlocked.Increment(ref arrived) == 2)
                    bothRead.TrySetResult();
                try
                {
                    // The cancel can land first, and then the other resolve reads nothing
                    await bothRead.Task.WaitAsync(TimeSpan.FromMilliseconds(200));
                }
                catch (TimeoutException)
                {
                }
                return n % 2 == 1 ? CallOff() : (a, d) => null;
            };
            var manager = Manager(check);
            var interaction = await ExchangeAsync(manager);
            var changes = new List<TargetingChange>();
            manager.InteractionChanged += (_, e) => { lock (changes) changes.Add(e.Change); };
            var id = interaction.InteractionId;

            var first = Task.Run(() => manager.ResolveInteractionAsync(id));
            var second = Task.Run(() => manager.ResolveInteractionAsync(id));
            var cancel = Task.Run(() => manager.CancelAsync(id, "Ligo called it off"));
            var results = await Task.WhenAll(first, second);
            await cancel;

            lock (changes)
                Assert.AreEqual(1, changes.Count(c => c is TargetingChange.Resolved or TargetingChange.Cancelled),
                    $"Run {run}: one outcome ({string.Join(", ", changes)})");
            if (interaction.State == TargetingState.Resolved)
            {
                Assert.IsNotNull(results[0], $"Run {run}: a resolved exchange is never reported as called off");
                Assert.AreSame(results[0], results[1], $"Run {run}");
                Assert.AreSame(interaction.Resolution, results[0]);
                Assert.IsNull(interaction.CancelReason);
                Assert.IsFalse(interaction.CalledOffAtResolution);
            }
            else
            {
                Assert.AreEqual(TargetingState.Cancelled, interaction.State);
                Assert.IsNull(results[0], $"Run {run}");
                Assert.IsNull(results[1], $"Run {run}");
                Assert.IsNull(interaction.Resolution);
                Assert.AreEqual(interaction.CalledOffAtResolution ? OutOfReach : "Ligo called it off", interaction.CancelReason,
                    $"Run {run}: the reason goes with the flag");
            }
        }
    }

    // The call-off is made in the step that decided it: by the time the resolve returns, the exchange is cancelled with
    // its reason, and a resolve right after sees it
    [TestMethod]
    public async Task Resolve_CalledOff_CancelledWithTheReasonInTheSameStep()
    {
        var check = new FakeCheck { Read = (_, _, _) => Task.FromResult<ExchangeResolutionRule?>(CallOff()) };
        var manager = Manager(check);
        var interaction = await ExchangeAsync(manager);
        var seen = new List<(TargetingState State, string? Reason, bool AtResolution)>();
        manager.InteractionChanged += (_, e) => seen.Add((e.Interaction.State, e.Interaction.CancelReason, e.Interaction.CalledOffAtResolution));

        Assert.IsNull(await manager.ResolveInteractionAsync(interaction.InteractionId));

        CollectionAssert.AreEqual(new[] { (TargetingState.Cancelled, (string?)OutOfReach, true) }, seen);
        Assert.IsNull(await manager.ResolveInteractionAsync(interaction.InteractionId), "Cancelled: no roll");
        Assert.AreEqual(1, check.Reads, "Nothing read for a finished exchange");
    }

    // The rule is applied to the sides as they are under the lock: a defense changed after the facts were read is the
    // one the rule sees and the one rolled
    [TestMethod]
    public async Task Resolve_DefenseChangedWhileRead_TheRuleSeesTheFinalSides()
    {
        var check = new FakeCheck();
        var manager = Manager(check);
        var interaction = await ExchangeAsync(manager);
        var dodge = new TargetingDefenderData { DefenseType = DefenseType.Dodge, DodgeAS = 11, DefenseCostType = ActionCostType.OneAPOneFat };
        TargetingDefenderData? ruleSaw = null;
        check.Read = async (_, i, _) =>
        {
            await manager.UpdateDefenderDataAsync(i.InteractionId, dodge);
            return (a, d) => { ruleSaw = d; return null; };
        };

        var resolution = await manager.ResolveInteractionAsync(interaction.InteractionId);

        Assert.IsNotNull(resolution);
        Assert.AreSame(dodge, ruleSaw, "The rule was applied to the defense that resolved");
        Assert.AreSame(dodge, interaction.DefenderData);
        Assert.AreEqual(1, check.Reads, "The facts don't depend on the defense: read once");
    }

    // An attack replaced while its facts were read is read once more; the second read's rule is applied
    [TestMethod]
    public async Task Resolve_AttackReplacedWhileRead_ReadAgainAndChecked()
    {
        var check = new FakeCheck();
        var manager = Manager(check);
        var interaction = await ExchangeAsync(manager);
        var replacement = Sword();
        TargetingAttackerData? ruleSaw = null;
        check.Read = async (n, i, attack) =>
        {
            if (n == 1)
                await manager.UpdateAttackerDataAsync(i.InteractionId, replacement);
            else
                Assert.AreSame(replacement, attack, "Read again for the attack as it is");
            return (a, d) => { ruleSaw = a; return n == 2 ? new ExchangeAtResolution(a, d, ["Ligo moved: -2 AV"]) : null; };
        };

        var resolution = await manager.ResolveInteractionAsync(interaction.InteractionId);

        Assert.AreEqual(2, check.Reads);
        Assert.IsNotNull(resolution);
        Assert.AreSame(replacement, ruleSaw);
        CollectionAssert.AreEqual(new[] { "Ligo moved: -2 AV" }, resolution.MapChanges);
    }

    // Replaced again on the second read: never resolved unchecked; called off (refunded by whoever follows the exchange)
    [TestMethod]
    public async Task Resolve_AttackKeptChanging_CalledOffNeverResolvedUnchecked()
    {
        var check = new FakeCheck();
        var manager = Manager(check);
        var interaction = await ExchangeAsync(manager);
        check.Read = async (_, i, _) =>
        {
            await manager.UpdateAttackerDataAsync(i.InteractionId, Sword());
            return (a, d) => null;
        };

        var resolution = await manager.ResolveInteractionAsync(interaction.InteractionId);

        Assert.IsNull(resolution, "Not rolled");
        Assert.AreEqual(2, check.Reads);
        Assert.AreEqual(TargetingState.Cancelled, interaction.State);
        Assert.IsTrue(interaction.CalledOffAtResolution);
        Assert.AreEqual("the exchange kept changing as it resolved; try again.", interaction.CancelReason);
    }

    // A map that can't be read (the read throws) resolves the exchange as its sides left it, as before maps
    [TestMethod]
    public async Task Resolve_ReadFails_ResolvesAsItIs()
    {
        var check = new FakeCheck { Read = (_, _, _) => throw new InvalidOperationException("no map") };
        var manager = Manager(check);
        var interaction = await ExchangeAsync(manager);

        var resolution = await manager.ResolveInteractionAsync(interaction.InteractionId);

        Assert.IsNotNull(resolution);
        Assert.AreEqual(0, resolution.MapChanges.Count);
        Assert.AreEqual(TargetingState.Resolved, interaction.State);
    }
}
