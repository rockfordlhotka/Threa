using System;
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
/// Concentration under attack on the live combat path (CONCENTRATION_SYSTEM.md "Concentration
/// Checks"): an active defense breaks it; a passive defense makes a Focus check against the
/// attacker's AV, hit or miss, at -1 per 2 damage dealt; incapacitation breaks it; an attack
/// breaks the attacker's.
/// </summary>
[TestClass]
public class ConcentrationUnderAttackTests : TestBase
{
    private readonly DeterministicDiceRoller _dice = new();

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddGameMechanics();
    }

    private (CombatService service, CharacterEdit character) Setup(bool concentrating = true)
    {
        var provider = InitServices();
        var c = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        c.Fatigue.Value = 10;
        c.Vitality.Value = 10;
        if (concentrating)
        {
            var effect = provider.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
                EffectType.Concentration, "Concentrating: Test", null, (int?)null,
                ConcentrationBehavior.CreateSustainedConcentrationState("Test Spell"));
            c.Effects.AddEffect(effect);
        }
        return (provider.GetRequiredService<CombatService>(), c);
    }

    private static int FocusAS(CharacterEdit c) =>
        c.Skills.First(s => s.Name.Equals("Focus", StringComparison.OrdinalIgnoreCase)).AbilityScore;

    private static TargetingInteraction Exchange(DefenseType defense, TargetingResolutionData resolution) => new()
    {
        AttackerId = 1,
        DefenderId = 2,
        AttackerData = new TargetingAttackerData { ActionType = TargetingActionType.MeleeAttack },
        DefenderData = new TargetingDefenderData { DefenseType = defense },
        State = TargetingState.Resolved,
        Resolution = resolution
    };

    [TestMethod]
    [DataRow(DefenseType.Dodge)]
    [DataRow(DefenseType.Parry)]
    [DataRow(DefenseType.ShieldBlock)]
    public async Task ApplyHitAsync_ActiveDefenseWhileConcentrating_BreaksIt(DefenseType defense)
    {
        var (service, c) = Setup();

        var outcome = await service.ApplyHitAsync(c, Exchange(defense, new TargetingResolutionData { IsHit = false, AttackerAV = 12 }));

        Assert.IsFalse(ConcentrationBehavior.IsConcentrating(c));
        StringAssert.Contains(outcome.ConcentrationNote, "active defense");
    }

    /// <summary>A miss still tests concentration: Focus AS + roll vs the attacker's AV.</summary>
    [TestMethod]
    [DataRow(0, true, DisplayName = "Focus AS + 0 vs AV = Focus AS: holds")]
    [DataRow(-1, false, DisplayName = "Focus AS - 1 vs AV = Focus AS: breaks")]
    public async Task ApplyHitAsync_PassiveDefenseMiss_ChecksAgainstTheAttackersAV(int roll, bool holds)
    {
        var (service, c) = Setup();
        int av = FocusAS(c);
        _dice.Queue4dFPlusResults(roll);

        var outcome = await service.ApplyHitAsync(c, Exchange(DefenseType.Passive, new TargetingResolutionData { IsHit = false, AttackerAV = av }));

        Assert.AreEqual(holds, ConcentrationBehavior.IsConcentrating(c));
        Assert.IsNotNull(outcome.ConcentrationNote);
        Assert.IsFalse(outcome.Applied, "A miss applies no damage");
    }

    /// <summary>A hit's damage is a penalty: -1 per 2 points (here 4 FAT + 1 VIT = 5: -2).</summary>
    [TestMethod]
    public async Task ApplyHitAsync_PassiveDefenseHit_DamagePenaltyApplies()
    {
        var (service, c) = Setup();
        int av = FocusAS(c) - 1; // holds without the penalty, breaks with -2
        _dice.Queue4dFPlusResults(0);

        var outcome = await service.ApplyHitAsync(c, Exchange(DefenseType.Passive,
            new TargetingResolutionData { IsHit = true, AttackerAV = av, FATDamage = 4, VITDamage = 1 }));

        Assert.IsFalse(ConcentrationBehavior.IsConcentrating(c));
        StringAssert.Contains(outcome.ConcentrationNote, "(-2 for damage)");
    }

    [TestMethod]
    public async Task ApplyHitAsync_DamageWillDepleteFat_BreaksEvenWhenTheCheckHeld()
    {
        var (service, c) = Setup();
        _dice.Queue4dFPlusResults(10); // the check holds easily

        var outcome = await service.ApplyHitAsync(c, Exchange(DefenseType.Passive,
            new TargetingResolutionData { IsHit = true, AttackerAV = 0, FATDamage = 10 }));

        Assert.IsFalse(ConcentrationBehavior.IsConcentrating(c));
        StringAssert.Contains(outcome.ConcentrationNote, "incapacitates");
    }

    [TestMethod]
    public async Task ApplyHitAsync_NotConcentrating_NoNote()
    {
        var (service, c) = Setup(concentrating: false);

        var outcome = await service.ApplyHitAsync(c, Exchange(DefenseType.Dodge, new TargetingResolutionData { IsHit = false, AttackerAV = 12 }));

        Assert.IsNull(outcome.ConcentrationNote);
    }

    [TestMethod]
    public void ApplyAttackerAftermath_AttackerConcentrating_BreaksIt()
    {
        var (service, c) = Setup();

        var outcome = service.ApplyAttackerAftermath(c, Exchange(DefenseType.Passive, new TargetingResolutionData { IsHit = true }));

        Assert.IsFalse(ConcentrationBehavior.IsConcentrating(c));
        StringAssert.Contains(outcome.ConcentrationNote, "attacking is an action");
    }

    /// <summary>Being treated isn't an attack: the patient makes no concentration check.</summary>
    [TestMethod]
    public async Task ApplyHitAsync_MedicalTreatment_NoCheckOnThePatient()
    {
        var (service, c) = Setup();
        _dice.Queue4dFPlusResults(-10); // would fail any check
        var treatment = Exchange(DefenseType.Passive, new TargetingResolutionData { IsHit = true, AttackerAV = 30 });
        treatment.AttackerData = new TargetingAttackerData { ActionType = TargetingActionType.Medical };

        var outcome = await service.ApplyHitAsync(c, treatment);

        Assert.IsTrue(ConcentrationBehavior.IsConcentrating(c));
        Assert.IsNull(outcome.ConcentrationNote);
    }

    [TestMethod]
    public void ApplyAttackerAftermath_MedicConcentrating_BreaksItAsAnAction()
    {
        var (service, c) = Setup();
        var treatment = Exchange(DefenseType.Passive, new TargetingResolutionData { IsHit = true });
        treatment.AttackerData = new TargetingAttackerData { ActionType = TargetingActionType.Medical };

        var outcome = service.ApplyAttackerAftermath(c, treatment);

        // The old concentration broke; the successful treatment is the medic's concentration now
        StringAssert.Contains(outcome.ConcentrationNote, "treating someone");
        Assert.AreEqual("MedicalHealing", c.GetConcentrationType());
    }
    [TestMethod]
    public void BreakConcentrationIfIncapacitated_PoolsHold_KeepsIt()
    {
        var (_, c) = Setup();
        c.Fatigue.PendingDamage = 3;

        Assert.IsNull(CombatService.BreakConcentrationIfIncapacitated(c));
        Assert.IsTrue(ConcentrationBehavior.IsConcentrating(c));
    }
}
