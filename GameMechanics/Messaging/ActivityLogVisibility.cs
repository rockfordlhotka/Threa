using System.Linq;

namespace GameMechanics.Messaging;

/// <summary>
/// Whom a line in the table's activity log is for (<see cref="ActivityLogMessage.GmOnly"/>). One rule: a line about
/// an NPC the players can't see (hidden by the GM, <see cref="GamePlay.NpcVisibilitySetter"/>: its
/// <see cref="CharacterEdit.VisibleToPlayers"/> is false, and a player's <c>SceneView</c> leaves its token out) is the
/// GM's only; anything else is the table's. Used by the time system's completed concentrations (a pre-use skill's
/// roll, a treatment) and an NPC agent's pre-use start; the other NPC log lines don't follow it yet.
/// </summary>
public static class ActivityLogVisibility
{
    /// <summary>An NPC the players can't see.</summary>
    public static bool HiddenFromPlayers(CharacterEdit character) => character.IsNpc && !character.VisibleToPlayers;

    /// <summary>A line about <paramref name="involved"/> is the GM's only when any of them is hidden from the players.</summary>
    public static bool GmOnly(params CharacterEdit?[] involved) =>
        involved.Any(c => c != null && HiddenFromPlayers(c));
}
