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
/// <remarks>
/// Only exchanges the host has started a lock-in on are tracked, and one is forgotten once it has
/// ended (resolved or called off) with nothing owed or being refunded.
/// </remarks>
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

    // An ended exchange with nothing left to do is forgotten
    private void Tidy(Guid interactionId, Exchange e)
    {
        if (e.Ended && !e.Busy && e.Active == null && e.Owed.Count == 0 && e.Refunding.Count == 0)
            _exchanges.Remove(interactionId);
    }

    /// <summary>Exchanges tracked now (started here and not yet settled).</summary>
    public int TrackedCount
    {
        get { lock (_lock) return _exchanges.Count; }
    }

    /// <summary>A lock-in or an edit of the exchange's defense is being saved.</summary>
    public bool IsBusy(Guid interactionId)
    {
        lock (_lock)
            return _exchanges.TryGetValue(interactionId, out var e) && e.Busy;
    }

    /// <summary>The exchange resolved or was called off, and something is still owed or being refunded.</summary>
    public bool IsEnded(Guid interactionId)
    {
        lock (_lock)
            return _exchanges.TryGetValue(interactionId, out var e) && e.Ended;
    }

    /// <summary>
    /// Starts a lock-in. False, and nothing started, while another lock-in or edit of the exchange
    /// is running, or once it ended with a refund still outstanding. (An exchange that ended with
    /// nothing owed is forgotten: the host checks the exchange's own state before a lock-in.)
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
                Tidy(interactionId, e);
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
        {
            if (!_exchanges.TryGetValue(interactionId, out var e)) return;
            e.Busy = false;
            Tidy(interactionId, e);
        }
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
            if (!_exchanges.TryGetValue(interactionId, out var e)) return;
            e.Busy = false;
            if (unconfirmed && e.Active != null)
            {
                e.Owed.Add(e.Active);
                e.Active = null;
            }
            Tidy(interactionId, e);
        }
    }

    /// <summary>
    /// The attacker called the exchange off: the confirmed defense's payment is owed. A lock-in
    /// still being saved finds out when it ends (<see cref="EndLockIn"/>). An exchange this
    /// ledger doesn't track is ignored.
    /// </summary>
    public void Cancelled(Guid interactionId)
    {
        lock (_lock)
        {
            if (!_exchanges.TryGetValue(interactionId, out var e)) return;
            e.Ended = true;
            if (e.Active != null)
            {
                e.Owed.Add(e.Active);
                e.Active = null;
            }
            Tidy(interactionId, e);
        }
    }

    /// <summary>
    /// The exchange resolved: the confirmed defense's payment was spent on it. An exchange this
    /// ledger doesn't track is ignored.
    /// </summary>
    public void Resolved(Guid interactionId)
    {
        lock (_lock)
        {
            if (!_exchanges.TryGetValue(interactionId, out var e)) return;
            e.Ended = true;
            e.Active = null;
            Tidy(interactionId, e);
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
        {
            if (!_exchanges.TryGetValue(interactionId, out var e)) return;
            e.Refunding.Remove(payment);
            Tidy(interactionId, e);
        }
    }

    /// <summary>The refund of <paramref name="payment"/> failed: it is owed again.</summary>
    public void RefundFailed(Guid interactionId, DefensePayment payment)
    {
        lock (_lock)
        {
            if (_exchanges.TryGetValue(interactionId, out var e) && e.Refunding.Remove(payment))
                e.Owed.Add(payment);
        }
    }

    /// <summary>Payments owed and not being refunded.</summary>
    public int OwedCount(Guid interactionId)
    {
        lock (_lock)
            return _exchanges.TryGetValue(interactionId, out var e) ? e.Owed.Count : 0;
    }

    /// <summary>The exchanges with payments owed and not being refunded (to try again).</summary>
    public IReadOnlyList<Guid> ExchangesOwing()
    {
        lock (_lock)
            return _exchanges.Where(x => x.Value.Owed.Count > 0).Select(x => x.Key).ToList();
    }

    /// <summary>
    /// Open exchanges whose confirmed defense was paid here, and no lock-in or edit is running:
    /// what a host leaving the table unlocks and refunds.
    /// </summary>
    public IReadOnlyList<Guid> OpenPaidExchanges()
    {
        lock (_lock)
            return _exchanges.Where(x => !x.Value.Ended && !x.Value.Busy && x.Value.Active != null)
                .Select(x => x.Key).ToList();
    }

    /// <summary>The confirmed defense's payment, or null.</summary>
    public DefensePayment? Active(Guid interactionId)
    {
        lock (_lock)
            return _exchanges.TryGetValue(interactionId, out var e) ? e.Active : null;
    }
}
