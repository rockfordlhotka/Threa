using System.ComponentModel;
using GameMechanics.Agents;
using GameMechanics.Combat;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Threa.Mcp;

/// <summary>
/// MCP tools for NPC plans (design/NPC_AGENT_MCP.md "15. NPC plans"): the GM approves a plan once, and
/// <see cref="FollowPlan"/> has Threa carry it out (<see cref="NpcPlans"/>).
/// </summary>
[McpServerToolType]
public sealed class NpcAgentPlanTools(NpcPlans plans)
{
    public const string ProposePlan = "propose_plan";
    public const string FollowPlan = "follow_plan";
    public const string CancelPlan = "cancel_plan";

    [McpServerTool(Name = ProposePlan, Title = "Propose a plan", ReadOnly = false, Destructive = false, Idempotent = false,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes a plan for one or more of your NPCs in combat: what they do in the next rounds. The GM approves or " +
                 "rejects it once, in words made from exactly what you give here; after that Threa carries it out without " +
                 "asking the GM or you about each action. Use one for NPCs whose next rounds follow a pattern (\"hold the " +
                 "door, shoot whoever is closest, yield when badly hurt\"), not for a talker or a fight's key moment. Each " +
                 "turn an NPC does the first rule, in order, whose conditions all hold and that can be done now; so put " +
                 "exceptions first and the usual action, without conditions, last. When no rule can be followed, you are " +
                 "asked. A new plan takes the place of the one an NPC follows. It ends after its rounds, with the combat, " +
                 "when the GM stops it, and for an NPC that changes sides. As a plain call this waits until the GM decides.")]
    public Task<AgentActionResult> ProposePlanAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPCs' character ids. NPCs with different weapons need plans of their own when a rule names a weapon.")]
        IReadOnlyList<int> npcIds,
        [Description("What the plan is for, in a short sentence for the GM.")] string goal,
        [Description("1 to 10 rules, in order: the first that holds and can be done is what an NPC does in its turn.")]
        IReadOnlyList<NpcPlanRule> rules,
        [Description("Optional: how they defend, Passive (free), Dodge, Parry or ShieldBlock; Passive whenever they can't. " +
                     "An active defense costs what an action costs. Left out: as their stance says, else Passive.")]
        DefenseType? defense = null,
        [Description("How many rounds the plan is good for, 1 to 20 (default 5).")] int rounds = 5,
        CancellationToken cancellationToken = default) =>
        RunAsync(() => plans.ProposeAsync(TableIdOf(request), npcIds, goal, rules, defense, rounds, cancellationToken));

    [McpServerTool(Name = FollowPlan, Title = "Follow the plan", ReadOnly = false, Destructive = false, Idempotent = true,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Has an NPC that follows a plan (get_table_state's Plan) do what the plan says now, at once: call it for " +
                 "each such NPC a need names (NpcPhase, BuyBackCall, and Attacked with its interactionId) instead of " +
                 "deciding yourself. An NPC acts once a phase, however often you call. Outcome \"Done\": it did its part " +
                 "(Message says what). \"AskAgent\": the plan leaves this to you or no rule could be followed; decide as " +
                 "without a plan. \"NoPlan\": it follows none any more; decide yourself.")]
    public Task<AgentPlanStep> FollowPlanAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPC's character id.")] int npcId,
        [Description("For an Attacked need: the attack's interaction id.")] Guid? interactionId = null,
        CancellationToken cancellationToken = default) =>
        RunAsync(() => plans.FollowAsync(TableIdOf(request), npcId, interactionId, cancellationToken));

    [McpServerTool(Name = CancelPlan, Title = "Cancel a plan", ReadOnly = false, Destructive = false, Idempotent = true,
        OpenWorld = false, UseStructuredContent = true)]
    [Description("Has NPCs stop following their plan, at once: you decide for them again, with the GM approving each action.")]
    public PlanCancelled CancelPlanOf(
        RequestContext<CallToolRequestParams> request,
        [Description("The NPCs' character ids.")] IReadOnlyList<int> npcIds) =>
        new(plans.Cancel(TableIdOf(request), npcIds));

    public sealed record PlanCancelled(string Message);

    private static Guid TableIdOf(RequestContext<CallToolRequestParams> request) =>
        (request.User ?? throw new McpException("The request isn't authenticated.")).GetAgentTableId();

    private static async Task<T> RunAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (Exception ex) when (ex is AgentActionException or AgentAccessException)
        {
            throw new McpException(ex.Message);
        }
    }
}
