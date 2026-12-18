using System.Collections.Generic;
using System.Threading.Tasks;
using GameMechanics.Items;
using GameMechanics.Powers;

namespace GameMechanics.Combat;

/// <summary>
/// Carries out a full-round (or N-round) action when its concentration completes at the end of its last round
/// (design/ACTIONS.md "How Long an Action Takes"; <see cref="FullRoundActions"/>). The time system
/// (<c>TimeAdvancementService</c>) and solo play's local clock call it, once, on the character in memory, and
/// save the character themselves - each inside a unit of work shared with the save (the time system's batch,
/// solo play's rounds and the save after them): a completed cast schedules its post-commit work - the exchange
/// it starts, the offer, the place's start - on that unit, so it runs once the save commits, never before it
/// (the work reads the characters as stored when it starts). A sprint and a rest need nothing more
/// (<c>ConcentrationBehavior</c> put a rest's FAT in the pending pool); a plain action takes effect; a skill or
/// attribute check is rolled (<see cref="CombatService.CompleteFullRoundCheck"/>); an item use or toggle happens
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

    /// <summary>What a completed full-round action logged: the activity log's line, and the notes for the GM's
    /// eyes only (the third review's finding 2: a full-round cast's dispel note goes on the GM channel, never the
    /// line the players see).</summary>
    public sealed record FullRoundCompletion(string Line, IReadOnlyList<string> GmNotes);

    /// <summary>
    /// Carries out <paramref name="payload"/> for <paramref name="character"/>. Returns what to log, or
    /// null when there's nothing to log (a sprint or a rest, logged when it was taken).
    /// </summary>
    /// <param name="others">The other characters loaded with it (the time system's, which it saves): a cast's target
    /// is found here. Solo play has none, so a cast there lands only on its caster.</param>
    public async Task<FullRoundCompletion?> CompleteAsync(CharacterEdit character, FullRoundActionPayload payload,
        IReadOnlyDictionary<int, CharacterEdit>? others = null) => payload.Kind switch
    {
        FullRoundActionKind.Cast => await CastCompletionAsync(character, payload, others),
        FullRoundActionKind.Action => new FullRoundCompletion($"{character.Name}'s {payload.Name} takes effect.", []),
        FullRoundActionKind.Check => new FullRoundCompletion(_combat.CompleteFullRoundCheck(character, payload).Message, []),
        FullRoundActionKind.ItemUse or FullRoundActionKind.ItemToggle =>
            new FullRoundCompletion(await _activation.CompleteAsync(character, payload), []),
        _ => null
    };

    private async Task<FullRoundCompletion?> CastCompletionAsync(CharacterEdit character,
        FullRoundActionPayload payload, IReadOnlyDictionary<int, CharacterEdit>? others)
    {
        var completion = await _casting.CompleteAsync(character, payload, others);
        return new FullRoundCompletion(completion.Line, completion.GmNotes);
    }
}
