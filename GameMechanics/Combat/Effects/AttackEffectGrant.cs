using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Threa.Dal.Dto;

namespace GameMechanics.Combat.Effects;

/// <summary>
/// Represents an effect to apply when an attack hits.
/// Used by weapons, ammunition, buffs, and equipped items to grant effects on attack.
/// </summary>
public class AttackEffectGrant
{
    /// <summary>
    /// Display name of the effect (e.g., "Burning", "Frost Damage", "Life Drain").
    /// </summary>
    [JsonPropertyName("effectName")]
    public string EffectName { get; set; } = string.Empty;

    /// <summary>
    /// Description of what the effect does.
    /// </summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>
    /// The type of effect to apply.
    /// </summary>
    [JsonPropertyName("effectType")]
    public EffectType EffectType { get; set; } = EffectType.Debuff;

    /// <summary>
    /// JSON-serialized behavior state for the effect.
    /// Structure depends on EffectType (e.g., DoT configuration, debuff modifiers).
    /// </summary>
    [JsonPropertyName("behaviorState")]
    public string? BehaviorState { get; set; }

    /// <summary>
    /// Duration of the effect in rounds. Null for permanent until removed.
    /// </summary>
    [JsonPropertyName("durationRounds")]
    public int? DurationRounds { get; set; }

    /// <summary>
    /// Bonus damage to add to the attack's SV.
    /// </summary>
    [JsonPropertyName("bonusDamage")]
    public int BonusDamage { get; set; }

    /// <summary>
    /// Type of bonus damage (for elemental/energy damage).
    /// </summary>
    [JsonPropertyName("bonusDamageType")]
    public DamageType? BonusDamageType { get; set; }

    /// <summary>
    /// When the bonus damage is dealt: always, or only when the weapon's damage gets through
    /// (armored target or not, or only an armored one), or only at an unarmored location.
    /// </summary>
    [JsonPropertyName("bonusDamageCondition")]
    public BonusDamageCondition BonusDamageCondition { get; set; }

    /// <summary>
    /// The source of this effect grant (weapon name, spell name, ammo type, etc.).
    /// Used for narrative descriptions.
    /// </summary>
    [JsonPropertyName("source")]
    public string? Source { get; set; }

    /// <summary>
    /// If true, this effect applies to the attacker instead of the target.
    /// Used for life-steal, self-buff on hit, etc.
    /// </summary>
    [JsonPropertyName("appliesToAttacker")]
    public bool AppliesToAttacker { get; set; }

    /// <summary>
    /// Chance for this effect to trigger (0.0 to 1.0). Default is 1.0 (always).
    /// </summary>
    [JsonPropertyName("triggerChance")]
    public double TriggerChance { get; set; } = 1.0;

    /// <summary>
    /// Whether this effect only triggers on critical hits.
    /// </summary>
    [JsonPropertyName("criticalOnly")]
    public bool CriticalOnly { get; set; }

    /// <summary>
    /// Icon name for UI display.
    /// </summary>
    [JsonPropertyName("iconName")]
    public string? IconName { get; set; }

    /// <summary>
    /// How this effect interacts with the target's armor at the hit location.
    /// Only evaluated for target effects (AppliesToAttacker == false).
    /// </summary>
    [JsonPropertyName("armorRule")]
    public ArmorInteractionRule ArmorRule { get; set; } = ArmorInteractionRule.PenetrationOnly;

    /// <summary>
    /// The damage class of this effect (1–4). The effect will not apply if the target's armor,
    /// shield, or inherent damage class equals or exceeds this value.
    /// Set to 0 to bypass the damage class check.
    /// </summary>
    [JsonPropertyName("effectDamageClass")]
    public int EffectDamageClass { get; set; } = 0;

    /// <summary>
    /// The effect that starts on whoever this effect was put on (the target, or the attacker) when
    /// it runs its course: the item effect's <see cref="ItemEffectDefinition.NextEffect"/>
    /// (design/EFFECTS_SYSTEM.md "When an Effect Ends: the Next Effect"). Null: nothing follows.
    /// Kept in the JSON too, so a buff's or a round's on-hit effect keeps it.
    /// </summary>
    [JsonPropertyName("nextEffect")]
    public NextEffect? NextEffect { get; set; }

    /// <summary>
    /// Nothing to put on a character: no name, or no duration and nothing to give but bonus damage
    /// (no behavior state, or one holding only the bonus damage). Bonus damage is resolved with the
    /// hit (AttackEffectService.BonusDamageFor); such an effect record would stay on the target for good.
    /// </summary>
    [JsonIgnore]
    public bool IsDamageOnly =>
        string.IsNullOrEmpty(EffectName) ||
        (DurationRounds == null && (string.IsNullOrEmpty(BehaviorState)
            || (BonusDamage > 0 && StateHoldsOnlyBonusDamage(BehaviorState))));

    // The bonus damage itself, and the item effect editor's bookkeeping (ItemEffectState) that
    // gives the target nothing
    private static readonly HashSet<string> BonusDamageStateKeys =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "bonusDamage", "bonusDamageType", "bonusDamageCondition", "appliesToAttacker",
            "EffectName", "Description", "ItemName", "TickIntervalRounds", "RoundsUntilTick",
            "IsRevealed", "IdentifyDifficulty", "RemovalDifficulty"
        };

    private static bool StateHoldsOnlyBonusDamage(string state)
    {
        try
        {
            using var doc = JsonDocument.Parse(state);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.EnumerateObject().All(p => BonusDamageStateKeys.Contains(p.Name)
                    || (p.NameEquals("Modifiers") && p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() == 0));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Creates an AttackEffectGrant for a simple bonus damage effect.
    /// </summary>
    public static AttackEffectGrant CreateBonusDamage(int damage, DamageType damageType, string source,
        BonusDamageCondition condition = BonusDamageCondition.Always)
    {
        return new AttackEffectGrant
        {
            EffectName = $"{damageType} Damage",
            Description = $"+{damage} {damageType} damage",
            BonusDamage = damage,
            BonusDamageType = damageType,
            BonusDamageCondition = condition,
            Source = source
        };
    }

    /// <summary>
    /// Creates an AttackEffectGrant for a damage-over-time effect.
    /// </summary>
    public static AttackEffectGrant CreateDotEffect(
        string effectName,
        int damagePerRound,
        DamageType damageType,
        int durationRounds,
        string source)
    {
        var dotState = new DotEffectState
        {
            DamagePerRound = damagePerRound,
            DamageType = damageType,
            DamageTarget = "FAT"
        };

        return new AttackEffectGrant
        {
            EffectName = effectName,
            Description = $"{damagePerRound} {damageType} damage per round for {durationRounds} rounds",
            EffectType = EffectType.Debuff,
            BehaviorState = System.Text.Json.JsonSerializer.Serialize(dotState),
            DurationRounds = durationRounds,
            Source = source
        };
    }

    /// <summary>
    /// Creates an AttackEffectGrant for a debuff effect (e.g., Slowed, Weakened).
    /// </summary>
    public static AttackEffectGrant CreateDebuff(
        string effectName,
        string? description,
        string? behaviorState,
        int durationRounds,
        string source)
    {
        return new AttackEffectGrant
        {
            EffectName = effectName,
            Description = description,
            EffectType = EffectType.Debuff,
            BehaviorState = behaviorState,
            DurationRounds = durationRounds,
            Source = source
        };
    }
}

/// <summary>
/// State data for damage-over-time effects.
/// </summary>
public class DotEffectState
{
    [JsonPropertyName("damagePerRound")]
    public int DamagePerRound { get; set; }

    [JsonPropertyName("damageType")]
    public DamageType DamageType { get; set; }

    [JsonPropertyName("damageTarget")]
    public string DamageTarget { get; set; } = "FAT"; // "FAT" or "VIT"
}
