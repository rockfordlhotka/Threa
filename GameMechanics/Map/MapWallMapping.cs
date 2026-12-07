using System.Collections.Generic;
using System.Linq;
using GameMechanics.Combat;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// A map document's walls (stored in grid squares) as the geometry's <see cref="MapWall"/>s (in
/// meters), for line of sight, cover and movement (design/BATTLE_MAP.md "Geometry").
/// </summary>
public static class MapWallMapping
{
    /// <summary>Every wall of a document, in meters. Every wall counts, whatever its layer.</summary>
    public static IReadOnlyList<MapWall> ToGeometry(MapDocumentDto doc)
    {
        var mps = MetersPerSquare(doc);
        return doc.Walls.Select(w => ToGeometry(w, mps)).ToList();
    }

    /// <summary>One stored wall in meters.</summary>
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

    /// <summary>The document's meters per square (1.5 when it isn't set).</summary>
    public static double MetersPerSquare(MapDocumentDto doc) =>
        doc.Grid.MetersPerSquare > 0 ? doc.Grid.MetersPerSquare : 1.5;

    private static WallRestriction Restriction(MapWallRestriction r) => r switch
    {
        MapWallRestriction.None => WallRestriction.None,
        MapWallRestriction.Limited => WallRestriction.Limited,
        _ => WallRestriction.Normal
    };
}
