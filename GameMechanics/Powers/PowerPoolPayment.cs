using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GameMechanics.Items;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Powers;

/// <summary>
/// Paying a power's named pools, the one way for a cast and an item's power (design/POWERS.md "Built (stage 3d)"):
/// a character's pool (a school's mana), an outside source's table state (<c>source:&lt;id&gt;</c>), and the item's own pool
/// (<c>item:battery</c>, <c>item:charges</c>; only an item's power, with its item). <see cref="PlanAsync"/> loads what the
/// spends name (throwing <see cref="InvalidOperationException"/> for a source that no longer exists); the plan says why it
/// can't be paid (<see cref="PoolPayment.Refusal"/>) and pays (<see cref="PoolPayment.PayAsync"/>) inside the caller's unit of
/// work: the character in memory (the caller saves it), a source's and an item pool's state in place.
/// </summary>
public class PowerPoolPayment
{
    private readonly ITableDal _tableDal;
    private readonly IPowerSourceDal _sourceDal;
    private readonly ICharacterItemDal _itemDal;

    public PowerPoolPayment(ITableDal tableDal, IPowerSourceDal sourceDal, ICharacterItemDal itemDal)
    {
        _tableDal = tableDal;
        _sourceDal = sourceDal;
        _itemDal = itemDal;
    }

    /// <summary>
    /// The plan for <paramref name="character"/> paying <paramref name="spends"/> (pool kind → amount) for
    /// <paramref name="what"/>, at <paramref name="table"/> (null: at none) whose clock reads <paramref name="tableNow"/>;
    /// <paramref name="item"/> and <paramref name="template"/> for an item's own pools.
    /// </summary>
    /// <exception cref="InvalidOperationException">A source it names no longer exists.</exception>
    public async Task<PoolPayment> PlanAsync(CharacterEdit character, GameTable? table, long tableNow,
        IReadOnlyDictionary<string, int> spends, string what, CharacterItem? item = null, ItemTemplate? template = null)
    {
        var sources = new Dictionary<string, PowerSource>(StringComparer.Ordinal);
        foreach (var pool in spends.Keys)
            if (PowerPools.SourceOf(pool) is { } sourceId && !sources.ContainsKey(sourceId))
                sources[sourceId] = await _sourceDal.GetSourceAsync(sourceId)
                    ?? throw new InvalidOperationException($"{what} draws on a source that no longer exists ({sourceId}).");
        return new PoolPayment(this, character, table, tableNow, spends, what, sources, item, template);
    }

    internal Task SetSourceStateAsync(Guid tableId, string sourceId, PowerSourceState? state) =>
        _tableDal.SetPowerSourceStateAsync(tableId, sourceId, state);

    internal Task SetItemPoolAsync(Guid itemId, string kind, ItemPoolLevel level) =>
        _itemDal.SetPoolLevelAsync(itemId, kind, level);
}

/// <summary>A planned payment of a power's named pools (<see cref="PowerPoolPayment.PlanAsync"/>).</summary>
public sealed class PoolPayment
{
    private readonly PowerPoolPayment _owner;
    private readonly CharacterEdit _character;
    private readonly GameTable? _table;
    private readonly long _tableNow;
    private readonly IReadOnlyDictionary<string, PowerSource> _sources;
    private readonly CharacterItem? _item;
    private readonly ItemTemplate? _template;
    private readonly string _what;

    internal PoolPayment(PowerPoolPayment owner, CharacterEdit character, GameTable? table, long tableNow,
        IReadOnlyDictionary<string, int> spends, string what, IReadOnlyDictionary<string, PowerSource> sources,
        CharacterItem? item, ItemTemplate? template)
    {
        _owner = owner;
        _character = character;
        _table = table;
        _tableNow = tableNow;
        Spends = spends;
        _what = what;
        _sources = sources;
        _item = item;
        _template = template;
    }

    /// <summary>What it takes from each pool kind.</summary>
    public IReadOnlyDictionary<string, int> Spends { get; }

    private PowerSourceState? StateOf(string sourceId) =>
        _table?.Sources != null && _table.Sources.TryGetValue(sourceId, out var state) ? state : null;

    /// <summary>Why <paramref name="amount"/> can't be drawn from source <paramref name="sourceId"/> now, or null.</summary>
    public string? SourceRefusal(string sourceId, int amount) =>
        PowerSources.SpendRefusal(_sources[sourceId].Name, StateOf(sourceId), _character.SourceCutOffs(sourceId), amount, _tableNow);

    /// <summary>Why it can't be paid now (a pool or source short, cut off, or not there), or null.</summary>
    public string? Refusal()
    {
        foreach (var (pool, amount) in Spends)
        {
            var refusal = PowerPools.SourceOf(pool) is { } sourceId ? SourceRefusal(sourceId, amount)
                : PowerPools.ItemPoolOf(pool) is { } kind ? ItemPowers.ItemPoolRefusal(_character, _item, _template, kind, amount, _what)
                : _character.PoolSpendRefusal(pool, amount);
            if (refusal != null)
                return refusal;
        }
        return null;
    }

    /// <summary>
    /// Pays it (check <see cref="Refusal"/> first): a character's pool in memory, a limited source's table state and the
    /// item's pool in place. Returns the ids of the sources whose state changed.
    /// </summary>
    public async Task<IReadOnlyList<string>> PayAsync()
    {
        var changed = new List<string>();
        foreach (var (pool, amount) in Spends)
        {
            if (PowerPools.SourceOf(pool) is { } sourceId)
            {
                var before = StateOf(sourceId);
                var after = PowerSources.Spend(_sources[sourceId].Name, before, _character.SourceCutOffs(sourceId), amount, _tableNow);
                if (_table != null && before != null && PowerSources.Current(before, _tableNow) != null)
                {
                    await _owner.SetSourceStateAsync(_table.Id, sourceId, after);
                    changed.Add(sourceId);
                }
            }
            else if (PowerPools.ItemPoolOf(pool) is { } kind)
            {
                if (ItemPowers.ItemPoolRefusal(_character, _item, _template, kind, amount, _what) is { } refusal)
                    throw new InvalidOperationException(refusal);
                var now = _character.CurrentGameTimeSeconds;
                var left = ItemPowers.ItemPoolNow(_character, _item!, _template!, kind) - amount;
                var level = ItemPools.Level((int)Math.Max(0, left), now);
                await _owner.SetItemPoolAsync(_item!.Id, kind, level);
                // The item in memory follows, so a later read in this unit of work sees it
                _item.Pools ??= [];
                _item.Pools[kind] = level;
            }
            else
                _character.SpendFromPool(pool, amount);
        }
        return changed;
    }
}
