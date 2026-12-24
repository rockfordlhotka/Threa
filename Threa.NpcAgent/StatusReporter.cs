using System.Threading.Channels;

namespace Threa.NpcAgent;

/// <summary>How the agent is, as the GM page shows it.</summary>
public sealed record AgentStatus(string? Model, string Doing, string? Message, decimal Spent, decimal? SpendLimit);

/// <summary>
/// Keeps the GM page told how the agent is. It sends only the latest state, in its own time, so that
/// neither a decision nor a defense waits for it.
/// </summary>
/// <param name="retry">How long to wait before trying a table that can't be reached again.</param>
public sealed class StatusReporter(ITable table, AgentStatus status, Func<int, TimeSpan> retry)
{
    public const string ReportTool = "report_status";

    private readonly Lock _lock = new();
    private readonly Channel<bool> _changed = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly HashSet<string> _done = [];
    private AgentStatus _status = status;

    public void Update(Func<AgentStatus, AgentStatus> change)
    {
        lock (_lock)
            _status = change(_status);
        Repeat();
    }

    /// <summary>An instruction from the GM page has been carried out.</summary>
    public void Done(string instructionId)
    {
        lock (_lock)
            _done.Add(instructionId);
        Repeat();
    }

    /// <summary>Says it again: Threa may have forgotten.</summary>
    public void Repeat() => _changed.Writer.TryWrite(true);

    /// <exception cref="OperationCanceledException">The agent is stopping.</exception>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var failures = 0;
        Repeat();
        while (await _changed.Reader.WaitToReadAsync(cancellationToken))
        {
            _changed.Reader.TryRead(out _);
            AgentStatus status;
            List<string> done;
            lock (_lock)
                (status, done) = (_status, [.. _done]);
            try
            {
                var result = await table.CallAsync(ReportTool, new Dictionary<string, object?>
                {
                    ["model"] = status.Model, ["doing"] = status.Doing, ["message"] = status.Message,
                    ["spentUsd"] = status.Spent, ["spendLimitUsd"] = status.SpendLimit, ["doneInstructions"] = done,
                }, cancellationToken);
                if (result.IsError)
                    throw new TableUnavailableException(result.Text);
                failures = 0;
                lock (_lock)
                    _done.ExceptWith(done);
            }
            catch (TableUnavailableException)
            {
                await Task.Delay(retry(++failures), cancellationToken);
                Repeat();
            }
            catch (TableKeyException)
            {
                return; // the wait for the table ends the run
            }
        }
    }
}
