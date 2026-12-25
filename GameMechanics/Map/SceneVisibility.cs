using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// What each player character on a scene sees now (design/BATTLE_MAP.md "Vision and fog of war",
/// "Server shape"), computed by <see cref="SceneVisibility"/> for one state of the scene (its walls,
/// doors, lights and tokens).
/// </summary>
public sealed class SceneVision
{
    internal SceneVision(int sceneId, string stateKey, double metersPerSquare, FogMask shape, MapLightField light,
        FogMask? litCells, IReadOnlyDictionary<int, SceneEye> eyes, Dictionary<int, SceneExplorationDto> exploration)
    {
        SceneId = sceneId;
        StateKey = stateKey;
        MetersPerSquare = metersPerSquare;
        Shape = shape;
        Light = light;
        LitCells = litCells;
        Eyes = eyes;
        ExplorationRows = exploration;
    }

    public int SceneId { get; }
    internal string StateKey { get; }
    public double MetersPerSquare { get; }

    /// <summary>The grid of cells masks use (empty).</summary>
    public FogMask Shape { get; }

    public MapLightField Light { get; }

    /// <summary>The lit cells; null when the whole scene is lit.</summary>
    public FogMask? LitCells { get; }

    /// <summary>The player characters with a token on the scene, by character id.</summary>
    public IReadOnlyDictionary<int, SceneEye> Eyes { get; }

    // Each character's exploration as stored after this state was seen (changed only under the scene's lock)
    internal Dictionary<int, SceneExplorationDto> ExplorationRows { get; }

    /// <summary>The characters with a record of the scene or a token on it: the party, for Shared vision.</summary>
    public IReadOnlyCollection<int> Party => Eyes.Keys.Union(ExplorationRows.Keys).ToList();

    /// <summary>What a character has explored (empty when it has seen nothing).</summary>
    public FogMask ExploredBy(int characterId) =>
        ExplorationRows.TryGetValue(characterId, out var row) && FogMask.FromStored(row, Shape) is { } mask ? mask : Shape.Empty();

    /// <summary>A character's last-seen records (none: empty).</summary>
    public IReadOnlyList<SceneLastSeenDto> LastSeenBy(int characterId) =>
        ExplorationRows.TryGetValue(characterId, out var row) ? row.LastSeen : [];

    /// <summary>
    /// What the characters found by searching (stage 22), as last read (<see cref="SceneVisionCache"/> keeps a scene's
    /// finds, read again once a find is added or forgotten). A found token is part of the state (a party eye sees the
    /// hidden tokens its character knows of, found by it or with Shared vision by the party: a new one makes a new
    /// state); a found door or region isn't (a player's view adds the doors and regions they know of from here, so the
    /// cached state gets the finds as they are now without being computed again).
    /// </summary>
    public SceneFinds Finds { get; internal set; } = SceneFinds.None;
}

/// <summary>A player character's sight from its token (meters), and what it sees now.</summary>
public sealed class SceneEye
{
    internal SceneEye(int characterId, Guid tokenId, MapPoint center, IReadOnlyList<MapPoint> sight, FogMask visibleNow, IReadOnlySet<Guid> sees,
        FogMask? seenOnTheWay = null, FogMask? seesLit = null, IReadOnlySet<Guid>? sensed = null, MapSenses? senses = null,
        IReadOnlyList<MapPoint>? piercingSight = null, FogMask? seesBySense = null, IReadOnlyList<SceneFarSightCone>? farSight = null)
    {
        FarSight = farSight ?? [];
        SeenOnTheWay = seenOnTheWay;
        CharacterId = characterId;
        TokenId = tokenId;
        Center = center;
        Sight = sight;
        VisibleNow = visibleNow;
        Sees = sees;
        SeesLit = seesLit ?? visibleNow;
        Sensed = sensed ?? new HashSet<Guid>();
        Senses = senses ?? MapSenses.None;
        PiercingSight = piercingSight;
        SeesBySense = seesBySense;
    }

    public int CharacterId { get; }
    public Guid TokenId { get; }
    public MapPoint Center { get; }

    /// <summary>The sight polygon (<see cref="MapVision.SightPolygon"/>; magical darkness's edges stop it).</summary>
    public IReadOnlyList<MapPoint> Sight { get; }

    /// <summary>
    /// With senses that see into magical darkness (stage 15), the sight polygon without the darkness's
    /// edges (what those senses look through); null otherwise.
    /// </summary>
    public IReadOnlyList<MapPoint>? PiercingSight { get; }

    /// <summary>The polygon to draw its sight with: <see cref="PiercingSight"/> when it has one, else <see cref="Sight"/>.</summary>
    public IReadOnlyList<MapPoint> DrawnSight => PiercingSight ?? Sight;

    /// <summary>The cells it sees now: in sight and lit (or seen by darkvision), or near enough to see in the dark.</summary>
    public FogMask VisibleNow { get; }

    /// <summary>The cells it sees by light or a sense (stage 15): <see cref="VisibleNow"/> without those it only senses near it.</summary>
    public FogMask SeesLit { get; }

    /// <summary>Of <see cref="SeesLit"/>, the cells its darkvision sees (null: none): drawn whole, not cut to the lights' glows.</summary>
    public FogMask? SeesBySense { get; }

    /// <summary>
    /// The tokens it sees now or senses near it (only tokens players may see, and stage 22's hidden tokens its character
    /// knows of from a search; not its own): what it is shown.
    /// </summary>
    public IReadOnlySet<Guid> Sees { get; }

    /// <summary>
    /// Of <see cref="Sees"/>, the tokens it only senses (within <see cref="MapVision.SeesWithoutLightMeters"/>
    /// in the dark, <see cref="MapSighting.Sensed"/>): shown, but unseen for the rules (stage 16).
    /// </summary>
    public IReadOnlySet<Guid> Sensed { get; }

    /// <summary>
    /// Its senses (stage 15), from its character's effects, as of the vision state this eye was computed for. Far
    /// sights that change nothing shown on the scene (clear air) aren't part of that state, so their cones here may
    /// be aimed as they were, or missing: for noticing at range use <see cref="MagnificationToward"/> with the
    /// token as it stands now (or <see cref="MapNoticing"/>).
    /// </summary>
    public MapSenses Senses { get; }

    /// <summary>
    /// Its far sights' cones (design/BATTLE_MAP.md "Far sight") where they change what it sees: through a
    /// scene's visibility, a cone that reaches farther than it or gathers light, each with its own polygon and
    /// visibility; empty otherwise (in clear air a far sight changes nothing shown, only noticing at range).
    /// </summary>
    public IReadOnlyList<SceneFarSightCone> FarSight { get; }

    /// <summary>
    /// How many times nearer <paramref name="point"/> (meters) looks to it: its far sight's magnification when a
    /// cone holds the direction, else 1 (stage 16's noticing at range, <see cref="MapNoticing"/>; in clear air too).
    /// Read from <paramref name="tokenNow"/>, its token as stored now (its facing and effects), not from
    /// <see cref="Senses"/>: a turn in clear air doesn't make a new vision state, so a cached eye can be aimed the old way.
    /// </summary>
    public double MagnificationToward(SceneTokenDto tokenNow, MapPoint point)
    {
        if (tokenNow.Id != TokenId)
            throw new ArgumentException("The eye's own token, as it stands now.", nameof(tokenNow));
        return MapSenses.Of(tokenNow).MagnificationToward(Center, point);
    }

    private MapPolygon? _sightShape;
    private MapPolygon? _piercingShape;

    // How far its senses see through magical darkness's edges: its piercing darkvision, as far as dim
    // things are seen through the scene's visibility (MapVision.See's Pierces)
    private double PiercingReach(MapLightField light) =>
        Math.Min(Senses.PiercingDarkvisionMeters, MapVision.SeenOutTo(LightLevel.Dim, light.VisibilityMeters)) + MapGeometry.Epsilon;

    /// <summary>
    /// The polygons it has in sight, each seen whole from <see cref="Center"/>: its <see cref="Sight"/>, its
    /// <see cref="PiercingSight"/> only as far as the senses that pierce darkness reach, and its far sights' cones.
    /// </summary>
    internal IEnumerable<IReadOnlyList<MapPoint>> SightShapes(MapLightField light)
    {
        yield return Sight;
        if (PiercingSight is { } piercing)
        {
            var reach = PiercingReach(light);
            yield return piercing.Select(p => Center.DistanceTo(p) is var d && d > reach ? Center + (p - Center) * (reach / d) : p).ToList();
        }
        foreach (var cone in FarSight)
            yield return cone.Polygon;
    }

    /// <summary>
    /// Whether it sees light <paramref name="source"/> itself (Allard's law: <see cref="MapLightField.SeesSource"/>):
    /// in its <see cref="Sight"/> (magical darkness's edges stop it) within the scene's visibility, or, with senses
    /// that pierce darkness, in its <see cref="PiercingSight"/> only within those senses' reach.
    /// </summary>
    public bool SeesLightSource(MapLightField light, MapLight source)
    {
        _sightShape ??= new MapPolygon(Sight);
        if (light.SeesSource(Center, _sightShape, source))
            return true;
        // Through a far sight's cone a lamp is seen as far as the visibility reaches in it
        foreach (var cone in FarSight)
        {
            if ((cone.VisibilityMeters is not { } v || Center.DistanceTo(source.Position) <= v + MapGeometry.Epsilon)
                && cone.Shape.Contains(source.Position))
                return true;
        }
        if (PiercingSight == null || Center.DistanceTo(source.Position) > PiercingReach(light))
            return false;
        _piercingShape ??= new MapPolygon(PiercingSight);
        return light.SeesSource(Center, _piercingShape, source);
    }

    /// <summary>
    /// Whether light <paramref name="light"/>'s lit <paramref name="area"/> meets what it has in sight: its
    /// <see cref="Sight"/>, or, with senses that pierce darkness, its <see cref="PiercingSight"/> where the light
    /// reaches within those senses' reach.
    /// </summary>
    public bool LightReaches(MapLightField field, MapLight light, IReadOnlyList<MapPoint> area) =>
        SceneFogs.Overlap(area, Sight)
        || FarSight.Any(cone => SceneFogs.Overlap(area, cone.Polygon))
        || PiercingSight != null && Center.DistanceTo(light.Position) - light.Reach <= PiercingReach(field) && SceneFogs.Overlap(area, PiercingSight);

    /// <summary>
    /// What it saw on its way here since the last computed state (<see cref="SceneVisibility.PathSamples"/>
    /// points along the straight line it moved, up to the first wall that stops movement), added to
    /// its explored cells; null when it hasn't moved.
    /// </summary>
    public FogMask? SeenOnTheWay { get; }
}

/// <summary>
/// A far sight's cone from an eye (design/BATTLE_MAP.md "Far sight"), in meters: its sight polygon cut to the
/// cone (walls, closed doors and magical darkness stop it) out to where the scene's visibility reaches in it,
/// and that visibility (null: no limit, a far sight that ignores fog).
/// </summary>
public sealed class SceneFarSightCone
{
    internal SceneFarSightCone(MapFarSight farSight, IReadOnlyList<MapPoint> polygon, double? visibilityMeters)
    {
        FarSight = farSight;
        Polygon = polygon;
        VisibilityMeters = visibilityMeters;
    }

    /// <summary>The far sight it is.</summary>
    public MapFarSight FarSight { get; }

    /// <summary>The cone's sight polygon (meters).</summary>
    public IReadOnlyList<MapPoint> Polygon { get; }

    /// <summary>The scene's visibility as it reaches in the cone (null: no limit).</summary>
    public double? VisibilityMeters { get; }

    private MapPolygon? _shape;
    internal MapPolygon Shape => _shape ??= new MapPolygon(Polygon);
}

/// <summary>
/// What an NPC sees now (design/BATTLE_MAP.md "Built (stage 10)"): its <see cref="Eye"/> (sight
/// polygon, cells and tokens seen) and its last-seen records after this look (a copy).
/// </summary>
public sealed class SceneNpcSight
{
    internal SceneNpcSight(SceneEye eye, IReadOnlyList<SceneLastSeenDto> lastSeen, string stateKey, string geometryKey)
    {
        Eye = eye;
        LastSeen = lastSeen;
        StateKey = stateKey;
        GeometryKey = geometryKey;
    }

    public SceneEye Eye { get; }

    /// <summary>Every token it has a record of: <see cref="SceneLastSeenDto.Visible"/> ones it sees now, the others markers.</summary>
    public IReadOnlyList<SceneLastSeenDto> LastSeen { get; }

    /// <summary>
    /// Where the lights are whose source it sees (meters; Rocky 2026-12-07, Allard's law: a lamp is seen
    /// through fog farther than what it lights, at any distance in clear air; <see cref="MapLightField.SeesSource"/>).
    /// </summary>
    public IReadOnlyList<SceneSeenLight> LightSources { get; init; } = [];

    internal string StateKey { get; }
    internal string GeometryKey { get; }
}

/// <summary>
/// What one character sees now, for the rules (design/BATTLE_MAP.md "Light in the rules (stage 16)",
/// <see cref="SceneVisibility.GetRulesSightAsync"/>): its own eye (a party member's or an NPC's, its own senses:
/// never the party's Shared vision), the scene's light and walls, and its token as stored now. Says how it takes
/// in a token, the light it sees a token in (<see cref="MapSeenLight"/>), the light at a token, and the noticing
/// range modifier toward one.
/// </summary>
public sealed class SceneRulesSight
{
    private readonly IReadOnlyList<MapWall> _walls;
    private readonly IReadOnlyList<MapWall> _realWalls;

    internal SceneRulesSight(SceneEye eye, SceneTokenDto token, MapLightField light, IReadOnlyList<MapWall> walls,
        IReadOnlyList<MapWall> realWalls, double metersPerSquare)
    {
        Eye = eye;
        Token = token;
        Light = light;
        _walls = walls;
        _realWalls = realWalls;
        MetersPerSquare = metersPerSquare;
    }

    /// <summary>The character's eye (its sight polygon, what it sees and senses, its senses).</summary>
    public SceneEye Eye { get; }

    /// <summary>Its token as stored now.</summary>
    public SceneTokenDto Token { get; }

    /// <summary>The scene's light.</summary>
    public MapLightField Light { get; }

    public double MetersPerSquare { get; }

    private MapPoint Middle(SceneTokenDto token) => new(token.X * MetersPerSquare, token.Y * MetersPerSquare);

    /// <summary>
    /// How it takes in <paramref name="target"/> now: from its eye for a token it may be shown; for one it isn't (an
    /// NPC the GM hid from the players, seen by a player character for a GM's attack) by the same sight test.
    /// </summary>
    public MapSighting SightingOf(SceneTokenDto target)
    {
        if (target.Id == Token.Id)
            return MapSighting.Seen;
        if (Eye.Sees.Contains(target.Id))
            return Eye.Sensed.Contains(target.Id) ? MapSighting.Sensed : MapSighting.Seen;
        if (SceneView.PlayersSee(target) || !SceneVisibility.IsPartyToken(Token))
            return MapSighting.Unseen;
        return MapVision.See(Eye.Center, MapQueries.Footprint(target, MetersPerSquare), _walls, Light, Eye.Senses,
            MapTargetTraits.Of(target), _realWalls);
    }

    /// <summary>The light it sees <paramref name="target"/> in, for the rules (<see cref="MapVision.LightOn"/>).</summary>
    public MapSeenLight LightOn(SceneTokenDto target) =>
        MapVision.LightOn(Eye.Center, MapQueries.Footprint(target, MetersPerSquare), _walls, Light, Eye.Senses, SightingOf(target));

    /// <summary>The light at a token's middle as it is (no senses: what others see it in).</summary>
    public LightLevel LightAt(SceneTokenDto token) => Light.LevelAt(Middle(token));

    /// <summary>The light at its own token's middle as it sees in it (its senses: close work, noticing with no target).</summary>
    public LightLevel SeesIn
    {
        get
        {
            var here = Middle(Token);
            return Eye.Senses.Perceived(Light.LevelAt(here), 0, Light.InDarkness(here));
        }
    }

    /// <summary>
    /// The noticing range modifier toward <paramref name="target"/> (<see cref="MapNoticing.ModifierFor"/>: the
    /// distance, whether it moved this round, its far sight toward it as its token faces now).
    /// </summary>
    public int NoticingModifier(SceneTokenDto target) => MapNoticing.ModifierFor(Token, target, MetersPerSquare);
}

/// <summary>A light whose source a viewer sees (meters), and the token that carries it (null: a map light).</summary>
public sealed record SceneSeenLight(MapPoint Position, Guid? CarrierTokenId);

/// <summary>How the GM's fog brush changes what characters have explored.</summary>
public enum FogEditKind
{
    /// <summary>Marks the area explored.</summary>
    Reveal,

    /// <summary>Marks the area unexplored again (what a character sees now comes back at once).</summary>
    Hide,

    /// <summary>Forgets everything the characters have seen of the scene: explored area and last-seen markers.</summary>
    Reset
}

/// <summary>
/// The scenes' computed vision, in memory (a singleton): each scene's last computed state, its walls
/// and light field and the sight polygons of tokens that haven't moved, so viewers fetching the same
/// state share one computation.
/// </summary>
public sealed class SceneVisionCache
{
    internal sealed class Entry
    {
        public readonly SemaphoreSlim Lock = new(1, 1);
        public SceneVision? Current;
        public string? GeometryKey;
        // The walls sight and light stop at: the document's in play and (stage 15) magical darkness's edges
        public IReadOnlyList<MapWall> Walls = [];
        // The document's walls alone (senses that pierce magical darkness look through its edges)
        public IReadOnlyList<MapWall> RealWalls = [];
        public IReadOnlyList<MapPolygon> Darkness = [];
        public MapLightField? Light;
        public FogMask? Shape;
        public FogMask? LitCells;
        public FogMask? DarkCells;
        // Rocky 2026-12-07: the scene's visibility (null: clear), how far sight polygons reach, the Bright cells (with a visibility)
        public double? Visibility;
        public double Range;
        public FogMask? BrightCells;
        public Dictionary<(Guid Token, double X, double Y), IReadOnlyList<MapPoint>> Sight = [];
        public Dictionary<(Guid Token, double X, double Y), IReadOnlyList<MapPoint>> PiercingSight = [];
        // Far sight (design/BATTLE_MAP.md "Far sight"): a far-sighted token's whole sight polygon out to where
        // its cone's visibility reaches, kept while it stands there (its cone is cut from it as it turns)
        // (by token: replaced by each look, so a reach that changed or binoculars lowered leave nothing behind)
        public Dictionary<Guid, List<(double X, double Y, double Range, IReadOnlyList<MapPoint> Polygon)>> FarSight = [];
        // Stage 10: what each NPC an agent asked about saw, at the state it was computed for
        public Dictionary<int, SceneNpcSight> NpcSight = [];
        // Stage 22: the scene's finds as last read (null: read them again), and the party characters on the scene
        // then (a character leaving the table or deleted takes its finds with it: read again when they change)
        // (FindsVersion counts the changes: a read that a change overtook isn't kept; both under FindsGate)
        public SceneFinds? Finds;
        public string? FindsParty;
        public int FindsVersion;
        public readonly object FindsGate = new();
    }

    private readonly ConcurrentDictionary<int, Entry> _entries = new();

    internal Entry For(int sceneId) => _entries.GetOrAdd(sceneId, _ => new Entry());

    /// <summary>
    /// A find on the scene was added or forgotten (stage 22, <see cref="SceneFinds"/>): its finds are read again on the
    /// next view. Call it once the change is committed (<see cref="IUnitOfWork.AfterCommit"/>, as
    /// <see cref="SceneFinds.Changed"/> does).
    /// </summary>
    public void FindsChanged(int sceneId)
    {
        if (!_entries.TryGetValue(sceneId, out var entry))
            return;
        lock (entry.FindsGate)
        {
            entry.FindsVersion++;
            entry.Finds = null;
        }
    }

    /// <summary>Drops a scene's cached vision (it is computed again on the next view).</summary>
    public void Forget(int sceneId) => _entries.TryRemove(sceneId, out _);

    /// <summary>Whether anything of the scene is kept in memory.</summary>
    public bool Holds(int sceneId) => _entries.ContainsKey(sceneId);
}

/// <summary>
/// Computes what the player characters on a scene see (design/BATTLE_MAP.md "Server shape":
/// <c>SceneVisibility</c>) and records it: each character's explored cells (a union, never less) and
/// last-seen markers (<see cref="ISceneExplorationDal"/>). Computed when a viewer asks for the scene
/// (<see cref="SceneView"/>) and its state has changed since (a token moved, a door, a wall, a light),
/// so only scenes someone is looking at are computed; the result is shared by every viewer of that
/// state (<see cref="SceneVisionCache"/>). Callers check who may see what; this sees for everyone.
/// </summary>
public sealed class SceneVisibility
{
    private readonly SceneVisionCache _cache;
    private readonly ISceneExplorationDal _explorationDal;
    private readonly IUnitOfWork _unitOfWork;

    /// <summary>At most this many points along a move are looked from (one about every <see cref="PathSampleSquares"/> squares).</summary>
    public const int PathSamples = 8;

    /// <summary>How far apart, in squares, the points looked from along a move are.</summary>
    public const double PathSampleSquares = 2;

    public SceneVisibility(SceneVisionCache cache, ISceneExplorationDal explorationDal, IUnitOfWork unitOfWork)
    {
        _cache = cache;
        _explorationDal = explorationDal;
        _unitOfWork = unitOfWork;
    }

    /// <summary>
    /// The vision of <paramref name="scene"/> with <paramref name="tokens"/> where they stand, at game
    /// time <paramref name="gameTime"/> (seconds; last-seen markers are timed with it). Records what
    /// the characters see when the state is new. Don't call it inside a unit of work.
    /// </summary>
    public async Task<SceneVision> GetAsync(SceneDto scene, IReadOnlyList<SceneTokenDto> tokens, long gameTime)
    {
        var entry = _cache.For(scene.Id);
        await entry.Lock.WaitAsync();
        try
        {
            // Stage 22: what was found by searching, kept with the scene's entry until a find is added or forgotten
            // (SceneVisionCache.FindsChanged) or the party on the scene changes; only found tokens are part of the
            // state (a party eye sees the hidden tokens it knows of), so a found door or region changes no state
            var party = string.Join(",", tokens.Where(IsPartyToken).Select(t => t.CharacterId!.Value).Distinct().Order());
            SceneFinds? finds;
            int version;
            lock (entry.FindsGate)
            {
                finds = entry.FindsParty == party ? entry.Finds : null;
                version = entry.FindsVersion;
            }
            if (finds == null)
            {
                finds = SceneFinds.Of(await _explorationDal.GetFindsAsync(scene.Id));
                // Not kept if a find changed while it was read (read again next time)
                lock (entry.FindsGate)
                {
                    entry.Finds = entry.FindsVersion == version ? finds : null;
                    entry.FindsParty = party;
                }
            }
            var key = StateKey(scene, tokens) + finds.KeyFor(scene.VisionMode);
            if (entry.Current is { } current && current.StateKey == key)
            {
                current.Finds = finds;
                return current;
            }
            var vision = Compute(entry, scene, tokens, key, finds);
            await _unitOfWork.RunAsync(async () =>
            {
                var rows = (await _explorationDal.GetExplorationAsync(scene.Id)).ToDictionary(r => r.CharacterId);
                var present = tokens.Where(t => SceneView.PlayersSee(t, scene.Document)).Select(t => t.Id).ToHashSet();
                foreach (var characterId in vision.Eyes.Keys.Union(rows.Keys).ToList())
                {
                    vision.Eyes.TryGetValue(characterId, out var eye);
                    var isNew = !rows.TryGetValue(characterId, out var row);
                    row ??= new SceneExplorationDto { SceneId = scene.Id, CharacterId = characterId };
                    var mask = FogMask.FromStored(row, vision.Shape);
                    var changed = isNew || mask == null;
                    mask ??= vision.Shape.Empty();
                    if (eye != null && mask.UnionWith(eye.VisibleNow))
                        changed = true;
                    if (eye?.SeenOnTheWay is { } onTheWay && mask.UnionWith(onTheWay))
                        changed = true;
                    // A hidden token found by searching (stage 22) is shown, never remembered as a marker
                    var seen = eye == null
                        ? new Dictionary<Guid, (double X, double Y)>()
                        : tokens.Where(t => eye.Sees.Contains(t.Id) && present.Contains(t.Id)).ToDictionary(t => t.Id, t => (t.X, t.Y));
                    if (MapVision.UpdateLastSeen(row.LastSeen, seen, present, eye?.VisibleNow ?? vision.Shape, gameTime))
                        changed = true;
                    if (changed)
                    {
                        row.Columns = mask.Columns;
                        row.Rows = mask.Rows;
                        row.CellSize = mask.CellSize;
                        row.Mask = mask.ToBytes();
                        await _explorationDal.SaveExplorationAsync(row);
                    }
                    vision.ExplorationRows[characterId] = row;
                }
            });
            entry.Current = vision;
            return vision;
        }
        catch
        {
            // Computed again next time
            entry.Current = null;
            throw;
        }
        finally
        {
            entry.Lock.Release();
        }
    }

    /// <summary>
    /// Finds on scene <paramref name="sceneId"/> were added or forgotten (stage 22): its cached finds are read again
    /// once the current unit of work commits (<see cref="SceneFinds.Changed"/>).
    /// </summary>
    public void FindsChanged(int sceneId) => SceneFinds.Changed(_unitOfWork, _cache, sceneId);

    /// <summary>
    /// The GM's fog brush on <paramref name="scene"/>: reveals or hides the cells within
    /// <paramref name="radius"/> squares of the <paramref name="stroke"/> (squares) for each of
    /// <paramref name="characterIds"/>, or resets what they have seen. Don't call it inside a unit of work.
    /// </summary>
    public async Task EditAsync(SceneDto scene, IReadOnlyCollection<int> characterIds, FogEditKind kind,
        IReadOnlyList<MapPoint> stroke, double radius)
    {
        var entry = _cache.For(scene.Id);
        await entry.Lock.WaitAsync();
        try
        {
            await _unitOfWork.RunAsync(async () =>
            {
                // The brush is the players' fog: an NPC's record (stage 10) is never touched
                var npcs = (await _explorationDal.GetExplorationAsync(scene.Id, npcs: true)).Select(r => r.CharacterId).ToHashSet();
                characterIds = characterIds.Where(id => !npcs.Contains(id)).ToList();
                if (kind == FogEditKind.Reset)
                {
                    await _explorationDal.DeleteExplorationAsync(scene.Id, characterIds);
                    // Stage 22: what they found by searching goes with what they have seen
                    await _explorationDal.DeleteFindsAsync(scene.Id, characterIds);
                    FindsChanged(scene.Id);
                    return;
                }
                var shape = FogMask.For(scene.Document.Grid.WidthSquares, scene.Document.Grid.HeightSquares);
                var rows = (await _explorationDal.GetExplorationAsync(scene.Id)).ToDictionary(r => r.CharacterId);
                foreach (var characterId in characterIds.Distinct())
                {
                    var row = rows.GetValueOrDefault(characterId) ?? new SceneExplorationDto { SceneId = scene.Id, CharacterId = characterId };
                    var mask = FogMask.FromStored(row, shape) ?? shape.Empty();
                    mask.PaintStroke(stroke, radius, kind == FogEditKind.Reveal);
                    row.Columns = mask.Columns;
                    row.Rows = mask.Rows;
                    row.CellSize = mask.CellSize;
                    row.Mask = mask.ToBytes();
                    await _explorationDal.SaveExplorationAsync(row);
                }
            });
        }
        finally
        {
            // What they see now is added back on the next view
            entry.Current = null;
            entry.Lock.Release();
        }
    }

    /// <summary>
    /// What NPC <paramref name="characterId"/> sees on <paramref name="scene"/> now (design/BATTLE_MAP.md
    /// "Built (stage 10)"), with its last-seen records brought up to date and its row recorded
    /// (<see cref="SceneExplorationDto.IsNpc"/>, never part of the party's). Computed only when asked
    /// (an NPC agent's <c>get_surroundings</c>, <c>move</c> or <c>attack</c>) and the scene's state
    /// changed since; null when the NPC has no token on the scene. An NPC sees every character token
    /// (NPCs hidden from players too) and objects that aren't hidden. Don't call it inside a unit of work.
    /// </summary>
    public async Task<SceneNpcSight?> GetNpcSightAsync(SceneDto scene, IReadOnlyList<SceneTokenDto> tokens, long gameTime, int characterId)
    {
        var token = tokens.FirstOrDefault(t => IsNpcToken(t) && t.CharacterId == characterId);
        if (token == null)
            return null;
        var entry = _cache.For(scene.Id);
        // Game time too: each look times the records of what it still sees (a later loss dates from the last look)
        // and its own far sight where it changes what is seen (not in the party's key: turning it recomputes only this)
        var key = NpcLookKey(scene, tokens, gameTime, token);
        await entry.Lock.WaitAsync();
        try
        {
            if (entry.NpcSight.TryGetValue(characterId, out var cached) && cached.StateKey == key)
                return cached;
            EnsureGeometry(entry, scene, tokens);
            var mps = MapWallMapping.MetersPerSquare(scene.Document);
            var center = new MapPoint(token.X * mps, token.Y * mps);
            // Its sight polygon is kept while it and the walls stay where they are
            var same = cached != null && cached.Eye.TokenId == token.Id && cached.GeometryKey == entry.GeometryKey
                && cached.Eye.Center.DistanceTo(center) <= MapGeometry.Epsilon;
            var eye = Look(entry, scene.Document, tokens, token, characterId,
                same ? cached!.Eye.Sight : null, same ? cached!.Eye.PiercingSight : null, t => NpcMaySee(t, scene.Document), null);
            var visible = eye.VisibleNow;
            var sees = eye.Sees;

            SceneExplorationDto row = null!;
            await _unitOfWork.RunAsync(async () =>
            {
                var stored = (await _explorationDal.GetExplorationAsync(scene.Id, npcs: true)).FirstOrDefault(r => r.CharacterId == characterId);
                row = stored ?? new SceneExplorationDto { SceneId = scene.Id, CharacterId = characterId, IsNpc = true };
                var shape = entry.Shape!;
                var mask = FogMask.FromStored(row, shape);
                var changed = stored == null || mask == null;
                mask ??= shape.Empty();
                if (mask.UnionWith(visible))
                    changed = true;
                var seen = tokens.Where(t => sees.Contains(t.Id)).ToDictionary(t => t.Id, t => (t.X, t.Y));
                var present = tokens.Where(t => NpcMaySee(t, scene.Document)).Select(t => t.Id).ToHashSet();
                // An NPC looks only when asked: a token it saw at its last look and doesn't now was last
                // seen then, not now (so a record it sees is timed with each look)
                var seenAt = row.LastSeen.Where(r => r.Visible).ToDictionary(r => r.TokenId, r => r.GameTime);
                if (MapVision.UpdateLastSeen(row.LastSeen, seen, present, visible, gameTime))
                    changed = true;
                foreach (var record in row.LastSeen)
                {
                    if (!record.Visible && seenAt.TryGetValue(record.TokenId, out var at))
                        record.GameTime = at;
                    else if (record.Visible && record.GameTime != gameTime)
                    {
                        record.GameTime = gameTime;
                        changed = true;
                    }
                }
                if (changed)
                {
                    row.IsNpc = true;
                    row.Columns = mask.Columns;
                    row.Rows = mask.Rows;
                    row.CellSize = mask.CellSize;
                    row.Mask = mask.ToBytes();
                    await _explorationDal.SaveExplorationAsync(row);
                }
            });
            // Which token carries each light (an object's own, a character's carried ones), so the agent isn't told
            // of its own torch, nor of one a token it sees carries
            var carriers = new Dictionary<string, Guid>();
            foreach (var t in tokens)
                foreach (var l in MapLightField.TokenLights(scene.Document, t))
                    carriers[l.Id] = t.Id;
            var sight = new SceneNpcSight(eye, row.LastSeen.Select(Copy).ToList(), key, entry.GeometryKey!)
            {
                LightSources = entry.Light!.Lights.Where(l => eye.SeesLightSource(entry.Light, l.Light))
                    .Select(l => new SceneSeenLight(l.Light.Position, carriers.TryGetValue(l.Light.Id, out var carrier) ? carrier : null)).ToList()
            };
            entry.NpcSight[characterId] = sight;
            return sight;
        }
        catch
        {
            // Computed again next time
            entry.NpcSight.Remove(characterId);
            throw;
        }
        finally
        {
            entry.Lock.Release();
        }
    }

    /// <summary>
    /// What character <paramref name="characterId"/> sees on <paramref name="scene"/> now, for the rules
    /// (design/BATTLE_MAP.md "Light in the rules (stage 16)"): a party member's own eye (<see cref="GetAsync"/>, never
    /// the party's Shared vision: each character attacks, defends and notices with its own sight, Questions #4) or an
    /// NPC's (read-only: its agent's last look when the state is the same, else worked out without recording anything,
    /// so only its agent's looks, <see cref="GetNpcSightAsync"/>, change what it remembers), with the scene's light and walls. Null when
    /// it has no token there. Don't call it inside a unit of work.
    /// </summary>
    public async Task<SceneRulesSight?> GetRulesSightAsync(SceneDto scene, IReadOnlyList<SceneTokenDto> tokens, long gameTime, int characterId)
    {
        var token = tokens.FirstOrDefault(t => t.Kind == SceneTokenKind.Character && t.CharacterId == characterId);
        if (token == null)
            return null;
        SceneEye? eye;
        if (IsPartyToken(token))
            eye = (await GetAsync(scene, tokens, gameTime)).Eyes.GetValueOrDefault(characterId);
        else if (!IsNpcToken(token))
            return null;
        else
            eye = null;
        var entry = _cache.For(scene.Id);
        await entry.Lock.WaitAsync();
        try
        {
            EnsureGeometry(entry, scene, tokens);
            // An NPC's look for the rules is read-only (review round 2): its agent's last look when nothing changed
            // since, else worked out here without recording anything, so a GM's screen or a defense never changes
            // what the NPC remembers (only its agent's looks do, GetNpcSightAsync)
            if (eye == null)
            {
                var key = NpcLookKey(scene, tokens, gameTime, token);
                if (entry.NpcSight.TryGetValue(characterId, out var cached) && cached.StateKey == key)
                    eye = cached.Eye;
                else
                {
                    var mps = MapWallMapping.MetersPerSquare(scene.Document);
                    var center = new MapPoint(token.X * mps, token.Y * mps);
                    var same = cached != null && cached.Eye.TokenId == token.Id && cached.GeometryKey == entry.GeometryKey
                        && cached.Eye.Center.DistanceTo(center) <= MapGeometry.Epsilon;
                    eye = Look(entry, scene.Document, tokens, token, characterId,
                        same ? cached!.Eye.Sight : null, same ? cached!.Eye.PiercingSight : null, t => NpcMaySee(t, scene.Document), null);
                }
            }
            return new SceneRulesSight(eye, token, entry.Light!, entry.Walls, entry.RealWalls, MapWallMapping.MetersPerSquare(scene.Document));
        }
        finally
        {
            entry.Lock.Release();
        }
    }

    private static SceneLastSeenDto Copy(SceneLastSeenDto r) => new()
    {
        TokenId = r.TokenId, X = r.X, Y = r.Y, GameTime = r.GameTime, Visible = r.Visible, SpotHidden = r.SpotHidden
    };

    // The state an NPC's look is for: the scene's, the game time and its own far sight where it changes what is seen
    private static string NpcLookKey(SceneDto scene, IReadOnlyList<SceneTokenDto> tokens, long gameTime, SceneTokenDto token) =>
        StateKey(scene, tokens) + "|" + gameTime.ToString(CultureInfo.InvariantCulture) + "|" + MapSenses.Of(token).SightKey(VisibilityOf(scene));

    /// <summary>An NPC's token (stage 10: NPCs see when their agent asks).</summary>
    public static bool IsNpcToken(SceneTokenDto token) =>
        token.Kind == SceneTokenKind.Character && token.CharacterId != null && token.Character is { IsNpc: true };

    /// <summary>
    /// The tokens an NPC may see: every character token whose character is still there (NPCs hidden
    /// from players too: they are in the fiction, only not shown to the players) and objects that
    /// aren't hidden (a hidden object is the GM's).
    /// </summary>
    public static bool NpcMaySee(SceneTokenDto token) => token.Kind switch
    {
        SceneTokenKind.Character => token.Character != null,
        _ => !token.Hidden
    };

    /// <summary>
    /// Whether an NPC may see a token on a scene with document <paramref name="doc"/>:
    /// <see cref="NpcMaySee(SceneTokenDto)"/>, and an object's layer is in play and not a GM layer
    /// (stage 6, <see cref="MapLayers.ObjectShownToPlayers"/>: a hidden layer is out of play for everybody).
    /// </summary>
    public static bool NpcMaySee(SceneTokenDto token, MapDocumentDto doc) =>
        NpcMaySee(token) && (token.Kind != SceneTokenKind.Object || MapLayers.ObjectShownToPlayers(doc, token.LayerId));

    // The scene's walls, magical darkness, light field, cell grid and lit cells, kept until the document
    // or a token that lights or darkens changes
    private static void EnsureGeometry(SceneVisionCache.Entry entry, SceneDto scene, IReadOnlyList<SceneTokenDto> tokens)
    {
        var doc = scene.Document;
        // The lights tokens carry (stage 6: a torch on the floor) are part of the light field, and the
        // darkness characters give off (stage 15) part of the walls
        var geometryKey = GeometryKey(scene) + LitTokensKey(doc, tokens) + DarkTokensKey(tokens);
        if (entry.GeometryKey == geometryKey && entry.Light != null && entry.Shape != null)
            return;
        var mps = MapWallMapping.MetersPerSquare(doc);
        entry.RealWalls = MapWallMapping.ToGeometry(doc);
        entry.Darkness = MapDarkness.Zones(doc, tokens);
        entry.Walls = entry.Darkness.Count == 0 ? entry.RealWalls : entry.RealWalls.Concat(MapDarkness.EdgeWalls(entry.Darkness)).ToList();
        // Rocky 2026-12-07: no fixed sight cap; the scene's visibility (null: clear) limits by the light
        entry.Visibility = VisibilityOf(scene);
        entry.Range = MapVision.SightRangeMeters(doc, entry.Visibility);
        entry.Light = MapLightField.For(doc, entry.Walls, tokens, entry.Darkness, entry.Visibility);
        entry.Shape = FogMask.For(doc.Grid.WidthSquares, doc.Grid.HeightSquares);
        entry.DarkCells = MapDarkness.Cells(entry.Darkness, entry.Shape, mps);
        entry.LitCells = entry.Light.LitCells(entry.Shape, mps, entry.DarkCells);
        // Dim is seen less far than Bright only through a visibility: only then is it worked out
        entry.BrightCells = entry.Visibility != null ? entry.Light.BrightCells(entry.Shape, mps, entry.DarkCells) : null;
        entry.Sight = [];
        entry.PiercingSight = [];
        entry.FarSight = [];
        entry.GeometryKey = geometryKey;
    }

    // What one token's character sees from where it stands, with its senses (stage 15): its sight
    // polygon (given when cached), the cells it sees, and the tokens it sees or senses of those
    // `maySee` lets it (players: those players may see; an NPC: every character)
    private static SceneEye Look(SceneVisionCache.Entry entry, MapDocumentDto doc, IReadOnlyList<SceneTokenDto> tokens,
        SceneTokenDto token, int characterId, IReadOnlyList<MapPoint>? polygon, IReadOnlyList<MapPoint>? piercingPolygon,
        Func<SceneTokenDto, bool> maySee, FogMask? onTheWay)
    {
        var mps = MapWallMapping.MetersPerSquare(doc);
        var center = new MapPoint(token.X * mps, token.Y * mps);
        var senses = MapSenses.Of(token);
        polygon ??= MapVision.SightPolygon(center, entry.Walls, entry.Range);
        // Senses that see into magical darkness look through its edges (only when there is some)
        var pierces = senses.PiercesDarkness && entry.Darkness.Count > 0;
        if (pierces)
            piercingPolygon ??= MapVision.SightPolygon(center, entry.RealWalls, entry.Range);
        else
            piercingPolygon = null;
        // Far sight: through a visibility, each cone that reaches farther or gathers light has its own polygon
        var cones = FarSightCones(entry, doc, token, center, senses, polygon);
        var range = cones.Count == 0 ? entry.Range : MapVision.SightRangeMeters(doc, senses.FarthestVisibility(entry.Visibility));
        // Walls out of sight range can't hide anything in it
        var near = entry.Walls.Where(w => MapGeometry.DistanceToSegment(center, w.A, w.B) <= range).ToList();
        var realNear = pierces ? entry.RealWalls.Where(w => MapGeometry.DistanceToSegment(center, w.A, w.B) <= entry.Range).ToList() : null;
        var visible = entry.Shape!.Empty();
        var seesLit = entry.Shape.Empty();
        var seesBySense = senses.AnyDarkvisionMeters > 0 ? entry.Shape.Empty() : null;
        MapVision.FillVisible(visible, seesLit, center, polygon, mps, entry.LitCells, senses, entry.DarkCells, piercingPolygon, seesBySense,
            entry.BrightCells, entry.Visibility);
        // In the cones: lit cells as far as the visibility reaches there, with light gathering, by the same merged view
        // of overlapping cones as MapVision.See (never darkvision's: a far sight doesn't extend it)
        if (cones.Count > 0)
            MapVision.FillFarSight(visible, seesLit, center, cones.Select(c => c.Polygon), mps, entry.LitCells, senses, entry.BrightCells, entry.Visibility!.Value);
        var sees = new HashSet<Guid>();
        var sensed = new HashSet<Guid>();
        foreach (var t in tokens)
        {
            if (t.Id == token.Id || !maySee(t))
                continue;
            var sighting = MapVision.See(center, MapQueries.Footprint(t, mps), near, entry.Light!, senses, MapTargetTraits.Of(t), realNear);
            if (sighting == MapSighting.Unseen)
                continue;
            sees.Add(t.Id);
            if (sighting == MapSighting.Sensed)
                sensed.Add(t.Id);
        }
        return new SceneEye(characterId, token.Id, center, polygon, visible, sees, onTheWay, seesLit, sensed, senses, piercingPolygon, seesBySense, cones);
    }

    // A far-sighted token's cones where they change what it sees (design/BATTLE_MAP.md "Far sight"): only
    // through a scene's visibility (in clear air sight has no cap: a far sight changes only noticing), each
    // that reaches farther than the visibility or gathers light, cut from its whole sight polygon out to where
    // its visibility reaches (kept per position and reach, so turning only cuts again)
    private static IReadOnlyList<SceneFarSightCone> FarSightCones(SceneVisionCache.Entry entry, MapDocumentDto doc, SceneTokenDto token,
        MapPoint center, MapSenses senses, IReadOnlyList<MapPoint> sight)
    {
        if (!senses.HasFarSight || entry.Visibility is not { } v)
        {
            entry.FarSight.Remove(token.Id);
            return [];
        }
        var kept = entry.FarSight.GetValueOrDefault(token.Id);
        var used = new List<(double X, double Y, double Range, IReadOnlyList<MapPoint> Polygon)>();
        var cones = new List<SceneFarSightCone>();
        foreach (var far in senses.FarSight.Where(f => f.ChangesSightInFog))
        {
            var visibility = far.Visibility(v);
            var range = MapVision.SightRangeMeters(doc, visibility);
            // Reaching no farther than its ordinary sight (light gathering only, or the map's edge): that polygon
            var full = range <= entry.Range + MapGeometry.Epsilon
                ? sight
                : kept?.FirstOrDefault(k => k.X == token.X && k.Y == token.Y && k.Range == range).Polygon
                    ?? MapVision.SightPolygon(center, entry.Walls, range);
            if (range > entry.Range + MapGeometry.Epsilon)
                used.Add((token.X, token.Y, range, full));
            var polygon = MapGeometry.Cone(center, full, entry.Walls, WallSense.Sight, range, far.DirectionDegrees, far.AngleDegrees);
            cones.Add(new SceneFarSightCone(far, polygon, visibility));
        }
        // Only what this look used is kept
        if (used.Count == 0)
            entry.FarSight.Remove(token.Id);
        else
            entry.FarSight[token.Id] = used;
        return cones;
    }

    private static SceneVision Compute(SceneVisionCache.Entry entry, SceneDto scene, IReadOnlyList<SceneTokenDto> tokens, string key, SceneFinds finds)
    {
        var shared = scene.VisionMode == SceneVisionMode.Shared;
        var doc = scene.Document;
        var mps = MapWallMapping.MetersPerSquare(doc);
        EnsureGeometry(entry, scene, tokens);
        var light = entry.Light!;
        var shape = entry.Shape!;

        var sight = new Dictionary<(Guid, double, double), IReadOnlyList<MapPoint>>();
        var piercingSight = new Dictionary<(Guid, double, double), IReadOnlyList<MapPoint>>();
        var eyes = new Dictionary<int, SceneEye>();
        foreach (var token in tokens.Where(IsPartyToken))
        {
            var center = new MapPoint(token.X * mps, token.Y * mps);
            var sightKey = (token.Id, token.X, token.Y);
            entry.Sight.TryGetValue(sightKey, out var polygon);
            entry.PiercingSight.TryGetValue(sightKey, out var piercing);
            // Where it came from since the last state computed: what it saw on the way counts as explored
            FogMask? onTheWay = null;
            if (entry.Current?.Eyes.TryGetValue(token.CharacterId!.Value, out var before) == true
                && before.TokenId == token.Id && before.Center.DistanceTo(center) > MapGeometry.Epsilon)
                onTheWay = SeenOnTheWay(entry, before.Center, center, mps, MapSenses.Of(token));
            // Stage 22: and the hidden tokens its character knows of from a search (the party's with Shared vision)
            var found = finds.Known([token.CharacterId!.Value], shared, SceneFindKind.Token);
            var eye = Look(entry, doc, tokens, token, token.CharacterId!.Value, polygon, piercing,
                t => SceneView.PlayersSee(t, doc) || found.Contains(t.Id) && MapSearch.HiddenInPlay(t, doc), onTheWay);
            sight[sightKey] = eye.Sight;
            if (eye.PiercingSight != null)
                piercingSight[sightKey] = eye.PiercingSight;
            eyes[token.CharacterId!.Value] = eye;
        }
        entry.Sight = sight;
        entry.PiercingSight = piercingSight;
        // Far sight's polygons only for tokens still on the scene (each look replaces its token's)
        var onScene = tokens.Select(t => t.Id).ToHashSet();
        foreach (var gone in entry.FarSight.Keys.Where(id => !onScene.Contains(id)).ToList())
            entry.FarSight.Remove(gone);
        return new SceneVision(scene.Id, key, mps, shape, light, entry.LitCells, eyes, []) { Finds = finds };
    }

    // The cells seen from points along the straight line from `from` to `to` (meters), up to the first
    // wall that stops movement (a player's move is checked that way; a GM's move through a wall
    // explores only up to it), the ends left out (they are seen anyway), with the mover's senses
    private static FogMask? SeenOnTheWay(SceneVisionCache.Entry entry, MapPoint from, MapPoint to, double mps, MapSenses senses)
    {
        var path = MapGeometry.PathBlocked([from, to], entry.Walls);
        var length = path.ReachableMeters;
        var count = Math.Min(PathSamples, (int)Math.Ceiling(length / (PathSampleSquares * mps)) - 1);
        if (count <= 0)
            return null;
        var mask = entry.Shape!.Empty();
        var direction = (to - from).Normalized();
        var pierces = senses.PiercesDarkness && entry.Darkness.Count > 0;
        for (var i = 1; i <= count; i++)
        {
            var point = from + direction * (length * i / (count + 1));
            MapVision.FillVisible(mask, null, point, MapVision.SightPolygon(point, entry.Walls, entry.Range), mps, entry.LitCells, senses, entry.DarkCells,
                pierces ? MapVision.SightPolygon(point, entry.RealWalls, entry.Range) : null, null, entry.BrightCells, entry.Visibility);
        }
        return mask;
    }

    /// <summary>A scene's visibility in meters (Rocky 2026-12-07); null when clear.</summary>
    public static double? VisibilityOf(SceneDto scene) => scene.VisibilityMeters is { } v && v > 0 ? v : null;

    /// <summary>A player character's token (its sight is computed with every view; an NPC's only when its agent asks, <see cref="GetNpcSightAsync"/>).</summary>
    public static bool IsPartyToken(SceneTokenDto token) =>
        token.Kind == SceneTokenKind.Character && token.CharacterId != null && token.Character is { IsNpc: false };

    // What the walls, doors and lights are: the document's version (the editor) and its last change
    // (a door's state is set in place without moving the version), and the scene's visibility (its own column)
    private static string GeometryKey(SceneDto scene) =>
        string.Create(CultureInfo.InvariantCulture, $"{scene.Id}|{scene.Version}|{scene.UpdatedAt.Ticks}|V{scene.VisibilityMeters:R}");

    // The lights tokens give (stage 6: a torch on the floor; stage 14: a character's carried lights),
    // where they are and where they point (stage 12: a cone aimed by the token's rotation; stage 14:
    // by its facing): moving or turning one, or a character's light going on or off, relights the scene
    private static string LitTokensKey(MapDocumentDto doc, IReadOnlyList<SceneTokenDto> tokens)
    {
        var key = new StringBuilder();
        foreach (var t in tokens.OrderBy(t => t.Id))
        {
            foreach (var l in MapLightField.TokenLights(doc, t))
                key.Append(CultureInfo.InvariantCulture,
                    $"|L{l.Id},{l.Position.X:R},{l.Position.Y:R},{l.BrightRadius:R},{l.DimRadius:R},{l.Color},{l.AngleDegrees:R},{l.RotationDegrees:R},{l.Flicker}");
        }
        return key.ToString();
    }

    // The darkness characters give off (stage 15), where they stand: moving one, or a darkness effect
    // starting or ending, changes the walls sight stops at
    private static string DarkTokensKey(IReadOnlyList<SceneTokenDto> tokens)
    {
        var key = new StringBuilder();
        foreach (var t in tokens.OrderBy(t => t.Id))
        {
            if (MapDarkness.TokenRadius(t) is { } meters)
                key.Append(CultureInfo.InvariantCulture, $"|D{t.Id:N},{t.X:R},{t.Y:R},{meters:R}");
        }
        return key.ToString();
    }

    // The geometry and every token that counts for sight: where it is, whether players see it, whether
    // it's a party member, and (stage 15) whether it is invisible or warm and its character's senses
    private static string StateKey(SceneDto scene, IReadOnlyList<SceneTokenDto> tokens)
    {
        // The lights tokens carry too (stage 6): a torch's radius changed where it stands relights
        var key = new StringBuilder(GeometryKey(scene)).Append(LitTokensKey(scene.Document, tokens)).Append(DarkTokensKey(tokens));
        // A far sight's cone (and its direction) only where it changes what is seen (design/BATTLE_MAP.md "Far sight"),
        // and only a party member's: an NPC's far sight is in its own look's key (GetNpcSightAsync)
        var visibility = VisibilityOf(scene);
        foreach (var t in tokens.OrderBy(t => t.Id))
            key.Append(CultureInfo.InvariantCulture,
                $"|{t.Id:N},{t.X:R},{t.Y:R},{MapTokenSize.Meters(t):R},{(SceneView.PlayersSee(t, scene.Document) ? 1 : 0)},{(IsPartyToken(t) ? t.CharacterId : 0)},{MapTargetTraits.Of(t).Key},{(IsPartyToken(t) ? MapSenses.Of(t).SightKey(visibility) : MapSenses.Of(t).Key)}");
        return key.ToString();
    }
}
