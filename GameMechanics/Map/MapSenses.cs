using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GameMechanics.Effects;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// A viewer's senses on the map (design/BATTLE_MAP.md "Darkness, invisibility and senses (stage 15)";
/// GAME_RULES_SPECIFICATION.md "Senses"): its character's active effects' sight settings
/// (<see cref="SceneTokenCharacterDto.Vision"/>, read with the token) put together: the best of each.
/// Darkvision and thermal sight see into magical darkness only from an effect that says so
/// (<see cref="EffectVisionDto.PiercesDarkness"/>), so those are kept apart.
/// </summary>
/// <param name="LowLight">Dim counts as Bright (what it sees doesn't change; the light it sees in does).</param>
/// <param name="DarkvisionMeters">Dark counts as Dim within this many meters of its token's middle (not in magical darkness).</param>
/// <param name="PiercingDarkvisionMeters">Darkvision that sees into and through magical darkness.</param>
/// <param name="Thermal">Sees warm characters in the dark as Dim (not in magical darkness).</param>
/// <param name="ThermalPierces">Thermal sight that sees into and through magical darkness.</param>
/// <param name="SeeInvisible">Sees invisible characters.</param>
public sealed record MapSenses(bool LowLight, double DarkvisionMeters, double PiercingDarkvisionMeters, bool Thermal,
    bool ThermalPierces, bool SeeInvisible)
{
    /// <summary>Ordinary sight: no senses.</summary>
    public static MapSenses None { get; } = new(false, 0, 0, false, false, false);

    /// <summary>Whether any sense sees into magical darkness (the viewer's sight is worked out without its edges too).</summary>
    public bool PiercesDarkness => PiercingDarkvisionMeters > 0 || ThermalPierces;

    /// <summary>The farthest darkvision of either kind.</summary>
    public double AnyDarkvisionMeters => Math.Max(DarkvisionMeters, PiercingDarkvisionMeters);

    /// <summary>The senses a token's character has (none for an object token or a character that is gone).</summary>
    public static MapSenses Of(SceneTokenDto token) =>
        token.Kind == SceneTokenKind.Character && token.Character is { Vision.Count: > 0 } c ? Of(c.Vision) : None;

    /// <summary>The senses a character's effects' sight settings give together.</summary>
    public static MapSenses Of(IEnumerable<EffectVisionDto> settings)
    {
        var all = settings.Select(EffectVision.Normalize).ToList();
        if (all.Count == 0)
            return None;
        return new MapSenses(
            all.Any(v => v.LowLight),
            all.Max(v => v.DarkvisionMeters),
            all.Where(v => v.PiercesDarkness).Select(v => v.DarkvisionMeters).DefaultIfEmpty(0).Max(),
            all.Any(v => v.Thermal),
            all.Any(v => v.Thermal && v.PiercesDarkness),
            all.Any(v => v.SeeInvisible));
    }

    /// <summary>
    /// The light a viewer with these senses sees in, at <paramref name="meters"/> from its token's middle,
    /// where the light is <paramref name="level"/> (magical darkness: Dark, and
    /// <paramref name="inMagicalDarkness"/>): low-light vision makes Dim Bright, darkvision makes Dark Dim
    /// within its range (in magical darkness only darkvision that pierces it). Thermal sight isn't here:
    /// it sees creatures, not the light (<see cref="MapVision.See"/>).
    /// </summary>
    public LightLevel Perceived(LightLevel level, double meters, bool inMagicalDarkness = false)
    {
        // Low-light vision brightens real dim light; darkvision's dim stays dim (Rocky 2026-12-07: it counts
        // as Dim for how far it's seen through the scene's visibility, too)
        if (level == LightLevel.Dim)
            return LowLight ? LightLevel.Bright : level;
        if (level == LightLevel.Dark)
        {
            var range = inMagicalDarkness ? PiercingDarkvisionMeters : AnyDarkvisionMeters;
            if (range > 0 && meters <= range + MapGeometry.Epsilon)
                return LightLevel.Dim;
        }
        return level;
    }

    /// <summary>A short key for the vision state (senses change what a viewer sees).</summary>
    public string Key => this == None
        ? ""
        : string.Create(CultureInfo.InvariantCulture,
            $"{(LowLight ? 1 : 0)}{DarkvisionMeters:R}/{PiercingDarkvisionMeters:R}{(Thermal ? "t" : "")}{(ThermalPierces ? "T" : "")}{(SeeInvisible ? "i" : "")}");
}

/// <summary>
/// What a viewer's senses need to know of a token they look at (stage 15): whether it is invisible (its
/// character's effects) and whether it is warm (a character, not marked <see cref="SceneTokenCharacterDto.IsCold"/>;
/// an object never is).
/// </summary>
public readonly record struct MapTargetTraits(bool Invisible, bool Warm)
{
    /// <summary>An ordinary visible, cold thing (an object).</summary>
    public static MapTargetTraits Plain => new(false, false);

    /// <summary>A token's traits.</summary>
    public static MapTargetTraits Of(SceneTokenDto token) =>
        token.Kind == SceneTokenKind.Character && token.Character is { } c
            ? new MapTargetTraits(c.Vision.Any(v => v.Invisible), !c.IsCold)
            : Plain;

    /// <summary>A short key for the vision state.</summary>
    public string Key => (Invisible ? "i" : "") + (Warm ? "w" : "");
}

/// <summary>How a viewer takes in a token (stage 15; what stage 16's rules need).</summary>
public enum MapSighting
{
    /// <summary>Not seen: out of sight, in the dark beyond what it senses, in magical darkness, or invisible.</summary>
    Unseen,

    /// <summary>
    /// Only sensed: within <see cref="MapVision.SeesWithoutLightMeters"/> in the dark (GAME_RULES "Light and
    /// Darkness", BATTLE_MAP Questions #3): shown to the player, but unseen for the rules (stage 16).
    /// </summary>
    Sensed,

    /// <summary>Seen: in light, or by a sense (darkvision, thermal sight).</summary>
    Seen
}
