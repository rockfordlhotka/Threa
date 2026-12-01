using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Threa.Dal;
using Threa.Dal.Dto;

namespace Threa.Dal.Sqlite;

/// <summary>
/// SQLite implementation for magic school data access.
/// </summary>
/// <remarks>
/// The core schools are inserted only when the MagicSchools table is first created,
/// so schools a GM deletes stay deleted and edits survive restarts.
/// </remarks>
public class MagicSchoolDal : IMagicSchoolDal
{
    private readonly SqliteConnection Connection;

    public MagicSchoolDal(SqliteConnection connection)
    {
        Connection = connection;
        InitializeTable();
    }

    private void InitializeTable()
    {
        try
        {
            if (TableExists())
                return;

            // Create and seed atomically, so a concurrent first use can neither
            // seed twice nor observe an empty table.
            using var transaction = Connection.BeginTransaction();

            // Re-check inside the write lock: another connection may have won the race.
            if (TableExists(transaction))
            {
                transaction.Commit();
                return;
            }

            using (var command = Connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = @"
                    CREATE TABLE IF NOT EXISTS MagicSchools (
                        Id TEXT NOT NULL PRIMARY KEY,
                        Name TEXT NOT NULL,
                        Json TEXT NOT NULL
                    );
                ";
                command.ExecuteNonQuery();
            }

            foreach (var school in GetHardcodedSchools())
            {
                using var insert = Connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = "INSERT OR IGNORE INTO MagicSchools (Id, Name, Json) VALUES (@Id, @Name, @Json)";
                insert.Parameters.AddWithValue("@Id", school.Id);
                insert.Parameters.AddWithValue("@Name", school.Name);
                insert.Parameters.AddWithValue("@Json", JsonSerializer.Serialize(school));
                insert.ExecuteNonQuery();
            }

            transaction.Commit();
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error creating MagicSchools table", ex);
        }
    }

    private bool TableExists(SqliteTransaction? transaction = null)
    {
        using var command = Connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'MagicSchools'";
        var count = (long?)command.ExecuteScalar() ?? 0;
        return count > 0;
    }

    public async Task<List<MagicSchoolDefinition>> GetAllSchoolsAsync()
    {
        try
        {
            // rowid order keeps the seeded order with new schools appended;
            // MagicSchoolInfoList sorts by DisplayOrder itself
            var sql = "SELECT Json FROM MagicSchools ORDER BY rowid";
            using var command = Connection.CreateCommand();
            command.CommandText = sql;
            using var reader = await command.ExecuteReaderAsync();
            var schools = new List<MagicSchoolDefinition>();
            while (reader.Read())
            {
                var school = JsonSerializer.Deserialize<MagicSchoolDefinition>(reader.GetString(0));
                if (school != null)
                    schools.Add(school);
            }
            return schools;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting magic schools", ex);
        }
    }

    public async Task<MagicSchoolDefinition?> GetSchoolAsync(string id)
    {
        try
        {
            var sql = "SELECT Json FROM MagicSchools WHERE Id = @Id";
            using var command = Connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@Id", id);
            using var reader = await command.ExecuteReaderAsync();
            if (!reader.Read())
                return null;
            return JsonSerializer.Deserialize<MagicSchoolDefinition>(reader.GetString(0));
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error getting magic school {id}", ex);
        }
    }

    public async Task<MagicSchoolDefinition> SaveSchoolAsync(MagicSchoolDefinition school)
    {
        try
        {
            var sql = @"
                INSERT INTO MagicSchools (Id, Name, Json) VALUES (@Id, @Name, @Json)
                ON CONFLICT(Id) DO UPDATE SET Name = excluded.Name, Json = excluded.Json";
            using var command = Connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@Id", school.Id);
            command.Parameters.AddWithValue("@Name", school.Name);
            command.Parameters.AddWithValue("@Json", JsonSerializer.Serialize(school));
            await command.ExecuteNonQueryAsync();
            return school;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error saving magic school {school.Id}", ex);
        }
    }

    public async Task DeleteSchoolAsync(string id)
    {
        var existing = await GetSchoolAsync(id);
        if (existing == null)
            return;

        if (existing.IsCore)
        {
            throw new InvalidOperationException("Cannot delete core magic schools.");
        }

        try
        {
            var sql = "DELETE FROM MagicSchools WHERE Id = @Id";
            using var command = Connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@Id", id);
            await command.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error deleting magic school {id}", ex);
        }
    }

    /// <summary>
    /// Core magic schools, inserted when the MagicSchools table is first created.
    /// </summary>
    private static List<MagicSchoolDefinition> GetHardcodedSchools()
    {
        return
        [
            new MagicSchoolDefinition { Id = "fire", Name = "Fire", Description = "Fire magic channels the raw power of flame and heat.", ShortDescription = "Offensive magic of flame and heat", ColorCode = "#FF4500", IsActive = true, IsCore = true, ManaSkillId = "fire-mana", DisplayOrder = 1, TypicalSpellTypes = "Offensive damage, area control, illumination" },
            new MagicSchoolDefinition { Id = "water", Name = "Water", Description = "Water magic encompasses the fluid nature of water and ice.", ShortDescription = "Ice, healing, and purification", ColorCode = "#4169E1", IsActive = true, IsCore = true, ManaSkillId = "water-mana", DisplayOrder = 2, TypicalSpellTypes = "Healing, ice attacks, purification" },
            new MagicSchoolDefinition { Id = "light", Name = "Light", Description = "Light magic harnesses the power of illumination and truth.", ShortDescription = "Illumination, truth, and protection", ColorCode = "#FFD700", IsActive = true, IsCore = true, ManaSkillId = "light-mana", DisplayOrder = 3, TypicalSpellTypes = "Illumination, truth detection, protection" },
            new MagicSchoolDefinition { Id = "life", Name = "Life", Description = "Life magic taps into the vital force of living things.", ShortDescription = "Healing, growth, and vitality", ColorCode = "#32CD32", IsActive = true, IsCore = true, ManaSkillId = "life-mana", DisplayOrder = 4, TypicalSpellTypes = "Healing, growth enhancement, vitality buffs" }
        ];
    }
}
