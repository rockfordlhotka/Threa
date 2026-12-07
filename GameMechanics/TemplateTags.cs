using System;
using System.Collections.Generic;
using System.Linq;

namespace GameMechanics;

/// <summary>
/// The tags of an item or NPC template as the GM's editors keep them. They're stored comma-joined in one
/// string (the template's <c>Tags</c>), so a tag can't contain a comma: it would come back as two tags.
/// </summary>
public static class TemplateTags
{
    /// <summary>The tags in the stored string (split on commas, trimmed, no empty ones).</summary>
    public static List<string> Parse(string? tags) =>
        string.IsNullOrWhiteSpace(tags)
            ? new List<string>()
            : tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>The tags as stored: comma-joined, or null when there are none.</summary>
    public static string? Join(IReadOnlyCollection<string> tags) =>
        tags.Count > 0 ? string.Join(",", tags) : null;

    /// <summary>Why the typed tag can't be added, or null when it can (a blank one is simply not added).</summary>
    public static string? Refusal(string? input) =>
        input != null && input.Contains(',') ? "A tag can't contain a comma." : null;

    /// <summary>
    /// Adds the typed tag (trimmed, lower case) unless it's blank, refused (<see cref="Refusal"/>) or already
    /// there (in any case). True if it was added.
    /// </summary>
    public static bool TryAdd(List<string> tags, string? input)
    {
        if (string.IsNullOrWhiteSpace(input) || Refusal(input) != null)
            return false;

        var tag = input.Trim();
        if (tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
            return false;

        tags.Add(tag.ToLowerInvariant());
        return true;
    }
}
