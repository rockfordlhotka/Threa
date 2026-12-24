using System.ComponentModel;
using GameMechanics.Agents;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Threa.Mcp;

/// <summary>
/// The MCP tool an NPC agent waits with: it returns when one of the table's NPCs has something
/// to decide (<see cref="NpcTurnWatcher"/>). It runs as a Tasks extension task when the client
/// opts in (<see cref="NpcAgentCallMode"/>), like the action tools.
/// </summary>
[McpServerToolType]
public sealed class NpcAgentTurnTools(NpcTurnWatcher watcher)
{
    public const string WaitForNpcTurn = "wait_for_npc_turn";

    private const int DefaultWaitMinutes = 30;
    private const int MaxWaitMinutes = 110; // under the task store's 2 h time to live

    [McpServerTool(Name = WaitForNpcTurn, Title = "Wait for the NPCs' turn",
        ReadOnly = true, Idempotent = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Waits until one of your NPCs has something to decide, then returns what it is: combat started " +
                 "or ended, the GM calling for buy-backs (answer with buy_back_time) or buy-forwards " +
                 "(act_in_next_phase), a phase in which NPCs act (P for all of them; attack now), a character " +
                 "attacking an NPC (defend), an attack your own NPC made resolving or being called off (finding 1: " +
                 "AttackResolved - the resolved exchange in the need's Exchange, as the attack tool used to return it " +
                 "(hit or miss, SV, damage, wounds, map changes) - or AttackCancelled: it was called off, anything " +
                 "paid for it refunded; both events, not decisions: play on), or the GM calling for a roll from NPCs (RollCall, in or out of combat: " +
                 "answer each NPC with answer_roll_call and the need's CallId), or a power cast on an NPC (PowerOffer: " +
                 "accept or resist it with answer_power_offer and the need's OfferId), or an NPC with a concentration " +
                 "of its own running (Gathering: it gathers mana; ExtendedConcentration: it works an extended action - " +
                 "both reported so you know what it's doing, nothing to answer), or the GM calling for an NPC's step " +
                 "in a running extended action (CalledStep: answer with take_step), or an NPC's disposition " +
                 "changing (SideChanged: it turned sides - an event, not a decision: re-read the table and play its new side), " +
                 "or a GM announcement posted since your last cursor (Announcement: the GM narrated or announced something to " +
                 "the table - an event, not a decision: read it and let your NPCs react - say, move, propose actions; " +
                 "get_table_log has the rest), or a player character walking into one of your NPCs' sight out of combat " +
                 "(Sighted: an event - decide how it reacts: hail them (say), hide or flee (move, set_posture), raise the " +
                 "alarm; a fight is the GM's to start), or the GM telling you something privately (Instruction: Message is what " +
                 "they want of you; do it before anything else, never let an NPC say it aloud, and pass its InstructionId " +
                 "to report_status once it is done). " +
                 "Needs lists everything open, IsNew marks what wasn't in the cursor; a side change, an announcement and a " +
                 "sighting are listed only when they're new. " +
                 "Pass the returned cursor to the next call so you aren't woken again for the same thing; leave it " +
                 "out the first time (then whatever is open now is returned at once). Status is \"Decide\", or " +
                 "\"TimedOut\" when nothing came up in time: just call again with the cursor. Call it as a task if " +
                 "you can; as a plain call it holds the request open while it waits. While it waits, a call that " +
                 "carries a progressToken gets an MCP progress notification every half minute or so (\"waiting for the " +
                 "table\"), so a client with an idle timeout keeps seeing life; a client without progress support " +
                 "should pass a waitMinutes shorter than its own call timeout, so the call answers before it " +
                 "gives up on it.")]
    public async Task<AgentTurnResult> WaitForNpcTurnAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The cursor from the previous wait_for_npc_turn result; leave out on the first call.")]
        string? cursor = null,
        [Description("How long to wait before returning \"TimedOut\", in minutes (default 30, at most 110).")]
        int waitMinutes = DefaultWaitMinutes,
        CancellationToken cancellationToken = default)
    {
        if (waitMinutes is < 1 or > MaxWaitMinutes)
            throw new McpException($"waitMinutes must be from 1 to {MaxWaitMinutes}.");

        var tableId = (request.User ?? throw new McpException("The request isn't authenticated.")).GetAgentTableId();
        try
        {
            return await watcher.WaitAsync(tableId, cursor, TimeSpan.FromMinutes(waitMinutes), cancellationToken);
        }
        catch (AgentActionException ex)
        {
            throw new McpException(ex.Message);
        }
    }
}
