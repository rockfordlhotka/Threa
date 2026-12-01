using GameMechanics.Combat;
using GameMechanics.Messaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GameMechanics.Test;

/// <summary>
/// Damage within its own class applies as rolled; each class of difference is a
/// factor of 10 (Class 2 = 10× Class 1, Class 3 = 100× Class 1).
/// </summary>
[TestClass]
public class DamageClassScalingTests
{
    [TestMethod]
    [DataRow(5, 1, 1, 5, DisplayName = "Same class: as rolled")]
    [DataRow(5, 2, 2, 5, DisplayName = "DC2 vs DC2: as rolled")]
    [DataRow(5, 2, 1, 50, DisplayName = "DC2 into DC1: x10")]
    [DataRow(5, 3, 1, 500, DisplayName = "DC3 into DC1: x100")]
    [DataRow(50, 1, 2, 5, DisplayName = "DC1 into DC2: /10")]
    [DataRow(5, 1, 2, 0, DisplayName = "DC1 into DC2: /10 rounds down")]
    [DataRow(500, 1, 3, 5, DisplayName = "DC1 into DC3: /100")]
    [DataRow(5, 0, 1, 5, DisplayName = "Class 0 counts as class 1")]
    public void Convert_ClassPair_ScalesByPowersOfTen(int value, int fromClass, int toClass, int expected)
    {
        Assert.AreEqual(expected, DamageClassScaling.Convert(value, fromClass, toClass));
    }

    private static TargetingAttackerData RangedAttacker(int damageClass) => new()
    {
        ActionType = TargetingActionType.RangedAttack,
        SkillAS = 10,
        WeaponSVModifier = 4,
        WeaponDamageClass = damageClass,
        CurrentLoadedAmmo = 5
    };

    [TestMethod]
    [DataRow(1, 1, 1, DisplayName = "DC1 weapon vs DC1 target: as rolled")]
    [DataRow(2, 2, 1, DisplayName = "DC2 weapon vs DC2 target: as rolled (not x2)")]
    [DataRow(2, 1, 10, DisplayName = "DC2 weapon vs DC1 target: x10")]
    public void ResolveRangedAttack_WeaponAndTargetClass_ScalesOnlyAcrossClasses(
        int weaponClass, int targetClass, int expectedMultiplier)
    {
        // Base TV 8, skill 10 + roll 0 = AV 10 -> SV 2, +4 weapon = effective SV 6.
        // Hit location d24 = 10 (torso); SV 6 damage 1d6 + 1d8 = 4 + 4 = 8 -> 8 FAT, 6 VIT, 1 wound
        var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0).QueueDiceRolls(10, 4, 4);

        var result = TargetingResolver.ResolveRangedAttack(
            RangedAttacker(weaponClass), new TargetingDefenderData { DamageClass = targetClass }, dice);

        Assert.IsTrue(result.IsHit);
        Assert.AreEqual(8 * expectedMultiplier, result.FATDamage);
        Assert.AreEqual(6 * expectedMultiplier, result.VITDamage);
        Assert.AreEqual(1 * expectedMultiplier, result.WoundCount);
    }
}
