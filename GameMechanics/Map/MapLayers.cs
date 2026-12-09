using System;
using System.Collections.Generic;
using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// What a map document's layers mean for play (design/BATTLE_MAP.md "Layers", "Built (stage 6)"),
/// in one place: whatever reads a document's walls, lights, regions, art or object tokens for play
/// asks here.
/// <list type="bullet">
/// <item>An <b>Overlay</b> or <b>Objects</b> layer is <b>in play</b> while it's visible to players
/// (<see cref="MapLayerDto.VisibleToPlayers"/>): revealing it brings its art, object tokens, walls,
/// lights and regions into play together, and hiding it takes them out. Out of play they count for
/// nobody: its walls block no one's movement or sight (the GM's moves aren't checked anyway), its
/// lights light nothing, its regions don't trigger and its object tokens aren't seen. The GM still
/// sees what is on it, marked.</item>
/// <item>The structural layers (Background, Tokens, Walls, Lights, Regions) and the <b>GM</b> layers
/// are always in play: their <see cref="MapLayerDto.VisibleToPlayers"/> says only whether players are
/// drawn their art (the Walls layer is "never drawn; its effect is"). A GM layer is never shown to
/// players, but what is on it works: a trap region, an invisible wall.</item>
/// <item>An element on no layer, or on a layer the document doesn't have, is in play (documents made
/// before layers meant anything).</item>
/// </list>
/// </summary>
public static class MapLayers
{
    /// <summary>The most layers a document holds.</summary>
    public const int MaxLayers = 50;

    /// <summary>The most characters a layer's name has.</summary>
    public const int MaxNameLength = 60;

    /// <summary>The kinds the GM adds as many of as needed (the others are structural: one each).</summary>
    public static bool CanAdd(MapLayerKind kind) => kind is MapLayerKind.Overlay or MapLayerKind.Objects or MapLayerKind.Gm;

    /// <summary>The kinds the GM reveals and hides (<see cref="MapLayerDto.VisibleToPlayers"/> is whether they are in play).</summary>
    public static bool CanReveal(MapLayerKind kind) => kind is MapLayerKind.Overlay or MapLayerKind.Objects;

    /// <summary>The kinds placed art (overlay images) can go on.</summary>
    public static bool HoldsArt(MapLayerKind kind) => kind is MapLayerKind.Overlay or MapLayerKind.Objects or MapLayerKind.Gm;

    /// <summary>The kinds drawn walls can go on (the Walls layer, or a layer that comes and goes: rubble, a secret room).</summary>
    public static bool HoldsWalls(MapLayerKind kind) => kind is MapLayerKind.Walls or MapLayerKind.Overlay or MapLayerKind.Objects or MapLayerKind.Gm;

    /// <summary>The kinds the GM's lights can go on (stage 12: the Lights layer, or a layer that comes and goes: a lamp in the secret room).</summary>
    public static bool HoldsLights(MapLayerKind kind) => kind is MapLayerKind.Lights or MapLayerKind.Overlay or MapLayerKind.Objects or MapLayerKind.Gm;

    /// <summary>The kinds object tokens can go on (a GM layer's are the GM's markers).</summary>
    public static bool HoldsObjects(MapLayerKind kind) => kind is MapLayerKind.Objects or MapLayerKind.Gm;

    /// <summary>A document's layer by id, or null.</summary>
    public static MapLayerDto? Find(MapDocumentDto doc, Guid? layerId) =>
        layerId is { } id ? doc.Layers.FirstOrDefault(l => l.Id == id) : null;

    /// <summary>Whether what is on <paramref name="layer"/> is in play (null: no layer, in play).</summary>
    public static bool InPlay(MapLayerDto? layer) => layer == null || !CanReveal(layer.Kind) || layer.VisibleToPlayers;

    /// <summary>Whether what is on layer <paramref name="layerId"/> of <paramref name="doc"/> is in play.</summary>
    public static bool InPlay(MapDocumentDto doc, Guid? layerId) => InPlay(Find(doc, layerId));

    /// <summary>The ids of the document's layers that are out of play (hidden Overlay and Objects layers).</summary>
    public static HashSet<Guid> OutOfPlay(MapDocumentDto doc) =>
        doc.Layers.Where(l => !InPlay(l)).Select(l => l.Id).ToHashSet();

    /// <summary>The document's walls in play (geometry for movement, sight, light and cover).</summary>
    public static IEnumerable<MapWallDto> WallsInPlay(MapDocumentDto doc)
    {
        var outOfPlay = OutOfPlay(doc);
        return outOfPlay.Count == 0 ? doc.Walls : doc.Walls.Where(w => !outOfPlay.Contains(w.LayerId));
    }

    /// <summary>The document's lights in play.</summary>
    public static IEnumerable<MapLightDto> LightsInPlay(MapDocumentDto doc)
    {
        var outOfPlay = OutOfPlay(doc);
        return outOfPlay.Count == 0 ? doc.Lights : doc.Lights.Where(l => !outOfPlay.Contains(l.LayerId));
    }

    /// <summary>The document's regions in play (terrain, and stage 9's triggers).</summary>
    public static IEnumerable<MapRegionDto> RegionsInPlay(MapDocumentDto doc)
    {
        var outOfPlay = OutOfPlay(doc);
        return outOfPlay.Count == 0 ? doc.Regions : doc.Regions.Where(r => !outOfPlay.Contains(r.LayerId));
    }

    /// <summary>
    /// Whether players are drawn art on layer <paramref name="layerId"/> (and may download it): a layer
    /// the document has, not a GM layer, visible to players.
    /// </summary>
    public static bool ArtShownToPlayers(MapDocumentDto doc, Guid layerId) =>
        Find(doc, layerId) is { } layer && layer.Kind != MapLayerKind.Gm && layer.VisibleToPlayers;

    /// <summary>
    /// Whether players may see an object token on layer <paramref name="layerId"/> (its own
    /// <see cref="SceneTokenDto.Hidden"/> aside): in play, and not on a GM layer.
    /// </summary>
    public static bool ObjectShownToPlayers(MapDocumentDto doc, Guid? layerId) =>
        Find(doc, layerId) is not { } layer || layer.Kind != MapLayerKind.Gm && InPlay(layer);

    /// <summary>
    /// Whether players may be shown a document light on layer <paramref name="layerId"/> as a glow wherever it
    /// is (stage 23's whole map): in play, and not on a GM layer.
    /// </summary>
    public static bool LightShownToPlayers(MapDocumentDto doc, Guid layerId) =>
        Find(doc, layerId) is not { } layer || layer.Kind != MapLayerKind.Gm && InPlay(layer);

    /// <summary>Whether players may see and use a door on layer <paramref name="layerId"/>: in play, and not on a GM layer.</summary>
    public static bool DoorShownToPlayers(MapDocumentDto doc, Guid layerId) =>
        Find(doc, layerId) is not { } layer || layer.Kind != MapLayerKind.Gm && InPlay(layer);

    /// <summary>
    /// The layer something new goes on: <paramref name="chosen"/> when the document has it and its kind
    /// is one of <paramref name="allowed"/>; otherwise the lowest layer of <paramref name="fallback"/>,
    /// added (named <paramref name="name"/>, <paramref name="visibleIfNew"/>, drawn on top) if there is none.
    /// </summary>
    public static MapLayerDto LayerFor(MapDocumentDto doc, Guid? chosen, Func<MapLayerKind, bool> allowed,
        MapLayerKind fallback, string name, bool visibleIfNew)
    {
        if (Find(doc, chosen) is { } layer && allowed(layer.Kind))
            return layer;
        return UniversalVtt.Layer(doc, fallback, name, visibleIfNew, UniversalVtt.MaxOrder(doc) + 1);
    }

    /// <summary>The name a new layer of <paramref name="kind"/> gets when the GM gives none.</summary>
    public static string DefaultName(MapLayerKind kind) => kind switch
    {
        MapLayerKind.Overlay => "Overlay",
        MapLayerKind.Objects => "Objects",
        MapLayerKind.Gm => "GM notes",
        _ => kind.ToString()
    };

    /// <summary>A layer kind as the GM reads it.</summary>
    public static string KindName(MapLayerKind kind) => kind switch
    {
        MapLayerKind.Gm => "GM",
        _ => kind.ToString()
    };
}
