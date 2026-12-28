using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Messaging;
using GameMechanics.Security;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

// Walls and doors (design/BATTLE_MAP.md "Built (stage 4b)"): the GM's wall editor on a library map
// (MapWallEditor) and on a scene (SceneWallEditor), doors opened and closed at the table
// (DoorSetter), and the check that stops a player's move at the first wall or closed door
// (MapMoves, used by TokenMover). Each change is a unit of work on the stored document: it is read,
// changed and saved with the version it was read at.

/// <summary>What the GM draws or turns a wall into in the editor; each kind is a preset of the wall's settings.</summary>
public enum WallKind
{
    /// <summary>Stops movement, sight and light.</summary>
    Wall,

    /// <summary>The outline of an object (a pillar, furniture): stops sight and light; movement and the cover it gives are the GM's.</summary>
    Object,

    /// <summary>A door players can see, open and close (unless it's locked).</summary>
    Door,

    /// <summary>A door players don't know is there: a wall to them until the GM reveals it (makes it an ordinary door).</summary>
    SecretDoor,

    /// <summary>Stops movement only: seen and lit through.</summary>
    Window,

    /// <summary>Stops movement and sight; lets light through (stage 12).</summary>
    FrostedWindow,

    /// <summary>
    /// A window with shutters (stage 12, <see cref="MapDoorKind.Shutter"/>): stops movement always; open,
    /// sight and light pass; closed, they don't. Opened and closed as a door is (<see cref="DoorSetter"/>).
    /// </summary>
    ShutteredWindow
}

/// <summary>The refusals and notices of the wall and door commands, for the user.</summary>
public static class WallMessages
{
    public const string WallInTheWay = "A wall is in the way.";
    public const string DoorClosed = "The door is closed.";
    public const string GroundInTheWay = "The ground there can't be crossed.";
    public const string DoorLocked = "The door is locked.";
    public const string ShuttersBarred = "The shutters are barred.";
    public const string DoorGone = "That door is no longer there.";
    public const string WallGone = "That wall is no longer there.";
    public const string NotADoor = "That isn't a door.";
    public const string TooFarFromDoor = "Your character is too far from the door.";
    public const string DoorBehindWall = "Your character can't reach the door from there: something is in the way.";
    public const string NoTokenOnMap = "Your character isn't on the map.";
    public const string OnlyGmLocks = "Only the GM can lock or unlock doors.";
    public const string NoWallPoints = "A wall needs two different points.";
    public static string TooManyWalls => $"A map can have at most {MapWallChanges.MaxWalls} walls.";
}

/// <summary>
/// The changes the wall editor makes to a map document (a library map's or a scene's), in grid
/// squares. Pure: the commands load, call these and save.
/// </summary>
public static class MapWallChanges
{
    /// <summary>The most walls a document holds.</summary>
    public const int MaxWalls = 20000;

    /// <summary>The most points one drawn line has.</summary>
    public const int MaxPoints = 500;

    /// <summary>The kind a wall's settings make it (the editor's choice).</summary>
    public static WallKind KindOf(MapWallDto wall) => wall switch
    {
        { Door: MapDoorKind.Door } => WallKind.Door,
        { Door: MapDoorKind.Secret } => WallKind.SecretDoor,
        { Door: MapDoorKind.Shutter } => WallKind.ShutteredWindow,
        { IsObject: true } => WallKind.Object,
        { Move: not MapWallRestriction.None, Sight: MapWallRestriction.None, Light: MapWallRestriction.None } => WallKind.Window,
        { Move: not MapWallRestriction.None, Sight: not MapWallRestriction.None, Light: MapWallRestriction.None } => WallKind.FrostedWindow,
        _ => WallKind.Wall
    };

    /// <summary>
    /// Makes <paramref name="wall"/> a <paramref name="kind"/>: the kind's preset for Move, Sight,
    /// Light, door and object. A door keeps its state when it stays a door (a secret door revealed
    /// as an ordinary one stays closed or locked; a door made shutters too); cover stays only on an object.
    /// </summary>
    public static void ApplyKind(MapWallDto wall, WallKind kind)
    {
        var wasDoor = wall.Door != MapDoorKind.None;
        wall.Move = MapWallRestriction.Normal;
        wall.Sight = kind == WallKind.Window ? MapWallRestriction.None : MapWallRestriction.Normal;
        wall.Light = kind is WallKind.Window or WallKind.FrostedWindow ? MapWallRestriction.None : MapWallRestriction.Normal;
        wall.IsObject = kind == WallKind.Object;
        wall.Door = DoorOf(kind);
        if (wall.Door == MapDoorKind.None || !wasDoor)
            wall.DoorState = MapDoorState.Closed;
        if (!wall.IsObject)
            wall.Cover = MapWallCover.None;
    }

    /// <summary>The door kind a wall kind is (<see cref="MapDoorKind.None"/> for a wall that isn't one).</summary>
    public static MapDoorKind DoorOf(WallKind kind) => kind switch
    {
        WallKind.Door => MapDoorKind.Door,
        WallKind.SecretDoor => MapDoorKind.Secret,
        WallKind.ShutteredWindow => MapDoorKind.Shutter,
        _ => MapDoorKind.None
    };

    /// <summary>What the GM calls a door of this kind: "Door", "Secret door", "Shutters".</summary>
    public static string DoorName(WallKind kind) => kind switch
    {
        WallKind.SecretDoor => "Secret door",
        WallKind.ShutteredWindow => "Shutters",
        _ => "Door"
    };

    /// <summary>What setting a door of <paramref name="kind"/> to <paramref name="state"/> is: "open the door", "bar the shutters".</summary>
    public static string DoorPhrase(MapDoorKind kind, MapDoorState state) =>
        $"{DoorVerb(kind, state)} the {(kind == MapDoorKind.Shutter ? "shutters" : "door")}";

    /// <summary>What setting a door of <paramref name="kind"/> to <paramref name="state"/> did: "opened the door", "barred the shutters".</summary>
    public static string DoorDone(MapDoorKind kind, MapDoorState state) =>
        $"{DoorVerb(kind, state) switch { "open" => "opened", "close" => "closed", "lock" => "locked", _ => "barred" }} the {(kind == MapDoorKind.Shutter ? "shutters" : "door")}";

    /// <summary>The verb for setting a door to a state: open, close, lock (shutters: bar).</summary>
    public static string DoorVerb(MapDoorKind kind, MapDoorState state) => state switch
    {
        MapDoorState.Open => "open",
        MapDoorState.Locked => kind == MapDoorKind.Shutter ? "bar" : "lock",
        _ => "close"
    };

    /// <summary>A door's state as the GM reads it: "open", "closed", "locked" (shutters: "barred").</summary>
    public static string DoorStateName(MapDoorKind kind, MapDoorState state) => state switch
    {
        MapDoorState.Open => "open",
        MapDoorState.Locked => kind == MapDoorKind.Shutter ? "barred" : "locked",
        _ => "closed"
    };

    /// <summary>Whether players see and use a door of this kind (an ordinary door, or shutters).</summary>
    public static bool PlayersUse(MapDoorKind kind) => kind is MapDoorKind.Door or MapDoorKind.Shutter;

    /// <summary>
    /// Reveals a secret door to the players: it becomes an ordinary door and keeps everything else
    /// (Move, Sight, Light, one-way side, state), except its notice TV (stage 22: kept only while it's secret,
    /// as <see cref="Update"/> does). Anything that isn't a secret door is left as it is.
    /// </summary>
    public static void Reveal(MapWallDto wall)
    {
        if (wall.Door == MapDoorKind.Secret)
        {
            wall.Door = MapDoorKind.Door;
            wall.NoticeTV = null;
        }
    }

    /// <summary>
    /// Adds a drawn line (<paramref name="points"/>: x0, y0, x1, y1, ... in squares) as walls of
    /// <paramref name="kind"/>, one per piece, on layer <paramref name="layerId"/> when the document has it and it takes
    /// walls (<see cref="MapLayers.HoldsWalls"/>: a wall on a hidden overlay counts once it's revealed), otherwise on the
    /// document's Walls layer (made if it has none).
    /// Points are kept on the map; zero-length pieces are skipped. Not <see cref="MapWallDto.Imported"/>:
    /// a re-import keeps them. Throws <see cref="InvalidOperationException"/> (a message for the
    /// user) for fewer than two different points or too many walls.
    /// </summary>
    public static List<MapWallDto> AddLine(MapDocumentDto doc, IReadOnlyList<double> points, WallKind kind, Guid? layerId = null)
    {
        if (points.Count / 2 > MaxPoints)
            throw new InvalidOperationException($"A line can have at most {MaxPoints} points.");
        var corners = new List<MapPointDto>();
        for (int i = 0; i + 1 < points.Count; i += 2)
            corners.Add(OnMap(doc, points[i], points[i + 1]));

        var layer = MapLayers.LayerFor(doc, layerId, MapLayers.HoldsWalls, MapLayerKind.Walls, "Walls", visibleIfNew: false);
        var added = new List<MapWallDto>();
        for (int i = 1; i < corners.Count; i++)
        {
            var a = corners[i - 1];
            var b = corners[i];
            if (Math.Abs(a.X - b.X) < 1e-6 && Math.Abs(a.Y - b.Y) < 1e-6)
                continue;
            var wall = new MapWallDto
            {
                Id = Guid.NewGuid(),
                LayerId = layer.Id,
                A = new MapPointDto { X = a.X, Y = a.Y },
                B = new MapPointDto { X = b.X, Y = b.Y }
            };
            ApplyKind(wall, kind);
            added.Add(wall);
        }
        if (added.Count == 0)
            throw new InvalidOperationException(WallMessages.NoWallPoints);
        if (doc.Walls.Count + added.Count > MaxWalls)
            throw new InvalidOperationException(WallMessages.TooManyWalls);
        doc.Walls.AddRange(added);
        return added;
    }

    /// <summary>
    /// Sets wall <paramref name="settings"/>.Id's settings from <paramref name="settings"/>: Move,
    /// Sight, Light, one-way direction, door kind, object and cover. Its ends, layer and whether it
    /// was imported stay. The door's state changes only if the editor changed it: when
    /// <paramref name="settings"/>' state is still <paramref name="stateEditStartedFrom"/> (what the
    /// door was when the GM picked it), the stored state stays, so an edit doesn't undo a door
    /// opened or closed meanwhile (a wall that isn't a door is Closed). Throws
    /// <see cref="InvalidOperationException"/> when it's gone.
    /// </summary>
    public static MapWallDto Update(MapDocumentDto doc, MapWallDto settings, MapDoorState stateEditStartedFrom)
    {
        var wall = doc.Walls.FirstOrDefault(w => w.Id == settings.Id)
            ?? throw new InvalidOperationException(WallMessages.WallGone);
        wall.Move = Known(settings.Move);
        wall.Sight = Known(settings.Sight);
        wall.Light = Known(settings.Light);
        wall.Direction = Enum.IsDefined(settings.Direction) ? settings.Direction : MapWallDirection.Both;
        wall.Door = Enum.IsDefined(settings.Door) ? settings.Door : MapDoorKind.None;
        if (wall.Door == MapDoorKind.None)
            wall.DoorState = MapDoorState.Closed;
        else if (settings.DoorState != stateEditStartedFrom && Enum.IsDefined(settings.DoorState))
            wall.DoorState = settings.DoorState;
        // A door isn't an object outline
        wall.IsObject = settings.IsObject && wall.Door == MapDoorKind.None;
        wall.Cover = wall.IsObject && Enum.IsDefined(settings.Cover) ? settings.Cover : MapWallCover.None;
        // Stage 22: only a secret door has a notice TV (a revealed one no longer needs finding)
        wall.NoticeTV = wall.Door == MapDoorKind.Secret ? MapSearch.CleanNoticeTV(settings.NoticeTV) : null;
        return wall;
    }

    /// <summary>
    /// A secret door as a player who found it is sent it (stage 22): a copy that is an ordinary door, every other
    /// setting and its state kept, no notice TV; anything else as it is.
    /// </summary>
    public static MapWallDto AsFound(MapWallDto wall) => wall.Door != MapDoorKind.Secret ? wall : new MapWallDto
    {
        Id = wall.Id,
        LayerId = wall.LayerId,
        A = new MapPointDto { X = wall.A.X, Y = wall.A.Y },
        B = new MapPointDto { X = wall.B.X, Y = wall.B.Y },
        Move = wall.Move,
        Sight = wall.Sight,
        Light = wall.Light,
        Direction = wall.Direction,
        Door = MapDoorKind.Door,
        DoorState = wall.DoorState,
        IsObject = wall.IsObject,
        Cover = wall.Cover,
        Imported = wall.Imported
    };

    /// <summary>Takes a wall off the document; false when it was already gone.</summary>
    public static bool Delete(MapDocumentDto doc, Guid wallId) => doc.Walls.RemoveAll(w => w.Id == wallId) > 0;

    private static MapWallRestriction Known(MapWallRestriction value) =>
        Enum.IsDefined(value) ? value : MapWallRestriction.Normal;

    // On the map, to a thousandth of a square
    private static MapPointDto OnMap(MapDocumentDto doc, double x, double y)
    {
        static double One(double value, int size) =>
            double.IsFinite(value) ? Math.Round(Math.Clamp(value, 0, Math.Max(size, 0)), 3) : 0;
        return new MapPointDto { X = One(x, doc.Grid.WidthSquares), Y = One(y, doc.Grid.HeightSquares) };
    }
}

/// <summary>Where a move ends after the walls and the impassable ground, and why it stopped short.</summary>
/// <param name="X">Where the token's middle ends, in squares.</param>
/// <param name="Y">Where the token's middle ends, in squares.</param>
/// <param name="Blocked">A wall, a closed door or impassable ground stopped it.</param>
/// <param name="Reason">Why, for the player (<see cref="WallMessages.WallInTheWay"/>, <see cref="WallMessages.DoorClosed"/> or
/// <see cref="WallMessages.GroundInTheWay"/>).</param>
public sealed record MapMoveResult(double X, double Y, bool Blocked, string? Reason);

/// <summary>A token's move checked against a document's walls and impassable ground (design/BATTLE_MAP.md "Movement").</summary>
public static class MapMoves
{
    /// <summary>
    /// Checks a move along <paramref name="path"/> (squares, from where the token stands) against
    /// the walls and closed doors of <paramref name="doc"/> that stop movement
    /// (<see cref="MapGeometry.PathBlocked"/>, in meters): it ends <see cref="MapGeometry.WallStandoff"/>
    /// short of the first, or of the first impassable ground (<see cref="MapGround"/>) when that comes sooner. A closed
    /// or locked door says the door is closed; any other wall (a secret door too: players don't know it's a door)
    /// that a wall is in the way.
    /// </summary>
    public static MapMoveResult Check(MapDocumentDto doc, IReadOnlyList<(double X, double Y)> path)
    {
        if (path.Count == 0)
            return new MapMoveResult(0, 0, false, null);
        var (walked, reason) = Walk(doc, path);
        return new MapMoveResult(walked[^1].X, walked[^1].Y, reason != null, reason);
    }

    /// <summary>
    /// <see cref="Check"/> for a path of several legs (stage 10: an NPC agent's move round walls): the
    /// part of <paramref name="path"/> (squares) walked, its points up to where the first wall, closed
    /// door or impassable ground stops it (<see cref="MapGeometry.WallStandoff"/> short), and why it stopped (null: it didn't).
    /// </summary>
    public static (List<(double X, double Y)> Walked, string? Reason) Walk(MapDocumentDto doc, IReadOnlyList<(double X, double Y)> path)
    {
        if (path.Count < 2)
            return (path.ToList(), null);
        var mps = MapWallMapping.MetersPerSquare(doc);
        var meters = path.Select(p => new MapPoint(p.X * mps, p.Y * mps)).ToList();
        var check = MapGeometry.PathBlocked(meters, MapWallMapping.ToGeometry(doc));
        var ground = MapGround.Of(doc).Check(meters);
        if (ground.Blocked && (!check.Blocked || ground.ReachableMeters < check.ReachableMeters))
        {
            var upTo = path.Take(ground.SegmentIndex + 1).ToList();
            upTo.Add((ground.Reachable.X / mps, ground.Reachable.Y / mps));
            return (upTo, WallMessages.GroundInTheWay);
        }
        if (!check.Blocked)
            return (path.ToList(), null);
        var walked = path.Take(check.SegmentIndex + 1).ToList();
        walked.Add((check.Reachable.X / mps, check.Reachable.Y / mps));
        return (walked, check.Wall?.Door == DoorKind.Door ? WallMessages.DoorClosed : WallMessages.WallInTheWay);
    }
}

/// <summary>
/// The wall editor on a library map (design/BATTLE_MAP.md "Built (stage 4b)"): its owner (a game
/// master) or an administrator adds a drawn line of walls, changes a wall's settings or deletes it.
/// Scenes already made from the map keep their own walls.
/// </summary>
[Serializable]
public class MapWallEditor : CommandBase<MapWallEditor>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(MapWallEditor), new MapAccessRule(Csla.Rules.AuthorizationActions.EditObject));
    }

    public static readonly PropertyInfo<int> ChangedProperty = RegisterProperty<int>(nameof(Changed));
    /// <summary>How many walls were added, changed or deleted.</summary>
    public int Changed
    {
        get => ReadProperty(ChangedProperty);
        private set => LoadProperty(ChangedProperty, value);
    }

    /// <summary>Adds a drawn line (x0, y0, x1, y1, ... in squares) as walls of <paramref name="kind"/>.</summary>
    [Execute]
    private Task ExecuteAsync(int mapId, double[] points, WallKind kind, [Inject] IMapDal mapDal, [Inject] IUnitOfWork unitOfWork) =>
        ChangeAsync(mapId, doc => MapWallChanges.AddLine(doc, points ?? [], kind).Count, mapDal, unitOfWork);

    /// <summary>Adds a drawn line as walls of <paramref name="kind"/> on layer <paramref name="layerId"/> (stage 6; the Walls layer if it doesn't take walls).</summary>
    [Execute]
    private Task ExecuteAsync(int mapId, double[] points, WallKind kind, Guid layerId, [Inject] IMapDal mapDal, [Inject] IUnitOfWork unitOfWork) =>
        ChangeAsync(mapId, doc => MapWallChanges.AddLine(doc, points ?? [], kind, layerId).Count, mapDal, unitOfWork);

    /// <summary>Changes a wall's settings (<see cref="MapWallChanges.Update"/>; the door state only if the editor changed it).</summary>
    [Execute]
    private Task ExecuteAsync(int mapId, MapWallSettings settings, [Inject] IMapDal mapDal, [Inject] IUnitOfWork unitOfWork) =>
        ChangeAsync(mapId, doc => { MapWallChanges.Update(doc, settings.ToWall(), settings.StateEditStartedFrom); return 1; }, mapDal, unitOfWork);

    /// <summary>Deletes a wall (one already gone does nothing).</summary>
    [Execute]
    private Task ExecuteAsync(int mapId, Guid wallId, [Inject] IMapDal mapDal, [Inject] IUnitOfWork unitOfWork) =>
        ChangeAsync(mapId, doc => MapWallChanges.Delete(doc, wallId) ? 1 : 0, mapDal, unitOfWork);

    private async Task ChangeAsync(int mapId, Func<MapDocumentDto, int> change, IMapDal mapDal, IUnitOfWork unitOfWork)
    {
        Changed = await unitOfWork.RunAsync(async () =>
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
            var changed = change(map.Document);
            // Saved with the version it was read at, in the same unit of work
            if (changed > 0)
                await mapDal.SaveMapAsync(map);
            return changed;
        });
    }
}

/// <summary>
/// The wall editor on one of a table's scenes: the table's game master adds, changes or deletes the
/// scene's own walls and doors (the library map it came from doesn't change), then the table's map
/// views redraw (<see cref="MapUpdateKind.WallsChanged"/>).
/// </summary>
[Serializable]
public class SceneWallEditor : CommandBase<SceneWallEditor>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(SceneWallEditor), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    public static readonly PropertyInfo<int> ChangedProperty = RegisterProperty<int>(nameof(Changed));
    /// <summary>How many walls were added, changed or deleted.</summary>
    public int Changed
    {
        get => ReadProperty(ChangedProperty);
        private set => LoadProperty(ChangedProperty, value);
    }

    /// <summary>Adds a drawn line (x0, y0, x1, y1, ... in squares) as walls of <paramref name="kind"/>.</summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int sceneId, double[] points, WallKind kind,
        [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork, [Inject(AllowNull = true)] IMapUpdateService? updates) =>
        ChangeAsync(tableId, sceneId, doc => MapWallChanges.AddLine(doc, points ?? [], kind).Count, sceneDal, unitOfWork, updates);

    /// <summary>Adds a drawn line as walls of <paramref name="kind"/> on layer <paramref name="layerId"/> (stage 6; the Walls layer if it doesn't take walls).</summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int sceneId, double[] points, WallKind kind, Guid layerId,
        [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork, [Inject(AllowNull = true)] IMapUpdateService? updates) =>
        ChangeAsync(tableId, sceneId, doc => MapWallChanges.AddLine(doc, points ?? [], kind, layerId).Count, sceneDal, unitOfWork, updates);

    /// <summary>Changes a wall's settings (<see cref="MapWallChanges.Update"/>): a secret door revealed, a door's state only if the editor changed it...</summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int sceneId, MapWallSettings settings,
        [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork, [Inject] ISceneExplorationDal explorationDal,
        [Inject(AllowNull = true)] IMapUpdateService? updates, [Inject(AllowNull = true)] SceneVisionCache? visionCache)
    {
        // Stage 22: a door made secret again is hidden anew: what players' characters found of it on this scene is
        // forgotten (only this scene's: scenes made from one library map share wall ids)
        var secretAgain = false;
        return ChangeAsync(tableId, sceneId, doc =>
        {
            var before = doc.Walls.FirstOrDefault(w => w.Id == settings.Id)?.Door;
            var wall = MapWallChanges.Update(doc, settings.ToWall(), settings.StateEditStartedFrom);
            secretAgain = before is { } was && was != MapDoorKind.Secret && wall.Door == MapDoorKind.Secret;
            return 1;
        }, sceneDal, unitOfWork, updates, async () =>
        {
            if (secretAgain)
                await SceneFinds.ForgetAsync(explorationDal, unitOfWork, visionCache, sceneId, SceneFindKind.Door, [settings.Id]);
        });
    }

    /// <summary>Deletes a wall (one already gone does nothing).</summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int sceneId, Guid wallId,
        [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork, [Inject(AllowNull = true)] IMapUpdateService? updates) =>
        ChangeAsync(tableId, sceneId, doc => MapWallChanges.Delete(doc, wallId) ? 1 : 0, sceneDal, unitOfWork, updates);

    private async Task ChangeAsync(Guid tableId, int sceneId, Func<MapDocumentDto, int> change,
        ISceneDal sceneDal, IUnitOfWork unitOfWork, IMapUpdateService? updates, Func<Task>? afterSave = null)
    {
        Changed = await unitOfWork.RunAsync(async () =>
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
            var changed = change(scene.Document);
            if (changed > 0)
            {
                await sceneDal.SaveSceneDocumentAsync(scene);
                if (afterSave != null)
                    await afterSave();
            }
            return changed;
        });
        if (Changed > 0)
            SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.WallsChanged, SceneId = sceneId });
    }
}

/// <summary>
/// Opens, closes, locks or unlocks a door on the table's active scene (design/BATTLE_MAP.md "Server
/// shape"), or a shuttered window's shutters (stage 12: "locked" bars them). The table's game master
/// sets any door (a secret one too) to any state. A player opens or closes an ordinary door, or
/// shutters, that isn't locked, while token movement isn't locked, when one of
/// their tokens can reach it (<see cref="Reach"/>: its edge within <see cref="ReachMeters"/> and no
/// wall in between). The table's NPC agent opens or closes a door for one of its NPCs' tokens
/// (<c>set_door</c>, design/NPC_AGENT_MCP.md stage 6): it passes the token id, and the command checks
/// that token is an NPC token of the table and re-checks reach, locked and tokens locked inside its
/// unit of work; a secret door counts (NPCs are the GM's and know what is hidden). Opening or closing
/// is free, as it is for players; locking is the GM's alone. The state is the scene's own, set in
/// place (<see cref="ISceneDal.SetDoorStateAsync"/>); the table's map views redraw.
/// </summary>
[Serializable]
public class DoorSetter : CommandBase<DoorSetter>
{
    /// <summary>How near a player's token's edge must be to a door to open or close it, in meters.</summary>
    public const double ReachMeters = 1.5;

    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(DoorSetter), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.Member, criteriaIndex: 0));
    }

    public static readonly PropertyInfo<MapDoorState> StateProperty = RegisterProperty<MapDoorState>(nameof(State));
    /// <summary>The door's state afterwards.</summary>
    public MapDoorState State
    {
        get => ReadProperty(StateProperty);
        private set => LoadProperty(StateProperty, value);
    }

    [Execute]
    private async Task ExecuteAsync(Guid tableId, Guid doorId, MapDoorState state,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork, [Inject] ApplicationContext applicationContext,
        [Inject(AllowNull = true)] IMapUpdateService? updates, [Inject(AllowNull = true)] ISceneExplorationDal? explorationDal)
    {
        if (!Enum.IsDefined(state))
            throw new ArgumentOutOfRangeException(nameof(state));
        var isGm = await AccessChecks.IsTableGameMasterAsync(applicationContext, tableId);
        var user = applicationContext.User;
        var (sceneId, changed) = await unitOfWork.RunAsync(async () =>
        {
            var scene = await SceneCommand.ActiveSceneAsync(tableId, tableDal, sceneDal);
            var door = scene.Document.Walls.FirstOrDefault(w => w.Id == doorId);
            if (isGm)
            {
                if (door == null)
                    throw new InvalidOperationException(WallMessages.DoorGone);
                if (door.Door == MapDoorKind.None)
                    throw new InvalidOperationException(WallMessages.NotADoor);
            }
            else
            {
                // A secret door isn't there for players: the same answer as no door at all (unless their
                // character, or with Shared vision the party, found it by searching: stage 22); nor is a
                // door on a layer out of play or a GM layer (stage 6). Shutters (stage 12) are used as
                // doors are
                if (door == null || !MapLayers.DoorShownToPlayers(scene.Document, door.LayerId))
                    throw new InvalidOperationException(WallMessages.DoorGone);
                if (!MapWallChanges.PlayersUse(door.Door))
                {
                    var found = door.Door == MapDoorKind.Secret && explorationDal != null
                        && SceneFinds.Of(await explorationDal.GetFindsAsync(scene.Id))
                            .Known(await OwnCharactersAsync(tableDal, tableId, user), scene.VisionMode == SceneVisionMode.Shared, SceneFindKind.Door)
                            .Contains(door.Id);
                    if (!found)
                        throw new InvalidOperationException(WallMessages.DoorGone);
                }
                if (state == MapDoorState.Locked)
                    throw new InvalidOperationException(WallMessages.OnlyGmLocks);
                if (door.DoorState == MapDoorState.Locked)
                    throw new InvalidOperationException(door.Door == MapDoorKind.Shutter ? WallMessages.ShuttersBarred : WallMessages.DoorLocked);
                // Doors are part of moving about: locked token movement holds them too
                if (scene.TokensLocked)
                    throw new InvalidOperationException(SceneMessages.TokensLocked);
                var mine = (await sceneDal.GetTokensAsync(scene.Id)).Where(t => AccessChecks.IsOwnToken(user, t)).ToList();
                if (mine.Count == 0)
                    throw new InvalidOperationException(WallMessages.NoTokenOnMap);
                var reach = mine.Select(t => Reach(scene.Document, door, t)).ToList();
                if (!reach.Contains(DoorReach.Reachable))
                    throw new InvalidOperationException(reach.Contains(DoorReach.Blocked) ? WallMessages.DoorBehindWall : WallMessages.TooFarFromDoor);
            }
            if (door.DoorState == state)
                return (scene.Id, false);
            // One field in place (the document's version is for the editor's changes)
            await sceneDal.SetDoorStateAsync(scene.Id, doorId, state);
            return (scene.Id, true);
        });
        State = state;
        if (changed)
            SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.WallsChanged, SceneId = sceneId });
    }

    /// <summary>
    /// Opens or closes a door for one of the table's NPCs' tokens (design/NPC_AGENT_MCP.md stage 6;
    /// <c>set_door</c>, done at once as a move or a turn is): the caller must be the table's NPC agent
    /// (<see cref="ThreaPrincipal.AgentTableId"/>), and <paramref name="npcTokenId"/> its NPC's token. The
    /// token is checked inside the unit of work - an NPC token on the table's active scene - and reach,
    /// the door's lock state and tokens locked are re-checked there too (the plan read them moments
    /// before). A secret door counts (NPCs are the GM's and know what is hidden); locking stays the
    /// GM's alone (<see cref="WallMessages.OnlyGmLocks"/>). The type rule is the players'
    /// (<see cref="TableAccess.Member"/>, the table's agent included): this overload is what lets the
    /// agent run, and the player path above never does (an agent has no token of its own,
    /// <see cref="AccessChecks.IsOwnToken"/>). Publishes the same <see cref="MapUpdateKind.WallsChanged"/>.
    /// </summary>
    [Execute]
    private async Task ExecuteAsync(Guid tableId, Guid doorId, MapDoorState state, Guid npcTokenId,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork,
        [Inject] ApplicationContext applicationContext,
        [Inject(AllowNull = true)] IMapUpdateService? updates)
    {
        if (!Enum.IsDefined(state))
            throw new ArgumentOutOfRangeException(nameof(state));
        if (state == MapDoorState.Locked)
            throw new InvalidOperationException(WallMessages.OnlyGmLocks);
        if (ThreaPrincipal.AgentTableId(applicationContext.User) != tableId)
            throw new Csla.Security.SecurityException("Only the table's NPC agent opens or closes doors for its NPCs.");
        var sceneId = await unitOfWork.RunAsync(async () =>
        {
            var scene = await SceneCommand.ActiveSceneAsync(tableId, tableDal, sceneDal);
            var token = await sceneDal.GetTokenAsync(npcTokenId)
                ?? throw new InvalidOperationException(SceneMessages.TokenGone);
            if (token.SceneId != scene.Id)
                throw new InvalidOperationException(SceneMessages.SceneNotUp);
            if (token.Kind != SceneTokenKind.Character || token.Character is not { IsNpc: true })
                throw new Csla.Security.SecurityException("The agent may only use its NPCs' tokens: this one isn't one of the table's.");
            // Doors are part of moving about: locked token movement holds them too
            if (scene.TokensLocked)
                throw new InvalidOperationException(SceneMessages.TokensLocked);
            var door = scene.Document.Walls.FirstOrDefault(w => w.Id == doorId);
            if (door == null)
                throw new InvalidOperationException(WallMessages.DoorGone);
            if (door.Door == MapDoorKind.None)
                throw new InvalidOperationException(WallMessages.NotADoor);
            if (door.DoorState == MapDoorState.Locked)
                throw new InvalidOperationException(door.Door == MapDoorKind.Shutter ? WallMessages.ShuttersBarred : WallMessages.DoorLocked);
            switch (Reach(scene.Document, door, token))
            {
                case DoorReach.TooFar:
                    throw new InvalidOperationException(WallMessages.TooFarFromDoor);
                case DoorReach.Blocked:
                    throw new InvalidOperationException(WallMessages.DoorBehindWall);
            }
            if (door.DoorState == state)
                return (int?)null;
            // One field in place (the document's version is for the editor's changes)
            await sceneDal.SetDoorStateAsync(scene.Id, doorId, state);
            return (int?)scene.Id;
        });
        State = state;
        if (sceneId != null)
            SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.WallsChanged, SceneId = sceneId.Value });
    }

    private static double Radius(SceneTokenDto token) => MapTokenSize.Meters(token) / 2;

    // The caller's own characters at the table (whose finds make a secret door theirs to use)
    private static async Task<List<int>> OwnCharactersAsync(ITableDal tableDal, Guid tableId, System.Security.Principal.IPrincipal user)
    {
        var me = ThreaPrincipal.PlayerId(user);
        return me == null ? [] : (await tableDal.GetTableCharactersAsync(tableId)).Where(tc => tc.PlayerId == me).Select(tc => tc.CharacterId).ToList();
    }

    /// <summary>Whether a token can reach a door: near enough, and nothing in the way.</summary>
    public enum DoorReach
    {
        Reachable,

        /// <summary>Near enough, but a wall (or another closed door) is between them.</summary>
        Blocked,

        TooFar
    }

    /// <summary>
    /// Whether <paramref name="token"/> can reach <paramref name="door"/> in <paramref name="doc"/>:
    /// the token's edge within <see cref="ReachMeters"/> of the door, and a straight line from its
    /// middle to the door (the nearest point, kept off the door's ends where other walls meet it, or
    /// the door's middle) crossing no other wall or closed door that stops movement.
    /// </summary>
    public static DoorReach Reach(MapDocumentDto doc, MapWallDto door, SceneTokenDto token)
    {
        var mps = MapWallMapping.MetersPerSquare(doc);
        var wall = MapWallMapping.ToGeometry(door, mps);
        var middle = new MapPoint(token.X * mps, token.Y * mps);
        if (MapGeometry.DistanceToSegment(middle, wall.A, wall.B) - Radius(token) > ReachMeters + 1e-9)
            return DoorReach.TooFar;
        // The walls in play (a hidden layer's walls are in nobody's way)
        var others = MapLayers.WallsInPlay(doc).Where(w => w.Id != door.Id).Select(w => MapWallMapping.ToGeometry(w, mps)).ToList();
        var ab = wall.B - wall.A;
        var lengthSquared = MapPoint.Dot(ab, ab);
        var t = lengthSquared < 1e-12 ? 0.5 : Math.Clamp(MapPoint.Dot(middle - wall.A, ab) / lengthSquared, 0.1, 0.9);
        foreach (var target in new[] { wall.A + ab * t, wall.A + ab * 0.5 })
        {
            if (!MapGeometry.PathBlocked([middle, target], others).Blocked)
                return DoorReach.Reachable;
        }
        return DoorReach.Blocked;
    }
}
