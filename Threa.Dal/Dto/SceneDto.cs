using System;

namespace Threa.Dal.Dto;

/// <summary>
/// A map in play at a table (design/BATTLE_MAP.md "Scene"): one row of the <c>Scenes</c> table. The
/// <see cref="Document"/> is a snapshot of the library map's document taken when the scene was made,
/// so editing the library map later doesn't change a running scene. Tokens are rows of their own
/// (<see cref="SceneTokenDto"/>).
/// </summary>
public class SceneDto
{
    public int Id { get; set; }

    /// <summary>The table the scene belongs to.</summary>
    public Guid TableId { get; set; }

    /// <summary>The library map it was made from (null if made otherwise; the map may since be deleted).</summary>
    public int? SourceMapId { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>The stored row's version (changes with the document, not with tokens or the lock).</summary>
    public int Version { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary>The GM has locked token movement: players can't move their tokens.</summary>
    public bool TokensLocked { get; set; }

    /// <summary>The map document (grid, layers, images, walls...), coordinates in grid squares.</summary>
    public MapDocumentDto Document { get; set; } = new();

    /// <summary>Whose sight a player's view follows (its own column, like the token lock).</summary>
    public SceneVisionMode VisionMode { get; set; }

    /// <summary>
    /// How far one can see through the air (fog, rain, a blizzard, haze), in meters; null: clear, sight
    /// reaches as far as the map does (design/BATTLE_MAP.md "Visibility", Rocky 2026-12-07). Its own
    /// column, like the vision mode.
    /// </summary>
    public double? VisibilityMeters { get; set; }

    /// <summary>
    /// The GM shows players the whole map (design/BATTLE_MAP.md "Built (stage 23)"): no fog for players,
    /// every token players may see is shown, whoever sees it. It changes what they are shown, not the rules
    /// (attacks, refusals, light and NPCs' sight still use each character's own sight). Off by default; its own column.
    /// </summary>
    public bool PlayersSeeAll { get; set; }
}

/// <summary>A scene in a table's list of scenes: the row without its document.</summary>
public class SceneSummaryDto
{
    public int Id { get; set; }
    public Guid TableId { get; set; }
    public int? SourceMapId { get; set; }
    public string Name { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public int WidthSquares { get; set; }
    public int HeightSquares { get; set; }
    public int TokenCount { get; set; }
}

/// <summary>What a token stands for.</summary>
public enum SceneTokenKind
{
    /// <summary>A player character or NPC (<see cref="SceneTokenDto.CharacterId"/>).</summary>
    Character = 0,

    /// <summary>A thing: loot, a torch on the floor, a barricade.</summary>
    Object = 1
}

/// <summary>
/// The sprint a token's character took this round (MOVEMENT.md "Combat Movement (Per Round)"),
/// highest last: a round's movement limit is the highest one taken (sprints don't add up).
/// </summary>
public enum TokenRoundSprint
{
    /// <summary>No sprint: free positioning, 4 m.</summary>
    None = 0,

    /// <summary>A sprint action: 9 m.</summary>
    Sprint = 1,

    /// <summary>A full-round sprint: 25 m.</summary>
    FullRound = 2
}

/// <summary>
/// How a character token's character is standing (design/BATTLE_MAP.md "Prone and crouching (stage 21)";
/// Rocky 2026-12-08). Against a ranged attack crouching and prone each give +2 TV; a prone token crawls
/// (1 m a round, no sprint).
/// </summary>
public enum TokenPosture
{
    /// <summary>Standing: the default.</summary>
    Standing = 0,

    /// <summary>Crouching: +2 TV against ranged attacks; movement as standing.</summary>
    Crouching = 1,

    /// <summary>Prone: +2 TV against ranged attacks; crawls 1 m a round; standing up is an action in combat.</summary>
    Prone = 2
}

/// <summary>
/// A token on a scene (design/BATTLE_MAP.md "Tokens"): one row of <c>SceneTokens</c>, so a move is a
/// single-row write. Positions are the token's middle, in grid squares from the map's top-left.
/// </summary>
public class SceneTokenDto
{
    public Guid Id { get; set; }
    public int SceneId { get; set; }
    public SceneTokenKind Kind { get; set; }

    /// <summary>The character a Character token stands for. A character has at most one token per scene.</summary>
    public int? CharacterId { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>A stored map image to draw instead of the character's portrait (null: the portrait).</summary>
    public int? ImageId { get; set; }

    public double X { get; set; }
    public double Y { get; set; }

    /// <summary>Meters above the ground (counts in distance only).</summary>
    public double Elevation { get; set; }

    /// <summary>Degrees clockwise.</summary>
    public double Rotation { get; set; }

    /// <summary>
    /// The footprint's diameter in meters as set on the token: an object token's size (1.0 for a human-sized
    /// thing), or the size the GM gave a character token by hand. 0 (not set): a character token takes its
    /// species' size, an object 1 m (design/BATTLE_MAP.md "Built (stage 20)"). Readers use the footprint
    /// GameMechanics works out (<c>MapTokenSize.Meters</c>), not this.
    /// </summary>
    public double SizeMeters { get; set; }

    /// <summary>Hidden from players (Object tokens; a Character token follows <c>Character.VisibleToPlayers</c>).</summary>
    public bool Hidden { get; set; }

    /// <summary>
    /// While players don't see it (a hidden object, an NPC hidden from players), the TV a player character's Search
    /// must reach to find it (design/BATTLE_MAP.md "Built (stage 22)"); null: only the GM reveals it.
    /// </summary>
    public int? NoticeTV { get; set; }

    /// <summary>
    /// The layer an Object token is on (design/BATTLE_MAP.md "Built (stage 6)": an Objects layer; it
    /// comes into and goes out of play with that layer). Null for a Character token (the Tokens layer).
    /// </summary>
    public Guid? LayerId { get; set; }

    /// <summary>The item template an Object token stands for (loot, a torch), if any.</summary>
    public int? ItemTemplateId { get; set; }

    /// <summary>A light the token carries or is (a torch on the floor); null for none.</summary>
    public SceneTokenLightDto? Light { get; set; }

    /// <summary>
    /// Meters moved this round, in combat (design/BATTLE_MAP.md "Built (stage 8)"): the length of
    /// each metered move's checked path, added up. Round end, a time skip and combat's start and end
    /// clear it.
    /// </summary>
    public double MovedThisRound { get; set; }

    /// <summary>The sprint the token's character took this round (raises the round's movement limit); cleared with <see cref="MovedThisRound"/>.</summary>
    public TokenRoundSprint RoundSprint { get; set; }

    /// <summary>The token has crossed difficult terrain this round: every move this round has the lower
    /// limit. Cleared with <see cref="MovedThisRound"/>.</summary>
    public bool RoundDifficultTerrain { get; set; }

    /// <summary>
    /// How a character token's character stands (stage 21): standing, crouching or prone. Kept until changed
    /// (rounds and combat's end don't clear it); always <see cref="TokenPosture.Standing"/> for an object token.
    /// </summary>
    public TokenPosture Posture { get; set; }

    /// <summary>
    /// The token's character as stored now (read with the token, not stored with it); null for an
    /// Object token or a character that no longer exists.
    /// </summary>
    public SceneTokenCharacterDto? Character { get; set; }
}

/// <summary>
/// A light a token carries (design/BATTLE_MAP.md "Tokens": a carried or placed light) around the token's
/// middle, stopped by walls that stop light, as a document light is. Radii in grid squares; a cone
/// (stage 12) points where the token's <see cref="SceneTokenDto.Rotation"/> does.
/// </summary>
public class SceneTokenLightDto
{
    public double BrightRadius { get; set; }
    public double DimRadius { get; set; }

    /// <summary>CSS hex color, <c>#RRGGBB</c>.</summary>
    public string Color { get; set; } = "#FFCC66";

    /// <summary>The cone's width in degrees; 360 (or 0) lights all round.</summary>
    public double Angle { get; set; } = 360;

    /// <summary>Fire: drawn flickering (cosmetic).</summary>
    public bool Flicker { get; set; }

    /// <summary>A copy.</summary>
    public SceneTokenLightDto Copy() => new() { BrightRadius = BrightRadius, DimRadius = DimRadius, Color = Color, Angle = Angle, Flicker = Flicker };
}

/// <summary>What a token's reader needs of its character.</summary>
public class SceneTokenCharacterDto
{
    public string Name { get; set; } = string.Empty;
    public int PlayerId { get; set; }
    public bool IsNpc { get; set; }
    public bool VisibleToPlayers { get; set; } = true;
    public string ImageUrl { get; set; } = string.Empty;

    /// <summary>
    /// The stored copy of <see cref="ImageUrl"/> when it is on another site (stage 23: Threa downloads it once
    /// so the map can draw it), a map image id; null when there is none for the current URL (not yet
    /// downloaded, or the download failed).
    /// </summary>
    public int? PortraitImageId { get; set; }

    /// <summary>The NPC's side (a player character's is unused).</summary>
    public NpcDisposition Disposition { get; set; } = NpcDisposition.Hostile;

    // Whether the character can act, as stored (for the map's movement rules)
    public bool IsDead { get; set; }
    public bool IsPassedOut { get; set; }
    public int FatValue { get; set; }
    public int VitValue { get; set; }

    /// <summary>
    /// The lights its active effects give (stage 14: a lit torch, a glowing spell), as stored now, in
    /// meters; read with the token so vision doesn't load characters. Empty: none.
    /// </summary>
    public System.Collections.Generic.List<EffectLightDto> Lights { get; set; } = [];

    /// <summary>
    /// What its active effects do to sight (stage 15: magical darkness round it, invisibility, senses),
    /// as stored now, in meters; read with the token as <see cref="Lights"/> are. Empty: nothing.
    /// </summary>
    public System.Collections.Generic.List<EffectVisionDto> Vision { get; set; } = [];

    /// <summary>The creature gives off no heat (undead, a robot): thermal sight doesn't see it (stage 15).</summary>
    public bool IsCold { get; set; }

    /// <summary>
    /// Whether any of its active (not expired) effects' states carry power tags, outside sources or a
    /// suppression - the SQL read sets it over the stored rows. GameMechanics' suppression reads the tokens
    /// with it: when no token's effects carry any of them, no suppressor is on the scene and nothing can be
    /// paused, so the tokens keep what the SQL read gave them without another query (the third review's
    /// finding 5).
    /// </summary>
    public bool SuppressionRelevant { get; set; }

    /// <summary>
    /// Its species' size as stored (<see cref="Species.Size"/>; stage 20): the token's footprint unless the GM
    /// sized the token. Null when the species has none (or is gone): Medium.
    /// </summary>
    public string? SpeciesSize { get; set; }
}

/// <summary>
/// Who uses a stored map image (the <c>MapImageUses</c> index kept by map saves and scene creation):
/// the owners of library maps that place it and the tables with a scene that does.
/// </summary>
public class MapImageUsesDto
{
    public System.Collections.Generic.List<int> MapOwnerIds { get; set; } = [];
    public System.Collections.Generic.List<Guid> SceneTableIds { get; set; } = [];

    /// <summary>The characters whose stored portrait it is (stage 23; <c>CharacterPortraits</c>).</summary>
    public System.Collections.Generic.List<int> PortraitCharacterIds { get; set; } = [];
}

/// <summary>
/// A character's portrait from another site, downloaded and stored as a map image (design/BATTLE_MAP.md
/// "Built (stage 23)"): one row of <c>CharacterPortraits</c> per character, for the URL it was taken from.
/// </summary>
public class CharacterPortraitDto
{
    public int CharacterId { get; set; }

    /// <summary>The portrait URL the copy was taken from (the character's <c>ImageUrl</c> then).</summary>
    public string SourceUrl { get; set; } = string.Empty;

    /// <summary>The stored image; null when the last download failed.</summary>
    public int? ImageId { get; set; }

    /// <summary>When it was last downloaded or tried (UTC).</summary>
    public DateTime AttemptedAt { get; set; }
}

/// <summary>A scene's settings for what players are shown (no document): <c>ISceneDal.GetViewSettingsAsync</c>.</summary>
public class SceneViewSettingsDto
{
    public SceneVisionMode VisionMode { get; set; }

    public bool PlayersSeeAll { get; set; }
}

/// <summary>How many portrait copies (<see cref="MapImageDto.PortraitCopy"/>) a player has stored, and their bytes.</summary>
public class PortraitCopyUsageDto
{
    public int Count { get; set; }

    public long Bytes { get; set; }
}
