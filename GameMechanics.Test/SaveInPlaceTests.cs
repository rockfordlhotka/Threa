using System.Linq;
using System.Threading.Tasks;
using Csla;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// The pages keep the character they fetched and save it again and again, often without taking
/// the object SaveAsync returns. That's only safe because a save updates the same instance
/// (AutoCloneOnUpdate off, as the app configures it): with a clone, the kept instance stays new
/// and dirty, and the next save inserts its new children again.
/// </summary>
[TestClass]
public class SaveInPlaceTests : TestBase
{
    [TestMethod]
    public async Task SaveTwice_KeepingTheOriginalInstance_NoDuplicateEffects()
    {
        var provider = InitServices();
        var portal = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var effects = provider.GetRequiredService<IChildDataPortal<EffectRecord>>();
        var character = portal.Create(42);
        character.Name = "Keeper";
        character = await character.SaveAsync();

        Assert.IsTrue(character.Effects.AddEffect(effects.CreateChild(EffectType.Wound, "Light", "LeftArm", null, null)), "Wound added");
        _ = await character.SaveAsync();
        Assert.IsTrue(character.Effects.AddEffect(effects.CreateChild(EffectType.Buff, "Hasted", null, null, null)), "Hasted added");
        Assert.AreEqual(2, character.Effects.Count, "in memory");
        _ = await character.SaveAsync();

        Assert.IsFalse(character.IsNew);
        Assert.IsFalse(character.IsDirty, "The kept instance is the saved one");
        var stored = await portal.FetchAsync(character.Id);
        CollectionAssert.AreEquivalent(new[] { "Light", "Hasted" }, stored.Effects.Select(e => e.Name).ToArray());
    }

    [TestMethod]
    public async Task Save_ReturnsTheSameInstance()
    {
        var provider = InitServices();
        var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.Name = "Same";

        var saved = await character.SaveAsync();

        Assert.AreSame(character, saved);
        Assert.IsTrue(saved.Id > 0);
    }
}
