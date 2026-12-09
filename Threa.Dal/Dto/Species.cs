using System.Collections.Generic;

namespace Threa.Dal.Dto;

/// <summary>
/// Represents a playable species in the game.
/// </summary>
public class Species
{
    /// <summary>
    /// Unique identifier for the species.
    /// </summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Display name of the species.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Description of the species.
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Attribute modifiers for this species.
    /// </summary>
    public List<SpeciesAttributeModifier> AttributeModifiers { get; set; } = [];

    /// <summary>
    /// The species' size (design/BATTLE_MAP.md "Built (stage 20)"): the name of a size category (Tiny,
    /// Small, Normal, Large, Huge; "Medium" reads as Normal). Null, empty or unknown reads as Normal, so
    /// species stored before sizes existed are Medium. GameMechanics reads it (<c>SpeciesSizes.Parse</c>).
    /// </summary>
    public string? Size { get; set; }

    /// <summary>
    /// Whether this species can be deleted.
    /// Human cannot be deleted as it's the baseline species.
    /// </summary>
    public bool CanBeDeleted => !Id.Equals("Human", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Represents a species-specific modifier to an attribute.
/// Applied during character creation: Attribute = 4dF + 10 + Modifier
/// </summary>
public class SpeciesAttributeModifier
{
    /// <summary>
    /// The attribute name (STR, DEX, END, INT, ITT, WIL, PHY).
    /// </summary>
    public string AttributeName { get; set; } = string.Empty;

    /// <summary>
    /// The modifier value (positive or negative).
    /// </summary>
    public int Modifier { get; set; }
}
