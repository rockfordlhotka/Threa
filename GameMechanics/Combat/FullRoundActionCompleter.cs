using System.Collections.Generic;
using System.Threading.Tasks;
using GameMechanics.Items;
using GameMechanics.Powers;

namespace GameMechanics.Combat;

/// <summary>
/// Carries out a full-round (or N-round) action when its concentration completes at the end of its last round
/// (design/ACTIONS.md "How Long an Action Takes"; <see cref="FullRoundActions"/>). The time system
/// (<c>TimeAdvancementService</c>) and solo play's local clock call it, once, on the character in memory, and
/// save the character themselves. A sprint and a rest need nothing more (<c>ConcentrationBehavior</c> put a rest's
/// FAT in the pending pool); a plain action takes effect; a skill or attribute check is rolled
/// (<see cref="CombatService.CompleteFullRoundCheck"/>); an item use or toggle happens
/// (<see cref="ItemActivationService.CompleteAsync"/>); a power is cast and lands (<see cref="PowerCastResolver.CompleteAsync"/>).
/// </summary>
public class FullRoundActionCompleter
{
    private readonly CombatService _combat;
    private readonly ItemActivationService _activation;
    private readonly PowerCastResolver _casting;

    public FullRoundActionCompleter(CombatService combat, ItemActivationService activation, PowerCastResolver casting)
    {
        _combat = combat;
        _activation = activation;
        _casting = casting;
    }

    /// <summary>
    /// Carries out <paramref name="payload"/> for <paramref name="character"/>. Returns the activity log's line, or
    /// null when there's nothing to log (a sprint or a rest, logged when it was taken).
    /// </summary>
    /// <param name="others">The other characters loaded with it (the time system's, which it saves): a cast's target
    /// is found here. Solo play has none, so a cast there lands only on its caster.</param>
    public async Task<string?> CompleteAsync(CharacterEdit character, FullRoundActionPayload payload,
        IReadOnlyDictionary<int, CharacterEdit>? others = null) => payload.Kind switch
    {
        FullRoundActionKind.Cast => await _casting.CompleteAsync(character, payload, others),
        FullRoundActionKind.Action => $"{character.Name}'s {payload.Name} takes effect.",
        FullRoundActionKind.Check => _combat.CompleteFullRoundCheck(character, payload).Message,
        FullRoundActionKind.ItemUse or FullRoundActionKind.ItemToggle => await _activation.CompleteAsync(character, payload),
        _ => null
    };
}
