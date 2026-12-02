using Csla;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GameMechanics.Test;

/// <summary>
/// Focus skill checks against a TV (used by the Focus roll to act at low FAT or VIT; see
/// FocusToActTests). Low pools no longer knock a character out at the end of a round.
/// </summary>
[TestClass]
public class LowFatEffectsTests : TestBase
{
    [TestMethod]
    public void SkillCheck_WithTargetValue_ComparesAgainstTV()
    {
        // Arrange
        var provider = InitServices();
        var dp = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var character = dp.Create(42);

        // Get the character's Focus AS for reference
        var focusSkill = character.Skills.FirstOrDefault(s => s.Name == "Focus");
        Assert.IsNotNull(focusSkill, "Character should have Focus skill");
        var focusAS = focusSkill.AbilityScore;

        // Run multiple checks to verify the TV is being used
        // With the fix, success should be based on (AS + roll - TV) >= 0
        // Without the fix, it would be (AS + roll) >= 0 (ignoring TV)

        // A very high TV should make success harder
        int highTVSuccesses = 0;
        int lowTVSuccesses = 0;
        const int trials = 100;

        for (int i = 0; i < trials; i++)
        {
            var highTVResult = character.Skills.SkillCheck("Focus", 20);
            var lowTVResult = character.Skills.SkillCheck("Focus", 0);

            if (highTVResult.Success) highTVSuccesses++;
            if (lowTVResult.Success) lowTVSuccesses++;
        }

        // With TV properly applied:
        // - TV 0 should succeed almost always (AS + roll >= 0)
        // - TV 20 should succeed rarely (AS + roll >= 20)
        Assert.IsTrue(lowTVSuccesses > highTVSuccesses,
            $"Lower TV should yield more successes. TV 0: {lowTVSuccesses}, TV 20: {highTVSuccesses}");
    }

    [TestMethod]
    public void FocusCheck_SuccessRateDecreasesWithHigherTV()
    {
        // Verify that higher TV means lower success rate

        // Arrange
        var provider = InitServices();
        var dp = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var character = dp.Create(42);

        int tv5Successes = 0;
        int tv7Successes = 0;
        int tv12Successes = 0;
        const int trials = 200;

        for (int i = 0; i < trials; i++)
        {
            if (character.Skills.SkillCheck("Focus", 5).Success) tv5Successes++;
            if (character.Skills.SkillCheck("Focus", 7).Success) tv7Successes++;
            if (character.Skills.SkillCheck("Focus", 12).Success) tv12Successes++;
        }

        // Assert - success rate should decrease with higher TV
        Assert.IsTrue(tv5Successes >= tv7Successes,
            $"TV 5 ({tv5Successes}) should have >= success rate than TV 7 ({tv7Successes})");
        Assert.IsTrue(tv7Successes >= tv12Successes,
            $"TV 7 ({tv7Successes}) should have >= success rate than TV 12 ({tv12Successes})");
    }
}
