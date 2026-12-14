using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Threa.Dal.Dto;

namespace Threa.Dal.Sqlite;

/// <summary>SQLite implementation of the outside sources library (migration 29's PowerSources table).</summary>
public class PowerSourceDal : IPowerSourceDal
{
    private readonly SqliteDatabase _db;

    public PowerSourceDal(SqliteDatabase db)
    {
        _db = db;
    }

    public async Task<List<PowerSource>> GetAllSourcesAsync()
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand("SELECT Json FROM PowerSources ORDER BY Name COLLATE NOCASE");
            using var reader = await command.ExecuteReaderAsync();
            var sources = new List<PowerSource>();
            while (await reader.ReadAsync())
                if (JsonSerializer.Deserialize<PowerSource>(reader.GetString(0)) is { } source)
                    sources.Add(source);
            return sources;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting outside sources", ex);
        }
    }

    public async Task<PowerSource?> GetSourceAsync(string id)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand("SELECT Json FROM PowerSources WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", id);
            var json = await command.ExecuteScalarAsync() as string;
            return json == null ? null : JsonSerializer.Deserialize<PowerSource>(json);
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting an outside source", ex);
        }
    }

    public async Task<PowerSource> SaveSourceAsync(PowerSource source)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand(@"
                INSERT INTO PowerSources (Id, Name, Json) VALUES (@Id, @Name, @Json)
                ON CONFLICT(Id) DO UPDATE SET Name = excluded.Name, Json = excluded.Json");
            command.Parameters.AddWithValue("@Id", source.Id);
            command.Parameters.AddWithValue("@Name", source.Name);
            command.Parameters.AddWithValue("@Json", JsonSerializer.Serialize(source));
            await command.ExecuteNonQueryAsync();
            return source;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error saving an outside source", ex);
        }
    }

    public async Task<PowerSource> UpdateSourceAsync(PowerSource source)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand("UPDATE PowerSources SET Name = @Name, Json = @Json WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", source.Id);
            command.Parameters.AddWithValue("@Name", source.Name);
            command.Parameters.AddWithValue("@Json", JsonSerializer.Serialize(source));
            if (await command.ExecuteNonQueryAsync() == 0)
                throw new NotFoundException($"PowerSource {source.Id}");
            return source;
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error saving an outside source", ex);
        }
    }

    public async Task<List<string>> GetUsersAsync(string id)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand(@"
                SELECT json_extract(t.Json, '$.Name') FROM ItemTemplates t
                    WHERE EXISTS (SELECT 1 FROM json_each(t.Json, '$.Pools') p
                                  WHERE json_extract(p.value, '$.RechargeSource') = @Id)
                UNION
                SELECT s.Name FROM Skills s
                    WHERE EXISTS (SELECT 1 FROM json_each(s.Json, '$.Power.PoolCosts') c
                                  WHERE json_extract(c.value, '$.Pool') = @Pool)
                ORDER BY 1");
            command.Parameters.AddWithValue("@Id", id);
            command.Parameters.AddWithValue("@Pool", "source:" + id);
            using var reader = await command.ExecuteReaderAsync();
            var names = new List<string>();
            while (await reader.ReadAsync())
                names.Add(reader.IsDBNull(0) ? "(unnamed)" : reader.GetString(0));
            return names;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error finding what uses an outside source", ex);
        }
    }

    public async Task DeleteSourceAsync(string id)
    {
        if (string.IsNullOrEmpty(id) || id.IndexOfAny(['"', '\\']) >= 0)
            return;
        try
        {
            // The source goes with how it stands at each table and each character's cut-offs from it, all or nothing. A
            // character's version moves on, so a copy loaded before can't save its old cut-offs back
            await _db.RunAsync(async () =>
            {
                using var connection = _db.Open();
                using var command = connection.CreateCommand(@"
                    DELETE FROM PowerSources WHERE Id = @Id;
                    UPDATE GameTables SET Json = json_remove(Json, @TablePath)
                        WHERE json_type(Json, @TablePath) IS NOT NULL;
                    UPDATE Characters SET Version = Version + 1, Json = json_remove(Json, @CharacterPath)
                        WHERE json_type(Json, @CharacterPath) IS NOT NULL;");
                command.Parameters.AddWithValue("@Id", id);
                command.Parameters.AddWithValue("@TablePath", $"$.Sources.\"{id}\"");
                command.Parameters.AddWithValue("@CharacterPath", $"$.SourceOutages.\"{id}\"");
                await command.ExecuteNonQueryAsync();
            });
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error deleting an outside source", ex);
        }
    }
}
