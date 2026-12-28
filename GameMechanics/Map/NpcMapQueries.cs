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
/// What an NPC sees around it on the table's battle map (design/BATTLE_MAP.md "NPC agents (MCP)",
/// "Built (stage 10)"): the tokens it sees now, where it last saw the ones it lost sight of (never
/// where they really are), the doors it sees and its movement this round. <see cref="OnMap"/> false
/// (with <see cref="Message"/>) when there is no map up or the NPC has no token on it.
/// </summary>
public sealed record NpcSurroundings
{
    public bool OnMap { get; init; }

    /// <summary>Why there's nothing else (no map, no token), or null.</summary>
    public string? Message { get; init; }

    public string? Scene { get; init; }

    /// <summary>The table is in combat (movement is metered by the round).</summary>
    public bool InCombat { get; init; }

    /// <summary>The map's size in squares and a square's side in meters (positions are in squares, x right, y down; north is up).</summary>
    public int WidthSquares { get; init; }
    public int HeightSquares { get; init; }
    public double MetersPerSquare { get; init; }

    /// <summary>The NPC's token's middle, in squares.</summary>
    public double X { get; init; }
    public double Y { get; init; }

    /// <summary>Stage 20: its token's footprint across, in meters (its species' size unless the GM sized the token).</summary>
    public double SizeMeters { get; init; }

    /// <summary>Stage 20: its species' size, Tiny, Small, Medium, Large or Huge.</summary>
    public string? Size { get; init; }

    /// <summary>The way the NPC faces, degrees clockwise from north (stage 13: turning is free; facing only aims carried lights and far sight);
    /// null when it isn't on a map.</summary>
    public int? Facing { get; init; }

    /// <summary>The compass point it faces: N, NE, E, SE, S, SW, W or NW.</summary>
    public string? FacingCompass { get; init; }

    /// <summary>
    /// How it stands (stage 21): Standing, Crouching or Prone (<c>set_posture</c>). Crouching or prone: +2 TV against
    /// ranged attacks on it; prone: it crawls, 1 m a round and no sprint, until it stands up (an action in combat).
    /// </summary>
    public string? Posture { get; init; }

    /// <summary>The GM has locked token movement: the NPC can't <c>move</c> or <c>turn</c>.</summary>
    public bool TokensLocked { get; init; }

    /// <summary>
    /// How far its melee reaches, a range value (stage 17): the longest reach of its equipped melee weapons (1, or 2 with
    /// a polearm or spear; 1 unarmed). <see cref="NpcSeenToken.InMeleeReach"/> is within this; an attack with a shorter
    /// weapon reaches only that weapon's.
    /// </summary>
    public int MeleeReach { get; init; } = GameRules.MeleeReach;

    /// <summary>The meters, edge to edge, <see cref="MeleeReach"/> covers (1.25 m, 4.25 m: the tolerance included).</summary>
    public double MeleeReachMeters { get; init; }

    /// <summary>Every token it sees now, nearest first.</summary>
    public IReadOnlyList<NpcSeenToken> Sees { get; init; } = [];

    /// <summary>Tokens it saw and has lost sight of: where it last saw each (not where they are now).</summary>
    public IReadOnlyList<NpcLastSeenMarker> LastSeen { get; init; } = [];

    /// <summary>Doors it sees, nearest first.</summary>
    public IReadOnlyList<NpcVisibleDoor> Doors { get; init; } = [];

    /// <summary>
    /// Lights it sees burning, nearest first (Rocky 2026-12-07: a light is seen farther than what it lights: through
    /// fog out to the scene's visibility, at any distance in clear air), not its own nor those of tokens it sees:
    /// a torch in the dark may be someone it doesn't see.
    /// </summary>
    public IReadOnlyList<NpcSeenLight> Lights { get; init; } = [];

    /// <summary>
    /// The traps on the map the NPC knows of (<see cref="NpcHazard"/>, <see cref="MapHazards"/>), nearest
    /// first, at most 20: an NPC is the GM's and knows what is hidden, so it is told where they are and
    /// <c>move</c> steps round the ones that would fire on it. Regions on a layer out of play are not here.
    /// </summary>
    public IReadOnlyList<NpcHazard> Hazards { get; init; } = [];

    /// <summary>Its movement this round (in combat).</summary>
    public NpcMovementLeft? Movement { get; init; }

    /// <summary>
    /// The light where the NPC stands (stage 16): Bright, Dim or Dark as it is (what others see it in: its stealth
    /// gets +1 AS dim, +2 AS dark, unless it carries a lit light).
    /// </summary>
    public string? LightHere { get; init; }

    /// <summary>
    /// The light it sees in where it stands, its senses applied (low-light vision, darkvision): what close work
    /// (fine visual work -1 dim / -4 dark; no reading in the dark) and noticing with no target take.
    /// </summary>
    public string? SeesInHere { get; init; }
}

/// <summary>
/// A token an NPC sees. <c>Kind</c>: PlayerCharacter, Npc or Object. <c>Meters</c>: between the
/// tokens' edges; <c>RangeValue</c>: √meters rounded up; <c>Bearing</c>: degrees clockwise from north
/// (up), with <c>Compass</c>; <c>Cover</c>: the cover it has against the NPC's ranged attack (None,
/// Half, ThreeQuarters); <c>InMeleeReach</c>: the NPC can strike it in melee (within its longest melee reach,
/// <see cref="NpcSurroundings.MeleeReach"/>, edge to edge, with a line of sight); <c>Moving</c>: it has
/// moved this round; <c>Down</c>: dead or passed out; <c>Facing</c>: the way a character faces, degrees
/// clockwise from north, with <c>FacingCompass</c> (stage 13; null for an object); <c>OnlySensed</c>: it
/// isn't seen, only sensed within 1.5 m in the dark (stage 15: unseen for the rules). Stage 16: <c>Light</c>, the
/// light the NPC sees it in for the rules (Bright; Dim: ranged attacks +1 TV, noticing -2 AS; Unseen: only sensed,
/// melee +2 TV, ranged fires blind +4 TV, noticing -4 AS); <c>NoticingModifier</c>, the AS noticing it by sight
/// takes for its distance (-1 per doubling past 25 m, halved when it moved this round, the NPC's far sight in its
/// cone; 0 when unseen), added to the light's. Stage 20: <c>SizeMeters</c>, its footprint across (its species' size unless the GM sized the token:
/// distances are edge to edge); <c>Size</c>, a character's species' size (Tiny, Small, Medium, Large, Huge: against a ranged attack Tiny +2,
/// Small +1, Large -1, Huge -2 TV, filled in on the defense; null for an object). Stage 18: <c>InTheWay</c>, who stands
/// in the NPC's line of fire to a character ("Bram in the way"; "someone" for a person the NPC doesn't see or only
/// senses): ½ cover for it, in <c>Cover</c> unless the walls give more; never an NPC the GM hid or anyone prone (stage
/// 21); null for nobody. Stage 21: <c>Posture</c>, how a character stands (Standing, Crouching or Prone: crouching or
/// prone is +2 TV against a ranged attack on it, filled in on its defense; a prone one crawls; null for an object).
/// </summary>
public sealed record NpcSeenToken(
    int? CharacterId,
    string Name,
    string Kind,
    double X,
    double Y,
    double Meters,
    int RangeValue,
    int Bearing,
    string Compass,
    string Cover,
    bool InMeleeReach,
    bool Moving,
    bool Down,
    bool HiddenFromPlayers,
    int? Facing = null,
    string? FacingCompass = null,
    bool OnlySensed = false,
    string Light = "Bright",
    int NoticingModifier = 0,
    double SizeMeters = GameRules.MediumFootprintMeters,
    string? Size = null,
    string? InTheWay = null,
    string? Posture = null);

/// <summary>
/// Where an NPC last saw a token it has lost sight of (it may have moved since): the spot in
/// squares, how far and which way from the NPC, and how long ago (game time).
/// </summary>
public sealed record NpcLastSeenMarker(
    int? CharacterId,
    string Name,
    string Kind,
    double X,
    double Y,
    double Meters,
    int Bearing,
    string Compass,
    long SecondsAgo,
    string Ago);

/// <summary>A light an NPC sees burning (its position in squares, how far and which way): not what it lights, nor who carries it.</summary>
public sealed record NpcSeenLight(double X, double Y, double Meters, int Bearing, string Compass);

/// <summary>A door an NPC sees: Door or Secret, Open, Closed or Locked, its middle in squares.</summary>
public sealed record NpcVisibleDoor(string Id, string Kind, string State, double X, double Y, double Meters, int Bearing, string Compass);

/// <summary>
/// A hazard the NPC knows of (<see cref="MapHazards"/>): a region on the scene with a trigger that could
/// still fire on its own - a trap (a disarmed or a spent one is not). <c>X</c>/<c>Y</c> are its middle in squares; <c>Meters</c> is how far its nearest point is
/// from the NPC's token, edge to edge (0 when it stands in it); <c>Bearing</c>/<c>Compass</c> the way to it;
/// <c>Inside</c> whether the NPC's token middle is in it. <c>FiresOn</c>: whose tokens its own triggers fire
/// on (Anyone, PcsOnly or NpcsOnly; Anyone when they differ). <c>HurtsNpcs</c>: it fires on an NPC, so
/// <c>move</c> steps round it unless told to walk through (<c>throughTraps</c>). <c>Notes</c>: the GM's notes
/// on the region, null when it has none.
/// </summary>
public sealed record NpcHazard(
    Guid Id,
    string Name,
    double X,
    double Y,
    double Meters,
    int Bearing,
    string Compass,
    bool Inside,
    string FiresOn,
    bool HurtsNpcs,
    string? Notes);

/// <summary>
/// An NPC's movement this round (design/BATTLE_MAP.md "Built (stage 8)"): moved, the round's limit
/// (the sprint taken, difficult terrain crossed), what's left; <c>NextSprint</c> (Sprint or FullRound)
/// and the limit it would give (<c>SprintLimitMeters</c>), with why it can't be taken now (<c>SprintRefusal</c>).
/// Stage 21: <c>Prone</c>, it crawls: the limit is 1 m and no sprint is offered until it stands up (an action).
/// </summary>
public sealed record NpcMovementLeft(
    double MovedMeters,
    int LimitMeters,
    double LeftMeters,
    string SprintTaken,
    bool DifficultTerrain,
    string? NextSprint,
    int? SprintLimitMeters,
    string? SprintRefusal = null,
    bool Prone = false);

/// <summary>Which sprint an NPC's <c>move</c> may take when the move needs one.</summary>
public enum NpcSprintPolicy
{
    /// <summary>A sprint action (9 m this round) when the move needs one (the default).</summary>
    Sprint,

    /// <summary>Never: the move stops where the round's movement ends.</summary>
    None,

    /// <summary>A sprint action, or a full-round sprint (25 m, no other action this round) when that won't do.</summary>
    FullRound
}

/// <summary>An NPC agent's <c>move</c>: to a point (squares) or toward a character, at most <see cref="MaxMeters"/>.</summary>
public sealed record NpcMoveRequest
{
    public double? ToX { get; init; }
    public double? ToY { get; init; }
    public int? TowardCharacterId { get; init; }
    public double? MaxMeters { get; init; }

    /// <summary>Toward a character: the reach to come into (a range value); null: the NPC's longest melee reach.</summary>
    public int? Reach { get; init; }
    public NpcSprintPolicy Sprint { get; init; } = NpcSprintPolicy.Sprint;

    /// <summary>Optional: the way it faces once it has moved, degrees clockwise from north (stage 13;
    /// null: it keeps facing as it does, a move doesn't turn it).</summary>
    public double? Facing { get; init; }

    /// <summary>Walk through the traps that would fire on it (<see cref="MapHazards"/>): false (the default),
    /// the way is planned round them and a way that only goes through one is refused.</summary>
    public bool ThroughTraps { get; init; }
}

/// <summary>
/// Which way an NPC would face (<see cref="NpcMapQueries.PlanTurnAsync"/>): <see cref="Refusal"/> when it
/// can't turn; else its token, the facing it has (<see cref="From"/>) and the one it would have, degrees
/// clockwise from north, and <see cref="Toward"/> when it faces a character ("toward Alia").
/// </summary>
public sealed record NpcTurnPlan
{
    public string? Refusal { get; init; }
    public Guid TokenId { get; init; }
    public double From { get; init; }
    public double Facing { get; init; }
    public string? Toward { get; init; }
}

/// <summary>
/// An NPC's token for <c>set_posture</c> (<see cref="NpcMapQueries.PlanPostureAsync"/>): <see cref="Refusal"/> when it
/// can't change posture; else its token, how it stands now, and whether the table is in combat (standing up from
/// prone is then an action).
/// </summary>
public sealed record NpcPosturePlan
{
    public string? Refusal { get; init; }
    public Guid TokenId { get; init; }
    public TokenPosture Posture { get; init; }
    public bool InCombat { get; init; }
}

/// <summary>
/// An NPC's token and door for <c>set_door</c> (<see cref="NpcMapQueries.PlanDoorAsync"/>): <see cref="Refusal"/>
/// when it can't; else its token, the door and the state asked for, and <see cref="AlreadyInState"/> when the door
/// is in that state now (the agent says so and changes nothing).
/// </summary>
public sealed record NpcDoorPlan
{
    public string? Refusal { get; init; }
    public Guid TokenId { get; init; }
    public Guid DoorId { get; init; }
    public MapDoorState State { get; init; }
    public bool AlreadyInState { get; init; }
}

/// <summary>
/// The way an NPC would move (<see cref="NpcMapQueries.PlanMoveAsync"/>): <see cref="Refusal"/> when
/// it can't; else the path in squares (its first point where the token stands), its meters, and the
/// sprint it needs (null: none).
/// </summary>
public sealed record NpcMovePlan
{
    public string? Refusal { get; init; }
    public Guid TokenId { get; init; }

    /// <summary>The scene the token is on (the table's active scene).</summary>
    public int SceneId { get; init; }

    public IReadOnlyList<MapPoint> Path { get; init; } = [];
    public double Meters { get; init; }

    /// <summary>The whole way's meters (to the point, or into the target's reach).</summary>
    public double WantedMeters { get; init; }

    public SprintKind? Sprint { get; init; }

    /// <summary>It stops before the end: the round's movement or the meters asked for.</summary>
    public bool StopsShort { get; init; }

    /// <summary>"toward Alia", "to (12, 4)", "toward where it last saw Alia (2 rounds ago)".</summary>
    public string Destination { get; init; } = "";

    /// <summary>The way goes round walls (more than a straight line).</summary>
    public bool AroundWalls => Path.Count > 2;

    /// <summary>Toward a character it sees: it ends within melee reach.</summary>
    public bool EndsInReach { get; init; }

    /// <summary>Why a sprint the move needed isn't taken (the policy, or the NPC can't pay), or null.</summary>
    public string? SprintNote { get; init; }

    public bool InCombat { get; init; }
}

/// <summary>
/// The battle map as an NPC agent's NPC knows it (design/BATTLE_MAP.md "Built (stage 10)"): what it
/// sees (<see cref="SceneVisibility.GetNpcSightAsync"/>: computed when asked, its last-seen records kept
/// per NPC), and the way it would move. Reads the table's active scene as stored; changes nothing but
/// the NPC's own exploration row.
/// </summary>
/// <remarks>
/// Like <see cref="MapQueries"/>, a service that checks who asks itself: only the table's NPC agent,
/// its GM or an administrator (anyone else gets a <see cref="Csla.Security.SecurityException"/>);
/// the caller has already checked that the character is one of the table's NPCs.
/// </remarks>
public sealed class NpcMapQueries
{
    private readonly ITableDal _tableDal;
    private readonly ISceneDal _sceneDal;
    private readonly ICharacterDal _characters;
    private readonly ApplicationContext _applicationContext;
    private readonly SceneVisibility _visibility;

    public NpcMapQueries(ITableDal tableDal, ISceneDal sceneDal, ICharacterDal characters, ApplicationContext applicationContext,
        SceneVisibility visibility)
    {
        _tableDal = tableDal;
        _sceneDal = sceneDal;
        _characters = characters;
        _applicationContext = applicationContext;
        _visibility = visibility;
    }

    private sealed record Context(GameTable Table, SceneDto Scene, IReadOnlyList<SceneTokenDto> Tokens, double Mps, IReadOnlyList<MapWall> Walls)
    {
        public SceneTokenDto? TokenOf(int characterId) =>
            Tokens.FirstOrDefault(t => t.Kind == SceneTokenKind.Character && t.CharacterId == characterId);

        public MapFootprint Footprint(SceneTokenDto token) => MapQueries.Footprint(token, Mps);

        public int Width => Scene.Document.Grid.WidthSquares;
        public int Height => Scene.Document.Grid.HeightSquares;
    }

    private async Task RequireAgentOrGmAsync(Guid tableId)
    {
        if (ThreaPrincipal.AgentTableId(_applicationContext.User) == tableId
            || await AccessChecks.IsTableGameMasterAsync(_applicationContext, tableId))
            return;
        throw new Csla.Security.SecurityException("Only the table's NPC agent and GM can read what its NPCs see.");
    }

    private async Task<Context?> LoadAsync(Guid tableId)
    {
        try
        {
            var table = await _tableDal.GetTableAsync(tableId);
            if (table.ActiveSceneId is not { } sceneId)
                return null;
            var scene = await _sceneDal.GetSceneAsync(sceneId);
            var tokens = await _sceneDal.GetTokensAsync(sceneId);
            // Suppressed lights and vision are out (design/POWERS.md "Built (stage 11)"; review finding 3):
            // what the NPC sees reads them with the tokens
            await SceneTokenSuppression.ApplyAsync(tokens, table, _characters);
            return new Context(table, scene, tokens, MapWallMapping.MetersPerSquare(scene.Document), MapWallMapping.ToGeometry(scene.Document));
        }
        catch (NotFoundException)
        {
            return null;
        }
    }

    private Task<SceneNpcSight?> SightAsync(Context ctx, int npcId) =>
        _visibility.GetNpcSightAsync(ctx.Scene, ctx.Tokens, CharacterChronicle.TableTime(ctx.Table), npcId);

    /// <summary>What NPC <paramref name="npcId"/> (called <paramref name="npcName"/>) sees around it now; a token is in
    /// its melee reach within <paramref name="reach"/> (a range value, stage 17: the longest of its melee weapons,
    /// <see cref="MeleeReach.Longest(IEnumerable{CharacterItem})"/>; 1 unarmed).</summary>
    /// <exception cref="Csla.Security.SecurityException">The caller isn't the table's agent or GM.</exception>
    public async Task<NpcSurroundings> GetSurroundingsAsync(Guid tableId, int npcId, string npcName, int reach = GameRules.MeleeReach)
    {
        await RequireAgentOrGmAsync(tableId);
        var ctx = await LoadAsync(tableId);
        if (ctx == null)
            return new NpcSurroundings { Message = "There is no battle map up at this table: play without positions." };
        if (ctx.TokenOf(npcId) is not { } me || await SightAsync(ctx, npcId) is not { } sight)
            return new NpcSurroundings
            {
                Scene = ctx.Scene.Name,
                InCombat = ctx.Table.IsInCombat,
                Message = $"{npcName} has no token on the map \"{ctx.Scene.Name}\": the GM places it."
            };

        var mps = ctx.Mps;
        var self = ctx.Footprint(me);
        var now = CharacterChronicle.TableTime(ctx.Table);
        var byId = ctx.Tokens.ToDictionary(t => t.Id);
        // Stage 16: the light on each token as the NPC sees it, and noticing at range (the same sight, cached)
        var rules = await _visibility.GetRulesSightAsync(ctx.Scene, ctx.Tokens, now, npcId);

        var seen = new List<NpcSeenToken>();
        foreach (var id in sight.Eye.Sees)
        {
            if (!byId.TryGetValue(id, out var t))
                continue;
            var to = ctx.Footprint(t);
            var facts = MapQueries.Facts(self, to, ctx.Walls);
            // Stage 18: people in its line of fire to a character give that character ½ cover, by the attack facts' rules
            // (MapQueries.GetFactsAsync): never an NPC the GM hid (MapCover.CountsInTheWay), named only when the NPC
            // sees them (only sensed in the dark is "someone", as its attack's facts say)
            if (t.Kind == SceneTokenKind.Character)
                facts = facts.WithPeople(MapCover.PeopleInTheWay(ctx.Tokens, me, t, mps, ctx.Walls,
                    p => sight.Eye.Sees.Contains(p.Id) && !sight.Eye.Sensed.Contains(p.Id) && SceneView.PlayersSee(p, ctx.Scene.Document),
                    p => MapCover.CountsInTheWay(p, ctx.Scene.Document)));
            var bearing = Bearing(self.Center, to.Center);
            seen.Add(new NpcSeenToken(
                t.Kind == SceneTokenKind.Character ? t.CharacterId : null,
                NameOf(t), KindOf(t), Round(t.X), Round(t.Y), Round(facts.Meters), facts.RangeValue, bearing, Compass(bearing),
                (facts.SuggestedCover == CoverType.Full ? CoverType.ThreeQuarters : facts.SuggestedCover).ToString(),
                facts.InReach(reach) && facts.HasLineOfSight,
                ctx.Table.IsInCombat && MapMovement.IsMoving(t.MovedThisRound),
                t.Character is { } c && (c.IsDead || c.IsPassedOut),
                t.Kind == SceneTokenKind.Character && !SceneView.PlayersSee(t),
                t.Kind == SceneTokenKind.Character ? MapFacing.Whole(t.Rotation) : null,
                t.Kind == SceneTokenKind.Character ? Compass(MapFacing.Whole(t.Rotation)) : null,
                sight.Eye.Sensed.Contains(id),
                (rules?.LightOn(t) ?? MapSeenLight.Bright).ToString(),
                rules != null && !LightRules.IsUnseen(rules.LightOn(t)) ? rules.NoticingModifier(t) : 0,
                Math.Round(to.SizeMeters, 2),
                t.Kind == SceneTokenKind.Character ? Reference.SpeciesSizes.Name(MapTokenSize.SpeciesSize(t)) : null,
                facts.InTheWay.Count > 0 ? MapCover.InTheWayText(facts.InTheWay) : null,
                t.Kind == SceneTokenKind.Character ? MapMovement.Describe(t.Posture) : null));
        }

        var markers = new List<NpcLastSeenMarker>();
        foreach (var record in sight.LastSeen.Where(r => !r.Visible))
        {
            if (!byId.TryGetValue(record.TokenId, out var t))
                continue;
            var spot = new MapFootprint(new MapPoint(record.X * mps, record.Y * mps), ctx.Footprint(t).SizeMeters, t.Elevation);
            var bearing = Bearing(self.Center, spot.Center);
            var ago = Math.Max(0, now - record.GameTime);
            markers.Add(new NpcLastSeenMarker(
                t.Kind == SceneTokenKind.Character ? t.CharacterId : null,
                NameOf(t), KindOf(t), Round(record.X), Round(record.Y), Round(MapGeometry.Distance(self, spot)), bearing, Compass(bearing),
                ago, Ago(ago)));
        }

        var doors = new List<NpcVisibleDoor>();
        foreach (var door in ctx.Walls.Where(w => w.Door != DoorKind.None))
        {
            if (!SeesDoor(sight.Eye, door, mps))
                continue;
            var middle = (door.A + door.B) * 0.5;
            var bearing = Bearing(self.Center, middle);
            doors.Add(new NpcVisibleDoor(door.Id, door.Door.ToString(), door.DoorState.ToString(),
                Round(middle.X / mps), Round(middle.Y / mps), Round(Math.Max(0, self.Center.DistanceTo(middle) - self.Radius)), bearing, Compass(bearing)));
        }

        // Not its own lights, nor those of a token it sees (it's listed): a light here may be someone it doesn't see
        var lights = sight.LightSources
            .Where(l => l.CarrierTokenId is not { } carrier || carrier != me.Id && !sight.Eye.Sees.Contains(carrier))
            .Select(l =>
            {
                var bearing = Bearing(self.Center, l.Position);
                return new NpcSeenLight(Round(l.Position.X / mps), Round(l.Position.Y / mps), Round(self.Center.DistanceTo(l.Position)), bearing, Compass(bearing));
            }).OrderBy(l => l.Meters).ToList();

        // The lair's traps: an NPC is the GM's and knows what is hidden (MapSearch.NpcsDontSearch), so it is
        // told where they are and move steps round the ones that would fire on it
        var hazards = MapHazards.InPlay(ctx.Scene.Document)
            .Select(region =>
            {
                var (mx, my) = RegionTriggers.Middle(region);
                var middle = new MapPoint(mx * mps, my * mps);
                var bearing = Bearing(self.Center, middle);
                return new NpcHazard(
                    region.Id,
                    region.Name is { Length: > 0 } name ? name : "A trap",
                    Round(mx), Round(my), Round(MapHazards.DistanceTo(self, region, mps)),
                    bearing, Compass(bearing),
                    RegionTriggers.Inside(ctx.Scene.Document, region, me.X, me.Y),
                    MapHazards.FiresOn(region).ToString(),
                    MapHazards.HurtsNpcs(region),
                    region.Notes is { Length: > 0 } notes ? notes : null);
            })
            .OrderBy(h => h.Meters).ThenBy(h => h.Name)
            .Take(20)
            .ToList();

        NpcMovementLeft? movement = null;
        if (ctx.Table.IsInCombat)
        {
            // Stage 21: prone, it crawls (1 m) and no sprint is offered
            var prone = me.Posture == TokenPosture.Prone;
            var limit = MapMovement.LimitMeters(me.RoundSprint, me.RoundDifficultTerrain, prone);
            var next = prone ? null : me.RoundSprint switch
            {
                TokenRoundSprint.None => TokenRoundSprint.Sprint,
                TokenRoundSprint.Sprint => TokenRoundSprint.FullRound,
                _ => (TokenRoundSprint?)null
            };
            movement = new NpcMovementLeft(Round(me.MovedThisRound), limit, Round(Math.Max(0, limit - me.MovedThisRound)),
                me.RoundSprint.ToString(), me.RoundDifficultTerrain, next?.ToString(),
                next is { } n ? MapMovement.LimitMeters(n, me.RoundDifficultTerrain) : null, Prone: prone);
        }

        return new NpcSurroundings
        {
            OnMap = true,
            Scene = ctx.Scene.Name,
            InCombat = ctx.Table.IsInCombat,
            WidthSquares = ctx.Width,
            HeightSquares = ctx.Height,
            MetersPerSquare = mps,
            X = Round(me.X),
            Y = Round(me.Y),
            SizeMeters = Math.Round(self.SizeMeters, 2),
            Size = Reference.SpeciesSizes.Name(MapTokenSize.SpeciesSize(me)),
            Facing = MapFacing.Whole(me.Rotation),
            FacingCompass = Compass(MapFacing.Whole(me.Rotation)),
            Posture = MapMovement.Describe(me.Posture),
            TokensLocked = ctx.Scene.TokensLocked,
            MeleeReach = MeleeReach.Clamp(reach),
            MeleeReachMeters = MeleeReach.Meters(reach),
            Sees = seen.OrderBy(s => s.Meters).ToList(),
            LastSeen = markers.OrderBy(m => m.SecondsAgo).ThenBy(m => m.Meters).ToList(),
            Doors = doors.OrderBy(d => d.Meters).ToList(),
            Lights = lights,
            Hazards = hazards,
            Movement = movement,
            LightHere = rules?.LightAt(me).ToString(),
            SeesInHere = rules?.SeesIn.ToString()
        };
    }

    /// <summary>
    /// Whether NPC <paramref name="npcId"/> sees character <paramref name="targetId"/>'s token now; null
    /// when the map can't say (no map up, or either has no token).
    /// </summary>
    /// <exception cref="Csla.Security.SecurityException">The caller isn't the table's agent or GM.</exception>
    public async Task<bool?> SeesAsync(Guid tableId, int npcId, int targetId)
    {
        await RequireAgentOrGmAsync(tableId);
        var ctx = await LoadAsync(tableId);
        if (ctx?.TokenOf(targetId) is not { } target || ctx.TokenOf(npcId) == null)
            return null;
        return (await SightAsync(ctx, npcId))?.Eye.Sees.Contains(target.Id);
    }

    /// <summary>
    /// Where NPC <paramref name="npcId"/> would face for an agent's <c>turn</c> (design/BATTLE_MAP.md
    /// "Facing (stage 13)"): <paramref name="facing"/> degrees clockwise from north, or toward character
    /// <paramref name="towardId"/>: toward its token if the NPC sees it, toward where it last saw it if
    /// it has lost sight of it; never toward one it hasn't seen (nor saying where that one is). Refused
    /// without a map or a token, while the GM has locked tokens, and in combat for an NPC that can't act.
    /// </summary>
    /// <exception cref="Csla.Security.SecurityException">The caller isn't the table's agent or GM.</exception>
    public async Task<NpcTurnPlan> PlanTurnAsync(Guid tableId, int npcId, string npcName, double? facing, int? towardId)
    {
        await RequireAgentOrGmAsync(tableId);
        var ctx = await LoadAsync(tableId);
        if (ctx == null)
            return new NpcTurnPlan { Refusal = "There is no battle map up at this table." };
        if (ctx.TokenOf(npcId) is not { } me)
            return new NpcTurnPlan { Refusal = $"{npcName} has no token on the map: the GM places it." };
        if (ctx.Scene.TokensLocked)
            return new NpcTurnPlan { Refusal = SceneMessages.TokensLocked };
        if (ctx.Table.IsInCombat && me.Character is { } who && MapMovement.CannotActReason(who) is { } cannotAct)
            return new NpcTurnPlan { Refusal = $"{cannotAct}: {npcName} can't turn this round." };
        var from = MapFacing.Of(me);
        if (towardId is { } targetId)
        {
            if (targetId == npcId)
                return new NpcTurnPlan { Refusal = $"{npcName} can't face itself." };
            var target = ctx.TokenOf(targetId);
            var targetName = target != null ? NameOf(target) : $"character {targetId}";
            var sight = await SightAsync(ctx, npcId);
            var self = ctx.Footprint(me);
            MapPoint at;
            string toward;
            if (target != null && sight != null && sight.Eye.Sees.Contains(target.Id))
            {
                at = ctx.Footprint(target).Center;
                toward = $"toward {targetName}";
            }
            else if (target != null && sight?.LastSeen.FirstOrDefault(r => r.TokenId == target.Id && !r.Visible) is { } marker)
            {
                at = new MapPoint(marker.X * ctx.Mps, marker.Y * ctx.Mps);
                toward = $"toward where it last saw {targetName}";
            }
            else
            {
                return new NpcTurnPlan
                {
                    Refusal = $"{npcName} doesn't see {targetName} and hasn't seen it on this map (get_surroundings lists what it sees)."
                };
            }
            // Standing on the spot: it keeps facing the way it does
            var bearing = at.DistanceTo(self.Center) < MapGeometry.Epsilon ? from : Bearing(self.Center, at);
            return new NpcTurnPlan { TokenId = me.Id, From = from, Facing = bearing, Toward = toward };
        }
        if (facing is not { } degrees || !double.IsFinite(degrees))
            return new NpcTurnPlan { Refusal = "Say which way to face: degrees (clockwise from north), a compass point, or toward a character." };
        return new NpcTurnPlan { TokenId = me.Id, From = from, Facing = MapFacing.Normalize(degrees) };
    }

    /// <summary>
    /// NPC <paramref name="npcId"/>'s token for an agent's <c>set_posture</c> (stage 21) and how it stands now; a refusal
    /// without a map or a token, while the GM has locked tokens, and in combat for an NPC that can't act (as
    /// <see cref="TokenPostureSetter"/> refuses them).
    /// </summary>
    /// <exception cref="Csla.Security.SecurityException">The caller isn't the table's agent or GM.</exception>
    public async Task<NpcPosturePlan> PlanPostureAsync(Guid tableId, int npcId, string npcName)
    {
        await RequireAgentOrGmAsync(tableId);
        var ctx = await LoadAsync(tableId);
        if (ctx == null)
            return new NpcPosturePlan { Refusal = "There is no battle map up at this table." };
        if (ctx.TokenOf(npcId) is not { } me)
            return new NpcPosturePlan { Refusal = $"{npcName} has no token on the map: the GM places it." };
        if (ctx.Scene.TokensLocked)
            return new NpcPosturePlan { Refusal = SceneMessages.TokensLocked };
        if (ctx.Table.IsInCombat && me.Character is { } who && MapMovement.CannotActReason(who) is { } cannotAct)
            return new NpcPosturePlan { Refusal = $"{cannotAct}: {npcName} can't change posture this round." };
        return new NpcPosturePlan { TokenId = me.Id, Posture = me.Posture, InCombat = ctx.Table.IsInCombat };
    }

    /// <summary>
    /// NPC <paramref name="npcId"/>'s token and the door it would set for an agent's <c>set_door</c>: the door
    /// <paramref name="doorId"/> names, else the nearest one it can reach (edge to edge, as get_surroundings lists
    /// them). The door must be one the NPC sees now (get_surroundings' Doors; a secret door counts: NPCs are the
    /// GM's and know what is hidden), its token must reach it (<see cref="DoorSetter.Reach"/> with
    /// <see cref="DoorSetter.ReachMeters"/>: near enough, nothing that stops movement in between), it must not be
    /// locked (only the GM unlocks doors) and token movement must not be locked; in combat an NPC that can't act
    /// is refused, as for a turn or a posture. A door already in <paramref name="state"/> comes back with
    /// <see cref="NpcDoorPlan.AlreadyInState"/> (the agent says so; nothing changes).
    /// </summary>
    /// <exception cref="Csla.Security.SecurityException">The caller isn't the table's agent or GM.</exception>
    public async Task<NpcDoorPlan> PlanDoorAsync(Guid tableId, int npcId, string npcName, MapDoorState state, Guid? doorId)
    {
        await RequireAgentOrGmAsync(tableId);
        var ctx = await LoadAsync(tableId);
        if (ctx == null)
            return new NpcDoorPlan { Refusal = "There is no battle map up at this table." };
        if (ctx.TokenOf(npcId) is not { } me)
            return new NpcDoorPlan { Refusal = $"{npcName} has no token on the map: the GM places it." };
        if (ctx.Scene.TokensLocked)
            return new NpcDoorPlan { Refusal = SceneMessages.TokensLocked };
        if (ctx.Table.IsInCombat && me.Character is { } who && MapMovement.CannotActReason(who) is { } cannotAct)
            return new NpcDoorPlan { Refusal = $"{cannotAct}: {npcName} can't open or close doors this round." };

        var sight = await SightAsync(ctx, npcId);
        var mps = ctx.Mps;
        // A door counts when the NPC sees it now (get_surroundings' rule: a point either side of it in its sight)
        MapWall? Seen(MapWall wall) =>
            wall.Door != DoorKind.None && sight != null && SeesDoor(sight.Eye, wall, mps) ? wall : null;
        // The door's stored setting, for the reach check and its state
        MapWallDto? Stored(MapWall wall) =>
            ctx.Scene.Document.Walls.FirstOrDefault(w => w.Id.ToString() == wall.Id);

        MapWall door;
        MapWallDto setting;
        if (doorId is { } id)
        {
            var named = ctx.Walls.FirstOrDefault(w => w.Id == id.ToString());
            if (named is null || Seen(named) is null)
                return new NpcDoorPlan
                {
                    Refusal = $"{npcName} doesn't see that door (get_surroundings lists the doors it sees)."
                };
            if (Stored(named) is not { } stored)
                return new NpcDoorPlan { Refusal = WallMessages.DoorGone };
            door = named;
            setting = stored;
            // Its token must reach the named door too: too far, or a wall in between, refuse it
            switch (DoorSetter.Reach(ctx.Scene.Document, setting, me))
            {
                case DoorSetter.DoorReach.TooFar:
                    return new NpcDoorPlan
                    {
                        Refusal = $"{npcName} is too far from that door: its edge must be within {DoorSetter.ReachMeters} m of it."
                    };
                case DoorSetter.DoorReach.Blocked:
                    return new NpcDoorPlan { Refusal = $"{npcName} can't reach that door: something is in the way." };
            }
        }
        else
        {
            // The nearest door it can reach, edge to edge
            var self = ctx.Footprint(me);
            MapWall? nearest = null;
            MapWallDto? nearestSetting = null;
            var nearestMeters = double.MaxValue;
            foreach (var wall in ctx.Walls)
            {
                if (Seen(wall) is null || Stored(wall) is not { } stored ||
                    DoorSetter.Reach(ctx.Scene.Document, stored, me) != DoorSetter.DoorReach.Reachable)
                    continue;
                var middle = (wall.A + wall.B) * 0.5;
                var meters = Math.Max(0, self.Center.DistanceTo(middle) - self.Radius);
                if (meters < nearestMeters)
                    (nearest, nearestSetting, nearestMeters) = (wall, stored, meters);
            }
            if (nearest is null || nearestSetting is null)
                return new NpcDoorPlan
                {
                    Refusal = $"{npcName} can't reach any door: none it sees is within reach (get_surroundings lists them; move closer)."
                };
            door = nearest;
            setting = nearestSetting;
        }

        if (setting.DoorState == MapDoorState.Locked)
            return new NpcDoorPlan
            {
                Refusal = door.Door == DoorKind.Shutter ? WallMessages.ShuttersBarred : "The door is locked: only the GM can unlock it."
            };
        return new NpcDoorPlan
        {
            TokenId = me.Id,
            DoorId = setting.Id,
            State = state,
            AlreadyInState = setting.DoorState == state
        };
    }

    /// <summary>
    /// The way NPC <paramref name="npcId"/> would go for <paramref name="request"/> (design/BATTLE_MAP.md
    /// "Built (stage 10)"): a straight line, else round walls and closed doors (<see cref="MapPathfinding"/>);
    /// toward a character it sees, into melee reach (a free square it sees the target from); toward one
    /// it has lost sight of, to where it last saw it. In combat the way stops where the round's movement
    /// ends unless a sprint (<paramref name="request"/>'s policy, if <paramref name="sprintRefusal"/> says
    /// the NPC can take it) allows more; at most <see cref="NpcMoveRequest.MaxMeters"/>.
    /// </summary>
    /// <param name="sprintRefusal">Why the NPC can't take a sprint now, or null when it can.</param>
    /// <param name="reach">How far its melee reaches, a range value (stage 17: the longest of its melee weapons; 1
    /// unarmed): toward a character it sees, it stops within this, edge to edge.</param>
    /// <exception cref="Csla.Security.SecurityException">The caller isn't the table's agent or GM.</exception>
    public async Task<NpcMovePlan> PlanMoveAsync(Guid tableId, int npcId, string npcName, NpcMoveRequest request,
        Func<SprintKind, string?> sprintRefusal, int reach = GameRules.MeleeReach)
    {
        await RequireAgentOrGmAsync(tableId);
        var ctx = await LoadAsync(tableId);
        if (ctx == null)
            return new NpcMovePlan { Refusal = "There is no battle map up at this table." };
        if (ctx.TokenOf(npcId) is not { } me)
            return new NpcMovePlan { Refusal = $"{npcName} has no token on the map: the GM places it." };
        if (ctx.Scene.TokensLocked)
            return new NpcMovePlan { Refusal = SceneMessages.TokensLocked };
        var inCombat = ctx.Table.IsInCombat;
        if (inCombat && me.Character is { } who && MapMovement.CannotActReason(who) is { } cannotAct)
            return new NpcMovePlan { Refusal = $"{cannotAct}: {npcName} can't move this round." };

        var mps = ctx.Mps;
        var self = ctx.Footprint(me);
        MapPathGoal goal;
        string destination;
        var towardSeen = false;
        string? targetName = null;
        MapFootprint targetAt = default;
        // Another character's token where the NPC would stand (the target's too: it never ends on it)
        var others = ctx.Tokens.Where(t => t.Id != me.Id && t.Kind == SceneTokenKind.Character).ToList();
        SceneTokenDto? StandingIn(MapPoint p) => others.FirstOrDefault(t =>
        {
            var o = ctx.Footprint(t);
            return o.Center.DistanceTo(p) < o.Radius + self.Radius - MapMovement.ToleranceMeters;
        });
        bool Free(MapPoint p) => StandingIn(p) == null;
        if (request.TowardCharacterId is { } targetId)
        {
            if (targetId == npcId)
                return new NpcMovePlan { Refusal = $"{npcName} can't move toward itself." };
            var target = ctx.TokenOf(targetId);
            var sight = await SightAsync(ctx, npcId);
            targetName = target != null ? NameOf(target) : $"character {targetId}";
            if (target != null && sight != null && sight.Eye.Sees.Contains(target.Id))
            {
                targetAt = ctx.Footprint(target);
                var reachMeters = MeleeReach.Meters(reach);
                var walls = ctx.Walls;
                var size = self;
                var at = targetAt;
                goal = new MapPathGoal
                {
                    Point = targetAt.Center,
                    AcceptRadius = reachMeters + self.Radius + targetAt.Radius + MapGeometry.Epsilon,
                    Accept = p =>
                    {
                        var here = size with { Center = p };
                        return MeleeReach.InReach(MapGeometry.Distance(here, at), reach)
                            && Free(p)
                            && MapGeometry.HasLineOfSight(here, at, walls);
                    },
                    // Stage 17: reach is distance only, so on large squares (over about 2.25 m for Range 1) no square's
                    // middle is in reach of a target in the middle of its own; the last step then goes straight
                    // toward the target and stops within reach
                    Approach = from => ReachPoints(from, size.Radius, at, reach)
                };
                if (goal.Accept(self.Center))
                    return new NpcMovePlan { Refusal = $"{npcName} is already within reach of {targetName}." };
                destination = $"toward {targetName}";
                towardSeen = true;
            }
            else if (target != null && sight?.LastSeen.FirstOrDefault(r => r.TokenId == target.Id && !r.Visible) is { } marker)
            {
                var spot = new MapPoint(marker.X * mps, marker.Y * mps);
                if (spot.DistanceTo(self.Center) < MapMovement.ToleranceMeters * 10)
                    return new NpcMovePlan { Refusal = $"{npcName} is where it last saw {targetName}; it isn't there." };
                goal = new MapPathGoal { Point = spot };
                destination = $"toward where it last saw {targetName} ({Ago(Math.Max(0, CharacterChronicle.TableTime(ctx.Table) - marker.GameTime))})";
            }
            else
            {
                return new NpcMovePlan
                {
                    Refusal = $"{npcName} doesn't see {targetName} and hasn't seen it on this map (get_surroundings lists what it sees)."
                };
            }
        }
        else if (request.ToX is { } x && request.ToY is { } y)
        {
            var (cx, cy) = SceneCommand.Clamp(ctx.Scene, x, y);
            var point = new MapPoint(cx * mps, cy * mps);
            // Named only when the NPC sees who it is: an unseen token's square is just taken
            if (StandingIn(point) is { } there)
                return new NpcMovePlan
                {
                    Refusal = (await SightAsync(ctx, npcId))?.Eye.Sees.Contains(there.Id) == true
                        ? $"{NameOf(there)} is there."
                        : "That square is taken."
                };
            goal = new MapPathGoal { Point = point };
            destination = $"to ({M(cx)}, {M(cy)})";
        }
        else
        {
            return new NpcMovePlan { Refusal = "Say where to: a point (x and y, in squares) or a character to move toward." };
        }
        if (request.MaxMeters is <= 0)
            return new NpcMovePlan { Refusal = "The distance to move must be more than 0 m." };

        // The lair's traps (get_surroundings' Hazards): it steps round the ones that would fire on it, unless
        // told to walk through. Never round one it stands in (an outline through its own position would wall
        // it in, so a token on the trap's edge counts as in) or one an exact-point goal is in (it has to go
        // there); a toward goal's point is the target's own middle and the NPC stops within reach, so its
        // traps keep blocking and it stops at an edge square within reach - if no way is left, the refusal
        // below says so. One that fires only on PCs is the NPCs' side's trap, safe for them. An impassable
        // region (a chasm that hurts who falls in) needs no going round: the ground below keeps it out, and
        // its outline would close the bridge over it.
        var traps = request.ThroughTraps
            ? []
            : MapHazards.InPlay(ctx.Scene.Document)
                .Where(r => MapHazards.HurtsNpcs(r) && r.Terrain != MapTerrain.Impassable
                    && !RegionTriggers.InsideOrEdge(ctx.Scene.Document, r, me.X, me.Y)
                    && (goal.Accept != null
                        || !RegionTriggers.Inside(ctx.Scene.Document, r, goal.Point.X / mps, goal.Point.Y / mps)))
                .ToList();
        // Their outlines block movement the way walls do (a trap is not seen, so it blocks no sight)
        var pathWalls = traps.Count == 0
            ? ctx.Walls
            : [.. ctx.Walls, .. traps.SelectMany(t => MapHazards.Outline(t, mps))];

        // Impassable ground stops the NPC as it stops a player's token: the way goes round it
        var ground = MapGround.Of(ctx.Scene.Document);
        var search = MapPathfinding.Search(self.Center, goal, pathWalls, mps, ctx.Width, ctx.Height, ground: ground);
        if (search.Path is not { } path)
        {
            // The search gave up (the map is too big for it to look round): "no way" isn't certain, and the
            // traps may not be what's in the way - check this before the trap-specific answer below
            if (search.GaveUp)
                return new NpcMovePlan { Refusal = $"The way there is too long to work out: move {npcName} closer first (in steps)." };
            // Through the traps: is there a way at all? Then the traps are what's in the way, and saying so
            // is better than "walls are in the way"
            var through = traps.Count > 0
                ? MapPathfinding.FindPath(self.Center, goal, ctx.Walls, mps, ctx.Width, ctx.Height, ground: ground)
                : null;
            if (through != null)
            {
                var crossed = RegionTriggers.Crossings(ctx.Scene.Document, ToSquares(through, mps))
                    .Select(c => c.Region)
                    .Where(traps.Contains)
                    .Select(r => r.Name is { Length: > 0 } name ? name : "a trap")
                    .Distinct()
                    .ToList();
                if (crossed.Count == 0)
                    crossed.Add("a trap"); // the way round is blocked by a trap's outline it only grazes
                return new NpcMovePlan
                {
                    Refusal = $"{npcName} can't get {destination} without setting off " +
                              $"{string.Join(" and ", crossed)}; throughTraps: true walks through them anyway."
                };
            }
            // Would it get there with the doors it sees open? Then a closed door is in the way (a door
            // it doesn't see, a secret one above all, stays shut: the answer mustn't give it away)
            var eye = (await SightAsync(ctx, npcId))?.Eye;
            var opened = ctx.Walls.Select(w => w.Door != DoorKind.None && eye != null && SeesDoor(eye, w, mps)
                ? w with { DoorState = DoorState.Open } : w).ToList();
            var throughDoor = MapPathfinding.FindPath(self.Center, goal, opened, mps, ctx.Width, ctx.Height, ground: ground) != null;
            if (!throughDoor && !ground.IsOpen)
            {
                bool OverIt(IReadOnlyList<MapWall> walls) =>
                    MapPathfinding.FindPath(self.Center, goal, walls, mps, ctx.Width, ctx.Height) != null;
                var why = OverIt(ctx.Walls) ? "the ground in the way can't be crossed"
                    : OverIt(opened) ? "there is ground that can't be crossed and a closed door in the way"
                    : null;
                if (why != null)
                    return new NpcMovePlan
                    {
                        Refusal = towardSeen
                            ? $"{npcName} can't get within reach of {targetName}: {why}."
                            : $"{npcName} can't get there: {why}."
                    };
            }
            return new NpcMovePlan
            {
                Refusal = throughDoor
                    ? $"{npcName} can't get there: a closed door is in the way (the GM opens doors)."
                    : towardSeen
                        ? $"{npcName} can't get within reach of {targetName}: no free square in reach of it that it can get to."
                        : $"{npcName} can't find a way there: walls are in the way."
            };
        }

        var squares = ToSquares(path, mps);
        var (wanted, difficultWay) = MapMovement.Measure(ctx.Scene.Document, squares);
        var want = Math.Min(wanted, request.MaxMeters ?? wanted);

        // Stage 21: a prone NPC crawls (1 m a round) and takes no sprint
        var prone = me.Posture == TokenPosture.Prone;
        // How far the round lets it go (in combat), with the sprint it takes for it
        (SprintKind? Sprint, double Budget, string? Note, TokenRoundSprint Allowance) Allow(bool difficult)
        {
            double Left(TokenRoundSprint s) => MapMovement.LimitMeters(s, difficult, prone) - me.MovedThisRound;
            if (!inCombat || want <= Left(me.RoundSprint) + MapMovement.ToleranceMeters)
                return (null, want, null, me.RoundSprint);
            if (prone)
                return (null, Math.Min(want, Left(me.RoundSprint)),
                    $"it is prone: crawling allows {GameRules.CrawlMetersPerRound} m a round and no sprint; set_posture Standing first (an action)",
                    me.RoundSprint);
            var candidates = (request.Sprint switch
            {
                NpcSprintPolicy.None => [],
                NpcSprintPolicy.FullRound => new[] { SprintKind.Sprint, SprintKind.FullRound },
                _ => [SprintKind.Sprint]
            }).Where(k => MapMovement.From(k) > me.RoundSprint).ToList();
            string? note = null;
            var payable = new List<SprintKind>();
            foreach (var kind in candidates)
            {
                if (sprintRefusal(kind) is { } refusal)
                    note ??= refusal;
                else
                    payable.Add(kind);
            }
            // The lowest sprint that allows the whole way; else the highest it can take, to get nearer
            SprintKind? chosen = null;
            var fitting = payable.Where(k => want <= Left(MapMovement.From(k)) + MapMovement.ToleranceMeters).ToList();
            if (fitting.Count > 0)
                chosen = fitting[0];
            else if (payable.Count > 0)
                chosen = payable[^1];
            if (request.Sprint == NpcSprintPolicy.None)
                note = "it doesn't sprint (sprint: none)";
            var allowance = chosen is { } taken ? MapMovement.From(taken) : me.RoundSprint;
            var budget = Math.Min(want, Left(allowance));
            // Not asked for, but a full-round sprint would take it further: say so
            if (budget < want - MapMovement.ToleranceMeters && request.Sprint == NpcSprintPolicy.Sprint
                && allowance < TokenRoundSprint.FullRound && sprintRefusal(SprintKind.FullRound) == null)
                note = (note != null ? note + "; " : "") +
                       $"sprint \"fullround\" would allow {MapMovement.LimitMeters(TokenRoundSprint.FullRound, difficult)} m this round";
            return (chosen, budget, note, allowance);
        }

        var difficultRound = me.RoundDifficultTerrain || difficultWay;
        var allowed = Allow(difficultRound);
        if (allowed.Budget <= MapMovement.ToleranceMeters)
            return new NpcMovePlan
            {
                Refusal = $"{npcName} has no movement left this round ({M(me.MovedThisRound)} of " +
                          $"{MapMovement.LimitMeters(allowed.Allowance, difficultRound, prone)} m, " +
                          $"{(prone ? "crawling" : MapMovement.Allows(allowed.Allowance))})" +
                          (allowed.Note != null ? $"; {allowed.Note}" : "") + "."
            };

        IReadOnlyList<MapPoint> way = path;
        var stopsShort = allowed.Budget < wanted - MapMovement.ToleranceMeters;
        if (stopsShort)
            way = MapPathfinding.Cut(path, allowed.Budget, pathWalls, mps, ctx.Width, ctx.Height, Free, ground);
        else if (!Free(path[^1]))
        {
            // The spot it heads for is taken (where it last saw someone): the nearest free square short of it
            way = MapPathfinding.Cut(path, wanted - mps / 2, pathWalls, mps, ctx.Width, ctx.Height, Free, ground);
            stopsShort = true;
        }
        var (meters, difficultPart) = MapMovement.Measure(ctx.Scene.Document, ToSquares(way, mps));
        // The whole way crosses difficult terrain, but the part walked may not: then the round allows more
        if (stopsShort && inCombat && difficultWay && !me.RoundDifficultTerrain && !difficultPart)
        {
            var easier = Allow(difficult: false);
            if (easier.Budget > allowed.Budget + MapMovement.ToleranceMeters)
            {
                var longer = MapPathfinding.Cut(path, easier.Budget, pathWalls, mps, ctx.Width, ctx.Height, Free, ground);
                var measured = MapMovement.Measure(ctx.Scene.Document, ToSquares(longer, mps));
                if (!measured.Difficult && measured.Meters > meters + MapMovement.ToleranceMeters)
                {
                    (way, meters, difficultPart, allowed) = (longer, measured.Meters, false, easier);
                    stopsShort = meters < wanted - MapMovement.ToleranceMeters;
                }
            }
        }
        if (meters <= MapMovement.ToleranceMeters)
            return new NpcMovePlan { Refusal = $"{npcName} can't get any nearer from where it stands." };
        // Cut short, it may not need the sprint after all (the move is checked as TokenMover checks it)
        var sprint = allowed.Sprint;
        if (sprint != null && MapMovement.Check(npcName, me.MovedThisRound, meters, me.RoundSprint,
                me.RoundDifficultTerrain || difficultPart, prone).Allowed)
            sprint = null;

        var end = way[^1];
        return new NpcMovePlan
        {
            TokenId = me.Id,
            SceneId = ctx.Scene.Id,
            Path = ToSquares(way, mps).Select(p => new MapPoint(p.X, p.Y)).ToList(),
            Meters = meters,
            WantedMeters = wanted,
            Sprint = sprint,
            StopsShort = stopsShort,
            Destination = destination,
            EndsInReach = towardSeen && MeleeReach.InReach(MapGeometry.Distance(self with { Center = end }, targetAt), reach),
            SprintNote = stopsShort ? allowed.Note : null,
            InCombat = inCombat
        };
    }

    /// <summary>
    /// Where a token of <paramref name="radius"/> coming straight from <paramref name="from"/> toward
    /// <paramref name="target"/> would stand within <paramref name="reach"/> of it, edge to edge: at the reach's own
    /// meters (1 m, 4 m), else nearer (half that, then almost touching); none when it is that near already.
    /// </summary>
    public static IEnumerable<MapPoint> ReachPoints(MapPoint from, double radius, MapFootprint target, int reach)
    {
        var away = from - target.Center;
        var distance = from.DistanceTo(target.Center);
        if (distance < MapGeometry.Epsilon)
            yield break;
        var nominal = MapRange.Meters(MeleeReach.Clamp(reach));
        foreach (var gap in new[] { nominal, nominal / 2, MapMovement.ToleranceMeters })
        {
            var centers = radius + target.Radius + gap;
            if (centers >= distance - MapGeometry.Epsilon)
                continue;
            yield return target.Center + away * (centers / distance);
        }
    }

    private static List<(double X, double Y)> ToSquares(IReadOnlyList<MapPoint> path, double mps) =>
        path.Select(p => (p.X / mps, p.Y / mps)).ToList();

    // A door is seen when a point just either side of it, at its middle or a quarter from either end,
    // is in the NPC's sight now (its cells seen: in sight and lit, or near enough in the dark)
    private static bool SeesDoor(SceneEye eye, MapWall door, double mps)
    {
        var along = door.B - door.A;
        if (along.Length < MapGeometry.Epsilon)
            return false;
        var normal = new MapPoint(-along.Y, along.X).Normalized() * (mps * 0.2);
        foreach (var t in new[] { 0.5, 0.25, 0.75 })
        {
            var point = door.A + along * t;
            foreach (var side in new[] { point + normal, point - normal })
                if (eye.VisibleNow.AtSquares(side.X / mps, side.Y / mps) && eye.Sight.Count > 2 && MapGeometry.InPolygon(eye.Sight, side))
                    return true;
        }
        return false;
    }

    private static string NameOf(SceneTokenDto t) =>
        t.Character is { Name: { Length: > 0 } name } ? name : t.Name;

    private static string KindOf(SceneTokenDto t) => t.Kind switch
    {
        SceneTokenKind.Character => t.Character is { IsNpc: true } ? "Npc" : "PlayerCharacter",
        _ => "Object"
    };

    private static double Round(double value) => Math.Round(value, 1);

    private static string M(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>Degrees clockwise from north (up the map; y grows downwards), 0 to 359.</summary>
    public static int Bearing(MapPoint origin, MapPoint to)
    {
        var d = to - origin;
        if (d.Length < MapGeometry.Epsilon)
            return 0;
        var degrees = Math.Atan2(d.X, -d.Y) * 180 / Math.PI;
        return (int)Math.Round((degrees + 360) % 360) % 360;
    }

    /// <summary>The compass point of a bearing: N, NE, E, SE, S, SW, W or NW.</summary>
    public static string Compass(int bearing) =>
        new[] { "N", "NE", "E", "SE", "S", "SW", "W", "NW" }[(int)Math.Round(((bearing % 360) + 360) % 360 / 45.0) % 8];

    /// <summary>"just now", "1 round ago", "5 rounds ago", "2 minutes ago", "3 hours ago".</summary>
    public static string Ago(long seconds)
    {
        if (seconds < GameRules.SecondsPerRound)
            return "just now";
        if (seconds < GameRules.SecondsPerMinute)
        {
            var rounds = seconds / GameRules.SecondsPerRound;
            return rounds == 1 ? "1 round ago" : $"{rounds} rounds ago";
        }
        if (seconds < GameRules.SecondsPerHour)
        {
            var minutes = seconds / GameRules.SecondsPerMinute;
            return minutes == 1 ? "1 minute ago" : $"{minutes} minutes ago";
        }
        var hours = seconds / GameRules.SecondsPerHour;
        return hours == 1 ? "1 hour ago" : $"{hours} hours ago";
    }
}
