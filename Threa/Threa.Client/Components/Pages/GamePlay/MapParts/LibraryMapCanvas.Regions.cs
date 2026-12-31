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

// A library map's regions on its setup page (design/BATTLE_MAP.md "Built (stage 9)"): the stored
// map's regions (LibraryMapRegions) drawn by the canvas module, with the GM's region tools; every
// change is a MapRegionEditor command on the stored map (scenes already made from it keep theirs).
public partial class LibraryMapCanvas
{
    [Microsoft.AspNetCore.Components.Inject] private IDataPortal<LibraryMapRegions> RegionsPortal { get; set; } = default!;
    [Microsoft.AspNetCore.Components.Inject] private IDataPortal<MapRegionEditor> RegionEditorPortal { get; set; } = default!;

    private List<MapRegionDto> regions = [];
    private List<MapLayerDto> regionLayers = [];
    private MapRegionDto? selectedRegion;
    private MapRegionShape regionShape = MapRegionShape.Rectangle;

    private static bool IsEditTool(string tool) => tool.StartsWith("wall") || tool.StartsWith("region") || tool == "layer-edit" || tool == "light-edit";

    private IReadOnlyList<(Guid Id, string Label)> MapDoors =>
        (view?.Walls ?? Enumerable.Empty<MapWallInfo>()).Where(w => w.IsDoor)
            .Select(w => (w.Id, $"{MapWallChanges.DoorName(w.Kind)} at ({MapMovement.M((w.AX + w.BX) / 2)}, {MapMovement.M((w.AY + w.BY) / 2)})"))
            .ToList();

    private async Task LoadRegionsAsync()
    {
        var before = regions;
        try
        {
            var set = await RegionsPortal.FetchAsync(MapId);
            regions = set.Regions();
            regionLayers = set.Layers();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Loading map {MapId}'s regions failed", MapId);
            error = $"The regions couldn't be loaded: {UserErrors.Describe(ex)}";
        }
        if (selectedRegion is not { } selected)
            return;
        // Stored differently meanwhile (the setup screen, another page): the editor shows what is stored now.
        // Otherwise what the GM is typing there stays
        var stored = regions.FirstOrDefault(r => r.Id == selected.Id);
        if (stored == null)
            selectedRegion = null;
        else if (before.FirstOrDefault(r => r.Id == selected.Id) is not { } old || MapRegionJson.Serialize(old) != MapRegionJson.Serialize(stored))
            selectedRegion = MapRegionJson.Copy(stored);
    }

    private async Task PushRegionsAsync()
    {
        if (map == null || disposed)
            return;
        try
        {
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
                armed = r.Triggers.Count(t => t.Armed && t.When != MapTriggerWhen.Manual)
            }).ToArray());
            await map.InvokeVoidAsync("selectRegion", (object?)selectedRegion?.Id.ToString());
        }
        catch (JSDisconnectedException)
        {
            // The circuit went away
        }
    }

    /// <summary>The module: the GM drew a region (shape, x0, y0, ... in squares, a circle's radius in squares).</summary>
    [JSInvokable]
    public async Task RegionDrawn(string shape, double[] points, double radius)
    {
        if (Disabled || !Enum.TryParse<MapRegionShape>(shape, out var kind) || points == null)
            return;
        Guid id = Guid.Empty;
        if (await RunAsync(async () => id = (await RegionEditorPortal.ExecuteAsync(MapId, kind, points, radius)).RegionId, "The region wasn't added"))
            await SelectRegionAsync(id);
    }

    /// <summary>The module: the GM picked a region (null: none).</summary>
    [JSInvokable]
    public async Task RegionClicked(string? regionId) =>
        await SelectRegionAsync(Guid.TryParse(regionId, out var id) ? id : Guid.Empty);

    /// <summary>Shows a region on the map, with the region editor open on it (from the setup screen).</summary>
    public async Task ShowRegionAsync(Guid id)
    {
        if (Disabled || Held || busy)
            return;
        await SetToolAsync("region-select");
        await SelectRegionAsync(id);
        await root.FocusAsync();
    }

    private async Task SelectRegionAsync(Guid id)
    {
        selectedRegion = regions.FirstOrDefault(r => r.Id == id) is { } region ? MapRegionJson.Copy(region) : null;
        if (map != null)
            await map.InvokeVoidAsync("selectRegion", (object?)selectedRegion?.Id.ToString());
        StateHasChanged();
    }

    private async Task ApplyRegionAsync(MapRegionDto region)
    {
        var json = MapRegionJson.Serialize(region);
        if (await RunAsync(() => RegionEditorPortal.ExecuteAsync(MapId, json), "The region wasn't changed"))
            await SelectRegionAsync(region.Id);
    }

    private async Task DeleteRegionAsync(Guid regionId)
    {
        if (await RunAsync(() => RegionEditorPortal.ExecuteAsync(MapId, regionId), "The region wasn't deleted"))
            await CloseRegionAsync();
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
}
