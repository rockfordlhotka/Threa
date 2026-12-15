using GameMechanics.Messaging;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Radzen;

namespace Threa.Client.Components.Pages.GamePlay;

/// <summary>
/// Back button interception: track open Radzen dialogs so the back button dismisses them (and the
/// targeting modal, and a combat mode) instead of navigating away from the play page.
/// </summary>
public partial class Play
{
    private IDisposable? _locationChangingRegistration;
    private int _openDialogCount = 0;

    /// <summary>
    /// Intercepts navigation the circuit makes (NavigationManager.NavigateTo). When dialogs, the
    /// targeting modal, or a non-default combat mode are active, closes/resets them and prevents
    /// leaving the play page.
    /// </summary>
    /// <remarks>
    /// Blazor raises location-changing events only for navigation through the circuit's
    /// NavigationManager: this app has no interactive router (Routes is static; pages are
    /// interactive one by one), so blazor.web.js handles the browser's back button, and links,
    /// as enhanced navigation without asking the circuit, and the page is left (see
    /// <see cref="CallOffOwnAttackOnLeaveAsync"/> for an attack left open).
    /// </remarks>
    private ValueTask OnLocationChanging(LocationChangingContext context)
    {
        if (_openDialogCount > 0 || showTargetingModal || (tabCombatRef?.IsInNonDefaultMode ?? false))
        {
            // Snapshot the count before closing to avoid any risk of an infinite loop
            // if Close() were ever queued rather than synchronously firing OnClose.
            var count = _openDialogCount;
            for (int i = 0; i < count; i++)
            {
                DialogService.Close(null);
            }
            // Close the targeting modal if visible. Our own attack, not yet resolved, is called
            // off (refunded), as backing out of the other attack screens abandons the action: the
            // page has no way back to a hidden attack, and its defender would wait on it. A
            // defender's modal is only hidden: the incoming-attack badge opens it again
            // (CancelTargeting closes it once the refund is stored; if it can't be, the attack
            // stays on screen with the error)
            // A power attack (stage 5a) was cast and paid: it isn't called off, only hidden (it resolves when its target
            // defends, or at the round's end)
            if (showTargetingModal && isTargetingAttacker &&
                currentTargetingInteraction is { State: not (TargetingState.Resolved or TargetingState.Cancelled) } open
                && open.AttackerData.ActionType != TargetingActionType.PowerAttack)
                _ = InvokeAsync(CancelTargetingOnLeaveAsync);
            else if (showTargetingModal && isTargetingAttacker && currentTargetingInteraction?.State is TargetingState.Resolved or TargetingState.Cancelled)
                CloseTargetingModal();
            else if (showTargetingModal && isTargetingAttacker)
                showTargetingModal = false;
            else
                showTargetingModal = false;
            // Reset any active combat mode (attack, defend, etc.)
            tabCombatRef?.ResetCombatMode();
            context.PreventNavigation();
            _ = InvokeAsync(StateHasChanged);
        }
        return ValueTask.CompletedTask;
    }

    // Runs outside an event handler (nothing would see an exception): show it on the error line
    private async Task CancelTargetingOnLeaveAsync()
    {
        try
        {
            await CancelTargeting();
        }
        catch (Exception ex)
        {
            errorMessage = Threa.Services.UserErrors.Describe(ex);
        }
        finally
        {
            StateHasChanged();
        }
    }

    private void OnDialogOpened(string? title, Type type, Dictionary<string, object?> parameters, DialogOptions options)
    {
        _openDialogCount++;
    }

    // 'dynamic' is required to match Radzen's Action<dynamic> OnClose event signature.
    private void OnDialogClosed(dynamic result)
    {
        if (_openDialogCount > 0)
            _openDialogCount--;
    }
}
