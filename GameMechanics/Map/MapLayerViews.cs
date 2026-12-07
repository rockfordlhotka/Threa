using System;
using System.Collections.Generic;
using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// A layer as the GM's layer list shows it (design/BATTLE_MAP.md "Built (stage 6)"): what it is, whether
/// players see it and whether what is on it is in play (<see cref="MapLayers.InPlay(MapLayerDto?)"/>),
/// and how much is on it.
/// </summary>
public sealed record MapLayerInfo(Guid Id, string Name, MapLayerKind Kind, bool VisibleToPlayers, int Order, bool InPlay,
    int Images, int Walls, int Lights, int Regions, int Notes, int Objects)
{
    /// <summary>The GM adds, deletes and reveals layers of this kind (the others are structural).</summary>
    public bool CanDelete => MapLayers.CanAdd(Kind);

    /// <summary>The GM reveals and hides it (an Overlay or Objects layer).</summary>
    public bool CanReveal => MapLayers.CanReveal(Kind);

    /// <summary>How much is on it, for the list ("2 images, 4 walls").</summary>
    public string Contents
    {
        get
        {
            var parts = new List<string>();
            void Add(int count, string one) { if (count > 0) parts.Add(count == 1 ? $"1 {one}" : $"{count} {one}s"); }
            Add(Images, "image");
            Add(Objects, "object");
            Add(Walls, "wall");
            Add(Lights, "light");
            Add(Regions, "region");
            Add(Notes, "note");
            return parts.Count == 0 ? "empty" : string.Join(", ", parts);
        }
    }
}

/// <summary>
/// A piece of art placed on a layer (not the background), in squares. <see cref="HiddenFromPlayers"/>
/// is only ever true in a view that sees everything (the GM's, the agent's, a library map's owner's).
/// </summary>
public sealed record MapOverlayInfo(Guid Id, Guid LayerId, int ImageId, string Url, double X, double Y, double Width, double Height,
    double Rotation, bool HiddenFromPlayers);

/// <summary>A GM's note (a pin), in squares; <see cref="InPlay"/> is false on a hidden layer.</summary>
public sealed record MapNoteInfo(Guid Id, Guid LayerId, double X, double Y, string Text, bool InPlay);

/// <summary>Builds the layer, art and note lists of a document for a viewer.</summary>
public static class MapLayerViews
{
    /// <summary>The document's layers, bottom first, with what is on them (<paramref name="tokens"/>: a scene's object tokens).</summary>
    public static IReadOnlyList<MapLayerInfo> Layers(MapDocumentDto doc, IReadOnlyCollection<SceneTokenDto> tokens) =>
        doc.Layers.OrderBy(l => l.Order).Select(l => new MapLayerInfo(l.Id, l.Name, l.Kind, l.VisibleToPlayers, l.Order,
            MapLayers.InPlay(l),
            doc.Images.Count(i => i.LayerId == l.Id),
            doc.Walls.Count(w => w.LayerId == l.Id),
            doc.Lights.Count(x => x.LayerId == l.Id),
            doc.Regions.Count(r => r.LayerId == l.Id),
            doc.Notes.Count(n => n.LayerId == l.Id),
            tokens.Count(t => t.Kind == SceneTokenKind.Object && t.LayerId == l.Id))).ToList();

    /// <summary>
    /// The art on the document's layers except its background (<see cref="Background"/>), bottom first
    /// (by layer, then as placed). <paramref name="seesAll"/>: every piece, marked; otherwise only
    /// what players are drawn (<see cref="MapLayers.ArtShownToPlayers"/>).
    /// </summary>
    public static IReadOnlyList<MapOverlayInfo> Overlays(MapDocumentDto doc, bool seesAll)
    {
        var background = Background(doc);
        var order = doc.Layers.ToDictionary(l => l.Id, l => l.Order);
        return doc.Images
            .Select((image, index) => (image, index))
            .Where(p => !ReferenceEquals(p.image, background) && order.ContainsKey(p.image.LayerId))
            .Select(p => (p.image, p.index, shown: MapLayers.ArtShownToPlayers(doc, p.image.LayerId)))
            .Where(p => seesAll || p.shown)
            .OrderBy(p => order[p.image.LayerId]).ThenBy(p => p.index)
            .Select(p => new MapOverlayInfo(p.image.Id, p.image.LayerId, p.image.ImageId, MapImageService.UrlFor(p.image.ImageId),
                p.image.X, p.image.Y, p.image.Width, p.image.Height, p.image.Rotation, !p.shown))
            .ToList();
    }

    /// <summary>The GM's notes (never for anyone else).</summary>
    public static IReadOnlyList<MapNoteInfo> Notes(MapDocumentDto doc) =>
        doc.Notes.Select(n => new MapNoteInfo(n.Id, n.LayerId, n.Position.X, n.Position.Y, n.Text, MapLayers.InPlay(doc, n.LayerId))).ToList();

    /// <summary>The background placement: the first image on the lowest Background layer (as <see cref="SceneView"/> draws it).</summary>
    public static MapImagePlacementDto? Background(MapDocumentDto doc)
    {
        var layer = doc.Layers.Where(l => l.Kind == MapLayerKind.Background).OrderBy(l => l.Order).FirstOrDefault();
        return layer == null ? null : doc.Images.FirstOrDefault(i => i.LayerId == layer.Id);
    }
}
