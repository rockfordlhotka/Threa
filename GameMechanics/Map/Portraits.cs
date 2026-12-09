using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using GameMechanics.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

// Stored portraits (design/BATTLE_MAP.md "Built (stage 23)"; Rocky 2026-12-08): the canvas can't draw a
// portrait from a site that doesn't allow cross-origin use (WebGL), so a character's portrait from another
// site is downloaded once (PortraitFetcher, safely) and stored as a map image (MapImageService's streams,
// sniffing and caps); the map draws the stored copy. A failed download keeps the URL: the token shows
// initials, as before.

/// <summary>Which portrait URLs are on another site (and so downloaded for the map).</summary>
public static class PortraitUrls
{
    /// <summary>
    /// Whether <paramref name="url"/> is an absolute http or https address: another site's (a path on this
    /// site, a data: URL or nothing isn't). An absolute URL to this site is treated as another's.
    /// </summary>
    public static bool IsOutside(string? url) =>
        !string.IsNullOrWhiteSpace(url)
        && Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}

/// <summary>What <see cref="PortraitStore.StoreAsync"/> did.</summary>
public enum PortraitStoreResult
{
    /// <summary>The character is gone.</summary>
    NotFound,

    /// <summary>Its portrait isn't on another site (none, a path on this site): nothing to download.</summary>
    NotOutside,

    /// <summary>A copy of its current portrait is stored already.</summary>
    AlreadyStored,

    /// <summary>The last try for this URL failed less than <see cref="PortraitStore.RetryAfter"/> ago.</summary>
    RecentlyFailed,

    /// <summary>Downloaded and stored: the maps at its tables were told.</summary>
    Stored,

    /// <summary>The download was refused or failed (recorded; the token shows initials).</summary>
    Failed,

    /// <summary>
    /// Not stored: the player's portrait copies are at <see cref="PortraitStore.MaxCopiesPerPlayer"/> or
    /// <see cref="PortraitStore.MaxCopyBytesPerPlayer"/> (recorded as a failure).
    /// </summary>
    OverLimit,

    /// <summary>The portrait URL changed while it downloaded: nothing recorded.</summary>
    Changed
}

/// <summary>
/// Downloads a character's portrait from another site and stores it as a map image
/// (design/BATTLE_MAP.md "Built (stage 23)"): once per URL; a failed try is recorded and tried again only
/// after <see cref="RetryAfter"/>. The image is stored as the character's player's (its uploader), so the
/// player may always see it; who else may see it is <see cref="Security.AccessChecks.CanReadMapImageAsync"/>'s.
/// A server-side service (the download queue runs it in a scope of its own, with no user): it reads and writes
/// through the DALs, never a business object.
/// </summary>
public sealed class PortraitStore
{
    /// <summary>How long a failed download is left before the same URL is tried again.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromHours(24);

    /// <summary>
    /// The most portrait copies one player's characters may have stored (review of #328; for Rocky). Each
    /// character has at most one (a new copy replaces the old, which is deleted), so this bounds a player
    /// with many characters, or a GM with many NPCs.
    /// </summary>
    public const int MaxCopiesPerPlayer = 200;

    /// <summary>The most bytes of portrait copies one player's characters may have stored: 200 MB (for Rocky).</summary>
    public const long MaxCopyBytesPerPlayer = 200L * 1024 * 1024;

    private readonly ICharacterDal _characters;
    private readonly IMapImageDal _images;
    private readonly ITableDal _tables;
    private readonly MapImageService _imageService;
    private readonly PortraitFetcher _fetcher;
    private readonly ILogger<PortraitStore> _logger;
    private readonly IMapUpdateService? _updates;

    public PortraitStore(ICharacterDal characters, IMapImageDal images, ITableDal tables, MapImageService imageService,
        PortraitFetcher fetcher, ILogger<PortraitStore>? logger = null, IMapUpdateService? updates = null)
    {
        _characters = characters;
        _images = images;
        _tables = tables;
        _imageService = imageService;
        _fetcher = fetcher;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<PortraitStore>.Instance;
        _updates = updates;
    }

    /// <summary>
    /// Downloads and stores character <paramref name="characterId"/>'s portrait if it is on another site
    /// and isn't stored yet (nor failed lately), then tells the maps at its tables to fetch their views again.
    /// </summary>
    public async Task<PortraitStoreResult> StoreAsync(int characterId, CancellationToken cancellationToken = default)
    {
        Character character;
        try
        {
            character = await _characters.GetCharacterAsync(characterId);
        }
        catch (NotFoundException)
        {
            return PortraitStoreResult.NotFound;
        }
        var url = character.ImageUrl ?? string.Empty;
        var existing = await _images.GetPortraitAsync(characterId);
        if (!PortraitUrls.IsOutside(url))
        {
            // The row and copy of the portrait it had before go (review of #328: nothing is left behind)
            if (existing != null && await _images.DeletePortraitAsync(characterId, existing.SourceUrl) && existing.ImageId is { } old)
                await PortraitCopies.DeleteIfUnusedAsync(_images, old);
            return PortraitStoreResult.NotOutside;
        }
        if (existing != null && existing.SourceUrl == url)
        {
            // A copy that is gone (review of #328) isn't stored: downloaded again
            if (existing.ImageId is { } id && await _images.GetInfoAsync(id) != null)
                return PortraitStoreResult.AlreadyStored;
            if (existing.ImageId == null && DateTime.UtcNow - existing.AttemptedAt < RetryAfter)
                return PortraitStoreResult.RecentlyFailed;
        }

        // The player's copies (the one this replaces aside) stay under the caps
        var usage = await _images.GetPortraitCopyUsageAsync(character.PlayerId, existing?.ImageId);
        if (usage.Count >= MaxCopiesPerPlayer || usage.Bytes >= MaxCopyBytesPerPlayer)
        {
            _logger.LogInformation("Character {CharacterId}'s portrait wasn't downloaded: its player has {Count} portrait copies ({Bytes} bytes)",
                characterId, usage.Count, usage.Bytes);
            if (!await RecordAsync(characterId, url, null))
                return PortraitStoreResult.Changed;
            await ReplacedAsync(existing, null);
            return PortraitStoreResult.OverLimit;
        }

        int? imageId = null;
        var overLimit = false;
        try
        {
            var stored = await _fetcher.DownloadAsync(url,
                (body, token) => _imageService.StoreAsync(body, character.PlayerId, portraitCopy: true, token), cancellationToken);
            if (stored.Image is { } image)
            {
                imageId = image.Id;
                if (!stored.AlreadyStored && usage.Bytes + image.Length > MaxCopyBytesPerPlayer)
                {
                    _logger.LogInformation("Character {CharacterId}'s portrait wasn't kept: its player's portrait copies would pass {Max} bytes",
                        characterId, MaxCopyBytesPerPlayer);
                    await PortraitCopies.DeleteIfUnusedAsync(_images, image.Id);
                    imageId = null;
                    overLimit = true;
                }
            }
            else
            {
                _logger.LogInformation("Character {CharacterId}'s portrait wasn't stored: {Reason}", characterId, stored.Error);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Every failure is recorded (review of #328): a body cut off mid-stream, a resolver's error, the
            // database; otherwise the next view would ask again every few minutes
            _logger.LogInformation(ex, "Character {CharacterId}'s portrait wasn't downloaded: {Reason}", characterId, ex.Message);
        }

        if (!await RecordAsync(characterId, url, imageId))
        {
            // Not written: the copy just stored is nobody's
            if (imageId is { } orphan)
                await PortraitCopies.DeleteIfUnusedAsync(_images, orphan);
            // The portrait changed meanwhile, or the copy was deleted meanwhile (review of #328: a copy shared
            // with a character deleted while this downloaded): then this try is a failure, tried again later
            if (imageId == null || !await StillUrlAsync(characterId, url) || !await RecordAsync(characterId, url, null))
                return PortraitStoreResult.Changed;
            await ReplacedAsync(existing, null);
            return PortraitStoreResult.Failed;
        }
        await ReplacedAsync(existing, imageId);
        if (imageId == null)
            return overLimit ? PortraitStoreResult.OverLimit : PortraitStoreResult.Failed;
        // The maps at its tables draw the copy now
        foreach (var table in await _tables.GetTablesForCharacterAsync(characterId))
            _updates?.CharactersChanged(table.Id);
        return PortraitStoreResult.Stored;
    }

    // The try for this URL (a stored image, or a failure with none), while the portrait is still that URL
    private Task<bool> RecordAsync(int characterId, string url, int? imageId) =>
        _images.SetPortraitAsync(new CharacterPortraitDto
        {
            CharacterId = characterId,
            SourceUrl = url,
            ImageId = imageId,
            AttemptedAt = DateTime.UtcNow
        });

    // The copy of the portrait row a new one replaced goes, once nothing else uses it (review of #328)
    private async Task ReplacedAsync(CharacterPortraitDto? before, int? now)
    {
        if (before?.ImageId is { } old && old != now)
            await PortraitCopies.DeleteIfUnusedAsync(_images, old);
    }

    private async Task<bool> StillUrlAsync(int characterId, string url)
    {
        try
        {
            return (await _characters.GetCharacterAsync(characterId)).ImageUrl == url;
        }
        catch (NotFoundException)
        {
            return false;
        }
    }
}

/// <summary>
/// When a portrait copy goes (design/BATTLE_MAP.md "Built (stage 23)"; review of #328: the rule is
/// GameMechanics', the DAL only stores, reads and deletes): an image downloaded as a portrait
/// (<see cref="MapImageDto.PortraitCopy"/>; an upload of the same bytes is a GM's map art and stays) that no
/// character's current portrait, map or scene uses. Called when a portrait row is replaced or removed, a
/// character is deleted, or a copy just stored isn't kept.
/// </summary>
public static class PortraitCopies
{
    /// <summary>Deletes image <paramref name="imageId"/> if it is a portrait copy nothing uses; returns whether it went.</summary>
    public static async Task<bool> DeleteIfUnusedAsync(IMapImageDal images, int imageId)
    {
        if (await images.GetInfoAsync(imageId) is not { PortraitCopy: true })
            return false;
        var uses = await images.GetUsesAsync(imageId);
        if (uses.MapOwnerIds.Count > 0 || uses.SceneTableIds.Count > 0 || uses.PortraitCharacterIds.Count > 0)
            return false;
        // The DAL's guard checks again in the same statement as the delete (any row referring to it, a
        // portrait row for an old URL too), so a use that starts in between keeps it
        return await images.DeleteUnreferencedAsync(imageId, portraitCopyOnly: true);
    }
}

/// <summary>Asks for a character's portrait from another site to be downloaded and stored (in the background).</summary>
public interface IPortraitDownloads
{
    /// <summary>
    /// Asks for character <paramref name="characterId"/>'s portrait (<paramref name="imageUrl"/>, its URL now)
    /// to be stored, if it is on another site, and for the copy of a portrait it had before to be removed.
    /// Returns at once; repeated asks for the same URL within a few minutes are ignored, except a save's
    /// (<paramref name="portraitChanged"/>: the player set it, perhaps back to a URL asked for a moment ago).
    /// </summary>
    void Request(int characterId, string? imageUrl, bool portraitChanged = false);
}

/// <summary>
/// The background queue behind <see cref="IPortraitDownloads"/> (a singleton): one download at a time, each
/// in a scope of its own (<see cref="PortraitStore"/>); a full queue drops the ask (the next view asks again).
/// Asked when a character's portrait is set to another site's (<see cref="CharacterEdit"/>'s save) and,
/// for characters that had one before stage 23, when a scene with their token is viewed (<see cref="SceneView"/>).
/// </summary>
public sealed class PortraitDownloadQueue : IPortraitDownloads, IDisposable
{
    /// <summary>Asks for the same character and URL within this time are ignored.</summary>
    public static readonly TimeSpan QuietTime = TimeSpan.FromMinutes(10);

    private const int Capacity = 256;

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<PortraitDownloadQueue> _logger;
    private readonly Channel<int> _queue = Channel.CreateBounded<int>(new BoundedChannelOptions(Capacity)
    {
        // Wait, not DropWrite: in a drop mode TryWrite reports true for an ask it drops (the character would
        // stay "queued" for good); with Wait it reports false and the ask is undone (Request never waits)
        FullMode = BoundedChannelFullMode.Wait,
        SingleReader = true
    });
    private readonly ConcurrentDictionary<int, byte> _queued = new();
    private readonly ConcurrentDictionary<(int CharacterId, string Url), DateTime> _asked = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lock = new();
    private Task? _worker;

    public PortraitDownloadQueue(IServiceScopeFactory scopes, ILogger<PortraitDownloadQueue>? logger = null)
    {
        _scopes = scopes;
        // Optional: a host built without logging (some tests) still saves characters
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<PortraitDownloadQueue>.Instance;
    }

    public void Request(int characterId, string? imageUrl, bool portraitChanged = false)
    {
        if (_stop.IsCancellationRequested)
            return;
        var now = DateTime.UtcNow;
        // A portrait that isn't another site's is asked for too: the copy of the one before is removed
        var key = (characterId, PortraitUrls.IsOutside(imageUrl) ? imageUrl!.Trim() : string.Empty);
        // A save that changed the portrait isn't held back by the quiet time (review of #328): the URL may be
        // one asked for minutes ago, set back, whose row and copy must follow it
        if (!portraitChanged && _asked.TryGetValue(key, out var at) && now - at < QuietTime)
            return;
        if (_asked.Count > 4 * Capacity)
        {
            foreach (var old in _asked.Where(a => now - a.Value >= QuietTime).Select(a => a.Key).ToList())
                _asked.TryRemove(old, out _);
        }
        if (_queued.TryAdd(characterId, 0))
        {
            if (!_queue.Writer.TryWrite(characterId))
            {
                // The queue is full: not asked (review of #328), so the next view asks again
                _queued.TryRemove(characterId, out _);
                return;
            }
        }
        // Asked only once it is queued (or the character already is: its turn reads the URL then)
        _asked[key] = now;
        lock (_lock)
        {
            if (_worker == null)
            {
                // Not the first caller's execution context (its user, an ambient unit of work): the worker
                // runs on its own, each download in a scope of its own (review of #328)
                using (ExecutionContext.SuppressFlow())
                    _worker = Task.Run(WorkAsync);
            }
        }
    }

    private async Task WorkAsync()
    {
        try
        {
            await foreach (var characterId in _queue.Reader.ReadAllAsync(_stop.Token))
            {
                _queued.TryRemove(characterId, out _);
                try
                {
                    await using var scope = _scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<PortraitStore>().StoreAsync(characterId, _stop.Token);
                }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Storing character {CharacterId}'s portrait failed", characterId);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _queue.Writer.TryComplete();
    }
}
