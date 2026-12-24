using System.Text;
using System.Threading.Channels;
using System.Text.Json;

namespace Threa.NpcAgent;

/// <summary>How the runner paces itself; the tests make it quick.</summary>
public sealed record AgentPace
{
    /// <summary>How long a proposal's call may take before the agent goes on without its answer.</summary>
    public TimeSpan ProposalPatience { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How long to gather what happens at the same moment before deciding.</summary>
    public TimeSpan Settle { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>How long to wait before asking a model that failed again.</summary>
    public TimeSpan ModelRetry { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>The first wait before calling a table that can't be reached again; it doubles, up to 30 s.</summary>
    public TimeSpan TableRetry { get; init; } = TimeSpan.FromSeconds(2);
}

/// <summary>
/// Plays the table's agent-run NPCs: waits for something to decide, has the model decide it, and
/// goes back to waiting. Waiting takes no model. Each decision is a new conversation built from the
/// table as it is now, so a long fight doesn't fill the model's context, and the model can change
/// between any two decisions.
/// </summary>
public sealed class AgentRunner
{
    public const string WaitTool = "wait_for_npc_turn";
    private const int WaitMinutes = 10;
    private const int MaxInstructions = 10;
    private const int MaxNpcsReadAhead = 8;

    /// <summary>The needs an NPC answers by what it can do and see: those are read before the model is asked.</summary>
    private static readonly HashSet<string> ReadAhead = new(StringComparer.Ordinal)
    {
        "NpcPhase", "Attacked", "PowerOffer", "CalledStep", "Sighted", "AttackCancelled", "SideChanged",
    };

    private readonly ITable _table;
    private readonly string _systemPrompt;
    private readonly Action<string> _log;
    private readonly AgentPace _pace;
    private readonly Channel<Action<Inbox>> _arrivals = Channel.CreateUnbounded<Action<Inbox>>();
    private readonly List<string> _instructions = [];
    private string _notes = "";
    private volatile ChatModel _model;

    public AgentRunner(ITable table, ChatModel model, string systemPrompt, Action<string> log, AgentPace? pace = null)
    {
        _table = table;
        _model = model;
        _systemPrompt = systemPrompt;
        _log = log;
        _pace = pace ?? new AgentPace();
    }

    /// <summary>The model that makes the next decision.</summary>
    public ChatModel Model
    {
        get => _model;
        set => _model = value;
    }

    /// <summary>Tells the agent what the GM wants. It can't be seen at the table.</summary>
    public void Instruct(string instruction) => _arrivals.Writer.TryWrite(inbox => inbox.Add(instruction));

    /// <summary>Plays until cancelled.</summary>
    /// <exception cref="TableKeyException">The table's key isn't accepted (any more).</exception>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var tools = await RetryTableAsync(_table.GetToolsAsync, stop.Token);
        var desk = new ProposalDesk(_table, OnOutcome, _pace.ProposalPatience, stop.Token);
        // The agent does the waiting itself
        var decider = new Decider(_systemPrompt, [.. tools.Where(t => t.Definition.Name != WaitTool)], desk, _log);
        _log($"At the table, playing with {_model.Name}.");

        var watching = WatchAsync(stop.Token);
        try
        {
            await DecideAsWantedAsync(decider, desk, stop.Token);
        }
        finally
        {
            await stop.CancelAsync();
            try
            {
                await watching;
            }
            catch (OperationCanceledException)
            {
                // stopping
            }
            catch (TableKeyException)
            {
                // DecideAsWantedAsync has thrown it, from the channel
            }
        }
    }

    private void OnOutcome(ProposalOutcome outcome)
    {
        _log($"  {outcome.Tool} {outcome.Arguments}: {(outcome.Result.IsError ? outcome.Result.Text : outcome.Outcome ?? "answered")}");
        _arrivals.Writer.TryWrite(inbox => inbox.Add(outcome));
    }

    /// <summary>Waits at the table, over and over, and passes on what comes up.</summary>
    private async Task WatchAsync(CancellationToken cancellationToken)
    {
        try
        {
            string? cursor = null;
            while (true)
            {
                var arguments = new Dictionary<string, object?> { ["waitMinutes"] = WaitMinutes };
                if (cursor is not null)
                    arguments["cursor"] = cursor;
                ToolResult result;
                try
                {
                    result = await _table.CallAsync(WaitTool, arguments, cancellationToken);
                }
                catch (TableUnavailableException ex)
                {
                    _log(ex.Message);
                    // Threa may have restarted, which forgets the proposals and what a cursor stands for: start over
                    await RetryTableAsync(_table.GetToolsAsync, cancellationToken);
                    _log("Threa is back.");
                    cursor = null;
                    _arrivals.Writer.TryWrite(inbox => inbox.ForgetTable());
                    continue;
                }

                if (result.IsError)
                {
                    _log($"{WaitTool}: {result.Text}");
                    cursor = null;
                    await Task.Delay(_pace.TableRetry, cancellationToken);
                    continue;
                }
                var turn = TurnResult.Parse(result.Text);
                cursor = turn.Cursor;
                if (turn.Needs is { Count: > 0 })
                    _arrivals.Writer.TryWrite(inbox => inbox.Add(turn));
            }
        }
        catch (Exception ex)
        {
            // Whatever ends the watch ends the run
            _arrivals.Writer.TryComplete(ex);
            throw;
        }
    }

    private async Task DecideAsWantedAsync(Decider decider, ProposalDesk desk, CancellationToken cancellationToken)
    {
        var inbox = new Inbox();
        var modelFailed = false;
        while (true)
        {
            await WaitForArrivalAsync(modelFailed ? _pace.ModelRetry : Timeout.InfiniteTimeSpan, cancellationToken);
            await Task.Delay(_pace.Settle, cancellationToken);
            while (_arrivals.Reader.TryRead(out var arrive))
                arrive(inbox);
            if (!inbox.CallsForDecision)
                continue;

            foreach (var need in inbox.News)
                _log($"{need.Kind}: {need.Message}");
            try
            {
                var situation = await DescribeAsync(inbox, desk, cancellationToken);
                var model = _model;
                var decision = await decider.DecideAsync(model, situation, cancellationToken);
                modelFailed = false;
                _notes = decision.Notes ?? _notes;
                KeepInstructions(inbox.Instructions);
                inbox.Clear();
                if (decision.Text.Length > 0)
                    _log($"{model.Name}: {decision.Text}");
                _log($"  ({decision.ModelCalls} answers, {decision.InputTokens:N0} tokens in, " +
                     $"{decision.CachedInputTokens:N0} of them cached, {decision.OutputTokens:N0} out)");
            }
            catch (ModelFailedException ex)
            {
                modelFailed = true;
                _log($"{ex.Message} Trying again in {_pace.ModelRetry.TotalSeconds:0} seconds; type \"model <name>\" to switch.");
            }
            catch (TableUnavailableException)
            {
                // The watch reports it and starts over, which brings what is open back here;
                // what isn't the table's to repeat (outcomes, instructions) stays in the inbox
                modelFailed = true;
            }
        }
    }

    /// <summary>Waits until something arrives or the time is up. Throws what ended the watch.</summary>
    private async Task WaitForArrivalAsync(TimeSpan limit, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(limit);
        try
        {
            await _arrivals.Reader.WaitToReadAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // time to try again
        }
    }

    private void KeepInstructions(IReadOnlyList<string> instructions)
    {
        _instructions.AddRange(instructions);
        if (_instructions.Count > MaxInstructions)
            _instructions.RemoveRange(0, _instructions.Count - MaxInstructions);
    }

    /// <summary>What the model is told: everything it needs, since it remembers nothing but its notes.</summary>
    private async Task<string> DescribeAsync(Inbox inbox, ProposalDesk desk, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        Section("The GM's earlier instructions to you, oldest first", _instructions);
        Section("The GM's NEW instructions to you", inbox.Instructions);
        Section("Your notes from your last turn", _notes.Length > 0 ? [_notes] : []);
        Section("What just happened or needs an answer", inbox.News.Select(Describe));
        Section("Open since before (you may have answered these already)", inbox.StillOpen.Select(Describe));
        Section("What came of your proposals", inbox.Outcomes.Select(o => $"{o.Tool} {o.Arguments}: {o.Result.Text}"));
        Section("Your proposals the GM hasn't answered", desk.Waiting.Select(w => $"{w.Tool} {w.Arguments}"));

        var npcs = inbox.News.Where(n => ReadAhead.Contains(n.Kind)).SelectMany(n => n.NpcIds ?? []).Distinct()
            .Take(MaxNpcsReadAhead).ToList();
        var state = ReadAsync("get_table_state", null);
        var sheets = npcs.Select(id => (Id: id, Sheet: ReadAsync("get_npc", id), Sees: ReadAsync("get_surroundings", id))).ToList();
        await Task.WhenAll([state, .. sheets.Select(s => s.Sheet), .. sheets.Select(s => s.Sees)]);
        Section("The table now (get_table_state; it is newer than anything above)", [await state]);
        foreach (var (id, sheet, sees) in sheets)
            Section($"NPC {id} now (get_npc, then get_surroundings)", [await sheet, await sees]);
        return text.ToString();

        void Section(string title, IEnumerable<string> lines)
        {
            var list = lines.ToList();
            if (list.Count == 0)
                return;
            text.Append("## ").AppendLine(title).AppendLine();
            foreach (var line in list)
                text.Append("- ").AppendLine(line);
            text.AppendLine();
        }

        async Task<string> ReadAsync(string tool, int? npcId)
        {
            var result = await _table.CallAsync(tool,
                npcId is { } id ? new Dictionary<string, object?> { ["npcId"] = id } : null, cancellationToken);
            return result.IsError ? $"{tool} was refused: {result.Text}" : result.Text;
        }
    }

    private static string Describe(TurnNeed need)
    {
        var text = new StringBuilder($"{need.Kind}: {need.Message}");
        if (need.NpcIds is { Count: > 0 })
            text.Append($" NpcIds: {string.Join(", ", need.NpcIds)}.");
        if (need.Phase is not null)
            text.Append($" Phase: {need.Phase}.");
        if (need.InteractionId is not null)
            text.Append($" InteractionId: {need.InteractionId}.");
        if (need.CallId is not null)
            text.Append($" CallId: {need.CallId}.");
        if (need.OfferId is not null)
            text.Append($" OfferId: {need.OfferId}.");
        if (need.Exchange is { ValueKind: JsonValueKind.Object } exchange)
            text.Append($" Exchange: {exchange.GetRawText()}");
        return text.ToString();
    }

    private async Task<T> RetryTableAsync<T>(Func<CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    {
        var wait = _pace.TableRetry;
        for (var tried = 1; ; tried++)
        {
            try
            {
                return await call(cancellationToken);
            }
            catch (TableUnavailableException ex)
            {
                if (tried == 1)
                    _log($"{ex.Message} Trying again until it answers.");
                await Task.Delay(wait, cancellationToken);
                wait = TimeSpan.FromSeconds(Math.Min(30, wait.TotalSeconds * 2));
            }
        }
    }
}
