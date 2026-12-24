using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.GamePlay;
using GameMechanics.Messaging;
using Threa.Dal.Dto;

namespace GameMechanics.Time;

/// <summary>
/// What a <see cref="TableTimeService"/> call did.
/// </summary>
public sealed class TableTimeResult
{
    /// <summary>The table as saved (or as fetched, when nothing changed).</summary>
    public required TableEdit Table { get; init; }

    /// <summary>Whether the table changed. False when the table's state doesn't allow the
    /// operation (see <see cref="Error"/>) or it was already in the requested state.</summary>
    public bool Changed { get; init; }

    /// <summary>Why nothing changed, when the table's state doesn't allow the operation.</summary>
    public string? Error { get; init; }

    /// <summary>Activity log lines published for this call.</summary>
    public IReadOnlyList<string> Log { get; init; } = [];

    /// <summary>Processing of the table's characters, when time moved forward.</summary>
    public TimeAdvancementResult? Advancement { get; init; }

    /// <summary>The result of <see cref="TableTimeService.GetSkipUnits"/> for the time that
    /// passed, when time moved forward by a time skip.</summary>
    public TimeSkip? Skip { get; init; }
}

/// <summary>
/// A time skip in the units <see cref="CharacterEdit.ProcessTimeSkip"/> takes.
/// </summary>
/// <param name="Unit">EndOfRound, or a time skip unit (minute and up).</param>
/// <param name="Count">How many units.</param>
public readonly record struct TimeSkip(TimeEventType Unit, int Count)
{
    /// <summary>Seconds per unit (a round is 3 seconds).</summary>
    public static long SecondsPer(TimeEventType unit) => unit switch
    {
        TimeEventType.EndOfRound => GameRules.SecondsPerRound,
        TimeEventType.EndOfMinute => GameRules.SecondsPerMinute,
        TimeEventType.EndOfHour => GameRules.SecondsPerHour,
        TimeEventType.EndOfDay => GameRules.SecondsPerDay,
        TimeEventType.EndOfWeek => GameRules.SecondsPerWeek,
        _ => throw new ArgumentOutOfRangeException(nameof(unit), unit, null)
    };

    /// <summary>Total seconds the skip covers.</summary>
    public long Seconds => SecondsPer(Unit) * Count;

    /// <summary>E.g. "1 round", "10 minutes", "2 hours".</summary>
    public string Description => Unit switch
    {
        TimeEventType.EndOfRound => Plural(Count, "round"),
        TimeEventType.EndOfMinute => Plural(Count, "minute"),
        TimeEventType.EndOfHour => Plural(Count, "hour"),
        TimeEventType.EndOfDay => Plural(Count, "day"),
        TimeEventType.EndOfWeek => Plural(Count, "week"),
        _ => $"{Count} × {Unit}"
    };

    private static string Plural(int count, string unit) => $"{count} {unit}{(count == 1 ? "" : "s")}";
}

/// <summary>
/// The GM's control of a table's time, independent of any UI: entering and leaving combat,
/// advancing rounds, advancing or setting the game clock. Each call loads the table, changes
/// it, saves it, processes the table's characters for the time that passed
/// (<see cref="TimeAdvancementService"/>), writes the activity log and notifies GM and player
/// pages, so a headless caller (tests, an agent) has the same effect as the GM's buttons.
/// </summary>
/// <remarks>
/// The table clock is <see cref="TableEdit.CurrentTimeSeconds"/>. Characters are processed from
/// the clock as it was <em>before</em> the change, because processing moves each character's
/// own clock forward by the time that passed; afterwards the two clocks agree.
/// </remarks>
public class TableTimeService
{
    private readonly IDataPortal<TableEdit> _tablePortal;
    private readonly TimeAdvancementService _timeAdvancement;
    private readonly ITimeEventPublisher _publisher;
    private readonly IActivityLogService _activityLog;
    private readonly IGameTimeFormatService _timeFormat;
    private readonly RoundPhaseTracker _roundPhases;
    private readonly Combat.TargetedExchange _exchanges;
    private readonly Threa.Dal.ISceneDal _sceneDal;
    private readonly Agents.NpcPlanBook _plans;
    private readonly IMapUpdateService? _mapUpdates;
    private readonly Map.SceneTriggers? _sceneTriggers;
    private readonly Powers.PowerPlaces? _powerPlaces;
    private readonly Powers.ExtendedActionService? _extendedActions;

    public TableTimeService(
        IDataPortal<TableEdit> tablePortal,
        TimeAdvancementService timeAdvancement,
        ITimeEventPublisher publisher,
        IActivityLogService activityLog,
        IGameTimeFormatService timeFormat,
        RoundPhaseTracker roundPhases,
        Combat.TargetedExchange exchanges,
        Threa.Dal.ISceneDal sceneDal,
        Agents.NpcPlanBook plans,
        IMapUpdateService? mapUpdates = null,
        Map.SceneTriggers? sceneTriggers = null,
        Powers.PowerPlaces? powerPlaces = null,
        Powers.ExtendedActionService? extendedActions = null)
    {
        _extendedActions = extendedActions;
        _plans = plans;
        _powerPlaces = powerPlaces;
        _sceneTriggers = sceneTriggers;
        _exchanges = exchanges;
        _sceneDal = sceneDal;
        _mapUpdates = mapUpdates;
        _tablePortal = tablePortal;
        _timeAdvancement = timeAdvancement;
        _publisher = publisher;
        _activityLog = activityLog;
        _timeFormat = timeFormat;
        _roundPhases = roundPhases;
    }

    /// <summary>Name the GM's actions are logged under.</summary>
    public const string GmSource = "GM";

    #region Combat

    /// <summary>
    /// Enters combat: the round counter restarts at 1 without moving the game clock, and every
    /// character at the table's AP is refilled to Max (Rocky 2026-12-22). Only an active (not
    /// lobby, paused or ended) table can enter combat.
    /// </summary>
    /// <param name="source">Who the activity log credits (default "GM").</param>
    public async Task<TableTimeResult> StartCombatAsync(Guid tableId, string source = GmSource)
    {
        var table = await _tablePortal.FetchAsync(tableId);
        if (table.Status != TableStatus.Active)
            return NotActive(table, "start combat");
        if (table.IsInCombat)
            return new TableTimeResult { Table = table, Error = "The table is already in combat." };

        table.EnterCombat();
        table = await _tablePortal.UpdateAsync(table);
        _roundPhases.Reset(tableId);

        // Actions taken out of combat (e.g. reloading between fights) don't count against the
        // first round: no multiple-action penalty, and the character can still rest. Every
        // character at the table's AP is refilled to Max (Rocky 2026-12-22; a surplus above Max
        // stays) in the same clear
        // A mana gathering under way stops: it's never done in a fight
        var cleared = await _timeAdvancement.ClearRoundStateAsync(tableId, combatStarting: true);
        if (cleared.Errors.Count > 0)
            Log(tableId, $"Round AP not reset: {string.Join("; ", cleared.Errors)}", source, ActivityCategory.Combat);
        foreach (var stopped in cleared.Completions)
            Log(tableId, stopped.Message, source, stopped.Category, stopped.GmOnly);
        if (cleared.SourcesChanged)
            table = await _tablePortal.FetchAsync(tableId); // an item power that switched itself on may have drawn a source
        // ...nor moves on the map: the first round's movement starts from nothing
        await ClearRoundMovementAsync(tableId, source, combatChanged: true);

        var log = Log(tableId, "Combat started!", source, ActivityCategory.Combat);
        await EnsureConnectedAsync();
        await _publisher.PublishCombatStateAsync(new CombatStateMessage
        {
            EnteringCombat = true,
            CampaignId = tableId.ToString(),
            SourceId = source,
            EncounterName = "Combat"
        });

        return new TableTimeResult { Table = table, Changed = true, Log = [log] };
    }

    /// <summary>
    /// Leaves combat. The round counter and the clock stay where they are, and every character
    /// at the table's AP is refilled to Max (Rocky 2026-12-22).
    /// </summary>
    /// <param name="source">Who the activity log credits (default "GM").</param>
    public async Task<TableTimeResult> EndCombatAsync(Guid tableId, string source = GmSource)
    {
        var table = await _tablePortal.FetchAsync(tableId);
        if (!table.IsInCombat)
            return new TableTimeResult { Table = table, Error = "The table is not in combat." };

        // Rocky 2026-12-06: open exchanges are settled as at the end of a round, before the round
        // state is cleared (no payment outlives it)
        var settled = await EndOpenExchangesAsync(tableId, source, "combat ended");

        // The table as stored after settling (a save meanwhile isn't overwritten or refused)
        table = await _tablePortal.FetchAsync(tableId);
        table.ExitCombat();
        table = await _tablePortal.UpdateAsync(table);
        _roundPhases.Reset(tableId);
        _plans.StopAll(tableId);

        // The round's AP state (saved with each character) doesn't outlive combat: rested AP
        // comes back, the next action isn't a "multiple action", and every character at the
        // table's AP is refilled to Max (Rocky 2026-12-22; a surplus above Max stays)
        var cleared = await _timeAdvancement.ClearRoundStateAsync(tableId);
        if (cleared.Errors.Count > 0)
            Log(tableId, $"Round AP not reset: {string.Join("; ", cleared.Errors)}", source, ActivityCategory.Combat);
        // Out of combat moves aren't metered: nothing of the round's movement stays
        await ClearRoundMovementAsync(tableId, source, combatChanged: true);

        var log = Log(tableId, "Combat ended", source, ActivityCategory.Combat);
        await EnsureConnectedAsync();
        await _publisher.PublishCombatStateAsync(new CombatStateMessage
        {
            EnteringCombat = false,
            CampaignId = tableId.ToString(),
            SourceId = source
        });

        return new TableTimeResult { Table = table, Changed = true, Log = [.. settled, log] };
    }

    #endregion

    #region Rounds and time

    /// <summary>
    /// Advances the table by whole rounds (3 seconds each) and runs end-of-round processing
    /// (AP recovery, pending damage/healing, effects, concentration) on every character at the
    /// table, once per round. Only an active table can advance.
    /// </summary>
    /// <param name="count">Rounds to advance (at least 1).</param>
    /// <param name="source">Who the activity log credits (default "GM").</param>
    public async Task<TableTimeResult> AdvanceRoundsAsync(Guid tableId, int count = 1, string source = GmSource)
    {
        if (count < 1)
            throw new ArgumentOutOfRangeException(nameof(count), count, "Advance at least one round.");

        var table = await _tablePortal.FetchAsync(tableId);
        if (table.Status != TableStatus.Active)
            return NotActive(table, "advance rounds");

        // Round N's open exchanges are settled while it is still round N (before the table moves
        // on and the timeline resets)
        var log = new List<string>(await EndOpenExchangesAsync(tableId, source));

        table = await _tablePortal.FetchAsync(tableId); // as stored after settling
        long before = table.CurrentTimeSeconds;
        table.AdvanceRounds(count);
        table = await _tablePortal.UpdateAsync(table);
        _roundPhases.Reset(tableId); // the next round starts a fresh timeline
        await ClearRoundMovementAsync(tableId, source); // ...and fresh movement on the map

        log.AddRange(new List<string>
        {
            Log(tableId, count == 1
                ? $"Advanced to round {table.CurrentRound}"
                : $"Advanced {count} rounds to round {table.CurrentRound}", source, ActivityCategory.Time)
        });

        var advancement = await _timeAdvancement.AdvanceRoundsAsync(tableId, count, before);
        log.AddRange(LogErrors(tableId, advancement, source));
        if (advancement.SourcesChanged)
            table = await _tablePortal.FetchAsync(tableId); // items recharging drew its limited sources down
        // Tokens that ended the round in a region (stage 9): after the characters' round processing,
        // so an effect a trigger puts on starts at the table's time, not a round ahead of it
        await FireRoundEndTriggersAsync(tableId);
        // Powers on a place (stage 7) that have run out, after their round's end triggers fired
        await EndPlacesAsync(tableId);
        // Extended actions (stage 8a) whose participants' concentrations broke, as the round's processing ran
        await CheckExtendedActionsAsync(tableId);

        await EnsureConnectedAsync();

        await _publisher.PublishTimeEventAsync(new TimeEventMessage
        {
            EventType = TimeEventType.EndOfRound,
            Count = count,
            CampaignId = tableId.ToString(),
            SourceId = source
        });

        return new TableTimeResult { Table = table, Changed = true, Log = log, Advancement = advancement };
    }

    /// <summary>
    /// Moves the game clock forward by <paramref name="seconds"/> (outside combat: +1 minute,
    /// +1 hour, ...) and processes the time that passed on every character at the table.
    /// Only an active table can advance.
    /// </summary>
    /// <param name="source">Who the activity log credits (default "GM").</param>
    public async Task<TableTimeResult> AdvanceTimeAsync(Guid tableId, int seconds, string source = GmSource)
    {
        if (seconds < 1)
            throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "Advance by at least one second.");

        var table = await _tablePortal.FetchAsync(tableId);
        if (table.Status != TableStatus.Active)
            return NotActive(table, "advance time");

        var skip = GetSkipUnits(seconds);
        // At least a round passes: the open exchanges are settled before the clock moves
        var log = new List<string>(skip is null ? [] : await EndOpenExchangesAsync(tableId, source));

        table = await _tablePortal.FetchAsync(tableId); // as stored after settling
        long before = table.CurrentTimeSeconds;
        table.AdvanceTime(seconds);
        table = await _tablePortal.UpdateAsync(table);
        if (skip != null)
            await ClearRoundMovementAsync(tableId, source); // at least a round passed

        log.Add(Log(tableId, $"Advanced time by {DescribeSeconds(seconds, skip)}", source, ActivityCategory.Time));
        var advancement = await ProcessCharactersAsync(tableId, skip, before, source);
        log.AddRange(LogErrors(tableId, advancement, source));
        if (advancement?.SourcesChanged == true)
            table = await _tablePortal.FetchAsync(tableId); // items recharging drew its limited sources down
        await EndPlacesAsync(tableId);
        await CheckExtendedActionsAsync(tableId);

        return new TableTimeResult { Table = table, Changed = true, Log = log, Advancement = advancement, Skip = skip };
    }

    /// <summary>
    /// Sets the game clock. In the lobby this sets the session's start time. On an active
    /// table, moving the clock forward processes the time that passed on every character at
    /// the table; moving it back processes nothing (characters keep their own clocks).
    /// </summary>
    /// <param name="epochSeconds">The new game time.</param>
    /// <param name="source">Who the activity log credits (default "GM").</param>
    public async Task<TableTimeResult> SetTimeAsync(Guid tableId, long epochSeconds, string source = GmSource)
    {
        var table = await _tablePortal.FetchAsync(tableId);

        if (table.Status == TableStatus.Lobby)
        {
            table.SetTime(epochSeconds);
            table = await _tablePortal.UpdateAsync(table);
            return new TableTimeResult { Table = table, Changed = true };
        }
        if (table.Status != TableStatus.Active)
            return NotActive(table, "set the time");

        // Moving at least a round forward: the open exchanges are settled before the clock moves
        var log = new List<string>(GetSkipUnits(epochSeconds - table.CurrentTimeSeconds) is null
            ? [] : await EndOpenExchangesAsync(tableId, source));

        table = await _tablePortal.FetchAsync(tableId); // as stored after settling
        long before = table.CurrentTimeSeconds;
        table.SetTime(epochSeconds);
        table = await _tablePortal.UpdateAsync(table);

        log.Add(Log(tableId, $"Game time set to {_timeFormat.FormatFull(table.CurrentTimeSeconds)}", source, ActivityCategory.Time));

        long delta = epochSeconds - before;
        if (delta <= 0)
            return new TableTimeResult { Table = table, Changed = true, Log = log };

        var skip = GetSkipUnits(delta);
        if (skip != null)
            await ClearRoundMovementAsync(tableId, source); // at least a round passed
        var advancement = await ProcessCharactersAsync(tableId, skip, before, source);
        log.AddRange(LogErrors(tableId, advancement, source));
        if (advancement?.SourcesChanged == true)
            table = await _tablePortal.FetchAsync(tableId); // items recharging drew its limited sources down
        await EndPlacesAsync(tableId);
        await CheckExtendedActionsAsync(tableId);

        return new TableTimeResult { Table = table, Changed = true, Log = log, Advancement = advancement, Skip = skip };
    }

    /// <summary>
    /// What <see cref="AdvanceTimeAsync"/> by <paramref name="seconds"/> would do to the characters
    /// (who would die or pass out, and when), without doing it: the GM is asked first when there's
    /// anything to warn about. Nothing for a table that can't advance.
    /// </summary>
    public async Task<TimeSkipPreview> PreviewAdvanceAsync(Guid tableId, long seconds)
    {
        var table = await _tablePortal.FetchAsync(tableId);
        if (table.Status != TableStatus.Active || seconds < GameRules.SecondsPerRound)
            return TimeSkipPreview.None;
        // The time the skip itself processes (whole minutes over a minute: GetSkipUnits)
        if (GetSkipUnits(seconds) is not { } skip)
            return TimeSkipPreview.None;
        return await _timeAdvancement.PreviewTimeSkipAsync(tableId, skip.Seconds, table.CurrentTimeSeconds);
    }

    /// <summary>
    /// What <see cref="SetTimeAsync"/> to <paramref name="epochSeconds"/> would do to the characters
    /// (moving the clock forward on an active table), without doing it.
    /// </summary>
    public async Task<TimeSkipPreview> PreviewSetTimeAsync(Guid tableId, long epochSeconds)
    {
        var table = await _tablePortal.FetchAsync(tableId);
        long seconds = epochSeconds - table.CurrentTimeSeconds;
        if (table.Status != TableStatus.Active || seconds < GameRules.SecondsPerRound)
            return TimeSkipPreview.None;
        // The time the skip itself processes (whole minutes over a minute: GetSkipUnits)
        if (GetSkipUnits(seconds) is not { } skip)
            return TimeSkipPreview.None;
        return await _timeAdvancement.PreviewTimeSkipAsync(tableId, skip.Seconds, table.CurrentTimeSeconds);
    }

    /// <summary>
    /// The time skip that processes <paramref name="seconds"/> on the characters: the largest
    /// unit that divides it evenly, else whole minutes (under a minute: whole rounds). Seconds
    /// left over aren't processed; characters' clocks catch up to the table's on the next
    /// advance. Null when not even a round passed.
    /// </summary>
    public static TimeSkip? GetSkipUnits(long seconds)
    {
        if (seconds < 3)
            return null;
        if (seconds < 60)
            return new TimeSkip(TimeEventType.EndOfRound, (int)(seconds / 3));

        TimeEventType[] units =
        [
            TimeEventType.EndOfWeek, TimeEventType.EndOfDay, TimeEventType.EndOfHour, TimeEventType.EndOfMinute
        ];
        var unit = units.First(u => seconds % TimeSkip.SecondsPer(u) == 0 || u == TimeEventType.EndOfMinute);
        return new TimeSkip(unit, (int)(seconds / TimeSkip.SecondsPer(unit)));
    }

    private async Task<TimeAdvancementResult?> ProcessCharactersAsync(
        Guid tableId, TimeSkip? skip, long tableTimeBefore, string source)
    {
        if (skip is not { } s)
            return null;

        if (s.Unit == TimeEventType.EndOfRound)
        {
            var rounds = await _timeAdvancement.AdvanceRoundsAsync(tableId, s.Count, tableTimeBefore);
            await PublishTimeSkipAsync(tableId, s, source);
            return rounds;
        }

        var result = await _timeAdvancement.ProcessTimeSkipAsync(tableId, s.Unit, s.Count, tableTimeBefore);
        await PublishTimeSkipAsync(tableId, s, source);
        return result;
    }

    /// <summary>
    /// Rocky 2026-12-06: the table's exchanges still open when a round (or combat) ends are settled
    /// before the table moves on and before the characters' round processing (design/TARGETED_EXCHANGE.md "End of round"): a locked-in
    /// attack resolves (against a passive defense if the defender hadn't locked one in) and its hit
    /// lands this round; one not locked in is called off and refunded. Refunds land before
    /// <see cref="ActionPoints.EndOfRound"/>, so the round's recovery counts them as unspent.
    /// </summary>
    private async Task<IReadOnlyList<string>> EndOpenExchangesAsync(Guid tableId, string source, string occasion = "the round ended")
    {
        var lines = await _exchanges.EndOfRoundAsync(tableId, occasion);
        foreach (var line in lines)
            Log(tableId, line, source, ActivityCategory.Combat);
        return lines;
    }

    /// <summary>
    /// A new round (or combat starting or ending, or a time skip): every token at the table starts
    /// it with no movement and no sprint (design/BATTLE_MAP.md "Built (stage 8)"), one statement for
    /// the table's scenes; the map views fetch their tokens again (when combat starts or ends,
    /// <paramref name="combatChanged"/>, always: they show the round's movement only in combat). A
    /// failure is logged, not thrown: the clock has already moved.
    /// </summary>
    private async Task ClearRoundMovementAsync(Guid tableId, string source, bool combatChanged = false)
    {
        try
        {
            if (await _sceneDal.ClearRoundMovementAsync(tableId) > 0 || combatChanged)
                _mapUpdates?.Publish(new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.TokensChanged });
        }
        catch (Exception ex)
        {
            Log(tableId, $"Map movement not reset: {ex.Message}", source, ActivityCategory.Combat);
        }
    }

    /// <summary>
    /// The round ended with tokens inside regions: their "ends the round inside" triggers fire on the
    /// active scene (design/BATTLE_MAP.md "Built (stage 9)"), once per advance however many rounds it
    /// is. Never fails the advance: <see cref="Map.SceneTriggers.FireRoundEndAsync"/> logs a failure
    /// and tells the GM (a notice on the map panel), never the table's log.
    /// </summary>
    private async Task FireRoundEndTriggersAsync(Guid tableId)
    {
        if (_sceneTriggers != null)
            await _sceneTriggers.FireRoundEndAsync(tableId);
    }
    /// <summary>
    /// Takes away the table's powers on a place that have run out or whose concentration is gone (design/POWERS.md
    /// "Built (stage 7)"). Never fails the clock: <see cref="Powers.PowerPlaces.EndAsync"/> logs a failure.
    /// </summary>
    private async Task EndPlacesAsync(Guid tableId)
    {
        if (_powerPlaces != null)
            await _powerPlaces.EndAsync(tableId);
    }

    /// <summary>
    /// Settles the table's extended actions whose participants' concentrations broke (design/POWERS.md
    /// "Extended actions", stage 8a), as the clock moves. Never fails the clock:
    /// <see cref="Powers.ExtendedActionService.CheckBreaksAsync"/> logs a failure. The pages are told when lines
    /// were logged, so they read the table's extended actions again.
    /// </summary>
    private async Task CheckExtendedActionsAsync(Guid tableId)
    {
        if (_extendedActions == null)
            return;
        var lines = await _extendedActions.CheckBreaksAsync(tableId);
        if (lines.Count == 0)
            return;
        try
        {
            await EnsureConnectedAsync();
            await _publisher.PublishTableUpdateAsync(new TableUpdateMessage
            {
                TableId = tableId,
                UpdateType = Powers.ExtendedActions.UpdateType,
                Description = "An extended action changed"
            });
        }
        catch
        {
            // The clock never fails on the publish, as the doc promises: there's no logger here to warn
            // with, so the failure is swallowed - the pages read the table's extended actions again on the
            // next update they do receive
        }
    }

    private async Task PublishTimeSkipAsync(Guid tableId, TimeSkip skip, string source)
    {
        await EnsureConnectedAsync();
        await _publisher.PublishTimeSkipAsync(new TimeSkipMessage
        {
            SkipUnit = skip.Unit,
            Count = skip.Count,
            CampaignId = tableId.ToString(),
            SourceId = source
        });
    }

    // Headless callers have no page that connected the publisher
    private async Task EnsureConnectedAsync()
    {
        if (!_publisher.IsConnected)
            await _publisher.ConnectAsync();
    }

    private static string DescribeSeconds(int seconds, TimeSkip? skip) =>
        skip is { } s && s.Seconds == seconds ? s.Description : $"{seconds} seconds";

    #endregion

    private static TableTimeResult NotActive(TableEdit table, string action) => new()
    {
        Table = table,
        Error = $"Can't {action}: the table is {table.StatusDisplay.ToLowerInvariant()}, not active."
    };

    private string Log(Guid tableId, string message, string source, ActivityCategory category, bool gmOnly = false)
    {
        _activityLog.Publish(new ActivityLogMessage
        {
            TableId = tableId,
            Message = message,
            Source = source,
            Category = category,
            GmOnly = gmOnly
        });
        return message;
    }

    // Who died, passed out or came to, a light that burned out (stage 14), what completed concentrations did (a
    // pre-use skill's roll, a treatment; an NPC's for the GM only), then any errors
    private IEnumerable<string> LogErrors(Guid tableId, TimeAdvancementResult? advancement, string source) =>
        advancement == null ? [] :
        advancement.HealthChanges.Select(c => Log(tableId, c, source, ActivityCategory.Health))
            .Concat(advancement.ItemChanges.Select(c => Log(tableId, c, source, ActivityCategory.Effect)))
            .Concat(advancement.Completions.Select(c => Log(tableId, c.Message, source, c.Category, c.GmOnly)))
            .Concat(advancement.Errors.Select(e => Log(tableId, $"Error: {e}", source, ActivityCategory.General)))
            .ToList();
}
