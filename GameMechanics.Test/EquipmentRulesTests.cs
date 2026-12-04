using System.Collections.Generic;
using System.Linq;
using GameMechanics.Items;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>Which slots an item goes in and what changing it takes in combat (<see cref="EquipmentRules"/>).</summary>
[TestClass]
public class EquipmentRulesTests
{
    private static ItemTemplate Template(ItemType type, bool occupiesAll, params EquipmentSlot[] slots) =>
        new() { Name = "Item", ItemType = type, EquipmentSlots = [.. slots], OccupiesAllSlots = occupiesAll };

    [TestMethod]
    [DataRow(EquipmentSlot.MainHand, EquipmentSlot.OffHand, EquipmentSlot.OffHand, DisplayName = "One-handed weapon: either hand")]
    [DataRow(EquipmentSlot.MainHand, null, EquipmentSlot.MainHand, DisplayName = "No slot asked: its own")]
    [DataRow(EquipmentSlot.FingerLeft1, EquipmentSlot.FingerRight3, EquipmentSlot.FingerRight3, DisplayName = "Ring: any finger")]
    [DataRow(EquipmentSlot.MainHand, EquipmentSlot.TwoHand, EquipmentSlot.MainHand, DisplayName = "Old two-hand slot: in hand")]
    public void TargetSlots_SingleSlotItem_GoesWhereItFits(EquipmentSlot own, EquipmentSlot? chosen, EquipmentSlot expected)
    {
        var slots = EquipmentRules.TargetSlots(Template(ItemType.Weapon, false, own), chosen, out var refusal);

        Assert.IsNull(refusal);
        CollectionAssert.AreEqual(new[] { expected }, slots);
    }

    [TestMethod]
    public void TargetSlots_ArmorInTheWrongSlot_Refused()
    {
        var slots = EquipmentRules.TargetSlots(Template(ItemType.Armor, false, EquipmentSlot.Chest), EquipmentSlot.Legs, out var refusal);

        Assert.IsNull(slots);
        StringAssert.Contains(refusal, "can't be equipped");
    }

    [TestMethod]
    public void TargetSlots_OccupiesAllSlots_FillsThemAll()
    {
        var boots = Template(ItemType.Armor, true, EquipmentSlot.FootLeft, EquipmentSlot.FootRight);

        CollectionAssert.AreEquivalent(new[] { EquipmentSlot.FootLeft, EquipmentSlot.FootRight },
            EquipmentRules.TargetSlots(boots, EquipmentSlot.FootRight, out _));
        Assert.IsNull(EquipmentRules.TargetSlots(boots, EquipmentSlot.Chest, out _));
    }

    [TestMethod]
    public void TargetSlots_ChooseableItemWithoutAChoice_Refused()
    {
        var bracer = Template(ItemType.Armor, false, EquipmentSlot.WristLeft, EquipmentSlot.WristRight);

        Assert.IsNull(EquipmentRules.TargetSlots(bracer, null, out var refusal));
        StringAssert.Contains(refusal, "must be chosen");
        CollectionAssert.AreEqual(new[] { EquipmentSlot.WristRight }, EquipmentRules.TargetSlots(bracer, EquipmentSlot.WristRight, out _));
    }

    [TestMethod]
    [DataRow(ItemType.Weapon, EquipmentSlot.MainHand, CombatEquipChange.Action, DisplayName = "Weapon in hand")]
    [DataRow(ItemType.Shield, EquipmentSlot.OffHand, CombatEquipChange.Action, DisplayName = "Shield")]
    [DataRow(ItemType.Jewelry, EquipmentSlot.Neck, CombatEquipChange.Action, DisplayName = "Jewelry")]
    [DataRow(ItemType.SkillChip, EquipmentSlot.None, CombatEquipChange.Action, DisplayName = "Skill chip")]
    [DataRow(ItemType.Armor, EquipmentSlot.Chest, CombatEquipChange.NotInCombat, DisplayName = "Armor")]
    [DataRow(ItemType.Clothing, EquipmentSlot.HandLeft, CombatEquipChange.NotInCombat, DisplayName = "Gloves (worn on a hand, not held)")]
    [DataRow(ItemType.Implant, EquipmentSlot.ImplantNeural, CombatEquipChange.NotInCombat, DisplayName = "Implant")]
    public void InCombat_ByItem(ItemType type, EquipmentSlot slot, CombatEquipChange expected)
    {
        IEnumerable<EquipmentSlot> slots = slot == EquipmentSlot.None ? [] : [slot];

        Assert.AreEqual(expected, EquipmentRules.InCombat(Template(type, false, slots.ToArray()), slots));
    }

    [TestMethod]
    public void InCombat_TwoHandedWeapon_IsAnAction()
    {
        var greatsword = Template(ItemType.Weapon, true, EquipmentSlot.MainHand, EquipmentSlot.OffHand);

        Assert.AreEqual(CombatEquipChange.Action, EquipmentRules.InCombat(greatsword, greatsword.EquipmentSlots));
    }
}
