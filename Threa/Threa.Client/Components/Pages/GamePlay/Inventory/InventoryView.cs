using GameMechanics.Combat;
using GameMechanics.Items;
using GameMechanics.Powers;
using Threa.Dal.Dto;

namespace Threa.Client.Components.Pages.GamePlay.Inventory;

/// <summary>What an inventory tile shows about the rounds in a magazine or weapon.</summary>
public record LoadedAmmoInfo(bool HasAmmo, string Display, string StatusClass, string Tooltip)
{
    public static readonly LoadedAmmoInfo None = new(false, "", "", "");
}

/// <summary>
/// A character's items as the Play inventory shows them: names, icons, containers, equipment slots
/// and which ammo fits what. Read-only over the items and templates loaded by <c>TabPlayInventory</c>;
/// the rules themselves are <see cref="ContainerRules"/> and <see cref="EquipmentRules"/>.
/// </summary>
public sealed class InventoryView
{
    private readonly IReadOnlyDictionary<int, ItemTemplate> _templates;
    // Every template, when a loaded round's isn't among the items' own (LoadAsync)
    private readonly ItemTemplateCatalog? _catalog;

    /// <summary>
    /// The view of <paramref name="inventory"/>. The templates of rounds loaded in a weapon or magazine
    /// that the character has no loose ones of are read too, for their names.
    /// </summary>
    public static async Task<InventoryView> LoadAsync(CharacterInventory inventory, Csla.IDataPortal<ItemTemplateCatalog> catalogPortal)
    {
        // Weapons and magazines store their rounds the same way
        bool unnamed = inventory.Items.Any(i => WeaponAmmoState.FromJson(i.CustomProperties).CurrentRounds
            .Any(r => r.TemplateId != 0 && !inventory.Templates.ContainsKey(r.TemplateId)));
        return new InventoryView(inventory.Items.ToList(), inventory.Templates,
            unnamed ? await catalogPortal.FetchAsync() : null);
    }

    public InventoryView(IReadOnlyList<CharacterItem> items, IReadOnlyDictionary<int, ItemTemplate> templates, ItemTemplateCatalog? catalog = null)
    {
        _catalog = catalog;
        Items = items;
        _templates = templates;
        // Magazines loaded in a weapon are part of it, not tiles of their own
        LoadedMagazineIds = items
            .Select(i => WeaponAmmoState.FromJson(i.CustomProperties).LoadedMagazineId)
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .ToHashSet();
    }

    public static InventoryView Empty { get; } = new([], new Dictionary<int, ItemTemplate>());

    public IReadOnlyList<CharacterItem> Items { get; }

    public IReadOnlySet<Guid> LoadedMagazineIds { get; }

    /// <summary>The tiles of the grid: items not in a container and not loaded in a weapon.</summary>
    public IEnumerable<CharacterItem> TopLevel =>
        Items.Where(i => i.ContainerItemId == null && !LoadedMagazineIds.Contains(i.Id));

    public CharacterItem? Find(Guid id) => Items.FirstOrDefault(i => i.Id == id);

    public ItemTemplate? Template(int templateId) => _templates.GetValueOrDefault(templateId);

    /// <summary>The name of a loaded round's kind; null when it isn't known.</summary>
    public string? RoundName(int templateId) => (Template(templateId) ?? _catalog?.Find(templateId))?.Name;

    public ItemTemplate? TemplateOf(CharacterItem item) => Template(item.ItemTemplateId);

    public string Name(CharacterItem? item) =>
        item == null ? "item" : item.CustomName ?? Template(item.ItemTemplateId)?.Name ?? "item";

    public static string DisplayName(CharacterItem item) =>
        item.CustomName ?? item.Template?.Name ?? "Unknown Item";

    public static string Icon(CharacterItem item) => item.Template?.ItemType switch
    {
        null => "?",
        ItemType.Weapon => "W",
        ItemType.Armor => "A",
        ItemType.Shield => "S",
        ItemType.Ammunition => "*",
        ItemType.AmmoContainer => "M",
        ItemType.Consumable => "+",
        ItemType.Container => "[]",
        ItemType.Jewelry => "o",
        ItemType.Clothing => "C",
        ItemType.Food => "F",
        ItemType.Drink => "D",
        ItemType.Tool => "T",
        ItemType.Key => "K",
        ItemType.Magic => "~",
        ItemType.Treasure => "$",
        ItemType.RawMaterial => "R",
        ItemType.Miscellaneous => "?",
        ItemType.Implant => "Im",
        ItemType.SkillChip => "SC",
        _ => "?"
    };

    /// <summary>What an enchanted item's enchantment says (design/POWERS.md "Built (stage 9)"): "Enchanted:
    /// &lt;name&gt; (&lt;charges&gt; / &lt;max&gt; charges)" or "Enchanted: &lt;name&gt; (draws on &lt;source&gt;)",
    /// with "inert" when its charges are spent; null when the item isn't enchanted. The charges read as they
    /// stand at the character's time; the source's name comes from the library (its id when the library doesn't
    /// know it). The item's own template is the effective one (the DAL applies the enchantment on load).</summary>
    public string? EnchantmentText(CharacterItem item, GameMechanics.CharacterEdit? character, PowerSourceList? sources)
    {
        if (item.Enchantment is not { } enchantment)
            return null;
        var template = item.Template ?? TemplateOf(item);
        var feed = enchantment.SourceId is { } source
            ? $"draws on {SourceName(source, sources)}"
            : ItemPools.Of(item, template, character).FirstOrDefault(p => p.Kind == ItemPoolKinds.Charges)
                is { } charges ? $"{charges.Current} / {charges.Max} charges" : "charges";
        var text = $"Enchanted: {enchantment.Name} ({feed})";
        return ItemSockets.IsInert(item, template, character) ? $"{text} - inert: its charges are spent" : text;
    }

    /// <summary>Whether an enchanted item's charges are spent (its enchantment is inert): it still fits its
    /// socket and can be recharged; its powers that cost charges are refused until they are.</summary>
    public bool IsEnchantmentInert(CharacterItem item, GameMechanics.CharacterEdit? character) =>
        item.Enchantment != null && ItemSockets.IsInert(item, item.Template ?? TemplateOf(item), character);

    private static string SourceName(string sourceId, PowerSourceList? sources) =>
        sources?.FirstOrDefault(s => s.Id == sourceId)?.Name ?? sourceId;

    /// <summary>Name, weight (times the stack) and value, for a tile's tooltip.</summary>
    public string Tooltip(CharacterItem item)
    {
        var name = DisplayName(item);
        var template = TemplateOf(item);
        if (template == null)
            return name;

        var parts = new List<string> { name };
        parts.Add(item.StackSize > 1
            ? $"Weight: {template.Weight * item.StackSize:0.#} lbs (x{item.StackSize})"
            : $"Weight: {template.Weight:0.#} lbs");
        if (template.Value > 0)
            parts.Add($"Value: {GameMechanics.MoneyChanger.FormatCopper(template.Value)}");
        return string.Join(" | ", parts);
    }

    /// <summary>The rounds in a magazine (of its capacity) or loaded in a weapon, for its tile.</summary>
    public LoadedAmmoInfo LoadedAmmo(CharacterItem item)
    {
        var template = TemplateOf(item);
        if (template == null)
            return LoadedAmmoInfo.None;

        if (template.ItemType == ItemType.AmmoContainer)
        {
            var state = AmmoContainerState.FromJson(item.CustomProperties);
            var props = AmmoContainerProperties.FromJson(template.CustomProperties);
            int loaded = state.LoadedAmmo;
            int capacity = state.MaxCapacity == 0 && props != null ? props.Capacity : state.MaxCapacity;
            if (capacity == 0)
                return LoadedAmmoInfo.None;

            var statusClass = loaded == 0 ? "empty" : loaded <= capacity / 4 ? "low" : "";
            var ammoType = state.AmmoType ?? props?.AmmoType ?? "";
            var tooltip = $"{loaded}/{capacity} rounds";
            // What the container holds, top first, when the kinds are known (design/RANGED_WEAPONS_SCIFI.md
            // "Mixed Rounds"); the bare type otherwise
            var contents = LoadedRounds.Describe(state.CurrentRounds, RoundName);
            var ammoLabel = contents ?? ammoType;
            if (!string.IsNullOrEmpty(ammoLabel))
                tooltip += $" ({ammoLabel})";
            return new LoadedAmmoInfo(true, $"x{loaded}", statusClass, tooltip);
        }

        if (template.ItemType == ItemType.Weapon)
        {
            var state = WeaponAmmoState.FromJson(item.CustomProperties);
            int total = state.TotalAvailable; // includes the chamber
            // Only ranged weapons with rounds or a magazine show a count
            if (total > 0 || state.LoadedMagazineId.HasValue)
            {
                var tooltip = $"{total} rounds loaded";
                if (state.ChamberLoaded)
                    tooltip += " (+1 chambered)";
                // What is loaded, top first, when the kinds are known; the bare type otherwise
                var contents = LoadedRounds.Describe(state.CurrentRounds, RoundName);
                var ammoLabel = contents ?? state.LoadedAmmoType;
                if (!string.IsNullOrEmpty(ammoLabel))
                    tooltip += $" ({ammoLabel})";
                return new LoadedAmmoInfo(true, $"x{total}", total == 0 ? "empty" : "", tooltip);
            }
        }

        return LoadedAmmoInfo.None;
    }

    // ---------- Equipment slots ----------

    public CharacterItem? EquippedIn(EquipmentSlot slot) =>
        Items.FirstOrDefault(i => i.IsEquipped && (i.EquippedSlots.Contains(slot) || i.EquippedSlot == slot));

    /// <summary>An item with sockets (a Skillwire, a socketed sword; design/POWERS.md "Sockets").</summary>
    public bool HasSockets(CharacterItem? item) =>
        item != null && ItemSockets.HasSockets(TemplateOf(item));

    /// <summary>An item whose sockets take only skill chips (a Skillwire).</summary>
    public bool IsChipHost(CharacterItem? item) =>
        HasSockets(item) && ItemSockets.KindsTaken(TemplateOf(item!)) is [SocketKinds.Chip];

    /// <summary>The item goes in a socket (a skill chip, a gem, a rune).</summary>
    public bool IsSocketable(CharacterItem? item) =>
        item != null && ItemSockets.KindOf(TemplateOf(item)) != null;

    /// <summary>Whether <paramref name="host"/>'s sockets take <paramref name="item"/>'s kind (room is checked on socketing).</summary>
    public bool Takes(CharacterItem? host, CharacterItem? item) =>
        host != null && item != null && ItemSockets.KindOf(TemplateOf(item)) is { } kind
        && ItemSockets.KindsTaken(TemplateOf(host)).Contains(kind, StringComparer.OrdinalIgnoreCase);

    /// <summary>The character's items whose sockets have room for <paramref name="item"/>, by name.</summary>
    public IReadOnlyList<CharacterItem> SocketHostsFor(CharacterItem item) =>
        TemplateOf(item) is not { } template ? []
        : Items.Where(h => h.Id != item.Id && h.Id != item.ContainerItemId && TemplateOf(h) is { } hostTemplate
                && ItemSockets.Refusal(h, hostTemplate, item, template, WithTemplates(Contents(h.Id))) == null)
            .OrderBy(Name)
            .ToList();

    /// <summary>
    /// The character's items that fit <paramref name="host"/>'s sockets now and are not already in it (the
    /// inverse of <see cref="SocketHostsFor"/>, the fit checked with <see cref="ItemSockets.Refusal"/> the same
    /// way): what's set for good in another host (it goes only with that host) and what's loaded in a weapon
    /// are out, and so is anything the host is itself inside (an item can't go inside what holds it).
    /// Whether the socketing is allowed at all (an enchanted item, a curse) is the service's.
    /// </summary>
    public IReadOnlyList<CharacterItem> SocketablesFor(CharacterItem host)
    {
        if (TemplateOf(host) is not { } hostTemplate || !HasSockets(host))
            return [];
        var above = ContainerRules.ContainersAbove(host, Items).Select(c => c.Id).ToHashSet();
        return Items.Where(i => i.Id != host.Id && i.ContainerItemId != host.Id && !above.Contains(i.Id)
                && !LoadedMagazineIds.Contains(i.Id) && !IsSetForGood(i)
                && TemplateOf(i) is { } itemTemplate
                && ItemSockets.Refusal(host, hostTemplate, i, itemTemplate, WithTemplates(Contents(host.Id))) == null)
            .OrderBy(Name)
            .ToList();
    }

    /// <summary>
    /// Stacks of something <paramref name="host"/>'s sockets take ("Ruby x3"): one item goes in a socket, not a
    /// stack, so they aren't in <see cref="SocketablesFor"/>; listed so the screen can say why. Only those a
    /// single one of would fit now (<see cref="ItemSockets.Refusal"/> on a one-item copy).
    /// </summary>
    public IReadOnlyList<CharacterItem> SocketableStacksFor(CharacterItem host)
    {
        if (TemplateOf(host) is not { } hostTemplate || !HasSockets(host))
            return [];
        var above = ContainerRules.ContainersAbove(host, Items).Select(c => c.Id).ToHashSet();
        return Items.Where(i => i.StackSize > 1 && i.Id != host.Id && i.ContainerItemId != host.Id && !above.Contains(i.Id)
                && !LoadedMagazineIds.Contains(i.Id) && !IsSetForGood(i)
                && TemplateOf(i) is { } itemTemplate
                && ItemSockets.Refusal(host, hostTemplate, OneOf(i), itemTemplate, WithTemplates(Contents(host.Id))) == null)
            .OrderBy(Name)
            .ToList();
    }

    // A single one of the stack, for the fit check (what ItemSockets.Refusal reads of the item)
    private static CharacterItem OneOf(CharacterItem stack) => new()
    {
        Id = stack.Id,
        ItemTemplateId = stack.ItemTemplateId,
        CustomName = stack.CustomName,
        StackSize = 1
    };

    /// <summary>Whether <paramref name="item"/> is set in its socket for good (a carved rune, a hard-wired chip).</summary>
    public bool IsSetForGood(CharacterItem item) =>
        ParentOf(item) is { } host && ItemSockets.IsPermanent(TemplateOf(host), ItemSockets.KindOf(TemplateOf(item)));

    private IEnumerable<CharacterItem> WithTemplates(IEnumerable<CharacterItem> items)
    {
        foreach (var i in items)
        {
            i.Template ??= TemplateOf(i);
            yield return i;
        }
    }

    /// <summary>
    /// The slot is somewhere the selected item can go: an equipped Skillwire for a skill chip, else a
    /// slot the item can be equipped in (the rule the equip itself uses).
    /// </summary>
    public bool IsValidTarget(CharacterItem? selected, EquipmentSlot slot)
    {
        if (selected == null || TemplateOf(selected) is not { } template)
            return false;
        // Something that goes in a socket and not in a slot (a chip, a gem): a slot holding something whose sockets take it
        if (ItemSockets.KindOf(template) != null && (template.ItemType == ItemType.SkillChip || !EquipmentRules.IsEquippable(template)))
            return Takes(EquippedIn(slot), selected);
        return EquipmentRules.IsEquippable(template)
            && EquipmentRules.TargetSlots(template, slot, out _) != null;
    }

    // ---------- Containers ----------

    public bool IsContainer(CharacterItem item) => TemplateOf(item) is { } template && ContainerRules.IsContainer(template);

    public bool IsAmmoContainer(CharacterItem item) => TemplateOf(item)?.ItemType == ItemType.AmmoContainer;

    public ContainerLoad Load(CharacterItem container) => ContainerRules.Load(container, Items, Template);

    public string FillClass(CharacterItem item)
    {
        if (!IsContainer(item))
            return "";
        var fill = Load(item).FillPercent;
        return fill >= 100 ? "container-full" : fill >= 75 ? "container-warning" : fill > 0 ? "container-partial" : "container-empty";
    }

    public List<CharacterItem> Contents(Guid containerId) => Items.Where(i => i.ContainerItemId == containerId).ToList();

    public CharacterItem? ParentOf(CharacterItem item) =>
        item.ContainerItemId is { } parent ? Find(parent) : null;

    /// <summary>"Backpack › Pouch": the container with the ones it's inside.</summary>
    public string ContainerPath(CharacterItem container) =>
        string.Join(" › ", ContainerRules.ContainersAbove(container, Items).Append(container).Select(Name));

    public IReadOnlyList<CharacterItem> Destinations(CharacterItem item) =>
        ContainerRules.Destinations(item, Items, Template);

    /// <summary>The container can be opened in the panel (holds items: not a magazine or Skillwire).</summary>
    public bool HoldsItems(CharacterItem item) => TemplateOf(item) is { } template && ContainerRules.HoldsItems(template);

    public string? TypeWarning(CharacterItem item, CharacterItem container) =>
        TemplateOf(container) is { } containerTemplate && TemplateOf(item) is { } itemTemplate
            ? ContainerRules.TypeWarning(containerTemplate, itemTemplate)
            : null;

    public string? CapacityWarning(CharacterItem item, CharacterItem container) =>
        ContainerRules.CapacityWarning(item, container, Items, Template, Name);

    /// <summary>Where each of the items is stowed (only the ones in a container).</summary>
    public Dictionary<Guid, Stowage> StowageOf(IEnumerable<CharacterItem> items)
    {
        var stowed = new Dictionary<Guid, Stowage>();
        foreach (var item in items)
            if (ContainerRules.StowageOf(item, Items, Template, Name) is { } stowage)
                stowed[item.Id] = stowage;
        return stowed;
    }

    /// <summary>The AP to get the item out of the containers it's in (0 if it isn't stowed).</summary>
    public int RetrievalAP(Guid itemId) =>
        Find(itemId) is { } item ? ContainerRules.RetrievalAP(item, Items, Template) : 0;

    // ---------- Ammunition ----------

    /// <summary>A magazine (quiver...) with room for more rounds, or of unknown capacity.</summary>
    public bool IsReloadableAmmoContainer(CharacterItem? item)
    {
        if (item == null || TemplateOf(item) is not { ItemType: ItemType.AmmoContainer } template)
            return false;
        var props = AmmoContainerProperties.FromJson(template.CustomProperties);
        var state = AmmoContainerState.FromJson(item.CustomProperties);
        int capacity = state.MaxCapacity == 0 && props != null ? props.Capacity : state.MaxCapacity;
        // Unknown capacity: offer it and let the dialog work it out
        return capacity == 0 || state.LoadedAmmo < capacity;
    }

    public bool IsUnloadableAmmoContainer(CharacterItem? item) =>
        item != null && TemplateOf(item)?.ItemType == ItemType.AmmoContainer
        && AmmoContainerState.FromJson(item.CustomProperties).LoadedAmmo > 0;

    /// <summary>Loose rounds (stowed ones too: getting them out costs the containers' retrieval AP) that fit the magazine.</summary>
    public List<CharacterItem> CompatibleLooseAmmo(CharacterItem container)
    {
        if (TemplateOf(container) is not { } template)
            return [];
        var allowedTypes = AmmoContainerProperties.FromJson(template.CustomProperties)?.GetAllowedAmmoTypes().ToList() ?? [];

        return Items.Where(item =>
        {
            if (TemplateOf(item) is not { ItemType: ItemType.Ammunition } itemTemplate)
                return false;
            var ammoProps = AmmunitionProperties.FromJson(itemTemplate.CustomProperties);
            // No ammunition settings: stackable ammunition is taken as loose rounds
            if (ammoProps == null)
                return itemTemplate.IsStackable;
            if (ammoProps.IsContainer)
                return false;
            // A magazine with no listed types takes any; untyped rounds fit any
            if (allowedTypes.Count == 0 || string.IsNullOrEmpty(ammoProps.AmmoType))
                return true;
            return allowedTypes.Contains(ammoProps.AmmoType, StringComparer.OrdinalIgnoreCase);
        }).ToList();
    }

    /// <summary>A ranged weapon (not thrown) with room for more rounds.</summary>
    public bool IsReloadableWeapon(CharacterItem? item) =>
        RangedPropsOf(item) is { TotalCapacity: > 0 } props
        && WeaponAmmoState.FromJson(item!.CustomProperties).TotalAvailable < props.TotalCapacity;

    /// <summary>A ranged weapon (not thrown) with rounds loaded.</summary>
    public bool IsUnloadableWeapon(CharacterItem? item) =>
        RangedPropsOf(item) != null && WeaponAmmoState.FromJson(item!.CustomProperties).TotalAvailable > 0;

    private RangedWeaponProperties? RangedPropsOf(CharacterItem? item) =>
        item != null && TemplateOf(item) is { } template
        && RangedWeaponProperties.FromJson(template.CustomProperties) is { IsRangedWeapon: true, IsThrown: false } props
            ? props
            : null;

    /// <summary>
    /// What can load the weapon: loose rounds (if it takes them) and magazines with rounds that aren't
    /// in a weapon, of its ammo type; stowed ones too (getting them out costs the containers' retrieval AP).
    /// </summary>
    public List<CharacterItem> CompatibleAmmoForWeapon(CharacterItem weapon)
    {
        if (TemplateOf(weapon) is not { } template || RangedWeaponProperties.FromJson(template.CustomProperties) is not { } weaponProps)
            return [];

        var result = new List<CharacterItem>();
        foreach (var item in Items)
        {
            if (item.Id == weapon.Id || TemplateOf(item) is not { } itemTemplate)
                continue;

            if (itemTemplate.ItemType == ItemType.Ammunition)
            {
                if (!weaponProps.AcceptsLooseAmmo)
                    continue;
                var ammoProps = AmmunitionProperties.FromJson(itemTemplate.CustomProperties);
                if (ammoProps?.IsContainer == true)
                    continue;
                if (!SameAmmoType(weaponProps.AmmoType, ammoProps?.AmmoType))
                    continue;
                result.Add(item);
            }
            else if (itemTemplate.ItemType == ItemType.AmmoContainer)
            {
                if (LoadedMagazineIds.Contains(item.Id))
                    continue;
                var state = AmmoContainerState.FromJson(item.CustomProperties);
                if (state.LoadedAmmo <= 0)
                    continue;
                var containerAmmoType = state.AmmoType ?? AmmoContainerProperties.FromJson(itemTemplate.CustomProperties)?.AllowedAmmoTypes;
                if (!SameAmmoType(weaponProps.AmmoType, containerAmmoType))
                    continue;
                result.Add(item);
            }
        }
        return result;
    }

    // Either side untyped fits
    private static bool SameAmmoType(string? weaponType, string? ammoType) =>
        string.IsNullOrEmpty(weaponType) || string.IsNullOrEmpty(ammoType)
        || weaponType.Equals(ammoType, StringComparison.OrdinalIgnoreCase);
}
