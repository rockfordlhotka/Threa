using CsvHelper;
using Threa.Dal.Dto;

namespace Threa.Admin.ItemImport;

/// <summary>
/// CSV row for melee weapons: base item fields plus weapon-specific fields.
/// ItemType is not a column; it is always Weapon.
/// </summary>
/// <remarks>
/// Every column is optional: a missing column leaves its default value, and
/// <see cref="ItemValidator"/> reports missing required values.
/// </remarks>
[CsvRecord]
public sealed partial class WeaponImportRow
{
    // Core fields
    [CsvColumn(Optional = true)] public string Name { get; set; } = string.Empty;
    [CsvColumn(Optional = true)] public string Description { get; set; } = string.Empty;
    [CsvColumn(Optional = true)] public string ShortDescription { get; set; } = string.Empty;
    [CsvColumn(Optional = true)] public decimal Weight { get; set; }
    [CsvColumn(Optional = true)] public decimal Volume { get; set; }
    [CsvColumn(Optional = true)] public int Value { get; set; }
    [CsvColumn(Optional = true)] public ItemRarity Rarity { get; set; } = ItemRarity.Common;

    // Weapon fields
    [CsvColumn(Optional = true)] public WeaponType WeaponType { get; set; }

    /// <summary>
    /// The skill used with the weapon; stored as <see cref="ItemTemplate.RelatedSkill"/>.
    /// </summary>
    [CsvColumn(Optional = true)] public string? Skill { get; set; }
    [CsvColumn(Optional = true)] public int DamageClass { get; set; }
    [CsvColumn(Optional = true)] public string? DamageType { get; set; }
    [CsvColumn(Optional = true)] public int SVModifier { get; set; }
    [CsvColumn(Optional = true)] public int AVModifier { get; set; }
    [CsvColumn(Optional = true)] public EquipmentSlot EquipmentSlot { get; set; }
    [CsvColumn(Optional = true)] public int MinSkillLevel { get; set; }

    /// <summary>
    /// The melee reach, a range value (1 or 2; design/BATTLE_MAP.md "Built (stage 17)"). Optional: with no
    /// column or an empty cell an existing template keeps its reach and a new one gets 1.
    /// </summary>
    [CsvColumn(Optional = true)] public int? Reach { get; set; }

    public ItemTemplate ToItemTemplate()
    {
        var template = new ItemTemplate();
        ApplyTo(template);
        return template;
    }

    /// <summary>
    /// Copies the CSV columns onto <paramref name="template"/>, leaving every other field as it is.
    /// The slot defaults to MainHand. Ranged-weapon properties are dropped, because a row in the
    /// melee file makes the item a melee weapon (export decides melee vs ranged by them).
    /// </summary>
    public void ApplyTo(ItemTemplate template)
    {
        template.Name = Name;
        template.Description = Description;
        template.ShortDescription = ShortDescription;
        template.ItemType = ItemType.Weapon;
        template.Weight = Weight;
        template.Volume = Volume;
        template.Value = Value;
        template.Rarity = Rarity;
        template.WeaponType = WeaponType;
        template.RelatedSkill = Skill;
        template.DamageClass = DamageClass;
        template.DamageType = DamageType;
        template.SVModifier = SVModifier;
        template.AVModifier = AVModifier;
        template.MinSkillLevel = MinSkillLevel;
        if (Reach is { } reach)
            template.Reach = reach;
        ImportValidation.SetEquipmentSlot(template,
            EquipmentSlot == EquipmentSlot.None ? EquipmentSlot.MainHand : EquipmentSlot);

        if (GameMechanics.Combat.RangedWeaponProperties.FromJson(template.CustomProperties) != null)
            template.CustomProperties = null;
    }
}
