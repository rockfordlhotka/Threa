using System.Collections.Concurrent;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Runtime.ExceptionServices;

namespace GameMechanics.Messaging.InMemory;

/// <summary>
/// A subject that delivers its messages one at a time, in the order they were published, however
/// many threads publish at once (a plain <see cref="Subject{T}"/> calls its observers on every
/// publishing thread at the same time).
/// </summary>
/// <remarks>
/// No publisher ever waits for another, so this can't deadlock (a lock round delivery could: a
/// publisher holding some lock would wait for the subject while a handler holding the subject
/// waited for that lock). A message published while another thread is delivering is queued, and that
/// thread delivers it before it returns; a message a handler publishes on the same subject is
/// delivered after the current one, not inside it. With one publisher at a time, each message is
/// delivered before <see cref="OnNext"/> returns, as before. An observer that throws doesn't stop
/// the delivery of the messages queued after it; the exception reaches whichever publisher was
/// delivering (the subscribers catch their own: <see cref="InMemoryTimeEventSubscriber"/>, the map
/// and activity log services).
/// </remarks>
internal sealed class SerialSubject<T> : IDisposable
{
    private readonly Subject<T> _subject = new();
    private readonly ConcurrentQueue<T> _queue = new();
    private int _delivering;

    public IObservable<T> AsObservable() => _subject.AsObservable();

    public void OnNext(T message)
    {
        _queue.Enqueue(message);
        ExceptionDispatchInfo? failure = null;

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
                        _subject.OnNext(next);
                    }
                    catch (Exception ex)
                    {
                        failure ??= ExceptionDispatchInfo.Capture(ex);
                    }
                }
            }
            finally
            {
                Volatile.Write(ref _delivering, 0);
            }
        }

        failure?.Throw();
    }

    public void Dispose() => _subject.Dispose();
}
