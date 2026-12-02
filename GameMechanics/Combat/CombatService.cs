using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat.Effects;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Messaging;
using Threa.Dal;

namespace GameMechanics.Combat;

/// <summary>
/// AP/FAT cost of an action (base cost plus boosts).
/// </summary>
public readonly record struct ActionCost(int AP, int FAT)
{
    /// <summary>
    /// An action's cost: 1 AP + 1 FAT, or 2 AP, plus any AP/FAT boost.
    /// </summary>
    public static ActionCost For(ActionCostType costType, int apBoost = 0, int fatBoost = 0) =>
        costType == ActionCostType.TwoAP
            ? new ActionCost(2 + apBoost, fatBoost)
            : new ActionCost(1 + apBoost, 1 + fatBoost);
}

/// <summary>
/// What applying a hit did to the defender.
/// </summary>
public sealed class HitOutcome
{
    public bool Applied { get; init; }
    public int FatigueDamage { get; init; }
    public int VitalityDamage { get; init; }
    public int Wounds { get; init; }
    /// <summary>Shield/armor durability changes, one line per item.</summary>
    public IReadOnlyList<string> DurabilityChanges { get; init; } = [];
    public IReadOnlyList<string> EffectsApplied { get; init; } = [];
    public string? Warning { get; init; }
}

/// <summary>
/// What a resolved attack did to the attacker (Physicality penalty).
/// </summary>
public sealed class AttackerOutcome
{
    public string? PhysicalityPenaltyDescription { get; init; }
}

/// <summary>
/// The state changes of a targeted combat exchange, independent of any UI: paying and
/// refunding action costs, applying a hit to the defender, and the attacker's aftermath
/// (ammo, Physicality penalty). <see cref="ITargetingInteractionManager"/> coordinates the
/// exchange and rolls the dice; this service changes the characters.
/// </summary>
/// <remarks>
/// Methods that take a <see cref="CharacterEdit"/> change it in memory and leave saving to
/// the caller, which usually holds the object for display.
/// </remarks>
public class CombatService
{
    private readonly IChildDataPortal<EffectRecord> _effectPortal;
    private readonly AttackEffectService _attackEffects;
    private readonly IItemTemplateDal _templateDal;
    private readonly ICharacterItemDal _itemDal;
    private readonly ISkillDal _skillDal;
    private readonly IDiceRoller _dice;

    public CombatService(
        IChildDataPortal<EffectRecord> effectPortal,
        AttackEffectService attackEffects,
        IItemTemplateDal templateDal,
        ICharacterItemDal itemDal,
        ISkillDal skillDal,
        IDiceRoller dice)
    {
        _effectPortal = effectPortal;
        _attackEffects = attackEffects;
        _templateDal = templateDal;
        _itemDal = itemDal;
        _skillDal = skillDal;
        _dice = dice;
    }

    #region Action costs

    /// <summary>
    /// Cost of an attack: 1 AP + 1 FAT, or 2 AP, plus any AP/FAT boost.
    /// </summary>
    public static ActionCost GetAttackCost(TargetingAttackerData data) =>
        GetCost(data.ActionCostType, data.APBoost, data.FATBoost);

    /// <summary>
    /// Cost of a defense, or null for a passive defense (which costs nothing).
    /// Dodge, shield block and parry are active; parry is free while in parry mode.
    /// </summary>
    public static ActionCost? GetDefenseCost(TargetingDefenderData data) =>
        IsActiveDefense(data) ? GetCost(data.DefenseCostType, data.APBoost, data.FATBoost) : null;

    public static bool IsActiveDefense(TargetingDefenderData data) =>
        data.DefenseType == DefenseType.Dodge ||
        data.DefenseType == DefenseType.ShieldBlock ||
        (data.DefenseType == DefenseType.Parry && !data.IsInParryMode);

    private static ActionCost GetCost(ActionCostType costType, int apBoost, int fatBoost) =>
        ActionCost.For(costType, apBoost, fatBoost);

    /// <summary>
    /// Whether the attacker has the AP and FAT for the attack as it stands. Check before
    /// <see cref="PayAttackCost"/>: the character may have changed since the attack was built.
    /// </summary>
    public bool CanPayAttackCost(CharacterEdit attacker, TargetingAttackerData data) =>
        attacker.ActionPoints.CanPay(GetAttackCost(data));

    /// <summary>
    /// Whether the defender has the AP and FAT for the defense (a passive defense is free).
    /// Check before <see cref="PayDefenseCost"/>.
    /// </summary>
    public bool CanPayDefenseCost(CharacterEdit defender, TargetingDefenderData data) =>
        GetDefenseCost(data) is not { } cost || defender.ActionPoints.CanPay(cost);

    /// <summary>
    /// Charges the attacker when they lock in their attack and, at low FAT or VIT, rolls Focus
    /// to act (<see cref="FocusToAct"/>). If the attempt didn't succeed the attack fails: the
    /// caller cancels the exchange, and the cost stays spent (don't refund it). Throws
    /// <see cref="InvalidOperationException"/> if they can't pay (<see cref="CanPayAttackCost"/>).
    /// </summary>
    public ActionAttempt PayAttackCost(CharacterEdit attacker, TargetingAttackerData data) =>
        Charge(attacker, GetAttackCost(data));

    /// <summary>
    /// Gives back what <see cref="PayAttackCost"/> charged, when a confirmed attack is cancelled.
    /// </summary>
    public void RefundAttackCost(CharacterEdit attacker, TargetingAttackerData data) =>
        Refund(attacker, GetAttackCost(data));

    /// <summary>
    /// Charges the defender for an active defense and, at low FAT or VIT, rolls Focus to act
    /// (<see cref="FocusToAct"/>). On a failed roll the defense falls back to passive
    /// (<see cref="TargetingDefenderData.FallBackToPassive"/>) and the cost stays spent. Returns
    /// false (and charges nothing) for a passive defense. Throws
    /// <see cref="InvalidOperationException"/> if they can't pay (<see cref="CanPayDefenseCost"/>).
    /// </summary>
    public bool PayDefenseCost(CharacterEdit defender, TargetingDefenderData data)
    {
        var cost = GetDefenseCost(data);
        if (cost is null) return false;
        var attempt = Charge(defender, cost.Value);
        if (!attempt.Succeeded)
            data.FallBackToPassive(attempt.Focus!.Describe(defender.Name));
        return true;
    }

    /// <summary>
    /// Gives back what <see cref="PayDefenseCost"/> charged. Returns false for a passive defense.
    /// </summary>
    public bool RefundDefenseCost(CharacterEdit defender, TargetingDefenderData data)
    {
        var cost = GetDefenseCost(data);
        if (cost is null) return false;
        Refund(defender, cost.Value);
        return true;
    }

    // Refuses what the character can't pay: FAT can't be overdrawn (spending the last of it
    // floors at 0 with the FAT-0 penalty), so a refund of an overdrawn cost would give back
    // FAT that was never taken.
    private ActionAttempt Charge(CharacterEdit character, ActionCost cost)
    {
        if (!character.ActionPoints.CanPay(cost))
            throw new InvalidOperationException(
                $"{character.Name} doesn't have the AP and FAT for this ({cost.AP} AP + {cost.FAT} FAT).");
        return character.ActionPoints.StartAction(cost, _dice);
    }

    private static void Refund(CharacterEdit character, ActionCost cost) =>
        character.ActionPoints.RefundAction(cost);

    #endregion

    #region Defender: equipment and applying a hit

    /// <summary>
    /// Fills in the defender's equipment for damage resolution: the armor and shield they
    /// have equipped, and their Armor and Shield skill AS (at level 0, attribute - 5, when they
    /// haven't learned the skill). Call before the defender confirms, so the resolution sees
    /// their current gear.
    /// </summary>
    public async Task AttachDefenderEquipmentAsync(CharacterEdit defender, TargetingDefenderData data)
    {
        var equipped = await _itemDal.GetEquippedItemsWithTemplatesAsync(defender.Id);
        data.Armor = DefenderEquipment.GetArmor(equipped);
        data.Shield = DefenderEquipment.GetShield(equipped);
        var skills = await _skillDal.GetAllSkillsAsync();
        data.ArmorAS = SkillLookup.Resolve(defender, ArmorSkillName, skills)?.AbilityScore ?? 0;
        data.ShieldAS = SkillLookup.Resolve(defender, ShieldSkillName, skills)?.AbilityScore ?? 0;
    }

    /// <summary>Name of the skill used for the armor skill check.</summary>
    public const string ArmorSkillName = "Armor";

    /// <summary>Name of the skill used for shield blocks.</summary>
    public const string ShieldSkillName = "Shield";

    /// <summary>
    /// Applies a resolved hit to the defender: the damage goes into the pending FAT/VIT
    /// pools (GAME_RULES_SPECIFICATION.md: "Damage is not applied instantly but accumulates
    /// in pending pools"), the wounds are taken at the hit location, the shield and armor
    /// lose the durability they absorbed (saved to the item records), and the weapon's and
    /// ammo's on-hit effects are applied. Does nothing for a miss. Call once per resolution.
    /// </summary>
    public async Task<HitOutcome> ApplyHitAsync(CharacterEdit defender, TargetingInteraction interaction)
    {
        var resolution = interaction.Resolution;
        if (resolution is null || !resolution.IsHit)
            return new HitOutcome();

        defender.Fatigue.PendingDamage += resolution.FATDamage;
        defender.Vitality.PendingDamage += resolution.VITDamage;

        for (int i = 0; i < resolution.WoundCount; i++)
            WoundBehavior.TakeWound(defender, resolution.HitLocation.ToString(), _effectPortal);

        var durability = await ApplyDurabilityLossAsync(resolution.AbsorptionSteps);

        List<string> effects = [];
        string? warning = null;
        try
        {
            effects = await ApplyOnHitEffectsAsync(interaction.AttackerData, resolution, defender);
        }
        catch (Exception ex)
        {
            // Non-fatal: the damage still applies
            warning = $"Could not apply weapon on-hit effects: {ex.Message}";
        }

        return new HitOutcome
        {
            Applied = true,
            FatigueDamage = resolution.FATDamage,
            VitalityDamage = resolution.VITDamage,
            Wounds = resolution.WoundCount,
            DurabilityChanges = durability,
            EffectsApplied = effects,
            Warning = warning
        };
    }

    /// <summary>
    /// Takes the durability that shield/armor lost absorbing a hit off the item records
    /// (one update per item, however many damage types it absorbed). Returns a line per
    /// item changed, e.g. "Chain mail: 60 → 55" or "Buckler: 3 → 0 (broken)".
    /// </summary>
    /// <param name="absorptionSteps">Absorption records from damage resolution.</param>
    /// <param name="loadedItems">Item objects the caller keeps in memory (e.g. a page's
    /// equipped-item list); their CurrentDurability is updated to match.</param>
    public async Task<IReadOnlyList<string>> ApplyDurabilityLossAsync(
        IEnumerable<AbsorptionRecord> absorptionSteps,
        IEnumerable<Threa.Dal.Dto.CharacterItem>? loadedItems = null)
    {
        var changes = new List<string>();
        var lossByItem = absorptionSteps
            .Where(s => s.DurabilityLost > 0 && Guid.TryParse(s.ItemId, out _))
            .GroupBy(s => Guid.Parse(s.ItemId))
            .Select(g => (ItemId: g.Key, Name: g.First().ItemName, Lost: g.Sum(s => s.DurabilityLost)));

        foreach (var (itemId, name, lost) in lossByItem)
        {
            var item = await _itemDal.GetItemAsync(itemId);
            if (item is null)
                continue;

            int before = item.CurrentDurability ?? item.Template?.MaxDurability ?? 0;
            int after = Math.Max(0, before - lost);
            item.CurrentDurability = after;
            await _itemDal.UpdateItemAsync(item);
            foreach (var loaded in loadedItems?.Where(i => i.Id == itemId) ?? [])
                loaded.CurrentDurability = after;
            changes.Add($"{name}: {before} → {after}" + (after == 0 ? " (broken)" : ""));
        }

        return changes;
    }

    private async Task<List<string>> ApplyOnHitEffectsAsync(
        TargetingAttackerData attackerData, TargetingResolutionData resolution, CharacterEdit target)
    {
        // Armor was penetrated if any damage got through
        bool armorPenetrated = resolution.FATDamage > 0 || resolution.VITDamage > 0;
        AttackEffectContext context;

        if (!string.IsNullOrEmpty(attackerData.AmmoSpecialEffect))
        {
            // Ranged attack with special ammo: a ranged context so ammo effects are collected
            var weaponTemplate = attackerData.WeaponTemplateId > 0
                ? await _templateDal.GetTemplateAsync(attackerData.WeaponTemplateId)
                : null;

            context = new RangedAttackEffectContext
            {
                Attacker = null,
                Target = target,
                WeaponTemplate = weaponTemplate,
                AmmoProperties = new AmmunitionProperties
                {
                    SpecialEffect = attackerData.AmmoSpecialEffect,
                    DamageModifier = attackerData.AmmoDamageModifier
                },
                AttackSV = resolution.SuccessValue,
                HitLocation = resolution.HitLocation,
                IsCriticalHit = AttackEffectContext.IsCritical(resolution.SuccessValue),
                BaseDamageType = attackerData.DamageType,
                ArmorWasPenetrated = armorPenetrated,
                ArmorDamageClass = null,
                ShieldDamageClass = null,
                TargetDamageClass = 0
            };
        }
        else
        {
            // Melee, or ranged without special ammo: weapon template effects only
            if (attackerData.WeaponTemplateId <= 0)
                return [];

            var weaponTemplate = await _templateDal.GetTemplateAsync(attackerData.WeaponTemplateId);
            if (weaponTemplate?.Effects == null || !weaponTemplate.Effects.Any(e => e.IsActive))
                return [];

            context = new AttackEffectContext
            {
                Attacker = null,
                Target = target,
                WeaponTemplate = weaponTemplate,
                AttackSV = resolution.SuccessValue,
                HitLocation = resolution.HitLocation,
                IsCriticalHit = AttackEffectContext.IsCritical(resolution.SuccessValue),
                BaseDamageType = attackerData.DamageType,
                ArmorWasPenetrated = armorPenetrated,
                ArmorDamageClass = null,
                ShieldDamageClass = null,
                TargetDamageClass = 0
            };
        }

        var collected = await _attackEffects.CollectAttackEffectsAsync(context);
        if (!collected.HasEffects)
            return [];

        await _attackEffects.ApplyEffectsAsync(collected, target, attacker: null!);
        return collected.TargetEffects.Select(e => e.Grant.EffectName).ToList();
    }

    #endregion

    #region Attacker: aftermath of a resolved attack

    /// <summary>
    /// Applies the attacker's side of a resolved attack: the AV penalty debuff from a poor
    /// Physicality check (melee). Call once per resolution (not again when the result is
    /// re-published with DamageAccepted). Ammo is handled by <see cref="ConsumeAmmoAsync"/>.
    /// </summary>
    public AttackerOutcome ApplyAttackerAftermath(CharacterEdit attacker, TargetingInteraction interaction)
    {
        if (interaction.Resolution is not { PhysicalityAVPenalty: < 0 } res)
            return new AttackerOutcome();

        var debuff = DebuffBehavior.ApplyPhysicalityPenalty(
            attacker, _effectPortal, res.PhysicalityAVPenalty, res.PhysicalityPenaltyRounds, res.PhysicalityDescription);
        return new AttackerOutcome
        {
            PhysicalityPenaltyDescription = debuff != null ? res.PhysicalityDescription : null
        };
    }

    /// <summary>
    /// Records the ammo a resolved ranged attack used: sets the weapon's loaded ammo to what
    /// the resolution says is left, and takes the rounds used out of the loaded magazine.
    /// Saves the item records directly. Returns the rounds consumed (0 if nothing changed).
    /// </summary>
    public async Task<int> ConsumeAmmoAsync(TargetingInteraction interaction)
    {
        var resolution = interaction.Resolution;
        if (interaction.AttackerData.ActionType != TargetingActionType.RangedAttack ||
            resolution is null || resolution.WeaponItemId == Guid.Empty)
            return 0;

        var weapon = await _itemDal.GetItemAsync(resolution.WeaponItemId);
        if (weapon is null)
            return 0;

        var ammoState = WeaponAmmoState.FromJson(weapon.CustomProperties);
        int consumed = ammoState.LoadedAmmo - resolution.AmmoRemaining;
        ammoState.LoadedAmmo = resolution.AmmoRemaining;
        weapon.CustomProperties = WeaponAmmoState.MergeIntoCustomProperties(weapon.CustomProperties, ammoState);
        await _itemDal.UpdateItemAsync(weapon);

        if (ammoState.LoadedMagazineId.HasValue && consumed > 0)
        {
            var magazine = await _itemDal.GetItemAsync(ammoState.LoadedMagazineId.Value);
            if (magazine != null)
            {
                var magazineState = AmmoContainerState.FromJson(magazine.CustomProperties);
                magazineState.LoadedAmmo = Math.Max(0, magazineState.LoadedAmmo - consumed);
                magazine.CustomProperties = AmmoContainerState.MergeIntoCustomProperties(magazine.CustomProperties, magazineState);
                await _itemDal.UpdateItemAsync(magazine);
            }
        }

        return Math.Max(0, consumed);
    }

    #endregion
}
