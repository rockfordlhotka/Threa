using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// #198: the round's AP state (actions taken, AP spent, AP locked by resting) is saved with the
/// character, so the multiple-action penalty and rest survive a reload; the targeted path applies
/// the penalty too.
/// </summary>
[TestClass]
public class ActionsTakenPersistenceTests : TestBase
{
    protected override void ConfigureAdditionalServices(IServiceCollection services) => services.AddGameMechanics();

    private IDataPortal<CharacterEdit> Portal => Services!.GetRequiredService<IDataPortal<CharacterEdit>>();

    private async Task<CharacterEdit> SavedCharacterAsync()
    {
        InitServices();
        var character = Portal.Create(42);
        character.Name = "Tested";
        character.Fatigue.Value = 20;
        character.ActionPoints.Available = 6;
        return await character.SaveAsync();
    }

    [TestMethod]
    public async Task Save_AfterAnAction_CountAndSpentSurviveAReload()
    {
        var character = await SavedCharacterAsync();
        character.ActionPoints.PayAction(ActionCostType.TwoAP);
        character = await character.SaveAsync();

        var reloaded = await Portal.FetchAsync(character.Id);

        Assert.AreEqual(1, reloaded.ActionPoints.ActionsTakenThisRound);
        Assert.AreEqual(2, reloaded.ActionPoints.Spent);
        Assert.AreEqual(-1, ActionAbilityScore.MultipleActionPenalty(reloaded), "The next action still takes -1");
    }

    [TestMethod]
    public async Task Rest_ThenReload_LockedAPComesBackAtEndOfRound()
    {
        var character = await SavedCharacterAsync();
        int before = character.ActionPoints.Available;
        character.ActionPoints.Rest(1);
        character = await character.SaveAsync();

        var reloaded = await Portal.FetchAsync(character.Id);
        Assert.AreEqual(0, reloaded.ActionPoints.Available);
        Assert.AreEqual(before - 1, reloaded.ActionPoints.Locked, "Rested AP is still locked, not lost");

        reloaded.ActionPoints.EndOfRound();

        Assert.IsTrue(reloaded.ActionPoints.Available >= before - 1, "Locked AP returns at the end of the round");
        Assert.AreEqual(0, reloaded.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    public async Task AttackOptions_AttackerAlreadyActed_AttackCarriesTheMinusOne()
    {
        var character = await SavedCharacterAsync();
        var fresh = await AttackOptions.ForCharacterAsync(character, Services!.GetRequiredService<ICharacterItemDal>(),
            Services!.GetRequiredService<IItemTemplateDal>(), Services!.GetRequiredService<ISkillDal>());
        Assert.AreEqual(0, fresh.BuildMelee().MultipleActionPenalty);

        character.ActionPoints.PayAction(ActionCostType.TwoAP);
        character = await character.SaveAsync();
        var reloaded = await Portal.FetchAsync(character.Id);
        var options = await AttackOptions.ForCharacterAsync(reloaded, Services!.GetRequiredService<ICharacterItemDal>(),
            Services!.GetRequiredService<IItemTemplateDal>(), Services!.GetRequiredService<ISkillDal>());

        Assert.AreEqual(-1, options.BuildMelee().MultipleActionPenalty);
        Assert.AreEqual(-1, options.BuildMedical().MultipleActionPenalty);
    }

    [TestMethod]
    public async Task DefenseOptions_DefenderAlreadyActed_OnlyAnActiveDefenseTakesTheMinusOne()
    {
        var character = await SavedCharacterAsync();
        character.ActionPoints.ActionsTakenThisRound = 1;
        var options = DefenseOptions.For(character);

        Assert.AreEqual(0, options.Build(new DefenseChoices { DefenseType = DefenseType.Passive }).MultipleActionPenalty);
        Assert.AreEqual(-1, options.Build(new DefenseChoices { DefenseType = DefenseType.Dodge }).MultipleActionPenalty);
    }

    private static TargetingAttackerData Sword(int penalty) => new()
    {
        ActionType = TargetingActionType.MeleeAttack,
        SkillAS = 10,
        WeaponName = "Sword",
        WeaponDamageClass = 1,
        DamageType = DamageType.Cutting,
        MultipleActionPenalty = penalty
    };

    private static DeterministicDiceRoller Dice() =>
        new DeterministicDiceRoller().Queue4dFPlusResults(0, 0).QueueDiceRolls(10, 3);

    [TestMethod]
    public void ResolveMeleeAttack_AttackerPenalty_LowersAVAndShowsIt()
    {
        var defender = new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 };

        var clean = TargetingResolver.ResolveMeleeAttack(Sword(0), defender, Dice());
        var penalized = TargetingResolver.ResolveMeleeAttack(Sword(-1), defender, Dice());

        Assert.AreEqual(clean.AttackerAV - 1, penalized.AttackerAV);
        StringAssert.Contains(penalized.AttackBreakdown, "(multiple action)");
    }

    [TestMethod]
    public void ResolveRangedAndMedical_AttackerPenalty_LowersAV()
    {
        TargetingAttackerData Rifle(int penalty) => new()
        {
            ActionType = TargetingActionType.RangedAttack, SkillAS = 10, WeaponName = "Rifle",
            WeaponDamageClass = 1, DamageType = DamageType.Projectile, Range = RangeCategory.Short,
            MultipleActionPenalty = penalty, CurrentLoadedAmmo = 1
        };
        TargetingAttackerData Medic(int penalty) => new()
        {
            ActionType = TargetingActionType.Medical, SkillAS = 10, SkillName = "First Aid", MultipleActionPenalty = penalty
        };
        var defender = new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 };

        Assert.AreEqual(
            TargetingResolver.ResolveRangedAttack(Rifle(0), defender, Dice()).AttackerAV - 1,
            TargetingResolver.ResolveRangedAttack(Rifle(-1), defender, Dice()).AttackerAV);
        Assert.AreEqual(
            TargetingResolver.ResolveMedicalAction(Medic(0), Dice()).AttackerAV - 1,
            TargetingResolver.ResolveMedicalAction(Medic(-1), Dice()).AttackerAV);
    }

    [TestMethod]
    public void ResolveMeleeAttack_ParryingDefenderPenalty_LowersTV()
    {
        TargetingDefenderData Parry(int penalty) => new()
        {
            DefenseType = DefenseType.Parry, ParryAS = 9, DodgeAS = 9, MultipleActionPenalty = penalty
        };

        Assert.AreEqual(
            TargetingResolver.ResolveMeleeAttack(Sword(0), Parry(0), Dice()).DefenderTV - 1,
            TargetingResolver.ResolveMeleeAttack(Sword(0), Parry(-1), Dice()).DefenderTV);
    }

    [TestMethod]
    public void ResolveMeleeAttack_DodgingDefenderPenalty_LowersTV()
    {
        TargetingDefenderData Dodge(int penalty) => new()
        {
            DefenseType = DefenseType.Dodge, DodgeAS = 9, MultipleActionPenalty = penalty
        };

        var clean = TargetingResolver.ResolveMeleeAttack(Sword(0), Dodge(0), Dice());
        var penalized = TargetingResolver.ResolveMeleeAttack(Sword(0), Dodge(-1), Dice());

        Assert.AreEqual(clean.DefenderTV - 1, penalized.DefenderTV);
        StringAssert.Contains(penalized.DefenseBreakdown, "(multiple action)");
    }
}
