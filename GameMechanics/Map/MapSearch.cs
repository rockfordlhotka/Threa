using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Messaging;
using GameMechanics.Security;
using Microsoft.Extensions.Logging;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

// Noticing hidden things (design/BATTLE_MAP.md "Decisions on #293", Noticing (gap 6); "Built (stage 22)"; Rocky
// 2026-12-08): a secret door, a trap region and a token the GM hides can have a notice TV; Search is an action, one
// Awareness check compared against each hidden thing with a notice TV within 4 m and in the searcher's sight; what a
// character finds is shown to its player (and the party with Shared vision), kept per scene (SceneFinds).

/// <summary>
/// What the characters on a scene found by searching (design/BATTLE_MAP.md "Built (stage 22)"): who knows of what.
/// With Shared vision a find is the party's (every player sees it); per character only the finder's player's.
/// </summary>
public sealed class SceneFinds
{
    private SceneFinds(IReadOnlyList<SceneFindDto> all)
    {
        All = all;
    }

    /// <summary>Nothing found.</summary>
    public static SceneFinds None { get; } = new([]);

    /// <summary>The finds as stored.</summary>
    public static SceneFinds Of(IEnumerable<SceneFindDto> finds) => new(finds.ToList());

    public IReadOnlyList<SceneFindDto> All { get; }

    /// <summary>
    /// The things of <paramref name="kind"/> known through <paramref name="characterIds"/>: with Shared vision
    /// (<paramref name="shared"/>) every find on the scene (finds are only ever the party's), else only theirs.
    /// </summary>
    public HashSet<Guid> Known(IEnumerable<int> characterIds, bool shared, SceneFindKind kind)
    {
        var ids = shared ? null : characterIds.ToHashSet();
        return All.Where(f => f.Kind == kind && (ids == null || ids.Contains(f.CharacterId))).Select(f => f.ThingId).ToHashSet();
    }

    /// <summary>
    /// The hidden tokens on a scene a viewer's side found (stage 22): <paramref name="characterIds"/>' finds (with
    /// Shared vision, the party's) of tokens that are hidden things in play now (<see cref="MapSearch.HiddenInPlay"/>;
    /// one the GM has since revealed is simply shown to everyone). Players are shown these as any other token: the one
    /// rule for <see cref="SceneView"/>, image access (<see cref="Security.AccessChecks.CanReadMapImageAsync"/>) and
    /// <see cref="MapQueries"/> (<see cref="SceneView.ShownTo"/>).
    /// </summary>
    public HashSet<Guid> FoundTokens(IEnumerable<int> characterIds, bool shared, IEnumerable<SceneTokenDto> tokens, MapDocumentDto doc)
    {
        var found = Known(characterIds, shared, SceneFindKind.Token);
        if (found.Count > 0)
            found.IntersectWith(tokens.Where(t => MapSearch.HiddenInPlay(t, doc)).Select(t => t.Id));
        return found;
    }

    /// <summary>
    /// Forgets every character's finds on scene <paramref name="sceneId"/> of a thing the GM has hidden again there
    /// (stage 22): an NPC hidden from players again (each of its tokens), an object token hidden again, a door made
    /// secret again. Nothing found stays found once the GM hides it anew; a search must find it again. Only that
    /// scene's: scenes made from one library map share wall and region ids, and a door made secret on one leaves the
    /// others' finds alone. The scene's cached finds are read again once the unit of work commits (<see cref="Changed"/>).
    /// </summary>
    public static async Task ForgetAsync(ISceneExplorationDal explorationDal, IUnitOfWork unitOfWork, SceneVisionCache? visionCache,
        int sceneId, SceneFindKind kind, IEnumerable<Guid> thingIds)
    {
        await explorationDal.DeleteFindsOfAsync(sceneId, kind, thingIds);
        Changed(unitOfWork, visionCache, sceneId);
    }

    /// <summary>
    /// <see cref="ForgetAsync"/> for NPC <paramref name="characterId"/> hidden from players again: the finds of each
    /// of its tokens on table <paramref name="tableId"/>'s scenes (<see cref="GamePlay.NpcVisibilitySetter"/>, the GM
    /// table's batch hide).
    /// </summary>
    public static async Task ForgetCharacterAsync(ISceneDal sceneDal, ISceneExplorationDal explorationDal, IUnitOfWork unitOfWork,
        SceneVisionCache? visionCache, Guid tableId, int characterId)
    {
        foreach (var scene in await sceneDal.GetScenesByTableAsync(tableId))
        {
            var tokens = (await sceneDal.GetTokensAsync(scene.Id)).Where(t => t.CharacterId == characterId).Select(t => t.Id).ToList();
            if (tokens.Count > 0)
                await ForgetAsync(explorationDal, unitOfWork, visionCache, scene.Id, SceneFindKind.Token, tokens);
        }
    }

    /// <summary>
    /// Finds on scene <paramref name="sceneId"/> were added or forgotten: the scene's cached finds
    /// (<see cref="SceneVisionCache.FindsChanged"/>) are read again once <paramref name="unitOfWork"/>'s unit commits
    /// (at once outside one).
    /// </summary>
    public static void Changed(IUnitOfWork unitOfWork, SceneVisionCache? visionCache, int sceneId)
    {
        if (visionCache != null)
            unitOfWork.AfterCommit(() => visionCache.FindsChanged(sceneId));
    }

    /// <summary>Whether anything was found on the scene.</summary>
    public bool Any => All.Count > 0;

    // Part of the scene's vision state: the found tokens (a party eye sees the hidden tokens it knows of) and whose
    // sight they follow. Found doors and regions aren't: they change only what a player's view adds, not what is seen
    internal string KeyFor(SceneVisionMode mode)
    {
        var tokens = All.Where(f => f.Kind == SceneFindKind.Token).OrderBy(f => f.CharacterId).ThenBy(f => f.ThingId).ToList();
        return tokens.Count == 0
            ? string.Empty
            : string.Concat(tokens.Select(f => string.Create(CultureInfo.InvariantCulture, $"|F{f.CharacterId},{f.ThingId:N}")))
              + $"|M{(int)mode}";
    }
}

/// <summary>A hidden thing a search can find, as worked out from where the searcher stands.</summary>
/// <param name="Kind">A secret door, a trap region or a hidden token.</param>
/// <param name="Id">The wall's, region's or token's id.</param>
/// <param name="Name">What the GM calls it ("Secret door at (5, 3)", the region's name, the token's name).</param>
/// <param name="Found">What a player is told they found ("a secret door", "a trap", the token's name).</param>
/// <param name="NoticeTV">The TV the search must reach.</param>
/// <param name="Light">The light's (and range's) AS modifier for noticing it, as stage 16 applies it (none: 0).</param>
/// <param name="Meters">How far it is from the searcher's token's edge.</param>
public sealed record SearchCandidate(SceneFindKind Kind, Guid Id, string Name, string Found, int NoticeTV, LightModifier Light, double Meters);

/// <summary>One hidden thing compared with the search's roll: its AV (the roll's total + its light modifier) and whether that reached its TV.</summary>
public sealed record SearchCheck(SearchCandidate Thing, int AV, bool Found);

/// <summary>
/// What a search came to (<see cref="MapSearch.SearchAsync"/>): refused (<see cref="Refusal"/>, nothing paid), or made:
/// the roll, each hidden thing compared, the player's line (<see cref="Message"/>) and the GM's (<see cref="GmLine"/>).
/// </summary>
public sealed record SearchOutcome(string? Refusal, string? Message, string? GmLine, ActionRoll? Roll, IReadOnlyList<SearchCheck> Checks,
    string? ConcentrationNote)
{
    public static SearchOutcome Refused(string refusal) => new(refusal, null, null, null, [], null);

    /// <summary>The search was made (paid and rolled).</summary>
    public bool Made => Refusal == null;

    /// <summary>What it found.</summary>
    public IEnumerable<SearchCandidate> Found => Checks.Where(c => c.Found).Select(c => c.Thing);
}

/// <summary>
/// Search (design/BATTLE_MAP.md "Built (stage 22)"; Rocky 2026-12-08): an action paid through <see cref="CombatService"/>
/// (1 AP + 1 FAT or 2 AP, ending concentration; in or out of combat, as a skill check is paid), ONE noticing check
/// with the standard Awareness skill as its tile checks it (<see cref="StandardSkills.Awareness"/>), compared against
/// each hidden thing with a notice TV within <see cref="GameRules.SearchMeters"/> of the searcher's token and in its
/// sight (<see cref="Candidates"/>), each with the light and range modifiers stage 16 applies to noticing. What it
/// finds is recorded for the searcher (<see cref="ISceneExplorationDal.AddFindsAsync"/>) and shown to its player (the
/// party with Shared vision); the table's log says what was found, the GM gets a GM-only line with every comparison.
/// Player characters only: NPCs are the GM's and know what's hidden (the NPC agent has no search).
/// </summary>
public sealed class MapSearch
{
    public const string NoMap = "Searching looks for hidden things on the battle map: there is no map up at this table.";
    public const string NotAtTable = "That character isn't at this table.";
    public const string NpcsDontSearch = "NPCs don't search: they are the GM's, who knows what is hidden.";

    /// <summary>How far apart the points of a trap region looked at are, in meters.</summary>
    private const double RegionSampleMeters = 0.25;

    /// <summary>How far apart the points along a secret door looked at are, in meters (and its point nearest the searcher).</summary>
    private const double DoorSampleMeters = 0.25;

    private readonly ITableDal _tableDal;
    private readonly ISceneDal _sceneDal;
    private readonly ISceneExplorationDal _explorationDal;
    private readonly SceneVisibility _visibility;
    private readonly IDataPortal<CharacterEdit> _characterPortal;
    private readonly CombatService _combat;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ApplicationContext _applicationContext;
    private readonly ICharacterDal _characters;
    private readonly IActivityLogService? _activityLog;
    private readonly IMapUpdateService? _updates;
    private readonly ITimeEventPublisher? _publisher;
    private readonly ILogger<MapSearch>? _logger;

    public MapSearch(ITableDal tableDal, ISceneDal sceneDal, ISceneExplorationDal explorationDal, SceneVisibility visibility,
        IDataPortal<CharacterEdit> characterPortal, CombatService combat, IUnitOfWork unitOfWork, ApplicationContext applicationContext,
        ICharacterDal characters, IActivityLogService? activityLog = null, IMapUpdateService? updates = null,
        ITimeEventPublisher? publisher = null, ILogger<MapSearch>? logger = null)
    {
        _tableDal = tableDal;
        _sceneDal = sceneDal;
        _explorationDal = explorationDal;
        _visibility = visibility;
        _characterPortal = characterPortal;
        _combat = combat;
        _unitOfWork = unitOfWork;
        _applicationContext = applicationContext;
        _characters = characters;
        _activityLog = activityLog;
        _updates = updates;
        _publisher = publisher;
        _logger = logger;
    }

    /// <summary>
    /// Whether table <paramref name="tableId"/> has a battle map up (a search has something to look at; the Search
    /// tile shows only then). False for a caller who isn't one of the table's members, or a table that's gone.
    /// </summary>
    public async Task<bool> MapUpAsync(Guid tableId)
    {
        if (!await AccessChecks.IsTableMemberAsync(_applicationContext, tableId))
            return false;
        try
        {
            return (await _tableDal.GetTableAsync(tableId)).ActiveSceneId != null;
        }
        catch (NotFoundException)
        {
            return false;
        }
    }

    /// <summary>A notice TV as the GM may set it: null stays null (only the GM reveals it), else kept within bounds.</summary>
    public static int? CleanNoticeTV(int? noticeTV) =>
        noticeTV is { } tv ? Math.Clamp(tv, GameRules.MinNoticeTV, GameRules.MaxNoticeTV) : null;

    /// <summary>
    /// Whether <paramref name="token"/> is a hidden thing in play a search could find on a scene with
    /// <paramref name="doc"/>: an NPC hidden from players, or a hidden object on a layer in play players may be shown
    /// (not a GM layer: a GM layer's objects are only ever the GM's). Not whether it has a notice TV.
    /// </summary>
    public static bool HiddenInPlay(SceneTokenDto token, MapDocumentDto doc) => token.Kind switch
    {
        SceneTokenKind.Character => token.Character is { IsNpc: true, VisibleToPlayers: false },
        _ => token.Hidden && MapLayers.ObjectShownToPlayers(doc, token.LayerId)
    };

    /// <summary>
    /// The hidden things a search from <paramref name="sight"/>'s token could find on <paramref name="scene"/>: each with
    /// a notice TV, not already known to the searcher (<paramref name="known"/>), within <see cref="GameRules.SearchMeters"/>
    /// of the searcher's token's edge and in its sight (a point of it inside the searcher's sight polygon: for a trap
    /// region any part of it within reach), with the light on that spot as the searcher sees it and the noticing range
    /// modifier (<see cref="LightRules.ForCheck"/> with the Awareness skill's sight setting <paramref name="awarenessSight"/>).
    /// Secret doors on a layer out of play or a GM layer, regions on a layer out of play, and tokens players may already
    /// see aren't hidden things. Pure.
    /// </summary>
    public static IReadOnlyList<SearchCandidate> Candidates(SceneDto scene, IReadOnlyList<SceneTokenDto> tokens, SceneRulesSight sight,
        SkillSight awarenessSight, Func<SceneFindKind, Guid, bool> known)
    {
        var doc = scene.Document;
        var mps = MapWallMapping.MetersPerSquare(doc);
        var searcher = MapQueries.Footprint(sight.Token, mps);
        var center = sight.Eye.Center;
        var radius = searcher.Radius;
        var reach = GameRules.SearchMeters + radius + MapGeometry.Epsilon;
        var view = new MapPolygon(sight.Eye.Sight);
        var piercing = sight.Eye.PiercingSight is { } p ? new MapPolygon(p) : null;
        bool InSight(MapPoint point) => view.Contains(point) || piercing?.Contains(point) == true;
        var found = new List<SearchCandidate>();

        // Secret doors: a point along it, just off it on the searcher's side
        foreach (var wall in MapLayers.WallsInPlay(doc).Where(w => w.Door == MapDoorKind.Secret && w.NoticeTV != null))
        {
            if (known(SceneFindKind.Door, wall.Id) || !MapLayers.DoorShownToPlayers(doc, wall.LayerId))
                continue;
            var g = MapWallMapping.ToGeometry(wall, mps);
            if (MapGeometry.DistanceToSegment(center, g.A, g.B) > reach)
                continue;
            var along = g.B - g.A;
            var normal = new MapPoint(-along.Y, along.X);
            normal = normal.Length < 1e-9 ? new MapPoint(0, 0) : normal * (1 / normal.Length);
            MapPoint? spot = null;
            // Every DoorSampleMeters along it and its point nearest the searcher, kept off its very ends (where it
            // meets the next wall), each nudged 5 cm toward the searcher's side
            var length = along.Length;
            var lengthSquared = length * length;
            var nearest = lengthSquared < 1e-12 ? 0.5 : Math.Clamp(MapPoint.Dot(center - g.A, along) / lengthSquared, 0, 1);
            var steps = Math.Max(1, (int)Math.Ceiling(length / DoorSampleMeters));
            var edge = length < 1e-9 ? 0.5 : Math.Min(0.5, 0.02 / length);
            foreach (var raw in Enumerable.Range(0, steps + 1).Select(i => (double)i / steps).Append(nearest))
            {
                var t = Math.Clamp(raw, edge, 1 - edge);
                var on = g.A + along * t;
                var off = on + normal * (MapPoint.Dot(normal, center - on) >= 0 ? 0.05 : -0.05);
                if (off.DistanceTo(center) <= reach && InSight(off) && (spot == null || off.DistanceTo(center) < spot.Value.DistanceTo(center)))
                    spot = off;
            }
            if (spot is { } at)
            {
                var middle = g.A + along * 0.5;
                found.Add(AtSpot(SceneFindKind.Door, wall.Id,
                    $"Secret door at ({MapMovement.M(middle.X / mps)}, {MapMovement.M(middle.Y / mps)})", "a secret door", wall.NoticeTV!.Value, at));
            }
        }

        // Trap regions: any part of it within reach and in sight (the points of a grid over the reach, and its middle)
        foreach (var region in MapLayers.RegionsInPlay(doc).Where(r => r.NoticeTV != null))
        {
            if (known(SceneFindKind.Region, region.Id) || MapMovement.Shape(region, mps) is not { } shape || !shape.Overlaps(center, reach))
                continue;
            MapPoint? spot = null;
            void Try(MapPoint point)
            {
                if (point.DistanceTo(center) <= reach && shape.Contains(point) && InSight(point)
                    && (spot == null || point.DistanceTo(center) < spot.Value.DistanceTo(center)))
                    spot = point;
            }
            Try(center);
            var (mx, my) = RegionTriggers.Middle(region);
            Try(new MapPoint(mx * mps, my * mps));
            for (var x = center.X - reach; x <= center.X + reach; x += RegionSampleMeters)
                for (var y = center.Y - reach; y <= center.Y + reach; y += RegionSampleMeters)
                    Try(new MapPoint(x, y));
            if (spot is { } at)
                found.Add(AtSpot(SceneFindKind.Region, region.Id, region.Name is { Length: > 0 } name ? name : "A region", "a trap",
                    region.NoticeTV!.Value, at));
        }

        // Hidden tokens: a point of the footprint in sight; the light on it as the searcher sees it
        foreach (var token in tokens.Where(t => t.NoticeTV != null && t.Id != sight.Token.Id && HiddenInPlay(t, doc)))
        {
            if (known(SceneFindKind.Token, token.Id))
                continue;
            var footprint = MapQueries.Footprint(token, mps);
            var meters = MapGeometry.Distance(searcher, footprint);
            if (meters > GameRules.SearchMeters + MapGeometry.Epsilon)
                continue;
            var points = new List<MapPoint> { footprint.Center };
            for (var i = 0; i < 8; i++)
                points.Add(footprint.Center + MapPoint.FromDegrees(i * 45, footprint.Radius * 0.9));
            if (!points.Any(InSight))
                continue;
            var name = token.Character is { Name.Length: > 0 } c ? c.Name : token.Name is { Length: > 0 } n ? n : "Something hidden";
            var light = Noticing(awarenessSight, sight, sight.LightOn(token), name, sight.NoticingModifier(token), meters);
            found.Add(new SearchCandidate(SceneFindKind.Token, token.Id, name, name, token.NoticeTV!.Value, light, meters));
        }
        return found;

        SearchCandidate AtSpot(SceneFindKind kind, Guid id, string name, string what, int tv, MapPoint at)
        {
            var meters = Math.Max(0, at.DistanceTo(center) - radius);
            var level = sight.Eye.Senses.PerceivedToward(sight.Light.LevelAt(at), center, at, sight.Light.InDarkness(at));
            var range = MapNoticing.RangeModifier(meters, false, sight.Eye.MagnificationToward(sight.Token, at));
            return new SearchCandidate(kind, id, name, what, tv, Noticing(awarenessSight, sight, LightRules.Seen(level), name, range, meters), meters);
        }
    }

    // The noticing modifier stage 16 applies (LightRules.ForCheck): the light on what is noticed as the searcher sees it,
    // and the range modifier toward it
    private static LightModifier Noticing(SkillSight awarenessSight, SceneRulesSight sight, MapSeenLight on, string name, int range, double meters) =>
        LightRules.ForCheck(awarenessSight, new MapCheckLight
        {
            Known = true,
            AtActor = sight.LightAt(sight.Token),
            ActorSeesIn = sight.SeesIn,
            Target = on,
            TargetName = name,
            NoticingRange = range,
            TargetMeters = meters
        }, carriesLight: false).Modifier;

    /// <summary>
    /// <paramref name="characterId"/> searches on <paramref name="tableId"/>'s map, paying <paramref name="cost"/>: as its
    /// player or the table's GM. Refused (nothing paid) when the table has no map up, the character has no token on it or
    /// is an NPC, or it can't act or pay (<see cref="CombatService.SearchRefusal"/>). Otherwise, in one unit of work on the
    /// character as stored, it pays, ends concentration, rolls once and compares the roll with each hidden thing
    /// (<see cref="Candidates"/>), saves, and records what it found; then the table's log and the GM's line, and the map
    /// views fetch their view again when something was found.
    /// </summary>
    /// <exception cref="Csla.Security.SecurityException">The caller may not act for the character.</exception>
    public async Task<SearchOutcome> SearchAsync(Guid tableId, int characterId, ActionCost cost)
    {
        if (!await AccessChecks.CanAccessCharacterAsync(_applicationContext, characterId, write: true))
            throw new Csla.Security.SecurityException("You can't search for that character.");
        GameTable table;
        try
        {
            table = await _tableDal.GetTableAsync(tableId);
        }
        catch (NotFoundException)
        {
            // The table is gone: the character isn't at it
            return SearchOutcome.Refused(NotAtTable);
        }
        if (!(await _tableDal.GetTableCharactersAsync(tableId)).Any(tc => tc.CharacterId == characterId))
            return SearchOutcome.Refused(NotAtTable);
        if (table.ActiveSceneId is not { } sceneId)
            return SearchOutcome.Refused(NoMap);
        SceneDto scene;
        try
        {
            scene = await _sceneDal.GetSceneAsync(sceneId);
        }
        catch (NotFoundException)
        {
            return SearchOutcome.Refused(NoMap);
        }
        var tokens = await _sceneDal.GetTokensAsync(scene.Id);
        // Suppressed lights and vision are out (design/POWERS.md "Built (stage 11)"; review finding 3):
        // what the searcher sees reads them with the tokens
        await SceneTokenSuppression.ApplyAsync(tokens, table, _characters);
        if (tokens.FirstOrDefault(t => t.Kind == SceneTokenKind.Character && t.CharacterId == characterId) is not { } token)
            return SearchOutcome.Refused(WallMessages.NoTokenOnMap);
        if (!SceneVisibility.IsPartyToken(token))
            return SearchOutcome.Refused(NpcsDontSearch);

        // What the searcher sees (its own eye) and already knows of, read before the paying unit of work
        var now = CharacterChronicle.TableTime(table);
        var vision = await _visibility.GetAsync(scene, tokens, now);
        if (await _visibility.GetRulesSightAsync(scene, tokens, now, characterId) is not { } sight)
            return SearchOutcome.Refused(WallMessages.NoTokenOnMap);
        var shared = scene.VisionMode == SceneVisionMode.Shared;
        var known = new Dictionary<SceneFindKind, HashSet<Guid>>();
        foreach (var kind in Enum.GetValues<SceneFindKind>())
            known[kind] = vision.Finds.Known([characterId], shared, kind);

        string name = token.Character?.Name ?? token.Name;
        var outcome = await _unitOfWork.RunAsync(async () =>
        {
            var character = await _characterPortal.FetchAsync(characterId);
            name = character.Name;
            if (CombatService.SearchRefusal(character, cost) is { } refusal)
                return SearchOutcome.Refused(refusal);
            var awareness = StandardSkills.Awareness(character);
            var candidates = Candidates(scene, tokens, sight, awareness.Sight, (kind, id) => known[kind].Contains(id));
            var search = _combat.Search(character, awareness, cost);
            _ = await character.SaveAsync();
            var checks = candidates.Select(c =>
            {
                var av = search.Roll.Total + c.Light.Value;
                return new SearchCheck(c, av, av >= c.NoticeTV);
            }).ToList();
            await _explorationDal.AddFindsAsync(checks.Where(c => c.Found).Select(c => new SceneFindDto
            {
                SceneId = scene.Id,
                CharacterId = characterId,
                Kind = c.Thing.Kind,
                ThingId = c.Thing.Id,
                GameTime = now
            }));
            if (checks.Any(c => c.Found))
                _visibility.FindsChanged(scene.Id);
            return new SearchOutcome(null, PlayerLine(character.Name, checks), GmLine(character.Name, search, checks), search.Roll, checks,
                search.ConcentrationNote);
        });
        if (!outcome.Made)
            return outcome;

        if (outcome.ConcentrationNote != null)
            Log(tableId, outcome.ConcentrationNote, name, gmOnly: false);
        Log(tableId, outcome.Message!, name, gmOnly: false);
        Log(tableId, outcome.GmLine!, name, gmOnly: true);
        if (outcome.Found.Any())
            SceneCommand.Publish(_updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.VisionChanged, SceneId = scene.Id });
        await PublishCharacterAsync(tableId, characterId);
        return outcome;
    }

    /// <summary>"Alia searches and finds a secret door and a trap." or "Alia searches and finds nothing." (what players read).</summary>
    public static string PlayerLine(string name, IReadOnlyList<SearchCheck> checks)
    {
        var found = checks.Where(c => c.Found).Select(c => c.Thing.Found).ToList();
        return found.Count == 0
            ? $"{name} searches and finds nothing."
            : $"{name} searches and finds {Join(found)}.";
    }

    /// <summary>
    /// The GM's line: the roll, and each hidden thing within reach with its TV, its AV (with the light's modifier) and
    /// whether it was found: "Alia searches: Awareness AS 9 + 4dF+ (+1) = 10; Secret door at (5, 3) TV 10: AV 10,
    /// found; Pit TV 12: AV 8 (-2 AS (dim light on Pit)), missed."
    /// </summary>
    public static string GmLine(string name, SearchRoll search, IReadOnlyList<SearchCheck> checks)
    {
        var r = search.Roll;
        var roll = $"{name} searches: {search.SkillName} AS {r.AbilityScore} + 4dF+ ({(r.Roll >= 0 ? "+" : "")}{r.Roll}) = {r.Total}";
        if (checks.Count == 0)
            return $"{roll}; nothing hidden with a notice TV within {GameRules.SearchMeters.ToString(CultureInfo.InvariantCulture)} m in sight.";
        return roll + "; " + string.Join("; ", checks.Select(c =>
            $"{c.Thing.Name} TV {c.Thing.NoticeTV}: AV {c.AV}" +
            (c.Thing.Light is { Value: not 0 } light ? $" ({light.Describe("AS")})" : "") +
            (c.Found ? ", found" : ", missed"))) + ".";
    }

    private static string Join(IReadOnlyList<string> items) => items.Count switch
    {
        1 => items[0],
        2 => $"{items[0]} and {items[1]}",
        _ => string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1]
    };

    private void Log(Guid tableId, string message, string source, bool gmOnly) =>
        _activityLog?.Publish(new ActivityLogMessage
        {
            TableId = tableId,
            Message = message,
            Source = source,
            Category = ActivityCategory.Action,
            GmOnly = gmOnly
        });

    // The searcher's AP and FAT changed: the table's screens reload it (the Play page's owner reloads its own)
    private async Task PublishCharacterAsync(Guid tableId, int characterId)
    {
        if (_publisher == null)
            return;
        try
        {
            if (!_publisher.IsConnected)
                await _publisher.ConnectAsync();
            await _publisher.PublishCharacterUpdateAsync(new CharacterUpdateMessage
            {
                CharacterId = characterId,
                UpdateType = CharacterUpdateType.General,
                CampaignId = tableId.ToString(),
                Description = "Searched"
            });
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Publishing the update of character {CharacterId} after a search failed", characterId);
        }
    }
}

/// <summary>
/// The table's game master sets the notice TV of a token on one of the table's scenes (design/BATTLE_MAP.md "Built
/// (stage 22)"): while players don't see it (an NPC hidden from players, a hidden object), a player character's Search
/// with an Awareness AV of at least this finds it; null: only the GM reveals it. Kept within
/// <see cref="GameRules.MinNoticeTV"/> and <see cref="GameRules.MaxNoticeTV"/>. The GM's map views redraw
/// (<see cref="MapUpdateKind.TokensChanged"/>).
/// </summary>
[Serializable]
public class TokenNoticeSetter : CommandBase<TokenNoticeSetter>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(TokenNoticeSetter), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    public static readonly PropertyInfo<int?> NoticeTVProperty = RegisterProperty<int?>(nameof(NoticeTV));
    /// <summary>The token's notice TV afterwards (null: none).</summary>
    public int? NoticeTV
    {
        get => ReadProperty(NoticeTVProperty);
        private set => LoadProperty(NoticeTVProperty, value);
    }

    [Execute]
    private async Task ExecuteAsync(Guid tableId, Guid tokenId, int? noticeTV,
        [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork, [Inject(AllowNull = true)] IMapUpdateService? updates)
    {
        var stored = MapSearch.CleanNoticeTV(noticeTV);
        var sceneId = await unitOfWork.RunAsync(async () =>
        {
            var token = await sceneDal.GetTokenAsync(tokenId) ?? throw new InvalidOperationException(SceneMessages.TokenGone);
            SceneDto scene;
            try
            {
                scene = await sceneDal.GetSceneAsync(token.SceneId);
            }
            catch (NotFoundException)
            {
                throw new InvalidOperationException(SceneMessages.TokenGone);
            }
            if (scene.TableId != tableId)
                throw new InvalidOperationException(SceneMessages.TokenGone);
            await sceneDal.SetTokenNoticeTVAsync(token.Id, stored);
            return scene.Id;
        });
        NoticeTV = stored;
        SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.TokensChanged, SceneId = sceneId });
    }
}
