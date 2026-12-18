using System;
using System.Collections.Generic;
using System.Linq;
using GameMechanics.Effects;
using Threa.Dal.Dto;

namespace GameMechanics.Powers;

/// <summary>
/// The names of a full casting's requirements besides its time (design/POWERS.md decision 36), as an effect blocks
/// them (<see cref="EffectState.BlocksRequirements"/>).
/// </summary>
public static class PowerRequirementNames
{
    public const string Gestures = "gestures";
    public const string Vocals = "vocals";
    public const string Components = "components";

    public static IReadOnlyList<string> All { get; } = [Gestures, Vocals, Components];

    /// <summary>The known names among <paramref name="names"/>, in order, once each; null for none.</summary>
    public static List<string>? Clean(IEnumerable<string>? names)
    {
        var known = All.Where(n => names?.Contains(n, StringComparer.OrdinalIgnoreCase) == true).ToList();
        return known.Count > 0 ? known : null;
    }
}

/// <summary>
/// A cast's action options (design/POWERS.md "Action options", decisions 36, 37 and 39): skip gestures, vocals or
/// components, or come down the time ladder (n rounds → n-1 ... → a full round → one action), each +1 TV. A higher TV
/// means a lower SV, so a quick, silent cast is a weaker one; the existing math prices it. With no gestures and no vocals
/// a cast is subtle: the table's log doesn't name the caster.
/// </summary>
public static class PowerOptions
{
    /// <summary>The TV each option adds (decisions 36 and 37).</summary>
    public const int TVPerOption = GameRules.PowerOptionTV;

    /// <summary>The power's requirements, as its settings have them.</summary>
    public static bool HasGestures(PowerSettings power) => power.Requirements?.Gestures == true;

    public static bool HasVocals(PowerSettings power) => power.Requirements?.Vocals == true;

    public static bool HasComponents(PowerSettings power) =>
        power.Requirements?.Components?.Any(c => c.ItemTemplateId > 0 && c.Quantity > 0) == true;

    /// <summary>The components a full casting uses up: quantity by item template.</summary>
    public static IReadOnlyDictionary<int, int> Components(PowerSettings power) =>
        (power.Requirements?.Components ?? [])
            .Where(c => c.ItemTemplateId > 0 && c.Quantity > 0)
            .GroupBy(c => c.ItemTemplateId)
            .ToDictionary(g => g.Key, g => g.Sum(c => c.Quantity));

    /// <summary>The TV the request's options add: each skip of a requirement the power has, each step down the ladder.</summary>
    public static int ExtraTV(PowerSettings power, CastRequest request) =>
        TVPerOption * ((request.SkipGestures && HasGestures(power) ? 1 : 0)
                       + (request.SkipVocals && HasVocals(power) ? 1 : 0)
                       + (request.SkipComponents && HasComponents(power) ? 1 : 0)
                       + Math.Max(0, request.FasterSteps));

    /// <summary>The rounds casting takes after <paramref name="steps"/> steps down the ladder (0: one action).</summary>
    public static int RoundsWith(CastablePower power, int steps) => Math.Max(0, power.TakesRounds - Math.Max(0, steps));

    /// <summary>
    /// Whether the cast is subtle (decision 39): the caster skipped the power's gestures and vocals, so none are made. A
    /// power with neither to begin with isn't subtle by that: what else gives it away is the GM's call.
    /// </summary>
    public static bool IsSubtle(PowerSettings power, CastRequest request) =>
        (HasGestures(power) || HasVocals(power))
        && (!HasGestures(power) || request.SkipGestures) && (!HasVocals(power) || request.SkipVocals);

    /// <summary>
    /// The requirements <paramref name="character"/>'s active effects block, each with the name of an effect that
    /// blocks it (<see cref="EffectState.BlocksRequirements"/>); a suppressed effect blocks nothing while suppressed
    /// (stage 11).
    /// </summary>
    public static IReadOnlyDictionary<string, string> Blocked(CharacterEdit character)
    {
        var blocked = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var effect in character.Effects.Where(e => e.IsActive && !e.IsSuppressed))
            foreach (var name in PowerRequirementNames.Clean(EffectState.Deserialize(effect.BehaviorState).BlocksRequirements) ?? [])
                blocked.TryAdd(name, effect.Name);
        return blocked;
    }

    /// <summary>
    /// Why the request's options can't be, or null: a step past the ladder, options on a power with no roll, a
    /// requirement the caster's effects block that isn't skipped, or components not to hand that aren't skipped.
    /// </summary>
    /// <param name="componentsOnHand">The caster's items that can be used up, count by item template; null when not
    /// known (a page), so components aren't checked.</param>
    /// <param name="nameOf">An item template's name, for the message.</param>
    public static string? Refusal(CharacterEdit caster, CastablePower power, CastRequest request,
        IReadOnlyDictionary<int, int>? componentsOnHand = null, Func<int, string>? nameOf = null)
    {
        var settings = power.Power;
        if (request.FasterSteps < 0 || request.FasterSteps > power.TakesRounds)
            return power.TakesRounds == 0
                ? $"{power.Name} already takes one action: it can't be cast faster."
                : $"{power.Name} can come down at most {power.TakesRounds} step{(power.TakesRounds == 1 ? "" : "s")} to one action.";
        // With no roll a skip costs nothing (there's no TV to raise), but casting faster isn't free
        if (settings.Check.Kind == PowerCheckKind.None && request.FasterSteps > 0)
            return $"{power.Name} has no roll to make harder: it can't be cast faster.";

        var blocked = Blocked(caster);
        if (HasGestures(settings) && !request.SkipGestures && blocked.TryGetValue(PowerRequirementNames.Gestures, out var noHands))
            return $"{caster.Name} can't make gestures ({noHands}): skip them (+{TVPerOption} TV).";
        if (HasVocals(settings) && !request.SkipVocals && blocked.TryGetValue(PowerRequirementNames.Vocals, out var noVoice))
            return $"{caster.Name} can't speak the words ({noVoice}): skip the vocals (+{TVPerOption} TV).";
        if (HasComponents(settings) && !request.SkipComponents)
        {
            if (blocked.TryGetValue(PowerRequirementNames.Components, out var noComponents))
                return $"{caster.Name} can't use components ({noComponents}): skip them (+{TVPerOption} TV).";
            if (componentsOnHand != null && MissingComponents(settings, componentsOnHand, nameOf) is { } missing)
                return $"{caster.Name} doesn't have {missing} to hand: skip the components (+{TVPerOption} TV).";
        }
        return null;
    }

    /// <summary>The components short (by item template id, how many more are needed), in words, or null when all are there.</summary>
    public static string? MissingComponents(PowerSettings power, IReadOnlyDictionary<int, int> onHand,
        Func<int, string>? nameOf = null)
    {
        var short_ = Components(power)
            .Where(c => onHand.GetValueOrDefault(c.Key) < c.Value)
            .Select(c => $"{c.Value} {nameOf?.Invoke(c.Key) ?? $"item #{c.Key}"}")
            .ToList();
        return short_.Count == 0 ? null : string.Join(", ", short_);
    }

    /// <summary>The options chosen, in words, for the message: "skipping vocals, a step faster".</summary>
    public static string? Describe(PowerSettings power, CastRequest request)
    {
        var parts = new List<string>();
        if (request.SkipGestures && HasGestures(power))
            parts.Add("no gestures");
        if (request.SkipVocals && HasVocals(power))
            parts.Add("no vocals");
        if (request.SkipComponents && HasComponents(power))
            parts.Add("no components");
        if (request.FasterSteps > 0)
            parts.Add(request.FasterSteps == 1 ? "a step faster" : $"{request.FasterSteps} steps faster");
        return parts.Count == 0 ? null : $"{string.Join(", ", parts)} (+{ExtraTV(power, request)} TV)";
    }
}
