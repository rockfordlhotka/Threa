using System;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Messaging;
using GameMechanics.Security;

namespace GameMechanics.Map;

/// <summary>
/// What firing blind came to (<see cref="BlindAttacks.FireAsync"/>): refused (<see cref="Refusal"/>), an exchange started
/// against whoever is at the spot (<see cref="Interaction"/>, behind <see cref="QueuePosition"/> other attacks on them),
/// or a miss: nobody was there (<see cref="Message"/>, already logged; the GM was told).
/// </summary>
public sealed record BlindAttackOutcome(string? Refusal, TargetingInteraction? Interaction, int QueuePosition, string? Message)
{
    /// <summary>An exchange was started against whoever is at the spot.</summary>
    public bool Started => Interaction != null;

    /// <summary>Nobody was at the spot: the attack was made and missed.</summary>
    public bool Missed => Refusal == null && Interaction == null;
}

/// <summary>
/// Firing blind for a screen (stage 16, design/BATTLE_MAP.md "Light in the rules"): finds who is at the spot itself
/// (<see cref="MapQueries.PlanBlindAttackAsync(Guid, int, MapPoint, bool)"/>, every token: a GM-hidden NPC too) and
/// starts the exchange against them, or makes the attack and misses (<see cref="TargetedExchange.FireBlindMissAsync"/>).
/// The caller is never told who is there before the exchange says what it hit, so a player can't probe spots for
/// hidden tokens. Only someone who may act for the attacker may fire (its player, the table's GM, its agent).
/// </summary>
public sealed class BlindAttacks
{
    private readonly MapQueries _map;
    private readonly ITargetingInteractionManager _targeting;
    private readonly TargetedExchange _exchange;
    private readonly ApplicationContext _applicationContext;

    public BlindAttacks(MapQueries map, ITargetingInteractionManager targeting, TargetedExchange exchange, ApplicationContext applicationContext)
    {
        _map = map;
        _targeting = targeting;
        _exchange = exchange;
        _applicationContext = applicationContext;
    }

    /// <summary>
    /// Fires <paramref name="attack"/> (built with <see cref="AttackOptions.AimBlind"/>) by <paramref name="attackerId"/>
    /// blind at <paramref name="spot"/> (squares): its facts are taken again with the target's own cover and moving, and
    /// its map refusal stands unless the GM allowed it.
    /// </summary>
    /// <exception cref="Csla.Security.SecurityException">The caller may not act for the attacker, or isn't at the table.</exception>
    public async Task<BlindAttackOutcome> FireAsync(Guid tableId, int attackerId, string attackerName, TargetingAttackerData attack, MapPoint spot)
    {
        if (!await AccessChecks.CanAccessCharacterAsync(_applicationContext, attackerId, write: true))
            throw new Csla.Security.SecurityException("You can't attack for that character.");
        var blind = await _map.PlanBlindAttackAsync(tableId, attackerId, spot, reveal: true);
        if (blind.Refusal != null && !attack.MapOverride)
            return new BlindAttackOutcome(blind.Refusal, null, 0, null);
        var aimed = attack.WithMap(blind.Facts, attack.MapRangeCategory, attack.MapRefusal, fillRange: false, fillMoving: false,
            targetName: attack.MapTargetName).AimedBlindAt(spot);
        if (attack.MapOverride)
            aimed = aimed.AllowedByGm();
        if (aimed.IsRefusedByMap)
            return new BlindAttackOutcome(aimed.MapRefusal, null, 0, null);
        if (blind.TargetCharacterId is { } targetId)
        {
            var (interaction, queue) = await _targeting.StartInteractionAsync(tableId, attackerId, attackerName, targetId,
                blind.TargetName ?? "someone", aimed);
            return new BlindAttackOutcome(null, interaction, queue, null);
        }
        var miss = await _exchange.FireBlindMissAsync(tableId, attackerId, attackerName, aimed, MapQueries.SpotText(spot));
        return miss.Done
            ? new BlindAttackOutcome(null, null, 0, miss.Message)
            : new BlindAttackOutcome(miss.Message ?? "The attack couldn't be made.", null, 0, null);
    }
}
