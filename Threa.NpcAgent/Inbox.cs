namespace Threa.NpcAgent;

/// <summary>An action the model proposed, and what came of it.</summary>
/// <param name="FollowUp">It was proposed to carry out what the GM asked for, which may have a next step.</param>
public sealed record ProposalOutcome(string Tool, string Arguments, ToolResult Result, bool FollowUp = false);

/// <summary>
/// What has happened at the table since the last decision. Some of it calls for one; the rest waits
/// here until something does, so that the model isn't asked when there is nothing to decide.
/// </summary>
public sealed class Inbox
{
    /// <summary>The agent's own kind: the wait for the table broke off and started over.</summary>
    public const string Interrupted = "Interrupted";

    /// <summary>Kinds that only inform: the next decision reads them.</summary>
    private static readonly HashSet<string> Quiet = new(StringComparer.Ordinal)
    {
        "CombatStarted", "AttackResolved", "Gathering", "ExtendedConcentration", Interrupted,
    };

    /// <summary>Kinds that tell what happened: a wait that starts over doesn't report them again.</summary>
    private static readonly HashSet<string> Events = new(StringComparer.Ordinal)
    {
        "Announcement", "SideChanged", "AttackResolved", "AttackCancelled", "CombatEnded",
    };

    /// <summary>
    /// Kinds that each turn lists for as long as they are open: one that is gone from the list has been
    /// dealt with or is past, and must not be decided on when a model is back.
    /// </summary>
    private static readonly HashSet<string> Listed = new(StringComparer.Ordinal)
    {
        "NpcPhase", "BuyBackCall", "BuyForwardCall", "Attacked", "RollCall", "PowerOffer", "CalledStep",
    };

    private const int MaxPlays = 20;

    private readonly List<string> _plays = [];
    private readonly List<TurnNeed> _past = [];
    private readonly List<TurnNeed> _news = [];
    private readonly List<ProposalOutcome> _outcomes = [];
    private readonly List<(int Number, string Text)> _instructions = [];
    private IReadOnlyList<TurnNeed> _open = [];

    /// <summary>What is new at the table, oldest first.</summary>
    public IReadOnlyList<TurnNeed> News => _news;

    /// <summary>What was open before and still is.</summary>
    public IReadOnlyList<TurnNeed> StillOpen => _open;

    public IReadOnlyList<ProposalOutcome> Outcomes => _outcomes;

    /// <summary>What was done for the NPCs without a model (<see cref="PlanPlay"/>, <see cref="SafePlay"/>).</summary>
    public IReadOnlyList<string> Plays => _plays;

    /// <summary>What the GM typed, numbered.</summary>
    public IReadOnlyList<(int Number, string Text)> Instructions => _instructions;

    public bool CallsForDecision =>
        _instructions.Count > 0 || _news.Any(n => !Quiet.Contains(n.Kind)) || _outcomes.Any(o => o.FollowUp || o.Result.CameToNothing);

    public void Add(TurnResult turn)
    {
        var needs = turn.Needs ?? [];
        var past = _news.Where(old => Listed.Contains(old.Kind) && !needs.Any(n => !n.IsNew && IsSame(n, old))).ToList();
        _news.RemoveAll(past.Contains);
        _past.AddRange(past);
        _news.AddRange(needs.Where(n => n.IsNew));
        _open = [.. needs.Where(n => !n.IsNew)];
    }

    private static bool IsSame(TurnNeed a, TurnNeed b) =>
        (a.Kind, a.Phase, a.InteractionId, a.CallId, a.OfferId) == (b.Kind, b.Phase, b.InteractionId, b.CallId, b.OfferId)
        // Only a step is one NPC's own; the NPCs of the others are those still to answer
        && (a.Kind != "CalledStep" || (a.NpcIds ?? []).SequenceEqual(b.NpcIds ?? []));

    /// <summary>The needs that were over before they were decided, since this was last asked.</summary>
    public IReadOnlyList<TurnNeed> TakePast()
    {
        List<TurnNeed> past = [.. _past];
        _past.Clear();
        return past;
    }

    /// <summary>The need has been answered.</summary>
    public void Remove(TurnNeed need) => _news.Remove(need);

    /// <summary>These NPCs have answered the need by their plan; the others are the model's to decide for.</summary>
    /// <param name="handedBack">The NPCs whose plan leaves it to the model.</param>
    public void PlayedByPlan(TurnNeed need, IReadOnlyList<int> npcIds, IReadOnlyList<int> handedBack)
    {
        var at = _news.IndexOf(need);
        // The model has decided for those without a plan already
        List<int> left = need.IsForPlansOnly ? [.. handedBack] : [.. (need.NpcIds ?? []).Except(npcIds)];
        if (left.Count == 0 && (npcIds.Count > 0 || need.IsForPlansOnly))
            _news.RemoveAt(at);
        else
            _news[at] = need with
            {
                NpcIds = left,
                IsPlanAsked = true,
                Message = npcIds.Count == 0 ? need.Message : $"{need.Message} (Done by their plan, not yours to decide: {string.Join(", ", npcIds)}.)"
            };
    }

    /// <summary>What was done without a model, for the model to know.</summary>
    public void Played(IEnumerable<string> plays)
    {
        _plays.AddRange(plays);
        if (_plays.Count > MaxPlays)
            _plays.RemoveRange(0, _plays.Count - MaxPlays);
    }

    public void Add(ProposalOutcome outcome) => _outcomes.Add(outcome);

    public void Add(int number, string instruction) => _instructions.Add((number, instruction));

    /// <summary>The GM took these instructions back.</summary>
    public void RemoveInstructions(IReadOnlySet<int> numbers) => _instructions.RemoveAll(i => numbers.Contains(i.Number));

    /// <summary>The wait starts over, so what is open is reported again as new. What happened stays.</summary>
    public void StartOver()
    {
        _news.RemoveAll(n => !Events.Contains(n.Kind));
        _open = [];
    }

    /// <summary>All has been decided but these, which the NPCs' plans are to answer.</summary>
    public void ClearBut(IReadOnlyList<TurnNeed> forPlans)
    {
        Clear();
        _news.AddRange(forPlans.Select(n => n with { IsForPlansOnly = true }));
    }

    public void Clear()
    {
        _news.Clear();
        _open = [];
        _outcomes.Clear();
        _instructions.Clear();
        _plays.Clear();
    }
}
