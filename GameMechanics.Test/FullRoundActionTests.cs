using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Actions that take a full round or longer (issue #309, design/ACTIONS.md "How Long an Action Takes";
/// <see cref="FullRoundActions"/>): a one-round (or N-round) casting-time concentration that holds the
/// round's other AP, takes effect at the end of its last round, and is spoiled by any removal (an
/// active defense, a drop), which gives the held AP back without refunding its cost.
/// </summary>
[TestClass]
public class FullRoundActionTests : TestBase
{
    private readonly DeterministicDiceRoller _dice = new();

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    // New characters roll their attributes, so FAT's base value is 7 to 23: 5 always has FAT to recover
    private const int TiredFat = 5;

    private static ActionCost OneAPOneFat => ActionCost.For(ActionCostType.OneAPOneFat);

    private (CombatService Combat, CharacterEdit Character) Setup()
    {
        var provider = InitServices();
        var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.Name = "Alia";
        character.ActionPoints.Available = 6;
        character.Fatigue.Value = 10;
        // VIT 4: no FAT recovers by itself in a round (a minute's mark isn't crossed), so a rest's recovery shows alone
        character.Vitality.Value = 4;
        return (provider.GetRequiredService<CombatService>(), character);
    }

    private IChildDataPortal<EffectRecord> EffectPortal => Services!.GetRequiredService<IChildDataPortal<EffectRecord>>();

    #region Starting one

    [TestMethod]
    public void TakeLongAction_AtTheStartOfTheRound_PaysTheCostAndHoldsTheRest()
    {
        var (combat, c) = Setup();

        var broke = combat.TakeLongAction(c, "Light the torch", 1, OneAPOneFat);

        Assert.IsNull(broke);
        Assert.AreEqual(0, c.ActionPoints.Available);
        Assert.AreEqual(5, c.ActionPoints.Locked, "the round's other AP is held");
        Assert.AreEqual(1, c.ActionPoints.Spent);
        Assert.AreEqual(1, c.ActionPoints.ActionsTakenThisRound, "it's an action");
        Assert.AreEqual(9, c.Fatigue.Value);
        var action = FullRoundActions.Current(c);
        Assert.IsNotNull(action);
        Assert.AreEqual("Light the torch", action.Name);
        Assert.AreEqual("until the end of the round", action.Until);
        Assert.IsTrue(FullRoundActions.IsHolding(c));
        Assert.AreEqual("Full round: Light the torch", c.GetConcentrationEffect()!.Name);
    }

    [TestMethod]
    [DataRow("acted", DisplayName = "After acting")]
    [DataRow("spent", DisplayName = "After spending AP (an item toggle)")]
    [DataRow("boughtBack", DisplayName = "After buying back time")]
    public void FullRoundAction_AfterActingOrSpendingThisRound_Refused(string before)
    {
        var (combat, c) = Setup();
        switch (before)
        {
            case "acted": c.ActionPoints.PayAction(OneAPOneFat); break;
            case "spent": c.ActionPoints.Pay(new ActionCost(1, 0)); break;
            case "boughtBack": RoundPhaseCosts.Charge(c, 1, ActionCostType.TwoAP); break;
        }
        c.Fatigue.Value = TiredFat;

        StringAssert.Contains(CombatService.LongActionRefusal(c, "Light the torch", 1, OneAPOneFat), "takes the whole round");
        Assert.ThrowsExactly<InvalidOperationException>(() => combat.TakeLongAction(c, "Light the torch", 1, OneAPOneFat));
        StringAssert.Contains(CombatService.SprintRefusal(c, SprintKind.FullRound, OneAPOneFat), "takes the whole round");
        Assert.IsNotNull(CombatService.RestRefusal(c, 1));
        Assert.IsNull(FullRoundActions.Current(c), "nothing started");
    }

    [TestMethod]
    public void TakeLongAction_WhileConcentrating_EndsTheOtherConcentration()
    {
        var (combat, c) = Setup();
        c.Effects.AddEffect(EffectPortal.CreateChild(EffectType.Concentration, "Concentrating: Lockpick", null, (int?)null,
            ConcentrationBehavior.CreatePreUseSkillState("lock", "Lockpick", 3)));

        var broke = combat.TakeLongAction(c, "Light the torch", 1, OneAPOneFat);

        Assert.IsNotNull(broke, "a full-round action is an action: it ends concentration");
        Assert.AreEqual("Light the torch", FullRoundActions.Current(c)?.Name);
    }

    [TestMethod]
    public void Sprint_FullRound_IsAFullRoundAction()
    {
        var (combat, c) = Setup();

        combat.Sprint(c, SprintKind.FullRound, ActionCost.For(ActionCostType.TwoAP));

        Assert.AreEqual(FullRoundActionKind.Sprint, FullRoundActions.Current(c)?.Payload.Kind);
        Assert.AreEqual(4, c.ActionPoints.Locked);
    }

    #endregion

    #region While the AP is held

    [TestMethod]
    public void Held_AnotherApPaidAction_RefusedSayingWhy()
    {
        var (combat, c) = Setup();
        c.Fatigue.Value = TiredFat;
        combat.Rest(c, 2);

        var check = Assert.ThrowsExactly<InvalidOperationException>(() => combat.CheckAttribute(c, "STR", GameRules.StandardTV, OneAPOneFat));
        StringAssert.Contains(check.Message, "Alia is taking a full-round action (Rest): drop it first, which spoils it.");
        StringAssert.Contains(CombatService.SprintRefusal(c, SprintKind.Sprint, OneAPOneFat), "full-round action (Rest)");
        Assert.IsFalse(combat.CanPayAttackCost(c, new TargetingAttackerData { ActionCostType = ActionCostType.OneAPOneFat }));
        var attack = Assert.ThrowsExactly<InvalidOperationException>(
            () => combat.PayAttackCost(c, new TargetingAttackerData { ActionCostType = ActionCostType.OneAPOneFat }));
        StringAssert.Contains(attack.Message, "full-round action (Rest)");
        Assert.AreEqual(FullRoundActionKind.Rest, FullRoundActions.Current(c)?.Payload.Kind, "refusing changes nothing");
    }

    [TestMethod]
    public void Held_FreeThings_StillWork()
    {
        var (combat, c) = Setup();
        combat.TakeLongAction(c, "Light the torch", 1, OneAPOneFat);
        var passive = new TargetingDefenderData { DefenseType = DefenseType.Passive };

        Assert.IsNull(CombatService.DefenseRefusal(c, passive));
        Assert.IsFalse(combat.PayDefenseCost(c, passive), "a passive defense costs nothing");
        Assert.IsTrue(c.ActionPoints.CanPay(new ActionCost(0, 0)), "a 0-AP toggle passes");
        Assert.IsNotNull(FullRoundActions.Current(c), "and nothing spoils it");
    }

    #endregion

    #region Completing

    [TestMethod]
    public void EndOfRound_FullRoundAction_CompletesAndTheHeldApComesBack()
    {
        var (combat, c) = Setup();
        combat.TakeLongAction(c, "Light the torch", 1, OneAPOneFat);

        c.EndOfRound(EffectPortal, _dice);

        Assert.IsNull(FullRoundActions.Current(c));
        Assert.AreEqual(FullRoundActions.ConcentrationType, c.LastConcentrationResult?.ActionType);
        Assert.IsTrue(c.LastConcentrationResult!.Success);
        Assert.AreEqual(5, c.ActionPoints.Available, "the 5 held AP back in full (no recovery above Max)");
        Assert.AreEqual(0, c.ActionPoints.Locked);
    }

    [TestMethod]
    public void EndOfRound_Rest_RecoversItsFatThatRound()
    {
        var (combat, c) = Setup();
        c.Fatigue.Value = TiredFat;
        combat.Rest(c, 3);

        c.EndOfRound(EffectPortal, _dice);

        // 3 FAT into the pending pool inside this round's effects, before the pools apply (half a round)
        Assert.AreEqual(TiredFat + 3, c.Fatigue.Value + c.Fatigue.PendingHealing);
        Assert.AreEqual(TiredFat + 2, c.Fatigue.Value, "half (rounded up) lands this round");
        Assert.AreEqual(3, c.ActionPoints.Available, "the 3 held AP back");
        Assert.IsNull(c.GetConcentrationEffect());
    }

    [TestMethod]
    public void EndOfRound_FullRoundSprint_ConcentrationGone()
    {
        var (combat, c) = Setup();
        combat.Sprint(c, SprintKind.FullRound, OneAPOneFat);

        c.EndOfRound(EffectPortal, _dice);

        Assert.IsNull(c.GetConcentrationEffect());
        Assert.AreEqual(5, c.ActionPoints.Available);
    }

    [TestMethod]
    public void TakeLongAction_ThreeRounds_HeldOnlyInTheFirstAndCompletesAtTheEndOfTheThird()
    {
        var (combat, c) = Setup();
        combat.TakeLongAction(c, "Pick the lock", 3, OneAPOneFat);
        Assert.AreEqual("round 1 of 3, until the end of round 3", FullRoundActions.Current(c)!.Until);

        c.EndOfRound(EffectPortal, _dice);
        Assert.IsNull(c.LastConcentrationResult);
        var second = FullRoundActions.Current(c)!;
        Assert.AreEqual("round 2 of 3, until the end of round 3", second.Until);
        Assert.IsFalse(FullRoundActions.IsHolding(c), "later rounds are concentration: nothing held");
        Assert.AreEqual(0, c.ActionPoints.Locked);
        Assert.IsTrue(c.ActionPoints.CanPay(OneAPOneFat), "AP recovered as usual");

        c.EndOfRound(EffectPortal, _dice);
        Assert.IsNull(c.LastConcentrationResult);
        c.EndOfRound(EffectPortal, _dice);

        Assert.AreEqual(FullRoundActions.ConcentrationType, c.LastConcentrationResult?.ActionType);
        Assert.IsNull(c.GetConcentrationEffect());
    }

    [TestMethod]
    public void TakeLongAction_AnActionInTheSecondRound_SpoilsIt()
    {
        var (combat, c) = Setup();
        combat.TakeLongAction(c, "Pick the lock", 3, OneAPOneFat);
        c.EndOfRound(EffectPortal, _dice);
        _dice.Queue4dFPlusResults(0);

        var outcome = combat.CheckAttribute(c, "STR", GameRules.StandardTV, OneAPOneFat);

        Assert.IsNotNull(outcome.ConcentrationNote);
        Assert.IsNull(FullRoundActions.Current(c));
        Assert.IsFalse(c.LastConcentrationResult!.Success);
    }

    #endregion

    #region Spoiling

    [TestMethod]
    public void BreakConcentration_Resting_HeldApReleasedCostNotRefundedNoHealing()
    {
        var (combat, c) = Setup();
        c.Fatigue.Value = TiredFat;
        combat.Rest(c, 2);

        ConcentrationBehavior.BreakConcentration(c, "Dropped");

        Assert.IsNull(FullRoundActions.Current(c));
        Assert.AreEqual(4, c.ActionPoints.Available, "the held AP comes back to act with");
        Assert.AreEqual(0, c.ActionPoints.Locked);
        Assert.AreEqual(2, c.ActionPoints.Spent, "what it cost stays spent");
        c.EndOfRound(EffectPortal, _dice);
        Assert.AreEqual(TiredFat, c.Fatigue.Value, "a spoiled rest recovers nothing");
    }

    [TestMethod]
    public void ActiveDefense_PaidFromTheHeldAp_ResolutionSpoilsTheRest()
    {
        var (combat, c) = Setup();
        c.Fatigue.Value = TiredFat;
        combat.Rest(c, 2);
        var dodge = new TargetingDefenderData { DefenseType = DefenseType.Dodge, DefenseCostType = ActionCostType.OneAPOneFat };

        Assert.IsTrue(DefenseOptions.For(c, []).CanActiveDefense, "the held AP counts for an active defense");
        Assert.IsNull(CombatService.DefenseRefusal(c, dodge));
        Assert.IsTrue(combat.PayDefenseCost(c, dodge));
        Assert.AreEqual(1, dodge.PaidFromHeldAP);
        Assert.AreEqual(0, c.ActionPoints.Available);
        Assert.AreEqual(3, c.ActionPoints.Locked, "the rest of the hold stays until the exchange resolves");
        Assert.IsNotNull(FullRoundActions.Current(c));

        // The exchange resolves: an active defense breaks concentration
        var note = combat.CheckConcentrationUnderAttack(c, activeDefense: true, attackerAV: 12, damageDealt: 0);

        Assert.IsNotNull(note);
        Assert.IsNull(FullRoundActions.Current(c));
        Assert.AreEqual(3, c.ActionPoints.Available, "the rest of the held AP comes back");
        Assert.AreEqual(0, c.ActionPoints.Locked);
        c.EndOfRound(EffectPortal, _dice);
        Assert.AreEqual(TiredFat - 1, c.Fatigue.Value, "the dodge's FAT paid; the spoiled rest recovers nothing");
    }

    [TestMethod]
    public void CheckConcentrationUnderAttack_PassiveDefenseFocusFails_SpoilsTheRest()
    {
        // Rocky 2026-12-08: a failed Focus roll fails a full-round action, as any concentration
        var (combat, c) = Setup();
        c.Fatigue.Value = TiredFat;
        combat.Rest(c, 2);
        _dice.Queue4dFPlusResults(-10);

        var note = combat.CheckConcentrationUnderAttack(c, activeDefense: false, attackerAV: 20, damageDealt: 0);

        StringAssert.Contains(note, "Alia's Rest is spoiled: Focus");
        Assert.IsNull(FullRoundActions.Current(c), "the rest is spoiled");
        Assert.AreEqual(4, c.ActionPoints.Available, "the held AP comes back");
        Assert.AreEqual(0, c.ActionPoints.Locked);
        c.EndOfRound(EffectPortal, _dice);
        Assert.AreEqual(TiredFat, c.Fatigue.Value, "a spoiled rest recovers nothing");
    }

    [TestMethod]
    public void CheckConcentrationUnderAttack_PassiveDefenseFocusHolds_TheRestGoesOn()
    {
        var (combat, c) = Setup();
        c.Fatigue.Value = TiredFat;
        combat.Rest(c, 2);
        _dice.Queue4dFPlusResults(20);

        var note = combat.CheckConcentrationUnderAttack(c, activeDefense: false, attackerAV: 5, damageDealt: 0);

        StringAssert.Contains(note, "keeps concentrating");
        Assert.AreEqual(FullRoundActionKind.Rest, FullRoundActions.Current(c)?.Payload.Kind);
        Assert.AreEqual(4, c.ActionPoints.Locked);
    }

    [TestMethod]
    public void HeldRefusal_ThreeRoundAction_SaysHowManyRounds()
    {
        var (combat, c) = Setup();
        combat.TakeLongAction(c, "Pick the lock", 3, OneAPOneFat);

        Assert.AreEqual("Alia is taking an action that takes 3 rounds (Pick the lock): drop it first, which spoils it.",
            FullRoundActions.HeldRefusal(c));
    }

    [TestMethod]
    public void ActiveDefense_RefundedWhileTheActionRuns_GoesBackToTheHold()
    {
        var (combat, c) = Setup();
        c.Fatigue.Value = TiredFat;
        combat.Rest(c, 2);
        var dodge = new TargetingDefenderData { DefenseType = DefenseType.Dodge, DefenseCostType = ActionCostType.OneAPOneFat };
        combat.PayDefenseCost(c, dodge);

        Assert.IsTrue(combat.RefundDefenseCost(c, dodge));

        Assert.AreEqual(0, c.ActionPoints.Available);
        Assert.AreEqual(4, c.ActionPoints.Locked);
        Assert.AreEqual(TiredFat, c.Fatigue.Value);
        Assert.IsNotNull(FullRoundActions.Current(c), "a called-off defense doesn't spoil it");
    }

    [TestMethod]
    public void DefendScreen_ActiveDefense_SpoilsTheActionBeforePaying()
    {
        var (combat, c) = Setup();
        combat.TakeLongAction(c, "Light the torch", 1, OneAPOneFat);
        var cost = ActionCost.For(ActionCostType.TwoAP);
        Assert.IsFalse(c.ActionPoints.CanPay(cost));
        Assert.IsTrue(CombatService.CanPayActiveDefense(c, cost));

        var note = CombatService.SpoilFullRoundActionForDefense(c);
        combat.RollAction(c, 10, cost);

        StringAssert.Contains(note, "Light the torch is spoiled");
        Assert.IsNull(FullRoundActions.Current(c));
        Assert.AreEqual(3, c.ActionPoints.Available, "5 released, 2 paid");
    }

    [TestMethod]
    public void CanPayActiveDefense_NotHeld_AsAnyAction()
    {
        var (_, c) = Setup();
        c.ActionPoints.Available = 0;

        Assert.IsFalse(CombatService.CanPayActiveDefense(c, OneAPOneFat));
        Assert.IsNull(CombatService.SpoilFullRoundActionForDefense(c));
    }

    #endregion

    #region At a table: the time system

    private async Task<Guid> AddTableAsync()
    {
        var table = await Services!.GetRequiredService<ITableDal>().SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Camp", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, CurrentRound = 1, IsInCombat = true
        });
        return table.Id;
    }

    private async Task<int> AddCharacterAsync(Guid tableId, string name, Action<CombatService, CharacterEdit> act)
    {
        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var character = portal.Create(42);
        character.Name = name;
        character = await character.SaveAsync();
        await Services!.GetRequiredService<ITableDal>().AddCharacterToTableAsync(new TableCharacter
        {
            TableId = tableId, CharacterId = character.Id, PlayerId = 42, JoinedAt = DateTime.UtcNow
        });
        character = await portal.FetchAsync(character.Id);
        character.ActionPoints.Available = 6;
        character.Fatigue.Value = TiredFat;
        act(Services!.GetRequiredService<CombatService>(), character);
        character = await character.SaveAsync();
        return character.Id;
    }

    [TestMethod]
    public async Task AdvanceRounds_ThreeRoundAction_TakesEffectAtTheEndOfTheThirdInTheTablesLog()
    {
        InitServices();
        var tableId = await AddTableAsync();
        var id = await AddCharacterAsync(tableId, "Alia", (combat, c) => combat.TakeLongAction(c, "Pick the lock", 3, OneAPOneFat));
        var time = Services!.GetRequiredService<TimeAdvancementService>();

        var first = await time.AdvanceRoundsAsync(tableId, 1);
        var second = await time.AdvanceRoundsAsync(tableId, 1);
        var third = await time.AdvanceRoundsAsync(tableId, 1);

        Assert.AreEqual(0, first.Errors.Count + second.Errors.Count + third.Errors.Count, string.Join("; ", third.Errors));
        Assert.IsFalse(first.Completions.Any() || second.Completions.Any());
        var line = third.Completions.Single();
        Assert.AreEqual("Alia's Pick the lock takes effect.", line.Message);
        Assert.IsFalse(line.GmOnly);
        var stored = await Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(id);
        Assert.IsNull(stored.GetConcentrationEffect());
    }

    [TestMethod]
    public async Task AdvanceRounds_Rest_RecoversAndSaysNothingMore()
    {
        InitServices();
        var tableId = await AddTableAsync();
        var id = await AddCharacterAsync(tableId, "Alia", (combat, c) => combat.Rest(c, 2));

        var result = await Services!.GetRequiredService<TimeAdvancementService>().AdvanceRoundsAsync(tableId, 1);

        Assert.AreEqual(0, result.Errors.Count, string.Join("; ", result.Errors));
        Assert.IsFalse(result.Completions.Any(), "a rest was logged when taken");
        var stored = await Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(id);
        Assert.IsTrue(stored.Fatigue.Value + stored.Fatigue.PendingHealing >= TiredFat + 2,
            $"rested 2 AP: FAT {stored.Fatigue.Value} + {stored.Fatigue.PendingHealing} pending");
        Assert.IsNull(stored.GetConcentrationEffect());
        Assert.AreEqual(0, stored.ActionPoints.Locked);
    }

    #endregion
}
