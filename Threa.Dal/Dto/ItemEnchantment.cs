using System.Linq;
using System.Collections.Generic;
using System.Text.Json;

namespace Threa.Dal.Dto;

/// <summary>
/// An enchantment bound into an item instance (design/POWERS.md decision 24, "Built (stage 9)"): a power
/// (by its skill) bound by an enchanting ritual, with its charges or an outside source. Kept on the item's
/// own row (the item row is JSON, so no migration); the item's effective template is
/// <see cref="ItemEnchantmentTemplates.Apply"/>, and the rules are GameMechanics' <c>ItemEnchantments</c>.
/// </summary>
public class ItemEnchantment
{
    /// <summary>The power's skill (its id).</summary>
    public string SkillId { get; set; } = string.Empty;

    /// <summary>The power's name when it was bound, for the lines.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// The effect bound: a snapshot of the power's effect template at binding time, made into an inline
    /// item effect (its <see cref="ItemEffectDefinition.Id"/> is negative, so nothing takes it for a stored
    /// definition).
    /// </summary>
    public ItemEffectDefinition Effect { get; set; } = new();

    /// <summary>
    /// The charges pool a charged enchantment holds (kind <see cref="ItemPoolKinds.Charges"/>), or null: a
    /// source-fed one (<see cref="SourceId"/>).
    /// </summary>
    public ItemPoolDefinition? Pool { get; set; }

    /// <summary>The outside source the enchantment draws on, or null: a charged one.</summary>
    public string? SourceId { get; set; }

    /// <summary>Who bound it (the enchanting's leader).</summary>
    public int EnchanterId { get; set; }

    /// <summary>The enchanter's name when it was bound, for the lines.</summary>
    public string EnchanterName { get; set; } = string.Empty;

    /// <summary>The table's game time it was bound at.</summary>
    public long BoundAtSeconds { get; set; }

    /// <summary>The enchanting ritual's outcome SV (running AV - its TV).</summary>
    public int OutcomeSV { get; set; }
}

/// <summary>
/// How an enchantment's power is used from the item (design/POWERS.md "Built (stage 9)"). Null on the
/// enchanting's begin: the power's lasting decides - Sustained or Toggle a switchable effect, anything
/// else an On Use one.
/// </summary>
public enum EnchantUse
{
    /// <summary>The power's lasting decides.</summary>
    FromPower = 0,

    /// <summary>An On Use effect: using the item is an action and puts the effect on the user.</summary>
    Use = 1,

    /// <summary>A switchable effect: on until switched off.</summary>
    Switch = 2
}

/// <summary>
/// The enchantment's template mechanics, in the one place the DAL's load and GameMechanics' rules both
/// reach (design/POWERS.md "Built (stage 9)"): an enchanted item plays as if its template had the
/// enchantment's effect and pool. <see cref="Apply"/> returns a clone of the template - never the shared
/// one (the DAL shares one template object between items) - with the enchantment's effect appended and its
/// pool appended; the effect carries a negative Id (-1, so nothing takes it for a stored definition), and
/// its name a " (enchanted)" suffix when it clashes with one of the template's effects.
/// </summary>
public static class ItemEnchantmentTemplates
{
    /// <summary>The suffix an enchantment effect's name takes when it clashes with one of the template's.</summary>
    public const string EnchantedSuffix = " (enchanted)";

    /// <summary>The Id the enchantment's effect carries (negative: nothing takes it for a stored definition).</summary>
    public const int EffectId = -1;

    /// <summary>
    /// <paramref name="item"/>'s effective template: <paramref name="template"/> untouched when the item
    /// isn't enchanted, else a clone with the enchantment's effect and pool appended. Never mutates the
    /// template (the DAL shares one between items); a pool whose kind the template already has is left out
    /// (an enchanting refuses a charged one on an item whose template already holds charges of its own).
    /// Safe to call twice (a path that holds an already-effective template - an item the DAL loaded - and
    /// applies it again): a template that already holds the enchantment's effect comes back unchanged, so
    /// the effect is appended once, never a second time.
    /// </summary>
    public static ItemTemplate? Apply(CharacterItem? item, ItemTemplate? template)
    {
        if (item?.Enchantment is not { } enchantment || template == null)
            return template;
        if (template.Effects.Any(e => e.Id == EffectId))
            return template;
        var clone = Clone(template);
        var effect = Clone(enchantment.Effect);
        effect.Id = ItemEnchantmentTemplates.EffectId;
        if (clone.Effects.Any(e => e.Name == effect.Name))
            effect.Name += ItemEnchantmentTemplates.EnchantedSuffix;
        clone.Effects.Add(effect);
        if (enchantment.Pool is { } pool && clone.Pools.Find(pool.Kind) == null)
            clone.Pools.Add(Clone(pool));
        return clone;
    }

    private static T Clone<T>(T value) =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
}
