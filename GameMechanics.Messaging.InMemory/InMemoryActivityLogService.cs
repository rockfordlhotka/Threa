using System.Reactive.Linq;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace GameMechanics.Messaging.InMemory;

/// <summary>
/// In-memory implementation of <see cref="IActivityLogService"/> using Rx.NET.
/// </summary>
/// <remarks>
/// It also keeps the recent history of every table's log in memory (the last 200 lines per table) for
/// <see cref="GetRecent"/>: a server restart loses it, and so does a line published before the
/// implementation's first use.
/// </remarks>
public class InMemoryActivityLogService : IActivityLogService
{
    /// <summary>How many lines are kept per table for <see cref="GetRecent"/>.</summary>
    private const int HistoryPerTable = 200;

    /// <summary>The next line's sequence: one counter for the whole process, so sequences never repeat.</summary>
    private static long _sequence;

    private readonly object _historyLock = new();
    private readonly Dictionary<Guid, List<ActivityLogMessage>> _history = new();

    private readonly InMemoryMessageBus _bus;
    private readonly ILogger<InMemoryActivityLogService> _logger;

    public InMemoryActivityLogService(
        InMemoryMessageBus bus,
        ILogger<InMemoryActivityLogService> logger)
    {
        _bus = bus;
        _logger = logger;
    }

    public void Publish(Guid tableId, string message, string source, ActivityCategory category = ActivityCategory.General)
    {
        Publish(new ActivityLogMessage
        {
            TableId = tableId,
            Message = message,
            Source = source,
            Category = category
        });
    }

    public void Publish(ActivityLogMessage message)
    {
        // The sequence is set here, before the line reaches the subscribers: a subscriber woken by it
        // (the NPC agent's announcement wake) reads the history with GetRecent and must find the line
        // Numbered inside the lock, so each table's lines are stored in sequence order (a reader taking the
        // newest line's sequence must never see a lower one land after it)
        lock (_historyLock)
        {
            message.Sequence = Interlocked.Increment(ref _sequence);
            if (!_history.TryGetValue(message.TableId, out var lines))
                _history[message.TableId] = lines = [];
            lines.Add(message);
            if (lines.Count > HistoryPerTable)
                lines.RemoveRange(0, lines.Count - HistoryPerTable);
        }

        _logger.LogDebug("Publishing activity log: [{Category}] {Source}: {Message}",
            message.Category, message.Source, message.Message);

        _bus.PublishActivityLog(message);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The table's most recent lines kept in memory (the last 200 per table), oldest first: a restart
    /// loses them.
    /// </remarks>
    public IReadOnlyList<ActivityLogMessage> GetRecent(Guid tableId, long afterSequence = 0, int max = 50)
    {
        lock (_historyLock)
        {
            if (!_history.TryGetValue(tableId, out var lines) || max <= 0)
                return [];
            // From the start: the newest lines; after a sequence: the oldest lines after it, so a reader paging
            // forward with the last sequence it saw misses nothing
            var after = lines.Where(m => m.Sequence > afterSequence);
            return (afterSequence > 0 ? after.Take(max) : after.TakeLast(max)).ToList();
        }
    }

    public IDisposable Subscribe(Guid tableId, Action<ActivityLogMessage> onMessage)
    {
        _logger.LogDebug("Subscribing to activity log for table {TableId}", tableId);

        return GetStream(tableId).Subscribe(msg =>
        {
            // A subscriber's failure would reach the publisher and keep the line from the
            // subscribers after it (other players' pages)
            try
            {
                onMessage(msg);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "An activity log subscriber failed for table {TableId}", tableId);
            }
        });
    }

    public IObservable<ActivityLogMessage> GetStream(Guid tableId)
    {
        return _bus.ActivityLogs.Where(msg => msg.TableId == tableId);
    }
}
