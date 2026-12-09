using System;
using GameMechanics.Combat;

namespace GameMechanics.Messaging;

/// <summary>What changed in a targeted exchange (<see cref="ITargetingInteractionManager.InteractionChanged"/>).</summary>
public enum TargetingChange
{
    /// <summary>The attacker's confirmed side was unconfirmed (an edit).</summary>
    AttackerUnconfirmed,
    /// <summary>The defender's confirmed side was unconfirmed (an edit).</summary>
    DefenderUnconfirmed,
    /// <summary>The exchange was called off before it resolved.</summary>
    Cancelled,
    /// <summary>The exchange resolved.</summary>
    Resolved
}

/// <summary>A change in a targeted exchange.</summary>
public sealed class TargetingChangedEventArgs(TargetingInteraction interaction, TargetingChange change) : EventArgs
{
    public TargetingInteraction Interaction { get; } = interaction;
    public TargetingChange Change { get; } = change;
}

/// <summary>
/// Represents an active targeting interaction between an attacker and defender.
/// </summary>
public class TargetingInteraction
{
    /// <summary>
    /// Unique identifier for this interaction.
    /// </summary>
    public Guid InteractionId { get; init; } = Guid.NewGuid();

    /// <summary>
    /// The table where this interaction is happening.
    /// </summary>
    public Guid TableId { get; init; }

    /// <summary>
    /// ID of the attacking character.
    /// </summary>
    public int AttackerId { get; init; }

    /// <summary>
    /// Name of the attacking character.
    /// </summary>
    public string AttackerName { get; init; } = string.Empty;

    /// <summary>
    /// ID of the defending character.
    /// </summary>
    public int DefenderId { get; init; }

    /// <summary>
    /// Name of the defending character.
    /// </summary>
    public string DefenderName { get; init; } = string.Empty;

    /// <summary>
    /// Current state of the interaction.
    /// </summary>
    public TargetingState State { get; set; } = TargetingState.Initiated;

    /// <summary>
    /// Attacker-provided data.
    /// </summary>
    public TargetingAttackerData AttackerData { get; set; } = new();

    /// <summary>
    /// Defender-provided data.
    /// </summary>
    public TargetingDefenderData? DefenderData { get; set; }

    /// <summary>
    /// Whether the attacker has confirmed their settings.
    /// </summary>
    public bool AttackerConfirmed { get; set; }

    /// <summary>
    /// Whether the defender has confirmed their settings.
    /// </summary>
    public bool DefenderConfirmed { get; set; }

    /// <summary>
    /// Resolution data after the attack is resolved.
    /// </summary>
    public TargetingResolutionData? Resolution { get; set; }

    /// <summary>Why the exchange was called off (the reason given to <see cref="ITargetingInteractionManager.CancelAsync"/>), or null.</summary>
    public string? CancelReason { get; set; }

    /// <summary>
    /// Stage 19: the exchange was called off when it came to resolve, because of where the tokens were then (out of
    /// reach, beyond Extreme range, out of sight; <see cref="IExchangeResolutionCheck"/>); <see cref="CancelReason"/>
    /// says why. Refunded as any called-off exchange.
    /// </summary>
    public bool CalledOffAtResolution { get; set; }

    // Stage 19: a call-off's numbers (distances, range values), for the GM only (ExchangePayments logs them GM-only);
    // CancelReason, which players read, has none. Internal: never given to a page or an agent
    internal string? CallOffDetailForGm { get; set; }

    /// <summary>
    /// When this interaction was created.
    /// </summary>
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;

    /// <summary>
    /// When this interaction was last updated.
    /// </summary>
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
