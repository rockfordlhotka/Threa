using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics.Effects;

/// <summary>
/// Words for a next effect (design/EFFECTS_SYSTEM.md "When an Effect Ends: the Next Effect"), as
/// the GM's forms and the effect lists show it: "Stim Crash (Debuff, 1 round), then Stim
/// Comedown (Debuff, 30 rounds)".
/// </summary>
public static class NextEffectText
{
    /// <summary>The chain starting at <paramref name="next"/>, in order; empty for none.</summary>
    public static string Describe(NextEffect? next) =>
        next == null ? string.Empty : string.Join(", then ", next.Chain().Select(One));

    private static string One(NextEffect effect) => $"{effect.Name} ({effect.EffectType}, {Duration(effect.DurationSeconds)})";

    /// <summary>A duration in game seconds in words ("1 round", "10 minutes", "until removed").</summary>
    public static string Duration(long? seconds)
    {
        if (seconds is not long s || s <= 0)
            return "until removed";
        if (s % 86400 == 0)
            return Plural(s / 86400, "day");
        if (s % 3600 == 0)
            return Plural(s / 3600, "hour");
        if (s % GameRules.SecondsPerMinute == 0)
            return Plural(s / GameRules.SecondsPerMinute, "minute");
        return Plural((s + GameRules.SecondsPerRound - 1) / GameRules.SecondsPerRound, "round");
    }

    private static string Plural(long n, string unit) => n == 1 ? $"1 {unit}" : $"{n} {unit}s";
}
