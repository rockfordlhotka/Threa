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
    private const string InfoColumns = "Id, Hash, ContentType, Width, Height, Length, UploadedByPlayerId, CreatedAt";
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
                    INSERT INTO MapImages (Hash, ContentType, Width, Height, Length, Data, UploadedByPlayerId, CreatedAt)
                    VALUES (@Hash, @ContentType, @Width, @Height, @Length, zeroblob(@Length), @UploadedByPlayerId, @CreatedAt)
                    ON CONFLICT(Hash, UploadedByPlayerId) DO NOTHING
                    RETURNING Id");
                insert.Parameters.AddWithValue("@Hash", image.Hash);
                insert.Parameters.AddWithValue("@ContentType", image.ContentType);
                insert.Parameters.AddWithValue("@Width", image.Width);
                insert.Parameters.AddWithValue("@Height", image.Height);
                insert.Parameters.AddWithValue("@Length", image.Length);
                insert.Parameters.AddWithValue("@UploadedByPlayerId", image.UploadedByPlayerId);
                insert.Parameters.AddWithValue("@CreatedAt", MapDal.WriteDate(now));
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
                    CreatedAt = now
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
            using var reader = await command.ExecuteReaderAsync();
            var uses = new MapImageUsesDto();
            while (reader.Read())
            {
                if (!reader.IsDBNull(0))
                    uses.MapOwnerIds.Add(reader.GetInt32(0));
                else if (!reader.IsDBNull(1))
                    uses.SceneTableIds.Add(Guid.Parse(reader.GetString(1)));
            }
            return uses;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error finding who uses map image {imageId}", ex);
        }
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
        CreatedAt = MapDal.ReadDate(reader.GetString(7))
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
