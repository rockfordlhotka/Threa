using System;
using System.Linq;
using GameMechanics.Combat;
using GameMechanics.Messaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GameMechanics.Test;

/// <summary>
/// The GM table's books on the NPC defenses it paid for: every payment is refunded once when its
/// defense is unlocked or called off, kept when the exchange resolves on it, and lock-ins and
/// edits of one exchange run one at a time.
/// </summary>
[TestClass]
public class DefenseLockInLedgerTests
{
    private const int NpcId = 16;
    private static readonly Guid Exchange = Guid.NewGuid();

    private static TargetingDefenderData Dodge(int apBoost = 0) => new()
    {
        DefenseType = DefenseType.Dodge,
        DefenseCostType = ActionCostType.OneAPOneFat,
        APBoost = apBoost
    };

    /// <summary>A lock-in that charged <paramref name="paid"/>, with the exchange still open.</summary>
    private static void LockedIn(DefenseLockInLedger ledger, TargetingDefenderData paid)
    {
        Assert.IsTrue(ledger.TryBeginLockIn(Exchange));
        Assert.IsTrue(ledger.EndLockIn(Exchange, NpcId, paid));
    }

    [TestMethod]
    public void EndLockIn_CalledOffWhileSaving_PaymentOwedAndNotConfirmed()
    {
        var ledger = new DefenseLockInLedger();
        Assert.IsTrue(ledger.TryBeginLockIn(Exchange));

        // The cancel arrives while the payment is being saved: nothing to refund yet
        ledger.Cancelled(Exchange);
        Assert.AreEqual(0, ledger.TakeOwed(Exchange).Count);

        var open = ledger.EndLockIn(Exchange, NpcId, Dodge());

        Assert.IsFalse(open, "Don't confirm: the exchange was called off");
        var owed = ledger.TakeOwed(Exchange);
        Assert.AreEqual(1, owed.Count, "The payment saved after the cancel is refunded");
        Assert.AreEqual(NpcId, owed[0].DefenderId);
        Assert.IsNull(ledger.Active(Exchange));
    }

    [TestMethod]
    public void TryBeginLockIn_WhileALockInOrEditRuns_Refused()
    {
        var ledger = new DefenseLockInLedger();
        Assert.IsTrue(ledger.TryBeginLockIn(Exchange));

        Assert.IsFalse(ledger.TryBeginLockIn(Exchange), "A second click doesn't pay a second time");
        Assert.IsFalse(ledger.TryBeginEdit(Exchange));
        Assert.IsTrue(ledger.IsBusy(Exchange));

        ledger.EndLockIn(Exchange, NpcId, Dodge());
        Assert.IsFalse(ledger.IsBusy(Exchange));
        Assert.IsTrue(ledger.TryBeginEdit(Exchange));
        Assert.IsFalse(ledger.TryBeginLockIn(Exchange), "Not while the edit runs");
    }

    [TestMethod]
    public void TryBeginLockIn_EndedWithARefundOutstanding_Refused()
    {
        var ledger = new DefenseLockInLedger();
        LockedIn(ledger, Dodge());
        ledger.Cancelled(Exchange);

        Assert.IsTrue(ledger.IsEnded(Exchange));
        Assert.IsFalse(ledger.TryBeginLockIn(Exchange));
    }

    [TestMethod]
    public void CancelledOrResolved_ExchangeNeverLockedInHere_NotTracked()
    {
        // Every exchange at the table is reported; only the ones this page locked in are kept
        var ledger = new DefenseLockInLedger();

        ledger.Cancelled(Guid.NewGuid());
        ledger.Resolved(Guid.NewGuid());

        Assert.AreEqual(0, ledger.TrackedCount);
    }

    [TestMethod]
    public void Resolved_NothingOwed_ExchangeForgotten()
    {
        var ledger = new DefenseLockInLedger();
        LockedIn(ledger, Dodge());

        ledger.Resolved(Exchange);

        Assert.AreEqual(0, ledger.TrackedCount);
        Assert.IsFalse(ledger.IsEnded(Exchange));
    }

    [TestMethod]
    public void RefundSaved_LastPaymentOfAnEndedExchange_ExchangeForgotten()
    {
        var ledger = new DefenseLockInLedger();
        LockedIn(ledger, Dodge());
        ledger.Cancelled(Exchange);
        var owed = ledger.TakeOwed(Exchange).Single();
        Assert.AreEqual(1, ledger.TrackedCount, "Kept while its refund is being saved");

        ledger.RefundSaved(Exchange, owed);

        Assert.AreEqual(0, ledger.TrackedCount);
    }

    [TestMethod]
    public void RefundFailed_ExchangeEnded_StillTrackedAndListedAsOwing()
    {
        // No more edits, cancels or results come for an ended exchange: the host retries from ExchangesOwing
        var ledger = new DefenseLockInLedger();
        LockedIn(ledger, Dodge());
        ledger.Cancelled(Exchange);

        ledger.RefundFailed(Exchange, ledger.TakeOwed(Exchange).Single());

        Assert.IsTrue(ledger.IsEnded(Exchange));
        CollectionAssert.AreEqual(new[] { Exchange }, ledger.ExchangesOwing().ToArray());
        Assert.AreEqual(1, ledger.TakeOwed(Exchange).Count);
    }

    [TestMethod]
    public void OpenPaidExchanges_ConfirmedPaidOpenOnly_Listed()
    {
        var ledger = new DefenseLockInLedger();
        LockedIn(ledger, Dodge());
        var free = Guid.NewGuid();
        ledger.TryBeginLockIn(free);
        ledger.EndLockIn(free, NpcId, paid: null);
        var busy = Guid.NewGuid();
        ledger.TryBeginLockIn(busy);

        CollectionAssert.AreEqual(new[] { Exchange }, ledger.OpenPaidExchanges().ToArray());
    }

    [TestMethod]
    public void AbortLockIn_RefusedOrFailed_NothingOwedAndFreeAgain()
    {
        var ledger = new DefenseLockInLedger();
        ledger.TryBeginLockIn(Exchange);

        ledger.AbortLockIn(Exchange);

        Assert.IsFalse(ledger.IsBusy(Exchange));
        Assert.IsNull(ledger.Active(Exchange));
        Assert.AreEqual(0, ledger.OwedCount(Exchange));
        Assert.IsTrue(ledger.TryBeginLockIn(Exchange));
    }

    [TestMethod]
    public void EndEdit_Unconfirmed_PaymentOwedOnce()
    {
        var ledger = new DefenseLockInLedger();
        LockedIn(ledger, Dodge());
        ledger.TryBeginEdit(Exchange);

        ledger.EndEdit(Exchange, unconfirmed: true);

        Assert.AreEqual(1, ledger.TakeOwed(Exchange).Count);
        Assert.AreEqual(0, ledger.TakeOwed(Exchange).Count, "Handed out once: an edit and a cancel at once refund it once");
        ledger.Cancelled(Exchange);
        Assert.AreEqual(0, ledger.TakeOwed(Exchange).Count);
    }

    [TestMethod]
    public void EndEdit_ResolvedFirst_PaymentSpentNotRefunded()
    {
        var ledger = new DefenseLockInLedger();
        LockedIn(ledger, Dodge());
        ledger.TryBeginEdit(Exchange);

        // The attacker confirmed first: the exchange resolved on the paid defense
        ledger.EndEdit(Exchange, unconfirmed: false);
        ledger.Resolved(Exchange);

        Assert.AreEqual(0, ledger.OwedCount(Exchange));
        Assert.IsNull(ledger.Active(Exchange));
    }

    [TestMethod]
    public void Resolved_ConfirmedDefense_PaymentSpent()
    {
        var ledger = new DefenseLockInLedger();
        LockedIn(ledger, Dodge());

        ledger.Resolved(Exchange);

        Assert.AreEqual(0, ledger.TakeOwed(Exchange).Count);
    }

    [TestMethod]
    public void Cancelled_ConfirmedDefense_PaymentOwed()
    {
        var ledger = new DefenseLockInLedger();
        LockedIn(ledger, Dodge());

        ledger.Cancelled(Exchange);

        Assert.AreEqual(1, ledger.TakeOwed(Exchange).Count);
    }

    [TestMethod]
    public void RefundSaved_EarlierRefundEndsAfterARelock_NewPaymentStillOwed()
    {
        // Lock in A, edit (A owed, its refund starts), lock in again (B), edit again before A's
        // refund is saved: B is owed too, and A's refund finishing doesn't forget it
        var ledger = new DefenseLockInLedger();
        LockedIn(ledger, Dodge());
        ledger.TryBeginEdit(Exchange);
        ledger.EndEdit(Exchange, unconfirmed: true);
        var a = ledger.TakeOwed(Exchange).Single();

        LockedIn(ledger, Dodge());
        ledger.TryBeginEdit(Exchange);
        ledger.EndEdit(Exchange, unconfirmed: true);
        ledger.RefundSaved(Exchange, a);

        var owed = ledger.TakeOwed(Exchange);
        Assert.AreEqual(1, owed.Count);
        Assert.AreNotSame(a, owed[0]);
    }

    [TestMethod]
    public void RefundFailed_OwedAgainAndRefundedWithTheNextPayment()
    {
        var ledger = new DefenseLockInLedger();
        LockedIn(ledger, Dodge());
        ledger.TryBeginEdit(Exchange);
        ledger.EndEdit(Exchange, unconfirmed: true);
        var a = ledger.TakeOwed(Exchange).Single();
        ledger.RefundFailed(Exchange, a);

        // Locked in again (a new payment), then called off: both are refunded
        LockedIn(ledger, Dodge());
        ledger.Cancelled(Exchange);

        var owed = ledger.TakeOwed(Exchange);
        Assert.AreEqual(2, owed.Count);
        Assert.IsTrue(owed.Contains(a));
    }

    [TestMethod]
    public void RefundFailed_ExchangeResolvedOnALaterPayment_EarlierStillOwed()
    {
        var ledger = new DefenseLockInLedger();
        LockedIn(ledger, Dodge());
        ledger.TryBeginEdit(Exchange);
        ledger.EndEdit(Exchange, unconfirmed: true);
        ledger.RefundFailed(Exchange, ledger.TakeOwed(Exchange).Single());
        LockedIn(ledger, Dodge());

        ledger.Resolved(Exchange);

        Assert.AreEqual(1, ledger.TakeOwed(Exchange).Count, "Only the resolved defense's payment was spent");
    }

    [TestMethod]
    public void EndLockIn_PaidDefenseChangedLater_RefundUsesWhatWasCharged()
    {
        var ledger = new DefenseLockInLedger();
        var paid = Dodge(apBoost: 2);
        paid.ParryModeSkillName = "Swords";
        LockedIn(ledger, paid);

        // The same defense object is paid again later (parry mode already ended)
        paid.ParryModeSkillName = null;
        ledger.Cancelled(Exchange);

        var cost = ledger.TakeOwed(Exchange).Single().Cost;
        Assert.AreEqual("Swords", cost.ParryModeSkillName);
        Assert.AreEqual(2, cost.APBoost);
        Assert.AreEqual(DefenseType.Dodge, cost.DefenseType);
        Assert.AreEqual(CombatService.GetDefenseCost(paid), CombatService.GetDefenseCost(cost));
    }

    [TestMethod]
    public void EndLockIn_NothingCharged_NothingOwedWhenCalledOff()
    {
        var ledger = new DefenseLockInLedger();
        LockedIn(ledger, paid: null!);

        ledger.Cancelled(Exchange);

        Assert.AreEqual(0, ledger.OwedCount(Exchange));
    }
}
