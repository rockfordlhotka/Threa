using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Threa.Dal.Dto;

namespace Threa.Dal;

/// <summary>
/// Map image bytes (design/BATTLE_MAP.md "Images"): stored once per content hash and uploader, read and written
/// as streams so a 30 MB image is never one buffer. Deals in ids and streams only, so another
/// database's large-object storage fits behind it.
/// </summary>
/// <remarks>The DAL stores what it's given: checking the content type, size and dimensions is the
/// caller's (GameMechanics' <c>MapImageService</c>).</remarks>
public interface IMapImageDal
{
    /// <summary>
    /// Stores an image, unless the same uploader stored one with the same <see cref="MapImageDto.Hash"/> already;
    /// either way returns the stored image's metadata. <paramref name="content"/> must hold exactly
    /// <see cref="MapImageDto.Length"/> bytes, from its current position.
    /// </summary>
    Task<MapImageDto> AddOrGetAsync(MapImageDto image, Stream content, CancellationToken cancellationToken = default);

    /// <summary>An image's metadata, or null when there is none with that id.</summary>
    Task<MapImageDto?> GetInfoAsync(int id);

    /// <summary>The image with this hash that <paramref name="uploadedByPlayerId"/> uploaded, or null.</summary>
    Task<MapImageDto?> GetInfoByHashAsync(string hash, int uploadedByPlayerId);

    /// <summary>
    /// Opens an image's bytes for reading, or returns null when there is none with that id. The
    /// stream holds a database connection until it is disposed, so dispose it promptly. Don't call
    /// this inside a unit of work.
    /// </summary>
    Task<Stream?> OpenReadAsync(int id);

    /// <summary>Deletes an image and its entries in the uses index. Nothing checks whether a map uses it.</summary>
    Task DeleteAsync(int id);

    /// <summary>
    /// Who uses image <paramref name="imageId"/>: the owners of the library maps that place it and
    /// the tables with a scene that does. Read from the <c>MapImageUses</c> index that map saves
    /// (<see cref="IMapDal.SaveMapAsync"/>) and new scenes (<see cref="ISceneDal.AddSceneAsync"/>)
    /// keep, not from the documents.
    /// </summary>
    Task<MapImageUsesDto> GetUsesAsync(int imageId);
}
