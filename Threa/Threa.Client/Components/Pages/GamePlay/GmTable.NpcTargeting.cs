using GameMechanics.Combat;
using GameMechanics.Messaging;
using Microsoft.Extensions.Logging;
using Threa.Services;

namespace Threa.Client.Components.Pages.GamePlay;

/// <summary>
/// The GM as defender: player attacks on the table's NPCs arrive here, and the GM defends in the
/// targeting modal. Paying, refunding and applying the hit to the NPC as stored are the exchange's
/// (<see cref="ExchangePayments"/>, through <see cref="TargetedExchange"/>).
/// </summary>
public partial class GmTable
{
    private List<TargetingRequestMessage> pendingNpcTargetingRequests = new();
    private TargetingInteraction? currentNpcTargetingInteraction;
    private bool showNpcTargetingModal;
    private GameMechanics.CharacterEdit? targetedNpc;

    // The exchanges this page locked an NPC's defense in, to unlock when the page goes away
    private readonly HashSet<Guid> npcLockIns = [];

    // Exchanges whose hit the GM acknowledged (Accept Damage), so a second click does nothing
    private readonly HashSet<Guid> npcHitsAcknowledged = [];

    /// <summary>This page's lock-in or edit of an NPC defense is running (its button waits).</summary>
    private bool IsNpcTargetingBusy => npcTargetingBusy;
    private bool npcTargetingBusy;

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

        _ = InvokeAsync(() =>
        {
            // The confirmed defense's payment was spent on the exchange
            EndPendingRequest(e.InteractionId);
            StateHasChanged();
        });
    }

    private void OnTargetingCancelledReceived(object? sender, TargetingCancelledMessage e)
    {
        if (_disposed || table == null || e.TableId != table.Id) return;

        _ = InvokeAsync(() =>
        {
            // The attacker called it off: the exchange gives back what the NPC's defense was
            // charged (its character update reloads the list)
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
        if (npcTargetingBusy) return;
        await TargetingManager.UpdateDefenderDataAsync(currentNpcTargetingInteraction.InteractionId, data);
    }

    /// <summary>
    /// The GM locks in (or unlocks) the player's attack for them (Rocky 2026-12-06): the exchange
    /// charges the player's character as stored, as for the player's own lock-in, and refunds it
    /// on an unlock or a cancel.
    /// </summary>
    private async Task ToggleNpcAttackerConfirm(bool confirmed)
    {
        var interaction = currentNpcTargetingInteraction;
        if (interaction == null || npcTargetingBusy) return;
        var id = interaction.InteractionId;
        await OneAtATimeAsync(async () =>
        {
            try
            {
                string? message = confirmed
                    ? (await Exchange.LockInAttackAsync(id)) is { Confirmed: false } refused ? refused.Message : null
                    : (await Exchange.UnlockAsync(id, ExchangeSide.Attacker)).Message;
                if (message != null)
                {
                    errorMessage = message;
                    owedRefundInteraction = message == ExchangePayments.RefundOwedMessage ? id : null;
                }
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Locking in the attack of character {CharacterId} failed at table {TableId}", interaction.AttackerId, TableId);
                errorMessage = UserErrors.Describe(ex);
            }
            RefreshNpcInteraction(id);
        });
    }

    private Task ToggleNpcDefenderConfirm(bool confirmed)
    {
        // The modal can be closed while this runs: work on the exchange it started with
        var interaction = currentNpcTargetingInteraction;
        if (interaction?.DefenderData is not { } defense || npcTargetingBusy) return Task.CompletedTask;
        return OneAtATimeAsync(() => confirmed ? LockInNpcDefenseAsync(interaction, defense) : EditNpcDefenseAsync(interaction));
    }

    // One lock-in or edit at a time from this page: a second click while one runs is ignored
    private async Task OneAtATimeAsync(Func<Task> step)
    {
        npcTargetingBusy = true;
        try
        {
            await step();
        }
        finally
        {
            npcTargetingBusy = false;
        }
    }

    /// <summary>
    /// The exchange pays for the NPC's defense on the NPC as stored now (round processing or an
    /// agent may have saved it since the modal opened), in one unit of work, attaches its current
    /// armor, shield and skills, and confirms that same defense (<see cref="ExchangePayments"/>).
    /// A second click while it runs waits for it and finds the defense locked in.
    /// </summary>
    private async Task LockInNpcDefenseAsync(TargetingInteraction interaction, TargetingDefenderData defense)
    {
        var id = interaction.InteractionId;
        LockInResult result;
        try
        {
            result = await Exchange.LockInDefenseAsync(id, defense);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Locking in the defense of character {CharacterId} failed at table {TableId}", interaction.DefenderId, TableId);
            errorMessage = UserErrors.Describe(ex);
            await ReloadTargetedNpcAsync(interaction.DefenderId);
            return;
        }
        // The NPC as stored now (its AP and FAT limit the boosts)
        await ReloadTargetedNpcAsync(interaction.DefenderId);
        if (result.Confirmed)
            npcLockIns.Add(id);
        else if (result.Message != null)
            errorMessage = result.Message;
        RefreshNpcInteraction(id);
    }

    /// <summary>
    /// Editing a locked-in defense: the exchange unconfirms it first, so it can't resolve on a
    /// refunded payment, then gives back what locking it in charged (now, or later if it can't be
    /// saved yet).
    /// </summary>
    private async Task EditNpcDefenseAsync(TargetingInteraction interaction)
    {
        var id = interaction.InteractionId;
        try
        {
            var result = await Exchange.UnlockAsync(id, ExchangeSide.Defender);
            if (result.Message != null)
            {
                errorMessage = result.Message;
                owedRefundInteraction = result.Message == ExchangePayments.RefundOwedMessage ? id : null;
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Unlocking the defense of character {CharacterId} failed at table {TableId}", interaction.DefenderId, TableId);
            errorMessage = UserErrors.Describe(ex);
        }
        await ReloadTargetedNpcAsync(interaction.DefenderId);
        RefreshNpcInteraction(id);
    }

    // The exchange whose refund the shown "refund will be retried" message is about
    private Guid? owedRefundInteraction;

    /// <summary>Takes the "refund will be retried" message down once its exchange owes nothing.</summary>
    private void ClearOwedRefundMessage(CharacterUpdateMessage e)
    {
        if (ExchangePayments.IsRefund(e) && errorMessage == ExchangePayments.RefundOwedMessage
            && e.InteractionId is { } id && id == owedRefundInteraction && Exchange.OwedCount(id) == 0)
        {
            errorMessage = null;
            owedRefundInteraction = null;
        }
    }

    private void RefreshNpcInteraction(Guid id)
    {
        if (currentNpcTargetingInteraction?.InteractionId == id && TargetingManager.GetInteraction(id) is { } now)
            currentNpcTargetingInteraction = now;
    }

    /// <summary>
    /// Best effort when the page goes away: the NPC defenses it locked in that are still open are
    /// unlocked (the exchange refunds them), so no NPC stays committed to a defense nobody can
    /// change. An exchange the attacker cancels after the page has gone is refunded by the
    /// exchange too.
    /// </summary>
    private async Task ReleaseNpcDefensesAsync()
    {
        foreach (var id in npcLockIns.ToList())
        {
            if (TargetingManager.GetInteraction(id) is not { DefenderConfirmed: true, State: not (TargetingState.Resolved or TargetingState.Cancelled) })
                continue;
            try
            {
                await Exchange.UnlockAsync(id, ExchangeSide.Defender);
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Unlocking an NPC defense on leaving table {TableId} failed", TableId);
            }
        }
        npcLockIns.Clear();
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
        if (!npcHitsAcknowledged.Add(id)) return;

        // Rocky 2026-12-06: the hit landed on the NPC when the exchange resolved (applied as stored,
        // and logged). Accepting acknowledges it: make sure it's applied (a failure can be tried
        // again), then tell the attacker
        try
        {
            var accepted = await Exchange.ApplyHitAsync(id);
            if (accepted.Status == ResultStatus.Unavailable)
            {
                // Not known any more (an app restart): nothing applied
                errorMessage = $"The hit on {interaction.DefenderName} wasn't applied: {AcceptedHit.UnavailableMessage}";
                npcHitsAcknowledged.Remove(id);
                StateHasChanged();
                return;
            }
            await ReloadTargetedNpcAsync(interaction.DefenderId);
        }
        catch (Exception ex)
        {
            // Offered again (before anything else here can fail)
            npcHitsAcknowledged.Remove(id);
            Logger.LogWarning(ex, "Applying a hit to character {CharacterId} failed at table {TableId}", interaction.DefenderId, TableId);
            errorMessage = $"The hit on {interaction.DefenderName} wasn't applied: {UserErrors.Describe(ex)}";
            // Rebuild the modal so Accept Damage is offered again
            npcTargetingModalVersion++;
            await ReloadTargetedNpcAsync(interaction.DefenderId);
            StateHasChanged();
            return;
        }

        try
        {
            await TargetingManager.AcceptDamageAsync(id);
        }
        catch (Exception ex)
        {
            // The hit is applied; only the attacker's notice failed: it can be tried again
            npcHitsAcknowledged.Remove(id);
            npcTargetingModalVersion++;
            Logger.LogWarning(ex, "Publishing the accepted hit on character {CharacterId} failed at table {TableId}", interaction.DefenderId, TableId);
            errorMessage = $"The hit on {interaction.DefenderName} was applied, but the attacker wasn't told: {UserErrors.Describe(ex)}";
        }

        await RefreshCharacterListAsync();
        StateHasChanged();
    }
}
