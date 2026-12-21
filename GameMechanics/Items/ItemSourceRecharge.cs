using System;
using System.Collections.Generic;
using System.Linq;
using GameMechanics.Powers;
using Threa.Dal.Dto;

namespace GameMechanics.Items;

/// <summary>
/// Items recharging from a limited outside source draw it down (design/POWERS.md "Built (stage 2d)", "Recharging from a
/// limited source draws it down"). An over-time item pool that names a source (<see cref="ItemPoolDefinition.RechargeSource"/>)
/// fills as <see cref="ItemPools.Current"/> works out; when the source is limited at the item's table (its
/// <see cref="PowerSourceState.Max"/>), what the pool gained is taken from the source's amount, and a source that runs low
/// gives only what it has left. It is settled each time the table's clock moves (the time system) and before an item power
/// reads or pays an item's pools (<see cref="ItemActivationService"/>), so between those the stored levels and the source's
/// amount are what reads show. An unlimited source (no state, or no limit) is drawn on for nothing, as before, and so is
/// anything a pool gained before its source was limited at the table. A pool owes what it gained since then, whatever its
/// character's clock was doing (default: a character seated with a lagging clock draws its catch-up from the source).
/// </summary>
public static class ItemSourceRecharge
{
    /// <summary>
    /// What an item pool recharging from a source is owed at game time <paramref name="now"/> (its character's clock):
    /// <paramref name="Before"/> what it held before the owed part (as stored, or with what came back for nothing),
    /// <paramref name="Owed"/> what came back since (<see cref="ItemPools.Current"/>, the time out of the outages only),
    /// and <paramref name="Full"/> the level to store when all of it is given (the part of a recharge period still under
    /// way kept, so a pool settled every round still fills; as of now when it fills the pool). <paramref name="PeriodFrom"/>:
    /// when the period under way began, what a pool given less is stored as of.
    /// </summary>
    public sealed record Owing(int Before, int Owed, ItemPoolLevel Full, long PeriodFrom);

    /// <summary>One item pool's recharge settled: what it was owed, what the source gave and the level to store.</summary>
    public sealed record Draw(int CharacterId, Guid ItemId, string ItemName, string Kind, string SourceId, int Owed, int Drawn,
        ItemPoolLevel Level);

    /// <summary>
    /// The settlement (<see cref="Settle"/>): the item levels to store and each limited source's state after (only the
    /// sources something drew from).
    /// </summary>
    public sealed record Settlement(IReadOnlyList<Draw> Draws, IReadOnlyDictionary<string, PowerSourceState> Sources)
    {
        /// <summary>The draws a source ran too low for (given less than owed).</summary>
        public IEnumerable<Draw> Short => Draws.Where(d => d.Drawn < d.Owed);

        /// <summary>Nothing to store.</summary>
        public bool IsEmpty => Draws.Count == 0 && Sources.Count == 0;
    }

    /// <summary>
    /// What <paramref name="item"/>'s pool <paramref name="definition"/> is owed at <paramref name="now"/>, or null when
    /// nothing came back (no level stored: full; not an over-time pool; nothing yet). What came back before
    /// <paramref name="owedFrom"/> (the character's clock: when the source was limited) is free: it isn't owed.
    /// </summary>
    public static Owing? Owed(CharacterItem item, ItemPoolDefinition definition, long now, IEnumerable<SourceOutage>? outages,
        long? owedFrom = null)
    {
        if (definition.Recharge != ItemPoolRecharge.OverTime || definition.RechargeAmount <= 0 || definition.RechargeSeconds <= 0
            || item.Pools == null || !item.Pools.TryGetValue(definition.Kind, out var level))
            return null;
        var outageList = outages?.ToList();
        var before = owedFrom is { } from && from > level.AsOfSeconds
            ? (int)ItemPools.Current(item, definition, Math.Min(from, now), outageList)
            : (int)Math.Clamp(level.Current, 0, Math.Max(0, definition.Max));
        var current = ItemPools.Current(item, definition, now, outageList);
        if (current <= before)
            return null;
        // The connected time since the stored level that isn't a whole period yet carries on: the level is stored as of
        // the time that much connected time before now (a full pool: as of now, nothing under way)
        var connected = PowerSources.ConnectedSeconds(outageList, level.AsOfSeconds, now);
        var periodFrom = PowerSources.ConnectedFrom(outageList, now, connected % definition.RechargeSeconds, level.AsOfSeconds);
        var full = current >= definition.Max
            ? ItemPools.Level(definition.Max, now)
            : new ItemPoolLevel { Current = (int)current, AsOfSeconds = periodFrom };
        return new Owing(before, (int)(current - before), full, periodFrom);
    }

    /// <summary>
    /// Settles the recharge every item of <paramref name="holders"/> is owed from the table's limited sources
    /// (<paramref name="tableSources"/>, on the table's clock, which reads <paramref name="tableNow"/>): characters in id
    /// order, then their items in id order, each given what it's owed while the source has it (default: first come, first
    /// served). A pool the source can't fill is given what is left: the periods it waited on an empty source don't come
    /// back later (default), the one under way carries on. Free, not owed: what came back before the source was limited
    /// (<see cref="PowerSourceState.LimitedSinceSeconds"/>). Skipped: fuel, a pool an item power is draining (it doesn't
    /// recharge while it drains), a pool recharging from an unlimited source. The source isn't refused for a cut-off now:
    /// the time it was cut off, at the table or for the character, is already left out of what the pool is owed.
    /// </summary>
    public static Settlement Settle(IEnumerable<(CharacterEdit Character, IEnumerable<CharacterItem> Items)> holders,
        IReadOnlyDictionary<string, PowerSourceState>? tableSources, long tableNow)
    {
        var draws = new List<Draw>();
        var left = new Dictionary<string, int>(StringComparer.Ordinal);
        if (tableSources == null || !tableSources.Values.Any(s => s.Max != null))
            return new Settlement(draws, new Dictionary<string, PowerSourceState>());

        foreach (var (character, items) in holders.OrderBy(h => h.Character.Id))
        {
            var now = character.CurrentGameTimeSeconds;
            foreach (var item in items.OrderBy(i => i.Id))
            {
                if (item.Template?.Pools is not { Count: > 0 } pools)
                    continue;
                foreach (var definition in pools)
                {
                    if (definition.Kind == ItemPoolKinds.Fuel || definition.Max <= 0
                        || string.IsNullOrEmpty(definition.RechargeSource)
                        || !tableSources.TryGetValue(definition.RechargeSource, out var state)
                        || PowerSources.Current(state, tableNow) is not { } available
                        || ItemPowers.Draining(character.Effects, item.Id, definition.Kind) != null)
                        continue;
                    var sourceId = definition.RechargeSource;
                    // The table's state on the character's clock (its outages, when it was limited), and the character's own cut-offs
                    var shifted = PowerSources.Shifted(state, character.TableClockOffset);
                    var outages = shifted.Outages.Concat(character.SourceCutOffs(sourceId));
                    // A source limited before LimitedSinceSeconds was kept owes nothing from before now (it's stored below)
                    if (Owed(item, definition, now, outages, shifted.LimitedSinceSeconds ?? now) is not { } owing)
                        continue;
                    var has = left.TryGetValue(sourceId, out var l) ? l : available;
                    var drawn = Math.Min(owing.Owed, has);
                    left[sourceId] = has - drawn;
                    var level = drawn == owing.Owed
                        ? owing.Full
                        : new ItemPoolLevel { Current = owing.Before + drawn, AsOfSeconds = owing.PeriodFrom };
                    draws.Add(new Draw(character.Id, item.Id, item.CustomName ?? item.Template.Name, definition.Kind, sourceId,
                        owing.Owed, drawn, level));
                }
            }
        }

        // Only a source something drew from changes (one that gave nothing keeps its own recharge under way)
        var sources = left
            .Where(e => e.Value != PowerSources.Current(tableSources[e.Key], tableNow))
            .ToDictionary(e => e.Key, e => PowerSources.WithAmount(tableSources[e.Key], e.Value, tableNow), StringComparer.Ordinal);
        // A limited source stored before LimitedSinceSeconds was kept is limited from now on (nothing drawn from it this time)
        foreach (var (sourceId, state) in tableSources.Where(e => e.Value.Max != null && e.Value.LimitedSinceSeconds == null))
            sources[sourceId] = PowerSources.WithLimitedSince(sources.GetValueOrDefault(sourceId) ?? state, tableNow);
        return new Settlement(draws, sources);
    }

    /// <summary>
    /// <paramref name="settlement"/> applied in memory: the items' levels (<paramref name="items"/>) and the table's states
    /// (<paramref name="tableSources"/>), so what reads them next in the same unit of work sees them. The caller stores them.
    /// </summary>
    public static void Apply(Settlement settlement, IEnumerable<CharacterItem> items, IDictionary<string, PowerSourceState>? tableSources)
    {
        var byId = items.ToDictionary(i => i.Id);
        foreach (var draw in settlement.Draws)
        {
            if (!byId.TryGetValue(draw.ItemId, out var item))
                continue;
            item.Pools ??= [];
            item.Pools[draw.Kind] = draw.Level;
        }
        if (tableSources != null)
            foreach (var (sourceId, state) in settlement.Sources)
                tableSources[sourceId] = state;
    }
}
