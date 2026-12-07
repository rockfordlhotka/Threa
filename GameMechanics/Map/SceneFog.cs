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
        var allLit = vision.Light.AllLit || MapVision.Darkness == DarknessRule.IgnoreLight;
        // Lit and in sight now: the cells, not the lights' areas (those would outline rooms out of sight)
        string? litNow = null;
        if (!allLit)
        {
            var cells = vision.Shape.Empty();
            foreach (var eye in eyes)
            {
                var inSight = eye.VisibleNow.Clone();
                inSight.IntersectWith(vision.LitCells ?? vision.Shape.Empty());
                cells.UnionWith(inSight);
            }
            litNow = cells.ToBase64();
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
                    latest.X, latest.Y, token.SizeMeters > 0 ? token.SizeMeters : MapFootprint.HumanSize, latest.GameTime, Ago(now - latest.GameTime)));
            }
        }
        return new SceneFog(tint, explored.CellSize, explored.Columns, explored.Rows, explored.ToBase64(),
            eyes.Select(e => new SceneFogEye(e.CharacterId, e.Center.X / mps, e.Center.Y / mps, Flat(e.Sight, mps),
                MapVision.SeesWithoutLightMeters / mps)).ToList(),
            allLit, litNow, lastSeen.OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <summary>
    /// The lights to draw as glows: none with baked lighting (they're in the art); for a player only
    /// those whose light reaches what their eyes see now (<paramref name="all"/>: every light, the GM).
    /// </summary>
    public static IReadOnlyList<SceneLightGlow> Glows(SceneVision vision, MapDocumentDto doc, IReadOnlyCollection<int> characterIds, bool all)
    {
        if (doc.BakedLighting)
            return [];
        var mps = vision.MetersPerSquare;
        var lights = all ? vision.Light.Lights : RelevantLights(vision, Eyes(vision, characterIds).ToList(), false);
        return lights.Select(l => new SceneLightGlow(l.Light.Position.X / mps, l.Light.Position.Y / mps,
            l.Light.BrightRadius / mps, l.Light.DimRadius / mps, "#" + (l.Light.Color ?? "FFFFFF"),
            l.Light.AngleDegrees, l.Light.RotationDegrees) { Flicker = l.Light.Flicker }).ToList();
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
    // player isn't sent lights in rooms they can't see
    private static IEnumerable<(MapLight Light, IReadOnlyList<MapPoint> Area)> RelevantLights(SceneVision vision, IReadOnlyList<SceneEye> eyes, bool all) =>
        vision.Light.Lights.Where(l => all || eyes.Any(e => Overlap(l.Area, e.Sight)));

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
