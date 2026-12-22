using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using Radzen;
using Threa.Client.Components.Shared;

namespace Threa.Client.Components.Pages.GamePlay;

/// <summary>
/// The inventory's own reload and unload of magazines and weapons: in combat each is an action
/// that starts a concentration (the time system moves the rounds when it completes); out of combat
/// it costs nothing (Rocky 2026-12-22, as <see cref="WeaponReloadService.CostFor"/> says) and the
/// rounds still take the game time the concentration takes.
/// </summary>
public partial class TabPlayInventory
{
    private static readonly DialogOptions AmmoDialogOptions = new()
    {
        Width = "400px",
        CloseDialogOnOverlayClick = true,
        ShowClose = true
    };

    private int AvailableAp => Character?.ActionPoints?.Available ?? 0;

    private int AvailableFat => Character?.Fatigue?.Value ?? 0;

    // ---------- Magazines (quivers, speedloaders...) ----------

    private async Task OpenReloadAmmoContainerModal()
    {
        if (selectedItem == null) return;

        var availableAmmo = view.CompatibleLooseAmmo(selectedItem);
        if (!availableAmmo.Any())
        {
            errorMessage = "No compatible loose ammo available.";
            return;
        }

        var result = await DialogService.OpenAsync<ReloadAmmoContainerModal>(
            "Reload Ammo Container",
            new Dictionary<string, object>
            {
                { "Container", selectedItem },
                { "ContainerName", view.Name(selectedItem) },
                { "AvailableAmmo", availableAmmo },
                { "Stowed", view.StowageOf(availableAmmo) },
                { "AvailableAp", AvailableAp },
                { "AvailableFat", AvailableFat },
                { "InCombat", InCombat }
            },
            AmmoDialogOptions);

        if (result is ReloadAmmoContainerResult reload)
        {
            var name = reload.ContainerName ?? "Ammo Container";
            await StartReloadAsync(reload.SourceItemId, reload.ApCost, reload.FatCost, "Started ammo container reload",
                () => ConcentrationBehavior.CreateAmmoContainerReloadState(
                    reload.ContainerId, reload.SourceItemId, reload.RoundsToLoad, name, reload.AmmoType),
                $"Reloading {reload.ContainerName}",
                $"Loading {reload.RoundsToLoad} rounds ({reload.DurationRounds} rounds)",
                $"Started reloading {reload.ContainerName} ({reload.RoundsToLoad} rounds, {reload.DurationRounds} round(s))");
        }
    }

    private async Task OpenUnloadAmmoContainerModal()
    {
        if (selectedItem == null || Character == null) return;

        var result = await DialogService.OpenAsync<UnloadAmmoContainerModal>(
            "Unload Ammo Container",
            new Dictionary<string, object>
            {
                { "Container", selectedItem },
                { "ContainerName", view.Name(selectedItem) },
                { "AvailableAp", AvailableAp },
                { "AvailableFat", AvailableFat },
                { "InCombat", InCombat }
            },
            AmmoDialogOptions);

        if (result is UnloadAmmoContainerResult unload)
        {
            await StartUnloadAsync(unload.ApCost, unload.FatCost, "Started ammo container unload",
                () => ConcentrationBehavior.CreateAmmoContainerUnloadState(
                    unload.ContainerId, Character.Id, unload.RoundsToUnload, unload.ContainerName ?? "Ammo Container", unload.AmmoType),
                $"Unloading {unload.ContainerName}",
                $"Unloading {unload.RoundsToUnload} rounds ({unload.DurationRounds} rounds)",
                $"Started unloading {unload.ContainerName} ({unload.RoundsToUnload} rounds, {unload.DurationRounds} round(s))");
        }
    }

    // ---------- Weapons ----------

    private async Task OpenReloadWeaponModal()
    {
        if (selectedItem == null) return;

        var availableAmmo = view.CompatibleAmmoForWeapon(selectedItem);
        if (!availableAmmo.Any())
        {
            errorMessage = "No compatible ammo available.";
            return;
        }

        var result = await DialogService.OpenAsync<ReloadWeaponModal>(
            "Reload Weapon",
            new Dictionary<string, object>
            {
                { "Weapon", selectedItem },
                { "WeaponName", view.Name(selectedItem) },
                { "AvailableAmmo", availableAmmo },
                { "Stowed", view.StowageOf(availableAmmo) },
                { "AvailableAp", AvailableAp },
                { "AvailableFat", AvailableFat },
                { "InCombat", InCombat }
            },
            AmmoDialogOptions);

        if (result is ReloadWeaponResult reload)
        {
            await StartReloadAsync(reload.SourceItemId, reload.ApCost, reload.FatCost, "Started weapon reload",
                () => ConcentrationBehavior.CreateWeaponReloadState(
                    reload.WeaponItemId, reload.SourceItemId, reload.RoundsToLoad, reload.IsLooseAmmo, reload.AmmoType, reload.WeaponName),
                $"Reloading {reload.WeaponName}",
                $"Loading {reload.RoundsToLoad} rounds ({reload.DurationRounds} rounds)",
                $"Started reloading {reload.WeaponName} ({reload.RoundsToLoad} rounds, {reload.DurationRounds} round(s))");
        }
    }

    private async Task OpenUnloadWeaponModal()
    {
        if (selectedItem == null || Character == null) return;

        var result = await DialogService.OpenAsync<UnloadWeaponModal>(
            "Unload Weapon",
            new Dictionary<string, object>
            {
                { "Weapon", selectedItem },
                { "WeaponName", view.Name(selectedItem) },
                { "AvailableAp", AvailableAp },
                { "AvailableFat", AvailableFat },
                { "InCombat", InCombat }
            },
            AmmoDialogOptions);

        if (result is UnloadWeaponResult unload)
        {
            await StartUnloadAsync(unload.ApCost, unload.FatCost, "Started weapon unload",
                () => ConcentrationBehavior.CreateWeaponUnloadState(
                    unload.WeaponItemId, Character.Id, unload.RoundsToUnload, unload.WeaponName ?? "Weapon", unload.AmmoType),
                $"Unloading {unload.WeaponName}",
                $"Unloading {unload.RoundsToUnload} rounds ({unload.DurationRounds} rounds)",
                $"Started unloading {unload.WeaponName} ({unload.RoundsToUnload} rounds, {unload.DurationRounds} round(s))");
        }
    }

    // ---------- Starting the action ----------

    /// <summary>
    /// A reload: its cost plus, in combat, the AP to get the ammo out of where it's stowed, priced
    /// from the items as stored now (the ammo may have been moved since the page loaded). Out of
    /// combat the reload costs nothing at all (Rocky 2026-12-22).
    /// </summary>
    private async Task StartReloadAsync(Guid sourceItemId, int apCost, int fatCost, string breakReason,
        Func<string> behaviorState, string effectName, string description, string started)
    {
        if (Character == null) return;
        ClearMessages();
        try
        {
            await LoadItemsAsync();
            if (view.Find(sourceItemId) == null)
            {
                errorMessage = "That ammo isn't there any more.";
                return;
            }
            // The AP to get the ammo out of its stowage is part of the reload in combat; out of
            // combat loading is free, retrieval AP included (Rocky 2026-12-22)
            await StartAmmoConcentrationAsync(apCost + (InCombat ? view.RetrievalAP(sourceItemId) : 0), fatCost, "reloading", breakReason,
                behaviorState, effectName, description, started);
        }
        catch (Exception ex)
        {
            errorMessage = $"Error starting reload: {Threa.Services.UserErrors.Describe(ex)}";
        }
    }

    private async Task StartUnloadAsync(int apCost, int fatCost, string breakReason,
        Func<string> behaviorState, string effectName, string description, string started)
    {
        if (Character == null) return;
        ClearMessages();
        try
        {
            await StartAmmoConcentrationAsync(apCost, fatCost, "unloading", breakReason,
                behaviorState, effectName, description, started);
        }
        catch (Exception ex)
        {
            errorMessage = $"Error starting unload: {Threa.Services.UserErrors.Describe(ex)}";
        }
    }

    /// <summary>
    /// In combat, pays for the action (1 AP + 1 FAT or 2 AP, from the dialog) and starts its
    /// concentration, asking first to end one already running; out of combat it costs nothing
    /// (Rocky 2026-12-22, <see cref="WeaponReloadService.CostFor"/> is the one rule) and breaks
    /// nothing - a concentration already running is not ended, so the action is refused while one
    /// runs. Either way the owner saves the character, and the time system moves the rounds when the
    /// concentration completes.
    /// </summary>
    private async Task StartAmmoConcentrationAsync(int apCost, int fatCost, string doing, string breakReason,
        Func<string> behaviorState, string effectName, string description, string started)
    {
        // Character is read again after each await: the owner may pass down a reloaded copy meanwhile,
        // and the change must land on the copy it will save
        var cost = WeaponReloadService.CostFor(InCombat, new ActionCost(apCost, fatCost));
        if (InCombat && Character?.ActionPoints.CanPay(cost) != true)
        {
            errorMessage = $"Not enough AP or FAT to start {doing}. Requires {apCost} AP" +
                (fatCost > 0 ? $" and {fatCost} FAT." : ".");
            return;
        }

        // In combat the reload/unload is an action: it ends a concentration already running (ask
        // first)
        if (InCombat && Character.GetConcentrationEffect() is { } concentration
            && ConcentrationState.FromJson(concentration.BehaviorState) is { } state)
        {
            if (!await ConcentrationBreakDialog.ShowAsync(DialogService, state, concentration.Name) || Character == null)
                return;
            ConcentrationBehavior.BreakConcentration(Character, breakReason);
        }
        // Out of combat it's free and breaks nothing: a concentration already running (the player's
        // mana gathering etc.) isn't ended, so a reload/unload that takes concentration would be
        // refused - say so instead of claiming it began
        if (!InCombat && Character?.GetConcentrationEffect() is { } running)
        {
            errorMessage = $"{Character.Name} is already concentrating on {running.Name} and can't start {doing} out of combat.";
            return;
        }

        // The time system's concentration does the rest (no duration of its own)
        var effect = await EffectPortal.CreateChildAsync(
            Threa.Dal.Dto.EffectType.Concentration,
            effectName,
            (string?)null,
            (int?)null,
            behaviorState());
        effect.Source = "Player";
        effect.Description = description;

        if (Character == null) return;
        // The effect must actually take (only one concentration runs at a time); paid once it's on,
        // so a refusal costs nothing; out of combat nothing is paid
        if (!Character.Effects.AddEffect(effect))
        {
            errorMessage = $"{Character.Name} is already concentrating and can't start {doing}.";
            return;
        }
        if (InCombat)
            CombatService.PayAction(Character, cost);
        await NotifyCharacterChanged();

        successMessage = InCombat
            ? $"{started}. Cost: {(fatCost > 0 ? $"{apCost} AP, {fatCost} FAT" : $"{apCost} AP")}"
            : $"{started}. Free out of combat.";
    }
}
