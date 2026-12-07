using System;

namespace Threa.Dal.Dto;

/// <summary>
/// The light an effect gives its character (design/BATTLE_MAP.md "Carried lights: items and effects
/// (stage 14)"): a torch's, a lantern's or a flashlight's item effect, a glowing spell. Stored as the
/// <c>Light</c> key of the effect's behavior state, whatever the effect's kind. The same shape as a
/// map light, in <b>meters</b> (it belongs to an item or an effect, not to a map): the map converts it
/// to squares with its scale when it lights the character's token, centered on the token, its cone
/// turned by the token's facing.
/// </summary>
public class EffectLightDto
{
    /// <summary>Bright out to this many meters.</summary>
    public double BrightMeters { get; set; }

    /// <summary>Dim beyond <see cref="BrightMeters"/> out to this many meters.</summary>
    public double DimMeters { get; set; }

    /// <summary>CSS hex color, <c>#RRGGBB</c>.</summary>
    public string Color { get; set; } = "#FFCC66";

    /// <summary>The cone's width in degrees; 360 (or 0) lights all round.</summary>
    public double Angle { get; set; } = 360;

    /// <summary>Where a cone points, degrees clockwise from the way the character faces (0: straight ahead).</summary>
    public double Direction { get; set; }

    /// <summary>Fire: drawn flickering (cosmetic).</summary>
    public bool Flicker { get; set; }

    /// <summary>Whether it lights anything (a radius above 0).</summary>
    public bool GivesLight => Math.Max(BrightMeters, DimMeters) > 0;

    /// <summary>A copy.</summary>
    public EffectLightDto Copy() => new()
    {
        BrightMeters = BrightMeters, DimMeters = DimMeters, Color = Color, Angle = Angle, Direction = Direction, Flicker = Flicker
    };
}
