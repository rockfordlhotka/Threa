using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Effects.Behaviors;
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
/// Rocky 2026-12-06: before a time skip the GM is warned who would die or pass out during it
/// (design/TIME_SYSTEM.md "Warning the GM Before a Skip"), from the skip run on copies that are
/// never saved.
/// </summary>
[TestClass]
public class TimeSkipWarningTests : TestBase
{
    private static readonly Guid TableId = Guid.NewGuid();
    private const long TableStart = 3600L * 10;

    // Focus rolls always fail: a character at low FAT or VIT passes out
    private readonly DeterministicDiceRoller _dice = DeterministicDiceRoller.WithFixed4dFPlus(-10);

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private async Task<(int Healthy, int Wounded, int Tired)> SetupAsync()
    {
        InitServices();
        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var effects = Services!.GetRequiredService<IChildDataPortal<EffectRecord>>();

        var healthy = portal.Create(42); healthy.Name = "Healthy";
        healthy.CurrentGameTimeSeconds = TableStart;
        healthy = await healthy.SaveAsync();

        // A Critical wound bleeds 3 VIT a minute: dead within the hour
        var wounded = portal.Create(42); wounded.Name = "Wounded";
        wounded.CurrentGameTimeSeconds = TableStart;
        WoundBehavior.CreateCustomWound(wounded, effects, "Torso", "Critical", null);
        wounded = await wounded.SaveAsync();

        // FAT 2: a Focus roll every round, which fails
        var tired = portal.Create(42); tired.Name = "Tired";
        tired.CurrentGameTimeSeconds = TableStart;
        tired.Fatigue.Value = 2;
        tired = await tired.SaveAsync();

        var tables = Services!.GetRequiredService<ITableDal>();
        await tables.SaveTableAsync(new GameTable
        {
            Id = TableId, Name = "Long Rest", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, StartTimeSeconds = TableStart
        });
        foreach (var id in new[] { healthy.Id, wounded.Id, tired.Id })
            await tables.AddCharacterToTableAsync(new TableCharacter { TableId = TableId, CharacterId = id, PlayerId = 42, JoinedAt = DateTime.UtcNow });
        return (healthy.Id, wounded.Id, tired.Id);
    }

    [TestMethod]
    public async Task PreviewAdvanceAsync_WoundedAndTired_WarnsWhoDiesAndPassesOutAndWhen()
    {
        var (_, wounded, tired) = await SetupAsync();
        var time = Services!.GetRequiredService<TableTimeService>();

        var preview = await time.PreviewAdvanceAsync(TableId, 3600);

        Assert.IsTrue(preview.ShouldWarn);
        var death = preview.Warnings.Single(w => w.Dies);
        Assert.AreEqual(wounded, death.CharacterId);
        Assert.IsTrue(death.AfterSeconds > 0 && death.AfterSeconds < 3600, "during the hour, not at its end");
        Assert.AreEqual(GameRules.SecondsPerRound, preview.Warnings.Single(w => w.CharacterId == tired).AfterSeconds,
            "the tired one passes out in the first round");
        Assert.IsFalse(preview.Warnings.Any(w => w.CharacterName == "Healthy"));
        Assert.IsTrue(preview.Warnings.First().AfterSeconds <= preview.Warnings.Last().AfterSeconds, "in the order it happens");
        StringAssert.StartsWith(death.Describe(), "Wounded dies after about ");
    }

    [TestMethod]
    public async Task PreviewAdvanceAsync_Checked_NothingSaved()
    {
        var (_, wounded, tired) = await SetupAsync();
        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var before = await portal.FetchAsync(wounded);

        await Services!.GetRequiredService<TableTimeService>().PreviewAdvanceAsync(TableId, 3600);

        var after = await portal.FetchAsync(wounded);
        Assert.AreEqual(before.Version, after.Version, "the copies are never saved");
        Assert.IsFalse(after.IsDead);
        Assert.AreEqual(TableStart, after.CurrentGameTimeSeconds);
        Assert.IsFalse((await portal.FetchAsync(tired)).IsPassedOut);
    }

    [TestMethod]
    public async Task PreviewAdvanceAsync_NothingWouldHappen_NoWarning()
    {
        var (healthy, _, _) = await SetupAsync();
        var tables = Services!.GetRequiredService<ITableDal>();
        // Only the healthy character at the table
        foreach (var tc in await tables.GetTableCharactersAsync(TableId))
            if (tc.CharacterId != healthy)
                await tables.RemoveCharacterFromTableAsync(TableId, tc.CharacterId);

        var preview = await Services!.GetRequiredService<TableTimeService>().PreviewAdvanceAsync(TableId, 86400);

        Assert.IsFalse(preview.ShouldWarn);
    }

    [TestMethod]
    public async Task PreviewSetTimeAsync_ClockBackOrTableNotActive_NoWarning()
    {
        await SetupAsync();
        var time = Services!.GetRequiredService<TableTimeService>();

        Assert.IsFalse((await time.PreviewSetTimeAsync(TableId, TableStart - 600)).ShouldWarn, "back: nothing is processed");
        Assert.IsTrue((await time.PreviewSetTimeAsync(TableId, TableStart + 3600)).ShouldWarn, "forward: as a skip");
    }

    [TestMethod]
    public async Task PreviewAdvanceAsync_MatchesTheSkip_TheWoundedDiesWhenThePreviewSaid()
    {
        var (_, wounded, _) = await SetupAsync();
        var time = Services!.GetRequiredService<TableTimeService>();
        var preview = await time.PreviewAdvanceAsync(TableId, 3600);

        await time.AdvanceTimeAsync(TableId, 3600);

        var died = (await Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(wounded)).DiedAtGameTime;
        Assert.AreEqual(TableStart + preview.Warnings.Single(w => w.Dies).AfterSeconds, died);
    }

    [DataTestMethod]
    [DataRow(3L, "1 round")]
    [DataRow(45L, "15 rounds")]
    [DataRow(60L, "about 1 minute")]
    [DataRow(47 * 60L + 30, "about 47 minutes")]
    [DataRow(2 * 3600L, "2 hours")]
    [DataRow(3600L + 25 * 60, "about 1 hour 25 minutes")]
    [DataRow(3 * 86400L + 4 * 3600, "about 3 days 4 hours")]
    public void TimeSkipWarning_After_InWords(long seconds, string expected)
    {
        Assert.AreEqual(expected, TimeSkipWarning.After(seconds));
    }
    [TestMethod]
    public void ForCharacter_SoloPlay_WarnsWithoutChangingTheCharacter()
    {
        InitServices();
        var c = Services!.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        c.Name = "Solo";
        c.CurrentGameTimeSeconds = TableStart;
        var effects = Services!.GetRequiredService<IChildDataPortal<EffectRecord>>();
        WoundBehavior.CreateCustomWound(c, effects, "Torso", "Critical", null);
        int vit = c.Vitality.Value;

        var preview = TimeSkipPreview.ForCharacter(c, 3600, effects, _dice);

        Assert.IsTrue(preview.Warnings.Any(w => w.Dies && w.CharacterName == "Solo"));
        Assert.AreEqual(TableStart, c.CurrentGameTimeSeconds, "a copy was run");
        Assert.AreEqual(vit, c.Vitality.Value);
        Assert.IsFalse(c.IsDead);
    }
}