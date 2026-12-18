using System;
using System.Collections.Generic;
using System.Linq;
using GameMechanics.Effects;
using Threa.Dal.Dto;

namespace GameMechanics.Powers;

/// <summary>What a dispel removed and what the GM is told about it.</summary>
/// <param name="Removed">The removed effects' names, in the order they were removed.</param>
/// <param name="GmNotes">A GM line for each effect sustained by a caster who isn't loaded in the same unit of
/// work: the caster's concentration goes on sustaining an effect that is gone until the GM ends it.</param>
public sealed record DispelResult(IReadOnlyList<string> Removed, IReadOnlyList<string> GmNotes);

/// <summary>
/// Dispel (design/POWERS.md decision 12, "Built (stage 11)"): a power whose outcome carries
/// <see cref="PowerOutcome.DispelTags"/> removes, from whoever it lands on (a cast's target, an attack's hit, an
/// area's or chain's targets, an accepted offer's), every effect carrying any of those tags when it lands -
/// suppressed or not - and may also put on an effect template as usual. Each removal ends what the effect is
/// linked to as removing it by hand does: a sustained effect's concentration on this character ends with it, an
/// item power's switched-on effect writes back its drain on the character's save
/// (<see cref="Items.ItemPowers.Ended"/>, through <see cref="EffectList.RemoveEffect"/>), and a concentration
/// ends without an interruption penalty (a dispel is not an interruption). A sustained effect on a character it
/// isn't on: its caster's concentration ends too when the caster is loaded in the same unit of work
/// (<paramref name="loadedCharacters"/>); else the GM is told ("<caster> still sustains <effect>, which was
/// dispelled: end it."). Effects with no tags stay. No roll per effect: the cast's own roll (and the target's
/// resistance, stage 5b, if the power has one) decides. A place is not ended by a dispel (the GM ends it), and
/// an enchantment is not removed from an item.
/// </summary>
public static class PowerDispel
{
    /// <summary>
    /// Removes from <paramref name="target"/> every active effect carrying any of <paramref name="tags"/>,
    /// through <see cref="EffectList.RemoveEffect"/> (each removal does what removing that effect by hand does,
    /// and a sustained effect's concentration ends with it - without an interruption penalty). The caster's
    /// concentration of a sustained effect on a character it isn't on ends too when the caster is among
    /// <paramref name="loadedCharacters"/> (the characters loaded in the same unit of work); else a GM line is
    /// returned for it. Returns what was removed and the GM lines.
    /// </summary>
    public static DispelResult RemoveTagged(CharacterEdit target, IReadOnlyList<string>? tags,
        IReadOnlyCollection<CharacterEdit>? loadedCharacters = null)
    {
        var removed = new List<string>();
        var gmNotes = new List<string>();
        if (tags == null || tags.Count == 0)
            return new DispelResult(removed, gmNotes);
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in tags)
        {
            if (!string.IsNullOrWhiteSpace(tag))
                wanted.Add(tag);
        }
        // A copy: a removal can end another effect (the concentration a removed sustained effect was linked to)
        foreach (var effect in target.Effects.Where(e => e.IsActive).ToList())
        {
            if (!target.Effects.Contains(effect))
                continue;
            var state = EffectState.Deserialize(effect.BehaviorState);
            if (state.PowerTags == null || !state.PowerTags.Any(t => wanted.Contains(t)))
                continue;
            // What it is linked to ends as removing it by hand does: the concentration it is linked to, on this
            // character or on the caster who sustains it. Read the name and the source before the removal: the
            // record is gone after it
            var linked = effect.SourceEffectId;
            var name = effect.Name;
            var source = effect.Source;
            if (!target.Effects.RemoveEffect(effect.Id))
                continue;
            removed.Add(name);
            if (linked is not Guid concentrationId)
                continue;
            // The concentration it is linked to, on this character: it ends with the effect, without an
            // interruption penalty (a dispel is not an interruption, review finding 5)
            if (target.Effects.FirstOrDefault(e => e.Id == concentrationId && e.EffectType == EffectType.Concentration)
                is { } onTarget)
            {
                target.Effects.RemoveEffect(onTarget.Id, interruptionPenalty: false);
                continue;
            }
            // Sustained by a caster elsewhere: its concentration ends too when the caster is loaded in the same
            // unit of work (whoever loaded them saves them); else the GM is told, as a sustained power's
            // "nothing to sustain" tells (review finding 4)
            var caster = loadedCharacters?.FirstOrDefault(c => !ReferenceEquals(c, target)
                && c.Effects.Any(e => e.Id == concentrationId && e.EffectType == EffectType.Concentration));
            if (caster != null)
                caster.Effects.RemoveEffect(concentrationId, interruptionPenalty: false);
            else
                gmNotes.Add($"{source ?? "Its caster"} still sustains {name}, which was dispelled: end it.");
        }
        return new DispelResult(removed, gmNotes);
    }
}
