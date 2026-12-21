using System;
using System.Collections.Generic;
using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics.Powers;

/// <summary>
/// The rules of outside sources (design/POWERS.md decision 23, "Built (stage 2d)"): another plane, a deity, a power
/// grid. A source is staff data (<see cref="PowerSource"/>, <see cref="PowerSourceEdit"/>); how it stands at a table is
/// that table's <see cref="PowerSourceState"/> (none: unlimited and connected). With a limit it holds an amount shared by
/// everything at the table drawing on it, which comes back over time on the table's clock, worked out when read as an
/// item pool's is. The GM cuts it off for the table (until restored, or until a game time) or for one character (a priest
/// out of favor); cut off, nothing draws on it and items recharging from it don't. Powers spend from it in stage 3
/// (<see cref="SpendRefusal"/>, <see cref="Spend"/>); suppression of what draws on it is stage 11's.
/// </summary>
public static class PowerSources
{
    /// <summary>The most a limited source may hold.</summary>
    public const int MaxAmount = 1_000_000;

    /// <summary>How many outages are kept per source (older ones are dropped: an item recharging over them counts them as connected).</summary>
    public const int OutagesKept = 20;

    /// <summary>Why <paramref name="id"/> can't be a source's id, or null.</summary>
    public static string? IdRefusal(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return "A source needs an id.";
        if (id.IndexOfAny(['"', '\\', ':', ',']) >= 0 || id.Trim() != id)
            return "A source's id can't hold quotes, backslashes, colons or commas, or start or end with a space.";
        return null;
    }

    /// <summary>
    /// What a limited source holds at the table's game time <paramref name="now"/>: its amount plus what came back since,
    /// up to its limit. Null for an unlimited one (no state, or no limit).
    /// </summary>
    public static int? Current(PowerSourceState? state, long now)
    {
        if (state?.Max is not { } max)
            return null;
        var current = Math.Clamp(state.Current, 0, Math.Max(0, max));
        if (state.RechargeAmount > 0 && state.RechargeSeconds > 0 && current < max && now > state.AsOfSeconds)
        {
            var periods = (now - state.AsOfSeconds) / state.RechargeSeconds;
            return (int)Math.Min(max, current + periods * (long)state.RechargeAmount);
        }
        return current;
    }

    /// <summary>The outage under way at <paramref name="now"/> in either list (the table's or the character's), or null.</summary>
    public static SourceOutage? CutOffAt(IEnumerable<SourceOutage>? tableOutages, IEnumerable<SourceOutage>? characterOutages, long now) =>
        tableOutages.At(now) ?? characterOutages.At(now);

    /// <summary>
    /// How many of the game seconds from <paramref name="from"/> to <paramref name="to"/> no outage in
    /// <paramref name="outages"/> covers: the time an item recharging from the source was connected.
    /// </summary>
    public static long ConnectedSeconds(IEnumerable<SourceOutage>? outages, long from, long to)
    {
        if (to <= from)
            return 0;
        var total = to - from;
        if (outages == null)
            return total;
        // The outages clipped to the span, merged where they overlap, subtracted
        var spans = outages
            .Select(o => (start: Math.Max(o.From, from), end: Math.Min(o.Until ?? long.MaxValue, to)))
            .Where(s => s.end > s.start)
            .OrderBy(s => s.start)
            .ToList();
        long covered = 0, reach = from;
        foreach (var (start, end) in spans)
        {
            var s = Math.Max(start, reach);
            if (end > s)
            {
                covered += end - s;
                reach = end;
            }
        }
        return total - covered;
    }

    /// <summary>
    /// The latest game time, no earlier than <paramref name="floor"/>, from which <paramref name="seconds"/> of connected
    /// time (no outage in <paramref name="outages"/> covering it) run up to <paramref name="to"/>: where an item pool's
    /// recharge period under way began (<see cref="ConnectedSeconds"/> the other way round).
    /// </summary>
    public static long ConnectedFrom(IEnumerable<SourceOutage>? outages, long to, long seconds, long floor)
    {
        if (seconds <= 0)
            return Math.Max(floor, to);
        // The outages clipped to the span, merged where they overlap, walked back from the end
        var spans = new List<(long start, long end)>();
        foreach (var (start, end) in (outages ?? [])
                     .Select(o => (start: Math.Max(o.From, floor), end: Math.Min(o.Until ?? long.MaxValue, to)))
                     .Where(s => s.end > s.start)
                     .OrderBy(s => s.start))
        {
            if (spans.Count > 0 && start <= spans[^1].end)
                spans[^1] = (spans[^1].start, Math.Max(spans[^1].end, end));
            else
                spans.Add((start, end));
        }
        long cursor = to, remaining = seconds;
        for (var i = spans.Count - 1; i >= 0; i--)
        {
            var gap = cursor - spans[i].end;
            if (gap >= remaining)
                return cursor - remaining;
            remaining -= gap;
            cursor = spans[i].start;
        }
        return Math.Max(floor, cursor - remaining);
    }

    /// <summary>
    /// A limited source's state holding <paramref name="amount"/> as of <paramref name="now"/> (things recharging from it
    /// drew it down, <see cref="Items.ItemSourceRecharge"/>), its outages kept. A recharge period of its own under way
    /// carries on, so a source drawn on every round still refills.
    /// </summary>
    public static PowerSourceState WithAmount(PowerSourceState state, int amount, long now)
    {
        // Never stored as of before it was (an item power partway through a time skip drawing from it after one later on)
        now = Math.Max(now, state.AsOfSeconds);
        var changed = Copy(state);
        var max = Math.Max(0, state.Max ?? 0);
        changed.Current = Math.Clamp(amount, 0, max);
        changed.AsOfSeconds = state.RechargeAmount > 0 && state.RechargeSeconds > 0 && now > state.AsOfSeconds
                              && Current(state, now) < max
            ? now - (now - state.AsOfSeconds) % state.RechargeSeconds
            : now;
        return changed;
    }

    /// <summary>
    /// <paramref name="state"/> with <see cref="PowerSourceState.LimitedSinceSeconds"/> set to <paramref name="now"/>: a
    /// limited source stored before that was kept, first read by <see cref="Items.ItemSourceRecharge.Settle"/>, owes
    /// nothing from before it (no backlog drawn at once after the deploy).
    /// </summary>
    public static PowerSourceState WithLimitedSince(PowerSourceState state, long now)
    {
        var changed = Copy(state);
        changed.LimitedSinceSeconds = now;
        return changed;
    }

    /// <summary>
    /// Why <paramref name="amount"/> can't be drawn from source <paramref name="sourceName"/> by a character, or null if
    /// it can: cut off at the table or for the character, or a limited source holding too little.
    /// </summary>
    public static string? SpendRefusal(string sourceName, PowerSourceState? state, IEnumerable<SourceOutage>? characterOutages,
        int amount, long now)
    {
        if (amount < 0)
            return "An amount drawn is 0 or more.";
        if (state?.Outages.At(now) != null)
            return $"{sourceName} is cut off here.";
        if (characterOutages.At(now) != null)
            return $"{sourceName} is cut off from this character.";
        if (Current(state, now) is { } current && current < amount)
            return $"{sourceName} has only {current} left ({amount} needed).";
        return null;
    }

    /// <summary>
    /// The state after drawing <paramref name="amount"/> at <paramref name="now"/>: a limited source's amount goes down
    /// (<see cref="WithAmount"/>: its own recharge period under way carries on); an unlimited one doesn't change (null
    /// stays null).
    /// </summary>
    /// <exception cref="InvalidOperationException">It can't (<see cref="SpendRefusal"/>).</exception>
    public static PowerSourceState? Spend(string sourceName, PowerSourceState? state, IEnumerable<SourceOutage>? characterOutages,
        int amount, long now)
    {
        if (SpendRefusal(sourceName, state, characterOutages, amount, now) is { } refusal)
            throw new InvalidOperationException(refusal);
        if (Current(state, now) is not { } current)
            return state;
        // As things recharging from it draw it down: its own recharge period under way carries on
        return WithAmount(state!, current - amount, now);
    }

    /// <summary>
    /// Why a limit can't be set, or null: a limit of 1 to <see cref="MaxAmount"/> (or none), an amount within it, and a
    /// rate given as both how much and how often (or neither).
    /// </summary>
    public static string? LimitRefusal(int? max, int current, int rechargeAmount, int rechargeSeconds)
    {
        if (max is { } m && (m < 1 || m > MaxAmount))
            return $"A source's limit is 1 to {MaxAmount:N0}, or none.";
        if (max is { } limit && (current < 0 || current > limit))
            return $"A source holds 0 to its limit ({limit}).";
        if (rechargeAmount < 0 || rechargeSeconds < 0)
            return "A source's recharge can't be negative.";
        if ((rechargeAmount > 0) != (rechargeSeconds > 0))
            return "A source that recharges needs how much and how often.";
        return null;
    }

    /// <summary>The state with its limit set (null: unlimited), its amount as of <paramref name="now"/>; its outages kept.</summary>
    public static PowerSourceState? WithLimit(PowerSourceState? state, int? max, int current, int rechargeAmount, int rechargeSeconds, long now)
    {
        if (LimitRefusal(max, current, rechargeAmount, rechargeSeconds) is { } refusal)
            throw new ArgumentException(refusal);
        var outages = state?.Outages ?? [];
        if (max == null && outages.Count == 0)
            return null;
        return new PowerSourceState
        {
            Max = max,
            Current = max == null ? 0 : current,
            AsOfSeconds = now,
            RechargeAmount = max == null ? 0 : rechargeAmount,
            RechargeSeconds = max == null ? 0 : rechargeSeconds,
            // Items recharging from it owe it only what they gain from now (default): the GM's amount stands, whatever they
            // gained before the GM set it is theirs (for nothing, from an unlimited source or the amount it replaces). The
            // same limit and amount (the GM changing only its rate) keep what they owe
            LimitedSinceSeconds = max == null ? null
                : state?.Max == max && Current(state, now) == current ? state!.LimitedSinceSeconds ?? now
                : now,
            Outages = [.. outages]
        };
    }

    /// <summary>
    /// The outages after cutting the source off at <paramref name="now"/> until <paramref name="until"/> (null: until
    /// restored). One already under way is replaced by the new end. Only the newest <see cref="OutagesKept"/> are kept.
    /// </summary>
    public static List<SourceOutage> CutOff(IEnumerable<SourceOutage>? outages, long now, long? until)
    {
        if (until is { } end && end <= now)
            throw new ArgumentException("A source is cut off until a time still to come.");
        var list = (outages ?? []).Select(o => new SourceOutage { From = o.From, Until = o.Until }).ToList();
        if (list.At(now) is { } running)
            running.Until = until;
        else
            list.Add(new SourceOutage { From = now, Until = until });
        return Trim(list);
    }

    /// <summary>The outages after restoring the source at <paramref name="now"/>: one under way ends now (one not begun yet stays).</summary>
    public static List<SourceOutage> Restore(IEnumerable<SourceOutage>? outages, long now)
    {
        var list = (outages ?? []).Select(o => new SourceOutage { From = o.From, Until = o.Until }).ToList();
        foreach (var outage in list.Where(o => o.Covers(now)))
            outage.Until = now;
        list.RemoveAll(o => o.Until is { } until && until <= o.From);
        return Trim(list);
    }

    /// <summary>The state with these outages (null when nothing is left to keep: unlimited and never cut off).</summary>
    public static PowerSourceState? WithOutages(PowerSourceState? state, List<SourceOutage> outages)
    {
        if (state?.Max == null && outages.Count == 0)
            return null;
        var changed = state == null ? new PowerSourceState() : Copy(state);
        changed.Outages = outages;
        return changed;
    }

    /// <summary>"Unlimited", "7 / 10 (+1 every 10 min)", with "cut off" or "cut off until ..." when it is at <paramref name="now"/>.</summary>
    public static string Describe(PowerSourceState? state, long now)
    {
        var text = Current(state, now) is { } current
            ? $"{current} / {state!.Max}" + (state.RechargeAmount > 0 ? $" (+{state.RechargeAmount} every {DescribeSeconds(state.RechargeSeconds)})" : "")
            : "Unlimited";
        if (state?.Outages.At(now) is { } outage)
            text += outage.Until is { } until ? $", cut off for {DescribeSeconds(until - now)}" : ", cut off";
        return text;
    }

    /// <summary>"30 s", "10 min", "2 h 30 min", "1 d 1 h": the largest unit, then the next one when there is a rest (rounded down).</summary>
    public static string DescribeSeconds(long seconds) => seconds switch
    {
        >= 86_400 => Two(seconds / 86_400, "d", seconds % 86_400 / 3_600, "h"),
        >= 3_600 => Two(seconds / 3_600, "h", seconds % 3_600 / 60, "min"),
        >= 60 => Two(seconds / 60, "min", seconds % 60, "s"),
        _ => $"{Math.Max(0, seconds)} s"
    };

    private static string Two(long first, string firstUnit, long second, string secondUnit) =>
        second == 0 ? $"{first} {firstUnit}" : $"{first} {firstUnit} {second} {secondUnit}";

    /// <summary>How long the GM's controls offer to cut a source off for (game seconds; 0: until restored).</summary>
    public static readonly IReadOnlyList<(long Seconds, string Label)> CutOffChoices =
    [
        (0, "until restored"),
        (10 * 60, "for 10 minutes"),
        (60 * 60, "for an hour"),
        (24 * 60 * 60, "for a day"),
        (7 * 24 * 60 * 60, "for a week")
    ];

    /// <summary>
    /// <paramref name="state"/> with every time in it moved by <paramref name="seconds"/>: a table's state put on a
    /// character's clock (<see cref="CharacterEdit.TableSource"/>).
    /// </summary>
    public static PowerSourceState Shifted(PowerSourceState state, long seconds)
    {
        var shifted = Copy(state);
        if (seconds == 0)
            return shifted;
        shifted.AsOfSeconds += seconds;
        if (shifted.LimitedSinceSeconds is { } since)
            shifted.LimitedSinceSeconds = since + seconds;
        foreach (var outage in shifted.Outages)
        {
            outage.From += seconds;
            if (outage.Until is { } until)
                outage.Until = until + seconds;
        }
        return shifted;
    }

    private static List<SourceOutage> Trim(List<SourceOutage> outages) =>
        outages.OrderBy(o => o.From).TakeLast(OutagesKept).ToList();

    private static PowerSourceState Copy(PowerSourceState state) => new()
    {
        Max = state.Max,
        Current = state.Current,
        AsOfSeconds = state.AsOfSeconds,
        RechargeAmount = state.RechargeAmount,
        RechargeSeconds = state.RechargeSeconds,
        LimitedSinceSeconds = state.LimitedSinceSeconds,
        Outages = state.Outages.Select(o => new SourceOutage { From = o.From, Until = o.Until }).ToList()
    };
}
