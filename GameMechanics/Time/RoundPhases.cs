using System;
using System.Collections.Generic;
using System.Linq;

namespace GameMechanics.Time;

/// <summary>
/// Where the GM is in a round's timeline (see design/TIME_SYSTEM.md, "The Round Timeline").
/// </summary>
public enum RoundStage
{
    /// <summary>The round has begun; the GM hasn't called for buy-backs yet.</summary>
    Start,

    /// <summary>Phase 0: characters declare, all at once and hidden, how far they buy back.</summary>
    BuyBackCall,

    /// <summary>The GM steps through the phases (P−n ... P, then each later phase after its call).</summary>
    Timeline,

    /// <summary>After the primary phase: characters declare, all at once and hidden, whether they
    /// act in the next phase.</summary>
    BuyForwardCall
}

/// <summary>How a character comes to act in a phase.</summary>
public enum PhaseSlotKind
{
    /// <summary>An extra action bought back to P−n in phase 0.</summary>
    BoughtBack,

    /// <summary>The character's regular action, held from P to a later phase (free).</summary>
    Held,

    /// <summary>An extra action after the regular one, bought forward (1 AP + 1 FAT, or 2 AP).</summary>
    Extra
}

/// <summary>A character acting in a phase.</summary>
public sealed record PhaseSlot(int Phase, int CharacterId, PhaseSlotKind Kind, ActionCostType CostType);

/// <summary>A phase 0 declaration: buy back <paramref name="Phases"/> phases (0 = don't).</summary>
public sealed record BuyBackDeclaration(int CharacterId, int Phases, ActionCostType CostType);

/// <summary>A buy-forward call declaration: act in the called phase, with a held regular action
/// or an extra one. A character who doesn't act simply doesn't declare (or withdraws).</summary>
public sealed record BuyForwardDeclaration(int CharacterId, PhaseSlotKind Kind, ActionCostType CostType);

/// <summary>
/// A snapshot of a table's round timeline, for the GM page, the Play page and agents.
/// Declarations made during an open call are listed only by who has declared, never by what.
/// </summary>
public sealed record RoundPhaseState
{
    public Guid TableId { get; init; }

    /// <summary>The table round this timeline belongs to.</summary>
    public int Round { get; init; }

    public RoundStage Stage { get; init; }

    /// <summary>The phase being played, relative to P (−2 = P−2, 0 = P, 1 = P+1). Null before
    /// the GM has played the first phase of the round.</summary>
    public int? CurrentPhase { get; init; }

    /// <summary>During a call: the phase it's for (0 for phase 0 buy-backs, P+k for a
    /// buy-forward call).</summary>
    public int? CallPhase { get; init; }

    /// <summary>During a call: who has declared so far (values stay hidden until the GM closes it).</summary>
    public IReadOnlyList<int> DeclaredCharacterIds { get; init; } = [];

    /// <summary>Who acts in which phase, as revealed when each call closed. Everyone may also
    /// take their regular action in P, so P isn't listed here.</summary>
    public IReadOnlyList<PhaseSlot> Schedule { get; init; } = [];

    /// <summary>The phase the GM plays next, or null when the next step is a call for
    /// buy-forwards (after P) or ending the round.</summary>
    public int? NextPhase { get; init; }

    /// <summary>The characters acting in <paramref name="phase"/> (other than P's regular actions).</summary>
    public IEnumerable<PhaseSlot> InPhase(int phase) => Schedule.Where(s => s.Phase == phase);

    /// <summary>"P−2", "P", "P+1".</summary>
    public static string FormatPhase(int phase) =>
        phase == 0 ? "P" : phase < 0 ? $"P−{-phase}" : $"P+{phase}";

    /// <summary>A short description of where the round is, e.g. "Buy-backs called" or "Phase P+1".</summary>
    public string Describe() => Stage switch
    {
        RoundStage.Start => "Round start",
        RoundStage.BuyBackCall => "Phase 0: declaring buy-backs",
        RoundStage.BuyForwardCall => $"Declaring for {FormatPhase(CallPhase ?? 1)}",
        _ => CurrentPhase is { } p ? $"Phase {FormatPhase(p)}" : "Buy-backs declared"
    };
}

/// <summary>
/// The costs of buying time in a round (design/GAME_RULES_SPECIFICATION.md, "Rounds and
/// Timing"): each phase bought back, and each action bought forward, costs 1 AP + 1 FAT, or 2 AP.
/// A character always keeps enough to pay for the action itself.
/// </summary>
public static class RoundPhaseCosts
{
    /// <summary>AP and FAT for <paramref name="units"/> × (1 AP + 1 FAT), or 2 AP each.</summary>
    public static (int AP, int FAT) Cost(int units, ActionCostType costType) =>
        costType == ActionCostType.TwoAP ? (units * 2, 0) : (units, units);

    /// <summary>Whether a character with this AP and FAT can pay for a standard action
    /// (1 AP + 1 FAT, or 2 AP).</summary>
    public static bool CanAffordAction(int ap, int fat) => ap >= 2 || (ap >= 1 && fat >= 1);

    /// <summary>Whether the character can pay <paramref name="units"/> of time and still afford
    /// the action it buys.</summary>
    public static bool CanAfford(int ap, int fat, int units, ActionCostType costType)
    {
        var (costAp, costFat) = Cost(units, costType);
        return fat - costFat >= 0 && CanAffordAction(ap - costAp, fat - costFat);
    }

    /// <summary>The furthest a character can buy back, paying with <paramref name="costType"/>.</summary>
    public static int MaxBuyBack(int ap, int fat, ActionCostType costType)
    {
        int n = 0;
        while (CanAfford(ap, fat, n + 1, costType))
            n++;
        return n;
    }

    /// <summary>The furthest the character can buy back: none if they can't act at all
    /// (<see cref="CharacterEdit.CanAct"/>).</summary>
    public static int MaxBuyBack(CharacterEdit character, ActionCostType costType) =>
        character.CanAct ? MaxBuyBack(character.ActionPoints.Available, character.Fatigue.Value, costType) : 0;

    /// <summary>Whether the character can act and pay <paramref name="units"/> of time and still
    /// afford the action it buys.</summary>
    public static bool CanAfford(CharacterEdit character, int units, ActionCostType costType) =>
        character.CanAct && CanAfford(character.ActionPoints.Available, character.Fatigue.Value, units, costType);

    /// <summary>Takes the cost off the character's AP and FAT (<see cref="ActionPoints.Pay"/>).
    /// Buying time isn't itself an action, so the action count doesn't change; the AP is spent,
    /// so the character can't rest this round.</summary>
    public static void Charge(CharacterEdit character, int units, ActionCostType costType)
    {
        var (ap, fat) = Cost(units, costType);
        character.ActionPoints.Pay(new Combat.ActionCost(ap, fat));
    }
}

/// <summary>
/// Each table's round timeline, in memory (a singleton, like the targeting interactions).
/// Only the GM moves the round along; characters (players, or the GM on their behalf) declare
/// during the calls. This class holds the state and its rules; <see cref="RoundPhaseService"/>
/// checks costs against the characters, charges them and logs.
/// </summary>
/// <remarks>
/// The state is lost if the server restarts; the GM then starts the round's timeline again.
/// A table round that no longer matches (the round advanced) starts a fresh timeline.
/// </remarks>
public class RoundPhaseTracker
{
    private readonly object _lock = new();
    private readonly Dictionary<Guid, TableRound> _tables = [];

    /// <summary>Raised (outside the lock) with the table id whenever a table's timeline changes.</summary>
    public event Action<Guid>? Changed;

    private sealed class TableRound
    {
        public int Round;
        public RoundStage Stage = RoundStage.Start;
        public int? CurrentPhase;
        public int? CallPhase;
        public readonly Dictionary<int, BuyBackDeclaration> BuyBacks = [];
        public readonly Dictionary<int, BuyForwardDeclaration> BuyForwards = [];
        public readonly List<PhaseSlot> Schedule = [];
        /// <summary>Characters whose regular action has been held to a later phase.</summary>
        public readonly HashSet<int> HeldUsed = [];
    }

    /// <summary>The table's timeline for <paramref name="round"/>.</summary>
    public RoundPhaseState Get(Guid tableId, int round)
    {
        lock (_lock)
            return Snapshot(tableId, For(tableId, round));
    }

    /// <summary>A character's own declaration in the open call (null if none), so the declarer
    /// can see what they declared. Don't show it to anyone else before the call closes.</summary>
    public object? GetOwnDeclaration(Guid tableId, int round, int characterId)
    {
        lock (_lock)
        {
            var t = For(tableId, round);
            return t.Stage switch
            {
                RoundStage.BuyBackCall => t.BuyBacks.GetValueOrDefault(characterId),
                RoundStage.BuyForwardCall => t.BuyForwards.GetValueOrDefault(characterId),
                _ => null
            };
        }
    }

    /// <summary>Whether the character has already held their regular action to a later phase this round.</summary>
    public bool HasHeldAction(Guid tableId, int round, int characterId)
    {
        lock (_lock)
            return For(tableId, round).HeldUsed.Contains(characterId);
    }

    /// <summary>Starts a fresh timeline (a new round, or combat started or ended).</summary>
    public void Reset(Guid tableId)
    {
        lock (_lock)
            _tables.Remove(tableId);
        Changed?.Invoke(tableId);
    }

    #region Phase 0: buy-backs

    /// <summary>GM: opens phase 0. Only at the start of the round.</summary>
    public RoundPhaseResult CallForBuyBacks(Guid tableId, int round) => Change(tableId, round, t =>
    {
        if (t.Stage != RoundStage.Start)
            return "Buy-backs can only be called at the start of the round.";
        t.Stage = RoundStage.BuyBackCall;
        t.CallPhase = 0;
        return null;
    });

    /// <summary>Records (or replaces) a character's phase 0 declaration. The caller checks
    /// that the character can pay for it.</summary>
    public RoundPhaseResult DeclareBuyBack(Guid tableId, int round, BuyBackDeclaration declaration) => Change(tableId, round, t =>
    {
        if (t.Stage != RoundStage.BuyBackCall)
            return "Buy-backs aren't being called.";
        if (declaration.Phases < 0)
            return "Phases bought back can't be negative.";
        t.BuyBacks[declaration.CharacterId] = declaration;
        return null;
    });

    /// <summary>GM: closes phase 0 and reveals the buy-backs. Returns the declarations to
    /// charge (those that buy back at least one phase); the timeline follows.</summary>
    public RoundPhaseResult<IReadOnlyList<BuyBackDeclaration>> CloseBuyBacks(Guid tableId, int round)
    {
        IReadOnlyList<BuyBackDeclaration> toCharge = [];
        var result = Change(tableId, round, t =>
        {
            if (t.Stage != RoundStage.BuyBackCall)
                return "Buy-backs aren't being called.";
            toCharge = t.BuyBacks.Values.Where(d => d.Phases > 0).OrderBy(d => d.CharacterId).ToList();
            foreach (var d in toCharge)
                t.Schedule.Add(new PhaseSlot(-d.Phases, d.CharacterId, PhaseSlotKind.BoughtBack, d.CostType));
            t.BuyBacks.Clear();
            t.Stage = RoundStage.Timeline;
            t.CallPhase = null;
            return null;
        });
        return new(result, toCharge);
    }

    #endregion

    #region The timeline

    /// <summary>GM: plays the next phase: the next phase someone bought back to, then P, then
    /// (after a buy-forward call) the phase that was called.</summary>
    public RoundPhaseResult PlayNextPhase(Guid tableId, int round) => Change(tableId, round, t =>
    {
        if (t.Stage != RoundStage.Timeline)
            return t.Stage == RoundStage.Start
                ? "Call for buy-backs first."
                : "Close the declarations first.";
        if (NextPhase(t) is not { } next)
            return "Nobody acts in a later phase. Call for buy-forwards, or end the round.";
        t.CurrentPhase = next;
        return null;
    });

    /// <summary>GM: after P (or a later phase), asks who acts in the next phase.</summary>
    public RoundPhaseResult CallForBuyForwards(Guid tableId, int round) => Change(tableId, round, t =>
    {
        if (t.Stage != RoundStage.Timeline || t.CurrentPhase is not { } current || current < 0)
            return "Buy-forwards are called after the primary phase.";
        if (NextPhase(t) is not null)
            return $"{RoundPhaseState.FormatPhase(NextPhase(t)!.Value)} is already scheduled. Play it first.";
        t.Stage = RoundStage.BuyForwardCall;
        t.CallPhase = current + 1;
        t.BuyForwards.Clear();
        return null;
    });

    /// <summary>Records (or replaces) a character's buy-forward declaration. A held action can
    /// be declared only once a round. The caller checks the character can pay.</summary>
    public RoundPhaseResult DeclareBuyForward(Guid tableId, int round, BuyForwardDeclaration declaration) => Change(tableId, round, t =>
    {
        if (t.Stage != RoundStage.BuyForwardCall)
            return "Buy-forwards aren't being called.";
        if (declaration.Kind == PhaseSlotKind.BoughtBack)
            return "A buy-forward is a held or an extra action.";
        if (declaration.Kind == PhaseSlotKind.Held && t.HeldUsed.Contains(declaration.CharacterId))
            return "The regular action has already been held to an earlier phase.";
        t.BuyForwards[declaration.CharacterId] = declaration;
        return null;
    });

    /// <summary>Withdraws a character's declaration in the open call (they won't act after all).</summary>
    public RoundPhaseResult Withdraw(Guid tableId, int round, int characterId) => Change(tableId, round, t =>
    {
        if (t.Stage == RoundStage.BuyBackCall)
            t.BuyBacks.Remove(characterId);
        else if (t.Stage == RoundStage.BuyForwardCall)
            t.BuyForwards.Remove(characterId);
        else
            return "No call is open.";
        return null;
    });

    /// <summary>GM: closes a buy-forward call and reveals who acts in the called phase.
    /// Returns the extra actions to charge.</summary>
    public RoundPhaseResult<IReadOnlyList<BuyForwardDeclaration>> CloseBuyForwards(Guid tableId, int round)
    {
        IReadOnlyList<BuyForwardDeclaration> toCharge = [];
        var result = Change(tableId, round, t =>
        {
            if (t.Stage != RoundStage.BuyForwardCall || t.CallPhase is not { } phase)
                return "Buy-forwards aren't being called.";
            foreach (var d in t.BuyForwards.Values.OrderBy(d => d.CharacterId))
            {
                t.Schedule.Add(new PhaseSlot(phase, d.CharacterId, d.Kind, d.CostType));
                if (d.Kind == PhaseSlotKind.Held)
                    t.HeldUsed.Add(d.CharacterId);
            }
            toCharge = t.BuyForwards.Values.Where(d => d.Kind == PhaseSlotKind.Extra).OrderBy(d => d.CharacterId).ToList();
            t.BuyForwards.Clear();
            t.Stage = RoundStage.Timeline;
            t.CallPhase = null;
            return null;
        });
        return new(result, toCharge);
    }

    /// <summary>Takes a character out of a phase it couldn't pay for when the call closed.</summary>
    public void Unschedule(Guid tableId, int round, int phase, int characterId) => Change(tableId, round, t =>
    {
        t.Schedule.RemoveAll(s => s.Phase == phase && s.CharacterId == characterId);
        if (phase > 0)
            t.HeldUsed.Remove(characterId);
        return null;
    });

    #endregion

    private TableRound For(Guid tableId, int round)
    {
        if (!_tables.TryGetValue(tableId, out var t) || t.Round != round)
            _tables[tableId] = t = new TableRound { Round = round };
        return t;
    }

    private RoundPhaseResult Change(Guid tableId, int round, Func<TableRound, string?> change)
    {
        RoundPhaseResult result;
        lock (_lock)
        {
            var t = For(tableId, round);
            var error = change(t);
            result = new RoundPhaseResult(Snapshot(tableId, t), error);
        }
        if (result.Error is null)
            Changed?.Invoke(tableId);
        return result;
    }

    private static int? NextPhase(TableRound t)
    {
        if (t.Stage != RoundStage.Timeline)
            return null;
        if (t.CurrentPhase is null or < 0)
        {
            int after = t.CurrentPhase ?? int.MinValue;
            var earlier = t.Schedule.Where(s => s.Phase < 0 && s.Phase > after).Select(s => (int?)s.Phase).Min();
            return earlier ?? 0;
        }
        // After P: only a phase someone declared for in a buy-forward call
        int next = t.CurrentPhase.Value + 1;
        return t.Schedule.Any(s => s.Phase == next) ? next : null;
    }

    private static RoundPhaseState Snapshot(Guid tableId, TableRound t) => new()
    {
        TableId = tableId,
        Round = t.Round,
        Stage = t.Stage,
        CurrentPhase = t.CurrentPhase,
        CallPhase = t.CallPhase,
        DeclaredCharacterIds = t.Stage switch
        {
            RoundStage.BuyBackCall => t.BuyBacks.Keys.Order().ToList(),
            RoundStage.BuyForwardCall => t.BuyForwards.Keys.Order().ToList(),
            _ => []
        },
        Schedule = t.Schedule.OrderBy(s => s.Phase).ThenBy(s => s.CharacterId).ToList(),
        NextPhase = NextPhase(t)
    };
}

/// <summary>The timeline after a <see cref="RoundPhaseTracker"/> call, and why nothing changed
/// when the call wasn't allowed.</summary>
public record RoundPhaseResult(RoundPhaseState State, string? Error)
{
    public bool Succeeded => Error is null;
}

/// <summary>A <see cref="RoundPhaseResult"/> with the declarations to charge.</summary>
public sealed record RoundPhaseResult<T>(RoundPhaseState State, string? Error, T Value) : RoundPhaseResult(State, Error)
{
    public RoundPhaseResult(RoundPhaseResult result, T value) : this(result.State, result.Error, value) { }
}
