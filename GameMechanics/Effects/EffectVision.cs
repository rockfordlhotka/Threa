using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Threa.Dal.Dto;

namespace GameMechanics.Effects;

/// <summary>
/// What an effect does to sight (design/BATTLE_MAP.md "Darkness, invisibility and senses (stage 15)";
/// GAME_RULES_SPECIFICATION.md "Light and Darkness"): magical darkness round its character,
/// invisibility, and senses (low-light vision, darkvision, thermal sight, seeing invisible). The
/// <c>Vision</c> key of its behavior state (<see cref="EffectVisionDto"/>, meters), whatever the effect's
/// kind, read and written as a light is (<see cref="EffectLights"/>). The map reads a character's with
/// its token (<see cref="SceneTokenCharacterDto.Vision"/>, the same key).
/// </summary>
public static class EffectVision
{
    /// <summary>The key in an effect's behavior state.</summary>
    public const string Key = "Vision";

    /// <summary>The largest darkness or darkvision radius, in meters (the map's sight range is 100 m).</summary>
    public const double MaxMeters = 300;

    /// <summary>A common setting the GM picks from (then changes as they like), meters.</summary>
    public sealed record Preset(string Name, EffectVisionDto Vision);

    /// <summary>The settings the effect form and the item effect dialog offer, and the migration's templates use.</summary>
    public static IReadOnlyList<Preset> Presets { get; } =
    [
        new("Darkness", new EffectVisionDto { DarknessMeters = 4.5 }),
        new("Invisibility", new EffectVisionDto { Invisible = true }),
        new("Low-light vision", new EffectVisionDto { LowLight = true }),
        new("Darkvision", new EffectVisionDto { DarkvisionMeters = 18 }),
        new("Thermal sight", new EffectVisionDto { Thermal = true }),
        new("See invisible", new EffectVisionDto { SeeInvisible = true })
    ];

    /// <summary>
    /// What a behavior state does to sight (its <see cref="Key"/>), kept in bounds (<see cref="Normalize"/>);
    /// null when nothing (no key, nothing set, or a state that isn't a JSON object).
    /// </summary>
    public static EffectVisionDto? Of(string? behaviorState)
    {
        if (string.IsNullOrWhiteSpace(behaviorState) || !behaviorState.Contains(Key, StringComparison.Ordinal))
            return null;
        try
        {
            if (JsonNode.Parse(behaviorState) is not JsonObject state || state[Key] is not JsonObject vision)
                return null;
            var read = vision.Deserialize<EffectVisionDto>();
            return read == null ? null : Normalize(read) is { Any: true } normalized ? normalized : null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>What an effect does to sight now, or null.</summary>
    public static EffectVisionDto? Of(EffectRecord effect) => effect.IsActive ? Of(effect.BehaviorState) : null;

    /// <summary>
    /// What a character's active effects do to sight now (those not expired by its clock), as the map
    /// reads them with its token (<see cref="SceneTokenCharacterDto.Vision"/>).
    /// </summary>
    public static IReadOnlyList<EffectVisionDto> On(CharacterEdit character) =>
        character.Effects
            .Where(e => e.IsActive && !(e.ExpiresAtEpochSeconds is { } expires && expires <= character.CurrentGameTimeSeconds))
            .Select(Of).OfType<EffectVisionDto>().ToList();

    /// <summary>What stored effects do to sight (a character as stored, at its clock <paramref name="now"/>).</summary>
    public static IReadOnlyList<EffectVisionDto> On(IEnumerable<CharacterEffect> effects, long now) =>
        effects
            .Where(e => e.IsActive && !(e.ExpiresAtEpochSeconds is { } expires && expires <= now))
            .Select(e => Of(e.CustomProperties)).OfType<EffectVisionDto>().ToList();

    /// <summary>
    /// <paramref name="behaviorState"/> with its sight setting set to <paramref name="vision"/> (removed when
    /// null or doing nothing), every other key kept. A state that isn't a JSON object starts afresh; an
    /// empty result is null.
    /// </summary>
    public static string? With(string? behaviorState, EffectVisionDto? vision)
    {
        JsonObject state;
        try
        {
            state = string.IsNullOrWhiteSpace(behaviorState) ? [] : JsonNode.Parse(behaviorState) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            state = [];
        }
        state.Remove(Key);
        if (vision != null && Normalize(vision) is { Any: true } normalized)
            state[Key] = JsonSerializer.SerializeToNode(normalized);
        return state.Count == 0 ? null : state.ToJsonString();
    }

    /// <summary>A copy kept in bounds: radii 0 to <see cref="MaxMeters"/> (two decimals); a piercing flag only with a sense it applies to.</summary>
    public static EffectVisionDto Normalize(EffectVisionDto vision)
    {
        static double Radius(double value) => double.IsFinite(value) ? Math.Round(Math.Clamp(value, 0, MaxMeters), 2) : 0;
        var darkvision = Radius(vision.DarkvisionMeters);
        return new EffectVisionDto
        {
            DarknessMeters = Radius(vision.DarknessMeters),
            Invisible = vision.Invisible,
            LowLight = vision.LowLight,
            DarkvisionMeters = darkvision,
            Thermal = vision.Thermal,
            SeeInvisible = vision.SeeInvisible,
            PiercesDarkness = vision.PiercesDarkness && (darkvision > 0 || vision.Thermal)
        };
    }

    /// <summary>"darkness 4.5 m, invisible, darkvision 18 m (sees into magical darkness)" for the GM's summaries.</summary>
    public static string Describe(EffectVisionDto vision)
    {
        static string M(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        var parts = new List<string>();
        if (vision.DarknessMeters > 0)
            parts.Add($"magical darkness {M(vision.DarknessMeters)} m round");
        if (vision.Invisible)
            parts.Add("invisible");
        if (vision.LowLight)
            parts.Add("low-light vision");
        if (vision.DarkvisionMeters > 0)
            parts.Add($"darkvision {M(vision.DarkvisionMeters)} m");
        if (vision.Thermal)
            parts.Add("thermal sight");
        if (vision.SeeInvisible)
            parts.Add("sees invisible");
        if (vision.PiercesDarkness)
            parts.Add("its senses see into magical darkness");
        return string.Join(", ", parts);
    }
}
