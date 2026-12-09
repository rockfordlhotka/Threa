using System;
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

/// <summary>
/// An object token as the GM places or changes it (the criterion of <see cref="ObjectTokenEditor"/>;
/// design/BATTLE_MAP.md "Tokens": loot, a torch on the floor, a barricade). Position in squares, size
/// in meters, light radii in squares (0: no light).
/// </summary>
public sealed partial class ObjectTokenSpec : IMobileObject
{
    /// <summary>The token to change; empty to place a new one.</summary>
    public Guid Id { get; set; }

    /// <summary>Its name; empty for the item template's (or "Object").</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The layer it goes on (an Objects or GM layer); empty for the scene's first Objects layer, made if missing.</summary>
    public Guid LayerId { get; set; }

    /// <summary>The item template it stands for; 0 for none.</summary>
    public int ItemTemplateId { get; set; }

    /// <summary>Its own map image (uploaded through <see cref="MapImageService"/>); 0 for none (initials).</summary>
    public int ImageId { get; set; }

    /// <summary>Where a new token goes (its middle, squares); ignored when changing one (it moves with <see cref="TokenMover"/>).</summary>
    public double X { get; set; }
    public double Y { get; set; }

    /// <summary>Its footprint's diameter in meters.</summary>
    public double SizeMeters { get; set; } = 1.0;

    /// <summary>Hidden from players on its own (its layer may hide it too).</summary>
    public bool Hidden { get; set; }

    public double LightBrightRadius { get; set; }
    public double LightDimRadius { get; set; }
    public string LightColor { get; set; } = "#FFCC66";

    /// <summary>The light's cone width in degrees (stage 12); 360 lights all round.</summary>
    public double LightAngle { get; set; } = 360;

    /// <summary>The light flickers (fire; cosmetic).</summary>
    public bool LightFlicker { get; set; }

    /// <summary>The token's rotation, degrees clockwise from up: where its light's cone points (stage 12).</summary>
    public double Rotation { get; set; }

    /// <summary>The smallest and largest footprint, in meters.</summary>
    public const double MinSizeMeters = 0.2, MaxSizeMeters = 20;

    /// <summary>The farthest a token's light reaches, in squares.</summary>
    public const double MaxLightRadius = 100;

    /// <summary>The settings of a token the GM sees (to change it).</summary>
    public static ObjectTokenSpec From(SceneTokenInfo token) => new()
    {
        Id = token.Id,
        Name = token.Name ?? string.Empty,
        LayerId = token.LayerId ?? Guid.Empty,
        ItemTemplateId = token.ItemTemplateId ?? 0,
        ImageId = token.ImageId ?? 0,
        X = token.X,
        Y = token.Y,
        SizeMeters = token.SizeMeters,
        Hidden = token.Hidden,
        LightBrightRadius = token.Light?.BrightRadius ?? 0,
        LightDimRadius = token.Light?.DimRadius ?? 0,
        LightColor = token.Light?.Color ?? "#FFCC66",
        LightAngle = token.Light is { Angle: > 0 } lit ? lit.Angle : 360,
        LightFlicker = token.Light?.Flicker ?? false,
        Rotation = token.Rotation
    };

    /// <summary>The light it describes, or null for none (no radius); radii kept within bounds, dim at least bright, a cone 1° to 360°.</summary>
    public SceneTokenLightDto? ToLight()
    {
        static double Radius(double value) => double.IsFinite(value) ? Math.Round(Math.Clamp(value, 0, MaxLightRadius), 3) : 0;
        var bright = Radius(LightBrightRadius);
        var dim = Math.Max(bright, Radius(LightDimRadius));
        if (dim <= 0)
            return null;
        var color = HexColor().IsMatch(LightColor ?? string.Empty) ? LightColor!.ToUpperInvariant() : "#FFCC66";
        return new SceneTokenLightDto { BrightRadius = bright, DimRadius = dim, Color = color, Angle = MapLightChanges.Cone(LightAngle), Flicker = LightFlicker };
    }

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex HexColor();

    public void GetState(SerializationInfo info)
    {
        info.AddValue(nameof(Id), Id);
        info.AddValue(nameof(Name), Name);
        info.AddValue(nameof(LayerId), LayerId);
        info.AddValue(nameof(ItemTemplateId), ItemTemplateId);
        info.AddValue(nameof(ImageId), ImageId);
        info.AddValue(nameof(X), X);
        info.AddValue(nameof(Y), Y);
        info.AddValue(nameof(SizeMeters), SizeMeters);
        info.AddValue(nameof(Hidden), Hidden);
        info.AddValue(nameof(LightBrightRadius), LightBrightRadius);
        info.AddValue(nameof(LightDimRadius), LightDimRadius);
        info.AddValue(nameof(LightColor), LightColor);
        info.AddValue(nameof(LightAngle), LightAngle);
        info.AddValue(nameof(LightFlicker), LightFlicker);
        info.AddValue(nameof(Rotation), Rotation);
    }

    public void SetState(SerializationInfo info)
    {
        Id = info.GetValue<Guid>(nameof(Id));
        Name = info.GetValue<string>(nameof(Name)) ?? string.Empty;
        LayerId = info.GetValue<Guid>(nameof(LayerId));
        ItemTemplateId = info.GetValue<int>(nameof(ItemTemplateId));
        ImageId = info.GetValue<int>(nameof(ImageId));
        X = info.GetValue<double>(nameof(X));
        Y = info.GetValue<double>(nameof(Y));
        SizeMeters = info.GetValue<double>(nameof(SizeMeters));
        Hidden = info.GetValue<bool>(nameof(Hidden));
        LightBrightRadius = info.GetValue<double>(nameof(LightBrightRadius));
        LightDimRadius = info.GetValue<double>(nameof(LightDimRadius));
        LightColor = info.GetValue<string>(nameof(LightColor)) ?? "#FFCC66";
        LightAngle = info.GetValue<double>(nameof(LightAngle));
        LightFlicker = info.GetValue<bool>(nameof(LightFlicker));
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
/// The table's game master places an object token on the table's active scene, or changes one on any of
/// the table's scenes (design/BATTLE_MAP.md "Tokens", "Built (stage 6)"): its name (an item template's
/// by default), picture, size, layer (an Objects layer: it comes into and goes out of play with it; or
/// a GM layer, the GM's own marker), hidden on its own, and a light it gives (a torch; stage 12: a cone
/// pointing where the token's rotation does, and flicker). It is moved
/// and removed as any token is (<see cref="TokenMover"/>, <see cref="TokenRemover"/>; players never
/// move objects). The table's map views redraw (<see cref="MapUpdateKind.TokensChanged"/>).
/// </summary>
[Serializable]
public class ObjectTokenEditor : CommandBase<ObjectTokenEditor>
{
    public const string NotAnObject = "That token isn't an object.";
    public const string NotForObjects = "Objects go on an object layer or a GM layer.";
    public const string NoTemplate = "That item no longer exists.";

    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(ObjectTokenEditor), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    public static readonly PropertyInfo<Guid> TokenIdProperty = RegisterProperty<Guid>(nameof(TokenId));
    /// <summary>The token placed or changed.</summary>
    public Guid TokenId
    {
        get => ReadProperty(TokenIdProperty);
        private set => LoadProperty(TokenIdProperty, value);
    }

    [Execute]
    private async Task ExecuteAsync(Guid tableId, ObjectTokenSpec spec,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] IItemTemplateDal templateDal, [Inject] IMapImageDal imageDal,
        [Inject] IUnitOfWork unitOfWork, [Inject] ApplicationContext applicationContext, [Inject] ISceneExplorationDal explorationDal,
        [Inject(AllowNull = true)] SceneVisionCache? visionCache,
        [Inject(AllowNull = true)] IMapUpdateService? updates)
    {
        ArgumentNullException.ThrowIfNull(spec);
        int? imageId = spec.ImageId > 0 ? spec.ImageId : null;
        string? templateName = null;
        if (spec.ItemTemplateId > 0)
        {
            try
            {
                templateName = (await templateDal.GetTemplateAsync(spec.ItemTemplateId)).Name;
            }
            catch (NotFoundException)
            {
                throw new InvalidOperationException(NoTemplate);
            }
        }

        var sceneId = await unitOfWork.RunAsync(async () =>
        {
            SceneDto scene;
            SceneTokenDto token;
            var isNew = spec.Id == Guid.Empty;
            if (isNew)
            {
                scene = await SceneCommand.ActiveSceneAsync(tableId, tableDal, sceneDal);
                var (x, y) = SceneCommand.Clamp(scene, spec.X, spec.Y);
                token = new SceneTokenDto { SceneId = scene.Id, Kind = SceneTokenKind.Object, X = x, Y = y };
            }
            else
            {
                token = await sceneDal.GetTokenAsync(spec.Id) ?? throw new InvalidOperationException(SceneMessages.TokenGone);
                try
                {
                    scene = await sceneDal.GetSceneAsync(token.SceneId);
                }
                catch (NotFoundException)
                {
                    throw new InvalidOperationException(SceneMessages.TokenGone);
                }
                if (scene.TableId != tableId)
                    throw new InvalidOperationException(SceneMessages.TokenGone);
                if (token.Kind != SceneTokenKind.Object)
                    throw new InvalidOperationException(NotAnObject);
            }

            // A new picture must be one the GM may put on a map (they uploaded it, or own a map with
            // it); the picture a token already has stays, whoever uploaded it (hiding or renaming an
            // object isn't putting an image on a map)
            if (imageId is { } newImage && (isNew || token.ImageId != newImage))
            {
                var image = await imageDal.GetInfoAsync(newImage);
                if (image == null || !await AccessChecks.CanUseMapImageAsync(applicationContext, image))
                    throw new Csla.Security.SecurityException(LayerMessages.ImageNotAllowed);
            }

            // The chosen layer if it takes objects; none chosen, the first Objects layer in play (an
            // ambush prepared on a hidden one isn't where loot goes by default), made if there is
            // none, visible: what the GM places is meant to be seen unless hidden
            var doc = scene.Document;
            MapLayerDto layer;
            if (spec.LayerId != Guid.Empty)
            {
                layer = MapLayers.Find(doc, spec.LayerId) ?? throw new InvalidOperationException(LayerMessages.LayerGone);
                if (!MapLayers.HoldsObjects(layer.Kind))
                    throw new InvalidOperationException(NotForObjects);
            }
            else if (!isNew && MapLayers.Find(doc, token.LayerId) is { } current && MapLayers.HoldsObjects(current.Kind))
            {
                layer = current;
            }
            else
            {
                layer = doc.Layers.Where(l => l.Kind == MapLayerKind.Objects && MapLayers.InPlay(l)).OrderBy(l => l.Order).FirstOrDefault()
                    ?? new MapLayerDto
                    {
                        Id = Guid.NewGuid(),
                        Name = MapLayers.DefaultName(MapLayerKind.Objects),
                        Kind = MapLayerKind.Objects,
                        VisibleToPlayers = true,
                        Order = UniversalVtt.MaxOrder(doc) + 1
                    };
                if (!doc.Layers.Contains(layer))
                {
                    doc.Layers.Add(layer);
                    await sceneDal.SaveSceneDocumentAsync(scene);
                }
            }

            token.LayerId = layer.Id;
            token.ItemTemplateId = spec.ItemTemplateId > 0 ? spec.ItemTemplateId : null;
            token.ImageId = imageId;
            var name = (spec.Name ?? string.Empty).Trim();
            token.Name = name.Length > 0 ? (name.Length > 100 ? name[..100] : name) : templateName ?? "Object";
            token.SizeMeters = double.IsFinite(spec.SizeMeters) ? Math.Clamp(spec.SizeMeters, ObjectTokenSpec.MinSizeMeters, ObjectTokenSpec.MaxSizeMeters) : 1.0;
            // Stage 22: hidden again, what players' characters found of it by searching is forgotten
            if (!isNew && !token.Hidden && spec.Hidden)
                await SceneFinds.ForgetAsync(explorationDal, unitOfWork, visionCache, scene.Id, SceneFindKind.Token, [token.Id]);
            token.Hidden = spec.Hidden;
            token.Light = spec.ToLight();
            // Where its light's cone points (stage 12; stage 13's TokenTurner turns it on the map too)
            token.Rotation = MapLightChanges.Degrees(spec.Rotation);
            if (isNew)
                token = await sceneDal.AddTokenAsync(token);
            else
                await sceneDal.UpdateTokenAsync(token);
            TokenId = token.Id;
            return scene.Id;
        });
        SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.TokensChanged, SceneId = sceneId });
    }
}
