using System;

namespace GameMechanics.Messaging;

/// <summary>What changed on a table's map.</summary>
public enum MapUpdateKind
{
    /// <summary>A scene became the table's active scene (a new one, or one made before).</summary>
    SceneActivated,

    /// <summary>The table has no active scene now.</summary>
    SceneDeactivated,

    /// <summary>Tokens were placed or removed, or who sees them changed: viewers fetch their view again.</summary>
    TokensChanged,

    /// <summary>One token moved to (<see cref="MapUpdateMessage.X"/>, <see cref="MapUpdateMessage.Y"/>).</summary>
    TokenMoved,

    /// <summary>The GM locked or unlocked token movement.</summary>
    LockChanged,

    /// <summary>Someone pinged a point (transient: nothing is stored).</summary>
    Ping,

    /// <summary>The scene's walls or doors changed (the GM's editor, a door opened or closed): viewers fetch their view again.</summary>
    WallsChanged,

    /// <summary>The scene's vision mode or what characters have explored changed (the GM's switch, fog brush or reset): viewers fetch their view again.</summary>
    VisionChanged,

    /// <summary>The scene's layers changed (a layer revealed or hidden, added or deleted; art or GM notes on one): viewers fetch their view again.</summary>
    LayersChanged,

    /// <summary>The scene's regions or triggers changed (stage 9): the GM's views fetch them again (players aren't sent regions).</summary>
    RegionsChanged,

    /// <summary>A trigger's message (stage 9), <see cref="MapUpdateMessage.Text"/>: to the whole table, or with
    /// <see cref="MapUpdateMessage.TokenId"/> to that token's player (and the GM).</summary>
    TriggerMessage,

    /// <summary>One token turned to face <see cref="MapUpdateMessage.Rotation"/> (stage 13): applied only to a
    /// token the viewer was already sent, as <see cref="TokenMoved"/> is.</summary>
    TokenTurned
}

/// <summary>
/// A change to a table's map (design/BATTLE_MAP.md "Client"), published after it is stored. It says
/// what changed, not what anyone may see: a viewer's page fetches its own <c>SceneView</c> (or, for
/// a move of a token it already shows, moves it), so nothing a player may not see is sent to them.
/// </summary>
public sealed class MapUpdateMessage
{
    public Guid TableId { get; init; }
    public MapUpdateKind Kind { get; init; }

    /// <summary>The scene concerned (null for <see cref="MapUpdateKind.SceneDeactivated"/>).</summary>
    public int? SceneId { get; init; }

    /// <summary>The token that moved or turned (<see cref="MapUpdateKind.TokenMoved"/>, <see cref="MapUpdateKind.TokenTurned"/>).</summary>
    public Guid? TokenId { get; init; }

    /// <summary>Where, in grid squares: a moved token's new middle, or the pinged point.</summary>
    public double X { get; init; }

    /// <summary>Where, in grid squares.</summary>
    public double Y { get; init; }

    /// <summary>A turned token's facing (<see cref="MapUpdateKind.TokenTurned"/>), degrees clockwise from up, 0 to 360.</summary>
    public double Rotation { get; init; }

    /// <summary>Who pinged (<see cref="MapUpdateKind.Ping"/>): a character's name, or "GM".</summary>
    public string? By { get; init; }

    /// <summary>The pinging player's id (0 for an agent), so each player's pings get their own color.</summary>
    public int ByPlayerId { get; init; }

    /// <summary>A trigger's message (<see cref="MapUpdateKind.TriggerMessage"/>).</summary>
    public string? Text { get; init; }

    public DateTime Timestamp { get; init; } = DateTime.UtcNow;
}

/// <summary>
/// The per-table stream of <see cref="MapUpdateMessage"/>s (in-process: <c>AddInMemoryMessaging</c>).
/// The map commands publish; each map view subscribes for its table.
/// </summary>
public interface IMapUpdateService
{
    void Publish(MapUpdateMessage message);

    /// <summary>Calls <paramref name="onMessage"/> for each update at <paramref name="tableId"/>
    /// (on the publisher's thread) until the returned handle is disposed.</summary>
    IDisposable Subscribe(Guid tableId, Action<MapUpdateMessage> onMessage);
}

public static class MapUpdateServiceExtensions
{
    /// <summary>
    /// Tells the table's map views that who is at the table, or who players see, changed (a
    /// character left, an NPC was revealed or hidden): they fetch their view again. Nothing
    /// happens without a service (callers built without messaging).
    /// </summary>
    public static void CharactersChanged(this IMapUpdateService? updates, Guid tableId) =>
        updates?.Publish(new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.TokensChanged });
}
