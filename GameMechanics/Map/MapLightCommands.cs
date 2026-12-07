using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Csla;
using Csla.Core;
using Csla.Serialization.Mobile;
using GameMechanics.Messaging;
using GameMechanics.Security;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

// Map lights (design/BATTLE_MAP.md "Lighting", "Placing and switching map lights (stage 12)"): the GM's
// Light tool on a library map (MapLightEditor) and on a scene (SceneLightEditor) places, moves, aims,
// changes and deletes a document's lights; LightSetter switches a scene light on or off in place at
// the table (as DoorSetter sets a door), and a region trigger can do the same. Each editor change is a
// unit of work on the stored document, read, changed and saved with the version it was read at; the
// client sends a change, never a document, as the wall editor does.

/// <summary>The refusals of the light commands, for the user.</summary>
public static class LightMessages
{
    public const string LightGone = "That light is no longer there.";
    public const string NotForLights = "Lights go on the Lights layer, or an overlay, object or GM layer.";
    public static string TooManyLights => $"A map can have at most {MapLightChanges.MaxLights} lights.";
}

/// <summary>What a <see cref="MapLightChange"/> does.</summary>
public enum MapLightChangeKind
{
    /// <summary>A new light with the change's settings, where it says.</summary>
    Add,

    /// <summary>
    /// A light's settings: not where it is (<see cref="Move"/> owns that), and its on/off and rotation
    /// only if the GM changed them in the edit (<see cref="MapLightChange.OnEditStartedFrom"/>,
    /// <see cref="MapLightChange.RotationEditStartedFrom"/>).
    /// </summary>
    Update,

    /// <summary>A light dragged to (<see cref="MapLightChange.X"/>, <see cref="MapLightChange.Y"/>).</summary>
    Move,

    /// <summary>A cone aimed (<see cref="MapLightChange.Rotation"/>).</summary>
    Aim,

    Delete
}

/// <summary>
/// One change the GM's Light tool makes to a map document (the criterion of <see cref="MapLightEditor"/>
/// and <see cref="SceneLightEditor"/>), made with the factory methods. Positions and radii in squares,
/// rotation in degrees clockwise from up (as <see cref="MapLightDto"/> has them).
/// </summary>
public sealed class MapLightChange : IMobileObject
{
    public MapLightChangeKind Kind { get; set; }

    /// <summary>The light changed (empty when adding one).</summary>
    public Guid Id { get; set; }

    /// <summary>The layer it goes on (empty: where it was, or the Lights layer).</summary>
    public Guid LayerId { get; set; }

    public string Name { get; set; } = string.Empty;
    public double X { get; set; }
    public double Y { get; set; }
    public double BrightRadius { get; set; }
    public double DimRadius { get; set; }
    public string Color { get; set; } = "#FFFFFF";
    public double Angle { get; set; } = 360;
    public double Rotation { get; set; }
    public bool BlockedByWalls { get; set; } = true;
    public bool On { get; set; } = true;
    public bool Flicker { get; set; }

    /// <summary>Whether the light was on when the GM picked it to edit: an update changes the stored
    /// on/off only if the GM changed it, so it doesn't undo a switch made meanwhile.</summary>
    public bool OnEditStartedFrom { get; set; } = true;

    /// <summary>Where the light pointed when the GM picked it to edit: an update changes the stored
    /// rotation only if the GM changed it, so it doesn't undo an aim made meanwhile (the cone's handle).</summary>
    public double RotationEditStartedFrom { get; set; }

    /// <summary>A new light with <paramref name="settings"/>' settings, at its position, on its layer (empty: the Lights layer).</summary>
    public static MapLightChange Add(MapLightDto settings) => With(MapLightChangeKind.Add, settings, settings.On, settings.Rotation);

    /// <summary>A light's settings from an edited copy, and whether it was on and where it pointed when the edit started.</summary>
    public static MapLightChange Update(MapLightDto settings, bool onEditStartedFrom, double rotationEditStartedFrom) =>
        With(MapLightChangeKind.Update, settings, onEditStartedFrom, rotationEditStartedFrom);

    public static MapLightChange Move(Guid id, double x, double y) => new() { Kind = MapLightChangeKind.Move, Id = id, X = x, Y = y };
    public static MapLightChange Aim(Guid id, double rotation) => new() { Kind = MapLightChangeKind.Aim, Id = id, Rotation = rotation };
    public static MapLightChange Delete(Guid id) => new() { Kind = MapLightChangeKind.Delete, Id = id };

    private static MapLightChange With(MapLightChangeKind kind, MapLightDto s, bool onEditStartedFrom, double rotationEditStartedFrom) => new()
    {
        Kind = kind,
        Id = s.Id,
        LayerId = s.LayerId,
        Name = s.Name ?? string.Empty,
        X = s.Position.X,
        Y = s.Position.Y,
        BrightRadius = s.BrightRadius,
        DimRadius = s.DimRadius,
        Color = s.Color ?? "#FFFFFF",
        Angle = s.Angle,
        Rotation = s.Rotation,
        BlockedByWalls = s.BlockedByWalls,
        On = s.On,
        Flicker = s.Flicker,
        OnEditStartedFrom = onEditStartedFrom,
        RotationEditStartedFrom = rotationEditStartedFrom
    };

    public void GetState(SerializationInfo info)
    {
        info.AddValue(nameof(Kind), (int)Kind);
        info.AddValue(nameof(Id), Id);
        info.AddValue(nameof(LayerId), LayerId);
        info.AddValue(nameof(Name), Name);
        info.AddValue(nameof(X), X);
        info.AddValue(nameof(Y), Y);
        info.AddValue(nameof(BrightRadius), BrightRadius);
        info.AddValue(nameof(DimRadius), DimRadius);
        info.AddValue(nameof(Color), Color);
        info.AddValue(nameof(Angle), Angle);
        info.AddValue(nameof(Rotation), Rotation);
        info.AddValue(nameof(BlockedByWalls), BlockedByWalls);
        info.AddValue(nameof(On), On);
        info.AddValue(nameof(Flicker), Flicker);
        info.AddValue(nameof(OnEditStartedFrom), OnEditStartedFrom);
        info.AddValue(nameof(RotationEditStartedFrom), RotationEditStartedFrom);
    }

    public void SetState(SerializationInfo info)
    {
        Kind = (MapLightChangeKind)info.GetValue<int>(nameof(Kind));
        Id = info.GetValue<Guid>(nameof(Id));
        LayerId = info.GetValue<Guid>(nameof(LayerId));
        Name = info.GetValue<string>(nameof(Name)) ?? string.Empty;
        X = info.GetValue<double>(nameof(X));
        Y = info.GetValue<double>(nameof(Y));
        BrightRadius = info.GetValue<double>(nameof(BrightRadius));
        DimRadius = info.GetValue<double>(nameof(DimRadius));
        Color = info.GetValue<string>(nameof(Color)) ?? "#FFFFFF";
        Angle = info.GetValue<double>(nameof(Angle));
        Rotation = info.GetValue<double>(nameof(Rotation));
        BlockedByWalls = info.GetValue<bool>(nameof(BlockedByWalls));
        On = info.GetValue<bool>(nameof(On));
        Flicker = info.GetValue<bool>(nameof(Flicker));
        OnEditStartedFrom = info.GetValue<bool>(nameof(OnEditStartedFrom));
        RotationEditStartedFrom = info.GetValue<double>(nameof(RotationEditStartedFrom));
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
/// The changes the Light tool makes to a map document (a library map's or a scene's), in grid squares.
/// Pure: the commands load, call <see cref="Apply"/> and save. Values are kept in bounds: radii 0 to
/// <see cref="MaxRadius"/> squares with dim at least bright, a <c>#RRGGBB</c> color, a cone 1° to 360° wide,
/// a rotation in [0, 360), a position on the map, a name trimmed to <see cref="MaxNameLength"/>.
/// </summary>
public static partial class MapLightChanges
{
    /// <summary>The most lights a document holds.</summary>
    public const int MaxLights = 2000;

    /// <summary>The farthest a light reaches, in squares.</summary>
    public const double MaxRadius = 100;

    /// <summary>The most characters a light's name has.</summary>
    public const int MaxNameLength = 60;

    /// <summary>
    /// Makes <paramref name="change"/> on <paramref name="doc"/>: how much changed (0: nothing, the
    /// document needn't be saved), the light's id, and whether region triggers that named it were
    /// cleared (a deleted light). Throws <see cref="InvalidOperationException"/> (a message for the
    /// user) for a light that's gone, a layer that doesn't take lights, or too many lights.
    /// </summary>
    public static (int Changed, Guid LightId, bool TriggersCleared) Apply(MapDocumentDto doc, MapLightChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        switch (change.Kind)
        {
            case MapLightChangeKind.Add:
            {
                if (doc.Lights.Count >= MaxLights)
                    throw new InvalidOperationException(LightMessages.TooManyLights);
                var layer = LayerFor(doc, change.LayerId == Guid.Empty ? null : change.LayerId, null);
                var light = new MapLightDto { Id = Guid.NewGuid(), LayerId = layer.Id };
                Set(light, change);
                light.Position = OnMap(doc, change.X, change.Y);
                light.Rotation = Degrees(change.Rotation);
                light.On = change.On;
                doc.Lights.Add(light);
                return (1, light.Id, false);
            }
            case MapLightChangeKind.Update:
            {
                var light = Find(doc, change.Id);
                if (change.LayerId != Guid.Empty && change.LayerId != light.LayerId)
                    light.LayerId = LayerFor(doc, change.LayerId, light).Id;
                Set(light, change);
                // Switched meanwhile (LightSetter, a trigger) or aimed (the handle) and not by this edit:
                // that stays; where it is is Move's
                if (change.On != change.OnEditStartedFrom)
                    light.On = change.On;
                if (Degrees(change.Rotation) != Degrees(change.RotationEditStartedFrom))
                    light.Rotation = Degrees(change.Rotation);
                return (1, light.Id, false);
            }
            case MapLightChangeKind.Move:
            {
                var light = Find(doc, change.Id);
                // An imported light from before ImportedAt was kept: where the file put it is where it
                // is now, so a re-import still finds it once it's moved
                if (light.Imported && light.ImportedAt == null)
                    light.ImportedAt = new MapPointDto { X = light.Position.X, Y = light.Position.Y };
                light.Position = OnMap(doc, change.X, change.Y);
                return (1, light.Id, false);
            }
            case MapLightChangeKind.Aim:
            {
                var light = Find(doc, change.Id);
                light.Rotation = Degrees(change.Rotation);
                return (1, light.Id, false);
            }
            case MapLightChangeKind.Delete:
            {
                if (doc.Lights.RemoveAll(l => l.Id == change.Id) == 0)
                    return (0, change.Id, false);
                var cleared = false;
                foreach (var trigger in doc.Regions.SelectMany(r => r.Triggers).Where(t => t.LightId == change.Id))
                {
                    trigger.LightId = null;
                    cleared = true;
                }
                return (1, change.Id, cleared);
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(change));
        }
    }

    /// <summary>A rotation in degrees as stored: [0, 360) (0 for anything that isn't a number).</summary>
    public static double Degrees(double value)
    {
        if (!double.IsFinite(value))
            return 0;
        var d = Math.Round(value % 360, 3);
        if (d < 0)
            d += 360;
        return d >= 360 ? 0 : d;
    }

    /// <summary>A light radius in squares, within bounds (0 for anything that isn't a number).</summary>
    public static double Radius(double value) => double.IsFinite(value) ? Math.Round(Math.Clamp(value, 0, MaxRadius), 3) : 0;

    /// <summary>A cone's width: 1° to 360° (360 for anything that isn't a number, or 0).</summary>
    public static double Cone(double value) => !double.IsFinite(value) || value <= 0 || value >= 360 ? 360 : Math.Round(Math.Max(1, value), 1);

    /// <summary>A <c>#RRGGBB</c> color (upper case), or <paramref name="fallback"/>.</summary>
    public static string Color(string? value, string fallback) =>
        value != null && HexColor().IsMatch(value.Trim()) ? value.Trim().ToUpperInvariant() : fallback;

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex HexColor();

    // Everything but its id, layer, position, rotation, on/off and import flags
    private static void Set(MapLightDto light, MapLightChange change)
    {
        var name = (change.Name ?? string.Empty).Trim();
        light.Name = name.Length > MaxNameLength ? name[..MaxNameLength] : name;
        light.BrightRadius = Radius(change.BrightRadius);
        light.DimRadius = Math.Max(light.BrightRadius, Radius(change.DimRadius));
        light.Color = Color(change.Color, light.Color is { Length: > 0 } c ? Color(c, "#FFFFFF") : "#FFFFFF");
        light.Angle = Cone(change.Angle);
        light.BlockedByWalls = change.BlockedByWalls;
        light.Flicker = change.Flicker;
    }

    private static MapLightDto Find(MapDocumentDto doc, Guid id) =>
        doc.Lights.FirstOrDefault(l => l.Id == id) ?? throw new InvalidOperationException(LightMessages.LightGone);

    // The chosen layer if it takes lights; none chosen, the Lights layer (made if missing, hidden from
    // players: lights are never drawn, their effect is); a chosen layer that doesn't take them is refused
    private static MapLayerDto LayerFor(MapDocumentDto doc, Guid? chosen, MapLightDto? light)
    {
        if (chosen is { } id)
        {
            var layer = MapLayers.Find(doc, id) ?? throw new InvalidOperationException(LayerMessages.LayerGone);
            if (!MapLayers.HoldsLights(layer.Kind))
                throw new InvalidOperationException(LightMessages.NotForLights);
            return layer;
        }
        return MapLayers.LayerFor(doc, light?.LayerId, MapLayers.HoldsLights, MapLayerKind.Lights, "Lights", visibleIfNew: false);
    }

    // On the map, to a thousandth of a square
    private static MapPointDto OnMap(MapDocumentDto doc, double x, double y)
    {
        static double One(double value, int size) =>
            double.IsFinite(value) ? Math.Round(Math.Clamp(value, 0, Math.Max(size, 0)), 3) : 0;
        return new MapPointDto { X = One(x, doc.Grid.WidthSquares), Y = One(y, doc.Grid.HeightSquares) };
    }
}

/// <summary>
/// The Light tool on a library map (design/BATTLE_MAP.md "Placing and switching map lights (stage 12)"):
/// its owner (a game master) or an administrator places, moves, aims, changes or deletes a light.
/// Scenes already made from the map keep their own lights.
/// </summary>
[Serializable]
public class MapLightEditor : CommandBase<MapLightEditor>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(MapLightEditor), new MapAccessRule(Csla.Rules.AuthorizationActions.EditObject));
    }

    public static readonly PropertyInfo<int> ChangedProperty = RegisterProperty<int>(nameof(Changed));
    /// <summary>How many lights were added, changed or deleted.</summary>
    public int Changed
    {
        get => ReadProperty(ChangedProperty);
        private set => LoadProperty(ChangedProperty, value);
    }

    public static readonly PropertyInfo<Guid> LightIdProperty = RegisterProperty<Guid>(nameof(LightId));
    /// <summary>The light added or changed.</summary>
    public Guid LightId
    {
        get => ReadProperty(LightIdProperty);
        private set => LoadProperty(LightIdProperty, value);
    }

    [Execute]
    private async Task ExecuteAsync(int mapId, MapLightChange change, [Inject] IMapDal mapDal, [Inject] IUnitOfWork unitOfWork)
    {
        ArgumentNullException.ThrowIfNull(change);
        var (changed, lightId) = await unitOfWork.RunAsync(async () =>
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
            var (n, id, _) = MapLightChanges.Apply(map.Document, change);
            // Saved with the version it was read at, in the same unit of work
            if (n > 0)
                await mapDal.SaveMapAsync(map);
            return (n, id);
        });
        Changed = changed;
        LightId = lightId;
    }
}

/// <summary>
/// The Light tool on one of a table's scenes: the table's game master places, moves, aims, changes or
/// deletes the scene's own lights (the library map it came from doesn't change), then the table's map
/// views fetch their view again (<see cref="MapUpdateKind.VisionChanged"/>: what everyone sees may change).
/// </summary>
[Serializable]
public class SceneLightEditor : CommandBase<SceneLightEditor>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(SceneLightEditor), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    public static readonly PropertyInfo<int> ChangedProperty = RegisterProperty<int>(nameof(Changed));
    /// <summary>How many lights were added, changed or deleted.</summary>
    public int Changed
    {
        get => ReadProperty(ChangedProperty);
        private set => LoadProperty(ChangedProperty, value);
    }

    public static readonly PropertyInfo<Guid> LightIdProperty = RegisterProperty<Guid>(nameof(LightId));
    /// <summary>The light added or changed.</summary>
    public Guid LightId
    {
        get => ReadProperty(LightIdProperty);
        private set => LoadProperty(LightIdProperty, value);
    }

    [Execute]
    private async Task ExecuteAsync(Guid tableId, int sceneId, MapLightChange change,
        [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork, [Inject(AllowNull = true)] IMapUpdateService? updates)
    {
        ArgumentNullException.ThrowIfNull(change);
        var (changed, lightId, cleared) = await unitOfWork.RunAsync(async () =>
        {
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
            var result = MapLightChanges.Apply(scene.Document, change);
            if (result.Changed > 0)
                await sceneDal.SaveSceneDocumentAsync(scene);
            return result;
        });
        Changed = changed;
        LightId = lightId;
        if (changed > 0)
        {
            SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.VisionChanged, SceneId = sceneId });
            // A trigger that switched the deleted light doesn't any more: the GM's region editors fetch again
            if (cleared)
                SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.RegionsChanged, SceneId = sceneId });
        }
    }
}

/// <summary>
/// Switches a light on the table's active scene on or off at the table (design/BATTLE_MAP.md "Placing
/// and switching map lights (stage 12)"), the table's game master only. The state is the scene's own,
/// set in place (<see cref="ISceneDal.SetLightOnAsync"/>, as <see cref="DoorSetter"/> sets a door) without
/// moving the document's version; what everyone sees is worked out again
/// (<see cref="MapUpdateKind.VisionChanged"/>).
/// </summary>
[Serializable]
public class LightSetter : CommandBase<LightSetter>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(LightSetter), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    public static readonly PropertyInfo<bool> OnProperty = RegisterProperty<bool>(nameof(On));
    /// <summary>Whether the light is on afterwards.</summary>
    public bool On
    {
        get => ReadProperty(OnProperty);
        private set => LoadProperty(OnProperty, value);
    }

    [Execute]
    private async Task ExecuteAsync(Guid tableId, Guid lightId, bool on,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork,
        [Inject(AllowNull = true)] IMapUpdateService? updates)
    {
        var (sceneId, changed) = await unitOfWork.RunAsync(async () =>
        {
            var scene = await SceneCommand.ActiveSceneAsync(tableId, tableDal, sceneDal);
            var light = scene.Document.Lights.FirstOrDefault(l => l.Id == lightId)
                ?? throw new InvalidOperationException(LightMessages.LightGone);
            if (light.On == on)
                return (scene.Id, false);
            await sceneDal.SetLightOnAsync(scene.Id, lightId, on);
            return (scene.Id, true);
        });
        On = on;
        if (changed)
            SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.VisionChanged, SceneId = sceneId });
    }
}

/// <summary>
/// A document light as the GM's Light tool shows it (squares; rotation clockwise from up), with whether
/// it is in play (<see cref="MapLayers.InPlay(MapDocumentDto, Guid?)"/>: one on a hidden layer lights nothing).
/// Only ever in the GM's own view or a library map's.
/// </summary>
public sealed record MapLightInfo(Guid Id, Guid LayerId, string Name, double X, double Y, double BrightRadius, double DimRadius,
    string Color, double Angle, double Rotation, bool BlockedByWalls, bool On, bool Flicker, bool Imported, bool InPlay)
{
    /// <summary>A copy of its settings for the editor to change (<see cref="MapLightChange.Update"/>).</summary>
    public MapLightDto ToSettings() => new()
    {
        Id = Id,
        LayerId = LayerId,
        Name = Name,
        Position = new MapPointDto { X = X, Y = Y },
        BrightRadius = BrightRadius,
        DimRadius = DimRadius,
        Color = Color,
        Angle = Angle,
        Rotation = Rotation,
        BlockedByWalls = BlockedByWalls,
        On = On,
        Flicker = Flicker,
        Imported = Imported
    };

    /// <summary>How the GM tells it apart: its name, else where it is ("Light at (4, 7)").</summary>
    public string Label => Name is { Length: > 0 } ? Name : $"Light at ({MapMovement.M(X)}, {MapMovement.M(Y)})";

    /// <summary>A document's lights for the GM's Light tool.</summary>
    public static IReadOnlyList<MapLightInfo> For(MapDocumentDto doc) =>
        doc.Lights.Select(l => new MapLightInfo(l.Id, l.LayerId, l.Name ?? string.Empty, l.Position.X, l.Position.Y,
            l.BrightRadius, Math.Max(l.BrightRadius, l.DimRadius), MapLightChanges.Color(l.Color, "#FFFFFF"),
            l.Angle <= 0 ? 360 : l.Angle, l.Rotation, l.BlockedByWalls, l.On, l.Flicker, l.Imported, MapLayers.InPlay(doc, l.LayerId)))
            .ToList();

    /// <summary>A light's label in a document ("Brazier", or where it is), for a trigger's description.</summary>
    public static string LabelOf(MapLightDto light) => light.Name is { Length: > 0 } name
        ? name
        : $"at ({MapMovement.M(light.Position.X)}, {MapMovement.M(light.Position.Y)})";
}
