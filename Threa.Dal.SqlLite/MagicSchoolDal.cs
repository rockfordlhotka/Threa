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
/// The core schools are inserted only when the MagicSchools table is first created (<see cref="SchemaInitializer"/>),
/// so schools a GM deletes stay deleted and edits survive restarts.
/// </remarks>
public class MagicSchoolDal : IMagicSchoolDal
{
    private readonly SqliteDatabase _db;

    public MagicSchoolDal(SqliteDatabase db)
    {
        _db = db;
    }

    public async Task<List<MagicSchoolDefinition>> GetAllSchoolsAsync()
    {
        using var connection = _db.Open();
        try
        {
            // rowid order keeps the seeded order with new schools appended;
            // MagicSchoolInfoList sorts by DisplayOrder itself
            var sql = "SELECT Json FROM MagicSchools ORDER BY rowid";
            using var command = connection.CreateCommand();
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
        using var connection = _db.Open();
        try
        {
            var sql = "SELECT Json FROM MagicSchools WHERE Id = @Id";
            using var command = connection.CreateCommand();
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
        using var connection = _db.Open();
        try
        {
            var sql = @"
                INSERT INTO MagicSchools (Id, Name, Json) VALUES (@Id, @Name, @Json)
                ON CONFLICT(Id) DO UPDATE SET Name = excluded.Name, Json = excluded.Json";
            using var command = connection.CreateCommand();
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
        // Which schools may be deleted is MagicSchoolDefinitionEdit's rule (core ones can't)
        if (existing == null)
            return;

        using var connection = _db.Open();
        try
        {
            var sql = "DELETE FROM MagicSchools WHERE Id = @Id";
            using var command = connection.CreateCommand();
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
    /// Core magic schools, inserted when the MagicSchools table is first created (migration 2's seed). It sets no
    /// DamageType: a released migration's seed is never changed (task I finding 4), and migration 34
    /// (AddSchoolDamageTypes) sets the four core schools' defaults where absent on every database, new ones
    /// included - it runs after 2.
    /// </summary>
    internal static List<MagicSchoolDefinition> GetHardcodedSchools()
    {
        return
        [
            new MagicSchoolDefinition { Id = "fire", Name = "Fire", Description = "Fire magic channels the raw power of flame and heat.", ShortDescription = "Offensive magic of flame and heat", ColorCode = "#FF4500", IsActive = true, IsCore = true, ManaSkillId = "fire-mana", DisplayOrder = 1, TypicalSpellTypes = "Offensive damage, area control, illumination" },
            new MagicSchoolDefinition { Id = "water", Name = "Water", Description = "Water magic encompasses the fluid nature of water and ice.", ShortDescription = "Ice, healing, and purification", ColorCode = "#4169E1", IsActive = true, IsCore = true, ManaSkillId = "water-mana", DisplayOrder = 2, TypicalSpellTypes = "Healing, ice attacks, purification" },
            new MagicSchoolDefinition { Id = "light", Name = "Light", Description = "Light magic harnesses the power of illumination and truth.", ShortDescription = "Illumination, truth, and protection", ColorCode = "#FFD700", IsActive = true, IsCore = true, ManaSkillId = "light-mana", DisplayOrder = 3, TypicalSpellTypes = "Illumination, truth detection, protection" },
            new MagicSchoolDefinition { Id = "life", Name = "Life", Description = "Life magic taps into the vital force of living things.", ShortDescription = "Healing, growth, and vitality", ColorCode = "#32CD32", IsActive = true, IsCore = true, ManaSkillId = "life-mana", DisplayOrder = 4, TypicalSpellTypes = "Healing, growth enhancement, vitality buffs" }
        ];
    }

    /// <summary>
    /// The fifth core school (design/POWERS.md decision 34: black's themes), added by migration 26. Rocky
    /// 2026-12-13: it is Dark; the name Shadow is kept for something else later. Not in
    /// <see cref="GetHardcodedSchools"/>, which is migration 2's seed.
    /// </summary>
    internal static MagicSchoolDefinition DarkSchool() => new()
    {
        Id = "dark", Name = "Dark", Description = "Dark magic is necromancy and darkness: death, drain and curses, power taken at a price.",
        ShortDescription = "Necromancy and darkness", ColorCode = "#4B0082", IsActive = true, IsCore = true,
        ManaSkillId = "dark-mana", DisplayOrder = 5, TypicalSpellTypes = "Darkness, drain, curses, fear, necromancy"
    };

    /// <summary>
    /// Each core school's mana gathering skill's attributes (Rocky 2026-12-13: a pair per color, from its
    /// identity). A school the GM adds gets <see cref="ManaSkills.DefaultAttribute"/>, which the GM can change.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> ManaAttributes = new Dictionary<string, string>
    {
        ["fire"] = "END/WIL",
        ["water"] = "INT/ITT",
        ["light"] = "WIL/SOC",
        ["life"] = "STR/ITT",
        ["dark"] = "INT/PHY"
    };
}
