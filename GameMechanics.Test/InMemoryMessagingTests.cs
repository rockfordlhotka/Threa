using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GameMechanics.Test;

/// <summary>
/// The in-memory messaging itself: a circuit's subscriber shared by its components (each holds a
/// lease), and the bus delivering each stream's messages one at a time.
/// </summary>
[TestClass]
public class InMemoryMessagingTests
{
    private static InMemoryTimeEventSubscriber NewSubscriber(InMemoryMessageBus bus) =>
        new(bus, NullLogger<InMemoryTimeEventSubscriber>.Instance);

    private static CharacterUpdateMessage Update(int characterId) =>
        new() { CharacterId = characterId, UpdateType = CharacterUpdateType.General };

    [TestMethod]
    public async Task SubscribeAsync_OneOfTwoLeasesReleased_OtherKeepsReceiving()
    {
        using var bus = new InMemoryMessageBus();
        await using var subscriber = NewSubscriber(bus);
        await subscriber.ConnectAsync();
        var received = new List<int>();
        subscriber.CharacterUpdateReceived += (_, m) => received.Add(m.CharacterId);

        // A page and a dialog over it (or the page a navigation opens before the old one is gone)
        var page = await subscriber.SubscribeAsync();
        var dialog = await subscriber.SubscribeAsync();
        dialog.Dispose();
        bus.PublishCharacterUpdate(Update(1));

        Assert.IsTrue(subscriber.IsSubscribed);
        CollectionAssert.AreEqual(new[] { 1 }, received);

        page.Dispose();
        bus.PublishCharacterUpdate(Update(2));

        Assert.IsFalse(subscriber.IsSubscribed);
        CollectionAssert.AreEqual(new[] { 1 }, received);
    }

    [TestMethod]
    public async Task SubscribeAsync_LeaseDisposedTwice_ReleasedOnce()
    {
        using var bus = new InMemoryMessageBus();
        await using var subscriber = NewSubscriber(bus);
        await subscriber.ConnectAsync();
        var received = 0;
        subscriber.CharacterUpdateReceived += (_, _) => received++;

        var first = await subscriber.SubscribeAsync();
        var second = await subscriber.SubscribeAsync();
        first.Dispose();
        first.Dispose();
        bus.PublishCharacterUpdate(Update(1));

        Assert.AreEqual(1, subscriber.LeaseCount);
        Assert.AreEqual(1, received);
        second.Dispose();
        Assert.AreEqual(0, subscriber.LeaseCount);
    }

    [TestMethod]
    public async Task SubscribeAsync_AfterLastLeaseReleased_ListensAgain()
    {
        using var bus = new InMemoryMessageBus();
        await using var subscriber = NewSubscriber(bus);
        await subscriber.ConnectAsync();
        var received = 0;
        subscriber.CharacterUpdateReceived += (_, _) => received++;

        (await subscriber.SubscribeAsync()).Dispose();
        using var again = await subscriber.SubscribeAsync();
        bus.PublishCharacterUpdate(Update(1));

        Assert.AreEqual(1, received);
    }

    [TestMethod]
    public async Task DisposeAsync_LeaseReleasedAfterwards_DoesNothing()
    {
        using var bus = new InMemoryMessageBus();
        var subscriber = NewSubscriber(bus);
        await subscriber.ConnectAsync();
        var lease = await subscriber.SubscribeAsync();

        await subscriber.DisposeAsync();
        lease.Dispose();

        Assert.IsFalse(subscriber.IsSubscribed);
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => subscriber.SubscribeAsync());
    }

    [TestMethod]
    public async Task Raise_HandlerThrows_LaterHandlersAndOtherCircuitsStillReceive()
    {
        using var bus = new InMemoryMessageBus();
        await using var first = NewSubscriber(bus);
        await using var second = NewSubscriber(bus);
        await first.ConnectAsync();
        await second.ConnectAsync();
        using var firstLease = await first.SubscribeAsync();
        using var secondLease = await second.SubscribeAsync();
        var received = new List<string>();
        first.CharacterUpdateReceived += (_, _) => throw new InvalidOperationException("a broken page");
        first.CharacterUpdateReceived += (_, _) => received.Add("first, next handler");
        second.CharacterUpdateReceived += (_, _) => received.Add("second circuit");

        // The publisher doesn't see the failure, and the circuit isn't dropped (Rx unsubscribes an
        // observer that throws, so without the catch the first circuit would hear nothing more)
        bus.PublishCharacterUpdate(Update(1));
        bus.PublishCharacterUpdate(Update(2));

        CollectionAssert.AreEquivalent(
            new[] { "first, next handler", "second circuit", "first, next handler", "second circuit" }, received);
    }

    [TestMethod]
    public void Publish_ConcurrentPublishers_DeliveredOneAtATimeAndAll()
    {
        using var bus = new InMemoryMessageBus();
        var inside = 0;
        var overlapped = false;
        var received = new ConcurrentBag<int>();
        using var subscription = bus.CharacterUpdates.Subscribe(m =>
        {
            if (Interlocked.Increment(ref inside) > 1)
                overlapped = true;
            Thread.SpinWait(2000);
            received.Add(m.CharacterId);
            Interlocked.Decrement(ref inside);
        });

        const int publishers = 8, each = 200;
        using var start = new Barrier(publishers);
        var threads = Enumerable.Range(0, publishers).Select(p => new Thread(() =>
        {
            start.SignalAndWait();
            for (var i = 0; i < each; i++)
                bus.PublishCharacterUpdate(Update(p * each + i));
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        Assert.IsFalse(overlapped, "Two messages were delivered at the same time");
        Assert.AreEqual(publishers * each, received.Count);
        Assert.AreEqual(publishers * each, received.Distinct().Count());
    }

    [TestMethod]
    public void Publish_OnePublisherPerThread_EachPublishersOrderKept()
    {
        using var bus = new InMemoryMessageBus();
        var received = new ConcurrentQueue<int>();
        using var subscription = bus.CharacterUpdates.Subscribe(m => received.Enqueue(m.CharacterId));

        const int publishers = 4, each = 500;
        var threads = Enumerable.Range(0, publishers).Select(p => new Thread(() =>
        {
            for (var i = 0; i < each; i++)
                bus.PublishCharacterUpdate(Update(p * each + i));
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        foreach (var publisher in Enumerable.Range(0, publishers))
        {
            var own = received.Where(id => id / each == publisher).ToList();
            CollectionAssert.AreEqual(Enumerable.Range(publisher * each, each).ToList(), own);
        }
    }

    // Thread A publishes character 0 and is held inside its delivery; meanwhile `whileHeld` runs on
    // another thread (its publishes are queued behind A's), then A is let go. Returns once A's publish
    // has returned; A's exception, if any, is rethrown.
    private static void WhileDelivering(InMemoryMessageBus bus, Action whileHeld)
    {
        using var inside = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var hold = bus.CharacterUpdates.Subscribe(m =>
        {
            if (m.CharacterId != 0)
                return;
            inside.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        });
        Exception? failure = null;
        var a = new Thread(() =>
        {
            try { bus.PublishCharacterUpdate(Update(0)); }
            catch (Exception ex) { failure = ex; }
        });
        a.Start();
        Assert.IsTrue(inside.Wait(TimeSpan.FromSeconds(10)), "thread A never started delivering");
        var b = new Thread(() => whileHeld());
        b.Start();
        Assert.IsTrue(b.Join(TimeSpan.FromSeconds(10)), "a publisher waited for the delivering thread");
        release.Set();
        Assert.IsTrue(a.Join(TimeSpan.FromSeconds(10)));
        if (failure != null)
            throw failure;
    }

    [TestMethod]
    public void Publish_TwoStreamsWhileAnotherThreadDelivers_PublishOrderKept()
    {
        using var bus = new InMemoryMessageBus();
        var order = new ConcurrentQueue<string>();
        using var updates = bus.CharacterUpdates.Subscribe(m => order.Enqueue($"character {m.CharacterId}"));
        using var tables = bus.TableUpdates.Subscribe(m => order.Enqueue($"table {m.UpdateType}"));

        // B's character update is queued behind A's delivery; its table update must not overtake it
        WhileDelivering(bus, () =>
        {
            bus.PublishCharacterUpdate(Update(1));
            bus.PublishTableUpdate(new TableUpdateMessage { TableId = Guid.NewGuid(), UpdateType = "ThemeChanged" });
        });

        CollectionAssert.AreEqual(new[] { "character 0", "character 1", "table ThemeChanged" }, order.ToArray());
    }

    [TestMethod]
    public void Publish_AnotherThreadsMessageFails_NotThrownToTheDeliveringPublisher()
    {
        using var bus = new InMemoryMessageBus();
        var received = new ConcurrentQueue<int>();
        using var failing = bus.CharacterUpdates.Subscribe(m =>
        {
            if (m.CharacterId == 1)
                throw new InvalidOperationException("observer failed on B's message");
        });
        using var recording = bus.CharacterUpdates.Subscribe(m => received.Enqueue(m.CharacterId));

        // A delivers B's failing message: A's own publish (character 0) succeeded, so A doesn't throw
        WhileDelivering(bus, () =>
        {
            bus.PublishCharacterUpdate(Update(1));
            bus.PublishCharacterUpdate(Update(2));
        });

        // The failing observer came before the recorder, so Rx kept message 1 from it; 2 still arrived
        CollectionAssert.AreEqual(new[] { 0, 2 }, received.ToArray());
    }

    [TestMethod]
    public void Publish_HandlerPublishesOnSameStream_DeliveredAfterCurrentBeforePublishReturns()
    {
        using var bus = new InMemoryMessageBus();
        var events = new List<string>();
        using var subscription = bus.CharacterUpdates.Subscribe(m =>
        {
            events.Add($"start {m.CharacterId}");
            if (m.CharacterId == 1)
                bus.PublishCharacterUpdate(Update(2));
            events.Add($"end {m.CharacterId}");
        });

        bus.PublishCharacterUpdate(Update(1));

        CollectionAssert.AreEqual(new[] { "start 1", "end 1", "start 2", "end 2" }, events);
    }

    [TestMethod]
    public void Publish_ObserverThrows_PublisherSeesItAndLaterMessagesStillDelivered()
    {
        using var bus = new InMemoryMessageBus();
        var received = new List<int>();
        // (Rx drops this observer once it throws; the subscribers catch their own to avoid that)
        using var failing = bus.CharacterUpdates.Subscribe(m =>
        {
            // A message queued while this one is delivered, then a failure
            bus.PublishCharacterUpdate(Update(2));
            throw new InvalidOperationException("observer failed");
        });
        using var recording = bus.CharacterUpdates.Subscribe(m => received.Add(m.CharacterId));

        Assert.ThrowsExactly<InvalidOperationException>(() => bus.PublishCharacterUpdate(Update(1)));
        bus.PublishCharacterUpdate(Update(3));

        CollectionAssert.AreEqual(new[] { 2, 3 }, received);
    }

    // ---- The activity log's recent history (design/NPC_AGENT_MCP.md stage 9) ----

    private static InMemoryActivityLogService NewActivityLog(InMemoryMessageBus bus) =>
        new(bus, NullLogger<InMemoryActivityLogService>.Instance);

    [TestMethod]
    public void ActivityLog_GetRecent_OldestFirst_WithIncreasingSequences()
    {
        using var bus = new InMemoryMessageBus();
        var log = NewActivityLog(bus);
        var table = Guid.NewGuid();
        log.Publish(table, "First.", "GM");
        log.Publish(table, "Second.", "GM");
        log.Publish(table, "Third.", "Guard");

        var recent = log.GetRecent(table);

        CollectionAssert.AreEqual(new[] { "First.", "Second.", "Third." }, recent.Select(m => m.Message).ToArray());
        Assert.IsTrue(recent[0].Sequence < recent[1].Sequence
            && recent[1].Sequence < recent[2].Sequence, "the sequences increase with the lines");
        Assert.IsTrue(recent.All(m => m.TableId == table));
    }

    [TestMethod]
    public void ActivityLog_GetRecent_AfterSequence_OnlyTheLinesSince()
    {
        using var bus = new InMemoryMessageBus();
        var log = NewActivityLog(bus);
        var table = Guid.NewGuid();
        log.Publish(table, "Old.", "GM");
        log.Publish(table, "Newer.", "GM");
        log.Publish(table, "Newest.", "GM");
        var upTo = log.GetRecent(table, max: 2).First().Sequence; // "Newer.": only "Newest." is after it

        var recent = log.GetRecent(table, upTo);

        CollectionAssert.AreEqual(new[] { "Newest." }, recent.Select(m => m.Message).ToArray());
        CollectionAssert.AreEqual(Array.Empty<ActivityLogMessage>(), log.GetRecent(table, recent[0].Sequence).ToArray(),
            "everything seen: nothing newer");
    }

    [TestMethod]
    public void ActivityLog_GetRecent_Max_TakesTheMostRecentLines()
    {
        using var bus = new InMemoryMessageBus();
        var log = NewActivityLog(bus);
        var table = Guid.NewGuid();
        for (var i = 1; i <= 5; i++)
            log.Publish(table, $"Line {i}.", "GM");

        var recent = log.GetRecent(table, max: 2);

        CollectionAssert.AreEqual(new[] { "Line 4.", "Line 5." }, recent.Select(m => m.Message).ToArray(),
            "the most recent, oldest first");
    }

    [TestMethod]
    public void ActivityLog_GetRecent_AfterASequence_PagesForwardWithoutSkipping()
    {
        using var bus = new InMemoryMessageBus();
        var log = NewActivityLog(bus);
        var table = Guid.NewGuid();
        log.Publish(table, "Line 1.", "GM");
        var start = log.GetRecent(table).Last().Sequence;
        for (var i = 2; i <= 6; i++)
            log.Publish(table, $"Line {i}.", "GM");

        // After a sequence: the oldest lines after it, so paging forward misses none
        var page = log.GetRecent(table, start, max: 2);
        CollectionAssert.AreEqual(new[] { "Line 2.", "Line 3." }, page.Select(m => m.Message).ToArray());
        var next = log.GetRecent(table, page.Last().Sequence, max: 2);
        CollectionAssert.AreEqual(new[] { "Line 4.", "Line 5." }, next.Select(m => m.Message).ToArray());
    }

    [TestMethod]
    public void ActivityLog_GetRecent_KeepsTheLast200LinesPerTable()
    {
        using var bus = new InMemoryMessageBus();
        var log = NewActivityLog(bus);
        var table = Guid.NewGuid();
        for (var i = 1; i <= 250; i++)
            log.Publish(table, $"Line {i}.", "GM");

        var recent = log.GetRecent(table, max: 500);

        Assert.AreEqual(200, recent.Count, "the cap: a restart loses them, the doc comment says so");
        Assert.AreEqual("Line 51.", recent[0].Message, "the oldest kept");
        Assert.AreEqual("Line 250.", recent[^1].Message);
    }

    [TestMethod]
    public void ActivityLog_GetRecent_TablesKeptApart()
    {
        using var bus = new InMemoryMessageBus();
        var log = NewActivityLog(bus);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        log.Publish(first, "At the first.", "GM");
        log.Publish(second, "At the second.", "GM");
        log.Publish(first, "Again at the first.", "GM");

        CollectionAssert.AreEqual(new[] { "At the first.", "Again at the first." },
            log.GetRecent(first).Select(m => m.Message).ToArray());
        CollectionAssert.AreEqual(new[] { "At the second." },
            log.GetRecent(second).Select(m => m.Message).ToArray());
        CollectionAssert.AreEqual(Array.Empty<ActivityLogMessage>(), log.GetRecent(Guid.NewGuid()).ToArray(),
            "a table with no lines: nothing kept");
    }
}
