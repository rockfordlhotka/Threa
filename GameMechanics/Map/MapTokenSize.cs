using GameMechanics.Combat;
using GameMechanics.Reference;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// How big a token is on the map (design/BATTLE_MAP.md "Built (stage 20)"; Rocky 2026-12-08): the one place a
/// stored token's footprint is read. A character token takes its species' size (<see cref="SpeciesSizes.FootprintMeters"/>:
/// Tiny 0.5 m, Small 0.75 m, Medium 1 m, Large 2 m, Huge 3 m) unless the GM sized that token by hand
/// (<see cref="TokenSizer"/>); an object token is the size the GM gave it (<see cref="ObjectTokenEditor"/>). A stored
/// <see cref="SceneTokenDto.SizeMeters"/> of 0 is "not set": that is how a GM-set 1 m is told apart from a token
/// that follows its species. Geometry (distances edge to edge, melee reach, cover, area templates, vision,
/// pathfinding, a move's end) gets it through <see cref="MapQueries.Footprint"/>; the canvas through
/// <see cref="SceneTokenInfo.SizeMeters"/>.
/// </summary>
public static class MapTokenSize
{
    /// <summary>The token's footprint across, in meters.</summary>
    public static double Meters(SceneTokenDto token) =>
        token.SizeMeters > 0 ? token.SizeMeters
        : token.Kind == SceneTokenKind.Character ? SpeciesSizes.FootprintMeters(SpeciesSize(token))
        : MapFootprint.HumanSize;

    /// <summary>The size of the token's character's species (Medium for an object, or a character without one).</summary>
    public static TargetSize SpeciesSize(SceneTokenDto token) => SpeciesSizes.Parse(token.Character?.SpeciesSize);

    /// <summary>A character token the GM sized by hand (its species' size doesn't count).</summary>
    public static bool SetByGm(SceneTokenDto token) => token.Kind == SceneTokenKind.Character && token.SizeMeters > 0;
}
