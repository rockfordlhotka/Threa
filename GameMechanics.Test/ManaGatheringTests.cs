using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Effects.Behaviors;
using GameMechanics.GamePlay;
using GameMechanics.Powers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Gathering mana (design/POWERS.md "Built (stage 2b)"; Rocky 2026-12-13): the mana skill rolled once against TV 6 plus
/// the place's lean; a success brings its RVe in mana (up to the room in the pool), 1 a minute for 1 FAT each, while
/// the character concentrates. A failure spends a minute. Not in a fight.
/// </summary>
[TestClass]
public class ManaGatheringTests : TestBase
{
    private static readonly string Fire = PowerPools.Mana("fire");
    private readonly DeterministicDiceRoller _dice = new DeterministicDiceRoller().SetDefaults();

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddScoped<ManaGatheringService>();
    }

    private IDataPortal<CharacterEdit> Characters => Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
    private IChildDataPortal<EffectRecord> EffectPortal => Services!.GetRequiredService<IChildDataPortal<EffectRecord>>();

    /// <summary>A saved and fetched character with Fire Mana at <paramref name="level"/>, its pool at <paramref name="current"/>.</summary>
    private async Task<CharacterEdit> MageAsync(int level, int current = 0)
    {
        InitServices(seedData: false);
        var character = Characters.Create(42);
        character.Name = "Alia";
        // Played: a new pool starts empty
        character.RecordEvent(CharacterEventKind.FirstPlayed, 0, "Joined the Keep");
        var skill = await character.Skills.AddSkillAsync("Fire Mana", Services!.GetRequiredService<IDataPortal<Reference.SkillList>>(),
            Services!.GetRequiredService<IChildDataPortal<SkillEdit>>());
        skill.Level = level;
        character = await character.SaveAsync();
        character = await Characters.FetchAsync(character.Id);
        if (current > 0)
        {
            character.SetPool(Fire, current);
            character = await character.SaveAsync();
        }
        return character;
    }

    /// <summary>A 4dF+ roll that gives SV <paramref name="sv"/> against <paramref name="tv"/> for the mage's Fire Mana.</summary>
    private void RollFor(CharacterEdit mage, int sv, int tv = GameRules.ManaGatheringTV) =>
        _dice.Queue4dFPlusResults(tv + sv - ManaGathering.AbilityScore(mage, mage.Pool(Fire)!)!.Value);

    private void Rounds(CharacterEdit character, int count)
    {
        for (int i = 0; i < count; i++)
            character.EndOfRound(EffectPortal, _dice);
    }

    private static ManaGatheringPayload? Gathering(CharacterEdit character) => character.Effects
        .Where(e => e.EffectType == EffectType.Concentration)
        .Select(e => ConcentrationState.FromJson(e.BehaviorState))
        .Where(s => s?.ConcentrationType == ManaGathering.ConcentrationType)
        .Select(s => ManaGatheringPayload.FromJson(s!.DeferredActionPayload))
        .FirstOrDefault();

    [TestMethod]
    public async Task Start_Success_PlansItsRVeAndTakesAMinuteEach()
    {
        var mage = await MageAsync(5);
        RollFor(mage, sv: 4); // RVe 3

        var start = ManaGathering.Start(mage, Fire, lean: 0, inCombat: false, _dice, EffectPortal);

        Assert.AreEqual(4, start.SuccessValue);
        Assert.AreEqual(3, start.Planned);
        Assert.AreEqual(GameRules.ManaGatheringTV, start.TargetValue);
        StringAssert.Contains(start.Message, "3 mana over 3 minutes");
        var state = ConcentrationState.FromJson(mage.Effects.Single(e => e.EffectType == EffectType.Concentration).BehaviorState)!;
        Assert.AreEqual(3 * GameRules.RoundsPerMinute, state.TotalRequired);
        Assert.AreEqual(0, mage.Pool(Fire)!.Current, "nothing comes in until a minute has passed");
    }

    [TestMethod]
    public async Task Gathering_EachMinute_OneManaForOneFat()
    {
        var mage = await MageAsync(5);
        var fat = mage.Fatigue.Value;
        RollFor(mage, sv: 4); // RVe 3
        ManaGathering.Start(mage, Fire, 0, false, _dice, EffectPortal);

        Rounds(mage, GameRules.RoundsPerMinute - 1);
        Assert.AreEqual(0, mage.Pool(Fire)!.Current);
        Rounds(mage, 1);
        Assert.AreEqual(1, mage.Pool(Fire)!.Current);
        Assert.AreEqual(fat - 1, mage.Fatigue.Value);

        // (FAT comes back a point a round at VIT 5+: the price is paid as each mana comes in)
        Rounds(mage, 2 * GameRules.RoundsPerMinute);
        Assert.AreEqual(3, mage.Pool(Fire)!.Current);
        Assert.IsFalse(ConcentrationBehavior.IsConcentrating(mage), "done once the plan is in");
        Assert.AreEqual(ManaGathering.ConcentrationType, mage.LastConcentrationResult?.ActionType);
        StringAssert.Contains(mage.LastConcentrationResult!.Message, "finishes gathering Fire Mana: 3 gathered");
    }

    [TestMethod]
    public async Task Start_RVeMoreThanTheRoom_OnlyTheRoom()
    {
        var mage = await MageAsync(5, current: 4);
        RollFor(mage, sv: 6); // RVe 4, room 1

        var start = ManaGathering.Start(mage, Fire, 0, false, _dice, EffectPortal);

        Assert.AreEqual(1, start.Planned);
    }

    [TestMethod]
    public async Task Start_Failure_AMinuteForNothing()
    {
        var mage = await MageAsync(5);
        var fat = mage.Fatigue.Value;
        RollFor(mage, sv: -1);

        var start = ManaGathering.Start(mage, Fire, 0, false, _dice, EffectPortal);
        Assert.AreEqual(0, start.Planned);
        StringAssert.Contains(start.Message, "fails to gather");

        Rounds(mage, GameRules.RoundsPerMinute);
        Assert.AreEqual(0, mage.Pool(Fire)!.Current);
        Assert.AreEqual(fat, mage.Fatigue.Value, "no mana, no FAT");
        Assert.IsFalse(ConcentrationBehavior.IsConcentrating(mage), "the minute is spent");
    }

    [TestMethod]
    public async Task Start_ThePlacesLean_AddsToTheTV()
    {
        var mage = await MageAsync(5);
        RollFor(mage, sv: 0, tv: GameRules.ManaGatheringTV + 3);

        var start = ManaGathering.Start(mage, Fire, lean: 3, inCombat: false, _dice, EffectPortal);

        Assert.AreEqual(GameRules.ManaGatheringTV + 3, start.TargetValue);
        Assert.AreEqual(0, start.SuccessValue);
        Assert.AreEqual(1, start.Planned, "RVe 1 at SV 0");
    }

    [TestMethod]
    public async Task Refusal_InAFightFullOrTooTired_Refused()
    {
        var mage = await MageAsync(3);
        StringAssert.Contains(ManaGathering.Refusal(mage, Fire, inCombat: true), "in a fight");
        StringAssert.Contains(ManaGathering.Refusal(mage, PowerPools.Mana("water"), false), "no water mana pool");
        Assert.IsNull(ManaGathering.Refusal(mage, Fire, false));

        mage.SetPool(Fire, 3);
        StringAssert.Contains(ManaGathering.Refusal(mage, Fire, false), "is full");

        mage.SetPool(Fire, 0);
        mage.Fatigue.PendingDamage = mage.Fatigue.Value - 1;
        StringAssert.Contains(ManaGathering.Refusal(mage, Fire, false), "too tired");
        Assert.ThrowsExactly<InvalidOperationException>(() => ManaGathering.Start(mage, Fire, 0, false, _dice, EffectPortal));
    }

    [TestMethod]
    public async Task Gathering_FatRunningOut_StopsBeforeIt()
    {
        var mage = await MageAsync(5);
        RollFor(mage, sv: 4); // RVe 3
        ManaGathering.Start(mage, Fire, 0, false, _dice, EffectPortal);
        Rounds(mage, GameRules.RoundsPerMinute - 1);
        // One FAT left when the minute comes: it stops rather than take the last
        mage.Fatigue.Value = 1;

        Rounds(mage, 1);

        Assert.AreEqual(0, mage.Pool(Fire)!.Current);
        Assert.IsFalse(ConcentrationBehavior.IsConcentrating(mage));
        StringAssert.Contains(mage.LastConcentrationResult!.Message, "too tired to go on): 0 of 3 gathered");
    }

    [TestMethod]
    public async Task Gathering_Interrupted_WhatCameInStays()
    {
        var mage = await MageAsync(5);
        RollFor(mage, sv: 4); // RVe 3
        ManaGathering.Start(mage, Fire, 0, false, _dice, EffectPortal);
        Rounds(mage, GameRules.RoundsPerMinute + 1);
        Assert.AreEqual(1, Gathering(mage)!.Gathered);

        ConcentrationBehavior.BreakConcentration(mage, "Took action");

        Assert.AreEqual(1, mage.Pool(Fire)!.Current);
        Assert.IsFalse(mage.LastConcentrationResult!.Success);
        StringAssert.Contains(mage.LastConcentrationResult.Message, "interrupted: 1 of 3 gathered");
    }

    [TestMethod]
    public async Task Start_WhileConcentratingOnSomethingElse_EndsIt()
    {
        var mage = await MageAsync(5);
        mage.Effects.AddEffect(EffectPortal.CreateChild(EffectType.Concentration, "Treating: Brom", null, (int?)null,
            ConcentrationBehavior.CreateMedicalHealingState(7, "Brom", mage.Id, mage.Name, "First-Aid", 2, 3)));
        RollFor(mage, sv: 0);

        var start = ManaGathering.Start(mage, Fire, 0, false, _dice, EffectPortal);

        Assert.IsNotNull(start.ConcentrationNote);
        Assert.AreEqual(1, mage.Effects.Count(e => e.EffectType == EffectType.Concentration));
        Assert.IsTrue(ManaGathering.IsGathering(mage));
    }

    [TestMethod]
    public async Task Start_AlreadyGathering_Refused()
    {
        var mage = await MageAsync(5);
        RollFor(mage, sv: -1);
        ManaGathering.Start(mage, Fire, 0, false, _dice, EffectPortal);

        // A failure's minute can't be skipped by starting again
        StringAssert.Contains(ManaGathering.Refusal(mage, Fire, false), "already gathering");
    }

    [TestMethod]
    public async Task Gathering_PassedOut_Stops()
    {
        var mage = await MageAsync(5);
        RollFor(mage, sv: 4); // RVe 3
        ManaGathering.Start(mage, Fire, 0, false, _dice, EffectPortal);
        mage.IsPassedOut = true;

        Rounds(mage, 1);

        Assert.IsFalse(ManaGathering.IsGathering(mage));
        StringAssert.Contains(mage.LastConcentrationResult!.Message, "unable to go on");
    }

    [TestMethod]
    public async Task StopForCombat_Gathering_StopsAndKeepsWhatCameIn()
    {
        var mage = await MageAsync(5);
        RollFor(mage, sv: 4); // RVe 3
        ManaGathering.Start(mage, Fire, 0, false, _dice, EffectPortal);
        Rounds(mage, GameRules.RoundsPerMinute);

        var stopped = ManaGathering.StopForCombat(mage);

        StringAssert.Contains(stopped, "a fight starting: 1 of 3 gathered");
        Assert.IsFalse(ManaGathering.IsGathering(mage));
        Assert.AreEqual(1, mage.Pool(Fire)!.Current);
        Assert.IsNull(ManaGathering.StopForCombat(mage), "nothing to stop");
    }

    [TestMethod]
    public async Task Service_AtATable_UsesItsLeanAndSaves()
    {
        var mage = await MageAsync(5);
        var tables = Services!.GetRequiredService<ITableDal>();
        var table = tables.GetBlank();
        table.Name = "Keep";
        table.GameMasterId = 1;
        table.Status = TableStatus.Active;
        table = await tables.SaveTableAsync(table);
        await tables.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = mage.Id, PlayerId = 42 });
        await Services!.GetRequiredService<IDataPortal<ManaLeanSetter>>().ExecuteAsync(table.Id, "fire", -2);
        Assert.AreEqual(-2, (await tables.GetTableAsync(table.Id)).ManaLeans["fire"]);
        RollFor(mage, sv: 2, tv: GameRules.ManaGatheringTV - 2); // RVe 2

        var start = await Services!.GetRequiredService<ManaGatheringService>().StartAsync(mage.Id, Fire);

        Assert.AreEqual(GameRules.ManaGatheringTV - 2, start.TargetValue);
        Assert.AreEqual(2, start.Planned);
        var stored = await Characters.FetchAsync(mage.Id);
        Assert.AreEqual(2, Gathering(stored)!.Planned, "saved with the character");

        // In a fight: refused
        var inFight = await tables.GetTableAsync(table.Id);
        inFight.IsInCombat = true;
        await tables.SaveTableAsync(inFight);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            Services!.GetRequiredService<ManaGatheringService>().StartAsync(mage.Id, Fire));
    }

    [TestMethod]
    public async Task ManaLeanSetter_ZeroClearsAndPastTheLimitRefused()
    {
        var mage = await MageAsync(1);
        var tables = Services!.GetRequiredService<ITableDal>();
        var table = tables.GetBlank();
        table.Name = "Keep";
        table.GameMasterId = 1;
        table = await tables.SaveTableAsync(table);
        var setter = Services!.GetRequiredService<IDataPortal<ManaLeanSetter>>();

        await setter.ExecuteAsync(table.Id, "water", 3);
        var edit = await Services!.GetRequiredService<IDataPortal<TableEdit>>().FetchAsync(table.Id);
        Assert.AreEqual(3, edit.ManaLean("water"));
        Assert.AreEqual(0, edit.ManaLean("fire"));

        // A table save from that copy keeps it
        edit.Name = "The Keep";
        edit = await edit.SaveAsync();
        Assert.AreEqual(3, (await tables.GetTableAsync(table.Id)).ManaLeans["water"]);

        await setter.ExecuteAsync(table.Id, "water", 0);
        Assert.IsFalse((await tables.GetTableAsync(table.Id)).ManaLeans.ContainsKey("water"));

        // Set in place: the table's version stays, so a copy loaded before can still be saved (and keeps it)
        edit.Name = "Keep";
        edit = await edit.SaveAsync();
        Assert.IsFalse((await tables.GetTableAsync(table.Id)).ManaLeans.ContainsKey("water"));

        await Assert.ThrowsAsync<DataPortalException>(() => setter.ExecuteAsync(table.Id, "water", GameRules.MaxManaLean + 1));
        await Assert.ThrowsAsync<DataPortalException>(() => setter.ExecuteAsync(table.Id, "nowhere", 1));
    }
}
