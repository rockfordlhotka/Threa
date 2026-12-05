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
  /// Changes what an item holds or how much of it there is: its stack size and custom properties
  /// (e.g. loaded ammo). Everything else stays as stored (a page's older copy can't undo a rename
  /// or a durability change made elsewhere); who owns it, whether it's equipped and which container
  /// it's in those change only through the operations that apply curses and item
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
        stored.CustomProperties = item.CustomProperties;
        var updated = await _itemDal.UpdateItemAsync(stored);
        return ItemOperationResult.Succeeded(updated);
      });
    }
    catch (NotFoundException)
    {
      return ItemOperationResult.Failed("That item no longer exists.");
    }
    catch (Exception)
    {
      return ItemOperationResult.Failed("Failed to update item.");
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
      return ItemOperationResult.Failed("Failed to add item.");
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

      var targetSlots = EquipmentRules.TargetSlots(template, chosenSlot, out var slotRefusal);
      if (targetSlots == null)
        return ItemOperationResult.Failed(slotRefusal!);

      // Check for implant requirements
      if (targetSlots.Any(s => s.IsImplant()))
      {
        // TODO: Check for surgery requirements
        // For now, just allow implant equipping
      }

      // Whatever holds those slots comes off (not a cursed item) and the item goes on, all or
      // nothing: the slots are read inside the unit, so an equip landing meanwhile is taken off too
      List<CharacterItem> displaced = [];
      string? swapRefusal = null;
      await _unitOfWork.RunAsync(async () =>
      {
        displaced = (await _itemDal.GetEquippedItemsAsync(character.Id))
          .Where(i => i.Id != itemId && (targetSlots.Contains(i.EquippedSlot) || i.EquippedSlots.Any(targetSlots.Contains)))
          .ToList();
        foreach (var other in displaced)
        {
          var curse = _effectService.CanUnequipItem(character, other.Id);
          if (!curse.IsAllowed)
          {
            swapRefusal = $"Can't swap out {other.CustomName ?? other.Template?.Name ?? "the item there"}: {curse.BlockReason}";
            return;
          }
        }
        foreach (var other in displaced)
          await _itemDal.UnequipItemAsync(other.Id);
        await _itemDal.EquipItemAsync(itemId, targetSlots);
      });
      if (swapRefusal != null)
        return ItemOperationResult.Failed(swapRefusal);
      // Their equip effects end
      foreach (var other in displaced)
        _effectService.OnItemUnequipped(character, other.Id);

      // Apply equip effects (WhileEquipped); an item moving to another slot already has them
      if (template.Effects.Count > 0 && !item.IsEquipped)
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
      return ItemOperationResult.Failed("Failed to equip item.");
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
      return ItemOperationResult.Failed("Failed to unequip item.");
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
      return ItemOperationResult.Failed("Failed to remove item.");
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
      return ItemOperationResult.Failed("Failed to transfer item.");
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
      // The target is checked before anything changes (the unequip below): one of this
      // character's containers that takes this item
      if (containerItemId.HasValue)
      {
        var containerItem = await _itemDal.GetItemAsync(containerItemId.Value);
        if (containerItem.OwnerCharacterId != character.Id)
          return ItemOperationResult.Failed("That container doesn't belong to this character.");

        var containerTemplate = await _templateDal.GetTemplateAsync(containerItem.ItemTemplateId);
        if (!ContainerRules.IsContainer(containerTemplate))
          return ItemOperationResult.Failed($"{containerItem.CustomName ?? containerTemplate.Name} isn't a container.");
        if (await IsInsideAsync(containerItem, itemId))
          return ItemOperationResult.Failed("An item can't go inside itself or something it holds.");

        // Skill chips go into a Skillwire (an implant, checked below), not a bag: nesting is for bags
        if (!containerTemplate.MaxChipSlots.HasValue)
        {
          var itemTemplate = await _templateDal.GetTemplateAsync(item.ItemTemplateId);
          var holdsAnything = ContainerRules.IsContainer(itemTemplate)
            && (await _itemDal.GetContainerContentsAsync(itemId)).Count > 0;
          if (ContainerRules.NestingRefusal(containerItem, itemTemplate, holdsAnything) is { } nestingRefusal)
            return ItemOperationResult.Failed(nestingRefusal);
        }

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

      // An equipped item comes off first (curses and its equip effects), then moves: all or nothing
      return await _unitOfWork.RunAsync(async () =>
      {
        if (item.IsEquipped && containerItemId.HasValue)
        {
          var unequipResult = await UnequipItemAsync(character, itemId);
          if (!unequipResult.Success)
            return unequipResult;
        }

        await _itemDal.MoveToContainerAsync(itemId, containerItemId);
        item.ContainerItemId = containerItemId;
        if (containerItemId.HasValue)
        {
          item.IsEquipped = false;
          item.EquippedSlot = EquipmentSlot.None;
          item.EquippedSlots = [];
        }
        return ItemOperationResult.Succeeded(item);
      });
    }
    catch (Exception ex)
    {
      return ItemOperationResult.Failed("Failed to move item.");
    }
  }

  /// <summary>
  /// Whether <paramref name="container"/> is the item <paramref name="itemId"/> or anything inside
  /// it (following the container chain up), so moving the item in would make a loop.
  /// </summary>
  private async Task<bool> IsInsideAsync(CharacterItem container, Guid itemId)
  {
    var current = container;
    for (int depth = 0; depth < 100; depth++)
    {
      if (current.Id == itemId)
        return true;
      if (current.ContainerItemId is not { } parent)
        return false;
      current = await _itemDal.GetItemAsync(parent);
    }
    return true; // a chain this long is already a loop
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
