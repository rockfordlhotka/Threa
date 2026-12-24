using System;
using System.Collections.Generic;
using System.Linq;

namespace GameMechanics.Agents;

/// <summary>What the GM asked a table's agent to do, privately.</summary>
/// <param name="IsRead">The agent has it.</param>
/// <param name="IsDone">The agent says it is carried out.</param>
public sealed record GmInstruction(Guid Id, string Text, DateTime SentAt, bool IsRead = false, bool IsDone = false);

/// <summary>What an agent last said about itself (<c>report_status</c>). It is the agent's word, for the GM to read.</summary>
/// <param name="Model">The model that plays the NPCs.</param>
/// <param name="Doing">What it is doing now, in a few words.</param>
/// <param name="Message">Something it wants the GM to know.</param>
public sealed record NpcAgentStatus(string? Model, string? Doing, string? Message, decimal? SpentUsd, decimal? SpendLimitUsd)
{
    /// <summary>When it first said <see cref="Message"/> (UTC); the desk fills it in.</summary>
    public DateTime? MessageAt { get; init; }
}

/// <summary>A table's agent as the GM page shows it.</summary>
/// <param name="LastSeen">When it last called (UTC); null when it hasn't since the server started.</param>
/// <param name="Status">Null when it hasn't said.</param>
public sealed record NpcAgentNow(bool IsConnected, DateTime? LastSeen, NpcAgentStatus? Status, IReadOnlyList<GmInstruction> Instructions);

/// <summary>
/// The GM's line to a table's agent (design/NPC_AGENT_MCP.md "16. The agent on the GM page"): whether it
/// is there, what it says it is doing, and the GM's private instructions to it, which
/// <see cref="NpcTurnWatcher"/> passes on. In memory (a singleton), like <see cref="NpcProposalQueue"/>.
/// </summary>
public class NpcAgentDesk
{
    public const int MaxTextLength = 1000;
    public const int MaxOpen = 20;
    private const int DoneShown = 3;

    private sealed class Entry
    {
        public int Calls { get; set; }
        public DateTime? LastSeen { get; set; }
        public NpcAgentStatus? Status { get; set; }
        public List<GmInstruction> Instructions { get; } = [];
    }

    private readonly object _lock = new();
    private readonly Dictionary<Guid, Entry> _tables = [];

    /// <summary>How long an agent counts as connected after its last call: its model may be thinking.</summary>
    public TimeSpan Grace { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>How long an agent may be silent before what it said of itself is forgotten: the next may be another.</summary>
    public TimeSpan ForgetAfter { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Raised (outside the lock) with the table id when what the GM page shows changes, except that
    /// an agent going silent raises nothing.</summary>
    public event Action<Guid>? Changed;

    /// <summary>Raised (outside the lock) with the table id when the GM gives an instruction.</summary>
    public event Action<Guid>? Instructed;

    public NpcAgentNow Get(Guid tableId)
    {
        lock (_lock)
            return _tables.TryGetValue(tableId, out var table)
                ? new NpcAgentNow(IsConnected(table), table.LastSeen, table.Status, [.. table.Instructions])
                : new NpcAgentNow(false, null, null, []);
    }

    /// <summary>The agent is making a call; dispose the result when the call is over.</summary>
    public IDisposable Enter(Guid tableId)
    {
        bool cameBack;
        lock (_lock)
        {
            var table = Table(tableId);
            cameBack = !IsConnected(table);
            if (cameBack && DateTime.UtcNow - table.LastSeen >= ForgetAfter)
                table.Status = null;
            table.Calls++;
            table.LastSeen = DateTime.UtcNow;
        }
        if (cameBack)
            Changed?.Invoke(tableId);
        return new Call(this, tableId);
    }

    /// <summary>The agent has sent a request.</summary>
    public void Note(Guid tableId) => Enter(tableId).Dispose();

    /// <summary>The agent says how it is, and which instructions it has carried out.</summary>
    public void Report(Guid tableId, NpcAgentStatus status, IReadOnlyCollection<Guid> done)
    {
        lock (_lock)
        {
            var table = Table(tableId);
            var message = Cut(status.Message, MaxTextLength);
            table.Status = status with
            {
                Model = Cut(status.Model, 100), Doing = Cut(status.Doing, 200), Message = message,
                MessageAt = message is null ? null : message == table.Status?.Message ? table.Status.MessageAt : DateTime.UtcNow
            };
            Mark(table, i => done.Contains(i.Id), i => i with { IsRead = true, IsDone = true });
            var finished = table.Instructions.Where(i => i.IsDone).ToList();
            foreach (var old in finished.Take(finished.Count - DoneShown))
                table.Instructions.Remove(old);
        }
        Changed?.Invoke(tableId);
    }

    /// <summary>The GM tells the agent something; it stays open until the agent has carried it out.</summary>
    /// <returns>Why it wasn't sent, or null.</returns>
    public string? Instruct(Guid tableId, string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text))
            return "Write what the agent should do.";
        if (text.Length > MaxTextLength)
            return $"An instruction is at most {MaxTextLength} characters.";
        lock (_lock)
        {
            var table = Table(tableId);
            if (table.Instructions.Count(i => !i.IsDone) >= MaxOpen)
                return $"The agent still has {MaxOpen} instructions to carry out. Remove some first.";
            table.Instructions.Add(new GmInstruction(Guid.NewGuid(), text, DateTime.UtcNow));
        }
        Instructed?.Invoke(tableId);
        Changed?.Invoke(tableId);
        return null;
    }

    /// <summary>Takes an instruction off the list. An agent finds it gone the next time it waits.</summary>
    public void Remove(Guid tableId, Guid instructionId)
    {
        lock (_lock)
            Table(tableId).Instructions.RemoveAll(i => i.Id == instructionId);
        Changed?.Invoke(tableId);
    }

    /// <summary>The instructions that aren't carried out, oldest first.</summary>
    internal IReadOnlyList<GmInstruction> Open(Guid tableId) => [.. Get(tableId).Instructions.Where(i => !i.IsDone)];

    /// <summary>The agent has these instructions.</summary>
    internal void MarkRead(Guid tableId, IReadOnlyCollection<Guid> instructionIds)
    {
        bool any;
        lock (_lock)
            any = Mark(Table(tableId), i => !i.IsRead && instructionIds.Contains(i.Id), i => i with { IsRead = true });
        if (any)
            Changed?.Invoke(tableId);
    }

    private static bool Mark(Entry table, Predicate<GmInstruction> which, Func<GmInstruction, GmInstruction> change)
    {
        var any = false;
        for (var i = 0; i < table.Instructions.Count; i++)
        {
            if (!which(table.Instructions[i]))
                continue;
            table.Instructions[i] = change(table.Instructions[i]);
            any = true;
        }
        return any;
    }

    private bool IsConnected(Entry table) => table.Calls > 0 || DateTime.UtcNow - table.LastSeen < Grace;

    private Entry Table(Guid tableId) =>
        _tables.TryGetValue(tableId, out var table) ? table : _tables[tableId] = new Entry();

    private static string? Cut(string? text, int length) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Trim() is var t && t.Length > length ? t[..length] + "…" : t;

    private sealed class Call(NpcAgentDesk desk, Guid tableId) : IDisposable
    {
        private bool _isOver;

        public void Dispose()
        {
            lock (desk._lock)
            {
                if (_isOver)
                    return;
                _isOver = true;
                var table = desk.Table(tableId);
                table.Calls--;
                table.LastSeen = DateTime.UtcNow;
            }
        }
    }
}
