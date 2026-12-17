using System;
using System.Collections.Generic;

namespace Threa.Dal.Dto;

/// <summary>
/// Represents an actual instance of an item owned by a character.
/// Items are created from ItemTemplates and can have instance-specific data.
/// </summary>
public class CharacterItem
{
    /// <summary>
    /// Unique identifier for this item instance.
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// The template this item is based on.
    /// </summary>
    public int ItemTemplateId { get; set; }

    /// <summary>
    /// The character who owns this item.
    /// </summary>
    public int OwnerCharacterId { get; set; }

    /// <summary>
    /// If this item is inside a container, the ID of the container item.
    /// </summary>
    public Guid? ContainerItemId { get; set; }

    /// <summary>
    /// The primary slot where this item is equipped (legacy single-slot field, kept for backward compatibility).
    /// Canonical slot data is in <see cref="EquippedSlots"/>.
    /// </summary>
    public EquipmentSlot EquippedSlot { get; set; } = EquipmentSlot.None;

    /// <summary>
    /// All slots currently occupied by this item (canonical).
    /// When empty and IsEquipped, the DAL normalizes this to [EquippedSlot].
    /// </summary>
    public List<EquipmentSlot> EquippedSlots { get; set; } = [];

    /// <summary>
    /// Whether this item is currently equipped.
    /// </summary>
    public bool IsEquipped { get; set; }

    /// <summary>
    /// Number of items in this stack (for stackable items).
    /// </summary>
    public int StackSize { get; set; } = 1;

    /// <summary>
    /// Current durability (if the template has durability).
    /// </summary>
    public int? CurrentDurability { get; set; }

    /// <summary>
    /// What it holds of its template's pools, by kind (design/POWERS.md "Pools", stage 2c); a pool with no level here is
    /// full. Keyed by kind so one pool is set in place (<c>json_set</c> on <c>$.Pools.kind</c>).
    /// </summary>
    public Dictionary<string, ItemPoolLevel> Pools { get; set; } = [];

    /// <summary>
    /// A light item's burn time left, in game seconds, while its light is off (stage 14); null: full
    /// (its template's <see cref="ItemTemplate.BurnSeconds"/>). While the light is on, what's left is
    /// its effect's time to expiry; switching it off (or unequipping it) writes that back. Stored as its
    /// <see cref="ItemPoolKinds.Fuel"/> pool's level (stage 2c; migration 28 moved it there).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int? BurnSeconds
    {
        get => Pools != null && Pools.TryGetValue(ItemPoolKinds.Fuel, out var fuel) ? fuel.Current : null;
        set
        {
            Pools ??= [];
            if (value is { } seconds)
                Pools[ItemPoolKinds.Fuel] = new ItemPoolLevel { Current = seconds };
            else
                Pools.Remove(ItemPoolKinds.Fuel);
        }
    }

    /// <summary>
    /// Custom name given to this specific item (e.g., "Grandfather's Sword").
    /// </summary>
    public string? CustomName { get; set; }

    /// <summary>
    /// When this item instance was created.
    /// </summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Additional properties stored as JSON.
    /// </summary>
    public string? CustomProperties { get; set; }

    /// <summary>
    /// The enchantment bound into this item instance (design/POWERS.md decision 24, "Built (stage 9)"): a
    /// power bound by an enchanting ritual, with its charges or an outside source. Null: not enchanted.
    /// The item's effective template (<see cref="ItemEnchantmentTemplates.Apply"/>, applied as the item is
    /// loaded) plays as if the template had the enchantment's effect and pool.
    /// </summary>
    public ItemEnchantment? Enchantment { get; set; }

    /// <summary>
    /// Reference to the item template (populated when loading). Not stored with the item's row: the
    /// template is read fresh on every load, and an enchanted item's effective template must not leak into
    /// a stored row (the DAL strips it on save; the character's own state carries it through a clone).
    /// </summary>
    public ItemTemplate? Template { get; set; }
}
