using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Map;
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
/// A skill with pre-use concentration is rolled when the concentration completes
/// (<see cref="CombatService.CompletePreUseSkill"/>, from the time system): with the TV, boost, multiple-action
/// penalty and light stored when it started and the skill's AS as it stands then; logged at the table (an NPC's
/// for the GM only) and kept on the character for an NPC agent's get_npc.
/// </summary>
[TestClass]
public class PreUseSkillRollTests : TestBase
{
    private const long Start = 1_000_000;
    private readonly DeterministicDiceRoller _dice = new();
    private readonly List<ActivityLogMessage> _log = [];
    private FailingDice? _failingDice;
    private FailingCommitUnitOfWork? _unit;

    /// <summary>The test's dice, whose next 4dF+ roll can be made to throw.</summary>
    private sealed class FailingDice(IDiceRoller inner) : IDiceRoller
    {
        public bool ThrowOn4dFPlus;
        public int Roll(int count, int size) => inner.Roll(count, size);
        public int RollFudge() => inner.RollFudge();
        public int Roll4dFPlus() => ThrowOn4dFPlus ? throw new InvalidOperationException("simulated dice failure") : inner.Roll4dFPlus();
    }

    /// <summary>
    /// The database's unit of work, whose next outermost unit can be made to fail as it would commit: its work is
    /// done, then it throws, so the transaction rolls back.
    /// </summary>
    private sealed class FailingCommitUnitOfWork(Threa.Dal.Sqlite.SqliteDatabase inner) : IUnitOfWork
    {
        public bool FailNextCommit;
        private int _depth;

        public Task RunAsync(Func<Task> work) => RunAsync(async () => { await work(); return true; });
        public void AfterCommit(Action action) => inner.AfterCommit(action);

        public async Task<T> RunAsync<T>(Func<Task<T>> work)
        {
            _depth++;
            try
            {
                return await inner.RunAsync(async () =>
                {
                    var value = await work();
                    if (_depth == 1 && FailNextCommit)
                    {
                        FailNextCommit = false;
                        throw new OperationFailedException("simulated commit failure");
                    }
                    return value;
                });
            }
            finally
            {
                _depth--;
            }
        }
    }

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton<IDiceRoller>(_ => _failingDice = new FailingDice(_dice));
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
        services.AddSingleton(sp => _unit = new FailingCommitUnitOfWork(sp.GetRequiredService<Threa.Dal.Sqlite.SqliteDatabase>()));
        services.AddSingleton<IUnitOfWork>(sp => sp.GetRequiredService<FailingCommitUnitOfWork>());
    }

    private static ActionCost OneAPOneFat => ActionCost.For(ActionCostType.OneAPOneFat);

    private sealed record Scenario(TableTimeService Time, CombatService Combat, Guid TableId, int CharacterId);

    // A table in combat with one character who has learned Lockpick (2 rounds of pre-use concentration; post-use
    // rounds as given)
    private async Task<Scenario> SetupAsync(int postUseRounds = 0, bool npc = false, bool hidden = false)
    {
        var provider = InitServices();
        var table = await provider.GetRequiredService<ITableDal>().SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Vault", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, CurrentRound = 1, IsInCombat = true,
            StartTimeSeconds = Start
        });
        provider.GetRequiredService<IActivityLogService>().Subscribe(table.Id, _log.Add);

        await provider.GetRequiredService<ISkillDal>().SaveSkillAsync(new Skill
        {
            Id = "lockpick", Name = "Lockpick", Category = SkillCategory.Other, PrimaryAttribute = "DEX",
            RequiresPreUseConcentration = true, PreUseConcentrationRounds = 2,
            RequiresPostUseConcentration = postUseRounds > 0, PostUseConcentrationRounds = postUseRounds,
            PostUseInterruptionPenaltyRounds = postUseRounds > 0 ? 2 : 0
        });
        var portal = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var character = portal.Create(42);
        character.Name = npc ? "Goblin" : "Alia";
        character.IsNpc = npc;
        character.VisibleToPlayers = !hidden;
        await character.Skills.AddSkillAsync("Lockpick", provider.GetRequiredService<IDataPortal<Reference.SkillList>>(),
            provider.GetRequiredService<IChildDataPortal<SkillEdit>>());
        character = await character.SaveAsync();
        await provider.GetRequiredService<ITableDal>().AddCharacterToTableAsync(new TableCharacter
        {
            TableId = table.Id, CharacterId = character.Id, PlayerId = 42, JoinedAt = DateTime.UtcNow
        });
        return new Scenario(provider.GetRequiredService<TableTimeService>(), provider.GetRequiredService<CombatService>(),
            table.Id, character.Id);
    }

    // Another character at the table
    private async Task<int> AddCharacterAsync(Scenario s, string name, bool npc, bool hidden)
    {
        var character = Services!.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.Name = name;
        character.IsNpc = npc;
        character.VisibleToPlayers = !hidden;
        character = await character.SaveAsync();
        await Services!.GetRequiredService<ITableDal>().AddCharacterToTableAsync(new TableCharacter
        {
            TableId = s.TableId, CharacterId = character.Id, PlayerId = 42, JoinedAt = DateTime.UtcNow
        });
        return character.Id;
    }

    private Task<CharacterEdit> FetchAsync(int id) =>
        Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(id);

    // Starts Lockpick's pre-use concentration on the stored character: TV, boost (paid as AP) and light as given;
    // with actedBefore the character has already acted this round (the -1 multiple-action penalty)
    private async Task<SkillCheckOutcome> StartAsync(Scenario s, int targetValue = 10, int boost = 0,
        LightModifier? light = null, bool actedBefore = false)
    {
        var character = await FetchAsync(s.CharacterId);
        character.ActionPoints.Available = 8;
        character.Fatigue.Value = character.Fatigue.BaseValue;
        if (actedBefore)
            s.Combat.PayAction(character, OneAPOneFat);
        var outcome = s.Combat.UseSkill(character, SkillCheckContext.Find(character, "lockpick")!, targetValue,
            ActionCost.For(ActionCostType.OneAPOneFat, boost, 0), boost, light);
        _ = await character.SaveAsync();
        return outcome;
    }

    private IEnumerable<ActivityLogMessage> CompletionLines =>
        _log.Where(m => m.Message.Contains("concentration complete"));

    [TestMethod]
    public async Task UseSkill_PreUseConcentration_PayloadCarriesTheRollsTvBoostPenaltyAndLight()
    {
        var s = await SetupAsync();

        var outcome = await StartAsync(s, targetValue: 11, boost: 2, light: new LightModifier(-1, "dim light"), actedBefore: true);

        Assert.IsTrue(outcome.StartedPreUseConcentration);
        var stored = await FetchAsync(s.CharacterId);
        var payload = SkillUsePayload.FromJson(ConcentrationState.FromJson(stored.GetConcentrationEffect()!.BehaviorState)!.DeferredActionPayload)!;
        Assert.AreEqual(11, payload.TargetValue);
        Assert.AreEqual(2, payload.Boost);
        Assert.AreEqual(-1, payload.MultipleActionPenalty, "Read before the action was paid, as RollAction reads it");
        Assert.AreEqual((-1, "dim light"), (payload.LightModifier, payload.LightReason));
    }

    [TestMethod]
    public async Task AdvanceRounds_PreUseConcentrationCompletes_RollsOnceWithStoredTvBoostPenaltyLightAndCurrentAs()
    {
        var s = await SetupAsync();
        await StartAsync(s, targetValue: 10, boost: 2, light: new LightModifier(-1, "dim light"), actedBefore: true);
        // The skill's AS changes while concentrating: the roll takes it as it stands at completion
        var raised = await FetchAsync(s.CharacterId);
        int asAtStart = SkillCheckContext.Find(raised, "lockpick")!.AbilityScore;
        raised.Skills.Single(k => k.Id == "lockpick").Level += 2;
        raised = await raised.SaveAsync();
        int asAtCompletion = SkillCheckContext.Find(raised, "lockpick")!.AbilityScore;
        Assert.AreEqual(asAtStart + 2, asAtCompletion);
        _dice.Queue4dFPlusResults(3);

        await s.Time.AdvanceRoundsAsync(s.TableId);
        Assert.AreEqual(0, CompletionLines.Count(), "Not rolled before the concentration completes");
        var stillConcentrating = await FetchAsync(s.CharacterId);
        Assert.IsTrue(string.IsNullOrEmpty(stillConcentrating.LastConcentrationCheck));
        int apBefore = stillConcentrating.ActionPoints.Available;

        var result = await s.Time.AdvanceRoundsAsync(s.TableId);

        var line = CompletionLines.Single();
        int total = asAtCompletion + 2 - 1 - 1 + 3;
        Assert.AreEqual($"Alia's Lockpick, concentration complete (-1 AS (dim light)): AS {asAtCompletion + 2 - 1 - 1} + 4dF+ (+3) = {total} vs TV 10, " +
                        $"{(total >= 10 ? "success" : "failure")} (SV {(total - 10 >= 0 ? "+" : "")}{total - 10})", line.Message);
        Assert.IsFalse(line.GmOnly, "A player character's roll is the table's");
        Assert.AreEqual(ActivityCategory.Action, line.Category);
        Assert.IsTrue(result.Log.Contains(line.Message), "In the result's log too");
        var stored = await FetchAsync(s.CharacterId);
        Assert.AreEqual(line.Message, stored.LastConcentrationCheck);
        Assert.AreEqual(stored.CurrentGameTimeSeconds, stored.LastConcentrationCheckAt);
        Assert.IsNull(stored.GetConcentrationEffect());
        Assert.AreEqual(0, stored.ActionPoints.ActionsTakenThisRound, "The completion roll isn't an action and pays nothing");
        Assert.IsTrue(stored.ActionPoints.Available >= apBefore, "Nothing was paid at completion");

        await s.Time.AdvanceRoundsAsync(s.TableId, 3);
        Assert.AreEqual(1, CompletionLines.Count(), "Rolled once");
    }

    [TestMethod]
    public async Task AdvanceRounds_PreUseRollSucceedsWithPostUse_StartsPostUseConcentration()
    {
        var s = await SetupAsync(postUseRounds: 3);
        await StartAsync(s, targetValue: 1);
        _dice.Queue4dFPlusResults(5);

        await s.Time.AdvanceRoundsAsync(s.TableId, 2);

        StringAssert.Contains(CompletionLines.Single().Message, "success");
        StringAssert.EndsWith(CompletionLines.Single().Message, "; concentrating 3 rounds");
        var stored = await FetchAsync(s.CharacterId);
        var state = ConcentrationState.FromJson(stored.GetConcentrationEffect()?.BehaviorState);
        Assert.AreEqual("PostUseSkill", state?.ConcentrationType);
        Assert.AreEqual(3, state!.TotalRequired);
    }

    [TestMethod]
    public async Task AdvanceRounds_PreUseRollFailsWithPostUse_NoPostUseConcentration()
    {
        var s = await SetupAsync(postUseRounds: 3);
        await StartAsync(s, targetValue: 40);
        _dice.Queue4dFPlusResults(-2);

        await s.Time.AdvanceRoundsAsync(s.TableId, 2);

        StringAssert.Contains(CompletionLines.Single().Message, "failure");
        Assert.IsNull((await FetchAsync(s.CharacterId)).GetConcentrationEffect());
    }

    [TestMethod]
    public async Task AdvanceRounds_CantActAtCompletion_NotRolled()
    {
        var s = await SetupAsync();
        await StartAsync(s);
        // Knocked out by the GM while concentrating (stays out: no automatic come-to)
        var knockedOut = await FetchAsync(s.CharacterId);
        knockedOut.IsPassedOut = true;
        knockedOut.PassedOutByGm = true;
        _ = await knockedOut.SaveAsync();
        _dice.Queue4dFPlusResults(4);

        await s.Time.AdvanceRoundsAsync(s.TableId, 2);

        Assert.AreEqual("Alia's Lockpick, concentration complete: not rolled (Alia is passed out).", CompletionLines.Single().Message);
        Assert.AreEqual(CompletionLines.Single().Message, (await FetchAsync(s.CharacterId)).LastConcentrationCheck);
        Assert.AreEqual(4, _dice.Roll4dFPlus(), "The queued roll wasn't used");
    }

    [TestMethod]
    public async Task AdvanceRounds_ConcentrationInterrupted_NotRolled()
    {
        var s = await SetupAsync();
        await StartAsync(s);
        var interrupted = await FetchAsync(s.CharacterId);
        ConcentrationBehavior.BreakConcentration(interrupted);
        _ = await interrupted.SaveAsync();

        var result = await s.Time.AdvanceRoundsAsync(s.TableId, 3);

        Assert.AreEqual(0, CompletionLines.Count());
        Assert.AreEqual(0, result.Advancement!.Completions.Count);
        var stored = await FetchAsync(s.CharacterId);
        Assert.AreEqual("Alia's Lockpick, concentration interrupted: not rolled.", stored.LastConcentrationCheck,
            "An agent reading get_npc learns it was never rolled");
        Assert.IsNotNull(stored.LastConcentrationCheckAt);
    }

    [TestMethod]
    public async Task UseSkill_NewPreUseConcentration_ClearsTheLastCheck()
    {
        var s = await SetupAsync();
        await StartAsync(s, targetValue: 1);
        _dice.Queue4dFPlusResults(1);
        await s.Time.AdvanceRoundsAsync(s.TableId, 2);
        Assert.IsFalse(string.IsNullOrEmpty((await FetchAsync(s.CharacterId)).LastConcentrationCheck), "The first roll is kept");

        await StartAsync(s);

        var stored = await FetchAsync(s.CharacterId);
        Assert.IsTrue(string.IsNullOrEmpty(stored.LastConcentrationCheck), "The earlier roll doesn't answer for the new check");
        Assert.IsNull(stored.LastConcentrationCheckAt);
    }

    [TestMethod]
    public async Task AdvanceRounds_CommitFails_DeathsAndPassOutsNotReported()
    {
        var s = await SetupAsync();
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await characterDal.GetCharacterAsync(s.CharacterId);
        dto.VitPendingDamage = 100;
        await characterDal.SaveCharacterAsync(dto);
        var time = Services!.GetRequiredService<TimeAdvancementService>();

        _unit!.FailNextCommit = true;
        var failed = await time.AdvanceRoundsAsync(s.TableId, 1, Start);

        Assert.IsFalse(_unit.FailNextCommit, "The batch's commit failed");
        Assert.AreEqual(0, failed.HealthChanges.Count, "A death that was rolled back isn't reported");
        Assert.AreEqual(0, failed.Messages.Count);
        Assert.IsFalse((await FetchAsync(s.CharacterId)).IsDead);

        var saved = await time.AdvanceRoundsAsync(s.TableId, 1, Start);

        CollectionAssert.Contains(saved.HealthChanges, "Alia dies", "...it's reported when it happens");
    }

    [TestMethod]
    public async Task AdvanceRounds_PreUsePayloadUnreadable_GmToldNotRolled()
    {
        var s = await SetupAsync();
        var character = await FetchAsync(s.CharacterId);
        var state = ConcentrationState.FromJson(ConcentrationBehavior.CreatePreUseSkillState("lockpick", "Lockpick", 1))!;
        state.DeferredActionPayload = "not json";
        character.Effects.AddEffect(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Concentrating: Lockpick", null, null, state.Serialize()));
        _ = await character.SaveAsync();

        await s.Time.AdvanceRoundsAsync(s.TableId);

        var line = _log.Single(m => m.Message.StartsWith("Error: Alia's completed concentration (SkillUse) wasn't carried out"));
        Assert.IsTrue(line.GmOnly);
        Assert.AreEqual(0, CompletionLines.Count(), "Nothing rolled");
        Assert.AreEqual("Alia's skill, concentration complete: not rolled (an error stopped the roll).",
            (await FetchAsync(s.CharacterId)).LastConcentrationCheck);
    }

    [TestMethod]
    public async Task GetNpcAsync_CheckWithoutTime_NoTimeSuffix()
    {
        var s = await SetupAsync(npc: true);
        var npc = await FetchAsync(s.CharacterId);
        npc.LastConcentrationCheck = "Goblin's Lockpick, concentration interrupted: not rolled.";
        _ = await npc.SaveAsync();

        var view = await Services!.GetRequiredService<Agents.NpcAgentView>().GetNpcAsync(s.TableId, s.CharacterId);

        Assert.AreEqual("Goblin's Lockpick, concentration interrupted: not rolled.", view.LastConcentrationCheck);
    }

    [TestMethod]
    public async Task AdvanceTime_SkipAcrossCompletion_RollsExactlyOnceAtTheRoundItCompletes()
    {
        var s = await SetupAsync(postUseRounds: 2);
        await StartAsync(s, targetValue: 1);
        long before = (await Services!.GetRequiredService<IDataPortal<GamePlay.TableEdit>>().FetchAsync(s.TableId)).CurrentTimeSeconds;
        _dice.Queue4dFPlusResults(2, 2, 2);

        var result = await s.Time.AdvanceTimeAsync(s.TableId, GameRules.SecondsPerMinute);

        Assert.AreEqual(1, result.Advancement!.Completions.Count, string.Join("; ", result.Advancement.Errors));
        Assert.AreEqual(1, CompletionLines.Count(), "One roll for the one concentration");
        var stored = await FetchAsync(s.CharacterId);
        Assert.AreEqual(before + 2 * GameRules.SecondsPerRound, stored.LastConcentrationCheckAt,
            "Rolled at the round the concentration completed, not at the end of the skip");
        Assert.IsNull(stored.GetConcentrationEffect(), "The post-use concentration the success started ran its course in the skip");
    }

    [TestMethod]
    [DataRow(true, true, DisplayName = "A hidden NPC's roll is the GM's only")]
    [DataRow(false, false, DisplayName = "An NPC the players see: the table's")]
    public async Task AdvanceRounds_NpcCompletes_GmOnlyWhenHiddenAndShownInGetNpc(bool hidden, bool gmOnly)
    {
        var s = await SetupAsync(npc: true, hidden: hidden);
        await StartAsync(s, targetValue: 1);
        _dice.Queue4dFPlusResults(1);

        await s.Time.AdvanceRoundsAsync(s.TableId, 2);

        var line = CompletionLines.Single();
        Assert.AreEqual(gmOnly, line.GmOnly);
        StringAssert.StartsWith(line.Message, "Goblin's Lockpick, concentration complete: AS ");
        var npc = await Services!.GetRequiredService<Agents.NpcAgentView>().GetNpcAsync(s.TableId, s.CharacterId);
        StringAssert.StartsWith(npc.LastConcentrationCheck, line.Message + " (at ");
    }

    [TestMethod]
    [DataRow(false, false, false, false, DisplayName = "A player character treats a player character: the table's")]
    [DataRow(true, false, false, false, DisplayName = "An NPC medic the players see: the table's")]
    [DataRow(true, true, true, false, DisplayName = "A hidden NPC medic: the GM's only")]
    [DataRow(false, false, true, true, DisplayName = "A hidden NPC patient: the GM's only")]
    public async Task AdvanceRounds_TreatmentCompletes_GmOnlyWhenHealerOrPatientHidden(bool healerNpc, bool healerHidden,
        bool gmOnly, bool patientHidden)
    {
        var s = await SetupAsync();
        int healerId = await AddCharacterAsync(s, "Medic", healerNpc, healerHidden);
        int patientId = patientHidden ? await AddCharacterAsync(s, "Prisoner", npc: true, hidden: true) : s.CharacterId;
        var healer = await FetchAsync(healerId);
        healer.Effects.AddEffect(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Treating", null, null,
            ConcentrationBehavior.CreateMedicalHealingState(patientId, "Patient", healerId, "Medic", "First-Aid",
                successValue: 3, concentrationRounds: 1)));
        _ = await healer.SaveAsync();

        await s.Time.AdvanceRoundsAsync(s.TableId);

        var line = _log.Single(m => m.Message.StartsWith("Medic completes First-Aid treatment"));
        Assert.AreEqual(gmOnly, line.GmOnly);
        Assert.AreEqual(ActivityCategory.Health, line.Category);
    }

    [TestMethod]
    public async Task AdvanceRounds_CommitFailsAfterTheRoll_NothingLoggedAndRolledAtTheNextAdvance()
    {
        var s = await SetupAsync();
        await StartAsync(s, targetValue: 1);
        _dice.Queue4dFPlusResults(2, 2);
        _unit!.FailNextCommit = false;
        await s.Time.AdvanceRoundsAsync(s.TableId); // the first round passes normally

        // The second round completes the concentration and rolls, but the batch's commit fails (the time system
        // called directly, so its batch is the first unit of work; TableTimeService logs what it returns)
        long tableTime = (await Services!.GetRequiredService<IDataPortal<GamePlay.TableEdit>>().FetchAsync(s.TableId)).CurrentTimeSeconds;
        _unit.FailNextCommit = true;
        var failed = await Services!.GetRequiredService<TimeAdvancementService>().AdvanceRoundsAsync(s.TableId, 1, tableTime);

        Assert.IsFalse(_unit.FailNextCommit, "The batch's commit was the one that failed");
        Assert.AreEqual(0, failed.Completions.Count, "A roll that was rolled back isn't reported");
        Assert.AreEqual(0, failed.UpdatedCharacterIds.Count);
        StringAssert.Contains(string.Join("; ", failed.Errors), "simulated commit failure");
        Assert.AreEqual(0, CompletionLines.Count(), "...nor logged");
        var stored = await FetchAsync(s.CharacterId);
        Assert.IsNotNull(stored.GetConcentrationEffect(), "Still concentrating, as stored before the failed advance");
        Assert.IsTrue(string.IsNullOrEmpty(stored.LastConcentrationCheck));

        await s.Time.AdvanceRoundsAsync(s.TableId);

        Assert.AreEqual(1, CompletionLines.Count(), "Rolled at the next advance, once");
        Assert.AreEqual(CompletionLines.Single().Message, (await FetchAsync(s.CharacterId)).LastConcentrationCheck);
    }

    [TestMethod]
    public async Task AdvanceRounds_CompletionRollThrows_GmToldAndNotRolledKept()
    {
        var s = await SetupAsync(npc: true);
        await StartAsync(s);
        _failingDice!.ThrowOn4dFPlus = true;

        var result = await s.Time.AdvanceRoundsAsync(s.TableId, 2);

        _failingDice.ThrowOn4dFPlus = false;
        var line = _log.Single(m => m.Message.StartsWith("Error: Goblin's completed concentration (SkillUse) wasn't carried out"));
        Assert.IsTrue(line.GmOnly, "The GM is told; the players aren't");
        Assert.IsTrue(result.Advancement!.Success, "The rest of the advance is saved");
        var stored = await FetchAsync(s.CharacterId);
        Assert.AreEqual("Goblin's Lockpick, concentration complete: not rolled (an error stopped the roll).", stored.LastConcentrationCheck);
        Assert.IsNull(stored.GetConcentrationEffect());
    }

    [TestMethod]
    public async Task CompletePreUseSkill_SkillNoLongerKnown_NotRolled()
    {
        var s = await SetupAsync();
        var character = await FetchAsync(s.CharacterId);

        var completion = s.Combat.CompletePreUseSkill(character, new SkillUsePayload { SkillId = "juggling", SkillName = "Juggling" });

        Assert.IsNull(completion.Outcome);
        Assert.AreEqual("Alia's Juggling, concentration complete: not rolled (Alia no longer has the skill).", completion.Message);
        Assert.AreEqual(completion.Message, character.LastConcentrationCheck);
    }

    [TestMethod]
    public async Task CompletePreUseSkill_PayloadWithoutTv_RollsAgainstTheStandardTv()
    {
        var s = await SetupAsync();
        var character = await FetchAsync(s.CharacterId);
        _dice.Queue4dFPlusResults(0);

        var completion = s.Combat.CompletePreUseSkill(character, new SkillUsePayload { SkillId = "lockpick", SkillName = "Lockpick" });

        Assert.AreEqual(GameRules.StandardTV, completion.Outcome!.TargetValue);
    }
}
