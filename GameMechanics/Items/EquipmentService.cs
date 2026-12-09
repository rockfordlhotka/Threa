using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Items;

/// <summary>An equipment change.</summary>
public enum EquipmentChangeKind
{
    /// <summary>Put an item in a slot (from inventory or a container, or move it to another slot).</summary>
    Equip,
    /// <summary>Take an equipped item off, into inventory.</summary>
    Unequip,
    /// <summary>Slot a skill chip into an equipped Skillwire.</summary>
    LoadChip,
    /// <summary>Pull a skill chip out of its Skillwire, into inventory.</summary>
    UnloadChip
}

/// <summary>
/// An equipment change to one of a character's items. <paramref name="Slot"/>: for
/// <see cref="EquipmentChangeKind.Equip"/>, the slot asked for (null: the item's own; needed when
/// it may go in several). <paramref name="SkillwireId"/>: for
/// <see cref="EquipmentChangeKind.LoadChip"/>, the Skillwire (null: the character's only one).
/// </summary>
public sealed record EquipmentRequest(EquipmentChangeKind Kind, Guid ItemId, EquipmentSlot? Slot = null, Guid? SkillwireId = null);

/// <summary>What an equipment change did.</summary>
/// <param name="Message">The activity-log line.</param>
/// <param name="WasAction">It was taken in combat as an action (paid, counted, ended concentration).</param>
/// <param name="ConcentrationNote">The concentration the action ended, or null.</param>
public sealed record EquipmentOutcome(string Message, bool WasAction, string? ConcentrationNote);

/// <summary>
/// Changing what a character has equipped, for the Play page's inventory and an NPC agent's
/// equip and unequip (EQUIPMENT_SYSTEM.md "Changing Equipment in Combat"): equip, unequip, and
/// slotting a skill chip into a Skillwire or pulling it out. Out of combat these are free. In
/// combat (<c>inCombat</c>: the character's table, or local play, is in combat) changing what's in
/// hand, jewelry and chips is an action (paid with <see cref="CombatService.PayAction"/>, ending
/// concentration and parry mode), and other worn gear can't be changed
/// (<see cref="EquipmentRules.InCombat"/>).
/// </summary>
/// <remarks>
/// <see cref="ChangeAsync"/> is a unit of work on the stored character: it loads the character,
/// checks, pays, changes the items through <see cref="ItemManagementService"/> (which checks the
/// caller may change the character and applies curses and item effects) and saves the character,
/// all or nothing. A page runs it through its owner's <c>ChangeAndReloadAsync</c>. Refusals throw
/// <see cref="InvalidOperationException"/> with a message for the user; <see cref="RefusalAsync"/>
/// gives the same check without changing anything.
/// </remarks>
public class EquipmentService
{
    private readonly ItemManagementService _items;
    private readonly ICharacterItemDal _itemDal;
    private readonly CombatService _combat;
    private readonly IDataPortal<CharacterEdit> _characterPortal;
    private readonly IUnitOfWork _unitOfWork;

    public EquipmentService(ItemManagementService items, ICharacterItemDal itemDal, CombatService combat,
        IDataPortal<CharacterEdit> characterPortal, IUnitOfWork unitOfWork)
    {
        _items = items;
        _itemDal = itemDal;
        _combat = combat;
        _characterPortal = characterPortal;
        _unitOfWork = unitOfWork;
    }

    /// <summary>
    /// Why the character can't make an equipment change to an item of <paramref name="template"/>
    /// in <paramref name="slots"/> now, or null. Out of combat nothing is refused here.
    /// </summary>
    /// <param name="what">The change, for the message: "equip Longsword".</param>
    public static string? CombatRefusal(CharacterEdit character, ItemTemplate template, IEnumerable<EquipmentSlot> slots,
        bool inCombat, ActionCost cost, string what)
    {
        if (!inCombat)
            return null;
        if (EquipmentRules.InCombat(template, slots) == CombatEquipChange.NotInCombat)
            return $"{character.Name} can't {what} during combat: only what's in hand, jewelry and skill chips can be changed in combat.";
        if (character.CannotActReason is { } cannotAct)
            return $"{cannotAct}: {character.Name} can't {what}.";
        if (!character.ActionPoints.CanPay(cost))
            return Combat.FullRoundActions.HeldRefusal(character)
                ?? $"{character.Name} doesn't have the AP and FAT to {what} ({Describe(cost)}).";
        return null;
    }

    /// <summary>Equips the item (see <see cref="EquipmentChangeKind.Equip"/>).</summary>
    public Task<EquipmentOutcome> EquipAsync(int characterId, Guid itemId, EquipmentSlot? slot, bool inCombat,
        ActionCostType costType = ActionCostType.OneAPOneFat) =>
        ChangeAsync(characterId, new EquipmentRequest(EquipmentChangeKind.Equip, itemId, slot), inCombat, costType);

    /// <summary>Unequips the item into inventory.</summary>
    public Task<EquipmentOutcome> UnequipAsync(int characterId, Guid itemId, bool inCombat,
        ActionCostType costType = ActionCostType.OneAPOneFat) =>
        ChangeAsync(characterId, new EquipmentRequest(EquipmentChangeKind.Unequip, itemId), inCombat, costType);

    /// <summary>Slots a skill chip into a Skillwire (null: the character's only one).</summary>
    public Task<EquipmentOutcome> LoadChipAsync(int characterId, Guid chipId, Guid? skillwireId, bool inCombat,
        ActionCostType costType = ActionCostType.OneAPOneFat) =>
        ChangeAsync(characterId, new EquipmentRequest(EquipmentChangeKind.LoadChip, chipId, SkillwireId: skillwireId), inCombat, costType);

    /// <summary>Pulls a skill chip out of its Skillwire into inventory.</summary>
    public Task<EquipmentOutcome> UnloadChipAsync(int characterId, Guid chipId, bool inCombat,
        ActionCostType costType = ActionCostType.OneAPOneFat) =>
        ChangeAsync(characterId, new EquipmentRequest(EquipmentChangeKind.UnloadChip, chipId), inCombat, costType);

    /// <summary>
    /// Makes the change: loads the character and the item (the character's) fresh, checks, pays in
    /// combat, changes the items and saves the character, in one unit of work, so a refusal or a
    /// failure anywhere changes nothing. Throws <see cref="InvalidOperationException"/> when it's
    /// refused.
    /// </summary>
    public Task<EquipmentOutcome> ChangeAsync(int characterId, EquipmentRequest request, bool inCombat,
        ActionCostType costType = ActionCostType.OneAPOneFat) =>
        _unitOfWork.RunAsync(async () =>
        {
            var character = await _characterPortal.FetchAsync(characterId);
            var apply = await PlanAsync(character, request, inCombat, ActionCost.For(costType));
            var outcome = await apply();
            character = await character.SaveAsync();
            return outcome;
        });

    /// <summary>Why <see cref="ChangeAsync"/> would refuse the change for <paramref name="character"/> now, or null.</summary>
    public async Task<string?> RefusalAsync(CharacterEdit character, EquipmentRequest request, bool inCombat,
        ActionCostType costType = ActionCostType.OneAPOneFat)
    {
        try
        {
            await PlanAsync(character, request, inCombat, ActionCost.For(costType));
            return null;
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// Checks the change (throws <see cref="InvalidOperationException"/> when it's refused) and
    /// returns what makes it, without changing anything yet.
    /// </summary>
    private async Task<Func<Task<EquipmentOutcome>>> PlanAsync(CharacterEdit character, EquipmentRequest request,
        bool inCombat, ActionCost cost)
    {
        CharacterItem item;
        try
        {
            item = await _itemDal.GetItemAsync(request.ItemId);
        }
        catch (NotFoundException)
        {
            throw new InvalidOperationException("That item no longer exists.");
        }
        if (item.OwnerCharacterId != character.Id)
            throw new InvalidOperationException("That item doesn't belong to this character.");
        var template = item.Template ?? throw new InvalidOperationException("That item's template no longer exists.");

        return request.Kind switch
        {
            EquipmentChangeKind.Equip => await PlanEquipAsync(character, item, template, request.Slot, inCombat, cost),
            EquipmentChangeKind.Unequip => PlanUnequip(character, item, template, inCombat, cost),
            EquipmentChangeKind.LoadChip => await PlanLoadChipAsync(character, item, template, request.SkillwireId, inCombat, cost),
            EquipmentChangeKind.UnloadChip => await PlanUnloadChipAsync(character, item, template, inCombat, cost),
            _ => throw new InvalidOperationException("Unknown equipment change.")
        };
    }

    // Equip in the slot asked for (null: its own), replacing what's there (not a cursed item); an
    // item in a container is taken out first
    private async Task<Func<Task<EquipmentOutcome>>> PlanEquipAsync(CharacterEdit character, CharacterItem item,
        ItemTemplate template, EquipmentSlot? slot, bool inCombat, ActionCost cost)
    {
        string name = NameOf(item, template);
        if (!EquipmentRules.IsEquippable(template))
            throw new InvalidOperationException($"{name} can't be equipped ({template.ItemType}).");
        var slots = EquipmentRules.TargetSlots(template, slot, out var slotRefusal)
            ?? throw new InvalidOperationException(slotRefusal!);
        if (item.IsEquipped && slots.ToHashSet().SetEquals(SlotsOf(item)))
            throw new InvalidOperationException($"{name} is already equipped there.");

        // What it replaces comes off: not a cursed item, and in combat only what can change in combat
        var displaced = (await _itemDal.GetEquippedItemsAsync(character.Id))
            .Where(i => i.Id != item.Id && SlotsOf(i).Any(slots.Contains))
            .ToList();
        foreach (var other in displaced)
        {
            string otherName = other.CustomName ?? other.Template?.Name ?? "the item there";
            if (_items.GetUnequipBlockReason(character, other.Id) is { } cursed)
                throw new InvalidOperationException($"Can't swap out {otherName}: {cursed}");
            if (inCombat && other.Template != null
                && EquipmentRules.InCombat(other.Template, SlotsOf(other)) == CombatEquipChange.NotInCombat)
                throw new InvalidOperationException($"{character.Name} can't take off {otherName} during combat to equip {name}.");
        }

        string what = $"equip {name}";
        if (CombatRefusal(character, template, slots, inCombat, cost, what) is { } refusal)
            throw new InvalidOperationException(refusal);

        return async () =>
        {
            var (paid, broke) = PayIfInCombat(character, inCombat, cost, "Took equip action");
            if (item.ContainerItemId.HasValue)
                Require(await _items.MoveToContainerAsync(character, item.Id, null));
            Require(await _items.EquipItemAsync(character, item.Id, slot));
            string where = string.Join("+", slots.Select(s => s.GetDisplayName()));
            return new EquipmentOutcome($"{character.Name} equips {name} ({where}){paid}", inCombat, broke);
        };
    }

    private Func<Task<EquipmentOutcome>> PlanUnequip(CharacterEdit character, CharacterItem item, ItemTemplate template,
        bool inCombat, ActionCost cost)
    {
        string name = NameOf(item, template);
        if (!item.IsEquipped)
            throw new InvalidOperationException($"{name} isn't equipped.");
        if (_items.GetUnequipBlockReason(character, item.Id) is { } cursed)
            throw new InvalidOperationException(cursed);
        if (CombatRefusal(character, template, SlotsOf(item), inCombat, cost, $"unequip {name}") is { } refusal)
            throw new InvalidOperationException(refusal);

        return async () =>
        {
            var (paid, broke) = PayIfInCombat(character, inCombat, cost, "Took unequip action");
            Require(await _items.UnequipItemAsync(character, item.Id));
            return new EquipmentOutcome($"{character.Name} unequips {name}{paid}", inCombat, broke);
        };
    }

    private async Task<Func<Task<EquipmentOutcome>>> PlanLoadChipAsync(CharacterEdit character, CharacterItem chip,
        ItemTemplate template, Guid? skillwireId, bool inCombat, ActionCost cost)
    {
        string name = NameOf(chip, template);
        if (template.ItemType != ItemType.SkillChip)
            throw new InvalidOperationException($"{name} isn't a skill chip.");
        var skillwires = (await _itemDal.GetEquippedItemsAsync(character.Id))
            .Where(i => i.Template?.MaxChipSlots.HasValue == true)
            .ToList();
        var skillwire = skillwireId is { } id
            ? skillwires.FirstOrDefault(s => s.Id == id)
                ?? throw new InvalidOperationException("That isn't an equipped Skillwire.")
            : skillwires.Count == 1 ? skillwires[0]
            : throw new InvalidOperationException(skillwires.Count == 0
                ? $"{character.Name} has no Skillwire equipped."
                : "Name the Skillwire to load the chip into.");
        string skillwireName = NameOf(skillwire, skillwire.Template!);
        if (chip.ContainerItemId == skillwire.Id)
            throw new InvalidOperationException($"{name} is already in {skillwireName}.");
        int loaded = (await _itemDal.GetContainerContentsAsync(skillwire.Id)).Count;
        if (loaded >= skillwire.Template!.MaxChipSlots!.Value)
            throw new InvalidOperationException($"{skillwireName} is full ({loaded} chip slots used).");
        if (CombatRefusal(character, template, [], inCombat, cost, $"slot {name}") is { } refusal)
            throw new InvalidOperationException(refusal);

        return async () =>
        {
            var (paid, broke) = PayIfInCombat(character, inCombat, cost, "Took chip action");
            Require(await _items.MoveToContainerAsync(character, chip.Id, skillwire.Id));
            return new EquipmentOutcome($"{character.Name} slots {name} into {skillwireName}{paid}", inCombat, broke);
        };
    }

    private async Task<Func<Task<EquipmentOutcome>>> PlanUnloadChipAsync(CharacterEdit character, CharacterItem chip,
        ItemTemplate template, bool inCombat, ActionCost cost)
    {
        string name = NameOf(chip, template);
        CharacterItem? skillwire = null;
        if (chip.ContainerItemId is { } containerId)
        {
            try
            {
                skillwire = await _itemDal.GetItemAsync(containerId);
            }
            catch (NotFoundException)
            {
                // Its container is gone: it isn't in a Skillwire
            }
        }
        if (template.ItemType != ItemType.SkillChip || skillwire?.Template?.MaxChipSlots.HasValue != true)
            throw new InvalidOperationException($"{name} isn't in a Skillwire.");
        if (CombatRefusal(character, template, [], inCombat, cost, $"pull {name}") is { } refusal)
            throw new InvalidOperationException(refusal);

        return async () =>
        {
            var (paid, broke) = PayIfInCombat(character, inCombat, cost, "Took chip action");
            Require(await _items.MoveToContainerAsync(character, chip.Id, null));
            return new EquipmentOutcome($"{character.Name} pulls {name} from {NameOf(skillwire, skillwire.Template!)}{paid}",
                inCombat, broke);
        };
    }

    private (string Paid, string? Broke) PayIfInCombat(CharacterEdit character, bool inCombat, ActionCost cost, string reason)
    {
        if (!inCombat)
            return ("", null);
        string? broke = CombatService.EndConcentrationForAction(character, reason);
        _combat.PayAction(character, cost);
        return ($" ({Describe(cost)})", broke);
    }

    private static void Require(ItemOperationResult result)
    {
        if (!result.Success)
            throw new InvalidOperationException(result.ErrorMessage ?? "The item couldn't be changed.");
    }

    /// <summary>The slots an equipped item is in (older data has only the single slot).</summary>
    public static IReadOnlyList<EquipmentSlot> SlotsOf(CharacterItem item) =>
        item.EquippedSlots.Count > 0 ? item.EquippedSlots
        : item.IsEquipped && item.EquippedSlot != EquipmentSlot.None ? [item.EquippedSlot]
        : [];

    private static string NameOf(CharacterItem item, ItemTemplate template) => item.CustomName ?? template.Name;

    /// <summary>"1 AP + 1 FAT", "2 AP".</summary>
    public static string Describe(ActionCost cost) =>
        cost.FAT > 0 ? $"{cost.AP} AP + {cost.FAT} FAT" : $"{cost.AP} AP";
}
