using System.Collections.Generic;
using System.Threading.Tasks;

namespace GameMechanics.Messaging;

/// <summary>
/// What is checked again when a targeted exchange resolves, just before it is rolled (stage 19, design/BATTLE_MAP.md
/// "Map facts at resolution": the battle map's facts taken again, <see cref="Map.MapResolutionCheck"/>).
/// <see cref="TargetingInteractionManager"/> asks it on every path that resolves an exchange (both sides locked in, the
/// GM locking in a side, the end of a round settling it); without one, exchanges resolve as their sides left them.
/// It reads what it needs once, before the exchange's lock (reading is async), and returns a pure rule, which the manager
/// applies under the lock to the sides exactly as they resolve: whatever changes in between, the sides rolled are the
/// sides checked (the facts are the tokens', so a rule read for one attack holds for its replacement). Only when the
/// read returned nothing for an attack replaced meanwhile does the manager read once more, and it calls the exchange off
/// (refunded) if the attack was replaced again; it never resolves unchecked, nor rolls a side unconfirmed meanwhile.
/// </summary>
public interface IExchangeResolutionCheck
{
    /// <summary>
    /// Reads what the exchange's check needs now for <paramref name="attack"/> (the map's facts about its attacker and
    /// defender) and returns the rule to apply to the sides as they resolve; null when there is nothing to check for
    /// that attack (the sides resolve as they are). Never throws for a map it can't read (null: it resolves as is).
    /// </summary>
    Task<ExchangeResolutionRule?> ReadAsync(TargetingInteraction interaction, TargetingAttackerData attack);
}

/// <summary>
/// The check of an exchange as it resolves (<see cref="IExchangeResolutionCheck.ReadAsync"/>): pure (no I/O, no state),
/// applied under the exchange's lock to the sides as they resolve. Null when nothing changes, else the sides to roll with
/// and what changed, or why the exchange is called off.
/// </summary>
public delegate ExchangeAtResolution? ExchangeResolutionRule(TargetingAttackerData attack, TargetingDefenderData defense);

/// <summary>
/// An exchange as it resolves (<see cref="ExchangeResolutionRule"/>): the sides to roll with and the changes, each a
/// line for the result ("Bram moved: +2 TV"), or <see cref="CallOff"/>: why it is called off instead (refunded, never
/// rolled). The reason reaches both sides' players and the table's log, so it never gives a distance;
/// <see cref="GmDetail"/> has the numbers, for a GM-only log line.
/// </summary>
public sealed record ExchangeAtResolution(
    TargetingAttackerData Attack,
    TargetingDefenderData Defense,
    IReadOnlyList<string> Changes,
    string? CallOff = null,
    string? GmDetail = null);
