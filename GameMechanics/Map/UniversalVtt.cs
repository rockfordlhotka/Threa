using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>A point in a Universal VTT file, in grid squares (before the map origin is taken off).</summary>
public readonly record struct UvttPoint(double X, double Y);

/// <summary>A portal: a door when closed, a window (blocks movement, not sight) when open.</summary>
public sealed record UvttPortal(UvttPoint A, UvttPoint B, bool Closed);

/// <summary>A light: range in grid squares, color as the file has it (AARRGGBB).</summary>
public sealed record UvttLight(UvttPoint Position, double Range, double Intensity, string? Color, bool Shadows);

/// <summary>What a Universal VTT file (<c>.dd2vtt</c>, <c>.uvtt</c>, <c>.df2vtt</c>) holds.</summary>
public sealed class UniversalVttMap
{
    public UvttPoint Origin { get; init; }
    public double WidthSquares { get; init; }
    public double HeightSquares { get; init; }
    public double PixelsPerGrid { get; init; }
    public IReadOnlyList<IReadOnlyList<UvttPoint>> Walls { get; init; } = [];
    public IReadOnlyList<IReadOnlyList<UvttPoint>> ObjectWalls { get; init; } = [];
    public IReadOnlyList<UvttPortal> Portals { get; init; } = [];
    public IReadOnlyList<UvttLight> Lights { get; init; } = [];
    public bool BakedLighting { get; init; }

    /// <summary>The ambient light color (AARRGGBB), if the file gives one.</summary>
    public string? AmbientLight { get; init; }

    /// <summary>The image's bytes (PNG, WebP or JPEG; the upload sniffs which).</summary>
    public byte[] Image { get; init; } = [];
}

/// <summary>A Universal VTT file that can't be read; the message is for the user.</summary>
public sealed class UniversalVttFormatException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>What an import put on the map.</summary>
public sealed record UniversalVttImportSummary(
    int Walls, int ObjectWalls, int Doors, int Windows, int Lights, bool Merged, int ReplacedWalls, int ReplacedLights)
{
    /// <summary>The summary as the map pages show it.</summary>
    public string Describe()
    {
        var parts = new List<string>
        {
            $"{Walls} wall{(Walls == 1 ? "" : "s")}",
            $"{ObjectWalls} object outline{(ObjectWalls == 1 ? "" : "s")}",
            $"{Doors} door{(Doors == 1 ? "" : "s")}",
            $"{Windows} window{(Windows == 1 ? "" : "s")}",
            $"{Lights} light{(Lights == 1 ? "" : "s")}"
        };
        var text = "Imported the image, grid, " + string.Join(", ", parts) + ".";
        if (Merged)
            text += $" Replaced {ReplacedWalls} imported wall{(ReplacedWalls == 1 ? "" : "s")} and {ReplacedLights} imported light{(ReplacedLights == 1 ? "" : "s")}; what was added in Threa is kept.";
        if (Walls + ObjectWalls + Doors + Windows == 0)
            text += " The file has no walls: draw them in Threa.";
        return text;
    }
}

/// <summary>
/// Universal VTT, the battle map interchange format (design/BATTLE_MAP.md "Formats"): reading a
/// file, and putting what it holds on a map's document. Coordinates in the file are grid squares;
/// a map's are grid squares from the map origin, so the origin is taken off.
/// </summary>
public static class UniversalVtt
{
    /// <summary>The largest file accepted (a 30 MB image is 40 MB of base64).</summary>
    public const long MaxFileBytes = 48L * 1024 * 1024;

    /// <summary>File name endings the format goes by.</summary>
    public static readonly string[] Extensions = [".dd2vtt", ".uvtt", ".df2vtt"];

    public const string NotAMapFileMessage = "That isn't a Universal VTT map file (.dd2vtt, .uvtt or .df2vtt).";

    /// <summary>
    /// Reads a Universal VTT file. Unknown keys are ignored and every section but the image and the
    /// resolution may be missing. Throws <see cref="UniversalVttFormatException"/> when it can't.
    /// </summary>
    public static async Task<UniversalVttMap> ParseAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        JsonDocument document;
        try
        {
            document = await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { AllowTrailingCommas = true }, cancellationToken);
        }
        catch (JsonException ex)
        {
            throw new UniversalVttFormatException(NotAMapFileMessage, ex);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new UniversalVttFormatException(NotAMapFileMessage);
            if (!root.TryGetProperty("resolution", out var resolution) || resolution.ValueKind != JsonValueKind.Object)
                throw new UniversalVttFormatException("The map file has no grid (resolution).");

            var size = Point(resolution, "map_size");
            var ppg = Number(resolution, "pixels_per_grid");
            if (size is not { } mapSize || mapSize.X <= 0 || mapSize.Y <= 0 || ppg is not > 0)
                throw new UniversalVttFormatException("The map file's grid (resolution) is incomplete.");

            var image = ImageBytes(root);

            var environment = root.TryGetProperty("environment", out var env) && env.ValueKind == JsonValueKind.Object ? env : default;
            return new UniversalVttMap
            {
                Origin = Point(resolution, "map_origin") ?? default,
                WidthSquares = mapSize.X,
                HeightSquares = mapSize.Y,
                PixelsPerGrid = ppg.Value,
                Walls = Polylines(root, "line_of_sight"),
                ObjectWalls = Polylines(root, "objects_line_of_sight"),
                Portals = Portals(root),
                Lights = Lights(root),
                BakedLighting = environment.ValueKind == JsonValueKind.Object
                    && environment.TryGetProperty("baked_lighting", out var baked) && baked.ValueKind == JsonValueKind.True,
                AmbientLight = environment.ValueKind == JsonValueKind.Object && environment.TryGetProperty("ambient_light", out var ambient)
                    && ambient.ValueKind == JsonValueKind.String ? ambient.GetString() : null,
                Image = image
            };
        }
    }

    /// <summary>
    /// Puts what <paramref name="file"/> holds on <paramref name="document"/>: the grid from the
    /// file, the stored image <paramref name="imageId"/> as the background, its walls, doors and
    /// lights (marked imported), and its ambient light. Merging into a map that already has
    /// imported walls and lights replaces them; walls, lights, regions, notes and layers added in
    /// Threa are kept. The grid's meters per square is kept.
    /// </summary>
    public static UniversalVttImportSummary ApplyTo(
        MapDocumentDto document, UniversalVttMap file, int imageId, int imageWidthPixels, int imageHeightPixels, bool merged)
    {
        var ppg = file.PixelsPerGrid;
        document.Grid = new MapGridDto
        {
            Kind = MapGridKind.Square,
            WidthSquares = Squares(file.WidthSquares),
            HeightSquares = Squares(file.HeightSquares),
            PixelsPerSquare = ppg,
            // The image's top-left is the map origin
            OffsetX = 0,
            OffsetY = 0,
            MetersPerSquare = document.Grid?.MetersPerSquare is > 0 ? document.Grid.MetersPerSquare : new MapGridDto().MetersPerSquare
        };
        document.BakedLighting = file.BakedLighting;
        if (file.AmbientLight is { } ambient && AmbientFromHex(ambient) is { } level)
            document.AmbientLight = level;

        // The background: the image at the origin, its size in squares
        var backgroundLayer = Layer(document, MapLayerKind.Background, "Background", visibleToPlayers: true, orderIfNew: MinOrder(document) - 1);
        var background = document.Images.FirstOrDefault(i => i.LayerId == backgroundLayer.Id);
        if (background == null)
        {
            background = new MapImagePlacementDto { Id = Guid.NewGuid(), LayerId = backgroundLayer.Id };
            document.Images.Add(background);
        }
        background.ImageId = imageId;
        background.X = 0;
        background.Y = 0;
        background.Width = imageWidthPixels / ppg;
        background.Height = imageHeightPixels / ppg;
        background.Rotation = 0;

        // A re-imported wall where an imported one was keeps what the GM set on it (a door made
        // secret or locked, cover on an object, a one-way wall) and its id
        var previous = new Dictionary<(long, long, long, long), MapWallDto>();
        foreach (var old in document.Walls.Where(w => w.Imported))
            previous.TryAdd(EndsKey(old.A, old.B), old);
        var replacedWalls = document.Walls.RemoveAll(w => w.Imported);
        // A re-imported light where the file put an imported one before (stage 12) keeps its id (a trigger
        // names it) and what the GM set on it: where it is now (moved), name, cone, on/off, flicker, layer
        // (several at one place are matched in the order they were imported)
        var previousLights = new Dictionary<(long, long), Queue<MapLightDto>>();
        foreach (var old in document.Lights.Where(l => l.Imported))
        {
            var key = PointKey(old.ImportedAt ?? old.Position);
            if (!previousLights.TryGetValue(key, out var queue))
                previousLights[key] = queue = new Queue<MapLightDto>();
            queue.Enqueue(old);
        }
        var replacedLightIds = document.Lights.Where(l => l.Imported).Select(l => l.Id).ToHashSet();
        var replacedLights = document.Lights.RemoveAll(l => l.Imported);

        var hasGeometry = file.Walls.Count + file.ObjectWalls.Count + file.Portals.Count > 0;
        var wallLayer = hasGeometry ? Layer(document, MapLayerKind.Walls, "Walls", visibleToPlayers: false, orderIfNew: MaxOrder(document) + 1) : null;
        int walls = 0, objects = 0, doors = 0, windows = 0;
        foreach (var line in file.Walls)
            walls += AddPolyline(document, wallLayer!, file.Origin, line, isObject: false);
        foreach (var line in file.ObjectWalls)
            objects += AddPolyline(document, wallLayer!, file.Origin, line, isObject: true);
        foreach (var portal in file.Portals)
        {
            var wall = Wall(wallLayer!, file.Origin, portal.A, portal.B);
            if (wall == null)
                continue;
            if (portal.Closed)
            {
                wall.Door = MapDoorKind.Door;
                wall.DoorState = MapDoorState.Closed;
                doors++;
            }
            else
            {
                // An open portal is a window: it blocks movement, not sight or light
                wall.Sight = MapWallRestriction.None;
                wall.Light = MapWallRestriction.None;
                windows++;
            }
            document.Walls.Add(KeepGmSettings(wall, previous));
        }
        foreach (var wall in document.Walls.Where(w => w.Imported).ToList())
            KeepGmSettings(wall, previous);

        var lightLayer = file.Lights.Count > 0 ? Layer(document, MapLayerKind.Lights, "Lights", visibleToPlayers: false, orderIfNew: MaxOrder(document) + 1) : null;
        foreach (var light in file.Lights)
        {
            if (light.Range <= 0)
                continue;
            var added = new MapLightDto
            {
                Id = Guid.NewGuid(),
                LayerId = lightLayer!.Id,
                Position = Relative(file.Origin, light.Position),
                // The file gives one range: bright out to half of it, dim to all of it
                BrightRadius = light.Range / 2,
                DimRadius = light.Range,
                Color = CssColor(light.Color) ?? "#FFFFFF",
                BlockedByWalls = light.Shadows,
                Imported = true
            };
            added.ImportedAt = new MapPointDto { X = added.Position.X, Y = added.Position.Y };
            if (previousLights.TryGetValue(PointKey(added.Position), out var matches) && matches.TryDequeue(out var old))
            {
                added.Id = old.Id;
                added.Position = new MapPointDto { X = old.Position.X, Y = old.Position.Y };
                added.Name = old.Name;
                added.Angle = old.Angle;
                added.Rotation = old.Rotation;
                added.On = old.On;
                added.Flicker = old.Flicker;
                if (document.Layers.Any(l => l.Id == old.LayerId))
                    added.LayerId = old.LayerId;
            }
            document.Lights.Add(added);
        }
        // Region triggers stop naming the imported lights the file no longer has (as deleting one does)
        replacedLightIds.ExceptWith(document.Lights.Select(l => l.Id));
        foreach (var trigger in document.Regions.SelectMany(r => r.Triggers).Where(t => t.LightId is { } id && replacedLightIds.Contains(id)))
            trigger.LightId = null;

        return new UniversalVttImportSummary(walls, objects, doors, windows, document.Lights.Count(l => l.Imported),
            merged, replacedWalls, replacedLights);
    }

    /// <summary>
    /// The ambient light level (0 dark .. 1 daylight) of an AARRGGBB color: its brightness
    /// (luminance) times its alpha. Null when it isn't a color.
    /// </summary>
    public static double? AmbientFromHex(string aarrggbb)
    {
        if (Argb(aarrggbb) is not { } c)
            return null;
        var luminance = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
        return Math.Round(Math.Clamp(luminance * c.A / 255.0, 0, 1), 3);
    }

    /// <summary>A file color (AARRGGBB, alpha first, no #) as CSS <c>#RRGGBB</c>; null when it isn't one.</summary>
    public static string? CssColor(string? aarrggbb) =>
        aarrggbb != null && Argb(aarrggbb) is { } c ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : null;

    private static (int A, int R, int G, int B)? Argb(string value)
    {
        var hex = value.Trim().TrimStart('#');
        if (hex.Length == 6)
            hex = "ff" + hex;
        if (hex.Length != 8 || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var argb))
            return null;
        return ((int)(argb >> 24) & 0xFF, (int)(argb >> 16) & 0xFF, (int)(argb >> 8) & 0xFF, (int)argb & 0xFF);
    }

    // The same two ends either way round, to a thousandth of a square
    private static (long, long, long, long) EndsKey(MapPointDto a, MapPointDto b)
    {
        var p = (X: (long)Math.Round(a.X * 1000), Y: (long)Math.Round(a.Y * 1000));
        var q = (X: (long)Math.Round(b.X * 1000), Y: (long)Math.Round(b.Y * 1000));
        return p.X < q.X || (p.X == q.X && p.Y <= q.Y) ? (p.X, p.Y, q.X, q.Y) : (q.X, q.Y, p.X, p.Y);
    }

    // A point to a thousandth of a square
    private static (long, long) PointKey(MapPointDto p) => ((long)Math.Round(p.X * 1000), (long)Math.Round(p.Y * 1000));

    // Copies the GM's settings from the imported wall that had these ends before (once)
    private static MapWallDto KeepGmSettings(MapWallDto wall, Dictionary<(long, long, long, long), MapWallDto> previous)
    {
        var key = EndsKey(wall.A, wall.B);
        if (!previous.Remove(key, out var old))
            return wall;
        wall.Id = old.Id;
        wall.Move = old.Move;
        wall.Sight = old.Sight;
        wall.Light = old.Light;
        wall.Direction = old.Direction;
        wall.Door = old.Door;
        wall.DoorState = old.DoorState;
        wall.Cover = old.Cover;
        return wall;
    }

    private static int Squares(double size) => Math.Clamp((int)Math.Ceiling(Math.Round(size, 3)), 1, MapEdit.MaxSquares);

    private static int MinOrder(MapDocumentDto document) => document.Layers.Count == 0 ? 0 : document.Layers.Min(l => l.Order);
    internal static int MaxOrder(MapDocumentDto document) => document.Layers.Count == 0 ? 0 : document.Layers.Max(l => l.Order);

    // The first layer of a kind, added if the map has none
    internal static MapLayerDto Layer(MapDocumentDto document, MapLayerKind kind, string name, bool visibleToPlayers, int orderIfNew)
    {
        var layer = document.Layers.Where(l => l.Kind == kind).OrderBy(l => l.Order).FirstOrDefault();
        if (layer != null)
            return layer;
        layer = new MapLayerDto { Id = Guid.NewGuid(), Name = name, Kind = kind, VisibleToPlayers = visibleToPlayers, Order = orderIfNew };
        document.Layers.Add(layer);
        return layer;
    }

    private static int AddPolyline(MapDocumentDto document, MapLayerDto layer, UvttPoint origin, IReadOnlyList<UvttPoint> line, bool isObject)
    {
        var added = 0;
        for (int i = 1; i < line.Count; i++)
        {
            if (Wall(layer, origin, line[i - 1], line[i]) is not { } wall)
                continue;
            wall.IsObject = isObject;
            document.Walls.Add(wall);
            added++;
        }
        return added;
    }

    // A wall from a to b, or null for a zero-length one
    private static MapWallDto? Wall(MapLayerDto layer, UvttPoint origin, UvttPoint a, UvttPoint b)
    {
        if (Math.Abs(a.X - b.X) < 1e-9 && Math.Abs(a.Y - b.Y) < 1e-9)
            return null;
        return new MapWallDto
        {
            Id = Guid.NewGuid(),
            LayerId = layer.Id,
            A = Relative(origin, a),
            B = Relative(origin, b),
            Imported = true
        };
    }

    private static MapPointDto Relative(UvttPoint origin, UvttPoint p) => new() { X = p.X - origin.X, Y = p.Y - origin.Y };

    private static byte[] ImageBytes(JsonElement root)
    {
        if (!root.TryGetProperty("image", out var image) || image.ValueKind != JsonValueKind.String)
            throw new UniversalVttFormatException("The map file has no image.");
        // Straight from the JSON's bytes, without a UTF-16 copy of a base64 string that can be 40 MB
        if (image.TryGetBytesFromBase64(out var direct))
        {
            if (direct.Length == 0)
                throw new UniversalVttFormatException("The map file's image is empty.");
            return direct;
        }
        var text = image.GetString() ?? string.Empty;
        // Some tools write a data URL
        var comma = text.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? text.IndexOf(',') : -1;
        if (comma >= 0)
            text = text[(comma + 1)..];
        try
        {
            var bytes = Convert.FromBase64String(text);
            if (bytes.Length == 0)
                throw new UniversalVttFormatException("The map file's image is empty.");
            return bytes;
        }
        catch (FormatException ex)
        {
            throw new UniversalVttFormatException("The map file's image can't be read.", ex);
        }
    }

    private static List<IReadOnlyList<UvttPoint>> Polylines(JsonElement root, string name)
    {
        var lines = new List<IReadOnlyList<UvttPoint>>();
        if (!root.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array)
            return lines;
        foreach (var line in array.EnumerateArray())
        {
            if (line.ValueKind != JsonValueKind.Array)
                continue;
            var points = line.EnumerateArray().Select(PointOf).Where(p => p != null).Select(p => p!.Value).ToList();
            if (points.Count >= 2)
                lines.Add(points);
        }
        return lines;
    }

    private static List<UvttPortal> Portals(JsonElement root)
    {
        var portals = new List<UvttPortal>();
        if (!root.TryGetProperty("portals", out var array) || array.ValueKind != JsonValueKind.Array)
            return portals;
        foreach (var portal in array.EnumerateArray())
        {
            if (portal.ValueKind != JsonValueKind.Object || !portal.TryGetProperty("bounds", out var bounds)
                || bounds.ValueKind != JsonValueKind.Array)
                continue;
            var ends = bounds.EnumerateArray().Select(PointOf).Where(p => p != null).Select(p => p!.Value).ToList();
            if (ends.Count < 2)
                continue;
            // Closed unless the file says it's open
            var closed = !(portal.TryGetProperty("closed", out var c) && c.ValueKind == JsonValueKind.False);
            portals.Add(new UvttPortal(ends[0], ends[1], closed));
        }
        return portals;
    }

    private static List<UvttLight> Lights(JsonElement root)
    {
        var lights = new List<UvttLight>();
        if (!root.TryGetProperty("lights", out var array) || array.ValueKind != JsonValueKind.Array)
            return lights;
        foreach (var light in array.EnumerateArray())
        {
            if (light.ValueKind != JsonValueKind.Object || Point(light, "position") is not { } position)
                continue;
            lights.Add(new UvttLight(
                position,
                Number(light, "range") ?? 0,
                Number(light, "intensity") ?? 1,
                light.TryGetProperty("color", out var color) && color.ValueKind == JsonValueKind.String ? color.GetString() : null,
                !(light.TryGetProperty("shadows", out var shadows) && shadows.ValueKind == JsonValueKind.False)));
        }
        return lights;
    }

    private static UvttPoint? Point(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) ? PointOf(value) : null;

    private static UvttPoint? PointOf(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object && Number(value, "x") is { } x && Number(value, "y") is { } y
            ? new UvttPoint(x, y)
            : null;

    private static double? Number(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var d) && double.IsFinite(d))
            return d;
        if (value.ValueKind == JsonValueKind.String
            && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && double.IsFinite(s))
            return s;
        return null;
    }
}
