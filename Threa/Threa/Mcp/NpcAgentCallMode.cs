using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Threa.Mcp;

/// <summary>
/// How an NPC action tool call runs, and how it asks the agent about a choice it left open.
/// </summary>
/// <remarks>
/// <para>
/// The action tools (<see cref="NpcAgentActionTools"/>) wait for the GM, and
/// <see cref="NpcAgentTurnTools.WaitForNpcTurn"/> waits for the table, so they run as Tasks
/// extension tasks when the client opts in (<see cref="McpTaskExecutionMode.Optional"/>); the
/// read tools always answer at once. As a plain call an action waits just as long, holding the
/// HTTP request open - except <c>attack</c> and <c>activate_power</c>, which return at lock-in by
/// default (finding 1) and report the exchange's result through <c>wait_for_npc_turn</c>.
/// </para>
/// <para>
/// A question goes through <c>ElicitAsync</c> inside a task (the Tasks extension routes it
/// through the task store, status <c>input_required</c>); SDK 2.2.0 fails a task whose tool
/// throws <see cref="InputRequiredException"/>. Outside a task the stateless server can't send
/// <c>elicitation/create</c>, so the tool asks with MRTR instead. The SDK doesn't tell a tool
/// which way it runs, so <see cref="IsTask"/> repeats the Tasks filter's own test (2.2.0): the
/// 2026-07-28 protocol or later, and the client opted into the extension in its capabilities or
/// the request's <c>_meta</c>. The same approach as RockBot's ResearchAgent (ResearchCallMode).
/// </para>
/// </remarks>
internal static class NpcAgentCallMode
{
    /// <summary>The tools that run as tasks when the client opts in: the actions the GM approves,
    /// the batch of new NPCs the GM approves (<c>create_npcs</c>), an NPC plan and following it (a defense
    /// waits for its exchange), and waiting for the NPCs' turn
    /// (not <c>move</c> or <c>turn</c>: done at once). An attack (<c>attack</c>) and a power attack
    /// (<c>activate_power</c>) still wait for the GM's approval as a task; as a plain call they no
    /// longer wait for the exchange either (finding 1: they return at lock-in, and
    /// <c>wait_for_npc_turn</c> reports the result - unless <c>waitForResult</c> is true). A client
    /// that declares the Tasks extension and calls a synchronous tool gets the plain result
    /// (<c>resultType: complete</c>), not an error: the server decides which calls become tasks
    /// (checked with SDK 2.2.0).</summary>
    public static readonly IReadOnlySet<string> TaskTools = new HashSet<string>(StringComparer.Ordinal)
    {
        NpcAgentActionTools.Attack, NpcAgentActionTools.Defend,
        NpcAgentActionTools.BuyBackTime, NpcAgentActionTools.ActInNextPhase, NpcAgentActionTools.SetStance,
        NpcAgentActionTools.SetDisposition, NpcAgentActionTools.Reveal, NpcAgentActionTools.Say,
        NpcAgentActionTools.UseSkill, NpcAgentActionTools.TakeAction,
        NpcAgentActionTools.Rest, NpcAgentActionTools.Reload, NpcAgentActionTools.Unload,
        NpcAgentActionTools.Treat, NpcAgentActionTools.Equip, NpcAgentActionTools.Unequip,
        NpcAgentActionTools.ToggleEffect, NpcAgentActionTools.UseItem,
        NpcAgentActionTools.ActivatePower, NpcAgentActionTools.CounterPower,
        NpcAgentActionTools.RecoverPool, NpcAgentActionTools.JoinExtendedAction,
        NpcAgentActionTools.TakeStep, NpcAgentActionTools.LeaveExtendedAction,
        NpcAgentActionTools.CompleteExtendedAction,
        NpcAgentTurnTools.WaitForNpcTurn,
        NpcAgentCreationTools.CreateNpcs,
        NpcAgentPlanTools.ProposePlan, NpcAgentPlanTools.FollowPlan
    };

    /// <summary>The selector the server registers with <c>WithTasks</c>.</summary>
    public static McpTaskExecutionMode Select(RequestContext<CallToolRequestParams> request) =>
        request.Params?.Name is { } name && TaskTools.Contains(name)
            ? McpTaskExecutionMode.Optional
            : McpTaskExecutionMode.Synchronous;

    /// <summary>
    /// A call-tool filter that runs a task's tool detached from the HTTP request's execution
    /// context. A task runs in the background after the HTTP request has ended, but it inherits
    /// the request's <c>HttpContext</c> through the execution context; CSLA's ASP.NET Core context
    /// manager would then use that disposed context (<c>ObjectDisposedException</c> on
    /// <c>HttpContext.Items</c>). Without it, CSLA uses its AsyncLocal context. Ordinary call-tool
    /// filters run inside the task (Tasks extension 2.2.0), so this sees only the background run.
    /// </summary>
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> DetachTasks(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        (request, cancellationToken) =>
        {
            if (!IsTask(request) || request.Params?.Name is not { } name || !TaskTools.Contains(name))
                return next(request, cancellationToken);

            Task<CallToolResult> detached;
            using (ExecutionContext.SuppressFlow())
                detached = Task.Run(async () =>
                {
                    // Detached from the request, CSLA has no HttpContext to read the caller from, so
                    // the agent's principal is set for the business objects' authorization rules
                    if (request.User is { } agent && request.Services?.GetService(typeof(Csla.ApplicationContext)) is Csla.ApplicationContext context)
                        context.User = agent;
                    return await next(request, cancellationToken);
                }, cancellationToken);
            return new ValueTask<CallToolResult>(detached);
        };

    private const string MetaClientCapabilities = "io.modelcontextprotocol/clientCapabilities";

    /// <summary>True when the Tasks extension runs this call as a task.</summary>
    public static bool IsTask(RequestContext<CallToolRequestParams> request)
    {
        var rpc = request.JsonRpcRequest;
        // Revisions are dates and compare ordinally, as the SDK's internal
        // McpProtocolVersions.IsJuly2026OrLaterProtocolVersion does
        if (rpc?.Context?.ProtocolVersion is not { } version || string.CompareOrdinal(version, "2026-07-28") < 0)
            return false;
        if (rpc.Context?.ClientCapabilities?.Extensions?.ContainsKey(TasksProtocol.ExtensionId) == true)
            return true;
        return rpc.Params?["_meta"]?[MetaClientCapabilities]?["extensions"] is JsonObject extensions
               && extensions.ContainsKey(TasksProtocol.ExtensionId);
    }

    /// <summary>True when the client says it can answer elicitation (session or request <c>_meta</c>).</summary>
    public static bool ClientCanElicit(RequestContext<CallToolRequestParams> request)
    {
        if (request.Server?.ClientCapabilities?.Elicitation is not null)
            return true;
        var rpc = request.JsonRpcRequest;
        if (rpc?.Context?.ClientCapabilities?.Elicitation is not null)
            return true;
        return rpc?.Params?["_meta"]?[MetaClientCapabilities]?["elicitation"] is JsonObject;
    }

    /// <summary>
    /// Asks the agent to pick one of <paramref name="options"/> (value, title). Returns the
    /// chosen value, or null when it can't be asked, was declined, or the answer isn't one of the
    /// options; the caller then uses its default. A plain call asks once, through MRTR (this throws
    /// <see cref="InputRequiredException"/>); the retried call reads the answer and never asks again.
    /// </summary>
    public static async Task<string?> AskChoiceAsync(RequestContext<CallToolRequestParams> request, string key,
        string message, string title, IReadOnlyList<(string Value, string Title)> options, CancellationToken cancellationToken)
    {
        if (!ClientCanElicit(request))
            return null;

        var question = new ElicitRequestParams
        {
            Message = message,
            RequestedSchema = new ElicitRequestParams.RequestSchema
            {
                Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>
                {
                    [key] = new ElicitRequestParams.TitledSingleSelectEnumSchema
                    {
                        Title = title,
                        OneOf = [.. options.Select(o => new ElicitRequestParams.EnumSchemaOption { Const = o.Value, Title = o.Title })]
                    }
                },
                Required = [key]
            }
        };

        ElicitResult? answer = null;
        if (IsTask(request))
        {
            try
            {
#pragma warning disable MCP9005 // inside a task, ElicitAsync goes through the task store, not a session
                answer = await request.Server.ElicitAsync(question, cancellationToken);
#pragma warning restore MCP9005
            }
            catch (Exception ex) when (ex is InvalidOperationException or McpException && !cancellationToken.IsCancellationRequested)
            {
                return null;
            }
        }
        else if (request.Params?.RequestState is null)
        {
            if (!request.Server.IsMrtrSupported)
                return null;
            throw new InputRequiredException(
                new Dictionary<string, InputRequest> { [key] = InputRequest.ForElicitation(question) },
                "asked");
        }
        else if (request.Params.InputResponses?.TryGetValue(key, out var response) == true)
        {
            try
            {
                answer = response.Deserialize(InputResponse.ElicitResultJsonTypeInfo);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        if (answer is { Action: "accept" }
            && answer.Content?.TryGetValue(key, out var value) == true
            && value.ValueKind == JsonValueKind.String
            && options.Any(o => o.Value == value.GetString()))
            return value.GetString();
        return null;
    }
}
