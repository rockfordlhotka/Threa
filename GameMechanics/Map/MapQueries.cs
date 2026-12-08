using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
        InMeleeReach = false,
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

    /// <summary>The cover the map suggests for the target (<see cref="MapCover.Suggest"/>; Full is no line of sight).</summary>
    public CoverType SuggestedCover { get; init; }

    /// <summary>Whether the target is within melee reach (<see cref="MapQueries.InMeleeReach"/>).</summary>
    public bool InMeleeReach { get; init; } = true;

    /// <summary>How far melee reaches between these tokens on this grid, edge to edge
    /// (<see cref="MapQueries.MeleeReach"/>).</summary>
    public double MeleeReachMeters { get; init; }

    /// <summary>The attacker's token has moved this round (in combat; stage 8): "moving" is filled in
    /// on the attack (<see cref="TargetingAttackerData.WithMap"/>).</summary>
    public bool AttackerMoving { get; init; }

    /// <summary>The target's token has moved this round (in combat; stage 8): "moving" is filled in
    /// on the defense (<see cref="MapTargeting.DefenderMoving"/>).</summary>
    public bool TargetMoving { get; init; }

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
            CoverType.Half => ", half cover",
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
/// distance.
/// </remarks>
public sealed class MapQueries
{
    /// <summary>Melee reach: Range 1, 1 m between the tokens' edges (COMBAT_SYSTEM.md; weapons with
    /// reach are a rules gap, design/BATTLE_MAP.md "Rules gaps" 4).</summary>
    public const double MeleeReachMeters = GameRules.MeleeReachMeters;

    /// <summary>
    /// Slack on <see cref="MeleeReachMeters"/>: on a 1.5 m grid two 1 m tokens in diagonal squares
    /// are 1.12 m apart edge to edge (a question for Rocky: design/BATTLE_MAP.md "Built (stage 7)").
    /// </summary>
    public const double MeleeReachToleranceMeters = 0.25;

    /// <summary>
    /// Slack on the gap between tokens in diagonal squares (<see cref="MeleeReach"/>), so tokens in
    /// squares that touch are in reach on any grid even when they aren't exactly in the middle.
    /// </summary>
    public const double AdjacentSquareSlackMeters = 0.05;

    private readonly ITableDal _tableDal;
    private readonly ISceneDal _sceneDal;
    private readonly ApplicationContext _applicationContext;
    private readonly SceneVisibility _visibility;

    public MapQueries(ITableDal tableDal, ISceneDal sceneDal, ApplicationContext applicationContext, SceneVisibility visibility)
    {
        _tableDal = tableDal;
        _sceneDal = sceneDal;
        _applicationContext = applicationContext;
        _visibility = visibility;
    }

    /// <summary>
    /// How far a melee attack reaches between two tokens, edge to edge: Range 1 (1 m, with
    /// <see cref="MeleeReachToleranceMeters"/>), or on a square grid of
    /// <paramref name="metersPerSquare"/> (0: no grid) at least as far as two tokens of these sizes
    /// in diagonal squares are apart, so tokens in squares that touch are always in reach (on 3 m
    /// squares, 3.24 m between 1 m tokens).
    /// </summary>
    public static double MeleeReach(double metersPerSquare, double attackerSizeMeters = MapFootprint.HumanSize,
        double targetSizeMeters = MapFootprint.HumanSize)
    {
        var reach = MeleeReachMeters + MeleeReachToleranceMeters;
        if (metersPerSquare > 0)
        {
            var diagonalGap = metersPerSquare * Math.Sqrt(2) - Math.Max(0, attackerSizeMeters) / 2 - Math.Max(0, targetSizeMeters) / 2;
            reach = Math.Max(reach, diagonalGap + AdjacentSquareSlackMeters);
        }
        return reach;
    }

    /// <summary>Whether a target this many meters away (edge to edge) is within <paramref name="reach"/>
    /// (<see cref="MeleeReach"/>; without a grid, Range 1 and the tolerance).</summary>
    public static bool InMeleeReach(double meters, double? reach = null) =>
        meters <= (reach ?? MeleeReach(0)) + MapGeometry.Epsilon;

    /// <summary>The facts for <paramref name="attackerId"/> attacking <paramref name="targetId"/>
    /// at the table, or <see cref="MapTargetFacts.Unknown"/>.</summary>
    /// <exception cref="Csla.Security.SecurityException">The caller isn't one of the table's members.</exception>
    public async Task<MapTargetFacts> GetFactsAsync(Guid tableId, int attackerId, int targetId) =>
        (await GetFactsAsync(tableId, attackerId, [targetId]))[targetId];

    /// <summary>The facts for each of <paramref name="targetIds"/> (every one is in the result;
    /// unknown where the map can't tell, or the caller may not know).</summary>
    /// <exception cref="Csla.Security.SecurityException">The caller isn't one of the table's members.</exception>
    public async Task<IReadOnlyDictionary<int, MapTargetFacts>> GetFactsAsync(Guid tableId, int attackerId, IEnumerable<int> targetIds)
    {
        var ids = targetIds.Distinct().ToList();
        var result = ids.ToDictionary(id => id, _ => MapTargetFacts.Unknown);
        if (!await AccessChecks.IsTableMemberAsync(_applicationContext, tableId))
            throw new Csla.Security.SecurityException("Only the table's members can read its map.");
        // The table's GM (or an administrator) and its NPC agent see every token; a player only what
        // players are shown
        var seesAll = await AccessChecks.IsTableGameMasterAsync(_applicationContext, tableId)
            || ThreaPrincipal.AgentTableId(_applicationContext.User) == tableId;

        var scene = await LoadActiveSceneAsync(tableId);
        if (scene?.TokenOf(attackerId) is not { } attacker || !seesAll && !SceneView.PlayersSee(attacker, scene.Scene.Document))
            return result;
        var from = scene.Footprint(attacker);
        var gameTime = CharacterChronicle.TableTime(scene.Table);
        // Stage 5: a caller who doesn't see everything learns about a target only while the attacker's
        // character (or, with Shared vision, the party) sees it now: SceneView's vision, shared
        HashSet<Guid>? seen = null;
        if (!seesAll)
        {
            var vision = await _visibility.GetAsync(scene.Scene, scene.Tokens, gameTime);
            var through = scene.Scene.VisionMode == SceneVisionMode.Shared ? vision.Party : [attackerId];
            seen = through.Where(vision.Eyes.ContainsKey)
                .SelectMany(c => vision.Eyes[c].Sees.Append(vision.Eyes[c].TokenId)).ToHashSet();
        }
        // Stage 16: the light on each target as the attacker itself sees it (its own eye and senses)
        var rules = await _visibility.GetRulesSightAsync(scene.Scene, scene.Tokens, gameTime, attackerId);
        foreach (var id in ids)
        {
            if (id != attackerId && scene.TokenOf(id) is { } target && (seesAll || SceneView.PlayersSee(target, scene.Scene.Document)))
            {
                if (seen != null && !seen.Contains(target.Id))
                {
                    result[id] = MapTargetFacts.Unseen(MapMovement.IsMoving(attacker.MovedThisRound)) with
                    {
                        AttackerLightLevel = rules?.LightAt(attacker)
                    };
                    continue;
                }
                var to = scene.Footprint(target);
                // A token moved this round only in combat (round end and combat's end clear it)
                result[id] = Facts(from, to, scene.Walls, MeleeReach(scene.GridMetersPerSquare, from.SizeMeters, to.SizeMeters)) with
                {
                    AttackerMoving = MapMovement.IsMoving(attacker.MovedThisRound),
                    TargetMoving = MapMovement.IsMoving(target.MovedThisRound),
                    TargetLight = rules?.LightOn(target) ?? MapSeenLight.Bright,
                    AttackerLightLevel = rules?.LightAt(attacker),
                    TargetLightLevel = rules?.LightAt(target)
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
        if (scene.TokenOf(id) is not { } target || !seesAll && !SceneView.PlayersSee(target, scene.Scene.Document))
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
        if (!seesAll && (!SceneView.PlayersSee(attacker, scene.Scene.Document) || !SceneView.PlayersSee(target, scene.Scene.Document)))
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
        var facts = Facts(from, at, scene.Walls, MeleeReach(scene.GridMetersPerSquare, from.SizeMeters, at.SizeMeters)) with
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
        if (target.Token == null || !reveal)
            return new MapBlindSpot { Known = wall == null, Facts = facts, Refusal = wall };
        // The defender's cover against the shot is its own (physical), suggested to its side
        var cover = Facts(from, target.Footprint, scene.Walls).SuggestedCover;
        return new MapBlindSpot
        {
            Known = wall == null,
            Refusal = wall,
            TargetCharacterId = target.Token.CharacterId,
            TargetName = target.Token.Character!.Name,
            Facts = facts with { SuggestedCover = cover, TargetMoving = MapMovement.IsMoving(target.Token.MovedThisRound) }
        };
    }

    /// <summary>A spot on the map (squares) as text: "(12.5, 4)"; "a spot" for none.</summary>
    public static string SpotText(MapPoint? spot) => spot is { } s
        ? string.Create(CultureInfo.InvariantCulture, $"({Math.Round(s.X, 1)}, {Math.Round(s.Y, 1)})")
        : "a spot";

    /// <summary>The size of a spot fired at blind (meters): a point, as far as the geometry is concerned.</summary>
    public const double BlindSpotSizeMeters = 0.1;

    // The table's GM (or an administrator) and its NPC agent see every token
    private async Task<bool> SeesAllAsync(Guid tableId) =>
        await AccessChecks.IsTableGameMasterAsync(_applicationContext, tableId)
        || ThreaPrincipal.AgentTableId(_applicationContext.User) == tableId;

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
            return new ActiveMapScene(table, scene, tokens, MapWallMapping.ToGeometry(scene.Document),
                MapWallMapping.MetersPerSquare(scene.Document));
        }
        catch (NotFoundException)
        {
            // The table or its scene is gone: no map
            return null;
        }
    }

    /// <summary>The facts between two footprints, in meters, against <paramref name="walls"/>, with
    /// melee reaching <paramref name="meleeReach"/> meters (default: Range 1 and the tolerance, no grid).</summary>
    public static MapTargetFacts Facts(MapFootprint attacker, MapFootprint target, IReadOnlyList<MapWall> walls,
        double? meleeReach = null)
    {
        var meters = MapGeometry.Distance(attacker, target);
        var exposure = MapGeometry.Exposure(attacker, target, walls);
        var reach = meleeReach ?? MeleeReach(0);
        return new MapTargetFacts
        {
            Known = true,
            Meters = meters,
            RangeValue = MapRange.RangeValue(meters),
            HasLineOfSight = exposure.Fraction > 0,
            Exposure = exposure.Fraction,
            SuggestedCover = MapCover.Suggest(exposure, attacker, target),
            MeleeReachMeters = reach,
            InMeleeReach = InMeleeReach(meters, reach)
        };
    }

    /// <summary>A stored token's footprint in meters.</summary>
    public static MapFootprint Footprint(SceneTokenDto token, double metersPerSquare) =>
        new(new MapPoint(token.X * metersPerSquare, token.Y * metersPerSquare),
            token.SizeMeters > 0 ? token.SizeMeters : MapFootprint.HumanSize, token.Elevation);

    // A table's active scene as MapQueries reads it
    private sealed record ActiveMapScene(GameTable Table, SceneDto Scene, IReadOnlyList<SceneTokenDto> Tokens, IReadOnlyList<MapWall> Walls, double MetersPerSquare)
    {
        public SceneTokenDto? TokenOf(int characterId) =>
            Tokens.FirstOrDefault(t => t.Kind == SceneTokenKind.Character && t.CharacterId == characterId);

        public MapFootprint Footprint(SceneTokenDto token) => MapQueries.Footprint(token, MetersPerSquare);

        // Squares only on a square grid: without one, "the next square" means nothing
        public double GridMetersPerSquare => Scene.Document.Grid.Kind == MapGridKind.Square ? MetersPerSquare : 0;
    }
}
