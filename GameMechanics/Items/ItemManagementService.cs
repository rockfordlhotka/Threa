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
  private readonly IDataPortal<CharacterEdit> _characterPortal;

  public ItemManagementService(
    ICharacterItemDal itemDal,
    IItemTemplateDal templateDal,
    Effects.ItemEffectService effectService,
    ApplicationContext applicationContext,
    IUnitOfWork unitOfWork,
    IDataPortal<CharacterEdit> characterPortal)
  {
    _itemDal = itemDal;
    _templateDal = templateDal;
    _effectService = effectService;
    _ammoValidator = new AmmoCompatibilityValidator();
    _applicationContext = applicationContext;
    _unitOfWork = unitOfWork;
    _characterPortal = characterPortal;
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
  /// Sets a light item's burn time (design/BATTLE_MAP.md stage 14: refilling a lantern, new batteries),
  /// in game seconds (0 to <see cref="ItemFuel.MaxBurnSeconds"/>; more than a full item's is allowed).
  /// Lit, its fuel light lasts that long from the character's clock instead (0: it goes out now, burnt
  /// out, when <paramref name="character"/> is saved). Unlit, 0 burns it out at once as running out does
  /// (<see cref="BurnOutAsync"/>: a consumable is used up, one from its stack; anything else is empty).
  /// <paramref name="character"/> is the item's owner, loaded by the caller, who saves it afterwards
  /// when it changed (in the same unit of work).
  /// </summary>
  public async Task<ItemOperationResult> SetBurnTimeAsync(CharacterEdit character, Guid itemId, int seconds)
  {
    if (seconds < 0)
      return ItemOperationResult.Failed("A burn time can't be less than 0.");
    if (seconds > ItemFuel.MaxBurnSeconds)
      return ItemOperationResult.Failed($"A burn time can be at most {ItemFuel.MaxBurnMinutes:N0} minutes.");
    try
    {
      return await _unitOfWork.RunAsync(async () =>
      {
        var item = await _itemDal.GetItemAsync(itemId);
        if (await RefusalAsync(character.Id, item) is { } refusal)
          return ItemOperationResult.Failed(refusal);
        var name = item.CustomName ?? item.Template?.Name ?? "That item";
        if (!ItemFuel.Burns(item.Template))
          return ItemOperationResult.Failed($"{name} doesn't burn out (its item sets no burn time).");
        if (ItemFuel.LitEffect(character.Effects, item.Id) is { } lit)
        {
          // The character's save writes the fuel back when it goes out
          lit.ExpiresAtEpochSeconds = character.CurrentGameTimeSeconds + seconds;
          if (seconds == 0)
            character.Effects.RemoveEffect(lit.Id);
        }
        else if (seconds == 0)
        {
          await BurnOutAsync(character, item, item.Template!);
        }
        else
        {
          await SetFuelAsync(item.Id, seconds);
        }
        return ItemOperationResult.Succeeded(item);
      });
    }
    catch (NotFoundException)
    {
      return ItemOperationResult.Failed("That item no longer exists.");
    }
  }

  /// <summary>Stores a light item's burn time left (its <see cref="ItemPoolKinds.Fuel"/> pool), that one pool in place.</summary>
  private Task SetFuelAsync(Guid itemId, int seconds) =>
    _itemDal.SetPoolLevelAsync(itemId, ItemPoolKinds.Fuel, new ItemPoolLevel { Current = seconds });

  /// <summary>
  /// Sets what an item holds of its pool <paramref name="kind"/> (design/POWERS.md "Built (stage 2c)"; the GM's
  /// <see cref="GamePlay.ItemPoolSetter"/>): a light's fuel as its burn time in seconds (<see cref="SetBurnTimeAsync"/>,
  /// lit or not), any other pool 0 to its full amount, as of <paramref name="character"/>'s clock (an over-time pool
  /// recharges from there). <paramref name="character"/> is the item's owner, loaded by the caller, who saves it
  /// afterwards when it changed (in the same unit of work).
  /// </summary>
  public async Task<ItemOperationResult> SetPoolAsync(CharacterEdit character, Guid itemId, string kind, int amount)
  {
    if (kind == ItemPoolKinds.Fuel)
      return await SetBurnTimeAsync(character, itemId, amount);
    try
    {
      return await _unitOfWork.RunAsync(async () =>
      {
        var item = await _itemDal.GetItemAsync(itemId);
        if (await RefusalAsync(character.Id, item) is { } refusal)
          return ItemOperationResult.Failed(refusal);
        var name = item.CustomName ?? item.Template?.Name ?? "That item";
        if (item.Template?.Pools.Find(kind) is not { Max: > 0 } pool)
          return ItemOperationResult.Failed($"{name} has no {ItemPoolKinds.Describe(kind).ToLowerInvariant()} pool.");
        if (amount < 0 || amount > pool.Max)
          return ItemOperationResult.Failed($"{name}'s {ItemPoolKinds.Describe(kind).ToLowerInvariant()} holds 0 to {pool.Max}.");
        await _itemDal.SetPoolLevelAsync(item.Id, kind, ItemPools.Level(amount, character.CurrentGameTimeSeconds));
        // A power draining it (stage 3d) goes on from the new amount (the caller saves the character)
        ItemPowers.Rebase(character, item.Id, kind, amount);
        return ItemOperationResult.Succeeded(item);
      });
    }
    catch (NotFoundException)
    {
      return ItemOperationResult.Failed("That item no longer exists.");
    }
  }

  /// <summary>
  /// Writes back the fuel of <paramref name="character"/>'s items whose fuel lights went out
  /// (<paramref name="ended"/>, <see cref="ItemFuel.Ended"/>), at its clock: what each had left; one
  /// that ran out is burnt out (<see cref="BurnOutAsync"/>). An item that is gone, or doesn't burn
  /// fuel, is left alone; one no longer the character's only gets the time it had left back. Called by the character's own save (<c>CharacterEdit</c>, inside its unit of
  /// work, before its effects are stored: a burnt-out item's other effects go with it), which the
  /// caller was already allowed to make, so it checks no rights of its own.
  /// </summary>
  /// <returns>What happened ("Torch burned out").</returns>
  internal async Task<IReadOnlyList<string>> WriteBackFuelAsync(CharacterEdit character, IReadOnlyList<ItemFuel.EndedLight> ended)
  {
    var notes = new List<string>();
    foreach (var light in ended)
    {
      CharacterItem item;
      try
      {
        item = await _itemDal.GetItemAsync(light.ItemId);
      }
      catch (NotFoundException)
      {
        continue;
      }
      if (item.Template is not { } template || !ItemFuel.Burns(template))
        continue;
      var left = (int)Math.Clamp(light.ExpiresAt - character.CurrentGameTimeSeconds, 0, ItemFuel.MaxBurnSeconds);
      // Handed over (or taken) since it was lit: this character's save writes back only the time it had
      // left; it never burns out, deletes or strips the effects of someone else's item
      if (item.OwnerCharacterId != character.Id)
      {
        await SetFuelAsync(item.Id, left);
        continue;
      }
      if (left > 0)
        await SetFuelAsync(item.Id, left);
      else
        notes.Add(await BurnOutAsync(character, item, template));
    }
    return notes;
  }

  /// <summary>
  /// Leaves <paramref name="amount"/> in item <paramref name="itemId"/>'s pool <paramref name="kind"/> after a power spent from it
  /// (design/POWERS.md "Built (stage 3d)", <see cref="Powers.PowerPoolPayment"/>), as of <paramref name="character"/>'s clock: the
  /// item must be the character's (<see cref="RefusalAsync"/>), as for any change to its items.
  /// </summary>
  public async Task<ItemOperationResult> SpendPoolAsync(CharacterEdit character, Guid itemId, string kind, int amount)
  {
    try
    {
      var item = await _itemDal.GetItemAsync(itemId);
      if (await RefusalAsync(character.Id, item) is { } refusal)
        return ItemOperationResult.Failed(refusal);
      await _itemDal.SetPoolLevelAsync(item.Id, kind, ItemPools.Level(Math.Max(0, amount), character.CurrentGameTimeSeconds));
      return ItemOperationResult.Succeeded(item);
    }
    catch (NotFoundException)
    {
      return ItemOperationResult.Failed("That item no longer exists.");
    }
  }

  /// <summary>
  /// Writes back the pools item powers drained while on and that are off now (<paramref name="ended"/>,
  /// <see cref="ItemPowers.Ended"/>): what each left, as of <paramref name="character"/>'s clock (design/POWERS.md "Built (stage
  /// 3d)"). An item that is gone is left alone. Called by the character's own save, inside its unit of work, as
  /// <see cref="WriteBackFuelAsync"/> is.
  /// </summary>
  internal async Task WriteBackDrainsAsync(CharacterEdit character, IReadOnlyList<ItemPowers.EndedDrain> ended)
  {
    foreach (var drain in ended)
    {
      try
      {
        // Anything paid from the pool after the drain ended (stored lower since) stays paid
        var item = await _itemDal.GetItemAsync(drain.ItemId);
        var level = drain.Level;
        if (item.Template?.Pools.Find(drain.Kind) is { } pool && item.Pools?.ContainsKey(drain.Kind) == true)
          level = Math.Min(level, ItemPools.Current(item, pool, character.CurrentGameTimeSeconds));
        await _itemDal.SetPoolLevelAsync(drain.ItemId, drain.Kind,
          ItemPools.Level((int)Math.Clamp(level, 0, ItemPools.MaxAmount), character.CurrentGameTimeSeconds));
      }
      catch (NotFoundException)
      {
        // The item is gone: nothing to write back
      }
    }
  }

  /// <summary>
  /// Takes the enchantment off item <paramref name="itemId"/> of character <paramref name="character"/>
  /// (design/POWERS.md "Built (stage 9)"; the GM's <see cref="GamePlay.ItemEnchantmentRemover"/>): the
  /// enchantment's effect comes off the character if it is on, and the item is no longer enchanted - its
  /// charges level removed only when the enchantment held one. <paramref name="character"/> is the item's
  /// owner, loaded by the caller, who saves it afterwards when it changed (in the same unit of work, as
  /// its own effects change): the character is changed in memory here, never saved - as
  /// <see cref="GamePlay.ItemPoolSetter"/> passes its loaded character to <see cref="SetPoolAsync"/>, so
  /// the command's one save stands between this and a stale second copy.
  /// </summary>
  public async Task<ItemOperationResult> RemoveEnchantmentAsync(CharacterEdit character, Guid itemId)
  {
    try
    {
      return await _unitOfWork.RunAsync(async () =>
      {
        var item = await _itemDal.GetItemAsync(itemId);
        if (await RefusalAsync(character.Id, item) is { } refusal)
          return ItemOperationResult.Failed(refusal);
        if (item.Enchantment is not { } enchantment)
          return ItemOperationResult.Failed($"{ItemEnchantments.NameOf(item, item.Template)} isn't enchanted.");

        await TakeEnchantmentOffAsync(character, item, enchantment);
        return ItemOperationResult.Succeeded(item);
      });
    }
    catch (NotFoundException)
    {
      return ItemOperationResult.Failed("That item no longer exists.");
    }
    catch (Exception)
    {
      return ItemOperationResult.Failed("Failed to remove the enchantment.");
    }
  }

  /// <summary>
  /// Takes the enchantment off item <paramref name="itemId"/> of character <paramref name="characterId"/>,
  /// loading the character and saving it here when it changed (in the same unit of work): for a caller that
  /// has no loaded character of its own; a command that already loaded one passes it to
  /// <see cref="RemoveEnchantmentAsync(CharacterEdit, Guid)"/> instead, so its one save stands.
  /// </summary>
  public async Task<ItemOperationResult> RemoveEnchantmentAsync(int characterId, Guid itemId)
  {
    try
    {
      return await _unitOfWork.RunAsync(async () =>
      {
        var character = await _characterPortal.FetchAsync(characterId);
        var result = await RemoveEnchantmentAsync(character, itemId);
        if (result.Success && character.IsDirty)
          character = await character.SaveAsync();
        return result;
      });
    }
    catch (NotFoundException)
    {
      return ItemOperationResult.Failed("That item no longer exists.");
    }
    catch (Exception)
    {
      return ItemOperationResult.Failed("Failed to remove the enchantment.");
    }
  }

  /// <summary>
  /// The one enchantment removal (design/POWERS.md "Built (stage 9)"): <paramref name="enchantment"/> comes
  /// off <paramref name="item"/> - the GM's <see cref="RemoveEnchantmentAsync(CharacterEdit, Guid)"/> and a
  /// failed gem move's lost enchantment both go through it. The enchantment's effect comes off
  /// <paramref name="character"/> if it is on, and only by the name the item's effective template gave it:
  /// the clash the " (enchanted)" suffix came from is one of the template's own effects
  /// (<see cref="ItemEnchantments.EffectName"/> against the item's RAW template, loaded by id), so a
  /// template effect of the same name stays on. The item's charges level comes off only when the
  /// enchantment held one (a source-fed enchantment leaves the item's own charges alone). The character is
  /// changed in memory - the caller saves it, in the same unit of work; the item row is updated here.
  /// </summary>
  internal async Task TakeEnchantmentOffAsync(CharacterEdit character, CharacterItem item, ItemEnchantment enchantment)
  {
    // The item's RAW template (not the effective one the load gave it): the clash check the suffix came from
    ItemTemplate? raw = null;
    try
    {
      raw = await _templateDal.GetTemplateAsync(item.ItemTemplateId);
    }
    catch (NotFoundException)
    {
      // The template is gone: no effect of the template's to clash with
    }
    var name = ItemEnchantments.EffectName(enchantment, raw);
    foreach (var effect in character.Effects
                 .Where(e => e.SourceItemId == item.Id && e.Name == name)
                 .ToList())
      character.Effects.RemoveEffect(effect.Id, interruptionPenalty: false);

    item.Enchantment = null;
    if (enchantment.Pool != null)
      item.Pools.Remove(ItemPoolKinds.Charges);
    await _itemDal.UpdateItemAsync(item);
  }

  /// <summary>
  /// A light item burnt out: a consumable (a torch, <see cref="ItemFuel.UsedUpWhenBurnedOut"/>) is
  /// used up, one from its stack (the next one full), or with the last the item is deleted and its
  /// other effects leave <paramref name="character"/> (in memory: the caller saves it); anything else is
  /// left empty (0).
  /// </summary>
  private async Task<string> BurnOutAsync(CharacterEdit character, CharacterItem item, ItemTemplate template)
  {
    var name = item.CustomName ?? template.Name;
    if (!ItemFuel.UsedUpWhenBurnedOut(template))
    {
      await SetFuelAsync(item.Id, 0);
      return $"{name} ran out";
    }
    if (item.StackSize > 1)
    {
      item.StackSize -= 1;
      item.BurnSeconds = null;
      await _itemDal.UpdateItemAsync(item);
    }
    else
    {
      // Burnt away in hand: whatever else it gave goes with it (a curse can't keep ash)
      character.Effects.RemoveEffectsFromItem(item.Id);
      await _itemDal.DeleteItemAsync(item.Id);
    }
    return $"{name} burned out";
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

      // Get the template to check for effects (an enchanted item's effective template, design/POWERS.md
      // "Built (stage 9)")
      var template = ItemEnchantments.Apply(item, await _templateDal.GetTemplateAsync(item.ItemTemplateId));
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

      // Get template for effects (DAL already normalizes EquipmentSlots): an enchanted item's effective
      // template (design/POWERS.md "Built (stage 9)"), so its enchantment's effects go on with the equip
      var template = ItemEnchantments.Apply(item, await _templateDal.GetTemplateAsync(item.ItemTemplateId));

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
      List<CharacterItem> allItems = [];
      string? swapRefusal = null;
      await _unitOfWork.RunAsync(async () =>
      {
        displaced = (await _itemDal.GetEquippedItemsAsync(character.Id))
          .Where(i => i.Id != itemId && (targetSlots.Contains(i.EquippedSlot) || i.EquippedSlots.Any(targetSlots.Contains)))
          .ToList();
        allItems = await _itemDal.GetCharacterItemsAsync(character.Id);
        foreach (var other in displaced)
        {
          if (SocketedUnequipBlock(character, other.Id, allItems) is { } blocked)
          {
            swapRefusal = $"Can't swap out {other.CustomName ?? other.Template?.Name ?? "the item there"}: {blocked}";
            return;
          }
        }
        foreach (var other in displaced)
          await _itemDal.UnequipItemAsync(other.Id);
        await _itemDal.EquipItemAsync(itemId, targetSlots);
      });
      if (swapRefusal != null)
        return ItemOperationResult.Failed(swapRefusal);
      // Their equip effects end, and those of what's socketed in them
      foreach (var other in displaced)
      {
        _effectService.OnItemUnequipped(character, other.Id);
        if (allItems.FirstOrDefault(i => i.Id == other.Id) is { } stored)
          await SocketedComeIntoUseAsync(character, stored, allItems, nowInUse: false);
      }

      // Apply equip effects (WhileEquipped), and those of what's socketed in it; an item moving to another slot
      // already has them
      if (!item.IsEquipped)
      {
        if (template.Effects.Count > 0)
          await _effectService.OnItemEquippedAsync(character, item, template);
        item.Template ??= template;
        await SocketedComeIntoUseAsync(character, item, allItems, nowInUse: true);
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

      // Check for curse blocking (its own, or that of something socketed in it)
      var allItems = await _itemDal.GetCharacterItemsAsync(character.Id);
      if (SocketedUnequipBlock(character, itemId, allItems) is { } blocked)
        return ItemOperationResult.Failed(blocked);

      // Check for implant removal requirements
      if (item.EquippedSlot.IsImplant() || item.EquippedSlots.Any(s => s.IsImplant()))
      {
        // TODO: Check for surgery requirements
        // For now, just allow implant removal
      }

      // Remove equip effects (but keep possession effects), and those of what's socketed in it
      _effectService.OnItemUnequipped(character, itemId);
      if (allItems.FirstOrDefault(i => i.Id == itemId) is { } stored)
        await SocketedComeIntoUseAsync(character, stored, allItems, nowInUse: false);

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

      // Something set in a socket for good goes only with its host; what's socketed in it goes with it, and a curse on
      // any of them (keeping it on, or kept) holds
      var items = await _itemDal.GetCharacterItemsAsync(character.Id);
      if (item.ContainerItemId.HasValue && ItemSockets.RemovalRefusal(item, items) is { } fixedIn)
        return ItemOperationResult.Failed(fixedIn);
      // An enchanted item socketed in a host doesn't leave the character on its own (design/POWERS.md
      // "Built (stage 9)"): dropping the host takes it along, still socketed
      if (item.Enchantment != null && ItemSockets.HostOf(item, items) != null)
        return ItemOperationResult.Failed(ItemEnchantments.SocketChangeRefusal(item, item.Template)!);
      if (LetGoBlock(character, items.FirstOrDefault(i => i.Id == itemId) ?? item, items) is { } blocked)
        return ItemOperationResult.Failed(blocked);

      await _unitOfWork.RunAsync(async () =>
      {
        // What's socketed first (deepest first), then the item: their effects end and they go
        foreach (var socketed in Enumerable.Reverse(SocketedIn(itemId, items)))
        {
          _effectService.OnItemDropped(character, socketed.Id);
          await _itemDal.DeleteItemAsync(socketed.Id);
        }
        _effectService.OnItemDropped(character, itemId);
        await _itemDal.DeleteItemAsync(itemId);
      });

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

      // Something set in a socket for good goes only with its host; what's socketed in it goes with it, and a curse on
      // any of them holds
      var items = await _itemDal.GetCharacterItemsAsync(fromCharacter.Id);
      if (item.ContainerItemId.HasValue && ItemSockets.RemovalRefusal(item, items) is { } fixedIn)
        return ItemOperationResult.Failed(fixedIn);
      // An enchanted item socketed in a host doesn't leave the character on its own (design/POWERS.md
      // "Built (stage 9)"): giving away the host takes it along, still socketed
      if (item.Enchantment != null && ItemSockets.HostOf(item, items) != null)
        return ItemOperationResult.Failed(ItemEnchantments.SocketChangeRefusal(item, item.Template)!);
      if (LetGoBlock(fromCharacter, items.FirstOrDefault(i => i.Id == itemId) ?? item, items) is { } blocked)
        return ItemOperationResult.Failed(blocked);
      var socketedItems = SocketedIn(itemId, items);

      // Remove effects from source
      _effectService.OnItemDropped(fromCharacter, itemId);
      foreach (var socketed in socketedItems)
        _effectService.OnItemDropped(fromCharacter, socketed.Id);

      // Get template for applying effects to recipient (an enchanted item's effective template, design/
      // POWERS.md "Built (stage 9)")
      var template = ItemEnchantments.Apply(item, await _templateDal.GetTemplateAsync(item.ItemTemplateId));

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

      // What's socketed in it goes with it, still in its sockets (not in use: the item arrives unequipped)
      foreach (var socketed in socketedItems)
      {
        socketed.OwnerCharacterId = toCharacter.Id;
        await _itemDal.UpdateItemAsync(socketed);
        if (socketed.Template is { Effects.Count: > 0 } socketedTemplate)
          await _effectService.OnItemPickedUpAsync(toCharacter, socketed, socketedTemplate);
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
    Guid? containerItemId) =>
    await MoveToContainerAsync(character, itemId, containerItemId, throughGemMove: false);

  /// <param name="character">The character owning the items.</param>
  /// <param name="itemId">The item to move.</param>
  /// <param name="containerItemId">The container to move into (null for direct inventory).</param>
  /// <param name="throughGemMove">The gem move's extended action is the process itself (design/POWERS.md
  /// decision 24, "Built (stage 9)"), so its own socket-change refusal doesn't stand in the way of the move
  /// it completes; every other check (the fit, the ownership, the curses, the host's while-equipped effects)
  /// still does.</param>
  /// <returns>Result of the operation.</returns>
  internal async Task<ItemOperationResult> MoveToContainerAsync(
    CharacterEdit character,
    Guid itemId,
    Guid? containerItemId,
    bool throughGemMove)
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
      bool targetHasSockets = false;
      if (containerItemId.HasValue)
      {
        var containerItem = await _itemDal.GetItemAsync(containerItemId.Value);
        if (containerItem.OwnerCharacterId != character.Id)
          return ItemOperationResult.Failed("That container doesn't belong to this character.");

        // The host's effective template (design/POWERS.md "Built (stage 9)")
        var containerTemplate = ItemEnchantments.Apply(containerItem, await _templateDal.GetTemplateAsync(containerItem.ItemTemplateId));
        bool socket = ItemSockets.HasSockets(containerTemplate);
        targetHasSockets = socket;
        if (!socket && !ContainerRules.IsContainer(containerTemplate))
          return ItemOperationResult.Failed($"{containerItem.CustomName ?? containerTemplate.Name} isn't a container.");
        if (await IsInsideAsync(containerItem, itemId))
          return ItemOperationResult.Failed("An item can't go inside itself or something it holds.");

        // AmmoContainers (magazines, quivers, etc.) cannot receive items via drag-and-drop.
        // They must be loaded using the Reload button which properly tracks rounds and time.
        if (containerTemplate.ItemType == ItemType.AmmoContainer)
        {
          return ItemOperationResult.Failed(
            "Ammo containers must be loaded using the Reload button. " +
            "Select the magazine/quiver and click Reload.");
        }

        // An item with sockets (a Skillwire, a socketed sword) takes only what fits its sockets (design/POWERS.md "Sockets")
        if (socket)
        {
          var itemTemplate = ItemEnchantments.Apply(item, await _templateDal.GetTemplateAsync(item.ItemTemplateId));
          var socketed = await _itemDal.GetContainerContentsAsync(containerItemId.Value);
          foreach (var held in socketed.Where(h => h.Template == null))
            held.Template = ItemEnchantments.Apply(held, await _templateDal.GetTemplateAsync(held.ItemTemplateId));
          if (ItemSockets.Refusal(containerItem, containerTemplate, item, itemTemplate, socketed) is { } socketRefusal)
            return ItemOperationResult.Failed(socketRefusal);
        }
      }

      // An equipped item comes off first (curses and its equip effects), then moves: all or nothing
      return await _unitOfWork.RunAsync(async () =>
      {
        // In use before and after (design/POWERS.md "Sockets"): out of a socket in use, its equip effects end; into one,
        // they start. A cursed thing in use doesn't come out
        var before = await _itemDal.GetCharacterItemsAsync(character.Id);
        var stored = before.FirstOrDefault(i => i.Id == itemId) ?? item;
        if (containerItemId != stored.ContainerItemId && ItemSockets.RemovalRefusal(stored, before) is { } fixedIn)
          return ItemOperationResult.Failed(fixedIn);
        // An enchanted item's socket change is the gem move's extended action (design/POWERS.md decision 24,
        // "Built (stage 9)"), into or out of a host's sockets; dropping or giving away the host still takes it
        // along, and a gem sitting in an unequipped host is not in a socket change of its own. The gem move's
        // own completion is the process (throughGemMove): the refusal doesn't stand in its way
        if (!throughGemMove && containerItemId != stored.ContainerItemId && stored.Enchantment != null
            && (ItemSockets.HostOf(stored, before) != null || targetHasSockets))
          return ItemOperationResult.Failed(ItemEnchantments.SocketChangeRefusal(stored, stored.Template)!);
        bool wasSocketedInUse = !stored.IsEquipped && ItemSockets.HostOf(stored, before) != null && ItemSockets.IsInUse(stored, before);
        if (wasSocketedInUse && containerItemId != stored.ContainerItemId
            && SocketedUnequipBlock(character, itemId, before) is { } blocked)
          return ItemOperationResult.Failed(blocked);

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

        var after = await _itemDal.GetCharacterItemsAsync(character.Id);
        var moved = after.FirstOrDefault(i => i.Id == itemId) ?? item;
        bool nowSocketedInUse = ItemSockets.HostOf(moved, after) != null && ItemSockets.IsInUse(moved, after);
        await SocketChangedAsync(character, moved, after, wasSocketedInUse, nowSocketedInUse);
        return ItemOperationResult.Succeeded(item);
      });
    }
    catch (Exception ex)
    {
      return ItemOperationResult.Failed("Failed to move item.");
    }
  }

  /// <summary>
  /// What an item's coming into or out of use through a socket does (design/POWERS.md "Sockets"): its while-equipped
  /// effects start or end, and so do those of what's socketed in it (a host with gems, moved with them).
  /// </summary>
  private async Task SocketChangedAsync(CharacterEdit character, CharacterItem item, IReadOnlyList<CharacterItem> items,
    bool wasInUse, bool nowInUse)
  {
    if (wasInUse == nowInUse)
      return;
    if (nowInUse)
    {
      if (item.Template is { Effects.Count: > 0 } template)
        await _effectService.OnItemEquippedAsync(character, item, template);
    }
    else
      _effectService.OnItemUnequipped(character, item.Id);
    await SocketedComeIntoUseAsync(character, item, items, nowInUse);
  }

  /// <summary>
  /// What's socketed in <paramref name="hostId"/>, to any depth, outermost first (a gem in a mount in a sword: the mount,
  /// then the gem). Bags aren't sockets: what's in a bag isn't here.
  /// </summary>
  private static List<CharacterItem> SocketedIn(Guid hostId, IReadOnlyList<CharacterItem> items)
  {
    var found = new List<CharacterItem>();
    var frontier = items.Where(i => i.Id == hostId && ItemSockets.HasSockets(i.Template)).ToList();
    for (int depth = 0; depth < GameRules.MaxSocketDepth && frontier.Count > 0; depth++)
    {
      var next = new List<CharacterItem>();
      foreach (var host in frontier)
        foreach (var socketed in items.Where(i => i.ContainerItemId == host.Id && !i.IsEquipped && found.All(f => f.Id != i.Id)))
        {
          found.Add(socketed);
          if (ItemSockets.HasSockets(socketed.Template))
            next.Add(socketed);
        }
      frontier = next;
    }
    return found;
  }

  /// <summary>
  /// Why <paramref name="item"/> can't leave the character (dropped, given away), or null: a curse on it or on what's
  /// socketed in it that keeps it (a possession curse), or that keeps it on while it's in use (equipped, or socketed in
  /// something equipped).
  /// </summary>
  private string? LetGoBlock(CharacterEdit character, CharacterItem item, IReadOnlyList<CharacterItem> items)
  {
    foreach (var each in SocketedIn(item.Id, items).Prepend(item))
    {
      var drop = _effectService.CanDropItem(character, each.Id);
      if (!drop.IsAllowed)
        return drop.BlockReason;
      if (ItemSockets.IsInUse(each, items))
      {
        var unequip = _effectService.CanUnequipItem(character, each.Id);
        if (!unequip.IsAllowed)
          return unequip.BlockReason;
      }
    }
    return null;
  }

  /// <summary>
  /// Why the item <paramref name="itemId"/> can't come off: a curse on it, or on something socketed in it (a cursed gem in
  /// a sword keeps the sword in hand); null when it can.
  /// </summary>
  private string? SocketedUnequipBlock(CharacterEdit character, Guid itemId, IReadOnlyList<CharacterItem> items, int depth = 0)
  {
    var curse = _effectService.CanUnequipItem(character, itemId);
    if (!curse.IsAllowed)
      return curse.BlockReason;
    if (depth > GameRules.MaxSocketDepth || items.FirstOrDefault(i => i.Id == itemId) is not { } item || !ItemSockets.HasSockets(item.Template))
      return null;
    foreach (var socketed in items.Where(i => i.ContainerItemId == itemId && !i.IsEquipped))
      if (SocketedUnequipBlock(character, socketed.Id, items, depth + 1) is { } blocked)
        return blocked;
    return null;
  }

  /// <summary>
  /// The host <paramref name="host"/> came into use (equipped) or went out of it: what's socketed in it (to any depth)
  /// starts or ends its while-equipped effects with it.
  /// </summary>
  private async Task SocketedComeIntoUseAsync(CharacterEdit character, CharacterItem host, IReadOnlyList<CharacterItem> items,
    bool nowInUse, int depth = 0)
  {
    if (depth > GameRules.MaxSocketDepth || !ItemSockets.HasSockets(host.Template))
      return;
    foreach (var socketed in items.Where(i => i.ContainerItemId == host.Id && !i.IsEquipped))
    {
      if (nowInUse)
      {
        if (socketed.Template is { Effects.Count: > 0 } template)
          await _effectService.OnItemEquippedAsync(character, socketed, template);
      }
      else
        _effectService.OnItemUnequipped(character, socketed.Id);
      await SocketedComeIntoUseAsync(character, socketed, items, nowInUse, depth + 1);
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
  /// Why an item can't come off or out of use, if any: a curse on it or on anything socketed in it, to any depth (a cursed
  /// gem in a mount keeps the mount in its sword).
  /// </summary>
  public string? GetUnequipBlockReason(CharacterEdit character, Guid itemId, IReadOnlyList<CharacterItem> items) =>
    SocketedUnequipBlock(character, itemId, items);

  /// <summary>
  /// Gets the reason an item cannot be dropped, if any.
  /// </summary>
  public string? GetDropBlockReason(CharacterEdit character, Guid itemId)
  {
    var check = _effectService.CanDropItem(character, itemId);
    return check.IsAllowed ? null : check.BlockReason;
  }

}
