using System.Linq;
using GameMechanics.Combat;
using GameMechanics.Messaging;
using GameMechanics.Powers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>Stage 5d: reading a power's RV scale (design/POWERS.md "Plan (stage 5d)"; Rocky's RV chart).</summary>
[TestClass]
public class PowerScaleTests
{
    [TestMethod]
    [DataRow(PowerScale.RVs, 8, 3, "Great")]
    [DataRow(PowerScale.RVe, 4, 3, "Good")]
    [DataRow(PowerScale.RVe, 13, 12, "Superb")]
    [DataRow(PowerScale.RVx, 9, 32, "Great")]
    [DataRow(PowerScale.RVa, 0, 1, "Fair")]
    public void Read_TheChartsValue(PowerScale scale, int sv, int value, string rating)
    {
        var reading = PowerScales.Read(scale, sv)!;
        Assert.AreEqual(value, reading.Value);
        Assert.AreEqual(rating, reading.Rating);
    }

    [TestMethod]
    public void Read_None_Null() => Assert.IsNull(PowerScales.Read(PowerScale.None, 5));

    [TestMethod]
    public void Read_RVr_IsTheWord() => Assert.AreEqual("RVr Good", PowerScales.Read(PowerScale.RVr, 5)!.Text);

    [TestMethod]
    [DataRow(PowerScale.None, 10, 10)]
    [DataRow(PowerScale.RVs, 10, 3)]
    [DataRow(PowerScale.RVs, 1, 0)]
    [DataRow(PowerScale.RVe, 10, 10)]
    public void DamageSV_RVsOnlyForRVs(PowerScale scale, int sv, int damageSV) =>
        Assert.AreEqual(damageSV, PowerScales.DamageSV(scale, sv));

    [TestMethod]
    [DataRow(PowerScale.RVe, 6, 4)]
    [DataRow(PowerScale.RVx, 6, 8)]
    [DataRow(PowerScale.RVe, -2, 1)] // never less than once
    [DataRow(PowerScale.None, 12, 1)]
    [DataRow(PowerScale.RVs, 12, 1)]
    public void DurationTimes_RVeOrRVx(PowerScale scale, int sv, int times) =>
        Assert.AreEqual(times, PowerScales.DurationTimes(scale, sv));

    [TestMethod]
    [DataRow(PowerScale.None, -2, 0, 0)]
    [DataRow(PowerScale.RVs, -3, -1, 1)]
    [DataRow(PowerScale.RVs, -6, -2, 1)]
    [DataRow(PowerScale.RVs, -8, -2, 2)]
    [DataRow(PowerScale.None, -9, -3, 3)] // none reads RVs
    [DataRow(PowerScale.RVa, -10, -3, 3)]
    [DataRow(PowerScale.RVe, -3, 0, 0)]
    [DataRow(PowerScale.RVe, -5, -1, 1)]
    [DataRow(PowerScale.RVx, -7, -2, 1)]
    [DataRow(PowerScale.RVe, -9, -2, 2)]
    [DataRow(PowerScale.RVx, -12, -3, 3)]
    [DataRow(PowerScale.RVr, -10, 0, 0)]
    public void FailurePenalty_TheChartsBadFailures(PowerScale scale, int rv, int av, int rounds)
    {
        var penalty = PowerScales.FailurePenalty(scale, rv);
        Assert.AreEqual(av, penalty.AttackPenalty);
        Assert.AreEqual(rounds, penalty.Rounds);
    }

    [TestMethod]
    public void Reported_WhatTheAppDoesntApply()
    {
        PowerSettings With(PowerScale scale, string? damage = null, int? effect = null, PowerHealing healing = PowerHealing.None) =>
            new() { Outcome = new PowerOutcome { Scale = scale, DamageType = damage, EffectTemplateId = effect, Healing = healing } };

        Assert.IsFalse(PowerScales.Reported(With(PowerScale.None)));
        Assert.IsFalse(PowerScales.Reported(With(PowerScale.RVs, damage: "Energy")));
        Assert.IsTrue(PowerScales.Reported(With(PowerScale.RVs)));
        Assert.IsFalse(PowerScales.Reported(With(PowerScale.RVe, effect: 3)));
        Assert.IsFalse(PowerScales.Reported(With(PowerScale.RVe, healing: PowerHealing.AtOnceBySV)));
        Assert.IsTrue(PowerScales.Reported(With(PowerScale.RVe)));
        Assert.IsTrue(PowerScales.Reported(With(PowerScale.RVx)));
        Assert.IsTrue(PowerScales.Reported(With(PowerScale.RVr, effect: 3)));
        var sustained = With(PowerScale.RVx, effect: 3);
        sustained.Lasting = new PowerLasting { Kind = PowerLastingKind.Sustained };
        Assert.IsTrue(PowerScales.Reported(sustained), "a sustained effect isn't timed: the reading is told");
    }

    [TestMethod]
    public void SeenOf_LeavesTheReadingToTheGm()
    {
        Assert.IsNull(PowerCastResolver.SeenOf("Alia", new CastLanding([], false, "RVr Great")));
        var landing = new CastLanding(["Warded on Alia"], true, "RVr Great");
        Assert.IsFalse(PowerCastResolver.SeenOf("Alia", landing)!.Contains("RVr"));
        CollectionAssert.Contains(landing.All.ToList(), "RVr Great");
    }

    [TestMethod]
    [DataRow(PowerScale.None, 6, 0, 6)]  // the healing table at SV 6
    [DataRow(PowerScale.RVe, 6, 0, 4)]   // RVe 4
    [DataRow(PowerScale.RVe, 6, 2, 6)]   // + power poured in
    [DataRow(PowerScale.RVe, -1, 1, 1)]  // nothing at this SV but what was poured in
    public void HealingAtOnce_RVeOrTheTable(PowerScale scale, int sv, int extra, int healed) =>
        Assert.AreEqual(healed, PowerCasting.HealingAtOnce(
            new PowerSettings { Outcome = new PowerOutcome { Scale = scale, Healing = PowerHealing.AtOnceBySV } }, sv, extra));

    private static TargetingAttackerData Bolt(PowerScale scale, bool damage = true) => new()
    {
        ActionType = TargetingActionType.PowerAttack,
        SkillName = "Bolt",
        WeaponName = "Bolt",
        DamageType = DamageType.Energy,
        WeaponDamageClass = 1,
        PowerAttack = new PowerAttackData
        {
            PowerName = "Bolt", AV = 20, RollText = "Bolt", DealsDamage = damage, Scale = scale,
            ScaleReported = !damage && scale != PowerScale.None
        }
    };

    private static TargetingDefenderData Passive => new() { DefenseType = DefenseType.Passive, DodgeAS = 11, DamageClass = 1 };

    [TestMethod]
    public void ResolvePowerAttack_RVs_DamageReadsTheScale()
    {
        var plain = TargetingResolver.ResolvePowerAttack(Bolt(PowerScale.None), Passive, new DeterministicDiceRoller().SetDefaults());
        var rvs = TargetingResolver.ResolvePowerAttack(Bolt(PowerScale.RVs), Passive, new DeterministicDiceRoller().SetDefaults());

        Assert.AreEqual(10, rvs.SuccessValue, "the hit's SV is the same");
        Assert.IsTrue(rvs.FATDamage + rvs.VITDamage < plain.FATDamage + plain.VITDamage, "RVs 3 deals less than SV 10");
        StringAssert.Contains(rvs.DefenderDetails, "damage reads RVs 3");
    }

    [TestMethod]
    public void ResolvePowerAttack_Reported_InTheBreakdown()
    {
        var result = TargetingResolver.ResolvePowerAttack(Bolt(PowerScale.RVr, damage: false), Passive,
            new DeterministicDiceRoller().SetDefaults());

        Assert.IsTrue(result.IsHit);
        StringAssert.Contains(result.DefenderDetails, "RVr Great");
    }
}
