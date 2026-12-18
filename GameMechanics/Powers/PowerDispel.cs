using System;
using System.Collections.Generic;
using System.Linq;
using GameMechanics.Effects;
using Threa.Dal.Dto;

namespace GameMechanics.Powers;

/// <summary>
/// Dispel (design/POWERS.md decision 12, "Built (stage 11)"): a power whose outcome carries
/// <see cref="PowerOutcome.DispelTags"/> removes, from whoever it lands on (a cast's target, an attack's hit, an
/// area's or chain's targets, an accepted offer's), every effect carrying any of those tags when it lands -
/// suppressed or not - and may also put on an effect template as usual. Each removal ends what the effect is
/// linked to as removing it by hand does: a sustained effect's concentration on this character ends with it,
/// and an item power's switched-on effect writes back its drain on the character's save
/// (<see cref="Items.ItemPowers.Ended"/>, through <see cref="EffectList.RemoveEffect"/>). Effects with no tags
/// stay. No roll per effect: the cast's own roll (and the target's resistance, stage 5b, if the power has one)
/// decides. A place is not ended by a dispel (the GM ends it), and an enchantment is not removed from an item.
/// </summary>
public static class PowerDispel
{
    /// <summary>
    /// Removes from <paramref name="target"/> every active effect carrying any of <paramref name="tags"/>,
    /// through <see cref="EffectList.RemoveEffect"/> (each removal does what removing that effect by hand does,
    /// and a sustained effect's concentration on this character ends with it). Returns the removed effects'
    /// names, in the order they were removed, for the log line ("Dispel removes Haste from Bo.").
    /// </summary>
    public static IReadOnlyList<string> RemoveTagged(CharacterEdit target, IReadOnlyList<string>? tags)
    {
        var removed = new List<string>();
        if (tags == null || tags.Count == 0)
            return removed;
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
            // What it is linked to ends as removing it by hand does: a sustained effect's concentration, when
            // it is on this character too (the effect's SourceEffectId is the concentration's id)
            var linked = effect.SourceEffectId;
            if (!target.Effects.RemoveEffect(effect.Id))
                continue;
            removed.Add(effect.Name);
            if (linked is Guid concentrationId)
            {
                var concentration = target.Effects.FirstOrDefault(e => e.Id == concentrationId
                    && e.EffectType == EffectType.Concentration);
                if (concentration != null)
                    target.Effects.RemoveEffect(concentration.Id);
            }
        }
        return removed;
    }
}
