using System.Text.Json;

namespace Threa.Dal.Dto;

/// <summary>
/// An effect that starts on a character when another effect ends by running its course (its
/// duration runs out, or its behavior completes it), not when it is removed early. A copy of what
/// the effect will be, so it can have a next effect of its own (a chain).
/// See design/EFFECTS_SYSTEM.md "When an Effect Ends: the Next Effect".
/// </summary>
public class NextEffect
{
    /// <summary>The type of the effect that starts.</summary>
    public EffectType EffectType { get; set; }

    /// <summary>Its name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Its description.</summary>
    public string? Description { get; set; }

    /// <summary>Its icon, if any.</summary>
    public string? IconName { get; set; }

    /// <summary>How long it lasts, in game seconds, from when the first effect ended (null: until removed).</summary>
    public long? DurationSeconds { get; set; }

    /// <summary>Its behavior state (the modifiers and per-round damage/healing, as its type reads them).</summary>
    public string? BehaviorState { get; set; }

    /// <summary>The effect that starts when this one ends in turn, if any.</summary>
    public NextEffect? Then { get; set; }

    /// <summary>The effects in the chain, this one first.</summary>
    public System.Collections.Generic.IEnumerable<NextEffect> Chain()
    {
        // Bounded, so a malformed chain can't run forever
        var current = this;
        for (int i = 0; current != null && i < MaxChainLength; i++)
        {
            yield return current;
            current = current.Then;
        }
    }

    /// <summary>The longest chain kept or played out.</summary>
    public const int MaxChainLength = 10;

    /// <summary>Serialized as JSON (null for none).</summary>
    public static string? ToJson(NextEffect? next) =>
        next == null ? null : JsonSerializer.Serialize(next);

    /// <summary>From JSON (null or empty: none; unreadable: none).</summary>
    public static NextEffect? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<NextEffect>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
