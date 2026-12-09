using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Security;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>The outcome of <see cref="MapImageService.UploadAsync"/>: the stored image, or why not.</summary>
public sealed class MapImageUploadResult
{
    private MapImageUploadResult(MapImageDto? image, string? error, bool alreadyStored)
    {
        Image = image;
        Error = error;
        AlreadyStored = alreadyStored;
    }

    /// <summary>The stored image (null when refused).</summary>
    public MapImageDto? Image { get; }

    /// <summary>Why the upload was refused, for the user; null on success.</summary>
    public string? Error { get; }

    public bool Success => Image != null;

    /// <summary>The caller uploaded the same image before: nothing new was written.</summary>
    public bool AlreadyStored { get; }

    internal static MapImageUploadResult Stored(MapImageDto image, bool alreadyStored) => new(image, null, alreadyStored);
    internal static MapImageUploadResult Refused(string error) => new(null, error, false);
}

/// <summary>What the caller may see of a stored map image.</summary>
public enum MapImageReadStatus
{
    Ok,
    NotSignedIn,
    NotAllowed,
    NotFound
}

/// <summary>
/// The outcome of <see cref="MapImageService.ReadAsync"/>. Dispose it to release
/// <see cref="Content"/> (it holds a database connection).
/// </summary>
public sealed class MapImageRead : IDisposable, IAsyncDisposable
{
    internal MapImageRead(MapImageReadStatus status, MapImageDto? info = null, Stream? content = null)
    {
        Status = status;
        Info = info;
        Content = content;
    }

    public MapImageReadStatus Status { get; }

    /// <summary>The image's metadata (hash, content type, size) when <see cref="Status"/> is Ok.</summary>
    public MapImageDto? Info { get; }

    /// <summary>The image's bytes when <see cref="Status"/> is Ok.</summary>
    public Stream? Content { get; }

    public void Dispose() => Content?.Dispose();

    public ValueTask DisposeAsync() => Content?.DisposeAsync() ?? ValueTask.CompletedTask;
}

/// <summary>
/// Map images in and out (design/BATTLE_MAP.md "Images"): a GM uploads PNG, JPEG or WebP images up
/// to <see cref="MaxBytes"/> and <see cref="MaxPixelsPerSide"/> a side, stored once per content hash and uploader;
/// the image endpoint reads them for whoever may see them (<see cref="AccessChecks.CanReadMapImageAsync"/>).
/// </summary>
public class MapImageService
{
    /// <summary>The largest image accepted: 30 MB.</summary>
    public const long MaxBytes = 30L * 1024 * 1024;

    /// <summary>The widest or tallest image accepted, in pixels.</summary>
    public const int MaxPixelsPerSide = 8192;

    public const string NotAllowedMessage = "Only game masters can upload map images.";
    public const string NotAnImageMessage = "That isn't a PNG, JPEG or WebP image.";
    public const string EmptyMessage = "The file is empty.";

    public static string TooLargeMessage => $"Map images can be at most {MaxBytes / (1024 * 1024)} MB.";
    /// <summary>The URL the server's image endpoint serves a stored map image at.</summary>
    public static string UrlFor(int imageId) => $"/maps/images/{imageId}";

    public static string TooManyPixelsMessage => $"Map images can be at most {MaxPixelsPerSide} pixels wide and high.";

    private readonly IMapImageDal _dal;
    private readonly ApplicationContext _applicationContext;

    public MapImageService(IMapImageDal dal, ApplicationContext applicationContext)
    {
        _dal = dal;
        _applicationContext = applicationContext;
    }

    /// <summary>
    /// Checks and stores an image the caller (a game master) uploads, read from
    /// <paramref name="content"/> to its end. The bytes go to a temporary file while they are
    /// hashed and checked, never into one buffer. An image the caller already uploaded isn't stored
    /// again; another GM's copy of the same bytes doesn't count (an upload is what lets a GM use an image).
    /// </summary>
    public async Task<MapImageUploadResult> UploadAsync(Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var user = _applicationContext.User;
        if (!ThreaPrincipal.IsStaff(user) || ThreaPrincipal.PlayerId(user) is not { } me)
            return MapImageUploadResult.Refused(NotAllowedMessage);
        var result = await StoreAsync(content, me, portraitCopy: false, cancellationToken);
        // The same bytes stored before as a portrait copy (stage 23) are an upload now: kept while unused
        if (result.Image is { PortraitCopy: true } copy)
        {
            await _dal.KeepAsUploadAsync(copy.Id);
            copy.PortraitCopy = false;
        }
        return result;
    }

    /// <summary>
    /// Checks and stores an image as <paramref name="uploaderId"/>'s, with the same streaming, sniffing and
    /// caps as an upload (no check of who calls: <see cref="UploadAsync"/> checks the GM; stage 23's
    /// <see cref="PortraitStore"/> stores a downloaded portrait as its character's player's, marked as a portrait copy,
    /// <paramref name="portraitCopy"/>, when it is new).
    /// </summary>
    internal async Task<MapImageUploadResult> StoreAsync(Stream content, int uploaderId, bool portraitCopy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        var me = uploaderId;
        var path = Path.Combine(Path.GetTempPath(), "threa-map-" + Path.GetRandomFileName());
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            bufferSize: 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long length = 0;
        int read;
        while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
        {
            length += read;
            if (length > MaxBytes)
                return MapImageUploadResult.Refused(TooLargeMessage);
            hash.AppendData(buffer, 0, read);
            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        if (length == 0)
            return MapImageUploadResult.Refused(EmptyMessage);
        await file.FlushAsync(cancellationToken);

        file.Position = 0;
        var header = MapImageHeader.Read(file);
        if (header == null)
            return MapImageUploadResult.Refused(NotAnImageMessage);
        if (header.Width > MaxPixelsPerSide || header.Height > MaxPixelsPerSide)
            return MapImageUploadResult.Refused(TooManyPixelsMessage);

        var hex = Convert.ToHexStringLower(hash.GetHashAndReset());
        if (await _dal.GetInfoByHashAsync(hex, me) is { } existing)
            return MapImageUploadResult.Stored(existing, alreadyStored: true);

        file.Position = 0;
        var stored = await _dal.AddOrGetAsync(new MapImageDto
        {
            Hash = hex,
            ContentType = header.ContentType,
            Width = header.Width,
            Height = header.Height,
            Length = length,
            UploadedByPlayerId = me,
            PortraitCopy = portraitCopy
        }, file, cancellationToken);
        // (If another upload of the same image landed in between, this is that one's row)
        return MapImageUploadResult.Stored(stored, alreadyStored: false);
    }

    /// <summary>
    /// An image's metadata and bytes, if the caller may see it. Dispose the result.
    /// </summary>
    public async Task<MapImageRead> ReadAsync(int imageId)
    {
        var user = _applicationContext.User;
        if (ThreaPrincipal.PlayerId(user) == null && ThreaPrincipal.AgentTableId(user) == null)
            return new MapImageRead(MapImageReadStatus.NotSignedIn);
        var info = await _dal.GetInfoAsync(imageId);
        if (info == null)
            return new MapImageRead(MapImageReadStatus.NotFound);
        if (!await AccessChecks.CanReadMapImageAsync(_applicationContext, info))
            return new MapImageRead(MapImageReadStatus.NotAllowed);
        var content = await _dal.OpenReadAsync(imageId);
        return content == null
            ? new MapImageRead(MapImageReadStatus.NotFound)
            : new MapImageRead(MapImageReadStatus.Ok, info, content);
    }

    /// <summary>An image's metadata (size in pixels), if the caller may see it; otherwise null.</summary>
    public async Task<MapImageDto?> GetInfoAsync(int imageId)
    {
        var info = await _dal.GetInfoAsync(imageId);
        return info != null && await AccessChecks.CanReadMapImageAsync(_applicationContext, info) ? info : null;
    }
}
