using GameMechanics.Agents;

namespace GameMechanics.Test;

/// <summary>The GM's line to a table's agent (design/NPC_AGENT_MCP.md "16. The agent on the GM page").</summary>
[TestClass]
public class NpcAgentDeskTests
{
    private static readonly Guid Table = Guid.NewGuid();
    private static readonly NpcAgentStatus Fine = new("local", "Waiting", null, 0.12m, 30);

    [TestMethod]
    public void Enter_CallRunsOrHasJustEnded_IsConnected()
    {
        var desk = new NpcAgentDesk { Grace = TimeSpan.Zero };
        var changes = 0;
        desk.Changed += _ => changes++;
        Assert.IsNull(desk.Get(Table).LastSeen);

        using (desk.Enter(Table))
        {
            desk.Enter(Table).Dispose();
            Assert.IsTrue(desk.Get(Table).IsConnected);
        }
        Assert.IsFalse(desk.Get(Table).IsConnected);
        Assert.IsNotNull(desk.Get(Table).LastSeen);
        Assert.IsFalse(desk.Get(Guid.NewGuid()).IsConnected);
        Assert.AreEqual(1, changes);

        desk.Grace = TimeSpan.FromMinutes(1);
        Assert.IsTrue(desk.Get(Table).IsConnected);
    }

    [TestMethod]
    public void Enter_AfterALongSilence_ForgetsTheStatus()
    {
        var desk = new NpcAgentDesk { Grace = TimeSpan.Zero };
        using (desk.Enter(Table))
            desk.Report(Table, Fine, []);
        desk.Note(Table); // it was only thinking
        Assert.AreEqual(Fine, desk.Get(Table).Status);

        desk.ForgetAfter = TimeSpan.Zero;

        using (desk.Enter(Table))
            Assert.IsNull(desk.Get(Table).Status);
    }

    [TestMethod]
    public void Instruct_EmptyTooLongOrTooMany_IsRefused()
    {
        var desk = new NpcAgentDesk();
        Assert.IsNotNull(desk.Instruct(Table, "  "));
        Assert.IsNotNull(desk.Instruct(Table, new string('x', NpcAgentDesk.MaxTextLength + 1)));
        for (var i = 0; i < NpcAgentDesk.MaxOpen; i++)
            Assert.IsNull(desk.Instruct(Table, $"Step {i}"));
        Assert.IsNotNull(desk.Instruct(Table, "One more"));

        desk.Remove(Table, desk.Get(Table).Instructions[0].Id);
        Assert.IsNull(desk.Instruct(Table, "One more"));
    }

    [TestMethod]
    public void Report_InstructionsDone_ShowsTheLastFew()
    {
        var desk = new NpcAgentDesk();
        for (var i = 0; i < 6; i++)
            desk.Instruct(Table, $"Step {i}");

        desk.Report(Table, Fine, [.. desk.Get(Table).Instructions.Take(5).Select(i => i.Id)]);

        CollectionAssert.AreEqual(new[] { "Step 2", "Step 3", "Step 4", "Step 5" }, desk.Get(Table).Instructions.Select(i => i.Text).ToArray());
        Assert.AreEqual("Step 5", desk.Get(Table).Instructions.Single(i => !i.IsDone).Text);
    }
}
