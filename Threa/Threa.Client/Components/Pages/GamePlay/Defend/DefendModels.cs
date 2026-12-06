using GameMechanics.Combat;
using Threa.Dal.Dto;

namespace Threa.Client.Components.Pages.GamePlay.Defend;

/// <summary>A rolled (or passive) defense, as the Defend screen's result shows it.</summary>
public class DefenseResultData
{
    public string DefenseTypeName { get; set; } = "";
    public bool IsPassive { get; set; }

    /// <summary>The shield block roll (vs TV 8), when the defense is a shield block.</summary>
    public ShieldBlockCheck? ShieldBlock { get; set; }

    public bool IsShieldBlock => ShieldBlock.HasValue;
    public bool ShieldBlockSuccess => ShieldBlock?.Succeeded == true;

    /// <summary>The roll's AS (a shield block's: the block's).</summary>
    public int EffectiveAS { get; set; }
    public int DiceRoll { get; set; }

    /// <summary>The TV against the attack (a shield block: the passive TV, <see cref="LocalDefense.ShieldBlockTV"/>).</summary>
    public int TV { get; set; }

    /// <summary>The defender is dead: the TV stands, but any attack hits (<see cref="LocalDefense.Hit"/>).</summary>
    public bool IsDefenseless { get; set; }

    /// <summary>The hit from an attack of <paramref name="attackerAV"/>, or null when it misses or no AV was entered.</summary>
    public LocalDefenseHit? Hit(int? attackerAV) =>
        attackerAV is int av ? LocalDefense.Hit(av, TV, ShieldBlock, IsDefenseless) : null;
}

/// <summary>
/// What the defender knows about the attack (optional): the attacker's AV for a melee attack, the
/// SV for a ranged one, and a called shot. The Defend screen's attack info panel edits it.
/// </summary>
public class AttackInfo
{
    public bool IsRanged { get; set; }
    public int? AttackerAV { get; set; }
    public int? RangedSV { get; set; }
    public bool IsCalledShot { get; set; }
    public HitLocation CalledShotLocation { get; set; } = HitLocation.Torso;

    public void SetRanged(bool isRanged)
    {
        IsRanged = isRanged;
        // Clear the other value when switching
        if (isRanged)
            AttackerAV = null;
        else
            RangedSV = null;
    }
}

/// <summary>A piece of equipped armor or the equipped shield, as the Defend screen lists it.</summary>
public class EquippedArmorInfo
{
    public Guid ItemId { get; set; }
    public string Name { get; set; } = "";
    public EquipmentSlot Slot { get; set; }
    public int DamageClass { get; set; }
    /// <summary>Whether the item wears down (an item without durability shows no bar).</summary>
    public bool HasDurability { get; set; }
    public int CurrentDurability { get; set; }
    public int MaxDurability { get; set; }
    public Dictionary<DamageType, int> Absorption { get; set; } = new();

    /// <summary>The damage types it absorbs (rating above 0).</summary>
    public IEnumerable<KeyValuePair<DamageType, int>> Absorbs => Absorption.Where(a => a.Value > 0);

    /// <summary>An equipped item with its template (armor or shield).</summary>
    public static EquippedArmorInfo From(CharacterItem item, ItemTemplate template)
    {
        // Durability as combat reads it (DefenderEquipment.Durability)
        var (current, max) = DefenderEquipment.Durability(item, template);
        return new()
        {
            ItemId = item.Id,
            Name = item.CustomName ?? template.Name,
            Slot = item.EquippedSlot,
            DamageClass = template.DamageClass,
            HasDurability = template.HasDurability,
            CurrentDurability = current,
            MaxDurability = max,
            Absorption = DefenderEquipment.ParseAbsorption(template.ArmorAbsorption)
        };
    }

    public int DurabilityPercent =>
        MaxDurability > 0 ? Math.Clamp((int)((double)CurrentDurability / MaxDurability * 100), 0, 100) : 0;

    public string DurabilityColor
    {
        get
        {
            var percent = DurabilityPercent;
            if (percent > 50) return "bg-success";
            if (percent > 25) return "bg-warning";
            return "bg-danger";
        }
    }

    public static string Abbreviation(DamageType type) => type switch
    {
        DamageType.Bashing => "B",
        DamageType.Cutting => "C",
        DamageType.Piercing => "P",
        DamageType.Projectile => "Pr",
        DamageType.Energy => "E",
        _ => "?"
    };
}
