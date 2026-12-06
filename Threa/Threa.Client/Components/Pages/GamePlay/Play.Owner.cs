namespace Threa.Client.Components.Pages.GamePlay;

/// <summary>
/// The Play page owns its character (<see cref="Threa.Services.ICharacterOwner"/>, cascaded to its
/// tabs): every save and every command that changes the stored character runs here, one at a time
/// behind the save gate.
/// </summary>
public partial class Play
{
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private const string SaveErrorPrefix = "Failed to save character: ";

    /// <summary>
    /// The one place the character is saved. Saves the instance that was changed; the data portal
    /// returns a new instance (it clones on save), which becomes `character` and flows down to the
    /// tabs. One save at a time; a failed save shows the error and keeps the unsaved copy.
    /// </summary>
    async Task<GameMechanics.CharacterEdit?> Threa.Services.ICharacterOwner.SaveCharacterAsync(GameMechanics.CharacterEdit changed)
    {
        await _saveGate.WaitAsync();
        try
        {
            character = await characterPortal.UpdateAsync(changed);
            if (errorMessage?.StartsWith(SaveErrorPrefix) == true)
                errorMessage = null;
            StateHasChanged();
            return character;
        }
        catch (Exception ex)
        {
            errorMessage = SaveErrorPrefix + Threa.Services.UserErrors.Describe(ex);
            // Changed elsewhere since it was loaded (a GM action, round processing): show the
            // stored character, so the player can make the change again on current values
            if (Threa.Services.UserErrors.IsConcurrency(ex))
                await TryReloadAfterConflictAsync();
            StateHasChanged();
            return null;
        }
        finally
        {
            _saveGate.Release();
        }
    }

    GameMechanics.CharacterEdit? Threa.Services.ICharacterOwner.CurrentCharacter => character;

    /// <summary>Reloads the character after a refused save; keeps the error shown either way.</summary>
    private async Task TryReloadAfterConflictAsync()
    {
        try
        {
            await ReloadCharacterCoreAsync();
        }
        catch
        {
            // The save error stays on screen; the next update message reloads the character
        }
    }

    /// <summary>
    /// Runs a command that changes the stored character, then reloads the page's copy, inside the
    /// save gate: a save already in flight finishes first, so it can't write old values back over
    /// the change. The reload drops unsaved changes left by a failed save (shown at the time).
    /// </summary>
    async Task<bool> Threa.Services.ICharacterOwner.ChangeAndReloadAsync(Func<Task> change)
    {
        if (character == null) return false;
        await _saveGate.WaitAsync();
        try
        {
            await change();
            await ReloadCharacterCoreAsync();
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = SaveErrorPrefix + Threa.Services.UserErrors.Describe(ex);
            return false;
        }
        finally
        {
            _saveGate.Release();
            StateHasChanged();
        }
    }

    /// <summary>Replaces the page's character with the stored one (it comes with its equipment).</summary>
    private async Task ReloadCharacterCoreAsync()
    {
        if (character == null) return;
        character = await characterPortal.FetchAsync(character.Id);
    }

    /// <summary>
    /// Reloads the character after any save in flight (inside the save gate), so that save's result
    /// can't replace the fresh copy. For the update messages.
    /// </summary>
    private async Task ReloadCharacterAfterSavesAsync()
    {
        await _saveGate.WaitAsync();
        try
        {
            await ReloadCharacterCoreAsync();
        }
        finally
        {
            _saveGate.Release();
        }
    }

    /// <summary>Saves the character (the tabs' OnCharacterChanged and Play's own changes).</summary>
    private Task SaveCharacterAsync() =>
        character == null ? Task.CompletedTask : ((Threa.Services.ICharacterOwner)this).SaveCharacterAsync(character);

    /// <summary>
    /// Saves a change that must be stored before the page goes on (a targeted exchange's payment
    /// or refund) and says whether it was. On a failure the error is shown, and the page doesn't
    /// keep the unsaved change: if it still holds the changed copy (the save wasn't refused as a
    /// concurrency conflict, which reloads), it reloads the stored character, so a later save
    /// can't store the change after all.
    /// </summary>
    private async Task<bool> SaveChangeOrReloadAsync(GameMechanics.CharacterEdit changed)
    {
        if (await ((Threa.Services.ICharacterOwner)this).SaveCharacterAsync(changed) != null)
            return true;
        if (ReferenceEquals(character, changed))
        {
            try
            {
                await ReloadCharacterAfterSavesAsync();
            }
            catch
            {
                // The save error stays on screen; the next update message reloads the character
            }
            StateHasChanged();
        }
        return false;
    }
}
