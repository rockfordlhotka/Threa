using Microsoft.Extensions.Logging;

namespace GameMechanics.Messaging.InMemory;

/// <summary>
/// In-memory implementation of <see cref="ITimeEventSubscriber"/> using Rx.NET.
/// </summary>
/// <remarks>
/// Scoped: one per circuit, shared by the components on it. It listens to the bus while any lease
/// from <see cref="SubscribeAsync"/> is held, and stops when the last one is disposed.
/// </remarks>
public class InMemoryTimeEventSubscriber : ITimeEventSubscriber
{
    private readonly InMemoryMessageBus _bus;
    private readonly ILogger<InMemoryTimeEventSubscriber> _logger;
    private readonly object _gate = new();

    // The bus subscriptions, while any lease is held
    private List<IDisposable>? _subscriptions;
    private int _leases;

    private bool _connected;
    private bool _disposed;

    public InMemoryTimeEventSubscriber(
        InMemoryMessageBus bus,
        ILogger<InMemoryTimeEventSubscriber> logger)
    {
        _bus = bus;
        _logger = logger;
    }

    public event EventHandler<TimeEventMessage>? TimeEventReceived;
    public event EventHandler<TimeSkipMessage>? TimeSkipReceived;
    public event EventHandler<CombatStateMessage>? CombatStateReceived;
    public event EventHandler<CharacterUpdateMessage>? CharacterUpdateReceived;
    public event EventHandler<TableUpdateMessage>? TableUpdateReceived;
    public event EventHandler<JoinRequestMessage>? JoinRequestReceived;
    public event EventHandler<CharactersUpdatedMessage>? CharactersUpdatedReceived;
    public event EventHandler<TargetingRequestMessage>? TargetingRequestReceived;
    public event EventHandler<TargetingResponseMessage>? TargetingResponseReceived;
    public event EventHandler<TargetingUpdateMessage>? TargetingUpdateReceived;
    public event EventHandler<TargetingResultMessage>? TargetingResultReceived;
    public event EventHandler<TargetingCancelledMessage>? TargetingCancelledReceived;

    public bool IsConnected
    {
        get
        {
            lock (_gate)
                return _connected && !_disposed;
        }
    }

    public bool IsSubscribed
    {
        get
        {
            lock (_gate)
                return _subscriptions != null && !_disposed;
        }
    }

    /// <summary>The leases held now (for tests).</summary>
    public int LeaseCount
    {
        get
        {
            lock (_gate)
                return _leases;
        }
    }

    public Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(InMemoryTimeEventSubscriber));
            _connected = true;
        }
        _logger.LogDebug("In-memory time event subscriber connected");
        return Task.CompletedTask;
    }

    public Task<IDisposable> SubscribeAsync(CancellationToken cancellationToken = default)
    {
        bool started;
        lock (_gate)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(InMemoryTimeEventSubscriber));
            if (!_connected)
                throw new InvalidOperationException("Subscriber is not connected. Call ConnectAsync first.");

            _leases++;
            started = _subscriptions == null;
            if (started)
                _subscriptions = SubscribeToBus();
        }
        if (started)
            _logger.LogDebug("Subscribed to in-memory time events");
        return Task.FromResult<IDisposable>(new Lease(this));
    }

    private List<IDisposable> SubscribeToBus() =>
    [
        _bus.TimeEvents.Subscribe(msg => Raise(TimeEventReceived, msg)),
        _bus.TimeSkips.Subscribe(msg => Raise(TimeSkipReceived, msg)),
        _bus.CombatStates.Subscribe(msg => Raise(CombatStateReceived, msg)),
        _bus.CharacterUpdates.Subscribe(msg => Raise(CharacterUpdateReceived, msg)),
        _bus.TableUpdates.Subscribe(msg => Raise(TableUpdateReceived, msg)),
        _bus.JoinRequests.Subscribe(msg => Raise(JoinRequestReceived, msg)),
        _bus.CharactersUpdated.Subscribe(msg => Raise(CharactersUpdatedReceived, msg)),
        _bus.TargetingRequests.Subscribe(msg => Raise(TargetingRequestReceived, msg)),
        _bus.TargetingResponses.Subscribe(msg => Raise(TargetingResponseReceived, msg)),
        _bus.TargetingUpdates.Subscribe(msg => Raise(TargetingUpdateReceived, msg)),
        _bus.TargetingResults.Subscribe(msg => Raise(TargetingResultReceived, msg)),
        _bus.TargetingCancelled.Subscribe(msg => Raise(TargetingCancelledReceived, msg)),
    ];

    // Each handler on its own: one that throws would otherwise reach the publisher (whose change is
    // already made) and keep the message from the handlers, and the other circuits, after it
    private void Raise<T>(EventHandler<T>? handlers, T message)
    {
        if (handlers == null)
            return;
        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<T>>())
        {
            try
            {
                handler(this, message);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "A {MessageType} handler failed", typeof(T).Name);
            }
        }
    }

    private void Release()
    {
        List<IDisposable>? stopping = null;
        lock (_gate)
        {
            if (_leases == 0)
                return;
            _leases--;
            if (_leases == 0)
            {
                stopping = _subscriptions;
                _subscriptions = null;
            }
        }
        if (stopping != null)
        {
            Unsubscribe(stopping);
            _logger.LogDebug("Unsubscribed from in-memory time events (last lease released)");
        }
    }

    private static void Unsubscribe(List<IDisposable> subscriptions)
    {
        foreach (var subscription in subscriptions)
            subscription.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        List<IDisposable>? stopping;
        lock (_gate)
        {
            if (_disposed)
                return ValueTask.CompletedTask;
            _disposed = true;
            _connected = false;
            _leases = 0;
            stopping = _subscriptions;
            _subscriptions = null;
        }
        if (stopping != null)
            Unsubscribe(stopping);
        _logger.LogDebug("In-memory time event subscriber disposed");
        return ValueTask.CompletedTask;
    }

    /// <summary>One caller's hold on the subscription; disposing it twice releases it once.</summary>
    private sealed class Lease(InMemoryTimeEventSubscriber owner) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                owner.Release();
        }
    }
}
