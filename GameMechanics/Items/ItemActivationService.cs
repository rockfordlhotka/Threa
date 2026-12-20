using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects;
using GameMechanics.Powers;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Items;

/// <summary>An item activation.</summary>
public enum ActivationKind
{
    /// <summary>Turn a toggleable effect of an equipped item on.</summary>
    Activate,
    /// <summary>Turn a toggleable effect of an equipped item off.</summary>
    Deactivate,
    /// <summary>Use an item: apply its On Use effects (a consumable is used up).</summary>
    Use
}

/// <summary>
/// An activation of one of a character's items. <paramref name="EffectName"/>: for
/// <see cref="ActivationKind.Activate"/>/<see cref="ActivationKind.Deactivate"/>, the toggleable
/// effect (null when the item has only one).
/// </summary>
public sealed record ActivationRequest(ActivationKind Kind, Guid ItemId, string? EffectName = null);

/// <summary>What an activation did.</summary>
/// <param name="Message">The activity-log line.</param>
/// <param name="WasAction">It was an action (using an item): paid, counted, ended concentration.</param>
/// <param name="ConcentrationNote">The concentration the action ended, or null.</param>
/// <param name="TakesRounds">It takes a full round (1) or N rounds (design/ACTIONS.md "How Long an Action Takes"):
/// it started a full-round action, and the use or toggle happens when that completes; 0 when it happened now.</param>
public sealed record ActivationOutcome(string Message, bool WasAction, string? ConcentrationNote, int TakesRounds = 0);

/// <summary>
/// Activating items, for the Play page and an NPC agent (ITEM_EFFECTS_SYSTEM.md "Activating Items",
/// Rocky 2026-12-03): turning a toggleable effect of any equipped item (an implant, a ring, a visor)
/// on or off, and using an item.
/// </summary>
/// <remarks>
/// <para>A toggle costs the effect's AP (<see cref="ItemEffectDefinition.ToggleApCost"/>, 0 =
/// free), paid as a cost that isn't an action (<see cref="ActionPoints.Pay"/>: no multiple-action
/// penalty, concentration and parry mode go on). A paid toggle needs a character who can act.</para>
/// <para>Using an item is an action (1 AP + 1 FAT, or 2 AP; ends concentration and parry mode). It
/// applies the item's active On Use effects, each timed from the character's clock for its
/// <see cref="ItemEffectDefinition.DurationRounds"/>; a consumable (consumable, food, drink) is used
/// up, one from its stack. An item with no On Use effects is still used; the GM applies what it
/// does.</para>
/// <para>How long it takes (design/ACTIONS.md "How Long an Action Takes"; issue #309 stage 2): a use takes what the
/// item template says (<see cref="ItemTemplate.UseTakes"/>), turning an effect on what the effect says
/// (<see cref="ItemEffectDefinition.ToggleTakes"/>: lighting a torch, a full round); turning one off is always at
/// once. A full-round or longer one starts a full-round action (<see cref="CombatService.TakeLongAction(CharacterEdit, FullRoundActionPayload, ActionCost, bool)"/>:
/// refused once the character has acted or spent AP this round; paid now, the round's other AP held), and the use or
/// toggle happens when it completes (<see cref="CompleteAsync"/>, from <see cref="FullRoundActionCompleter"/>).</para>
/// <para><see cref="ChangeAsync"/> is one unit of work on the stored character (load, check, pay,
/// change the effects and the item, save). Refusals throw <see cref="InvalidOperationException"/>
/// with a message for the user; <see cref="RefusalAsync"/> checks without changing anything.</para>
/// <para>An item effect whose power names the wielder's skill (<c>PowerCheck.Skill</c>, design/POWERS.md stage 5e)
/// is rolled for it when it is switched on or used (<see cref="ItemPowers.Roll"/>): a failure still pays what
/// was paid and does nothing.</para>
/// </remarks>
public class ItemActivationService
{
    private readonly ItemManagementService _items;
    private readonly ItemEffectService _itemEffects;
    private readonly ICharacterItemDal _itemDal;
    private readonly CombatService _combat;
    private readonly IDataPortal<CharacterEdit> _characterPortal;
    private readonly IChildDataPortal<EffectRecord> _effectPortal;
    private readonly IUnitOfWork _unitOfWork;
    private readonly PowerPoolPayment _pools;
    private readonly ITableDal _tableDal;
    private readonly IPowerSourceDal _sourceDal;
    private readonly IDiceRoller _dice;

    public ItemActivationService(ItemManagementService items, ItemEffectService itemEffects, ICharacterItemDal itemDal,
        CombatService combat, IDataPortal<CharacterEdit> characterPortal, IChildDataPortal<EffectRecord> effectPortal,
        IUnitOfWork unitOfWork, PowerPoolPayment pools, ITableDal tableDal, IPowerSourceDal sourceDal, IDiceRoller dice)
    {
        _pools = pools;
        _tableDal = tableDal;
        _sourceDal = sourceDal;
        _items = items;
        _itemEffects = itemEffects;
        _itemDal = itemDal;
        _combat = combat;
        _characterPortal = characterPortal;
        _effectPortal = effectPortal;
        _unitOfWork = unitOfWork;
        _dice = dice;
    }

    /// <summary>The item's effects that can be turned on and off.</summary>
    public static IReadOnlyList<ItemEffectDefinition> ToggleableEffects(ItemTemplate template) =>
        template.Effects.Where(e => e.IsActive && e.IsToggleable).ToList();

    /// <summary>The item's effects that apply when it's used.</summary>
    public static IReadOnlyList<ItemEffectDefinition> OnUseEffects(ItemTemplate template) =>
        template.Effects.Where(e => e.IsActive && e.Trigger == ItemEffectTrigger.OnUse).ToList();

    /// <summary>Used up when used (one from the stack): consumables, food and drink.</summary>
    public static bool IsUsedUp(ItemTemplate template) =>
        template.ItemType is ItemType.Consumable or ItemType.Food or ItemType.Drink;

    /// <summary>An item that can be used: one that's used up, or one with On Use effects.</summary>
    public static bool IsUsable(ItemTemplate template) => IsUsedUp(template) || OnUseEffects(template).Count > 0;

    /// <summary>The rounds using the item takes (<see cref="ActionDuration.Rounds"/>: 0 one action, 1 a full round, N).</summary>
    public static int UseRounds(ItemTemplate template) => ActionDuration.Rounds(template.UseTakes, template.UseTakesRounds);

    /// <summary>The rounds turning the effect on takes (<see cref="ActionDuration.Rounds"/>); turning it off is always at once.</summary>
    public static int ToggleOnRounds(ItemEffectDefinition effect) => ActionDuration.Rounds(effect.ToggleTakes, effect.ToggleTakesRounds);

    /// <summary>Whether the toggleable effect is on (its effect is on the character).</summary>
    public static bool IsOn(CharacterEdit character, Guid itemId, ItemEffectDefinition effect) =>
        character.Effects.Any(e => e.SourceItemId == itemId && e.Name == effect.Name);

    /// <summary>
    /// Makes the activation: loads the character and the item (the character's) fresh, checks,
    /// pays, changes the effects and the item and saves the character, in one unit of work. Throws
    /// <see cref="InvalidOperationException"/> when it's refused.
    /// </summary>
    /// <param name="costType">How a use (an action) is paid; toggles cost their own AP.</param>
    /// <param name="tableTimeSeconds">The character's table's game time, when it's at one: the
    /// character's clock is brought up to it first (as the time system does), so a timed effect runs
    /// from now, not from a clock that hasn't caught up (a newly spawned NPC's starts at 0).</param>
    public Task<ActivationOutcome> ChangeAsync(int characterId, ActivationRequest request,
        ActionCostType costType = ActionCostType.OneAPOneFat, long? tableTimeSeconds = null) =>
        _unitOfWork.RunAsync(async () =>
        {
            var character = await _characterPortal.FetchAsync(characterId);
            if (tableTimeSeconds is > 0 and var now && character.CurrentGameTimeSeconds < now)
            {
                // The table's sources it carries move with its clock (the recharge settle and the pool reads agree)
                character.ShiftTableSources(now - character.CurrentGameTimeSeconds);
                character.CurrentGameTimeSeconds = now;
            }
            var apply = await PlanAsync(character, request, ActionCost.For(costType));
            var outcome = await apply();
            character = await character.SaveAsync();
            return outcome;
        });

    /// <summary>Why <see cref="ChangeAsync"/> would refuse the activation for <paramref name="character"/> now, or null.</summary>
    public async Task<string?> RefusalAsync(CharacterEdit character, ActivationRequest request,
        ActionCostType costType = ActionCostType.OneAPOneFat)
    {
        try
        {
            await PlanAsync(character, request, ActionCost.For(costType));
            return null;
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
    }

    // Checks (throws InvalidOperationException when refused) and returns what makes the change. What the item's pools
    // gained from a limited outside source is settled first (in memory, for the checks; stored when the change is made)
    private async Task<Func<Task<ActivationOutcome>>> PlanAsync(CharacterEdit character, ActivationRequest request, ActionCost cost)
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
        string name = item.CustomName ?? template.Name;

        // Switching off reads no pool: nothing to settle
        var settled = request.Kind == ActivationKind.Deactivate ? null : await SettleRechargeAsync(character, item);
        var apply = request.Kind == ActivationKind.Use
            ? await PlanUseAsync(character, item, template, name, cost, settled)
            : await PlanToggleAsync(character, item, template, name, request.EffectName, request.Kind == ActivationKind.Activate,
                settled);
        return async () =>
        {
            await StoreRechargeAsync(settled);
            return await apply();
        };
    }

    /// <summary>
    /// A settled recharge (<see cref="SettleRechargeAsync"/>): the table it read (its sources as settled), the table time it
    /// read them at (a payment from a source reads them at the same moment) and what to store.
    /// </summary>
    private sealed record SettledRecharge(GameTable Table, long TableNow, ItemSourceRecharge.Settlement Settlement);

    // Items recharging from a limited outside source (design/POWERS.md "Built (stage 2d)"): what the item's pools gained
    // since they were last settled is drawn from the source before anything reads them (to pay, to start a drain), in
    // memory - the item, and the table a payment from the source reads - so a check changes nothing stored. Null when
    // none of its pools recharges from a source or it isn't at a table. clockOnTable: the character's clock is on the
    // table's (the time system brought it up to the table's as its round or skip began) and may be partway through a skip
    // whose end the table's clock already reads: the source is read as it stood at the character's moment, not at the
    // skip's end. Otherwise at the table's time (a lagging clock is put on it by Settle's shift).
    private async Task<SettledRecharge?> SettleRechargeAsync(CharacterEdit character, CharacterItem item, bool clockOnTable = false)
    {
        if (item.Template?.Pools.Any(p => !string.IsNullOrEmpty(p.RechargeSource)) != true)
            return null;
        var table = await _tableDal.GetTableForCharacterAsync(character.Id);
        if (table == null)
            return null;
        var tableNow = CharacterChronicle.TableTime(table);
        if (clockOnTable && character.CurrentGameTimeSeconds > 0)
            tableNow = Math.Min(tableNow, character.CurrentGameTimeSeconds);
        var settlement = ItemSourceRecharge.Settle([(character, [item])], table.Sources, tableNow);
        ItemSourceRecharge.Apply(settlement, [item], table.Sources);
        return new SettledRecharge(table, tableNow, settlement);
    }

    // The time system's settle (a trigger, a full-round switch-on completing), stored at once in its unit of work. Reading
    // the source failing doesn't fail the advance: the item power goes on with its pools as they read, and the returned
    // note (for its log line) says so
    private async Task<(SettledRecharge? Settled, string? Note)> SettleInTimeSystemAsync(CharacterEdit character, CharacterItem item,
        bool clockOnTable)
    {
        SettledRecharge? settled;
        try
        {
            settled = await SettleRechargeAsync(character, item, clockOnTable);
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            // The line can reach players: it says what happened, not the error
            return (null, " Its recharge from a limited source couldn't be settled this time.");
        }
        await StoreRechargeAsync(settled);
        return (settled, null);
    }

    private async Task StoreRechargeAsync(SettledRecharge? settled)
    {
        if (settled == null || settled.Settlement.IsEmpty)
            return;
        foreach (var draw in settled.Settlement.Draws)
            await _itemDal.SetPoolLevelAsync(draw.ItemId, draw.Kind, draw.Level);
        foreach (var (sourceId, state) in settled.Settlement.Sources)
            await _tableDal.SetPowerSourceStateAsync(settled.Table.Id, sourceId, state);
    }

    // The payment of an item power's pools (stage 3d: the item's battery or charges, mana, an outside source), checked: null
    // when it takes nothing; throws InvalidOperationException when it can't be paid. settled: the item's recharge as it was
    // settled (its table's sources drawn down in memory, and the moment they were read at), read in place of a fresh table
    private async Task<PoolPayment?> PlanPaymentAsync(CharacterEdit character, CharacterItem item, ItemTemplate template,
        IReadOnlyDictionary<string, int> spends, string what, SettledRecharge? settled = null)
    {
        if (spends.Count == 0)
            return null;
        GameTable? table = spends.Keys.Any(p => PowerPools.SourceOf(p) != null)
            ? settled?.Table ?? await _tableDal.GetTableForCharacterAsync(character.Id) : null;
        var tableNow = table == null ? character.CurrentGameTimeSeconds
            : settled != null ? settled.TableNow
            : CharacterChronicle.TableTime(table);
        var payment = await _pools.PlanAsync(character, table, tableNow, spends, what, item, template);
        if (payment.Refusal() is { } refusal)
            throw new InvalidOperationException(refusal);
        return payment;
    }

    // Equipped, or socketed in an item that is (design/POWERS.md "Sockets")
    private async Task<bool> InUseAsync(CharacterEdit character, CharacterItem item) =>
        item.IsEquipped
        || item.ContainerItemId.HasValue && ItemSockets.IsInUse(item, await _itemDal.GetCharacterItemsAsync(character.Id));

    // A power that drains the item's pool while on must have an amount left to drain once its cost is paid
    private static void CheckDrain(CharacterEdit character, CharacterItem item, ItemTemplate template, ItemEffectDefinition effect,
        string name, IReadOnlyDictionary<string, int> spends)
    {
        if (effect.Power?.Lasting is not { DrainPool: { } pool } lasting || PowerPools.ItemPoolOf(pool) is not { } kind)
            return;
        if (ItemPowers.Draining(character.Effects, item.Id, kind) != null)
            throw new InvalidOperationException(
                $"Something else of {name}'s is already draining its {ItemPoolKinds.Describe(kind).ToLowerInvariant()}: switch it off first.");
        var left = ItemPowers.ItemPoolNow(character, item, template, kind) - spends.GetValueOrDefault(pool);
        if (left < lasting.DrainAmount)
            throw new InvalidOperationException(
                $"{name}'s {ItemPoolKinds.Describe(kind).ToLowerInvariant()} is too low to keep {effect.Name} on ({lasting.DrainAmount} needed).");
    }

    private async Task<Func<Task<ActivationOutcome>>> PlanToggleAsync(CharacterEdit character, CharacterItem item, ItemTemplate template,
        string name, string? effectName, bool on, SettledRecharge? settled = null)
    {
        if (!await InUseAsync(character, item))
            throw new InvalidOperationException(
                $"{name} isn't equipped: only an equipped item's effects (or a socketed one's in an equipped item) can be turned on or off.");
        var toggleable = ToggleableEffects(template);
        if (toggleable.Count == 0)
            throw new InvalidOperationException($"{name} has no effect that can be turned on or off.");
        var effect = effectName == null
            ? toggleable.Count == 1
                ? toggleable[0]
                : throw new InvalidOperationException($"Name the effect: {string.Join(", ", toggleable.Select(e => e.Name))}.")
            : toggleable.FirstOrDefault(e => e.Name.Equals(effectName.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException(
                    $"{name} has no toggleable effect \"{effectName}\": {string.Join(", ", toggleable.Select(e => e.Name))}.");

        if (IsOn(character, item.Id, effect) == on)
            throw new InvalidOperationException($"{effect.Name} is already {(on ? "on" : "off")}.");
        // Suppressed on the character (stage 11): the power an item power's effect is can't be switched on while
        // suppressed - nothing paid, nothing turned on (switching one off is always allowed). The source is said
        // by its name: what the character carries, and the library's for any it doesn't (the third review's finding 6)
        if (on && effect.Power is { } power
            && PowerSuppression.Refusal(character, effect.Name, power,
                await PowerSuppression.MissingSourceNamesAsync(character, power, _sourceDal.GetSourceAsync))
                is { } suppressed)
            throw new InvalidOperationException(suppressed);
        // A light item's fuel (stage 14): lit, its light lasts as long as the fuel; empty, it won't light
        if (on)
            CheckFuel(item, template, effect, name);
        // An item power (stage 3d) takes its pool costs when it's switched on, paid when the switching starts
        var spends = on ? ItemPowers.Spends(effect) : new Dictionary<string, int>();
        var payment = on ? await PlanPaymentAsync(character, item, template, spends, $"{name}'s {effect.Name}", settled) : null;
        if (on)
            CheckDrain(character, item, template, effect, name, spends);
        // A rolled power's skill (stage 5e), before anything is paid
        if (on && ItemPowers.SkillRefusal(character, effect) is { } noSkill)
            throw new InvalidOperationException(noSkill);
        string costNote = spends.Count > 0 ? $", {ItemPowers.DescribeSpends(spends)}" : "";

        // Turning it on takes a full round or longer (lighting a torch): a full-round action, on when it completes
        int rounds = on ? ToggleOnRounds(effect) : 0;
        if (rounds > 0)
        {
            var payload = new FullRoundActionPayload
            {
                Kind = FullRoundActionKind.ItemToggle,
                Name = $"Turn on {effect.Name}",
                Rounds = rounds,
                ItemId = item.Id,
                EffectName = effect.Name
            };
            var toggleCost = new ActionCost(effect.ToggleApCost, 0);
            if (CombatService.LongActionRefusal(character, payload.Name, rounds, toggleCost) is { } refusal)
                throw new InvalidOperationException(refusal);
            return async () =>
            {
                string? broke = _combat.TakeLongAction(character, payload, toggleCost, isAction: false);
                if (payment != null)
                    await payment.PayAsync();
                string paid = effect.ToggleApCost > 0 || costNote.Length > 0
                    ? $" ({(effect.ToggleApCost > 0 ? $"{effect.ToggleApCost} AP" : "free")}{costNote})" : "";
                return new ActivationOutcome(
                    $"{character.Name} begins turning {effect.Name} on ({name}), taking {ActionDuration.Describe(rounds)}: " +
                    $"on {ActionDuration.WhenItTakesEffect(rounds)}{paid}", true, broke, rounds);
            };
        }

        if (effect.ToggleApCost > 0)
        {
            if (character.CannotActReason is { } cannotAct)
                throw new InvalidOperationException($"{cannotAct}: {character.Name} can't turn {effect.Name} {(on ? "on" : "off")}.");
            if (character.ActionPoints.Available < effect.ToggleApCost)
                throw new InvalidOperationException(Combat.FullRoundActions.HeldRefusal(character)
                    ?? $"{character.Name} doesn't have the AP to turn {effect.Name} {(on ? "on" : "off")} ({effect.ToggleApCost} AP).");
        }

        return async () =>
        {
            string paid = effect.ToggleApCost > 0 || costNote.Length > 0
                ? $" ({(effect.ToggleApCost > 0 ? $"{effect.ToggleApCost} AP" : "free")}{costNote})" : "";
            if (on)
            {
                if (payment != null)
                    await payment.PayAsync();
                // A rolled power (stage 5e): the wielder's skill; no multiple-action penalty (a toggle isn't an action)
                var roll = ItemPowers.IsRolled(effect) ? ItemPowers.Roll(character, effect, _dice) : null;
                if (roll is { Succeeded: false })
                {
                    // It fails: it stays off, but the toggle's AP is still paid (as it is when it comes on)
                    if (effect.ToggleApCost > 0)
                        character.ActionPoints.Pay(new ActionCost(effect.ToggleApCost, 0));
                    return new ActivationOutcome(
                        $"{character.Name} tries to turn {effect.Name} on ({name}), but it fails ({roll.Text}){paid}", false, null);
                }
                // ItemEffectService pays the toggle's AP (not an action) and adds the effect
                string burning = await TurnOnAsync(character, item, template, effect, name, paid: false);
                return new ActivationOutcome(roll != null
                    ? $"{character.Name} turns {effect.Name} on ({name}{burning}; {roll.Text}){paid}"
                    : $"{character.Name} turns {effect.Name} on ({name}{burning}){paid}", false, null);
            }
            var result = _itemEffects.ToggleImplantEffectOff(character, item.Id, effect);
            if (!result.Success)
                throw new InvalidOperationException(result.ErrorMessage ?? $"{effect.Name} couldn't be turned off.");
            return new ActivationOutcome($"{character.Name} turns {effect.Name} off ({name}){paid}", false, null);
        };
    }

    // Why the item's On Use powers can't be applied now (stage 11), or null: an effect whose power carries a tag
    // suppressed on the character, or draws on an outside source cut off for it. The source is said by its name:
    // the lookup the caller loaded for the ones the character doesn't carry (the third review's finding 6)
    private static string? SuppressedUseRefusal(CharacterEdit character, ItemTemplate template,
        Func<string, string?>? sourceName) =>
        OnUseEffects(template)
            .Select(e => e.Power is { } power ? PowerSuppression.Refusal(character, e.Name, power, sourceName) : null)
            .FirstOrDefault(r => r != null);

    // The name lookup for the item's On Use powers' outside sources (the third review's finding 6)
    private Task<Func<string, string?>?> UseSourceNamesAsync(CharacterEdit character, ItemTemplate template) =>
        PowerSuppression.MissingSourceNamesAsync(character,
            OnUseEffects(template).Select(e => e.Power).OfType<PowerSettings>()
                .SelectMany(power => PowerSuppression.SourceIdsOf(power) ?? []),
            _sourceDal.GetSourceAsync);

    // A light item's fuel (stage 14): empty, it won't light
    private static void CheckFuel(CharacterItem item, ItemTemplate template, ItemEffectDefinition effect, string name)
    {
        if (Burns(template, effect) && ItemFuel.Stored(item, template) <= 0)
            throw new InvalidOperationException(ItemFuel.UsedUpWhenBurnedOut(template)
                ? $"{name} has burned out."
                : $"{name} is empty: the GM sets its burn time when it's refilled.");
    }

    private static bool Burns(ItemTemplate template, ItemEffectDefinition effect) =>
        ItemFuel.Burns(template) && EffectLights.Of(effect.BehaviorState) != null;

    // Turns the effect on (ItemEffectService adds it, paying its toggle AP unless already paid); a fuel light lasts as
    // long as the fuel. Returns what the log adds about the burn time ("", or ", 1 hour of burn time").
    private async Task<string> TurnOnAsync(CharacterEdit character, CharacterItem item, ItemTemplate template,
        ItemEffectDefinition effect, string name, bool paid)
    {
        var result = await _itemEffects.ToggleImplantEffectOnAsync(character, item.Id, effect, paid);
        if (!result.Success)
            throw new InvalidOperationException(result.ErrorMessage ?? $"{effect.Name} couldn't be turned on.");
        var burning = "";
        if (Burns(template, effect) && result.AppliedEffects.FirstOrDefault() is { CreatedAtEpochSeconds: { } lit } applied)
        {
            // It goes out when the fuel runs out: the time system ends it then (the character's
            // save writes back what's left if it goes out sooner, ItemFuel)
            var fuel = ItemFuel.Stored(item, template);
            applied.ExpiresAtEpochSeconds = lit + fuel;
            // This is the fuel light: only it burns the item's fuel (ItemFuel.IsFuelLight)
            applied.BehaviorState = ItemFuel.MarkFuelLight(applied.BehaviorState);
            burning = $", {ItemFuel.Describe(fuel)} of burn time";
        }
        // After the fuel: a drain ends it sooner if its pool runs dry first, keeping the fuel's end as its own
        return burning + StartDrain(character, item, template, effect, result.AppliedEffects.FirstOrDefault());
    }

    // An item power that drains its item's pool while on (stage 3d): the effect records the drain and goes off when the pool
    // can't pay the next amount (its own expiry, so the time system and time skips need nothing); switched off sooner, the
    // character's save writes back what's left (ItemPowers.Ended). Returns what the log adds (", draining 1 battery a minute").
    private static string StartDrain(CharacterEdit character, CharacterItem item, ItemTemplate template, ItemEffectDefinition effect,
        EffectRecord? applied)
    {
        if (applied == null || effect.Power?.Lasting is not { DrainPool: { } pool } lasting
            || PowerPools.ItemPoolOf(pool) is not { } kind || lasting.DrainAmount < 1 || lasting.DrainSeconds < 1)
            return "";
        var now = character.CurrentGameTimeSeconds;
        var drain = new ItemPowers.Drain(kind, lasting.DrainAmount, lasting.DrainSeconds,
            ItemPowers.ItemPoolNow(character, item, template, kind), now, applied.ExpiresAtEpochSeconds);
        applied.ExpiresAtEpochSeconds = ItemPowers.ExpiresAt(drain);
        applied.BehaviorState = ItemPowers.MarkDrain(applied.BehaviorState, drain);
        return $", draining {lasting.DrainAmount} {ItemPoolKinds.Describe(kind).ToLowerInvariant()} every {ItemFuel.Describe(lasting.DrainSeconds)}";
    }

    private async Task<Func<Task<ActivationOutcome>>> PlanUseAsync(CharacterEdit character, CharacterItem item, ItemTemplate template,
        string name, ActionCost cost, SettledRecharge? settled = null)
    {
        if (!IsUsable(template))
            throw new InvalidOperationException($"{name} can't be used.");
        bool usedUp = IsUsedUp(template);
        if (usedUp && item.IsEquipped)
            throw new InvalidOperationException($"Unequip {name} before using it up.");
        if (character.CannotActReason is { } cannotAct)
            throw new InvalidOperationException($"{cannotAct}: {character.Name} can't use {name}.");
        // An item power (stage 3d: a wand's charges) takes its On Use effects' pool costs, paid with the action
        var spends = ItemPowers.Spends(OnUseEffects(template));
        // A rolled power's skill (stage 5e), before anything is paid
        if (OnUseEffects(template).Select(e => ItemPowers.SkillRefusal(character, e)).FirstOrDefault(r => r != null) is { } noSkill)
            throw new InvalidOperationException(noSkill);
        // Suppressed on the character (stage 11), before anything is paid: an On Use power's effect can't be applied
        if (SuppressedUseRefusal(character, template, await UseSourceNamesAsync(character, template)) is { } useSuppressed)
            throw new InvalidOperationException(useSuppressed);
        var payment = await PlanPaymentAsync(character, item, template, spends, name, settled);
        string costNote = spends.Count > 0 ? $", {ItemPowers.DescribeSpends(spends)}" : "";

        // Using it takes a full round or longer: a full-round action, the use happens when it completes
        int rounds = UseRounds(template);
        if (rounds > 0)
        {
            var payload = new FullRoundActionPayload { Kind = FullRoundActionKind.ItemUse, Name = $"Use {name}", Rounds = rounds, ItemId = item.Id };
            if (CombatService.LongActionRefusal(character, payload.Name, rounds, cost) is { } refusal)
                throw new InvalidOperationException(refusal);
            return async () =>
            {
                string? broke = _combat.TakeLongAction(character, payload, cost);
                if (payment != null)
                    await payment.PayAsync();
                return new ActivationOutcome(
                    $"{character.Name} begins using {name}, taking {ActionDuration.Describe(rounds)}: it takes effect " +
                    $"{ActionDuration.WhenItTakesEffect(rounds)} ({EquipmentService.Describe(cost)}{costNote})", true, broke, rounds);
            };
        }

        if (!character.ActionPoints.CanPay(cost))
            throw new InvalidOperationException(Combat.FullRoundActions.HeldRefusal(character)
                ?? $"{character.Name} doesn't have the AP and FAT to use {name} ({EquipmentService.Describe(cost)}).");

        return async () =>
        {
            string? broke = CombatService.EndConcentrationForAction(character, $"Used {name}");
            // The roll's multiple-action penalty is read before the action is counted (stage 5e)
            var penalty = ActionAbilityScore.MultipleActionPenalty(character);
            _combat.PayAction(character, cost);
            if (payment != null)
                await payment.PayAsync();
            string what = await ApplyUseAsync(character, item, template, name, usedUp, penalty);
            return new ActivationOutcome($"{character.Name} uses {name}{what} ({EquipmentService.Describe(cost)}{costNote})", true, broke);
        };
    }

    // Uses up a consumable, then applies the item's On Use effects (none if it couldn't be used up); returns what the
    // log adds (": Healing (3 rounds)")
    private async Task<string> ApplyUseAsync(CharacterEdit character, CharacterItem item, ItemTemplate template, string name,
        bool usedUp, int multipleActionPenalty = 0)
    {
        if (usedUp)
        {
            item.StackSize -= 1;
            var result = await _items.UpdateItemAsync(character.Id, item);
            if (!result.Success)
                throw new InvalidOperationException(result.ErrorMessage ?? $"{name} couldn't be used up.");
        }

        // A used-up item's effects outlive it, so they don't point at it
        var applied = new List<string>();
        foreach (var definition in OnUseEffects(template))
        {
            // A rolled power (stage 5e): the wielder's skill, with the action's multiple-action penalty; a failure
            // skips the effect. A consumable is used up whatever the rolls.
            var roll = ItemPowers.IsRolled(definition)
                ? ItemPowers.Roll(character, definition, _dice, multipleActionPenalty)
                : null;
            if (roll is { Succeeded: false })
            {
                applied.Add($"{definition.Name} fails ({roll.Text})");
                continue;
            }
            var effect = await _effectPortal.CreateChildAsync(definition, usedUp ? (Guid?)null : item.Id,
                character.CurrentGameTimeSeconds);
            // Stage 11: what put the effect on (the item power's tags and the outside sources its cost drew on)
            effect.BehaviorState = ItemPowers.StampPower(effect.BehaviorState, definition);
            if (character.Effects.AddEffect(effect))
                applied.Add(AppliedEntry(definition, roll));
        }

        return applied.Count > 0 ? $": {string.Join(", ", applied)}" : " (no effects recorded: the GM applies it)";
    }

    // What the log says of an applied On Use effect: its rounds, and its roll's text when it was rolled (stage 5e)
    private static string AppliedEntry(ItemEffectDefinition definition, ItemPowers.ItemPowerRoll? roll) =>
        definition.DurationRounds is { } rounds
            ? roll != null
                ? $"{definition.Name} ({rounds} rounds; {roll.Text})"
                : $"{definition.Name} ({rounds} rounds)"
            : roll != null
                ? $"{definition.Name} ({roll.Text})"
                : definition.Name;

    /// <summary>
    /// Switches an item power on by itself (decision 18, design/POWERS.md "Built (stage 3d)"): its wearer hurt, at low health, or
    /// combat starting (<see cref="ItemPowers.Due"/>). Free (no AP, not an action, whatever the wearer can do), but its pool costs
    /// are paid; one that can't pay them, or can't stay on, doesn't come on. On the character in memory (the caller saves it,
    /// inside its unit of work). Returns the log line, either way. <paramref name="clockOnTable"/>: the time system's round or
    /// skip, whose character clock is on the table's (possibly partway through a skip): an item recharging from a limited
    /// source is settled at the character's moment.
    /// </summary>
    public async Task<string> TriggerAsync(CharacterEdit character, ItemPowers.DueTrigger due, bool clockOnTable = false)
    {
        var name = due.Item.CustomName ?? due.Template.Name;
        var why = ItemPowers.Describe(due.Why);
        try
        {
            if (IsOn(character, due.Item.Id, due.Effect))
                throw new InvalidOperationException($"{due.Effect.Name} is already on");
            // Suppressed on the character (stage 11): the power can't switch itself on while suppressed, and the
            // line below reads as a trigger that can't fire. The source is said by its name: what the character
            // carries, and the library's for any it doesn't (the third review's finding 6)
            if (due.Effect.Power is { } power
                && PowerSuppression.Refusal(character, due.Effect.Name, power,
                    await PowerSuppression.MissingSourceNamesAsync(character, power, _sourceDal.GetSourceAsync))
                    is { } suppressed)
                throw new InvalidOperationException(suppressed);
            CheckFuel(due.Item, due.Template, due.Effect, name);
            // What its pools gained from a limited source is drawn first (stored now: the caller's unit of work), so a
            // trigger in the middle of a time skip pays from what the source gave, not from free recharge
            var (settled, unsettled) = await SettleInTimeSystemAsync(character, due.Item, clockOnTable);
            var spends = ItemPowers.Spends(due.Effect);
            // A source it pays from is read at the same moment the recharge was settled at
            var payment = await PlanPaymentAsync(character, due.Item, due.Template, spends, $"{name}'s {due.Effect.Name}", settled);
            CheckDrain(character, due.Item, due.Template, due.Effect, name, spends);
            string costNote = spends.Count > 0 ? $" ({ItemPowers.DescribeSpends(spends)})" : "";
            // A rolled power (stage 5e): the wielder's skill, no multiple-action penalty (a trigger is free)
            var roll = ItemPowers.IsRolled(due.Effect) ? ItemPowers.Roll(character, due.Effect, _dice) : null;
            if (roll is { Succeeded: false })
            {
                // It fails: it stays off, but its costs are still paid
                if (payment != null)
                    await payment.PayAsync();
                return $"{character.Name}'s {due.Effect.Name} ({name}) would switch itself on ({why}), but its roll fails ({roll.Text}){costNote}.{unsettled}";
            }
            // On first, then paid (off a drain it just started, if it drains the same pool): a power that can't come on spends nothing
            string burning = await TurnOnAsync(character, due.Item, due.Template, due.Effect, name, paid: true);
            if (payment != null)
            {
                try
                {
                    await payment.PayAsync();
                }
                catch (InvalidOperationException)
                {
                    // Not paid: it doesn't stay on
                    foreach (var on in character.Effects.Where(e => e.SourceItemId == due.Item.Id && e.Name == due.Effect.Name).ToList())
                        character.Effects.RemoveEffect(on.Id);
                    throw;
                }
            }
            return roll != null
                ? $"{character.Name}'s {due.Effect.Name} switches itself on ({name}{burning}; {why}; {roll.Text}){costNote}.{unsettled}"
                : $"{character.Name}'s {due.Effect.Name} switches itself on ({name}{burning}; {why}){costNote}.{unsettled}";
        }
        catch (InvalidOperationException ex)
        {
            return $"{character.Name}'s {due.Effect.Name} ({name}) would switch itself on ({why}), but doesn't: {ex.Message.TrimEnd('.')}.";
        }
    }

    /// <summary>
    /// Carries out an item use or toggle that took a full round or longer, when its full-round action completes
    /// (<see cref="FullRoundActionCompleter"/>, from the time system and solo play): on the character in memory (the
    /// caller saves it), nothing more paid. The item is checked again as it is now: still the character's, still
    /// equipped for a toggle (and not on already, and with fuel), not equipped for a use that uses it up. Returns
    /// the log line: what happened, or why it didn't ("not carried out").
    /// </summary>
    public async Task<string> CompleteAsync(CharacterEdit character, FullRoundActionPayload payload)
    {
        string what = payload.Kind == FullRoundActionKind.ItemToggle ? $"turning {payload.EffectName} on" : payload.Name;
        try
        {
            // As a check isn't rolled for a character who can't act now (CompleteFullRoundCheck)
            if (character.CannotActReason is { } cannotAct)
                throw new InvalidOperationException(cannotAct);
            if (payload.ItemId is not { } itemId)
                throw new InvalidOperationException("no item was recorded");
            CharacterItem item;
            try
            {
                item = await _itemDal.GetItemAsync(itemId);
            }
            catch (NotFoundException)
            {
                throw new InvalidOperationException("the item no longer exists");
            }
            if (item.OwnerCharacterId != character.Id)
                throw new InvalidOperationException($"the item is no longer {character.Name}'s");
            var template = item.Template ?? throw new InvalidOperationException("the item's template no longer exists");
            string name = item.CustomName ?? template.Name;

            if (payload.Kind == FullRoundActionKind.ItemToggle)
            {
                if (!await InUseAsync(character, item))
                    throw new InvalidOperationException($"{name} isn't equipped");
                var effect = ToggleableEffects(template).FirstOrDefault(e => e.Name.Equals(payload.EffectName, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException($"{name} no longer has the effect {payload.EffectName}");
                if (IsOn(character, item.Id, effect))
                    throw new InvalidOperationException($"{effect.Name} is already on");
                // Suppressed on the character now (stage 11): as the cast that completed while suppressed, it
                // isn't carried out. The source is said by its name: what the character carries, and the
                // library's for any it doesn't (the third review's finding 6)
                if (effect.Power is { } power
                    && PowerSuppression.Refusal(character, effect.Name, power,
                        await PowerSuppression.MissingSourceNamesAsync(character, power, _sourceDal.GetSourceAsync))
                        is { } suppressed)
                    throw new InvalidOperationException(suppressed);
                CheckFuel(item, template, effect, name);
                // A rolled power (stage 5e): rolled when the full round completes (no multiple-action penalty)
                var roll = ItemPowers.IsRolled(effect) ? ItemPowers.Roll(character, effect, _dice) : null;
                if (roll is { Succeeded: false })
                    return $"{character.Name}'s turning {effect.Name} on is done, but it fails ({roll.Text}).";
                // A drain starts from what its pool holds: what it gained from a limited source is drawn first
                var (_, unsettled) = await SettleInTimeSystemAsync(character, item, clockOnTable: true);
                string burning = await TurnOnAsync(character, item, template, effect, name, paid: true);
                return $"{character.Name} turns {effect.Name} on ({name}{burning}).{unsettled}";
            }

            bool usedUp = IsUsedUp(template);
            if (usedUp && item.IsEquipped)
                throw new InvalidOperationException($"{name} is equipped");
            if (OnUseEffects(template).Select(e => ItemPowers.SkillRefusal(character, e)).FirstOrDefault(r => r != null) is { } noSkill)
                throw new InvalidOperationException(noSkill.TrimEnd('.'));
            if (SuppressedUseRefusal(character, template, await UseSourceNamesAsync(character, template)) is { } useSuppressed)
                throw new InvalidOperationException(useSuppressed.TrimEnd('.'));
            return $"{character.Name} uses {name}{await ApplyUseAsync(character, item, template, name, usedUp, 0)}.";
        }
        catch (InvalidOperationException ex)
        {
            return $"{character.Name}'s {what} is done, but not carried out: {ex.Message}.";
        }
    }
}
