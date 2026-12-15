using System;
using System.Collections.Generic;
using System.Linq;
using GameMechanics.Actions;
using Threa.Dal.Dto;

namespace GameMechanics.Items;

/// <summary>
/// Where an item is stowed: the containers it's inside ("Backpack › Pouch") and the extra AP it
/// costs to get it out for an action (each container's retrieval AP, added up).
/// </summary>
public sealed record Stowage(string Path, int RetrievalAP);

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
/// capacity. Containers nest to any depth (only a loop is refused, by
/// <see cref="ItemManagementService.MoveToContainerAsync"/>); the inventory pages show the loads and warnings.
/// </summary>
public static class ContainerRules
{
    /// <summary>Whether the item holds things (bags, magazines, quivers, a Skillwire's chips).</summary>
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
        return WeightWithContents(item, allItems, templateOf, []);
    }

    private static decimal WeightWithContents(
        CharacterItem item,
        IReadOnlyCollection<CharacterItem> allItems,
        Func<int, ItemTemplate?> templateOf,
        HashSet<Guid> visited)
    {
        var template = templateOf(item.ItemTemplateId);
        var own = (template?.Weight ?? 0) * item.StackSize;
        // visited guards against a loop in bad data (moves refuse loops), at any depth
        if (template == null || !IsContainer(template) || !visited.Add(item.Id))
            return own;

        var contents = allItems
            .Where(i => i.ContainerItemId == item.Id)
            .Sum(i => WeightWithContents(i, allItems, templateOf, visited));
        return own + contents * template.ContainerWeightReduction;
    }

    /// <summary>
    /// Everything inside the item, at any depth, deepest first (so removing them in this order
    /// never leaves something inside a removed bag).
    /// </summary>
    public static IReadOnlyList<CharacterItem> AllContents(CharacterItem item, IReadOnlyCollection<CharacterItem> allItems)
    {
        var byParent = allItems
            .Where(i => i.ContainerItemId.HasValue)
            .ToLookup(i => i.ContainerItemId!.Value);
        var result = new List<CharacterItem>();
        var visited = new HashSet<Guid> { item.Id };
        void Collect(Guid parent)
        {
            foreach (var child in byParent[parent])
            {
                if (!visited.Add(child.Id)) continue;
                Collect(child.Id);
                result.Add(child);
            }
        }
        Collect(item.Id);
        return result;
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
    /// The extra AP it costs to get the item out for an action: the retrieval AP of every
    /// container it's inside (a magazine in a pouch in a backpack pays for both). 0 for an item
    /// not in a container, or only in ones within reach (a magazine belt).
    /// </summary>
    public static int RetrievalAP(CharacterItem item, IReadOnlyCollection<CharacterItem> items, Func<int, ItemTemplate?> templateOf) =>
        ContainersAbove(item, items).Sum(c => Math.Max(0, templateOf(c.ItemTemplateId)?.ContainerRetrievalAP ?? 0));

    /// <summary>
    /// Where the item is stowed (its containers' path and retrieval AP), or null when it isn't in
    /// a container.
    /// </summary>
    public static Stowage? StowageOf(
        CharacterItem item,
        IReadOnlyCollection<CharacterItem> items,
        Func<int, ItemTemplate?> templateOf,
        Func<CharacterItem, string> nameOf)
    {
        var above = ContainersAbove(item, items);
        if (above.Count == 0)
            return null;
        return new Stowage(string.Join(" › ", above.Select(nameOf)), RetrievalAP(item, items, templateOf));
    }

    /// <summary>An action's cost with the AP to get its item out of where it's stowed.</summary>
    public static Combat.ActionCost WithRetrieval(Combat.ActionCost cost, int retrievalAP) =>
        retrievalAP > 0 ? cost with { AP = cost.AP + retrievalAP } : cost;

    /// <summary>
    /// How much weight (pounds) the character can carry: 50 × 1.15^(Physicality − 10)
    /// (<see cref="Encumbrance.CalculateMaxWeight"/>), from the character's current STR.
    /// </summary>
    public static decimal CarryingCapacity(CharacterEdit character) =>
        (decimal)Encumbrance.CalculateMaxWeight(character.GetEffectiveAttribute("STR"));

    /// <summary>
    /// Whether things can be put in the item by hand: a bag, backpack, chest... (not a magazine or
    /// quiver, which take rounds by reloading, and not an item with sockets, a Skillwire: things are socketed in it).
    /// </summary>
    public static bool HoldsItems(ItemTemplate template) =>
        IsContainer(template) && template.ItemType != ItemType.AmmoContainer && !ItemSockets.HasSockets(template);

    /// <summary>
    /// Whether <paramref name="container"/> is the item <paramref name="itemId"/> or anywhere inside
    /// it (following the chain of containers up), so putting the item in would make a loop.
    /// </summary>
    public static bool IsInside(CharacterItem container, Guid itemId, IReadOnlyCollection<CharacterItem> items)
    {
        var current = container;
        for (int depth = 0; depth < 100; depth++)
        {
            if (current.Id == itemId)
                return true;
            if (current.ContainerItemId is not { } parent || items.FirstOrDefault(i => i.Id == parent) is not { } next)
                return false;
            current = next;
        }
        return true; // a chain this long is already a loop
    }

    /// <summary>
    /// The containers the item can be put in: every container of the character's that holds items
    /// (at any depth), except the item itself, anything inside it, and the one it's already in.
    /// </summary>
    public static IReadOnlyList<CharacterItem> Destinations(
        CharacterItem item,
        IReadOnlyCollection<CharacterItem> items,
        Func<int, ItemTemplate?> templateOf)
    {
        var insideItem = AllContents(item, items).Select(i => i.Id).ToHashSet();
        return items
            .Where(c => c.Id != item.Id && c.Id != item.ContainerItemId && !insideItem.Contains(c.Id)
                && templateOf(c.ItemTemplateId) is { } template && HoldsItems(template))
            .ToList();
    }

    /// <summary>
    /// The chain of containers the item is in, outermost first (empty for an item not in one).
    /// </summary>
    public static IReadOnlyList<CharacterItem> ContainersAbove(CharacterItem item, IReadOnlyCollection<CharacterItem> items)
    {
        var chain = new List<CharacterItem>();
        var current = item;
        while (current.ContainerItemId is { } parent && items.FirstOrDefault(i => i.Id == parent) is { } next && chain.Count < 100)
        {
            if (chain.Contains(next)) break;
            chain.Insert(0, next);
            current = next;
        }
        return chain;
    }

    /// <summary>
    /// How full a container is. Its weight is what it holds, each item with whatever is inside it
    /// (a bag's contents after that bag's own reduction), times this container's weight reduction:
    /// a Bag of Holding lightens everything in it, bags inside it included. Its volume is the
    /// items' own volume (a bag inside takes its own size, whatever it holds).
    /// </summary>
    public static ContainerLoad Load(
        CharacterItem container,
        IReadOnlyCollection<CharacterItem> items,
        Func<int, ItemTemplate?> templateOf)
    {
        var template = templateOf(container.ItemTemplateId);
        if (template == null || !IsContainer(template))
            return new ContainerLoad(0, null, 0, null);

        decimal weight = 0;
        decimal volume = 0;
        foreach (var item in items.Where(i => i.ContainerItemId == container.Id))
        {
            weight += WeightWithContents(item, items, templateOf);
            volume += (templateOf(item.ItemTemplateId)?.Volume ?? 0) * item.StackSize;
        }

        return new ContainerLoad(
            weight * template.ContainerWeightReduction,
            template.ContainerMaxWeight,
            volume,
            template.ContainerMaxVolume);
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
    /// Warnings (not refusals) when putting the item in the target would take it, or any container
    /// it sits in, over its weight or volume limit, or null. The item's weight (with whatever is
    /// inside it) reaches each container above after the reductions of the ones in between, so
    /// limits are cumulative; its volume counts only in the target.
    /// </summary>
    public static string? CapacityWarning(
        CharacterItem item,
        CharacterItem target,
        IReadOnlyCollection<CharacterItem> items,
        Func<int, ItemTemplate?> templateOf,
        Func<CharacterItem, string> nameOf)
    {
        var addedWeight = WeightWithContents(item, items, templateOf);
        var addedVolume = (templateOf(item.ItemTemplateId)?.Volume ?? 0) * item.StackSize;

        var warnings = new List<string>();
        var chain = ContainersAbove(target, items).Reverse().Prepend(target);
        foreach (var container in chain)
        {
            var template = templateOf(container.ItemTemplateId);
            if (template == null || !IsContainer(template))
                break;
            // An item already inside this container (moving it deeper) adds no weight to it
            if (container.Id != target.Id && IsInside(item, container.Id, items))
                break;

            var load = Load(container, items, templateOf);
            addedWeight *= template.ContainerWeightReduction;
            var newWeight = load.CurrentWeight + addedWeight;
            var newVolume = load.CurrentVolume + (container.Id == target.Id ? addedVolume : 0);

            var over = new List<string>();
            if (load.MaxWeight is { } maxWeight && newWeight > maxWeight)
                over.Add($"weight ({newWeight:0.#}/{maxWeight:0.#} lbs)");
            if (load.MaxVolume is { } maxVolume && newVolume > maxVolume)
                over.Add($"volume ({newVolume:0.#}/{maxVolume:0.#})");
            if (over.Count > 0)
                warnings.Add($"This will exceed {nameOf(container)}'s {string.Join(" and ", over)}.");
        }

        return warnings.Count > 0 ? string.Join(" ", warnings) : null;
    }
}
