using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using GameMechanics.Combat;
using GameMechanics.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// Where a token stood when the map's facts were taken (stage 19): its middle in meters, its elevation and the meters
/// it had moved this round (<see cref="Threa.Dal.Dto.SceneTokenDto.MovedThisRound"/>). The server's own record of an
/// attack's facts (<see cref="MapTargetFacts"/>), compared with the token at resolution.
/// </summary>
internal sealed record MapTokenPlace(double X, double Y, double Elevation, double MovedThisRound);

/// <summary>
/// The map's facts at resolution (stage 19, Rocky 2026-12-08, design/BATTLE_MAP.md "Map facts at resolution"): pure.
/// When a targeted exchange resolves, the facts are taken again from where the tokens are now
/// (<see cref="MapResolutionCheck"/>) and <see cref="Apply"/> says how the sides resolve:
/// <list type="bullet">
/// <item>called off, with the reason (refunded, never rolled), when the target is now out of the melee weapon's reach,
/// beyond the ranged weapon's Extreme range, behind a wall (no line of sight) or out of the attacker's sight (it saw or
/// sensed it when the attack was built and does neither now; a medical action's patient out of Range 1 too), unless the
/// GM allowed the attack anyway (<see cref="TargetingAttackerData.MapOverride"/>); the reason gives no distance when
/// either token is one players aren't shown (a GM-hidden NPC: the other side's player reads it);</item>
/// <item>else, against a ranged attack: an attacker who moved since is moving (-2 AV), a defender who moved since is
/// moving (+2 TV), the range category (the base TV), the cover and the defender's prone/crouching (stage 21) come from
/// where the tokens are and how the defender's lies now; against melee and ranged, the light's modifier from the light
/// on the target now. Each only where the value is still one the map filled in (the default from the facts the attack
/// was built with, <see cref="TargetingAttackerData.MapFilledFrom"/>, or from those read again since; the posture also
/// as the defender's token lay at lock-in, <see cref="TargetingDefenderData.MapPosture"/>): a value a side changed by
/// hand stays theirs.</item>
/// </list>
/// Firing blind at a spot keeps its own rules (nothing is taken again); an attack built without the map's facts, or a
/// map that can't tell now (no scene, a token gone), resolves as it is.
/// </summary>
public static class MapResolution
{
    /// <summary>
    /// How the exchange resolves with the map's facts <paramref name="now"/>: null when nothing changes, else the sides
    /// to roll with and what changed, or the reason it is called off.
    /// </summary>
    /// <param name="attack">The attack as locked in (its <see cref="TargetingAttackerData.Map"/> are the facts taken when it was
    /// built or read again at lock-in; <see cref="TargetingAttackerData.MapFilledFrom"/> those its defaults came from).</param>
    /// <param name="defense">The defense as locked in.</param>
    /// <param name="now">The facts taken again now (<see cref="MapQueries.GetFactsAtResolutionAsync"/>).</param>
    /// <param name="attackerMovedSince">The attacker's token moved since the attack's facts were taken (<see cref="MovedSince"/>).</param>
    /// <param name="defenderMovedSince">The defender's token moved since.</param>
    /// <param name="attackerName">The attacker's name, for the changes ("Alia moved: -2 AV").</param>
    /// <param name="defenderName">The defender's name, for the changes and the call-off.</param>
    public static ExchangeAtResolution? Apply(TargetingAttackerData attack, TargetingDefenderData defense, MapTargetFacts now,
        bool attackerMovedSince, bool defenderMovedSince, string attackerName, string defenderName)
    {
        // Firing blind keeps its own rules; an attack the map said nothing about, or a map that says nothing now, as it is
        if (attack.FiredBlind || attack.Map is not { Known: true, CanSee: true } current || !now.Known)
            return null;
        // "Then": the facts the map's defaults were filled in from (a melee attack's facts read again at lock-in replace
        // Map but not those); a value equal to the default from either is the map's
        var then = attack.MapFilledFrom is { Known: true, CanSee: true } built ? built : current;
        var type = attack.ActionType;
        bool ranged = type == TargetingActionType.RangedAttack;
        var targetName = attack.MapTargetName ?? defenderName;
        var nowCategory = ranged ? attack.WeaponRanges?.CategoryAt(now.RangeValue) : null;

        // Called off: out of reach, beyond Extreme, out of sight (unless the GM allowed it)
        var refusal = Refusal(attack, now, nowCategory, attackerName, targetName, then);
        if (refusal != null && !attack.MapOverride)
            return new ExchangeAtResolution(attack, defense, [], $"{refusal} (The map was read again as the exchange resolved.)");
        if (type == TargetingActionType.Medical)
            return null;

        var attackChanges = new List<string>();
        var defenseChanges = new List<string>();

        // The attacker's side: moving (ranged), the range category (ranged)
        bool isMoving = attack.IsMoving;
        var range = attack.Range;
        if (ranged)
        {
            bool movingThen = then.AttackerMoving;
            bool movingNow = now.AttackerMoving || attackerMovedSince || movingThen;
            if (attack.IsMoving == movingThen && movingNow != movingThen)
            {
                isMoving = movingNow;
                attackChanges.Add($"{attackerName} moved: -2 AV");
            }
            if (attack.MapRangeCategory is { } mapThen && nowCategory is { } mapNow
                && attack.Range == Filled(mapThen) && Filled(mapNow) != attack.Range)
            {
                range = Filled(mapNow);
                defenseChanges.Add($"now at {range} range (TV {RangeModifiers.GetBaseTV(range.Value)})");
            }
        }

        // The defender's side: cover and moving (ranged), the light (melee and ranged)
        var cover = defense.Cover;
        bool defenderMoving = defense.IsMoving;
        bool isProne = defense.IsProne, isCrouching = defense.IsCrouching;
        int lightTV = defense.LightTV;
        if (ranged)
        {
            var coverNow = SuggestedCover(now);
            if (MapFilled(defense.Cover, SuggestedCover(then), SuggestedCover(current)) && coverNow != defense.Cover)
            {
                cover = coverNow;
                defenseChanges.Add(CoverText(coverNow, now));
            }
            bool targetMovingThen = then.TargetMoving;
            bool targetMovingNow = now.TargetMoving || defenderMovedSince || targetMovingThen;
            if (defense.IsMoving == targetMovingThen && targetMovingNow != targetMovingThen)
            {
                defenderMoving = targetMovingNow;
                defenseChanges.Add($"{defenderName} moved: +2 TV");
            }
            // Prone or crouching (stage 21): as the defender's token lies now, where the defense's posture is the one the map
            // filled in (its token as the defense was locked in, or the attack's facts)
            if ((PostureIs(defense, defense.MapPosture) || PostureIs(defense, then.TargetPosture) || PostureIs(defense, current.TargetPosture))
                && !PostureIs(defense, now.TargetPosture))
            {
                isProne = now.TargetPosture == TokenPosture.Prone;
                isCrouching = now.TargetPosture == TokenPosture.Crouching;
                defenseChanges.Add(now.TargetPosture switch
                {
                    TokenPosture.Prone => $"{defenderName} is now prone: +2 TV",
                    TokenPosture.Crouching => $"{defenderName} is now crouching: +2 TV",
                    _ => $"{defenderName} is now standing: no +2 TV for prone or crouching"
                });
            }
        }
        var lightNow = LightRules.Attack(type, now.TargetLight);
        if (MapFilled(defense.LightTV, LightRules.Attack(type, then.TargetLight).Value, LightRules.Attack(type, current.TargetLight).Value)
            && lightNow.Value != defense.LightTV)
        {
            lightTV = lightNow.Value;
            defenseChanges.Add(lightNow.Value == 0 ? "no light modifier now" : $"light now {lightNow.Describe("TV")}");
        }

        if (attackChanges.Count == 0 && defenseChanges.Count == 0)
            return null;
        var resolvedAttack = attack.AtResolution(now, nowCategory, refusal, range, isMoving, attackChanges, defenseChanges);
        var resolvedDefense = defense.AtResolution(cover, defenderMoving, lightTV, isProne, isCrouching);
        return new ExchangeAtResolution(resolvedAttack, resolvedDefense, [.. attackChanges, .. defenseChanges]);
    }

    // Whether the defense's prone/crouching are what the map fills in for a token lying `posture` (MapTargeting.DefenderProne)
    private static bool PostureIs(TargetingDefenderData defense, TokenPosture? posture) =>
        posture is { } p && defense.IsProne == (p == TokenPosture.Prone) && defense.IsCrouching == (p == TokenPosture.Crouching);

    // A value the map filled in: equal to its default from the facts it was built from or the facts read since
    private static bool MapFilled<T>(T value, T fromBuilt, T fromCurrent) =>
        EqualityComparer<T>.Default.Equals(value, fromBuilt) || EqualityComparer<T>.Default.Equals(value, fromCurrent);

    // Why the map calls the exchange off now, or null. A token players aren't shown (a GM-hidden NPC) is never placed for
    // the other side's player, who may read the reason: then it gives no distance
    private static string? Refusal(TargetingAttackerData attack, MapTargetFacts now, RangeCategory? nowCategory,
        string attackerName, string targetName, MapTargetFacts then)
    {
        var type = attack.ActionType;
        bool melee = type == TargetingActionType.MeleeAttack;
        bool hidden = now.AttackerHiddenFromPlayers || now.TargetHiddenFromPlayers;
        var weapon = attack.WeaponName is { Length: > 0 } w ? $"the {w}" : null;
        string? refusal;
        if (!now.HasLineOfSight)
            refusal = MapTargeting.Refusal(type, now, targetName);
        else if (type == TargetingActionType.RangedAttack && nowCategory == RangeCategory.OutOfRange)
            refusal = hidden
                ? $"{targetName} is out of range: beyond {(weapon != null ? $"{weapon}'s" : "the weapon's")} Extreme range."
                : $"{targetName} is out of range: {Meters(now)} m away (Range {now.RangeValue}), beyond " +
                  $"{(weapon != null ? $"{weapon}'s" : "the weapon's")} Extreme range ({attack.WeaponRanges?.Extreme}).";
        else if (melee && !now.InReach(attack.Reach))
            refusal = hidden
                ? $"{targetName} is out of reach: {weapon ?? "a melee attack"} reaches {MeleeReach.Describe(attack.Reach)}."
                : MapTargeting.Refusal(type, now, targetName, reach: attack.Reach, weaponName: attack.WeaponName);
        else if (type == TargetingActionType.Medical && !now.InReach(GameRules.MeleeReach))
            refusal = hidden
                ? $"{targetName} is out of reach: a medical action needs the patient within {MeleeReach.Describe(GameRules.MeleeReach)}."
                : MapTargeting.Refusal(type, now, targetName);
        else
            refusal = null;
        // Out of sight: seen or sensed when the attack was built (by the attacker's own eye), neither now
        if (refusal == null && then.TargetSighting != MapSighting.Unseen && now.TargetSighting == MapSighting.Unseen)
            refusal = $"{attackerName} can't see {targetName} any more.";
        return refusal;
    }

    /// <summary>
    /// Whether a token moved since the facts were taken (stage 19, "moved since"): its middle or elevation is
    /// <see cref="MapMovement.MovingThresholdMeters"/> (0.1 m) or more from where it was, or it has moved that much more
    /// this round (a move away and back). A GM's correction of a token counts too (the map can't tell it from a move).
    /// False when where it was isn't known.
    /// </summary>
    internal static bool MovedSince(MapTokenPlace? then, MapTokenPlace? now)
    {
        if (then is null || now is null)
            return false;
        double dx = now.X - then.X, dy = now.Y - then.Y, dz = now.Elevation - then.Elevation;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz) >= MapMovement.MovingThresholdMeters
               || now.MovedThisRound - then.MovedThisRound >= MapMovement.MovingThresholdMeters;
    }

    /// <summary><see cref="Apply"/> with "moved since" read from the places the facts carry (where the tokens stood when
    /// the map's defaults were filled in).</summary>
    internal static ExchangeAtResolution? Apply(TargetingAttackerData attack, TargetingDefenderData defense, MapTargetFacts now,
        string attackerName, string defenderName) =>
        Apply(attack, defense, now,
            MovedSince(attack.MapFilledFrom?.AttackerPlace, now.AttackerPlace),
            MovedSince(attack.MapFilledFrom?.TargetPlace, now.TargetPlace),
            attackerName, defenderName);

    // The range an attack is shot at for a map category (beyond Extreme: an attack the GM allowed is shot at Extreme)
    private static RangeCategory Filled(RangeCategory category) =>
        category == RangeCategory.OutOfRange ? RangeCategory.Extreme : category;

    // The cover the map suggests for the defender (as MapTargeting.DefenderCover: Full counts as three-quarters)
    private static CoverType SuggestedCover(MapTargetFacts facts) =>
        facts.SuggestedCover == CoverType.Full ? CoverType.ThreeQuarters : facts.SuggestedCover;

    // "cover now half (Goblin in the way)", "cover now three-quarters", "no cover now"
    private static string CoverText(CoverType cover, MapTargetFacts facts) => cover switch
    {
        CoverType.None => "no cover now",
        CoverType.Half => facts.CoverNote.Length > 0 ? $"cover now half {facts.CoverNote}" : "cover now half",
        _ => "cover now three-quarters"
    };

    private static string Meters(MapTargetFacts facts) =>
        facts.Meters.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// Stage 19: the map's facts taken again as each targeted exchange resolves (<see cref="IExchangeResolutionCheck"/>,
/// asked by <see cref="TargetingInteractionManager"/>): reads the table's active scene server-side
/// (<see cref="MapQueries.GetFactsAtResolutionAsync"/>, in a scope of its own, apart from the caller's flow) and applies
/// <see cref="MapResolution"/>. A map that can't be read resolves the exchange as it is.
/// </summary>
public sealed class MapResolutionCheck : IExchangeResolutionCheck
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<MapResolutionCheck> _logger;

    public MapResolutionCheck(IServiceScopeFactory scopes, ILogger<MapResolutionCheck> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<ExchangeResolutionRule?> ReadAsync(TargetingInteraction interaction, TargetingAttackerData attack)
    {
        // Only what the map filled in or refused can change: an attack built without its facts, or fired blind, is as it is
        if (attack.FiredBlind || attack.Map is not { Known: true })
            return null;
        try
        {
            var now = await Detached(async () =>
            {
                await using var scope = _scopes.CreateAsyncScope();
                return scope.ServiceProvider.GetService<MapQueries>() is { } map
                    ? await map.GetFactsAtResolutionAsync(interaction.TableId, interaction.AttackerId, interaction.DefenderId)
                    : MapTargetFacts.Unknown;
            });
            string attackerName = interaction.AttackerName, defenderName = interaction.DefenderName;
            return (a, d) => MapResolution.Apply(a, d, now, attackerName, defenderName);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Reading the map again for exchange {InteractionId} failed; it resolves as it is", interaction.InteractionId);
            return null;
        }
    }

    // Away from the caller's async flow (its HTTP request, its unit of work), as ExchangePayments runs its steps
    private static Task<T> Detached<T>(Func<Task<T>> work)
    {
        if (ExecutionContext.IsFlowSuppressed())
            return Task.Run(work);
        using (ExecutionContext.SuppressFlow())
            return Task.Run(work);
    }
}
