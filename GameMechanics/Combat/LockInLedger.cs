using System;
using System.Collections.Generic;
using System.Linq;
using GameMechanics.Messaging;

namespace GameMechanics.Combat;

/// <summary>
/// One payment for a locked-in side of a targeted exchange (an attack or a defense): what was
/// charged, copied when it was paid (the cost fields and the parry mode it ended), so a later
/// change to the data the exchange carries can't change the refund.
/// </summary>
public sealed class LockInPayment
{
    private LockInPayment(int characterId, TargetingAttackerData? attack, TargetingDefenderData? defense)
    {
        CharacterId = characterId;
        Attack = attack;
        Defense = defense;
    }

    /// <summary>The attack as <see cref="CombatService.PayAttackCost"/> charged it.</summary>
    public static LockInPayment ForAttack(int characterId, TargetingAttackerData paid) =>
        new(characterId, new TargetingAttackerData
        {
            ActionCostType = paid.ActionCostType,
            APBoost = paid.APBoost,
            FATBoost = paid.FATBoost,
            ParryModeSkillName = paid.ParryModeSkillName
        }, null);

    /// <summary>The defense as <see cref="CombatService.PayDefenseCost"/> charged it.</summary>
    public static LockInPayment ForDefense(int characterId, TargetingDefenderData paid) =>
        new(characterId, null, new TargetingDefenderData
        {
            DefenseType = paid.DefenseType,
            IsInParryMode = paid.IsInParryMode,
            DefenseCostType = paid.DefenseCostType,
            APBoost = paid.APBoost,
            FATBoost = paid.FATBoost,
            ParryModeSkillName = paid.ParryModeSkillName
        });

    /// <summary>The character that paid.</summary>
    public int CharacterId { get; }

    /// <summary>The attack's cost, for an attacker's payment; otherwise null.</summary>
    public TargetingAttackerData? Attack { get; }

    /// <summary>The defense's cost, for a defender's payment; otherwise null.</summary>
    public TargetingDefenderData? Defense { get; }

    /// <summary>
    /// Gives the payment back to <paramref name="character"/> in memory (and the parry mode it
    /// ended); the caller saves it.
    /// </summary>
    public void Refund(CombatService combat, CharacterEdit character)
    {
        if (Attack != null)
            combat.RefundAttackCost(character, Attack);
        else if (Defense != null)
            combat.RefundDefenseCost(character, Defense);
    }
}

/// <summary>
/// What a page has paid for its side of each targeted exchange, and what it owes back (the Play
/// page, for its character as attacker or defender). Each lock-in that charged is its own
/// <see cref="LockInPayment"/>: the payment of the side confirmed now is <em>active</em> (spent
/// if the exchange resolves), and an unlocked or called-off side's payment is <em>owed</em>
/// until its refund is saved; a refund that fails is owed again, to retry. A lock-in or an edit
/// is one at a time per exchange, and waits for a refund of the exchange being saved
/// (<see cref="IsBusy"/>): a second click while one is being saved is turned away. The page pays and saves (<see cref="CombatService"/>, its character owner)
/// and reports back; this class only keeps the books.
/// </summary>
public sealed class LockInLedger
{
    private sealed class Exchange
    {
        public bool Busy;
        public bool Ended;
        public LockInPayment? Active;
        public readonly List<LockInPayment> Owed = [];
        public readonly HashSet<LockInPayment> Refunding = [];
    }

    private readonly Dictionary<Guid, Exchange> _exchanges = [];
    private readonly object _lock = new();

    private Exchange For(Guid interactionId)
    {
        if (!_exchanges.TryGetValue(interactionId, out var exchange))
            _exchanges[interactionId] = exchange = new Exchange();
        return exchange;
    }

    /// <summary>
    /// A lock-in or an edit of the exchange, or a refund of one of its payments, is being saved.
    /// </summary>
    public bool IsBusy(Guid interactionId)
    {
        lock (_lock)
            return _exchanges.TryGetValue(interactionId, out var e) && (e.Busy || e.Refunding.Count > 0);
    }

    /// <summary>
    /// Starts a lock-in. False, and nothing started, while another lock-in or edit of the
    /// exchange, or a refund of one of its payments, is being saved, or once it was resolved or
    /// called off.
    /// </summary>
    public bool TryBeginLockIn(Guid interactionId)
    {
        lock (_lock)
        {
            var e = For(interactionId);
            if (e.Busy || e.Refunding.Count > 0 || e.Ended) return false;
            e.Busy = true;
            return true;
        }
    }

    /// <summary>
    /// The lock-in's payment was saved (<paramref name="payment"/>, or null when it cost
    /// nothing). True when the exchange is still open: confirm the side. False when it was called
    /// off meanwhile: the payment is owed, refund it (<see cref="TakeOwed"/>).
    /// </summary>
    public bool EndLockIn(Guid interactionId, LockInPayment? payment)
    {
        lock (_lock)
        {
            var e = For(interactionId);
            e.Busy = false;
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

    /// <summary>The lock-in was refused or its payment wasn't saved: nothing was charged.</summary>
    public void AbortLockIn(Guid interactionId)
    {
        lock (_lock)
            For(interactionId).Busy = false;
    }

    /// <summary>
    /// Starts an edit of a locked-in side (unconfirming it). False while a lock-in or another
    /// edit of the exchange, or a refund of one of its payments, is being saved.
    /// </summary>
    public bool TryBeginEdit(Guid interactionId)
    {
        lock (_lock)
        {
            var e = For(interactionId);
            if (e.Busy || e.Refunding.Count > 0) return false;
            e.Busy = true;
            return true;
        }
    }

    /// <summary>
    /// The edit is done. <paramref name="unconfirmed"/>: the side is no longer confirmed (the
    /// exchange didn't resolve first), so its payment is owed. When the exchange resolved first,
    /// the payment was spent on it.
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
    /// The exchange was called off: the confirmed side's payment is owed. A lock-in still being
    /// saved finds out when it ends (<see cref="EndLockIn"/>).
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

    /// <summary>The exchange resolved: the confirmed side's payment was spent on it.</summary>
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
    public IReadOnlyList<LockInPayment> TakeOwed(Guid interactionId)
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
    public void RefundSaved(Guid interactionId, LockInPayment payment)
    {
        lock (_lock)
            if (_exchanges.TryGetValue(interactionId, out var e))
                e.Refunding.Remove(payment);
    }

    /// <summary>The refund of <paramref name="payment"/> wasn't saved: it is owed again.</summary>
    public void RefundFailed(Guid interactionId, LockInPayment payment)
    {
        lock (_lock)
        {
            var e = For(interactionId);
            if (e.Refunding.Remove(payment))
                e.Owed.Add(payment);
        }
    }

    /// <summary>The exchanges with payments owed and not being refunded (to retry them).</summary>
    public IReadOnlyList<Guid> ExchangesOwed()
    {
        lock (_lock)
            return _exchanges.Where(kv => kv.Value.Owed.Count > 0).Select(kv => kv.Key).ToList();
    }

    /// <summary>Payments owed and not being refunded.</summary>
    public int OwedCount(Guid interactionId)
    {
        lock (_lock)
            return _exchanges.TryGetValue(interactionId, out var e) ? e.Owed.Count : 0;
    }

    /// <summary>The confirmed side's payment, or null.</summary>
    public LockInPayment? Active(Guid interactionId)
    {
        lock (_lock)
            return _exchanges.TryGetValue(interactionId, out var e) ? e.Active : null;
    }
}
