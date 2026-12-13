using System.Collections.Concurrent;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;

namespace GameMechanics.Messaging.InMemory;

/// <summary>
/// Delivers messages one at a time, in the order they were posted, however many threads post at
/// once. Shared by every stream of a bus, so one publisher's messages on different streams reach a
/// subscriber in the order it published them.
/// </summary>
/// <remarks>
/// No poster ever waits for another, so this can't deadlock (a lock round delivery could: a
/// publisher holding some lock would wait for the bus while a handler holding the bus waited for that
/// lock). A message posted while another thread is delivering is queued, and that thread delivers it
/// before it returns; a message a handler publishes is delivered after the current one, not inside
/// it. With one publisher at a time, each message is delivered before <see cref="Post"/> returns, as
/// a plain <see cref="Subject{T}"/> does. If delivering the caller's own message throws, the caller
/// gets the exception; a failure delivering another thread's message is logged (that publisher has
/// returned) and never stops the messages after it.
/// </remarks>
internal sealed class DeliveryQueue
{
    private readonly ConcurrentQueue<Delivery> _queue = new();
    private readonly ILogger? _logger;
    private int _delivering;

    public DeliveryQueue(ILogger? logger) => _logger = logger;

    public void Post(Action deliver)
    {
        var own = new Delivery(deliver);
        _queue.Enqueue(own);
        ExceptionDispatchInfo? ownFailure = null;

        // Deliver until the queue is empty, unless another thread is delivering: it will deliver this
        // one. Checking the queue again after letting go catches a message queued just as the
        // delivering thread found the queue empty and was about to let go.
        while (!_queue.IsEmpty && Interlocked.CompareExchange(ref _delivering, 1, 0) == 0)
        {
            try
            {
                while (_queue.TryDequeue(out var next))
                {
                    try
                    {
                        next.Deliver();
                    }
                    catch (Exception ex) when (ReferenceEquals(next, own))
                    {
                        ownFailure = ExceptionDispatchInfo.Capture(ex);
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogWarning(ex, "Delivering a message published by another thread failed");
                    }
                }
            }
            finally
            {
                Volatile.Write(ref _delivering, 0);
            }
        }

        ownFailure?.Throw();
    }

    private sealed record Delivery(Action Deliver);
}

/// <summary>
/// One stream of messages, delivered through a <see cref="DeliveryQueue"/> (a plain
/// <see cref="Subject{T}"/> calls its observers on every publishing thread at the same time).
/// </summary>
internal sealed class SerialSubject<T> : IDisposable
{
    private readonly Subject<T> _subject = new();
    private readonly DeliveryQueue _deliveries;

    public SerialSubject(DeliveryQueue deliveries) => _deliveries = deliveries;

    public IObservable<T> AsObservable() => _subject.AsObservable();

    public void OnNext(T message) => _deliveries.Post(() => _subject.OnNext(message));

    public void Dispose() => _subject.Dispose();
}
