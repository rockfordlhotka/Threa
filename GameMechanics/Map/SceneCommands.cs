using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Messaging;
using GameMechanics.Security;
using Microsoft.Extensions.Logging;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

// The battle map at a table (design/BATTLE_MAP.md "Scene", "Tokens", "Server shape"): commands that
// activate scenes and place, move and remove tokens, each a unit of work on the stored rows, then a
// MapUpdateMessage for the table's map views (which fetch their own SceneView again, or move a
// token they already show). Stage 3: everyone sees everything but hidden NPCs; movement costs
// nothing and is kept on the map. Stage 4: a player's move stops at walls and closed doors
// (MapWallCommands.cs has the walls and doors).

/// <summary>The refusals the map commands give, for the user.</summary>
public static class SceneMessages
{
    public const string NoActiveScene = "There is no map up at this table.";
    public const string SceneNotAtTable = "That scene isn't at this table.";
    public const string TokenGone = "That token is no longer on the map.";
    public const string TokensLocked = "The GM has locked token movement.";
    public const string SceneNotUp = "That map isn't up at the table now.";
    public const string NoParty = "There are no player characters at this table to place.";
}

/// <summary>Shared by the map commands.</summary>
internal static class SceneCommand
{
    /// <summary>The table's active scene, or a refusal when it has none.</summary>
    public static async Task<SceneDto> ActiveSceneAsync(Guid tableId, ITableDal tableDal, ISceneDal sceneDal)
    {
        var table = await tableDal.GetTableAsync(tableId);
        if (table.ActiveSceneId is not { } sceneId)
            throw new InvalidOperationException(SceneMessages.NoActiveScene);
        try
        {
            return await sceneDal.GetSceneAsync(sceneId);
        }
        catch (NotFoundException)
        {
            throw new InvalidOperationException(SceneMessages.NoActiveScene);
        }
    }

    /// <summary>A position kept on the map: the token's middle within its width and height (squares).</summary>
    public static (double X, double Y) Clamp(SceneDto scene, double x, double y)
    {
        var grid = scene.Document.Grid;
        return (ClampOne(x, grid.WidthSquares), ClampOne(y, grid.HeightSquares));
    }

    private static double ClampOne(double value, int size) =>
        double.IsFinite(value) ? Math.Clamp(value, 0, Math.Max(size, 0)) : size / 2.0;

    /// <summary>Publishes an update, if there is a service to publish it (tests may have none).</summary>
    public static void Publish(IMapUpdateService? updates, MapUpdateMessage message) => updates?.Publish(message);
}

/// <summary>How <see cref="SceneActivator"/> changes the table's active scene.</summary>
public enum SceneActivation
{
    /// <summary>A new scene from a library map (the id is the map's), made active.</summary>
    FromMap,

    /// <summary>One of the table's scenes, made active again (the id is the scene's).</summary>
    Scene,

    /// <summary>No active scene (the id is ignored).</summary>
    None
}

/// <summary>
/// The table's game master puts a map up at the table: a new scene from a library map (a snapshot
/// of its document: editing the map later doesn't change the scene), one of the table's earlier
/// scenes again, or none.
/// </summary>
[Serializable]
public class SceneActivator : CommandBase<SceneActivator>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(SceneActivator), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    public static readonly PropertyInfo<int?> SceneIdProperty = RegisterProperty<int?>(nameof(SceneId));
    /// <summary>The table's active scene afterwards (null for none).</summary>
    public int? SceneId
    {
        get => ReadProperty(SceneIdProperty);
        private set => LoadProperty(SceneIdProperty, value);
    }

    [Execute]
    private async Task ExecuteAsync(Guid tableId, SceneActivation activation, int id,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] IMapDal mapDal, [Inject] IUnitOfWork unitOfWork,
        [Inject] ApplicationContext applicationContext, [Inject(AllowNull = true)] IMapUpdateService? updates,
        [Inject(AllowNull = true)] TriggerPromptQueue? prompts)
    {
        // A map must be one the GM may manage (their own; an administrator any)
        if (activation == SceneActivation.FromMap && !await AccessChecks.CanManageMapAsync(applicationContext, id))
            throw new Csla.Security.SecurityException("You can't put that map up.");

        SceneId = await unitOfWork.RunAsync(async () =>
        {
            int? sceneId = null;
            switch (activation)
            {
                case SceneActivation.FromMap:
                    var map = await mapDal.GetMapAsync(id);
                    var scene = await sceneDal.AddSceneAsync(new SceneDto
                    {
                        TableId = tableId,
                        SourceMapId = map.Id,
                        Name = map.Name,
                        // Freshly read, so the scene's copy shares nothing with the library's
                        Document = map.Document
                    });
                    sceneId = scene.Id;
                    break;
                case SceneActivation.Scene:
                    try
                    {
                        if ((await sceneDal.GetSceneAsync(id)).TableId != tableId)
                            throw new InvalidOperationException(SceneMessages.SceneNotAtTable);
                    }
                    catch (NotFoundException)
                    {
                        throw new InvalidOperationException(SceneMessages.SceneNotAtTable);
                    }
                    sceneId = id;
                    break;
            }
            await tableDal.SetActiveSceneAsync(tableId, sceneId);
            return sceneId;
        });

        SceneCommand.Publish(updates, new MapUpdateMessage
        {
            TableId = tableId,
            Kind = SceneId == null ? MapUpdateKind.SceneDeactivated : MapUpdateKind.SceneActivated,
            SceneId = SceneId
        });
        // Trigger prompts for a map that is no longer up are old news (stage 9); stairs to this one stay (stage 24)
        DroppedPrompts = prompts?.KeepOnlyScene(tableId, SceneId) ?? 0;
    }

    public static readonly PropertyInfo<int> DroppedPromptsProperty = RegisterProperty<int>(nameof(DroppedPrompts));
    /// <summary>How many of the GM's map trigger prompts and notices for other scenes were dropped (stage 24 reports it).</summary>
    public int DroppedPrompts
    {
        get => ReadProperty(DroppedPromptsProperty);
        private set => LoadProperty(DroppedPromptsProperty, value);
    }
}

/// <summary>
/// The table's game master deletes one of the table's scenes with its tokens (the library map it
/// came from stays). Deleting the active scene leaves the table with none.
/// </summary>
[Serializable]
public class SceneDeleter : CommandBase<SceneDeleter>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(SceneDeleter), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    [Execute]
    private async Task ExecuteAsync(Guid tableId, int sceneId,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork,
        [Inject(AllowNull = true)] IMapUpdateService? updates, [Inject(AllowNull = true)] SceneVisionCache? visionCache,
        [Inject(AllowNull = true)] TriggerPromptQueue? prompts)
    {
        prompts?.ClearScene(tableId, sceneId);
        var wasActive = await unitOfWork.RunAsync(async () =>
        {
            try
            {
                if ((await sceneDal.GetSceneAsync(sceneId)).TableId != tableId)
                    throw new InvalidOperationException(SceneMessages.SceneNotAtTable);
            }
            catch (NotFoundException)
            {
                return false;
            }
            var active = (await tableDal.GetTableAsync(tableId)).ActiveSceneId == sceneId;
            await sceneDal.DeleteSceneAsync(sceneId);
            return active;
        });
        // Its vision (stage 5) is no longer kept in memory
        visionCache?.Forget(sceneId);
        if (wasActive)
            SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.SceneDeactivated });
    }
}

/// <summary>
/// The table's game master puts characters at the table on the active scene: one character at the
/// nearest free place to a point, or the party (every player character at the table) spread
/// around a point (<see cref="TokenLayout.Spread"/>: square middles on small squares, free points
/// 1.5 m apart on bigger squares and gridless scenes). A character already on the scene is moved
/// there: a character has at most one token per scene.
/// </summary>
[Serializable]
public class TokenPlacer : CommandBase<TokenPlacer>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(TokenPlacer), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    public static readonly PropertyInfo<int> PlacedProperty = RegisterProperty<int>(nameof(Placed));
    /// <summary>How many tokens were placed or moved.</summary>
    public int Placed
    {
        get => ReadProperty(PlacedProperty);
        private set => LoadProperty(PlacedProperty, value);
    }

    /// <summary>
    /// Places character <paramref name="characterId"/> in the middle of the free square nearest
    /// (<paramref name="x"/>, <paramref name="y"/>), in squares (on squares too big to snap to, the
    /// nearest free point: <see cref="TokenLayout.Spread"/>).
    /// </summary>
    [Execute]
    private async Task ExecuteAsync(Guid tableId, int characterId, double x, double y,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork,
        [Inject(AllowNull = true)] IMapUpdateService? updates)
    {
        var sceneId = await unitOfWork.RunAsync(async () =>
        {
            var scene = await SceneCommand.ActiveSceneAsync(tableId, tableDal, sceneDal);
            var atTable = (await tableDal.GetTableCharactersAsync(tableId)).FirstOrDefault(tc => tc.CharacterId == characterId)
                ?? throw new InvalidOperationException(GamePlay.GmCharacterChange.NotAtTable);
            var tokens = await sceneDal.GetTokensAsync(scene.Id);
            // The middle of the nearest square no other token stands on (on squares too big to snap
            // to, the nearest free point; the point itself on a full map), so a new token doesn't
            // hide under another
            var (cx, cy) = SceneCommand.Clamp(scene, x, y);
            var occupied = tokens.Where(t => t.CharacterId != characterId).Select(t => new MapPoint(t.X, t.Y));
            var spot = TokenLayout.Spread(new MapPoint(cx, cy), 1, scene.Document.Grid.WidthSquares, scene.Document.Grid.HeightSquares, occupied,
                scene.Document.Grid.MetersPerSquare, scene.Document.Grid.Kind);
            var at = spot.Count > 0 ? (spot[0].X, spot[0].Y) : (cx, cy);
            await PlaceAsync(scene, characterId, atTable.CharacterName, at, tokens, sceneDal);
            return scene.Id;
        });
        Placed = 1;
        SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.TokensChanged, SceneId = sceneId });
    }

    /// <summary>Places the party (every player character at the table) around (<paramref name="x"/>, <paramref name="y"/>).</summary>
    [Execute]
    private async Task ExecuteAsync(Guid tableId, double x, double y,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] ICharacterDal characterDal, [Inject] IUnitOfWork unitOfWork,
        [Inject(AllowNull = true)] IMapUpdateService? updates)
    {
        var (sceneId, placed) = await unitOfWork.RunAsync(async () =>
        {
            var scene = await SceneCommand.ActiveSceneAsync(tableId, tableDal, sceneDal);
            var party = new List<TableCharacter>();
            foreach (var tc in (await tableDal.GetTableCharactersAsync(tableId)).OrderBy(tc => tc.CharacterName).ThenBy(tc => tc.CharacterId))
            {
                try
                {
                    if (!(await characterDal.GetCharacterAsync(tc.CharacterId)).IsNpc)
                        party.Add(tc);
                }
                catch (NotFoundException)
                {
                    // Deleted meanwhile
                }
            }
            if (party.Count == 0)
                throw new InvalidOperationException(SceneMessages.NoParty);

            var tokens = await sceneDal.GetTokensAsync(scene.Id);
            var partyIds = party.Select(p => p.CharacterId).ToHashSet();
            // The party gathers here: their own tokens don't block the squares
            var occupied = tokens.Where(t => t.CharacterId is not { } id || !partyIds.Contains(id)).Select(t => new MapPoint(t.X, t.Y));
            var (cx, cy) = SceneCommand.Clamp(scene, x, y);
            var spots = TokenLayout.Spread(new MapPoint(cx, cy), party.Count, scene.Document.Grid.WidthSquares, scene.Document.Grid.HeightSquares, occupied,
                scene.Document.Grid.MetersPerSquare, scene.Document.Grid.Kind);
            for (var i = 0; i < spots.Count; i++)
                await PlaceAsync(scene, party[i].CharacterId, party[i].CharacterName, (spots[i].X, spots[i].Y), tokens, sceneDal);
            return (scene.Id, spots.Count);
        });
        Placed = placed;
        SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.TokensChanged, SceneId = sceneId });
    }

    private static async Task PlaceAsync(SceneDto scene, int characterId, string name, (double X, double Y) at,
        List<SceneTokenDto> tokens, ISceneDal sceneDal)
    {
        var existing = tokens.FirstOrDefault(t => t.CharacterId == characterId);
        if (existing != null)
        {
            await sceneDal.MoveTokenAsync(existing.Id, at.X, at.Y);
            return;
        }
        var token = await sceneDal.AddTokenAsync(new SceneTokenDto
        {
            SceneId = scene.Id,
            Kind = SceneTokenKind.Character,
            CharacterId = characterId,
            Name = name,
            X = at.X,
            Y = at.Y,
            // Stage 20: not set, so it takes its species' size (MapTokenSize) until the GM sizes it (TokenSizer)
            SizeMeters = 0
        });
        tokens.Add(token);
    }
}

/// <summary>The table's game master takes a token off the map. One already gone does nothing.</summary>
[Serializable]
public class TokenRemover : CommandBase<TokenRemover>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(TokenRemover), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    [Execute]
    private async Task ExecuteAsync(Guid tableId, Guid tokenId,
        [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork,
        [Inject(AllowNull = true)] IMapUpdateService? updates)
    {
        var sceneId = await unitOfWork.RunAsync(async () =>
        {
            if (await sceneDal.GetTokenAsync(tokenId) is not { } token)
                return (int?)null;
            if ((await sceneDal.GetSceneAsync(token.SceneId)).TableId != tableId)
                throw new InvalidOperationException(SceneMessages.TokenGone);
            await sceneDal.RemoveTokenAsync(tokenId);
            return token.SceneId;
        });
        if (sceneId != null)
            SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.TokensChanged, SceneId = sceneId });
    }
}

/// <summary>
/// Moves a token (design/BATTLE_MAP.md "Movement": a player moves their own token at any time, the
/// game master any token; the GM can lock token movement for the scene, which refuses players). A
/// player moves tokens only on the table's active scene (so its lock covers every move they make).
/// A player's move stops <see cref="MapGeometry.WallStandoff"/> short of the first wall or closed
/// door between where the token stands and the drop (<see cref="MapMoves.Walk"/>; stage 4), with
/// <see cref="BlockedReason"/> saying why; the GM's moves aren't checked. The token is kept on the
/// map. <see cref="X"/> and <see cref="Y"/> are where it ended up. In combat (stage 8, design/BATTLE_MAP.md
/// "Built (stage 8)") a player's move is metered: its checked path's length is added to the token's
/// <see cref="SceneTokenDto.MovedThisRound"/>, and a move that would take the round past what it
/// allows (<see cref="MapMovement.Check"/>) isn't made (<see cref="Refusal"/>, with the sprint that
/// would allow it in <see cref="SprintOffer"/>); leaving an opponent's reach is logged for the GM.
/// Regions (stage 9): the move fires the enter and leave triggers along its path
/// (<c>RegionTriggers.PlanMove</c>, along every leg of the path; <see cref="SceneTriggers"/> asks the GM or does them), and a
/// player's move stops at a stop trigger's edge before it is metered.
/// </summary>
[Serializable]
public class TokenMover : CommandBase<TokenMover>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(TokenMover), new TokenMoveRule(Csla.Rules.AuthorizationActions.EditObject));
    }

    public static readonly PropertyInfo<double> XProperty = RegisterProperty<double>(nameof(X));
    public double X
    {
        get => ReadProperty(XProperty);
        private set => LoadProperty(XProperty, value);
    }

    public static readonly PropertyInfo<double> YProperty = RegisterProperty<double>(nameof(Y));
    public double Y
    {
        get => ReadProperty(YProperty);
        private set => LoadProperty(YProperty, value);
    }

    public static readonly PropertyInfo<string?> BlockedReasonProperty = RegisterProperty<string?>(nameof(BlockedReason));
    /// <summary>
    /// Why a player's move stopped short of where it was dropped (<see cref="WallMessages.WallInTheWay"/>,
    /// <see cref="WallMessages.DoorClosed"/>); empty when it got there (see <see cref="Blocked"/>).
    /// </summary>
    public string? BlockedReason
    {
        get => ReadProperty(BlockedReasonProperty);
        private set => LoadProperty(BlockedReasonProperty, value);
    }

    /// <summary>Whether a wall or closed door stopped the move short.</summary>
    public bool Blocked => !string.IsNullOrEmpty(BlockedReason);

    public static readonly PropertyInfo<string?> RefusalProperty = RegisterProperty<string?>(nameof(Refusal));
    /// <summary>
    /// Why a player's move in combat wasn't made: it would take the round's movement past what the
    /// round allows (<see cref="MapMovement.Check"/>). The token stays where it was; empty when it
    /// moved (see <see cref="Moved"/>). <see cref="SprintOffer"/> says which sprint would allow it.
    /// </summary>
    public string? Refusal
    {
        get => ReadProperty(RefusalProperty);
        private set => LoadProperty(RefusalProperty, value);
    }

    /// <summary>Whether the token moved (a refused move leaves it where it was).</summary>
    public bool Moved => string.IsNullOrEmpty(Refusal);

    public static readonly PropertyInfo<TokenRoundSprint> SprintOfferProperty = RegisterProperty<TokenRoundSprint>(nameof(SprintOffer));
    /// <summary>
    /// With a <see cref="Refusal"/>: the sprint that would allow the move (move again with it to pay
    /// for it and move in one go), or <see cref="TokenRoundSprint.None"/> when none would.
    /// </summary>
    public TokenRoundSprint SprintOffer
    {
        get => ReadProperty(SprintOfferProperty);
        private set => LoadProperty(SprintOfferProperty, value);
    }

    public static readonly PropertyInfo<string?> SprintOfferRefusalProperty = RegisterProperty<string?>(nameof(SprintOfferRefusal));
    /// <summary>
    /// With a <see cref="SprintOffer"/>: why the character can't take that sprint now
    /// (<see cref="CombatService.SprintRefusal"/> at the cost a screen offers first), or empty.
    /// </summary>
    public string? SprintOfferRefusal
    {
        get => ReadProperty(SprintOfferRefusalProperty);
        private set => LoadProperty(SprintOfferRefusalProperty, value);
    }

    public static readonly PropertyInfo<ActionCostType> SprintCostTypeProperty = RegisterProperty<ActionCostType>(nameof(SprintCostType));
    /// <summary>With a <see cref="SprintOffer"/>: the cost to offer first (<see cref="ActionCost.DefaultType"/>).</summary>
    public ActionCostType SprintCostType
    {
        get => ReadProperty(SprintCostTypeProperty);
        private set => LoadProperty(SprintCostTypeProperty, value);
    }

    public static readonly PropertyInfo<TokenRoundSprint> SprintTakenProperty = RegisterProperty<TokenRoundSprint>(nameof(SprintTaken));
    /// <summary>The sprint this move paid for (a move given a sprint pays it only when it needs it), or
    /// <see cref="TokenRoundSprint.None"/>.</summary>
    public TokenRoundSprint SprintTaken
    {
        get => ReadProperty(SprintTakenProperty);
        private set => LoadProperty(SprintTakenProperty, value);
    }

    public static readonly PropertyInfo<double> MovedThisRoundProperty = RegisterProperty<double>(nameof(MovedThisRound));
    /// <summary>The token's meters moved this round afterwards (0 when moves aren't metered).</summary>
    public double MovedThisRound
    {
        get => ReadProperty(MovedThisRoundProperty);
        private set => LoadProperty(MovedThisRoundProperty, value);
    }

    public static readonly PropertyInfo<double> WalkedMetersProperty = RegisterProperty<double>(nameof(WalkedMeters));
    /// <summary>The meters this move walked (the way to where it ended, round walls and up to a stop), metered or
    /// not; 0 when it wasn't made.</summary>
    public double WalkedMeters
    {
        get => ReadProperty(WalkedMetersProperty);
        private set => LoadProperty(WalkedMetersProperty, value);
    }

    public static readonly PropertyInfo<int> LimitMetersProperty = RegisterProperty<int>(nameof(LimitMeters));
    /// <summary>The round's movement limit afterwards (difficult terrain not counted), when the move
    /// was metered; 0 otherwise (out of combat, or the GM's move).</summary>
    public int LimitMeters
    {
        get => ReadProperty(LimitMetersProperty);
        private set => LoadProperty(LimitMetersProperty, value);
    }

    /// <summary>Moves token <paramref name="tokenId"/>'s middle to (<paramref name="x"/>, <paramref name="y"/>), in squares.</summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, Guid tokenId, double x, double y,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork, [Inject] ApplicationContext applicationContext,
        [Inject] IDataPortal<CharacterEdit> characterPortal, [Inject] CombatService combat, [Inject] ICharacterItemDal itemDal,
        [Inject(AllowNull = true)] IMapUpdateService? updates, [Inject(AllowNull = true)] IActivityLogService? activityLog,
        [Inject(AllowNull = true)] ITimeEventPublisher? publisher, [Inject(AllowNull = true)] ILogger<TokenMover>? logger,
        [Inject(AllowNull = true)] SceneTriggers? triggers) =>
        MoveAsync(tableId, tokenId, [new MapPoint(x, y)], null, ActionCostType.OneAPOneFat,
            tableDal, sceneDal, unitOfWork, applicationContext, characterPortal, combat, itemDal, updates, activityLog, publisher, logger, triggers);

    /// <summary>
    /// A player's move in combat that takes the round past what it allows, with the sprint
    /// <see cref="SprintOffer"/> offered: the token's character takes <paramref name="sprint"/>
    /// (paid with <paramref name="costType"/> through <see cref="CombatService.Sprint"/> on the
    /// stored character) and the token moves, in one unit of work; a sprint refused, or one that
    /// still doesn't allow the move, changes nothing. A move that fits without it isn't charged.
    /// The GM's moves are never charged (the sprint is ignored).
    /// </summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, Guid tokenId, double x, double y, SprintKind sprint, ActionCostType costType,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork, [Inject] ApplicationContext applicationContext,
        [Inject] IDataPortal<CharacterEdit> characterPortal, [Inject] CombatService combat, [Inject] ICharacterItemDal itemDal,
        [Inject(AllowNull = true)] IMapUpdateService? updates, [Inject(AllowNull = true)] IActivityLogService? activityLog,
        [Inject(AllowNull = true)] ITimeEventPublisher? publisher, [Inject(AllowNull = true)] ILogger<TokenMover>? logger,
        [Inject(AllowNull = true)] SceneTriggers? triggers) =>
        MoveAsync(tableId, tokenId, [new MapPoint(x, y)], sprint, costType,
            tableDal, sceneDal, unitOfWork, applicationContext, characterPortal, combat, itemDal, updates, activityLog, publisher, logger, triggers);

    /// <summary>
    /// Moves token <paramref name="tokenId"/> along <paramref name="path"/> (squares: the waypoints after
    /// where it stands, the last one where it ends; stage 10, an NPC agent's move round walls), checked
    /// and metered as a whole the way a straight move is; with <paramref name="sprint"/> as the overload
    /// above. An NPC agent moves the table's NPCs this way, as a player moves their own token.
    /// </summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, Guid tokenId, MapPoint[] path, SprintKind sprint, ActionCostType costType,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork, [Inject] ApplicationContext applicationContext,
        [Inject] IDataPortal<CharacterEdit> characterPortal, [Inject] CombatService combat, [Inject] ICharacterItemDal itemDal,
        [Inject(AllowNull = true)] IMapUpdateService? updates, [Inject(AllowNull = true)] IActivityLogService? activityLog,
        [Inject(AllowNull = true)] ITimeEventPublisher? publisher, [Inject(AllowNull = true)] ILogger<TokenMover>? logger,
        [Inject(AllowNull = true)] SceneTriggers? triggers) =>
        MoveAsync(tableId, tokenId, path, sprint, costType,
            tableDal, sceneDal, unitOfWork, applicationContext, characterPortal, combat, itemDal, updates, activityLog, publisher, logger, triggers);

    /// <summary>Moves token <paramref name="tokenId"/> along <paramref name="path"/> (squares), without a sprint.</summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, Guid tokenId, MapPoint[] path,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork, [Inject] ApplicationContext applicationContext,
        [Inject] IDataPortal<CharacterEdit> characterPortal, [Inject] CombatService combat, [Inject] ICharacterItemDal itemDal,
        [Inject(AllowNull = true)] IMapUpdateService? updates, [Inject(AllowNull = true)] IActivityLogService? activityLog,
        [Inject(AllowNull = true)] ITimeEventPublisher? publisher, [Inject(AllowNull = true)] ILogger<TokenMover>? logger,
        [Inject(AllowNull = true)] SceneTriggers? triggers) =>
        MoveAsync(tableId, tokenId, path, null, ActionCostType.OneAPOneFat,
            tableDal, sceneDal, unitOfWork, applicationContext, characterPortal, combat, itemDal, updates, activityLog, publisher, logger, triggers);

    private async Task MoveAsync(Guid tableId, Guid tokenId, IReadOnlyList<MapPoint> path, SprintKind? sprint, ActionCostType costType,
        ITableDal tableDal, ISceneDal sceneDal, IUnitOfWork unitOfWork, ApplicationContext applicationContext,
        IDataPortal<CharacterEdit> characterPortal, CombatService combat, ICharacterItemDal itemDal,
        IMapUpdateService? updates, IActivityLogService? activityLog, ITimeEventPublisher? publisher, ILogger<TokenMover>? logger,
        SceneTriggers? triggers)
    {
        if (path == null || path.Count == 0)
            throw new ArgumentException("A move needs somewhere to go.", nameof(path));
        var isGm = await AccessChecks.IsTableGameMasterAsync(applicationContext, tableId);
        // For the activity log, after the unit of work: the sprint taken, reaches left
        var log = new List<(string Text, string Source)>();
        var logged = true;
        int? sprinted = null;
        // Region triggers the move fired (stage 9), dispatched once it is saved
        var fired = RegionMovePlan.None;
        MapDocumentDto? firedIn = null;
        var spent = false;
        var sceneId = await unitOfWork.RunAsync(async () =>
        {
            log.Clear();
            sprinted = null;
            SprintTaken = TokenRoundSprint.None;
            fired = RegionMovePlan.None;
            firedIn = null;
            spent = false;
            WalkedMeters = 0;
            var token = await sceneDal.GetTokenAsync(tokenId)
                ?? throw new InvalidOperationException(SceneMessages.TokenGone);
            // The log is the table's: an NPC hidden from players (an NPC agent may move one) moves unlogged
            logged = SceneView.PlayersSee(token);
            SceneDto scene;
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
            var table = await tableDal.GetTableAsync(tableId);
            // A player moves tokens on the map that's up (whose lock is the one that counts)
            if (!isGm && table.ActiveSceneId != scene.Id)
                throw new InvalidOperationException(SceneMessages.SceneNotUp);
            if (scene.TokensLocked && !isGm)
                throw new InvalidOperationException(SceneMessages.TokensLocked);
            // The way: from where the token is stored through each waypoint (one: the drop), on the map
            var way = new List<(double X, double Y)> { (token.X, token.Y) };
            way.AddRange(path.Select(p => SceneCommand.Clamp(scene, p.X, p.Y)));
            var (cx, cy) = way[^1];
            // A player's move stops at the first wall, closed door or impassable ground on the way;
            // the GM moves tokens anywhere
            if (!isGm)
            {
                var move = MapMoves.Walk(scene.Document, way);
                way = move.Walked;
                (cx, cy) = SceneCommand.Clamp(scene, way[^1].X, way[^1].Y);
                way[^1] = (cx, cy);
                BlockedReason = move.Reason ?? string.Empty;
            }
            // Regions (stage 9): the triggers the path fires; a stop trigger ends a player's move
            // at the region's edge, before it is metered (the GM's moves go where they are dropped)
            // (along the way walked: an NPC agent's move round walls has several legs)
            var plan = triggers == null ? RegionMovePlan.None
                : RegionTriggers.PlanMove(scene.Document, token, way, stops: !isGm);
            if (plan.StopAt is { } stopAt)
            {
                (cx, cy) = SceneCommand.Clamp(scene, stopAt.X, stopAt.Y);
                way = [.. plan.Walked ?? [way[0], stopAt]];
                way[^1] = (cx, cy);
                BlockedReason = RegionMessages.Stopped;
            }

            // In combat (stage 8): a player's move is metered against the round's allowance; the
            // GM's never is. The GM moving an NPC is the NPC moving, so it is recorded (for the
            // moving flags); the GM moving a player character is placing or correcting it, so not
            var name = token.Character is { Name: { Length: > 0 } n } ? n : token.Name;
            var metered = !isGm && table.IsInCombat;
            var recorded = table.IsInCombat && token.Kind == SceneTokenKind.Character
                && (!isGm || token.Character?.IsNpc == true);
            var moved = token.MovedThisRound;
            var roundSprint = token.RoundSprint;
            var roundDifficult = token.RoundDifficultTerrain;
            // Stage 21: a prone token crawls (1 m a round, no sprint)
            var prone = token.Posture == TokenPosture.Prone;
            // A character who can't act (dead, passed out, no FAT, VIT 1) doesn't move under its own
            // power in combat; the GM can still move the token
            if (metered && token.Character is { } who && MapMovement.CannotActReason(who) is { } cannotAct)
                throw new InvalidOperationException($"{cannotAct}: the token can't be moved this round (the GM can move it).");
            if (recorded)
            {
                var (meters, crosses) = MapMovement.Measure(scene.Document, way);
                // Difficult terrain crossed this round, by this move or an earlier one, lowers the
                // limit for the whole round (splitting a move doesn't get round it)
                roundDifficult |= crosses;
                var difficult = roundDifficult;
                if (metered)
                {
                    // A full-round sprint is a full-round action: spoiled (an active defense, dropped), it
                    // gives no more movement this round
                    if (roundSprint == TokenRoundSprint.FullRound && token.CharacterId is { } sprinterId
                        && FullRoundActions.Current(await characterPortal.FetchAsync(sprinterId)) is not { Payload.Kind: FullRoundActionKind.Sprint })
                        throw new InvalidOperationException($"{name}'s full-round sprint was spoiled: no more movement this round.");
                    var check = MapMovement.Check(name, moved, meters, roundSprint, difficult, prone);
                    if (!check.Allowed && sprint != null && prone)
                        throw new InvalidOperationException(MapMovement.ProneSprintRefusal(name));
                    if (!check.Allowed && sprint is { } kind && token.CharacterId is { } characterId)
                    {
                        // Pay for the sprint on the character as stored, then move; a refusal, or
                        // a sprint that still doesn't allow it, undoes the lot
                        if (MapMovement.From(kind) <= roundSprint)
                            throw new InvalidOperationException($"{name} has already taken {MapMovement.Allows(roundSprint)} this round. {check.Refusal}");
                        var character = await characterPortal.FetchAsync(characterId);
                        var outcome = combat.Sprint(character, kind, ActionCost.For(costType), prone);
                        _ = await character.SaveAsync();
                        roundSprint = MapMovement.From(kind);
                        check = MapMovement.Check(name, moved, meters, roundSprint, difficult);
                        if (!check.Allowed)
                            throw new InvalidOperationException(check.Refusal);
                        if (outcome.ConcentrationNote is { } note)
                            log.Add((note, name));
                        log.Add((outcome.Describe(name), name));
                        sprinted = characterId;
                        SprintTaken = roundSprint;
                    }
                    else if (!check.Allowed)
                    {
                        // Not moved: say why, and offer the sprint that would allow it
                        Refusal = check.Refusal;
                        SprintOffer = check.SprintNeeded;
                        if (MapMovement.KindOf(check.SprintNeeded) is { } offer && token.CharacterId is { } offeredFor)
                        {
                            var character = await characterPortal.FetchAsync(offeredFor);
                            SprintCostType = ActionCost.DefaultType(character.ActionPoints.Available, character.Fatigue.Value);
                            SprintOfferRefusal = CombatService.SprintRefusal(character, offer, ActionCost.For(SprintCostType)) ?? string.Empty;
                        }
                        BlockedReason = string.Empty;
                        X = token.X;
                        Y = token.Y;
                        MovedThisRound = moved;
                        LimitMeters = MapMovement.LimitMeters(roundSprint, token.RoundDifficultTerrain, prone);
                        return (int?)null;
                    }
                    LimitMeters = MapMovement.LimitMeters(roundSprint, difficult, prone);
                    // Leaving an opponent's reach is the GM's to judge (an opportunity attack?)
                    foreach (var opponent in await LeftReachAsync(token, scene, (cx, cy), sceneDal, itemDal))
                        log.Add(($"{name} leaves {opponent}'s reach (may allow an opportunity attack, GM's call).", name));
                }
                moved += meters;
                await sceneDal.SetRoundMovementAsync(tokenId, moved, roundSprint, roundDifficult);
                MovedThisRound = moved;
            }
            await sceneDal.MoveTokenAsync(tokenId, cx, cy);
            X = cx;
            Y = cy;
            WalkedMeters = MapMovement.Measure(scene.Document, way).Meters;
            // Once-only triggers are spent with the move, in its unit of work
            if (plan.Hits.Count > 0)
            {
                if (RegionTriggers.MarkFired(plan.Hits))
                {
                    await sceneDal.SaveSceneDocumentAsync(scene);
                    spent = true;
                }
                fired = plan;
                firedIn = scene.Document;
            }
            return (int?)scene.Id;
        });
        // The move is saved: from here on nothing may fail the command
        if (sceneId != null)
            SceneCommand.Publish(updates, new MapUpdateMessage
            {
                TableId = tableId,
                Kind = MapUpdateKind.TokenMoved,
                SceneId = sceneId,
                TokenId = tokenId,
                X = X,
                Y = Y
            });
        if (activityLog != null && logged)
            foreach (var (text, source) in log)
                activityLog.Publish(tableId, text, source, ActivityCategory.Combat);
        // A once-only trigger spent: the GM's region editor shows it
        if (spent && sceneId is { } spentIn)
            SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.RegionsChanged, SceneId = spentIn });
        // The GM is asked about the triggers the move fired, or automatic ones are done (failures only log)
        if (sceneId is { } firedScene && triggers != null && firedIn != null && fired.Hits.Count > 0)
        {
            var stopped = fired.StopAt == null ? null
                : fired.Hits.Where(h => h.Trigger.StopToken).Select(h => h.Trigger.Id).ToHashSet();
            try
            {
                await triggers.DispatchAsync(tableId, firedScene, firedIn, fired.Hits, stopped);
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Dispatching the map triggers of a move at table {TableId} failed", tableId);
            }
        }
        // The sprint changed the stored character: the pages showing it reload (a failure only
        // logs; the Play page that sprinted reloads through its owner anyway)
        if (sprinted is { } sprinter && publisher != null)
        {
            try
            {
                if (!publisher.IsConnected)
                    await publisher.ConnectAsync();
                await publisher.PublishCharacterUpdateAsync(new CharacterUpdateMessage
                {
                    CharacterId = sprinter,
                    CampaignId = tableId.ToString(),
                    UpdateType = CharacterUpdateType.StatsChanged,
                    Description = "Sprinted on the map"
                });
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Publishing the update of character {CharacterId} after a sprint on the map failed", sprinter);
            }
        }
    }

    /// <summary>
    /// Whether two characters are on opposite sides: player characters and friendly NPCs against
    /// hostile NPCs (a neutral NPC is nobody's opponent).
    /// </summary>
    private static bool Opposed(SceneTokenCharacterDto a, SceneTokenCharacterDto b)
    {
        static int Side(SceneTokenCharacterDto c) => !c.IsNpc || c.Disposition == NpcDisposition.Friendly ? 1
            : c.Disposition == NpcDisposition.Hostile ? -1 : 0;
        return Side(a) * Side(b) < 0;
    }

    /// <summary>
    /// The opponents (<see cref="Opposed"/>: a player character's are hostile NPCs) who can act and
    /// whose melee reach <paramref name="token"/> was within before moving to <paramref name="to"/>
    /// and isn't after (MOVEMENT.md "Leaving Melee Range"). An opponent's reach is the longest of its
    /// equipped melee weapons (stage 17, <see cref="MeleeReach.Longest(IEnumerable{CharacterItem})"/>;
    /// 1 unarmed), by distance only. NPCs hidden from players are left out: the log is the table's.
    /// </summary>
    private static async Task<List<string>> LeftReachAsync(SceneTokenDto token, SceneDto scene, (double X, double Y) to,
        ISceneDal sceneDal, ICharacterItemDal itemDal)
    {
        var left = new List<string>();
        if (token.Character is not { } mover)
            return left;
        var mps = MapWallMapping.MetersPerSquare(scene.Document);
        var before = MapQueries.Footprint(token, mps);
        var after = before with { Center = new MapPoint(to.X * mps, to.Y * mps) };
        foreach (var other in await sceneDal.GetTokensAsync(scene.Id))
        {
            if (other.Id == token.Id || other.Kind != SceneTokenKind.Character || other.Character is not { } them
                || other.CharacterId is not { } otherId
                || !Opposed(mover, them) || !SceneView.PlayersSee(other, scene.Document)
                // Only an opponent who can act could take the opportunity
                || MapMovement.CannotActReason(them) != null)
                continue;
            var at = MapQueries.Footprint(other, mps);
            var wasAt = MapGeometry.Distance(before, at);
            // Beyond the longest reach there is (or still within the shortest): no need to look at its weapons
            if (!MeleeReach.InReach(wasAt, GameRules.MaxMeleeReach))
                continue;
            var isAt = MapGeometry.Distance(after, at);
            if (MeleeReach.InReach(isAt, GameRules.MeleeReach))
                continue;
            var reach = MeleeReach.Longest(await itemDal.GetEquippedItemsWithTemplatesAsync(otherId));
            if (MeleeReach.InReach(wasAt, reach) && !MeleeReach.InReach(isAt, reach))
                left.Add(string.IsNullOrWhiteSpace(them.Name) ? other.Name : them.Name);
        }
        return left;
    }
}

/// <summary>
/// Records a sprint a character took off the map (the Play page's Sprint, paid there through
/// <see cref="CombatService.Sprint"/>) on its token on the table's active scene, so the round's
/// movement limit rises with it (design/BATTLE_MAP.md "Built (stage 8)"; sprints don't add up: a
/// higher sprint already taken stays). Nothing happens out of combat, without an active scene or
/// without a token there, or for a prone token (stage 21: it crawls, and a sprint it couldn't take
/// doesn't count once it stands). Whoever may change the character may record it.
/// </summary>
[Serializable]
public class TokenSprintRecorder : CommandBase<TokenSprintRecorder>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(TokenSprintRecorder), new CharacterAccessRule(Csla.Rules.AuthorizationActions.EditObject, write: true, criteriaIndex: 0));
    }

    public static readonly PropertyInfo<bool> RecordedProperty = RegisterProperty<bool>(nameof(Recorded));
    /// <summary>Whether a token's round sprint was recorded.</summary>
    public bool Recorded
    {
        get => ReadProperty(RecordedProperty);
        private set => LoadProperty(RecordedProperty, value);
    }

    /// <summary>Character <paramref name="characterId"/> took <paramref name="sprint"/> at table <paramref name="tableId"/>.</summary>
    [Execute]
    private async Task ExecuteAsync(int characterId, Guid tableId, SprintKind sprint,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork,
        [Inject(AllowNull = true)] IMapUpdateService? updates)
    {
        var sceneId = await unitOfWork.RunAsync(async () =>
        {
            GameTable table;
            try
            {
                table = await tableDal.GetTableAsync(tableId);
            }
            catch (NotFoundException)
            {
                return (int?)null;
            }
            if (!table.IsInCombat || table.ActiveSceneId is not { } activeId)
                return null;
            var token = (await sceneDal.GetTokensAsync(activeId))
                .FirstOrDefault(t => t.Kind == SceneTokenKind.Character && t.CharacterId == characterId);
            if (token == null || token.Posture == TokenPosture.Prone)
                return null;
            await sceneDal.RaiseRoundSprintAsync(token.Id, MapMovement.From(sprint));
            return (int?)activeId;
        });
        Recorded = sceneId != null;
        if (sceneId != null)
            SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.TokensChanged, SceneId = sceneId });
    }
}

/// <summary>The table's game master locks token movement on the active scene (players can't move theirs), or unlocks it.</summary>
[Serializable]
public class TokenLockSetter : CommandBase<TokenLockSetter>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(TokenLockSetter), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    [Execute]
    private async Task ExecuteAsync(Guid tableId, bool locked,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork,
        [Inject(AllowNull = true)] IMapUpdateService? updates)
    {
        var sceneId = await unitOfWork.RunAsync(async () =>
        {
            var scene = await SceneCommand.ActiveSceneAsync(tableId, tableDal, sceneDal);
            await sceneDal.SetTokensLockedAsync(scene.Id, locked);
            return scene.Id;
        });
        SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.LockChanged, SceneId = sceneId });
    }
}

/// <summary>
/// A member of the table pings a point on the active scene: every map view at the table shows it
/// briefly. Nothing is stored.
/// </summary>
[Serializable]
public class MapPinger : CommandBase<MapPinger>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(MapPinger), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.Member, criteriaIndex: 0));
    }

    [Execute]
    private async Task ExecuteAsync(Guid tableId, double x, double y,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] ApplicationContext applicationContext,
        [Inject(AllowNull = true)] IMapUpdateService? updates)
    {
        var scene = await SceneCommand.ActiveSceneAsync(tableId, tableDal, sceneDal);
        var user = applicationContext.User;
        var me = ThreaPrincipal.PlayerId(user) ?? 0;
        string by;
        if (ThreaPrincipal.AgentTableId(user) != null)
            by = "NPC agent";
        else if (await AccessChecks.IsTableGameMasterAsync(applicationContext, tableId))
            by = "GM";
        else
            by = (await tableDal.GetTableCharactersAsync(tableId)).Where(tc => tc.PlayerId == me)
                .Select(tc => tc.CharacterName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? "A player";
        var (cx, cy) = SceneCommand.Clamp(scene, x, y);
        SceneCommand.Publish(updates, new MapUpdateMessage
        {
            TableId = tableId,
            Kind = MapUpdateKind.Ping,
            SceneId = scene.Id,
            X = cx,
            Y = cy,
            By = by,
            ByPlayerId = me
        });
    }
}

/// <summary>Where tokens go when several are placed at once.</summary>
public static class TokenLayout
{
    /// <summary>
    /// Whether tokens settle in the middle of a square on a grid of <paramref name="metersPerSquare"/>
    /// (unset: <see cref="GameRules.DefaultMetersPerSquare"/>): only on a square grid whose squares are at
    /// most <see cref="GameRules.TokenSnapMaxMetersPerSquare"/>. The canvas reads it from the scene
    /// (`SceneView.SnapTokens`).
    /// </summary>
    public static bool SnapsToSquares(double metersPerSquare, MapGridKind kind = MapGridKind.Square) =>
        kind == MapGridKind.Square
        && (metersPerSquare > 0 ? metersPerSquare : GameRules.DefaultMetersPerSquare) <= GameRules.TokenSnapMaxMetersPerSquare;

    /// <summary>
    /// Up to <paramref name="count"/> places around <paramref name="center"/> on a map of
    /// <paramref name="widthSquares"/> × <paramref name="heightSquares"/> squares of
    /// <paramref name="metersPerSquare"/> (unset: <see cref="GameRules.DefaultMetersPerSquare"/>), a grid of
    /// <paramref name="kind"/>. Where tokens snap (<see cref="SnapsToSquares"/>), square middles: its own
    /// square first, then the squares around it, nearest first (ties clockwise from the right), skipping
    /// squares off the map and squares whose middle has a token within half a square
    /// (<paramref name="occupied"/>). On bigger squares and gridless maps the same over points
    /// <see cref="GameRules.DefaultMetersPerSquare"/> apart starting at the center itself (a lattice
    /// through it), skipping points with a token nearer than that, so tokens stand close together, not a
    /// big square apart (token sizes aren't read: a bigger token can still overlap). Fewer when the map
    /// runs out of room.
    /// </summary>
    public static List<MapPoint> Spread(MapPoint center, int count, int widthSquares, int heightSquares, IEnumerable<MapPoint> occupied,
        double metersPerSquare = GameRules.DefaultMetersPerSquare, MapGridKind kind = MapGridKind.Square)
    {
        var result = new List<MapPoint>();
        if (count <= 0 || widthSquares <= 0 || heightSquares <= 0)
            return result;
        var taken = occupied.ToList();
        if (!SnapsToSquares(metersPerSquare, kind))
        {
            var mps = metersPerSquare > 0 ? metersPerSquare : GameRules.DefaultMetersPerSquare;
            return SpreadFree(center, count, widthSquares, heightSquares, taken, GameRules.DefaultMetersPerSquare / mps,
                MapFootprint.HumanSize / 2 / mps, result);
        }
        var cx = (int)Math.Clamp(Math.Floor(center.X), 0, widthSquares - 1);
        var cy = (int)Math.Clamp(Math.Floor(center.Y), 0, heightSquares - 1);
        var maxRing = Math.Max(widthSquares, heightSquares);
        for (var ring = 0; ring <= maxRing && result.Count < count; ring++)
        {
            var cells = new List<(int X, int Y)>();
            for (var dx = -ring; dx <= ring; dx++)
                for (var dy = -ring; dy <= ring; dy++)
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == ring)
                        cells.Add((dx, dy));
            foreach (var (dx, dy) in cells
                .OrderBy(c => c.X * c.X + c.Y * c.Y)
                .ThenBy(c => (Math.Atan2(c.Y, c.X) + 2 * Math.PI) % (2 * Math.PI)))
            {
                int sx = cx + dx, sy = cy + dy;
                if (sx < 0 || sy < 0 || sx >= widthSquares || sy >= heightSquares)
                    continue;
                var middle = new MapPoint(sx + 0.5, sy + 0.5);
                if (taken.Any(p => Math.Abs(p.X - middle.X) < 0.5 && Math.Abs(p.Y - middle.Y) < 0.5))
                    continue;
                result.Add(middle);
                taken.Add(middle);
                if (result.Count == count)
                    break;
            }
        }
        return result;
    }

    /// <summary><see cref="Spread"/> off the squares: points <paramref name="step"/> squares apart round the center, none
    /// nearer than a step to a taken one, and at least <paramref name="inset"/> squares (half a person) inside the map's
    /// edges, so a token isn't placed half off the map (the middle of the map when it's narrower than that).</summary>
    private static List<MapPoint> SpreadFree(MapPoint center, int count, int widthSquares, int heightSquares,
        List<MapPoint> taken, double step, double inset, List<MapPoint> result)
    {
        double minX = Math.Min(inset, widthSquares / 2.0), maxX = widthSquares - minX;
        double minY = Math.Min(inset, heightSquares / 2.0), maxY = heightSquares - minY;
        var cx = Math.Clamp(center.X, minX, maxX);
        var cy = Math.Clamp(center.Y, minY, maxY);
        var maxRing = (int)Math.Ceiling(Math.Max(widthSquares, heightSquares) / step);
        // A point exactly a step from a taken one is free (rounding aside)
        var apart = step * (1 - 1e-9);
        for (var ring = 0; ring <= maxRing && result.Count < count; ring++)
        {
            var cells = new List<(int X, int Y)>();
            for (var dx = -ring; dx <= ring; dx++)
                for (var dy = -ring; dy <= ring; dy++)
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == ring)
                        cells.Add((dx, dy));
            foreach (var (dx, dy) in cells
                .OrderBy(c => c.X * c.X + c.Y * c.Y)
                .ThenBy(c => (Math.Atan2(c.Y, c.X) + 2 * Math.PI) % (2 * Math.PI)))
            {
                var spot = new MapPoint(cx + dx * step, cy + dy * step);
                if (spot.X < minX || spot.Y < minY || spot.X > maxX || spot.Y > maxY)
                    continue;
                if (taken.Any(p => Math.Abs(p.X - spot.X) < apart && Math.Abs(p.Y - spot.Y) < apart
                        && Math.Sqrt((p.X - spot.X) * (p.X - spot.X) + (p.Y - spot.Y) * (p.Y - spot.Y)) < apart))
                    continue;
                result.Add(spot);
                taken.Add(spot);
                if (result.Count == count)
                    break;
            }
        }
        return result;
    }
}
