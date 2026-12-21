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
/// Stage 5 (design/BATTLE_MAP.md "Built (stage 5)"): a player is sent only the tokens their
/// characters (or, with Shared vision, the party's) see now (<see cref="SceneVisibility"/>), the
/// doors they have seen, their <see cref="Fog"/> with its last-seen markers, and the lights that
/// light what they see; the GM gets everything with the party's fog as a tint, and can fetch the view
/// as a character or the party (a second criterion: the GM only).
/// </summary>
[Serializable]
public class SceneView : ReadOnlyBase<SceneView>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(SceneView), new SceneViewRule());
    }

    /// <summary>
    /// The table's members (<see cref="TableAccessRule"/>, <see cref="TableAccess.Member"/>); seeing it
    /// as a character (a second criterion) only its game master or an administrator.
    /// </summary>
    private sealed class SceneViewRule : Csla.Rules.AuthorizationRuleAsync
    {
        private readonly TableAccessRule _member = new(Csla.Rules.AuthorizationActions.GetObject, TableAccess.Member, criteriaIndex: 0);

        public SceneViewRule() : base(Csla.Rules.AuthorizationActions.GetObject)
        {
            CacheResult = false;
        }

        protected override async Task ExecuteAsync(Csla.Rules.IAuthorizationContext context, System.Threading.CancellationToken ct)
        {
            if (Criterion.TryGet<int>(context, 1, out _))
                context.HasPermission = Criterion.TryGet<Guid>(context, 0, out var tableId)
                    && await AccessChecks.IsTableGameMasterAsync(context.ApplicationContext, tableId);
            else
                await ((Csla.Rules.IAuthorizationRuleAsync)_member).ExecuteAsync(context, ct);
        }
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

    /// <summary>Whether a dropped token settles in the middle of its square (<see cref="TokenLayout.SnapsToSquares"/>:
    /// not on squares too big for melee between neighbours).</summary>
    public bool SnapTokens => TokenLayout.SnapsToSquares(MetersPerSquare, GridKind);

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

    public static readonly PropertyInfo<SceneVisionMode> VisionModeProperty = RegisterProperty<SceneVisionMode>(nameof(VisionMode));
    /// <summary>Whose sight players' views follow: the party's (Shared) or each player's own characters'.</summary>
    public SceneVisionMode VisionMode
    {
        get => GetProperty(VisionModeProperty);
        private set => LoadProperty(VisionModeProperty, value);
    }

    public static readonly PropertyInfo<int?> ViewingAsProperty = RegisterProperty<int?>(nameof(ViewingAs));
    /// <summary>
    /// The GM sees the scene as a player would: as this character (its own sight), or as the party
    /// (<see cref="ViewAsParty"/>); null for the GM's own view.
    /// </summary>
    public int? ViewingAs
    {
        get => GetProperty(ViewingAsProperty);
        private set => LoadProperty(ViewingAsProperty, value);
    }

    public static readonly PropertyInfo<SceneFog?> FogProperty = RegisterProperty<SceneFog?>(nameof(Fog));
    /// <summary>
    /// The viewer's fog of war (stage 5): a player's (what their characters, or the party, see and
    /// have seen; the server sends no token outside it), the GM's tint (the party's), or null for the
    /// table's agent (it sees everything, for now).
    /// </summary>
    public SceneFog? Fog
    {
        get => GetProperty(FogProperty);
        private set => LoadProperty(FogProperty, value);
    }

    public static readonly PropertyInfo<IReadOnlyList<SceneLightGlow>?> LightsProperty = RegisterProperty<IReadOnlyList<SceneLightGlow>?>(nameof(Lights));
    /// <summary>The lights to draw as glows (none with baked lighting; a player only those lighting what they see).</summary>
    public IReadOnlyList<SceneLightGlow>? Lights
    {
        get => GetProperty(LightsProperty);
        private set => LoadProperty(LightsProperty, value);
    }

    public static readonly PropertyInfo<IReadOnlyList<SceneLightGlow>?> BeaconsProperty = RegisterProperty<IReadOnlyList<SceneLightGlow>?>(nameof(Beacons));
    /// <summary>
    /// Lights whose source a player's eyes see though not what they light (Rocky 2026-12-07, Allard's law:
    /// a lamp through fog, a candle far off in the dark; <see cref="SceneFogs.Beacons"/>), drawn over the
    /// fog as points of light. Empty for the GM's own view and the agent's.
    /// </summary>
    public IReadOnlyList<SceneLightGlow>? Beacons
    {
        get => GetProperty(BeaconsProperty);
        private set => LoadProperty(BeaconsProperty, value);
    }

    public static readonly PropertyInfo<double?> VisibilityMetersProperty = RegisterProperty<double?>(nameof(VisibilityMeters));
    /// <summary>How far one sees through the scene's air (fog, rain, a blizzard), meters; null: clear (Rocky 2026-12-07).</summary>
    public double? VisibilityMeters
    {
        get => GetProperty(VisibilityMetersProperty);
        private set => LoadProperty(VisibilityMetersProperty, value);
    }

    public static readonly PropertyInfo<IReadOnlyList<SceneCharacterChoice>?> PartyProperty = RegisterProperty<IReadOnlyList<SceneCharacterChoice>?>(nameof(Party));
    /// <summary>The player characters on the scene (the GM's view only), for view-as and the fog brush.</summary>
    public IReadOnlyList<SceneCharacterChoice>? Party
    {
        get => GetProperty(PartyProperty);
        private set => LoadProperty(PartyProperty, value);
    }

    public static readonly PropertyInfo<IReadOnlyList<MapOverlayInfo>?> OverlaysProperty = RegisterProperty<IReadOnlyList<MapOverlayInfo>?>(nameof(Overlays));
    /// <summary>
    /// The art placed on the scene's other layers (stage 6), bottom first: for a player only what
    /// players are drawn (<see cref="MapLayers.ArtShownToPlayers"/>); the GM and the agent every piece,
    /// those players aren't shown marked.
    /// </summary>
    public IReadOnlyList<MapOverlayInfo>? Overlays
    {
        get => GetProperty(OverlaysProperty);
        private set => LoadProperty(OverlaysProperty, value);
    }

    public static readonly PropertyInfo<IReadOnlyList<MapLayerInfo>?> LayersProperty = RegisterProperty<IReadOnlyList<MapLayerInfo>?>(nameof(Layers));
    /// <summary>The scene's layers, bottom first (the GM's own view only; empty for anyone else).</summary>
    public IReadOnlyList<MapLayerInfo>? Layers
    {
        get => GetProperty(LayersProperty);
        private set => LoadProperty(LayersProperty, value);
    }

    public static readonly PropertyInfo<IReadOnlyList<MapNoteInfo>?> NotesProperty = RegisterProperty<IReadOnlyList<MapNoteInfo>?>(nameof(Notes));
    /// <summary>The GM's notes (pins) on the scene (the GM's own view only: never sent to anyone else).</summary>
    public IReadOnlyList<MapNoteInfo>? Notes
    {
        get => GetProperty(NotesProperty);
        private set => LoadProperty(NotesProperty, value);
    }

    public static readonly PropertyInfo<IReadOnlyList<MapLightInfo>?> MapLightsProperty = RegisterProperty<IReadOnlyList<MapLightInfo>?>(nameof(MapLights));
    /// <summary>
    /// The scene's document lights with their settings, on or off, for the GM's Light tool (stage 12;
    /// the GM's own view only: everyone else gets only the glows of <see cref="Lights"/>).
    /// </summary>
    public IReadOnlyList<MapLightInfo>? MapLights
    {
        get => GetProperty(MapLightsProperty);
        private set => LoadProperty(MapLightsProperty, value);
    }

    public static readonly PropertyInfo<IReadOnlyList<SceneFoundRegion>?> FoundRegionsProperty = RegisterProperty<IReadOnlyList<SceneFoundRegion>?>(nameof(FoundRegions));
    /// <summary>
    /// The trap regions a player's characters (or, with Shared vision, the party) found by searching (stage 22): their
    /// outline only, never a name. Empty for the GM's own view (the GM's region tools show every region) and the agent's.
    /// </summary>
    public IReadOnlyList<SceneFoundRegion>? FoundRegions
    {
        get => GetProperty(FoundRegionsProperty);
        private set => LoadProperty(FoundRegionsProperty, value);
    }

    public static readonly PropertyInfo<IReadOnlyList<ScenePlace>?> PlacesProperty = RegisterProperty<IReadOnlyList<ScenePlace>?>(nameof(Places));
    /// <summary>
    /// The powers cast on places on the scene, as the viewer is drawn them while they last (design/POWERS.md "Built (stage
    /// 7)", the follow-up; <see cref="ScenePlaces.For"/>): the GM's view and the whole map shown every one; a player's
    /// (or the GM's "See as") only those some part of which their side sees now. Shape and label only.
    /// </summary>
    public IReadOnlyList<ScenePlace>? Places
    {
        get => GetProperty(PlacesProperty);
        private set => LoadProperty(PlacesProperty, value);
    }

    public static readonly PropertyInfo<bool> PlayersSeeAllProperty = RegisterProperty<bool>(nameof(PlayersSeeAll));
    /// <summary>
    /// The GM shows players the whole map (stage 23, <see cref="PlayersSeeAllSetter"/>): a player's view (and
    /// the GM's "See as" the party or a character) has no fog and every token players may see, except an
    /// invisible one no eye of theirs sees invisible. Only what they are shown: the rules still go by each
    /// character's own sight.
    /// </summary>
    public bool PlayersSeeAll
    {
        get => GetProperty(PlayersSeeAllProperty);
        private set => LoadProperty(PlayersSeeAllProperty, value);
    }

    /// <summary>The <see cref="ViewingAs"/> value for the party's shared view.</summary>
    public const int ViewAsParty = 0;

    [Fetch]
    private Task FetchAsync(Guid tableId, [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal,
        [Inject] IChildDataPortal<SceneTokenList> tokenPortal, [Inject] IChildDataPortal<MapWallList> wallPortal,
        [Inject] SceneVisibility visibility, [Inject] ApplicationContext applicationContext,
        [Inject] ICharacterDal characters, [Inject(AllowNull = true)] IPortraitDownloads? portraits) =>
        LoadAsync(tableId, null, tableDal, sceneDal, tokenPortal, wallPortal, visibility, applicationContext, characters, portraits);

    /// <summary>The table's GM sees the scene as character <paramref name="viewAs"/> sees it, or as the party (<see cref="ViewAsParty"/>).</summary>
    [Fetch]
    private async Task FetchAsync(Guid tableId, int viewAs, [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal,
        [Inject] IChildDataPortal<SceneTokenList> tokenPortal, [Inject] IChildDataPortal<MapWallList> wallPortal,
        [Inject] SceneVisibility visibility, [Inject] ApplicationContext applicationContext,
        [Inject] ICharacterDal characters, [Inject(AllowNull = true)] IPortraitDownloads? portraits)
    {
        // The GM only (SceneViewRule)
        await LoadAsync(tableId, viewAs, tableDal, sceneDal, tokenPortal, wallPortal, visibility, applicationContext, characters, portraits);
    }

    private async Task LoadAsync(Guid tableId, int? viewAs, ITableDal tableDal, ISceneDal sceneDal,
        IChildDataPortal<SceneTokenList> tokenPortal, IChildDataPortal<MapWallList> wallPortal,
        SceneVisibility visibility, ApplicationContext applicationContext, ICharacterDal characters, IPortraitDownloads? portraits)
    {
        Lights = [];
        Beacons = [];
        Party = [];
        var table = await tableDal.GetTableAsync(tableId);
        var isGm = await AccessChecks.IsTableGameMasterAsync(applicationContext, tableId);
        // The table's NPC agent runs its hidden NPCs too (it reads every character at its table)
        var isAgent = ThreaPrincipal.AgentTableId(applicationContext.User) == tableId;
        // The GM seeing as a character sees what a player would
        var seesAll = (isGm || isAgent) && viewAs == null;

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
        ViewingAs = viewAs;
        Overlays = [];
        Layers = [];
        Notes = [];
        MapLights = [];
        FoundRegions = [];
        Places = [];
        if (scene == null)
        {
            Tokens = tokenPortal.FetchChild(new List<SceneTokenDto>(), seesAll, isGm, false, new MapDocumentDto());
            Walls = wallPortal.FetchChild(new List<MapWallDto>(), seesAll);
            return;
        }

        SceneId = scene.Id;
        VisionMode = scene.VisionMode;
        VisibilityMeters = scene.VisibilityMeters;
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
        PlayersSeeAll = scene.PlayersSeeAll;
        var tokens = await sceneDal.GetTokensAsync(scene.Id);
        // Suppressed lights and vision are out of the map too (design/POWERS.md "Built (stage 11)"; review
        // finding 3): the token's lists are read with them from SQL over the stored effects, so they are
        // rebuilt here with suppression, from the characters' stored effects, before anything reads them
        await SceneTokenSuppression.ApplyAsync(tokens, table, characters);
        // Stage 23: a portrait from another site that has no stored copy yet (a character that had it
        // before stored portraits, or one whose download is still running) is asked for in the background;
        // the maps fetch their views again once it is stored
        if (portraits != null)
        {
            foreach (var t in tokens)
            {
                if (t.CharacterId is { } characterId && t.Character is { PortraitImageId: null } c && PortraitUrls.IsOutside(c.ImageUrl))
                    portraits.Request(characterId, c.ImageUrl);
            }
        }
        // Stage 6: the art on the other layers (a player only what players are drawn), and for the
        // GM the layers and notes
        Overlays = MapLayerViews.Overlays(scene.Document, seesAll);
        if (isGm && seesAll)
        {
            Layers = MapLayerViews.Layers(scene.Document, tokens);
            Notes = MapLayerViews.Notes(scene.Document);
            MapLights = MapLightInfo.For(scene.Document);
        }
        if (isAgent && !isGm)
        {
            // The agent keeps the GM-like view for now (stage 10 gives NPCs their own sight)
            Tokens = tokenPortal.FetchChild(tokens, true, false, scene.TokensLocked, scene.Document);
            Walls = wallPortal.FetchChild(scene.Document.Walls, true, scene.Document);
            return;
        }

        // Vision (stage 5): what the party's characters see now, recorded as they see it
        var now = CharacterChronicle.TableTime(table);
        var vision = await visibility.GetAsync(scene, tokens, now);
        if (isGm)
        {
            Party = tokens.Where(SceneVisibility.IsPartyToken)
                .Select(t => new SceneCharacterChoice(t.CharacterId!.Value, t.Character is { Name.Length: > 0 } c ? c.Name : t.Name))
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
        if (seesAll)
        {
            // The GM: every token, every wall, and the party's fog as a tint
            Tokens = tokenPortal.FetchChild(tokens, true, true, scene.TokensLocked, scene.Document);
            Walls = wallPortal.FetchChild(scene.Document.Walls, true, scene.Document);
            Fog = SceneFogs.For(vision, vision.Party, tokens, tokens.Select(t => t.Id).ToHashSet(), now, tint: true);
            Lights = SceneFogs.Glows(vision, scene.Document, vision.Party, all: true);
            Places = ScenePlaces.For(scene.Document, gm: true);
            return;
        }

        // A player (or the GM seeing as one): through their own characters' eyes, or the party's
        List<int> own;
        bool shared;
        if (viewAs is { } asWho)
        {
            own = asWho == ViewAsParty ? [] : [asWho];
            shared = asWho == ViewAsParty;
        }
        else
        {
            var me = ThreaPrincipal.PlayerId(applicationContext.User);
            own = (await tableDal.GetTableCharactersAsync(tableId)).Where(tc => me != null && tc.PlayerId == me)
                .Select(tc => tc.CharacterId).ToList();
            shared = scene.VisionMode == SceneVisionMode.Shared;
        }
        var through = shared ? vision.Party : own;
        // Stage 22: what they found by searching (their own characters', or the party's with Shared vision): hidden
        // tokens shown as any other, secret doors as ordinary doors, trap regions' outlines; with the whole map
        // shown too
        var foundTokens = vision.Finds.FoundTokens(through, shared, tokens, scene.Document);
        var foundRegions = vision.Finds.Known(through, shared, SceneFindKind.Region);
        FoundRegions = MapLayers.RegionsInPlay(scene.Document).Where(r => foundRegions.Contains(r.Id))
            .Select(r => new SceneFoundRegion(r.Id, r.Shape, r.Points.Select(p => new MapPointDto { X = p.X, Y = p.Y }).ToList(), r.Radius))
            .ToList();
        var foundDoors = vision.Finds.Known(through, shared, SceneFindKind.Door);
        if (scene.PlayersSeeAll)
        {
            // Stage 23: the GM shows players the whole map: no fog, every token players may see whoever sees
            // it (an NPC the GM hides, a hidden object and an object on a layer out of play still aren't sent),
            // every door players may see, every light's glow. Only what they're shown: what their characters
            // see is still recorded above, and attacks, refusals and light still go by it (MapQueries). The
            // GM's "See as" a character or the party shows what that player is shown: the whole map too.
            // Invisibility is the token's own state, not fog (review of #328): WholeMapShows, the one rule
            // (the image endpoint's portrait check uses it too)
            var viewerTokens = tokens.Where(t => SceneVisibility.IsPartyToken(t) && t.CharacterId is { } vid
                && (through.Contains(vid) || own.Contains(vid))).ToList();
            var seenNow = through.Where(vision.Eyes.ContainsKey).SelectMany(id => vision.Eyes[id].Sees).ToHashSet();
            var sent = tokens.Where(t => WholeMapShows(t, scene.Document, viewerTokens, seenNow.Contains, foundTokens)).ToList();
            Tokens = tokenPortal.FetchChild(sent, false, isGm, scene.TokensLocked, scene.Document, new HashSet<Guid>(), foundTokens);
            Fog = null;
            // Only glows that don't give away a token they aren't sent (review of #328, SceneFogs.WholeMapGlows)
            Lights = SceneFogs.WholeMapGlows(vision, scene.Document, through, sent);
            // Only the visible ones (Rocky 2026-12-16): the whole map shown shows no silence
            Places = ScenePlaces.For(scene.Document, gm: false);
            Walls = wallPortal.FetchChild(scene.Document.Walls
                .Where(w => MapLayers.DoorShownToPlayers(scene.Document, w.LayerId)).ToList(), foundDoors);
            return;
        }
        var visible =through.Where(vision.Eyes.ContainsKey).SelectMany(id => vision.Eyes[id].Sees.Append(vision.Eyes[id].TokenId)).ToHashSet();
        // Their own tokens, always
        foreach (var t in tokens.Where(t => t.CharacterId is { } id && own.Contains(id) && SceneVisibility.IsPartyToken(t)))
            visible.Add(t.Id);
        // Found hidden tokens are shown when seen (stage 22)
        var shown = tokens.Where(t => ShownTo(t, scene.Document, foundTokens) && visible.Contains(t.Id)).ToList();
        // Stage 15: shown only because an eye senses it near in the dark (no eye sees it)
        var eyes = through.Where(vision.Eyes.ContainsKey).Select(id => vision.Eyes[id]).ToList();
        var onlySensed = shown.Where(t => eyes.Any(e => e.Sensed.Contains(t.Id))
                && !eyes.Any(e => e.TokenId == t.Id || e.Sees.Contains(t.Id) && !e.Sensed.Contains(t.Id))
                && !(t.CharacterId is { } cid && own.Contains(cid)))
            .Select(t => t.Id).ToHashSet();
        Tokens = tokenPortal.FetchChild(shown, false, isGm, scene.TokensLocked, scene.Document, onlySensed, foundTokens);
        Fog = SceneFogs.For(vision, through, tokens, visible, now, tint: false);
        Lights = SceneFogs.Glows(vision, scene.Document, through, all: false);
        Beacons = SceneFogs.Beacons(vision, through, Fog);
        // Powers on places (stage 7's follow-up): those their side sees some part of now, as tokens are shown, and
        // those their side stands in (one inside a cloud of darkness sees nothing of it)
        var seesNow = vision.Shape.Empty();
        foreach (var eye in eyes)
            seesNow.UnionWith(eye.VisibleNow);
        var standing = tokens.Where(t => t.CharacterId is { } sid && (through.Contains(sid) || own.Contains(sid)) && SceneVisibility.IsPartyToken(t))
            .Select(t => (t.X, t.Y)).ToList();
        Places = ScenePlaces.For(scene.Document, gm: false, seesNow, standing);
        // Doors where they have looked
        var seen = vision.Shape.Empty();
        foreach (var id in through)
        {
            seen.UnionWith(vision.ExploredBy(id));
            if (vision.Eyes.TryGetValue(id, out var eye))
                seen.UnionWith(eye.VisibleNow);
        }
        // Not a door on a layer out of play or a GM layer (stage 6): it isn't there for them; a secret door they
        // found (stage 22) is an ordinary door to them
        Walls = wallPortal.FetchChild(scene.Document.Walls
            .Where(w => MapLayers.DoorShownToPlayers(scene.Document, w.LayerId) && SeenWall(seen, w)).ToList(),
            foundDoors);
    }

    // A wall any cell around its middle or ends has been seen in (walls run along cell edges); stage 24's
    // trigger log asks it of a door too
    internal static bool SeenWall(FogMask seen, MapWallDto wall)
    {
        const double nudge = 0.05;
        foreach (var (x, y) in new[] { (wall.A.X, wall.A.Y), (wall.B.X, wall.B.Y), ((wall.A.X + wall.B.X) / 2, (wall.A.Y + wall.B.Y) / 2) })
        {
            if (seen.AtSquares(x - nudge, y - nudge) || seen.AtSquares(x + nudge, y - nudge)
                || seen.AtSquares(x - nudge, y + nudge) || seen.AtSquares(x + nudge, y + nudge))
                return true;
        }
        return false;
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
    public static bool PlayersSeeImage(MapDocumentDto doc, int imageId) =>
        doc.Images.Any(i => i.ImageId == imageId && MapLayers.ArtShownToPlayers(doc, i.LayerId));

    /// <summary>
    /// Whether players see image <paramref name="imageId"/> on a scene: placed on a layer they are
    /// drawn (<see cref="PlayersSeeImage(MapDocumentDto, int)"/>), or the art of one of its tokens they
    /// may see (stage 6: an object token's image).
    /// </summary>
    public static bool PlayersSeeImage(MapDocumentDto doc, IEnumerable<SceneTokenDto> tokens, int imageId) =>
        PlayersSeeImage(doc, tokens, imageId, new HashSet<Guid>());

    /// <summary>
    /// <see cref="PlayersSeeImage(MapDocumentDto, IEnumerable{SceneTokenDto}, int)"/> for a viewer whose side found the
    /// hidden tokens <paramref name="found"/> by searching (stage 22, <see cref="SceneFinds.FoundTokens"/>): their art
    /// too, as they are shown the tokens (<see cref="ShownTo"/>).
    /// </summary>
    public static bool PlayersSeeImage(MapDocumentDto doc, IEnumerable<SceneTokenDto> tokens, int imageId, IReadOnlySet<Guid> found) =>
        PlayersSeeImage(doc, imageId) || tokens.Any(t => t.ImageId == imageId && ShownTo(t, doc, found));

    /// <summary>
    /// Whether a viewer who doesn't see everything, whose side found the hidden tokens <paramref name="found"/>
    /// (stage 22, <see cref="SceneFinds.FoundTokens"/>), is shown <paramref name="token"/>: one players see
    /// (<see cref="PlayersSee(SceneTokenDto, MapDocumentDto)"/>) or one they found. The one rule for the view, image
    /// access and the map's facts (<see cref="MapQueries"/>).
    /// </summary>
    public static bool ShownTo(SceneTokenDto token, MapDocumentDto doc, IReadOnlySet<Guid> found) =>
        PlayersSee(token, doc) || found.Contains(token.Id) && MapSearch.HiddenInPlay(token, doc);

    /// <summary>
    /// <see cref="ShownTo(SceneTokenDto, MapDocumentDto, IReadOnlySet{Guid})"/> for a character token, by the token
    /// alone (a character token's layer doesn't hide it): one players see, or a hidden NPC the viewer's side found.
    /// </summary>
    public static bool ShownTo(SceneTokenDto token, IReadOnlySet<Guid> found) =>
        PlayersSee(token) || found.Contains(token.Id) && token.Character is { IsNpc: true, VisibleToPlayers: false };

    /// <summary>
    /// Stage 23's one rule for what a player is shown while the GM shows players the whole map (design/BATTLE_MAP.md
    /// "Built (stage 23)"; review of #328): every token players may see (<see cref="PlayersSee(SceneTokenDto, MapDocumentDto)"/>,
    /// or <see cref="PlayersSee(SceneTokenDto)"/> without the document, enough for a character token), except an
    /// invisible one, which is shown only when it is one of <paramref name="viewerTokens"/> (the viewer's own
    /// or, with shared sight, the party's), one of them sees invisible, or one of their eyes sees it now
    /// (<paramref name="seenNow"/>). A hidden token the viewer's side found by searching (<paramref name="found"/>,
    /// stage 22, <see cref="SceneFinds.FoundTokens"/>) counts as one players may see (<see cref="ShownTo"/>).
    /// <see cref="SceneView"/> sends tokens by it and
    /// <see cref="Security.AccessChecks.CanReadMapImageAsync"/> lets a player fetch a portrait by it.
    /// </summary>
    public static bool WholeMapShows(SceneTokenDto token, MapDocumentDto? doc, IReadOnlyCollection<SceneTokenDto> viewerTokens,
        Func<Guid, bool> seenNow, IReadOnlySet<Guid>? found = null)
    {
        found ??= new HashSet<Guid>();
        if (doc != null ? !ShownTo(token, doc, found) : token.Kind != SceneTokenKind.Character || !ShownTo(token, found))
            return false;
        return !MapTargetTraits.Of(token).Invisible
            || viewerTokens.Any(v => v.Id == token.Id || MapSenses.Of(v).SeeInvisible)
            || seenNow(token.Id);
    }

    /// <summary>
    /// Whether a viewer who doesn't see everything may see a token, by the token alone: not an NPC
    /// hidden from players, not a hidden object, not a token whose character is gone. Where the
    /// scene's document is at hand use <see cref="PlayersSee(SceneTokenDto, MapDocumentDto)"/>, which
    /// also leaves out object tokens on a layer out of play.
    /// </summary>
    public static bool PlayersSee(SceneTokenDto token) => token.Kind switch
    {
        SceneTokenKind.Character => token.Character is { } c && (!c.IsNpc || c.VisibleToPlayers),
        _ => !token.Hidden
    };

    /// <summary>
    /// Whether a viewer who doesn't see everything may see a token on a scene with document
    /// <paramref name="doc"/>: <see cref="PlayersSee(SceneTokenDto)"/>, and an object token's layer is
    /// in play and not a GM layer (<see cref="MapLayers.ObjectShownToPlayers"/>; stage 6).
    /// </summary>
    public static bool PlayersSee(SceneTokenDto token, MapDocumentDto doc) =>
        PlayersSee(token) && (token.Kind != SceneTokenKind.Object || MapLayers.ObjectShownToPlayers(doc, token.LayerId));
}

/// <summary>The tokens of a <see cref="SceneView"/>.</summary>
[Serializable]
public class SceneTokenList : ReadOnlyListBase<SceneTokenList, SceneTokenInfo>
{
    [FetchChild]
    private void Fetch(List<SceneTokenDto> tokens, bool seesAll, bool isGameMaster, bool locked, MapDocumentDto doc,
        [Inject] IChildDataPortal<SceneTokenInfo> portal, [Inject] ApplicationContext applicationContext) =>
        Fetch(tokens, seesAll, isGameMaster, locked, doc, new HashSet<Guid>(), portal, applicationContext);

    /// <summary>The tokens, <paramref name="onlySensed"/> marked as shown only because the viewer senses them (stage 15).</summary>
    [FetchChild]
    private void Fetch(List<SceneTokenDto> tokens, bool seesAll, bool isGameMaster, bool locked, MapDocumentDto doc, HashSet<Guid> onlySensed,
        [Inject] IChildDataPortal<SceneTokenInfo> portal, [Inject] ApplicationContext applicationContext) =>
        Fetch(tokens, seesAll, isGameMaster, locked, doc, onlySensed, new HashSet<Guid>(), portal, applicationContext);

    /// <summary>
    /// As the other fetches, with the hidden tokens the viewer found by searching (<paramref name="found"/>, stage 22):
    /// shown to them as any other token.
    /// </summary>
    [FetchChild]
    private void Fetch(List<SceneTokenDto> tokens, bool seesAll, bool isGameMaster, bool locked, MapDocumentDto doc, HashSet<Guid> onlySensed,
        HashSet<Guid> found, [Inject] IChildDataPortal<SceneTokenInfo> portal, [Inject] ApplicationContext applicationContext)
    {
        var user = applicationContext.User;
        using (LoadListMode)
        {
            foreach (var token in tokens)
            {
                var wasFound = !seesAll && found.Contains(token.Id);
                if (!seesAll && !wasFound && !SceneView.PlayersSee(token, doc))
                    continue;
                var mine = AccessChecks.IsOwnToken(user, token);
                var info = portal.FetchChild(token, mine, isGameMaster || mine && !locked, doc, seesAll, onlySensed.Contains(token.Id));
                if (wasFound)
                    info.MarkFound();
                Add(info);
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
    /// <summary>Its footprint across, in meters (<see cref="MapTokenSize.Meters"/>: a character's species' size unless the GM sized the token).</summary>
    public double SizeMeters
    {
        get => GetProperty(SizeMetersProperty);
        private set => LoadProperty(SizeMetersProperty, value);
    }

    public static readonly PropertyInfo<bool> SizeSetByGmProperty = RegisterProperty<bool>(nameof(SizeSetByGm));
    /// <summary>A character token the GM sized by hand (stage 20, <see cref="TokenSizer"/>); else it follows its species.</summary>
    public bool SizeSetByGm
    {
        get => GetProperty(SizeSetByGmProperty);
        private set => LoadProperty(SizeSetByGmProperty, value);
    }

    public static readonly PropertyInfo<Combat.TargetSize> SpeciesSizeProperty =
        RegisterProperty<Combat.TargetSize>(nameof(SpeciesSize), "Species size", Combat.TargetSize.Normal);
    /// <summary>A character token's species' size (stage 20; Medium for an object).</summary>
    public Combat.TargetSize SpeciesSize
    {
        get => GetProperty(SpeciesSizeProperty);
        private set => LoadProperty(SpeciesSizeProperty, value);
    }

    public static readonly PropertyInfo<double> RotationProperty = RegisterProperty<double>(nameof(Rotation));
    /// <summary>The token's rotation in degrees clockwise from up (north), 0 to 360: a character token's
    /// facing (stage 13), an object token's light direction (stage 12).</summary>
    public double Rotation
    {
        get => GetProperty(RotationProperty);
        private set => LoadProperty(RotationProperty, value);
    }

    public static readonly PropertyInfo<bool> IsNpcProperty = RegisterProperty<bool>(nameof(IsNpc));
    public bool IsNpc
    {
        get => GetProperty(IsNpcProperty);
        private set => LoadProperty(IsNpcProperty, value);
    }

    public static readonly PropertyInfo<string?> DispositionProperty = RegisterProperty<string?>(nameof(Disposition));
    /// <summary>An NPC token's disposition as stored now: "Hostile", "Neutral" or "Friendly" (the canvas
    /// colours the ring by it, design/NPC_DISPOSITION.md); null for a token that isn't an NPC.</summary>
    public string? Disposition
    {
        get => GetProperty(DispositionProperty);
        private set => LoadProperty(DispositionProperty, value);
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

    public static readonly PropertyInfo<TokenPosture> PostureProperty = RegisterProperty<TokenPosture>(nameof(Posture));
    /// <summary>How a character token stands (stage 21): standing, crouching or prone (every viewer sees it; Standing for an object).</summary>
    public TokenPosture Posture
    {
        get => GetProperty(PostureProperty);
        private set => LoadProperty(PostureProperty, value);
    }

    /// <summary>How far it may move this round, in meters (<see cref="MapMovement.LimitMeters"/>;
    /// less once it has crossed difficult terrain, or when a move does; 1 m crawling while prone, stage 21).</summary>
    public int RoundLimitMeters => MapMovement.LimitMeters(RoundSprint, RoundDifficultTerrain, Posture == TokenPosture.Prone);

    public static readonly PropertyInfo<Guid?> LayerIdProperty = RegisterProperty<Guid?>(nameof(LayerId));
    /// <summary>An object token's layer (stage 6; the GM's view only).</summary>
    public Guid? LayerId
    {
        get => GetProperty(LayerIdProperty);
        private set => LoadProperty(LayerIdProperty, value);
    }

    public static readonly PropertyInfo<int?> ItemTemplateIdProperty = RegisterProperty<int?>(nameof(ItemTemplateId));
    /// <summary>The item template an object token stands for (the GM's view only).</summary>
    public int? ItemTemplateId
    {
        get => GetProperty(ItemTemplateIdProperty);
        private set => LoadProperty(ItemTemplateIdProperty, value);
    }

    public static readonly PropertyInfo<int?> ImageIdProperty = RegisterProperty<int?>(nameof(ImageId));
    /// <summary>The token's own map image (the GM's view only).</summary>
    public int? ImageId
    {
        get => GetProperty(ImageIdProperty);
        private set => LoadProperty(ImageIdProperty, value);
    }

    public static readonly PropertyInfo<bool> HiddenProperty = RegisterProperty<bool>(nameof(Hidden));
    /// <summary>An object token the GM hid on its own (the GM's view only; see <see cref="HiddenFromPlayers"/> for the reason or its layer).</summary>
    public bool Hidden
    {
        get => GetProperty(HiddenProperty);
        private set => LoadProperty(HiddenProperty, value);
    }

    public static readonly PropertyInfo<SceneTokenLightDto?> LightProperty = RegisterProperty<SceneTokenLightDto?>(nameof(Light));
    /// <summary>The light the token carries (the GM's view only: players see its glow, not its settings).</summary>
    public SceneTokenLightDto? Light
    {
        get => GetProperty(LightProperty);
        private set => LoadProperty(LightProperty, value);
    }

    public static readonly PropertyInfo<bool> IsInvisibleProperty = RegisterProperty<bool>(nameof(IsInvisible));
    /// <summary>Its character is invisible (stage 15; the GM's view only: players aren't sent an invisible token they don't see).</summary>
    public bool IsInvisible
    {
        get => GetProperty(IsInvisibleProperty);
        private set => LoadProperty(IsInvisibleProperty, value);
    }

    public static readonly PropertyInfo<bool> OnlySensedProperty = RegisterProperty<bool>(nameof(OnlySensed));
    /// <summary>
    /// A player is shown it only because their character (or, shared, the party) senses it near in the dark
    /// (stage 15, <see cref="MapSighting.Sensed"/>): no eye sees it. Unseen for the rules (stage 16).
    /// </summary>
    public bool OnlySensed
    {
        get => GetProperty(OnlySensedProperty);
        private set => LoadProperty(OnlySensedProperty, value);
    }

    public static readonly PropertyInfo<int?> NoticeTVProperty = RegisterProperty<int?>(nameof(NoticeTV));
    /// <summary>
    /// The TV a player character's Search must reach to find it while it's hidden (stage 22; the GM's view only; null:
    /// none, only the GM reveals it).
    /// </summary>
    public int? NoticeTV
    {
        get => GetProperty(NoticeTVProperty);
        private set => LoadProperty(NoticeTVProperty, value);
    }

    public static readonly PropertyInfo<bool> FoundProperty = RegisterProperty<bool>(nameof(Found));
    /// <summary>A hidden token the player's character (or the party) found by searching (stage 22): shown to them.</summary>
    public bool Found
    {
        get => GetProperty(FoundProperty);
        private set => LoadProperty(FoundProperty, value);
    }

    // A hidden token shown to a player because they found it (stage 22): not "hidden" for them
    internal void MarkFound()
    {
        Found = true;
        HiddenFromPlayers = false;
    }

    [FetchChild]
    private void Fetch(SceneTokenDto token, bool isMine, bool canMove, MapDocumentDto doc, bool seesAll) =>
        Fetch(token, isMine, canMove, doc, seesAll, false);

    [FetchChild]
    private void Fetch(SceneTokenDto token, bool isMine, bool canMove, MapDocumentDto doc, bool seesAll, bool onlySensed)
    {
        Fetch(token, isMine, canMove);
        HiddenFromPlayers = !SceneView.PlayersSee(token, doc);
        OnlySensed = onlySensed;
        if (seesAll)
        {
            LayerId = token.LayerId;
            ItemTemplateId = token.ItemTemplateId;
            ImageId = token.ImageId;
            Hidden = token.Hidden;
            Light = token.Light?.Copy();
            IsInvisible = MapTargetTraits.Of(token).Invisible;
            NoticeTV = token.NoticeTV;
        }
    }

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
        // Stage 23: a portrait from another site is drawn from its stored copy once there is one (the
        // canvas can't draw another site's image unless that site allows it); until then, or when the
        // download failed, the URL as before (initials when the site refuses)
        ImageUrl = token.ImageId is { } imageId
            ? MapImageService.UrlFor(imageId)
            : token.Character?.PortraitImageId is { } portraitId
                ? MapImageService.UrlFor(portraitId)
                : string.IsNullOrWhiteSpace(token.Character?.ImageUrl) ? null : token.Character.ImageUrl;
        X = token.X;
        Y = token.Y;
        SizeMeters = MapTokenSize.Meters(token);
        SizeSetByGm = MapTokenSize.SetByGm(token);
        SpeciesSize = MapTokenSize.SpeciesSize(token);
        Rotation = token.Rotation;
        Posture = token.Kind == SceneTokenKind.Character ? token.Posture : TokenPosture.Standing;
        IsNpc = token.Character?.IsNpc ?? false;
        Disposition = token.Character is { IsNpc: true } character ? character.Disposition.ToString() : null;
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
