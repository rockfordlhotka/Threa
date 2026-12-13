using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Items;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Rules that used to live only in Razor components: skill XP (<see cref="SkillAdvancement"/>),
/// containers and carrying (<see cref="ContainerRules"/>), and attribute values during and after
/// creation (<see cref="AttributeEdit"/>).
/// </summary>
[TestClass]
public class UiRulesInMechanicsTests : TestBase
{
    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddGameMechanics();
    }

    private CharacterEdit NewCharacter(int xp = 1000)
    {
        var character = InitServices().GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.Name = "Vex";
        character.XPBanked = xp;
        return character;
    }

    private async Task<SkillEdit> AddSkillAsync(CharacterEdit character, string name)
    {
        return await character.Skills.AddSkillAsync(
            name,
            Services!.GetRequiredService<IDataPortal<Reference.SkillList>>(),
            Services!.GetRequiredService<IChildDataPortal<SkillEdit>>());
    }

    // === Skill XP ===

    [TestMethod]
    public async Task NextLevelCost_UsesTheSkillsTrainedOrUntrainedDifficulty()
    {
        var character = NewCharacter();
        var swords = await AddSkillAsync(character, "Swords");

        Assert.AreNotEqual(0, swords.TrainedDifficulty, "Difficulty comes from the skill's definition");
        Assert.AreEqual(SkillCost.GetLevelUpCost(0, swords.TrainedDifficulty), SkillAdvancement.NextLevelCost(swords, trained: true));
        Assert.AreEqual(SkillCost.GetLevelUpCost(0, swords.UntrainedDifficulty), SkillAdvancement.NextLevelCost(swords, trained: false));
    }

    [TestMethod]
    public async Task Raise_InPlayAtTheUntrainedCost_SpendsTheCostAndRecordsIt()
    {
        var character = NewCharacter(xp: 100);
        var swords = await AddSkillAsync(character, "Swords");
        character.Activate();
        var cost = SkillAdvancement.NextLevelCost(swords, trained: false)!.Value;

        var refusal = SkillAdvancement.Raise(character, swords, trained: false);

        Assert.IsNull(refusal);
        Assert.AreEqual(1, swords.Level);
        Assert.AreEqual(cost, swords.XPSpent);
        Assert.AreEqual(100 - cost, character.XPBanked);
    }

    [TestMethod]
    public async Task Raise_UntrainedDuringCreation_Refused()
    {
        var character = NewCharacter(xp: 100);
        var swords = await AddSkillAsync(character, "Swords");

        StringAssert.Contains(SkillAdvancement.Raise(character, swords, trained: false), "trained cost");
        Assert.AreEqual(0, swords.Level);
        Assert.AreEqual(100, character.XPBanked);
    }

    [TestMethod]
    public async Task Raise_NotEnoughXp_RefusedAndNothingChanges()
    {
        var character = NewCharacter(xp: 0);
        var swords = await AddSkillAsync(character, "Swords");

        var refusal = SkillAdvancement.Raise(character, swords);

        StringAssert.Contains(refusal, "Not enough XP");
        Assert.AreEqual(0, swords.Level);
        Assert.AreEqual(0, character.XPBanked);
    }

    [TestMethod]
    public async Task Raise_AtMaxLevel_Refused()
    {
        var character = NewCharacter(xp: 100000);
        var swords = await AddSkillAsync(character, "Swords");
        swords.Level = GameRules.MaxSkillLevel;

        Assert.IsNull(SkillAdvancement.NextLevelCost(swords));
        StringAssert.Contains(SkillAdvancement.Raise(character, swords), "maximum level");
        Assert.AreEqual(GameRules.MaxSkillLevel, swords.Level);
    }

    [TestMethod]
    public async Task Lower_DuringCreation_RefundsThatLevelsCost()
    {
        var character = NewCharacter(xp: 1000);
        var swords = await AddSkillAsync(character, "Swords");
        Assert.IsNull(SkillAdvancement.Raise(character, swords));
        Assert.IsNull(SkillAdvancement.Raise(character, swords));

        var refusal = SkillAdvancement.Lower(character, swords);

        Assert.IsNull(refusal);
        Assert.AreEqual(1, swords.Level);
        Assert.AreEqual(SkillCost.GetLevelUpCost(0, swords.TrainedDifficulty), swords.XPSpent);
        Assert.AreEqual(1000 - swords.XPSpent, character.XPBanked);
    }

    [TestMethod]
    public void Lower_BelowTheLevelItWasLoadedWith_Refused()
    {
        var character = NewCharacter();
        var physicality = character.Skills.First(s => s.Name == "Physicality");
        var level = physicality.Level;

        StringAssert.Contains(SkillAdvancement.Lower(character, physicality), "below its original value");
        Assert.AreEqual(level, physicality.Level);
    }

    [TestMethod]
    public async Task Lower_ActiveCharacter_Refused()
    {
        var character = NewCharacter();
        var swords = await AddSkillAsync(character, "Swords");
        Assert.IsNull(SkillAdvancement.Raise(character, swords));
        character.Activate();

        StringAssert.Contains(SkillAdvancement.Lower(character, swords), "during character creation");
        Assert.AreEqual(1, swords.Level);
    }

    [TestMethod]
    public async Task Remove_AddedSkill_RefundsEverythingSpentOnIt()
    {
        var character = NewCharacter(xp: 1000);
        var swords = await AddSkillAsync(character, "Swords");
        character.Activate();
        Assert.IsNull(SkillAdvancement.Raise(character, swords, trained: false));
        Assert.IsNull(SkillAdvancement.Raise(character, swords));

        var refusal = SkillAdvancement.Remove(character, swords);

        Assert.IsNull(refusal);
        Assert.AreEqual(1000, character.XPBanked, "Both levels refunded at what was paid (one untrained, one trained)");
        Assert.IsFalse(character.Skills.Any(s => s.Name == "Swords"));
    }

    [TestMethod]
    public void Remove_SkillTheCharacterWasLoadedWith_Refused()
    {
        var character = NewCharacter();
        var physicality = character.Skills.First(s => s.Name == "Physicality");

        Assert.IsNotNull(SkillAdvancement.Remove(character, physicality));
        Assert.IsTrue(character.Skills.Contains(physicality));
    }

    [TestMethod]
    public async Task SkillDifficulty_SurvivesFetch()
    {
        var character = NewCharacter();
        var swords = await AddSkillAsync(character, "Swords");
        var trained = swords.TrainedDifficulty;
        character = await character.SaveAsync();

        var loaded = await Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(character.Id);

        Assert.AreEqual(trained, loaded.Skills.First(s => s.Name == "Swords").TrainedDifficulty);
    }

    [TestMethod]
    public async Task SkillDifficulty_StoredUnderAnOldId_FoundByName()
    {
        var character = NewCharacter();
        var swords = await AddSkillAsync(character, "Swords");
        var trained = swords.TrainedDifficulty;
        character = await character.SaveAsync();
        var dal = Services!.GetRequiredService<ICharacterDal>();
        var stored = await dal.GetCharacterAsync(character.Id);
        stored.Skills.First(s => s.Name == "Swords").Id = "retired-swords-id";
        await dal.SaveCharacterAsync(stored);

        var loaded = await Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(character.Id);

        Assert.AreEqual(trained, loaded.Skills.First(s => s.Name == "Swords").TrainedDifficulty);
    }

    [TestMethod]
    public async Task SetTemplateLevel_TemplateOnly_XpSpentIsTheTrainedCumulativeCost()
    {
        var character = NewCharacter();
        var swords = await AddSkillAsync(character, "Swords");

        Assert.IsNotNull(SkillAdvancement.SetTemplateLevel(character, swords, 3), "Not a template");
        Assert.AreEqual(0, swords.Level);

        character.IsNpc = true;
        character.IsTemplate = true;
        Assert.IsNull(SkillAdvancement.SetTemplateLevel(character, swords, 12));

        Assert.AreEqual(GameRules.MaxSkillLevel, swords.Level, "Clamped");
        Assert.AreEqual(SkillCost.GetCumulativeCost(GameRules.MaxSkillLevel, swords.TrainedDifficulty), swords.XPSpent);
    }

    // === Standard skills and skill levels ===

    [TestMethod]
    public async Task IsStandard_NewCharactersStandardSkillsYesOthersNo()
    {
        var character = NewCharacter();
        var swords = await AddSkillAsync(character, "Swords");
        var standard = character.Skills.First(s => s.Category == SkillCategory.Standard);

        Assert.IsTrue(SkillAdvancement.IsStandard(character, standard), standard.Name);
        Assert.IsFalse(SkillAdvancement.IsStandard(character, swords));
    }

    [TestMethod]
    public async Task IsStandard_FetchedSkillStoredWithTheWrongCategory_GoesByItsDefinition()
    {
        var character = NewCharacter();
        await AddSkillAsync(character, "Swords");
        character = await character.SaveAsync();
        var dal = Services!.GetRequiredService<ICharacterDal>();
        var stored = await dal.GetCharacterAsync(character.Id);
        stored.Skills.First(s => s.Name == "Swords").Category = SkillCategory.Standard;
        await dal.SaveCharacterAsync(stored);

        var loaded = await Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(character.Id);

        Assert.IsFalse(SkillAdvancement.IsStandard(loaded, loaded.Skills.First(s => s.Name == "Swords")));
    }

    [TestMethod]
    public async Task RemoveFromTemplate_OtherSkill_Removed()
    {
        var character = NewCharacter();
        character.IsNpc = true;
        character.IsTemplate = true;
        var swords = await AddSkillAsync(character, "Swords");

        Assert.IsNull(SkillAdvancement.RemoveFromTemplate(character, swords));
        Assert.IsFalse(character.Skills.Any(s => s.Name == "Swords"));
    }

    [TestMethod]
    public void RemoveFromTemplate_StandardSkill_Refused()
    {
        var character = NewCharacter();
        character.IsNpc = true;
        character.IsTemplate = true;
        var standard = character.Skills.First(s => s.Category == SkillCategory.Standard);

        Assert.AreEqual(SkillAdvancement.StandardSkillRefusal, SkillAdvancement.RemoveFromTemplate(character, standard));
        Assert.IsTrue(character.Skills.Contains(standard));
    }

    [TestMethod]
    public async Task RemoveFromTemplate_NotATemplate_Refused()
    {
        var character = NewCharacter();
        var swords = await AddSkillAsync(character, "Swords");

        Assert.IsNotNull(SkillAdvancement.RemoveFromTemplate(character, swords));
        Assert.IsTrue(character.Skills.Contains(swords));
    }

    [TestMethod]
    public void Remove_StandardSkill_RefusedAsStandard()
    {
        var character = NewCharacter();
        var standard = character.Skills.First(s => s.Category == SkillCategory.Standard);

        Assert.IsFalse(SkillAdvancement.CanRemove(character, standard));
        Assert.AreEqual(SkillAdvancement.StandardSkillRefusal, SkillAdvancement.Remove(character, standard));
    }

    [TestMethod]
    [DataRow(-1, false)]
    [DataRow(0, true)]
    [DataRow(14, true)]
    public async Task SkillLevel_NeverBelowZero(int level, bool valid)
    {
        var character = NewCharacter();
        var swords = await AddSkillAsync(character, "Swords");

        swords.Level = level;

        Assert.AreEqual(valid, swords.IsValid, swords.BrokenRulesCollection.ToString());
        Assert.AreEqual(valid, character.Skills.IsValid);
    }

    // === Attributes ===

    [TestMethod]
    [DataRow(0, false)]
    [DataRow(-3, false)]
    [DataRow(1, true)]
    public void AttributeBase_NpcTemplate_NeverBelowOne(int value, bool valid)
    {
        var character = NewCharacter();
        character.IsNpc = true;
        character.IsTemplate = true;
        var str = character.AttributeList.First(a => a.Name == "STR");

        str.BaseValue = value;

        Assert.AreEqual(valid, str.IsValid, str.BrokenRulesCollection.ToString());
        if (!valid)
            StringAssert.Contains(str.BrokenRulesCollection.ToString(), $"at least {GameRules.LowestAttributeBase}");
    }

    [TestMethod]
    public void AttributeBase_ZeroDuringCreation_OneMessageTheCreationRange()
    {
        var character = NewCharacter();
        var str = character.AttributeList.First(a => a.Name == "STR");

        str.BaseValue = 0;

        Assert.AreEqual(1, str.BrokenRulesCollection.ErrorCount, str.BrokenRulesCollection.ToString());
        StringAssert.Contains(str.BrokenRulesCollection.ToString(), $"between {GameRules.MinAttributeBase} and {GameRules.MaxAttributeBase}");

        character.IsNpc = true;
        Assert.AreEqual(1, str.BrokenRulesCollection.ErrorCount, "An NPC has the lowest-base rule instead");
        StringAssert.Contains(str.BrokenRulesCollection.ToString(), $"at least {GameRules.LowestAttributeBase}");
    }

    [TestMethod]
    public async Task AttributeBase_StoredBelowOne_LoadedCharacterStillSavesWithItsValues()
    {
        // Old spawned NPCs were stored with base 0 beside their real Value; the rule runs when a
        // base value changes, never on load, so nothing that saves them unedited is refused
        var character = NewCharacter();
        character.IsNpc = true;
        character = await character.SaveAsync();
        var dal = Services!.GetRequiredService<ICharacterDal>();
        var stored = await dal.GetCharacterAsync(character.Id);
        foreach (var attribute in stored.AttributeList)
        {
            attribute.Value = 11;
            attribute.BaseValue = 0;
        }
        await dal.SaveCharacterAsync(stored);
        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();

        var loaded = await portal.FetchAsync(character.Id);
        loaded.Name = "Guard 1";

        Assert.IsTrue(loaded.IsSavable, loaded.BrokenRulesCollection.ToString());
        loaded = await loaded.SaveAsync();
        var reloaded = await portal.FetchAsync(loaded.Id);
        Assert.IsTrue(reloaded.AttributeList.All(a => a.Value == 11), "Their values are kept");
    }

    [TestMethod]
    [DataRow(5, false)]
    [DataRow(6, true)]
    [DataRow(14, true)]
    [DataRow(15, false)]
    public void AttributeBase_DuringCreation_StaysWithinTheDiceRange(int value, bool valid)
    {
        var character = NewCharacter();
        var str = character.AttributeList.First(a => a.Name == "STR");

        str.BaseValue = value;

        Assert.AreEqual(valid, str.IsValid, str.BrokenRulesCollection.ToString());
    }

    [TestMethod]
    public void AttributeBase_NpcTemplate_CanGoBeyondTheCreationRange()
    {
        var character = NewCharacter();
        character.IsNpc = true;
        character.IsTemplate = true;
        var str = character.AttributeList.First(a => a.Name == "STR");

        str.BaseValue = 18;

        Assert.IsTrue(str.IsValid, str.BrokenRulesCollection.ToString());
    }

    [TestMethod]
    public void AttributeBase_OutOfRangeThenMadeAnNpc_RuleClears()
    {
        var character = NewCharacter();
        var str = character.AttributeList.First(a => a.Name == "STR");
        str.BaseValue = 18;
        Assert.IsFalse(str.IsValid);

        character.IsNpc = true;

        Assert.IsTrue(str.IsValid, "The creation range is for player characters");
        character.IsNpc = false;
        Assert.IsFalse(str.IsValid, "And comes back for a player character");
    }

    [TestMethod]
    public void AttributeBase_OutOfRangeThenActivated_RuleClears()
    {
        var character = NewCharacter();
        var str = character.AttributeList.First(a => a.Name == "STR");
        str.BaseValue = 18;
        Assert.IsFalse(str.IsValid);

        character.Activate();

        Assert.IsTrue(str.IsValid, "The creation range is over once the character is active");
    }

    [TestMethod]
    public void RerollAttributes_ActiveCharacterAndAGameMaster_Rerolls()
    {
        var character = NewCharacter();
        character.Activate();
        SignIn(1, Player.Roles.GameMaster);

        character.AttributeList.RerollAttributes(new DeterministicDiceRoller().SetDefaults(fudgeResult: 0));

        Assert.IsTrue(character.AttributeList.All(a => a.BaseValue == 10));
    }

    [TestMethod]
    public void AttributeBase_ActiveCharacterAndAGameMaster_CanChange()
    {
        var character = NewCharacter();
        var str = character.AttributeList.First(a => a.Name == "STR");
        character.Activate();
        SignIn(1, Player.Roles.GameMaster);

        Assert.IsTrue(str.IsBaseValueEditable);
        str.BaseValue = 17;

        Assert.AreEqual(17, str.BaseValue);
        Assert.IsTrue(str.IsValid, "The creation range is the player's, not the GM's");
    }

    [TestMethod]
    public void AttributeBase_ActiveCharacterAndItsPlayer_CantChange()
    {
        var character = NewCharacter();
        var str = character.AttributeList.First(a => a.Name == "STR");
        var before = str.BaseValue;
        character.Activate();
        SignIn(42, Player.Roles.Player);

        Assert.IsFalse(str.IsBaseValueEditable);
        Assert.ThrowsExactly<Csla.Security.SecurityException>(() => str.BaseValue = before + 1);
        Assert.ThrowsExactly<InvalidOperationException>(() => character.AttributeList.RerollAttributes(new RandomDiceRoller()));
        Assert.AreEqual(before, str.BaseValue);
    }

    // === Containers and carrying ===

    private static ItemTemplate Template(int id, decimal weight, decimal volume = 0, bool container = false,
        decimal? maxWeight = null, decimal? maxVolume = null, decimal reduction = 1m, string? allowed = null) => new()
    {
        Id = id, Name = $"T{id}", Weight = weight, Volume = volume,
        ItemType = container ? ItemType.Container : ItemType.Miscellaneous, IsContainer = container,
        ContainerMaxWeight = maxWeight, ContainerMaxVolume = maxVolume, ContainerWeightReduction = reduction,
        ContainerAllowedTypes = allowed
    };

    private static CharacterItem Item(int templateId, Guid? inside = null, int stack = 1) => new()
    {
        Id = Guid.NewGuid(), ItemTemplateId = templateId, ContainerItemId = inside, StackSize = stack
    };

    [TestMethod]
    public void CarriedWeight_ContainerReductionAppliesToWhatItHolds()
    {
        var templates = new Dictionary<int, ItemTemplate>
        {
            [1] = Template(1, weight: 2m, container: true, reduction: 0.1m),
            [2] = Template(2, weight: 10m),
        };
        var bag = Item(1);
        var items = new List<CharacterItem> { bag, Item(2, bag.Id, stack: 3), Item(2) };

        var carried = ContainerRules.CarriedWeight(items, id => templates.GetValueOrDefault(id));

        Assert.AreEqual(2m + 30m * 0.1m + 10m, carried);
    }

    [TestMethod]
    public void CarriedWeight_ItemInsideANonContainerOrUnknownTemplate_StillCounted()
    {
        var templates = new Dictionary<int, ItemTemplate>
        {
            [1] = Template(1, weight: 1m),          // no longer a container
            [2] = Template(2, weight: 10m),
        };
        var oldBag = Item(1);
        var unknown = Item(99);                  // template missing
        var items = new List<CharacterItem> { oldBag, unknown, Item(2, oldBag.Id), Item(2, unknown.Id) };

        var carried = ContainerRules.CarriedWeight(items, id => templates.GetValueOrDefault(id));

        Assert.AreEqual(1m + 0m + 10m + 10m, carried);
    }

    [TestMethod]
    public void CarryingCapacity_Character_IsEncumbranceMaxWeightForStr()
    {
        var character = NewCharacter();
        var str = character.GetEffectiveAttribute("STR");

        Assert.AreEqual((decimal)Actions.Encumbrance.CalculateMaxWeight(str), ContainerRules.CarryingCapacity(character));
    }

    private static Func<int, ItemTemplate?> Lookup(Dictionary<int, ItemTemplate> templates) =>
        id => templates.GetValueOrDefault(id);

    private static string Name(CharacterItem item) => $"item{item.ItemTemplateId}";

    [TestMethod]
    public void Load_TwoRocksInABag_ReportsWeightAndWarnsWhenOver()
    {
        var templates = new Dictionary<int, ItemTemplate>
        {
            [1] = Template(1, weight: 1m, volume: 1m, container: true, maxWeight: 10m, maxVolume: 5m),
            [2] = Template(2, weight: 4m, volume: 2m),
        };
        var bag = Item(1);
        var rock = Item(2);
        var items = new List<CharacterItem> { bag, Item(2, bag.Id, stack: 2), rock };

        var load = ContainerRules.Load(bag, items, Lookup(templates));

        Assert.AreEqual(8m, load.CurrentWeight);
        Assert.AreEqual(80m, load.WeightPercent);
        Assert.IsFalse(load.IsOverCapacity);
        StringAssert.Contains(ContainerRules.CapacityWarning(rock, bag, items, Lookup(templates), Name), "weight (12/10 lbs)");
        Assert.IsNull(ContainerRules.CapacityWarning(rock, Item(1), [rock], Lookup(templates), Name));
    }

    [TestMethod]
    public void Load_BagInsideABackpack_CountsWhatTheBagHolds()
    {
        var templates = new Dictionary<int, ItemTemplate>
        {
            [1] = Template(1, weight: 2m, volume: 3m, container: true, maxWeight: 30m),  // backpack
            [2] = Template(2, weight: 1m, volume: 1m, container: true),                  // pouch
            [3] = Template(3, weight: 5m, volume: 1m),
        };
        var backpack = Item(1);
        var pouch = Item(2, backpack.Id);
        var items = new List<CharacterItem> { backpack, pouch, Item(3, pouch.Id, stack: 2) };

        var load = ContainerRules.Load(backpack, items, Lookup(templates));

        Assert.AreEqual(1m + 10m, load.CurrentWeight, "The pouch and what's in it");
        Assert.AreEqual(1m, load.CurrentVolume, "A bag inside takes its own size");
    }

    [TestMethod]
    public void Load_BagOfHoldingInsideABackpack_ReductionAppliesAtEachLevel()
    {
        var templates = new Dictionary<int, ItemTemplate>
        {
            [1] = Template(1, weight: 2m, container: true),                    // backpack
            [2] = Template(2, weight: 15m, container: true, reduction: 0m),    // bag of holding: contents weigh nothing
            [3] = Template(3, weight: 1m, container: true),                    // sack inside the bag of holding
            [4] = Template(4, weight: 50m),
        };
        var backpack = Item(1);
        var holding = Item(2, backpack.Id);
        var sack = Item(3, holding.Id);
        var items = new List<CharacterItem> { backpack, holding, sack, Item(4, sack.Id), Item(4, holding.Id) };

        Assert.AreEqual(15m, ContainerRules.Load(backpack, items, Lookup(templates)).CurrentWeight);
        Assert.AreEqual(2m + 15m, ContainerRules.CarriedWeight(items, Lookup(templates)));
        Assert.AreEqual(51m, ContainerRules.WeightWithContents(sack, items, Lookup(templates)), "The sack itself isn't magic");
    }

    [TestMethod]
    public void CapacityWarning_IntoAPouchInAFullBackpack_WarnsForTheBackpackToo()
    {
        var templates = new Dictionary<int, ItemTemplate>
        {
            [1] = Template(1, weight: 2m, container: true, maxWeight: 20m),   // backpack
            [2] = Template(2, weight: 1m, container: true, maxWeight: 10m),   // pouch
            [3] = Template(3, weight: 8m),
        };
        var backpack = Item(1);
        var pouch = Item(2, backpack.Id);
        var anvil = Item(3);
        var items = new List<CharacterItem> { backpack, pouch, Item(3, backpack.Id, stack: 2), anvil };

        var warning = ContainerRules.CapacityWarning(anvil, pouch, items, Lookup(templates), Name);

        Assert.IsNotNull(warning);
        StringAssert.Contains(warning, "item1's weight (25/20 lbs)", "The backpack holds 16 + the pouch (1) + the anvil (8)");
        Assert.IsFalse(warning.Contains("item2's"), "The pouch itself has room");
    }

    [TestMethod]
    public void AllContents_BagsInsideBags_EverythingDeepestFirst()
    {
        var backpack = Item(1);
        var pouch = Item(1, backpack.Id);
        var coin = Item(2, pouch.Id);
        var rope = Item(2, backpack.Id);
        var outside = Item(2);
        var items = new List<CharacterItem> { backpack, pouch, coin, rope, outside };

        var contents = ContainerRules.AllContents(backpack, items);

        CollectionAssert.AreEquivalent(new[] { pouch, coin, rope }, contents.ToList());
        Assert.IsTrue(contents.ToList().IndexOf(coin) < contents.ToList().IndexOf(pouch), "What a bag holds comes before the bag");
    }

    [TestMethod]
    public void WeightWithContents_TwentyFiveBagsDeep_CountsTheInnermost()
    {
        var templates = new Dictionary<int, ItemTemplate>
        {
            [1] = Template(1, weight: 0m, container: true),
            [2] = Template(2, weight: 7m),
        };
        var outer = Item(1);
        var items = new List<CharacterItem> { outer };
        var parent = outer;
        for (int i = 0; i < 24; i++)
        {
            var bag = Item(1, parent.Id);
            items.Add(bag);
            parent = bag;
        }
        items.Add(Item(2, parent.Id));

        Assert.AreEqual(7m, ContainerRules.WeightWithContents(outer, items, Lookup(templates)));
    }

    [TestMethod]
    public void Destinations_SkipsItselfWhatItHoldsAndAmmoContainers()
    {
        var templates = new Dictionary<int, ItemTemplate>
        {
            [1] = Template(1, weight: 2m, container: true),
            [2] = new ItemTemplate { Id = 2, ItemType = ItemType.AmmoContainer, IsContainer = true },
        };
        var backpack = Item(1);
        var pouch = Item(1, backpack.Id);
        var sack = Item(1);
        var magazine = Item(2);
        var items = new List<CharacterItem> { backpack, pouch, sack, magazine };

        var destinations = ContainerRules.Destinations(backpack, items, Lookup(templates));

        CollectionAssert.AreEquivalent(new[] { sack }, destinations.ToList(),
            "Not itself, not the pouch inside it, not the magazine (rounds go in by reloading)");
        CollectionAssert.AreEquivalent(new[] { sack }, ContainerRules.Destinations(pouch, items, Lookup(templates)).ToList(),
            "Not the backpack it's already in");
        CollectionAssert.AreEqual(new[] { backpack }, ContainerRules.ContainersAbove(pouch, items).ToList());
    }

    [TestMethod]
    public void TypeWarning_ItemOfAnotherType_Warns()
    {
        var quiver = Template(1, weight: 1m, container: true, allowed: "Ammunition");

        Assert.IsNotNull(ContainerRules.TypeWarning(quiver, Template(2, weight: 1m)));
        Assert.IsNull(ContainerRules.TypeWarning(quiver, new ItemTemplate { ItemType = ItemType.Ammunition }));
        Assert.IsNull(ContainerRules.TypeWarning(Template(3, weight: 1m, container: true), Template(2, weight: 1m)));
    }

    private async Task<(ItemManagementService Service, ICharacterItemDal Items, CharacterEdit Character)> SavedCharacterAsync()
    {
        var character = await NewCharacter().SaveAsync();
        return (Services!.GetRequiredService<ItemManagementService>(), Services!.GetRequiredService<ICharacterItemDal>(), character);
    }

    private async Task<CharacterItem> GiveAsync(ICharacterItemDal items, int ownerId, ItemTemplate template)
    {
        template.Id = 0;
        template.IsActive = true;
        template = await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(template);
        return await items.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = template.Id, OwnerCharacterId = ownerId, StackSize = 1
        });
    }

    [TestMethod]
    public async Task MoveToContainerAsync_LoadedMagazineIntoABackpack_StoredWithItsRounds()
    {
        var (service, items, c) = await SavedCharacterAsync();
        var backpack = await GiveAsync(items, c.Id, Template(0, 2m, container: true));
        var magazine = await GiveAsync(items, c.Id, new ItemTemplate
        {
            Name = "Magazine", ItemType = ItemType.AmmoContainer, IsContainer = true, Weight = 0.5m
        });
        magazine.CustomProperties = Combat.AmmoContainerState.MergeIntoCustomProperties(
            magazine.CustomProperties, new Combat.AmmoContainerState { LoadedAmmo = 30, MaxCapacity = 30, AmmoType = "9mm" });
        await items.UpdateItemAsync(magazine);

        var result = await service.MoveToContainerAsync(c, magazine.Id, backpack.Id);

        Assert.IsTrue(result.Success, result.ErrorMessage);
        var stored = await items.GetItemAsync(magazine.Id);
        Assert.AreEqual(backpack.Id, stored.ContainerItemId);
        Assert.AreEqual(30, Combat.AmmoContainerState.FromJson(stored.CustomProperties).LoadedAmmo,
            "A magazine's rounds are a count on the magazine, not items inside it, so it isn't a container holding anything");
    }

    [TestMethod]
    public async Task MoveToContainerAsync_IntoABagInsideABagInsideABag_Stored()
    {
        var (service, items, c) = await SavedCharacterAsync();
        var backpack = await GiveAsync(items, c.Id, Template(0, 2m, container: true));
        var bag = await GiveAsync(items, c.Id, Template(0, 1m, container: true));
        var pouch = await GiveAsync(items, c.Id, Template(0, 0.5m, container: true));
        var coin = await GiveAsync(items, c.Id, Template(0, 0.1m));
        Assert.IsTrue((await service.MoveToContainerAsync(c, bag.Id, backpack.Id)).Success);
        Assert.IsTrue((await service.MoveToContainerAsync(c, pouch.Id, bag.Id)).Success);

        var result = await service.MoveToContainerAsync(c, coin.Id, pouch.Id);

        Assert.IsTrue(result.Success, result.ErrorMessage);
        Assert.AreEqual(pouch.Id, (await items.GetItemAsync(coin.Id)).ContainerItemId);
    }

    [TestMethod]
    public async Task MoveToContainerAsync_BagThatHoldsSomethingIntoABackpack_Stored()
    {
        var (service, items, c) = await SavedCharacterAsync();
        var backpack = await GiveAsync(items, c.Id, Template(0, 2m, container: true));
        var pouch = await GiveAsync(items, c.Id, Template(0, 1m, container: true));
        var coin = await GiveAsync(items, c.Id, Template(0, 0.1m));
        Assert.IsTrue((await service.MoveToContainerAsync(c, coin.Id, pouch.Id)).Success);

        var result = await service.MoveToContainerAsync(c, pouch.Id, backpack.Id);

        Assert.IsTrue(result.Success, result.ErrorMessage);
        Assert.AreEqual(backpack.Id, (await items.GetItemAsync(pouch.Id)).ContainerItemId);
        Assert.AreEqual(pouch.Id, (await items.GetItemAsync(coin.Id)).ContainerItemId, "What it holds goes with it");
    }

    [TestMethod]
    public async Task MoveToContainerAsync_BackpackIntoThePouchItHolds_Refused()
    {
        var (service, items, c) = await SavedCharacterAsync();
        var backpack = await GiveAsync(items, c.Id, Template(0, 2m, container: true));
        var bag = await GiveAsync(items, c.Id, Template(0, 1m, container: true));
        var pouch = await GiveAsync(items, c.Id, Template(0, 0.5m, container: true));
        Assert.IsTrue((await service.MoveToContainerAsync(c, bag.Id, backpack.Id)).Success);
        Assert.IsTrue((await service.MoveToContainerAsync(c, pouch.Id, bag.Id)).Success);

        var result = await service.MoveToContainerAsync(c, backpack.Id, pouch.Id);

        Assert.IsFalse(result.Success, "A loop two levels down");
        StringAssert.Contains(result.ErrorMessage, "inside itself or something it holds");
    }
}
