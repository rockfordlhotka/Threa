using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Security;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>What an import put on the map, as the map pages show it (<see cref="Describe"/>).</summary>
public interface IMapImportSummary
{
    string Describe();
}

/// <summary>The outcome of <see cref="MapImportService.ImportAsync"/> or
/// <see cref="MapImportService.ImportFoundryAsync"/>: the map, or why not.</summary>
/// <param name="MapId">The new or updated map, when it worked.</param>
/// <param name="Error">Why it didn't, for the user.</param>
/// <param name="Summary">What was imported.</param>
public sealed record MapImportResult(int? MapId, string? Error, IMapImportSummary? Summary)
{
    public bool Success => MapId != null;

    internal static MapImportResult Refused(string error) => new(null, error, null);
}

/// <summary>The outcome of <see cref="MapImportService.OpenFoundryZipAsync"/>: the open zip, or
/// why not. Dispose the zip when done with it.</summary>
public sealed record FoundryZipOpenResult(FoundryZip? Zip, string? Error)
{
    public bool Success => Zip != null;

    internal static FoundryZipOpenResult Refused(string error) => new(null, error);
}

/// <summary>
/// Imports map files (design/BATTLE_MAP.md "Formats"): a Universal VTT file ("Universal VTT") or a
/// Foundry VTT scene ("Foundry VTT scene JSON"), as a new map in the caller's library or into one
/// of their maps, where the import replaces the image, the grid and the imported walls, doors,
/// lights and regions and keeps what was added in Threa. A Foundry scene names its image by path
/// and does not carry it, so its image is chosen and uploaded alongside it, or the two come
/// together in one zip (<see cref="FoundryZip"/>, opened by <see cref="OpenFoundryZipAsync"/>).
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
        var (me, authorizationError) = await AuthorizeAsync(intoMapId);
        if (me is not { } playerId)
            return MapImportResult.Refused(authorizationError ?? NotAllowedMessage);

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
            return MapImportResult.Refused("The map file's image: " + (upload.Error ?? "could not be stored."));

        return await _unitOfWork.RunAsync(async () =>
        {
            var map = await LoadOrCreateAsync(playerId, intoMapId, newMapName);
            var summary = UniversalVtt.ApplyTo(map.Document, parsed, image.Id, image.Width, image.Height, merged: intoMapId != null);
            await _maps.SaveMapAsync(map);
            return new MapImportResult(map.Id, null, summary);
        });
    }

    /// <summary>
    /// Reads a Foundry VTT scene export (<paramref name="scene"/>, to its end, at most
    /// <see cref="UniversalVtt.MaxFileBytes"/>) and the image file <paramref name="openImage"/>
    /// gives (the scene names its image by path and does not carry it), and puts them on a map: a
    /// new one named <paramref name="newMapName"/>, else the scene's name, else
    /// <paramref name="fallbackName"/>, else "Imported map", when <paramref name="intoMapId"/> is
    /// null, otherwise that map. The scene is parsed first; only then is the image opened and
    /// uploaded, and the map loaded or created, applied and saved in one unit of work. Importing
    /// into a map that has a background and no image given keeps that image as the scene's.
    /// </summary>
    public async Task<MapImportResult> ImportFoundryAsync(
        Stream scene, Func<Stream>? openImage, int? intoMapId, string? newMapName, string? fallbackName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scene);
        var (me, authorizationError) = await AuthorizeAsync(intoMapId);
        if (me is not { } playerId)
            return MapImportResult.Refused(authorizationError ?? NotAllowedMessage);

        FoundryScene parsed;
        try
        {
            await using var limited = new LimitedStream(scene, UniversalVtt.MaxFileBytes);
            parsed = await FoundryScene.ParseAsync(limited, cancellationToken);
        }
        catch (FileTooLargeException)
        {
            return MapImportResult.Refused(TooLargeMessage);
        }
        catch (FoundrySceneFormatException ex)
        {
            return MapImportResult.Refused(ex.Message);
        }

        // The image comes after the scene parses, so a bad scene stores nothing
        MapImageDto? image = null;
        if (openImage != null)
        {
            await using var imageStream = openImage();
            var upload = await _images.UploadAsync(imageStream, cancellationToken);
            if (upload.Image is not { } uploaded)
                return MapImportResult.Refused("The scene's image: " + (upload.Error ?? "could not be stored."));
            image = uploaded;
        }

        // The name box, else the scene's name, else the file's name; a blank (the scene names
        // nothing with "") counts as missing
        var name = !string.IsNullOrWhiteSpace(newMapName) ? newMapName
            : !string.IsNullOrWhiteSpace(parsed.Name) ? parsed.Name
            : fallbackName;

        return await _unitOfWork.RunAsync(async () =>
        {
            var map = await LoadOrCreateAsync(playerId, intoMapId, name);
            // With no image given, the map's own background stays and counts as the scene's image (read
            // from the map that is saved, so one saved meanwhile isn't undone)
            if (image == null && MapImporting.BackgroundOf(map.Document) is { ImageId: not 0 } background)
                image = await _images.GetInfoAsync(background.ImageId);
            var summary = FoundryScene.ApplyTo(map.Document, parsed, image?.Id ?? 0, image?.Width ?? 0, image?.Height ?? 0, hasImage: image != null, merged: intoMapId != null, keptImage: openImage == null);
            await _maps.SaveMapAsync(map);
            return new MapImportResult(map.Id, null, summary);
        });
    }

    /// <summary>
    /// Opens a zip the GM picked that holds Foundry VTT scenes and their images
    /// (<see cref="FoundryZip.OpenAsync"/>); the zip stays open until it is disposed. Staff only.
    /// </summary>
    public async Task<FoundryZipOpenResult> OpenFoundryZipAsync(Stream zip, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(zip);
        var user = _applicationContext.User;
        if (!ThreaPrincipal.IsStaff(user) || ThreaPrincipal.PlayerId(user) is null)
            return FoundryZipOpenResult.Refused(NotAllowedMessage);
        try
        {
            return new FoundryZipOpenResult(await FoundryZip.OpenAsync(zip, cancellationToken), null);
        }
        catch (FoundryZipFormatException ex)
        {
            return FoundryZipOpenResult.Refused(ex.Message);
        }
    }

    /// <summary>
    /// Imports one scene of an open <see cref="FoundryZip"/>: the scene's image error when it has
    /// one, else the same import as the loose .json and image files (<see cref="ImportFoundryAsync"/>,
    /// read from the zip's entries). A zip entry that can't be read becomes the "can't be read"
    /// result.
    /// </summary>
    public async Task<MapImportResult> ImportFoundryZipAsync(FoundryZip zip, FoundryZipScene scene, int? intoMapId, string? newMapName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(zip);
        ArgumentNullException.ThrowIfNull(scene);
        if (scene.ImageError is { } imageError)
            return MapImportResult.Refused(imageError);
        try
        {
            await using var sceneStream = zip.Open(scene.Path);
            Func<Stream>? openImage = scene.ImagePath is { } imagePath ? () => zip.Open(imagePath) : null;
            return await ImportFoundryAsync(sceneStream, openImage, intoMapId, newMapName, FoundryZip.FileBaseName(scene.Path), cancellationToken);
        }
        catch (InvalidDataException)
        {
            return MapImportResult.Refused(FoundryZip.NotReadableMessage);
        }
    }

    // The caller and the map: a null caller with the error for the user when they may not import there
    private async Task<(int? Me, string? Error)> AuthorizeAsync(int? intoMapId)
    {
        var user = _applicationContext.User;
        if (!ThreaPrincipal.IsStaff(user) || ThreaPrincipal.PlayerId(user) is not { } me)
            return (null, NotAllowedMessage);
        if (intoMapId is { } mapId)
        {
            if (!await AccessChecks.CanManageMapAsync(_applicationContext, mapId))
                return (null, NotYourMapMessage);
            // Checked before the image is stored, so an import into a deleted map leaves nothing behind
            if (await _maps.GetMapOwnerAsync(mapId) == null)
                return (null, MapGoneMessage);
        }
        return (me, null);
    }

    private async Task<MapDto> LoadOrCreateAsync(int me, int? intoMapId, string? name)
    {
        if (intoMapId is { } id)
            return await _maps.GetMapAsync(id);
        name = string.IsNullOrWhiteSpace(name) ? "Imported map" : name.Trim();
        return new MapDto { OwnerPlayerId = me, Name = name.Length > 100 ? name[..100] : name, Document = MapEdit.NewDocument() };
    }

}
