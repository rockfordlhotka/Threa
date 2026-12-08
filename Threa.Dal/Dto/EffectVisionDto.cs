using System;

namespace Threa.Dal.Dto;

/// <summary>
/// What an effect does to sight on the battle map (design/BATTLE_MAP.md "Darkness, invisibility and
/// senses (stage 15)"; GAME_RULES_SPECIFICATION.md "Light and Darkness"): magical darkness around its
/// character, invisibility, and senses (from a species, an implant, a spell, an item). Stored as the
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

    /// <summary>Whether it does anything to sight.</summary>
    public bool Any => DarknessMeters > 0 || Invisible || LowLight || DarkvisionMeters > 0 || Thermal || SeeInvisible;

    /// <summary>A copy.</summary>
    public EffectVisionDto Copy() => new()
    {
        DarknessMeters = DarknessMeters, Invisible = Invisible, LowLight = LowLight, DarkvisionMeters = DarkvisionMeters,
        Thermal = Thermal, SeeInvisible = SeeInvisible, PiercesDarkness = PiercesDarkness
    };
}
