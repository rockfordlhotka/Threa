using System;
using System.Collections.Generic;

namespace GameMechanics.Messaging;

/// <summary>
/// Service for publishing and subscribing to activity log messages across GM and player screens.
/// </summary>
public interface IActivityLogService
{
    /// <summary>
    /// Publishes an activity log message to all subscribers at the specified table.
    /// </summary>
    /// <param name="tableId">The table to publish to.</param>
    /// <param name="message">The activity message text.</param>
    /// <param name="source">The source of the activity (GM, character name, or system).</param>
    /// <param name="category">The category of activity.</param>
    void Publish(Guid tableId, string message, string source, ActivityCategory category = ActivityCategory.General);

    /// <summary>
    /// Publishes an activity log message to all subscribers at the specified table.
    /// </summary>
    /// <param name="message">The complete activity log message.</param>
    void Publish(ActivityLogMessage message);

    /// <summary>
    /// Subscribes to activity log messages for a specific table.
    /// </summary>
    /// <param name="tableId">The table to subscribe to.</param>
    /// <param name="onMessage">Callback invoked when a message is received.</param>
    /// <returns>Disposable subscription handle.</returns>
    IDisposable Subscribe(Guid tableId, Action<ActivityLogMessage> onMessage);

    /// <summary>
    /// Gets an observable stream of activity log messages for a specific table.
    /// </summary>
    /// <param name="tableId">The table to get messages for.</param>
    /// <returns>Observable stream of messages.</returns>
    IObservable<ActivityLogMessage> GetStream(Guid tableId);

    /// <summary>
    /// The table's lines with a <see cref="ActivityLogMessage.Sequence"/> greater than
    /// <paramref name="afterSequence"/>, oldest first, at most <paramref name="max"/> of them (with no
    /// <paramref name="afterSequence"/> the most recent ones; after one, the oldest after it, so a reader
    /// paging forward with the last sequence it saw misses nothing the history still holds): the
    /// recent history of the table's log (design/NPC_AGENT_MCP.md stage 9: the NPC agent's
    /// <c>get_table_log</c> reads it, and the watcher's announcement wake follows it with
    /// <c>afterSequence</c>). What each implementation keeps, and for how long, is its own.
    /// </summary>
    /// <param name="tableId">The table to read.</param>
    /// <param name="afterSequence">Return only lines published after this sequence (0: everything kept).</param>
    /// <param name="max">At most this many lines (the most recent ones, or with <paramref name="afterSequence"/> the first ones after it).</param>
    IReadOnlyList<ActivityLogMessage> GetRecent(Guid tableId, long afterSequence = 0, int max = 50);
}
