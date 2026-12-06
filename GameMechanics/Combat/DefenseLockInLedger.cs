using System;
using System.Collections.Generic;
using System.Linq;
using GameMechanics.Messaging;

namespace GameMechanics.Combat;

/// <summary>
/// One payment for a locked-in defense: the defender and what was charged (a copy of the
/// defense's cost fields and the parry mode it ended, so a later change to the defense the
/// exchange carries can't change the refund).
/// </summary>
public sealed class DefensePayment
{
    internal DefensePayment(int defenderId, TargetingDefenderData paid)
    {
        DefenderId = defenderId;
        Cost = new TargetingDefenderData
        {
            DefenseType = paid.DefenseType,
            IsInParryMode = paid.IsInParryMode,
            DefenseCostType = paid.DefenseCostType,
            APBoost = paid.APBoost,
            FATBoost = paid.FATBoost,
            ParryModeSkillName = paid.ParryModeSkillName
        };
    }

    public int DefenderId { get; }

    /// <summary>What to refund (<see cref="TargetedDefenseService.RefundAsync"/>).</summary>
    public TargetingDefenderData Cost { get; }
}

/// <summary>
/// What a host defending characters it doesn't own (the GM table defending NPCs) has paid for
/// each exchange, and what it owes back. Each lock-in that charged is its own
/// <see cref="DefensePayment"/>: the payment of the defense that is confirmed now is
/// <em>active</em> (spent if the exchange resolves), and an unlocked or called-off defense's
/// payment is <em>owed</em> until its refund is saved. A lock-in or an edit is one at a time per
/// exchange (<see cref="IsBusy"/>): a second click, or a change to the defense, while one is
/// being saved is turned away. The host does the saving
/// (<see cref="TargetedDefenseService"/>) and reports back; this class only keeps the books.
/// </summary>
public sealed class DefenseLockInLedger
{
    private sealed class Exchange
    {
        public bool Busy;
        public bool Ended;
        public DefensePayment? Active;
        public readonly List<DefensePayment> Owed = [];
        public readonly HashSet<DefensePayment> Refunding = [];
    }

    private readonly Dictionary<Guid, Exchange> _exchanges = [];
    private readonly object _lock = new();

    private Exchange For(Guid interactionId)
    {
        if (!_exchanges.TryGetValue(interactionId, out var exchange))
            _exchanges[interactionId] = exchange = new Exchange();
        return exchange;
    }

    /// <summary>A lock-in or an edit of the exchange's defense is being saved.</summary>
    public bool IsBusy(Guid interactionId)
    {
        lock (_lock)
            return _exchanges.TryGetValue(interactionId, out var e) && e.Busy;
    }

    /// <summary>
    /// Starts a lock-in. False, and nothing started, while another lock-in or edit of the exchange
    /// is running, or once it was resolved or called off.
    /// </summary>
    public bool TryBeginLockIn(Guid interactionId)
    {
        lock (_lock)
        {
            var e = For(interactionId);
            if (e.Busy || e.Ended) return false;
            e.Busy = true;
            return true;
        }
    }

    /// <summary>
    /// The lock-in was saved: <paramref name="paid"/> is the defense as charged (its
    /// <see cref="TargetingDefenderData.ParryModeSkillName"/> set), or null when it cost nothing.
    /// Returns true when the exchange is still open: confirm the defense. Returns false when it
    /// was called off meanwhile: the payment is owed, refund it (<see cref="TakeOwed"/>).
    /// </summary>
    public bool EndLockIn(Guid interactionId, int defenderId, TargetingDefenderData? paid)
    {
        lock (_lock)
        {
            var e = For(interactionId);
            e.Busy = false;
            var payment = paid is null ? null : new DefensePayment(defenderId, paid);
            if (e.Ended)
            {
                if (payment != null) e.Owed.Add(payment);
                return false;
            }
            if (e.Active != null) e.Owed.Add(e.Active); // (not expected: an edit makes it owed first)
            e.Active = payment;
            return true;
        }
    }

    /// <summary>The lock-in failed or was refused: nothing was charged.</summary>
    public void AbortLockIn(Guid interactionId)
    {
        lock (_lock)
            For(interactionId).Busy = false;
    }

    /// <summary>
    /// Starts an edit of a locked-in defense (unconfirming it). False while a lock-in or another
    /// edit of the exchange is running.
    /// </summary>
    public bool TryBeginEdit(Guid interactionId)
    {
        lock (_lock)
        {
            var e = For(interactionId);
            if (e.Busy) return false;
            e.Busy = true;
            return true;
        }
    }

    /// <summary>
    /// The edit is done. <paramref name="unconfirmed"/>: the defense is no longer confirmed (it
    /// didn't resolve first), so its payment is owed. When the exchange resolved first, the
    /// payment was spent on it.
    /// </summary>
    public void EndEdit(Guid interactionId, bool unconfirmed)
    {
        lock (_lock)
        {
            var e = For(interactionId);
            e.Busy = false;
            if (unconfirmed && e.Active != null)
            {
                e.Owed.Add(e.Active);
                e.Active = null;
            }
        }
    }

    /// <summary>
    /// The attacker called the exchange off: the confirmed defense's payment is owed. A lock-in
    /// still being saved finds out when it ends (<see cref="EndLockIn"/>).
    /// </summary>
    public void Cancelled(Guid interactionId)
    {
        lock (_lock)
        {
            var e = For(interactionId);
            e.Ended = true;
            if (e.Active != null)
            {
                e.Owed.Add(e.Active);
                e.Active = null;
            }
        }
    }

    /// <summary>The exchange resolved: the confirmed defense's payment was spent on it.</summary>
    public void Resolved(Guid interactionId)
    {
        lock (_lock)
        {
            var e = For(interactionId);
            e.Ended = true;
            e.Active = null;
        }
    }

    /// <summary>
    /// The payments to refund now; each is handed out once (until <see cref="RefundFailed"/>
    /// gives it back), so two callers don't refund it twice.
    /// </summary>
    public IReadOnlyList<DefensePayment> TakeOwed(Guid interactionId)
    {
        lock (_lock)
        {
            if (!_exchanges.TryGetValue(interactionId, out var e) || e.Owed.Count == 0)
                return [];
            var taken = e.Owed.ToList();
            e.Owed.Clear();
            foreach (var p in taken) e.Refunding.Add(p);
            return taken;
        }
    }

    /// <summary>The refund of <paramref name="payment"/> was saved.</summary>
    public void RefundSaved(Guid interactionId, DefensePayment payment)
    {
        lock (_lock)
            if (_exchanges.TryGetValue(interactionId, out var e))
                e.Refunding.Remove(payment);
    }

    /// <summary>The refund of <paramref name="payment"/> failed: it is owed again.</summary>
    public void RefundFailed(Guid interactionId, DefensePayment payment)
    {
        lock (_lock)
        {
            var e = For(interactionId);
            if (e.Refunding.Remove(payment))
                e.Owed.Add(payment);
        }
    }

    /// <summary>Payments owed and not being refunded.</summary>
    public int OwedCount(Guid interactionId)
    {
        lock (_lock)
            return _exchanges.TryGetValue(interactionId, out var e) ? e.Owed.Count : 0;
    }

    /// <summary>The confirmed defense's payment, or null.</summary>
    public DefensePayment? Active(Guid interactionId)
    {
        lock (_lock)
            return _exchanges.TryGetValue(interactionId, out var e) ? e.Active : null;
    }
}
