using System.Collections.Generic;
using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics.Items;

/// <summary>What changing an item's equipment takes while the character is in combat.</summary>
public enum CombatEquipChange
{
    /// <summary>An action (1 AP + 1 FAT, or 2 AP): a weapon or shield in hand, jewelry, a skill chip.</summary>
    Action,
    /// <summary>Not during combat: armor, clothing, implants and other worn gear.</summary>
    NotInCombat
}

/// <summary>
/// The equipment rules (EQUIPMENT_SYSTEM.md "Equipment Rules", "Changing Equipment in Combat"): which
/// items can be equipped, which slots an item goes in, and what changing it costs in combat. Out of
/// combat every change is free.
/// </summary>
public static class EquipmentRules
{
    /// <summary>Item types that go in an equipment slot.</summary>
    public static bool IsEquippableType(ItemType itemType) =>
        itemType is ItemType.Weapon or ItemType.Armor or ItemType.Shield or ItemType.Jewelry
            or ItemType.Clothing or ItemType.Implant;

    /// <summary>
    /// Whether items of <paramref name="template"/> go in an equipment slot: an equippable type
    /// (<see cref="IsEquippableType"/>), or a light (design/BATTLE_MAP.md stage 14: a torch, a lantern, a
    /// flashlight, whatever its type) or a sight item (stage 15, <see cref="ChangesSight"/>) with a slot: its light is a while-equipped effect, on only while it's
    /// equipped (in hand, on a belt clip, a helmet lamp).
    /// </summary>
    public static bool IsEquippable(ItemTemplate template) =>
        IsEquippableType(template.ItemType) || (IsLight(template) || ChangesSight(template)) && TemplateSlots(template).Count > 0;

    /// <summary>Whether an item of <paramref name="template"/> gives a light while equipped (its effect's light, stage 14).</summary>
    public static bool IsLight(ItemTemplate template) =>
        template.Effects.Any(e => e.IsActive && e.Trigger == ItemEffectTrigger.WhileEquipped && Effects.EffectLights.Of(e.BehaviorState) != null);

    /// <summary>
    /// Whether an item of <paramref name="template"/> changes its wearer's sight while equipped (stage 15: darkvision
    /// goggles, a ring of invisibility, a cloak of darkness): equippable whatever its type, as a light is.
    /// </summary>
    public static bool ChangesSight(ItemTemplate template) =>
        template.Effects.Any(e => e.IsActive && e.Trigger == ItemEffectTrigger.WhileEquipped && Effects.EffectVision.Of(e.BehaviorState) != null);

#pragma warning disable CS0618 // TwoHand is obsolete, but stored data and the slot picker still use it
    /// <summary>The slots a held item is in: main hand, off hand (and the old two-hand slot).</summary>
    public static bool IsHandSlot(EquipmentSlot slot) =>
        slot is EquipmentSlot.MainHand or EquipmentSlot.OffHand or EquipmentSlot.TwoHand;

    /// <summary>
    /// Whether an item whose slot is <paramref name="itemSlot"/> fits <paramref name="targetSlot"/>:
    /// a one-handed item in either hand, a ring on any finger, otherwise the same slot.
    /// </summary>
    public static bool IsSlotCompatible(EquipmentSlot itemSlot, EquipmentSlot targetSlot)
    {
        if (itemSlot == EquipmentSlot.None)
            return false;
        if (itemSlot == EquipmentSlot.TwoHand)
            return targetSlot == EquipmentSlot.TwoHand;
        if (itemSlot is EquipmentSlot.MainHand or EquipmentSlot.OffHand)
            return targetSlot is EquipmentSlot.MainHand or EquipmentSlot.OffHand or EquipmentSlot.TwoHand;
        if (itemSlot.IsFingerSlot())
            return targetSlot.IsFingerSlot();
        return itemSlot == targetSlot;
    }

    /// <summary>The slots the template lists (its legacy single slot when the list is empty).</summary>
    public static IReadOnlyList<EquipmentSlot> TemplateSlots(ItemTemplate template) =>
        template.EquipmentSlots.Count > 0 ? template.EquipmentSlots
        : template.EquipmentSlot != EquipmentSlot.None ? [template.EquipmentSlot]
        : [];

    /// <summary>
    /// The slots equipping an item of <paramref name="template"/> fills, with
    /// <paramref name="chosenSlot"/> the slot asked for (null: the item's own). An item that
    /// occupies all its slots fills them all; otherwise it goes in the chosen slot when it fits
    /// there (a one-handed weapon in either hand, a ring on any finger), else its only slot. Null,
    /// with <paramref name="refusal"/> saying why, when it can't be equipped there.
    /// </summary>
    public static List<EquipmentSlot>? TargetSlots(ItemTemplate template, EquipmentSlot? chosenSlot, out string? refusal)
    {
        refusal = null;
        var slots = TemplateSlots(template);
        if (slots.Count == 0)
        {
            refusal = "This item has no valid equipment slots.";
            return null;
        }

        // The old two-hand slot means "in hand": a one-handed item goes in its own slot
        if (chosenSlot == EquipmentSlot.TwoHand)
            chosenSlot = null;

        if (template.OccupiesAllSlots)
        {
            if (chosenSlot is { } c && !slots.Contains(c))
            {
                refusal = $"This item can't be equipped in the {c.GetDisplayName()} slot.";
                return null;
            }
            return [.. slots];
        }

        if (chosenSlot is not { } chosen)
        {
            if (slots.Count == 1)
                return [slots[0]];
            refusal = "A specific slot must be chosen for this item.";
            return null;
        }
        if (slots.Contains(chosen) || slots.Any(s => IsSlotCompatible(s, chosen)))
            return [chosen];
        refusal = $"This item can't be equipped in the {chosen.GetDisplayName()} slot.";
        return null;
    }
#pragma warning restore CS0618

    /// <summary>
    /// What putting on or taking off an item of <paramref name="template"/> in
    /// <paramref name="slots"/> takes in combat (Rocky 2026-12-03): drawing, stowing or swapping
    /// what's in hand, jewelry and skill chips are actions; other worn gear (armor, clothing,
    /// implants) can't be changed during combat.
    /// </summary>
    public static CombatEquipChange InCombat(ItemTemplate template, IEnumerable<EquipmentSlot> slots)
    {
        if (template.ItemType is ItemType.Jewelry or ItemType.SkillChip)
            return CombatEquipChange.Action;
        var list = slots.ToList();
        return list.Count > 0 && list.All(IsHandSlot) ? CombatEquipChange.Action : CombatEquipChange.NotInCombat;
    }
}
