using System;
using System.Collections.Generic;
using System.Text.Json;
using Threa.Dal.Dto;

namespace GameMechanics.Effects.Behaviors;

/// <summary>
/// State data stored in BehaviorState for debuff effects.
/// Used for combat penalties like Physicality failure debuffs.
/// </summary>
public class DebuffState
{
  /// <summary>
  /// Penalty to attack ability scores (negative value).
  /// Applied to all attack-type skill checks.
  /// </summary>
  public int AttackPenalty { get; set; }

  /// <summary>
  /// Penalty to defense ability scores (negative value).
  /// Applied to all defense-type skill checks.
  /// </summary>
  public int DefensePenalty { get; set; }

  /// <summary>
  /// Penalty to all ability scores (negative value).
  /// Applied to all skill checks.
  /// </summary>
  public int GlobalPenalty { get; set; }

  /// <summary>
  /// Penalties to specific skills (skill ID -> penalty value).
  /// Negative values are penalties.
  /// </summary>
  public Dictionary<string, int>? SkillPenalties { get; set; }

  /// <summary>
  /// Penalties to specific attributes (attribute name -> penalty value).
  /// Negative values are penalties. Affects all skills using that attribute.
  /// </summary>
  public Dictionary<string, int>? AttributePenalties { get; set; }

  /// <summary>
  /// Keys of the stored state this class doesn't know (another setting on the same effect, such as
  /// its light, design/BATTLE_MAP.md stage 14: <see cref="GameMechanics.Effects.EffectLights"/>), kept
  /// when the behavior writes its state back.
  /// </summary>
  [System.Text.Json.Serialization.JsonExtensionData]
  public Dictionary<string, JsonElement>? Extra { get; set; }

  public string Serialize() => JsonSerializer.Serialize(this, new JsonSerializerOptions
  {
    DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
  });

  public static DebuffState Deserialize(string? json)
  {
    if (string.IsNullOrEmpty(json))
      return new DebuffState();
    try
    {
      return JsonSerializer.Deserialize<DebuffState>(json) ?? new DebuffState();
    }
    catch
    {
      return new DebuffState();
    }
  }
}

/// <summary>
/// Behavior for temporary debuff effects.
/// Handles combat penalties from failed Physicality checks, etc. (<see cref="DebuffState"/>), and
/// what the GM sets in the effect form or a template (<see cref="EffectState"/>: modifiers and
/// per-round damage/healing, as every ordinary effect has them; a drug's crash is one). The two
/// states have no field in common, so an effect has the one it was made with.
/// </summary>
public class DebuffBehavior : IEffectBehavior
{
  public EffectType EffectType => EffectType.Debuff;

  private static readonly GenericEffectBehavior Ordinary = new();

  public EffectAddResult OnAdding(EffectRecord effect, CharacterEdit character)
  {
    // Debuffs stack - don't replace existing ones
    return EffectAddResult.AddNormally();
  }

  public void OnApply(EffectRecord effect, CharacterEdit character)
  {
    // Initialize state if not set
    if (string.IsNullOrEmpty(effect.BehaviorState))
    {
      var state = new DebuffState();
      effect.BehaviorState = state.Serialize();
    }
  }

  public EffectTickResult OnTick(EffectRecord effect, CharacterEdit character)
  {
    // Debuffs expire based on duration - expiration is handled by EffectList.EndOfRound
    // using IsExpired(currentGameTimeSeconds); a GM-made one deals its per-round damage/healing
    return Ordinary.OnTick(effect, character);
  }

  public void OnExpire(EffectRecord effect, CharacterEdit character)
  {
    // No special cleanup needed
  }

  public void OnRemove(EffectRecord effect, CharacterEdit character)
  {
    // No special cleanup needed
  }

  public IEnumerable<EffectModifier> GetAttributeModifiers(EffectRecord effect, string attributeName, int baseValue)
  {
    var state = DebuffState.Deserialize(effect.BehaviorState);

    // Apply attribute-specific penalties
    if (state.AttributePenalties != null &&
        state.AttributePenalties.TryGetValue(attributeName, out var penalty) &&
        penalty != 0)
    {
      yield return new EffectModifier
      {
        Description = $"{effect.Name} ({attributeName})",
        Value = penalty
      };
    }

    foreach (var modifier in Ordinary.GetAttributeModifiers(effect, attributeName, baseValue))
      yield return modifier;
  }

  public IEnumerable<EffectModifier> GetAbilityScoreModifiers(EffectRecord effect, string skillName, string attributeName, int currentAS)
  {
    var state = DebuffState.Deserialize(effect.BehaviorState);

    // Apply global penalty to all skills
    if (state.GlobalPenalty != 0)
    {
      yield return new EffectModifier
      {
        Description = effect.Name,
        Value = state.GlobalPenalty,
        TargetSkill = skillName
      };
    }

    // Apply attack penalty (for now, applies to all skills - could be refined based on skill type)
    if (state.AttackPenalty != 0)
    {
      yield return new EffectModifier
      {
        Description = $"{effect.Name} (Attack)",
        Value = state.AttackPenalty,
        TargetSkill = skillName
      };
    }

    // Apply defense penalty
    if (state.DefensePenalty != 0)
    {
      yield return new EffectModifier
      {
        Description = $"{effect.Name} (Defense)",
        Value = state.DefensePenalty,
        TargetSkill = skillName
      };
    }

    // Apply skill-specific penalties
    if (state.SkillPenalties != null &&
        state.SkillPenalties.TryGetValue(skillName, out var skillPenalty) &&
        skillPenalty != 0)
    {
      yield return new EffectModifier
      {
        Description = $"{effect.Name} ({skillName})",
        Value = skillPenalty,
        TargetSkill = skillName
      };
    }

    foreach (var modifier in Ordinary.GetAbilityScoreModifiers(effect, skillName, attributeName, currentAS))
      yield return modifier;
  }

  public IEnumerable<EffectModifier> GetSuccessValueModifiers(EffectRecord effect, string actionType, int currentSV)
  {
    // Debuffs modify AS, not SV directly
    return [];
  }

  /// <summary>Only a GM-made debuff's per-round damage or healing acts per round (its penalties don't tick).</summary>
  public int? RoundsUntilNextAction(EffectRecord effect, CharacterEdit character) =>
    Ordinary.RoundsUntilNextAction(effect, character);

  /// <summary>
  /// Applies the attacker AV penalty from a poor Physicality damage-bonus check
  /// (negative RVs on the RVS chart, e.g. "-2 AV for 2 rounds").
  /// Does nothing when the penalty or duration is zero.
  /// </summary>
  /// <returns>The created effect, or null if no penalty applied.</returns>
  public static EffectRecord? ApplyPhysicalityPenalty(
    CharacterEdit character,
    Csla.IChildDataPortal<EffectRecord> effectPortal,
    int attackPenalty,
    int durationRounds,
    string? description) =>
    ApplyAttackPenalty(character, effectPortal, attackPenalty, durationRounds, "Overexertion", "Physicality Check", description);

  /// <summary>
  /// Puts an AV penalty for some rounds on <paramref name="character"/> (the RV chart's bad-failure entries: the
  /// Physicality check's, a power's failed cast, design/POWERS.md stage 5d). Does nothing when the penalty or duration is
  /// zero. Timed from the character's clock (a child created before it is added has no parent to read it from).
  /// </summary>
  public static EffectRecord? ApplyAttackPenalty(
    CharacterEdit character,
    Csla.IChildDataPortal<EffectRecord> effectPortal,
    int attackPenalty,
    int durationRounds,
    string name,
    string source,
    string? description)
  {
    if (attackPenalty >= 0 || durationRounds <= 0)
      return null;

    var state = new DebuffState { AttackPenalty = attackPenalty };
    var debuff = effectPortal.CreateChild(
      EffectType.Debuff,
      name,
      (string?)null,
      (long?)(durationRounds * (long)GameRules.SecondsPerRound),
      state.Serialize(),
      character.CurrentGameTimeSeconds);
    debuff.Description = description ?? $"{attackPenalty} AV for {durationRounds} round(s)";
    debuff.Source = source;

    character.Effects.AddEffect(debuff);
    return debuff;
  }
}
