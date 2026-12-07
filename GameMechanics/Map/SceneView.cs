using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Security;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// A table's active scene as one viewer may see it (design/BATTLE_MAP.md "Server shape": fetched
/// <b>for a viewer</b>): its grid, scale and background, and the tokens the viewer may see. Readers
/// are the table's members (<see cref="AccessChecks.IsTableMemberAsync"/>). A player's view leaves
/// out the tokens of NPCs hidden from players (<c>Character.VisibleToPlayers</c>) and hidden object
/// tokens: the server never sends them. The table's GM (or an administrator) and its NPC agent see
/// every token. <see cref="HasScene"/> is false when the table has no active scene.
/// </summary>
[Serializable]
public class SceneView : ReadOnlyBase<SceneView>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(SceneView), new TableAccessRule(Csla.Rules.AuthorizationActions.GetObject, TableAccess.Member, criteriaIndex: 0));
    }

    public static readonly PropertyInfo<Guid> TableIdProperty = RegisterProperty<Guid>(nameof(TableId));
    public Guid TableId
    {
        get => GetProperty(TableIdProperty);
        private set => LoadProperty(TableIdProperty, value);
    }

    public static readonly PropertyInfo<int?> SceneIdProperty = RegisterProperty<int?>(nameof(SceneId));
    /// <summary>The active scene, or null when the table has none.</summary>
    public int? SceneId
    {
        get => GetProperty(SceneIdProperty);
        private set => LoadProperty(SceneIdProperty, value);
    }

    public bool HasScene => SceneId != null;

    public static readonly PropertyInfo<string?> NameProperty = RegisterProperty<string?>(nameof(Name));
    public string? Name
    {
        get => GetProperty(NameProperty);
        private set => LoadProperty(NameProperty, value);
    }

    public static readonly PropertyInfo<bool> IsGameMasterProperty = RegisterProperty<bool>(nameof(IsGameMaster));
    /// <summary>The viewer runs the table (its GM or an administrator): every token, all movable.</summary>
    public bool IsGameMaster
    {
        get => GetProperty(IsGameMasterProperty);
        private set => LoadProperty(IsGameMasterProperty, value);
    }

    public static readonly PropertyInfo<MapGridKind> GridKindProperty = RegisterProperty<MapGridKind>(nameof(GridKind));
    public MapGridKind GridKind
    {
        get => GetProperty(GridKindProperty);
        private set => LoadProperty(GridKindProperty, value);
    }

    public static readonly PropertyInfo<int> WidthSquaresProperty = RegisterProperty<int>(nameof(WidthSquares));
    public int WidthSquares
    {
        get => GetProperty(WidthSquaresProperty);
        private set => LoadProperty(WidthSquaresProperty, value);
    }

    public static readonly PropertyInfo<int> HeightSquaresProperty = RegisterProperty<int>(nameof(HeightSquares));
    public int HeightSquares
    {
        get => GetProperty(HeightSquaresProperty);
        private set => LoadProperty(HeightSquaresProperty, value);
    }

    public static readonly PropertyInfo<double> MetersPerSquareProperty = RegisterProperty<double>(nameof(MetersPerSquare));
    public double MetersPerSquare
    {
        get => GetProperty(MetersPerSquareProperty);
        private set => LoadProperty(MetersPerSquareProperty, value);
    }

    public static readonly PropertyInfo<string?> BackgroundUrlProperty = RegisterProperty<string?>(nameof(BackgroundUrl));
    /// <summary>
    /// The background image's URL (the authorized image endpoint), or empty for none. A player's
    /// view has it only from a Background layer visible to players.
    /// </summary>
    public string? BackgroundUrl
    {
        get => GetProperty(BackgroundUrlProperty);
        private set => LoadProperty(BackgroundUrlProperty, value);
    }

    public static readonly PropertyInfo<double> BackgroundXProperty = RegisterProperty<double>(nameof(BackgroundX));
    /// <summary>Where the background image lies, in squares (it may start left of or above the grid).</summary>
    public double BackgroundX
    {
        get => GetProperty(BackgroundXProperty);
        private set => LoadProperty(BackgroundXProperty, value);
    }

    public static readonly PropertyInfo<double> BackgroundYProperty = RegisterProperty<double>(nameof(BackgroundY));
    public double BackgroundY
    {
        get => GetProperty(BackgroundYProperty);
        private set => LoadProperty(BackgroundYProperty, value);
    }

    public static readonly PropertyInfo<double> BackgroundWidthProperty = RegisterProperty<double>(nameof(BackgroundWidth));
    public double BackgroundWidth
    {
        get => GetProperty(BackgroundWidthProperty);
        private set => LoadProperty(BackgroundWidthProperty, value);
    }

    public static readonly PropertyInfo<double> BackgroundHeightProperty = RegisterProperty<double>(nameof(BackgroundHeight));
    public double BackgroundHeight
    {
        get => GetProperty(BackgroundHeightProperty);
        private set => LoadProperty(BackgroundHeightProperty, value);
    }

    public static readonly PropertyInfo<bool> TokensLockedProperty = RegisterProperty<bool>(nameof(TokensLocked));
    /// <summary>The GM has locked token movement (players can't move theirs).</summary>
    public bool TokensLocked
    {
        get => GetProperty(TokensLockedProperty);
        private set => LoadProperty(TokensLockedProperty, value);
    }

    public static readonly PropertyInfo<bool> IsInCombatProperty = RegisterProperty<bool>(nameof(IsInCombat));
    /// <summary>The table is in combat: players' moves are metered by the round (stage 8).</summary>
    public bool IsInCombat
    {
        get => GetProperty(IsInCombatProperty);
        private set => LoadProperty(IsInCombatProperty, value);
    }

    public static readonly PropertyInfo<SceneTokenList?> TokensProperty = RegisterProperty<SceneTokenList?>(nameof(Tokens));
    /// <summary>The tokens this viewer may see.</summary>
    public SceneTokenList? Tokens
    {
        get => GetProperty(TokensProperty);
        private set => LoadProperty(TokensProperty, value);
    }

    public static readonly PropertyInfo<MapWallList?> WallsProperty = RegisterProperty<MapWallList?>(nameof(Walls));
    /// <summary>
    /// The walls and doors this viewer is sent: every one for the GM and the agent; for a player
    /// only the ordinary doors, a locked one shown as closed (<see cref="MapWallList"/>).
    /// </summary>
    public MapWallList? Walls
    {
        get => GetProperty(WallsProperty);
        private set => LoadProperty(WallsProperty, value);
    }

    [Fetch]
    private async Task FetchAsync(Guid tableId, [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal,
        [Inject] IChildDataPortal<SceneTokenList> tokenPortal, [Inject] IChildDataPortal<MapWallList> wallPortal,
        [Inject] ApplicationContext applicationContext)
    {
        var table = await tableDal.GetTableAsync(tableId);
        var isGm = await AccessChecks.IsTableGameMasterAsync(applicationContext, tableId);
        // The table's NPC agent runs its hidden NPCs too (it reads every character at its table)
        var seesAll = isGm || ThreaPrincipal.AgentTableId(applicationContext.User) == tableId;

        SceneDto? scene = null;
        if (table.ActiveSceneId is { } sceneId)
        {
            try
            {
                scene = await sceneDal.GetSceneAsync(sceneId);
            }
            catch (NotFoundException)
            {
                // Deleted meanwhile: no scene
            }
        }

        TableId = tableId;
        IsGameMaster = isGm;
        IsInCombat = table.IsInCombat;
        Name = scene?.Name ?? string.Empty;
        if (scene == null)
        {
            Tokens = tokenPortal.FetchChild(new List<SceneTokenDto>(), seesAll, isGm, false);
            Walls = wallPortal.FetchChild(new List<MapWallDto>(), seesAll);
            return;
        }
        Walls = wallPortal.FetchChild(scene.Document.Walls, seesAll);

        SceneId = scene.Id;
        var grid = scene.Document.Grid;
        GridKind = grid.Kind;
        WidthSquares = grid.WidthSquares;
        HeightSquares = grid.HeightSquares;
        MetersPerSquare = grid.MetersPerSquare;
        TokensLocked = scene.TokensLocked;
        if (BackgroundOf(scene.Document, seesAll) is { } background)
        {
            BackgroundUrl = MapImageService.UrlFor(background.ImageId);
            BackgroundX = background.X;
            BackgroundY = background.Y;
            BackgroundWidth = background.Width;
            BackgroundHeight = background.Height;
        }
        Tokens = tokenPortal.FetchChild(await sceneDal.GetTokensAsync(scene.Id), seesAll, isGm, scene.TokensLocked);
    }

    /// <summary>The background image's placement: the first image on the lowest Background layer.</summary>
    private static MapImagePlacementDto? BackgroundOf(MapDocumentDto doc, bool seesAll)
    {
        // A player's view only from a Background layer players see
        var layer = doc.Layers.Where(l => l.Kind == MapLayerKind.Background && (seesAll || l.VisibleToPlayers))
            .OrderBy(l => l.Order).FirstOrDefault();
        return layer == null ? null : doc.Images.FirstOrDefault(i => i.LayerId == layer.Id);
    }

    /// <summary>
    /// Whether players see image <paramref name="imageId"/> in a scene's document: it's placed on
    /// a layer visible to players (what <see cref="Security.AccessChecks.CanReadMapImageAsync"/>
    /// lets a player at the table download, on the table's active scene).
    /// </summary>
    public static bool PlayersSeeImage(MapDocumentDto doc, int imageId)
    {
        var visible = doc.Layers.Where(l => l.VisibleToPlayers).Select(l => l.Id).ToHashSet();
        return doc.Images.Any(i => i.ImageId == imageId && visible.Contains(i.LayerId));
    }

    /// <summary>
    /// Whether a viewer who doesn't see everything may see a token: not an NPC hidden from players,
    /// not a hidden object, not a token whose character is gone.
    /// </summary>
    public static bool PlayersSee(SceneTokenDto token) => token.Kind switch
    {
        SceneTokenKind.Character => token.Character is { } c && (!c.IsNpc || c.VisibleToPlayers),
        _ => !token.Hidden
    };
}

/// <summary>The tokens of a <see cref="SceneView"/>.</summary>
[Serializable]
public class SceneTokenList : ReadOnlyListBase<SceneTokenList, SceneTokenInfo>
{
    [FetchChild]
    private void Fetch(List<SceneTokenDto> tokens, bool seesAll, bool isGameMaster, bool locked,
        [Inject] IChildDataPortal<SceneTokenInfo> portal, [Inject] ApplicationContext applicationContext)
    {
        var user = applicationContext.User;
        using (LoadListMode)
        {
            foreach (var token in tokens)
            {
                if (!seesAll && !SceneView.PlayersSee(token))
                    continue;
                var mine = AccessChecks.IsOwnToken(user, token);
                Add(portal.FetchChild(token, mine, isGameMaster || mine && !locked));
            }
        }
    }
}

/// <summary>A token as a viewer sees it. Positions are its middle, in squares.</summary>
[Serializable]
public class SceneTokenInfo : ReadOnlyBase<SceneTokenInfo>
{
    public static readonly PropertyInfo<Guid> IdProperty = RegisterProperty<Guid>(nameof(Id));
    public Guid Id
    {
        get => GetProperty(IdProperty);
        private set => LoadProperty(IdProperty, value);
    }

    public static readonly PropertyInfo<SceneTokenKind> KindProperty = RegisterProperty<SceneTokenKind>(nameof(Kind));
    public SceneTokenKind Kind
    {
        get => GetProperty(KindProperty);
        private set => LoadProperty(KindProperty, value);
    }

    public static readonly PropertyInfo<int?> CharacterIdProperty = RegisterProperty<int?>(nameof(CharacterId));
    public int? CharacterId
    {
        get => GetProperty(CharacterIdProperty);
        private set => LoadProperty(CharacterIdProperty, value);
    }

    public static readonly PropertyInfo<string?> NameProperty = RegisterProperty<string?>(nameof(Name));
    public string? Name
    {
        get => GetProperty(NameProperty);
        private set => LoadProperty(NameProperty, value);
    }

    public static readonly PropertyInfo<string?> ImageUrlProperty = RegisterProperty<string?>(nameof(ImageUrl));
    /// <summary>The token's art: its own map image, else the character's portrait; null for none (initials).</summary>
    public string? ImageUrl
    {
        get => GetProperty(ImageUrlProperty);
        private set => LoadProperty(ImageUrlProperty, value);
    }

    public static readonly PropertyInfo<double> XProperty = RegisterProperty<double>(nameof(X));
    public double X
    {
        get => GetProperty(XProperty);
        private set => LoadProperty(XProperty, value);
    }

    public static readonly PropertyInfo<double> YProperty = RegisterProperty<double>(nameof(Y));
    public double Y
    {
        get => GetProperty(YProperty);
        private set => LoadProperty(YProperty, value);
    }

    public static readonly PropertyInfo<double> SizeMetersProperty = RegisterProperty<double>(nameof(SizeMeters));
    public double SizeMeters
    {
        get => GetProperty(SizeMetersProperty);
        private set => LoadProperty(SizeMetersProperty, value);
    }

    public static readonly PropertyInfo<bool> IsNpcProperty = RegisterProperty<bool>(nameof(IsNpc));
    public bool IsNpc
    {
        get => GetProperty(IsNpcProperty);
        private set => LoadProperty(IsNpcProperty, value);
    }

    public static readonly PropertyInfo<bool> HiddenFromPlayersProperty = RegisterProperty<bool>(nameof(HiddenFromPlayers));
    /// <summary>Players don't see it (only ever true in a view that sees everything: the GM's, the agent's).</summary>
    public bool HiddenFromPlayers
    {
        get => GetProperty(HiddenFromPlayersProperty);
        private set => LoadProperty(HiddenFromPlayersProperty, value);
    }

    public static readonly PropertyInfo<bool> IsMineProperty = RegisterProperty<bool>(nameof(IsMine));
    /// <summary>The viewer's own player character.</summary>
    public bool IsMine
    {
        get => GetProperty(IsMineProperty);
        private set => LoadProperty(IsMineProperty, value);
    }

    public static readonly PropertyInfo<bool> CanMoveProperty = RegisterProperty<bool>(nameof(CanMove));
    /// <summary>The viewer may move it now (the GM any; a player their own while movement isn't locked).</summary>
    public bool CanMove
    {
        get => GetProperty(CanMoveProperty);
        private set => LoadProperty(CanMoveProperty, value);
    }

    public static readonly PropertyInfo<double> MovedThisRoundProperty = RegisterProperty<double>(nameof(MovedThisRound));
    /// <summary>Meters it has moved this round (in combat; stage 8).</summary>
    public double MovedThisRound
    {
        get => GetProperty(MovedThisRoundProperty);
        private set => LoadProperty(MovedThisRoundProperty, value);
    }

    public static readonly PropertyInfo<TokenRoundSprint> RoundSprintProperty = RegisterProperty<TokenRoundSprint>(nameof(RoundSprint));
    /// <summary>The sprint its character took this round.</summary>
    public TokenRoundSprint RoundSprint
    {
        get => GetProperty(RoundSprintProperty);
        private set => LoadProperty(RoundSprintProperty, value);
    }

    public static readonly PropertyInfo<bool> RoundDifficultTerrainProperty = RegisterProperty<bool>(nameof(RoundDifficultTerrain));
    /// <summary>It has crossed difficult terrain this round (the round's limit is lower).</summary>
    public bool RoundDifficultTerrain
    {
        get => GetProperty(RoundDifficultTerrainProperty);
        private set => LoadProperty(RoundDifficultTerrainProperty, value);
    }

    /// <summary>How far it may move this round, in meters (<see cref="MapMovement.LimitMeters"/>;
    /// less once it has crossed difficult terrain, or when a move does).</summary>
    public int RoundLimitMeters => MapMovement.LimitMeters(RoundSprint, RoundDifficultTerrain);

    [FetchChild]
    private void Fetch(SceneTokenDto token, bool isMine, bool canMove)
    {
        MovedThisRound = token.MovedThisRound;
        RoundSprint = token.RoundSprint;
        RoundDifficultTerrain = token.RoundDifficultTerrain;
        Id = token.Id;
        Kind = token.Kind;
        CharacterId = token.CharacterId;
        Name = token.Character is { Name: { Length: > 0 } name } ? name : token.Name;
        ImageUrl = token.ImageId is { } imageId
            ? MapImageService.UrlFor(imageId)
            : string.IsNullOrWhiteSpace(token.Character?.ImageUrl) ? null : token.Character.ImageUrl;
        X = token.X;
        Y = token.Y;
        SizeMeters = token.SizeMeters > 0 ? token.SizeMeters : 1.0;
        IsNpc = token.Character?.IsNpc ?? false;
        HiddenFromPlayers = !SceneView.PlayersSee(token);
        IsMine = isMine;
        CanMove = canMove;
    }
}

/// <summary>A table's scenes, for its game master to put one up again or delete it.</summary>
[Serializable]
public class SceneList : ReadOnlyListBase<SceneList, SceneInfo>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(SceneList), new TableAccessRule(Csla.Rules.AuthorizationActions.GetObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    [Fetch]
    private async Task FetchAsync(Guid tableId, [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal,
        [Inject] IChildDataPortal<SceneInfo> portal)
    {
        var active = (await tableDal.GetTableAsync(tableId)).ActiveSceneId;
        var scenes = await sceneDal.GetScenesByTableAsync(tableId);
        using (LoadListMode)
        {
            foreach (var scene in scenes)
                Add(portal.FetchChild(scene, scene.Id == active));
        }
    }
}

/// <summary>A scene in <see cref="SceneList"/>.</summary>
[Serializable]
public class SceneInfo : ReadOnlyBase<SceneInfo>
{
    public static readonly PropertyInfo<int> IdProperty = RegisterProperty<int>(nameof(Id));
    public int Id
    {
        get => GetProperty(IdProperty);
        private set => LoadProperty(IdProperty, value);
    }

    public static readonly PropertyInfo<string?> NameProperty = RegisterProperty<string?>(nameof(Name));
    public string? Name
    {
        get => GetProperty(NameProperty);
        private set => LoadProperty(NameProperty, value);
    }

    public static readonly PropertyInfo<DateTime> CreatedAtProperty = RegisterProperty<DateTime>(nameof(CreatedAt));
    public DateTime CreatedAt
    {
        get => GetProperty(CreatedAtProperty);
        private set => LoadProperty(CreatedAtProperty, value);
    }

    public static readonly PropertyInfo<int> TokenCountProperty = RegisterProperty<int>(nameof(TokenCount));
    public int TokenCount
    {
        get => GetProperty(TokenCountProperty);
        private set => LoadProperty(TokenCountProperty, value);
    }

    public static readonly PropertyInfo<bool> IsActiveProperty = RegisterProperty<bool>(nameof(IsActive));
    public bool IsActive
    {
        get => GetProperty(IsActiveProperty);
        private set => LoadProperty(IsActiveProperty, value);
    }

    [FetchChild]
    private void Fetch(SceneSummaryDto scene, bool isActive)
    {
        Id = scene.Id;
        Name = scene.Name;
        CreatedAt = scene.CreatedAt;
        TokenCount = scene.TokenCount;
        IsActive = isActive;
    }
}
