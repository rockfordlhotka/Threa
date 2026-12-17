using System.Collections.Generic;
using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics.Powers;

/// <summary>
/// A reaction's cast (design/POWERS.md "Built (stage 5e)"): paid and rolled as any cast, its total what it reacts with
/// (a defense's TV, a counter's total against the countered cast's).
/// </summary>
/// <param name="SkillId">The power's skill id.</param>
/// <param name="PowerName">The power's name.</param>
/// <param name="Total">The roll's total: AS + boost + multiple-action penalty + 4dF+.</param>
/// <param name="Text">The roll as it reads ("Ward 6 + 2 = 8 vs TV 7, SV +1").</param>
/// <param name="Succeeded">Whether it made its own TV (a failure gets the fail penalty; its total still stands).</param>
/// <param name="Parts">What else it did to its caster (a failure's penalty), for the message.</param>
/// <param name="ConcentrationNote">The concentration the cast ended, or null.</param>
public sealed record ReactionRoll(string SkillId, string PowerName, int Total, string Text, bool Succeeded,
    IReadOnlyList<string> Parts, string? ConcentrationNote = null)
{
    /// <summary>"Ward (Ward 6 + 2 = 8 vs TV 7, SV +1; -1 to all AS for 2 rounds)".</summary>
    public string Describe() =>
        $"{PowerName} ({Text}{(Parts.Count > 0 ? $"; {string.Join("; ", Parts)}" : "")})";
}

/// <summary>
/// Reactions (design/POWERS.md "Built (stage 5e)"; decisions 33 and 38): an instant with a roll can be cast out of turn,
/// as its caster's defense in a targeted exchange or to counter someone else's power while it waits. Cast by
/// <see cref="PowerCastingService.ReactAsync"/>; refused by <see cref="PowerCasting.ReactionRefusal"/>.
/// </summary>
public static class PowerReactions
{
    /// <summary>
    /// Whether <paramref name="power"/> can be cast as a reaction: an instant with a roll (its roll is the reaction), not an
    /// area or a chain (stage 6: its roll goes to many targets, a reaction's is one defense or one counter).
    /// </summary>
    public static bool IsReaction(PowerSettings power) =>
        power.Speed == PowerSpeed.Instant && power.Check.Kind != PowerCheckKind.None && !PowerCasting.IsMultiTarget(power)
        && !PowerCasting.IsPlace(power)
        // A ritual is an extended action (design/POWERS.md decision 59): never cast, so never a reaction either
        && !PowerCasting.IsRitual(power);

    /// <summary>The powers <paramref name="character"/> can cast as a reaction (whether it can pay for one now aside).</summary>
    public static IReadOnlyList<CastablePower> Instants(CharacterEdit character) =>
        PowerCasting.Powers(character).Where(p => IsReaction(p.Power) && p.TakesRounds == 0).ToList();
}
