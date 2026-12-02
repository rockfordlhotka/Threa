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
    /// <summary>Exchanges whose resolution has started; each is resolved by exactly one caller.</summary>
    private readonly ConcurrentDictionary<Guid, byte> _resolutionClaims = new();
    private readonly ITimeEventPublisher _publisher;
    private readonly IDiceRoller _diceRoller;
    private readonly ILogger<TargetingInteractionManager> _logger;
    private readonly object _queueLock = new();

    public TargetingInteractionManager(
        ITimeEventPublisher publisher,
        IDiceRoller diceRoller,
        ILogger<TargetingInteractionManager> logger)
    {
        _publisher = publisher;
        _diceRoller = diceRoller;
        _logger = logger;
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
        if (IsFinished(interaction))
        {
            _logger.LogDebug("Ignored attacker update for finished interaction {InteractionId}", interactionId);
            return;
        }

        interaction.AttackerData = data;
        interaction.AttackerConfirmed = isConfirmed;
        interaction.UpdatedAt = DateTime.UtcNow;

        if (isConfirmed)
        {
            interaction.State = TargetingState.AttackerConfirmed;
        }

        _logger.LogDebug("Updated attacker data for interaction {InteractionId}, Confirmed: {Confirmed}",
            interactionId, isConfirmed);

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

        // Check if both parties confirmed
        if (interaction.AttackerConfirmed && interaction.DefenderConfirmed)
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
        if (IsFinished(interaction))
        {
            _logger.LogDebug("Ignored defender update for finished interaction {InteractionId}", interactionId);
            return;
        }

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

        _logger.LogDebug("Updated defender data for interaction {InteractionId}, Confirmed: {Confirmed}",
            interactionId, isConfirmed);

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

        // Check if both parties confirmed
        if (interaction.AttackerConfirmed && interaction.DefenderConfirmed)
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
    /// Cancels a targeting interaction.
    /// </summary>
    public async Task CancelAsync(Guid interactionId, string? reason = null)
    {
        if (!_interactions.TryGetValue(interactionId, out var interaction))
        {
            return;
        }
        // A resolved exchange stays resolved (its result may already be applied); cancelling
        // twice is a no-op. A resolution in progress has claimed the exchange.
        if (IsFinished(interaction) || _resolutionClaims.ContainsKey(interactionId))
        {
            return;
        }

        interaction.State = TargetingState.Cancelled;
        interaction.UpdatedAt = DateTime.UtcNow;

        _logger.LogInformation("Cancelled targeting interaction {InteractionId}: {Reason}",
            interactionId, reason ?? "No reason provided");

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
    /// Resolves the targeting interaction and calculates results.
    /// </summary>
    public async Task<TargetingResolutionData?> ResolveInteractionAsync(Guid interactionId)
    {
        if (!_interactions.TryGetValue(interactionId, out var interaction))
        {
            return null;
        }

        if (interaction.DefenderData == null)
        {
            _logger.LogWarning("Cannot resolve interaction {InteractionId}: Defender data is null", interactionId);
            return null;
        }
        if (interaction.State == TargetingState.Cancelled)
        {
            return null;
        }

        // Resolve once: both sides confirming at the same moment (two circuits, or an agent and a
        // page) both reach here, and a second roll would re-publish a different result that
        // callers apply again. The first caller claims the exchange; later ones get its result.
        if (!_resolutionClaims.TryAdd(interactionId, 0))
        {
            return interaction.Resolution;
        }

        var attackerData = interaction.AttackerData;
        var defenderData = interaction.DefenderData;

        // Use existing resolvers based on action type
        TargetingResolutionData resolution;

        if (attackerData.ActionType == TargetingActionType.RangedAttack)
        {
            resolution = TargetingResolver.ResolveRangedAttack(attackerData, defenderData, _diceRoller);
        }
        else if (attackerData.ActionType == TargetingActionType.Medical)
        {
            resolution = TargetingResolver.ResolveMedicalAction(attackerData, _diceRoller);
        }
        else
        {
            resolution = TargetingResolver.ResolveMeleeAttack(attackerData, defenderData, _diceRoller);
        }

        interaction.Resolution = resolution;
        interaction.State = TargetingState.Resolved;
        interaction.UpdatedAt = DateTime.UtcNow;

        _logger.LogInformation("Resolved targeting interaction {InteractionId}: Hit={IsHit}, SV={SV}",
            interactionId, resolution.IsHit, resolution.SuccessValue);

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
            await Task.Delay(TimeSpan.FromMinutes(5));
            _interactions.TryRemove(interaction.InteractionId, out _);
            _resolutionClaims.TryRemove(interaction.InteractionId, out _);
        });
    }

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
