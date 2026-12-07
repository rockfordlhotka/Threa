using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using GameMechanics.Effects;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Items;

/// <summary>
/// A light item's fuel (design/BATTLE_MAP.md "Carried lights: items and effects (stage 14)"; GAME_RULES
/// "Light Sources"): a torch, a lantern's oil, a flashlight's batteries. The template gives a full item's
/// burn time (<see cref="ItemTemplate.BurnSeconds"/>), the item keeps what's left while its light is off
/// (<see cref="CharacterItem.BurnSeconds"/>). Lighting it makes its toggleable effect expire when the fuel
/// runs out (the effect's own expiry, so the time system and time skips burn it with no machinery of
/// their own); when the effect goes before that (switched off, unequipped, dropped, removed by the GM),
/// the character's save writes back what's left (<see cref="WriteBackAsync"/>). Run out, the light goes
/// out: a consumable (a torch) is used up, anything else is empty until the GM sets its burn time.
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

    /// <summary>The item's lit effect on <paramref name="effects"/> (a light from it that is timed), or null.</summary>
    public static EffectRecord? LitEffect(IEnumerable<EffectRecord> effects, Guid itemId) =>
        effects.FirstOrDefault(e => e.SourceItemId == itemId && e.ExpiresAtEpochSeconds.HasValue && EffectLights.Of(e) != null);

    /// <summary>
    /// The burn time the item has now: what its lit effect has left (by the character's clock), or what
    /// it keeps while off; null when it doesn't burn fuel.
    /// </summary>
    public static long? Remaining(CharacterItem item, ItemTemplate? template, CharacterEdit? character)
    {
        if (template == null || !Burns(template))
            return null;
        if (character != null && LitEffect(character.Effects, item.Id) is { ExpiresAtEpochSeconds: { } expires })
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
    /// switched off, unequipped, dropped, removed by the GM, or run out), the timed lights from items.
    /// </summary>
    public static IReadOnlyList<EndedLight> Ended(IEnumerable<EffectRecord> removed) =>
        removed
            .Where(e => e.SourceItemId.HasValue && e.ExpiresAtEpochSeconds.HasValue && EffectLights.Of(e.BehaviorState) != null)
            .Select(e => new EndedLight(e.SourceItemId!.Value, e.ExpiresAtEpochSeconds!.Value))
            .ToList();

    /// <summary>
    /// Writes back the fuel of the items whose lights went out (<paramref name="ended"/>, from
    /// <see cref="Ended"/>), at the character's clock <paramref name="now"/>: what each effect had left;
    /// one that ran out burnt the item out (a consumable is used up: one from its stack, or the item
    /// deleted with the last; anything else is left empty). An item that is gone, or doesn't burn fuel,
    /// is left alone. Run inside the character's save (its unit of work).
    /// </summary>
    /// <returns>What happened, for the log ("Torch burned out").</returns>
    public static async Task<IReadOnlyList<string>> WriteBackAsync(IReadOnlyList<EndedLight> ended, long now, ICharacterItemDal itemDal)
    {
        var notes = new List<string>();
        foreach (var effect in ended)
        {
            CharacterItem item;
            try
            {
                item = await itemDal.GetItemAsync(effect.ItemId);
            }
            catch (NotFoundException)
            {
                continue;
            }
            if (item.Template is not { } template || !Burns(template))
                continue;
            var left = (int)Math.Clamp(effect.ExpiresAt - now, 0, int.MaxValue);
            var name = item.CustomName ?? template.Name;
            if (left > 0)
            {
                await itemDal.SetBurnSecondsAsync(item.Id, left);
                continue;
            }
            if (UsedUpWhenBurnedOut(template))
            {
                if (item.StackSize > 1)
                {
                    // The next one in the stack is a full one
                    item.StackSize -= 1;
                    item.BurnSeconds = null;
                    await itemDal.UpdateItemAsync(item);
                }
                else
                {
                    await itemDal.DeleteItemAsync(item.Id);
                }
                notes.Add($"{name} burned out and is used up");
            }
            else
            {
                await itemDal.SetBurnSecondsAsync(item.Id, 0);
                notes.Add($"{name} ran out");
            }
        }
        return notes;
    }
}
