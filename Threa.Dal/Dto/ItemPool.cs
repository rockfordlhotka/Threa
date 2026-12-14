using System.Collections.Generic;
using System.Linq;

namespace Threa.Dal.Dto;

/// <summary>
/// The kinds of pool an item can hold (design/POWERS.md "Pools", stage 2c). A kind is a name, not a closed list: these
/// are the ones the app knows. An energy weapon's power cell isn't one: it is an ammo container (its shots are rounds).
/// </summary>
public static class ItemPoolKinds
{
    /// <summary>A light's fuel, in game seconds of burn time (a torch, a lantern's oil, a flashlight's batteries).</summary>
    public const string Fuel = "fuel";

    /// <summary>An implant's or device's battery.</summary>
    public const string Battery = "battery";

    /// <summary>An enchantment's charges.</summary>
    public const string Charges = "charges";

    /// <summary>The kinds the item editor offers besides fuel (which it edits as burn time).</summary>
    public static readonly string[] Offered = [Battery, Charges];

    /// <summary>"Battery", "Charges", "Fuel", or the kind as written.</summary>
    public static string Describe(string kind) => kind switch
    {
        Fuel => "Fuel",
        Battery => "Battery",
        Charges => "Charges",
        _ => string.IsNullOrEmpty(kind) ? "Pool" : char.ToUpperInvariant(kind[0]) + kind[1..]
    };
}

/// <summary>How an item's pool fills again. The GM can always set an amount.</summary>
public enum ItemPoolRecharge
{
    /// <summary>It doesn't: used up (a torch), or until the GM (or later a recharge power) fills it.</summary>
    Never = 0,

    /// <summary>On its own, <see cref="ItemPoolDefinition.RechargeAmount"/> every <see cref="ItemPoolDefinition.RechargeSeconds"/> of game time.</summary>
    OverTime = 1
}

/// <summary>A pool an item template gives its items (design/POWERS.md "Pools", stage 2c).</summary>
public class ItemPoolDefinition
{
    /// <summary>Its kind (<see cref="ItemPoolKinds"/>), one pool per kind on a template.</summary>
    public string Kind { get; set; } = "";

    /// <summary>A full item's amount (fuel: seconds of burn time).</summary>
    public int Max { get; set; }

    public ItemPoolRecharge Recharge { get; set; }

    /// <summary>How much comes back each <see cref="RechargeSeconds"/> (over time).</summary>
    public int RechargeAmount { get; set; }

    /// <summary>Every how many game seconds <see cref="RechargeAmount"/> comes back (over time).</summary>
    public int RechargeSeconds { get; set; }

    /// <summary>
    /// The outside source it recharges from (<see cref="PowerSource.Id"/>; over time), or null for none: then it
    /// recharges only while that source is connected for its character (design/POWERS.md "Built (stage 2d)").
    /// </summary>
    public string? RechargeSource { get; set; }
}

/// <summary>
/// What an item holds of one of its template's pools. An item with no level for a pool holds a full one. An over-time
/// pool's amount is as of <see cref="AsOfSeconds"/> (its character's game time then): what has come back since is
/// worked out when it's read, so time skips need nothing of their own.
/// </summary>
public class ItemPoolLevel
{
    public int Current { get; set; }

    /// <summary>The character's game time when <see cref="Current"/> was stored (over-time pools).</summary>
    public long AsOfSeconds { get; set; }
}

/// <summary>Finding one pool in a template's list.</summary>
public static class ItemPoolLists
{
    public static ItemPoolDefinition? Find(this List<ItemPoolDefinition>? pools, string kind) =>
        pools?.FirstOrDefault(p => p.Kind == kind);
}
