using System.Collections.Generic;
using System.Linq;
using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using Threa.Dal.Dto;

namespace GameMechanics.Items;

/// <summary>
/// Plain words for an item effect, for the GM's item editor: when it happens (worded for the kind
/// of item) and what it does.
/// </summary>
public static class ItemEffectSummary
{
    /// <summary>The triggers a GM can pick, in order. "When the wearer is hit" isn't in play yet.</summary>
    public static IReadOnlyList<ItemEffectTrigger> Triggers(ItemType itemType) => itemType == ItemType.Ammunition
        ? [ItemEffectTrigger.OnAttackWith, ItemEffectTrigger.OnCritical, ItemEffectTrigger.WhilePossessed, ItemEffectTrigger.OnPickup]
        : [ItemEffectTrigger.WhileEquipped, ItemEffectTrigger.WhilePossessed, ItemEffectTrigger.OnPickup, ItemEffectTrigger.OnUse,
           ItemEffectTrigger.OnAttackWith, ItemEffectTrigger.OnCritical];

    /// <summary>When the effect happens, worded for the kind of item.</summary>
    public static string When(ItemEffectTrigger trigger, ItemType itemType) => trigger switch
    {
        ItemEffectTrigger.WhileEquipped => "While equipped",
        ItemEffectTrigger.WhilePossessed => "While carried",
        ItemEffectTrigger.OnPickup => "When picked up",
        ItemEffectTrigger.OnUse => "When used",
        ItemEffectTrigger.OnAttackWith => itemType switch
        {
            ItemType.Weapon => "When attacking with it",
            ItemType.Ammunition => "When fired",
            _ => "When the wearer attacks"
        },
        ItemEffectTrigger.OnCritical => itemType switch
        {
            ItemType.Weapon => "On a critical hit with it",
            ItemType.Ammunition => "On a critical hit",
            _ => "When the wearer lands a critical hit"
        },
        ItemEffectTrigger.OnHitWhileWearing => "When the wearer is hit (not in play yet)",
        _ => trigger.ToString()
    };

    /// <summary>Whether the trigger is an attack's (extra damage, an effect on the target).</summary>
    public static bool IsAttack(ItemEffectTrigger trigger) =>
        trigger is ItemEffectTrigger.OnAttackWith or ItemEffectTrigger.OnCritical;

    /// <summary>When extra damage is dealt, in a few words.</summary>
    public static string Dealt(BonusDamageCondition condition) => condition switch
    {
        BonusDamageCondition.Penetrates => "if the weapon gets through",
        BonusDamageCondition.ArmorPenetrated => "only through armor",
        BonusDamageCondition.NoArmor => "only against no armor",
        _ => "always"
    };

    /// <summary>One modifier, e.g. "STR +1", "Swords +2", "VIT -1 every 10 rounds".</summary>
    public static string Modifier(BuffModifier modifier)
    {
        string value = modifier.Value >= 0 ? $"+{modifier.Value}" : modifier.Value.ToString();
        return modifier.Type switch
        {
            BuffModifierType.Attribute or BuffModifierType.AbilityScoreSkill => $"{modifier.Target} {value}",
            BuffModifierType.AbilityScoreGlobal => $"all skills {value}",
            BuffModifierType.SuccessValueGlobal => $"all SVs {value}",
            BuffModifierType.SuccessValueAction => $"SV ({modifier.Target}) {value}",
            BuffModifierType.HealingOverTime => $"{modifier.Target} {value} every {modifier.HealIntervalRounds} rounds",
            _ => $"{modifier.Type} {value}"
        };
    }

    /// <summary>What the effect does, e.g. "Wearer: STR +1 · cursed" or
    /// "+2 Energy damage (always); target: Venom (STR -1) for 3 rounds".</summary>
    public static string WhatItDoes(ItemEffectTrigger trigger, string name, EffectType effectType,
        int? durationRounds, string? behaviorState, bool isCursed, bool isToggleable, int toggleApCost)
    {
        if (trigger == ItemEffectTrigger.OnHitWhileWearing)
            return "Not in play yet";

        var parts = new List<string>();
        var state = effectType == EffectType.ItemEffect ? ItemEffectState.Deserialize(behaviorState) : null;
        string modifiers = state == null ? $"{effectType} effect" : string.Join(", ", state.Modifiers.Select(Modifier));
        string lasts = durationRounds is { } rounds ? $" for {rounds} rounds" : "";

        if (IsAttack(trigger))
        {
            if (state is { BonusDamage: > 0 })
                parts.Add($"+{state.BonusDamage} {state.BonusDamageType ?? DamageType.Energy} damage ({Dealt(state.BonusDamageCondition ?? BonusDamageCondition.Always)})");
            if (state == null || state.Modifiers.Count > 0 || durationRounds.HasValue)
            {
                string who = state is { AppliesToAttacker: true } ? "attacker" : "target";
                parts.Add($"{who}: {name}{(modifiers.Length > 0 && state != null ? $" ({modifiers})" : "")}{(durationRounds.HasValue ? lasts : " until removed")}");
            }
        }
        else if (modifiers.Length > 0)
        {
            string who = trigger switch
            {
                ItemEffectTrigger.OnUse => "User",
                ItemEffectTrigger.WhileEquipped => "Wearer",
                _ => "Carrier"
            };
            parts.Add($"{who}: {modifiers}{lasts}");
        }
        // Stage 14: the light it gives (any kind of effect)
        if (!IsAttack(trigger) && Effects.EffectLights.Of(behaviorState) is { } light)
            parts.Add(Effects.EffectLights.Describe(light));
        // Stage 15: what it does to sight
        if (!IsAttack(trigger) && Effects.EffectVision.Of(behaviorState) is { } vision)
            parts.Add(Effects.EffectVision.Describe(vision));

        var text = parts.Count == 0 ? "Does nothing yet" : string.Join("; ", parts);
        if (isCursed)
            text += " · cursed";
        if (isToggleable && trigger == ItemEffectTrigger.WhileEquipped)
            text += toggleApCost > 0 ? $" · switchable ({toggleApCost} AP)" : " · switchable";
        return text;
    }
}
