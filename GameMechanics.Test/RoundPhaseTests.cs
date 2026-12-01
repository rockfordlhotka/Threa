using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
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
/// The round timeline (design/TIME_SYSTEM.md, "The Round Timeline"): the GM calls for buy-backs,
/// plays P−n ... P, calls for buy-forwards before each later phase, and ends the round.
/// </summary>
[TestClass]
public class RoundPhaseTrackerTests
{
    private static readonly Guid Table = Guid.NewGuid();
    private const int Round = 1;

    [TestMethod]
    [DataRow(5, 5, ActionCostType.OneAPOneFat, 4)] // keeps 1 AP + 1 FAT for the action
    [DataRow(5, 0, ActionCostType.OneAPOneFat, 0)] // no FAT to pay with
    [DataRow(6, 0, ActionCostType.TwoAP, 2)]       // 4 AP, keeps 2 AP
    [DataRow(5, 2, ActionCostType.TwoAP, 2)]       // 4 AP, keeps 1 AP + 1 FAT
    [DataRow(1, 9, ActionCostType.OneAPOneFat, 0)]
    public void MaxBuyBack_KeepsEnoughForTheAction(int ap, int fat, ActionCostType costType, int expected)
    {
        Assert.AreEqual(expected, RoundPhaseCosts.MaxBuyBack(ap, fat, costType));
    }

    [TestMethod]
    public void FullRound_FollowsTheGmSteps()
    {
        var t = new RoundPhaseTracker();

        Assert.IsFalse(t.PlayNextPhase(Table, Round).Succeeded, "Buy-backs come first");
        Assert.IsTrue(t.CallForBuyBacks(Table, Round).Succeeded);

        t.DeclareBuyBack(Table, Round, new BuyBackDeclaration(1, 2, ActionCostType.OneAPOneFat));
        t.DeclareBuyBack(Table, Round, new BuyBackDeclaration(2, 1, ActionCostType.TwoAP));
        var declaring = t.DeclareBuyBack(Table, Round, new BuyBackDeclaration(3, 0, ActionCostType.OneAPOneFat)).State;
        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, declaring.DeclaredCharacterIds.ToArray());
        Assert.AreEqual(0, declaring.Schedule.Count, "Declarations stay hidden until the call closes");

        var closed = t.CloseBuyBacks(Table, Round);
        Assert.IsTrue(closed.Succeeded);
        CollectionAssert.AreEqual(new[] { 1, 2 }, closed.Value.Select(d => d.CharacterId).ToArray(), "0 phases costs nothing");
        Assert.AreEqual(-2, closed.State.NextPhase);

        Assert.AreEqual(-2, t.PlayNextPhase(Table, Round).State.CurrentPhase);
        Assert.AreEqual(-1, t.PlayNextPhase(Table, Round).State.CurrentPhase);
        var p = t.PlayNextPhase(Table, Round).State;
        Assert.AreEqual(0, p.CurrentPhase);
        Assert.IsNull(p.NextPhase, "After P, the GM calls for buy-forwards");
        Assert.IsFalse(t.PlayNextPhase(Table, Round).Succeeded);

        var call = t.CallForBuyForwards(Table, Round).State;
        Assert.AreEqual(RoundStage.BuyForwardCall, call.Stage);
        Assert.AreEqual(1, call.CallPhase);
        t.DeclareBuyForward(Table, Round, new BuyForwardDeclaration(3, PhaseSlotKind.Held, ActionCostType.OneAPOneFat));
        t.DeclareBuyForward(Table, Round, new BuyForwardDeclaration(1, PhaseSlotKind.Extra, ActionCostType.TwoAP));
        var forwards = t.CloseBuyForwards(Table, Round);
        CollectionAssert.AreEqual(new[] { 1 }, forwards.Value.Select(d => d.CharacterId).ToArray(), "Only extra actions are charged");
        Assert.AreEqual(1, forwards.State.NextPhase);

        var p1 = t.PlayNextPhase(Table, Round).State;
        Assert.AreEqual(1, p1.CurrentPhase);
        CollectionAssert.AreEquivalent(new[] { 1, 3 }, p1.InPhase(1).Select(s => s.CharacterId).ToArray());
        Assert.AreEqual("Phase P+1", p1.Describe());
    }

    [TestMethod]
    public void PlayNextPhase_SkipsPhasesNobodyBoughtBackTo()
    {
        var t = new RoundPhaseTracker();
        t.CallForBuyBacks(Table, Round);
        t.DeclareBuyBack(Table, Round, new BuyBackDeclaration(1, 3, ActionCostType.OneAPOneFat));
        t.CloseBuyBacks(Table, Round);

        Assert.AreEqual(-3, t.PlayNextPhase(Table, Round).State.CurrentPhase);
        Assert.AreEqual(0, t.PlayNextPhase(Table, Round).State.CurrentPhase);
    }

    [TestMethod]
    public void NobodyBuysBack_GoesStraightToP()
    {
        var t = new RoundPhaseTracker();
        t.CallForBuyBacks(Table, Round);
        var closed = t.CloseBuyBacks(Table, Round);

        Assert.AreEqual(0, closed.State.NextPhase);
        Assert.AreEqual(0, t.PlayNextPhase(Table, Round).State.CurrentPhase);
    }

    [TestMethod]
    public void BuyForwardCall_NobodyDeclares_NothingLeftToPlay()
    {
        var t = ToPrimaryPhase();
        t.CallForBuyForwards(Table, Round);
        var closed = t.CloseBuyForwards(Table, Round);

        Assert.IsNull(closed.State.NextPhase, "The GM ends the round");
        Assert.IsFalse(t.PlayNextPhase(Table, Round).Succeeded);
    }

    [TestMethod]
    public void HeldAction_OnlyOnceARound()
    {
        var t = ToPrimaryPhase();
        t.CallForBuyForwards(Table, Round);
        t.DeclareBuyForward(Table, Round, new BuyForwardDeclaration(1, PhaseSlotKind.Held, ActionCostType.OneAPOneFat));
        t.CloseBuyForwards(Table, Round);
        t.PlayNextPhase(Table, Round);

        t.CallForBuyForwards(Table, Round);
        var again = t.DeclareBuyForward(Table, Round, new BuyForwardDeclaration(1, PhaseSlotKind.Held, ActionCostType.OneAPOneFat));
        Assert.IsFalse(again.Succeeded);
        Assert.IsTrue(t.DeclareBuyForward(Table, Round, new BuyForwardDeclaration(1, PhaseSlotKind.Extra, ActionCostType.OneAPOneFat)).Succeeded);
        Assert.AreEqual(2, t.CloseBuyForwards(Table, Round).State.NextPhase);
    }

    [TestMethod]
    public void BuyForwards_OnlyAfterThePrimaryPhase()
    {
        var t = new RoundPhaseTracker();
        t.CallForBuyBacks(Table, Round);
        t.DeclareBuyBack(Table, Round, new BuyBackDeclaration(1, 1, ActionCostType.OneAPOneFat));
        t.CloseBuyBacks(Table, Round);
        t.PlayNextPhase(Table, Round); // P−1

        Assert.IsFalse(t.CallForBuyForwards(Table, Round).Succeeded);
    }

    [TestMethod]
    public void Withdraw_RemovesTheDeclaration()
    {
        var t = new RoundPhaseTracker();
        t.CallForBuyBacks(Table, Round);
        t.DeclareBuyBack(Table, Round, new BuyBackDeclaration(1, 2, ActionCostType.OneAPOneFat));
        Assert.IsNotNull(t.GetOwnDeclaration(Table, Round, 1));

        var state = t.Withdraw(Table, Round, 1).State;
        Assert.AreEqual(0, state.DeclaredCharacterIds.Count);
        Assert.AreEqual(0, t.CloseBuyBacks(Table, Round).Value.Count);
    }

    [TestMethod]
    public void NewRound_StartsAFreshTimeline()
    {
        var t = ToPrimaryPhase();

        var next = t.Get(Table, Round + 1);
        Assert.AreEqual(RoundStage.Start, next.Stage);
        Assert.IsNull(next.CurrentPhase);
    }

    [TestMethod]
    public void Changed_RaisedOnlyWhenSomethingChanged()
    {
        var t = new RoundPhaseTracker();
        var raised = new List<Guid>();
        t.Changed += raised.Add;

        t.PlayNextPhase(Table, Round); // not allowed yet
        Assert.AreEqual(0, raised.Count);
        t.CallForBuyBacks(Table, Round);
        CollectionAssert.AreEqual(new[] { Table }, raised);
    }

    [TestMethod]
    [DataRow(-2, "P−2")]
    [DataRow(0, "P")]
    [DataRow(3, "P+3")]
    public void FormatPhase_NamesPhasesAroundP(int phase, string expected)
    {
        Assert.AreEqual(expected, RoundPhaseState.FormatPhase(phase));
    }

    private static RoundPhaseTracker ToPrimaryPhase()
    {
        var t = new RoundPhaseTracker();
        t.CallForBuyBacks(Table, Round);
        t.CloseBuyBacks(Table, Round);
        t.PlayNextPhase(Table, Round);
        return t;
    }
}

/// <summary>
/// <see cref="RoundPhaseService"/> on a saved table: declarations are checked against what the
/// character can pay, closing a call charges AP and FAT, and ending the round advances the table.
/// </summary>
[TestClass]
public class RoundPhaseServiceTests : TestBase
{
    private readonly List<string> _log = [];

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private async Task<(RoundPhaseService service, Guid tableId)> SetupAsync(bool inCombat = true)
    {
        var provider = InitServices();
        var table = await provider.GetRequiredService<ITableDal>().SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(),
            Name = "Phase Test",
            GameMasterId = 42,
            CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy,
            Status = TableStatus.Active,
            CurrentRound = 1,
            IsInCombat = inCombat,
            StartTimeSeconds = 1_000_000
        });
        provider.GetRequiredService<IActivityLogService>().Subscribe(table.Id, m => _log.Add(m.Message));
        return (provider.GetRequiredService<RoundPhaseService>(), table.Id);
    }

    private async Task<int> AddCharacterAsync(Guid tableId, string name, int ap, int fat)
    {
        var dp = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var character = dp.Create(42);
        character.Name = name;
        character = await character.SaveAsync();

        // A new character's max AP comes from its few skills; set the pools on the saved row
        var dal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await dal.GetCharacterAsync(character.Id);
        dto.Skills[0].Level += 200; // max AP = total skill levels / 20
        dto.ActionPointMax = 10;
        dto.ActionPointAvailable = ap;
        dto.FatValue = fat;
        await dal.SaveCharacterAsync(dto);

        await Services!.GetRequiredService<ITableDal>().AddCharacterToTableAsync(new TableCharacter
        {
            TableId = tableId,
            CharacterId = character.Id,
            PlayerId = 42,
            JoinedAt = DateTime.UtcNow
        });
        return character.Id;
    }

    private Task<CharacterEdit> FetchAsync(int id) =>
        Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(id);

    [TestMethod]
    public async Task CloseBuyBacks_ChargesEachPhaseBoughtBack()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara", ap: 5, fat: 10);
        int bram = await AddCharacterAsync(tableId, "Bram", ap: 5, fat: 10);

        await service.CallForBuyBacksAsync(tableId);
        var declared = await service.DeclareBuyBackAsync(tableId, kara, 2, ActionCostType.OneAPOneFat);
        Assert.IsTrue(declared.Succeeded, declared.Error);
        Assert.IsTrue((await service.DeclareBuyBackAsync(tableId, bram, 1, ActionCostType.TwoAP)).Succeeded);
        var result = await service.CloseBuyBacksAsync(tableId);

        Assert.IsTrue(result.Succeeded, result.Error);
        var k = await FetchAsync(kara);
        Assert.AreEqual(3, k.ActionPoints.Available, "2 × 1 AP");
        Assert.AreEqual(8, k.Fatigue.Value, "2 × 1 FAT");
        var b = await FetchAsync(bram);
        Assert.AreEqual(3, b.ActionPoints.Available, "1 × 2 AP");
        Assert.AreEqual(10, b.Fatigue.Value);

        Assert.AreEqual(-2, result.State.NextPhase);
        Assert.IsTrue(_log.Any(l => l.Contains("Kara at P−2") && l.Contains("Bram at P−1")), string.Join("\n", _log));
    }

    [TestMethod]
    public async Task DeclareBuyBack_MoreThanTheCharacterCanPay_Refused()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara", ap: 3, fat: 10);
        await service.CallForBuyBacksAsync(tableId);

        var result = await service.DeclareBuyBackAsync(tableId, kara, 3, ActionCostType.OneAPOneFat);

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Error, "at most 2 phases");
    }

    [TestMethod]
    public async Task DeclareBuyBack_CharacterNotAtTable_Refused()
    {
        var (service, tableId) = await SetupAsync();
        await service.CallForBuyBacksAsync(tableId);

        var result = await service.DeclareBuyBackAsync(tableId, 99999, 1, ActionCostType.OneAPOneFat);

        Assert.IsFalse(result.Succeeded);
    }

    [TestMethod]
    public async Task CloseBuyBacks_CharacterSpentTheirApSinceDeclaring_DroppedNotCharged()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara", ap: 3, fat: 10);
        await service.CallForBuyBacksAsync(tableId);
        await service.DeclareBuyBackAsync(tableId, kara, 2, ActionCostType.OneAPOneFat);

        var k = await FetchAsync(kara);
        k.ActionPoints.Available = 1;
        k = await k.SaveAsync();

        var result = await service.CloseBuyBacksAsync(tableId);

        Assert.AreEqual(0, result.State.Schedule.Count);
        Assert.AreEqual(1, (await FetchAsync(kara)).ActionPoints.Available);
        Assert.IsTrue(_log.Any(l => l.Contains("can no longer pay")));
    }

    [TestMethod]
    public async Task BuyForward_ExtraCharged_HeldFree()
    {
        var (service, tableId) = await SetupAsync();
        int kara = await AddCharacterAsync(tableId, "Kara", ap: 5, fat: 10);
        int bram = await AddCharacterAsync(tableId, "Bram", ap: 5, fat: 10);

        await service.CallForBuyBacksAsync(tableId);
        await service.CloseBuyBacksAsync(tableId);
        await service.PlayNextPhaseAsync(tableId);
        Assert.IsTrue((await service.CallForBuyForwardsAsync(tableId)).Succeeded);
        await service.DeclareBuyForwardAsync(tableId, kara, PhaseSlotKind.Held, ActionCostType.OneAPOneFat);
        await service.DeclareBuyForwardAsync(tableId, bram, PhaseSlotKind.Extra, ActionCostType.OneAPOneFat);
        var result = await service.CloseBuyForwardsAsync(tableId);

        Assert.AreEqual(1, result.State.NextPhase);
        Assert.AreEqual(5, (await FetchAsync(kara)).ActionPoints.Available, "Holding is free");
        var b = await FetchAsync(bram);
        Assert.AreEqual(4, b.ActionPoints.Available);
        Assert.AreEqual(9, b.Fatigue.Value);

        var played = await service.PlayNextPhaseAsync(tableId);
        Assert.AreEqual(1, played.State.CurrentPhase);
        Assert.IsTrue(_log.Contains("Phase P+1: Kara, Bram") || _log.Contains("Phase P+1: Bram, Kara"), string.Join("\n", _log));
    }

    [TestMethod]
    public async Task EndRound_AdvancesTheTableAndStartsAFreshTimeline()
    {
        var (service, tableId) = await SetupAsync();
        await AddCharacterAsync(tableId, "Kara", ap: 5, fat: 10);
        await service.CallForBuyBacksAsync(tableId);
        await service.CloseBuyBacksAsync(tableId);
        await service.PlayNextPhaseAsync(tableId);

        var ended = await service.EndRoundAsync(tableId);

        Assert.IsTrue(ended.Changed, ended.Error);
        Assert.AreEqual(2, ended.Table.CurrentRound);
        var state = await service.GetAsync(tableId);
        Assert.AreEqual(2, state!.Round);
        Assert.AreEqual(RoundStage.Start, state.Stage);
    }

    [TestMethod]
    public async Task NotInCombat_NoTimeline()
    {
        var (service, tableId) = await SetupAsync(inCombat: false);

        Assert.IsNull(await service.GetAsync(tableId));
        Assert.IsFalse((await service.CallForBuyBacksAsync(tableId)).Succeeded);
    }
}
