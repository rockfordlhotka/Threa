using System.Collections.Generic;
using System.Linq;

namespace Threa.Dal.Dto;

/// <summary>
/// A source outside both characters and items that powers draw on (design/POWERS.md decision 23, "Built (stage 2d)"):
/// another plane, a deity, a power grid. The library entry is staff data; how it stands at a table (a limit, the amount
/// left, cut off) is that table's <see cref="PowerSourceState"/>. Powers spend from it as the pool kind
/// <c>"source:&lt;id&gt;"</c>, and an item pool can recharge from it (<see cref="ItemPoolDefinition.RechargeSource"/>).
/// </summary>
public class PowerSource
{
    /// <summary>A short id (<c>"plane-of-fire"</c>, <c>"solara"</c>, <c>"grid"</c>): no quotes or backslashes.</summary>
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    /// <summary>What kind of power draws on it (<c>magical</c>, <c>divine</c>, <c>powered</c>...): what can suppress it.</summary>
    public string Tag { get; set; } = string.Empty;
}

/// <summary>
/// How a source stands at one table (<see cref="GameTable.Sources"/>), on the table's clock. With no entry, a source is
/// unlimited and connected.
/// </summary>
public class PowerSourceState
{
    /// <summary>Its limit: null for unlimited (decision 23's default); then shared by everything at the table drawing on it.</summary>
    public int? Max { get; set; }

    /// <summary>What it held at <see cref="AsOfSeconds"/> (a limited source).</summary>
    public int Current { get; set; }

    /// <summary>The table's game time when <see cref="Current"/> was stored.</summary>
    public long AsOfSeconds { get; set; }

    /// <summary>How much comes back each <see cref="RechargeSeconds"/> of game time (0: it doesn't, but by the GM).</summary>
    public int RechargeAmount { get; set; }

    public int RechargeSeconds { get; set; }

    /// <summary>
    /// The table's game time when the GM limited it (from unlimited), or null (unlimited; a limited one stored before this
    /// was kept is read as limited since <see cref="AsOfSeconds"/>): what items recharging from it gained before then was
    /// free, so it isn't drawn from it.
    /// </summary>
    public long? LimitedSinceSeconds { get; set; }

    /// <summary>When it was or is cut off (a planar disruption, a blackout), newest last.</summary>
    public List<SourceOutage> Outages { get; set; } = [];
}

/// <summary>
/// A time a source is cut off, from <see cref="From"/> until <see cref="Until"/> (game seconds; null: until the GM
/// restores it). Kept after it ends, so an item recharging from the source can leave the outage out.
/// </summary>
public class SourceOutage
{
    public long From { get; set; }

    public long? Until { get; set; }

    /// <summary>Whether game time <paramref name="seconds"/> falls in it.</summary>
    public bool Covers(long seconds) => seconds >= From && (Until is not { } until || seconds < until);
}

/// <summary>Reading a list of outages.</summary>
public static class SourceOutages
{
    /// <summary>The outage under way at <paramref name="seconds"/>, or null.</summary>
    public static SourceOutage? At(this IEnumerable<SourceOutage>? outages, long seconds) =>
        outages?.LastOrDefault(o => o.Covers(seconds));
}
