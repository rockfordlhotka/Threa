using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// Magical darkness on a scene (design/BATTLE_MAP.md "Darkness, invisibility and senses (stage 15)";
/// GAME_RULES_SPECIFICATION.md "Light and Darkness"): the darkness regions in play
/// (<see cref="MapRegionDto.Darkness"/>) and the darkness round characters whose effects give one
/// (<see cref="EffectVisionDto.DarknessMeters"/>, moving with the token; a hidden NPC's too, as its
/// light does). Each zone is a polygon in meters (a circle as <see cref="MapShapes.Cone"/>'s 32 corners
/// on it), so what is inside and where its edge stops sight are the same shape. Inside, the light is
/// Dark whatever reaches it and a light there is swallowed (<see cref="MapLightField"/>); its edge is a
/// wall that stops sight and light, not movement (<see cref="EdgeWalls"/>), for viewers on either side.
/// </summary>
public static class MapDarkness
{
    /// <summary>The id prefix of the walls a darkness zone's edge makes (never a document wall's).</summary>
    public const string WallIdPrefix = "darkness:";

    /// <summary>The zones on a scene with document <paramref name="doc"/> and <paramref name="tokens"/>, meters.</summary>
    public static IReadOnlyList<MapPolygon> Zones(MapDocumentDto doc, IEnumerable<SceneTokenDto> tokens)
    {
        var mps = MapWallMapping.MetersPerSquare(doc);
        var zones = new List<MapPolygon>();
        foreach (var region in MapLayers.RegionsInPlay(doc).Where(r => r.Darkness))
        {
            switch (MapMovement.Shape(region, mps))
            {
                case MapCircle circle:
                    zones.Add(Circle(circle.Center, circle.Radius));
                    break;
                case MapPolygon polygon:
                    zones.Add(polygon);
                    break;
            }
        }
        foreach (var token in tokens)
        {
            if (TokenRadius(token) is { } meters)
                zones.Add(Circle(new MapPoint(token.X * mps, token.Y * mps), meters));
        }
        return zones;
    }

    /// <summary>
    /// The darkness a token's character gives off, in meters (the largest of its effects'), or null for
    /// none: an object token, a character that is gone, or no effect with a darkness radius.
    /// </summary>
    public static double? TokenRadius(SceneTokenDto token) =>
        token.Kind == SceneTokenKind.Character && token.Character is { Vision.Count: > 0 } c
            && c.Vision.Max(v => v.DarknessMeters) is var r && double.IsFinite(r) && r > MapGeometry.Epsilon
            ? Math.Min(r, Effects.EffectVision.MaxMeters)
            : null;

    /// <summary>A darkness circle as the polygon the geometry uses (its corners on the circle).</summary>
    public static MapPolygon Circle(MapPoint center, double radius) => MapShapes.Cone(center, 0, 360, radius);

    /// <summary>Whether <paramref name="point"/> is inside any of the zones (the edge counts).</summary>
    public static bool Contains(IReadOnlyList<MapPolygon> zones, MapPoint point)
    {
        foreach (var zone in zones)
        {
            if (zone.Contains(point))
                return true;
        }
        return false;
    }

    /// <summary>
    /// The walls the zones' edges are: they stop sight and light (from both sides), never movement, so a
    /// viewer outside doesn't see into or past the darkness and one inside doesn't see out.
    /// </summary>
    public static IEnumerable<MapWall> EdgeWalls(IReadOnlyList<MapPolygon> zones)
    {
        for (var z = 0; z < zones.Count; z++)
        {
            var points = zones[z].Points;
            for (var i = 0; i < points.Count; i++)
            {
                var a = points[i];
                var b = points[(i + 1) % points.Count];
                if (a.DistanceTo(b) <= MapGeometry.Epsilon)
                    continue;
                yield return new MapWall(a, b)
                {
                    Id = string.Create(CultureInfo.InvariantCulture, $"{WallIdPrefix}{z}:{i}"),
                    Move = WallRestriction.None,
                    Sight = WallRestriction.Normal,
                    Light = WallRestriction.Normal
                };
            }
        }
    }

    /// <summary>The cells (of <paramref name="shape"/>'s grid) whose middle is in a zone; null when there are none.</summary>
    public static FogMask? Cells(IReadOnlyList<MapPolygon> zones, FogMask shape, double metersPerSquare)
    {
        if (zones.Count == 0)
            return null;
        var cells = shape.Empty();
        foreach (var zone in zones)
            cells.FillPolygon(zone.Points.Select(p => new MapPoint(p.X / metersPerSquare, p.Y / metersPerSquare)).ToList());
        return cells;
    }

    /// <summary>
    /// What the darkness regions of <paramref name="doc"/> are (ids and shapes), to tell whether a region
    /// edit changed them (the region editor publishes a vision change then).
    /// </summary>
    public static string RegionsKey(MapDocumentDto doc)
    {
        var key = new StringBuilder();
        foreach (var r in doc.Regions.Where(r => r.Darkness).OrderBy(r => r.Id))
        {
            key.Append(CultureInfo.InvariantCulture, $"|{r.Id:N},{r.LayerId:N},{(int)r.Shape},{r.Radius:R}");
            foreach (var p in r.Points)
                key.Append(CultureInfo.InvariantCulture, $",{p.X:R},{p.Y:R}");
        }
        return key.ToString();
    }
}
