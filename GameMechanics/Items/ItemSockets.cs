using System;
using System.Collections.Generic;
using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics.Items;

/// <summary>
/// Sockets (design/POWERS.md "Sockets", "Built (stage 4)"): the Skillwire generalized. An item template can have sockets
/// (<see cref="ItemTemplate.Sockets"/>: groups, each taking certain kinds), and a socketable item says its kind
/// (<see cref="ItemTemplate.SocketKind"/>; a skill chip is a chip). A socketed item is stored inside its host
/// (<see cref="CharacterItem.ContainerItemId"/>), and while the host is equipped (or itself socketed in an equipped host)
/// it is <b>in use</b>: its bonuses, granted skills, while-equipped effects, switchable effects and powers, and with a
/// weapon its on-hit effects and bonus damage, work as if it were equipped (<see cref="InUse"/>). Socketing and taking out
/// is <see cref="ItemManagementService.MoveToContainerAsync"/> (with <see cref="EquipmentService"/>'s costs in combat).
/// </summary>
public static class ItemSockets
{
    /// <summary>How deep sockets nest (a gem in a socketed mount in a sword): a chain longer than this is a loop.</summary>
    private const int MaxDepth = 8;

    /// <summary>Whether items can be socketed in <paramref name="template"/>.</summary>
    public static bool HasSockets(ItemTemplate? template) =>
        template?.Sockets is { Count: > 0 } sockets && sockets.Any(s => s.Count > 0 && s.Kinds.Count > 0);

    /// <summary>How many sockets <paramref name="template"/> has, all groups together.</summary>
    public static int Count(ItemTemplate? template) =>
        template?.Sockets?.Where(s => s.Kinds.Count > 0).Sum(s => Math.Max(0, s.Count)) ?? 0;

    /// <summary>The socket kind of a socketable item (a skill chip is a chip), or null: it doesn't go in a socket.</summary>
    public static string? KindOf(ItemTemplate? template) =>
        template == null ? null
        : !string.IsNullOrWhiteSpace(template.SocketKind) ? template.SocketKind.Trim().ToLowerInvariant()
        : template.ItemType == ItemType.SkillChip ? SocketKinds.Chip
        : null;

    /// <summary>The kinds <paramref name="template"/>'s sockets take, in the order the groups name them.</summary>
    public static IReadOnlyList<string> KindsTaken(ItemTemplate? template) =>
        template?.Sockets?.Where(s => s.Count > 0).SelectMany(s => s.Kinds).Distinct().ToList() ?? [];

    /// <summary>
    /// Whether items of <paramref name="kinds"/> (what's socketed, plus one more) all fit <paramref name="host"/>'s
    /// sockets: each into a group that takes its kind, no group past its count. Items that fit fewer groups go first, and
    /// each takes the group with the fewest kinds that has room (a host's groups are a handful, so this is exact for any
    /// sensible set: a chip-and-gem group is used for a chip only once the chip-only group is full).
    /// </summary>
    public static bool AllFit(ItemTemplate host, IEnumerable<string> kinds)
    {
        var groups = (host.Sockets ?? []).Where(s => s.Count > 0 && s.Kinds.Count > 0)
            .Select(s => (Kinds: s.Kinds.Select(k => k.ToLowerInvariant()).ToHashSet(), Free: s.Count))
            .OrderBy(g => g.Kinds.Count)
            .ToList();
        var free = groups.Select(g => g.Free).ToArray();
        foreach (var kind in kinds.OrderBy(k => groups.Count(g => g.Kinds.Contains(k))))
        {
            int index = groups.FindIndex(g => g.Kinds.Contains(kind));
            while (index >= 0 && free[index] == 0)
                index = groups.FindIndex(index + 1, g => g.Kinds.Contains(kind));
            if (index < 0)
                return false;
            free[index]--;
        }
        return true;
    }

    /// <summary>
    /// Why <paramref name="item"/> can't be socketed in <paramref name="host"/> holding <paramref name="socketed"/> (the
    /// items in it now, with their templates), or null: it fits.
    /// </summary>
    public static string? Refusal(CharacterItem host, ItemTemplate hostTemplate, CharacterItem item, ItemTemplate itemTemplate,
        IEnumerable<CharacterItem> socketed)
    {
        var hostName = host.CustomName ?? hostTemplate.Name;
        var itemName = item.CustomName ?? itemTemplate.Name;
        if (!HasSockets(hostTemplate))
            return $"{hostName} has no sockets.";
        var kind = KindOf(itemTemplate);
        if (KindsTaken(hostTemplate) is [SocketKinds.Chip] && kind != SocketKinds.Chip)
            return $"Only skill chips can be loaded into {hostName}.";
        if (kind == null)
            return $"{itemName} doesn't go in a socket.";
        if (!KindsTaken(hostTemplate).Contains(kind, StringComparer.OrdinalIgnoreCase))
            return $"{hostName}'s sockets don't take a {kind} ({string.Join(", ", KindsTaken(hostTemplate))}).";
        if (item.StackSize > 1)
            return $"Only one {itemName} goes in a socket: split the stack first.";
        var inThere = socketed.Where(s => s.Id != item.Id).ToList();
        var kinds = inThere.Select(s => KindOf(s.Template) ?? "").Append(kind);
        if (!AllFit(hostTemplate, kinds))
            return Count(hostTemplate) == 1 || inThere.Count >= Count(hostTemplate)
                ? $"{hostName}'s sockets are full ({inThere.Count} of {Count(hostTemplate)})."
                : $"{hostName} has no free socket that takes a {kind}.";
        return null;
    }

    /// <summary>
    /// The host <paramref name="item"/> is socketed in, among <paramref name="items"/> (with their templates), or null: it
    /// isn't in a socket (loose, equipped, or in a bag).
    /// </summary>
    public static CharacterItem? HostOf(CharacterItem item, IEnumerable<CharacterItem> items) =>
        item.ContainerItemId is { } hostId
        && items.FirstOrDefault(i => i.Id == hostId) is { } host && HasSockets(host.Template)
            ? host : null;

    /// <summary>
    /// The items in use among <paramref name="items"/> (all the character's, with their templates): the equipped ones,
    /// and what's socketed in a host that is in use (to any depth). What works as equipped (bonuses, item effects, powers,
    /// on-hit effects) reads this.
    /// </summary>
    public static List<CharacterItem> InUse(IEnumerable<CharacterItem> items)
    {
        var all = items.ToList();
        var inUse = all.Where(i => i.IsEquipped).ToList();
        var ids = inUse.Select(i => i.Id).ToHashSet();
        var frontier = inUse.Where(i => HasSockets(i.Template)).ToList();
        for (int depth = 0; depth < MaxDepth && frontier.Count > 0; depth++)
        {
            var next = new List<CharacterItem>();
            foreach (var host in frontier)
                foreach (var socketed in all.Where(i => i.ContainerItemId == host.Id && !i.IsEquipped && ids.Add(i.Id)))
                {
                    inUse.Add(socketed);
                    if (HasSockets(socketed.Template))
                        next.Add(socketed);
                }
            frontier = next;
        }
        return inUse;
    }

    /// <summary>
    /// Whether <paramref name="item"/> is in use (<see cref="InUse"/>) among <paramref name="items"/>: equipped, or socketed
    /// in a host that is.
    /// </summary>
    public static bool IsInUse(CharacterItem item, IEnumerable<CharacterItem> items)
    {
        var all = items as IReadOnlyCollection<CharacterItem> ?? items.ToList();
        var current = item;
        for (int depth = 0; depth <= MaxDepth; depth++)
        {
            if (current.IsEquipped)
                return true;
            if (HostOf(current, all) is not { } host)
                return false;
            current = host;
        }
        return false;
    }

    /// <summary>
    /// The equipped item a socketed <paramref name="item"/> works through (its host, or its host's host), or the item
    /// itself when it isn't socketed. An on-hit effect of a gem in a sword goes with attacks made with the sword.
    /// </summary>
    public static CharacterItem Wielded(CharacterItem item, IEnumerable<CharacterItem> items)
    {
        var all = items as IReadOnlyCollection<CharacterItem> ?? items.ToList();
        var current = item;
        for (int depth = 0; depth < MaxDepth && HostOf(current, all) is { } host; depth++)
            current = host;
        return current;
    }

    /// <summary>
    /// Whether a socketed item is inert (design/POWERS.md decision 22): its charges are spent. It still fits its socket and
    /// can be recharged; its powers that cost charges are refused until it is.
    /// </summary>
    public static bool IsInert(CharacterItem item, ItemTemplate? template, CharacterEdit? character) =>
        template?.Pools.Find(ItemPoolKinds.Charges) is { Max: > 0 } charges
        && ItemPools.Of(item, template, character).FirstOrDefault(p => p.Kind == ItemPoolKinds.Charges) is { } state
        && state.Current <= 0;

    /// <summary>
    /// Whether an item of <paramref name="kind"/> set in <paramref name="host"/> is there for good (Rocky 2026-12-15: a
    /// carved rune, a fixed setting, a hard-wired chip): the host's sockets that take that kind are permanent (a host
    /// takes a kind in permanent or removable sockets, never both: <see cref="SettingsRefusal"/>).
    /// </summary>
    public static bool IsPermanent(ItemTemplate? host, string? kind) =>
        kind != null && host?.Sockets is { } sockets
        && sockets.Any(s => s.Permanent && s.Count > 0 && s.Kinds.Contains(kind, StringComparer.OrdinalIgnoreCase));

    /// <summary>Why <paramref name="item"/> can't be taken out of its socket among <paramref name="items"/>, or null.</summary>
    public static string? RemovalRefusal(CharacterItem item, IEnumerable<CharacterItem> items)
    {
        if (HostOf(item, items) is not { } host)
            return null;
        return IsPermanent(host.Template, KindOf(item.Template))
            ? $"{item.CustomName ?? item.Template?.Name ?? "That"} is set in {host.CustomName ?? host.Template!.Name} for good: it can't be taken out."
            : null;
    }

    /// <summary>
    /// Why <paramref name="sockets"/> can't be a template's sockets, or null: each group needs at least one socket and a
    /// kind, no more than 20 in all, and a kind goes in either permanent or removable sockets, not both.
    /// </summary>
    public static string? SettingsRefusal(IEnumerable<ItemSocketDefinition>? sockets)
    {
        var list = sockets?.ToList() ?? [];
        var permanent = list.Where(s => s.Permanent).SelectMany(s => s.Kinds).Select(k => k.Trim().ToLowerInvariant()).ToHashSet();
        if (list.Where(s => !s.Permanent).SelectMany(s => s.Kinds).FirstOrDefault(k => permanent.Contains(k.Trim().ToLowerInvariant())) is { } both)
            return $"A {both} goes in permanent sockets or removable ones, not both.";
        if (list.Any(s => s.Count < 1))
            return "Each group of sockets needs at least one socket.";
        if (list.Any(s => s.Kinds.Count == 0 || s.Kinds.Any(string.IsNullOrWhiteSpace)))
            return "Each group of sockets needs the kinds it takes.";
        if (list.Sum(s => s.Count) > 20)
            return "An item can have at most 20 sockets.";
        return null;
    }
}
