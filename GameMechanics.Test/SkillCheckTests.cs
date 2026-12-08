using System;
using System.Linq;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Skill and attribute checks (CombatService.UseSkill / CheckAttribute), shared by the Play page's
/// Use Skill and Action and an NPC agent's use_skill.
/// </summary>
[TestClass]
public class SkillCheckTests : TestBase
{
    private readonly DeterministicDiceRoller _dice = new();

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddGameMechanics();
    }

    private (CombatService service, CharacterEdit character) Setup()
    {
        var provider = InitServices();
        var c = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        c.ActionPoints.Available = 6;
        c.Fatigue.Value = 10;
        return (provider.GetRequiredService<CombatService>(), c);
    }

    private static ActionCost OneAPOneFat => ActionCost.For(ActionCostType.OneAPOneFat);

    private static SkillCheckContext Skill(int pre = 0, int post = 0) =>
        new("Lockpicking", "DEX", 10, SkillId: "lockpicking", PreUseConcentrationRounds: pre, PostUseConcentrationRounds: post,
            PostUseInterruptionPenaltyRounds: post > 0 ? 2 : 0);

    private void Concentrate(CharacterEdit c)
    {
        var effect = Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Concentrating: Other", null, (int?)null,
            ConcentrationBehavior.CreateSustainedConcentrationState("Other"));
        c.Effects.AddEffect(effect);
    }

    [TestMethod]
    [DataRow(-2, 8, false, DisplayName = "AS 10 - 2 = 8 vs TV 9: SV -1")]
    [DataRow(0, 10, true, DisplayName = "AS 10 + 0 = 10 vs TV 9: SV +1")]
    public void UseSkill_Roll_SvIsTotalMinusTv(int roll, int total, bool succeeded)
    {
        var (service, c) = Setup();
        _dice.Queue4dFPlusResults(roll);

        var outcome = service.UseSkill(c, Skill(), 9, OneAPOneFat);

        Assert.AreEqual(total, outcome.Roll!.Value.Total);
        Assert.AreEqual(total - 9, outcome.SuccessValue);
        Assert.AreEqual(succeeded, outcome.Succeeded);
        Assert.AreEqual(5, c.ActionPoints.Available);
        Assert.AreEqual(1, c.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    public void UseSkill_PreUseConcentration_StartsItInsteadOfRolling()
    {
        var (service, c) = Setup();

        var outcome = service.UseSkill(c, Skill(pre: 3), 8, OneAPOneFat);

        Assert.IsNull(outcome.Roll);
        Assert.IsTrue(outcome.StartedPreUseConcentration);
        Assert.AreEqual(3, outcome.ConcentrationRounds);
        Assert.IsTrue(ConcentrationBehavior.IsConcentrating(c));
        Assert.AreEqual(5, c.ActionPoints.Available, "Starting is the action");
        StringAssert.Contains(outcome.Describe("Ada"), "begins concentrating to use Lockpicking");
    }

    [TestMethod]
    public void SkillCheckRefusal_AlreadyConcentratingBeforeThatSkill_Refused()
    {
        var (service, c) = Setup();
        service.UseSkill(c, Skill(pre: 3), 8, OneAPOneFat);

        StringAssert.Contains(CombatService.SkillCheckRefusal(c, Skill(pre: 3), OneAPOneFat), "already concentrating");
        Assert.ThrowsExactly<InvalidOperationException>(() => service.UseSkill(c, Skill(pre: 3), 8, OneAPOneFat));
    }

    [TestMethod]
    [DataRow(0, true, DisplayName = "Success starts post-use concentration")]
    [DataRow(-5, false, DisplayName = "Failure doesn't")]
    public void UseSkill_PostUseConcentration_StartsOnlyOnSuccess(int roll, bool concentrating)
    {
        var (service, c) = Setup();
        _dice.Queue4dFPlusResults(roll);

        var outcome = service.UseSkill(c, Skill(post: 2), 8, OneAPOneFat);

        Assert.AreEqual(concentrating, ConcentrationBehavior.IsConcentrating(c));
        Assert.AreEqual(concentrating ? 2 : 0, outcome.ConcentrationRounds);
    }

    [TestMethod]
    public void UseSkill_PostUseConcentrationBrokenByAnAction_PenaltyDebuffOnTheCharacterFromNow()
    {
        var (service, c) = Setup();
        c.CurrentGameTimeSeconds = 100_000;
        _dice.Queue4dFPlusResults(0, 0);
        service.UseSkill(c, Skill(post: 2), 8, OneAPOneFat);
        Assert.IsTrue(ConcentrationBehavior.IsConcentrating(c));

        // The next action ends the post-use concentration, outside the time system
        service.UseSkill(c, Skill(), 8, OneAPOneFat);

        var debuff = c.Effects.Single(e => e.EffectType == EffectType.Debuff);
        Assert.AreEqual("Lockpicking Concentration Broken", debuff.Name);
        Assert.AreEqual(100_000 + 2 * GameRules.SecondsPerRound, debuff.ExpiresAtEpochSeconds,
            "the skill's 2 penalty rounds, from the character's time");
        Assert.AreEqual(-1, DebuffState.Deserialize(debuff.BehaviorState).GlobalPenalty);
    }

    [TestMethod]
    public void UseSkill_PostUseConcentrationWithNoPenaltyRoundsBroken_NoDebuff()
    {
        var (service, c) = Setup();
        _dice.Queue4dFPlusResults(0, 0);
        var noPenalty = Skill(post: 2) with { PostUseInterruptionPenaltyRounds = 0 };
        service.UseSkill(c, noPenalty, 8, OneAPOneFat);
        Assert.IsTrue(ConcentrationBehavior.IsConcentrating(c));

        service.UseSkill(c, Skill(), 8, OneAPOneFat);

        Assert.IsFalse(ConcentrationBehavior.IsConcentrating(c));
        Assert.IsFalse(c.Effects.Any(e => e.EffectType == EffectType.Debuff), "0 penalty rounds: no penalty");
    }

    [TestMethod]
    public void UseSkill_WhileConcentrating_EndsIt()
    {
        var (service, c) = Setup();
        Concentrate(c);

        var outcome = service.UseSkill(c, Skill(), 8, OneAPOneFat);

        Assert.IsFalse(ConcentrationBehavior.IsConcentrating(c));
        StringAssert.Contains(outcome.ConcentrationNote, "concentration broke");
    }

    [TestMethod]
    public void SkillCheckRefusal_CantPay_Refused()
    {
        var (_, c) = Setup();
        c.ActionPoints.Available = 0;

        StringAssert.Contains(CombatService.SkillCheckRefusal(c, Skill(), OneAPOneFat), "AP and FAT");
    }

    [TestMethod]
    public void CheckAttribute_WithBoost_RollsTheAttributesAs()
    {
        var (service, c) = Setup();
        _dice.Queue4dFPlusResults(1);

        var outcome = service.CheckAttribute(c, "DEX", 8, OneAPOneFat, boost: 1);

        Assert.AreEqual(ActionAbilityScore.ForAttribute(c, "DEX") + 1, outcome.Roll!.Value.AbilityScore);
        Assert.AreEqual(outcome.Roll!.Value.AbilityScore + 1 - 8, outcome.SuccessValue);
    }

    [TestMethod]
    public void CheckAttribute_CantPay_ThrowsAndKeepsConcentration()
    {
        var (service, c) = Setup();
        Concentrate(c);
        c.ActionPoints.Available = 0;

        Assert.ThrowsExactly<InvalidOperationException>(() => service.CheckAttribute(c, "DEX", 8, OneAPOneFat));

        Assert.IsTrue(ConcentrationBehavior.IsConcentrating(c));
    }

    [TestMethod]
    public void Find_OwnSkillByName_HasItsAs()
    {
        var (_, c) = Setup();
        var dodge = c.Skills.First(s => s.Name == "Dodge");

        var found = SkillCheckContext.Find(c, "dodge");

        Assert.IsNotNull(found);
        Assert.AreEqual(dodge.AbilityScore, found.AbilityScore);
        Assert.IsNull(SkillCheckContext.Find(c, "Basket weaving"));
    }
}
