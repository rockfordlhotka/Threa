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
}
