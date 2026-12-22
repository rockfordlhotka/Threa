using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Items;
using GameMechanics.Effects;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Messaging;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Time;

/// <summary>
/// Result from processing time advancement for all characters at a table.
/// </summary>
public class TimeAdvancementResult
{
    /// <summary>
    /// The table ID that was processed.
    /// </summary>
    public Guid TableId { get; init; }

    /// <summary>
    /// The type of time event processed.
    /// </summary>
    public TimeEventType EventType { get; init; }

    /// <summary>
    /// Number of units advanced.
    /// </summary>
    public int Count { get; init; }

    /// <summary>
    /// IDs of characters that were successfully updated.
    /// </summary>
    public List<int> UpdatedCharacterIds { get; init; } = new();

    /// <summary>
    /// IDs of characters that failed to update.
    /// </summary>
    public List<int> FailedCharacterIds { get; init; } = new();

    /// <summary>
    /// Error messages for failed updates.
    /// </summary>
    public List<string> Errors { get; init; } = new();

    /// <summary>
    /// Summary messages for display.
    /// </summary>
    public List<string> Messages { get; init; } = new();

    /// <summary>
    /// Characters who died, passed out or came to (one line each, for the activity log).
    /// </summary>
    public List<string> HealthChanges { get; init; } = new();

    /// <summary>What happened to items as time passed, for the table's log: a light that burned out (stage 14, "Alia's Torch burned out").</summary>
    public List<string> ItemChanges { get; init; } = new();

    /// <summary>
    /// What concentrations that completed did, for the table's log: a pre-use skill's roll
    /// (<see cref="CombatService.CompletePreUseSkill"/>), a treatment's healing. One about a hidden NPC is for the GM only (<see cref="ActivityLogVisibility"/>), and so is an error.
    /// </summary>
    public List<ConcentrationLogLine> Completions { get; init; } = new();

    /// <summary>
    /// Whether items recharging from a limited outside source drew it down (design/POWERS.md "Built (stage 2d)"): the
    /// table's source state changed, so a table loaded before the advance is stale.
    /// </summary>
    public bool SourcesChanged { get; set; }

    /// <summary>
    /// Whether all characters were successfully updated.
    /// </summary>
    public bool Success => FailedCharacterIds.Count == 0;
}

/// <summary>A line for the table's activity log from a completed concentration.</summary>
/// <param name="Message">What happened ("Alia's Lockpick, concentration complete: ...").</param>
/// <param name="Category">Its log category.</param>
/// <param name="GmOnly">Only the GM sees it (about a hidden NPC, <see cref="ActivityLogVisibility"/>; an error).</param>
public sealed record ConcentrationLogLine(string Message, ActivityCategory Category, bool GmOnly);

/// <summary>
/// Service for processing time advancement on all characters at a table.
/// This is the authoritative source for time-based game mechanics processing.
/// 
/// When the GM advances time, this service:
/// 1. Loads all characters attached to the table
/// 2. Processes the appropriate time effects on each character
/// 3. Saves the updated characters
/// 4. Publishes a notification so player clients can refresh their displays
/// 
/// This ensures consistent game state even for disconnected players.
/// </summary>
public class TimeAdvancementService
{
    private readonly ITableDal _tableDal;
    private readonly IDataPortal<CharacterEdit> _characterPortal;
    private readonly IChildDataPortal<EffectRecord> _effectPortal;
    private readonly ITimeEventPublisher _timeEventPublisher;
    private readonly ICharacterItemDal _itemDal;
    private readonly IItemTemplateDal _templateDal;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IDiceRoller _dice;
    private readonly CombatService _combat;
    private readonly FullRoundActionCompleter _fullRound;
    private readonly ItemActivationService _activation;

    public TimeAdvancementService(
        ITableDal tableDal,
        IDataPortal<CharacterEdit> characterPortal,
        IChildDataPortal<EffectRecord> effectPortal,
        ITimeEventPublisher timeEventPublisher,
        ICharacterItemDal itemDal,
        IItemTemplateDal templateDal,
        IUnitOfWork unitOfWork,
        IDiceRoller dice,
        CombatService combat,
        FullRoundActionCompleter fullRound,
        ItemActivationService activation)
    {
        _fullRound = fullRound;
        _activation = activation;
        _unitOfWork = unitOfWork;
        _dice = dice;
        _combat = combat;
        _tableDal = tableDal;
        _characterPortal = characterPortal;
        _effectPortal = effectPortal;
        _timeEventPublisher = timeEventPublisher;
        _itemDal = itemDal;
        _templateDal = templateDal;
    }

    /// <summary>
    /// Advances time by the specified number of rounds for all characters at a table.
    /// Processes end-of-round effects (AP recovery, pending pool flow, effect duration).
    /// </summary>
    /// <param name="tableId">The table ID.</param>
    /// <param name="roundCount">Number of rounds to advance (default 1).</param>
    /// <param name="currentTableTimeSeconds">Current game time in seconds from the table.</param>
    /// <returns>Result containing updated character IDs and any errors.</returns>
    public async Task<TimeAdvancementResult> AdvanceRoundsAsync(
        Guid tableId, 
        int roundCount = 1,
        long currentTableTimeSeconds = 0)
    {
        var result = new TimeAdvancementResult
        {
            TableId = tableId,
            EventType = TimeEventType.EndOfRound,
            Count = roundCount
        };

        try
        {
            // Load, process and save in one transaction: nobody else's save can land between
            // this load and save (so it can't be refused as stale or be overwritten), and the
            // characters are saved all or nothing
            await RunBatchAsync(result, async () =>
            {
                // Load all characters at the table
                var tableCharacters = await _tableDal.GetTableCharactersAsync(tableId);

                // Pre-load all characters so we can access them for linked effect removal
                var loadedCharacters = new Dictionary<int, CharacterEdit>();
                foreach (var tc in tableCharacters)
                {
                    try
                    {
                        var character = await _characterPortal.FetchAsync(tc.CharacterId);
                        loadedCharacters[tc.CharacterId] = character;
                    }
                    catch (Exception ex)
                    {
                        result.FailedCharacterIds.Add(tc.CharacterId);
                        result.Errors.Add($"Character {tc.CharacterId} load failed: {ex.Message}");
                    }
                }

                await ProcessThenSaveAsync(loadedCharacters, result, async character =>
                {
                    SyncGameTime(character, currentTableTimeSeconds);

                    // Process end-of-round for each round
                    for (int i = 0; i < roundCount; i++)
                    {
                        var outcome = character.EndOfRound(_effectPortal, _dice);
                        result.HealthChanges.AddRange(outcome.Describe(character.Name));
                        await FireItemTriggersAsync(character, result);

                        // Process any concentration result (deferred actions like ammo reload, a pre-use skill's roll)
                        // Pass loadedCharacters so linked effects can be removed from other characters
                        if (character.IsDead)
                            character.LastConcentrationResult = null; // the dead finish nothing (not in a later round either)
                        else if (character.LastConcentrationResult != null)
                        {
                            var concentrationMessage = await ProcessConcentrationResultAsync(character, loadedCharacters, currentTableTimeSeconds, result);
                            if (!string.IsNullOrEmpty(concentrationMessage))
                            {
                                result.Messages.Add(concentrationMessage);
                            }
                        }
                    }
                }, cleanUpLinkedEffects: result.FailedCharacterIds.Count == 0); // everyone at the table loaded
                await DrawSourceRechargeAsync(tableId, loadedCharacters, result);
            });

            result.Messages.Add($"Processed {roundCount} round(s) for {result.UpdatedCharacterIds.Count} character(s)");

            // Notify clients that characters have been updated
            await PublishCharactersUpdatedAsync(tableId, result.UpdatedCharacterIds, TimeEventType.EndOfRound);
        }
        catch (Exception ex)
        {
            result.Errors.Add($"Failed to load table characters: {ex.Message}");
        }

        return result;
    }

    /// <summary>
    /// Advances time by the specified time skip (minutes, hours, days, weeks).
    /// Processes recovery, effect expiration, and other time-based mechanics.
    /// </summary>
    /// <param name="tableId">The table ID.</param>
    /// <param name="skipUnit">The time unit to skip.</param>
    /// <param name="count">Number of units to skip.</param>
    /// <param name="currentTableTimeSeconds">Current game time in seconds from the table.</param>
    /// <returns>Result containing updated character IDs and any errors.</returns>
    public async Task<TimeAdvancementResult> ProcessTimeSkipAsync(
        Guid tableId,
        TimeEventType skipUnit,
        int count = 1,
        long currentTableTimeSeconds = 0)
    {
        var result = new TimeAdvancementResult
        {
            TableId = tableId,
            EventType = skipUnit,
            Count = count
        };

        try
        {
            // Load, process and save in one transaction: nobody else's save can land between
            // this load and save (so it can't be refused as stale or be overwritten), and the
            // characters are saved all or nothing
            await RunBatchAsync(result, async () =>
            {
                // Load all characters at the table
                var tableCharacters = await _tableDal.GetTableCharactersAsync(tableId);

                // Pre-load all characters so we can access them for linked effect removal
                var loadedCharacters = new Dictionary<int, CharacterEdit>();
                foreach (var tc in tableCharacters)
                {
                    try
                    {
                        var character = await _characterPortal.FetchAsync(tc.CharacterId);
                        loadedCharacters[tc.CharacterId] = character;
                    }
                    catch (Exception ex)
                    {
                        result.FailedCharacterIds.Add(tc.CharacterId);
                        result.Errors.Add($"Character {tc.CharacterId} load failed: {ex.Message}");
                    }
                }

                await ProcessThenSaveAsync(loadedCharacters, result, async character =>
                {
                    SyncGameTime(character, currentTableTimeSeconds);

                    // The skip as the rounds it covers (design/TIME_SYSTEM.md "Time Skips Are
                    // Simulated Rounds"): a concentration that completes on the way has its
                    // deferred action carried out then, as at the end of a round
                    long target = character.CurrentGameTimeSeconds + CharacterEdit.SkipSeconds(skipUnit, count);
                    while (true)
                    {
                        var advance = character.AdvanceTime(target, _effectPortal, _dice);
                        foreach (var happened in advance.Events)
                            result.HealthChanges.AddRange(happened.Outcome.Describe(character.Name));
                        await FireItemTriggersAsync(character, result);

                        // Pass loadedCharacters so linked effects can be removed from other characters
                        if (!character.IsDead && character.LastConcentrationResult != null) // the dead finish nothing
                        {
                            // The table's time (from before the skip): it only brings a patient's clock up to the table's
                            var concentrationMessage = await ProcessConcentrationResultAsync(character, loadedCharacters, currentTableTimeSeconds, result);
                            if (!string.IsNullOrEmpty(concentrationMessage))
                                result.Messages.Add(concentrationMessage);
                        }
                        if (character.IsDead || character.CurrentGameTimeSeconds >= target)
                            break;
                    }
                }, cleanUpLinkedEffects: result.FailedCharacterIds.Count == 0); // everyone at the table loaded
                await DrawSourceRechargeAsync(tableId, loadedCharacters, result);
            });

            var timeDescription = GetTimeDescription(skipUnit, count);
            result.Messages.Add($"Processed {timeDescription} for {result.UpdatedCharacterIds.Count} character(s)");

            // Notify clients that characters have been updated
            await PublishCharactersUpdatedAsync(tableId, result.UpdatedCharacterIds, skipUnit);
        }
        catch (Exception ex)
        {
            result.Errors.Add($"Failed to load table characters: {ex.Message}");
        }

        return result;
    }

    /// <summary>
    /// What skipping <paramref name="seconds"/> would do to the characters at the table: the skip
    /// run on freshly loaded copies, exactly as <see cref="ProcessTimeSkipAsync"/> would run it, and
    /// never saved (deferred actions of concentrations that would complete aren't carried out).
    /// Lists who would die or pass out, and when (Rocky 2026-12-06).
    /// </summary>
    /// <param name="tableTimeBefore">The table's time now (characters' clocks are brought up to it first).</param>
    public async Task<TimeSkipPreview> PreviewTimeSkipAsync(Guid tableId, long seconds, long tableTimeBefore)
    {
        if (seconds < GameRules.SecondsPerRound)
            return TimeSkipPreview.None;

        var warnings = new List<(long At, TimeSkipWarning Warning)>();
        var notChecked = new List<string>();
        foreach (var tc in await _tableDal.GetTableCharactersAsync(tableId))
        {
            CharacterEdit character;
            try
            {
                character = await _characterPortal.FetchAsync(tc.CharacterId);
            }
            catch (Exception)
            {
                notChecked.Add($"character {tc.CharacterId}");
                continue;
            }
            if (character.IsDead)
                continue;

            SyncGameTime(character, tableTimeBefore);
            long start = character.CurrentGameTimeSeconds;
            var advance = character.AdvanceTime(start + seconds, _effectPortal, _dice, stopForConcentration: false);
            foreach (var warning in TimeSkipPreviewBuilder.For(character.Id, character.Name, advance, start))
                warnings.Add((warning.AfterSeconds, warning));
        }

        return new TimeSkipPreview
        {
            Warnings = warnings.OrderBy(w => w.At).Select(w => w.Warning).ToList(),
            NotChecked = notChecked
        };
    }

    /// <summary>
    /// When combat starts or ends without another round passing: gives back AP locked by resting,
    /// refills AP to Max and starts the action count and spent AP over (Rocky 2026-12-22: combat's
    /// start and end refill every character at the table to Max AP, <see cref="ActionPoints.RefillToMax"/>;
    /// a character holding more keeps the surplus; no FAT recovery: no time passes), for each character
    /// at the table that has any round state or AP to refill. One transaction, like the other batches.
    /// When <paramref name="combatStarting"/>, a mana gathering under way stops too (never done in a
    /// fight, <see cref="Powers.ManaGathering.StopForCombat"/>), its line in
    /// <see cref="TimeAdvancementResult.Completions"/>.
    /// </summary>
    public async Task<TimeAdvancementResult> ClearRoundStateAsync(Guid tableId, bool combatStarting = false)
    {
        var result = new TimeAdvancementResult { TableId = tableId, EventType = TimeEventType.EndOfRound, Count = 0 };
        try
        {
            await RunBatchAsync(result, async () =>
            {
                var loadedCharacters = new Dictionary<int, CharacterEdit>();
                foreach (var tc in await _tableDal.GetTableCharactersAsync(tableId))
                {
                    var character = await _characterPortal.FetchAsync(tc.CharacterId);
                    var ap = character.ActionPoints;
                    if (ap.ActionsTakenThisRound > 0 || ap.Spent > 0 || ap.Locked > 0
                        || ap.Available + ap.Locked < ap.Max // the refill raises what it holds
                        || (combatStarting && Powers.ManaGathering.IsGathering(character))
                        || (combatStarting && ItemPowers.Due(character, null, combatStarting: true).Count > 0))
                        loadedCharacters[tc.CharacterId] = character;
                }
                await ProcessThenSaveAsync(loadedCharacters, result, character =>
                {
                    character.ActionPoints.ClearRoundState();
                    character.ActionPoints.RefillToMax(); // combat's start and end refill AP to Max (Rocky 2026-12-22)
                    if (combatStarting && Powers.ManaGathering.StopForCombat(character) is { } stopped)
                        result.Completions.Add(new ConcentrationLogLine(stopped, ActivityCategory.Effect,
                            GmOnly: ActivityLogVisibility.GmOnly(character)));
                    return combatStarting ? FireItemTriggersAsync(character, result, combatStarting: true) : Task.CompletedTask;
                });
            });
            if (result.UpdatedCharacterIds.Count > 0)
                await PublishCharactersUpdatedAsync(tableId, result.UpdatedCharacterIds, TimeEventType.EndOfRound);
        }
        catch (Exception ex)
        {
            result.Errors.Add($"Failed to reset the round's AP: {ex.Message}");
        }
        return result;
    }

    /// <summary>
    /// Switches on the character's item powers that the last round (or combat starting) set off (design/POWERS.md "Built
    /// (stage 3d)", <see cref="ItemPowers.Due"/>), each logged at the table (GM-only for an NPC players can't see).
    /// </summary>
    private async Task FireItemTriggersAsync(CharacterEdit character, TimeAdvancementResult result, bool combatStarting = false)
    {
        var due = ItemPowers.Due(character, character.LastRoundHealth, combatStarting);
        // A switch-on settles its item's recharge from a source and may pay from one: the table is re-read after
        if (due.Any(d => d.Template.Pools.Any(p => !string.IsNullOrEmpty(p.RechargeSource))
                         || ItemPowers.Spends(d.Effect).Keys.Any(p => Powers.PowerPools.SourceOf(p) != null)))
            result.SourcesChanged = true;
        character.ClearLastRoundHealth();
        foreach (var trigger in due)
        {
            var line = await _activation.TriggerAsync(character, trigger);
            // A trigger that can't fire round after round (an empty battery under a poison) is logged once per batch
            if (result.Messages.Contains(line))
                continue;
            result.Completions.Add(new ConcentrationLogLine(line, ActivityCategory.Effect, GmOnly: ActivityLogVisibility.GmOnly(character)));
            result.Messages.Add(line);
        }
    }

    /// <summary>
    /// Processes every loaded character, then saves them all. Saving only after everyone is
    /// processed matters: one character's processing can change another (linked effects ending
    /// with the caster's concentration, medical healing on a patient), and that change has to be
    /// in the other character's save.
    /// </summary>
    /// <remarks>
    /// If any character's processing fails, nothing is saved and the error names the character:
    /// saving the others could keep half of a change between two characters (a patient saved
    /// with the healing while the healer, unsaved, still has the treatment that heals again).
    /// </remarks>
    private async Task ProcessThenSaveAsync(Dictionary<int, CharacterEdit> loadedCharacters,
        TimeAdvancementResult result, Func<CharacterEdit, Task> process, bool cleanUpLinkedEffects = false)
    {
        var failed = new List<int>();
        // Logged only once everything is saved (a rolled-back batch burned nothing out)
        var itemChanges = new List<string>();
        foreach (var (id, character) in loadedCharacters)
        {
            try
            {
                // Stage 14: a light item whose fuel runs out on the way goes out (the character's
                // save uses a torch up, ItemFuel); the GM's log says so
                var burning = Burning(character);
                await process(character);
                foreach (var (effectId, expires, what) in burning)
                {
                    if (expires <= character.CurrentGameTimeSeconds && !character.Effects.Any(e => e.Id == effectId))
                        itemChanges.Add($"{character.Name}'s {what}");
                }
            }
            catch (Exception ex)
            {
                failed.Add(id);
                result.Errors.Add($"Character {id}: {ex.Message}");
            }
        }
        if (failed.Count > 0)
        {
            result.FailedCharacterIds.AddRange(loadedCharacters.Keys.Where(id => !result.FailedCharacterIds.Contains(id)));
            result.Errors.Add("Nothing was saved: fix or remove the character(s) above and advance again.");
            throw new BatchRolledBackException(); // undoes any writes the processing made (items it used up)
        }

        // Sustained concentrations that ended, in this processing or since the last advance (broken
        // in combat, dropped, removed: the caster saved the record), take their linked effects off
        // their targets. After every character is processed, so the order doesn't matter; the dead
        // too (it isn't an action they finish). Only with every character at the table loaded
        // (cleanUpLinkedEffects): with a partial set, a target left out would keep its effect for good
        foreach (var caster in loadedCharacters.Values.Where(c => cleanUpLinkedEffects && LinkedEffectCleanup.HasPending(c)).ToList())
        {
            foreach (var removed in LinkedEffectCleanup.Apply(caster, loadedCharacters.Values))
            {
                result.Completions.Add(new ConcentrationLogLine(removed.Message, ActivityCategory.General,
                    GmOnly: ActivityLogVisibility.GmOnly([.. removed.Characters])));
                result.Messages.Add(removed.Message);
            }
        }

        foreach (var id in loadedCharacters.Keys.ToList())
        {
            try
            {
                // Kept as saved (clone on save): what runs after in the batch reads the saved character
                loadedCharacters[id] = await _characterPortal.UpdateAsync(loadedCharacters[id]);
                result.UpdatedCharacterIds.Add(id);
            }
            catch (Exception ex)
            {
                // The batch's transaction rolls back: the characters saved so far aren't either
                result.UpdatedCharacterIds.Clear();
                result.FailedCharacterIds.AddRange(loadedCharacters.Keys.Where(k => !result.FailedCharacterIds.Contains(k)));
                result.Errors.Add($"Character {id} save failed: {ex.Message}");
                result.Errors.Add("Nothing was saved: advance again.");
                throw new BatchRolledBackException();
            }
        }
        result.ItemChanges.AddRange(itemChanges);
    }

    /// <summary>
    /// After the characters are processed and saved, in the batch's unit of work: the items at the table recharging from
    /// one of its limited outside sources draw what they gained from it (<see cref="ItemSourceRecharge.Settle"/>), their
    /// levels and the sources' amounts stored in place. A source that ran too low is logged for the GM, one line per source.
    /// Nothing is loaded when the table has no limited source. <see cref="TimeAdvancementResult.SourcesChanged"/> is set when
    /// this draw stored anything (a trigger or an item power completing in the batch sets it too). Working it
    /// out can't fail the advance: a failure there is reported for the GM and nothing is drawn (it is owed again at the next
    /// advance); a failure storing it rolls the batch back, as a character's save does.
    /// </summary>
    private async Task DrawSourceRechargeAsync(Guid tableId, Dictionary<int, CharacterEdit> loadedCharacters,
        TimeAdvancementResult result)
    {
        ItemSourceRecharge.Settlement settlement;
        try
        {
            var table = await _tableDal.GetTableAsync(tableId);
            if (table.Sources is not { Count: > 0 } sources || !sources.Values.Any(s => s.Max != null) || loadedCharacters.Count == 0)
                return;
            var holders = new List<(CharacterEdit, IEnumerable<CharacterItem>)>();
            foreach (var (id, character) in loadedCharacters)
                holders.Add((character, await _itemDal.GetCharacterItemsAsync(id)));
            settlement = ItemSourceRecharge.Settle(holders, sources, CharacterChronicle.TableTime(table));
        }
        catch (Exception ex)
        {
            var error = $"Items recharging from the table's limited sources weren't settled: {ex.Message}";
            result.Messages.Add(error);
            result.Completions.Add(new ConcentrationLogLine(error, ActivityCategory.Effect, GmOnly: true));
            return;
        }

        try
        {
            foreach (var draw in settlement.Draws)
                await _itemDal.SetPoolLevelAsync(draw.ItemId, draw.Kind, draw.Level);
            foreach (var (sourceId, state) in settlement.Sources)
                await _tableDal.SetPowerSourceStateAsync(tableId, sourceId, state);
        }
        catch (Exception ex)
        {
            // Half stored would give items recharge the source never lost (or the reverse): the batch rolls back
            result.UpdatedCharacterIds.Clear();
            result.FailedCharacterIds.AddRange(loadedCharacters.Keys.Where(k => !result.FailedCharacterIds.Contains(k)));
            result.Errors.Add($"Storing items' recharge from the table's limited sources failed: {ex.Message}");
            result.Errors.Add("Nothing was saved: advance again.");
            throw new BatchRolledBackException();
        }
        if (!settlement.IsEmpty)
            result.SourcesChanged = true;

        foreach (var group in settlement.Short.GroupBy(d => d.SourceId))
        {
            var name = loadedCharacters.Values.Select(c => c.SourceName(group.Key)).FirstOrDefault(n => n != null) ?? group.Key;
            var items = group.Select(d =>
                $"{loadedCharacters[d.CharacterId].Name}'s {d.ItemName} ({ItemPoolKinds.Describe(d.Kind).ToLowerInvariant()} {d.Drawn} of {d.Owed})");
            var line = $"{name} ran too low to recharge everything drawing on it: {string.Join(", ", items)}.";
            result.Completions.Add(new ConcentrationLogLine(line, ActivityCategory.Effect, GmOnly: true));
            result.Messages.Add(line);
        }
    }

    // The character's lit fuel-burning lights (stage 14), each with when it runs out and what the log
    // says then ("torch burned out")
    private static List<(Guid EffectId, long Expires, string What)> Burning(CharacterEdit character)
    {
        var burning = new List<(Guid, long, string)>();
        var equipped = character.GetEquippedItems() ?? [];
        foreach (var effect in character.Effects)
        {
            // Only the fuel light lit on the item (not an On Use flare from it)
            if (!effect.IsActive || !ItemFuel.IsFuelLight(effect))
                continue;
            var itemId = effect.SourceItemId!.Value;
            var expires = ItemFuel.FuelRunsOut(effect)!.Value;
            if (equipped.FirstOrDefault(e => e.Item.Id == itemId) is not { } held || !ItemFuel.Burns(held.Template))
                continue;
            var name = held.Item.CustomName ?? held.Template.Name;
            burning.Add((effect.Id, expires, ItemFuel.UsedUpWhenBurnedOut(held.Template) ? $"{name} burned out" : $"{name} ran out"));
        }
        return burning;
    }

    /// <summary>
    /// Runs a batch in one unit of work; a save failure (already reported) rolls it back. Whatever rolls the
    /// batch back (a save, or the commit itself failing) undoes what it did, so nothing it would log or publish
    /// is left in <paramref name="result"/>: a completion roll that was rolled back isn't logged (it comes again
    /// at the next advance).
    /// </summary>
    private async Task RunBatchAsync(TimeAdvancementResult result, Func<Task> batch)
    {
        try
        {
            await _unitOfWork.RunAsync(batch);
        }
        catch (BatchRolledBackException)
        {
            // The result already says what failed
            Discard(result);
        }
        catch
        {
            Discard(result);
            throw;
        }
    }

    // The batch rolled back: none of it happened (no death, pass-out or come-to, no completion, no item burned out)
    private static void Discard(TimeAdvancementResult result)
    {
        result.UpdatedCharacterIds.Clear();
        result.Completions.Clear();
        result.ItemChanges.Clear();
        result.HealthChanges.Clear();
        result.Messages.Clear();
        result.SourcesChanged = false; // what drew on a source rolled back too
    }

    private sealed class BatchRolledBackException : Exception;

    /// <summary>Brings a character's clock up to the table's.</summary>
    private static void SyncGameTime(CharacterEdit character, long currentTableTimeSeconds)
    {
        if (currentTableTimeSeconds > 0 &&
            (character.CurrentGameTimeSeconds == 0 || character.CurrentGameTimeSeconds < currentTableTimeSeconds))
        {
            character.CurrentGameTimeSeconds = currentTableTimeSeconds;
        }
        // The table's outside sources it carries are put on its clock as the batch's time runs (the table's clock already
        // reads the batch's end, and was read that way when the character was loaded): its clock and the table's run
        // together from here, this far apart (design/POWERS.md "Built (stage 2d)")
        if (currentTableTimeSeconds > 0)
            character.AlignTableSources(character.CurrentGameTimeSeconds - currentTableTimeSeconds);
    }

    /// <summary>
    /// Publishes a notification that characters have been updated after time processing.
    /// Player clients listen for this to refresh their character state from the database.
    /// </summary>
    private async Task PublishCharactersUpdatedAsync(Guid tableId, List<int> characterIds, TimeEventType eventType)
    {
        if (characterIds.Count == 0) return;

        // Headless callers have no page that connected the publisher
        if (!_timeEventPublisher.IsConnected)
            await _timeEventPublisher.ConnectAsync();

        await _timeEventPublisher.PublishCharactersUpdatedAsync(new CharactersUpdatedMessage
        {
            TableId = tableId,
            CharacterIds = characterIds,
            EventType = eventType,
            SourceId = "TimeAdvancementService"
        });
    }

    private static string GetTimeDescription(TimeEventType eventType, int count)
    {
        return eventType switch
        {
            TimeEventType.EndOfRound => $"{count} round(s)",
            TimeEventType.EndOfMinute => $"{count} minute(s)",
            TimeEventType.EndOfHour => $"{count} hour(s)",
            TimeEventType.EndOfDay => $"{count} day(s)",
            TimeEventType.EndOfWeek => $"{count} week(s)",
            _ => $"{count} time unit(s)"
        };
    }

    /// <summary>
    /// Processes the LastConcentrationResult from a character after concentration ends.
    /// Handles magazine reload completion, ammo container reload, and linked effect removal.
    /// </summary>
    /// <param name="character">The character whose concentration result is being processed.</param>
    /// <param name="loadedCharacters">All loaded characters at the table, for linked effect removal.</param>
    /// <param name="advancement">Gets the lines for the table's log (<see cref="TimeAdvancementResult.Completions"/>).</param>
    /// <returns>A message describing what happened, or null if nothing to process.</returns>
    private async Task<string?> ProcessConcentrationResultAsync(
        CharacterEdit character,
        Dictionary<int, CharacterEdit> loadedCharacters,
        long currentTableTimeSeconds,
        TimeAdvancementResult advancement)
    {
        var result = character.LastConcentrationResult;
        if (result == null) return null;

        try
        {
            switch (result.ActionType)
            {
                case "MagazineReload":
                    if (result.Success)
                    {
                        await ExecuteMagazineReloadAsync(result.Payload);
                        return result.Message;
                    }
                    break;

                case "AmmoContainerReload":
                    if (result.Success)
                    {
                        await ExecuteAmmoContainerReloadAsync(result.Payload);
                        return result.Message;
                    }
                    break;

                case "AmmoContainerUnload":
                    if (result.Success)
                    {
                        await ExecuteAmmoContainerUnloadAsync(result.Payload);
                        return result.Message;
                    }
                    break;

                case "WeaponUnload":
                    if (result.Success)
                    {
                        await ExecuteWeaponUnloadAsync(result.Payload);
                        return result.Message;
                    }
                    break;

                case "MedicalHealing":
                    if (result.Success)
                    {
                        var patient = await ExecuteMedicalHealingAsync(result.Payload, loadedCharacters, currentTableTimeSeconds);
                        // The GM's only when the healer or the patient is an NPC the players can't see
                        advancement.Completions.Add(new ConcentrationLogLine(result.Message, ActivityCategory.Health,
                            GmOnly: ActivityLogVisibility.GmOnly(character, patient)));
                        return result.Message;
                    }
                    break;

                case "SkillUse":
                    // Pre-use concentration completed: the skill is rolled now, once (the rule is CombatService's)
                    if (result.Success)
                    {
                        // A payload that can't be read is the error path below: the GM is told, nothing is rolled
                        var skillUse = SkillUsePayload.FromJson(result.Payload)
                            ?? throw new InvalidOperationException("its stored roll can't be read");
                        var completion = _combat.CompletePreUseSkill(character, skillUse);
                        advancement.Completions.Add(new ConcentrationLogLine(completion.Message, ActivityCategory.Action,
                            GmOnly: ActivityLogVisibility.GmOnly(character)));
                        return completion.Message;
                    }
                    break;

                case FullRoundActions.ConcentrationType:
                    // A full-round (or N-round) action completed (ConcentrationBehavior did its part: a
                    // rest's FAT recovery). A sprint or a rest says nothing more (it was logged when taken);
                    // another action takes effect now (FullRoundActionCompleter: a check is rolled, an item
                    // used or switched on), in the table's log
                    if (result.Success)
                    {
                        // A payload that can't be read is the error path below: the GM is told
                        var action = FullRoundActionPayload.FromJson(result.Payload)
                            ?? throw new InvalidOperationException("its stored action can't be read");
                        if (action.Kind == FullRoundActionKind.ItemToggle)
                            advancement.SourcesChanged = true; // a switch-on completing settles its item's recharge
                        if (await _fullRound.CompleteAsync(character, action, loadedCharacters) is not { } completion)
                            return null;
                        // A cast's target counts too: the GM's only when either is an NPC the players can't see; a
                        // subtle cast's line names its caster, so it is the GM's only (powers decision 39)
                        var castTarget = action.Cast is { } cast ? loadedCharacters.GetValueOrDefault(cast.TargetId) : null;
                        advancement.Completions.Add(new ConcentrationLogLine(completion.Line, ActivityCategory.Action,
                            GmOnly: action.Cast?.Subtle == true || ActivityLogVisibility.GmOnly(character, castTarget)));
                        // The GM's eyes only (the third review's finding 2): the completion's GM notes (a dispel's
                        // "still sustains"), never the line the players see
                        foreach (var note in completion.GmNotes)
                            advancement.Completions.Add(new ConcentrationLogLine(note, ActivityCategory.Action, GmOnly: true));
                        // What players see of a subtle cast: what landed, without its caster
                        if (action.Cast is { Subtle: true, SeenLine: { } seen })
                            advancement.Completions.Add(new ConcentrationLogLine(seen, ActivityCategory.Effect,
                                GmOnly: ActivityLogVisibility.GmOnly(castTarget)));
                        return completion.Line;
                    }
                    break;

                case Powers.ManaGathering.ConcentrationType:
                    // A gathering ended on its own; its mana came in as it ran (design/POWERS.md "Built (stage 2b)")
                    if (result.Success)
                    {
                        advancement.Completions.Add(new ConcentrationLogLine(result.Message, ActivityCategory.Effect,
                            GmOnly: ActivityLogVisibility.GmOnly(character)));
                        return result.Message;
                    }
                    break;

                case "SustainedBreak":
                    // A sustained concentration ended: its linked effects are removed with the
                    // caster's pending removals, once every character is processed (ProcessThenSaveAsync)
                    return result.Message;

                case "PostUseSkillEnded":
                case "PostUseSkillInterrupted":
                    // Post-use concentration ended: its linked effects are removed with the pending
                    // removals (ProcessThenSaveAsync), and an interruption's penalty was put on the
                    // character when it was interrupted (ConcentrationBehavior)
                    return result.Message;
            }

            return result.Success ? result.Message : null;
        }
        catch (Exception ex)
        {
            // Not carried out (the action paid at the start is spent): the GM is told in the table's log, and a
            // pre-use skill's result on the character says it wasn't rolled
            var error = $"Error: {character.Name}'s completed concentration ({result.ActionType}) wasn't carried out: {ex.Message}";
            advancement.Completions.Add(new ConcentrationLogLine(error, ActivityCategory.General, GmOnly: true));
            if (result.ActionType == "SkillUse")
            {
                var skillName = SkillUsePayload.FromJson(result.Payload)?.SkillName ?? "skill";
                character.LastConcentrationCheck = $"{character.Name}'s {skillName}, concentration complete: not rolled (an error stopped the roll).";
                character.LastConcentrationCheckAt = character.CurrentGameTimeSeconds;
            }
            return error;
        }
        finally
        {
            // Handled once: the success paths above return early, and with several rounds in
            // one advance a result left set would be applied again every round
            character.LastConcentrationResult = null;
        }
    }

    /// <summary>
    /// Executes the magazine reload by updating the weapon's ammo state.
    /// </summary>
    private async Task ExecuteMagazineReloadAsync(string? payloadJson)
    {
        if (string.IsNullOrEmpty(payloadJson)) return;

        var payload = MagazineReloadPayload.FromJson(payloadJson);
        if (payload == null) return;

        var ammoSource = await _itemDal.GetItemAsync(payload.MagazineItemId);

        if (payload.IsLooseAmmo)
        {
            // Loose ammo: transfer rounds into weapon, reduce stack
            var weapon = await _itemDal.GetItemAsync(payload.WeaponItemId);
            if (weapon != null)
            {
                var weaponState = WeaponAmmoState.FromJson(weapon.CustomProperties);
                weaponState.LoadedAmmo += payload.RoundsToLoad;
                weaponState.LoadedAmmoType = payload.AmmoType ?? weaponState.LoadedAmmoType;
                weapon.CustomProperties = WeaponAmmoState.MergeIntoCustomProperties(
                    weapon.CustomProperties, weaponState);
                await _itemDal.UpdateItemAsync(weapon);
            }

            if (ammoSource != null)
            {
                ammoSource.StackSize -= payload.RoundsToLoad;
                if (ammoSource.StackSize <= 0)
                    await _itemDal.DeleteItemAsync(payload.MagazineItemId);
                else
                    await _itemDal.UpdateItemAsync(ammoSource);
            }
        }
        else
        {
            // Magazine: link the magazine to the weapon; magazine stays in inventory untouched
            var weapon = await _itemDal.GetItemAsync(payload.WeaponItemId);
            if (weapon != null && ammoSource != null)
            {
                var magazineState = AmmoContainerState.FromJson(ammoSource.CustomProperties);
                var weaponState = WeaponAmmoState.FromJson(weapon.CustomProperties);
                weaponState.LoadedMagazineId = payload.MagazineItemId;
                weaponState.LoadedAmmo = magazineState.LoadedAmmo;
                weaponState.LoadedAmmoType = payload.AmmoType;
                weapon.CustomProperties = WeaponAmmoState.MergeIntoCustomProperties(
                    weapon.CustomProperties, weaponState);
                await _itemDal.UpdateItemAsync(weapon);

                // A magazine swapped in from a bag is in the weapon now, not in the bag
                if (ammoSource.ContainerItemId != null)
                    await _itemDal.MoveToContainerAsync(ammoSource.Id, null);
            }
        }
    }

    /// <summary>
    /// Executes the ammo container reload by updating the container's ammo state and reducing the loose ammo stack.
    /// </summary>
    private async Task ExecuteAmmoContainerReloadAsync(string? payloadJson)
    {
        if (string.IsNullOrEmpty(payloadJson)) return;

        var payload = AmmoContainerReloadPayload.FromJson(payloadJson);
        if (payload == null) return;

        // Update container ammo state
        var container = await _itemDal.GetItemAsync(payload.ContainerId);
        if (container != null)
        {
            var containerState = AmmoContainerState.FromJson(container.CustomProperties);

            // If max capacity not set, try to get from template properties
            if (containerState.MaxCapacity == 0 && container.Template != null)
            {
                var containerProps = AmmoContainerProperties.FromJson(container.Template.CustomProperties);
                if (containerProps != null)
                {
                    containerState.MaxCapacity = containerProps.Capacity;
                }
            }

            containerState.LoadedAmmo += payload.RoundsToLoad;
            if (payload.AmmoType != null)
                containerState.AmmoType = payload.AmmoType;
            container.CustomProperties = AmmoContainerState.MergeIntoCustomProperties(
                container.CustomProperties, containerState);
            await _itemDal.UpdateItemAsync(container);
        }

        // Reduce source ammo stack
        var source = await _itemDal.GetItemAsync(payload.SourceItemId);
        if (source != null)
        {
            source.StackSize -= payload.RoundsToLoad;
            if (source.StackSize <= 0)
                await _itemDal.DeleteItemAsync(payload.SourceItemId);
            else
                await _itemDal.UpdateItemAsync(source);
        }
    }

    /// <summary>
    /// Executes the ammo container unload by reducing the container's ammo
    /// and returning rounds to the character's inventory as loose ammo.
    /// </summary>
    private async Task ExecuteAmmoContainerUnloadAsync(string? payloadJson)
    {
        if (string.IsNullOrEmpty(payloadJson)) return;

        var payload = AmmoContainerUnloadPayload.FromJson(payloadJson);
        if (payload == null) return;

        // Update container ammo state
        var container = await _itemDal.GetItemAsync(payload.ContainerId);
        if (container == null) return;

        var containerState = AmmoContainerState.FromJson(container.CustomProperties);
        var roundsToUnload = Math.Min(payload.RoundsToUnload, containerState.LoadedAmmo);
        if (roundsToUnload <= 0) return;

        // Reduce container ammo
        containerState.LoadedAmmo -= roundsToUnload;
        container.CustomProperties = AmmoContainerState.MergeIntoCustomProperties(
            container.CustomProperties, containerState);
        await _itemDal.UpdateItemAsync(container);

        // Get all character's items to find a matching loose ammo stack
        var characterItems = await _itemDal.GetCharacterItemsAsync(payload.CharacterId);

        // Find existing loose ammo of the same type
        CharacterItem? existingLooseAmmo = null;
        foreach (var item in characterItems)
        {
            // Must not be in a container
            if (item.ContainerItemId != null) continue;

            // Get template to check if it's ammunition of the right type
            var template = await _templateDal.GetTemplateAsync(item.ItemTemplateId);
            if (template?.ItemType != ItemType.Ammunition) continue;

            var ammoProps = AmmunitionProperties.FromJson(template.CustomProperties);
            if (ammoProps == null) continue;
            if (ammoProps.IsContainer) continue; // Not loose ammo

            // Check if same ammo type
            if (string.Equals(ammoProps.AmmoType, payload.AmmoType, StringComparison.OrdinalIgnoreCase))
            {
                existingLooseAmmo = item;
                break;
            }
        }

        if (existingLooseAmmo != null)
        {
            // Add to existing stack
            existingLooseAmmo.StackSize += roundsToUnload;
            await _itemDal.UpdateItemAsync(existingLooseAmmo);
        }
        else
        {
            // Need to create a new loose ammo item - find the template
            var ammoTemplates = await _templateDal.GetTemplatesByTypeAsync(ItemType.Ammunition);
            ItemTemplate? matchingTemplate = null;

            foreach (var template in ammoTemplates)
            {
                var ammoProps = AmmunitionProperties.FromJson(template.CustomProperties);
                if (ammoProps == null) continue;
                if (ammoProps.IsContainer) continue; // Not loose ammo

                if (string.Equals(ammoProps.AmmoType, payload.AmmoType, StringComparison.OrdinalIgnoreCase))
                {
                    matchingTemplate = template;
                    break;
                }
            }

            if (matchingTemplate != null)
            {
                var newAmmo = new CharacterItem
                {
                    Id = Guid.NewGuid(),
                    ItemTemplateId = matchingTemplate.Id,
                    OwnerCharacterId = payload.CharacterId,
                    StackSize = roundsToUnload,
                    CreatedAt = DateTime.UtcNow
                };
                await _itemDal.AddItemAsync(newAmmo);
            }
            // If no matching template found, the rounds are lost - this shouldn't happen
            // if the ammo type is properly set up
        }
    }

    /// <summary>
    /// Executes the weapon unload by reducing the weapon's ammo
    /// and returning rounds to the character's inventory as loose ammo.
    /// </summary>
    private async Task ExecuteWeaponUnloadAsync(string? payloadJson)
    {
        if (string.IsNullOrEmpty(payloadJson)) return;

        var payload = WeaponUnloadPayload.FromJson(payloadJson);
        if (payload == null) return;

        // Update weapon ammo state
        var weapon = await _itemDal.GetItemAsync(payload.WeaponItemId);
        if (weapon == null) return;

        var weaponState = WeaponAmmoState.FromJson(weapon.CustomProperties);
        var roundsToUnload = Math.Min(payload.RoundsToUnload, weaponState.LoadedAmmo);
        if (roundsToUnload <= 0) return;

        // Get ammo type from weapon state if not specified
        var ammoType = payload.AmmoType ?? weaponState.LoadedAmmoType;

        // If the weapon has a linked magazine, unloading just detaches the magazine — it stays in inventory
        if (weaponState.LoadedMagazineId.HasValue)
        {
            weaponState.LoadedAmmo = 0;
            weaponState.LoadedMagazineId = null;
            weaponState.LoadedAmmoType = null;
            weapon.CustomProperties = WeaponAmmoState.MergeIntoCustomProperties(
                weapon.CustomProperties, weaponState);
            await _itemDal.UpdateItemAsync(weapon);
            return;
        }

        // Loose ammo: reduce weapon ammo and return rounds to inventory
        weaponState.LoadedAmmo -= roundsToUnload;
        weapon.CustomProperties = WeaponAmmoState.MergeIntoCustomProperties(
            weapon.CustomProperties, weaponState);
        await _itemDal.UpdateItemAsync(weapon);

        // Get all character's items to find a matching loose ammo stack
        var characterItems = await _itemDal.GetCharacterItemsAsync(payload.CharacterId);

        // Find existing loose ammo of the same type
        CharacterItem? existingLooseAmmo = null;
        foreach (var item in characterItems)
        {
            // Must not be in a container
            if (item.ContainerItemId != null) continue;

            // Get template to check if it's ammunition of the right type
            var template = await _templateDal.GetTemplateAsync(item.ItemTemplateId);
            if (template?.ItemType != ItemType.Ammunition) continue;

            var ammoProps = AmmunitionProperties.FromJson(template.CustomProperties);
            if (ammoProps == null) continue;
            if (ammoProps.IsContainer) continue; // Not loose ammo

            // Check if same ammo type
            if (string.Equals(ammoProps.AmmoType, ammoType, StringComparison.OrdinalIgnoreCase))
            {
                existingLooseAmmo = item;
                break;
            }
        }

        if (existingLooseAmmo != null)
        {
            // Add to existing stack
            existingLooseAmmo.StackSize += roundsToUnload;
            await _itemDal.UpdateItemAsync(existingLooseAmmo);
        }
        else
        {
            // Need to create a new loose ammo item - find the template
            var ammoTemplates = await _templateDal.GetTemplatesByTypeAsync(ItemType.Ammunition);
            ItemTemplate? matchingTemplate = null;

            foreach (var template in ammoTemplates)
            {
                var ammoProps = AmmunitionProperties.FromJson(template.CustomProperties);
                if (ammoProps == null) continue;
                if (ammoProps.IsContainer) continue; // Not loose ammo

                if (string.Equals(ammoProps.AmmoType, ammoType, StringComparison.OrdinalIgnoreCase))
                {
                    matchingTemplate = template;
                    break;
                }
            }

            if (matchingTemplate != null)
            {
                var newAmmo = new CharacterItem
                {
                    Id = Guid.NewGuid(),
                    ItemTemplateId = matchingTemplate.Id,
                    OwnerCharacterId = payload.CharacterId,
                    StackSize = roundsToUnload,
                    CreatedAt = DateTime.UtcNow
                };
                await _itemDal.AddItemAsync(newAmmo);
            }
            // If no matching template found, the rounds are lost - this shouldn't happen
            // if the ammo type is properly set up
        }
    }

    /// <summary>
    /// Executes the medical healing by applying FAT/VIT healing to the target character.
    /// Healing amount is determined by the SV stored in the payload.
    /// Uses the pre-loaded character instance from <paramref name="loadedCharacters"/> when
    /// available so that the outer loop's save (not a separate save here) persists all changes
    /// together — preventing the stale loadedCharacters copy from overwriting the healing.
    /// Falls back to a fresh fetch+save for characters not present at the table.
    /// </summary>
    /// <returns>The patient, or null when there was nothing to heal.</returns>
    private async Task<CharacterEdit?> ExecuteMedicalHealingAsync(
        string? payloadJson,
        Dictionary<int, CharacterEdit> loadedCharacters,
        long currentTableTimeSeconds)
    {
        if (string.IsNullOrEmpty(payloadJson)) return null;

        var payload = MedicalHealingPayload.FromJson(payloadJson);
        if (payload == null) return null;

        // The healing table at the stored SV (HealingTable): nothing to apply on a failed check
        if (HealingTable.Amount(payload.SuccessValue) <= 0)
            return loadedCharacters.GetValueOrDefault(payload.TargetCharacterId);

        // Prefer the already-loaded instance so the outer loop's save persists everything.
        // If the target isn't at this table, fall back to fetching independently.
        bool targetIsLoaded = loadedCharacters.TryGetValue(payload.TargetCharacterId, out var targetCharacter);
        if (!targetIsLoaded || targetCharacter == null)
        {
            targetCharacter = await _characterPortal.FetchAsync(payload.TargetCharacterId);
        }
        if (targetCharacter == null) return null;

        // Ensure the target's game time is current before epoch-based calculations
        if (currentTableTimeSeconds > 0 &&
            (targetCharacter.CurrentGameTimeSeconds == 0 ||
             targetCharacter.CurrentGameTimeSeconds < currentTableTimeSeconds))
        {
            targetCharacter.CurrentGameTimeSeconds = currentTableTimeSeconds;
        }

        // Into the pending FAT and VIT healing, applied at the end of the round
        HealingTable.ApplyPending(targetCharacter, payload.SuccessValue);

        // Medical healing also improves the most severe wound by one severity level
        // and halves its remaining healing time. Minor wounds cannot be improved this
        // way — only time heals them fully.
        WoundBehavior.ImproveWound(targetCharacter, targetCharacter.CurrentGameTimeSeconds);

        // Only save here when the target was not in loadedCharacters (not at this table).
        // When the target IS in loadedCharacters, the outer loop's UpdateAsync call handles saving,
        // which prevents this independent save from being overwritten by the stale loaded instance.
        if (!targetIsLoaded)
        {
            await _characterPortal.UpdateAsync(targetCharacter);
        }
        return targetCharacter;
    }
}
