using System.Collections.Generic;
using System.Linq;

namespace GameMechanics.Time;

/// <summary>
/// What a time skip would do to the characters at a table, found by running it on copies that are
/// never saved (Rocky 2026-12-06: warn the GM before a skip that would kill someone or make them
/// pass out; design/TIME_SYSTEM.md "Warning the GM Before a Skip").
/// </summary>
public sealed class TimeSkipPreview
{
    /// <summary>Who would die or pass out, in the order it would happen.</summary>
    public IReadOnlyList<TimeSkipWarning> Warnings { get; init; } = [];

    /// <summary>Characters that couldn't be checked (couldn't be loaded): their names or ids.</summary>
    public IReadOnlyList<string> NotChecked { get; init; } = [];

    /// <summary>Whether the GM should be asked before skipping.</summary>
    public bool ShouldWarn => Warnings.Count > 0 || NotChecked.Count > 0;

    /// <summary>Nothing to warn about (not a skip, or nobody checked).</summary>
    public static readonly TimeSkipPreview None = new();

    /// <summary>
    /// What skipping <paramref name="seconds"/> would do to <paramref name="character"/>, run on a
    /// copy (the character isn't changed). Solo play, where the owner runs the clock.
    /// </summary>
    public static TimeSkipPreview ForCharacter(CharacterEdit character, long seconds,
        Csla.IChildDataPortal<EffectRecord>? effectPortal = null, IDiceRoller? dice = null)
    {
        if (seconds < GameRules.SecondsPerRound || character.IsDead)
            return None;
        var copy = character.Clone();
        long start = copy.CurrentGameTimeSeconds;
        var advance = copy.AdvanceTime(start + seconds, effectPortal, dice, stopForConcentration: false);
        return new TimeSkipPreview
        {
            Warnings = TimeSkipPreviewBuilder.For(character.Id, character.Name, advance, start).ToList()
        };
    }
}

/// <summary>
/// A character who would die (<paramref name="Dies"/>) or pass out
/// <paramref name="AfterSeconds"/> into the skip.
/// </summary>
public sealed record TimeSkipWarning(int CharacterId, string CharacterName, bool Dies, long AfterSeconds)
{
    /// <summary>
    /// "Adalet dies after about 47 minutes"; passing out is "may" (Focus rolls decide it, and the
    /// check rolled them once).
    /// </summary>
    public string Describe() => Dies
        ? $"{CharacterName} dies after {After(AfterSeconds)}"
        : $"{CharacterName} may pass out after {After(AfterSeconds)}";

    /// <summary>A time into the skip in words: rounds under a minute, then minutes, hours and days.</summary>
    public static string After(long seconds)
    {
        if (seconds < GameRules.SecondsPerMinute)
        {
            long rounds = System.Math.Max(1, seconds / GameRules.SecondsPerRound);
            return rounds == 1 ? "1 round" : $"{rounds} rounds";
        }
        long minutes = seconds / GameRules.SecondsPerMinute;
        if (minutes < 60)
            return minutes == 1 ? "about 1 minute" : $"about {minutes} minutes";
        long hours = minutes / 60;
        if (hours < 24)
        {
            long rest = minutes % 60;
            return rest == 0 ? Plural(hours, "hour") : $"about {Plural(hours, "hour")} {Plural(rest, "minute")}";
        }
        long days = hours / 24, restHours = hours % 24;
        return restHours == 0 ? $"about {Plural(days, "day")}" : $"about {Plural(days, "day")} {Plural(restHours, "hour")}";
    }

    private static string Plural(long n, string unit) => n == 1 ? $"1 {unit}" : $"{n} {unit}s";
}

/// <summary>Builds a <see cref="TimeSkipPreview"/> from what the skip did to each character.</summary>
internal static class TimeSkipPreviewBuilder
{
    /// <summary>
    /// The warnings for one character: its death, else its first pass-out (coming to doesn't warn),
    /// timed from <paramref name="skipStart"/>.
    /// </summary>
    public static IEnumerable<TimeSkipWarning> For(int id, string name, TimeAdvance advance, long skipStart)
    {
        var death = advance.Events.FirstOrDefault(e => e.Outcome.Died);
        var passOut = advance.Events.FirstOrDefault(e => e.Outcome.Consciousness.Change == ConsciousnessChange.PassedOut);
        if (passOut != null && (death == null || passOut.GameTimeSeconds < death.GameTimeSeconds))
            yield return new TimeSkipWarning(id, name, Dies: false, passOut.GameTimeSeconds - skipStart);
        if (death != null)
            yield return new TimeSkipWarning(id, name, Dies: true, death.GameTimeSeconds - skipStart);
    }
}
