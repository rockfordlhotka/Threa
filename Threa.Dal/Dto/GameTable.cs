using System;
using System.Collections.Generic;

namespace Threa.Dal.Dto;

/// <summary>
/// Represents an active game session (table) where players and GM interact.
/// </summary>
public class GameTable
{
    public Guid Id { get; set; }

    /// <summary>
    /// The stored row's version (its own column, not part of the JSON). A save succeeds only if
    /// the row still has this version; see <see cref="ConcurrencyException"/>.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int Version { get; set; }
    public string Name { get; set; } = string.Empty;
    public int GameMasterId { get; set; }
    public int? CampaignId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastActivityAt { get; set; }
    public TableStatus Status { get; set; }

    // Time state
    public int CurrentRound { get; set; }
    public bool IsInCombat { get; set; }
    public DateTime? CombatStartedAt { get; set; }
    public DateTime? LastTimeAdvance { get; set; }

    /// <summary>
    /// The in-game start time in seconds from epoch 0.
    /// Set by the GM when creating the table to establish the game world time.
    /// </summary>
    public long StartTimeSeconds { get; set; }

    /// <summary>
    /// The visual theme for this table ("fantasy" or "scifi").
    /// Controls the overall look and feel of the UI for all players at this table.
    /// </summary>
    public string Theme { get; set; } = "fantasy";

    /// <summary>
    /// Description of the campaign for players browsing.
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// The GM-selected default calendar ID for time display.
    /// Null means use the theme's natural default.
    /// </summary>
    public string? DefaultCalendarId { get; set; }

    /// <summary>
    /// SHA-256 hash (hex) of the table's agent key, which lets an AI agent run the table's NPCs
    /// over MCP. Null when no key is issued. The key itself is shown to the GM once and never stored.
    /// </summary>
    public string? AgentKeyHash { get; set; }

    /// <summary>
    /// When the current agent key was issued.
    /// </summary>
    public DateTime? AgentKeyCreatedAt { get; set; }

    /// <summary>
    /// How the place the table is at leans each magic school's mana gathering, by school id: added to the gathering TV
    /// (+3: the school's mana is scarce here, -2: plentiful; design/POWERS.md decision 44). A school not listed is 0.
    /// Set by the GM (<c>ManaLeanSetter</c>); a table save keeps it (the table maps over the stored copy).
    /// </summary>
    public Dictionary<string, int> ManaLeans { get; set; } = [];

    /// <summary>
    /// How each outside source stands at this table (design/POWERS.md "Built (stage 2d)"), by source id: a limit, the
    /// amount left, when it is cut off. A source not listed is unlimited and connected. Changed only by
    /// <c>ITableDal.SetPowerSourceStateAsync</c> (one field in place; a table save keeps it).
    /// </summary>
    public Dictionary<string, PowerSourceState> Sources { get; set; } = [];

    /// <summary>
    /// The table's active scene (design/BATTLE_MAP.md "Scene"), or null for none: the map is optional.
    /// Its own column, not part of the JSON: set only by <see cref="ITableDal.SetActiveSceneAsync"/>,
    /// so a table save from an older copy can't undo it.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int? ActiveSceneId { get; set; }

    // Connected characters (managed separately for efficiency)
    public List<TableCharacter> Characters { get; set; } = [];

    // NPCs at this table (managed separately for efficiency)
    public List<TableNpc> Npcs { get; set; } = [];
}

/// <summary>
/// Status of a game table.
/// </summary>
public enum TableStatus
{
    Lobby = 0,
    Active = 1,
    Paused = 2,
    Ended = 3
}

/// <summary>
/// Represents a character connected to a table.
/// </summary>
public class TableCharacter
{
    public Guid TableId { get; set; }
    public int CharacterId { get; set; }
    public int PlayerId { get; set; }
    public DateTime JoinedAt { get; set; }
    public DateTime? LeftAt { get; set; }
    public ConnectionStatus ConnectionStatus { get; set; }
    public DateTime? LastActivity { get; set; }

    /// <summary>
    /// GM-only notes for this character at this table. Not visible to players.
    /// </summary>
    public string? GmNotes { get; set; }

    /// <summary>
    /// Character name (populated from character data, not stored in table_characters).
    /// </summary>
    public string CharacterName { get; set; } = string.Empty;

    /// <summary>
    /// Player name (populated from player data, not stored in table_characters).
    /// </summary>
    public string? PlayerName { get; set; }
}

/// <summary>
/// Connection status of a player/character at a table.
/// </summary>
public enum ConnectionStatus
{
    Connected = 0,
    Disconnected = 1,
    Away = 2
}

/// <summary>
/// Represents an NPC at a table (simplified stat block).
/// </summary>
public class TableNpc
{
    public Guid Id { get; set; }
    public Guid TableId { get; set; }
    public string Name { get; set; } = string.Empty;

    // Core stats for quick reference
    public int VitValue { get; set; }
    public int VitBaseValue { get; set; }
    public int FatValue { get; set; }
    public int FatBaseValue { get; set; }
    public int ActionPointMax { get; set; }
    public int ActionPointAvailable { get; set; }

    // Optional reference to a full character if this NPC is based on one
    public int? CharacterTemplateId { get; set; }

    // JSON blob for additional stats/data
    public string StatsJson { get; set; } = string.Empty;
}
