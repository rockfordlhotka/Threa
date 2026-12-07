using System;
using System.Collections.Generic;

namespace Threa.Dal.Dto;

/// <summary>
/// A map in a GM's library (design/BATTLE_MAP.md "Map"): one row of the <c>Maps</c> table. The
/// columns are the id, owner, name and version; everything else is <see cref="Document"/>, stored
/// as one JSON document.
/// </summary>
public class MapDto
{
    public int Id { get; set; }

    /// <summary>The GM who owns the map.</summary>
    public int OwnerPlayerId { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// The stored row's version. A save succeeds only if the row still has this version; see
    /// <see cref="ConcurrencyException"/>.
    /// </summary>
    public int Version { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public MapDocumentDto Document { get; set; } = new();
}

/// <summary>A map in a list of maps: the row without its document.</summary>
public class MapSummaryDto
{
    public int Id { get; set; }
    public int OwnerPlayerId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Version { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public int WidthSquares { get; set; }
    public int HeightSquares { get; set; }
}

/// <summary>
/// The whole map model, stored as the <c>Maps</c> row's JSON. Positions and lengths are in grid
/// squares from the map's top-left (as Universal VTT has them); <see cref="MapGridDto.MetersPerSquare"/>
/// turns them into meters.
/// </summary>
/// <remarks>Later stages fill in the walls, lights, regions and notes; their shapes are fixed now
/// so stored maps stay readable.</remarks>
public class MapDocumentDto
{
    public MapGridDto Grid { get; set; } = new();

    /// <summary>Scene light where no light reaches: 0 dark .. 1 daylight.</summary>
    public double AmbientLight { get; set; } = 1.0;

    /// <summary>The lights are already painted into the image: they light the scene for vision but
    /// aren't drawn again.</summary>
    public bool BakedLighting { get; set; }

    public List<MapLayerDto> Layers { get; set; } = [];

    /// <summary>The background and overlay art, each a stored map image placed on a layer.</summary>
    public List<MapImagePlacementDto> Images { get; set; } = [];

    public List<MapWallDto> Walls { get; set; } = [];
    public List<MapLightDto> Lights { get; set; } = [];
    public List<MapRegionDto> Regions { get; set; } = [];
    public List<MapNoteDto> Notes { get; set; } = [];
}

/// <summary>Grid kinds. Hex is for later.</summary>
public enum MapGridKind
{
    Square = 0,
    None = 1
}

/// <summary>
/// The map's grid and scale. The grid starts at (0, 0) in map coordinates. The background image's
/// pixels are lined up on it: <see cref="OffsetX"/>/<see cref="OffsetY"/> is where the grid's
/// top-left corner falls on the image, and <see cref="PixelsPerSquare"/> the image's scale.
/// </summary>
public class MapGridDto
{
    public MapGridKind Kind { get; set; } = MapGridKind.Square;

    /// <summary>The map's size in squares.</summary>
    public int WidthSquares { get; set; } = 20;

    /// <summary>The map's size in squares.</summary>
    public int HeightSquares { get; set; } = 20;

    /// <summary>Background image pixels per grid square.</summary>
    public double PixelsPerSquare { get; set; } = 100;

    /// <summary>Background image pixels from the image's left edge to the grid's left edge.</summary>
    public double OffsetX { get; set; }

    /// <summary>Background image pixels from the image's top edge to the grid's top edge.</summary>
    public double OffsetY { get; set; }

    /// <summary>Meters per square: 1.5 is the usual 5 ft square.</summary>
    public double MetersPerSquare { get; set; } = 1.5;
}

/// <summary>What a layer holds (design/BATTLE_MAP.md "Layers").</summary>
public enum MapLayerKind
{
    Background = 0,
    Overlay = 1,
    Objects = 2,
    Tokens = 3,
    Walls = 4,
    Lights = 5,
    Regions = 6,
    Gm = 7
}

public class MapLayerDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public MapLayerKind Kind { get; set; }
    public bool VisibleToPlayers { get; set; } = true;

    /// <summary>Drawing order: lower first (underneath).</summary>
    public int Order { get; set; }
}

/// <summary>A point in map coordinates (grid squares).</summary>
public class MapPointDto
{
    public double X { get; set; }
    public double Y { get; set; }
}

/// <summary>A stored map image placed on the map, in grid squares.</summary>
public class MapImagePlacementDto
{
    public Guid Id { get; set; }
    public Guid LayerId { get; set; }

    /// <summary>The <c>MapImages</c> row.</summary>
    public int ImageId { get; set; }

    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }

    /// <summary>Degrees clockwise.</summary>
    public double Rotation { get; set; }
}

/// <summary>How much a wall restricts movement, sight or light (Foundry's none/limited/normal).</summary>
public enum MapWallRestriction
{
    None = 0,

    /// <summary>Seen (or lit) past once, not twice: low cover. Movement treats it as normal.</summary>
    Limited = 1,

    Normal = 2
}

/// <summary>Which side a wall restricts from, looking from A to B.</summary>
public enum MapWallDirection
{
    Both = 0,
    Left = 1,
    Right = 2
}

public enum MapDoorKind
{
    None = 0,
    Door = 1,
    Secret = 2
}

public enum MapDoorState
{
    Closed = 0,
    Open = 1,
    Locked = 2
}

/// <summary>What an object wall gives a target behind it.</summary>
public enum MapWallCover
{
    None = 0,
    Half = 1,
    ThreeQuarters = 2
}

/// <summary>A wall segment from A to B, possibly a door.</summary>
public class MapWallDto
{
    public Guid Id { get; set; }
    public Guid LayerId { get; set; }
    public MapPointDto A { get; set; } = new();
    public MapPointDto B { get; set; } = new();
    public MapWallRestriction Move { get; set; } = MapWallRestriction.Normal;
    public MapWallRestriction Sight { get; set; } = MapWallRestriction.Normal;
    public MapWallRestriction Light { get; set; } = MapWallRestriction.Normal;
    public MapWallDirection Direction { get; set; }
    public MapDoorKind Door { get; set; }

    /// <summary>The library map's state for a door (a scene keeps its own).</summary>
    public MapDoorState DoorState { get; set; }

    /// <summary>The outline of an object (a pillar, furniture), not a wall.</summary>
    public bool IsObject { get; set; }

    public MapWallCover Cover { get; set; }

    /// <summary>Came from a map file (Universal VTT): a re-import replaces it; walls drawn in
    /// Threa are kept.</summary>
    public bool Imported { get; set; }
}

/// <summary>A light source. Radii are in grid squares.</summary>
public class MapLightDto
{
    public Guid Id { get; set; }
    public Guid LayerId { get; set; }
    public MapPointDto Position { get; set; } = new();
    public double BrightRadius { get; set; }
    public double DimRadius { get; set; }

    /// <summary>CSS hex color, <c>#RRGGBB</c> or <c>#RRGGBBAA</c>.</summary>
    public string Color { get; set; } = "#FFFFFF";

    /// <summary>The cone's width in degrees; 360 lights all around.</summary>
    public double Angle { get; set; } = 360;

    /// <summary>Where the cone points, degrees clockwise from up.</summary>
    public double Rotation { get; set; }

    public bool BlockedByWalls { get; set; } = true;
    public bool On { get; set; } = true;

    /// <summary>Came from a map file (Universal VTT): a re-import replaces it.</summary>
    public bool Imported { get; set; }
}

public enum MapRegionShape
{
    Polygon = 0,
    Circle = 1,
    Rectangle = 2
}

/// <summary>Passive ground a region gives.</summary>
public enum MapTerrain
{
    Normal = 0,
    Difficult = 1
}

/// <summary>
/// An area of the map. A polygon's <see cref="Points"/> are its corners; a rectangle's are two
/// opposite corners; a circle's first point is its center, with <see cref="Radius"/> (squares).
/// </summary>
public class MapRegionDto
{
    public Guid Id { get; set; }
    public Guid LayerId { get; set; }
    public string Name { get; set; } = string.Empty;
    public MapRegionShape Shape { get; set; }
    public List<MapPointDto> Points { get; set; } = [];
    public double Radius { get; set; }
    public MapTerrain Terrain { get; set; }
    public string Notes { get; set; } = string.Empty;
    public List<MapRegionTriggerDto> Triggers { get; set; } = [];
}

/// <summary>A region's trigger: when and then (design/BATTLE_MAP.md "Regions and triggers"). A
/// placeholder until stage 9 defines it.</summary>
public class MapRegionTriggerDto
{
    public Guid Id { get; set; }
}

/// <summary>A GM pin.</summary>
public class MapNoteDto
{
    public Guid Id { get; set; }
    public Guid LayerId { get; set; }
    public MapPointDto Position { get; set; } = new();
    public string Text { get; set; } = string.Empty;
}
