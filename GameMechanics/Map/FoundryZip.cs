using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GameMechanics.Map;

/// <summary>A Foundry zip that can't be read; the message is for the user.</summary>
public sealed class FoundryZipFormatException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A scene in a Foundry zip, as the picker shows it: its display name (the scene's name,
/// else the file name without its extension), its entry path, and its image's entry path; or why it
/// can't be imported (the scene can't be used, or its image can't be told), reported when it is picked.</summary>
public sealed record FoundryZipScene(string Name, string Path, string? ImagePath, string? Error);

/// <summary>
/// A zip the GM picked that holds Foundry VTT scene exports (.json) and their images (design/
/// BATTLE_MAP.md "Foundry VTT scene JSON"): copied to a temporary file and read entry by entry as
/// streams, never extracted to a path. The scenes are listed with the image each gets or why it
/// has none; the zip stays open until it is disposed.
/// </summary>
public sealed class FoundryZip : IAsyncDisposable
{
    /// <summary>The largest zip accepted: 100 MB.</summary>
    public const long MaxFileBytes = 100L * 1024 * 1024;

    /// <summary>The most entries a zip may hold.</summary>
    public const int MaxEntries = 1000;

    /// <summary>The most the zip's .json files may add up to, read together: 100 MB.</summary>
    public const long MaxSceneBytes = 100L * 1024 * 1024;

    // What the zip's directory may take up (with the comment a zip can end in): plenty for MaxEntries
    private const long MaxDirectoryBytes = 1024 * 1024 + ushort.MaxValue;

    public const string NotReadableMessage = "That zip can't be read.";
    public const string EncryptedMessage = "That zip is encrypted: zip its files without a password and import them again.";

    public static string TooLargeMessage => $"Map zips can be at most {MaxFileBytes / (1024 * 1024)} MB.";
    public static string TooManyEntriesMessage => $"That zip holds more than {MaxEntries} files.";
    public static string ScenesTooLargeMessage => $"The zip's .json files can be at most {MaxSceneBytes / (1024 * 1024)} MB together.";

    /// <summary>The scenes the zip holds, in path order.</summary>
    public IReadOnlyList<FoundryZipScene> Scenes { get; }

    private readonly ZipArchive _archive;

    /// <summary>The readable entries by their normalized path: what the scenes and images name.</summary>
    private readonly Dictionary<string, ZipArchiveEntry> _entries;

    private FoundryZip(ZipArchive archive, Dictionary<string, ZipArchiveEntry> entries, IReadOnlyList<FoundryZipScene> scenes)
    {
        _archive = archive;
        _entries = entries;
        Scenes = scenes;
    }

    /// <summary>
    /// Copies the upload to a temporary file (at most <see cref="MaxFileBytes"/>, counting the
    /// bytes), opens it as a zip and lists its scenes with their images. Entries are only ever read
    /// as streams. Throws <see cref="FoundryZipFormatException"/> for a zip that can't be imported,
    /// disposing the temporary file; the zip keeps it until it is disposed otherwise.
    /// </summary>
    public static async Task<FoundryZip> OpenAsync(Stream upload, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(upload);
        var path = Path.Combine(Path.GetTempPath(), "threa-map-zip-" + Path.GetRandomFileName());
        var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            bufferSize: 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        ZipArchive? archive = null;
        try
        {
            var buffer = new byte[81920];
            long length = 0;
            int read;
            while ((read = await upload.ReadAsync(buffer, cancellationToken)) > 0)
            {
                length += read;
                if (length > MaxFileBytes)
                    throw new FoundryZipFormatException(TooLargeMessage);
                await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }
            await file.FlushAsync(cancellationToken);
            file.Position = 0;

            await CheckDirectorySizeAsync(file, cancellationToken);
            file.Position = 0;

            archive = new ZipArchive(file, ZipArchiveMode.Read);
            var entries = ScanEntries(archive);
            var byPath = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            foreach (var entry in entries)
                byPath[NormalizePath(entry.FullName)] = entry;
            var scenes = await ReadScenesAsync(entries, cancellationToken);
            return new FoundryZip(archive, byPath, scenes);
        }
        catch (InvalidDataException ex)
        {
            // A corrupt zip or entry reads as one "can't be read" message
            archive?.Dispose();
            file.Dispose();
            throw new FoundryZipFormatException(NotReadableMessage, ex);
        }
        catch
        {
            // The temporary file is the zip's until it opens; after that the archive disposes it
            archive?.Dispose();
            file.Dispose();
            throw;
        }
    }

    // ZipArchive makes an object for every entry in the directory before it can be asked how many
    // there are, so a zip made of directory entries is refused by the directory's size first. That
    // is measured to the end of the file: the counts and sizes a zip states needn't be true.
    private static async Task CheckDirectorySizeAsync(FileStream file, CancellationToken cancellationToken)
    {
        const int endRecordBytes = 22;
        var tail = new byte[Math.Min(file.Length, endRecordBytes + ushort.MaxValue)];
        file.Position = file.Length - tail.Length;
        await file.ReadExactlyAsync(tail, cancellationToken);
        var end = tail.AsSpan().LastIndexOf("PK\x05\x06"u8);
        if (end < 0 || end + endRecordBytes > tail.Length)
            throw new FoundryZipFormatException(NotReadableMessage);
        var directoryOffset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end + 16));
        // A zip this small needs no zip64 directory, whose real offset is elsewhere
        if (BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(end + 10)) == ushort.MaxValue
            || BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end + 12)) == uint.MaxValue
            || directoryOffset == uint.MaxValue)
            throw new FoundryZipFormatException(NotReadableMessage);
        if (file.Length - directoryOffset > MaxDirectoryBytes)
            throw new FoundryZipFormatException(TooManyEntriesMessage);
    }

    // The entries worth reading, in path order: directories, anything under __MACOSX and anything
    // with a ".." or a hidden segment are out; an encrypted entry or a nested archive is refused
    private static List<ZipArchiveEntry> ScanEntries(ZipArchive archive)
    {
        var all = archive.Entries.ToList();
        if (all.Count > MaxEntries)
            throw new FoundryZipFormatException(TooManyEntriesMessage);
        var entries = new List<ZipArchiveEntry>();
        foreach (var entry in all)
        {
            if (entry.IsEncrypted)
                throw new FoundryZipFormatException(EncryptedMessage);
            var path = NormalizePath(entry.FullName);
            if (path.Length == 0 || path.EndsWith("/", StringComparison.Ordinal)
                || path.Split('/').Any(segment => segment == ".." || (segment.Length > 0 && segment[0] == '.') || segment == "__MACOSX"))
                continue;
            if (NestedArchiveExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
                throw new FoundryZipFormatException($"That zip holds another archive ({path}): unzip it and import what it holds on its own.");
            entries.Add(entry);
        }
        return entries.OrderBy(entry => NormalizePath(entry.FullName), StringComparer.Ordinal).ToList();
    }

    private static readonly string[] NestedArchiveExtensions = [".zip", ".7z", ".rar", ".tar", ".gz"];

    // Treats "\" as "/" and drops "." segments
    private static string NormalizePath(string name) =>
        string.Join('/', name.Replace('\\', '/').Split('/').Where(segment => segment != "."));

    // Reads every .json as a scene, in path order: one that isn't a scene is skipped, one refused
    // for another reason is listed with that reason (the zip is refused when it has no other), and the bytes are counted
    // as they are read, never trusted from the zip's own sizes
    private static async Task<List<FoundryZipScene>> ReadScenesAsync(List<ZipArchiveEntry> entries, CancellationToken cancellationToken)
    {
        var images = entries.Where(IsImageEntry).ToList();
        var parsed = new List<ParsedScene>();
        var refused = new List<FoundryZipScene>();
        var left = MaxSceneBytes;
        foreach (var entry in entries.Where(entry => entry.FullName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
        {
            FoundryScene scene;
            var limit = Math.Min(UniversalVtt.MaxFileBytes, left);
            LimitedStream? limited = null;
            try
            {
                await using var entryStream = entry.Open();
                limited = new LimitedStream(entryStream, limit);
                scene = await FoundryScene.ParseAsync(limited, cancellationToken);
            }
            catch (InvalidDataException ex)
            {
                throw new FoundryZipFormatException(NotReadableMessage, ex);
            }
            catch (FileTooLargeException)
            {
                throw new FoundryZipFormatException(limit < UniversalVtt.MaxFileBytes ? ScenesTooLargeMessage : MapImportService.TooLargeMessage);
            }
            catch (FoundrySceneFormatException ex) when (ex.Message == FoundryScene.NotASceneMessage)
            {
                continue;
            }
            catch (FoundrySceneFormatException ex)
            {
                var refusedPath = NormalizePath(entry.FullName);
                refused.Add(new FoundryZipScene(FileBaseName(refusedPath), refusedPath, null, ex.Message));
                continue;
            }
            finally
            {
                // What isn't a scene counts too: it was read all the same
                left -= limited?.ReadCount ?? 0;
            }
            var path = NormalizePath(entry.FullName);
            var folder = FolderOf(path);
            parsed.Add(new ParsedScene(entry, path,
                !string.IsNullOrWhiteSpace(scene.Name) ? scene.Name : FileBaseName(path),
                scene.ImageName, scene.ImagePath, folder));
        }
        if (parsed.Count == 0)
            throw new FoundryZipFormatException(NoSceneMessage(entries, refused.FirstOrDefault()?.Error));

        var scenes = new List<FoundryZipScene>(parsed.Count);
        foreach (var scene in parsed)
        {
            var (imagePath, imageError) = ImageFor(scene, parsed, entries, images);
            scenes.Add(new FoundryZipScene(scene.Name, scene.Path, imagePath, imageError));
        }
        return [.. scenes.Concat(refused).OrderBy(scene => scene.Path, StringComparer.Ordinal)];
    }

    // The image for one scene: the one named by it (when several share the name, the one whose
    // folders agree most with the scene's path for it, then the one in the scene's own folder), else the zip's only image unless another scene names it, else the reason it has
    // none. A scene that names no image in a zip without one imports without an image, as the
    // loose .json does
    private static (string? ImagePath, string? ImageError) ImageFor(ParsedScene scene, IReadOnlyList<ParsedScene> all, List<ZipArchiveEntry> entries, List<ZipArchiveEntry> images)
    {
        if (scene.ImageName is { } imageName)
        {
            var named = entries
                .Where(entry => string.Equals(FileOf(NormalizePath(entry.FullName)), imageName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var matches = named.Where(IsImageEntry).Select(image => NormalizePath(image.FullName)).ToList();
            if (named.Count > 0 && matches.Count == 0)
                return (null, $"The scene's image ({imageName}) isn't a PNG, JPEG or WebP image.");
            if (matches.Count > 1)
            {
                var most = matches.Max(match => SharedSegments(match, scene.SceneImagePath));
                matches = matches.Where(match => SharedSegments(match, scene.SceneImagePath) == most).ToList();
            }
            if (matches.Count == 1)
                return (matches[0], null);
            if (matches.Count > 1)
            {
                var own = matches.Where(match => FolderOf(match) == scene.Folder).ToList();
                return own.Count == 1 ? (own[0], null) : (null, $"The zip holds several images named {imageName}.");
            }
        }
        if (images.Count == 1)
        {
            var only = NormalizePath(images[0].FullName);
            var namedByAnother = all.Any(other => !ReferenceEquals(other.Entry, scene.Entry)
                && string.Equals(other.ImageName, FileOf(only), StringComparison.OrdinalIgnoreCase));
            if (!namedByAnother)
                return (only, null);
        }
        return scene.ImageName != null
            ? (null, $"The zip doesn't hold the scene's image ({scene.ImageName}).")
            : images.Count switch
            {
                0 => (null, null),
                1 => (null, "The scene names no image, and the zip's only image is another scene's."),
                _ => (null, "The scene names no image and the zip holds several, so there is no telling which is the scene's.")
            };
    }

    private static string NoSceneMessage(List<ZipArchiveEntry> entries, string? refused)
    {
        if (refused is { } reason)
            return reason;
        if (entries.Any(entry => string.Equals(FileOf(NormalizePath(entry.FullName)), "module.json", StringComparison.OrdinalIgnoreCase)))
            return "That zip is a Foundry module (module.json): Foundry modules aren't supported.";
        var universalVtt = entries
            .Select(entry => NormalizePath(entry.FullName))
            .FirstOrDefault(path => UniversalVtt.Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase));
        return universalVtt != null
            ? $"That zip holds a Universal VTT file ({universalVtt}): unzip it and import the file on its own."
            : "That zip holds no Foundry scene.";
    }

    private static bool IsImageEntry(ZipArchiveEntry entry) =>
        MapImportFiles.ImageExtensions.Contains(Path.GetExtension(NormalizePath(entry.FullName)), StringComparer.OrdinalIgnoreCase);

    // The entry path's last segment, and its folder (empty at the top level)
    private static string FileOf(string path) => path[(path.LastIndexOf('/') + 1)..];
    private static string FolderOf(string path) => path.Contains('/') ? path[..path.LastIndexOf('/')] : string.Empty;

    /// <summary>The entry path's file name without its extension: the scene display name's last
    /// resort and the import's fallback name.</summary>
    internal static string FileBaseName(string path)
    {
        var name = FileOf(path);
        var dot = name.LastIndexOf('.');
        return dot <= 0 ? name : name[..dot];
    }

    // How many segments two paths have in common, counted from the file name back
    private static int SharedSegments(string path, string? other) =>
        path.Split('/').Reverse()
            .Zip((other ?? string.Empty).Split('/').Reverse(), (a, b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
            .TakeWhile(same => same).Count();

    private sealed record ParsedScene(ZipArchiveEntry Entry, string Path, string Name, string? ImageName, string? SceneImagePath, string Folder);

    /// <summary>Opens one of the zip's entries, by its normalized path, to read as a stream (the
    /// importers' use).</summary>
    internal Stream Open(string path)
    {
        if (!_entries.TryGetValue(path, out var entry))
            throw new InvalidOperationException($"The zip holds no entry {path}.");
        return entry.Open();
    }

    public async ValueTask DisposeAsync() => await _archive.DisposeAsync();
}
