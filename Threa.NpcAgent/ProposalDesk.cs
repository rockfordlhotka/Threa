using System.Text.Encodings.Web;
using System.Text.Json;

namespace Threa.NpcAgent;

/// <summary>
/// Makes the model's tool calls. A proposal's call lasts until the GM decides, so one that isn't
/// answered soon goes on by itself, and its outcome is reported when it comes: the agent keeps
/// deciding for the other NPCs meanwhile.
/// </summary>
/// <param name="table">The table.</param>
/// <param name="report">Takes the outcome of a proposal the model was told is waiting.</param>
/// <param name="patience">How long a call may take before it counts as waiting: a refusal comes well before.</param>
/// <param name="lifetime">Ends the waiting calls, which withdraws their proposals.</param>
public sealed class ProposalDesk(ITable table, Action<ProposalOutcome> report, TimeSpan patience, CancellationToken lifetime)
{
    public const string WaitingMessage =
        "Sent to the GM, who hasn't answered yet. You'll be told the outcome later; don't propose it again.";

    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly Lock _lock = new();
    private readonly List<(string Tool, string Arguments)> _waiting = [];

    /// <summary>The proposals the GM hasn't answered.</summary>
    public IReadOnlyList<(string Tool, string Arguments)> Waiting
    {
        get
        {
            lock (_lock)
                return [.. _waiting];
        }
    }

    public async Task<ToolResult> CallAsync(TableTool tool, IDictionary<string, object?> arguments, CancellationToken cancellationToken)
    {
        var name = tool.Definition.Name;
        if (tool.IsReadOnly)
            return await table.CallAsync(name, arguments, cancellationToken);

        var call = table.CallAsync(name, arguments, lifetime);
        if (await Task.WhenAny(call, Task.Delay(patience, cancellationToken)) == call)
            return await call;

        var waiting = (name, Describe(arguments));
        lock (_lock)
            _waiting.Add(waiting);
        _ = ReportWhenDoneAsync(call, waiting);
        cancellationToken.ThrowIfCancellationRequested();
        return new ToolResult(false, WaitingMessage);
    }

    public static string Describe(IDictionary<string, object?> arguments) => JsonSerializer.Serialize(arguments, Readable);

    private async Task ReportWhenDoneAsync(Task<ToolResult> call, (string Tool, string Arguments) waiting)
    {
        ToolResult result;
        try
        {
            result = await call;
        }
        catch (OperationCanceledException)
        {
            return; // the agent is stopping
        }
        catch (Exception ex)
        {
            result = new ToolResult(true, $"The connection was lost while the GM decided, so it may have been withdrawn. {ex.Message}");
        }
        finally
        {
            lock (_lock)
                _waiting.Remove(waiting);
        }
        report(new ProposalOutcome(waiting.Tool, waiting.Arguments, result));
    }
}
