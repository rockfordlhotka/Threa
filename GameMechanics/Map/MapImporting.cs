using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// What the two map importers (Universal VTT and a Foundry VTT scene) share: the background
/// placement, the re-import rules for imported walls, lights and regions (what the file brings
/// again replaces, what the GM set in Threa stays) and the layer helpers. Pure document work;
/// the importers read their files and call these.
/// </summary>
internal static class MapImporting
{
    /// <summary>
    /// A JSON value read as a string: null when it is missing, of another kind or holds an invalid
    /// surrogate. <c>GetString()</c> throws for a lone surrogate (a file may hold <c>"\ud800"</c>),
    /// so every read goes through here and such a value counts as missing, never as an error.
    /// </summary>
    internal static string? Text(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
            return null;
        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The property <paramref name="name"/> of <paramref name="parent"/> as a string
    /// (see <see cref="Text"/>), or null when it is missing or of another kind.</summary>
    internal static string? String(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? Text(value) : null;

    /// <summary>A JSON value read as a number (number or numeric string, finite).</summary>
    internal static double? Number(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var d) && double.IsFinite(d) ? d
            : value.ValueKind == JsonValueKind.String
              && Text(value) is { } text
              && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && double.IsFinite(s) ? s
            : null;

    /// <summary>
    /// A JSON number: a number or a numeric string, finite. Null when the property is missing or
    /// of another kind (every section of a map file may be missing or wrong).
    /// </summary>
    internal static double? Number(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? Number(value) : null;

    internal static int MinOrder(MapDocumentDto document) => document.Layers.Count == 0 ? 0 : document.Layers.Min(l => l.Order);
    internal static int MaxOrder(MapDocumentDto document) => document.Layers.Count == 0 ? 0 : document.Layers.Max(l => l.Order);

    /// <summary>The first layer of a kind, added if the map has none.</summary>
    internal static MapLayerDto Layer(MapDocumentDto document, MapLayerKind kind, string name, bool visibleToPlayers, int orderIfNew)
    {
        var layer = document.Layers.Where(l => l.Kind == kind).OrderBy(l => l.Order).FirstOrDefault();
        if (layer != null)
            return layer;
        layer = new MapLayerDto { Id = Guid.NewGuid(), Name = name, Kind = kind, VisibleToPlayers = visibleToPlayers, Order = orderIfNew };
        document.Layers.Add(layer);
        return layer;
    }

    /// <summary>
    /// The background: the image on the map's Background layer (made if missing), at the given
    /// place and size in squares. One placement per map, so an existing one is reused.
    /// </summary>
    internal static void PlaceBackground(MapDocumentDto document, int imageId, double x, double y, double width, double height)
    {
        var layer = Layer(document, MapLayerKind.Background, "Background", visibleToPlayers: true, orderIfNew: MinOrder(document) - 1);
        var background = document.Images.FirstOrDefault(i => i.LayerId == layer.Id);
        if (background == null)
        {
            background = new MapImagePlacementDto { Id = Guid.NewGuid(), LayerId = layer.Id };
            document.Images.Add(background);
        }
        background.ImageId = imageId;
        background.X = x;
        background.Y = y;
        background.Width = width;
        background.Height = height;
        background.Rotation = 0;
    }

    /// <summary>
    /// The background a map shows: the first image on the first Background layer by <c>Order</c>
    /// (the one <see cref="PlaceBackground"/> replaces), or null when the map has none.
    /// </summary>
    internal static MapImagePlacementDto? BackgroundOf(MapDocumentDto document)
    {
        var layer = document.Layers.Where(l => l.Kind == MapLayerKind.Background).OrderBy(l => l.Order).FirstOrDefault();
        return layer == null ? null : document.Images.FirstOrDefault(i => i.LayerId == layer.Id);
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

    /// <summary>
    /// Takes the imported walls off the document for a re-import and keeps them by their ends, so
    /// a wall the file brings again finds what the GM set on the one it replaces. Several between the
    /// same ends (real scenes have them) stay in the order they were imported.
    /// </summary>
    internal static Dictionary<(long, long, long, long), List<MapWallDto>> RemoveImportedWalls(MapDocumentDto document, out int replaced)
    {
        var previous = new Dictionary<(long, long, long, long), List<MapWallDto>>();
        foreach (var old in document.Walls.Where(w => w.Imported))
        {
            var key = EndsKey(old.A, old.B);
            if (!previous.TryGetValue(key, out var same))
                previous[key] = same = [];
            same.Add(old);
        }
        replaced = document.Walls.RemoveAll(w => w.Imported);
        return previous;
    }

    /// <summary>
    /// Copies the GM's settings to the walls the file brings (all of them at once), each from one
    /// imported wall that had the same ends before: its id and what the GM set on it (door kind and
    /// state, Move/Sight/Light, direction, cover, notice TV) and that it is an object wall. The ends
    /// come from the old wall too: <see cref="MapWallDto.Direction"/> is relative to the order of the
    /// ends and the file may have them the other way round.
    /// Between the same ends a wall first finds an old one of its own kind (a door or not, an object
    /// or not), so a door drawn over a wall stays the door when the GM deleted that wall; what is left
    /// is then matched in order, for a wall the GM made a door. Returns how many walls kept settings that
    /// are not the file's, whether the GM changed them here or the file changed.
    /// </summary>
    internal static int KeepGmSettings(IReadOnlyList<MapWallDto> walls, Dictionary<(long, long, long, long), List<MapWallDto>> previous)
    {
        var unmatched = new List<MapWallDto>();
        var kept = 0;
        foreach (var wall in walls)
        {
            if (!TakeOld(wall, old => (old.Door == MapDoorKind.None) == (wall.Door == MapDoorKind.None) && old.IsObject == wall.IsObject))
                unmatched.Add(wall);
        }
        foreach (var wall in unmatched)
            TakeOld(wall, _ => true);
        return kept;

        bool TakeOld(MapWallDto wall, Predicate<MapWallDto> matches)
        {
            if (!previous.TryGetValue(EndsKey(wall.A, wall.B), out var candidates))
                return false;
            var index = candidates.FindIndex(matches);
            if (index < 0)
                return false;
            var old = candidates[index];
            candidates.RemoveAt(index);
            if (wall.Move != old.Move || wall.Sight != old.Sight || wall.Light != old.Light || wall.Direction != old.Direction
                || wall.Door != old.Door || wall.DoorState != old.DoorState)
                kept++;
            wall.Id = old.Id;
            wall.A = new MapPointDto { X = old.A.X, Y = old.A.Y };
            wall.B = new MapPointDto { X = old.B.X, Y = old.B.Y };
            wall.Move = old.Move;
            wall.Sight = old.Sight;
            wall.Light = old.Light;
            wall.Direction = old.Direction;
            wall.Door = old.Door;
            wall.DoorState = old.DoorState;
            wall.Cover = old.Cover;
            wall.NoticeTV = old.NoticeTV;
            // Whether it is an object wall stays too: cover only counts on one
            wall.IsObject = old.IsObject;
            return true;
        }
    }

    /// <summary>
    /// Takes the imported lights off the document for a re-import, kept by where the file put them
    /// (<see cref="MapLightDto.ImportedAt"/> when set, else their position), so a light the file
    /// brings again finds the one it replaces. Several at one place are matched in the order they
    /// were imported. Also returns the ids of the lights taken off, for the trigger cleanup.
    /// </summary>
    internal static Dictionary<(long, long), Queue<MapLightDto>> RemoveImportedLights(MapDocumentDto document, out HashSet<Guid> replacedLightIds, out int replaced)
    {
        var previous = new Dictionary<(long, long), Queue<MapLightDto>>();
        foreach (var old in document.Lights.Where(l => l.Imported))
        {
            var key = PointKey(old.ImportedAt ?? old.Position);
            if (!previous.TryGetValue(key, out var queue))
                previous[key] = queue = new Queue<MapLightDto>();
            queue.Enqueue(old);
        }
        replacedLightIds = document.Lights.Where(l => l.Imported).Select(l => l.Id).ToHashSet();
        replaced = document.Lights.RemoveAll(l => l.Imported);
        return previous;
    }

    /// <summary>
    /// A re-imported light where an imported one was before keeps its id (a trigger names it) and
    /// what the GM set on it: where it is now (moved), name, cone, on/off, flicker and layer.
    /// </summary>
    internal static MapLightDto KeepGmSettings(MapLightDto light, Dictionary<(long, long), Queue<MapLightDto>> previous, MapDocumentDto document)
    {
        if (!previous.TryGetValue(PointKey(light.Position), out var matches) || !matches.TryDequeue(out var old))
            return light;
        light.Id = old.Id;
        light.Position = new MapPointDto { X = old.Position.X, Y = old.Position.Y };
        light.Name = old.Name;
        light.Angle = old.Angle;
        light.Rotation = old.Rotation;
        light.On = old.On;
        light.Flicker = old.Flicker;
        if (document.Layers.Any(l => l.Id == old.LayerId))
            light.LayerId = old.LayerId;
        return light;
    }

    /// <summary>
    /// Region triggers stop naming the imported lights the file no longer has (as deleting one
    /// does): <paramref name="replacedLightIds"/> are the ids taken off before, the document's
    /// current lights are kept.
    /// </summary>
    internal static void ClearTriggersForGoneLights(MapDocumentDto document, HashSet<Guid> replacedLightIds)
    {
        replacedLightIds.ExceptWith(document.Lights.Select(l => l.Id));
        foreach (var trigger in document.Regions.SelectMany(r => r.Triggers).Where(t => t.LightId is { } id && replacedLightIds.Contains(id)))
            trigger.LightId = null;
    }

    /// <summary>
    /// Takes the imported regions off the document for a re-import, kept by their shape (kind, points
    /// and radius to a thousandth), so a region the file brings again finds what the GM set on the one
    /// it replaces. Also returns their ids, for the trigger cleanup.
    /// </summary>
    internal static Dictionary<string, Queue<MapRegionDto>> RemoveImportedRegions(MapDocumentDto document, out HashSet<Guid> replacedRegionIds, out int replaced)
    {
        var previous = new Dictionary<string, Queue<MapRegionDto>>();
        foreach (var old in document.Regions.Where(r => r.Imported))
        {
            var key = ShapeKey(old);
            if (!previous.TryGetValue(key, out var queue))
                previous[key] = queue = new Queue<MapRegionDto>();
            queue.Enqueue(old);
        }
        replacedRegionIds = document.Regions.Where(r => r.Imported).Select(r => r.Id).ToHashSet();
        replaced = document.Regions.RemoveAll(r => r.Imported);
        return previous;
    }

    /// <summary>
    /// Region triggers stop naming the imported regions the file no longer has (as deleting one
    /// does): <paramref name="replacedRegionIds"/> are the ids taken off before and the document's
    /// current regions kept, so a trigger naming some other unknown id is left alone.
    /// </summary>
    internal static void ClearTriggersForGoneRegions(MapDocumentDto document, HashSet<Guid> replacedRegionIds)
    {
        replacedRegionIds.ExceptWith(document.Regions.Select(r => r.Id));
        foreach (var trigger in document.Regions.SelectMany(r => r.Triggers).Where(t => t.MoveToRegionId is { } id && replacedRegionIds.Contains(id)))
            trigger.MoveToRegionId = null;
    }

    /// <summary>
    /// What the file says about a region just placed (its own copy: several shapes share one Foundry region). It
    /// waits for the GM to set it up unless it replaces <paramref name="old"/>, which the GM set up, and the file
    /// still says the same; one imported before this was kept counts as set up when it has triggers. A suggestion the
    /// GM took off stays declined, whatever the file suggests now.
    /// </summary>
    internal static MapRegionFileDto? FileSays(MapRegionFileDto? says, MapRegionDto? old)
    {
        if (says == null)
            return null;
        string Key(MapRegionFileDto file, bool setUp, bool declined = false) => JsonSerializer.Serialize(new MapRegionFileDto
        {
            Terrain = file.Terrain, Behaviors = [.. file.Behaviors], Effect = file.Effect, DamageSV = file.DamageSV,
            DamageType = file.DamageType, DamageLocation = file.DamageLocation, Notes = file.Notes, SetUp = setUp, Declined = declined
        });
        var setUp = old != null && (old.File is { } before
            ? before.SetUp && Key(before, false) == Key(says, false)
            : old.Triggers.Count > 0);
        var declined = old is { Triggers.Count: 0, File: { } was } && (was.Declined || was.SetUp && (was.Effect != null || was.DamageSV != null));
        return JsonSerializer.Deserialize<MapRegionFileDto>(Key(says, setUp, declined));
    }

    // A region's shape to a thousandth: its kind, its points and its radius, for matching an
    // imported region a re-import replaces (a Foundry scene brings its regions back the same way).
    // The key compares by value (a tuple holding an array would compare the array by reference,
    // and a re-imported region would never find the one it replaces)
    internal static string ShapeKey(MapRegionDto region)
    {
        var key = new System.Text.StringBuilder();
        key.Append((int)region.Shape).Append(':');
        foreach (var point in region.Points)
            key.Append(Math.Round(point.X * 1000)).Append(',').Append(Math.Round(point.Y * 1000)).Append(';');
        key.Append('#').Append(Math.Round(region.Radius * 1000));
        return key.ToString();
    }
}
