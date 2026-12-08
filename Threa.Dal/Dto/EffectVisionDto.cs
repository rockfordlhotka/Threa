using System;
using System.Text.Json.Serialization;

namespace Threa.Dal.Dto;

/// <summary>
/// What an effect does to sight on the battle map (design/BATTLE_MAP.md "Darkness, invisibility and
/// senses (stage 15)", "Far sight"; GAME_RULES_SPECIFICATION.md "Light and Darkness"): magical darkness
/// around its character, invisibility, and senses (from a species, an implant, a spell, an item),
/// far sight among them (binoculars, a spyglass, a scope, a far-sight spell). Stored as the
/// <c>Vision</c> key of the effect's behavior state, whatever the effect's kind, as a light is
/// (<see cref="EffectLightDto"/>). Distances in <b>meters</b>.
/// </summary>
public class EffectVisionDto
{
    /// <summary>Magical darkness this many meters round the character's token (0: none). Inside it is
    /// Dark whatever lights reach it; a light inside is swallowed; its edge stops sight as a wall does.</summary>
    public double DarknessMeters { get; set; }

    /// <summary>The character can't be seen (unless the viewer sees invisible); it blocks nothing.</summary>
    public bool Invisible { get; set; }

    /// <summary>Low-light vision: Dim counts as Bright.</summary>
    public bool LowLight { get; set; }

    /// <summary>Darkvision out to this many meters (0: none): Dark counts as Dim within it.</summary>
    public double DarkvisionMeters { get; set; }

    /// <summary>Thermal sight: sees warm creatures in the dark (as Dim), not the map's detail.</summary>
    public bool Thermal { get; set; }

    /// <summary>Sees invisible creatures as if they weren't.</summary>
    public bool SeeInvisible { get; set; }

    /// <summary>This effect's darkvision and thermal sight see into and through magical darkness
    /// (GAME_RULES "Senses": none does unless the effect says so).</summary>
    public bool PiercesDarkness { get; set; }

    /// <summary>
    /// Far sight (binoculars 7, a spyglass 10): how many times nearer things look within its cone (0: no
    /// far sight). For noticing at range the distance is divided by it (GAME_RULES "Noticing at Range").
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double FarSightMagnification { get; set; }

    /// <summary>The far-sight cone's width in degrees (360: all round, a spell).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double FarSightAngle { get; set; }

    /// <summary>Where the far-sight cone points, degrees clockwise from the way the character faces (0 ahead).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double FarSightDirection { get; set; }

    /// <summary>
    /// Within the far-sight cone the scene's visibility (fog, rain) reaches this many times as far (1: no
    /// farther; binoculars 1.5): what is seen bright to it, dim to 0.6 of it, a lamp itself to it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double FarSightFogReach { get; set; }

    /// <summary>Within the far-sight cone the scene's visibility doesn't limit sight (a far-sight spell).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FarSightIgnoresFog { get; set; }

    /// <summary>Within the far-sight cone Dim counts as Bright (light gathering: low-light vision in the cone).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FarSightGathersLight { get; set; }

    /// <summary>Whether it gives far sight.</summary>
    [JsonIgnore]
    public bool HasFarSight => FarSightMagnification > 0;

    /// <summary>Whether it does anything to sight.</summary>
    public bool Any => DarknessMeters > 0 || Invisible || LowLight || DarkvisionMeters > 0 || Thermal || SeeInvisible || HasFarSight;

    /// <summary>A copy.</summary>
    public EffectVisionDto Copy() => new()
    {
        DarknessMeters = DarknessMeters, Invisible = Invisible, LowLight = LowLight, DarkvisionMeters = DarkvisionMeters,
        Thermal = Thermal, SeeInvisible = SeeInvisible, PiercesDarkness = PiercesDarkness,
        FarSightMagnification = FarSightMagnification, FarSightAngle = FarSightAngle, FarSightDirection = FarSightDirection,
        FarSightFogReach = FarSightFogReach, FarSightIgnoresFog = FarSightIgnoresFog, FarSightGathersLight = FarSightGathersLight
    };
}
