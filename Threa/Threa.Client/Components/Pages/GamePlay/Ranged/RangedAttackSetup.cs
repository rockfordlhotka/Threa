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
        // Reset boost when cost type changes
        BoostValue = 0;
        BoostAPCost = 0;
        BoostFATCost = 0;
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

    public int AVBase(RangedWeaponInfo? weapon, int multiActionPenalty)
    {
        if (weapon == null) return 0;

        int av = weapon.SkillAS + weapon.WeaponAVModifier + multiActionPenalty + BoostValue;
        if (AttackerIsMoving) av -= 2;
        return av;
    }

    public int TV()
    {
        int tv = RangeModifiers.GetBaseTV(Range);
        tv += RangeModifiers.GetTargetMovementModifier(TargetIsMoving, TargetIsProne, TargetIsCrouching);
        tv += RangeModifiers.GetCoverModifier(TargetCover);
        tv += RangeModifiers.GetSizeModifier(TargetSize);
        tv += TvAdjustment;
        // Fire mode modifiers
        if (FireMode == FireMode.Burst)
            tv += 1;
        else if (FireMode == FireMode.Suppression)
            tv += 3;
        return tv;
    }

    public int AmmoConsumption(RangedWeaponInfo? weapon)
    {
        // AOE attacks (from weapon or ammo) consume 1 round
        if (weapon?.IsAOECapable == true)
            return 1;

        return FireMode switch
        {
            FireMode.Single => 1,
            FireMode.Burst => weapon?.BurstSize ?? 3,
            FireMode.Suppression => weapon?.SuppressiveRounds ?? 10,
            _ => 1
        };
    }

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
            int fireModeTV = RangedFire.TVModifier(FireMode);
            // For AOE, the resolver uses the single/AOE path (no fire mode TV added)
            if (weapon.IsAOECapable)
                fireModeTV = 0;

            request.TVAdjustment = AnonymousTVModifier - baseRangeTV - fireModeTV;
        }
        else
        {
            request.AttackerIsMoving = AttackerIsMoving;
            request.Range = Range;
            request.TargetIsMoving = TargetIsMoving;
            request.TargetIsProne = TargetIsProne;
            request.TargetIsCrouching = TargetIsCrouching;
            request.TargetCover = TargetCover;
            request.TargetSize = TargetSize;
            request.TVAdjustment = TvAdjustment;
        }

        return request;
    }
}
