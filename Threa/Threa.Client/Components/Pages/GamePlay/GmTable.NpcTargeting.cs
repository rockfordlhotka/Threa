using GameMechanics.Combat;
using GameMechanics.Messaging;
using Microsoft.Extensions.Logging;
using Threa.Services;

namespace Threa.Client.Components.Pages.GamePlay;

/// <summary>
/// The GM as defender: player attacks on the table's NPCs arrive here, and the GM defends in the
/// targeting modal (paying, refunding and applying the hit to the NPC as stored, through
/// <see cref="TargetedDefenseService"/>; what was paid and is owed back is kept in a
/// <see cref="DefenseLockInLedger"/>).
/// </summary>
public partial class GmTable
{
    private List<TargetingRequestMessage> pendingNpcTargetingRequests = new();
    private TargetingInteraction? currentNpcTargetingInteraction;
    private bool showNpcTargetingModal;
    private GameMechanics.CharacterEdit? targetedNpc;

    // The NPC defenses this page paid for, each refunded once: when the lock-in is edited, or the
    // attacker calls the exchange off before it resolves. One lock-in or edit at a time per exchange
    private readonly DefenseLockInLedger npcDefenses = new();

    // Exchanges whose hit was applied, so Accept Damage applies it once
    private readonly HashSet<Guid> npcHitsApplied = [];
    private readonly HashSet<Guid> npcHitsApplying = [];

    // Changed when applying a hit fails, so the targeting modal is rebuilt with Accept Damage offered again
    private int npcTargetingModalVersion;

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

        _ = InvokeAsync(async () =>
        {
            // The confirmed defense's payment was spent on the exchange; an earlier one whose
            // refund failed is still owed
            npcDefenses.Resolved(e.InteractionId);
            await RefundOwedNpcDefensesAsync(e.InteractionId);
            EndPendingRequest(e.InteractionId);
            StateHasChanged();
        });
    }

    private void OnTargetingCancelledReceived(object? sender, TargetingCancelledMessage e)
    {
        if (_disposed || table == null || e.TableId != table.Id) return;

        _ = InvokeAsync(async () =>
        {
            // The attacker called it off: give back what the NPC's defense was charged (a lock-in
            // still being saved refunds itself when it finds the exchange called off)
            npcDefenses.Cancelled(e.InteractionId);
            await RefundOwedNpcDefensesAsync(e.InteractionId);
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
        // A lock-in or edit being saved confirms the defense it started with: no changes meanwhile
        if (npcDefenses.IsBusy(currentNpcTargetingInteraction.InteractionId)) return;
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

    private Task ToggleNpcDefenderConfirm(bool confirmed)
    {
        // The modal can be closed while this runs: work on the exchange it started with
        var interaction = currentNpcTargetingInteraction;
        if (interaction?.DefenderData is not { } defense) return Task.CompletedTask;
        return confirmed ? LockInNpcDefenseAsync(interaction, defense) : EditNpcDefenseAsync(interaction, defense);
    }

    /// <summary>
    /// The NPC pays for the defense as stored now (round processing or an agent may have saved it
    /// since the modal opened), in one unit of work, and its current armor, shield and skills go
    /// to damage resolution. Then that same defense is confirmed.
    /// </summary>
    private async Task LockInNpcDefenseAsync(TargetingInteraction interaction, TargetingDefenderData defense)
    {
        var id = interaction.InteractionId;
        // A second click (while this one is saved, or once it confirmed), or an exchange that has
        // ended, does nothing
        if (interaction.DefenderConfirmed || interaction.State is TargetingState.Resolved or TargetingState.Cancelled
            || !npcDefenses.TryBeginLockIn(id))
            return;
        // Refunds still owed for exchanges that have ended get another try
        await RetryOwedNpcDefensesAsync();

        DefenseLockIn lockIn;
        try
        {
            lockIn = await DefenseService.LockInAsync(interaction.DefenderId, defense);
        }
        catch (Exception ex)
        {
            npcDefenses.AbortLockIn(id);
            Logger.LogWarning(ex, "Locking in the defense of character {CharacterId} failed at table {TableId}", interaction.DefenderId, TableId);
            errorMessage = UserErrors.Describe(ex);
            await ReloadTargetedNpcAsync(interaction.DefenderId);
            await UnconfirmQuietlyAsync(interaction, defense);
            return;
        }
        KeepTargetedNpc(lockIn.Defender);
        if (lockIn.Refusal != null)
        {
            npcDefenses.AbortLockIn(id);
            errorMessage = lockIn.Refusal;
            await UnconfirmQuietlyAsync(interaction, defense);
            return;
        }

        if (!npcDefenses.EndLockIn(id, interaction.DefenderId, lockIn.Paid ? defense : null))
        {
            // Called off while the payment was being saved: give it back now
            await RefundOwedNpcDefensesAsync(id);
            return;
        }
        // Confirm the defense that was paid for and given the NPC's equipment (not whatever the
        // exchange carries now)
        try
        {
            await TargetingManager.UpdateDefenderDataAsync(id, defense, isConfirmed: true);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Confirming the defense of character {CharacterId} failed at table {TableId}", interaction.DefenderId, TableId);
            errorMessage = UserErrors.Describe(ex);
        }
        var now = TargetingManager.GetInteraction(id) ?? interaction;
        if (now.State == TargetingState.Cancelled)
        {
            // Called off before the confirmation landed (its message may not have arrived yet)
            npcDefenses.Cancelled(id);
            await RefundOwedNpcDefensesAsync(id);
        }
        else if (now.State != TargetingState.Resolved && !now.DefenderConfirmed && npcDefenses.TryBeginEdit(id))
        {
            // The confirmation didn't take: the payment is owed back
            npcDefenses.EndEdit(id, unconfirmed: true);
            await RefundOwedNpcDefensesAsync(id);
        }
    }

    // Takes a refused or failed lock-in's defense back to unconfirmed (a failure here only logs)
    private async Task UnconfirmQuietlyAsync(TargetingInteraction interaction, TargetingDefenderData defense)
    {
        try
        {
            await TargetingManager.UpdateDefenderDataAsync(interaction.InteractionId, defense, false);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Unconfirming the defense of character {CharacterId} failed at table {TableId}", interaction.DefenderId, TableId);
        }
    }

    /// <summary>
    /// Editing a locked-in defense: it's unconfirmed first, so it can't resolve on a refunded
    /// payment, then what locking it in charged is given back. A failed refund stays owed (and is
    /// tried again on the next edit, the cancel or the result).
    /// </summary>
    private async Task EditNpcDefenseAsync(TargetingInteraction interaction, TargetingDefenderData defense)
    {
        var id = interaction.InteractionId;
        if (!npcDefenses.TryBeginEdit(id)) return;
        try
        {
            await TargetingManager.UpdateDefenderDataAsync(id, defense, false);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Unlocking the defense of character {CharacterId} failed at table {TableId}", interaction.DefenderId, TableId);
            errorMessage = UserErrors.Describe(ex);
        }
        finally
        {
            // Owed when the defense is no longer confirmed (unless a resolution that got in first spent it)
            var now = TargetingManager.GetInteraction(id) ?? interaction;
            npcDefenses.EndEdit(id, unconfirmed: now.State != TargetingState.Resolved
                && (now.State == TargetingState.Cancelled || !now.DefenderConfirmed));
        }
        await RefundOwedNpcDefensesAsync(id);
    }

    // How often, and how far apart, a refund for an exchange that has ended is tried again at once
    // (no edit, cancel or result will come for it to retry on)
    private const int EndedRefundRetries = 2;
    private static readonly TimeSpan EndedRefundRetryDelay = TimeSpan.FromSeconds(2);

    // Gives back each payment the exchange owes, and the parry mode it ended, on the NPC as
    // stored (the modal may be closed). A payment stays owed until its refund is saved; for an
    // exchange that has ended, a failed refund is tried again at once (a few times), and later on
    // the page's next lock-in or table update (RetryOwedNpcDefensesAsync).
    private async Task RefundOwedNpcDefensesAsync(Guid interactionId, bool retryNow = true)
    {
        for (int attempt = 0; ; attempt++)
        {
            Exception? failure = null;
            int? defenderId = null;
            foreach (var payment in npcDefenses.TakeOwed(interactionId))
            {
                try
                {
                    KeepTargetedNpc(await DefenseService.RefundAsync(payment.DefenderId, payment.Cost));
                    npcDefenses.RefundSaved(interactionId, payment);
                }
                catch (Exception ex)
                {
                    npcDefenses.RefundFailed(interactionId, payment);
                    Logger.LogWarning(ex, "Couldn't refund the defense of character {CharacterId} (attempt {Attempt})", payment.DefenderId, attempt + 1);
                    failure = ex;
                    defenderId = payment.DefenderId;
                }
            }
            if (failure == null)
            {
                // The message about an owed refund goes once nothing is owed any more
                if (owedRefundMessage != null && errorMessage == owedRefundMessage && npcDefenses.ExchangesOwing().Count == 0)
                    errorMessage = owedRefundMessage = null;
                return;
            }

            bool ended = npcDefenses.IsEnded(interactionId);
            if (retryNow && ended && attempt < EndedRefundRetries && !_disposed)
            {
                await Task.Delay(EndedRefundRetryDelay);
                continue;
            }
            errorMessage = owedRefundMessage = $"The defense's cost wasn't given back: {UserErrors.Describe(failure)}" +
                " It will be tried again later.";
            Logger.LogWarning("A defense refund for character {CharacterId} is still owed at table {TableId}", defenderId, TableId);
            return;
        }
    }

    // The error shown for a refund still owed (cleared once it's given back)
    private string? owedRefundMessage;

    // Tries again the refunds still owed (exchanges that ended while a refund failed). Cheap when
    // nothing is owed; called on the page's lock-ins and table updates
    private async Task RetryOwedNpcDefensesAsync()
    {
        foreach (var id in npcDefenses.ExchangesOwing())
            await RefundOwedNpcDefensesAsync(id, retryNow: false);
    }

    /// <summary>
    /// Best effort when the page goes away (the ledger is the page's): each open exchange whose
    /// paid defense is confirmed is unconfirmed and refunded, and the refunds still owed are tried
    /// again. An exchange the attacker cancels after the page has gone isn't seen here.
    /// </summary>
    private async Task ReleaseNpcDefensesAsync()
    {
        foreach (var id in npcDefenses.OpenPaidExchanges())
        {
            var interaction = TargetingManager.GetInteraction(id);
            if (interaction?.DefenderData is not { } defense || !npcDefenses.TryBeginEdit(id)) continue;
            try
            {
                await TargetingManager.UpdateDefenderDataAsync(id, defense, false);
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Unconfirming an NPC defense on leaving table {TableId} failed", TableId);
            }
            finally
            {
                var now = TargetingManager.GetInteraction(id) ?? interaction;
                npcDefenses.EndEdit(id, unconfirmed: now.State != TargetingState.Resolved
                    && (now.State == TargetingState.Cancelled || !now.DefenderConfirmed));
            }
        }
        foreach (var id in npcDefenses.ExchangesOwing())
            await RefundOwedNpcDefensesAsync(id, retryNow: false);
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
        var id = interaction.InteractionId;
        if (npcHitsApplied.Contains(id) || !npcHitsApplying.Add(id)) return;

        // Damage goes into the pending pools; weapon/ammo on-hit effects apply to NPCs too. Applied
        // to the NPC as stored now, in one unit of work, before the attacker is told it was accepted
        HitOutcome outcome;
        try
        {
            var accepted = await DefenseService.ApplyHitAsync(interaction);
            npcHitsApplied.Add(id);
            KeepTargetedNpc(accepted.Defender);
            outcome = accepted.Outcome;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Applying a hit to character {CharacterId} failed at table {TableId}", interaction.DefenderId, TableId);
            errorMessage = $"The hit on {interaction.DefenderName} wasn't applied: {UserErrors.Describe(ex)}";
            await ReloadTargetedNpcAsync(interaction.DefenderId);
            // Rebuild the modal so Accept Damage is offered again
            npcTargetingModalVersion++;
            StateHasChanged();
            return;
        }
        finally
        {
            npcHitsApplying.Remove(id);
        }

        try
        {
            await TargetingManager.AcceptDamageAsync(id);
        }
        catch (Exception ex)
        {
            // The hit is applied; only the attacker's notice failed
            Logger.LogWarning(ex, "Publishing the accepted hit on character {CharacterId} failed at table {TableId}", interaction.DefenderId, TableId);
            errorMessage = $"The hit on {interaction.DefenderName} was applied, but the attacker wasn't told: {UserErrors.Describe(ex)}";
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
