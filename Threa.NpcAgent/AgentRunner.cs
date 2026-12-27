using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading.Channels;
using System.Text.Json;

namespace Threa.NpcAgent;

/// <summary>How the runner paces itself; the tests make it quick.</summary>
public sealed record AgentPace
{
    /// <summary>How long a proposal's call may take before the agent goes on without its answer.</summary>
    public TimeSpan ProposalPatience { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How long an NPC may take over its plan before the agent goes on.</summary>
    public TimeSpan PlanPatience { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>How long to gather what happens at the same moment before deciding.</summary>
    public TimeSpan Settle { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>The first wait before trying a model that failed again; it doubles, up to 2 minutes.</summary>
    public TimeSpan ModelRetry { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>The first wait before calling a table that failed again; it doubles, up to 30 s.</summary>
    public TimeSpan TableRetry { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan ModelWait(int failures) => Grow(ModelRetry, failures, TimeSpan.FromMinutes(2));

    /// <summary>How long a model that failed at that many decisions in a row is left alone.</summary>
    public TimeSpan RestAfter(int failures) => Grow(ModelRetry, failures, TimeSpan.FromMinutes(15));

    public TimeSpan TableWait(int failures) => Grow(TableRetry, failures, TimeSpan.FromSeconds(30));

    private static TimeSpan Grow(TimeSpan first, int failures, TimeSpan most) =>
        TimeSpan.FromSeconds(Math.Min(most.TotalSeconds, first.TotalSeconds * Math.Pow(2, Math.Min(failures, 20) - 1)));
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
    private const string Waiting = "Waiting for something to decide";
    private const int WaitMinutes = 10;
    private const int MaxInstructions = 30;
    private const int MaxNpcsReadAhead = 8;

    /// <summary>How often models that won't answer something are asked before the NPCs go without.</summary>
    private const int MaxRefusals = 3;

    /// <summary>The needs an NPC answers by what it can do and see: those are read before the model is asked.</summary>
    private static readonly HashSet<string> ReadAhead = new(StringComparer.Ordinal)
    {
        "NpcPhase", "Attacked", "PowerOffer", "CalledStep", "Sighted", "AttackCancelled", "SideChanged",
    };

    /// <summary>What is read of each such NPC, and what each tool calls the NPC's id.</summary>
    public static readonly IReadOnlyList<(string Tool, string IdName)> NpcReads = [("get_npc", "characterId"), ("get_surroundings", "npcId")];

    private readonly ITable _table;
    private readonly string _systemPrompt;
    private readonly Action<string> _log;
    private readonly AgentPace _pace;
    private readonly SpendMeter _spend;
    private readonly ModelLine _models;
    private readonly Channel<Action<Inbox>> _arrivals = Channel.CreateUnbounded<Action<Inbox>>();
    private readonly List<(int Number, string Text)> _instructions = [];

    /// <summary>What the model followed and the GM took back since: its notes may still say it.</summary>
    private readonly List<(int Number, string Text)> _takenBack = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, string> _pageInstructions = [];
    private readonly StatusReporter _status;
    private int _lastInstruction;
    private string _notes = "";

    /// <param name="models">The model to ask, then the ones to fall back to.</param>
    /// <param name="spend">Counts what the models cost; null for no limit.</param>
    public AgentRunner(ITable table, IReadOnlyList<ChatModel> models, string systemPrompt, Action<string> log,
        AgentPace? pace = null, SpendMeter? spend = null)
    {
        _table = table;
        _systemPrompt = systemPrompt;
        _log = log;
        _pace = pace ?? new AgentPace();
        _spend = spend ?? new SpendMeter(null);
        _models = new ModelLine(models, _spend, _pace, log, Wake);
        _status = new StatusReporter(table, new AgentStatus(models[0].Label, Waiting, null, 0, _spend.Limit), _pace.TableWait);
    }

    /// <summary>The model to ask, then the ones to fall back to.</summary>
    public IReadOnlyList<ChatModel> Models
    {
        get => _models.All;
        set
        {
            _models.Use(value);
            _status.Update(s => s with { Model = value[0].Label });
        }
    }

    /// <summary>The most this run may cost, in US dollars; null for no limit.</summary>
    public decimal? SpendLimit
    {
        get => _spend.Limit;
        set
        {
            _spend.Limit = value;
            _status.Update(s => s with { SpendLimit = value });
            Wake();
        }
    }

    public decimal Spent => _spend.Spent;

    /// <summary>Has the agent look again at what it has to decide: a model may be there for it now.</summary>
    private void Wake() => _arrivals.Writer.TryWrite(_ => { });

    /// <summary>Tells the agent what the GM wants. It can't be seen at the table.</summary>
    public void Instruct(string instruction) => Instruct(instruction, null);

    /// <param name="pageId">The instruction's id on the GM page, when the GM gave it there.</param>
    private void Instruct(string instruction, string? pageId)
    {
        var number = Interlocked.Increment(ref _lastInstruction);
        if (pageId is not null)
            _pageInstructions[number] = pageId;
        _arrivals.Writer.TryWrite(inbox => inbox.Add(number, instruction));
    }

    /// <summary>Plays until cancelled.</summary>
    /// <exception cref="TableKeyException">The table's key isn't accepted (any more).</exception>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var tools = await RetryTableAsync(_table.GetToolsAsync, stop.Token);
        var desk = new ProposalDesk(_table, OnOutcome, _pace.ProposalPatience, stop.Token);
        // The agent waits, follows plans and reports how it is itself
        var decider = new Decider(_systemPrompt, [.. tools.Where(t => t.Definition.Name is not (WaitTool or PlanPlay.FollowTool or StatusReporter.ReportTool))], desk, _spend, _log);
        _log($"At the table, playing with {string.Join(", then ", Models.Select(m => m.Name))}.");

        var watching = WatchAsync(stop.Token);
        // An older Threa doesn't show it
        var reporting = tools.Any(t => t.Definition.Name == StatusReporter.ReportTool) ? _status.RunAsync(stop.Token) : Task.CompletedTask;
        try
        {
            await DecideAsWantedAsync(decider, desk, tools.ToDictionary(t => t.Definition.Name, StringComparer.Ordinal), stop.Token);
        }
        finally
        {
            await stop.CancelAsync();
            _models.Dispose();
            try
            {
                await Task.WhenAll(reporting, watching);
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
        _log($"  {outcome.Tool} {outcome.Arguments}: {(outcome.Result.IsError ? outcome.Result.Text : outcome.Result.Outcome ?? "answered")}");
        _arrivals.Writer.TryWrite(inbox => inbox.Add(outcome));
    }

    /// <summary>Waits at the table, over and over, and passes on what comes up.</summary>
    private async Task WatchAsync(CancellationToken cancellationToken)
    {
        try
        {
            string? cursor = null;
            var failures = 0;
            while (true)
            {
                if (failures > 0)
                    await Task.Delay(_pace.TableWait(failures), cancellationToken);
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
                    await RetryTableAsync(_table.GetToolsAsync, cancellationToken);
                    _log("Threa is back.");
                    failures++;
                    StartOver("The connection to Threa was lost for a while. Proposals that were waiting for the GM are " +
                              "withdrawn; some of what is listed as new you may have answered. get_table_log has what you missed.");
                    continue;
                }

                if (result.IsError)
                {
                    _log($"{WaitTool}: {result.Text}");
                    // The same again first: without the cursor, all that was answered would be news again
                    if (++failures > 1 && cursor is not null)
                        StartOver("The wait for the table started over: some of what is listed as new you may have answered.");
                    continue;
                }
                failures = 0;
                var turn = TakeInstructions(TurnResult.Parse(result.Text));
                cursor = turn.Cursor;
                foreach (var need in (turn.Needs ?? []).Where(n => n.IsNew))
                    _log($"{need.Kind}: {need.Message}");
                if (turn.Needs is not null)
                    _arrivals.Writer.TryWrite(inbox => inbox.Add(turn));
            }

            // Threa may have restarted, which forgets the proposals and what a cursor stands for
            void StartOver(string note)
            {
                cursor = null;
                _status.Repeat();
                _arrivals.Writer.TryWrite(inbox =>
                {
                    inbox.StartOver();
                    inbox.Add(Note(note));
                });
            }
        }
        catch (Exception ex)
        {
            // Whatever ends the watch ends the run
            _arrivals.Writer.TryComplete(ex);
            throw;
        }
    }

    /// <summary>Takes what the GM wrote on the table page out of what is open, each once.</summary>
    private TurnResult TakeInstructions(TurnResult turn)
    {
        foreach (var need in turn.Needs ?? [])
        {
            if (need is not { Kind: TurnNeed.Instruction, InstructionId: { } id } || _pageInstructions.Values.Contains(id))
                continue;
            _log($"From the GM page: {need.Message}");
            Instruct(need.Message, id);
        }
        if (turn.Needs is not null)
        {
            // The page shows what still holds: the GM may have removed one
            var open = turn.Needs.Select(n => n.InstructionId).ToHashSet();
            var gone = _pageInstructions.Where(i => !open.Contains(i.Value)).Select(i => i.Key).ToHashSet();
            _arrivals.Writer.TryWrite(inbox =>
            {
                inbox.RemoveInstructions(gone);
                _takenBack.AddRange(_instructions.Where(i => gone.Contains(i.Number)));
                _instructions.RemoveAll(i => gone.Contains(i.Number));
            });
        }
        return turn with { Needs = turn.Needs?.Where(n => n.Kind != TurnNeed.Instruction).ToList() };
    }

    private static TurnResult Note(string message) => new("Decide", null, [new TurnNeed(Inbox.Interrupted, message, IsNew: true)]);

    private async Task DecideAsWantedAsync(Decider decider, ProposalDesk desk, IReadOnlyDictionary<string, TableTool> tools,
        CancellationToken cancellationToken)
    {
        var inbox = new Inbox();
        var tryAgainIn = Timeout.InfiniteTimeSpan;
        var refusals = 0;
        var playingSafe = false;
        while (true)
        {
            await WaitForArrivalAsync(tryAgainIn, cancellationToken);
            await Task.Delay(_pace.Settle, cancellationToken);
            TakeArrivals();
            tryAgainIn = Timeout.InfiniteTimeSpan;
            if (!inbox.CallsForDecision)
            {
                NothingLeft();
                continue;
            }

            var refused = false;
            try
            {
                desk.FollowsInstruction = false;
                await FollowPlansAsync(modelIsDown: false);
                if (!inbox.CallsForDecision)
                {
                    NothingLeft();
                    continue;
                }

                var decided = false;
                HashSet<ChatModel> asked = [];
                while (inbox.CallsForDecision && _models.Available.FirstOrDefault(m => !asked.Contains(m)) is { } model)
                {
                    asked.Add(model);
                    _status.Update(s => s with { Model = model.Label, Doing = "Deciding what the NPCs do" });
                    // The GM's word may take several steps, each waiting for the one before to be approved
                    desk.FollowsInstruction = inbox.Instructions.Count > 0 || inbox.Outcomes.Any(o => o.FollowUp);
                    try
                    {
                        await DecideAsync(decider, model, inbox, desk, cancellationToken);
                        decided = true;
                        break;
                    }
                    catch (ModelFailedException ex)
                    {
                        _log(ex.Message);
                        refused |= ex.IsLasting;
                        // One that refused this may well do the next thing
                        if (!ex.IsLasting)
                            _models.Failed(model);
                        // It may have taken its time to fail, and the table didn't wait
                        TakeArrivals();
                        await FollowPlansAsync(modelIsDown: false);
                    }
                }
                if (decided)
                {
                    playingSafe = false;
                    // An instruction came before the plans; those it left alone still have their turn
                    var left = inbox.Instructions.Count > 0 ? PlanPlay.LeftBy(inbox, desk) : [];
                    Done();
                    if (left.Count > 0)
                    {
                        inbox.ClearBut(left);
                        tryAgainIn = TimeSpan.Zero;
                    }
                    continue;
                }
                if (!inbox.CallsForDecision)
                {
                    NothingLeft();
                    continue;
                }

                if (!playingSafe)
                    _log("No model has decided this: the NPCs play safe (passive defenses, no buy-backs, plain called rolls) until one does.");
                playingSafe = true;
                _status.Update(s => s with { Doing = "No model answers: the NPCs play safe", Spent = Spent });
                desk.FollowsInstruction = false;
                await FollowPlansAsync(modelIsDown: true);
                await SafePlay.PlayAsync(inbox, desk, tools, _log, cancellationToken);
            }
            catch (TableUnavailableException)
            {
                // The watch reports it and starts over, which brings what is open back here;
                // what isn't the table's to repeat (outcomes, instructions) stays in the inbox
                tryAgainIn = _pace.ModelRetry;
                continue;
            }

            // A model that is down says when it is back; one that is there and refuses is asked a few times
            if (!inbox.CallsForDecision)
                NothingLeft();
            else if (refused)
                tryAgainIn = CountRefusal();
        }

        // What comes up while the NPCs follow their plans may be for their plans too
        async Task FollowPlansAsync(bool modelIsDown)
        {
            while (await PlanPlay.PlayAsync(inbox, desk, _table, tools, _pace.PlanPatience, _log, modelIsDown, cancellationToken))
                TakeArrivals();
        }

        TimeSpan CountRefusal()
        {
            if (++refusals < MaxRefusals)
                return _pace.ModelWait(refusals);
            _log("Giving up on this one: the NPCs do nothing about it.");
            var refused = string.Join(" ", inbox.Instructions.Select(i => $"\"{i.Text}\""));
            _status.Update(s => s with
            {
                Message = refused.Length > 0
                    ? $"The models refused this, so I let it go; put it differently if you still want it: {refused}"
                    : "The models refused to decide something, so I let it go."
            });
            Done();
            return Timeout.InfiniteTimeSpan;
        }

        void TakeArrivals()
        {
            while (_arrivals.Reader.TryRead(out var arrive))
                arrive(inbox);
            var past = inbox.TakePast();
            desk.Forget(call => past.Any(need => SafePlay.IsAbout(call, need)));
        }

        void Done()
        {
            inbox.Clear();
            NothingLeft();
        }

        void NothingLeft()
        {
            refusals = 0;
            playingSafe &= _models.Available.Count == 0;
            if (!playingSafe)
                _status.Update(s => s with { Doing = Waiting, Spent = Spent });
            desk.Forget(_ => true);
        }
    }

    /// <exception cref="ModelFailedException">The model made no decision.</exception>
    private async Task DecideAsync(Decider decider, ChatModel model, Inbox inbox, ProposalDesk desk, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var decision = await decider.DecideAsync(model, await DescribeAsync(inbox, desk, cancellationToken), cancellationToken);
        _models.Answered(model);
        if (decision.Notes is { } notes && notes != _notes)
        {
            _notes = notes;
            _log($"  notes: {notes.ReplaceLineEndings(" ")}");
        }
        _takenBack.Clear();
        _instructions.AddRange(inbox.Instructions);
        _instructions.RemoveAll(i => decision.DoneInstructions.Contains(i.Number));
        foreach (var number in decision.DoneInstructions)
        {
            if (_pageInstructions.TryGetValue(number, out var id))
                _status.Done(id);
        }
        if (_instructions.Count > MaxInstructions)
            _instructions.RemoveRange(0, _instructions.Count - MaxInstructions);
        if (decision.Text.Length > 0)
        {
            _log($"{model.Name}: {decision.Text}");
            _status.Update(s => s with { Message = decision.Text });
        }
        var cost = model.Prices is null ? "" : string.Create(CultureInfo.InvariantCulture, $", ${decision.Cost:0.000}");
        _log(string.Create(CultureInfo.InvariantCulture,
            $"  ({model.Name}: {decision.ModelCalls} answers in {watch.Elapsed.TotalSeconds:0.0} s, {decision.InputTokens:N0} tokens in, " +
            $"{decision.CachedInputTokens:N0} of them cached, {decision.OutputTokens:N0} out{cost}; ${Spent:0.00} this run)"));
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

    /// <summary>What the model is told: everything it needs, since it remembers nothing but its notes.</summary>
    private async Task<string> DescribeAsync(Inbox inbox, ProposalDesk desk, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        Section("The GM's earlier instructions to you, by number (name in end_turn those that are done)",
            _instructions.Select(i => $"{i.Number}: {i.Text}"));
        Section("No longer in force, whatever your notes say: the GM took these instructions back",
            _takenBack.Select(i => $"{i.Number}: {i.Text}"));
        Section("The GM's NEW instructions to you, by number", inbox.Instructions.Select(i => $"{i.Number}: {i.Text}"));
        Section("What you already did about the below, before you were interrupted: don't do it twice",
            desk.Settled.Select(o => $"{o.Tool} {o.Arguments}: {o.Result.Text}"));
        Section("Your notes from your last turn", _notes.Length > 0 ? [_notes] : []);
        Section("What just happened or needs an answer", inbox.News.Select(Describe));
        Section("Open since before (you may have answered these already)", inbox.StillOpen.Select(Describe));
        Section("What the program did for the NPCs without asking you", inbox.Plays);
        Section("What came of your proposals", inbox.Outcomes.Select(o => $"{o.Tool} {o.Arguments}: {o.Result.Text}"));
        Section("Your proposals the GM hasn't answered", desk.Waiting.Select(w => $"{w.Tool} {w.Arguments}"));

        var npcs = inbox.News.Where(n => ReadAhead.Contains(n.Kind)).SelectMany(n => n.NpcIds ?? []).Distinct()
            .Take(MaxNpcsReadAhead).ToList();
        var state = ReadAsync("get_table_state", null);
        var sheets = npcs.Select(id => (Id: id, Reads: NpcReads.Select(r => ReadAsync(r.Tool, new Dictionary<string, object?> { [r.IdName] = id })).ToList())).ToList();
        await Task.WhenAll([state, .. sheets.SelectMany(s => s.Reads)]);
        Section("The table now (get_table_state; it is newer than anything above)", [await state]);
        foreach (var (id, reads) in sheets)
            Section($"NPC {id} now ({string.Join(", then ", NpcReads.Select(r => r.Tool))})", await Task.WhenAll(reads));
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

        async Task<string> ReadAsync(string tool, IDictionary<string, object?>? arguments)
        {
            var result = await _table.CallAsync(tool, arguments, cancellationToken);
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
                await Task.Delay(_pace.TableWait(tried), cancellationToken);
            }
        }
    }
}
