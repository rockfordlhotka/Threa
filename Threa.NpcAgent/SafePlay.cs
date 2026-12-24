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
            var results = await Task.WhenAll(answers.Calls.Select(async arguments =>
            {
                // The model may have answered it before it broke off
                if (desk.TakeAnswered(answers.Tool, arguments, answers.Key))
                    return null;
                var result = await desk.CallAsync(tool, arguments, cancellationToken, remember: false);
                var text = $"{answers.Tool} {ProposalDesk.Describe(arguments)}";
                log($"  {text} (playing safe){(result.IsError ? $" - refused: {result.Text}" : "")}");
                return $"{text}: {result.Text}";
            }));
            inbox.PlayedSafe(need, results.OfType<string>());
        }
    }

    private static (string Tool, string Key, IReadOnlyList<Dictionary<string, object?>> Calls)? Answers(TurnNeed need) => need switch
    {
        { Kind: "Attacked", InteractionId: { } attack } =>
            ("defend", "interactionId", [new() { ["interactionId"] = attack, ["defense"] = "Passive" }]),
        { Kind: "BuyBackCall" } =>
            ("buy_back_time", "npcId", [.. Npcs(need).Select(id => new Dictionary<string, object?> { ["npcId"] = id, ["phases"] = 0 })]),
        { Kind: "RollCall", CallId: { } call } =>
            ("answer_roll_call", "npcId", [.. Npcs(need).Select(id => new Dictionary<string, object?> { ["callId"] = call, ["npcId"] = id })]),
        _ => null,
    };

    private static IReadOnlyList<int> Npcs(TurnNeed need) => need.NpcIds ?? [];
}
