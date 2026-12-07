using GameMechanics.Combat;

namespace GameMechanics.Map;

/// <summary>
/// How much a wall restricts one sense (design/BATTLE_MAP.md "Model"; Foundry's none/limited/normal).
/// </summary>
public enum WallRestriction
{
    /// <summary>Doesn't restrict it.</summary>
    None,

    /// <summary>Passes one such wall but not a second (Foundry's terrain wall): a ray that crosses
    /// two limited walls stops at the second. For movement it is the same as Normal.</summary>
    Limited,

    /// <summary>Stops it.</summary>
    Normal
}

/// <summary>
/// The things a wall can restrict, each set on its own.
/// </summary>
public enum WallSense
{
    Move,
    Sight,
    Light
}

/// <summary>
/// Which side a wall restricts from. Sides are seen looking from <see cref="MapWall.A"/> to
/// <see cref="MapWall.B"/> on the map as drawn (Y down).
/// </summary>
public enum WallDirection
{
    /// <summary>Restricts from both sides.</summary>
    Both,

    /// <summary>Restricts only what comes from its left side; seen and passed through from the right.</summary>
    Left,

    /// <summary>Restricts only what comes from its right side.</summary>
    Right
}

/// <summary>Whether a wall is a door.</summary>
public enum DoorKind
{
    None,
    Door,

    /// <summary>A door the players don't know is there until it is found.</summary>
    Secret,

    /// <summary>A shuttered window (stage 12): opened and closed as a door is, but it stops movement
    /// either way; open, it lets sight and light through.</summary>
    Shutter
}

/// <summary>A door's state. An open door restricts nothing (open shutters still stop movement); closed and locked doors are walls.</summary>
public enum DoorState
{
    Closed,
    Open,
    Locked
}

/// <summary>
/// A wall segment from <see cref="A"/> to <see cref="B"/>, in meters (design/BATTLE_MAP.md "Model").
/// </summary>
public sealed record MapWall(MapPoint A, MapPoint B)
{
    public string Id { get; init; } = "";
    public WallRestriction Move { get; init; } = WallRestriction.Normal;
    public WallRestriction Sight { get; init; } = WallRestriction.Normal;
    public WallRestriction Light { get; init; } = WallRestriction.Normal;
    public WallDirection Direction { get; init; } = WallDirection.Both;
    public DoorKind Door { get; init; } = DoorKind.None;
    public DoorState DoorState { get; init; } = DoorState.Closed;

    /// <summary>The outline of an object (a pillar, a table) rather than a wall.</summary>
    public bool IsObject { get; init; }

    /// <summary>The cover an object gives a target right behind it (the low-wall rule,
    /// <see cref="MapCover.Suggest"/>).</summary>
    public CoverType Cover { get; init; } = CoverType.None;

    /// <summary>Whether this is a door standing open.</summary>
    public bool IsOpenDoor => Door != DoorKind.None && DoorState == DoorState.Open;

    /// <summary>How much this wall restricts <paramref name="sense"/> as it stands now: an open door
    /// restricts nothing (open shutters let sight and light through, not movement), and movement is
    /// either stopped or not.</summary>
    public WallRestriction RestrictionFor(WallSense sense)
    {
        if (IsOpenDoor && !(Door == DoorKind.Shutter && sense == WallSense.Move))
            return WallRestriction.None;
        var restriction = sense switch
        {
            WallSense.Move => Move,
            WallSense.Sight => Sight,
            _ => Light
        };
        if (sense == WallSense.Move && restriction == WallRestriction.Limited)
            return WallRestriction.Normal;
        return restriction;
    }

    /// <summary>Whether this wall restricts something coming from <paramref name="origin"/>: always
    /// for a two-way wall; for a one-way wall only from the restricting side. A point on the wall's
    /// line counts as neither side, so it isn't restricted by a one-way wall.</summary>
    public bool RestrictsFrom(MapPoint origin)
    {
        if (Direction == WallDirection.Both)
            return true;
        // Y grows downwards, so a positive cross product is the right-hand side looking from A to B.
        var side = MapPoint.Cross(B - A, origin - A);
        return Direction == WallDirection.Left ? side < -MapGeometry.Epsilon : side > MapGeometry.Epsilon;
    }
}
