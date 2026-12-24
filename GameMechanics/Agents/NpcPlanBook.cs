using System;
using System.Collections.Generic;
using System.Linq;

namespace GameMechanics.Agents;

/// <summary>A plan being followed, as the GM page shows it.</summary>
/// <param name="Following">The NPCs that still follow it.</param>
/// <param name="LastStep">What an NPC last did by it, or null.</param>
public sealed record NpcPlanInPlay(NpcPlan Plan, string Text, IReadOnlyList<string> Following, string? LastStep);

/// <summary>
/// The plans the GM has approved and how far they have come (design/NPC_AGENT_MCP.md "15. NPC plans").
/// In memory (a singleton), like <see cref="NpcProposalQueue"/>: a server restart ends them, and the
/// agent decides for the NPCs again.
/// </summary>
public class NpcPlanBook
{
    private sealed class Entry(NpcPlan plan, string text)
    {
        public NpcPlan Plan { get; } = plan;
        public string Text { get; } = text;
        public HashSet<int> Following { get; } = [.. plan.Npcs.Select(n => n.Id)];
        public HashSet<(int NpcId, int Round, int Phase)> Turns { get; } = [];
        public HashSet<int> Said { get; } = [];
        public int? FirstRound { get; set; }
        public string? LastStep { get; set; }
    }

    private readonly object _lock = new();
    private readonly List<Entry> _entries = [];
    private readonly Dictionary<Guid, int> _combatsEnded = [];

    /// <summary>Raised (outside the lock) with the table id whenever a table's plans change.</summary>
    public event Action<Guid>? Changed;

    /// <summary>How many combats have ended at the table: a plan proposed before the last end is too late.</summary>
    public int CombatsEnded(Guid tableId)
    {
        lock (_lock)
            return _combatsEnded.GetValueOrDefault(tableId);
    }

    /// <summary>Starts an approved plan. Its NPCs leave the plans they followed.</summary>
    /// <param name="text">The plan as the GM approved it.</param>
    /// <param name="combatsEnded"><see cref="CombatsEnded"/> when it was proposed.</param>
    /// <returns>False when a combat has ended since, so the plan was for that one.</returns>
    public bool Start(NpcPlan plan, string text, int combatsEnded)
    {
        lock (_lock)
        {
            if (_combatsEnded.GetValueOrDefault(plan.TableId) != combatsEnded)
                return false;
            foreach (var npc in plan.Npcs)
                LeaveLocked(plan.TableId, npc.Id);
            _entries.Add(new Entry(plan, text));
        }
        Changed?.Invoke(plan.TableId);
        return true;
    }

    /// <summary>The plan an NPC follows, or null.</summary>
    public NpcPlan? For(Guid tableId, int npcId)
    {
        lock (_lock)
            return Find(tableId, npcId)?.Plan;
    }

    public bool Follows(NpcPlan plan, int npcId)
    {
        lock (_lock)
            return _entries.Any(e => e.Plan.Id == plan.Id && e.Following.Contains(npcId));
    }

    /// <summary>The table's plans, oldest first.</summary>
    public IReadOnlyList<NpcPlanInPlay> ForTable(Guid tableId)
    {
        lock (_lock)
            return [.. _entries.Where(e => e.Plan.TableId == tableId).Select(e => new NpcPlanInPlay(e.Plan, e.Text,
                [.. e.Plan.Npcs.Where(n => e.Following.Contains(n.Id)).Select(n => n.Name)], e.LastStep))];
    }

    /// <summary>Ends a plan (the GM stopped it, or its rounds are over).</summary>
    public void Stop(NpcPlan plan)
    {
        lock (_lock)
        {
            if (_entries.RemoveAll(e => e.Plan.Id == plan.Id) == 0)
                return;
        }
        Changed?.Invoke(plan.TableId);
    }

    /// <summary>Ends all the table's plans (its combat is over).</summary>
    public void StopAll(Guid tableId)
    {
        lock (_lock)
        {
            _combatsEnded[tableId] = _combatsEnded.GetValueOrDefault(tableId) + 1;
            if (_entries.RemoveAll(e => e.Plan.TableId == tableId) == 0)
                return;
        }
        Changed?.Invoke(tableId);
    }

    /// <summary>An NPC stops following its plan; the others go on. False when it followed none.</summary>
    public bool Leave(Guid tableId, int npcId)
    {
        lock (_lock)
        {
            if (!LeaveLocked(tableId, npcId))
                return false;
        }
        Changed?.Invoke(tableId);
        return true;
    }

    /// <summary>How many rounds of the plan have gone by; the first time it is asked, none have.</summary>
    internal int RoundsGone(NpcPlan plan, int round)
    {
        lock (_lock)
            return _entries.Find(e => e.Plan.Id == plan.Id) is { } entry ? round - (entry.FirstRound ??= round) : 0;
    }

    /// <summary>Takes an NPC's turn in a phase. False when it had it, so nothing is done twice.</summary>
    internal bool TakeTurn(NpcPlan plan, int npcId, int round, int phase)
    {
        lock (_lock)
            return _entries.Find(e => e.Plan.Id == plan.Id)?.Turns.Add((npcId, round, phase)) == true;
    }

    /// <summary>Gives back a turn in which nothing was done.</summary>
    internal void GiveBackTurn(NpcPlan plan, int npcId, int round, int phase)
    {
        lock (_lock)
            _entries.Find(e => e.Plan.Id == plan.Id)?.Turns.Remove((npcId, round, phase));
    }

    /// <summary>True the first time a rule's line is to be said.</summary>
    internal bool TakeLine(NpcPlan plan, int rule)
    {
        lock (_lock)
            return _entries.Find(e => e.Plan.Id == plan.Id)?.Said.Add(rule) == true;
    }

    internal void Report(NpcPlan plan, string step)
    {
        lock (_lock)
        {
            if (_entries.Find(e => e.Plan.Id == plan.Id) is not { } entry)
                return;
            entry.LastStep = step;
        }
        Changed?.Invoke(plan.TableId);
    }

    private Entry? Find(Guid tableId, int npcId) =>
        _entries.Find(e => e.Plan.TableId == tableId && e.Following.Contains(npcId));

    private bool LeaveLocked(Guid tableId, int npcId)
    {
        if (Find(tableId, npcId) is not { } entry)
            return false;
        entry.Following.Remove(npcId);
        if (entry.Following.Count == 0)
            _entries.Remove(entry);
        return true;
    }
}
