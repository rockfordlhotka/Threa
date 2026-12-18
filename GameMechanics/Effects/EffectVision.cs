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

    /// <summary>The largest darkness or darkvision radius, in meters.</summary>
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
        new("See invisible", new EffectVisionDto { SeeInvisible = true }),
        // Far sight (design/BATTLE_MAP.md "Far sight"; Rocky 2026-12-07's defaults, to confirm)
        new("Binoculars", FarSight(7, 30, 1.5)),
        new("Spyglass", FarSight(10, 15, 1.5)),
        new("Scope", FarSight(4, 10, 1.2)),
        new("Far sight", FarSight(10, 360, 1, ignoresFog: true))
    ];

    /// <summary>The most a far sight magnifies, and the most it multiplies the scene's visibility by.</summary>
    public const double MaxMagnification = 100;

    // A far-sight setting: magnification, cone width, how far the scene's visibility reaches in the cone
    private static EffectVisionDto FarSight(double magnification, double angle, double fogReach, bool ignoresFog = false) => new()
    {
        FarSightMagnification = magnification,
        FarSightAngle = angle,
        FarSightFogReach = fogReach,
        FarSightIgnoresFog = ignoresFog
    };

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

    /// <summary>What an effect does to sight now, or null; a suppressed one does nothing while suppressed (stage 11).</summary>
    public static EffectVisionDto? Of(EffectRecord effect) => effect.IsActive && !effect.IsSuppressed ? Of(effect.BehaviorState) : null;

    /// <summary>
    /// What a character's active effects do to sight now (those not expired by its clock), as the map
    /// reads them with its token (<see cref="SceneTokenCharacterDto.Vision"/>).
    /// </summary>
    public static IReadOnlyList<EffectVisionDto> On(CharacterEdit character) =>
        character.Effects
            .Where(e => e.IsActive && !(e.ExpiresAtEpochSeconds is { } expires && expires <= character.CurrentGameTimeSeconds))
            .Select(Of).OfType<EffectVisionDto>().ToList();

    /// <summary>
    /// What stored effects do to sight (a character as stored, at its clock <paramref name="now"/>), suppressed
    /// ones out (design/POWERS.md "Built (stage 11)"): <paramref name="isSourceCutOff"/> says whether an outside
    /// source is cut off for the character now - its table's cut-off or its own (null: never, a character whose
    /// sources are all connected). The rule <see cref="Powers.PowerSuppression"/> computes in one place, the
    /// same the character's own read makes (<see cref="On(CharacterEdit)"/>), so the map and the sheet agree
    /// (review finding 3). An effect expired by the clock does nothing to sight (as always).
    /// </summary>
    public static IReadOnlyList<EffectVisionDto> On(IEnumerable<CharacterEffect> effects, long now,
        Func<string, bool>? isSourceCutOff = null)
    {
        var suppressed = Powers.PowerSuppression.Compute(
            effects.Select(e => new Powers.PowerSuppression.SuppressionRow(e.Id, e.IsActive,
                e.ExpiresAtEpochSeconds, EffectState.Deserialize(e.CustomProperties))).ToList(),
            now, isSourceCutOff ?? (_ => false));
        return effects
            .Where(e => e.IsActive && !(e.ExpiresAtEpochSeconds is { } expires && expires <= now))
            .Where(e => !suppressed.SuppressedIds.Contains(e.Id))
            .Select(e => Of(e.CustomProperties)).OfType<EffectVisionDto>().ToList();
    }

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

    /// <summary>
    /// A copy kept in bounds: radii 0 to <see cref="MaxMeters"/> (two decimals); a piercing flag only with a
    /// sense it applies to; far sight (when its magnification is set) magnifying 1 to <see cref="MaxMagnification"/>,
    /// a cone of 1° to 360° (0: all round), a direction in [0, 360) (0 all round), a fog reach of 1 to
    /// <see cref="MaxMagnification"/> (0: 1); without far sight its other settings are cleared.
    /// </summary>
    public static EffectVisionDto Normalize(EffectVisionDto vision)
    {
        static double Radius(double value) => double.IsFinite(value) ? Math.Round(Math.Clamp(value, 0, MaxMeters), 2) : 0;
        static double Times(double value) => double.IsFinite(value) && value > 0 ? Math.Round(Math.Clamp(value, 1, MaxMagnification), 2) : 1;
        var darkvision = Radius(vision.DarkvisionMeters);
        var far = double.IsFinite(vision.FarSightMagnification) && vision.FarSightMagnification > 0;
        var angle = double.IsFinite(vision.FarSightAngle) && vision.FarSightAngle > 0 ? Math.Round(Math.Clamp(vision.FarSightAngle, 1, 360), 2) : 360;
        var direction = Math.Round(Map.MapFacing.Normalize(vision.FarSightDirection), 2);
        return new EffectVisionDto
        {
            FarSightMagnification = far ? Times(vision.FarSightMagnification) : 0,
            FarSightAngle = far ? angle : 0,
            FarSightDirection = far && angle < 360 && direction < 360 ? direction : 0,
            FarSightFogReach = far ? Times(vision.FarSightFogReach) : 0,
            FarSightIgnoresFog = far && vision.FarSightIgnoresFog,
            FarSightGathersLight = far && vision.FarSightGathersLight,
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
        if (vision.HasFarSight)
            parts.Add(DescribeFarSight(vision));
        return string.Join(", ", parts);
    }

    /// <summary>"far sight ×7 in a 30° cone, fog reach ×1.5" for the GM's summaries.</summary>
    public static string DescribeFarSight(EffectVisionDto vision)
    {
        static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        var text = $"far sight ×{N(vision.FarSightMagnification)}";
        text += vision.FarSightAngle is > 0 and < 360
            ? $" in a {N(vision.FarSightAngle)}° cone" + (vision.FarSightDirection > 0 ? $" {N(vision.FarSightDirection)}° from facing" : "")
            : " all round";
        if (vision.FarSightIgnoresFog)
            text += ", sees through fog";
        else if (vision.FarSightFogReach > 1)
            text += $", fog reach ×{N(vision.FarSightFogReach)}";
        if (vision.FarSightGathersLight)
            text += ", gathers light";
        return text;
    }
}
