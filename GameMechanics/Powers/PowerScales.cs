using System;
using GameMechanics.Combat;
using GameMechanics.Reference;
using Threa.Dal.Dto;

namespace GameMechanics.Powers;

/// <summary>A power's outcome read on its RV scale: the value and the RVr word ("RVe 3, Good").</summary>
/// <param name="Scale">The scale read.</param>
/// <param name="Value">Its value at the SV (for RVr, the SV itself).</param>
/// <param name="Rating">The RVr word at the SV (Fair, Good, Great, Superb...).</param>
public sealed record ScaleReading(PowerScale Scale, int Value, string Rating)
{
    /// <summary>"RVe 3 (Good)", or "RVr Good".</summary>
    public string Text => Scale == PowerScale.RVr ? $"RVr {Rating}" : $"{Scale} {Value} ({Rating})";
}

/// <summary>A bad failure's AV penalty on the caster (Rocky's RV chart): AV and rounds; none when AV is 0.</summary>
public sealed record ScaleFailurePenalty(int AttackPenalty, int Rounds)
{
    public static readonly ScaleFailurePenalty None = new(0, 0);

    /// <summary>"-2 AV for 2 rounds".</summary>
    public string Text => $"{AttackPenalty} AV for {Rounds} round{(Rounds == 1 ? "" : "s")}";
}

/// <summary>
/// Reading a power's RV scale (design/POWERS.md stage 5d, decisions 42 and 45): the numbers are Rocky's "RV values" chart,
/// <see cref="ResultValues"/>.
/// </summary>
public static class PowerScales
{
    /// <summary>The scale's name in the skill editor.</summary>
    public static string Label(PowerScale scale) => scale switch
    {
        PowerScale.None => "(none: SV like a weapon)",
        PowerScale.RVr => "RVr: a rating, reported",
        PowerScale.RVs => "RVs: damage SV",
        PowerScale.RVa => "RVa: an armor value, reported",
        PowerScale.RVe => "RVe: duration times, healing, amounts",
        PowerScale.RVx => "RVx: duration times, sizes (exponential)",
        _ => scale.ToString()
    };

    /// <summary><paramref name="scale"/> read at <paramref name="sv"/>; null for <see cref="PowerScale.None"/>.</summary>
    public static ScaleReading? Read(PowerScale scale, int sv)
    {
        if (scale == PowerScale.None)
            return null;
        var row = ResultValues.GetResult(sv);
        int value = scale switch
        {
            PowerScale.RVs => row.RVs,
            PowerScale.RVa => row.RVa,
            PowerScale.RVe => row.RVe,
            PowerScale.RVx => row.RVx,
            _ => sv
        };
        return new ScaleReading(scale, value, row.RVr);
    }

    /// <summary>
    /// The damage SV a hit at <paramref name="sv"/> deals before its damage bonus: RVs for a power that reads RVs
    /// (decision 61, "damage RVs + 3"), else the SV (like a weapon's).
    /// </summary>
    public static int DamageSV(PowerScale scale, int sv) =>
        scale == PowerScale.RVs ? ResultValues.GetResult(sv).RVs : sv;

    /// <summary>
    /// How many times its template's duration a timed effect lasts: RVe or RVx at <paramref name="sv"/> (at least 1), else 1.
    /// </summary>
    public static int DurationTimes(PowerScale scale, int sv) => scale switch
    {
        PowerScale.RVe => Math.Max(1, ResultValues.GetResult(sv).RVe),
        PowerScale.RVx => Math.Max(1, ResultValues.GetResult(sv).RVx),
        _ => 1
    };

    /// <summary>Whether healing at once reads the scale (RVe) instead of the healing table.</summary>
    public static bool HealsByScale(PowerScale scale) => scale == PowerScale.RVe;

    /// <summary>Whether the reading is reported for the GM (the app applies RVs to damage, RVe/RVx to a timed effect or
    /// RVe to healing itself; anything else, and a scale with nothing of its own to apply it to, is told).</summary>
    public static bool Reported(PowerSettings power)
    {
        // A sustained effect lasts while it is sustained: nothing to time by the scale
        var timesAnEffect = power.Outcome.EffectTemplateId != null && power.Lasting.Kind != PowerLastingKind.Sustained;
        return power.Outcome.Scale switch
        {
            PowerScale.None => false,
            PowerScale.RVs => string.IsNullOrWhiteSpace(power.Outcome.DamageType),
            PowerScale.RVe => !timesAnEffect && power.Outcome.Healing != PowerHealing.AtOnceBySV,
            PowerScale.RVx => !timesAnEffect,
            _ => true
        };
    }

    /// <summary>The reading told for the GM at <paramref name="sv"/> ("RVr Good"), or null when the app applies it itself
    /// (<see cref="Reported"/>) or the power reads no scale.</summary>
    public static string? ReportedText(PowerSettings power, int sv) =>
        Reported(power) && Read(power.Outcome.Scale, sv) is { } reading ? reading.Text : null;

    /// <summary>
    /// A failed cast's AV penalty on the caster at <paramref name="rv"/> (decision 42), from the power's scale (RVs when it
    /// names none): RVs and RVa are the Physicality check's table; RVe and RVx -1 AV for a round at -4 and -5, -2 AV for a
    /// round at -6 and -7, -2 AV for 2 rounds at -8 and -9, -3 AV for 3 rounds at -10 and worse. RVr carries none.
    /// </summary>
    public static ScaleFailurePenalty FailurePenalty(PowerScale scale, int rv)
    {
        if (rv >= 0 || scale == PowerScale.RVr)
            return ScaleFailurePenalty.None;
        if (scale is PowerScale.RVe or PowerScale.RVx)
            return rv switch
            {
                <= -10 => new(-3, 3),
                <= -8 => new(-2, 2),
                <= -6 => new(-2, 1),
                <= -4 => new(-1, 1),
                _ => ScaleFailurePenalty.None
            };
        var physicality = CombatResultTables.GetPhysicalityBonus(rv);
        return physicality.AttackerAVPenalty < 0 && physicality.PenaltyDurationRounds > 0
            ? new(physicality.AttackerAVPenalty, physicality.PenaltyDurationRounds)
            : ScaleFailurePenalty.None;
    }
}
