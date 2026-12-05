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

    [TestMethod]
    public async System.Threading.Tasks.Task Fetch_EquippedItem_ComesWithItsItemSkillBonusThroughASave()
    {
        // A fetched character comes with its equipment and the skill definitions, on a page or in a
        // server-side service, and keeps them in the copy a save returns
        var character = NewCharacter();
        character.Name = "Agent NPC";
        character = await character.SaveAsync();
        var skill = character.Skills.First();
        var templateDal = Services!.GetRequiredService<Threa.Dal.IItemTemplateDal>();
        var itemDal = Services!.GetRequiredService<Threa.Dal.ICharacterItemDal>();
        var template = await templateDal.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Lucky charm", ItemType = ItemType.Miscellaneous, IsActive = true,
            EquipmentSlots = [EquipmentSlot.Neck],
            SkillBonuses = [new ItemSkillBonus { SkillName = skill.Name, BonusType = BonusType.FlatBonus, BonusValue = 2 }]
        });
        await itemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = character.Id,
            IsEquipped = true, EquippedSlot = EquipmentSlot.Neck, EquippedSlots = [EquipmentSlot.Neck]
        });
        var loaded = await Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(character.Id);
        Assert.AreEqual(2, loaded.GetSkillItemBonus(skill.Name));
        Assert.IsTrue(loaded.SkillDefinitions.Count > 0);

        loaded.Name = "Agent NPC, saved";
        var saved = await loaded.SaveAsync();

        Assert.AreEqual(2, saved.GetSkillItemBonus(skill.Name));
        Assert.AreEqual(loaded.SkillDefinitions.Count, saved.SkillDefinitions.Count);
    }

    [TestMethod]
    public async System.Threading.Tasks.Task Fetch_CancelEdit_KeepsSkillDefinitions()
    {
        // Undo snapshots leave the definitions out; cancelling an edit must not lose them
        var character = NewCharacter();
        character.Name = "Undo";
        character = await character.SaveAsync();
        var loaded = await Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(character.Id);
        var count = loaded.SkillDefinitions.Count;

        loaded.BeginEdit();
        loaded.Name = "Changed";
        loaded.CancelEdit();

        Assert.AreEqual("Undo", loaded.Name);
        Assert.AreEqual(count, loaded.SkillDefinitions.Count);
    }

    [TestMethod]
    public async System.Threading.Tasks.Task Fetch_UnreadableItemRow_LoadsWithoutItems()
    {
        var character = NewCharacter();
        character.Name = "Bad item";
        character = await character.SaveAsync();
        var itemDal = Services!.GetRequiredService<Threa.Dal.ICharacterItemDal>();
        var template = await Services!.GetRequiredService<Threa.Dal.IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Charm", ItemType = ItemType.Miscellaneous, IsActive = true, EquipmentSlots = [EquipmentSlot.Neck]
        });
        await itemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = character.Id,
            IsEquipped = true, EquippedSlot = EquipmentSlot.Neck, EquippedSlots = [EquipmentSlot.Neck]
        });
        using (var connection = Services!.GetRequiredService<Threa.Dal.Sqlite.SqliteDatabase>().Open())
        using (var command = connection.CreateCommand($"UPDATE CharacterItems SET Json = '{{not json' WHERE OwnerCharacterId = {character.Id}"))
            await command.ExecuteNonQueryAsync();

        var loaded = await Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(character.Id);

        Assert.AreEqual("Bad item", loaded.Name);
        Assert.IsNull(loaded.GetEquippedItems());
    }

    [TestMethod]
    public async System.Threading.Tasks.Task Resolve_FetchedCharacterUnlearnedSkill_LevelZeroFromItsDefinitions()
    {
        var character = NewCharacter();
        character.Name = "Untrained";
        character = await character.SaveAsync();
        var loaded = await Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(character.Id);
        var unlearned = loaded.SkillDefinitions.First(d => !string.IsNullOrWhiteSpace(d.PrimaryAttribute)
            && SkillLookup.Find(loaded, d.Id) == null);

        var resolved = SkillLookup.Resolve(loaded, unlearned.Name);

        Assert.IsNotNull(resolved);
        Assert.IsFalse(resolved.IsTrained);
        Assert.AreEqual(SkillLookup.GetUntrainedAbilityScore(loaded, unlearned.Name, unlearned.PrimaryAttribute), resolved.AbilityScore);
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
