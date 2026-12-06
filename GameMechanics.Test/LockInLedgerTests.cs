using System;
using System.Linq;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// The Play page's books on its side of targeted exchanges (<see cref="LockInLedger"/>): a lock-in
/// counts as paid only once its payment is saved, every payment is refunded once when its side is
/// unlocked or the exchange called off (a failed refund stays owed, to retry), it is kept when the
/// exchange resolves on it, and lock-ins and edits of one exchange run one at a time.
/// </summary>
[TestClass]
public class LockInLedgerTests : TestBase
{
    private const int CharacterId = 7;
    private static readonly Guid Exchange = Guid.NewGuid();
    private readonly DeterministicDiceRoller _dice = new();

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddGameMechanics();
    }

    private static TargetingAttackerData Attack(int apBoost = 0) => new()
    {
        ActionType = TargetingActionType.MeleeAttack,
        ActionCostType = ActionCostType.OneAPOneFat,
        APBoost = apBoost
    };

    private static TargetingDefenderData Dodge(int apBoost = 0) => new()
    {
        DefenseType = DefenseType.Dodge,
        DefenseCostType = ActionCostType.OneAPOneFat,
        APBoost = apBoost
    };

    private static LockInPayment Paid(int apBoost = 0) => LockInPayment.ForAttack(CharacterId, Attack(apBoost));

    /// <summary>A lock-in whose payment was saved, with the exchange still open.</summary>
    private static LockInPayment LockedIn(LockInLedger ledger, int apBoost = 0)
    {
        var payment = Paid(apBoost);
        Assert.IsTrue(ledger.TryBeginLockIn(Exchange));
        Assert.IsTrue(ledger.EndLockIn(Exchange, payment));
        return payment;
    }

    #region Lock-in

    [TestMethod]
    public void AbortLockIn_PaymentNotSaved_NothingPaidOrOwedAndCanLockInAgain()
    {
        var ledger = new LockInLedger();
        Assert.IsTrue(ledger.TryBeginLockIn(Exchange));

        ledger.AbortLockIn(Exchange);

        Assert.IsNull(ledger.Active(Exchange), "A payment that wasn't saved isn't paid");
        Assert.AreEqual(0, ledger.OwedCount(Exchange), "Nothing to refund");
        Assert.IsFalse(ledger.IsBusy(Exchange));
        Assert.IsTrue(ledger.TryBeginLockIn(Exchange), "The player locks in again");
    }

    [TestMethod]
    public void TryBeginLockIn_WhileALockInOrEditRuns_Refused()
    {
        var ledger = new LockInLedger();
        Assert.IsTrue(ledger.TryBeginLockIn(Exchange));

        Assert.IsTrue(ledger.IsBusy(Exchange));
        Assert.IsFalse(ledger.TryBeginLockIn(Exchange), "A second click doesn't pay a second time");
        Assert.IsFalse(ledger.TryBeginEdit(Exchange), "Nor does it unlock what the first click is paying for");

        ledger.EndLockIn(Exchange, Paid());
        Assert.IsFalse(ledger.IsBusy(Exchange));
        Assert.IsTrue(ledger.TryBeginEdit(Exchange));
        Assert.IsFalse(ledger.TryBeginLockIn(Exchange), "Nor while the edit runs");
    }

    [TestMethod]
    public void TryBeginLockIn_WhileARefundIsSaving_RefusedUntilItEnds()
    {
        var ledger = new LockInLedger();
        LockedIn(ledger);
        Assert.IsTrue(ledger.TryBeginEdit(Exchange));
        ledger.EndEdit(Exchange, unconfirmed: true);
        var payment = ledger.TakeOwed(Exchange).Single();

        // The edit's refund is being saved: a click on lock-in (the second click of a double
        // click on edit) would pay on the character the refund hasn't reached yet
        Assert.IsTrue(ledger.IsBusy(Exchange));
        Assert.IsFalse(ledger.TryBeginLockIn(Exchange));
        Assert.IsFalse(ledger.TryBeginEdit(Exchange));

        ledger.RefundSaved(Exchange, payment);
        Assert.IsFalse(ledger.IsBusy(Exchange));
        Assert.IsTrue(ledger.TryBeginLockIn(Exchange));
    }

    [TestMethod]
    public void EndLockIn_CalledOffWhileSaving_PaymentOwedAndNotConfirmed()
    {
        var ledger = new LockInLedger();
        Assert.IsTrue(ledger.TryBeginLockIn(Exchange));

        // The cancel arrives while the payment is being saved: nothing to refund yet
        ledger.Cancelled(Exchange);
        Assert.AreEqual(0, ledger.TakeOwed(Exchange).Count);

        var open = ledger.EndLockIn(Exchange, Paid());

        Assert.IsFalse(open, "Don't confirm: the exchange was called off");
        Assert.AreEqual(1, ledger.TakeOwed(Exchange).Count, "The payment saved after the cancel is refunded");
        Assert.IsNull(ledger.Active(Exchange));
    }

    [TestMethod]
    public void EndLockIn_FreeDefense_NothingPaidAndNothingOwedWhenCalledOff()
    {
        var ledger = new LockInLedger();
        Assert.IsTrue(ledger.TryBeginLockIn(Exchange));

        Assert.IsTrue(ledger.EndLockIn(Exchange, null));
        ledger.Cancelled(Exchange);

        Assert.AreEqual(0, ledger.OwedCount(Exchange));
    }

    [TestMethod]
    public void TryBeginLockIn_ExchangeEnded_Refused()
    {
        var ledger = new LockInLedger();
        ledger.Cancelled(Exchange);

        Assert.IsFalse(ledger.TryBeginLockIn(Exchange));
    }

    #endregion

    #region Edit, cancel, resolve

    [TestMethod]
    public void EndEdit_Unconfirmed_PaymentOwedOnce()
    {
        var ledger = new LockInLedger();
        var payment = LockedIn(ledger);
        Assert.IsTrue(ledger.TryBeginEdit(Exchange));

        ledger.EndEdit(Exchange, unconfirmed: true);

        var owed = ledger.TakeOwed(Exchange);
        Assert.AreEqual(1, owed.Count);
        Assert.AreSame(payment, owed[0]);
        Assert.AreEqual(0, ledger.TakeOwed(Exchange).Count, "Handed out once");
        Assert.IsNull(ledger.Active(Exchange));
    }

    [TestMethod]
    public void EndEdit_ResolvedFirst_PaymentSpentNotOwed()
    {
        var ledger = new LockInLedger();
        LockedIn(ledger);
        Assert.IsTrue(ledger.TryBeginEdit(Exchange));
        ledger.Resolved(Exchange);

        ledger.EndEdit(Exchange, unconfirmed: false);

        Assert.AreEqual(0, ledger.OwedCount(Exchange), "The exchange resolved on the payment");
    }

    [TestMethod]
    public void Cancelled_AfterAnEditMadeThePaymentOwed_OwedOnlyOnce()
    {
        var ledger = new LockInLedger();
        LockedIn(ledger);
        Assert.IsTrue(ledger.TryBeginEdit(Exchange));
        ledger.EndEdit(Exchange, unconfirmed: true);

        ledger.Cancelled(Exchange);

        Assert.AreEqual(1, ledger.OwedCount(Exchange));
    }

    [TestMethod]
    public void Resolved_LockedIn_PaymentSpent()
    {
        var ledger = new LockInLedger();
        LockedIn(ledger);

        ledger.Resolved(Exchange);
        ledger.Cancelled(Exchange); // (a late cancel of a resolved exchange changes nothing)

        Assert.AreEqual(0, ledger.OwedCount(Exchange));
        Assert.IsNull(ledger.Active(Exchange));
    }

    [TestMethod]
    public void EditThenLockInAgain_TwoPayments_OnlyTheUnlockedOneOwed()
    {
        var ledger = new LockInLedger();
        var first = LockedIn(ledger);
        Assert.IsTrue(ledger.TryBeginEdit(Exchange));
        ledger.EndEdit(Exchange, unconfirmed: true);
        var second = LockedIn(ledger, apBoost: 1);

        var owed = ledger.TakeOwed(Exchange);

        Assert.AreEqual(1, owed.Count);
        Assert.AreSame(first, owed[0]);
        Assert.AreSame(second, ledger.Active(Exchange));
    }

    #endregion

    #region Refunds

    [TestMethod]
    public void RefundFailed_OwedAgainAndListedForRetry()
    {
        var ledger = new LockInLedger();
        LockedIn(ledger);
        ledger.Cancelled(Exchange);
        var payment = ledger.TakeOwed(Exchange).Single();
        Assert.AreEqual(0, ledger.ExchangesOwed().Count, "Being refunded: not handed out again");

        ledger.RefundFailed(Exchange, payment);

        Assert.AreEqual(1, ledger.OwedCount(Exchange), "Still owed");
        CollectionAssert.AreEqual(new[] { Exchange }, ledger.ExchangesOwed().ToArray());
    }

    [TestMethod]
    public void RefundSaved_NoLongerOwed()
    {
        var ledger = new LockInLedger();
        LockedIn(ledger);
        ledger.Cancelled(Exchange);
        var payment = ledger.TakeOwed(Exchange).Single();

        ledger.RefundSaved(Exchange, payment);
        ledger.RefundFailed(Exchange, payment); // (a stale report doesn't bring it back)

        Assert.AreEqual(0, ledger.OwedCount(Exchange));
        Assert.AreEqual(0, ledger.ExchangesOwed().Count);
    }

    [TestMethod]
    public void Cancelled_WhileAnEditsRefundIsSaving_RefundFailureLeavesItOwedOnce()
    {
        var ledger = new LockInLedger();
        LockedIn(ledger);
        Assert.IsTrue(ledger.TryBeginEdit(Exchange));
        ledger.EndEdit(Exchange, unconfirmed: true);
        var payment = ledger.TakeOwed(Exchange).Single();

        // The other side calls it off while the refund is being saved: nothing more to refund
        ledger.Cancelled(Exchange);
        Assert.AreEqual(0, ledger.OwedCount(Exchange));

        ledger.RefundFailed(Exchange, payment);

        Assert.AreEqual(1, ledger.OwedCount(Exchange), "The refund that failed is owed, once");
    }

    #endregion

    #region The payment's refund

    private (CombatService service, CharacterEdit character) Setup()
    {
        var provider = InitServices();
        var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.ActionPoints.Available = 6;
        character.Fatigue.Value = 10;
        return (provider.GetRequiredService<CombatService>(), character);
    }

    [TestMethod]
    public void Refund_Attack_RestoresApFatAndActionCount()
    {
        var (service, c) = Setup();
        var attack = Attack(apBoost: 1);
        service.PayAttackCost(c, attack);
        var payment = LockInPayment.ForAttack(c.Id, attack);

        payment.Refund(service, c);

        Assert.AreEqual(6, c.ActionPoints.Available);
        Assert.AreEqual(10, c.Fatigue.Value);
        Assert.AreEqual(0, c.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    public void Refund_AttackThatEndedParryMode_GivesParryModeBack()
    {
        var (service, c) = Setup();
        service.EnterParryMode(c, "Swords", ActionCost.For(ActionCostType.OneAPOneFat));
        var attack = Attack();
        service.PayAttackCost(c, attack);
        var payment = LockInPayment.ForAttack(c.Id, attack);
        attack.ParryModeSkillName = null;

        payment.Refund(service, c);

        Assert.IsTrue(CombatStanceBehavior.IsInParryMode(c));
        Assert.AreEqual("Swords", CombatStanceBehavior.GetParrySkillName(c));
    }

    [TestMethod]
    public void Refund_Defense_RestoresApFatAndActionCount()
    {
        var (service, c) = Setup();
        var dodge = Dodge(apBoost: 1);
        Assert.IsTrue(service.PayDefenseCost(c, dodge));
        var payment = LockInPayment.ForDefense(c.Id, dodge);

        payment.Refund(service, c);

        Assert.AreEqual(6, c.ActionPoints.Available);
        Assert.AreEqual(10, c.Fatigue.Value);
        Assert.AreEqual(0, c.ActionPoints.ActionsTakenThisRound);
        Assert.IsNull(payment.Attack);
        Assert.AreEqual(DefenseType.Dodge, payment.Defense!.DefenseType);
    }

    #endregion
}
