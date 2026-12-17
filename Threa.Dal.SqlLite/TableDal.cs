using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Threa.Dal.Dto;

namespace Threa.Dal.Sqlite;

public class TableDal : ITableDal
{
    private readonly SqliteDatabase _db;

    public TableDal(SqliteDatabase db)
    {
        _db = db;
    }

    public GameTable GetBlank()
    {
        return new GameTable
        {
            Id = Guid.NewGuid(),
            CreatedAt = DateTime.UtcNow,
            Status = TableStatus.Lobby
        };
    }

    public async Task<List<GameTable>> GetTablesByGmAsync(int gameMasterId)
    {
        using var connection = _db.Open();
        try
        {
            var sql = "SELECT Json, Version, ActiveSceneId FROM GameTables WHERE GameMasterId = @GameMasterId";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@GameMasterId", gameMasterId);
            using var reader = await command.ExecuteReaderAsync();
            List<GameTable> tables = new();
            while (reader.Read())
            {
                var obj = ReadTable(reader);
                if (obj != null)
                    tables.Add(obj);
            }
            return tables;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting tables by GM", ex);
        }
    }

    public async Task<List<GameTable>> GetActiveTablesAsync()
    {
        using var connection = _db.Open();
        try
        {
            var sql = "SELECT Json, Version, ActiveSceneId FROM GameTables";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using var reader = await command.ExecuteReaderAsync();
            List<GameTable> tables = new();
            while (reader.Read())
            {
                var obj = ReadTable(reader);
                if (obj != null && obj.Status != TableStatus.Ended)
                    tables.Add(obj);
            }
            return tables;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting active tables", ex);
        }
    }

    public async Task<GameTable> GetTableAsync(Guid id)
    {
        using var connection = _db.Open();
        try
        {
            var sql = "SELECT Json, Version, ActiveSceneId FROM GameTables WHERE Id = @Id";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@Id", id.ToString());
            using var reader = await command.ExecuteReaderAsync();
            if (!reader.Read())
                throw new NotFoundException($"GameTable {id}");
            var result = ReadTable(reader);
            if (result == null)
                throw new OperationFailedException($"GameTable {id} not found");
            return result;
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting table", ex);
        }
    }

    /// <summary>
    /// Inserts a new table, or updates a stored one if it still has <see cref="GameTable.Version"/>;
    /// otherwise throws <see cref="ConcurrencyException"/>. On success <paramref name="table"/>
    /// carries the new version.
    /// </summary>
    public async Task<GameTable> SaveTableAsync(GameTable table)
    {
        using var connection = _db.Open();
        try
        {
            table.LastActivityAt = DateTime.UtcNow;
            var json = JsonSerializer.Serialize(table);

            // Only if nobody saved it since the caller loaded it
            using var update = connection.CreateCommand(
                "UPDATE GameTables SET GameMasterId = @GameMasterId, Json = @Json, Version = Version + 1 " +
                "WHERE Id = @Id AND Version = @Version RETURNING Version");
            update.Parameters.AddWithValue("@Id", table.Id.ToString());
            update.Parameters.AddWithValue("@GameMasterId", table.GameMasterId);
            update.Parameters.AddWithValue("@Json", json);
            update.Parameters.AddWithValue("@Version", table.Version);
            var newVersion = await update.ExecuteScalarAsync();
            if (newVersion != null)
            {
                table.Version = Convert.ToInt32(newVersion);
                return table;
            }

            using var check = connection.CreateCommand("SELECT COUNT(*) FROM GameTables WHERE Id = @Id");
            check.Parameters.AddWithValue("@Id", table.Id.ToString());
            if (Convert.ToInt64(await check.ExecuteScalarAsync()) > 0)
                throw new ConcurrencyException(
                    $"The table {table.Name} was changed somewhere else since it was loaded, so this change wasn't saved. Make it again on the latest version.");

            using var insert = connection.CreateCommand(
                "INSERT INTO GameTables (Id, GameMasterId, Json, Version) VALUES (@Id, @GameMasterId, @Json, 1)");
            insert.Parameters.AddWithValue("@Id", table.Id.ToString());
            insert.Parameters.AddWithValue("@GameMasterId", table.GameMasterId);
            insert.Parameters.AddWithValue("@Json", json);
            await insert.ExecuteNonQueryAsync();
            table.Version = 1;
            return table;
        }
        catch (ConcurrencyException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error saving table", ex);
        }
    }

    /// <summary>A table from a row whose columns are Json, Version, ActiveSceneId.</summary>
    private static GameTable? ReadTable(SqliteDataReader reader)
    {
        var table = JsonSerializer.Deserialize<GameTable>(reader.GetString(0));
        if (table != null)
        {
            table.Version = reader.GetInt32(1);
            table.ActiveSceneId = reader.IsDBNull(2) ? null : reader.GetInt32(2);
        }
        return table;
    }

    public async Task SetActiveSceneAsync(Guid tableId, int? sceneId)
    {
        using var connection = _db.Open();
        try
        {
            // Its own column, changed in place: table saves don't write it, and the table's
            // version stays (a GM page holding the table can still save it)
            using var command = connection.CreateCommand("UPDATE GameTables SET ActiveSceneId = @SceneId WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", tableId.ToString());
            command.Parameters.AddWithValue("@SceneId", (object?)sceneId ?? DBNull.Value);
            if (await command.ExecuteNonQueryAsync() == 0)
                throw new NotFoundException($"GameTable {tableId}");
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error setting the table's active scene", ex);
        }
    }

    public async Task SetManaLeanAsync(Guid tableId, string schoolId, int lean)
    {
        if (string.IsNullOrEmpty(schoolId) || schoolId.IndexOfAny(['"', '\\']) >= 0)
            throw new ArgumentException("A school id can't be empty or hold quotes or backslashes.", nameof(schoolId));
        using var connection = _db.Open();
        try
        {
            // One field, changed in place: no read-modify-write, and the table's version stays
            using var command = connection.CreateCommand(lean == 0
                ? "UPDATE GameTables SET Json = json_remove(Json, @Path) WHERE Id = @Id"
                : "UPDATE GameTables SET Json = json_set(Json, '$.ManaLeans', " +
                  "json_set(COALESCE(json_extract(Json, '$.ManaLeans'), '{}'), @Key, @Lean)) WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", tableId.ToString());
            command.Parameters.AddWithValue("@Path", $"$.ManaLeans.\"{schoolId}\"");
            command.Parameters.AddWithValue("@Key", $"$.\"{schoolId}\"");
            command.Parameters.AddWithValue("@Lean", lean);
            if (await command.ExecuteNonQueryAsync() == 0)
                throw new NotFoundException($"GameTable {tableId}");
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error setting the table's mana lean", ex);
        }
    }

    public async Task SetPowerSourceStateAsync(Guid tableId, string sourceId, PowerSourceState? state)
    {
        if (string.IsNullOrEmpty(sourceId) || sourceId.IndexOfAny(['"', '\\']) >= 0)
            throw new ArgumentException("A source id can't be empty or hold quotes or backslashes.", nameof(sourceId));
        using var connection = _db.Open();
        try
        {
            // One field, changed in place: no read-modify-write here, and the table's version stays
            using var command = connection.CreateCommand(state == null
                ? "UPDATE GameTables SET Json = json_remove(Json, @Path) WHERE Id = @Id"
                : "UPDATE GameTables SET Json = json_set(Json, '$.Sources', " +
                  "json_set(COALESCE(json_extract(Json, '$.Sources'), '{}'), @Key, json(@State))) WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", tableId.ToString());
            command.Parameters.AddWithValue("@Path", $"$.Sources.\"{sourceId}\"");
            command.Parameters.AddWithValue("@Key", $"$.\"{sourceId}\"");
            command.Parameters.AddWithValue("@State", state == null ? "null" : JsonSerializer.Serialize(state));
            if (await command.ExecuteNonQueryAsync() == 0)
                throw new NotFoundException($"GameTable {tableId}");
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error setting the table's outside source", ex);
        }
    }

    public async Task DeleteTableAsync(Guid id)
    {
        try
        {
            // The table's roster, NPCs, join requests, extended actions and scenes (with their
            // tokens and image uses) go with it, all or nothing
            await _db.RunAsync(async () =>
            {
                using var connection = _db.Open();
                using var command = connection.CreateCommand(@"
                    DELETE FROM TableCharacters WHERE TableId = @Id;
                    DELETE FROM TableNpcs WHERE TableId = @Id;
                    DELETE FROM JoinRequests WHERE TableId = @Id;
                    DELETE FROM ExtendedActions WHERE TableId = @Id;
                    DELETE FROM SceneTokens WHERE SceneId IN (SELECT Id FROM Scenes WHERE TableId = @Id);
                    DELETE FROM SceneExploration WHERE SceneId IN (SELECT Id FROM Scenes WHERE TableId = @Id);
                    DELETE FROM SceneFinds WHERE SceneId IN (SELECT Id FROM Scenes WHERE TableId = @Id);
                    DELETE FROM MapImageUses WHERE SceneId IN (SELECT Id FROM Scenes WHERE TableId = @Id);
                    DELETE FROM Scenes WHERE TableId = @Id;
                    DELETE FROM GameTables WHERE Id = @Id;");
                command.Parameters.AddWithValue("@Id", id.ToString());
                await command.ExecuteNonQueryAsync();
            });
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error deleting table", ex);
        }
    }

    public async Task<TableCharacter> AddCharacterToTableAsync(TableCharacter tableCharacter)
    {
        using var connection = _db.Open();
        try
        {
            var sql = "INSERT INTO TableCharacters (TableId, CharacterId, PlayerId, Json) VALUES (@TableId, @CharacterId, @PlayerId, @Json)";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@TableId", tableCharacter.TableId.ToString());
            command.Parameters.AddWithValue("@CharacterId", tableCharacter.CharacterId);
            command.Parameters.AddWithValue("@PlayerId", tableCharacter.PlayerId);
            command.Parameters.AddWithValue("@Json", JsonSerializer.Serialize(tableCharacter));
            await command.ExecuteNonQueryAsync();
            return tableCharacter;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error adding character to table", ex);
        }
    }

    public async Task RemoveCharacterFromTableAsync(Guid tableId, int characterId)
    {
        try
        {
            // The character's tokens on the table's scenes go with it, and what it saw and found of them
            await _db.RunAsync(async () =>
            {
                using var connection = _db.Open();
                using var command = connection.CreateCommand(@"
                    DELETE FROM SceneTokens WHERE CharacterId = @CharacterId
                        AND SceneId IN (SELECT Id FROM Scenes WHERE TableId = @TableId);
                    DELETE FROM SceneExploration WHERE CharacterId = @CharacterId
                        AND SceneId IN (SELECT Id FROM Scenes WHERE TableId = @TableId);
                    DELETE FROM SceneFinds WHERE CharacterId = @CharacterId
                        AND SceneId IN (SELECT Id FROM Scenes WHERE TableId = @TableId);
                    DELETE FROM TableCharacters WHERE TableId = @TableId AND CharacterId = @CharacterId;");
                command.Parameters.AddWithValue("@TableId", tableId.ToString());
                command.Parameters.AddWithValue("@CharacterId", characterId);
                await command.ExecuteNonQueryAsync();
            });
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error removing character from table", ex);
        }
    }

    public async Task<List<TableCharacter>> GetTableCharactersAsync(Guid tableId)
    {
        using var connection = _db.Open();
        try
        {
            // Join with Characters and Players tables to get names
            var sql = @"
                SELECT tc.Json, c.Json as CharJson, p.Json as PlayerJson
                FROM TableCharacters tc
                LEFT JOIN Characters c ON tc.CharacterId = c.Id
                -- The character's owner; the TableCharacters.PlayerId column was never
                -- written by older versions, so existing rows hold 0 there
                LEFT JOIN Players p ON c.PlayerId = p.Id
                WHERE tc.TableId = @TableId";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@TableId", tableId.ToString());
            using var reader = await command.ExecuteReaderAsync();
            List<TableCharacter> characters = new();
            while (reader.Read())
            {
                string json = reader.GetString(0);
                var obj = JsonSerializer.Deserialize<TableCharacter>(json);
                if (obj != null)
                {
                    // Extract character name from character JSON
                    if (!reader.IsDBNull(1))
                    {
                        string charJson = reader.GetString(1);
                        try
                        {
                            using var doc = System.Text.Json.JsonDocument.Parse(charJson);
                            if (doc.RootElement.TryGetProperty("Name", out var nameProp))
                            {
                                obj.CharacterName = nameProp.GetString() ?? string.Empty;
                            }
                        }
                        catch { /* Ignore JSON parse errors */ }
                    }

                    // Extract player name from player JSON
                    if (!reader.IsDBNull(2))
                    {
                        string playerJson = reader.GetString(2);
                        try
                        {
                            using var doc = System.Text.Json.JsonDocument.Parse(playerJson);
                            // Player's display name is stored as "Name" (Player DTO)
                            if (doc.RootElement.TryGetProperty("Name", out var nameProp))
                            {
                                obj.PlayerName = nameProp.GetString();
                            }
                        }
                        catch { /* Ignore JSON parse errors */ }
                    }

                    characters.Add(obj);
                }
            }
            return characters;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting table characters", ex);
        }
    }

    public async Task<TableNpc> AddNpcToTableAsync(TableNpc npc)
    {
        using var connection = _db.Open();
        try
        {
            if (npc.Id == Guid.Empty)
                npc.Id = Guid.NewGuid();

            var sql = "INSERT INTO TableNpcs (Id, TableId, Json) VALUES (@Id, @TableId, @Json)";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@Id", npc.Id.ToString());
            command.Parameters.AddWithValue("@TableId", npc.TableId.ToString());
            command.Parameters.AddWithValue("@Json", JsonSerializer.Serialize(npc));
            await command.ExecuteNonQueryAsync();
            return npc;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error adding NPC to table", ex);
        }
    }

    public async Task UpdateTableNpcAsync(TableNpc npc)
    {
        using var connection = _db.Open();
        try
        {
            var sql = "UPDATE TableNpcs SET Json = @Json WHERE Id = @Id";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@Id", npc.Id.ToString());
            command.Parameters.AddWithValue("@Json", JsonSerializer.Serialize(npc));
            if (await command.ExecuteNonQueryAsync() == 0)
                throw new NotFoundException($"TableNpc {npc.Id}");
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error updating table NPC", ex);
        }
    }

    public async Task RemoveNpcFromTableAsync(Guid npcId)
    {
        using var connection = _db.Open();
        try
        {
            var sql = "DELETE FROM TableNpcs WHERE Id = @Id";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@Id", npcId.ToString());
            await command.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error removing NPC from table", ex);
        }
    }

    public async Task<List<TableNpc>> GetTableNpcsAsync(Guid tableId)
    {
        using var connection = _db.Open();
        try
        {
            var sql = "SELECT Json FROM TableNpcs WHERE TableId = @TableId";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@TableId", tableId.ToString());
            using var reader = await command.ExecuteReaderAsync();
            List<TableNpc> npcs = new();
            while (reader.Read())
            {
                string json = reader.GetString(0);
                var obj = JsonSerializer.Deserialize<TableNpc>(json);
                if (obj != null)
                    npcs.Add(obj);
            }
            return npcs;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting table NPCs", ex);
        }
    }

    public async Task<List<GameTable>> GetTablesForCharacterAsync(int characterId)
    {
        using var connection = _db.Open();
        try
        {
            var sql = @"
                SELECT gt.Json, gt.Version, gt.ActiveSceneId FROM GameTables gt
                INNER JOIN TableCharacters tc ON gt.Id = tc.TableId
                WHERE tc.CharacterId = @CharacterId";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@CharacterId", characterId);
            using var reader = await command.ExecuteReaderAsync();
            List<GameTable> tables = new();
            while (reader.Read())
            {
                var obj = ReadTable(reader);
                if (obj != null)
                    tables.Add(obj);
            }
            return tables;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting tables for character", ex);
        }
    }

    public async Task<GameTable?> GetTableForCharacterAsync(int characterId)
    {
        using var connection = _db.Open();
        try
        {
            var sql = @"
                SELECT gt.Json, gt.Version, gt.ActiveSceneId FROM GameTables gt
                INNER JOIN TableCharacters tc ON gt.Id = tc.TableId
                WHERE tc.CharacterId = @CharacterId
                LIMIT 1";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@CharacterId", characterId);
            using var reader = await command.ExecuteReaderAsync();
            if (reader.Read())
            {
                return ReadTable(reader);
            }
            return null;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting table for character", ex);
        }
    }

    public async Task UpdateGmNotesAsync(Guid tableId, int characterId, string? notes)
    {
        using var connection = _db.Open();
        try
        {
            // One field, changed in place: no read-modify-write that could undo a concurrent change
            using var command = connection.CreateCommand(
                "UPDATE TableCharacters SET Json = json_set(Json, '$.GmNotes', @Notes) WHERE TableId = @TableId AND CharacterId = @CharacterId");
            command.Parameters.AddWithValue("@TableId", tableId.ToString());
            command.Parameters.AddWithValue("@CharacterId", characterId);
            command.Parameters.AddWithValue("@Notes", (object?)notes ?? DBNull.Value);
            if (await command.ExecuteNonQueryAsync() == 0)
                throw new NotFoundException($"TableCharacter {tableId}/{characterId}");
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error updating GM notes", ex);
        }
    }

    public async Task<string?> GetGmNotesAsync(Guid tableId, int characterId)
    {
        using var connection = _db.Open();
        try
        {
            var sql = "SELECT Json FROM TableCharacters WHERE TableId = @TableId AND CharacterId = @CharacterId";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@TableId", tableId.ToString());
            command.Parameters.AddWithValue("@CharacterId", characterId);
            using var reader = await command.ExecuteReaderAsync();

            if (!reader.Read())
                return null;

            string json = reader.GetString(0);
            var tableChar = JsonSerializer.Deserialize<TableCharacter>(json);
            return tableChar?.GmNotes;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting GM notes", ex);
        }
    }

    public async Task<int> ResetAllConnectionStatusesAsync()
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand(
                "UPDATE TableCharacters SET Json = json_set(Json, '$.ConnectionStatus', @Disconnected) " +
                "WHERE json_extract(Json, '$.ConnectionStatus') IS NOT @Disconnected");
            command.Parameters.AddWithValue("@Disconnected", (int)ConnectionStatus.Disconnected);
            return await command.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error resetting connection statuses", ex);
        }
    }

    public async Task UpdateCharacterConnectionStatusAsync(Guid tableId, int characterId, ConnectionStatus status, DateTime lastActivity)
    {
        using var connection = _db.Open();
        try
        {
            // Two fields, changed in place (a character not at the table matches no row)
            using var command = connection.CreateCommand(
                "UPDATE TableCharacters SET Json = json_set(Json, '$.ConnectionStatus', @Status, '$.LastActivity', @LastActivity) " +
                "WHERE TableId = @TableId AND CharacterId = @CharacterId");
            command.Parameters.AddWithValue("@TableId", tableId.ToString());
            command.Parameters.AddWithValue("@CharacterId", characterId);
            command.Parameters.AddWithValue("@Status", (int)status);
            // The same text System.Text.Json writes for a DateTime
            command.Parameters.AddWithValue("@LastActivity", JsonSerializer.Serialize(lastActivity).Trim('"'));
            await command.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error updating character connection status", ex);
        }
    }
}
