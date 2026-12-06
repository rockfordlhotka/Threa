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
                await RefundLockedInAsync(cancelled);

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
            // Deduct attack action costs when attacker locks in
            if (character != null)
            {
                CombatService.PayAttackCost(character, currentTargetingInteraction.AttackerData);
                paidHere.Add(currentTargetingInteraction.InteractionId);
                await SaveCharacterAsync();
            }
            await TargetingManager.ConfirmAttackerAsync(currentTargetingInteraction.InteractionId);
        }
        else
        {
            // Editing a locked-in attack gives back what locking it in charged
            await RefundLockedInAsync(currentTargetingInteraction);
            await TargetingManager.UpdateAttackerDataAsync(currentTargetingInteraction.InteractionId, currentTargetingInteraction.AttackerData, false);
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
            if (character != null &&
                CombatService.PayDefenseCost(character, currentTargetingInteraction.DefenderData))
            {
                paidHere.Add(currentTargetingInteraction.InteractionId);
                await SaveCharacterAsync();
            }
            // Current armor, shield and skills for damage resolution
            if (character != null)
                await CombatService.AttachDefenderEquipmentAsync(character, currentTargetingInteraction.DefenderData);
            await TargetingManager.ConfirmDefenderAsync(currentTargetingInteraction.InteractionId);
        }
        else
        {
            // Editing a locked-in defense gives back what locking it in charged
            await RefundLockedInAsync(currentTargetingInteraction);
            await TargetingManager.UpdateDefenderDataAsync(currentTargetingInteraction.InteractionId, currentTargetingInteraction.DefenderData, false);
        }
    }

    // Gives back what locking in our side of an exchange charged, and the parry mode it ended
    private async Task RefundLockedInAsync(TargetingInteraction interaction)
    {
        if (character == null || !paidHere.Remove(interaction.InteractionId)) return;
        if (interaction.AttackerId == character.Id)
            CombatService.RefundAttackCost(character, interaction.AttackerData);
        else if (interaction.DefenderData != null)
            CombatService.RefundDefenseCost(character, interaction.DefenderData);
        await SaveCharacterAsync();
    }

    private async Task CancelTargeting()
    {
        if (currentTargetingInteraction == null) return;

        // Refund what locking in our side charged (and the parry mode it ended)
        await RefundLockedInAsync(currentTargetingInteraction);

        await TargetingManager.CancelAsync(currentTargetingInteraction.InteractionId, "Cancelled by attacker");
        showTargetingModal = false;
        currentTargetingInteraction = null;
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
