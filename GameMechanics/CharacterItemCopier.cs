using Csla;
using GameMechanics.Effects;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics;

/// <summary>
/// Copies a character's item instances to another character.
/// Item instances live in their own store (<see cref="ICharacterItemDal"/>), not in the
/// character record, so copying a character's DTO does not copy its items.
/// </summary>
internal static class CharacterItemCopier
{
    /// <summary>
    /// Creates a copy of every item owned by <paramref name="sourceCharacterId"/> for
    /// <paramref name="targetCharacterId"/>, keeping equipped state and container nesting.
    /// </summary>
    /// <returns>The new item instances.</returns>
    public static async Task<List<CharacterItem>> CopyItemsAsync(
        ICharacterItemDal itemDal, int sourceCharacterId, int targetCharacterId)
    {
        var sourceItems = await itemDal.GetCharacterItemsAsync(sourceCharacterId);

        // New ids up front so container references can be pointed at the copies
        var idMap = sourceItems.ToDictionary(i => i.Id, _ => Guid.NewGuid());

        var copies = new List<CharacterItem>();
        foreach (var item in sourceItems)
        {
            var copy = new CharacterItem
            {
                Id = idMap[item.Id],
                ItemTemplateId = item.ItemTemplateId,
                OwnerCharacterId = targetCharacterId,
                ContainerItemId = item.ContainerItemId is Guid containerId && idMap.TryGetValue(containerId, out var newContainerId)
                    ? newContainerId
                    : null,
                EquippedSlot = item.EquippedSlot,
                EquippedSlots = item.EquippedSlots?.ToList() ?? [],
                IsEquipped = item.IsEquipped,
                StackSize = item.StackSize,
                CurrentDurability = item.CurrentDurability,
                CustomName = item.CustomName,
                CustomProperties = WithCopiedMagazine(item.CustomProperties, idMap),
                // What it holds of its pools (fuel, a battery, charges), as the original does
                Pools = (item.Pools ?? []).ToDictionary(p => p.Key, p => new ItemPoolLevel { Current = p.Value.Current, AsOfSeconds = p.Value.AsOfSeconds }),
                // And its enchantment (design/POWERS.md "Built (stage 9)"), as the original's: the copy is
                // enchanted too, and plays as its enchantment says
                Enchantment = item.Enchantment == null ? null : DtoCopy.Clone(item.Enchantment)
            };
            copies.Add(await itemDal.AddItemAsync(copy));
        }
        return copies;
    }

    // A copied weapon has the copy of the original's magazine in it, not the original's
    private static string? WithCopiedMagazine(string? customProperties, Dictionary<Guid, Guid> idMap)
    {
        var state = Combat.WeaponAmmoState.FromJson(customProperties);
        if (state.LoadedMagazineId is not { } magazineId)
            return customProperties;
        state.LoadedMagazineId = idMap.TryGetValue(magazineId, out var copyId) ? copyId : null;
        return Combat.WeaponAmmoState.MergeIntoCustomProperties(customProperties, state);
    }

    /// <summary>
    /// Gives <paramref name="characterId"/> the item effects its copied items would have
    /// given had the GM added them (and equipped the equipped ones) on that character:
    /// possession effects for every item, while-equipped effects for equipped items and what's socketed in them.
    /// </summary>
    /// <remarks>
    /// Item effects are stored on the character as effect records tied to the item
    /// instance, and are created by the add/equip actions, not by the item rows. Copying
    /// the rows alone leaves the new character without them. The rules for which effects
    /// apply live in <see cref="ItemEffectService"/>, the same service
    /// <see cref="Items.ItemManagementService"/> uses for add and equip.
    /// The new character must not already carry effects for these items.
    /// </remarks>
    public static async Task ApplyItemEffectsAsync(
        IDataPortal<CharacterEdit> characterPortal,
        ItemEffectService effectService,
        IItemTemplateDal templateDal,
        int characterId,
        IReadOnlyList<CharacterItem> items)
    {
        var templates = new Dictionary<int, ItemTemplate>();
        foreach (var templateId in items.Select(i => i.ItemTemplateId).Distinct())
        {
            try
            {
                templates[templateId] = await templateDal.GetTemplateAsync(templateId);
            }
            catch (NotFoundException)
            {
                // An item whose template is gone has no effect definitions
            }
        }

        // Each item's template is its effective one (design/POWERS.md "Built (stage 9)"): an enchanted copy
        // plays as its enchantment says, its effect and pool among them. The item's own Template is already
        // the effective one (the DAL applied the enchantment when it saved the copy), and the dictionary
        // holds the raw templates: the enchantment is applied to the raw template only - applying it to the
        // effective one would append its effect a second time ("X (enchanted)")
        foreach (var item in items)
        {
            var template = templates.TryGetValue(item.ItemTemplateId, out var known) ? known : item.Template;
            item.Template = template == null ? null : Items.ItemEnchantments.Apply(item, template);
        }

        // Same guard as the add/equip actions: only items with effect definitions matter.
        // Skips loading and re-saving the character when nothing would change.
        var withEffects = items.Where(i => i.Template is { Effects.Count: > 0 }).ToList();
        if (withEffects.Count == 0)
            return;

        // In use: equipped, or socketed in something equipped (design/POWERS.md "Sockets": a gem in a drawn sword)
        var inUse = Items.ItemSockets.InUse(items).Select(i => i.Id).ToHashSet();

        var character = await characterPortal.FetchAsync(characterId);
        foreach (var item in withEffects)
        {
            var template = item.Template!;
            if (inUse.Contains(item.Id))
                await effectService.OnItemAcquiredAndEquippedAsync(character, item, template);
            else
                await effectService.OnItemPickedUpAsync(character, item, template);
        }

        if (character.IsDirty)
            await characterPortal.UpdateAsync(character);
    }
}
