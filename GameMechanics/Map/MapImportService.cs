using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Security;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>The outcome of <see cref="MapImportService.ImportAsync"/>: the map, or why not.</summary>
/// <param name="MapId">The new or updated map, when it worked.</param>
/// <param name="Error">Why it didn't, for the user.</param>
/// <param name="Summary">What was imported.</param>
public sealed record MapImportResult(int? MapId, string? Error, UniversalVttImportSummary? Summary)
{
    public bool Success => MapId != null;

    internal static MapImportResult Refused(string error) => new(null, error, null);
}

/// <summary>
/// Imports a Universal VTT file (design/BATTLE_MAP.md "Universal VTT"): as a new map in the
/// caller's library, or into one of their maps, where it replaces the image, the grid and the
/// imported walls, doors and lights and keeps what was added in Threa.
/// </summary>
public class MapImportService
{
    public const string NotAllowedMessage = "Only game masters can import maps.";
    public const string NotYourMapMessage = "You can't change that map.";
    public const string MapGoneMessage = "That map no longer exists.";
    public static string TooLargeMessage => $"Map files can be at most {UniversalVtt.MaxFileBytes / (1024 * 1024)} MB.";

    private readonly IMapDal _maps;
    private readonly IUnitOfWork _unitOfWork;
    private readonly MapImageService _images;
    private readonly ApplicationContext _applicationContext;

    public MapImportService(IMapDal maps, IUnitOfWork unitOfWork, MapImageService images, ApplicationContext applicationContext)
    {
        _maps = maps;
        _unitOfWork = unitOfWork;
        _images = images;
        _applicationContext = applicationContext;
    }

    /// <summary>
    /// Reads <paramref name="file"/> (to its end, at most <see cref="UniversalVtt.MaxFileBytes"/>)
    /// and puts it on a map: a new one named <paramref name="newMapName"/> when
    /// <paramref name="intoMapId"/> is null, otherwise that map (the caller's own, or any for an
    /// administrator). The image is uploaded as the caller (<see cref="MapImageService.UploadAsync"/>,
    /// with its checks); the map is read and saved in one unit of work.
    /// </summary>
    public async Task<MapImportResult> ImportAsync(Stream file, int? intoMapId, string? newMapName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        var user = _applicationContext.User;
        if (!ThreaPrincipal.IsStaff(user) || ThreaPrincipal.PlayerId(user) is not { } me)
            return MapImportResult.Refused(NotAllowedMessage);
        if (intoMapId is { } mapId)
        {
            if (!await AccessChecks.CanManageMapAsync(_applicationContext, mapId))
                return MapImportResult.Refused(NotYourMapMessage);
            // Checked before the image is stored, so an import into a deleted map leaves nothing behind
            if (await _maps.GetMapOwnerAsync(mapId) == null)
                return MapImportResult.Refused(MapGoneMessage);
        }

        UniversalVttMap parsed;
        try
        {
            await using var limited = new LimitedStream(file, UniversalVtt.MaxFileBytes);
            parsed = await UniversalVtt.ParseAsync(limited, cancellationToken);
        }
        catch (FileTooLargeException)
        {
            return MapImportResult.Refused(TooLargeMessage);
        }
        catch (UniversalVttFormatException ex)
        {
            return MapImportResult.Refused(ex.Message);
        }

        // The file carries the image as base64 in its JSON, so it arrives whole; the upload still
        // checks it and the DAL writes it as a stream
        var upload = await _images.UploadAsync(new MemoryStream(parsed.Image, writable: false), cancellationToken);
        if (upload.Image is not { } image)
            return MapImportResult.Refused("The map file's image: " + upload.Error);

        return await _unitOfWork.RunAsync(async () =>
        {
            MapDto map;
            if (intoMapId is { } id)
            {
                map = await _maps.GetMapAsync(id);
            }
            else
            {
                var name = string.IsNullOrWhiteSpace(newMapName) ? "Imported map" : newMapName.Trim();
                map = new MapDto { OwnerPlayerId = me, Name = name.Length > 100 ? name[..100] : name, Document = MapEdit.NewDocument() };
            }
            var summary = UniversalVtt.ApplyTo(map.Document, parsed, image.Id, image.Width, image.Height, merged: intoMapId != null);
            await _maps.SaveMapAsync(map);
            return new MapImportResult(map.Id, null, summary);
        });
    }

    private sealed class FileTooLargeException : Exception;

    /// <summary>Reads through to another stream, refusing to go past a byte count.</summary>
    private sealed class LimitedStream(Stream inner, long limit) : Stream
    {
        private long _read;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await inner.ReadAsync(buffer, cancellationToken));

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Count(await inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken));

        private int Count(int n)
        {
            _read += n;
            if (_read > limit)
                throw new FileTooLargeException();
            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
