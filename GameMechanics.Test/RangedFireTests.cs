using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// The ranged rule both ranged paths share (<see cref="RangedFire"/>): a hitting round deals
/// SV = RV / 2, plus the weapon's base SV and the ammo's modifier; burst puts round 1 at TV +1
/// and each later round at +1 more; suppression is at TV +3.
/// </summary>
[TestClass]
public class RangedFireTests : TestBase
{
    // Unarmored, no range chosen: base TV 8
    private static TargetingAttackerData Shooter(int skillAS, FireMode fireMode = FireMode.Single, int weaponSV = 0, int ammo = 0) => new()
    {
        ActionType = TargetingActionType.RangedAttack,
        SkillAS = skillAS,
        WeaponSVModifier = weaponSV,
        AmmoDamageModifier = ammo,
        WeaponDamageClass = 1,
        FireMode = fireMode,
        BurstSize = 3,
        SuppressiveRounds = 10,
        CurrentLoadedAmmo = 30
    };

    [TestMethod]
    [DataRow(-1, 0)]
    [DataRow(0, 0)]
    [DataRow(1, 0)]
    [DataRow(4, 2)]
    [DataRow(5, 2)]
    [DataRow(9, 4)]
    public void SuccessValue_Rv_IsHalfRoundedDown(int rv, int expected)
    {
        Assert.AreEqual(expected, RangedFire.SuccessValue(rv));
    }

    [TestMethod]
    [DataRow(FireMode.Single, 1, 0)]
    [DataRow(FireMode.Burst, 1, 1)]
    [DataRow(FireMode.Burst, 3, 3)]
    [DataRow(FireMode.Suppression, 1, 3)]
    public void TVModifier_FireModeAndRound_MatchesRule(FireMode mode, int shot, int expected)
    {
        Assert.AreEqual(expected, RangedFire.TVModifier(mode, shot));
    }

    [TestMethod]
    [DataRow(FireMode.Single, false, 0)]
    [DataRow(FireMode.Burst, false, 1)]
    [DataRow(FireMode.Suppression, false, 3)]
    [DataRow(FireMode.Burst, true, 0, DisplayName = "AOE with Burst chosen: one round at the area, no modifier")]
    [DataRow(FireMode.Suppression, true, 0, DisplayName = "AOE with Suppression chosen: no modifier")]
    public void AttackTVModifier_FireModeAndAoe_MatchesRule(FireMode mode, bool aoe, int expected)
    {
        Assert.AreEqual(expected, RangedFire.AttackTVModifier(mode, aoe));
    }

    /// <summary>
    /// The TV the Play page's ranged screen shows before the roll (<see cref="FirearmAttackRequest.CalculateTV"/>)
    /// is the TV the shot is rolled against: Medium range 8, crouching +2, half cover +1, dodge +1,
    /// then the fire mode's modifier, none for an AOE weapon.
    /// </summary>
    [TestMethod]
    [DataRow(FireMode.Single, false, 12)]
    [DataRow(FireMode.Burst, false, 13)]
    [DataRow(FireMode.Suppression, false, 15)]
    [DataRow(FireMode.Burst, true, 12)]
    [DataRow(FireMode.Suppression, true, 12)]
    public void CalculateTV_FireModeAndAoe_IsTheTvTheResolverRollsAgainst(FireMode mode, bool aoe, int expectedTV)
    {
        var request = new FirearmAttackRequest
        {
            AttackerSkillAS = 10,
            Range = RangeCategory.Medium,
            TargetIsCrouching = true,
            TargetCover = CoverType.Half,
            TVAdjustment = 1,
            FireMode = mode,
            BurstSize = 3,
            SuppressiveRounds = 10,
            CurrentLoadedAmmo = 30,
            IsAOEAttack = aoe,
            EffectiveBlastRadius = 5
        };

        var result = new FirearmAttackResolver(new DeterministicDiceRoller().Queue4dFPlusResults(0)).Resolve(request);

        Assert.AreEqual(expectedTV, request.CalculateTV());
        Assert.AreEqual(expectedTV, result.TV);
    }

    [TestMethod]
    [DataRow(true, true, false, FireMode.Burst, FireMode.Burst, DisplayName = "Supported: kept")]
    [DataRow(true, false, false, FireMode.Burst, FireMode.Single, DisplayName = "Single-only weapon: Burst becomes Single")]
    [DataRow(false, true, true, FireMode.Single, FireMode.Burst, DisplayName = "No single: the first it supports")]
    [DataRow(false, false, true, FireMode.Burst, FireMode.Suppression, DisplayName = "Suppression only")]
    [DataRow(false, false, false, FireMode.Burst, FireMode.Single, DisplayName = "No mode set: Single")]
    public void FireModeOrDefault_WeaponModes_PreferredIfSupportedElseFirst(
        bool single, bool burst, bool suppression, FireMode preferred, FireMode expected)
    {
        var weapon = new RangedWeaponInfo { SupportsSingle = single, SupportsBurst = burst, SupportsSuppression = suppression };

        Assert.AreEqual(expected, weapon.FireModeOrDefault(preferred));
    }

    [TestMethod]
    public void ResolveRangedAttack_SingleShot_SvIsHalfTheRvPlusWeaponAndAmmo()
    {
        // AV 13 vs TV 8: RV 5 -> SV 2; +1 weapon +2 ammo = SV 5 into damage
        var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0);

        var result = TargetingResolver.ResolveRangedAttack(Shooter(13, weaponSV: 1, ammo: 2), new TargetingDefenderData(), dice);

        Assert.IsTrue(result.IsHit);
        Assert.AreEqual(2, result.SuccessValue);
        Assert.AreEqual(5, result.DamageByType.Single().IncomingSV);
        Assert.AreEqual(1, result.Shots.Count);
        Assert.AreEqual(5, result.Shots[0].RV);
        Assert.AreEqual(1, result.AmmoConsumed);
    }

    [TestMethod]
    public void ResolveRangedAttack_Miss_SuccessValueIsTheNegativeRv()
    {
        var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0);

        var result = TargetingResolver.ResolveRangedAttack(Shooter(6), new TargetingDefenderData(), dice);

        Assert.IsFalse(result.IsHit);
        Assert.AreEqual(-2, result.SuccessValue);
        Assert.AreEqual(0, result.FATDamage);
    }

    /// <summary>
    /// AV 10 vs base TV 8: round 1 at TV 9 (RV 1), round 2 at TV 10 (RV 0), round 3 at TV 11
    /// (RV -1, miss). Each hitting round has its own location and damage; the totals add up.
    /// </summary>
    [TestMethod]
    public void ResolveRangedAttack_Burst_EachRoundAtRisingTvWithItsOwnLocationAndDamage()
    {
        // Round 1: location 13 (left arm), 1d6/3 = 6 -> 2; round 2: location 21 (right leg), 3 -> 1
        var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0).QueueDiceRolls(13, 6, 21, 3);

        var result = TargetingResolver.ResolveRangedAttack(Shooter(10, FireMode.Burst), new TargetingDefenderData(), dice);

        Assert.IsTrue(result.IsHit);
        CollectionAssert.AreEqual(new[] { 9, 10, 11 }, result.Shots.Select(s => s.TV).ToArray());
        CollectionAssert.AreEqual(new[] { 1, 0, -1 }, result.Shots.Select(s => s.RV).ToArray());
        CollectionAssert.AreEqual(new[] { true, true, false }, result.Shots.Select(s => s.IsHit).ToArray());
        Assert.AreEqual(HitLocation.LeftArm, result.Shots[0].HitLocation);
        Assert.AreEqual(HitLocation.RightLeg, result.Shots[1].HitLocation);
        Assert.AreEqual(HitLocation.LeftArm, result.HitLocation, "The first hitting round's location");
        Assert.AreEqual(result.Shots.Sum(s => s.FATDamage), result.FATDamage);
        Assert.AreEqual(3, result.FATDamage);
        Assert.AreEqual(2, result.DamageByType.Count, "One damage resolution per hitting round");
        Assert.AreEqual(3, result.AmmoConsumed);
        Assert.AreEqual(27, result.AmmoRemaining);
    }

    [TestMethod]
    public void ResolveRangedAttack_BurstFirstRoundMisses_AllMiss()
    {
        // AV 8 vs round 1 TV 9
        var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0);

        var result = TargetingResolver.ResolveRangedAttack(Shooter(8, FireMode.Burst), new TargetingDefenderData(), dice);

        Assert.IsFalse(result.IsHit);
        Assert.IsTrue(result.Shots.All(s => !s.IsHit));
        Assert.AreEqual(-1, result.SuccessValue);
        Assert.AreEqual(3, result.AmmoConsumed, "A burst uses its rounds whether or not they hit");
    }

    [TestMethod]
    public void ResolveRangedAttack_BurstAtDefenselessTarget_EveryRoundHits()
    {
        var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0);

        var result = TargetingResolver.ResolveRangedAttack(Shooter(4, FireMode.Burst),
            new TargetingDefenderData { IsDefenseless = true }, dice);

        Assert.AreEqual(3, result.Shots.Count(s => s.IsHit));
    }

    [TestMethod]
    [DataRow(11, true, DisplayName = "AV 11 vs TV 11 hits")]
    [DataRow(10, false, DisplayName = "AV 10 vs TV 11 misses")]
    public void ResolveRangedAttack_Suppression_IsOneRoundAtTvPlusThree(int skillAS, bool expectHit)
    {
        var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0);

        var result = TargetingResolver.ResolveRangedAttack(Shooter(skillAS, FireMode.Suppression), new TargetingDefenderData(), dice);

        Assert.AreEqual(expectHit, result.IsHit);
        Assert.AreEqual(11, result.DefenderTV);
        Assert.AreEqual(1, result.Shots.Count);
        Assert.AreEqual(10, result.AmmoConsumed);
    }

    /// <summary>
    /// The targeted exchange and the Play page's ranged attack give each round the same SV
    /// (before armor): weapon base SV + RV / 2 + ammo modifier.
    /// </summary>
    [TestMethod]
    [DataRow(FireMode.Single, 13)]
    [DataRow(FireMode.Single, 9)]
    [DataRow(FireMode.Burst, 12)]
    [DataRow(FireMode.Suppression, 15)]
    public void ResolveRangedAttack_SameAttackAsFirearmResolver_SameSvPerRound(FireMode mode, int skillAS)
    {
        var targeted = TargetingResolver.ResolveRangedAttack(Shooter(skillAS, mode, weaponSV: 1, ammo: 2),
            new TargetingDefenderData(), new DeterministicDiceRoller().Queue4dFPlusResults(0));
        var local = new FirearmAttackResolver(new DeterministicDiceRoller().Queue4dFPlusResults(0)).Resolve(new FirearmAttackRequest
        {
            AttackerSkillAS = skillAS,
            Range = RangeCategory.Medium,
            FireMode = mode,
            BurstSize = 3,
            SuppressiveRounds = 10,
            BaseSVModifier = 1,
            AmmoDamageModifier = 2,
            CurrentLoadedAmmo = 30
        });

        var targetedSVs = targeted.DamageByType.Select(d => d.IncomingSV).ToArray();
        var localSVs = mode == FireMode.Suppression
            ? (local.OutputSV is int s ? new[] { s } : [])
            : local.Hits.Where(h => h.Hit).Select(h => h.SV).ToArray();
        CollectionAssert.AreEqual(localSVs, targetedSVs);
        Assert.AreEqual(local.AmmoConsumed, targeted.AmmoConsumed);
    }

    /// <summary>
    /// A burst's wounds are taken at each round's own location.
    /// </summary>
    [TestMethod]
    public async Task ApplyHitAsync_BurstRoundsAtTwoLocations_WoundsAtEach()
    {
        var provider = InitServices();
        var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        var combat = provider.GetRequiredService<CombatService>();
        var resolution = new TargetingResolutionData
        {
            IsHit = true,
            HitLocation = HitLocation.LeftArm,
            FATDamage = 4,
            VITDamage = 2,
            WoundCount = 2,
            Shots =
            [
                new RangedShotResult { ShotNumber = 1, RV = 3, HitLocation = HitLocation.LeftArm, FATDamage = 2, VITDamage = 1, WoundCount = 1 },
                new RangedShotResult { ShotNumber = 2, RV = 2, HitLocation = HitLocation.RightLeg, FATDamage = 2, VITDamage = 1, WoundCount = 1 },
                new RangedShotResult { ShotNumber = 3, RV = -1 }
            ]
        };

        await combat.ApplyHitAsync(character, new TargetingInteraction
        {
            AttackerId = 1,
            DefenderId = 2,
            AttackerData = new TargetingAttackerData { ActionType = TargetingActionType.RangedAttack },
            State = TargetingState.Resolved,
            Resolution = resolution
        });

        Assert.AreEqual(4, character.Fatigue.PendingDamage);
        Assert.AreEqual(2, character.Vitality.PendingDamage);
        foreach (var location in new[] { HitLocation.LeftArm, HitLocation.RightLeg })
        {
            var wound = character.Effects.Single(e => e.EffectType == EffectType.Wound && e.Location == location.ToString());
            Assert.AreEqual(1, WoundState.Deserialize(wound.BehaviorState).SeriousWounds, location.ToString());
        }
    }

    [TestMethod]
    [DataRow(FireMode.Single, 1, true)]
    [DataRow(FireMode.Single, 0, false)]
    [DataRow(FireMode.Burst, 3, true)]
    [DataRow(FireMode.Burst, 2, false)]
    [DataRow(FireMode.Suppression, 9, false)]
    public void HasEnoughAmmo_LoadedVsRoundsNeeded(FireMode mode, int loaded, bool expected)
    {
        var data = new TargetingAttackerData
        {
            ActionType = TargetingActionType.RangedAttack,
            FireMode = mode,
            BurstSize = 3,
            SuppressiveRounds = 10,
            CurrentLoadedAmmo = loaded
        };

        Assert.AreEqual(expected, data.HasEnoughAmmo);
    }

    [TestMethod]
    public void HasEnoughAmmo_MeleeAttack_AlwaysTrue()
    {
        Assert.IsTrue(new TargetingAttackerData { ActionType = TargetingActionType.MeleeAttack }.HasEnoughAmmo);
    }

    [TestMethod]
    [DataRow(FireMode.Burst, 0, 1)]
    [DataRow(FireMode.Suppression, 0, 1)]
    public void AmmoUsed_SizeZero_UsesOneRound(FireMode mode, int size, int expected)
    {
        Assert.AreEqual(expected, RangedFire.AmmoUsed(mode, size, size));
        if (mode == FireMode.Burst)
            Assert.AreEqual(expected, RangedFire.RoundsAtTarget(mode, size));
    }

    /// <summary>
    /// A burst with fewer rounds loaded than it fires isn't fired: no hit, no ammo used (the
    /// Play page's ranged attack refuses the same shot).
    /// </summary>
    [TestMethod]
    public void ResolveRangedAttack_BurstWithTooFewRoundsLoaded_NotFired()
    {
        var shooter = Shooter(20, FireMode.Burst);
        shooter = new TargetingAttackerData
        {
            ActionType = shooter.ActionType, SkillAS = shooter.SkillAS, WeaponDamageClass = 1,
            FireMode = FireMode.Burst, BurstSize = 3, CurrentLoadedAmmo = 1
        };

        var result = TargetingResolver.ResolveRangedAttack(shooter, new TargetingDefenderData(), new DeterministicDiceRoller());

        Assert.IsFalse(result.IsHit);
        Assert.AreEqual(0, result.FATDamage);
        Assert.AreEqual(0, result.AmmoConsumed);
        Assert.AreEqual(1, result.AmmoRemaining);
        StringAssert.Contains(result.AttackerNarrative, "Not fired");
    }

    [TestMethod]
    public void DescribeWounds_BurstAtTwoLocations_ListsEach()
    {
        var resolution = new TargetingResolutionData
        {
            IsHit = true,
            HitLocation = HitLocation.LeftArm,
            WoundCount = 3,
            Shots =
            [
                new RangedShotResult { ShotNumber = 1, RV = 3, HitLocation = HitLocation.LeftArm, WoundCount = 2 },
                new RangedShotResult { ShotNumber = 2, RV = 2, HitLocation = HitLocation.RightLeg, WoundCount = 1 },
                new RangedShotResult { ShotNumber = 3, RV = -1 }
            ]
        };

        Assert.AreEqual("2 wound(s) to LeftArm, 1 wound(s) to RightLeg", resolution.DescribeWounds());
        Assert.AreEqual("LeftArm, RightLeg", resolution.HitLocationsText);
    }

    [TestMethod]
    public void DescribeWounds_MeleeHit_OneLocation()
    {
        var resolution = new TargetingResolutionData { IsHit = true, HitLocation = HitLocation.Head, WoundCount = 1 };

        Assert.AreEqual("1 wound(s) to Head", resolution.DescribeWounds());
        Assert.AreEqual("Head", resolution.HitLocationsText);
    }

    /// <summary>
    /// Weapon effects apply for each round of a burst that hits, and a ranged critical is
    /// judged on the round's RV (the roll's margin), not the halved SV.
    /// </summary>
    [TestMethod]
    [DataRow(ItemEffectTrigger.OnAttackWith, 2, DisplayName = "On-hit effect: once per hitting round")]
    [DataRow(ItemEffectTrigger.OnCritical, 1, DisplayName = "On-critical effect: only the round with RV 8+")]
    public async Task ApplyHitAsync_BurstWithWeaponEffect_AppliesPerHittingRound(ItemEffectTrigger trigger, int expectedApplications)
    {
        var provider = InitServices();
        var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        var combat = provider.GetRequiredService<CombatService>();
        var template = await provider.GetRequiredService<Threa.Dal.IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Shock rifle",
            ItemType = ItemType.Weapon,
            Effects =
            [
                new ItemEffectDefinition
                {
                    Name = "Shocked",
                    EffectType = EffectType.Debuff,
                    Trigger = trigger,
                    DurationRounds = 2,
                    IsActive = true
                }
            ]
        });
        var resolution = new TargetingResolutionData
        {
            IsHit = true,
            SuccessValue = 4,
            HitLocation = HitLocation.LeftArm,
            FATDamage = 4,
            Shots =
            [
                // RV 9: SV 4, a critical by its RV (the halved SV 4 isn't)
                new RangedShotResult { ShotNumber = 1, RV = 9, SuccessValue = 4, HitLocation = HitLocation.LeftArm, FATDamage = 2 },
                new RangedShotResult { ShotNumber = 2, RV = 2, SuccessValue = 1, HitLocation = HitLocation.RightLeg, FATDamage = 2 },
                new RangedShotResult { ShotNumber = 3, RV = -1 }
            ]
        };

        var outcome = await combat.ApplyHitAsync(character, new TargetingInteraction
        {
            AttackerId = 1,
            DefenderId = 2,
            AttackerData = new TargetingAttackerData { ActionType = TargetingActionType.RangedAttack, WeaponTemplateId = template.Id },
            State = TargetingState.Resolved,
            Resolution = resolution
        });

        Assert.IsNull(outcome.Warning, outcome.Warning);
        Assert.AreEqual(expectedApplications, outcome.EffectsApplied.Count(e => e == "Shocked"));
    }
    protected override void ConfigureAdditionalServices(IServiceCollection services)
        => services.AddGameMechanics();
}
