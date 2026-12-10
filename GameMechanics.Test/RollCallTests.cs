using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using GameMechanics.RollCalls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// The GM's calls for a roll (design/CALLED_ROLLS.md; Rocky 2026-12-10): not an action, boosts as normal, no
/// concentration skills, dead and passed-out characters skipped, an optional hidden TV, agents answer for their NPCs.
/// </summary>
[TestClass]
public class RollCallServiceTests : TestBase
{
    private const int Gm = 42;
    private const int PlayerA = 7;
    private const int PlayerB = 8;

    private readonly DeterministicDiceRoller _dice = new();
    private readonly List<ActivityLogMessage> _log = [];

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private async Task<(RollCallService service, Guid tableId)> SetupAsync()
    {
        var provider = InitServices();
        var table = await provider.GetRequiredService<ITableDal>().SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(),
            Name = "Roll Call Test",
            GameMasterId = Gm,
            CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy,
            Status = TableStatus.Active,
            CurrentRound = 3,
            StartTimeSeconds = 1_000_000
        });
        provider.GetRequiredService<IActivityLogService>().Subscribe(table.Id, m => _log.Add(m));
        return (provider.GetRequiredService<RollCallService>(), table.Id);
    }

    private async Task<int> AddCharacterAsync(Guid tableId, string name, int playerId = PlayerA, int ap = 5, int fat = 10,
        bool npc = false, bool hidden = false, bool passedOut = false, bool dead = false)
    {
        AsGm();
        var dp = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var character = dp.Create(playerId);
        character.Name = name;
        character = await character.SaveAsync();

        var dal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await dal.GetCharacterAsync(character.Id);
        dto.ActionPointMax = 10;
        dto.ActionPointAvailable = ap;
        dto.FatValue = fat;
        dto.IsNpc = npc;
        dto.VisibleToPlayers = !hidden;
        dto.IsPassedOut = passedOut;
        dto.DiedAtGameTime = dead ? 1_000_000 : null;
        await dal.SaveCharacterAsync(dto);

        await Services!.GetRequiredService<ITableDal>().AddCharacterToTableAsync(new TableCharacter
        {
            TableId = tableId,
            CharacterId = character.Id,
            PlayerId = playerId,
            JoinedAt = DateTime.UtcNow
        });
        return character.Id;
    }

    private void AsGm() =>
        SignIn(Gm, GameMechanics.Player.Roles.Administrator, GameMechanics.Player.Roles.GameMaster, GameMechanics.Player.Roles.Player);

    private void AsPlayer(int playerId) => SignIn(playerId, GameMechanics.Player.Roles.Player);

    private Task<CharacterEdit> FetchAsync(int id)
    {
        AsGm();
        return Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(id);
    }

    private async Task<int> ExpectedAsAsync(int characterId, string what)
    {
        var subject = RollCallService.Resolve(what, await Services!.GetRequiredService<ISkillDal>().GetAllSkillsAsync()).Subject!;
        return RollCallService.AbilityScoreFor(await FetchAsync(characterId), subject).AbilityScore!.Value;
    }

    private Task<RollCallResult> CallAsync(RollCallService service, Guid tableId, string what, int? tv, params int[] ids) =>
        CallAsync(service, new RollCallRequest(tableId, what, ids, tv));

    private Task<RollCallResult> CallAsync(RollCallService service, RollCallRequest request)
    {
        AsGm();
        return service.CallAsync(request);
    }

    // ---- Calling ----

    [TestMethod]
    public async Task CallAsync_ByGm_EveryoneWaitsAndTheTableIsTold()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        int bram = await AddCharacterAsync(tableId, "Bram", PlayerB);

        var result = await CallAsync(service, tableId, "Focus", 8, kara, bram);

        Assert.IsTrue(result.Succeeded, result.Error);
        var call = result.Call!;
        Assert.AreEqual("Focus", call.Subject.Name);
        Assert.AreEqual(3, call.CalledAtRound);
        Assert.IsFalse(call.IsClosed);
        Assert.IsTrue(call.Answers.All(a => a.Status == RollCallAnswerStatus.Waiting));
        Assert.IsTrue(_log.Any(l => !l.GmOnly && l.Message == "GM calls for Focus (TV 8): Kara, Bram"),
            string.Join("\n", _log.Select(l => l.Message)));
    }

    [TestMethod]
    public async Task CallAsync_NotTheGm_Refused()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");

        AsPlayer(PlayerA);
        var result = await service.CallAsync(new RollCallRequest(tableId, "Focus", [kara]));

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Error, "GM");
    }

    [TestMethod]
    public async Task CallAsync_CharacterNotAtTable_Refused()
    {
        var (service, tableId) = await SetupAsync();

        var result = await CallAsync(service, tableId, "Focus", 8, 99999);

        Assert.IsFalse(result.Succeeded);
    }

    [TestMethod]
    [DataRow(2, 0, ActionTakes.OneAction, "needs concentration")]
    [DataRow(0, 3, ActionTakes.OneAction, "needs concentration")]
    [DataRow(0, 0, ActionTakes.FullRound, "full round")]
    public async Task CallAsync_SkillWithConcentration_Refused(int preUse, int postUse, ActionTakes takes, string expected)
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        await Services!.GetRequiredService<ISkillDal>().SaveSkillAsync(new Skill
        {
            Id = "meditate",
            Name = "Meditate",
            Category = SkillCategory.Other,
            PrimaryAttribute = "WIL",
            PreUseConcentrationRounds = preUse,
            PostUseConcentrationRounds = postUse,
            Takes = takes
        });

        var result = await CallAsync(service, tableId, "Meditate", 8, kara);

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Error, expected);
        Assert.IsFalse((await service.CallableAsync()).Any(s => s.Name == "Meditate"), "The GM's picker leaves it out");
    }

    [TestMethod]
    public async Task CallableAsync_StandardSkillsFirstThenAttributes()
    {
        var (service, _) = await SetupAsync();

        var subjects = await service.CallableAsync();

        Assert.AreEqual(StandardSkills.All[0].Name, subjects[0].Name);
        Assert.IsTrue(subjects.Any(s => s.Name == "Focus" && !s.IsAttribute));
        CollectionAssert.AreEqual(RollCallSubject.Attributes.Select(a => a.Code).ToArray(),
            subjects.Where(s => s.IsAttribute).Select(s => s.Name).ToArray());
    }

    [TestMethod]
    public async Task CallAsync_DeadAndPassedOut_Skipped()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        int out1 = await AddCharacterAsync(tableId, "Dozy", passedOut: true);
        int dead = await AddCharacterAsync(tableId, "Gone", dead: true);

        var call = (await CallAsync(service, tableId, "Awareness", 8, kara, out1, dead)).Call!;

        Assert.AreEqual(RollCallAnswerStatus.Waiting, call.AnswerFor(kara)!.Status);
        Assert.AreEqual(RollCallAnswerStatus.Skipped, call.AnswerFor(out1)!.Status);
        Assert.AreEqual("passed out", call.AnswerFor(out1)!.Reason);
        Assert.AreEqual("dead", call.AnswerFor(dead)!.Reason);
        Assert.IsTrue(_log.Any(l => l.Message.Contains("Dozy (skipped: passed out)")));
    }

    [TestMethod]
    public async Task CallAsync_NobodyCanRoll_ClosedAtOnce()
    {
        var (service, tableId) = await SetupAsync();
        int dead = await AddCharacterAsync(tableId, "Gone", dead: true);

        var call = (await CallAsync(service, tableId, "Focus", 8, dead)).Call!;

        Assert.IsTrue(call.IsClosed);
    }

    // ---- Answering ----

    [TestMethod]
    public async Task AnswerAsync_NoBoost_RollsWithoutPayingOrCountingAnAction()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara", ap: 5, fat: 10);
        int expectedAs = await ExpectedAsAsync(kara, "Focus");
        var call = (await CallAsync(service, tableId, "Focus", 8, kara)).Call!;
        _dice.Queue4dFPlusResults(2);

        AsPlayer(PlayerA);
        var result = await service.AnswerAsync(call.CallId, kara);

        Assert.IsTrue(result.Succeeded, result.Error);
        var roll = result.Answer!.Roll!;
        Assert.AreEqual(expectedAs, roll.AbilityScore, "No multiple-action penalty, nothing added");
        Assert.AreEqual(expectedAs + 2, roll.Total);
        Assert.AreEqual(expectedAs + 2 - 8, roll.SuccessValue);
        Assert.AreEqual(RollCallRoller.Player, result.Answer.RolledBy);
        Assert.IsTrue(result.Call!.IsClosed, "Everyone has answered");

        var k = await FetchAsync(kara);
        Assert.AreEqual(5, k.ActionPoints.Available);
        Assert.AreEqual(10, k.Fatigue.Value);
        Assert.AreEqual(0, k.ActionPoints.ActionsTakenThisRound, "A called roll isn't an action");
        Assert.IsTrue(_log.Any(l => !l.GmOnly && l.Source == "Kara" && l.Message.StartsWith($"Focus AS {expectedAs} + 4dF+ (+2) = {expectedAs + 2} vs TV 8")),
            string.Join("\n", _log.Select(l => l.Message)));
    }

    [TestMethod]
    public async Task AnswerAsync_WithBoost_PaidAsACostThatIsNotAnAction()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara", ap: 5, fat: 10);
        int expectedAs = await ExpectedAsAsync(kara, "Awareness");
        var call = (await CallAsync(service, tableId, "Awareness", 10, kara)).Call!;
        _dice.Queue4dFPlusResults(0);

        AsPlayer(PlayerA);
        var result = await service.AnswerAsync(call.CallId, kara, boostAP: 1, boostFAT: 2);

        Assert.IsTrue(result.Succeeded, result.Error);
        Assert.AreEqual(3, result.Answer!.Roll!.Boost);
        Assert.AreEqual(expectedAs + 3, result.Answer.Roll.Total);
        var k = await FetchAsync(kara);
        Assert.AreEqual(4, k.ActionPoints.Available);
        Assert.AreEqual(8, k.Fatigue.Value);
        Assert.AreEqual(0, k.ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    public async Task AnswerAsync_AfterAnAction_NoMultipleActionPenalty()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        var dal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await dal.GetCharacterAsync(kara);
        dto.ActionsTakenThisRound = 2;
        await dal.SaveCharacterAsync(dto);
        int expectedAs = await ExpectedAsAsync(kara, "Focus");
        var call = (await CallAsync(service, tableId, "Focus", 8, kara)).Call!;
        _dice.Queue4dFPlusResults(0);

        AsPlayer(PlayerA);
        var result = await service.AnswerAsync(call.CallId, kara);

        Assert.AreEqual(expectedAs, result.Answer!.Roll!.Total);
        Assert.AreEqual(2, (await FetchAsync(kara)).ActionPoints.ActionsTakenThisRound);
    }

    [TestMethod]
    public async Task AnswerAsync_Attribute_RollsTheAttributeAS()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        var call = (await CallAsync(service, tableId, "STR", null, kara)).Call!;
        _dice.Queue4dFPlusResults(1);

        AsPlayer(PlayerA);
        var result = await service.AnswerAsync(call.CallId, kara);

        int expected = ActionAbilityScore.ForAttribute(await FetchAsync(kara), "STR");
        Assert.AreEqual(expected + 1, result.Answer!.Roll!.Total);
        Assert.IsNull(result.Answer.Roll.SuccessValue, "No TV: the GM judges the total");
        Assert.AreEqual("Strength (STR)", result.Call!.Subject.DisplayName);
    }

    [TestMethod]
    public async Task AnswerAsync_BoostCantBePaid_RefusedAndStillWaiting()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara", ap: 1, fat: 10);
        var call = (await CallAsync(service, tableId, "Focus", 8, kara)).Call!;

        AsPlayer(PlayerA);
        var result = await service.AnswerAsync(call.CallId, kara, boostAP: 3);

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Error, "AP");
        Assert.IsTrue(Services!.GetRequiredService<RollCallTracker>().Get(call.CallId)!.IsWaitingFor(kara));
        Assert.AreEqual(1, (await FetchAsync(kara)).ActionPoints.Available);
    }

    [TestMethod]
    public async Task AnswerAsync_Twice_SecondRefused()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        int bram = await AddCharacterAsync(tableId, "Bram", PlayerB);
        var call = (await CallAsync(service, tableId, "Focus", 8, kara, bram)).Call!;

        AsPlayer(PlayerA);
        Assert.IsTrue((await service.AnswerAsync(call.CallId, kara, boostFAT: 1)).Succeeded);
        var again = await service.AnswerAsync(call.CallId, kara, boostFAT: 1);

        Assert.IsFalse(again.Succeeded);
        StringAssert.Contains(again.Error, "already rolled");
        Assert.AreEqual(9, (await FetchAsync(kara)).Fatigue.Value, "Paid once");
    }

    [TestMethod]
    public async Task AnswerAsync_AnotherPlayersCharacter_Refused()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara", PlayerA);
        var call = (await CallAsync(service, tableId, "Focus", 8, kara)).Call!;

        AsPlayer(PlayerB);
        var result = await service.AnswerAsync(call.CallId, kara);

        Assert.IsFalse(result.Succeeded);
    }

    [TestMethod]
    public async Task AnswerAsync_PassedOutSinceTheCall_Skipped()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        var call = (await CallAsync(service, tableId, "Focus", 8, kara)).Call!;
        var dal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await dal.GetCharacterAsync(kara);
        dto.IsPassedOut = true;
        await dal.SaveCharacterAsync(dto);

        AsPlayer(PlayerA);
        var result = await service.AnswerAsync(call.CallId, kara, boostAP: 1);

        Assert.IsTrue(result.Succeeded, result.Error);
        Assert.AreEqual(RollCallAnswerStatus.Skipped, result.Answer!.Status);
        Assert.AreEqual(5, (await FetchAsync(kara)).ActionPoints.Available, "Nothing paid");
    }

    [TestMethod]
    public async Task GetWaitingForAsync_PassedOutSinceTheCall_SkippedAndNothingWaits()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        int bram = await AddCharacterAsync(tableId, "Bram", PlayerB);
        var call = (await CallAsync(service, tableId, "Focus", 8, kara, bram)).Call!;

        AsPlayer(PlayerA);
        Assert.AreEqual(1, (await service.GetWaitingForAsync(kara)).Count);

        var dal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await dal.GetCharacterAsync(kara);
        dto.IsPassedOut = true;
        await dal.SaveCharacterAsync(dto);

        AsPlayer(PlayerA);
        Assert.AreEqual(0, (await service.GetWaitingForAsync(kara)).Count);
        Assert.AreEqual(RollCallAnswerStatus.Skipped,
            Services!.GetRequiredService<RollCallTracker>().Get(call.CallId)!.AnswerFor(kara)!.Status);
    }

    [TestMethod]
    public async Task GetWaitingForAsync_AnotherPlayersCharacter_Nothing()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara", PlayerA);
        await CallAsync(service, tableId, "Focus", 8, kara);

        AsPlayer(PlayerB);
        Assert.AreEqual(0, (await service.GetWaitingForAsync(kara)).Count);
    }

    [TestMethod]
    public async Task GetWaitingForAsync_OwnOnly_TheGmGetsNothingForAPlayersCharacter()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara", PlayerA);
        await CallAsync(service, tableId, "Focus", 8, kara);

        Assert.AreEqual(1, (await service.GetWaitingForAsync(kara)).Count);
        Assert.AreEqual(0, (await service.GetWaitingForAsync(kara, ownOnly: true)).Count);
        AsPlayer(PlayerA);
        Assert.AreEqual(1, (await service.GetWaitingForAsync(kara, ownOnly: true)).Count);
    }

    [TestMethod]
    public async Task GetCallForAsync_GmRolledForThem_PlayerSeesTheRollWithoutAHiddenTv()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara", PlayerA);
        var call = (await CallAsync(service, new RollCallRequest(tableId, "Focus", [kara], 12, HideTargetValue: true))).Call!;
        Assert.IsTrue((await service.RollForAsync(call.CallId, kara)).Succeeded);

        AsPlayer(PlayerA);
        Assert.AreEqual(0, (await service.GetWaitingForAsync(kara)).Count);
        var seen = await service.GetCallForAsync(call.CallId, kara);

        Assert.IsNotNull(seen);
        Assert.IsNull(seen.TargetValue);
        var answer = seen.AnswerFor(kara)!;
        Assert.AreEqual(RollCallAnswerStatus.Rolled, answer.Status);
        Assert.AreEqual(RollCallRoller.GameMaster, answer.RolledBy);
        Assert.IsNull(answer.Roll!.SuccessValue);
    }

    [TestMethod]
    public async Task GetCallForAsync_Cancelled_PlayerSeesTheyWereLetOff()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara", PlayerA);
        var call = (await CallAsync(service, tableId, "Focus", 8, kara)).Call!;
        Assert.IsTrue((await service.CancelAsync(call.CallId)).Succeeded);

        AsPlayer(PlayerA);
        var seen = await service.GetCallForAsync(call.CallId, kara);

        Assert.AreEqual(RollCallAnswerStatus.Cancelled, seen!.AnswerFor(kara)!.Status);
    }

    [TestMethod]
    public async Task GetCallForAsync_AnotherPlayersCharacterOrDismissed_Null()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara", PlayerA);
        var call = (await CallAsync(service, tableId, "Focus", 8, kara)).Call!;
        Assert.IsTrue((await service.CloseAsync(call.CallId)).Succeeded);

        AsPlayer(PlayerB);
        Assert.IsNull(await service.GetCallForAsync(call.CallId, kara));

        AsGm();
        Assert.IsTrue((await service.DismissAsync(call.CallId)).Succeeded);
        AsPlayer(PlayerA);
        Assert.IsNull(await service.GetCallForAsync(call.CallId, kara));
    }

    // ---- Hidden TV ----

    [TestMethod]
    public async Task HiddenTargetValue_PlayersSeeNoTvOrSv_GmDoes()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        int expectedAs = await ExpectedAsAsync(kara, "Awareness");
        var call = (await CallAsync(service, new RollCallRequest(tableId, "Awareness", [kara], 12, HideTargetValue: true))).Call!;
        Assert.IsTrue(_log.Any(l => !l.GmOnly && l.Message == "GM calls for Awareness: Kara"));
        _dice.Queue4dFPlusResults(1);

        AsPlayer(PlayerA);
        var waiting = await service.GetWaitingForAsync(kara);
        Assert.IsNull(waiting.Single().TargetValue);
        var result = await service.AnswerAsync(call.CallId, kara);

        Assert.IsNull(result.Call!.TargetValue);
        Assert.IsNull(result.Answer!.Roll!.SuccessValue);
        Assert.AreEqual(expectedAs + 1, result.Answer.Roll.Total);

        AsGm();
        var gmView = (await service.GetTableCallsAsync(tableId)).Single();
        Assert.AreEqual(12, gmView.TargetValue);
        Assert.AreEqual(expectedAs + 1 - 12, gmView.AnswerFor(kara)!.Roll!.SuccessValue);

        var publicLine = _log.Single(l => !l.GmOnly && l.Source == "Kara" && l.Message.StartsWith("Awareness AS"));
        Assert.IsFalse(publicLine.Message.Contains("TV"), publicLine.Message);
        Assert.IsTrue(_log.Any(l => l.GmOnly && l.Source == "Kara" && l.Message.StartsWith("Awareness AS") && l.Message.Contains("vs TV 12")));
    }

    // ---- The GM rolling for someone ----

    [TestMethod]
    public async Task RollForAsync_PlayersCharacterWithBoost_Refused()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        var call = (await CallAsync(service, tableId, "Focus", 8, kara)).Call!;

        var result = await service.RollForAsync(call.CallId, kara, boostAP: 1);

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Error, "without a boost");
    }

    [TestMethod]
    public async Task RollForAsync_PlayersCharacterNoBoost_RolledByTheGm()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        var call = (await CallAsync(service, tableId, "Focus", 8, kara)).Call!;

        var result = await service.RollForAsync(call.CallId, kara);

        Assert.IsTrue(result.Succeeded, result.Error);
        Assert.AreEqual(RollCallRoller.GameMaster, result.Answer!.RolledBy);
        Assert.IsTrue(_log.Any(l => l.Message.StartsWith("Kara: Focus") && l.Message.EndsWith("(rolled by the GM)")));
    }

    [TestMethod]
    public async Task RollForAsync_NpcWithBoost_PaidByTheNpc()
    {
        var (service, tableId) = await SetupAsync();
        int goblin = await AddCharacterAsync(tableId, "Goblin", Gm, ap: 4, npc: true);
        var call = (await CallAsync(service, tableId, "Focus", 8, goblin)).Call!;

        var result = await service.RollForAsync(call.CallId, goblin, boostAP: 2);

        Assert.IsTrue(result.Succeeded, result.Error);
        Assert.AreEqual(2, result.Answer!.Roll!.Boost);
        Assert.AreEqual(2, (await FetchAsync(goblin)).ActionPoints.Available);
    }

    [TestMethod]
    public async Task RollForAsync_NotTheGm_Refused()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        var call = (await CallAsync(service, tableId, "Focus", 8, kara)).Call!;

        AsPlayer(PlayerA);
        Assert.IsFalse((await service.RollForAsync(call.CallId, kara)).Succeeded);
    }

    [TestMethod]
    public async Task AnswerAsync_GmForAPlayersCharacter_MustUseRollFor()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        var call = (await CallAsync(service, tableId, "Focus", 8, kara)).Call!;

        var result = await service.AnswerAsync(call.CallId, kara, boostAP: 1);

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Error, "the GM can roll for them");
    }

    // ---- NPCs and agents ----

    [TestMethod]
    public async Task AnswerAsync_AgentForItsNpc_RollsWithTheAgentsBoost()
    {
        var (service, tableId) = await SetupAsync();
        int goblin = await AddCharacterAsync(tableId, "Goblin", Gm, ap: 4, fat: 6, npc: true);
        var call = (await CallAsync(service, tableId, "Awareness", 8, goblin)).Call!;

        SignInAsAgent(tableId);
        var result = await service.AnswerAsync(call.CallId, goblin, boostFAT: 2);

        Assert.IsTrue(result.Succeeded, result.Error);
        Assert.AreEqual(RollCallRoller.Agent, result.Answer!.RolledBy);
        Assert.AreEqual(4, (await FetchAsync(goblin)).Fatigue.Value);
    }

    [TestMethod]
    public async Task AnswerAsync_AgentForAPlayersCharacter_Refused()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        var call = (await CallAsync(service, tableId, "Focus", 8, kara)).Call!;

        SignInAsAgent(tableId);
        Assert.IsFalse((await service.AnswerAsync(call.CallId, kara)).Succeeded);
    }

    [TestMethod]
    public async Task HiddenNpc_OnlyInGmLines_AndLeftOutOfThePlayersView()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        int lurker = await AddCharacterAsync(tableId, "Lurker", Gm, npc: true, hidden: true);
        var call = (await CallAsync(service, tableId, "Awareness", 8, kara, lurker)).Call!;

        Assert.IsTrue(_log.Any(l => !l.GmOnly && l.Message == "GM calls for Awareness (TV 8): Kara"));
        Assert.IsTrue(_log.Any(l => l.GmOnly && l.Message.Contains("Lurker")));
        Assert.IsFalse(_log.Any(l => !l.GmOnly && l.Message.Contains("Lurker")));

        await service.RollForAsync(call.CallId, lurker);
        Assert.IsFalse(_log.Any(l => !l.GmOnly && l.Message.Contains("Lurker")));

        AsPlayer(PlayerA);
        var seen = (await service.GetWaitingForAsync(kara)).Single();
        Assert.IsNull(seen.AnswerFor(lurker));
    }

    [TestMethod]
    public async Task HiddenNpcsOnly_CloseAndCancelAreGmLines()
    {
        var (service, tableId) = await SetupAsync();
        int lurker = await AddCharacterAsync(tableId, "Lurker", Gm, npc: true, hidden: true);
        int sneak = await AddCharacterAsync(tableId, "Sneak", Gm, npc: true, hidden: true);
        var first = (await CallAsync(service, tableId, "Awareness", 8, lurker)).Call!;
        var second = (await CallAsync(service, tableId, "Awareness", 8, sneak)).Call!;

        await service.CloseAsync(first.CallId);
        await service.CancelAsync(second.CallId);

        Assert.IsFalse(_log.Any(l => !l.GmOnly), string.Join("\n", _log.Where(l => !l.GmOnly).Select(l => l.Message)));
        Assert.IsTrue(_log.Any(l => l.GmOnly && l.Message.StartsWith("Awareness roll closed: 1 no answer")));
    }

    [TestMethod]
    public async Task NpcHiddenAfterTheCall_LeftOutOfThePlayersView()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        int goblin = await AddCharacterAsync(tableId, "Goblin", Gm, npc: true);
        await CallAsync(service, tableId, "Awareness", 8, kara, goblin);
        var dal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await dal.GetCharacterAsync(goblin);
        dto.VisibleToPlayers = false;
        await dal.SaveCharacterAsync(dto);

        AsPlayer(PlayerA);
        var seen = (await service.GetWaitingForAsync(kara)).Single();

        Assert.IsNull(seen.AnswerFor(goblin));
    }

    [TestMethod]
    public async Task GetTableCallsAsync_PassedOutWhileWaiting_Skipped()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        int bram = await AddCharacterAsync(tableId, "Bram", PlayerB);
        var call = (await CallAsync(service, tableId, "Focus", 8, kara, bram)).Call!;
        var dal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await dal.GetCharacterAsync(bram);
        dto.IsPassedOut = true;
        await dal.SaveCharacterAsync(dto);

        var gmView = (await service.GetTableCallsAsync(tableId)).Single();

        Assert.AreEqual(RollCallAnswerStatus.Skipped, gmView.AnswerFor(bram)!.Status);
        Assert.AreEqual(RollCallAnswerStatus.Waiting, gmView.AnswerFor(kara)!.Status);
    }

    [TestMethod]
    public async Task LeftTheTableWhileWaiting_SkippedAndNoBoostPaid()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        int bram = await AddCharacterAsync(tableId, "Bram", PlayerB);
        var call = (await CallAsync(service, tableId, "Focus", 8, kara, bram)).Call!;
        await Services!.GetRequiredService<ITableDal>().RemoveCharacterFromTableAsync(tableId, kara);

        AsPlayer(PlayerA);
        var result = await service.AnswerAsync(call.CallId, kara, boostAP: 1);

        Assert.IsTrue(result.Succeeded, result.Error);
        Assert.AreEqual(RollCallAnswerStatus.Skipped, result.Answer!.Status);
        Assert.AreEqual("no longer at the table", result.Answer.Reason);
        Assert.AreEqual(5, (await FetchAsync(kara)).ActionPoints.Available);

        await Services!.GetRequiredService<ITableDal>().RemoveCharacterFromTableAsync(tableId, bram);
        AsGm();
        Assert.IsTrue((await service.GetTableCallsAsync(tableId)).Single().IsClosed, "Nobody left to wait for");
    }

    [TestMethod]
    public async Task GetWaitingForAsync_GmOfAnotherTable_Nothing()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        await CallAsync(service, tableId, "Focus", 8, kara);

        SignIn(99, GameMechanics.Player.Roles.GameMaster, GameMechanics.Player.Roles.Player);
        Assert.AreEqual(0, (await service.GetWaitingForAsync(kara)).Count);
    }

    [TestMethod]
    public async Task CallAsync_MedicalSkill_CanBeCalled_AndStartsNothing()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        await Services!.GetRequiredService<ISkillDal>().SaveSkillAsync(new Skill
        {
            Id = "first-aid-test",
            Name = "Field Medicine",
            Category = SkillCategory.Medical,
            PrimaryAttribute = "INT",
            PostUseConcentrationRounds = 10 // the treatment time, not a check's concentration
        });

        var result = await CallAsync(service, tableId, "Field Medicine", 8, kara);

        Assert.IsTrue(result.Succeeded, result.Error);
        Assert.AreEqual(RollCallAnswerStatus.Waiting, result.Call!.AnswerFor(kara)!.Status);
        AsPlayer(PlayerA);
        Assert.IsTrue((await service.AnswerAsync(result.Call.CallId, kara)).Succeeded);
        Assert.IsNull((await FetchAsync(kara)).GetConcentrationEffect());
    }

    [TestMethod]
    public async Task AnswerAsync_ASubscriberThrows_TheRollStillLands()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        var call = (await CallAsync(service, tableId, "Focus", 8, kara)).Call!;
        Services!.GetRequiredService<RollCallTracker>().Changed += (_, _) => throw new InvalidOperationException("page gone");

        AsPlayer(PlayerA);
        var result = await service.AnswerAsync(call.CallId, kara, boostFAT: 1);

        Assert.IsTrue(result.Succeeded, result.Error);
        Assert.AreEqual(RollCallAnswerStatus.Rolled, result.Answer!.Status);
        Assert.IsTrue(_log.Any(l => l.Source == "Kara" && l.Message.StartsWith("Focus AS")));
    }

    // ---- Closing, cancelling, dismissing ----

    [TestMethod]
    public async Task CloseAsync_WaitingBecomeNoAnswer_RollsStand()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        int bram = await AddCharacterAsync(tableId, "Bram", PlayerB);
        var call = (await CallAsync(service, tableId, "Focus", 8, kara, bram)).Call!;
        AsPlayer(PlayerA);
        await service.AnswerAsync(call.CallId, kara);

        AsGm();
        var closed = (await service.CloseAsync(call.CallId)).Call!;

        Assert.IsTrue(closed.IsClosed);
        Assert.AreEqual(RollCallAnswerStatus.Rolled, closed.AnswerFor(kara)!.Status);
        Assert.AreEqual(RollCallAnswerStatus.NoAnswer, closed.AnswerFor(bram)!.Status);
        Assert.IsTrue(_log.Any(l => l.Message == "Focus roll closed: 1 rolled, 1 no answer"));

        AsPlayer(PlayerB);
        Assert.IsFalse((await service.AnswerAsync(call.CallId, bram)).Succeeded);
        Assert.AreEqual(0, (await service.GetWaitingForAsync(bram)).Count);
    }

    [TestMethod]
    public async Task CancelAsync_WaitingLetOff_ThenDismissed()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        var call = (await CallAsync(service, tableId, "Focus", 8, kara)).Call!;

        AsPlayer(PlayerA);
        Assert.IsFalse((await service.CancelAsync(call.CallId)).Succeeded, "Only the GM cancels");

        AsGm();
        var cancelled = (await service.CancelAsync(call.CallId)).Call!;
        Assert.IsTrue(cancelled.IsCancelled);
        Assert.AreEqual(RollCallAnswerStatus.Cancelled, cancelled.AnswerFor(kara)!.Status);

        Assert.IsTrue((await service.DismissAsync(call.CallId)).Succeeded);
        Assert.AreEqual(0, (await service.GetTableCallsAsync(tableId)).Count);
    }

    [TestMethod]
    public async Task DismissAsync_OpenCall_Refused()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara");
        var call = (await CallAsync(service, tableId, "Focus", 8, kara)).Call!;

        Assert.IsFalse((await service.DismissAsync(call.CallId)).Succeeded);
    }
}

/// <summary>The tracker's books on its own: answers made once, and closing while one is being made.</summary>
[TestClass]
public class RollCallTrackerTests
{
    private static RollCall NewCall(params int[] ids) => new(Guid.NewGuid(), Guid.NewGuid(),
        new RollCallSubject("Focus", "WIL", false), 8, false, null, 1, DateTime.UtcNow,
        ids.Select(id => new RollCallAnswer(id, $"C{id}", 1, false, false, RollCallAnswerStatus.Waiting)).ToList());

    private static RollCallAnswer Rolled(RollCall call, int id) =>
        call.AnswerFor(id)! with { Status = RollCallAnswerStatus.Rolled, Roll = new CalledRoll(10, 0, 0, 1, 8), RolledBy = RollCallRoller.Player };

    [TestMethod]
    public void TryBeginAnswer_WhileOneIsBeingMade_Refused()
    {
        var tracker = new RollCallTracker();
        var call = tracker.Add(NewCall(1, 2));

        Assert.IsNull(tracker.TryBeginAnswer(call.CallId, 1));
        Assert.IsNotNull(tracker.TryBeginAnswer(call.CallId, 1));
        tracker.Abandon(call.CallId, 1);
        Assert.IsNull(tracker.TryBeginAnswer(call.CallId, 1), "Abandoned: it may be tried again");
    }

    [TestMethod]
    public void Close_WhileAnAnswerIsBeingMade_TheAnswerStillLands()
    {
        var tracker = new RollCallTracker();
        var call = tracker.Add(NewCall(1, 2));
        tracker.TryBeginAnswer(call.CallId, 1);

        var closed = tracker.Close(call.CallId)!;
        Assert.AreEqual(RollCallAnswerStatus.Waiting, closed.AnswerFor(1)!.Status, "Being rolled");
        Assert.AreEqual(RollCallAnswerStatus.NoAnswer, closed.AnswerFor(2)!.Status);

        var finished = tracker.Finish(call.CallId, Rolled(call, 1))!;
        Assert.AreEqual(RollCallAnswerStatus.Rolled, finished.AnswerFor(1)!.Status);
    }

    [TestMethod]
    public void Dismiss_WhileAnAnswerIsBeingMade_Refused()
    {
        var tracker = new RollCallTracker();
        var call = tracker.Add(NewCall(1));
        tracker.TryBeginAnswer(call.CallId, 1);
        tracker.Close(call.CallId);

        Assert.IsNotNull(tracker.Dismiss(call.CallId));
        tracker.Finish(call.CallId, Rolled(call, 1));
        Assert.IsNull(tracker.Dismiss(call.CallId));
    }

    [TestMethod]
    public void Abandon_AfterTheCallClosed_NoAnswer()
    {
        var tracker = new RollCallTracker();
        var call = tracker.Add(NewCall(1));
        tracker.TryBeginAnswer(call.CallId, 1);
        tracker.Cancel(call.CallId);

        tracker.Abandon(call.CallId, 1);

        Assert.AreEqual(RollCallAnswerStatus.Cancelled, tracker.Get(call.CallId)!.AnswerFor(1)!.Status);
    }

    [TestMethod]
    public void Finish_LastAnswer_ClosesTheCall()
    {
        var tracker = new RollCallTracker();
        var call = tracker.Add(NewCall(1));
        var changed = new List<Guid>();
        tracker.Changed += (_, id) => changed.Add(id);

        tracker.TryBeginAnswer(call.CallId, 1);
        var finished = tracker.Finish(call.CallId, Rolled(call, 1))!;

        Assert.IsTrue(finished.IsClosed);
        CollectionAssert.Contains(changed, call.CallId);
        Assert.AreEqual(0, tracker.WaitingFor(1).Count);
    }

    [TestMethod]
    public void ClosedCalls_DroppedAfterTheRetention()
    {
        var tracker = new RollCallTracker { Retention = TimeSpan.Zero };
        var call = tracker.Add(NewCall(1));
        tracker.Close(call.CallId);

        Assert.AreEqual(0, tracker.ForTable(call.TableId).Count);
    }

    [TestMethod]
    [DataRow(12, "AS 10 + 2 boost + 4dF+ (+0) = 12 vs TV 10 → SV +2")]
    [DataRow(9, "AS 10 + 2 boost + 4dF+ (-3) = 9 vs TV 10 → SV -1")]
    public void CalledRoll_Describe(int total, string expectedStart)
    {
        var roll = new CalledRoll(10, 1, 1, total - 12, 10);
        StringAssert.StartsWith(roll.Describe(), expectedStart);
        Assert.AreEqual($"AS 10 + 2 boost + 4dF+ ({total - 12:+0;-0;+0}) = {total}", roll.WithoutTargetValue().Describe());
    }
}
