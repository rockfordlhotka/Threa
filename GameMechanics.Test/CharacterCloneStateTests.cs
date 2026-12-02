using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// The data portal clones a character on every save, and the pages keep the saved copy. State
/// CharacterEdit keeps in plain fields (equipped-item and chip bonuses, the skill baseline, the
/// attributes' initial sum) has to come across with the clone.
/// </summary>
[TestClass]
public class CharacterCloneStateTests : TestBase
{
    private static CharacterItem Item(string name, ItemType type, params ItemSkillBonus[] bonuses) => new()
    {
        Id = Guid.NewGuid(),
        IsEquipped = true,
        EquippedSlot = EquipmentSlot.MainHand,
        Template = new ItemTemplate { Name = name, ItemType = type, SkillBonuses = [.. bonuses], IsActive = true }
    };

    private async Task<CharacterEdit> CharacterWithEquipmentAsync()
    {
        var provider = InitServices();
        var portal = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var character = portal.Create(42);
        character.Name = "Cloned";
        character = await character.SaveAsync();
        character = await portal.FetchAsync(character.Id);

        var skill = character.Skills.First().Name;
        character.SetEquippedItems([Item("Lucky charm", ItemType.Miscellaneous,
            new ItemSkillBonus { SkillName = skill, BonusType = BonusType.FlatBonus, BonusValue = 2 })]);
        return character;
    }

    [TestMethod]
    public async Task Clone_WithEquippedItems_KeepsEquipmentSkillBaselineAndInitialSum()
    {
        var character = await CharacterWithEquipmentAsync();
        var skill = character.Skills.First().Name;
        int bonus = character.GetSkillItemBonus(skill);
        var baseline = character.OriginalSkillLevels.ToDictionary(kv => kv.Key, kv => kv.Value);
        int initialSum = character.AttributeList.InitialSum;

        var clone = character.Clone();

        Assert.AreEqual(2, bonus);
        Assert.AreEqual(bonus, clone.GetSkillItemBonus(skill), "Item bonuses come across");
        Assert.AreEqual(1, clone.GetEquippedItems()!.Count);
        CollectionAssert.AreEquivalent(baseline.ToList(), clone.OriginalSkillLevels.ToList(), "The skill baseline comes across");
        Assert.IsTrue(initialSum > 0);
        Assert.AreEqual(initialSum, clone.AttributeList.InitialSum, "The attributes' initial sum comes across");
    }

    [TestMethod]
    public async Task SaveAsync_WithEquippedItems_ReturnedCopyKeepsEquipmentAndSkillBaseline()
    {
        var character = await CharacterWithEquipmentAsync();
        var skill = character.Skills.First().Name;
        character.Notes = "changed";

        var saved = await character.SaveAsync();

        Assert.AreNotSame(character, saved, "Saving clones");
        Assert.AreEqual(2, saved.GetSkillItemBonus(skill));
        Assert.AreEqual(character.OriginalSkillLevels.Count, saved.OriginalSkillLevels.Count);
        Assert.AreEqual(character.AttributeList.InitialSum, saved.AttributeList.InitialSum);
    }
}
