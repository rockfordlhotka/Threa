using System.Collections.Generic;

namespace GameMechanics;

/// <summary>
/// What <see cref="CharacterEdit.AdvanceTime"/> did: the rounds it processed and jumped, and each
/// death, pass-out or come-to with the game time it happened at.
/// </summary>
public sealed class TimeAdvance
{
    /// <summary>Deaths, pass-outs and come-tos, in order, each at the end of the round it happened in.</summary>
    public List<TimeAdvanceEvent> Events { get; } = [];

    /// <summary>Rounds run one at a time.</summary>
    public int RoundsProcessed { get; set; }

    /// <summary>Quiet rounds jumped in one step.</summary>
    public int RoundsSkipped { get; set; }

    /// <summary>
    /// It stopped after a round in which a concentration completed: the caller carries out its
    /// deferred action (<see cref="CharacterEdit.LastConcentrationResult"/>) and calls again.
    /// </summary>
    public bool StoppedForConcentration { get; set; }

    /// <summary>
    /// It stopped after a round that set off an item power's trigger (<see cref="Items.ItemPowers.Due"/>, stage 3d): the caller
    /// switches it on and calls again.
    /// </summary>
    public bool StoppedForTrigger { get; set; }
}

/// <summary>A death, pass-out or come-to at game time <paramref name="GameTimeSeconds"/>.</summary>
public sealed record TimeAdvanceEvent(long GameTimeSeconds, RoundOutcome Outcome);
