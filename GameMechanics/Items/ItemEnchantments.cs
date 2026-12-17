using System;
using System.Collections.Generic;
using System.Linq;
using GameMechanics.Powers;
using Threa.Dal.Dto;

namespace GameMechanics.Items;

/// <summary>
/// Enchanting (design/POWERS.md decision 24, "Built (stage 9)"): a ritual (an extended action) that binds a
/// power - with its charges or an outside source - into an item or a gem, and moving an enchanted gem to
/// another item as its own extended action, risking the enchantment. Both are built on stage 8's extended
/// actions (<see cref="Powers.ExtendedActionService"/>), with no second step/AV/risk/concentration mechanic.
/// The rules live here; the enchantment on the item is <see cref="ItemEnchantment"/>, and the item's
/// effective template is <see cref="Apply"/>.
/// </summary>
public static class ItemEnchantments
{
    /// <summary>
    /// Why a power can't be bound into an item yet (the stage's default): only a power that puts an effect
    /// on someone - a Self or Other delivery with an effect template, not an attack - can.
    /// </summary>
    public const string PowerRefusalMessage = "Only a power that puts an effect on someone can be bound into an item yet.";

    /// <summary>
    /// An enchanted item plays as if its template had the enchantment's effect and pool: a clone of the
    /// template with the enchantment's effect appended and its pool appended - never the shared template
    /// mutated (<see cref="ItemEnchantmentTemplates.Apply"/>, which the DAL's load calls too, so the item's
    /// template as loaded is the effective one everywhere).
    /// </summary>
    public static ItemTemplate Apply(CharacterItem item, ItemTemplate template) =>
        ItemEnchantmentTemplates.Apply(item, template)!;

    /// <summary>The item's name for the lines.</summary>
    public static string NameOf(CharacterItem item, ItemTemplate? template) =>
        item.CustomName ?? template?.Name ?? "That item";

    /// <summary>
    /// Why <paramref name="power"/> can't be bound into an item, or null: its outcome puts an effect
    /// template on someone, and its delivery is Self or Other (not an attack). Others (an attack, an area,
    /// a chain, a place, damage-only or healing-only powers) are refused for now (the stage's default).
    /// </summary>
    public static string? PowerRefusal(PowerSettings power)
    {
        if (power.Outcome.EffectTemplateId == null)
            return PowerRefusalMessage;
        if (power.Delivery.Kind is not (PowerDeliveryKind.Self or PowerDeliveryKind.Other))
            return PowerRefusalMessage;
        if (PowerCasting.IsAttack(power))
            return PowerRefusalMessage;
        return null;
    }

    /// <summary>
    /// Why an enchanted <paramref name="item"/> can't have its socket changed outside the gem move's
    /// extended action, or null: every socket change of an enchanted item - setting it into a socket,
    /// taking it out, or moving it from one host to another - is the process (design/POWERS.md decision 24).
    /// </summary>
    public static string? SocketChangeRefusal(CharacterItem item, ItemTemplate? template)
    {
        if (item.Enchantment == null)
            return null;
        return $"{NameOf(item, template)} is enchanted: moving it is an extended action (Move gem).";
    }

    /// <summary>
    /// The effect bound into the item (design/POWERS.md "Built (stage 9)"): a snapshot of the power's
    /// effect template at binding time, made into an inline item effect - its type, behavior state,
    /// description, icon and duration in rounds, the template's next effect if it maps (as the item
    /// editor's "from template" maps it) - with a negative Id (-1, so nothing takes it for a stored
    /// definition) and no roll: the item just works (the decision table's "Check: None"). Its power is a
    /// fresh <see cref="PowerSettings"/> with only one use's cost (<paramref name="pool"/>: 1 charge, or 1
    /// from the source) and the power's tags - no check, no X, pump or generic (it passes
    /// <see cref="ItemPowers.SettingsRefusal"/>). A Sustained or Toggle power - or <see
    /// cref="EnchantUse.Switch"/> - becomes a switchable effect (on until switched off, no drain, no
    /// concentration); anything else - or <see cref="EnchantUse.Use"/> - an On Use one (using the item is
    /// an action and puts the effect on the user).
    /// </summary>
    public static ItemEffectDefinition BindEffect(EffectTemplateDto template, PowerLastingKind lasting,
        EnchantUse use, string pool, IReadOnlyList<string> tags)
    {
        bool switchable = use switch
        {
            EnchantUse.Switch => true,
            EnchantUse.Use => false,
            _ => lasting is PowerLastingKind.Sustained or PowerLastingKind.Toggle
        };
        // Only a timed effect runs its course (the item editor's "from template" mapping)
        var durationRounds = template.DurationType == DurationType.Rounds ? template.DefaultDurationValue : null;
        return new ItemEffectDefinition
        {
            Id = ItemEnchantmentTemplates.EffectId,
            EffectType = template.EffectType,
            Name = template.Name,
            Description = template.Description,
            IconName = template.IconName,
            Trigger = switchable ? ItemEffectTrigger.WhileEquipped : ItemEffectTrigger.OnUse,
            DurationRounds = durationRounds,
            BehaviorState = template.StateJson,
            IsToggleable = switchable,
            ToggleApCost = switchable ? 1 : 0,
            NextEffect = durationRounds.HasValue ? template.NextEffect : null,
            IsActive = true,
            Power = new PowerSettings
            {
                PoolCosts = [new PowerPoolCost { Pool = pool, Amount = 1 }],
                Check = new PowerCheck { Kind = PowerCheckKind.None },
                Tags = [.. tags]
            }
        };
    }

    /// <summary>
    /// What one use of the enchantment costs, by pool kind (the stage's default): 1 charge for a charged
    /// enchantment, or 1 from the source for a source-fed one.
    /// </summary>
    public static string UseCost(ItemEnchantment enchantment) =>
        enchantment.SourceId is { } source ? PowerPools.Source(source) : PowerPools.Item(ItemPoolKinds.Charges);

    /// <summary>
    /// The charges pool a charged enchantment holds (the stage's default): the power held, at least 1,
    /// recharging as the enchanting asked.
    /// </summary>
    public static ItemPoolDefinition ChargesPool(ExtendedActionEnchanting request, int powerHeld) => new()
    {
        Kind = ItemPoolKinds.Charges,
        Max = Math.Max(1, powerHeld),
        Recharge = request.Recharge,
        RechargeAmount = request.RechargeAmount,
        RechargeSeconds = request.RechargeSeconds,
        RechargeSource = request.RechargeSource
    };

    /// <summary>
    /// The name the item's effective template gives the enchantment's effect (clashing with one of the
    /// template's own effects, it takes the " (enchanted)" suffix, as <see
    /// cref="ItemEnchantmentTemplates.Apply"/> gives it), for the screens and the GM's removal. Give it
    /// the item's RAW template (loaded by id, not the effective one the load sets): the enchantment
    /// effect's own entry is never taken for a clash, so the effective template answers the same.
    /// </summary>
    public static string EffectName(ItemEnchantment enchantment, ItemTemplate? template)
    {
        var name = enchantment.Effect.Name;
        return template?.Effects.Any(e => e.Id != ItemEnchantmentTemplates.EffectId && e.Name == name) == true
            ? name + ItemEnchantmentTemplates.EnchantedSuffix
            : name;
    }
}
