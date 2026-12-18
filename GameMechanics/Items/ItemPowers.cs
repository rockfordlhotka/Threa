using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameMechanics.Powers;
using Threa.Dal.Dto;

namespace GameMechanics.Items;

/// <summary>
/// Items' powers (design/POWERS.md "Built (stage 3d)"; decisions 17, 18 and 22): an item effect with power settings
/// (<see cref="ItemEffectDefinition.Power"/>) takes its pool costs when it is switched on or its item used (the item's
/// battery or charges, mana, an outside source: <see cref="PowerPoolPayment"/>), may drain a pool while it's on
/// (<see cref="PowerLasting.DrainPool"/>), and may switch itself on (<see cref="PowerSettings.Triggers"/>). An item power has
/// no roll unless it names the wielder's skill (<see cref="PowerCheck.Skill"/>, stage 5e). An effect without power settings
/// plays as it always has.
/// </summary>
public static class ItemPowers
{
    /// <summary>What switching <paramref name="effect"/> on or using its item takes from each pool kind (none without power settings).</summary>
    public static IReadOnlyDictionary<string, int> Spends(ItemEffectDefinition effect) => Spends([effect]);

    /// <summary>What <paramref name="effects"/> take together from each pool kind (an item used: each On Use effect's).</summary>
    public static IReadOnlyDictionary<string, int> Spends(IEnumerable<ItemEffectDefinition> effects)
    {
        var spends = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var cost in effects.SelectMany(e => e.Power?.PoolCosts ?? []).Where(c => c.Amount > 0 && !string.IsNullOrEmpty(c.Pool)))
            spends[cost.Pool] = spends.GetValueOrDefault(cost.Pool) + cost.Amount;
        return spends;
    }

    /// <summary>"2 battery, 1 fire mana", or "" for nothing.</summary>
    public static string DescribeSpends(IReadOnlyDictionary<string, int> spends) =>
        string.Join(", ", spends.Select(s => $"{s.Value} {PowerPools.Describe(s.Key)}"));

    /// <summary>
    /// Why <paramref name="power"/> can't be an item effect's power settings on a template with <paramref name="templatePools"/> (null: not known), or null: its pools
    /// name a school's mana, an outside source or one of the item's own pools (battery, charges: one the item has) -
    /// **(default)** never the any-one-school mana (decision 51): an item names its pools; its
    /// generic points, X and pump are a cast's, not an item's, and so is its roll unless it names the wielder's skill
    /// (<see cref="PowerCheck.Skill"/>, stage 5e: then a fixed-TV check against a TV of 1 or more); a drain needs one of
    /// the item's pools, an amount and how often; triggers only for a switchable effect, and low health at 1 or more.
    /// </summary>
    public static string? SettingsRefusal(PowerSettings power, List<ItemPoolDefinition>? templatePools, bool toggleable)
    {
        foreach (var cost in power.PoolCosts)
        {
            if (string.IsNullOrWhiteSpace(cost.Pool))
                return "Each cost needs a pool.";
            if (cost.Amount < 1)
                return "Each cost takes 1 or more.";
            if (PowerPools.IsAnyMana(cost.Pool))
                return "An item's power names its pools: a cost is a school's mana, an outside source or the item's own, not mana of any one school.";
            if (PowerPools.ItemPoolOf(cost.Pool) is { } kind && ItemPoolMissing(templatePools, kind) is { } missing)
                return missing;
            if (PowerPools.ItemPoolOf(cost.Pool) == null && PowerPools.SchoolOf(cost.Pool) == null && PowerPools.SourceOf(cost.Pool) == null)
                return $"An item's power draws on its own battery or charges, a school's mana or an outside source, not \"{cost.Pool}\".";
        }
        if (power.GenericCost > 0 || power.VariableCost || power.Pump.Fatigue)
            return "An item's power has no generic points, X or pump: those are a cast's.";
        if (!string.IsNullOrWhiteSpace(power.Check.Skill))
        {
            if (power.Check.Kind != PowerCheckKind.FixedTV)
                return "An item's power rolled with a skill is rolled against a fixed TV.";
            if (power.Check.TV < 1)
                return "Its TV is 1 or more.";
        }
        if (!string.IsNullOrEmpty(power.Lasting.DrainPool))
        {
            if (!toggleable)
                return "Only an effect that is switched on and off drains while it's on.";
            if (PowerPools.ItemPoolOf(power.Lasting.DrainPool) is not { } kind)
                return "A drain takes from the item's own battery or charges.";
            if (ItemPoolMissing(templatePools, kind) is { } missing)
                return missing;
            if (power.Lasting.DrainAmount < 1 || power.Lasting.DrainSeconds < 1)
                return "A drain needs how much and how often.";
        }
        if (power.Triggers != PowerTriggers.None)
        {
            if (!toggleable)
                return "Only an effect that is switched on and off can switch itself on.";
            if (power.Triggers.HasFlag(PowerTriggers.LowHealth) && power.LowHealthAt < 1)
                return "Low health is FAT or VIT at 1 or more.";
        }
        return null;
    }

    private static string? ItemPoolMissing(List<ItemPoolDefinition>? templatePools, string kind) =>
        kind == ItemPoolKinds.Fuel ? "A light's fuel burns while it's lit: a power draws on a battery or charges."
        : templatePools != null && templatePools.Find(kind) is not { Max: > 0 }
            ? $"The item has no {ItemPoolKinds.Describe(kind).ToLowerInvariant()} pool: add one on its Basic tab."
            : null;

    // --- The roll (stage 5e) ---

    /// <summary>An item power rolled with its wielder's skill: the roll's result, for the log.</summary>
    public sealed record ItemPowerRoll(bool Succeeded, int SuccessValue, string Text);

    /// <summary>Whether <paramref name="effect"/>'s power is rolled with its wielder's skill (stage 5e).</summary>
    public static bool IsRolled(ItemEffectDefinition effect) => !string.IsNullOrWhiteSpace(effect.Power?.Check.Skill);

    /// <summary>
    /// Why <paramref name="effect"/>'s power can't be rolled for <paramref name="character"/> (the skill it names isn't one
    /// the game defines), or null: checked before anything is paid.
    /// </summary>
    public static string? SkillRefusal(CharacterEdit character, ItemEffectDefinition effect) =>
        IsRolled(effect) && SkillLookup.Resolve(character, effect.Power!.Check.Skill!, character.SkillDefinitions) == null
            ? $"{effect.Name} is rolled with \"{effect.Power.Check.Skill}\", which isn't a skill the game defines: the GM fixes it in the item editor."
            : null;

    /// <summary>
    /// Rolls <paramref name="effect"/>'s power for <paramref name="character"/> (stage 5e): the AS of the skill its settings
    /// name (<see cref="SkillLookup.Resolve"/>: level 0 when unlearned) + <paramref name="multipleActionPenalty"/> + 4dF+
    /// against the check's TV. Null when the effect isn't rolled. Check <see cref="SkillRefusal"/> before paying.
    /// </summary>
    /// <exception cref="InvalidOperationException">The skill it names isn't one the game defines.</exception>
    public static ItemPowerRoll? Roll(CharacterEdit character, ItemEffectDefinition effect, IDiceRoller dice,
        int multipleActionPenalty = 0)
    {
        if (!IsRolled(effect))
            return null;
        var skillName = effect.Power!.Check.Skill!;
        var skill = SkillLookup.Resolve(character, skillName, character.SkillDefinitions)
            ?? throw new InvalidOperationException($"The skill \"{skillName}\" isn't one the game defines.");
        var tv = effect.Power.Check.TV;
        var roll = dice.Roll4dFPlus();
        var abilityScore = skill.AbilityScore + multipleActionPenalty;
        var sv = abilityScore + roll - tv;
        var text = $"{skill.Name} {abilityScore} {(roll < 0 ? "-" : "+")} {Math.Abs(roll)} = {abilityScore + roll} vs TV {tv}, SV {PowerCasting.Signed(sv)}";
        return new ItemPowerRoll(sv >= 0, sv, text);
    }

    /// <summary>
    /// What <paramref name="item"/> holds of its pool <paramref name="kind"/> now: while one of its effects drains it, what that
    /// has left (<see cref="DrainLevel"/>); else as stored, with what came back since (<see cref="ItemPools.Current"/>).
    /// </summary>
    public static long ItemPoolNow(CharacterEdit character, CharacterItem item, ItemTemplate template, string kind)
    {
        var now = character.CurrentGameTimeSeconds;
        if (Draining(character.Effects, item.Id, kind) is { } drain)
            return DrainLevel(drain, now);
        // A drain that ended since the character was loaded (run dry, switched off) and isn't written back yet: what it left,
        // less anything paid from the pool since (the stored level, lower then)
        if (Ended(character.Effects.Removed, now).LastOrDefault(e => e.ItemId == item.Id && e.Kind == kind) is { } ended)
            return template.Pools.Find(kind) is { } pool ? Math.Min(ended.Level, ItemPools.Current(item, pool, now)) : ended.Level;
        if (template.Pools.Find(kind) is not { } definition)
            return 0;
        return ItemPools.Current(item, definition, now,
            string.IsNullOrEmpty(definition.RechargeSource) ? null : character.SourceOutagesFor(definition.RechargeSource));
    }

    /// <summary>Why <paramref name="amount"/> can't be taken from <paramref name="item"/>'s pool <paramref name="kind"/> now, or null.</summary>
    public static string? ItemPoolRefusal(CharacterEdit character, CharacterItem? item, ItemTemplate? template, string kind,
        int amount, string what)
    {
        if (item == null || template == null)
            return $"{what} draws on an item's {ItemPoolKinds.Describe(kind).ToLowerInvariant()}: only an item's power can.";
        var name = item.CustomName ?? template.Name;
        if (template.Pools.Find(kind) is not { Max: > 0 })
            return $"{name} has no {ItemPoolKinds.Describe(kind).ToLowerInvariant()}.";
        var now = ItemPoolNow(character, item, template, kind);
        return now < amount
            ? now <= 0
                ? $"{name}'s {ItemPoolKinds.Describe(kind).ToLowerInvariant()} is empty ({amount} needed)."
                : $"{name} has only {now} in its {ItemPoolKinds.Describe(kind).ToLowerInvariant()} ({amount} needed)."
            : null;
    }

    // --- Draining while on ---

    /// <summary>The key of an effect's state that says it drains its item's pool, and how (<see cref="Drain"/>).</summary>
    public const string DrainKey = "ItemDrain";

    /// <summary>
    /// A switched-on item power draining its item's pool <paramref name="Kind"/>: <paramref name="Amount"/> every
    /// <paramref name="Seconds"/> from <paramref name="Level"/> at game time <paramref name="At"/> (when it came on, or when its
    /// level last changed: a payment from the pool, the GM). <paramref name="OwnExpiry"/>: when the effect would end without the
    /// drain (its duration, a light's fuel), or null.
    /// </summary>
    public sealed record Drain(string Kind, int Amount, int Seconds, long Level, long At, long? OwnExpiry = null);

    /// <summary>When an effect draining <paramref name="drain"/> ends: when the pool can't pay, or its own end if sooner.</summary>
    public static long ExpiresAt(Drain drain) =>
        Math.Min(drain.At + Lasts(drain), drain.OwnExpiry ?? long.MaxValue);

    /// <summary>
    /// The pool <paramref name="kind"/> of <paramref name="itemId"/> changed to <paramref name="level"/> while an effect drains it (a
    /// payment from it, the GM setting it): the drain goes on from there, now, and ends when that runs dry. False when nothing
    /// drains it.
    /// </summary>
    public static bool Rebase(CharacterEdit character, Guid itemId, string kind, long level)
    {
        var effect = character.Effects.FirstOrDefault(e => e.SourceItemId == itemId && e.IsActive
            && DrainOf(e.BehaviorState) is { } d && d.Kind == kind);
        if (effect == null || DrainOf(effect.BehaviorState) is not { } drain)
            return false;
        var rebased = drain with { Level = Math.Max(0, level), At = character.CurrentGameTimeSeconds };
        effect.BehaviorState = MarkDrain(effect.BehaviorState, rebased);
        effect.ExpiresAtEpochSeconds = ExpiresAt(rebased);
        return true;
    }

    /// <summary>How long a drain lasts: until the pool can't pay the next amount.</summary>
    public static long Lasts(Drain drain) =>
        drain.Amount <= 0 || drain.Seconds <= 0 ? 0 : drain.Level / drain.Amount * drain.Seconds;

    /// <summary>What a drain has left at game time <paramref name="now"/>: an amount gone each whole period since it came on.</summary>
    public static long DrainLevel(Drain drain, long now)
    {
        if (drain.Amount <= 0 || drain.Seconds <= 0 || now <= drain.At)
            return drain.Level;
        return Math.Max(0, drain.Level - (now - drain.At) / drain.Seconds * drain.Amount);
    }

    /// <summary>
    /// <paramref name="behaviorState"/> with what put an effect on recorded in it (design/POWERS.md "Built (stage
    /// 11)"): the item power's tags and the outside sources its cost drew on, so suppression and dispel can read
    /// them back off the effect itself. An effect without power settings is left as it is (it carries no tags and
    /// is never suppressed or dispelled by tag); every other key is kept.
    /// </summary>
    public static string? StampPower(string? behaviorState, ItemEffectDefinition definition) =>
        definition.Power is { } power
            ? Effects.EffectState.WithPower(behaviorState, power.Tags, PowerSuppression.SourceIdsOf(power))
            : behaviorState;

    /// <summary><paramref name="behaviorState"/> marked as draining (<see cref="DrainKey"/>), every other key kept.</summary>
    public static string MarkDrain(string? behaviorState, Drain drain)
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
        state[DrainKey] = JsonSerializer.SerializeToNode(drain);
        return state.ToJsonString();
    }

    /// <summary>The drain an effect's state records (<see cref="MarkDrain"/>), or null.</summary>
    public static Drain? DrainOf(string? behaviorState)
    {
        if (string.IsNullOrWhiteSpace(behaviorState) || !behaviorState.Contains(DrainKey, StringComparison.Ordinal))
            return null;
        try
        {
            return JsonNode.Parse(behaviorState) is JsonObject state && state[DrainKey] is JsonObject node
                ? node.Deserialize<Drain>()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The drain on <paramref name="itemId"/>'s pool <paramref name="kind"/> among <paramref name="effects"/>, or null.</summary>
    public static Drain? Draining(IEnumerable<EffectRecord> effects, Guid itemId, string kind) =>
        effects.Where(e => e.SourceItemId == itemId && e.IsActive)
            .Select(e => DrainOf(e.BehaviorState))
            .FirstOrDefault(d => d != null && d.Kind == kind);

    /// <summary>A drain that ended: the item, its pool kind and what it had left then.</summary>
    public sealed record EndedDrain(Guid ItemId, string Kind, long Level);

    /// <summary>
    /// Of the effects removed from a character since it was loaded (<see cref="EffectList.Removed"/>: switched off, unequipped,
    /// run dry, removed by the GM), the draining ones, with what each left at game time <paramref name="now"/> (or when it ran
    /// dry). <see cref="ItemManagementService.WriteBackDrainsAsync"/> writes their pools back.
    /// </summary>
    public static IReadOnlyList<EndedDrain> Ended(IEnumerable<EffectRecord> removed, long now) =>
        removed
            .Where(e => e.SourceItemId.HasValue)
            .Select(e => (Effect: e, Drain: DrainOf(e.BehaviorState)))
            .Where(x => x.Drain != null)
            .Select(x => new EndedDrain(x.Effect.SourceItemId!.Value, x.Drain!.Kind,
                DrainLevel(x.Drain, x.Effect.ExpiresAtEpochSeconds is { } expires ? Math.Min(now, expires) : now)))
            .ToList();

    // --- Triggers ---

    /// <summary>
    /// What the end of a round did to a character's health, for its items' triggers: FAT and VIT before and after the pools
    /// were applied, and whether it took FAT or VIT damage (pending damage applied).
    /// </summary>
    public sealed record RoundHealth(int FatigueBefore, int FatigueAfter, int VitalityBefore, int VitalityAfter, bool Hurt)
    {
        /// <summary>Whether FAT or VIT fell to <paramref name="at"/> or below this round (from above it).</summary>
        public bool FellTo(int at) =>
            FatigueBefore > at && FatigueAfter <= at || VitalityBefore > at && VitalityAfter <= at;
    }

    /// <summary>An item power due to switch itself on: the item, its effect, and what set it off.</summary>
    public sealed record DueTrigger(CharacterItem Item, ItemTemplate Template, ItemEffectDefinition Effect, PowerTriggers Why);

    /// <summary>
    /// The item powers of <paramref name="character"/>'s equipped items due to switch themselves on: off, and set off by the
    /// round's <paramref name="health"/> (hurt, low health) or by combat starting (<paramref name="combatStarting"/>). Not for
    /// the dead. Pure: the time system asks after each round (and a time skip stops after a round that sets one off).
    /// </summary>
    public static IReadOnlyList<DueTrigger> Due(CharacterEdit character, RoundHealth? health, bool combatStarting = false)
    {
        if (character.IsDead)
            return [];
        var due = new List<DueTrigger>();
        foreach (var held in character.GetEquippedItems() ?? [])
        {
            foreach (var effect in ItemActivationService.ToggleableEffects(held.Template))
            {
                if (effect.Power is not { Triggers: not PowerTriggers.None } power)
                    continue;
                var why = PowerTriggers.None;
                if (combatStarting && power.Triggers.HasFlag(PowerTriggers.CombatStarts))
                    why = PowerTriggers.CombatStarts;
                else if (health is { Hurt: true } && power.Triggers.HasFlag(PowerTriggers.Hurt))
                    why = PowerTriggers.Hurt;
                else if (health != null && power.Triggers.HasFlag(PowerTriggers.LowHealth) && health.FellTo(power.LowHealthAt))
                    why = PowerTriggers.LowHealth;
                if (why != PowerTriggers.None && !ItemActivationService.IsOn(character, held.Item.Id, effect))
                    due.Add(new DueTrigger(held.Item, held.Template, effect, why));
            }
        }
        return due;
    }

    /// <summary>Whether any of <paramref name="character"/>'s equipped items can switch itself on by <paramref name="trigger"/>.</summary>
    public static bool HasTrigger(CharacterEdit character, PowerTriggers trigger) =>
        (character.GetEquippedItems() ?? []).Any(held => ItemActivationService.ToggleableEffects(held.Template)
            .Any(e => e.Power is { } power && power.Triggers.HasFlag(trigger)));

    /// <summary>"is hurt", "is at low health", "combat starts": what set a trigger off, for the log.</summary>
    public static string Describe(PowerTriggers why) => why switch
    {
        PowerTriggers.Hurt => "hurt",
        PowerTriggers.LowHealth => "low health",
        PowerTriggers.CombatStarts => "combat starting",
        _ => why.ToString()
    };
}
