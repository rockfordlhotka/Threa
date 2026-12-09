using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Threa.Dal.Dto;

namespace Threa.Dal.Sqlite;

/// <summary>
/// Map images as BLOBs in the <c>MapImages</c> table, written and read through SQLite's incremental
/// blob I/O (<see cref="SqliteBlob"/>) so no whole image is ever one buffer.
/// </summary>
public class MapImageDal : IMapImageDal
{
    private const string InfoColumns = "Id, Hash, ContentType, Width, Height, Length, UploadedByPlayerId, CreatedAt, PortraitCopy";
    private const int CopyBufferSize = 81920;

    private readonly SqliteDatabase _db;

    public MapImageDal(SqliteDatabase db)
    {
        _db = db;
    }

    public async Task<MapImageDto> AddOrGetAsync(MapImageDto image, Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(content);
        if (string.IsNullOrWhiteSpace(image.Hash))
            throw new ArgumentException("The image's hash is required.", nameof(image));
        if (image.Length <= 0)
            throw new ArgumentException("The image's length is required.", nameof(image));

        try
        {
            // The row and its bytes together, or neither
            return await _db.RunAsync(async () =>
            {
                using var connection = _db.Open();
                var now = DateTime.UtcNow;
                using var insert = connection.CreateCommand(@"
                    INSERT INTO MapImages (Hash, ContentType, Width, Height, Length, Data, UploadedByPlayerId, CreatedAt, PortraitCopy)
                    VALUES (@Hash, @ContentType, @Width, @Height, @Length, zeroblob(@Length), @UploadedByPlayerId, @CreatedAt, @PortraitCopy)
                    ON CONFLICT(Hash, UploadedByPlayerId) DO NOTHING
                    RETURNING Id");
                insert.Parameters.AddWithValue("@Hash", image.Hash);
                insert.Parameters.AddWithValue("@ContentType", image.ContentType);
                insert.Parameters.AddWithValue("@Width", image.Width);
                insert.Parameters.AddWithValue("@Height", image.Height);
                insert.Parameters.AddWithValue("@Length", image.Length);
                insert.Parameters.AddWithValue("@UploadedByPlayerId", image.UploadedByPlayerId);
                insert.Parameters.AddWithValue("@CreatedAt", MapDal.WriteDate(now));
                insert.Parameters.AddWithValue("@PortraitCopy", image.PortraitCopy ? 1 : 0);
                var id = await insert.ExecuteScalarAsync(cancellationToken);

                if (id == null || id is DBNull)
                {
                    // Already stored: the same uploader sent the same bytes before
                    return await GetInfoByHashAsync(image.Hash, image.UploadedByPlayerId)
                        ?? throw new OperationFailedException("Error adding map image");
                }

                var rowId = Convert.ToInt64(id);
                using (var blob = new SqliteBlob(connection.Connection, "MapImages", "Data", rowId))
                {
                    var buffer = new byte[CopyBufferSize];
                    long written = 0;
                    int read;
                    while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
                    {
                        if (written + read > image.Length)
                            throw new InvalidDataException("The image holds more bytes than its length says.");
                        await blob.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                        written += read;
                    }
                    if (written != image.Length)
                        throw new InvalidDataException("The image holds fewer bytes than its length says.");
                }

                return new MapImageDto
                {
                    Id = (int)rowId,
                    Hash = image.Hash,
                    ContentType = image.ContentType,
                    Width = image.Width,
                    Height = image.Height,
                    Length = image.Length,
                    UploadedByPlayerId = image.UploadedByPlayerId,
                    CreatedAt = now,
                    PortraitCopy = image.PortraitCopy
                };
            });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (OperationFailedException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error adding map image", ex);
        }
    }

    public async Task<MapImageDto?> GetInfoAsync(int id)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand($"SELECT {InfoColumns} FROM MapImages WHERE Id = @Id");
            command.Parameters.AddWithValue("@Id", id);
            using var reader = await command.ExecuteReaderAsync();
            return reader.Read() ? ReadInfo(reader) : null;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error getting map image {id}", ex);
        }
    }

    public async Task<MapImageDto?> GetInfoByHashAsync(string hash, int uploadedByPlayerId)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand($"SELECT {InfoColumns} FROM MapImages WHERE Hash = @Hash AND UploadedByPlayerId = @UploadedBy");
            command.Parameters.AddWithValue("@Hash", hash);
            command.Parameters.AddWithValue("@UploadedBy", uploadedByPlayerId);
            using var reader = await command.ExecuteReaderAsync();
            return reader.Read() ? ReadInfo(reader) : null;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting map image", ex);
        }
    }

    public async Task<Stream?> OpenReadAsync(int id)
    {
        var connection = _db.Open();
        try
        {
            using (var command = connection.CreateCommand("SELECT COUNT(*) FROM MapImages WHERE Id = @Id"))
            {
                command.Parameters.AddWithValue("@Id", id);
                if (Convert.ToInt64(await command.ExecuteScalarAsync()) == 0)
                {
                    connection.Dispose();
                    return null;
                }
            }
            var blob = new SqliteBlob(connection.Connection, "MapImages", "Data", id, readOnly: true);
            // The stream owns the connection from here
            return new ConnectionOwningStream(blob, connection);
        }
        catch (Exception ex)
        {
            connection.Dispose();
            throw new OperationFailedException($"Error reading map image {id}", ex);
        }
    }

    public async Task DeleteAsync(int id)
    {
        try
        {
            // Its entries in the image index go with it
            await _db.RunAsync(async () =>
            {
                using var connection = _db.Open();
                using var command = connection.CreateCommand(@"
                    DELETE FROM MapImageUses WHERE ImageId = @Id;
                    DELETE FROM CharacterPortraits WHERE ImageId = @Id;
                    DELETE FROM MapImages WHERE Id = @Id;");
                command.Parameters.AddWithValue("@Id", id);
                await command.ExecuteNonQueryAsync();
            });
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error deleting map image {id}", ex);
        }
    }

    public async Task<MapImageUsesDto> GetUsesAsync(int imageId)
    {
        using var connection = _db.Open();
        try
        {
            // The index map saves and new scenes keep (no document scan)
            using var command = connection.CreateCommand(@"
                SELECT DISTINCT m.OwnerPlayerId, NULL FROM MapImageUses u JOIN Maps m ON m.Id = u.MapId
                    WHERE u.ImageId = @ImageId
                UNION
                SELECT DISTINCT NULL, s.TableId FROM MapImageUses u JOIN Scenes s ON s.Id = u.SceneId
                    WHERE u.ImageId = @ImageId");
            command.Parameters.AddWithValue("@ImageId", imageId);
            var uses = new MapImageUsesDto();
            using (var reader = await command.ExecuteReaderAsync())
            {
                while (reader.Read())
                {
                    if (!reader.IsDBNull(0))
                        uses.MapOwnerIds.Add(reader.GetInt32(0));
                    else if (!reader.IsDBNull(1))
                        uses.SceneTableIds.Add(Guid.Parse(reader.GetString(1)));
                }
            }
            // Stage 23: the characters whose stored portrait it is, for their current portrait URL
            using var portraits = connection.CreateCommand(@"
                SELECT p.CharacterId FROM CharacterPortraits p JOIN Characters c ON c.Id = p.CharacterId
                WHERE p.ImageId = @ImageId AND p.SourceUrl = json_extract(c.Json, '$.ImageUrl')");
            portraits.Parameters.AddWithValue("@ImageId", imageId);
            using (var reader = await portraits.ExecuteReaderAsync())
            {
                while (reader.Read())
                    uses.PortraitCharacterIds.Add(reader.GetInt32(0));
            }
            return uses;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error finding who uses map image {imageId}", ex);
        }
    }

    public async Task<CharacterPortraitDto?> GetPortraitAsync(int characterId)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand(
                "SELECT CharacterId, SourceUrl, ImageId, AttemptedAt FROM CharacterPortraits WHERE CharacterId = @CharacterId");
            command.Parameters.AddWithValue("@CharacterId", characterId);
            using var reader = await command.ExecuteReaderAsync();
            if (!reader.Read())
                return null;
            return new CharacterPortraitDto
            {
                CharacterId = reader.GetInt32(0),
                SourceUrl = reader.GetString(1),
                ImageId = reader.IsDBNull(2) ? null : reader.GetInt32(2),
                AttemptedAt = MapDal.ReadDate(reader.GetString(3))
            };
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error getting character {characterId}'s portrait", ex);
        }
    }

    public async Task<bool> SetPortraitAsync(CharacterPortraitDto portrait)
    {
        ArgumentNullException.ThrowIfNull(portrait);
        try
        {
            // The row and the replaced copy's cleanup together
            return await _db.RunAsync(async () =>
            {
                using var connection = _db.Open();
                int? replaced = null;
                using (var get = connection.CreateCommand("SELECT ImageId FROM CharacterPortraits WHERE CharacterId = @CharacterId"))
                {
                    get.Parameters.AddWithValue("@CharacterId", portrait.CharacterId);
                    if (await get.ExecuteScalarAsync() is { } value and not DBNull)
                        replaced = Convert.ToInt32(value);
                }
                // Written only while the character's portrait is still that URL (a download that finishes
                // after the player changed it is old news)
                using var command = connection.CreateCommand(@"
                    INSERT INTO CharacterPortraits (CharacterId, SourceUrl, ImageId, AttemptedAt)
                    SELECT @CharacterId, @SourceUrl, @ImageId, @AttemptedAt FROM Characters
                        WHERE Id = @CharacterId AND json_extract(Json, '$.ImageUrl') = @SourceUrl
                    ON CONFLICT(CharacterId) DO UPDATE SET
                        SourceUrl = excluded.SourceUrl, ImageId = excluded.ImageId, AttemptedAt = excluded.AttemptedAt");
                command.Parameters.AddWithValue("@CharacterId", portrait.CharacterId);
                command.Parameters.AddWithValue("@SourceUrl", portrait.SourceUrl ?? string.Empty);
                command.Parameters.AddWithValue("@ImageId", (object?)portrait.ImageId ?? DBNull.Value);
                command.Parameters.AddWithValue("@AttemptedAt", MapDal.WriteDate(portrait.AttemptedAt));
                var written = await command.ExecuteNonQueryAsync() > 0;
                if (written && replaced is { } old && old != portrait.ImageId)
                    await DeleteCopyIfUnusedAsync(connection, old);
                return written;
            });
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error saving character {portrait.CharacterId}'s portrait", ex);
        }
    }

    public async Task<bool> RemoveStalePortraitAsync(int characterId)
    {
        try
        {
            return await _db.RunAsync(async () =>
            {
                using var connection = _db.Open();
                int? imageId;
                using (var get = connection.CreateCommand(@"
                    SELECT p.ImageId FROM CharacterPortraits p LEFT JOIN Characters c ON c.Id = p.CharacterId
                    WHERE p.CharacterId = @CharacterId AND (c.Id IS NULL OR json_extract(c.Json, '$.ImageUrl') IS NOT p.SourceUrl)"))
                {
                    get.Parameters.AddWithValue("@CharacterId", characterId);
                    using var reader = await get.ExecuteReaderAsync();
                    if (!reader.Read())
                        return false;
                    imageId = reader.IsDBNull(0) ? null : reader.GetInt32(0);
                }
                using (var delete = connection.CreateCommand("DELETE FROM CharacterPortraits WHERE CharacterId = @CharacterId"))
                {
                    delete.Parameters.AddWithValue("@CharacterId", characterId);
                    await delete.ExecuteNonQueryAsync();
                }
                if (imageId is { } id)
                    await DeleteCopyIfUnusedAsync(connection, id);
                return true;
            });
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error removing character {characterId}'s portrait", ex);
        }
    }

    public async Task<bool> DeletePortraitCopyIfUnusedAsync(int imageId)
    {
        using var connection = _db.Open();
        try
        {
            return await DeleteCopyIfUnusedAsync(connection, imageId);
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error deleting map image {imageId}", ex);
        }
    }

    public async Task KeepAsUploadAsync(int imageId)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand("UPDATE MapImages SET PortraitCopy = 0 WHERE Id = @Id AND PortraitCopy <> 0");
            command.Parameters.AddWithValue("@Id", imageId);
            await command.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error updating map image {imageId}", ex);
        }
    }

    public async Task<PortraitCopyUsageDto> GetPortraitCopyUsageAsync(int playerId, int? exceptImageId = null)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand(@"
                SELECT COUNT(*), COALESCE(SUM(Length), 0) FROM MapImages
                WHERE UploadedByPlayerId = @PlayerId AND PortraitCopy <> 0 AND (@Except IS NULL OR Id <> @Except)");
            command.Parameters.AddWithValue("@PlayerId", playerId);
            command.Parameters.AddWithValue("@Except", (object?)exceptImageId ?? DBNull.Value);
            using var reader = await command.ExecuteReaderAsync();
            reader.Read();
            return new PortraitCopyUsageDto { Count = reader.GetInt32(0), Bytes = reader.GetInt64(1) };
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error counting player {playerId}'s portrait copies", ex);
        }
    }

    /// <summary>
    /// The statement that deletes the portrait copies (<see cref="MapImageDto.PortraitCopy"/>) of character
    /// <c>@Id</c>'s portrait row that nothing else uses: run before the row itself is deleted (a character's delete).
    /// </summary>
    internal const string DeleteCharacterPortraitCopiesSql = @"
        DELETE FROM MapImages WHERE PortraitCopy <> 0
            AND Id IN (SELECT ImageId FROM CharacterPortraits WHERE CharacterId = @Id AND ImageId IS NOT NULL)
            AND NOT EXISTS (SELECT 1 FROM MapImageUses u WHERE u.ImageId = MapImages.Id)
            AND NOT EXISTS (SELECT 1 FROM CharacterPortraits p WHERE p.ImageId = MapImages.Id AND p.CharacterId <> @Id);";

    private static async Task<bool> DeleteCopyIfUnusedAsync(DbSession connection, int imageId)
    {
        using var command = connection.CreateCommand(@"
            DELETE FROM MapImages WHERE Id = @ImageId AND PortraitCopy <> 0
                AND NOT EXISTS (SELECT 1 FROM MapImageUses WHERE ImageId = @ImageId)
                AND NOT EXISTS (SELECT 1 FROM CharacterPortraits WHERE ImageId = @ImageId)");
        command.Parameters.AddWithValue("@ImageId", imageId);
        return await command.ExecuteNonQueryAsync() > 0;
    }

    private static MapImageDto ReadInfo(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt32(0),
        Hash = reader.GetString(1),
        ContentType = reader.GetString(2),
        Width = reader.GetInt32(3),
        Height = reader.GetInt32(4),
        Length = reader.GetInt64(5),
        UploadedByPlayerId = reader.GetInt32(6),
        CreatedAt = MapDal.ReadDate(reader.GetString(7)),
        PortraitCopy = reader.GetInt64(8) != 0
    };

    /// <summary>A blob's stream that returns its connection when disposed.</summary>
    private sealed class ConnectionOwningStream : Stream
    {
        private readonly Stream _inner;
        private readonly DbSession _session;

        public ConnectionOwningStream(Stream inner, DbSession session)
        {
            _inner = inner;
            _session = session;
        }

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;

        public override long Position
        {
            get => _inner.Position;
            set => _inner.Position = value;
        }

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

        public override int Read(Span<byte> buffer) => _inner.Read(buffer);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            _inner.ReadAsync(buffer, cancellationToken);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            _inner.ReadAsync(buffer, offset, count, cancellationToken);

        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
                _session.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
