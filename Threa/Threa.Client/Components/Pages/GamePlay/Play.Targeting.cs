using GameMechanics.Combat;
using GameMechanics.Messaging;
using Threa.Client.Components.Pages.GamePlay.Targeting;

namespace Threa.Client.Components.Pages.GamePlay;

/// <summary>
/// Targeted exchanges on the Play page: the targeting messages, the targeting modal's actions and
/// the targets the Actions tab offers. What the sides pay and get back is the exchange's
/// (<see cref="ExchangePayments"/>, through <see cref="TargetedExchange"/>): the page asks it to
/// lock in, unlock, cancel and apply the result, then reloads the character.
/// </summary>
public partial class Play
{
    // Targeting state
    private List<TargetingRequestMessage> pendingTargetingRequests = new();
    private TargetingInteraction? currentTargetingInteraction;
    private bool showTargetingModal;
    private bool isTargetingAttacker;
    private List<MeleeWeaponInfo>? targetingAttackerWeapons;

    /// <summary>This page's lock-in or edit is being saved (its button is disabled).</summary>
    private bool IsTargetingBusy => targetingBusy;
    private bool targetingBusy;

    // ================================
    // Targeting Event Handlers
    // ================================

    private void OnTargetingRequestReceived(object? sender, TargetingRequestMessage e)
    {
        // Ignore if not our table or disposed
        if (_disposed || table == null || e.TableId != table.Id) return;
        if (character == null) return;

        // Check if we are the defender
        if (e.DefenderId == character.Id)
        {
            _ = InvokeAsync(() =>
            {
                pendingTargetingRequests.Add(e);
                StateHasChanged();
            });
        }
        // Check if we are the attacker and opened targeting
        else if (e.AttackerId == character.Id)
        {
            _ = InvokeAsync(() =>
            {
                currentTargetingInteraction = TargetingManager.GetInteraction(e.InteractionId);
                if (currentTargetingInteraction != null)
                {
                    showTargetingModal = true;
                    isTargetingAttacker = true;
                    StateHasChanged();
                }
            });
        }
    }

    private void OnTargetingResponseReceived(object? sender, TargetingResponseMessage e)
    {
        // Ignore if not our table or disposed
        if (_disposed || table == null || e.TableId != table.Id) return;
        if (currentTargetingInteraction == null || e.InteractionId != currentTargetingInteraction.InteractionId) return;

        _ = InvokeAsync(() =>
        {
            // Update local interaction state if needed
            RefreshCurrentInteraction(e.InteractionId);
            StateHasChanged();
        });
    }

    private void OnTargetingUpdateReceived(object? sender, TargetingUpdateMessage e)
    {
        // Ignore if not our table or disposed
        if (_disposed || table == null || e.TableId != table.Id) return;
        if (currentTargetingInteraction == null || e.InteractionId != currentTargetingInteraction.InteractionId) return;

        _ = InvokeAsync(() =>
        {
            // Refresh interaction from manager
            RefreshCurrentInteraction(e.InteractionId);
            StateHasChanged();
        });
    }

    private void OnTargetingResultReceived(object? sender, TargetingResultMessage e)
    {
        // Ignore if not our table or disposed
        if (_disposed || table == null || e.TableId != table.Id) return;

        _ = InvokeAsync(async () =>
        {
            // If we have this interaction open, update it
            if (currentTargetingInteraction != null && e.InteractionId == currentTargetingInteraction.InteractionId)
            {
                RefreshCurrentInteraction(e.InteractionId);

                // Attacker's side of the result. It is re-published with DamageAccepted=true
                // later; apply it once.
                if (isTargetingAttacker && !e.DamageAccepted && currentTargetingInteraction?.Resolution != null)
                {
                    // Ammo used by a ranged attack, a poor Physicality check's AV penalty (melee),
                    // concentration: applied once to our character as stored, then reloaded
                    var resolved = currentTargetingInteraction;
                    AttackerAftermath? done = null;
                    await ((Threa.Services.ICharacterOwner)this).ChangeAndReloadAsync(async () =>
                        done = await Exchange.ApplyAttackerAftermathAsync(resolved.InteractionId));

                    // Refresh the cached ammo counts
                    if (done is { AmmoConsumed: > 0 } && tabCombatRef != null && resolved.Resolution is { } res)
                        await tabCombatRef.HandleTargetedRangedAmmoUpdateAsync(res.WeaponItemId, res.AmmoRemaining);

                    if (character != null && done?.Outcome is { } aftermath)
                    {
                        if (aftermath.PhysicalityPenaltyDescription != null)
                            AddLogEntry($"Physicality check: {aftermath.PhysicalityPenaltyDescription}", ActivityCategory.Combat);
                        if (aftermath.ConcentrationNote != null)
                            AddLogEntry(aftermath.ConcentrationNote, ActivityCategory.Combat);
                        if (aftermath.TreatmentNote != null)
                            AddLogEntry(aftermath.TreatmentNote, ActivityCategory.Health);
                        if (aftermath.EffectsApplied.Count > 0)
                            AddLogEntry($"{character.Name} gains {string.Join(", ", aftermath.EffectsApplied)} from the hit.", ActivityCategory.Effect);
                    }
                }
            }

            // Remove from pending requests if we're the defender
            pendingTargetingRequests.RemoveAll(r => r.InteractionId == e.InteractionId);

            StateHasChanged();
        });
    }

    private void OnTargetingCancelledReceived(object? sender, TargetingCancelledMessage e)
    {
        // Ignore if not our table or disposed
        if (_disposed || table == null || e.TableId != table.Id) return;

        _ = InvokeAsync(() =>
        {
            // Called off before it resolved: the exchange gives back what our side paid, and its
            // character update message reloads the character

            // Close modal if we have this interaction open
            if (currentTargetingInteraction != null && e.InteractionId == currentTargetingInteraction.InteractionId)
            {
                RefreshCurrentInteraction(e.InteractionId);
            }

            // Remove from pending requests
            pendingTargetingRequests.RemoveAll(r => r.InteractionId == e.InteractionId);

            StateHasChanged();
        });
    }

    /// <summary>Takes the manager's current state of an interaction, if it still has it.</summary>
    private void RefreshCurrentInteraction(Guid interactionId)
    {
        var interaction = TargetingManager.GetInteraction(interactionId);
        if (interaction != null)
        {
            currentTargetingInteraction = interaction;
        }
    }

    // ================================
    // Targeting UI Methods
    // ================================

    private void OpenTargetingModal()
    {
        if (character == null) return;

        // Open the first pending request
        var request = pendingTargetingRequests.FirstOrDefault();
        if (request != null)
        {
            ViewTargetingRequest(request);
        }
    }

    private void ViewTargetingRequest(TargetingRequestMessage request)
    {
        var interaction = TargetingManager.GetInteraction(request.InteractionId);
        if (interaction != null)
        {
            currentTargetingInteraction = interaction;
            showTargetingModal = true;
            isTargetingAttacker = false;
            StateHasChanged();
        }
    }

    private async Task UpdateTargetingAttackerData(TargetingAttackerData data)
    {
        if (currentTargetingInteraction == null) return;
        await TargetingManager.UpdateAttackerDataAsync(currentTargetingInteraction.InteractionId, data);
    }

    private async Task UpdateTargetingDefenderData(TargetingDefenderData data)
    {
        if (currentTargetingInteraction == null) return;
        await TargetingManager.UpdateDefenderDataAsync(currentTargetingInteraction.InteractionId, data);
    }

    private async Task ToggleTargetingAttackerConfirm(bool confirmed)
    {
        if (currentTargetingInteraction == null) return;
        var id = currentTargetingInteraction.InteractionId;
        if (confirmed)
            // The exchange pays on the character as stored and confirms only once that is saved
            await RunExchangeStepAsync(() => Exchange.LockInAttackAsync(id));
        else
            // Editing a locked-in attack unlocks it, then the exchange gives back what it charged
            await RunExchangeStepAsync(() => Exchange.UnlockAsync(id, ExchangeSide.Attacker));
    }

    private async Task ToggleTargetingDefenderConfirm(bool confirmed)
    {
        if (currentTargetingInteraction?.DefenderData == null) return;
        var id = currentTargetingInteraction.InteractionId;
        if (confirmed)
            // Paid (an active defense; a free one costs nothing) on the character as stored, with
            // its current armor, shield and skills attached for damage resolution
            await RunExchangeStepAsync(() => Exchange.LockInDefenseAsync(id));
        else
            await RunExchangeStepAsync(() => Exchange.UnlockAsync(id, ExchangeSide.Defender));
    }

    /// <summary>
    /// Runs a lock-in or unlock on the exchange (which pays or refunds the character as stored,
    /// <see cref="ExchangePayments"/>), then reloads the character, inside the save gate so no save
    /// of an older copy can land after it. A refusal or a refund still owed is shown.
    /// </summary>
    private async Task RunExchangeStepAsync(Func<Task<LockInResult>> step)
    {
        // One at a time from this page: a second click while one runs is ignored
        if (targetingBusy) return;
        targetingBusy = true;
        try
        {
            LockInResult? result = null;
            await ((Threa.Services.ICharacterOwner)this).ChangeAndReloadAsync(async () => result = await step());
            if (result is { Confirmed: false, Message: { } message })
                errorMessage = message;
        }
        finally
        {
            targetingBusy = false;
        }
        RefreshOpenInteraction();
    }

    private async Task RunExchangeStepAsync(Func<Task<ExchangeStepResult>> step)
    {
        if (targetingBusy) return;
        targetingBusy = true;
        try
        {
            var id = currentTargetingInteraction?.InteractionId;
            ExchangeStepResult? result = null;
            await ((Threa.Services.ICharacterOwner)this).ChangeAndReloadAsync(async () => result = await step());
            if (result?.Message is { } message)
                ShowExchangeMessage(message, id);
        }
        finally
        {
            targetingBusy = false;
        }
        RefreshOpenInteraction();
    }

    // The exchange whose refund the shown "refund will be retried" message is about: the message
    // goes once that exchange owes nothing (its refund's character update)
    private Guid? owedRefundInteraction;

    private void ShowExchangeMessage(string message, Guid? interactionId)
    {
        errorMessage = message;
        owedRefundInteraction = message == ExchangePayments.RefundOwedMessage ? interactionId : null;
    }

    /// <summary>Takes the "refund will be retried" message down once its exchange owes nothing.</summary>
    private void ClearOwedRefundMessage(GameMechanics.Messaging.CharacterUpdateMessage e)
    {
        if (ExchangePayments.IsRefund(e) && errorMessage == ExchangePayments.RefundOwedMessage
            && e.InteractionId is { } id && id == owedRefundInteraction && Exchange.OwedCount(id) == 0)
        {
            errorMessage = null;
            owedRefundInteraction = null;
        }
    }

    private void RefreshOpenInteraction()
    {
        if (currentTargetingInteraction != null)
            RefreshCurrentInteraction(currentTargetingInteraction.InteractionId);
    }

    private async Task CancelTargeting()
    {
        if (currentTargetingInteraction == null) return;
        var id = currentTargetingInteraction.InteractionId;

        // Called off; the exchange gives back what locking in charged (and the parry mode it
        // ended), now or, if it can't be saved yet, later. If it resolved first, the attack stands:
        // show the result
        ExchangeStepResult? result = null;
        await ((Threa.Services.ICharacterOwner)this).ChangeAndReloadAsync(async () =>
            result = await Exchange.CancelAsync(id, "Cancelled by attacker"));
        if (result is not { Done: true })
        {
            RefreshCurrentInteraction(id);
            return;
        }
        if (result.Message != null)
            ShowExchangeMessage(result.Message, id);
        showTargetingModal = false;
        currentTargetingInteraction = null;
    }

    /// <summary>
    /// The page is going away (the back button or a link: enhanced navigation leaves the page)
    /// with our own attack not yet resolved: call it off, so its defender isn't left waiting on
    /// an attack nobody can finish. The exchange gives back what locking it in charged, with or
    /// without this page (also when the whole circuit is closing). Doesn't throw.
    /// </summary>
    private async Task CallOffOwnAttackOnLeaveAsync()
    {
        if (!isTargetingAttacker || currentTargetingInteraction is not { } interaction ||
            interaction.State is TargetingState.Resolved or TargetingState.Cancelled)
            return;
        try
        {
            await Exchange.CancelAsync(interaction.InteractionId, $"{interaction.AttackerName} left the attack");
        }
        catch
        {
            // The circuit is closing: nothing to show the error on (a refund that failed stays
            // owed with the exchange, which retries it)
        }
    }

    private void CloseTargetingModal()
    {
        showTargetingModal = false;
        // Remove from pending if it's resolved
        if (currentTargetingInteraction != null)
        {
            pendingTargetingRequests.RemoveAll(r => r.InteractionId == currentTargetingInteraction.InteractionId);
        }
        currentTargetingInteraction = null;
    }

    private async Task AcceptTargetingDamage()
    {
        if (currentTargetingInteraction == null) return;
        var interaction = currentTargetingInteraction;

        // Damage (pending pools) and on-hit effects, applied once to our character as stored, if
        // we're the defender; then the attacker is told
        AcceptedHit? hit = null;
        if (!isTargetingAttacker && character != null)
        {
            if (!await ((Threa.Services.ICharacterOwner)this).ChangeAndReloadAsync(async () =>
                    hit = await Exchange.ApplyHitAsync(interaction.InteractionId)))
            {
                StateHasChanged();
                return;
            }
        }
        await TargetingManager.AcceptDamageAsync(interaction.InteractionId);

        if (hit?.Status == ResultStatus.Unavailable)
            errorMessage = AcceptedHit.UnavailableMessage;
        if (hit?.Outcome is { } outcome)
        {
            // A miss can still have broken (or tested) concentration
            if (outcome.ConcentrationNote != null)
                AddLogEntry(outcome.ConcentrationNote, ActivityCategory.Combat);
            if (outcome.Applied)
            {
                AddLogEntry($"Took {outcome.FatigueDamage} FAT and {outcome.VitalityDamage} VIT damage" +
                    (outcome.Wounds > 0 ? $" and {interaction.Resolution?.DescribeWounds()}" : "") +
                    $" from {interaction.AttackerName}", ActivityCategory.Combat);
                if (outcome.DurabilityChanges.Count > 0)
                    AddLogEntry($"Armor damaged: {string.Join(", ", outcome.DurabilityChanges)}", ActivityCategory.Combat);
                if (outcome.EffectsApplied.Count > 0)
                    AddLogEntry($"On-hit effects applied: {string.Join(", ", outcome.EffectsApplied)}", ActivityCategory.Combat);
                if (outcome.Warning != null)
                    AddLogEntry($"Warning: {outcome.Warning}", ActivityCategory.Combat);
            }
        }

        StateHasChanged();
    }

    // ================================
    // Targeting Helper Methods
    // ================================

    private int GetTargetingMaxAPBoost()
    {
        if (character == null) return 0;
        // Reserve 1 AP for the action cost
        return Math.Max(0, character.ActionPoints.Available - 1);
    }

    private int GetTargetingMaxFATBoost()
    {
        if (character == null) return 0;
        // Reserve 1 FAT for the action cost
        return Math.Max(0, character.Fatigue.Value - 1);
    }

    // Defense options shared with NPC agents (GameMechanics.Combat.DefenseOptions)
    private DefenseOptions? GetDefenderDefenseOptions() =>
        character == null ? null : DefenseOptions.For(character);

    /// <summary>
    /// Handles the targeting initiation callback from TabCombat.
    /// </summary>
    private async Task HandleInitiateTargeting((TargetingActionType ActionType, int TargetId, string TargetName, TargetingAttackerData AttackerData, List<MeleeWeaponInfo>? AvailableWeapons) args)
    {
        targetingAttackerWeapons = args.AvailableWeapons;
        await InitiateTargeting(args.ActionType, args.TargetId, args.TargetName, args.AttackerData);
    }

    /// <summary>
    /// Initiates targeting from TabCombat. Called when player selects a target for attack.
    /// </summary>
    public async Task InitiateTargeting(TargetingActionType actionType, int targetCharacterId, string targetCharacterName, TargetingAttackerData attackerData)
    {
        if (character == null || table == null) return;

        var (interaction, queuePosition) = await TargetingManager.StartInteractionAsync(
            table.Id,
            character.Id,
            character.Name,
            targetCharacterId,
            targetCharacterName,
            attackerData);

        currentTargetingInteraction = interaction;
        showTargetingModal = true;
        isTargetingAttacker = true;

        if (queuePosition > 0)
        {
            AddLogEntry($"Attack queued. {targetCharacterName} has {queuePosition} other incoming attacks.", ActivityCategory.Combat);
        }

        StateHasChanged();
    }

    /// <summary>
    /// Gets available targets at the current table (excluding self).
    /// Filters out hidden NPCs (only visible NPCs appear as targets).
    /// </summary>
    public List<TargetSelectionModal.TargetInfo> GetAvailableTargets()
    {
        if (table == null || character == null)
            return new List<TargetSelectionModal.TargetInfo>();

        return tableCharacters
            .Where(c => c.CharacterId != character.Id)
            .Where(c => !c.IsNpc || c.VisibleToPlayers) // PCs always visible, NPCs only if revealed
            .Select(c => new TargetSelectionModal.TargetInfo
            {
                CharacterId = c.CharacterId,
                CharacterName = c.CharacterName,
                PlayerName = c.IsNpc ? null : "Player",
                IsNPC = c.IsNpc,
                Disposition = c.Disposition
            })
            .ToList();
    }
}
