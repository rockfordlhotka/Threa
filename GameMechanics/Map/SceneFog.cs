using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// A viewer's fog of war (design/BATTLE_MAP.md "Vision and fog of war"), as the canvas draws it over
/// the background: black where never explored, dimmed where explored but not seen now, clear where
/// seen now (inside an eye's sight polygon where it is lit, or within its darkness radius). The GM's
/// is the party's, drawn as a tint. Coordinates are grid squares.
/// </summary>
/// <param name="Tint">The GM's view: drawn translucent, nothing hidden.</param>
/// <param name="CellSize">A mask cell's side, in squares.</param>
/// <param name="Columns">Cells across.</param>
/// <param name="Rows">Cells down.</param>
/// <param name="Explored">The explored cells, as <see cref="SceneExplorationDto.Mask"/> stores them, base64.</param>
/// <param name="Eyes">Whose sight is clear now.</param>
/// <param name="AllLit">The ambient light lights everything (or darkness doesn't limit sight).</param>
/// <param name="LitNow">Where <see cref="AllLit"/> is false: the cells lit that an eye has in sight now
/// (the mask's shape, base64), so nothing about lit places out of sight is sent; null when all is lit.</param>
/// <param name="LastSeen">Markers where tokens were last seen.</param>
public sealed record SceneFog(bool Tint, double CellSize, int Columns, int Rows, string Explored,
    IReadOnlyList<SceneFogEye> Eyes, bool AllLit, string? LitNow, IReadOnlyList<SceneLastSeen> LastSeen)
{
    // The explored and lit bits, decoded on first use (not serialized: private fields)
    private byte[]? _bits;
    private byte[]? _litBits;
    private byte[]? _wholeBits;

    /// <summary>
    /// Of <see cref="LitNow"/>, the cells not lit by a light (stage 15): lit by the ambient light (a lit
    /// scene with magical darkness on it) or seen by an eye's darkvision, base64 in the mask's shape. The
    /// canvas cuts the rest to the glows' circles for a soft edge; these it draws whole. Null: none.
    /// </summary>
    public string? LitWhole { get; init; }

    /// <summary>Whether the cell holding (x, y) squares is in <see cref="LitWhole"/>.</summary>
    public bool IsLitWhole(double x, double y)
    {
        if (LitWhole == null)
            return false;
        _wholeBits ??= Convert.FromBase64String(LitWhole);
        return Bit(_wholeBits, x, y);
    }

    /// <summary>Whether the cell holding (x, y) squares is lit and in an eye's sight now (all lit: in sight is enough).</summary>
    public bool IsLitNow(double x, double y)
    {
        if (LitNow == null)
            return AllLit;
        _litBits ??= Convert.FromBase64String(LitNow);
        return Bit(_litBits, x, y);
    }

    private bool Bit(byte[] bits, double x, double y)
    {
        if (x < 0 || y < 0)
            return false;
        int c = (int)Math.Floor(x / CellSize), r = (int)Math.Floor(y / CellSize);
        if (c >= Columns || r >= Rows)
            return false;
        var i = r * Columns + c;
        return i >> 3 < bits.Length && (bits[i >> 3] & (1 << (i & 7))) != 0;
    }

    /// <summary>Whether the cell holding (x, y) squares is explored (for tests and server-side checks; the canvas reads the mask itself).</summary>
    public bool IsExplored(double x, double y)
    {
        _bits ??= Convert.FromBase64String(Explored);
        return Bit(_bits, x, y);
    }
}

/// <summary>A character's eye: where its token stands, its sight polygon (flat x, y list) and how far it sees in the dark, in squares.</summary>
public sealed record SceneFogEye(int CharacterId, double X, double Y, double[] Polygon, double DarkRadius);

/// <summary>A token where a viewer last saw it (squares), with the game time and how long ago.</summary>
/// <param name="Kind">"Character" or "Object", as the canvas has tokens' kinds.</param>
public sealed record SceneLastSeen(Guid TokenId, string Name, string Kind, bool IsNpc, double X, double Y,
    double SizeMeters, long GameTime, string Ago);

/// <summary>A light drawn as a glow (squares; rotation as the geometry has it, 0 = right, clockwise).</summary>
public sealed record SceneLightGlow(double X, double Y, double BrightRadius, double DimRadius, string Color,
    double AngleDegrees, double RotationDegrees)
{
    /// <summary>Fire: drawn flickering (stage 12, cosmetic).</summary>
    public bool Flicker { get; init; }

    /// <summary>
    /// Where walls stop the light: what it lights, as polygons (flat x, y lists in squares, within its cone) the
    /// glow is cut to. A player is sent only the part in their sight, so it shows no room they can't see. Null when
    /// nothing stops it: the glow is its whole circle or cone.
    /// </summary>
    public IReadOnlyList<double[]>? Lit { get; init; }
}

/// <summary>
/// A trap region a player found by searching (stage 22, <see cref="SceneView.FoundRegions"/>): its outline only, in
/// squares, as the region has it (a polygon's corners, a rectangle's two corners, a circle's middle and radius).
/// </summary>
public sealed record SceneFoundRegion(Guid Id, MapRegionShape Shape, IReadOnlyList<MapPointDto> Points, double Radius);

/// <summary>
/// A power cast on a place, as a viewer is drawn it while it lasts (design/POWERS.md "Built (stage 7)", the follow-up:
/// <see cref="SceneView.Places"/>): its shape in squares as its region has it, a label that never names a caster the
/// players don't see, and whether it is magical darkness (drawn as an outline only: its darkness shows through vision).
/// Nothing of its triggers, notes or the GM's data.
/// </summary>
public sealed record ScenePlace(Guid Id, MapRegionShape Shape, IReadOnlyList<MapPointDto> Points, double Radius, string Label,
    bool Darkness);

/// <summary>What a viewer is drawn of the powers cast on places on a scene (<see cref="ScenePlace"/>).</summary>
public static class ScenePlaces
{
    /// <summary>
    /// The places on <paramref name="doc"/> (regions a power drew, on a layer in play) a viewer is drawn. The GM
    /// (<paramref name="gm"/>) gets every one; players only visible ones (<see cref="MapRegionPowerDto.Visible"/>: fire,
    /// fog, darkness; not silence, Rocky 2026-12-16), every such one when <paramref name="seenNow"/> is null (the whole
    /// map shown), else only those of which some part is in
    /// <paramref name="seenNow"/> (what the viewer's side sees now, as tokens are shown), so nothing in the fog is sent,
    /// and those one of the viewer's side's tokens stands in (<paramref name="standing"/>, the tokens' middles in
    /// squares: one inside a cloud of darkness sees nothing of it, but knows it is in it).
    /// </summary>
    public static IReadOnlyList<ScenePlace> For(MapDocumentDto doc, bool gm, FogMask? seenNow = null,
        IReadOnlyList<(double X, double Y)>? standing = null) =>
        MapLayers.RegionsInPlay(doc)
            .Where(r => r.Power is { } power && (gm || (power.Visible || r.Darkness) && (seenNow == null || Seen(r, seenNow)
                || standing?.Any(s => RegionTriggers.Inside(doc, r, s.X, s.Y)) == true)))
            .Select(r => new ScenePlace(r.Id, r.Shape, r.Points.Select(p => new MapPointDto { X = p.X, Y = p.Y }).ToList(),
                r.Radius, LabelOf(r), r.Darkness))
            .ToList();

    /// <summary>
    /// What every viewer could be drawn of <paramref name="doc"/>'s places, as one string: a change to a region that changes
    /// it (the GM moving or deleting a place in the region editor, a layer deleted) must reload players' views
    /// (<see cref="MapUpdateKind.VisionChanged"/>), as they aren't sent regions.
    /// </summary>
    public static string Key(MapDocumentDto doc) =>
        string.Join("|", For(doc, gm: true).Select(p => string.Create(CultureInfo.InvariantCulture,
            $"{p.Id}:{p.Shape}:{p.Radius}:{p.Darkness}:{p.Label}:{string.Join(",", p.Points.Select(q => $"{q.X};{q.Y}"))}")));

    /// <summary>
    /// A place's label: the power's name, and its caster's ("Alia's Wall of Fire", as its region is named) only when the
    /// players see who cast it (a subtle cast's region is already named for the power alone; a hidden caster's isn't
    /// named at all).
    /// </summary>
    public static string LabelOf(MapRegionDto region) =>
        region.Power is { GmOnly: true } power ? power.PowerName : region.Name;

    /// <summary>
    /// How far past a darkness place's edge it counts as seen, in squares: its inside is Dark (no one sees into it) and its
    /// edge stops sight, so it is seen by its edge, from the squares just outside it.
    /// </summary>
    private const double DarknessEdge = 0.5;

    // Whether some cell of the region's shape (a darkness place's with the cells just outside its edge) is one the viewer
    // sees now
    private static bool Seen(MapRegionDto region, FogMask seenNow)
    {
        var cells = seenNow.Empty();
        var grow = region.Darkness ? DarknessEdge : 0;
        switch (region.Shape)
        {
            case MapRegionShape.Circle when region.Points.Count > 0:
                cells.FillCircle(new MapPoint(region.Points[0].X, region.Points[0].Y), region.Radius + grow);
                // A circle smaller than a cell still has its middle
                if (!cells.Any)
                    return seenNow.AtSquares(region.Points[0].X, region.Points[0].Y);
                break;
            case MapRegionShape.Rectangle when region.Points.Count > 1:
                var (a, b) = (region.Points[0], region.Points[1]);
                var (left, right) = (Math.Min(a.X, b.X) - grow, Math.Max(a.X, b.X) + grow);
                var (top, bottom) = (Math.Min(a.Y, b.Y) - grow, Math.Max(a.Y, b.Y) + grow);
                cells.FillPolygon([new MapPoint(left, top), new MapPoint(right, top), new MapPoint(right, bottom), new MapPoint(left, bottom)]);
                break;
            case MapRegionShape.Polygon when region.Points.Count > 2:
                cells.FillPolygon(region.Points.Select(p => new MapPoint(p.X, p.Y)).ToList());
                // A darkness polygon (a cone or a line): the squares just off each side, on both sides (the inside is
                // Dark, so the inner ones are never seen)
                if (grow > 0 && EdgeSeen(region.Points, grow, seenNow))
                    return true;
                break;
            default:
                return false;
        }
        if (!cells.Any)
        {
            var (x, y) = RegionTriggers.Middle(region);
            return seenNow.AtSquares(x, y);
        }
        cells.IntersectWith(seenNow);
        return cells.Any;
    }

    // Whether a point `off` squares off a side of the polygon, on either side of it, every quarter square along it, is
    // seen now
    private static bool EdgeSeen(IReadOnlyList<MapPointDto> points, double off, FogMask seenNow)
    {
        for (var i = 0; i < points.Count; i++)
        {
            var (a, b) = (points[i], points[(i + 1) % points.Count]);
            var (dx, dy) = (b.X - a.X, b.Y - a.Y);
            var length = Math.Sqrt(dx * dx + dy * dy);
            if (length == 0)
                continue;
            var (nx, ny) = (-dy / length * off, dx / length * off);
            var steps = (int)Math.Ceiling(length / 0.25);
            for (var s = 0; s <= steps; s++)
            {
                var (x, y) = (a.X + dx * s / steps, a.Y + dy * s / steps);
                if (seenNow.AtSquares(x + nx, y + ny) || seenNow.AtSquares(x - nx, y - ny))
                    return true;
            }
        }
        return false;
    }
}

/// <summary>A player character on the scene, for the GM's view-as and fog brush choices.</summary>
public sealed record SceneCharacterChoice(int CharacterId, string Name);

/// <summary>Builds <see cref="SceneFog"/> and the light glows from a scene's <see cref="SceneVision"/>.</summary>
public static class SceneFogs
{
    /// <summary>The fog for whoever sees through <paramref name="characterIds"/> (their eyes, explored
    /// area and last-seen markers), at game time <paramref name="now"/>.</summary>
    /// <param name="tint">The GM's tint: no markers (the GM sees the tokens).</param>
    /// <param name="visibleTokens">The tokens the viewer is shown now (no marker for them).</param>
    public static SceneFog For(SceneVision vision, IReadOnlyCollection<int> characterIds, IReadOnlyList<SceneTokenDto> tokens,
        IReadOnlySet<Guid> visibleTokens, long now, bool tint)
    {
        var mps = vision.MetersPerSquare;
        var explored = vision.Shape.Empty();
        foreach (var id in characterIds)
            explored.UnionWith(vision.ExploredBy(id));
        var eyes = Eyes(vision, characterIds).ToList();
        // Through a visibility (Rocky 2026-12-07) a dim ambient light is seen less far than the sight
        // polygon reaches: then the cells say how far
        var allLit = vision.Light.AllLit && (vision.Light.VisibilityMeters == null || vision.Light.Ambient == LightLevel.Bright)
            || MapVision.Darkness == DarknessRule.IgnoreLight;
        // Lit and in sight now: the cells, not the lights' areas (those would outline rooms out of sight);
        // stage 15: and what each eye's darkvision sees, never magical darkness (unless a sense pierces it)
        string? litNow = null, litWhole = null;
        if (!allLit)
        {
            var cells = vision.Shape.Empty();
            foreach (var eye in eyes)
                cells.UnionWith(eye.SeesLit);
            litNow = cells.ToBase64();
            // What isn't lit by a light is drawn whole, not cut to the glows' circles: everything when the
            // ambient light lights the scene (it isn't all lit only because of magical darkness), else
            // what darkvision sees
            if (vision.Light.Ambient >= LightLevel.Dim)
                litWhole = litNow;
            else
            {
                var whole = vision.Shape.Empty();
                foreach (var eye in eyes.Where(e => e.SeesBySense != null))
                    whole.UnionWith(eye.SeesBySense!);
                if (whole.Any)
                    litWhole = whole.ToBase64();
            }
        }

        var lastSeen = new List<SceneLastSeen>();
        if (!tint)
        {
            var byId = tokens.Where(SceneView.PlayersSee).ToDictionary(t => t.Id);
            // Seen now by any of them: no marker. Otherwise the most recent of theirs wins
            var seenNow = characterIds.SelectMany(vision.LastSeenBy).Where(r => r.Visible).Select(r => r.TokenId).ToHashSet();
            foreach (var group in characterIds.SelectMany(vision.LastSeenBy).Where(r => !r.Visible).GroupBy(r => r.TokenId))
            {
                if (seenNow.Contains(group.Key) || visibleTokens.Contains(group.Key) || !byId.TryGetValue(group.Key, out var token))
                    continue;
                var latest = group.OrderByDescending(r => r.GameTime).First();
                lastSeen.Add(new SceneLastSeen(token.Id, NameOf(token), token.Kind.ToString(), token.Character?.IsNpc ?? false,
                    latest.X, latest.Y, MapTokenSize.Meters(token), latest.GameTime, Ago(now - latest.GameTime)));
            }
        }
        // A far sight's cone (design/BATTLE_MAP.md "Far sight") is drawn as another polygon of its eye's,
        // with nothing seen in the dark round it (the canvas clears the union of every eye's)
        return new SceneFog(tint, explored.CellSize, explored.Columns, explored.Rows, explored.ToBase64(),
            eyes.SelectMany(e => e.FarSight
                .Select(cone => new SceneFogEye(e.CharacterId, e.Center.X / mps, e.Center.Y / mps, Flat(cone.Polygon, mps), 0))
                .Prepend(new SceneFogEye(e.CharacterId, e.Center.X / mps, e.Center.Y / mps, Flat(e.DrawnSight, mps),
                    MapVision.SeesWithoutLightMeters / mps))).ToList(),
            allLit, litNow, lastSeen.OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ToList())
        {
            LitWhole = litWhole
        };
    }

    /// <summary>
    /// The lights to draw as glows: none with baked lighting (they're in the art); for a player only
    /// those whose light reaches what their eyes see now (<paramref name="all"/>: every light, the GM).
    /// </summary>
    public static IReadOnlyList<SceneLightGlow> Glows(SceneVision vision, MapDocumentDto doc, IReadOnlyCollection<int> characterIds, bool all)
    {
        if (doc.BakedLighting)
            return [];
        if (all)
            return vision.Light.Lights.Select(l => Glow(l.Light, l.Area, vision.MetersPerSquare, null)).ToList();
        var eyes = Eyes(vision, characterIds).ToList();
        return RelevantLights(vision, eyes, false).Select(l => Glow(l.Light, l.Area, vision.MetersPerSquare, eyes)).ToList();
    }

    /// <summary>
    /// The glows of a player's view while the GM shows players the whole map (stage 23; review of #328):
    /// the document's own lights in play that players may be shown (not on a GM layer), the lights of the
    /// tokens <paramref name="sent"/> to this viewer, and, as without the switch, any light whose area meets
    /// what their eyes see now (a hidden carrier's glow where they would see it anyway, Rocky 2026-12-07).
    /// Never the glow of a token they aren't sent (a hidden NPC, an invisible one, a GM-layer object)
    /// elsewhere on the map: that would show where it is.
    /// </summary>
    public static IReadOnlyList<SceneLightGlow> WholeMapGlows(SceneVision vision, MapDocumentDto doc,
        IReadOnlyCollection<int> characterIds, IEnumerable<SceneTokenDto> sent)
    {
        if (doc.BakedLighting)
            return [];
        var mps = vision.MetersPerSquare;
        var shown = MapLayers.LightsInPlay(doc).Where(l => MapLayers.LightShownToPlayers(doc, l.LayerId))
            .Select(l => MapLightField.ToGeometry(l, mps).Id)
            .Concat(sent.SelectMany(t => MapLightField.TokenLights(doc, t)).Select(l => l.Id))
            .Concat(RelevantLights(vision, Eyes(vision, characterIds).ToList(), false).Select(l => l.Light.Id))
            .ToHashSet();
        return vision.Light.Lights.Where(l => shown.Contains(l.Light.Id))
            .Select(l => Glow(l.Light, l.Area, mps, null)).ToList();
    }

    // How much of its circle or cone (a share) walls must take from a light before its glow is cut to what is left
    private const double GlowCut = 0.001;

    // A light's glow, cut to what it lights where walls stop it (only the part in sight of the eyes, when given)
    private static SceneLightGlow Glow(MapLight light, IReadOnlyList<MapPoint> area, double mps, IReadOnlyList<SceneEye>? eyes)
    {
        IReadOnlyList<double[]>? lit = null;
        if (MapGeometry.PolygonArea(area) < MapGeometry.PolygonArea(MapLightField.Unblocked(light)) * (1 - GlowCut))
        {
            var pieces = eyes == null
                ? [area]
                : eyes.SelectMany(e => e.FarSight.Select(cone => cone.Polygon).Prepend(e.DrawnSight)
                    .SelectMany(sight => MapGeometry.Seen(area, e.Center, sight)));
            lit = pieces.Select(p => Flat(p, mps)).ToList();
        }
        return new SceneLightGlow(light.Position.X / mps, light.Position.Y / mps,
            light.BrightRadius / mps, light.DimRadius / mps, "#" + (light.Color ?? "FFFFFF"),
            light.AngleDegrees, light.RotationDegrees) { Flicker = light.Flicker, Lit = lit };
    }

    /// <summary>
    /// The lights whose source the eyes see though not what they light (Allard's law, Rocky 2026-12-07: a
    /// lamp is seen through fog farther than what it lights; in clear air at any distance on a line of
    /// sight): each light whose source an eye sees (SceneEye.SeesLightSource: its sight, or through darkness
    /// only within the reach of senses that pierce it) within the scene's visibility, where <paramref name="fog"/> doesn't already show the place it stands lit (then its glow
    /// is drawn with what it lights). The canvas draws them over the fog as points of light; the area
    /// round them stays fogged, and the token carrying one isn't sent unless it is seen.
    /// </summary>
    public static IReadOnlyList<SceneLightGlow> Beacons(SceneVision vision, IReadOnlyCollection<int> characterIds, SceneFog fog)
    {
        var mps = vision.MetersPerSquare;
        var eyes = Eyes(vision, characterIds).ToList();
        if (eyes.Count == 0)
            return [];
        var result = new List<SceneLightGlow>();
        foreach (var (light, _) in vision.Light.Lights)
        {
            var (x, y) = (light.Position.X / mps, light.Position.Y / mps);
            if (fog.IsLitNow(x, y) || !eyes.Any(e => e.SeesLightSource(vision.Light, light)))
                continue;
            result.Add(new SceneLightGlow(x, y, light.BrightRadius / mps, light.DimRadius / mps, "#" + (light.Color ?? "FFFFFF"),
                light.AngleDegrees, light.RotationDegrees) { Flicker = light.Flicker });
        }
        return result;
    }

    /// <summary>"just now", "2 rounds ago", "5 minutes ago"... for <paramref name="seconds"/> of game time.</summary>
    public static string Ago(long seconds)
    {
        if (seconds < GameRules.SecondsPerRound)
            return "just now";
        static string Of(long n, string unit) => $"{n.ToString(CultureInfo.InvariantCulture)} {unit}{(n == 1 ? "" : "s")} ago";
        if (seconds < 60)
            return Of(seconds / GameRules.SecondsPerRound, "round");
        if (seconds < 3600)
            return Of(seconds / 60, "minute");
        if (seconds < 86400)
            return Of(seconds / 3600, "hour");
        return Of(seconds / 86400, "day");
    }

    private static IEnumerable<SceneEye> Eyes(SceneVision vision, IReadOnlyCollection<int> characterIds) =>
        characterIds.Distinct().Where(vision.Eyes.ContainsKey).Select(id => vision.Eyes[id]);

    // The lights whose area meets what one of the eyes has in sight (the GM: all of them), so a
    // player isn't sent lights in rooms they can't see (stage 15, SceneEye.LightReaches: through magical
    // darkness only within the reach of senses that pierce it)
    private static IEnumerable<(MapLight Light, IReadOnlyList<MapPoint> Area)> RelevantLights(SceneVision vision, IReadOnlyList<SceneEye> eyes, bool all) =>
        vision.Light.Lights.Where(l => all || eyes.Any(e => e.LightReaches(vision.Light, l.Light, l.Area)));

    /// <summary>Whether two polygons overlap: one holds a corner of the other, or their edges cross.</summary>
    public static bool Overlap(IReadOnlyList<MapPoint> a, IReadOnlyList<MapPoint> b)
    {
        if (a.Count < 3 || b.Count < 3)
            return false;
        if (a.Max(p => p.X) < b.Min(p => p.X) || b.Max(p => p.X) < a.Min(p => p.X)
            || a.Max(p => p.Y) < b.Min(p => p.Y) || b.Max(p => p.Y) < a.Min(p => p.Y))
            return false;
        var pa = new MapPolygon(a);
        var pb = new MapPolygon(b);
        if (a.Any(pb.Contains) || b.Any(pa.Contains))
            return true;
        for (int i = 0, j = a.Count - 1; i < a.Count; j = i++)
        {
            for (int k = 0, l = b.Count - 1; k < b.Count; l = k++)
            {
                if (MapGeometry.SegmentIntersection(a[j], a[i], b[l], b[k]) != null)
                    return true;
            }
        }
        return false;
    }

    private static double[] Flat(IReadOnlyList<MapPoint> points, double mps)
    {
        var flat = new double[points.Count * 2];
        for (var i = 0; i < points.Count; i++)
        {
            flat[2 * i] = Math.Round(points[i].X / mps, 4);
            flat[2 * i + 1] = Math.Round(points[i].Y / mps, 4);
        }
        return flat;
    }

    private static string NameOf(SceneTokenDto token) =>
        token.Character is { Name: { Length: > 0 } name } ? name : token.Name;
}
