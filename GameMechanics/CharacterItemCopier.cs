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
                CustomProperties = item.CustomProperties
            };
            copies.Add(await itemDal.AddItemAsync(copy));
        }
        return copies;
    }
}
