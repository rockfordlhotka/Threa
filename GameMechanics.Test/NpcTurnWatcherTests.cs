using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Agents;
using GameMechanics.Combat;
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
/// Waiting for the NPCs' turn (design/NPC_AGENT_MCP.md, stage 5): the wait returns when an NPC
/// has something new to decide, and the cursor keeps it from returning twice for the same thing.
/// </summary>
[TestClass]
public class NpcTurnWatcherTests : TestBase
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(300);

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<IDiceRoller>(new DeterministicDiceRoller());
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private sealed record Scenario(Guid TableId, int Brigand, int Guard, NpcTurnWatcher Watcher,
        RoundPhaseService Phases, TableTimeService Time, ITargetingInteractionManager Targeting);

    /// <summary>An active table with a Brigand NPC and a Guard player character (6 AP, 10 FAT each).</summary>
    private async Task<Scenario> SetupAsync(bool inCombat)
    {
        var provider = InitServices();
        var tableDal = provider.GetRequiredService<ITableDal>();
        var table = await tableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Ambush", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, CurrentRound = 1, IsInCombat = inCombat,
            StartTimeSeconds = 1_000_000
        });

        var characters = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var brigand = characters.Create(42);
        brigand.Name = "Brigand";
        brigand.IsNpc = true;
        brigand = await brigand.SaveAsync();
        var guard = characters.Create(42);
        guard.Name = "Guard";
        guard = await guard.SaveAsync();

        var characterDal = provider.GetRequiredService<ICharacterDal>();
        foreach (var id in new[] { brigand.Id, guard.Id })
        {
            var dto = await characterDal.GetCharacterAsync(id);
            dto.Skills[0].Level += 200;
            dto.ActionPointMax = 10;
            dto.ActionPointAvailable = 6;
            dto.FatValue = 10;
            await characterDal.SaveCharacterAsync(dto);
            await tableDal.AddCharacterToTableAsync(new TableCharacter
            {
                TableId = table.Id, CharacterId = id, PlayerId = 42, JoinedAt = DateTime.UtcNow
            });
        }

        var watcher = provider.GetRequiredService<NpcTurnWatcher>();
        watcher.PollInterval = TimeSpan.FromMilliseconds(10);
        return new Scenario(table.Id, brigand.Id, guard.Id, watcher,
            provider.GetRequiredService<RoundPhaseService>(), provider.GetRequiredService<TableTimeService>(),
            provider.GetRequiredService<ITargetingInteractionManager>());
    }

    /// <summary>Starts a wait and checks it's still waiting, so what follows is what wakes it.</summary>
    private static async Task<Task<AgentTurnResult>> StartWaitingAsync(Scenario s, string? cursor)
    {
        var wait = s.Watcher.WaitAsync(s.TableId, cursor, Long);
        await Task.Delay(100);
        Assert.IsFalse(wait.IsCompleted, wait.IsCompleted ? $"Returned early: {Describe(await wait)}" : "");
        return wait;
    }

    private static string Describe(AgentTurnResult r) =>
        $"{r.Status}: " + string.Join("; ", r.Needs.Select(n => $"{n.Kind}{(n.IsNew ? "*" : "")} {n.Message}"));

    private static AgentTurnNeed Only(AgentTurnResult result, string kind) =>
        result.Needs.Where(n => n.IsNew).ToList() is [var need] && need.Kind == kind
            ? need
            : throw new AssertFailedException($"Expected only a new {kind}; got {Describe(result)}");

    [TestMethod]
    public async Task Wait_NoCursorInCombat_ReturnsAtOnce()
    {
        var s = await SetupAsync(inCombat: true);

        var result = await s.Watcher.WaitAsync(s.TableId, null, Short);

        Assert.AreEqual("Decide", result.Status);
        Assert.IsTrue(result.InCombat);
        Assert.AreEqual("Start", result.Stage);
        Only(result, "CombatStarted");
    }

    [TestMethod]
    public async Task Wait_OutOfCombat_CombatStartWakes()
    {
        var s = await SetupAsync(inCombat: false);
        var wait = await StartWaitingAsync(s, null);

        await s.Time.StartCombatAsync(s.TableId);
        var result = await wait;

        Assert.AreEqual("Decide", result.Status);
        Assert.IsTrue(result.InCombat);
        Only(result, "CombatStarted");
    }

    [TestMethod]
    public async Task Wait_NothingNew_TimesOutWithACursor()
    {
        var s = await SetupAsync(inCombat: true);
        var first = await s.Watcher.WaitAsync(s.TableId, null, Short);

        var second = await s.Watcher.WaitAsync(s.TableId, first.Cursor, Short);

        Assert.AreEqual("TimedOut", second.Status);
        Assert.AreEqual(0, second.Needs.Count, Describe(second));
        Assert.AreEqual(first.Cursor, second.Cursor);
    }

    [TestMethod]
    public async Task Wait_BuyBacksCalled_WakesWithUndeclaredNpc_DeclarationsDontWake()
    {
        var s = await SetupAsync(inCombat: true);
        var start = await s.Watcher.WaitAsync(s.TableId, null, Short);
        var wait = await StartWaitingAsync(s, start.Cursor);

        await s.Phases.CallForBuyBacksAsync(s.TableId);
        var result = await wait;

        var need = Only(result, "BuyBackCall");
        CollectionAssert.AreEqual(new[] { s.Brigand }, need.NpcIds.ToArray());
        Assert.AreEqual("BuyBackCall", result.Stage);

        // The player declaring changes the timeline but gives the NPCs nothing new to decide
        var again = s.Watcher.WaitAsync(s.TableId, result.Cursor, Short);
        await s.Phases.DeclareBuyBackAsync(s.TableId, s.Guard, 1, ActionCostType.OneAPOneFat);
        Assert.AreEqual("TimedOut", (await again).Status);
    }

    [TestMethod]
    public async Task Wait_PhaseP_WakesForEveryNpc_EarlierPlayerPhaseDoesNot()
    {
        var s = await SetupAsync(inCombat: true);
        await s.Phases.CallForBuyBacksAsync(s.TableId);
        await s.Phases.DeclareBuyBackAsync(s.TableId, s.Guard, 1, ActionCostType.OneAPOneFat);
        var call = await s.Watcher.WaitAsync(s.TableId, null, Short);
        await s.Phases.CloseBuyBacksAsync(s.TableId);

        // P-1: only the player bought back, so nothing for the NPCs
        var wait = s.Watcher.WaitAsync(s.TableId, call.Cursor, Short);
        await s.Phases.PlayNextPhaseAsync(s.TableId);
        var early = await wait;
        Assert.AreEqual("TimedOut", early.Status, Describe(early));
        Assert.AreEqual("P-1", early.CurrentPhase);

        wait = await StartWaitingAsync(s, early.Cursor);
        await s.Phases.PlayNextPhaseAsync(s.TableId);
        var result = await wait;

        var need = Only(result, "NpcPhase");
        Assert.AreEqual("P", need.Phase);
        CollectionAssert.AreEqual(new[] { s.Brigand }, need.NpcIds.ToArray());
    }

    [TestMethod]
    public async Task Wait_NpcBoughtBack_WakesInItsPhase()
    {
        var s = await SetupAsync(inCombat: true);
        await s.Phases.CallForBuyBacksAsync(s.TableId);
        await s.Phases.DeclareBuyBackAsync(s.TableId, s.Brigand, 2, ActionCostType.OneAPOneFat);
        var call = await s.Watcher.WaitAsync(s.TableId, null, Short);
        await s.Phases.CloseBuyBacksAsync(s.TableId);

        var wait = await StartWaitingAsync(s, call.Cursor);
        await s.Phases.PlayNextPhaseAsync(s.TableId);
        var need = Only(await wait, "NpcPhase");

        Assert.AreEqual("P-2", need.Phase);
        CollectionAssert.AreEqual(new[] { s.Brigand }, need.NpcIds.ToArray());
    }

    [TestMethod]
    public async Task Wait_BuyForwardsCalled_Wakes()
    {
        var s = await SetupAsync(inCombat: true);
        await s.Phases.CallForBuyBacksAsync(s.TableId);
        await s.Phases.CloseBuyBacksAsync(s.TableId);
        await s.Phases.PlayNextPhaseAsync(s.TableId);
        var p = await s.Watcher.WaitAsync(s.TableId, null, Short);

        var wait = await StartWaitingAsync(s, p.Cursor);
        await s.Phases.CallForBuyForwardsAsync(s.TableId);
        var need = Only(await wait, "BuyForwardCall");

        Assert.AreEqual("P+1", need.Phase);
    }

    [TestMethod]
    public async Task Wait_PlayerAttacksNpc_WakesWithTheInteraction_OnlyOnce()
    {
        var s = await SetupAsync(inCombat: true);
        var start = await s.Watcher.WaitAsync(s.TableId, null, Short);
        var wait = await StartWaitingAsync(s, start.Cursor);

        var attack = new TargetingAttackerData { ActionType = TargetingActionType.MeleeAttack, WeaponName = "Club", SkillAS = 10 };
        var (interaction, _) = await s.Targeting.StartInteractionAsync(s.TableId, s.Guard, "Guard", s.Brigand, "Brigand", attack);
        var result = await wait;

        var need = Only(result, "Attacked");
        Assert.AreEqual(interaction.InteractionId, need.InteractionId);
        CollectionAssert.AreEqual(new[] { s.Brigand }, need.NpcIds.ToArray());

        // Still open, but already reported
        var again = await s.Watcher.WaitAsync(s.TableId, result.Cursor, Short);
        Assert.AreEqual("TimedOut", again.Status);
        Assert.IsTrue(again.Needs.Any(n => n.Kind == "Attacked" && !n.IsNew), "Open attacks are still listed");
    }

    [TestMethod]
    public async Task Wait_CombatEnds_Wakes()
    {
        var s = await SetupAsync(inCombat: true);
        var start = await s.Watcher.WaitAsync(s.TableId, null, Short);
        var wait = await StartWaitingAsync(s, start.Cursor);

        await s.Time.EndCombatAsync(s.TableId);
        var result = await wait;

        Assert.IsFalse(result.InCombat);
        Only(result, "CombatEnded");
    }

    [TestMethod]
    public async Task Wait_Cancelled_Throws()
    {
        var s = await SetupAsync(inCombat: false);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAsync<OperationCanceledException>(() => s.Watcher.WaitAsync(s.TableId, null, Long, cts.Token));
    }

    [TestMethod]
    public async Task Wait_BadCursor_Throws()
    {
        var s = await SetupAsync(inCombat: true);

        await Assert.ThrowsExactlyAsync<AgentActionException>(() => s.Watcher.WaitAsync(s.TableId, "not-a-cursor", Short));
    }
}
