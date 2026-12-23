using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using Threa.Dal.Dto;

namespace GameMechanics.Combat;

/// <summary>
/// One run of loaded rounds of a single kind. Runs are stored bottom to top;
/// the LAST run is on top and is fired and unloaded first (last in, first out).
/// A <see cref="TemplateId"/> of 0 means an unknown kind (older data).
/// </summary>
public sealed record LoadedRun(
    [property: JsonPropertyName("templateId")] int TemplateId,
    [property: JsonPropertyName("count")] int Count);

/// <summary>
/// The pure rules over a weapon's or magazine's loaded rounds. Loaded rounds are an
/// ordered list of runs, bottom to top (design/RANGED_WEAPONS_SCIFI.md "Mixed Rounds").
/// None of these functions ever change the list passed in.
/// </summary>
public static class LoadedRounds
{
    /// <summary>
    /// Normalizes runs against the stored count: runs adding up to more than the count
    /// drop rounds from the top; less than the count get an unknown run at the BOTTOM.
    /// A count of 0 or less gives an empty list.
    /// </summary>
    public static List<LoadedRun> Normalize(IEnumerable<LoadedRun>? runs, int count)
    {
        if (count <= 0)
            return new List<LoadedRun>();

        var result = Merge(runs ?? Enumerable.Empty<LoadedRun>());
        int total = result.Sum(r => r.Count);

        if (total > count)
        {
            // Drop (total - count) rounds from the top: whole runs from the top down,
            // then part of the run they reach.
            int toDrop = total - count;
            int keepFrom = result.Count;
            while (keepFrom > 0 && toDrop >= result[keepFrom - 1].Count)
            {
                toDrop -= result[keepFrom - 1].Count;
                keepFrom--;
            }

            var trimmed = new List<LoadedRun>();
            for (int i = 0; i < keepFrom; i++)
                trimmed.Add(result[i]);

            if (keepFrom > 0 && toDrop > 0)
            {
                var reached = result[keepFrom - 1];
                trimmed[trimmed.Count - 1] = new LoadedRun(reached.TemplateId, reached.Count - toDrop);
            }

            result = trimmed;
        }
        else if (total < count)
        {
            // An unknown run at the bottom makes up the difference.
            result.Insert(0, new LoadedRun(0, count - total));
        }

        return Merge(result);
    }

    /// <summary>Puts <paramref name="added"/> on top of <paramref name="runs"/>, in its order.</summary>
    public static List<LoadedRun> Add(IEnumerable<LoadedRun> runs, IEnumerable<LoadedRun> added)
    {
        var result = Merge(runs ?? Enumerable.Empty<LoadedRun>());
        result.AddRange(Merge(added ?? Enumerable.Empty<LoadedRun>()));
        return Merge(result);
    }

    /// <summary>The top <paramref name="count"/> rounds, still bottom to top.</summary>
    public static List<LoadedRun> Top(IEnumerable<LoadedRun> runs, int count)
    {
        if (count <= 0)
            return new List<LoadedRun>();

        var result = new List<LoadedRun>();
        int toKeep = count;
        var list = Merge(runs ?? Enumerable.Empty<LoadedRun>());
        for (int i = list.Count - 1; i >= 0 && toKeep > 0; i--)
        {
            int take = Math.Min(list[i].Count, toKeep);
            result.Insert(0, new LoadedRun(list[i].TemplateId, take));
            toKeep -= take;
        }

        return result;
    }

    /// <summary>
    /// The one lookup: the template with <paramref name="templateId"/> when it parses as
    /// ammunition and isn't a container; else the first non-container template of
    /// <paramref name="ammoType"/> (ignoring case); null when <paramref name="ammoType"/>
    /// is empty and the id isn't found.
    /// </summary>
    public static ItemTemplate? Find(IEnumerable<ItemTemplate> ammoTemplates, int templateId, string? ammoType)
    {
        if (templateId != 0)
        {
            var template = ammoTemplates.FirstOrDefault(t => t.Id == templateId);
            var props = template != null ? AmmunitionProperties.FromJson(template.CustomProperties) : null;
            if (template != null && props != null && !props.IsContainer)
                return template;
        }

        if (string.IsNullOrEmpty(ammoType))
            return null;

        return ammoTemplates.FirstOrDefault(t =>
        {
            var props = AmmunitionProperties.FromJson(t.CustomProperties);
            return props != null && !props.IsContainer &&
                   string.Equals(props.AmmoType, ammoType, StringComparison.OrdinalIgnoreCase);
        });
    }

    /// <summary>
    /// Describes the runs top first, e.g. "2 12 gauge slug, 3 Bird shot"; an unknown run or
    /// a name that isn't found reads "3 unmarked". Null when no run has a known name, so
    /// screens show the ammo type as before.
    /// </summary>
    public static string? Describe(IEnumerable<LoadedRun> runs, Func<int, string?> nameOf)
    {
        var list = Merge(runs ?? Enumerable.Empty<LoadedRun>());
        if (list.Count == 0)
            return null;

        var parts = new List<string>();
        bool anyKnown = false;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var name = list[i].TemplateId == 0 ? null : nameOf(list[i].TemplateId);
            if (name != null)
                anyKnown = true;
            parts.Add($"{list[i].Count} {name ?? "unmarked"}");
        }

        return anyKnown ? string.Join(", ", parts) : null;
    }

    /// <summary>Filters out runs with a count of 0 or less and merges neighbouring runs of the same template.</summary>
    private static List<LoadedRun> Merge(IEnumerable<LoadedRun> runs)
    {
        var result = new List<LoadedRun>();
        foreach (var run in runs)
        {
            if (run.Count <= 0)
                continue;

            if (result.Count > 0 && result[result.Count - 1].TemplateId == run.TemplateId)
            {
                var last = result[result.Count - 1];
                result[result.Count - 1] = new LoadedRun(last.TemplateId, last.Count + run.Count);
            }
            else
            {
                result.Add(run);
            }
        }

        return result;
    }
}
