using System;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Parry (COMBAT_SYSTEM.md "Active Defense: Parry"): a paid parry is an action; parry mode is
/// entered as an action and makes parries free, but a boost is always paid; parry mode ends when
/// a non-parry action is taken (paid for), and a cancelled one gives it back.
/// </summary>
[TestClass]
public class ParryTests : TestBase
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

    private static ActionCost OneAPOneFat => ActionCost.For(ActionCostType.OneAPOneFat);

    private static TargetingDefenderData Defense(DefenseType type, bool inParryMode, int apBoost = 0, int fatBoost = 0) => new()
    {
        DefenseType = type,
        IsInParryMode = inParryMode,
        DefenseCostType = ActionCostType.OneAPOneFat,
        APBoost = apBoost,
        FATBoost = fatBoost
    };

    #region Entering parry mode

    [TestMethod]
    public void EnterParryMode_CanPay_PaysAsAnActionAndEntersTheMode()
    {
        var (service, c) = Setup();

        service.EnterParryMode(c, "Swords", OneAPOneFat);

        Assert.IsTrue(CombatStanceBehavior.IsInParryMode(c));
        Assert.AreEqual("Swords", CombatStanceBehavior.GetParrySkillName(c));
        Assert.AreEqual(5, c.ActionPoints.Available);
        Assert.AreEqual(9, c.Fatigue.Value);
        Assert.AreEqual(1, c.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    public void EnterParryMode_CannotPay_ThrowsAndStaysOut()
    {
        var (service, c) = Setup();
        c.ActionPoints.Available = 0;

        Assert.ThrowsExactly<InvalidOperationException>(() => service.EnterParryMode(c, "Swords", OneAPOneFat));

        Assert.IsFalse(CombatStanceBehavior.IsInParryMode(c));
    }

    #endregion

    #region Taking an action ends parry mode; cancelling it doesn't

    [TestMethod]
    public void PayAction_InParryMode_EndsIt()
    {
        var (service, c) = Setup();
        service.EnterParryMode(c, "Swords", OneAPOneFat);

        service.PayAction(c, OneAPOneFat);

        Assert.IsFalse(CombatStanceBehavior.IsInParryMode(c));
    }

    [TestMethod]
    public void RollAction_PaidParry_DoesNotEndParryMode()
    {
        var (service, c) = Setup();
        service.EnterParryMode(c, "Swords", OneAPOneFat);

        service.RollAction(c, 10, OneAPOneFat, isParry: true);

        Assert.IsTrue(CombatStanceBehavior.IsInParryMode(c));
    }

    [TestMethod]
    public void PayAttackCost_InParryMode_EndsItAndRefundGivesItBack()
    {
        var (service, c) = Setup();
        service.EnterParryMode(c, "Swords", OneAPOneFat);
        var attack = new TargetingAttackerData { ActionType = TargetingActionType.MeleeAttack, ActionCostType = ActionCostType.OneAPOneFat };

        service.PayAttackCost(c, attack);

        Assert.IsFalse(CombatStanceBehavior.IsInParryMode(c), "Attacking ends parry mode");
        Assert.AreEqual("Swords", attack.ParryModeSkillName);

        service.RefundAttackCost(c, attack);

        Assert.IsTrue(CombatStanceBehavior.IsInParryMode(c), "A cancelled attack doesn't end parry mode");
        Assert.AreEqual("Swords", CombatStanceBehavior.GetParrySkillName(c));
        Assert.AreEqual(5, c.ActionPoints.Available, "Only the parry mode's own cost stays paid");
    }

    [TestMethod]
    public void RefundAttackCost_OtherStanceTakenSince_KeepsIt()
    {
        var (service, c) = Setup();
        var portal = Services!.GetRequiredService<IChildDataPortal<EffectRecord>>();
        service.EnterParryMode(c, "Swords", OneAPOneFat);
        var attack = new TargetingAttackerData { ActionType = TargetingActionType.MeleeAttack };
        service.PayAttackCost(c, attack);
        var focus = portal.CreateChild(EffectType.CombatStance, CombatStanceBehavior.DodgeFocusName, null, null,
            CombatStanceBehavior.CreateDodgeFocusState());
        c.Effects.AddEffect(focus);

        service.RefundAttackCost(c, attack);

        Assert.IsTrue(CombatStanceBehavior.IsInDodgeFocus(c));
        Assert.IsFalse(CombatStanceBehavior.IsInParryMode(c));
    }

    [TestMethod]
    public void RefundAttackCost_NotInParryModeWhenPaid_DoesNotEnterIt()
    {
        var (service, c) = Setup();
        var attack = new TargetingAttackerData { ActionType = TargetingActionType.MeleeAttack };

        service.PayAttackCost(c, attack);
        service.RefundAttackCost(c, attack);

        Assert.IsNull(attack.ParryModeSkillName);
        Assert.IsFalse(CombatStanceBehavior.IsInParryMode(c));
    }

    [TestMethod]
    [DataRow(DefenseType.Dodge)]
    [DataRow(DefenseType.ShieldBlock)]
    public void PayDefenseCost_NonParryDefenseInParryMode_EndsItAndRefundGivesItBack(DefenseType type)
    {
        var (service, c) = Setup();
        service.EnterParryMode(c, "Swords", OneAPOneFat);
        var defense = Defense(type, inParryMode: true);

        Assert.IsTrue(service.PayDefenseCost(c, defense));
        Assert.IsFalse(CombatStanceBehavior.IsInParryMode(c));

        service.RefundDefenseCost(c, defense);
        Assert.IsTrue(CombatStanceBehavior.IsInParryMode(c));
    }

    #endregion

    #region Paid parry and free parry

    /// <summary>
    /// A weapon that names no skill enters parry mode with "" for its skill: a refund still
    /// restores it.
    /// </summary>
    [TestMethod]
    public void RefundAttackCost_ParryModeWithNoSkillName_GivesItBack()
    {
        var (service, c) = Setup();
        service.EnterParryMode(c, "", OneAPOneFat);
        var attack = new TargetingAttackerData { ActionType = TargetingActionType.MeleeAttack };

        service.PayAttackCost(c, attack);
        Assert.AreEqual("", attack.ParryModeSkillName);
        service.RefundAttackCost(c, attack);

        Assert.IsTrue(CombatStanceBehavior.IsInParryMode(c));
    }

    /// <summary>
    /// A free parry chosen while in parry mode, from a copy older than the defender's (parry mode
    /// has ended since): refused, not given away free.
    /// </summary>
    [TestMethod]
    public void PayDefenseCost_FreeParryButNoLongerInParryMode_Refused()
    {
        var (service, c) = Setup();
        var defense = Defense(DefenseType.Parry, inParryMode: true);

        StringAssert.Contains(CombatService.DefenseRefusal(c, defense), "no longer in parry mode");
        Assert.IsFalse(service.CanPayDefenseCost(c, defense));
        Assert.ThrowsExactly<InvalidOperationException>(() => service.PayDefenseCost(c, defense));
        Assert.AreEqual(6, c.ActionPoints.Available);
    }

    [TestMethod]
    public void DefenseRefusal_CanPay_Null()
    {
        var (_, c) = Setup();

        Assert.IsNull(CombatService.DefenseRefusal(c, Defense(DefenseType.Dodge, inParryMode: false)));
        Assert.IsNull(CombatService.DefenseRefusal(c, Defense(DefenseType.Passive, inParryMode: false)));
    }


    [TestMethod]
    public void PayDefenseCost_ParryOutsideParryMode_IsAnAction()
    {
        var (service, c) = Setup();

        Assert.IsTrue(service.PayDefenseCost(c, Defense(DefenseType.Parry, inParryMode: false)));

        Assert.AreEqual(5, c.ActionPoints.Available);
        Assert.AreEqual(9, c.Fatigue.Value);
        Assert.AreEqual(1, c.ActionPoints.ActionsTakenThisRound);
        Assert.IsFalse(CombatStanceBehavior.IsInParryMode(c), "A paid parry doesn't enter parry mode");
    }

    [TestMethod]
    public void PayDefenseCost_FreeParryNoBoost_ChargesNothing()
    {
        var (service, c) = Setup();
        service.EnterParryMode(c, "Swords", OneAPOneFat);

        Assert.IsFalse(service.PayDefenseCost(c, Defense(DefenseType.Parry, inParryMode: true)));

        Assert.AreEqual(5, c.ActionPoints.Available);
        Assert.AreEqual(1, c.ActionPoints.ActionsTakenThisRound);
        Assert.IsTrue(CombatStanceBehavior.IsInParryMode(c));
    }

    /// <summary>
    /// A boost is always paid, even on a free parry: its AP and FAT, not counted as an action.
    /// </summary>
    [TestMethod]
    public void PayDefenseCost_FreeParryWithBoost_ChargesTheBoostOnly()
    {
        var (service, c) = Setup();
        service.EnterParryMode(c, "Swords", OneAPOneFat);
        var defense = Defense(DefenseType.Parry, inParryMode: true, apBoost: 2, fatBoost: 1);

        Assert.AreEqual(new ActionCost(2, 1), CombatService.GetDefenseCost(defense));
        Assert.IsTrue(service.PayDefenseCost(c, defense));

        Assert.AreEqual(3, c.ActionPoints.Available, "6 - 1 (parry mode) - 2 (boost)");
        Assert.AreEqual(8, c.Fatigue.Value, "10 - 1 (parry mode) - 1 (boost)");
        Assert.AreEqual(1, c.ActionPoints.ActionsTakenThisRound, "The boost isn't an action");
        Assert.IsTrue(CombatStanceBehavior.IsInParryMode(c));

        service.RefundDefenseCost(c, defense);
        Assert.AreEqual(5, c.ActionPoints.Available);
        Assert.AreEqual(9, c.Fatigue.Value);
    }

    [TestMethod]
    public void CanPayDefenseCost_FreeParryWithBoostItCantAfford_False()
    {
        var (service, c) = Setup();
        service.EnterParryMode(c, "Swords", OneAPOneFat);
        c.ActionPoints.Available = 1;

        Assert.IsFalse(service.CanPayDefenseCost(c, Defense(DefenseType.Parry, inParryMode: true, apBoost: 2)));
        Assert.IsTrue(service.CanPayDefenseCost(c, Defense(DefenseType.Parry, inParryMode: true)));
    }

    [TestMethod]
    public void RollFreeParry_WithBoost_PaysBoostNoPenaltyNotAnAction()
    {
        var (service, c) = Setup();
        service.EnterParryMode(c, "Swords", OneAPOneFat);
        _dice.Queue4dFPlusResults(0);

        var roll = service.RollFreeParry(c, parryAS: 10, new ActionCost(1, 0), boost: 1);

        Assert.AreEqual(11, roll.AbilityScore, "AS + boost, no multiple-action penalty");
        Assert.AreEqual(0, roll.MultipleActionPenalty);
        Assert.AreEqual(4, c.ActionPoints.Available, "6 - 1 (parry mode) - 1 (boost)");
        Assert.AreEqual(1, c.ActionPoints.ActionsTakenThisRound);
        Assert.IsTrue(CombatStanceBehavior.IsInParryMode(c));
    }

    [TestMethod]
    public void RollFreeParry_CannotAct_Throws()
    {
        var (service, c) = Setup();
        c.Fatigue.Value = 0;

        Assert.ThrowsExactly<InvalidOperationException>(() => service.RollFreeParry(c, 10, new ActionCost(0, 0)));
    }

    /// <summary>
    /// The resolver adds the boost to a free parry's TV, which is why it has to be paid.
    /// </summary>
    [TestMethod]
    public void ResolveMeleeAttack_FreeParryWithBoost_BoostAddsToTv()
    {
        var dice = new DeterministicDiceRoller().Queue4dFPlusResults(0, 0);
        var attacker = new TargetingAttackerData { ActionType = TargetingActionType.MeleeAttack, SkillAS = 10, WeaponDamageClass = 1 };
        var defender = new TargetingDefenderData { DefenseType = DefenseType.Parry, IsInParryMode = true, ParryAS = 9, APBoost = 2 };

        var result = TargetingResolver.ResolveMeleeAttack(attacker, defender, dice);

        Assert.AreEqual(11, result.DefenderTV);
    }

    #endregion
}
