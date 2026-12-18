using System;
using System.Collections.Generic;
using System.Linq;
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
    /// character ("Fire bolt draws on plane-of-fire, which is cut off."). Nothing of the activation is paid
    /// when it refuses. A power with no tags is never suppressed by tag.
    /// </summary>
    public static string? Refusal(CharacterEdit character, string powerName, PowerSettings power)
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
                return $"{powerName} draws on {sourceId}, which is cut off.";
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
    /// ("magic is suppressed here (Anti-magic field)." / "draws on solara, which is cut off."; both when both),
    /// or null when it is not suppressed: the tag suppressed by which effect, or the source cut off. The same
    /// reading <see cref="IsEffectSuppressed"/> makes: a tag the effect itself suppresses is not why it is
    /// suppressed (another effect's suppression of it is).
    /// </summary>
    public static string? SuppressionReason(CharacterEdit character, EffectRecord effect)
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
                reasons.Add($"draws on {sourceId}, which is cut off");
        }
        return reasons.Count > 0 ? string.Join("; ", reasons) : null;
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
