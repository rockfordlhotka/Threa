using System;
using System.Collections.Generic;
using System.Linq;

namespace GameMechanics.Agents;

/// <summary>One power tier of the NPC generator: the maxima a generated template's attributes and skills reach at this tier.</summary>
/// <param name="Name">The tier's name ("Minion", "Regular", "Veteran", "Elite", "Boss").</param>
/// <param name="AttributeMax">The highest attribute base value the tier allows (the floor is 1).</param>
/// <param name="SkillMax">The highest skill level the tier allows (the floor is 0).</param>
public sealed record NpcPowerTier(string Name, int AttributeMax, int SkillMax);

/// <summary>
/// The generator's power tiers, weakest first (design/NPC_AGENT_MCP.md "NPC generation"). The limits
/// are maxima on the attributes' base values (before species modifiers) and on skill levels; the
/// guidance column of the tier table belongs in the skill document, not in the code.
/// </summary>
public static class NpcTiers
{
    /// <summary>The tiers, weakest first: Minion, Regular, Veteran, Elite, Boss.</summary>
    public static IReadOnlyList<NpcPowerTier> All { get; } =
    [
        new("Minion", 11, 3),
        new("Regular", 13, 4),
        new("Veteran", 14, 5),
        new("Elite", 14, 6),
        new("Boss", 15, 8)
    ];

    /// <summary>The tier by name, any case; null when <paramref name="name"/> isn't one of them.</summary>
    public static NpcPowerTier? Find(string? name) =>
        All.FirstOrDefault(t => t.Name.Equals(name?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The tier's place (0 for Minion ... 4 for Boss); a generated template's DifficultyRating is this + 1.</summary>
    public static int IndexOf(NpcPowerTier tier)
    {
        for (int i = 0; i < All.Count; i++)
            if (All[i] == tier)
                return i;
        return -1;
    }

    /// <summary>The tier a template's DifficultyRating (Minion 1 ... Boss 5) names; null when it's out of range.</summary>
    public static NpcPowerTier? FromDifficultyRating(int rating) =>
        rating >= 1 && rating <= All.Count ? All[rating - 1] : null;
}

/// <summary>A whole batch of NPC archetypes the agent proposes at once: the <c>create_npcs</c> tool's request.</summary>
public sealed class NpcBatchRequest
{
    /// <summary>The archetypes: 1 to 6 of them, with 1 to 30 NPCs between them.</summary>
    public List<NpcArchetypeSpec> Archetypes { get; set; } = [];
}

/// <summary>
/// One archetype of a proposed batch: the template the server creates from it (or the template it
/// reuses) and the NPCs it spawns. The stat fields (species, tier, attributes, skills, items, money,
/// description, notes, category, tags) are ignored when <see cref="ReuseTemplateId"/> is set: then
/// only Count, Names, AgentControlled, Disposition and WeaponOptions are read.
/// </summary>
public sealed class NpcArchetypeSpec
{
    /// <summary>The template's name ("Human Bandit"); also the spawned NPCs' name prefix ("Human Bandit 1", ...).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Spawn from this existing NPC template instead of creating one.</summary>
    public int? ReuseTemplateId { get; set; }

    /// <summary>The species' id or name from the catalog.</summary>
    public string? Species { get; set; }

    /// <summary>The power tier: Minion, Regular, Veteran, Elite or Boss (case-insensitive).</summary>
    public string? Tier { get; set; }

    /// <summary>How many NPCs to spawn (0: the template only).</summary>
    public int Count { get; set; } = 1;

    /// <summary>The spawned NPCs' names; null or empty: "&lt;Name&gt; 1", "&lt;Name&gt; 2", ... (a taken name gets the next free number).</summary>
    public List<string>? Names { get; set; }

    /// <summary>The attributes' base values (STR DEX END INT ITT WIL PHY SOC), by attribute name; a missing one is 10.</summary>
    public Dictionary<string, int> Attributes { get; set; } = [];

    /// <summary>The skills to give, by skill id or name, with their levels; a standard skill not listed keeps its creation default.</summary>
    public List<SkillLevel> Skills { get; set; } = [];

    /// <summary>The gear: existing (non-virtual) item templates by id or name.</summary>
    public List<ItemSpec> Items { get; set; } = [];

    /// <summary>Alternative weapons (item ids or names): spawned NPC i gets option i % n, equipped in its main hand in place of the template's main-hand weapon.</summary>
    public List<string>? WeaponOptions { get; set; }

    /// <summary>Money for the template's wallet: a denomination code of the table's setting to an amount.</summary>
    public Dictionary<string, int>? Money { get; set; }

    /// <summary>The template's appearance description.</summary>
    public string? Description { get; set; }

    /// <summary>Tactics and personality, for the GM and the NPC agent (the template's TemplateNotes).</summary>
    public string? TemplateNotes { get; set; }

    /// <summary>The template's category; "Generated" when null or blank.</summary>
    public string? Category { get; set; }

    /// <summary>The template's tags, stored comma-joined (a tag can't contain a comma).</summary>
    public List<string>? Tags { get; set; }

    /// <summary>The disposition: Hostile (the default), Neutral or Friendly (case-insensitive).</summary>
    public string? Disposition { get; set; }

    /// <summary>True (the default): the table's NPC agent runs the spawned NPCs; false: the GM runs them.</summary>
    public bool AgentControlled { get; set; } = true;

    /// <summary>True (the default): each spawned NPC gets +/-1 on up to two random attributes, staying within 1..the tier's attribute max. Ignored when reusing a template.</summary>
    public bool Vary { get; set; } = true;
}

/// <summary>One skill of an archetype: a skill by id or name, and its level (0 to the tier's skill max).</summary>
public sealed class SkillLevel
{
    /// <summary>The skill's id or name from the catalog.</summary>
    public string Skill { get; set; } = string.Empty;

    /// <summary>The skill's level.</summary>
    public int Level { get; set; }
}

/// <summary>One piece of gear of an archetype: an existing (non-virtual) item template by id or name, how many, and whether to equip it (and where).</summary>
public sealed class ItemSpec
{
    /// <summary>The item's id or name from the catalog (get_npc_catalog's items section).</summary>
    public string Item { get; set; } = string.Empty;

    /// <summary>How many (1 by default).</summary>
    public int Quantity { get; set; } = 1;

    /// <summary>True: equip it after adding it (a slot is needed when the item fits more than one).</summary>
    public bool Equip { get; set; }

    /// <summary>The equipment slot to equip it in (MainHand, OffHand, ...), when the item isn't equippable in only one.</summary>
    public string? Slot { get; set; }
}

/// <summary>One of the setting's currency denominations, as the agent reads it (get_npc_catalog's overview).</summary>
/// <param name="Code">The denomination's code (the wallet's key, and the money keys).</param>
/// <param name="Name">The denomination's name.</param>
/// <param name="Abbreviation">Its abbreviation.</param>
/// <param name="BaseUnitValue">What it's worth in the smallest unit.</param>
public sealed record AgentCurrencyDenomination(string Code, string Name, string Abbreviation, int? BaseUnitValue);

/// <summary>One species' attribute modifier, as the agent reads it (get_npc_catalog's overview).</summary>
/// <param name="Attribute">The attribute's name (STR, DEX, ...).</param>
/// <param name="Modifier">The modifier it adds.</param>
public sealed record AgentSpeciesAttribute(string Attribute, int Modifier);

/// <summary>One species, as the agent reads it (get_npc_catalog's overview).</summary>
public sealed record AgentSpecies(
    string Id,
    string Name,
    IReadOnlyList<AgentSpeciesAttribute> AttributeModifiers,
    string Size);

/// <summary>One skill, as the agent reads it (get_npc_catalog's skills section).</summary>
public sealed record AgentSkillRow(
    string Id,
    string Name,
    string Category,
    string PrimaryAttribute,
    bool IsMagic,
    bool IsTheology,
    bool IsPsionic,
    bool IsStandard);

/// <summary>One non-virtual item template, as the agent reads it (get_npc_catalog's items section).</summary>
public sealed record AgentItemRow(
    int Id,
    string Name,
    string ItemType,
    string ShortDescription,
    IReadOnlyList<string> Tags,
    IReadOnlyList<string> Slots,
    string? WeaponSkill,
    int DamageClass,
    int Value,
    decimal Weight);

/// <summary>One existing NPC template, as the agent reads it (get_npc_catalog's templates section).</summary>
public sealed record AgentTemplateRow(
    int Id,
    string Name,
    string? Category,
    IReadOnlyList<string> Tags,
    string Species,
    bool AgentControlled);

/// <summary>
/// The answer of <c>get_npc_catalog</c>: the rows of the section asked for. The overview carries the
/// setting, its currencies, the power tiers, the species and the catalog counts; the skills, items
/// and templates sections carry their rows (the items capped at 100, with <see cref="ItemMatches"/>
/// saying how many matched in all).
/// </summary>
public sealed record AgentCatalog(
    string Section,
    string? Setting = null,
    IReadOnlyList<AgentCurrencyDenomination>? Currencies = null,
    IReadOnlyList<NpcPowerTier>? Tiers = null,
    IReadOnlyList<AgentSpecies>? Species = null,
    int? SkillCount = null,
    int? ItemCount = null,
    int? TemplateCount = null,
    IReadOnlyList<AgentSkillRow>? Skills = null,
    IReadOnlyList<AgentItemRow>? Items = null,
    int? ItemMatches = null,
    IReadOnlyList<AgentTemplateRow>? Templates = null);

/// <summary>One spawned NPC of a generated batch.</summary>
/// <param name="Id">The NPC's character id.</param>
/// <param name="Name">The name it was spawned with.</param>
public sealed record NpcSpawnedNpc(int Id, string Name);

/// <summary>What one archetype of an approved batch came to: the template created (or reused) and the NPCs spawned from it.</summary>
public sealed record NpcArchetypeGeneration(
    string Name,
    int? TemplateId,
    IReadOnlyList<NpcSpawnedNpc> SpawnedNpcs);

/// <summary>
/// What the agent's <c>create_npcs</c> call came to: the outcome and a summary line, and per
/// archetype the template the server created (or reused) and the NPCs spawned from it. A part-way
/// failure stops the batch where it was: <see cref="Archetypes"/> says exactly what was made.
/// </summary>
public sealed record NpcBatchGenerationResult(
    string Outcome,
    string Message,
    Guid? ProposalId,
    IReadOnlyList<NpcArchetypeGeneration>? Archetypes = null)
{
    internal static NpcBatchGenerationResult From(AgentActionOutcome outcome, string message, Guid? proposalId,
        IReadOnlyList<NpcArchetypeGeneration>? archetypes = null) =>
        new(outcome.ToString(), message, proposalId, archetypes);
}
