using GameMechanics.Messaging;
using Microsoft.AspNetCore.Components;

namespace Threa.Client.Components.Pages.GamePlay;

/// <summary>
/// Solo play (no table): the page keeps its own clock and rounds and processes the character's
/// rounds and time skips itself, then saves through the owner.
/// </summary>
public partial class Play
{
    // Local time management (for no-table characters)
    private long localTimeSeconds = 0;
    private int localCurrentRound = 0;
    private bool localIsInCombat = false;

    /// <summary>
    /// Enters combat mode for local (no-table) play.
    /// </summary>
    private async Task LocalEnterCombat()
    {
        if (table != null) return; // Only for no-table scenarios

        localIsInCombat = true;
        localCurrentRound = 1;
        AddLogEntry("Entered combat mode", ActivityCategory.Combat);
        // A mana gathering under way stops: it's never done in a fight
        if (character != null && GameMechanics.Powers.ManaGathering.StopForCombat(character) is { } stopped)
        {
            AddLogEntry(stopped, ActivityCategory.Effect);
            await SaveCharacterAsync();
        }
        // Item powers that switch themselves on when combat starts (design/POWERS.md "Built (stage 3d)")
        if (character != null && await FireLocalItemTriggersAsync(combatStarting: true))
            await SaveCharacterAsync();
        StateHasChanged();
    }

    /// <summary>
    /// Exits combat mode for local (no-table) play.
    /// </summary>
    private void LocalExitCombat()
    {
        if (table != null) return; // Only for no-table scenarios

        localIsInCombat = false;
        AddLogEntry("Exited combat mode", ActivityCategory.Combat);
        StateHasChanged();
    }

    /// <summary>
    /// Advances rounds for local (no-table) play.
    /// Per TIME_SYSTEM.md: Each round is 3 seconds of game time.
    /// Processes AP recovery, pending damage/healing, effects, and saves the character.
    /// </summary>
    private async Task LocalAdvanceRounds(int count)
    {
        if (table != null || !localIsInCombat || count <= 0 || character == null) return;

        localCurrentRound += count;
        localTimeSeconds += count * GameMechanics.GameRules.SecondsPerRound;

        // The rounds' processing and the save in one unit of work, as the time system runs a batch at a
        // table: a full-round cast completing here schedules its post-commit work - the exchange it starts,
        // the offer, the place's start - on the unit, and it runs once the unit commits, after the save,
        // never before it (that work reads the characters as stored when it starts)
        try { await UnitOfWork.RunAsync(async () =>
        {
            // Process game mechanics for each round (AP recovery, pending pools, effects)
            for (int i = 0; i < count; i++)
            {
                var outcome = character.EndOfRound(effectPortal, Dice);
                foreach (var change in outcome.Describe(character.Name))
                    AddLogEntry(change, ActivityCategory.Health);
                await FireLocalItemTriggersAsync();
                await CompleteLocalConcentrationAsync();
            }

            AddLogEntry($"Advanced {count} round(s) (Round {localCurrentRound})", ActivityCategory.Time);
            await SaveInRoundsUnitAsync();
        }); }
        catch (LocalRoundsNotSavedException) { }
        StateHasChanged();
    }

    /// <summary>
    /// Advances narrative time for local (no-table) play.
    /// Processes AP recovery, healing/damage pools, effect expiration, and saves the character.
    /// </summary>
    private async Task LocalAdvanceTime(int seconds)
    {
        if (table != null || localIsInCombat || seconds <= 0 || character == null) return;

        // As the GM is at a table: told first who would die or pass out (here, the character)
        GameMechanics.Time.TimeSkipPreview? preview = null;
        Exception? checkError = null;
        try
        {
            preview = GameMechanics.Time.TimeSkipPreview.ForCharacter(character, seconds, effectPortal, Dice);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Checking a local time skip failed for character {CharacterId}", character.Id);
            checkError = ex;
        }
        if (!await Threa.Services.TimeSkipConfirmation.AskAsync(DialogService, preview, checkError) || character == null)
            return;

        localTimeSeconds += seconds;

        // The skip in the units a table's skip uses (the largest that divides it, else whole minutes or rounds);
        // under a round there's nothing to process, as at a table
        if (GameMechanics.Time.TableTimeService.GetSkipUnits(seconds) is not { } skip)
            return;
        var (skipUnit, skipCount) = (skip.Unit, skip.Count);

        // The skip's processing and the save in one unit of work, as the time system runs a batch at a
        // table: a full-round cast completing here schedules its post-commit work - the exchange it starts,
        // the offer, the place's start - on the unit, and it runs once the unit commits, after the save,
        // never before it (that work reads the characters as stored when it starts)
        try { await UnitOfWork.RunAsync(async () =>
        {
            // Process game mechanics (AP recovery, VIT/FAT recovery, effect expiration) as the rounds the skip
            // covers, stopping where a concentration completes to carry it out (a pre-use skill's roll), as at a table
            long target = character.CurrentGameTimeSeconds + GameMechanics.CharacterEdit.SkipSeconds(skipUnit, skipCount);
            while (true)
            {
                var advance = character.AdvanceTime(target, effectPortal, Dice);
                foreach (var happened in advance.Events)
                    foreach (var change in happened.Outcome.Describe(character.Name))
                        AddLogEntry(change, ActivityCategory.Health);
                await FireLocalItemTriggersAsync();
                await CompleteLocalConcentrationAsync();
                if (character.IsDead || character.CurrentGameTimeSeconds >= target)
                    break;
            }

            string timeDesc = skip.Description;

            AddLogEntry($"Advanced time by {timeDesc}", ActivityCategory.Time);
            await SaveInRoundsUnitAsync();
        }); }
        catch (LocalRoundsNotSavedException) { }
        StateHasChanged();
    }

    [Inject] private GameMechanics.Combat.CombatService Combat { get; set; } = default!;

    [Inject] private GameMechanics.Items.ItemActivationService ItemActivation { get; set; } = default!;

    /// <summary>
    /// Switches on the character's item powers the last round (or combat starting) set off, as the time system does at a
    /// table (<see cref="GameMechanics.Items.ItemPowers.Due"/>); the caller saves. Whether any was.
    /// </summary>
    private async Task<bool> FireLocalItemTriggersAsync(bool combatStarting = false)
    {
        if (character == null)
            return false;
        var due = GameMechanics.Items.ItemPowers.Due(character, character.LastRoundHealth, combatStarting);
        character.ClearLastRoundHealth();
        foreach (var trigger in due)
            AddLogEntry(await ItemActivation.TriggerAsync(character, trigger), ActivityCategory.Effect);
        return due.Count > 0;
    }

    // What a full-round action does when it completes (a check rolled, an item used or switched on), as at a table
    [Inject] private GameMechanics.Combat.FullRoundActionCompleter FullRoundCompleter { get; set; } = default!;

    // The unit of work the local clock's rounds share with the save: the rounds' processing and the save run
    // inside one unit, as the time system runs a batch at a table, so a completed cast's post-commit work
    // (its exchange, its offer, its place's start) runs once the save commits, never before it
    [Inject] private Threa.Dal.IUnitOfWork UnitOfWork { get; set; } = default!;

    // Saves the character inside the rounds' unit of work. The owner's save reports a failure (it shows the error and
    // returns null) rather than throwing; here a failed save must roll the unit back, so nothing the rounds did - a
    // place drawn, a completed cast's post-commit work (its exchange, offer, place start) - outlives an unsaved caster
    private async Task SaveInRoundsUnitAsync()
    {
        if (character == null)
            return;
        if (await ((Threa.Services.ICharacterOwner)this).SaveCharacterAsync(character) == null)
            throw new LocalRoundsNotSavedException();
    }

    // Thrown inside the rounds' unit of work when the character's save failed (already shown to the player): rolls the
    // unit back, and is caught around it
    private sealed class LocalRoundsNotSavedException : Exception;

    // The injected roller for solo play's rounds (CLAUDE.md: everything that rolls takes it)
    [Inject] private GameMechanics.IDiceRoller Dice { get; set; } = default!;

    /// <summary>
    /// A concentration that completed in solo play: a pre-use skill is rolled now
    /// (<see cref="GameMechanics.Combat.CombatService.CompletePreUseSkill"/>, as the time system does at a table).
    /// A full-round action took effect at the end of the round (a rest's recovery is already in the pool):
    /// one that isn't a sprint or a rest is carried out and logged (<see cref="GameMechanics.Combat.FullRoundActionCompleter"/>:
    /// a check rolled, an item used or switched on). A mana gathering that finished is logged. Solo play carries out no
    /// other deferred action. The page runs a round's processing and the save after it inside one unit of work, so
    /// a cast completing here schedules its post-commit work (its exchange, its offer, its place's start) on
    /// that unit: it runs once the save commits, never before it.
    /// </summary>
    private async Task CompleteLocalConcentrationAsync()
    {
        // An ended concentration's linked effects: in solo play only the character's own (the
        // time system does a table's); the record is carried out here so it doesn't pile up
        if (character != null && GameMechanics.Effects.LinkedEffectCleanup.HasPending(character))
            foreach (var removed in GameMechanics.Effects.LinkedEffectCleanup.Apply(character, []))
                AddLogEntry(removed.Message, ActivityCategory.General);

        if (character?.LastConcentrationResult is not { } done)
            return;
        character.LastConcentrationResult = null;
        if (character.IsDead || !done.Success)
            return;
        if (done.ActionType == GameMechanics.Combat.FullRoundActions.ConcentrationType)
        {
            try
            {
                if (GameMechanics.Combat.FullRoundActionPayload.FromJson(done.Payload) is { } action
                    && await FullRoundCompleter.CompleteAsync(character, action) is { } completion)
                {
                    AddLogEntry(completion.Line, ActivityCategory.Action);
                    // The GM's eyes only at a table; solo play has no players apart from the GM, so the
                    // completion's GM notes (a dispel's "still sustains") are the player's to read too
                    foreach (var note in completion.GmNotes)
                        AddLogEntry(note, ActivityCategory.Action);
                }
            }
            catch (Exception ex)
            {
                // As the time system does at a table: not carried out (its cost is spent), and said so
                Logger.LogWarning(ex, "A completed full-round action failed for character {CharacterId}", character.Id);
                AddLogEntry($"Error: {character.Name}'s completed full-round action wasn't carried out: {Threa.Services.UserErrors.Describe(ex)}",
                    ActivityCategory.General);
            }
            return;
        }
        // A gathering's mana came in as it ran: its line says how much (design/POWERS.md "Built (stage 2b)")
        if (done.ActionType == GameMechanics.Powers.ManaGathering.ConcentrationType)
        {
            AddLogEntry(done.Message, ActivityCategory.Effect);
            return;
        }
        if (done.ActionType != "SkillUse")
            return;
        if (GameMechanics.Effects.Behaviors.SkillUsePayload.FromJson(done.Payload) is { } payload)
            AddLogEntry(Combat.CompletePreUseSkill(character, payload).Message, ActivityCategory.Action);
    }
}
