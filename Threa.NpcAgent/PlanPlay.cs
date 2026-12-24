using System.Text.Json;
using System.Text.Json.Nodes;

namespace Threa.NpcAgent;

/// <summary>
/// Has the NPCs that follow a plan the GM approved do what it says. Threa works out what that is; the
/// model is asked only about the NPCs whose plan leaves the turn to it.
/// </summary>
public static class PlanPlay
{
    public const string FollowTool = "follow_plan";

    private static readonly HashSet<string> Planned = new(StringComparer.Ordinal) { "NpcPhase", "BuyBackCall", "BuyForwardCall", "Attacked" };

    /// <exception cref="TableUnavailableException">Threa can't be reached.</exception>
    public static async Task PlayAsync(Inbox inbox, ProposalDesk desk, ITable table, IReadOnlyDictionary<string, TableTool> tools,
        TimeSpan patience, Action<string> log, CancellationToken cancellationToken)
    {
        // What the GM has just told the agent comes before a plan made without it
        if (inbox.Instructions.Count > 0 || !tools.TryGetValue(FollowTool, out var follow))
            return;
        var needs = inbox.News.Where(n => Planned.Contains(n.Kind) && !n.IsPlanAsked).ToList();
        if (needs.Count == 0)
            return;
        var state = await table.CallAsync("get_table_state", null, cancellationToken);
        var following = state.IsError ? [] : Following(state.Text);
        foreach (var need in needs)
        {
            List<int> played = [];
            // One after the other, so that they don't get in each other's way
            foreach (var id in (need.NpcIds ?? []).Where(following.Contains))
            {
                // A plan buys no time
                if (need.Kind != "BuyForwardCall")
                {
                    var arguments = new Dictionary<string, object?> { ["npcId"] = id };
                    if (need.Kind == "Attacked")
                        arguments["interactionId"] = need.InteractionId;
                    var result = await desk.CallAsync(follow, arguments, cancellationToken, patience);
                    var (outcome, message) = Read(result);
                    log($"  plan: {message}");
                    inbox.Played([$"By its plan, NPC {id}: {message}"]);
                    if (outcome is "AskAgent" or "NoPlan" || result.IsError)
                        continue;
                }
                played.Add(id);
            }
            inbox.PlayedByPlan(need, played);
        }
        // The model reads what was done above, not as calls of its own
        desk.Forget(o => o.Tool == FollowTool);
    }

    private static HashSet<int> Following(string state)
    {
        HashSet<int> ids = [];
        if (JsonNode.Parse(state)?["npcs"] is JsonArray npcs)
        {
            foreach (var npc in npcs)
            {
                if (npc?["plan"] is not null && npc["id"] is { } id)
                    ids.Add(id.GetValue<int>());
            }
        }
        return ids;
    }

    private static (string? Outcome, string Message) Read(ToolResult result)
    {
        if (result.IsError)
            return (null, result.Text);
        try
        {
            var message = JsonNode.Parse(result.Text)?["message"]?.ToString();
            return (result.Outcome, message ?? result.Text);
        }
        catch (JsonException)
        {
            return (null, "Under way."); // it is still at it; the outcome comes later
        }
    }
}
