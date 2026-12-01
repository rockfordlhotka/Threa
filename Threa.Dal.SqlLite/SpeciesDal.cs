using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Threa.Dal;
using Threa.Dal.Dto;

namespace Threa.Dal.Sqlite;

/// <summary>
/// SQLite implementation for species data access.
/// </summary>
/// <remarks>
/// The default species are inserted only when the Species table is first created,
/// so species a GM deletes stay deleted and edits survive restarts.
/// </remarks>
public class SpeciesDal : ISpeciesDal
{
    private readonly SqliteConnection Connection;

    public SpeciesDal(SqliteConnection connection)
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
                    CREATE TABLE IF NOT EXISTS Species (
                        Id TEXT NOT NULL PRIMARY KEY,
                        Name TEXT NOT NULL,
                        Json TEXT NOT NULL
                    );
                ";
                command.ExecuteNonQuery();
            }

            foreach (var species in GetHardcodedSpecies())
            {
                using var insert = Connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = "INSERT OR IGNORE INTO Species (Id, Name, Json) VALUES (@Id, @Name, @Json)";
                insert.Parameters.AddWithValue("@Id", species.Id);
                insert.Parameters.AddWithValue("@Name", species.Name);
                insert.Parameters.AddWithValue("@Json", JsonSerializer.Serialize(species));
                insert.ExecuteNonQuery();
            }

            transaction.Commit();
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error creating Species table", ex);
        }
    }

    private bool TableExists(SqliteTransaction? transaction = null)
    {
        using var command = Connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'Species'";
        var count = (long?)command.ExecuteScalar() ?? 0;
        return count > 0;
    }

    public async Task<List<Species>> GetAllSpeciesAsync()
    {
        try
        {
            // rowid order keeps the seeded order (Human first) with new species appended
            var sql = "SELECT Json FROM Species ORDER BY rowid";
            using var command = Connection.CreateCommand();
            command.CommandText = sql;
            using var reader = await command.ExecuteReaderAsync();
            var species = new List<Species>();
            while (reader.Read())
            {
                var item = JsonSerializer.Deserialize<Species>(reader.GetString(0));
                if (item != null)
                    species.Add(item);
            }
            return species;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting species", ex);
        }
    }

    public async Task<Species> GetSpeciesAsync(string id)
    {
        Species? species;
        try
        {
            species = await FindSpeciesAsync(id);
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error getting species {id}", ex);
        }

        if (species == null)
            throw new NotFoundException($"Species '{id}' not found");
        return species;
    }

    private async Task<Species?> FindSpeciesAsync(string id)
    {
        var sql = "SELECT Json FROM Species WHERE Id = @Id";
        using var command = Connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@Id", id);
        using var reader = await command.ExecuteReaderAsync();
        if (!reader.Read())
            return null;
        return JsonSerializer.Deserialize<Species>(reader.GetString(0));
    }

    public async Task<Species> SaveSpeciesAsync(Species species)
    {
        try
        {
            var sql = @"
                INSERT INTO Species (Id, Name, Json) VALUES (@Id, @Name, @Json)
                ON CONFLICT(Id) DO UPDATE SET Name = excluded.Name, Json = excluded.Json";
            using var command = Connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@Id", species.Id);
            command.Parameters.AddWithValue("@Name", species.Name);
            command.Parameters.AddWithValue("@Json", JsonSerializer.Serialize(species));
            await command.ExecuteNonQueryAsync();
            return species;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error saving species {species.Id}", ex);
        }
    }

    public async Task DeleteSpeciesAsync(string id)
    {
        if (id.Equals("Human", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Cannot delete the Human species.");
        }

        try
        {
            var sql = "DELETE FROM Species WHERE Id = @Id";
            using var command = Connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@Id", id);
            await command.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error deleting species {id}", ex);
        }
    }

    /// <summary>
    /// Default species, inserted when the Species table is first created.
    /// </summary>
    private static List<Species> GetHardcodedSpecies()
    {
        return
        [
            new Species
            {
                Id = "Human",
                Name = "Human",
                Description = "Humans are the baseline species with no attribute modifiers.",
                AttributeModifiers = []
            },
            new Species
            {
                Id = "Elf",
                Name = "Elf",
                Description = "Elves are intellectual and agile, but physically delicate.",
                AttributeModifiers =
                [
                    new SpeciesAttributeModifier { AttributeName = "INT", Modifier = 1 },
                    new SpeciesAttributeModifier { AttributeName = "STR", Modifier = -1 }
                ]
            },
            new Species
            {
                Id = "Dwarf",
                Name = "Dwarf",
                Description = "Dwarves are strong and resilient, but less agile.",
                AttributeModifiers =
                [
                    new SpeciesAttributeModifier { AttributeName = "STR", Modifier = 1 },
                    new SpeciesAttributeModifier { AttributeName = "DEX", Modifier = -1 }
                ]
            },
            new Species
            {
                Id = "Halfling",
                Name = "Halfling",
                Description = "Halflings are quick and perceptive, but physically weak.",
                AttributeModifiers =
                [
                    new SpeciesAttributeModifier { AttributeName = "DEX", Modifier = 1 },
                    new SpeciesAttributeModifier { AttributeName = "ITT", Modifier = 1 },
                    new SpeciesAttributeModifier { AttributeName = "STR", Modifier = -2 }
                ]
            },
            new Species
            {
                Id = "Orc",
                Name = "Orc",
                Description = "Orcs are physically powerful and enduring, but less intelligent and social.",
                AttributeModifiers =
                [
                    new SpeciesAttributeModifier { AttributeName = "STR", Modifier = 2 },
                    new SpeciesAttributeModifier { AttributeName = "END", Modifier = 1 },
                    new SpeciesAttributeModifier { AttributeName = "INT", Modifier = -1 },
                    new SpeciesAttributeModifier { AttributeName = "SOC", Modifier = -1 }
                ]
            }
        ];
    }
}
