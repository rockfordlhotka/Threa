using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Items;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Combat;

/// <summary>How long a reload or unload takes.</summary>
/// <param name="Rounds">Rounds moved: into the weapon (reload) or out of it (unload).</param>
/// <param name="NeedsConcentration">More than one round handled one at a time (loose rounds into
/// the weapon, or out of it) takes concentration over several rounds; a magazine swap, or a
/// single round, is immediate.</param>
/// <param name="ConcentrationRounds">Game rounds of concentration: 3 rounds per game round.</param>
public readonly record struct ReloadPlan(int Rounds, bool NeedsConcentration, int ConcentrationRounds);

/// <summary>What a reload or unload did.</summary>
/// <param name="Message">The activity-log line.</param>
/// <param name="Concentrating">It takes concentration: the ammo moves when that completes.</param>
/// <param name="Rounds">Rounds loaded or unloaded (or being loaded or unloaded).</param>
/// <param name="WeaponAmmo">The weapon's loaded rounds once the ammo has moved.</param>
/// <param name="ConcentrationNote">The concentration taking this action ended, or null.</param>
/// <param name="SourceAmmo">A reload: the rounds left in the source once the ammo has moved.</param>
/// <param name="Move">An immediate reload's or unload's rounds, for
/// <see cref="WeaponReloadService.MoveAmmoAsync"/> once the action is saved; null when it takes
/// concentration.</param>
public sealed record ReloadOutcome(string Message, bool Concentrating, int Rounds, int WeaponAmmo, string? ConcentrationNote,
    int SourceAmmo = 0, AmmoMove? Move = null);

/// <summary>
/// Rounds to move once an immediate reload or unload is paid for: from <paramref name="Source"/>
/// into <paramref name="Weapon"/> (a reload), or out of the weapon into loose ammo of
/// <paramref name="UnloadedAmmoType"/> (an unload, no source).
/// </summary>
public sealed record AmmoMove(RangedWeaponInfo Weapon, int Rounds, AmmoSourceInfo? Source, string? UnloadedAmmoType);

/// <summary>
/// Reloading and unloading ranged weapons, for the Play page's Reload and Unload and an NPC
/// agent's reload and unload: the ammo a character carries, which of it fits a weapon, and the
/// action itself. In combat it is an action (it ends concentration and is paid like any action,
/// <paramref name="inCombat"/>: the character's table, or local play, is in combat); out of
/// combat loading and unloading cost nothing - no AP, no FAT, no retrieval AP, no action - as
/// equipping and drawing weapons is free out of combat (<see cref="Items.EquipmentRules"/>;
/// Rocky 2026-12-22). A magazine swap or a single round is immediate: once the payment is saved,
/// <see cref="MoveAmmoAsync"/> moves the rounds (through <see cref="ItemManagementService"/>,
/// which checks the caller may change the character). More loose rounds take concentration over
/// the game rounds it takes, in or out of combat, and the time system moves the ammo when it
/// completes (<c>TimeAdvancementService</c>).
/// </summary>
public class WeaponReloadService
{
    private readonly CombatService _combat;
    private readonly ItemManagementService _items;
    private readonly ICharacterItemDal _itemDal;
    private readonly IItemTemplateDal _templateDal;
    private readonly IChildDataPortal<EffectRecord> _effectPortal;

    public WeaponReloadService(CombatService combat, ItemManagementService items, ICharacterItemDal itemDal,
        IItemTemplateDal templateDal, IChildDataPortal<EffectRecord> effectPortal)
    {
        _combat = combat;
        _items = items;
        _itemDal = itemDal;
        _templateDal = templateDal;
        _effectPortal = effectPortal;
    }

    #region Ammo sources

    /// <summary>
    /// The ammo the character carries: magazines (and other ammo containers) with their loaded
    /// rounds, and stacks of loose rounds, including what's stowed in bags (with the AP it costs
    /// to get out: <see cref="AmmoSourceInfo.RetrievalAP"/>). The weapons in
    /// <paramref name="weaponItemIds"/> (the ones being loaded) aren't sources.
    /// </summary>
    public async Task<List<AmmoSourceInfo>> GetAmmoSourcesAsync(int characterId, IEnumerable<Guid> weaponItemIds)
    {
        var weapons = weaponItemIds.ToHashSet();
        var sources = new List<AmmoSourceInfo>();
        var containers = new List<(AmmoSourceInfo Source, AmmoContainerState State)>();
        var items = await _itemDal.GetCharacterItemsAsync(characterId);
        foreach (var item in items)
        {
            if (item.IsEquipped && weapons.Contains(item.Id))
                continue;

            if (item.Template?.ItemType == ItemType.AmmoContainer)
            {
                var containerProps = AmmoContainerProperties.FromJson(item.Template.CustomProperties);
                if (containerProps != null)
                {
                    var containerState = AmmoContainerState.FromJson(item.CustomProperties);
                    var source = new AmmoSourceInfo
                    {
                        ItemId = item.Id,
                        Name = item.CustomName ?? item.Template.Name ?? "Magazine",
                        AmmoType = containerState.AmmoType ?? containerProps.AmmoType,
                        CurrentAmmo = containerState.LoadedAmmo,
                        Capacity = containerProps.Capacity,
                        ContainerType = containerProps.ContainerType,
                        IsLooseAmmo = false
                    };
                    sources.Add(source);
                    containers.Add((source, containerState));
                }
                continue;
            }

            var ammoProps = AmmunitionProperties.FromJson(item.Template?.CustomProperties);
            // Older data marks ammunition by item type without the structured properties
            if (ammoProps == null && item.Template?.ItemType == ItemType.Ammunition)
                ammoProps = TryParseBasicAmmoProperties(item.Template.CustomProperties);
            if (ammoProps == null)
                continue;

            if (ammoProps.IsContainer)
            {
                var containerState = AmmoContainerState.FromJson(item.CustomProperties);
                var source = new AmmoSourceInfo
                {
                    ItemId = item.Id,
                    Name = item.CustomName ?? item.Template?.Name ?? "Magazine",
                    AmmoType = ammoProps.AmmoType ?? "",
                    CurrentAmmo = containerState.LoadedAmmo,
                    Capacity = ammoProps.ContainerCapacity,
                    IsLooseAmmo = false,
                    DamageModifier = ammoProps.DamageModifier,
                    SpecialEffect = ammoProps.SpecialEffect
                };
                sources.Add(source);
                containers.Add((source, containerState));
            }
            else
            {
                sources.Add(new AmmoSourceInfo
                {
                    ItemId = item.Id,
                    Name = item.CustomName ?? item.Template?.Name ?? "Ammo",
                    AmmoType = ammoProps.AmmoType ?? "",
                    CurrentAmmo = item.StackSize,
                    Capacity = 0,
                    IsLooseAmmo = true,
                    DamageModifier = ammoProps.DamageModifier,
                    SpecialEffect = ammoProps.SpecialEffect
                });
            }
        }

        // What the containers hold, top first, when some round's kind is known: the ammunition
        // templates are loaded once per call, and only when one is needed
        if (containers.Any(c => c.State.CurrentRounds.Any(r => r.TemplateId != 0)))
        {
            var names = (await _templateDal.GetTemplatesByTypeAsync(ItemType.Ammunition))
                .ToDictionary(t => t.Id, t => t.Name);
            foreach (var (source, state) in containers)
                source.Contents = LoadedRounds.Describe(state.CurrentRounds, id => names.GetValueOrDefault(id));
        }

        // Where each source is stowed, and what getting it out costs
        foreach (var source in sources)
            SetStowage(source, items);
        return sources;
    }

    private static void SetStowage(AmmoSourceInfo source, IReadOnlyCollection<CharacterItem> items)
    {
        var item = items.FirstOrDefault(i => i.Id == source.ItemId);
        var stowage = item == null ? null : ContainerRules.StowageOf(item, items, TemplateLookup(items), ItemName);
        source.StowedIn = stowage?.Path;
        source.RetrievalAP = stowage?.RetrievalAP ?? 0;
    }

    // The items as the DAL returns them carry their templates
    private static Func<int, ItemTemplate?> TemplateLookup(IReadOnlyCollection<CharacterItem> items)
    {
        var templates = new Dictionary<int, ItemTemplate>();
        foreach (var i in items)
            if (i.Template != null)
                templates.TryAdd(i.ItemTemplateId, i.Template);
        return id => templates.GetValueOrDefault(id);
    }

    private static string ItemName(CharacterItem item) => item.CustomName ?? item.Template?.Name ?? "a container";

    // Reads just the ammo type from older ammunition JSON without the isAmmunition flag
    private static AmmunitionProperties? TryParseBasicAmmoProperties(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string? ammoType = null;
            if (root.TryGetProperty("ammoType", out var at) || root.TryGetProperty("AmmoType", out at))
                ammoType = at.GetString();
            if (string.IsNullOrEmpty(ammoType))
                return null;
            int damageModifier = root.TryGetProperty("damageModifier", out var dm) && dm.TryGetInt32(out var d) ? d : 0;
            return new AmmunitionProperties { AmmoType = ammoType, DamageModifier = damageModifier };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The sources that fit <paramref name="weapon"/>: its ammo type, with rounds left, and the
    /// right kind (loose rounds only for a weapon that takes them; magazines for a magazine-fed
    /// weapon, or one that doesn't take loose rounds; a quiver, clip or speedloader also for a weapon
    /// loaded by hand).
    /// </summary>
    public static IEnumerable<AmmoSourceInfo> CompatibleSources(RangedWeaponInfo weapon, IEnumerable<AmmoSourceInfo> sources)
    {
        if (string.IsNullOrEmpty(weapon.AcceptedAmmoType))
            return [];
        return sources.Where(s =>
            string.Equals(s.AmmoType, weapon.AcceptedAmmoType, StringComparison.OrdinalIgnoreCase) &&
            s.CurrentAmmo > 0 &&
            (s.IsLooseAmmo
                ? weapon.AcceptsLooseAmmo
                : !weapon.AcceptsLooseAmmo || weapon.ReloadType.Equals("Magazine", StringComparison.OrdinalIgnoreCase)
                    || AmmoContainerType.FeedsLooseWeapon(s.ContainerType, weapon.ReloadType)));
    }

    #endregion

    #region Reload

    /// <summary>
    /// The rounds a reload from <paramref name="source"/> puts in <paramref name="weapon"/> (what
    /// fits, up to what the source holds), and whether it takes concentration (loose rounds, more
    /// than one).
    /// </summary>
    public static ReloadPlan PlanReload(RangedWeaponInfo weapon, AmmoSourceInfo source)
    {
        int rounds = Math.Max(0, Math.Min(weapon.Capacity - weapon.LoadedAmmo, source.CurrentAmmo));
        bool concentration = source.IsLooseAmmo && rounds > 1;
        return new ReloadPlan(rounds, concentration, concentration ? (int)Math.Ceiling(rounds / 3.0) : 0);
    }

    /// <summary>
    /// What a reload from <paramref name="source"/> costs in combat: the action's
    /// <paramref name="cost"/> plus the AP to get the source out of where it's stowed
    /// (<see cref="AmmoSourceInfo.RetrievalAP"/>).
    /// </summary>
    public static ActionCost ReloadCost(ActionCost cost, AmmoSourceInfo source) =>
        ContainerRules.WithRetrieval(cost, source.RetrievalAP);

    /// <summary>
    /// What loading or unloading costs now: the action's <paramref name="cost"/> in combat -
    /// with the AP to get a stowed source out of its stowage (<see cref="ReloadCost"/>) - and
    /// nothing out of combat. Loading and unloading cost nothing out of combat (Rocky
    /// 2026-12-22), as equipping and drawing weapons is free out of combat
    /// (<see cref="Items.EquipmentRules"/>); <paramref name="inCombat"/> is the same check
    /// equipment's changes make (the character's table, or local play, is in combat).
    /// </summary>
    public static ActionCost CostFor(bool inCombat, ActionCost cost, AmmoSourceInfo? source = null) =>
        inCombat ? (source == null ? cost : ReloadCost(cost, source)) : default;

    /// <summary>
    /// Why the character can't reload <paramref name="weapon"/> from <paramref name="source"/> now,
    /// or null. The character must be able to act - dead or passed out can't reload, in or out of
    /// combat. <paramref name="cost"/> is the action's; in combat the source's retrieval AP is added
    /// and the character must pay. Out of combat loading costs nothing (Rocky 2026-12-22) and breaks
    /// nothing: what fits, what the weapon takes, and a concentration already running (a reload that
    /// takes concentration can't end it) still say no.
    /// </summary>
    public static string? ReloadRefusal(CharacterEdit character, RangedWeaponInfo weapon, AmmoSourceInfo source, ActionCost cost, bool inCombat)
    {
        if (character.CannotActReason is { } cannotAct)
            return $"{cannotAct}: {character.Name} can't reload.";
        if (!CompatibleSources(weapon, [source]).Any())
            return $"{source.Name} doesn't fit {weapon.Name} (or is empty).";
        var plan = PlanReload(weapon, source);
        if (plan.Rounds <= 0)
            return $"{weapon.Name} is already full.";
        // Out of combat a reload that takes concentration can't end one already running (the
        // character's mana gathering etc.): starting it would be refused, so say so instead
        if (!inCombat && plan.NeedsConcentration && character.GetConcentrationEffect() is { } concentrating)
            return $"{character.Name} is already concentrating on {concentrating.Name} and can't start reloading {weapon.Name} out of combat.";
        if (inCombat)
        {
            var full = ReloadCost(cost, source);
            if (!character.ActionPoints.CanPay(full))
                return FullRoundActions.HeldRefusal(character)
                    ?? $"{character.Name} doesn't have the AP and FAT for this ({full.AP} AP + {full.FAT} FAT"
                    + (source.RetrievalAP > 0 ? $", including {source.RetrievalAP} AP to get {source.Name} out of {source.StowedIn})." : ").");
        }
        return null;
    }

    /// <summary>
    /// Reloads <paramref name="weapon"/> from <paramref name="source"/>: in combat an action that
    /// ends concentration and is paid like any action, out of combat free (Rocky 2026-12-22:
    /// loading costs nothing out of combat). The weapon's and the source's counts are read from
    /// storage first (the infos are updated), so a stale screen can't plan from old numbers.
    /// Changes <paramref name="character"/> in memory only: the caller saves it, then calls
    /// <see cref="MoveAmmoAsync"/> with the outcome, so an immediate reload's ammo (a magazine, or
    /// one loose round) moves only once the action is paid for. More loose rounds: a concentration
    /// effect that moves them when it completes. Throws <see cref="InvalidOperationException"/>
    /// when <see cref="ReloadRefusal"/> refuses it, or an item is gone.
    /// </summary>
    public async Task<ReloadOutcome> ReloadAsync(CharacterEdit character, RangedWeaponInfo weapon, AmmoSourceInfo source, ActionCost cost, bool inCombat)
    {
        // First: the source may be the magazine in the weapon, with the loaded rounds still in its count
        await SettleMagazineAsync(character.Id, weapon);
        await RefreshAsync(weapon);
        await RefreshAsync(source);
        // Where the source is now (it may have been moved since the screen was built)
        SetStowage(source, await _itemDal.GetCharacterItemsAsync(character.Id));
        if (ReloadRefusal(character, weapon, source, cost, inCombat) is { } refusal)
            throw new InvalidOperationException(refusal);
        var plan = PlanReload(weapon, source);
        int newAmmo = weapon.LoadedAmmo + plan.Rounds;
        int sourceLeft = source.CurrentAmmo - plan.Rounds;

        // In combat the reload is an action: it ends concentration and is paid (with the AP to get
        // a stowed source out); out of combat it costs nothing and breaks nothing
        string? broke = inCombat ? CombatService.EndConcentrationForAction(character, "Took reload action") : null;
        if (inCombat)
            _combat.PayAction(character, ReloadCost(cost, source));
        var from = source.StowedIn == null ? source.Name : $"{source.Name} (from {source.StowedIn})";

        if (plan.NeedsConcentration)
        {
            var effect = _effectPortal.CreateChild(EffectType.Concentration, $"Reloading {weapon.Name}", null, (int?)null,
                ConcentrationBehavior.CreateWeaponReloadState(weapon.ItemId, source.ItemId, plan.Rounds,
                    isLooseAmmo: true, ammoType: source.AmmoType, weaponName: weapon.Name));
            effect.Description = $"Loading {plan.Rounds} rounds ({plan.ConcentrationRounds} round(s) remaining)";
            effect.Source = "Combat";
            if (!character.Effects.AddEffect(effect))
                throw new InvalidOperationException($"{character.Name} is already concentrating and can't start reloading {weapon.Name}.");
            return new ReloadOutcome(
                $"{character.Name} begins reloading {weapon.Name} with {plan.Rounds} rounds from {from} ({plan.ConcentrationRounds} round(s))",
                true, plan.Rounds, newAmmo, broke, sourceLeft);
        }

        return new ReloadOutcome(
            $"{character.Name} reloads {weapon.Name} with {plan.Rounds} rounds from {from} ({newAmmo}/{weapon.Capacity})",
            false, plan.Rounds, newAmmo, broke, sourceLeft, new AmmoMove(weapon, plan.Rounds, source, null));
    }

    #endregion

    #region Unload

    /// <summary>
    /// Unloading <paramref name="rounds"/> (null: all) from <paramref name="weapon"/>: one round is
    /// immediate, more take concentration.
    /// </summary>
    public static ReloadPlan PlanUnload(RangedWeaponInfo weapon, int? rounds = null)
    {
        int n = Math.Clamp(rounds ?? weapon.LoadedAmmo, 0, weapon.LoadedAmmo);
        bool concentration = n > 1;
        return new ReloadPlan(n, concentration, concentration ? (int)Math.Ceiling(n / 3.0) : 0);
    }

    /// <summary>
    /// The ammo type of the rounds in <paramref name="weapon"/>: what was loaded, else (older data
    /// that didn't record it) the type the weapon takes. Unloaded rounds go back as this type.
    /// </summary>
    public static string? UnloadedAmmoType(RangedWeaponInfo weapon) =>
        string.IsNullOrEmpty(weapon.LoadedAmmoType) ? weapon.AcceptedAmmoType : weapon.LoadedAmmoType;

    /// <summary>
    /// Why the character can't unload <paramref name="rounds"/> from <paramref name="weapon"/> now,
    /// or null. The character must be able to act - dead or passed out can't unload, in or out of
    /// combat. In combat the character must pay; out of combat unloading costs nothing (Rocky
    /// 2026-12-22) and breaks nothing: an unload that takes concentration can't end one already
    /// running.
    /// </summary>
    public static string? UnloadRefusal(CharacterEdit character, RangedWeaponInfo weapon, int? rounds, ActionCost cost, bool inCombat)
    {
        if (character.CannotActReason is { } cannotAct)
            return $"{cannotAct}: {character.Name} can't unload.";
        if (weapon.LoadedAmmo <= 0)
            return $"{weapon.Name} is empty.";
        if (rounds is < 1)
            return "Unload at least one round.";
        // Out of combat an unload that takes concentration can't end one already running
        if (!inCombat && PlanUnload(weapon, rounds).NeedsConcentration && character.GetConcentrationEffect() is { } concentrating)
            return $"{character.Name} is already concentrating on {concentrating.Name} and can't start unloading {weapon.Name} out of combat.";
        if (inCombat && !character.ActionPoints.CanPay(cost))
            return CombatService.CannotPay(character, cost);
        return null;
    }

    /// <summary>
    /// <see cref="UnloadRefusal"/> with the weapon's stored count (the info is updated), and for an
    /// immediate unload, whether there's a loose-ammo item to put the round in (an existing stack of
    /// that type, or a loose-ammo template to make one): otherwise the round would vanish.
    /// </summary>
    public async Task<string?> UnloadRefusalAsync(CharacterEdit character, RangedWeaponInfo weapon, int? rounds, ActionCost cost, bool inCombat)
    {
        var state = await RefreshAsync(weapon);
        if (UnloadRefusal(character, weapon, rounds, cost, inCombat) is { } refusal)
            return refusal;
        // An immediate unload is one round: the kind on top decides where it goes
        if (!PlanUnload(weapon, rounds).NeedsConcentration &&
            await FindLooseHomeAsync(character.Id, state.NextTemplateId, UnloadedAmmoType(weapon)) == null)
            return $"There's no loose {UnloadedAmmoType(weapon) ?? "ammo"} item to put the round in.";
        return null;
    }

    /// <summary>
    /// Unloads <paramref name="rounds"/> (null: all) from <paramref name="weapon"/>: in combat an
    /// action that ends concentration and is paid like any action, out of combat free (Rocky
    /// 2026-12-22: unloading costs nothing out of combat). Changes <paramref name="character"/> in
    /// memory only: the caller saves it, then calls <see cref="MoveAmmoAsync"/>, which takes one
    /// round out at once into the character's loose ammo of that type. More rounds take
    /// concentration, and the time system moves them when it completes. Throws
    /// <see cref="InvalidOperationException"/> when <see cref="UnloadRefusalAsync"/> refuses it.
    /// </summary>
    public async Task<ReloadOutcome> UnloadAsync(CharacterEdit character, RangedWeaponInfo weapon, int? rounds, ActionCost cost, bool inCombat)
    {
        if (await UnloadRefusalAsync(character, weapon, rounds, cost, inCombat) is { } refusal)
            throw new InvalidOperationException(refusal);
        var plan = PlanUnload(weapon, rounds);
        int remaining = weapon.LoadedAmmo - plan.Rounds;

        // In combat the unload is an action: it ends concentration and is paid; out of combat it
        // costs nothing and breaks nothing
        string? broke = inCombat ? CombatService.EndConcentrationForAction(character, "Took unload action") : null;
        if (inCombat)
            _combat.PayAction(character, cost);

        if (plan.NeedsConcentration)
        {
            var effect = _effectPortal.CreateChild(EffectType.Concentration, $"Unloading {weapon.Name}", null, (int?)null,
                ConcentrationBehavior.CreateWeaponUnloadState(weapon.ItemId, character.Id, plan.Rounds, weapon.Name,
                    ammoType: UnloadedAmmoType(weapon)));
            effect.Description = $"Unloading {plan.Rounds} rounds ({plan.ConcentrationRounds} round(s) remaining)";
            effect.Source = "Combat";
            if (!character.Effects.AddEffect(effect))
                throw new InvalidOperationException($"{character.Name} is already concentrating and can't start unloading {weapon.Name}.");
            return new ReloadOutcome(
                $"{character.Name} begins unloading {plan.Rounds} rounds from {weapon.Name} ({plan.ConcentrationRounds} round(s))",
                true, plan.Rounds, remaining, broke);
        }

        return new ReloadOutcome(
            $"{character.Name} unloads {plan.Rounds} round(s) from {weapon.Name} ({remaining} left)",
            false, plan.Rounds, remaining, broke, Move: new AmmoMove(weapon, plan.Rounds, null, UnloadedAmmoType(weapon)));
    }

    #endregion

    #region Items

    /// <summary>
    /// Moves an immediate reload's or unload's rounds (<see cref="ReloadOutcome.Move"/>; nothing
    /// for one that takes concentration): call it once the character's payment is saved, or in the
    /// same unit of work. The rounds move against the stored counts (never more than the source
    /// holds or the weapon takes), and the infos are updated to match.
    /// </summary>
    public async Task MoveAmmoAsync(CharacterEdit character, ReloadOutcome outcome)
    {
        if (outcome.Move is not { } move)
            return;
        await SettleMagazineAsync(character.Id, move.Weapon);
        var weaponItem = await GetItemAsync(move.Weapon.ItemId, move.Weapon.Name);
        var state = WeaponAmmoState.FromJson(weaponItem.CustomProperties);

        if (move.Source is { } source)
        {
            var sourceItem = await GetItemAsync(source.ItemId, source.Name);
            int rounds = Math.Min(move.Rounds, Math.Min(StoredRounds(source, sourceItem), move.Weapon.Capacity - state.LoadedAmmo));
            if (rounds <= 0)
                throw new InvalidOperationException($"{move.Weapon.Name} or {source.Name} changed: nothing to load.");
            // A quiver isn't in the bow: only a magazine goes into its weapon
            bool goesIn = !source.IsLooseAmmo && !source.IsFeeder;
            state.LoadedMagazineId = goesIn ? source.ItemId : null;
            state.MagazineRoundsMoved = goesIn;
            // As a reload that takes concentration records it: a shot reads the round's modifiers by this type
            state.LoadedAmmoType = source.AmmoType;
            // The kind of the rounds loaded, on top (design/RANGED_WEAPONS_SCIFI.md "Mixed Rounds"):
            // the loose stack's template, or the magazine's top runs
            if (source.IsLooseAmmo)
            {
                state.AddRounds(sourceItem.ItemTemplateId, rounds);
                // An empty stack is used up (the item service deletes it)
                sourceItem.StackSize -= rounds;
            }
            else
            {
                var container = AmmoContainerState.FromJson(sourceItem.CustomProperties);
                state.AddRounds(container.TakeRounds(rounds));
                sourceItem.CustomProperties = AmmoContainerState.MergeIntoCustomProperties(sourceItem.CustomProperties, container);
            }
            await SaveWeaponStateAsync(character.Id, weaponItem, state);
            int left = StoredRounds(source, sourceItem);
            Require(await _items.UpdateItemAsync(character.Id, sourceItem));
            // A magazine swapped in from a bag is in the weapon now, not in the bag
            if (goesIn && sourceItem.ContainerItemId != null)
                Require(await _items.MoveToContainerAsync(character, sourceItem.Id, null));
            source.CurrentAmmo = left;
        }
        else
        {
            int rounds = Math.Min(move.Rounds, state.LoadedAmmo);
            if (rounds <= 0)
                throw new InvalidOperationException($"{move.Weapon.Name} is empty.");
            // Every run goes to its own home (top first); nothing changes unless every one has one
            var taken = LoadedRounds.Top(state.CurrentRounds, rounds);
            var homes = new List<LooseAmmoHome?>(taken.Count);
            foreach (var run in taken)
                homes.Add(await FindLooseHomeAsync(character.Id, run.TemplateId, move.UnloadedAmmoType));
            if (homes.Any(home => home == null))
                throw new InvalidOperationException($"There's no loose {move.UnloadedAmmoType ?? "ammo"} item to put the round in.");
            state.TakeRounds(rounds);
            await SaveWeaponStateAsync(character.Id, weaponItem, state);
            for (int i = 0; i < taken.Count; i++)
            {
                var home = homes[i]!;
                if (home.Stack is { } stack)
                {
                    stack.StackSize += taken[i].Count;
                    Require(await _items.UpdateItemAsync(character.Id, stack));
                }
                else
                {
                    Require(await _items.AddItemToInventoryAsync(character, new CharacterItem
                    {
                        Id = Guid.NewGuid(),
                        ItemTemplateId = home.Template!.Id,
                        OwnerCharacterId = character.Id,
                        StackSize = taken[i].Count,
                        CreatedAt = DateTime.UtcNow
                    }));
                }
            }
        }

        move.Weapon.LoadedAmmo = state.LoadedAmmo;
        move.Weapon.LoadedMagazineId = state.LoadedMagazineId;
        move.Weapon.LoadedAmmoType = state.LoadedAmmoType;
    }

    // Counts the rounds loaded from the weapon's magazine once, in the weapon (saves both items when they weren't)
    private async Task SettleMagazineAsync(int characterId, RangedWeaponInfo weapon)
    {
        var item = await GetItemAsync(weapon.ItemId, weapon.Name);
        var state = WeaponAmmoState.FromJson(item.CustomProperties);
        var (_, changed) = await LoadedMagazine.SettleAsync(_itemDal, characterId, state,
            async magazine => Require(await _items.UpdateItemAsync(characterId, magazine)));
        if (changed)
            await SaveWeaponStateAsync(characterId, item, state);
    }

    // Reads the weapon's stored loaded rounds (and magazine) into the info
    private async Task<WeaponAmmoState> RefreshAsync(RangedWeaponInfo weapon)
    {
        var state = WeaponAmmoState.FromJson((await GetItemAsync(weapon.ItemId, weapon.Name)).CustomProperties);
        weapon.LoadedAmmo = state.LoadedAmmo;
        weapon.LoadedMagazineId = state.LoadedMagazineId;
        weapon.LoadedAmmoType = state.LoadedAmmoType;
        return state;
    }

    // Reads the source's stored rounds into the info
    private async Task RefreshAsync(AmmoSourceInfo source) =>
        source.CurrentAmmo = StoredRounds(source, await GetItemAsync(source.ItemId, source.Name));

    // A loose stack's size, or a magazine's loaded rounds (as GetAmmoSourcesAsync reads them)
    private static int StoredRounds(AmmoSourceInfo source, CharacterItem item) =>
        source.IsLooseAmmo ? item.StackSize : AmmoContainerState.FromJson(item.CustomProperties).LoadedAmmo;

    private async Task SaveWeaponStateAsync(int characterId, CharacterItem weapon, WeaponAmmoState state)
    {
        weapon.CustomProperties = WeaponAmmoState.MergeIntoCustomProperties(weapon.CustomProperties, state);
        Require(await _items.UpdateItemAsync(characterId, weapon));
    }

    // Where one run of unloaded rounds goes: an existing loose stack of exactly that template, else a
    // new one of it; an unknown run by type as before (LooseAmmo, shared with the time system)
    private Task<LooseAmmoHome?> FindLooseHomeAsync(int characterId, int templateId, string? ammoType) =>
        LooseAmmo.FindHomeAsync(_itemDal, _templateDal, characterId, templateId, ammoType);

    // An item that's gone since the plan was made (used up, dropped) refuses the action
    private async Task<CharacterItem> GetItemAsync(Guid id, string name)
    {
        try
        {
            return await _itemDal.GetItemAsync(id);
        }
        catch (NotFoundException)
        {
            throw new InvalidOperationException($"{name} isn't there any more.");
        }
    }

    private static void Require(ItemOperationResult result)
    {
        if (!result.Success)
            throw new InvalidOperationException(result.ErrorMessage ?? "The items couldn't be changed.");
    }

    #endregion
}
