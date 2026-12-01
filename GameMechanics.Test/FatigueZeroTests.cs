using Csla;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GameMechanics.Test;

/// <summary>
/// When FAT drops to 0 or below, the excess FAT damage spills into VIT plus 2 VIT.
/// If FAT is already 0, further FAT damage does nothing.
/// </summary>
[TestClass]
public class FatigueZeroTests : TestBase
{
    private CharacterEdit CreateCharacter(int fat, int pendingFatDamage)
    {
        var provider = InitServices();
        var dp = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var c = dp.Create(42);
        // VIT below 5 turns off natural FAT recovery, so only the pending damage moves FAT
        c.Vitality.Value = 4;
        c.Vitality.PendingDamage = 0;
        c.Fatigue.Value = fat;
        c.Fatigue.PendingHealing = 0;
        c.Fatigue.PendingDamage = pendingFatDamage;
        return c;
    }

    [TestMethod]
    [DataRow(1, 1, 2, DisplayName = "FAT 1, 1 damage: exactly 0, no excess -> 2 VIT")]
    [DataRow(2, 3, 3, DisplayName = "FAT 2, 3 damage: 1 excess (still pending) + 2 VIT")]
    [DataRow(3, 5, 4, DisplayName = "FAT 3, 5 damage: 2 excess + 2 VIT")]
    [DataRow(1, 6, 7, DisplayName = "FAT 1, 6 damage: 5 excess + 2 VIT")]
    public void EndOfRound_FatDropsToZeroOrBelow_ExcessPlusTwoToVitality(int fat, int damage, int expectedVitDamage)
    {
        var c = CreateCharacter(fat, damage);

        c.Fatigue.EndOfRound();

        Assert.AreEqual(0, c.Fatigue.Value);
        Assert.AreEqual(0, c.Fatigue.PendingDamage, "The rest of the FAT damage went to VIT");
        Assert.AreEqual(expectedVitDamage, c.Vitality.PendingDamage);
    }

    [TestMethod]
    public void EndOfRound_FatAlreadyZero_FurtherFatDamageDoesNothing()
    {
        var c = CreateCharacter(fat: 0, pendingFatDamage: 4);

        c.Fatigue.EndOfRound();

        Assert.AreEqual(0, c.Fatigue.Value);
        Assert.AreEqual(0, c.Fatigue.PendingDamage);
        Assert.AreEqual(0, c.Vitality.PendingDamage, "No VIT damage when FAT was already 0");
    }

    [TestMethod]
    public void EndOfRound_FatStaysAboveZero_NoVitalityDamage()
    {
        var c = CreateCharacter(fat: 6, pendingFatDamage: 4);

        c.Fatigue.EndOfRound();

        Assert.AreEqual(4, c.Fatigue.Value, "Half the pending damage (2) applies this round");
        Assert.AreEqual(2, c.Fatigue.PendingDamage);
        Assert.AreEqual(0, c.Vitality.PendingDamage);
    }

    [TestMethod]
    public void EndOfRound_CrossesThenTakesMoreAtZero_TwoVitalityOnlyOnce()
    {
        var c = CreateCharacter(fat: 1, pendingFatDamage: 1);
        c.Fatigue.EndOfRound();
        Assert.AreEqual(2, c.Vitality.PendingDamage);

        c.Fatigue.PendingDamage = 3;
        c.Fatigue.EndOfRound();

        Assert.AreEqual(0, c.Fatigue.Value);
        Assert.AreEqual(2, c.Vitality.PendingDamage, "Already at 0: no further VIT damage");
    }
}
