using Csla;
using GameMechanics.Reference;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Linq;
using System.Threading.Tasks;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

[TestClass]
public class ActionPointsTests
{
    [TestMethod]
    [DataRow(0, 1, DisplayName = "Zero skill levels returns minimum 1")]
    [DataRow(-5, 1, DisplayName = "Negative skill levels returns minimum 1")]
    [DataRow(10, 1, DisplayName = "10 skill levels returns 1 (10/20 = 0, but minimum 1)")]
    [DataRow(19, 1, DisplayName = "19 skill levels returns 1 (19/20 = 0, but minimum 1)")]
    [DataRow(20, 1, DisplayName = "20 skill levels returns 1 (20/20 = 1)")]
    [DataRow(21, 1, DisplayName = "21 skill levels returns 1 (21/20 = 1)")]
    [DataRow(39, 1, DisplayName = "39 skill levels returns 1 (39/20 = 1)")]
    [DataRow(40, 2, DisplayName = "40 skill levels returns 2 (40/20 = 2)")]
    [DataRow(47, 2, DisplayName = "47 skill levels returns 2 (47/20 = 2)")]
    [DataRow(60, 3, DisplayName = "60 skill levels returns 3 (60/20 = 3)")]
    [DataRow(100, 5, DisplayName = "100 skill levels returns 5 (100/20 = 5)")]
    [DataRow(120, 6, DisplayName = "120 skill levels returns 6 (120/20 = 6)")]
    public void CalculateMax_ReturnsExpectedMaxAP(int totalSkillLevels, int expectedMaxAP)
    {
        var result = ActionPoints.CalculateMax(totalSkillLevels);
        Assert.AreEqual(expectedMaxAP, result);
    }

    [TestMethod]
    public void CalculateRecovery_ReturnsMinimum1_WhenFatigueLessThan4()
    {
        Assert.AreEqual(1, ActionPoints.CalculateRecovery(0));
        Assert.AreEqual(1, ActionPoints.CalculateRecovery(1));
        Assert.AreEqual(1, ActionPoints.CalculateRecovery(2));
        Assert.AreEqual(1, ActionPoints.CalculateRecovery(3));
    }

    [TestMethod]
    [DataRow(4, 1, DisplayName = "FAT 4 recovers 1 AP")]
    [DataRow(8, 2, DisplayName = "FAT 8 recovers 2 AP")]
    [DataRow(12, 3, DisplayName = "FAT 12 recovers 3 AP")]
    [DataRow(16, 4, DisplayName = "FAT 16 recovers 4 AP")]
    [DataRow(20, 5, DisplayName = "FAT 20 recovers 5 AP")]
    public void CalculateRecovery_ReturnsExpectedRecovery(int fatigue, int expectedRecovery)
    {
        var result = ActionPoints.CalculateRecovery(fatigue);
        Assert.AreEqual(expectedRecovery, result);
    }
}

/// <summary>
/// ACTION_POINTS.md: "AP Recovery = Current FAT / 4 (minimum 1)" and
/// "Recovery is calculated from current FAT, not maximum FAT".
/// </summary>
[TestClass]
public class ActionPointsRecoveryTests : TestBase
{
    private CharacterEdit CreateCharacter()
    {
        var provider = InitServices();
        var dp = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var c = dp.Create(42);
        Assert.IsTrue(c.Fatigue.BaseValue >= 8, "Test character needs max FAT >= 8");
        return c;
    }

    [TestMethod]
    [DataRow(0, 1, DisplayName = "FAT 0 recovers 1 (minimum)")]
    [DataRow(3, 1, DisplayName = "FAT 3 recovers 1 (minimum)")]
    [DataRow(4, 1, DisplayName = "FAT 4 recovers 1")]
    [DataRow(7, 1, DisplayName = "FAT 7 recovers 1")]
    [DataRow(8, 2, DisplayName = "FAT 8 recovers 2")]
    public void EndOfRound_CurrentFatigueBelowMax_RecoveryUsesCurrentFatigue(int currentFat, int expectedRecovery)
    {
        var c = CreateCharacter();
        c.Fatigue.Value = currentFat;

        c.ActionPoints.EndOfRound();

        Assert.AreEqual(expectedRecovery, c.ActionPoints.Recovery);
    }

    [TestMethod]
    public void Create_FullFatigue_RecoveryUsesFatigue()
    {
        var c = CreateCharacter();

        Assert.AreEqual(ActionPoints.CalculateRecovery(c.Fatigue.Value), c.ActionPoints.Recovery);
    }

    [TestMethod]
    public void FatigueValueChanged_LowerFatigue_RecoveryTracksCurrentFatigue()
    {
        var c = CreateCharacter();

        c.Fatigue.Value = 4;

        Assert.AreEqual(1, c.ActionPoints.Recovery);
    }

    [TestMethod]
    public void CharacterEndOfRound_PendingFatigueDamage_RecoveryUsesFatigueAfterDamage()
    {
        var c = CreateCharacter();
        c.Fatigue.Value = 8;
        c.Fatigue.PendingDamage = 8; // half (4) applies this round -> FAT 4 (natural +1 recovery applies first)

        c.EndOfRound();

        Assert.AreEqual(ActionPoints.CalculateRecovery(c.Fatigue.Value), c.ActionPoints.Recovery);
        Assert.IsTrue(c.Fatigue.Value < 8);
        Assert.AreEqual(1, c.ActionPoints.Recovery);
    }
}

/// <summary>
/// ACTION_POINTS.md: Max AP limits recovery, not how much AP a character can hold.
/// </summary>
[TestClass]
public class ActionPointsAboveMaxTests : TestBase
{
    private CharacterEdit CreateCharacter()
    {
        var provider = InitServices();
        return provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
    }

    [TestMethod]
    public void EndOfRound_AvailableAboveMax_KeepsItAndRecoversNothing()
    {
        var c = CreateCharacter();
        int above = c.ActionPoints.Max + 3;
        c.ActionPoints.Available = above;

        c.ActionPoints.EndOfRound();

        Assert.AreEqual(above, c.ActionPoints.Available);
    }

    [TestMethod]
    public void EndOfRound_BelowMax_RecoveryStopsAtMax()
    {
        var c = CreateCharacter();
        c.Fatigue.Value = 40; // recovery 10, far more than the gap
        c.ActionPoints.Available = c.ActionPoints.Max - 1;

        c.ActionPoints.EndOfRound();

        Assert.AreEqual(c.ActionPoints.Max, c.ActionPoints.Available);
    }

    [TestMethod]
    public void EndOfRound_LockedAboveMax_ComesBackInFull()
    {
        // AP locked by resting is the character's own AP, not recovery
        var c = CreateCharacter();
        c.ActionPoints.Available = 0;
        c.ActionPoints.Locked = c.ActionPoints.Max + 2;

        c.ActionPoints.EndOfRound();

        Assert.AreEqual(c.ActionPoints.Max + 2, c.ActionPoints.Available);
        Assert.AreEqual(0, c.ActionPoints.Locked);
    }

    [TestMethod]
    public async System.Threading.Tasks.Task Fetch_SavedAboveMax_KeepsAvailable()
    {
        var c = CreateCharacter();
        c.Name = "Charged up";
        c = await c.SaveAsync();
        int above = c.ActionPoints.Max + 2;
        var dal = Services!.GetRequiredService<Threa.Dal.ICharacterDal>();
        var dto = await dal.GetCharacterAsync(c.Id);
        dto.ActionPointAvailable = above;
        await dal.SaveCharacterAsync(dto);

        var fetched = await Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(c.Id);

        Assert.AreEqual(above, fetched.ActionPoints.Available, "Loading (and its rules) doesn't cap AP at Max");
    }
}

/// <summary>
/// A new character and a spawned NPC start at full AP when no AP is saved yet (Rocky
/// 2026-12-22; ACTION_POINTS.md "Starting Action Points"): ActionPoints Create sets Available =
/// Max, and NpcSpawner copies the template's ActionPointMax into the spawn's Available.
/// </summary>
[TestClass]
public class StartingActionPointsTests : TestBase
{
    protected override void ConfigureAdditionalServices(IServiceCollection services) => services.AddGameMechanics();

    [TestMethod]
    public async Task Create_NewCharacter_StartsAtFullAP()
    {
        var provider = InitServices();
        var dp = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var character = dp.Create(42);
        character.Name = "New recruit";

        Assert.IsTrue(character.ActionPoints.Max >= 1, "Max AP is at least 1");
        Assert.AreEqual(character.ActionPoints.Max, character.ActionPoints.Available,
            "A new character starts at full AP");
        Assert.AreEqual(0, character.ActionPoints.Spent);
        Assert.AreEqual(0, character.ActionPoints.ActionsTakenThisRound);

        character = await character.SaveAsync();
        var loaded = await dp.FetchAsync(character.Id);
        Assert.AreEqual(loaded.ActionPoints.Max, loaded.ActionPoints.Available,
            "Still full when loaded back: no AP was saved before it");
    }

    [TestMethod]
    public async Task NpcSpawner_SpawnedNpc_StartsAtFullAP()
    {
        var provider = InitServices();
        var dp = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var dal = provider.GetRequiredService<ICharacterDal>();
        var tables = provider.GetRequiredService<ITableDal>();

        // A template with skill levels enough for Max AP above the minimum (as the tests set the
        // pools on the saved rows: max AP = total skill levels / 20)
        var source = dp.Create(42);
        source.Name = "Bandit";
        source.IsNpc = true;
        await source.Skills.AddSkillAsync("Swords",
            provider.GetRequiredService<IDataPortal<SkillList>>(),
            provider.GetRequiredService<IChildDataPortal<SkillEdit>>());
        source = await source.SaveAsync();
        var stored = await dal.GetCharacterAsync(source.Id);
        stored.Skills.First(s => s.Name == "Swords").Level += 200;
        stored.ActionPointMax = 10;
        await dal.SaveCharacterAsync(stored);

        var creatorPortal = provider.GetRequiredService<IDataPortal<NpcTemplateCreator>>();
        var creator = creatorPortal.Create();
        creator.SourceCharacterId = source.Id;
        creator.TemplateName = "Bandit Template";
        creator = await creatorPortal.ExecuteAsync(creator);
        Assert.IsTrue(creator.Success, creator.ErrorMessage);

        var table = await tables.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Ambush", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy
        });

        var spawnerPortal = provider.GetRequiredService<IDataPortal<NpcSpawner>>();
        var spawner = spawnerPortal.Create();
        spawner.TemplateId = creator.CreatedTemplateId;
        spawner.TableId = table.Id;
        spawner.Name = "Bandit 1";
        spawner = await spawnerPortal.ExecuteAsync(spawner);
        Assert.IsTrue(spawner.Success, spawner.ErrorMessage);

        var spawned = await dal.GetCharacterAsync(spawner.SpawnedCharacterId);
        Assert.AreEqual(10, spawned.ActionPointMax, "The template's Max AP is copied");
        Assert.AreEqual(10, spawned.ActionPointAvailable, "A spawned NPC starts at max AP");
        Assert.AreEqual(0, spawned.ActionPointSpent);
        Assert.AreEqual(0, spawned.ActionsTakenThisRound);

        var loaded = await dp.FetchAsync(spawner.SpawnedCharacterId);
        Assert.AreEqual(loaded.ActionPoints.Max, loaded.ActionPoints.Available,
            "The NPC is at full AP when played");
    }
}
