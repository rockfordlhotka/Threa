using System.Text.Json.Nodes;

namespace Threa.NpcAgent;

/// <summary>
/// Keeps the round moving while no model can be asked: a passive defense, no buy-back, and called
/// rolls without a boost. Everything else waits for the GM or for a model.
/// </summary>
public static class SafePlay
{
    /// <exception cref="TableUnavailableException">Threa can't be reached.</exception>
    public static async Task PlayAsync(Inbox inbox, ProposalDesk desk, IReadOnlyDictionary<string, TableTool> tools,
        Action<string> log, CancellationToken cancellationToken)
    {
        foreach (var need in inbox.News.ToList())
        {
            if (Answers(need) is not { } answers || !tools.TryGetValue(answers.Tool, out var tool))
                continue;
            var plays = await Task.WhenAll(answers.Calls.Select(async arguments =>
            {
                bool IsThis(string calledTool, string calledArguments) =>
                    calledTool == answers.Tool && answers.Keys.All(key => HasValue(calledArguments, key, arguments[key]));

                // The model may have answered it before it broke off
                if (desk.Settled.Concat(inbox.Outcomes).Any(o => !o.Result.CameToNothing && IsThis(o.Tool, o.Arguments)))
                    return (IsAnswered: true, Play: null);
                // What the GM is looking at may still be rejected
                if (desk.Waiting.Any(w => IsThis(w.Tool, w.Arguments)))
                    return (IsAnswered: false, Play: null);
                var result = await desk.CallAsync(tool, arguments, cancellationToken);
                var text = $"{answers.Tool} {ProposalDesk.Describe(arguments)}";
                log($"  {text} (playing safe){(result.IsError ? $" - refused: {result.Text}" : "")}");
                // There is nothing safer to try when this comes to nothing
                return (IsAnswered: true, Play: (string?)$"{text}: {result.Text}");
            }));
            inbox.Played(plays.Select(p => p.Play).OfType<string>().Select(p => $"Playing safe, as you couldn't be asked: {p}"));
            if (!plays.All(p => p.IsAnswered))
                continue;
            inbox.Remove(need);
            desk.Forget(o => answers.Calls.Any(c => o.Tool == answers.Tool && answers.Keys.All(key => HasValue(o.Arguments, key, c[key]))));
        }
    }

    /// <summary>True when the call was about one of the need's NPCs, or about its attack.</summary>
    public static bool IsAbout(ProposalOutcome call, TurnNeed need) =>
        (need.InteractionId is not null && HasValue(call.Arguments, "interactionId", need.InteractionId))
        || Npcs(need).Any(id => HasValue(call.Arguments, "npcId", id));

    private static bool HasValue(string arguments, string key, object? value) =>
        string.Equals(JsonNode.Parse(arguments)?[key]?.ToString(), value?.ToString(), StringComparison.OrdinalIgnoreCase);

    private static (string Tool, string[] Keys, IReadOnlyList<Dictionary<string, object?>> Calls)? Answers(TurnNeed need) => need switch
    {
        { Kind: "Attacked", InteractionId: { } attack } =>
            ("defend", ["interactionId"], [new() { ["interactionId"] = attack, ["defense"] = "Passive" }]),
        { Kind: "BuyBackCall" } =>
            ("buy_back_time", ["npcId"], [.. Npcs(need).Select(id => new Dictionary<string, object?> { ["npcId"] = id, ["phases"] = 0 })]),
        { Kind: "RollCall", CallId: { } call } =>
            ("answer_roll_call", ["callId", "npcId"], [.. Npcs(need).Select(id => new Dictionary<string, object?> { ["callId"] = call, ["npcId"] = id })]),
        _ => null,
    };

    private static IReadOnlyList<int> Npcs(TurnNeed need) => need.NpcIds ?? [];
}
