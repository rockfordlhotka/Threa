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

    /// <summary>The grid came from a map file (Universal VTT or a Foundry VTT scene), so it seldom needs lining
    /// up by hand. False once the image is replaced by another one, and for a map imported before this was kept:
    /// <c>MapEdit.IsImported</c> reads both.</summary>
    public bool GridFromFile { get; set; }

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
    Secret = 2,

    /// <summary>A shuttered window (design/BATTLE_MAP.md "Windows (stage 12)"): opened and closed as a door
    /// is, but it stops movement either way; open, sight and light pass.</summary>
    Shutter = 3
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

    /// <summary>
    /// A secret door's notice TV (design/BATTLE_MAP.md "Built (stage 22)"): a player character's Search finds it
    /// with an Awareness AV of at least this; null: only the GM reveals it.
    /// </summary>
    public int? NoticeTV { get; set; }
}

/// <summary>
/// A light source (design/BATTLE_MAP.md "Lighting": one light, wherever it is). Radii are in grid squares.
/// </summary>
public class MapLightDto
{
    public Guid Id { get; set; }
    public Guid LayerId { get; set; }

    /// <summary>The GM's name for it ("Brazier"; the GM's only, never sent to players); empty for none.</summary>
    public string Name { get; set; } = string.Empty;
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

    /// <summary>Fire: drawn flickering (cosmetic; the light it gives doesn't change).</summary>
    public bool Flicker { get; set; }

    /// <summary>Came from a map file (Universal VTT): a re-import replaces it.</summary>
    public bool Imported { get; set; }

    /// <summary>
    /// Where the map file put an imported light (squares; null for one drawn in Threa, or imported
    /// before stage 12): a re-import finds the light it replaces by it, so one the GM moved keeps its id.
    /// </summary>
    public MapPointDto? ImportedAt { get; set; }
}

public enum MapRegionShape
{
    Polygon = 0,
    Circle = 1,
    Rectangle = 2
}

/// <summary>Passive ground a region gives. Where regions overlap, Clear counts before Impassable, Impassable
/// before Difficult, and Difficult before Normal.</summary>
public enum MapTerrain
{
    Normal = 0,

    /// <summary>A move across it has a limit one range category lower.</summary>
    Difficult = 1,

    /// <summary>It can't be walked into (a chasm, lava, deep water). It stops nothing but movement.</summary>
    Impassable = 2,

    /// <summary>A way over whatever it overlaps (a bridge, a plank).</summary>
    Clear = 3
}

/// <summary>
/// An area of the map. A polygon's <see cref="Points"/> are its corners; a rectangle's are two
/// opposite corners; a circle's first point is its center, with <see cref="Radius"/> (squares).
/// Regions are the GM's: players are never sent them, only their effects apply (stage 9).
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

    /// <summary>
    /// Magical darkness fills it (design/BATTLE_MAP.md stage 15): Dark inside whatever lights reach it, a
    /// light inside swallowed, and its edge stops sight (not movement) as a wall does.
    /// </summary>
    public bool Darkness { get; set; }

    /// <summary>
    /// A trap's notice TV (design/BATTLE_MAP.md "Built (stage 22)"): a player character's Search finds it (its
    /// outline is shown to them) with an Awareness AV of at least this; null: only the GM knows of it.
    /// </summary>
    public int? NoticeTV { get; set; }
    public string Notes { get; set; } = string.Empty;
    public List<MapRegionTriggerDto> Triggers { get; set; } = [];

    /// <summary>
    /// A power cast on a place (design/POWERS.md "Built (stage 7)"): what drew the region and when it ends; null for a
    /// region the GM drew. Kept when the GM edits the region (the editor changes only its name, notes, terrain and
    /// triggers).
    /// </summary>
    public MapRegionPowerDto? Power { get; set; }

    /// <summary>Came from a map file (a Foundry VTT scene's regions): a re-import replaces it;
    /// regions drawn in Threa are kept.</summary>
    public bool Imported { get; set; }

    /// <summary>Whether the GM changed an imported region's terrain: a re-import keeps it then, and
    /// otherwise takes the file's. Null for a region drawn in Threa, or imported before the import read
    /// terrain (a file gave no terrain then, so a difficult one was set by the GM).</summary>
    public bool? TerrainSetByGm { get; set; }

    /// <summary>What the map file said about an imported region, for the GM who sets it up. Null for a region drawn
    /// in Threa, or imported before this was kept.</summary>
    public MapRegionFileDto? File { get; set; }
}

/// <summary>
/// What a map file says about a region (design/MAP_AUTHORING.md "Marking Meaning in the File"): suggestions for the
/// GM, who confirms them on the setup page. None of it does anything by itself.
/// </summary>
public class MapRegionFileDto
{
    /// <summary>The terrain the file gives it (the region's own may have been changed since).</summary>
    public MapTerrain Terrain { get; set; }

    /// <summary>Foundry's behaviors the import didn't read, by name.</summary>
    public List<string> Behaviors { get; set; } = [];

    /// <summary>The name of the effect template the file suggests.</summary>
    public string? Effect { get; set; }

    /// <summary>The damage the file suggests: its SV, and the type and hit location as the file names them.</summary>
    public int? DamageSV { get; set; }
    public string? DamageType { get; set; }
    public string? DamageLocation { get; set; }
    public string? Notes { get; set; }

    /// <summary>The GM has set the region up (or edited it) since the file said this.</summary>
    public bool SetUp { get; set; }

    /// <summary>The GM took off what an earlier import of the file suggested: what it suggests now isn't filled in.</summary>
    public bool Declined { get; set; }
}

/// <summary>What a region drawn by a power on a place came from (design/POWERS.md "Built (stage 7)").</summary>
public class MapRegionPowerDto
{
    public int CasterId { get; set; }
    public string CasterName { get; set; } = string.Empty;
    public string PowerName { get; set; } = string.Empty;

    /// <summary>The table time (epoch seconds) it ends at, for a place with a duration; null for a sustained one.</summary>
    public long? EndsAtSeconds { get; set; }

    /// <summary>The caster's sustained concentration (its effect id) that holds it; null for one with a duration.</summary>
    public Guid? SustainId { get; set; }

    /// <summary>A caster the players don't see: its end is the GM's line only (a subtle cast's region isn't named for its caster).</summary>
    public bool GmOnly { get; set; }

    /// <summary>
    /// Whether it can be seen (the power's <c>PowerCasting.IsVisible</c> as it was cast; Rocky 2026-12-16): only a visible
    /// place is drawn on players' maps. True for places drawn before it was kept.
    /// </summary>
    public bool Visible { get; set; } = true;

    /// <summary>
    /// The power's tags (<c>PowerTags</c>) and the outside sources its cost drew on (source ids): what its region's
    /// trigger puts on someone carries them in the effect's state (design/POWERS.md "Built (stage 11)"), so a place's
    /// effect is suppressed and dispelled as the power is. Null for a place drawn before they were kept, and for a
    /// region a trigger was made on by hand: its effect has no tags and is never suppressed or dispelled by tag.
    /// </summary>
    public List<string>? PowerTags { get; set; }
    public List<string>? PowerSources { get; set; }
}

/// <summary>When a region's trigger fires (design/BATTLE_MAP.md "Regions and triggers").</summary>
public enum MapTriggerWhen
{
    /// <summary>A token's middle crosses into the region.</summary>
    TokenEnters = 0,

    /// <summary>A token's middle crosses out of the region.</summary>
    TokenLeaves = 1,

    /// <summary>A round ends (the GM advances it) with a token's middle inside.</summary>
    TokenEndsRoundInside = 2,

    /// <summary>Only when the GM fires it by hand.</summary>
    Manual = 3
}

/// <summary>Whose tokens fire a trigger.</summary>
public enum MapTriggerWho
{
    Anyone = 0,
    PcsOnly = 1,
    NpcsOnly = 2
}

/// <summary>Who a trigger's message is shown to.</summary>
public enum MapTriggerMessageTo
{
    /// <summary>Everyone at the table (and the activity log).</summary>
    Table = 0,

    /// <summary>The player of the token that fired it (on their map).</summary>
    Player = 1
}

/// <summary>
/// A region's trigger: when it fires, for whom, and what it does (design/BATTLE_MAP.md "Regions and
/// triggers", "Built (stage 9)"). It always tells the GM: by default as a prompt the GM applies or
/// ignores (<see cref="Automatic"/> false); an automatic one does what it says at once. A document
/// stored before stage 9 has triggers with only an id: they read as armed, GM-confirmed, on entry,
/// doing nothing but telling the GM.
/// </summary>
public class MapRegionTriggerDto
{
    public Guid Id { get; set; }

    public MapTriggerWhen When { get; set; }

    /// <summary>Does what it says at once (and logs it) instead of asking the GM.</summary>
    public bool Automatic { get; set; }

    /// <summary>Off: it doesn't fire (the GM can still fire it by hand).</summary>
    public bool Armed { get; set; } = true;

    /// <summary>Fires once per scene; <see cref="Fired"/> says it has.</summary>
    public bool OnceOnly { get; set; }

    /// <summary>A scene's state: a <see cref="OnceOnly"/> trigger has fired (always false on a library map).</summary>
    public bool Fired { get; set; }

    public MapTriggerWho Who { get; set; }

    /// <summary>Stops a token's move at the region's edge (a player's moves; the GM's go where they are dropped).</summary>
    public bool StopToken { get; set; }

    /// <summary>A message to show (none when empty).</summary>
    public string? Message { get; set; }

    public MapTriggerMessageTo MessageTo { get; set; }

    /// <summary>A layer that becomes visible to players.</summary>
    public Guid? RevealLayerId { get; set; }

    /// <summary>A layer that is hidden from players.</summary>
    public Guid? HideLayerId { get; set; }

    /// <summary>An effect template put on the token's character (through the GM's effect command).</summary>
    public int? EffectTemplateId { get; set; }

    /// <summary>The template's name when it was chosen (for the prompt; the template is read when it's applied).</summary>
    public string? EffectName { get; set; }

    /// <summary>A door (a wall's id) set to <see cref="DoorState"/>.</summary>
    public Guid? DoorId { get; set; }

    public MapDoorState DoorState { get; set; }

    /// <summary>A light (a document light's id) turned on or off (<see cref="LightOn"/>; stage 12).</summary>
    public Guid? LightId { get; set; }

    public bool LightOn { get; set; } = true;

    /// <summary>Moves the token to the middle of this region (a pit, a teleporter)...</summary>
    public Guid? MoveToRegionId { get; set; }

    /// <summary>...or to this point (squares), when no region is given.</summary>
    public MapPointDto? MoveToPoint { get; set; }

    /// <summary>
    /// Stairs (stage 24): moves the token to <see cref="MoveToScenePoint"/> on this other scene of the
    /// same table (a scene document's only; a library map has no scenes). Always asks the GM, whatever
    /// <see cref="Automatic"/> says. Instead of <see cref="MoveToRegionId"/>/<see cref="MoveToPoint"/>.
    /// </summary>
    public int? MoveToSceneId { get; set; }

    /// <summary>The scene's name when it was chosen (for the prompt; the scene is read when it's applied).</summary>
    public string? MoveToSceneName { get; set; }

    /// <summary>Where on <see cref="MoveToSceneId"/> (squares; that scene's middle when none).</summary>
    public MapPointDto? MoveToScenePoint { get; set; }

    /// <summary>
    /// Damage (stage 24): a fixed SV dealt to the token's character through the damage path (armor
    /// absorbs; the trigger itself makes no roll). Null: none.
    /// </summary>
    public int? DamageSV { get; set; }

    /// <summary>The damage type's name ("Bashing", "Cutting", "Piercing", "Projectile", "Energy"); Bashing when unknown.</summary>
    public string? DamageType { get; set; }

    /// <summary>The hit location's name ("Torso", "Head", "LeftLeg"...); Torso when none.</summary>
    public string? DamageLocation { get; set; }

    /// <summary>For the GM only, on the prompt: "Dodge check TV 8 or fall: 2d6".</summary>
    public string? GmNote { get; set; }
}

/// <summary>A GM pin.</summary>
public class MapNoteDto
{
    public Guid Id { get; set; }
    public Guid LayerId { get; set; }
    public MapPointDto Position { get; set; } = new();
    public string Text { get; set; } = string.Empty;
}
