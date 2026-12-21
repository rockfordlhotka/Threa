using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using GameMechanics.Time;
using Threa.Dal.Dto;

namespace GameMechanics.Messaging;

/// <summary>
/// Base class for all time-related messages.
/// </summary>
public abstract class TimeMessageBase
{
    /// <summary>
    /// Unique identifier for this message.
    /// </summary>
    public Guid MessageId { get; init; } = Guid.NewGuid();

    /// <summary>
    /// The campaign this message applies to.
    /// </summary>
    public string CampaignId { get; init; } = string.Empty;

    /// <summary>
    /// When the message was created.
    /// </summary>
    public DateTime Timestamp { get; init; } = DateTime.UtcNow;

    /// <summary>
    /// The GM or system that initiated this message.
    /// </summary>
    public string SourceId { get; init; } = string.Empty;
}

/// <summary>
/// Message to advance time by a specific time event type.
/// </summary>
public class TimeEventMessage : TimeMessageBase
{
    /// <summary>
    /// The type of time event to trigger.
    /// </summary>
    public TimeEventType EventType { get; init; }

    /// <summary>
    /// Number of time units to advance (e.g., 3 rounds).
    /// </summary>
    public int Count { get; init; } = 1;

    /// <summary>
    /// Optional reason/note for the time advancement.
    /// </summary>
    public string? Reason { get; init; }
}

/// <summary>
/// Message to skip time without detailed processing (narrative time skip).
/// </summary>
public class TimeSkipMessage : TimeMessageBase
{
    /// <summary>
    /// The time unit to skip.
    /// </summary>
    public TimeEventType SkipUnit { get; init; }

    /// <summary>
    /// Number of units to skip.
    /// </summary>
    public int Count { get; init; } = 1;

    /// <summary>
    /// Description of what happens during the skip.
    /// </summary>
    public string? NarrativeDescription { get; init; }
}

/// <summary>
/// Message to change combat state.
/// </summary>
public class CombatStateMessage : TimeMessageBase
{
    /// <summary>
    /// Whether combat is starting (true) or ending (false).
    /// </summary>
    public bool EnteringCombat { get; init; }

    /// <summary>
    /// Optional encounter identifier.
    /// </summary>
    public string? EncounterId { get; init; }

    /// <summary>
    /// Optional encounter name for display.
    /// </summary>
    public string? EncounterName { get; init; }
}

/// <summary>
/// Message published after time has been processed, containing results.
/// </summary>
public class TimeResultMessage : TimeMessageBase
{
    /// <summary>
    /// The original message that triggered this result.
    /// </summary>
    public Guid OriginalMessageId { get; init; }

    /// <summary>
    /// The event type that was processed.
    /// </summary>
    public TimeEventType EventType { get; init; }

    /// <summary>
    /// Number of units that were advanced.
    /// </summary>
    public int UnitsAdvanced { get; init; }

    /// <summary>
    /// Current round number after advancement.
    /// </summary>
    public long TotalRounds { get; init; }

    /// <summary>
    /// Display-friendly current time string.
    /// </summary>
    public string CurrentTimeDisplay { get; init; } = string.Empty;

    /// <summary>
    /// Summary messages from the time advancement.
    /// </summary>
    public List<string> SummaryMessages { get; init; } = [];

    /// <summary>
    /// Per-character result summaries.
    /// </summary>
    public List<CharacterTimeResult> CharacterResults { get; init; } = [];

    /// <summary>
    /// Time boundaries that were crossed during this advancement.
    /// </summary>
    public List<TimeEventType> BoundariesCrossed { get; init; } = [];
}

/// <summary>
/// Summary of time effects on a single character.
/// </summary>
public class CharacterTimeResult
{
    /// <summary>
    /// Character identifier.
    /// </summary>
    public int CharacterId { get; init; }

    /// <summary>
    /// Character name for display.
    /// </summary>
    public string CharacterName { get; init; } = string.Empty;

    /// <summary>
    /// AP recovered during this time period.
    /// </summary>
    public int APRecovered { get; init; }

    /// <summary>
    /// FAT recovered during this time period.
    /// </summary>
    public int FATRecovered { get; init; }

    /// <summary>
    /// FAT damage applied during this time period.
    /// </summary>
    public int FATDamageApplied { get; init; }

    /// <summary>
    /// VIT damage applied during this time period.
    /// </summary>
    public int VITDamageApplied { get; init; }

    /// <summary>
    /// Cooldowns that completed.
    /// </summary>
    public List<string> CompletedCooldowns { get; init; } = [];

    /// <summary>
    /// Effects that expired.
    /// </summary>
    public List<string> ExpiredEffects { get; init; } = [];

    /// <summary>
    /// Whether the character passed out.
    /// </summary>
    public bool PassedOut { get; init; }

    /// <summary>
    /// Whether the character died.
    /// </summary>
    public bool Died { get; init; }
}

/// <summary>
/// Message for activity log entries shared across GM and player screens.
/// </summary>
public class ActivityLogMessage
{
    /// <summary>
    /// Unique identifier for this message.
    /// </summary>
    public Guid MessageId { get; init; } = Guid.NewGuid();

    /// <summary>
    /// The table this activity belongs to.
    /// </summary>
    public Guid TableId { get; init; }

    /// <summary>
    /// When the activity occurred.
    /// </summary>
    public DateTime Timestamp { get; init; } = DateTime.Now;

    /// <summary>
    /// The activity message text.
    /// </summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>
    /// The source of the activity (GM, character name, or system).
    /// </summary>
    public string Source { get; init; } = string.Empty;

    /// <summary>
    /// Category of activity for filtering/styling.
    /// </summary>
    public ActivityCategory Category { get; init; } = ActivityCategory.General;

    /// <summary>
    /// For the GM only: the GM table (and its character modal) shows it, the Play page doesn't (a line about a hidden NPC, <see cref="ActivityLogVisibility"/>: a pre-use
    /// skill roll: it can give a hidden NPC away).
    /// </summary>
    public bool GmOnly { get; init; }

    /// <summary>
    /// The GM typed it into the GM table's announcement box (narration for the table), as opposed to an
    /// announcement the app writes in the GM's name (a disposition change, an NPC revealed, a trap noticed). The NPC
    /// agent's <c>Announcement</c> wake fires on these only (design/NPC_AGENT_MCP.md stage 9).
    /// </summary>
    public bool IsGmNarration { get; init; }

    /// <summary>
    /// The line's place in the table's log: set by <see cref="IActivityLogService.Publish"/> when the line
    /// is published, increasing across the whole process, so a reader can ask for the lines after one it
    /// has seen (<see cref="IActivityLogService.GetRecent"/>: the NPC agent's <c>get_table_log</c> and
    /// the watcher's announcement wake). 0 until published.
    /// </summary>
    public long Sequence { get; set; }
}

/// <summary>
/// Categories for activity log entries.
/// </summary>
public enum ActivityCategory
{
    /// <summary>General activity.</summary>
    General,
    /// <summary>Combat-related activity.</summary>
    Combat,
    /// <summary>Time/round advancement.</summary>
    Time,
    /// <summary>GM announcements.</summary>
    Announcement,
    /// <summary>Character actions (skills, spells, etc.).</summary>
    Action,
    /// <summary>An NPC speaking a line proposed by its agent and approved by the GM (design/NPC_AGENT_MCP.md stage 9): italic on every screen.</summary>
    Speech,
    /// <summary>Damage or healing applied.</summary>
    Health,
    /// <summary>Effects applied or removed.</summary>
    Effect,
    /// <summary>Session state changes (start, pause, end).</summary>
    Session,
    /// <summary>Player joined or left.</summary>
    Player
}

/// <summary>
/// Message sent when a character is updated by the GM or system.
/// Players should refresh their character data when receiving this.
/// </summary>
public class CharacterUpdateMessage : TimeMessageBase
{
    /// <summary>
    /// The ID of the character that was updated.
    /// </summary>
    public int CharacterId { get; init; }

    /// <summary>
    /// The type of update that occurred.
    /// </summary>
    public CharacterUpdateType UpdateType { get; init; }

    /// <summary>
    /// Optional description of what changed.
    /// </summary>
    public string? Description { get; init; }

    /// <summary>
    /// The targeted exchange whose payment, refund or result this was, or null
    /// (<see cref="Combat.ExchangePayments"/>).
    /// </summary>
    public Guid? InteractionId { get; init; }
}

/// <summary>
/// Types of character updates.
/// </summary>
public enum CharacterUpdateType
{
    /// <summary>General update, refresh everything.</summary>
    General,
    /// <summary>Damage was applied.</summary>
    Damage,
    /// <summary>Healing was applied.</summary>
    Healing,
    /// <summary>An effect was added.</summary>
    EffectAdded,
    /// <summary>An effect was removed.</summary>
    EffectRemoved,
    /// <summary>Character stats changed.</summary>
    StatsChanged,
    /// <summary>Inventory was modified (item added, removed, or changed).</summary>
    InventoryChanged
}

/// <summary>
/// Message sent when a table setting is updated by the GM.
/// Players should react accordingly (e.g., theme change, session state).
/// </summary>
public class TableUpdateMessage
{
    /// <summary>
    /// Unique identifier for this message.
    /// </summary>
    public Guid MessageId { get; init; } = Guid.NewGuid();

    /// <summary>
    /// The ID of the table that was updated.
    /// </summary>
    public Guid TableId { get; init; }

    /// <summary>
    /// When the update occurred.
    /// </summary>
    public DateTime Timestamp { get; init; } = DateTime.UtcNow;

    /// <summary>
    /// The type of update (e.g., "ThemeChanged", "StatusChanged").
    /// </summary>
    public string UpdateType { get; init; } = string.Empty;

    /// <summary>
    /// New theme if this is a theme change ("fantasy" or "scifi").
    /// </summary>
    public string? Theme { get; init; }

    /// <summary>
    /// Optional description of the update.
    /// </summary>
    public string? Description { get; init; }
}

/// <summary>
/// Message sent when a join request status changes.
/// </summary>
public class JoinRequestMessage : TimeMessageBase
{
    /// <summary>
    /// The ID of the join request.
    /// </summary>
    public Guid RequestId { get; init; }

    /// <summary>
    /// The ID of the character requesting to join.
    /// </summary>
    public int CharacterId { get; init; }

    /// <summary>
    /// The ID of the player who owns the character.
    /// </summary>
    public int PlayerId { get; init; }

    /// <summary>
    /// The ID of the table being joined.
    /// </summary>
    public Guid TableId { get; init; }

    /// <summary>
    /// The current status of the join request.
    /// </summary>
    public JoinRequestStatus Status { get; init; }

    /// <summary>
    /// Name of the character for display purposes.
    /// </summary>
    public string? CharacterName { get; init; }

    /// <summary>
    /// Name of the table for display purposes.
    /// </summary>
    public string? TableName { get; init; }
}

/// <summary>
/// Message sent when the GM advances time and characters have been updated server-side.
/// Player clients should refresh their character state from the database when receiving this.
/// This is the authoritative signal that time processing has completed.
/// </summary>
public class CharactersUpdatedMessage : TimeMessageBase
{
    /// <summary>
    /// The ID of the table where time was advanced.
    /// </summary>
    public Guid TableId { get; init; }

    /// <summary>
    /// IDs of characters that were updated.
    /// </summary>
    public List<int> CharacterIds { get; init; } = new();

    /// <summary>
    /// The type of time event that triggered the update.
    /// </summary>
    public Time.TimeEventType EventType { get; init; }
}
