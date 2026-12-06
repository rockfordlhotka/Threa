using GameMechanics.Combat;
using GameMechanics.Messaging;
using Threa.Client.Components.Pages.GamePlay.Targeting;

namespace Threa.Client.Components.Pages.GamePlay;

/// <summary>
/// Targeted exchanges on the Play page: the targeting messages, the targeting modal's actions
/// (lock-in pays and its edit refunds, accepting damage) and the targets the Actions tab offers.
/// </summary>
public partial class Play
{
    // Targeting state
    private List<TargetingRequestMessage> pendingTargetingRequests = new();
    private TargetingInteraction? currentTargetingInteraction;
    private bool showTargetingModal;
    private bool isTargetingAttacker;
    private List<MeleeWeaponInfo>? targetingAttackerWeapons;

    // Exchanges this page paid its side of, so it refunds each exactly once: when the lock-in
    // is edited, or the exchange is called off (here or by the other side) before it resolves
    private readonly HashSet<Guid> paidHere = [];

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
                    // Record ammo used by a ranged attack, then refresh the cached counts
                    if (await CombatService.ConsumeAmmoAsync(currentTargetingInteraction) > 0 && tabCombatRef != null)
                    {
                        var res = currentTargetingInteraction.Resolution;
                        await tabCombatRef.HandleTargetedRangedAmmoUpdateAsync(res.WeaponItemId, res.AmmoRemaining);
                    }

                    // AV penalty from a poor Physicality check (melee)
                    if (character != null)
                    {
                        var aftermath = CombatService.ApplyAttackerAftermath(character, currentTargetingInteraction);
                        if (aftermath.Changed)
                            await SaveCharacterAsync();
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

        _ = InvokeAsync(async () =>
        {
            // Called off before it resolved: give back what we paid for our side
            if (TargetingManager.GetInteraction(e.InteractionId) is { } cancelled)
                await RefundCancelledAsync(cancelled);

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
        if (confirmed)
        {
            // A ranged attack fires only with the rounds it needs loaded
            if (!currentTargetingInteraction.AttackerData.HasEnoughAmmo)
            {
                errorMessage = $"Not enough ammo loaded for this attack ({currentTargetingInteraction.AttackerData.RoundsNeeded} rounds needed, {currentTargetingInteraction.AttackerData.CurrentLoadedAmmo} loaded).";
                await TargetingManager.UpdateAttackerDataAsync(currentTargetingInteraction.InteractionId, currentTargetingInteraction.AttackerData, false);
                return;
            }
            // The character may have changed since the attack was set up: refuse what it can't pay
            if (character != null &&
                !CombatService.CanPayAttackCost(character, currentTargetingInteraction.AttackerData))
            {
                errorMessage = "Not enough AP or FAT left for this attack.";
                await TargetingManager.UpdateAttackerDataAsync(currentTargetingInteraction.InteractionId, currentTargetingInteraction.AttackerData, false);
                return;
            }
            // Deduct attack action costs when attacker locks in. The attack is confirmed only once
            // the payment is stored: a refused save (e.g. round processing saved the character
            // meanwhile) leaves it unconfirmed, with the save error shown, to lock in again
            var interaction = currentTargetingInteraction;
            if (character != null)
            {
                var paying = character;
                CombatService.PayAttackCost(paying, interaction.AttackerData);
                if (!await SaveChangeOrReloadAsync(paying))
                {
                    await TargetingManager.UpdateAttackerDataAsync(interaction.InteractionId, interaction.AttackerData, false);
                    return;
                }
                paidHere.Add(interaction.InteractionId);
                if (await RefundIfCancelledWhilePayingAsync(interaction)) return;
            }
            await TargetingManager.ConfirmAttackerAsync(interaction.InteractionId);
        }
        else
        {
            // Editing a locked-in attack gives back what locking it in charged; it stays locked
            // in if the refund can't be stored
            var interaction = currentTargetingInteraction;
            if (!await RefundLockedInAsync(interaction)) return;
            await TargetingManager.UpdateAttackerDataAsync(interaction.InteractionId, interaction.AttackerData, false);
        }
    }

    private async Task ToggleTargetingDefenderConfirm(bool confirmed)
    {
        if (currentTargetingInteraction == null || currentTargetingInteraction.DefenderData == null) return;
        if (confirmed)
        {
            // Deduct defense costs for active defense when defender locks in
            if (character != null &&
                CombatService.DefenseRefusal(character, currentTargetingInteraction.DefenderData) is { } refusal)
            {
                errorMessage = refusal;
                await TargetingManager.UpdateDefenderDataAsync(currentTargetingInteraction.InteractionId, currentTargetingInteraction.DefenderData, false);
                return;
            }
            // Confirmed only once a paid defense's cost is stored (as for the attack above)
            var interaction = currentTargetingInteraction;
            var defense = interaction.DefenderData;
            if (character != null)
            {
                var paying = character;
                if (CombatService.PayDefenseCost(paying, defense))
                {
                    if (!await SaveChangeOrReloadAsync(paying))
                    {
                        await TargetingManager.UpdateDefenderDataAsync(interaction.InteractionId, defense, false);
                        return;
                    }
                    paidHere.Add(interaction.InteractionId);
                    if (await RefundIfCancelledWhilePayingAsync(interaction)) return;
                }
            }
            // Current armor, shield and skills for damage resolution
            if (character != null)
                await CombatService.AttachDefenderEquipmentAsync(character, defense);
            await TargetingManager.ConfirmDefenderAsync(interaction.InteractionId);
        }
        else
        {
            // Editing a locked-in defense gives back what locking it in charged; it stays locked
            // in if the refund can't be stored
            var interaction = currentTargetingInteraction;
            if (!await RefundLockedInAsync(interaction)) return;
            await TargetingManager.UpdateDefenderDataAsync(interaction.InteractionId, interaction.DefenderData, false);
        }
    }

    /// <summary>
    /// Gives back what locking in our side of an exchange charged, and the parry mode it ended.
    /// The exchange counts as refunded only once the refund is stored; returns false (the error
    /// shown, the stored character on the page) when it couldn't be. True when nothing was owed.
    /// </summary>
    private async Task<bool> RefundLockedInAsync(TargetingInteraction interaction)
    {
        // Taken out of paidHere while the refund is saved, so a cancel message handled meanwhile
        // doesn't refund it a second time; put back if the refund isn't stored
        if (character == null || !paidHere.Remove(interaction.InteractionId)) return true;
        var refunding = character;
        if (interaction.AttackerId == refunding.Id)
            CombatService.RefundAttackCost(refunding, interaction.AttackerData);
        else if (interaction.DefenderData != null)
            CombatService.RefundDefenseCost(refunding, interaction.DefenderData);
        if (await SaveChangeOrReloadAsync(refunding)) return true;
        paidHere.Add(interaction.InteractionId);
        return false;
    }

    /// <summary>
    /// Refunds an exchange that was called off. Nothing else will retry it, so a refund refused
    /// by a concurrent save is made once more on the reloaded character (a refund adds back what
    /// was paid, so it applies to the stored values as they are now).
    /// </summary>
    private async Task RefundCancelledAsync(TargetingInteraction interaction)
    {
        if (!await RefundLockedInAsync(interaction))
            await RefundLockedInAsync(interaction);
    }

    /// <summary>
    /// After a lock-in's payment was stored: the exchange may have been called off while it was
    /// saved (the cancel message found nothing paid yet), so give it back now.
    /// </summary>
    private async Task<bool> RefundIfCancelledWhilePayingAsync(TargetingInteraction interaction)
    {
        var current = TargetingManager.GetInteraction(interaction.InteractionId) ?? interaction;
        if (current.State != TargetingState.Cancelled)
            return false;
        await RefundCancelledAsync(current);
        return true;
    }

    private async Task CancelTargeting()
    {
        if (currentTargetingInteraction == null) return;

        // Refund what locking in our side charged (and the parry mode it ended). If the refund
        // can't be stored the attack stays as it is (the error shown): cancelling it now would
        // lose what was paid; Cancel again gives it back on the reloaded character
        var interaction = currentTargetingInteraction;
        if (!await RefundLockedInAsync(interaction)) return;

        await TargetingManager.CancelAsync(interaction.InteractionId, "Cancelled by attacker");
        showTargetingModal = false;
        currentTargetingInteraction = null;
    }

    /// <summary>
    /// The page is going away (the back button or a link: enhanced navigation leaves the page)
    /// with our own attack not yet resolved: call it off, so its defender isn't left waiting on
    /// an attack nobody can finish, then give back what locking it in charged. The page is gone,
    /// so it cancels first (nobody could retry a refused refund here) and doesn't throw. When the
    /// whole circuit closes (tab closed, page reloaded, back to a page loaded as a new document)
    /// its services are disposed before this runs: the attack is still called off, but the
    /// refund can't be stored.
    /// </summary>
    private async Task CallOffOwnAttackOnLeaveAsync()
    {
        if (!isTargetingAttacker || currentTargetingInteraction is not { } interaction ||
            interaction.State is TargetingState.Resolved or TargetingState.Cancelled)
            return;
        try
        {
            await TargetingManager.CancelAsync(interaction.InteractionId, $"{interaction.AttackerName} left the attack");
            var current = TargetingManager.GetInteraction(interaction.InteractionId) ?? interaction;
            if (current.State == TargetingState.Cancelled)
                await RefundCancelledAsync(current);
        }
        catch
        {
            // The circuit is closing (the tab closed or reloaded): its services are gone, so the
            // attack is called off but the refund can't be stored; nothing to show the error on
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
        await TargetingManager.AcceptDamageAsync(currentTargetingInteraction.InteractionId);

        // Apply damage (pending pools) and on-hit effects if we're the defender
        if (!isTargetingAttacker && character != null)
        {
            var outcome = await CombatService.ApplyHitAsync(character, currentTargetingInteraction);
            // A miss can still have broken (or tested) concentration
            if (!outcome.Applied && outcome.ConcentrationNote != null)
            {
                await SaveCharacterAsync();
                AddLogEntry(outcome.ConcentrationNote, ActivityCategory.Combat);
            }
            if (outcome.Applied)
            {
                await SaveCharacterAsync();
                if (outcome.ConcentrationNote != null)
                    AddLogEntry(outcome.ConcentrationNote, ActivityCategory.Combat);

                AddLogEntry($"Took {outcome.FatigueDamage} FAT and {outcome.VitalityDamage} VIT damage" +
                    (outcome.Wounds > 0 ? $" and {currentTargetingInteraction.Resolution?.DescribeWounds()}" : "") +
                    $" from {currentTargetingInteraction.AttackerName}", ActivityCategory.Combat);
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
