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
    /// <summary>
    /// Socket an item (design/POWERS.md "Sockets"): a skill chip into an equipped Skillwire, a gem or rune into a sword.
    /// </summary>
    Socket,
    /// <summary>Take a socketed item out (a chip out of its Skillwire), into inventory.</summary>
    Unsocket
}

/// <summary>
/// An equipment change to one of a character's items. <paramref name="Slot"/>: for
/// <see cref="EquipmentChangeKind.Equip"/>, the slot asked for (null: the item's own; needed when
/// it may go in several). <paramref name="HostId"/>: for
/// <see cref="EquipmentChangeKind.Socket"/>, the item to socket it in (null: the one that takes it; a chip: the
/// character's only Skillwire).
/// </summary>
public sealed record EquipmentRequest(EquipmentChangeKind Kind, Guid ItemId, EquipmentSlot? Slot = null, Guid? HostId = null);

/// <summary>What an equipment change did.</summary>
/// <param name="Message">The activity-log line.</param>
/// <param name="WasAction">It was taken in combat as an action (paid, counted, ended concentration).</param>
/// <param name="ConcentrationNote">The concentration the action ended, or null.</param>
public sealed record EquipmentOutcome(string Message, bool WasAction, string? ConcentrationNote);

/// <summary>
/// Changing what a character has equipped, for the Play page's inventory and an NPC agent's
/// equip and unequip (EQUIPMENT_SYSTEM.md "Changing Equipment in Combat"): equip, unequip, and
/// socketing an item or taking it out (a skill chip into a Skillwire, a gem into a sword; design/POWERS.md "Sockets").
/// Out of combat these are free. In combat (<c>inCombat</c>: the character's table, or local play, is in combat)
/// changing what's in hand, jewelry and what's socketed is an action (paid with <see cref="CombatService.PayAction"/>, ending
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
        return ActionRefusal(character, inCombat, cost, what);
    }

    /// <summary>
    /// Why the character can't take an equipment action now (<paramref name="what"/>: "slot Hacking chip"), or null:
    /// in combat it must be able to act and pay. Socketing anything is an action in combat (stage 4; setting
    /// or moving an enchanted gem is an extended action, stage 9 - <see cref="ItemEnchantments.SocketChangeRefusal"/>).
    /// </summary>
    public static string? ActionRefusal(CharacterEdit character, bool inCombat, ActionCost cost, string what)
    {
        if (!inCombat)
            return null;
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

    /// <summary>Sockets the item in a host (null: the one that takes it; a chip: the character's only Skillwire).</summary>
    public Task<EquipmentOutcome> SocketAsync(int characterId, Guid itemId, Guid? hostId, bool inCombat,
        ActionCostType costType = ActionCostType.OneAPOneFat) =>
        ChangeAsync(characterId, new EquipmentRequest(EquipmentChangeKind.Socket, itemId, HostId: hostId), inCombat, costType);

    /// <summary>Takes a socketed item (a chip out of its Skillwire) out, into inventory.</summary>
    public Task<EquipmentOutcome> UnsocketAsync(int characterId, Guid itemId, bool inCombat,
        ActionCostType costType = ActionCostType.OneAPOneFat) =>
        ChangeAsync(characterId, new EquipmentRequest(EquipmentChangeKind.Unsocket, itemId), inCombat, costType);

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
            EquipmentChangeKind.Socket => await PlanSocketAsync(character, item, template, request.HostId, inCombat, cost),
            EquipmentChangeKind.Unsocket => await PlanUnsocketAsync(character, item, template, inCombat, cost),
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
        if (item.ContainerItemId.HasValue
            && ItemSockets.RemovalRefusal(item, await _itemDal.GetCharacterItemsAsync(character.Id)) is { } fixedIn)
            throw new InvalidOperationException(fixedIn);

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

    // Socket the item (a chip in a Skillwire, a gem in a sword) in the host asked for, or the one host that takes it
    private async Task<Func<Task<EquipmentOutcome>>> PlanSocketAsync(CharacterEdit character, CharacterItem item,
        ItemTemplate template, Guid? hostId, bool inCombat, ActionCost cost)
    {
        string name = NameOf(item, template);
        // An enchanted item moves only through the gem move's extended action (design/POWERS.md decision 24,
        // "Built (stage 9)")
        if (ItemEnchantments.SocketChangeRefusal(item, template) is { } enchanted)
            throw new InvalidOperationException(enchanted);
        var kind = ItemSockets.KindOf(template)
            ?? throw new InvalidOperationException($"{name} doesn't go in a socket.");
        bool chip = kind == SocketKinds.Chip;
        var items = await _itemDal.GetCharacterItemsAsync(character.Id);
        var hosts = items
            .Where(i => i.Id != item.Id && ItemSockets.KindsTaken(i.Template).Contains(kind, StringComparer.OrdinalIgnoreCase))
            .ToList();
        CharacterItem host;
        if (hostId is { } id)
        {
            host = items.FirstOrDefault(i => i.Id == id) is { } named && ItemSockets.HasSockets(named.Template)
                ? named
                : throw new InvalidOperationException(chip ? "That isn't a Skillwire." : "That item has no sockets.");
        }
        else
        {
            // The one host in use with room for it (a chip: the equipped Skillwire), else the one host there is
            var inUse = ItemSockets.InUse(items).Select(i => i.Id).ToHashSet();
            var withRoom = hosts.Where(h => ItemSockets.Refusal(h, h.Template!, item, template, Contents(h, items)) == null).ToList();
            var choices = withRoom.Where(h => inUse.Contains(h.Id)).ToList() is { Count: > 0 } used ? used : withRoom;
            host = choices.Count == 1 ? choices[0]
                : hosts.Count == 1 ? hosts[0]
                : throw new InvalidOperationException(hosts.Count == 0
                    ? chip ? $"{character.Name} has no Skillwire." : $"{character.Name} has nothing with a socket that takes a {kind}."
                    : chip ? "Name the Skillwire to load the chip into." : $"Name the item to set {name} in.");
        }
        // A chip goes in a Skillwire that is in use, as before sockets (a Skillwire is an implant)
        if (chip && !ItemSockets.IsInUse(host, items) && host.Template!.ItemType == ItemType.Implant)
            throw new InvalidOperationException("That isn't an equipped Skillwire.");
        string hostName = NameOf(host, host.Template!);
        if (item.ContainerItemId == host.Id)
            throw new InvalidOperationException($"{name} is already in {hostName}.");
        if (IsInside(host, item.Id, items))
            throw new InvalidOperationException($"{name} can't go in {hostName}: it holds it.");
        if (ItemSockets.Refusal(host, host.Template!, item, template, Contents(host, items)) is { } full)
            throw new InvalidOperationException(full);
        // Out of a socket it's in now: not one it's set in for good, and a cursed thing in use doesn't come out;
        // equipped, it comes off first
        if (ItemSockets.RemovalRefusal(item, items) is { } fixedIn)
            throw new InvalidOperationException(fixedIn);
        if ((item.IsEquipped || ItemSockets.HostOf(item, items) != null && ItemSockets.IsInUse(item, items))
            && _items.GetUnequipBlockReason(character, item.Id, items) is { } cursed)
            throw new InvalidOperationException(cursed);
        string what = chip ? $"slot {name}" : $"set {name} in {hostName}";
        if (ActionRefusal(character, inCombat, cost, what) is { } refusal)
            throw new InvalidOperationException(refusal);

        return async () =>
        {
            var (paid, broke) = PayIfInCombat(character, inCombat, cost, chip ? "Took chip action" : "Took socket action");
            await MoveInSocketAsync(character, item.Id, host.Id);
            return new EquipmentOutcome(chip
                ? $"{character.Name} slots {name} into {hostName}{paid}"
                : $"{character.Name} sets {name} in {hostName}{paid}", inCombat, broke);
        };
    }

    // Take a socketed item out, into inventory
    private async Task<Func<Task<EquipmentOutcome>>> PlanUnsocketAsync(CharacterEdit character, CharacterItem item,
        ItemTemplate template, bool inCombat, ActionCost cost)
    {
        string name = NameOf(item, template);
        // An enchanted item moves only through the gem move's extended action (design/POWERS.md decision 24,
        // "Built (stage 9)")
        if (ItemEnchantments.SocketChangeRefusal(item, template) is { } enchanted)
            throw new InvalidOperationException(enchanted);
        var items = await _itemDal.GetCharacterItemsAsync(character.Id);
        var host = ItemSockets.HostOf(item, items);
        bool chip = ItemSockets.KindOf(template) == SocketKinds.Chip;
        if (host == null)
            throw new InvalidOperationException(chip ? $"{name} isn't in a Skillwire." : $"{name} isn't in a socket.");
        if (ItemSockets.RemovalRefusal(item, items) is { } fixedIn)
            throw new InvalidOperationException(fixedIn);
        if (ItemSockets.IsInUse(item, items) && _items.GetUnequipBlockReason(character, item.Id, items) is { } cursed)
            throw new InvalidOperationException(cursed);
        string hostName = NameOf(host, host.Template!);
        string what = chip ? $"pull {name}" : $"take {name} out of {hostName}";
        if (ActionRefusal(character, inCombat, cost, what) is { } refusal)
            throw new InvalidOperationException(refusal);

        return async () =>
        {
            var (paid, broke) = PayIfInCombat(character, inCombat, cost, chip ? "Took chip action" : "Took socket action");
            await MoveInSocketAsync(character, item.Id, null);
            return new EquipmentOutcome(chip
                ? $"{character.Name} pulls {name} from {hostName}{paid}"
                : $"{character.Name} takes {name} out of {hostName}{paid}", inCombat, broke);
        };
    }

    private static List<CharacterItem> Contents(CharacterItem host, IEnumerable<CharacterItem> items) =>
        items.Where(i => i.ContainerItemId == host.Id).ToList();

    // Whether the host is the item or inside it (putting the item in would make a loop)
    private static bool IsInside(CharacterItem host, Guid itemId, IReadOnlyList<CharacterItem> items)
    {
        var current = host;
        for (int depth = 0; depth < 100; depth++)
        {
            if (current.Id == itemId)
                return true;
            if (current.ContainerItemId is not { } parent || items.FirstOrDefault(i => i.Id == parent) is not { } next)
                return false;
            current = next;
        }
        return true;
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

    /// <summary>
    /// The socket move through the one path (design/POWERS.md "Sockets"): into a host's socket or out of one,
    /// with <see cref="ItemManagementService.MoveToContainerAsync"/>'s checks - the fit, the ownership, the
    /// curses and the host's while-equipped effects. The Play page's socketing and taking out pay a combat
    /// action around it. The gem move's completion (stage 9) does not come through here: it calls
    /// <see cref="ItemManagementService.MoveToContainerAsync"/> itself - the gem move is the process, so its
    /// own socket-change refusal doesn't stand in the way - with no cost of its own, its steps being the work.
    /// </summary>
    internal async Task MoveInSocketAsync(CharacterEdit character, Guid itemId, Guid? toHostId)
    {
        Require(await _items.MoveToContainerAsync(character, itemId, toHostId));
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
