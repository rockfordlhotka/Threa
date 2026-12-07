using System;
using System.Collections.Generic;
using System.Linq;
using GameMechanics.Effects;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// The lights a character carries on the map (design/BATTLE_MAP.md "Carried lights: items and effects
/// (stage 14)"): its active effects' lights (<see cref="SceneTokenCharacterDto.Lights"/>, read with the
/// token), each centered on its token, a cone turned by the token's facing. A carried light is the same
/// one light shape as a map light's: in meters on the effect, converted to squares with the map's scale
/// into the document's light (<see cref="ToMapLight"/>), which <see cref="MapLightField.ToGeometry"/>
/// turns into the geometry's.
/// </summary>
public static class CarriedLights
{
    /// <summary>Whether a token carries any light (a character token whose effects give one).</summary>
    public static bool Any(SceneTokenDto token) =>
        token.Kind == SceneTokenKind.Character && token.Character is { Lights.Count: > 0 } c && c.Lights.Any(l => l.GivesLight);

    /// <summary>
    /// A carried light as a document light on <paramref name="token"/>: in squares (meters over the
    /// map's <paramref name="metersPerSquare"/>), at the token's middle, its cone pointing the token's
    /// facing (<see cref="MapFacing.Of"/>) turned by the light's own direction (degrees clockwise from up,
    /// as the document has it).
    /// </summary>
    public static MapLightDto ToMapLight(SceneTokenDto token, EffectLightDto light, double metersPerSquare)
    {
        var normalized = EffectLights.Normalize(light);
        var mps = metersPerSquare > 0 ? metersPerSquare : GameRules.DefaultMetersPerSquare;
        return new MapLightDto
        {
            Id = token.Id,
            Position = new MapPointDto { X = token.X, Y = token.Y },
            BrightRadius = normalized.BrightMeters / mps,
            DimRadius = normalized.DimMeters / mps,
            Color = normalized.Color,
            Angle = normalized.Angle,
            Rotation = MapFacing.Normalize(MapFacing.Of(token) + normalized.Direction),
            BlockedByWalls = true,
            On = true,
            Flicker = normalized.Flicker
        };
    }

    /// <summary>
    /// The lights <paramref name="token"/> carries, in meters for the geometry: none for an object
    /// token, a token whose character is gone or one whose lights aren't in play
    /// (<see cref="MapLightField.LightsInPlay"/>; a hidden carrier's still are). Each cone points
    /// <see cref="MapFacing.ConeDirection"/> of the token's facing and the light's direction.
    /// </summary>
    public static IEnumerable<MapLight> For(MapDocumentDto doc, SceneTokenDto token)
    {
        if (token.Kind != SceneTokenKind.Character || token.Character is not { Lights.Count: > 0 } character
            || !MapLightField.LightsInPlay(token, doc))
            yield break;
        var mps = MapWallMapping.MetersPerSquare(doc);
        var index = 0;
        foreach (var light in character.Lights.Where(l => l.GivesLight))
        {
            var geometry = MapLightField.ToGeometry(ToMapLight(token, light, mps), mps);
            yield return geometry with
            {
                Id = $"{token.Id:N}:{index++}",
                RotationDegrees = MapFacing.ConeDirection(MapFacing.Of(token), EffectLights.Normalize(light).Direction)
            };
        }
    }
}
