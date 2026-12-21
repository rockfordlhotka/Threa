using System;
using System.Collections.Generic;
using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// The hazards on a map (design/BATTLE_MAP.md "Regions and triggers", "Built (stage 22)"): a region with at
/// least one trigger that could still fire on its own - not one the GM fires by hand
/// (<see cref="MapTriggerWhen.Manual"/>), not a disarmed one (<see cref="MapRegionTriggerDto.Armed"/> false)
/// and not a once-only one that has fired (<see cref="MapRegionTriggerDto.OnceOnly"/> with
/// <see cref="MapRegionTriggerDto.Fired"/>), as <see cref="RegionTriggers.Fires"/> checks. A pressure plate,
/// a pit, a glyph: what a player character finds by searching (<see cref="MapSearch"/>). A disarmed or spent
/// trap is not a hazard: not listed, not avoided.
/// <list type="bullet">
/// <item>An NPC is the GM's and knows what is hidden (<see cref="MapSearch.NpcsDontSearch"/>), so the NPC
/// agent's <c>get_surroundings</c> lists them and <c>move</c> steps round the ones that would fire on it.</item>
/// <item>A region a power drew on a place counts: its triggers are the GM's either way.</item>
/// </list>
/// </summary>
public static class MapHazards
{
    /// <summary>How many straight pieces a circle's outline is drawn with when a way is planned round it
    /// (as <see cref="MapShapes.ConeArcSegments"/> draws a cone's arc).</summary>
    public const int CircleSegments = 16;

    /// <summary>
    /// Whether the region has a trigger that could still fire on its own: not only the GM's hand, and not a
    /// disarmed or a spent once-only one (the checks <see cref="RegionTriggers.CouldFire"/> shares with
    /// <see cref="RegionTriggers.Fires"/>).
    /// </summary>
    public static bool HasTrigger(MapRegionDto region) =>
        region.Triggers.Any(RegionTriggers.CouldFire);

    /// <summary>
    /// The document's hazard regions: on a layer in play (<see cref="MapLayers.RegionsInPlay"/>, the map's own
    /// rule for what works) with a trigger that could still fire on its own.
    /// </summary>
    public static IReadOnlyList<MapRegionDto> InPlay(MapDocumentDto doc) =>
        [.. MapLayers.RegionsInPlay(doc).Where(HasTrigger)];

    /// <summary>
    /// Whose tokens the region's own triggers fire on - across the ones that could still fire: the one they
    /// agree on, or <see cref="MapTriggerWho.Anyone"/> when they differ.
    /// </summary>
    public static MapTriggerWho FiresOn(MapRegionDto region)
    {
        var who = region.Triggers.Where(RegionTriggers.CouldFire).Select(t => t.Who).Distinct().ToList();
        return who.Count == 1 ? who[0] : MapTriggerWho.Anyone;
    }

    /// <summary>
    /// Whether the region fires on an NPC (a trigger for anyone or for NPCs that could still fire): the NPCs'
    /// side's trap, the one <c>move</c> steps round. One that fires only on PCs is safe for them - and a place
    /// to lure PCs over. A disarmed or spent trigger doesn't count: such a trap is not avoided.
    /// </summary>
    public static bool HurtsNpcs(MapRegionDto region) =>
        region.Triggers.Any(t => RegionTriggers.CouldFire(t) &&
            t.Who is MapTriggerWho.Anyone or MapTriggerWho.NpcsOnly);

    /// <summary>
    /// The region's outline as wall segments, for a way planned round it: a polygon's edges, a circle's as a
    /// <see cref="CircleSegments"/>-sided polygon. Movement only - a trap is not seen, so it blocks no sight.
    /// </summary>
    public static IReadOnlyList<MapWall> Outline(MapRegionDto region, double metersPerSquare)
    {
        if (MapMovement.Shape(region, metersPerSquare) is not { } shape)
            return [];
        var points = shape switch
        {
            MapCircle circle => Enumerable.Range(0, CircleSegments)
                .Select(i => circle.Center + MapPoint.FromDegrees(i * 360.0 / CircleSegments, circle.Radius))
                .ToList(),
            MapPolygon polygon => [.. polygon.Points],
            _ => []
        };
        var walls = new List<MapWall>(points.Count);
        for (var i = 0; i < points.Count; i++)
            walls.Add(new MapWall(points[i], points[(i + 1) % points.Count]) { Id = $"{region.Id}:{i}" });
        return walls;
    }

    /// <summary>
    /// How far the token's edge is from the region's nearest point, in meters (0 when it stands in the
    /// region): the distance <c>get_surroundings</c>' Hazards gives. "In" is the same strict test the
    /// region's own reads use (<see cref="RegionTriggers.Inside(IMapShape, MapPoint)"/>): a token whose
    /// middle is on the edge isn't in it.
    /// </summary>
    public static double DistanceTo(MapFootprint from, MapRegionDto region, double metersPerSquare)
    {
        if (MapMovement.Shape(region, metersPerSquare) is not { } shape || RegionTriggers.Inside(shape, from.Center))
            return 0;
        var distance = shape switch
        {
            MapCircle circle => from.Center.DistanceTo(circle.Center) - circle.Radius,
            MapPolygon polygon => polygon.Points
                .Select((a, i) => MapGeometry.DistanceToSegment(from.Center, a,
                    polygon.Points[(i + 1) % polygon.Points.Count]))
                .DefaultIfEmpty(double.MaxValue)
                .Min(),
            _ => double.MaxValue
        };
        return Math.Max(0, distance - from.Radius);
    }
}
