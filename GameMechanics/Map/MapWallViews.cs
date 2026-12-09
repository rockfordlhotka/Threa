using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Security;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// The walls and doors a viewer is sent (design/BATTLE_MAP.md "Built (stage 4b)"). A viewer who
/// sees everything (the GM, an administrator, the table's agent, a library map's owner) gets every
/// wall with every setting. A player gets only the ordinary doors and shutters (stage 12), so they can see and use them: no
/// walls, windows or object outlines (they see the map's art), never a secret door, and a locked
/// door as closed (they find out it's locked by trying it). Stage 5: <see cref="SceneView"/> passes
/// a player only the doors their characters have seen.
/// </summary>
[Serializable]
public class MapWallList : ReadOnlyListBase<MapWallList, MapWallInfo>
{
    /// <summary>Whether a viewer who doesn't see everything is sent this wall: an ordinary door, or shutters (stage 12).</summary>
    public static bool PlayersGet(MapWallDto wall) => MapWallChanges.PlayersUse(wall.Door);

    /// <summary>
    /// A player's walls (stage 22): the ordinary doors and shutters, and the secret doors in
    /// <paramref name="foundDoors"/> (their character, or the party, found them by searching) as ordinary doors.
    /// </summary>
    [FetchChild]
    private void Fetch(List<MapWallDto> walls, HashSet<Guid> foundDoors, [Inject] IChildDataPortal<MapWallInfo> portal)
    {
        using (LoadListMode)
        {
            foreach (var wall in walls)
            {
                if (PlayersGet(wall))
                    Add(portal.FetchChild(wall, false));
                else if (wall.Door == MapDoorKind.Secret && foundDoors.Contains(wall.Id))
                    Add(portal.FetchChild(MapWallChanges.AsFound(wall), false));
            }
        }
    }

    [FetchChild]
    private void Fetch(List<MapWallDto> walls, bool seesAll, [Inject] IChildDataPortal<MapWallInfo> portal)
    {
        using (LoadListMode)
        {
            foreach (var wall in walls)
            {
                if (seesAll || PlayersGet(wall))
                    Add(portal.FetchChild(wall, seesAll));
            }
        }
    }

    /// <summary>
    /// As the other fetch, each wall marked with whether it is in play (stage 6: one on a hidden
    /// Overlay or Objects layer isn't, <see cref="MapLayers.InPlay(MapDocumentDto, Guid?)"/>), for the GM's view.
    /// </summary>
    [FetchChild]
    private void Fetch(List<MapWallDto> walls, bool seesAll, MapDocumentDto doc, [Inject] IChildDataPortal<MapWallInfo> portal)
    {
        var outOfPlay = MapLayers.OutOfPlay(doc);
        using (LoadListMode)
        {
            foreach (var wall in walls)
            {
                if (seesAll || PlayersGet(wall))
                    Add(portal.FetchChild(wall, seesAll, !outOfPlay.Contains(wall.LayerId)));
            }
        }
    }
}

/// <summary>A wall or door as a viewer sees it; its ends are in squares.</summary>
[Serializable]
public class MapWallInfo : ReadOnlyBase<MapWallInfo>
{
    public static readonly PropertyInfo<Guid> IdProperty = RegisterProperty<Guid>(nameof(Id));
    public Guid Id
    {
        get => GetProperty(IdProperty);
        private set => LoadProperty(IdProperty, value);
    }

    public static readonly PropertyInfo<double> AXProperty = RegisterProperty<double>(nameof(AX));
    public double AX
    {
        get => GetProperty(AXProperty);
        private set => LoadProperty(AXProperty, value);
    }

    public static readonly PropertyInfo<double> AYProperty = RegisterProperty<double>(nameof(AY));
    public double AY
    {
        get => GetProperty(AYProperty);
        private set => LoadProperty(AYProperty, value);
    }

    public static readonly PropertyInfo<double> BXProperty = RegisterProperty<double>(nameof(BX));
    public double BX
    {
        get => GetProperty(BXProperty);
        private set => LoadProperty(BXProperty, value);
    }

    public static readonly PropertyInfo<double> BYProperty = RegisterProperty<double>(nameof(BY));
    public double BY
    {
        get => GetProperty(BYProperty);
        private set => LoadProperty(BYProperty, value);
    }

    public static readonly PropertyInfo<WallKind> KindProperty = RegisterProperty<WallKind>(nameof(Kind));
    public WallKind Kind
    {
        get => GetProperty(KindProperty);
        private set => LoadProperty(KindProperty, value);
    }

    public static readonly PropertyInfo<MapWallRestriction> MoveProperty = RegisterProperty<MapWallRestriction>(nameof(Move));
    public MapWallRestriction Move
    {
        get => GetProperty(MoveProperty);
        private set => LoadProperty(MoveProperty, value);
    }

    public static readonly PropertyInfo<MapWallRestriction> SightProperty = RegisterProperty<MapWallRestriction>(nameof(Sight));
    public MapWallRestriction Sight
    {
        get => GetProperty(SightProperty);
        private set => LoadProperty(SightProperty, value);
    }

    public static readonly PropertyInfo<MapWallRestriction> LightProperty = RegisterProperty<MapWallRestriction>(nameof(Light));
    public MapWallRestriction Light
    {
        get => GetProperty(LightProperty);
        private set => LoadProperty(LightProperty, value);
    }

    public static readonly PropertyInfo<MapWallDirection> DirectionProperty = RegisterProperty<MapWallDirection>(nameof(Direction));
    public MapWallDirection Direction
    {
        get => GetProperty(DirectionProperty);
        private set => LoadProperty(DirectionProperty, value);
    }

    public static readonly PropertyInfo<MapDoorState> DoorStateProperty = RegisterProperty<MapDoorState>(nameof(DoorState));
    /// <summary>A door's state (Closed for a wall). A player's view has a locked door as Closed.</summary>
    public MapDoorState DoorState
    {
        get => GetProperty(DoorStateProperty);
        private set => LoadProperty(DoorStateProperty, value);
    }

    public static readonly PropertyInfo<MapWallCover> CoverProperty = RegisterProperty<MapWallCover>(nameof(Cover));
    public MapWallCover Cover
    {
        get => GetProperty(CoverProperty);
        private set => LoadProperty(CoverProperty, value);
    }

    public static readonly PropertyInfo<bool> ImportedProperty = RegisterProperty<bool>(nameof(Imported));
    /// <summary>Came from a map file (only in a view that sees everything).</summary>
    public bool Imported
    {
        get => GetProperty(ImportedProperty);
        private set => LoadProperty(ImportedProperty, value);
    }

    public static readonly PropertyInfo<bool> InPlayProperty = RegisterProperty<bool>(nameof(InPlay));
    /// <summary>
    /// Whether it counts (stage 6): false for a wall on an Overlay or Objects layer players don't see
    /// now, which blocks nobody until the layer is revealed (the GM's view draws it faded).
    /// </summary>
    public bool InPlay
    {
        get => GetProperty(InPlayProperty);
        private set => LoadProperty(InPlayProperty, value);
    }

    public static readonly PropertyInfo<Guid> LayerIdProperty = RegisterProperty<Guid>(nameof(LayerId));
    /// <summary>The layer it is on (only in a view that sees everything).</summary>
    public Guid LayerId
    {
        get => GetProperty(LayerIdProperty);
        private set => LoadProperty(LayerIdProperty, value);
    }

    public static readonly PropertyInfo<int?> NoticeTVProperty = RegisterProperty<int?>(nameof(NoticeTV));
    /// <summary>A secret door's notice TV (stage 22; only in a view that sees everything; null: only the GM reveals it).</summary>
    public int? NoticeTV
    {
        get => GetProperty(NoticeTVProperty);
        private set => LoadProperty(NoticeTVProperty, value);
    }

    /// <summary>Opened and closed (a door, a secret door, or shutters).</summary>
    public bool IsDoor => Kind is WallKind.Door or WallKind.SecretDoor or WallKind.ShutteredWindow;

    /// <summary>The settings as the editor changes them (<see cref="MapWallEditor"/>, <see cref="SceneWallEditor"/>): a new copy.</summary>
    public MapWallDto ToSettings() => new()
    {
        Id = Id,
        A = new MapPointDto { X = AX, Y = AY },
        B = new MapPointDto { X = BX, Y = BY },
        Move = Move,
        Sight = Sight,
        Light = Light,
        Direction = Direction,
        Door = MapWallChanges.DoorOf(Kind),
        DoorState = DoorState,
        IsObject = Kind == WallKind.Object,
        Cover = Cover,
        Imported = Imported,
        NoticeTV = NoticeTV
    };

    [FetchChild]
    private void Fetch(MapWallDto wall, bool seesAll, bool inPlay)
    {
        Fetch(wall, seesAll);
        InPlay = inPlay;
    }

    [FetchChild]
    private void Fetch(MapWallDto wall, bool seesAll)
    {
        InPlay = true;
        LayerId = seesAll ? wall.LayerId : Guid.Empty;
        Id = wall.Id;
        AX = wall.A.X;
        AY = wall.A.Y;
        BX = wall.B.X;
        BY = wall.B.Y;
        Kind = MapWallChanges.KindOf(wall);
        Move = wall.Move;
        Sight = wall.Sight;
        Light = wall.Light;
        Direction = wall.Direction;
        DoorState = !seesAll && wall.DoorState == MapDoorState.Locked ? MapDoorState.Closed : wall.DoorState;
        Cover = wall.Cover;
        Imported = seesAll && wall.Imported;
        NoticeTV = seesAll ? wall.NoticeTV : null;
    }
}

/// <summary>
/// A library map as its wall editor draws it (the setup page's canvas): grid, scale, background and
/// every wall. Its owner (a game master) or an administrator.
/// </summary>
[Serializable]
public class LibraryMapView : ReadOnlyBase<LibraryMapView>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(LibraryMapView), new MapAccessRule(Csla.Rules.AuthorizationActions.GetObject));
    }

    public static readonly PropertyInfo<int> IdProperty = RegisterProperty<int>(nameof(Id));
    public int Id
    {
        get => GetProperty(IdProperty);
        private set => LoadProperty(IdProperty, value);
    }

    public static readonly PropertyInfo<MapGridKind> GridKindProperty = RegisterProperty<MapGridKind>(nameof(GridKind));
    public MapGridKind GridKind
    {
        get => GetProperty(GridKindProperty);
        private set => LoadProperty(GridKindProperty, value);
    }

    public static readonly PropertyInfo<int> WidthSquaresProperty = RegisterProperty<int>(nameof(WidthSquares));
    public int WidthSquares
    {
        get => GetProperty(WidthSquaresProperty);
        private set => LoadProperty(WidthSquaresProperty, value);
    }

    public static readonly PropertyInfo<int> HeightSquaresProperty = RegisterProperty<int>(nameof(HeightSquares));
    public int HeightSquares
    {
        get => GetProperty(HeightSquaresProperty);
        private set => LoadProperty(HeightSquaresProperty, value);
    }

    public static readonly PropertyInfo<double> MetersPerSquareProperty = RegisterProperty<double>(nameof(MetersPerSquare));
    public double MetersPerSquare
    {
        get => GetProperty(MetersPerSquareProperty);
        private set => LoadProperty(MetersPerSquareProperty, value);
    }

    public static readonly PropertyInfo<string?> BackgroundUrlProperty = RegisterProperty<string?>(nameof(BackgroundUrl));
    public string? BackgroundUrl
    {
        get => GetProperty(BackgroundUrlProperty);
        private set => LoadProperty(BackgroundUrlProperty, value);
    }

    public static readonly PropertyInfo<double> BackgroundXProperty = RegisterProperty<double>(nameof(BackgroundX));
    public double BackgroundX
    {
        get => GetProperty(BackgroundXProperty);
        private set => LoadProperty(BackgroundXProperty, value);
    }

    public static readonly PropertyInfo<double> BackgroundYProperty = RegisterProperty<double>(nameof(BackgroundY));
    public double BackgroundY
    {
        get => GetProperty(BackgroundYProperty);
        private set => LoadProperty(BackgroundYProperty, value);
    }

    public static readonly PropertyInfo<double> BackgroundWidthProperty = RegisterProperty<double>(nameof(BackgroundWidth));
    public double BackgroundWidth
    {
        get => GetProperty(BackgroundWidthProperty);
        private set => LoadProperty(BackgroundWidthProperty, value);
    }

    public static readonly PropertyInfo<double> BackgroundHeightProperty = RegisterProperty<double>(nameof(BackgroundHeight));
    public double BackgroundHeight
    {
        get => GetProperty(BackgroundHeightProperty);
        private set => LoadProperty(BackgroundHeightProperty, value);
    }

    public static readonly PropertyInfo<MapWallList?> WallsProperty = RegisterProperty<MapWallList?>(nameof(Walls));
    public MapWallList? Walls
    {
        get => GetProperty(WallsProperty);
        private set => LoadProperty(WallsProperty, value);
    }

    [Fetch]
    private async Task FetchAsync(int mapId, [Inject] IMapDal mapDal, [Inject] IChildDataPortal<MapWallList> wallPortal)
    {
        var map = await mapDal.GetMapAsync(mapId);
        var doc = map.Document;
        Id = map.Id;
        GridKind = doc.Grid.Kind;
        WidthSquares = doc.Grid.WidthSquares;
        HeightSquares = doc.Grid.HeightSquares;
        MetersPerSquare = MapWallMapping.MetersPerSquare(doc);
        var layer = doc.Layers.Where(l => l.Kind == MapLayerKind.Background).OrderBy(l => l.Order).FirstOrDefault();
        if (layer != null && doc.Images.FirstOrDefault(i => i.LayerId == layer.Id) is { } background)
        {
            BackgroundUrl = MapImageService.UrlFor(background.ImageId);
            BackgroundX = background.X;
            BackgroundY = background.Y;
            BackgroundWidth = background.Width;
            BackgroundHeight = background.Height;
        }
        Walls = wallPortal.FetchChild(doc.Walls, true, doc);
        // Stage 6: the layers, the art on them and the GM's notes
        Layers = MapLayerViews.Layers(doc, []);
        Overlays = MapLayerViews.Overlays(doc, true);
        Notes = MapLayerViews.Notes(doc);
        // Stage 12: the lights, for the Light tool
        Lights = MapLightInfo.For(doc);
    }

    public static readonly PropertyInfo<IReadOnlyList<MapLightInfo>?> LightsProperty = RegisterProperty<IReadOnlyList<MapLightInfo>?>(nameof(Lights));
    /// <summary>The map's lights with their settings (stage 12).</summary>
    public IReadOnlyList<MapLightInfo>? Lights
    {
        get => GetProperty(LightsProperty);
        private set => LoadProperty(LightsProperty, value);
    }

    public static readonly PropertyInfo<IReadOnlyList<MapLayerInfo>?> LayersProperty = RegisterProperty<IReadOnlyList<MapLayerInfo>?>(nameof(Layers));
    /// <summary>The map's layers, bottom first.</summary>
    public IReadOnlyList<MapLayerInfo>? Layers
    {
        get => GetProperty(LayersProperty);
        private set => LoadProperty(LayersProperty, value);
    }

    public static readonly PropertyInfo<IReadOnlyList<MapOverlayInfo>?> OverlaysProperty = RegisterProperty<IReadOnlyList<MapOverlayInfo>?>(nameof(Overlays));
    /// <summary>The art placed on the map's layers other than its background, bottom first.</summary>
    public IReadOnlyList<MapOverlayInfo>? Overlays
    {
        get => GetProperty(OverlaysProperty);
        private set => LoadProperty(OverlaysProperty, value);
    }

    public static readonly PropertyInfo<IReadOnlyList<MapNoteInfo>?> NotesProperty = RegisterProperty<IReadOnlyList<MapNoteInfo>?>(nameof(Notes));
    /// <summary>The GM's notes (pins) on the map.</summary>
    public IReadOnlyList<MapNoteInfo>? Notes
    {
        get => GetProperty(NotesProperty);
        private set => LoadProperty(NotesProperty, value);
    }
}
