using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Threa.Dal.Dto;

namespace Threa.Dal.Sqlite;

public class MapDal : IMapDal
{
    private readonly SqliteDatabase _db;

    public MapDal(SqliteDatabase db)
    {
        _db = db;
    }

    public async Task<MapDto> GetMapAsync(int id)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand(
                "SELECT Id, OwnerPlayerId, Name, Version, CreatedAt, UpdatedAt, Json FROM Maps WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", id);
            using var reader = await command.ExecuteReaderAsync();
            if (!reader.Read())
                throw new NotFoundException($"Map {id}");
            return new MapDto
            {
                Id = reader.GetInt32(0),
                OwnerPlayerId = reader.GetInt32(1),
                Name = reader.GetString(2),
                Version = reader.GetInt32(3),
                CreatedAt = ReadDate(reader.GetString(4)),
                UpdatedAt = ReadDate(reader.GetString(5)),
                Document = JsonSerializer.Deserialize<MapDocumentDto>(reader.GetString(6)) ?? new MapDocumentDto()
            };
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error getting map {id}", ex);
        }
    }

    public async Task<int?> GetMapOwnerAsync(int id)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand("SELECT OwnerPlayerId FROM Maps WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", id);
            var owner = await command.ExecuteScalarAsync();
            return owner == null || owner is DBNull ? null : Convert.ToInt32(owner);
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error getting map {id}", ex);
        }
    }

    public async Task<List<MapSummaryDto>> GetMapsByOwnerAsync(int ownerPlayerId)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand(@"
                SELECT Id, OwnerPlayerId, Name, Version, CreatedAt, UpdatedAt,
                       COALESCE(json_extract(Json, '$.Grid.WidthSquares'), 0),
                       COALESCE(json_extract(Json, '$.Grid.HeightSquares'), 0)
                FROM Maps WHERE OwnerPlayerId = @OwnerPlayerId
                ORDER BY Name COLLATE NOCASE, Id");
            command.Parameters.AddWithValue("@OwnerPlayerId", ownerPlayerId);
            using var reader = await command.ExecuteReaderAsync();
            var maps = new List<MapSummaryDto>();
            while (reader.Read())
            {
                maps.Add(new MapSummaryDto
                {
                    Id = reader.GetInt32(0),
                    OwnerPlayerId = reader.GetInt32(1),
                    Name = reader.GetString(2),
                    Version = reader.GetInt32(3),
                    CreatedAt = ReadDate(reader.GetString(4)),
                    UpdatedAt = ReadDate(reader.GetString(5)),
                    WidthSquares = reader.GetInt32(6),
                    HeightSquares = reader.GetInt32(7)
                });
            }
            return maps;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting maps", ex);
        }
    }

    public async Task<MapDto> SaveMapAsync(MapDto map)
    {
        try
        {
            // The map and its entries in the image index, together
            return await _db.RunAsync(async () =>
            {
                var saved = await SaveMapRowAsync(map);
                using var connection = _db.Open();
                await IndexImagesAsync(connection, "MapId", saved.Id, saved.Document);
                return saved;
            });
        }
        catch (Exception ex) when (ex is ConcurrencyException or NotFoundException or OperationFailedException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error saving map", ex);
        }
    }

    /// <summary>
    /// Replaces the <c>MapImageUses</c> rows of a map or scene (<paramref name="ownerColumn"/>
    /// MapId or SceneId) with the images its document places. Inside the caller's unit of work.
    /// </summary>
    internal static async Task IndexImagesAsync(DbSession connection, string ownerColumn, int ownerId, MapDocumentDto? document)
    {
        using (var clear = connection.CreateCommand($"DELETE FROM MapImageUses WHERE {ownerColumn} = @OwnerId"))
        {
            clear.Parameters.AddWithValue("@OwnerId", ownerId);
            await clear.ExecuteNonQueryAsync();
        }
        foreach (var imageId in (document?.Images ?? []).Select(i => i.ImageId).Distinct())
        {
            using var add = connection.CreateCommand($"INSERT INTO MapImageUses (ImageId, {ownerColumn}) VALUES (@ImageId, @OwnerId)");
            add.Parameters.AddWithValue("@ImageId", imageId);
            add.Parameters.AddWithValue("@OwnerId", ownerId);
            await add.ExecuteNonQueryAsync();
        }
    }

    private async Task<MapDto> SaveMapRowAsync(MapDto map)
    {
        using var connection = _db.Open();
        try
        {
            var now = DateTime.UtcNow;
            var json = JsonSerializer.Serialize(map.Document ?? new MapDocumentDto());

            if (map.Id == 0)
            {
                using var insert = connection.CreateCommand(@"
                    INSERT INTO Maps (OwnerPlayerId, Name, Json, Version, CreatedAt, UpdatedAt)
                    VALUES (@OwnerPlayerId, @Name, @Json, 1, @Now, @Now) RETURNING Id");
                insert.Parameters.AddWithValue("@OwnerPlayerId", map.OwnerPlayerId);
                insert.Parameters.AddWithValue("@Name", map.Name ?? string.Empty);
                insert.Parameters.AddWithValue("@Json", json);
                insert.Parameters.AddWithValue("@Now", WriteDate(now));
                map.Id = Convert.ToInt32(await insert.ExecuteScalarAsync());
                map.Version = 1;
                map.CreatedAt = now;
                map.UpdatedAt = now;
                return map;
            }

            // Only if nobody saved it since the caller loaded it. The owner doesn't change
            using var update = connection.CreateCommand(@"
                UPDATE Maps SET Name = @Name, Json = @Json, Version = Version + 1, UpdatedAt = @Now
                WHERE Id = @Id AND Version = @Version RETURNING Version");
            update.Parameters.AddWithValue("@Id", map.Id);
            update.Parameters.AddWithValue("@Name", map.Name ?? string.Empty);
            update.Parameters.AddWithValue("@Json", json);
            update.Parameters.AddWithValue("@Version", map.Version);
            update.Parameters.AddWithValue("@Now", WriteDate(now));
            var newVersion = await update.ExecuteScalarAsync();
            if (newVersion != null)
            {
                map.Version = Convert.ToInt32(newVersion);
                map.UpdatedAt = now;
                return map;
            }

            using var check = connection.CreateCommand("SELECT COUNT(*) FROM Maps WHERE Id = @Id");
            check.Parameters.AddWithValue("@Id", map.Id);
            if (Convert.ToInt64(await check.ExecuteScalarAsync()) == 0)
                throw new NotFoundException($"Map {map.Id}");
            throw new ConcurrencyException(
                $"The map {map.Name} was changed somewhere else since it was loaded, so this change wasn't saved. Make it again on the latest version.");
        }
        catch (Exception ex) when (ex is ConcurrencyException or NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error saving map", ex);
        }
    }

    public async Task DeleteMapAsync(int id)
    {
        try
        {
            // Its image index entries go with it (scenes made from it keep theirs)
            await _db.RunAsync(async () =>
            {
                using var connection = _db.Open();
                using var command = connection.CreateCommand(@"
                    DELETE FROM MapImageUses WHERE MapId = @Id;
                    DELETE FROM Maps WHERE Id = @Id;");
                command.Parameters.AddWithValue("@Id", id);
                await command.ExecuteNonQueryAsync();
            });
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error deleting map {id}", ex);
        }
    }

    internal static string WriteDate(DateTime value) => value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);

    internal static DateTime ReadDate(string value) =>
        DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
