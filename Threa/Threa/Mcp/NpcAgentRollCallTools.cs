using System.ComponentModel;
using GameMechanics.RollCalls;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Threa.Mcp;

/// <summary>
/// An NPC agent's answer to the GM's call for a roll (design/CALLED_ROLLS.md, "NPC agents (MCP)"): no GM approval
/// (Rocky 2026-12-10), so it's a plain call, not a proposal. <c>wait_for_npc_turn</c> reports the call (a
/// <c>RollCall</c> need with its <c>CallId</c>).
/// </summary>
[McpServerToolType]
public sealed class NpcAgentRollCallTools(RollCallService rollCalls)
{
    public const string AnswerRollCall = "answer_roll_call";

    [McpServerTool(Name = AnswerRollCall, Title = "Answer the GM's call for a roll", ReadOnly = false, Destructive = false,
        Idempotent = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Answers the GM's call for a roll (a RollCall need from wait_for_npc_turn, with its CallId and the " +
                 "NPCs called) for one of your NPCs: its AS for the skill or attribute + 4dF+, against the call's TV. " +
                 "It is not an action: no base cost, no -1 AS for having acted, nothing counted, concentration and " +
                 "parry mode kept. A boost is up to you (no GM approval): each AP or FAT spent is +1 AS, paid from the " +
                 "NPC as a cost that isn't an action. Answer once per NPC; the result comes back at once and is logged " +
                 "at the table (an NPC hidden from the players only in the GM's lines). With a hidden TV the result has " +
                 "the total but no TV or SV: the GM judges it.")]
    public async Task<RollCallAnswerOutcome> AnswerRollCallAsync(
        RequestContext<CallToolRequestParams> request,
        [Description("The call's id: CallId from the RollCall need.")] Guid callId,
        [Description("The NPC's character id (one of the need's NpcIds).")] int npcId,
        [Description("Optional AP spent for +1 AS each.")] int apBoost = 0,
        [Description("Optional FAT spent for +1 AS each.")] int fatBoost = 0)
    {
        _ = (request.User ?? throw new McpException("The request isn't authenticated.")).GetAgentTableId();
        if (apBoost < 0 || fatBoost < 0)
            throw new McpException("A boost can't be negative.");
        var result = await rollCalls.AnswerAsync(callId, npcId, apBoost, fatBoost);
        if (result.Error != null)
            throw new McpException(result.Error);
        var answer = result.Answer!;
        var call = result.Call!;
        return answer.Roll is { } roll
            ? new RollCallAnswerOutcome(call.Subject.DisplayName, "Rolled", roll.Total, roll.SuccessValue,
                roll.Result?.Label, roll.Describe(), null)
            : new RollCallAnswerOutcome(call.Subject.DisplayName, answer.Status.ToString(), null, null, null, null,
                answer.Reason);
    }

    /// <summary>What an answer came to.</summary>
    /// <param name="What">The skill or attribute rolled.</param>
    /// <param name="Status">"Rolled", or "Skipped" (dead, passed out, left the table, or its skill needs concentration).</param>
    /// <param name="SuccessValue">Total − TV; null with no TV, or a hidden one.</param>
    /// <param name="Result">What the SV means on the skill's result table.</param>
    /// <param name="Roll">"AS 11 + 2 boost + 4dF+ (+1) = 14 vs TV 8 → SV +6 (Success)".</param>
    /// <param name="Reason">Why it was skipped.</param>
    public sealed record RollCallAnswerOutcome(string What, string Status, int? Total, int? SuccessValue,
        string? Result, string? Roll, string? Reason);
}
