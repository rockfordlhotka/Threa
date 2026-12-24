using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Agents;
using GameMechanics.Combat;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using GameMechanics.RollCalls;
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
    public async Task Wait_GmInstructsTheAgent_WakesOnceAndIsReadOnceTheCursorComesBack()
    {
        var s = await SetupAsync(inCombat: false);
        var desk = Services!.GetRequiredService<NpcAgentDesk>();
        var wait = await StartWaitingAsync(s, null);

        Assert.IsNull(desk.Instruct(s.TableId, "The brigand retreats."));
        var result = await wait;

        var need = Only(result, "Instruction");
        Assert.AreEqual("The brigand retreats.", need.Message);
        Assert.IsFalse(desk.Get(s.TableId).Instructions.Single().IsRead);

        var next = await s.Watcher.WaitAsync(s.TableId, result.Cursor, Short);
        Assert.AreEqual("TimedOut", next.Status, Describe(next));
        Assert.IsFalse(next.Needs.Single().IsNew);
        Assert.IsTrue(desk.Get(s.TableId).Instructions.Single().IsRead);

        desk.Report(s.TableId, new NpcAgentStatus(null, null, null, null, null), [need.InstructionId!.Value]);
        Assert.IsEmpty((await s.Watcher.WaitAsync(s.TableId, null, Short)).Needs);
    }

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

    // ---- The GM's call for a roll (design/CALLED_ROLLS.md, stage 4) ----

    [TestMethod]
    public async Task Wait_GmCallsForARollFromAnNpc_WakesWithTheCall_OutOfCombat()
    {
        var s = await SetupAsync(inCombat: false);
        var rollCalls = Services!.GetRequiredService<RollCallService>();
        var wait = await StartWaitingAsync(s, null);

        var call = (await rollCalls.CallAsync(new RollCallRequest(s.TableId, "WIL", [s.Brigand, s.Guard],
            HideTargetValue: true, Note: "A cold wind."))).Call!;
        var need = Only(await wait, "RollCall");

        Assert.AreEqual(call.CallId, need.CallId);
        CollectionAssert.AreEqual(new[] { s.Brigand }, need.NpcIds.ToArray(), "Only the NPC, not the player's character");
        StringAssert.Contains(need.Message, "the TV is hidden");
        Assert.IsFalse(need.Message.Contains("TV 8"), need.Message);
        StringAssert.Contains(need.Message, "A cold wind.");
        StringAssert.Contains(need.Message, "answer_roll_call");
    }

    [TestMethod]
    public async Task Wait_RollCallAnswered_NoLongerListed()
    {
        var s = await SetupAsync(inCombat: true);
        var rollCalls = Services!.GetRequiredService<RollCallService>();
        var call = (await rollCalls.CallAsync(new RollCallRequest(s.TableId, "WIL", [s.Brigand]))).Call!;
        var first = await s.Watcher.WaitAsync(s.TableId, null, Short);
        var need = first.Needs.Single(n => n.Kind == "RollCall");
        Assert.IsTrue(need.IsNew);
        StringAssert.Contains(need.Message, "(TV 8)");

        SignInAsAgent(s.TableId);
        var answer = await rollCalls.AnswerAsync(call.CallId, s.Brigand);
        Assert.IsTrue(answer.Succeeded, answer.Error);
        var after = await s.Watcher.PeekAsync(s.TableId, first.Cursor);

        Assert.IsFalse(after.Needs.Any(n => n.Kind == "RollCall"), Describe(after));
    }

    [TestMethod]
    public async Task Wait_RollCallForAPlayersCharacterOnly_DoesntWake()
    {
        var s = await SetupAsync(inCombat: false);
        var rollCalls = Services!.GetRequiredService<RollCallService>();
        var wait = s.Watcher.WaitAsync(s.TableId, null, Short);

        await rollCalls.CallAsync(new RollCallRequest(s.TableId, "WIL", [s.Guard]));
        var result = await wait;

        Assert.AreEqual("TimedOut", result.Status, Describe(result));
    }

    // ---- A power cast on an NPC waiting for its answer (design/POWERS.md stage 5c) ----

    private static GameMechanics.Powers.PowerOffer OfferOn(Scenario s, int targetId, bool npc) => new()
    {
        TableId = s.TableId, CasterId = s.Guard, CasterName = "Guard", TargetId = targetId,
        TargetName = npc ? "Brigand" : "Guard", TargetIsNpc = npc, TargetPlayerId = npc ? 0 : 42,
        PowerName = "Ward", Roll = new GameMechanics.Powers.CastRoll(true, 2, "")
    };

    [TestMethod]
    public async Task Wait_PowerCastOnAnNpc_WakesWithTheOffer()
    {
        var s = await SetupAsync(inCombat: false);
        var tracker = Services!.GetRequiredService<GameMechanics.Powers.PowerOfferTracker>();
        var wait = await StartWaitingAsync(s, null);

        var offer = tracker.Add(OfferOn(s, s.Brigand, npc: true));
        var need = Only(await wait, "PowerOffer");

        Assert.AreEqual(offer.OfferId, need.OfferId);
        CollectionAssert.AreEqual(new[] { s.Brigand }, need.NpcIds.ToArray());
        StringAssert.Contains(need.Message, "answer_power_offer");
        StringAssert.Contains(need.Message, "rolls WIL");
    }

    [TestMethod]
    public async Task PowerOffer_TheAgentAnswersForItsNpc_NoLongerListed()
    {
        var s = await SetupAsync(inCombat: false);
        var tracker = Services!.GetRequiredService<GameMechanics.Powers.PowerOfferTracker>();
        var offers = Services!.GetRequiredService<GameMechanics.Powers.PowerOfferService>();
        var offer = tracker.Add(OfferOn(s, s.Brigand, npc: true));
        var first = await s.Watcher.PeekAsync(s.TableId);
        Assert.IsTrue(first.Needs.Any(n => n.Kind == "PowerOffer"), Describe(first));

        SignInAsAgent(s.TableId);
        var answer = await offers.AnswerAsync(offer.OfferId, GameMechanics.Powers.PowerOfferChoice.Accept);
        Assert.IsTrue(answer.Answered, answer.Message);
        StringAssert.Contains(answer.Message, "Brigand accepts Guard's Ward");
        var after = await s.Watcher.PeekAsync(s.TableId, first.Cursor);

        Assert.IsFalse(after.Needs.Any(n => n.Kind == "PowerOffer"), Describe(after));
    }

    [TestMethod]
    public async Task PowerOffer_OnAPlayersCharacter_TheAgentCantAnswerAndIsntWoken()
    {
        var s = await SetupAsync(inCombat: false);
        var tracker = Services!.GetRequiredService<GameMechanics.Powers.PowerOfferTracker>();
        var offers = Services!.GetRequiredService<GameMechanics.Powers.PowerOfferService>();
        var offer = tracker.Add(OfferOn(s, s.Guard, npc: false));
        var peek = await s.Watcher.PeekAsync(s.TableId);
        Assert.IsFalse(peek.Needs.Any(n => n.Kind == "PowerOffer"), Describe(peek));

        SignInAsAgent(s.TableId);
        var answer = await offers.AnswerAsync(offer.OfferId, GameMechanics.Powers.PowerOfferChoice.Accept);

        Assert.IsFalse(answer.Answered, answer.Message);
        Assert.IsNotNull(tracker.Get(offer.OfferId), "still waiting");
    }

    // ---- A disposition change (design/NPC_DISPOSITION.md) ----

    [TestMethod]
    public async Task Wait_FirstCall_NoSideChangedNeed()
    {
        var s = await SetupAsync(inCombat: false);

        var first = await s.Watcher.WaitAsync(s.TableId, null, Short);

        Assert.IsFalse(first.Needs.Any(n => n.Kind == "SideChanged"), Describe(first));
        Assert.IsFalse(first.Needs.Any(), "nothing open: " + Describe(first));
    }

    [TestMethod]
    public async Task Wait_NpcTurnsFriendly_WakesWithTheSide_Once()
    {
        var s = await SetupAsync(inCombat: false);
        var first = await s.Watcher.PeekAsync(s.TableId);
        Assert.IsFalse(first.Needs.Any(n => n.Kind == "SideChanged"), Describe(first));
        var wait = await StartWaitingAsync(s, first.Cursor);

        // The GM turns the Brigand friendly in play; the notifier wakes the wait at once
        var dispositions = Services!.GetRequiredService<GameMechanics.GamePlay.NpcDispositionService>();
        await dispositions.SetAsync(s.TableId, s.Brigand, NpcDisposition.Friendly, null);
        var result = await wait;

        var need = result.Needs.Single(n => n.Kind == "SideChanged" && n.IsNew);
        CollectionAssert.AreEqual(new[] { s.Brigand }, need.NpcIds.ToArray());
        StringAssert.Contains(need.Message, "Brigand is now Friendly: on the party's side");
        // The change's log line ("Brigand is now Friendly", an Announcement in the GM's name) isn't the GM's
        // narration: it doesn't come again as an Announcement need
        Assert.IsFalse(result.Needs.Any(n => n.Kind == "Announcement"), Describe(result));

        // Reported once: the next wait with the new cursor doesn't see it again
        var again = await s.Watcher.WaitAsync(s.TableId, result.Cursor, Short);
        Assert.AreEqual("TimedOut", again.Status, Describe(again));
        Assert.IsFalse(again.Needs.Any(n => n.Kind == "SideChanged"), Describe(again));
    }

    [TestMethod]
    public async Task Wait_NpcTurnsAgain_WakesAgainForTheNewSide()
    {
        var s = await SetupAsync(inCombat: false);
        var dispositions = Services!.GetRequiredService<GameMechanics.GamePlay.NpcDispositionService>();
        await dispositions.SetAsync(s.TableId, s.Brigand, NpcDisposition.Friendly, null);
        var first = await s.Watcher.WaitAsync(s.TableId, null, Short);
        Assert.IsFalse(first.Needs.Any(n => n.Kind == "SideChanged"), "the first call's NPC has no side key yet: " + Describe(first));

        var wait = await StartWaitingAsync(s, first.Cursor);
        await dispositions.SetAsync(s.TableId, s.Brigand, NpcDisposition.Hostile, null);
        var result = await wait;

        var need = result.Needs.Single(n => n.Kind == "SideChanged" && n.IsNew);
        StringAssert.Contains(need.Message, "Brigand is now Hostile: against the party");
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

    // ---- The GM's announcements (design/NPC_AGENT_MCP.md stage 9) ----

    private IActivityLogService ActivityLog => Services!.GetRequiredService<IActivityLogService>();

    // The GM's narration, as GmTable.razor's SendAnnouncement publishes it
    private void Narrate(Guid tableId, string text) => ActivityLog.Publish(new ActivityLogMessage
    {
        TableId = tableId, Message = text, Source = "GM", Category = ActivityCategory.Announcement, IsGmNarration = true
    });

    [TestMethod]
    public async Task Wait_GmAnnouncementAfterTheCursor_WakesAndIsNew()
    {
        var s = await SetupAsync(inCombat: false);
        var first = await s.Watcher.PeekAsync(s.TableId);
        Assert.IsFalse(first.Needs.Any(n => n.Kind == "Announcement"), Describe(first));

        var wait = await StartWaitingAsync(s, first.Cursor);
        // The GM announces to the table, as GmTable.razor's SendAnnouncement publishes it
        Narrate(s.TableId, "The doors close behind you.");
        var result = await wait;

        var need = Only(result, "Announcement");
        CollectionAssert.AreEqual(Array.Empty<int>(), need.NpcIds.ToArray());
        StringAssert.Contains(need.Message, "The GM announces: \"The doors close behind you.\"");
    }

    [TestMethod]
    public async Task Wait_AnnouncementBeforeTheCursor_IsNotListed()
    {
        var s = await SetupAsync(inCombat: false);
        Narrate(s.TableId, "An old announcement.");

        // The first call has no logseq: key in its cursor yet, so none is news; its cursor then
        // carries the log's sequence, and the old announcement is not listed again
        var first = await s.Watcher.WaitAsync(s.TableId, null, Short);
        Assert.AreEqual("TimedOut", first.Status, Describe(first));
        Assert.IsFalse(first.Needs.Any(n => n.Kind == "Announcement"), Describe(first));

        var wait = await StartWaitingAsync(s, first.Cursor);
        Narrate(s.TableId, "A newer announcement.");
        var result = await wait;

        var need = Only(result, "Announcement");
        StringAssert.Contains(need.Message, "A newer announcement.");
        Assert.IsFalse(result.Needs.Any(n => n.Message.Contains("An old announcement")),
            "the announcement before the cursor is not listed");
    }

    [TestMethod]
    public async Task Wait_NonGmOrNonAnnouncementLines_DoesNotWake()
    {
        var s = await SetupAsync(inCombat: false);
        var wait = await StartWaitingAsync(s, null);

        // The table's other log lines don't churn the agent: not a GM announcement
        ActivityLog.Publish(s.TableId, "The GM clears their throat.", "GM");
        ActivityLog.Publish(s.TableId, "The round begins.", "System", ActivityCategory.Time);
        ActivityLog.Publish(s.TableId, "Brigand says: \"Hey.\"", "Brigand", ActivityCategory.Speech);
        ActivityLog.Publish(s.TableId, "An announcement from no one in particular.", "Brigand", ActivityCategory.Announcement);
        // An announcement the app writes in the GM's name (a disposition change, an NPC revealed) isn't narration
        ActivityLog.Publish(s.TableId, "Brigand appears!", "GM", ActivityCategory.Announcement);

        var result = await wait;

        Assert.AreEqual("TimedOut", result.Status, Describe(result));
    }

    // ---- A player character walking into an NPC's sight out of combat (design/NPC_AGENT_MCP.md stage 10) ----

    private ISceneDal SceneDal => Services!.GetRequiredService<ISceneDal>();
    private ITableDal TableDal => Services!.GetRequiredService<ITableDal>();

    /// <summary>Puts up a 20 × 20 scene (1.5 m squares) with these walls and tokens (positions in squares),
    /// as the table's active scene.</summary>
    private async Task<int> SceneAsync(Guid tableId, IEnumerable<MapWallDto> walls,
        params (int CharacterId, double X, double Y)[] tokens)
    {
        var scene = await SceneDal.AddSceneAsync(new SceneDto
        {
            TableId = tableId,
            Name = "Keep",
            Document = new MapDocumentDto
            {
                Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 20, MetersPerSquare = 1.5 },
                Walls = walls.ToList()
            }
        });
        foreach (var (id, x, y) in tokens)
            await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = id, Name = $"#{id}", X = x, Y = y });
        await TableDal.SetActiveSceneAsync(tableId, scene.Id);
        return scene.Id;
    }

    private static MapWallDto Wall(double ax, double ay, double bx, double by) =>
        new() { Id = Guid.NewGuid(), A = new() { X = ax, Y = ay }, B = new() { X = bx, Y = by } };

    private async Task<SceneTokenDto> TokenOfAsync(int sceneId, int characterId) =>
        (await SceneDal.GetTokensAsync(sceneId)).Single(t => t.CharacterId == characterId);

    [TestMethod]
    public async Task Wait_PcWalksIntoAnNpcsSight_OutOfCombat_WakesWithSighted()
    {
        var s = await SetupAsync(inCombat: false);
        // The Brigand north of a wall, the Guard south of it: out of the Brigand's sight to start with
        var sceneId = await SceneAsync(s.TableId, [Wall(0, 4, 20, 4)], (s.Brigand, 1.5, 1.5), (s.Guard, 1.5, 6.5));
        var first = await s.Watcher.PeekAsync(s.TableId);
        Assert.IsFalse(first.Needs.Any(n => n.Kind == "Sighted"), Describe(first));

        var wait = await StartWaitingAsync(s, first.Cursor);
        // The Guard walks round the wall into the Brigand's sight: a player's move publishes a map
        // update, which wakes the out-of-combat wait
        await SceneDal.MoveTokenAsync((await TokenOfAsync(sceneId, s.Guard)).Id, 5.5, 1.5);
        Services!.GetRequiredService<IMapUpdateService>().Publish(new MapUpdateMessage
        {
            TableId = s.TableId, Kind = MapUpdateKind.TokenMoved
        });
        var result = await wait;

        var need = Only(result, "Sighted");
        CollectionAssert.AreEqual(new[] { s.Brigand }, need.NpcIds.ToArray());
        StringAssert.Contains(need.Message, "Brigand sees Guard");
        StringAssert.Contains(need.Message, "5 m to the E");

        // The same sighting with the cursor isn't new: an event, listed only when it's new
        var again = await s.Watcher.PeekAsync(s.TableId, result.Cursor);
        Assert.AreEqual("TimedOut", again.Status, Describe(again));
        Assert.IsFalse(again.Needs.Any(n => n.Kind == "Sighted"), Describe(again));
    }

    [TestMethod]
    public async Task Wait_FirstCall_CurrentSightingsAreNew()
    {
        var s = await SetupAsync(inCombat: false);
        // The Guard stands in the Brigand's sight before the agent's first call: its starting picture
        await SceneAsync(s.TableId, [], (s.Brigand, 1.5, 1.5), (s.Guard, 5.5, 1.5));

        var first = await s.Watcher.PeekAsync(s.TableId);

        var need = Only(first, "Sighted");
        StringAssert.Contains(need.Message, "Brigand sees Guard");
    }

    [TestMethod]
    public async Task Wait_InCombat_NoSightedNeeds()
    {
        var s = await SetupAsync(inCombat: true);
        // Both tokens in plain sight: in combat the sight read is skipped, so nothing to report
        await SceneAsync(s.TableId, [], (s.Brigand, 1.5, 1.5), (s.Guard, 3.5, 1.5));

        var peek = await s.Watcher.PeekAsync(s.TableId);

        Assert.IsFalse(peek.Needs.Any(n => n.Kind == "Sighted"), Describe(peek));
    }
}
