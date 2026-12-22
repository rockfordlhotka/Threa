using System;
using System.Collections.Generic;
using System.Linq;
using GameMechanics.Messaging;

namespace GameMechanics.Agents;

/// <summary>A finished exchange the tracker keeps for the agent's next <c>wait_for_npc_turn</c>.</summary>
/// <param name="Interaction">The exchange as it ended: resolved (with its <c>Resolution</c>) or called off
/// (with its <c>CancelReason</c>). The manager keeps a finished exchange only a few minutes; this holds it
/// until the watcher reports it.</param>
/// <param name="FinishedAt">When it ended.</param>
public sealed record TrackedExchange(TargetingInteraction Interaction, DateTime FinishedAt);

/// <summary>
/// The exchanges an NPC agent started whose result no waiting tool call will carry (an attack or a
/// power attack whose tool returned at lock-in, design/NPC_AGENT_MCP.md stage 13): tracked here so
/// <see cref="NpcTurnWatcher"/> can report each one to the agent once - through <c>wait_for_npc_turn</c>,
/// as an <c>AttackResolved</c> or <c>AttackCancelled</c> need - however late the agent waits. The
/// manager forgets a finished exchange after a few minutes, so the exchange itself is kept here until
/// the watcher reports it (and then <see cref="Forget"/> drops it: each result is reported once).
/// In memory, like the exchanges themselves (a singleton): a server restart drops the reports, as it
/// drops the exchanges.
/// </summary>
/// <remarks>
/// <see cref="NpcAgentActions"/> calls <see cref="Track"/> for every exchange its attack tools start
/// when no tool call waits for it; an exchange a tool waits for (waitForResult) is never tracked, so
/// the tool's own result is the only one the agent gets.
/// </remarks>
public sealed class NpcExchangeTracker
{
    private readonly object _lock = new();
    private readonly HashSet<Guid> _tracked = [];
    private readonly Dictionary<Guid, TrackedExchange> _finished = [];
    private readonly ITargetingInteractionManager _targeting;

    public NpcExchangeTracker(ITargetingInteractionManager targeting)
    {
        _targeting = targeting;
        targeting.InteractionChanged += OnInteractionChanged;
    }

    /// <summary>How long a finished exchange stays unreported before it is dropped (the agent never
    /// came back for it): as long as the exchange's books keep its result (ExchangePayments).</summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromHours(12);

    /// <summary>Raised (outside the lock) with the table id whenever a tracked exchange finishes, so
    /// a waiting <see cref="NpcTurnWatcher"/> wakes on it.</summary>
    public event Action<Guid>? Changed;

    /// <summary>Starts tracking an exchange the agent started and no tool call will wait for. It may
    /// already have ended (the target answered fast): it is kept then at once, as the change would.</summary>
    public void Track(Guid interactionId)
    {
        TrackedExchange? finished = null;
        lock (_lock)
        {
            Prune();
            if (_finished.TryGetValue(interactionId, out var kept))
            {
                // Already kept (a second Track of the same exchange): nothing to do
                finished = kept;
            }
            else if (_targeting.GetInteraction(interactionId) is { State: TargetingState.Resolved or TargetingState.Cancelled } done)
            {
                // It already ended (the target answered fast): keep it now, as the change event would have
                finished = new TrackedExchange(done, DateTime.UtcNow);
                _finished[interactionId] = finished;
            }
            else
            {
                _tracked.Add(interactionId);
            }
        }
        if (finished != null)
            Changed?.Invoke(finished.Interaction.TableId);
    }

    /// <summary>The tracked exchanges that have finished at <paramref name="tableId"/>: resolved or
    /// called off, oldest first. The watcher reports them and <see cref="Forget"/>s them.</summary>
    public IReadOnlyList<TrackedExchange> Finished(Guid tableId)
    {
        lock (_lock)
            return _finished.Values.Where(t => t.Interaction.TableId == tableId)
                .OrderBy(t => t.FinishedAt).ToList();
    }

    /// <summary>Drops finished exchanges (the watcher reports them once; a result it dropped is not
    /// reported again, however old the cursor the agent waits with).</summary>
    public void Forget(params Guid[] interactionIds)
    {
        lock (_lock)
            foreach (var id in interactionIds)
            {
                _tracked.Remove(id);
                _finished.Remove(id);
            }
    }

    // The manager changed an exchange: a tracked one that finished is kept for the watcher
    private void OnInteractionChanged(object? sender, TargetingChangedEventArgs e)
    {
        if (e.Change is not (TargetingChange.Resolved or TargetingChange.Cancelled))
            return;
        TrackedExchange? finished;
        lock (_lock)
        {
            if (!_tracked.Contains(e.Interaction.InteractionId))
                return;
            _tracked.Remove(e.Interaction.InteractionId);
            _finished[e.Interaction.InteractionId] = finished = new TrackedExchange(e.Interaction, DateTime.UtcNow);
            Prune();
        }
        Changed?.Invoke(finished.Interaction.TableId);
    }

    // Finished exchanges past their retention, and tracked ones the manager has forgotten without a
    // change ever reaching here (a server restart drops the exchanges but not this list's history):
    // holding the lock. Called from Track and OnInteractionChanged
    private void Prune()
    {
        var deadline = DateTime.UtcNow - Retention;
        foreach (var id in _finished.Where(pair => pair.Value.FinishedAt < deadline).Select(pair => pair.Key).ToList())
            _finished.Remove(id);
    }
}
