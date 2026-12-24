using System.ComponentModel;
using GameMechanics.Agents;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Threa.Mcp;

/// <summary>
/// The MCP tool an agent tells the GM about itself with, and the call-tool filter that notes when an agent
/// is there (design/NPC_AGENT_MCP.md "16. The agent on the GM page"; <see cref="NpcAgentDesk"/>).
/// </summary>
[McpServerToolType]
public sealed class NpcAgentStatusTools(NpcAgentDesk desk)
{
    public const string ReportStatus = "report_status";

    [McpServerTool(Name = ReportStatus, Title = "Report your status", ReadOnly = false, Destructive = false, Idempotent = true,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Tells the GM, on their table page only, how you are, and marks the GM's private instructions (Instruction " +
                 "needs of wait_for_npc_turn) you have carried out. At once, no approval. Each report replaces the last.")]
    public StatusReported ReportStatusOf(
        RequestContext<CallToolRequestParams> request,
        [Description("The model you run on.")] string? model = null,
        [Description("What you are doing now, in a few words.")] string? doing = null,
        [Description("Something the GM should know: a question, a problem, what you did about an instruction. The players don't see it.")]
        string? message = null,
        [Description("What you have cost so far, in US dollars, if you count it.")] decimal? spentUsd = null,
        [Description("The most you may cost, in US dollars, if there is a limit.")] decimal? spendLimitUsd = null,
        [Description("The InstructionId of each instruction that is fully carried out: it isn't reported to you again.")]
        IReadOnlyList<Guid>? doneInstructions = null)
    {
        desk.Report(TableIdOf(request), new NpcAgentStatus(model, doing, message, spentUsd, spendLimitUsd), doneInstructions ?? []);
        return new StatusReported("The GM sees it.");
    }

    public sealed record StatusReported(string Message);

    private static Guid TableIdOf(RequestContext<CallToolRequestParams> request) =>
        (request.User ?? throw new McpException("The request isn't authenticated.")).GetAgentTableId();

    /// <summary>
    /// The filter: while a call holds its request open, the table's agent is connected. A task runs on without
    /// its agent, so there only the agent's requests count (<see cref="AgentKeyAuthenticationHandler"/>).
    /// </summary>
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> NotePresence(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (request, cancellationToken) =>
        {
            using var call = request.User is { Identity.IsAuthenticated: true } agent && !NpcAgentCallMode.IsTask(request)
                ? request.Services?.GetService<NpcAgentDesk>()?.Enter(agent.GetAgentTableId())
                : null;
            return await next(request, cancellationToken);
        };
}
