using System;
using System.Collections.Generic;
using System.Linq;

namespace GameMechanics.Effects;

/// <summary>
/// Removes the linked effects of a caster's ended sustained concentrations
/// (<see cref="CharacterEdit.PendingLinkedEffectRemovals"/>, recorded by
/// <see cref="Behaviors.ConcentrationBehavior"/>) from the characters given: the effects whose id
/// is one of the concentration's linked effect ids, or whose <see cref="EffectRecord.SourceEffectId"/>
/// is the concentration (or one of those ids). Run by the time system for every character at the
/// table before it saves them, and by the GM's <see cref="GamePlay.EffectRemover"/> at once.
/// </summary>
public static class LinkedEffectCleanup
{
    /// <summary>Whether <paramref name="caster"/> has ended sustained concentrations whose linked effects are still to be removed.</summary>
    public static bool HasPending(CharacterEdit caster) => caster.PendingLinkedEffectRemovals.Count > 0;

    /// <summary>
    /// Removes the linked effects of <paramref name="caster"/>'s ended sustained concentrations
    /// from <paramref name="characters"/> (the caster is included whether or not it's in the list),
    /// through each effect's behavior, and clears the caster's pending removals. A linked effect on
    /// a character who isn't given (no longer at the table) isn't found and is left: the removal
    /// isn't kept pending for it.
    /// </summary>
    /// <returns>One per ended concentration that removed something, for the log.</returns>
    public static IReadOnlyList<LinkedEffectsRemoved> Apply(CharacterEdit caster, IEnumerable<CharacterEdit> characters)
    {
        var pending = caster.PendingLinkedEffectRemovals;
        if (pending.Count == 0)
            return [];

        var everyone = characters.Where(c => !ReferenceEquals(c, caster)).Prepend(caster).ToList();
        var lines = new List<LinkedEffectsRemoved>();
        foreach (var removal in pending)
        {
            var linked = new HashSet<Guid>(removal.LinkedEffectIds ?? []);
            var sources = new HashSet<Guid>(linked) { removal.ConcentrationEffectId };

            var removedFrom = new List<CharacterEdit>();
            foreach (var character in everyone)
            {
                var toRemove = character.Effects
                    .Where(e => linked.Contains(e.Id) || (e.SourceEffectId is Guid source && sources.Contains(source)))
                    .Select(e => e.Id)
                    .ToList();
                int removed = toRemove.Count(id => character.Effects.RemoveEffect(id));
                if (removed > 0)
                    removedFrom.Add(character);
            }

            if (removedFrom.Count > 0)
                lines.Add(new LinkedEffectsRemoved(
                    $"{caster.Name}'s {removal.Name ?? "sustained effect"} ended: its effects were removed from {string.Join(", ", removedFrom.Select(c => c.Name))}.",
                    removedFrom.Prepend(caster).Distinct().ToList()));
        }

        // Only the ones carried out: removing an effect can record another (a concentration it ended)
        caster.ClearPendingLinkedEffectRemovals(pending.Count);
        return lines;
    }
}

/// <summary>What an ended sustained concentration's cleanup removed: a line for the log, and the
/// characters it's about (the caster and those its effects were removed from).</summary>
public sealed record LinkedEffectsRemoved(string Message, IReadOnlyList<CharacterEdit> Characters);