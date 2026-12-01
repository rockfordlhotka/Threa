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
public readonly record struct ActionCost(int AP, int FAT);

/// <summary>
/// What applying a hit did to the defender.
/// </summary>
public sealed class HitOutcome
{
    public bool Applied { get; init; }
    public int FatigueDamage { get; init; }
    public int VitalityDamage { get; init; }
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

    public CombatService(
        IChildDataPortal<EffectRecord> effectPortal,
        AttackEffectService attackEffects,
        IItemTemplateDal templateDal,
        ICharacterItemDal itemDal)
    {
        _effectPortal = effectPortal;
        _attackEffects = attackEffects;
        _templateDal = templateDal;
        _itemDal = itemDal;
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

    private static ActionCost GetCost(ActionCostType costType, int apBoost, int fatBoost)
    {
        int baseAP = costType == ActionCostType.TwoAP ? 2 : 1;
        int baseFAT = costType == ActionCostType.OneAPOneFat ? 1 : 0;
        return new ActionCost(baseAP + apBoost, baseFAT + fatBoost);
    }

    /// <summary>
    /// Charges the attacker when they lock in their attack.
    /// </summary>
    public void PayAttackCost(CharacterEdit attacker, TargetingAttackerData data) =>
        Charge(attacker, GetAttackCost(data));

    /// <summary>
    /// Gives back what <see cref="PayAttackCost"/> charged, when a confirmed attack is cancelled.
    /// </summary>
    public void RefundAttackCost(CharacterEdit attacker, TargetingAttackerData data) =>
        Refund(attacker, GetAttackCost(data));

    /// <summary>
    /// Charges the defender for an active defense. Returns false (and charges nothing)
    /// for a passive defense.
    /// </summary>
    public bool PayDefenseCost(CharacterEdit defender, TargetingDefenderData data)
    {
        var cost = GetDefenseCost(data);
        if (cost is null) return false;
        Charge(defender, cost.Value);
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

    private static void Charge(CharacterEdit character, ActionCost cost)
    {
        character.ActionPoints.Available -= cost.AP;
        character.ActionPoints.ActionsTakenThisRound += 1;
        character.Fatigue.Value -= cost.FAT;
    }

    private static void Refund(CharacterEdit character, ActionCost cost)
    {
        character.ActionPoints.Available += cost.AP;
        character.ActionPoints.ActionsTakenThisRound -= 1;
        character.Fatigue.Value += cost.FAT;
    }

    #endregion

    #region Defender: applying a hit

    /// <summary>
    /// Applies a resolved hit to the defender: the damage goes into the pending FAT/VIT
    /// pools (GAME_RULES_SPECIFICATION.md: "Damage is not applied instantly but accumulates
    /// in pending pools"), then the weapon's and ammo's on-hit effects are applied.
    /// Does nothing for a miss.
    /// </summary>
    public async Task<HitOutcome> ApplyHitAsync(CharacterEdit defender, TargetingInteraction interaction)
    {
        var resolution = interaction.Resolution;
        if (resolution is null || !resolution.IsHit)
            return new HitOutcome();

        defender.Fatigue.PendingDamage += resolution.FATDamage;
        defender.Vitality.PendingDamage += resolution.VITDamage;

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
            EffectsApplied = effects,
            Warning = warning
        };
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
