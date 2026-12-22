using System.ComponentModel;
using GameMechanics;
using GameMechanics.Agents;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Threa.Mcp;

/// <summary>
/// MCP tools for creating NPCs at the table (design/NPC_AGENT_MCP.md "NPC generation"): the
/// catalogs the agent designs a batch from (<see cref="GetNpcCatalog"/>) and the batch proposal
/// itself (<see cref="CreateNpcs"/>) - one proposal for the whole batch, which the GM approves or
/// rejects on the GM table page like every other proposal; on approval the server creates one
/// reusable template per archetype and spawns the requested NPCs from it, hidden. The table comes
/// from the agent key's claims on the MCP request (<see cref="MessageContext.User"/>), never from a
/// tool argument.
/// </summary>
/// <remarks>
/// <see cref="CreateNpcs"/> waits for the GM, so it runs as a Tasks extension task when the client
/// opts in (<see cref="NpcAgentCallMode"/>).
/// </remarks>
[McpServerToolType]
public sealed class NpcAgentCreationTools(NpcGenerator generator)
{
    public const string GetNpcCatalog = "get_npc_catalog";
    public const string CreateNpcs = "create_npcs";

    private const string WaitsForGm =
        " The GM approves or rejects the whole batch first: as a task (tasks extension) it stays working until the GM" +
        " decides; as a plain call it waits just as long.";

    private const string ArchetypeShape =
        " Each archetype: { \"name\": \"Human Bandit\" (the template's name and the NPCs' name prefix), \"species\": species id or name," +
        " \"tier\": Minion|Regular|Veteran|Elite|Boss, \"count\": how many to spawn (0: template only)," +
        " \"names\": optional instance names (else \"<name> 1\", \"<name> 2\", ...)," +
        " \"attributes\": { \"STR\": 12, ... } base values (missing = 10; the tier's max applies)," +
        " \"skills\": [ { \"skill\": id or name, \"level\": 4 } ], \"items\": [ { \"item\": id or name, \"quantity\": 1, \"equip\": false, \"slot\": \"MainHand\" } ]," +
        " \"weaponOptions\": [ alternative weapons, spawned NPC i gets option i % n in its main hand ]," +
        " \"money\": { \"sp\": 12 } denomination codes of the table's setting, \"description\": appearance," +
        " \"templateNotes\": tactics and personality, \"category\": default \"Generated\", \"tags\": [ ... ]," +
        " \"disposition\": Hostile|Neutral|Friendly, \"agentControlled\": true (the agent runs them; false: the GM runs them)," +
        " \"vary\": true (each NPC gets +/-1 on up to two random attributes within the tier's max)," +
        " \"reuseTemplateId\": spawn from an existing template instead of creating one (then only count, names, agentControlled, disposition and weaponOptions are read) }.";

    [McpServerTool(Name = GetNpcCatalog, Title = "Get NPC catalog",
        ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Reads the catalogs you design a batch of NPCs from (create_npcs). section: \"overview\" (the default): the table's setting," +
                 " its currency denominations (code, name, value in the smallest unit), the power tiers (Minion/Regular/Veteran/Elite/Boss with their attribute and skill maxima)," +
                 " the species (id, name, attribute modifiers, size) and the catalog counts; \"skills\": every skill (id, name, category, primary attribute, IsMagic/IsTheology/IsPsionic, IsStandard - the standard skills every character has);" +
                 " \"items\": the real (non-virtual) item templates (id, name, type, short description, tags, equipment slots, weapon skill, damage class, value, weight) - only these can be given as gear, the generator never creates item templates (capped at 100 rows, ItemMatches says how many matched);" +
                 " \"templates\": the GM's existing NPC templates (id, name, category, tags, species, AgentControlled) to reuse via reuseTemplateId instead of making a new one." +
                 " Filters: search (name contains, case-insensitive: skills and items), itemType (items), tag (items). Call this before create_npcs.")]
    public async Task<AgentCatalog> GetCatalogAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("Which section: \"overview\" (default), \"skills\", \"items\" or \"templates\".")] string? section = null,
        [Description("Keep the rows whose name contains this (case-insensitive): the skills and items sections.")] string? search = null,
        [Description("Keep the rows of this item type (its name, any case): the items section.")] string? itemType = null,
        [Description("Keep the rows carrying this tag (any case): the items section.")] string? tag = null)
    {
        var tableId = TableIdOf(request);
        try
        {
            return await generator.GetCatalogAsync(tableId, section, search, itemType, tag);
        }
        catch (AgentAccessException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool(Name = CreateNpcs, Title = "Create NPCs",
        ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes a whole batch of new NPCs to the GM - one proposal for the batch, with a stat-block preview the GM reads." +
                 WaitsForGm + " On approval the server creates one reusable NPC template per archetype (category \"Generated\" unless the archetype gives one)" +
                 " and spawns the requested number of NPCs from each onto the table, hidden (as the GM's own spawner does), each with its own name and, by default, a small variation." +
                 " Tiers cap the attributes' base values and the skill levels (Minion 11/3, Regular 13/4, Veteran 14/5, Elite 14/6, Boss 15/8; attribute floor 1, skill floor 0)." +
                 " Gear: only existing (non-virtual) item templates from get_npc_catalog - never names an item the catalog doesn't have; unknown species, skills or items are refused by name." +
                 " Weapons spawn unloaded (a bow starts with no arrow in it), unless the character loaded it ahead of time: load it out of combat before the fight - it's free there." +
                 " Powers only when the request asks for them: magic/power skills that exist in the skill catalog." +
                 " Call get_npc_catalog first (overview, then items/skills for the setting). 1-6 archetypes, 1-30 NPCs between them." +
                 ArchetypeShape +
                 " The result says what was made: per archetype the template's id and the spawned NPCs' ids and names; a part-way failure says exactly what was created and what failed.")]
    public async Task<NpcBatchGenerationResult> CreateNpcsAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The batch's archetypes (see the tool's description for each one's fields).")] List<NpcArchetypeSpec> archetypes,
        CancellationToken cancellationToken = default)
    {
        var tableId = TableIdOf(request);
        var specs = archetypes ?? [];

        try
        {
            return await generator.ProposeNpcsAsync(tableId, new NpcBatchRequest { Archetypes = specs }, cancellationToken);
        }
        catch (Exception ex) when (ex is AgentActionException or AgentAccessException)
        {
            throw new McpException(ex.Message);
        }
    }

    private static Guid TableIdOf(RequestContext<CallToolRequestParams> request) =>
        (request.User ?? throw new McpException("The request isn't authenticated.")).GetAgentTableId();
}
