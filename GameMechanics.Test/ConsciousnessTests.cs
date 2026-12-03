using Csla;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GameMechanics.Test;

/// <summary>
/// Passing out and coming to at the end of a round (Consciousness): FAT 0 / VIT 1 pass out with
/// no roll; FAT 3/2/1 or VIT 3/2 roll Focus vs TV 5/7/12 or 7/12 (one roll, the higher TV) to stay
/// conscious; a passed-out character comes to at FAT and VIT 4+, or on a Focus success.
/// </summary>
[TestClass]
public class ConsciousnessTests : TestBase
{
    // Rolls far enough from any Focus AS to decide the check
    private const int Fails = -30;
    private const int Passes = 30;

    protected override void ConfigureAdditionalServices(IServiceCollection services) => services.AddGameMechanics();

    private CharacterEdit Character(int fat, int vit, bool passedOut = false)
    {
        var provider = InitServices();
        var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.Fatigue.Value = fat;
        character.Vitality.Value = vit;
        character.IsPassedOut = passedOut;
        return character;
    }

    private static DeterministicDiceRoller Roll(int result) => new DeterministicDiceRoller().Queue4dFPlusResults(result);

    // Fails the test if anything rolls
    private static IDiceRoller NoRoll() => new NoRollDice();

    private sealed class NoRollDice : IDiceRoller
    {
        public int Roll(int count, int size) => throw new AssertFailedException("No roll expected");
        public int Roll4dFPlus() => throw new AssertFailedException("No roll expected");
        public int RollFudge() => throw new AssertFailedException("No roll expected");
    }

    [TestMethod]
    [DataRow(10, 10, null, DisplayName = "Healthy")]
    [DataRow(4, 4, null, DisplayName = "FAT 4, VIT 4")]
    [DataRow(3, 10, 5, DisplayName = "FAT 3")]
    [DataRow(2, 10, 7, DisplayName = "FAT 2")]
    [DataRow(1, 10, 12, DisplayName = "FAT 1")]
    [DataRow(10, 3, 7, DisplayName = "VIT 3")]
    [DataRow(10, 2, 12, DisplayName = "VIT 2")]
    [DataRow(3, 2, 12, DisplayName = "Both low: the higher TV")]
    public void RequiredTV_LowPools_MatchesTheRules(int fat, int vit, int? expected)
    {
        Assert.AreEqual(expected, Consciousness.RequiredTV(Character(fat, vit)));
    }

    [TestMethod]
    [DataRow(0, 10, DisplayName = "FAT 0")]
    [DataRow(5, 1, DisplayName = "VIT 1")]
    public void EndOfRound_KnockedOutPools_PassesOutWithoutARoll(int fat, int vit)
    {
        var c = Character(fat, vit);

        var result = Consciousness.EndOfRound(c, NoRoll());

        Assert.AreEqual(ConsciousnessChange.PassedOut, result.Change);
        Assert.IsNull(result.TV);
        Assert.IsTrue(c.IsPassedOut);
        Assert.IsFalse(c.CanAct);
    }

    [TestMethod]
    public void EndOfRound_LowFatFailedFocus_PassesOut()
    {
        var c = Character(2, 10);

        var result = Consciousness.EndOfRound(c, Roll(Fails));

        Assert.AreEqual(ConsciousnessChange.PassedOut, result.Change);
        Assert.AreEqual(7, result.TV);
        Assert.IsTrue(c.IsPassedOut);
        StringAssert.StartsWith(result.Describe(c.Name), $"{c.Name} passes out (Focus ");
    }

    [TestMethod]
    public void EndOfRound_LowVitPassedFocus_StaysConscious()
    {
        var c = Character(10, 3);

        var result = Consciousness.EndOfRound(c, Roll(Passes));

        Assert.AreEqual(ConsciousnessChange.None, result.Change);
        Assert.IsFalse(c.IsPassedOut);
        Assert.IsNull(result.Describe(c.Name));
    }

    [TestMethod]
    public void EndOfRound_Healthy_NoRoll()
    {
        var c = Character(10, 10);

        Assert.AreEqual(ConsciousnessChange.None, Consciousness.EndOfRound(c, NoRoll()).Change);
    }

    [TestMethod]
    public void EndOfRound_PassedOutAndRecovered_ComesToWithoutARoll()
    {
        var c = Character(4, 4, passedOut: true);

        var result = Consciousness.EndOfRound(c, NoRoll());

        Assert.AreEqual(ConsciousnessChange.CameTo, result.Change);
        Assert.IsFalse(c.IsPassedOut);
        Assert.IsTrue(c.CanAct);
    }

    [TestMethod]
    public void EndOfRound_PassedOutAtLowFat_ComesToOnASuccessfulFocusRoll()
    {
        var c = Character(3, 10, passedOut: true);

        var result = Consciousness.EndOfRound(c, Roll(Passes));

        Assert.AreEqual(ConsciousnessChange.CameTo, result.Change);
        Assert.AreEqual(5, result.TV);
        Assert.IsFalse(c.IsPassedOut);
    }

    [TestMethod]
    public void EndOfRound_PassedOutAtLowVit_FailedFocusStaysOut()
    {
        var c = Character(10, 2, passedOut: true);

        var result = Consciousness.EndOfRound(c, Roll(Fails));

        Assert.AreEqual(ConsciousnessChange.None, result.Change);
        Assert.IsTrue(c.IsPassedOut);
    }

    [TestMethod]
    [DataRow(0, 10, DisplayName = "FAT 0")]
    [DataRow(10, 1, DisplayName = "VIT 1")]
    public void EndOfRound_PassedOutAndKnockedOutPools_StaysOutWithoutARoll(int fat, int vit)
    {
        var c = Character(fat, vit, passedOut: true);

        Assert.AreEqual(ConsciousnessChange.None, Consciousness.EndOfRound(c, NoRoll()).Change);
        Assert.IsTrue(c.IsPassedOut);
    }

    [TestMethod]
    [DataRow(10, 10, DisplayName = "Healthy")]
    [DataRow(3, 10, DisplayName = "Low FAT")]
    public void EndOfRound_KnockedOutByGm_StaysOutWithoutARoll(int fat, int vit)
    {
        var c = Character(fat, vit, passedOut: true);
        c.PassedOutByGm = true;

        Assert.AreEqual(ConsciousnessChange.None, Consciousness.EndOfRound(c, NoRoll()).Change);
        Assert.IsTrue(c.IsPassedOut, "Only the GM brings them round");
    }

    [TestMethod]
    public void EndOfRound_LowPoolPassOut_NotMarkedAsGm()
    {
        var c = Character(0, 10);
        c.PassedOutByGm = true; // left over from an earlier GM knock-out

        Consciousness.EndOfRound(c, NoRoll());

        Assert.IsTrue(c.IsPassedOut);
        Assert.IsFalse(c.PassedOutByGm, "A pass-out from low pools follows the automatic rules");
    }

    [TestMethod]
    public void CanPay_PassedOutWithApAndFat_Refused()
    {
        var c = Character(10, 10, passedOut: true);
        c.ActionPoints.Available = 6;

        Assert.IsFalse(c.ActionPoints.CanPay(ActionCostType.TwoAP));
        StringAssert.Contains(c.CannotActReason, "passed out");
    }

    [TestMethod]
    public void CharacterEndOfRound_UsesTheGivenDice()
    {
        var c = Character(10, 10);
        c.Fatigue.Value = 3;
        c.Fatigue.PendingHealing = 0;
        c.Vitality.Value = 4; // FAT recovery needs VIT 5+, so FAT stays 3
        var effectPortal = Services!.GetRequiredService<IChildDataPortal<EffectRecord>>();

        var result = c.EndOfRound(effectPortal, Roll(Fails)).Consciousness;

        Assert.AreEqual(ConsciousnessChange.PassedOut, result.Change);
        Assert.AreEqual(5, result.TV);
    }

    [TestMethod]
    public void ProcessTimeSkip_PassedOutAndHealthy_ComesTo()
    {
        var c = Character(10, 10, passedOut: true);
        var effectPortal = Services!.GetRequiredService<IChildDataPortal<EffectRecord>>();

        var result = c.ProcessTimeSkip(Time.TimeEventType.EndOfMinute, 1, effectPortal, NoRoll()).Consciousness;

        Assert.AreEqual(ConsciousnessChange.CameTo, result.Change);
        Assert.IsFalse(c.IsPassedOut);
    }
}
