using System.Linq;
using System.Threading.Tasks;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics;

/// <summary>
/// A character's chronicle: important events in game time, saved with the character
/// (<see cref="Character.Events"/>). Birth isn't stored: it comes from the Birthdate.
/// </summary>
public static class CharacterChronicle
{
    /// <summary>A table's game time now (start time plus the rounds played).</summary>
    public static long TableTime(GameTable table) =>
        table.StartTimeSeconds + table.CurrentRound * (long)GameRules.SecondsPerRound;

    /// <summary>
    /// Records that the character was first played (first joined a table), once: later joins
    /// add nothing. A character whose clock has already run at a table (it played before the
    /// chronicle existed) gets nothing either: their real first game isn't known. Returns
    /// whether it was recorded.
    /// </summary>
    public static bool RecordFirstPlayed(Character character, GameTable table)
    {
        if (character.Events.Any(e => e.Kind == CharacterEventKind.FirstPlayed)
            || character.CurrentGameTimeSeconds > 0)
            return false;
        character.Events.Add(new CharacterEvent
        {
            GameTimeSeconds = TableTime(table),
            Kind = CharacterEventKind.FirstPlayed,
            Description = $"First played, at {table.Name}"
        });
        return true;
    }

    /// <summary>
    /// Loads the stored character and records that it was first played at the table, if it
    /// hasn't been. Run inside the caller's unit of work when it has one.
    /// </summary>
    public static async Task RecordFirstPlayedAsync(ICharacterDal characterDal, int characterId, GameTable table)
    {
        var character = await characterDal.GetCharacterAsync(characterId);
        if (RecordFirstPlayed(character, table))
            await characterDal.SaveCharacterAsync(character);
    }
}

/// <summary>What the end of a round (or a time skip) did to a character.</summary>
/// <param name="Consciousness">The pass-out / come-to check.</param>
/// <param name="Died">Whether the character died (VIT reached 0).</param>
public sealed record RoundOutcome(ConsciousnessResult Consciousness, bool Died)
{
    /// <summary>Nothing happened (or the character was already dead).</summary>
    public static readonly RoundOutcome Unchanged = new(ConsciousnessResult.Unchanged, false);

    /// <summary>Lines for the activity log (deaths, passing out, coming to).</summary>
    public System.Collections.Generic.IEnumerable<string> Describe(string characterName)
    {
        if (Died)
            yield return $"{characterName} dies";
        if (Consciousness.Describe(characterName) is { } change)
            yield return change;
    }
}
