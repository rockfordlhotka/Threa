using System;
using GameMechanics.Combat;

namespace GameMechanics.Messaging;

/// <summary>
/// Resolves targeting interactions (melee, ranged, medical) from the
/// attacker and defender data exchanged by the targeting workflow.
/// Pure game-rule logic: all randomness comes from the supplied <see cref="IDiceRoller"/>.
/// </summary>
public static class TargetingResolver
{
    /// <summary>TV for the automatic Physicality damage-bonus check.</summary>
    public const int PhysicalityTV = 8;

    public static TargetingResolutionData ResolveMeleeAttack(
        TargetingAttackerData attackerData,
        TargetingDefenderData defenderData,
        IDiceRoller diceRoller)
    {
        var hitLocationCalculator = new HitLocationCalculator(diceRoller);

        // Calculate attacker AV
        int avBase = attackerData.SkillAS + attackerData.WeaponAVModifier;
        if (attackerData.IsMoving)
            avBase -= 2;
        if (attackerData.IsCalledShot)
            avBase -= 2;
        avBase += attackerData.APBoost + attackerData.FATBoost;

        int attackRoll = diceRoller.Roll4dFPlus();
        int av = avBase + attackRoll;

        // Calculate defender TV based on defense type
        int tv;
        int defenseRoll = 0;
        string defenseBreakdown;

        switch (defenderData.DefenseType)
        {
            case DefenseType.Passive:
                tv = defenderData.DodgeAS - 1;
                defenseBreakdown = $"Passive Defense: Dodge AS {defenderData.DodgeAS} - 1 = TV {tv}";
                break;
            case DefenseType.Dodge:
                defenseRoll = diceRoller.Roll4dFPlus();
                tv = defenderData.DodgeAS + defenseRoll + defenderData.APBoost + defenderData.FATBoost;
                defenseBreakdown = $"Active Dodge: {defenderData.DodgeAS} + {defenseRoll} (roll) + {defenderData.APBoost + defenderData.FATBoost} (boost) = TV {tv}";
                break;
            case DefenseType.Parry:
                defenseRoll = diceRoller.Roll4dFPlus();
                tv = defenderData.ParryAS + defenseRoll + defenderData.APBoost + defenderData.FATBoost;
                defenseBreakdown = $"Parry: {defenderData.ParryAS} + {defenseRoll} (roll) + {defenderData.APBoost + defenderData.FATBoost} (boost) = TV {tv}";
                break;
            case DefenseType.ShieldBlock:
                defenseRoll = diceRoller.Roll4dFPlus();
                tv = defenderData.ShieldAS + defenseRoll + defenderData.APBoost + defenderData.FATBoost;
                defenseBreakdown = $"Shield Block: {defenderData.ShieldAS} + {defenseRoll} (roll) + {defenderData.APBoost + defenderData.FATBoost} (boost) = TV {tv}";
                break;
            default:
                tv = defenderData.DodgeAS - 1;
                defenseBreakdown = $"Default Passive: TV {tv}";
                break;
        }

        int sv = av - tv;
        bool isHit = sv >= 0;

        // Determine hit location
        HitLocation hitLocation;
        if (isHit && attackerData.IsCalledShot && attackerData.CalledShotLocation.HasValue)
        {
            // Called shot: SV >= 2 hits intended location, SV 0-1 hits random
            hitLocation = sv >= 2 ? attackerData.CalledShotLocation.Value : hitLocationCalculator.DetermineHitLocation();
        }
        else if (isHit)
        {
            hitLocation = hitLocationCalculator.DetermineHitLocation();
        }
        else
        {
            hitLocation = HitLocation.Torso; // Default for miss
        }

        // Calculate damage
        int fatDamage = 0;
        int vitDamage = 0;
        int damageClass = attackerData.WeaponDamageClass;
        int baseSV = sv;
        int? physRV = null;
        PhysicalityBonusResult? physBonus = null;

        if (isHit)
        {
            // Physicality check (GAME_RULES_SPECIFICATION.md "Physicality and Damage Bonus"):
            // Roll Physicality AS + 4dF+ vs TV 8; RV = roll - 8. Positive RVs add SV,
            // negative RVs give the attacker an AV penalty for some rounds (RVS chart).
            if (attackerData.UsePhysicality)
            {
                int physRoll = diceRoller.Roll4dFPlus();
                physRV = attackerData.PhysicalityAS + physRoll - PhysicalityTV;
                physBonus = CombatResultTables.GetPhysicalityBonus(physRV.Value);
                sv += physBonus.SVModifier;
            }

            // Apply weapon SV modifier - check for multi-type damage
            var damageProfile = attackerData.GetWeaponDamageProfile();
            if (damageProfile != null && damageProfile.IsMultiType)
            {
                // Multi-type: sum all effective SVs for the simple FAT/VIT display
                foreach (var typeEntry in damageProfile.GetNonZeroTypes())
                {
                    int typeEffectiveSV = sv + typeEntry.Value;
                    // SV 0 is still a hit (damage table: SV 0 = 1d6÷3)
                    if (typeEffectiveSV >= 0)
                    {
                        var typeDamage = CombatResultTables.GetDamage(typeEffectiveSV);
                        fatDamage += DamageClassScaling.Convert(typeDamage.FatigueDamage, damageClass, defenderData.DamageClass);
                        vitDamage += DamageClassScaling.Convert(typeDamage.VitalityDamage, damageClass, defenderData.DamageClass);
                    }
                }
            }
            else
            {
                int effectiveSV = sv + attackerData.WeaponSVModifier;
                var damage = CombatResultTables.GetDamage(effectiveSV);
                fatDamage = DamageClassScaling.Convert(damage.FatigueDamage, damageClass, defenderData.DamageClass);
                vitDamage = DamageClassScaling.Convert(damage.VitalityDamage, damageClass, defenderData.DamageClass);
            }
        }

        string attackBreakdown = $"Attack: {attackerData.SkillAS} (skill) + {attackerData.WeaponAVModifier} (weapon)";
        if (attackerData.IsMoving) attackBreakdown += " - 2 (moving)";
        if (attackerData.IsCalledShot) attackBreakdown += " - 2 (called shot)";
        if (attackerData.APBoost + attackerData.FATBoost > 0)
            attackBreakdown += $" + {attackerData.APBoost + attackerData.FATBoost} (boost)";
        attackBreakdown += $" + {attackRoll} (roll) = AV {av}";

        string attackerNarrative = isHit
            ? GenerateHitNarrative(sv, hitLocation, attackerData.WeaponName ?? "weapon")
            : GenerateMissNarrative();

        string defenderDetails = $"{attackBreakdown}\n{defenseBreakdown}\nSV = {av} - {tv} = {baseSV}";
        if (isHit && physBonus != null)
        {
            if (physBonus.SVModifier != 0)
                defenderDetails += $" + {physBonus.SVModifier} (physicality) = {sv}";
            defenderDetails += $"\nPhysicality: AS {attackerData.PhysicalityAS}, RV {physRV} - {physBonus.Description}";
        }
        if (isHit)
        {
            var damageProfileDisplay = attackerData.GetWeaponDamageProfile();
            if (damageProfileDisplay != null && damageProfileDisplay.IsMultiType)
            {
                defenderDetails += $" + weapon ({damageProfileDisplay.ToDisplayString()})";
            }
            else if (attackerData.WeaponSVModifier != 0)
            {
                int effectiveSVDisplay = sv + attackerData.WeaponSVModifier;
                defenderDetails += $" + {attackerData.WeaponSVModifier} (weapon) = {effectiveSVDisplay}";
            }
            defenderDetails += $"\nHit Location: {hitLocation}\nDamage: {fatDamage} FAT, {vitDamage} VIT";
        }

        return new TargetingResolutionData
        {
            AttackerAV = av,
            DefenderTV = tv,
            DiceRoll = attackRoll,
            SuccessValue = sv,
            IsHit = isHit,
            HitLocation = hitLocation,
            DamageClass = damageClass,
            FATDamage = fatDamage,
            VITDamage = vitDamage,
            AttackerNarrative = attackerNarrative,
            DefenderDetails = defenderDetails,
            AttackBreakdown = attackBreakdown,
            DefenseBreakdown = defenseBreakdown,
            PhysicalityRV = physRV,
            PhysicalitySVBonus = physBonus?.SVModifier ?? 0,
            PhysicalityAVPenalty = physBonus?.AttackerAVPenalty ?? 0,
            PhysicalityPenaltyRounds = physBonus?.PenaltyDurationRounds ?? 0,
            PhysicalityDescription = physBonus?.Description
        };
    }

    public static TargetingResolutionData ResolveRangedAttack(
        TargetingAttackerData attackerData,
        TargetingDefenderData defenderData,
        IDiceRoller diceRoller)
    {
        var hitLocationCalculator = new HitLocationCalculator(diceRoller);

        // Calculate base TV from range and conditions
        int baseTV = attackerData.Range.HasValue ? RangeModifiers.GetBaseTV(attackerData.Range.Value) : 8;

        // Add defender modifiers to TV
        if (defenderData.IsMoving) baseTV += 2;
        if (defenderData.IsProne) baseTV += 2;
        if (defenderData.IsCrouching) baseTV += 2;
        baseTV += RangeModifiers.GetCoverModifier(defenderData.Cover);
        baseTV += RangeModifiers.GetSizeModifier(defenderData.Size);

        // Calculate attacker AV
        int avBase = attackerData.SkillAS + attackerData.WeaponAVModifier + attackerData.AimBonus;
        if (attackerData.IsMoving)
            avBase -= 2;
        if (attackerData.IsCalledShot)
            avBase -= 2;
        avBase += attackerData.APBoost + attackerData.FATBoost;

        int attackRoll = diceRoller.Roll4dFPlus();
        int av = avBase + attackRoll;

        // For dodgeable weapons, defender can dodge
        int tv = baseTV;
        int defenseRoll = 0;
        string defenseBreakdown;

        if (attackerData.IsDodgeable && defenderData.DefenseType == DefenseType.Dodge)
        {
            defenseRoll = diceRoller.Roll4dFPlus();
            int dodgeTV = defenderData.DodgeAS + defenseRoll + defenderData.APBoost + defenderData.FATBoost;
            tv = Math.Max(baseTV, dodgeTV);
            defenseBreakdown = $"Active Dodge vs Dodgeable: max({baseTV} base, {dodgeTV} dodge) = TV {tv}";
        }
        else
        {
            defenseBreakdown = $"Ranged TV: {attackerData.Range} range ({RangeModifiers.GetBaseTV(attackerData.Range ?? RangeCategory.Medium)})";
            if (defenderData.IsMoving) defenseBreakdown += " + 2 (moving)";
            if (defenderData.IsProne) defenseBreakdown += " + 2 (prone)";
            if (defenderData.IsCrouching) defenseBreakdown += " + 2 (crouching)";
            if (defenderData.Cover != CoverType.None) defenseBreakdown += $" + {RangeModifiers.GetCoverModifier(defenderData.Cover)} ({defenderData.Cover} cover)";
            defenseBreakdown += $" = TV {tv}";
        }

        int sv = av - tv;
        bool isHit = sv >= 0;

        // Determine hit location
        HitLocation hitLocation;
        if (isHit && attackerData.IsCalledShot && attackerData.CalledShotLocation.HasValue)
        {
            hitLocation = sv >= 2 ? attackerData.CalledShotLocation.Value : hitLocationCalculator.DetermineHitLocation();
        }
        else if (isHit)
        {
            hitLocation = hitLocationCalculator.DetermineHitLocation();
        }
        else
        {
            hitLocation = HitLocation.Torso;
        }

        // Calculate damage
        int fatDamage = 0;
        int vitDamage = 0;
        int damageClass = attackerData.WeaponDamageClass;
        // Ammo damage modifier is an SV modifier (as in FirearmAttackResolver), not a damage class change
        int svModifier = attackerData.WeaponSVModifier + attackerData.AmmoDamageModifier;

        if (isHit)
        {
            int effectiveSV = sv + svModifier;
            var damage = CombatResultTables.GetDamage(effectiveSV);
            fatDamage = DamageClassScaling.Convert(damage.FatigueDamage, damageClass, defenderData.DamageClass);
            vitDamage = DamageClassScaling.Convert(damage.VitalityDamage, damageClass, defenderData.DamageClass);
        }

        string attackBreakdown = $"Attack: {attackerData.SkillAS} (skill) + {attackerData.WeaponAVModifier} (weapon)";
        if (attackerData.AimBonus > 0) attackBreakdown += $" + {attackerData.AimBonus} (aim)";
        if (attackerData.IsMoving) attackBreakdown += " - 2 (moving)";
        if (attackerData.IsCalledShot) attackBreakdown += " - 2 (called shot)";
        if (attackerData.APBoost + attackerData.FATBoost > 0)
            attackBreakdown += $" + {attackerData.APBoost + attackerData.FATBoost} (boost)";
        attackBreakdown += $" + {attackRoll} (roll) = AV {av}";

        string attackerNarrative = isHit
            ? GenerateHitNarrative(sv, hitLocation, attackerData.WeaponName ?? "weapon")
            : GenerateMissNarrative();

        string defenderDetails = $"{attackBreakdown}\n{defenseBreakdown}\nSV = {av} - {tv} = {sv}";
        if (isHit)
        {
            if (attackerData.WeaponSVModifier != 0)
                defenderDetails += $" + {attackerData.WeaponSVModifier} (weapon)";
            if (attackerData.AmmoDamageModifier != 0)
                defenderDetails += $" + {attackerData.AmmoDamageModifier} (ammo)";
            if (attackerData.WeaponSVModifier != 0 || attackerData.AmmoDamageModifier != 0)
                defenderDetails += $" = {sv + svModifier}";
            defenderDetails += $"\nHit Location: {hitLocation}\nDamage: {fatDamage} FAT, {vitDamage} VIT";
        }

        int ammoConsumed = attackerData.FireMode switch
        {
            FireMode.Burst => attackerData.BurstSize,
            FireMode.Suppression => attackerData.SuppressiveRounds,
            _ => 1
        };
        int ammoRemaining = Math.Max(0, attackerData.CurrentLoadedAmmo - ammoConsumed);

        return new TargetingResolutionData
        {
            AttackerAV = av,
            DefenderTV = tv,
            DiceRoll = attackRoll,
            SuccessValue = sv,
            IsHit = isHit,
            HitLocation = hitLocation,
            DamageClass = damageClass,
            FATDamage = fatDamage,
            VITDamage = vitDamage,
            AttackerNarrative = attackerNarrative,
            DefenderDetails = defenderDetails,
            AttackBreakdown = attackBreakdown,
            DefenseBreakdown = defenseBreakdown,
            WeaponItemId = attackerData.WeaponItemId,
            AmmoConsumed = ammoConsumed,
            AmmoRemaining = ammoRemaining
        };
    }

    public static TargetingResolutionData ResolveMedicalAction(
        TargetingAttackerData attackerData,
        IDiceRoller diceRoller)
    {
        // Medical actions resolve against a fixed TV (typically 8)
        const int medicalTV = 8;

        int avBase = attackerData.SkillAS;
        avBase += attackerData.APBoost + attackerData.FATBoost;

        int roll = diceRoller.Roll4dFPlus();
        int av = avBase + roll;
        int sv = av - medicalTV;
        bool isSuccess = sv >= 0;

        string attackBreakdown = $"Medical: {attackerData.SkillAS} (skill)";
        if (attackerData.APBoost + attackerData.FATBoost > 0)
            attackBreakdown += $" + {attackerData.APBoost + attackerData.FATBoost} (boost)";
        attackBreakdown += $" + {roll} (roll) = {av} vs TV {medicalTV}";

        string narrative = isSuccess
            ? $"Successfully treated with {attackerData.SkillName}."
            : $"Treatment with {attackerData.SkillName} was unsuccessful.";

        return new TargetingResolutionData
        {
            AttackerAV = av,
            DefenderTV = medicalTV,
            DiceRoll = roll,
            SuccessValue = sv,
            IsHit = isSuccess,
            HitLocation = HitLocation.Torso,
            DamageClass = 0,
            FATDamage = 0,
            VITDamage = 0,
            AttackerNarrative = narrative,
            DefenderDetails = $"{attackBreakdown}\nResult: {(isSuccess ? "Success" : "Failure")} (SV {sv})",
            AttackBreakdown = attackBreakdown,
            DefenseBreakdown = $"Medical TV: {medicalTV}"
        };
    }

    private static string GenerateHitNarrative(int sv, HitLocation location, string weaponName)
    {
        string severity = sv switch
        {
            >= 6 => "devastating",
            >= 4 => "solid",
            >= 2 => "clean",
            >= 0 => "glancing",
            _ => "weak"
        };

        string locationText = location switch
        {
            HitLocation.Head => "head",
            HitLocation.Torso => "torso",
            HitLocation.LeftArm => "left arm",
            HitLocation.RightArm => "right arm",
            HitLocation.LeftLeg => "left leg",
            HitLocation.RightLeg => "right leg",
            _ => "body"
        };

        return $"A {severity} hit to the {locationText} with {weaponName}.";
    }

    private static string GenerateMissNarrative()
    {
        return "The attack misses.";
    }
}
