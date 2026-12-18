using System;
using System.Collections.Generic;
using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics.Powers;

/// <summary>
/// Pool kinds a power spends from (design/POWERS.md "Pools"), named the one way: a school's mana is
/// <c>"mana:&lt;school id&gt;"</c>. Later kinds (psi, favor, an item's battery) are named here too.
/// </summary>
public static class PowerPools
{
    public const string ManaPrefix = "mana:";

    /// <summary>The pool kind of mana of any one school (decision 51, `{M}`): the caster chooses ONE school to pay
    /// all of a power's any-school points from (<see cref="PowerCasting.AnySchoolRefusal"/>).</summary>
    public const string AnySchoolId = "any";

    /// <summary>The any-one-school pool kind: <c>"mana:any"</c>, mana of any one school (decision 51).</summary>
    public const string AnyMana = ManaPrefix + AnySchoolId;

    /// <summary>Whether a pool kind is the any-one-school mana (decision 51, <see cref="AnyMana"/>): paid from one
    /// school's pool, the caster's choice.</summary>
    public static bool IsAnyMana(string pool) => string.Equals(pool, AnyMana, StringComparison.Ordinal);

    /// <summary>The pool kind of a school's mana.</summary>
    public static string Mana(string schoolId) => ManaPrefix + schoolId;

    /// <summary>The school a mana pool kind belongs to, or null for a pool that isn't mana.</summary>
    public static string? SchoolOf(string pool) =>
        pool.StartsWith(ManaPrefix, StringComparison.Ordinal) && pool.Length > ManaPrefix.Length
            ? pool[ManaPrefix.Length..]
            : null;

    public const string SourcePrefix = "source:";

    /// <summary>The pool kind of an outside source (design/POWERS.md "Built (stage 2d)"): what a power's cost names to draw on it.</summary>
    public static string Source(string sourceId) => SourcePrefix + sourceId;

    /// <summary>The outside source a pool kind draws on, or null for a pool that isn't one.</summary>
    public static string? SourceOf(string pool) =>
        pool.StartsWith(SourcePrefix, StringComparison.Ordinal) && pool.Length > SourcePrefix.Length
            ? pool[SourcePrefix.Length..]
            : null;

    public const string ItemPrefix = "item:";

    /// <summary>
    /// The pool kind of the item's own pool (<see cref="ItemPoolKinds"/>: battery, charges), which only an item's power
    /// names (design/POWERS.md "Built (stage 3d)").
    /// </summary>
    public static string Item(string itemPoolKind) => ItemPrefix + itemPoolKind;

    /// <summary>The item pool kind a pool names (<c>"battery"</c>), or null for a pool that isn't the item's own.</summary>
    public static string? ItemPoolOf(string pool) =>
        pool.StartsWith(ItemPrefix, StringComparison.Ordinal) && pool.Length > ItemPrefix.Length
            ? pool[ItemPrefix.Length..]
            : null;

    /// <summary>A pool kind in words, for messages ("fire mana", "battery", "any one school's mana"), when no skill names it.</summary>
    public static string Describe(string pool) =>
        IsAnyMana(pool) ? "any one school's mana"
        : SchoolOf(pool) is { } school ? $"{school} mana"
        : SourceOf(pool) is { } source ? source
        : ItemPoolOf(pool) is { } item ? ItemPoolKinds.Describe(item).ToLowerInvariant()
        : pool;
}

/// <summary>
/// What kind of power a power is (design/POWERS.md "Suppression"): what can suppress it.
/// </summary>
public static class PowerTags
{
    public const string Magical = "magical";
    public const string Psionic = "psionic";
    public const string Divine = "divine";
    public const string Powered = "powered";

    public static readonly IReadOnlyList<string> All = [Magical, Psionic, Divine, Powered];

    /// <summary>The tag a skill category's powers start with (a spell is magical), or null.</summary>
    public static string? DefaultFor(SkillCategory category) => category switch
    {
        SkillCategory.Spell => Magical,
        SkillCategory.Psionic => Psionic,
        SkillCategory.Theology => Divine,
        _ => null
    };

    /// <summary>The known tags among <paramref name="tags"/>, in order, once each; null for none
    /// (like <see cref="PowerRequirementNames.Clean"/>).</summary>
    public static List<string>? Clean(IEnumerable<string>? tags)
    {
        var known = All.Where(t => tags?.Contains(t, StringComparer.OrdinalIgnoreCase) == true).ToList();
        return known.Count > 0 ? known : null;
    }

    /// <summary>Whether <paramref name="tag"/> is one of the known tags (<see cref="All"/>).</summary>
    public static bool IsKnown(string tag) => All.Contains(tag, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Which skills are powers.</summary>
public static class PowerSkills
{
    /// <summary>Whether a skill of this category is a power (a spell, a psionic power, a prayer).</summary>
    public static bool IsPowerCategory(SkillCategory category) =>
        category is SkillCategory.Spell or SkillCategory.Psionic or SkillCategory.Theology;
}
