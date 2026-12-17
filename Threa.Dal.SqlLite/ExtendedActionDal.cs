using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Threa.Dal.Dto;

namespace Threa.Dal.Sqlite;

/// <summary>
/// SQLite implementation of the extended actions at game tables (design/POWERS.md "Extended actions", decision 25;
/// migration 31's ExtendedActions table): one JSON row per action, its status a column so a table's running actions
/// are one query. The rules are GameMechanics'.
/// </summary>
public class ExtendedActionDal : IExtendedActionDal
{
    private readonly SqliteDatabase _db;

    public ExtendedActionDal(SqliteDatabase db)
    {
        _db = db;
    }

    /// <summary>An action from a row read as (Id, Json): the id is the row's, not the JSON's (0 on insert).</summary>
    private static ExtendedAction? Read(SqliteDataReader reader)
    {
        var action = JsonSerializer.Deserialize<ExtendedAction>(reader.GetString(1));
        if (action != null)
            action.Id = reader.GetInt32(0);
        return action;
    }

    public async Task<ExtendedAction> GetAsync(int id)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand("SELECT Id, Json FROM ExtendedActions WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", id);
            using var reader = await command.ExecuteReaderAsync();
            if (!await reader.ReadAsync())
                throw new NotFoundException($"ExtendedAction {id}");
            return Read(reader)!;
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting an extended action", ex);
        }
    }

    public async Task<List<ExtendedAction>> GetForTableAsync(Guid tableId, bool includeEnded = false)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand(@"
                SELECT Id, Json FROM ExtendedActions
                    WHERE TableId = @TableId" + (includeEnded ? "" : " AND Status = @Status") + @"
                ORDER BY Id DESC");
            command.Parameters.AddWithValue("@TableId", tableId.ToString());
            if (!includeEnded)
                command.Parameters.AddWithValue("@Status", (int)ExtendedActionStatus.Running);
            using var reader = await command.ExecuteReaderAsync();
            var actions = new List<ExtendedAction>();
            while (await reader.ReadAsync())
                if (Read(reader) is { } action)
                    actions.Add(action);
            return actions;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting the table's extended actions", ex);
        }
    }

    public async Task<ExtendedAction> AddAsync(ExtendedAction action)
    {
        using var connection = _db.Open();
        try
        {
            // New row: the row's id is the action's id. The JSON keeps the id it had (0); every read sets Id from the row.
            using var command = connection.CreateCommand(@"
                INSERT INTO ExtendedActions (TableId, Status, Json)
                    VALUES (@TableId, @Status, @Json) RETURNING Id");
            command.Parameters.AddWithValue("@TableId", action.TableId.ToString());
            command.Parameters.AddWithValue("@Status", (int)action.Status);
            command.Parameters.AddWithValue("@Json", JsonSerializer.Serialize(action));
            action.Id = Convert.ToInt32(await command.ExecuteScalarAsync());
            return action;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error adding an extended action", ex);
        }
    }

    public async Task<ExtendedAction> UpdateAsync(ExtendedAction action)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand(
                "UPDATE ExtendedActions SET TableId = @TableId, Status = @Status, Json = @Json WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", action.Id);
            command.Parameters.AddWithValue("@TableId", action.TableId.ToString());
            command.Parameters.AddWithValue("@Status", (int)action.Status);
            command.Parameters.AddWithValue("@Json", JsonSerializer.Serialize(action));
            if (await command.ExecuteNonQueryAsync() == 0)
                throw new NotFoundException($"ExtendedAction {action.Id}");
            return action;
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error saving an extended action", ex);
        }
    }

    public async Task DeleteForTableAsync(Guid tableId)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand("DELETE FROM ExtendedActions WHERE TableId = @TableId");
            command.Parameters.AddWithValue("@TableId", tableId.ToString());
            await command.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error deleting the table's extended actions", ex);
        }
    }
}
