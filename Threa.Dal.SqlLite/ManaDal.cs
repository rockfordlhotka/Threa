using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Threa.Dal.Dto;

namespace Threa.Dal.Sqlite;

/// <summary>
/// SQLite implementation of IManaDal.
/// </summary>
public class ManaDal : IManaDal
{
    private readonly SqliteDatabase _db;

    public ManaDal(SqliteDatabase db)
    {
        _db = db;
    }

    public async Task<CharacterMana?> GetManaPoolAsync(int characterId, MagicSchool school)
    {
        using var connection = _db.Open();
        try
        {
            var sql = "SELECT Id, Json FROM CharacterMana WHERE CharacterId = @CharacterId AND MagicSchool = @MagicSchool";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@CharacterId", characterId);
            command.Parameters.AddWithValue("@MagicSchool", (int)school);
            using var reader = await command.ExecuteReaderAsync();
            if (!reader.Read())
                return null;
            return Read(reader);
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error getting mana pool for character {characterId}, school {school}", ex);
        }
    }

    public async Task<List<CharacterMana>> GetAllManaPoolsAsync(int characterId)
    {
        using var connection = _db.Open();
        try
        {
            var sql = "SELECT Id, Json FROM CharacterMana WHERE CharacterId = @CharacterId";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@CharacterId", characterId);
            using var reader = await command.ExecuteReaderAsync();
            var pools = new List<CharacterMana>();
            while (reader.Read())
            {
                var pool = Read(reader);
                if (pool != null)
                    pools.Add(pool);
            }
            return pools;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error getting mana pools for character {characterId}", ex);
        }
    }

    public async Task<CharacterMana> SaveManaPoolAsync(CharacterMana manaPool)
    {
        using var connection = _db.Open();
        try
        {
            // One pool per character and school: insert it, or replace the stored one. The
            // row's id is the pool's id (reads set it from the row, not the JSON).
            using var command = connection.CreateCommand();
            command.CommandText = @"INSERT INTO CharacterMana (CharacterId, MagicSchool, Json)
                        VALUES (@CharacterId, @MagicSchool, @Json)
                        ON CONFLICT(CharacterId, MagicSchool) DO UPDATE SET Json = excluded.Json
                        RETURNING Id";
            command.Parameters.AddWithValue("@CharacterId", manaPool.CharacterId);
            command.Parameters.AddWithValue("@MagicSchool", (int)manaPool.MagicSchool);
            command.Parameters.AddWithValue("@Json", JsonSerializer.Serialize(manaPool));
            manaPool.Id = Convert.ToInt32(await command.ExecuteScalarAsync());

            return manaPool;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error saving mana pool for character {manaPool.CharacterId}", ex);
        }
    }

    public async Task UpdateCurrentManaAsync(int characterId, MagicSchool school, int currentMana)
    {
        using var connection = _db.Open();
        try
        {
            // One statement: nothing can land between a read and a write. A missing pool
            // matches nothing (quietly, as before).
            using var command = connection.CreateCommand();
            command.CommandText = @"UPDATE CharacterMana
                        SET Json = json_set(Json, '$.CurrentMana', @CurrentMana, '$.LastUpdated', @LastUpdated)
                        WHERE CharacterId = @CharacterId AND MagicSchool = @MagicSchool";
            command.Parameters.AddWithValue("@CurrentMana", currentMana);
            command.Parameters.AddWithValue("@LastUpdated", DateTime.UtcNow.ToString("O"));
            command.Parameters.AddWithValue("@CharacterId", characterId);
            command.Parameters.AddWithValue("@MagicSchool", (int)school);
            await command.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error updating current mana for character {characterId}", ex);
        }
    }

    /// <summary>A pool from a row read as (Id, Json): the id is the row's.</summary>
    private static CharacterMana? Read(SqliteDataReader reader)
    {
        var pool = JsonSerializer.Deserialize<CharacterMana>(reader.GetString(1));
        if (pool != null)
            pool.Id = reader.GetInt32(0);
        return pool;
    }

    public Task InitializeManaPoolsAsync(int characterId)
    {
        // In a real implementation, this would look up character's mana skills
        // and create pools for each school they have skills in.
        return Task.CompletedTask;
    }
}
