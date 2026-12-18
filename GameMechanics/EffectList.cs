using Csla;
using GameMechanics.Effects;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Reference;
using System;
using System.Collections.Generic;
using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics;

/// <summary>
/// Collection of active effects on a character.
/// Handles effect lifecycle, stacking rules, and modifier aggregation.
/// </summary>
[Serializable]
public class EffectList : BusinessListBase<EffectList, EffectRecord>
{
  #region Character Access

  internal CharacterEdit Character => (CharacterEdit)Parent;

  #endregion

  #region Suppression cache

  // The character's suppression set (design/POWERS.md "Built (stage 11)"), cached for reads: every
  // EffectRecord.IsSuppressed reads it instead of re-parsing every effect's state. Null when stale: it is
  // dropped whenever the effects, the character's clock or its source cut-offs change, and recomputed on the
  // next read (review finding 6). Not serialized: a clone starts without one.
  [NonSerialized]
  private SuppressionState? _suppression;

  /// <summary>
  /// The character's suppression set now: the tags suppressed (a suppressor always suppresses, whether or not it
  /// is itself suppressed), by which effects, and the outside sources cut off for it. Recomputed when stale.
  /// </summary>
  internal SuppressionState Suppression
  {
    get
    {
      if (_suppression == null)
        _suppression = ComputeSuppression();
      return _suppression;
    }
  }

  /// <summary>
  /// Drops the cached suppression set, so the next read recomputes it: called wherever a change suppression
  /// reads could land - the effects, the character's clock or its source cut-offs (correctness over speed).
  /// </summary>
  internal void InvalidateSuppression() => _suppression = null;

  // The suppression set over the character's active effects, in one pass (design/POWERS.md "Built (stage 11)"):
  // a suppressor always suppresses, whether or not it is itself suppressed - no fixed point, no cycles, stable
  // whatever else the character has. Each effect's own suppression against it: an effect is suppressed by a tag
  // another effect suppresses - its own suppression of a tag it carries doesn't count against it (an anti-magic
  // shell inside another anti-magic field is suppressed; alone it isn't) - or by an outside source cut off.
  private SuppressionState ComputeSuppression()
  {
    var character = Parent as CharacterEdit;
    var parsed = this.Where(e => e.IsActive)
      .Select(e => (Effect: e, State: EffectState.Deserialize(e.BehaviorState)))
      .ToList();
    // The ids of the active effects suppressing each tag
    var suppressors = new Dictionary<string, HashSet<Guid>>(StringComparer.OrdinalIgnoreCase);
    foreach (var (effect, state) in parsed)
      foreach (var tag in state.Suppresses ?? [])
      {
        if (!suppressors.TryGetValue(tag, out var ids))
          suppressors[tag] = ids = [];
        ids.Add(effect.Id);
      }
    // The outside sources the effects draw on that are cut off for the character (its table's or its own)
    var cutOff = new HashSet<string>(StringComparer.Ordinal);
    foreach (var (_, state) in parsed)
      foreach (var sourceId in state.PowerSources ?? [])
        if (!cutOff.Contains(sourceId) && character?.IsCutOffFrom(sourceId) == true)
          cutOff.Add(sourceId);
    var suppressedIds = new HashSet<Guid>();
    foreach (var (effect, state) in parsed)
    {
      var byTag = (state.PowerTags ?? []).Any(t =>
          suppressors.TryGetValue(t, out var ids) && ids.Any(id => id != effect.Id));
      var bySource = (state.PowerSources ?? []).Any(cutOff.Contains);
      if (byTag || bySource)
        suppressedIds.Add(effect.Id);
    }
    return new SuppressionState(suppressors, cutOff, suppressedIds);
  }

  #endregion

  #region List changes

  // Any add or remove (however it is made: AddEffect, a behavior, the time system, a direct Add/Remove) drops
  // the cached suppression set
  protected override void InsertItem(int index, EffectRecord item)
  {
    base.InsertItem(index, item);
    InvalidateSuppression();
  }

  protected override void RemoveItem(int index)
  {
    base.RemoveItem(index);
    InvalidateSuppression();
  }

  #endregion

  #region Effect Management

  /// <summary>
  /// Adds a new effect to the character, handling stacking rules.
  /// </summary>
  /// <param name="effect">The effect to add.</param>
  /// <returns>True if the effect was added, false if rejected.</returns>
  public bool AddEffect(EffectRecord effect)
  {
    var behavior = effect.Behavior;
    var result = behavior.OnAdding(effect, Character);

    switch (result.Outcome)
    {
      case EffectAddOutcome.Add:
        Add(effect);
        behavior.OnApply(effect, Character);
        return true;

      case EffectAddOutcome.Reject:
        // Effect was merged into existing or rejected
        return false;

      case EffectAddOutcome.Replace:
        if (result.ReplaceEffectId.HasValue)
        {
          var existing = this.FirstOrDefault(e => e.Id == result.ReplaceEffectId.Value);
          if (existing != null)
          {
            existing.Behavior.OnRemove(existing, Character);
            Remove(existing);
          }
        }
        Add(effect);
        behavior.OnApply(effect, Character);
        return true;

      case EffectAddOutcome.AddWithSideEffects:
        Add(effect);
        behavior.OnApply(effect, Character);
        // Side effects would need to be created via the data portal
        // This is handled by the caller
        return true;

      default:
        return false;
    }
  }

  /// <summary>
  /// Removes an effect by ID, calling OnRemove.
  /// </summary>
  /// <param name="effectId">The effect ID to remove.</param>
  /// <returns>True if removed, false if not found.</returns>
  public bool RemoveEffect(Guid effectId)
  {
    var effect = this.FirstOrDefault(e => e.Id == effectId);
    if (effect == null)
      return false;

    effect.Behavior.OnRemove(effect, Character);
    Remove(effect);
    return true;
  }

  // Set only while RemoveEffect(id, interruptionPenalty: false) runs
  [NonSerialized]
  private bool _interruptionPenaltyWaived;

  /// <summary>
  /// Removes an effect by ID, calling OnRemove; without <paramref name="interruptionPenalty"/>
  /// an interrupted concentration's penalty isn't given (the GM's choice when removing it,
  /// <see cref="ApplyConcentrationInterruption"/>).
  /// </summary>
  /// <returns>True if removed, false if not found.</returns>
  public bool RemoveEffect(Guid effectId, bool interruptionPenalty)
  {
    if (interruptionPenalty)
      return RemoveEffect(effectId);
    _interruptionPenaltyWaived = true;
    try
    {
      return RemoveEffect(effectId);
    }
    finally
    {
      _interruptionPenaltyWaived = false;
    }
  }

  /// <summary>
  /// The stored effects removed since the list was loaded (deleted from storage on the next save),
  /// as they were when removed: stage 14 writes back a light item's fuel from them (ItemFuel).
  /// </summary>
  internal IReadOnlyList<EffectRecord> Removed => DeletedList.ToList();

  /// <summary>
  /// Removes all effects of a specific type.
  /// </summary>
  /// <param name="effectType">The effect type to remove.</param>
  public void RemoveEffectsByType(EffectType effectType)
  {
    var toRemove = this.Where(e => e.EffectType == effectType).ToList();
    foreach (var effect in toRemove)
    {
      effect.Behavior.OnRemove(effect, Character);
      Remove(effect);
    }
  }

  #endregion

  #region Item Effect Management

  /// <summary>
  /// Gets all effects that originated from a specific item.
  /// </summary>
  /// <param name="itemId">The CharacterItem ID.</param>
  /// <returns>Effects from that item.</returns>
  public IEnumerable<EffectRecord> GetEffectsFromItem(Guid itemId)
  {
    return this.Where(e => e.SourceItemId == itemId);
  }

  /// <summary>
  /// Gets all effects that are from items with a specific trigger type.
  /// </summary>
  /// <param name="trigger">The trigger type to filter by.</param>
  /// <returns>Effects with that trigger.</returns>
  public IEnumerable<EffectRecord> GetEffectsByTrigger(ItemEffectTrigger trigger)
  {
    return this.Where(e => e.ItemEffectTrigger == trigger);
  }

  /// <summary>
  /// Removes all effects from a specific item, typically when unequipping or dropping.
  /// </summary>
  /// <param name="itemId">The CharacterItem ID.</param>
  /// <param name="trigger">Optional: only remove effects with this trigger type.</param>
  /// <returns>True if any effects were removed.</returns>
  public bool RemoveEffectsFromItem(Guid itemId, ItemEffectTrigger? trigger = null)
  {
    var toRemove = this
      .Where(e => e.SourceItemId == itemId)
      .Where(e => trigger == null || e.ItemEffectTrigger == trigger)
      .ToList();

    foreach (var effect in toRemove)
    {
      effect.Behavior.OnRemove(effect, Character);
      Remove(effect);
    }

    return toRemove.Count > 0;
  }

  /// <summary>
  /// Removes effects triggered by equipping when an item is unequipped.
  /// Does not remove possession-based effects.
  /// </summary>
  /// <param name="itemId">The CharacterItem ID.</param>
  /// <returns>True if any effects were removed.</returns>
  public bool RemoveEquipEffects(Guid itemId)
  {
    return RemoveEffectsFromItem(itemId, ItemEffectTrigger.WhileEquipped);
  }

  /// <summary>
  /// Removes effects triggered by possession when an item is dropped or transferred.
  /// Also removes equip effects since the item is leaving inventory entirely.
  /// </summary>
  /// <param name="itemId">The CharacterItem ID.</param>
  /// <returns>True if any effects were removed.</returns>
  public bool RemovePossessionEffects(Guid itemId)
  {
    // When dropping, remove both possession AND equip effects
    var toRemove = this
      .Where(e => e.SourceItemId == itemId)
      .Where(e => e.ItemEffectTrigger == ItemEffectTrigger.WhilePossessed 
               || e.ItemEffectTrigger == ItemEffectTrigger.WhileEquipped
               || e.ItemEffectTrigger == ItemEffectTrigger.OnPickup)
      .ToList();

    foreach (var effect in toRemove)
    {
      effect.Behavior.OnRemove(effect, Character);
      Remove(effect);
    }

    return toRemove.Count > 0;
  }

  /// <summary>
  /// Checks if any effect from a specific item is blocking unequip (cursed equip effect).
  /// </summary>
  /// <param name="itemId">The CharacterItem ID.</param>
  /// <returns>True if there's an active curse preventing unequip.</returns>
  public bool IsItemBlockingUnequip(Guid itemId)
  {
    return this.Any(e => e.SourceItemId == itemId && e.IsBlockingUnequip);
  }

  /// <summary>
  /// Checks if any effect from a specific item is blocking drop (cursed possession effect).
  /// </summary>
  /// <param name="itemId">The CharacterItem ID.</param>
  /// <returns>True if there's an active curse preventing drop.</returns>
  public bool IsItemBlockingDrop(Guid itemId)
  {
    return this.Any(e => e.SourceItemId == itemId && e.IsBlockingDrop);
  }

  /// <summary>
  /// Checks if any effect from a specific item is blocking any removal (unequip or drop).
  /// </summary>
  /// <param name="itemId">The CharacterItem ID.</param>
  /// <returns>True if there's any active curse on this item.</returns>
  public bool IsItemCursed(Guid itemId)
  {
    return this.Any(e => e.SourceItemId == itemId && e.IsBlockingItemRemoval);
  }

  /// <summary>
  /// Determines if an item can be unequipped (not blocked by curses).
  /// </summary>
  /// <param name="itemId">The CharacterItem ID.</param>
  /// <returns>True if the item can be unequipped.</returns>
  public bool CanUnequipItem(Guid itemId)
  {
    return !IsItemBlockingUnequip(itemId);
  }

  /// <summary>
  /// Determines if an item can be dropped or transferred (not blocked by curses).
  /// </summary>
  /// <param name="itemId">The CharacterItem ID.</param>
  /// <returns>True if the item can be dropped.</returns>
  public bool CanDropItem(Guid itemId)
  {
    return !IsItemBlockingDrop(itemId);
  }

  /// <summary>
  /// Gets cursed effects from a specific item.
  /// </summary>
  /// <param name="itemId">The CharacterItem ID.</param>
  /// <returns>Cursed effects from that item.</returns>
  public IEnumerable<EffectRecord> GetCursedEffectsFromItem(Guid itemId)
  {
    return this.Where(e => e.SourceItemId == itemId && e.IsCursed && e.IsActive);
  }

  /// <summary>
  /// Gets all currently active item-based effects.
  /// </summary>
  /// <returns>All effects that originated from items.</returns>
  public IEnumerable<EffectRecord> GetAllItemEffects()
  {
    return this.Where(e => e.IsFromItem);
  }

  #endregion

  #region Lifecycle

  /// <summary>
  /// Processes all effects for end of round.
  /// Increments elapsed time, calls OnTick, and handles expiration.
  /// </summary>
  /// <summary>
  /// Processes end-of-round effects. Uses epoch-based expiration for performance.
  /// </summary>
  /// <param name="currentGameTimeSeconds">Current game time in seconds from epoch 0</param>
  public void EndOfRound(long currentGameTimeSeconds)
  {
    var toExpire = new List<EffectRecord>();
    var toRemoveEarly = new List<EffectRecord>();
    var toCompleteEarly = new List<EffectRecord>();

    foreach (var effect in this.Where(e => e.IsActive))
    {
      // A suppressed effect does nothing while suppressed (stage 11): its tick is not run, but its clock runs on -
      // it still expires on time
      if (!effect.IsSuppressed)
      {
        // Call OnTick
        var tickResult = effect.Behavior.OnTick(effect, Character);
        if (tickResult.ShouldExpireEarly)
        {
          // Distinguish between early completion (success) and early removal (interruption)
          if (tickResult.ExpireAsComplete)
          {
            toCompleteEarly.Add(effect);
          }
          else
          {
            toRemoveEarly.Add(effect);
          }
          continue;
        }
      }

      // Check for natural expiration using epoch time
      if (effect.IsExpired(currentGameTimeSeconds))
      {
        toExpire.Add(effect);
      }
    }

    // Handle early removals (interrupted/broken - calls OnRemove)
    foreach (var effect in toRemoveEarly)
    {
      effect.Behavior.OnRemove(effect, Character);
      Remove(effect);
    }

    // Handle early completions (successful completion - calls OnExpire): they end now
    foreach (var effect in toCompleteEarly)
      End(effect, currentGameTimeSeconds);

    // Handle natural expirations: each ended at its own expiry
    foreach (var effect in toExpire)
      End(effect, effect.ExpiresAtEpochSeconds ?? currentGameTimeSeconds);
  }

  /// <summary>
  /// Ends an effect that ran its course (at game time <paramref name="endedAt"/>): its behavior's
  /// OnExpire, then it's removed, then its next effect, if any, starts with its duration running
  /// from <paramref name="endedAt"/>. An effect removed early (cured, dispelled, interrupted)
  /// goes through OnRemove instead and sets off nothing.
  /// </summary>
  private void End(EffectRecord effect, long endedAt)
  {
    // Another effect's end (its OnExpire) may have removed this one: removed, not ended
    if (!Contains(effect))
      return;
    effect.Behavior.OnExpire(effect, Character);
    var next = effect.NextEffect;
    Remove(effect);
    if (next != null)
      StartNextEffect(next, endedAt, effect.Name);
  }

  /// <summary>
  /// Starts <paramref name="next"/> on the character at game time <paramref name="startAt"/>
  /// (through <see cref="AddEffect"/>, so its behavior's stacking rules and OnApply run).
  /// </summary>
  /// <returns>The effect, or null if its behavior refused it.</returns>
  public EffectRecord? StartNextEffect(NextEffect next, long startAt, string? endedEffectName = null)
  {
    var portal = ApplicationContext.GetRequiredService<IChildDataPortal<EffectRecord>>();
    var effect = portal.CreateChild(next.EffectType, next.Name, (string?)null, next.DurationSeconds, next.BehaviorState, startAt);
    effect.Description = next.Description;
    effect.IconName = next.IconName;
    effect.Source = endedEffectName;
    effect.NextEffect = next.Then;
    return AddEffect(effect) ? effect : null;
  }

  /// <summary>
  /// The penalty for an interrupted post-use concentration (<see cref="InterruptionDebuffConfig"/>):
  /// a debuff on the character from now (its game time) for the configured rounds. Applied where
  /// the concentration is interrupted, so it's saved with the character whatever broke it.
  /// </summary>
  /// <returns>The debuff, or null for no penalty (0 rounds, or waived by the GM) or if it was refused.</returns>
  public EffectRecord? ApplyConcentrationInterruption(string skillName, InterruptionDebuffConfig config)
  {
    if (config.DurationRounds <= 0 || _interruptionPenaltyWaived)
      return null;

    var state = new DebuffState
    {
      GlobalPenalty = config.GlobalAsPenalty,
      SkillPenalties = config.SkillPenalties,
      AttributePenalties = config.AttributePenalties
    };
    var portal = ApplicationContext.GetRequiredService<IChildDataPortal<EffectRecord>>();
    var effect = portal.CreateChild(EffectType.Debuff, config.Name, (string?)null,
      (long?)(config.DurationRounds * (long)GameRules.SecondsPerRound), state.Serialize(), Character.CurrentGameTimeSeconds);
    effect.Description = config.Description
      ?? $"Concentration on {skillName} was interrupted. {config.GlobalAsPenalty} to all ability scores.";
    effect.Source = skillName;
    return AddEffect(effect) ? effect : null;
  }

  #endregion

  #region Modifier Aggregation

  /// <summary>
  /// Gets the total modifier to apply to an attribute from all active effects.
  /// </summary>
  /// <param name="attributeName">The attribute name.</param>
  /// <param name="baseValue">The base attribute value.</param>
  /// <returns>The total modifier value.</returns>
  public int GetAttributeModifier(string attributeName, int baseValue)
  {
    return ((IEnumerable<EffectRecord>)this)
      .Where(e => e.IsActive)
      .SelectMany(e => e.GetAttributeModifiers(attributeName, baseValue))
      .Sum(m => m.Value);
  }

  /// <summary>
  /// Gets all attribute modifiers from active effects (for breakdown display).
  /// </summary>
  /// <param name="attributeName">The attribute name.</param>
  /// <param name="baseValue">The base attribute value.</param>
  /// <returns>All modifiers affecting this attribute.</returns>
  public IEnumerable<EffectModifier> GetAttributeModifiers(string attributeName, int baseValue)
  {
    return ((IEnumerable<EffectRecord>)this)
      .Where(e => e.IsActive)
      .SelectMany(e => e.GetAttributeModifiers(attributeName, baseValue));
  }

  /// <summary>
  /// Gets the total modifier to apply to an ability score from all active effects.
  /// </summary>
  /// <param name="skillName">The skill name.</param>
  /// <param name="attributeName">The attribute name.</param>
  /// <param name="currentAS">The current ability score before effect modifiers.</param>
  /// <returns>The total modifier value.</returns>
  public int GetAbilityScoreModifier(string skillName, string attributeName, int currentAS)
  {
    return ((IEnumerable<EffectRecord>)this)
      .Where(e => e.IsActive)
      .SelectMany(e => e.GetAbilityScoreModifiers(skillName, attributeName, currentAS))
      .Sum(m => m.Value);
  }

  /// <summary>
  /// Gets all ability score modifiers from active effects (for breakdown display).
  /// </summary>
  /// <param name="skillName">The skill name.</param>
  /// <param name="attributeName">The attribute name.</param>
  /// <param name="currentAS">The current ability score before effect modifiers.</param>
  /// <returns>All modifiers affecting this ability score.</returns>
  public IEnumerable<EffectModifier> GetAbilityScoreModifiers(string skillName, string attributeName, int currentAS)
  {
    return ((IEnumerable<EffectRecord>)this)
      .Where(e => e.IsActive)
      .SelectMany(e => e.GetAbilityScoreModifiers(skillName, attributeName, currentAS));
  }

  /// <summary>
  /// Gets the total modifier to apply to a success value from all active effects.
  /// </summary>
  /// <param name="actionType">The action type.</param>
  /// <param name="currentSV">The current success value before effect modifiers.</param>
  /// <returns>The total modifier value.</returns>
  public int GetSuccessValueModifier(string actionType, int currentSV)
  {
    return ((IEnumerable<EffectRecord>)this)
      .Where(e => e.IsActive)
      .SelectMany(e => e.GetSuccessValueModifiers(actionType, currentSV))
      .Sum(m => m.Value);
  }

  /// <summary>
  /// Gets all success value modifiers from active effects (for breakdown display).
  /// </summary>
  /// <param name="actionType">The action type.</param>
  /// <param name="currentSV">The current success value before effect modifiers.</param>
  /// <returns>All modifiers affecting this success value.</returns>
  public IEnumerable<EffectModifier> GetSuccessValueModifiers(string actionType, int currentSV)
  {
    return ((IEnumerable<EffectRecord>)this)
      .Where(e => e.IsActive)
      .SelectMany(e => e.GetSuccessValueModifiers(actionType, currentSV));
  }

  #endregion

  #region Wound Helpers

  /// <summary>
  /// Gets the wound state for a specific body location.
  /// </summary>
  /// <param name="location">The body location.</param>
  /// <returns>The wound state, or null if no wounds at that location.</returns>
  public WoundState? GetWoundState(string location)
  {
    return WoundBehavior.GetLocationState(Character, location);
  }

  /// <summary>
  /// Gets all wound states across all body locations.
  /// </summary>
  /// <returns>Enumerable of location/state pairs.</returns>
  public IEnumerable<(string Location, WoundState State)> GetAllWoundStates()
  {
    return WoundBehavior.GetAllWoundStates(Character);
  }

  /// <summary>
  /// Gets the total number of wounds across all locations.
  /// </summary>
  public int TotalWoundCount => GetAllWoundStates().Sum(w => w.State.TotalWounds);

  /// <summary>
  /// Rolls a random body location for wound placement.
  /// </summary>
  /// <returns>The body location name.</returns>
  public static string GetRandomLocation()
  {
    return GetRandomLocation(new RandomDiceRoller());
  }

  /// <summary>
  /// Rolls a body location for wound placement using the spec's 1d12 hit-location
  /// table (1 = Head, rerolled 1-6 Head / 7-12 Torso; 2-6 Torso; 7 Left Arm;
  /// 8 Right Arm; 9-10 Left Leg; 11-12 Right Leg), via <see cref="Combat.HitLocationCalculator"/>.
  /// </summary>
  /// <param name="diceRoller">Dice roller to use.</param>
  /// <returns>The body location name (matches <see cref="Combat.HitLocation"/> names).</returns>
  public static string GetRandomLocation(IDiceRoller diceRoller)
  {
    return new Combat.HitLocationCalculator(diceRoller).DetermineHitLocation().ToString();
  }

  #endregion

  #region Poison Helpers

  /// <summary>
  /// Applies a poison to the character.
  /// </summary>
  /// <param name="poisonState">The poison configuration.</param>
  /// <param name="effectPortal">Portal for creating the effect.</param>
  public void ApplyPoison(PoisonState poisonState, IChildDataPortal<EffectRecord> effectPortal)
  {
    PoisonBehavior.ApplyPoison(Character, poisonState, effectPortal);
  }

  /// <summary>
  /// Checks if the character is currently poisoned.
  /// </summary>
  public bool IsPoisoned => PoisonBehavior.IsPoisoned(Character);

  /// <summary>
  /// Gets all active poison states.
  /// </summary>
  public IEnumerable<(string Name, PoisonState State)> GetActivePoisons()
  {
    return PoisonBehavior.GetActivePoisons(Character);
  }

  /// <summary>
  /// Gets the total AS penalty from all active poisons.
  /// </summary>
  public int TotalPoisonPenalty => PoisonBehavior.GetTotalPoisonPenalty(Character);

  #endregion

  #region Spell Buff Helpers

  /// <summary>
  /// Applies a spell buff to the character.
  /// </summary>
  /// <param name="buffState">The buff configuration.</param>
  /// <param name="effectPortal">Portal for creating the effect.</param>
  /// <returns>True if the buff was applied, false if it failed (e.g., already active).</returns>
  public bool ApplySpellBuff(SpellBuffState buffState, IChildDataPortal<EffectRecord> effectPortal)
  {
    return SpellBuffBehavior.ApplyBuff(Character, buffState, effectPortal);
  }

  /// <summary>
  /// Checks if a specific buff is active.
  /// </summary>
  /// <param name="buffName">The name of the buff.</param>
  /// <returns>True if the buff is active.</returns>
  public bool HasBuff(string buffName)
  {
    return SpellBuffBehavior.HasBuff(Character, buffName);
  }

  /// <summary>
  /// Gets all active spell buffs.
  /// </summary>
  public IEnumerable<(string Name, SpellBuffState State)> GetActiveBuffs()
  {
    return SpellBuffBehavior.GetActiveBuffs(Character);
  }

  /// <summary>
  /// Attempts to dispel a buff.
  /// </summary>
  /// <param name="buffName">The name of the buff to dispel.</param>
  /// <param name="dispelPower">The power of the dispel attempt.</param>
  /// <returns>True if the buff was dispelled.</returns>
  public bool TryDispelBuff(string buffName, int dispelPower)
  {
    return SpellBuffBehavior.TryDispel(Character, buffName, dispelPower);
  }

  #endregion

  #region Drug Helpers

  /// <summary>
  /// Applies a drug to the character.
  /// </summary>
  /// <param name="drugState">The drug configuration.</param>
  /// <param name="effectPortal">Portal for creating the effect.</param>
  /// <returns>Tuple of (success, message) indicating result and any warnings.</returns>
  public (bool Success, string Message) ApplyDrug(DrugState drugState, IChildDataPortal<EffectRecord> effectPortal)
  {
    return DrugBehavior.ApplyDrug(Character, drugState, effectPortal);
  }

  /// <summary>
  /// Checks if the character is under the influence of any drug.
  /// </summary>
  public bool IsUnderInfluence => DrugBehavior.IsUnderInfluence(Character);

  /// <summary>
  /// Checks if the character has overdosed on any drug.
  /// </summary>
  public bool HasOverdosed => DrugBehavior.HasOverdosed(Character);

  /// <summary>
  /// Gets all active drugs.
  /// </summary>
  public IEnumerable<(string Name, DrugState State)> GetActiveDrugs()
  {
    return DrugBehavior.GetActiveDrugs(Character);
  }

  /// <summary>
  /// Attempts to neutralize a drug with an antidote.
  /// </summary>
  /// <param name="drugName">The name of the drug to neutralize.</param>
  /// <param name="antidotePower">The power/quality of the antidote.</param>
  /// <returns>True if the drug was neutralized.</returns>
  public bool TryNeutralizeDrug(string drugName, int antidotePower)
  {
    return DrugBehavior.TryNeutralize(Character, drugName, antidotePower);
  }

  #endregion

  #region Query Helpers






  /// <summary>
  /// Gets effects at a specific body location.
  /// </summary>
  /// <param name="location">The body location.</param>
  /// <returns>Effects at that location.</returns>
  public IEnumerable<EffectRecord> GetEffectsAtLocation(string location)
  {
    return this.Where(e => e.Location == location);
  }

  /// <summary>
  /// Gets effects of a specific type.
  /// </summary>
  /// <param name="effectType">The effect type.</param>
  /// <returns>Effects of that type.</returns>
  public IEnumerable<EffectRecord> GetEffectsByType(EffectType effectType)
  {
    return this.Where(e => e.EffectType == effectType);
  }

  /// <summary>
  /// Checks if the character has any effect of a specific type.
  /// </summary>
  /// <param name="effectType">The effect type.</param>
  /// <returns>True if any active effect of that type exists.</returns>
  public bool HasEffect(EffectType effectType)
  {
    return this.Any(e => e.EffectType == effectType && e.IsActive);
  }

  /// <summary>
  /// Checks if the character has an effect with a specific name.
  /// </summary>
  /// <param name="effectName">The effect name.</param>
  /// <returns>True if any active effect with that name exists.</returns>
  public bool HasEffect(string effectName)
  {
    return this.Any(e => e.Name == effectName && e.IsActive);
  }

  #endregion

  #region Data Access

  [CreateChild]
  private void Create()
  {
    // Empty list on create
  }

  [FetchChild]
  private void Fetch(List<CharacterEffect>? effects, [Inject] IChildDataPortal<EffectRecord> effectPortal)
  {
    if (effects == null) return;
    using (LoadListMode)
    {
      foreach (var item in effects)
        Add(effectPortal.FetchChild(item));
    }
  }

  #endregion
}

/// <summary>
/// A character's suppression set as of the effects, the clock and the source cut-offs' last change
/// (design/POWERS.md "Built (stage 11)", review finding 6): which tags are suppressed (a suppressor always
/// suppresses, whether or not it is itself suppressed), by which effects, and which outside sources are cut
/// off. <see cref="EffectList.Suppression"/> computes it and invalidation drops it; every
/// <see cref="EffectRecord.IsSuppressed"/> reads it instead of re-parsing the effects.
/// </summary>
internal sealed class SuppressionState
{
  // tag (OrdinalIgnoreCase) -> the ids of the active effects suppressing it
  private readonly Dictionary<string, HashSet<Guid>> _suppressorsByTag;

  internal SuppressionState(Dictionary<string, HashSet<Guid>> suppressorsByTag,
    HashSet<string> cutOffSources, HashSet<Guid> suppressedIds)
  {
    _suppressorsByTag = suppressorsByTag;
    CutOffSources = cutOffSources;
    SuppressedIds = suppressedIds;
    Tags = new HashSet<string>(suppressorsByTag.Keys, StringComparer.OrdinalIgnoreCase);
  }

  /// <summary>The tags suppressed on the character: the union over its active effects' <c>Suppresses</c>.</summary>
  internal IReadOnlySet<string> Tags { get; }

  /// <summary>The outside source ids the character's effects draw on that are cut off for it.</summary>
  internal HashSet<string> CutOffSources { get; }

  /// <summary>The ids of the character's active effects suppressed now.</summary>
  internal HashSet<Guid> SuppressedIds { get; }

  /// <summary>
  /// Whether <paramref name="tag"/> is suppressed by an effect other than <paramref name="exceptId"/>: an
  /// effect is exempt only from its OWN suppression (an anti-magic shell inside another anti-magic field is
  /// suppressed; alone it isn't).
  /// </summary>
  internal bool SuppressedByOther(string tag, Guid exceptId) =>
    _suppressorsByTag.TryGetValue(tag, out var ids) && ids.Any(id => id != exceptId);

  /// <summary>
  /// The ids of the active effects suppressing <paramref name="tag"/> (a suppressor always suppresses, whether
  /// or not it is itself suppressed).
  /// </summary>
  internal IReadOnlyCollection<Guid> SuppressorsOf(string tag) =>
    _suppressorsByTag.TryGetValue(tag, out var ids) ? ids : [];
}
