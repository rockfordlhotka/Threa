using Microsoft.Extensions.AI;

namespace Threa.NpcAgent;

/// <summary>
/// The models in the order they are asked: the chosen one, its fallback, and so on. One that fails
/// isn't asked for decisions until it has answered a small question, so that a dead or hanging
/// server holds up the table once and not each time.
/// </summary>
/// <param name="spend">Says which models may still be asked.</param>
/// <param name="pace">How long to wait between the small questions.</param>
/// <param name="log">Takes what the GM should know.</param>
/// <param name="changed">Called when a model can be asked again.</param>
public sealed class ModelLine(IReadOnlyList<ChatModel> models, SpendMeter spend, AgentPace pace, Action<string> log, Action changed)
    : IDisposable
{
    private sealed class Standing(ChatModel model)
    {
        public ChatModel Model => model;
        public bool IsDown { get; set; }
        public int Failures { get; set; }
    }

    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _stop = new();
    private List<Standing> _line = [.. models.Select(m => new Standing(m))];
    private decimal? _toldLimit;

    public IReadOnlyList<ChatModel> All
    {
        get
        {
            lock (_lock)
                return [.. _line.Select(s => s.Model)];
        }
    }

    /// <summary>The models that can be asked now, the preferred one first.</summary>
    public IReadOnlyList<ChatModel> Available
    {
        get
        {
            List<ChatModel> up;
            lock (_lock)
                up = [.. _line.Where(s => !s.IsDown).Select(s => s.Model)];
            var affordable = up.Where(spend.CanAsk).ToList();
            if (affordable.Count < up.Count && spend.Limit is { } limit && _toldLimit != limit)
            {
                _toldLimit = limit;
                log(FormattableString.Invariant($"The spending limit of ${limit:0.00} is reached: {string.Join(" and ", up.Except(affordable).Select(m => m.Name))} won't be asked any more. Type \"limit <dollars>\" to raise it."));
            }
            return affordable;
        }
    }

    /// <summary>Uses other models from the next decision on.</summary>
    public void Use(IReadOnlyList<ChatModel> models)
    {
        lock (_lock)
            _line = [.. models.Select(m => new Standing(m))];
        changed();
    }

    /// <summary>The model made a decision.</summary>
    public void Answered(ChatModel model)
    {
        lock (_lock)
        {
            if (Find(model) is { } standing)
                standing.Failures = 0;
        }
    }

    /// <summary>The model can't be reached or didn't answer in time: leaves it out until it answers again.</summary>
    public void Failed(ChatModel model)
    {
        Standing? standing;
        lock (_lock)
        {
            standing = Find(model);
            if (standing is null or { IsDown: true })
                return;
            standing.IsDown = true;
            standing.Failures++;
        }
        _ = AskUntilBackAsync(standing, _stop.Token);
    }

    private Standing? Find(ChatModel model) => _line.FirstOrDefault(s => ReferenceEquals(s.Model, model));

    private async Task AskUntilBackAsync(Standing standing, CancellationToken stop)
    {
        try
        {
            // One that answers the small question but keeps failing at decisions is given longer rests
            await Task.Delay(pace.RestAfter(standing.Failures), stop);
            for (var tried = 1; IsInLine(standing); tried++)
            {
                if (spend.CanAsk(standing.Model) && await AnswersAsync(standing.Model, stop))
                {
                    lock (_lock)
                        standing.IsDown = false;
                    log($"{standing.Model.Name} is back.");
                    changed();
                    return;
                }
                await Task.Delay(pace.ModelWait(tried), stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // the agent is stopping
        }
    }

    private bool IsInLine(Standing standing)
    {
        lock (_lock)
            return _line.Contains(standing);
    }

    private async Task<bool> AnswersAsync(ChatModel model, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(model.Timeout);
        try
        {
            // No small token limit: a model that thinks first may need more than the answer takes
            var response = await model.Client.GetResponseAsync([new ChatMessage(ChatRole.User, "Answer with OK.")],
                new ChatOptions { MaxOutputTokens = model.MaxOutputTokens }, timeout.Token);
            spend.Add(model, response.Usage);
            return true;
        }
        catch (Exception ex) when (!stop.IsCancellationRequested)
        {
            // One that turns the question down is there
            return !timeout.IsCancellationRequested && Decider.IsLasting(ex);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
