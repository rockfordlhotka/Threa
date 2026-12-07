using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.GamePlay;
using GameMechanics.Messaging;
using GameMechanics.Security;
using Microsoft.Extensions.Logging;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

// Firing region triggers (design/BATTLE_MAP.md "Regions and triggers", "Built (stage 9)"): moves
// (TokenMover) and round ends (TableTimeService) find the triggers that fire (RegionTriggers);
// SceneTriggers then asks the GM (a TriggerPrompt in the TriggerPromptQueue, shown as a card on the GM
// table's map panel) or, for an automatic trigger, does it at once and logs it. The GM answers a
// prompt with TriggerResolver (apply or ignore) and fires a trigger by hand with TriggerFirer.
// Triggers never roll: a trap that calls for a check tells the GM (the trigger's GM note).

/// <summary>A trigger that fired and is waiting for the GM to apply it or ignore it (GM only: it can give a trap away).</summary>
public sealed class TriggerPrompt
{
    public Guid Id { get; } = Guid.NewGuid();
    public required Guid TableId { get; init; }
    public required int SceneId { get; init; }
    public required Guid RegionId { get; init; }
    public required Guid TriggerId { get; init; }

    /// <summary>The token that set it off (null: nobody).</summary>
    public Guid? TokenId { get; init; }

    public required string TokenName { get; init; }
    public required string RegionName { get; init; }
    public required MapTriggerWhen When { get; init; }

    /// <summary>"Alia entered Pit trap (stopped at the edge)".</summary>
    public required string Summary { get; init; }

    /// <summary>What Apply would do ("put Prone on Alia"); empty when it only tells the GM.</summary>
    public required IReadOnlyList<string> Actions { get; init; }

    /// <summary>The trigger's note for the GM ("Dodge check TV 8 or fall: 2d6").</summary>
    public string? GmNote { get; init; }

    /// <summary>
    /// Not a question: what an automatic trigger did (or why it couldn't), for the GM to read and
    /// dismiss. <see cref="Actions"/> are what was done. The table's log only says what players
    /// could see happen, never the region or a message to one player.
    /// </summary>
    public bool IsNotice { get; init; }

    public DateTime CreatedAt { get; } = DateTime.UtcNow;
}

/// <summary>
/// One thing a trigger did: <see cref="ForGm"/> in full ("told Alia's player \"...\"", "revealed the
/// layer Secret room"); <see cref="ForTable"/> what the table may read in its activity log (null:
/// nothing: a message to one player, a layer or door that could give the map away, a failure).
/// </summary>
public sealed record TriggerOutcome(string ForGm, string? ForTable);

/// <summary>
/// The trigger prompts waiting for each table's GM. In memory (a singleton), as NPC agents'
/// proposals are: a server restart drops pending prompts (what fired was already logged for the GM's
/// map panel only; nothing was applied).
/// </summary>
public class TriggerPromptQueue
{
    private readonly object _lock = new();
    private readonly Dictionary<Guid, TriggerPrompt> _pending = [];

    /// <summary>Raised (outside the lock) with the table id whenever a table's prompts change.</summary>
    public event Action<Guid>? Changed;

    /// <summary>Adds a prompt; false (nothing added) when the same trigger already waits for the same token.</summary>
    internal bool Submit(TriggerPrompt prompt)
    {
        lock (_lock)
        {
            if (!prompt.IsNotice && _pending.Values.Any(p => !p.IsNotice && p.TableId == prompt.TableId && p.SceneId == prompt.SceneId
                && p.TriggerId == prompt.TriggerId && p.TokenId == prompt.TokenId))
                return false;
            _pending[prompt.Id] = prompt;
        }
        Changed?.Invoke(prompt.TableId);
        return true;
    }

    /// <summary>The table's prompts waiting for the GM, oldest first.</summary>
    public IReadOnlyList<TriggerPrompt> GetPending(Guid tableId)
    {
        lock (_lock)
            return _pending.Values.Where(p => p.TableId == tableId).OrderBy(p => p.CreatedAt).ToList();
    }

    public TriggerPrompt? Get(Guid promptId)
    {
        lock (_lock)
            return _pending.GetValueOrDefault(promptId);
    }

    /// <summary>Takes a prompt off the queue (the GM answered it); null when it's no longer there.</summary>
    internal TriggerPrompt? Take(Guid promptId)
    {
        TriggerPrompt? prompt;
        lock (_lock)
        {
            if (!_pending.Remove(promptId, out prompt))
                return null;
        }
        Changed?.Invoke(prompt.TableId);
        return prompt;
    }
}

/// <summary>
/// Fires a scene's region triggers (design/BATTLE_MAP.md "Built (stage 9)"): a GM-confirmed trigger
/// (the default) becomes a <see cref="TriggerPrompt"/>; an automatic one is done at once and logged,
/// unless the token is one players don't see (a hidden NPC: logging it would give it away), which
/// the GM is asked about instead. Doing a trigger: its message (to the table: the activity log and the
/// map; to the token's player: their map), the layers it reveals or hides (the scene's
/// <see cref="MapLayerDto.VisibleToPlayers"/>), the door it sets, the effect template it puts on the
/// token's character (<see cref="EffectSetter"/>'s path), and where it moves the token (no triggers
/// fire on the way). Called by the map's commands, which have checked who may (a player moving their
/// own token, the GM), never by pages.
/// </summary>
public sealed class SceneTriggers
{
    private readonly ITableDal _tableDal;
    private readonly ISceneDal _sceneDal;
    private readonly IEffectTemplateDal _templateDal;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IDataPortal<CharacterEdit> _characterPortal;
    private readonly IChildDataPortal<EffectRecord> _effectPortal;
    private readonly TriggerPromptQueue _prompts;
    private readonly IMapUpdateService? _updates;
    private readonly IActivityLogService? _activityLog;
    private readonly ITimeEventPublisher? _publisher;
    private readonly ILogger<SceneTriggers>? _logger;

    /// <summary>Who a trigger's message to the table is logged as.</summary>
    public const string LogSource = "Map";

    public SceneTriggers(ITableDal tableDal, ISceneDal sceneDal, IEffectTemplateDal templateDal, IUnitOfWork unitOfWork,
        IDataPortal<CharacterEdit> characterPortal, IChildDataPortal<EffectRecord> effectPortal, TriggerPromptQueue prompts,
        IMapUpdateService? updates = null, IActivityLogService? activityLog = null, ITimeEventPublisher? publisher = null,
        ILogger<SceneTriggers>? logger = null)
    {
        _tableDal = tableDal;
        _sceneDal = sceneDal;
        _templateDal = templateDal;
        _unitOfWork = unitOfWork;
        _characterPortal = characterPortal;
        _effectPortal = effectPortal;
        _prompts = prompts;
        _updates = updates;
        _activityLog = activityLog;
        _publisher = publisher;
        _logger = logger;
    }

    private static string NameOf(SceneTokenDto? token) =>
        token == null ? string.Empty : token.Character is { Name: { Length: > 0 } n } ? n : token.Name;

    /// <summary>
    /// Asks the GM about, or does, each of <paramref name="hits"/> on scene <paramref name="sceneId"/>
    /// (already marked fired, if once-only). <paramref name="stopped"/>: the triggers that stopped the
    /// move (the prompt says so). A failure is logged and doesn't stop the others: the move or round
    /// that fired them has happened.
    /// </summary>
    internal async Task DispatchAsync(Guid tableId, int sceneId, MapDocumentDto doc, IReadOnlyList<RegionTriggerHit> hits, ISet<Guid>? stopped = null)
    {
        foreach (var hit in hits)
        {
            var name = NameOf(hit.Token);
            var what = $"{(name.Length > 0 ? name : "A token")} {RegionTriggers.Verb(hit.When)} {hit.Region.Name}"
                + (stopped?.Contains(hit.Trigger.Id) == true ? " (stopped at the edge)" : "");
            TriggerPrompt Prompt(string summary, IReadOnlyList<string> actions, bool notice) => new()
            {
                TableId = tableId,
                SceneId = sceneId,
                RegionId = hit.Region.Id,
                TriggerId = hit.Trigger.Id,
                TokenId = hit.Token?.Id,
                TokenName = name,
                RegionName = hit.Region.Name,
                When = hit.When,
                Summary = summary,
                Actions = actions,
                GmNote = hit.Trigger.GmNote,
                IsNotice = notice
            };
            try
            {
                var visible = hit.Token == null || SceneView.PlayersSee(hit.Token);
                if (hit.Trigger.Automatic && visible)
                {
                    var done = await RunAsync(tableId, sceneId, hit.Region.Id, hit.Trigger.Id, hit.Token == null ? [] : [hit.Token.Id]);
                    // The table reads what it could see happen; the GM's panel has the whole of it
                    LogForTable(tableId, name, done);
                    _prompts.Submit(Prompt($"{what} (automatic)", done.Select(d => d.ForGm).ToList(), notice: true));
                    continue;
                }
                _prompts.Submit(Prompt(what + (hit.Trigger.Automatic ? " (automatic, but players don't see the token)" : ""),
                    RegionTriggers.Describe(doc, hit.Trigger, name), notice: false));
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Region trigger {TriggerId} at table {TableId} failed", hit.Trigger.Id, tableId);
                _prompts.Submit(Prompt($"{what}: the trigger couldn't be carried out ({UserMessage(ex)})", [], notice: true));
            }
        }
    }

    /// <summary>
    /// Logs for the whole table what a trigger did that players could see happen (an effect on a
    /// character, a token moved), with no region named; nothing when there is none.
    /// </summary>
    internal void LogForTable(Guid tableId, string tokenName, IReadOnlyList<TriggerOutcome> done)
    {
        var seen = done.Where(d => d.ForTable != null).Select(d => d.ForTable!).ToList();
        if (seen.Count == 0)
            return;
        var who = string.IsNullOrWhiteSpace(tokenName) ? "Something happens" : $"{tokenName} sets something off";
        _activityLog?.Publish(tableId, $"{who}: {string.Join("; ", seen)}.", LogSource, ActivityCategory.General);
    }

    private static string UserMessage(Exception ex) =>
        ex is InvalidOperationException ? ex.Message : (ex as DataPortalException)?.BusinessExceptionMessage ?? "something went wrong.";

    /// <summary>
    /// Does trigger <paramref name="triggerId"/> of region <paramref name="regionId"/> on scene
    /// <paramref name="sceneId"/> as it is stored now, for <paramref name="tokenIds"/> (those still on
    /// the scene): what concerns the scene (the table's message, layers, the door) once, what
    /// concerns a token (its player's message, the effect, the move) for each. Returns what was done,
    /// one phrase each; a part that fails says so and the rest goes on. Throws
    /// <see cref="InvalidOperationException"/> when the region or trigger is gone.
    /// </summary>
    internal async Task<List<TriggerOutcome>> RunAsync(Guid tableId, int sceneId, Guid regionId, Guid triggerId, IReadOnlyList<Guid> tokenIds)
    {
        SceneDto scene;
        try
        {
            scene = await _sceneDal.GetSceneAsync(sceneId);
        }
        catch (NotFoundException)
        {
            throw new InvalidOperationException(SceneMessages.SceneNotAtTable);
        }
        if (scene.TableId != tableId)
            throw new InvalidOperationException(SceneMessages.SceneNotAtTable);
        var region = scene.Document.Regions.FirstOrDefault(r => r.Id == regionId)
            ?? throw new InvalidOperationException(RegionMessages.RegionGone);
        var trigger = region.Triggers.FirstOrDefault(t => t.Id == triggerId)
            ?? throw new InvalidOperationException(RegionMessages.TriggerGone);
        var tokens = (await _sceneDal.GetTokensAsync(sceneId)).Where(t => tokenIds.Contains(t.Id)).ToList();
        var done = new List<TriggerOutcome>();

        async Task Part(Func<Task<TriggerOutcome?>> part, string failed)
        {
            try
            {
                if (await part() is { } outcome)
                    done.Add(outcome);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Part of region trigger {TriggerId} at table {TableId} failed", triggerId, tableId);
                done.Add(new TriggerOutcome($"{failed} ({UserMessage(ex)})", null));
            }
        }

        // The message: to the table (its log and every map), or to each token's player
        if (trigger.Message is { Length: > 0 } message)
        {
            if (trigger.MessageTo == MapTriggerMessageTo.Table)
            {
                _activityLog?.Publish(tableId, message, LogSource, ActivityCategory.Announcement);
                SceneCommand.Publish(_updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.TriggerMessage, SceneId = sceneId, Text = message });
                // Announced on its own: the log needn't repeat it
                done.Add(new TriggerOutcome($"told the table \"{message}\"", null));
            }
            else
            {
                foreach (var token in tokens.Where(t => t.Character is { IsNpc: false }))
                {
                    SceneCommand.Publish(_updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.TriggerMessage, SceneId = sceneId, TokenId = token.Id, Text = message });
                    // For that player only: never in the table's log
                    done.Add(new TriggerOutcome($"told {NameOf(token)}'s player \"{message}\"", null));
                }
            }
        }

        // Layers (stage 6 will draw what a layer holds; the background layer's visibility counts now)
        if (trigger.RevealLayerId != null || trigger.HideLayerId != null)
            await Part(async () =>
            {
                var names = await _unitOfWork.RunAsync(async () =>
                {
                    var stored = await _sceneDal.GetSceneAsync(sceneId);
                    var changed = new List<string>();
                    foreach (var (id, visible) in new[] { (trigger.RevealLayerId, true), (trigger.HideLayerId, false) })
                    {
                        if (id is { } layerId && stored.Document.Layers.FirstOrDefault(l => l.Id == layerId) is { } layer)
                        {
                            layer.VisibleToPlayers = visible;
                            changed.Add($"{(visible ? "revealed" : "hid")} the layer {layer.Name}");
                        }
                    }
                    if (changed.Count > 0)
                        await _sceneDal.SaveSceneDocumentAsync(stored);
                    return changed;
                });
                if (names.Count > 0)
                    SceneCommand.Publish(_updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.TokensChanged, SceneId = sceneId });
                // A layer's name can give the map away: the GM's only
                return names.Count == 0 ? null : new TriggerOutcome(string.Join("; ", names), null);
            }, "the layer wasn't changed");

        // The door, in place as DoorSetter sets it
        if (trigger.DoorId is { } doorId)
            await Part(async () =>
            {
                var door = scene.Document.Walls.FirstOrDefault(w => w.Id == doorId && w.Door != MapDoorKind.None)
                    ?? throw new InvalidOperationException(WallMessages.DoorGone);
                await _sceneDal.SetDoorStateAsync(sceneId, doorId, trigger.DoorState);
                SceneCommand.Publish(_updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.WallsChanged, SceneId = sceneId });
                // A door (a secret one) can give the map away: the GM's only
                return new TriggerOutcome(trigger.DoorState switch { MapDoorState.Open => "opened the door", MapDoorState.Locked => "locked the door", _ => "closed the door" }, null);
            }, "the door wasn't changed");

        // The effect, on each token's character, as the GM's effect form puts a template on
        if (trigger.EffectTemplateId is { } templateId)
        {
            var template = await _templateDal.GetTemplateAsync(templateId);
            foreach (var token in tokens.Where(t => t.CharacterId != null))
            {
                var characterId = token.CharacterId!.Value;
                await Part(async () =>
                {
                    if (template == null)
                        throw new InvalidOperationException("The effect template has been deleted.");
                    await EffectSetter.ApplyTemplateAsync(tableId, characterId, template, _characterPortal, _effectPortal, _tableDal, _unitOfWork);
                    await PublishCharacterAsync(tableId, characterId, template.Name);
                    // On the character's sheet for all to see anyway
                    return new TriggerOutcome($"put {template.Name} on {NameOf(token)}",
                        SceneView.PlayersSee(token) ? $"{template.Name} on {NameOf(token)}" : null);
                }, $"{template?.Name ?? trigger.EffectName ?? "The effect"} wasn't put on {NameOf(token)}");
            }
        }

        // The move: to the middle of a region (or a point), each token in a free square around it
        (double X, double Y)? to = trigger.MoveToRegionId is { } targetRegion
            ? scene.Document.Regions.FirstOrDefault(r => r.Id == targetRegion) is { } target ? RegionTriggers.Middle(target) : null
            : trigger.MoveToPoint is { } point ? (point.X, point.Y) : null;
        if (to == null && trigger.MoveToRegionId != null && tokens.Count > 0)
            done.Add(new TriggerOutcome("the token wasn't moved (the region it goes to is gone)", null));
        if (to is { } destination && tokens.Count > 0)
            await Part(async () =>
            {
                var (cx, cy) = SceneCommand.Clamp(scene, destination.X, destination.Y);
                var all = await _sceneDal.GetTokensAsync(sceneId);
                var moving = tokens.Select(t => t.Id).ToHashSet();
                var spots = scene.Document.Grid.Kind == MapGridKind.Square
                    ? TokenLayout.Spread(new MapPoint(cx, cy), tokens.Count, scene.Document.Grid.WidthSquares, scene.Document.Grid.HeightSquares,
                        all.Where(t => !moving.Contains(t.Id)).Select(t => new MapPoint(t.X, t.Y)))
                    : [];
                var moved = new List<string>();
                for (var i = 0; i < tokens.Count; i++)
                {
                    var (x, y) = i < spots.Count ? (spots[i].X, spots[i].Y) : (cx, cy);
                    await _sceneDal.MoveTokenAsync(tokens[i].Id, x, y);
                    SceneCommand.Publish(_updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.TokenMoved, SceneId = sceneId, TokenId = tokens[i].Id, X = x, Y = y });
                    moved.Add(NameOf(tokens[i]));
                }
                var seen = tokens.Where(SceneView.PlayersSee).Select(NameOf).ToList();
                return new TriggerOutcome($"moved {string.Join(", ", moved)}", seen.Count == 0 ? null : $"{string.Join(", ", seen)} moved");
            }, "the token wasn't moved");

        return done;
    }

    private async Task PublishCharacterAsync(Guid tableId, int characterId, string effectName)
    {
        if (_publisher == null)
            return;
        try
        {
            if (!_publisher.IsConnected)
                await _publisher.ConnectAsync();
            await _publisher.PublishCharacterUpdateAsync(new CharacterUpdateMessage
            {
                CharacterId = characterId,
                CampaignId = tableId.ToString(),
                UpdateType = CharacterUpdateType.EffectAdded,
                Description = $"{effectName} from a map trigger"
            });
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Publishing the update of character {CharacterId} after a map trigger failed", characterId);
        }
    }

    /// <summary>
    /// A round ended at the table: the "ends the round inside" triggers of the active scene fire for
    /// the tokens inside (once-only ones marked fired in the same unit of work), then are dispatched.
    /// Returns how many fired.
    /// </summary>
    internal async Task<int> FireRoundEndAsync(Guid tableId)
    {
        var fired = await _unitOfWork.RunAsync(async () =>
        {
            if ((await _tableDal.GetTableAsync(tableId)).ActiveSceneId is not { } sceneId)
                return null;
            SceneDto scene;
            try
            {
                scene = await _sceneDal.GetSceneAsync(sceneId);
            }
            catch (NotFoundException)
            {
                return null;
            }
            if (!scene.Document.Regions.Any(r => r.Triggers.Any(t => t.When == MapTriggerWhen.TokenEndsRoundInside)))
                return null;
            var hits = RegionTriggers.RoundEnd(scene.Document, await _sceneDal.GetTokensAsync(sceneId));
            if (RegionTriggers.MarkFired(hits))
                await _sceneDal.SaveSceneDocumentAsync(scene);
            return ((SceneDto Scene, List<RegionTriggerHit> Hits)?)(scene, hits);
        });
        if (fired is not { } f || f.Hits.Count == 0)
            return 0;
        await DispatchAsync(tableId, f.Scene.Id, f.Scene.Document, f.Hits);
        return f.Hits.Count;
    }

    /// <summary>
    /// The GM fires a trigger by hand on the active scene: for every token inside the region that the
    /// trigger is for (none: what concerns the scene only), whether it is armed or has fired (the GM
    /// asked; it isn't marked fired). Returns what was done.
    /// </summary>
    internal async Task<List<TriggerOutcome>> FireByHandAsync(Guid tableId, Guid regionId, Guid triggerId)
    {
        var scene = await SceneCommand.ActiveSceneAsync(tableId, _tableDal, _sceneDal);
        var region = scene.Document.Regions.FirstOrDefault(r => r.Id == regionId)
            ?? throw new InvalidOperationException(RegionMessages.RegionGone);
        var trigger = region.Triggers.FirstOrDefault(t => t.Id == triggerId)
            ?? throw new InvalidOperationException(RegionMessages.TriggerGone);
        var inside = (await _sceneDal.GetTokensAsync(scene.Id))
            .Where(t => RegionTriggers.Matches(trigger.Who, t) && RegionTriggers.Inside(scene.Document, region, t.X, t.Y))
            .Select(t => t.Id).ToList();
        return await RunAsync(tableId, scene.Id, regionId, triggerId, inside);
    }
}

/// <summary>
/// The table's game master answers a trigger's prompt (design/BATTLE_MAP.md "Built (stage 9)"):
/// <b>apply</b> does what the trigger says, as it is stored now, for the token that set it off;
/// <b>ignore</b> does nothing; a notice (what an automatic trigger did) is dismissed. Either way the
/// prompt goes. The table's log gets only what players could see happen, without the region
/// (<see cref="SceneTriggers.LogForTable"/>).
/// </summary>
[Serializable]
public class TriggerResolver : CommandBase<TriggerResolver>
{
    public const string PromptGone = "That prompt has already been answered.";

    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(TriggerResolver), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    public static readonly PropertyInfo<string?> DoneProperty = RegisterProperty<string?>(nameof(Done));
    /// <summary>What applying it did ("put Prone on Alia; moved Alia"); empty when ignored or when it did nothing.</summary>
    public string? Done
    {
        get => ReadProperty(DoneProperty);
        private set => LoadProperty(DoneProperty, value);
    }

    [Execute]
    private async Task ExecuteAsync(Guid tableId, Guid promptId, bool apply,
        [Inject] TriggerPromptQueue prompts, [Inject] SceneTriggers triggers, [Inject] ISceneDal sceneDal)
    {
        if (prompts.Get(promptId) is not { } prompt || prompt.TableId != tableId || prompts.Take(promptId) == null)
            throw new InvalidOperationException(PromptGone);
        Done = string.Empty;
        if (!apply)
            return;
        if (prompt.IsNotice)
            return;
        var done = await triggers.RunAsync(tableId, prompt.SceneId, prompt.RegionId, prompt.TriggerId, prompt.TokenId is { } id ? [id] : []);
        Done = string.Join("; ", done.Select(d => d.ForGm));
        var token = prompt.TokenId is { } tokenId ? await sceneDal.GetTokenAsync(tokenId) : null;
        triggers.LogForTable(tableId, token != null && SceneView.PlayersSee(token) ? prompt.TokenName : string.Empty, done);
    }
}

/// <summary>
/// The table's game master fires a region's trigger by hand on the active scene (the region list):
/// for the tokens inside it the trigger is for, armed or not. The table's log gets only what players
/// could see happen, without the region (<see cref="SceneTriggers.LogForTable"/>).
/// </summary>
[Serializable]
public class TriggerFirer : CommandBase<TriggerFirer>
{
    [ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(TriggerFirer), new TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, TableAccess.GameMaster, criteriaIndex: 0));
    }

    public static readonly PropertyInfo<string?> DoneProperty = RegisterProperty<string?>(nameof(Done));
    /// <summary>What it did; empty when nothing (only telling the GM, or nobody inside for a token's part).</summary>
    public string? Done
    {
        get => ReadProperty(DoneProperty);
        private set => LoadProperty(DoneProperty, value);
    }

    [Execute]
    private async Task ExecuteAsync(Guid tableId, Guid regionId, Guid triggerId,
        [Inject] SceneTriggers triggers)
    {
        var done = await triggers.FireByHandAsync(tableId, regionId, triggerId);
        Done = string.Join("; ", done.Select(d => d.ForGm));
        triggers.LogForTable(tableId, string.Empty, done);
    }
}
