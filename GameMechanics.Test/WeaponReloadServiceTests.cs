using System.Linq;
using GameMechanics.Combat;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GameMechanics.Test;

/// <summary>
/// The reload and unload plans the Play page's Reload and Unload and an NPC agent's reload and
/// unload share (<see cref="WeaponReloadService"/>).
/// </summary>
[TestClass]
public class WeaponReloadServiceTests
{
    private static RangedWeaponInfo Weapon(int loaded, int capacity = 15, string reloadType = "Magazine", bool loose = false) => new()
    {
        Name = "Pistol",
        AcceptedAmmoType = "9mm",
        LoadedAmmo = loaded,
        Capacity = capacity,
        ReloadType = reloadType,
        AcceptsLooseAmmo = loose
    };

    private static AmmoSourceInfo Magazine(int rounds, string type = "9mm") =>
        new() { Name = "Magazine", AmmoType = type, CurrentAmmo = rounds, Capacity = 15 };

    private static AmmoSourceInfo Loose(int rounds) =>
        new() { Name = "Rounds", AmmoType = "9mm", CurrentAmmo = rounds, IsLooseAmmo = true };

    [TestMethod]
    [DataRow(3, 15, false, 12, false, 0, DisplayName = "Magazine: fills the weapon at once")]
    [DataRow(10, 3, false, 3, false, 0, DisplayName = "Magazine with fewer rounds than fit")]
    [DataRow(1, 20, true, 14, true, 5, DisplayName = "Loose rounds: concentration, 3 per round")]
    [DataRow(14, 20, true, 1, false, 0, DisplayName = "One loose round: immediate")]
    [DataRow(15, 20, true, 0, false, 0, DisplayName = "Full weapon: nothing to load")]
    public void PlanReload_Source_LoadsWhatFits(int loaded, int sourceRounds, bool loose, int expectedRounds,
        bool expectConcentration, int expectedConcentrationRounds)
    {
        var plan = WeaponReloadService.PlanReload(Weapon(loaded, loose: loose), loose ? Loose(sourceRounds) : Magazine(sourceRounds));

        Assert.AreEqual(expectedRounds, plan.Rounds);
        Assert.AreEqual(expectConcentration, plan.NeedsConcentration);
        Assert.AreEqual(expectedConcentrationRounds, plan.ConcentrationRounds);
    }

    [TestMethod]
    [DataRow(null, 7, true, 3, DisplayName = "All rounds")]
    [DataRow(1, 1, false, 0, DisplayName = "One round: immediate")]
    [DataRow(20, 7, true, 3, DisplayName = "No more than are loaded")]
    public void PlanUnload_Rounds_TakesOutWhatIsLoaded(int? rounds, int expectedRounds, bool expectConcentration, int expectedConcentrationRounds)
    {
        var plan = WeaponReloadService.PlanUnload(Weapon(7), rounds);

        Assert.AreEqual(expectedRounds, plan.Rounds);
        Assert.AreEqual(expectConcentration, plan.NeedsConcentration);
        Assert.AreEqual(expectedConcentrationRounds, plan.ConcentrationRounds);
    }

    [TestMethod]
    public void CompatibleSources_MagazineFedWeapon_TakesMagazinesOfItsTypeWithRounds()
    {
        var full = Magazine(15);
        var sources = new[] { full, Magazine(0), Magazine(15, "5.56mm"), Loose(30) };

        CollectionAssert.AreEqual(new[] { full }, WeaponReloadService.CompatibleSources(Weapon(0), sources).ToArray());
    }

    [TestMethod]
    public void CompatibleSources_LooseRoundWeapon_TakesLooseRoundsNotMagazines()
    {
        var rounds = Loose(30);
        var sources = new[] { Magazine(15), rounds };

        CollectionAssert.AreEqual(new[] { rounds },
            WeaponReloadService.CompatibleSources(Weapon(0, 6, "SingleRound", loose: true), sources).ToArray());
    }

    [TestMethod]
    [DataRow("Quiver", "SingleRound", true)]
    [DataRow("Clip", "SingleRound", true)]
    [DataRow("Speedloader", "Cylinder", true)]
    [DataRow("Speedloader", "SingleRound", false)]
    [DataRow("Magazine", "SingleRound", false)]
    public void CompatibleSources_LooseRoundWeapon_TakesRoundsFromWhatFeedsIt(string containerType, string reloadType, bool fits)
    {
        var source = Magazine(10);
        source.ContainerType = containerType;

        Assert.AreEqual(fits, WeaponReloadService.CompatibleSources(Weapon(0, 1, reloadType, loose: true), [source]).Any());
    }
}
