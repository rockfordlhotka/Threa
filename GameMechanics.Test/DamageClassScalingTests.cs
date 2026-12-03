using System.Linq;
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
        SkillAS = 12,
        WeaponSVModifier = 4,
        WeaponDamageClass = damageClass,
        CurrentLoadedAmmo = 5
    };

    /// <summary>
    /// The class difference scales the SV before the damage roll; FAT, VIT and wounds come
    /// from that roll and are never multiplied. Ranged hit at effective SV 6 (base TV 8,
    /// AV 12: RV 4 / 2 = 2, +4 weapon), unarmored, hit location d24 = 10.
    /// </summary>
    [TestMethod]
    // SV 6 = 1d6 + 1d8 = 4 + 4 = 8 -> 8 FAT, 6 VIT, 1 wound
    [DataRow(1, 1, 6, new[] { 4, 4 }, 8, 6, 1, DisplayName = "DC1 weapon vs DC1 target: SV 6 as rolled")]
    [DataRow(2, 2, 6, new[] { 4, 4 }, 8, 6, 1, DisplayName = "DC2 weapon vs DC2 target: SV 6 as rolled")]
    // SV 6 x10 = SV 60 = 1d10 Class+1: 4 x10 = 40 -> 40 FAT, 40 VIT, 8 wounds
    [DataRow(2, 1, 60, new[] { 4 }, 40, 40, 8, DisplayName = "DC2 weapon vs DC1 target: SV x10")]
    // SV 6 /10 = SV 0 = 1d6/3: 6/3 = 2 -> 2 FAT
    [DataRow(1, 2, 0, new[] { 6 }, 2, 0, 0, DisplayName = "DC1 weapon vs DC2 target: SV /10")]
    public void ResolveRangedAttack_WeaponAndTargetClass_ScalesSvBeforeDamageRoll(
        int weaponClass, int targetClass, int expectedDamageSV, int[] damageDice,
        int expectedFAT, int expectedVIT, int expectedWounds)
    {
        var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0).QueueDiceRolls([10, .. damageDice]);

        var result = TargetingResolver.ResolveRangedAttack(
            RangedAttacker(weaponClass), new TargetingDefenderData { DamageClass = targetClass }, dice);

        Assert.IsTrue(result.IsHit);
        var damage = result.DamageByType.Single();
        Assert.AreEqual(6, damage.PenetratingSV);
        Assert.AreEqual(expectedDamageSV, damage.DamageSV);
        Assert.AreEqual(expectedFAT, result.FATDamage);
        Assert.AreEqual(expectedVIT, result.VITDamage);
        Assert.AreEqual(expectedWounds, result.WoundCount);
    }

    [TestMethod]
    public void DamageResolver_ClassDifference_ScalesPenetratingSvAfterArmor()
    {
        // Class 2 hit at SV 4; Class 2 armor absorbs 2 -> SV 2 penetrates, x10 = SV 20 on the
        // Class 1 target = 1d10 Class+1: 3 x10 = 30 -> 30 FAT, 30 VIT, 6 wounds
        var dice = DeterministicDiceRoller.WithFixed4dFPlus(0).QueueDiceRolls(3);
        var request = new DamageRequest
        {
            IncomingSV = 4,
            DamageType = DamageType.Projectile,
            DamageClass = 2,
            TargetDamageClass = 1,
            HitLocation = HitLocation.Torso,
            DefenderArmorAS = 8,
            ArmorPieces =
            [
                new ArmorInfo
                {
                    ItemId = "plate",
                    CoveredLocations = [HitLocation.Torso],
                    DamageClass = 2,
                    Absorption = new() { [DamageType.Projectile] = 2 },
                    CurrentDurability = 20,
                    MaxDurability = 20
                }
            ]
        };

        var result = new DamageResolver(dice).Resolve(request);

        Assert.AreEqual(2, result.PenetratingSV);
        Assert.AreEqual(20, result.DamageSV);
        Assert.AreEqual(30, result.FatigueDamage);
        Assert.AreEqual(30, result.VitalityDamage);
        Assert.AreEqual(6, result.WoundCount);
    }

    /// <summary>
    /// COMBAT_SYSTEM.md "Powered Armor and Vehicles": Arnie wears DC2 powered armor
    /// (absorbs 4) over a DC1 blast shirt (absorbs 3). A DC2 railgun hits at SV 5: the
    /// armor absorbs 4, the 1 SV that penetrates is 10 SV at DC1, the shirt absorbs 3,
    /// and 7 SV reaches Arnie (2d8).
    /// </summary>
    [TestMethod]
    public void DamageResolver_LayeredArmorOfDifferentClasses_TranslatesSvAtEachLayer()
    {
        var dice = DeterministicDiceRoller.WithFixed4dFPlus(0).QueueDiceRolls(5, 5);
        var request = new DamageRequest
        {
            IncomingSV = 5,
            DamageType = DamageType.Projectile,
            DamageClass = 2,
            TargetDamageClass = 1,
            HitLocation = HitLocation.Torso,
            DefenderArmorAS = 8,
            ArmorPieces =
            [
                new ArmorInfo
                {
                    ItemId = "powered", Name = "Powered armor", CoveredLocations = [HitLocation.Torso],
                    DamageClass = 2, Absorption = new() { [DamageType.Projectile] = 4 },
                    CurrentDurability = 50, MaxDurability = 50, LayerOrder = 1
                },
                new ArmorInfo
                {
                    ItemId = "shirt", Name = "Blast shirt", CoveredLocations = [HitLocation.Torso],
                    DamageClass = 1, Absorption = new() { [DamageType.Projectile] = 3 },
                    CurrentDurability = 30, MaxDurability = 30, LayerOrder = 5
                }
            ]
        };

        var result = new DamageResolver(dice).Resolve(request);

        Assert.AreEqual(2, result.AbsorptionSteps.Count);
        Assert.AreEqual(4, result.AbsorptionSteps[0].TotalAbsorbed);
        Assert.AreEqual(2, result.AbsorptionSteps[0].DamageClass);
        Assert.AreEqual(10, result.AbsorptionSteps[1].IncomingSV, "1 SV at DC2 = 10 SV at DC1");
        Assert.AreEqual(1, result.AbsorptionSteps[1].DamageClass);
        Assert.AreEqual(3, result.AbsorptionSteps[1].TotalAbsorbed);
        Assert.AreEqual(7, result.PenetratingSV);
        Assert.AreEqual(7, result.DamageSV);
        Assert.AreEqual(10, result.FatigueDamage, "SV 7 = 2d8 = 5 + 5");
        Assert.AreEqual(3, result.AbsorptionSteps[1].DurabilityLost);
    }

    /// <summary>
    /// A lower-class hit translated up into higher-class armor rounds down; armor that can
    /// absorb anything then stops it.
    /// </summary>
    [TestMethod]
    public void DamageResolver_LowerClassHitIntoHigherClassArmor_Stopped()
    {
        var request = new DamageRequest
        {
            IncomingSV = 9,
            DamageType = DamageType.Cutting,
            DamageClass = 1,
            HitLocation = HitLocation.Torso,
            DefenderArmorAS = 8,
            ArmorPieces =
            [
                new ArmorInfo
                {
                    ItemId = "hull", Name = "Hull", CoveredLocations = [HitLocation.Torso],
                    DamageClass = 2, Absorption = new() { [DamageType.Cutting] = 1 },
                    CurrentDurability = 50, MaxDurability = 50
                }
            ]
        };

        var result = new DamageResolver(DeterministicDiceRoller.WithFixed4dFPlus(0)).Resolve(request);

        Assert.AreEqual(0, result.AbsorptionSteps[0].IncomingSV, "SV 9 at DC1 = SV 0 at DC2");
        Assert.IsTrue(result.FullyAbsorbed);
    }
}