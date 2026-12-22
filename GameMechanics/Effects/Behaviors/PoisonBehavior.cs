using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using GameMechanics.Effects;
using Threa.Dal.Dto;

namespace GameMechanics.Effects.Behaviors;

/// <summary>
/// Defines the type of damage a poison deals.
/// </summary>
public enum PoisonDamageType
{
  /// <summary>
  /// Deals only fatigue damage (sleepy/sedative poisons).
  /// </summary>
  FatigueOnly,

  /// <summary>
  /// Deals only vitality damage (lethal poisons).
  /// </summary>
  VitalityOnly,

  /// <summary>
  /// Deals both fatigue and vitality damage.
  /// </summary>
  Combined
}

/// <summary>
/// State data stored in BehaviorState for poison effects.
/// </summary>
public class PoisonState
{
  /// <summary>
  /// The type of damage this poison deals.
  /// </summary>
  public PoisonDamageType DamageType { get; set; } = PoisonDamageType.FatigueOnly;

  /// <summary>
  /// Initial/base fatigue damage per tick.
  /// </summary>
  public int BaseFatigueDamage { get; set; }

  /// <summary>
  /// Initial/base vitality damage per tick.
  /// </summary>
  public int BaseVitalityDamage { get; set; }

  /// <summary>
  /// Rounds between damage applications.
  /// </summary>
  public int TickIntervalRounds { get; set; } = 10;

  /// <summary>
  /// Rounds until next damage tick.
  /// </summary>
  public int RoundsUntilNextTick { get; set; }

  /// <summary>
  /// Total duration of the poison in rounds.
  /// </summary>
  public int TotalDurationRounds { get; set; }

  /// <summary>
  /// Rounds elapsed since poison was applied.
  /// </summary>
  public int ElapsedRounds { get; set; }

  /// <summary>
  /// Initial AS penalty when poison is fresh.
  /// </summary>
  public int BaseASPenalty { get; set; }

  /// <summary>
  /// Whether this poison can create wounds on severe ticks.
  /// </summary>
  public bool CanCreateWounds { get; set; }

  /// <summary>
  /// Threshold (as % of duration remaining) below which wounds may occur.
  /// For example, 0.25 means wounds can occur in the first 25% of the poison's duration.
  /// </summary>
  public double WoundThreshold { get; set; } = 0.25;

  /// <summary>
  /// Current number of stacks (for intensifying poisons).
  /// </summary>
  public int Stacks { get; set; } = 1;

  /// <summary>
  /// Maximum stacks this poison can have.
  /// </summary>
  public int MaxStacks { get; set; } = 3;

  /// <summary>
  /// Name of the poison for display purposes.
  /// </summary>
  public string PoisonName { get; set; } = "Poison";

  /// <summary>
  /// Gets the current effectiveness multiplier (1.0 at start, decreasing to 0 at end).
  /// </summary>
  public double EffectivenessMultiplier
  {
    get
    {
      if (TotalDurationRounds <= 0) return 1.0;
      var remaining = Math.Max(0, TotalDurationRounds - ElapsedRounds);
      return (double)remaining / TotalDurationRounds;
    }
  }

  /// <summary>
  /// Gets the current fatigue damage per tick (diminishes over time).
  /// </summary>
  public int CurrentFatigueDamage
  {
    get
    {
      var baseDmg = BaseFatigueDamage * Stacks;
      var scaled = (int)Math.Ceiling(baseDmg * EffectivenessMultiplier);
      return Math.Max(0, scaled);
    }
  }

  /// <summary>
  /// Gets the current vitality damage per tick (diminishes over time).
  /// </summary>
  public int CurrentVitalityDamage
  {
    get
    {
      var baseDmg = BaseVitalityDamage * Stacks;
      var scaled = (int)Math.Ceiling(baseDmg * EffectivenessMultiplier);
      return Math.Max(0, scaled);
    }
  }

  /// <summary>
  /// Gets the current AS penalty (diminishes over time).
  /// </summary>
  public int CurrentASPenalty
  {
    get
    {
      // Work with absolute value, then negate
      var absBase = Math.Abs(BaseASPenalty) * Stacks;
      var scaled = (int)Math.Ceiling(absBase * EffectivenessMultiplier);
      return -scaled; // Always negative or zero
    }
  }

  /// <summary>
  /// Whether the poison is in its most dangerous phase (can create wounds).
  /// </summary>
  public bool IsInWoundPhase => CanCreateWounds && EffectivenessMultiplier >= (1.0 - WoundThreshold);

  /// <summary>
  /// Keys of the stored state this class doesn't know (another setting on the same effect, such as
  /// its light, design/BATTLE_MAP.md stage 14: <see cref="GameMechanics.Effects.EffectLights"/>), kept
  /// when the behavior writes its state back.
  /// </summary>
  [System.Text.Json.Serialization.JsonExtensionData]
  public Dictionary<string, JsonElement>? Extra { get; set; }

  /// <summary>
  /// Serializes this state to JSON for storage in BehaviorState.
  /// </summary>
  public string Serialize() => JsonSerializer.Serialize(this);

  /// <summary>
  /// Deserializes poison state from BehaviorState JSON.
  /// </summary>
  public static PoisonState Deserialize(string? json)
  {
    if (string.IsNullOrEmpty(json))
      return new PoisonState();
    return JsonSerializer.Deserialize<PoisonState>(json) ?? new PoisonState();
  }

  /// <summary>
  /// Creates a weak/sleepy poison (FAT only).
  /// </summary>
  public static PoisonState CreateWeakPoison(int durationRounds = 200, int tickInterval = 20)
  {
    return new PoisonState
    {
      PoisonName = "Weak Poison",
      DamageType = PoisonDamageType.FatigueOnly,
      BaseFatigueDamage = 2,
      BaseVitalityDamage = 0,
      TickIntervalRounds = tickInterval,
      RoundsUntilNextTick = tickInterval,
      TotalDurationRounds = durationRounds,
      BaseASPenalty = -1,
      CanCreateWounds = false
    };
  }

  /// <summary>
  /// Creates a strong/lethal poison (VIT damage, can wound).
  /// </summary>
  public static PoisonState CreateStrongPoison(int durationRounds = 100, int tickInterval = 10)
  {
    return new PoisonState
    {
      PoisonName = "Strong Poison",
      DamageType = PoisonDamageType.VitalityOnly,
      BaseFatigueDamage = 0,
      BaseVitalityDamage = 2,
      TickIntervalRounds = tickInterval,
      RoundsUntilNextTick = tickInterval,
      TotalDurationRounds = durationRounds,
      BaseASPenalty = -2,
      CanCreateWounds = true,
      WoundThreshold = 0.25
    };
  }

  /// <summary>
  /// Creates a deadly poison (both damage types, wounds).
  /// </summary>
  public static PoisonState CreateDeadlyPoison(int durationRounds = 60, int tickInterval = 5)
  {
    return new PoisonState
    {
      PoisonName = "Deadly Poison",
      DamageType = PoisonDamageType.Combined,
      BaseFatigueDamage = 3,
      BaseVitalityDamage = 2,
      TickIntervalRounds = tickInterval,
      RoundsUntilNextTick = tickInterval,
      TotalDurationRounds = durationRounds,
      BaseASPenalty = -3,
      CanCreateWounds = true,
      WoundThreshold = 0.5
    };
  }

  /// <summary>
  /// Creates a sleep poison (high FAT damage, no VIT).
  /// </summary>
  public static PoisonState CreateSleepPoison(int durationRounds = 100, int tickInterval = 5)
  {
    return new PoisonState
    {
      PoisonName = "Sleep Poison",
      DamageType = PoisonDamageType.FatigueOnly,
      BaseFatigueDamage = 4,
      BaseVitalityDamage = 0,
      TickIntervalRounds = tickInterval,
      RoundsUntilNextTick = tickInterval,
      TotalDurationRounds = durationRounds,
      BaseASPenalty = -2,
      CanCreateWounds = false
    };
  }
}

/// <summary>
/// Behavior implementation for poison effects.
/// Poisons deal periodic damage that diminishes over time.
/// </summary>
public class PoisonBehavior : IEffectBehavior
{
  public EffectType EffectType => EffectType.Poison;

  public EffectAddResult OnAdding(EffectRecord effect, CharacterEdit character)
  {
    var newState = PoisonState.Deserialize(effect.BehaviorState);

    // Check if this is a generic EffectState (from the effect form) rather than a proper PoisonState.
    // If TotalDurationRounds is 0, it's likely an EffectState - preserve it as-is to allow fallback handling.
    bool isGenericEffectState = newState.TotalDurationRounds <= 0;

    // Check for existing poison of the same name (only for proper PoisonState effects)
    if (!isGenericEffectState)
    {
      var existingPoison = character.Effects
        .Where(e => e.EffectType == EffectType.Poison && e.IsActive)
        .FirstOrDefault(e =>
        {
          var state = PoisonState.Deserialize(e.BehaviorState);
          return state.PoisonName == newState.PoisonName;
        });

      if (existingPoison != null)
      {
        var existingState = PoisonState.Deserialize(existingPoison.BehaviorState);

        // Stack if not at max
        if (existingState.Stacks < existingState.MaxStacks)
        {
          existingState.Stacks++;
          // Reset duration on stack
          existingState.ElapsedRounds = 0;
          existingState.RoundsUntilNextTick = existingState.TickIntervalRounds;
          existingPoison.BehaviorState = existingState.Serialize();

          return EffectAddResult.Reject($"Poison stacked to {existingState.Stacks}");
        }
        else
        {
          // At max stacks - just refresh duration
          existingState.ElapsedRounds = 0;
          existingState.RoundsUntilNextTick = existingState.TickIntervalRounds;
          existingPoison.BehaviorState = existingState.Serialize();

          return EffectAddResult.Reject("Poison refreshed (max stacks)");
        }
      }

      // New poison - initialize state
      if (newState.RoundsUntilNextTick == 0)
        newState.RoundsUntilNextTick = newState.TickIntervalRounds;

      effect.BehaviorState = newState.Serialize();
    }
    // For generic EffectState, preserve the original BehaviorState as-is
    // The OnTick/GetModifiers methods will handle the fallback to EffectState

    return EffectAddResult.AddNormally();
  }

  public void OnApply(EffectRecord effect, CharacterEdit character)
  {
    // Poison doesn't deal immediate damage on application
    // (though we could add a "first strike" damage here if desired)
  }

  public EffectTickResult OnTick(EffectRecord effect, CharacterEdit character)
  {
    var state = PoisonState.Deserialize(effect.BehaviorState);

    // Check if this is a proper PoisonState (created via ApplyPoison) or a generic EffectState
    // (created via the generic effect form). If TotalDurationRounds is 0, it's likely an EffectState.
    if (state.TotalDurationRounds <= 0)
    {
      // Fall back to generic tick behavior for effects created via generic form
      return ApplyGenericTick(effect, character);
    }

    // Advance elapsed time
    state.ElapsedRounds++;

    // Check if poison has run its course
    if (state.ElapsedRounds >= state.TotalDurationRounds)
    {
      effect.BehaviorState = state.Serialize();
      return EffectTickResult.ExpireEarly("Poison has run its course");
    }

    // Check for damage tick
    state.RoundsUntilNextTick--;
    if (state.RoundsUntilNextTick <= 0)
    {
      // Apply damage based on poison type
      ApplyPoisonDamage(state, character);

      // Reset tick counter
      state.RoundsUntilNextTick = state.TickIntervalRounds;
    }

    effect.BehaviorState = state.Serialize();
    return EffectTickResult.Continue();
  }

  /// <summary>
  /// Applies generic tick behavior for poison effects created via the generic effect form.
  /// Uses EffectState's FatDamagePerTick/VitDamagePerTick instead of PoisonState.
  /// </summary>
  /// <summary>
  /// A GM-made poison (the effect form's state) every round while it deals damage or healing; a
  /// poison made in code counts its own rounds, so every round.
  /// </summary>
  public int? RoundsUntilNextAction(EffectRecord effect, CharacterEdit character)
  {
    if (PoisonState.Deserialize(effect.BehaviorState).TotalDurationRounds <= 0)
      return GenericEffectBehavior.TicksSomething(EffectState.Deserialize(effect.BehaviorState)) ? 1 : null;
    return 1;
  }

  private static EffectTickResult ApplyGenericTick(EffectRecord effect, CharacterEdit character)
  {
    var effectState = EffectState.Deserialize(effect.BehaviorState);

    // Apply FAT damage per tick
    if (effectState.FatDamagePerTick.HasValue && effectState.FatDamagePerTick.Value > 0)
    {
      character.Fatigue.PendingDamage += effectState.FatDamagePerTick.Value;
    }

    // Apply VIT damage per tick
    if (effectState.VitDamagePerTick.HasValue && effectState.VitDamagePerTick.Value > 0)
    {
      character.Vitality.PendingDamage += effectState.VitDamagePerTick.Value;
    }

    // Apply FAT healing per tick
    if (effectState.FatHealingPerTick.HasValue && effectState.FatHealingPerTick.Value > 0)
    {
      character.Fatigue.PendingHealing += effectState.FatHealingPerTick.Value;
    }

    // Apply VIT healing per tick
    if (effectState.VitHealingPerTick.HasValue && effectState.VitHealingPerTick.Value > 0)
    {
      character.Vitality.PendingHealing += effectState.VitHealingPerTick.Value;
    }

    return EffectTickResult.Continue();
  }

  private void ApplyPoisonDamage(PoisonState state, CharacterEdit character)
  {
    // Apply fatigue damage if applicable
    if (state.DamageType == PoisonDamageType.FatigueOnly ||
        state.DamageType == PoisonDamageType.Combined)
    {
      var fatDamage = state.CurrentFatigueDamage;
      if (fatDamage > 0)
      {
        character.Fatigue.PendingDamage += fatDamage;
      }
    }

    // Apply vitality damage if applicable
    if (state.DamageType == PoisonDamageType.VitalityOnly ||
        state.DamageType == PoisonDamageType.Combined)
    {
      var vitDamage = state.CurrentVitalityDamage;
      if (vitDamage > 0)
      {
        character.Vitality.PendingDamage += vitDamage;
      }
    }

    // Extra VIT damage during the dangerous (wound) phase: poison is more aggressive then.
    // It is damage like any other - into the pending pool, where the end of the round applies
    // it; it never becomes wounds by itself (Rocky 2026-12-22: no overflow wounds once the
    // damage kills - GAME_RULES_SPECIFICATION.md "Death and the chronicle")
    if (state.IsInWoundPhase && state.CurrentVitalityDamage > 0)
    {
      character.Vitality.PendingDamage += 1;
    }
  }

  public void OnExpire(EffectRecord effect, CharacterEdit character)
  {
    // Poison wears off naturally - no special effects
  }

  public void OnRemove(EffectRecord effect, CharacterEdit character)
  {
    // Poison is cured/neutralized - no lingering effects
  }

  public IEnumerable<EffectModifier> GetAttributeModifiers(EffectRecord effect, string attributeName, int baseValue)
  {
    var state = PoisonState.Deserialize(effect.BehaviorState);

    // Fall back to EffectState for generic effects
    if (state.TotalDurationRounds <= 0)
    {
      var effectState = EffectState.Deserialize(effect.BehaviorState);
      var modifier = effectState.GetAttributeModifier(attributeName);
      if (modifier != 0)
      {
        return
        [
          new EffectModifier
          {
            Description = effect.Name,
            Value = modifier,
            TargetAttribute = attributeName
          }
        ];
      }
      return [];
    }

    // Poisons don't directly modify attributes (in PoisonState mode)
    return [];
  }

  public IEnumerable<EffectModifier> GetAbilityScoreModifiers(EffectRecord effect, string skillName, string attributeName, int currentAS)
  {
    var state = PoisonState.Deserialize(effect.BehaviorState);

    // Fall back to EffectState for generic effects
    if (state.TotalDurationRounds <= 0)
    {
      return GetGenericAbilityScoreModifiers(effect, skillName);
    }

    var penalty = state.CurrentASPenalty;
    if (penalty >= 0)
      return [];

    return
    [
      new EffectModifier
      {
        Description = $"{state.PoisonName} ({state.Stacks}x)",
        Value = penalty
      }
    ];
  }

  /// <summary>
  /// Gets ability score modifiers from EffectState for generic poison effects.
  /// </summary>
  private static IEnumerable<EffectModifier> GetGenericAbilityScoreModifiers(EffectRecord effect, string skillName)
  {
    var effectState = EffectState.Deserialize(effect.BehaviorState);
    var modifiers = new List<EffectModifier>();

    // Apply global AS modifier
    if (effectState.ASModifier.HasValue && effectState.ASModifier.Value != 0)
    {
      modifiers.Add(new EffectModifier
      {
        Description = effect.Name,
        Value = effectState.ASModifier.Value,
        TargetSkill = skillName
      });
    }

    // Apply skill-specific modifier
    var skillModifier = effectState.GetSkillModifier(skillName);
    if (skillModifier != 0)
    {
      modifiers.Add(new EffectModifier
      {
        Description = $"{effect.Name} ({skillName})",
        Value = skillModifier,
        TargetSkill = skillName
      });
    }

    return modifiers;
  }

  public IEnumerable<EffectModifier> GetSuccessValueModifiers(EffectRecord effect, string actionType, int currentSV)
  {
    // Poisons don't modify success values directly
    return [];
  }

  /// <summary>
  /// Applies a poison to a character.
  /// </summary>
  /// <param name="character">The character to poison.</param>
  /// <param name="poisonState">The poison configuration.</param>
  /// <param name="effectPortal">Portal for creating the effect.</param>
  public static void ApplyPoison(CharacterEdit character, PoisonState poisonState, Csla.IChildDataPortal<EffectRecord> effectPortal)
  {
    var effect = effectPortal.CreateChild(
      EffectType.Poison,
      poisonState.PoisonName,
      null, // No location for poison
      poisonState.TotalDurationRounds,
      poisonState.Serialize());

    character.Effects.AddEffect(effect);
  }

  /// <summary>
  /// Checks if a character is poisoned.
  /// </summary>
  public static bool IsPoisoned(CharacterEdit character)
  {
    return character.Effects.HasEffect(EffectType.Poison);
  }

  /// <summary>
  /// Gets all active poison states on a character.
  /// </summary>
  public static IEnumerable<(string Name, PoisonState State)> GetActivePoisons(CharacterEdit character)
  {
    return character.Effects
      .Where(e => e.EffectType == EffectType.Poison && e.IsActive)
      .Select(e => (e.Name, PoisonState.Deserialize(e.BehaviorState)));
  }

  /// <summary>
  /// Gets the total AS penalty from all active poisons.
  /// </summary>
  public static int GetTotalPoisonPenalty(CharacterEdit character)
  {
    return character.Effects
      .Where(e => e.EffectType == EffectType.Poison && e.IsActive)
      .Sum(e => PoisonState.Deserialize(e.BehaviorState).CurrentASPenalty);
  }
}
