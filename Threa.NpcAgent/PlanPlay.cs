using System.Globalization;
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

    private static bool IsToFollow(TurnNeed need) => Planned.Contains(need.Kind) && !need.IsPlanAsked;

    /// <summary>
    /// What the NPCs' plans may still answer once the model has acted on an instruction: the needs of the
    /// NPCs it did nothing for. One it has proposed a new plan for waits for that.
    /// </summary>
    public static IReadOnlyList<TurnNeed> LeftBy(Inbox inbox, ProposalDesk desk)
    {
        List<(string Tool, string Arguments)> calls =
            [.. desk.Waiting, .. desk.Settled.Where(o => !o.Result.CameToNothing).Select(o => (o.Tool, o.Arguments))];
        calls.RemoveAll(c => c.Tool == "say");
        return [.. inbox.News.Where(IsToFollow)
            .Where(n => n.InteractionId is null || !calls.Any(c => JsonNode.Parse(c.Arguments)?["interactionId"]?.ToString() == n.InteractionId))
            .Select(n => n with { NpcIds = [.. (n.NpcIds ?? []).Where(id => !calls.Any(c => Names(c.Arguments, id)))] })
            .Where(n => n.NpcIds!.Count > 0)];
    }

    private static bool Names(string arguments, int npcId)
    {
        var call = JsonNode.Parse(arguments);
        var id = npcId.ToString(CultureInfo.InvariantCulture);
        return call?["npcId"]?.ToString() == id || (call?["npcIds"] is JsonArray ids && ids.Any(n => n?.ToString() == id));
    }

    /// <param name="modelIsDown">Nobody can act on a new instruction, so the plans go on in spite of it.</param>
    /// <returns>False when there was nothing for a plan to answer.</returns>
    /// <exception cref="TableUnavailableException">Threa can't be reached.</exception>
    public static async Task<bool> PlayAsync(Inbox inbox, ProposalDesk desk, ITable table, IReadOnlyDictionary<string, TableTool> tools,
        TimeSpan patience, Action<string> log, bool modelIsDown, CancellationToken cancellationToken)
    {
        // What the GM has just told the agent comes before a plan made without it
        if ((inbox.Instructions.Count > 0 && !modelIsDown) || !tools.TryGetValue(FollowTool, out var follow))
            return false;
        var needs = inbox.News.Where(IsToFollow).ToList();
        if (needs.Count == 0)
            return false;
        var state = await table.CallAsync("get_table_state", null, cancellationToken);
        var following = state.IsError ? [] : Following(state.Text);
        foreach (var need in needs)
        {
            List<int> played = [], handedBack = [];
            // One after the other, so that they don't get in each other's way
            foreach (var id in (need.NpcIds ?? []).Where(following.Contains))
            {
                // A plan buys no time
                if (need.Kind != "BuyForwardCall")
                {
                    var arguments = new Dictionary<string, object?> { ["npcId"] = id };
                    if (need.Kind == "Attacked")
                        arguments["interactionId"] = need.InteractionId;
                    // A defense is quick or waits for somebody else: the next attack isn't to wait for it
                    var result = await desk.CallAsync(follow, arguments, cancellationToken, need.Kind == "Attacked" ? null : patience);
                    var (outcome, message) = Read(result);
                    log($"  plan: {message}");
                    inbox.Played([$"By its plan, NPC {id}: {message}"]);
                    if (outcome is "AskAgent" or "NoPlan" || result.IsError)
                    {
                        handedBack.Add(id);
                        continue;
                    }
                }
                played.Add(id);
            }
            inbox.PlayedByPlan(need, played, handedBack);
        }
        // The model reads what was done above, not as calls of its own
        desk.Forget(o => o.Tool == FollowTool);
        return true;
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
