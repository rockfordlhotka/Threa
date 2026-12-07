using System;
using System.Linq;
using System.Text;
using Csla;
using GameMechanics.Effects;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// A time skip is simulated rounds (Rocky 2026-12-06; design/TIME_SYSTEM.md "Time Skips Are
/// Simulated Rounds"): <see cref="CharacterEdit.AdvanceTime"/> over N rounds must leave a character
/// exactly as N <see cref="CharacterEdit.EndOfRound"/>s do, while jumping the quiet rounds.
/// </summary>
[TestClass]
public class TimeSkipSimulationTests : TestBase
{
    // A multiple of 3 just before an hour mark, so marks fall inside short runs too
    private const long Start = 3600L * 5 - 30;

    private IChildDataPortal<EffectRecord> _effects = null!;

    private CharacterEdit NewCharacter()
    {
        var provider = InitServices();
        _effects = provider.GetRequiredService<IChildDataPortal<EffectRecord>>();
        var c = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        c.CurrentGameTimeSeconds = Start;
        return c;
    }

    private EffectRecord AddEffect(CharacterEdit c, EffectType type, string name, long? seconds, string state, NextEffect? next = null)
    {
        var effect = _effects.CreateChild(type, name, (string?)null, seconds, state, c.CurrentGameTimeSeconds);
        effect.NextEffect = next;
        Assert.IsTrue(c.Effects.AddEffect(effect), $"{name} added");
        return effect;
    }

    /// <summary>Everything a round can change, as text, so two characters compare at a glance.</summary>
    private static string Snapshot(CharacterEdit c)
    {
        var s = new StringBuilder();
        s.AppendLine($"clock {c.CurrentGameTimeSeconds} dead {c.DiedAtGameTime} out {c.IsPassedOut}/{c.PassedOutByGm}");
        s.AppendLine($"FAT {c.Fatigue.Value}/{c.Fatigue.BaseValue} +{c.Fatigue.PendingHealing} -{c.Fatigue.PendingDamage}");
        s.AppendLine($"VIT {c.Vitality.Value}/{c.Vitality.BaseValue} +{c.Vitality.PendingHealing} -{c.Vitality.PendingDamage}");
        var ap = c.ActionPoints;
        s.AppendLine($"AP {ap.Available}/{ap.Max} rec {ap.Recovery} spent {ap.Spent} locked {ap.Locked} acts {ap.ActionsTakenThisRound}");
        foreach (var e in c.Effects.OrderBy(e => e.Name).ThenBy(e => e.CreatedAtEpochSeconds))
            s.AppendLine($"{e.EffectType} {e.Name} {e.Location} {e.CreatedAtEpochSeconds}..{e.ExpiresAtEpochSeconds} active {e.IsActive} next {e.NextEffectJson} state {e.BehaviorState}");
        return s.ToString();
    }

    /// <summary>
    /// Runs <paramref name="rounds"/> rounds on two copies of <paramref name="c"/>, one round at a
    /// time and as a skip, and checks they end the same; returns the skip.
    /// </summary>
    private TimeAdvance AssertSkipEqualsRounds(CharacterEdit c, int rounds)
    {
        var byRounds = c.Clone();
        var bySkip = c.Clone();
        // Fixed dice: the same Focus rolls whichever way the rounds are run
        var dice = DeterministicDiceRoller.WithFixed4dFPlus(0);

        for (int i = 0; i < rounds; i++)
            byRounds.EndOfRound(_effects, dice);
        var advance = bySkip.AdvanceTime(Start + rounds * (long)GameRules.SecondsPerRound, _effects, dice);

        Assert.AreEqual(Snapshot(byRounds), Snapshot(bySkip));
        // Every round accounted for (the dead's aren't processed: their clock just moves)
        if (!bySkip.IsDead)
            Assert.AreEqual(rounds, advance.RoundsProcessed + advance.RoundsSkipped);
        return advance;
    }

    [TestMethod]
    public void AdvanceTime_HealthyCharacterForADay_SameAsRoundsAndJumped()
    {
        var c = NewCharacter();
        AddEffect(c, EffectType.Buff, "Blessed", null, new EffectState { ASModifier = 1 }.Serialize());

        var advance = AssertSkipEqualsRounds(c, 28_800);

        Assert.IsTrue(advance.RoundsProcessed < 10, $"a quiet day is jumped ({advance.RoundsProcessed} rounds run)");
    }

    [TestMethod]
    public void AdvanceTime_TiredCharacter_RecoversAsRoundsWould()
    {
        var c = NewCharacter();
        c.Fatigue.Value = 5;
        c.ActionPoints.Available = 0;

        var advance = AssertSkipEqualsRounds(c, 600);

        // And it did recover: FAT back to its maximum, AP refilled
        c.AdvanceTime(Start + 600 * (long)GameRules.SecondsPerRound, _effects, DeterministicDiceRoller.WithFixed4dFPlus(0));
        Assert.AreEqual(c.Fatigue.BaseValue, c.Fatigue.Value);
        Assert.AreEqual(c.ActionPoints.Max, c.ActionPoints.Available);
        Assert.IsTrue(advance.RoundsSkipped > 500);
    }

    [DataTestMethod]
    [DataRow("Minor")]
    [DataRow("Moderate")]
    [DataRow("Severe")]
    public void AdvanceTime_Wounded_SameAsRounds(string severity)
    {
        var c = NewCharacter();
        WoundBehavior.CreateCustomWound(c, _effects, "Torso", severity, null);

        // An hour and a bit: damage every minute, VIT back at the hour mark
        var advance = AssertSkipEqualsRounds(c, 1_300);

        Assert.IsTrue(advance.RoundsProcessed < 1_300, "the quiet rounds between the wound's minutes are jumped");
    }

    [TestMethod]
    public void AdvanceTime_PoisonDrugAndCrashChain_SameAsRounds()
    {
        var c = NewCharacter();
        AddEffect(c, EffectType.Poison, "Venom", 60, new EffectState { FatDamagePerTick = 1 }.Serialize());
        AddEffect(c, EffectType.Drug, "Stim", 90, new EffectState { ASModifier = 2, FatHealingPerTick = 1 }.Serialize(),
            new NextEffect
            {
                EffectType = EffectType.Debuff, Name = "Stim Crash", DurationSeconds = 6,
                BehaviorState = new EffectState { VitDamagePerTick = 1 }.Serialize(),
                Then = new NextEffect
                {
                    EffectType = EffectType.Debuff, Name = "Hangover", DurationSeconds = 1800,
                    BehaviorState = new EffectState { ASModifier = -1 }.Serialize()
                }
            });

        AssertSkipEqualsRounds(c, 1_200);
    }

    [TestMethod]
    public void AdvanceTime_LowFatigue_FocusRollsEveryRoundAsInRounds()
    {
        var c = NewCharacter();
        c.Fatigue.Value = 2;

        AssertSkipEqualsRounds(c, 200);
    }

    [DataTestMethod]
    [DataRow(4)]
    [DataRow(3)]
    [DataRow(2)]
    public void AdvanceTime_LowVitality_FatigueRecoversAtItsTimeMarks(int vit)
    {
        var c = NewCharacter();
        c.Vitality.Value = vit;
        c.Fatigue.Value = 6;

        // Past an hour mark (and the 30-minute and minute marks before it)
        AssertSkipEqualsRounds(c, 1_300);
    }

    [TestMethod]
    public void AdvanceTime_KnockedOutByTheGm_StaysOutAndIsJumped()
    {
        var c = NewCharacter();
        c.IsPassedOut = true;
        c.PassedOutByGm = true;

        var advance = AssertSkipEqualsRounds(c, 2_000);

        Assert.IsTrue(advance.RoundsProcessed < 10);
    }

    [TestMethod]
    public void AdvanceTime_ItemHealingOverTimeAndStance_SameAsRounds()
    {
        var c = NewCharacter();
        c.Fatigue.Value = 6;
        var regen = new ItemEffectState
        {
            TickIntervalRounds = 7,
            RoundsUntilTick = 7,
            Modifiers =
            [
                new BuffModifier { Type = BuffModifierType.HealingOverTime, Target = "VIT", Value = 1 },
                new BuffModifier { Type = BuffModifierType.HealingOverTime, Target = "FAT", Value = 2 }
            ]
        };
        c.Vitality.Value = c.Vitality.BaseValue - 3;
        AddEffect(c, EffectType.ItemEffect, "Regen Implant", null, regen.Serialize());
        AddEffect(c, EffectType.CombatStance, "Parry Mode", null, CombatStanceBehavior.CreateParryModeState("Swords"));

        AssertSkipEqualsRounds(c, 400);
    }

    [TestMethod]
    public void AdvanceTime_DiesDuringTheSkip_DatedWhenItHappensAndStops()
    {
        var c = NewCharacter();
        c.Vitality.Value = 3;
        WoundBehavior.CreateCustomWound(c, _effects, "Torso", "Critical", null);
        var dice = DeterministicDiceRoller.WithFixed4dFPlus(10); // never passes out: only the wound matters

        var advance = c.AdvanceTime(Start + 3600, _effects, dice);

        Assert.IsTrue(c.IsDead);
        var death = advance.Events.Single(e => e.Outcome.Died);
        Assert.AreEqual(c.DiedAtGameTime, death.GameTimeSeconds);
        Assert.IsTrue(death.GameTimeSeconds < Start + 3600, "dated when it happened, not at the end of the skip");
        Assert.AreEqual(Start + 3600, c.CurrentGameTimeSeconds, "the dead's clock moves on");
    }

    [TestMethod]
    public void ProcessTimeSkip_Hour_VitalityRecoversAtTheHourMark()
    {
        var c = NewCharacter();
        c.Vitality.Value = c.Vitality.BaseValue - 2;

        c.ProcessTimeSkip(TimeEventType.EndOfHour, 1, _effects);

        // Start is 30 s before an hour mark: one mark in the hour
        Assert.AreEqual(c.Vitality.BaseValue - 1, c.Vitality.Value);
    }
}
