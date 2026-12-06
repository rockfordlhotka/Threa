using GameMechanics.Combat;
using GameMechanics.Messaging;
using Microsoft.Extensions.Logging;
using Threa.Services;

namespace Threa.Client.Components.Pages.GamePlay;

/// <summary>
/// The GM as defender: player attacks on the table's NPCs arrive here, and the GM defends in the
/// targeting modal (paying, refunding and applying the hit to the NPC as stored, through
/// <see cref="TargetedDefenseService"/>).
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
        // The modal can be closed while this runs: work on the exchange it started with
        var interaction = currentNpcTargetingInteraction;
        if (interaction?.DefenderData is not { } defense) return;
        if (confirmed)
        {
            // The NPC pays for the defense as stored now (round processing or an agent may have
            // saved it since the modal opened), in one unit of work, and its current armor,
            // shield and skills go to damage resolution
            DefenseLockIn lockIn;
            try
            {
                lockIn = await DefenseService.LockInAsync(interaction.DefenderId, defense);
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Locking in the defense of character {CharacterId} failed at table {TableId}", interaction.DefenderId, TableId);
                errorMessage = UserErrors.Describe(ex);
                await ReloadTargetedNpcAsync(interaction.DefenderId);
                await TargetingManager.UpdateDefenderDataAsync(interaction.InteractionId, defense, false);
                return;
            }
            KeepTargetedNpc(lockIn.Defender);
            if (lockIn.Refusal != null)
            {
                errorMessage = lockIn.Refusal;
                await TargetingManager.UpdateDefenderDataAsync(interaction.InteractionId, defense, false);
                return;
            }
            if (lockIn.Paid)
                npcPaidHere.Add(interaction.InteractionId);
            await TargetingManager.ConfirmDefenderAsync(interaction.InteractionId);
        }
        else
        {
            // Editing a locked-in defense gives back what locking it in charged
            await RefundNpcDefenseAsync(interaction);
            await TargetingManager.UpdateDefenderDataAsync(interaction.InteractionId, defense, false);
        }
    }

    // NPC defenses whose refund is being saved, so an edit and a cancel at once refund it once
    private readonly HashSet<Guid> npcRefunding = [];

    // Gives back what locking in the NPC's defense charged, and the parry mode it ended, on the
    // NPC as stored (the modal may be closed). It stays owed until the refund is saved.
    private async Task RefundNpcDefenseAsync(TargetingInteraction interaction)
    {
        if (interaction.DefenderData == null || !npcPaidHere.Contains(interaction.InteractionId)) return;
        if (!npcRefunding.Add(interaction.InteractionId)) return;
        try
        {
            var npc = await DefenseService.RefundAsync(interaction.DefenderId, interaction.DefenderData);
            npcPaidHere.Remove(interaction.InteractionId);
            KeepTargetedNpc(npc);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Couldn't refund the defense of character {CharacterId}", interaction.DefenderId);
            errorMessage = UserErrors.Describe(ex);
        }
        finally
        {
            npcRefunding.Remove(interaction.InteractionId);
        }
    }

    // The NPC as just saved replaces the modal's copy (its AP and FAT limit the boosts)
    private void KeepTargetedNpc(GameMechanics.CharacterEdit npc)
    {
        if (targetedNpc?.Id == npc.Id)
            targetedNpc = npc;
    }

    private async Task ReloadTargetedNpcAsync(int npcId)
    {
        if (targetedNpc?.Id != npcId) return;
        try
        {
            KeepTargetedNpc(await characterPortal.FetchAsync(npcId));
        }
        catch (Exception ex)
        {
            // Keep the old copy; the next lock-in works on the stored NPC anyway
            Logger.LogWarning(ex, "Reloading NPC {CharacterId} failed at table {TableId}", npcId, TableId);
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
        // The modal can be closed while this runs: work on the exchange it started with
        var interaction = currentNpcTargetingInteraction;
        if (interaction == null) return;

        await TargetingManager.AcceptDamageAsync(interaction.InteractionId);

        // Damage goes into the pending pools; weapon/ammo on-hit effects apply to NPCs too. Applied
        // to the NPC as stored now, in one unit of work
        HitOutcome outcome;
        try
        {
            var accepted = await DefenseService.ApplyHitAsync(interaction);
            KeepTargetedNpc(accepted.Defender);
            outcome = accepted.Outcome;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Applying a hit to character {CharacterId} failed at table {TableId}", interaction.DefenderId, TableId);
            errorMessage = $"The hit on {interaction.DefenderName} wasn't applied: {UserErrors.Describe(ex)}";
            await ReloadTargetedNpcAsync(interaction.DefenderId);
            StateHasChanged();
            return;
        }

        // A miss can still have broken (or tested) concentration
        if (outcome.ConcentrationNote != null)
            AddLogEntry(outcome.ConcentrationNote, ActivityCategory.Combat);
        if (outcome.Applied)
        {
            AddLogEntry(
                $"{interaction.DefenderName} took {outcome.FatigueDamage} FAT and {outcome.VitalityDamage} VIT damage" +
                (outcome.Wounds > 0 ? $" and {interaction.Resolution?.DescribeWounds()}" : "") +
                $" from {interaction.AttackerName}",
                ActivityCategory.Combat);
            if (outcome.DurabilityChanges.Count > 0)
                AddLogEntry($"{interaction.DefenderName}'s armor damaged: {string.Join(", ", outcome.DurabilityChanges)}", ActivityCategory.Combat);
            if (outcome.EffectsApplied.Count > 0)
                AddLogEntry($"On-hit effects applied to {interaction.DefenderName}: {string.Join(", ", outcome.EffectsApplied)}", ActivityCategory.Combat);
            if (outcome.Warning != null)
                AddLogEntry($"Warning: {outcome.Warning}", ActivityCategory.Combat);

            await RefreshCharacterListAsync();
        }
        StateHasChanged();
    }
}
