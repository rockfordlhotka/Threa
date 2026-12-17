using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Powers;
using GameMechanics.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Extended actions at a game table (design/POWERS.md "Extended actions: rituals, hacking and other long
/// undertakings", decisions 25-30, 46, 59-60; stage 8a): the GM sets one up, participants join (holding its
/// sustained concentration) and take steps - each a skill roll against the step TV whose SV joins the running AV -
/// until it completes (SV = running AV - TV), is abandoned, or a broken concentration ruins it (decision 28).
/// </summary>
[TestClass]
public class ExtendedActionTests : TestBase
{
    private const long Start = 2_000_000;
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
    private IExtendedActionDal Actions => Services!.GetRequiredService<IExtendedActionDal>();
    private ExtendedActionService Extended => Services!.GetRequiredService<ExtendedActionService>();
    private IActivityLogService ActivityLog => Services!.GetRequiredService<IActivityLogService>();
    private IChildDataPortal<EffectRecord> EffectPortal => Services!.GetRequiredService<IChildDataPortal<EffectRecord>>();
    private ICharacterItemDal ItemDal => Services!.GetRequiredService<ICharacterItemDal>();

    private Guid _tableId;

    /// <summary>
    /// A table at <see cref="Start"/> and the skill "Warding" (the steps roll it). Sign-in is the base's: player 42,
    /// an administrator, so the table's GM.
    /// </summary>
    private async Task InitAsync()
    {
        InitServices();
        var table = Tables.GetBlank();
        table.Name = "Keep";
        table.GameMasterId = 42;
        table.Status = TableStatus.Active;
        table.StartTimeSeconds = Start;
        _tableId = (await Tables.SaveTableAsync(table)).Id;
        await Services!.GetRequiredService<ISkillDal>().SaveSkillAsync(new Skill
        {
            Id = "warding", Name = "Warding", Category = SkillCategory.Spell, PrimaryAttribute = "WIL",
            IsMagic = true, Untrained = 7, Trained = 4
        });
    }

    /// <summary>A character at the table, saved before joining it so its mana pools start full (as casts do).</summary>
    private async Task<CharacterEdit> CharacterAsync(string name, int playerId, bool isNpc = false,
        params (string Skill, int Level)[] skills)
    {
        var character = Characters.Create(playerId);
        character.Name = name;
        character.IsNpc = isNpc;
        foreach (var (skillName, level) in skills)
        {
            var skill = await character.Skills.AddSkillAsync(skillName,
                Services!.GetRequiredService<IDataPortal<Reference.SkillList>>(),
                Services!.GetRequiredService<IChildDataPortal<SkillEdit>>());
            skill.Level = level;
        }
        character = await character.SaveAsync();
        await Tables.AddCharacterToTableAsync(new TableCharacter
        {
            TableId = _tableId, CharacterId = character.Id, PlayerId = playerId, CharacterName = name
        });
        character = await Characters.FetchAsync(character.Id);
        character.ActionPoints.Available = 6;
        return await character.SaveAsync();
    }

    private Task<CharacterEdit> AliaAsync() => CharacterAsync("Alia", 42, false, ("Warding", 3), ("Fire Mana", 5));

    /// <summary>A running ritual at the table with <paramref name="settings"/> over its defaults, and Alia in it.</summary>
    private async Task<(ExtendedAction Action, CharacterEdit Alia)> RitualWithAliaAsync(
        Func<ExtendedActionSettings, ExtendedActionSettings>? settings = null)
    {
        var alia = await AliaAsync();
        var created = new ExtendedActionSettings { Name = "Ward of the Keep", Kind = ExtendedActionKind.Ritual };
        created = settings?.Invoke(created) ?? created;
        var action = await Extended.CreateAsync(_tableId, created);
        action = await Extended.JoinAsync(action.Id, alia.Id);
        return (action, alia);
    }

    private long TableClock() => CharacterChronicle.TableTime(Tables.GetTableAsync(_tableId).GetAwaiter().GetResult());

    private void AdvanceClock(long seconds)
    {
        var table = Tables.GetTableAsync(_tableId).GetAwaiter().GetResult();
        table.StartTimeSeconds += seconds;
        Tables.SaveTableAsync(table).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Queues the 4dF+ so the step against <paramref name="tv"/> gives SV <paramref name="sv"/>: the character's
    /// Warding AS as it stands (its multiple-action penalty included, read fresh as the step reads it).
    /// </summary>
    private void RollFor(int characterId, int sv, int tv, int boost = 0)
    {
        var character = Characters.FetchAsync(characterId).GetAwaiter().GetResult();
        var context = SkillCheckContext.Find(character, "Warding")!;
        var penalty = ActionAbilityScore.MultipleActionPenalty(character);
        _dice.Queue4dFPlusResults(tv + sv - (context.AbilityScore + boost + penalty));
    }

    private List<ActivityLogMessage> LoggedFrom(Guid tableId)
    {
        var log = new List<ActivityLogMessage>();
        ActivityLog.Subscribe(tableId, m => log.Add(m));
        return log;
    }

    // ----- the rules (design/POWERS.md "Extended actions") -----

    [TestMethod]
    public void Defaults_StandardTvAMinuteOneRiskPerFailure_RitualsRuinedByBreak()
    {
        var ritual = ExtendedActions.Defaults(ExtendedActionKind.Ritual);
        Assert.AreEqual(GameRules.StandardTV, ritual.StepTV);
        Assert.AreEqual(GameRules.StandardTV, ritual.TV);
        Assert.AreEqual(GameRules.SecondsPerMinute, ritual.StepSeconds);
        Assert.AreEqual(1, ritual.RiskPerFailure);
        Assert.AreEqual(0, ritual.StepTVRise);
        Assert.IsTrue(ritual.RuinedByBreak, "a ritual's concentration is what holds it");
        foreach (var kind in new[] { ExtendedActionKind.Hack, ExtendedActionKind.Craft, ExtendedActionKind.Other })
            Assert.IsFalse(ExtendedActions.Defaults(kind).RuinedByBreak, $"{kind} breaks only drop the one");
    }

    [TestMethod]
    public void KindWord_AndConcentrationName_InWords()
    {
        Assert.AreEqual("ritual", ExtendedActions.KindWord(ExtendedActionKind.Ritual));
        Assert.AreEqual("hack", ExtendedActions.KindWord(ExtendedActionKind.Hack));
        Assert.AreEqual("crafting project", ExtendedActions.KindWord(ExtendedActionKind.Craft));
        Assert.AreEqual("extended action", ExtendedActions.KindWord(ExtendedActionKind.Other));
        Assert.AreEqual("Ritual: Ward of the Keep",
            ExtendedActions.ConcentrationName(new ExtendedAction { Kind = ExtendedActionKind.Ritual, Name = "Ward of the Keep" }));
    }

    [TestMethod]
    public void StepTVNow_RisesPerStep_SkippedComponentsAddOne()
    {
        var action = new ExtendedAction { StepTV = 8, StepTVRise = 2, StepComponents = [new PowerComponent { ItemTemplateId = 1, Quantity = 1 }] };
        Assert.AreEqual(8, ExtendedActions.StepTVNow(action));
        action.Steps.Add(new ExtendedActionStep());
        Assert.AreEqual(10, ExtendedActions.StepTVNow(action), "the rise after each step taken");
        Assert.AreEqual(11, ExtendedActions.StepTVNow(action, skippedComponents: true), "decision 60: +1 TV");
        action.StepComponents = [];
        Assert.AreEqual(10, ExtendedActions.StepTVNow(action, skippedComponents: true), "nothing to skip: no +1");
    }

    [TestMethod]
    public void NextStepIn_SecondsLeft_UntilTheStepTime()
    {
        var action = new ExtendedAction { StepSeconds = 60 };
        var participant = new ExtendedActionParticipant();
        Assert.AreEqual(0, ExtendedActions.NextStepIn(action, participant, Start), "never stepped: can step");
        participant.LastStepAtSeconds = Start;
        Assert.AreEqual(60, ExtendedActions.NextStepIn(action, participant, Start));
        Assert.AreEqual(30, ExtendedActions.NextStepIn(action, participant, Start + 30));
        Assert.AreEqual(0, ExtendedActions.NextStepIn(action, participant, Start + 60), "the minute passed");
    }

    [TestMethod]
    public void OutcomeSV_RunningAvAgainstTheTv_LeavingRuinsOnlyWhileRunning()
    {
        var action = new ExtendedAction { RunningAV = 23, TV = 15, RuinedByBreak = true, Status = ExtendedActionStatus.Running };
        Assert.AreEqual(8, ExtendedActions.OutcomeSV(action), "decision 26");
        Assert.IsTrue(ExtendedActions.LeavingRuins(action), "the leaving screen warns");
        action.Status = ExtendedActionStatus.Completed;
        Assert.IsFalse(ExtendedActions.LeavingRuins(action));
        Assert.IsFalse(ExtendedActions.LeavingRuins(new ExtendedAction { RuinedByBreak = false }), "a hack's leaving is just leaving");
    }

    [TestMethod]
    public void SettingsRefusal_NoNameNoNegativeNumbersAtLeastASecond()
    {
        Assert.IsNotNull(ExtendedActions.SettingsRefusal(new ExtendedActionSettings { Name = " " }));
        Assert.IsNotNull(ExtendedActions.SettingsRefusal(new ExtendedActionSettings { Name = "Ward", StepTV = -1 }));
        Assert.IsNotNull(ExtendedActions.SettingsRefusal(new ExtendedActionSettings { Name = "Ward", StepTVRise = -1 }));
        Assert.IsNotNull(ExtendedActions.SettingsRefusal(new ExtendedActionSettings { Name = "Ward", StepSeconds = 0 }));
        Assert.IsNotNull(ExtendedActions.SettingsRefusal(new ExtendedActionSettings { Name = "Ward", RiskPerFailure = -1 }));
        Assert.IsNull(ExtendedActions.SettingsRefusal(new ExtendedActionSettings { Name = "Ward of the Keep" }));
    }

    [TestMethod]
    public void MergeStepCosts_TwoOnOnePool_AreOneCostOfTheSum()
    {
        var merged = ExtendedActions.MergeStepCosts(
        [
            new PowerPoolCost { Pool = Fire, Amount = 2 },
            new PowerPoolCost { Pool = "mana:water", Amount = 1 },
            new PowerPoolCost { Pool = Fire, Amount = 3 },
            new PowerPoolCost { Pool = Fire, Amount = 0 }
        ]);
        Assert.AreEqual(2, merged.Count, "one cost per pool, the zero dropped");
        Assert.AreEqual(Fire, merged[0].Pool, "first-seen order");
        Assert.AreEqual(5, merged[0].Amount);
        Assert.AreEqual("mana:water", merged[1].Pool);
    }

    [TestMethod]
    public void NotRunningRefusal_SaysWhatHappened()
    {
        Assert.IsNull(ExtendedActions.NotRunningRefusal(new ExtendedAction { Name = "Ward", Status = ExtendedActionStatus.Running }));
        Assert.AreEqual("Ward is complete.", ExtendedActions.NotRunningRefusal(new ExtendedAction { Name = "Ward", Status = ExtendedActionStatus.Completed }));
        Assert.AreEqual("Ward is ruined.", ExtendedActions.NotRunningRefusal(new ExtendedAction { Name = "Ward", Status = ExtendedActionStatus.Ruined }));
        Assert.AreEqual("Ward was abandoned.", ExtendedActions.NotRunningRefusal(new ExtendedAction { Name = "Ward", Status = ExtendedActionStatus.Abandoned }));
    }

    [TestMethod]
    public void Wait_AndSigned_InWords()
    {
        Assert.AreEqual("40 seconds", ExtendedActions.Wait(40));
        Assert.AreEqual("1 second", ExtendedActions.Wait(1));
        Assert.AreEqual("2 minutes", ExtendedActions.Wait(120));
        Assert.AreEqual("1 hour 30 minutes", ExtendedActions.Wait(5400));
        Assert.AreEqual("+5", ExtendedActions.Signed(5));
        Assert.AreEqual("-3", ExtendedActions.Signed(-3));
        Assert.AreEqual("0", ExtendedActions.Signed(0));
    }

    // ----- the data (Threa.Dal, Threa.Dal.SqlLite) -----

    [TestMethod]
    public async Task Dal_RoundTrip_AndTableDeleteCascade()
    {
        await InitAsync();
        var other = Tables.GetBlank();
        other.Name = "Elsewhere";
        other.Status = TableStatus.Lobby;
        var otherId = (await Tables.SaveTableAsync(other)).Id;

        var action = await Actions.AddAsync(new ExtendedAction
        {
            TableId = _tableId,
            Name = "Ward of the Keep",
            Kind = ExtendedActionKind.Ritual,
            Status = ExtendedActionStatus.Running,
            Skills = ["Warding"],
            StepCosts = [new PowerPoolCost { Pool = Fire, Amount = 2 }],
            Participants = [new ExtendedActionParticipant { CharacterId = 1, Name = "Alia", ConcentrationId = Guid.NewGuid() }]
        });
        Assert.IsTrue(action.Id > 0);

        var read = await Actions.GetAsync(action.Id);
        Assert.AreEqual("Ward of the Keep", read.Name);
        Assert.AreEqual(ExtendedActionKind.Ritual, read.Kind);
        Assert.AreEqual(GameRules.StandardTV, read.StepTV);
        Assert.AreEqual(GameRules.StandardTV, read.TV);
        Assert.AreEqual(GameRules.SecondsPerMinute, read.StepSeconds);
        Assert.AreEqual(1, read.RiskPerFailure);
        Assert.AreEqual(Fire, read.StepCosts[0].Pool);
        Assert.AreEqual(2, read.StepCosts[0].Amount);
        Assert.AreEqual("Alia", read.Participants[0].Name);

        var second = await Actions.AddAsync(new ExtendedAction { TableId = _tableId, Name = "Second", Kind = ExtendedActionKind.Hack });
        await Actions.AddAsync(new ExtendedAction { TableId = otherId, Name = "Elsewhere's", Kind = ExtendedActionKind.Craft });

        var running = await Actions.GetForTableAsync(_tableId);
        Assert.AreEqual(2, running.Count);
        Assert.AreEqual(second.Id, running[0].Id, "newest first");
        Assert.AreEqual(action.Id, running[1].Id);

        read.Status = ExtendedActionStatus.Completed;
        read.OutcomeSV = 8;
        await Actions.UpdateAsync(read);
        Assert.AreEqual(1, (await Actions.GetForTableAsync(_tableId)).Count, "completed ones are not running");
        Assert.AreEqual(8, (await Actions.GetAsync(action.Id)).OutcomeSV);
        var ended = await Actions.GetForTableAsync(_tableId, includeEnded: true);
        Assert.AreEqual(ExtendedActionStatus.Completed, ended.Single(a => a.Id == action.Id).Status);

        await Assert.ThrowsExactlyAsync<NotFoundException>(() => Actions.UpdateAsync(new ExtendedAction { Id = 999_999, TableId = _tableId, Name = "Gone" }));
        await Assert.ThrowsExactlyAsync<NotFoundException>(() => Actions.GetAsync(999_999));

        await Tables.DeleteTableAsync(_tableId);
        Assert.IsEmpty(await Actions.GetForTableAsync(_tableId, includeEnded: true), "deleting the table deletes its actions");
        Assert.AreEqual(1, (await Actions.GetForTableAsync(otherId, includeEnded: true)).Count, "another table's stays");
    }

    // ----- setting up (GM only) -----

    [TestMethod]
    public async Task Create_GmOnly_WithItsDefaults()
    {
        await InitAsync();
        SignIn(43, GameMechanics.Player.Roles.Player);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(
            () => Extended.CreateAsync(_tableId, new ExtendedActionSettings { Name = "Ward", Kind = ExtendedActionKind.Ritual }));

        SignIn(42, GameMechanics.Player.Roles.GameMaster, GameMechanics.Player.Roles.Player);
        var ritual = await Extended.CreateAsync(_tableId, new ExtendedActionSettings { Name = " Ward of the Keep ", Kind = ExtendedActionKind.Ritual });
        Assert.IsTrue(ritual.Id > 0);
        Assert.AreEqual("Ward of the Keep", ritual.Name, "trimmed");
        Assert.AreEqual(ExtendedActionStatus.Running, ritual.Status);
        Assert.AreEqual(Start, ritual.StartedAtSeconds, "the table's clock");
        Assert.AreEqual(GameRules.StandardTV, ritual.StepTV);
        Assert.AreEqual(GameRules.StandardTV, ritual.TV);
        Assert.IsTrue(ritual.RuinedByBreak);
        var stored = await Actions.GetAsync(ritual.Id);
        Assert.AreEqual("Ward of the Keep", stored.Name);

        var hack = await Extended.CreateAsync(_tableId, new ExtendedActionSettings { Name = "The Guild's Ledger", Kind = ExtendedActionKind.Hack });
        Assert.IsFalse(hack.RuinedByBreak, "a hack's break drops the one who broke");
    }

    [TestMethod]
    public async Task Create_RefusesSettingsThatCantBe()
    {
        await InitAsync();
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.CreateAsync(_tableId, new ExtendedActionSettings { Name = "", Kind = ExtendedActionKind.Ritual }));
        StringAssert.Contains(ex.Message, "name");
        ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.CreateAsync(_tableId, new ExtendedActionSettings { Name = "Ward", Kind = ExtendedActionKind.Ritual, StepSeconds = 0 }));
        StringAssert.Contains(ex.Message, "second");
    }

    [TestMethod]
    public async Task UpdateSettings_GmOnly_SetsTheTv_AndKeepsTheRiskTrack()
    {
        await InitAsync();
        var (action, _) = await RitualWithAliaAsync();

        SignIn(43, GameMechanics.Player.Roles.Player);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(
            () => Extended.UpdateSettingsAsync(action.Id, new ExtendedActionSettings { Name = "Ward", Kind = ExtendedActionKind.Ritual }));

        SignIn(42, GameMechanics.Player.Roles.GameMaster, GameMechanics.Player.Roles.Player);
        // A risk a step added stands while the GM edits the settings: the settings don't carry the risk track
        await Extended.SetRiskAsync(action.Id, 3);

        var updated = await Extended.UpdateSettingsAsync(action.Id, new ExtendedActionSettings
        {
            Name = "Ward of the Keep", Kind = ExtendedActionKind.Ritual, StepTV = 10, StepTVRise = 2, TV = 12,
            StepSeconds = 120, RiskPerFailure = 2, HideTV = true, RuinedByBreak = true
        });
        Assert.AreEqual(10, updated.StepTV);
        Assert.AreEqual(2, updated.StepTVRise);
        Assert.AreEqual(12, updated.TV);
        Assert.AreEqual(120, updated.StepSeconds);
        Assert.AreEqual(2, updated.RiskPerFailure);
        Assert.AreEqual(3, updated.Risk, "the edit leaves the risk track alone");
        Assert.IsTrue(updated.HideTV);

        // A change on an ended action is refused
        await Extended.AbandonAsync(action.Id);
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.UpdateSettingsAsync(action.Id, new ExtendedActionSettings { Name = "Ward", Kind = ExtendedActionKind.Ritual }));
        StringAssert.Contains(ex.Message, "abandoned");
    }

    [TestMethod]
    public async Task SetRisk_GmOnly_RefusesNegative_LogsTheGmLine()
    {
        await InitAsync();
        var log = LoggedFrom(_tableId);
        var (action, _) = await RitualWithAliaAsync();

        SignIn(43, GameMechanics.Player.Roles.Player);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Extended.SetRiskAsync(action.Id, 2));

        SignIn(42, GameMechanics.Player.Roles.GameMaster, GameMechanics.Player.Roles.Player);
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Extended.SetRiskAsync(action.Id, -1));
        StringAssert.Contains(ex.Message, "negative");

        var updated = await Extended.SetRiskAsync(action.Id, 3);
        Assert.AreEqual(3, updated.Risk);
        Assert.AreEqual(3, (await Actions.GetAsync(action.Id)).Risk, "stored");
        Assert.IsTrue(log.Any(m => m.GmOnly && m.Message == "The GM sets the risk of Ward of the Keep to 3."),
            "the GM's line is the GM's only");
    }

    // ----- joining and leaving -----

    [TestMethod]
    public async Task Join_PutsOnTheConcentration_EndsTheCharactersOtherOne()
    {
        await InitAsync();
        var alia = await AliaAsync();
        // Another concentration of hers: a sustained spell
        var other = EffectPortal.CreateChild(EffectType.Concentration, "Sustaining Ward", null, (int?)null,
            ConcentrationBehavior.CreateSustainedConcentrationState("Ward", null, 0, 0));
        alia.Effects.AddEffect(other);
        alia = await alia.SaveAsync();

        var action = await Extended.CreateAsync(_tableId, new ExtendedActionSettings { Name = "Ward of the Keep", Kind = ExtendedActionKind.Ritual });
        var joined = await Extended.JoinAsync(action.Id, alia.Id);

        Assert.AreEqual(1, joined.Participants.Count);
        var participant = joined.Participants[0];
        Assert.AreEqual(alia.Id, participant.CharacterId);
        Assert.AreEqual("Alia", participant.Name);
        Assert.AreEqual(Start, participant.JoinedAtSeconds);

        var character = await Characters.FetchAsync(alia.Id);
        var held = character.Effects.FirstOrDefault(e => e.Id == participant.ConcentrationId);
        Assert.IsNotNull(held, "the action's concentration is on her");
        Assert.AreEqual(EffectType.Concentration, held!.EffectType);
        Assert.AreEqual("Ritual: Ward of the Keep", held.Name);
        var state = ConcentrationState.FromJson(held.BehaviorState);
        Assert.IsNotNull(state);
        Assert.AreEqual(ExtendedActions.ConcentrationType, state!.ConcentrationType);
        Assert.AreEqual(action.Id.ToString(), state.DeferredActionPayload, "the action id");
        Assert.IsNull(character.Effects.FirstOrDefault(e => e.Id == other.Id), "joining ended her other concentration");
        Assert.AreEqual(ExtendedActions.ConcentrationType, character.GetConcentrationType(), "the sustained type");
    }

    [TestMethod]
    public async Task Join_Refusals()
    {
        await InitAsync();
        var alia = await AliaAsync();
        var far = Characters.Create(42);
        far.Name = "Far";
        far = await far.SaveAsync();

        var action = await Extended.CreateAsync(_tableId, new ExtendedActionSettings { Name = "Ward of the Keep", Kind = ExtendedActionKind.Ritual });
        var second = await Extended.CreateAsync(_tableId, new ExtendedActionSettings { Name = "The Second Ward", Kind = ExtendedActionKind.Ritual });

        // Not at the table
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Extended.JoinAsync(action.Id, far.Id));
        StringAssert.Contains(ex.Message, "isn't at the table");
        // In it already
        await Extended.JoinAsync(action.Id, alia.Id);
        ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Extended.JoinAsync(action.Id, alia.Id));
        StringAssert.Contains(ex.Message, "already working on");
        // In another extended action at a time
        ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Extended.JoinAsync(second.Id, alia.Id));
        StringAssert.Contains(ex.Message, "another extended action");
        // A player for another player's character
        SignIn(43, GameMechanics.Player.Roles.Player);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Extended.JoinAsync(action.Id, alia.Id));
    }

    [TestMethod]
    public async Task Leave_AHackDropsTheOne_WhoLeaves()
    {
        await InitAsync();
        var log = LoggedFrom(_tableId);
        var alia = await AliaAsync();
        var action = await Extended.CreateAsync(_tableId, new ExtendedActionSettings { Name = "The Guild's Ledger", Kind = ExtendedActionKind.Hack });
        action = await Extended.JoinAsync(action.Id, alia.Id);
        var concentrationId = action.Participants[0].ConcentrationId;

        var left = await Extended.LeaveAsync(action.Id, alia.Id);

        Assert.AreEqual(ExtendedActionStatus.Running, left.Status, "a hack's leaving drops the one, it goes on");
        Assert.IsEmpty(left.Participants);
        var character = await Characters.FetchAsync(alia.Id);
        Assert.IsNull(character.Effects.FirstOrDefault(e => e.Id == concentrationId), "the concentration is off");
        Assert.IsTrue(log.Any(m => m.Message == "Alia leaves The Guild's Ledger."), "logged");
    }

    [TestMethod]
    public async Task Leave_ARitualIsRuinedByIt()
    {
        await InitAsync();
        var log = LoggedFrom(_tableId);
        var (action, alia) = await RitualWithAliaAsync();
        Assert.IsTrue(ExtendedActions.LeavingRuins(action), "the leaving screen warns (decision 28)");

        var left = await Extended.LeaveAsync(action.Id, alia.Id);

        Assert.AreEqual(ExtendedActionStatus.Ruined, left.Status);
        Assert.IsNotNull(left.EndedAtSeconds);
        Assert.IsTrue(log.Any(m => m.Message == "The ritual Ward of the Keep is ruined: Alia left."), "logged");
        var character = await Characters.FetchAsync(alia.Id);
        Assert.IsNull(character.GetConcentrationType(), "no concentration left");
    }

    // ----- steps -----

    [TestMethod]
    public async Task Step_SvJoinsTheRunningAV_RiskOnAFailure()
    {
        await InitAsync();
        var (action, alia) = await RitualWithAliaAsync();

        RollFor(alia.Id, sv: 5, tv: 8);
        var first = await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding" });
        Assert.AreEqual(5, first.SuccessValue);
        Assert.AreEqual(5, first.RunningAV);
        StringAssert.Contains(first.Message, "takes a step in Ward of the Keep");
        StringAssert.Contains(first.Message, "SV +5; AV 5.");

        AdvanceClock(60); // the step time passes between the steps
        RollFor(alia.Id, sv: -2, tv: 8);
        var second = await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding" });
        Assert.AreEqual(-2, second.SuccessValue);
        Assert.AreEqual(3, second.RunningAV, "the bad SV joins the running AV");

        var stored = await Actions.GetAsync(action.Id);
        Assert.AreEqual(3, stored.RunningAV);
        Assert.AreEqual(2, stored.Steps.Count);
        Assert.AreEqual(1, stored.Risk, "a failed step adds the risk per failure");
        Assert.AreEqual("Warding", stored.Steps[0].Skill);
        Assert.IsFalse(stored.Steps[0].ByGm);
        Assert.AreEqual(alia.Id, stored.Steps[0].CharacterId);
        var warding = SkillCheckContext.Find(alia, "Warding")!.AbilityScore;
        Assert.AreEqual(0, stored.Steps[0].AbilityScore - warding, "the first step: no penalty");
        Assert.AreEqual(-1, stored.Steps[1].AbilityScore - warding, "the second: the -1 (a step is an action like any)");
    }

    [TestMethod]
    public async Task Step_StepTvRises_AndSkippedComponentsAddOneTv()
    {
        await InitAsync();
        var guano = (await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Bat guano", ItemType = ItemType.Miscellaneous, IsActive = true
        })).Id;
        var (action, alia) = await RitualWithAliaAsync(s => s with
        {
            StepTVRise = 2,
            StepComponents = [new PowerComponent { ItemTemplateId = guano, Quantity = 1 }]
        });
        await ItemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = guano, OwnerCharacterId = alia.Id, StackSize = 3
        });

        RollFor(alia.Id, sv: 0, tv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding" });
        AdvanceClock(60);
        RollFor(alia.Id, sv: 0, tv: 10);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding" });
        AdvanceClock(60);
        RollFor(alia.Id, sv: 0, tv: 13);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding", SkipComponents = true });

        var stored = await Actions.GetAsync(action.Id);
        Assert.AreEqual(8, stored.Steps[0].TV, "the step TV");
        Assert.AreEqual(10, stored.Steps[1].TV, "the rise after one step");
        Assert.AreEqual(13, stored.Steps[2].TV, "the rise plus the skipped components' +1");
        Assert.IsTrue(stored.Steps[2].SkippedComponents);
        var left = (await ItemDal.GetCharacterItemsAsync(alia.Id))
            .Where(i => i.ItemTemplateId == guano).Sum(i => i.StackSize);
        Assert.AreEqual(1, left, "two used up, the skipped one not");
    }

    [TestMethod]
    public async Task Step_RefusedUntilTheStepTimePasses()
    {
        await InitAsync();
        var (action, alia) = await RitualWithAliaAsync();

        RollFor(alia.Id, sv: 0, tv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding" });

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding" }));
        StringAssert.Contains(ex.Message, "can't take another step in Ward of the Keep for 1 minute");

        AdvanceClock(30);
        ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding" }));
        StringAssert.Contains(ex.Message, "for 30 seconds");

        AdvanceClock(30);
        RollFor(alia.Id, sv: 1, tv: 8);
        var result = await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding" });
        Assert.AreEqual(1, result.SuccessValue);
    }

    [TestMethod]
    public async Task Step_PoolCostsSpent_OrRefused()
    {
        await InitAsync();
        var (action, alia) = await RitualWithAliaAsync(s => s with { StepCosts = [new PowerPoolCost { Pool = Fire, Amount = 2 }] });

        RollFor(alia.Id, sv: 0, tv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding" });

        var character = await Characters.FetchAsync(alia.Id);
        var pool = character.Pools.Single(p => p.Kind == Fire);
        Assert.AreEqual(3, pool.Current, "2 of the Fire Mana spent whatever the roll");
        Assert.AreEqual(5, pool.Max);

        // A pool that can't pay refuses the step
        var poor = await CharacterAsync("Bo", 42, false, ("Warding", 1), ("Fire Mana", 1));
        action = await Extended.JoinAsync(action.Id, poor.Id);
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.TakeStepAsync(action.Id, poor.Id, new ExtendedActionStepRequest { Skill = "Warding" }));
        StringAssert.Contains(ex.Message, "only 1 in Fire Mana");
    }

    [TestMethod]
    public async Task StepCosts_TwoOnOnePool_AreOneCostOfTheSum()
    {
        await InitAsync();
        var (action, alia) = await RitualWithAliaAsync(s => s with
        {
            StepCosts = [new PowerPoolCost { Pool = Fire, Amount = 2 }, new PowerPoolCost { Pool = Fire, Amount = 1 }]
        });

        // Stored merged: one cost of the sum
        var stored = await Actions.GetAsync(action.Id);
        Assert.HasCount(1, stored.StepCosts);
        var cost = stored.StepCosts[0];
        Assert.AreEqual(Fire, cost.Pool);
        Assert.AreEqual(3, cost.Amount);

        // Checked and paid as the sum
        RollFor(alia.Id, sv: 0, tv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding" });
        var character = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(2, character.Pools.Single(p => p.Kind == Fire).Current, "3 of the 5 spent whatever the roll");

        // A character with less in the pool is refused the sum
        var poor = await CharacterAsync("Bo", 42, false, ("Warding", 1), ("Fire Mana", 2));
        await Extended.JoinAsync(action.Id, poor.Id);
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.TakeStepAsync(action.Id, poor.Id, new ExtendedActionStepRequest { Skill = "Warding" }));
        StringAssert.Contains(ex.Message, "only 2 in Fire Mana (3 needed)");
    }

    [TestMethod]
    public async Task Step_PowerPouredIntoARitual_JoinsThePowerHeld()
    {
        await InitAsync();
        var (action, alia) = await RitualWithAliaAsync();

        RollFor(alia.Id, sv: 0, tv: 8);
        var result = await Extended.TakeStepAsync(action.Id, alia.Id,
            new ExtendedActionStepRequest { Skill = "Warding", Power = 2 });

        var stored = await Actions.GetAsync(action.Id);
        Assert.AreEqual(2, stored.PowerHeld, "decision 59: the ritual gathers power");
        Assert.AreEqual(2, stored.Steps[0].PowerAdded);
        StringAssert.Contains(result.Message, "2 power poured in");
    }

    [TestMethod]
    public async Task Step_PowerIsRefusedForANonRitual()
    {
        await InitAsync();
        var alia = await AliaAsync();
        var action = await Extended.CreateAsync(_tableId, new ExtendedActionSettings { Name = "The Guild's Ledger", Kind = ExtendedActionKind.Hack });
        await Extended.JoinAsync(action.Id, alia.Id);

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding", Power = 2 }));
        StringAssert.Contains(ex.Message, "Only a ritual can gather power");
    }

    // ----- stage 8b: outside sources and the risk the power held adds -----

    private const string PlaneOfFire = "plane-of-fire";

    /// <summary>The "Plane of Fire" source at the table, holding <paramref name="current"/> of its limit
    /// <paramref name="max"/> (no recharge), at the table's clock.</summary>
    private async Task SourceAtTableAsync(int max, int current, List<SourceOutage>? outages = null)
    {
        await Services!.GetRequiredService<IPowerSourceDal>().SaveSourceAsync(new PowerSource
        {
            Id = PlaneOfFire, Name = "Plane of Fire", Tag = PowerTags.Magical
        });
        await Tables.SetPowerSourceStateAsync(_tableId, PlaneOfFire,
            new PowerSourceState { Max = max, Current = current, AsOfSeconds = Start, Outages = outages ?? [] });
    }

    [TestMethod]
    public async Task Step_SourcePower_PaidFromTheTablesSource_ItsAmountGoesDown()
    {
        await InitAsync();
        await SourceAtTableAsync(max: 10, current: 7);
        var (action, alia) = await RitualWithAliaAsync();

        RollFor(alia.Id, sv: 0, tv: 8);
        var result = await Extended.TakeStepAsync(action.Id, alia.Id,
            new ExtendedActionStepRequest { Skill = "Warding", Power = 3, PowerPool = PowerPools.Source(PlaneOfFire) });

        var stored = await Actions.GetAsync(action.Id);
        Assert.AreEqual(3, stored.PowerHeld, "source power counts toward the power held like any other");
        Assert.AreEqual(3, stored.SourcePowerHeld);
        Assert.AreEqual(3, stored.Steps[0].PowerAdded);
        Assert.AreEqual("Plane of Fire", stored.Steps[0].PowerSourceName, "the step records the source by name");
        StringAssert.Contains(result.Message, "3 power from the Plane of Fire", "the step's line names it");

        var table = await Tables.GetTableAsync(_tableId);
        Assert.AreEqual(4, PowerSources.Current(table.Sources[PlaneOfFire], TableClock()),
            "the limited source's amount went down");
    }

    [TestMethod]
    public async Task Step_SourcePower_RefusedWhenCutOffOrShort()
    {
        await InitAsync();
        await SourceAtTableAsync(max: 10, current: 7);
        var (action, alia) = await RitualWithAliaAsync();
        var source = PowerPools.Source(PlaneOfFire);

        // A limited source with too little left: refused before anything is paid
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.TakeStepAsync(action.Id, alia.Id,
                new ExtendedActionStepRequest { Skill = "Warding", Power = 8, PowerPool = source }));
        StringAssert.Contains(ex.Message, "Plane of Fire has only 7 left (8 needed)");

        // Cut off for the table: refused
        await SourceAtTableAsync(max: 10, current: 7, outages: [new SourceOutage { From = Start - 10 }]);
        ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.TakeStepAsync(action.Id, alia.Id,
                new ExtendedActionStepRequest { Skill = "Warding", Power = 3, PowerPool = source }));
        StringAssert.Contains(ex.Message, "Plane of Fire is cut off here");

        // Cut off for the character alone (the table's restored): refused
        await SourceAtTableAsync(max: 10, current: 7);
        alia = await Characters.FetchAsync(alia.Id);
        alia.CutOffFromSource(PlaneOfFire, null);
        alia = await alia.SaveAsync();
        ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.TakeStepAsync(action.Id, alia.Id,
                new ExtendedActionStepRequest { Skill = "Warding", Power = 3, PowerPool = source }));
        StringAssert.Contains(ex.Message, "cut off from this character");

        // The refusals paid nothing
        var table = await Tables.GetTableAsync(_tableId);
        Assert.AreEqual(7, PowerSources.Current(table.Sources[PlaneOfFire], TableClock()));
        Assert.AreEqual(0, (await Actions.GetAsync(action.Id)).PowerHeld);
    }

    [TestMethod]
    public async Task Step_CostNamingASource_PaidFromIt_RefusedWhenShort()
    {
        await InitAsync();
        await SourceAtTableAsync(max: 10, current: 6);
        var (action, alia) = await RitualWithAliaAsync(s => s with
        {
            StepCosts = [new PowerPoolCost { Pool = PowerPools.Source(PlaneOfFire), Amount = 2 }]
        });

        // The cost is paid from the source whatever the roll
        RollFor(alia.Id, sv: 0, tv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding" });
        Assert.AreEqual(4, PowerSources.Current((await Tables.GetTableAsync(_tableId)).Sources[PlaneOfFire], TableClock()));

        // The cost and the power poured in from the same source are one payment: 2 + 1 of the 4 left
        AdvanceClock(60);
        RollFor(alia.Id, sv: 0, tv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id,
            new ExtendedActionStepRequest { Skill = "Warding", Power = 1, PowerPool = PowerPools.Source(PlaneOfFire) });
        Assert.AreEqual(1, PowerSources.Current((await Tables.GetTableAsync(_tableId)).Sources[PlaneOfFire], TableClock()));

        // Too little left for the cost: the step is refused, nothing paid
        AdvanceClock(60);
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding" }));
        StringAssert.Contains(ex.Message, "Plane of Fire has only 1 left (2 needed)");
        Assert.AreEqual(1, PowerSources.Current((await Tables.GetTableAsync(_tableId)).Sources[PlaneOfFire], TableClock()));
    }

    [TestMethod]
    public async Task Step_RiskRisesWithThePowerHeld_AtEachMultipleOfPowerPerRisk()
    {
        await InitAsync();
        // PowerPerRisk 3: the risk rises by 1 at every 3 power held (decisions 27 and 60)
        var (action, alia) = await RitualWithAliaAsync(s => s with { PowerPerRisk = 3 });
        var log = LoggedFrom(_tableId);

        RollFor(alia.Id, sv: 0, tv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding", Power = 3 });
        var stored = await Actions.GetAsync(action.Id);
        Assert.AreEqual(3, stored.PowerHeld);
        Assert.AreEqual(1, stored.Risk, "the risk rose by 1 at the first multiple");
        Assert.IsTrue(log.Any(m => m.GmOnly && m.Message == "The risk of Ward of the Keep is 1 (power held 3)."),
            "the risk the power adds is logged GM-only");

        // 2 more (5 held): no new multiple, the risk stands
        AdvanceClock(60);
        RollFor(alia.Id, sv: 0, tv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding", Power = 2 });
        stored = await Actions.GetAsync(action.Id);
        Assert.AreEqual(5, stored.PowerHeld);
        Assert.AreEqual(1, stored.Risk);

        // 1 more (6 held): the second multiple
        AdvanceClock(60);
        RollFor(alia.Id, sv: 0, tv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding", Power = 1 });
        stored = await Actions.GetAsync(action.Id);
        Assert.AreEqual(6, stored.PowerHeld);
        Assert.AreEqual(2, stored.Risk, "the risk rose again at the second multiple");

        // A failed step adds its risk per failure as well
        AdvanceClock(60);
        RollFor(alia.Id, sv: -2, tv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding" });
        stored = await Actions.GetAsync(action.Id);
        Assert.AreEqual(3, stored.Risk, "the failed step's RiskPerFailure on top");
    }

    [TestMethod]
    public async Task Step_SourcePowerCountsDouble_TowardTheRisk()
    {
        await InitAsync();
        await SourceAtTableAsync(max: 100, current: 100);
        // PowerPerRisk 4: 4 power from a source counts as 8 toward the risk, so it rises by 2 at once
        var (action, alia) = await RitualWithAliaAsync(s => s with { PowerPerRisk = 4 });

        RollFor(alia.Id, sv: 0, tv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id,
            new ExtendedActionStepRequest { Skill = "Warding", Power = 4, PowerPool = PowerPools.Source(PlaneOfFire) });

        var stored = await Actions.GetAsync(action.Id);
        Assert.AreEqual(4, stored.PowerHeld, "it counts toward the power held once");
        Assert.AreEqual(4, stored.SourcePowerHeld, "and is kept apart, to count twice toward the risk");
        Assert.AreEqual(2, stored.Risk, "source power counted twice: 8 at PowerPerRisk 4 is two multiples");
    }

    [TestMethod]
    public async Task Step_PowerPerRiskZero_AddsNoRisk()
    {
        await InitAsync();
        await SourceAtTableAsync(max: 100, current: 100);
        var (action, alia) = await RitualWithAliaAsync(s => s with { PowerPerRisk = 0 });

        RollFor(alia.Id, sv: 0, tv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id,
            new ExtendedActionStepRequest { Skill = "Warding", Power = 10, PowerPool = PowerPools.Source(PlaneOfFire) });

        var stored = await Actions.GetAsync(action.Id);
        Assert.AreEqual(10, stored.PowerHeld);
        Assert.AreEqual(0, stored.Risk, "0: the power adds no risk");
    }

    [TestMethod]
    public async Task Dal_PowerPerRiskAndSourcePowerHeld_RoundTrip()
    {
        await InitAsync();
        var action = await Actions.AddAsync(new ExtendedAction
        {
            TableId = _tableId,
            Name = "Ward of the Keep",
            Kind = ExtendedActionKind.Ritual,
            PowerPerRisk = 3,
            SourcePowerHeld = 4,
            Steps = [new ExtendedActionStep { CharacterId = 1, CharacterName = "Alia", Skill = "Warding", PowerAdded = 4, PowerSourceName = "Plane of Fire" }]
        });

        var read = await Actions.GetAsync(action.Id);
        Assert.AreEqual(3, read.PowerPerRisk);
        Assert.AreEqual(4, read.SourcePowerHeld);
        Assert.AreEqual("Plane of Fire", read.Steps[0].PowerSourceName);
    }

    [TestMethod]
    public void StoredRow_WithoutPowerPerRisk_ReadsTheDefaultFive()
    {
        // A row stored before the setting (stage 8b): the JSON names no PowerPerRisk, and the property
        // initializer gives it 5 (System.Text.Json leaves what the JSON doesn't name alone)
        var action = JsonSerializer.Deserialize<ExtendedAction>(
            """{"Name": "Ward of the Keep", "Kind": 0, "Status": 0, "RiskPerFailure": 1, "PowerHeld": 7}""");
        Assert.AreEqual(5, action!.PowerPerRisk);
        Assert.AreEqual(0, action.SourcePowerHeld);

        var ritual = JsonSerializer.Deserialize<PowerRitual>("""{"StepTV": 8, "RiskPerFailure": 1}""");
        Assert.AreEqual(5, ritual!.PowerPerRisk);
    }

    [TestMethod]
    public void PowerRiskRise_EveryMultiple_SourcePowerCountsDouble()
    {
        Assert.AreEqual(0, ExtendedActions.PowerRiskRise(0, 0, 4, 0, 5), "under the first multiple");
        Assert.AreEqual(1, ExtendedActions.PowerRiskRise(0, 0, 5, 0, 5), "the first multiple");
        Assert.AreEqual(2, ExtendedActions.PowerRiskRise(5, 0, 15, 0, 5), "two more multiples");
        Assert.AreEqual(2, ExtendedActions.PowerRiskRise(0, 0, 5, 5, 5), "source power counts twice: 10 at PowerPerRisk 5");
        Assert.AreEqual(2, ExtendedActions.PowerRiskRise(0, 0, 4, 4, 4), "4 from a source at PowerPerRisk 4 counts as 8");
        Assert.AreEqual(0, ExtendedActions.PowerRiskRise(0, 0, 20, 0, 0), "0: the power adds no risk");
        Assert.AreEqual(16, ExtendedActions.RiskPower(12, 4), "the power held plus the source power counted twice");
    }

    [TestMethod]
    public void BacklashLine_NamesTheSourcesThePowerCameFrom()
    {
        var action = new ExtendedAction
        {
            Name = "Ward of the Keep",
            PowerHeld = 12,
            SourcePowerHeld = 4,
            Risk = 5,
            Steps =
            [
                new ExtendedActionStep { CharacterName = "Alia", PowerAdded = 4, PowerSourceName = "Plane of Fire" },
                new ExtendedActionStep { CharacterName = "Alia", PowerAdded = 3 }
            ]
        };
        Assert.AreEqual("Ward of the Keep holds 12 power (4 from the Plane of Fire), risk 5: the backlash is the GM's to decide.",
            ExtendedActions.BacklashLine(action));

        // No source power: the line as it was
        action.SourcePowerHeld = 0;
        action.Steps[0].PowerSourceName = null;
        Assert.AreEqual("Ward of the Keep holds 12 power, risk 5: the backlash is the GM's to decide.",
            ExtendedActions.BacklashLine(action));
    }

    [TestMethod]
    public void StepLine_NamesTheSourceThePowerCameFrom()
    {
        var action = new ExtendedAction { Name = "Ward of the Keep" };
        Assert.AreEqual(
            "Alia takes a step in Ward of the Keep: Warding 12 + 2 = 14 vs TV 9, SV +5, 7 power from the Plane of Fire; AV 11.",
            ExtendedActions.StepLine(action, "Alia", "Warding", 12, 2, 9, 5, 7, false, 11, "Plane of Fire"));
        // Without a source, as before
        Assert.Contains("7 power poured in",
            ExtendedActions.StepLine(action, "Alia", "Warding", 12, 2, 9, 5, 7, false, 11));
    }

    [TestMethod]
    public async Task Step_ComponentsNotOnHand_RefuseOfferingTheSkip()
    {
        await InitAsync();
        var guano = (await Services!.GetRequiredService<IItemTemplateDal>().SaveTemplateAsync(new ItemTemplate
        {
            Name = "Bat guano", ItemType = ItemType.Miscellaneous, IsActive = true
        })).Id;
        var (action, alia) = await RitualWithAliaAsync(s => s with { StepComponents = [new PowerComponent { ItemTemplateId = guano, Quantity = 2 }] });

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding" }));
        StringAssert.Contains(ex.Message, "doesn't have 2 Bat guano to hand: skip the components (+1 TV)");

        RollFor(alia.Id, sv: 0, tv: 9);
        var result = await Extended.TakeStepAsync(action.Id, alia.Id,
            new ExtendedActionStepRequest { Skill = "Warding", SkipComponents = true });
        StringAssert.Contains(result.Message, "components skipped (+1 TV)");
    }

    [TestMethod]
    public async Task Step_SkillRefusals()
    {
        await InitAsync();
        var (action, alia) = await RitualWithAliaAsync(s => s with { Skills = ["Lore"] });

        // A skill the action doesn't list
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding" }));
        StringAssert.Contains(ex.Message, "isn't one of Ward of the Keep's skills");

        // A skill the character can't check
        ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Lore" }));
        StringAssert.Contains(ex.Message, "can't check Lore");

        // Nothing picked
        ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest()));
        StringAssert.Contains(ex.Message, "Pick a skill");
    }

    [TestMethod]
    public async Task RollStepFor_GmRollsAPlayerCharacterWithoutABoost_AnNpcWithOne()
    {
        await InitAsync();
        var (action, alia) = await RitualWithAliaAsync();

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.RollStepForAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding", Boost = 1 }));
        StringAssert.Contains(ex.Message, "without a boost");

        var guard = await CharacterAsync("Guard", 42, isNpc: true, ("Warding", 3));
        action = await Extended.JoinAsync(action.Id, guard.Id);

        RollFor(guard.Id, sv: 1, tv: 8, boost: 1);
        var result = await Extended.RollStepForAsync(action.Id, guard.Id, new ExtendedActionStepRequest { Skill = "Warding", Boost = 1 });
        Assert.AreEqual(1, result.SuccessValue);
        var stored = await Actions.GetAsync(action.Id);
        Assert.IsTrue(stored.Steps[^1].ByGm, "recorded as the GM's roll");
    }

    [TestMethod]
    public async Task CallStep_RecordsWhoseStepItIs_ClearedWhenTheyStep()
    {
        await InitAsync();
        var (action, alia) = await RitualWithAliaAsync();

        var called = await Extended.CallStepAsync(action.Id, alia.Id);
        Assert.AreEqual(alia.Id, called.CalledCharacterId);

        RollFor(alia.Id, sv: 0, tv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding" });
        var stored = await Actions.GetAsync(action.Id);
        Assert.IsNull(stored.CalledCharacterId, "cleared when they step");

        called = await Extended.CallStepAsync(action.Id, null);
        Assert.IsNull(called.CalledCharacterId, "null clears the call");
    }

    [TestMethod]
    public async Task Step_OnAnEndedActionIsRefused()
    {
        await InitAsync();
        var (action, alia) = await RitualWithAliaAsync();
        await Extended.CompleteAsync(action.Id);

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding" }));
        StringAssert.Contains(ex.Message, "is complete");
    }

    // ----- broken concentrations (decision 28) -----

    [TestMethod]
    public async Task CheckBreaks_RuinsARitual_DropsTheOneOfAHack()
    {
        await InitAsync();
        var log = LoggedFrom(_tableId);
        var ritual = await RitualWithAliaAsync();
        // A step pouring power in, so the ruin carries the GM's line (decision 27)
        RollFor(ritual.Alia.Id, sv: 0, tv: 8);
        await Extended.TakeStepAsync(ritual.Action.Id, ritual.Alia.Id,
            new ExtendedActionStepRequest { Skill = "Warding", Power = 2 });

        var bo = await CharacterAsync("Bo", 42, false, ("Warding", 3));
        var hack = await Extended.CreateAsync(_tableId, new ExtendedActionSettings { Name = "The Guild's Ledger", Kind = ExtendedActionKind.Hack });
        hack = await Extended.JoinAsync(hack.Id, bo.Id);

        // Bo's concentration breaks (as any action's or a wound's would): the hack drops him, it goes on
        var boRow = await Characters.FetchAsync(bo.Id);
        boRow.Effects.RemoveEffect(hack.Participants[0].ConcentrationId);
        boRow = await boRow.SaveAsync();

        var lines = await Extended.CheckBreaksAsync(_tableId);

        var dropped = await Actions.GetAsync(hack.Id);
        Assert.AreEqual(ExtendedActionStatus.Running, dropped.Status, "a hack just drops the one");
        Assert.IsEmpty(dropped.Participants);
        Assert.IsTrue(lines.Contains("Bo is out of The Guild's Ledger (broke)."));
        Assert.AreEqual(ExtendedActionStatus.Running, (await Actions.GetAsync(ritual.Action.Id)).Status, "Alia's ritual goes on");

        // Now Alia's breaks: her ritual is ruined
        var aliaRow = await Characters.FetchAsync(ritual.Alia.Id);
        aliaRow.Effects.RemoveEffect(ritual.Action.Participants[0].ConcentrationId);
        aliaRow = await aliaRow.SaveAsync();
        lines = await Extended.CheckBreaksAsync(_tableId);

        var ruined = await Actions.GetAsync(ritual.Action.Id);
        Assert.AreEqual(ExtendedActionStatus.Ruined, ruined.Status, "a ritual is ruined by a break");
        Assert.IsNotNull(ruined.EndedAtSeconds);
        Assert.IsTrue(lines.Contains("The ritual Ward of the Keep is ruined: Alia's concentration broke."));
        Assert.IsTrue(log.Any(m => m.GmOnly && m.Message.Contains("the backlash is the GM's to decide")),
            "the GM's line is the GM's only (decision 27)");

        aliaRow = await Characters.FetchAsync(ritual.Alia.Id);
        Assert.IsNull(aliaRow.GetConcentrationType(), "her concentration is off");
    }

    [TestMethod]
    public async Task CheckBreaks_TheGoneOrDeadAreBrokeOff()
    {
        await InitAsync();
        var (action, alia) = await RitualWithAliaAsync();

        await Services!.GetRequiredService<ICharacterDal>().DeleteCharacterAsync(alia.Id);

        var lines = await Extended.CheckBreaksAsync(_tableId);
        var ruined = await Actions.GetAsync(action.Id);
        Assert.AreEqual(ExtendedActionStatus.Ruined, ruined.Status);
        Assert.IsTrue(lines.Contains("The ritual Ward of the Keep is ruined: Alia is gone."));
    }

    [TestMethod]
    public async Task CheckBreaks_TheTableClockSettlesThem()
    {
        await InitAsync();
        var (action, alia) = await RitualWithAliaAsync();
        var aliaRow = await Characters.FetchAsync(alia.Id);
        aliaRow.Effects.RemoveEffect(action.Participants[0].ConcentrationId);
        aliaRow = await aliaRow.SaveAsync();

        // The table's clock moves (the stage 7 hook, as PowerPlaces'): the break is settled without anyone reading the action
        var time = Services!.GetRequiredService<TableTimeService>();
        var result = await time.AdvanceTimeAsync(_tableId, 60);

        Assert.IsTrue(result.Changed);
        var ruined = await Actions.GetAsync(action.Id);
        Assert.AreEqual(ExtendedActionStatus.Ruined, ruined.Status);
    }

    [TestMethod]
    public async Task Change_RefusedAfterSettledBreaks_StillPublishes()
    {
        await InitAsync();
        var subscriber = Services!.GetRequiredService<ITimeEventSubscriber>();
        await subscriber.ConnectAsync();
        await subscriber.SubscribeAsync();
        var updates = new List<TableUpdateMessage>();
        subscriber.TableUpdateReceived += (_, m) => updates.Add(m);

        var (action, alia) = await RitualWithAliaAsync();
        // Alia's concentration breaks: settling it ruins the ritual, so completing is refused - but the
        // settled break is a change the pages must read again, and it is published before the refusal
        var aliaRow = await Characters.FetchAsync(alia.Id);
        aliaRow.Effects.RemoveEffect(action.Participants[0].ConcentrationId);
        aliaRow = await aliaRow.SaveAsync();

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Extended.CompleteAsync(action.Id));
        StringAssert.Contains(ex.Message, "is ruined");
        Assert.IsTrue(updates.Any(m => m.TableId == _tableId && m.UpdateType == ExtendedActions.UpdateType),
            "the settled break is published even though the change is refused");
    }

    [TestMethod]
    public async Task CheckBreaks_NeverThrows()
    {
        await InitAsync();
        // A table that doesn't exist: nothing to settle, no failure (it logs a warning instead)
        var lines = await Extended.CheckBreaksAsync(Guid.NewGuid());
        Assert.IsEmpty(lines);
    }

    // ----- ending -----

    [TestMethod]
    public async Task Complete_OutcomeIsRunningAvAgainstTheTv_AndTheConcentrationsComeOff()
    {
        await InitAsync();
        var log = LoggedFrom(_tableId);
        var (action, alia) = await RitualWithAliaAsync(s => s with { TV = 15 });
        var concentrationId = action.Participants[0].ConcentrationId;

        RollFor(alia.Id, sv: 10, tv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding", Power = 2 });
        AdvanceClock(60);
        RollFor(alia.Id, sv: 3, tv: 8);
        await Extended.TakeStepAsync(action.Id, alia.Id, new ExtendedActionStepRequest { Skill = "Warding" });

        SignIn(43, GameMechanics.Player.Roles.Player);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Extended.CompleteAsync(action.Id));
        SignIn(42, GameMechanics.Player.Roles.GameMaster, GameMechanics.Player.Roles.Player);

        var completed = await Extended.CompleteAsync(action.Id);

        Assert.AreEqual(ExtendedActionStatus.Completed, completed.Status);
        Assert.AreEqual(13, completed.RunningAV);
        Assert.AreEqual(-2, completed.OutcomeSV, "SV = running AV - TV (decision 26)");
        Assert.IsNotNull(completed.EndedAtSeconds);
        Assert.IsTrue(log.Any(m => m.Message == "Ward of the Keep is complete: AV 13 vs TV 15, SV -2. 2 power held."));
        var character = await Characters.FetchAsync(alia.Id);
        Assert.IsNull(character.Effects.FirstOrDefault(e => e.Id == concentrationId), "the concentration is off, no penalty");
        Assert.IsNull(character.GetConcentrationType());

        // Completing twice is refused
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Extended.CompleteAsync(action.Id));
        StringAssert.Contains(ex.Message, "is complete");
    }

    [TestMethod]
    public async Task Abandon_EndsItAndTakesTheConcentrationsOff()
    {
        await InitAsync();
        var log = LoggedFrom(_tableId);
        var (action, alia) = await RitualWithAliaAsync();
        var concentrationId = action.Participants[0].ConcentrationId;

        var abandoned = await Extended.AbandonAsync(action.Id);

        Assert.AreEqual(ExtendedActionStatus.Abandoned, abandoned.Status);
        Assert.IsNotNull(abandoned.EndedAtSeconds);
        Assert.IsTrue(log.Any(m => m.Message == "Ward of the Keep is abandoned."));
        var character = await Characters.FetchAsync(alia.Id);
        Assert.IsNull(character.Effects.FirstOrDefault(e => e.Id == concentrationId));
    }

    // ----- the players' view -----

    [TestMethod]
    public async Task PlayersView_HidesTheTvAndTheRisk()
    {
        await InitAsync();
        var (action, _) = await RitualWithAliaAsync(s => s with { HideTV = true, TV = 15 });
        await Extended.SetRiskAsync(action.Id, 3);
        await Extended.CreateAsync(_tableId, new ExtendedActionSettings { Name = "The Guild's Ledger", Kind = ExtendedActionKind.Hack });

        var players = await Extended.GetForPlayersAsync(_tableId);
        Assert.AreEqual(2, players.Count);
        var ward = players.Single(a => a.Id == action.Id);
        Assert.AreEqual(0, ward.TV, "the hidden TV is left out");
        Assert.AreEqual(0, ward.Risk);
        Assert.AreEqual(0, ward.RiskPerFailure);
        Assert.AreEqual("Ward of the Keep", ward.Name, "the rest is theirs to see");

        var stored = await Actions.GetAsync(action.Id);
        Assert.AreEqual(15, stored.TV, "the stored action keeps it");
        Assert.AreEqual(3, stored.Risk);

        // Only the table's GM sees the details
        SignIn(43, GameMechanics.Player.Roles.Player);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Extended.GetForTableAsync(_tableId));
    }

    [TestMethod]
    public async Task PlayersView_LeavesOutTheHiddenNpc()
    {
        await InitAsync();
        var alia = await AliaAsync();
        var guard = await CharacterAsync("Guard", 42, isNpc: true, ("Warding", 3));
        var ghost = await CharacterAsync("Ghost", 42, false, ("Warding", 3));

        // The guard is hidden from the players (as the GM's visibility setter leaves an NPC)
        var guardRow = await Characters.FetchAsync(guard.Id);
        guardRow.VisibleToPlayers = false;
        guard = await guardRow.SaveAsync();

        var action = await Extended.CreateAsync(_tableId, new ExtendedActionSettings { Name = "Ward of the Keep", Kind = ExtendedActionKind.Ritual });
        action = await Extended.JoinAsync(action.Id, alia.Id);
        action = await Extended.JoinAsync(action.Id, guard.Id);
        action = await Extended.JoinAsync(action.Id, ghost.Id);

        // The hidden NPC steps, and the GM calls on them (the call stands when the players read)
        RollFor(guard.Id, sv: 1, tv: 8);
        await Extended.RollStepForAsync(action.Id, guard.Id, new ExtendedActionStepRequest { Skill = "Warding" });
        await Extended.CallStepAsync(action.Id, guard.Id);

        // The ghost is deleted since they joined: a gone character's entries are kept, by name
        await Services!.GetRequiredService<ICharacterDal>().DeleteCharacterAsync(ghost.Id);

        var players = await Extended.GetForPlayersAsync(_tableId);
        var ward = players.Single(a => a.Id == action.Id);
        Assert.IsFalse(ward.Participants.Any(p => p.CharacterId == guard.Id), "the hidden NPC is out of the participants");
        Assert.IsFalse(ward.Steps.Any(s => s.CharacterId == guard.Id), "the hidden NPC's steps are out");
        Assert.IsTrue(ward.Participants.Any(p => p.CharacterId == alia.Id), "the player's character stays");
        Assert.IsTrue(ward.Participants.Any(p => p.CharacterId == ghost.Id), "a gone character's entry is kept");
        Assert.IsNull(ward.CalledCharacterId, "the call on the hidden NPC is out of the copy");

        var stored = await Actions.GetAsync(action.Id);
        Assert.AreEqual(guard.Id, stored.CalledCharacterId, "the stored action keeps the call");
        Assert.IsTrue(stored.Participants.Any(p => p.CharacterId == guard.Id), "the stored action keeps the hidden NPC");
    }
}
