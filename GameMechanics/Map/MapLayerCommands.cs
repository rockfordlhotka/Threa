using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using Csla.Core;
using Csla.Serialization.Mobile;
using GameMechanics.Messaging;
using GameMechanics.Security;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

// Layers (design/BATTLE_MAP.md "Layers", "Built (stage 6)"): the GM's layer list on a library map
// (MapLayerEditor) and on a scene (SceneLayerEditor) adds, renames, deletes and reorders layers, places
// art on them and pins notes; LayerRevealer reveals or hides a layer on the table's active scene (what
// a region trigger calls too, through SceneLayerReveal). What a hidden layer means for play is
// MapLayers'. Each change is a unit of work on the stored document, read, changed and saved with the
// version it was read at; the client sends a change, never a document.

/// <summary>The refusals of the layer commands, for the user.</summary>
public static class LayerMessages
{
    public const string LayerGone = "That layer is no longer there.";
    public const string SceneGone = "That map is no longer at the table.";
    public const string NotForTriggers = "That layer can't be revealed or hidden: only overlay and object layers are.";
    public const string ImageGone = "That picture is no longer on the map.";
    public const string NoteGone = "That note is no longer there.";
    public const string NotAddable = "Only overlay, object and GM layers can be added: the others are part of every map.";
    public const string NotDeletable = "That layer is part of every map: it can't be deleted.";
    public const string NotRevealable = "Only overlay and object layers are revealed and hidden: a GM layer is never shown to players, and the others are part of every map.";
    public const string NoName = "A layer needs a name.";
    public const string NoNoteText = "A note needs some text.";
    public const string NotForArt = "Pictures go on an overlay, object or GM layer.";
    public const string BackgroundArt = "The background is set on the map's setup page.";
    public const string ImageNotAllowed = "You can't use that image on a map.";
    public static string TooManyLayers => $"A map can have at most {MapLayers.MaxLayers} layers.";
    public static string TooManyImages => $"A map can have at most {MapLayerChanges.MaxImages} pictures.";
    public static string TooManyNotes => $"A map can have at most {MapLayerChanges.MaxNotes} notes.";
    public static string NameTooLong => $"A layer's name can be at most {MapLayers.MaxNameLength} characters.";
    public static string NoteTooLong => $"A note can be at most {MapLayerChanges.MaxNoteLength} characters.";
}

/// <summary>What a <see cref="MapLayerChange"/> does.</summary>
public enum MapLayerChangeKind
{
    AddLayer,
    RenameLayer,
    DeleteLayer,
    MoveLayer,
    SetLayerVisible,
    AddImage,
    UpdateImage,
    RemoveImage,
    AddNote,
    UpdateNote,
    DeleteNote
}

/// <summary>
/// One change the GM's layer list makes to a map document (the criterion of <see cref="MapLayerEditor"/>
/// and <see cref="SceneLayerEditor"/>), made with the factory methods. Positions and sizes in squares.
/// </summary>
public sealed class MapLayerChange : IMobileObject
{
    public MapLayerChangeKind Kind { get; set; }

    /// <summary>The layer, picture or note changed.</summary>
    public Guid Id { get; set; }

    /// <summary>The layer a picture or note goes on (empty: where it was, or the default).</summary>
    public Guid LayerId { get; set; }

    public MapLayerKind LayerKind { get; set; }

    /// <summary>A layer's name, or a note's text.</summary>
    public string Text { get; set; } = string.Empty;

    public bool Visible { get; set; }

    /// <summary>How far a layer moves in the drawing order: positive is up (drawn over more).</summary>
    public int Steps { get; set; }

    public int ImageId { get; set; }
    public double X { get; set; }
    public double Y { get; set; }

    /// <summary>A picture's size; 0 for its own size at the map's scale (adding one).</summary>
    public double Width { get; set; }
    public double Height { get; set; }

    /// <summary>Degrees clockwise.</summary>
    public double Rotation { get; set; }

    public static MapLayerChange AddLayer(MapLayerKind kind, string name) => new() { Kind = MapLayerChangeKind.AddLayer, LayerKind = kind, Text = name };
    public static MapLayerChange RenameLayer(Guid layerId, string name) => new() { Kind = MapLayerChangeKind.RenameLayer, Id = layerId, Text = name };
    public static MapLayerChange DeleteLayer(Guid layerId) => new() { Kind = MapLayerChangeKind.DeleteLayer, Id = layerId };
    public static MapLayerChange MoveLayer(Guid layerId, int steps) => new() { Kind = MapLayerChangeKind.MoveLayer, Id = layerId, Steps = steps };
    public static MapLayerChange SetLayerVisible(Guid layerId, bool visible) => new() { Kind = MapLayerChangeKind.SetLayerVisible, Id = layerId, Visible = visible };

    public static MapLayerChange AddImage(Guid layerId, int imageId, double x, double y, double width = 0, double height = 0) =>
        new() { Kind = MapLayerChangeKind.AddImage, LayerId = layerId, ImageId = imageId, X = x, Y = y, Width = width, Height = height };

    public static MapLayerChange UpdateImage(Guid id, Guid layerId, double x, double y, double width, double height, double rotation) =>
        new() { Kind = MapLayerChangeKind.UpdateImage, Id = id, LayerId = layerId, X = x, Y = y, Width = width, Height = height, Rotation = rotation };

    public static MapLayerChange RemoveImage(Guid id) => new() { Kind = MapLayerChangeKind.RemoveImage, Id = id };
    public static MapLayerChange AddNote(Guid layerId, double x, double y, string text) => new() { Kind = MapLayerChangeKind.AddNote, LayerId = layerId, X = x, Y = y, Text = text };
    public static MapLayerChange UpdateNote(Guid id, double x, double y, string text) => new() { Kind = MapLayerChangeKind.UpdateNote, Id = id, X = x, Y = y, Text = text };
    public static MapLayerChange DeleteNote(Guid id) => new() { Kind = MapLayerChangeKind.DeleteNote, Id = id };

    public void GetState(SerializationInfo info)
    {
        info.AddValue(nameof(Kind), (int)Kind);
        info.AddValue(nameof(Id), Id);
        info.AddValue(nameof(LayerId), LayerId);
        info.AddValue(nameof(LayerKind), (int)LayerKind);
        info.AddValue(nameof(Text), Text);
        info.AddValue(nameof(Visible), Visible);
        info.AddValue(nameof(Steps), Steps);
        info.AddValue(nameof(ImageId), ImageId);
        info.AddValue(nameof(X), X);
        info.AddValue(nameof(Y), Y);
        info.AddValue(nameof(Width), Width);
        info.AddValue(nameof(Height), Height);
        info.AddValue(nameof(Rotation), Rotation);
    }

    public void SetState(SerializationInfo info)
    {
        Kind = (MapLayerChangeKind)info.GetValue<int>(nameof(Kind));
        Id = info.GetValue<Guid>(nameof(Id));
        LayerId = info.GetValue<Guid>(nameof(LayerId));
        LayerKind = (MapLayerKind)info.GetValue<int>(nameof(LayerKind));
        Text = info.GetValue<string>(nameof(Text)) ?? string.Empty;
        Visible = info.GetValue<bool>(nameof(Visible));
        Steps = info.GetValue<int>(nameof(Steps));
        ImageId = info.GetValue<int>(nameof(ImageId));
        X = info.GetValue<double>(nameof(X));
        Y = info.GetValue<double>(nameof(Y));
        Width = info.GetValue<double>(nameof(Width));
        Height = info.GetValue<double>(nameof(Height));
        Rotation = info.GetValue<double>(nameof(Rotation));
    }

    public void GetChildren(SerializationInfo info, MobileFormatter formatter)
    {
        // No children
    }

    public void SetChildren(SerializationInfo info, MobileFormatter formatter)
    {
        // No children
    }
}

/// <summary>
/// The changes the layer list makes to a map document (a library map's or a scene's). Pure: the
/// commands load, check the picture may be used, call <see cref="Apply"/> and save.
/// </summary>
public static class MapLayerChanges
{
    /// <summary>The most pictures (the background included) a document places.</summary>
    public const int MaxImages = 200;

    /// <summary>The most notes a document holds.</summary>
    public const int MaxNotes = 500;

    /// <summary>The most characters a note has.</summary>
    public const int MaxNoteLength = 2000;

    /// <summary>
    /// Applies <paramref name="change"/> to <paramref name="doc"/>: how many things changed (0: nothing
    /// to do, e.g. something already gone deleted) and the id of what was added or changed. Throws
    /// <see cref="InvalidOperationException"/> (a message for the user) for a change that can't be made.
    /// A picture added without a size must be given one first (the commands use its own size).
    /// </summary>
    public static (int Changed, Guid Id) Apply(MapDocumentDto doc, MapLayerChange change)
    {
        switch (change.Kind)
        {
            case MapLayerChangeKind.AddLayer:
            {
                if (!MapLayers.CanAdd(change.LayerKind))
                    throw new InvalidOperationException(LayerMessages.NotAddable);
                if (doc.Layers.Count >= MapLayers.MaxLayers)
                    throw new InvalidOperationException(LayerMessages.TooManyLayers);
                var name = string.IsNullOrWhiteSpace(change.Text) ? MapLayers.DefaultName(change.LayerKind) : Name(change.Text);
                // A new layer starts hidden from players: the GM prepares it, then reveals it
                var layer = new MapLayerDto
                {
                    Id = Guid.NewGuid(),
                    Name = name,
                    Kind = change.LayerKind,
                    VisibleToPlayers = false,
                    Order = UniversalVtt.MaxOrder(doc) + 1
                };
                doc.Layers.Add(layer);
                return (1, layer.Id);
            }
            case MapLayerChangeKind.RenameLayer:
            {
                var layer = LayerOf(doc, change.Id);
                var name = Name(change.Text);
                if (layer.Name == name)
                    return (0, layer.Id);
                layer.Name = name;
                return (1, layer.Id);
            }
            case MapLayerChangeKind.DeleteLayer:
            {
                if (MapLayers.Find(doc, change.Id) is not { } layer)
                    return (0, change.Id);
                if (!MapLayers.CanAdd(layer.Kind))
                    throw new InvalidOperationException(LayerMessages.NotDeletable);
                // What is on it goes with it
                var goneWalls = doc.Walls.Where(w => w.LayerId == layer.Id).Select(w => w.Id).ToHashSet();
                var goneRegions = doc.Regions.Where(r => r.LayerId == layer.Id).Select(r => r.Id).ToHashSet();
                var goneLights = doc.Lights.Where(l => l.LayerId == layer.Id).Select(l => l.Id).ToHashSet();
                var removed = doc.Images.RemoveAll(i => i.LayerId == layer.Id)
                    + doc.Walls.RemoveAll(w => w.LayerId == layer.Id)
                    + doc.Lights.RemoveAll(l => l.LayerId == layer.Id)
                    + doc.Regions.RemoveAll(r => r.LayerId == layer.Id)
                    + doc.Notes.RemoveAll(n => n.LayerId == layer.Id);
                doc.Layers.Remove(layer);
                // And the other regions' triggers stop pointing at it, its doors, lights and regions
                foreach (var trigger in doc.Regions.SelectMany(r => r.Triggers))
                {
                    if (trigger.RevealLayerId == layer.Id)
                        trigger.RevealLayerId = null;
                    if (trigger.HideLayerId == layer.Id)
                        trigger.HideLayerId = null;
                    if (trigger.DoorId is { } door && goneWalls.Contains(door))
                        trigger.DoorId = null;
                    if (trigger.LightId is { } light && goneLights.Contains(light))
                        trigger.LightId = null;
                    if (trigger.MoveToRegionId is { } to && goneRegions.Contains(to))
                        trigger.MoveToRegionId = null;
                }
                return (1 + removed, layer.Id);
            }
            case MapLayerChangeKind.MoveLayer:
            {
                var layer = LayerOf(doc, change.Id);
                var ordered = doc.Layers.OrderBy(l => l.Order).ToList();
                var from = ordered.IndexOf(layer);
                var to = Math.Clamp(from + change.Steps, 0, ordered.Count - 1);
                if (to == from)
                    return (0, layer.Id);
                ordered.RemoveAt(from);
                ordered.Insert(to, layer);
                for (var i = 0; i < ordered.Count; i++)
                    ordered[i].Order = i;
                return (1, layer.Id);
            }
            case MapLayerChangeKind.SetLayerVisible:
                return (SetVisible(doc, change.Id, change.Visible) ? 1 : 0, change.Id);
            case MapLayerChangeKind.AddImage:
            {
                var layer = LayerOf(doc, change.LayerId);
                if (!MapLayers.HoldsArt(layer.Kind))
                    throw new InvalidOperationException(LayerMessages.NotForArt);
                if (doc.Images.Count >= MaxImages)
                    throw new InvalidOperationException(LayerMessages.TooManyImages);
                var image = new MapImagePlacementDto { Id = Guid.NewGuid(), LayerId = layer.Id, ImageId = change.ImageId };
                Place(doc, image, change);
                doc.Images.Add(image);
                return (1, image.Id);
            }
            case MapLayerChangeKind.UpdateImage:
            {
                var image = doc.Images.FirstOrDefault(i => i.Id == change.Id)
                    ?? throw new InvalidOperationException(LayerMessages.ImageGone);
                if (ReferenceEquals(image, MapLayerViews.Background(doc)))
                    throw new InvalidOperationException(LayerMessages.BackgroundArt);
                if (change.LayerId != Guid.Empty && change.LayerId != image.LayerId)
                {
                    var layer = LayerOf(doc, change.LayerId);
                    if (!MapLayers.HoldsArt(layer.Kind))
                        throw new InvalidOperationException(LayerMessages.NotForArt);
                    image.LayerId = layer.Id;
                }
                Place(doc, image, change);
                return (1, image.Id);
            }
            case MapLayerChangeKind.RemoveImage:
            {
                var image = doc.Images.FirstOrDefault(i => i.Id == change.Id);
                if (image == null)
                    return (0, change.Id);
                if (ReferenceEquals(image, MapLayerViews.Background(doc)))
                    throw new InvalidOperationException(LayerMessages.BackgroundArt);
                doc.Images.Remove(image);
                return (1, image.Id);
            }
            case MapLayerChangeKind.AddNote:
            {
                if (doc.Notes.Count >= MaxNotes)
                    throw new InvalidOperationException(LayerMessages.TooManyNotes);
                // Notes are the GM's: always on a GM layer (the chosen one, else the first, made if missing)
                var layer = MapLayers.LayerFor(doc, change.LayerId, k => k == MapLayerKind.Gm, MapLayerKind.Gm,
                    MapLayers.DefaultName(MapLayerKind.Gm), visibleIfNew: false);
                var note = new MapNoteDto { Id = Guid.NewGuid(), LayerId = layer.Id, Text = NoteText(change.Text), Position = OnMap(doc, change.X, change.Y) };
                doc.Notes.Add(note);
                return (1, note.Id);
            }
            case MapLayerChangeKind.UpdateNote:
            {
                var note = doc.Notes.FirstOrDefault(n => n.Id == change.Id)
                    ?? throw new InvalidOperationException(LayerMessages.NoteGone);
                note.Text = NoteText(change.Text);
                note.Position = OnMap(doc, change.X, change.Y);
                return (1, note.Id);
            }
            case MapLayerChangeKind.DeleteNote:
                return (doc.Notes.RemoveAll(n => n.Id == change.Id) > 0 ? 1 : 0, change.Id);
            default:
                throw new ArgumentOutOfRangeException(nameof(change));
        }
    }

    /// <summary>
    /// Reveals (<paramref name="visible"/>) or hides an Overlay or Objects layer: its art, object
    /// tokens, walls, lights and regions come into or go out of play together. False when it already
    /// was. Throws <see cref="InvalidOperationException"/> for a layer that isn't there or can't be revealed.
    /// </summary>
    public static bool SetVisible(MapDocumentDto doc, Guid layerId, bool visible)
    {
        var layer = LayerOf(doc, layerId);
        if (!MapLayers.CanReveal(layer.Kind))
            throw new InvalidOperationException(LayerMessages.NotRevealable);
        if (layer.VisibleToPlayers == visible)
            return false;
        layer.VisibleToPlayers = visible;
        return true;
    }

    /// <summary>
    /// What of a document players' views could show or feel, as a key to compare before and after a
    /// change: which revealable layers are visible, the art players are drawn (in order, with its
    /// place), and the walls, lights and regions in play. A change that leaves it alone (a GM's note,
    /// a hidden layer's art, a rename) needn't reload anyone else's map.
    /// </summary>
    public static string PlayersPart(MapDocumentDto doc)
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var key = new System.Text.StringBuilder();
        // A hidden layer counts for nothing: adding or deleting one changes nothing players see
        foreach (var layer in doc.Layers.Where(l => MapLayers.CanReveal(l.Kind) && l.VisibleToPlayers).OrderBy(l => l.Id))
            key.Append(culture, $"L{layer.Id:N}{(layer.VisibleToPlayers ? 1 : 0)}|");
        foreach (var art in MapLayerViews.Overlays(doc, seesAll: false))
            key.Append(culture, $"A{art.Id:N},{art.ImageId},{art.X:R},{art.Y:R},{art.Width:R},{art.Height:R},{art.Rotation:R}|");
        foreach (var wall in MapLayers.WallsInPlay(doc))
            key.Append(culture, $"W{wall.Id:N}|");
        foreach (var light in MapLayers.LightsInPlay(doc))
            key.Append(culture, $"S{light.Id:N}|");
        foreach (var region in MapLayers.RegionsInPlay(doc))
            key.Append(culture, $"R{region.Id:N}|");
        return key.ToString();
    }

    private static MapLayerDto LayerOf(MapDocumentDto doc, Guid layerId) =>
        MapLayers.Find(doc, layerId) ?? throw new InvalidOperationException(LayerMessages.LayerGone);

    private static string Name(string? text)
    {
        var name = (text ?? string.Empty).Trim();
        if (name.Length == 0)
            throw new InvalidOperationException(LayerMessages.NoName);
        if (name.Length > MapLayers.MaxNameLength)
            throw new InvalidOperationException(LayerMessages.NameTooLong);
        return name;
    }

    private static string NoteText(string? text)
    {
        var note = (text ?? string.Empty).Trim();
        if (note.Length == 0)
            throw new InvalidOperationException(LayerMessages.NoNoteText);
        if (note.Length > MaxNoteLength)
            throw new InvalidOperationException(LayerMessages.NoteTooLong);
        return note;
    }

    // A picture's place and size: at least a twentieth of a square, at most four times the map's
    // size, its top-left within a picture's width of the map
    private static void Place(MapDocumentDto doc, MapImagePlacementDto image, MapLayerChange change)
    {
        var grid = doc.Grid;
        var limit = 4.0 * Math.Max(1, Math.Max(grid.WidthSquares, grid.HeightSquares));
        static double Finite(double value, double fallback) => double.IsFinite(value) ? value : fallback;
        image.Width = Math.Round(Math.Clamp(Finite(change.Width, 1), 0.05, limit), 3);
        image.Height = Math.Round(Math.Clamp(Finite(change.Height, 1), 0.05, limit), 3);
        image.X = Math.Round(Math.Clamp(Finite(change.X, 0), -image.Width, Math.Max(grid.WidthSquares, 0)), 3);
        image.Y = Math.Round(Math.Clamp(Finite(change.Y, 0), -image.Height, Math.Max(grid.HeightSquares, 0)), 3);
        var rotation = Finite(change.Rotation, 0) % 360;
        image.Rotation = rotation < 0 ? rotation + 360 : rotation;
    }

    private static MapPointDto OnMap(MapDocumentDto doc, double x, double y)
    {
        static double One(double value, int size) =>
            double.IsFinite(value) ? Math.Round(Math.Clamp(value, 0, Math.Max(size, 0)), 3) : 0;
        return new MapPointDto { X = One(x, doc.Grid.WidthSquares), Y = One(y, doc.Grid.HeightSquares) };
    }

    /// <summary>
    /// Readies an <see cref="MapLayerChangeKind.AddImage"/> change: the picture must be one the caller
    /// may put on a map (<see cref="AccessChecks.CanUseMapImageAsync"/>: they uploaded it, or own a map
    /// with it), and without a size it gets its own (its pixels over the map's pixels per square).
    /// </summary>
    internal static async Task PrepareImageAsync(MapDocumentDto doc, MapLayerChange change, IMapImageDal imageDal, ApplicationContext applicationContext)
    {
        if (change.Kind != MapLayerChangeKind.AddImage)
            return;
        var image = await imageDal.GetInfoAsync(change.ImageId);
        if (image == null || !await AccessChecks.CanUseMapImageAsync(applicationContext, image))
            throw new Csla.Security.SecurityException(LayerMessages.ImageNotAllowed);
        if (change.Width <= 0 || change.Height <= 0 || !double.IsFinite(change.Width) || !double.IsFinite(change.Height))
        {
            var pps = doc.Grid.PixelsPerSquare > 0 ? doc.Grid.PixelsPerSquare : 100;
            change.Width = Math.Max(0.05, image.Width / pps);
            change.Height = Math.Max(0.05, image.Height / pps);
        }
    }
}

/// <summary>
/// The layer list on a library map: its owner (a game master) or an administrator adds, renames,
/// deletes and reorders layers, sets which are visible to players when the map is put up, places
/// pictures and pins notes. Scenes already made from the map keep their own layers.
/// </summary>
[Serializable]
public class MapLayerEditor : CommandBase<MapLayerEditor>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(MapLayerEditor), new MapAccessRule(Csla.Rules.AuthorizationActions.EditObject));
    }

    public static readonly PropertyInfo<int> ChangedProperty = RegisterProperty<int>(nameof(Changed));
    /// <summary>How many things changed (0: nothing to do).</summary>
    public int Changed
    {
        get => ReadProperty(ChangedProperty);
        private set => LoadProperty(ChangedProperty, value);
    }

    public static readonly PropertyInfo<Guid> IdProperty = RegisterProperty<Guid>(nameof(Id));
    /// <summary>The layer, picture or note added or changed.</summary>
    public Guid Id
    {
        get => ReadProperty(IdProperty);
        private set => LoadProperty(IdProperty, value);
    }

    [Execute]
    private async Task ExecuteAsync(int mapId, MapLayerChange change, [Inject] IMapDal mapDal, [Inject] IMapImageDal imageDal,
        [Inject] IUnitOfWork unitOfWork, [Inject] ApplicationContext applicationContext)
    {
        ArgumentNullException.ThrowIfNull(change);
        (Changed, Id) = await unitOfWork.RunAsync(async () =>
        {
            MapDto map;
            try
            {
                map = await mapDal.GetMapAsync(mapId);
            }
            catch (NotFoundException)
            {
                throw new InvalidOperationException(MapImportService.MapGoneMessage);
            }
            await MapLayerChanges.PrepareImageAsync(map.Document, change, imageDal, applicationContext);
            var result = MapLayerChanges.Apply(map.Document, change);
            // Saved with the version it was read at, in the same unit of work
            if (result.Changed > 0)
                await mapDal.SaveMapAsync(map);
            return result;
        });
    }
}

/// <summary>
/// The layer list on one of a table's scenes: the table's game master changes the scene's own layers,
/// art and notes (the library map it came from doesn't change), then the table's map views redraw
/// (<see cref="MapUpdateKind.LayersChanged"/>). Deleting a layer takes the object tokens on it too.
/// </summary>
[Serializable]
public class SceneLayerEditor : CommandBase<SceneLayerEditor>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(SceneLayerEditor), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    public static readonly PropertyInfo<int> ChangedProperty = RegisterProperty<int>(nameof(Changed));
    /// <summary>How many things changed (0: nothing to do).</summary>
    public int Changed
    {
        get => ReadProperty(ChangedProperty);
        private set => LoadProperty(ChangedProperty, value);
    }

    public static readonly PropertyInfo<Guid> IdProperty = RegisterProperty<Guid>(nameof(Id));
    /// <summary>The layer, picture or note added or changed.</summary>
    public Guid Id
    {
        get => ReadProperty(IdProperty);
        private set => LoadProperty(IdProperty, value);
    }

    [Execute]
    private async Task ExecuteAsync(Guid tableId, int sceneId, MapLayerChange change, [Inject] ISceneDal sceneDal, [Inject] IMapImageDal imageDal,
        [Inject] IUnitOfWork unitOfWork, [Inject] ApplicationContext applicationContext, [Inject(AllowNull = true)] IMapUpdateService? updates)
    {
        ArgumentNullException.ThrowIfNull(change);
        var forPlayers = false;
        var regionsChanged = false;
        (Changed, Id) = await unitOfWork.RunAsync(async () =>
        {
            forPlayers = false;
            regionsChanged = false;
            SceneDto scene;
            try
            {
                scene = await sceneDal.GetSceneAsync(sceneId);
            }
            catch (NotFoundException)
            {
                throw new InvalidOperationException(SceneMessages.SceneNotAtTable);
            }
            if (scene.TableId != tableId)
                throw new InvalidOperationException(SceneMessages.SceneNotAtTable);
            await MapLayerChanges.PrepareImageAsync(scene.Document, change, imageDal, applicationContext);
            var before = MapLayerChanges.PlayersPart(scene.Document);
            var regionsBefore = MapRegionJson.SerializeList(scene.Document.Regions);
            var placesBefore = ScenePlaces.Key(scene.Document);
            var result = MapLayerChanges.Apply(scene.Document, change);
            if (result.Changed == 0)
                return result;
            await sceneDal.SaveSceneDocumentAsync(scene);
            // Players are drawn powers' places (SceneView.Places): a layer change that takes one away reloads them too
            forPlayers = before != MapLayerChanges.PlayersPart(scene.Document) || placesBefore != ScenePlaces.Key(scene.Document);
            // A deleted layer's regions, and triggers that pointed at it (stage 9's editor reads them)
            regionsChanged = regionsBefore != MapRegionJson.SerializeList(scene.Document.Regions);
            // The object tokens on a deleted layer go with it
            if (change.Kind == MapLayerChangeKind.DeleteLayer)
            {
                foreach (var token in (await sceneDal.GetTokensAsync(scene.Id)).Where(t => t.Kind == SceneTokenKind.Object && t.LayerId == change.Id))
                {
                    await sceneDal.RemoveTokenAsync(token.Id);
                    forPlayers = true;
                }
            }
            return result;
        });
        Published = Changed > 0 && forPlayers;
        // Only a change players' views could show reloads every map view at the table (a GM's note,
        // a hidden layer's art or a rename doesn't); otherwise the GM's own view reloads itself
        if (Published)
            SceneCommand.Publish(updates, SceneLayerReveal.Message(tableId, sceneId));
        if (Changed > 0 && regionsChanged)
            SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.RegionsChanged, SceneId = sceneId });
    }

    public static readonly PropertyInfo<bool> PublishedProperty = RegisterProperty<bool>(nameof(Published));
    /// <summary>
    /// Whether the change was published to the table (<see cref="MapUpdateKind.LayersChanged"/>): it
    /// changed what players' views could show. Otherwise the caller's own view fetches itself again.
    /// </summary>
    public bool Published
    {
        get => ReadProperty(PublishedProperty);
        private set => LoadProperty(PublishedProperty, value);
    }
}

/// <summary>
/// Reveals a layer on a scene, or hides it, for a caller that has already been authorized (the table's
/// GM through <see cref="LayerRevealer"/>; stage 9's region triggers, run for the GM or automatically):
/// no authorization here. Run it inside a unit of work and publish <see cref="Message"/> after it.
/// </summary>
public static class SceneLayerReveal
{
    /// <summary>
    /// Sets layer <paramref name="layerId"/> of scene <paramref name="sceneId"/> visible to players or
    /// not (an Overlay or Objects layer: <see cref="MapLayerChanges.SetVisible"/>), saving the scene's
    /// document (so its vision is computed again). False when it already was. Throws
    /// <see cref="InvalidOperationException"/> for a scene or layer that isn't there or a layer that
    /// can't be revealed, and <see cref="ConcurrencyException"/> if the document changed since it was read
    /// (inside one unit of work it can't).
    /// </summary>
    public static async Task<bool> SetVisibleAsync(ISceneDal sceneDal, int sceneId, Guid layerId, bool visible)
    {
        SceneDto scene;
        try
        {
            scene = await sceneDal.GetSceneAsync(sceneId);
        }
        catch (NotFoundException)
        {
            throw new InvalidOperationException(LayerMessages.SceneGone);
        }
        if (!MapLayerChanges.SetVisible(scene.Document, layerId, visible))
            return false;
        await sceneDal.SaveSceneDocumentAsync(scene);
        return true;
    }

    /// <summary>The update the table's map views redraw on after a layer change.</summary>
    public static MapUpdateMessage Message(Guid tableId, int sceneId) =>
        new() { TableId = tableId, Kind = MapUpdateKind.LayersChanged, SceneId = sceneId };
}

/// <summary>
/// The table's game master reveals a layer of the active scene to the players, or hides it
/// (design/BATTLE_MAP.md "Layers": its art, object tokens, walls, lights and regions come into or go
/// out of play together; a roof hidden when the party goes in is the same in reverse). The table's
/// map views redraw (<see cref="MapUpdateKind.LayersChanged"/>).
/// </summary>
[Serializable]
public class LayerRevealer : CommandBase<LayerRevealer>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(LayerRevealer), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    public static readonly PropertyInfo<bool> ChangedProperty = RegisterProperty<bool>(nameof(Changed));
    /// <summary>Whether the layer changed (false: it already was so).</summary>
    public bool Changed
    {
        get => ReadProperty(ChangedProperty);
        private set => LoadProperty(ChangedProperty, value);
    }

    [Execute]
    private async Task ExecuteAsync(Guid tableId, Guid layerId, bool visible,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork,
        [Inject(AllowNull = true)] IMapUpdateService? updates)
    {
        var (sceneId, changed) = await unitOfWork.RunAsync(async () =>
        {
            var scene = await SceneCommand.ActiveSceneAsync(tableId, tableDal, sceneDal);
            return (scene.Id, await SceneLayerReveal.SetVisibleAsync(sceneDal, scene.Id, layerId, visible));
        });
        Changed = changed;
        if (changed)
            SceneCommand.Publish(updates, SceneLayerReveal.Message(tableId, sceneId));
    }
}
