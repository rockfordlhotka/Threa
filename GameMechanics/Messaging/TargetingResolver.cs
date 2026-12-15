using System;
using System.Collections.Generic;
using System.Linq;
using GameMechanics.Combat;

namespace GameMechanics.Messaging;

/// <summary>
/// Resolves targeting interactions (melee, ranged, medical) from the
/// attacker and defender data exchanged by the targeting workflow.
/// Pure game-rule logic: all randomness comes from the supplied <see cref="IDiceRoller"/>.
/// </summary>
/// <remarks>
/// A hit goes through the damage sequence of COMBAT_SYSTEM.md "Damage Resolution":
/// shield (if a shield block succeeded), then the armor covering the hit location (with
/// the armor skill check), then the damage dice, which give FAT, VIT and wounds. The
/// defender's equipment comes from <see cref="TargetingDefenderData"/>; no equipment
/// means unarmored. Nothing passed in is changed.
/// </remarks>
public static class TargetingResolver
{
    /// <summary>TV for the automatic Physicality damage-bonus check.</summary>
    public const int PhysicalityTV = CombatChecks.PhysicalityTV;

    /// <summary>TV for a shield block roll (Shield AS + 4dF+ vs 8).</summary>
    public const int ShieldBlockTV = CombatChecks.ShieldBlockTV;

    // The light's TV modifier in a breakdown: "+ 1 (light)"
    private static string LightText(int lightTV) =>
        $"{(lightTV >= 0 ? "+" : "-")} {Math.Abs(lightTV)} (light)";

    // Stage 19: what the battle map changed when the exchange resolved, at the end of a breakdown:
    // "; on the map at resolution: Bram moved: +2 TV, now at Long range (TV 10)"
    private static string AtResolutionText(IReadOnlyList<string> changes) =>
        changes.Count == 0 ? string.Empty : $"; on the map at resolution: {string.Join(", ", changes)}";

    public static TargetingResolutionData ResolveMeleeAttack(
        TargetingAttackerData attackerData,
        TargetingDefenderData defenderData,
        IDiceRoller diceRoller)
    {
        var hitLocationCalculator = new HitLocationCalculator(diceRoller);

        // Calculate attacker AV
        int avBase = attackerData.SkillAS + attackerData.WeaponAVModifier + attackerData.MultipleActionPenalty;
        if (attackerData.IsMoving)
            avBase -= 2;
        if (attackerData.IsCalledShot)
            avBase -= 2;
        avBase += attackerData.APBoost + attackerData.FATBoost;

        int attackRoll = diceRoller.Roll4dFPlus();
        int av = avBase + attackRoll;

        // Calculate defender TV based on defense type
        var (tv, defenseBreakdown, shieldBlock) = DefenseTV(defenderData, diceRoller, parryAllowed: true);

        // Stage 16: a target the attacker can't see (in the dark, only sensed, struck blind at a spot): +2 TV
        if (defenderData.LightTV != 0)
        {
            tv += defenderData.LightTV;
            defenseBreakdown += $"; {LightText(defenderData.LightTV)} = TV {tv}";
        }

        if (defenderData.IsDefenseless)
        {
            // A dead defender doesn't block; the TV stands, but the attack hits (SV at least 0)
            shieldBlock = null;
            defenseBreakdown += "; dead: no defense, the attack hits";
        }
        defenseBreakdown += AtResolutionText(attackerData.MapChangesToDefense);

        int rawSV = av - tv;
        int sv = defenderData.IsDefenseless ? Math.Max(0, rawSV) : rawSV;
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

        int damageClass = attackerData.WeaponDamageClass;
        int baseSV = sv;
        int? physRV = null;
        PhysicalityBonusResult? physBonus = null;
        DamageOutcome damage = DamageOutcome.None;

        if (isHit)
        {
            // Physicality check (GAME_RULES_SPECIFICATION.md "Physicality and Damage Bonus"):
            // Roll Physicality AS + 4dF+ vs TV 8; RV = roll - 8. Positive RVs add SV,
            // negative RVs give the attacker an AV penalty for some rounds (RVS chart).
            if (attackerData.UsePhysicality)
            {
                var physicality = CombatChecks.Physicality(attackerData.PhysicalityAS, diceRoller);
                physRV = physicality.RV;
                physBonus = physicality.Bonus;
                sv += physBonus.SVModifier;
            }

            damage = ResolveDamage(attackerData, defenderData, sv, hitLocation, shieldBlock, diceRoller,
                critical: Combat.Effects.AttackEffectContext.IsCritical(sv));
        }

        string attackBreakdown = $"Attack: {attackerData.SkillAS} (skill) + {attackerData.WeaponAVModifier} (weapon)";
        if (attackerData.IsMoving) attackBreakdown += " - 2 (moving)";
        if (attackerData.IsCalledShot) attackBreakdown += " - 2 (called shot)";
        attackBreakdown += MultipleActionText(attackerData.MultipleActionPenalty);
        if (attackerData.APBoost + attackerData.FATBoost > 0)
            attackBreakdown += $" + {attackerData.APBoost + attackerData.FATBoost} (boost)";
        attackBreakdown += $" + {attackRoll} (roll) = AV {av}";
        attackBreakdown += AtResolutionText(attackerData.MapChangesToAttack);

        string attackerNarrative = isHit
            ? GenerateHitNarrative(sv, hitLocation, attackerData.WeaponName ?? "weapon")
            : GenerateMissNarrative();

        string defenderDetails = $"{attackBreakdown}\n{defenseBreakdown}\n{SvText(av, tv, rawSV, baseSV)}";
        if (isHit && physBonus != null)
        {
            if (physBonus.SVModifier != 0)
                defenderDetails += $" + {physBonus.SVModifier} (physicality) = {sv}";
            defenderDetails += $"\nPhysicality: AS {attackerData.PhysicalityAS}, RV {physRV} - {physBonus.Description}";
        }
        if (isHit)
            defenderDetails += $"\nHit Location: {hitLocation}\n{damage.Summary}";

        return new TargetingResolutionData
        {
            AttackerAV = av,
            DefenderTV = tv,
            DiceRoll = attackRoll,
            SuccessValue = sv,
            IsHit = isHit,
            HitLocation = hitLocation,
            DamageClass = damageClass,
            FATDamage = damage.Fatigue,
            VITDamage = damage.Vitality,
            WoundCount = damage.Wounds,
            ShieldBlockRV = shieldBlock?.RV,
            ShieldBlockSucceeded = shieldBlock?.Succeeded ?? false,
            DamageByType = damage.ByType,
            FullyAbsorbed = isHit && damage.FullyAbsorbed,
            DamageSummary = isHit ? damage.Summary : null,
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

    // The defense's TV against a melee attack, or a power attack (parryAllowed false: a power can't be parried, so a
    // parry, which the defense options don't offer against one, counts as passive): passive Dodge AS - 1, an active dodge
    // or parry rolled, a shield block rolled against its own TV beside the passive TV (it makes the shield absorb)
    private static (int TV, string Breakdown, ShieldBlockRoll? ShieldBlock) DefenseTV(TargetingDefenderData defenderData,
        IDiceRoller diceRoller, bool parryAllowed)
    {
        int tv;
        int defenseRoll;
        string defenseBreakdown;
        ShieldBlockRoll? shieldBlock = null;

        switch (defenderData.DefenseType)
        {
            case DefenseType.Passive:
                tv = defenderData.DodgeAS - 1;
                defenseBreakdown = $"Passive Defense: Dodge AS {defenderData.DodgeAS} - 1 = TV {tv}";
                break;
            case DefenseType.Dodge:
                defenseRoll = diceRoller.Roll4dFPlus();
                tv = defenderData.DodgeAS + defenseRoll + defenderData.APBoost + defenderData.FATBoost + defenderData.MultipleActionPenalty;
                defenseBreakdown = $"Active Dodge: {defenderData.DodgeAS} + {defenseRoll} (roll) + {defenderData.APBoost + defenderData.FATBoost} (boost){MultipleActionText(defenderData.MultipleActionPenalty)} = TV {tv}";
                break;
            case DefenseType.Parry when parryAllowed:
                defenseRoll = diceRoller.Roll4dFPlus();
                tv = defenderData.ParryAS + defenseRoll + defenderData.APBoost + defenderData.FATBoost + defenderData.MultipleActionPenalty;
                defenseBreakdown = $"Parry: {defenderData.ParryAS} + {defenseRoll} (roll) + {defenderData.APBoost + defenderData.FATBoost} (boost){MultipleActionText(defenderData.MultipleActionPenalty)} = TV {tv}";
                break;
            case DefenseType.ShieldBlock:
                // COMBAT_SYSTEM.md "Active Defense: Shield Block": the block is rolled vs a
                // fixed TV 8 and makes the shield absorb; it does not set the TV against the
                // attack, so the attack is against the passive TV.
                tv = defenderData.DodgeAS - 1;
                shieldBlock = RollShieldBlock(defenderData, diceRoller);
                defenseBreakdown = $"Passive Defense: Dodge AS {defenderData.DodgeAS} - 1 = TV {tv}; {shieldBlock.Breakdown}";
                break;
            case DefenseType.Power when defenderData.ReactionCast is { } cast:
                // Stage 5e: an instant cast as the defense, used like a dodge: the cast's total is the TV (its boost
                // and multiple-action penalty are in it)
                tv = cast.Total;
                defenseBreakdown = $"{PowerDefenseText(cast)} = TV {tv}";
                break;
            default:
                tv = defenderData.DodgeAS - 1;
                defenseBreakdown = $"Default Passive: TV {tv}";
                break;
        }
        return (tv, defenseBreakdown, shieldBlock);
    }

    // "Casts Ward (Ward 6 + 2 = 8 vs TV 7, SV +1)", with a failure's penalty and the concentration the cast ended
    private static string PowerDefenseText(Powers.ReactionRoll cast) =>
        $"Casts {cast.Describe()}{(cast.ConcentrationNote is { } broke ? $" [{broke}]" : "")}";

    /// <summary>
    /// Resolves a power attack (design/POWERS.md "Built (stage 5a)", decision 55): the power was cast already, so its AV
    /// is the cast's total (<see cref="PowerAttackData.AV"/>), not rolled again; the target defends as against a melee
    /// attack (passive, dodge or a shield block; a power can't be parried), with the light's modifier. A hit with SV
    /// damage goes through shield and armor as a weapon's does, the power's base damage and the power poured in added
    /// to the SV (<see cref="PowerAttackData.DamageBonus"/>, as a weapon's SV modifier); the power's effect is put on
    /// the target when the hit is applied (<see cref="Combat.CombatService.ApplyHitAsync"/>). A resisted power (stage 5b,
    /// <see cref="PowerAttackData.IsResisted"/>) is rolled against the target's resistance instead
    /// (<see cref="TargetingDefenderData.ResistAS"/> + 4dF+): no shield block and no light; its damage still goes through
    /// armor by type (armor always absorbs, and only what absorbs that type does).
    /// </summary>
    public static TargetingResolutionData ResolvePowerAttack(
        TargetingAttackerData attackerData,
        TargetingDefenderData defenderData,
        IDiceRoller diceRoller)
    {
        var cast = attackerData.PowerAttack
            ?? throw new ArgumentException("A power attack carries its cast.", nameof(attackerData));
        int av = cast.AV;

        int tv;
        string defenseBreakdown;
        ShieldBlockRoll? shieldBlock = null;
        if (cast.IsResisted)
        {
            // Stage 5b: the target resists (decision 55's saving throw): its AS with what it resists with + 4dF+, nothing
            // else (no shield, no light: it isn't dodged), SV = AV - that roll as against a defense
            int resistRoll = diceRoller.Roll4dFPlus();
            tv = defenderData.ResistAS + resistRoll;
            defenseBreakdown = $"Resists with {defenderData.ResistName ?? cast.ResistWith}: {defenderData.ResistAS} + {resistRoll} (roll) = TV {tv}";
        }
        else
        {
            (tv, defenseBreakdown, shieldBlock) = DefenseTV(defenderData, diceRoller, parryAllowed: false);
            if (defenderData.LightTV != 0)
            {
                tv += defenderData.LightTV;
                defenseBreakdown += $"; {LightText(defenderData.LightTV)} = TV {tv}";
            }
        }
        if (defenderData.IsDefenseless)
        {
            shieldBlock = null;
            defenseBreakdown += cast.IsResisted ? "; dead: no resistance, it takes hold" : "; dead: no defense, the attack hits";
        }
        if (!cast.IsResisted)
            defenseBreakdown += AtResolutionText(attackerData.MapChangesToDefense);

        int rawSV = av - tv;
        int sv = defenderData.IsDefenseless ? Math.Max(0, rawSV) : rawSV;
        bool isHit = sv >= 0;
        var hitLocation = isHit ? new HitLocationCalculator(diceRoller).DetermineHitLocation() : HitLocation.Torso;

        // Stage 5d: a power that reads RVs deals RVs + its bonus (decision 61), else the hit's SV (like a weapon)
        int damageSV = Powers.PowerScales.DamageSV(cast.Scale, cast.ScaleSV ?? sv);
        var damage = isHit && cast.DealsDamage
            ? ResolveDamage(attackerData, defenderData, damageSV, hitLocation, shieldBlock, diceRoller,
                critical: Combat.Effects.AttackEffectContext.IsCritical(sv))
            : DamageOutcome.None;

        string attackBreakdown = $"Cast: {cast.RollText}; AV {av}" + AtResolutionText(attackerData.MapChangesToAttack);
        string svText = SvText(av, tv, rawSV, sv);
        if (isHit && cast.DealsDamage && damageSV != sv)
            svText += $"; damage reads RVs {damageSV}";
        if (isHit && cast.DealsDamage && cast.DamageBonus != 0)
            svText += $"; {cast.PowerName} adds {cast.DamageBonus} to the damage";
        if (isHit && cast.ScaleReported && Powers.PowerScales.Read(cast.Scale, cast.ScaleSV ?? sv) is { } reading)
            svText += $"; {reading.Text}";
        string defenderDetails = $"{attackBreakdown}\n{defenseBreakdown}\n{svText}";
        if (isHit && cast.DealsDamage)
            defenderDetails += $"\nHit Location: {hitLocation}\n{damage.Summary}";

        string narrative = !isHit
            ? cast.IsResisted ? $"{cast.PowerName} is resisted." : $"{cast.PowerName} misses."
            : cast.DealsDamage
                ? GenerateHitNarrative(sv, hitLocation, cast.PowerName)
                : $"{cast.PowerName} takes hold (SV {sv}).";

        return new TargetingResolutionData
        {
            AttackerAV = av,
            DefenderTV = tv,
            DiceRoll = 0,
            SuccessValue = sv,
            IsHit = isHit,
            HitLocation = hitLocation,
            DamageClass = attackerData.WeaponDamageClass,
            FATDamage = damage.Fatigue,
            VITDamage = damage.Vitality,
            WoundCount = damage.Wounds,
            ShieldBlockRV = shieldBlock?.RV,
            ShieldBlockSucceeded = shieldBlock?.Succeeded ?? false,
            DamageByType = damage.ByType,
            FullyAbsorbed = isHit && cast.DealsDamage && damage.FullyAbsorbed,
            DamageSummary = isHit && cast.DealsDamage ? damage.Summary : null,
            AttackerNarrative = narrative,
            DefenderDetails = defenderDetails,
            AttackBreakdown = attackBreakdown,
            DefenseBreakdown = defenseBreakdown
        };
    }

    /// <summary>
    /// Resolves a ranged attack (COMBAT_SYSTEM.md "Ranged Attack" and "Fire Modes"), with the
    /// same rule as the Play page's ranged attack (<see cref="FirearmAttackResolver"/>): each
    /// round that hits deals SV = RV / 2 (<see cref="RangedFire.SuccessValue"/>), and the weapon's
    /// base SV and the ammo's damage modifier are added in damage resolution. Burst fire puts the
    /// first round at TV +1 and each later round at +1 more, and resolves each hitting round on
    /// its own (its own location, armor and damage); suppression fire is one round at TV +3.
    /// </summary>
    public static TargetingResolutionData ResolveRangedAttack(
        TargetingAttackerData attackerData,
        TargetingDefenderData defenderData,
        IDiceRoller diceRoller)
    {
        var hitLocationCalculator = new HitLocationCalculator(diceRoller);
        var fireMode = attackerData.FireMode ?? FireMode.Single;

        // Without the rounds loaded the weapon doesn't fire (the Play page's ranged attack refuses
        // the same shot); callers refuse it before it's paid for (HasEnoughAmmo)
        if (!attackerData.HasEnoughAmmo)
            return NotEnoughAmmo(attackerData);

        // Calculate base TV from range and conditions
        int baseTV = attackerData.Range.HasValue ? RangeModifiers.GetBaseTV(attackerData.Range.Value) : GameRules.StandardTV;

        // Add defender modifiers to TV
        if (defenderData.IsMoving) baseTV += 2;
        if (defenderData.IsProne) baseTV += 2;
        if (defenderData.IsCrouching) baseTV += 2;
        baseTV += RangeModifiers.GetCoverModifier(defenderData.Cover);
        baseTV += RangeModifiers.GetSizeModifier(defenderData.Size);
        // Stage 16: dim light on the target +1, firing blind +4 (stacks with cover)
        baseTV += defenderData.LightTV;

        // Calculate attacker AV
        int avBase = attackerData.SkillAS + attackerData.WeaponAVModifier + attackerData.AimBonus + attackerData.MultipleActionPenalty;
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
        ShieldBlockRoll? shieldBlock = null;

        if (attackerData.IsDodgeable && defenderData.DefenseType == DefenseType.Dodge)
        {
            defenseRoll = diceRoller.Roll4dFPlus();
            int dodgeTV = defenderData.DodgeAS + defenseRoll + defenderData.APBoost + defenderData.FATBoost + defenderData.MultipleActionPenalty;
            tv = Math.Max(baseTV, dodgeTV);
            defenseBreakdown = $"Active Dodge vs Dodgeable: max({baseTV} base, {dodgeTV} dodge{MultipleActionText(defenderData.MultipleActionPenalty)}) = TV {tv}";
        }
        else if (attackerData.IsDodgeable && defenderData is { DefenseType: DefenseType.Power, ReactionCast: { } cast })
        {
            // Stage 5e: an instant cast as the defense is used as a dodge is
            tv = Math.Max(baseTV, cast.Total);
            defenseBreakdown = $"{PowerDefenseText(cast)}; max({baseTV} base, {cast.Total} cast) = TV {tv}";
        }
        else
        {
            defenseBreakdown = $"Ranged TV: {attackerData.Range} range ({RangeModifiers.GetBaseTV(attackerData.Range ?? RangeCategory.Medium)})";
            if (defenderData.IsMoving) defenseBreakdown += " + 2 (moving)";
            if (defenderData.IsProne) defenseBreakdown += " + 2 (prone)";
            if (defenderData.IsCrouching) defenseBreakdown += " + 2 (crouching)";
            if (defenderData.Cover != CoverType.None) defenseBreakdown += $" + {RangeModifiers.GetCoverModifier(defenderData.Cover)} ({defenderData.Cover} cover)";
            if (defenderData.LightTV != 0) defenseBreakdown += $" {LightText(defenderData.LightTV)}";
            defenseBreakdown += $" = TV {tv}";
        }

        int shots = RangedFire.RoundsAtTarget(fireMode, attackerData.BurstSize);
        if (fireMode == FireMode.Burst)
            defenseBreakdown += $"; burst: round 1 at TV +{RangedFire.TVModifier(fireMode)}, +1 more for each round after";
        else if (fireMode == FireMode.Suppression)
            defenseBreakdown += $"; suppression: TV +{RangedFire.TVModifier(fireMode)}";

        // A shield can block any hit location, ranged attacks included
        if (defenderData.DefenseType == DefenseType.ShieldBlock)
        {
            shieldBlock = RollShieldBlock(defenderData, diceRoller);
            defenseBreakdown += $"; {shieldBlock.Breakdown}";
        }

        if (defenderData.IsDefenseless)
        {
            // A dead defender doesn't block; the TV stands, but every round hits (RV at least 0)
            shieldBlock = null;
            defenseBreakdown += "; dead: no defense, the attack hits";
        }
        defenseBreakdown += AtResolutionText(attackerData.MapChangesToDefense);

        // Each round: its TV, RV and, when it hits, its own location and damage
        var shotResults = new List<RangedShotResult>();
        var damageByType = new List<DamageResolutionResult>();
        var shotLines = new List<string>();
        var damageSummaries = new List<string>();
        for (int shot = 1; shot <= shots; shot++)
        {
            int shotTV = tv + RangedFire.TVModifier(fireMode, shot);
            int rawRV = av - shotTV;
            int rv = defenderData.IsDefenseless ? Math.Max(0, rawRV) : rawRV;
            if (rv < 0)
            {
                shotResults.Add(new RangedShotResult { ShotNumber = shot, TV = shotTV, RV = rv, HitLocation = HitLocation.Torso });
                shotLines.Add($"Round {shot}: TV {shotTV}, RV {rv}: miss");
                continue;
            }

            // Called shot: RV >= 2 hits the intended location, RV 0-1 a random one
            var location = attackerData.IsCalledShot && attackerData.CalledShotLocation.HasValue && rv >= 2
                ? attackerData.CalledShotLocation.Value
                : hitLocationCalculator.DetermineHitLocation();
            int sv = RangedFire.SuccessValue(rv);
            // A ranged critical is judged on the round's RV
            var damage = ResolveDamage(attackerData, defenderData, sv, location, shieldBlock, diceRoller,
                critical: Combat.Effects.AttackEffectContext.IsCritical(rv));

            shotResults.Add(new RangedShotResult
            {
                ShotNumber = shot,
                TV = shotTV,
                RV = rv,
                SuccessValue = sv,
                HitLocation = location,
                FATDamage = damage.Fatigue,
                VITDamage = damage.Vitality,
                WoundCount = damage.Wounds,
                FullyAbsorbed = damage.FullyAbsorbed
            });
            damageByType.AddRange(damage.ByType);
            string rvText = rawRV == rv ? $"RV {rv}" : $"RV {rawRV}, raised to {rv} (dead)";
            shotLines.Add($"Round {shot}: TV {shotTV}, {rvText}, SV {rv} / 2 = {sv} to {location}");
            damageSummaries.Add(shots > 1 ? $"Round {shot} ({location}): {damage.Summary}" : damage.Summary);
        }

        var hits = shotResults.Where(s => s.IsHit).ToList();
        bool isHit = hits.Count > 0;
        var first = shotResults[0];
        var hitLocation = isHit ? hits[0].HitLocation : HitLocation.Torso;
        int fatigue = hits.Sum(h => h.FATDamage);
        int vitality = hits.Sum(h => h.VITDamage);
        int wounds = hits.Sum(h => h.WoundCount);

        string attackBreakdown = $"Attack: {attackerData.SkillAS} (skill) + {attackerData.WeaponAVModifier} (weapon)";
        if (attackerData.AimBonus > 0) attackBreakdown += $" + {attackerData.AimBonus} (aim)";
        if (attackerData.IsMoving) attackBreakdown += " - 2 (moving)";
        if (attackerData.IsCalledShot) attackBreakdown += " - 2 (called shot)";
        attackBreakdown += MultipleActionText(attackerData.MultipleActionPenalty);
        if (attackerData.APBoost + attackerData.FATBoost > 0)
            attackBreakdown += $" + {attackerData.APBoost + attackerData.FATBoost} (boost)";
        attackBreakdown += $" + {attackRoll} (roll) = AV {av}";
        attackBreakdown += AtResolutionText(attackerData.MapChangesToAttack);

        string weaponName = attackerData.WeaponName ?? "weapon";
        string attackerNarrative = !isHit
            ? GenerateMissNarrative()
            : shots > 1
                ? $"{hits.Count} of {shots} rounds hit with your {weaponName}."
                : GenerateHitNarrative(first.SuccessValue, hitLocation, weaponName);

        string defenderDetails = $"{attackBreakdown}\n{defenseBreakdown}\n{string.Join("\n", shotLines)}";
        string damageSummary = string.Join("\n", damageSummaries);
        if (isHit)
            defenderDetails += $"\n{damageSummary}";
        if (shots > 1 && isHit)
            defenderDetails += $"\nTotal: {fatigue} FAT, {vitality} VIT" + (wounds > 0 ? $", {wounds} wound(s)" : "");

        int ammoConsumed = RangedFire.AmmoUsed(fireMode, attackerData.BurstSize, attackerData.SuppressiveRounds);
        int ammoRemaining = Math.Max(0, attackerData.CurrentLoadedAmmo - ammoConsumed);

        return new TargetingResolutionData
        {
            AttackerAV = av,
            DefenderTV = first.TV,
            DiceRoll = attackRoll,
            // A hit's SV is RV / 2; a miss keeps its (negative) RV, the margin it missed by
            SuccessValue = isHit ? hits[0].SuccessValue : first.RV,
            IsHit = isHit,
            HitLocation = hitLocation,
            DamageClass = attackerData.WeaponDamageClass,
            FATDamage = fatigue,
            VITDamage = vitality,
            WoundCount = wounds,
            Shots = shotResults,
            ShieldBlockRV = shieldBlock?.RV,
            ShieldBlockSucceeded = shieldBlock?.Succeeded ?? false,
            DamageByType = damageByType,
            FullyAbsorbed = isHit && hits.All(h => h.FullyAbsorbed),
            DamageSummary = isHit ? damageSummary : null,
            AttackerNarrative = attackerNarrative,
            DefenderDetails = defenderDetails,
            AttackBreakdown = attackBreakdown,
            DefenseBreakdown = defenseBreakdown,
            WeaponItemId = attackerData.WeaponItemId,
            AmmoConsumed = ammoConsumed,
            AmmoRemaining = ammoRemaining
        };
    }

    // A ranged attack that wasn't fired: a miss that uses no ammo
    private static TargetingResolutionData NotEnoughAmmo(TargetingAttackerData attackerData)
    {
        string text = $"{attackerData.WeaponName ?? "The weapon"} has {attackerData.CurrentLoadedAmmo} round(s) loaded; " +
                      $"this attack needs {attackerData.RoundsNeeded}. Not fired.";
        return new TargetingResolutionData
        {
            IsHit = false,
            SuccessValue = -1,
            HitLocation = HitLocation.Torso,
            DamageClass = attackerData.WeaponDamageClass,
            AttackerNarrative = text,
            DefenderDetails = text,
            AttackBreakdown = text,
            DefenseBreakdown = string.Empty,
            WeaponItemId = attackerData.WeaponItemId,
            AmmoConsumed = 0,
            AmmoRemaining = attackerData.CurrentLoadedAmmo
        };
    }

    private sealed record ShieldBlockRoll(int Roll, int RV, string Breakdown)
    {
        public bool Succeeded => RV >= 0;
    }

    /// <summary>
    /// Shield AS + 4dF+ + boosts vs TV 8 (COMBAT_SYSTEM.md "Active Defense: Shield Block").
    /// </summary>
    private static ShieldBlockRoll RollShieldBlock(TargetingDefenderData defenderData, IDiceRoller diceRoller)
    {
        int boost = defenderData.APBoost + defenderData.FATBoost;
        var check = CombatChecks.ShieldBlock(defenderData.ShieldAS + boost + defenderData.MultipleActionPenalty, diceRoller);
        int roll = check.Roll;
        int total = check.Total;
        int rv = check.RV;
        string boostText = (boost > 0 ? $" + {boost} (boost)" : "") + MultipleActionText(defenderData.MultipleActionPenalty);
        string outcome = defenderData.Shield == null
            ? "no shield equipped"
            : rv >= 0 ? "blocked" : "failed";
        return new ShieldBlockRoll(roll, rv,
            $"Shield Block: {defenderData.ShieldAS} + {roll} (roll){boostText} = {total} vs TV {ShieldBlockTV} ({outcome})");
    }

    /// <summary>The breakdown text for a multiple-action penalty, or "" when there is none.</summary>
    // "SV = AV - TV = n", with the clamp spelled out when a dead defender's SV was raised to 0
    private static string SvText(int av, int tv, int rawSV, int sv) =>
        rawSV == sv ? $"SV = {av} - {tv} = {sv}" : $"SV = {av} - {tv} = {rawSV}, raised to {sv} (dead: the attack hits)";

    private static string MultipleActionText(int penalty) =>
        penalty == 0 ? "" : $" - {-penalty} (multiple action)";

    private sealed class DamageOutcome
    {
        public static readonly DamageOutcome None = new() { FullyAbsorbed = true, Summary = string.Empty };

        public int Fatigue { get; init; }
        public int Vitality { get; init; }
        public int Wounds { get; init; }
        public bool FullyAbsorbed { get; init; }
        public List<DamageResolutionResult> ByType { get; init; } = [];
        public string Summary { get; init; } = string.Empty;
    }

    /// <summary>
    /// Runs a hit through shield, armor and the damage dice. When the weapon's damage class
    /// differs from the defender's, the penetrating SV is scaled to the defender's class
    /// before the roll, so FAT, VIT and wounds come from the scaled SV.
    /// </summary>
    private static DamageOutcome ResolveDamage(
        TargetingAttackerData attackerData,
        TargetingDefenderData defenderData,
        int sv,
        HitLocation hitLocation,
        ShieldBlockRoll? shieldBlock,
        IDiceRoller diceRoller,
        bool critical)
    {
        int attackClass = attackerData.WeaponDamageClass;
        bool shieldAbsorbs = shieldBlock is { Succeeded: true } && defenderData.Shield != null;

        var result = new MultiDamageResolver(diceRoller).Resolve(new MultiDamageRequest
        {
            BaseSV = sv,
            WeaponDamage = attackerData.GetDamageProfile(),
            BonusDamage = Combat.Effects.AttackEffectService.BonusDamageFor(attackerData, critical),
            DamageClass = Math.Max(1, attackClass),
            TargetDamageClass = Math.Max(1, defenderData.DamageClass),
            HitLocation = hitLocation,
            DefenderArmorAS = defenderData.ArmorAS,
            ShieldBlockSucceeded = shieldAbsorbs,
            ShieldBlockRV = shieldAbsorbs ? shieldBlock!.RV : null,
            Shield = shieldAbsorbs ? defenderData.Shield : null,
            ArmorPieces = defenderData.Armor
        });

        // The class difference already scaled each type's SV before its damage roll
        int fatigue = result.TotalFatigueDamage;
        int vitality = result.TotalVitalityDamage;
        int wounds = result.TotalWounds;

        string summary = result.Summary;
        if (result.PerTypeResults.Count <= 1)
            summary += $"\nDamage: {fatigue} FAT, {vitality} VIT" + (wounds > 0 ? $", {wounds} wound(s)" : "");

        return new DamageOutcome
        {
            Fatigue = fatigue,
            Vitality = vitality,
            Wounds = wounds,
            FullyAbsorbed = result.FullyAbsorbed,
            ByType = result.PerTypeResults,
            Summary = summary
        };
    }

    public static TargetingResolutionData ResolveMedicalAction(
        TargetingAttackerData attackerData,
        IDiceRoller diceRoller)
    {
        // Medical actions resolve against a fixed TV (typically 8)
        const int medicalTV = GameRules.StandardTV;

        int avBase = attackerData.SkillAS + attackerData.MultipleActionPenalty;
        avBase += attackerData.APBoost + attackerData.FATBoost;

        int roll = diceRoller.Roll4dFPlus();
        int av = avBase + roll;
        // As MedicalResolver: the skill's SV bonus (greater expertise) adds to the SV
        int sv = av - medicalTV + attackerData.MedicalSvBonus;
        bool isSuccess = sv >= 0;

        string attackBreakdown = $"Medical: {attackerData.SkillAS} (skill){MultipleActionText(attackerData.MultipleActionPenalty)}";
        if (attackerData.APBoost + attackerData.FATBoost > 0)
            attackBreakdown += $" + {attackerData.APBoost + attackerData.FATBoost} (boost)";
        attackBreakdown += $" + {roll} (roll) = {av} vs TV {medicalTV}";
        if (attackerData.MedicalSvBonus != 0)
            attackBreakdown += $", SV bonus {attackerData.MedicalSvBonus:+#;-#}";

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
