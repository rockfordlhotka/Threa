using System.Collections.Generic;
using System.Linq;
using GameMechanics.Combat;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// A stored map document's walls (grid squares, <see cref="MapWallDto"/>) as the geometry's walls
/// (meters, <see cref="MapWall"/>), for <see cref="MapGeometry"/>: movement, sight, cover. The walls in
/// play count (<see cref="MapLayers.WallsInPlay"/>: a hidden Overlay or Objects layer's walls block nobody).
/// </summary>
public static class MapWallMapping
{
    /// <summary>The document's walls in play, in meters (squares × the grid's <see cref="MapGridDto.MetersPerSquare"/>).</summary>
    public static IReadOnlyList<MapWall> ToGeometry(MapDocumentDto doc) =>
        MapLayers.WallsInPlay(doc).Select(w => ToGeometry(w, MetersPerSquare(doc))).ToList();

    /// <summary>One wall in meters.</summary>
    public static MapWall ToGeometry(MapWallDto wall, double metersPerSquare) =>
        new(new MapPoint(wall.A.X * metersPerSquare, wall.A.Y * metersPerSquare),
            new MapPoint(wall.B.X * metersPerSquare, wall.B.Y * metersPerSquare))
        {
            Id = wall.Id.ToString(),
            Move = Restriction(wall.Move),
            Sight = Restriction(wall.Sight),
            Light = Restriction(wall.Light),
            Direction = wall.Direction switch
            {
                MapWallDirection.Left => WallDirection.Left,
                MapWallDirection.Right => WallDirection.Right,
                _ => WallDirection.Both
            },
            Door = wall.Door switch
            {
                MapDoorKind.Door => DoorKind.Door,
                MapDoorKind.Secret => DoorKind.Secret,
                MapDoorKind.Shutter => DoorKind.Shutter,
                _ => DoorKind.None
            },
            DoorState = wall.DoorState switch
            {
                MapDoorState.Open => DoorState.Open,
                MapDoorState.Locked => DoorState.Locked,
                _ => DoorState.Closed
            },
            IsObject = wall.IsObject,
            Cover = wall.Cover switch
            {
                MapWallCover.Half => CoverType.Half,
                MapWallCover.ThreeQuarters => CoverType.ThreeQuarters,
                _ => CoverType.None
            }
        };

    /// <summary>The document's meters per square (<see cref="GameRules.DefaultMetersPerSquare"/> when it has none set).</summary>
    public static double MetersPerSquare(MapDocumentDto doc) =>
        doc.Grid.MetersPerSquare > 0 ? doc.Grid.MetersPerSquare : GameRules.DefaultMetersPerSquare;

    private static WallRestriction Restriction(MapWallRestriction value) => value switch
    {
        MapWallRestriction.None => WallRestriction.None,
        MapWallRestriction.Limited => WallRestriction.Limited,
        _ => WallRestriction.Normal
    };
}
