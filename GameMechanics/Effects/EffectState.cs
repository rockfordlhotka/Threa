using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GameMechanics.Effects;

/// <summary>
/// State data stored in BehaviorState for generic effects with modifiers.
/// Supports attribute modifiers, skill modifiers, global AS modifiers,
/// and periodic damage/healing per tick.
/// </summary>
public class EffectState
{
    /// <summary>
    /// Effect name override (null = use effect's Name property).
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// Description override (null = use effect's Description property).
    /// </summary>
    public string? Description { get; set; }

    /// <summary>
    /// Icon identifier for display.
    /// </summary>
    public string? IconName { get; set; }

    /// <summary>
    /// Color for display (hex code or CSS class name).
    /// </summary>
    public string? Color { get; set; }

    /// <summary>
    /// Attribute name to modifier value (e.g., {"STR": 2, "DEX": -1}).
    /// </summary>
    public Dictionary<string, int>? AttributeModifiers { get; set; }

    /// <summary>
    /// Skill name to modifier value.
    /// </summary>
    public Dictionary<string, int>? SkillModifiers { get; set; }

    /// <summary>
    /// Global ability score modifier (applies to all checks).
    /// </summary>
    public int? ASModifier { get; set; }

    /// <summary>
    /// FAT damage per tick (for poisons, burns, etc.).
    /// </summary>
    public int? FatDamagePerTick { get; set; }

    /// <summary>
    /// VIT damage per tick (for poisons, burns, etc.).
    /// </summary>
    public int? VitDamagePerTick { get; set; }

    /// <summary>
    /// FAT healing per tick (for regeneration effects).
    /// </summary>
    public int? FatHealingPerTick { get; set; }

    /// <summary>
    /// VIT healing per tick (for regeneration effects).
    /// </summary>
    public int? VitHealingPerTick { get; set; }

    /// <summary>
    /// The light the effect gives its character (design/BATTLE_MAP.md stage 14: a glowing spell, a
    /// torch's item effect), in meters; null: none. Read by the map from any effect's state
    /// (<see cref="EffectLights"/>), whatever its kind.
    /// </summary>
    public Threa.Dal.Dto.EffectLightDto? Light { get; set; }

    /// <summary>
    /// What the effect does to sight (design/BATTLE_MAP.md stage 15: magical darkness round its
    /// character, invisibility, senses), in meters; null: nothing. Read by the map from any effect's
    /// state (<see cref="EffectVision"/>), whatever its kind.
    /// </summary>
    public Threa.Dal.Dto.EffectVisionDto? Vision { get; set; }

    /// <summary>
    /// The casting requirements the effect takes away from its character (design/POWERS.md "Suppression": gagged,
    /// no vocals; bound, no gestures; no components to hand): <see cref="Powers.PowerRequirementNames"/>. A power
    /// whose requirement is blocked can still be cast by skipping it (+1 TV). Null: none.
    /// </summary>
    public List<string>? BlocksRequirements { get; set; }

    /// <summary>
    /// The tags this effect suppresses on its character (design/POWERS.md "Built (stage 11)"): an anti-magic
    /// condition's <c>magical</c>, a null field's <c>psionic</c>, an EMP's <c>powered</c>
    /// (<see cref="Powers.PowerTags"/>); whoever carries the effect has those tags' powers suppressed and their
    /// lasting effects paused. A suppressed effect's own <see cref="Suppresses"/> doesn't suppress. Null: none.
    /// </summary>
    public List<string>? Suppresses { get; set; }

    /// <summary>
    /// The tags of the power that put the effect on (design/POWERS.md "Built (stage 11)": <see cref="Powers.PowerTags"/>,
    /// e.g. <c>["magical"]</c>), recorded when a power (a cast, a ritual's landing, a place's effect, an item power
    /// switched on or used, an enchantment's) puts it on. What can suppress it. Null: none - an effect stored before
    /// this stage, or put on by something that isn't a power (a GM's template, an item effect without power
    /// settings, a drug), has no tags and is never suppressed or dispelled by tag.
    /// </summary>
    public List<string>? PowerTags { get; set; }

    /// <summary>
    /// The outside sources the power that put the effect on drew on for its cost (their ids, from the
    /// <c>source:&lt;id&gt;</c> costs; design/POWERS.md "Built (stage 11)"): cut off, they pause the effect as a
    /// suppressed tag does. Null: none.
    /// </summary>
    public List<string>? PowerSources { get; set; }

    /// <summary>
    /// Behavior tags that activate different handlers.
    /// Examples: ["modifier", "end-of-round-trigger", "narrative", "equipment-driven"]
    /// </summary>
    public List<string>? BehaviorTags { get; set; }

    /// <summary>
    /// Freeform JSON for effect-specific custom data.
    /// </summary>
    public string? CustomData { get; set; }

    /// <summary>
    /// Returns true if any modifier is set.
    /// </summary>
    public bool HasModifiers =>
        ASModifier.HasValue ||
        (AttributeModifiers?.Count > 0) ||
        (SkillModifiers?.Count > 0);

    /// <summary>
    /// Returns true if any damage or healing per tick is set.
    /// </summary>
    public bool HasTickEffects =>
        FatDamagePerTick.HasValue ||
        VitDamagePerTick.HasValue ||
        FatHealingPerTick.HasValue ||
        VitHealingPerTick.HasValue;

    /// <summary>
    /// Gets the modifier for a specific attribute.
    /// Returns 0 if not set.
    /// </summary>
    /// <param name="attrName">Attribute name (e.g., "STR", "DEX").</param>
    public int GetAttributeModifier(string attrName)
    {
        if (AttributeModifiers == null)
            return 0;
        return AttributeModifiers.TryGetValue(attrName, out int value) ? value : 0;
    }

    /// <summary>
    /// Gets the modifier for a specific skill.
    /// Returns 0 if not set.
    /// </summary>
    /// <param name="skillName">Skill name.</param>
    public int GetSkillModifier(string skillName)
    {
        if (SkillModifiers == null)
            return 0;
        return SkillModifiers.TryGetValue(skillName, out int value) ? value : 0;
    }

    /// <summary>
    /// Checks if a specific behavior tag is present.
    /// </summary>
    /// <param name="tag">The tag to check for.</param>
    public bool HasBehaviorTag(string tag)
    {
        return BehaviorTags?.Contains(tag) ?? false;
    }

    /// <summary>
    /// Serializes this state to JSON for storage in BehaviorState.
    /// </summary>
    public string Serialize() => JsonSerializer.Serialize(this);

    // What the GM's effect form sets (EffectForm); the rest of a stored state is the behavior's own
    // (what a power recorded in it - PowerTags, PowerSources - is not the form's: it carries through an edit)
    private static readonly string[] FormKeys =
    [
        nameof(Description), nameof(ASModifier), nameof(AttributeModifiers), nameof(SkillModifiers),
        nameof(FatDamagePerTick), nameof(VitDamagePerTick), nameof(FatHealingPerTick), nameof(VitHealingPerTick),
        nameof(Light), nameof(Vision), nameof(BlocksRequirements), nameof(Suppresses)
    ];

    /// <summary>
    /// <paramref name="storedJson"/> (an effect's or a template's behavior state) with the effect
    /// form's settings replaced by <paramref name="form"/>'s (a null one removed), every other key
    /// (behavior tags, custom data, another behavior's own state) kept as it was. A stored state that
    /// isn't a JSON object starts afresh.
    /// </summary>
    public static string ApplyFormSettings(string? storedJson, EffectState form)
    {
        JsonObject result;
        try
        {
            result = string.IsNullOrWhiteSpace(storedJson) ? [] : JsonNode.Parse(storedJson) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            result = [];
        }
        var settings = JsonSerializer.SerializeToNode(form)!.AsObject();
        // Only the exact keys the form writes (and EffectState reads): a differently cased key is another behavior's
        foreach (var key in FormKeys)
        {
            result.Remove(key);
            if (settings[key] is { } value)
                result[key] = value.DeepClone();
        }
        return result.ToJsonString();
    }

    /// <summary>
    /// The behavior state JSON with what put an effect on recorded in it (design/POWERS.md "Built (stage 11)"):
    /// the power's tags and the outside sources its cost drew on. Every other key (the behavior's own state, the
    /// light and sight, what a power recorded before) is kept; a state that isn't a JSON object starts afresh.
    /// Nulls and empty lists leave <paramref name="stateJson"/> as it was.
    /// </summary>
    public static string? WithPower(string? stateJson, IReadOnlyList<string>? powerTags, IReadOnlyList<string>? powerSources)
    {
        if ((powerTags is null or { Count: 0 }) && (powerSources is null or { Count: 0 }))
            return stateJson;
        JsonObject obj;
        try
        {
            obj = string.IsNullOrWhiteSpace(stateJson) ? [] : JsonNode.Parse(stateJson) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            obj = [];
        }
        if (powerTags is { Count: > 0 } tags)
            obj[nameof(PowerTags)] = JsonSerializer.SerializeToNode(tags.Distinct().ToList());
        if (powerSources is { Count: > 0 } sources)
            obj[nameof(PowerSources)] = JsonSerializer.SerializeToNode(sources.Distinct().ToList());
        return obj.ToJsonString();
    }

    /// <summary>
    /// Deserializes effect state from BehaviorState JSON.
    /// Returns empty state if json is null, empty or not an EffectState.
    /// </summary>
    public static EffectState Deserialize(string? json)
    {
        if (string.IsNullOrEmpty(json))
            return new EffectState();
        try
        {
            return JsonSerializer.Deserialize<EffectState>(json) ?? new EffectState();
        }
        catch (JsonException)
        {
            // Another behavior's state that doesn't read as one: no ordinary settings
            return new EffectState();
        }
    }

    /// <summary>
    /// Creates a new EffectState with attribute modifiers.
    /// </summary>
    public static EffectState WithAttributeModifiers(params (string attr, int mod)[] modifiers)
    {
        var state = new EffectState
        {
            AttributeModifiers = new Dictionary<string, int>()
        };
        foreach (var (attr, mod) in modifiers)
        {
            state.AttributeModifiers[attr] = mod;
        }
        return state;
    }

    /// <summary>
    /// Creates a new EffectState with a global AS modifier.
    /// </summary>
    public static EffectState WithASModifier(int modifier)
    {
        return new EffectState { ASModifier = modifier };
    }

    /// <summary>
    /// Creates a new EffectState for damage-over-time effects.
    /// </summary>
    public static EffectState WithDamagePerTick(int fatDamage, int vitDamage = 0)
    {
        return new EffectState
        {
            FatDamagePerTick = fatDamage > 0 ? fatDamage : null,
            VitDamagePerTick = vitDamage > 0 ? vitDamage : null
        };
    }

    /// <summary>
    /// Creates a new EffectState for healing-over-time effects.
    /// </summary>
    public static EffectState WithHealingPerTick(int fatHealing, int vitHealing = 0)
    {
        return new EffectState
        {
            FatHealingPerTick = fatHealing > 0 ? fatHealing : null,
            VitHealingPerTick = vitHealing > 0 ? vitHealing : null
        };
    }
}
