using System;
using System.Collections.Generic;
using System.Linq;
using GameMechanics.Powers;
using Threa.Dal.Dto;

namespace GameMechanics.Items;

/// <summary>
/// Items recharging from a limited outside source draw it down (design/POWERS.md "Built (stage 2d)", "Recharging from a
/// limited source"). An over-time item pool that names a source (<see cref="ItemPoolDefinition.RechargeSource"/>) fills as
/// <see cref="ItemPools.Current"/> works out; when the source is limited at the item's table (its
/// <see cref="PowerSourceState.Max"/>), what the pool gained is taken from the source's amount, and a source that runs low
/// gives only what it has left. The time system settles it each time the table's clock moves (<see cref="Settle"/>), so
/// between moves the stored levels and the source's amount are what reads show. An unlimited source (no state, or no
/// limit) is drawn on for nothing, as before.
/// </summary>
public static class ItemSourceRecharge
{
    /// <summary>
    /// What an item pool recharging from a source is owed at game time <paramref name="now"/> (its character's clock):
    /// <paramref name="Stored"/> as stored, <paramref name="Owed"/> what came back since (<see cref="ItemPools.Current"/>,
    /// the time out of <paramref name="Outages"/> only), and <paramref name="Full"/> the level to store when all of it is
    /// given (the part of a recharge period still under way kept, so a pool settled every round still fills).
    /// </summary>
    public sealed record Owing(int Stored, int Owed, ItemPoolLevel Full);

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
    }

    /// <summary>
    /// What <paramref name="item"/>'s pool <paramref name="definition"/> is owed at <paramref name="now"/>, or null when
    /// nothing came back (no level stored: full; not an over-time pool; nothing yet).
    /// </summary>
    public static Owing? Owed(CharacterItem item, ItemPoolDefinition definition, long now, IEnumerable<SourceOutage>? outages)
    {
        if (definition.Recharge != ItemPoolRecharge.OverTime || definition.RechargeAmount <= 0 || definition.RechargeSeconds <= 0
            || item.Pools == null || !item.Pools.TryGetValue(definition.Kind, out var level))
            return null;
        var outageList = outages?.ToList();
        var stored = (int)Math.Clamp(level.Current, 0, Math.Max(0, definition.Max));
        var current = ItemPools.Current(item, definition, now, outageList);
        if (current <= stored)
            return null;
        ItemPoolLevel full;
        if (current >= definition.Max)
            full = ItemPools.Level(definition.Max, now);
        else
        {
            // The connected time since the stored level that isn't a whole period yet carries on: the level is stored as of
            // the time that much connected time before now
            var connected = PowerSources.ConnectedSeconds(outageList, level.AsOfSeconds, now);
            var underWay = connected % definition.RechargeSeconds;
            full = new ItemPoolLevel
            {
                Current = (int)current,
                AsOfSeconds = PowerSources.ConnectedFrom(outageList, now, underWay, level.AsOfSeconds)
            };
        }
        return new Owing(stored, (int)(current - stored), full);
    }

    /// <summary>
    /// Settles the recharge every item of <paramref name="holders"/> is owed from the table's limited sources
    /// (<paramref name="tableSources"/>, on the table's clock, which reads <paramref name="tableNow"/>): characters in id
    /// order, then their items in id order, each given what it's owed while the source has it (default: first come, first
    /// served). A pool the source can't fill is given what is left and stored as of now: the time it waited on an empty
    /// source doesn't come back later (default). Skipped: fuel, a pool an item power is draining (it doesn't recharge while
    /// it drains), a pool recharging from an unlimited source. The source isn't refused for a cut-off now: the time it was
    /// cut off, at the table or for the character, is already left out of what the pool is owed.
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
                    // The table's outages on the character's clock, and the character's own cut-offs
                    var outages = PowerSources.Shifted(state, now - tableNow).Outages.Concat(character.SourceCutOffs(sourceId));
                    if (Owed(item, definition, now, outages) is not { } owing)
                        continue;
                    var has = left.TryGetValue(sourceId, out var l) ? l : available;
                    var drawn = Math.Min(owing.Owed, has);
                    left[sourceId] = has - drawn;
                    var level = drawn == owing.Owed ? owing.Full : ItemPools.Level(owing.Stored + drawn, now);
                    draws.Add(new Draw(character.Id, item.Id, item.CustomName ?? item.Template.Name, definition.Kind, sourceId,
                        owing.Owed, drawn, level));
                }
            }
        }

        // Only a source something drew from changes (one that gave nothing keeps its own recharge under way)
        var sources = left
            .Where(e => e.Value != PowerSources.Current(tableSources[e.Key], tableNow))
            .ToDictionary(e => e.Key, e => PowerSources.WithAmount(tableSources[e.Key], e.Value, tableNow), StringComparer.Ordinal);
        return new Settlement(draws, sources);
    }
}
