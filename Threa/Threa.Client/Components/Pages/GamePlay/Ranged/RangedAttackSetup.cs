using GameMechanics;
using GameMechanics.Combat;

namespace Threa.Client.Components.Pages.GamePlay.Ranged;

/// <summary>
/// What the player has chosen on the ranged attack screen before the roll: fire mode, range,
/// conditions, the TV of an anonymous target, cost and boost; and the figures the screen shows
/// from them. <c>RangedAttackMode</c> owns it; its parts change it and tell the screen.
/// The rules are <see cref="RangeModifiers"/>, <see cref="RangedFire"/> and <see cref="FirearmAttackResolver"/>.
/// </summary>
public sealed class RangedAttackSetup
{
    public FireMode FireMode { get; set; } = FireMode.Single;
    public RangeCategory Range { get; set; } = RangeCategory.Short;
    public bool TargetIsMoving { get; set; }
    public bool TargetIsProne { get; set; }
    public bool TargetIsCrouching { get; set; }
    public CoverType TargetCover { get; set; } = CoverType.None;
    public TargetSize TargetSize { get; set; } = TargetSize.Normal;
    public bool AttackerIsMoving { get; set; }

    /// <summary>The defender's dodge result, added to the TV (dodgeable weapons).</summary>
    public int TvAdjustment { get; set; }

    /// <summary>An anonymous target's whole TV, as the player enters it.</summary>
    public int AnonymousTVModifier { get; set; }

    public ActionCostType CostType { get; set; } = ActionCostType.OneAPOneFat;
    public int BoostValue { get; set; }
    public int BoostAPCost { get; set; }
    public int BoostFATCost { get; set; }

    public void SetCostType(ActionCostType type)
    {
        CostType = type;
        // Reset boost when cost type changes (the screen starts a new Boost card with it)
        ClearBoost();
    }

    /// <summary>
    /// Back to the cost and boost the Action Cost and Boost cards start with (a new attack):
    /// the default cost for the AP and FAT the character has, no boost.
    /// </summary>
    public void ResetCost(int availableAP, int fatigue)
    {
        CostType = ActionCost.DefaultType(availableAP, fatigue);
        ClearBoost();
    }

    private void ClearBoost()
    {
        BoostValue = 0;
        BoostAPCost = 0;
        BoostFATCost = 0;
    }

    /// <summary>
    /// The player chose <paramref name="weapon"/> (or it's the first one shown): keep the fire mode
    /// if it can fire in it, else its first mode. A dodge result entered is kept for when a
    /// dodgeable weapon is chosen again; it only counts for one (<see cref="DodgeAdjustment"/>).
    /// </summary>
    public void SelectWeapon(RangedWeaponInfo? weapon)
    {
        if (weapon == null) return;
        FireMode = weapon.FireModeOrDefault(FireMode);
    }

    public void SetBoostCost((int Boost, int APCost, int FATCost) cost)
    {
        BoostValue = cost.Boost;
        BoostAPCost = cost.APCost;
        BoostFATCost = cost.FATCost;
    }

    /// <summary>The AP left for a boost once the base cost is paid.</summary>
    public int AvailableAPForBoost(int availableAP)
    {
        var baseCost = CostType == ActionCostType.TwoAP ? 2 : 1;
        return Math.Max(0, availableAP - baseCost);
    }

    /// <summary>The FAT left for a boost once the base cost is paid.</summary>
    public int AvailableFATForBoost(int fatigue)
    {
        var baseCost = CostType == ActionCostType.OneAPOneFat ? 1 : 0;
        return Math.Max(0, fatigue - baseCost);
    }

    /// <summary>
    /// The AV before the dice, as the resolver works it out: skill AS, weapon modifier, the
    /// multiple-action penalty and boost, and a moving attacker's penalty (a shot at a target only).
    /// </summary>
    public int AVBase(RangedWeaponInfo? weapon, int multiActionPenalty, bool anonymousTarget)
    {
        if (weapon == null) return 0;
        return Request(weapon, weapon.SkillAS + multiActionPenalty + BoostValue, anonymousTarget).CalculateAVBase();
    }

    /// <summary>Whether the moving attacker's penalty applies: to a shot at a target, not an anonymous one.</summary>
    public bool MovingPenaltyApplies(bool anonymousTarget) => AttackerIsMoving && !anonymousTarget;

    /// <summary>
    /// The TV a shot at a target is rolled against (its first round), as the resolver works it out:
    /// range, conditions, a dodgeable weapon's dodge result and the fire mode (none for AOE).
    /// </summary>
    public int TV(RangedWeaponInfo? weapon)
    {
        var request = new FirearmAttackRequest { FireMode = FireMode };
        if (weapon != null)
            request = Request(weapon, attackerSkillAS: 0, anonymousTarget: false);
        else
            ApplyTargetConditions(request, dodgeable: false);
        return request.CalculateTV();
    }

    /// <summary>The fire mode's TV modifier shown in the summary: none for an AOE weapon.</summary>
    public int FireModeTVModifier(RangedWeaponInfo? weapon) =>
        RangedFire.AttackTVModifier(FireMode, weapon?.IsAOECapable == true);

    /// <summary>The dodge result counted in the TV: only a dodgeable weapon's.</summary>
    public int DodgeAdjustment(RangedWeaponInfo? weapon) =>
        weapon?.IsDodgeable == true ? TvAdjustment : 0;

    /// <summary>Rounds the shot uses (the resolver's count).</summary>
    public int AmmoConsumption(RangedWeaponInfo? weapon) =>
        weapon == null
            ? RangedFire.AmmoUsed(FireMode, 3, 10)
            : Request(weapon, attackerSkillAS: 0, anonymousTarget: false).GetAmmoConsumption();

    public bool HasEnoughAmmo(RangedWeaponInfo? weapon) =>
        weapon != null && weapon.LoadedAmmo >= AmmoConsumption(weapon);

    public string CostDisplay => CostType switch
    {
        ActionCostType.OneAPOneFat => "1 AP + 1 FAT",
        ActionCostType.TwoAP => "2 AP",
        _ => "Unknown"
    };

    public string BoostCostDisplay
    {
        get
        {
            if (BoostValue == 0) return "None";
            if (BoostFATCost > 0)
                return $"{BoostAPCost} AP + {BoostFATCost} FAT (+{BoostValue} AS)";
            return $"{BoostAPCost} AP (+{BoostValue} AS)";
        }
    }

    /// <summary>The resolver's request for a shot with <paramref name="weapon"/> at the AS given.</summary>
    public FirearmAttackRequest Request(RangedWeaponInfo weapon, int attackerSkillAS, bool anonymousTarget)
    {
        var request = new FirearmAttackRequest
        {
            AttackerSkillAS = attackerSkillAS,
            WeaponAVModifier = weapon.WeaponAVModifier,
            FireMode = FireMode,
            BurstSize = weapon.BurstSize,
            SuppressiveRounds = weapon.SuppressiveRounds,
            BaseSVModifier = weapon.BaseSV,
            CurrentLoadedAmmo = weapon.LoadedAmmo,
            AmmoDamageModifier = weapon.AmmoDamageModifier,
            IsDodgeable = weapon.IsDodgeable,
            // AOE properties (from weapon or loaded ammo)
            IsAOEAttack = weapon.IsAOECapable,
            EffectiveBlastRadius = weapon.BlastRadius,
            EffectiveFalloff = weapon.BlastFalloff,
            DirectHitBonus = weapon.DirectHitBonus
        };

        if (anonymousTarget)
        {
            // For anonymous targets, zero out all condition-based TV contributors
            // and use TVAdjustment to make the resolver produce total TV = AnonymousTVModifier.
            // The resolver calculates TV as: CalculateBaseTV() + TVAdjustment [+ fire mode modifier].
            // CalculateBaseTV() with Short range and no conditions = 6.
            // Fire mode modifier: Burst +1, Suppression +3, Single/AOE +0.
            request.AttackerIsMoving = false;
            request.Range = RangeCategory.Short;
            request.TargetIsMoving = false;
            request.TargetIsProne = false;
            request.TargetIsCrouching = false;
            request.TargetCover = CoverType.None;
            request.TargetSize = TargetSize.Normal;

            int baseRangeTV = RangeModifiers.GetBaseTV(RangeCategory.Short); // 6
            // For AOE, the resolver uses the single/AOE path (no fire mode TV added)
            int fireModeTV = RangedFire.AttackTVModifier(FireMode, weapon.IsAOECapable);

            request.TVAdjustment = AnonymousTVModifier - baseRangeTV - fireModeTV;
        }
        else
        {
            ApplyTargetConditions(request, weapon.IsDodgeable);
        }

        return request;
    }

    // The range and conditions of a shot at a target; the dodge result counts only for a dodgeable weapon
    private void ApplyTargetConditions(FirearmAttackRequest request, bool dodgeable)
    {
        request.AttackerIsMoving = AttackerIsMoving;
        request.Range = Range;
        request.TargetIsMoving = TargetIsMoving;
        request.TargetIsProne = TargetIsProne;
        request.TargetIsCrouching = TargetIsCrouching;
        request.TargetCover = TargetCover;
        request.TargetSize = TargetSize;
        request.TVAdjustment = dodgeable ? TvAdjustment : 0;
    }
}
