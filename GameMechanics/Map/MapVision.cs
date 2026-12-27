using System;
using System.Collections.Generic;
using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// What darkness does to sight while the rules say nothing (design/BATTLE_MAP.md "Rules gaps" 1:
/// light and darkness are Rocky's to decide; the map reports light and applies no rule).
/// </summary>
public enum DarknessRule
{
    /// <summary>A character sees what is in its sight where the light is at least Dim, and in the
    /// dark only within <see cref="MapVision.SeesWithoutLightMeters"/> (the default for now).</summary>
    SeeOnlyNearby,

    /// <summary>Light doesn't limit sight: everything in the sight polygon is seen.</summary>
    IgnoreLight
}

/// <summary>
/// Vision on the map (design/BATTLE_MAP.md "Vision and fog of war"): what a character sees from where
/// its token stands. Pure and deterministic; geometry in meters.
/// </summary>
public static class MapVision
{
    // Rocky 2026-12-07 (design/BATTLE_MAP.md "Visibility"): there is no fixed sight cap. Sight reaches as
    // far as the map does (walls, closed doors and magical darkness still stop it), unless the scene has a
    // visibility (fog, rain, a blizzard, haze): then how far a thing is seen depends on the light on it.

    /// <summary>
    /// How far, as a fraction of the scene's visibility, a dimly lit thing is seen. Koschmieder's law: through
    /// haze, fog or rain an object's apparent contrast falls as C = C0·e^(−βd), and the visibility V is where an
    /// object of full contrast (C0 = 1) falls to the 2 % threshold of seeing it: β = ln(1 / 0.02) / V ≈ 3.912 / V.
    /// A brightly lit thing (C0 ≈ 1) is seen out to V. A dimly lit one starts at about C0 ≈ 0.2 and reaches the
    /// threshold at d = ln(C0 / 0.02) / β = ln 10 / 3.912 · V ≈ 0.59 V: about 0.6 of it.
    /// </summary>
    public const double DimVisibilityFraction = 0.6;

    /// <summary>The least a scene's visibility may be, in meters (a wall of smoke).</summary>
    public const double MinVisibilityMeters = 1;

    /// <summary>The most a scene's visibility may be set to, in meters (more is clear air on any map).</summary>
    public const double MaxVisibilityMeters = 100_000;

    /// <summary>
    /// How far sight reaches on a scene with document <paramref name="doc"/>: across the whole map (its
    /// diagonal and a square more, the bound the sight polygon needs), or the scene's
    /// <paramref name="visibilityMeters"/> when that is less (nothing is seen beyond it, a light source
    /// included).
    /// </summary>
    public static double SightRangeMeters(MapDocumentDto doc, double? visibilityMeters)
    {
        var mps = MapWallMapping.MetersPerSquare(doc);
        var extent = Math.Sqrt((double)doc.Grid.WidthSquares * doc.Grid.WidthSquares + (double)doc.Grid.HeightSquares * doc.Grid.HeightSquares) * mps + mps;
        extent = Math.Max(extent, 2 * SeesWithoutLightMeters);
        return visibilityMeters is { } v && v > 0 ? Math.Min(extent, Math.Max(v, SeesWithoutLightMeters)) : extent;
    }

    /// <summary>
    /// How far a thing is seen in light <paramref name="perceived"/> (as the viewer sees it, senses
    /// applied) through a scene's <paramref name="visibilityMeters"/>: Bright out to it, Dim out to
    /// <see cref="DimVisibilityFraction"/> of it, Dark not at all; with no visibility (clear), any distance.
    /// </summary>
    public static double SeenOutTo(LightLevel perceived, double? visibilityMeters)
    {
        if (perceived == LightLevel.Dark)
            return 0;
        if (visibilityMeters is not { } v)
            return double.PositiveInfinity;
        return perceived == LightLevel.Bright ? v : v * DimVisibilityFraction;
    }

    /// <summary>How far a character sees without light (in the dark), from its token's middle.</summary>
    public const double SeesWithoutLightMeters = 1.5;

    /// <summary>
    /// What darkness does: the one switch for it until Rocky decides (Rules gap 1).
    /// <see cref="DarknessRule.SeeOnlyNearby"/>: dark areas are seen only within <see cref="SeesWithoutLightMeters"/>.
    /// </summary>
    public const DarknessRule Darkness = DarknessRule.SeeOnlyNearby;

    /// <summary>
    /// The sight polygon from <paramref name="eye"/>: everything walls that restrict sight (and closed
    /// doors) leave in view, out to <paramref name="rangeMeters"/> (<see cref="SightRangeMeters"/>: the
    /// map's extent, or the scene's visibility).
    /// </summary>
    public static IReadOnlyList<MapPoint> SightPolygon(MapPoint eye, IEnumerable<MapWall> walls, double rangeMeters) =>
        MapGeometry.Visibility(eye, walls, rangeMeters, WallSense.Sight);

    /// <summary>
    /// Whether a character whose token's middle is <paramref name="eye"/> sees any part of
    /// <paramref name="target"/>: a point of its footprint (spread across it as the viewer sees it,
    /// as <see cref="MapGeometry.Exposure"/> samples it) not hidden by a wall, and lit at least Dim
    /// (within the scene's visibility for that light, <see cref="SeenOutTo"/>), or within
    /// <see cref="SeesWithoutLightMeters"/> (any part of the footprint) under <see cref="DarknessRule.SeeOnlyNearby"/>.
    /// </summary>
    public static bool Sees(MapPoint eye, MapFootprint target, IReadOnlyList<MapWall> walls, MapLightField light,
        DarknessRule darkness = Darkness) =>
        See(eye, target, walls, light, MapSenses.None, MapTargetTraits.Plain, null, darkness) != MapSighting.Unseen;

    /// <summary>
    /// How a viewer whose token's middle is <paramref name="eye"/>, with <paramref name="senses"/>, takes in
    /// <paramref name="target"/> (design/BATTLE_MAP.md "Darkness, invisibility and senses (stage 15)"):
    /// <list type="bullet">
    /// <item>an invisible target (<paramref name="traits"/>) is unseen unless the viewer sees invisible;</item>
    /// <item>otherwise <see cref="MapSighting.Seen"/> when a point of its footprint (spread across it as
    /// <see cref="MapGeometry.Exposure"/> samples it) is not hidden by a wall (<paramref name="walls"/> hold
    /// magical darkness's edges, <see cref="MapDarkness.EdgeWalls"/>) and lit at least Dim as the viewer sees
    /// it (never in magical darkness; low-light vision makes Dim Bright, darkvision Dark Dim within its range)
    /// within the scene's visibility for that light (<see cref="MapLightField.VisibilityMeters"/>,
    /// <see cref="SeenOutTo"/>: Bright to it, Dim to 0.6 of it, any distance when clear), or warm to its
    /// thermal sight (out to the visibility); toward a point in a far sight's cone (<see cref="MapSenses.FarSight"/>,
    /// design/BATTLE_MAP.md "Far sight") the visibility is its fog reach times as far (no limit when it ignores
    /// fog) and a far sight that gathers light makes Dim Bright; senses that pierce magical darkness see into and through it
    /// (by <paramref name="realWalls"/>, the walls without the darkness's edges; left out, they are taken
    /// from <paramref name="walls"/>);</item>
    /// <item><see cref="MapSighting.Sensed"/> when it is only within <see cref="SeesWithoutLightMeters"/>
    /// (any part of the footprint, not behind a wall or darkness's edge) under
    /// <see cref="DarknessRule.SeeOnlyNearby"/>, whatever the visibility: shown, but unseen for the rules (stage 16).</item>
    /// </list>
    /// </summary>
    public static MapSighting See(MapPoint eye, MapFootprint target, IReadOnlyList<MapWall> walls, MapLightField light,
        MapSenses senses, MapTargetTraits traits, IReadOnlyList<MapWall>? realWalls = null, DarknessRule darkness = Darkness)
    {
        if (traits.Invisible && !senses.SeeInvisible)
            return MapSighting.Unseen;
        var toTarget = target.Center - eye;
        var distance = toTarget.Length;
        var visibility = light.VisibilityMeters;
        var brightTo = SeenOutTo(LightLevel.Bright, visibility) + MapGeometry.Epsilon;
        var dimTo = SeenOutTo(LightLevel.Dim, visibility) + MapGeometry.Epsilon;
        // Far sight (design/BATTLE_MAP.md "Far sight"): within its cone the visibility reaches farther
        var farthest = senses.HasFarSight ? SeenOutTo(LightLevel.Bright, senses.FarthestVisibility(visibility)) + MapGeometry.Epsilon : brightTo;
        if (distance - target.Radius > Math.Max(farthest, SeesWithoutLightMeters + MapGeometry.Epsilon))
            return MapSighting.Unseen;
        var direction = distance < MapGeometry.Epsilon ? new MapPoint(1, 0) : toTarget * (1 / distance);
        var across = new MapPoint(-direction.Y, direction.X);
        var spread = target.Radius * 0.9;
        var samples = MapGeometry.DefaultExposureSamples;
        var piercing = light.Darkness.Count > 0
            && (senses.PiercingDarkvisionMeters > 0 || senses.ThermalPierces && traits.Warm);
        if (piercing)
            realWalls ??= walls.Where(w => !w.Id.StartsWith(MapDarkness.WallIdPrefix, StringComparison.Ordinal)).ToList();
        var result = MapSighting.Unseen;
        for (var i = 0; i < samples; i++)
        {
            var offset = -1 + 2.0 * i / (samples - 1);
            var point = target.Center + across * (spread * offset);
            var reach = eye.DistanceTo(point);
            // Senses that see into magical darkness, through its edges (not through walls): darkvision's
            // Dim to 0.6 of the visibility, warmth to all of it
            bool Pierces() => reach <= Math.Min(senses.PiercingDarkvisionMeters + MapGeometry.Epsilon, dimTo)
                || senses.ThermalPierces && traits.Warm && reach <= brightTo;
            if (IsClear(eye, point, walls))
            {
                // Toward this point through a far sight's cone: the visibility reaches farther (or doesn't
                // limit), and a far sight that gathers light makes Dim Bright
                var (pointBright, pointDim, gathers) = (brightTo, dimTo, false);
                if (senses.HasFarSight && senses.FarSightToward(eye, point) is { } far)
                {
                    var through = visibility is { } v ? far.Visibility(v) : null;
                    pointBright = SeenOutTo(LightLevel.Bright, through) + MapGeometry.Epsilon;
                    pointDim = SeenOutTo(LightLevel.Dim, through) + MapGeometry.Epsilon;
                    gathers = far.GathersLight;
                }
                if (darkness == DarknessRule.IgnoreLight)
                {
                    if (reach <= pointBright)
                        return MapSighting.Seen;
                }
                else if (!light.InDarkness(point))
                {
                    var level = light.LevelAt(point);
                    var perceived = gathers && level == LightLevel.Dim ? LightLevel.Bright : senses.Perceived(level, reach);
                    // Darkvision (Dark seen as Dim) and thermal sight are the viewer's own senses: a far sight
                    // extends only what light shows, so they keep the scene's visibility
                    var limit = perceived == LightLevel.Bright ? pointBright : level == LightLevel.Dark ? dimTo : pointDim;
                    if (perceived != LightLevel.Dark && reach <= limit
                        || senses.Thermal && traits.Warm && reach <= brightTo)
                        return MapSighting.Seen;
                }
                else if (Pierces())
                    return MapSighting.Seen;
                if (reach <= SeesWithoutLightMeters + MapGeometry.Epsilon)
                    result = MapSighting.Sensed;
            }
            else if (piercing && Pierces() && IsClear(eye, point, realWalls!))
                return MapSighting.Seen;
        }
        if (result != MapSighting.Unseen)
            return result;
        // In the dark: the near edge of its footprint, within reach without light
        if (darkness == DarknessRule.SeeOnlyNearby && distance > target.Radius)
        {
            var nearEdge = target.Center - direction * target.Radius;
            if (eye.DistanceTo(nearEdge) <= SeesWithoutLightMeters + MapGeometry.Epsilon && IsClear(eye, nearEdge, walls))
                return MapSighting.Sensed;
        }
        return distance <= target.Radius ? MapSighting.Sensed : MapSighting.Unseen; // standing inside it
    }

    /// <summary>
    /// The light a viewer whose token's middle is <paramref name="eye"/>, with <paramref name="senses"/>, sees
    /// <paramref name="target"/> in for the rules (design/BATTLE_MAP.md "Light in the rules (stage 16)"), given how it
    /// takes it in (<paramref name="sighting"/>, <see cref="See"/>): <see cref="MapSeenLight.Unseen"/> unless it is
    /// <see cref="MapSighting.Seen"/> (only sensed within 1.5 m in the dark counts as unseen, Questions #3); else
    /// Bright when a point of its footprint (spread across it as <see cref="See"/> samples it) clear of
    /// <paramref name="walls"/> is lit Bright as the viewer sees it (<see cref="MapSenses.PerceivedToward"/>: low-light
    /// vision, a far sight that gathers light), else Dim (dim light, or seen only by darkvision or thermal sight).
    /// </summary>
    public static MapSeenLight LightOn(MapPoint eye, MapFootprint target, IReadOnlyList<MapWall> walls, MapLightField light,
        MapSenses senses, MapSighting sighting)
    {
        if (sighting != MapSighting.Seen)
            return MapSeenLight.Unseen;
        var toTarget = target.Center - eye;
        var distance = toTarget.Length;
        var direction = distance < MapGeometry.Epsilon ? new MapPoint(1, 0) : toTarget * (1 / distance);
        var across = new MapPoint(-direction.Y, direction.X);
        var spread = target.Radius * 0.9;
        var samples = MapGeometry.DefaultExposureSamples;
        for (var i = 0; i < samples; i++)
        {
            var offset = -1 + 2.0 * i / (samples - 1);
            var point = target.Center + across * (spread * offset);
            if (!IsClear(eye, point, walls))
                continue;
            var dark = light.InDarkness(point);
            if (senses.PerceivedToward(light.LevelAt(point), eye, point, dark) == LightLevel.Bright)
                return MapSeenLight.Bright;
        }
        return MapSeenLight.Dim;
    }

    // IsClear against only the walls whose box overlaps the line's (a map can have thousands)
    private static bool IsClear(MapPoint from, MapPoint to, IReadOnlyList<MapWall> walls)
    {
        double minX = Math.Min(from.X, to.X), maxX = Math.Max(from.X, to.X);
        double minY = Math.Min(from.Y, to.Y), maxY = Math.Max(from.Y, to.Y);
        var near = walls.Where(w => Math.Max(w.A.X, w.B.X) >= minX - MapGeometry.Epsilon && Math.Min(w.A.X, w.B.X) <= maxX + MapGeometry.Epsilon
            && Math.Max(w.A.Y, w.B.Y) >= minY - MapGeometry.Epsilon && Math.Min(w.A.Y, w.B.Y) <= maxY + MapGeometry.Epsilon);
        return MapGeometry.IsClear(from, to, near, WallSense.Sight);
    }

    /// <summary>
    /// The cells a character sees now (<paramref name="mask"/>'s shape; set bits are seen): cells whose
    /// middle is in <paramref name="sight"/> (meters) and lit (<paramref name="lit"/>: null when the
    /// whole scene is lit), or within <see cref="SeesWithoutLightMeters"/> of <paramref name="eye"/>.
    /// </summary>
    public static void FillVisible(FogMask mask, MapPoint eye, IReadOnlyList<MapPoint> sight, double metersPerSquare,
        FogMask? lit, DarknessRule darkness = Darkness) =>
        FillVisible(mask, null, eye, sight, metersPerSquare, lit, MapSenses.None, null, null, darkness: darkness);

    /// <summary>
    /// The cells a viewer with <paramref name="senses"/> sees now (stage 15): cells whose middle is in
    /// <paramref name="sight"/> (meters; magical darkness's edges stop it) and lit (<paramref name="lit"/>:
    /// null when everything is; never a cell of magical darkness, <paramref name="darkCells"/>) or within
    /// its darkvision (not in magical darkness), or within <see cref="SeesWithoutLightMeters"/> of
    /// <paramref name="eye"/>; and with darkvision that pierces magical darkness, the cells within it in
    /// <paramref name="piercingSight"/> (the sight polygon without the darkness's edges). Thermal sight
    /// sees creatures, not cells. <paramref name="seesLit"/> (null: not wanted) gets the cells it sees by
    /// light or a sense, not those it only senses near it; <paramref name="seesBySense"/> (null: not wanted)
    /// the cells its darkvision sees (the fog draws them whole, not cut to the lights' glows). With a scene
    /// visibility (<paramref name="visibilityMeters"/>, Rocky 2026-12-07) a cell is seen only within
    /// <see cref="SeenOutTo"/> its light as the viewer sees it: <paramref name="bright"/> cells (lit Bright;
    /// null: every lit cell) and, with low-light vision, every lit cell to the visibility; other lit cells and
    /// darkvision's to <see cref="DimVisibilityFraction"/> of it.
    /// </summary>
    public static void FillVisible(FogMask mask, FogMask? seesLit, MapPoint eye, IReadOnlyList<MapPoint> sight, double metersPerSquare,
        FogMask? lit, MapSenses senses, FogMask? darkCells, IReadOnlyList<MapPoint>? piercingSight, FogMask? seesBySense = null,
        FogMask? bright = null, double? visibilityMeters = null, DarknessRule darkness = Darkness)
    {
        var squares = sight.Select(p => new MapPoint(p.X / metersPerSquare, p.Y / metersPerSquare)).ToList();
        var near = SeesWithoutLightMeters / metersPerSquare + MapGeometry.Epsilon;
        var brightTo = SeenOutTo(LightLevel.Bright, visibilityMeters) / metersPerSquare + MapGeometry.Epsilon;
        var dimTo = SeenOutTo(LightLevel.Dim, visibilityMeters) / metersPerSquare + MapGeometry.Epsilon;
        var darkvision = Math.Min(senses.AnyDarkvisionMeters / metersPerSquare + MapGeometry.Epsilon, dimTo);
        var eyeSquares = new MapPoint(eye.X / metersPerSquare, eye.Y / metersPerSquare);
        mask.FillPolygon(squares, (c, r, x, y) =>
        {
            var from = new MapPoint(x, y).DistanceTo(eyeSquares);
            var bySense = senses.AnyDarkvisionMeters > 0 && from <= darkvision && darkCells?[c, r] != true;
            var byLight = darkness == DarknessRule.IgnoreLight
                ? from <= brightTo
                : (lit == null || lit[c, r]) && from <= (bright == null || bright[c, r] || senses.LowLight ? brightTo : dimTo);
            if (byLight || bySense)
            {
                if (seesLit != null)
                    seesLit[c, r] = true;
                if (bySense && seesBySense != null)
                    seesBySense[c, r] = true;
                return true;
            }
            return from <= near;
        });
        if (piercingSight != null && senses.PiercingDarkvisionMeters > 0)
        {
            var piercing = Math.Min(senses.PiercingDarkvisionMeters / metersPerSquare + MapGeometry.Epsilon, dimTo);
            mask.FillPolygon(piercingSight.Select(p => new MapPoint(p.X / metersPerSquare, p.Y / metersPerSquare)).ToList(), (c, r, x, y) =>
            {
                if (new MapPoint(x, y).DistanceTo(eyeSquares) > piercing)
                    return false;
                if (seesLit != null)
                    seesLit[c, r] = true;
                if (seesBySense != null)
                    seesBySense[c, r] = true;
                return true;
            });
        }
    }

    /// <summary>
    /// The cells a far-sighted viewer sees through its cones (design/BATTLE_MAP.md "Far sight"), added to
    /// <paramref name="mask"/> (and <paramref name="seesLit"/>) after <see cref="FillVisible"/>: cells whose middle is
    /// in one of the cones' polygons (<paramref name="cones"/>, meters; walls and magical darkness's edges stop them)
    /// and lit (<paramref name="lit"/>: null when everything is; never magical darkness), within the scene's
    /// visibility <paramref name="visibilityMeters"/> as the viewer's far sights have it toward that cell
    /// (<see cref="MapSenses.FarSightToward"/>: overlapping cones put together, as <see cref="See"/> has them):
    /// Bright cells (<paramref name="bright"/>; null: every lit cell), or any lit cell with low-light vision or a far
    /// sight that gathers light there, to its reach, other lit cells to <see cref="DimVisibilityFraction"/> of it.
    /// Darkvision isn't extended (a far sight shows farther only what light shows).
    /// </summary>
    public static void FillFarSight(FogMask mask, FogMask? seesLit, MapPoint eye, IEnumerable<IReadOnlyList<MapPoint>> cones, double metersPerSquare,
        FogMask? lit, MapSenses senses, FogMask? bright, double visibilityMeters)
    {
        foreach (var cone in cones)
        {
            mask.FillPolygon(cone.Select(p => new MapPoint(p.X / metersPerSquare, p.Y / metersPerSquare)).ToList(), (c, r, x, y) =>
            {
                if (lit != null && !lit[c, r])
                    return false;
                var point = new MapPoint(x * metersPerSquare, y * metersPerSquare);
                if (senses.FarSightToward(eye, point) is not { } far)
                    return false;
                var level = bright == null || bright[c, r] || senses.LowLight || far.GathersLight ? LightLevel.Bright : LightLevel.Dim;
                if (eye.DistanceTo(point) > SeenOutTo(level, far.Visibility(visibilityMeters)) + MapGeometry.Epsilon)
                    return false;
                if (seesLit != null)
                    seesLit[c, r] = true;
                return true;
            });
        }
    }

    /// <summary>
    /// Brings a character's last-seen records up to date (design/BATTLE_MAP.md "Vision and fog of
    /// war" 5). A token it sees now is recorded where it is (<see cref="SceneLastSeenDto.Visible"/>).
    /// A token it saw and doesn't now keeps a marker where it was last seen, timed
    /// <paramref name="gameTime"/>. A marker goes when the token is seen again, when the token is gone
    /// or no longer one players see (<paramref name="present"/>), or when the character sees the spot
    /// again (it was out of sight since the marker was made) and the token isn't there.
    /// </summary>
    /// <param name="records">The character's records, changed in place.</param>
    /// <param name="seen">The tokens it sees now and where (squares).</param>
    /// <param name="present">The tokens on the scene that players may see.</param>
    /// <param name="visibleNow">The cells it sees now.</param>
    /// <returns>Whether anything changed.</returns>
    public static bool UpdateLastSeen(List<SceneLastSeenDto> records, IReadOnlyDictionary<Guid, (double X, double Y)> seen,
        IReadOnlySet<Guid> present, FogMask visibleNow, long gameTime)
    {
        var changed = false;
        for (var i = records.Count - 1; i >= 0; i--)
        {
            var record = records[i];
            if (!present.Contains(record.TokenId))
            {
                records.RemoveAt(i);
                changed = true;
                continue;
            }
            if (seen.ContainsKey(record.TokenId))
                continue;
            var spotSeen = visibleNow.AtSquares(record.X, record.Y);
            if (record.Visible)
            {
                // Out of sight now: last seen there, just now
                record.Visible = false;
                record.GameTime = gameTime;
                record.SpotHidden = !spotSeen;
                changed = true;
            }
            else if (spotSeen && record.SpotHidden)
            {
                // Looked again: it isn't there
                records.RemoveAt(i);
                changed = true;
            }
            else if (!spotSeen && !record.SpotHidden)
            {
                record.SpotHidden = true;
                changed = true;
            }
        }
        foreach (var (id, at) in seen)
        {
            var record = records.FirstOrDefault(r => r.TokenId == id);
            if (record == null)
            {
                records.Add(new SceneLastSeenDto { TokenId = id, X = at.X, Y = at.Y, GameTime = gameTime, Visible = true });
                changed = true;
            }
            else if (!record.Visible || record.X != at.X || record.Y != at.Y || record.SpotHidden)
            {
                record.X = at.X;
                record.Y = at.Y;
                record.Visible = true;
                record.SpotHidden = false;
                record.GameTime = gameTime;
                changed = true;
            }
        }
        return changed;
    }
}

/// <summary>
/// The light on a scene (design/BATTLE_MAP.md "Vision and fog of war" 2): its ambient light and each
/// light that is on with the area it reaches (its own visibility polygon against walls that restrict
/// light, cut to its cone), in meters. <see cref="LevelAt"/> agrees with <see cref="MapLighting.LightAt"/>
/// up to the polygon's straight pieces at the edge of a light's reach.
/// </summary>
public sealed class MapLightField
{
    private readonly List<(MapLight Light, MapPolygon Area)> _lights = [];
    private readonly IReadOnlyList<MapPolygon> _darkness;

    public MapLightField(double ambientLight, IEnumerable<MapLight> lights, IEnumerable<MapWall> walls)
        : this(ambientLight, lights, walls, [])
    {
    }

    /// <summary>
    /// A light field with magical darkness (stage 15, <see cref="MapDarkness"/>): inside
    /// <paramref name="darkness"/> it is Dark whatever reaches it, and a light whose source is inside is
    /// swallowed (it lights nothing and isn't drawn). <paramref name="walls"/> should hold the zones' edges
    /// (<see cref="MapDarkness.EdgeWalls"/>) so lights outside stop at them.
    /// </summary>
    public MapLightField(double ambientLight, IEnumerable<MapLight> lights, IEnumerable<MapWall> walls, IReadOnlyList<MapPolygon> darkness)
    {
        Ambient = MapLighting.Ambient(ambientLight);
        _darkness = darkness;
        var wallList = walls as IReadOnlyList<MapWall> ?? walls.ToList();
        foreach (var light in lights.Where(l => l.On && l.Reach > MapGeometry.Epsilon && !MapDarkness.Contains(darkness, l.Position)))
            _lights.Add((light, new MapPolygon(Area(light, wallList))));
    }

    /// <summary>The light everywhere from the ambient light.</summary>
    public LightLevel Ambient { get; }

    /// <summary>The whole scene is lit at least Dim by its ambient light (and no magical darkness is on it).</summary>
    public bool AllLit => Ambient >= LightLevel.Dim && _darkness.Count == 0;

    /// <summary>The magical darkness on the scene (stage 15), meters.</summary>
    public IReadOnlyList<MapPolygon> Darkness => _darkness;

    /// <summary>
    /// How far one sees through the scene's air (fog, rain, a blizzard), meters; null: clear (Rocky
    /// 2026-12-07; <see cref="MapVision.SeenOutTo"/>). Part of the light field because what it limits
    /// depends on the light on what is seen.
    /// </summary>
    public double? VisibilityMeters { get; init; }

    /// <summary>
    /// The cells (of <paramref name="shape"/>'s grid) whose middle is lit Bright: all of them under bright
    /// ambient light, else those within a light's bright radius (in its area and cone); never magical
    /// darkness (<paramref name="darkCells"/>). For a scene with a visibility (Dim is seen less far).
    /// </summary>
    public FogMask BrightCells(FogMask shape, double metersPerSquare, FogMask? darkCells = null)
    {
        var bright = shape.Empty();
        if (Ambient == LightLevel.Bright)
            bright.Fill();
        else
        {
            foreach (var (light, area) in _lights)
            {
                if (light.BrightRadius <= MapGeometry.Epsilon)
                    continue;
                var squares = area.Points.Select(p => new MapPoint(p.X / metersPerSquare, p.Y / metersPerSquare)).ToList();
                bright.FillPolygon(squares, (c, r, x, y) =>
                {
                    var point = new MapPoint(x * metersPerSquare, y * metersPerSquare);
                    return point.DistanceTo(light.Position) <= light.BrightRadius + MapGeometry.Epsilon && MapLighting.InCone(light, point);
                });
            }
        }
        if (darkCells != null)
            bright.ExceptWith(darkCells);
        return bright;
    }

    /// <summary>Whether <paramref name="point"/> is in magical darkness.</summary>
    public bool InDarkness(MapPoint point) => _darkness.Count > 0 && MapDarkness.Contains(_darkness, point);

    /// <summary>The lights that are on (and not swallowed by magical darkness), with the area each lights (meters).</summary>
    public IEnumerable<(MapLight Light, IReadOnlyList<MapPoint> Area)> Lights => _lights.Select(l => (l.Light, l.Area.Points));

    /// <summary>The light at <paramref name="point"/> (Dark in magical darkness).</summary>
    public LightLevel LevelAt(MapPoint point)
    {
        if (InDarkness(point))
            return LightLevel.Dark;
        var level = Ambient;
        foreach (var (light, area) in _lights)
        {
            if (level == LightLevel.Bright)
                break;
            var distance = light.Position.DistanceTo(point);
            if (distance > light.Reach + MapGeometry.Epsilon || !MapLighting.InCone(light, point) || !area.Contains(point))
                continue;
            var from = light.BrightRadius > MapGeometry.Epsilon && distance <= light.BrightRadius + MapGeometry.Epsilon ? LightLevel.Bright : LightLevel.Dim;
            if (from > level)
                level = from;
        }
        return level;
    }

    /// <summary>Whether <paramref name="point"/> is lit at least Dim.</summary>
    public bool IsLit(MapPoint point) => LevelAt(point) >= LightLevel.Dim;

    /// <summary>
    /// The cells (of <paramref name="shape"/>'s grid) whose middle is lit; null when everything is. Cells in
    /// magical darkness (<paramref name="darkCells"/>, <see cref="MapDarkness.Cells"/>) never are.
    /// </summary>
    public FogMask? LitCells(FogMask shape, double metersPerSquare, FogMask? darkCells = null)
    {
        if (AllLit)
            return null;
        var lit = shape.Empty();
        if (Ambient >= LightLevel.Dim)
            lit.Fill();
        else
        {
            foreach (var (light, area) in _lights)
            {
                var squares = area.Points.Select(p => new MapPoint(p.X / metersPerSquare, p.Y / metersPerSquare)).ToList();
                lit.FillPolygon(squares, (c, r, x, y) => MapLighting.InCone(light, new MapPoint(x * metersPerSquare, y * metersPerSquare)));
            }
        }
        if (darkCells != null)
            lit.ExceptWith(darkCells);
        return lit;
    }

    // The area a light reaches: its visibility polygon (a circle of straight pieces if walls don't
    // stop it), cut to its cone
    private static IReadOnlyList<MapPoint> Area(MapLight light, IReadOnlyList<MapWall> walls)
    {
        var blocking = light.BlockedByWalls ? walls : [];
        var full = MapGeometry.Visibility(light.Position, blocking, light.Reach, WallSense.Light);
        return MapGeometry.Cone(light.Position, full, blocking, WallSense.Light, light.Reach, light.RotationDegrees, light.AngleDegrees);
    }

    /// <summary>
    /// Whether something stops <paramref name="light"/> short of its reach somewhere in the
    /// <paramref name="area"/> it lights (a cone's area starts at the light itself).
    /// </summary>
    internal static bool IsCut(MapLight light, IReadOnlyList<MapPoint> area) =>
        area.Any(p => light.Position.DistanceTo(p) is var d && d > MapGeometry.Epsilon && d < light.Reach * (1 - 1e-6));

    /// <summary>A stored light (grid squares; rotation clockwise from up) in meters for the geometry.</summary>
    public static MapLight ToGeometry(MapLightDto light, double metersPerSquare) =>
        new(new MapPoint(light.Position.X * metersPerSquare, light.Position.Y * metersPerSquare),
            Math.Max(0, light.BrightRadius) * metersPerSquare, Math.Max(0, light.DimRadius) * metersPerSquare)
        {
            Id = light.Id.ToString(),
            AngleDegrees = light.Angle <= 0 ? 360 : light.Angle,
            // The document's 0 is up; the geometry's is +X (right)
            RotationDegrees = light.Rotation - 90,
            BlockedByWalls = light.BlockedByWalls,
            On = light.On,
            Color = (light.Color ?? string.Empty).TrimStart('#') is { Length: >= 6 } hex ? hex[..6] : null,
            Flicker = light.Flicker
        };

    /// <summary>A scene document's light field (its walls and its lights in play, in meters).</summary>
    public static MapLightField For(MapDocumentDto doc, IReadOnlyList<MapWall> walls) => For(doc, walls, []);

    /// <summary>
    /// A scene's light field: the document's lights in play (<see cref="MapLayers.LightsInPlay"/>)
    /// and the lights its tokens give (<paramref name="tokens"/>, <see cref="TokenLights"/>: an object
    /// token's own light, a character token's carried lights).
    /// </summary>
    public static MapLightField For(MapDocumentDto doc, IReadOnlyList<MapWall> walls, IEnumerable<SceneTokenDto> tokens) =>
        For(doc, walls, tokens, []);

    /// <summary>
    /// A scene's light field with its magical darkness (stage 15, <see cref="MapDarkness.Zones"/>;
    /// <paramref name="walls"/> with the zones' edges, <see cref="MapDarkness.EdgeWalls"/>).
    /// </summary>
    public static MapLightField For(MapDocumentDto doc, IReadOnlyList<MapWall> walls, IEnumerable<SceneTokenDto> tokens,
        IReadOnlyList<MapPolygon> darkness, double? visibilityMeters = null)
    {
        var mps = MapWallMapping.MetersPerSquare(doc);
        // Placed lights on a wall's line shine on one side of it; a carried one goes where its carrier stands (a
        // character astride a wall sees both sides too)
        var realWalls = MapWallMapping.ToGeometry(doc);
        var allWalls = doc.Walls.Select(w => MapWallMapping.ToGeometry(w, mps)).ToList();
        var onScene = tokens.ToList();
        var lights = MapLayers.LightsInPlay(doc).Select(l => ToGeometry(l, mps))
            .Concat(onScene.Select(t => TokenLight(doc, t)).OfType<MapLight>())
            .Select(l => MapWallLights.OffTheWall(l, realWalls, allWalls, mps, doc.Grid.WidthSquares * mps, doc.Grid.HeightSquares * mps))
            .Concat(onScene.SelectMany(t => CarriedLights.For(doc, t)));
        return new MapLightField(doc.AmbientLight, lights, walls, darkness) { VisibilityMeters = visibilityMeters };
    }

    /// <summary>
    /// Whether a viewer whose token's middle is <paramref name="eye"/>, with sight polygon
    /// <paramref name="sight"/>, sees light <paramref name="source"/> itself (Allard's law, Rocky
    /// 2026-12-07: a lamp is seen through fog farther than what it lights): its position is in the polygon
    /// (walls, closed doors and darkness hide it) and within the scene's visibility, at any distance when clear.
    /// </summary>
    public bool SeesSource(MapPoint eye, MapPolygon sight, MapLight source) =>
        (VisibilityMeters is not { } v || eye.DistanceTo(source.Position) <= v + MapGeometry.Epsilon) && sight.Contains(source.Position);

    /// <summary>
    /// The lights a token gives, in meters: an object token's own light (<see cref="TokenLight"/>) and
    /// a character token's carried lights (stage 14, <see cref="CarriedLights.For"/>), when the token's
    /// lights are in play (<see cref="LightsInPlay"/>).
    /// </summary>
    public static IEnumerable<MapLight> TokenLights(MapDocumentDto doc, SceneTokenDto token)
    {
        if (TokenLight(doc, token) is { } own)
            yield return own;
        foreach (var carried in CarriedLights.For(doc, token))
            yield return carried;
    }

    /// <summary>
    /// Whether a token's lights light the scene (design/BATTLE_MAP.md stage 14, Rocky 2026-12-07): a
    /// carrier players can't see still lights (a hidden NPC, an object the GM hid: players get the glow
    /// and what it lights, never the token), but an object token on a layer out of play lights nothing
    /// (as a document light there doesn't), nor does a character token whose character is gone.
    /// </summary>
    public static bool LightsInPlay(SceneTokenDto token, MapDocumentDto doc) => token.Kind switch
    {
        SceneTokenKind.Character => token.Character != null,
        _ => MapLayers.InPlay(doc, token.LayerId)
    };

    /// <summary>
    /// The light an object token carries or is (a torch on the floor), in meters, around its middle,
    /// stopped by walls that stop light, a cone (stage 12) pointing where the token's rotation does;
    /// null when it carries none (no radius) or its lights aren't in play (<see cref="LightsInPlay"/>).
    /// </summary>
    public static MapLight? TokenLight(MapDocumentDto doc, SceneTokenDto token)
    {
        if (token.Light is not { } light || Math.Max(light.BrightRadius, light.DimRadius) <= 0 || !LightsInPlay(token, doc))
            return null;
        var mps = MapWallMapping.MetersPerSquare(doc);
        return ToGeometry(new MapLightDto
        {
            Id = token.Id,
            Position = new MapPointDto { X = token.X, Y = token.Y },
            BrightRadius = light.BrightRadius,
            DimRadius = Math.Max(light.BrightRadius, light.DimRadius),
            Color = light.Color,
            // The same light as a document's: a cone aimed by the token (its rotation, clockwise from up)
            Angle = light.Angle,
            Rotation = token.Rotation,
            Flicker = light.Flicker
        }, mps);
    }
}

/// <summary>
/// A bitmask over a map's grid (design/BATTLE_MAP.md "Vision and fog of war" 4): cells
/// <see cref="CellSize"/> squares a side (half a square, a quarter square per bit; larger on a map
/// so big that the mask would pass <see cref="MaxCells"/>), row by row from the top-left, bit 0 of
/// each byte first, as <see cref="SceneExplorationDto.Mask"/> stores it.
/// </summary>
public sealed class FogMask
{
    /// <summary>The cell side on an ordinary map, in squares.</summary>
    public const double DefaultCellSize = 0.5;

    /// <summary>The most cells a mask holds (1 Mi bits, 128 KiB).</summary>
    public const int MaxCells = 1 << 20;

    private readonly byte[] _bits;

    private FogMask(int columns, int rows, double cellSize, byte[] bits)
    {
        Columns = columns;
        Rows = rows;
        CellSize = cellSize;
        _bits = bits;
    }

    public int Columns { get; }
    public int Rows { get; }
    public double CellSize { get; }

    /// <summary>An empty mask for a map <paramref name="widthSquares"/> × <paramref name="heightSquares"/>.</summary>
    public static FogMask For(int widthSquares, int heightSquares)
    {
        var width = Math.Max(1, widthSquares);
        var height = Math.Max(1, heightSquares);
        var cell = DefaultCellSize;
        while ((long)Math.Ceiling(width / cell) * (long)Math.Ceiling(height / cell) > MaxCells)
            cell *= 2;
        var columns = (int)Math.Ceiling(width / cell);
        var rows = (int)Math.Ceiling(height / cell);
        return new FogMask(columns, rows, cell, new byte[(columns * rows + 7) / 8]);
    }

    /// <summary>A stored mask, or null when it doesn't fit this shape (the map's size changed).</summary>
    public static FogMask? FromStored(SceneExplorationDto row, FogMask shape) =>
        row.Columns == shape.Columns && row.Rows == shape.Rows && Math.Abs(row.CellSize - shape.CellSize) < 1e-9
            && row.Mask.Length == shape._bits.Length
            ? new FogMask(row.Columns, row.Rows, row.CellSize, (byte[])row.Mask.Clone())
            : null;

    /// <summary>An empty mask of the same shape.</summary>
    public FogMask Empty() => new(Columns, Rows, CellSize, new byte[_bits.Length]);

    /// <summary>A copy.</summary>
    public FogMask Clone() => new(Columns, Rows, CellSize, (byte[])_bits.Clone());

    /// <summary>The bits, as stored.</summary>
    public byte[] ToBytes() => (byte[])_bits.Clone();

    /// <summary>The bits as base64 (for the canvas).</summary>
    public string ToBase64() => Convert.ToBase64String(_bits);

    public bool this[int column, int row]
    {
        get
        {
            if (column < 0 || row < 0 || column >= Columns || row >= Rows)
                return false;
            var i = row * Columns + column;
            return (_bits[i >> 3] & (1 << (i & 7))) != 0;
        }
        set
        {
            if (column < 0 || row < 0 || column >= Columns || row >= Rows)
                return;
            var i = row * Columns + column;
            if (value)
                _bits[i >> 3] |= (byte)(1 << (i & 7));
            else
                _bits[i >> 3] &= (byte)~(1 << (i & 7));
        }
    }

    /// <summary>The cell holding a point (squares); false off the map.</summary>
    public bool AtSquares(double x, double y) =>
        x >= 0 && y >= 0 && this[(int)Math.Floor(x / CellSize), (int)Math.Floor(y / CellSize)];

    /// <summary>Whether any cell is set.</summary>
    public bool Any => _bits.Any(b => b != 0);

    /// <summary>How many cells are set.</summary>
    public int Count => _bits.Sum(b => System.Numerics.BitOperations.PopCount(b));

    /// <summary>Clears every cell not set in <paramref name="other"/> (same shape).</summary>
    public void IntersectWith(FogMask other)
    {
        if (other.Columns != Columns || other.Rows != Rows)
            throw new ArgumentException("The masks have different shapes.", nameof(other));
        for (var i = 0; i < _bits.Length; i++)
            _bits[i] &= other._bits[i];
    }

    /// <summary>Sets every cell.</summary>
    public void Fill()
    {
        for (var i = 0; i < _bits.Length; i++)
            _bits[i] = 0xFF;
        // Bits past the last cell stay clear (Count and Any read every byte)
        var extra = _bits.Length * 8 - Columns * Rows;
        if (extra > 0)
            _bits[^1] = (byte)(0xFF >> extra);
    }

    /// <summary>Clears every cell set in <paramref name="other"/> (same shape).</summary>
    public void ExceptWith(FogMask other)
    {
        if (other.Columns != Columns || other.Rows != Rows)
            throw new ArgumentException("The masks have different shapes.", nameof(other));
        for (var i = 0; i < _bits.Length; i++)
            _bits[i] &= (byte)~other._bits[i];
    }

    /// <summary>Sets every cell set in <paramref name="other"/> (same shape); whether anything changed.</summary>
    public bool UnionWith(FogMask other)
    {
        if (other.Columns != Columns || other.Rows != Rows)
            throw new ArgumentException("The masks have different shapes.", nameof(other));
        var changed = false;
        for (var i = 0; i < _bits.Length; i++)
        {
            var merged = (byte)(_bits[i] | other._bits[i]);
            if (merged != _bits[i])
            {
                _bits[i] = merged;
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>
    /// Sets the cells whose middle is inside <paramref name="polygon"/> (squares) and that
    /// <paramref name="accept"/> takes (column, row, middle x, middle y), a row at a time.
    /// </summary>
    public void FillPolygon(IReadOnlyList<MapPoint> polygon, Func<int, int, double, double, bool>? accept = null)
    {
        if (polygon.Count < 3)
            return;
        var minY = polygon.Min(p => p.Y);
        var maxY = polygon.Max(p => p.Y);
        var firstRow = Math.Max(0, (int)Math.Floor(minY / CellSize));
        var lastRow = Math.Min(Rows - 1, (int)Math.Ceiling(maxY / CellSize));
        var crossings = new List<double>();
        for (var r = firstRow; r <= lastRow; r++)
        {
            var y = (r + 0.5) * CellSize;
            crossings.Clear();
            for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            {
                var a = polygon[j];
                var b = polygon[i];
                if ((a.Y > y) != (b.Y > y))
                    crossings.Add(a.X + (y - a.Y) * (b.X - a.X) / (b.Y - a.Y));
            }
            crossings.Sort();
            for (var k = 0; k + 1 < crossings.Count; k += 2)
            {
                var from = Math.Max(0, (int)Math.Ceiling(crossings[k] / CellSize - 0.5));
                var to = Math.Min(Columns - 1, (int)Math.Floor(crossings[k + 1] / CellSize - 0.5));
                for (var c = from; c <= to; c++)
                {
                    if (accept == null || accept(c, r, (c + 0.5) * CellSize, y))
                        this[c, r] = true;
                }
            }
        }
    }

    /// <summary>Sets the cells whose middle is within <paramref name="radius"/> of
    /// <paramref name="center"/> (squares) that <paramref name="accept"/> takes.</summary>
    public void FillCircle(MapPoint center, double radius, Func<int, int, double, double, bool>? accept = null) =>
        PaintCircle(center, radius, true, accept);

    /// <summary>Sets (or clears) the cells whose middle is within <paramref name="radius"/> of a point of the stroke (squares).</summary>
    public void PaintStroke(IReadOnlyList<MapPoint> stroke, double radius, bool value)
    {
        if (stroke.Count == 0 || !(radius > 0))
            return;
        if (stroke.Count == 1)
        {
            PaintCircle(stroke[0], radius, value, null);
            return;
        }
        for (var i = 1; i < stroke.Count; i++)
        {
            var a = stroke[i - 1];
            var b = stroke[i];
            int c0 = Math.Max(0, (int)Math.Floor((Math.Min(a.X, b.X) - radius) / CellSize));
            int c1 = Math.Min(Columns - 1, (int)Math.Floor((Math.Max(a.X, b.X) + radius) / CellSize));
            int r0 = Math.Max(0, (int)Math.Floor((Math.Min(a.Y, b.Y) - radius) / CellSize));
            int r1 = Math.Min(Rows - 1, (int)Math.Floor((Math.Max(a.Y, b.Y) + radius) / CellSize));
            for (var r = r0; r <= r1; r++)
                for (var c = c0; c <= c1; c++)
                {
                    var middle = new MapPoint((c + 0.5) * CellSize, (r + 0.5) * CellSize);
                    if (MapGeometry.DistanceToSegment(middle, a, b) <= radius + MapGeometry.Epsilon)
                        this[c, r] = value;
                }
        }
    }

    private void PaintCircle(MapPoint center, double radius, bool value, Func<int, int, double, double, bool>? accept)
    {
        if (!(radius > 0))
            return;
        int c0 = Math.Max(0, (int)Math.Floor((center.X - radius) / CellSize));
        int c1 = Math.Min(Columns - 1, (int)Math.Floor((center.X + radius) / CellSize));
        int r0 = Math.Max(0, (int)Math.Floor((center.Y - radius) / CellSize));
        int r1 = Math.Min(Rows - 1, (int)Math.Floor((center.Y + radius) / CellSize));
        for (var r = r0; r <= r1; r++)
            for (var c = c0; c <= c1; c++)
            {
                double x = (c + 0.5) * CellSize, y = (r + 0.5) * CellSize;
                if (new MapPoint(x, y).DistanceTo(center) <= radius + MapGeometry.Epsilon && (accept == null || accept(c, r, x, y)))
                    this[c, r] = value;
            }
    }
}
