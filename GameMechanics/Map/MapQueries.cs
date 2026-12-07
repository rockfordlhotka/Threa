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
        AttackerMoving = attackerMoving
    };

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
            _ => ", in sight"
        };
        return text;
    }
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
        // Stage 5: a caller who doesn't see everything learns about a target only while the attacker's
        // character (or, with Shared vision, the party) sees it now: SceneView's vision, shared
        HashSet<Guid>? seen = null;
        if (!seesAll)
        {
            var vision = await _visibility.GetAsync(scene.Scene, scene.Tokens, CharacterChronicle.TableTime(scene.Table));
            var through = scene.Scene.VisionMode == SceneVisionMode.Shared ? vision.Party : [attackerId];
            seen = through.Where(vision.Eyes.ContainsKey)
                .SelectMany(c => vision.Eyes[c].Sees.Append(vision.Eyes[c].TokenId)).ToHashSet();
        }
        foreach (var id in ids)
        {
            if (id != attackerId && scene.TokenOf(id) is { } target && (seesAll || SceneView.PlayersSee(target, scene.Scene.Document)))
            {
                if (seen != null && !seen.Contains(target.Id))
                {
                    result[id] = MapTargetFacts.Unseen(MapMovement.IsMoving(attacker.MovedThisRound));
                    continue;
                }
                var to = scene.Footprint(target);
                // A token moved this round only in combat (round end and combat's end clear it)
                result[id] = Facts(from, to, scene.Walls, MeleeReach(scene.GridMetersPerSquare, from.SizeMeters, to.SizeMeters)) with
                {
                    AttackerMoving = MapMovement.IsMoving(attacker.MovedThisRound),
                    TargetMoving = MapMovement.IsMoving(target.MovedThisRound)
                };
            }
        }
        return result;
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
