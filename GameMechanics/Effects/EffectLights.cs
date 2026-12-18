using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Threa.Dal.Dto;

namespace GameMechanics.Effects;

/// <summary>
/// The light an effect gives (design/BATTLE_MAP.md "Carried lights: items and effects (stage 14)"): the
/// <c>Light</c> key of its behavior state (<see cref="EffectLightDto"/>, meters), whatever the effect's
/// kind, so a glowing spell, a GM effect and a torch's item effect are read the same way. The map reads
/// a character's lights with its token (<see cref="SceneTokenCharacterDto.Lights"/>, the same key).
/// </summary>
public static partial class EffectLights
{
    /// <summary>The key in an effect's behavior state.</summary>
    public const string Key = "Light";

    /// <summary>The largest radius a carried light may have, in meters.</summary>
    public const double MaxMeters = 300;

    public const string DefaultColor = "#FFCC66";

    /// <summary>A common light, radii in meters.</summary>
    public sealed record Preset(string Name, double Bright, double Dim, string Color, double Angle, bool Flicker);

    /// <summary>Lights the GM picks from in the effect form and the item effect dialog (then changes as they like).</summary>
    public static IReadOnlyList<Preset> Presets { get; } =
    [
        new("Torch", 3, 6, "#FFB45A", 360, true),
        new("Candle", 0.5, 1.5, "#FFC870", 360, true),
        new("Lantern", 4.5, 9, "#FFD27F", 360, false),
        new("Hooded lantern", 6, 12, "#FFD27F", 90, false),
        new("Flashlight", 12, 24, "#FFFFFF", 45, false),
        new("Glow", 2, 4, "#CFE8FF", 360, false)
    ];

    /// <summary>A preset as a light.</summary>
    public static EffectLightDto From(Preset preset) => new()
    {
        BrightMeters = preset.Bright, DimMeters = preset.Dim, Color = preset.Color, Angle = preset.Angle, Flicker = preset.Flicker
    };

    /// <summary>
    /// The light a behavior state gives (its <see cref="Key"/>), kept in bounds (<see cref="Normalize"/>);
    /// null when it gives none (no key, no radius, or a state that isn't a JSON object).
    /// </summary>
    public static EffectLightDto? Of(string? behaviorState)
    {
        if (string.IsNullOrWhiteSpace(behaviorState) || !behaviorState.Contains(Key, StringComparison.Ordinal))
            return null;
        try
        {
            if (JsonNode.Parse(behaviorState) is not JsonObject state || state[Key] is not JsonObject light)
                return null;
            var read = light.Deserialize<EffectLightDto>();
            return read is { GivesLight: true } ? Normalize(read) : null;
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

    /// <summary>The light an effect gives now, or null; a suppressed one gives none while suppressed (stage 11).</summary>
    public static EffectLightDto? Of(EffectRecord effect) => effect.IsActive && !effect.IsSuppressed ? Of(effect.BehaviorState) : null;

    /// <summary>
    /// The lights a character's active effects give now (those not expired by its clock), as the map
    /// reads them with its token (<see cref="SceneTokenCharacterDto.Lights"/>).
    /// </summary>
    public static IReadOnlyList<EffectLightDto> On(CharacterEdit character) =>
        character.Effects
            .Where(e => e.IsActive && !(e.ExpiresAtEpochSeconds is { } expires && expires <= character.CurrentGameTimeSeconds))
            .Select(Of).OfType<EffectLightDto>().ToList();

    /// <summary>
    /// The lights stored effects give (a character as stored, at its clock <paramref name="now"/>), suppressed
    /// ones out (design/POWERS.md "Built (stage 11)"): <paramref name="isSourceCutOff"/> says whether an outside
    /// source is cut off for the character now - its table's cut-off or its own (null: never, a character whose
    /// sources are all connected). The rule <see cref="Powers.PowerSuppression"/> computes in one place, the
    /// same the character's own read makes (<see cref="On(CharacterEdit)"/>), so the map and the sheet agree
    /// (review finding 3). An effect expired by the clock gives no light (as always).
    /// </summary>
    public static IReadOnlyList<EffectLightDto> On(IEnumerable<CharacterEffect> effects, long now,
        Func<string, bool>? isSourceCutOff = null)
    {
        var suppressed = Powers.PowerSuppression.Compute(
            effects.Select(e => new Powers.PowerSuppression.SuppressionRow(e.Id, e.IsActive,
                e.ExpiresAtEpochSeconds, EffectState.Deserialize(e.CustomProperties))).ToList(),
            now, isSourceCutOff ?? (_ => false));
        return effects
            .Where(e => e.IsActive && !(e.ExpiresAtEpochSeconds is { } expires && expires <= now))
            .Where(e => !suppressed.SuppressedIds.Contains(e.Id))
            .Select(e => Of(e.CustomProperties)).OfType<EffectLightDto>().ToList();
    }

    /// <summary>
    /// <paramref name="behaviorState"/> with its light set to <paramref name="light"/> (removed when null
    /// or giving none), every other key kept. A state that isn't a JSON object starts afresh; an empty
    /// result is null.
    /// </summary>
    public static string? With(string? behaviorState, EffectLightDto? light)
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
        if (light is { GivesLight: true })
            state[Key] = JsonSerializer.SerializeToNode(Normalize(light));
        return state.Count == 0 ? null : state.ToJsonString();
    }

    /// <summary>
    /// A copy kept in bounds: radii 0 to <see cref="MaxMeters"/> (dim at least bright), a <c>#RRGGBB</c>
    /// color, a cone 1° to 360° (0 or less: all round), a direction in [0, 360).
    /// </summary>
    public static EffectLightDto Normalize(EffectLightDto light)
    {
        static double Radius(double value) => double.IsFinite(value) ? Math.Round(Math.Clamp(value, 0, MaxMeters), 2) : 0;
        var bright = Radius(light.BrightMeters);
        var angle = double.IsFinite(light.Angle) ? light.Angle : 360;
        return new EffectLightDto
        {
            BrightMeters = bright,
            DimMeters = Math.Max(bright, Radius(light.DimMeters)),
            Color = HexColor().IsMatch(light.Color ?? string.Empty) ? light.Color!.ToUpperInvariant() : DefaultColor,
            Angle = angle <= 0 || angle >= 360 ? 360 : Math.Round(Math.Max(1, angle), 1),
            Direction = Math.Round(GameMechanics.Map.MapFacing.Normalize(light.Direction), 1) % 360,
            Flicker = light.Flicker
        };
    }

    /// <summary>"6/12 m, 45° cone, flickers" for the GM's summaries.</summary>
    public static string Describe(EffectLightDto light)
    {
        static string M(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        var parts = new List<string> { $"light {M(light.BrightMeters)}/{M(light.DimMeters)} m" };
        if (light.Angle < 360)
            parts.Add(light.Direction == 0 ? $"{M(light.Angle)}° cone ahead" : $"{M(light.Angle)}° cone at {M(light.Direction)}°");
        if (light.Flicker)
            parts.Add("flickers");
        return string.Join(", ", parts);
    }

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex HexColor();
}
