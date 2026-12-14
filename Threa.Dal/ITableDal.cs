using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Threa.Dal.Dto;

namespace Threa.Dal;

/// <summary>
/// Data access layer for game tables (active sessions).
/// </summary>
public interface ITableDal
{
    /// <summary>
    /// Gets a blank table for creation.
    /// </summary>
    GameTable GetBlank();

    /// <summary>
    /// Gets all tables for a specific game master.
    /// </summary>
    Task<List<GameTable>> GetTablesByGmAsync(int gameMasterId);

    /// <summary>
    /// Gets all active tables (status != Ended).
    /// </summary>
    Task<List<GameTable>> GetActiveTablesAsync();

    /// <summary>
    /// Gets a specific table by ID.
    /// </summary>
    Task<GameTable> GetTableAsync(Guid id);

    /// <summary>
    /// Saves a table (insert or update).
    /// </summary>
    Task<GameTable> SaveTableAsync(GameTable table);

    /// <summary>
    /// Deletes a table and all associated data.
    /// </summary>
    Task DeleteTableAsync(Guid id);

    /// <summary>
    /// Adds a character to a table.
    /// </summary>
    Task<TableCharacter> AddCharacterToTableAsync(TableCharacter tableCharacter);

    /// <summary>
    /// Removes a character from a table.
    /// </summary>
    Task RemoveCharacterFromTableAsync(Guid tableId, int characterId);

    /// <summary>
    /// Gets all characters at a table.
    /// </summary>
    Task<List<TableCharacter>> GetTableCharactersAsync(Guid tableId);

    /// <summary>
    /// Adds an NPC to a table.
    /// </summary>
    Task<TableNpc> AddNpcToTableAsync(TableNpc npc);

    /// <summary>
    /// Updates an NPC at a table.
    /// </summary>
    Task UpdateTableNpcAsync(TableNpc npc);

    /// <summary>
    /// Removes an NPC from a table.
    /// </summary>
    Task RemoveNpcFromTableAsync(Guid npcId);

    /// <summary>
    /// Gets all NPCs at a table.
    /// </summary>
    Task<List<TableNpc>> GetTableNpcsAsync(Guid tableId);

    /// <summary>
    /// Gets tables that a specific character is connected to.
    /// </summary>
    Task<List<GameTable>> GetTablesForCharacterAsync(int characterId);

    /// <summary>
    /// Gets the table a specific character is currently attached to, or null if not attached.
    /// A character can only be attached to one table at a time.
    /// </summary>
    Task<GameTable?> GetTableForCharacterAsync(int characterId);

    /// <summary>
    /// Updates the GM notes for a specific character at a specific table.
    /// </summary>
    Task UpdateGmNotesAsync(Guid tableId, int characterId, string? notes);

    /// <summary>
    /// Gets the GM notes for a specific character at a specific table.
    /// </summary>
    Task<string?> GetGmNotesAsync(Guid tableId, int characterId);

    /// <summary>
    /// Updates the connection status and last activity timestamp for a character at a table.
    /// </summary>
    Task UpdateCharacterConnectionStatusAsync(Guid tableId, int characterId, ConnectionStatus status, DateTime lastActivity);

    /// <summary>
    /// Makes <paramref name="sceneId"/> the table's active scene, or leaves it with none (null). Its
    /// own column, set in place: a save of the table (<see cref="SaveTableAsync"/>) never changes it,
    /// and setting it doesn't change the table's version. Throws <see cref="NotFoundException"/>
    /// when there is no such table.
    /// </summary>
    Task SetActiveSceneAsync(Guid tableId, int? sceneId);

    /// <summary>
    /// Sets how the table's place leans school <paramref name="schoolId"/>'s mana gathering (<see cref="GameTable.ManaLeans"/>),
    /// or removes it when <paramref name="lean"/> is 0. One field, set in place: the table's version doesn't change, so a
    /// page holding the table can still save it (and a save keeps it). Throws <see cref="NotFoundException"/> when there
    /// is no such table.
    /// </summary>
    Task SetManaLeanAsync(Guid tableId, string schoolId, int lean);

    /// <summary>
    /// Sets how outside source <paramref name="sourceId"/> stands at the table (<see cref="GameTable.Sources"/>), or
    /// removes its entry when <paramref name="state"/> is null (unlimited and connected). One field, set in place, as
    /// <see cref="SetManaLeanAsync"/>. Throws <see cref="NotFoundException"/> when there is no such table.
    /// </summary>
    Task SetPowerSourceStateAsync(Guid tableId, string sourceId, PowerSourceState? state);

    /// <summary>
    /// Resets all character connection statuses to Disconnected.
    /// Called on application startup since no circuits exist yet.
    /// </summary>
    /// <returns>How many rows changed.</returns>
    Task<int> ResetAllConnectionStatusesAsync();
}
