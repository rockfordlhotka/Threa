namespace Threa.Dal.Dto;

/// <summary>What kind of event a character's chronicle records.</summary>
public enum CharacterEventKind
{
    /// <summary>Born. Shown from the character's Birthdate; not stored as an event.</summary>
    Birth,
    /// <summary>First joined a table (first played).</summary>
    FirstPlayed,
    /// <summary>Died (VIT reached 0).</summary>
    Death,
    /// <summary>Brought back to life.</summary>
    Revival,
    /// <summary>Anything else worth remembering.</summary>
    Other
}

/// <summary>
/// One entry in a character's chronicle: an important event, at a game time.
/// </summary>
public class CharacterEvent
{
    /// <summary>Game time of the event (epoch seconds, like the table clock).</summary>
    public long GameTimeSeconds { get; set; }

    public CharacterEventKind Kind { get; set; }

    /// <summary>What happened, for display ("Joined Heroes for Hire", "Revived by the GM: healing potion").</summary>
    public string Description { get; set; } = "";
}
