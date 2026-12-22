using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Death (VIT reaches 0, judged once pending damage has been applied at the end of a round) and
/// the character's chronicle of important events in game time.
/// </summary>
[TestClass]
public class DeathAndChronicleTests : TestBase
{
    private const long Now = 5_000_000;

    protected override void ConfigureAdditionalServices(IServiceCollection services) => services.AddGameMechanics();

    private IChildDataPortal<EffectRecord> EffectPortal => Services!.GetRequiredService<IChildDataPortal<EffectRecord>>();

    private CharacterEdit Character(int vit = 10)
    {
        var provider = InitServices();
        var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.Name = "Doomed";
        character.Vitality.Value = vit;
        character.CurrentGameTimeSeconds = Now;
        return character;
    }

    [TestMethod]
    public void CheckDeath_VitZero_DiesNowAndRecordsIt()
    {
        var c = Character(vit: 0);
        c.IsPassedOut = true;

        Assert.IsTrue(c.CheckDeath());

        Assert.IsTrue(c.IsDead);
        Assert.AreEqual(Now, c.DiedAtGameTime);
        Assert.IsFalse(c.IsPassedOut, "Dead, not passed out");
        Assert.IsFalse(c.CanAct);
        StringAssert.Contains(c.CannotActReason, "is dead");
        var death = c.Events.Single();
        Assert.AreEqual(CharacterEventKind.Death, death.Kind);
        Assert.AreEqual(Now, death.GameTimeSeconds);
    }

    [TestMethod]
    public void CheckDeath_VitAboveZeroOrAlreadyDead_NothingNew()
    {
        var alive = Character(vit: 1);
        Assert.IsFalse(alive.CheckDeath());
        Assert.IsFalse(alive.IsDead);

        var dead = Character(vit: 0);
        dead.CheckDeath();
        Assert.IsFalse(dead.CheckDeath(), "Dies once");
        Assert.AreEqual(1, dead.Events.Count);
    }

    [TestMethod]
    public void EndOfRound_PendingDamageTakesVitToZero_DiesAtTheRoundsTime()
    {
        var c = Character(vit: 1);
        c.Vitality.PendingDamage = 2;

        var outcome = c.EndOfRound(EffectPortal);

        Assert.IsTrue(outcome.Died);
        Assert.AreEqual(Now + GameRules.SecondsPerRound, c.DiedAtGameTime);
        CollectionAssert.Contains(outcome.Describe(c.Name).ToList(), "Doomed dies");
    }

    [TestMethod]
    public void EndOfRound_PendingDamageNotYetEnough_StillAlive()
    {
        // VIT 3 with 4 pending: half (2) is applied this round, so VIT is 1, not 0
        var c = Character(vit: 3);
        c.Vitality.PendingDamage = 4;

        var outcome = c.EndOfRound(EffectPortal);

        Assert.IsFalse(outcome.Died, "Judged on VIT as it stands, not on what's still pending");
        Assert.IsFalse(c.IsDead);
    }

    [TestMethod]
    public void EndOfRound_LethalPendingDamage_NoOverflowWounds()
    {
        // VIT 2 with 5 pending: the half that applies (3) takes VIT below 0 - the damage kills
        var c = Character(vit: 2);
        c.Vitality.PendingDamage = 5;

        var outcome = c.EndOfRound(EffectPortal);

        Assert.IsTrue(outcome.Died);
        Assert.AreEqual(0, c.Vitality.Value, "VIT stops at 0");
        Assert.AreEqual(0, c.Effects.Count(e => e.EffectType == EffectType.Wound),
            "No overflow wounds once the damage kills (Rocky 2026-12-22): the wounds the hits " +
            "themselves dealt are the damage path's, not the pool's");
    }

    [TestMethod]
    public void EndOfRound_NonLethalPendingDamage_Unchanged()
    {
        // VIT 10 with 4 pending: the half that applies (2) leaves VIT above 0 - as it always was
        var c = Character(vit: 10);
        c.Vitality.PendingDamage = 4;

        var outcome = c.EndOfRound(EffectPortal);

        Assert.IsFalse(outcome.Died);
        Assert.AreEqual(8, c.Vitality.Value);
        Assert.AreEqual(2, c.Vitality.PendingDamage);
        Assert.AreEqual(0, c.Effects.Count(e => e.EffectType == EffectType.Wound));
    }

    [TestMethod]
    public void EndOfRound_FatDrivenKillingVitDamage_NoOverflowWounds()
    {
        // FAT 1 with 5 pending: FAT drops to 0, the excess plus 2 goes to VIT (6 pending); VIT 2
        // takes the half that applies (3) below 0: the character dies, and no wounds come of it
        var c = Character(vit: 2);
        c.Fatigue.Value = 1;
        c.Fatigue.PendingDamage = 5;

        var outcome = c.EndOfRound(EffectPortal);

        Assert.IsTrue(outcome.Died);
        Assert.AreEqual(0, c.Fatigue.Value);
        Assert.AreEqual(0, c.Vitality.Value, "VIT stops at 0");
        Assert.AreEqual(0, c.Effects.Count(e => e.EffectType == EffectType.Wound),
            "The FAT-0 VIT damage adds no overflow wounds either");
    }

    [TestMethod]
    public void TakeDamageNow_ThenEndOfRound_KillingOverflow_AddsNoWounds()
    {
        // VIT damage at once (FAT driven to 0 by the character's own action): VIT stops at 0,
        // the excess waits in the pending pool - and what it takes below 0 adds no wounds
        var c = Character(vit: 1);
        c.Vitality.TakeDamageNow(4);

        Assert.AreEqual(0, c.Vitality.Value);
        Assert.AreEqual(3, c.Vitality.PendingDamage, "The excess waits in the pending pool");

        var outcome = c.EndOfRound(EffectPortal);

        Assert.IsTrue(outcome.Died);
        Assert.AreEqual(0, c.Vitality.Value);
        Assert.AreEqual(0, c.Effects.Count(e => e.EffectType == EffectType.Wound));
    }

    [TestMethod]
    public void EndOfRound_Dead_OnlyTheClockMoves()
    {
        var c = Character(vit: 0);
        c.CheckDeath();
        c.Fatigue.PendingHealing = 4;
        c.ActionPoints.Available = 0;

        var outcome = c.EndOfRound(EffectPortal);

        Assert.AreEqual(RoundOutcome.Unchanged, outcome);
        Assert.AreEqual(Now + GameRules.SecondsPerRound, c.CurrentGameTimeSeconds);
        Assert.AreEqual(4, c.Fatigue.PendingHealing, "No recovery");
        Assert.AreEqual(0, c.ActionPoints.Available, "No AP recovery");
    }

    [TestMethod]
    public void ProcessTimeSkip_VitAtZero_Dies()
    {
        var c = Character(vit: 0);

        var outcome = c.ProcessTimeSkip(Time.TimeEventType.EndOfMinute, 1, EffectPortal);

        Assert.IsTrue(outcome.Died);
        Assert.IsTrue(c.IsDead);
    }

    [TestMethod]
    public async Task Save_DeadWithChronicle_SurvivesAReload()
    {
        var c = Character(vit: 0);
        c.Birthdate = Now - 1000;
        c.RecordEvent(CharacterEventKind.FirstPlayed, Now - 500, "First played, at Keep");
        c.CheckDeath();
        c = await c.SaveAsync();

        var reloaded = await Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(c.Id);

        Assert.AreEqual(Now, reloaded.DiedAtGameTime);
        CollectionAssert.AreEqual(
            new[] { CharacterEventKind.Birth, CharacterEventKind.FirstPlayed, CharacterEventKind.Death },
            reloaded.GetChronicle().Select(e => e.Kind).ToList(),
            "Birth from the birthdate, then the stored events, oldest first");
        Assert.AreEqual(2, reloaded.Events.Count, "Birth isn't stored");
    }

    [TestMethod]
    public async Task AttachDefenderEquipment_DeadDefender_Defenseless()
    {
        var c = Character(vit: 0);
        c.CheckDeath();
        var data = new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 20 };

        await Services!.GetRequiredService<CombatService>().AttachDefenderEquipmentAsync(c, data);

        Assert.IsTrue(data.IsDefenseless);
    }

    [TestMethod]
    public void ResolveMeleeAttack_DefenselessDefender_HitsEvenOnABadRoll()
    {
        var attacker = new TargetingAttackerData
        {
            ActionType = TargetingActionType.MeleeAttack, SkillAS = 0, WeaponName = "Knife",
            WeaponDamageClass = 1, DamageType = DamageType.Cutting
        };
        var defender = new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 20, IsDefenseless = true };

        var result = TargetingResolver.ResolveMeleeAttack(attacker, defender,
            new DeterministicDiceRoller().Queue4dFPlusResults(-4, 0).QueueDiceRolls(10, 3));

        Assert.IsTrue(result.IsHit);
        StringAssert.Contains(result.DefenseBreakdown, "dead");
    }

    [TestMethod]
    public void ResolveRangedAttack_DefenselessDefender_HitsAndSaysTheSvWasRaised()
    {
        var attacker = new TargetingAttackerData
        {
            ActionType = TargetingActionType.RangedAttack, SkillAS = 0, WeaponName = "Rifle",
            WeaponDamageClass = 1, DamageType = DamageType.Projectile, Range = RangeCategory.Extreme, CurrentLoadedAmmo = 1
        };
        var defender = new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 10, IsDefenseless = true };

        var result = TargetingResolver.ResolveRangedAttack(attacker, defender,
            new DeterministicDiceRoller().Queue4dFPlusResults(-4, 0).QueueDiceRolls(10, 3));

        Assert.IsTrue(result.IsHit);
        Assert.AreEqual(0, result.SuccessValue, "The TV stands, so a bad shot only just hits");
        StringAssert.Contains(result.DefenderDetails, "raised to 0");
    }

    [TestMethod]
    public void ResolveMeleeAttack_LivingDefenderMisses_SvTextUnchanged()
    {
        var attacker = new TargetingAttackerData
        {
            ActionType = TargetingActionType.MeleeAttack, SkillAS = 0, WeaponName = "Knife",
            WeaponDamageClass = 1, DamageType = DamageType.Cutting
        };
        var defender = new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 20 };

        var result = TargetingResolver.ResolveMeleeAttack(attacker, defender,
            new DeterministicDiceRoller().Queue4dFPlusResults(0, 0).QueueDiceRolls(10, 3));

        Assert.IsFalse(result.IsHit);
        Assert.IsFalse(result.DefenderDetails.Contains("raised"));
    }

    [TestMethod]
    public void RecordFirstPlayed_AlreadyPlayedBeforeTheChronicle_NothingRecorded()
    {
        var veteran = new Character { CurrentGameTimeSeconds = Now };

        Assert.IsFalse(CharacterChronicle.RecordFirstPlayed(veteran, new GameTable { Name = "Keep" }));
        Assert.AreEqual(0, veteran.Events.Count);
    }

    [TestMethod]
    [DataRow(EffectType.Wound, null, true, DisplayName = "Wound")]
    [DataRow(EffectType.Poison, null, true, DisplayName = "Poison")]
    [DataRow(EffectType.Disease, null, true, DisplayName = "Disease")]
    [DataRow(EffectType.Debuff, "{\"VitDamagePerTick\":2}", true, DisplayName = "Damage over time")]
    [DataRow(EffectType.Debuff, "{\"fatDamagePerTick\":0}", false, DisplayName = "No damage per tick")]
    [DataRow(EffectType.Buff, null, false, DisplayName = "Buff")]
    [DataRow(EffectType.Debuff, "not json", false, DisplayName = "Unreadable state")]
    public void IsDamaging_EffectKinds_MatchesTheRule(EffectType type, string? state, bool expected)
    {
        var effect = new CharacterEffect { EffectType = type, CustomProperties = state };

        Assert.AreEqual(expected, GamePlay.Revival.IsDamaging(effect));
    }

    [TestMethod]
    public void RecordFirstPlayed_SecondJoin_RecordedOnce()
    {
        var dto = new Character();
        var keep = new GameTable { Name = "Keep", StartTimeSeconds = Now, CurrentRound = 10 };
        var elsewhere = new GameTable { Name = "Elsewhere", StartTimeSeconds = Now * 2 };

        Assert.IsTrue(CharacterChronicle.RecordFirstPlayed(dto, keep));
        Assert.IsFalse(CharacterChronicle.RecordFirstPlayed(dto, elsewhere));

        var first = dto.Events.Single();
        Assert.AreEqual(Now + 10 * GameRules.SecondsPerRound, first.GameTimeSeconds, "The table's game time");
        StringAssert.Contains(first.Description, "Keep");
    }
}
