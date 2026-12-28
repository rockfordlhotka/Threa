using System;
using System.Collections.Generic;
using System.Linq;

namespace GameMechanics.Map;

/// <summary>
/// What the map pages' import chooser made of the files the GM picked: a Foundry VTT scene's
/// .json chosen together with its image, a zip of them alone, or a Universal VTT file alone.
/// Pure, so the pages and the tests ask the same question the same way.
/// </summary>
public static class MapImportFiles
{
    /// <summary>File endings the format goes by (a Foundry scene's .json included).</summary>
    public static readonly string[] MapExtensions = [.. UniversalVtt.Extensions, ".json"];

    /// <summary>Image file endings the chooser accepts alongside a Foundry scene.</summary>
    public static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".webp"];

    public const string NoMapFileMessage = "Choose a map file (.dd2vtt, .uvtt, .df2vtt, a Foundry scene's .json or a zip of them).";
    public const string TooManyMapFilesMessage = "Choose one map file at a time.";
    public const string TooManyImagesMessage = "Choose one image for the scene.";
    public const string ImageWithVttMessage = "That map file has its own image: choose it alone.";
    public const string ZipWithOthersMessage = "Choose the zip file alone.";

    /// <summary>
    /// Reads the picked file names: exactly one map file and at most one image, an image only
    /// with a Foundry scene's .json, or a zip alone. Returns the index of the map file, the index
    /// of the image or null, whether the map file is a Foundry scene and whether it is a zip; or
    /// the error for the user.
    /// </summary>
    public static MapImportChoice Choose(IReadOnlyList<string> fileNames)
    {
        if (fileNames.Any(IsZip))
            return fileNames.Count > 1
                ? MapImportChoice.Refused(ZipWithOthersMessage)
                : new MapImportChoice(0, null, false, true, null);
        var maps = fileNames.Select((name, index) => (name, index)).Where(f => IsMapFile(f.name)).ToList();
        if (maps.Count == 0)
            return MapImportChoice.Refused(NoMapFileMessage);
        if (maps.Count > 1)
            return MapImportChoice.Refused(TooManyMapFilesMessage);
        var images = fileNames.Select((name, index) => (name, index)).Where(f => IsImage(f.name)).ToList();
        if (images.Count > 1)
            return MapImportChoice.Refused(TooManyImagesMessage);
        var map = maps[0];
        var foundry = map.name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        if (images.Count == 1 && !foundry)
            return MapImportChoice.Refused(ImageWithVttMessage);
        return new MapImportChoice(map.index, images.Count == 1 ? images[0].index : null, foundry, false, null);
    }

    private static bool IsMapFile(string name) => MapExtensions.Any(extension => name.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

    private static bool IsZip(string name) => name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    private static bool IsImage(string name) => ImageExtensions.Any(extension => name.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
}

/// <summary>What <see cref="MapImportFiles.Choose"/> made of the picked files: the index of the
/// map file, the index of its image (null when none was chosen), whether the map file is a Foundry
/// VTT scene and whether it is a zip holding scenes and their images; or the error for the user.</summary>
public sealed record MapImportChoice(int MapFileIndex, int? ImageFileIndex, bool IsFoundryScene, bool IsZip, string? Error)
{
    public bool Success => Error == null;

    internal static MapImportChoice Refused(string error) => new(-1, null, false, false, error);
}
