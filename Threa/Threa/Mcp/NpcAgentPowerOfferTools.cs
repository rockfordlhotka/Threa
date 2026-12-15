using System.ComponentModel;
using GameMechanics.Powers;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Threa.Mcp;

/// <summary>
/// An NPC agent's answer to a power cast on one of its NPCs (design/POWERS.md "Built (stage 5c)"; Rocky 2026-12-15: an
/// agent-run NPC answers for itself, as a player does for their character; the GM can still answer for it). Not a
/// proposal. <c>wait_for_npc_turn</c> reports the offer (a <c>PowerOffer</c> need with its <c>OfferId</c>).
/// </summary>
[McpServerToolType]
public sealed class NpcAgentPowerOfferTools(PowerOfferService offers)
{
    public const string AnswerPowerOffer = "answer_power_offer";

    [McpServerTool(Name = AnswerPowerOffer, Title = "Accept or resist a power cast on an NPC", ReadOnly = false,
        Destructive = false, Idempotent = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Answers a power cast on one of your NPCs (a PowerOffer need from wait_for_npc_turn, with its OfferId). " +
                 "\"accept\": it lands on the NPC as cast (its effect, its healing). \"resist\": the NPC fights it off as " +
                 "if it were an attack: a resisted power attack starts against the NPC (its resistance roll, WIL unless " +
                 "the power names another, against the cast's total); wait_for_npc_turn then reports it as Attacked, and " +
                 "you answer it with defend (no defense choice: the resistance roll is made for you). A hit lands what " +
                 "accepting would have. There is no free decline. Answer once; the answer is logged at the table.")]
    public async Task<PowerOfferOutcome> AnswerPowerOfferAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The offer's id: OfferId from the PowerOffer need.")] Guid offerId,
        [Description("\"accept\" or \"resist\".")] string choice)
    {
        _ = (request.User ?? throw new McpException("The request isn't authenticated.")).GetAgentTableId();
        var answer = choice?.Trim().ToLowerInvariant() switch
        {
            "accept" => PowerOfferChoice.Accept,
            "resist" => PowerOfferChoice.Resist,
            _ => throw new McpException("The choice is \"accept\" or \"resist\".")
        };
        var result = await offers.AnswerAsync(offerId, answer);
        if (!result.Answered)
            throw new McpException(result.Message);
        return new PowerOfferOutcome(result.Message, result.InteractionId);
    }

    /// <summary>What an answer came to.</summary>
    /// <param name="Message">The table's log line.</param>
    /// <param name="InteractionId">For a resisted power: the exchange to answer with defend.</param>
    public sealed record PowerOfferOutcome(string Message, Guid? InteractionId);
}
