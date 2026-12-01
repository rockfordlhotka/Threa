using System;
using System.Linq;
using GameMechanics.Time;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GameMechanics.Test;

[TestClass]
public class TimeSystemTests
{
    #region Cooldown Tests

    [TestMethod]
    public void Cooldown_AdvanceRound_DecreasesRemaining()
    {
        var cooldown = new Cooldown(1, "Test Action", 6.0);

        Assert.AreEqual(6.0, cooldown.RemainingSeconds);
        Assert.IsTrue(cooldown.IsActive);

        cooldown.AdvanceRound(); // -3 seconds

        Assert.AreEqual(3.0, cooldown.RemainingSeconds);
        Assert.IsTrue(cooldown.IsActive);
    }

    [TestMethod]
    public void Cooldown_AdvanceRound_CompletesWhenZero()
    {
        var cooldown = new Cooldown(1, "Test Action", 3.0);

        var completed = cooldown.AdvanceRound();

        Assert.IsTrue(completed);
        Assert.IsTrue(cooldown.IsReady);
        Assert.AreEqual(0.0, cooldown.RemainingSeconds);
    }

    [TestMethod]
    public void Cooldown_Interrupt_Resettable_ResetsProgress()
    {
        var cooldown = new Cooldown(1, "Aim", 6.0, CooldownBehavior.Resettable);
        cooldown.AdvanceRound(); // Progress to 50%

        cooldown.Interrupt();

        Assert.AreEqual(CooldownState.Reset, cooldown.State);
        Assert.AreEqual(6.0, cooldown.RemainingSeconds);
    }

    [TestMethod]
    public void Cooldown_Interrupt_Pausable_PausesProgress()
    {
        var cooldown = new Cooldown(1, "Reload", 6.0, CooldownBehavior.Pausable);
        cooldown.AdvanceRound(); // Progress to 50%

        cooldown.Interrupt();

        Assert.AreEqual(CooldownState.Paused, cooldown.State);
        Assert.AreEqual(3.0, cooldown.RemainingSeconds); // Progress preserved
    }

    [TestMethod]
    public void Cooldown_Resume_ContinuesPausedCooldown()
    {
        var cooldown = new Cooldown(1, "Reload", 6.0, CooldownBehavior.Pausable);
        cooldown.AdvanceRound();
        cooldown.Interrupt();

        cooldown.Resume();

        Assert.AreEqual(CooldownState.Active, cooldown.State);
        Assert.AreEqual(3.0, cooldown.RemainingSeconds);
    }

    [TestMethod]
    [DataRow(0, 6.0)]
    [DataRow(1, 5.0)]
    [DataRow(2, 4.0)]
    [DataRow(3, 3.0)]
    [DataRow(5, 2.0)]
    [DataRow(7, 1.0)]
    [DataRow(9, 0.5)]
    [DataRow(10, 0.0)]
    [DataRow(15, 0.0)]
    public void Cooldown_SkillBased_CalculatesCorrectDuration(int skillLevel, double expectedSeconds)
    {
        var duration = Cooldown.CalculateSkillBasedCooldown(skillLevel);
        Assert.AreEqual(expectedSeconds, duration);
    }

    [TestMethod]
    public void Cooldown_Progress_CalculatesCorrectly()
    {
        var cooldown = new Cooldown(1, "Test", 6.0);
        Assert.AreEqual(0.0, cooldown.Progress);

        cooldown.AdvanceRound(); // 50%
        Assert.AreEqual(0.5, cooldown.Progress);

        cooldown.AdvanceRound(); // 100%
        Assert.AreEqual(1.0, cooldown.Progress);
    }

    #endregion

    #region CooldownTracker Tests

    [TestMethod]
    public void CooldownTracker_StartCooldown_AddsToActive()
    {
        var tracker = new CooldownTracker(1);

        var cooldown = tracker.StartCooldown("Bow Shot", 3.0);

        Assert.AreEqual(1, tracker.ActiveCooldowns.Count);
        Assert.IsTrue(tracker.IsOnCooldown("Bow Shot"));
    }

    [TestMethod]
    public void CooldownTracker_AdvanceRound_AdvancesAllCooldowns()
    {
        var tracker = new CooldownTracker(1);
        tracker.StartCooldown("Action1", 6.0);
        tracker.StartCooldown("Action2", 3.0);

        var completed = tracker.AdvanceRound();

        Assert.AreEqual(1, completed.Count);
        Assert.AreEqual("Action2", completed[0].ActionName);
        Assert.AreEqual(1, tracker.ActiveCooldowns.Count); // Only Action1 still active
    }

    [TestMethod]
    public void CooldownTracker_InterruptAll_InterruptsActiveCooldowns()
    {
        var tracker = new CooldownTracker(1);
        tracker.StartCooldown("Action1", 6.0, CooldownBehavior.Resettable);
        tracker.StartCooldown("Action2", 6.0, CooldownBehavior.Pausable);

        tracker.InterruptAll();

        Assert.AreEqual(0, tracker.ActiveCooldowns.Count);
        var all = tracker.AllCooldowns.ToList();
        Assert.AreEqual(CooldownState.Reset, all.First(c => c.ActionName == "Action1").State);
        Assert.AreEqual(CooldownState.Paused, all.First(c => c.ActionName == "Action2").State);
    }

    [TestMethod]
    public void CooldownTracker_IsActionReady_ReturnsTrueWhenNoCooldown()
    {
        var tracker = new CooldownTracker(1);

        Assert.IsTrue(tracker.IsActionReady("Any Action"));
    }

    [TestMethod]
    public void CooldownTracker_IsActionReady_ReturnsFalseWhenOnCooldown()
    {
        var tracker = new CooldownTracker(1);
        tracker.StartCooldown("Bow Shot", 6.0);

        Assert.IsFalse(tracker.IsActionReady("Bow Shot"));
    }

    #endregion

    #region TimeEventType Tests

    [TestMethod]
    public void TimeEventType_HasAllExpectedValues()
    {
        var values = Enum.GetValues<TimeEventType>();

        CollectionAssert.Contains(values, TimeEventType.EndOfRound);
        CollectionAssert.Contains(values, TimeEventType.EndOfMinute);
        CollectionAssert.Contains(values, TimeEventType.EndOfTurn);
        CollectionAssert.Contains(values, TimeEventType.EndOfHour);
        CollectionAssert.Contains(values, TimeEventType.EndOfDay);
        CollectionAssert.Contains(values, TimeEventType.EndOfWeek);
    }

    #endregion
}
