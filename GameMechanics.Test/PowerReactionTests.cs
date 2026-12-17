using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects;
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
/// Reactions (design/POWERS.md "Built (stage 5e)", decisions 33 and 38): an instant with a roll cast as the defense in a
/// targeted exchange (its total the TV, paid as a cast, never refunded), or to counter someone else's power while it
/// waits (an offer, a power attack): its total at least the countered cast's stops it, and both stay spent.
/// </summary>
[TestClass]
public class PowerReactionTests : TestBase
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
    private PowerCounterService Counters => Services!.GetRequiredService<PowerCounterService>();
    private PowerOfferTracker Offers => Services!.GetRequiredService<PowerOfferTracker>();
    private ExchangePayments Payments => Services!.GetRequiredService<ExchangePayments>();
    private ITargetingInteractionManager Targeting => Services!.GetRequiredService<ITargetingInteractionManager>();
    private System.Security.Principal.IPrincipal Caller => Services!.GetRequiredService<ApplicationContext>().User;

    private Guid _tableId;

    /// <summary>
    /// A table; the effect templates "Scorched" (a debuff) and "Blessed" (a buff); the powers "Bolt" (an attack, Range 3,
    /// 2 fire mana, Energy damage), "Bless" (on someone else, TV 6, Blessed), "Ward" (an instant, TV 7, 1 fire mana, as
    /// <paramref name="ward"/> changes it) and "Fireball" (a sorcery, TV 7); and the caster Alia (player 42) with Bolt 3
    /// and Bless 3.
    /// </summary>
    private async Task<CharacterEdit> SetUpAsync(Action<PowerSettings>? ward = null)
    {
        InitServices();
        var templates = Services!.GetRequiredService<IEffectTemplateDal>();
        var scorched = await templates.SaveTemplateAsync(new EffectTemplateDto
        {
            Name = "Scorched", EffectType = EffectType.Debuff, DurationType = DurationType.Rounds, DefaultDurationValue = 3,
            StateJson = new EffectState().Serialize()
        });
        var blessed = await templates.SaveTemplateAsync(new EffectTemplateDto
        {
            Name = "Blessed", EffectType = EffectType.Buff, DurationType = DurationType.Rounds, DefaultDurationValue = 3,
            StateJson = new EffectState().Serialize()
        });
        var skills = Services!.GetRequiredService<ISkillDal>();
        await skills.SaveSkillAsync(Power("bolt", "Bolt", new PowerSettings
        {
            PoolCosts = [new PowerPoolCost { Pool = Fire, Amount = 2 }],
            Check = new PowerCheck { Kind = PowerCheckKind.TargetDefense, TV = 8 },
            Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Attack, Range = 3 },
            Outcome = new PowerOutcome { DamageType = "Energy", BaseDamage = 3, EffectTemplateId = scorched.Id }
        }));
        await skills.SaveSkillAsync(Power("bless", "Bless", new PowerSettings
        {
            Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 6 },
            Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Other, Range = 3 },
            Outcome = new PowerOutcome { EffectTemplateId = blessed.Id },
            Lasting = new PowerLasting { Kind = PowerLastingKind.Duration }
        }));
        var wardSettings = new PowerSettings
        {
            Speed = PowerSpeed.Instant,
            PoolCosts = [new PowerPoolCost { Pool = Fire, Amount = 1 }],
            Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 7 },
            Outcome = new PowerOutcome { EffectTemplateId = blessed.Id }
        };
        ward?.Invoke(wardSettings);
        await skills.SaveSkillAsync(Power("ward", "Ward", wardSettings));
        await skills.SaveSkillAsync(Power("fireball", "Fireball", new PowerSettings
        {
            Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 7 },
            Outcome = new PowerOutcome { EffectTemplateId = blessed.Id }
        }));

        var table = Tables.GetBlank();
        table.Name = "Keep";
        table.GameMasterId = 42;
        table.Status = TableStatus.Active;
        table.StartTimeSeconds = Start;
        table = await Tables.SaveTableAsync(table);
        _tableId = table.Id;

        return await CharacterAsync("Alia", 42, ("Fire Mana", 5), ("Bolt", 3), ("Bless", 3));
    }

    private static Skill Power(string id, string name, PowerSettings settings) => new()
    {
        Id = id, Name = name, Category = SkillCategory.Spell, PrimaryAttribute = "WIL", IsMagic = true,
        Untrained = 7, Trained = 4, Power = settings
    };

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

    /// <summary>A warder with Fire Mana 5 and Ward 3.</summary>
    private Task<CharacterEdit> WarderAsync(string name = "Bo", int playerId = 43) =>
        // By id, not the name "Fireball": the starter spells (migration 32) seed a skill of that name too, and
        // this fixture adds its own "Fireball" after the migration has run - the migration's name check cannot
        // see it - so the database holds two skills of that name and only the id picks this one.
        CharacterAsync(name, playerId, ("Fire Mana", 5), ("Ward", 3), ("fireball", 3));

    private static int AS(CharacterEdit character, string skillId) => PowerCasting.Find(character, skillId)!.Skill.AbilityScore;

    /// <summary>Queues the next 4dF+ so that <paramref name="skillId"/>'s roll totals <paramref name="total"/>.</summary>
    private void Total(CharacterEdit character, string skillId, int total) => _dice.Queue4dFPlusResults(total - AS(character, skillId));

    private static CastRequest Cast(string skillId, int? targetId = null) => new()
    {
        SkillId = skillId,
        TargetId = targetId,
        Cost = ActionCost.For(ActionCostType.TwoAP)
    };

    private static TargetingDefenderData WardDefense(string skillId = "ward", string? anySchool = null) => new()
    {
        DefenseType = DefenseType.Power,
        DodgeAS = 5,
        DamageClass = 1,
        Reaction = Cast(skillId) with { AnySchool = anySchool }
    };

    private async Task<Guid> BoltAsync(CharacterEdit alia, int targetId, int total)
    {
        Total(alia, "bolt", total);
        return (await Casting.CastAsync(alia.Id, Cast("bolt", targetId))).InteractionId!.Value;
    }

    // ----- what can react -----

    [TestMethod]
    public async Task Instants_OnlyInstantsWithARoll()
    {
        await SetUpAsync();
        var bo = await WarderAsync();

        CollectionAssert.AreEqual(new[] { "Ward" }, PowerReactions.Instants(bo).Select(p => p.Name).ToArray());
        var options = DefenseOptions.For(bo);
        CollectionAssert.Contains(options.GetAvailable(TargetingActionType.PowerAttack).ToList(), DefenseType.Power);
        CollectionAssert.DoesNotContain(options.GetAvailable(TargetingActionType.Medical).ToList(), DefenseType.Power);
        CollectionAssert.DoesNotContain(options.AgainstUnseenAttacker().GetAvailable(TargetingActionType.MeleeAttack).ToList(),
            DefenseType.Power);
    }

    [TestMethod]
    public async Task Instants_NoRoll_NotAReaction()
    {
        await SetUpAsync(w => w.Check.Kind = PowerCheckKind.None);
        var bo = await WarderAsync();

        Assert.AreEqual(0, PowerReactions.Instants(bo).Count);
        Assert.IsFalse(DefenseOptions.For(bo).GetAvailable(TargetingActionType.MeleeAttack).Contains(DefenseType.Power));
    }

    [TestMethod]
    public async Task Validate_PowerDefense_NeedsTheInstantAndNoDefenseBoost()
    {
        await SetUpAsync();
        var bo = await WarderAsync();
        var options = DefenseOptions.For(bo);

        Assert.IsNotNull(options.Validate(new DefenseChoices { DefenseType = DefenseType.Power }, TargetingActionType.MeleeAttack));
        Assert.IsNotNull(options.Validate(new DefenseChoices { DefenseType = DefenseType.Power, Reaction = Cast("fireball") },
            TargetingActionType.MeleeAttack));
        Assert.IsNotNull(options.Validate(new DefenseChoices { DefenseType = DefenseType.Power, Reaction = Cast("ward"), APBoost = 1 },
            TargetingActionType.MeleeAttack));
        Assert.IsNull(options.Validate(new DefenseChoices { DefenseType = DefenseType.Power, Reaction = Cast("ward") },
            TargetingActionType.MeleeAttack));
        var built = options.Build(new DefenseChoices { DefenseType = DefenseType.Power, Reaction = Cast("ward") });
        Assert.AreEqual("ward", built.Reaction!.SkillId);
        Assert.IsNull(CombatService.GetDefenseCost(built), "paid as its cast, not as a defense");
    }

    // ----- as a defense -----

    [TestMethod]
    public async Task LockInDefense_Instant_CastsAndItsTotalIsTheTV()
    {
        var alia = await SetUpAsync();
        var bo = await WarderAsync();
        var id = await BoltAsync(alia, bo.Id, 12);
        Total(bo, "ward", 13);

        var locked = await Payments.LockInDefenseAsync(Caller, id, WardDefense());

        Assert.IsTrue(locked.Confirmed, locked.Message);
        Assert.IsFalse(locked.Paid, "nothing to refund: it was cast");
        var interaction = Targeting.GetInteraction(id)!;
        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        Assert.AreEqual(13, interaction.Resolution!.DefenderTV);
        Assert.IsFalse(interaction.Resolution.IsHit);
        StringAssert.Contains(interaction.Resolution.DefenseBreakdown, "Casts Ward");
        bo = await Characters.FetchAsync(bo.Id);
        Assert.AreEqual(4, bo.Pool(Fire)!.Current, "the instant's mana");
        Assert.AreEqual(4, bo.ActionPoints.Available, "the cast's action, 2 AP");
        Assert.IsFalse(bo.Effects.Any(e => e.Name == "Blessed"), "nothing of a reaction's outcome lands");
    }

    [TestMethod]
    public async Task LockInDefense_InstantFailsItsOwnTV_TotalStillDefendsAndThePenalty()
    {
        var alia = await SetUpAsync();
        var bo = await WarderAsync();
        var id = await BoltAsync(alia, bo.Id, 12);
        Total(bo, "ward", 6); // its own TV 7

        var locked = await Payments.LockInDefenseAsync(Caller, id, WardDefense());

        Assert.IsTrue(locked.Confirmed);
        var interaction = Targeting.GetInteraction(id)!;
        Assert.AreEqual(6, interaction.Resolution!.DefenderTV);
        Assert.IsTrue(interaction.Resolution.IsHit);
        bo = await Characters.FetchAsync(bo.Id);
        Assert.IsTrue(bo.Effects.Any(e => e.Name == "Ward failed"), "a failed cast's penalty");
    }

    [TestMethod]
    public async Task LockInDefense_CallerSendsARoll_TheServersStands()
    {
        var alia = await SetUpAsync();
        var bo = await WarderAsync();
        var id = await BoltAsync(alia, bo.Id, 12);
        Total(bo, "ward", 9);
        var defense = WardDefense();
        defense.ReactionCast = new ReactionRoll("ward", "Ward", 30, "made up", true, []);

        await Payments.LockInDefenseAsync(Caller, id, defense);

        Assert.AreEqual(9, Targeting.GetInteraction(id)!.Resolution!.DefenderTV);
    }

    [TestMethod]
    public async Task LockInDefense_Sorcery_RefusedAndNothingPaid()
    {
        var alia = await SetUpAsync();
        var bo = await WarderAsync();
        var id = await BoltAsync(alia, bo.Id, 12);

        var locked = await Payments.LockInDefenseAsync(Caller, id, WardDefense("fireball"));

        Assert.AreEqual(LockInStatus.Refused, locked.Status);
        StringAssert.Contains(locked.Message, "isn't an instant");
        bo = await Characters.FetchAsync(bo.Id);
        Assert.AreEqual(6, bo.ActionPoints.Available);
        Assert.AreEqual(5, bo.Pool(Fire)!.Current);
    }

    [TestMethod]
    public async Task LockInDefense_NotEnoughMana_RefusedAndNothingPaid()
    {
        var alia = await SetUpAsync(w => w.PoolCosts[0].Amount = 9);
        var bo = await WarderAsync();
        var id = await BoltAsync(alia, bo.Id, 12);

        var locked = await Payments.LockInDefenseAsync(Caller, id, WardDefense());

        Assert.AreEqual(LockInStatus.Refused, locked.Status);
        bo = await Characters.FetchAsync(bo.Id);
        Assert.AreEqual(6, bo.ActionPoints.Available);
    }

    // ----- the any-one-school mana in a reaction (decision 51, {M}) -----

    [TestMethod]
    public async Task LockInDefense_InstantWithAnySchoolMana_PaidFromTheChosenSchool()
    {
        var alia = await SetUpAsync(w => w.PoolCosts = [new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 2 }]);
        var bo = await CharacterAsync("Bo", 43, ("Fire Mana", 5), ("Water Mana", 2), ("Ward", 3), ("fireball", 3));
        var id = await BoltAsync(alia, bo.Id, 12);
        Total(bo, "ward", 13);

        var locked = await Payments.LockInDefenseAsync(Caller, id, WardDefense(anySchool: "water"));

        Assert.IsTrue(locked.Confirmed, locked.Message);
        bo = await Characters.FetchAsync(bo.Id);
        Assert.AreEqual(0, bo.Pool(PowerPools.Mana("water"))!.Current, "the 2 came from Water Mana, as the defense's cast chose");
        Assert.AreEqual(5, bo.Pool(Fire)!.Current, "Fire Mana untouched");
    }

    [TestMethod]
    public async Task React_AnySchoolMana_TheOnlySchoolThatCanPayIsChosen()
    {
        var alia = await SetUpAsync(w => w.PoolCosts = [new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 3 }]);
        var bo = await CharacterAsync("Bo", 43, ("Fire Mana", 5), ("Water Mana", 2), ("Ward", 3), ("fireball", 3));
        Total(bo, "ward", 13);

        var roll = await Casting.ReactAsync(bo, Cast("ward"));
        // ReactAsync changes the caster in memory; its caller saves it
        bo = await bo.SaveAsync();

        Assert.IsTrue(roll.Succeeded);
        bo = await Characters.FetchAsync(bo.Id);
        Assert.AreEqual(2, bo.Pool(Fire)!.Current, "the 3 came from Fire Mana, the only pool that holds it");
        Assert.AreEqual(2, bo.Pool(PowerPools.Mana("water"))!.Current, "Water Mana untouched");
    }

    [TestMethod]
    public async Task React_AnySchoolMana_MoreThanOneSchoolCanPay_RefusedAskingWhich()
    {
        var alia = await SetUpAsync(w => w.PoolCosts = [new PowerPoolCost { Pool = PowerPools.AnyMana, Amount = 2 }]);
        var bo = await CharacterAsync("Bo", 43, ("Fire Mana", 5), ("Water Mana", 2), ("Ward", 3), ("fireball", 3));

        var ex = await Assert.ThrowsExactlyAsync<PowerCastRefusedException>(() => Casting.ReactAsync(bo, Cast("ward")));

        StringAssert.Contains(ex.Message, "Ward takes 2 mana of any one school: which school pays it?");
        bo = await Characters.FetchAsync(bo.Id);
        Assert.AreEqual(5, bo.Pool(Fire)!.Current, "nothing is paid");
        Assert.AreEqual(6, bo.ActionPoints.Available, "and nothing counted");
    }

    [TestMethod]
    public async Task LockInDefense_AgainstAResistedPower_ResistsAndCastsNothing()
    {
        var alia = await SetUpAsync();
        // Bolt resisted with WIL instead of defended against
        var skills = Services!.GetRequiredService<ISkillDal>();
        var bolt = (await skills.GetAllSkillsAsync()).Single(s => s.Id == "bolt");
        bolt.Power!.Check = new PowerCheck { Kind = PowerCheckKind.TargetResistance, TV = 8, ResistWith = "WIL" };
        await skills.SaveSkillAsync(bolt);
        alia = await Characters.FetchAsync(alia.Id);
        var bo = await WarderAsync();
        var id = await BoltAsync(alia, bo.Id, 12);

        var locked = await Payments.LockInDefenseAsync(Caller, id, WardDefense());

        Assert.IsTrue(locked.Confirmed);
        Assert.AreEqual(DefenseType.Passive, Targeting.GetInteraction(id)!.DefenderData!.DefenseType);
        bo = await Characters.FetchAsync(bo.Id);
        Assert.AreEqual(5, bo.Pool(Fire)!.Current, "resisting isn't a defense: nothing cast");
    }

    [TestMethod]
    public async Task LockInDefense_AttackNotLockedIn_RefusedAndNothingPaid()
    {
        var alia = await SetUpAsync();
        var bo = await WarderAsync();
        var (interaction, _) = await Targeting.StartInteractionAsync(_tableId, alia.Id, "Alia", bo.Id, "Bo",
            new TargetingAttackerData { ActionType = TargetingActionType.MeleeAttack, SkillAS = 5, WeaponName = "Fist" });

        var locked = await Payments.LockInDefenseAsync(Caller, interaction.InteractionId, WardDefense());

        Assert.AreEqual(LockInStatus.Refused, locked.Status);
        StringAssert.Contains(locked.Message, "once the attack is locked in");
        bo = await Characters.FetchAsync(bo.Id);
        Assert.AreEqual(5, bo.Pool(Fire)!.Current);
    }

    [TestMethod]
    public async Task LockInDefense_UndodgeableRangedAttack_Refused()
    {
        var alia = await SetUpAsync();
        var bo = await WarderAsync();
        var (interaction, _) = await Targeting.StartInteractionAsync(_tableId, alia.Id, "Alia", bo.Id, "Bo",
            new TargetingAttackerData { ActionType = TargetingActionType.RangedAttack, IsDodgeable = false, WeaponName = "Gun" });

        var locked = await Payments.LockInDefenseAsync(Caller, interaction.InteractionId, WardDefense());

        Assert.AreEqual(LockInStatus.Refused, locked.Status);
        StringAssert.Contains(locked.Message, "can't be dodged");
    }

    [TestMethod]
    public async Task UnlockDefense_ConfirmedInstant_CantBeUnlockedOrReplaced()
    {
        var alia = await SetUpAsync();
        var bo = await WarderAsync();
        var (interaction, _) = await Targeting.StartInteractionAsync(_tableId, alia.Id, "Alia", bo.Id, "Bo",
            new TargetingAttackerData { ActionType = TargetingActionType.MeleeAttack, SkillAS = 5, WeaponName = "Fist" });
        var defense = WardDefense();
        defense.ReactionCast = new ReactionRoll("ward", "Ward", 10, "Ward", true, []);
        await Targeting.UpdateDefenderDataAsync(interaction.InteractionId, defense, isConfirmed: true);

        var unlocked = await Payments.UnlockAsync(interaction.InteractionId, ExchangeSide.Defender);

        Assert.IsFalse(unlocked.Done);
        Assert.AreEqual(ExchangePayments.PowerDefenseFixedMessage, unlocked.Message);
        Assert.IsTrue(Targeting.GetInteraction(interaction.InteractionId)!.DefenderConfirmed);
        // A page's stale update doesn't change it either
        await Targeting.UpdateDefenderDataAsync(interaction.InteractionId, new TargetingDefenderData { DefenseType = DefenseType.Passive });
        Assert.AreEqual(DefenseType.Power, Targeting.GetInteraction(interaction.InteractionId)!.DefenderData!.DefenseType);
    }

    [TestMethod]
    public void BoostMatchesCost_OnlyAPaidBoost()
    {
        Assert.IsTrue(PowerCasting.BoostMatchesCost(Cast("ward")));
        Assert.IsTrue(PowerCasting.BoostMatchesCost(Cast("ward") with { Cost = ActionCost.For(ActionCostType.OneAPOneFat, 1, 1), Boost = 2 }));
        Assert.IsFalse(PowerCasting.BoostMatchesCost(Cast("ward") with { Boost = 5 }));
        Assert.IsFalse(PowerCasting.BoostMatchesCost(Cast("ward") with { Cost = new ActionCost(0, 0) }));
    }

    [TestMethod]
    public async Task LockInDefense_UnpaidBoost_Refused()
    {
        var alia = await SetUpAsync();
        var bo = await WarderAsync();
        var id = await BoltAsync(alia, bo.Id, 12);
        var defense = new TargetingDefenderData
        {
            DefenseType = DefenseType.Power, DodgeAS = 5, DamageClass = 1, Reaction = Cast("ward") with { Boost = 10 }
        };

        var locked = await Payments.LockInDefenseAsync(Caller, id, defense);

        Assert.AreEqual(LockInStatus.Refused, locked.Status);
    }

    [TestMethod]
    public void ResolveMelee_PowerDefense_TotalPlusLight()
    {
        var dice = new DeterministicDiceRoller().SetDefaults();
        var result = TargetingResolver.ResolveMeleeAttack(
            new TargetingAttackerData { ActionType = TargetingActionType.MeleeAttack, SkillAS = 10, WeaponName = "Sword", WeaponDamageClass = 1 },
            new TargetingDefenderData
            {
                DefenseType = DefenseType.Power, DodgeAS = 5, DamageClass = 1, LightTV = 2,
                ReactionCast = new ReactionRoll("ward", "Ward", 9, "Ward 7 + 2 = 9 vs TV 7, SV +2", true, [])
            }, dice);

        Assert.AreEqual(11, result.DefenderTV);
    }

    // ----- counters -----

    private async Task<Guid> BlessAsync(CharacterEdit alia, int targetId, int total)
    {
        Total(alia, "bless", total);
        return (await Casting.CastAsync(alia.Id, Cast("bless", targetId))).OfferId!.Value;
    }

    [TestMethod]
    public async Task Counterable_ListsOffersAndPowerAttacksOfOthers()
    {
        var alia = await SetUpAsync();
        var bo = await WarderAsync();
        var cy = await WarderAsync("Cy", 44);
        var offerId = await BlessAsync(alia, bo.Id, 9);
        var attackId = await BoltAsync(alia, bo.Id, 12);

        var forCy = await Counters.CounterableAsync(cy.Id);
        var forAlia = await Counters.CounterableAsync(alia.Id);

        CollectionAssert.AreEquivalent(new[] { offerId, attackId }, forCy.Select(c => c.Id).ToArray());
        Assert.AreEqual(0, forAlia.Count, "not one's own");
    }

    [TestMethod]
    public async Task Counter_Offer_AtLeastItsTotal_Withdrawn()
    {
        var alia = await SetUpAsync();
        var bo = await WarderAsync();
        var cy = await WarderAsync("Cy", 44);
        var offerId = await BlessAsync(alia, bo.Id, 9);
        Total(cy, "ward", 9);

        var outcome = await Counters.CounterAsync(cy.Id, CounterableKind.Offer, offerId, Cast("ward"));

        Assert.IsTrue(outcome.Cast, outcome.Message);
        Assert.IsTrue(outcome.Stopped);
        StringAssert.Contains(outcome.Message, "9 against 9");
        Assert.IsNull(Offers.Get(offerId));
        cy = await Characters.FetchAsync(cy.Id);
        Assert.AreEqual(4, cy.Pool(Fire)!.Current);
        Assert.AreEqual(4, cy.ActionPoints.Available);
        bo = await Characters.FetchAsync(bo.Id);
        Assert.IsFalse(bo.Effects.Any(e => e.Name == "Blessed"));
    }

    [TestMethod]
    public async Task Counter_Offer_LowerTotal_GoesOn()
    {
        var alia = await SetUpAsync();
        var bo = await WarderAsync();
        var cy = await WarderAsync("Cy", 44);
        var offerId = await BlessAsync(alia, bo.Id, 9);
        Total(cy, "ward", 8);

        var outcome = await Counters.CounterAsync(cy.Id, CounterableKind.Offer, offerId, Cast("ward"));

        Assert.IsTrue(outcome.Cast);
        Assert.IsFalse(outcome.Stopped);
        Assert.IsNotNull(Offers.Get(offerId));
        cy = await Characters.FetchAsync(cy.Id);
        Assert.AreEqual(4, cy.Pool(Fire)!.Current, "a counter stays spent");
    }

    [TestMethod]
    public async Task Counter_PowerAttack_Stopped_ExchangeCalledOff()
    {
        var alia = await SetUpAsync();
        var bo = await WarderAsync();
        var cy = await WarderAsync("Cy", 44);
        var attackId = await BoltAsync(alia, bo.Id, 12);
        Total(cy, "ward", 12);

        var outcome = await Counters.CounterAsync(cy.Id, CounterableKind.Attack, attackId, Cast("ward"));

        Assert.IsTrue(outcome.Stopped, outcome.Message);
        Assert.AreEqual(TargetingState.Cancelled, Targeting.GetInteraction(attackId)!.State);
        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(3, alia.Pool(Fire)!.Current, "the countered cast stays spent");
    }

    [TestMethod]
    public async Task Counter_TargetCountersItsAttacker()
    {
        var alia = await SetUpAsync();
        var bo = await WarderAsync();
        var attackId = await BoltAsync(alia, bo.Id, 12);
        Total(bo, "ward", 13);

        var outcome = await Counters.CounterAsync(bo.Id, CounterableKind.Attack, attackId, Cast("ward"));

        Assert.IsTrue(outcome.Stopped);
    }

    [TestMethod]
    public async Task Counter_Refusals_NothingPaid()
    {
        var alia = await SetUpAsync();
        var bo = await WarderAsync();
        var offerId = await BlessAsync(alia, bo.Id, 9);

        // One's own cast
        var own = await Counters.CounterAsync(alia.Id, CounterableKind.Offer, offerId, Cast("bless"));
        Assert.IsFalse(own.Cast);
        // A sorcery
        var sorcery = await Counters.CounterAsync(bo.Id, CounterableKind.Offer, offerId, Cast("fireball"));
        Assert.IsFalse(sorcery.Cast);
        StringAssert.Contains(sorcery.Message, "isn't an instant");
        // X on a reaction
        var x = await Counters.CounterAsync(bo.Id, CounterableKind.Offer, offerId, Cast("ward") with { X = 1 });
        Assert.IsFalse(x.Cast);
        // Nothing waiting
        var gone = await Counters.CounterAsync(bo.Id, CounterableKind.Offer, Guid.NewGuid(), Cast("ward"));
        Assert.IsFalse(gone.Cast);

        bo = await Characters.FetchAsync(bo.Id);
        Assert.AreEqual(6, bo.ActionPoints.Available);
        Assert.AreEqual(5, bo.Pool(Fire)!.Current);
        Assert.IsNotNull(Offers.Get(offerId));
    }

    [TestMethod]
    public async Task Counter_SubtleCast_CantBeCountered()
    {
        var alia = await SetUpAsync();
        var skills = Services!.GetRequiredService<ISkillDal>();
        var bless = (await skills.GetAllSkillsAsync()).Single(s => s.Id == "bless");
        bless.Power!.Requirements = new PowerRequirements { Gestures = true, Vocals = true };
        await skills.SaveSkillAsync(bless);
        alia = await Characters.FetchAsync(alia.Id);
        var bo = await WarderAsync();
        Total(alia, "bless", 11);
        var offerId = (await Casting.CastAsync(alia.Id, Cast("bless", bo.Id) with { SkipGestures = true, SkipVocals = true })).OfferId!.Value;

        Assert.AreEqual(0, (await Counters.CounterableAsync(bo.Id)).Count);
        Assert.IsFalse((await Counters.CounterAsync(bo.Id, CounterableKind.Offer, offerId, Cast("ward"))).Cast);
    }
}
