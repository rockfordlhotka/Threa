using Csla;
using GameMechanics.Combat;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GameMechanics.Test;

/// <summary>
/// The fixed numbers in GameRules and the rules decided with Rocky (2026-12-02): SV 6 rolls 1d6+1d8,
/// and the low-pool attribute penalties. There is no turn (2026-12-13).
/// </summary>
[TestClass]
public class GameRulesTests : TestBase
{
    [TestMethod]
    public void Time_RoundsMinutesHoursDaysWeeks()
    {
        Assert.AreEqual(3, GameRules.SecondsPerRound);
        Assert.AreEqual(60, GameRules.SecondsPerMinute);
        Assert.AreEqual(3600, GameRules.SecondsPerHour);
        Assert.AreEqual(86400, GameRules.SecondsPerDay);
        Assert.AreEqual(604800, GameRules.SecondsPerWeek);
    }

    [TestMethod]
    public void DamageTables_SvSix_Is1d6Plus1d8()
    {
        var spec = DamageTables.GetDiceForSV(6);

        Assert.AreEqual("1d6+1d8", spec.Description);
    }

    [TestMethod]
    public void RollDamage_SvSix_RollsAD6AndAD8()
    {
        // The d6 comes up 4 and the d8 comes up 7
        var dice = new DeterministicDiceRoller().QueueDiceRolls(4, 7);

        var result = DamageTables.RollDamage(dice, 6);

        Assert.AreEqual(11, result.RawRoll);
        Assert.AreEqual("1d6+1d8", result.DiceSpec.Description);
    }

    [DataTestMethod]
    [DataRow(2, "1d6")]
    [DataRow(7, "2d8")]
    [DataRow(12, "4d10")]
    public void DamageTables_OtherRows_Unchanged(int sv, string dice)
    {
        Assert.AreEqual(dice, DamageTables.GetDiceForSV(sv).Description);
    }

    [DataTestMethod]
    [DataRow(20, 20, 0)]   // healthy
    [DataRow(5, 20, -1)]   // FAT 4-5
    [DataRow(3, 20, -2)]   // FAT 2-3
    [DataRow(1, 20, -4)]   // FAT 1
    [DataRow(20, 5, -4)]   // VIT 4-5
    [DataRow(20, 3, -6)]   // VIT below 4
    [DataRow(5, 5, -5)]    // both scales add up
    public void GetAttributeBase_LowPools_GradedPenalties(int fatigue, int vitality, int expectedPenalty)
    {
        InitServices();
        var character = Services!.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.Fatigue.Value = 20;
        character.Vitality.Value = 20;
        var healthy = SkillEdit.GetAttributeBase(character, "STR");

        character.Fatigue.Value = fatigue;
        character.Vitality.Value = vitality;

        Assert.AreEqual(healthy + expectedPenalty, SkillEdit.GetAttributeBase(character, "STR"));
    }

    [TestMethod]
    public void GetAttributeBase_NoFatigueLeft_AttributeCountsAsZero()
    {
        InitServices();
        var character = Services!.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.Fatigue.Value = 0;
        character.Vitality.Value = 20;

        Assert.AreEqual(0, SkillEdit.GetAttributeBase(character, "STR"));
    }
}
