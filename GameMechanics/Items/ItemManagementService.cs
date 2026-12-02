using Csla;
using GameMechanics.Combat;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Items;

/// <summary>
/// Result of an item operation that may be blocked.
/// </summary>
public class ItemOperationResult
{
  /// <summary>
  /// Whether the operation succeeded.
  /// </summary>
  public bool Success { get; set; }

  /// <summary>
  /// Error message if the operation failed.
  /// </summary>
  public string? ErrorMessage { get; set; }

  /// <summary>
  /// The item that was operated on.
  /// </summary>
  public CharacterItem? Item { get; set; }

  public static ItemOperationResult Succeeded(CharacterItem? item = null) =>
    new() { Success = true, Item = item };

  public static ItemOperationResult Failed(string message) =>
    new() { Success = false, ErrorMessage = message };
}

/// <summary>
/// High-level service for managing character items.
/// Coordinates between the DAL and the effect system to ensure
/// item effects are properly applied/removed during item operations.
/// </summary>
/// <remarks>
/// The one way pages change a character's items: every operation checks that the caller may
/// change the character (<see cref="Security.AccessChecks"/>, the rule the character's own
/// business object uses) and that the item belongs to it.
/// </remarks>
public class ItemManagementService
{
  /// <summary>Shown when the caller may not change the character's items.</summary>
  public const string NotAllowedMessage = "You can't change this character's items.";

  private readonly ICharacterItemDal _itemDal;
  private readonly IItemTemplateDal _templateDal;
  private readonly Effects.ItemEffectService _effectService;
  private readonly AmmoCompatibilityValidator _ammoValidator;
  private readonly ApplicationContext _applicationContext;
  private readonly IUnitOfWork _unitOfWork;

  public ItemManagementService(
    ICharacterItemDal itemDal,
    IItemTemplateDal templateDal,
    Effects.ItemEffectService effectService,
    ApplicationContext applicationContext,
    IUnitOfWork unitOfWork)
  {
    _itemDal = itemDal;
    _templateDal = templateDal;
    _effectService = effectService;
    _ammoValidator = new AmmoCompatibilityValidator();
    _applicationContext = applicationContext;
    _unitOfWork = unitOfWork;
  }

  /// <summary>
  /// Why the caller may not change <paramref name="item"/> (stored copy) of character
  /// <paramref name="characterId"/>, or null when it may.
  /// </summary>
  private async Task<string?> RefusalAsync(int characterId, CharacterItem? item = null)
  {
    if (item != null && item.OwnerCharacterId != characterId)
      return "That item doesn't belong to this character.";
    if (!await Security.AccessChecks.CanAccessCharacterAsync(_applicationContext, characterId, write: true))
      return NotAllowedMessage;
    return null;
  }

  /// <summary>
  /// Changes what an item holds or how much of it there is: its stack size, durability, name and
  /// custom properties (e.g. loaded ammo). Who owns it, whether it's equipped and which container
  /// it's in stay as stored; those change only through the operations that apply curses and item
  /// effects (equip, unequip, move, remove, transfer). A stack size below 1 uses the item up
  /// (deleted), which an equipped item can't be.
  /// </summary>
  /// <param name="characterId">The character that owns the item.</param>
  /// <param name="item">The item with its new values.</param>
  public async Task<ItemOperationResult> UpdateItemAsync(int characterId, CharacterItem item)
  {
    try
    {
      return await _unitOfWork.RunAsync(async () =>
      {
        var stored = await _itemDal.GetItemAsync(item.Id);
        if (await RefusalAsync(characterId, stored) is { } refusal)
          return ItemOperationResult.Failed(refusal);

        if (item.StackSize < 1)
        {
          if (stored.IsEquipped)
            return ItemOperationResult.Failed("Unequip the item before using it up.");
          await _itemDal.DeleteItemAsync(stored.Id);
          stored.StackSize = 0;
          return ItemOperationResult.Succeeded(stored);
        }

        stored.StackSize = item.StackSize;
        stored.CurrentDurability = item.CurrentDurability;
        stored.CustomName = item.CustomName;
        stored.CustomProperties = item.CustomProperties;
        var updated = await _itemDal.UpdateItemAsync(stored);
        return ItemOperationResult.Succeeded(updated);
      });
    }
    catch (NotFoundException)
    {
      return ItemOperationResult.Failed("That item no longer exists.");
    }
  }

  /// <summary>
  /// Adds a new item to a character's inventory and applies any possession-triggered effects.
  /// </summary>
  /// <param name="character">The character receiving the item.</param>
  /// <param name="item">The item to add.</param>
  /// <returns>Result of the operation.</returns>
  public async Task<ItemOperationResult> AddItemToInventoryAsync(
    CharacterEdit character,
    CharacterItem item)
  {
    try
    {
      if (item.OwnerCharacterId != character.Id)
        return ItemOperationResult.Failed("That item doesn't belong to this character.");
      if (await RefusalAsync(character.Id) is { } refusal)
        return ItemOperationResult.Failed(refusal);

      // Get the template to check for effects
      var template = await _templateDal.GetTemplateAsync(item.ItemTemplateId);
      item.Template = template;

      // Add to DAL
      var addedItem = await _itemDal.AddItemAsync(item);

      // Apply possession effects (WhilePossessed, OnPickup)
      if (template.Effects.Count > 0)
      {
        var effectResult = await _effectService.OnItemPickedUpAsync(character, addedItem, template);
        if (!effectResult.Success)
        {
          // Effects failed but item was added - log warning but don't fail
          // The item is in inventory but effects may not be applied
        }
      }

      return ItemOperationResult.Succeeded(addedItem);
    }
    catch (Exception ex)
    {
      return ItemOperationResult.Failed($"Failed to add item: {ex.Message}");
    }
  }

  /// <summary>
  /// Equips an item from inventory to a slot (or slots for multi-slot items).
  /// Applies equip-triggered effects and handles curse blocking.
  /// </summary>
  /// <param name="character">The character equipping the item.</param>
  /// <param name="itemId">The item to equip.</param>
  /// <param name="chosenSlot">
  /// The slot chosen by the player. Required when the template has multiple chooseable slots
  /// (OccupiesAllSlots=false and EquipmentSlots.Count &gt; 1). Ignored when OccupiesAllSlots=true
  /// or there is only one valid slot.
  /// </param>
  /// <returns>Result of the operation.</returns>
  public async Task<ItemOperationResult> EquipItemAsync(
    CharacterEdit character,
    Guid itemId,
    EquipmentSlot? chosenSlot = null)
  {
    try
    {
      var item = await _itemDal.GetItemAsync(itemId);
      if (item == null)
        return ItemOperationResult.Failed("Item not found.");
      if (await RefusalAsync(character.Id, item) is { } refusal)
        return ItemOperationResult.Failed(refusal);

      // Check if item is in a container - must be in direct inventory to equip
      if (item.ContainerItemId.HasValue)
        return ItemOperationResult.Failed("Item must be removed from container before equipping.");

      // Get template for effects (DAL already normalizes EquipmentSlots)
      var template = await _templateDal.GetTemplateAsync(item.ItemTemplateId);

      // Determine target slots
      List<EquipmentSlot> targetSlots;
      if (template.OccupiesAllSlots || template.EquipmentSlots.Count <= 1)
      {
        // Use all template slots (or the single defined slot)
        targetSlots = template.EquipmentSlots.Count > 0
          ? template.EquipmentSlots
          : (chosenSlot.HasValue
              ? [chosenSlot.Value]
              : []);
      }
      else
      {
        // Player must choose one slot from the available list
        if (!chosenSlot.HasValue)
          return ItemOperationResult.Failed("A specific slot must be chosen for this item.");
        if (!template.EquipmentSlots.Contains(chosenSlot.Value))
          return ItemOperationResult.Failed($"This item cannot be equipped in the {chosenSlot.Value.GetDisplayName()} slot.");
        targetSlots = [chosenSlot.Value];
      }

      if (targetSlots.Count == 0)
        return ItemOperationResult.Failed("This item has no valid equipment slots.");

      // Check for implant requirements
      if (targetSlots.Any(s => s.IsImplant()))
      {
        // TODO: Check for surgery requirements
        // For now, just allow implant equipping
      }

      // Equip in DAL (handles unequipping existing items in those slots)
      await _itemDal.EquipItemAsync(itemId, targetSlots);

      // Apply equip effects (WhileEquipped)
      if (template.Effects.Count > 0)
      {
        await _effectService.OnItemEquippedAsync(character, item, template);
      }

      item.IsEquipped = true;
      item.EquippedSlot = targetSlots[0];
      item.EquippedSlots = targetSlots;
      return ItemOperationResult.Succeeded(item);
    }
    catch (Exception ex)
    {
      return ItemOperationResult.Failed($"Failed to equip item: {ex.Message}");
    }
  }

  /// <summary>
  /// Unequips an item, moving it to inventory.
  /// Checks for curse blocking and removes equip-triggered effects.
  /// </summary>
  /// <param name="character">The character unequipping the item.</param>
  /// <param name="itemId">The item to unequip.</param>
  /// <returns>Result of the operation.</returns>
  public async Task<ItemOperationResult> UnequipItemAsync(
    CharacterEdit character,
    Guid itemId)
  {
    try
    {
      var item = await _itemDal.GetItemAsync(itemId);
      if (item == null)
        return ItemOperationResult.Failed("Item not found.");

      if (await RefusalAsync(character.Id, item) is { } refusal)
        return ItemOperationResult.Failed(refusal);
      if (!item.IsEquipped)
        return ItemOperationResult.Failed("Item is not equipped.");

      // Check for curse blocking
      var curseCheck = _effectService.CanUnequipItem(character, itemId);
      if (!curseCheck.IsAllowed)
        return ItemOperationResult.Failed(curseCheck.BlockReason!);

      // Check for implant removal requirements
      if (item.EquippedSlot.IsImplant() || item.EquippedSlots.Any(s => s.IsImplant()))
      {
        // TODO: Check for surgery requirements
        // For now, just allow implant removal
      }

      // Remove equip effects (but keep possession effects)
      _effectService.OnItemUnequipped(character, itemId);

      // Unequip in DAL
      await _itemDal.UnequipItemAsync(itemId);

      item.IsEquipped = false;
      item.EquippedSlot = EquipmentSlot.None;
      item.EquippedSlots = [];
      return ItemOperationResult.Succeeded(item);
    }
    catch (Exception ex)
    {
      return ItemOperationResult.Failed($"Failed to unequip item: {ex.Message}");
    }
  }

  /// <summary>
  /// Removes an item from a character's inventory (drop, sell, transfer).
  /// Checks for curse blocking and removes all item effects.
  /// </summary>
  /// <param name="character">The character losing the item.</param>
  /// <param name="itemId">The item to remove.</param>
  /// <returns>Result of the operation.</returns>
  public async Task<ItemOperationResult> RemoveItemFromInventoryAsync(
    CharacterEdit character,
    Guid itemId)
  {
    try
    {
      var item = await _itemDal.GetItemAsync(itemId);
      if (item == null)
        return ItemOperationResult.Failed("Item not found.");

      if (await RefusalAsync(character.Id, item) is { } refusal)
        return ItemOperationResult.Failed(refusal);

      // Check for curse blocking (both equip and possession curses)
      var curseCheck = _effectService.CanDropItem(character, itemId);
      if (!curseCheck.IsAllowed)
        return ItemOperationResult.Failed(curseCheck.BlockReason!);

      // If equipped, also check unequip curse
      if (item.IsEquipped)
      {
        var unequipCheck = _effectService.CanUnequipItem(character, itemId);
        if (!unequipCheck.IsAllowed)
          return ItemOperationResult.Failed(unequipCheck.BlockReason!);
      }

      // Remove all effects from this item
      _effectService.OnItemDropped(character, itemId);

      // Delete from DAL
      await _itemDal.DeleteItemAsync(itemId);

      return ItemOperationResult.Succeeded(item);
    }
    catch (Exception ex)
    {
      return ItemOperationResult.Failed($"Failed to remove item: {ex.Message}");
    }
  }

  /// <summary>
  /// Transfers an item from one character to another.
  /// </summary>
  /// <param name="fromCharacter">The character giving the item.</param>
  /// <param name="toCharacter">The character receiving the item.</param>
  /// <param name="itemId">The item to transfer.</param>
  /// <returns>Result of the operation.</returns>
  public async Task<ItemOperationResult> TransferItemAsync(
    CharacterEdit fromCharacter,
    CharacterEdit toCharacter,
    Guid itemId)
  {
    try
    {
      var item = await _itemDal.GetItemAsync(itemId);
      if (item == null)
        return ItemOperationResult.Failed("Item not found.");

      if (await RefusalAsync(fromCharacter.Id, item) is { } refusal)
        return ItemOperationResult.Failed(refusal);
      if (await RefusalAsync(toCharacter.Id) is { } toRefusal)
        return ItemOperationResult.Failed(toRefusal);

      // Check curse blocking on source character
      var curseCheck = _effectService.CanDropItem(fromCharacter, itemId);
      if (!curseCheck.IsAllowed)
        return ItemOperationResult.Failed(curseCheck.BlockReason!);

      if (item.IsEquipped)
      {
        var unequipCheck = _effectService.CanUnequipItem(fromCharacter, itemId);
        if (!unequipCheck.IsAllowed)
          return ItemOperationResult.Failed(unequipCheck.BlockReason!);
      }

      // Remove effects from source
      _effectService.OnItemDropped(fromCharacter, itemId);

      // Get template for applying effects to recipient
      var template = await _templateDal.GetTemplateAsync(item.ItemTemplateId);

      // Update item ownership
      item.OwnerCharacterId = toCharacter.Id;
      item.IsEquipped = false;
      item.EquippedSlot = EquipmentSlot.None;
      item.EquippedSlots = [];
      item.ContainerItemId = null;
      await _itemDal.UpdateItemAsync(item);

      // Apply effects to recipient
      if (template.Effects.Count > 0)
      {
        await _effectService.OnItemPickedUpAsync(toCharacter, item, template);
      }

      return ItemOperationResult.Succeeded(item);
    }
    catch (Exception ex)
    {
      return ItemOperationResult.Failed($"Failed to transfer item: {ex.Message}");
    }
  }

  /// <summary>
  /// Moves an item into or out of a container.
  /// Validates ammo compatibility when moving ammo into an AmmoContainer.
  /// </summary>
  /// <param name="character">The character owning the items.</param>
  /// <param name="itemId">The item to move.</param>
  /// <param name="containerItemId">The container to move into (null for direct inventory).</param>
  /// <returns>Result of the operation.</returns>
  public async Task<ItemOperationResult> MoveToContainerAsync(
    CharacterEdit character,
    Guid itemId,
    Guid? containerItemId)
  {
    try
    {
      var item = await _itemDal.GetItemAsync(itemId);
      if (item == null)
        return ItemOperationResult.Failed("Item not found.");

      if (await RefusalAsync(character.Id, item) is { } refusal)
        return ItemOperationResult.Failed(refusal);
      // Checked before anything changes (the unequip below)
      if (containerItemId.HasValue
          && (await _itemDal.GetItemAsync(containerItemId.Value)).OwnerCharacterId != character.Id)
        return ItemOperationResult.Failed("That container doesn't belong to this character.");

      // If item is equipped, need to unequip first
      if (item.IsEquipped && containerItemId.HasValue)
      {
        var unequipResult = await UnequipItemAsync(character, itemId);
        if (!unequipResult.Success)
          return unequipResult;
      }

      // Validate ammo compatibility if moving into an AmmoContainer
      if (containerItemId.HasValue)
      {
        var containerItem = await _itemDal.GetItemAsync(containerItemId.Value);

        if (containerItem != null)
        {
          var containerTemplate = await _templateDal.GetTemplateAsync(containerItem.ItemTemplateId);

          // AmmoContainers (magazines, quivers, etc.) cannot receive items via drag-and-drop.
          // They must be loaded using the Reload button which properly tracks rounds and time.
          if (containerTemplate.ItemType == ItemType.AmmoContainer)
          {
            return ItemOperationResult.Failed(
              "Ammo containers must be loaded using the Reload button. " +
              "Select the magazine/quiver and click Reload.");
          }

          // Validate skill chip slot rules for implant containers
          if (containerTemplate.MaxChipSlots.HasValue)
          {
            // Only SkillChip items allowed in Skillwire implants
            var itemToMove = await _templateDal.GetTemplateAsync(item.ItemTemplateId);
            if (itemToMove.ItemType != ItemType.SkillChip)
              return ItemOperationResult.Failed(
                "Only skill chips can be loaded into a Skillwire implant.");

            // Count current chips and check against slot limit
            var existingChips = await _itemDal.GetContainerContentsAsync(containerItemId.Value);
            if (existingChips.Count >= containerTemplate.MaxChipSlots.Value)
              return ItemOperationResult.Failed(
                $"This Skillwire is full ({containerTemplate.MaxChipSlots.Value} chip slots used).");
          }
        }
      }

      await _itemDal.MoveToContainerAsync(itemId, containerItemId);
      item.ContainerItemId = containerItemId;

      return ItemOperationResult.Succeeded(item);
    }
    catch (Exception ex)
    {
      return ItemOperationResult.Failed($"Failed to move item: {ex.Message}");
    }
  }

  /// <summary>
  /// Uses a consumable item, applying its effects.
  /// </summary>
  /// <param name="character">The character using the item.</param>
  /// <param name="itemId">The item to use.</param>
  /// <returns>Result of the operation.</returns>
  public async Task<ItemOperationResult> UseItemAsync(
    CharacterEdit character,
    Guid itemId)
  {
    try
    {
      var item = await _itemDal.GetItemAsync(itemId);
      if (item == null)
        return ItemOperationResult.Failed("Item not found.");

      if (await RefusalAsync(character.Id, item) is { } refusal)
        return ItemOperationResult.Failed(refusal);

      var template = await _templateDal.GetTemplateAsync(item.ItemTemplateId);

      // Check if item is usable
      if (template.ItemType != ItemType.Consumable)
        return ItemOperationResult.Failed("This item cannot be used.");

      // Apply OnUse effects
      foreach (var effectDef in template.Effects)
      {
        if (effectDef.IsActive && effectDef.Trigger == ItemEffectTrigger.OnUse)
        {
          // Create the effect - OnUse effects typically have a duration
          // and don't need to track the source item since the item is consumed
          // TODO: Create and apply the effect
        }
      }

      // Reduce stack or remove item
      if (item.StackSize > 1)
      {
        item.StackSize--;
        await _itemDal.UpdateItemAsync(item);
      }
      else
      {
        await _itemDal.DeleteItemAsync(itemId);
      }

      return ItemOperationResult.Succeeded(item);
    }
    catch (Exception ex)
    {
      return ItemOperationResult.Failed($"Failed to use item: {ex.Message}");
    }
  }

  /// <summary>
  /// Checks if an item can be equipped (not blocked by curses).
  /// </summary>
  public bool CanEquipItem(CharacterEdit character, Guid itemId)
  {
    // Equipping is generally allowed unless there's some other restriction
    // The main restrictions are on unequipping
    return true;
  }

  /// <summary>
  /// Checks if an item can be unequipped.
  /// </summary>
  public bool CanUnequipItem(CharacterEdit character, Guid itemId)
  {
    return _effectService.CanUnequipItem(character, itemId).IsAllowed;
  }

  /// <summary>
  /// Checks if an item can be dropped or transferred.
  /// </summary>
  public bool CanDropItem(CharacterEdit character, Guid itemId)
  {
    return _effectService.CanDropItem(character, itemId).IsAllowed;
  }

  /// <summary>
  /// Gets the reason an item cannot be unequipped, if any.
  /// </summary>
  public string? GetUnequipBlockReason(CharacterEdit character, Guid itemId)
  {
    var check = _effectService.CanUnequipItem(character, itemId);
    return check.IsAllowed ? null : check.BlockReason;
  }

  /// <summary>
  /// Gets the reason an item cannot be dropped, if any.
  /// </summary>
  public string? GetDropBlockReason(CharacterEdit character, Guid itemId)
  {
    var check = _effectService.CanDropItem(character, itemId);
    return check.IsAllowed ? null : check.BlockReason;
  }

}
