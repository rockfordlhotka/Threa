using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameMechanics.Agents;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Threa.NpcAgent;

namespace GameMechanics.Test;

/// <summary>
/// The NPC table agent (Threa.NpcAgent) with a scripted model: its loop against a table played by
/// the test, and its requests to the providers against a stand-in HTTP handler. Nothing here calls a
/// real model.
/// </summary>
[TestClass]
public class NpcTableAgentTests
{
    private static readonly AgentPace Quick = new()
    {
        ProposalPatience = TimeSpan.FromMilliseconds(100),
        Settle = TimeSpan.FromMilliseconds(20),
        ModelRetry = TimeSpan.FromMilliseconds(100),
        TableRetry = TimeSpan.FromMilliseconds(20),
    };

    private const string PhaseP = """
        {"status":"Decide","cursor":"c1","inCombat":true,"round":1,"needs":[
          {"kind":"NpcPhase","message":"Phase P.","npcIds":[12,13],"phase":"P","isNew":true}]}
        """;

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task Run_PhaseWithTwoNpcs_DecidesBothInOneAnswer()
    {
        var table = new FakeTable();
        var model = new ScriptedModel(_ => Calls(
            ("attack", new { npcId = 12, targetId = 7 }), ("attack", new { npcId = 13, targetId = 7 }),
            ("end_turn", new { notes = "Both on Bram." })));
        await using var run = Start(table, model);

        table.Turn(PhaseP);
        await run.UntilAsync(() => table.CallsOf("attack").Count == 2 && model.Asked.Count == 1);

        // The situation carries the table and the NPCs' sheets, so no answer goes to reading them
        var situation = model.Asked[0].Last().Text;
        StringAssert.Contains(situation, "Phase P.");
        StringAssert.Contains(situation, "get_table_state result");
        StringAssert.Contains(situation, "NPC 12 now");
        StringAssert.Contains(situation, "NPC 13 now");
        CollectionAssert.DoesNotContain(model.Tools, AgentRunner.WaitTool);

        // The next turn is a new conversation that has the notes, and the wait went on from the cursor
        table.Turn("""{"status":"Decide","cursor":"c2","needs":[{"kind":"Attacked","message":"Bram attacks.","npcIds":[12],"interactionId":"i-1","isNew":true}]}""");
        await run.UntilAsync(() => model.Asked.Count == 2);
        Assert.HasCount(2, model.Asked[1]);
        StringAssert.Contains(model.Asked[1].Last().Text, "Both on Bram.");
        StringAssert.Contains(model.Asked[1].Last().Text, "InteractionId: i-1");
        Assert.AreEqual("c1", table.CallsOf(AgentRunner.WaitTool)[1]["cursor"]);
    }

    [TestMethod]
    public async Task Run_NewsWithNothingToDecide_WaitsForTheNextDecision()
    {
        var table = new FakeTable();
        var model = new ScriptedModel(_ => Calls(("end_turn", new { })));
        await using var run = Start(table, model);

        table.Turn("""{"status":"Decide","cursor":"c1","needs":[{"kind":"AttackResolved","message":"The guard hits Bram.","npcIds":[12],"isNew":true,"exchange":{"isHit":true}}]}""");
        await run.UntilAsync(() => table.CallsOf(AgentRunner.WaitTool).Count == 2);
        await Task.Delay(200, TestContext.CancellationToken);
        Assert.IsEmpty(model.Asked);

        table.Turn(PhaseP);
        await run.UntilAsync(() => model.Asked.Count == 1);
        StringAssert.Contains(model.Asked[0].Last().Text, "The guard hits Bram.");
        StringAssert.Contains(model.Asked[0].Last().Text, "\"isHit\":true");
    }

    [TestMethod]
    public async Task Run_ProposalWaitingForTheGm_HoldsNothingUpAndItsRejectionIsDecidedOn()
    {
        var gm = new TaskCompletionSource<ToolResult>();
        var table = new FakeTable { ["attack"] = _ => gm.Task };
        var model = new ScriptedModel(_ => Calls(("attack", new { npcId = 12, targetId = 7 }), ("end_turn", new { })));
        await using var run = Start(table, model);

        table.Turn(PhaseP);
        await run.UntilAsync(() => run.Log.Any(l => l.Contains("tokens in")));
        table.Turn("""{"status":"Decide","cursor":"c2","needs":[{"kind":"Attacked","message":"Bram attacks.","npcIds":[13],"interactionId":"i-1","isNew":true}]}""");
        model.Next = _ => Calls(("defend", new { interactionId = "i-1", defense = "Dodge" }), ("end_turn", new { }));
        await run.UntilAsync(() => table.CallsOf("defend").Count == 1);
        StringAssert.Contains(model.Asked[1].Last().Text, "Your proposals the GM hasn't answered");

        model.Next = _ => Calls(("end_turn", new { }));
        gm.SetResult(new ToolResult(false, """{"outcome":"Rejected","message":"Not yet."}"""));
        await run.UntilAsync(() => model.Asked.Count == 3);
        StringAssert.Contains(model.Asked[2].Last().Text, "Not yet.");
        Assert.HasCount(1, table.CallsOf("attack"));
    }

    [TestMethod]
    public async Task Run_CallRefused_IsShownToTheModelBeforeTheTurnEnds()
    {
        var table = new FakeTable { ["attack"] = _ => Task.FromResult(new ToolResult(true, "Out of reach.")) };
        var model = new ScriptedModel(_ => Calls(("attack", new { npcId = 12, targetId = 7 }), ("end_turn", new { })));
        await using var run = Start(table, model);

        model.Then(messages =>
        {
            var results = messages.Last().Contents.OfType<FunctionResultContent>().ToList();
            Assert.HasCount(2, results); // every call has its result, end_turn too
            StringAssert.Contains(results[0].Result!.ToString(), "Out of reach.");
            return Calls(("move", new { npcId = 12, toward = 7 }), ("end_turn", new { }));
        });
        table.Turn(PhaseP);
        await run.UntilAsync(() => table.CallsOf("move").Count == 1);
    }

    [TestMethod]
    public async Task Run_SeveralCallsForOneNpc_RunInOrder()
    {
        var order = new List<string>();
        var table = new FakeTable
        {
            ["move"] = async _ =>
            {
                await Task.Delay(50);
                order.Add("moved");
                return new ToolResult(false, """{"outcome":"Done"}""");
            },
            ["attack"] = _ =>
            {
                order.Add("attacked");
                return Task.FromResult(new ToolResult(false, """{"outcome":"Done"}"""));
            },
        };
        var model = new ScriptedModel(_ => Calls(("move", new { npcId = 12, toward = 7 }), ("attack", new { npcId = 12, targetId = 7 }), ("end_turn", new { })));
        await using var run = Start(table, model);

        table.Turn(PhaseP);
        await run.UntilAsync(() => order.Count == 2);
        CollectionAssert.AreEqual(new[] { "moved", "attacked" }, order);
    }

    [TestMethod]
    public async Task Run_AnswerCutOff_RunsNoneOfItsCalls()
    {
        var table = new FakeTable();
        var model = new ScriptedModel(_ =>
        {
            var cut = Calls(("attack", new { npcId = 12, targetId = 7 }));
            cut.FinishReason = ChatFinishReason.Length;
            return cut;
        });
        await using var run = Start(table, model);

        model.Then(_ => Calls(("say", new { npcId = 12, text = "Halt!" }), ("end_turn", new { })));
        table.Turn(PhaseP);
        await run.UntilAsync(() => table.CallsOf("say").Count == 1);
        Assert.IsEmpty(table.CallsOf("attack"));
    }

    [TestMethod]
    public async Task Run_ModelFails_IsAskedAgainWithNothingLostAndCanBeReplaced()
    {
        var table = new FakeTable();
        var broken = new ScriptedModel(_ => throw new HttpRequestException("502 (Bad Gateway)"));
        await using var run = Start(table, broken);

        run.Runner.Instruct("Take Bram alive.");
        table.Turn(PhaseP);
        await run.UntilAsync(() => broken.Asked.Count >= 2);
        Assert.IsTrue(run.Log.Any(l => l.Contains("502")));

        var other = new ScriptedModel(_ => Calls(("end_turn", new { })));
        run.Runner.Models = [Named("other", other)];
        await run.UntilAsync(() => other.Asked.Count == 1);
        StringAssert.Contains(other.Asked[0].Last().Text, "Take Bram alive.");
        StringAssert.Contains(other.Asked[0].Last().Text, "Phase P.");

        // The instruction stays known in later turns
        table.Turn("""{"status":"Decide","cursor":"c2","needs":[{"kind":"BuyBackCall","message":"Buy-backs?","npcIds":[12],"isNew":true}]}""");
        await run.UntilAsync(() => other.Asked.Count == 2);
        StringAssert.Contains(other.Asked[1].Last().Text, "Take Bram alive.");
    }

    [TestMethod]
    public async Task Run_ConnectionLost_StartsTheWaitOverAndKeepsWhatHappened()
    {
        var table = new FakeTable();
        var model = new ScriptedModel(_ => Calls(("end_turn", new { })));
        await using var run = Start(table, model);

        table.Turn(PhaseP);
        await run.UntilAsync(() => table.CallsOf(AgentRunner.WaitTool).Count == 2);
        await run.UntilAsync(() => run.Log.Any(l => l.Contains("tokens in")));
        model.Next = _ => throw new HttpRequestException("502 (Bad Gateway)");
        table.Turn("""{"status":"Decide","cursor":"c2","needs":[{"kind":"Announcement","message":"The gates burst open.","isNew":true}]}""");
        await run.UntilAsync(() => model.Asked.Count >= 2);
        table.Fail(new TableUnavailableException("Threa can't be reached."));
        await run.UntilAsync(() => table.CallsOf(AgentRunner.WaitTool).Count == 4);
        Assert.IsFalse(table.CallsOf(AgentRunner.WaitTool)[3].ContainsKey("cursor"));

        string? told = null;
        model.Next = messages =>
        {
            told = messages.Last().Text;
            return Calls(("end_turn", new { }));
        };
        await run.UntilAsync(() => told != null);
        StringAssert.Contains(told, "The gates burst open.");
        StringAssert.Contains(told, "The connection to Threa was lost");
    }

    [TestMethod]
    public async Task Run_WaitFailsOnce_KeepsItsCursor()
    {
        var table = new FakeTable();
        await using var run = Start(table, new ScriptedModel(_ => Calls(("end_turn", new { }))));

        table.Turn(PhaseP);
        table.Refuse("The database is busy.");
        table.Refuse("The database is busy.");
        await run.UntilAsync(() => table.CallsOf(AgentRunner.WaitTool).Count == 4);
        Assert.AreEqual("c1", table.CallsOf(AgentRunner.WaitTool)[2]["cursor"]);
        Assert.IsFalse(table.CallsOf(AgentRunner.WaitTool)[3].ContainsKey("cursor"));
    }

    [TestMethod]
    public async Task Run_DecisionBreaksOff_TheNextKnowsWhatWasDone()
    {
        var table = new FakeTable();
        var model = new ScriptedModel(_ => Calls(("move", new { npcId = 12, toward = 7 })));
        await using var run = Start(table, model);

        model.Then(_ => throw new HttpRequestException("502 (Bad Gateway)"));
        model.Then(_ => Calls(("end_turn", new { })));
        table.Turn(PhaseP);
        await run.UntilAsync(() => model.Asked.Count == 3);
        StringAssert.Contains(model.Asked[2].Last().Text, "don't do it twice");
        StringAssert.Contains(model.Asked[2].Last().Text, """move {"npcId":12,"toward":7}""");
    }

    [TestMethod]
    public async Task Run_QuickRejection_IsShownToTheModelBeforeTheTurnEnds()
    {
        var table = new FakeTable { ["attack"] = _ => Task.FromResult(new ToolResult(false, """{"outcome":"Rejected"}""")) };
        var model = new ScriptedModel(_ => Calls(("attack", new { npcId = 12, targetId = 7 }), ("end_turn", new { })));
        await using var run = Start(table, model);

        model.Then(_ => Calls(("say", new { npcId = 12, text = "Halt!" }), ("end_turn", new { })));
        table.Turn(PhaseP);
        await run.UntilAsync(() => table.CallsOf("say").Count == 1);
    }

    [TestMethod]
    public async Task Run_AnswerInWordsOnly_IsAskedForCalls()
    {
        var table = new FakeTable();
        var model = new ScriptedModel(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "The guard attacks Bram.")));
        await using var run = Start(table, model);

        model.Then(_ => Calls(("attack", new { npcId = 12, targetId = 7 }), ("end_turn", new { })));
        table.Turn(PhaseP);
        await run.UntilAsync(() => table.CallsOf("attack").Count == 1);
        Assert.HasCount(4, model.Asked[1]);
    }

    [TestMethod]
    public async Task Run_ModelKeepsRefusing_LetsItGoAndPlaysOn()
    {
        var table = new FakeTable();
        var model = new ScriptedModel(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "")) { FinishReason = ChatFinishReason.ContentFilter });
        await using var run = Start(table, model);

        table.Turn(PhaseP);
        await run.UntilAsync(() => run.Log.Any(l => l.Contains("Giving up")));
        Assert.HasCount(3, model.Asked);
        model.Next = _ => Calls(("end_turn", new { }));
        table.Turn("""{"status":"Decide","cursor":"c2","needs":[{"kind":"BuyBackCall","message":"Buy-backs?","npcIds":[12],"isNew":true}]}""");
        await run.UntilAsync(() => model.Asked.Count == 4);
        Assert.IsFalse(model.Asked[3].Last().Text.Contains("Phase P."));
    }

    [TestMethod]
    public async Task Run_InstructionFromTheGmPage_IsGivenToTheModelOnceAndReportedDone()
    {
        var table = new FakeTable { [StatusReporter.ReportTool] = _ => Task.FromResult(new ToolResult(false, "{}")) };
        var model = new ScriptedModel(_ => Calls(("end_turn", new { message = "They retreat.", doneInstructions = new[] { 1 } })));
        await using var run = Start(table, model);
        await run.UntilAsync(() => table.CallsOf(StatusReporter.ReportTool).Count > 0);
        Assert.AreEqual(run.Runner.Models[0].Name, table.CallsOf(StatusReporter.ReportTool)[0]["model"]);

        table.Turn("""{"status":"Decide","cursor":"c1","needs":[{"kind":"Instruction","message":"Retreat!","instructionId":"p-1","isNew":true}]}""");
        await run.UntilAsync(() => table.CallsOf(StatusReporter.ReportTool).Any(c => ((List<string>)c["doneInstructions"]!).Contains("p-1")));
        StringAssert.Contains(model.Asked[0].Last().Text, "1: Retreat!");
        await run.UntilAsync(() => Equals(table.CallsOf(StatusReporter.ReportTool)[^1]["message"], "They retreat."));
        CollectionAssert.DoesNotContain(model.Tools, StatusReporter.ReportTool);

        // Listed again, as after a lost connection
        table.Turn("""{"status":"Decide","cursor":"c2","needs":[{"kind":"Instruction","message":"Retreat!","instructionId":"p-1","isNew":true}]}""");
        await run.UntilAsync(() => table.CallsOf(AgentRunner.WaitTool).Count == 3);
        await Task.Delay(200, TestContext.CancellationToken);
        Assert.HasCount(1, model.Asked);
    }

    [TestMethod]
    public async Task Run_InstructionRemovedFromTheGmPage_IsTakenBackThenForgotten()
    {
        var table = new FakeTable();
        var model = new ScriptedModel(_ => Calls(("end_turn", new { })));
        await using var run = Start(table, model);

        table.Turn("""{"status":"Decide","cursor":"c1","needs":[{"kind":"Instruction","message":"Attack on sight!","instructionId":"p-1","isNew":true}]}""");
        await run.UntilAsync(() => model.Asked.Count == 1);
        table.Turn("""{"status":"Decide","cursor":"c2","needs":[{"kind":"Announcement","message":"Rain.","isNew":true},{"kind":"Instruction","message":"Attack on sight!","instructionId":"p-1"}]}""");
        await run.UntilAsync(() => model.Asked.Count == 2);
        table.Turn("""{"status":"Decide","cursor":"c3","needs":[{"kind":"Announcement","message":"Sun.","isNew":true}]}""");
        await run.UntilAsync(() => model.Asked.Count == 3);

        StringAssert.Contains(model.Asked[1].Last().Text, "Attack on sight!");
        StringAssert.Matches(model.Asked[2].Last().Text, new("No longer in force.*\\s+- 1: Attack on sight!"));

        table.Turn("""{"status":"Decide","cursor":"c4","needs":[{"kind":"Announcement","message":"Snow.","isNew":true}]}""");
        await run.UntilAsync(() => model.Asked.Count == 4);
        Assert.IsFalse(model.Asked[3].Last().Text.Contains("Attack on sight!"));
    }

    [TestMethod]
    public async Task Run_NoModelAnswersForAWhile_TellsTheGmPageAndWhenItIsOver()
    {
        var table = new FakeTable { [StatusReporter.ReportTool] = _ => Task.FromResult(new ToolResult(false, "{}")) };
        var model = new ScriptedModel(Down) { IsUp = false };
        await using var run = Start(table, model);
        string Doing() => table.CallsOf(StatusReporter.ReportTool)[^1]["doing"]!.ToString()!;

        table.Turn("""{"status":"Decide","cursor":"c1","needs":[{"kind":"Attacked","message":"Bram attacks.","npcIds":[12],"interactionId":"i-1","isNew":true}]}""");
        await run.UntilAsync(() => table.CallsOf("defend").Count == 1 && Doing().Contains("play safe"));

        model.IsUp = true;
        await run.UntilAsync(() => Doing().StartsWith("Waiting"));
    }

    [TestMethod]
    public async Task Run_ReportNotTaken_IsRepeated()
    {
        var tries = 0;
        var table = new FakeTable
        {
            [StatusReporter.ReportTool] = _ => ++tries switch
            {
                1 => throw new TableUnavailableException("Gone."),
                var n => Task.FromResult(new ToolResult(n == 2, "{}")),
            },
        };
        await using var run = Start(table, new ScriptedModel(_ => Calls(("end_turn", new { }))));

        await run.UntilAsync(() => tries >= 3);
    }

    private const string PlansState = """{"npcs":[{"id":12,"plan":"Hold the gate"},{"id":13,"plan":"Hold the gate"},{"id":14}]}""";

    private static FakeTable TableWithPlans(Func<IDictionary<string, object?>, string> follow) => new()
    {
        ["get_table_state"] = _ => Task.FromResult(new ToolResult(false, PlansState)),
        [PlanPlay.FollowTool] = arguments => Task.FromResult(new ToolResult(false, follow(arguments))),
    };

    [TestMethod]
    public async Task Run_NpcsWithAPlan_FollowItWithoutTheModel()
    {
        var table = TableWithPlans(_ => """{"outcome":"Done","message":"Attacks Bram."}""");
        var model = new ScriptedModel(_ => Calls(("end_turn", new { })));
        await using var run = Start(table, model);

        table.Turn(PhaseP);
        await run.UntilAsync(() => table.CallsOf(PlanPlay.FollowTool).Count == 2);
        table.Turn("""{"status":"Decide","cursor":"c2","needs":[{"kind":"Attacked","message":"Bram attacks.","npcIds":[12],"interactionId":"i-1","isNew":true}]}""");
        await run.UntilAsync(() => table.CallsOf(PlanPlay.FollowTool).Count == 3);
        table.Turn("""{"status":"Decide","cursor":"c3","needs":[{"kind":"BuyForwardCall","message":"Who acts?","npcIds":[12,13],"phase":"P+1","isNew":true}]}""");
        await run.UntilAsync(() => table.CallsOf(AgentRunner.WaitTool).Count == 4);
        await Task.Delay(200, TestContext.CancellationToken);
        Assert.IsEmpty(model.Asked);
        Assert.AreEqual("i-1", table.CallsOf(PlanPlay.FollowTool)[2]["interactionId"]);

        // The model hears of it when there is something for it to decide
        table.Turn("""{"status":"Decide","cursor":"c4","needs":[{"kind":"Announcement","message":"Rain.","isNew":true}]}""");
        await run.UntilAsync(() => model.Asked.Count == 1);
        StringAssert.Contains(model.Asked[0].Last().Text, "By its plan, NPC 12: Attacks Bram.");
        CollectionAssert.DoesNotContain(model.Tools, PlanPlay.FollowTool);
    }

    [TestMethod]
    public async Task Run_PlanLeavesTheTurnToTheAgent_AsksTheModelForThatNpcOnly()
    {
        var table = TableWithPlans(arguments => Equals(arguments["npcId"], 12)
            ? """{"outcome":"Done","message":"Holds."}"""
            : """{"outcome":"AskAgent","message":"No rule fits."}""");
        var model = new ScriptedModel(Down);
        await using var run = Start(table, model);

        table.Turn(PhaseP);
        await run.UntilAsync(() => model.Asked.Count >= 2);

        var situation = model.Asked[0].Last().Text;
        StringAssert.Contains(situation, "No rule fits.");
        StringAssert.Contains(situation, "NpcIds: 13.");
        Assert.IsFalse(situation.Contains("NPC 12 now"));
        // A model that has to be asked again doesn't have the plans followed again
        Assert.HasCount(2, table.CallsOf(PlanPlay.FollowTool));
    }

    [TestMethod]
    public async Task Run_NewInstruction_ComesBeforeThePlansOfThoseItLeavesAlone()
    {
        var table = TableWithPlans(_ => """{"outcome":"AskAgent","message":"No rule fits."}""");
        var followedWhenAsked = -1;
        var model = new ScriptedModel(_ =>
        {
            if (followedWhenAsked < 0)
                followedWhenAsked = table.CallsOf(PlanPlay.FollowTool).Count;
            return Calls(("say", new { npcId = 13, text = "Aye!" }), ("move", new { npcId = 12, toward = 7 }), ("end_turn", new { }));
        });
        await using var run = Start(table, model);

        run.Runner.Instruct("Guard 12, come here.");
        table.Turn(PhaseP);
        await run.UntilAsync(() => model.Asked.Count == 2);

        Assert.AreEqual(0, followedWhenAsked);
        // 12 has done what the GM asked; saying something isn't 13's turn
        Assert.AreEqual(13, table.CallsOf(PlanPlay.FollowTool).Single()["npcId"]);
        StringAssert.Contains(model.Asked[1].Last().Text, "NpcIds: 13.");
    }

    [TestMethod]
    public async Task Run_NewInstructionAndNoModel_PlansGoOn()
    {
        var table = TableWithPlans(_ => """{"outcome":"Done","message":"Attacks Bram."}""");
        await using var run = Start(table, new ScriptedModel(Down) { IsUp = false });

        run.Runner.Instruct("Fall back.");
        table.Turn(PhaseP);
        await run.UntilAsync(() => table.CallsOf(PlanPlay.FollowTool).Count == 2);
    }

    [TestMethod]
    public async Task Run_AttackedWhileOthersFollowTheirPlan_IsAnsweredByThePlanToo()
    {
        var acting = new TaskCompletionSource<ToolResult>();
        var table = new FakeTable
        {
            ["get_table_state"] = _ => Task.FromResult(new ToolResult(false, PlansState)),
            [PlanPlay.FollowTool] = arguments => arguments.ContainsKey("interactionId") || !Equals(arguments["npcId"], 13)
                ? Task.FromResult(new ToolResult(false, """{"outcome":"Done","message":"Dodges."}"""))
                : acting.Task,
        };
        var model = new ScriptedModel(_ => Calls(("end_turn", new { })));
        await using var run = Start(table, model);

        table.Turn(PhaseP);
        await run.UntilAsync(() => table.CallsOf(PlanPlay.FollowTool).Count == 2);
        table.Turn("""{"status":"Decide","cursor":"c2","needs":[{"kind":"Attacked","message":"Bram attacks.","npcIds":[12],"interactionId":"i-1","isNew":true}]}""");
        await run.UntilAsync(() => table.CallsOf(AgentRunner.WaitTool).Count == 3);
        acting.SetResult(new ToolResult(false, """{"outcome":"AskAgent","message":"No rule fits."}"""));

        await run.UntilAsync(() => table.CallsOf(PlanPlay.FollowTool).Count == 3);
        Assert.AreEqual("i-1", table.CallsOf(PlanPlay.FollowTool)[2]["interactionId"]);
        Assert.IsFalse(model.Asked.Any(a => a.Last().Text.Contains("InteractionId: i-1")));
    }

    private const string Fight = """
        {"status":"Decide","cursor":"c1","needs":[
          {"kind":"Attacked","message":"Bram attacks the guard.","npcIds":[12],"interactionId":"i1","isNew":true},
          {"kind":"BuyBackCall","message":"Buy-backs?","npcIds":[12,13],"isNew":true},
          {"kind":"RollCall","message":"Roll Awareness.","npcIds":[13],"callId":"r1","isNew":true},
          {"kind":"NpcPhase","message":"Phase P.","npcIds":[12],"phase":"P","isNew":true}]}
        """;

    private static ChatResponse Down(IReadOnlyList<ChatMessage> _) => throw new HttpRequestException("502 (Bad Gateway)");

    [TestMethod]
    public async Task Run_FirstModelDown_AsksItsFallbackUntilItIsBack()
    {
        var table = new FakeTable();
        var local = new ScriptedModel(Down) { IsUp = false };
        var azure = new ScriptedModel(_ => Calls(("end_turn", new { })));
        await using var run = Start(table, Named("local", local), Named("azure", azure));

        table.Turn(PhaseP);
        await run.UntilAsync(() => azure.Asked.Count == 1);
        table.Turn("""{"status":"Decide","cursor":"c2","needs":[{"kind":"Announcement","message":"Rain.","isNew":true}]}""");
        await run.UntilAsync(() => azure.Asked.Count == 2);
        Assert.HasCount(1, local.Asked); // left alone while it is down

        local.Next = _ => Calls(("end_turn", new { }));
        local.IsUp = true;
        await run.UntilAsync(() => run.Log.Contains("local is back."));
        table.Turn("""{"status":"Decide","cursor":"c3","needs":[{"kind":"Announcement","message":"Sun.","isNew":true}]}""");
        await run.UntilAsync(() => local.Asked.Count == 2);
        Assert.HasCount(2, azure.Asked);
    }

    [TestMethod]
    public async Task Run_FirstModelRefuses_AsksItsFallbackAndKeepsTheFirst()
    {
        var table = new FakeTable();
        var local = new ScriptedModel(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "")) { FinishReason = ChatFinishReason.ContentFilter });
        var azure = new ScriptedModel(_ => Calls(("end_turn", new { })));
        await using var run = Start(table, Named("local", local), Named("azure", azure));

        table.Turn(PhaseP);
        await run.UntilAsync(() => azure.Asked.Count == 1);
        table.Turn("""{"status":"Decide","cursor":"c2","needs":[{"kind":"Announcement","message":"Rain.","isNew":true}]}""");
        await run.UntilAsync(() => local.Asked.Count == 2);
    }

    [TestMethod]
    public async Task Run_NoModelAnswers_PlaysSafeAndLeavesTheRestToTheModel()
    {
        var table = new FakeTable();
        var model = new ScriptedModel(Down) { IsUp = false };
        await using var run = Start(table, model);

        table.Turn(Fight);
        await run.UntilAsync(() => table.CallsOf("answer_roll_call").Count == 1);
        Assert.AreEqual("i1", table.CallsOf("defend").Single()["interactionId"]);
        Assert.AreEqual("Passive", table.CallsOf("defend").Single()["defense"]);
        CollectionAssert.AreEquivalent(new object[] { 12, 13 }, table.CallsOf("buy_back_time").Select(c => c["npcId"]).ToArray());
        Assert.IsTrue(table.CallsOf("buy_back_time").All(c => (int)c["phases"]! == 0));
        Assert.AreEqual("r1", table.CallsOf("answer_roll_call").Single()["callId"]);
        Assert.IsEmpty(table.CallsOf("attack"));

        model.Next = _ => Calls(("end_turn", new { }));
        model.IsUp = true;
        await run.UntilAsync(() => model.Asked.Count == 2);
        var told = model.Asked[1].Last().Text;
        StringAssert.Contains(told, "Phase P.");
        StringAssert.Contains(told, "as you couldn't be asked");
        Assert.DoesNotContain("Bram attacks the guard.", told);
        Assert.HasCount(1, table.CallsOf("defend"));
    }

    [TestMethod]
    public async Task Run_ModelBreaksOffAfterABuyBack_SafePlayLeavesThatBuyBack()
    {
        var table = new FakeTable();
        var model = new ScriptedModel(_ => Calls(("buy_back_time", new { npcId = 12, phases = 1 }))) { IsUp = false };
        model.Then(Down);
        model.Next = _ => Calls(("buy_back_time", new { npcId = 12, phases = 1 }));
        await using var run = Start(table, model);

        table.Turn(Fight);
        await run.UntilAsync(() => table.CallsOf("answer_roll_call").Count == 1);
        Assert.AreEqual("1", table.CallsOf("buy_back_time").Single(c => c["npcId"]!.ToString() == "12")["phases"]!.ToString());
        Assert.AreEqual(0, table.CallsOf("buy_back_time").Single(c => c["npcId"]!.ToString() == "13")["phases"]);

        // The next round's call is a new one
        table.Turn("""{"status":"Decide","cursor":"c2","needs":[{"kind":"BuyBackCall","message":"Buy-backs?","npcIds":[12],"isNew":true}]}""");
        await run.UntilAsync(() => table.CallsOf("buy_back_time").Count == 3);
    }

    [TestMethod]
    public async Task Run_ModelAnsweredAnotherCallForTheNpc_SafePlayStillRolls()
    {
        var table = new FakeTable();
        var model = new ScriptedModel(_ => Calls(("answer_roll_call", new { callId = "r2", npcId = 13 }))) { IsUp = false };
        model.Then(Down);
        await using var run = Start(table, model);

        table.Turn("""
            {"status":"Decide","cursor":"c1","needs":[
              {"kind":"RollCall","message":"Awareness.","npcIds":[13],"callId":"r1","isNew":true},
              {"kind":"RollCall","message":"Dodge.","npcIds":[13],"callId":"r2","isNew":true}]}
            """);
        await run.UntilAsync(() => table.CallsOf("answer_roll_call").Count == 2);
        CollectionAssert.AreEqual(new[] { "r2", "r1" }, table.CallsOf("answer_roll_call").Select(c => c["callId"]!.ToString()).ToArray());
    }

    [TestMethod]
    public async Task Run_WaitingDefenseRejectedWhileNoModelAnswers_DefendsPassively()
    {
        var gm = new TaskCompletionSource<ToolResult>();
        var table = new FakeTable { ["defend"] = a => a["defense"]!.ToString() == "Dodge" ? gm.Task : Task.FromResult(new ToolResult(false, """{"outcome":"Done"}""")) };
        var model = new ScriptedModel(_ => Calls(("defend", new { interactionId = "i1", defense = "Dodge" }))) { IsUp = false };
        model.Then(Down);
        model.Next = _ => Calls(("defend", new { interactionId = "i1", defense = "Dodge" }));
        await using var run = Start(table, model);

        table.Turn("""{"status":"Decide","cursor":"c1","needs":[{"kind":"Attacked","message":"Bram attacks.","npcIds":[12],"interactionId":"i1","isNew":true}]}""");
        await run.UntilAsync(() => run.Log.Any(l => l.Contains("play safe")));
        Assert.HasCount(1, table.CallsOf("defend"));
        gm.SetResult(new ToolResult(false, """{"outcome":"Rejected"}"""));
        await run.UntilAsync(() => table.CallsOf("defend").Count == 2);
        Assert.AreEqual("Passive", table.CallsOf("defend")[1]["defense"]);
    }

    [TestMethod]
    public async Task Run_NextRoundAfterAnOutage_LastRoundsActionsAreForgotten()
    {
        var table = new FakeTable();
        var model = new ScriptedModel(_ => Calls(("attack", new { npcId = 12, targetId = 7 }))) { IsUp = false };
        model.Then(Down);
        await using var run = Start(table, model);

        table.Turn(PhaseP);
        await run.UntilAsync(() => run.Log.Any(l => l.Contains("play safe")));
        table.Turn(PhaseP.Replace("c1", "c2").Replace("Phase P", "Round 2, phase P"));
        await run.UntilAsync(() => run.Log.Any(l => l.Contains("Round 2")));
        model.Next = _ => Calls(("end_turn", new { }));
        model.IsUp = true;
        await run.UntilAsync(() => model.Asked.Count == 3);
        StringAssert.Contains(model.Asked[2].Last().Text, "Round 2");
        Assert.DoesNotContain("don't do it twice", model.Asked[2].Last().Text);
    }

    [TestMethod]
    public async Task Run_ModelFailsSlowly_ItsFallbackKnowsWhatCameMeanwhile()
    {
        var table = new FakeTable();
        AgentRun? run = null;
        var local = new ScriptedModel(_ =>
        {
            table.Turn("""{"status":"Decide","cursor":"c2","needs":[{"kind":"Announcement","message":"Rain.","isNew":true}]}""");
            SpinWait.SpinUntil(() => run!.Log.Any(l => l.Contains("Rain.")), TimeSpan.FromSeconds(5));
            throw new HttpRequestException("502 (Bad Gateway)");
        }) { IsUp = false };
        var azure = new ScriptedModel(_ => Calls(("end_turn", new { })));
        await using var started = run = Start(table, Named("local", local), Named("azure", azure));

        table.Turn(PhaseP);
        await run.UntilAsync(() => azure.Asked.Count == 1);
        StringAssert.Contains(azure.Asked[0].Last().Text, "Rain.");
    }

    [TestMethod]
    public async Task Run_PhaseOverBeforeAModelIsBack_IsNotDecidedOn()
    {
        var table = new FakeTable();
        var model = new ScriptedModel(Down) { IsUp = false };
        await using var run = Start(table, model);

        table.Turn(PhaseP);
        await run.UntilAsync(() => run.Log.Any(l => l.Contains("play safe")));
        table.Turn("""{"status":"Decide","cursor":"c2","needs":[{"kind":"Announcement","message":"Rain.","isNew":true}]}""");
        await run.UntilAsync(() => run.Log.Any(l => l.Contains("Rain.")));
        model.Next = _ => Calls(("end_turn", new { }));
        model.IsUp = true;
        await run.UntilAsync(() => model.Asked.Count == 2);
        StringAssert.Contains(model.Asked[1].Last().Text, "Rain.");
        Assert.DoesNotContain("Phase P.", model.Asked[1].Last().Text);
    }

    [TestMethod]
    public async Task Run_SpendingLimitReached_AsksOnlyFreeModelsUntilItIsRaised()
    {
        var table = new FakeTable();
        var paid = new ScriptedModel(_ =>
        {
            var answer = Calls(("end_turn", new { }));
            answer.Usage = new UsageDetails { InputTokenCount = 1_000_000, CachedInputTokenCount = 500_000, OutputTokenCount = 100_000 };
            return answer;
        });
        await using var run = new AgentRun(table, [Named("paid", paid, new ModelPrices(2, 0.2m, 2.5m, 10))], Quick, new SpendMeter(2));

        table.Turn(PhaseP);
        await run.UntilAsync(() => run.Runner.Spent == 2.1m); // 1.00 + 0.10 + 1.00
        table.Turn(Fight.Replace("c1", "c2"));
        await run.UntilAsync(() => table.CallsOf("defend").Count == 1);
        Assert.HasCount(1, paid.Asked);
        Assert.IsTrue(run.Log.Any(l => l.Contains("The spending limit of $2.00 is reached")));

        run.Runner.SpendLimit = 10;
        await run.UntilAsync(() => paid.Asked.Count == 2);
        StringAssert.Contains(paid.Asked[1].Last().Text, "Phase P.");
    }

    [TestMethod]
    public void CreateLine_FallbacksInACircleOrUnusable_StopsThere()
    {
        ModelSettings Local(string fallback, string endpoint = "https://m.test/v1") =>
            new() { Provider = "OpenAICompatible", Endpoint = endpoint, ModelId = "m", Fallback = fallback };
        var settings = new AgentSettings { Models = { ["a"] = Local("B"), ["b"] = Local("a"), ["c"] = Local("d"), ["d"] = Local("", endpoint: "") } };
        List<string> warnings = [];

        CollectionAssert.AreEqual(new[] { "a", "b" }, ChatModels.CreateLine(settings, "a", warnings.Add).Select(m => m.Name).ToArray());
        Assert.IsEmpty(warnings);
        CollectionAssert.AreEqual(new[] { "c" }, ChatModels.CreateLine(settings, "c", warnings.Add).Select(m => m.Name).ToArray());
        StringAssert.Contains(warnings.Single(), "Models:d:Endpoint");
    }

    [TestMethod]
    public async Task CostOf_AnthropicAnswerWithCache_PricesEachPart()
    {
        var http = new StubHttp("""
            {"id":"m1","type":"message","role":"assistant","model":"m","stop_reason":"end_turn","stop_sequence":null,"content":[{"type":"text","text":"OK"}],
             "usage":{"input_tokens":1000000,"output_tokens":1000000,"cache_creation_input_tokens":1000000,"cache_read_input_tokens":1000000}}
            """);
        var settings = new AgentSettings
        {
            Models =
            {
                ["claude"] = new ModelSettings
                {
                    Provider = "Anthropic", ModelId = "m", ApiKey = "k",
                    UsdPerMillionTokens = new PriceSettings { Input = 2, CachedInput = 0.1m, CacheWrite = 2.5m, Output = 10 },
                },
            },
        };
        var model = ChatModels.Create(settings, "claude", new HttpClient(http));
        var answer = await model.Client.GetResponseAsync("Hello");
        Assert.AreEqual(14.6m, model.Prices!.CostOf(answer.Usage!));
    }

    [TestMethod]
    public void RunLog_Lines_GoToItsFile()
    {
        var folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            string path;
            using (var log = new RunLog(folder))
            {
                log.Write("At the table.");
                log.WriteTyped("Attack!");
                path = log.Path!;
            }
            var text = File.ReadAllText(path);
            StringAssert.Contains(text, "At the table.");
            StringAssert.Contains(text, "> Attack!");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [TestMethod]
    public async Task Run_InstructionInSteps_GoesOnWhenOneIsApprovedAndIsForgottenWhenDone()
    {
        var gm = new TaskCompletionSource<ToolResult>();
        var table = new FakeTable { ["attack"] = _ => gm.Task };
        var model = new ScriptedModel(_ => Calls(("attack", new { npcId = 12, targetId = 7 }), ("end_turn", new { })));
        await using var run = Start(table, model);

        run.Runner.Instruct("Strike, then gloat.");
        await run.UntilAsync(() => run.Log.Any(l => l.Contains("tokens in")));
        model.Next = _ => Calls(("say", new { npcId = 12, text = "Ha!" }), ("end_turn", new { doneInstructions = new[] { 1 } }));
        gm.SetResult(new ToolResult(false, """{"outcome":"Done"}"""));
        await run.UntilAsync(() => table.CallsOf("say").Count == 1);
        StringAssert.Contains(model.Asked[1].Last().Text, "1: Strike, then gloat.");

        table.Turn(PhaseP);
        await run.UntilAsync(() => model.Asked.Count == 3);
        Assert.IsFalse(model.Asked[2].Last().Text.Contains("gloat"));
    }

    [TestMethod]
    public async Task Run_KeyRefused_Ends()
    {
        var table = new FakeTable();
        await using var run = Start(table, new ScriptedModel(_ => Calls(("end_turn", new { }))));
        table.Fail(new TableKeyException());
        await Assert.ThrowsExactlyAsync<TableKeyException>(() => run.Playing.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [TestMethod]
    public void Compact_JsonWithNulls_LeavesThemOut() =>
        Assert.AreEqual("""{"a":1,"c":[{"e":"don't"},null]}""",
            McpTable.Compact("""{"a":1,"b":null,"c":[{"d":null,"e":"don't"},null]}"""));

    [TestMethod]
    public void Create_SettingMissing_NamesIt()
    {
        var settings = new AgentSettings
        {
            Models =
            {
                ["local"] = new ModelSettings { Provider = "OpenAICompatible", ModelId = "m" },
                ["claude"] = new ModelSettings { Provider = "Anthropic", ModelId = "m" },
                ["odd"] = new ModelSettings { Provider = "Other", ModelId = "m" },
            },
        };
        StringAssert.Contains(Assert.ThrowsExactly<SettingsException>(() => ChatModels.Create(settings, "local")).Message, "Models:local:Endpoint");
        StringAssert.Contains(Assert.ThrowsExactly<SettingsException>(() => ChatModels.Create(settings, "claude")).Message, "Models:claude:ApiKey");
        StringAssert.Contains(Assert.ThrowsExactly<SettingsException>(() => ChatModels.Create(settings, "odd")).Message, "Models:odd:Provider");
        StringAssert.Contains(Assert.ThrowsExactly<SettingsException>(() => ChatModels.Create(settings, "none")).Message, "local, claude, odd");
    }

    [TestMethod]
    public async Task Create_OpenAICompatible_CallsItsEndpointWithTheTools()
    {
        var http = new StubHttp("""
            {"id":"x","object":"chat.completion","created":1,"model":"m","choices":[{"index":0,"finish_reason":"tool_calls","message":{"role":"assistant","content":null,
             "tool_calls":[{"id":"t1","type":"function","function":{"name":"say","arguments":"{\"npcId\":12,\"text\":\"Halt!\"}"}},{"id":"t2","type":"function","function":{"name":"end_turn","arguments":"{}"}}]}}],
             "usage":{"prompt_tokens":10,"completion_tokens":5,"total_tokens":15}}
            """);
        var settings = new AgentSettings
        {
            Models = { ["azure"] = new ModelSettings { Provider = "OpenAICompatible", Endpoint = "https://models.test/openai/v1", ModelId = "terra", ApiKey = "k1" } },
        };
        var table = new FakeTable();
        await using var run = Start(table, ChatModels.Create(settings, "AZURE", new HttpClient(http)));

        table.Turn(PhaseP);
        await run.UntilAsync(() => table.CallsOf("say").Count == 1);
        Assert.AreEqual("Halt!", table.CallsOf("say")[0]["text"]!.ToString());
        var (uri, headers, body) = http.Requests[0];
        Assert.AreEqual("https://models.test/openai/v1/chat/completions", uri);
        StringAssert.Contains(headers, "Bearer k1");
        Assert.AreEqual("terra", body["model"]!.ToString());
        Assert.IsTrue(body["tools"]!.AsArray().Any(t => t!["function"]!["name"]!.ToString() == "attack"));
    }

    [TestMethod]
    public async Task Create_Anthropic_CachesTheGuideAndGetsItsThinkingBack()
    {
        var http = new StubHttp("""
            {"id":"m1","type":"message","role":"assistant","model":"claude-sonnet-5-6","stop_reason":"tool_use","stop_sequence":null,
             "content":[{"type":"thinking","thinking":"","signature":"sig-1"},{"type":"tool_use","id":"t1","name":"get_npc","input":{"npcId":12}}],
             "usage":{"input_tokens":10,"output_tokens":5}}
            """, """
            {"id":"m2","type":"message","role":"assistant","model":"claude-sonnet-5-6","stop_reason":"tool_use","stop_sequence":null,
             "content":[{"type":"tool_use","id":"t2","name":"end_turn","input":{}}],"usage":{"input_tokens":10,"output_tokens":5}}
            """);
        var settings = new AgentSettings
        {
            Models = { ["claude"] = new ModelSettings { Provider = "Anthropic", ModelId = "claude-sonnet-5-6", ApiKey = "k2" } },
        };
        var table = new FakeTable();
        await using var run = Start(table, ChatModels.Create(settings, "claude", new HttpClient(http)));

        table.Turn(PhaseP);
        await run.UntilAsync(() => http.Requests.Count == 2);
        var (uri, headers, first) = http.Requests[0];
        Assert.AreEqual("https://api.anthropic.com/v1/messages", uri);
        StringAssert.Contains(headers, "k2");
        Assert.AreEqual(16_000, (int)first["max_tokens"]!);
        Assert.AreEqual("ephemeral", first["system"]!.AsArray().Last()!["cache_control"]!["type"]!.ToString());
        var second = http.Requests[1].Body["messages"]!.AsArray();
        Assert.HasCount(3, second);
        var answer = second[1]!["content"]!.AsArray();
        Assert.AreEqual("sig-1", answer[0]!["signature"]!.ToString());
        Assert.AreEqual("t1", answer[1]!["id"]!.ToString());
        Assert.AreEqual("t1", second[2]!["content"]!.AsArray().Single()!["tool_use_id"]!.ToString());
    }

    [TestMethod]
    public void ReadPrompt_Always_CarriesTheServersGuide()
    {
        var prompt = AgentProgram.ReadPrompt();
        StringAssert.Contains(prompt, "end_turn");
        StringAssert.Contains(prompt, "## Playing the NPCs");
    }

    internal static ChatResponse Calls(params (string Tool, object Arguments)[] calls) =>
        new(new ChatMessage(ChatRole.Assistant,
            [.. calls.Select(c => new FunctionCallContent(Guid.NewGuid().ToString("N"), c.Tool,
                JsonSerializer.SerializeToElement(c.Arguments).Deserialize<Dictionary<string, object?>>()))]))
        { FinishReason = ChatFinishReason.ToolCalls };

    private static AgentRun Start(ITable table, ScriptedModel model) =>
        Start(table, new ChatModel("scripted", model, null, TimeSpan.FromSeconds(5)));

    private static AgentRun Start(ITable table, params ChatModel[] models) => new(table, models, Quick);

    private static ChatModel Named(string name, ScriptedModel model, ModelPrices? prices = null) =>
        new(name, model, null, TimeSpan.FromSeconds(5), prices);

    /// <summary>A running agent; disposing stops it.</summary>
    internal sealed class AgentRun : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly List<string> _log = [];

        public AgentRun(ITable table, IReadOnlyList<ChatModel> models, AgentPace pace, SpendMeter? spend = null)
        {
            Runner = new AgentRunner(table, models, "You play the NPCs.", line =>
            {
                lock (_log)
                    _log.Add(line);
            }, pace, spend);
            Playing = Runner.RunAsync(_stop.Token);
        }

        public AgentRunner Runner { get; }

        public Task Playing { get; }

        public IReadOnlyList<string> Log
        {
            get
            {
                lock (_log)
                    return [.. _log];
            }
        }

        public async Task UntilAsync(Func<bool> condition)
        {
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (!condition())
            {
                if (Playing.IsCompleted)
                    await Playing;
                if (DateTime.UtcNow > deadline)
                    Assert.Fail("It didn't happen in time. The agent's log:\n" + string.Join("\n", Log));
                await Task.Delay(10);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            try
            {
                await Playing;
            }
            catch (Exception ex) when (ex is OperationCanceledException or TableKeyException)
            {
                // stopped
            }
            _stop.Dispose();
        }
    }

    /// <summary>Answers by the script, one step per question; the last <see cref="Next"/> repeats.</summary>
    internal sealed class ScriptedModel(Func<IReadOnlyList<ChatMessage>, ChatResponse> next) : IChatClient
    {
        private readonly Queue<Func<IReadOnlyList<ChatMessage>, ChatResponse>> _then = new();
        private readonly List<IReadOnlyList<ChatMessage>> _asked = [];

        public Func<IReadOnlyList<ChatMessage>, ChatResponse> Next { get; set; } = next;

        public List<string> Tools { get; private set; } = [];

        /// <summary>Whether it answers the small question asked of a model that failed.</summary>
        public bool IsUp { get; set; } = true;

        /// <summary>The conversations it was asked with, one per question.</summary>
        public IReadOnlyList<IReadOnlyList<ChatMessage>> Asked
        {
            get
            {
                lock (_asked)
                    return [.. _asked];
            }
        }

        /// <summary>From the second question on, answer with these steps first.</summary>
        public void Then(Func<IReadOnlyList<ChatMessage>, ChatResponse> step) => _then.Enqueue(step);

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            if (options?.Tools is null)
            {
                // The small question that finds out whether it is back
                return IsUp ? Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "OK"))) : throw new HttpRequestException("502 (Bad Gateway)");
            }
            var conversation = messages.ToList();
            int number;
            lock (_asked)
            {
                _asked.Add(conversation);
                number = _asked.Count;
            }
            Tools = [.. options!.Tools!.Select(t => t.Name)];
            var step = number > 1 && _then.TryDequeue(out var then) ? then : Next;
            return Task.FromResult(step(conversation));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    /// <summary>A table the test plays: it says what comes up, and may answer for a tool.</summary>
    private sealed class FakeTable : ITable
    {
        private static readonly string[] Reading = ["get_table_state", "get_npc", "get_surroundings", AgentRunner.WaitTool];
        private static readonly string[] Acting = ["attack", "defend", "move", "say", "buy_back_time", "answer_roll_call"];
        private readonly System.Threading.Channels.Channel<Func<ToolResult>> _turns = System.Threading.Channels.Channel.CreateUnbounded<Func<ToolResult>>();
        private readonly Dictionary<string, Func<IDictionary<string, object?>, Task<ToolResult>>> _answers = [];
        private readonly List<(string Tool, IDictionary<string, object?> Arguments)> _calls = [];

        public Func<IDictionary<string, object?>, Task<ToolResult>> this[string tool]
        {
            set => _answers[tool] = value;
        }

        public void Turn(string json) => _turns.Writer.TryWrite(() => new ToolResult(false, json));

        public void Refuse(string reason) => _turns.Writer.TryWrite(() => new ToolResult(true, reason));

        public void Fail(Exception ex) => _turns.Writer.TryWrite(() => throw ex);

        public IReadOnlyList<IDictionary<string, object?>> CallsOf(string tool)
        {
            lock (_calls)
                return [.. _calls.Where(c => c.Tool == tool).Select(c => c.Arguments)];
        }

        public Task<IReadOnlyList<TableTool>> GetToolsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TableTool>>(
            [
                .. Reading.Select(name => Tool(name, true)),
                .. Acting.Union(_answers.Keys.Except(Reading)).Select(name => Tool(name, false)),
            ]);

        private static TableTool Tool(string name, bool readOnly) =>
            new(AIFunctionFactory.CreateDeclaration(name, name, JsonDocument.Parse("""{"type":"object"}""").RootElement), readOnly);

        public async Task<ToolResult> CallAsync(string tool, IDictionary<string, object?>? arguments, CancellationToken cancellationToken)
        {
            arguments = new Dictionary<string, object?>(arguments ?? new Dictionary<string, object?>());
            lock (_calls)
                _calls.Add((tool, arguments));
            if (tool == AgentRunner.WaitTool)
                return (await _turns.Reader.ReadAsync(cancellationToken))();
            if (_answers.TryGetValue(tool, out var answer))
                return await answer(arguments).WaitAsync(cancellationToken);
            return new ToolResult(false, Acting.Contains(tool) ? """{"outcome":"Done"}""" : $"{tool} result");
        }
    }

    /// <summary>Stands in for a provider: gives the answers in turn (the last repeats) and keeps the requests.</summary>
    private sealed class StubHttp(params string[] answers) : HttpMessageHandler
    {
        private readonly List<(string Uri, string Headers, JsonNode Body)> _requests = [];

        public IReadOnlyList<(string Uri, string Headers, JsonNode Body)> Requests
        {
            get
            {
                lock (_requests)
                    return [.. _requests];
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            int number;
            lock (_requests)
            {
                number = _requests.Count;
                _requests.Add((request.RequestUri!.ToString(), request.Headers.ToString(), body));
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(answers[Math.Min(number, answers.Length - 1)], Encoding.UTF8, "application/json"),
            };
        }
    }
}

/// <summary>The NPC table agent against the real <c>/mcp</c> endpoint, still with a scripted model.</summary>
[TestClass]
[DoNotParallelize]
public class NpcTableAgentServerTests
{
    [TestMethod]
    [Timeout(120_000)]
    public async Task Run_RealServer_ProposesAndHearsTheOutcome()
    {
        await using var factory = new ThreaFactory();
        await new TestDataSeeder().SeedAllAsync(factory.Services);
        DevTestTableResult made;
        using (var scope = factory.Services.CreateScope())
            made = await scope.ServiceProvider.GetRequiredService<DevTestTableService>()
                .CreateAsync(new DevTestTableOptions { PcCount = 1 }, CancellationToken.None);
        var queue = factory.Services.GetRequiredService<NpcProposalQueue>();

        var archetypes = new[] { new { name = "Guard", species = "Human", tier = "Minion", count = 1, vary = false } };
        var model = new NpcTableAgentTests.ScriptedModel(_ => NpcTableAgentTests.Calls(("create_npcs", new { archetypes }), ("end_turn", new { })));
        using var http = factory.CreateClient();
        http.Timeout = Timeout.InfiniteTimeSpan;
        await using var table = new McpTable(new Uri(factory.Server.BaseAddress, "/mcp"), made.AgentKey, http);
        await using var run = new NpcTableAgentTests.AgentRun(table, [new ChatModel("scripted", model, null, TimeSpan.FromSeconds(5))],
            new AgentPace { ProposalPatience = TimeSpan.FromMilliseconds(500) });

        // What the GM types becomes a proposal; the agent doesn't wait for the answer
        run.Runner.Instruct("Make a guard.");
        await run.UntilAsync(() => queue.GetPending(made.TableId).Any(p => p.Kind == ProposalKind.CreateNpcs) && run.Log.Any(l => l.Contains("tokens in")));
        StringAssert.Contains(model.Asked[0].Last().Text, "Make a guard.");
        StringAssert.Contains(model.Asked[0].Last().Text, made.TableName);

        // The GM approves, and the outcome comes in; the decision it calls for finds the guard at the table
        model.Next = _ => NpcTableAgentTests.Calls(("end_turn", new { }));
        Assert.IsTrue(queue.Approve(queue.GetPending(made.TableId).Single().Id));
        await run.UntilAsync(() => run.Log.Any(l => l.Contains("create_npcs") && l.EndsWith("Done", StringComparison.Ordinal)));
        await run.UntilAsync(() => model.Asked.Count == 2);
        StringAssert.Contains(model.Asked[1].Last().Text, "Guard 1");
        StringAssert.Contains(model.Asked[1].Last().Text, "Make a guard."); // what it was told before

        // A table that goes silent is noticed: here nobody sends a sign of life within the limit
        await using var silent = new McpTable(new Uri(factory.Server.BaseAddress, "/mcp"), made.AgentKey, http, TimeSpan.FromSeconds(3));
        await Assert.ThrowsExactlyAsync<TableUnavailableException>(() =>
            silent.CallAsync(AgentRunner.WaitTool, null, CancellationToken.None));

        // While the server does send them, the wait goes on
        var interval = Threa.Mcp.NpcAgentProgress.ProgressInterval;
        Threa.Mcp.NpcAgentProgress.ProgressInterval = TimeSpan.FromSeconds(1);
        try
        {
            using var enough = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                silent.CallAsync(AgentRunner.WaitTool, null, enough.Token));
        }
        finally
        {
            Threa.Mcp.NpcAgentProgress.ProgressInterval = interval;
        }

        // A key Threa doesn't know ends the run instead of trying for ever
        await using var stranger = new McpTable(new Uri(factory.Server.BaseAddress, "/mcp"), "threa_nope", http);
        await using var refused = new NpcTableAgentTests.AgentRun(stranger, [new ChatModel("scripted", model, null, TimeSpan.FromSeconds(5))], new AgentPace());
        await Assert.ThrowsExactlyAsync<TableKeyException>(() => refused.Playing.WaitAsync(TimeSpan.FromSeconds(20)));
    }
}
