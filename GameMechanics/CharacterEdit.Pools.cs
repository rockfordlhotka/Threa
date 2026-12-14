using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Csla;
using GameMechanics.Powers;
using Threa.Dal.Dto;

namespace GameMechanics
{
  /// <summary>
  /// A pool as it stands: its kind (<see cref="PowerPools"/>: "mana:fire"), its name (its max skill's: "Fire
  /// Mana"), how much is in it and its max (the skill's level).
  /// </summary>
  public sealed record PoolState(string Kind, string Name, int Current, int Max)
  {
    /// <summary>The school a mana pool is for, or null for another kind.</summary>
    public string? SchoolId => PowerPools.SchoolOf(Kind);

    /// <summary>The skill whose level is the pool's max (a mana pool's: the school's mana skill, which gathers it).</summary>
    public string SkillId { get; init; } = "";
  }

  // design/POWERS.md "Pools" (stage 2): the pools a character's powers spend, saved with the character. One per
  // school whose mana skill it has; its max is that skill's level. Only gathering brings mana back (decision 48);
  // spending comes with activation (stage 3).
  public partial class CharacterEdit
  {
    // Carried as JSON so it survives CSLA's clone (a managed string property), as the chronicle is
    public static readonly PropertyInfo<string> PoolsJsonProperty = RegisterProperty<string>(nameof(PoolsJson));
    private string PoolsJson
    {
      get => GetProperty(PoolsJsonProperty) is { Length: > 0 } json ? json : "[]";
      set => SetProperty(PoolsJsonProperty, value);
    }

    private List<CharacterPool> StoredPools() => JsonSerializer.Deserialize<List<CharacterPool>>(PoolsJson) ?? [];

    private void StorePools(List<CharacterPool> pools, bool loading = false)
    {
      var json = JsonSerializer.Serialize(pools);
      if (loading)
        LoadProperty(PoolsJsonProperty, json);
      else if (json != PoolsJson)
        PoolsJson = json;
    }

    /// <summary>The level of the skill <paramref name="skillId"/> (a pool's max), 0 without it.</summary>
    private int PoolMax(string skillId) => Skills?.FirstOrDefault(s => s.Id == skillId)?.Level ?? 0;

    private string PoolName(CharacterPool pool) =>
      Skills?.FirstOrDefault(s => s.Id == pool.MaxSkillId)?.Name is { Length: > 0 } name ? name : pool.Kind;

    /// <summary>
    /// The character's pools with a max (a pool whose skill was removed or lowered to 0 is kept, at 0, but not
    /// listed). The current amount never shows more than the max, which can drop when the skill does.
    /// </summary>
    public IReadOnlyList<PoolState> Pools => StoredPools()
      .Select(p => (pool: p, max: PoolMax(p.MaxSkillId)))
      .Where(p => p.max > 0)
      .Select(p => new PoolState(p.pool.Kind, PoolName(p.pool), Math.Clamp(p.pool.Current, 0, p.max), p.max) { SkillId = p.pool.MaxSkillId })
      .ToList();

    /// <summary>The pool of kind <paramref name="kind"/>, or null if the character has none (or it has no max).</summary>
    public PoolState? Pool(string kind) => Pools.FirstOrDefault(p => p.Kind == kind);

    /// <summary>Why <paramref name="amount"/> can't be spent from pool <paramref name="kind"/>, or null if it can.</summary>
    public string? PoolSpendRefusal(string kind, int amount)
    {
      if (amount < 0)
        return "An amount spent is 0 or more.";
      var pool = Pool(kind);
      if (pool == null)
        return $"{Name} has no {PowerPools.Describe(kind)} pool.";
      return pool.Current < amount ? $"{Name} has only {pool.Current} in {pool.Name} ({amount} needed)." : null;
    }

    /// <summary>Spends <paramref name="amount"/> from pool <paramref name="kind"/>.</summary>
    /// <exception cref="InvalidOperationException">It can't (<see cref="PoolSpendRefusal"/>).</exception>
    public void SpendFromPool(string kind, int amount)
    {
      if (PoolSpendRefusal(kind, amount) is { } refusal)
        throw new InvalidOperationException(refusal);
      ChangePool(kind, (current, _) => current - amount);
    }

    /// <summary>
    /// Adds <paramref name="amount"/> to pool <paramref name="kind"/>, up to its max (gathering, <see cref="ManaGathering"/>). Returns
    /// how much went in (0 without the pool).
    /// </summary>
    public int RestorePool(string kind, int amount)
    {
      var added = 0;
      ChangePool(kind, (current, max) =>
      {
        var after = Math.Clamp(current + Math.Max(0, amount), 0, max);
        added = after - current;
        return after;
      });
      return added;
    }

    /// <summary>Sets pool <paramref name="kind"/> to <paramref name="amount"/>, within 0 and its max (the GM's <see cref="GamePlay.PowerPoolSetter"/>).</summary>
    /// <exception cref="InvalidOperationException">The character has no such pool.</exception>
    public void SetPool(string kind, int amount)
    {
      if (Pool(kind) == null)
        throw new InvalidOperationException($"{Name} has no {PowerPools.Describe(kind)} pool.");
      ChangePool(kind, (_, max) => Math.Clamp(amount, 0, max));
    }

    private void ChangePool(string kind, Func<int, int, int> change)
    {
      var pools = StoredPools();
      var pool = pools.FirstOrDefault(p => p.Kind == kind);
      if (pool == null)
        return;
      var max = PoolMax(pool.MaxSkillId);
      pool.Current = change(Math.Clamp(pool.Current, 0, max), max);
      StorePools(pools);
    }

    /// <summary>
    /// Gives the character a pool for each school whose mana skill it has (at level 1 or more), from the schools
    /// as stored; a pool kept from a skill since lost stays (at 0 max). A new pool starts full until the
    /// character has first played (or is at a table) (a new character starts with its mana), empty after: mana comes back only by
    /// gathering (decision 48). Every pool's amount is brought within its max. Run on fetch and before a save.
    /// </summary>
    internal void SyncPools(IEnumerable<MagicSchoolDefinition> schools, bool loading = false)
    {
      var pools = StoredPools();
      // Played: its chronicle says so, or it is at a table (characters that joined before the chronicle have no
      // FirstPlayed event)
      var started = Events.Any(e => e.Kind == CharacterEventKind.FirstPlayed) || TableIds.Count > 0;
      foreach (var school in schools)
      {
        var skillId = string.IsNullOrWhiteSpace(school.ManaSkillId) ? ManaSkills.IdFor(school.Id) : school.ManaSkillId;
        var max = PoolMax(skillId);
        var kind = PowerPools.Mana(school.Id);
        var pool = pools.FirstOrDefault(p => p.Kind == kind);
        if (pool == null)
        {
          if (max < 1)
            continue;
          pools.Add(new CharacterPool { Kind = kind, MaxSkillId = skillId, Current = started ? 0 : max });
        }
        else
          pool.MaxSkillId = skillId;
      }
      foreach (var pool in pools)
        pool.Current = Math.Clamp(pool.Current, 0, PoolMax(pool.MaxSkillId));
      StorePools(pools, loading);
    }
  }
}
