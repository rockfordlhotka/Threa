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
/// The GM's time controls run headless through <see cref="TableTimeService"/>: combat,
/// rounds and the clock change the saved table, process the characters at the table and
/// keep the characters' clocks in step with the table's.
/// </summary>
[TestClass]
public class TableTimeServiceTests : TestBase
{
    private const long Start = 1_000_000;

    private readonly List<object> _published = [];
    private readonly List<string> _log = [];

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private async Task<(TableTimeService service, Guid tableId)> SetupAsync(
        TableStatus status = TableStatus.Active, int currentRound = 1, bool inCombat = false)
    {
        var provider = InitServices();

        var subscriber = provider.GetRequiredService<ITimeEventSubscriber>();
        await subscriber.ConnectAsync();
        await subscriber.SubscribeAsync();
        subscriber.CombatStateReceived += (_, m) => _published.Add(m);
        subscriber.TimeEventReceived += (_, m) => _published.Add(m);
        subscriber.TimeSkipReceived += (_, m) => _published.Add(m);

        var table = await provider.GetRequiredService<ITableDal>().SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(),
            Name = "Time Test",
            GameMasterId = 42,
            CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy,
            Status = status,
            CurrentRound = currentRound,
            IsInCombat = inCombat,
            StartTimeSeconds = Start
        });
        provider.GetRequiredService<IActivityLogService>().Subscribe(table.Id, m => _log.Add(m.Message));

        return (provider.GetRequiredService<TableTimeService>(), table.Id);
    }

    private async Task<int> AddCharacterAsync(Guid tableId)
    {
        var dp = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var character = dp.Create(42);
        character.Name = "Clockwatcher";
        character = await character.SaveAsync();

        await Services!.GetRequiredService<ITableDal>().AddCharacterToTableAsync(new TableCharacter
        {
            TableId = tableId,
            CharacterId = character.Id,
            PlayerId = 42,
            JoinedAt = DateTime.UtcNow
        });
        return character.Id;
    }

    private Task<CharacterEdit> FetchCharacterAsync(int id) =>
        Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(id);

    #region Combat

    [TestMethod]
    public async Task StartCombat_MidSession_RestartsRoundsWithoutMovingTheClock()
    {
        var (service, tableId) = await SetupAsync(currentRound: 50);
        long clock = Start + 50 * 3;

        var result = await service.StartCombatAsync(tableId);

        Assert.IsTrue(result.Changed, result.Error);
        Assert.IsTrue(result.Table.IsInCombat);
        Assert.AreEqual(1, result.Table.CurrentRound);
        Assert.AreEqual(clock, result.Table.CurrentTimeSeconds, "Entering combat must not turn the clock back");

        var saved = await Services!.GetRequiredService<IDataPortal<GamePlay.TableEdit>>().FetchAsync(tableId);
        Assert.IsTrue(saved.IsInCombat);
        Assert.AreEqual(clock, saved.CurrentTimeSeconds);

        var message = _published.OfType<CombatStateMessage>().Single();
        Assert.IsTrue(message.EnteringCombat);
        Assert.AreEqual(tableId.ToString(), message.CampaignId);
        CollectionAssert.Contains(_log, "Combat started!");
    }

    [TestMethod]
    public async Task StartCombat_TableInLobby_ChangesNothing()
    {
        var (service, tableId) = await SetupAsync(status: TableStatus.Lobby, currentRound: 0);

        var result = await service.StartCombatAsync(tableId);

        Assert.IsFalse(result.Changed);
        Assert.IsNotNull(result.Error);
        Assert.IsFalse(result.Table.IsInCombat);
        Assert.AreEqual(0, _published.Count);
    }

    [TestMethod]
    public async Task StartCombat_AlreadyInCombat_ChangesNothing()
    {
        var (service, tableId) = await SetupAsync(currentRound: 7, inCombat: true);

        var result = await service.StartCombatAsync(tableId);

        Assert.IsFalse(result.Changed);
        Assert.AreEqual(7, result.Table.CurrentRound, "Round counter must not restart");
    }

    [TestMethod]
    public async Task EndCombat_InCombat_KeepsRoundAndClock()
    {
        var (service, tableId) = await SetupAsync(currentRound: 7, inCombat: true);

        var result = await service.EndCombatAsync(tableId);

        Assert.IsTrue(result.Changed, result.Error);
        Assert.IsFalse(result.Table.IsInCombat);
        Assert.AreEqual(7, result.Table.CurrentRound);
        Assert.AreEqual(Start + 21, result.Table.CurrentTimeSeconds);
        Assert.IsFalse(_published.OfType<CombatStateMessage>().Single().EnteringCombat);
    }

    [TestMethod]
    public async Task EndCombat_CharacterActedAndRested_RoundAPStateCleared()
    {
        var (service, tableId) = await SetupAsync(currentRound: 3, inCombat: true);
        var id = await AddCharacterAsync(tableId);
        var character = await FetchCharacterAsync(id);
        // Mid-round: acted once (2 AP spent) and 3 AP locked by resting
        character.ActionPoints.ActionsTakenThisRound = 1;
        character.ActionPoints.Spent = 2;
        character.ActionPoints.Locked = 3;
        character.ActionPoints.Available = 0;
        character = await character.SaveAsync();

        var result = await service.EndCombatAsync(tableId);

        Assert.IsTrue(result.Changed, result.Error);
        var after = await FetchCharacterAsync(id);
        Assert.AreEqual(0, after.ActionPoints.ActionsTakenThisRound);
        Assert.AreEqual(0, after.ActionPoints.Spent);
        Assert.AreEqual(0, after.ActionPoints.Locked);
        Assert.AreEqual(3, after.ActionPoints.Available, "The rested AP comes back, with no recovery added");
    }

    [TestMethod]
    public async Task StartCombat_CharacterActedOutOfCombat_RoundAPStateCleared()
    {
        var (service, tableId) = await SetupAsync(currentRound: 3, inCombat: false);
        var id = await AddCharacterAsync(tableId);
        var character = await FetchCharacterAsync(id);
        // Reloaded between fights: an action paid for out of combat
        character.ActionPoints.Available = 4;
        character.ActionPoints.PayAction(ActionCostType.TwoAP);
        character = await character.SaveAsync();

        var result = await service.StartCombatAsync(tableId);

        Assert.IsTrue(result.Changed, result.Error);
        var after = await FetchCharacterAsync(id);
        Assert.AreEqual(0, after.ActionPoints.ActionsTakenThisRound, "The first combat action isn't a multiple action");
        Assert.AreEqual(0, after.ActionPoints.Spent);
        Assert.IsTrue(after.ActionPoints.CanRest);
        Assert.AreEqual(2, after.ActionPoints.Available, "What was paid stays paid");
    }

    #endregion

    #region Rounds

    [TestMethod]
    public async Task AdvanceRounds_CharacterAtTable_CharacterClockMatchesTable()
    {
        var (service, tableId) = await SetupAsync(inCombat: true);
        int characterId = await AddCharacterAsync(tableId);

        var first = await service.AdvanceRoundsAsync(tableId);
        Assert.IsTrue(first.Changed, first.Error);
        Assert.AreEqual(2, first.Table.CurrentRound);
        Assert.IsTrue(first.Advancement!.Success, string.Join("; ", first.Advancement.Errors));
        CollectionAssert.Contains(first.Advancement.UpdatedCharacterIds, characterId);
        Assert.AreEqual(first.Table.CurrentTimeSeconds, (await FetchCharacterAsync(characterId)).CurrentGameTimeSeconds,
            "The character's clock must end where the table's does, not a round ahead");

        var second = await service.AdvanceRoundsAsync(tableId, count: 3);
        Assert.AreEqual(5, second.Table.CurrentRound);
        Assert.AreEqual(second.Table.CurrentTimeSeconds, (await FetchCharacterAsync(characterId)).CurrentGameTimeSeconds);

        var events = _published.OfType<TimeEventMessage>().ToList();
        Assert.AreEqual(2, events.Count);
        Assert.AreEqual(3, events[1].Count);
        CollectionAssert.Contains(_log, "Advanced to round 2");
        CollectionAssert.Contains(_log, "Advanced 3 rounds to round 5");
    }

    [TestMethod]
    public async Task AdvanceRounds_CharacterAtVitOne_PassesOutSavedAndLogged()
    {
        var (service, tableId) = await SetupAsync(inCombat: true);
        int characterId = await AddCharacterAsync(tableId);
        var character = await FetchCharacterAsync(characterId);
        character.Vitality.Value = 1;
        _ = await character.SaveAsync();

        await service.AdvanceRoundsAsync(tableId);

        var after = await FetchCharacterAsync(characterId);
        Assert.IsTrue(after.IsPassedOut, "Passed out, and it's saved");
        Assert.IsFalse(after.CanAct);
        CollectionAssert.Contains(_log, "Clockwatcher passes out");
    }

    [TestMethod]
    public async Task AdvanceRounds_PassedOutAndRecovered_ComesToAndLogged()
    {
        var (service, tableId) = await SetupAsync(inCombat: true);
        int characterId = await AddCharacterAsync(tableId);
        var character = await FetchCharacterAsync(characterId);
        character.IsPassedOut = true;
        _ = await character.SaveAsync();

        await service.AdvanceRoundsAsync(tableId);

        Assert.IsFalse((await FetchCharacterAsync(characterId)).IsPassedOut);
        CollectionAssert.Contains(_log, "Clockwatcher comes to");
    }

    [TestMethod]
    public async Task AdvanceRounds_KnockedOutByGm_StaysOut()
    {
        var (service, tableId) = await SetupAsync(inCombat: true);
        int characterId = await AddCharacterAsync(tableId);
        var character = await FetchCharacterAsync(characterId);
        character.IsPassedOut = true;
        character.PassedOutByGm = true;
        _ = await character.SaveAsync();

        await service.AdvanceRoundsAsync(tableId, count: 3);

        Assert.IsTrue((await FetchCharacterAsync(characterId)).IsPassedOut, "Healthy, but only the GM brings them round");
    }

    [TestMethod]
    public async Task AdvanceRounds_PendingDamageTakesVitToZero_DiesSavedLoggedAndOutOfTheTimeline()
    {
        var (service, tableId) = await SetupAsync(inCombat: true);
        int characterId = await AddCharacterAsync(tableId);
        var character = await FetchCharacterAsync(characterId);
        character.Vitality.Value = 1;
        character.Vitality.PendingDamage = 2;
        _ = await character.SaveAsync();

        await service.AdvanceRoundsAsync(tableId);

        Assert.IsTrue((await FetchCharacterAsync(characterId)).IsDead);
        CollectionAssert.Contains(_log, "Clockwatcher dies");
        var atTable = await Services!.GetRequiredService<IDataPortal<GamePlay.TableCharacterList>>().FetchAsync(tableId);
        Assert.IsTrue(atTable.Single(c => c.CharacterId == characterId).IsDead);
    }

    [TestMethod]
    public async Task AdvanceRounds_SpentAP_RecoversAP()
    {
        var (service, tableId) = await SetupAsync(inCombat: true);
        int characterId = await AddCharacterAsync(tableId);
        var character = await FetchCharacterAsync(characterId);
        character.ActionPoints.Available = 0;
        _ = await character.SaveAsync();

        await service.AdvanceRoundsAsync(tableId);

        Assert.IsTrue((await FetchCharacterAsync(characterId)).ActionPoints.Available > 0);
    }

    [TestMethod]
    public async Task AdvanceRounds_TablePaused_ChangesNothing()
    {
        var (service, tableId) = await SetupAsync(status: TableStatus.Paused, currentRound: 4);

        var result = await service.AdvanceRoundsAsync(tableId);

        Assert.IsFalse(result.Changed);
        Assert.IsNull(result.Advancement, "Characters must not be processed when the table can't advance");
        Assert.AreEqual(4, result.Table.CurrentRound);
    }

    #endregion

    #region Clock

    [TestMethod]
    public async Task AdvanceTime_TenMinutes_ProcessesTenMinutes()
    {
        var (service, tableId) = await SetupAsync();
        int characterId = await AddCharacterAsync(tableId);

        var result = await service.AdvanceTimeAsync(tableId, 600);

        Assert.AreEqual(new TimeSkip(TimeEventType.EndOfMinute, 10), result.Skip);
        Assert.AreEqual(Start + 3 + 600, result.Table.CurrentTimeSeconds);
        Assert.AreEqual(result.Table.CurrentTimeSeconds, (await FetchCharacterAsync(characterId)).CurrentGameTimeSeconds);
        CollectionAssert.Contains(_log, "Advanced time by 10 minutes");
        Assert.AreEqual(TimeEventType.EndOfMinute, _published.OfType<TimeSkipMessage>().Single().SkipUnit);
    }

    [TestMethod]
    public async Task SetTime_TwoHoursAhead_ProcessesTwoHoursNotADay()
    {
        var (service, tableId) = await SetupAsync();
        int characterId = await AddCharacterAsync(tableId);
        long target = Start + 3 + 7200;

        var result = await service.SetTimeAsync(tableId, target);

        Assert.AreEqual(new TimeSkip(TimeEventType.EndOfHour, 2), result.Skip);
        Assert.AreEqual(target, result.Table.CurrentTimeSeconds);
        Assert.AreEqual(target, (await FetchCharacterAsync(characterId)).CurrentGameTimeSeconds,
            "The character's clock must end where the table's does");
    }

    [TestMethod]
    public async Task SetTime_Backwards_ProcessesNothing()
    {
        var (service, tableId) = await SetupAsync(currentRound: 10);

        var result = await service.SetTimeAsync(tableId, Start);

        Assert.IsTrue(result.Changed, result.Error);
        Assert.AreEqual(Start, result.Table.CurrentTimeSeconds);
        Assert.IsNull(result.Advancement);
    }

    [TestMethod]
    public async Task SetTime_InLobby_SetsStartTime()
    {
        var (service, tableId) = await SetupAsync(status: TableStatus.Lobby, currentRound: 0);

        var result = await service.SetTimeAsync(tableId, 5_000);

        Assert.IsTrue(result.Changed, result.Error);
        Assert.AreEqual(5_000, result.Table.StartTimeSeconds);
        Assert.IsNull(result.Advancement);
    }

    [TestMethod]
    [DataRow(2L, null, 0)]
    [DataRow(3L, TimeEventType.EndOfRound, 1)]
    [DataRow(30L, TimeEventType.EndOfRound, 10)]
    [DataRow(60L, TimeEventType.EndOfMinute, 1)]
    [DataRow(90L, TimeEventType.EndOfMinute, 1)]
    [DataRow(600L, TimeEventType.EndOfMinute, 10)]
    [DataRow(5400L, TimeEventType.EndOfMinute, 90)]
    [DataRow(7200L, TimeEventType.EndOfHour, 2)]
    [DataRow(9000L, TimeEventType.EndOfMinute, 150)]
    [DataRow(86400L, TimeEventType.EndOfDay, 1)]
    [DataRow(1209600L, TimeEventType.EndOfWeek, 2)]
    [DataRow(90061L, TimeEventType.EndOfMinute, 1501)]
    public void GetSkipUnits_Seconds_LargestEvenUnit(long seconds, TimeEventType? unit, int count)
    {
        var skip = TableTimeService.GetSkipUnits(seconds);

        if (unit is null)
        {
            Assert.IsNull(skip);
            return;
        }
        Assert.AreEqual(new TimeSkip(unit.Value, count), skip);
    }

    #endregion
}
