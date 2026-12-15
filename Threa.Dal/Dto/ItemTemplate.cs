using System.Collections.Generic;

namespace Threa.Dal.Dto;

/// <summary>
/// Template/blueprint for items in the game world.
/// ItemTemplates define the properties that all instances of an item share.
/// </summary>
public class ItemTemplate
{
    /// <summary>
    /// Unique identifier for the item template.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// Display name of the item.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Full description of the item.
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Short description for inventory lists.
    /// </summary>
    public string ShortDescription { get; set; } = string.Empty;

    /// <summary>
    /// The category of item.
    /// </summary>
    public ItemType ItemType { get; set; }

    /// <summary>
    /// The type of weapon (if this is a weapon).
    /// </summary>
    public WeaponType WeaponType { get; set; }

    /// <summary>
    /// The slot where this item can be equipped (legacy single-slot field, kept for backward compatibility).
    /// Canonical slot data is in <see cref="EquipmentSlots"/>.
    /// </summary>
    public EquipmentSlot EquipmentSlot { get; set; }

    /// <summary>
    /// Valid slots for this item. Replaces EquipmentSlot as the canonical field.
    /// When empty and EquipmentSlot != None, the DAL normalizes this to [EquipmentSlot].
    /// </summary>
    public List<EquipmentSlot> EquipmentSlots { get; set; } = [];

    /// <summary>
    /// When true, equipping this item occupies ALL slots in EquipmentSlots simultaneously.
    /// When false, the player picks one slot from the list.
    /// </summary>
    public bool OccupiesAllSlots { get; set; } = false;

    /// <summary>
    /// Weight of the item in pounds.
    /// </summary>
    public decimal Weight { get; set; }

    /// <summary>
    /// Volume of the item in cubic feet.
    /// </summary>
    public decimal Volume { get; set; }

    /// <summary>
    /// Base value of the item in copper pieces.
    /// </summary>
    public int Value { get; set; }

    /// <summary>
    /// Whether multiple items can stack in a single inventory slot.
    /// </summary>
    public bool IsStackable { get; set; }

    /// <summary>
    /// Maximum number of items that can be stacked.
    /// </summary>
    public int MaxStackSize { get; set; } = 1;

    /// <summary>
    /// Whether this item can contain other items.
    /// </summary>
    public bool IsContainer { get; set; }

    /// <summary>
    /// The item's sockets (design/POWERS.md "Sockets", stage 4): groups of sockets, each taking certain kinds of item
    /// (a Skillwire's chips, a sword's gems). While the item is equipped, what is socketed in it works as if equipped.
    /// </summary>
    public List<ItemSocketDefinition> Sockets { get; set; } = [];

    /// <summary>
    /// The kind of socket this item goes in (<see cref="SocketKinds"/>: a gem, a rune), or null: none. A skill chip is
    /// a <see cref="SocketKinds.Chip"/> without saying so.
    /// </summary>
    public string? SocketKind { get; set; }

    /// <summary>
    /// How many skill chips the item takes: its chip-only sockets (null: none). Stored as a
    /// <see cref="SocketKinds.Chip"/> socket group (stage 4; migration 30 moved the Skillwires' there); setting it
    /// replaces the chip-only group, null or 0 removes it.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int? MaxChipSlots
    {
        get
        {
            // The chip-only group (what the setter writes); a group that also takes gems isn't counted
            int count = 0;
            foreach (var socket in Sockets ?? [])
                if (socket.Kinds.Count == 1 && socket.Kinds[0] == SocketKinds.Chip)
                    count += socket.Count;
            return count > 0 ? count : null;
        }
        set
        {
            Sockets ??= [];
            Sockets.RemoveAll(s => s.Kinds.Count == 1 && s.Kinds[0] == SocketKinds.Chip);
            if (value is > 0)
                Sockets.Insert(0, new ItemSocketDefinition { Count = value.Value, Kinds = [SocketKinds.Chip] });
        }
    }

    /// <summary>
    /// Maximum weight the container can hold (if IsContainer).
    /// </summary>
    public decimal? ContainerMaxWeight { get; set; }

    /// <summary>
    /// Maximum volume the container can hold (if IsContainer).
    /// </summary>
    public decimal? ContainerMaxVolume { get; set; }

    /// <summary>
    /// Comma-separated list of ItemTypes allowed in this container (if IsContainer).
    /// Null means any type is allowed.
    /// </summary>
    public string? ContainerAllowedTypes { get; set; }

    /// <summary>
    /// Weight reduction factor for magical containers (1.0 = normal, 0.1 = 90% reduction).
    /// </summary>
    public decimal ContainerWeightReduction { get; set; } = 1.0m;

    /// <summary>
    /// Extra AP it costs to get something out of this container for an action (a reload from a
    /// magazine stowed in it): 0 for a magazine belt or bandolier, more for a bag or backpack.
    /// Containers inside containers add up.
    /// </summary>
    public int ContainerRetrievalAP { get; set; }

    /// <summary>
    /// The pools its items hold (design/POWERS.md "Pools", stage 2c): a light's fuel, a battery, an enchantment's
    /// charges; one per kind (<see cref="ItemPoolKinds"/>).
    /// </summary>
    public List<ItemPoolDefinition> Pools { get; set; } = [];

    /// <summary>
    /// A light item's burn time when full, in game seconds (design/BATTLE_MAP.md "Carried lights",
    /// stage 14: a torch, a lantern's oil, a flashlight's batteries); null or 0: it doesn't burn out.
    /// Its light is a toggleable item effect with a light; while it's on, the effect expires when the
    /// fuel runs out. A consumable (a torch) is used up then; anything else is empty until the GM sets
    /// its burn time (<see cref="CharacterItem.BurnSeconds"/>). Stored as its <see cref="ItemPoolKinds.Fuel"/> pool
    /// (stage 2c; migration 28 moved it there); 0 or null removes the pool.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int? BurnSeconds
    {
        get => Pools.Find(ItemPoolKinds.Fuel) is { Max: > 0 } fuel ? fuel.Max : null;
        set
        {
            Pools ??= [];
            Pools.RemoveAll(p => p.Kind == ItemPoolKinds.Fuel);
            if (value is > 0)
                Pools.Insert(0, new ItemPoolDefinition { Kind = ItemPoolKinds.Fuel, Max = value.Value });
        }
    }

    /// <summary>
    /// How long using the item takes (design/ACTIONS.md "How Long an Action Takes"): one action (the
    /// default), a full round or <see cref="UseTakesRounds"/> rounds; its On Use effects apply (and a
    /// consumable is used up) when that completes.
    /// </summary>
    public ActionTakes UseTakes { get; set; } = ActionTakes.OneAction;

    /// <summary>For <see cref="ActionTakes.Rounds"/>: how many (2 or more).</summary>
    public int UseTakesRounds { get; set; }

    /// <summary>
    /// Whether this item has durability that can degrade.
    /// </summary>
    public bool HasDurability { get; set; }

    /// <summary>
    /// Maximum durability value (if HasDurability).
    /// </summary>
    public int? MaxDurability { get; set; }

    /// <summary>
    /// Rarity of the item.
    /// </summary>
    public ItemRarity Rarity { get; set; } = ItemRarity.Common;

    /// <summary>
    /// Whether this template is available for use.
    /// </summary>
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Whether this is a virtual weapon (innate ability like punch/kick).
    /// Virtual weapons are not shown in inventory or equipment UI,
    /// but appear as combat options when conditions are met.
    /// </summary>
    public bool IsVirtual { get; set; }

    /// <summary>
    /// Comma-separated list of custom tags for categorization.
    /// </summary>
    public string? Tags { get; set; }

    /// <summary>
    /// Related skill name (for weapons, the skill used to attack).
    /// </summary>
    public string? RelatedSkill { get; set; }

    /// <summary>
    /// Minimum skill level required to use this item effectively.
    /// </summary>
    public int MinSkillLevel { get; set; }

    /// <summary>
    /// Damage class for weapons (1-4).
    /// </summary>
    public int DamageClass { get; set; }

    /// <summary>
    /// Damage type (Cutting, Piercing, Blunt).
    /// </summary>
    public string? DamageType { get; set; }

    /// <summary>
    /// Modifier to Success Value for weapons.
    /// </summary>
    public int SVModifier { get; set; }

    /// <summary>
    /// Modifier to Attack Value for weapons.
    /// </summary>
    public int AVModifier { get; set; }

    /// <summary>
    /// Modifier to Dodge for armor.
    /// </summary>
    public int DodgeModifier { get; set; }

    /// <summary>
    /// Range in feet for ranged weapons.
    /// </summary>
    public int? Range { get; set; }

    /// <summary>
    /// How far a melee attack with this weapon reaches, as a range value (design/BATTLE_MAP.md "Decisions on #293",
    /// stage 17): 1 (1 m between the tokens' edges, the default) or 2 (4 m, "extended melee": polearms and spears).
    /// An unarmed attack reaches 1 whatever is stored (<c>GameMechanics.Combat.MeleeReach.Of</c>).
    /// </summary>
    public int Reach { get; set; } = 1;

    /// <summary>
    /// Absorption values per damage type for armor (JSON).
    /// </summary>
    public string? ArmorAbsorption { get; set; }

    /// <summary>
    /// Per-damage-type SV modifiers for weapons (JSON).
    /// Format: {"Cutting": 4, "Energy": 2}
    /// </summary>
    public string? WeaponDamage { get; set; }

    /// <summary>
    /// Additional properties stored as JSON.
    /// </summary>
    public string? CustomProperties { get; set; }

    /// <summary>
    /// Skill bonuses provided by this item when equipped.
    /// </summary>
    public List<ItemSkillBonus> SkillBonuses { get; set; } = [];

    /// <summary>
    /// Attribute modifiers provided by this item when equipped.
    /// </summary>
    public List<ItemAttributeModifier> AttributeModifiers { get; set; } = [];

    /// <summary>
    /// Magic/tech effects that this item can apply to a character.
    /// These are applied based on their trigger conditions (equipped, possessed, used, etc.).
    /// </summary>
    public List<ItemEffectDefinition> Effects { get; set; } = [];
}
