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
/// cut-off ending un-suppresses them on the next read).
/// </summary>
public static class PowerSuppression
{
    /// <summary>
    /// The tags suppressed on <paramref name="character"/> now: the union of <see cref="EffectState.Suppresses"/>
    /// over its active effects that aren't themselves suppressed - a suppressed anti-magic doesn't suppress.
    /// </summary>
    public static IReadOnlySet<string> SuppressedTags(CharacterEdit character)
    {
        var suppressed = SuppressedEffectIds(character);
        var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var effect in character.Effects)
        {
            if (!effect.IsActive || suppressed.Contains(effect.Id))
                continue;
            foreach (var tag in EffectState.Deserialize(effect.BehaviorState).Suppresses ?? [])
                tags.Add(tag);
        }
        return tags;
    }

    /// <summary>
    /// Whether <paramref name="tags"/> (a power's, or an effect's) are suppressed on <paramref name="character"/>
    /// now: any of them suppressed on the character, or any outside source they drew on cut off for it (the
    /// table's cut-off or the character's own, <see cref="CharacterEdit.IsCutOffFrom"/>). An effect reading its
    /// own suppression passes what it suppresses (<paramref name="selfSuppresses"/>): a suppression doesn't
    /// suppress itself - an effect whose own tags include what it suppresses still works (an anti-magic shell
    /// that is itself a spell). A power with no tags is never suppressed by tag (only a source cut-off can
    /// stop it).
    /// </summary>
    public static bool IsSuppressed(CharacterEdit character, IReadOnlyList<string>? tags, IReadOnlyList<string>? sourceIds,
        IReadOnlyList<string>? selfSuppresses = null)
    {
        if (tags is { Count: > 0 })
        {
            var suppressed = SuppressedTags(character);
            foreach (var tag in tags)
            {
                if (!suppressed.Contains(tag))
                    continue;
                if (selfSuppresses != null && selfSuppresses.Any(s => string.Equals(s, tag, StringComparison.OrdinalIgnoreCase)))
                    continue; // it suppresses what it carries: it still works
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
            var by = SuppressorName(character, tag);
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
    /// carries a tag suppressed on the character (its own suppression of a tag it carries doesn't count against
    /// it), or drew on an outside source cut off for the character. A suppressed effect stays on but does
    /// nothing while suppressed: every reader of its numbers routes through this
    /// (<see cref="EffectRecord.IsSuppressed"/>).
    /// </summary>
    public static bool IsEffectSuppressed(CharacterEdit character, EffectRecord effect)
    {
        var state = EffectState.Deserialize(effect.BehaviorState);
        return IsSuppressed(character, state.PowerTags, state.PowerSources, state.Suppresses);
    }

    /// <summary>
    /// Why <paramref name="effect"/> on <paramref name="character"/> is suppressed now, for a screen to say it
    /// ("magic is suppressed here (Anti-magic field)." / "draws on solara, which is cut off."; both when both),
    /// or null when it is not suppressed: the tag suppressed by which effect, or the source cut off. The same
    /// reading <see cref="IsEffectSuppressed"/> makes (the effect's own suppression of a tag it carries doesn't
    /// count against it).
    /// </summary>
    public static string? SuppressionReason(CharacterEdit character, EffectRecord effect)
    {
        var state = EffectState.Deserialize(effect.BehaviorState);
        if (!IsSuppressed(character, state.PowerTags, state.PowerSources, state.Suppresses))
            return null;
        var reasons = new List<string>();
        var suppressed = SuppressedTags(character);
        foreach (var tag in state.PowerTags ?? [])
        {
            if (!suppressed.Contains(tag))
                continue;
            if ((state.Suppresses ?? []).Any(s => string.Equals(s, tag, StringComparison.OrdinalIgnoreCase)))
                continue; // it suppresses what it carries: not why it is suppressed
            var by = SuppressorName(character, tag);
            reasons.Add($"{Noun(tag)} is suppressed here{(by == null ? "" : $" ({by})")}");
        }
        foreach (var sourceId in state.PowerSources ?? [])
        {
            if (character.IsCutOffFrom(sourceId))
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

    // The ids of the character's active effects that are suppressed now. Suppression reads against the effects
    // that aren't suppressed themselves (a suppressed anti-magic doesn't suppress), and the two settle into
    // each other, so it is read until it stops changing (a cap for a cycle no rule makes).
    private static HashSet<Guid> SuppressedEffectIds(CharacterEdit character)
    {
        var parsed = character.Effects
            .Where(e => e.IsActive)
            .Select(e => (Effect: e, State: EffectState.Deserialize(e.BehaviorState)))
            .ToList();
        var suppressed = new HashSet<Guid>();
        for (var pass = 0; pass <= parsed.Count; pass++)
        {
            // The tags the effects that aren't suppressed suppress
            var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (effect, state) in parsed)
            {
                if (suppressed.Contains(effect.Id))
                    continue;
                foreach (var tag in state.Suppresses ?? [])
                    tags.Add(tag);
            }
            var next = new HashSet<Guid>();
            foreach (var (effect, state) in parsed)
            {
                // An effect whose own tags include what it suppresses still works: its own suppression of a tag
                // it carries doesn't suppress it
                var byTag = (state.PowerTags ?? []).Any(t => tags.Contains(t)
                    && !(state.Suppresses ?? []).Any(s => string.Equals(s, t, StringComparison.OrdinalIgnoreCase)));
                var bySource = (state.PowerSources ?? []).Any(character.IsCutOffFrom);
                if (byTag || bySource)
                    next.Add(effect.Id);
            }
            if (next.SetEquals(suppressed))
                break;
            suppressed = next;
        }
        return suppressed;
    }

    // The name of an active effect that isn't suppressed and suppresses the tag, for the refusal's "(Anti-magic
    // field)", or null when none is found
    private static string? SuppressorName(CharacterEdit character, string tag)
    {
        var suppressed = SuppressedEffectIds(character);
        foreach (var effect in character.Effects)
        {
            if (!effect.IsActive || suppressed.Contains(effect.Id))
                continue;
            var state = EffectState.Deserialize(effect.BehaviorState);
            if ((state.Suppresses ?? []).Any(s => string.Equals(s, tag, StringComparison.OrdinalIgnoreCase)))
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
