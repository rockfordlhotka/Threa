using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Threa.Mcp;

/// <summary>
/// Keeps a waiting tool call alive against a client's idle timeout: Claude Code gives up on a call
/// that sends no response or progress for 300 s, and the waiting tools (<see cref="NpcAgentCallMode.TaskTools"/>:
/// wait_for_npc_turn and the tools that wait for the GM's decision) can hold the call open for minutes.
/// While such a call runs and its request carries a <c>progressToken</c>, this sends an MCP progress
/// notification (notifications/progress) about every <see cref="ProgressInterval"/> with a short message
/// ("waiting for the GM", or "waiting for the table" for wait_for_npc_turn), so the call is not idle.
/// A request without a progressToken gets nothing - the wait is unchanged; such a client should pass a
/// waitMinutes shorter than its own call timeout. Task-mode calls are unaffected: they answer at once
/// and the tool runs in the background, where there is no request stream to notify on.
/// </summary>
/// <remarks>
/// Registered once in Program.cs as a call-tool filter, ahead of <see cref="NpcAgentCallMode.DetachTasks"/>,
/// so every waiting tool keeps its call alive without per-tool code: the filter starts the heartbeat before
/// the tool runs and stops it when the tool's result (or failure) comes back.
/// </remarks>
public static class NpcAgentProgress
{
    /// <summary>The message a GM-decision wait sends.</summary>
    public const string WaitingForGmMessage = "waiting for the GM";

    /// <summary>The message wait_for_npc_turn sends: it waits for the table, not for the GM.</summary>
    public const string WaitingForTableMessage = "waiting for the table";

    /// <summary>
    /// How often a waiting call reports progress while it waits (the SDK's own default wait tools would
    /// otherwise be silent for the whole wait). A test shortens it so it need not wait the real interval.
    /// </summary>
    public static TimeSpan ProgressInterval { get; set; } = TimeSpan.FromSeconds(25);

    /// <summary>
    /// The call-tool filter: for a waiting tool's call that carries a progressToken (and is not run as a
    /// task), report progress every <see cref="ProgressInterval"/> until the call's result is back.
    /// </summary>
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> KeepWaitingCallsAlive(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (request, cancellationToken) =>
        {
            if (request.Params?.Name is not { } name ||
                !NpcAgentCallMode.TaskTools.Contains(name) ||
                request.Params.ProgressToken is not { } progressToken ||
                NpcAgentCallMode.IsTask(request))
            {
                return await next(request, cancellationToken);
            }

            var message = name == NpcAgentTurnTools.WaitForNpcTurn ? WaitingForTableMessage : WaitingForGmMessage;
            using var heartbeat = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var reporter = ReportAsync(request.Server, progressToken, message, heartbeat.Token);
            try
            {
                return await next(request, cancellationToken);
            }
            finally
            {
                heartbeat.Cancel();
                try
                {
                    await reporter;
                }
                catch (Exception)
                {
                    // The reporter swallows its own failures; there is nothing left to do with one
                }
            }
        };

    private static async Task ReportAsync(
        McpServer server, ProgressToken progressToken, string message, CancellationToken cancellationToken)
    {
        // The spec wants each notification's progress to be larger than the last one's: count the beats
        // (no total - the wait has no known length)
        var beats = 0;
        var failuresInARow = 0;
        while (true)
        {
            try
            {
                await Task.Delay(ProgressInterval, cancellationToken);
                await server.NotifyProgressAsync(progressToken,
                    new ProgressNotificationValue { Progress = ++beats, Message = message },
                    cancellationToken: cancellationToken);
                failuresInARow = 0;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return; // the call ended or was cancelled
            }
            catch (Exception)
            {
                // One failed write needn't end the keep-alive (the call goes on holding its stream);
                // a few in a row mean the client is gone: stop reporting, the call's result carries the rest
                if (++failuresInARow >= 3)
                    return;
            }
        }
    }
}
