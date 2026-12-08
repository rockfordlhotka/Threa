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

    /// <summary>
    /// Its far sights (design/BATTLE_MAP.md "Far sight": binoculars, a spyglass, a scope, a far-sight
    /// spell), each a cone aimed by the token's facing: usually none or one.
    /// </summary>
    public IReadOnlyList<MapFarSight> FarSight { get; init; } = [];

    /// <summary>Whether any sense sees into magical darkness (the viewer's sight is worked out without its edges too).</summary>
    public bool PiercesDarkness => PiercingDarkvisionMeters > 0 || ThermalPierces;

    /// <summary>The farthest darkvision of either kind.</summary>
    public double AnyDarkvisionMeters => Math.Max(DarkvisionMeters, PiercingDarkvisionMeters);

    /// <summary>The senses a token's character has (none for an object token or a character that is gone), far sight aimed by its facing.</summary>
    public static MapSenses Of(SceneTokenDto token) =>
        token.Kind == SceneTokenKind.Character && token.Character is { Vision.Count: > 0 } c ? Of(c.Vision, MapFacing.Of(token)) : None;

    /// <summary>
    /// The senses a character's effects' sight settings give together; far sights as cones aimed from a token
    /// facing <paramref name="facing"/> (degrees clockwise from north).
    /// </summary>
    public static MapSenses Of(IEnumerable<EffectVisionDto> settings, double facing = 0)
    {
        var all = settings.Select(EffectVision.Normalize).ToList();
        if (all.Count == 0)
            return None;
        var senses = new MapSenses(
            all.Any(v => v.LowLight),
            all.Max(v => v.DarkvisionMeters),
            all.Where(v => v.PiercesDarkness).Select(v => v.DarkvisionMeters).DefaultIfEmpty(0).Max(),
            all.Any(v => v.Thermal),
            all.Any(v => v.Thermal && v.PiercesDarkness),
            all.Any(v => v.SeeInvisible));
        var far = all.Where(v => v.HasFarSight).Select(v => MapFarSight.Of(v, facing)).Distinct().ToList();
        return far.Count == 0 ? senses : senses with { FarSight = far };
    }

    /// <summary>Whether it has a far sight.</summary>
    public bool HasFarSight => FarSight.Count > 0;

    /// <summary>
    /// What its far sights do toward <paramref name="point"/> from <paramref name="eye"/> (meters): the cones
    /// holding that direction put together (the most magnification, the farthest fog reach, light gathering
    /// if any gathers); null when none holds it (or it has none).
    /// </summary>
    public MapFarSightView? FarSightToward(MapPoint eye, MapPoint point)
    {
        MapFarSightView? view = null;
        foreach (var cone in FarSight)
        {
            if (!cone.Holds(eye, point))
                continue;
            view = view is { } v
                ? new MapFarSightView(Math.Max(v.Magnification, cone.Magnification), Math.Max(v.FogReach, cone.FogReach), v.GathersLight || cone.GathersLight)
                : new MapFarSightView(cone.Magnification, cone.FogReach, cone.GathersLight);
        }
        return view;
    }

    /// <summary>
    /// How many times nearer <paramref name="point"/> looks from <paramref name="eye"/>: its far sight's
    /// magnification when a cone holds the direction, else 1 (what stage 16's noticing at range reads,
    /// <see cref="MapNoticing"/>).
    /// </summary>
    public double MagnificationToward(MapPoint eye, MapPoint point) => FarSightToward(eye, point)?.Magnification ?? 1;

    /// <summary>
    /// The scene's visibility as the viewer has it toward <paramref name="point"/>: <paramref name="visibilityMeters"/>
    /// (null: clear), times its far sight's fog reach where a cone holds the direction (null where it ignores fog).
    /// </summary>
    public double? VisibilityToward(MapPoint eye, MapPoint point, double? visibilityMeters) =>
        visibilityMeters is { } v && FarSightToward(eye, point) is { } far ? far.Visibility(v) : visibilityMeters;

    /// <summary>
    /// The farthest the scene's visibility reaches for it in any direction (its far sights'; null: unlimited,
    /// when clear or a far sight ignores fog).
    /// </summary>
    public double? FarthestVisibility(double? visibilityMeters)
    {
        if (visibilityMeters is not { } v)
            return null;
        var farthest = v;
        foreach (var cone in FarSight)
        {
            if (cone.Visibility(v) is not { } reach)
                return null;
            farthest = Math.Max(farthest, reach);
        }
        return farthest;
    }

    /// <summary>
    /// The light it sees in toward <paramref name="point"/> (stage 16): <see cref="Perceived"/>, and Dim made
    /// Bright where a far sight that gathers light looks.
    /// </summary>
    public LightLevel PerceivedToward(LightLevel level, MapPoint eye, MapPoint point, bool inMagicalDarkness = false) =>
        level == LightLevel.Dim && !inMagicalDarkness && FarSightToward(eye, point) is { GathersLight: true }
            ? LightLevel.Bright
            : Perceived(level, eye.DistanceTo(point), inMagicalDarkness);

    public bool Equals(MapSenses? other) =>
        other is not null && LowLight == other.LowLight && DarkvisionMeters.Equals(other.DarkvisionMeters)
        && PiercingDarkvisionMeters.Equals(other.PiercingDarkvisionMeters) && Thermal == other.Thermal
        && ThermalPierces == other.ThermalPierces && SeeInvisible == other.SeeInvisible && FarSight.SequenceEqual(other.FarSight);

    public override int GetHashCode() =>
        HashCode.Combine(LowLight, DarkvisionMeters, PiercingDarkvisionMeters, Thermal, ThermalPierces, SeeInvisible, FarSight.Count);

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

    /// <summary>A short key for the vision state (senses change what a viewer sees); far sight left out (<see cref="SightKey"/>).</summary>
    public string Key => !LowLight && DarkvisionMeters == 0 && PiercingDarkvisionMeters == 0 && !Thermal && !ThermalPierces && !SeeInvisible
        ? ""
        : string.Create(CultureInfo.InvariantCulture,
            $"{(LowLight ? 1 : 0)}{DarkvisionMeters:R}/{PiercingDarkvisionMeters:R}{(Thermal ? "t" : "")}{(ThermalPierces ? "T" : "")}{(SeeInvisible ? "i" : "")}");

    /// <summary>
    /// The key for the vision state on a scene with visibility <paramref name="visibilityMeters"/> (null: clear):
    /// <see cref="Key"/> and the far sights that change what is seen there (<see cref="MapFarSight.ChangesSight"/>),
    /// a cone with its direction, so turning one makes a new state; a far sight that changes nothing shown (in
    /// clear air) is left out, so turning it recomputes nobody's sight. Its direction still counts for noticing.
    /// </summary>
    public string SightKey(double? visibilityMeters) => Key + string.Concat(FarSight.Select(f => f.KeyFor(visibilityMeters)));
}

/// <summary>
/// A far sight on the map (design/BATTLE_MAP.md "Far sight"): binoculars, a spyglass, a scope or a far-sight
/// spell, a cone from its viewer's token. Within it things look <see cref="Magnification"/> times nearer
/// (for noticing at range, <see cref="MapNoticing"/>) and the scene's visibility reaches <see cref="FogReach"/>
/// times as far (infinity: it ignores the scene's fog); <see cref="GathersLight"/> makes Dim Bright in it.
/// </summary>
/// <param name="Magnification">How many times nearer things look in the cone (1 or more).</param>
/// <param name="AngleDegrees">The cone's width (360: all round).</param>
/// <param name="DirectionDegrees">Where it points, in the geometry's convention (<see cref="MapFacing.ConeDirection"/>: 0 = +X, clockwise).</param>
/// <param name="FogReach">The scene's visibility is this many times as far in the cone (1 or more; infinity: no limit).</param>
/// <param name="GathersLight">Dim counts as Bright in the cone.</param>
public sealed record MapFarSight(double Magnification, double AngleDegrees, double DirectionDegrees, double FogReach, bool GathersLight)
{
    /// <summary>An effect's far sight (normalized) as a cone from a token facing <paramref name="facing"/> (degrees clockwise from north).</summary>
    public static MapFarSight Of(EffectVisionDto vision, double facing) =>
        new(Math.Max(1, vision.FarSightMagnification),
            vision.FarSightAngle is > 0 and < 360 ? vision.FarSightAngle : 360,
            vision.FarSightAngle is > 0 and < 360 ? MapFacing.ConeDirection(facing, vision.FarSightDirection) : 0,
            vision.FarSightIgnoresFog ? double.PositiveInfinity : Math.Max(1, vision.FarSightFogReach),
            vision.FarSightGathersLight);

    /// <summary>All round (a spell): the cone holds every direction.</summary>
    public bool AllRound => AngleDegrees >= 360;

    /// <summary>Whether the cone from <paramref name="eye"/> holds the direction to <paramref name="point"/> (meters).</summary>
    public bool Holds(MapPoint eye, MapPoint point)
    {
        if (AllRound)
            return true;
        var to = point - eye;
        if (to.Length < MapGeometry.Epsilon)
            return true;
        var off = Math.Abs(((to.Degrees - DirectionDegrees) % 360 + 540) % 360 - 180);
        return off <= AngleDegrees / 2 + 1e-9;
    }

    /// <summary>The scene's visibility <paramref name="visibilityMeters"/> as it reaches in the cone (null: unlimited).</summary>
    public double? Visibility(double visibilityMeters) =>
        double.IsPositiveInfinity(FogReach) ? null : visibilityMeters * FogReach;

    /// <summary>Whether it changes what is seen through a scene's visibility: it reaches farther, or gathers light.</summary>
    public bool ChangesSightInFog => FogReach > 1 || GathersLight;

    /// <summary>
    /// Whether it changes the viewer's sight on a scene with visibility <paramref name="visibilityMeters"/> (null:
    /// clear): through a visibility when it reaches farther or gathers light; in clear air only when it gathers
    /// light (the light the viewer sees in, for stage 16; nothing shown changes, since sight has no cap).
    /// </summary>
    public bool ChangesSight(double? visibilityMeters) => GathersLight || visibilityMeters != null && FogReach > 1;

    /// <summary>
    /// A short key for the vision state on a scene with visibility <paramref name="visibilityMeters"/>: empty when
    /// it changes nothing there (<see cref="ChangesSight"/>); a cone's direction only when it isn't all round.
    /// </summary>
    public string KeyFor(double? visibilityMeters) => !ChangesSight(visibilityMeters)
        ? ""
        : string.Create(CultureInfo.InvariantCulture,
            $"|f{AngleDegrees:R},{(AllRound ? 0 : DirectionDegrees):R},{FogReach:R}{(GathersLight ? "g" : "")}");
}

/// <summary>What a viewer's far sights do toward one point (<see cref="MapSenses.FarSightToward"/>).</summary>
/// <param name="Magnification">How many times nearer it looks.</param>
/// <param name="FogReach">The scene's visibility reaches this many times as far (infinity: no limit).</param>
/// <param name="GathersLight">Dim counts as Bright.</param>
public readonly record struct MapFarSightView(double Magnification, double FogReach, bool GathersLight)
{
    /// <summary>The scene's visibility <paramref name="visibilityMeters"/> as it reaches this way (null: unlimited).</summary>
    public double? Visibility(double visibilityMeters) =>
        double.IsPositiveInfinity(FogReach) ? null : visibilityMeters * FogReach;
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
