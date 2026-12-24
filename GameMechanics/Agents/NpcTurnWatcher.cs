using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Effects.Behaviors;
using GameMechanics.GamePlay;
using GameMechanics.Messaging;
using GameMechanics.Powers;
using GameMechanics.RollCalls;
using GameMechanics.Time;

namespace GameMechanics.Agents;

/// <summary>Something at the table that an NPC agent may need to decide about.</summary>
/// <param name="Kind">CombatStarted, CombatEnded, BuyBackCall, BuyForwardCall, NpcPhase, Attacked, AttackResolved, AttackCancelled, RollCall, PowerOffer, Gathering, ExtendedConcentration, CalledStep, SideChanged, Announcement, Sighted or Instruction.</param>
/// <param name="Message">What happened and what the agent can do about it; for an <c>Instruction</c>, the GM's own words.</param>
/// <param name="NpcIds">The NPCs concerned (empty when it's the whole table).</param>
/// <param name="Phase">For a call or a phase: "P-2", "P", "P+1".</param>
/// <param name="InteractionId">For an attack: the id to pass to defend.</param>
/// <param name="IsNew">True when it wasn't in the cursor the agent passed in.</param>
/// <param name="CallId">For the GM's call for a roll: the id to pass to answer_roll_call.</param>
/// <param name="OfferId">For a power cast on an NPC (design/POWERS.md stage 5c): the id to pass to answer_power_offer.</param>
/// <param name="Exchange">For an <c>AttackResolved</c> need (an attack the agent's own NPC made, which
/// its tool did not wait for): the resolved exchange, as the attack tool used to return it.</param>
/// <param name="InstructionId">For an instruction the GM gave the agent: the id to pass to report_status once it is carried out.</param>
public sealed record AgentTurnNeed(
    string Kind,
    string Message,
    IReadOnlyList<int> NpcIds,
    string? Phase,
    Guid? InteractionId,
    bool IsNew,
    Guid? CallId = null,
    Guid? OfferId = null,
    AgentExchangeResult? Exchange = null,
    Guid? InstructionId = null);

/// <summary>What <see cref="NpcTurnWatcher.WaitAsync"/> found.</summary>
/// <param name="Status">"Decide" when something new needs a decision, "TimedOut" when nothing did in time.</param>
/// <param name="Cursor">Pass it to the next wait, so nothing already reported wakes the agent again.</param>
/// <param name="Needs">Everything open now (new or not); a combat start or end, a side change, an announcement and a sighting are events: listed only when they're new.</param>
public sealed record AgentTurnResult(
    string Status,
    string Cursor,
    bool InCombat,
    int Round,
    string? Stage,
    string? CurrentPhase,
    IReadOnlyList<AgentTurnNeed> Needs);

/// <summary>
/// Waits until a table's NPCs have something to decide (design/NPC_AGENT_MCP.md, stage 5): combat
/// starting or ending, a call for buy-backs or buy-forwards, a phase in which an NPC acts, an
/// attack on an NPC, an attack the NPCs' own agent made resolving or being called off (finding 1:
/// stage 13), the GM's call for a roll from NPCs (design/CALLED_ROLLS.md, in or out of combat), a power cast
/// on an NPC waiting for it to accept or resist it (design/POWERS.md "Built (stage 5c)"), a GM announcement
/// posted since the cursor (stage 9), an instruction the GM gave the agent privately, or a player character walking into an NPC's sight out of combat (stage 10).
/// A GM-run NPC (its AgentControlled false, design/NPC_AGENT_MCP.md "NPC generation") is never the
/// agent's: none of its turn, attacks on it, calls, offers, sights or side changes are reported.
/// </summary>
/// <remarks>
/// <para>
/// Each of those has a key (<c>combat:on</c>, <c>buyback:3</c>, <c>buyforward:3:1</c>,
/// <c>phase:3:-2</c>, <c>attack:{id}</c>, <c>attackresult:{id}</c>, <c>rollcall:{id}</c>, <c>offer:{id}</c>,
/// <c>side:{npcId}:{disposition}</c>, <c>announce:{sequence}</c>, <c>sees:{npcId}:{pcId}</c>, <c>instruction:{id}</c>). The
/// cursor a wait returns holds the keys open at the time, and the next wait returns only when a key
/// the cursor doesn't hold appears, or combat ends. So the agent isn't woken twice for the same phase
/// or attack, and a declaration doesn't wake it at all. An exchange the agent's own NPC made
/// (<c>attackresult:{id}</c>, finding 1) is an exception: it wakes the wait when it finishes
/// (<see cref="NpcExchangeTracker"/>), is reported once (the tracker drops it when reported), and
/// otherwise resolves silently like any other exchange's. The cursor also carries <c>logseq:{n}</c>, the table's log sequence at the
/// read (stage 9): an announcement with a higher sequence is news only when the cursor holds a
/// <c>logseq:</c> key lower than it (no <c>logseq:</c> key, as on the first call, means none is news).
/// </para>
/// <para>
/// A disposition change (design/NPC_DISPOSITION.md) is news only when the NPC changed side since
/// the cursor: the cursor holds <c>side:{npcId}:*</c> with the value it had; a different value now is
/// the news. An NPC with no side key in the cursor (the first call, a newly spawned NPC, an old
/// cursor) isn't news, like a combat key already in the cursor.
/// </para>
/// <para>
/// A sighting (stage 10) is news while the PC stays in the NPC's sight and its <c>sees:</c> key isn't
/// in the cursor: a PC that leaves sight drops its key, so seeing it again is news again. Out of
/// combat only, with a battle map up: each alive, awake NPC with a token on the active scene reads
/// what it sees (NpcMapQueries.GetSurroundingsAsync) and a player character it sees (not only senses
/// in the dark) is a need. With no cursor (the first call) every current sighting is new: the
/// agent's starting picture. In combat the read is skipped.
/// </para>
/// <para>
/// It wakes on <see cref="RoundPhaseTracker.Changed"/> (every timeline step, and combat starting or
/// ending, which resets the timeline), <see cref="RollCallTracker.Changed"/>, <see cref="PowerOfferTracker.Changed"/>,
/// <see cref="NpcDispositionNotifier.Changed"/> (an NPC's disposition changed), the table's activity log
/// (a GM announcement, stage 9) and the table's map updates (an out-of-combat wait, stage 10: a token
/// moving into or out of an NPC's sight); attacks on NPCs are in memory and checked every
/// <see cref="PollInterval"/>; everything is read again every <see cref="RefreshInterval"/>
/// (an NPC joining the table, a change made some other way).
/// </para>
/// </remarks>
public class NpcTurnWatcher
{
    private const string CombatOn = "combat:on";
    private const string CombatOff = "combat:off";

    /// <summary>The cursor's log-sequence key prefix (stage 9): <c>logseq:{n}</c>, the table's log
    /// sequence at the read.</summary>
    private const string LogSeqPrefix = "logseq:";

    private readonly IDataPortal<TableEdit> _tablePortal;
    private readonly IDataPortal<TableCharacterList> _characterListPortal;
    private readonly IDataPortal<CharacterEdit> _characterPortal;
    private readonly ITargetingInteractionManager _targeting;
    private readonly RoundPhaseTracker _roundPhases;
    private readonly RollCallTracker _rollCalls;
    private readonly PowerOfferTracker _offers;
    private readonly Threa.Dal.IExtendedActionDal _extendedActions;
    private readonly Threa.Dal.ICharacterDal _characters;
    private readonly NpcDispositionNotifier _dispositions;
    private readonly NpcExchangeTracker _exchangeTracker;
    private readonly Map.NpcMapQueries _npcMap;
    private readonly IActivityLogService _activityLog;
    private readonly IMapUpdateService _mapUpdates;
    private readonly NpcAgentDesk _desk;

    public NpcTurnWatcher(
        IDataPortal<TableEdit> tablePortal,
        IDataPortal<TableCharacterList> characterListPortal,
        IDataPortal<CharacterEdit> characterPortal,
        ITargetingInteractionManager targeting,
        RoundPhaseTracker roundPhases,
        RollCallTracker rollCalls,
        PowerOfferTracker offers,
        Threa.Dal.IExtendedActionDal extendedActions,
        Threa.Dal.ICharacterDal characters,
        NpcDispositionNotifier dispositions,
        NpcExchangeTracker exchangeTracker,
        Map.NpcMapQueries npcMap,
        IActivityLogService activityLog,
        IMapUpdateService mapUpdates,
        NpcAgentDesk desk)
    {
        _desk = desk;
        _exchangeTracker = exchangeTracker;
        _offers = offers;
        _extendedActions = extendedActions;
        _characters = characters;
        _dispositions = dispositions;
        _npcMap = npcMap;
        _activityLog = activityLog;
        _mapUpdates = mapUpdates;
        _tablePortal = tablePortal;
        _characterListPortal = characterListPortal;
        _characterPortal = characterPortal;
        _targeting = targeting;
        _roundPhases = roundPhases;
        _rollCalls = rollCalls;
    }

    /// <summary>How often attacks on the NPCs are checked while waiting.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>How often the whole table is read again while waiting.</summary>
    public TimeSpan RefreshInterval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Returns as soon as something not in <paramref name="cursor"/> needs an NPC decision, or
    /// after <paramref name="timeout"/> with status "TimedOut". With no cursor, anything open now
    /// counts as new (combat being under way included); a table out of combat with nothing open waits.
    /// </summary>
    /// <exception cref="AgentActionException">The cursor isn't one this method returned.</exception>
    public async Task<AgentTurnResult> WaitAsync(Guid tableId, string? cursor, TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var seen = DecodeCursor(cursor);
        var deadline = DateTime.UtcNow + timeout;

        using var signal = new SemaphoreSlim(0);
        void OnChanged(Guid id)
        {
            if (id != tableId)
                return;
            try
            {
                signal.Release();
            }
            catch (ObjectDisposedException)
            {
                // The wait returned while the event was being raised: nothing left to wake
            }
        }

        void OnRollCallChanged(Guid id, Guid callId) => OnChanged(id);

        // The table's log (stage 9): a GM announcement posted since the wait started wakes it at once;
        // the table's other log lines don't churn it. The table's map (stage 10): a token moving into or
        // out of an NPC's sight wakes an out-of-combat wait (the next pass reads the sights again); in
        // combat the sight read is skipped, so the flag stays false and map updates there wake nothing.
        // Starts true: an update during the first read is not lost (a needless wake in combat costs one read)
        bool outOfCombat = true;
        void OnMapUpdate(MapUpdateMessage message)
        {
            // Volatile: the flag is set by the waiting loop and read on the publisher's thread
            if (Volatile.Read(ref outOfCombat))
                OnChanged(tableId);
        }

        _roundPhases.Changed += OnChanged;
        _rollCalls.Changed += OnRollCallChanged;
        _offers.Changed += OnRollCallChanged;
        _dispositions.Changed += OnChanged;
        // Finding 1: an attack the agent's own NPC made, resolving or called off while the agent waits,
        // wakes it (the next pass reads the tracker's report)
        _exchangeTracker.Changed += OnChanged;
        _desk.Instructed += OnChanged;
        var logSubscription = _activityLog.Subscribe(tableId, message =>
        {
            if (message.IsGmNarration)
                OnChanged(tableId);
        });
        var mapSubscription = _mapUpdates.Subscribe(tableId, OnMapUpdate);
        try
        {
            while (true)
            {
                var situation = await ReadAsync(tableId, seen);
                Volatile.Write(ref outOfCombat, !situation.InCombat);
                if (situation.Items.Any(i => IsNew(i, seen)))
                    return situation.ToResult("Decide", seen);

                // Nothing new: wait for the timeline to move, an attack on an NPC, or a refresh
                var refreshAt = DateTime.UtcNow + RefreshInterval;
                while (true)
                {
                    var now = DateTime.UtcNow;
                    var until = deadline < refreshAt ? deadline : refreshAt;
                    if (now >= until)
                        break;
                    var wait = until - now < PollInterval ? until - now : PollInterval;
                    if (await signal.WaitAsync(wait, cancellationToken))
                        break;
                    if (AttackItems(situation.NpcIds).Any(i => !seen.Contains(i.Key)))
                        break;
                }

                if (DateTime.UtcNow >= deadline)
                    return (await ReadAsync(tableId, seen)) is var last && last.Items.Any(i => IsNew(i, seen))
                        ? last.ToResult("Decide", seen)
                        : last.ToResult("TimedOut", seen);
            }
        }
        finally
        {
            logSubscription.Dispose();
            mapSubscription.Dispose();
            _roundPhases.Changed -= OnChanged;
            _rollCalls.Changed -= OnRollCallChanged;
            _offers.Changed -= OnRollCallChanged;
            _dispositions.Changed -= OnChanged;
            _exchangeTracker.Changed -= OnChanged;
            _desk.Instructed -= OnChanged;
        }
    }

    /// <summary>What's open at the table now, without waiting. The cursor marks what counts as new.</summary>
    public async Task<AgentTurnResult> PeekAsync(Guid tableId, string? cursor = null)
    {
        var seen = DecodeCursor(cursor);
        var situation = await ReadAsync(tableId, seen);
        return situation.ToResult(situation.Items.Any(i => IsNew(i, seen)) ? "Decide" : "TimedOut", seen);
    }

    private sealed record Item(string Key, string Kind, string Message, IReadOnlyList<int> NpcIds,
        string? Phase = null, Guid? InteractionId = null, Guid? CallId = null, Guid? OfferId = null,
        long Sequence = 0, AgentExchangeResult? Exchange = null, Guid? InstructionId = null);

    private sealed record Situation(bool InCombat, int Round, RoundPhaseState? Timeline,
        IReadOnlyList<int> NpcIds, IReadOnlyList<Item> Items)
    {
        public AgentTurnResult ToResult(string status, IReadOnlySet<string> seen)
        {
            var needs = Items
                // Being in or out of combat, a side change, an announcement, a sighting and an attack
                // result are news only when they changed (events, not open decisions): a side change, an
                // announcement, a sighting or an attack result is listed only when it's new (IsNew); the
                // logseq: key is the cursor's bookkeeping (stage 9), never a need
                .Where(i => !i.Key.StartsWith(LogSeqPrefix, StringComparison.Ordinal)
                    && (i.Key is not (CombatOn or CombatOff)
                        && i.Kind is not ("SideChanged" or "Announcement" or "Sighted" or "AttackResolved" or "AttackCancelled")
                        || IsNew(i, seen)))
                .Select(i => new AgentTurnNeed(i.Kind, i.Message, i.NpcIds, i.Phase, i.InteractionId, IsNew(i, seen), i.CallId,
                    i.OfferId, i.Exchange, i.InstructionId))
                .ToList();
            return new AgentTurnResult(
                status,
                EncodeCursor(Items.Select(i => i.Key)),
                InCombat,
                Round,
                InCombat ? Timeline?.Stage.ToString() : null,
                InCombat ? Phase(Timeline?.CurrentPhase) : null,
                needs);
        }
    }

    private async Task<Situation> ReadAsync(Guid tableId, IReadOnlySet<string> seen)
    {
        var table = await _tablePortal.FetchAsync(tableId);
        var characters = await _characterListPortal.FetchAsync(tableId);
        // Dead NPCs are out of the round: no calls or phases wake them. An attack on one still
        // waits for its (passive) defense, so attacks list every NPC. A GM-run NPC (AgentControlled
        // false, design/NPC_AGENT_MCP.md "NPC generation") is never the agent's: nothing about it
        // wakes it - its turn, attacks on it, roll calls, power offers, sights or side changes
        var npcs = characters.Where(c => c.IsNpc && !c.IsDead && c.AgentControlled).ToList();
        var npcIds = npcs.Select(c => c.CharacterId).ToList();
        var allNpcIds = characters.Where(c => c.IsNpc && c.AgentControlled).Select(c => c.CharacterId).ToList();
        string Name(int id) => characters.FirstOrDefault(c => c.CharacterId == id)?.CharacterName ?? $"#{id}";
        string Names(IEnumerable<int> ids) => string.Join(", ", ids.Select(Name));

        var items = new List<Item>();
        // Every NPC's side (design/NPC_DISPOSITION.md): an event, not an open decision: listed only
        // when it changed since the cursor (IsNew); the cursor carries the current side keys
        items.AddRange(characters.Where(c => c.IsNpc && c.AgentControlled).Select(SideItem));
        // The table's log's sequence now, in the cursor as logseq:{n} (stage 9), and the GM's
        // announcements since the cursor's logseq: key: an event like a side change, listed only when
        // new (IsNew). The logseq: key itself is never listed (ToResult drops it)
        // The log's sequence is read before the announcements (a line published between the two reads is reported now,
        // not missed), and the key is never below the newest announcement reported (or the next wait reports it again)
        var logNow = _activityLog.GetRecent(tableId, 0, 1).LastOrDefault()?.Sequence ?? 0;
        var announcements = await AnnouncementItemsAsync(tableId, LogSequenceIn(seen) ?? 0);
        var highest = Math.Max(logNow, announcements.Count > 0 ? announcements.Max(a => a.Sequence) : 0);
        items.Add(new Item($"logseq:{highest}", "LogSequence", "", [], Sequence: highest));
        items.AddRange(announcements);
        items.AddRange(InstructionItems(tableId, seen));
        if (!table.IsInCombat)
        {
            items.Add(new Item(CombatOff, "CombatEnded", "The table is out of combat.", []));
            items.AddRange(AttackItems(allNpcIds));
            items.AddRange(RollCallItems(tableId, characters));
            items.AddRange(OfferItems(tableId, characters));
            items.AddRange(await ConcentrationItemsAsync(npcIds, Name));
            items.AddRange(await StepCallItemsAsync(tableId, allNpcIds, Name));
            // Stage 10: out of combat only, a player character walking into an NPC's sight is news
            items.AddRange(await SightedItemsAsync(tableId, npcs, Name));
            items.AddRange(AttackResultItems(tableId, characters, seen));
            return new Situation(false, table.CurrentRound, null, npcIds, items);
        }

        int round = table.CurrentRound;
        var timeline = _roundPhases.Get(tableId, round);
        items.Add(new Item(CombatOn, "CombatStarted",
            $"The table is in combat, round {round}. The round runs on the timeline: wait for the GM's calls and phases.", []));

        switch (timeline.Stage)
        {
            case RoundStage.BuyBackCall:
            {
                var undeclared = npcIds.Where(id => !timeline.DeclaredCharacterIds.Contains(id)).ToList();
                items.Add(new Item($"buyback:{round}", "BuyBackCall",
                    "The GM is calling for buy-backs (phase 0). Declare for each NPC with buy_back_time: " +
                    "phases to buy back for an extra, earlier action, or 0 for none. " +
                    (undeclared.Count > 0 ? $"Not declared yet: {Names(undeclared)}." : "Every NPC has declared."),
                    undeclared, "0"));
                break;
            }
            case RoundStage.BuyForwardCall when timeline.CallPhase is { } call:
                items.Add(new Item($"buyforward:{round}:{call}", "BuyForwardCall",
                    $"The GM is asking who acts in {Phase(call)}. For an NPC that should act then, call " +
                    "act_in_next_phase (\"held\" if it hasn't used its regular action, else \"extra\"). " +
                    "NPCs that don't act need nothing.",
                    npcIds, Phase(call)));
                break;
            case RoundStage.Timeline when timeline.CurrentPhase is { } phase:
            {
                var acting = phase == 0
                    ? npcIds
                    : timeline.InPhase(phase).Select(s => s.CharacterId).Where(npcIds.Contains).Distinct().ToList();
                if (acting.Count > 0)
                    items.Add(new Item($"phase:{round}:{phase}", "NpcPhase",
                        phase == 0
                            ? $"Phase P, the primary phase: every NPC may take its action now - any one of them " +
                              $"(attack, activate_power, move, reload, use_item, treat, take_action, rest, say...) " +
                              $"- or hold it for a later phase. NPCs: {Names(acting)}."
                            : $"Phase {Phase(phase)}: {Names(acting)} act now.",
                        acting, Phase(phase)));
                break;
            }
        }

        items.AddRange(AttackItems(allNpcIds));
        items.AddRange(RollCallItems(tableId, characters));
        items.AddRange(OfferItems(tableId, characters));
        items.AddRange(await ConcentrationItemsAsync(npcIds, Name));
        items.AddRange(await StepCallItemsAsync(tableId, allNpcIds, Name));
        items.AddRange(AttackResultItems(tableId, characters, seen));
        return new Situation(true, round, timeline, npcIds, items);
    }

    /// <summary>
    /// The NPCs with a concentration of their own running that the agent should know about (design/POWERS.md
    /// "Built (stage 12)"): gathering mana (<see cref="ManaGathering"/>, a concentration the time system moves),
    /// or an extended action's (a ritual or another undertaking; <c>take_step</c> works it, and a broken
    /// concentration ends it). Not decisions: reported so the agent isn't surprised by what an NPC is doing.
    /// </summary>
    private async Task<List<Item>> ConcentrationItemsAsync(IReadOnlyList<int> npcIds, Func<int, string> name)
    {
        var items = new List<Item>();
        if (npcIds.Count == 0)
            return items;
        // Review finding 8: the watcher reads the whole table often (every refresh, every wake), so a full
        // character is fetched only when a cheaper read says there may be something to report: one batch read
        // of the stored rows first - gathering and an extended action's concentration are both concentration
        // effects, so an NPC whose stored effects carry none has nothing to report and is not fetched at all -
        // and only the NPCs that might are fetched in full (and only the alive ones are passed in)
        var stored = new Dictionary<int, Threa.Dal.Dto.Character>();
        foreach (var character in await _characters.GetCharactersByIdsAsync(npcIds))
            stored[character.Id] = character;
        foreach (var id in npcIds)
        {
            if (!stored.TryGetValue(id, out var row))
                continue; // gone since the table was read
            if (!row.Effects.Any(e => e.EffectType == Threa.Dal.Dto.EffectType.Concentration))
                continue; // no concentration of any kind: nothing to report, and no full fetch needed
            CharacterEdit character;
            try
            {
                character = await _characterPortal.FetchAsync(id);
            }
            catch (Exception ex) when (Gone.IsGone(ex))
            {
                // Review finding 5: gone since the list was read (the data portal wraps the fetch's failures,
                // so the NotFoundException comes under them - the shared helper): skip that NPC
                continue;
            }
            if (ManaGathering.IsGathering(character))
            {
                var effect = character.Effects.FirstOrDefault(e => e.EffectType == Threa.Dal.Dto.EffectType.Concentration
                    && ConcentrationState.FromJson(e.BehaviorState)?.ConcentrationType == ManaGathering.ConcentrationType);
                var payload = effect == null ? null
                    : ManaGatheringPayload.FromJson(ConcentrationState.FromJson(effect.BehaviorState)?.DeferredActionPayload);
                var pool = payload?.PoolName ?? "mana";
                items.Add(new Item($"gathering:{id}", "Gathering",
                    $"{name(id)} is gathering {pool}: a concentration under way (an action, an active defense or " +
                    "an attack breaks it; what came in stays). Nothing to answer; it ends when the mana is in, " +
                    "the pool is full, the FAT would run out, or the table's clock moves it.",
                    [id]));
            }
            else if (character.GetConcentrationType() == ExtendedActions.ConcentrationType)
            {
                var effect = character.Effects.FirstOrDefault(e => e.EffectType == Threa.Dal.Dto.EffectType.Concentration
                    && ConcentrationState.FromJson(e.BehaviorState)?.ConcentrationType == ExtendedActions.ConcentrationType);
                var action = effect == null ? null : await ActionAsync(
                    ConcentrationState.FromJson(effect.BehaviorState)?.DeferredActionPayload);
                // Review finding 8: the message lists every way out - take_step, leave_extended_action and,
                // for the action's leader, complete_extended_action - not only the step
                var options = action is { } some && some.LeaderId == id
                    ? "take_step in it, leave_extended_action or - as its leader - complete_extended_action"
                    : "take_step in it or leave_extended_action";
                items.Add(new Item($"extended:{id}", "ExtendedConcentration",
                    $"{name(id)} holds {action?.Name ?? "an extended action"}'s concentration (an extended action " +
                    $"under way; a broken concentration ends it). It may {options} " +
                    "(join_extended_action joins another one).",
                    [id]));
            }
        }
        return items;
    }

    // The extended action by the id a concentration's payload carries, or null when it's gone
    private async Task<Threa.Dal.Dto.ExtendedAction?> ActionAsync(string? payload)
    {
        if (payload == null || !int.TryParse(payload, out var actionId))
            return null;
        try
        {
            return await _extendedActions.GetAsync(actionId);
        }
        catch (Threa.Dal.NotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// The NPCs the GM has called for a step of (design/POWERS.md "Built (stage 8a)", decision 29: the GM's Call
    /// marks whose step it is), running extended actions only: answer with <c>take_step</c>.
    /// </summary>
    private async Task<List<Item>> StepCallItemsAsync(Guid tableId, IReadOnlyList<int> npcIds, Func<int, string> name)
    {
        var items = new List<Item>();
        var here = npcIds.ToHashSet();
        foreach (var action in await _extendedActions.GetForTableAsync(tableId))
            if (action.CalledCharacterId is { } called && here.Contains(called))
                // Task C finding 6: the key counts the GM's calls for the action (ExtendedAction.CallCount,
                // raised by CallStepAsync), so it changes only when the GM makes a new call - not when a step
                // is taken (the old key counted the steps, so another participant's step woke the agent again,
                // and a second call for the same NPC without one was the same key already in the cursor)
                items.Add(new Item($"stepcall:{action.Id}:{called}:{action.CallCount}", "CalledStep",
                    $"The GM calls for {name(called)}'s step in {action.Name} (extended action id {action.Id}). " +
                    "Answer with take_step; a mark, not a called roll.",
                    [called]));
        return items;
    }

    /// <summary>
    /// Whether an item is news for the cursor: one the cursor doesn't hold - except a side change,
    /// which is news only when the cursor holds <c>side:{npcId}:*</c> with a different value (an NPC
    /// with no side key in the cursor: the first call, a newly spawned NPC, an old cursor - isn't
    /// news), and a GM announcement, which is news only when the cursor holds a <c>logseq:</c> key
    /// whose number is lower than the line's (no <c>logseq:</c> key, as on the first call, means none
    /// is news).
    /// </summary>
    private static bool IsNew(Item item, IReadOnlySet<string> seen)
    {
        if (item.Kind == "LogSequence")
            return false; // the cursor's own bookkeeping (stage 9): it never wakes and is never listed
        if (item.Kind == "SideChanged" && item.NpcIds is [var npcId])
        {
            var prefix = $"side:{npcId}:";
            return seen.Any(key => key.StartsWith(prefix, StringComparison.Ordinal) && key != item.Key);
        }
        if (item.Kind == "Announcement")
            return LogSequenceIn(seen) is { } seq && item.Sequence > seq;
        return !seen.Contains(item.Key);
    }

    /// <summary>The highest <c>logseq:</c> key number in the cursor, or null when it holds none
    /// (the first call): stage 9's record of where the table's log stood at the read.</summary>
    private static long? LogSequenceIn(IReadOnlySet<string> seen)
    {
        long? highest = null;
        foreach (var key in seen)
            if (key.StartsWith(LogSeqPrefix, StringComparison.Ordinal)
                && long.TryParse(key[LogSeqPrefix.Length..], out var n)
                && (highest == null || n > highest.Value))
                highest = n;
        return highest;
    }

    /// <summary>
    /// The GM's announcements posted after <paramref name="afterSequence"/> (stage 9): the table's log
    /// lines the GM typed into the announcement box (<see cref="ActivityLogMessage.IsGmNarration"/>, what
    /// GmTable.razor's SendAnnouncement publishes; not the app's own lines in the GM's name) - read from the log's recent history. An event like a side change:
    /// listed only when new (IsNew: the cursor's logseq: key lower than the line's).
    /// </summary>
    private async Task<List<Item>> AnnouncementItemsAsync(Guid tableId, long afterSequence)
    {
        var items = new List<Item>();
        // Every line after the cursor the history still holds (not the default 50: a busy log would push narration out)
        foreach (var line in _activityLog.GetRecent(tableId, afterSequence, int.MaxValue))
            if (line.IsGmNarration)
                items.Add(new Item($"announce:{line.Sequence}", "Announcement",
                    $"The GM announces: \"{line.Message}\"", [], Sequence: line.Sequence));
        return items;
    }

    /// <summary>
    /// What the GM told the agent privately and it hasn't carried out (<see cref="NpcAgentDesk"/>). A cursor
    /// that holds one shows that the agent has it.
    /// </summary>
    private List<Item> InstructionItems(Guid tableId, IReadOnlySet<string> seen)
    {
        var items = _desk.Open(tableId)
            .Select(i => new Item($"instruction:{i.Id:N}", "Instruction", i.Text, [], InstructionId: i.Id)).ToList();
        _desk.MarkRead(tableId, [.. items.Where(i => seen.Contains(i.Key)).Select(i => i.InstructionId!.Value)]);
        return items;
    }

    /// <summary>
    /// Player characters the table's NPCs see that they didn't see at the last wait (stage 10): out of
    /// combat only, with a battle map up, each NPC at the table that is alive and not passed out reads
    /// what it sees (<see cref="Map.NpcMapQueries.GetSurroundingsAsync"/>, its reach left at the
    /// default); a token it sees that is a player character - and not one it only senses in the dark -
    /// is a need. An event like a side change: listed only when new (its key not in the cursor); a PC
    /// that leaves sight drops its key, so seeing it again is news again. With no cursor (the first
    /// call) every current sighting is new: the agent's starting picture. A failure reading one NPC's
    /// surroundings skips that NPC, and nothing goes to the table's log.
    /// </summary>
    private async Task<List<Item>> SightedItemsAsync(Guid tableId, List<TableCharacterInfo> npcs, Func<int, string> name)
    {
        var items = new List<Item>();
        foreach (var npc in npcs.Where(c => !c.IsPassedOut))
        {
            Map.NpcSurroundings surroundings;
            try
            {
                surroundings = await _npcMap.GetSurroundingsAsync(tableId, npc.CharacterId, npc.CharacterName);
            }
            catch (Exception)
            {
                continue; // gone or unreadable since the table was read: skip that NPC, say nothing
            }
            if (!surroundings.OnMap)
                continue; // no token on the active scene: nothing it sees to report
            foreach (var token in surroundings.Sees)
            {
                if (token.Kind != "PlayerCharacter" || token.CharacterId is not { } pcId || token.OnlySensed)
                    continue; // an NPC, an object, or one it only senses in the dark: not a sighting
                items.Add(new Item($"sees:{npc.CharacterId}:{pcId}", "Sighted",
                    $"{name(npc.CharacterId)} sees {token.Name} {Math.Round(token.Meters)} m to the {token.Compass}",
                    [npc.CharacterId]));
            }
        }
        return items;
    }

    // An NPC's side (design/NPC_DISPOSITION.md): the key carries the disposition it stands at now
    private static Item SideItem(TableCharacterInfo npc) => new(
        $"side:{npc.CharacterId}:{(int)npc.Disposition}",
        "SideChanged",
        $"{npc.CharacterName} is now {npc.Disposition}: {SideMeaning(npc.Disposition)}.",
        [npc.CharacterId]);

    private static string SideMeaning(Threa.Dal.Dto.NpcDisposition disposition) => disposition switch
    {
        Threa.Dal.Dto.NpcDisposition.Friendly => "on the party's side",
        Threa.Dal.Dto.NpcDisposition.Neutral => "on nobody's side",
        _ => "against the party"
    };

    /// <summary>
    /// The exchanges the agent's own NPCs started that have finished since the last wait (finding 1:
    /// an attack or a power attack whose tool returned at lock-in): one need each. Resolved:
    /// <c>AttackResolved</c>, carrying the result the waiting tool used to return
    /// (<see cref="AgentTurnNeed.Exchange"/>). Called off: <c>AttackCancelled</c> (its cost refunded).
    /// The tracker holds each result until a later wait's cursor shows it was delivered (its key in
    /// the cursor's seen set), then drops it - so a wait that reads the result and is dropped (its
    /// cursor never used), a concurrent wait or a peek doesn't lose it, however old the cursor the
    /// agent waits with. An attacker gone from the table (or run by the GM now) has no agent to tell:
    /// its exchange is dropped.
    /// </summary>
    private List<Item> AttackResultItems(Guid tableId, TableCharacterList characters, IReadOnlySet<string> seen)
    {
        var items = new List<Item>();
        var delivered = new List<Guid>();
        foreach (var tracked in _exchangeTracker.Finished(tableId))
        {
            var interaction = tracked.Interaction;
            if (characters.All(c => c.CharacterId != interaction.AttackerId || !c.IsNpc || !c.AgentControlled))
            {
                _exchangeTracker.Forget(interaction.InteractionId);
                continue;
            }
            var key = $"attackresult:{interaction.InteractionId:N}";
            Item item;
            if (interaction.State == TargetingState.Resolved && interaction.Resolution is not null)
            {
                var exchange = AgentExchangeResult.From(interaction);
                var what = interaction.AttackerData.PowerAttack is { PowerName: { Length: > 0 } powerName }
                    ? $"{interaction.AttackerName}'s {powerName} on {interaction.DefenderName}"
                    : $"{interaction.AttackerName}'s attack on {interaction.DefenderName}";
                var outcome = exchange.IsHit
                    ? $"hit (SV {exchange.SuccessValue}, {exchange.FatigueDamage} FAT, {exchange.VitalityDamage} VIT"
                      + (exchange.WoundsDealt > 0 ? $", {exchange.WoundsDealt} wound(s)" : "") + ")."
                    : $"missed (SV {exchange.SuccessValue}).";
                item = new Item(key, "AttackResolved", $"{what} resolved: {outcome}" + NpcAgentActions.MapChangesText(exchange),
                    [interaction.AttackerId], null, interaction.InteractionId, Exchange: exchange);
            }
            else if (interaction.State == TargetingState.Cancelled)
            {
                item = new Item(key, "AttackCancelled",
                    $"{interaction.AttackerName}'s attack on {interaction.DefenderName} was called off"
                    + (string.IsNullOrEmpty(interaction.CancelReason) ? "." : $": {interaction.CancelReason}")
                    + " Anything paid for it was refunded.",
                    [interaction.AttackerId], null, interaction.InteractionId);
            }
            else
            {
                continue; // neither finished: it stays tracked
            }
            items.Add(item);
            // Keep the result until a later wait's cursor shows it was delivered (its key in the
            // cursor's seen set), then forget it: a wait that reads it and is dropped (its cursor
            // never used), a concurrent wait or a peek doesn't lose it. Retention still bounds it
            if (seen.Contains(key))
                delivered.Add(interaction.InteractionId);
        }
        if (delivered.Count > 0)
            _exchangeTracker.Forget([.. delivered]);
        return items;
    }

    /// <summary>Attacks on the NPCs that are still waiting for the NPC's defense.</summary>
    private IEnumerable<Item> AttackItems(IReadOnlyList<int> npcIds) =>
        npcIds.SelectMany(_targeting.GetPendingInteractionsForDefender)
            .Where(i => i.State is not (TargetingState.Resolved or TargetingState.Cancelled) && !i.DefenderConfirmed)
            .DistinctBy(i => i.InteractionId)
            .OrderBy(i => i.CreatedAt)
            .Select(i => new Item($"attack:{i.InteractionId:N}", "Attacked",
                $"{i.AttackerName} is attacking {i.DefenderName}" +
                (i.AttackerData.WeaponName is { } w ? $" with {w}" : "") +
                ". Answer with defend (interaction id below).",
                [i.DefenderId], null, i.InteractionId));

    /// <summary>
    /// The GM's open calls for a roll still waiting for one of the table's NPCs that can roll (not dead or passed
    /// out), oldest first, one need per call naming the NPCs still to answer. The TV is given as players see it.
    /// </summary>
    private IEnumerable<Item> RollCallItems(Guid tableId, TableCharacterList characters)
    {
        var able = characters.Where(c => c.IsNpc && !c.IsDead && !c.IsPassedOut && c.AgentControlled)
            .ToDictionary(c => c.CharacterId, c => c.CharacterName);
        foreach (var call in _rollCalls.ForTable(tableId).Where(c => !c.IsClosed).OrderBy(c => c.CalledAt))
        {
            var waiting = call.Answers
                .Where(a => a.IsNpc && a.Status == RollCallAnswerStatus.Waiting && able.ContainsKey(a.CharacterId))
                .Select(a => a.CharacterId)
                .ToList();
            if (waiting.Count == 0)
                continue;
            string tv = call.HideTargetValue ? " (the TV is hidden: the GM judges the total)"
                : call.TargetValue == null ? " (no TV: the GM judges the total)"
                : "";
            string note = string.IsNullOrEmpty(call.Note) ? "" : $" The GM says: \"{call.Note}\"";
            yield return new Item($"rollcall:{call.CallId:N}", "RollCall",
                $"The GM calls for a roll of {call.Describe(forPlayers: true)}{tv} from {string.Join(", ", waiting.Select(id => able[id]))}." +
                note + " Answer for each with answer_roll_call (the call id below). It isn't an action; a boost " +
                "(apBoost/fatBoost, +1 AS each) is paid from the NPC and is your choice, no GM approval.",
                waiting, CallId: call.CallId);
        }
    }

    /// <summary>
    /// Powers cast on the table's NPCs that can answer (not dead or passed out: the GM answers for those) waiting for an
    /// answer (stage 5c), oldest first; an offer whose caster has left the table has lapsed and isn't listed. The agent
    /// is told what its NPC knows: no caster for a subtle cast or a hidden NPC's.
    /// </summary>
    private IEnumerable<Item> OfferItems(Guid tableId, TableCharacterList characters)
    {
        var able = characters.Where(c => c.IsNpc && !c.IsDead && !c.IsPassedOut && c.AgentControlled).Select(c => c.CharacterId).ToHashSet();
        var here = characters.Select(c => c.CharacterId).ToHashSet();
        foreach (var offer in _offers.ForTable(tableId)
                     .Where(o => o.TargetIsNpc && able.Contains(o.TargetId) && here.Contains(o.CasterId)))
            yield return new Item($"offer:{offer.OfferId:N}", "PowerOffer",
                $"{offer.Describe()} Answer with answer_power_offer (the offer id below): accept it, and it lands; or " +
                $"resist it, and {offer.TargetName} rolls {PowerOfferService.ResistWithOf(offer)} against the cast's " +
                "total, as a defense against an attack (then defend it when it is reported as Attacked). There is no " +
                "declining it for free.",
                [offer.TargetId], OfferId: offer.OfferId);
    }

    private static string? Phase(int? phase) =>
        phase is { } p ? RoundPhaseState.FormatPhase(p).Replace('−', '-') : null;

    private static string EncodeCursor(IEnumerable<string> keys) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join("\n", keys)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The keys in a cursor. No cursor means nothing seen, and not being in combat isn't news.</summary>
    private static HashSet<string> DecodeCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor))
            return [CombatOff];
        try
        {
            var base64 = cursor.Trim().Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=');
            var keys = Encoding.UTF8.GetString(Convert.FromBase64String(base64)).Split('\n');
            if (!keys.Contains(CombatOn) && !keys.Contains(CombatOff))
                throw new FormatException();
            return [.. keys];
        }
        catch (FormatException)
        {
            throw new AgentActionException("That cursor isn't one wait_for_npc_turn returned; leave it out to start over.");
        }
    }
}
