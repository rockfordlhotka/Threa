using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Threa.NpcAgent;

/// <summary>What a decision came to.</summary>
/// <param name="Notes">The model's notes for its next decision; null when it left none.</param>
/// <param name="Text">What it said to the GM, if anything.</param>
public sealed record Decision(string? Notes, string Text, int ModelCalls, long InputTokens, long CachedInputTokens, long OutputTokens);

/// <summary>The model gave no usable answer; the message is safe to show.</summary>
public sealed class ModelFailedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Has a model make one decision: a new conversation, in which it calls the table's tools until it is done.
/// The loop is the agent's own, not the library's, so that calls from an answer that was cut off never run.
/// </summary>
public sealed class Decider(string systemPrompt, IReadOnlyList<TableTool> tools, ProposalDesk desk, Action<string> log)
{
    public const string EndTurn = "end_turn";

    /// <summary>The most times one decision asks the model.</summary>
    public const int MaxModelCalls = 12;

    private static readonly AIFunctionDeclaration EndTurnTool = AIFunctionFactory.CreateDeclaration(EndTurn,
        "Ends your turn. Call it together with your last actions, or by itself when there is nothing to do.",
        JsonSerializer.SerializeToElement(new
        {
            type = "object",
            properties = new
            {
                notes = new
                {
                    type = "string",
                    description = "What you want to remember for your next turn: plans, intentions, who is hunting whom. " +
                                  "It replaces your earlier notes. The table's state is given to you anew each time, so leave that out.",
                },
                message = new { type = "string", description = "Something the GM should know. Usually left out." },
            },
        }));

    private readonly Dictionary<string, TableTool> _tools = tools.ToDictionary(t => t.Definition.Name, StringComparer.Ordinal);

    /// <exception cref="ModelFailedException">The model can't be reached, refused, or gave no usable answer.</exception>
    public async Task<Decision> DecideAsync(ChatModel model, string situation, CancellationToken cancellationToken)
    {
        List<ChatMessage> conversation = [new(ChatRole.System, systemPrompt), new(ChatRole.User, situation)];
        var options = new ChatOptions
        {
            Tools = [.. tools.Select(t => t.Definition), EndTurnTool],
            MaxOutputTokens = model.MaxOutputTokens,
        };
        long input = 0, cached = 0, output = 0;
        string? notes = null;
        var text = "";

        for (var asked = 1; ; asked++)
        {
            var response = await AskAsync(model, conversation, options, cancellationToken);
            input += response.Usage?.InputTokenCount ?? 0;
            cached += response.Usage?.CachedInputTokenCount ?? 0;
            output += response.Usage?.OutputTokenCount ?? 0;
            if (response.FinishReason == ChatFinishReason.ContentFilter)
                throw new ModelFailedException($"{model.Name} refused to answer.");

            conversation.AddRange(response.Messages);
            if (!string.IsNullOrWhiteSpace(response.Text))
                text = response.Text.Trim();
            var calls = response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().ToList();
            var cutOff = response.FinishReason == ChatFinishReason.Length;
            if (cutOff && calls.Count == 0)
                throw new ModelFailedException($"{model.Name}'s answer was cut off at its token limit (MaxOutputTokens).");

            var ended = false;
            var results = cutOff
                ? [.. calls.Select(c => (Call: c, Result: new ToolResult(true, "Your answer was cut off, so none of its calls ran. Make fewer at a time.")))]
                : await RunAsync(calls, cancellationToken);
            if (!cutOff && calls.LastOrDefault(c => c.Name == EndTurn) is { } end)
            {
                notes = Argument(end, "notes") ?? notes;
                text = Argument(end, "message") ?? text;
                // A refused action deserves another look, even when the model thought it was done
                ended = results.All(r => !r.Result.IsError);
            }

            if (calls.Count == 0 || ended || asked == MaxModelCalls)
            {
                if (asked == MaxModelCalls && calls.Count > 0 && !ended)
                    log($"  {model.Name} was still busy after {asked} answers; the turn ends here.");
                return new Decision(notes, text, asked, input, cached, output);
            }
            conversation.Add(new ChatMessage(ChatRole.Tool,
                [.. results.Select(r => new FunctionResultContent(r.Call.CallId, (r.Result.IsError ? "Error: " : "") + r.Result.Text))]));
        }
    }

    private static async Task<ChatResponse> AskAsync(ChatModel model, List<ChatMessage> conversation, ChatOptions options,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(model.Timeout);
        try
        {
            return await model.Client.GetResponseAsync(conversation, options, timeout.Token);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ModelFailedException(timeout.IsCancellationRequested
                ? $"{model.Name} didn't answer within {model.Timeout.TotalSeconds:0} seconds."
                : $"{model.Name} failed: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Runs the calls of one answer. Different NPCs' calls run side by side; one NPC's run in the
    /// order given, since it may move before it attacks. The results are in the calls' order.
    /// </summary>
    private async Task<IReadOnlyList<(FunctionCallContent Call, ToolResult Result)>> RunAsync(
        IReadOnlyList<FunctionCallContent> calls, CancellationToken cancellationToken)
    {
        var results = new ToolResult[calls.Count];
        var groups = calls.Select((call, index) => (call, index))
            .GroupBy(c => Argument(c.call, "npcId") ?? $"call {c.index}");
        await Task.WhenAll(groups.Select(async group =>
        {
            foreach (var (call, index) in group)
                results[index] = await RunAsync(call, cancellationToken);
        }));
        return [.. calls.Select((call, index) => (call, results[index]))];
    }

    private async Task<ToolResult> RunAsync(FunctionCallContent call, CancellationToken cancellationToken)
    {
        if (call.Name == EndTurn)
            return new ToolResult(false, "Not ended yet: something above was refused. Fix it or let it go, then end your turn.");
        if (!_tools.TryGetValue(call.Name, out var tool))
            return new ToolResult(true, $"There is no tool named {call.Name}.");
        if (call.Exception is not null)
            return new ToolResult(true, "The arguments aren't valid JSON.");

        var arguments = call.Arguments ?? new Dictionary<string, object?>();
        var result = await desk.CallAsync(tool, arguments, cancellationToken);
        if (!tool.IsReadOnly || result.IsError)
            log($"  {call.Name} {ProposalDesk.Describe(arguments)}{(result.IsError ? $" - refused: {result.Text}" : "")}");
        return result;
    }

    private static string? Argument(FunctionCallContent call, string name) =>
        call.Arguments?.TryGetValue(name, out var value) == true && value?.ToString() is { Length: > 0 } text ? text : null;
}
