using System.ComponentModel;
using GameMechanics.Agents;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Threa.Mcp;

/// <summary>
/// Read-only MCP tools for an AI agent running one table's NPCs. The table comes from the agent
/// key the request authenticated with, never from a tool argument.
/// </summary>
[McpServerToolType]
public sealed class NpcAgentTools(NpcAgentView view, IHttpContextAccessor http)
{
    private Guid TableId => (http.HttpContext ?? throw new InvalidOperationException("No HTTP request."))
        .User.GetAgentTableId();

    [McpServerTool(Name = "get_table_state", Title = "Get table state",
        ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Gets the table you run NPCs for: its status, whether it is in combat, the round, " +
                 "the game time, every NPC (with FAT/VIT pools, AP, wounds, effects and disposition - " +
                 "its Side: Party, None or Against party; set_disposition proposes a change), the player " +
                 "characters in brief (use observe_character for more), how many attacks on NPCs are waiting, " +
                 "and in combat the round timeline: the stage (Start, BuyBackCall, Timeline, BuyForwardCall), " +
                 "the current and next phase around the primary phase P (\"P-2\", \"P\", \"P+1\") and who acts in which phase. " +
                 "ExtendedActions: the extended actions running at the table (design/POWERS.md \"Built (stage 8a)\": " +
                 "id, name, kind, participants, the step TV now, the risk track with how much a failed step adds, " +
                 "and whose step the GM has called for) - take_step works them, join_extended_action joins them.")]
    public Task<AgentTableState> GetTableStateAsync() => view.GetTableStateAsync(TableId);

    [McpServerTool(Name = "get_npc", Title = "Get NPC",
        ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Gets one NPC's full sheet: attributes, skills with ability scores (AS), equipped " +
                 "items, active effects (each with a Suppressed reason when it is suppressed - the effect stays on " +
                 "the character but does nothing while suppressed), combat stance (set_stance), disposition and its Side (set_disposition proposes a change) and pools, PowerPools: its mana, one per school whose mana skill " +
                 "it has (Kind \"mana:fire\", Current and Max, the skill's level), and LastConcentrationCheck: the roll of " +
                 "the last skill it used that needs concentration first (use_skill), made when that concentration " +
                 "completed, or why it wasn't rolled. Size: its species' size (Tiny, Small, Medium, Large, Huge): its token's " +
                 "footprint on the battle map unless the GM sized it, and the target size modifier against a ranged attack on it " +
                 "(" + GameMechanics.Reference.SpeciesSizes.TvList + "), filled in on its defense. " +
                 "Powers: the powers it knows (design/POWERS.md \"Built (stage 12)\": Id and Name, Level, Category, Tags, " +
                 "Schools (the schools whose mana its costs draw on, their ids), Cost in words, TV (null: no roll; Check " +
                 "says it in words), Speed - instant, sorcery or ritual -, TakesRounds (how long it takes), Delivery and " +
                 "Reach, its Effect, Damage, Healing and DispelTags, whether it's a Ritual (begun as an extended action, " +
                 "not cast), and NotCastable: why it can't be cast now), what activate_power casts; ItemPools: the pools its items hold (a battery, charges, a light's fuel; " +
                 "what an item power's costs draw on; Recharge and RechargeSource: how it recharges - \"1 every 10 min\" - and from " +
                 "which outside source); Sources: the outside sources it can draw on (name, limit left, cut off, Recharge: " +
                 "how the table's state recharges it, DrawnBy: what of the NPC's draws on it); Counters: the powers it " +
                 "can counter now (design/POWERS.md " +
                 "\"Built (stage 5e)\": what they are, who cast them and on whom; counter_power casts an instant " +
                 "against them). Aliases, Notes and TemplateNotes: the GM's notes - the NPC's aliases, the GM's session notes (a spawned NPC's Notes), and the GM's tactics and spawn conditions (TemplateNotes: the NPC's own, or for an NPC spawned from a template the source template's). Play the NPC from its Description, Aliases, Notes and TemplateNotes, follow the TemplateNotes' tactics, and never let the NPC say these aloud. Only NPCs at your table.")]
    public async Task<AgentNpcDetail> GetNpcAsync(
        [Description("The NPC's character id, from get_table_state.")] int characterId)
    {
        try
        {
            return await view.GetNpcAsync(TableId, characterId);
        }
        catch (AgentAccessException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool(Name = "observe_character", Title = "Observe a player character",
        ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Gets what your NPCs can see of a player character: name, species, height, weight, " +
                 "skin, hair, description, portrait URL (may be relative to the Threa site), visible " +
                 "wounds and the gear they wear or hold. Not their sheet (attributes, skills, pools) " +
                 "and not implants.")]
    public async Task<AgentObservedCharacter> ObserveCharacterAsync(
        [Description("The player character's id, from get_table_state.")] int characterId)
    {
        try
        {
            return await view.ObservePlayerCharacterAsync(TableId, characterId);
        }
        catch (AgentAccessException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool(Name = "get_pending_attacks", Title = "Get pending attacks on NPCs",
        ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Lists attacks (and medical actions) on your table's NPCs that haven't resolved yet, " +
                 "oldest first, with who is attacking, which NPC, the weapon and how far the exchange " +
                 "has got, and the SuggestedCover the battle map gives the NPC against a ranged attack (defend's " +
                 "default; CoverNote names who stands in the line of fire when that is the reason: ½ cover). Answer one with defend. " +
                 "These are the map's facts as the attack was set up: they are taken again when it resolves, so if either token " +
                 "moves first, what the map filled in (moving, range, cover, light) follows where they are then (a value you " +
                 "named yourself stays yours), and a target out of reach, beyond Extreme range or out of sight calls it off " +
                 "(refunded); the result's MapChanges says what changed. ResistWith set: a power the NPC resists with that " +
                 "attribute or skill instead of defending (defend rolls it, free). Reactions: the instants the NPC can cast " +
                 "as the defense now (design/POWERS.md \"Built (stage 5e)\": skill id and name; defend with defense " +
                 "\"Power\" and power casts one as the defense).")]
    public async Task<PendingAttacks> GetPendingAttacksAsync() => new(await view.GetPendingAttacksAsync(TableId));

    /// <summary>Structured output must be an object, so the list is wrapped.</summary>
    public sealed record PendingAttacks(IReadOnlyList<AgentPendingAttack> Attacks);
}
