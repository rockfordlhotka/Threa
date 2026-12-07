using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Map;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Threa.Dal.Dto;
using Threa.Services;

namespace Threa.Client.Components.Pages.GamePlay.MapParts;

// The GM's Light tool on the map view (design/BATTLE_MAP.md "Placing and switching map lights (stage 12)"):
// on the GM table's map (EditWalls, the GM's own view) the scene's lights are drawn as markers and the
// tool places (a click), moves (a drag), aims (a cone's handle), changes and deletes them through
// SceneLightEditor; the panel's list switches one on or off at the table (LightSetter). Players never
// get the lights' settings, only what they light (SceneView.Lights' glows).
public partial class MapView
{
    [Microsoft.AspNetCore.Components.Inject] private IDataPortal<SceneLightEditor> LightEditorPortal { get; set; } = default!;
    [Microsoft.AspNetCore.Components.Inject] private IDataPortal<LightSetter> LightSetterPortal { get; set; } = default!;

    private static readonly (string Tool, string Icon, string Label)[] LightTools =
    [
        ("light-edit", "bi-lightbulb", "Lights")
    ];

    private LightEditorPanel? lightPanel;
    // The light being edited (a copy: the GM's unapplied changes), its scene, and whether it was on when picked
    private MapLightDto? selectedLight;
    private int? selectedLightSceneId;
    private bool selectedLightStartOn;
    // ...and where it pointed (an edit sends a rotation only if the GM changed it)
    private double selectedLightStartRotation;

    private bool CanEditLights => CanEditWalls;

    private IReadOnlyList<(Guid Id, string Label)> SceneLights =>
        (view?.MapLights ?? []).Select(l => (l.Id, l.Label)).ToList();

    /// <summary>The lights as markers for the GM's Light tool (none for anyone else), and the tool's options.</summary>
    private async Task PushLightsAsync()
    {
        if (map == null || disposed)
            return;
        try
        {
            var editing = CanEditLights && activeTool == "light-edit";
            await map.InvokeVoidAsync("setLights", (object)MapWallScript.LightsForCanvas(CanEditLights ? view?.MapLights : null));
            await map.InvokeVoidAsync("setLightOptions", new { editLights = editing, selectedLightId = editing ? selectedLight?.Id : null });
        }
        catch (JSDisconnectedException)
        {
            // The circuit went away
        }
    }

    // The light being edited after a fetch: dropped when it's gone or another scene is up; otherwise the
    // GM's unapplied changes stay, its place follows the stored one (moved on the canvas), and an on/off
    // the GM hasn't touched follows the stored one (switched meanwhile)
    private void FollowSelectedLight()
    {
        if (selectedLight == null)
            return;
        var stored = view?.SceneId == selectedLightSceneId ? view?.MapLights?.FirstOrDefault(l => l.Id == selectedLight.Id) : null;
        if (stored == null)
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
        selectedLight = id is { } lightId ? view?.MapLights?.FirstOrDefault(l => l.Id == lightId)?.ToSettings() : null;
        selectedLightSceneId = view?.SceneId;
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
        if (!CanEditLights || view?.SceneId is not { } sceneId || lightPanel == null)
            return;
        var light = lightPanel.NewLightAt(x, y);
        SceneLightEditor? result = null;
        if (await RunWallCommandAsync(async () => result = await LightEditorPortal.ExecuteAsync(TableId, sceneId, MapLightChange.Add(light)), "The light wasn't added")
            && result != null)
        {
            // The update fetches the view; pick the new light once it's there
            await ReloadAsync();
            await SelectLightAsync(result.LightId);
        }
    }

    /// <summary>The module: the GM picked a light with the Light tool (null: none).</summary>
    [JSInvokable]
    public Task LightClicked(string? lightId) => SelectLightAsync(Guid.TryParse(lightId, out var id) ? id : null);

    /// <summary>The module: the GM dragged a light to (x, y) squares.</summary>
    [JSInvokable]
    public async Task LightMoved(string lightId, double x, double y)
    {
        if (!CanEditLights || view?.SceneId is not { } sceneId || !Guid.TryParse(lightId, out var id)
            || !await RunWallCommandAsync(() => LightEditorPortal.ExecuteAsync(TableId, sceneId, MapLightChange.Move(id, x, y)), "The light wasn't moved"))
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
        if (!CanEditLights || view?.SceneId is not { } sceneId || !Guid.TryParse(lightId, out var id))
            return;
        if (await RunWallCommandAsync(() => LightEditorPortal.ExecuteAsync(TableId, sceneId, MapLightChange.Aim(id, rotation)), "The light wasn't aimed"))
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
        if (selectedLightSceneId is not { } sceneId || selectedLight?.Id != settings.Id)
            return;
        var startedOn = selectedLightStartOn;
        var startedRotation = selectedLightStartRotation;
        if (await RunWallCommandAsync(() => LightEditorPortal.ExecuteAsync(TableId, sceneId, MapLightChange.Update(settings, startedOn, startedRotation)), "The light wasn't changed"))
        {
            selectedLightStartOn = settings.On;
            selectedLightStartRotation = settings.Rotation;
        }
    }

    private async Task DeleteLightAsync(Guid lightId)
    {
        if (selectedLightSceneId is not { } sceneId)
            return;
        if (await RunWallCommandAsync(() => LightEditorPortal.ExecuteAsync(TableId, sceneId, MapLightChange.Delete(lightId)), "The light wasn't deleted"))
            await CloseLightAsync();
    }

    // At the table, in place: the scene's version doesn't move, so an edit open meanwhile still applies
    private Task SwitchLightAsync((Guid Id, bool On) change) =>
        RunWallCommandAsync(() => LightSetterPortal.ExecuteAsync(TableId, change.Id, change.On), change.On ? "The light wasn't turned on" : "The light wasn't turned off");
}
