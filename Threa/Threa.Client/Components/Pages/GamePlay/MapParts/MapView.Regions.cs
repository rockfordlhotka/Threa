using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Map;
using GameMechanics.Messaging;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Threa.Dal.Dto;
using Threa.Services;

namespace Threa.Client.Components.Pages.GamePlay.MapParts;

// The GM's regions on the map view (design/BATTLE_MAP.md "Built (stage 9)"): with EditRegions (the GM
// table's panel) the GM's view fetches the active scene's regions (SceneRegions: the GM's only;
// players are never sent regions) and draws them; the region tools draw, change and delete them
// (SceneRegionEditor) and fire a trigger by hand (TriggerFirer). Triggers' messages
// (MapUpdateKind.TriggerMessage) show on every viewer's map they are for. Stage 22: anyone else's view draws the
// trap regions they found by searching (SceneView.FoundRegions, outlines only). Every view draws the powers cast on
// places it is sent (SceneView.Places: POWERS.md "Built (stage 7)", the follow-up).
public partial class MapView
{
    /// <summary>The GM edits the scene's regions and triggers here (the GM table's panel).</summary>
    [Parameter]
    public bool EditRegions { get; set; }

    [Microsoft.AspNetCore.Components.Inject] private IDataPortal<SceneRegions> RegionsPortal { get; set; } = default!;
    [Microsoft.AspNetCore.Components.Inject] private IDataPortal<SceneRegionEditor> RegionEditorPortal { get; set; } = default!;
    [Microsoft.AspNetCore.Components.Inject] private IDataPortal<TriggerFirer> FirerPortal { get; set; } = default!;

    private static readonly (string Tool, string Icon, string Label)[] RegionTools =
    [
        ("region-draw", "bi-bounding-box-circles", "Draw regions"),
        ("region-select", "bi-pentagon", "Regions")
    ];

    // Not while the GM sees as a player (as walls): the map then shows what that player is drawn (their places and
    // found trap outlines)
    private bool CanEditRegions => EditRegions && view?.IsGameMaster == true && HasScene && view.ViewingAs == null;

    /// <summary>The tools this viewer gets: everyone's, and the wall, fog, region, layer (stage 6) and light (stage 12) tools for the GM where they edit.</summary>
    private IEnumerable<(string Tool, string Icon, string Label)> ToolList =>
        Tools.Concat(CanEditWalls ? WallTools : []).Concat(CanEditFog ? FogTools : []).Concat(CanEditRegions ? RegionTools : [])
            .Concat(CanEditWalls ? LayerTools : []).Concat(CanEditLights ? LightTools : []);

    private List<MapRegionDto> regions = [];
    private List<MapLayerDto> regionLayers = [];
    // Stage 24: the table's other scenes, where a trigger's stairs may go
    private List<SceneSummaryDto> otherScenes = [];
    private int? regionSceneId;
    private MapRegionDto? selectedRegion;
    private MapRegionShape regionShape = MapRegionShape.Rectangle;
    private bool regionBusy;
    // A trigger's message for this viewer, until dismissed
    private string? triggerMessage;

    private IReadOnlyList<(Guid Id, string Label)> SceneDoors =>
        (view?.Walls ?? Enumerable.Empty<MapWallInfo>()).Where(w => w.IsDoor)
            .Select(w => (w.Id, $"{MapWallChanges.DoorName(w.Kind)} at ({MapMovement.M((w.AX + w.BX) / 2)}, {MapMovement.M((w.AY + w.BY) / 2)})"))
            .ToList();

    // Whether the regions held are the stored ones of regionSceneId (fetched again only when they
    // changed: RegionsChanged, another scene, the GM's own region commands)
    private bool regionsLoaded;

    /// <summary>
    /// Draws the scene's regions (the GM's view where regions are edited; anyone else gets none),
    /// fetching them first with <paramref name="fetch"/>, or when none are held for the scene shown.
    /// </summary>
    private async Task PushRegionsAsync(bool fetch = false)
    {
        if (map == null || disposed)
            return;
        try
        {
            // Powers cast on places (POWERS.md "Built (stage 7)", the follow-up): a viewer is drawn those its view
            // carries (a player only where their side sees it), shape and label only; the GM where regions are
            // edited has them already as regions (named, with their triggers), so isn't drawn them twice
            await map.InvokeVoidAsync("setPlaces", (object)(CanEditRegions ? [] : view?.Places ?? []).Select(p => new
            {
                id = p.Id,
                shape = p.Shape.ToString(),
                points = p.Points.Select(q => new { x = q.X, y = q.Y }).ToArray(),
                radius = p.Radius,
                label = p.Label,
                darkness = p.Darkness
            }).ToArray());
            if (!CanEditRegions)
            {
                regions = [];
                regionLayers = [];
                selectedRegion = null;
                regionsLoaded = false;
                await map.InvokeVoidAsync("setRegionOptions", new { editRegions = false });
                // Stage 22: a player sees the outline of each trap region they found by searching (no name)
                await map.InvokeVoidAsync("setRegions", (object)(view?.FoundRegions ?? []).Select(r => new
                {
                    id = r.Id,
                    name = "",
                    shape = r.Shape.ToString(),
                    points = r.Points.Select(p => new { x = p.X, y = p.Y }).ToArray(),
                    radius = r.Radius,
                    terrain = "Normal",
                    darkness = false,
                    armed = 0,
                    found = true
                }).ToArray());
                return;
            }
            if (fetch || !regionsLoaded || regionSceneId != view?.SceneId)
            {
                try
                {
                    var set = await RegionsPortal.FetchAsync(TableId);
                    regions = set.Regions();
                    regionLayers = set.Layers();
                    otherScenes = set.OtherScenes();
                    regionSceneId = set.SceneId;
                    regionsLoaded = true;
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "Loading the regions failed at table {TableId}", TableId);
                    actionError = $"The regions couldn't be loaded: {UserErrors.Describe(ex)}";
                    regions = [];
                    regionsLoaded = false;
                }
            }
            // The region being edited: dropped when it's gone (the GM's unapplied changes stay otherwise)
            if (selectedRegion != null && regions.All(r => r.Id != selectedRegion.Id))
                selectedRegion = null;
            await map.InvokeVoidAsync("setRegionOptions", new { editRegions = true, shape = regionShape.ToString() });
            await map.InvokeVoidAsync("setRegions", (object)regions.Select(r => new
            {
                id = r.Id,
                name = r.Name,
                shape = r.Shape.ToString(),
                points = r.Points.Select(p => new { x = p.X, y = p.Y }).ToArray(),
                radius = r.Radius,
                terrain = r.Terrain.ToString(),
                darkness = r.Darkness,
                armed = r.Triggers.Count(t => t.Armed && !(t.OnceOnly && t.Fired) && t.When != MapTriggerWhen.Manual)
            }).ToArray());
            await map.InvokeVoidAsync("selectRegion", (object?)selectedRegion?.Id.ToString());
        }
        catch (JSDisconnectedException)
        {
            // The circuit went away
        }
    }

    /// <summary>A map update about regions or triggers; true when it was one.</summary>
    private async Task<bool> OnRegionUpdateAsync(MapUpdateMessage message)
    {
        switch (message.Kind)
        {
            case MapUpdateKind.RegionsChanged:
                // The GM's view fetches its regions again; a player's view with trap outlines it found (stage 22)
                // fetches the view again, which carries them as they are now
                if (CanEditRegions)
                {
                    await PushRegionsAsync(fetch: true);
                    StateHasChanged();
                }
                else if (view?.FoundRegions is { Count: > 0 } && message.SceneId == view.SceneId)
                    await ReloadAsync();
                return true;
            case MapUpdateKind.TriggerMessage:
                if (message.SceneId != view?.SceneId || string.IsNullOrEmpty(message.Text))
                    return true;
                if (message.TokenId is not { } tokenId)
                    triggerMessage = message.Text;
                else if (view?.IsGameMaster == true)
                    triggerMessage = $"To {view.Tokens?.FirstOrDefault(t => t.Id == tokenId)?.Name ?? "a token"}'s player: {message.Text}";
                else if (view?.Tokens?.FirstOrDefault(t => t.Id == tokenId)?.IsMine == true)
                    triggerMessage = message.Text;
                StateHasChanged();
                return true;
            default:
                return false;
        }
    }

    /// <summary>The module: the GM drew a region (shape, x0, y0, ... in squares, a circle's radius in squares).</summary>
    [JSInvokable]
    public async Task RegionDrawn(string shape, double[] points, double radius)
    {
        if (!CanEditRegions || view?.SceneId is not { } sceneId || !Enum.TryParse<MapRegionShape>(shape, out var kind) || points == null)
            return;
        Guid id = Guid.Empty;
        if (await RunRegionCommandAsync(async () => id = (await RegionEditorPortal.ExecuteAsync(TableId, sceneId, kind, points, radius)).RegionId, "The region wasn't added"))
            await SelectRegionAsync(id);
    }

    /// <summary>The module: the GM picked a region with the region tool (null: none).</summary>
    [JSInvokable]
    public async Task RegionClicked(string? regionId) =>
        await SelectRegionAsync(Guid.TryParse(regionId, out var id) ? id : Guid.Empty);

    private async Task SelectRegionAsync(Guid id)
    {
        selectedRegion = regions.FirstOrDefault(r => r.Id == id) is { } region ? MapRegionJson.Copy(region) : null;
        if (map != null)
            await map.InvokeVoidAsync("selectRegion", (object?)selectedRegion?.Id.ToString());
        StateHasChanged();
    }

    private async Task ApplyRegionAsync(MapRegionDto region)
    {
        if (regionSceneId is not { } sceneId)
            return;
        var json = MapRegionJson.Serialize(region);
        if (await RunRegionCommandAsync(() => RegionEditorPortal.ExecuteAsync(TableId, sceneId, json), "The region wasn't changed"))
            await SelectRegionAsync(region.Id);
    }

    private async Task DeleteRegionAsync(Guid regionId)
    {
        if (regionSceneId is not { } sceneId)
            return;
        if (await RunRegionCommandAsync(() => RegionEditorPortal.ExecuteAsync(TableId, sceneId, regionId), "The region wasn't deleted"))
            await CloseRegionAsync();
    }

    private async Task RearmRegionAsync(Guid regionId)
    {
        if (regionSceneId is not { } sceneId)
            return;
        if (await RunRegionCommandAsync(() => RegionEditorPortal.ExecuteAsync(TableId, sceneId, regionId, true), "The triggers weren't re-armed"))
            await SelectRegionAsync(regionId);
    }

    private async Task FireTriggerAsync((Guid RegionId, Guid TriggerId) which)
    {
        TriggerFirer? fired = null;
        if (!await RunRegionCommandAsync(async () => fired = await FirerPortal.ExecuteAsync(TableId, which.RegionId, which.TriggerId), "The trigger wasn't fired"))
            return;
        // A part that couldn't be done (Failed) shows as an error with what was done
        if (fired?.Failed == true)
            actionError = $"Fired: {fired.Done}.";
        else
            notice = string.IsNullOrEmpty(fired?.Done) ? "Fired: nothing to do (no one it is for is inside)." : $"Fired: {fired!.Done}.";
    }

    private async Task CloseRegionAsync()
    {
        selectedRegion = null;
        if (map != null)
            await map.InvokeVoidAsync("selectRegion", (object?)null);
    }

    private async Task SetRegionShapeAsync(MapRegionShape shape)
    {
        regionShape = shape;
        if (map != null)
            await map.InvokeVoidAsync("setRegionOptions", new { shape = shape.ToString() });
    }

    private async Task FinishRegionAsync()
    {
        if (map != null)
            await map.InvokeVoidAsync("finishRegion");
    }

    /// <summary>Runs a region command of the GM's, then fetches the regions again; a refusal is shown.</summary>
    private async Task<bool> RunRegionCommandAsync(Func<Task> command, string failed)
    {
        regionBusy = true;
        try
        {
            await command();
            await PushRegionsAsync(fetch: true);
            return true;
        }
        catch (Exception ex)
        {
            actionError = $"{failed}: {UserErrors.Describe(ex)}";
            return false;
        }
        finally
        {
            regionBusy = false;
            StateHasChanged();
        }
    }
}
