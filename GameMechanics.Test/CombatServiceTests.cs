using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

[TestClass]
public class CombatServiceTests : TestBase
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
        var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.ActionPoints.Available = 6;
        character.Fatigue.Value = 10;
        return (provider.GetRequiredService<CombatService>(), character);
    }

    private static TargetingInteraction Resolved(TargetingResolutionData resolution, TargetingAttackerData? attacker = null) => new()
    {
        AttackerId = 1,
        DefenderId = 2,
        AttackerData = attacker ?? new TargetingAttackerData(),
        State = TargetingState.Resolved,
        Resolution = resolution
    };

    #region Costs

    [TestMethod]
    [DataRow(ActionCostType.OneAPOneFat, 0, 0, 1, 1)]
    [DataRow(ActionCostType.TwoAP, 0, 0, 2, 0)]
    [DataRow(ActionCostType.OneAPOneFat, 2, 1, 3, 2)]
    public void PayAttackCost_CostTypeAndBoosts_ChargesApAndFat(
        ActionCostType costType, int apBoost, int fatBoost, int expectedAP, int expectedFAT)
    {
        var (service, c) = Setup();

        service.PayAttackCost(c, new TargetingAttackerData { ActionCostType = costType, APBoost = apBoost, FATBoost = fatBoost });

        Assert.AreEqual(6 - expectedAP, c.ActionPoints.Available);
        Assert.AreEqual(10 - expectedFAT, c.Fatigue.Value);
        Assert.AreEqual(1, c.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    public void RefundAttackCost_AfterPay_RestoresApFatAndActionCount()
    {
        var (service, c) = Setup();
        var data = new TargetingAttackerData { ActionCostType = ActionCostType.OneAPOneFat, APBoost = 1, FATBoost = 1 };

        service.PayAttackCost(c, data);
        service.RefundAttackCost(c, data);

        Assert.AreEqual(6, c.ActionPoints.Available);
        Assert.AreEqual(10, c.Fatigue.Value);
        Assert.AreEqual(0, c.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    [DataRow(DefenseType.Passive, false, false, DisplayName = "Passive defense is free")]
    [DataRow(DefenseType.Parry, true, false, DisplayName = "Parry in parry mode is free")]
    [DataRow(DefenseType.Parry, false, true, DisplayName = "Parry outside parry mode costs")]
    [DataRow(DefenseType.Dodge, false, true, DisplayName = "Dodge costs")]
    [DataRow(DefenseType.ShieldBlock, false, true, DisplayName = "Shield block costs")]
    public void PayDefenseCost_DefenseType_ChargesOnlyActiveDefense(DefenseType type, bool inParryMode, bool expectCharged)
    {
        var (service, c) = Setup();
        if (inParryMode)
            GameMechanics.Effects.Behaviors.CombatStanceBehavior.EnterParryMode(c,
                Services!.GetRequiredService<IChildDataPortal<EffectRecord>>(), "Swords");

        bool charged = service.PayDefenseCost(c, new TargetingDefenderData
        {
            DefenseType = type,
            IsInParryMode = inParryMode,
            DefenseCostType = ActionCostType.OneAPOneFat
        });

        Assert.AreEqual(expectCharged, charged);
        Assert.AreEqual(expectCharged ? 5 : 6, c.ActionPoints.Available);
        Assert.AreEqual(expectCharged ? 9 : 10, c.Fatigue.Value);
    }

    #endregion

    #region Medical treatment

    // A First-Aid definition (medical, 2 rounds of treatment unless given), learned by the character
    private async Task<SkillEdit> LearnFirstAidAsync(CharacterEdit c, int rounds = 2)
    {
        await Services!.GetRequiredService<ISkillDal>().SaveSkillAsync(new Skill
        {
            Id = "first-aid", Name = "First-Aid", Category = SkillCategory.Medical, PrimaryAttribute = "INT",
            RequiresPostUseConcentration = rounds > 0, PostUseConcentrationRounds = rounds
        });
        return await c.Skills.AddSkillAsync("First-Aid", Services!.GetRequiredService<IDataPortal<Reference.SkillList>>(),
            Services!.GetRequiredService<IChildDataPortal<SkillEdit>>());
    }

    [TestMethod]
    public async Task Treat_SelfSuccess_ChargesAndStartsTheHealingConcentration()
    {
        var (service, c) = Setup();
        var firstAid = await LearnFirstAidAsync(c);
        _dice.Queue4dFPlusResults(20);

        var outcome = service.Treat(c, firstAid, c.Id, c.Name, ActionCost.For(ActionCostType.OneAPOneFat));

        Assert.IsTrue(outcome.Check.Success);
        Assert.IsTrue(outcome.StartedConcentration);
        Assert.IsTrue(outcome.Check.HealingAmount > 0);
        var effect = c.GetConcentrationEffect();
        Assert.IsNotNull(effect);
        Assert.AreEqual("MedicalHealing", ConcentrationState.FromJson(effect.BehaviorState)?.ConcentrationType);
        Assert.AreEqual(5, c.ActionPoints.Available, "Treatment is an action: 1 AP + 1 FAT");
        Assert.AreEqual(9, c.Fatigue.Value);
    }

    [TestMethod]
    public async Task Treat_SkillWithNoTreatmentRounds_TreatsForOneRound()
    {
        var (service, c) = Setup();
        var firstAid = await LearnFirstAidAsync(c, rounds: 0); // as the live medical skills are
        _dice.Queue4dFPlusResults(20);

        var outcome = service.Treat(c, firstAid, c.Id, c.Name, ActionCost.For(ActionCostType.OneAPOneFat));

        Assert.AreEqual(1, outcome.Check.ConcentrationRounds);
        Assert.AreEqual(1, ConcentrationState.FromJson(c.GetConcentrationEffect()!.BehaviorState)?.TotalRequired,
            "A 0-round concentration never completes, so the healing would never come");
    }

    // Rocky 2026-12-03: treating another character at the table heals them when the treatment completes
    [TestMethod]
    public async Task Treat_PatientAtTheTable_StartsTheTreatmentOfThatPatient()
    {
        var (service, c) = Setup();
        var firstAid = await LearnFirstAidAsync(c);
        _dice.Queue4dFPlusResults(20);

        var outcome = service.Treat(c, firstAid, 999, "Guard", ActionCost.For(ActionCostType.OneAPOneFat));

        Assert.IsTrue(outcome.StartedConcentration);
        var effect = c.GetConcentrationEffect();
        Assert.AreEqual("Treating: Guard", effect?.Name);
        var payload = MedicalHealingPayload.FromJson(ConcentrationState.FromJson(effect!.BehaviorState)!.DeferredActionPayload);
        Assert.AreEqual(999, payload?.TargetCharacterId, "The patient is healed, not the healer");
        Assert.AreEqual(c.Id, payload?.HealerCharacterId);
        StringAssert.Contains(outcome.Message, "treatment of Guard");
    }

    [TestMethod]
    public async Task Treat_PatientNotAtTheTable_ReportsTheHealingForTheGm()
    {
        var (service, c) = Setup();
        var firstAid = await LearnFirstAidAsync(c);
        _dice.Queue4dFPlusResults(20);

        var outcome = service.Treat(c, firstAid, null, "a traveller", ActionCost.For(ActionCostType.OneAPOneFat));

        Assert.IsTrue(outcome.Check.Success);
        Assert.IsFalse(outcome.StartedConcentration);
        Assert.IsNull(c.GetConcentrationEffect());
        StringAssert.Contains(outcome.Message, "GM: apply it to a traveller after 2 rounds");
    }

    // Rocky 2026-12-03: the targeted Medical Action treats the patient as Medical does
    [TestMethod]
    public void ApplyAttackerAftermath_SuccessfulMedicalAction_StartsTheTreatment()
    {
        var (service, c) = Setup();

        var outcome = service.ApplyAttackerAftermath(c, new TargetingInteraction
        {
            AttackerId = c.Id,
            DefenderId = 7,
            DefenderName = "Guard",
            AttackerData = new TargetingAttackerData { ActionType = TargetingActionType.Medical, SkillName = "First aid", TreatmentRounds = 10 },
            State = TargetingState.Resolved,
            Resolution = new TargetingResolutionData { IsHit = true, SuccessValue = 2 }
        });

        StringAssert.Contains(outcome.TreatmentNote, "begins First aid treatment of Guard");
        Assert.IsTrue(outcome.Changed);
        var state = ConcentrationState.FromJson(c.GetConcentrationEffect()!.BehaviorState)!;
        Assert.AreEqual(10, state.TotalRequired);
        Assert.AreEqual(7, MedicalHealingPayload.FromJson(state.DeferredActionPayload)?.TargetCharacterId);
    }

    [TestMethod]
    public void ApplyAttackerAftermath_FailedMedicalAction_StartsNothing()
    {
        var (service, c) = Setup();

        var outcome = service.ApplyAttackerAftermath(c, new TargetingInteraction
        {
            AttackerId = c.Id,
            DefenderId = 7,
            DefenderName = "Guard",
            AttackerData = new TargetingAttackerData { ActionType = TargetingActionType.Medical, SkillName = "First aid", TreatmentRounds = 10 },
            State = TargetingState.Resolved,
            Resolution = new TargetingResolutionData { IsHit = false, SuccessValue = -1 }
        });

        Assert.IsNull(outcome.TreatmentNote);
        Assert.IsNull(c.GetConcentrationEffect());
    }

    [TestMethod]
    public void ResolveMedicalAction_SkillSvBonus_AddsToTheSv()
    {
        var dice = DeterministicDiceRoller.WithFixed4dFPlus(0);

        var resolution = TargetingResolver.ResolveMedicalAction(
            new TargetingAttackerData { ActionType = TargetingActionType.Medical, SkillName = "Medical (doctor)", SkillAS = 7, MedicalSvBonus = 2 },
            dice);

        Assert.AreEqual(1, resolution.SuccessValue, "AS 7 + 0 vs TV 8 = -1, +2 SV bonus");
        Assert.IsTrue(resolution.IsHit);
    }

    [TestMethod]
    public async Task For_MedicalSkill_StartsNoPostUseConcentrationOnAPlainCheck()
    {
        var (_, c) = Setup();
        var firstAid = await LearnFirstAidAsync(c);

        var context = SkillCheckContext.For(firstAid);

        Assert.AreEqual(0, context.PostUseConcentrationRounds, "A medical skill's post-use rounds are its treatment time");
    }

    [TestMethod]
    public async Task Treat_Failure_StartsNothing()
    {
        var (service, c) = Setup();
        var firstAid = await LearnFirstAidAsync(c);
        _dice.Queue4dFPlusResults(-20);

        var outcome = service.Treat(c, firstAid, c.Id, c.Name, ActionCost.For(ActionCostType.OneAPOneFat));

        Assert.IsFalse(outcome.Check.Success);
        Assert.AreEqual(0, outcome.Check.HealingAmount);
        Assert.IsFalse(outcome.StartedConcentration);
        Assert.IsNull(c.GetConcentrationEffect());
        Assert.AreEqual(5, c.ActionPoints.Available, "A failed treatment is still paid");
    }

    [TestMethod]
    public async Task Treat_WhileConcentrating_EndsTheConcentration()
    {
        var (service, c) = Setup();
        var firstAid = await LearnFirstAidAsync(c);
        c.Effects.AddEffect(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Concentrating: Spell", null, (int?)null,
            GameMechanics.Effects.Behaviors.ConcentrationBehavior.CreatePreUseSkillState("spell", "Spell", 3)));
        _dice.Queue4dFPlusResults(20);

        var outcome = service.Treat(c, firstAid, 999, "Guard", ActionCost.For(ActionCostType.OneAPOneFat));

        // The old concentration broke; the treatment is the healer's concentration now
        Assert.IsNotNull(outcome.ConcentrationNote);
        Assert.AreEqual("MedicalHealing", c.GetConcentrationType());
    }

    [TestMethod]
    [DataRow(false, 6, "isn't a medical skill", DisplayName = "Not a medical skill")]
    [DataRow(true, 0, "AP and FAT", DisplayName = "Can't pay")]
    public async Task TreatmentRefusal_CannotTreat_SaysWhy(bool medical, int ap, string reason)
    {
        var (service, c) = Setup();
        var firstAid = await LearnFirstAidAsync(c);
        var skill = medical ? firstAid : c.Skills.First(s => !s.IsMedicalSkill);
        c.ActionPoints.Available = ap;

        var refusal = CombatService.TreatmentRefusal(c, skill, ActionCost.For(ActionCostType.OneAPOneFat));

        Assert.IsNotNull(refusal);
        StringAssert.Contains(refusal, reason);
        Assert.ThrowsExactly<InvalidOperationException>(
            () => service.Treat(c, skill, c.Id, c.Name, ActionCost.For(ActionCostType.OneAPOneFat)));
    }

    #endregion

    #region Rest

    // New characters roll their attributes, so FAT's base value is 7 to 23: 5 always has FAT to recover
    private const int TiredFat = 5;

    [TestMethod]
    public void Rest_InParryMode_StartsAFullRoundActionHoldsTheRoundAndEndsParryMode()
    {
        var (service, c) = Setup();
        c.Fatigue.Value = TiredFat;
        GameMechanics.Effects.Behaviors.CombatStanceBehavior.EnterParryMode(c,
            Services!.GetRequiredService<IChildDataPortal<EffectRecord>>(), "Swords");

        service.Rest(c, 2);

        Assert.AreEqual(0, c.Fatigue.PendingHealing, "The recovery comes at the end of the round, when the rest completes");
        Assert.AreEqual(FullRoundActionKind.Rest, FullRoundActions.Current(c)?.Payload.Kind);
        Assert.AreEqual(0, c.ActionPoints.Available);
        Assert.AreEqual(4, c.ActionPoints.Locked);
        Assert.IsFalse(GameMechanics.Effects.Behaviors.CombatStanceBehavior.IsInParryMode(c));
    }

    [TestMethod]
    public void Rest_EndOfRound_RecoversTheFatThatRound()
    {
        var (service, c) = Setup();
        c.Fatigue.Value = TiredFat;
        c.Vitality.Value = 4; // no per-round FAT recovery at VIT 4 (a minute's mark isn't crossed)

        service.Rest(c, 2);
        c.EndOfRound(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>(), _dice);

        // Rested 2 AP: 2 FAT into the pending pool this round, which applies half a round, starting now
        Assert.AreEqual(TiredFat + 2, c.Fatigue.Value + c.Fatigue.PendingHealing);
        Assert.IsTrue(c.Fatigue.Value > TiredFat, "some of it applied the same round");
        Assert.IsNull(c.GetConcentrationEffect());
    }

    [TestMethod]
    [DataRow("passedOut", 1, "passed out", DisplayName = "Passed out")]
    [DataRow("dead", 1, "dead", DisplayName = "Dead")]
    [DataRow("fullFat", 1, "already at maximum", DisplayName = "FAT already full")]
    [DataRow("acted", 1, "already acted", DisplayName = "Already acted this round")]
    [DataRow("", 0, "Rest with 1 to 6 AP", DisplayName = "No AP")]
    [DataRow("", 7, "Rest with 1 to 6 AP", DisplayName = "More AP than it has")]
    public void RestRefusal_CannotRest_SaysWhy(string condition, int ap, string reason)
    {
        var (service, c) = Setup();
        c.Fatigue.Value = TiredFat;
        switch (condition)
        {
            case "passedOut": c.IsPassedOut = true; break;
            case "dead": c.DiedAtGameTime = 1; break;
            case "fullFat": c.Fatigue.Value = c.Fatigue.BaseValue; break;
            case "acted": c.ActionPoints.PayAction(ActionCost.For(ActionCostType.OneAPOneFat)); break;
        }

        var refusal = CombatService.RestRefusal(c, ap);

        Assert.IsNotNull(refusal);
        StringAssert.Contains(refusal, reason);
        Assert.ThrowsExactly<InvalidOperationException>(() => service.Rest(c, ap));
    }

    [TestMethod]
    public void RestRefusal_ZeroFat_MayRest()
    {
        var (_, c) = Setup();
        c.Fatigue.Value = 0;

        Assert.IsNull(CombatService.RestRefusal(c, 1), "Resting recovers FAT, so a character at 0 FAT may rest");
    }

    #endregion

    #region Sprint

    [TestMethod]
    public void Sprint_Action_PaysCountsAndEndsParryMode()
    {
        var (service, c) = Setup();
        var fat = c.Fatigue.Value;
        GameMechanics.Effects.Behaviors.CombatStanceBehavior.EnterParryMode(c,
            Services!.GetRequiredService<IChildDataPortal<EffectRecord>>(), "Swords");

        var outcome = service.Sprint(c, SprintKind.Sprint, ActionCost.For(ActionCostType.OneAPOneFat));

        Assert.AreEqual(9, outcome.Meters);
        Assert.AreEqual(5, c.ActionPoints.Available);
        Assert.AreEqual(fat - 1, c.Fatigue.Value);
        Assert.AreEqual(1, c.ActionPoints.ActionsTakenThisRound);
        Assert.AreEqual(0, c.ActionPoints.Locked, "a sprint leaves the round's other AP to act with");
        Assert.IsFalse(GameMechanics.Effects.Behaviors.CombatStanceBehavior.IsInParryMode(c));
    }

    [TestMethod]
    public void Sprint_FullRound_HoldsTheRestOfTheRound()
    {
        var (service, c) = Setup();

        var outcome = service.Sprint(c, SprintKind.FullRound, ActionCost.For(ActionCostType.TwoAP));

        Assert.AreEqual(25, outcome.Meters);
        Assert.AreEqual(0, c.ActionPoints.Available);
        Assert.AreEqual(4, c.ActionPoints.Locked);
        Assert.IsFalse(c.ActionPoints.CanPay(ActionCost.For(ActionCostType.OneAPOneFat)), "nothing else this round");
        StringAssert.Contains(outcome.Describe(c.Name), "no other action");

        c.ActionPoints.EndOfRound();
        Assert.IsTrue(c.ActionPoints.Available >= 4, "the held AP comes back at the end of the round");
    }

    [TestMethod]
    [DataRow("passedOut", SprintKind.Sprint, "can't sprint", DisplayName = "Passed out")]
    [DataRow("noAp", SprintKind.Sprint, "doesn't have the AP", DisplayName = "No AP")]
    [DataRow("acted", SprintKind.FullRound, "takes the whole round", DisplayName = "Full round after acting")]
    public void SprintRefusal_CannotSprint_SaysWhy(string condition, SprintKind kind, string reason)
    {
        var (service, c) = Setup();
        switch (condition)
        {
            case "passedOut": c.IsPassedOut = true; break;
            case "noAp": c.ActionPoints.Available = 0; break;
            case "acted": c.ActionPoints.PayAction(ActionCost.For(ActionCostType.OneAPOneFat)); break;
        }
        var cost = ActionCost.For(ActionCostType.OneAPOneFat);

        var refusal = CombatService.SprintRefusal(c, kind, cost);

        Assert.IsNotNull(refusal);
        StringAssert.Contains(refusal, reason);
        Assert.ThrowsExactly<InvalidOperationException>(() => service.Sprint(c, kind, cost));
    }

    [TestMethod]
    public void Sprint_WhileConcentrating_EndsTheConcentration()
    {
        var (service, c) = Setup();
        c.Effects.AddEffect(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Concentrating: Spell", null, (int?)null,
            GameMechanics.Effects.Behaviors.ConcentrationBehavior.CreatePreUseSkillState("spell", "Spell", 3)));

        var outcome = service.Sprint(c, SprintKind.Sprint, ActionCost.For(ActionCostType.OneAPOneFat));

        Assert.IsNotNull(outcome.ConcentrationNote);
        Assert.IsFalse(GameMechanics.Effects.Behaviors.ConcentrationBehavior.IsConcentrating(c));
    }

    [TestMethod]
    [DataRow("passedOut", "can't sprint")]
    [DataRow("noAp", "doesn't have the AP")]
    [DataRow("", "Sprint: up to 9 m")]
    public void SprintTitle_SaysWhyOrWhat(string condition, string expected)
    {
        var (_, c) = Setup();
        switch (condition)
        {
            case "passedOut": c.IsPassedOut = true; break;
            case "noAp": c.ActionPoints.Available = 0; break;
        }

        StringAssert.Contains(CombatService.SprintTitle(c), expected);
    }

    [TestMethod]
    public void SprintRefusal_ActionAfterActing_Allowed()
    {
        var (_, c) = Setup();
        c.ActionPoints.PayAction(ActionCost.For(ActionCostType.OneAPOneFat));

        Assert.IsNull(CombatService.SprintRefusal(c, SprintKind.Sprint, ActionCost.For(ActionCostType.OneAPOneFat)));
    }

    #endregion

    #region Defender equipment

    [TestMethod]
    public async Task AttachDefenderEquipmentAsync_UnlearnedArmorAndShield_UseLevelZero()
    {
        var (service, c) = Setup();
        var skillDal = Services!.GetRequiredService<ISkillDal>();
        await skillDal.SaveSkillAsync(new Skill { Id = "armor", Name = CombatService.ArmorSkillName, PrimaryAttribute = "END" });
        await skillDal.SaveSkillAsync(new Skill { Id = "shield", Name = CombatService.ShieldSkillName, PrimaryAttribute = "STR" });
        var data = new TargetingDefenderData();

        await service.AttachDefenderEquipmentAsync(c, data);

        // GAME_RULES_SPECIFICATION.md "Untrained Skills": AS = attribute + 0 - 5
        Assert.AreEqual(SkillEdit.GetAttributeBase(c, "END") - 5, data.ArmorAS);
        Assert.AreEqual(SkillEdit.GetAttributeBase(c, "STR") - 5, data.ShieldAS);
    }

    #endregion

    #region Applying a hit

    [TestMethod]
    public async Task ApplyHitAsync_Hit_AddsToPendingPoolsNotCurrentValues()
    {
        var (service, c) = Setup();
        int vit = c.Vitality.Value;

        var outcome = await service.ApplyHitAsync(c, Resolved(new TargetingResolutionData
        {
            IsHit = true,
            FATDamage = 4,
            VITDamage = 2
        }));

        Assert.IsTrue(outcome.Applied);
        Assert.AreEqual(4, c.Fatigue.PendingDamage);
        Assert.AreEqual(2, c.Vitality.PendingDamage);
        Assert.AreEqual(10, c.Fatigue.Value, "Damage is applied over time from the pending pools");
        Assert.AreEqual(vit, c.Vitality.Value);
    }

    [TestMethod]
    public async Task ApplyHitAsync_Miss_ChangesNothing()
    {
        var (service, c) = Setup();

        var outcome = await service.ApplyHitAsync(c, Resolved(new TargetingResolutionData { IsHit = false, FATDamage = 4 }));

        Assert.IsFalse(outcome.Applied);
        Assert.AreEqual(0, c.Fatigue.PendingDamage);
    }

    /// <summary>
    /// Pending damage goes through Fatigue.EndOfRound, so the FAT 0 rule applies:
    /// dropping to 0 spills the excess plus 2 into VIT.
    /// </summary>
    [TestMethod]
    public async Task ApplyHitAsync_DamageExceedsFat_EndOfRoundAppliesFatZeroRule()
    {
        var (service, c) = Setup();
        c.Vitality.Value = 4; // no natural FAT recovery
        c.Fatigue.Value = 1;

        await service.ApplyHitAsync(c, Resolved(new TargetingResolutionData { IsHit = true, FATDamage = 3 }));
        c.Fatigue.EndOfRound();

        Assert.AreEqual(0, c.Fatigue.Value);
        Assert.AreEqual(2 + 2, c.Vitality.PendingDamage, "2 excess + 2");
    }

    #endregion

    #region Attacker aftermath

    [TestMethod]
    public void ApplyAttackerAftermath_PhysicalityPenalty_AddsDebuff()
    {
        var (service, c) = Setup();
        int before = c.Effects.Count;

        var outcome = service.ApplyAttackerAftermath(c, Resolved(new TargetingResolutionData
        {
            IsHit = true,
            PhysicalityAVPenalty = -2,
            PhysicalityPenaltyRounds = 2,
            PhysicalityDescription = "Overexertion"
        }));

        Assert.AreEqual("Overexertion", outcome.PhysicalityPenaltyDescription);
        Assert.AreEqual(before + 1, c.Effects.Count);
    }

    [TestMethod]
    public void ApplyAttackerAftermath_NoPenalty_AddsNothing()
    {
        var (service, c) = Setup();
        int before = c.Effects.Count;

        var outcome = service.ApplyAttackerAftermath(c, Resolved(new TargetingResolutionData { IsHit = true }));

        Assert.IsNull(outcome.PhysicalityPenaltyDescription);
        Assert.AreEqual(before, c.Effects.Count);
    }

    [TestMethod]
    public async Task ConsumeAmmoAsync_RangedAttack_UpdatesWeaponAndMagazine()
    {
        var provider = InitServices();
        var service = provider.GetRequiredService<CombatService>();
        var itemDal = provider.GetRequiredService<ICharacterItemDal>();

        var magazine = await itemDal.AddItemAsync(new CharacterItem
        {
            ItemTemplateId = 10,
            OwnerCharacterId = 1,
            CustomProperties = AmmoContainerState.MergeIntoCustomProperties(null, new AmmoContainerState { LoadedAmmo = 30 })
        });
        var weapon = await itemDal.AddItemAsync(new CharacterItem
        {
            ItemTemplateId = 10,
            OwnerCharacterId = 1,
            CustomProperties = WeaponAmmoState.MergeIntoCustomProperties(null,
                new WeaponAmmoState { LoadedAmmo = 10, LoadedMagazineId = magazine.Id })
        });

        var interaction = Resolved(
            new TargetingResolutionData { IsHit = true, WeaponItemId = weapon.Id, AmmoRemaining = 7 },
            new TargetingAttackerData { ActionType = TargetingActionType.RangedAttack });

        int consumed = await service.ConsumeAmmoAsync(interaction);
        int again = await service.ConsumeAmmoAsync(interaction);

        Assert.AreEqual(3, consumed);
        Assert.AreEqual(0, again, "Recording the same result twice changes nothing");
        var storedWeapon = await itemDal.GetItemAsync(weapon.Id);
        var storedMagazine = await itemDal.GetItemAsync(magazine.Id);
        Assert.AreEqual(7, WeaponAmmoState.FromJson(storedWeapon!.CustomProperties).LoadedAmmo);
        Assert.AreEqual(27, AmmoContainerState.FromJson(storedMagazine!.CustomProperties).LoadedAmmo);
    }

    [TestMethod]
    public async Task ConsumeAmmoAsync_MeleeAttack_DoesNothing()
    {
        var provider = InitServices();
        var service = provider.GetRequiredService<CombatService>();

        int consumed = await service.ConsumeAmmoAsync(Resolved(
            new TargetingResolutionData { IsHit = true, WeaponItemId = Guid.NewGuid(), AmmoRemaining = 0 },
            new TargetingAttackerData { ActionType = TargetingActionType.MeleeAttack }));

        Assert.AreEqual(0, consumed);
    }

    #endregion

    #region Actions outside a targeted exchange

    [TestMethod]
    public void RollAction_FirstActionOfRound_NoPenaltyPaysThenRolls()
    {
        var (service, c) = Setup();
        _dice.Queue4dFPlusResults(2);

        var roll = service.RollAction(c, skillAS: 10, ActionCost.For(ActionCostType.OneAPOneFat, apBoost: 1), boost: 1);

        Assert.AreEqual(0, roll.MultipleActionPenalty);
        Assert.AreEqual(11, roll.AbilityScore, "skill AS + boost");
        Assert.AreEqual(2, roll.Roll);
        Assert.AreEqual(13, roll.Total);
        Assert.AreEqual(4, c.ActionPoints.Available, "1 AP + 1 AP boost");
        Assert.AreEqual(9, c.Fatigue.Value);
        Assert.AreEqual(1, c.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    public void RollAction_AfterActingThisRound_TakesMinusOne()
    {
        var (service, c) = Setup();
        service.RollAction(c, 10, ActionCost.For(ActionCostType.TwoAP));

        var roll = service.RollAction(c, 10, ActionCost.For(ActionCostType.TwoAP));

        Assert.AreEqual(-1, roll.MultipleActionPenalty);
        Assert.AreEqual(9, roll.AbilityScore);
        Assert.AreEqual(2, c.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    public void RollAction_CannotPay_ThrowsAndChargesNothing()
    {
        var (service, c) = Setup();
        c.ActionPoints.Available = 1;

        Assert.ThrowsExactly<InvalidOperationException>(() => service.RollAction(c, 10, ActionCost.For(ActionCostType.TwoAP)));

        Assert.AreEqual(1, c.ActionPoints.Available);
        Assert.AreEqual(0, c.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    public void PayAction_TwoActions_ReturnsPenaltyReadBeforeCounting()
    {
        var (service, c) = Setup();
        var cost = ActionCost.For(ActionCostType.OneAPOneFat);

        Assert.AreEqual(0, service.PayAction(c, cost));
        Assert.AreEqual(-1, service.PayAction(c, cost));
        Assert.AreEqual(2, c.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    public void RollFreeParry_NoBoost_NoCostAndNoPenalty()
    {
        var (service, c) = Setup();
        service.PayAction(c, ActionCost.For(ActionCostType.OneAPOneFat));
        _dice.Queue4dFPlusResults(-1);

        var roll = service.RollFreeParry(c, 9, new ActionCost(0, 0));

        Assert.AreEqual(9, roll.AbilityScore);
        Assert.AreEqual(8, roll.Total);
        Assert.AreEqual(5, c.ActionPoints.Available);
        Assert.AreEqual(9, c.Fatigue.Value);
        Assert.AreEqual(1, c.ActionPoints.ActionsTakenThisRound);
    }

    /// <summary>
    /// The Play page's shield block (DefendMode, DamageResolution) rolls like a targeted
    /// exchange's: Shield AS + boost + multiple-action penalty vs TV 8.
    /// </summary>
    [TestMethod]
    [DataRow(false, 8, true, DisplayName = "First action: AS 8 + 0 vs 8 blocks")]
    [DataRow(true, 7, false, DisplayName = "After acting: AS 8 - 1 + 0 vs 8 fails")]
    public void ShieldBlock_MultipleActionPenalty_AppliesAsInTargetedExchange(bool actedBefore, int expectedAS, bool expectBlocked)
    {
        var (service, c) = Setup();
        if (actedBefore)
            service.PayAction(c, ActionCost.For(ActionCostType.TwoAP));
        _dice.Queue4dFPlusResults(0);

        var block = service.ShieldBlock(c, shieldAS: 8, ActionCost.For(ActionCostType.OneAPOneFat));

        Assert.AreEqual(expectedAS, block.AbilityScore);
        Assert.AreEqual(expectedAS - CombatChecks.ShieldBlockTV, block.RV);
        Assert.AreEqual(expectBlocked, block.Succeeded);
        Assert.AreEqual(actedBefore ? 2 : 1, c.ActionPoints.ActionsTakenThisRound, "A shield block is an action");
    }

    [TestMethod]
    [DataRow(-5)]
    [DataRow(0)]
    [DataRow(4)]
    public void CheckPhysicality_AnyRoll_ReadsTheRvsChart(int roll)
    {
        var (service, _) = Setup();
        _dice.Queue4dFPlusResults(roll);

        var check = service.CheckPhysicality(10);

        Assert.AreEqual(10 + roll - CombatChecks.PhysicalityTV, check.RV);
        var expected = CombatResultTables.GetPhysicalityBonus(check.RV);
        Assert.AreEqual(expected.SVModifier, check.Bonus.SVModifier);
        Assert.AreEqual(expected.AttackerAVPenalty, check.Bonus.AttackerAVPenalty);
        Assert.AreEqual(expected.PenaltyDurationRounds, check.Bonus.PenaltyDurationRounds);
    }

    [TestMethod]
    public void ApplyPhysicalityPenalty_Penalty_AddsOverexertion()
    {
        var (service, c) = Setup();
        int before = c.Effects.Count;

        Assert.IsTrue(service.ApplyPhysicalityPenalty(c, -2, 2, "Strained"));

        Assert.AreEqual(before + 1, c.Effects.Count);
        Assert.IsTrue(c.Effects.Any(e => e.Name == "Overexertion" && e.Description == "Strained"));
    }

    [TestMethod]
    [DataRow(0, 2)]
    [DataRow(-2, 0)]
    public void ApplyPhysicalityPenalty_NoPenalty_ReturnsFalseAndAddsNothing(int penalty, int rounds)
    {
        var (service, c) = Setup();
        int before = c.Effects.Count;

        Assert.IsFalse(service.ApplyPhysicalityPenalty(c, penalty, rounds, null));

        Assert.AreEqual(before, c.Effects.Count);
    }

    /// <summary>
    /// The Play page's damage resolution applies damage the same way as a targeted hit.
    /// </summary>
    [TestMethod]
    public async Task ApplyDamageAsync_AddsPendingDamageAndWounds()
    {
        var (service, c) = Setup();
        int vit = c.Vitality.Value;

        await service.ApplyDamageAsync(c, fatigueDamage: 3, vitalityDamage: 2, wounds: 2, HitLocation.LeftArm, []);

        Assert.AreEqual(3, c.Fatigue.PendingDamage);
        Assert.AreEqual(2, c.Vitality.PendingDamage);
        Assert.AreEqual(10, c.Fatigue.Value, "Damage is applied over time from the pending pools");
        Assert.AreEqual(vit, c.Vitality.Value);
        var wound = c.Effects.Single(e => e.EffectType == EffectType.Wound && e.Location == HitLocation.LeftArm.ToString());
        Assert.AreEqual(2, GameMechanics.Effects.Behaviors.WoundState.Deserialize(wound.BehaviorState).SeriousWounds, "Both wounds at the hit location");
    }

    [TestMethod]
    public async Task ConsumeAmmoAsync_WeaponOfAnotherCharacter_DoesNothing()
    {
        var provider = InitServices();
        var service = provider.GetRequiredService<CombatService>();
        var itemDal = provider.GetRequiredService<ICharacterItemDal>();
        var weapon = await itemDal.AddItemAsync(new CharacterItem
        {
            ItemTemplateId = 10,
            OwnerCharacterId = 2,
            CustomProperties = WeaponAmmoState.MergeIntoCustomProperties(null, new WeaponAmmoState { LoadedAmmo = 10 })
        });

        int consumed = await service.ConsumeAmmoAsync(attackerId: 1, weapon.Id, ammoRemaining: 7);

        Assert.AreEqual(0, consumed);
        var stored = await itemDal.GetItemAsync(weapon.Id);
        Assert.AreEqual(10, WeaponAmmoState.FromJson(stored!.CustomProperties).LoadedAmmo);
    }

    /// <summary>
    /// The Play page's ranged attack records ammo only for a caller who may change the
    /// character, as any item change through ItemManagementService.
    /// </summary>
    [TestMethod]
    public async Task ConsumeAmmoAsync_ByWeaponId_CallerNotAllowed_DoesNothing()
    {
        var provider = InitServices();
        var service = provider.GetRequiredService<CombatService>();
        var itemDal = provider.GetRequiredService<ICharacterItemDal>();
        var weapon = await itemDal.AddItemAsync(new CharacterItem
        {
            ItemTemplateId = 10,
            OwnerCharacterId = 1,
            CustomProperties = WeaponAmmoState.MergeIntoCustomProperties(null, new WeaponAmmoState { LoadedAmmo = 10 })
        });
        SignOut();

        int consumed = await service.ConsumeAmmoAsync(attackerId: 1, weapon.Id, ammoRemaining: 7);

        Assert.AreEqual(0, consumed);
        var stored = await itemDal.GetItemAsync(weapon.Id);
        Assert.AreEqual(10, WeaponAmmoState.FromJson(stored!.CustomProperties).LoadedAmmo);
    }
    [TestMethod]
    public async Task ConsumeAmmoAsync_ByWeaponId_UpdatesWeapon()
    {
        var provider = InitServices();
        var service = provider.GetRequiredService<CombatService>();
        var itemDal = provider.GetRequiredService<ICharacterItemDal>();
        var weapon = await itemDal.AddItemAsync(new CharacterItem
        {
            ItemTemplateId = 10,
            OwnerCharacterId = 1,
            CustomProperties = WeaponAmmoState.MergeIntoCustomProperties(null, new WeaponAmmoState { LoadedAmmo = 10 })
        });

        int consumed = await service.ConsumeAmmoAsync(attackerId: 1, weapon.Id, ammoRemaining: 9);

        Assert.AreEqual(1, consumed);
        var stored = await itemDal.GetItemAsync(weapon.Id);
        Assert.AreEqual(9, WeaponAmmoState.FromJson(stored!.CustomProperties).LoadedAmmo);
    }

    #endregion
}