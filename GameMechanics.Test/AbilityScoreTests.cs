using System;
using System.Linq;
using Csla;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// One ability score (ActionAbilityScore): the skill AS includes equipped items' skill bonuses and
/// effects once; an action adds boost and a flat -1 once the character has acted this round.
/// </summary>
[TestClass]
public class AbilityScoreTests : TestBase
{
    private CharacterEdit NewCharacter()
    {
        InitServices();
        var character = Services!.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.Fatigue.Value = 20;
        character.Vitality.Value = 20;
        return character;
    }

    private static CharacterItem ItemWithSkillBonus(string skillName, int bonus) => new()
    {
        Id = Guid.NewGuid(),
        IsEquipped = true,
        EquippedSlot = EquipmentSlot.MainHand,
        Template = new ItemTemplate
        {
            Name = "Training blade", ItemType = ItemType.Weapon, IsActive = true,
            SkillBonuses = [new ItemSkillBonus { SkillName = skillName, BonusType = BonusType.FlatBonus, BonusValue = bonus }]
        }
    };

    [TestMethod]
    public void SkillAS_EquippedItemSkillBonus_Included()
    {
        var character = NewCharacter();
        var skill = character.Skills.First();
        int without = skill.AbilityScore;

        character.SetEquippedItems([ItemWithSkillBonus(skill.Name, 2)]);

        Assert.AreEqual(without + 2, skill.AbilityScore);
    }

    [TestMethod]
    public void SkillAS_ItemBonusForAnotherSkill_NotIncluded()
    {
        var character = NewCharacter();
        var skill = character.Skills.First();
        int without = skill.AbilityScore;

        character.SetEquippedItems([ItemWithSkillBonus("Some Other Skill", 2)]);

        Assert.AreEqual(without, skill.AbilityScore);
    }

    [TestMethod]
    public void UntrainedSkillAS_EquippedItemSkillBonus_Included()
    {
        var character = NewCharacter();
        int without = SkillLookup.GetAbilityScore(character, "Lockpicking", "DEX", 0);

        character.SetEquippedItems([ItemWithSkillBonus("Lockpicking", 3)]);

        Assert.AreEqual(without + 3, SkillLookup.GetAbilityScore(character, "Lockpicking", "DEX", 0));
    }

    [DataTestMethod]
    [DataRow(0, 0)]   // the round's first action
    [DataRow(1, -1)]  // second
    [DataRow(3, -1)]  // fourth: not cumulative
    public void MultipleActionPenalty_ActionsAlreadyTaken_FlatMinusOne(int actionsTaken, int expected)
    {
        var character = NewCharacter();
        character.ActionPoints.ActionsTakenThisRound = actionsTaken;

        Assert.AreEqual(expected, ActionAbilityScore.MultipleActionPenalty(character));
    }

    [TestMethod]
    public void ForAttribute_HealthyCharacter_AttributeMinusFive()
    {
        var character = NewCharacter();

        Assert.AreEqual(character.GetEffectiveAttribute("STR") - 5, ActionAbilityScore.ForAttribute(character, "STR"));
    }

    [TestMethod]
    public void ForAttribute_LowFatigue_PenaltyApplies()
    {
        var character = NewCharacter();
        int healthy = ActionAbilityScore.ForAttribute(character, "STR");

        character.Fatigue.Value = 1; // FAT 1: attribute -4

        Assert.AreEqual(healthy - 4, ActionAbilityScore.ForAttribute(character, "STR"));
    }
}
