using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Threa.Dal.Dto;

namespace Threa.Dal.Sqlite;

public class SceneExplorationDal : ISceneExplorationDal
{
    private readonly SqliteDatabase _db;

    public SceneExplorationDal(SqliteDatabase db)
    {
        _db = db;
    }

    public async Task<List<SceneExplorationDto>> GetExplorationAsync(int sceneId, bool npcs = false)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand(@"
                SELECT SceneId, CharacterId, Columns, Rows, CellSize, Mask, LastSeen, UpdatedAt, IsNpc
                FROM SceneExploration WHERE SceneId = @SceneId AND IsNpc = @IsNpc ORDER BY CharacterId");
            command.Parameters.AddWithValue("@SceneId", sceneId);
            command.Parameters.AddWithValue("@IsNpc", npcs ? 1 : 0);
            using var reader = await command.ExecuteReaderAsync();
            var rows = new List<SceneExplorationDto>();
            while (reader.Read())
            {
                rows.Add(new SceneExplorationDto
                {
                    SceneId = reader.GetInt32(0),
                    CharacterId = reader.GetInt32(1),
                    Columns = reader.GetInt32(2),
                    Rows = reader.GetInt32(3),
                    CellSize = reader.GetDouble(4),
                    // Bounded (SceneVisibility caps a mask's cells), so read whole
                    Mask = reader.IsDBNull(5) ? [] : (byte[])reader.GetValue(5),
                    LastSeen = JsonSerializer.Deserialize<List<SceneLastSeenDto>>(reader.GetString(6)) ?? [],
                    UpdatedAt = MapDal.ReadDate(reader.GetString(7)),
                    IsNpc = reader.GetInt64(8) != 0
                });
            }
            return rows;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting the scene's exploration", ex);
        }
    }

    public async Task<List<(int CharacterId, bool Visible)>> GetLastSeenOfTokenAsync(int sceneId, Guid tokenId)
    {
        using var connection = _db.Open();
        try
        {
            // Only the markers for that token, not the rows' masks
            using var command = connection.CreateCommand(@"
                SELECT e.CharacterId, json_extract(j.value, '$.Visible')
                FROM SceneExploration e, json_each(e.LastSeen) j
                WHERE e.SceneId = @SceneId AND e.IsNpc = 0 AND json_valid(e.LastSeen)
                    AND json_extract(j.value, '$.TokenId') = @TokenId");
            command.Parameters.AddWithValue("@SceneId", sceneId);
            command.Parameters.AddWithValue("@TokenId", tokenId.ToString());
            using var reader = await command.ExecuteReaderAsync();
            var markers = new List<(int, bool)>();
            while (reader.Read())
                markers.Add((reader.GetInt32(0), !reader.IsDBNull(1) && reader.GetInt64(1) != 0));
            return markers;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting the scene's exploration", ex);
        }
    }

    public async Task SaveExplorationAsync(SceneExplorationDto exploration)
    {
        using var connection = _db.Open();
        try
        {
            var now = DateTime.UtcNow;
            using var command = connection.CreateCommand(@"
                INSERT INTO SceneExploration (SceneId, CharacterId, Columns, Rows, CellSize, Mask, LastSeen, UpdatedAt, IsNpc)
                VALUES (@SceneId, @CharacterId, @Columns, @Rows, @CellSize, @Mask, @LastSeen, @Now, @IsNpc)
                ON CONFLICT (SceneId, CharacterId) DO UPDATE SET
                    Columns = excluded.Columns, Rows = excluded.Rows, CellSize = excluded.CellSize,
                    Mask = excluded.Mask, LastSeen = excluded.LastSeen, UpdatedAt = excluded.UpdatedAt");
            command.Parameters.AddWithValue("@IsNpc", exploration.IsNpc ? 1 : 0);
            command.Parameters.AddWithValue("@SceneId", exploration.SceneId);
            command.Parameters.AddWithValue("@CharacterId", exploration.CharacterId);
            command.Parameters.AddWithValue("@Columns", exploration.Columns);
            command.Parameters.AddWithValue("@Rows", exploration.Rows);
            command.Parameters.AddWithValue("@CellSize", exploration.CellSize);
            command.Parameters.AddWithValue("@Mask", exploration.Mask ?? []);
            command.Parameters.AddWithValue("@LastSeen", JsonSerializer.Serialize(exploration.LastSeen ?? []));
            command.Parameters.AddWithValue("@Now", MapDal.WriteDate(now));
            await command.ExecuteNonQueryAsync();
            exploration.UpdatedAt = now;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error saving the scene's exploration", ex);
        }
    }

    public async Task DeleteExplorationAsync(int sceneId, IEnumerable<int> characterIds)
    {
        var ids = characterIds.Distinct().ToList();
        if (ids.Count == 0)
            return;
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand(
                $"DELETE FROM SceneExploration WHERE SceneId = @SceneId AND CharacterId IN ({string.Join(", ", ids.Select((_, i) => "@C" + i))})");
            command.Parameters.AddWithValue("@SceneId", sceneId);
            for (var i = 0; i < ids.Count; i++)
                command.Parameters.AddWithValue("@C" + i, ids[i]);
            await command.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error deleting the scene's exploration", ex);
        }
    }

    public async Task<List<SceneFindDto>> GetFindsAsync(int sceneId)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand(@"
                SELECT SceneId, CharacterId, Kind, ThingId, GameTime
                FROM SceneFinds WHERE SceneId = @SceneId ORDER BY CharacterId, Kind, ThingId");
            command.Parameters.AddWithValue("@SceneId", sceneId);
            using var reader = await command.ExecuteReaderAsync();
            var finds = new List<SceneFindDto>();
            while (reader.Read())
            {
                finds.Add(new SceneFindDto
                {
                    SceneId = reader.GetInt32(0),
                    CharacterId = reader.GetInt32(1),
                    Kind = (SceneFindKind)reader.GetInt32(2),
                    ThingId = Guid.Parse(reader.GetString(3)),
                    GameTime = reader.GetInt64(4)
                });
            }
            return finds;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting the scene's finds", ex);
        }
    }

    public async Task AddFindsAsync(IEnumerable<SceneFindDto> finds)
    {
        var rows = finds.ToList();
        if (rows.Count == 0)
            return;
        using var connection = _db.Open();
        try
        {
            foreach (var find in rows)
            {
                using var command = connection.CreateCommand(@"
                    INSERT OR IGNORE INTO SceneFinds (SceneId, CharacterId, Kind, ThingId, GameTime)
                    VALUES (@SceneId, @CharacterId, @Kind, @ThingId, @GameTime)");
                command.Parameters.AddWithValue("@SceneId", find.SceneId);
                command.Parameters.AddWithValue("@CharacterId", find.CharacterId);
                command.Parameters.AddWithValue("@Kind", (int)find.Kind);
                command.Parameters.AddWithValue("@ThingId", find.ThingId.ToString("D"));
                command.Parameters.AddWithValue("@GameTime", find.GameTime);
                await command.ExecuteNonQueryAsync();
            }
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error recording the scene's finds", ex);
        }
    }

    public async Task DeleteFindsAsync(int sceneId, IEnumerable<int> characterIds)
    {
        var ids = characterIds.Distinct().ToList();
        if (ids.Count == 0)
            return;
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand(
                $"DELETE FROM SceneFinds WHERE SceneId = @SceneId AND CharacterId IN ({string.Join(", ", ids.Select((_, i) => "@C" + i))})");
            command.Parameters.AddWithValue("@SceneId", sceneId);
            for (var i = 0; i < ids.Count; i++)
                command.Parameters.AddWithValue("@C" + i, ids[i]);
            await command.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error deleting the scene's finds", ex);
        }
    }

    public async Task DeleteFindsOfAsync(int sceneId, SceneFindKind kind, IEnumerable<Guid> thingIds)
    {
        var ids = thingIds.Distinct().ToList();
        if (ids.Count == 0)
            return;
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand(
                $"DELETE FROM SceneFinds WHERE SceneId = @SceneId AND Kind = @Kind AND ThingId IN ({string.Join(", ", ids.Select((_, i) => "@T" + i))})");
            command.Parameters.AddWithValue("@SceneId", sceneId);
            command.Parameters.AddWithValue("@Kind", (int)kind);
            for (var i = 0; i < ids.Count; i++)
                command.Parameters.AddWithValue("@T" + i, ids[i].ToString("D"));
            await command.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error deleting finds", ex);
        }
    }
}
