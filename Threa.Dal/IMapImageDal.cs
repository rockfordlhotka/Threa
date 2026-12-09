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

    /// <summary>Deletes an image, its entries in the uses index and the portrait rows that point at it. Nothing checks whether a map uses it.</summary>
    Task DeleteAsync(int id);

    /// <summary>
    /// Who uses image <paramref name="imageId"/>: the owners of the library maps that place it,
    /// the tables with a scene that does, and the characters whose stored portrait it is. Read from the <c>MapImageUses</c> index that map saves
    /// (<see cref="IMapDal.SaveMapAsync"/>) and new scenes (<see cref="ISceneDal.AddSceneAsync"/>)
    /// keep, not from the documents.
    /// </summary>
    Task<MapImageUsesDto> GetUsesAsync(int imageId);

    /// <summary>
    /// Character <paramref name="characterId"/>'s stored portrait row (stage 23: a copy of a portrait from
    /// another site, or a failed try), or null when there is none.
    /// </summary>
    Task<CharacterPortraitDto?> GetPortraitAsync(int characterId);

    /// <summary>
    /// Records a portrait download for its character (a stored image, or a failure with a null
    /// <see cref="CharacterPortraitDto.ImageId"/>), replacing the character's row, but only while the
    /// character's portrait URL is still <see cref="CharacterPortraitDto.SourceUrl"/> and the image is still
    /// stored: returns false (writing nothing) when the URL has changed since, the character is gone or the
    /// image is. It deletes nothing: the copy a row replaced is the caller's to delete
    /// (<see cref="DeleteUnreferencedAsync"/>).
    /// </summary>
    Task<bool> SetPortraitAsync(CharacterPortraitDto portrait);

    /// <summary>
    /// Deletes character <paramref name="characterId"/>'s portrait row while it is still the row for
    /// <paramref name="sourceUrl"/> (one written for another URL meanwhile stays). Returns whether it was deleted.
    /// </summary>
    Task<bool> DeletePortraitAsync(int characterId, string sourceUrl);

    /// <summary>
    /// A guarded delete by id: deletes image <paramref name="imageId"/> only while no row refers to it (the
    /// <c>MapImageUses</c> index, any <c>CharacterPortraits</c> row) and, with <paramref name="portraitCopyOnly"/>,
    /// only if it is marked <see cref="MapImageDto.PortraitCopy"/>; the check and the delete are one statement, so
    /// nothing can start using it in between. Which images should go is the caller's rule (GameMechanics'
    /// <c>PortraitCopies</c>). Returns whether it was deleted.
    /// </summary>
    Task<bool> DeleteUnreferencedAsync(int imageId, bool portraitCopyOnly);

    /// <summary>
    /// Marks image <paramref name="imageId"/> as uploaded, not only a portrait copy (an upload of the same bytes).
    /// Throws <see cref="NotFoundException"/> when there is no such image.
    /// </summary>
    Task KeepAsUploadAsync(int imageId);

    /// <summary>
    /// The portrait copies player <paramref name="playerId"/> has stored, leaving out
    /// <paramref name="exceptImageId"/> (the copy a new download would replace).
    /// </summary>
    Task<PortraitCopyUsageDto> GetPortraitCopyUsageAsync(int playerId, int? exceptImageId = null);
}
