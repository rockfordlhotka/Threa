using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameMechanics.Effects;
using Threa.Dal.Dto;

namespace GameMechanics.Items;

/// <summary>
/// A light item's fuel (design/BATTLE_MAP.md "Carried lights: items and effects (stage 14)"; GAME_RULES
/// "Light Sources"): a torch, a lantern's oil, a flashlight's batteries. The template gives a full item's
/// burn time (<see cref="ItemTemplate.BurnSeconds"/>), the item keeps what's left while its light is off
/// (<see cref="CharacterItem.BurnSeconds"/>). Lighting it makes its toggleable effect expire when the fuel
/// runs out (the effect's own expiry, so the time system and time skips burn it with no machinery of
/// their own); when the effect goes before that (switched off, unequipped, dropped, removed by the GM),
/// the character's save writes back what's left (<see cref="ItemManagementService.WriteBackFuelAsync"/>).
/// Run out, the light goes out: a consumable (a torch) is used up, anything else is empty until the GM
/// sets its burn time (<see cref="ItemManagementService.SetBurnTimeAsync"/>). Only the light
/// <see cref="ItemActivationService"/> lights is the fuel light (<see cref="IsFuelLight"/>).
/// </summary>
public static class ItemFuel
{
    /// <summary>Whether items of <paramref name="template"/> burn fuel.</summary>
    public static bool Burns(ItemTemplate? template) => template?.BurnSeconds is > 0;

    /// <summary>A burnt-out one is used up (one from its stack): a consumable (a torch), not a lantern or flashlight.</summary>
    public static bool UsedUpWhenBurnedOut(ItemTemplate template) => ItemActivationService.IsUsedUp(template);

    /// <summary>The burn time an item has while its light is off (a full one's when it has none of its own).</summary>
    public static int Stored(CharacterItem item, ItemTemplate template) =>
        Math.Max(0, item.BurnSeconds ?? template.BurnSeconds ?? 0);

    /// <summary>The most burn time an item may have: 10,000,000 minutes (about 19 years), well inside an int of seconds.</summary>
    public const int MaxBurnMinutes = 10_000_000;

    /// <summary>The most burn time an item may have, in seconds.</summary>
    public const int MaxBurnSeconds = MaxBurnMinutes * 60;

    /// <summary>
    /// The key <see cref="ItemActivationService"/> sets in the state of the light it lights on a fuel item
    /// (true): only that effect burns the item's fuel, not another timed light from the item (an On Use
    /// flare).
    /// </summary>
    public const string FuelKey = "BurnsFuel";

    /// <summary><paramref name="behaviorState"/> marked as burning its item's fuel (<see cref="FuelKey"/>), every other key kept.</summary>
    public static string MarkFuelLight(string? behaviorState)
    {
        JsonObject state;
        try
        {
            state = string.IsNullOrWhiteSpace(behaviorState) ? [] : JsonNode.Parse(behaviorState) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            state = [];
        }
        state[FuelKey] = true;
        return state.ToJsonString();
    }

    /// <summary>
    /// Whether <paramref name="effect"/> is the light an item's fuel burns: from an item, timed, giving a
    /// light, and marked so when it was lit (<see cref="FuelKey"/>).
    /// </summary>
    public static bool IsFuelLight(EffectRecord effect) =>
        effect.SourceItemId.HasValue && effect.ExpiresAtEpochSeconds.HasValue && IsMarked(effect.BehaviorState)
        && EffectLights.Of(effect.BehaviorState) != null;

    private static bool IsMarked(string? behaviorState)
    {
        if (string.IsNullOrWhiteSpace(behaviorState) || !behaviorState.Contains(FuelKey, StringComparison.Ordinal))
            return false;
        try
        {
            return JsonNode.Parse(behaviorState) is JsonObject state && state[FuelKey] is JsonValue value
                && value.TryGetValue<bool>(out var marked) && marked;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// When a lit fuel light's fuel runs out: its expiry, or when a power drains a battery too (stage 3d) and may end it sooner,
    /// the fuel's own end (<see cref="ItemPowers.Drain.OwnExpiry"/>).
    /// </summary>
    public static long? FuelRunsOut(EffectRecord effect) =>
        ItemPowers.DrainOf(effect.BehaviorState)?.OwnExpiry ?? effect.ExpiresAtEpochSeconds;

    /// <summary>The item's lit fuel light on <paramref name="effects"/> (<see cref="IsFuelLight"/>), or null.</summary>
    public static EffectRecord? LitEffect(IEnumerable<EffectRecord> effects, Guid itemId) =>
        effects.FirstOrDefault(e => e.SourceItemId == itemId && e.IsActive && IsFuelLight(e));

    /// <summary>
    /// The burn time the item has now: what its lit effect has left (by the character's clock), or what
    /// it keeps while off; null when it doesn't burn fuel.
    /// </summary>
    public static long? Remaining(CharacterItem item, ItemTemplate? template, CharacterEdit? character)
    {
        if (template == null || !Burns(template))
            return null;
        if (character != null && LitEffect(character.Effects, item.Id) is { } lit && FuelRunsOut(lit) is { } expires)
            return Math.Max(0, expires - character.CurrentGameTimeSeconds);
        return Stored(item, template);
    }

    /// <summary>"1 h 20 min", "45 min", "30 s", "empty".</summary>
    public static string Describe(long seconds)
    {
        if (seconds <= 0)
            return "empty";
        var hours = seconds / 3600;
        var minutes = seconds % 3600 / 60;
        var rest = seconds % 60;
        if (hours > 0)
            return minutes > 0 ? $"{hours.ToString(CultureInfo.InvariantCulture)} h {minutes.ToString(CultureInfo.InvariantCulture)} min" : $"{hours.ToString(CultureInfo.InvariantCulture)} h";
        if (minutes > 0)
            return $"{minutes.ToString(CultureInfo.InvariantCulture)} min";
        return $"{rest.ToString(CultureInfo.InvariantCulture)} s";
    }

    /// <summary>A light that burned an item's fuel and went out: the item, and when its fuel was to run out.</summary>
    public sealed record EndedLight(Guid ItemId, long ExpiresAt);

    /// <summary>
    /// Of the effects removed from a character since it was loaded (<see cref="EffectList.Removed"/>:
    /// switched off, unequipped, dropped, removed by the GM, or run out), the fuel lights
    /// (<see cref="IsFuelLight"/>). <see cref="ItemManagementService.WriteBackFuelAsync"/> writes their
    /// items' fuel back.
    /// </summary>
    public static IReadOnlyList<EndedLight> Ended(IEnumerable<EffectRecord> removed) =>
        removed
            .Where(IsFuelLight)
            .Select(e => new EndedLight(e.SourceItemId!.Value, FuelRunsOut(e)!.Value))
            .ToList();
}
