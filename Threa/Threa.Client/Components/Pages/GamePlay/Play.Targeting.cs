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

    // What this page paid for its side of each exchange and owes back, so each payment is
    // refunded exactly once: when the lock-in is edited, or the exchange is called off (here or
    // by the other side) before it resolves; and one lock-in or edit at a time per exchange
    private readonly LockInLedger lockIns = new();

    /// <summary>A lock-in or edit of the open exchange is being saved (its button is disabled).</summary>
    private bool IsTargetingBusy =>
        currentTargetingInteraction != null && lockIns.IsBusy(currentTargetingInteraction.InteractionId);

    // Our character's side of the exchange (the ledger keeps books only on those)
    private bool IsOurs(int attackerId, int defenderId) =>
        character != null && (attackerId == character.Id || defenderId == character.Id);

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
            // Resolved: what our side paid was spent on it
            if (IsOurs(e.AttackerId, e.DefenderId))
                lockIns.Resolved(e.InteractionId);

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
            // Called off before it resolved: give back what we paid for our side (a lock-in still
            // being saved gives its payment back when it ends)
            if (IsOurs(e.AttackerId, e.DefenderId))
            {
                lockIns.Cancelled(e.InteractionId);
                await RefundOwedAsync(e.InteractionId);
            }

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
        var interaction = currentTargetingInteraction;
        var id = interaction.InteractionId;
        var attack = interaction.AttackerData;
        if (confirmed)
        {
            await LockInOurSideAsync(id,
                // A ranged attack fires only with the rounds it needs loaded; the character may
                // have changed since the attack was set up: refuse what it can't pay
                () => !attack.HasEnoughAmmo
                    ? $"Not enough ammo loaded for this attack ({attack.RoundsNeeded} rounds needed, {attack.CurrentLoadedAmmo} loaded)."
                    : character != null && !CombatService.CanPayAttackCost(character, attack)
                        ? "Not enough AP or FAT left for this attack."
                        : null,
                paying =>
                {
                    CombatService.PayAttackCost(paying, attack);
                    return LockInPayment.ForAttack(paying.Id, attack);
                },
                () => TargetingManager.UpdateAttackerDataAsync(id, attack, false),
                () => TargetingManager.ConfirmAttackerAsync(id));
        }
        else
        {
            // Editing a locked-in attack unlocks it, then gives back what locking it in charged
            await UnlockOurSideAsync(interaction, () => TargetingManager.UpdateAttackerDataAsync(id, attack, false));
        }
    }

    private async Task ToggleTargetingDefenderConfirm(bool confirmed)
    {
        if (currentTargetingInteraction?.DefenderData == null) return;
        var interaction = currentTargetingInteraction;
        var id = interaction.InteractionId;
        var defense = interaction.DefenderData;
        if (confirmed)
        {
            await LockInOurSideAsync(id,
                () => character != null ? CombatService.DefenseRefusal(character, defense) : null,
                // An active defense is paid; a free one (passive, a free parry) costs nothing
                paying => CombatService.PayDefenseCost(paying, defense)
                    ? LockInPayment.ForDefense(paying.Id, defense)
                    : null,
                () => TargetingManager.UpdateDefenderDataAsync(id, defense, false),
                async () =>
                {
                    // Current armor, shield and skills for damage resolution
                    if (character != null)
                        await CombatService.AttachDefenderEquipmentAsync(character, defense);
                    await TargetingManager.ConfirmDefenderAsync(id);
                });
        }
        else
        {
            // Editing a locked-in defense unlocks it, then gives back what locking it in charged
            await UnlockOurSideAsync(interaction, () => TargetingManager.UpdateDefenderDataAsync(id, defense, false));
        }
    }

    /// <summary>
    /// Locks in our side of an exchange: pays on a copy of the character and confirms only once
    /// the payment is stored. A refused save (e.g. round processing saved the character
    /// meanwhile) leaves it unconfirmed, with the save error shown, to lock in again. One lock-in
    /// or edit at a time per exchange: a second click while this one (or a refund) is being saved
    /// is ignored (the button is disabled meanwhile).
    /// </summary>
    /// <param name="refusal">Why it can't be locked in now, or null.</param>
    /// <param name="pay">Pays on the copy it's given; returns the payment, or null when free.</param>
    /// <param name="unconfirm">Tells the exchange the side isn't locked in.</param>
    /// <param name="confirm">Locks the side in.</param>
    private async Task LockInOurSideAsync(Guid id, Func<string?> refusal,
        Func<GameMechanics.CharacterEdit, LockInPayment?> pay, Func<Task> unconfirm, Func<Task> confirm)
    {
        if (!lockIns.TryBeginLockIn(id)) return;
        bool ended = false;
        try
        {
            // Refunds refused earlier go first, so this lock-in pays on the refunded character
            await RetryOwedRefundsAsync();
            if (refusal() is { } refused)
            {
                errorMessage = refused;
                await unconfirm();
                return;
            }
            LockInPayment? payment = null;
            if (character != null)
            {
                var paying = character.Clone();
                payment = pay(paying);
                if (payment != null && !await SaveCopyAsync(paying))
                {
                    await unconfirm();
                    return;
                }
            }
            ended = true;
            // Called off while the payment was saved: give it back instead of confirming
            if (!lockIns.EndLockIn(id, payment))
            {
                await RefundOwedAsync(id);
                return;
            }
            await confirm();
        }
        finally
        {
            if (!ended)
                lockIns.AbortLockIn(id);
        }
    }

    /// <summary>
    /// Edits a locked-in side: unlocks it first (so the exchange can't resolve on a refunded
    /// side), then refunds its payment, unless the exchange resolved first (the payment was spent
    /// on it). Ignored while a lock-in, edit or refund of the exchange is being saved.
    /// </summary>
    private async Task UnlockOurSideAsync(TargetingInteraction interaction, Func<Task> unconfirm)
    {
        var id = interaction.InteractionId;
        if (!lockIns.TryBeginEdit(id)) return;
        bool unconfirmed = false;
        try
        {
            await unconfirm();
            unconfirmed = !IsResolved(interaction);
        }
        finally
        {
            lockIns.EndEdit(id, unconfirmed);
        }
        await RefundOwedAsync(id);
    }

    // Whether the exchange resolved (its payments were spent on it)
    private bool IsResolved(TargetingInteraction interaction) =>
        (TargetingManager.GetInteraction(interaction.InteractionId) ?? interaction).State == TargetingState.Resolved;

    /// <summary>
    /// Refunds what the exchange owes (an unlocked or called-off side's payments), each on a copy
    /// of the character that becomes the page's only once the refund is stored, so a refund that
    /// fails leaves nothing applied for a retry to apply again. A refund refused by a concurrent
    /// save is made once more on the reloaded character (a refund adds back what was paid, so it
    /// applies to the stored values as they are now); one that still fails stays owed, and the
    /// next lock-in here retries it (<see cref="RetryOwedRefundsAsync"/>).
    /// </summary>
    private async Task RefundOwedAsync(Guid interactionId)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            foreach (var payment in lockIns.TakeOwed(interactionId))
            {
                bool saved = false;
                try
                {
                    if (character != null && character.Id == payment.CharacterId)
                    {
                        var refunding = character.Clone();
                        payment.Refund(CombatService, refunding);
                        saved = await SaveCopyAsync(refunding);
                    }
                }
                finally
                {
                    if (saved)
                        lockIns.RefundSaved(interactionId, payment);
                    else
                        lockIns.RefundFailed(interactionId, payment);
                }
            }
            if (lockIns.OwedCount(interactionId) == 0) return;
        }
    }

    /// <summary>Retries refunds that were refused earlier (see <see cref="RefundOwedAsync"/>).</summary>
    private async Task RetryOwedRefundsAsync()
    {
        foreach (var owedId in lockIns.ExchangesOwed())
            await RefundOwedAsync(owedId);
    }

    private async Task CancelTargeting()
    {
        if (currentTargetingInteraction == null) return;
        var interaction = currentTargetingInteraction;
        var id = interaction.InteractionId;

        // Call it off first (it can't resolve on a refunded attack), then refund what locking in
        // charged (and the parry mode it ended). A refund that can't be stored stays owed (the
        // error shown) and is retried by the next targeting action. If the exchange resolved
        // first, the attack stands: show the result
        await TargetingManager.CancelAsync(id, "Cancelled by attacker");
        if (IsResolved(interaction))
        {
            RefreshCurrentInteraction(id);
            return;
        }
        lockIns.Cancelled(id);
        await RefundOwedAsync(id);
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
            if (!IsResolved(interaction))
            {
                lockIns.Cancelled(interaction.InteractionId);
                await RefundOwedAsync(interaction.InteractionId);
            }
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
