using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace GameMechanics.Messaging;

/// <summary>
/// Singleton service to manage active targeting interactions.
/// </summary>
/// <remarks>
/// The <see cref="IDiceRoller"/> is shared by every resolution, so in production it
/// must be thread-safe (<see cref="RandomDiceRoller"/> is).
/// </remarks>
public class TargetingInteractionManager : ITargetingInteractionManager
{
    private readonly ConcurrentDictionary<Guid, TargetingInteraction> _interactions = new();
    private readonly ConcurrentDictionary<int, Queue<Guid>> _defenderQueues = new();
    private readonly ConcurrentDictionary<int, Guid> _activeDefenderInteractions = new();
    /// <summary>One lock per exchange: its state changes (update, cancel, resolve) are atomic.</summary>
    private readonly ConcurrentDictionary<Guid, object> _interactionLocks = new();
    private readonly ITimeEventPublisher _publisher;
    private readonly IDiceRoller _diceRoller;
    private readonly ILogger<TargetingInteractionManager> _logger;
    private readonly IExchangeResolutionCheck? _resolutionCheck;
    private readonly object _queueLock = new();

    /// <inheritdoc />
    public event EventHandler<TargetingChangedEventArgs>? InteractionChanged;

    /// <summary>How long a resolved or cancelled exchange is kept (to read its result) before it is forgotten.</summary>
    public TimeSpan FinishedRetention { get; set; } = TimeSpan.FromMinutes(5);

    /// <param name="resolutionCheck">What is checked again as each exchange resolves (stage 19: the battle map's facts,
    /// <see cref="Map.MapResolutionCheck"/>); none: exchanges resolve as their sides left them.</param>
    public TargetingInteractionManager(
        ITimeEventPublisher publisher,
        IDiceRoller diceRoller,
        ILogger<TargetingInteractionManager> logger,
        IExchangeResolutionCheck? resolutionCheck = null)
    {
        _publisher = publisher;
        _diceRoller = diceRoller;
        _logger = logger;
        _resolutionCheck = resolutionCheck;
    }

    /// <summary>
    /// Starts a new targeting interaction.
    /// </summary>
    public async Task<(TargetingInteraction Interaction, int QueuePosition)> StartInteractionAsync(
        Guid tableId,
        int attackerId,
        string attackerName,
        int defenderId,
        string defenderName,
        TargetingAttackerData attackerData)
    {
        var interaction = new TargetingInteraction
        {
            TableId = tableId,
            AttackerId = attackerId,
            AttackerName = attackerName,
            DefenderId = defenderId,
            DefenderName = defenderName,
            AttackerData = attackerData
        };

        _interactions[interaction.InteractionId] = interaction;

        int queuePosition;

        lock (_queueLock)
        {
            // Check if defender already has an active interaction
            if (_activeDefenderInteractions.TryGetValue(defenderId, out _))
            {
                // Add to queue
                var queue = _defenderQueues.GetOrAdd(defenderId, _ => new Queue<Guid>());
                queue.Enqueue(interaction.InteractionId);
                queuePosition = queue.Count;
            }
            else
            {
                // Set as active
                _activeDefenderInteractions[defenderId] = interaction.InteractionId;
                queuePosition = 0;
            }
        }

        _logger.LogInformation(
            "Started targeting interaction {InteractionId}: {AttackerName} -> {DefenderName}, Queue position: {QueuePosition}",
            interaction.InteractionId, attackerName, defenderName, queuePosition);

        // Publish targeting request
        var message = new TargetingRequestMessage
        {
            InteractionId = interaction.InteractionId,
            TableId = tableId,
            AttackerId = attackerId,
            AttackerName = attackerName,
            DefenderId = defenderId,
            DefenderName = defenderName,
            AttackerData = attackerData
        };

        await EnsureConnectedAsync();
        await _publisher.PublishTargetingRequestAsync(message);

        return (interaction, queuePosition);
    }

    /// <summary>
    /// Gets an interaction by ID.
    /// </summary>
    public TargetingInteraction? GetInteraction(Guid interactionId)
    {
        return _interactions.TryGetValue(interactionId, out var interaction) ? interaction : null;
    }

    /// <summary>
    /// Gets the active interaction for a defender.
    /// </summary>
    public TargetingInteraction? GetActiveInteractionForDefender(int defenderId)
    {
        if (_activeDefenderInteractions.TryGetValue(defenderId, out var interactionId))
        {
            return GetInteraction(interactionId);
        }
        return null;
    }

    /// <summary>
    /// Gets the active interaction where the character is the attacker.
    /// </summary>
    public TargetingInteraction? GetActiveInteractionForAttacker(int attackerId)
    {
        return _interactions.Values.FirstOrDefault(i =>
            i.AttackerId == attackerId &&
            i.State != TargetingState.Resolved &&
            i.State != TargetingState.Cancelled);
    }

    /// <inheritdoc />
    public IReadOnlyList<TargetingInteraction> GetOpenInteractionsForTable(Guid tableId) =>
        _interactions.Values
            .Where(i => i.TableId == tableId && !IsFinished(i))
            .OrderBy(i => i.CreatedAt)
            .ToList();

    /// <summary>
    /// Gets all pending interactions for a defender (queued).
    /// </summary>
    public IReadOnlyList<TargetingInteraction> GetPendingInteractionsForDefender(int defenderId)
    {
        var result = new List<TargetingInteraction>();

        // Add active interaction first
        var active = GetActiveInteractionForDefender(defenderId);
        if (active != null)
        {
            result.Add(active);
        }

        // Add queued interactions
        if (_defenderQueues.TryGetValue(defenderId, out var queue))
        {
            lock (_queueLock)
            {
                foreach (var id in queue)
                {
                    if (_interactions.TryGetValue(id, out var interaction))
                    {
                        result.Add(interaction);
                    }
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Updates attacker data for an interaction.
    /// </summary>
    public async Task UpdateAttackerDataAsync(Guid interactionId, TargetingAttackerData data, bool isConfirmed = false)
    {
        if (!_interactions.TryGetValue(interactionId, out var interaction))
        {
            _logger.LogWarning("Attempted to update non-existent interaction {InteractionId}", interactionId);
            return;
        }

        bool bothConfirmed;
        bool unconfirmed;
        lock (LockFor(interactionId))
        {
            if (IsFinished(interaction))
            {
                _logger.LogDebug("Ignored attacker update for finished interaction {InteractionId}", interactionId);
                return;
            }

            unconfirmed = interaction.AttackerConfirmed && !isConfirmed;
            interaction.AttackerData = data;
            interaction.AttackerConfirmed = isConfirmed;
            interaction.UpdatedAt = DateTime.UtcNow;
            if (isConfirmed)
            {
                interaction.State = TargetingState.AttackerConfirmed;
            }
            bothConfirmed = interaction.AttackerConfirmed && interaction.DefenderConfirmed;
        }

        _logger.LogDebug("Updated attacker data for interaction {InteractionId}, Confirmed: {Confirmed}",
            interactionId, isConfirmed);
        if (unconfirmed)
            RaiseChanged(interaction, TargetingChange.AttackerUnconfirmed);

        var message = new TargetingUpdateMessage
        {
            InteractionId = interactionId,
            TableId = interaction.TableId,
            IsFromAttacker = true,
            AttackerData = data,
            IsConfirmed = isConfirmed
        };

        await EnsureConnectedAsync();
        await _publisher.PublishTargetingUpdateAsync(message);

        if (bothConfirmed)
        {
            await ResolveInteractionAsync(interactionId);
        }
    }

    /// <summary>
    /// Updates defender data for an interaction.
    /// </summary>
    public async Task UpdateDefenderDataAsync(Guid interactionId, TargetingDefenderData data, bool isConfirmed = false)
    {
        if (!_interactions.TryGetValue(interactionId, out var interaction))
        {
            _logger.LogWarning("Attempted to update non-existent interaction {InteractionId}", interactionId);
            return;
        }

        bool bothConfirmed;
        bool unconfirmed;
        lock (LockFor(interactionId))
        {
            if (IsFinished(interaction))
            {
                _logger.LogDebug("Ignored defender update for finished interaction {InteractionId}", interactionId);
                return;
            }

            unconfirmed = interaction.DefenderConfirmed && !isConfirmed;
            interaction.DefenderData = data;
            interaction.DefenderConfirmed = isConfirmed;
            interaction.UpdatedAt = DateTime.UtcNow;
            if (interaction.State == TargetingState.Initiated)
            {
                interaction.State = TargetingState.DefenderViewing;
            }
            if (isConfirmed)
            {
                interaction.State = TargetingState.DefenderConfirmed;
            }
            bothConfirmed = interaction.AttackerConfirmed && interaction.DefenderConfirmed;
        }

        _logger.LogDebug("Updated defender data for interaction {InteractionId}, Confirmed: {Confirmed}",
            interactionId, isConfirmed);
        if (unconfirmed)
            RaiseChanged(interaction, TargetingChange.DefenderUnconfirmed);

        var message = new TargetingUpdateMessage
        {
            InteractionId = interactionId,
            TableId = interaction.TableId,
            IsFromAttacker = false,
            DefenderData = data,
            IsConfirmed = isConfirmed
        };

        await EnsureConnectedAsync();
        await _publisher.PublishTargetingUpdateAsync(message);

        if (bothConfirmed)
        {
            await ResolveInteractionAsync(interactionId);
        }
    }

    /// <summary>
    /// Marks the attacker as confirmed.
    /// </summary>
    public async Task ConfirmAttackerAsync(Guid interactionId)
    {
        if (!_interactions.TryGetValue(interactionId, out var interaction))
        {
            return;
        }

        await UpdateAttackerDataAsync(interactionId, interaction.AttackerData, isConfirmed: true);
    }

    /// <summary>
    /// Marks the defender as confirmed.
    /// </summary>
    public async Task ConfirmDefenderAsync(Guid interactionId)
    {
        if (!_interactions.TryGetValue(interactionId, out var interaction) || interaction.DefenderData == null)
        {
            return;
        }

        await UpdateDefenderDataAsync(interactionId, interaction.DefenderData, isConfirmed: true);
    }

    /// <summary>
    /// Cancels a targeting interaction. A resolved exchange stays resolved (its result may
    /// already be applied), and cancelling twice does nothing.
    /// </summary>
    public Task CancelAsync(Guid interactionId, string? reason = null) =>
        CancelAsync(interactionId, reason, atResolution: false);

    // CancelAsync; `atResolution`: called off as it came to resolve (stage 19, the map's facts taken again)
    private async Task CancelAsync(Guid interactionId, string? reason, bool atResolution)
    {
        if (!_interactions.TryGetValue(interactionId, out var interaction))
        {
            return;
        }

        lock (LockFor(interactionId))
        {
            if (IsFinished(interaction))
            {
                return;
            }
            interaction.State = TargetingState.Cancelled;
            interaction.CancelReason = reason;
            interaction.CalledOffAtResolution = atResolution;
            interaction.UpdatedAt = DateTime.UtcNow;
        }

        _logger.LogInformation("Cancelled targeting interaction {InteractionId}: {Reason}",
            interactionId, reason ?? "No reason provided");
        RaiseChanged(interaction, TargetingChange.Cancelled);

        // Clean up queues
        RemoveFromQueues(interaction);

        var message = new TargetingCancelledMessage
        {
            InteractionId = interactionId,
            TableId = interaction.TableId,
            AttackerId = interaction.AttackerId,
            DefenderId = interaction.DefenderId,
            Reason = reason
        };

        await EnsureConnectedAsync();
        await _publisher.PublishTargetingCancelledAsync(message);

        // Process next in queue
        await ProcessNextInQueueAsync(interaction.DefenderId);
    }

    /// <summary>
    /// Resolves the targeting interaction and calculates results. An exchange resolves exactly
    /// once: a later call (both sides confirming at the same moment, or a re-confirm) returns the
    /// first result without rolling again; a cancelled exchange returns null.
    /// </summary>
    public async Task<TargetingResolutionData?> ResolveInteractionAsync(Guid interactionId)
    {
        if (!_interactions.TryGetValue(interactionId, out var interaction))
        {
            return null;
        }

        // Stage 19: what is checked again as it resolves (the battle map's facts taken again: moving, range, cover,
        // light; out of reach, range or sight calls it off). Read before the exchange's lock (it's async), on the sides
        // as they are; if a side changes meanwhile it is read again
        ExchangeAtResolution? check = null;
        TargetingAttackerData? checkedAttack = null;
        TargetingDefenderData? checkedDefense = null;
        for (int attempt = 0; _resolutionCheck != null && attempt < MaxResolutionChecks; attempt++)
        {
            lock (LockFor(interactionId))
            {
                if (IsFinished(interaction) || interaction.DefenderData == null)
                    break; // as below
                if (ReferenceEquals(checkedAttack, interaction.AttackerData) && ReferenceEquals(checkedDefense, interaction.DefenderData))
                    break; // read on the sides as they are
                checkedAttack = interaction.AttackerData;
                checkedDefense = interaction.DefenderData;
            }
            try
            {
                check = await _resolutionCheck.CheckAsync(interaction, checkedAttack!, checkedDefense!);
            }
            catch (Exception ex)
            {
                // The map can't be read: the exchange resolves as its sides left it
                _logger.LogWarning(ex, "Checking interaction {InteractionId} again at resolution failed; it resolves as it is", interactionId);
                check = null;
            }
        }

        TargetingResolutionData resolution;
        string? callOff = null;
        lock (LockFor(interactionId))
        {
            if (interaction.State == TargetingState.Resolved)
            {
                return interaction.Resolution;
            }
            if (interaction.State == TargetingState.Cancelled)
            {
                return null;
            }
            if (interaction.DefenderData == null)
            {
                _logger.LogWarning("Cannot resolve interaction {InteractionId}: Defender data is null", interactionId);
                return null;
            }

            // The check holds only for the sides it read (a side changed after the last read resolves as it is)
            if (check != null && (!ReferenceEquals(checkedAttack, interaction.AttackerData) || !ReferenceEquals(checkedDefense, interaction.DefenderData)))
                check = null;
            if (check?.CallOff is { } reason)
            {
                callOff = reason;
                resolution = null!;
            }
            else
            {
                var attack = check?.Attack ?? interaction.AttackerData;
                var defense = check?.Defense ?? interaction.DefenderData;
                resolution = ResolveLocked(attack, defense);
                if (check != null)
                    resolution.MapChanges.AddRange(check.Changes);
                // The sides as they resolved (what the result, the hit and the attacker's aftermath read)
                interaction.AttackerData = attack;
                interaction.DefenderData = defense;
                interaction.Resolution = resolution;
                interaction.State = TargetingState.Resolved;
                interaction.UpdatedAt = DateTime.UtcNow;
            }
        }

        if (callOff != null)
        {
            // Called off and refunded (ExchangePayments follows the change), never rolled
            _logger.LogInformation("Interaction {InteractionId} called off at resolution: {Reason}", interactionId, callOff);
            await CancelAsync(interactionId, callOff, atResolution: true);
            return null;
        }

        _logger.LogInformation("Resolved targeting interaction {InteractionId}: Hit={IsHit}, SV={SV}",
            interactionId, resolution.IsHit, resolution.SuccessValue);
        RaiseChanged(interaction, TargetingChange.Resolved);

        // Clean up queues
        RemoveFromQueues(interaction);

        var message = new TargetingResultMessage
        {
            InteractionId = interactionId,
            TableId = interaction.TableId,
            AttackerId = interaction.AttackerId,
            DefenderId = interaction.DefenderId,
            Resolution = resolution
        };

        await EnsureConnectedAsync();
        await _publisher.PublishTargetingResultAsync(message);

        // Process next in queue
        await ProcessNextInQueueAsync(interaction.DefenderId);

        return resolution;
    }

    /// <summary>How many times the resolution check is read again when a side changes while it is read.</summary>
    private const int MaxResolutionChecks = 3;

    // The roll, under the exchange's lock, so cancels, late updates and other resolves see either the whole result or
    // none of it. If the resolver throws, nothing has changed and the exchange can still be cancelled.
    private TargetingResolutionData ResolveLocked(TargetingAttackerData attackerData, TargetingDefenderData defenderData) =>
        attackerData.ActionType switch
        {
            TargetingActionType.RangedAttack => TargetingResolver.ResolveRangedAttack(attackerData, defenderData, _diceRoller),
            TargetingActionType.Medical => TargetingResolver.ResolveMedicalAction(attackerData, _diceRoller),
            _ => TargetingResolver.ResolveMeleeAttack(attackerData, defenderData, _diceRoller)
        };

    /// <summary>
    /// Connects the publisher if nobody has yet. The GM and play pages connect it, but a
    /// headless caller (tests, an agent endpoint) may be the first to publish.
    /// </summary>
    private async Task EnsureConnectedAsync()
    {
        if (!_publisher.IsConnected)
            await _publisher.ConnectAsync();
    }

    private void RemoveFromQueues(TargetingInteraction interaction)
    {
        lock (_queueLock)
        {
            // Remove from active if it's the active one
            if (_activeDefenderInteractions.TryGetValue(interaction.DefenderId, out var activeId) &&
                activeId == interaction.InteractionId)
            {
                _activeDefenderInteractions.TryRemove(interaction.DefenderId, out _);
            }

            // Remove from queue if it's in queue
            if (_defenderQueues.TryGetValue(interaction.DefenderId, out var queue))
            {
                var newQueue = new Queue<Guid>(queue.Where(id => id != interaction.InteractionId));
                _defenderQueues[interaction.DefenderId] = newQueue;
            }
        }

        // Remove from interactions dictionary after a delay to allow result retrieval
        _ = Task.Run(async () =>
        {
            await Task.Delay(FinishedRetention);
            _interactions.TryRemove(interaction.InteractionId, out _);
            _interactionLocks.TryRemove(interaction.InteractionId, out _);
        });
    }

    // A handler's failure is logged, not passed on to whoever changed the exchange
    private void RaiseChanged(TargetingInteraction interaction, TargetingChange change)
    {
        try
        {
            InteractionChanged?.Invoke(this, new TargetingChangedEventArgs(interaction, change));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Handling {Change} of targeting interaction {InteractionId} failed", change, interaction.InteractionId);
        }
    }

    private object LockFor(Guid interactionId) => _interactionLocks.GetOrAdd(interactionId, _ => new object());

    private static bool IsFinished(TargetingInteraction interaction) =>
        interaction.State is TargetingState.Resolved or TargetingState.Cancelled;

    private async Task ProcessNextInQueueAsync(int defenderId)
    {
        TargetingInteraction? nextInteraction = null;

        lock (_queueLock)
        {
            // Check if there's already an active interaction
            if (_activeDefenderInteractions.ContainsKey(defenderId))
            {
                return;
            }

            // Get next from queue
            if (_defenderQueues.TryGetValue(defenderId, out var queue) && queue.Count > 0)
            {
                var nextId = queue.Dequeue();
                if (_interactions.TryGetValue(nextId, out nextInteraction))
                {
                    _activeDefenderInteractions[defenderId] = nextId;
                }
            }
        }

        if (nextInteraction != null)
        {
            _logger.LogInformation("Processing next in queue for defender {DefenderId}: {InteractionId}",
                defenderId, nextInteraction.InteractionId);

            // Re-publish the request for the next interaction
            var message = new TargetingRequestMessage
            {
                InteractionId = nextInteraction.InteractionId,
                TableId = nextInteraction.TableId,
                AttackerId = nextInteraction.AttackerId,
                AttackerName = nextInteraction.AttackerName,
                DefenderId = nextInteraction.DefenderId,
                DefenderName = nextInteraction.DefenderName,
                AttackerData = nextInteraction.AttackerData
            };

            await EnsureConnectedAsync();
            await _publisher.PublishTargetingRequestAsync(message);
        }
    }

    /// <summary>
    /// Marks damage as accepted by the defender.
    /// </summary>
    public async Task AcceptDamageAsync(Guid interactionId)
    {
        if (!_interactions.TryGetValue(interactionId, out var interaction))
        {
            return;
        }

        if (interaction.Resolution == null)
        {
            return;
        }

        _logger.LogInformation("Damage accepted for interaction {InteractionId}", interactionId);

        // Publish updated result with damage accepted
        var message = new TargetingResultMessage
        {
            InteractionId = interactionId,
            TableId = interaction.TableId,
            AttackerId = interaction.AttackerId,
            DefenderId = interaction.DefenderId,
            Resolution = interaction.Resolution,
            DamageAccepted = true
        };

        await EnsureConnectedAsync();
        await _publisher.PublishTargetingResultAsync(message);
    }
}
