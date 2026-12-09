using System.Collections.Generic;
using System.Threading.Tasks;

namespace GameMechanics.Messaging;

/// <summary>
/// What is checked again when a targeted exchange resolves, just before it is rolled (stage 19, design/BATTLE_MAP.md
/// "Map facts at resolution": the battle map's facts taken again, <see cref="Map.MapResolutionCheck"/>).
/// <see cref="TargetingInteractionManager"/> asks it on every path that resolves an exchange (both sides locked in, the
/// GM locking in a side, the end of a round settling it); without one, exchanges resolve as their sides left them.
/// </summary>
public interface IExchangeResolutionCheck
{
    /// <summary>
    /// The sides as they resolve: <paramref name="attack"/> and <paramref name="defense"/> with what changed since the
    /// attack was built, the exchange called off (with the reason), or null to resolve them as they are. Never throws
    /// for a map it can't read (it resolves as is).
    /// </summary>
    Task<ExchangeAtResolution?> CheckAsync(TargetingInteraction interaction, TargetingAttackerData attack, TargetingDefenderData defense);
}

/// <summary>
/// An exchange as it resolves (<see cref="IExchangeResolutionCheck"/>): the sides to roll with and the changes, each a
/// line for the result ("Bram moved: +2 TV"), or <see cref="CallOff"/>: why it is called off instead (refunded, never
/// rolled).
/// </summary>
public sealed record ExchangeAtResolution(
    TargetingAttackerData Attack,
    TargetingDefenderData Defense,
    IReadOnlyList<string> Changes,
    string? CallOff = null);
