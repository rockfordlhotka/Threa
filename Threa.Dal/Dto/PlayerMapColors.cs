namespace Threa.Dal.Dto;

/// <summary>
/// A player's own battle map colours (design/NPC_DISPOSITION.md "The map"): one hex colour
/// (#rrggbb) per role on the canvas, null for the default colour. Stored inside the player's
/// JSON row (no schema change); it changes only what that player sees.
/// </summary>
public class PlayerMapColors
{
    /// <summary>A player character's token ring (default #4aa3ff).</summary>
    public string? PlayerCharacter { get; set; }

    /// <summary>The viewer's own tokens' ring (default #ffcc33).</summary>
    public string? Mine { get; set; }

    /// <summary>A hostile NPC's ring (default #d55e00, Okabe-Ito vermilion).</summary>
    public string? Hostile { get; set; }

    /// <summary>A neutral NPC's ring (default #b8b8b8, grey).</summary>
    public string? Neutral { get; set; }

    /// <summary>A friendly NPC's ring (default #009e73, Okabe-Ito bluish green).</summary>
    public string? Friendly { get; set; }

    /// <summary>
    /// The default colours (design/NPC_DISPOSITION.md "The map", default — Rocky to confirm):
    /// the Okabe-Ito colour-blind-safe palette for the NPC rings. This is the one C# source of
    /// truth the profile page shows; the JS canvas defaults in
    /// <c>Threa/wwwroot/js/map/threa-map.js</c> (COLORS) must equal these hex strings.
    /// </summary>
    public static readonly PlayerMapColors Defaults = new()
    {
        PlayerCharacter = "#4aa3ff",
        Mine = "#ffcc33",
        Hostile = "#d55e00",
        Neutral = "#b8b8b8",
        Friendly = "#009e73"
    };
}
