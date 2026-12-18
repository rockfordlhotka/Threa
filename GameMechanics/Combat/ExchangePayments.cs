using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Messaging;
using GameMechanics.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Threa.Dal;

namespace GameMechanics.Combat;

/// <summary>A side of a targeted exchange.</summary>
public enum ExchangeSide
{
    Attacker,
    Defender
}

/// <summary>How a lock-in ended (<see cref="ExchangePayments.LockInAttackAsync"/>, <see cref="ExchangePayments.LockInDefenseAsync"/>).</summary>
public enum LockInStatus
{
    /// <summary>The side is locked in (paid, or free); also when it already was.</summary>
    Confirmed,
    /// <summary>The character can't make the action as stored now (the message says why): nothing was charged.</summary>
    Refused,
    /// <summary>The exchange resolved or was called off first: nothing stays charged.</summary>
    Ended
}

/// <summary>
/// A lock-in: whether the side is locked in, why not, and whether this lock-in charged it. Ended after charging (the
/// exchange was called off as the lock-in resolved it: stage 19's map read again) has <c>RefundOwed</c>: the charge is
/// owed back, and the exchange's settling gives it back (at once, or retried if that save fails): it isn't given back
/// yet when this returns. (The character was loaded and saved in a scope of the exchange's own: reload it to show it.)
/// </summary>
public sealed record LockInResult(LockInStatus Status, string? Message, bool Paid, bool RefundOwed = false)
{
    public bool Confirmed => Status == LockInStatus.Confirmed;
}

/// <summary>
/// An unlock or a cancel: whether it happened (false: the exchange resolved first, or had already
/// ended), and a message for the user, or null (a refund that couldn't be saved yet and will be
/// retried; a payment spent because the exchange resolved first).
/// </summary>
public sealed record ExchangeStepResult(bool Done, string? Message);

/// <summary>Whether a resolved exchange's result was applied (<see cref="ExchangePayments.ApplyHitAsync"/>, <see cref="ExchangePayments.ApplyAttackerAftermathAsync"/>).</summary>
public enum ResultStatus
{
    /// <summary>Applied now.</summary>
    Applied,
    /// <summary>It was applied before (a second click): nothing more happened.</summary>
    AlreadyApplied,
    /// <summary>The exchange isn't resolved, or is no longer known (an app restart): nothing was applied.</summary>
    Unavailable
}

/// <summary>A hit applied to the defender: whether it was, and what it did (when it was). (Reload the defender to show it.)</summary>
public sealed record AcceptedHit(ResultStatus Status, HitOutcome? Outcome)
{
    /// <summary>The message for <see cref="ResultStatus.Unavailable"/>.</summary>
    public const string UnavailableMessage = "This exchange is no longer available, so its result wasn't applied.";
}

/// <summary>The attacker's side of a resolved exchange: whether it was applied, what happened, and the rounds used. (Reload the attacker to show it.)</summary>
public sealed record AttackerAftermath(ResultStatus Status, AttackerOutcome? Outcome, int AmmoConsumed);

/// <summary>
/// The one owner of what the sides of targeted exchanges pay (design/TARGETED_EXCHANGE.md). A
/// lock-in pays on the character as stored (load, <see cref="CombatService"/> pay, save, in one
/// <see cref="IUnitOfWork"/>) and only then confirms the side with the
/// <see cref="ITargetingInteractionManager"/>. What a side paid is refunded exactly once when it
/// is unconfirmed (an edit), or the exchange is called off; a resolved exchange keeps it. A
/// refund is made on the stored character as whoever paid (their principal), whatever page is or
/// isn't open, and one that fails stays owed and is tried again on the exchange's next step and
/// every <see cref="RetryInterval"/>. Each change is published as a
/// <see cref="CharacterUpdateMessage"/>, so the page showing the character reloads it. Applying a
/// resolved exchange to its characters (the hit, the attacker's aftermath) is done here too, once.
/// </summary>
/// <remarks>
/// No business object leaves this class: each was loaded in a DI scope that is gone once the step
/// is done (reading it would fail), so callers reload what they show.
/// A singleton: the books are in memory, as the exchanges are. Every step on an exchange runs
/// one at a time (its gate); the manager's changes (<see cref="ITargetingInteractionManager.InteractionChanged"/>)
/// only move payments in the books and start the refunds. Each step on a character runs in its
/// own DI scope as the principal given (the caller's, or the payer's for a refund), away from the
/// caller's async flow (its HTTP request or unit of work). An app restart loses the exchanges and
/// these books: what was paid for an exchange still open stays spent.
/// </remarks>
public sealed class ExchangePayments : IDisposable
{
    private sealed class Payment
    {
        public required int CharacterId { get; init; }
        public required Guid TableId { get; init; }
        public required Guid InteractionId { get; init; }
        public required IPrincipal Payer { get; init; }
        /// <summary>The attack as charged (cost fields and the parry mode it ended), for an attacker.</summary>
        public TargetingAttackerData? Attack { get; init; }
        /// <summary>The defense as charged, for a defender.</summary>
        public TargetingDefenderData? Defense { get; init; }
    }

    private sealed class Books
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        /// <summary>The confirmed attack's payment (spent if the exchange resolves).</summary>
        public Payment? Attack;
        /// <summary>The confirmed defense's payment.</summary>
        public Payment? Defense;
        /// <summary>Payments to give back (an unconfirmed side's, a called-off exchange's).</summary>
        public readonly List<Payment> Owed = [];
        public bool Ended;
        public bool HitApplied;
        public bool AftermathApplied;
        /// <summary>
        /// The resolved exchange, kept until its hit and the attacker's aftermath are both applied
        /// (or <see cref="ResultRetention"/> has passed): the manager forgets a resolved exchange
        /// after a few minutes, and Accept Damage can come later.
        /// </summary>
        public TargetingInteraction? Resolved;
        public DateTime EndedAt;
        /// <summary>Who locked in the attack / the defense: the result is applied to that side as them.</summary>
        public IPrincipal? AttackActor;
        public IPrincipal? DefenseActor;
        /// <summary>The hit and the attacker's aftermath as applied (returned again to a later call).</summary>
        public AcceptedHit? Hit;
        public AttackerAftermath? Aftermath;
    }

    /// <summary>Marks this owner's character update messages.</summary>
    public const string SourceId = "exchange-payments";

    /// <summary>The message for a refund that couldn't be stored yet (it is retried).</summary>
    public const string RefundOwedMessage = "A refund couldn't be saved yet; it will be tried again.";

    /// <summary>The description of a refund's character update message.</summary>
    public const string RefundedDescription = "Refunded an exchange's cost";

    /// <summary>
    /// A character update message saying this owner stored a refund (a page showing
    /// <see cref="RefundOwedMessage"/> can take it down).
    /// </summary>
    public static bool IsRefund(CharacterUpdateMessage message) =>
        message.SourceId == SourceId && message.Description == RefundedDescription;

    private readonly ITargetingInteractionManager _targeting;
    private readonly IServiceScopeFactory _scopes;
    private readonly ITimeEventPublisher _publisher;
    private readonly IActivityLogService _activityLog;
    private readonly ILogger<ExchangePayments> _logger;
    private readonly Dictionary<Guid, Books> _books = [];
    private readonly object _lock = new();
    private readonly CancellationTokenSource _stop = new();
    private int _sweeping;

    public ExchangePayments(
        ITargetingInteractionManager targeting,
        IServiceScopeFactory scopes,
        ITimeEventPublisher publisher,
        IActivityLogService activityLog,
        ILogger<ExchangePayments> logger)
    {
        _targeting = targeting;
        _scopes = scopes;
        _publisher = publisher;
        _activityLog = activityLog;
        _logger = logger;
        _targeting.InteractionChanged += OnInteractionChanged;
    }

    /// <summary>How often refunds still owed are tried again, and finished exchanges forgotten.</summary>
    public TimeSpan RetryInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a resolved exchange's result can still be applied after it resolved.</summary>
    public TimeSpan ResultRetention { get; set; } = TimeSpan.FromHours(12);

    #region Lock-in

    /// <summary>
    /// Locks in the attack: checks it against the attacker as stored (the rounds it needs loaded,
    /// the AP and FAT), pays (<see cref="CombatService.PayAttackCost"/>, which ends parry mode) and
    /// saves in one unit of work as <paramref name="caller"/>, then confirms
    /// <paramref name="attack"/> (default: the exchange's attack now). Locking in a side already
    /// locked in does nothing. A refusal charges nothing and leaves the side unconfirmed; an
    /// exchange called off while the payment was saved gets it back.
    /// </summary>
    /// <exception cref="Exception">Loading or saving the attacker failed: nothing was charged.</exception>
    public async Task<LockInResult> LockInAttackAsync(IPrincipal caller, Guid interactionId, TargetingAttackerData? attack = null)
    {
        var books = BooksFor(interactionId);
        await books.Gate.WaitAsync();
        try
        {
            await SettleLockedAsync(books);
            var interaction = _targeting.GetInteraction(interactionId);
            if (interaction is null || IsFinished(interaction))
                return Ended(interaction);
            if (interaction.AttackerConfirmed)
                return new LockInResult(LockInStatus.Confirmed, null, false);

            var data = attack ?? interaction.AttackerData;
            // A power attack is cast, not locked in (StartPowerAttackAsync confirms it, paid)
            if (data.ActionType == TargetingActionType.PowerAttack || interaction.AttackerData.ActionType == TargetingActionType.PowerAttack)
                return new LockInResult(LockInStatus.Refused, PowerAttackFixedMessage, false);
            // Stage 17: a melee attack is checked again with the tokens as they are now (below: they may have moved
            // since it was built; stage 19 checks everything again at resolution); a GM's allowance and a blind attack
            // at a spot aren't
            var recheck = data.ActionType == TargetingActionType.MeleeAttack && !data.FiredBlind && !data.MapOverride;
            // The battle map refuses it (a melee weapon switched on the panel to one that doesn't reach), and the GM
            // hasn't allowed it
            if (!recheck && data.IsRefusedByMap)
                return new LockInResult(LockInStatus.Refused, data.MapRefusal, false);
            // A ranged attack fires only with the rounds it needs loaded
            if (!data.HasEnoughAmmo)
                return new LockInResult(LockInStatus.Refused,
                    $"Not enough ammo loaded for this attack ({data.RoundsNeeded} rounds needed, {data.CurrentLoadedAmmo} loaded).", false);

            var refusal = await RunAsAsync(caller, sp => InUnit(sp, async (portal, combat) =>
            {
                var stored = await portal.FetchAsync(interaction.AttackerId);
                if (await ActingForRefusalAsync(sp, stored, interaction.TableId) is { } notYours)
                    return notYours;
                if (recheck)
                {
                    // The map now; when it can't tell (no map up, a token gone), what it said when built stands
                    var facts = await sp.GetRequiredService<Map.MapQueries>()
                        .GetFactsAsync(interaction.TableId, interaction.AttackerId, interaction.DefenderId);
                    if (facts.Known)
                        data = data.WithMeleeFacts(facts);
                    if (data.IsRefusedByMap)
                        return data.MapRefusal;
                }
                if (!combat.CanPayAttackCost(stored, data))
                    return FullRoundActions.HeldRefusal(stored) ?? "Not enough AP or FAT left for this attack.";
                combat.PayAttackCost(stored, data);
                _ = await stored.SaveAsync();
                return (string?)null;
            }));
            if (refusal != null)
                return new LockInResult(LockInStatus.Refused, refusal, false);

            var payment = new Payment
            {
                CharacterId = interaction.AttackerId,
                TableId = interaction.TableId,
                InteractionId = interaction.InteractionId,
                Payer = caller,
                Attack = new TargetingAttackerData
                {
                    ActionCostType = data.ActionCostType,
                    APBoost = data.APBoost,
                    FATBoost = data.FATBoost,
                    ParryModeSkillName = data.ParryModeSkillName
                }
            };
            return await ConfirmPaidAsync(books, interaction, ExchangeSide.Attacker, payment, caller,
                () => _targeting.UpdateAttackerDataAsync(interactionId, data, isConfirmed: true));
        }
        finally
        {
            books.Gate.Release();
        }
    }

    /// <summary>
    /// Starts a power attack's exchange (design/POWERS.md "Built (stage 5a)"): the power was cast, paid and rolled
    /// already (<see cref="Powers.PowerCastingService"/>), so its side is confirmed at once with nothing to refund (a
    /// called-off exchange leaves the cast spent, decision 3) and can't be unlocked; the result is applied to the attacker
    /// as <paramref name="caller"/>. The target then defends as against any attack.
    /// </summary>
    public async Task<(TargetingInteraction Interaction, int QueuePosition)> StartPowerAttackAsync(IPrincipal caller,
        Guid tableId, int attackerId, string attackerName, int defenderId, string defenderName, TargetingAttackerData attack)
    {
        if (attack.ActionType != TargetingActionType.PowerAttack || attack.PowerAttack is null)
            throw new ArgumentException("Only a cast power attack starts this way.", nameof(attack));
        var (interaction, queuePosition) = await _targeting.StartInteractionAsync(tableId, attackerId, attackerName,
            defenderId, defenderName, attack);
        var books = BooksFor(interaction.InteractionId);
        await books.Gate.WaitAsync();
        try
        {
            lock (_lock)
                books.AttackActor = caller;
            await _targeting.UpdateAttackerDataAsync(interaction.InteractionId, attack, isConfirmed: true);
        }
        catch
        {
            // Not confirmed: nothing could ever confirm it (a power attack isn't locked in), so it is called off and the
            // caller tells the GM; whatever confirmed it anyway stands (the manager ignores a cancel once resolved)
            if (_targeting.GetInteraction(interaction.InteractionId) is { AttackerConfirmed: false })
                await _targeting.CancelAsync(interaction.InteractionId, "The cast couldn't reach its target.");
            throw;
        }
        finally
        {
            books.Gate.Release();
        }
        return (_targeting.GetInteraction(interaction.InteractionId) ?? interaction, queuePosition);
    }

    /// <summary>A power attack's side can't be locked in or unlocked: it was cast (stage 5a).</summary>
    public const string PowerAttackFixedMessage = "This power was already cast: its side of the exchange can't change.";

    /// <summary>An instant cast as the defense can't be unlocked: it was cast (stage 5e).</summary>
    public const string PowerDefenseFixedMessage = "The instant was already cast as the defense: it can't change.";

    /// <summary>
    /// Locks in the defense: checks it against the defender as stored
    /// (<see cref="CombatService.DefenseRefusal"/>), pays an active defense or a free parry's boost
    /// (<see cref="CombatService.PayDefenseCost"/>) and saves in one unit of work as
    /// <paramref name="caller"/>, attaches the defender's current armor, shield and skills
    /// (<see cref="CombatService.AttachDefenderEquipmentAsync"/>), then confirms that defense
    /// (<paramref name="defense"/>, default: the exchange's defense now). Locking in a side already
    /// locked in does nothing. A refusal charges and attaches nothing and leaves it unconfirmed.
    /// </summary>
    /// <exception cref="Exception">Loading or saving the defender failed: nothing was charged.</exception>
    public async Task<LockInResult> LockInDefenseAsync(IPrincipal caller, Guid interactionId, TargetingDefenderData? defense = null)
    {
        var books = BooksFor(interactionId);
        await books.Gate.WaitAsync();
        try
        {
            return await LockInDefenseLockedAsync(books, caller, interactionId, defense);
        }
        finally
        {
            books.Gate.Release();
        }
    }

    // LockInDefenseAsync's work, holding the exchange's gate
    private async Task<LockInResult> LockInDefenseLockedAsync(Books books, IPrincipal caller, Guid interactionId, TargetingDefenderData? defense)
    {
        {
            await SettleLockedAsync(books);
            var interaction = _targeting.GetInteraction(interactionId);
            if (interaction is null || IsFinished(interaction))
                return Ended(interaction);
            if (interaction.DefenderConfirmed)
                return new LockInResult(LockInStatus.Confirmed, null, false);

            var data = defense ?? interaction.DefenderData;
            if (data is null)
                return new LockInResult(LockInStatus.Refused, "Choose a defense first.", false);

            // Stage 5b: a resisted power isn't defended against: the target rolls its resistance, which costs nothing and
            // isn't an action (whatever the caller chose, it is locked in as that). ResistAS is set below from the stored target
            var resistWith = interaction.AttackerData.PowerAttack is { IsResisted: true } resisted ? resisted.ResistWith : null;
            if (resistWith != null)
                data = ResistingDefense(data);

            // Stage 5e: an instant cast as the defense is cast below, on the defender as stored; what it rolled is always
            // the server's own (never what the caller sent)
            var castsDefense = data.DefenseType == DefenseType.Power;
            data.ReactionCast = null;
            if (castsDefense && interaction.AttackerData.ActionType == TargetingActionType.Medical)
                return new LockInResult(LockInStatus.Refused, "A medical action isn't defended against.", false);
            if (castsDefense && data.Reaction is null)
                return new LockInResult(LockInStatus.Refused, "Pick the instant to cast as the defense.", false);
            // Used like a dodge: not against a ranged attack that can't be dodged (it would be paid for nothing)
            if (castsDefense && interaction.AttackerData is { ActionType: TargetingActionType.RangedAttack, IsDodgeable: false })
                return new LockInResult(LockInStatus.Refused, "This attack can't be dodged: an instant cast as the defense wouldn't count.", false);
            // Cast once the attack is locked in, so the exchange resolves on it at once: its total is never shown to an
            // attacker who could still change or call off the attack (it is never refunded)
            if (castsDefense && !interaction.AttackerConfirmed)
                return new LockInResult(LockInStatus.Refused, "Cast an instant as the defense once the attack is locked in.", false);

            // Stage 16: against an attacker the defender can't see, passive defense only (the screens offer only that;
            // this holds it whoever locks in). Read before the paying unit of work: vision isn't worked out inside one
            if (data.DefenseType != DefenseType.Passive && interaction.AttackerData.ActionType != TargetingActionType.Medical
                && await AttackerUnseenAsync(caller, interaction))
                return new LockInResult(LockInStatus.Refused, DefenseOptions.UnseenAttackerReason, false);

            // Stage 19: what the defense's map defaults were filled in from (the attack's facts as they are now, and how the
            // defender's token lies: stage 21's prone/crouching), so at resolution a value the map filled in follows the map
            // and one set by hand stays. Always the server's own reading, whatever the caller sent
            if (interaction.AttackerData is { FiredBlind: false, Map: { Known: true } factsNow } attackNow)
                data = data.AtLockIn(factsNow, attackNow.ActionType == TargetingActionType.RangedAttack
                    ? await RunAsAsync(caller, sp => DefenderPostureNowAsync(sp, interaction.TableId, interaction.DefenderId))
                    : null);

            var (refusal, paid) = await RunAsAsync(caller, sp => InUnit(sp, async (portal, combat) =>
            {
                var stored = await portal.FetchAsync(interaction.DefenderId);
                if (await ActingForRefusalAsync(sp, stored, interaction.TableId) is { } notYours)
                    return ((string?)notYours, false);
                if (CombatService.DefenseRefusal(stored, data) is { } refused)
                    return ((string?)refused, false);
                if (castsDefense)
                {
                    // Paid and rolled as a cast, whatever the roll; nothing to refund (stage 5e)
                    try
                    {
                        data.ReactionCast = await sp.GetRequiredService<Powers.PowerCastingService>().ReactAsync(stored, data.Reaction!);
                    }
                    catch (Powers.PowerCastRefusedException ex)
                    {
                        return ((string?)ex.Message, false);
                    }
                    stored = await stored.SaveAsync();
                }
                bool charged = combat.PayDefenseCost(stored, data);
                if (charged)
                    stored = await stored.SaveAsync();
                await combat.AttachDefenderEquipmentAsync(stored, data);
                if (resistWith != null)
                    (data.ResistAS, data.ResistName) = Powers.PowerResistance.AbilityScore(stored, resistWith);
                return ((string?)null, charged);
            }));
            if (refusal != null)
                return new LockInResult(LockInStatus.Refused, refusal, false);
            if (castsDefense)
                await PublishAsync(interaction.TableId, interaction.DefenderId, interaction.InteractionId,
                    $"Cast {data.ReactionCast?.PowerName} as a defense");

            var payment = !paid ? null : new Payment
            {
                CharacterId = interaction.DefenderId,
                TableId = interaction.TableId,
                InteractionId = interaction.InteractionId,
                Payer = caller,
                Defense = new TargetingDefenderData
                {
                    DefenseType = data.DefenseType,
                    IsInParryMode = data.IsInParryMode,
                    DefenseCostType = data.DefenseCostType,
                    APBoost = data.APBoost,
                    FATBoost = data.FATBoost,
                    ParryModeSkillName = data.ParryModeSkillName,
                    PaidFromHeldAP = data.PaidFromHeldAP
                }
            };
            return await ConfirmPaidAsync(books, interaction, ExchangeSide.Defender, payment, caller,
                () => _targeting.UpdateDefenderDataAsync(interactionId, data, isConfirmed: true));
        }
    }

    // The defense against a resisted power (stage 5b): passive, nothing paid, no boost, none of the map's defense
    // modifiers (cover, moving, posture, light: a resistance roll isn't dodged); its size and damage class kept
    private static TargetingDefenderData ResistingDefense(TargetingDefenderData chosen) => new()
    {
        DefenseType = DefenseType.Passive,
        DodgeAS = chosen.DodgeAS,
        Size = chosen.Size,
        DamageClass = chosen.DamageClass
    };

    // Whether the defender doesn't see the attacker on the table's map (stage 16; Map.MapQueries.AttackerUnseenAsync), as
    // the caller; false without a map, or when the caller may not read the table's map (the lock-in's own checks refuse it)
    private Task<bool> AttackerUnseenAsync(IPrincipal caller, TargetingInteraction interaction) =>
        RunAsAsync(caller, async sp =>
        {
            if (sp.GetService<Map.MapQueries>() is not { } map)
                return false;
            try
            {
                return await map.AttackerUnseenAsync(interaction.TableId, interaction.DefenderId, interaction.AttackerId);
            }
            catch (Csla.Security.SecurityException)
            {
                return false;
            }
        });

    // The payment is saved: it becomes the side's (or owed, when the exchange ended meanwhile),
    // then the side is confirmed. Holding the exchange's gate.
    private async Task<LockInResult> ConfirmPaidAsync(Books books, TargetingInteraction interaction, ExchangeSide side,
        Payment? payment, IPrincipal caller, Func<Task> confirm)
    {
        bool ended;
        lock (_lock)
        {
            ended = books.Ended;
            // The result is applied to this side as whoever locked it in
            if (side == ExchangeSide.Attacker)
                books.AttackActor = caller;
            else
                books.DefenseActor = caller;
            if (payment != null)
            {
                if (ended)
                    books.Owed.Add(payment);
                else if (side == ExchangeSide.Attacker)
                    books.Attack = payment;
                else
                    books.Defense = payment;
            }
        }
        if (payment != null)
            await PublishAsync(payment.TableId, payment.CharacterId, interaction.InteractionId, side == ExchangeSide.Attacker ? "Paid for an attack" : "Paid for a defense");

        if (ended)
        {
            // Called off while the payment was saved: give it back instead of confirming
            await SettleLockedAsync(books);
            return Ended(_targeting.GetInteraction(interaction.InteractionId) ?? interaction, refundOwed: payment != null);
        }

        try
        {
            await confirm();
        }
        catch
        {
            // The manager confirms the side before it publishes and resolves, either of which can
            // fail: a side confirmed (or an exchange resolved) anyway keeps its payment; one that
            // isn't gets it back
            var after = _targeting.GetInteraction(interaction.InteractionId);
            bool stands = after is not null && (after.State == TargetingState.Resolved
                || (after.State != TargetingState.Cancelled && IsConfirmed(after, side)));
            if (!stands)
                MoveToOwed(books, side, payment);
            await SettleLockedAsync(books);
            throw;
        }

        var now = _targeting.GetInteraction(interaction.InteractionId) ?? interaction;
        if (now.State == TargetingState.Cancelled)
        {
            // Called off before the confirmation landed (the change moved the payment to owed)
            await SettleLockedAsync(books);
            return Ended(now, refundOwed: payment != null);
        }
        if (now.State != TargetingState.Resolved && !IsConfirmed(now, side))
        {
            MoveToOwed(books, side, payment);
            await SettleLockedAsync(books);
            return new LockInResult(LockInStatus.Refused, "The lock-in didn't take; lock in again.", false);
        }
        return new LockInResult(LockInStatus.Confirmed, null, payment != null);
    }

    private void MoveToOwed(Books books, ExchangeSide side, Payment? payment)
    {
        if (payment is null) return;
        lock (_lock)
        {
            if (side == ExchangeSide.Attacker && books.Attack == payment)
                books.Attack = null;
            else if (side == ExchangeSide.Defender && books.Defense == payment)
                books.Defense = null;
            else
                return;
            books.Owed.Add(payment);
        }
    }

    /// <summary>
    /// A GM locks in a side for a character that isn't theirs only at their own table (players and
    /// NPC agents are held to their characters by the business objects' rules; an administrator may
    /// act anywhere). Null when the caller may act for <paramref name="character"/>.
    /// </summary>
    private static async Task<string?> ActingForRefusalAsync(IServiceProvider services, CharacterEdit character, Guid tableId)
    {
        var context = services.GetRequiredService<ApplicationContext>();
        var user = context.User;
        if (!ThreaPrincipal.IsStaff(user) || ThreaPrincipal.IsAdministrator(user) || ThreaPrincipal.PlayerId(user) == character.PlayerId)
            return null;
        return await AccessChecks.IsTableGameMasterAsync(context, tableId)
            ? null
            : $"Only this table's GM can lock in {character.Name}'s side.";
    }

    // `refundOwed`: this lock-in charged the side, and the exchange ended: the charge is owed back (the settling gives it)
    private static LockInResult Ended(TargetingInteraction? interaction, bool refundOwed = false) =>
        new(LockInStatus.Ended,
            interaction?.State == TargetingState.Resolved
                ? "This exchange has already resolved."
                : interaction is { CalledOffAtResolution: true, CancelReason: { } why }
                    // Stage 19: the map, read again as it came to resolve, called it off
                    ? $"This exchange was called off: {why}"
                    : "This exchange was called off.",
            false, refundOwed);

    #endregion

    #region Unlock and cancel

    /// <summary>
    /// Unlocks (edits) a locked-in side: unconfirms it first, so the exchange can't resolve on a
    /// refunded payment, then gives back what locking it in charged, on the stored character. If
    /// the exchange resolved first, the payment was spent on it. A side that isn't locked in is
    /// left as it is.
    /// </summary>
    public async Task<ExchangeStepResult> UnlockAsync(Guid interactionId, ExchangeSide side)
    {
        var books = BooksFor(interactionId);
        await books.Gate.WaitAsync();
        try
        {
            var interaction = _targeting.GetInteraction(interactionId);
            if (interaction is null || IsFinished(interaction) || !IsConfirmed(interaction, side))
            {
                await SettleLockedAsync(books);
                return interaction?.State == TargetingState.Resolved
                    ? new ExchangeStepResult(false, "The exchange resolved first: its cost was spent on it.")
                    : new ExchangeStepResult(interaction is not null && !IsFinished(interaction), OwedMessage(books));
            }
            if (side == ExchangeSide.Attacker && interaction.AttackerData.ActionType == TargetingActionType.PowerAttack)
                return new ExchangeStepResult(false, PowerAttackFixedMessage);
            if (side == ExchangeSide.Defender && interaction.DefenderData?.DefenseType == DefenseType.Power)
                return new ExchangeStepResult(false, PowerDefenseFixedMessage);

            try
            {
                // The manager's change moves the side's payment to owed
                if (side == ExchangeSide.Attacker)
                    await _targeting.UpdateAttackerDataAsync(interactionId, interaction.AttackerData, isConfirmed: false);
                else
                    await _targeting.UpdateDefenderDataAsync(interactionId, interaction.DefenderData!, isConfirmed: false);
            }
            finally
            {
                await SettleLockedAsync(books);
            }

            var now = _targeting.GetInteraction(interactionId) ?? interaction;
            return now.State == TargetingState.Resolved
                ? new ExchangeStepResult(false, "The exchange resolved first: its cost was spent on it.")
                : new ExchangeStepResult(true, OwedMessage(books));
        }
        finally
        {
            books.Gate.Release();
        }
    }

    /// <summary>
    /// Calls the exchange off (<see cref="ITargetingInteractionManager.CancelAsync"/>) and gives
    /// both sides back what they paid. False when it resolved first (it stands).
    /// </summary>
    public async Task<ExchangeStepResult> CancelAsync(Guid interactionId, string? reason)
    {
        await _targeting.CancelAsync(interactionId, reason);
        await SettleAsync(interactionId);
        var now = _targeting.GetInteraction(interactionId);
        if (now?.State == TargetingState.Resolved)
            return new ExchangeStepResult(false, "The exchange resolved first.");
        lock (_lock)
            return new ExchangeStepResult(true, _books.TryGetValue(interactionId, out var books) ? OwedMessageUnlocked(books) : null);
    }

    /// <summary>
    /// Gives back what the exchange owes now (waiting for a step already running on it). A refund
    /// that fails stays owed (and is retried later).
    /// </summary>
    public async Task SettleAsync(Guid interactionId)
    {
        Books? books;
        lock (_lock)
            _books.TryGetValue(interactionId, out books);
        if (books is null) return;
        await books.Gate.WaitAsync();
        try
        {
            await SettleLockedAsync(books);
        }
        finally
        {
            books.Gate.Release();
        }
    }

    /// <summary>
    /// Whether the attacker's page may call off its attack because its target became unavailable.
    /// A target hidden by the GM but still at the table: only before the attacker has locked in
    /// (Rocky 2026-12-06: nothing on the defender's side gets them out of a locked-in attack, which
    /// resolves at the latest when the round ends). A target no longer at the table (deleted,
    /// archived, removed): always; the defender didn't escape, they're no longer there.
    /// </summary>
    public static bool MayCallOffForMissingTarget(TargetingInteraction interaction, bool defenderStillAtTable) =>
        interaction.State is not (TargetingState.Resolved or TargetingState.Cancelled)
        && (!interaction.AttackerConfirmed || !defenderStillAtTable);

    /// <summary>Payments owed back for the exchange and not yet stored (refunds that failed).</summary>
    public int OwedCount(Guid interactionId)
    {
        lock (_lock)
            return _books.TryGetValue(interactionId, out var books) ? books.Owed.Count : 0;
    }

    private string? OwedMessage(Books books)
    {
        lock (_lock)
            return OwedMessageUnlocked(books);
    }

    private static string? OwedMessageUnlocked(Books books) =>
        books.Owed.Count > 0 ? RefundOwedMessage : null;

    #endregion

    #region End of round

    /// <summary>
    /// The round (or combat) is ending (Rocky 2026-12-06): every exchange still open at the table
    /// is settled before the round's processing, each on its live state under its gate (so a lock-in
    /// or unlock can't land in between):
    /// <list type="bullet">
    /// <item>the attacker has locked in and the defender is still at the table: it resolves against
    /// the defender's locked-in defense, or else a passive defense (no cost) locked in as
    /// <paramref name="gm"/>; its hit and the attacker's aftermath are applied now;</item>
    /// <item>otherwise (the attacker hasn't locked in, or the defender was deleted, archived or
    /// removed from the table) it is called off, and every payment refunded.</item>
    /// </list>
    /// A resolution is forced only when both sides are locked in at that moment. Returns a line
    /// per exchange, for the activity log.
    /// </summary>
    /// <param name="occasion">What ended, for the log: "the round ended", "combat ended".</param>
    public async Task<IReadOnlyList<string>> EndOfRoundAsync(IPrincipal gm, Guid tableId, string occasion = "the round ended")
    {
        var lines = new List<string>();
        var open = _targeting.GetOpenInteractionsForTable(tableId);
        foreach (var snapshot in open)
        {
            var id = snapshot.InteractionId;
            var books = BooksFor(id);
            await books.Gate.WaitAsync();
            try
            {
                // Whether the defender is still at the table, read now (holding the exchange's gate)
                bool defenderAtTable = await DefenderAtTableAsync(gm, tableId, snapshot.DefenderId);
                if (await EndExchangeLockedAsync(books, gm, id, defenderAtTable, occasion) is { } line)
                    lines.Add(line);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ending exchange {InteractionId} as {Occasion} failed", id, occasion);
                lines.Add($"{snapshot.AttackerName}'s attack on {snapshot.DefenderName} couldn't be settled as {occasion}.");
            }
            finally
            {
                books.Gate.Release();
            }
        }
        return lines;
    }

    // Whether the defender is at the table. A roster that can't be read (a busy database, access)
    // counts as "still there": the round must still move on, and the exchange is then settled as
    // if the defender were present (resolved or called off by the attacker's lock-in alone)
    private async Task<bool> DefenderAtTableAsync(IPrincipal gm, Guid tableId, int defenderId)
    {
        try
        {
            return await RunAsAsync(gm, async sp =>
                (await sp.GetRequiredService<IDataPortal<GamePlay.TableCharacterList>>().FetchAsync(tableId))
                    .Any(c => c.CharacterId == defenderId));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Reading who is at table {TableId} failed; treating character {CharacterId} as still there", tableId, defenderId);
            return true;
        }
    }

    // How the defender's token stands now (stage 21), for a passive defense built at the end of the round and for a defense's
    // lock-in (stage 19); null (the attack's map facts then) when it can't be read: the posture is a default, never a reason
    // to fail the round or the lock-in
    private async Task<Threa.Dal.Dto.TokenPosture?> DefenderPostureNowAsync(IServiceProvider sp, Guid tableId, int defenderId)
    {
        try
        {
            return await sp.GetRequiredService<Map.MapQueries>().PostureOfAsync(tableId, defenderId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Reading the posture of character {CharacterId} at table {TableId} failed; using the attack's map facts", defenderId, tableId);
            return null;
        }
    }

    // One exchange at the end of the round, on its live state, holding its gate
    private async Task<string?> EndExchangeLockedAsync(Books books, IPrincipal gm, Guid id, bool defenderAtTable, string occasion)
    {
        var live = _targeting.GetInteraction(id);
        if (live is null || IsFinished(live))
        {
            await SettleLockedAsync(books);
            return null;
        }
        var name = $"{live.AttackerName}'s attack on {live.DefenderName}";

        if (!defenderAtTable)
            return await CallOffLockedAsync(books, id, $"{live.DefenderName} is no longer at the table",
                $"{name} was called off as {occasion}: {live.DefenderName} is no longer at the table.");
        if (!live.AttackerConfirmed)
            return await CallOffLockedAsync(books, id, $"The attack wasn't locked in when {occasion}",
                $"{name} was called off: {occasion} before it was locked in.");

        bool defenderLockedIn = live.DefenderConfirmed;
        if (!defenderLockedIn)
        {
            TargetingDefenderData passive;
            try
            {
                passive = await RunAsAsync(gm, async sp =>
                {
                    var defender = await sp.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(live.DefenderId);
                    var options = await DefenseOptions.ForCharacterAsync(defender,
                        sp.GetRequiredService<Threa.Dal.ICharacterItemDal>(), sp.GetRequiredService<Threa.Dal.ISkillDal>());
                    // As the defender's token stands now (stage 21), not as it stood when the attack was made
                    var postureNow = await DefenderPostureNowAsync(sp, live.TableId, live.DefenderId);
                    // With the cover the map suggests against a ranged attack (design/BATTLE_MAP.md "Cover")
                    return options.Build(new DefenseChoices
                    {
                        DefenseType = DefenseType.Passive,
                        Cover = Map.MapTargeting.DefenderCover(live.AttackerData),
                        // ...and moving, when the defender's token moved this round (stage 8)
                        IsMoving = Map.MapTargeting.DefenderMoving(live.AttackerData),
                        // ...and prone or crouching, as its token stands (stage 21)
                        IsProne = Map.MapTargeting.DefenderProne(live.AttackerData, postureNow),
                        IsCrouching = Map.MapTargeting.DefenderCrouching(live.AttackerData, postureNow),
                        // (stage 19: the posture they came from, as every builder keeps it)
                        MapPostureBuiltFrom = Map.MapTargeting.DefenderPosture(live.AttackerData, postureNow),
                        // ...and the light's modifier (stage 16: dim, unseen, firing blind)
                        LightTV = Map.MapTargeting.DefenderLightTV(live.AttackerData)
                    });
                });
            }
            catch (Exception ex) when (IsNotFound(ex))
            {
                return await CallOffLockedAsync(books, id, $"{live.DefenderName} no longer exists",
                    $"{name} was called off as {occasion}: {live.DefenderName} no longer exists.");
            }
            var lockIn = await LockInDefenseLockedAsync(books, gm, id, passive);
            if (!lockIn.Confirmed && lockIn.Status != LockInStatus.Ended)
                throw new InvalidOperationException(lockIn.Message);
        }

        // Resolve only what both sides have locked in right now (a lock-in resolves on its own; this
        // covers one whose resolution failed to publish); anything else is called off
        var now = _targeting.GetInteraction(id) ?? live;
        if (!IsFinished(now))
        {
            if (now.AttackerConfirmed && now.DefenderConfirmed)
                await _targeting.ResolveInteractionAsync(id);
            else
                return await CallOffLockedAsync(books, id, $"The attack wasn't locked in when {occasion}",
                    $"{name} was called off: {occasion} before it was locked in.");
        }

        // The hit and the attacker's aftermath land before the round's processing
        await SettleLockedAsync(books);
        now = _targeting.GetInteraction(id) ?? now;
        // Stage 19: called off as it came to resolve (the map read again); its line, with the reason, is already logged
        if (now is { State: TargetingState.Cancelled, CalledOffAtResolution: true })
            return null;
        return now.State == TargetingState.Resolved
            ? $"{name} resolved as {occasion}" + (defenderLockedIn ? "." : " (passive defense).")
            : $"{name} was called off as {occasion}.";
    }

    // Calls the exchange off and gives back what it owes, holding its gate
    private async Task<string> CallOffLockedAsync(Books books, Guid id, string reason, string line)
    {
        await _targeting.CancelAsync(id, reason);
        await SettleLockedAsync(books);
        return line;
    }

    #endregion

    #region The result

    /// <summary>
    /// Applies the resolved exchange's result to its defender as stored, as <paramref name="caller"/>
    /// (<see cref="CombatService.ApplyHitAsync"/>: damage into the pending pools, wounds,
    /// durability, on-hit effects; a miss can still have broken or tested concentration), and saves
    /// when it changed anything. Once per exchange (<see cref="ResultStatus.AlreadyApplied"/> after
    /// that); <see cref="ResultStatus.Unavailable"/> when it isn't resolved or is no longer known.
    /// </summary>
    public async Task<AcceptedHit> ApplyHitAsync(IPrincipal caller, Guid interactionId)
    {
        var books = BooksFor(interactionId);
        await books.Gate.WaitAsync();
        try
        {
            return await ApplyHitLockedAsync(books, interactionId, caller);
        }
        finally
        {
            books.Gate.Release();
        }
    }

    private async Task<AcceptedHit> ApplyHitLockedAsync(Books books, Guid interactionId, IPrincipal actor)
    {
        if (books.Hit is { } applied)
            return applied with { Status = ResultStatus.AlreadyApplied };
        if (books.HitApplied)
            return new AcceptedHit(ResultStatus.AlreadyApplied, null); // dropped: the defender is gone
        if (ResolvedExchange(books, interactionId) is not { } interaction)
            return new AcceptedHit(ResultStatus.Unavailable, null);
        var outcome = await RunAsAsync(actor, sp => InUnit(sp, async (portal, combat) =>
        {
            var defender = await portal.FetchAsync(interaction.DefenderId);
            var hit = await combat.ApplyHitAsync(defender, interaction);
            if (hit.Applied || hit.ConcentrationNote != null)
                _ = await defender.SaveAsync();
            return hit;
        }));
        var result = new AcceptedHit(ResultStatus.Applied, outcome);
        lock (_lock)
        {
            books.Hit = result;
            books.HitApplied = true;
        }
        ForgetResultWhenApplied(books);
        LogHit(interaction, outcome);
        if (outcome.Applied || outcome.ConcentrationNote != null)
            await PublishAsync(interaction.TableId, interaction.DefenderId, interactionId, "Hit applied");
        return result;
    }

    /// <summary>
    /// Applies the attacker's side of the resolved exchange to the attacker as stored, as
    /// <paramref name="caller"/>: the rounds a ranged attack used (<see cref="CombatService.ConsumeAmmoAsync(TargetingInteraction)"/>)
    /// and <see cref="CombatService.ApplyAttackerAftermath"/> (concentration, treatment, the
    /// attacker's own on-hit effects, a poor Physicality check's penalty), saved when it changed.
    /// Once per exchange (<see cref="ResultStatus.AlreadyApplied"/> after that, with what was
    /// applied); <see cref="ResultStatus.Unavailable"/> when it isn't resolved or is no longer known.
    /// </summary>
    public async Task<AttackerAftermath> ApplyAttackerAftermathAsync(IPrincipal caller, Guid interactionId)
    {
        var books = BooksFor(interactionId);
        await books.Gate.WaitAsync();
        try
        {
            return await ApplyAftermathLockedAsync(books, interactionId, caller);
        }
        finally
        {
            books.Gate.Release();
        }
    }

    /// <summary>
    /// Firing blind at a spot where nothing is (stage 16, GAME_RULES_SPECIFICATION.md "Unseen Targets and
    /// Attackers": "if nothing is there, the shot misses; the GM decides what the shot could hit"): there is no
    /// defender, so no exchange; the attack is still made. As <paramref name="caller"/>, on the attacker as stored
    /// in one unit of work: it pays (<see cref="CombatService.PayAttackCost"/>, ending parry mode), taking the action
    /// ends concentration, a ranged attack uses its rounds; then the table's log says it hit nothing and the GM gets
    /// a notice (<see cref="Map.TriggerPromptQueue"/>) with the spot, theirs to say what else it could hit.
    /// </summary>
    /// <param name="spotText">Where it was aimed, for the GM ("(12, 4)").</param>
    public async Task<ExchangeStepResult> FireBlindMissAsync(IPrincipal caller, Guid tableId, int attackerId, string attackerName,
        TargetingAttackerData attack, string spotText)
    {
        if (!attack.HasEnoughAmmo)
            return new ExchangeStepResult(false,
                $"Not enough ammo loaded for this attack ({attack.RoundsNeeded} rounds needed, {attack.CurrentLoadedAmmo} loaded).");
        var (refusal, note) = await RunAsAsync(caller, sp => InUnit(sp, async (portal, combat) =>
        {
            var stored = await portal.FetchAsync(attackerId);
            if (await ActingForRefusalAsync(sp, stored, tableId) is { } notYours)
                return ((string?)notYours, (string?)null);
            if (stored.CannotActReason is { } cannotAct)
                return ($"{cannotAct}: {stored.Name} can't attack.", null);
            if (!combat.CanPayAttackCost(stored, attack))
                return (FullRoundActions.HeldRefusal(stored) ?? "Not enough AP or FAT left for this attack.", null);
            var broke = CombatService.EndConcentrationForAction(stored, "Took action");
            combat.PayAttackCost(stored, attack);
            _ = await stored.SaveAsync();
            if (attack.ActionType == TargetingActionType.RangedAttack && attack.WeaponItemId != Guid.Empty)
                await combat.ConsumeAmmoAsync(attackerId, attack.WeaponItemId, Math.Max(0, attack.CurrentLoadedAmmo - attack.RoundsNeeded));
            return ((string?)null, broke);
        }));
        if (refusal != null)
            return new ExchangeStepResult(false, refusal);

        var how = attack.ActionType == TargetingActionType.RangedAttack ? "fires blind" : "strikes blind";
        var with = attack.WeaponName is { Length: > 0 } weapon ? $" with {weapon}" : "";
        var message = $"{attackerName} {how}{with} and hits nothing.";
        _activityLog.Publish(tableId, message, attackerName, ActivityCategory.Combat);
        if (note != null)
            _activityLog.Publish(tableId, note, attackerName, ActivityCategory.Combat);
        try
        {
            await Detached(async () =>
            {
                await using var scope = _scopes.CreateAsyncScope();
                // Stage 18: who stood in the line of fire to the spot, read from the scene now (the GM's notice names
                // everyone, an NPC the GM hid too: the attack's own facts never carry one)
                IReadOnlyList<Map.MapPersonInTheWay> inTheWay = attack.ActionType == TargetingActionType.RangedAttack && attack.BlindSpot is { } spot
                               && scope.ServiceProvider.GetService<Map.MapQueries>() is { } map
                    ? await map.EveryoneInTheWayAsync(tableId, attackerId, spot)
                    : [];
                scope.ServiceProvider.GetService<Map.TriggerPromptQueue>()?.Submit(new Map.TriggerPrompt
                {
                    TableId = tableId,
                    SceneId = 0,
                    RegionId = Guid.Empty,
                    TriggerId = Guid.Empty,
                    TokenName = attackerName,
                    RegionName = string.Empty,
                    When = Threa.Dal.Dto.MapTriggerWhen.Manual,
                    Summary = $"{attackerName} {how}{with} at {spotText}: nothing is there, so the attack misses. " +
                              (inTheWay.Count > 0 ? $"{Map.MapCover.InLineOfFireText(inTheWay)}. " : "") +
                              "Your call what else it could hit.",
                    Actions = [],
                    IsNotice = true
                });
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Telling the GM of {AttackerId}'s blind miss failed", attackerId);
        }
        await PublishAsync(tableId, attackerId, Guid.Empty, "Fired blind");
        return new ExchangeStepResult(true, message);
    }

    private async Task<AttackerAftermath> ApplyAftermathLockedAsync(Books books, Guid interactionId, IPrincipal actor)
    {
        if (books.Aftermath is { } applied)
            return applied with { Status = ResultStatus.AlreadyApplied };
        if (books.AftermathApplied)
            return new AttackerAftermath(ResultStatus.AlreadyApplied, null, 0); // dropped: the attacker is gone
        if (ResolvedExchange(books, interactionId) is not { } interaction)
            return new AttackerAftermath(ResultStatus.Unavailable, null, 0);
        var (outcome, ammo) = await RunAsAsync(actor, sp => InUnit(sp, async (portal, combat) =>
        {
            int used = await combat.ConsumeAmmoAsync(interaction);
            var attacker = await portal.FetchAsync(interaction.AttackerId);
            var aftermath = combat.ApplyAttackerAftermath(attacker, interaction);
            if (aftermath.Changed)
                _ = await attacker.SaveAsync();
            return (aftermath, used);
        }));
        var result = new AttackerAftermath(ResultStatus.Applied, outcome, ammo);
        lock (_lock)
        {
            books.Aftermath = result;
            books.AftermathApplied = true;
        }
        ForgetResultWhenApplied(books);
        LogAftermath(interaction, outcome);
        if (outcome.Changed || ammo > 0)
            await PublishAsync(interaction.TableId, interaction.AttackerId, interactionId, "Attack resolved");
        return result;
    }

    // The activity log lines for an applied hit (the pages and agents used to write these)
    private void LogHit(TargetingInteraction interaction, HitOutcome outcome)
    {
        var source = interaction.DefenderName;
        if (outcome.ConcentrationNote != null)
            _activityLog.Publish(interaction.TableId, outcome.ConcentrationNote, source, ActivityCategory.Combat);
        if (!outcome.Applied)
            return;
        // A power attack without SV damage (stage 5a) only puts its effect on
        if (interaction.AttackerData.PowerAttack is not { DealsDamage: false })
            _activityLog.Publish(interaction.TableId,
            $"{interaction.DefenderName} took {outcome.FatigueDamage} FAT and {outcome.VitalityDamage} VIT damage" +
            (outcome.Wounds > 0 ? $" and {interaction.Resolution?.DescribeWounds()}" : "") +
            $" from {interaction.AttackerName}", source, ActivityCategory.Combat);
        if (outcome.DurabilityChanges.Count > 0)
            _activityLog.Publish(interaction.TableId, $"{interaction.DefenderName}'s armor damaged: {string.Join(", ", outcome.DurabilityChanges)}", source, ActivityCategory.Combat);
        if (outcome.EffectsApplied.Count > 0)
            _activityLog.Publish(interaction.TableId, $"On-hit effects applied to {interaction.DefenderName}: {string.Join(", ", outcome.EffectsApplied)}", source, ActivityCategory.Combat);
        // A dispel's removals are their own lines ("Dispel bolt removes Haste from Bo."), not on-hit effects
        // (review finding 7)
        foreach (var line in outcome.EffectsDispelled)
            _activityLog.Publish(interaction.TableId, $"{line}.", source, ActivityCategory.Combat);
        if (outcome.ScaleReading != null)
            _activityLog.Publish(interaction.TableId, $"{outcome.ScaleReading} (GM: apply it)", source, ActivityCategory.Combat);
        // The GM's eyes only (the third review's finding 2): a dispel's "still sustains" notes, logged GM-only,
        // never as the public "Warning: ..." line
        foreach (var note in outcome.GmNotes)
            _activityLog.Publish(new ActivityLogMessage
            {
                TableId = interaction.TableId,
                Message = note,
                Source = source,
                Category = ActivityCategory.Combat,
                GmOnly = true
            });
        if (outcome.Warning != null)
            _activityLog.Publish(interaction.TableId, $"Warning: {outcome.Warning}", source, ActivityCategory.Combat);
    }

    private void LogAftermath(TargetingInteraction interaction, AttackerOutcome outcome)
    {
        var source = interaction.AttackerName;
        if (outcome.PhysicalityPenaltyDescription != null)
            _activityLog.Publish(interaction.TableId, $"Physicality check: {outcome.PhysicalityPenaltyDescription}", source, ActivityCategory.Combat);
        if (outcome.ConcentrationNote != null)
            _activityLog.Publish(interaction.TableId, outcome.ConcentrationNote, source, ActivityCategory.Combat);
        if (outcome.TreatmentNote != null)
            _activityLog.Publish(interaction.TableId, outcome.TreatmentNote, source, ActivityCategory.Health);
        if (outcome.EffectsApplied.Count > 0)
            _activityLog.Publish(interaction.TableId, $"{interaction.AttackerName} gains {string.Join(", ", outcome.EffectsApplied)} from the hit.", source, ActivityCategory.Effect);
    }

    // The resolved exchange: as the books kept it, else as the manager still has it
    private TargetingInteraction? ResolvedExchange(Books books, Guid interactionId)
    {
        TargetingInteraction? kept;
        lock (_lock)
            kept = books.Resolved;
        var interaction = kept ?? _targeting.GetInteraction(interactionId);
        return interaction is { State: TargetingState.Resolved, Resolution: not null } ? interaction : null;
    }

    private void ForgetResultWhenApplied(Books books)
    {
        lock (_lock)
            if (books.HitApplied && books.AftermathApplied)
                books.Resolved = null;
    }

    #endregion

    #region Books

    private Books BooksFor(Guid interactionId)
    {
        lock (_lock)
        {
            if (!_books.TryGetValue(interactionId, out var books))
                _books[interactionId] = books = new Books();
            EnsureSweeping();
            return books;
        }
    }

    // The manager changed an exchange: a confirmed side's payment unconfirmed or called off is
    // owed; a resolved exchange's were spent. The refunds run apart from whoever made the change
    private void OnInteractionChanged(object? sender, TargetingChangedEventArgs e)
    {
        bool owes = false;
        lock (_lock)
        {
            if (!_books.TryGetValue(e.Interaction.InteractionId, out var books))
            {
                // Nothing paid here; a resolution is still kept, to apply later
                if (e.Change == TargetingChange.Resolved)
                {
                    _books[e.Interaction.InteractionId] = books = new Books();
                    EnsureSweeping();
                }
            }
            if (books != null)
                owes = Book(books, e);
        }
        // The battle map's effects, at resolution: once (the manager resolves an exchange once),
        // whenever its hit is applied (a retried save doesn't play them late)
        if (e.Change == TargetingChange.Resolved)
        {
            _ = PublishMapEffectsAsync(e.Interaction);
            _ = LogMissPastPeopleAsync(e.Interaction);
        }
        // Refunds, and a resolved exchange's result (Rocky 2026-12-06: a hit lands whatever the
        // defender's page does), run apart from whoever made the change
        if (owes)
            _ = Detached(() => SettleAsync(e.Interaction.InteractionId));
        // Stage 19: called off as it came to resolve (the map read again: out of reach, range or sight); the table's log
        // says why, whatever path resolved it. Only once the books are done: a log subscriber that throws can't skip a refund
        if (e.Change == TargetingChange.Cancelled && e.Interaction is { CalledOffAtResolution: true } off)
            LogCalledOff(off);
        // Stage 5c: a resisted power called off puts nothing on, so its caster's sustained concentration has nothing to
        // sustain (a resolved one's miss ends it in the attacker's aftermath)
        if (e.Change == TargetingChange.Cancelled && e.Interaction.AttackerData.PowerAttack is { SustainId: Guid sustainId })
            _ = Detached(() => DropSustainAsync(e.Interaction, sustainId));
    }

    // Ends the caster's sustained concentration of a called-off power attack, as a principal for the caster only (the
    // change follows from the exchange, whoever called it off); a failure is a GM line
    private async Task DropSustainAsync(TargetingInteraction off, Guid sustainId)
    {
        string? dropped;
        try
        {
            dropped = await RunAsAsync(ThreaPrincipal.ForCharacter(off.AttackerId), sp => InUnit(sp, async (portal, combat) =>
            {
                var caster = await portal.FetchAsync(off.AttackerId);
                var result = Powers.PowerCastResolver.DropSustain(caster, sustainId);
                if (caster.IsDirty)
                    _ = await caster.SaveAsync();
                return result;
            }));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Ending character {CasterId}'s sustained concentration for called-off interaction {InteractionId} failed",
                off.AttackerId, off.InteractionId);
            dropped = "still sustained with nothing to sustain (GM: end it)";
        }
        if (dropped == null)
            return;
        await PublishAsync(off.TableId, off.AttackerId, off.InteractionId, "Nothing to sustain");
        try
        {
            _activityLog.Publish(new ActivityLogMessage
            {
                TableId = off.TableId,
                Message = $"{off.AttackerName}'s {off.AttackerData.PowerAttack?.PowerName} on {off.DefenderName} was called off: {dropped}.",
                Source = off.AttackerName,
                Category = ActivityCategory.Combat,
                GmOnly = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Logging interaction {InteractionId}'s ended sustain failed", off.InteractionId);
        }
    }

    // The books' side of a change; whether anything is owed or still to apply. Holding _lock
    private static bool Book(Books books, TargetingChangedEventArgs e)
    {
        switch (e.Change)
        {
            case TargetingChange.AttackerUnconfirmed:
                Owe(books, ref books.Attack);
                books.AttackActor = null; // a later lock-in sets whoever locks it in again
                break;
            case TargetingChange.DefenderUnconfirmed:
                Owe(books, ref books.Defense);
                books.DefenseActor = null;
                break;
            case TargetingChange.Cancelled:
                books.Ended = true;
                books.EndedAt = DateTime.UtcNow;
                Owe(books, ref books.Attack);
                Owe(books, ref books.Defense);
                break;
            case TargetingChange.Resolved:
                books.Ended = true;
                books.EndedAt = DateTime.UtcNow;
                books.Attack = null;
                books.Defense = null;
                if (!(books.HitApplied && books.AftermathApplied))
                    books.Resolved = e.Interaction;
                break;
        }
        return books.Owed.Count > 0 || ResultPending(books);
    }

    // The call-off's lines: why, for the table (never a distance: players read it), and the numbers for the GM only. What
    // the sides paid is given back by the settling, apart from this; a log that fails is only logged
    private void LogCalledOff(TargetingInteraction off)
    {
        var what = $"{off.AttackerName}'s {AttackNoun(off.AttackerData.ActionType)} on {off.DefenderName}";
        try
        {
            _activityLog.Publish(off.TableId, $"{what} was called off: {off.CancelReason}", off.AttackerName, ActivityCategory.Combat);
            if (off.CallOffDetailForGm is { } detail)
                _activityLog.Publish(new ActivityLogMessage
                {
                    TableId = off.TableId,
                    Message = $"{what}, called off on the map: {detail}",
                    Source = off.AttackerName,
                    Category = ActivityCategory.Combat,
                    GmOnly = true
                });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Logging interaction {InteractionId}'s call-off failed", off.InteractionId);
        }
    }

    private static string AttackNoun(TargetingActionType type) =>
        type == TargetingActionType.Medical ? "medical action" : "attack";

    private static void Owe(Books books, ref Payment? payment)
    {
        if (payment is null) return;
        books.Owed.Add(payment);
        payment = null;
    }

    // Refunds what the exchange owes, each on the stored character as its payer. Holding the gate
    private async Task SettleLockedAsync(Books books)
    {
        List<Payment> owed;
        lock (_lock)
            owed = books.Owed.ToList();
        bool failed = false;
        foreach (var payment in owed)
        {
            try
            {
                await RunAsAsync(payment.Payer, sp => InUnit(sp, async (portal, combat) =>
                {
                    var character = await portal.FetchAsync(payment.CharacterId);
                    bool changed = true;
                    if (payment.Attack != null)
                        combat.RefundAttackCost(character, payment.Attack);
                    else
                        changed = combat.RefundDefenseCost(character, payment.Defense!);
                    if (changed)
                        _ = await character.SaveAsync();
                    return true;
                }));
                lock (_lock)
                    books.Owed.Remove(payment);
                await PublishAsync(payment.TableId, payment.CharacterId, payment.InteractionId, RefundedDescription);
            }
            catch (Exception ex) when (IsNotFound(ex))
            {
                // The character is gone: nobody to give it back to
                lock (_lock)
                    books.Owed.Remove(payment);
                _logger.LogWarning(ex, "Dropped a refund for character {CharacterId}: it no longer exists", payment.CharacterId);
            }
            catch (Exception ex)
            {
                failed = true;
                _logger.LogWarning(ex, "Refunding character {CharacterId} failed; it stays owed and will be tried again", payment.CharacterId);
            }
        }

        // A resolved exchange's result, applied to each side as whoever locked it in; one that
        // fails is tried again, like a refund
        TargetingInteraction? resolved;
        IPrincipal? defenseActor, attackActor;
        lock (_lock)
        {
            resolved = books.Resolved;
            defenseActor = books.HitApplied ? null : books.DefenseActor;
            attackActor = books.AftermathApplied ? null : books.AttackActor;
        }
        if (resolved != null && defenseActor != null)
            failed |= !await TryApplyAsync(books, () => ApplyHitLockedAsync(books, resolved.InteractionId, defenseActor), hit: true, resolved);
        if (resolved != null && attackActor != null)
            failed |= !await TryApplyAsync(books, () => ApplyAftermathLockedAsync(books, resolved.InteractionId, attackActor), hit: false, resolved);

        if (failed)
            EnsureSweeping();
    }

    // Applies one side of a result; false when it failed (it stays pending, to try again)
    private async Task<bool> TryApplyAsync(Books books, Func<Task> apply, bool hit, TargetingInteraction interaction)
    {
        try
        {
            await apply();
            return true;
        }
        catch (Exception ex) when (IsNotFound(ex))
        {
            // Dropped only when the character itself is gone. Anything else not found (an armor
            // item deleted meanwhile) is a failure like any other: tried again, so the hit lands
            if (await CharacterExistsAsync(hit ? interaction.DefenderId : interaction.AttackerId))
            {
                _logger.LogWarning(ex, "Applying the {Side} of exchange {InteractionId} failed; it will be tried again",
                    hit ? "hit" : "attacker's aftermath", interaction.InteractionId);
                return false;
            }
            lock (_lock)
            {
                if (hit) books.HitApplied = true;
                else books.AftermathApplied = true;
            }
            ForgetResultWhenApplied(books);
            _logger.LogWarning(ex, "Dropped the result of exchange {InteractionId}: its character no longer exists", interaction.InteractionId);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Applying the {Side} of exchange {InteractionId} failed; it will be tried again",
                hit ? "hit" : "attacker's aftermath", interaction.InteractionId);
            return false;
        }
    }

    // Whether the character is still stored
    private async Task<bool> CharacterExistsAsync(int characterId)
    {
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<Threa.Dal.ICharacterDal>().GetCharacterAsync(characterId);
            return true;
        }
        catch (NotFoundException)
        {
            return false;
        }
        catch (Exception ex)
        {
            // Can't tell: keep the result pending, to try again
            _logger.LogWarning(ex, "Checking whether character {CharacterId} exists failed", characterId);
            return true;
        }
    }

    // A resolved exchange whose hit or aftermath is still to be applied (and who to apply it as is known)
    private static bool ResultPending(Books books) =>
        books.Resolved != null
        && ((!books.HitApplied && books.DefenseActor != null) || (!books.AftermathApplied && books.AttackActor != null));

    private static bool IsNotFound(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
        {
            if (e is NotFoundException)
                return true;
            if (e is DataPortalException { BusinessException: NotFoundException })
                return true;
        }
        return false;
    }

    // Starts the retry and cleanup loop, if it isn't running (under _lock or not: idempotent)
    private void EnsureSweeping()
    {
        if (_stop.IsCancellationRequested || Interlocked.CompareExchange(ref _sweeping, 1, 0) != 0)
            return;
        _ = Detached(SweepLoopAsync);
    }

    private async Task SweepLoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                await Task.Delay(RetryInterval, _stop.Token);
                if (!await SweepAsync())
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            // Disposed
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Retrying owed exchange refunds failed");
        }
        finally
        {
            Interlocked.Exchange(ref _sweeping, 0);
        }
        bool more;
        lock (_lock)
            more = _books.Count > 0;
        if (more)
            EnsureSweeping();
    }

    /// <summary>
    /// Tries the owed refunds again and forgets exchanges that are over (ended, nothing owed, and
    /// gone from the manager). Returns whether any exchange is still tracked.
    /// </summary>
    internal async Task<bool> SweepAsync()
    {
        List<(Guid Id, Books Books)> all;
        lock (_lock)
            all = _books.Select(kv => (kv.Key, kv.Value)).ToList();
        foreach (var (id, books) in all)
        {
            bool pending;
            lock (_lock)
                pending = books.Owed.Count > 0 || ResultPending(books);
            if (pending)
                await SettleAsync(id);
            lock (_lock)
            {
                bool over = books.Owed.Count == 0 && (books.Ended || books.Attack is null && books.Defense is null)
                    && _targeting.GetInteraction(id) is null
                    && (books.Resolved is null || DateTime.UtcNow - books.EndedAt > ResultRetention);
                // Not while a step is running on it
                if (over && books.Gate.Wait(0))
                {
                    _books.Remove(id);
                    books.Gate.Release();
                }
            }
        }
        lock (_lock)
            return _books.Count > 0;
    }

    #endregion

    #region Running steps

    private static bool IsFinished(TargetingInteraction interaction) =>
        interaction.State is TargetingState.Resolved or TargetingState.Cancelled;

    private static bool IsConfirmed(TargetingInteraction interaction, ExchangeSide side) =>
        side == ExchangeSide.Attacker ? interaction.AttackerConfirmed : interaction.DefenderConfirmed;

    // A load-change-save in one unit of work, with the scope's data portal and combat service
    private static Task<T> InUnit<T>(IServiceProvider services, Func<IDataPortal<CharacterEdit>, CombatService, Task<T>> work) =>
        services.GetRequiredService<IUnitOfWork>().RunAsync(() =>
            work(services.GetRequiredService<IDataPortal<CharacterEdit>>(), services.GetRequiredService<CombatService>()));

    /// <summary>
    /// Runs <paramref name="work"/> in a new DI scope whose CSLA principal is
    /// <paramref name="principal"/>, apart from the caller's async flow (so neither its HTTP
    /// request, whose principal CSLA would use and change, nor its unit of work comes along).
    /// </summary>
    private Task<T> RunAsAsync<T>(IPrincipal principal, Func<IServiceProvider, Task<T>> work) =>
        Detached(async () =>
        {
            await using var scope = _scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<ApplicationContext>().User = principal;
            return await work(scope.ServiceProvider);
        });

    private static Task<T> Detached<T>(Func<Task<T>> work)
    {
        if (ExecutionContext.IsFlowSuppressed())
            return Task.Run(work);
        using (ExecutionContext.SuppressFlow())
            return Task.Run(work);
    }

    private static Task Detached(Func<Task> work) => Detached(async () =>
    {
        await work();
        return true;
    });

    // Tells the pages showing the character to reload it (a failure only logs)
    private async Task PublishAsync(Guid tableId, int characterId, Guid interactionId, string description)
    {
        try
        {
            if (!_publisher.IsConnected)
                await _publisher.ConnectAsync();
            await _publisher.PublishCharacterUpdateAsync(new CharacterUpdateMessage
            {
                CharacterId = characterId,
                UpdateType = CharacterUpdateType.General,
                CampaignId = tableId.ToString(),
                InteractionId = interactionId,
                Description = description,
                SourceId = SourceId
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Publishing the update of character {CharacterId} failed", characterId);
        }
    }

    // Stage 18 (Rocky 2026-12-08): a ranged attack that missed with someone in the line of fire gets the GM a GM-only
    // line naming them ("Alia's shot missed; Bram was in the line of fire: your call."); nothing is rolled or applied.
    // Who was in the way is read from the scene here, server-side (MapQueries.EveryoneInTheWayAsync: an NPC the GM hid
    // too, which no page's facts ever carry). Once, at resolution (the manager resolves an exchange once), apart from
    // the caller and the exchange's gate (started, not awaited); a failure only logs, never the exchange's
    private async Task LogMissPastPeopleAsync(TargetingInteraction interaction)
    {
        if (!Map.MapCover.IsMissedShot(interaction))
            return;
        try
        {
            await Detached(async () =>
            {
                await using var scope = _scopes.CreateAsyncScope();
                if (scope.ServiceProvider.GetService<Map.MapQueries>() is not { } map)
                    return;
                var people = await map.EveryoneInTheWayAsync(interaction.TableId, interaction.AttackerId, interaction.DefenderId);
                if (Map.MapCover.MissLine(interaction, people) is { } line)
                    _activityLog.Publish(new ActivityLogMessage
                    {
                        TableId = interaction.TableId,
                        Message = line,
                        Source = interaction.AttackerName,
                        Category = ActivityCategory.Combat,
                        GmOnly = true
                    });
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Telling the GM who was in the line of fire of exchange {InteractionId} failed", interaction.InteractionId);
        }
    }

    // The resolved exchange's battle map effects (design/BATTLE_MAP.md "Built (stage 11)": the
    // shot, the impact or miss, a heal), when it resolves. Read and published apart from the caller
    // and the exchange's gate (started, not awaited: cosmetic); a failure only logs, never the exchange's
    private async Task PublishMapEffectsAsync(TargetingInteraction interaction)
    {
        try
        {
            await Detached(async () =>
            {
                await using var scope = _scopes.CreateAsyncScope();
                if (scope.ServiceProvider.GetService<Map.MapEffectPublisher>() is { } effects)
                    await effects.PublishExchangeAsync(interaction);
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Publishing the map effects of exchange {InteractionId} failed", interaction.InteractionId);
        }
    }

    #endregion

    public void Dispose()
    {
        _targeting.InteractionChanged -= OnInteractionChanged;
        _stop.Cancel();
    }
}

/// <summary>
/// A page's or an agent's way into <see cref="ExchangePayments"/>: the same steps, run as the
/// caller (the CSLA principal of its scope).
/// </summary>
public sealed class TargetedExchange
{
    private readonly ExchangePayments _payments;
    private readonly ApplicationContext _applicationContext;

    public TargetedExchange(ExchangePayments payments, ApplicationContext applicationContext)
    {
        _payments = payments;
        _applicationContext = applicationContext;
    }

    /// <inheritdoc cref="ExchangePayments.LockInAttackAsync"/>
    public Task<LockInResult> LockInAttackAsync(Guid interactionId, TargetingAttackerData? attack = null) =>
        _payments.LockInAttackAsync(_applicationContext.User, interactionId, attack);

    /// <inheritdoc cref="ExchangePayments.LockInDefenseAsync"/>
    public Task<LockInResult> LockInDefenseAsync(Guid interactionId, TargetingDefenderData? defense = null) =>
        _payments.LockInDefenseAsync(_applicationContext.User, interactionId, defense);

    /// <inheritdoc cref="ExchangePayments.UnlockAsync"/>
    public Task<ExchangeStepResult> UnlockAsync(Guid interactionId, ExchangeSide side) =>
        _payments.UnlockAsync(interactionId, side);

    /// <inheritdoc cref="ExchangePayments.CancelAsync"/>
    public Task<ExchangeStepResult> CancelAsync(Guid interactionId, string? reason) =>
        _payments.CancelAsync(interactionId, reason);

    /// <inheritdoc cref="ExchangePayments.EndOfRoundAsync"/>
    public Task<IReadOnlyList<string>> EndOfRoundAsync(Guid tableId, string occasion = "the round ended") =>
        _payments.EndOfRoundAsync(_applicationContext.User, tableId, occasion);

    /// <inheritdoc cref="ExchangePayments.OwedCount"/>
    public int OwedCount(Guid interactionId) => _payments.OwedCount(interactionId);

    /// <inheritdoc cref="ExchangePayments.SettleAsync"/>
    public Task SettleAsync(Guid interactionId) => _payments.SettleAsync(interactionId);

    /// <inheritdoc cref="ExchangePayments.ApplyHitAsync"/>
    public Task<AcceptedHit> ApplyHitAsync(Guid interactionId) =>
        _payments.ApplyHitAsync(_applicationContext.User, interactionId);

    /// <inheritdoc cref="ExchangePayments.ApplyAttackerAftermathAsync"/>
    public Task<AttackerAftermath> ApplyAttackerAftermathAsync(Guid interactionId) =>
        _payments.ApplyAttackerAftermathAsync(_applicationContext.User, interactionId);

    /// <inheritdoc cref="ExchangePayments.FireBlindMissAsync"/>
    public Task<ExchangeStepResult> FireBlindMissAsync(Guid tableId, int attackerId, string attackerName, TargetingAttackerData attack, string spotText) =>
        _payments.FireBlindMissAsync(_applicationContext.User, tableId, attackerId, attackerName, attack, spotText);
}
