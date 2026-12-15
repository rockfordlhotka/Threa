using System.Collections.Generic;

namespace Threa.Dal.Dto;

/// <summary>
/// The kinds of thing a socket takes (design/POWERS.md "Sockets", stage 4). A kind is a name, not a closed list: these
/// are the ones the app knows.
/// </summary>
public static class SocketKinds
{
    /// <summary>A skill chip, in a Skillwire.</summary>
    public const string Chip = "chip";

    /// <summary>A gem, in a sword, a shield, a ring.</summary>
    public const string Gem = "gem";

    /// <summary>A rune, set in a weapon or armor.</summary>
    public const string Rune = "rune";

    /// <summary>A mod, in a gun or a device.</summary>
    public const string Mod = "mod";

    /// <summary>The kinds the item editor offers.</summary>
    public static readonly string[] Offered = [Chip, Gem, Rune, Mod];

    /// <summary>"Chip", "Gem", ..., or the kind as written.</summary>
    public static string Describe(string kind) =>
        string.IsNullOrEmpty(kind) ? "Socket" : char.ToUpperInvariant(kind[0]) + kind[1..];
}

/// <summary>
/// A group of sockets on an item template (design/POWERS.md "Sockets", stage 4): how many, and the kinds of item each
/// takes (<see cref="SocketKinds"/>; an item says its kind with <see cref="ItemTemplate.SocketKind"/>).
/// </summary>
public class ItemSocketDefinition
{
    /// <summary>How many sockets of this group the item has.</summary>
    public int Count { get; set; } = 1;

    /// <summary>The kinds of item these sockets take.</summary>
    public List<string> Kinds { get; set; } = [];

    /// <summary>
    /// What's set in these sockets can't be taken out (Rocky 2026-12-15): a rune carved into the blade, a fixed gem
    /// setting, a hard-wired chip. It works through its host and goes wherever the host goes.
    /// </summary>
    public bool Permanent { get; set; }
}
