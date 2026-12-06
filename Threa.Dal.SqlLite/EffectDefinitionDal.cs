using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Threa.Dal.Dto;

namespace Threa.Dal.Sqlite;

/// <summary>
/// SQLite implementation of IEffectDefinitionDal.
/// </summary>
public class EffectDefinitionDal : IEffectDefinitionDal
{
    private readonly SqliteDatabase _db;

    public EffectDefinitionDal(SqliteDatabase db)
    {
        _db = db;
    }

    public async Task<List<EffectDefinition>> GetAllDefinitionsAsync()
    {
        using var connection = _db.Open();
        try
        {
            var sql = "SELECT Id, Json FROM EffectDefinitions";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using var reader = await command.ExecuteReaderAsync();
            var definitions = new List<EffectDefinition>();
            while (reader.Read())
            {
                var definition = Read(reader);
                if (definition != null && definition.IsActive)
                    definitions.Add(definition);
            }
            return definitions;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting effect definitions", ex);
        }
    }

    public async Task<List<EffectDefinition>> GetDefinitionsByTypeAsync(EffectType effectType)
    {
        var all = await GetAllDefinitionsAsync();
        return all.FindAll(d => d.EffectType == effectType);
    }

    public async Task<EffectDefinition> GetDefinitionAsync(int id)
    {
        using var connection = _db.Open();
        try
        {
            var sql = "SELECT Id, Json FROM EffectDefinitions WHERE Id = @Id";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@Id", id);
            using var reader = await command.ExecuteReaderAsync();
            if (!reader.Read())
                throw new NotFoundException($"EffectDefinition {id}");
            var definition = Read(reader);
            if (definition == null)
                throw new OperationFailedException($"EffectDefinition {id} deserialization failed");
            return definition;
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting effect definition", ex);
        }
    }

    public async Task<EffectDefinition?> GetDefinitionByNameAsync(string name)
    {
        using var connection = _db.Open();
        try
        {
            var sql = "SELECT Id, Json FROM EffectDefinitions WHERE Name = @Name COLLATE NOCASE";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@Name", name);
            using var reader = await command.ExecuteReaderAsync();
            if (!reader.Read())
                return null;
            var definition = Read(reader);
            return definition?.IsActive == true ? definition : null;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting effect definition by name", ex);
        }
    }

    /// <summary>A definition from a row read as (Id, Json): the id is the row's.</summary>
    private static EffectDefinition? Read(SqliteDataReader reader)
    {
        var definition = JsonSerializer.Deserialize<EffectDefinition>(reader.GetString(1));
        if (definition != null)
            definition.Id = reader.GetInt32(0);
        return definition;
    }

    public async Task<List<EffectDefinition>> SearchDefinitionsAsync(string searchTerm)
    {
        var all = await GetAllDefinitionsAsync();
        var term = searchTerm.ToLowerInvariant();
        return all.FindAll(d =>
            d.Name.ToLowerInvariant().Contains(term) ||
            d.Description.ToLowerInvariant().Contains(term));
    }

    public async Task<EffectDefinition> SaveDefinitionAsync(EffectDefinition definition)
    {
        using var connection = _db.Open();
        try
        {
            string sql;
            using var command = connection.CreateCommand();

            if (definition.Id <= 0)
            {
                // New definition: the row's id is the definition's id. The JSON keeps the id
                // it had (0); every read sets Id from the row.
                sql = "INSERT INTO EffectDefinitions (Name, Json) VALUES (@Name, @Json) RETURNING Id";
                command.CommandText = sql;
                command.Parameters.AddWithValue("@Name", definition.Name);
                command.Parameters.AddWithValue("@Json", JsonSerializer.Serialize(definition));
                definition.Id = Convert.ToInt32(await command.ExecuteScalarAsync());
            }
            else
            {
                // A definition with an id is stored under it (an insert when no row has it yet)
                sql = "INSERT INTO EffectDefinitions (Id, Name, Json) VALUES (@Id, @Name, @Json) " +
                      "ON CONFLICT(Id) DO UPDATE SET Name = excluded.Name, Json = excluded.Json";
                command.CommandText = sql;
                command.Parameters.AddWithValue("@Id", definition.Id);
                command.Parameters.AddWithValue("@Name", definition.Name);
                command.Parameters.AddWithValue("@Json", JsonSerializer.Serialize(definition));
                await command.ExecuteNonQueryAsync();
            }
            return definition;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error saving effect definition", ex);
        }
    }

    public async Task DeactivateDefinitionAsync(int id)
    {
        var definition = await GetDefinitionAsync(id);
        definition.IsActive = false;
        await SaveDefinitionAsync(definition);
    }
}
