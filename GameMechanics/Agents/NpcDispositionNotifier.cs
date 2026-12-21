using System;

namespace GameMechanics.Agents;

/// <summary>
/// Wakes the NPC agent watcher when a table's NPC disposition changes (design/NPC_DISPOSITION.md):
/// <see cref="GamePlay.NpcDispositionService"/> raises it after a change (the GM's command or an
/// approved agent proposal), and <see cref="NpcTurnWatcher"/> listens so a switch wakes a waiting
/// <c>wait_for_npc_turn</c> at once. In memory (a singleton), like <see cref="NpcProposalQueue"/>.
/// </summary>
public class NpcDispositionNotifier
{
    /// <summary>Raised with the table id whenever an NPC's disposition changes there.</summary>
    public event Action<Guid>? Changed;

    /// <summary>Tells the listeners a table's NPC disposition changed.</summary>
    public void Notify(Guid tableId) => Changed?.Invoke(tableId);
}
