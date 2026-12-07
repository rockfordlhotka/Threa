using GameMechanics.Messaging;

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
    private void LocalEnterCombat()
    {
        if (table != null) return; // Only for no-table scenarios

        localIsInCombat = true;
        localCurrentRound = 1;
        AddLogEntry("Entered combat mode", ActivityCategory.Combat);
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

        // Process game mechanics for each round (AP recovery, pending pools, effects)
        for (int i = 0; i < count; i++)
        {
            var outcome = character.EndOfRound(effectPortal);
            foreach (var change in outcome.Describe(character.Name))
                AddLogEntry(change, ActivityCategory.Health);
        }

        AddLogEntry($"Advanced {count} round(s) (Round {localCurrentRound})", ActivityCategory.Time);
        await SaveCharacterAsync();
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
            preview = GameMechanics.Time.TimeSkipPreview.ForCharacter(character, seconds, effectPortal);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Checking a local time skip failed for character {CharacterId}", character.Id);
            checkError = ex;
        }
        if (!await Threa.Services.TimeSkipConfirmation.AskAsync(DialogService, preview, checkError) || character == null)
            return;

        localTimeSeconds += seconds;

        // Map seconds to TimeEventType + count for ProcessTimeSkip
        var (skipUnit, skipCount) = seconds switch
        {
            GameMechanics.GameRules.SecondsPerMinute => (GameMechanics.Time.TimeEventType.EndOfMinute, 1),
            GameMechanics.GameRules.SecondsPerTurn => (GameMechanics.Time.TimeEventType.EndOfTurn, 1),
            3600 => (GameMechanics.Time.TimeEventType.EndOfHour, 1),
            86400 => (GameMechanics.Time.TimeEventType.EndOfDay, 1),
            604800 => (GameMechanics.Time.TimeEventType.EndOfWeek, 1),
            _ => (GameMechanics.Time.TimeEventType.EndOfMinute, Math.Max(1, seconds / GameMechanics.GameRules.SecondsPerMinute))
        };

        // Process game mechanics (AP recovery, VIT/FAT recovery, effect expiration)
        var outcome = character.ProcessTimeSkip(skipUnit, skipCount, effectPortal);
        foreach (var change in outcome.Describe(character.Name))
            AddLogEntry(change, ActivityCategory.Health);

        string timeDesc = seconds switch
        {
            GameMechanics.GameRules.SecondsPerMinute => "1 minute",
            GameMechanics.GameRules.SecondsPerTurn => "10 minutes",
            3600 => "1 hour",
            86400 => "1 day",
            604800 => "1 week",
            _ => $"{seconds} seconds"
        };

        AddLogEntry($"Advanced time by {timeDesc}", ActivityCategory.Time);
        await SaveCharacterAsync();
        StateHasChanged();
    }
}
