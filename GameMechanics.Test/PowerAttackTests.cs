using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects;
using GameMechanics.Map;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Powers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Power attacks (design/POWERS.md "Built (stage 5a)", decision 55): the cast rolls against its casting TV, paid whatever
/// the roll; a success starts a targeted exchange whose AV is the cast's total, its side already confirmed; the target
/// defends as against an attack (no parry); a hit's SV damage goes through armor with the power's base damage and the
/// power poured in, and its effect lands on the target.
/// </summary>
[TestClass]
public class PowerAttackTests : TestBase
{
    private const long Start = 100_000;
    private static readonly string Fire = PowerPools.Mana("fire");
    private readonly DeterministicDiceRoller _dice = new DeterministicDiceRoller().SetDefaults();

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private IDataPortal<CharacterEdit> Characters => Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
    private ITableDal Tables => Services!.GetRequiredService<ITableDal>();
    private PowerCastingService Casting => Services!.GetRequiredService<PowerCastingService>();
    private ExchangePayments Payments => Services!.GetRequiredService<ExchangePayments>();
    private ITargetingInteractionManager Targeting => Services!.GetRequiredService<ITargetingInteractionManager>();
    private System.Security.Principal.IPrincipal Caller => Services!.GetRequiredService<ApplicationContext>().User;

    private int _templateId;
    private Guid _tableId;

    /// <summary>
    /// A table, the effect template "Scorched" (a debuff, 3 rounds), the power "Bolt" (an attack at Range 3, 2 fire mana,
    /// Energy damage with base 3 and Scorched on a hit, as <paramref name="power"/> changes it), and the caster Alia (player
    /// 42) with Fire Mana 5 and Bolt 3.
    /// </summary>
    private async Task<CharacterEdit> CasterAsync(Action<PowerSettings>? power = null)
    {
        InitServices();
        var template = await Services!.GetRequiredService<IEffectTemplateDal>().SaveTemplateAsync(new EffectTemplateDto
        {
            Name = "Scorched", EffectType = EffectType.Debuff, DurationType = DurationType.Rounds, DefaultDurationValue = 3,
            StateJson = new EffectState().Serialize()
        });
        _templateId = template.Id;
        var settings = new PowerSettings
        {
            PoolCosts = [new PowerPoolCost { Pool = Fire, Amount = 2 }],
            Check = new PowerCheck { Kind = PowerCheckKind.TargetDefense, TV = 8 },
            Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Attack, Range = 3 },
            Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 3, EffectTemplateId = template.Id },
            Lasting = new PowerLasting { Kind = PowerLastingKind.Instant },
            Tags = [PowerTags.Magical]
        };
        power?.Invoke(settings);
        await Services!.GetRequiredService<ISkillDal>().SaveSkillAsync(new Skill
        {
            Id = "bolt", Name = "Bolt", Category = SkillCategory.Spell, PrimaryAttribute = "WIL", IsMagic = true,
            Untrained = 7, Trained = 4, Power = settings
        });

        var table = Tables.GetBlank();
        table.Name = "Keep";
        table.GameMasterId = 42;
        table.Status = TableStatus.Active;
        table.StartTimeSeconds = Start;
        table = await Tables.SaveTableAsync(table);
        _tableId = table.Id;

        return await CharacterAsync("Alia", 42, ("Fire Mana", 5), ("Bolt", 3));
    }

    private async Task<CharacterEdit> CharacterAsync(string name, int playerId, params (string Skill, int Level)[] skills)
    {
        var character = Characters.Create(playerId);
        character.Name = name;
        foreach (var (skillName, level) in skills)
        {
            var skill = await character.Skills.AddSkillAsync(skillName, Services!.GetRequiredService<IDataPortal<Reference.SkillList>>(),
                Services!.GetRequiredService<IChildDataPortal<SkillEdit>>());
            skill.Level = level;
        }
        character = await character.SaveAsync();
        await Tables.AddCharacterToTableAsync(new TableCharacter { TableId = _tableId, CharacterId = character.Id, PlayerId = playerId, CharacterName = name });
        character = await Characters.FetchAsync(character.Id);
        character.ActionPoints.Available = 6;
        return await character.SaveAsync();
    }

    private int BoltAS(CharacterEdit caster) => PowerCasting.Find(caster, "bolt")!.Skill.AbilityScore;

    /// <summary>Queues the cast's 4dF+ so that its total (the AV) is <paramref name="total"/>.</summary>
    private void CastTotal(CharacterEdit caster, int total) => _dice.Queue4dFPlusResults(total - BoltAS(caster));

    private static CastRequest Bolt(int? targetId) => new()
    {
        SkillId = "bolt",
        TargetId = targetId,
        Cost = ActionCost.For(ActionCostType.TwoAP)
    };

    private static TargetingDefenderData Passive(int dodgeAS) => new() { DefenseType = DefenseType.Passive, DodgeAS = dodgeAS };

    // ----- casting -----

    [TestMethod]
    public async Task Cast_AttackSucceeds_StartsAnExchangeConfirmedWithTheCastsTotal()
    {
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Bolt(bo.Id));

        Assert.IsTrue(outcome.Succeeded);
        Assert.IsNotNull(outcome.InteractionId);
        StringAssert.Contains(outcome.Message, "Bo defends against AV 12");
        var interaction = Targeting.GetInteraction(outcome.InteractionId!.Value)!;
        Assert.IsTrue(interaction.AttackerConfirmed);
        Assert.AreEqual(TargetingActionType.PowerAttack, interaction.AttackerData.ActionType);
        Assert.AreEqual(12, interaction.AttackerData.PowerAttack!.AV);
        Assert.AreEqual(3, interaction.AttackerData.PowerAttack.DamageBonus);
        Assert.AreEqual(DamageType.Energy, interaction.AttackerData.DamageType);
        // Paid at the cast: the mana and the action, nothing more at the exchange
        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(3, alia.Pool(Fire)!.Current);
        Assert.AreEqual(4, alia.ActionPoints.Available);
    }

    [TestMethod]
    public async Task Cast_AttackHits_DamageAndEffectLandOnTheTarget()
    {
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);
        CastTotal(alia, 12);
        var id = (await Casting.CastAsync(alia.Id, Bolt(bo.Id))).InteractionId!.Value;

        var locked = await Payments.LockInDefenseAsync(Caller, id, Passive(dodgeAS: 5));
        Assert.IsTrue(locked.Confirmed);
        var hit = await Payments.ApplyHitAsync(Caller, id);

        Assert.IsNotNull(hit.Outcome);
        Assert.IsTrue(hit.Outcome!.Applied);
        CollectionAssert.Contains(hit.Outcome.EffectsApplied.ToList(), "Scorched");
        bo = await Characters.FetchAsync(bo.Id);
        var scorched = bo.Effects.Single(e => e.Name == "Scorched");
        Assert.AreEqual("Alia", scorched.Source);
        Assert.IsTrue(bo.Fatigue.PendingDamage + bo.Vitality.PendingDamage > 0, "the bolt's damage is pending");
        Assert.AreEqual(hit.Outcome.FatigueDamage, bo.Fatigue.PendingDamage);
    }

    [TestMethod]
    public async Task Cast_AttackMissed_NothingLands()
    {
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);
        CastTotal(alia, 9);
        var id = (await Casting.CastAsync(alia.Id, Bolt(bo.Id))).InteractionId!.Value;

        await Payments.LockInDefenseAsync(Caller, id, Passive(dodgeAS: 14)); // TV 13 against AV 9
        var hit = await Payments.ApplyHitAsync(Caller, id);

        Assert.IsFalse(hit.Outcome!.Applied);
        bo = await Characters.FetchAsync(bo.Id);
        Assert.IsFalse(bo.Effects.Any(e => e.Name == "Scorched"));
        Assert.AreEqual(0, bo.Fatigue.PendingDamage);
    }

    [TestMethod]
    public async Task Cast_AttackFailsItsCastingTV_NoExchangeAndThePenalty()
    {
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);
        CastTotal(alia, 7); // TV 8

        var outcome = await Casting.CastAsync(alia.Id, Bolt(bo.Id));

        Assert.IsFalse(outcome.Succeeded);
        Assert.IsNull(outcome.InteractionId);
        Assert.IsNull(Targeting.GetActiveInteractionForDefender(bo.Id));
        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(3, alia.Pool(Fire)!.Current, "a failed cast still spends (decision 3)");
        Assert.IsTrue(alia.Effects.Any(e => e.Name == "Bolt failed"));
    }

    [TestMethod]
    public async Task Cast_EffectOnlyAttack_HitPutsTheEffectOnWithoutDamage()
    {
        var alia = await CasterAsync(p => p.Outcome.DamageType = null);
        var bo = await CharacterAsync("Bo", 43);
        CastTotal(alia, 12);
        var id = (await Casting.CastAsync(alia.Id, Bolt(bo.Id))).InteractionId!.Value;

        await Payments.LockInDefenseAsync(Caller, id, Passive(dodgeAS: 5));
        var hit = await Payments.ApplyHitAsync(Caller, id);

        Assert.AreEqual(0, hit.Outcome!.FatigueDamage + hit.Outcome.VitalityDamage);
        bo = await Characters.FetchAsync(bo.Id);
        Assert.IsTrue(bo.Effects.Any(e => e.Name == "Scorched"));
        Assert.AreEqual(0, bo.Fatigue.PendingDamage);
    }

    [TestMethod]
    public async Task Cast_XBuysDamage_AddedToTheBaseDamage()
    {
        var alia = await CasterAsync(p =>
        {
            p.VariableCost = true;
            p.Pump = new PowerPump { Buys = PowerPumpBuys.Damage };
        });
        var bo = await CharacterAsync("Bo", 43);
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Bolt(bo.Id) with { X = 2 });

        var data = Targeting.GetInteraction(outcome.InteractionId!.Value)!.AttackerData;
        Assert.AreEqual(5, data.PowerAttack!.DamageBonus);
        Assert.AreEqual(5, data.WeaponSVModifier);
    }

    [TestMethod]
    public async Task Cast_AttackRefusals()
    {
        var alia = await CasterAsync();

        StringAssert.Contains((await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() =>
            Casting.CastAsync(alia.Id, Bolt(null)))).Message, "pick its target");

        var bo = await CharacterAsync("Bo", 43);
        alia = await CasterAsync(p => p.Requirements = new PowerRequirements { Gestures = true, Vocals = true });
        bo = await CharacterAsync("Bo", 43);
        StringAssert.Contains((await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() =>
            Casting.CastAsync(alia.Id, Bolt(bo.Id) with { SkipGestures = true, SkipVocals = true }))).Message, "subtly");

        alia = await CasterAsync(p => p.Check.Kind = PowerCheckKind.None);
        bo = await CharacterAsync("Bo", 43);
        StringAssert.Contains((await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() =>
            Casting.CastAsync(alia.Id, Bolt(bo.Id)))).Message, "casting roll");

        alia = await CasterAsync(p => p.Lasting.Kind = PowerLastingKind.Sustained);
        bo = await CharacterAsync("Bo", 43);
        StringAssert.Contains((await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() =>
            Casting.CastAsync(alia.Id, Bolt(bo.Id)))).Message, "later stage");

        // Damage without an attack: its target would have no defense
        alia = await CasterAsync(p =>
        {
            p.Delivery.Kind = PowerDeliveryKind.Other;
            p.Check.Kind = PowerCheckKind.FixedTV;
            p.Outcome.EffectTemplateId = null;
        });
        bo = await CharacterAsync("Bo", 43);
        StringAssert.Contains((await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() =>
            Casting.CastAsync(alia.Id, Bolt(bo.Id)))).Message, "only an attack");
    }

    [TestMethod]
    public async Task Cast_OtherAgainstTargetDefense_IsAnAttack()
    {
        var alia = await CasterAsync(p => p.Delivery.Kind = PowerDeliveryKind.Other);
        var bo = await CharacterAsync("Bo", 43);
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Bolt(bo.Id));

        Assert.IsNotNull(outcome.InteractionId);
    }

    // ----- the exchange -----

    [TestMethod]
    public async Task Exchange_PowerAttackSide_CantBeLockedInOrUnlocked()
    {
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);
        CastTotal(alia, 12);
        var id = (await Casting.CastAsync(alia.Id, Bolt(bo.Id))).InteractionId!.Value;

        var unlocked = await Payments.UnlockAsync(id, ExchangeSide.Attacker);

        Assert.IsFalse(unlocked.Done);
        Assert.AreEqual(ExchangePayments.PowerAttackFixedMessage, unlocked.Message);
        Assert.IsTrue(Targeting.GetInteraction(id)!.AttackerConfirmed);
        // A page's stale update can't change or unconfirm it either
        await Targeting.UpdateAttackerDataAsync(id, new TargetingAttackerData { ActionType = TargetingActionType.MeleeAttack });
        Assert.AreEqual(TargetingActionType.PowerAttack, Targeting.GetInteraction(id)!.AttackerData.ActionType);
        Assert.IsTrue(Targeting.GetInteraction(id)!.AttackerConfirmed);
    }

    [TestMethod]
    public async Task Exchange_RoundEndsUndefended_ResolvesAgainstPassive()
    {
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);
        CastTotal(alia, 12);
        var id = (await Casting.CastAsync(alia.Id, Bolt(bo.Id))).InteractionId!.Value;

        await Payments.EndOfRoundAsync(Caller, _tableId);

        Assert.AreEqual(TargetingState.Resolved, Targeting.GetInteraction(id)!.State);
    }

    // ----- the resolver -----

    private static TargetingAttackerData PowerAttack(int av, bool damage = true, int bonus = 0) => new()
    {
        ActionType = TargetingActionType.PowerAttack,
        SkillName = "Bolt",
        WeaponName = "Bolt",
        DamageType = DamageType.Energy,
        WeaponSVModifier = bonus,
        WeaponDamageClass = 1,
        PowerAttack = new PowerAttackData { PowerName = "Bolt", AV = av, RollText = "Bolt", DealsDamage = damage, DamageBonus = bonus }
    };

    [TestMethod]
    [DataRow(DefenseType.Passive, 10, 9, true)]   // TV 9, SV 1
    [DataRow(DefenseType.Passive, 10, 12, false)] // TV 11, SV -1
    [DataRow(DefenseType.Parry, 10, 9, true)]     // a power can't be parried: passive TV 9 (not ParryAS 20)
    public void ResolvePowerAttack_AVIsTheCastsTotal(DefenseType defense, int av, int dodgeAS, bool hits)
    {
        var dice = new DeterministicDiceRoller().SetDefaults();
        var result = TargetingResolver.ResolvePowerAttack(PowerAttack(av),
            new TargetingDefenderData { DefenseType = defense, DodgeAS = dodgeAS, ParryAS = 20, DamageClass = 1 }, dice);

        Assert.AreEqual(av, result.AttackerAV);
        Assert.AreEqual(dodgeAS - 1, result.DefenderTV);
        Assert.AreEqual(hits, result.IsHit);
    }

    [TestMethod]
    public void ResolvePowerAttack_ActiveDodgeRolled()
    {
        var dice = new DeterministicDiceRoller().SetDefaults();
        dice.Queue4dFPlusResults(3);
        var result = TargetingResolver.ResolvePowerAttack(PowerAttack(12),
            new TargetingDefenderData { DefenseType = DefenseType.Dodge, DodgeAS = 8, DamageClass = 1 }, dice);

        Assert.AreEqual(11, result.DefenderTV);
        Assert.AreEqual(1, result.SuccessValue);
    }

    [TestMethod]
    public void ResolvePowerAttack_BonusAddsToTheDamage()
    {
        var plain = TargetingResolver.ResolvePowerAttack(PowerAttack(12),
            new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 11, DamageClass = 1 },
            new DeterministicDiceRoller().SetDefaults());
        var bonus = TargetingResolver.ResolvePowerAttack(PowerAttack(12, bonus: 4),
            new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 11, DamageClass = 1 },
            new DeterministicDiceRoller().SetDefaults());

        Assert.IsTrue(bonus.FATDamage + bonus.VITDamage > plain.FATDamage + plain.VITDamage);
    }

    [TestMethod]
    public void ResolvePowerAttack_EffectOnly_HitWithoutDamage()
    {
        var result = TargetingResolver.ResolvePowerAttack(PowerAttack(12, damage: false),
            new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 5, DamageClass = 1 },
            new DeterministicDiceRoller().SetDefaults());

        Assert.IsTrue(result.IsHit);
        Assert.AreEqual(0, result.FATDamage + result.VITDamage);
        Assert.IsFalse(result.FullyAbsorbed);
    }

    // ----- the map at resolution -----

    [TestMethod]
    [DataRow(3, 4, true)]  // out of Range 3
    [DataRow(3, 3, false)]
    public void MapResolution_PowerAttackOutOfItsRange_CalledOff(int range, int nowRange, bool calledOff)
    {
        var then = new MapTargetFacts { Known = true, Meters = 10, RangeValue = 2 };
        var data = PowerAttack(12);
        var attack = new TargetingAttackerData
        {
            ActionType = data.ActionType, WeaponName = "Bolt",
            PowerAttack = data.PowerAttack! with { Range = range }
        }.WithMap(then, null, null, fillRange: false, fillMoving: false, targetName: "Bo");
        var now = then with { Meters = 40, RangeValue = nowRange };

        var result = MapResolution.Apply(attack, Passive(8), now, false, false, "Alia", "Bo");

        Assert.AreEqual(calledOff, result?.CallOff != null);
        if (calledOff)
            StringAssert.Contains(result!.CallOff, "out of Bolt's reach");
    }

    [TestMethod]
    [DataRow(3, MapSeenLight.Dim, 1)]     // at range, as a ranged shot: dim +1
    [DataRow(3, MapSeenLight.Unseen, 4)]  // at range, unseen: +4
    [DataRow(0, MapSeenLight.Unseen, 2)]  // by touch, as a melee strike: unseen +2
    [DataRow(0, MapSeenLight.Dim, 0)]
    public void SuggestedLight_PowerAttack_AsMeleeByTouchAndRangedAtRange(int range, MapSeenLight light, int tv)
    {
        var data = PowerAttack(12);
        var attack = new TargetingAttackerData
        {
            ActionType = data.ActionType,
            PowerAttack = data.PowerAttack! with { Range = range }
        }.WithMap(new MapTargetFacts { Known = true, Meters = 1, RangeValue = 1, TargetLight = light }, null, null,
            fillRange: false, fillMoving: false, targetName: "Bo");

        Assert.AreEqual(tv, MapTargeting.SuggestedLight(attack).Value);
    }

    [TestMethod]
    public async Task Cast_AttackCarriesTheCastsGameTime()
    {
        var alia = await CasterAsync();
        var bo = await CharacterAsync("Bo", 43);
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Bolt(bo.Id));

        Assert.AreEqual(Start, Targeting.GetInteraction(outcome.InteractionId!.Value)!.AttackerData.PowerAttack!.CastAt);
    }

    // ----- resistance (stage 5b) -----

    // Bolt cast on someone else and resisted with WIL instead of defended
    private static void Resisted(PowerSettings p)
    {
        p.Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Other, Range = 3 };
        p.Check = new PowerCheck { Kind = PowerCheckKind.TargetResistance, TV = 8, ResistWith = "WIL" };
    }

    private async Task<int> ResistASAsync(int characterId) =>
        PowerResistance.AbilityScore(await Characters.FetchAsync(characterId), "WIL").AbilityScore;

    [TestMethod]
    public void IsResisted_OnlyAnAttackAgainstTheTargetsResistance()
    {
        var settings = new PowerSettings();
        Resisted(settings);
        Assert.IsTrue(PowerCasting.IsAttack(settings));
        Assert.IsTrue(PowerCasting.IsResisted(settings));

        settings.Check.Kind = PowerCheckKind.TargetDefense;
        Assert.IsFalse(PowerCasting.IsResisted(settings));

        settings.Check.Kind = PowerCheckKind.TargetResistance;
        settings.Delivery.Kind = PowerDeliveryKind.Self;
        Assert.IsFalse(PowerCasting.IsAttack(settings));
        Assert.IsFalse(PowerCasting.IsResisted(settings));
    }

    [TestMethod]
    public async Task Cast_ResistedOnSelf_OrWithoutWhatItIsResistedWith_Refused()
    {
        var alia = await CasterAsync(p =>
        {
            Resisted(p);
            p.Delivery.Kind = PowerDeliveryKind.Self;
        });
        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Bolt(null)));
        StringAssert.Contains(ex.Message, "only a power cast on someone else");

        alia = await CasterAsync(p =>
        {
            Resisted(p);
            p.Check.ResistWith = " ";
        });
        var bo = await CharacterAsync("Bo", 43);
        ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Bolt(bo.Id)));
        StringAssert.Contains(ex.Message, "doesn't say with what");
    }

    [TestMethod]
    public async Task Cast_Resisted_StartsAnExchangeTheTargetResists()
    {
        var alia = await CasterAsync(Resisted);
        var bo = await CharacterAsync("Bo", 43);
        CastTotal(alia, 12);

        var outcome = await Casting.CastAsync(alia.Id, Bolt(bo.Id));

        StringAssert.Contains(outcome.Message, "Bo resists with WIL against AV 12");
        var cast = Targeting.GetInteraction(outcome.InteractionId!.Value)!.AttackerData.PowerAttack!;
        Assert.IsTrue(cast.IsResisted);
        Assert.AreEqual("WIL", cast.ResistWith);
        Assert.AreEqual("Scorched", cast.EffectName, "the target is told what it puts on them");
    }

    [TestMethod]
    public async Task Exchange_Resisted_LockedInAsAFreeResistanceRoll()
    {
        var alia = await CasterAsync(Resisted);
        var bo = await CharacterAsync("Bo", 43);
        CastTotal(alia, 30); // nothing resists it: the exchange resolves as a hit
        var id = (await Casting.CastAsync(alia.Id, Bolt(bo.Id))).InteractionId!.Value;
        var apBefore = (await Characters.FetchAsync(bo.Id)).ActionPoints.Available;
        // Bo's WIL as it stands at the lock-in, which the resistance is read from. Read now: the exchange resolves as a hit
        // at the lock-in and its wounds (which lower ability scores) land in the background, so reading it afterwards races
        var resistAS = await ResistASAsync(bo.Id);

        // Whatever is chosen (an active dodge with a boost), it's a resistance roll: free, not an action
        var locked = await Payments.LockInDefenseAsync(Caller, id,
            new TargetingDefenderData { DefenseType = DefenseType.Dodge, DodgeAS = 5, APBoost = 1, DefenseCostType = ActionCostType.TwoAP });

        Assert.IsTrue(locked.Confirmed);
        var defense = Targeting.GetInteraction(id)!.DefenderData!;
        Assert.AreEqual(DefenseType.Passive, defense.DefenseType);
        Assert.AreEqual(0, defense.APBoost);
        Assert.AreEqual(resistAS, defense.ResistAS);
        Assert.AreEqual("WIL", defense.ResistName);
        // Waits for the background hit (applied once: whichever gets the exchange first applies it), so what's read below is
        // Bo after the hit, every run
        var hit = await Payments.ApplyHitAsync(Caller, id);
        Assert.AreNotEqual(ResultStatus.Unavailable, hit.Status, "the hit was applied, here or in the background");
        bo = await Characters.FetchAsync(bo.Id);
        Assert.IsTrue(bo.Effects.Any(e => e.Name == "Scorched"), "the hit landed");
        // Read after the hit: its damage, wounds and Scorched don't touch AP, so any change here is the resistance charged
        Assert.AreEqual(apBefore, bo.ActionPoints.Available, "resisting costs nothing");
        Assert.AreEqual(0, bo.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    [DataRow(-2, true)] // resistance TV 10 against AV 12: SV 2
    [DataRow(1, false)] // TV 13
    public async Task Exchange_Resisted_TheResistanceRollIsTheTV(int overAV, bool takesHold)
    {
        var alia = await CasterAsync(Resisted);
        var bo = await CharacterAsync("Bo", 43);
        CastTotal(alia, 12);
        var id = (await Casting.CastAsync(alia.Id, Bolt(bo.Id))).InteractionId!.Value;
        var resistAS = await ResistASAsync(bo.Id);
        _dice.Queue4dFPlusResults(12 + overAV - resistAS);

        await Payments.LockInDefenseAsync(Caller, id, Passive(dodgeAS: 30)); // its dodge doesn't count
        var hit = await Payments.ApplyHitAsync(Caller, id);

        var resolution = Targeting.GetInteraction(id)!.Resolution!;
        Assert.AreEqual(12 + overAV, resolution.DefenderTV);
        Assert.AreEqual(takesHold, resolution.IsHit);
        StringAssert.Contains(resolution.DefenseBreakdown, "Resists with WIL");
        bo = await Characters.FetchAsync(bo.Id);
        Assert.AreEqual(takesHold, bo.Effects.Any(e => e.Name == "Scorched"));
        Assert.AreEqual(takesHold, hit.Outcome!.Applied);
    }

    [TestMethod]
    public async Task Exchange_ResistedUnanswered_RoundEndRollsTheResistance()
    {
        var alia = await CasterAsync(Resisted);
        var bo = await CharacterAsync("Bo", 43);
        CastTotal(alia, 12);
        var id = (await Casting.CastAsync(alia.Id, Bolt(bo.Id))).InteractionId!.Value;
        // Read before the round ends, which is when the resistance is read: the round end also applies a hit before it
        // returns, and a hit's wounds would lower it
        var resistAS = await ResistASAsync(bo.Id);

        await Payments.EndOfRoundAsync(Caller, _tableId);

        var interaction = Targeting.GetInteraction(id)!;
        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        Assert.AreEqual(resistAS, interaction.DefenderData!.ResistAS);
        StringAssert.Contains(interaction.Resolution!.DefenseBreakdown, "Resists with WIL");
    }

    [TestMethod]
    public void ResolvePowerAttack_Resisted_NoShieldNoLight()
    {
        var dice = new DeterministicDiceRoller().SetDefaults();
        dice.Queue4dFPlusResults(2);
        var attack = new TargetingAttackerData
        {
            ActionType = TargetingActionType.PowerAttack,
            SkillName = "Bolt",
            WeaponName = "Bolt",
            PowerAttack = new PowerAttackData { PowerName = "Bolt", AV = 8, RollText = "Bolt", ResistWith = "WIL" }
        };
        var result = TargetingResolver.ResolvePowerAttack(attack, new TargetingDefenderData
        {
            DefenseType = DefenseType.ShieldBlock, DodgeAS = 20, ShieldAS = 20, LightTV = 4, ResistAS = 5, ResistName = "WIL", DamageClass = 1
        }, dice);

        Assert.AreEqual(7, result.DefenderTV); // 5 + 2: no dodge, no light
        Assert.AreEqual(1, result.SuccessValue);
        Assert.IsNull(result.ShieldBlockRV);
        StringAssert.Contains(result.DefenseBreakdown, "Resists with WIL: 5 + 2 (roll) = TV 7");
    }

    [TestMethod]
    public void ResolvePowerAttack_ResistedMissed_SaysResisted()
    {
        var dice = new DeterministicDiceRoller().SetDefaults();
        dice.Queue4dFPlusResults(4);
        var attack = new TargetingAttackerData
        {
            ActionType = TargetingActionType.PowerAttack,
            PowerAttack = new PowerAttackData { PowerName = "Bolt", AV = 8, RollText = "Bolt", ResistWith = "WIL" }
        };
        var result = TargetingResolver.ResolvePowerAttack(attack, new TargetingDefenderData { ResistAS = 5, DamageClass = 1 }, dice);

        Assert.IsFalse(result.IsHit);
        Assert.AreEqual("Bolt is resisted.", result.AttackerNarrative);
    }

    [TestMethod]
    public async Task Cast_ResistedWithSomethingUnknown_Refused()
    {
        var alia = await CasterAsync(p =>
        {
            Resisted(p);
            p.Check.ResistWith = "Mental Fortitud";
        });
        var bo = await CharacterAsync("Bo", 43);

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.CastAsync(alia.Id, Bolt(bo.Id)));

        StringAssert.Contains(ex.Message, "no attribute or skill");
        Assert.IsFalse(PowerResistance.IsKnown("Mental Fortitud", []));
        Assert.IsTrue(PowerResistance.IsKnown(" wil ", []));
        Assert.IsTrue(PowerResistance.IsKnown("bolt", [new Skill { Id = "bolt", Name = "Bolt" }]));
    }

    [TestMethod]
    [DataRow(false, true)] // dim light now: +1 TV against a dodge
    [DataRow(true, false)] // a resistance roll isn't dodged: the light doesn't count
    public void MapResolution_LightNow_CountsOnlyWhenNotResisted(bool resisted, bool changes)
    {
        var then = new MapTargetFacts { Known = true, CanSee = true, Meters = 10, RangeValue = 2, TargetLight = MapSeenLight.Bright };
        var data = PowerAttack(12);
        var attack = new TargetingAttackerData
        {
            ActionType = data.ActionType, WeaponName = "Bolt",
            PowerAttack = data.PowerAttack! with { Range = 3, ResistWith = resisted ? "WIL" : null }
        }.WithMap(then, null, null, fillRange: false, fillMoving: false, targetName: "Bo");

        var check = MapResolution.Apply(attack, new TargetingDefenderData { ResistAS = 5, DodgeAS = 8 },
            then with { TargetLight = MapSeenLight.Dim }, false, false, "Alia", "Bo");

        Assert.AreEqual(changes, check?.Changes.Count > 0);
    }

    [TestMethod]
    public async Task PowerResistance_AttributeOrSkill()
    {
        await CasterAsync();
        var bo = await CharacterAsync("Bo", 43, ("Fire Mana", 4));
        bo = await Characters.FetchAsync(bo.Id);

        var (wil, wilName) = PowerResistance.AbilityScore(bo, "wil");
        Assert.AreEqual(ActionAbilityScore.ForAttribute(bo, "WIL"), wil);
        Assert.AreEqual("WIL", wilName);

        var (mana, manaName) = PowerResistance.AbilityScore(bo, "Fire Mana");
        Assert.AreEqual(SkillLookup.Resolve(bo, "Fire Mana")!.AbilityScore, mana);
        Assert.AreEqual("Fire Mana", manaName);

        Assert.AreEqual((0, "Nothing Known"), PowerResistance.AbilityScore(bo, "Nothing Known"));
    }
}
