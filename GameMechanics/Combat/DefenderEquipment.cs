using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Threa.Dal.Dto;

namespace GameMechanics.Combat;

/// <summary>
/// Builds the combat view (<see cref="ArmorInfo"/>, <see cref="ShieldInfo"/>) of a
/// defender's equipped items, for <see cref="DamageResolver"/> and
/// <see cref="MultiDamageResolver"/>.
/// </summary>
public static class DefenderEquipment
{
    /// <summary>
    /// The armor the defender wears: every equipped non-shield item with absorption ratings
    /// whose slots cover a hit location (armor, clothing, armored implants).
    /// </summary>
    /// <param name="equippedItems">Equipped items with templates loaded.</param>
    public static List<ArmorInfo> GetArmor(IEnumerable<CharacterItem> equippedItems)
    {
        var armor = new List<ArmorInfo>();
        foreach (var item in equippedItems)
        {
            var template = item.Template;
            if (template == null || template.ItemType == ItemType.Shield)
                continue;

            var absorption = ParseAbsorption(template.ArmorAbsorption);
            if (absorption.Count == 0)
                continue;

            // Multi-slot armor (e.g. a shirt with sleeves) covers every slot it occupies
            var covered = EquipmentLocationMapper.GetCoveredLocations(GetSlots(item));
            if (covered.Length == 0)
                continue;

            armor.Add(new ArmorInfo
            {
                ItemId = item.Id.ToString(),
                Name = item.CustomName ?? template.Name,
                CoveredLocations = covered,
                DamageClass = Math.Max(1, template.DamageClass),
                Absorption = absorption,
                HasDurability = template.HasDurability,
                CurrentDurability = Durability(item, template).Current,
                MaxDurability = Durability(item, template).Max,
                LayerOrder = GetLayerOrder(item.EquippedSlot)
            });
        }

        return armor.OrderBy(a => a.LayerOrder).ToList();
    }

    /// <summary>
    /// The defender's equipped shield, or null.
    /// </summary>
    /// <param name="equippedItems">Equipped items with templates loaded.</param>
    public static ShieldInfo? GetShield(IEnumerable<CharacterItem> equippedItems)
    {
        var item = equippedItems.FirstOrDefault(i => i.Template?.ItemType == ItemType.Shield);
        if (item?.Template is not { } template)
            return null;

        return new ShieldInfo
        {
            ItemId = item.Id.ToString(),
            Name = item.CustomName ?? template.Name,
            DamageClass = Math.Max(1, template.DamageClass),
            Absorption = ParseAbsorption(template.ArmorAbsorption),
            HasDurability = template.HasDurability,
            CurrentDurability = Durability(item, template).Current,
            MaxDurability = Durability(item, template).Max
        };
    }

    /// <summary>
    /// An equipped item's durability as combat reads it (and the Defend screen shows it): none
    /// (0 of 0) unless the template has durability; then the template's maximum (10 when unset)
    /// and the item's current value (the maximum when unset), kept within 0..max.
    /// </summary>
    public static (int Current, int Max) Durability(CharacterItem item, ItemTemplate template)
    {
        if (!template.HasDurability)
            return (0, 0);
        int max = Math.Max(0, template.MaxDurability ?? 10);
        return (Math.Clamp(item.CurrentDurability ?? max, 0, max), max);
    }

    /// <summary>
    /// Parses a template's ArmorAbsorption JSON (<c>{"Cutting": 4, "Piercing": 3}</c>).
    /// Unknown damage types are skipped; invalid JSON gives no absorption.
    /// </summary>
    public static Dictionary<DamageType, int> ParseAbsorption(string? json)
    {
        var result = new Dictionary<DamageType, int>();
        if (string.IsNullOrWhiteSpace(json))
            return result;

        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, int>>(json);
            if (parsed != null)
            {
                foreach (var kvp in parsed)
                {
                    if (Enum.TryParse<DamageType>(kvp.Key, true, out var damageType))
                        result[damageType] = kvp.Value;
                }
            }
        }
        catch (JsonException)
        {
            // Bad data: no absorption
        }

        return result;
    }

    /// <summary>
    /// Layer order of armor in a slot: outer layers absorb first (lower number = outer).
    /// </summary>
    public static int GetLayerOrder(EquipmentSlot slot) => slot switch
    {
        EquipmentSlot.Back => 1,      // Cloaks, capes - outermost
        EquipmentSlot.Shoulders => 2, // Pauldrons
        EquipmentSlot.Chest => 3,     // Main armor
        EquipmentSlot.Waist => 4,     // Belt/tasset
        _ => 10                       // Default inner
    };

    private static IEnumerable<EquipmentSlot> GetSlots(CharacterItem item) =>
        item.EquippedSlots.Count > 0 ? item.EquippedSlots : [item.EquippedSlot];
}
