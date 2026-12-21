using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.GamePlay;
using GameMechanics.Items;
using GameMechanics.Messaging;
using GameMechanics.Reference;
using GameMechanics.Time;
using Microsoft.Extensions.DependencyInjection;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Agents;

/// <summary>
/// The NPC generator (design/NPC_AGENT_MCP.md "NPC generation"): the GM asks the agent for a batch
/// of NPCs ("5 human bandits and one leader"), the agent reads the table's catalogs with
/// <see cref="GetCatalogAsync"/>, designs the batch, and <see cref="ProposeNpcsAsync"/> proposes the
/// whole thing to the GM as one proposal with a stat-block preview. On approval the server works as
/// the table's GM, in its own DI scope: one reusable template per archetype (Category "Generated"
/// unless the archetype says otherwise), the requested NPCs spawned from it (hidden, as
/// <see cref="NpcSpawner"/> does), each with its own name and, by default, a small variation.
/// Only existing (non-virtual) item templates are ever given: the generator never creates item
/// templates.
/// </summary>
public sealed class NpcGenerator
{
    /// <summary>The most archetypes one batch may hold.</summary>
    public const int MaxArchetypes = 6;

    /// <summary>The fewest NPCs one batch may spawn (a template-only archetype still needs another archetype to spawn).</summary>
    public const int MinTotalNpcs = 1;

    /// <summary>The most NPCs one batch may spawn between its archetypes.</summary>
    public const int MaxTotalNpcs = 30;

    /// <summary>The category a generated template gets when the archetype doesn't name one.</summary>
    public const string DefaultCategory = "Generated";

    /// <summary>The catalog sections <see cref="GetCatalogAsync"/> answers.</summary>
    public const string SectionOverview = "overview";
    public const string SectionSkills = "skills";
    public const string SectionItems = "items";
    public const string SectionTemplates = "templates";

    /// <summary>The most item rows the items section returns at once (its <see cref="AgentCatalog.ItemMatches"/> says how many matched).</summary>
    public const int ItemRowCap = 100;

    private static readonly string[] AttributeNames = ["STR", "DEX", "END", "INT", "ITT", "WIL", "PHY", "SOC"];

    private readonly NpcProposalQueue _queue;
    private readonly ITableDal _tableDal;
    private readonly ICharacterDal _characterDal;
    private readonly IItemTemplateDal _itemTemplateDal;
    private readonly IDataPortal<TableCharacterList> _characterListPortal;
    private readonly IDataPortal<CharacterEdit> _characterPortal;
    private readonly IDataPortal<SpeciesList> _speciesListPortal;
    private readonly IDataPortal<SkillList> _skillListPortal;
    private readonly IChildDataPortal<SkillEdit> _skillChildPortal;
    private readonly IChildDataPortal<WalletEntryEdit> _walletEntryPortal;
    private readonly ItemManagementService _itemService;
    private readonly IDataPortal<NpcSpawner> _spawnerPortal;
    private readonly IServiceScopeFactory _scopes;
    private readonly IActivityLogService _activityLog;
    private readonly Random _random = new();

    public NpcGenerator(
        NpcProposalQueue queue,
        ITableDal tableDal,
        ICharacterDal characterDal,
        IItemTemplateDal itemTemplateDal,
        IDataPortal<TableCharacterList> characterListPortal,
        IDataPortal<CharacterEdit> characterPortal,
        IDataPortal<SpeciesList> speciesListPortal,
        IDataPortal<SkillList> skillListPortal,
        IChildDataPortal<SkillEdit> skillChildPortal,
        IChildDataPortal<WalletEntryEdit> walletEntryPortal,
        ItemManagementService itemService,
        IDataPortal<NpcSpawner> spawnerPortal,
        IServiceScopeFactory scopes,
        IActivityLogService activityLog)
    {
        _queue = queue;
        _tableDal = tableDal;
        _characterDal = characterDal;
        _itemTemplateDal = itemTemplateDal;
        _characterListPortal = characterListPortal;
        _characterPortal = characterPortal;
        _speciesListPortal = speciesListPortal;
        _skillListPortal = skillListPortal;
        _skillChildPortal = skillChildPortal;
        _walletEntryPortal = walletEntryPortal;
        _itemService = itemService;
        _spawnerPortal = spawnerPortal;
        _scopes = scopes;
        _activityLog = activityLog;
    }

    /// <summary>How long a proposal waits for the GM before it's withdrawn.</summary>
    public TimeSpan DecisionTimeout { get; set; } = TimeSpan.FromHours(1);

    #region Catalog

    /// <summary>
    /// The table's catalogs for the generator: what the agent reads before designing a batch. All
    /// reads are scoped to the agent's table (its setting and its names) or to the GM's template
    /// library.
    /// </summary>
    /// <param name="tableId">The agent's table (from its key).</param>
    /// <param name="section">"overview" (the default): the setting, its currencies, the power tiers, the species and the catalog counts; "skills": every skill; "items": the non-virtual item templates; "templates": the GM's NPC templates.</param>
    /// <param name="search">The skills/items sections: keep the rows whose name contains it (case-insensitive).</param>
    /// <param name="itemType">The items section: keep the rows of this item type (its name, any case).</param>
    /// <param name="tag">The items section: keep the rows carrying this tag (any case).</param>
    /// <exception cref="AgentAccessException">The section or the item type isn't one of the known ones.</exception>
    public async Task<AgentCatalog> GetCatalogAsync(Guid tableId, string? section, string? search, string? itemType, string? tag)
    {
        var sec = string.IsNullOrWhiteSpace(section) ? SectionOverview : section.Trim().ToLowerInvariant();
        var table = await _tableDal.GetTableAsync(tableId)
            ?? throw new AgentAccessException($"Table {tableId} isn't your table.");

        switch (sec)
        {
            case SectionOverview:
            {
                var provider = CurrencyProviderFactory.GetProvider(table.Theme);
                var species = await _speciesListPortal.FetchAsync();
                var skills = await _skillListPortal.FetchAsync();
                var items = await RealItemTemplatesAsync();
                var templates = await _characterDal.GetNpcTemplatesAsync();
                return new AgentCatalog(
                    Section: SectionOverview,
                    Setting: table.Theme,
                    Currencies: [.. provider.Denominations.Select(d => new AgentCurrencyDenomination(d.Code, d.Name, d.Abbreviation, d.BaseUnitValue))],
                    Tiers: NpcTiers.All,
                    Species: [.. species.Select(s => new AgentSpecies(s.Id, s.Name,
                        [.. s.AttributeModifiers.Select(m => new AgentSpeciesAttribute(m.AttributeName, m.Modifier))],
                        s.Size.ToString()))],
                    SkillCount: skills.Count,
                    ItemCount: items.Count,
                    TemplateCount: templates.Count(t => !t.IsArchived));
            }
            case SectionSkills:
            {
                var skills = await _skillListPortal.FetchAsync();
                var rows = skills
                    .Where(s => string.IsNullOrWhiteSpace(search) || s.Name.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase))
                    .Select(s => new AgentSkillRow(s.Id, s.Name, s.Category.ToString(), s.PrimaryAttribute, s.IsMagic, s.IsTheology, s.IsPsionic, s.IsStandard))
                    .ToList();
                return new AgentCatalog(Section: SectionSkills, Skills: rows);
            }
            case SectionItems:
            {
                var items = await RealItemTemplatesAsync();
                if (!string.IsNullOrWhiteSpace(itemType) &&
                    !Enum.TryParse<ItemType>(itemType.Trim(), ignoreCase: true, out _))
                    throw new AgentAccessException($"itemType must be one of: {string.Join(", ", Enum.GetNames<ItemType>())}.");
                var matched = items
                    .Where(t => string.IsNullOrWhiteSpace(search) || t.Name.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase))
                    .Where(t => string.IsNullOrWhiteSpace(itemType) || t.ItemType.ToString().Equals(itemType.Trim(), StringComparison.OrdinalIgnoreCase))
                    .Where(t => string.IsNullOrWhiteSpace(tag) || TemplateTags.Parse(t.Tags).Contains(tag.Trim(), StringComparer.OrdinalIgnoreCase))
                    .ToList();
                var rows = matched.Take(ItemRowCap)
                    .Select(t => new AgentItemRow(t.Id, t.Name, t.ItemType.ToString(), t.ShortDescription,
                        TemplateTags.Parse(t.Tags), [.. EquipmentRules.TemplateSlots(t).Select(s => s.ToString())],
                        RangedWeaponProperties.AttackSkill(t), t.DamageClass, t.Value, t.Weight))
                    .ToList();
                return new AgentCatalog(Section: SectionItems, Items: rows, ItemMatches: matched.Count);
            }
            case SectionTemplates:
            {
                var templates = await _characterDal.GetNpcTemplatesAsync();
                var rows = templates
                    .Where(t => !t.IsArchived)
                    .Select(t => new AgentTemplateRow(t.Id, t.Name, t.Category, TemplateTags.Parse(t.Tags), t.Species, t.AgentControlled))
                    .ToList();
                return new AgentCatalog(Section: SectionTemplates, Templates: rows);
            }
            default:
                throw new AgentAccessException(
                    $"section must be \"{SectionOverview}\", \"{SectionSkills}\", \"{SectionItems}\" or \"{SectionTemplates}\".");
        }
    }

    private async Task<List<ItemTemplate>> RealItemTemplatesAsync() =>
        [.. (await _itemTemplateDal.GetAllTemplatesAsync()).Where(t => !t.IsVirtual)];

    #endregion

    #region Proposal

    /// <summary>
    /// Proposes a whole batch of NPCs to the GM as one proposal: every problem with the batch is
    /// listed at once before anything is proposed (so the agent can fix them in one go); the
    /// proposal's summary is a compact stat block per archetype. The call waits for the GM like the
    /// agent's other proposals do; on approval the server works as the table's GM (a server-made
    /// principal for the table's GM player, in its own DI scope): one template per archetype and the
    /// requested NPCs spawned from it, hidden. A part-way failure stops the batch where it was and
    /// the result says what was created and what failed - nothing is rolled back.
    /// </summary>
    /// <exception cref="AgentActionException">The batch has problems (every one is named).</exception>
    public async Task<NpcBatchGenerationResult> ProposeNpcsAsync(Guid tableId, NpcBatchRequest request,
        CancellationToken cancellationToken = default)
    {
        var plan = await PlanAsync(tableId, request);
        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = 0,
            NpcName = "New NPCs",
            Kind = ProposalKind.CreateNpcs,
            Summary = BuildSummary(plan)
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        return await ExecuteApprovedAsync(tableId, plan, proposal.Id);
    }

    private NpcProposal Submit(NpcProposal proposal)
    {
        var (submitted, error) = _queue.Submit(proposal);
        return submitted ?? throw new AgentActionException(error!);
    }

    private static NpcBatchGenerationResult NotApproved(ProposalStatus decision, NpcProposal proposal, CancellationToken cancellationToken)
    {
        // The agent's own cancellation ends the call as cancelled, not with a result
        cancellationToken.ThrowIfCancellationRequested();
        return decision == ProposalStatus.Rejected
            ? NpcBatchGenerationResult.From(AgentActionOutcome.Rejected, $"The GM rejected: {proposal.Summary}.", proposal.Id)
            : NpcBatchGenerationResult.From(AgentActionOutcome.Withdrawn, $"The GM didn't decide in time; withdrawn: {proposal.Summary}.", proposal.Id);
    }

    #endregion

    #region Planning and validation

    /// <summary>One archetype, validated and resolved against the catalogs.</summary>
    private sealed class ArchetypePlan
    {
        public required NpcArchetypeSpec Spec { get; init; }
        public required string Name { get; init; }
        public NpcPowerTier? Tier { get; init; }
        public SpeciesInfo? Species { get; init; }
        public Dictionary<string, int> Attributes { get; init; } = [];
        public List<(SkillInfo Skill, int Level)> Skills { get; init; } = [];
        public List<(ItemSpec Spec, ItemTemplate Template, EquipmentSlot? Slot)> Items { get; init; } = [];
        public List<(ItemSpec Spec, ItemTemplate Template, EquipmentSlot? Slot)> WeaponOptions { get; init; } = [];
        public List<(string Code, int Amount)> Money { get; init; } = [];
        public NpcDisposition Disposition { get; init; } = NpcDisposition.Hostile;

        /// <summary>The template a reuse archetype spawns from (null: a new template is created).</summary>
        public Character? ReusedTemplate { get; init; }

        public bool Reuse => Spec.ReuseTemplateId is not null;
    }

    private sealed class BatchPlan
    {
        public required Guid TableId { get; init; }
        public required GameTable Table { get; init; }
        public required List<ArchetypePlan> Archetypes { get; init; }
        public required List<string> TakenNames { get; init; }
    }

    /// <summary>
    /// Validates the whole batch against the catalogs and the table, collecting every problem into
    /// one <see cref="AgentActionException"/>: unknown species, skills or items (named), an unknown
    /// tier, an attribute or skill over the tier's max or under the floor, the Count and archetype
    /// limits, names beyond the Count, an item that isn't equippable in the given slot, a money code
    /// not in the setting, and a ReuseTemplateId that isn't an NPC template.
    /// </summary>
    private async Task<BatchPlan> PlanAsync(Guid tableId, NpcBatchRequest request)
    {
        var table = await _tableDal.GetTableAsync(tableId)
            ?? throw new AgentActionException($"Table {tableId} isn't your table.");
        if (table.Status != TableStatus.Active)
            throw new AgentActionException($"The table is {table.Status.ToString().ToLowerInvariant()}, not active.");

        var archetypes = request?.Archetypes ?? [];
        var issues = new List<string>();
        if (archetypes.Count is < 1 or > MaxArchetypes)
            issues.Add($"A batch holds 1 to {MaxArchetypes} archetypes: this one has {archetypes.Count}.");
        var total = archetypes.Sum(a => Math.Max(0, a?.Count ?? 0));
        if (total is < MinTotalNpcs or > MaxTotalNpcs)
            issues.Add($"The batch's NPCs total {MinTotalNpcs} to {MaxTotalNpcs}: this one totals {total}.");

        var speciesList = await _speciesListPortal.FetchAsync();
        var skillList = await _skillListPortal.FetchAsync();
        var itemTemplates = await RealItemTemplatesAsync();
        var provider = CurrencyProviderFactory.GetProvider(table.Theme);
        var characters = await _characterListPortal.FetchAsync(tableId);
        var takenNames = characters.Select(c => c.CharacterName).ToList();

        var plans = new List<ArchetypePlan>();
        for (int i = 0; i < archetypes.Count; i++)
        {
            var spec = archetypes[i];
            if (spec == null)
            {
                issues.Add($"Archetype {i + 1} is empty (null).");
                continue;
            }
            var name = spec.Name?.Trim() ?? "";
            var label = name.Length > 0 ? $"\"{name}\"" : $"Archetype {i + 1}";
            if (name.Length == 0)
                issues.Add($"{label}: Name is required (the template's name, and the spawned NPCs' name prefix).");
            if (spec.Count < 0)
                issues.Add($"{label}: Count can't be negative ({spec.Count}).");
            if (spec.Names is { Count: > 0 } && spec.Names.Count > spec.Count)
                issues.Add($"{label}: Names has {spec.Names.Count} names but Count is {spec.Count}.");
            if (spec.Names?.Any(string.IsNullOrWhiteSpace) == true)
                issues.Add($"{label}: Names can't hold a blank name.");
            foreach (var tag in spec.Tags ?? [])
                if (TemplateTags.Refusal(tag) is { } why)
                    issues.Add($"{label}: tag \"{tag}\" - {why.ToLowerInvariant()}");

            var disposition = NpcDisposition.Hostile;
            if (!string.IsNullOrWhiteSpace(spec.Disposition))
            {
                if (ParseEnum<NpcDisposition>(spec.Disposition) is { } parsed)
                    disposition = parsed;
                else
                    issues.Add($"{label}: disposition \"{spec.Disposition.Trim()}\" isn't one of: {string.Join(", ", Enum.GetNames<NpcDisposition>())}.");
            }

            if (spec.ReuseTemplateId is { } reuseId)
            {
                // A reuse archetype: the stat fields are ignored; the template is checked to be one
                // the GM can spawn from, and Count/Names/WeaponOptions/Disposition still validated
                Character? reused = null;
                try
                {
                    reused = await _characterDal.GetCharacterAsync(reuseId);
                }
                catch (NotFoundException)
                {
                    // refused below
                }
                if (reused is null || !reused.IsNpc || !reused.IsTemplate || reused.IsArchived)
                    issues.Add($"{label}: template {reuseId} isn't an NPC template of this table's GM.");

                plans.Add(new ArchetypePlan
                {
                    Spec = spec,
                    Name = name,
                    Disposition = disposition,
                    WeaponOptions = ResolveWeaponOptions(issues, label, spec, itemTemplates),
                    ReusedTemplate = reused is { IsNpc: true, IsTemplate: true, IsArchived: false } ? reused : null
                });
                continue;
            }

            var tier = NpcTiers.Find(spec.Tier);
            if (tier == null)
                issues.Add($"{label}: tier \"{spec.Tier?.Trim()}\" isn't one of: {string.Join(", ", NpcTiers.All.Select(t => t.Name))}.");

            SpeciesInfo? species = null;
            if (string.IsNullOrWhiteSpace(spec.Species))
                issues.Add($"{label}: Species is required (a species id or name from get_npc_catalog).");
            else
            {
                species = speciesList.FirstOrDefault(s => s.Id.Equals(spec.Species.Trim(), StringComparison.OrdinalIgnoreCase))
                    ?? speciesList.FirstOrDefault(s => s.Name.Equals(spec.Species.Trim(), StringComparison.OrdinalIgnoreCase));
                if (species == null)
                    issues.Add($"{label}: unknown species \"{spec.Species.Trim()}\".");
            }

            var attributes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in spec.Attributes ?? [])
            {
                var canonical = AttributeNames.FirstOrDefault(n => n.Equals(key.Trim(), StringComparison.OrdinalIgnoreCase));
                if (canonical == null)
                    issues.Add($"{label}: \"{key.Trim()}\" isn't one of the attributes: {string.Join(" ", AttributeNames)}.");
                else if (tier != null && (value < 1 || value > tier.AttributeMax))
                    issues.Add($"{label}: {canonical} {value} is outside the {tier.Name} tier's range (1 to {tier.AttributeMax}).");
                else
                    attributes[canonical!] = value;
            }

            var skills = new List<(SkillInfo Skill, int Level)>();
            foreach (var requested in spec.Skills ?? [])
            {
                var info = FindSkill(skillList, requested.Skill);
                if (info == null)
                    issues.Add($"{label}: unknown skill \"{requested.Skill?.Trim()}\".");
                else if (tier != null && (requested.Level < 0 || requested.Level > tier.SkillMax))
                    issues.Add($"{label}: {info.Name} level {requested.Level} is outside the {tier.Name} tier's range (0 to {tier.SkillMax}).");
                else
                    skills.Add((info!, requested.Level));
            }

            var items = new List<(ItemSpec Spec, ItemTemplate Template, EquipmentSlot? Slot)>();
            foreach (var requested in spec.Items ?? [])
            {
                if (requested == null)
                    continue;
                var template = FindItem(itemTemplates, requested.Item);
                if (template == null)
                {
                    issues.Add($"{label}: unknown item \"{requested.Item?.Trim()}\" (only real catalog items can be given; the generator never creates item templates).");
                    continue;
                }
                EquipmentSlot? slot = null;
                if (requested.Equip)
                {
                    var slotText = requested.Slot;
                    if (!string.IsNullOrWhiteSpace(slotText) && !TryParseSlot(slotText, out slot))
                    {
                        issues.Add($"{label}: item \"{template.Name}\": slot \"{slotText.Trim()}\" isn't one of the equipment slots.");
                        continue;
                    }
                    if (EquipmentRules.TargetSlots(template, slot, out var refusal) == null)
                    {
                        issues.Add($"{label}: item \"{template.Name}\" can't be equipped there ({(refusal ?? "it can't be equipped there").ToLowerInvariant()}).");
                        continue;
                    }
                }
                if (requested.Quantity < 1)
                {
                    issues.Add($"{label}: item \"{template.Name}\": quantity must be at least 1 ({requested.Quantity}).");
                    continue;
                }
                items.Add((requested, template, requested.Equip ? slot : null));
            }

            var money = new List<(string Code, int Amount)>();
            foreach (var (code, amount) in spec.Money ?? [])
            {
                var denomination = provider.Denominations
                    .FirstOrDefault(d => d.Code.Equals(code.Trim(), StringComparison.OrdinalIgnoreCase));
                if (amount < 0)
                    issues.Add($"{label}: money \"{code.Trim()}\" can't be negative ({amount}).");
                else if (denomination == null)
                    issues.Add($"{label}: money code \"{code.Trim()}\" isn't in the {table.Theme} setting (codes: {string.Join(", ", provider.Denominations.Select(d => d.Code))}).");
                else
                    money.Add((denomination.Code, amount));
            }

            plans.Add(new ArchetypePlan
            {
                Spec = spec,
                Name = name,
                Tier = tier,
                Species = species,
                Attributes = attributes,
                Skills = skills,
                Items = items,
                WeaponOptions = ResolveWeaponOptions(issues, label, spec, itemTemplates),
                Money = money,
                Disposition = disposition
            });
        }

        if (issues.Count > 0)
            throw new AgentActionException($"The NPC batch has {issues.Count} problem{(issues.Count == 1 ? "" : "s")}: {string.Join("; ", issues)}");

        return new BatchPlan { TableId = tableId, Table = table, Archetypes = plans, TakenNames = takenNames };
    }

    private static List<(ItemSpec Spec, ItemTemplate Template, EquipmentSlot? Slot)> ResolveWeaponOptions(
        List<string> issues, string label, NpcArchetypeSpec spec, IReadOnlyList<ItemTemplate> itemTemplates)
    {
        var resolved = new List<(ItemSpec Spec, ItemTemplate Template, EquipmentSlot? Slot)>();
        foreach (var requested in spec.WeaponOptions ?? [])
        {
            var template = FindItem(itemTemplates, requested);
            if (template == null)
            {
                issues.Add($"{label}: unknown weapon option \"{requested.Trim()}\".");
                continue;
            }
            if (EquipmentRules.TargetSlots(template, EquipmentSlot.MainHand, out var refusal) == null)
                issues.Add($"{label}: weapon option \"{template.Name}\" can't be equipped in the main hand ({(refusal ?? "it can't be equipped in the main hand").ToLowerInvariant()}).");
            else
                resolved.Add((new ItemSpec { Item = requested, Quantity = 1, Equip = true, Slot = nameof(EquipmentSlot.MainHand) }, template, EquipmentSlot.MainHand));
        }
        return resolved;
    }

    /// <summary>The equipment slot a name names (any case, spaces ignored); null and true when there is none; false when it isn't one.</summary>
    private static bool TryParseSlot(string? text, out EquipmentSlot? slot)
    {
        slot = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;
        var name = text.Trim().Replace(" ", "");
        foreach (var candidate in Enum.GetNames<EquipmentSlot>())
            if (candidate.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                slot = Enum.Parse<EquipmentSlot>(candidate);
                return true;
            }
        return false;
    }

    private static T? ParseEnum<T>(string? value) where T : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var text = value.Trim();
        foreach (var candidate in Enum.GetNames<T>())
            if (candidate.Equals(text, StringComparison.OrdinalIgnoreCase))
                return Enum.Parse<T>(candidate);
        return null;
    }

    private static SkillInfo? FindSkill(IReadOnlyList<SkillInfo> skills, string? what)
    {
        var text = what?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        return skills.FirstOrDefault(s => s.Id.Equals(text, StringComparison.OrdinalIgnoreCase))
            ?? skills.FirstOrDefault(s => s.Name.Equals(text, StringComparison.OrdinalIgnoreCase));
    }

    private static ItemTemplate? FindItem(IReadOnlyList<ItemTemplate> templates, string? what)
    {
        var text = what?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        if (int.TryParse(text, out var id))
            return templates.FirstOrDefault(t => t.Id == id);
        return templates.FirstOrDefault(t => t.Name.Equals(text, StringComparison.OrdinalIgnoreCase));
    }

    #endregion

    #region Summary

    /// <summary>The proposal's summary: a compact multi-line stat block per archetype, for the GM to read.</summary>
    private string BuildSummary(BatchPlan plan)
    {
        var lines = new List<string>();
        foreach (var p in plan.Archetypes)
        {
            var spec = p.Spec;
            var run = spec.AgentControlled ? "agent-run" : "GM-run";
            var countText = spec.Count > 0 ? $"×{spec.Count}" : "(template only)";
            if (p.Reuse)
            {
                var template = p.ReusedTemplate;
                lines.Add($"{p.Name} {countText} (difficulty {template?.DifficultyRating ?? 0}, {template?.Species}, {p.Disposition}, {run}) - reusing template #{spec.ReuseTemplateId} \"{template?.Name}\"");
                if (spec.Names is { Count: > 0 })
                    lines.Add($"  Names: {string.Join(", ", spec.Names)}");
                if (p.WeaponOptions.Count > 0)
                    lines.Add($"  Weapon options: {string.Join(", ", p.WeaponOptions.Select(w => w.Template.Name))} (in turn, in each NPC's main hand)");
                continue;
            }

            lines.Add($"{p.Name} {countText} ({p.Tier?.Name}, {p.Species?.Name}, {p.Disposition}, {run}) - new template");
            lines.Add($"  {string.Join(" ", AttributeNames.Select(n => $"{n} {p.Attributes.GetValueOrDefault(n, 10)}"))}");
            if (p.Skills.Count > 0)
                lines.Add($"  Skills: {string.Join(", ", p.Skills.Select(s => $"{s.Skill.Name} {s.Level}"))}");
            var gear = GearText(p);
            if (gear.Length > 0)
                lines.Add($"  Gear: {gear}");
            if (p.WeaponOptions.Count > 0)
                lines.Add($"  Weapon options: {string.Join(", ", p.WeaponOptions.Select(w => w.Template.Name))} (in turn, in each NPC's main hand)");
        }
        return string.Join("\n", lines);
    }

    private static string GearText(ArchetypePlan p)
    {
        var parts = p.Items.Select(i =>
        {
            var text = i.Spec.Quantity > 1 ? $"{i.Spec.Quantity} {i.Template.Name}" : i.Template.Name;
            if (i.Spec.Equip)
            {
                var slot = i.Slot ?? EquipmentRules.TemplateSlots(i.Template).FirstOrDefault();
                text += $" ({SlotText(slot)})";
            }
            return text;
        });
        var gear = string.Join(", ", parts);
        var funds = string.Join(", ", p.Money.Select(m => $"{m.Amount} {m.Code}"));
        return gear.Length > 0 && funds.Length > 0 ? $"{gear}; {funds}" : gear + funds;
    }

    private static string SlotText(EquipmentSlot? slot) =>
        slot is { } s && EquipmentRules.IsHandSlot(s) ? s.GetDisplayName().ToLowerInvariant() : "worn";

    #endregion

    #region Approved work

    /// <summary>
    /// The approved batch, as the table's GM: a server-made principal for the table's GM player
    /// (the GM approved it on their own screen), and the work runs in its own DI scope whose
    /// ApplicationContext carries it. One template per archetype (unless reused), the NPCs spawned
    /// from it, each instance's weapon option, variation and who-runs-it fix. A part-way failure
    /// stops where it was: the result says what was created and what failed.
    /// </summary>
    private async Task<NpcBatchGenerationResult> ExecuteApprovedAsync(Guid tableId, BatchPlan plan, Guid proposalId)
    {
        var created = new List<NpcArchetypeGeneration>();
        try
        {
            // The table may have moved on since the proposal: check again with fresh state
            var table = await _tableDal.GetTableAsync(tableId)
                ?? throw new AgentActionException($"Table {tableId} isn't your table.");
            if (table.Status != TableStatus.Active)
                throw new AgentActionException($"The table is {table.Status.ToString().ToLowerInvariant()}, not active.");

            var principal = Security.ThreaPrincipal.ForTableGameMaster(table.GameMasterId);
            await using var scope = _scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<ApplicationContext>().User = principal;
            var services = scope.ServiceProvider;
            var characterPortal = services.GetRequiredService<IDataPortal<CharacterEdit>>();
            var spawnerPortal = services.GetRequiredService<IDataPortal<NpcSpawner>>();
            var itemService = services.GetRequiredService<ItemManagementService>();
            var freshCharacters = await services.GetRequiredService<IDataPortal<TableCharacterList>>().FetchAsync(tableId);
            var takenNames = freshCharacters.Select(c => c.CharacterName).ToList();

            foreach (var p in plan.Archetypes)
            {
                var templateId = p.Reuse ? p.Spec.ReuseTemplateId!.Value : await CreateTemplateAsync(characterPortal, itemService, plan, p);

                var spawned = new List<NpcSpawnedNpc>();
                for (int i = 0; i < p.Spec.Count; i++)
                {
                    var desired = p.Spec.Names is { } names && i < names.Count ? names[i].Trim() : $"{p.Name} {i + 1}";
                    var name = FreeName(takenNames, desired, p.Name);
                    takenNames.Add(name);

                    var spawner = spawnerPortal.Create();
                    spawner.TemplateId = templateId;
                    spawner.TableId = tableId;
                    spawner.Name = name;
                    spawner.Disposition = p.Disposition;
                    spawner = await spawnerPortal.ExecuteAsync(spawner);
                    if (!spawner.Success)
                        throw new AgentActionException($"spawning {name} failed: {spawner.ErrorMessage}");
                    spawned.Add(new NpcSpawnedNpc(spawner.SpawnedCharacterId, name));
                }

                for (int i = 0; i < spawned.Count; i++)
                    await CustomizeSpawnedAsync(characterPortal, itemService, p, spawned[i], i);

                created.Add(new NpcArchetypeGeneration(p.Name, templateId, spawned));
            }

            var total = created.Sum(c => c.SpawnedNpcs.Count);
            var message = $"Created {total} NPCs: {string.Join(", ", created.SelectMany(c => c.SpawnedNpcs.Select(n => n.Name)))}.";
            _activityLog.Publish(new ActivityLogMessage
            {
                TableId = tableId,
                Message = message,
                Source = TableTimeService.GmSource,
                Category = ActivityCategory.General,
                GmOnly = true
            });
            return NpcBatchGenerationResult.From(AgentActionOutcome.Done, message, proposalId, created);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return NpcBatchGenerationResult.From(AgentActionOutcome.Failed,
                $"Approved, but the batch couldn't be completed: {ex.Message}", proposalId, created);
        }
    }

    /// <summary>
    /// Creates one archetype's template: the fields the spec gives (the attributes' base values, the
    /// skill levels, the wallet's money), saved, with its gear added and equipped as the item editor
    /// does. Returns the template's id.
    /// </summary>
    private async Task<int> CreateTemplateAsync(IDataPortal<CharacterEdit> characterPortal, ItemManagementService itemService,
        BatchPlan plan, ArchetypePlan p)
    {
        var template = await characterPortal.CreateAsync(0, p.Species!);
        template.IsNpc = true;
        template.IsTemplate = true;
        template.VisibleToPlayers = true;
        // The table's setting: the wallet gains its currencies (the money below then has entries)
        template.Setting = plan.Table.Theme;
        template.Wallet.AddMissing(plan.Table.Theme, _walletEntryPortal);
        template.Name = p.Name;
        template.Description = p.Spec.Description ?? string.Empty;
        template.Category = string.IsNullOrWhiteSpace(p.Spec.Category) ? DefaultCategory : p.Spec.Category!.Trim();
        template.Tags = TemplateTags.Join(p.Spec.Tags ?? []);
        template.TemplateNotes = p.Spec.TemplateNotes;
        template.DefaultDisposition = p.Disposition;
        template.AgentControlled = p.Spec.AgentControlled;
        template.DifficultyRating = NpcTiers.IndexOf(p.Tier!) + 1;

        foreach (var attribute in template.AttributeList)
            attribute.BaseValue = p.Attributes.TryGetValue(attribute.Name, out var value) ? value : 10;
        foreach (var (skill, level) in p.Skills)
        {
            var existing = template.Skills.FirstOrDefault(s => s.Id == skill.Id || s.Name == skill.Name);
            if (existing != null)
                existing.Level = level;
            else
                (await template.Skills.AddSkillAsync(skill.Id, _skillListPortal, _skillChildPortal)).Level = level;
        }
        foreach (var (code, amount) in p.Money)
            template.Wallet.SetAmount(code, amount);

        template = await template.SaveAsync();

        foreach (var (requested, itemTemplate, slot) in p.Items)
        {
            // A stackable item is one stack; other items are one instance each (as the item editor adds them)
            var stacks = itemTemplate.IsStackable ? 1 : requested.Quantity;
            for (int s = 0; s < stacks; s++)
            {
                var quantity = itemTemplate.IsStackable ? requested.Quantity : 1;
                var added = await AddItemAsync(itemService, template, itemTemplate, quantity);
                if (requested.Equip && s == 0)
                    await EquipAsync(itemService, template, added, itemTemplate, slot);
            }
        }
        if (template.IsDirty)
            template = await template.SaveAsync();

        return template.Id;
    }

    /// <summary>
    /// One spawned NPC's variation: its weapon option in its main hand (in place of the template's
    /// main-hand weapon, which stays in its inventory), the +/-1 attribute rolls (within
    /// 1..the tier's max), and the who-runs-it fix when a reused template's flag differs from the
    /// spec's. Vary and the flag fix are skipped for a reused template (its stats are the template's).
    /// </summary>
    private async Task CustomizeSpawnedAsync(IDataPortal<CharacterEdit> characterPortal, ItemManagementService itemService,
        ArchetypePlan p, NpcSpawnedNpc spawned, int index)
    {
        var spec = p.Spec;
        (ItemSpec Spec, ItemTemplate Template, EquipmentSlot? Slot)? weaponOption =
            p.WeaponOptions.Count > 0 ? p.WeaponOptions[index % p.WeaponOptions.Count] : null;
        var vary = spec.Vary && !p.Reuse && p.Tier != null;
        var flagFix = p.Reuse && p.ReusedTemplate != null && p.ReusedTemplate.AgentControlled != spec.AgentControlled;
        if (weaponOption == null && !vary && !flagFix)
            return;

        var npc = await characterPortal.FetchAsync(spawned.Id);
        if (weaponOption is { } option)
        {
            var added = await AddItemAsync(itemService, npc, option.Template, 1);
            // Equipping in the main hand displaces the template's main-hand weapon (EquipItemAsync unequips it; it stays in the inventory)
            await EquipAsync(itemService, npc, added, option.Template, option.Slot);
        }
        if (vary)
        {
            // +/-1 on up to two random attributes, staying within 1..the tier's max; the attribute rules recompute the derived values as the attribute tab's do
            var picks = npc.AttributeList.Select(a => a.Name).OrderBy(_ => _random.Next()).Take(2).ToList();
            foreach (var pick in picks)
            {
                var attribute = npc.AttributeList.First(a => a.Name == pick);
                var delta = _random.Next(2) == 0 ? -1 : 1;
                attribute.BaseValue = Math.Clamp(attribute.BaseValue + delta, 1, p.Tier!.AttributeMax);
            }
        }
        if (flagFix)
            npc.AgentControlled = spec.AgentControlled;
        if (npc.IsDirty)
            npc = await npc.SaveAsync();
    }

    private static async Task<CharacterItem> AddItemAsync(ItemManagementService itemService, CharacterEdit owner,
        ItemTemplate itemTemplate, int quantity)
    {
        var item = new CharacterItem
        {
            Id = Guid.NewGuid(),
            ItemTemplateId = itemTemplate.Id,
            OwnerCharacterId = owner.Id,
            StackSize = quantity,
            CurrentDurability = itemTemplate.HasDurability ? itemTemplate.MaxDurability : null,
            CreatedAt = DateTime.UtcNow
        };
        var result = await itemService.AddItemToInventoryAsync(owner, item);
        return result.Success && result.Item != null
            ? result.Item
            : throw new AgentActionException($"adding {itemTemplate.Name} failed: {result.ErrorMessage}");
    }

    private static async Task EquipAsync(ItemManagementService itemService, CharacterEdit owner, CharacterItem item,
        ItemTemplate itemTemplate, EquipmentSlot? slot)
    {
        var slots = EquipmentRules.TargetSlots(itemTemplate, slot, out var refusal);
        if (slots == null)
            throw new AgentActionException($"equipping {itemTemplate.Name} failed: {refusal}");
        var result = await itemService.EquipItemAsync(owner, item.Id, slots.Count == 1 ? slots[0] : null);
        if (!result.Success)
            throw new AgentActionException($"equipping {itemTemplate.Name} failed: {result.ErrorMessage}");
    }

    /// <summary>
    /// The name to spawn with: the desired one when the table doesn't use it, else the next free
    /// number - a generated name's ("<prefix> N") number bumped, or a number appended to a taken one.
    /// </summary>
    private static string FreeName(IReadOnlyCollection<string> taken, string desired, string prefix)
    {
        if (!taken.Contains(desired, StringComparer.OrdinalIgnoreCase))
            return desired;
        if (desired.StartsWith(prefix + " ", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(desired[(prefix.Length + 1)..], out var number))
        {
            for (int n = number + 1; ; n++)
            {
                var candidate = $"{prefix} {n}";
                if (!taken.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                    return candidate;
            }
        }
        for (int n = 2; ; n++)
        {
            var candidate = $"{desired} {n}";
            if (!taken.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                return candidate;
        }
    }

    #endregion
}
