using System.Linq;
using System.Threading.Tasks;
using Csla;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// The standard skills as the Play page's skill tiles check them (StandardSkills.CheckContexts,
/// SkillCheckContext.ForAnyone): a learned skill as Use Skill has it (id, concentration), an
/// unlearned one at level 0 (attribute - 5, the SkillLookup untrained rule).
/// </summary>
[TestClass]
public class StandardSkillsTests : TestBase
{
    private async Task<CharacterEdit> FetchedCharacterAsync()
    {
        InitServices();
        var character = Services!.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.Name = "Standard";
        character.Fatigue.Value = 20;
        character.Vitality.Value = 20;
        character = await character.SaveAsync();
        return await Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(character.Id);
    }

    private static void Unlearn(CharacterEdit character, string name) =>
        character.Skills.Remove(character.Skills.First(s => s.Name == name));

    [TestMethod]
    public void All_Bearing_UsesSoc()
    {
        Assert.AreEqual("SOC", StandardSkills.All.Single(s => s.Name == "Bearing").PrimaryAttribute);
    }

    [TestMethod]
    public async Task All_SeededStandardDefinitions_SameNamesAndAttributes()
    {
        // The fallback list agrees with the skill definitions (data/standard-skills.tsv, the seeder)
        var loaded = await FetchedCharacterAsync();
        var definitions = loaded.SkillDefinitions
            .Where(d => d.Category == SkillCategory.Standard)
            .Select(d => (d.Name, d.PrimaryAttribute))
            .OrderBy(d => d.Name)
            .ToList();

        CollectionAssert.AreEqual(definitions, StandardSkills.All.OrderBy(s => s.Name).ToList());
    }

    [TestMethod]
    public async Task CheckContexts_UnlearnedBearing_LevelZeroOnSoc()
    {
        var loaded = await FetchedCharacterAsync();
        Unlearn(loaded, "Bearing");

        var bearing = StandardSkills.CheckContexts(loaded).Single(c => c.Name == "Bearing");

        Assert.AreEqual("SOC", bearing.PrimaryAttribute);
        Assert.AreEqual(SkillEdit.GetAttributeBase(loaded, "SOC") - 5, bearing.AbilityScore);
        Assert.AreEqual(SkillLookup.Resolve(loaded, "Bearing")!.AbilityScore, bearing.AbilityScore);
        Assert.AreEqual("", bearing.SkillId);
        Assert.IsFalse(bearing.IsChipSkill);
    }

    [TestMethod]
    public async Task CheckContexts_UnlearnedDodge_AttributesFromItsDefinition()
    {
        var loaded = await FetchedCharacterAsync();
        Unlearn(loaded, "Dodge");

        var dodge = StandardSkills.CheckContexts(loaded).Single(c => c.Name == "Dodge");

        Assert.AreEqual("DEX/ITT", dodge.PrimaryAttribute);
        Assert.AreEqual(SkillEdit.GetAttributeBase(loaded, "DEX/ITT") - 5, dodge.AbilityScore);
    }

    [TestMethod]
    public void CheckContexts_NoDefinitionsLoaded_LevelZeroOnTheListedAttribute()
    {
        InitServices();
        var character = Services!.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.Fatigue.Value = 20;
        character.Vitality.Value = 20;
        Unlearn(character, "Bearing");

        var bearing = StandardSkills.CheckContexts(character).Single(c => c.Name == "Bearing");

        Assert.AreEqual("SOC", bearing.PrimaryAttribute);
        Assert.AreEqual(SkillEdit.GetAttributeBase(character, "SOC") - 5, bearing.AbilityScore);
    }

    [TestMethod]
    public async Task CheckContexts_LearnedSkill_SameAsUseSkill()
    {
        InitServices();
        var skillDal = Services!.GetRequiredService<ISkillDal>();
        var reasoning = (await skillDal.GetSkillAsync("reasoning"))!;
        reasoning.PreUseConcentrationRounds = 2;
        reasoning.PostUseConcentrationRounds = 3;
        reasoning.PostUseInterruptionPenaltyRounds = 1;
        await skillDal.SaveSkillAsync(reasoning);
        var character = Services!.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.Name = "Thinker";
        character.Fatigue.Value = 20;
        character.Vitality.Value = 20;
        character = await character.SaveAsync();
        var loaded = await Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(character.Id);
        var skill = loaded.Skills.Single(s => s.Name == "Reasoning");

        var context = StandardSkills.CheckContexts(loaded).Single(c => c.Name == "Reasoning");

        Assert.AreEqual(SkillCheckContext.For(skill), context);
        Assert.AreEqual(skill.Id, context.SkillId);
        Assert.AreEqual(skill.AbilityScore, context.AbilityScore);
        Assert.AreEqual(2, context.PreUseConcentrationRounds);
        Assert.AreEqual(3, context.PostUseConcentrationRounds);
        Assert.AreEqual(1, context.PostUseInterruptionPenaltyRounds);
    }

    [TestMethod]
    public async Task CheckContexts_EveryStandardSkill_OneTileEach()
    {
        var loaded = await FetchedCharacterAsync();
        Unlearn(loaded, "Focus");

        var names = StandardSkills.CheckContexts(loaded).Select(c => c.Name).ToList();

        CollectionAssert.AreEqual(StandardSkills.All.Select(s => s.Name).ToList(), names);
    }
}
