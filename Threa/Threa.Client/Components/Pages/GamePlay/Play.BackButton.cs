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
    /// Intercepts navigation (e.g. browser back button). When dialogs, the targeting modal,
    /// or a non-default combat mode are active, closes/resets them and prevents leaving the
    /// play page.
    /// </summary>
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
            // Close the targeting modal if visible
            showTargetingModal = false;
            // Reset any active combat mode (attack, defend, etc.)
            tabCombatRef?.ResetCombatMode();
            context.PreventNavigation();
            _ = InvokeAsync(StateHasChanged);
        }
        return ValueTask.CompletedTask;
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
