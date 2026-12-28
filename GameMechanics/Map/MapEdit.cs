using System;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Security;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// A map in a GM's library (design/BATTLE_MAP.md "Map"): its name, grid and scale, ambient light
/// and background image. Only its owner (a game master) and administrators fetch, save or delete it.
/// </summary>
/// <remarks>
/// The stored document holds more than this object carries (layers, overlays, walls, lights,
/// regions, notes: later stages edit them). A save maps these properties over the stored document,
/// so what it doesn't carry survives, and is refused with a <see cref="ConcurrencyException"/> if the
/// map was saved elsewhere since this copy was loaded.
/// </remarks>
[Serializable]
public class MapEdit : BusinessBase<MapEdit>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(MapEdit), new IsStaffRule(Csla.Rules.AuthorizationActions.CreateObject));
        Csla.Rules.BusinessRules.AddRule(typeof(MapEdit), new MapAccessRule(Csla.Rules.AuthorizationActions.GetObject));
        Csla.Rules.BusinessRules.AddRule(typeof(MapEdit), new MapEditRule(Csla.Rules.AuthorizationActions.EditObject));
        Csla.Rules.BusinessRules.AddRule(typeof(MapEdit), new MapAccessRule(Csla.Rules.AuthorizationActions.DeleteObject));
    }

    public const int MaxSquares = 1000;

    public static readonly PropertyInfo<int> IdProperty = RegisterProperty<int>(nameof(Id));
    public int Id
    {
        get => GetProperty(IdProperty);
        private set => LoadProperty(IdProperty, value);
    }

    public static readonly PropertyInfo<int> OwnerPlayerIdProperty = RegisterProperty<int>(nameof(OwnerPlayerId));
    /// <summary>The game master who owns the map.</summary>
    public int OwnerPlayerId
    {
        get => GetProperty(OwnerPlayerIdProperty);
        private set => LoadProperty(OwnerPlayerIdProperty, value);
    }

    public static readonly PropertyInfo<int> VersionProperty = RegisterProperty<int>(nameof(Version));
    /// <summary>The stored version this object was loaded from.</summary>
    public int Version
    {
        get => GetProperty(VersionProperty);
        private set => LoadProperty(VersionProperty, value);
    }

    public static readonly PropertyInfo<string?> NameProperty = RegisterProperty<string?>(nameof(Name));
    [Required]
    [StringLength(100)]
    [Display(Name = "Map name")]
    public string? Name
    {
        get => GetProperty(NameProperty);
        set => SetProperty(NameProperty, value);
    }

    public static readonly PropertyInfo<DateTime> UpdatedAtProperty = RegisterProperty<DateTime>(nameof(UpdatedAt));
    public DateTime UpdatedAt
    {
        get => GetProperty(UpdatedAtProperty);
        private set => LoadProperty(UpdatedAtProperty, value);
    }

    public static readonly PropertyInfo<MapGridKind> GridKindProperty = RegisterProperty<MapGridKind>(nameof(GridKind));
    public MapGridKind GridKind
    {
        get => GetProperty(GridKindProperty);
        set => SetProperty(GridKindProperty, value);
    }

    public static readonly PropertyInfo<int> WidthSquaresProperty = RegisterProperty<int>(nameof(WidthSquares));
    [Range(1, MaxSquares)]
    [Display(Name = "Width (squares)")]
    public int WidthSquares
    {
        get => GetProperty(WidthSquaresProperty);
        set => SetProperty(WidthSquaresProperty, value);
    }

    public static readonly PropertyInfo<int> HeightSquaresProperty = RegisterProperty<int>(nameof(HeightSquares));
    [Range(1, MaxSquares)]
    [Display(Name = "Height (squares)")]
    public int HeightSquares
    {
        get => GetProperty(HeightSquaresProperty);
        set => SetProperty(HeightSquaresProperty, value);
    }

    public static readonly PropertyInfo<double> PixelsPerSquareProperty = RegisterProperty<double>(nameof(PixelsPerSquare));
    /// <summary>Background image pixels per grid square.</summary>
    [Range(4.0, 2000.0)]
    [Display(Name = "Pixels per square")]
    public double PixelsPerSquare
    {
        get => GetProperty(PixelsPerSquareProperty);
        set => SetProperty(PixelsPerSquareProperty, value);
    }

    public static readonly PropertyInfo<double> OffsetXProperty = RegisterProperty<double>(nameof(OffsetX));
    /// <summary>Background image pixels from its left edge to the grid's.</summary>
    public double OffsetX
    {
        get => GetProperty(OffsetXProperty);
        set => SetProperty(OffsetXProperty, value);
    }

    public static readonly PropertyInfo<double> OffsetYProperty = RegisterProperty<double>(nameof(OffsetY));
    /// <summary>Background image pixels from its top edge to the grid's.</summary>
    public double OffsetY
    {
        get => GetProperty(OffsetYProperty);
        set => SetProperty(OffsetYProperty, value);
    }

    public static readonly PropertyInfo<double> MetersPerSquareProperty = RegisterProperty<double>(nameof(MetersPerSquare));
    [Range(0.1, 1000.0)]
    [Display(Name = "Meters per square")]
    public double MetersPerSquare
    {
        get => GetProperty(MetersPerSquareProperty);
        set => SetProperty(MetersPerSquareProperty, value);
    }

    public static readonly PropertyInfo<double> AmbientLightProperty = RegisterProperty<double>(nameof(AmbientLight));
    /// <summary>0 dark .. 1 daylight.</summary>
    [Range(0.0, 1.0)]
    [Display(Name = "Ambient light")]
    public double AmbientLight
    {
        get => GetProperty(AmbientLightProperty);
        set => SetProperty(AmbientLightProperty, value);
    }

    public static readonly PropertyInfo<bool> BakedLightingProperty = RegisterProperty<bool>(nameof(BakedLighting));
    public bool BakedLighting
    {
        get => GetProperty(BakedLightingProperty);
        set => SetProperty(BakedLightingProperty, value);
    }

    public static readonly PropertyInfo<int?> BackgroundImageIdProperty = RegisterProperty<int?>(nameof(BackgroundImageId));
    /// <summary>The stored map image on the Background layer, if any.</summary>
    public int? BackgroundImageId
    {
        get => GetProperty(BackgroundImageIdProperty);
        private set => SetProperty(BackgroundImageIdProperty, value);
    }

    public static readonly PropertyInfo<int> BackgroundPixelWidthProperty = RegisterProperty<int>(nameof(BackgroundPixelWidth));
    /// <summary>The background image's width in pixels (0 with no image).</summary>
    public int BackgroundPixelWidth
    {
        get => GetProperty(BackgroundPixelWidthProperty);
        private set => LoadProperty(BackgroundPixelWidthProperty, value);
    }

    public static readonly PropertyInfo<int> BackgroundPixelHeightProperty = RegisterProperty<int>(nameof(BackgroundPixelHeight));
    /// <summary>The background image's height in pixels (0 with no image).</summary>
    public int BackgroundPixelHeight
    {
        get => GetProperty(BackgroundPixelHeightProperty);
        private set => LoadProperty(BackgroundPixelHeightProperty, value);
    }

    public static readonly PropertyInfo<bool> IsImportedProperty = RegisterProperty<bool>(nameof(IsImported));
    /// <summary>Whether a map file was imported into this map, which set its grid: the setup page keeps the
    /// grid's sizing boxes out of the way then.</summary>
    public bool IsImported
    {
        get => GetProperty(IsImportedProperty);
        private set => LoadProperty(IsImportedProperty, value);
    }

    /// <summary>Whether a value that lines the grid up on the image (its scale, offset or size) breaks a
    /// rule, so the map can't be saved until it is changed.</summary>
    public bool HasGridSizingError =>
        BrokenRulesCollection.Any(r => r.Severity == Csla.Rules.RuleSeverity.Error
            && r.Property is nameof(PixelsPerSquare) or nameof(OffsetX) or nameof(OffsetY) or nameof(WidthSquares) or nameof(HeightSquares));

    /// <summary>
    /// Puts a stored image (from <see cref="MapImageService.UploadAsync"/>) on the Background
    /// layer, and sizes the grid to cover it (<see cref="FitGridToImage"/>).
    /// </summary>
    public void SetBackgroundImage(int imageId, int pixelWidth, int pixelHeight)
    {
        if (pixelWidth <= 0 || pixelHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(pixelWidth), "The image's size is required.");
        BackgroundPixelWidth = pixelWidth;
        BackgroundPixelHeight = pixelHeight;
        BackgroundImageId = imageId;
        PlaceImage = true;
        FitGridToImage();
    }

    // Whether an image was set since the map was last saved: it is then placed again even when it is the
    // stored one (the same file uploaded again has the same id)
    public static readonly PropertyInfo<bool> PlaceImageProperty = RegisterProperty<bool>(nameof(PlaceImage));
    private bool PlaceImage
    {
        get => ReadProperty(PlaceImageProperty);
        set => SetProperty(PlaceImageProperty, value);
    }

    /// <summary>Takes the background image off the map.</summary>
    public void ClearBackgroundImage()
    {
        BackgroundPixelWidth = 0;
        BackgroundPixelHeight = 0;
        BackgroundImageId = null;
    }

    /// <summary>
    /// Sets the size in squares to what the background image covers from the grid's corner
    /// (image size less the offset, over the pixels per square, rounded up). No change without an image.
    /// </summary>
    public void FitGridToImage()
    {
        if (BackgroundImageId == null || PixelsPerSquare <= 0)
            return;
        WidthSquares = SquaresCovering(BackgroundPixelWidth - OffsetX, PixelsPerSquare);
        HeightSquares = SquaresCovering(BackgroundPixelHeight - OffsetY, PixelsPerSquare);
    }

    /// <summary>Whether the size in squares is what <see cref="FitGridToImage"/> would give (always
    /// true without an image): false once the GM has set it by hand.</summary>
    public bool SizeFitsImage =>
        BackgroundImageId == null || PixelsPerSquare <= 0
        || WidthSquares == SquaresCovering(BackgroundPixelWidth - OffsetX, PixelsPerSquare)
           && HeightSquares == SquaresCovering(BackgroundPixelHeight - OffsetY, PixelsPerSquare);

    private static int SquaresCovering(double pixels, double pixelsPerSquare) =>
        // Rounded first so 4000 / 100.0000001 doesn't become 41
        Math.Clamp((int)Math.Ceiling(Math.Round(pixels / pixelsPerSquare, 3)), 1, MaxSquares);

    /// <summary>Where the background image lies on the map, in squares: X, Y, width, height.</summary>
    public (double X, double Y, double Width, double Height) BackgroundPlacement =>
        PixelsPerSquare <= 0
            ? (0, 0, 0, 0)
            : (-OffsetX / PixelsPerSquare, -OffsetY / PixelsPerSquare,
               BackgroundPixelWidth / PixelsPerSquare, BackgroundPixelHeight / PixelsPerSquare);

    /// <summary>The map's size in meters.</summary>
    public (double Width, double Height) SizeInMeters => (WidthSquares * MetersPerSquare, HeightSquares * MetersPerSquare);

    [Create]
    [RunLocal]
    private void Create([Inject] ApplicationContext applicationContext)
    {
        var me = ThreaPrincipal.PlayerId(applicationContext.User)
            ?? throw new InvalidOperationException("User not authenticated");
        var defaults = new MapGridDto();
        using (BypassPropertyChecks)
        {
            OwnerPlayerId = me;
            Name = string.Empty;
            GridKind = defaults.Kind;
            WidthSquares = defaults.WidthSquares;
            HeightSquares = defaults.HeightSquares;
            PixelsPerSquare = defaults.PixelsPerSquare;
            OffsetX = defaults.OffsetX;
            OffsetY = defaults.OffsetY;
            MetersPerSquare = defaults.MetersPerSquare;
            AmbientLight = new MapDocumentDto().AmbientLight;
        }
        BusinessRules.CheckRules();
    }

    [Fetch]
    private async Task FetchAsync(int id, [Inject] IMapDal dal, [Inject] IMapImageDal imageDal)
    {
        var map = await dal.GetMapAsync(id);
        var doc = map.Document;
        var background = BackgroundOf(doc);
        var image = background == null ? null : await imageDal.GetInfoAsync(background.ImageId);
        using (BypassPropertyChecks)
        {
            Id = map.Id;
            OwnerPlayerId = map.OwnerPlayerId;
            Version = map.Version;
            Name = map.Name;
            UpdatedAt = map.UpdatedAt;
            GridKind = doc.Grid.Kind;
            WidthSquares = doc.Grid.WidthSquares;
            HeightSquares = doc.Grid.HeightSquares;
            PixelsPerSquare = doc.Grid.PixelsPerSquare;
            OffsetX = doc.Grid.OffsetX;
            OffsetY = doc.Grid.OffsetY;
            MetersPerSquare = doc.Grid.MetersPerSquare;
            AmbientLight = doc.AmbientLight;
            BakedLighting = doc.BakedLighting;
            // Maps imported before GridFromFile was kept are known by what the file put on them
            IsImported = doc.GridFromFile || doc.Walls.Any(w => w.Imported) || doc.Lights.Any(l => l.Imported) || doc.Regions.Any(r => r.Imported);
            // An image row deleted since leaves no background
            BackgroundImageId = image?.Id;
            BackgroundPixelWidth = image?.Width ?? 0;
            BackgroundPixelHeight = image?.Height ?? 0;
        }
        BusinessRules.CheckRules();
    }

    [Insert]
    private async Task InsertAsync([Inject] IMapDal dal, [Inject] IMapImageDal imageDal, [Inject] ApplicationContext applicationContext)
    {
        var map = new MapDto { OwnerPlayerId = OwnerPlayerId, Document = NewDocument() };
        await CheckBackgroundImageAsync(null, imageDal, applicationContext);
        ApplyTo(map);
        await dal.SaveMapAsync(map);
        using (BypassPropertyChecks)
        {
            Id = map.Id;
            Version = map.Version;
            UpdatedAt = map.UpdatedAt;
        }
    }

    [Update]
    private async Task UpdateAsync([Inject] IMapDal dal, [Inject] IMapImageDal imageDal, [Inject] ApplicationContext applicationContext)
    {
        // Over the stored copy, so what this object doesn't carry survives; the save checks the
        // version this object was loaded from
        var map = await dal.GetMapAsync(Id);
        await CheckBackgroundImageAsync(BackgroundOf(map.Document)?.ImageId, imageDal, applicationContext);
        ApplyTo(map);
        map.Version = Version;
        await dal.SaveMapAsync(map);
        using (BypassPropertyChecks)
        {
            Version = map.Version;
            UpdatedAt = map.UpdatedAt;
        }
    }

    [Delete]
    private async Task DeleteAsync(int id, [Inject] IMapDal dal)
    {
        // The map's images stay: other maps (and later scenes) may use them
        await dal.DeleteMapAsync(id);
    }

    /// <summary>
    /// A background image new to this map must exist and be one the caller may use (they uploaded
    /// it, or it is on another of their maps: seeing it on a table's scene isn't enough), so a map
    /// can't be used to reach someone else's image.
    /// </summary>
    private async Task CheckBackgroundImageAsync(int? storedImageId, IMapImageDal imageDal, ApplicationContext applicationContext)
    {
        if (BackgroundImageId is not { } imageId || imageId == storedImageId)
            return;
        var image = await imageDal.GetInfoAsync(imageId);
        if (image == null || !await AccessChecks.CanUseMapImageAsync(applicationContext, image))
            throw new Csla.Security.SecurityException("You can't use that image on a map.");
    }

    /// <summary>A new map's document: one Background layer.</summary>
    public static MapDocumentDto NewDocument() => new()
    {
        Layers =
        [
            new MapLayerDto { Id = Guid.NewGuid(), Name = "Background", Kind = MapLayerKind.Background, VisibleToPlayers = true, Order = 0 }
        ]
    };

    /// <summary>The background image's placement: the first image on the first Background layer.</summary>
    private static MapImagePlacementDto? BackgroundOf(MapDocumentDto doc) => MapImporting.BackgroundOf(doc);

    /// <summary>The stored document's background placement with the image and the grid it was placed
    /// for; null when the map has no background.</summary>
    private static StoredPlacement? StoredPlacementOf(MapDocumentDto doc)
    {
        var background = BackgroundOf(doc);
        return background == null
            ? null
            : new StoredPlacement(background.ImageId, doc.Grid.PixelsPerSquare, doc.Grid.OffsetX, doc.Grid.OffsetY,
                background.X, background.Y, background.Width, background.Height, background.Rotation);
    }

    private sealed record StoredPlacement(int ImageId, double PixelsPerSquare, double OffsetX, double OffsetY,
        double X, double Y, double Width, double Height, double Rotation);

    private void ApplyTo(MapDto map)
    {
        map.Name = (Name ?? string.Empty).Trim();
        var doc = map.Document;
        // Read before the grid is replaced: the background placement the stored document holds and
        // the image and grid it was placed for
        var stored = StoredPlacementOf(doc);
        doc.Grid = new MapGridDto
        {
            Kind = GridKind,
            WidthSquares = WidthSquares,
            HeightSquares = HeightSquares,
            PixelsPerSquare = PixelsPerSquare,
            OffsetX = OffsetX,
            OffsetY = OffsetY,
            MetersPerSquare = MetersPerSquare
        };
        doc.AmbientLight = AmbientLight;
        doc.BakedLighting = BakedLighting;

        var background = BackgroundOf(doc);
        if (BackgroundImageId is not { } imageId)
        {
            if (background != null)
                doc.Images.Remove(background);
            return;
        }
        if (background == null)
        {
            var layer = doc.Layers.Where(l => l.Kind == MapLayerKind.Background).OrderBy(l => l.Order).FirstOrDefault();
            if (layer == null)
            {
                layer = NewDocument().Layers[0];
                layer.Order = doc.Layers.Count == 0 ? 0 : doc.Layers.Min(l => l.Order) - 1;
                doc.Layers.Add(layer);
            }
            background = new MapImagePlacementDto { Id = Guid.NewGuid(), LayerId = layer.Id };
            doc.Images.Add(background);
        }
        // An import places the image at the scene's own size in squares, which is not exactly the
        // image's shape when the two differ; when no image was set and nothing about the grid changed since
        // the stored document, that placement stays as it is instead of being recomputed here
        var recomputed = stored == null
            || PlaceImage
            || stored.ImageId != imageId
            || stored.PixelsPerSquare != PixelsPerSquare
            || stored.OffsetX != OffsetX
            || stored.OffsetY != OffsetY;
        // The file's grid was made for the image this one replaces
        if (stored != null && stored.ImageId != imageId)
            doc.GridFromFile = false;
        var (x, y, width, height) = BackgroundPlacement;
        background.ImageId = imageId;
        background.X = recomputed ? x : stored!.X;
        background.Y = recomputed ? y : stored!.Y;
        background.Width = recomputed ? width : stored!.Width;
        background.Height = recomputed ? height : stored!.Height;
        background.Rotation = recomputed ? 0 : stored!.Rotation;
        LoadProperty(PlaceImageProperty, false);
    }
}
