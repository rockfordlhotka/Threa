using GameMechanics.Messaging;
using Microsoft.Extensions.Logging;
using Threa.Client.Components.Pages.GamePlay.GmTableParts;
using Threa.Dal.Dto;

namespace Threa.Client.Components.Pages.GamePlay;

/// <summary>
/// The GM table's live updates: time, combat, character and join request messages, and the
/// activity log. (The targeting messages are handled in <c>GmTable.NpcTargeting.cs</c>.)
/// </summary>
public partial class GmTable
{
    private bool timeEventSubscribed;
    private bool _disposed;

    private async Task SubscribeToTimeEventsAsync()
    {
        if (timeEventSubscribed) return;

        await TimeEventSubscriber.ConnectAsync();
        await TimeEventSubscriber.SubscribeAsync();

        TimeEventSubscriber.TimeEventReceived += OnTimeEventReceived;
        TimeEventSubscriber.TimeSkipReceived += OnTimeSkipReceived;
        TimeEventSubscriber.CombatStateReceived += OnCombatStateReceived;
        TimeEventSubscriber.CharacterUpdateReceived += OnCharacterUpdateReceived;
        TimeEventSubscriber.JoinRequestReceived += OnJoinRequestReceived;
        TimeEventSubscriber.TargetingRequestReceived += OnTargetingRequestReceived;
        TimeEventSubscriber.TargetingUpdateReceived += OnTargetingUpdateReceived;
        TimeEventSubscriber.TargetingResultReceived += OnTargetingResultReceived;
        TimeEventSubscriber.TargetingCancelledReceived += OnTargetingCancelledReceived;
        timeEventSubscribed = true;
    }

    private void OnTimeEventReceived(object? sender, TimeEventMessage e)
    {
        // NOTE: Time processing is now done server-side by TimeAdvancementService.
        // This handler is kept for any additional time event notifications but
        // character updates are handled via CharactersUpdatedReceived.
        Logger.LogDebug("Time event {EventType} for {CampaignId} at table {TableId}", e.EventType, e.CampaignId, table?.Id);

        // Refresh table to show updated round/time (no delayed character refresh needed)
        ReloadTableFor(e.CampaignId, "time event");
    }

    private void OnTimeSkipReceived(object? sender, TimeSkipMessage e)
    {
        // NOTE: Time processing is now done server-side by TimeAdvancementService.
        // This handler is kept for any additional time skip notifications but
        // character updates are handled via CharactersUpdatedReceived.
        Logger.LogDebug("Time skip {SkipUnit} for {CampaignId} at table {TableId}", e.SkipUnit, e.CampaignId, table?.Id);

        // Refresh table to show updated time (no delayed character refresh needed)
        ReloadTableFor(e.CampaignId, "time skip");
    }

    private void OnCombatStateReceived(object? sender, CombatStateMessage e)
    {
        // Combat can start or end from another caller (e.g. headless round control)
        ReloadTableFor(e.CampaignId, "combat state change");
    }

    /// <summary>
    /// Reloads the table for a message about it (ignored when the page is disposed or the message
    /// is for another table). <paramref name="what"/> names the message in the warning logged
    /// when the reload fails.
    /// </summary>
    private void ReloadTableFor(string campaignId, string what)
    {
        if (_disposed || table == null || campaignId != table.Id.ToString())
            return;

        _ = InvokeAsync(async () =>
        {
            try
            {
                table = await tablePortal.FetchAsync(table.Id);
                StateHasChanged();
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Handling a {Message} failed at table {TableId}", what, table?.Id);
            }
        });
    }

    private void OnCharacterUpdateReceived(object? sender, CharacterUpdateMessage e)
    {
        // Ignore events if component is disposed
        if (_disposed)
        {
            return;
        }

        // Only process updates for characters at this table
        // Check by CampaignId if available, otherwise check if character is in our list
        if (!string.IsNullOrEmpty(e.CampaignId) && table != null && e.CampaignId != table.Id.ToString())
        {
            return;
        }

        // Refresh character list when a character is updated
        _ = InvokeAsync(async () =>
        {
            try
            {
                await RefreshCharacterListAsync();
                // The NPC defending in the targeting modal (a payment or refund of its exchange)
                await ReloadTargetedNpcAsync(e.CharacterId);
                // A refund that was owed is stored now
                if (GameMechanics.Combat.ExchangePayments.IsRefund(e) && errorMessage == GameMechanics.Combat.ExchangePayments.RefundOwedMessage)
                    errorMessage = null;
                StateHasChanged();
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Refreshing after a character update failed at table {TableId}", table?.Id);
            }
        });
    }

    private void OnJoinRequestReceived(object? sender, JoinRequestMessage e)
    {
        // Ignore events if component is disposed or not relevant to our table
        if (_disposed || table == null || e.TableId != table.Id || e.Status != JoinRequestStatus.Pending)
            return;

        // Refresh the pending requests list to show the new request
        _ = InvokeAsync(async () =>
        {
            await LoadPendingRequests();
            StateHasChanged();
        });
    }

    private async Task UnsubscribeFromTimeEventsAsync()
    {
        if (!timeEventSubscribed) return;

        TimeEventSubscriber.TimeEventReceived -= OnTimeEventReceived;
        TimeEventSubscriber.TimeSkipReceived -= OnTimeSkipReceived;
        TimeEventSubscriber.CombatStateReceived -= OnCombatStateReceived;
        TimeEventSubscriber.CharacterUpdateReceived -= OnCharacterUpdateReceived;
        TimeEventSubscriber.JoinRequestReceived -= OnJoinRequestReceived;
        TimeEventSubscriber.TargetingRequestReceived -= OnTargetingRequestReceived;
        TimeEventSubscriber.TargetingUpdateReceived -= OnTargetingUpdateReceived;
        TimeEventSubscriber.TargetingResultReceived -= OnTargetingResultReceived;
        TimeEventSubscriber.TargetingCancelledReceived -= OnTargetingCancelledReceived;
        await TimeEventSubscriber.UnsubscribeAsync();
        timeEventSubscribed = false;
    }

    private void SubscribeToActivityLog()
    {
        activityLogSubscription = ActivityLog.Subscribe(TableId, msg =>
        {
            InvokeAsync(() =>
            {
                activityLog.Add(new ActivityLogEntry(msg.Timestamp, msg.Message, msg.Source, msg.Category));
                if (activityLog.Count > 100) activityLog.RemoveAt(0);
                StateHasChanged();
            });
        });
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        // A failure here must not reach the circuit: the page is going away either way
        try
        {
            activityLogSubscription?.Dispose();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Ending the activity log subscription failed at table {TableId}", TableId);
        }
        try
        {
            await UnsubscribeFromTimeEventsAsync();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Unsubscribing from time events failed at table {TableId}", TableId);
        }
        // The NPC defenses this page locked in and are still open are unlocked (the exchange
        // refunds them; best effort, see GmTable.NpcTargeting.cs)
        try
        {
            await ReleaseNpcDefensesAsync();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Releasing NPC defenses failed at table {TableId}", TableId);
        }
        // Note: TimeEventPublisher is a singleton service, do not dispose
    }
}
