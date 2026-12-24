using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Powers;
using GameMechanics.Reference;
using Microsoft.Extensions.DependencyInjection;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// The skill list's <see cref="SkillInfo.ManaSchools"/>, which the magic skill picker filters by.
/// </summary>
[TestClass]
public class SkillListTests : TestBase
{
    [TestInitialize]
    public void Init() => InitServices(seedData: false);

    private Task<SkillList> FetchAsync() =>
        Services!.GetRequiredService<IDataPortal<SkillList>>().FetchAsync();

    [TestMethod]
    public async Task ManaSchools_SpellWithManaCosts_ReturnsSchoolIds()
    {
        var skills = await FetchAsync();

        CollectionAssert.AreEqual(new[] { "fire" }, skills.Single(s => s.Id == "spell-burning-hands").ManaSchools.ToArray());
        CollectionAssert.AreEqual(new[] { PowerPools.AnySchoolId }, skills.Single(s => s.Id == "spell-wall").ManaSchools.ToArray());
    }

    [TestMethod]
    public async Task ManaSchools_SkillWithoutManaCost_IsEmpty()
    {
        var skills = await FetchAsync();

        Assert.IsFalse(skills.Single(s => s.Id == "fire-mana").ManaSchools.Any());
        Assert.IsTrue(skills.Where(s => s.Category == SkillCategory.Standard).All(s => s.ManaSchools.Count == 0));
    }
}
