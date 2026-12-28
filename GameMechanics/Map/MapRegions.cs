using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Messaging;
using GameMechanics.Security;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

// Regions and triggers (design/BATTLE_MAP.md "Regions and triggers", "Built (stage 9)"): the GM's
// region editor on a library map (MapRegionEditor) and on a scene (SceneRegionEditor), what the GM's
// editor reads (LibraryMapRegions, SceneRegions; players are never sent regions), and the pure
// geometry of triggers: where a path crosses regions, which triggers that fires, where a stop
// trigger ends a move (RegionTriggers). Firing them is SceneTriggers' (SceneTriggers.cs).

/// <summary>The refusals and notices of the region commands, for the user.</summary>
public static class RegionMessages
{
    public const string RegionGone = "That region is no longer there.";
    public const string TriggerGone = "That trigger is no longer there.";
    public const string NoRectangle = "A rectangle needs two corners that aren't in a line.";
    public const string NoCircle = "A circle needs a middle and a radius.";
    public const string NoPolygon = "A polygon needs at least three corners around an area.";

    /// <summary>What a player whose move a trigger stopped is told (nothing about the region).</summary>
    public const string Stopped = "Something stops the move here.";

    /// <summary>An effect template that is gone when a region is set up with it.</summary>
    public static string EffectGone(string? name) =>
        $"The effect {(string.IsNullOrWhiteSpace(name) ? "chosen" : $"\"{name}\"")} was deleted: pick another one. Nothing was saved.";

    /// <summary>A region whose triggers came to do more than the setup screen shows since it was read.</summary>
    public static string TriggersChanged(string name) =>
        $"The triggers of \"{name}\" were changed in the region editor meanwhile. Nothing was saved.";

    public static string TooManyRegions => $"A map can have at most {MapRegionChanges.MaxRegions} regions.";
    public static string TooManyTriggers => $"A region can have at most {MapRegionChanges.MaxTriggers} triggers.";
}

/// <summary>Regions (with their triggers) as JSON, the way the region editor sends and reads them.</summary>
public static class MapRegionJson
{
    public static string Serialize(MapRegionDto region) => JsonSerializer.Serialize(region);

    public static MapRegionDto Deserialize(string json) =>
        JsonSerializer.Deserialize<MapRegionDto>(json) ?? throw new InvalidOperationException(RegionMessages.RegionGone);

    public static string SerializeList<T>(List<T> items) => JsonSerializer.Serialize(items);

    public static List<T> DeserializeList<T>(string? json) =>
        string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<List<T>>(json) ?? [];

    /// <summary>A deep copy.</summary>
    public static MapRegionDto Copy(MapRegionDto region) => Deserialize(Serialize(region));
}

/// <summary>
/// The changes the region editor makes to a map document (a library map's or a scene's), in grid
/// squares. Pure: the commands load, call these and save. A region's shape isn't changed once drawn
/// (delete and redraw, as walls); its name, notes, terrain and triggers are.
/// </summary>
public static class MapRegionChanges
{
    public const int MaxRegions = 1000;
    public const int MaxTriggers = 10;
    public const int MaxPoints = 500;
    public const int MaxNameLength = 80;
    public const int MaxNotesLength = 2000;
    public const int MaxTextLength = 500;

    /// <summary>
    /// Adds a drawn region of <paramref name="shape"/> (<paramref name="points"/>: x0, y0, x1, y1, ...
    /// in squares; a rectangle's two opposite corners, a circle's middle with <paramref name="radius"/>
    /// squares, a polygon's corners) on the document's Regions layer (made if missing, hidden from
    /// players), named "Region N", with no triggers. Throws <see cref="InvalidOperationException"/>
    /// (a message for the user) for a shape with no area or too many regions.
    /// </summary>
    public static MapRegionDto Add(MapDocumentDto doc, MapRegionShape shape, IReadOnlyList<double> points, double radius)
    {
        if (doc.Regions.Count >= MaxRegions)
            throw new InvalidOperationException(RegionMessages.TooManyRegions);
        if (points.Count / 2 > MaxPoints)
            throw new InvalidOperationException($"A region can have at most {MaxPoints} corners.");
        var corners = new List<MapPointDto>();
        for (int i = 0; i + 1 < points.Count; i += 2)
            corners.Add(OnMap(doc, points[i], points[i + 1]));

        var region = new MapRegionDto { Id = Guid.NewGuid(), Shape = shape };
        switch (shape)
        {
            case MapRegionShape.Rectangle:
                if (corners.Count < 2)
                    throw new InvalidOperationException(RegionMessages.NoRectangle);
                var (a, b) = (corners[0], corners[1]);
                if (Math.Abs(a.X - b.X) < 0.01 || Math.Abs(a.Y - b.Y) < 0.01)
                    throw new InvalidOperationException(RegionMessages.NoRectangle);
                region.Points = [new() { X = Math.Min(a.X, b.X), Y = Math.Min(a.Y, b.Y) }, new() { X = Math.Max(a.X, b.X), Y = Math.Max(a.Y, b.Y) }];
                break;
            case MapRegionShape.Circle:
                var size = Math.Max(doc.Grid.WidthSquares, doc.Grid.HeightSquares);
                if (corners.Count < 1 || !double.IsFinite(radius) || radius < 0.05)
                    throw new InvalidOperationException(RegionMessages.NoCircle);
                region.Points = [corners[0]];
                region.Radius = Math.Round(Math.Min(radius, Math.Max(size, 1)), 3);
                break;
            case MapRegionShape.Polygon:
                // A closing point on the first one isn't a corner of its own
                if (corners.Count > 3 && Same(corners[0], corners[^1]))
                    corners.RemoveAt(corners.Count - 1);
                if (corners.Count < 3 || Math.Abs(Area(corners)) < 0.01)
                    throw new InvalidOperationException(RegionMessages.NoPolygon);
                region.Points = corners;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(shape));
        }
        region.LayerId = UniversalVtt.Layer(doc, MapLayerKind.Regions, "Regions", visibleToPlayers: false, orderIfNew: UniversalVtt.MaxOrder(doc) + 1).Id;
        var n = doc.Regions.Count + 1;
        while (doc.Regions.Any(r => r.Name == $"Region {n}"))
            n++;
        region.Name = $"Region {n}";
        doc.Regions.Add(region);
        return region;
    }

    /// <summary>
    /// Sets region <paramref name="settings"/>.Id's name, notes, terrain and triggers from
    /// <paramref name="settings"/> (its shape and layer stay). A trigger keeps the
    /// <see cref="MapRegionTriggerDto.Fired"/> it has stored (an edit from a copy read before it fired
    /// doesn't re-arm it: <see cref="Rearm"/> does); on a library map nothing has fired. Throws
    /// <see cref="InvalidOperationException"/> when the region is gone or there are too many triggers.
    /// </summary>
    public static MapRegionDto Update(MapDocumentDto doc, MapRegionDto settings, bool isScene) =>
        Update(doc, settings, isScene, null);

    /// <summary>
    /// <see cref="Update(MapDocumentDto, MapRegionDto, bool)"/> with the table's other scenes a trigger's
    /// stairs may go to (stage 24): <paramref name="otherScene"/> gives a scene id's name and size, or
    /// null for one that isn't the table's (or is this scene): such stairs are dropped, as are all
    /// stairs on a library map; a point on the other scene is kept on it.
    /// </summary>
    public static MapRegionDto Update(MapDocumentDto doc, MapRegionDto settings, bool isScene, Func<int, TriggerSceneInfo?>? otherScene)
    {
        var region = doc.Regions.FirstOrDefault(r => r.Id == settings.Id)
            ?? throw new InvalidOperationException(RegionMessages.RegionGone);
        var triggers = settings.Triggers ?? [];
        if (triggers.Count > MaxTriggers)
            throw new InvalidOperationException(RegionMessages.TooManyTriggers);
        region.Name = Text(settings.Name, MaxNameLength) is { Length: > 0 } name ? name : region.Name;
        region.Notes = Text(settings.Notes, MaxNotesLength) ?? string.Empty;
        var terrain = Enum.IsDefined(settings.Terrain) ? settings.Terrain : MapTerrain.Normal;
        // A re-import keeps a terrain the GM changed on an imported region
        if (region.Imported && region.Terrain != terrain)
            region.TerrainSetByGm = true;
        region.Terrain = terrain;
        region.Darkness = settings.Darkness;
        // Stage 22: the TV a search must reach to find it (null: only the GM knows of it)
        region.NoticeTV = MapSearch.CleanNoticeTV(settings.NoticeTV);
        var stored = region.Triggers.ToDictionary(t => t.Id);
        var kept = new List<MapRegionTriggerDto>();
        foreach (var t in triggers)
        {
            var trigger = Clean(doc, t, isScene ? otherScene : null);
            if (trigger.Id == Guid.Empty || kept.Any(k => k.Id == trigger.Id))
                trigger.Id = Guid.NewGuid();
            trigger.Fired = isScene && stored.TryGetValue(trigger.Id, out var was) && was.Fired;
            kept.Add(trigger);
        }
        region.Triggers = kept;
        if (region.File != null)
            region.File.SetUp = true;
        return region;
    }

    /// <summary>Re-arms a region's once-only triggers that have fired (a scene's); false when none had.</summary>
    public static bool Rearm(MapDocumentDto doc, Guid regionId)
    {
        var region = doc.Regions.FirstOrDefault(r => r.Id == regionId)
            ?? throw new InvalidOperationException(RegionMessages.RegionGone);
        var changed = false;
        foreach (var t in region.Triggers.Where(t => t.Fired))
        {
            t.Fired = false;
            changed = true;
        }
        return changed;
    }

    /// <summary>Takes a region off the document (and off the triggers that move tokens to it); false when it was already gone.</summary>
    public static bool Delete(MapDocumentDto doc, Guid regionId)
    {
        if (doc.Regions.RemoveAll(r => r.Id == regionId) == 0)
            return false;
        foreach (var trigger in doc.Regions.SelectMany(r => r.Triggers).Where(t => t.MoveToRegionId == regionId))
            trigger.MoveToRegionId = null;
        return true;
    }

    /// <summary>The lowest SV a trigger's damage may have (stage 24); below it there is no damage action.</summary>
    public const int MinDamageSV = 1;

    /// <summary>The highest SV a trigger's damage may have (stage 24).</summary>
    public const int MaxDamageSV = 30;

    // A trigger as the editor may set it: known values, texts trimmed and capped, a point on the map;
    // stairs only to another scene of the table (otherScene; none on a library map), instead of a move
    // on this one
    private static MapRegionTriggerDto Clean(MapDocumentDto doc, MapRegionTriggerDto t, Func<int, TriggerSceneInfo?>? otherScene)
    {
        var trigger = Clean(doc, t);
        if (t.MoveToSceneId is not { } sceneId || otherScene?.Invoke(sceneId) is not { } scene)
            return trigger;
        trigger.MoveToSceneId = sceneId;
        trigger.MoveToSceneName = Text(scene.Name, MaxNameLength) ?? $"Scene {sceneId}";
        trigger.MoveToScenePoint = t.MoveToScenePoint is { } p && double.IsFinite(p.X) && double.IsFinite(p.Y)
            ? new MapPointDto
            {
                X = Math.Round(Math.Clamp(p.X, 0, Math.Max(scene.WidthSquares, 0)), 3),
                Y = Math.Round(Math.Clamp(p.Y, 0, Math.Max(scene.HeightSquares, 0)), 3)
            }
            : null;
        trigger.MoveToRegionId = null;
        trigger.MoveToPoint = null;
        return trigger;
    }

    private static MapRegionTriggerDto Clean(MapDocumentDto doc, MapRegionTriggerDto t) => new()
    {
        Id = t.Id,
        When = Enum.IsDefined(t.When) ? t.When : MapTriggerWhen.TokenEnters,
        Automatic = t.Automatic,
        Armed = t.Armed,
        OnceOnly = t.OnceOnly,
        Who = Enum.IsDefined(t.Who) ? t.Who : MapTriggerWho.Anyone,
        StopToken = t.StopToken,
        Message = Text(t.Message, MaxTextLength),
        MessageTo = Enum.IsDefined(t.MessageTo) ? t.MessageTo : MapTriggerMessageTo.Table,
        // Only an overlay or object layer is revealed and hidden (stage 6, MapLayers.CanReveal)
        RevealLayerId = t.RevealLayerId is { } reveal && doc.Layers.Any(l => l.Id == reveal && MapLayers.CanReveal(l.Kind)) ? reveal : null,
        HideLayerId = t.HideLayerId is { } hide && doc.Layers.Any(l => l.Id == hide && MapLayers.CanReveal(l.Kind)) ? hide : null,
        EffectTemplateId = t.EffectTemplateId is > 0 ? t.EffectTemplateId : null,
        EffectName = t.EffectTemplateId is > 0 ? Text(t.EffectName, MaxNameLength) : null,
        DoorId = t.DoorId is { } door && doc.Walls.Any(w => w.Id == door && w.Door != MapDoorKind.None) ? door : null,
        DoorState = Enum.IsDefined(t.DoorState) ? t.DoorState : MapDoorState.Closed,
        LightId = t.LightId is { } light && doc.Lights.Any(l => l.Id == light) ? light : null,
        LightOn = t.LightOn,
        MoveToRegionId = t.MoveToRegionId is { } to && doc.Regions.Any(r => r.Id == to) ? to : null,
        MoveToPoint = t.MoveToPoint is { } p && double.IsFinite(p.X) && double.IsFinite(p.Y) ? OnMap(doc, p.X, p.Y) : null,
        // Damage (stage 24): a fixed SV, a known type (Bashing otherwise) and location (the torso otherwise)
        // (below 1: no damage action)
        DamageSV = t.DamageSV is >= MinDamageSV and var sv ? Math.Min(sv, MaxDamageSV) : null,
        DamageType = t.DamageSV is >= MinDamageSV ? TriggerDamage.TypeOf(t).ToString() : null,
        DamageLocation = t.DamageSV is >= MinDamageSV ? TriggerDamage.LocationOf(t).ToString() : null,
        GmNote = Text(t.GmNote, MaxTextLength)
    };

    private static string? Text(string? text, int max)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;
        return trimmed.Length > max ? trimmed[..max] : trimmed;
    }

    private static bool Same(MapPointDto a, MapPointDto b) => Math.Abs(a.X - b.X) < 1e-6 && Math.Abs(a.Y - b.Y) < 1e-6;

    // Shoelace: signed area in squares²
    private static double Area(IReadOnlyList<MapPointDto> p)
    {
        double sum = 0;
        for (int i = 0, j = p.Count - 1; i < p.Count; j = i++)
            sum += (p[j].X + p[i].X) * (p[j].Y - p[i].Y);
        return sum / 2;
    }

    // On the map, to a thousandth of a square
    private static MapPointDto OnMap(MapDocumentDto doc, double x, double y)
    {
        static double One(double value, int size) =>
            double.IsFinite(value) ? Math.Round(Math.Clamp(value, 0, Math.Max(size, 0)), 3) : 0;
        return new MapPointDto { X = One(x, doc.Grid.WidthSquares), Y = One(y, doc.Grid.HeightSquares) };
    }
}

/// <summary>Another scene of the table a trigger's stairs may go to (stage 24): its name and size in squares.</summary>
public sealed record TriggerSceneInfo(string Name, int WidthSquares, int HeightSquares);

/// <summary>
/// A trigger's damage (stage 24, design/BATTLE_MAP.md "Decisions on #293", question 40): a fixed SV of
/// one damage type at one hit location, dealt through the damage path as a hit is (armor absorbs). The
/// trigger makes no roll of its own; the damage path rolls what it rolls for any hit (the armor skill
/// check, the damage table's dice for the SV).
/// </summary>
public static class TriggerDamage
{
    /// <summary>Where the damage lands when the trigger doesn't say: the torso (default; for Rocky).</summary>
    public const Combat.HitLocation DefaultLocation = Combat.HitLocation.Torso;

    /// <summary>The trigger's damage type (Bashing when unknown).</summary>
    public static Combat.DamageType TypeOf(MapRegionTriggerDto t) =>
        Enum.TryParse<Combat.DamageType>(t.DamageType, ignoreCase: true, out var type) && Enum.IsDefined(type) ? type : Combat.DamageType.Bashing;

    /// <summary>The trigger's hit location (<see cref="DefaultLocation"/> when unknown).</summary>
    public static Combat.HitLocation LocationOf(MapRegionTriggerDto t) =>
        Enum.TryParse<Combat.HitLocation>(t.DamageLocation, ignoreCase: true, out var location) && Enum.IsDefined(location) ? location : DefaultLocation;

    /// <summary>"SV 4 Cutting (Torso)".</summary>
    public static string Describe(MapRegionTriggerDto t) => $"SV {t.DamageSV ?? 0} {TypeOf(t)} ({LocationOf(t)})";
}

/// <summary>Where a path crosses a region's edge.</summary>
/// <param name="Region">The region (the document's own entry).</param>
/// <param name="Enters">Into the region (else out of it).</param>
/// <param name="Meters">How far along the path, in meters.</param>
/// <param name="X">Where, in squares.</param>
/// <param name="Y">Where, in squares.</param>
public sealed record RegionCrossing(MapRegionDto Region, bool Enters, double Meters, double X, double Y);

/// <summary>A trigger that fires: on which region, why, and for which token (none: fired by hand with nobody inside).</summary>
public sealed record RegionTriggerHit(MapRegionDto Region, MapRegionTriggerDto Trigger, MapTriggerWhen When, SceneTokenDto? Token);

/// <summary>What a move does in the regions: the triggers it fires and, when one stops it, where it ends (squares).</summary>
public sealed record RegionMovePlan(IReadOnlyList<RegionTriggerHit> Hits, (double X, double Y)? StopAt)
{
    public static RegionMovePlan None { get; } = new([], null);

    /// <summary>When a stop trigger ends the move: the path walked, its points up to <see cref="StopAt"/> (squares).</summary>
    public IReadOnlyList<(double X, double Y)>? Walked { get; init; }
}

/// <summary>
/// The geometry of triggers (design/BATTLE_MAP.md "Built (stage 9)"): a token is in a region when its
/// middle is strictly inside the region's shape (in meters; a token on the edge isn't, as a path
/// along the edge isn't in it: <see cref="MapGeometry.PathLength"/>). On a bridge (clear ground) over an
/// impassable region it isn't in that one, so a chasm's trigger doesn't fire on who crosses it. Pure.
/// </summary>
public static class RegionTriggers
{
    /// <summary>How far short of a region's edge a stop trigger leaves the token's middle, in meters.</summary>
    public const double StopStandoffMeters = MapGeometry.WallStandoff;

    /// <summary>Whether the point (squares) is inside the region.</summary>
    public static bool Inside(MapDocumentDto doc, MapRegionDto region, double x, double y)
    {
        var mps = MapWallMapping.MetersPerSquare(doc);
        var point = new MapPoint(x * mps, y * mps);
        return MapMovement.Shape(region, mps) is { } shape && Inside(shape, point) && !Bridges(doc, region).Any(b => b.Contains(point));
    }

    // The clear ground that keeps a token out of an impassable region (none for another: a trap on a bridge fires)
    private static IReadOnlyList<IMapShape> Bridges(MapDocumentDto doc, MapRegionDto region) =>
        region.Terrain == MapTerrain.Impassable ? [.. MapMovement.RegionsOf(doc, MapTerrain.Clear).Select(r => r.Shape)] : [];

    /// <summary>
    /// Whether the point (meters) is inside the shape: strictly inside - a point on the edge isn't, as a
    /// path along the edge isn't in it. The one test for "in", shared by the region's own reads and the
    /// hazards' (MapHazards.DistanceTo).
    /// </summary>
    public static bool Inside(IMapShape shape, MapPoint point) => shape.Contains(point) && !shape.IsOnEdge(point);

    /// <summary>
    /// Whether the token's middle (squares) stands in the region or on its edge (or within a hair of it):
    /// where a token stands when a way is planned round the region's outline (a trap), it counts as in -
    /// an outline through the token's own position would wall it in. <see cref="Inside(MapDocumentDto, MapRegionDto, double, double)"/>
    /// is the strict test: a token whose middle is on the edge isn't in the region.
    /// </summary>
    public static bool InsideOrEdge(MapDocumentDto doc, MapRegionDto region, double x, double y)
    {
        var mps = MapWallMapping.MetersPerSquare(doc);
        return MapMovement.Shape(region, mps) is { } shape && shape.Contains(new MapPoint(x * mps, y * mps));
    }

    /// <summary>
    /// Where <paramref name="path"/> (squares, from where the token stands) crosses into and out of
    /// the document's regions, in order along it: from where it starts inside or outside each
    /// region, every change. Running along an edge changes nothing.
    /// </summary>
    public static List<RegionCrossing> Crossings(MapDocumentDto doc, IReadOnlyList<(double X, double Y)> path)
    {
        var result = new List<RegionCrossing>();
        if (path.Count < 2)
            return result;
        var mps = MapWallMapping.MetersPerSquare(doc);
        var points = path.Select(p => new MapPoint(p.X * mps, p.Y * mps)).ToList();
        // Only regions in play: a hidden layer's regions don't trigger (stage 6, MapLayers)
        foreach (var region in MapLayers.RegionsInPlay(doc))
        {
            if (MapMovement.Shape(region, mps) is not { } shape)
                continue;
            var bridges = Bridges(doc, region);
            bool In(MapPoint p) => Inside(shape, p) && !bridges.Any(b => b.Contains(p));
            var inside = In(points[0]);
            double travelled = 0;
            for (int i = 1; i < points.Count; i++)
            {
                var a = points[i - 1];
                var b = points[i];
                var length = a.DistanceTo(b);
                if (length < MapGeometry.Epsilon)
                    continue;
                var cuts = shape.EdgeCrossings(a, b).Concat(bridges.SelectMany(s => s.EdgeCrossings(a, b)))
                    .Append(0).Append(1).Order().ToList();
                for (int c = 1; c < cuts.Count; c++)
                {
                    if (cuts[c] - cuts[c - 1] < MapGeometry.Epsilon)
                        continue;
                    var now = In(a + (b - a) * ((cuts[c] + cuts[c - 1]) / 2));
                    if (now == inside)
                        continue;
                    // A bridge drawn a hair short of the edge: stepped over, as the move does (MapGround)
                    if (now && bridges.Count > 0 && c < cuts.Count - 1 && (cuts[c] - cuts[c - 1]) * length < MapGround.CrackMeters(mps)
                        && !In(a + (b - a) * ((cuts[c] + cuts[c + 1]) / 2)))
                        continue;
                    var at = a + (b - a) * cuts[c - 1];
                    result.Add(new RegionCrossing(region, now, travelled + cuts[c - 1] * length, at.X / mps, at.Y / mps));
                    inside = now;
                }
                travelled += length;
            }
        }
        // Stable: regions crossed at the same point keep the document's order
        return result.OrderBy(r => r.Meters).ToList();
    }

    /// <summary>Whether <paramref name="token"/> is one <paramref name="who"/> means: a character's
    /// token (objects never fire triggers), a player character's or an NPC's.</summary>
    public static bool Matches(MapTriggerWho who, SceneTokenDto token) =>
        token.Kind == SceneTokenKind.Character && token.Character is { } c && who switch
        {
            MapTriggerWho.PcsOnly => !c.IsNpc,
            MapTriggerWho.NpcsOnly => c.IsNpc,
            _ => true
        };

    /// <summary>Whether <paramref name="trigger"/> could still fire on its own: not one the GM fires by
    /// hand, armed, and not a once-only one that has fired. The one test for "could still fire", shared by
    /// <see cref="Fires"/> and the hazards' reads (MapHazards).</summary>
    public static bool CouldFire(MapRegionTriggerDto trigger) =>
        trigger.When != MapTriggerWhen.Manual && trigger.Armed && !(trigger.OnceOnly && trigger.Fired);

    /// <summary>Whether <paramref name="trigger"/> fires for <paramref name="token"/> on
    /// <paramref name="when"/>: armed, not a once-only one that has fired, and for that token.</summary>
    public static bool Fires(MapRegionTriggerDto trigger, MapTriggerWhen when, SceneTokenDto token) =>
        trigger.When == when && CouldFire(trigger) && Matches(trigger.Who, token);

    /// <summary>
    /// A token's move from (<paramref name="fromX"/>, <paramref name="fromY"/>) to
    /// (<paramref name="toX"/>, <paramref name="toY"/>) (squares; the path walls already allow) through
    /// the document's regions: the enter and leave triggers it fires, in order along the path, each
    /// trigger once. With <paramref name="stops"/> (a player's move) the first crossing with a stop
    /// trigger ends it <see cref="StopStandoffMeters"/> short of the edge (never behind where it
    /// started), and nothing further along fires.
    /// </summary>
    public static RegionMovePlan PlanMove(MapDocumentDto doc, SceneTokenDto token, double fromX, double fromY, double toX, double toY, bool stops) =>
        PlanMove(doc, token, [(fromX, fromY), (toX, toY)], stops);

    /// <summary>
    /// <see cref="PlanMove(MapDocumentDto, SceneTokenDto, double, double, double, double, bool)"/> along a
    /// path of several legs (squares, from where the token stands; stage 10, an NPC agent's move round
    /// walls): a stop ends it <see cref="StopStandoffMeters"/> short of the edge along the path, and
    /// <see cref="RegionMovePlan.Walked"/> is the part walked.
    /// </summary>
    public static RegionMovePlan PlanMove(MapDocumentDto doc, SceneTokenDto token, IReadOnlyList<(double X, double Y)> path, bool stops)
    {
        if (token.Kind != SceneTokenKind.Character || doc.Regions.Count == 0 || path.Count < 2)
            return RegionMovePlan.None;
        var hits = new List<RegionTriggerHit>();
        double? stopMeters = null;
        foreach (var crossing in Crossings(doc, path))
        {
            if (stopMeters is { } stop && crossing.Meters > stop + MapGeometry.Epsilon)
                break;
            var when = crossing.Enters ? MapTriggerWhen.TokenEnters : MapTriggerWhen.TokenLeaves;
            foreach (var trigger in crossing.Region.Triggers)
            {
                if (!Fires(trigger, when, token) || hits.Any(h => h.Trigger.Id == trigger.Id))
                    continue;
                hits.Add(new RegionTriggerHit(crossing.Region, trigger, when, token));
                if (stops && trigger.StopToken && stopMeters == null)
                    stopMeters = crossing.Meters;
            }
        }
        if (stopMeters is not { } meters)
            return new RegionMovePlan(hits, null);
        // Walk the path to the stop (never behind where it started)
        var mps = MapWallMapping.MetersPerSquare(doc);
        var left = Math.Max(0, meters - StopStandoffMeters);
        var walked = new List<(double X, double Y)> { path[0] };
        for (var i = 1; i < path.Count; i++)
        {
            var (ax, ay) = path[i - 1];
            var (bx, by) = path[i];
            var length = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay)) * mps;
            if (length >= left - MapGeometry.Epsilon)
            {
                var fraction = length < MapGeometry.Epsilon ? 0 : left / length;
                walked.Add((ax + (bx - ax) * fraction, ay + (by - ay) * fraction));
                break;
            }
            walked.Add(path[i]);
            left -= length;
        }
        return new RegionMovePlan(hits, walked[^1]) { Walked = walked };
    }

    /// <summary>The triggers that fire for tokens inside regions when a round ends, each token once per trigger.</summary>
    public static List<RegionTriggerHit> RoundEnd(MapDocumentDto doc, IEnumerable<SceneTokenDto> tokens)
    {
        var hits = new List<RegionTriggerHit>();
        var list = tokens.ToList();
        // Only regions in play (stage 6, MapLayers)
        foreach (var region in MapLayers.RegionsInPlay(doc))
        {
            foreach (var trigger in region.Triggers.Where(t => t.When == MapTriggerWhen.TokenEndsRoundInside))
            {
                foreach (var token in list)
                {
                    if (!Fires(trigger, MapTriggerWhen.TokenEndsRoundInside, token) || !Inside(doc, region, token.X, token.Y))
                        continue;
                    hits.Add(new RegionTriggerHit(region, trigger, MapTriggerWhen.TokenEndsRoundInside, token));
                    // Once only: one token sets it off
                    if (trigger.OnceOnly)
                        break;
                }
            }
        }
        return hits;
    }

    /// <summary>Marks the once-only triggers among <paramref name="hits"/> fired (they are the
    /// document's own entries); true when any was.</summary>
    public static bool MarkFired(IEnumerable<RegionTriggerHit> hits)
    {
        var changed = false;
        foreach (var hit in hits.Where(h => h.Trigger.OnceOnly && !h.Trigger.Fired))
        {
            hit.Trigger.Fired = true;
            changed = true;
        }
        return changed;
    }

    /// <summary>The middle of a region, in squares: a rectangle's or circle's, a polygon's centroid.</summary>
    public static (double X, double Y) Middle(MapRegionDto region)
    {
        var p = region.Points;
        if (p.Count == 0)
            return (0, 0);
        if (region.Shape == MapRegionShape.Circle || p.Count == 1)
            return (p[0].X, p[0].Y);
        if (region.Shape == MapRegionShape.Rectangle)
            return ((p[0].X + p[1].X) / 2, (p[0].Y + p[1].Y) / 2);
        double area = 0, cx = 0, cy = 0;
        for (int i = 0, j = p.Count - 1; i < p.Count; j = i++)
        {
            var cross = p[j].X * p[i].Y - p[i].X * p[j].Y;
            area += cross;
            cx += (p[j].X + p[i].X) * cross;
            cy += (p[j].Y + p[i].Y) * cross;
        }
        var centroid = Math.Abs(area) < 1e-9 ? (p.Average(q => q.X), p.Average(q => q.Y)) : (cx / (3 * area), cy / (3 * area));
        // A concave polygon's centroid can lie outside it (an L, a C): then the sampled point inside
        // it farthest from its edges
        if (MapMovement.Shape(region, 1.0) is not MapPolygon shape || Inside(shape, new MapPoint(centroid.Item1, centroid.Item2)))
            return centroid;
        return DeepestPoint(shape) ?? centroid;
    }

    /// <summary>How many samples a side <see cref="DeepestPoint"/> takes.</summary>
    private const int MiddleSamples = 24;

    // The sample point inside the polygon farthest from its edges (an approximate pole of
    // inaccessibility), or null when no sample is inside
    private static (double X, double Y)? DeepestPoint(MapPolygon shape)
    {
        double x0 = shape.Points.Min(q => q.X), x1 = shape.Points.Max(q => q.X);
        double y0 = shape.Points.Min(q => q.Y), y1 = shape.Points.Max(q => q.Y);
        (double X, double Y)? best = null;
        var bestDepth = double.MinValue;
        for (var i = 0; i < MiddleSamples; i++)
        {
            for (var j = 0; j < MiddleSamples; j++)
            {
                var point = new MapPoint(x0 + (x1 - x0) * (i + 0.5) / MiddleSamples, y0 + (y1 - y0) * (j + 0.5) / MiddleSamples);
                if (!Inside(shape, point))
                    continue;
                var depth = double.MaxValue;
                for (int a = 0, b = shape.Points.Count - 1; a < shape.Points.Count; b = a++)
                    depth = Math.Min(depth, MapGeometry.DistanceToSegment(point, shape.Points[b], shape.Points[a]));
                if (depth > bestDepth)
                {
                    bestDepth = depth;
                    best = (point.X, point.Y);
                }
            }
        }
        return best;
    }

    /// <summary>Whether a trigger does anything beyond telling the GM (and stopping the token, which happens at once).</summary>
    public static bool HasActions(MapRegionTriggerDto t) =>
        !string.IsNullOrWhiteSpace(t.Message) || t.RevealLayerId != null || t.HideLayerId != null
        || t.EffectTemplateId != null || t.DoorId != null || t.LightId != null || t.MoveToRegionId != null || t.MoveToPoint != null
        || t.MoveToSceneId != null || t.DamageSV != null;

    /// <summary>What a trigger would do, one phrase each ("put Prone on Alia"), for the GM's prompt.</summary>
    public static List<string> Describe(MapDocumentDto doc, MapRegionTriggerDto t, string tokenName)
    {
        var who = string.IsNullOrWhiteSpace(tokenName) ? "the token" : tokenName;
        string LayerName(Guid id) => doc.Layers.FirstOrDefault(l => l.Id == id)?.Name is { Length: > 0 } n ? n : "a layer";
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(t.Message))
            parts.Add(t.MessageTo == MapTriggerMessageTo.Player ? $"tell {who}'s player \"{t.Message}\"" : $"tell the table \"{t.Message}\"");
        if (t.RevealLayerId is { } reveal)
            parts.Add($"reveal the layer {LayerName(reveal)}");
        if (t.HideLayerId is { } hide)
            parts.Add($"hide the layer {LayerName(hide)}");
        if (t.EffectTemplateId != null)
            parts.Add($"put {(string.IsNullOrWhiteSpace(t.EffectName) ? "an effect" : t.EffectName)} on {who}");
        if (t.DamageSV != null)
            parts.Add($"deal {who} {TriggerDamage.Describe(t)} damage");
        if (t.DoorId is { } doorId)
            parts.Add(MapWallChanges.DoorPhrase(doc.Walls.FirstOrDefault(w => w.Id == doorId)?.Door ?? MapDoorKind.Door, t.DoorState));
        if (t.LightId is { } lightId)
            parts.Add($"turn the light {(doc.Lights.FirstOrDefault(l => l.Id == lightId) is { } light ? MapLightInfo.LabelOf(light) : "(gone)")} {(t.LightOn ? "on" : "off")}");
        if (t.MoveToSceneId != null)
            parts.Add($"take {who} to the scene {(string.IsNullOrWhiteSpace(t.MoveToSceneName) ? "(another scene)" : t.MoveToSceneName)}"
                + (t.MoveToScenePoint is { } sp ? $" at ({MapMovement.M(sp.X)}, {MapMovement.M(sp.Y)})" : ""));
        else if (t.MoveToRegionId is { } to)
            parts.Add($"move {who} to {(doc.Regions.FirstOrDefault(r => r.Id == to)?.Name is { Length: > 0 } rn ? rn : "another region")}");
        else if (t.MoveToPoint is { } p)
            parts.Add($"move {who} to ({MapMovement.M(p.X)}, {MapMovement.M(p.Y)})");
        return parts;
    }

    /// <summary>"Alia entered", "Alia left", "Alia ended the round in", "fired by the GM in".</summary>
    public static string Verb(MapTriggerWhen when) => when switch
    {
        MapTriggerWhen.TokenEnters => "entered",
        MapTriggerWhen.TokenLeaves => "left",
        MapTriggerWhen.TokenEndsRoundInside => "ended the round in",
        _ => "was in"
    };
}

/// <summary>
/// The region editor on a library map (design/BATTLE_MAP.md "Built (stage 9)"): its owner (a game
/// master) or an administrator draws a region, changes its name, notes, terrain and triggers, or
/// deletes it. Scenes already made from the map keep their own regions.
/// </summary>
[Serializable]
public class MapRegionEditor : CommandBase<MapRegionEditor>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(MapRegionEditor), new MapAccessRule(Csla.Rules.AuthorizationActions.EditObject));
    }

    public static readonly PropertyInfo<Guid> RegionIdProperty = RegisterProperty<Guid>(nameof(RegionId));
    /// <summary>The region drawn or changed (empty when a delete found it gone).</summary>
    public Guid RegionId
    {
        get => ReadProperty(RegionIdProperty);
        private set => LoadProperty(RegionIdProperty, value);
    }

    /// <summary>Draws a region (<see cref="MapRegionChanges.Add"/>).</summary>
    [Execute]
    private Task ExecuteAsync(int mapId, MapRegionShape shape, double[] points, double radius, [Inject] IMapDal mapDal, [Inject] IUnitOfWork unitOfWork) =>
        ChangeAsync(mapId, doc => MapRegionChanges.Add(doc, shape, points ?? [], radius).Id, mapDal, unitOfWork);

    /// <summary>Changes a region's name, notes, terrain and triggers (<paramref name="regionJson"/>: the region, <see cref="MapRegionJson"/>).</summary>
    [Execute]
    private Task ExecuteAsync(int mapId, string regionJson, [Inject] IMapDal mapDal, [Inject] IUnitOfWork unitOfWork) =>
        ChangeAsync(mapId, doc => MapRegionChanges.Update(doc, MapRegionJson.Deserialize(regionJson), isScene: false).Id, mapDal, unitOfWork);

    /// <summary>Deletes a region (one already gone does nothing).</summary>
    [Execute]
    private Task ExecuteAsync(int mapId, Guid regionId, [Inject] IMapDal mapDal, [Inject] IUnitOfWork unitOfWork) =>
        ChangeAsync(mapId, doc => MapRegionChanges.Delete(doc, regionId) ? regionId : Guid.Empty, mapDal, unitOfWork);

    private async Task ChangeAsync(int mapId, Func<MapDocumentDto, Guid> change, IMapDal mapDal, IUnitOfWork unitOfWork)
    {
        RegionId = await unitOfWork.RunAsync(async () =>
        {
            MapDto map;
            try
            {
                map = await mapDal.GetMapAsync(mapId);
            }
            catch (NotFoundException)
            {
                throw new InvalidOperationException(MapImportService.MapGoneMessage);
            }
            var id = change(map.Document);
            // Saved with the version it was read at, in the same unit of work
            if (id != Guid.Empty)
                await mapDal.SaveMapAsync(map);
            return id;
        });
    }
}

/// <summary>
/// The region editor on one of a table's scenes: the table's game master draws, changes, re-arms or
/// deletes the scene's own regions (the library map it came from doesn't change), then the GM's map
/// views fetch them again (<see cref="MapUpdateKind.RegionsChanged"/>; players aren't sent regions).
/// </summary>
[Serializable]
public class SceneRegionEditor : CommandBase<SceneRegionEditor>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(SceneRegionEditor), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    public static readonly PropertyInfo<Guid> RegionIdProperty = RegisterProperty<Guid>(nameof(RegionId));
    /// <summary>The region drawn or changed (empty when nothing changed).</summary>
    public Guid RegionId
    {
        get => ReadProperty(RegionIdProperty);
        private set => LoadProperty(RegionIdProperty, value);
    }

    /// <summary>Draws a region (<see cref="MapRegionChanges.Add"/>).</summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int sceneId, MapRegionShape shape, double[] points, double radius,
        [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork, [Inject(AllowNull = true)] IMapUpdateService? updates) =>
        ChangeAsync(tableId, sceneId, doc => MapRegionChanges.Add(doc, shape, points ?? [], radius).Id, sceneDal, unitOfWork, updates);

    /// <summary>Changes a region's name, notes, terrain and triggers (a trigger that has fired stays fired).</summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int sceneId, string regionJson,
        [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork, [Inject(AllowNull = true)] IMapUpdateService? updates) =>
        ChangeAsync(tableId, sceneId, async doc =>
        {
            // Stairs (stage 24) go only to another of the table's scenes
            var others = (await sceneDal.GetScenesByTableAsync(tableId)).Where(s => s.Id != sceneId)
                .ToDictionary(s => s.Id, s => new TriggerSceneInfo(s.Name, s.WidthSquares, s.HeightSquares));
            return MapRegionChanges.Update(doc, MapRegionJson.Deserialize(regionJson), isScene: true, id => others.GetValueOrDefault(id)).Id;
        }, sceneDal, unitOfWork, updates);

    /// <summary>Deletes a region (one already gone does nothing).</summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int sceneId, Guid regionId,
        [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork, [Inject(AllowNull = true)] IMapUpdateService? updates) =>
        ChangeAsync(tableId, sceneId, doc => MapRegionChanges.Delete(doc, regionId) ? regionId : Guid.Empty, sceneDal, unitOfWork, updates);

    /// <summary>Re-arms a region's once-only triggers that have fired (<paramref name="rearm"/> true).</summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int sceneId, Guid regionId, bool rearm,
        [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork, [Inject(AllowNull = true)] IMapUpdateService? updates) =>
        ChangeAsync(tableId, sceneId, doc => rearm && MapRegionChanges.Rearm(doc, regionId) ? regionId : Guid.Empty, sceneDal, unitOfWork, updates);

    private Task ChangeAsync(Guid tableId, int sceneId, Func<MapDocumentDto, Guid> change,
        ISceneDal sceneDal, IUnitOfWork unitOfWork, IMapUpdateService? updates) =>
        ChangeAsync(tableId, sceneId, doc => Task.FromResult(change(doc)), sceneDal, unitOfWork, updates);

    private async Task ChangeAsync(Guid tableId, int sceneId, Func<MapDocumentDto, Task<Guid>> change,
        ISceneDal sceneDal, IUnitOfWork unitOfWork, IMapUpdateService? updates)
    {
        var sightChanged = false;
        RegionId = await unitOfWork.RunAsync(async () =>
        {
            SceneDto scene;
            try
            {
                scene = await sceneDal.GetSceneAsync(sceneId);
            }
            catch (NotFoundException)
            {
                throw new InvalidOperationException(SceneMessages.SceneNotAtTable);
            }
            if (scene.TableId != tableId)
                throw new InvalidOperationException(SceneMessages.SceneNotAtTable);
            // Stage 15: a darkness region drawn, changed or deleted changes what everyone sees; so does a power's place
            // moved, renamed or deleted (players are drawn places, SceneView.Places)
            var darknessBefore = MapDarkness.RegionsKey(scene.Document);
            var placesBefore = ScenePlaces.Key(scene.Document);
            var id = await change(scene.Document);
            if (id != Guid.Empty)
            {
                await sceneDal.SaveSceneDocumentAsync(scene);
                sightChanged = MapDarkness.RegionsKey(scene.Document) != darknessBefore
                    || ScenePlaces.Key(scene.Document) != placesBefore;
            }
            return id;
        });
        if (RegionId != Guid.Empty)
            SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.RegionsChanged, SceneId = sceneId });
        if (sightChanged)
            SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.VisionChanged, SceneId = sceneId });
    }
}

/// <summary>
/// The regions of a library map, for its region editor (its owner, a game master, or an
/// administrator): every region with its triggers, and the map's layers (for reveal and hide).
/// </summary>
[Serializable]
public class LibraryMapRegions : ReadOnlyBase<LibraryMapRegions>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(LibraryMapRegions), new MapAccessRule(Csla.Rules.AuthorizationActions.GetObject));
    }

    public static readonly PropertyInfo<string?> RegionsJsonProperty = RegisterProperty<string?>(nameof(RegionsJson));
    /// <summary>The regions (<see cref="MapRegionJson"/>); <see cref="Regions"/> reads them.</summary>
    public string? RegionsJson
    {
        get => GetProperty(RegionsJsonProperty);
        private set => LoadProperty(RegionsJsonProperty, value);
    }

    public static readonly PropertyInfo<string?> LayersJsonProperty = RegisterProperty<string?>(nameof(LayersJson));
    public string? LayersJson
    {
        get => GetProperty(LayersJsonProperty);
        private set => LoadProperty(LayersJsonProperty, value);
    }

    /// <summary>A fresh copy of the regions, to show or edit.</summary>
    public List<MapRegionDto> Regions() => MapRegionJson.DeserializeList<MapRegionDto>(RegionsJson);

    /// <summary>A fresh copy of the layers.</summary>
    public List<MapLayerDto> Layers() => MapRegionJson.DeserializeList<MapLayerDto>(LayersJson);

    [Fetch]
    private async Task FetchAsync(int mapId, [Inject] IMapDal mapDal)
    {
        var doc = (await mapDal.GetMapAsync(mapId)).Document;
        RegionsJson = MapRegionJson.SerializeList(doc.Regions);
        LayersJson = MapRegionJson.SerializeList(doc.Layers);
    }
}

/// <summary>
/// The regions of a table's active scene, for its game master's region editor and region list: every
/// region with its triggers (and whether a once-only one has fired), and the scene's layers.
/// Players are never sent regions (not in <see cref="SceneView"/>, and this is the GM's).
/// </summary>
[Serializable]
public class SceneRegions : ReadOnlyBase<SceneRegions>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(SceneRegions), new TableAccessRule(Csla.Rules.AuthorizationActions.GetObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    public static readonly PropertyInfo<int?> SceneIdProperty = RegisterProperty<int?>(nameof(SceneId));
    /// <summary>The active scene (null: none).</summary>
    public int? SceneId
    {
        get => GetProperty(SceneIdProperty);
        private set => LoadProperty(SceneIdProperty, value);
    }

    public static readonly PropertyInfo<string?> RegionsJsonProperty = RegisterProperty<string?>(nameof(RegionsJson));
    public string? RegionsJson
    {
        get => GetProperty(RegionsJsonProperty);
        private set => LoadProperty(RegionsJsonProperty, value);
    }

    public static readonly PropertyInfo<string?> LayersJsonProperty = RegisterProperty<string?>(nameof(LayersJson));
    public string? LayersJson
    {
        get => GetProperty(LayersJsonProperty);
        private set => LoadProperty(LayersJsonProperty, value);
    }

    public static readonly PropertyInfo<string?> OtherScenesJsonProperty = RegisterProperty<string?>(nameof(OtherScenesJson));
    /// <summary>The table's other scenes (stage 24: where a trigger's stairs may go); <see cref="OtherScenes"/> reads them.</summary>
    public string? OtherScenesJson
    {
        get => GetProperty(OtherScenesJsonProperty);
        private set => LoadProperty(OtherScenesJsonProperty, value);
    }

    /// <summary>A fresh copy of the regions, to show or edit.</summary>
    public List<MapRegionDto> Regions() => MapRegionJson.DeserializeList<MapRegionDto>(RegionsJson);

    /// <summary>A fresh copy of the layers.</summary>
    public List<MapLayerDto> Layers() => MapRegionJson.DeserializeList<MapLayerDto>(LayersJson);

    /// <summary>The table's scenes but this one (id, name, size), by name.</summary>
    public List<SceneSummaryDto> OtherScenes() => MapRegionJson.DeserializeList<SceneSummaryDto>(OtherScenesJson);

    [Fetch]
    private async Task FetchAsync(Guid tableId, [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal)
    {
        RegionsJson = "[]";
        LayersJson = "[]";
        OtherScenesJson = "[]";
        if ((await tableDal.GetTableAsync(tableId)).ActiveSceneId is not { } sceneId)
            return;
        SceneDto scene;
        try
        {
            scene = await sceneDal.GetSceneAsync(sceneId);
        }
        catch (NotFoundException)
        {
            return;
        }
        SceneId = scene.Id;
        RegionsJson = MapRegionJson.SerializeList(scene.Document.Regions);
        LayersJson = MapRegionJson.SerializeList(scene.Document.Layers);
        OtherScenesJson = MapRegionJson.SerializeList((await sceneDal.GetScenesByTableAsync(tableId))
            .Where(s => s.Id != scene.Id).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Id).ToList());
    }
}
