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
// table's map panel) or, for an automatic trigger, does it at once and tells the GM with a notice.
// The GM answers a prompt with TriggerResolver (apply or ignore) and fires a trigger by hand with
// TriggerFirer. A trigger makes no check of its own: a trap that calls for one tells the GM (the trigger's GM
// note). The table's activity log only gets what the party could see happen (TriggerOutcome).

/// <summary>
/// A trigger that fired and is waiting for the GM to apply it or ignore it, or (<see cref="IsNotice"/>)
/// what an automatic trigger did, for the GM to read. GM only: it can give a trap away.
/// </summary>
public sealed record TriggerPrompt
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid TableId { get; init; }
    public required int SceneId { get; init; }
    public required Guid RegionId { get; init; }
    public required Guid TriggerId { get; init; }

    /// <summary>The tokens that set it off, one firing (empty: nobody).</summary>
    public IReadOnlyList<Guid> TokenIds { get; init; } = [];

    /// <summary>Their names ("Alia, Borin").</summary>
    public required string TokenName { get; init; }
    public required string RegionName { get; init; }
    public required MapTriggerWhen When { get; init; }

    /// <summary>"Alia entered Pit trap (stopped at the edge)".</summary>
    public required string Summary { get; init; }

    /// <summary>What Apply would do ("put Prone on Alia"), or what a notice's trigger did; empty when it only tells the GM.</summary>
    public required IReadOnlyList<string> Actions { get; init; }

    /// <summary>The trigger's note for the GM ("Dodge check TV 8 or fall: 2d6").</summary>
    public string? GmNote { get; init; }

    /// <summary>
    /// Not a question: what an automatic trigger did (or why it couldn't), for the GM to read and
    /// dismiss. <see cref="Actions"/> are what was done.
    /// </summary>
    public bool IsNotice { get; init; }

    /// <summary>How many firings of the same trigger a notice stands for (they are merged).</summary>
    public int Times { get; init; } = 1;

    /// <summary>
    /// Stage 24: the other scene the trigger's stairs take the tokens to (null: none), so the GM can put
    /// it up at the table when applying it; <see cref="ToSceneName"/> its name.
    /// </summary>
    public int? ToSceneId { get; init; }
    public string? ToSceneName { get; init; }

    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
}

/// <summary>
/// One thing a trigger did: <see cref="ForGm"/> in full ("told Alia's player \"...\"", "revealed the
/// layer Secret room"); <see cref="ForTable"/> what the table may read in its activity log (null:
/// nothing: a message to one player, a door the party hasn't seen, a token the party doesn't see, a
/// failure). <see cref="OwnLine"/> (stage 24): a sentence of its own in the log ("A door opens.", "The
/// scene changes."), never tied to who set the trigger off. <see cref="Failed"/>: a part that wasn't
/// done (the GM's page shows it as an error).
/// </summary>
public sealed record TriggerOutcome(string ForGm, string? ForTable, bool OwnLine = false, bool Failed = false);

/// <summary>
/// What one firing of a trigger did, and whom the table may be told set it off (the tokens the party
/// sees; empty: nobody). <see cref="MovedToSceneId"/>: the scene its stairs took a token to (stage 24;
/// null: none did). <see cref="Failed"/>: some part wasn't done.
/// </summary>
public sealed record TriggerRun(IReadOnlyList<TriggerOutcome> Done, string TableName)
{
    public int? MovedToSceneId { get; init; }

    public bool Failed => Done.Any(d => d.Failed);
}

/// <summary>The trigger log's own lines (stage 24, design/BATTLE_MAP.md "Decisions on #293", question 39).</summary>
public static class TriggerLog
{
    public const string DoorOpens = "A door opens.";
    public const string DoorCloses = "A door closes.";
    public const string ShutterOpens = "A shutter opens.";
    public const string ShutterCloses = "A shutter closes.";
    public const string SceneChanges = "The scene changes.";

    /// <summary>
    /// What players see of a door going from <paramref name="before"/> to <paramref name="after"/>: a
    /// locked door looks closed to them, so only opening and closing is told; null when nothing they
    /// could see changed (closed to locked), or for a secret door (players are never shown one).
    /// </summary>
    public static string? DoorChange(MapDoorKind kind, MapDoorState before, MapDoorState after)
    {
        if (!MapWallChanges.PlayersUse(kind) || (before == MapDoorState.Open) == (after == MapDoorState.Open))
            return null;
        var opens = after == MapDoorState.Open;
        return kind == MapDoorKind.Shutter ? (opens ? ShutterOpens : ShutterCloses) : (opens ? DoorOpens : DoorCloses);
    }
}

/// <summary>
/// The trigger prompts and notices waiting for each table's GM. In memory (a singleton), as NPC
/// agents' proposals are: a server restart drops them (nothing waiting was applied). Kept in bounds:
/// at most <see cref="MaxPerTable"/> a table (the oldest notices go first), notices expire after
/// <see cref="NoticeLifetime"/> and prompts after <see cref="PromptLifetime"/>; notices of the same
/// trigger are merged; a scene's go when it's taken down or deleted, a table's with the table.
/// </summary>
public class TriggerPromptQueue
{
    public const int MaxPerTable = 50;
    public const int MaxMergedActions = 20;
    public static readonly TimeSpan NoticeLifetime = TimeSpan.FromHours(2);
    public static readonly TimeSpan PromptLifetime = TimeSpan.FromHours(24);

    private readonly object _lock = new();
    private readonly Dictionary<Guid, TriggerPrompt> _pending = [];

    /// <summary>Raised (outside the lock) with the table id whenever a table's prompts change.</summary>
    public event Action<Guid>? Changed;

    /// <summary>
    /// Adds a prompt; false (nothing added) when the same trigger already waits for the same tokens.
    /// A notice of a trigger that already has one waiting is merged into it.
    /// </summary>
    internal bool Submit(TriggerPrompt prompt)
    {
        lock (_lock)
        {
            ExpireLocked(prompt.TableId);
            if (!prompt.IsNotice)
            {
                if (_pending.Values.Any(p => !p.IsNotice && p.TableId == prompt.TableId && p.SceneId == prompt.SceneId
                    && p.TriggerId == prompt.TriggerId && p.TokenIds.OrderBy(i => i).SequenceEqual(prompt.TokenIds.OrderBy(i => i))))
                    return false;
            }
            else if (prompt.TriggerId != Guid.Empty && _pending.Values.FirstOrDefault(p => p.IsNotice && p.TableId == prompt.TableId
                && p.SceneId == prompt.SceneId && p.TriggerId == prompt.TriggerId) is { } earlier)
            {
                _pending.Remove(earlier.Id);
                // The same notice, grown: its id stays, so the GM's OK on it (racing the merge) still finds it
                prompt = prompt with
                {
                    Id = earlier.Id,
                    Actions = earlier.Actions.Concat(prompt.Actions).TakeLast(MaxMergedActions).ToList(),
                    Times = earlier.Times + prompt.Times
                };
            }
            var table = _pending.Values.Where(p => p.TableId == prompt.TableId).ToList();
            while (table.Count >= MaxPerTable)
            {
                var drop = table.Where(p => p.IsNotice).OrderBy(p => p.CreatedAt).FirstOrDefault()
                    ?? table.OrderBy(p => p.CreatedAt).First();
                _pending.Remove(drop.Id);
                table.Remove(drop);
            }
            _pending[prompt.Id] = prompt;
        }
        Changed?.Invoke(prompt.TableId);
        return true;
    }

    /// <summary>The table's prompts and notices waiting for the GM, oldest first.</summary>
    public IReadOnlyList<TriggerPrompt> GetPending(Guid tableId)
    {
        lock (_lock)
        {
            ExpireLocked(tableId);
            return _pending.Values.Where(p => p.TableId == tableId).OrderBy(p => p.CreatedAt).ToList();
        }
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

    /// <summary>
    /// Drops the table's prompts for any scene but <paramref name="activeSceneId"/> (null: all of them): the
    /// map changed. Stage 24: a prompt whose stairs go to the scene now up stays (it still makes sense).
    /// Returns how many were dropped.
    /// </summary>
    public int KeepOnlyScene(Guid tableId, int? activeSceneId) =>
        RemoveWhere(tableId, p => !StaysWith(p, activeSceneId));

    /// <summary>
    /// How many of the table's prompts and notices, other than <paramref name="exceptPromptId"/>, putting
    /// scene <paramref name="sceneId"/> up would drop (<see cref="KeepOnlyScene"/>; stage 24: the stairs
    /// prompt's checkbox says so before it happens).
    /// </summary>
    public int WouldDrop(Guid tableId, int sceneId, Guid exceptPromptId) =>
        GetPending(tableId).Count(p => p.Id != exceptPromptId && !StaysWith(p, sceneId));

    private static bool StaysWith(TriggerPrompt p, int? activeSceneId) =>
        p.SceneId == activeSceneId || (!p.IsNotice && activeSceneId != null && p.ToSceneId == activeSceneId);

    /// <summary>Drops a deleted scene's prompts.</summary>
    public void ClearScene(Guid tableId, int sceneId) => RemoveWhere(tableId, p => p.SceneId == sceneId);

    /// <summary>Drops a deleted table's prompts.</summary>
    public void ClearTable(Guid tableId) => RemoveWhere(tableId, _ => true);

    private int RemoveWhere(Guid tableId, Func<TriggerPrompt, bool> drop)
    {
        int removed;
        lock (_lock)
        {
            var ids = _pending.Values.Where(p => p.TableId == tableId && drop(p)).Select(p => p.Id).ToList();
            foreach (var id in ids)
                _pending.Remove(id);
            removed = ids.Count;
        }
        if (removed > 0)
            Changed?.Invoke(tableId);
        return removed;
    }

    private void ExpireLocked(Guid tableId)
    {
        var now = DateTime.UtcNow;
        foreach (var old in _pending.Values.Where(p => p.TableId == tableId
            && now - p.CreatedAt > (p.IsNotice ? NoticeLifetime : PromptLifetime)).Select(p => p.Id).ToList())
            _pending.Remove(old);
    }
}

/// <summary>
/// Fires a scene's region triggers (design/BATTLE_MAP.md "Built (stage 9)"). The hits of one firing
/// are grouped by trigger (several tokens ending a round in one region: one prompt, the scene-wide
/// parts done once). A GM-confirmed trigger (the default) becomes a <see cref="TriggerPrompt"/>; an
/// automatic one is done at once and the GM gets a notice, unless a token is one players aren't
/// shown (a hidden NPC), which the GM is asked about instead. Doing a trigger: its message (to the
/// table: the activity log and the map; to the token's player: their map), the layers it reveals or
/// hides (the scene's <see cref="MapLayerDto.VisibleToPlayers"/>), the door it sets, the effect
/// template it puts on the tokens' characters (<see cref="EffectSetter"/>'s path), and where it moves
/// the tokens (no triggers fire on the way). The table's log names only tokens the party sees now
/// (stage 5 vision), and never a region. Called by the map's commands, which have checked who may (a
/// player moving their own token, the GM), never by pages.
/// </summary>
public sealed class SceneTriggers
{
    private readonly ITableDal _tableDal;
    private readonly ISceneDal _sceneDal;
    private readonly ICharacterDal _characters;
    private readonly IEffectTemplateDal _templateDal;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IDataPortal<CharacterEdit> _characterPortal;
    private readonly IChildDataPortal<EffectRecord> _effectPortal;
    private readonly TriggerPromptQueue _prompts;
    private readonly SceneVisibility? _visibility;
    private readonly IMapUpdateService? _updates;
    private readonly IActivityLogService? _activityLog;
    private readonly ITimeEventPublisher? _publisher;
    private readonly ILogger<SceneTriggers>? _logger;
    private readonly Combat.CombatService? _combat;
    private readonly MapEffectPublisher? _mapEffects;

    /// <summary>Who a trigger's message to the table is logged as.</summary>
    public const string LogSource = "Map";

    public SceneTriggers(ITableDal tableDal, ISceneDal sceneDal, IEffectTemplateDal templateDal, IUnitOfWork unitOfWork,
        IDataPortal<CharacterEdit> characterPortal, IChildDataPortal<EffectRecord> effectPortal, TriggerPromptQueue prompts,
        ICharacterDal characters, SceneVisibility? visibility = null, IMapUpdateService? updates = null,
        IActivityLogService? activityLog = null, ITimeEventPublisher? publisher = null, ILogger<SceneTriggers>? logger = null,
        Combat.CombatService? combat = null, MapEffectPublisher? mapEffects = null)
    {
        _combat = combat;
        _mapEffects = mapEffects;
        _tableDal = tableDal;
        _sceneDal = sceneDal;
        _characters = characters;
        _templateDal = templateDal;
        _unitOfWork = unitOfWork;
        _characterPortal = characterPortal;
        _effectPortal = effectPortal;
        _prompts = prompts;
        _visibility = visibility;
        _updates = updates;
        _activityLog = activityLog;
        _publisher = publisher;
        _logger = logger;
    }

    private static string NameOf(SceneTokenDto? token) =>
        token == null ? string.Empty : token.Character is { Name: { Length: > 0 } n } ? n : token.Name;

    private static string Names(IEnumerable<SceneTokenDto> tokens) => string.Join(", ", tokens.Select(NameOf));

    /// <summary>
    /// Asks the GM about, or does, what fired on scene <paramref name="sceneId"/> (already marked
    /// fired, if once-only): the hits of one trigger together, one prompt or one run.
    /// <paramref name="stopped"/>: the triggers that stopped the move (the prompt says so). A failure
    /// becomes a notice for the GM and doesn't stop the others: the move or round that fired them has
    /// happened.
    /// </summary>
    internal async Task DispatchAsync(Guid tableId, int sceneId, MapDocumentDto doc, IReadOnlyList<RegionTriggerHit> hits, ISet<Guid>? stopped = null)
    {
        foreach (var group in hits.GroupBy(h => (Region: h.Region.Id, Trigger: h.Trigger.Id)))
        {
            var first = group.First();
            var tokens = group.Where(h => h.Token != null).Select(h => h.Token!).DistinctBy(t => t.Id).ToList();
            var name = Names(tokens);
            var what = $"{(name.Length > 0 ? name : "A token")} {RegionTriggers.Verb(first.When)} {first.Region.Name}"
                + (stopped?.Contains(first.Trigger.Id) == true ? " (stopped at the edge)" : "");
            TriggerPrompt Prompt(string summary, IReadOnlyList<string> actions, bool notice) => new()
            {
                TableId = tableId,
                SceneId = sceneId,
                RegionId = first.Region.Id,
                TriggerId = first.Trigger.Id,
                TokenIds = tokens.Select(t => t.Id).ToList(),
                TokenName = name,
                RegionName = first.Region.Name,
                When = first.When,
                Summary = summary,
                Actions = actions,
                GmNote = first.Trigger.GmNote,
                IsNotice = notice,
                ToSceneId = notice ? null : first.Trigger.MoveToSceneId,
                ToSceneName = notice ? null : first.Trigger.MoveToSceneName
            };
            // Stairs to another scene (stage 24) always ask the GM: players see only the active scene
            var stairs = first.Trigger.MoveToSceneId != null;
            try
            {
                if (first.Trigger.Automatic && !stairs && tokens.All(SceneView.PlayersSee))
                {
                    var run = await RunAsync(tableId, sceneId, first.Region.Id, first.Trigger.Id, tokens.Select(t => t.Id).ToList());
                    // The table reads what it could see happen; the GM's notice has the whole of it
                    LogForTable(tableId, run, named: true);
                    _prompts.Submit(Prompt($"{what} (automatic)", run.Done.Select(d => d.ForGm).ToList(), notice: true));
                    continue;
                }
                _prompts.Submit(Prompt(what + (!first.Trigger.Automatic ? ""
                        : stairs ? " (automatic, but its stairs go to another scene: you confirm)"
                        : " (automatic, but players don't see a token)"),
                    RegionTriggers.Describe(doc, first.Trigger, name), notice: false));
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Region trigger {TriggerId} at table {TableId} failed", first.Trigger.Id, tableId);
                _prompts.Submit(Prompt($"{what}: the trigger couldn't be carried out ({UserMessage(ex)})", [], notice: true));
            }
        }
    }

    /// <summary>
    /// Logs for the whole table what a trigger did that the party could see happen (an effect on a
    /// character they see, such a token moved), naming who set it off only when
    /// <paramref name="named"/> and the party sees them, and never the region; nothing when there's
    /// nothing to tell.
    /// </summary>
    internal void LogForTable(Guid tableId, TriggerRun run, bool named)
    {
        var seen = run.Done.Where(d => d.ForTable != null && !d.OwnLine).Select(d => d.ForTable!).ToList();
        if (seen.Count > 0)
        {
            var who = named && run.TableName.Length > 0 ? $"{run.TableName} sets something off" : "Something happens";
            _activityLog?.Publish(tableId, $"{who}: {string.Join("; ", seen)}.", LogSource, ActivityCategory.General);
        }
        // Stage 24: a door players have seen open or close, a layer revealed or hidden, each said once
        foreach (var line in run.Done.Where(d => d.ForTable != null && d.OwnLine).Select(d => d.ForTable!).Distinct())
            _activityLog?.Publish(tableId, line, LogSource, ActivityCategory.General);
    }

    /// <summary>A notice for the GM that something went wrong with the map's triggers (never the table's log).</summary>
    internal void NoticeForGm(Guid tableId, int sceneId, string text) =>
        _prompts.Submit(new TriggerPrompt
        {
            TableId = tableId,
            SceneId = sceneId,
            RegionId = Guid.Empty,
            TriggerId = Guid.Empty,
            TokenName = string.Empty,
            RegionName = string.Empty,
            When = MapTriggerWhen.Manual,
            Summary = text,
            Actions = [],
            IsNotice = true
        });

    internal static string UserMessage(Exception ex) =>
        ex is InvalidOperationException ? ex.Message : (ex as DataPortalException)?.BusinessExceptionMessage ?? "something went wrong.";

    /// <summary>
    /// The tokens the party sees now (stage 5 vision: every party character's sight, and the party's
    /// own tokens), among those players are shown at all. When vision can't say, nobody (the log then
    /// names no one).
    /// </summary>
    private async Task<PartyView> PartySeesAsync(Guid tableId, SceneDto scene, IReadOnlyList<SceneTokenDto> tokens)
    {
        var seen = new HashSet<Guid>();
        if (_visibility == null)
        {
            seen.UnionWith(tokens.Where(SceneView.PlayersSee).Select(t => t.Id));
            return new PartyView(seen, null);
        }
        FogMask looked;
        try
        {
            var table = await _tableDal.GetTableAsync(tableId);
            // Suppressed lights and vision are out (design/POWERS.md "Built (stage 11)"; review finding 3):
            // what the party sees reads them with the tokens
            await SceneTokenSuppression.ApplyAsync(tokens, table, _characters);
            var now = CharacterChronicle.TableTime(table);
            var vision = await _visibility.GetAsync(scene, tokens, now);
            // Stage 24: where any party character has looked (explored, or sees now), as a player's
            // SceneView sends the doors there: per character or shared, the party's doors
            looked = vision.Shape.Empty();
            foreach (var id in vision.Party)
            {
                looked.UnionWith(vision.ExploredBy(id));
                if (vision.Eyes.TryGetValue(id, out var eye))
                {
                    seen.UnionWith(eye.Sees);
                    seen.Add(eye.TokenId);
                    looked.UnionWith(eye.VisibleNow);
                }
            }
            seen.UnionWith(tokens.Where(SceneVisibility.IsPartyToken).Select(t => t.Id));
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "What the party sees on scene {SceneId} couldn't be worked out for a trigger", scene.Id);
            return new PartyView([], null);
        }
        var shown = tokens.Where(SceneView.PlayersSee).Select(t => t.Id).ToHashSet();
        seen.IntersectWith(shown);
        return new PartyView(seen, looked);
    }

    // The tokens the party sees now and where it has looked (null: vision couldn't say, or there is no
    // vision: then no door is said to be seen)
    private sealed record PartyView(HashSet<Guid> Seen, FogMask? Looked)
    {
        public bool Contains(Guid tokenId) => Seen.Contains(tokenId);

        /// <summary>A door players are shown (not secret, on a layer in play and not a GM layer) that the party has seen.</summary>
        public bool SeesDoor(MapDocumentDto doc, MapWallDto door) =>
            Looked != null && MapWallChanges.PlayersUse(door.Door) && MapLayers.DoorShownToPlayers(doc, door.LayerId)
            && SceneView.SeenWall(Looked, door);
    }

    /// <summary>
    /// Does trigger <paramref name="triggerId"/> of region <paramref name="regionId"/> on scene
    /// <paramref name="sceneId"/> as it is stored now, for <paramref name="tokenIds"/> (those still on
    /// the scene): what concerns the scene (the table's message, layers, the door, the light) once, what
    /// concerns a token (its player's message, the effect, the move) for each. Returns what was done,
    /// one outcome each; a part that fails says so and the rest goes on. Throws
    /// <see cref="InvalidOperationException"/> when the region or trigger is gone. With
    /// <paramref name="stairsOnly"/> (stage 24: a prompt answered after its scene was taken down) only
    /// the stairs are taken; the rest is skipped, and the GM is told so.
    /// </summary>
    internal async Task<TriggerRun> RunAsync(Guid tableId, int sceneId, Guid regionId, Guid triggerId, IReadOnlyList<Guid> tokenIds,
        bool stairsOnly = false)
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
        var all = await _sceneDal.GetTokensAsync(sceneId);
        var tokens = all.Where(t => tokenIds.Contains(t.Id)).ToList();
        // Who the party sees, before anything moves
        var seen = await PartySeesAsync(tableId, scene, all);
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
                done.Add(new TriggerOutcome($"{failed} ({UserMessage(ex)})", null, Failed: true));
            }
        }

        // Stage 24: the scene is no longer up (the GM put the stairs' scene up, or another): the stairs
        // still take the tokens that set it off, but the door, layers, light, message, effect, damage and
        // move are for a map players no longer see, so they aren't done (nor logged)
        if (stairsOnly)
        {
            int? moved = null;
            if (trigger.MoveToSceneId is not { } stairsTo || tokenIds.Count == 0)
                // No stairs (any more): nothing of it is done
                done.Add(new TriggerOutcome(NotDoneOffMap, null, Failed: true));
            else
            {
                moved = await StairsAsync(tableId, sceneId, stairsTo, trigger.MoveToScenePoint, tokens, seen, done);
                if (HasPartsBesidesStairs(trigger))
                    done.Add(new TriggerOutcome(SkippedOffMap, null));
            }
            return new TriggerRun(done, Names(tokens.Where(t => seen.Contains(t.Id)))) { MovedToSceneId = moved };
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

        // Layers (stage 6): revealed or hidden as the GM's LayerRevealer does it (SceneLayerReveal), so
        // its art, objects, walls, lights and regions come into or go out of play together
        // Each on its own, so a layer that can't be changed doesn't stop the other; one that isn't an
        // overlay or object layer (MapLayers.CanReveal), or is gone, is a failure the GM is told of
        foreach (var (id, visible) in new[] { (trigger.RevealLayerId, true), (trigger.HideLayerId, false) })
        {
            if (id is not { } layerId)
                continue;
            await Part(async () =>
            {
                var name = await _unitOfWork.RunAsync(async () =>
                {
                    var stored = await _sceneDal.GetSceneAsync(sceneId);
                    var layer = MapLayers.Find(stored.Document, layerId)
                        ?? throw new InvalidOperationException(LayerMessages.LayerGone);
                    if (!MapLayers.CanReveal(layer.Kind))
                        throw new InvalidOperationException(LayerMessages.NotForTriggers);
                    return await SceneLayerReveal.SetVisibleAsync(_sceneDal, sceneId, layerId, visible) ? layer.Name : null;
                });
                if (name == null)
                    return null;
                SceneCommand.Publish(_updates, SceneLayerReveal.Message(tableId, sceneId));
                // A layer's name can give the map away: the GM's only; the table is told only that
                // the scene changed (stage 24)
                return new TriggerOutcome($"{(visible ? "revealed" : "hid")} the layer {name}", TriggerLog.SceneChanges, OwnLine: true);
            }, visible ? "the layer wasn't revealed" : "the layer wasn't hidden");
        }

        // The door, in place as DoorSetter sets it: checked and set in one unit of work
        if (trigger.DoorId is { } doorId)
            await Part(async () =>
            {
                var (door, doc, before) = await _unitOfWork.RunAsync(async () =>
                {
                    var stored = await _sceneDal.GetSceneAsync(sceneId);
                    var door = stored.Document.Walls.FirstOrDefault(w => w.Id == doorId && w.Door != MapDoorKind.None)
                        ?? throw new InvalidOperationException(WallMessages.DoorGone);
                    var before = door.DoorState;
                    await _sceneDal.SetDoorStateAsync(sceneId, doorId, trigger.DoorState);
                    return (door, stored.Document, before);
                });
                SceneCommand.Publish(_updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.WallsChanged, SceneId = sceneId });
                // Stage 24: the table hears of a door the party has seen open or close (a secret one,
                // or one they haven't seen, could give the map away: the GM's only)
                return new TriggerOutcome(MapWallChanges.DoorDone(door.Door, trigger.DoorState),
                    seen.SeesDoor(doc, door) ? TriggerLog.DoorChange(door.Door, before, trigger.DoorState) : null, OwnLine: true);
            }, "the door wasn't changed");

        // The light (stage 12), in place as LightSetter switches it: checked and set in one unit of work
        if (trigger.LightId is { } lightId)
            await Part(async () =>
            {
                var changed = await _unitOfWork.RunAsync(async () =>
                {
                    var stored = await _sceneDal.GetSceneAsync(sceneId);
                    var light = stored.Document.Lights.FirstOrDefault(l => l.Id == lightId)
                        ?? throw new InvalidOperationException(LightMessages.LightGone);
                    if (light.On == trigger.LightOn)
                        return false;
                    await _sceneDal.SetLightOnAsync(sceneId, lightId, trigger.LightOn);
                    return true;
                });
                // Already as the trigger would have it: nothing done, nothing to report
                if (!changed)
                    return null;
                SceneCommand.Publish(_updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.VisionChanged, SceneId = sceneId });
                // A light can give the map away: the GM's only (the players see what it lights)
                return new TriggerOutcome(trigger.LightOn ? "turned the light on" : "turned the light off", null);
            }, trigger.LightOn ? "the light wasn't turned on" : "the light wasn't turned off");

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
                    // Its map effect (stage 25) plays at the token once the effect is saved; none from a power's place
                    // that can't be seen (decision 80, Rocky 2026-12-16: it would show players where a silence starts)
                    await EffectSetter.ApplyTemplateAsync(tableId, characterId, template, _characterPortal, _effectPortal, _tableDal, _unitOfWork,
                        region.Power is { Visible: false } && !region.Darkness ? null : _mapEffects,
                        // Stage 11: what put the effect on - a power's place's trigger carries the power's tags and
                        // the outside sources its cost drew on; a trigger the GM made has none
                        region.Power?.PowerTags, region.Power?.PowerSources);
                    await PublishCharacterAsync(tableId, characterId, template.Name);
                    // On the character's sheet anyway; named to the table only if the party sees them
                    return new TriggerOutcome($"put {template.Name} on {NameOf(token)}",
                        seen.Contains(token.Id) ? $"{template.Name} on {NameOf(token)}" : null);
                }, $"{template?.Name ?? trigger.EffectName ?? "The effect"} wasn't put on {NameOf(token)}");
            }
        }

        // Damage (stage 24): a fixed SV through the damage path (armor absorbs), on the character as
        // stored in one unit of work, as an exchange's hit is applied
        if (trigger.DamageSV is { } sv)
        {
            var type = TriggerDamage.TypeOf(trigger);
            var location = TriggerDamage.LocationOf(trigger);
            foreach (var token in tokens.Where(t => t.CharacterId != null))
            {
                var characterId = token.CharacterId!.Value;
                await Part(async () =>
                {
                    if (_combat == null)
                        throw new InvalidOperationException("Damage can't be dealt here.");
                    Combat.FixedDamageOutcome? dealt = null;
                    await GmCharacterChange.RunAsync(tableId, characterId,
                        async character => dealt = await _combat.ApplyFixedDamageAsync(character, sv, type, location),
                        _characterPortal, _tableDal, _unitOfWork, syncClock: true);
                    await PublishCharacterAsync(tableId, characterId, $"SV {sv} {type} damage", CharacterUpdateType.Damage);
                    var forGm = $"dealt {NameOf(token)} {TriggerDamage.Describe(trigger)}: {dealt!.Dealt}"
                        + (dealt.DurabilityChanges.Count > 0 ? $" (armor: {string.Join(", ", dealt.DurabilityChanges)})" : "")
                        + (dealt.ConcentrationNote is { } broke ? $"; {broke}" : "");
                    // The table reads it as an exchange's hit is logged, if the party sees them
                    return new TriggerOutcome(forGm, seen.Contains(token.Id) ? $"{NameOf(token)} takes {dealt.Dealt}" : null);
                }, $"{NameOf(token)} wasn't dealt the damage");
            }
        }

        // Stairs (stage 24): to a spot on another scene of the table (the GM confirmed: stairs always ask)
        // (for tokens that set it off; one no longer on the scene is told, not skipped)
        if (trigger.MoveToSceneId is { } toSceneId && tokenIds.Count > 0)
        {
            var toScene = await StairsAsync(tableId, sceneId, toSceneId, trigger.MoveToScenePoint, tokens, seen, done);
            return new TriggerRun(done, Names(tokens.Where(t => seen.Contains(t.Id)))) { MovedToSceneId = toScene };
        }

        // The move: into another region (free squares inside it, nearest its middle first) or to a point
        var targetRegion = trigger.MoveToRegionId is { } targetId ? scene.Document.Regions.FirstOrDefault(r => r.Id == targetId) : null;
        (double X, double Y)? to = targetRegion != null ? RegionTriggers.Middle(targetRegion)
            : trigger.MoveToRegionId == null && trigger.MoveToPoint is { } point ? (point.X, point.Y) : null;
        if (to == null && trigger.MoveToRegionId != null && tokens.Count > 0)
            done.Add(new TriggerOutcome("the token wasn't moved (the region it goes to is gone)", null, Failed: true));
        if (to is { } destination && tokens.Count > 0)
            await Part(async () =>
            {
                var (cx, cy) = SceneCommand.Clamp(scene, destination.X, destination.Y);
                var moving = tokens.Select(t => t.Id).ToHashSet();
                var grid = scene.Document.Grid;
                // Read and moved in one unit of work, published after
                var placed = await _unitOfWork.RunAsync(async () =>
                {
                    var current = await _sceneDal.GetTokensAsync(sceneId);
                    var occupied = current.Where(t => !moving.Contains(t.Id)).Select(t => new MapPoint(t.X, t.Y)).ToList();
                    // Square middles on small squares, free points 1.5 m apart on big squares and gridless
                    // scenes (TokenLayout.Spread)
                    List<MapPoint> spots;
                    if (targetRegion != null)
                    {
                        var candidates = TokenLayout.Spread(new MapPoint(cx, cy), tokens.Count * 16 + 16,
                            grid.WidthSquares, grid.HeightSquares, occupied, grid.MetersPerSquare, grid.Kind);
                        spots = candidates.Where(p => RegionTriggers.Inside(scene.Document, targetRegion, p.X, p.Y)).Take(tokens.Count).ToList();
                    }
                    else
                    {
                        spots = TokenLayout.Spread(new MapPoint(cx, cy), tokens.Count, grid.WidthSquares, grid.HeightSquares, occupied,
                            grid.MetersPerSquare, grid.Kind);
                    }
                    var result = new List<(Guid Id, double X, double Y)>();
                    for (var i = 0; i < tokens.Count; i++)
                    {
                        var (x, y) = i < spots.Count ? (spots[i].X, spots[i].Y) : (cx, cy);
                        await _sceneDal.MoveTokenAsync(tokens[i].Id, x, y);
                        result.Add((tokens[i].Id, x, y));
                    }
                    return result;
                });
                foreach (var (id, x, y) in placed)
                    SceneCommand.Publish(_updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.TokenMoved, SceneId = sceneId, TokenId = id, X = x, Y = y });
                var named = tokens.Where(t => seen.Contains(t.Id)).ToList();
                return new TriggerOutcome($"moved {Names(tokens)}", named.Count == 0 ? null : $"{Names(named)} moved");
            }, "the token wasn't moved");

        return new TriggerRun(done, Names(tokens.Where(t => seen.Contains(t.Id))));
    }

    /// <summary>
    /// Stairs (stage 24): takes <paramref name="tokens"/> (character tokens; objects never fire
    /// triggers) from scene <paramref name="fromSceneId"/> to <paramref name="at"/> on scene
    /// <paramref name="toSceneId"/> of the same table (its middle when null), spread round it as the GM
    /// places the party (<see cref="TokenLayout.Spread"/>). A character has one token per scene: one that already has a
    /// token there has that token moved; else its token is made there as it was (name, art, size,
    /// facing, light). Either way the token it had here goes. Read and moved in one unit of work, then
    /// both scenes' views are told. Adds what was done to <paramref name="done"/>; returns the scene the
    /// tokens went to, or null when none went.
    /// </summary>
    private async Task<int?> StairsAsync(Guid tableId, int fromSceneId, int toSceneId, MapPointDto? at,
        IReadOnlyList<SceneTokenDto> tokens, PartyView seen, List<TriggerOutcome> done)
    {
        try
        {
            var (toName, moved) = await _unitOfWork.RunAsync(async () =>
            {
                SceneDto target;
                try
                {
                    target = await _sceneDal.GetSceneAsync(toSceneId);
                }
                catch (NotFoundException)
                {
                    throw new InvalidOperationException(StairsGone);
                }
                if (target.TableId != tableId || target.Id == fromSceneId)
                    throw new InvalidOperationException(StairsGone);
                var grid = target.Document.Grid;
                var (cx, cy) = SceneCommand.Clamp(target, at?.X ?? grid.WidthSquares / 2.0, at?.Y ?? grid.HeightSquares / 2.0);
                // The tokens as stored now (one moved or removed since it fired stays where it is)
                var going = new List<SceneTokenDto>();
                foreach (var token in tokens)
                {
                    if (await _sceneDal.GetTokenAsync(token.Id) is { SceneId: var on, CharacterId: not null } now && on == fromSceneId)
                        going.Add(now);
                }
                var there = await _sceneDal.GetTokensAsync(toSceneId);
                var characters = going.Select(t => t.CharacterId!.Value).ToHashSet();
                var occupied = there.Where(t => t.CharacterId is not { } id || !characters.Contains(id)).Select(t => new MapPoint(t.X, t.Y)).ToList();
                var spots = TokenLayout.Spread(new MapPoint(cx, cy), going.Count, grid.WidthSquares, grid.HeightSquares, occupied,
                    grid.MetersPerSquare, grid.Kind);
                for (var i = 0; i < going.Count; i++)
                {
                    var token = going[i];
                    var (x, y) = i < spots.Count ? (spots[i].X, spots[i].Y) : (cx, cy);
                    Guid landed;
                    if (there.FirstOrDefault(t => t.CharacterId == token.CharacterId) is { } existing)
                    {
                        await _sceneDal.MoveTokenAsync(existing.Id, x, y);
                        // Stage 21: it arrives as it went (a prone character doesn't stand up for free)
                        await _sceneDal.SetTokenPostureAsync(existing.Id, token.Posture);
                        landed = existing.Id;
                    }
                    else
                        landed = (await _sceneDal.AddTokenAsync(new SceneTokenDto
                        {
                            SceneId = toSceneId,
                            Kind = SceneTokenKind.Character,
                            CharacterId = token.CharacterId,
                            Name = token.Name,
                            ImageId = token.ImageId,
                            X = x,
                            Y = y,
                            Elevation = token.Elevation,
                            Rotation = token.Rotation,
                            SizeMeters = token.SizeMeters,
                            Hidden = token.Hidden,
                            Light = token.Light?.Copy(),
                            Posture = token.Posture
                        })).Id;
                    // The round's movement goes with the character: taking the stairs doesn't reset it
                    await _sceneDal.SetRoundMovementAsync(landed, token.MovedThisRound, token.RoundSprint, token.RoundDifficultTerrain);
                    await _sceneDal.RemoveTokenAsync(token.Id);
                }
                return (target.Name, going);
            });
            if (moved.Count == 0)
            {
                done.Add(new TriggerOutcome("the tokens weren't taken to the other scene (they are no longer on this scene)", null, Failed: true));
                return null;
            }
            SceneCommand.Publish(_updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.TokensChanged, SceneId = fromSceneId });
            SceneCommand.Publish(_updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.TokensChanged, SceneId = toSceneId });
            var movedIds = moved.Select(t => t.Id).ToHashSet();
            var all = tokens.Where(t => movedIds.Contains(t.Id)).ToList();
            var named = all.Where(t => seen.Contains(t.Id)).ToList();
            // Another scene's name can give the map away: the GM's only
            done.Add(new TriggerOutcome($"took {Names(all)} to the scene {toName}", named.Count == 0 ? null : $"{Names(named)} left the map"));
            return toSceneId;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Stairs of a region trigger at table {TableId} failed", tableId);
            done.Add(new TriggerOutcome($"the tokens weren't taken to the other scene ({UserMessage(ex)})", null, Failed: true));
            return null;
        }
    }

    /// <summary>The stairs' scene was deleted, or isn't the table's (stage 24).</summary>
    public const string StairsGone = "The scene the stairs go to is no longer at the table.";

    /// <summary>Whether <paramref name="sceneId"/> is the scene up at the table now.</summary>
    internal async Task<bool> IsActiveSceneAsync(Guid tableId, int sceneId) =>
        (await _tableDal.GetTableAsync(tableId)).ActiveSceneId == sceneId;

    /// <summary>A stairs prompt answered after its scene was taken down: the stairs were taken, the rest wasn't done (stage 24).</summary>
    public const string SkippedOffMap = "the rest of the trigger was skipped (that map is no longer up)";

    /// <summary>A prompt answered after its scene was taken down whose trigger has no stairs (any more) (stage 24).</summary>
    public const string NotDoneOffMap = "the trigger wasn't carried out (that map is no longer up)";

    /// <summary>Whether <paramref name="trigger"/> does anything besides its stairs (and telling the GM).</summary>
    private static bool HasPartsBesidesStairs(MapRegionTriggerDto trigger) =>
        trigger.Message is { Length: > 0 } || trigger.RevealLayerId != null || trigger.HideLayerId != null
        || trigger.DoorId != null || trigger.LightId != null || trigger.EffectTemplateId != null
        || trigger.DamageSV != null || trigger.MoveToRegionId != null || trigger.MoveToPoint != null;

    private async Task PublishCharacterAsync(Guid tableId, int characterId, string what,
        CharacterUpdateType kind = CharacterUpdateType.EffectAdded)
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
                UpdateType = kind,
                Description = $"{what} from a map trigger"
            });
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Publishing the update of character {CharacterId} after a map trigger failed", characterId);
        }
    }

    /// <summary>
    /// A round ended at the table: the "ends the round inside" triggers of the active scene fire for
    /// the tokens inside (once-only ones marked fired in the same unit of work, and the GM's region
    /// views told), then are dispatched, one firing per trigger. Never throws: a failure is logged and
    /// becomes a notice for the GM. Returns how many triggers fired.
    /// </summary>
    internal async Task<int> FireRoundEndAsync(Guid tableId)
    {
        int? sceneOf = null;
        try
        {
            var fired = await _unitOfWork.RunAsync(async () =>
            {
                if ((await _tableDal.GetTableAsync(tableId)).ActiveSceneId is not { } sceneId)
                    return null;
                sceneOf = sceneId;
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
                var spent = RegionTriggers.MarkFired(hits);
                if (spent)
                    await _sceneDal.SaveSceneDocumentAsync(scene);
                return ((SceneDto Scene, List<RegionTriggerHit> Hits, bool Spent)?)(scene, hits, spent);
            });
            if (fired is not { } f || f.Hits.Count == 0)
                return 0;
            if (f.Spent)
                SceneCommand.Publish(_updates, new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.RegionsChanged, SceneId = f.Scene.Id });
            await DispatchAsync(tableId, f.Scene.Id, f.Scene.Document, f.Hits);
            return f.Hits.Select(h => h.Trigger.Id).Distinct().Count();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "The round-end map triggers at table {TableId} couldn't be checked", tableId);
            NoticeForGm(tableId, sceneOf ?? 0, $"The map's round-end triggers couldn't be checked ({UserMessage(ex)}).");
            return 0;
        }
    }

    /// <summary>
    /// The GM fires a trigger by hand on the active scene: for every token inside the region that the
    /// trigger is for (none: what concerns the scene only), whether it is armed or has fired (the GM
    /// asked; it isn't marked fired). Returns what was done.
    /// </summary>
    internal async Task<TriggerRun> FireByHandAsync(Guid tableId, Guid regionId, Guid triggerId)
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
/// <b>apply</b> does what the trigger says, as it is stored now, for the tokens that set it off;
/// <b>ignore</b> does nothing; a notice (what an automatic trigger did) is dismissed. Either way the
/// prompt goes. The table's log gets only what the party could see happen, without the region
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

    public static readonly PropertyInfo<int?> ActivatedSceneIdProperty = RegisterProperty<int?>(nameof(ActivatedSceneId));
    /// <summary>Stage 24: the scene the trigger's stairs went to, put up at the table as the GM asked (null: none).</summary>
    public int? ActivatedSceneId
    {
        get => ReadProperty(ActivatedSceneIdProperty);
        private set => LoadProperty(ActivatedSceneIdProperty, value);
    }

    public static readonly PropertyInfo<bool> FailedProperty = RegisterProperty<bool>(nameof(Failed));
    /// <summary>Some part of it wasn't done (<see cref="Done"/> says which and why), or the scene wasn't put up as asked.</summary>
    public bool Failed
    {
        get => ReadProperty(FailedProperty);
        private set => LoadProperty(FailedProperty, value);
    }

    [Execute]
    private Task ExecuteAsync(Guid tableId, Guid promptId, bool apply,
        [Inject] TriggerPromptQueue prompts, [Inject] SceneTriggers triggers, [Inject] IDataPortal<SceneActivator> activator) =>
        ResolveAsync(tableId, promptId, apply, false, prompts, triggers, activator);

    /// <summary>
    /// Stage 24: with <paramref name="activateScene"/>, a trigger whose stairs took tokens to another
    /// scene also puts that scene up at the table (as <see cref="SceneActivator"/> does).
    /// </summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, Guid promptId, bool apply, bool activateScene,
        [Inject] TriggerPromptQueue prompts, [Inject] SceneTriggers triggers, [Inject] IDataPortal<SceneActivator> activator) =>
        ResolveAsync(tableId, promptId, apply, activateScene, prompts, triggers, activator);

    private async Task ResolveAsync(Guid tableId, Guid promptId, bool apply, bool activateScene,
        TriggerPromptQueue prompts, SceneTriggers triggers, IDataPortal<SceneActivator> activator)
    {
        if (prompts.Get(promptId) is not { } prompt || prompt.TableId != tableId || prompts.Take(promptId) == null)
            throw new InvalidOperationException(PromptGone);
        Done = string.Empty;
        if (!apply || prompt.IsNotice)
            return;
        // Stage 24: a prompt kept when the GM put another scene up (stairs to it) is for a map players no
        // longer see: only its stairs are taken
        var stairsOnly = !await triggers.IsActiveSceneAsync(tableId, prompt.SceneId);
        var run = await triggers.RunAsync(tableId, prompt.SceneId, prompt.RegionId, prompt.TriggerId, prompt.TokenIds, stairsOnly);
        Done = string.Join("; ", run.Done.Select(d => d.ForGm));
        Failed = run.Failed;
        triggers.LogForTable(tableId, run, named: true);
        if (activateScene && run.MovedToSceneId is { } sceneId)
        {
            try
            {
                var activated = await activator.ExecuteAsync(tableId, SceneActivation.Scene, sceneId);
                ActivatedSceneId = activated.SceneId;
                Done += "; put that scene up at the table";
                // Prompts for the scene left behind go with it (stairs to this scene stay): the GM is told
                if (activated.DroppedPrompts > 0)
                    Done += $" ({activated.DroppedPrompts} other trigger prompt{(activated.DroppedPrompts == 1 ? " or notice was" : "s or notices were")} dropped with the old map)";
            }
            catch (Exception ex)
            {
                // The move has happened; the GM can still put the scene up from the scene list
                Done += $"; the scene wasn't put up at the table ({SceneTriggers.UserMessage(ex)})";
                Failed = true;
            }
        }
    }
}

/// <summary>
/// The table's game master fires a region's trigger by hand on the active scene (the region list):
/// for the tokens inside it the trigger is for, armed or not. The table's log gets only what the
/// party could see happen, without the region or who (<see cref="SceneTriggers.LogForTable"/>).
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

    public static readonly PropertyInfo<bool> FailedProperty = RegisterProperty<bool>(nameof(Failed));
    /// <summary>Some part of it wasn't done (<see cref="Done"/> says which and why).</summary>
    public bool Failed
    {
        get => ReadProperty(FailedProperty);
        private set => LoadProperty(FailedProperty, value);
    }

    [Execute]
    private async Task ExecuteAsync(Guid tableId, Guid regionId, Guid triggerId,
        [Inject] SceneTriggers triggers)
    {
        var run = await triggers.FireByHandAsync(tableId, regionId, triggerId);
        Done = string.Join("; ", run.Done.Select(d => d.ForGm));
        Failed = run.Failed;
        triggers.LogForTable(tableId, run, named: false);
    }
}
