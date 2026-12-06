using System;
using System.Collections.Generic;
using System.Linq;

namespace GameMechanics.Combat;

/// <summary>
/// One whole number per damage type, the way the item editor shows them: a weapon's or
/// ammunition's SV modifiers, or armor absorption. Settable per type so a page can bind to it.
/// </summary>
public class DamageTypeValues
{
    public int Bashing { get; set; }
    public int Cutting { get; set; }
    public int Piercing { get; set; }
    public int Projectile { get; set; }
    public int Energy { get; set; }

    public int this[DamageType type]
    {
        get => type switch
        {
            DamageType.Bashing => Bashing,
            DamageType.Cutting => Cutting,
            DamageType.Piercing => Piercing,
            DamageType.Projectile => Projectile,
            DamageType.Energy => Energy,
            _ => 0
        };
        set
        {
            switch (type)
            {
                case DamageType.Bashing: Bashing = value; break;
                case DamageType.Cutting: Cutting = value; break;
                case DamageType.Piercing: Piercing = value; break;
                case DamageType.Projectile: Projectile = value; break;
                case DamageType.Energy: Energy = value; break;
            }
        }
    }

    private static IEnumerable<DamageType> Types => Enum.GetValues<DamageType>();

    /// <summary>The highest value (0 when there are none).</summary>
    public int Max => Types.Max(t => this[t]);

    /// <summary>All the values added up.</summary>
    public int Sum => Types.Sum(t => this[t]);

    public bool IsEmpty => Types.All(t => this[t] == 0);

    /// <summary>Values by damage type; types not listed are 0.</summary>
    public static DamageTypeValues From(IReadOnlyDictionary<DamageType, int>? values)
    {
        var result = new DamageTypeValues();
        if (values != null)
        {
            foreach (var kv in values)
                result[kv.Key] = kv.Value;
        }
        return result;
    }

    /// <summary>A damage profile's SV modifiers (its AP offsets and SV maxima aren't part of this).</summary>
    public static DamageTypeValues From(WeaponDamageProfile? profile) => From(profile?.GetAll());

    /// <summary>Every type by name, zeros included (<c>{"Bashing": 0, "Cutting": 4, ...}</c>).</summary>
    public Dictionary<string, int> ToDictionary() => Types.ToDictionary(t => t.ToString(), t => this[t]);

    /// <summary>The non-zero types by name (<c>{"Cutting": 4}</c>), or null when all are 0.</summary>
    public Dictionary<string, int>? ToNonZeroDictionary()
    {
        var result = Types.Where(t => this[t] != 0).ToDictionary(t => t.ToString(), t => this[t]);
        return result.Count > 0 ? result : null;
    }
}
