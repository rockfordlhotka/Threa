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

/// <summary>A Foundry VTT scene that can't be read; the message is for the user.</summary>
public sealed class FoundrySceneFormatException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A wall in a Foundry scene, in scene pixels and Foundry's own numbers
/// (<c>move</c>/<c>sight</c>/<c>light</c> 0/10/20+, <c>dir</c> 0-2, <c>door</c> 0-2, <c>ds</c> 0-2).</summary>
public sealed record FoundryWall(double X0, double Y0, double X1, double Y1, int Move, int Sight, int Light, int Direction, int Door, int DoorState);

/// <summary>A light in a Foundry scene. <see cref="Dim"/> and <see cref="Bright"/> are in the
/// scene's distance units (squares once divided by the grid distance); <see cref="Rotation"/> is
/// Foundry's (0 points down).</summary>
public sealed record FoundryLight(double X, double Y, double Rotation, double Dim, double Bright, double Angle, string? Color, bool BlockedByWalls, bool On, bool Flicker);

/// <summary>A region shape in a Foundry scene, in scene pixels. <see cref="Kind"/> is Foundry's
/// shape name (rectangle, circle, ellipse, polygon; anything else is left out).</summary>
public sealed record FoundryRegionShape(string Kind, double X, double Y, double Width, double Height, double Radius, double RadiusY, double Rotation, double AnchorX, double AnchorY, bool HasAnchor, IReadOnlyList<double> Points, bool Hole);

/// <summary>A region in a Foundry scene: its name, its shapes and the terrain its Modify Movement
/// Cost behaviors give walking (<see cref="Terrain"/> is Difficult when the walk costs multiply to
/// more than 1, Impassable when one is null), or Clear when its <c>flags.threa.terrain</c> says so; the other
/// behaviors are not read. <see cref="HasHole"/>: one of its shapes is a hole, which is left out.</summary>
public sealed record FoundryRegion(string Name, IReadOnlyList<FoundryRegionShape> Shapes, MapTerrain Terrain = MapTerrain.Normal, bool HasHole = false)
{
    /// <summary>What the file says about it for the GM who sets it up; null when it says nothing.</summary>
    public MapRegionFileDto? File { get; init; }
}

/// <summary>What a Foundry VTT scene export (right-click the scene, Export Data) holds. Parsed,
/// immutable, plain data; <see cref="ApplyTo"/> puts it on a map's document.</summary>
public sealed class FoundryScene
{
    public const string NotASceneMessage = "That isn't a Foundry VTT scene (right-click the scene in Foundry and choose Export Data).";

    public string Name { get; private init; } = string.Empty;

    /// <summary>0 gridless, 1 square, 2..5 hex.</summary>
    public int GridType { get; private init; }
    public double GridSize { get; private init; }
    public double GridDistance { get; private init; }
    public string GridUnits { get; private init; } = "ft";

    /// <summary>Foundry's padding around the scene, clamped to 0..0.5 (0.25 when missing).</summary>
    public double Padding { get; private init; }

    /// <summary>The scene's shift (v9/v14 <c>shiftX</c>/<c>shiftY</c>, v10-v13
    /// <c>background.offsetX</c>/<c>offsetY</c>), the same sign in every version.</summary>
    public double ShiftX { get; private init; }
    public double ShiftY { get; private init; }

    public double Width { get; private init; }
    public double Height { get; private init; }

    /// <summary>The scene's levels (v14), empty when it has none.</summary>
    public IReadOnlyList<FoundryLevel> Levels { get; private init; } = [];

    /// <summary>The level the import reads (the one named by <c>initialLevel</c>, else the first).</summary>
    public FoundryLevel Level { get; private init; } = new();

    /// <summary>The image's file name (after the last <c>/</c>, without a query string,
    /// URL-decoded), for the messages; null when the scene names no image.</summary>
    public string? ImageName { get; private init; }

    /// <summary>The image's whole path as the scene gives it (without a query string, URL-decoded):
    /// tells images with the same file name apart. Null when the scene names no image.</summary>
    public string? ImagePath { get; private init; }

    /// <summary>0 dark .. 1 daylight (<c>environment.darknessLevel</c>, else <c>darkness</c>; default 0, clamped 0..1).</summary>
    public double Darkness { get; private init; }

    /// <summary>Whether the scene's global light is known to be off (null when the scene doesn't say).</summary>
    public bool? GlobalLight { get; private init; }

    public IReadOnlyList<FoundryWall> Walls { get; private init; } = [];
    public IReadOnlyList<FoundryLight> Lights { get; private init; } = [];
    public IReadOnlyList<FoundryRegion> Regions { get; private init; } = [];

    /// <summary>Walls, lights and regions whose non-empty <c>levels</c> leaves the imported level out.</summary>
    public int LevelFilteredWalls { get; private init; }
    public int LevelFilteredLights { get; private init; }
    public int LevelFilteredRegions { get; private init; }

    /// <summary>The lengths of the scene's <c>tokens</c>, <c>tiles</c>, <c>drawings</c>, <c>notes</c>
    /// and <c>sounds</c> arrays (all left out; the summary reports them).</summary>
    public int TokenCount { get; private init; }
    public int TileCount { get; private init; }
    public int DrawingCount { get; private init; }
    public int NoteCount { get; private init; }
    public int SoundCount { get; private init; }

    /// <summary>The behaviors of the imported regions the import did not read: another type,
    /// disabled, malformed, or an entry that isn't an object (left out; the summary counts them).</summary>
    public int RegionBehaviorCount { get; private init; }

    /// <summary>The imported regions whose <c>flags.threa.terrain</c> isn't <c>"clear"</c>, its only value (ignored; the
    /// summary counts them).</summary>
    public int UnknownRegionTerrains { get; private init; }

    /// <summary>Walls that restrict nothing (sound only) and lights that are darkness sources.</summary>
    public int SoundOnlyWalls { get; private init; }
    public int DarknessSources { get; private init; }

    /// <summary>Region shapes that aren't holes and not a rectangle, circle, ellipse or polygon.</summary>
    public int RegionShapes { get; private init; }

    /// <summary>Proximity walls (sight 30 or 40), which come in as solid.</summary>
    public int ProximityWalls { get; private init; }

    /// <summary>Reads a Foundry VTT scene export. Unknown keys are ignored and every property may
    /// be missing, null or of the wrong kind (a malformed wall, light or shape is left out). Throws
    /// <see cref="FoundrySceneFormatException"/> when the file isn't a scene.</summary>
    public static async Task<FoundryScene> ParseAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        JsonDocument document;
        try
        {
            document = await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { AllowTrailingCommas = true }, cancellationToken);
        }
        catch (JsonException ex)
        {
            throw new FoundrySceneFormatException(NotASceneMessage, ex);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("walls", out var walls) || walls.ValueKind != JsonValueKind.Array
                || MapImporting.Number(root, "width") is not { } width || width <= 0
                || MapImporting.Number(root, "height") is not { } height || height <= 0)
                throw new FoundrySceneFormatException(NotASceneMessage);

            // The grid: v10+ has a grid object; v9 has the size as the grid and flat grid* keys
            int gridType = 1;
            double gridSize = 0, gridDistance = 5;
            var gridUnits = "ft";
            if (root.TryGetProperty("grid", out var grid) && grid.ValueKind == JsonValueKind.Object)
            {
                gridType = (int)(MapImporting.Number(grid, "type") ?? 1);
                gridSize = MapImporting.Number(grid, "size") ?? 0;
                gridDistance = MapImporting.Number(grid, "distance") ?? 5;
                gridUnits = MapImporting.String(grid, "units") ?? "ft";
            }
            else if (MapImporting.Number(grid) is { } gridNumber)
            {
                gridSize = gridNumber;
                gridType = (int)(MapImporting.Number(root, "gridType") ?? 1);
                gridDistance = MapImporting.Number(root, "gridDistance") ?? 5;
                gridUnits = MapImporting.String(root, "gridUnits") ?? "ft";
            }
            if (gridSize <= 0)
                throw new FoundrySceneFormatException("The scene has no grid size.");

            var padding = Math.Clamp(MapImporting.Number(root, "padding") ?? 0.25, 0, 0.5);

            // The shift: shiftX/shiftY (v9 and v14) when present as numbers, else background.offsetX/offsetY
            var background = root.TryGetProperty("background", out var backgroundElement) && backgroundElement.ValueKind == JsonValueKind.Object
                ? backgroundElement
                : default;
            double shiftX = 0, shiftY = 0;
            if (MapImporting.Number(root, "shiftX") is { } sx)
                shiftX = sx;
            else if (MapImporting.Number(background, "offsetX") is { } ox)
                shiftX = ox;
            if (MapImporting.Number(root, "shiftY") is { } sy)
                shiftY = sy;
            else if (MapImporting.Number(background, "offsetY") is { } oy)
                shiftY = oy;

            // Levels (v14): the imported level is the one initialLevel names, else the first
            var levels = new List<FoundryLevel>();
            if (root.TryGetProperty("levels", out var levelsElement) && levelsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var levelElement in levelsElement.EnumerateArray())
                {
                    if (levelElement.ValueKind != JsonValueKind.Object)
                        continue;
                    var src = levelElement.TryGetProperty("background", out var levelBackground) && levelBackground.ValueKind == JsonValueKind.Object
                        ? MapImporting.String(levelBackground, "src")
                        : null;
                    levels.Add(new FoundryLevel(MapImporting.String(levelElement, "_id"), MapImporting.String(levelElement, "name"), src));
                }
            }
            var initial = MapImporting.String(root, "initialLevel");
            var level = levels.FirstOrDefault(l => l.Id == initial && l.Id != null) ?? levels.FirstOrDefault() ?? new FoundryLevel();

            // The image path: the imported level's background.src, else background.src (v10-v13), else img (v9)
            var imagePath = level.BackgroundSrc ?? MapImporting.String(background, "src") ?? MapImporting.String(root, "img");

            // Darkness and the global light
            var darkness = 0.0;
            if (root.TryGetProperty("environment", out var environment) && environment.ValueKind == JsonValueKind.Object
                && MapImporting.Number(environment, "darknessLevel") is { } envDark)
                darkness = envDark;
            else if (MapImporting.Number(root, "darkness") is { } dark)
                darkness = dark;
            darkness = Math.Clamp(darkness, 0, 1);

            bool? globalLight = null;
            if (root.TryGetProperty("environment", out environment) && environment.ValueKind == JsonValueKind.Object
                && environment.TryGetProperty("globalLight", out var global) && global.ValueKind == JsonValueKind.Object)
            {
                // v12's environment.globalLight.enabled is a boolean; an object without it says nothing
                globalLight = global.TryGetProperty("enabled", out var enabled) && enabled.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? enabled.ValueKind == JsonValueKind.True
                    : null;
            }
            else if (root.TryGetProperty("globalLight", out global) && global.ValueKind is JsonValueKind.True or JsonValueKind.False)
                globalLight = global.ValueKind == JsonValueKind.True;

            // Walls, lights and regions, with the level filter and the counts of what is left out
            var parsedWalls = new List<FoundryWall>();
            var parsedLights = new List<FoundryLight>();
            var parsedRegions = new List<FoundryRegion>();
            int filteredWalls = 0, filteredLights = 0, filteredRegions = 0;
            int soundOnly = 0, darknessSources = 0, otherShapes = 0, proximity = 0, behaviors = 0, unknownTerrains = 0;
            var levelId = level.Id;
            var multiLevel = levels.Count > 1;

            foreach (var wall in walls.EnumerateArray())
            {
                if (wall.ValueKind != JsonValueKind.Object || !wall.TryGetProperty("c", out var c) || c.ValueKind != JsonValueKind.Array)
                    continue;
                var ends = c.EnumerateArray().Select(e => MapImporting.Number(e)).Where(n => n != null).Select(n => n!.Value).ToList();
                if (ends.Count < 4 || (ends[0] == ends[2] && ends[1] == ends[3]))
                    continue;
                if (multiLevel && !OnLevel(wall, levelId))
                {
                    filteredWalls++;
                    continue;
                }
                var move = (int)(MapImporting.Number(wall, "move") ?? 1);
                var sight = (int)(MapImporting.Number(wall, "sight") ?? 20);
                var light = (int)(MapImporting.Number(wall, "light") ?? 20);
                if (move == 0 && sight == 0 && light == 0)
                {
                    soundOnly++;
                    continue;
                }
                if (sight is 30 or 40 && (int)(MapImporting.Number(wall, "door") ?? 0) == 0)
                    proximity++;
                var dir = (int)(MapImporting.Number(wall, "dir") ?? 0);
                parsedWalls.Add(new FoundryWall(ends[0], ends[1], ends[2], ends[3], move, sight, light,
                    dir is 1 or 2 ? dir : 0, (int)(MapImporting.Number(wall, "door") ?? 0),
                    (int)(MapImporting.Number(wall, "ds") ?? 0)));
            }

            if (root.TryGetProperty("lights", out var lights) && lights.ValueKind == JsonValueKind.Array)
            {
                foreach (var light in lights.EnumerateArray())
                {
                    if (light.ValueKind != JsonValueKind.Object || MapImporting.Number(light, "x") is not { } x
                        || MapImporting.Number(light, "y") is not { } y)
                        continue;
                    if (multiLevel && !OnLevel(light, levelId))
                    {
                        filteredLights++;
                        continue;
                    }
                    var config = light.TryGetProperty("config", out var cfg) && cfg.ValueKind == JsonValueKind.Object ? cfg : light;
                    var dim = MapImporting.Number(config, "dim") ?? 0;
                    var bright = MapImporting.Number(config, "bright") ?? 0;
                    var angle = MapImporting.Number(config, "angle") ?? 0;
                    var color = MapImporting.String(config, "color") ?? MapImporting.String(config, "tintColor");
                    var negative = config.ValueKind == JsonValueKind.Object
                        && config.TryGetProperty("negative", out var neg) && neg.ValueKind == JsonValueKind.True;
                    var luminosity = MapImporting.Number(config, "luminosity") ?? 0;
                    if (negative || luminosity < 0)
                    {
                        darknessSources++;
                        continue;
                    }
                    var perSquare = gridDistance > 0 ? gridDistance : 1;
                    dim /= perSquare;
                    bright /= perSquare;
                    var dimRadius = Math.Max(dim, bright);
                    if (dimRadius <= 0)
                        continue;
                    var animation = config.TryGetProperty("animation", out var anim) && anim.ValueKind == JsonValueKind.Object
                        ? MapImporting.String(anim, "type")
                        : null;
                    parsedLights.Add(new FoundryLight(x, y, MapImporting.Number(light, "rotation") ?? 0, dimRadius, bright,
                        angle, color,
                        !(light.TryGetProperty("walls", out var wallsFlag) && wallsFlag.ValueKind == JsonValueKind.False),
                        !(light.TryGetProperty("hidden", out var hidden) && hidden.ValueKind == JsonValueKind.True),
                        animation is "torch" or "flame"));
                }
            }

            if (root.TryGetProperty("regions", out var regions) && regions.ValueKind == JsonValueKind.Array)
            {
                foreach (var region in regions.EnumerateArray())
                {
                    if (region.ValueKind != JsonValueKind.Object)
                        continue;
                    if (multiLevel && !OnLevel(region, levelId))
                    {
                        filteredRegions++;
                        continue;
                    }
                    var shapes = new List<FoundryRegionShape>();
                    var hasHole = false;
                    if (region.TryGetProperty("shapes", out var shapeList) && shapeList.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var shape in shapeList.EnumerateArray())
                        {
                            if (shape.ValueKind != JsonValueKind.Object)
                                continue;
                            var kind = MapImporting.String(shape, "type") ?? string.Empty;
                            switch (kind)
                            {
                                case "rectangle":
                                case "circle":
                                case "ellipse":
                                case "polygon":
                                    break;
                                default:
                                    otherShapes++;
                                    continue;
                            }
                            // A hole is left out and counted like any other shape left out
                            if (shape.TryGetProperty("hole", out var hole) && hole.ValueKind == JsonValueKind.True)
                            {
                                hasHole = true;
                                otherShapes++;
                                continue;
                            }
                            var hasAnchor = kind == "rectangle" && MapImporting.Number(shape, "anchorX") is { } ax
                                && MapImporting.Number(shape, "anchorY") is { } ay;
                            // An ellipse's radii are radiusX and radiusY; a circle's is radius
                            var radius = kind == "ellipse"
                                ? MapImporting.Number(shape, "radiusX") ?? 0
                                : MapImporting.Number(shape, "radius") ?? 0;
                            shapes.Add(new FoundryRegionShape(kind,
                                MapImporting.Number(shape, "x") ?? 0, MapImporting.Number(shape, "y") ?? 0,
                                MapImporting.Number(shape, "width") ?? 0, MapImporting.Number(shape, "height") ?? 0,
                                radius, MapImporting.Number(shape, "radiusY") ?? 0,
                                MapImporting.Number(shape, "rotation") ?? 0,
                                hasAnchor ? MapImporting.Number(shape, "anchorX")!.Value : 0,
                                hasAnchor ? MapImporting.Number(shape, "anchorY")!.Value : 0,
                                hasAnchor,
                                PointsOf(shape), false));
                        }
                    }
                    var (terrain, behaviorsLeftOut) = TerrainOf(region);
                    behaviors += behaviorsLeftOut;
                    if (ThreaFlag(region, "terrain") is { } own)
                    {
                        if (string.Equals(MapImporting.Text(own)?.Trim(), "clear", StringComparison.OrdinalIgnoreCase))
                            terrain = MapTerrain.Clear;
                        else
                            unknownTerrains++;
                    }
                    parsedRegions.Add(new FoundryRegion(MapImporting.String(region, "name") ?? string.Empty, shapes, terrain, hasHole)
                    {
                        File = FileSaysOf(region, terrain)
                    });
                }
            }

            return new FoundryScene
            {
                Name = MapImporting.String(root, "name") ?? string.Empty,
                GridType = gridType,
                GridSize = gridSize,
                GridDistance = gridDistance,
                GridUnits = gridUnits,
                Padding = padding,
                ShiftX = shiftX,
                ShiftY = shiftY,
                Width = width,
                Height = height,
                Levels = levels,
                Level = level,
                ImageName = ImageFileName(imagePath),
                ImagePath = DecodedPath(imagePath),
                Darkness = darkness,
                GlobalLight = globalLight,
                Walls = parsedWalls,
                Lights = parsedLights,
                Regions = parsedRegions,
                LevelFilteredWalls = filteredWalls,
                LevelFilteredLights = filteredLights,
                LevelFilteredRegions = filteredRegions,
                TokenCount = ArrayCount(root, "tokens"),
                TileCount = ArrayCount(root, "tiles"),
                DrawingCount = ArrayCount(root, "drawings"),
                NoteCount = ArrayCount(root, "notes"),
                SoundCount = ArrayCount(root, "sounds"),
                RegionBehaviorCount = behaviors,
                UnknownRegionTerrains = unknownTerrains,
                SoundOnlyWalls = soundOnly,
                DarknessSources = darknessSources,
                RegionShapes = otherShapes,
                ProximityWalls = proximity
            };
        }
    }

    // The terrain a region's behaviors give walking: the walk costs of its Modify Movement Cost
    // behaviors multiply, and a null cost is impassable (Foundry reads it as infinite). A behavior
    // is read when it is an object of that type, not disabled, and its system.difficulties.walk is
    // there as null or a number of 0 or more; anything else (another type, disabled, malformed, an
    // entry that isn't an object) is left out and counted, never thrown on
    private static (MapTerrain Terrain, int LeftOut) TerrainOf(JsonElement region)
    {
        var cost = 1.0;
        var impassable = false;
        var leftOut = 0;
        if (region.TryGetProperty("behaviors", out var behaviorList) && behaviorList.ValueKind == JsonValueKind.Array)
        {
            foreach (var behavior in behaviorList.EnumerateArray())
            {
                if (!IsWalkCost(behavior, out var walk))
                    leftOut++;
                else if (walk is { } number)
                    cost *= number;
                else
                    impassable = true;
            }
        }
        return (impassable ? MapTerrain.Impassable : cost > 1 ? MapTerrain.Difficult : MapTerrain.Normal, leftOut);
    }

    // Threa's own data on an element (its flags.threa), or null when it has none: a key that isn't there or is null
    private static JsonElement? ThreaFlag(JsonElement element, string key) =>
        element.TryGetProperty("flags", out var flags) && flags.ValueKind == JsonValueKind.Object
        && flags.TryGetProperty("threa", out var threa) && threa.ValueKind == JsonValueKind.Object
        && threa.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null
            ? value
            : null;

    // Whether the import reads a behavior: a movement cost that is on and says what walking costs (null: it can't be walked)
    private static bool IsWalkCost(JsonElement behavior, out double? cost)
    {
        cost = null;
        if (behavior.ValueKind != JsonValueKind.Object
            || MapImporting.String(behavior, "type") != "modifyMovementCost"
            || behavior.TryGetProperty("disabled", out var disabled) && disabled.ValueKind == JsonValueKind.True
            || !behavior.TryGetProperty("system", out var system) || system.ValueKind != JsonValueKind.Object
            || !system.TryGetProperty("difficulties", out var difficulties) || difficulties.ValueKind != JsonValueKind.Object
            || !difficulties.TryGetProperty("walk", out var walk))
            return false;
        if (walk.ValueKind == JsonValueKind.Null)
            return true;
        cost = MapImporting.Number(walk);
        return cost >= 0;
    }

    private static int ArrayCount(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Count()
            : 0;

    private const int MaxBehaviorsNamed = 10;

    // What the file says about a region for the GM who sets it up: the behaviors the import doesn't read, by name,
    // and the suggestions in its flags.threa (design/MAP_AUTHORING.md). A value of the wrong kind says nothing
    private static MapRegionFileDto FileSaysOf(JsonElement region, MapTerrain terrain)
    {
        var says = new MapRegionFileDto { Terrain = terrain };
        if (region.TryGetProperty("behaviors", out var behaviors) && behaviors.ValueKind == JsonValueKind.Array)
        {
            foreach (var behavior in behaviors.EnumerateArray().Where(b => !IsWalkCost(b, out _)).Take(MaxBehaviorsNamed))
            {
                var name = Said(MapImporting.String(behavior, "name")) ?? Said(MapImporting.String(behavior, "type"));
                if (name == null)
                    continue;
                var off = behavior.TryGetProperty("disabled", out var disabled) && disabled.ValueKind == JsonValueKind.True;
                says.Behaviors.Add(off ? $"{name} (off)" : name);
            }
        }
        if (!region.TryGetProperty("flags", out var flags) || flags.ValueKind != JsonValueKind.Object
            || !flags.TryGetProperty("threa", out var own) || own.ValueKind != JsonValueKind.Object)
            return says;
        says.Effect = Said(MapImporting.String(own, "effect"));
        says.Notes = Said(MapImporting.String(own, "notes"), MapRegionChanges.MaxNotesLength);
        if (own.TryGetProperty("damage", out var damage) && damage.ValueKind == JsonValueKind.Object
            && MapImporting.Number(damage, "sv") is { } sv && sv == Math.Floor(sv)
            && sv is >= MapRegionChanges.MinDamageSV and <= MapRegionChanges.MaxDamageSV)
        {
            says.DamageSV = (int)sv;
            says.DamageType = Said(MapImporting.String(damage, "type"));
            says.DamageLocation = Said(MapImporting.String(damage, "location"));
        }
        return says;
    }

    private static string? Said(string? text, int max = MapRegionChanges.MaxNameLength)
    {
        var trimmed = text?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed.Length > max ? trimmed[..max] : trimmed;
    }

    // A wall, light or region is on every level when its levels array is empty or missing
    private static bool OnLevel(JsonElement element, string? levelId)
    {
        if (!element.TryGetProperty("levels", out var levels) || levels.ValueKind != JsonValueKind.Array)
            return true;
        var ids = levels.EnumerateArray().Select(MapImporting.Text).Where(id => id != null).Select(id => id!).ToList();
        return ids.Count == 0 || (levelId != null && ids.Contains(levelId));
    }

    private static IReadOnlyList<double> PointsOf(JsonElement shape)
    {
        if (!shape.TryGetProperty("points", out var points) || points.ValueKind != JsonValueKind.Array)
            return [];
        return points.EnumerateArray().Select(e => MapImporting.Number(e)).Where(n => n != null).Select(n => n!.Value).ToList();
    }

    // An image path without its query string, URL-decoded
    private static string? DecodedPath(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return null;
        var query = path.IndexOf('?');
        if (query >= 0)
            path = path[..query];
        try
        {
            path = Uri.UnescapeDataString(path);
        }
        catch (Exception)
        {
            // A path that isn't validly escaped stays as it is
        }
        return path.Length == 0 ? null : path;
    }

    // The file name of an image path (after the last '/', without a query string, URL-decoded)
    private static string? ImageFileName(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return null;
        var name = path;
        var query = name.IndexOf('?');
        if (query >= 0)
            name = name[..query];
        var slash = name.LastIndexOf('/');
        if (slash >= 0)
            name = name[(slash + 1)..];
        try
        {
            name = Uri.UnescapeDataString(name);
        }
        catch (Exception)
        {
            // A path that isn't validly escaped stays as it is
        }
        return name.Length == 0 ? null : name;
    }

    /// <summary>
    /// Puts what <paramref name="scene"/> holds on <paramref name="document"/>: the grid from the
    /// scene, the stored image <paramref name="imageId"/> as the background (placed at the scene's
    /// shift and padding), its walls, doors, lights and regions (marked imported), and its ambient
    /// light. Merging into a map that already has imported walls, lights and regions replaces them;
    /// what was added in Threa is kept. The grid's meters per square is kept when importing into a
    /// map, and taken from the scene's distance units for a new one.
    /// </summary>
    /// <param name="imageId">The stored image, or 0 when the scene has no image.</param>
    /// <param name="imageWidthPixels">The image's width in pixels (0 with no image).</param>
    /// <param name="imageHeightPixels">The image's height in pixels (0 with no image).</param>
    /// <param name="hasImage">Whether the map has an image for the scene (the one given or its own background).</param>
    /// <param name="merged">Whether this goes into a map that exists, replacing what an earlier import put on it.</param>
    /// <param name="keptImage">Whether the image is the map's own background, because none was given with the scene.</param>
    public static FoundryImportSummary ApplyTo(
        MapDocumentDto document, FoundryScene scene, int imageId, int imageWidthPixels, int imageHeightPixels, bool hasImage, bool merged, bool keptImage = false)
    {
        var size = scene.GridSize;
        // Foundry pads by multiplying with the inverse of the grid size, not by dividing: for a
        // width of 4200 at size 150 and padding 0.25, 1050 / 150 is exactly 7 while
        // 1050 * (1 / 150) is 7.000000000000001, so Foundry pads 8 squares (1200 px). Dividing here
        // would put every wall, light and region half a square off on such a scene
        var padX = Math.Ceiling(scene.Padding * scene.Width * (1 / size)) * size;
        var padY = Math.Ceiling(scene.Padding * scene.Height * (1 / size)) * size;
        var sceneX = padX - scene.ShiftX;
        var sceneY = padY - scene.ShiftY;

        // Threa's map starts on a grid corner: the first grid line inside the image, or the corner
        // just outside it when that is at most half a square away
        var offsetX = Origin(scene.ShiftX, size);
        var offsetY = Origin(scene.ShiftY, size);
        if (scene.GridType == 0)
            offsetX = offsetY = 0;

        var scale = hasImage && imageWidthPixels > 0 ? (double)imageWidthPixels / scene.Width : 1;
        var pixelsPerSquare = size * scale;

        var squaresWide = Math.Round((scene.Width - offsetX) / size, 3);
        var squaresHigh = Math.Round((scene.Height - offsetY) / size, 3);
        var scaleFromScene = MetersPerSquareOf(scene);
        document.Grid = new MapGridDto
        {
            Kind = scene.GridType == 1 ? MapGridKind.Square : MapGridKind.None,
            WidthSquares = Squares(squaresWide),
            HeightSquares = Squares(squaresHigh),
            PixelsPerSquare = pixelsPerSquare,
            OffsetX = offsetX * scale,
            OffsetY = offsetY * scale,
            MetersPerSquare = document.Grid?.MetersPerSquare is > 0 && merged
                ? document.Grid.MetersPerSquare
                : scaleFromScene ?? new MapGridDto().MetersPerSquare
        };
        document.GridFromFile = true;
        // A re-import keeps the map's ambient light, and so does an import into a map where the GM set
        // one: the summary tells the GM to lower it when the scene's global light was off, and
        // importing again (for the image) must not undo that
        var sceneAmbient = Math.Round(1 - scene.Darkness, 3);
        var reImport = merged && (document.Walls.Any(w => w.Imported) || document.Lights.Any(l => l.Imported) || document.Regions.Any(r => r.Imported)
            || document.AmbientLight != new MapDocumentDto().AmbientLight);
        if (!reImport)
            document.AmbientLight = sceneAmbient;

        if (hasImage)
            MapImporting.PlaceBackground(document, imageId, -offsetX / size, -offsetY / size, scene.Width / size, scene.Height / size);

        // A re-import keeps what the GM set on the imported walls, lights and regions the file brings back
        var previousWalls = MapImporting.RemoveImportedWalls(document, out var replacedWalls);
        var previousLights = MapImporting.RemoveImportedLights(document, out var replacedLightIds, out var replacedLights);
        var previousRegions = MapImporting.RemoveImportedRegions(document, out var replacedRegionIds, out var replacedRegions);

        var wallLayer = scene.Walls.Count > 0
            ? MapImporting.Layer(document, MapLayerKind.Walls, "Walls", visibleToPlayers: false, orderIfNew: MapImporting.MaxOrder(document) + 1)
            : null;
        foreach (var wall in scene.Walls)
        {
            var added = new MapWallDto
            {
                Id = Guid.NewGuid(),
                LayerId = wallLayer!.Id,
                A = new MapPointDto { X = (wall.X0 - sceneX - offsetX) / size, Y = (wall.Y0 - sceneY - offsetY) / size },
                B = new MapPointDto { X = (wall.X1 - sceneX - offsetX) / size, Y = (wall.Y1 - sceneY - offsetY) / size },
                Move = wall.Move == 0 ? MapWallRestriction.None : MapWallRestriction.Normal,
                Sight = Restriction(wall.Sight),
                Light = Restriction(wall.Light),
                Direction = (MapWallDirection)wall.Direction,
                Imported = true
            };
            if (wall.Door is 1 or 2)
            {
                added.Door = wall.Door == 2 ? MapDoorKind.Secret : MapDoorKind.Door;
                added.DoorState = wall.DoorState switch { 1 => MapDoorState.Open, 2 => MapDoorState.Locked, _ => MapDoorState.Closed };
            }
            else if (wall.Move != 0 && wall.Sight == 0)
            {
                // A window: it blocks movement, not sight; its light restriction stays what the file says
                added.Sight = MapWallRestriction.None;
            }
            document.Walls.Add(added);
        }
        var imported = document.Walls.Where(w => w.Imported).ToList();
        var keptWalls = MapImporting.KeepGmSettings(imported, previousWalls);
        // Counted as they are on the map now, with what the GM set on them
        var doors = imported.Count(w => w.Door != MapDoorKind.None);
        var secretDoors = imported.Count(w => w.Door == MapDoorKind.Secret);
        var windows = imported.Count(w => w.Door == MapDoorKind.None && w.Move != MapWallRestriction.None && w.Sight == MapWallRestriction.None);
        var walls = imported.Count - doors - windows;

        var lightLayer = scene.Lights.Count > 0
            ? MapImporting.Layer(document, MapLayerKind.Lights, "Lights", visibleToPlayers: false, orderIfNew: MapImporting.MaxOrder(document) + 1)
            : null;
        foreach (var light in scene.Lights)
        {
            var angle = light.Angle > 0 && light.Angle < 360 ? light.Angle : 360;
            var added = new MapLightDto
            {
                Id = Guid.NewGuid(),
                LayerId = lightLayer!.Id,
                Position = new MapPointDto { X = (light.X - sceneX - offsetX) / size, Y = (light.Y - sceneY - offsetY) / size },
                BrightRadius = light.Bright,
                DimRadius = light.Dim,
                Color = HexColor(light.Color) ?? "#FFFFFF",
                Angle = angle,
                // Foundry's 0 points down and Threa's up, both clockwise
                Rotation = angle < 360 ? (light.Rotation + 180) % 360 : 0,
                BlockedByWalls = light.BlockedByWalls,
                On = light.On,
                Flicker = light.Flicker,
                Imported = true
            };
            added.ImportedAt = new MapPointDto { X = added.Position.X, Y = added.Position.Y };
            MapImporting.KeepGmSettings(added, previousLights, document);
            document.Lights.Add(added);
        }
        var placedRegions = AddRegions(document, scene, sceneX, sceneY, offsetX, offsetY, size, previousRegions);

        // After the kept imported regions are back on the document, so a trigger of one can still name a light that is gone
        MapImporting.ClearTriggersForGoneLights(document, replacedLightIds);
        MapImporting.ClearTriggersForGoneRegions(document, replacedRegionIds);

        return new FoundryImportSummary(
            Walls: walls, Doors: doors, SecretDoors: secretDoors, Windows: windows,
            Lights: document.Lights.Count(l => l.Imported), Regions: placedRegions.Added,
            Merged: merged, ReplacedWalls: replacedWalls, ReplacedLights: replacedLights, ReplacedRegions: replacedRegions,
            HasImage: hasImage, ImageName: scene.ImageName,
            LevelName: scene.Level.Name, LevelCount: scene.Levels.Count,
            Hex: scene.GridType is >= 2 and <= 5,
            ImageShapeDiffers: hasImage && imageHeightPixels > 0 && scene.Height > 0
                && Math.Abs((double)imageWidthPixels / imageHeightPixels / (scene.Width / scene.Height) - 1) > 0.01,
            ProximityWalls: scene.ProximityWalls,
            GlobalLightOff: scene.GlobalLight == false && document.AmbientLight > 0.5,
            SoundOnlyWalls: scene.SoundOnlyWalls, DarknessSources: scene.DarknessSources,
            RegionShapes: scene.RegionShapes + placedRegions.Refused, RegionBehaviors: scene.RegionBehaviorCount,
            Tokens: scene.TokenCount, Tiles: scene.TileCount, Drawings: scene.DrawingCount,
            Notes: scene.NoteCount, Sounds: scene.SoundCount,
            KeptImage: hasImage && keptImage, KeptAmbientLight: Math.Abs(document.AmbientLight - sceneAmbient) > 0.001,
            BakedLighting: document.BakedLighting, KeptWalls: keptWalls,
            Cut: squaresWide > MapEdit.MaxSquares || squaresHigh > MapEdit.MaxSquares,
            UnusedScale: !merged && scaleFromScene == null ? $"{scene.GridDistance.ToString(CultureInfo.InvariantCulture)} {scene.GridUnits.Trim()}".Trim() : null,
            DifficultRegions: document.Regions.Count(r => r.Imported && r.Terrain == MapTerrain.Difficult),
            ImpassableRegions: document.Regions.Count(r => r.Imported && r.Terrain == MapTerrain.Impassable),
            ClearRegions: document.Regions.Count(r => r.Imported && r.Terrain == MapTerrain.Clear),
            KeptTerrain: placedRegions.KeptTerrain, FilledHoles: placedRegions.FilledHoles,
            UnknownTerrains: scene.UnknownRegionTerrains);
    }

    // A Foundry restriction: 0 none, 10 limited, anything else normal (30 and 40 are proximity walls)
    private static MapWallRestriction Restriction(int value) =>
        value == 0 ? MapWallRestriction.None : value == 10 ? MapWallRestriction.Limited : MapWallRestriction.Normal;

    // The first grid line inside the image (a multiple of size from the image's left edge), or the
    // corner just outside it when that is at most half a square away
    private static double Origin(double shift, double size)
    {
        var r = shift % size;
        if (r < 0)
            r += size;
        if (r > size / 2)
            r -= size;
        return r;
    }

    private static int Squares(double squares) => Math.Clamp((int)Math.Ceiling(squares), 1, MapEdit.MaxSquares);

    // Meters per square from the scene's distance units (a new map's only; an existing map keeps its
    // own), or null for unknown units and a scale the map can't have
    private static double? MetersPerSquareOf(FoundryScene scene)
    {
        var units = scene.GridUnits.Trim().TrimEnd('.').ToLowerInvariant();
        var meters = units switch
        {
            "ft" or "feet" or "foot" or "'" => 0.3,
            "m" or "meter" or "meters" or "metre" or "metres" => 1,
            "yd" or "yard" or "yards" => 0.9,
            "mi" or "mile" or "miles" => 1500,
            "km" => 1000,
            _ => 0
        };
        var perSquare = scene.GridDistance * meters;
        return perSquare is >= 0.1 and <= 1000 ? perSquare : null;
    }

    private static string? HexColor(string? color)
    {
        if (color == null)
            return null;
        var hex = color.Trim();
        if (hex.StartsWith('#'))
            hex = hex[1..];
        return hex.Length == 6 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _)
            ? "#" + hex.ToUpperInvariant()
            : null;
    }

    // The Foundry regions on the document after the grid is set, each shape one region named from
    // the Foundry region's name and carrying its terrain; a shape the map refuses (no area, too
    // many regions), one that never reaches the map and a hole are left out and counted. Also counted:
    // those that kept the GM's terrain where the file has another, and the Foundry regions with a hole
    // whose ground isn't normal
    private static (int Added, int Refused, int KeptTerrain, int FilledHoles) AddRegions(MapDocumentDto document, FoundryScene scene, double sceneX, double sceneY, double offsetX, double offsetY, double size,
        Dictionary<string, Queue<MapRegionDto>> previous)
    {
        var added = 0;
        var refused = 0;
        var keptTerrain = 0;
        var filledHoles = 0;
        foreach (var region in scene.Regions)
        {
            var special = false;
            var baseName = region.Name.Trim();
            var index = 0;
            foreach (var shape in region.Shapes)
            {
                index++;
                // An unnamed region keeps the "Region N" name MapRegionChanges.Add gives it; a name
                // fits MaxNameLength by cutting the base name, not the number
                var name = baseName.Length == 0
                    ? string.Empty
                    : Numbered(baseName, index == 1 ? string.Empty : $" ({index})");
                var kind = ShapeOf(shape);
                var points = PointsOf(shape, sceneX, sceneY, offsetX, offsetY, size);
                var radius = RadiusOf(shape, size);
                // A shape that never touches the map is left out and counted, and one that crosses the
                // map's edge is cut off there: MapRegionChanges.Add would move its corners onto the map
                // instead, bending it. Every region's middle has to be on the map (a trigger moves tokens
                // there, an NPC agent is told of a trap there), so a circle whose middle is off it comes
                // in as a polygon, cut the same way
                if (!ReachesMap(kind, points, radius, document))
                {
                    refused++;
                    continue;
                }
                if (kind == MapRegionShape.Circle && !OnMap(points[0], points[1], document))
                {
                    points = CirclePoints(points[0], points[1], radius);
                    kind = MapRegionShape.Polygon;
                }
                if (kind == MapRegionShape.Polygon)
                    points = ClipToMap(points, document);
                MapRegionDto? placed;
                try
                {
                    placed = MapRegionChanges.Add(document, kind, points, radius);
                }
                catch (InvalidOperationException)
                {
                    refused++;
                    continue;
                }
                // To a thousandth of a square, and a circle's radius as the scene has it. This happens
                // before the ShapeKey lookup below, so a re-import matches the region again. A rectangle
                // is cut off by the clamping itself
                if (kind != MapRegionShape.Rectangle)
                {
                    placed.Points = FilePoints(kind, points);
                    if (kind == MapRegionShape.Circle)
                        placed.Radius = Math.Round(radius, 3);
                }
                placed.Imported = true;
                placed.Terrain = region.Terrain;
                placed.TerrainSetByGm = false;
                placed.File = MapImporting.FileSays(region.File, null);
                if (name.Length > 0)
                    placed.Name = name;
                if (previous.TryGetValue(MapImporting.ShapeKey(placed), out var matches) && matches.TryDequeue(out var old))
                {
                    placed.Id = old.Id;
                    placed.LayerId = old.LayerId;
                    placed.Name = old.Name;
                    placed.Notes = old.Notes;
                    // The GM's terrain stays when the GM changed it; otherwise the file's stands
                    if (old.TerrainSetByGm ?? old.Terrain != MapTerrain.Normal)
                    {
                        placed.Terrain = old.Terrain;
                        placed.TerrainSetByGm = true;
                        if (placed.Terrain != region.Terrain)
                            keptTerrain++;
                    }
                    placed.Darkness = old.Darkness;
                    placed.NoticeTV = old.NoticeTV;
                    placed.Triggers = old.Triggers;
                    placed.Power = old.Power;
                    placed.File = MapImporting.FileSays(region.File, old);
                }
                special |= placed.Terrain != MapTerrain.Normal;
                added++;
            }
            if (special && region.HasHole)
                filledHoles++;
        }
        return (added, refused, keptTerrain, filledHoles);
    }

    // Whether a shape touches the map at all: a circle's distance from its middle to the map's
    // rectangle under its radius, any other shape's bounding box over the map's rectangle
    private static bool ReachesMap(MapRegionShape kind, IReadOnlyList<double> points, double radius, MapDocumentDto document)
    {
        var width = Math.Max(document.Grid.WidthSquares, 0);
        var height = Math.Max(document.Grid.HeightSquares, 0);
        if (kind == MapRegionShape.Circle)
        {
            var dx = Math.Max(0, Math.Max(-points[0], points[0] - width));
            var dy = Math.Max(0, Math.Max(-points[1], points[1] - height));
            return Math.Sqrt(dx * dx + dy * dy) < radius;
        }
        double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
        for (int i = 0; i + 1 < points.Count; i += 2)
        {
            minX = Math.Min(minX, points[i]);
            maxX = Math.Max(maxX, points[i]);
            minY = Math.Min(minY, points[i + 1]);
            maxY = Math.Max(maxY, points[i + 1]);
        }
        return minX <= width && maxX >= 0 && minY <= height && maxY >= 0;
    }

    // A name with its number, cut to fit the map's limit
    private static string Numbered(string name, string number) =>
        name[..Math.Min(name.Length, MapRegionChanges.MaxNameLength - number.Length)] + number;

    private static bool OnMap(double x, double y, MapDocumentDto document) =>
        x >= 0 && y >= 0 && x <= document.Grid.WidthSquares && y <= document.Grid.HeightSquares;

    // A circle as a 32-corner polygon, in squares
    private static List<double> CirclePoints(double x, double y, double radius)
    {
        var points = new List<double>(64);
        for (int i = 0; i < 32; i++)
        {
            var angle = i * 2 * Math.PI / 32;
            points.Add(x + radius * Math.Cos(angle));
            points.Add(y + radius * Math.Sin(angle));
        }
        return points;
    }

    // The part of a polygon on the map (Sutherland-Hodgman, one map edge after the other); a polygon
    // wholly on the map comes back as it is
    private static IReadOnlyList<double> ClipToMap(IReadOnlyList<double> points, MapDocumentDto document)
    {
        var corners = new List<(double X, double Y)>();
        for (int i = 0; i + 1 < points.Count; i += 2)
            corners.Add((points[i], points[i + 1]));
        if (corners.All(c => OnMap(c.X, c.Y, document)))
            return points;

        double width = document.Grid.WidthSquares, height = document.Grid.HeightSquares;
        // How far inside each edge a corner is (negative: outside)
        foreach (var inside in new Func<(double X, double Y), double>[] { c => c.X, c => width - c.X, c => c.Y, c => height - c.Y })
        {
            var cut = new List<(double X, double Y)>();
            for (int i = 0; i < corners.Count; i++)
            {
                var from = corners[(i + corners.Count - 1) % corners.Count];
                var to = corners[i];
                double a = inside(from), b = inside(to);
                if (a >= 0 != b >= 0)
                {
                    var t = a / (a - b);
                    cut.Add((from.X + (to.X - from.X) * t, from.Y + (to.Y - from.Y) * t));
                }
                if (b >= 0)
                    cut.Add(to);
            }
            corners = cut;
        }
        return corners.SelectMany(c => new[] { c.X, c.Y }).ToList();
    }

    // The points to a thousandth of a square, a polygon's repeated closing point dropped as
    // MapRegionChanges.Add drops it
    private static List<MapPointDto> FilePoints(MapRegionShape kind, IReadOnlyList<double> points)
    {
        var corners = new List<MapPointDto>();
        for (int i = 0; i + 1 < points.Count; i += 2)
            corners.Add(new MapPointDto { X = Math.Round(points[i], 3), Y = Math.Round(points[i + 1], 3) });
        if (kind == MapRegionShape.Polygon && corners.Count > 3
            && Math.Abs(corners[0].X - corners[^1].X) < 1e-6 && Math.Abs(corners[0].Y - corners[^1].Y) < 1e-6)
            corners.RemoveAt(corners.Count - 1);
        return corners;
    }

    private static MapRegionShape ShapeOf(FoundryRegionShape shape) =>
        shape.Kind switch
        {
            "circle" => MapRegionShape.Circle,
            "ellipse" => Math.Abs(shape.Radius - shape.RadiusY) < 1e-9 ? MapRegionShape.Circle : MapRegionShape.Polygon,
            "polygon" => MapRegionShape.Polygon,
            _ => shape.Rotation == 0 ? MapRegionShape.Rectangle : MapRegionShape.Polygon
        };

    private static IReadOnlyList<double> PointsOf(FoundryRegionShape shape, double sceneX, double sceneY, double offsetX, double offsetY, double size)
    {
        double X(double x) => (x - sceneX - offsetX) / size;
        double Y(double y) => (y - sceneY - offsetY) / size;
        switch (shape.Kind)
        {
            case "circle":
                return [X(shape.X), Y(shape.Y)];
            case "ellipse":
                return Math.Abs(shape.Radius - shape.RadiusY) < 1e-9
                    ? [X(shape.X), Y(shape.Y)]
                    : EllipsePoints(shape, X, Y);
            case "polygon":
                var points = new List<double>(shape.Points.Count);
                for (int i = 0; i + 1 < shape.Points.Count; i += 2)
                {
                    points.Add(X(shape.Points[i]));
                    points.Add(Y(shape.Points[i + 1]));
                }
                return points;
            default:
                // A rectangle: with anchors (v14) the unrotated top-left is x - anchorX * width,
                // y - anchorY * height and it turns about (x, y); without anchors the top-left is
                // (x, y) and it turns about its center. Rotation 0 gives two opposite corners.
                var left = shape.HasAnchor ? shape.X - shape.AnchorX * shape.Width : shape.X;
                var top = shape.HasAnchor ? shape.Y - shape.AnchorY * shape.Height : shape.Y;
                if (shape.Rotation == 0)
                    return [X(left), Y(top), X(left + shape.Width), Y(top + shape.Height)];
                var radians = shape.Rotation * Math.PI / 180;
                var cos = Math.Cos(radians);
                var sin = Math.Sin(radians);
                var pivotX = shape.HasAnchor ? shape.X : left + shape.Width / 2;
                var pivotY = shape.HasAnchor ? shape.Y : top + shape.Height / 2;
                var corners = new List<double>();
                foreach (var (cx, cy) in new[] { (left, top), (left + shape.Width, top), (left + shape.Width, top + shape.Height), (left, top + shape.Height) })
                {
                    var dx = cx - pivotX;
                    var dy = cy - pivotY;
                    corners.Add(X(pivotX + dx * cos - dy * sin));
                    corners.Add(Y(pivotY + dx * sin + dy * cos));
                }
                return corners;
        }
    }

    // An ellipse with different radii as a 32-corner polygon (degrees, clockwise with y down),
    // turned about its center by its rotation
    private static List<double> EllipsePoints(FoundryRegionShape shape, Func<double, double> X, Func<double, double> Y)
    {
        var points = new List<double>(64);
        var radians = shape.Rotation * Math.PI / 180;
        var cos = Math.Cos(radians);
        var sin = Math.Sin(radians);
        for (int i = 0; i < 32; i++)
        {
            var angle = i * 2 * Math.PI / 32;
            var dx = shape.Radius * Math.Cos(angle);
            var dy = shape.RadiusY * Math.Sin(angle);
            points.Add(X(shape.X + dx * cos - dy * sin));
            points.Add(Y(shape.Y + dx * sin + dy * cos));
        }
        return points;
    }

    private static double RadiusOf(FoundryRegionShape shape, double size) =>
        shape.Kind == "circle" ? shape.Radius / size
            : shape.Kind == "ellipse" && Math.Abs(shape.Radius - shape.RadiusY) < 1e-9 ? shape.Radius / size
            : 0;
}

/// <summary>A level of a Foundry VTT scene (v14).</summary>
public sealed record FoundryLevel(string? Id = null, string? Name = null, string? BackgroundSrc = null);

/// <summary>What an import of a Foundry VTT scene put on the map.</summary>
public sealed record FoundryImportSummary(
    int Walls, int Doors, int SecretDoors, int Windows, int Lights, int Regions,
    bool Merged, int ReplacedWalls, int ReplacedLights, int ReplacedRegions,
    bool HasImage, string? ImageName, string? LevelName, int LevelCount, bool Hex, bool ImageShapeDiffers,
    int ProximityWalls, bool GlobalLightOff,
    int SoundOnlyWalls, int DarknessSources, int RegionShapes, int RegionBehaviors,
    int Tokens, int Tiles, int Drawings, int Notes, int Sounds,
    bool KeptImage = false, bool KeptAmbientLight = false, bool BakedLighting = false,
    int KeptWalls = 0, bool Cut = false, string? UnusedScale = null,
    int DifficultRegions = 0, int ImpassableRegions = 0, int ClearRegions = 0, int KeptTerrain = 0, int FilledHoles = 0,
    int UnknownTerrains = 0) : IMapImportSummary
{
    /// <summary>The summary as the map pages show it.</summary>
    public string Describe()
    {
        var parts = new List<string>();
        if (Walls > 0)
            parts.Add($"{Walls} wall{(Walls == 1 ? "" : "s")}");
        if (Doors > 0)
            parts.Add($"{Doors} door{(Doors == 1 ? "" : "s")}{(SecretDoors > 0 ? $" ({SecretDoors} secret)" : string.Empty)}");
        if (Windows > 0)
            parts.Add($"{Windows} window{(Windows == 1 ? "" : "s")}");
        if (Lights > 0)
            parts.Add($"{Lights} light{(Lights == 1 ? "" : "s")}");
        if (Regions > 0)
        {
            var terrains = new List<string>();
            if (DifficultRegions > 0)
                terrains.Add($"{DifficultRegions} difficult terrain");
            if (ImpassableRegions > 0)
                terrains.Add($"{ImpassableRegions} impassable");
            if (ClearRegions > 0)
                terrains.Add($"{ClearRegions} clear");
            parts.Add($"{Regions} region{(Regions == 1 ? "" : "s")}{(terrains.Count > 0 ? $" ({string.Join(", ", terrains)})" : string.Empty)}");
        }

        var text = "Imported the " + (HasImage && !KeptImage ? "image, " : string.Empty) + "grid"
            + (parts.Count > 0 ? ", " + JoinWithAnd(parts) : string.Empty) + ".";

        if (Merged)
        {
            var replaced = new List<string>();
            if (ReplacedWalls > 0)
                replaced.Add($"{ReplacedWalls} imported wall{(ReplacedWalls == 1 ? "" : "s")}");
            if (ReplacedLights > 0)
                replaced.Add($"{ReplacedLights} imported light{(ReplacedLights == 1 ? "" : "s")}");
            if (ReplacedRegions > 0)
                replaced.Add($"{ReplacedRegions} imported region{(ReplacedRegions == 1 ? "" : "s")}");
            if (replaced.Count > 0)
                text += $" Replaced {JoinWithAnd(replaced)}; what was added in Threa is kept.";
        }

        if (KeptWalls > 0)
            text += $" {KeptWalls} wall{(KeptWalls == 1 ? "" : "s")} kept the settings {(KeptWalls == 1 ? "it has" : "they have")} in Threa, which aren't the file's.";

        if (KeptTerrain > 0)
            text += $" {KeptTerrain} region{(KeptTerrain == 1 ? "" : "s")} kept the terrain {(KeptTerrain == 1 ? "it has" : "they have")} in Threa, which isn't the file's.";

        // The setup page's image upload does not rescale the grid, so it is not the way back: the
        // scene has to come again with its image file
        if (!HasImage)
            text += ImageName != null
                ? $" The file doesn't hold its image: import the .json again together with {ImageName}."
                : " The file doesn't hold its image: import the .json again together with its image.";
        else if (KeptImage)
            text += $" Kept the map's image: if it isn't this scene's, import the .json again together with {ImageName ?? "its image"}.";

        if (LevelCount > 1)
            text += string.IsNullOrEmpty(LevelName)
                ? $" Imported 1 of {LevelCount} levels; what is only on the others was left out."
                : $" Imported the level \"{LevelName}\" of {LevelCount}; what is only on the others was left out.";

        if (Hex)
            // Foundry pads a hex scene differently in newer versions, so only the walls are checked
            text += " Threa has no hex grid: the map has none. Check that the walls line up with the image.";

        if (ImageShapeDiffers)
            text += " The image isn't the scene's shape: check that the walls line up.";

        if (Cut)
            text += $" The scene is larger than a map can be: it was cut to {MapEdit.MaxSquares} squares a side.";

        if (UnusedScale != null)
            text += $" The scene's scale ({UnusedScale} a square) can't be used: set the meters per square on the setup page.";

        if (ProximityWalls > 0)
            text += $" {ProximityWalls} wall{(ProximityWalls == 1 ? "" : "s")} that {(ProximityWalls == 1 ? "is" : "are")} seen through from close by came in as solid.";

        if (UnknownTerrains > 0)
            text += UnknownTerrains == 1
                ? " 1 region has a flags.threa.terrain that isn't \"clear\", which was ignored."
                : $" {UnknownTerrains} regions have a flags.threa.terrain that isn't \"clear\", which was ignored.";

        if (FilledHoles > 0)
            text += FilledHoles == 1
                ? " 1 region with its own terrain has a hole, which was left out: the ground inside it is the same."
                : $" {FilledHoles} regions with their own terrain have holes, which were left out: the ground inside them is the same.";

        if (GlobalLightOff)
            text += " The scene's global light was off: lower the ambient light if places without a light should be dark.";

        if (KeptAmbientLight)
            text += " Kept the map's ambient light.";

        // Set by an earlier import or the GM, so it is told, not changed
        if (BakedLighting && Lights > 0)
            text += " The map is set to have its lighting painted into the image, so its lights aren't drawn: change that on the setup page if this image has none.";

        var leftOut = new List<string>();
        if (DarknessSources > 0)
            leftOut.Add($"{DarknessSources} darkness source{(DarknessSources == 1 ? "" : "s")}");
        if (SoundOnlyWalls > 0)
            leftOut.Add($"{SoundOnlyWalls} sound-only wall{(SoundOnlyWalls == 1 ? "" : "s")}");
        if (RegionShapes > 0)
            leftOut.Add($"{RegionShapes} region shape{(RegionShapes == 1 ? "" : "s")}");
        if (Tokens > 0)
            leftOut.Add($"{Tokens} token{(Tokens == 1 ? "" : "s")}");
        if (Tiles > 0)
            leftOut.Add($"{Tiles} tile{(Tiles == 1 ? "" : "s")}");
        if (Drawings > 0)
            leftOut.Add($"{Drawings} drawing{(Drawings == 1 ? "" : "s")}");
        if (Notes > 0)
            leftOut.Add($"{Notes} note{(Notes == 1 ? "" : "s")}");
        if (Sounds > 0)
            leftOut.Add($"{Sounds} sound{(Sounds == 1 ? "" : "s")}");
        if (RegionBehaviors > 0)
            leftOut.Add($"{RegionBehaviors} region behavior{(RegionBehaviors == 1 ? "" : "s")}");
        if (leftOut.Count > 0)
            text += " Left out: " + JoinWithAnd(leftOut) + ".";

        if (Walls + Doors + Windows == 0)
            text += " The file has no walls: draw them in Threa.";

        return text;
    }

    /// <summary>"A, B and C", as the design's example sentences read.</summary>
    private static string JoinWithAnd(List<string> parts) =>
        parts.Count == 1 ? parts[0]
            : string.Join(", ", parts[..^1]) + " and " + parts[^1];
}
