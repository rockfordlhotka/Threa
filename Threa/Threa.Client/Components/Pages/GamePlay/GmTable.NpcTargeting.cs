using GameMechanics.Combat;
using GameMechanics.Messaging;
using Microsoft.Extensions.Logging;
using Threa.Services;

namespace Threa.Client.Components.Pages.GamePlay;

/// <summary>
/// The GM as defender: player attacks on the table's NPCs arrive here, and the GM defends in the
/// targeting modal (paying, refunding and applying the hit through <see cref="CombatService"/>).
/// </summary>
public partial class GmTable
{
    private List<TargetingRequestMessage> pendingNpcTargetingRequests = new();
    private TargetingInteraction? currentNpcTargetingInteraction;
    private bool showNpcTargetingModal;
    private GameMechanics.CharacterEdit? targetedNpc;

    // NPC defenses this page paid for, so each is refunded exactly once: when the lock-in is
    // edited, or the attacker calls the exchange off before it resolves
    private readonly HashSet<Guid> npcPaidHere = [];

    private void OnTargetingRequestReceived(object? sender, TargetingRequestMessage e)
    {
        if (_disposed || table == null || e.TableId != table.Id) return;

        // Only handle attacks targeting NPCs at this table
        var targetNpc = tableCharacters?.FirstOrDefault(c => c.CharacterId == e.DefenderId && c.IsNpc);
        if (targetNpc == null) return;

        _ = InvokeAsync(() =>
        {
            pendingNpcTargetingRequests.Add(e);
            StateHasChanged();
        });
    }

    private void OnTargetingUpdateReceived(object? sender, TargetingUpdateMessage e)
    {
        if (_disposed || table == null || e.TableId != table.Id) return;
        if (currentNpcTargetingInteraction == null || e.InteractionId != currentNpcTargetingInteraction.InteractionId) return;

        _ = InvokeAsync(() =>
        {
            var interaction = TargetingManager.GetInteraction(e.InteractionId);
            if (interaction != null)
                currentNpcTargetingInteraction = interaction;
            StateHasChanged();
        });
    }

    private void OnTargetingResultReceived(object? sender, TargetingResultMessage e)
    {
        if (_disposed || table == null || e.TableId != table.Id) return;

        _ = InvokeAsync(() =>
        {
            EndPendingRequest(e.InteractionId);
            StateHasChanged();
        });
    }

    private void OnTargetingCancelledReceived(object? sender, TargetingCancelledMessage e)
    {
        if (_disposed || table == null || e.TableId != table.Id) return;

        _ = InvokeAsync(async () =>
        {
            // The attacker called it off: give back what the NPC's defense was charged
            if (TargetingManager.GetInteraction(e.InteractionId) is { } cancelled)
                await RefundNpcDefenseAsync(cancelled);

            EndPendingRequest(e.InteractionId);
            StateHasChanged();
        });
    }

    /// <summary>
    /// An exchange resolved or was called off: the open modal shows its final state, and it leaves
    /// the incoming attacks.
    /// </summary>
    private void EndPendingRequest(Guid interactionId)
    {
        if (currentNpcTargetingInteraction != null && interactionId == currentNpcTargetingInteraction.InteractionId)
        {
            var interaction = TargetingManager.GetInteraction(interactionId);
            if (interaction != null)
                currentNpcTargetingInteraction = interaction;
        }
        pendingNpcTargetingRequests.RemoveAll(r => r.InteractionId == interactionId);
    }

    private async Task OpenNpcTargetingModal(TargetingRequestMessage request)
    {
        var interaction = TargetingManager.GetInteraction(request.InteractionId);
        if (interaction == null) return;

        try
        {
            // Comes with its weapon and shield, which the defense options read
            targetedNpc = await characterPortal.FetchAsync(request.DefenderId);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Loading an NPC for targeting failed at table {TableId}", TableId);
            targetedNpc = null;
        }

        currentNpcTargetingInteraction = interaction;
        showNpcTargetingModal = true;
        StateHasChanged();
    }

    private int GetNpcMaxAPBoost() =>
        targetedNpc == null ? 0 : Math.Max(0, targetedNpc.ActionPoints.Available - 1);

    private int GetNpcMaxFATBoost() =>
        targetedNpc == null ? 0 : Math.Max(0, targetedNpc.Fatigue.Value - 1);

    // Defense options shared with NPC agents (GameMechanics.Combat.DefenseOptions)
    private DefenseOptions? GetNpcDefenseOptions() =>
        targetedNpc == null ? null : DefenseOptions.For(targetedNpc);

    private async Task UpdateNpcAttackerData(TargetingAttackerData data)
    {
        if (currentNpcTargetingInteraction == null) return;
        await TargetingManager.UpdateAttackerDataAsync(currentNpcTargetingInteraction.InteractionId, data);
    }

    private async Task UpdateNpcDefenderData(TargetingDefenderData data)
    {
        if (currentNpcTargetingInteraction == null) return;
        await TargetingManager.UpdateDefenderDataAsync(currentNpcTargetingInteraction.InteractionId, data);
    }

    private async Task ToggleNpcAttackerConfirm(bool confirmed)
    {
        if (currentNpcTargetingInteraction == null) return;
        // The attacker is a player character — their costs are deducted on their own Play.razor client.
        // The GM only confirms on the attacker's behalf if needed; no local character to charge here.
        if (confirmed)
            await TargetingManager.ConfirmAttackerAsync(currentNpcTargetingInteraction.InteractionId);
        else
            await TargetingManager.UpdateAttackerDataAsync(currentNpcTargetingInteraction.InteractionId, currentNpcTargetingInteraction.AttackerData, false);
    }

    private async Task ToggleNpcDefenderConfirm(bool confirmed)
    {
        if (currentNpcTargetingInteraction == null || currentNpcTargetingInteraction.DefenderData == null) return;
        if (confirmed)
        {
            // Deduct defense costs from the NPC when the GM locks in their defense
            if (targetedNpc != null &&
                CombatService.DefenseRefusal(targetedNpc, currentNpcTargetingInteraction.DefenderData) is { } refusal)
            {
                errorMessage = refusal;
                await TargetingManager.UpdateDefenderDataAsync(currentNpcTargetingInteraction.InteractionId, currentNpcTargetingInteraction.DefenderData, false);
                return;
            }
            if (targetedNpc != null &&
                CombatService.PayDefenseCost(targetedNpc, currentNpcTargetingInteraction.DefenderData))
            {
                npcPaidHere.Add(currentNpcTargetingInteraction.InteractionId);
                // The saved copy replaces the kept one: the hit below is applied to it and saved again
                targetedNpc = await targetedNpc.SaveAsync();
            }
            // The NPC's current armor, shield and skills for damage resolution
            if (targetedNpc != null)
                await CombatService.AttachDefenderEquipmentAsync(targetedNpc, currentNpcTargetingInteraction.DefenderData);
            await TargetingManager.ConfirmDefenderAsync(currentNpcTargetingInteraction.InteractionId);
        }
        else
        {
            // Editing a locked-in defense gives back what locking it in charged
            await RefundNpcDefenseAsync(currentNpcTargetingInteraction);
            await TargetingManager.UpdateDefenderDataAsync(currentNpcTargetingInteraction.InteractionId, currentNpcTargetingInteraction.DefenderData, false);
        }
    }

    // Gives back what locking in the NPC's defense charged, and the parry mode it ended, on a
    // fresh copy of the NPC (the modal may be closed)
    private async Task RefundNpcDefenseAsync(TargetingInteraction interaction)
    {
        if (interaction.DefenderData == null || !npcPaidHere.Remove(interaction.InteractionId)) return;
        try
        {
            var npc = await characterPortal.FetchAsync(interaction.DefenderId);
            if (CombatService.RefundDefenseCost(npc, interaction.DefenderData))
            {
                npc = await npc.SaveAsync();
                if (targetedNpc?.Id == npc.Id)
                    targetedNpc = npc;
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Couldn't refund the defense of character {CharacterId}", interaction.DefenderId);
            errorMessage = UserErrors.Describe(ex);
        }
    }

    private Task CancelNpcTargeting()
    {
        // The GM is the defender — only the attacker can cancel, so just close the modal
        CloseNpcTargetingModal();
        return Task.CompletedTask;
    }

    private void CloseNpcTargetingModal()
    {
        showNpcTargetingModal = false;
        if (currentNpcTargetingInteraction != null)
            pendingNpcTargetingRequests.RemoveAll(r => r.InteractionId == currentNpcTargetingInteraction.InteractionId);
        currentNpcTargetingInteraction = null;
        targetedNpc = null;
    }

    private async Task AcceptNpcTargetingDamage()
    {
        if (currentNpcTargetingInteraction == null || targetedNpc == null) return;

        await TargetingManager.AcceptDamageAsync(currentNpcTargetingInteraction.InteractionId);

        // Damage goes into the pending pools; weapon/ammo on-hit effects apply to NPCs too
        var outcome = await CombatService.ApplyHitAsync(targetedNpc, currentNpcTargetingInteraction);
        if (outcome.ConcentrationNote != null)
        {
            AddLogEntry(outcome.ConcentrationNote, ActivityCategory.Combat);
            // A miss can still have broken (or tested) concentration
            if (!outcome.Applied)
            {
                targetedNpc = await targetedNpc.SaveAsync();
                StateHasChanged();
            }
        }
        if (outcome.Applied)
        {
            targetedNpc = await targetedNpc.SaveAsync();

            AddLogEntry(
                $"{currentNpcTargetingInteraction.DefenderName} took {outcome.FatigueDamage} FAT and {outcome.VitalityDamage} VIT damage" +
                (outcome.Wounds > 0 ? $" and {currentNpcTargetingInteraction.Resolution?.DescribeWounds()}" : "") +
                $" from {currentNpcTargetingInteraction.AttackerName}",
                ActivityCategory.Combat);
            if (outcome.DurabilityChanges.Count > 0)
                AddLogEntry($"{currentNpcTargetingInteraction.DefenderName}'s armor damaged: {string.Join(", ", outcome.DurabilityChanges)}", ActivityCategory.Combat);
            if (outcome.EffectsApplied.Count > 0)
                AddLogEntry($"On-hit effects applied to {currentNpcTargetingInteraction.DefenderName}: {string.Join(", ", outcome.EffectsApplied)}", ActivityCategory.Combat);
            if (outcome.Warning != null)
                AddLogEntry($"Warning: {outcome.Warning}", ActivityCategory.Combat);

            await RefreshCharacterListAsync();
            StateHasChanged();
        }
    }
}
