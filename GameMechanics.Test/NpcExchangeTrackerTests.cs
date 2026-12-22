using System;
using System.Threading.Tasks;
using GameMechanics.Agents;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GameMechanics.Test;

/// <summary>
/// The tracker's bookkeeping of the exchanges an NPC agent started but that haven't finished: an id
/// the targeting manager no longer knows (it forgot it without a change ever reaching the tracker),
/// or one tracked past its retention, is pruned rather than held forever.
/// </summary>
[TestClass]
public class NpcExchangeTrackerTests : TestBase
{
    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<IDiceRoller>(new DeterministicDiceRoller());
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    [TestMethod]
    public void Track_ExchangeTheManagerNoLongerKnows_IsPrunedNotHeldForever()
    {
        InitServices(seedData: false);
        var tracker = Services!.GetRequiredService<NpcExchangeTracker>();

        var gone = Guid.NewGuid();
        tracker.Track(gone);
        Assert.AreEqual(1, tracker.TrackedCount, "the started exchange is tracked while it runs");

        // The manager no longer knows it (GetInteraction null); the next Track's prune drops it
        tracker.Track(Guid.NewGuid());
        Assert.AreEqual(1, tracker.TrackedCount,
            "an id the targeting manager no longer knows is pruned, not held forever");
    }

    [TestMethod]
    public async Task Track_ExchangeTrackedPastRetention_IsPruned()
    {
        InitServices(seedData: false);
        var tracker = Services!.GetRequiredService<NpcExchangeTracker>();
        var targeting = Services!.GetRequiredService<ITargetingInteractionManager>();

        // A live exchange the manager knows (GetInteraction is not null), so only the retention bound
        // can prune it - not the "the manager no longer knows it" condition
        var (interaction, _) = await targeting.StartInteractionAsync(
            Guid.NewGuid(), 1, "Attacker", 2, "Defender", new TargetingAttackerData());
        tracker.Track(interaction.InteractionId);
        Assert.AreEqual(1, tracker.TrackedCount, "the live exchange is tracked while it runs");
        Assert.IsNotNull(targeting.GetInteraction(interaction.InteractionId), "the manager still knows it");

        // Tracked past its retention (Retention zero, so the deadline is already now): the next
        // prune drops it even though the manager still knows it
        tracker.Retention = TimeSpan.Zero;
        await Task.Delay(20);
        tracker.Track(Guid.NewGuid());
        Assert.AreEqual(1, tracker.TrackedCount, "an exchange tracked past its retention is pruned");
    }
}
