using System;
using System.Linq;
using GameMechanics.Combat;
using GameMechanics.Messaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// The Play page's Defend screen (local play): the TV a defense sets against the attack and the hit
/// it passes on to damage resolution, as a targeted exchange resolves them (Rocky 2026-12-06: a
/// successful shield block goes on to damage resolution and the shield absorbs).
/// </summary>
[TestClass]
public class LocalDefenseTests
{
    private static ShieldInfo Shield() => new()
    {
        ItemId = Guid.NewGuid().ToString(),
        Name = "Small wood shield",
        Absorption = new() { [DamageType.Cutting] = 3 },
        CurrentDurability = 50,
        MaxDurability = 50
    };

    // The hit as the Play page's damage resolution takes it from the Defend screen
    private static DamageResolutionResult ResolveDamage(LocalDefenseHit hit) =>
        LocalDamageResolution.Resolve(new DeterministicDiceRoller().Queue4dFPlusResults(0).QueueDiceRolls(10, 6), new DamageRequest
        {
            IncomingSV = hit.SV,
            DamageType = DamageType.Cutting,
            HitLocation = HitLocation.Torso,
            DefenderArmorAS = 8,
            Shield = hit.ShieldBlockSucceeded == true ? Shield() : null,
            ShieldBlockSucceeded = hit.ShieldBlockSucceeded ?? false,
            ShieldBlockRV = hit.ShieldBlockRV
        }, [])[0];

    [TestMethod]
    public void PassiveTV_DodgeAS_IsOneLess()
    {
        Assert.AreEqual(9, LocalDefense.PassiveTV(10));
    }

    [TestMethod]
    public void ShieldBlockTV_DodgeAS_TheTVATargetedShieldBlockSets()
    {
        // A targeted shield block: Dodge AS 11, so the attack is against the passive TV 10 (not the block's TV 8)
        var targeted = TargetingResolver.ResolveMeleeAttack(
            new TargetingAttackerData { SkillAS = 8, WeaponDamageClass = 1, DamageType = DamageType.Cutting },
            new TargetingDefenderData { DefenseType = DefenseType.ShieldBlock, DodgeAS = 11, ShieldAS = 10, Shield = Shield() },
            new DeterministicDiceRoller().Queue4dFPlusResults(0, 0).QueueDiceRolls(10, 6));

        Assert.AreEqual(targeted.DefenderTV, LocalDefense.ShieldBlockTV(11));
        Assert.AreEqual(LocalDefense.PassiveTV(11), LocalDefense.ShieldBlockTV(11), "The block doesn't set the TV");
    }

    [TestMethod]
    [DataRow(9, 10, null, DisplayName = "AV below the TV: a miss")]
    [DataRow(10, 10, 0, DisplayName = "AV at the TV: a hit at SV 0")]
    [DataRow(14, 10, 4)]
    public void Hit_AttackerAV_SVIsAVMinusTV(int av, int tv, int? sv)
    {
        Assert.AreEqual(sv, LocalDefense.Hit(av, tv)?.SV);
    }

    [TestMethod]
    public void Hit_NoShieldBlock_CarriesNoBlock()
    {
        var hit = LocalDefense.Hit(12, 8)!.Value;

        Assert.IsNull(hit.ShieldBlockSucceeded);
        Assert.IsNull(hit.ShieldBlockRV);
    }

    [TestMethod]
    [DataRow(10, 0, true, 2, DisplayName = "Shield 10 + 0 vs TV 8: success, RV 2")]
    [DataRow(5, 0, false, -3, DisplayName = "Shield 5 + 0 vs TV 8: failed, RV -3")]
    public void Hit_ShieldBlock_CarriesItsResultAndRV(int shieldAS, int roll, bool succeeded, int rv)
    {
        var hit = LocalDefense.Hit(12, 8, new ShieldBlockCheck(shieldAS, roll))!.Value;

        Assert.AreEqual(4, hit.SV);
        Assert.AreEqual(succeeded, hit.ShieldBlockSucceeded);
        Assert.AreEqual(rv, hit.ShieldBlockRV);
    }

    [TestMethod]
    [DataRow(7, 9, 0, DisplayName = "AV below the TV: hit at SV 0")]
    [DataRow(12, 9, 3, DisplayName = "AV above the TV: SV = AV - TV")]
    public void Hit_Defenseless_AlwaysHitsLikeATargetedDefenselessDefender(int av, int tv, int sv)
    {
        // A targeted attack on a dead defender (IsDefenseless) at the same AV and passive TV
        int attackSkill = 8;
        var targeted = TargetingResolver.ResolveMeleeAttack(
            new TargetingAttackerData { SkillAS = attackSkill, WeaponDamageClass = 1, DamageType = DamageType.Cutting },
            new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = tv + 1, IsDefenseless = true },
            new DeterministicDiceRoller().Queue4dFPlusResults(av - attackSkill).QueueDiceRolls(1, 1, 1, 1));

        var hit = LocalDefense.Hit(av, tv, defenseless: true);

        Assert.IsTrue(targeted.IsHit);
        Assert.AreEqual(targeted.SuccessValue, hit?.SV);
        Assert.AreEqual(sv, hit?.SV);
    }

    [TestMethod]
    public void Hit_DefenselessWithAShieldBlock_NoBlock()
    {
        var hit = LocalDefense.Hit(12, 9, new ShieldBlockCheck(10, 0), defenseless: true)!.Value;

        Assert.IsNull(hit.ShieldBlockSucceeded, "A dead defender doesn't block");
        Assert.IsNull(hit.ShieldBlockRV);
    }

    [TestMethod]
    [DataRow(-1, null, DisplayName = "Below 0: a miss")]
    [DataRow(0, 0)]
    [DataRow(5, 5)]
    public void RangedHit_ReportedSV_HitAtThatSV(int rangedSV, int? sv)
    {
        Assert.AreEqual(sv, LocalDefense.RangedHit(rangedSV)?.SV);
    }

    [TestMethod]
    public void RangedHit_ShieldBlockSucceeded_ShieldAbsorbsInDamageResolution()
    {
        // A shield blocks ranged attacks too (TargetingResolver's ranged path): SV 4, block RV 2
        var hit = LocalDefense.RangedHit(4, new ShieldBlockCheck(10, 0))!.Value;

        Assert.AreEqual((true, 2), (hit.ShieldBlockSucceeded, hit.ShieldBlockRV));
        var step = ResolveDamage(hit).AbsorptionSteps.Single();
        Assert.IsTrue(step.IsShield);
        Assert.AreEqual(4, step.TotalAbsorbed);
    }

    [TestMethod]
    public void Hit_ShieldBlockAndAMiss_NoHit()
    {
        Assert.IsNull(LocalDefense.Hit(7, 8, new ShieldBlockCheck(10, 0)));
    }

    [TestMethod]
    public void Hit_ShieldBlockSucceeded_ShieldAbsorbsInDamageResolution()
    {
        // As ResolveMeleeAttack_ShieldBlockSucceeds_PassiveTVAndShieldAbsorbs: SV 4, block RV 2
        // (+1 absorption), the shield's 3 Cutting: 4 absorbed
        var hit = LocalDefense.Hit(12, 8, new ShieldBlockCheck(10, 0))!.Value;

        var damage = ResolveDamage(hit);

        var step = damage.AbsorptionSteps.Single();
        Assert.IsTrue(step.IsShield);
        Assert.AreEqual(4, step.TotalAbsorbed, "3 rating + 1 block bonus");
        Assert.AreEqual(0, damage.PenetratingSV);
    }

    [TestMethod]
    public void Hit_ShieldBlockFailed_ShieldDoesNotAbsorb()
    {
        var hit = LocalDefense.Hit(12, 8, new ShieldBlockCheck(5, 0))!.Value;

        var damage = ResolveDamage(hit);

        Assert.AreEqual(0, damage.AbsorptionSteps.Count);
        Assert.AreEqual(4, damage.PenetratingSV);
    }
}
