using System;
using System.Collections.Generic;
using System.Linq;
using GameMechanics.Actions;
using Threa.Dal.Dto;

namespace GameMechanics.Items;

/// <summary>How full a container is: its contents' weight (after any magical weight reduction) and volume against its limits.</summary>
public sealed record ContainerLoad(decimal CurrentWeight, decimal? MaxWeight, decimal CurrentVolume, decimal? MaxVolume)
{
    /// <summary>Weight used as a percentage of the limit (0 without a limit).</summary>
    public decimal WeightPercent => MaxWeight is > 0 ? CurrentWeight / MaxWeight.Value * 100 : 0;

    /// <summary>Volume used as a percentage of the limit (0 without a limit).</summary>
    public decimal VolumePercent => MaxVolume is > 0 ? CurrentVolume / MaxVolume.Value * 100 : 0;

    /// <summary>The fuller of the two.</summary>
    public decimal FillPercent => Math.Max(WeightPercent, VolumePercent);

    /// <summary>Over the weight or the volume limit.</summary>
    public bool IsOverCapacity =>
        (MaxWeight.HasValue && CurrentWeight > MaxWeight.Value) ||
        (MaxVolume.HasValue && CurrentVolume > MaxVolume.Value);
}

/// <summary>
/// Containers and carrying (GAME_RULES_SPECIFICATION.md "Inventory and Carrying Capacity"): what a
/// container holds, what may go in one, and how much weight a character carries against their
/// capacity. <see cref="ItemManagementService.MoveToContainerAsync"/> enforces the refusals; the
/// inventory pages show the loads and warnings.
/// </summary>
public static class ContainerRules
{
    /// <summary>Whether items can be put in this item.</summary>
    public static bool IsContainer(ItemTemplate template) =>
        template.IsContainer || template.ItemType is ItemType.Container or ItemType.AmmoContainer;

    /// <summary>
    /// The weight an item adds where it sits, including what's inside it (each container's
    /// weight reduction applied to its contents).
    /// </summary>
    public static decimal WeightWithContents(
        CharacterItem item,
        IReadOnlyCollection<CharacterItem> allItems,
        Func<int, ItemTemplate?> templateOf)
    {
        return WeightWithContents(item, allItems, templateOf, depth: 0);
    }

    private static decimal WeightWithContents(
        CharacterItem item,
        IReadOnlyCollection<CharacterItem> allItems,
        Func<int, ItemTemplate?> templateOf,
        int depth)
    {
        var template = templateOf(item.ItemTemplateId);
        var own = (template?.Weight ?? 0) * item.StackSize;
        if (template == null || !IsContainer(template) || depth > 20)
            return own;

        var contents = allItems
            .Where(i => i.ContainerItemId == item.Id)
            .Sum(i => WeightWithContents(i, allItems, templateOf, depth + 1));
        return own + contents * template.ContainerWeightReduction;
    }

    /// <summary>
    /// The weight a character carries: every item not inside a container, with what it holds.
    /// </summary>
    public static decimal CarriedWeight(IReadOnlyCollection<CharacterItem> items, Func<int, ItemTemplate?> templateOf)
    {
        // Only a parent that is weighed as a container adds its contents; an item inside anything
        // else (a missing template, a template no longer a container) counts on its own
        var containers = items
            .Where(i => templateOf(i.ItemTemplateId) is { } template && IsContainer(template))
            .Select(i => i.Id)
            .ToHashSet();
        return items
            .Where(i => i.ContainerItemId is not { } parent || !containers.Contains(parent))
            .Sum(i => WeightWithContents(i, items, templateOf));
    }

    /// <summary>
    /// How much weight (pounds) the character can carry: 50 × 1.15^(Physicality − 10)
    /// (<see cref="Encumbrance.CalculateMaxWeight"/>), from the character's current STR.
    /// </summary>
    public static decimal CarryingCapacity(CharacterEdit character) =>
        (decimal)Encumbrance.CalculateMaxWeight(character.GetEffectiveAttribute("STR"));

    /// <summary>
    /// How full a container is from its contents (the items directly inside it).
    /// </summary>
    public static ContainerLoad Load(
        ItemTemplate container,
        IEnumerable<CharacterItem> contents,
        Func<int, ItemTemplate?> templateOf)
    {
        decimal weight = 0;
        decimal volume = 0;
        foreach (var item in contents)
        {
            var template = templateOf(item.ItemTemplateId);
            if (template == null) continue;
            weight += template.Weight * item.StackSize;
            volume += template.Volume * item.StackSize;
        }

        return new ContainerLoad(
            weight * container.ContainerWeightReduction,
            container.ContainerMaxWeight,
            volume,
            container.ContainerMaxVolume);
    }

    /// <summary>
    /// Why the item can't go in the container because of nesting, or null. Containers nest one
    /// level: nothing goes into a container that is itself inside another one, and a container
    /// that holds anything can't go into another (an empty one can).
    /// </summary>
    public static string? NestingRefusal(CharacterItem container, ItemTemplate itemTemplate, bool itemHoldsAnything)
    {
        if (container.ContainerItemId.HasValue)
            return "Cannot place items in a container that is inside another container. " +
                   "Remove the container from its parent first.";

        if (IsContainer(itemTemplate) && itemHoldsAnything)
            return "Cannot place a container with items inside another container. " +
                   "Empty the container first.";

        return null;
    }

    /// <summary>
    /// A warning (not a refusal) when the container is meant for other item types, or null.
    /// </summary>
    public static string? TypeWarning(ItemTemplate container, ItemTemplate item)
    {
        if (string.IsNullOrWhiteSpace(container.ContainerAllowedTypes))
            return null;

        var allowed = container.ContainerAllowedTypes
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (allowed.Contains(item.ItemType.ToString()))
            return null;

        return $"This container is designed for {container.ContainerAllowedTypes}. " +
               $"Placing {item.ItemType} items may not be ideal.";
    }

    /// <summary>
    /// A warning (not a refusal) when putting the item in would take the container over its
    /// weight or volume limit, or null.
    /// </summary>
    public static string? CapacityWarning(ItemTemplate container, ContainerLoad load, CharacterItem item, ItemTemplate itemTemplate)
    {
        var newWeight = load.CurrentWeight + itemTemplate.Weight * item.StackSize * container.ContainerWeightReduction;
        var newVolume = load.CurrentVolume + itemTemplate.Volume * item.StackSize;

        var over = new List<string>();
        if (load.MaxWeight is { } maxWeight && newWeight > maxWeight)
            over.Add($"weight ({newWeight:0.#}/{maxWeight:0.#} lbs)");
        if (load.MaxVolume is { } maxVolume && newVolume > maxVolume)
            over.Add($"volume ({newVolume:0.#}/{maxVolume:0.#})");

        return over.Count > 0 ? $"This will exceed container {string.Join(" and ", over)}." : null;
    }
}
