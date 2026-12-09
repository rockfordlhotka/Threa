using System;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Messaging;
using GameMechanics.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GameMechanics.Test;

/// <summary>
/// One way to pay for actions (<see cref="ActionPoints.PayAction(ActionCost)"/>): AP off Available
/// and recorded as spent, FAT off current FAT, the action counted. Everything that pays (the
/// targeted combat path, the round timeline, the Play-page modes) goes through it, so "already
/// acted, can't rest" holds whichever path the action came through.
/// </summary>
[TestClass]
public class ActionPaymentTests : TestBase
{
    protected override void ConfigureAdditionalServices(IServiceCollection services) => services.AddGameMechanics();

    private CharacterEdit Character()
    {
        var provider = InitServices();
        var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.ActionPoints.Available = 6;
        character.Fatigue.Value = 10;
        character.Vitality.Value = 10;
        return character;
    }

    [TestMethod]
    [DataRow(ActionCostType.OneAPOneFat, 0, 0, 1, 1)]
    [DataRow(ActionCostType.TwoAP, 0, 0, 2, 0)]
    [DataRow(ActionCostType.OneAPOneFat, 2, 1, 3, 2)]
    [DataRow(ActionCostType.TwoAP, 1, 2, 3, 2)]
    public void PayAction_CostTypeAndBoosts_TakesApAndFatRecordsSpentAndCounts(
        ActionCostType costType, int apBoost, int fatBoost, int expectedAP, int expectedFAT)
    {
        var c = Character();

        c.ActionPoints.PayAction(costType, apBoost, fatBoost);

        Assert.AreEqual(6 - expectedAP, c.ActionPoints.Available);
        Assert.AreEqual(expectedAP, c.ActionPoints.Spent);
        Assert.AreEqual(10 - expectedFAT, c.Fatigue.Value);
        Assert.AreEqual(0, c.Fatigue.PendingDamage, "An action's FAT is paid at once, not queued");
        Assert.AreEqual(1, c.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    public void RefundAction_AfterPayAction_RestoresEverything()
    {
        var c = Character();
        var cost = ActionCost.For(ActionCostType.OneAPOneFat, 1, 1);

        c.ActionPoints.PayAction(cost);
        c.ActionPoints.RefundAction(cost);

        Assert.AreEqual(6, c.ActionPoints.Available);
        Assert.AreEqual(0, c.ActionPoints.Spent);
        Assert.AreEqual(10, c.Fatigue.Value);
        Assert.AreEqual(0, c.ActionPoints.ActionsTakenThisRound);
        Assert.IsTrue(c.ActionPoints.CanRest, "A cancelled action doesn't stop the character resting");
    }

    [TestMethod]
    [DataRow(1, 1, ActionCostType.OneAPOneFat, true)]
    [DataRow(1, 0, ActionCostType.OneAPOneFat, false)]
    [DataRow(0, 5, ActionCostType.OneAPOneFat, false)]
    [DataRow(2, 0, ActionCostType.TwoAP, false)] // FAT 0 can't act
    [DataRow(2, 1, ActionCostType.TwoAP, true)]
    [DataRow(1, 5, ActionCostType.TwoAP, false)]
    public void CanPay_ApAndFat_MatchesTheCost(int ap, int fat, ActionCostType costType, bool expected)
    {
        var c = Character();
        c.ActionPoints.Available = ap;
        c.Fatigue.Value = fat;

        Assert.AreEqual(expected, c.ActionPoints.CanPay(costType));
    }

    [TestMethod]
    public void CanPay_Boosts_AreIncluded()
    {
        var c = Character();
        c.ActionPoints.Available = 2;
        c.Fatigue.Value = 1;

        Assert.IsTrue(c.ActionPoints.CanPay(ActionCostType.OneAPOneFat, apBoost: 1));
        Assert.IsFalse(c.ActionPoints.CanPay(ActionCostType.OneAPOneFat, fatBoost: 1));
    }

    [TestMethod]
    public void PayAttackCost_ThenRest_RefusedBecauseTheCharacterActed()
    {
        var c = Character();
        var combat = Services!.GetRequiredService<CombatService>();

        combat.PayAttackCost(c, new TargetingAttackerData { ActionCostType = ActionCostType.OneAPOneFat });

        Assert.AreEqual(1, c.ActionPoints.Spent, "The targeted path records spent AP");
        Assert.IsFalse(c.ActionPoints.CanRest);
        Assert.ThrowsExactly<InvalidOperationException>(() => c.ActionPoints.Rest(1));
    }

    [TestMethod]
    public void PayDefenseCost_ActiveDefense_ThenRestRefused()
    {
        var c = Character();
        var combat = Services!.GetRequiredService<CombatService>();

        Assert.IsTrue(combat.PayDefenseCost(c, new TargetingDefenderData
        {
            DefenseType = DefenseType.Dodge,
            DefenseCostType = ActionCostType.TwoAP
        }));

        Assert.AreEqual(2, c.ActionPoints.Spent);
        Assert.IsFalse(c.ActionPoints.CanRest);
    }

    [TestMethod]
    public void RoundPhaseCharge_BuyingTime_SpendsApWithoutCountingAnAction()
    {
        var c = Character();

        RoundPhaseCosts.Charge(c, 2, ActionCostType.OneAPOneFat);

        Assert.AreEqual(4, c.ActionPoints.Available);
        Assert.AreEqual(8, c.Fatigue.Value);
        Assert.AreEqual(2, c.ActionPoints.Spent);
        Assert.AreEqual(0, c.ActionPoints.ActionsTakenThisRound, "Buying time isn't an action");
        Assert.IsFalse(c.ActionPoints.CanRest, "A character who bought time to act can't rest");
    }

    [TestMethod]
    public void Rest_LocksTheRestAndBlocksActingAgain()
    {
        var c = Character();

        c.ActionPoints.Rest(2);

        Assert.AreEqual(0, c.ActionPoints.Available);
        Assert.AreEqual(4, c.ActionPoints.Locked);
        Assert.AreEqual(2, c.ActionPoints.Spent);
        Assert.AreEqual(0, c.Fatigue.PendingHealing, "The payment only: a rest's recovery comes when its full-round action completes");
        Assert.AreEqual(0, c.ActionPoints.ActionsTakenThisRound, "Resting is paid as a cost that isn't an action");
        Assert.IsFalse(c.ActionPoints.CanRest, "Resting once uses the round's rest");
        Assert.IsFalse(c.ActionPoints.CanPay(ActionCostType.TwoAP));
    }

    [TestMethod]
    public void Rest_ZeroPoints_Refused()
    {
        var c = Character();

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => c.ActionPoints.Rest(0));
    }

    [TestMethod]
    public void EndOfRound_AfterActing_CanRestAgain()
    {
        var c = Character();
        c.ActionPoints.PayAction(ActionCostType.OneAPOneFat);
        Assert.IsFalse(c.ActionPoints.CanRest);

        c.ActionPoints.EndOfRound();

        Assert.IsTrue(c.ActionPoints.CanRest);
    }

    [TestMethod]
    public void PayAction_SpendsLastFat_FatZeroPenaltyApplies()
    {
        var c = Character();
        c.Fatigue.Value = 1;
        int vit = c.Vitality.Value;

        c.ActionPoints.PayAction(ActionCostType.OneAPOneFat);

        Assert.AreEqual(0, c.Fatigue.Value);
        Assert.AreEqual(vit - Fatigue.FatigueZeroVitalityDamage, c.Vitality.Value,
            "Spending the last FAT is FAT dropping to 0: 2 VIT, taken at once");
        Assert.AreEqual(0, c.Vitality.PendingDamage, "Not through the pending pool");
    }

    [TestMethod]
    public void PayAction_SpendsLastFatWithDamagePending_PendingSpillsIntoVit()
    {
        var c = Character();
        c.Fatigue.Value = 2;
        c.Fatigue.PendingDamage = 3;
        int vit = c.Vitality.Value;

        c.ActionPoints.PayAction(ActionCostType.OneAPOneFat, fatBoost: 1);

        Assert.AreEqual(0, c.Fatigue.Value);
        Assert.AreEqual(0, c.Fatigue.PendingDamage, "The pending FAT damage went to VIT");
        Assert.AreEqual(vit - 3 - Fatigue.FatigueZeroVitalityDamage, c.Vitality.Value);
    }

    [TestMethod]
    public void PayAction_FatLeftAfterPaying_NoVitDamage()
    {
        var c = Character();
        c.Fatigue.Value = 2;
        int vit = c.Vitality.Value;

        c.ActionPoints.PayAction(ActionCostType.OneAPOneFat);

        Assert.AreEqual(1, c.Fatigue.Value);
        Assert.AreEqual(vit, c.Vitality.Value);
    }

    [TestMethod]
    public void PayAction_TwoAPAtZeroFat_NoVitDamage()
    {
        var c = Character();
        c.Fatigue.Value = 0;
        int vit = c.Vitality.Value;

        c.ActionPoints.PayAction(ActionCostType.TwoAP);

        Assert.AreEqual(0, c.Fatigue.Value);
        Assert.AreEqual(vit, c.Vitality.Value, "Paying no FAT can't drop FAT to 0");
    }

    [TestMethod]
    public void RoundPhaseCharge_SpendsLastFat_FatZeroPenaltyApplies()
    {
        var c = Character();
        c.Fatigue.Value = 1;
        int vit = c.Vitality.Value;

        RoundPhaseCosts.Charge(c, 1, ActionCostType.OneAPOneFat);

        Assert.AreEqual(0, c.Fatigue.Value);
        Assert.AreEqual(vit - Fatigue.FatigueZeroVitalityDamage, c.Vitality.Value);
    }

    [TestMethod]
    public void RefundAction_AfterSpendingLastFat_FatBackPenaltyStays()
    {
        var c = Character();
        c.Fatigue.Value = 1;
        int vit = c.Vitality.Value;
        var cost = ActionCost.For(ActionCostType.OneAPOneFat);

        c.ActionPoints.PayAction(cost);
        c.ActionPoints.RefundAction(cost);

        Assert.AreEqual(1, c.Fatigue.Value, "The FAT paid comes back");
        Assert.AreEqual(6, c.ActionPoints.Available);
        Assert.AreEqual(vit - Fatigue.FatigueZeroVitalityDamage, c.Vitality.Value,
            "The FAT-0 penalty the payment caused stays");
    }

    [TestMethod]
    public void PayAttackCost_MoreFatThanTheAttackerHas_RefusedAndNothingCharged()
    {
        var c = Character();
        c.Fatigue.Value = 1;
        var combat = Services!.GetRequiredService<CombatService>();
        var data = new TargetingAttackerData { ActionCostType = ActionCostType.OneAPOneFat, FATBoost = 1 };

        Assert.IsFalse(combat.CanPayAttackCost(c, data));
        Assert.ThrowsExactly<InvalidOperationException>(() => combat.PayAttackCost(c, data));
        Assert.AreEqual(1, c.Fatigue.Value);
        Assert.AreEqual(6, c.ActionPoints.Available);
        Assert.AreEqual(0, c.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    public void PayDefenseCost_ActiveDefenseAtZeroFat_RefusedPassiveStillFree()
    {
        var c = Character();
        c.Fatigue.Value = 0;
        var combat = Services!.GetRequiredService<CombatService>();
        var dodge = new TargetingDefenderData { DefenseType = DefenseType.Dodge, DefenseCostType = ActionCostType.OneAPOneFat };
        var passive = new TargetingDefenderData { DefenseType = DefenseType.Passive };

        Assert.IsFalse(combat.CanPayDefenseCost(c, dodge));
        Assert.ThrowsExactly<InvalidOperationException>(() => combat.PayDefenseCost(c, dodge));
        Assert.IsTrue(combat.CanPayDefenseCost(c, passive));
        Assert.IsFalse(combat.PayDefenseCost(c, passive));
    }

    [TestMethod]
    public void PayAction_LastFatAtLowVit_VitStopsAtZeroRestPending()
    {
        var c = Character();
        c.Fatigue.Value = 1;
        c.Vitality.Value = 2;
        c.Fatigue.PendingDamage = 1;

        c.ActionPoints.PayAction(ActionCostType.OneAPOneFat);

        Assert.AreEqual(0, c.Vitality.Value);
        Assert.AreEqual(1, c.Vitality.PendingDamage, "Damage past 0 VIT waits in the pool (wounds at end of round)");
    }

    [TestMethod]
    [DataRow(0, 10, false, false, DisplayName = "FAT 0")]
    [DataRow(1, 10, false, true, DisplayName = "FAT 1")]
    [DataRow(5, 1, false, false, DisplayName = "VIT 1")]
    [DataRow(5, 2, false, true, DisplayName = "VIT 2")]
    [DataRow(5, 10, true, false, DisplayName = "Passed out")]
    public void CanAct_LowPoolsOrPassedOut_MatchesTheRules(int fat, int vit, bool passedOut, bool expected)
    {
        var c = Character();
        c.Fatigue.Value = fat;
        c.Vitality.Value = vit;
        c.IsPassedOut = passedOut;

        Assert.AreEqual(expected, c.CanAct);
        Assert.AreEqual(expected, c.CannotActReason is null);
    }

    [TestMethod]
    public void CanPay_AtZeroFat_EvenTwoAPRefused()
    {
        var c = Character();
        c.Fatigue.Value = 0;

        Assert.IsFalse(c.ActionPoints.CanPay(ActionCostType.TwoAP), "FAT 0 blocks every action");
    }

    [TestMethod]
    public void CanPay_AtVitOne_Refused()
    {
        var c = Character();
        c.Vitality.Value = 1;

        Assert.IsFalse(c.ActionPoints.CanPay(ActionCostType.OneAPOneFat));
        Assert.IsFalse(c.ActionPoints.CanPay(ActionCostType.TwoAP));
    }

    [TestMethod]
    public void DefenseOptions_AtZeroFat_PassiveOnly()
    {
        var c = Character();
        c.Fatigue.Value = 0;

        var options = DefenseOptions.For(c);

        Assert.IsFalse(options.CanActiveDefense, "2 AP would pay for it, but FAT 0 can't act");
        Assert.IsFalse(options.CanParry);
        StringAssert.Contains(options.Validate(new DefenseChoices { DefenseType = DefenseType.Dodge, CostType = ActionCostType.TwoAP },
            TargetingActionType.MeleeAttack), "can't act");
        Assert.IsNull(options.Validate(new DefenseChoices { DefenseType = DefenseType.Passive }, TargetingActionType.MeleeAttack));
    }

    [TestMethod]
    public void MaxBuyBack_AtZeroFat_None()
    {
        var c = Character();
        c.Fatigue.Value = 0;

        Assert.AreEqual(0, RoundPhaseCosts.MaxBuyBack(c, ActionCostType.TwoAP));
        Assert.IsFalse(RoundPhaseCosts.CanAfford(c, 0, ActionCostType.TwoAP));
    }

    [TestMethod]
    public void ClearRoundState_AfterActing_CanRestAgain()
    {
        var c = Character();
        c.ActionPoints.PayAction(ActionCostType.TwoAP);

        c.ActionPoints.ClearRoundState();

        Assert.IsTrue(c.ActionPoints.CanRest);
    }

    [TestMethod]
    [DataRow(1, 1, ActionCostType.OneAPOneFat)]
    [DataRow(5, 0, ActionCostType.TwoAP)]
    [DataRow(2, 0, ActionCostType.TwoAP)]
    [DataRow(1, 0, ActionCostType.OneAPOneFat, DisplayName = "Neither can be paid: 1 AP + 1 FAT")]
    [DataRow(0, 5, ActionCostType.OneAPOneFat, DisplayName = "No AP: 1 AP + 1 FAT")]
    public void DefaultType_ApAndFat_CheapestPayableFirst(int ap, int fat, ActionCostType expected)
    {
        Assert.AreEqual(expected, ActionCost.DefaultType(ap, fat));
    }
}
