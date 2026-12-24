using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GameMechanics.Agents;

/// <summary>What an NPC agent proposes.</summary>
public enum ProposalKind
{
    Attack,
    Defend,
    BuyBack,
    BuyForward,
    Stance,
    SkillCheck,
    Rest,
    Reload,
    Unload,
    Medical,
    Equip,
    Unequip,
    Toggle,
    UseItem,
    /// <summary>Stage 12 (design/NPC_AGENT_MCP.md "7. Powers"): casting a power (or beginning a ritual).</summary>
    Power,
    /// <summary>Stage 12: countering someone else's waiting power with an instant.</summary>
    Counter,
    /// <summary>Stage 12: gathering mana for a school.</summary>
    Gather,
    /// <summary>Stage 12: joining an extended action or taking a step in one.</summary>
    ExtendedStep,
    /// <summary>Leaving a running extended action the NPC takes part in (leave_extended_action): its own
    /// kind, so a step waiting for the GM doesn't block a leave (the queue holds one pending proposal
    /// per NPC per kind).</summary>
    LeaveExtended,
    /// <summary>Completing a running extended action as its leader (complete_extended_action): its own
    /// kind, so a step or a leave waiting doesn't block it.</summary>
    CompleteExtended,
    /// <summary>A named action the NPC takes as a player's Anonymous Action does
    /// (design/ACTIONS.md "How Long an Action Takes"): one action, a full round or N rounds, with or
    /// without an attribute check.</summary>
    Action,
    /// <summary>An NPC's disposition change (design/NPC_DISPOSITION.md): it surrenders, switches sides,
    /// is won over, turns on the party. The GM approves or rejects it.</summary>
    Disposition,
    /// <summary>An NPC speaking a line (design/NPC_AGENT_MCP.md stage 9): the GM approves or rejects it,
    /// and on approval the table's log carries the line. Not an action: no AP or FAT, no -1 AS, and it
    /// doesn't break concentration.</summary>
    Speech,
    /// <summary>A batch of new NPCs the agent proposes (design/NPC_AGENT_MCP.md "NPC generation"): the GM
    /// approves the whole batch, and on approval the server creates one template per archetype and spawns
    /// the requested number of NPCs from each, hidden. Not an action on an NPC: NpcId is 0.</summary>
    CreateNpcs,
    /// <summary>A hidden NPC steps out of hiding (finding 5): the GM approves it, and on approval the NPC
    /// is made visible to the players - the GM's reveal command (<c>NpcVisibilitySetter</c>). Not an
    /// action: no AP or FAT.</summary>
    Reveal,
    /// <summary>A plan for some NPCs (design/NPC_AGENT_MCP.md "15. NPC plans"): the GM approves it once, and
    /// what it says is done without asking again. NpcId is its first NPC.</summary>
    Plan
    // No Move: an agent moves its NPCs at once (Rocky 2026-12-07; NpcAgentActions.MoveAsync), as it turns them
}

/// <summary>Where a proposal stands.</summary>
public enum ProposalStatus
{
    /// <summary>Waiting for the GM.</summary>
    Pending,
    Approved,
    Rejected,
    /// <summary>The agent stopped waiting (its call or task was cancelled, or it timed out).</summary>
    Withdrawn
}

/// <summary>
/// An action an NPC agent wants to take, waiting for the GM. <see cref="Summary"/> is what the
/// GM reads; it's for the GM only (it can reveal what the NPC is about to do).
/// </summary>
public sealed class NpcProposal
{
    public Guid Id { get; } = Guid.NewGuid();
    public required Guid TableId { get; init; }
    public required int NpcId { get; init; }
    public required string NpcName { get; init; }
    public required ProposalKind Kind { get; init; }
    public required string Summary { get; init; }

    /// <summary>For a defense, the exchange it answers; for an attack, the target.</summary>
    public Guid? InteractionId { get; init; }
    public int? TargetId { get; init; }

    public DateTime CreatedAt { get; } = DateTime.UtcNow;
    public ProposalStatus Status { get; internal set; } = ProposalStatus.Pending;

    internal TaskCompletionSource<ProposalStatus> Decision { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>
/// The NPC actions agents have proposed, per table, waiting for the GM to approve or reject
/// them (design/NPC_AGENT_MCP.md, stage 4). In memory (a singleton): a server restart drops
/// pending proposals, and the agent's waiting call or task ends with it.
/// </summary>
public class NpcProposalQueue
{
    private readonly object _lock = new();
    private readonly Dictionary<Guid, NpcProposal> _pending = [];

    /// <summary>Raised (outside the lock) with the table id whenever a table's queue changes.</summary>
    public event Action<Guid>? Changed;

    /// <summary>Adds a proposal for the GM. Refused (returns an error) when the same NPC
    /// already has a proposal of this kind waiting for the same thing.</summary>
    /// <param name="isApproved">The GM has approved it already, with the plan it carries out: it doesn't wait.</param>
    public (NpcProposal? Proposal, string? Error) Submit(NpcProposal proposal, bool isApproved = false)
    {
        lock (_lock)
        {
            // A batch of new NPCs isn't one NPC's: several may wait at once
            var duplicate = proposal.Kind == ProposalKind.CreateNpcs ? null : _pending.Values.FirstOrDefault(p =>
                p.TableId == proposal.TableId && p.NpcId == proposal.NpcId && p.Kind == proposal.Kind &&
                (proposal.Kind != ProposalKind.Defend || p.InteractionId == proposal.InteractionId));
            if (duplicate != null)
                return (null, $"{proposal.NpcName} already has a {Describe(proposal.Kind)} waiting for the GM.");
            if (isApproved)
            {
                proposal.Status = ProposalStatus.Approved;
                proposal.Decision.TrySetResult(ProposalStatus.Approved);
                return (proposal, null);
            }
            _pending[proposal.Id] = proposal;
        }
        Changed?.Invoke(proposal.TableId);
        return (proposal, null);
    }

    /// <summary>The table's proposals waiting for the GM, oldest first.</summary>
    public IReadOnlyList<NpcProposal> GetPending(Guid tableId)
    {
        lock (_lock)
            return _pending.Values.Where(p => p.TableId == tableId).OrderBy(p => p.CreatedAt).ToList();
    }

    public NpcProposal? Get(Guid proposalId)
    {
        lock (_lock)
            return _pending.GetValueOrDefault(proposalId);
    }

    /// <summary>GM: approves a pending proposal. False if it's no longer pending.</summary>
    public bool Approve(Guid proposalId) => Decide(proposalId, ProposalStatus.Approved);

    /// <summary>GM: rejects a pending proposal. False if it's no longer pending.</summary>
    public bool Reject(Guid proposalId) => Decide(proposalId, ProposalStatus.Rejected);

    /// <summary>The agent stops waiting. False if the GM already decided.</summary>
    public bool Withdraw(Guid proposalId) => Decide(proposalId, ProposalStatus.Withdrawn);

    /// <summary>
    /// Waits for the GM's decision. Cancelling <paramref name="cancellationToken"/>, or waiting
    /// longer than <paramref name="timeout"/>, withdraws the proposal; a decision the GM made
    /// first still stands.
    /// </summary>
    public async Task<ProposalStatus> WaitForDecisionAsync(NpcProposal proposal, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        using (cts.Token.Register(() => Withdraw(proposal.Id)))
            return await proposal.Decision.Task.ConfigureAwait(false);
    }

    private bool Decide(Guid proposalId, ProposalStatus status)
    {
        NpcProposal? proposal;
        lock (_lock)
        {
            if (!_pending.Remove(proposalId, out proposal))
                return false;
            proposal.Status = status;
        }
        proposal.Decision.TrySetResult(status);
        Changed?.Invoke(proposal.TableId);
        return true;
    }

    internal static string Describe(ProposalKind kind) => kind switch
    {
        ProposalKind.Attack => "attack",
        ProposalKind.Defend => "defense",
        ProposalKind.BuyBack => "buy-back declaration",
        ProposalKind.Stance => "stance change",
        ProposalKind.SkillCheck => "skill check",
        ProposalKind.Rest => "rest",
        ProposalKind.Reload => "reload",
        ProposalKind.Unload => "unload",
        ProposalKind.Medical => "medical treatment",
        ProposalKind.Equip => "equipment change",
        ProposalKind.Unequip => "equipment change",
        ProposalKind.Toggle => "item effect toggle",
        ProposalKind.UseItem => "item use",
        ProposalKind.Power => "power",
        ProposalKind.Counter => "counter",
        ProposalKind.Gather => "mana gathering",
        ProposalKind.ExtendedStep => "extended action step",
        ProposalKind.LeaveExtended => "extended action leave",
        ProposalKind.CompleteExtended => "extended action completion",
        ProposalKind.Action => "named action",
        ProposalKind.Disposition => "disposition change",
        ProposalKind.Speech => "line of speech",
        ProposalKind.CreateNpcs => "new NPCs",
        ProposalKind.Reveal => "reveal",
        ProposalKind.Plan => "plan",
        _ => "buy-forward declaration"
    };
}
