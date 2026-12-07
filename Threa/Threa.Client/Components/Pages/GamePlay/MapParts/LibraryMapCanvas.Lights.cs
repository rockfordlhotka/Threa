using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Map;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Threa.Dal.Dto;

namespace Threa.Client.Components.Pages.GamePlay.MapParts;

// A library map's lights on its setup page (design/BATTLE_MAP.md "Placing and switching map lights
// (stage 12)"): the Light tool places, moves, aims, changes, switches and deletes the stored map's
// lights, each a MapLightEditor command (scenes already made from the map keep theirs).
public partial class LibraryMapCanvas
{
    [Microsoft.AspNetCore.Components.Inject] private IDataPortal<MapLightEditor> LightEditorPortal { get; set; } = default!;

    private LightEditorPanel? lightPanel;
    // The light being edited (a copy: the GM's unapplied changes), and whether it was on when picked
    private MapLightDto? selectedLight;
    private bool selectedLightStartOn;
    // ...and where it pointed (an edit sends a rotation only if the GM changed it)
    private double selectedLightStartRotation;

    private IReadOnlyList<(Guid Id, string Label)> MapLights =>
        (view?.Lights ?? []).Select(l => (l.Id, l.Label)).ToList();

    private async Task PushLightsAsync()
    {
        if (map == null || disposed)
            return;
        try
        {
            var editing = !Disabled && activeTool == "light-edit";
            await map.InvokeVoidAsync("setLights", (object)MapWallScript.LightsForCanvas(view?.Lights));
            await map.InvokeVoidAsync("setLightOptions", new { editLights = editing, selectedLightId = editing ? selectedLight?.Id : null });
        }
        catch (JSDisconnectedException)
        {
            // The circuit went away
        }
    }

    // After a fetch: the light being edited keeps the GM's unapplied changes; its place follows the stored one
    private void FollowSelectedLight()
    {
        if (selectedLight == null)
            return;
        if (view?.Lights?.FirstOrDefault(l => l.Id == selectedLight.Id) is not { } stored)
        {
            selectedLight = null;
            return;
        }
        selectedLight.Position = new MapPointDto { X = stored.X, Y = stored.Y };
        if (selectedLight.On == selectedLightStartOn)
            selectedLight.On = stored.On;
        selectedLightStartOn = stored.On;
        if (selectedLight.Rotation == selectedLightStartRotation)
            selectedLight.Rotation = stored.Rotation;
        selectedLightStartRotation = stored.Rotation;
    }

    private async Task SelectLightAsync(Guid? id)
    {
        selectedLight = id is { } lightId ? view?.Lights?.FirstOrDefault(l => l.Id == lightId)?.ToSettings() : null;
        selectedLightStartOn = selectedLight?.On ?? true;
        selectedLightStartRotation = selectedLight?.Rotation ?? 0;
        await PushLightsAsync();
        StateHasChanged();
    }

    private Task CloseLightAsync() => SelectLightAsync(null);

    /// <summary>The module: the GM clicked the map with the Light tool at (x, y) squares: a new light goes there.</summary>
    [JSInvokable]
    public async Task LightPlaced(double x, double y)
    {
        if (Disabled || lightPanel == null)
            return;
        var light = lightPanel.NewLightAt(x, y);
        MapLightEditor? result = null;
        if (await RunAsync(async () => result = await LightEditorPortal.ExecuteAsync(MapId, MapLightChange.Add(light)), "The light wasn't added") && result != null)
            await SelectLightAsync(result.LightId);
    }

    /// <summary>The module: the GM picked a light (null: none).</summary>
    [JSInvokable]
    public Task LightClicked(string? lightId) => SelectLightAsync(Guid.TryParse(lightId, out var id) ? id : null);

    /// <summary>The module: the GM dragged a light to (x, y) squares.</summary>
    [JSInvokable]
    public async Task LightMoved(string lightId, double x, double y)
    {
        if (Disabled || !Guid.TryParse(lightId, out var id)
            || !await RunAsync(() => LightEditorPortal.ExecuteAsync(MapId, MapLightChange.Move(id, x, y)), "The light wasn't moved"))
        {
            await PushLightsAsync();
            return;
        }
        if (selectedLight?.Id == id)
            selectedLight.Position = new MapPointDto { X = x, Y = y };
    }

    /// <summary>The module: the GM aimed a light's cone (degrees clockwise from up).</summary>
    [JSInvokable]
    public async Task LightAimed(string lightId, double rotation)
    {
        if (Disabled || !Guid.TryParse(lightId, out var id))
            return;
        if (await RunAsync(() => LightEditorPortal.ExecuteAsync(MapId, MapLightChange.Aim(id, rotation)), "The light wasn't aimed"))
        {
            if (selectedLight?.Id == id)
                selectedLight.Rotation = selectedLightStartRotation = MapLightChanges.Degrees(rotation);
        }
        else
        {
            await PushLightsAsync();
        }
    }

    private async Task ApplyLightAsync(MapLightDto settings)
    {
        if (selectedLight?.Id != settings.Id)
            return;
        var startedOn = selectedLightStartOn;
        var startedRotation = selectedLightStartRotation;
        if (await RunAsync(() => LightEditorPortal.ExecuteAsync(MapId, MapLightChange.Update(settings, startedOn, startedRotation)), "The light wasn't changed"))
        {
            selectedLightStartOn = settings.On;
            selectedLightStartRotation = settings.Rotation;
        }
    }

    private async Task DeleteLightAsync(Guid lightId)
    {
        if (await RunAsync(() => LightEditorPortal.ExecuteAsync(MapId, MapLightChange.Delete(lightId)), "The light wasn't deleted"))
            await CloseLightAsync();
    }

    // On a library map a light's on/off is one of its settings (scenes made from it start that way)
    private async Task SwitchLightAsync((Guid Id, bool On) change)
    {
        if (view?.Lights?.FirstOrDefault(l => l.Id == change.Id) is not { } stored)
            return;
        var settings = stored.ToSettings();
        settings.On = change.On;
        await RunAsync(() => LightEditorPortal.ExecuteAsync(MapId, MapLightChange.Update(settings, stored.On, stored.Rotation)), "The light wasn't switched");
    }
}
