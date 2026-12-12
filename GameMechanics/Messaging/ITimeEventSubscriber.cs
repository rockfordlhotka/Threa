using System;
using System.Threading;
using System.Threading.Tasks;

namespace GameMechanics.Messaging;

/// <summary>
/// Subscribes to time events from a message broker.
/// Used by character assistants to receive time advancement commands.
/// </summary>
/// <remarks>
/// One instance per circuit (scoped), shared by every component on it that listens. Each component
/// takes its own lease from <see cref="SubscribeAsync"/>, adds its handlers, and when it's torn
/// down removes its handlers and disposes its lease. The events are raised while any lease is held,
/// so one component letting go never stops the others (a page and a dialog over it, or the page a
/// navigation leaves and the one it opens, whichever is torn down first).
/// </remarks>
public interface ITimeEventSubscriber : IAsyncDisposable
{
    /// <summary>
    /// Event raised when a time event command is received.
    /// </summary>
    event EventHandler<TimeEventMessage>? TimeEventReceived;

    /// <summary>
    /// Event raised when a time skip command is received.
    /// </summary>
    event EventHandler<TimeSkipMessage>? TimeSkipReceived;

    /// <summary>
    /// Event raised when a combat state change is received.
    /// </summary>
    event EventHandler<CombatStateMessage>? CombatStateReceived;

    /// <summary>
    /// Event raised when a character update is received.
    /// </summary>
    event EventHandler<CharacterUpdateMessage>? CharacterUpdateReceived;

    /// <summary>
    /// Event raised when a table update is received (e.g., theme change).
    /// </summary>
    event EventHandler<TableUpdateMessage>? TableUpdateReceived;

    /// <summary>
    /// Event raised when a join request is received.
    /// </summary>
    event EventHandler<JoinRequestMessage>? JoinRequestReceived;

    /// <summary>
    /// Event raised when characters have been updated after time processing.
    /// Player clients should refresh their character state from the database.
    /// </summary>
    event EventHandler<CharactersUpdatedMessage>? CharactersUpdatedReceived;

    /// <summary>
    /// Event raised when a targeting request is received (attacker initiates).
    /// </summary>
    event EventHandler<TargetingRequestMessage>? TargetingRequestReceived;

    /// <summary>
    /// Event raised when a targeting response is received (defender acknowledges).
    /// </summary>
    event EventHandler<TargetingResponseMessage>? TargetingResponseReceived;

    /// <summary>
    /// Event raised when a targeting update is received (either party updates data).
    /// </summary>
    event EventHandler<TargetingUpdateMessage>? TargetingUpdateReceived;

    /// <summary>
    /// Event raised when a targeting result is received (attack resolved).
    /// </summary>
    event EventHandler<TargetingResultMessage>? TargetingResultReceived;

    /// <summary>
    /// Event raised when targeting is cancelled.
    /// </summary>
    event EventHandler<TargetingCancelledMessage>? TargetingCancelledReceived;

    /// <summary>
    /// Establishes connection to the message broker.
    /// </summary>
    Task ConnectAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts listening for time events, for one caller: the events are raised until every lease
    /// handed out has been disposed. Dispose your lease once (a second dispose does nothing) and
    /// remove your own handlers.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The caller's lease.</returns>
    Task<IDisposable> SubscribeAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets whether the subscriber is actively listening (a lease is held).
    /// </summary>
    bool IsSubscribed { get; }

    /// <summary>
    /// Gets whether the subscriber is connected to the broker.
    /// </summary>
    bool IsConnected { get; }
}
