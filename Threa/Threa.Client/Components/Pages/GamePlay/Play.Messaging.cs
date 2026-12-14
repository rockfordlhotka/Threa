using GameMechanics.Messaging;
using GameMechanics.Time;
using Microsoft.JSInterop;

namespace Threa.Client.Components.Pages.GamePlay;

/// <summary>
/// The table's messages to the Play page: the activity log, time and combat state, character and
/// table updates (theme changes). The targeting messages are in Play.Targeting.cs.
/// </summary>
public partial class Play
{
    private IDisposable? activityLogSubscription;
    // This page's hold on the circuit's shared subscriber (ITimeEventSubscriber); null when not listening
    private IDisposable? timeEventLease;

    private void SubscribeToActivityLog(Guid tableId)
    {
        if (_disposed) return; // left while it was still loading
        // Unsubscribe from any previous subscription
        activityLogSubscription?.Dispose();

        activityLogSubscription = ActivityLog.Subscribe(tableId, msg =>
        {
            if (msg.GmOnly)
                return; // the GM's (an NPC's pre-use skill roll)
            InvokeAsync(() =>
            {
                activityLog.Add(new ActivityLogEntry(msg.Timestamp, msg.Message, msg.Source, msg.Category));
                if (activityLog.Count > 100) activityLog.RemoveAt(0);
                StateHasChanged();
            });
        });
    }

    private async Task SubscribeToTimeEvents(Guid tableId)
    {
        // Not once the page is gone (it can be left while it was still loading)
        if (timeEventLease != null || _disposed)
        {
            return;
        }

        // Connect and subscribe to time events
        await TimeEventSubscriber.ConnectAsync();
        timeEventLease = await TimeEventSubscriber.SubscribeAsync();

        // Connect publisher to send character update notifications
        await TimeEventPublisher.ConnectAsync();

        // Left while those were awaited: let go of the lease taken above, add nothing
        if (_disposed)
        {
            UnsubscribeFromTimeEvents();
            return;
        }

        TimeEventSubscriber.TimeEventReceived += OnTimeEventReceived;
        TimeEventSubscriber.TimeSkipReceived += OnTimeSkipReceived;
        TimeEventSubscriber.CombatStateReceived += OnCombatStateReceived;
        TimeEventSubscriber.CharacterUpdateReceived += OnCharacterUpdateReceived;
        TimeEventSubscriber.TableUpdateReceived += OnTableUpdateReceived;
        TimeEventSubscriber.CharactersUpdatedReceived += OnCharactersUpdatedReceived;

        // Targeting message subscriptions
        TimeEventSubscriber.TargetingRequestReceived += OnTargetingRequestReceived;
        TimeEventSubscriber.TargetingResponseReceived += OnTargetingResponseReceived;
        TimeEventSubscriber.TargetingUpdateReceived += OnTargetingUpdateReceived;
        TimeEventSubscriber.TargetingResultReceived += OnTargetingResultReceived;
        TimeEventSubscriber.TargetingCancelledReceived += OnTargetingCancelledReceived;
    }

    private void UnsubscribeFromTimeEvents()
    {
        if (timeEventLease == null)
        {
            return;
        }

        TimeEventSubscriber.TimeEventReceived -= OnTimeEventReceived;
        TimeEventSubscriber.TimeSkipReceived -= OnTimeSkipReceived;
        TimeEventSubscriber.CombatStateReceived -= OnCombatStateReceived;
        TimeEventSubscriber.CharacterUpdateReceived -= OnCharacterUpdateReceived;
        TimeEventSubscriber.TableUpdateReceived -= OnTableUpdateReceived;
        TimeEventSubscriber.CharactersUpdatedReceived -= OnCharactersUpdatedReceived;

        // Unsubscribe from targeting messages
        TimeEventSubscriber.TargetingRequestReceived -= OnTargetingRequestReceived;
        TimeEventSubscriber.TargetingResponseReceived -= OnTargetingResponseReceived;
        TimeEventSubscriber.TargetingUpdateReceived -= OnTargetingUpdateReceived;
        TimeEventSubscriber.TargetingResultReceived -= OnTargetingResultReceived;
        TimeEventSubscriber.TargetingCancelledReceived -= OnTargetingCancelledReceived;

        // Only this page's hold: a dialog or the next page may still be listening
        timeEventLease.Dispose();
        timeEventLease = null;
    }

    /// <summary>
    /// Handles the authoritative notification that characters have been updated server-side.
    /// Time processing is now done by TimeAdvancementService on the server.
    /// Player clients just need to refresh their character state from the database.
    /// </summary>
    private void OnCharactersUpdatedReceived(object? sender, CharactersUpdatedMessage e)
    {
        // Ignore events if component is disposed or not our table
        if (_disposed || table == null || e.TableId != table.Id) return;

        // Check if our character is in the updated list
        if (character == null || !e.CharacterIds.Contains(character.Id)) return;

        _ = InvokeAsync(async () =>
        {
            try
            {
                // Reload the character from the database, after any save in flight (so that
                // save's result, from the older copy, can't replace the fresh one)
                await ReloadCharacterAfterSavesAsync();

                // Also refresh table state
                table = await tablePortal.FetchAsync(table.Id);

                StateHasChanged();
            }
            catch (Exception ex)
            {
                errorMessage = $"Error refreshing character: {Threa.Services.UserErrors.Describe(ex)}";
                StateHasChanged();
            }
        });
    }

    // NOTE: Time processing is now done server-side by TimeAdvancementService. The time event and
    // time skip handlers are kept for backward compatibility but the main updates come through
    // CharactersUpdatedReceived; they (and a combat state change) just refresh the table.
    private void OnTimeEventReceived(object? sender, TimeEventMessage e)
    {
        // Ignore events if component is disposed or not our table
        if (_disposed || table == null || e.CampaignId != table.Id.ToString()) return;

        RefreshTableOnMessage("Error processing time event");
    }

    private void OnTimeSkipReceived(object? sender, TimeSkipMessage e)
    {
        // Ignore events if component is disposed or not our table
        if (_disposed || table == null || e.CampaignId != table.Id.ToString())
        {
            return;
        }

        RefreshTableOnMessage("Error processing time skip");
    }

    private void OnCombatStateReceived(object? sender, CombatStateMessage e)
    {
        // Ignore events if component is disposed or not our table
        if (_disposed || table == null || e.CampaignId != table.Id.ToString()) return;

        RefreshTableOnMessage("Error processing combat state");
    }

    /// <summary>Refreshes the table state (time, rounds, combat) on the renderer; shows a failure.</summary>
    private void RefreshTableOnMessage(string errorPrefix)
    {
        _ = InvokeAsync(async () =>
        {
            try
            {
                if (table != null)
                {
                    table = await tablePortal.FetchAsync(table.Id);
                }

                StateHasChanged();
            }
            catch (Exception ex)
            {
                errorMessage = $"{errorPrefix}: {Threa.Services.UserErrors.Describe(ex)}";
                StateHasChanged();
            }
        });
    }

    private void OnCharacterUpdateReceived(object? sender, CharacterUpdateMessage e)
    {
        // Ignore events if component is disposed
        if (_disposed || table == null) return;

        _ = InvokeAsync(async () =>
        {
            try
            {
                // If this is our character, refresh it
                if (character != null && e.CharacterId == character.Id)
                {
                    // After any save in flight, so its result can't replace the fresh copy
                    await ReloadCharacterAfterSavesAsync();
                    // A refund that was owed is stored now
                    ClearOwedRefundMessage(e);
                }

                // Always refresh table characters to catch NPC visibility changes
                await LoadTableCharactersAsync();

                // Check if we're attacking and our target is no longer valid: gone from the table
                // (deleted, archived, removed), or an NPC the GM hid. A hidden target doesn't call
                // off an attack already locked in (Rocky 2026-12-06: no way out for the defender);
                // it resolves, at the latest when the round ends
                if (currentTargetingInteraction != null && showTargetingModal && isTargetingAttacker)
                {
                    var targetId = currentTargetingInteraction.DefenderId;
                    var target = tableCharacters.FirstOrDefault(c => c.CharacterId == targetId);
                    bool targetInvalid = target == null || (target.IsNpc && !target.VisibleToPlayers && !foundTargetIds.Contains(target.CharacterId));

                    if (targetInvalid && GameMechanics.Combat.ExchangePayments.MayCallOffForMissingTarget(
                            currentTargetingInteraction, defenderStillAtTable: target != null))
                    {
                        // Call it off (the exchange gives back anything paid)
                        await Exchange.CancelAsync(
                            currentTargetingInteraction.InteractionId,
                            "Target is no longer available");

                        // Close the modal
                        showTargetingModal = false;
                        currentTargetingInteraction = null;

                        // Log the invalidation for the player
                        AddLogEntry("Target hidden - select a new target", ActivityCategory.Combat);
                    }
                }

                StateHasChanged();
            }
            catch (Exception ex)
            {
                errorMessage = $"Error processing character update: {Threa.Services.UserErrors.Describe(ex)}";
                StateHasChanged();
            }
        });
    }

    private void OnTableUpdateReceived(object? sender, TableUpdateMessage e)
    {
        // Ignore events if component is disposed or not our table
        if (_disposed || table == null || e.TableId != table.Id) return;

        _ = InvokeAsync(async () =>
        {
            try
            {
                // Handle theme changes
                if (e.UpdateType == "ThemeChanged" && !string.IsNullOrEmpty(e.Theme))
                {
                    await JS.InvokeVoidAsync("threaTheme.apply", e.Theme);
                    // Update local table state, and the character (its setting changed with the table)
                    table = await tablePortal.FetchAsync(table.Id);
                    await ReloadCharacterAfterSavesAsync();
                    // Ensure active tab is valid for the new theme (e.g., Magic not available in sci-fi)
                    EnsureValidActiveTab();
                }
                // The GM leaned a school's gathering here: the Magic tab's TVs read the table
                else if (e.UpdateType == GameMechanics.GamePlay.ManaLeanSetter.UpdateType)
                    table = await tablePortal.FetchAsync(table.Id);
                // The GM changed an outside source here: the character carries how its table's sources stand (items'
                // recharge from one)
                else if (e.UpdateType == GameMechanics.GamePlay.PowerSourceChanges.UpdateType)
                    await ReloadCharacterAfterSavesAsync();
                StateHasChanged();
            }
            catch (Exception ex)
            {
                errorMessage = $"Error processing table update: {Threa.Services.UserErrors.Describe(ex)}";
                StateHasChanged();
            }
        });
    }
}
