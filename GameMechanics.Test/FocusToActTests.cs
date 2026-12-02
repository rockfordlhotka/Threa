using Csla;
using GameMechanics.Combat;
using GameMechanics.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GameMechanics.Test;

/// <summary>
/// The Focus roll to act at low FAT or VIT (FocusToAct, ActionPoints.StartAction): FAT 3/2/1
/// needs TV 5/7/12, VIT 3/2 needs TV 7/12, one roll at the higher TV; the TV is read before the
/// cost is paid; a failed roll fails the action but the cost stays spent and the action counted.
/// </summary>
[TestClass]
public class FocusToActTests : TestBase
{
    // Rolls far enough from any Focus AS to decide the check
    private const int Fails = -30;
    private const int Passes = 30;

    private readonly DeterministicDiceRoller _dice = new();

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddGameMechanics();
        services.AddSingleton<IDiceRoller>(_dice);
    }

    private CharacterEdit Character(int fat, int vit = 10)
    {
        var provider = InitServices();
        var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.ActionPoints.Available = 6;
        character.Fatigue.Value = fat;
        character.Vitality.Value = vit;
        return character;
    }

    [TestMethod]
    [DataRow(10, 10, null, DisplayName = "Healthy: no roll")]
    [DataRow(4, 10, null, DisplayName = "FAT 4: no roll")]
    [DataRow(3, 10, 5, DisplayName = "FAT 3")]
    [DataRow(2, 10, 7, DisplayName = "FAT 2")]
    [DataRow(1, 10, 12, DisplayName = "FAT 1")]
    [DataRow(10, 4, null, DisplayName = "VIT 4: no roll")]
    [DataRow(10, 3, 7, DisplayName = "VIT 3")]
    [DataRow(10, 2, 12, DisplayName = "VIT 2")]
    [DataRow(3, 2, 12, DisplayName = "FAT 3 and VIT 2: the higher TV")]
    [DataRow(2, 3, 7, DisplayName = "FAT 2 and VIT 3: same TV")]
    public void RequiredTV_LowPools_MatchesTheRules(int fat, int vit, int? expected)
    {
        var c = Character(fat, vit);

        Assert.AreEqual(expected, FocusToAct.RequiredTV(c));
    }

    [TestMethod]
    public void StartAction_HealthyCharacter_NoRollAndPaid()
    {
        var c = Character(10);

        var attempt = c.ActionPoints.StartAction(ActionCostType.OneAPOneFat, 0, 0, _dice);

        Assert.IsNull(attempt.Focus);
        Assert.IsTrue(attempt.Succeeded);
        Assert.AreEqual(5, c.ActionPoints.Available);
        Assert.AreEqual(9, c.Fatigue.Value);
    }

    [TestMethod]
    public void StartAction_LowFatFailedRoll_FailsButCostSpentAndCounted()
    {
        var c = Character(3);
        _dice.Queue4dFPlusResults(Fails);

        var attempt = c.ActionPoints.StartAction(ActionCostType.OneAPOneFat, 1, 0, _dice);

        Assert.IsFalse(attempt.Succeeded);
        Assert.AreEqual(5, attempt.Focus!.TV);
        Assert.AreEqual(4, c.ActionPoints.Available, "1 AP + 1 AP boost spent");
        Assert.AreEqual(2, c.Fatigue.Value, "1 FAT spent");
        Assert.AreEqual(1, c.ActionPoints.ActionsTakenThisRound, "The failed action counts");
        StringAssert.Contains(attempt.Focus.Describe(c.Name), "cost is spent");
    }

    [TestMethod]
    public void StartAction_LowVitPassedRoll_Succeeds()
    {
        var c = Character(10, vit: 2);
        _dice.Queue4dFPlusResults(Passes);

        var attempt = c.ActionPoints.StartAction(ActionCostType.TwoAP, 0, 0, _dice);

        Assert.IsTrue(attempt.Succeeded);
        Assert.AreEqual(12, attempt.Focus!.TV);
    }

    [TestMethod]
    public void StartAction_PayingTakesFatIntoTheLowRange_NoRollThisAction()
    {
        var c = Character(4);

        var attempt = c.ActionPoints.StartAction(ActionCostType.OneAPOneFat, 0, 0, _dice);

        Assert.AreEqual(3, c.Fatigue.Value);
        Assert.IsNull(attempt.Focus, "The TV is read before the cost is paid");
    }

    [TestMethod]
    public void FocusRoll_UnlearnedFocus_UsesLevelZero()
    {
        var c = Character(3);
        var focus = c.Skills.FirstOrDefault(s => s.Name == FocusToAct.SkillName);
        if (focus != null)
            c.Skills.Remove(focus);
        _dice.Queue4dFPlusResults(0);

        var result = FocusToAct.Roll(c, 5, _dice);

        Assert.AreEqual(SkillLookup.GetUntrainedAbilityScore(c, FocusToAct.SkillName, FocusToAct.FocusAttribute), result.AbilityScore);
    }

    [TestMethod]
    public void PayAttackCost_FailedFocus_AttemptFailsCostStaysSpent()
    {
        var c = Character(2);
        var combat = Services!.GetRequiredService<CombatService>();
        _dice.Queue4dFPlusResults(Fails);

        var attempt = combat.PayAttackCost(c, new TargetingAttackerData { ActionCostType = ActionCostType.OneAPOneFat });

        Assert.IsFalse(attempt.Succeeded);
        Assert.AreEqual(5, c.ActionPoints.Available);
        Assert.AreEqual(1, c.Fatigue.Value);
    }

    [TestMethod]
    public void PayDefenseCost_FailedFocus_DefensePassiveAndNotRefunded()
    {
        var c = Character(10, vit: 3);
        var combat = Services!.GetRequiredService<CombatService>();
        var dodge = new TargetingDefenderData
        {
            DefenseType = DefenseType.Dodge,
            DefenseCostType = ActionCostType.TwoAP,
            APBoost = 1,
            MultipleActionPenalty = -1,
            DodgeAS = 9
        };
        _dice.Queue4dFPlusResults(Fails);

        Assert.IsTrue(combat.PayDefenseCost(c, dodge), "Charged");

        Assert.AreEqual(DefenseType.Passive, dodge.DefenseType);
        Assert.AreEqual(0, dodge.APBoost);
        Assert.AreEqual(0, dodge.MultipleActionPenalty);
        Assert.IsNotNull(dodge.FocusFailure);
        Assert.AreEqual(3, c.ActionPoints.Available, "2 AP + 1 AP boost spent");
        Assert.IsFalse(combat.RefundDefenseCost(c, dodge), "A failed attempt's cost isn't given back");
        Assert.AreEqual(3, c.ActionPoints.Available);
    }

    [TestMethod]
    public void ResolveMeleeAttack_DefenderFailedFocus_BreakdownSaysSo()
    {
        var defender = new TargetingDefenderData { DefenseType = DefenseType.Dodge, DodgeAS = 9 };
        defender.FallBackToPassive("Guard fails the Focus roll to act");
        var attacker = new TargetingAttackerData
        {
            ActionType = TargetingActionType.MeleeAttack, SkillAS = 10, WeaponName = "Sword",
            WeaponDamageClass = 1, DamageType = DamageType.Cutting
        };

        var result = TargetingResolver.ResolveMeleeAttack(attacker, defender,
            new DeterministicDiceRoller().Queue4dFPlusResults(0, 0).QueueDiceRolls(10, 3));

        StringAssert.StartsWith(result.DefenseBreakdown, "Guard fails the Focus roll to act. ");
    }

    [TestMethod]
    public void EndOfRound_LowFatAndVit_NoLongerPassesOut()
    {
        var c = Character(1, vit: 2);
        var effectPortal = Services!.GetRequiredService<IChildDataPortal<EffectRecord>>();

        for (int i = 0; i < 10; i++)
        {
            c.Fatigue.Value = 1;
            c.Vitality.Value = 2;
            c.EndOfRound(effectPortal);
        }

        Assert.IsFalse(c.IsPassedOut, "Low pools call for a Focus roll to act, not a pass-out roll each round");
    }
}
