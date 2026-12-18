using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GameMechanics.Effects;
using Threa.Dal.Dto;

namespace GameMechanics.Powers;

/// <summary>
/// Suppression by tag and by a source cut off (design/POWERS.md decision 12 and 23, "Built (stage 11)"): a
/// condition suppresses a tag (an anti-magic field's <c>magical</c>, a null field's <c>psionic</c>, an EMP's
/// <c>powered</c> - <see cref="EffectState.Suppresses"/>, a stage 7 place or a battle map region trigger whose
/// effect template suppresses it), and an outside source the GM cut off stops whatever draws on it. A suppressed
/// power can't be activated (nothing paid), and its lasting effects pause while suppressed: they stay on the
/// character but do nothing until the suppression lifts (nothing is stored; restoring the source or the
/// cut-off ending un-suppresses them on the next read). A suppressor always suppresses, whether or not it is
/// itself suppressed (default): the suppressed tags are the union over the character's active effects in one
/// pass - no fixed point, no cycles. The set is cached on the character's effect list and read by every
/// <see cref="EffectRecord.IsSuppressed"/> (design/POWERS.md "Built (stage 11)"; review finding 6).
/// </summary>
public static class PowerSuppression
{
    /// <summary>
    /// The tags suppressed on <paramref name="character"/> now: the union of <see cref="EffectState.Suppresses"/>
    /// over its active effects, whether or not those effects are themselves suppressed - a suppressor always
    /// suppresses (default), so two effects that suppress each other's tags both suppress, and both are paused.
    /// One pass, no fixed point: stable whatever else the character has. Read from the character's effect list's
    /// cache, which is invalidated whenever the effects, the clock or the source cut-offs change.
    /// </summary>
    public static IReadOnlySet<string> SuppressedTags(CharacterEdit character) => character.Effects.Suppression.Tags;

    /// <summary>
    /// Whether <paramref name="tags"/> (a power's) are suppressed on <paramref name="character"/> now: any of
    /// them suppressed on the character, or any outside source they drew on cut off for it (the table's cut-off
    /// or the character's own, <see cref="CharacterEdit.IsCutOffFrom"/>). A power with no tags is never
    /// suppressed by tag (only a source cut-off can stop it).
    /// </summary>
    public static bool IsSuppressed(CharacterEdit character, IReadOnlyList<string>? tags, IReadOnlyList<string>? sourceIds)
    {
        if (tags is { Count: > 0 })
        {
            var suppressed = SuppressedTags(character);
            foreach (var tag in tags)
            {
                if (suppressed.Contains(tag))
                    return true;
            }
        }
        if (sourceIds is { Count: > 0 } && sourceIds.Any(character.IsCutOffFrom))
            return true;
        return false;
    }

    /// <summary>
    /// Why <paramref name="power"/> can't be activated by <paramref name="character"/> now (design/POWERS.md
    /// "Built (stage 11)"), or null: it carries a tag suppressed on the character ("Fire bolt is magical, and
    /// magic is suppressed here (Anti-magic field)."), or it draws on an outside source cut off for the
    /// character ("Fire bolt draws on Solara, which is cut off here." at the table's cut-off, "Fire bolt
    /// draws on Solara, which is cut off from this character." for the character's own - as
    /// <see cref="PowerSources.SpendRefusal"/> says it). Nothing of the activation is paid when it refuses.
    /// A power with no tags is never suppressed by tag.
    /// </summary>
    /// <param name="sourceName">The source's display name by its id, where one is known (the sources the
    /// cast already loads; the static rule has no DAL), or null: the character's own carried names are read
    /// (<see cref="CharacterEdit.SourceName"/>) and the source is said by its id only when the character
    /// carries no name for it (the third review's finding 6).</param>
    public static string? Refusal(CharacterEdit character, string powerName, PowerSettings power,
        Func<string, string?>? sourceName = null)
    {
        var suppressed = SuppressedTags(character);
        foreach (var tag in power.Tags ?? [])
        {
            if (!suppressed.Contains(tag))
                continue;
            var by = SuppressorName(character, tag, exceptId: null);
            return $"{powerName} is {tag}, and {Noun(tag)} is suppressed here{(by == null ? "" : $" ({by})")}.";
        }
        foreach (var sourceId in SourceIdsOf(power) ?? [])
        {
            if (character.IsCutOffFrom(sourceId))
                return $"{powerName} draws on {Named(character, sourceId, sourceName)}, which is cut off {CutOffWhere(character, sourceId)}.";
        }
        return null;
    }

    /// <summary>
    /// Whether <paramref name="effect"/> on <paramref name="character"/> is suppressed: the power that put it on
    /// carries a tag another effect suppresses on the character, or drew on an outside source cut off for the
    /// character. An effect is exempt only from its OWN suppression (review finding 3): when deciding whether
    /// effect E is suppressed, the suppressed tags are computed from every active effect except E - an
    /// anti-magic shell (magical, suppressing magic) inside another anti-magic field is suppressed; alone it
    /// isn't. A suppressed effect stays on but does nothing while suppressed: every reader of its numbers
    /// routes through this (<see cref="EffectRecord.IsSuppressed"/>).
    /// </summary>
    public static bool IsEffectSuppressed(CharacterEdit character, EffectRecord effect) =>
        character.Effects.Suppression.SuppressedIds.Contains(effect.Id);

    /// <summary>
    /// Why <paramref name="effect"/> on <paramref name="character"/> is suppressed now, for a screen to say it
    /// ("magic is suppressed here (Anti-magic field)." / "draws on Solara, which is cut off here."; both when
    /// both), or null when it is not suppressed: the tag suppressed by which effect, or the source cut off (by
    /// its display name where one is known, its id otherwise - as <see cref="PowerSources.SpendRefusal"/> says
    /// it, and whether the cut-off is the table's or the character's own). The same reading
    /// <see cref="IsEffectSuppressed"/> makes: a tag the effect itself suppresses is not why it is suppressed
    /// (another effect's suppression of it is).
    /// </summary>
    /// <param name="sourceName">As for <see cref="Refusal"/>.</param>
    public static string? SuppressionReason(CharacterEdit character, EffectRecord effect,
        Func<string, string?>? sourceName = null)
    {
        if (!IsEffectSuppressed(character, effect))
            return null;
        var state = EffectState.Deserialize(effect.BehaviorState);
        var reasons = new List<string>();
        var suppression = character.Effects.Suppression;
        foreach (var tag in state.PowerTags ?? [])
        {
            // The tag is suppressed by an effect other than this one: its own suppression of a tag it carries
            // doesn't suppress it, another effect's does
            if (!suppression.SuppressedByOther(tag, effect.Id))
                continue;
            var by = SuppressorName(character, tag, effect.Id);
            reasons.Add($"{Noun(tag)} is suppressed here{(by == null ? "" : $" ({by})")}");
        }
        foreach (var sourceId in state.PowerSources ?? [])
        {
            if (suppression.CutOffSources.Contains(sourceId))
                reasons.Add($"draws on {Named(character, sourceId, sourceName)}, which is cut off {CutOffWhere(character, sourceId)}");
        }
        return reasons.Count > 0 ? string.Join("; ", reasons) : null;
    }

    /// <summary>
    /// The name lookup for <paramref name="power"/>'s outside sources (the third review's finding 6): null when
    /// the power draws on none or the character carries every name (<see cref="Refusal"/> reads the lookup first,
    /// then the character's own carried names); else a lookup for the ones the character doesn't carry - a source
    /// added to the library since it was fetched - loaded through <paramref name="load"/> (the caller's DAL at
    /// hand; null for one that's gone, and its id stands). The raw id stays the last resort.
    /// </summary>
    public static Task<Func<string, string?>?> MissingSourceNamesAsync(CharacterEdit character, PowerSettings power,
        Func<string, Task<PowerSource?>> load) =>
        MissingSourceNamesAsync(character, SourceIdsOf(power), load);

    /// <summary><see cref="MissingSourceNamesAsync(CharacterEdit, PowerSettings, Func{string, Task{PowerSource?}})"/> over a set of source ids.</summary>
    public static async Task<Func<string, string?>?> MissingSourceNamesAsync(CharacterEdit character,
        IEnumerable<string>? sourceIds, Func<string, Task<PowerSource?>> load)
    {
        if (sourceIds == null)
            return null;
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in sourceIds.Distinct(StringComparer.Ordinal)
                     .Where(id => string.IsNullOrEmpty(character.SourceName(id))))
            if (await load(id) is { } source && !string.IsNullOrEmpty(source.Name))
                names[id] = source.Name;
        return names.Count == 0 ? null : id => names.GetValueOrDefault(id);
    }

    /// <summary>
    /// The outside sources a power's costs draw on (their ids, from the <c>source:&lt;id&gt;</c> costs), or null
    /// for none: what an effect a power puts on records (<see cref="EffectState.PowerSources"/>), and what a
    /// cut-off pauses.
    /// </summary>
    public static IReadOnlyList<string>? SourceIdsOf(PowerSettings power)
    {
        var ids = (power.PoolCosts ?? [])
            .Select(c => PowerPools.SourceOf(c.Pool))
            .Where(id => !string.IsNullOrEmpty(id))
            .Select(id => id!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return ids.Count > 0 ? ids : null;
    }

    /// <summary>
    /// Whether an outside source is cut off for a character now, over what a read carries rather than the
    /// character itself (design/POWERS.md "Built (stage 11)"): the table's source states (on the table's clock,
    /// moved onto the character's the way <see cref="CharacterEdit"/> loads them) and the character's own
    /// cut-offs. What <see cref="CharacterEdit.IsCutOffFrom"/> reads, for a stored character read outside one
    /// (the battle map's tokens, review finding 3).
    /// </summary>
    public static Func<string, bool> CutOffFor(GameTable? table, long characterNow,
        IReadOnlyDictionary<string, List<SourceOutage>>? characterOutages)
    {
        var states = table == null
            ? null
            : table.Sources.ToDictionary(entry => entry.Key, entry => PowerSources.Shifted(entry.Value,
                characterNow - CharacterChronicle.TableTime(table)), StringComparer.Ordinal);
        return sourceId =>
        {
            if (states != null && states.TryGetValue(sourceId, out var state)
                && state.Outages.At(characterNow) != null)
                return true;
            return characterOutages != null && characterOutages.GetValueOrDefault(sourceId).At(characterNow) != null;
        };
    }

    /// <summary>
    /// One effect's row for the suppression rule: its id, whether it is active, the game time it expires at
    /// (null: never) and its state. What the rule is computed over in one place for every reader (review
    /// finding 3): the character's effect list (<see cref="EffectList"/>) and the stored rows the light and
    /// sight DTO overloads read (<see cref="EffectLights.On"/>, <see cref="EffectVision.On"/>), so the sheet
    /// and the battle map suppress the same way.
    /// </summary>
    public readonly record struct SuppressionRow(Guid Id, bool IsActive, long? ExpiresAtEpochSeconds, EffectState State);

    /// <summary>
    /// The suppression rule itself (design/POWERS.md "Built (stage 11)"), in one place: over the character's
    /// active effects that have not expired by its clock (an expired effect suppresses nothing and is not
    /// suppressed itself, review finding 5, as <see cref="EffectLights.On"/> reads them), the suppressed tags
    /// are the union of their <c>Suppresses</c> - a suppressor always suppresses, whether or not it is itself
    /// suppressed: one pass, no fixed point, no cycles - and an effect is suppressed when another effect
    /// suppresses one of the tags it carries (exempt only from its OWN) or it draws on an outside source cut
    /// off for the character (<paramref name="isSourceCutOff"/>: the table's cut-off or the character's own).
    /// </summary>
    internal static SuppressionState Compute(IReadOnlyList<SuppressionRow> rows, long now, Func<string, bool> isSourceCutOff)
    {
        var active = rows.Where(r => r.IsActive && !(r.ExpiresAtEpochSeconds is { } expires && expires <= now)).ToList();
        // The ids of the active effects suppressing each tag
        var suppressors = new Dictionary<string, HashSet<Guid>>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in active)
            foreach (var tag in row.State.Suppresses ?? [])
            {
                if (!suppressors.TryGetValue(tag, out var ids))
                    suppressors[tag] = ids = [];
                ids.Add(row.Id);
            }
        // The outside sources the effects draw on that are cut off for the character (its table's or its own)
        var cutOff = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in active)
            foreach (var sourceId in row.State.PowerSources ?? [])
                if (!cutOff.Contains(sourceId) && isSourceCutOff(sourceId))
                    cutOff.Add(sourceId);
        var suppressedIds = new HashSet<Guid>();
        foreach (var row in active)
        {
            var byTag = (row.State.PowerTags ?? []).Any(t =>
                suppressors.TryGetValue(t, out var ids) && ids.Any(id => id != row.Id));
            var bySource = (row.State.PowerSources ?? []).Any(cutOff.Contains);
            if (byTag || bySource)
                suppressedIds.Add(row.Id);
        }
        return new SuppressionState(suppressors, cutOff, suppressedIds);
    }

    // The source's display name where one is known, the id only as a last resort (the third review's finding 6):
    // first what the caller passes (the sources the cast already loads, review finding 4), then what the character
    // carries (the library's names loaded with it, CharacterEdit.SourceName), then the id - the static rule has no DAL
    private static string Named(CharacterEdit character, string sourceId, Func<string, string?>? sourceName) =>
        sourceName?.Invoke(sourceId) is { Length: > 0 } name ? name
        : character.SourceName(sourceId) is { Length: > 0 } carried ? carried
        : sourceId;

    // Whether the cut-off is the table's ("here") or the character's own ("from this character"), as
    // PowerSources.SpendRefusal says it: the table's outage under way first, then the character's own
    private static string CutOffWhere(CharacterEdit character, string sourceId) =>
        character.TableSource(sourceId)?.Outages.At(character.CurrentGameTimeSeconds) != null
            ? "here"
            : "from this character";

    // The name of an active effect that suppresses the tag and isn't the effect being read (a suppressor always
    // suppresses, whether or not it is itself suppressed), for the refusal's "(Anti-magic field)", or null when
    // none is found. A power's refusal passes no effect to exclude.
    private static string? SuppressorName(CharacterEdit character, string tag, Guid? exceptId)
    {
        foreach (var id in character.Effects.Suppression.SuppressorsOf(tag))
        {
            if (exceptId is Guid except && id == except)
                continue;
            if (character.Effects.FirstOrDefault(e => e.Id == id) is { } effect)
                return effect.Name;
        }
        return null;
    }

    // The tag in words after "is suppressed here" ("magic", "psionic power", ...)
    private static string Noun(string tag) => tag.ToLowerInvariant() switch
    {
        PowerTags.Magical => "magic",
        PowerTags.Psionic => "psionic power",
        PowerTags.Divine => "divine power",
        PowerTags.Powered => "powered technology",
        _ => tag
    };
}
