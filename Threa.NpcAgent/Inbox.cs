using System.Text.Json;
using System.Text.Json.Nodes;

namespace Threa.NpcAgent;

/// <summary>An action the model proposed, and what came of it.</summary>
public sealed record ProposalOutcome(string Tool, string Arguments, ToolResult Result)
{
    /// <summary>True when the NPC may want to do something else instead.</summary>
    public bool NeedsAnotherDecision => Result.IsError || Outcome is "Rejected" or "Failed";

    /// <summary>The result's <c>Outcome</c> (Done, Rejected, ...), when it has one.</summary>
    public string? Outcome
    {
        get
        {
            try
            {
                return JsonNode.Parse(Result.Text) is JsonObject o
                    ? o.FirstOrDefault(p => p.Key.Equals("outcome", StringComparison.OrdinalIgnoreCase)).Value?.ToString()
                    : null;
            }
            catch (JsonException)
            {
                return null; // a tool that answered in words
            }
        }
    }
}

/// <summary>
/// What has happened at the table since the last decision. Some of it calls for one; the rest waits
/// here until something does, so that the model isn't asked when there is nothing to decide.
/// </summary>
public sealed class Inbox
{
    /// <summary>Kinds that only inform: the next decision reads them.</summary>
    private static readonly HashSet<string> Quiet = new(StringComparer.Ordinal)
    {
        "CombatStarted", "AttackResolved", "Gathering", "ExtendedConcentration",
    };

    private readonly List<TurnNeed> _news = [];
    private readonly List<ProposalOutcome> _outcomes = [];
    private readonly List<string> _instructions = [];
    private IReadOnlyList<TurnNeed> _open = [];

    /// <summary>What is new at the table, oldest first.</summary>
    public IReadOnlyList<TurnNeed> News => _news;

    /// <summary>What was open before and still is.</summary>
    public IReadOnlyList<TurnNeed> StillOpen => _open;

    public IReadOnlyList<ProposalOutcome> Outcomes => _outcomes;

    /// <summary>What the GM typed.</summary>
    public IReadOnlyList<string> Instructions => _instructions;

    public bool CallsForDecision =>
        _instructions.Count > 0 || _news.Any(n => !Quiet.Contains(n.Kind)) || _outcomes.Any(o => o.NeedsAnotherDecision);

    public void Add(TurnResult turn)
    {
        var needs = turn.Needs ?? [];
        _news.AddRange(needs.Where(n => n.IsNew));
        _open = [.. needs.Where(n => !n.IsNew)];
    }

    public void Add(ProposalOutcome outcome) => _outcomes.Add(outcome);

    public void Add(string instruction) => _instructions.Add(instruction);

    /// <summary>The table is read afresh after a lost connection: what was open then is reported again.</summary>
    public void ForgetTable()
    {
        _news.Clear();
        _open = [];
    }

    public void Clear()
    {
        ForgetTable();
        _outcomes.Clear();
        _instructions.Clear();
    }
}
