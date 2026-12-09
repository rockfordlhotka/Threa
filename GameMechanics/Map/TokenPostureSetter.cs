using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Messaging;
using GameMechanics.Security;
using Microsoft.Extensions.Logging;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

// Prone and crouching (design/BATTLE_MAP.md "Decisions on #293", "Prone and crouching (stage 21)"; MOVEMENT.md
// "Prone and Crouching"; Rocky 2026-12-08): a character token's posture. Going down (to a crouch, or prone) is
// free, and so is rising from a crouch; standing up from prone (to standing or a crouch) is an action in combat,
// paid through CombatService.StandUp. A prone token crawls (MapMovement: 1 m a round, no sprint); crouching and
// prone fill in the defense's +2 TV against a ranged attack (MapTargeting.DefenderProne / DefenderCrouching).

/// <summary>
/// Sets a character token's <see cref="SceneTokenDto.Posture"/> (design/BATTLE_MAP.md "Prone and crouching
/// (stage 21)"): who may move a token may set it (<see cref="AccessChecks.CanMoveTokenAsync"/>: a player their own
/// character's, the GM any, the table's NPC agent its NPCs'). Refused, as a move is, while the GM has locked
/// tokens (not the GM), off the table's active scene for a player, and in combat for a character who can't act
/// (its player or agent; the GM can). Dropping to a crouch or prone, and rising from a crouch, are free. Standing up
/// from prone in combat is an action for a player or the agent: without a cost it isn't done and
/// <see cref="ActionNeeded"/> says so (with the cost to offer and why the character can't pay it); with a cost it
/// is paid on the stored character through <see cref="CombatService.StandUp"/> and the posture changes, in one unit
/// of work. Out of combat, and for the GM, it is free (the GM's changes are never charged, as the GM's moves aren't).
/// Publishes <see cref="MapUpdateKind.TokensChanged"/>; in combat the change is logged for the table.
/// </summary>
[Serializable]
public class TokenPostureSetter : CommandBase<TokenPostureSetter>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(TokenPostureSetter), new TokenMoveRule(Csla.Rules.AuthorizationActions.EditObject));
    }

    /// <summary>Only a character token has a posture.</summary>
    public const string NotACharacter = "Only a character's token stands, crouches or lies prone.";

    public static readonly PropertyInfo<TokenPosture> PostureProperty = RegisterProperty<TokenPosture>(nameof(Posture));
    /// <summary>The token's posture afterwards (as it was when the change wasn't made).</summary>
    public TokenPosture Posture
    {
        get => ReadProperty(PostureProperty);
        private set => LoadProperty(PostureProperty, value);
    }

    public static readonly PropertyInfo<bool> ChangedProperty = RegisterProperty<bool>(nameof(Changed));
    /// <summary>Whether the posture changed (the posture it already has changes nothing).</summary>
    public bool Changed
    {
        get => ReadProperty(ChangedProperty);
        private set => LoadProperty(ChangedProperty, value);
    }

    public static readonly PropertyInfo<bool> ActionNeededProperty = RegisterProperty<bool>(nameof(ActionNeeded));
    /// <summary>
    /// Standing up from prone in combat is an action, and no cost was given: nothing changed. Run it again with a
    /// cost (<see cref="CostType"/> to offer first) unless <see cref="ActionRefusal"/> says the character can't.
    /// </summary>
    public bool ActionNeeded
    {
        get => ReadProperty(ActionNeededProperty);
        private set => LoadProperty(ActionNeededProperty, value);
    }

    public static readonly PropertyInfo<string?> ActionRefusalProperty = RegisterProperty<string?>(nameof(ActionRefusal));
    /// <summary>With <see cref="ActionNeeded"/>: why the character can't stand up now at <see cref="CostType"/>
    /// (<see cref="CombatService.StandUpRefusal"/>), or empty.</summary>
    public string? ActionRefusal
    {
        get => ReadProperty(ActionRefusalProperty);
        private set => LoadProperty(ActionRefusalProperty, value);
    }

    public static readonly PropertyInfo<ActionCostType> CostTypeProperty = RegisterProperty<ActionCostType>(nameof(CostType));
    /// <summary>With <see cref="ActionNeeded"/>: the cost to offer first (<see cref="ActionCost.DefaultType"/>); after
    /// a paid stand-up, the cost paid.</summary>
    public ActionCostType CostType
    {
        get => ReadProperty(CostTypeProperty);
        private set => LoadProperty(CostTypeProperty, value);
    }

    public static readonly PropertyInfo<bool> PaidProperty = RegisterProperty<bool>(nameof(Paid));
    /// <summary>Standing up was paid as an action (in combat, a player's or the agent's).</summary>
    public bool Paid
    {
        get => ReadProperty(PaidProperty);
        private set => LoadProperty(PaidProperty, value);
    }

    /// <summary>
    /// Sets token <paramref name="tokenId"/>'s posture to <paramref name="posture"/>, free; standing up from prone in
    /// combat (a player's or the agent's) isn't done: <see cref="ActionNeeded"/>.
    /// </summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, Guid tokenId, TokenPosture posture,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork, [Inject] ApplicationContext applicationContext,
        [Inject] IDataPortal<CharacterEdit> characterPortal, [Inject] CombatService combat,
        [Inject(AllowNull = true)] IMapUpdateService? updates, [Inject(AllowNull = true)] IActivityLogService? activityLog,
        [Inject(AllowNull = true)] ITimeEventPublisher? publisher, [Inject(AllowNull = true)] ILogger<TokenPostureSetter>? logger) =>
        SetAsync(tableId, tokenId, posture, null, tableDal, sceneDal, unitOfWork, applicationContext, characterPortal, combat,
            updates, activityLog, publisher, logger);

    /// <summary>
    /// Sets token <paramref name="tokenId"/>'s posture to <paramref name="posture"/>; standing up from prone in combat
    /// (a player's or the agent's) is paid with <paramref name="costType"/> on the stored character, in the same unit of
    /// work (refused: nothing changes). A change that is free isn't charged.
    /// </summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, Guid tokenId, TokenPosture posture, ActionCostType costType,
        [Inject] ITableDal tableDal, [Inject] ISceneDal sceneDal, [Inject] IUnitOfWork unitOfWork, [Inject] ApplicationContext applicationContext,
        [Inject] IDataPortal<CharacterEdit> characterPortal, [Inject] CombatService combat,
        [Inject(AllowNull = true)] IMapUpdateService? updates, [Inject(AllowNull = true)] IActivityLogService? activityLog,
        [Inject(AllowNull = true)] ITimeEventPublisher? publisher, [Inject(AllowNull = true)] ILogger<TokenPostureSetter>? logger) =>
        SetAsync(tableId, tokenId, posture, costType, tableDal, sceneDal, unitOfWork, applicationContext, characterPortal, combat,
            updates, activityLog, publisher, logger);

    private async Task SetAsync(Guid tableId, Guid tokenId, TokenPosture posture, ActionCostType? costType,
        ITableDal tableDal, ISceneDal sceneDal, IUnitOfWork unitOfWork, ApplicationContext applicationContext,
        IDataPortal<CharacterEdit> characterPortal, CombatService combat,
        IMapUpdateService? updates, IActivityLogService? activityLog, ITimeEventPublisher? publisher, ILogger<TokenPostureSetter>? logger)
    {
        if (!Enum.IsDefined(posture))
            throw new ArgumentException("A posture is Standing, Crouching or Prone.", nameof(posture));
        var isGm = await AccessChecks.IsTableGameMasterAsync(applicationContext, tableId);
        var log = new List<(string Text, string Source)>();
        var logged = true;
        int? payer = null;
        var sceneId = await unitOfWork.RunAsync(async () =>
        {
            log.Clear();
            payer = null;
            Paid = false;
            ActionNeeded = false;
            ActionRefusal = string.Empty;
            var token = await sceneDal.GetTokenAsync(tokenId)
                ?? throw new InvalidOperationException(SceneMessages.TokenGone);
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
            if (token.Kind != SceneTokenKind.Character)
                throw new InvalidOperationException(NotACharacter);
            var table = await tableDal.GetTableAsync(tableId);
            // The log is the table's: an NPC hidden from players changes posture unlogged
            logged = SceneView.PlayersSee(token);
            var name = token.Character is { Name: { Length: > 0 } n } ? n : token.Name;
            if (!isGm)
            {
                // As a move: a player on the map that's up, and not while locked; not a character who can't act
                if (table.ActiveSceneId != scene.Id)
                    throw new InvalidOperationException(SceneMessages.SceneNotUp);
                if (scene.TokensLocked)
                    throw new InvalidOperationException(SceneMessages.TokensLocked);
                if (table.IsInCombat && token.Character is { } who && MapMovement.CannotActReason(who) is { } cannotAct)
                    throw new InvalidOperationException($"{cannotAct}: {name} can't change posture this round (the GM can).");
            }
            Posture = token.Posture;
            if (token.Posture == posture)
            {
                Changed = false;
                return (int?)null;
            }
            // Standing up from prone (to standing or a crouch) is an action in combat; everything else is free
            var standingUp = token.Posture == TokenPosture.Prone;
            if (standingUp && table.IsInCombat && !isGm && token.CharacterId is { } characterId)
            {
                var character = await characterPortal.FetchAsync(characterId);
                if (costType is not { } paying)
                {
                    ActionNeeded = true;
                    CostType = ActionCost.DefaultType(character.ActionPoints.Available, character.Fatigue.Value);
                    ActionRefusal = CombatService.StandUpRefusal(character, ActionCost.For(CostType)) ?? string.Empty;
                    Changed = false;
                    return null;
                }
                var broke = combat.StandUp(character, ActionCost.For(paying));
                _ = await character.SaveAsync();
                Paid = true;
                CostType = paying;
                payer = characterId;
                if (broke is { } note)
                    log.Add((note, name));
                var cost = ActionCost.For(paying);
                log.Add(($"{name} stands up{(posture == TokenPosture.Crouching ? " into a crouch" : "")} (an action: {cost.AP} AP{(cost.FAT > 0 ? $" + {cost.FAT} FAT" : "")}).", name));
            }
            else if (table.IsInCombat)
            {
                log.Add((Describe(name, token.Posture, posture), name));
            }
            await sceneDal.SetTokenPostureAsync(tokenId, posture);
            Posture = posture;
            Changed = true;
            return (int?)scene.Id;
        });
        if (sceneId == null)
            return;
        // The canvas draws the posture, and a prone token's round limit changes: the views fetch again
        SceneCommand.Publish(updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.TokensChanged, SceneId = sceneId });
        if (activityLog != null && logged)
            foreach (var (text, source) in log)
                activityLog.Publish(tableId, text, source, ActivityCategory.Combat);
        // The stand-up changed the stored character: the pages showing it reload (a failure only logs)
        if (payer is { } paid && publisher != null)
        {
            try
            {
                if (!publisher.IsConnected)
                    await publisher.ConnectAsync();
                await publisher.PublishCharacterUpdateAsync(new CharacterUpdateMessage
                {
                    CharacterId = paid,
                    CampaignId = tableId.ToString(),
                    UpdateType = CharacterUpdateType.StatsChanged,
                    Description = "Stood up on the map"
                });
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Publishing the update of character {CharacterId} after standing up on the map failed", paid);
            }
        }
    }

    /// <summary>A free posture change as the table's log says it: "Alia drops prone.", "Alia crouches.", "Alia stands up."</summary>
    public static string Describe(string name, TokenPosture from, TokenPosture to) => (from, to) switch
    {
        (_, TokenPosture.Prone) => $"{name} drops prone.",
        (TokenPosture.Prone, TokenPosture.Crouching) => $"{name} gets up into a crouch.",
        (_, TokenPosture.Crouching) => $"{name} crouches.",
        _ => $"{name} stands up."
    };
}
