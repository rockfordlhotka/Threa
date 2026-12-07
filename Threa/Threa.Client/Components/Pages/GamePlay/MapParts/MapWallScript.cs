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
            cover = w.Cover.ToString()
        }).ToArray();
}
