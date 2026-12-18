using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Security;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// What a table's active scene says about one character attacking another (design/BATTLE_MAP.md
/// "Using positions in the rules"): the distance between their tokens' edges, its range value,
/// line of sight and the cover the map suggests. <see cref="Known"/> is false when the table has no
/// active scene or either character has no token on it: then everything behaves as it did without a
/// map. The map states facts; what they mean for an attack is <see cref="MapTargeting"/>'s.
/// </summary>
public sealed record MapTargetFacts
{
    /// <summary>No active scene, or a token missing: the map says nothing.</summary>
    public static MapTargetFacts Unknown { get; } = new();

    /// <summary>Whether the map knows where both are.</summary>
    public bool Known { get; init; }

    /// <summary>
    /// Whether the attacker's side sees the target now (stage 5: its character, or with Shared vision
    /// the party; <see cref="SceneVisibility"/>). False only for a caller who doesn't see everything,
    /// and then the facts say nothing else (<see cref="Unseen"/>).
    /// </summary>
    public bool CanSee { get; init; } = true;

    /// <summary>A target the attacker's side doesn't see: no distance, no cover, no line of sight.</summary>
    public static MapTargetFacts Unseen(bool attackerMoving) => new()
    {
        Known = true,
        CanSee = false,
        HasLineOfSight = false,
        Exposure = 0,
        AttackerMoving = attackerMoving,
        TargetLight = MapSeenLight.Unseen
    };

    /// <summary>
    /// The light on the target as the attacker sees it, for the rules (stage 16, <see cref="SceneRulesSight.LightOn"/>):
    /// the attacker's own sight and senses (not the party's Shared vision); only sensed within 1.5 m in the dark is
    /// <see cref="MapSeenLight.Unseen"/>. Bright when the map can't tell (no eye for the attacker).
    /// </summary>
    public MapSeenLight TargetLight { get; init; } = MapSeenLight.Bright;

    /// <summary>The light at the attacker's token as it is (stage 16); null when unknown.</summary>
    public LightLevel? AttackerLightLevel { get; init; }

    /// <summary>The light at the target's token as it is (stage 16); null when unknown or not seen.</summary>
    public LightLevel? TargetLightLevel { get; init; }

    /// <summary>Whether the attacker can't see the target for the rules (<see cref="LightRules.IsUnseen"/>).</summary>
    public bool TargetUnseen => Known && LightRules.IsUnseen(TargetLight);

    /// <summary>Meters between the tokens' edges (with elevation); 0 when they touch.</summary>
    public double Meters { get; init; }

    /// <summary>The distance as a range value: √meters rounded up (<see cref="MapRange.RangeValue"/>).</summary>
    public int RangeValue { get; init; }

    /// <summary>Whether any part of the target can be seen from the attacker's middle.</summary>
    public bool HasLineOfSight { get; init; } = true;

    /// <summary>The share of the target the attacker sees (0 to 1, <see cref="MapGeometry.Exposure"/>).</summary>
    public double Exposure { get; init; } = 1;

    /// <summary>
    /// The cover the map suggests for the target (<see cref="MapCover.Suggest"/>; Full is no line of sight): the walls',
    /// raised to ½ cover by anyone <see cref="InTheWay"/> (stage 18, <see cref="MapCover.WithPeople"/>).
    /// </summary>
    public CoverType SuggestedCover { get; init; }

    /// <summary>
    /// The people in the line of fire (stage 18, <see cref="MapCover.PeopleInTheWay"/>), nearest the attacker first;
    /// each named only when the attacker's side may know who it is; only people who count
    /// (<see cref="MapCover.CountsInTheWay"/>: never an NPC the GM hid, whoever asks, unless the attacker's side found it by
    /// searching, stage 22). Empty: nobody (or the map doesn't
    /// know).
    /// </summary>
    public IReadOnlyList<MapPersonInTheWay> InTheWay { get; init; } = [];

    /// <summary>The walls' cover alone, before the people in the way (stage 18; <see cref="SuggestedCover"/> without
    /// <see cref="WithPeople"/>).</summary>
    public CoverType WallCover { get; init; }

    /// <summary>These facts with <paramref name="people"/> in the line of fire (stage 18): ½ cover at least when anyone
    /// is in the way, unless the walls give more (they don't add).</summary>
    public MapTargetFacts WithPeople(IReadOnlyList<MapPersonInTheWay> people) => this with
    {
        InTheWay = people,
        WallCover = SuggestedCover,
        SuggestedCover = MapCover.WithPeople(SuggestedCover, people.Count > 0)
    };

    /// <summary>"(Bram in the way)" when the suggested ½ cover is the people's: the walls alone give less (stage 18);
    /// empty otherwise.</summary>
    public string CoverNote => Known && CanSee && SuggestedCover == MapCover.PersonCover && WallCover < MapCover.PersonCover
                               && MapCover.InTheWayText(InTheWay) is { Length: > 0 } text
        ? $"({text})"
        : string.Empty;

    /// <summary>
    /// Whether the target is within <paramref name="reach"/> (a range value: a melee weapon's, 1 unarmed and for a
    /// medical action; stage 17, <see cref="MeleeReach.InReach"/>): by distance only, edge to edge. False when the map
    /// doesn't know or the attacker's side doesn't see it.
    /// </summary>
    public bool InReach(int reach = GameRules.MeleeReach) => Known && CanSee && MeleeReach.InReach(Meters, reach);

    /// <summary>The attacker's token has moved this round (in combat; stage 8): "moving" is filled in
    /// on the attack (<see cref="TargetingAttackerData.WithMap"/>).</summary>
    public bool AttackerMoving { get; init; }

    /// <summary>The target's token has moved this round (in combat; stage 8): "moving" is filled in
    /// on the defense (<see cref="MapTargeting.DefenderMoving"/>).</summary>
    public bool TargetMoving { get; init; }

    /// <summary>
    /// Whether the attacker's side saw the target, only sensed it (within 1.5 m in the dark) or neither: the attacker's
    /// own eye (stage 16's rules sight, <see cref="SceneRulesSight.SightingOf"/>), or for a player character with Shared
    /// vision the party's too, as building allows a target the party sees (the best of them; Seen when the map can't
    /// tell). Stage 19: a target the side saw or sensed when the facts were taken and neither sees nor senses at
    /// resolution is out of sight (<see cref="MapResolution"/>).
    /// </summary>
    public MapSighting TargetSighting { get; init; } = MapSighting.Seen;

    // Stage 19: where the tokens were when these facts were taken (meters, and the meters each had moved this round), so
    // the exchange can tell at resolution whether either moved since (MapResolution.MovedSince). Internal: the server's
    // own record, never something a page or an agent is given; null when the token wasn't read (unknown, unseen)
    internal MapTokenPlace? AttackerPlace { get; init; }
    internal MapTokenPlace? TargetPlace { get; init; }

    /// <summary>How the target's token stands (stage 21): crouching or prone fills in the defense's +2 TV against a ranged
    /// attack (<see cref="MapTargeting.DefenderCrouching"/>, <see cref="MapTargeting.DefenderProne"/>).</summary>
    public TokenPosture TargetPosture { get; init; }

    /// <summary>"12.5 m (Range 4), in sight, half cover", for screens and agents; empty when unknown.</summary>
    public string Describe()
    {
        if (!Known)
            return string.Empty;
        if (!CanSee)
            return "can't see it";
        var text = $"{Meters.ToString("0.#", CultureInfo.InvariantCulture)} m (Range {RangeValue})";
        if (!HasLineOfSight)
            return text + ", no line of sight";
        text += SuggestedCover switch
        {
            CoverType.Half => CoverNote.Length > 0 ? $", half cover {CoverNote}" : ", half cover",
            CoverType.ThreeQuarters => ", three-quarters cover",
            _ => TargetUnseen ? "" : ", in sight"
        };
        // Stage 16: the light on it as the attacker sees it
        text += TargetLight switch
        {
            MapSeenLight.Dim => ", dim light",
            MapSeenLight.Dark or MapSeenLight.Unseen => ", can't see it (only sensed in the dark)",
            _ => ""
        };
        return text;
    }
}

/// <summary>
/// What firing blind at a spot finds (stage 16, <see cref="MapQueries.PlanBlindAttackAsync"/>): the character whose
/// token holds the spot (null: nothing is there, the shot misses), the facts from the attacker to the spot, or why
/// the map refuses the shot.
/// </summary>
public sealed record MapBlindSpot
{
    /// <summary>Whether the map could place the shot (false with a <see cref="Refusal"/>).</summary>
    public bool Known { get; init; }

    /// <summary>Why the shot can't be made there (no map, off the map, a wall in the way); null when it can.</summary>
    public string? Refusal { get; init; }

    /// <summary>The character whose token's footprint holds the spot; null when nothing is there.</summary>
    public int? TargetCharacterId { get; init; }

    /// <summary>
    /// That character's name, for the exchange (its defender's side and the GM): a screen of a caller who doesn't see
    /// everything shows it only once the exchange tells the attacker what it hit.
    /// </summary>
    public string? TargetName { get; init; }

    /// <summary>The facts from the attacker to the spot (<see cref="MapTargetFacts.TargetLight"/> Unseen).</summary>
    public MapTargetFacts Facts { get; init; } = MapTargetFacts.Unknown;
}

/// <summary>
/// Who a power's area catches (<see cref="MapQueries.PlanAreaAsync"/>, design/POWERS.md "Built (stage 6)"), or why it
/// can't be placed.
/// </summary>
public sealed record MapAreaPlan
{
    /// <summary>Whether there is a map with a token for the caster (false: the caster names the targets).</summary>
    public bool Known { get; init; }

    /// <summary>Why the area can't be placed there (a wall, out of range, off the map); null when it can.</summary>
    public string? Refusal { get; init; }

    /// <summary>The characters it catches that the caller may know of, in the order the template lists them.</summary>
    public IReadOnlyList<MapAreaTarget> Targets { get; init; } = [];

    /// <summary>The characters it covers that the caller isn't shown (an NPC the GM hid): for a GM-only line only.</summary>
    public IReadOnlyList<MapAreaTarget> Hidden { get; init; } = [];

    /// <summary>
    /// Whether the area catches its own caster (a circle over them; Rocky 2026-12-15: warn, don't prevent). The caster is
    /// then one of <see cref="Targets"/>.
    /// </summary>
    public bool CatchesCaster { get; init; }

    /// <summary>Whether the area was aimed at the caster's own token (its middle is there).</summary>
    public bool AimedAtCaster { get; init; }

    /// <summary>The area as placed (squares), for its map effect.</summary>
    public MapTemplate? Template { get; init; }

    /// <summary>The scene's grid, meters per square.</summary>
    public double MetersPerSquare { get; init; }
}

/// <summary>A character an area catches.</summary>
public sealed record MapAreaTarget(int CharacterId, string Name);

/// <summary>
/// The map facts of a table's active scene, for building and checking attacks
/// (<see cref="AttackOptions.WithMap"/>), for NPC agents and the Play page's map. Reads the scene as
/// stored; changes nothing.
/// </summary>
/// <remarks>
/// Who may ask (as <see cref="SceneView"/> is read): the table's members only
/// (<see cref="AccessChecks.IsTableMemberAsync"/>: its GM, an administrator, a player with a
/// character there, its NPC agent); anyone else is refused. A caller who doesn't see every token (a
/// player) gets <see cref="MapTargetFacts.Unknown"/> for a pair where either token is one players
/// aren't shown (<see cref="SceneView.PlayersSee"/>: a hidden NPC), so no position leaks through a
/// distance; a hidden token the attacker's side found by searching (stage 22) is shown to it, as the view shows
/// it (<see cref="SceneView.ShownTo"/>), with full facts.
/// </remarks>
public sealed class MapQueries
{
    private readonly ITableDal _tableDal;
    private readonly ISceneDal _sceneDal;
    private readonly ICharacterDal _characters;
    private readonly ApplicationContext _applicationContext;
    private readonly SceneVisibility _visibility;

    public MapQueries(ITableDal tableDal, ISceneDal sceneDal, ICharacterDal characters, ApplicationContext applicationContext,
        SceneVisibility visibility)
    {
        _tableDal = tableDal;
        _sceneDal = sceneDal;
        _characters = characters;
        _applicationContext = applicationContext;
        _visibility = visibility;
    }

    /// <summary>The facts for <paramref name="attackerId"/> attacking <paramref name="targetId"/>
    /// at the table, or <see cref="MapTargetFacts.Unknown"/>. <paramref name="asUser"/>: the caller the
    /// read is made for instead of the ambient one (a full-round cast's completion reading the map in the
    /// time system's own flow and unit of work, with the rights the cast started with; design/POWERS.md
    /// "Built (stage 10c)").</summary>
    /// <exception cref="Csla.Security.SecurityException">The caller isn't one of the table's members.</exception>
    public async Task<MapTargetFacts> GetFactsAsync(Guid tableId, int attackerId, int targetId, IPrincipal? asUser = null) =>
        (await GetFactsAsync(tableId, attackerId, [targetId], asUser))[targetId];

    /// <summary>The facts for each of <paramref name="targetIds"/> (every one is in the result;
    /// unknown where the map can't tell, or the caller may not know). <paramref name="asUser"/>: the caller
    /// the read is made for instead of the ambient one (a full-round cast's completion reading the map in the
    /// time system's own flow and unit of work, with the rights the cast started with).</summary>
    /// <exception cref="Csla.Security.SecurityException">The caller isn't one of the table's members.</exception>
    public async Task<IReadOnlyDictionary<int, MapTargetFacts>> GetFactsAsync(Guid tableId, int attackerId, IEnumerable<int> targetIds, IPrincipal? asUser = null)
    {
        if (!await AccessChecks.IsTableMemberAsync(_applicationContext, tableId, asUser))
            throw new Csla.Security.SecurityException("Only the table's members can read its map.");
        // The table's GM (or an administrator) and its NPC agent see every token; a player only what
        // players are shown (SeesAllAsync: and a cast's completion principal reading with the staff
        // rights the cast started with)
        return await FactsAsync(tableId, attackerId, targetIds, await SeesAllAsync(tableId, asUser));
    }

    /// <summary>
    /// Stage 19 (Rocky 2026-12-08, "Map facts at resolution"): the facts for <paramref name="attackerId"/> attacking
    /// <paramref name="targetId"/> on the table's active scene as it stands now, read when the exchange resolves
    /// (<see cref="MapResolutionCheck"/>). The server's own reading (no caller is asked; nothing here goes to a page as
    /// it is): every token counts as a GM's facts do, so the result can't depend on who locked in last; the people in
    /// the way are still named only as the attacker's side may know them, and never an NPC the GM hid
    /// (<see cref="MapCover.CountsInTheWay"/>). <see cref="MapTargetFacts.Unknown"/> without a map or either token.
    /// </summary>
    internal async Task<MapTargetFacts> GetFactsAtResolutionAsync(Guid tableId, int attackerId, int targetId) =>
        (await FactsAsync(tableId, attackerId, [targetId], seesAll: true))[targetId];

    // GetFactsAsync's work, once the caller is checked: `seesAll` gives every token's facts (the GM, the agent, the
    // server at resolution); else only tokens players are shown that the attacker's side sees now
    private async Task<IReadOnlyDictionary<int, MapTargetFacts>> FactsAsync(Guid tableId, int attackerId, IEnumerable<int> targetIds,
        bool seesAll)
    {
        var ids = targetIds.Distinct().ToList();
        var result = ids.ToDictionary(id => id, _ => MapTargetFacts.Unknown);
        var scene = await LoadActiveSceneAsync(tableId);
        if (scene?.TokenOf(attackerId) is not { } attacker || !seesAll && !SceneView.PlayersSee(attacker, scene.Scene.Document))
            return result;
        var from = scene.Footprint(attacker);
        var gameTime = CharacterChronicle.TableTime(scene.Table);
        // Stage 5: a caller who doesn't see everything learns about a target only while the attacker's
        // character (or, with Shared vision, the party) sees it now: SceneView's vision, shared
        var seen = seesAll ? null : await SideSeesAsync(scene, attackerId);
        // Stage 22: hidden tokens the attacker's side found by searching are shown to it, as SceneView shows them;
        // whoever asks, so the line of fire (stage 18) counts a found hidden NPC the same for the GM and the player
        var found = await FoundByAsync(scene, attackerId);
        // Stage 16: the light on each target as the attacker itself sees it (its own eye and senses)
        var rules = await _visibility.GetRulesSightAsync(scene.Scene, scene.Tokens, gameTime, attackerId);
        // Stage 18: who may be named in the line of fire (worked out once, when someone is in the way)
        Func<SceneTokenDto, bool>? named = null;
        // Stage 19: the party's sight with Shared vision (worked out once, when the attacker's own eye doesn't see a target)
        Func<Guid, MapSighting>? partySighting = null;
        bool partyRead = false;
        foreach (var id in ids)
        {
            if (id != attackerId && scene.TokenOf(id) is { } target && (seesAll || SceneView.ShownTo(target, scene.Scene.Document, found)))
            {
                if (seen != null && !seen.Contains(target.Id))
                {
                    result[id] = MapTargetFacts.Unseen(MapMovement.IsMoving(attacker.MovedThisRound)) with
                    {
                        AttackerLightLevel = rules?.LightAt(attacker),
                        AttackerPlace = Place(attacker, scene.MetersPerSquare)
                    };
                    continue;
                }
                var to = scene.Footprint(target);
                // Stage 18: people in the line of fire, seen or not (they are in the way either way); never an NPC the GM
                // hid, whoever asks (MapCover.CountsInTheWay: only the GM's line on a miss, read at resolution, has them),
                // unless the attacker's side found it by searching (stage 22: shown to it, so in the way and named as any other)
                var people = MapCover.PeopleInTheWay(scene.Tokens, attacker, target, scene.MetersPerSquare, scene.Walls, _ => false,
                    Counts(scene, found));
                if (people.Count > 0)
                {
                    named ??= await NamedInTheWayAsync(scene, attacker, seen, rules, found);
                    people = Named(scene, people, named);
                }
                // Stage 19: whether the attacker's side saw or sensed it, as building allows a target: the attacker's own
                // eye, or with Shared vision the party's (SideSeesAsync's rule), whichever sees it best
                var sighting = rules?.SightingOf(target) ?? MapSighting.Seen;
                if (sighting != MapSighting.Seen)
                {
                    if (!partyRead)
                    {
                        partySighting = await PartySightingAsync(scene, attacker);
                        partyRead = true;
                    }
                    if (partySighting?.Invoke(target.Id) is { } party && party > sighting)
                        sighting = party;
                }
                // A token moved this round only in combat (round end and combat's end clear it)
                result[id] = Facts(from, to, scene.Walls).WithPeople(people) with
                {
                    AttackerMoving = MapMovement.IsMoving(attacker.MovedThisRound),
                    TargetMoving = MapMovement.IsMoving(target.MovedThisRound),
                    TargetPosture = target.Posture,
                    TargetLight = rules?.LightOn(target) ?? MapSeenLight.Bright,
                    AttackerLightLevel = rules?.LightAt(attacker),
                    TargetLightLevel = rules?.LightAt(target),
                    // Stage 19: where both stood and whether the attacker's side saw or sensed it, to compare at resolution
                    TargetSighting = sighting,
                    AttackerPlace = Place(attacker, scene.MetersPerSquare),
                    TargetPlace = Place(target, scene.MetersPerSquare)
                };
            }
        }
        return result;
    }

    /// <summary>
    /// Whether <paramref name="defenderId"/> doesn't see <paramref name="attackerId"/> now, for the rules (stage 16,
    /// GAME_RULES_SPECIFICATION.md "Unseen Targets and Attackers": passive defense only; default #4: the defender
    /// defends as its own sight allows): the map facts from the defender's side. False when the map can't tell.
    /// </summary>
    /// <exception cref="Csla.Security.SecurityException">The caller isn't one of the table's members.</exception>
    /// <remarks>
    /// Worked out from every token, whoever asks: an attacker players aren't shown (an NPC the GM hid) is tested by
    /// the defender's own sight too, so a player can't dodge what it doesn't see because the facts it may read say
    /// nothing. Only a yes or no about the defender's own sight reaches the caller.
    /// </remarks>
    public async Task<bool> AttackerUnseenAsync(Guid tableId, int defenderId, int attackerId)
    {
        if (!await AccessChecks.IsTableMemberAsync(_applicationContext, tableId))
            throw new Csla.Security.SecurityException("Only the table's members can read its map.");
        var scene = await LoadActiveSceneAsync(tableId);
        if (scene?.TokenOf(defenderId) == null || scene.TokenOf(attackerId) is not { } attacker)
            return false;
        var rules = await _visibility.GetRulesSightAsync(scene.Scene, scene.Tokens, CharacterChronicle.TableTime(scene.Table), defenderId);
        return rules != null && LightRules.IsUnseen(rules.LightOn(attacker));
    }

    /// <summary>
    /// What the map says about the light for a skill check by <paramref name="characterId"/> (stage 16): the light at
    /// its token (as it is, and as it sees in it) and, with <paramref name="targetId"/> (what it notices), the light
    /// on that character's token as it sees it and the noticing range modifier toward it (<see cref="MapNoticing"/>,
    /// only for a target it sees). <see cref="MapCheckLight.Unknown"/> without a map or a token; a caller who
    /// doesn't see every token learns nothing of a target players aren't shown or the character's side doesn't
    /// see now (it is <see cref="MapSeenLight.Unseen"/>, no distance).
    /// </summary>
    /// <exception cref="Csla.Security.SecurityException">The caller isn't one of the table's members.</exception>
    public async Task<MapCheckLight> GetCheckLightAsync(Guid tableId, int characterId, int? targetId = null, string? targetName = null)
    {
        if (!await AccessChecks.IsTableMemberAsync(_applicationContext, tableId))
            throw new Csla.Security.SecurityException("Only the table's members can read its map.");
        var seesAll = await SeesAllAsync(tableId);
        var scene = await LoadActiveSceneAsync(tableId);
        if (scene?.TokenOf(characterId) is not { } token || !seesAll && !SceneView.PlayersSee(token, scene.Scene.Document))
            return MapCheckLight.Unknown;
        var rules = await _visibility.GetRulesSightAsync(scene.Scene, scene.Tokens, CharacterChronicle.TableTime(scene.Table), characterId);
        if (rules == null)
            return MapCheckLight.Unknown;
        var light = new MapCheckLight { Known = true, AtActor = rules.LightAt(token), ActorSeesIn = rules.SeesIn };
        if (targetId is not { } id || id == characterId)
            return light;
        light = light with { TargetName = targetName };
        if (scene.TokenOf(id) is not { } target
            || !seesAll && !SceneView.ShownTo(target, scene.Scene.Document, await FoundByAsync(scene, characterId)))
            return light with { Target = MapSeenLight.Unseen };
        var on = rules.LightOn(target);
        if (LightRules.IsUnseen(on))
            return light with { Target = on };
        return light with
        {
            Target = on,
            NoticingRange = rules.NoticingModifier(target),
            TargetMeters = MapGeometry.Distance(scene.Footprint(token), scene.Footprint(target))
        };
    }

    /// <summary>
    /// Where <paramref name="attackerId"/>'s side last saw <paramref name="targetId"/>'s token on the table's active
    /// scene (its last-seen marker, stage 5: the character's own, or with Shared vision the party's; an NPC's own
    /// record), in squares; null when there is no marker (it is seen now, or was never seen) or no map. What firing
    /// blind aims at by default (stage 16).
    /// </summary>
    /// <exception cref="Csla.Security.SecurityException">The caller isn't one of the table's members.</exception>
    public async Task<MapPoint?> LastSeenSpotAsync(Guid tableId, int attackerId, int targetId)
    {
        if (!await AccessChecks.IsTableMemberAsync(_applicationContext, tableId))
            throw new Csla.Security.SecurityException("Only the table's members can read its map.");
        var seesAll = await SeesAllAsync(tableId);
        var scene = await LoadActiveSceneAsync(tableId);
        if (scene?.TokenOf(attackerId) is not { } attacker || scene.TokenOf(targetId) is not { } target)
            return null;
        // As GetFactsAsync: a caller who doesn't see everything learns nothing of a token players aren't shown
        if (!seesAll && (!SceneView.PlayersSee(attacker, scene.Scene.Document)
            || !SceneView.ShownTo(target, scene.Scene.Document, await FoundByAsync(scene, attackerId))))
            return null;
        var gameTime = CharacterChronicle.TableTime(scene.Table);
        IEnumerable<SceneLastSeenDto> records;
        if (SceneVisibility.IsNpcToken(attacker))
            records = (await _visibility.GetNpcSightAsync(scene.Scene, scene.Tokens, gameTime, attackerId))?.LastSeen ?? [];
        else
        {
            var vision = await _visibility.GetAsync(scene.Scene, scene.Tokens, gameTime);
            var through = scene.Scene.VisionMode == SceneVisionMode.Shared ? vision.Party : [attackerId];
            records = through.SelectMany(vision.LastSeenBy);
        }
        var marker = records.Where(r => r.TokenId == target.Id && !r.Visible).OrderByDescending(r => r.GameTime).FirstOrDefault();
        return marker == null ? null : new MapPoint(marker.X, marker.Y);
    }

    /// <summary>
    /// Firing blind (stage 16; GAME_RULES_SPECIFICATION.md "Unseen Targets and Attackers"): what an attack by
    /// <paramref name="attackerId"/> at <paramref name="spot"/> (squares, on the table's active scene) finds there:
    /// the character token whose footprint holds the spot (the nearest middle if several; null: the shot misses,
    /// and the GM decides what else it could hit), and the facts from the attacker to the spot (distance, range
    /// value, line of sight, melee reach: what the attacker knows; the cover is the target's own, for its
    /// defender). Refused without a map, off the map, or with no line of sight to the spot. Whoever is there is
    /// attacked whether the attacker's side may know of it or not (a hidden NPC too): it is a shot in the dark.
    /// Only a caller who sees every token (the table's GM, its NPC agent) is told who is there
    /// (<see cref="MapBlindSpot.TargetCharacterId"/>, <see cref="MapBlindSpot.TargetName"/>, the target's cover and
    /// moving): a player's screen fires through <see cref="BlindAttacks.FireAsync"/>, which finds the target itself,
    /// so a player can't probe a spot for hidden tokens.
    /// </summary>
    /// <exception cref="Csla.Security.SecurityException">The caller isn't one of the table's members.</exception>
    public async Task<MapBlindSpot> PlanBlindAttackAsync(Guid tableId, int attackerId, MapPoint spot) =>
        await PlanBlindAttackAsync(tableId, attackerId, spot, reveal: await SeesAllAsync(tableId));

    // PlanBlindAttackAsync, telling who is there only with `reveal` (BlindAttacks, which starts the exchange itself)
    internal async Task<MapBlindSpot> PlanBlindAttackAsync(Guid tableId, int attackerId, MapPoint spot, bool reveal)
    {
        if (!await AccessChecks.IsTableMemberAsync(_applicationContext, tableId))
            throw new Csla.Security.SecurityException("Only the table's members can read its map.");
        var scene = await LoadActiveSceneAsync(tableId);
        // As GetFactsAsync: a caller who doesn't see everything gets nothing from a token players aren't shown
        if (scene?.TokenOf(attackerId) is not { } attacker
            || !SceneView.PlayersSee(attacker, scene.Scene.Document) && !await SeesAllAsync(tableId))
            return new MapBlindSpot { Refusal = "There's no battle map up (or no token for the attacker): fire blind needs a spot on the map." };
        var grid = scene.Scene.Document.Grid;
        if (!double.IsFinite(spot.X) || !double.IsFinite(spot.Y) || spot.X < 0 || spot.Y < 0
            || spot.X > grid.WidthSquares || spot.Y > grid.HeightSquares)
            return new MapBlindSpot { Refusal = "That spot isn't on the map." };
        var from = scene.Footprint(attacker);
        var point = new MapPoint(spot.X * scene.MetersPerSquare, spot.Y * scene.MetersPerSquare);
        var at = new MapFootprint(point, BlindSpotSizeMeters, attacker.Elevation);
        var facts = Facts(from, at, scene.Walls) with
        {
            AttackerMoving = MapMovement.IsMoving(attacker.MovedThisRound),
            TargetLight = MapSeenLight.Unseen,
            SuggestedCover = CoverType.None
        };
        // Who is there is found first: a wall in the way is a refusal the GM can allow anyway, and then the shot
        // is still at whoever is there
        var wall = facts.HasLineOfSight ? null : "A wall is in the way of that spot: the shot can't reach it.";
        var target = scene.Tokens
            .Where(t => t.Kind == SceneTokenKind.Character && t.CharacterId is { } c && c != attackerId && t.Character != null)
            .Select(t => (Token: t, Footprint: scene.Footprint(t)))
            .Where(t => t.Footprint.Center.DistanceTo(point) <= t.Footprint.Radius + MapGeometry.Epsilon)
            .OrderBy(t => t.Footprint.Center.DistanceTo(point))
            .FirstOrDefault();
        if (!reveal)
            return new MapBlindSpot { Known = wall == null, Facts = facts, Refusal = wall };
        // Stage 18: the people in the line of fire toward whoever is there (or the spot), named only as the attacker's
        // side may know them; never an NPC the GM hid (the GM's notice of a shot that hits nothing reads everyone itself)
        var toward = target.Token != null ? target.Footprint : at;
        // (a hidden NPC the attacker's side found counts and may be named, stage 22)
        var found = await FoundByAsync(scene, attackerId);
        var people = MapCover.PeopleInTheWay(scene.Tokens, attacker, toward, target.Token?.CharacterId, scene.MetersPerSquare,
            scene.Walls, _ => false, Counts(scene, found));
        if (people.Count > 0)
            people = Named(scene, people, await NamedInTheWayAsync(scene, attacker, null, null, found));
        if (target.Token == null)
            return new MapBlindSpot { Known = wall == null, Facts = facts with { InTheWay = people }, Refusal = wall };
        // The defender's cover against the shot is its own (physical, people in the way too), suggested to its side
        var cover = Facts(from, target.Footprint, scene.Walls).WithPeople(people);
        return new MapBlindSpot
        {
            Known = wall == null,
            Refusal = wall,
            TargetCharacterId = target.Token.CharacterId,
            TargetName = target.Token.Character!.Name,
            Facts = facts with
            {
                SuggestedCover = cover.SuggestedCover,
                WallCover = cover.WallCover,
                InTheWay = people,
                TargetMoving = MapMovement.IsMoving(target.Token.MovedThisRound),
                TargetPosture = target.Token.Posture
            }
        };
    }

    /// <summary>
    /// Who a power's area catches (design/POWERS.md "Built (stage 6)"): the area placed by <paramref name="casterId"/> on the
    /// table's active scene, a circle of <paramref name="sizeMeters"/> radius whose middle is <paramref name="spot"/>
    /// (squares) or <paramref name="atCharacterId"/>'s token, within <paramref name="rangeValue"/> of the caster (0: within
    /// reach) and with a line of sight from it; or a cone or line from the caster, <paramref name="sizeMeters"/> long,
    /// pointing there. Caught: every character token (not the dead's; the caster's only by a circle, Rocky 2026-12-15:
    /// warned, not prevented, <see cref="MapAreaPlan.CatchesCaster"/>) whose footprint overlaps the shape (<see cref="MapTemplate.TokensIn{T}"/>) with a line from the area's middle (a cone's or line's: the caster)
    /// to it past the walls. A caller who doesn't see every token is given only the characters players are shown (or the
    /// caster's side found, stage 22) in <see cref="MapAreaPlan.Targets"/>; the others caught are in
    /// <see cref="MapAreaPlan.Hidden"/>, for a GM-only line. Not <see cref="MapAreaPlan.Known"/> without a map or a token
    /// for the caster (the caster names the targets then).
    /// </summary>
    /// <exception cref="Csla.Security.SecurityException">The caller isn't one of the table's members.</exception>
    public async Task<MapAreaPlan> PlanAreaAsync(Guid tableId, int casterId, MapTemplateKind kind, double sizeMeters,
        int rangeValue, MapPoint? spot, int? atCharacterId, IPrincipal? asUser = null)
    {
        if (!await AccessChecks.IsTableMemberAsync(_applicationContext, tableId, asUser))
            throw new Csla.Security.SecurityException("Only the table's members can read its map.");
        var seesAll = await SeesAllAsync(tableId, asUser);
        var scene = await LoadActiveSceneAsync(tableId);
        if (scene?.TokenOf(casterId) is not { } caster || !seesAll && !SceneView.PlayersSee(caster, scene.Scene.Document))
            return new MapAreaPlan();
        var doc = scene.Scene.Document;
        var mps = scene.MetersPerSquare;
        var found = seesAll ? NoneFound : await FoundByAsync(scene, casterId);
        MapAreaPlan Refused(string reason) => new() { Known = true, Refusal = reason, MetersPerSquare = mps };

        // A caller who doesn't see everything knows only of tokens shown to players that the caster's side sees now (its
        // own sight, or the party's with Shared vision); the caster's own token is always its own to know
        var seen = seesAll ? null : await SideSeesAsync(scene, casterId);
        bool Known(SceneTokenDto t) =>
            seesAll || t.CharacterId == casterId || SceneView.ShownTo(t, doc, found) && seen!.Contains(t.Id);

        // Where it is aimed: a character's token the caller knows of (so no refusal tells where an unseen one is), else a
        // spot on the map
        MapPoint aim;
        if (atCharacterId is { } atId)
        {
            if (scene.TokenOf(atId) is not { } at || !Known(at))
                return Refused("You can't see that character on the map: aim at a spot instead.");
            aim = new MapPoint(at.X, at.Y);
        }
        else if (spot is { } s)
        {
            var grid = doc.Grid;
            if (!double.IsFinite(s.X) || !double.IsFinite(s.Y) || s.X < 0 || s.Y < 0
                || s.X > grid.WidthSquares || s.Y > grid.HeightSquares)
                return Refused("That spot isn't on the map.");
            aim = s;
        }
        else
            return Refused("Pick where the area goes: a spot or a character.");

        var casterFootprint = scene.Footprint(caster);
        var size = Math.Max(0, sizeMeters);
        MapTemplate template;
        MapFootprint origin;
        if (kind == MapTemplateKind.Circle)
        {
            // The middle is a place, not a target: a line of sight from the caster, within range, no light needed
            origin = new MapFootprint(new MapPoint(aim.X * mps, aim.Y * mps), BlindSpotSizeMeters, caster.Elevation);
            var facts = Facts(casterFootprint, origin, scene.Walls);
            var meters = facts.Meters.ToString("0.#", CultureInfo.InvariantCulture);
            if (!facts.HasLineOfSight)
                return Refused("A wall is in the way of that spot: the area can't be placed there.");
            if (rangeValue <= 0 ? !MeleeReach.InReach(facts.Meters, GameRules.MeleeReach) : facts.RangeValue > rangeValue)
                return Refused(rangeValue <= 0
                    ? $"That spot is out of reach: {meters} m away; the area is placed by touch ({MeleeReach.Describe(GameRules.MeleeReach)})."
                    : $"That spot is out of range: {meters} m away (Range {facts.RangeValue}); the area is placed within Range {rangeValue}.");
            template = new MapTemplate(MapTemplateKind.Circle, aim.X, aim.Y, aim.X, aim.Y, size);
        }
        else
        {
            if (new MapPoint((aim.X - caster.X) * mps, (aim.Y - caster.Y) * mps).Length < MapGeometry.Epsilon)
                return Refused("Point the area away from the caster.");
            origin = casterFootprint;
            template = new MapTemplate(kind, caster.X, caster.Y, aim.X, aim.Y, size);
        }

        // A circle can catch its own caster (Rocky 2026-12-15: warn, don't prevent); a cone or line starts at the caster,
        // so it never does
        var caught = template.TokensIn(
                scene.Tokens.Where(t => t.Kind == SceneTokenKind.Character && t.CharacterId is { } c
                                        && (c != casterId || kind == MapTemplateKind.Circle)
                                        && t.Character is { IsDead: false }),
                t => (t.X, t.Y, MapTokenSize.Meters(t)), mps)
            .Where(t => MapGeometry.HasLineOfSight(origin, scene.Footprint(t), scene.Walls))
            .ToList();
        // The caller is told only of the tokens it knows of: the rest are the GM's line, so no name in the fog leaks
        var shown = caught.Where(Known).ToList();
        return new MapAreaPlan
        {
            Known = true,
            Template = template,
            MetersPerSquare = mps,
            CatchesCaster = caught.Any(t => t.CharacterId == casterId),
            AimedAtCaster = atCharacterId == casterId,
            Targets = shown.Select(t => new MapAreaTarget(t.CharacterId!.Value, t.Character!.Name)).ToList(),
            Hidden = caught.Except(shown).Select(t => new MapAreaTarget(t.CharacterId!.Value, t.Character!.Name)).ToList()
        };
    }

    /// <summary>
    /// Whether <paramref name="characterId"/> has a token on the table's active scene, shown to the caller or not (false
    /// without a map). For telling "not on the map" (no map facts: nothing to refuse) from "a token the caller isn't
    /// shown" (not seen); it says nothing more about the token.
    /// </summary>
    /// <exception cref="Csla.Security.SecurityException">The caller isn't one of the table's members.</exception>
    public async Task<bool> HasTokenAsync(Guid tableId, int characterId, IPrincipal? asUser = null)
    {
        if (!await AccessChecks.IsTableMemberAsync(_applicationContext, tableId, asUser))
            throw new Csla.Security.SecurityException("Only the table's members can read its map.");
        return (await LoadActiveSceneAsync(tableId))?.TokenOf(characterId) != null;
    }

    /// <summary>
    /// How <paramref name="characterId"/>'s token stands on the table's active scene (stage 21), or null without a map or a
    /// token (or one players aren't shown, for a caller who doesn't see every token and doesn't own it: a player always
    /// reads their own character's). A defense starts at it (<see cref="MapTargeting.DefenderProne"/>).
    /// </summary>
    /// <exception cref="Csla.Security.SecurityException">The caller isn't one of the table's members.</exception>
    public async Task<TokenPosture?> PostureOfAsync(Guid tableId, int characterId, IPrincipal? asUser = null)
    {
        if (!await AccessChecks.IsTableMemberAsync(_applicationContext, tableId, asUser))
            throw new Csla.Security.SecurityException("Only the table's members can read its map.");
        var scene = await LoadActiveSceneAsync(tableId);
        if (scene?.TokenOf(characterId) is not { } token)
            return null;
        // A cast's completion principal for the caster (ThreaPrincipal.ForCastCompletion) carries no PlayerId
        // claim, so IsOwnToken reads nothing of it: the token of the character it acts on is its own token to
        // it too (task H finding 4, only for the completion principal) - a chain's re-plan reads a hidden
        // caster's own posture as the caster itself reads it
        var user = asUser ?? _applicationContext.User;
        var ownToken = AccessChecks.IsOwnToken(user, token)
            || ThreaPrincipal.IsCastCompletion(user)
                && ThreaPrincipal.ActingOnCharacterId(user) is { } acting
                && acting == token.CharacterId;
        if (!SceneView.PlayersSee(token, scene.Scene.Document) && !ownToken && !await SeesAllAsync(tableId, asUser))
            return null;
        return token.Posture;
    }
    /// <summary>A spot on the map (squares) as text: "(12.5, 4)"; "a spot" for none.</summary>
    public static string SpotText(MapPoint? spot) => spot is { } s
        ? string.Create(CultureInfo.InvariantCulture, $"({Math.Round(s.X, 1)}, {Math.Round(s.Y, 1)})")
        : "a spot";

    /// <summary>The size of a spot fired at blind (meters): a point, as far as the geometry is concerned.</summary>
    public const double BlindSpotSizeMeters = 0.1;

    /// <summary>
    /// The characters whose hidden tokens <paramref name="characterId"/>'s side found by searching on the table's active
    /// scene (stage 22; its own finds, the party's with Shared vision; <see cref="SceneFinds.FoundTokens"/>): shown to it,
    /// so its player may target them as any other character (the GM and the agent see every token anyway). Empty
    /// without a map, a token or a find.
    /// </summary>
    /// <exception cref="Csla.Security.SecurityException">The caller isn't one of the table's members, or (not its GM or
    /// agent) may not read the character: another player can't learn what someone else's character found.</exception>
    public async Task<IReadOnlySet<int>> FoundCharacterIdsAsync(Guid tableId, int characterId)
    {
        if (!await AccessChecks.IsTableMemberAsync(_applicationContext, tableId))
            throw new Csla.Security.SecurityException("Only the table's members can read its map.");
        if (!await SeesAllAsync(tableId) && !await AccessChecks.CanAccessCharacterAsync(_applicationContext, characterId, write: false))
            throw new Csla.Security.SecurityException("You can't read what that character found.");
        if (await LoadActiveSceneAsync(tableId) is not { } scene)
            return new HashSet<int>();
        var found = await FoundByAsync(scene, characterId);
        return scene.Tokens.Where(t => found.Contains(t.Id) && t.CharacterId != null).Select(t => t.CharacterId!.Value).ToHashSet();
    }

    private static readonly IReadOnlySet<Guid> NoneFound = new HashSet<Guid>();

    // Stage 22: the hidden tokens a player character's side found by searching (its own finds, the party's with Shared
    // vision; SceneFinds.FoundTokens): shown to it as SceneView shows them. Only asked of a token players aren't shown
    private async Task<IReadOnlySet<Guid>> FoundByAsync(ActiveMapScene scene, int characterId)
    {
        if (scene.TokenOf(characterId) is not { } token || !SceneVisibility.IsPartyToken(token))
            return NoneFound;
        var vision = await _visibility.GetAsync(scene.Scene, scene.Tokens, CharacterChronicle.TableTime(scene.Table));
        var shared = scene.Scene.VisionMode == SceneVisionMode.Shared;
        return vision.Finds.FoundTokens(shared ? vision.Party : [characterId], shared, scene.Tokens, scene.Scene.Document);
    }

    // The tokens a player character's side sees now (stage 5): its own sight, or the party's with Shared vision
    private async Task<HashSet<Guid>> SideSeesAsync(ActiveMapScene scene, int characterId)
    {
        var vision = await _visibility.GetAsync(scene.Scene, scene.Tokens, CharacterChronicle.TableTime(scene.Table));
        var through = scene.Scene.VisionMode == SceneVisionMode.Shared ? vision.Party : [characterId];
        return through.Where(vision.Eyes.ContainsKey)
            .SelectMany(c => vision.Eyes[c].Sees.Append(vision.Eyes[c].TokenId)).ToHashSet();
    }

    // Stage 19: how a player character's party sees each token with Shared vision (SideSeesAsync's eyes): Seen by any of
    // them, else only Sensed (stage 16: `SceneEye.Sensed`, shown but unseen for the rules), else Unseen. Null for an NPC
    // (its own eye) or without Shared vision (the character's own eye, the rules sight, already says)
    private async Task<Func<Guid, MapSighting>?> PartySightingAsync(ActiveMapScene scene, SceneTokenDto attacker)
    {
        if (!SceneVisibility.IsPartyToken(attacker) || scene.Scene.VisionMode != SceneVisionMode.Shared)
            return null;
        var vision = await _visibility.GetAsync(scene.Scene, scene.Tokens, CharacterChronicle.TableTime(scene.Table));
        var eyes = vision.Party.Where(vision.Eyes.ContainsKey).Select(c => vision.Eyes[c]).ToList();
        return id => eyes.Any(e => e.Sees.Contains(id) && !e.Sensed.Contains(id)) ? MapSighting.Seen
            : eyes.Any(e => e.Sensed.Contains(id)) ? MapSighting.Sensed
            : MapSighting.Unseen;
    }

    // Stage 18: whom the attacker's side may be told is in the line of fire (never a hidden NPC's name to a player): a
    // token players are shown (or, stage 22, a hidden one the attacker's side found, `found`: shown to it) that the
    // attacker's side sees now. A player character's side: its own sight, or the party's with Shared vision
    // (SideSeesAsync; `seen` when already worked out). An NPC's: its own eye (the rules sight, `rules` when already
    // worked out; it records nothing), as get_surroundings names what the NPC sees
    private async Task<Func<SceneTokenDto, bool>> NamedInTheWayAsync(ActiveMapScene scene, SceneTokenDto attacker,
        HashSet<Guid>? seen, SceneRulesSight? rules, IReadOnlySet<Guid> found)
    {
        var doc = scene.Scene.Document;
        if (attacker.CharacterId is not { } id)
            return _ => false;
        if (SceneVisibility.IsNpcToken(attacker))
        {
            rules ??= await _visibility.GetRulesSightAsync(scene.Scene, scene.Tokens, CharacterChronicle.TableTime(scene.Table), id);
            return t => SceneView.PlayersSee(t, doc) && rules != null && rules.SightingOf(t) == MapSighting.Seen;
        }
        seen ??= await SideSeesAsync(scene, id);
        return t => SceneView.ShownTo(t, doc, found) && seen.Contains(t.Id);
    }

    // Stage 18: who counts in the facts' line of fire, whoever asks (MapCover.CountsInTheWay: never an NPC the GM hid,
    // unless the attacker's side found it by searching, `found`, stage 22: shown to it)
    private static Func<SceneTokenDto, bool> Counts(ActiveMapScene scene, IReadOnlySet<Guid> found) =>
        t => MapCover.CountsInTheWay(t, scene.Scene.Document, found);

    // The people in the way, each named as `named` says
    private static IReadOnlyList<MapPersonInTheWay> Named(ActiveMapScene scene, IReadOnlyList<MapPersonInTheWay> people,
        Func<SceneTokenDto, bool> named) =>
        people.Select(p => p with { Named = scene.TokenOf(p.CharacterId) is { } t && named(t) }).ToList();

    /// <summary>
    /// For the GM's line on a missed shot (stage 18, <see cref="MapCover.MissLine"/>): everyone in the line of fire from
    /// <paramref name="attackerId"/>'s token to <paramref name="targetId"/>'s on the table's active scene as it stands now,
    /// an NPC the GM hid too; empty without a map or either token. The server's own reading at resolution (no caller is
    /// asked): never given to a page, only to the GM-only line.
    /// </summary>
    internal async Task<IReadOnlyList<MapPersonInTheWay>> EveryoneInTheWayAsync(Guid tableId, int attackerId, int targetId)
    {
        var scene = await LoadActiveSceneAsync(tableId);
        if (scene?.TokenOf(attackerId) is not { } attacker || scene.TokenOf(targetId) is not { } target)
            return [];
        return MapCover.PeopleInTheWay(scene.Tokens, attacker, target, scene.MetersPerSquare, scene.Walls, _ => true, counts: null);
    }

    /// <summary>
    /// <see cref="EveryoneInTheWayAsync(Guid, int, int)"/> toward a spot fired at blind (squares) where nothing was: for
    /// the GM's notice of the miss.
    /// </summary>
    internal async Task<IReadOnlyList<MapPersonInTheWay>> EveryoneInTheWayAsync(Guid tableId, int attackerId, MapPoint spot)
    {
        var scene = await LoadActiveSceneAsync(tableId);
        if (scene?.TokenOf(attackerId) is not { } attacker)
            return [];
        var at = new MapFootprint(new MapPoint(spot.X * scene.MetersPerSquare, spot.Y * scene.MetersPerSquare), BlindSpotSizeMeters, attacker.Elevation);
        return MapCover.PeopleInTheWay(scene.Tokens, attacker, at, null, scene.MetersPerSquare, scene.Walls, _ => true, counts: null);
    }

    // The table's GM (or an administrator) and its NPC agent see every token. `asUser`: the caller the read
    // is made for instead of the ambient one (a full-round cast's completion, reading with the rights the
    // cast started with in the time system's own flow and unit of work). Internal: the cast's start reads the
    // rights this way too (PowerCastingService.StartedWithStaff, task G finding 2 - one rule, not a copy)
    internal async Task<bool> SeesAllAsync(Guid tableId, IPrincipal? asUser = null)
    {
        var user = asUser ?? _applicationContext.User;
        return await AccessChecks.IsTableGameMasterAsync(_applicationContext, tableId, asUser)
            || ThreaPrincipal.AgentTableId(user) == tableId
            // A server-made principal for a cast's completion reading with the staff rights the cast started
            // with (ThreaPrincipal.ForCastCompletion, design/POWERS.md "Built (stage 10c)"): it reads every
            // token of the table the cast started at - the table the staff claim is scoped to (task D finding
            // 6) - as the GM's or the agent's cast started with did, and no token of any other
            || ThreaPrincipal.IsServerStaff(user)
                && ThreaPrincipal.ServerStaffTableId(user) == tableId;
    }

    // The table's active scene with its tokens and walls in meters, or null when there is none
    private async Task<ActiveMapScene?> LoadActiveSceneAsync(Guid tableId)
    {
        try
        {
            var table = await _tableDal.GetTableAsync(tableId);
            if (table.ActiveSceneId is not { } sceneId)
                return null;
            var scene = await _sceneDal.GetSceneAsync(sceneId);
            var tokens = await _sceneDal.GetTokensAsync(sceneId);
            // Suppressed lights and vision are out (design/POWERS.md "Built (stage 11)"; review finding 3),
            // as the scene view rebuilds them: the facts and the NPC sight read them with the tokens
            await SceneTokenSuppression.ApplyAsync(tokens, table, _characters);
            return new ActiveMapScene(table, scene, tokens, MapWallMapping.ToGeometry(scene.Document),
                MapWallMapping.MetersPerSquare(scene.Document));
        }
        catch (NotFoundException)
        {
            // The table or its scene is gone: no map
            return null;
        }
    }

    /// <summary>The facts between two footprints, in meters, against <paramref name="walls"/> (whether a weapon
    /// reaches is <see cref="MapTargetFacts.InReach"/>: distance only, stage 17).</summary>
    public static MapTargetFacts Facts(MapFootprint attacker, MapFootprint target, IReadOnlyList<MapWall> walls)
    {
        var meters = MapGeometry.Distance(attacker, target);
        var exposure = MapGeometry.Exposure(attacker, target, walls);
        return new MapTargetFacts
        {
            Known = true,
            Meters = meters,
            RangeValue = MapRange.RangeValue(meters),
            HasLineOfSight = exposure.Fraction > 0,
            Exposure = exposure.Fraction,
            SuggestedCover = MapCover.Suggest(exposure, attacker, target)
        };
    }

    // Stage 19: where a token is now and how far it has moved this round, for "moved since" at resolution
    private static MapTokenPlace Place(SceneTokenDto token, double metersPerSquare) =>
        new(token.X * metersPerSquare, token.Y * metersPerSquare, token.Elevation, token.MovedThisRound);

    /// <summary>A stored token's footprint in meters.</summary>
    public static MapFootprint Footprint(SceneTokenDto token, double metersPerSquare) =>
        new(new MapPoint(token.X * metersPerSquare, token.Y * metersPerSquare),
            MapTokenSize.Meters(token), token.Elevation);

    // A table's active scene as MapQueries reads it
    private sealed record ActiveMapScene(GameTable Table, SceneDto Scene, IReadOnlyList<SceneTokenDto> Tokens, IReadOnlyList<MapWall> Walls, double MetersPerSquare)
    {
        public SceneTokenDto? TokenOf(int characterId) =>
            Tokens.FirstOrDefault(t => t.Kind == SceneTokenKind.Character && t.CharacterId == characterId);

        public MapFootprint Footprint(SceneTokenDto token) => MapQueries.Footprint(token, MetersPerSquare);
    }
}
