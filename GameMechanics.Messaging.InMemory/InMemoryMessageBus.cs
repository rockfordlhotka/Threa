namespace GameMechanics.Messaging.InMemory;

/// <summary>
/// In-memory message bus using Rx.NET for pub/sub messaging.
/// This is a singleton service that allows components to publish and subscribe to messages.
/// Each stream delivers one message at a time, in order, whoever publishes (<see cref="SerialSubject{T}"/>).
/// </summary>
public class InMemoryMessageBus : IDisposable
{
    private readonly SerialSubject<TimeEventMessage> _timeEvents = new();
    private readonly SerialSubject<TimeSkipMessage> _timeSkips = new();
    private readonly SerialSubject<CombatStateMessage> _combatStates = new();
    private readonly SerialSubject<TimeResultMessage> _timeResults = new();
    private readonly SerialSubject<ActivityLogMessage> _activityLogs = new();
    private readonly SerialSubject<CharacterUpdateMessage> _characterUpdates = new();
    private readonly SerialSubject<TableUpdateMessage> _tableUpdates = new();
    private readonly SerialSubject<JoinRequestMessage> _joinRequests = new();
    private readonly SerialSubject<CharactersUpdatedMessage> _charactersUpdated = new();
    private readonly SerialSubject<TargetingRequestMessage> _targetingRequests = new();
    private readonly SerialSubject<TargetingResponseMessage> _targetingResponses = new();
    private readonly SerialSubject<TargetingUpdateMessage> _targetingUpdates = new();
    private readonly SerialSubject<TargetingResultMessage> _targetingResults = new();
    private readonly SerialSubject<TargetingCancelledMessage> _targetingCancelled = new();
    private readonly SerialSubject<MapUpdateMessage> _mapUpdates = new();
    private bool _disposed;

    /// <summary>
    /// Observable stream of battle map updates (every table's; <see cref="InMemoryMapUpdateService"/> filters).
    /// </summary>
    public IObservable<MapUpdateMessage> MapUpdates => _mapUpdates.AsObservable();

    /// <summary>Publishes a battle map update to all subscribers.</summary>
    public void PublishMapUpdate(MapUpdateMessage message)
    {
        _mapUpdates.OnNext(message);
    }

    /// <summary>
    /// Observable stream of time event messages.
    /// </summary>
    public IObservable<TimeEventMessage> TimeEvents => _timeEvents.AsObservable();

    /// <summary>
    /// Observable stream of time skip messages.
    /// </summary>
    public IObservable<TimeSkipMessage> TimeSkips => _timeSkips.AsObservable();

    /// <summary>
    /// Observable stream of combat state messages.
    /// </summary>
    public IObservable<CombatStateMessage> CombatStates => _combatStates.AsObservable();

    /// <summary>
    /// Observable stream of time result messages.
    /// </summary>
    public IObservable<TimeResultMessage> TimeResults => _timeResults.AsObservable();

    /// <summary>
    /// Observable stream of activity log messages.
    /// </summary>
    public IObservable<ActivityLogMessage> ActivityLogs => _activityLogs.AsObservable();

    /// <summary>
    /// Observable stream of character update messages.
    /// </summary>
    public IObservable<CharacterUpdateMessage> CharacterUpdates => _characterUpdates.AsObservable();

    /// <summary>
    /// Observable stream of table update messages.
    /// </summary>
    public IObservable<TableUpdateMessage> TableUpdates => _tableUpdates.AsObservable();

    /// <summary>
    /// Observable stream of join request messages.
    /// </summary>
    public IObservable<JoinRequestMessage> JoinRequests => _joinRequests.AsObservable();

    /// <summary>
    /// Observable stream of characters updated messages.
    /// </summary>
    public IObservable<CharactersUpdatedMessage> CharactersUpdated => _charactersUpdated.AsObservable();

    /// <summary>
    /// Observable stream of targeting request messages.
    /// </summary>
    public IObservable<TargetingRequestMessage> TargetingRequests => _targetingRequests.AsObservable();

    /// <summary>
    /// Observable stream of targeting response messages.
    /// </summary>
    public IObservable<TargetingResponseMessage> TargetingResponses => _targetingResponses.AsObservable();

    /// <summary>
    /// Observable stream of targeting update messages.
    /// </summary>
    public IObservable<TargetingUpdateMessage> TargetingUpdates => _targetingUpdates.AsObservable();

    /// <summary>
    /// Observable stream of targeting result messages.
    /// </summary>
    public IObservable<TargetingResultMessage> TargetingResults => _targetingResults.AsObservable();

    /// <summary>
    /// Observable stream of targeting cancelled messages.
    /// </summary>
    public IObservable<TargetingCancelledMessage> TargetingCancelled => _targetingCancelled.AsObservable();

    /// <summary>
    /// Publishes a time event message to all subscribers.
    /// </summary>
    public void PublishTimeEvent(TimeEventMessage message)
    {
        _timeEvents.OnNext(message);
    }

    /// <summary>
    /// Publishes a time skip message to all subscribers.
    /// </summary>
    public void PublishTimeSkip(TimeSkipMessage message)
    {
        _timeSkips.OnNext(message);
    }

    /// <summary>
    /// Publishes a combat state message to all subscribers.
    /// </summary>
    public void PublishCombatState(CombatStateMessage message)
    {
        _combatStates.OnNext(message);
    }

    /// <summary>
    /// Publishes a time result message to all subscribers.
    /// </summary>
    public void PublishTimeResult(TimeResultMessage message)
    {
        _timeResults.OnNext(message);
    }

    /// <summary>
    /// Publishes an activity log message to all subscribers.
    /// </summary>
    public void PublishActivityLog(ActivityLogMessage message)
    {
        _activityLogs.OnNext(message);
    }

    /// <summary>
    /// Publishes a character update message to all subscribers.
    /// </summary>
    public void PublishCharacterUpdate(CharacterUpdateMessage message)
    {
        _characterUpdates.OnNext(message);
    }

    /// <summary>
    /// Publishes a table update message to all subscribers.
    /// </summary>
    public void PublishTableUpdate(TableUpdateMessage message)
    {
        _tableUpdates.OnNext(message);
    }

    /// <summary>
    /// Publishes a join request message to all subscribers.
    /// </summary>
    public void PublishJoinRequest(JoinRequestMessage message)
    {
        _joinRequests.OnNext(message);
    }

    /// <summary>
    /// Publishes a characters updated message to all subscribers.
    /// </summary>
    public void PublishCharactersUpdated(CharactersUpdatedMessage message)
    {
        _charactersUpdated.OnNext(message);
    }

    /// <summary>
    /// Publishes a targeting request message to all subscribers.
    /// </summary>
    public void PublishTargetingRequest(TargetingRequestMessage message)
    {
        _targetingRequests.OnNext(message);
    }

    /// <summary>
    /// Publishes a targeting response message to all subscribers.
    /// </summary>
    public void PublishTargetingResponse(TargetingResponseMessage message)
    {
        _targetingResponses.OnNext(message);
    }

    /// <summary>
    /// Publishes a targeting update message to all subscribers.
    /// </summary>
    public void PublishTargetingUpdate(TargetingUpdateMessage message)
    {
        _targetingUpdates.OnNext(message);
    }

    /// <summary>
    /// Publishes a targeting result message to all subscribers.
    /// </summary>
    public void PublishTargetingResult(TargetingResultMessage message)
    {
        _targetingResults.OnNext(message);
    }

    /// <summary>
    /// Publishes a targeting cancelled message to all subscribers.
    /// </summary>
    public void PublishTargetingCancelled(TargetingCancelledMessage message)
    {
        _targetingCancelled.OnNext(message);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _timeEvents.Dispose();
        _timeSkips.Dispose();
        _combatStates.Dispose();
        _timeResults.Dispose();
        _activityLogs.Dispose();
        _characterUpdates.Dispose();
        _tableUpdates.Dispose();
        _joinRequests.Dispose();
        _charactersUpdated.Dispose();
        _targetingRequests.Dispose();
        _targetingResponses.Dispose();
        _targetingUpdates.Dispose();
        _targetingResults.Dispose();
        _targetingCancelled.Dispose();
        _mapUpdates.Dispose();
    }
}
