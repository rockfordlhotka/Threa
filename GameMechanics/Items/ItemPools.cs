using System;
using System.Collections.Generic;
using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics.Items;

/// <summary>An item's pool as it stands: kind, name, how much it holds now, a full one's amount, how it recharges.</summary>
public sealed record ItemPoolState(string Kind, string Name, long Current, int Max, ItemPoolDefinition Definition)
{
    /// <summary>"3 / 5", or a light's burn time ("1 h 20 min").</summary>
    public string Amount => Kind == ItemPoolKinds.Fuel ? ItemFuel.Describe(Current) : $"{Current} / {Max}";
}

/// <summary>
/// Pools on items (design/POWERS.md "Pools", "Built (stage 2c)"): what an item template gives its items
/// (<see cref="ItemTemplate.Pools"/>: a light's fuel, a battery, an enchantment's charges) and what each item holds
/// (<see cref="CharacterItem.Pools"/>; none stored: full). A light's fuel burns while lit (<see cref="ItemFuel"/>: its
/// effect's expiry); other pools are spent by powers (stage 3). An over-time pool fills by its rate, worked out from the
/// character's game time when it's read (<see cref="Current"/>), so the time system and time skips need nothing of
/// their own. The GM sets an amount (<see cref="ItemManagementService.SetPoolAsync"/>, <see cref="GamePlay.ItemPoolSetter"/>).
/// An energy weapon's power cell isn't one: it is an ammo container.
/// </summary>
public static class ItemPools
{
    /// <summary>The most a pool other than fuel may hold.</summary>
    public const int MaxAmount = 100_000;

    /// <summary>
    /// What <paramref name="item"/> holds of pool <paramref name="definition"/> at game time <paramref name="now"/>: a full
    /// one's amount when it has no level, else its level plus what came back since (an over-time pool, up to full); never
    /// past full except a light's fuel. A pool recharging from an outside source (<see cref="ItemPoolDefinition.RechargeSource"/>)
    /// recharges only over the time no outage in <paramref name="sourceOutages"/> covers (design/POWERS.md "Built (stage 2d)").
    /// A light's lit fuel is <see cref="ItemFuel.Remaining"/>, not this.
    /// </summary>
    public static long Current(CharacterItem item, ItemPoolDefinition definition, long now, IEnumerable<SourceOutage>? sourceOutages = null)
    {
        if (item.Pools == null || !item.Pools.TryGetValue(definition.Kind, out var level))
            return Math.Max(0, definition.Max);
        // Never past full (the GM may have lowered the template's full amount since); a light's fuel may be (the GM's call)
        var current = definition.Kind == ItemPoolKinds.Fuel
            ? Math.Max(0, level.Current)
            : Math.Clamp(level.Current, 0, Math.Max(0, definition.Max));
        if (definition.Recharge == ItemPoolRecharge.OverTime && definition.RechargeAmount > 0 && definition.RechargeSeconds > 0
            && current < definition.Max && now > level.AsOfSeconds)
        {
            var elapsed = string.IsNullOrEmpty(definition.RechargeSource)
                ? now - level.AsOfSeconds
                : Powers.PowerSources.ConnectedSeconds(sourceOutages, level.AsOfSeconds, now);
            var periods = elapsed / definition.RechargeSeconds;
            return Math.Min(definition.Max, current + periods * definition.RechargeAmount);
        }
        return current;
    }

    /// <summary>
    /// The item's pools as they stand at its character's time (a light's lit fuel by what its effect has left, a drained pool by what its drain has left), in the
    /// template's order. <paramref name="character"/> null reads them at game time 0 (no recharge worked out).
    /// </summary>
    public static IReadOnlyList<ItemPoolState> Of(CharacterItem item, ItemTemplate? template, CharacterEdit? character)
    {
        if (template?.Pools is not { Count: > 0 } pools)
            return [];
        var now = character?.CurrentGameTimeSeconds ?? 0;
        return pools
            .Where(p => p.Max > 0 && !string.IsNullOrEmpty(p.Kind))
            .Select(p => new ItemPoolState(p.Kind, ItemPoolKinds.Describe(p.Kind),
                p.Kind == ItemPoolKinds.Fuel ? ItemFuel.Remaining(item, template, character) ?? 0
                    // Drained while a power is on (stage 3d): what that drain has left
                    : character != null ? ItemPowers.ItemPoolNow(character, item, template, p.Kind)
                    : Current(item, p, now),
                p.Max, p))
            .ToList();
    }

    /// <summary>The level to store for <paramref name="amount"/> at game time <paramref name="now"/>.</summary>
    public static ItemPoolLevel Level(int amount, long now) => new() { Current = Math.Max(0, amount), AsOfSeconds = now };

    /// <summary>
    /// Why <paramref name="definitions"/> can't be a template's pools, or null: each needs a kind (one pool per kind,
    /// no quotes or backslashes), a full amount of 1 to <see cref="MaxAmount"/> (fuel: its burn time, up to
    /// <see cref="ItemFuel.MaxBurnSeconds"/>), and an over-time one a rate.
    /// </summary>
    public static string? Refusal(IEnumerable<ItemPoolDefinition> definitions)
    {
        var seen = new HashSet<string>();
        foreach (var pool in definitions)
        {
            var kind = pool.Kind?.Trim() ?? "";
            if (kind.Length == 0)
                return "Each item pool needs a kind.";
            if (kind.IndexOfAny(['"', '\\']) >= 0)
                return $"A pool kind can't hold quotes or backslashes (\"{kind}\").";
            if (!seen.Add(kind))
                return $"The item has two {ItemPoolKinds.Describe(kind)} pools: one per kind.";
            var most = kind == ItemPoolKinds.Fuel ? ItemFuel.MaxBurnSeconds : MaxAmount;
            if (pool.Max < 1 || pool.Max > most)
                return $"A full {ItemPoolKinds.Describe(kind)} pool holds 1 to {most:N0}.";
            if (pool.Recharge == ItemPoolRecharge.OverTime && (pool.RechargeAmount < 1 || pool.RechargeSeconds < 1))
                return $"The {ItemPoolKinds.Describe(kind)} pool recharges over time: it needs how much and how often.";
            if (!string.IsNullOrEmpty(pool.RechargeSource))
            {
                if (pool.Recharge != ItemPoolRecharge.OverTime)
                    return $"The {ItemPoolKinds.Describe(kind)} pool recharges from a source only over time.";
                if (Powers.PowerSources.IdRefusal(pool.RechargeSource) is { } sourceRefusal)
                    return sourceRefusal;
            }
        }
        return null;
    }
}
