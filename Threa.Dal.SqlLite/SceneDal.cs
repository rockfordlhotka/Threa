using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Threa.Dal.Dto;

namespace Threa.Dal.Sqlite;

public class SceneDal : ISceneDal
{
    private const string TokenColumns = @"
        t.Id, t.SceneId, t.Kind, t.CharacterId, t.Name, t.ImageId, t.X, t.Y, t.Elevation, t.Rotation,
        t.SizeMeters, t.Hidden, t.MovedThisRound,
        c.Id, c.PlayerId, json_extract(c.Json, '$.Name'), json_extract(c.Json, '$.IsNpc'),
        json_extract(c.Json, '$.VisibleToPlayers'), json_extract(c.Json, '$.ImageUrl'),
        t.RoundSprint, t.RoundDifficultTerrain,
        json_extract(c.Json, '$.DefaultDisposition'), json_extract(c.Json, '$.DiedAtGameTime') IS NOT NULL,
        json_extract(c.Json, '$.IsPassedOut'), json_extract(c.Json, '$.FatValue'), json_extract(c.Json, '$.VitValue'),
        t.LayerId, t.ItemTemplateId, t.Light, " + CharacterLights + @",
        " + CharacterVision + @", json_extract(c.Json, '$.IsCold'),
        (SELECT json_extract(sp.Json, '$.Size') FROM Species sp WHERE sp.Id = json_extract(c.Json, '$.Species')),
        (SELECT p.ImageId FROM CharacterPortraits p JOIN MapImages i ON i.Id = p.ImageId
            WHERE p.CharacterId = c.Id AND p.SourceUrl = json_extract(c.Json, '$.ImageUrl')),
        t.NoticeTV, t.Posture, " + CharacterSuppression + @"
        FROM SceneTokens t LEFT JOIN Characters c ON c.Id = t.CharacterId";
    // (Column 33, stage 23: the stored copy of the character's portrait from another site, for its
    // current URL, while that image is still stored; null: none. Column 34, stage 22: the token's
    // notice TV. Column 35, stage 21: the token's posture. Column 36, the third review's finding 5:
    // whether any of the character's active effects carry power tags, outside sources or a suppression)

    // Stage 14: the lights of the character's active effects that haven't expired by its clock (the
    // Light key of each effect's behavior state, stored as the effect's CustomProperties text), as a
    // JSON array; a state that isn't JSON is skipped
    private const string EffectState = "CASE WHEN json_valid(json_extract(e.value, '$.CustomProperties')) THEN json_extract(e.value, '$.CustomProperties') END";
    private const string CharacterLights = @"(
        SELECT json_group_array(json(json_extract(" + EffectState + @", '$.Light')))
        FROM json_each(c.Json, '$.Effects') e
        WHERE json_type(" + EffectState + @", '$.Light') = 'object'
          AND coalesce(json_extract(e.value, '$.IsActive'), 1) <> 0
          AND (json_extract(e.value, '$.ExpiresAtEpochSeconds') IS NULL
               OR json_extract(e.value, '$.ExpiresAtEpochSeconds') > coalesce(json_extract(c.Json, '$.CurrentGameTimeSeconds'), 0)))";

    // Stage 15: what the same effects do to sight (the Vision key: darkness, invisibility, senses)
    private const string CharacterVision = @"(
        SELECT json_group_array(json(json_extract(" + EffectState + @", '$.Vision')))
        FROM json_each(c.Json, '$.Effects') e
        WHERE json_type(" + EffectState + @", '$.Vision') = 'object'
          AND coalesce(json_extract(e.value, '$.IsActive'), 1) <> 0
          AND (json_extract(e.value, '$.ExpiresAtEpochSeconds') IS NULL
               OR json_extract(e.value, '$.ExpiresAtEpochSeconds') > coalesce(json_extract(c.Json, '$.CurrentGameTimeSeconds'), 0)))";

    // The third review's finding 5: whether any of the character's active effects' states carry power tags
    // (PowerTags), outside sources (PowerSources) or a suppression (Suppresses) - the pre-check GameMechanics'
    // suppression reads the tokens with (SceneTokenSuppression): none of them on any token's effects, and no
    // suppressor is on the scene, so nothing can be paused and the tokens keep what the SQL read gave them.
    // It reports what the stored rows carry; the rule itself stays in GameMechanics. The state reads through
    // the same guarded EffectState expression (a state that isn't JSON is skipped, as the lights and vision do)
    private const string CharacterSuppression = @"(
        CASE WHEN EXISTS(
            SELECT 1 FROM json_each(c.Json, '$.Effects') e
            WHERE coalesce(json_extract(e.value, '$.IsActive'), 1) <> 0
              AND (json_extract(e.value, '$.ExpiresAtEpochSeconds') IS NULL
                   OR json_extract(e.value, '$.ExpiresAtEpochSeconds') > coalesce(json_extract(c.Json, '$.CurrentGameTimeSeconds'), 0))
              AND ((json_type(json_extract(" + EffectState + @", '$.PowerTags')) = 'array'
                    AND json_array_length(json_extract(" + EffectState + @", '$.PowerTags')) > 0)
                OR (json_type(json_extract(" + EffectState + @", '$.PowerSources')) = 'array'
                    AND json_array_length(json_extract(" + EffectState + @", '$.PowerSources')) > 0)
                OR (json_type(json_extract(" + EffectState + @", '$.Suppresses')) = 'array'
                    AND json_array_length(json_extract(" + EffectState + @", '$.Suppresses')) > 0)))
        THEN 1 ELSE 0 END)";

    private readonly SqliteDatabase _db;

    public SceneDal(SqliteDatabase db)
    {
        _db = db;
    }

    public async Task<SceneDto> AddSceneAsync(SceneDto scene)
    {
        try
        {
            // The scene and its entries in the image index, together
            return await _db.RunAsync(async () =>
            {
                using var connection = _db.Open();
                var now = DateTime.UtcNow;
                using var insert = connection.CreateCommand(@"
                    INSERT INTO Scenes (TableId, SourceMapId, Name, Json, TokensLocked, Version, CreatedAt, UpdatedAt)
                    VALUES (@TableId, @SourceMapId, @Name, @Json, @TokensLocked, 1, @Now, @Now) RETURNING Id");
                insert.Parameters.AddWithValue("@TableId", scene.TableId.ToString());
                insert.Parameters.AddWithValue("@SourceMapId", (object?)scene.SourceMapId ?? DBNull.Value);
                insert.Parameters.AddWithValue("@Name", scene.Name ?? string.Empty);
                insert.Parameters.AddWithValue("@Json", JsonSerializer.Serialize(scene.Document ?? new MapDocumentDto()));
                insert.Parameters.AddWithValue("@TokensLocked", scene.TokensLocked ? 1 : 0);
                insert.Parameters.AddWithValue("@Now", MapDal.WriteDate(now));
                scene.Id = Convert.ToInt32(await insert.ExecuteScalarAsync());
                scene.Version = 1;
                scene.CreatedAt = now;
                scene.UpdatedAt = now;
                await MapDal.IndexImagesAsync(connection, "SceneId", scene.Id, scene.Document);
                return scene;
            });
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error adding scene", ex);
        }
    }

    public async Task<SceneDto> GetSceneAsync(int id)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand(@"
                SELECT Id, TableId, SourceMapId, Name, Version, CreatedAt, UpdatedAt, TokensLocked, Json, VisionMode, VisibilityMeters,
                       PlayersSeeAll
                FROM Scenes WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", id);
            using var reader = await command.ExecuteReaderAsync();
            if (!reader.Read())
                throw new NotFoundException($"Scene {id}");
            return new SceneDto
            {
                Id = reader.GetInt32(0),
                TableId = Guid.Parse(reader.GetString(1)),
                SourceMapId = reader.IsDBNull(2) ? null : reader.GetInt32(2),
                Name = reader.GetString(3),
                Version = reader.GetInt32(4),
                CreatedAt = MapDal.ReadDate(reader.GetString(5)),
                UpdatedAt = MapDal.ReadDate(reader.GetString(6)),
                TokensLocked = reader.GetInt64(7) != 0,
                Document = JsonSerializer.Deserialize<MapDocumentDto>(reader.GetString(8)) ?? new MapDocumentDto(),
                VisionMode = (SceneVisionMode)reader.GetInt32(9),
                VisibilityMeters = reader.IsDBNull(10) ? null : reader.GetDouble(10),
                PlayersSeeAll = reader.GetInt64(11) != 0
            };
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error getting scene {id}", ex);
        }
    }

    public async Task<List<SceneSummaryDto>> GetScenesByTableAsync(Guid tableId)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand(@"
                SELECT s.Id, s.TableId, s.SourceMapId, s.Name, s.CreatedAt,
                       COALESCE(json_extract(s.Json, '$.Grid.WidthSquares'), 0),
                       COALESCE(json_extract(s.Json, '$.Grid.HeightSquares'), 0),
                       (SELECT COUNT(*) FROM SceneTokens t WHERE t.SceneId = s.Id)
                FROM Scenes s WHERE s.TableId = @TableId
                ORDER BY s.CreatedAt DESC, s.Id DESC");
            command.Parameters.AddWithValue("@TableId", tableId.ToString());
            using var reader = await command.ExecuteReaderAsync();
            var scenes = new List<SceneSummaryDto>();
            while (reader.Read())
            {
                scenes.Add(new SceneSummaryDto
                {
                    Id = reader.GetInt32(0),
                    TableId = Guid.Parse(reader.GetString(1)),
                    SourceMapId = reader.IsDBNull(2) ? null : reader.GetInt32(2),
                    Name = reader.GetString(3),
                    CreatedAt = MapDal.ReadDate(reader.GetString(4)),
                    WidthSquares = reader.GetInt32(5),
                    HeightSquares = reader.GetInt32(6),
                    TokenCount = reader.GetInt32(7)
                });
            }
            return scenes;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting the table's scenes", ex);
        }
    }

    public async Task SaveSceneDocumentAsync(SceneDto scene)
    {
        try
        {
            // The document and its entries in the image index, together
            await _db.RunAsync(async () =>
            {
                using var connection = _db.Open();
                var now = DateTime.UtcNow;
                // Only if nobody saved it since the caller loaded it
                using var update = connection.CreateCommand(@"
                    UPDATE Scenes SET Json = @Json, Version = Version + 1, UpdatedAt = @Now
                    WHERE Id = @Id AND Version = @Version RETURNING Version");
                update.Parameters.AddWithValue("@Id", scene.Id);
                update.Parameters.AddWithValue("@Json", JsonSerializer.Serialize(scene.Document ?? new MapDocumentDto()));
                update.Parameters.AddWithValue("@Version", scene.Version);
                update.Parameters.AddWithValue("@Now", MapDal.WriteDate(now));
                var newVersion = await update.ExecuteScalarAsync();
                if (newVersion == null)
                {
                    using var check = connection.CreateCommand("SELECT COUNT(*) FROM Scenes WHERE Id = @Id");
                    check.Parameters.AddWithValue("@Id", scene.Id);
                    if (Convert.ToInt64(await check.ExecuteScalarAsync()) == 0)
                        throw new NotFoundException($"Scene {scene.Id}");
                    throw new ConcurrencyException(
                        $"The scene {scene.Name} was changed somewhere else since it was loaded, so this change wasn't saved. Make it again on the latest version.");
                }
                scene.Version = Convert.ToInt32(newVersion);
                scene.UpdatedAt = now;
                await MapDal.IndexImagesAsync(connection, "SceneId", scene.Id, scene.Document);
                await IndexTokenImagesAsync(connection, scene.Id);
            });
        }
        catch (Exception ex) when (ex is ConcurrencyException or NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error saving the scene", ex);
        }
    }

    public async Task SetDoorStateAsync(int sceneId, Guid wallId, MapDoorState state)
    {
        using var connection = _db.Open();
        try
        {
            // The wall's place in the Walls array, found in SQL, then that one field with json_set
            using var command = connection.CreateCommand(@"
                UPDATE Scenes SET
                    Json = json_set(Json, '$.Walls[' || (
                        SELECT w.key FROM json_each(Scenes.Json, '$.Walls') w
                        WHERE json_extract(w.value, '$.Id') = @WallId LIMIT 1) || '].DoorState', @State),
                    UpdatedAt = @Now
                WHERE Id = @Id AND EXISTS (
                    SELECT 1 FROM json_each(Scenes.Json, '$.Walls') w WHERE json_extract(w.value, '$.Id') = @WallId)");
            command.Parameters.AddWithValue("@Id", sceneId);
            // As System.Text.Json writes them: a Guid lower case with dashes, an enum as its number
            command.Parameters.AddWithValue("@WallId", wallId.ToString("D"));
            command.Parameters.AddWithValue("@State", (int)state);
            command.Parameters.AddWithValue("@Now", MapDal.WriteDate(DateTime.UtcNow));
            if (await command.ExecuteNonQueryAsync() == 0)
                throw new NotFoundException($"Door {wallId} on scene {sceneId}");
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error setting the door's state", ex);
        }
    }

    public async Task SetLightOnAsync(int sceneId, Guid lightId, bool on)
    {
        using var connection = _db.Open();
        try
        {
            // As SetDoorStateAsync: the light's place in the Lights array, then that one field (a JSON
            // true or false, as System.Text.Json reads a bool)
            using var command = connection.CreateCommand(@"
                UPDATE Scenes SET
                    Json = json_set(Json, '$.Lights[' || (
                        SELECT l.key FROM json_each(Scenes.Json, '$.Lights') l
                        WHERE json_extract(l.value, '$.Id') = @LightId LIMIT 1) || '].On', json(@On)),
                    UpdatedAt = @Now
                WHERE Id = @Id AND EXISTS (
                    SELECT 1 FROM json_each(Scenes.Json, '$.Lights') l WHERE json_extract(l.value, '$.Id') = @LightId)");
            command.Parameters.AddWithValue("@Id", sceneId);
            command.Parameters.AddWithValue("@LightId", lightId.ToString("D"));
            command.Parameters.AddWithValue("@On", on ? "true" : "false");
            command.Parameters.AddWithValue("@Now", MapDal.WriteDate(DateTime.UtcNow));
            if (await command.ExecuteNonQueryAsync() == 0)
                throw new NotFoundException($"Light {lightId} on scene {sceneId}");
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error switching the light", ex);
        }
    }

    public async Task SetTokensLockedAsync(int sceneId, bool locked)
    {
        using var connection = _db.Open();
        try
        {
            // One field, in place; the scene's version is for its document
            using var command = connection.CreateCommand("UPDATE Scenes SET TokensLocked = @Locked WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", sceneId);
            command.Parameters.AddWithValue("@Locked", locked ? 1 : 0);
            if (await command.ExecuteNonQueryAsync() == 0)
                throw new NotFoundException($"Scene {sceneId}");
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error locking the scene's tokens", ex);
        }
    }

    public async Task SetVisibilityAsync(int sceneId, double? meters)
    {
        using var connection = _db.Open();
        try
        {
            // One field, in place, as the vision mode (stage 15: the scene's weather)
            using var command = connection.CreateCommand("UPDATE Scenes SET VisibilityMeters = @Meters WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", sceneId);
            command.Parameters.AddWithValue("@Meters", (object?)meters ?? DBNull.Value);
            if (await command.ExecuteNonQueryAsync() == 0)
                throw new NotFoundException($"Scene {sceneId}");
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error setting the scene's visibility", ex);
        }
    }
    public async Task SetPlayersSeeAllAsync(int sceneId, bool on)
    {
        using var connection = _db.Open();
        try
        {
            // One field, in place, as the vision mode (stage 23)
            using var command = connection.CreateCommand("UPDATE Scenes SET PlayersSeeAll = @On WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", sceneId);
            command.Parameters.AddWithValue("@On", on ? 1 : 0);
            if (await command.ExecuteNonQueryAsync() == 0)
                throw new NotFoundException($"Scene {sceneId}");
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error setting whether players see the whole scene", ex);
        }
    }

    public async Task SetVisionModeAsync(int sceneId, SceneVisionMode mode)
    {
        using var connection = _db.Open();
        try
        {
            // One field, in place; the scene's version is for its document
            using var command = connection.CreateCommand("UPDATE Scenes SET VisionMode = @Mode WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", sceneId);
            command.Parameters.AddWithValue("@Mode", (int)mode);
            if (await command.ExecuteNonQueryAsync() == 0)
                throw new NotFoundException($"Scene {sceneId}");
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error setting the scene's vision mode", ex);
        }
    }

    public async Task DeleteSceneAsync(int id)
    {
        try
        {
            await _db.RunAsync(async () =>
            {
                using var connection = _db.Open();
                using var command = connection.CreateCommand(@"
                    UPDATE GameTables SET ActiveSceneId = NULL WHERE ActiveSceneId = @Id;
                    DELETE FROM SceneTokens WHERE SceneId = @Id;
                    DELETE FROM SceneExploration WHERE SceneId = @Id;
                    DELETE FROM SceneFinds WHERE SceneId = @Id;
                    DELETE FROM MapImageUses WHERE SceneId = @Id;
                    DELETE FROM Scenes WHERE Id = @Id;");
                command.Parameters.AddWithValue("@Id", id);
                await command.ExecuteNonQueryAsync();
            });
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error deleting scene {id}", ex);
        }
    }

    public async Task<List<SceneTokenDto>> GetTokensAsync(int sceneId)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand($"SELECT {TokenColumns} WHERE t.SceneId = @SceneId ORDER BY t.Name, t.Id");
            command.Parameters.AddWithValue("@SceneId", sceneId);
            using var reader = await command.ExecuteReaderAsync();
            var tokens = new List<SceneTokenDto>();
            while (reader.Read())
                tokens.Add(ReadToken(reader));
            return tokens;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting the scene's tokens", ex);
        }
    }

    public async Task<List<SceneTokenDto>> GetCharacterTokensAsync(int sceneId, IReadOnlyCollection<int> characterIds)
    {
        var ids = characterIds.Distinct().ToList();
        if (ids.Count == 0)
            return [];
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand(
                $"SELECT {TokenColumns} WHERE t.SceneId = @SceneId AND t.CharacterId IN ({string.Join(", ", ids.Select((_, i) => "@C" + i))})");
            command.Parameters.AddWithValue("@SceneId", sceneId);
            for (var i = 0; i < ids.Count; i++)
                command.Parameters.AddWithValue("@C" + i, ids[i]);
            using var reader = await command.ExecuteReaderAsync();
            var tokens = new List<SceneTokenDto>();
            while (reader.Read())
                tokens.Add(ReadToken(reader));
            return tokens;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting the scene's tokens", ex);
        }
    }

    public async Task<SceneViewSettingsDto?> GetViewSettingsAsync(int sceneId)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand("SELECT VisionMode, PlayersSeeAll FROM Scenes WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", sceneId);
            using var reader = await command.ExecuteReaderAsync();
            if (!reader.Read())
                return null;
            return new SceneViewSettingsDto
            {
                VisionMode = (SceneVisionMode)reader.GetInt32(0),
                PlayersSeeAll = reader.GetInt64(1) != 0
            };
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error getting scene {sceneId}", ex);
        }
    }

    public async Task<SceneTokenDto?> GetTokenAsync(Guid id)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand($"SELECT {TokenColumns} WHERE t.Id = @Id");
            command.Parameters.AddWithValue("@Id", id.ToString());
            using var reader = await command.ExecuteReaderAsync();
            return reader.Read() ? ReadToken(reader) : null;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting the token", ex);
        }
    }

    public async Task<SceneTokenDto> AddTokenAsync(SceneTokenDto token)
    {
        try
        {
            // The token and its image's entry in the index, together
            return await _db.RunAsync(() => InsertTokenAsync(token));
        }
        // Only the one-token-per-character-per-scene index (IX_SceneTokens_SceneCharacter); any
        // other constraint failure is an OperationFailedException like every other error
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19 // SQLITE_CONSTRAINT
            && ex.Message.Contains("SceneTokens.SceneId, SceneTokens.CharacterId", StringComparison.Ordinal))
        {
            throw new DuplicateKeyException($"Character {token.CharacterId} already has a token on scene {token.SceneId}", ex);
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error adding the token", ex);
        }
    }

    private async Task<SceneTokenDto> InsertTokenAsync(SceneTokenDto token)
    {
        using var connection = _db.Open();
        if (token.Id == Guid.Empty)
            token.Id = Guid.NewGuid();
        using var command = connection.CreateCommand(@"
            INSERT INTO SceneTokens (Id, SceneId, Kind, CharacterId, Name, ImageId, X, Y, Elevation, Rotation, SizeMeters, Hidden, MovedThisRound, RoundSprint,
                LayerId, ItemTemplateId, Light, Posture)
            VALUES (@Id, @SceneId, @Kind, @CharacterId, @Name, @ImageId, @X, @Y, @Elevation, @Rotation, @SizeMeters, @Hidden, @MovedThisRound, @RoundSprint,
                @LayerId, @ItemTemplateId, @Light, @Posture)");
        AddObjectParameters(command, token);
        command.Parameters.AddWithValue("@Id", token.Id.ToString());
        command.Parameters.AddWithValue("@SceneId", token.SceneId);
        command.Parameters.AddWithValue("@Kind", (int)token.Kind);
        command.Parameters.AddWithValue("@CharacterId", (object?)token.CharacterId ?? DBNull.Value);
        command.Parameters.AddWithValue("@Name", token.Name ?? string.Empty);
        command.Parameters.AddWithValue("@ImageId", (object?)token.ImageId ?? DBNull.Value);
        command.Parameters.AddWithValue("@X", token.X);
        command.Parameters.AddWithValue("@Y", token.Y);
        command.Parameters.AddWithValue("@Elevation", token.Elevation);
        command.Parameters.AddWithValue("@Rotation", token.Rotation);
        command.Parameters.AddWithValue("@SizeMeters", token.SizeMeters);
        command.Parameters.AddWithValue("@Hidden", token.Hidden ? 1 : 0);
        command.Parameters.AddWithValue("@MovedThisRound", token.MovedThisRound);
        command.Parameters.AddWithValue("@RoundSprint", (int)token.RoundSprint);
        command.Parameters.AddWithValue("@Posture", (int)token.Posture);
        await command.ExecuteNonQueryAsync();
        if (token.ImageId != null)
            await IndexTokenImagesAsync(connection, token.SceneId);
        return token;
    }

    public async Task UpdateTokenAsync(SceneTokenDto token)
    {
        try
        {
            // The token and its image's entry in the index, together
            await _db.RunAsync(async () =>
            {
                using var connection = _db.Open();
                using var command = connection.CreateCommand(@"
                    UPDATE SceneTokens SET Name = @Name, ImageId = @ImageId, SizeMeters = @SizeMeters, Hidden = @Hidden,
                        LayerId = @LayerId, ItemTemplateId = @ItemTemplateId, Light = @Light, Rotation = @Rotation
                    WHERE Id = @Id");
                command.Parameters.AddWithValue("@Rotation", token.Rotation);
                command.Parameters.AddWithValue("@Id", token.Id.ToString());
                command.Parameters.AddWithValue("@Name", token.Name ?? string.Empty);
                command.Parameters.AddWithValue("@ImageId", (object?)token.ImageId ?? DBNull.Value);
                command.Parameters.AddWithValue("@SizeMeters", token.SizeMeters);
                command.Parameters.AddWithValue("@Hidden", token.Hidden ? 1 : 0);
                AddObjectParameters(command, token);
                if (await command.ExecuteNonQueryAsync() == 0)
                    throw new NotFoundException($"Token {token.Id}");
                if (token.ImageId != null)
                    await IndexTokenImagesAsync(connection, token.SceneId);
            });
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error changing the token", ex);
        }
    }

    // An object token's layer, item template and light (stage 6)
    private static void AddObjectParameters(SqliteCommand command, SceneTokenDto token)
    {
        command.Parameters.AddWithValue("@LayerId", token.LayerId is { } layerId ? layerId.ToString("D") : DBNull.Value);
        command.Parameters.AddWithValue("@ItemTemplateId", (object?)token.ItemTemplateId ?? DBNull.Value);
        command.Parameters.AddWithValue("@Light", token.Light is { } light ? JsonSerializer.Serialize(light) : DBNull.Value);
    }

    /// <summary>
    /// Adds the images a scene's tokens show to the <c>MapImageUses</c> index (those not in it yet),
    /// so the table may download them (design/BATTLE_MAP.md "Built (stage 6)"). Inside the caller's
    /// connection; after <see cref="MapDal.IndexImagesAsync"/> replaced the document's entries.
    /// </summary>
    private static async Task IndexTokenImagesAsync(DbSession connection, int sceneId)
    {
        using var add = connection.CreateCommand(@"
            INSERT INTO MapImageUses (ImageId, SceneId)
                SELECT DISTINCT t.ImageId, @SceneId FROM SceneTokens t
                WHERE t.SceneId = @SceneId AND t.ImageId IS NOT NULL AND NOT EXISTS (
                    SELECT 1 FROM MapImageUses u WHERE u.ImageId = t.ImageId AND u.SceneId = @SceneId)");
        add.Parameters.AddWithValue("@SceneId", sceneId);
        await add.ExecuteNonQueryAsync();
    }

    public async Task MoveTokenAsync(Guid id, double x, double y)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand("UPDATE SceneTokens SET X = @X, Y = @Y WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", id.ToString());
            command.Parameters.AddWithValue("@X", x);
            command.Parameters.AddWithValue("@Y", y);
            if (await command.ExecuteNonQueryAsync() == 0)
                throw new NotFoundException($"Token {id}");
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error moving the token", ex);
        }
    }

    public async Task TurnTokenAsync(Guid id, double rotation)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand("UPDATE SceneTokens SET Rotation = @Rotation WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", id.ToString());
            command.Parameters.AddWithValue("@Rotation", rotation);
            if (await command.ExecuteNonQueryAsync() == 0)
                throw new NotFoundException($"Token {id}");
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error turning the token", ex);
        }
    }

    public async Task SetTokenPostureAsync(Guid id, TokenPosture posture)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand("UPDATE SceneTokens SET Posture = @Posture WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", id.ToString());
            command.Parameters.AddWithValue("@Posture", (int)posture);
            if (await command.ExecuteNonQueryAsync() == 0)
                throw new NotFoundException($"Token {id}");
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error changing the token's posture", ex);
        }
    }

    public async Task SetTokenSizeAsync(Guid id, double sizeMeters)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand("UPDATE SceneTokens SET SizeMeters = @Size WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", id.ToString());
            command.Parameters.AddWithValue("@Size", sizeMeters);
            if (await command.ExecuteNonQueryAsync() == 0)
                throw new NotFoundException($"Token {id}");
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error sizing the token", ex);
        }
    }

    public async Task SetTokenNoticeTVAsync(Guid id, int? noticeTV)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand("UPDATE SceneTokens SET NoticeTV = @NoticeTV WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", id.ToString());
            command.Parameters.AddWithValue("@NoticeTV", (object?)noticeTV ?? DBNull.Value);
            if (await command.ExecuteNonQueryAsync() == 0)
                throw new NotFoundException($"Token {id}");
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error setting the token's notice TV", ex);
        }
    }

    public async Task RemoveTokenAsync(Guid id)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand("DELETE FROM SceneTokens WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", id.ToString());
            await command.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error removing the token", ex);
        }
    }

    public async Task SetRoundMovementAsync(Guid id, double movedThisRound, TokenRoundSprint sprint, bool difficultTerrain = false)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand(
                "UPDATE SceneTokens SET MovedThisRound = @Moved, RoundSprint = @Sprint, RoundDifficultTerrain = @Difficult WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", id.ToString());
            command.Parameters.AddWithValue("@Moved", movedThisRound);
            command.Parameters.AddWithValue("@Sprint", (int)sprint);
            command.Parameters.AddWithValue("@Difficult", difficultTerrain ? 1 : 0);
            if (await command.ExecuteNonQueryAsync() == 0)
                throw new NotFoundException($"Token {id}");
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error recording the token's movement", ex);
        }
    }

    public async Task RaiseRoundSprintAsync(Guid id, TokenRoundSprint sprint)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand("UPDATE SceneTokens SET RoundSprint = MAX(RoundSprint, @Sprint) WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", id.ToString());
            command.Parameters.AddWithValue("@Sprint", (int)sprint);
            if (await command.ExecuteNonQueryAsync() == 0)
                throw new NotFoundException($"Token {id}");
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error recording the token's sprint", ex);
        }
    }

    public async Task<int> ClearRoundMovementAsync(Guid tableId)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand(@"
                UPDATE SceneTokens SET MovedThisRound = 0, RoundSprint = 0, RoundDifficultTerrain = 0
                WHERE (MovedThisRound <> 0 OR RoundSprint <> 0 OR RoundDifficultTerrain <> 0)
                  AND SceneId IN (SELECT Id FROM Scenes WHERE TableId = @TableId)");
            command.Parameters.AddWithValue("@TableId", tableId.ToString());
            return await command.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error clearing the round's movement", ex);
        }
    }

    public async Task<List<(Guid TableId, int SceneId)>> GetScenesWithSpeciesAsync(string speciesId)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand(@"
                SELECT DISTINCT s.TableId, s.Id
                FROM SceneTokens t
                JOIN Characters c ON c.Id = t.CharacterId
                JOIN Scenes s ON s.Id = t.SceneId
                WHERE json_extract(c.Json, '$.Species') = @SpeciesId");
            command.Parameters.AddWithValue("@SpeciesId", speciesId);
            using var reader = await command.ExecuteReaderAsync();
            var scenes = new List<(Guid TableId, int SceneId)>();
            while (reader.Read())
                scenes.Add((Guid.Parse(reader.GetString(0)), reader.GetInt32(1)));
            return scenes;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error finding the scenes with the species' tokens", ex);
        }
    }

    /// <summary>A token from a row of <see cref="TokenColumns"/>.</summary>
    private static SceneTokenDto ReadToken(SqliteDataReader reader) => new()
    {
        Id = Guid.Parse(reader.GetString(0)),
        SceneId = reader.GetInt32(1),
        Kind = (SceneTokenKind)reader.GetInt32(2),
        CharacterId = reader.IsDBNull(3) ? null : reader.GetInt32(3),
        Name = reader.GetString(4),
        ImageId = reader.IsDBNull(5) ? null : reader.GetInt32(5),
        X = reader.GetDouble(6),
        Y = reader.GetDouble(7),
        Elevation = reader.GetDouble(8),
        Rotation = reader.GetDouble(9),
        SizeMeters = reader.GetDouble(10),
        Hidden = reader.GetInt64(11) != 0,
        MovedThisRound = reader.GetDouble(12),
        Character = reader.IsDBNull(13) ? null : new SceneTokenCharacterDto
        {
            PlayerId = reader.GetInt32(14),
            Name = reader.IsDBNull(15) ? string.Empty : reader.GetString(15),
            IsNpc = !reader.IsDBNull(16) && reader.GetInt64(16) != 0,
            // Older rows may not have it: visible, as the DTO's default
            VisibleToPlayers = reader.IsDBNull(17) || reader.GetInt64(17) != 0,
            ImageUrl = reader.IsDBNull(18) ? string.Empty : reader.GetString(18),
            Disposition = reader.IsDBNull(21) ? NpcDisposition.Hostile : (NpcDisposition)reader.GetInt32(21),
            IsDead = !reader.IsDBNull(22) && reader.GetInt64(22) != 0,
            IsPassedOut = !reader.IsDBNull(23) && reader.GetInt64(23) != 0,
            FatValue = reader.IsDBNull(24) ? 0 : reader.GetInt32(24),
            VitValue = reader.IsDBNull(25) ? 0 : reader.GetInt32(25),
            Lights = ReadArray<EffectLightDto>(reader, 29),
            Vision = ReadArray<EffectVisionDto>(reader, 30),
            IsCold = !reader.IsDBNull(31) && reader.GetInt64(31) != 0,
            // The third review's finding 5: the suppression pre-check over the stored rows
            SuppressionRelevant = !reader.IsDBNull(36) && reader.GetInt64(36) != 0,
            // Stage 20: the species' size as stored (a name; GameMechanics reads it)
            SpeciesSize = reader.IsDBNull(32) ? null : reader.GetValue(32)?.ToString(),
            PortraitImageId = reader.IsDBNull(33) ? null : reader.GetInt32(33)
        },
        RoundSprint = (TokenRoundSprint)reader.GetInt32(19),
        RoundDifficultTerrain = reader.GetInt64(20) != 0,
        LayerId = reader.IsDBNull(26) ? null : Guid.Parse(reader.GetString(26)),
        ItemTemplateId = reader.IsDBNull(27) ? null : reader.GetInt32(27),
        Light = reader.IsDBNull(28) ? null : JsonSerializer.Deserialize<SceneTokenLightDto>(reader.GetString(28)),
        // Stage 22: the TV a search must reach to find it while it's hidden
        NoticeTV = reader.IsDBNull(34) ? null : reader.GetInt32(34),
        // Stage 21: how a character token stands
        Posture = (TokenPosture)reader.GetInt32(35)
    };

    // The character's effects' lights (CharacterLights) or sight settings (CharacterVision); one that
    // doesn't read as one is left out
    private static List<T> ReadArray<T>(SqliteDataReader reader, int column)
    {
        if (reader.IsDBNull(column))
            return [];
        var items = new List<T>();
        using var array = JsonDocument.Parse(reader.GetString(column));
        foreach (var element in array.RootElement.EnumerateArray())
        {
            try
            {
                if (element.Deserialize<T>() is { } item)
                    items.Add(item);
            }
            catch (JsonException)
            {
                // Values of the wrong kind do nothing
            }
        }
        return items;
    }
}
