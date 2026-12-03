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
/// <param name="WeaponAmmo">The weapon's loaded rounds now (or once the concentration completes).</param>
/// <param name="ConcentrationNote">The concentration taking this action ended, or null.</param>
public sealed record ReloadOutcome(string Message, bool Concentrating, int Rounds, int WeaponAmmo, string? ConcentrationNote);

/// <summary>
/// Reloading and unloading ranged weapons, for the Play page's Reload and Unload and an NPC
/// agent's reload and unload: the ammo a character carries, which of it fits a weapon, and the
/// action itself (it ends concentration and is paid like any action). A magazine swap or a single
/// round is immediate and the items change at once (through <see cref="ItemManagementService"/>,
/// which checks the caller may change the character); more loose rounds take concentration, and
/// the time system moves the ammo when it completes (<c>TimeAdvancementService</c>).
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
    /// rounds, and stacks of loose rounds. The weapons in <paramref name="weaponItemIds"/> (the
    /// ones being loaded) aren't sources.
    /// </summary>
    public async Task<List<AmmoSourceInfo>> GetAmmoSourcesAsync(int characterId, IEnumerable<Guid> weaponItemIds)
    {
        var weapons = weaponItemIds.ToHashSet();
        var sources = new List<AmmoSourceInfo>();
        foreach (var item in await _itemDal.GetCharacterItemsAsync(characterId))
        {
            if (item.IsEquipped && weapons.Contains(item.Id))
                continue;

            if (item.Template?.ItemType == ItemType.AmmoContainer)
            {
                var containerProps = AmmoContainerProperties.FromJson(item.Template.CustomProperties);
                if (containerProps != null)
                {
                    var containerState = AmmoContainerState.FromJson(item.CustomProperties);
                    sources.Add(new AmmoSourceInfo
                    {
                        ItemId = item.Id,
                        Name = item.CustomName ?? item.Template.Name ?? "Magazine",
                        AmmoType = containerState.AmmoType ?? containerProps.AmmoType,
                        CurrentAmmo = containerState.LoadedAmmo,
                        Capacity = containerProps.Capacity,
                        IsLooseAmmo = false
                    });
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
                sources.Add(new AmmoSourceInfo
                {
                    ItemId = item.Id,
                    Name = item.CustomName ?? item.Template?.Name ?? "Magazine",
                    AmmoType = ammoProps.AmmoType ?? "",
                    CurrentAmmo = containerState.LoadedAmmo,
                    Capacity = ammoProps.ContainerCapacity,
                    IsLooseAmmo = false,
                    DamageModifier = ammoProps.DamageModifier,
                    SpecialEffect = ammoProps.SpecialEffect
                });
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
        return sources;
    }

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
    /// weapon, or one that doesn't take loose rounds).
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
                : !weapon.AcceptsLooseAmmo || weapon.ReloadType.Equals("Magazine", StringComparison.OrdinalIgnoreCase)));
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

    /// <summary>Why the character can't reload <paramref name="weapon"/> from <paramref name="source"/> now, or null.</summary>
    public static string? ReloadRefusal(CharacterEdit character, RangedWeaponInfo weapon, AmmoSourceInfo source, ActionCost cost)
    {
        if (character.CannotActReason is { } cannotAct)
            return $"{cannotAct}: {character.Name} can't reload.";
        if (!CompatibleSources(weapon, [source]).Any())
            return $"{source.Name} doesn't fit {weapon.Name} (or is empty).";
        if (PlanReload(weapon, source).Rounds <= 0)
            return $"{weapon.Name} is already full.";
        if (!character.ActionPoints.CanPay(cost))
            return $"{character.Name} doesn't have the AP and FAT for this ({cost.AP} AP + {cost.FAT} FAT).";
        return null;
    }

    /// <summary>
    /// Reloads <paramref name="weapon"/> from <paramref name="source"/>: an action that ends
    /// concentration. Immediate (a magazine, or one loose round): the weapon and the source are
    /// saved at once. More loose rounds: a concentration effect that moves them when it completes.
    /// Changes <paramref name="character"/> in memory (the caller saves it). Throws
    /// <see cref="InvalidOperationException"/> when <see cref="ReloadRefusal"/> refuses it, or the
    /// items can't be changed.
    /// </summary>
    public async Task<ReloadOutcome> ReloadAsync(CharacterEdit character, RangedWeaponInfo weapon, AmmoSourceInfo source, ActionCost cost)
    {
        if (ReloadRefusal(character, weapon, source, cost) is { } refusal)
            throw new InvalidOperationException(refusal);
        var plan = PlanReload(weapon, source);
        int newAmmo = weapon.LoadedAmmo + plan.Rounds;

        if (!plan.NeedsConcentration)
        {
            // The items first: if they can't change, nothing is paid
            await SaveWeaponAmmoAsync(character.Id, weapon.ItemId, newAmmo, loadedMagazineId: source.IsLooseAmmo ? null : source.ItemId);
            await SaveSourceRemainingAsync(character.Id, source, source.CurrentAmmo - plan.Rounds);
        }

        string? broke = CombatService.EndConcentrationForAction(character, "Took reload action");
        _combat.PayAction(character, cost);

        if (plan.NeedsConcentration)
        {
            var effect = _effectPortal.CreateChild(EffectType.Concentration, $"Reloading {weapon.Name}", null, (int?)null,
                ConcentrationBehavior.CreateWeaponReloadState(weapon.ItemId, source.ItemId, plan.Rounds,
                    isLooseAmmo: true, ammoType: source.AmmoType, weaponName: weapon.Name));
            effect.Description = $"Loading {plan.Rounds} rounds ({plan.ConcentrationRounds} round(s) remaining)";
            effect.Source = "Combat";
            character.Effects.AddEffect(effect);
            return new ReloadOutcome(
                $"{character.Name} begins reloading {weapon.Name} with {plan.Rounds} rounds from {source.Name} ({plan.ConcentrationRounds} round(s))",
                true, plan.Rounds, newAmmo, broke);
        }

        return new ReloadOutcome(
            $"{character.Name} reloads {weapon.Name} with {plan.Rounds} rounds from {source.Name} ({newAmmo}/{weapon.Capacity})",
            false, plan.Rounds, newAmmo, broke);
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

    /// <summary>Why the character can't unload <paramref name="rounds"/> from <paramref name="weapon"/> now, or null.</summary>
    public static string? UnloadRefusal(CharacterEdit character, RangedWeaponInfo weapon, int? rounds, ActionCost cost)
    {
        if (character.CannotActReason is { } cannotAct)
            return $"{cannotAct}: {character.Name} can't unload.";
        if (weapon.LoadedAmmo <= 0)
            return $"{weapon.Name} is empty.";
        if (rounds is < 1)
            return "Unload at least one round.";
        if (!character.ActionPoints.CanPay(cost))
            return $"{character.Name} doesn't have the AP and FAT for this ({cost.AP} AP + {cost.FAT} FAT).";
        return null;
    }

    /// <summary>
    /// Unloads <paramref name="rounds"/> (null: all) from <paramref name="weapon"/>: an action that
    /// ends concentration. One round is immediate: the weapon is saved and the round goes back into
    /// the character's loose ammo of that type. More take concentration, and the time system moves
    /// them when it completes. Changes <paramref name="character"/> in memory (the caller saves it).
    /// Throws <see cref="InvalidOperationException"/> when <see cref="UnloadRefusal"/> refuses it.
    /// </summary>
    public async Task<ReloadOutcome> UnloadAsync(CharacterEdit character, RangedWeaponInfo weapon, int? rounds, ActionCost cost)
    {
        if (UnloadRefusal(character, weapon, rounds, cost) is { } refusal)
            throw new InvalidOperationException(refusal);
        var plan = PlanUnload(weapon, rounds);
        int remaining = weapon.LoadedAmmo - plan.Rounds;

        if (!plan.NeedsConcentration)
        {
            await SaveWeaponAmmoAsync(character.Id, weapon.ItemId, remaining, loadedMagazineId: null, keepMagazine: true);
            await AddLooseAmmoAsync(character, UnloadedAmmoType(weapon), plan.Rounds);
        }

        string? broke = CombatService.EndConcentrationForAction(character, "Took unload action");
        _combat.PayAction(character, cost);

        if (plan.NeedsConcentration)
        {
            var effect = _effectPortal.CreateChild(EffectType.Concentration, $"Unloading {weapon.Name}", null, (int?)null,
                ConcentrationBehavior.CreateWeaponUnloadState(weapon.ItemId, character.Id, plan.Rounds, weapon.Name,
                    ammoType: UnloadedAmmoType(weapon)));
            effect.Description = $"Unloading {plan.Rounds} rounds ({plan.ConcentrationRounds} round(s) remaining)";
            effect.Source = "Combat";
            character.Effects.AddEffect(effect);
            return new ReloadOutcome(
                $"{character.Name} begins unloading {plan.Rounds} rounds from {weapon.Name} ({plan.ConcentrationRounds} round(s))",
                true, plan.Rounds, remaining, broke);
        }

        return new ReloadOutcome(
            $"{character.Name} unloads {plan.Rounds} round(s) from {weapon.Name} ({remaining} left)",
            false, plan.Rounds, remaining, broke);
    }

    #endregion

    #region Items

    private async Task SaveWeaponAmmoAsync(int characterId, Guid weaponItemId, int loadedAmmo, Guid? loadedMagazineId, bool keepMagazine = false)
    {
        var weapon = await GetItemAsync(weaponItemId, "The weapon");
        var state = WeaponAmmoState.FromJson(weapon.CustomProperties);
        state.LoadedAmmo = loadedAmmo;
        if (!keepMagazine)
            state.LoadedMagazineId = loadedMagazineId;
        weapon.CustomProperties = WeaponAmmoState.MergeIntoCustomProperties(weapon.CustomProperties, state);
        Require(await _items.UpdateItemAsync(characterId, weapon));
    }

    private async Task SaveSourceRemainingAsync(int characterId, AmmoSourceInfo source, int remaining)
    {
        var item = await GetItemAsync(source.ItemId, source.Name);
        if (source.IsLooseAmmo)
        {
            // An empty stack is used up (the item service deletes it)
            item.StackSize = Math.Max(0, remaining);
        }
        else
        {
            var state = AmmoContainerState.FromJson(item.CustomProperties);
            state.LoadedAmmo = Math.Max(0, remaining);
            item.CustomProperties = AmmoContainerState.MergeIntoCustomProperties(item.CustomProperties, state);
        }
        Require(await _items.UpdateItemAsync(characterId, item));
    }

    // Puts unloaded rounds into a loose stack of that ammo type (an existing one, else a new one)
    private async Task AddLooseAmmoAsync(CharacterEdit character, string? ammoType, int rounds)
    {
        if (rounds <= 0 || string.IsNullOrEmpty(ammoType))
            return;

        foreach (var item in await _itemDal.GetCharacterItemsAsync(character.Id))
        {
            if (item.ContainerItemId != null || item.Template?.ItemType != ItemType.Ammunition)
                continue;
            var props = AmmunitionProperties.FromJson(item.Template.CustomProperties);
            if (props == null || props.IsContainer || !string.Equals(props.AmmoType, ammoType, StringComparison.OrdinalIgnoreCase))
                continue;
            item.StackSize += rounds;
            Require(await _items.UpdateItemAsync(character.Id, item));
            return;
        }

        var template = (await _templateDal.GetTemplatesByTypeAsync(ItemType.Ammunition)).FirstOrDefault(t =>
            AmmunitionProperties.FromJson(t.CustomProperties) is { IsContainer: false } p &&
            string.Equals(p.AmmoType, ammoType, StringComparison.OrdinalIgnoreCase));
        if (template == null)
            return; // No loose-ammo item of that type exists to put the rounds in
        Require(await _items.AddItemToInventoryAsync(character, new CharacterItem
        {
            Id = Guid.NewGuid(),
            ItemTemplateId = template.Id,
            OwnerCharacterId = character.Id,
            StackSize = rounds,
            CreatedAt = DateTime.UtcNow
        }));
    }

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
