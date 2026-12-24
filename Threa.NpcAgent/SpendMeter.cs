using Microsoft.Extensions.AI;

namespace Threa.NpcAgent;

/// <summary>What a model's provider charges, in US dollars per million tokens.</summary>
public sealed record ModelPrices(decimal Input, decimal CachedInput, decimal CacheWrite, decimal Output)
{
    public decimal CostOf(UsageDetails usage)
    {
        // Input counts all of it, however it was read
        var cached = usage.CachedInputTokenCount ?? 0;
        var written = usage.AdditionalCounts?.TryGetValue("CacheCreationInputTokens", out var count) == true ? count : 0;
        var plain = Math.Max(0, (usage.InputTokenCount ?? 0) - cached - written);
        return (plain * Input + cached * CachedInput + written * CacheWrite + (usage.OutputTokenCount ?? 0) * Output) / 1_000_000m;
    }
}

/// <summary>
/// Adds up what this run's models cost, by the prices in the settings, and says when it is enough.
/// A model without prices is free.
/// </summary>
public sealed class SpendMeter(decimal? limit)
{
    private readonly Lock _lock = new();
    private decimal _spent;
    private decimal? _limit = limit;

    public decimal Spent
    {
        get
        {
            lock (_lock)
                return _spent;
        }
    }

    /// <summary>The most this run may cost, in US dollars; null for no limit. A decision under way is finished.</summary>
    public decimal? Limit
    {
        get
        {
            lock (_lock)
                return _limit;
        }
        set
        {
            lock (_lock)
                _limit = value;
        }
    }

    /// <summary>Counts an answer, and returns what it cost.</summary>
    public decimal Add(ChatModel model, UsageDetails? usage)
    {
        if (model.Prices is null || usage is null)
            return 0;
        var cost = model.Prices.CostOf(usage);
        lock (_lock)
            _spent += cost;
        return cost;
    }

    public bool CanAsk(ChatModel model)
    {
        lock (_lock)
            return model.Prices is null || _limit is not { } limit || _spent < limit;
    }
}
