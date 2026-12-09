using System;
using System.Collections.Generic;

namespace Threa.Dal.Dto;

/// <summary>
/// Whose sight a player's view of a scene follows (design/BATTLE_MAP.md "Vision and fog of war";
/// Rocky 2026-12-06). Exploration and last-seen are recorded per character either way.
/// </summary>
public enum SceneVisionMode
{
    /// <summary>Every player sees what any player character on the scene sees, has explored or last saw (the default).</summary>
    Shared = 0,

    /// <summary>Each player sees only their own character's (rounds, a split party).</summary>
    PerCharacter = 1
}

/// <summary>
/// What one character has seen of one scene (design/BATTLE_MAP.md "Model": <c>SceneExploration</c>):
/// one row per scene and character. <see cref="Mask"/> is a bitmask over the scene's grid of cells
/// <see cref="CellSize"/> squares a side (half a square: a quarter square per bit), row by row from
/// the top-left, bit 0 of each byte first; a set bit is a cell the character has seen.
/// </summary>
public class SceneExplorationDto
{
    public int SceneId { get; set; }
    public int CharacterId { get; set; }

    /// <summary>
    /// An NPC's row (design/BATTLE_MAP.md "Built (stage 10)": what an NPC agent's NPC has seen),
    /// kept apart from the party's: a player's view, Shared vision and the fog brush never use it.
    /// </summary>
    public bool IsNpc { get; set; }

    /// <summary>Cells across.</summary>
    public int Columns { get; set; }

    /// <summary>Cells down.</summary>
    public int Rows { get; set; }

    /// <summary>A cell's side in grid squares.</summary>
    public double CellSize { get; set; }

    /// <summary>The bits, <c>(Columns × Rows + 7) / 8</c> bytes.</summary>
    public byte[] Mask { get; set; } = [];

    /// <summary>The tokens the character has seen: where and when it last saw each.</summary>
    public List<SceneLastSeenDto> LastSeen { get; set; } = [];

    public DateTime UpdatedAt { get; set; }
}

/// <summary>Where a character last saw a token (or sees it now).</summary>
public class SceneLastSeenDto
{
    public Guid TokenId { get; set; }

    /// <summary>The token's middle when last seen, in grid squares.</summary>
    public double X { get; set; }

    public double Y { get; set; }

    /// <summary>The table's game time (seconds) when it was last seen.</summary>
    public long GameTime { get; set; }

    /// <summary>The character sees it now (no marker is drawn for it).</summary>
    public bool Visible { get; set; }

    /// <summary>
    /// The spot it was last seen at has been out of the character's sight since: seeing the spot
    /// again with the token not there clears the marker.
    /// </summary>
    public bool SpotHidden { get; set; }
}

/// <summary>What a search found (design/BATTLE_MAP.md "Built (stage 22)").</summary>
public enum SceneFindKind
{
    /// <summary>A secret door (a wall's id in the scene's document).</summary>
    Door = 0,

    /// <summary>A trap region (a region's id in the scene's document).</summary>
    Region = 1,

    /// <summary>A token the GM hides from players (a token's id).</summary>
    Token = 2
}

/// <summary>
/// One thing a character found on a scene by searching (design/BATTLE_MAP.md "Built (stage 22)"): one row of
/// <c>SceneFinds</c>, kept with the scene's exploration and deleted with it (the scene, the table, the character,
/// the character leaving the table).
/// </summary>
public class SceneFindDto
{
    public int SceneId { get; set; }
    public int CharacterId { get; set; }
    public SceneFindKind Kind { get; set; }

    /// <summary>The door's, region's or token's id.</summary>
    public Guid ThingId { get; set; }

    /// <summary>The table's game time (seconds) when it was found.</summary>
    public long GameTime { get; set; }
}
