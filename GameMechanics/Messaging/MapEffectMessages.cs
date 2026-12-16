using System;

namespace GameMechanics.Messaging;

/// <summary>
/// A point a map effect plays at, in grid squares. <see cref="TokenId"/> is the token it is
/// anchored at (the attacker, the target, the patient), so a viewer who wasn't sent that token
/// isn't sent the point either (<see cref="Map.MapEffectVisibility"/>); null for a bare point (a
/// template's middle).
/// </summary>
public sealed record MapEffectPoint(double X, double Y, Guid? TokenId = null);

/// <summary>
/// A transient animation on a table's map (design/BATTLE_MAP.md "Effects"): a shot from the
/// attacker to the target, an impact, an explosion, a heal. Nothing is stored and nothing changes:
/// each map view plays it if its viewer may see where it happens, then forgets it. The names are
/// data (<see cref="Map.MapEffectNames"/>); the canvas has the animations and draws a plain marker
/// for a name it doesn't know.
/// </summary>
public sealed class MapEffectMessage
{
    public Guid TableId { get; init; }

    /// <summary>The scene it happens on (a view of another scene ignores it).</summary>
    public int SceneId { get; init; }

    /// <summary>The effect's name (<see cref="Map.MapEffectNames"/>; lower case).</summary>
    public string Effect { get; init; } = string.Empty;

    /// <summary>Where it starts (a shot's attacker), or where a one-point effect plays.</summary>
    public MapEffectPoint? From { get; init; }

    /// <summary>Where it ends (a shot's target); null for a one-point effect.</summary>
    public MapEffectPoint? To { get; init; }

    /// <summary>An area's radius in meters (an explosion), or null.</summary>
    public double? Radius { get; init; }

    /// <summary>A CSS hex color (#rgb or #rrggbb), or null for the effect's own.</summary>
    public string? Color { get; init; }

    public DateTime Timestamp { get; init; } = DateTime.UtcNow;

    /// <summary>
    /// For the GM's map only: what an invisible power does (Rocky 2026-12-16: silence isn't seen,
    /// <c>PowerCasting.IsVisible</c>); a player's map (and the GM's "See as") never plays it.
    /// </summary>
    public bool GmOnly { get; init; }

    /// <summary>Where it happens: the end point, else the start.</summary>
    public MapEffectPoint? Where => To ?? From;
}

/// <summary>
/// The per-table stream of <see cref="MapEffectMessage"/>s (in-process: <c>AddInMemoryMessaging</c>),
/// next to <see cref="IMapUpdateService"/> and used the same way: the server publishes, each map
/// view subscribes for its table and filters for its viewer.
/// </summary>
public interface IMapEffectService
{
    void Publish(MapEffectMessage message);

    /// <summary>Calls <paramref name="onMessage"/> for each effect at <paramref name="tableId"/>
    /// (on the publisher's thread) until the returned handle is disposed.</summary>
    IDisposable Subscribe(Guid tableId, Action<MapEffectMessage> onMessage);
}
