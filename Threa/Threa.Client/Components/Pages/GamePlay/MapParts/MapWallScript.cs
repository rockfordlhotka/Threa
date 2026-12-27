using System.Collections.Generic;
using System.Linq;
using GameMechanics.Map;

namespace Threa.Client.Components.Pages.GamePlay.MapParts;

/// <summary>The walls a viewer was sent, as the map canvas module (threa-map.js setWalls) takes them.</summary>
internal static class MapWallScript
{
    public static object[] ForCanvas(IEnumerable<MapWallInfo>? walls) =>
        (walls ?? []).Select(w => (object)new
        {
            id = w.Id,
            ax = w.AX,
            ay = w.AY,
            bx = w.BX,
            by = w.BY,
            kind = w.Kind.ToString(),
            doorState = w.DoorState.ToString(),
            direction = w.Direction.ToString(),
            move = w.Move.ToString(),
            sight = w.Sight.ToString(),
            light = w.Light.ToString(),
            cover = w.Cover.ToString(),
            // Stage 6: a wall on a hidden overlay is drawn faded (the GM's view)
            inPlay = w.InPlay
        }).ToArray();

    /// <summary>The art on a viewer's other layers, as the canvas module (threa-map.js setOverlays) takes it.</summary>
    public static object[] OverlaysForCanvas(IEnumerable<MapOverlayInfo>? overlays) =>
        (overlays ?? []).Select(o => (object)new
        {
            id = o.Id,
            url = o.Url,
            x = o.X,
            y = o.Y,
            width = o.Width,
            height = o.Height,
            rotation = o.Rotation,
            hiddenFromPlayers = o.HiddenFromPlayers
        }).ToArray();

    /// <summary>The GM's document lights (stage 12), as the canvas module (threa-map.js setLights) takes them: squares, rotation clockwise from up.</summary>
    public static object[] LightsForCanvas(IEnumerable<MapLightInfo>? lights) =>
        (lights ?? []).Select(l => (object)new
        {
            id = l.Id,
            name = l.Label,
            x = l.X,
            y = l.Y,
            brightRadius = l.BrightRadius,
            dimRadius = l.DimRadius,
            color = l.Color,
            angle = l.Angle,
            rotation = l.Rotation,
            on = l.On,
            flicker = l.Flicker,
            blockedByWalls = l.BlockedByWalls,
            inPlay = l.InPlay
        }).ToArray();

    /// <summary>The GM's notes, as the canvas module (threa-map.js setNotes) takes them.</summary>
    public static object[] NotesForCanvas(IEnumerable<MapNoteInfo>? notes) =>
        (notes ?? []).Select(n => (object)new { id = n.Id, x = n.X, y = n.Y, text = n.Text, inPlay = n.InPlay }).ToArray();
}
