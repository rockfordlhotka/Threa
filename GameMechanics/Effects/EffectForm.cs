using System;
using System.Collections.Generic;
using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics.Effects;

/// <summary>How the GM's effect form gives a duration.</summary>
public enum EffectFormDuration
{
    Permanent,
    Rounds,
    Minutes,
    Hours,
    Days
}

/// <summary>
/// The values of the GM's effect form, for an effect on a character (<c>EffectFormModal</c>) and for a
/// template in the effect library (<c>EffectTemplateEditModal</c>): name, type, description,
/// duration, the next effect, and the <see cref="EffectState"/> settings (AS, attribute and skill
/// modifiers, damage and healing per tick, the light it gives). What the form doesn't show is carried through untouched:
/// the rest of the stored behavior state (<see cref="BaseState"/>, merged by
/// <see cref="EffectState.ApplyFormSettings"/>) and a template's icon, color and tags.
/// </summary>
public sealed class EffectForm
{
    public const int MinNameLength = 2;

    public string Name { get; set; } = string.Empty;

    /// <summary>The effect's type. Another type than the one loaded drops <see cref="BaseState"/>: a
    /// template's behavior tags and state belong to what it was, not to the effect the GM makes of it.</summary>
    public EffectType EffectType
    {
        get => _effectType;
        set
        {
            if (value != _effectType)
                BaseState = null;
            _effectType = value;
        }
    }
    private EffectType _effectType = EffectType.Buff;
    public string Description { get; set; } = string.Empty;
    public EffectFormDuration DurationUnit { get; set; } = EffectFormDuration.Rounds;
    public int DurationValue { get; set; } = 5;
    public int ASModifier { get; set; }
    public Dictionary<string, int> AttributeModifiers { get; } = [];
    public Dictionary<string, int> SkillModifiers { get; } = [];
    public int FatDamagePerTick { get; set; }
    public int VitDamagePerTick { get; set; }
    public int FatHealingPerTick { get; set; }
    public int VitHealingPerTick { get; set; }

    /// <summary>The light the effect gives its character (stage 14: a glowing spell; meters), or null.</summary>
    public EffectLightDto? Light { get; set; }

    /// <summary>What the effect does to sight (stage 15: darkness, invisibility, senses; meters), or null.</summary>
    public EffectVisionDto? Vision { get; set; }

    /// <summary>The casting requirements it blocks (<see cref="Powers.PowerRequirementNames"/>: gagged blocks vocals).</summary>
    public HashSet<string> BlocksRequirements { get; } = new(StringComparer.Ordinal);

    /// <summary>The tags it suppresses on its character (<see cref="Powers.PowerTags"/>: an anti-magic
    /// condition's <c>magical</c>); a suppressed tag's powers can't be activated and their effects pause
    /// (stage 11).</summary>
    public HashSet<string> Suppresses { get; } = new(StringComparer.Ordinal);

    /// <summary>What starts when the effect runs its course (null: nothing; a permanent effect never does).</summary>
    public NextEffect? NextEffect { get; set; }

    /// <summary>The behavior state the form was loaded from (null: none); its keys the form doesn't set are kept.</summary>
    public string? BaseState { get; set; }

    /// <summary>A template's icon, color and tags (not on the form; kept).</summary>
    public string? IconName { get; set; }
    public string? Color { get; set; }
    public string? Tags { get; set; }

    /// <summary>
    /// The battle map effect played at the character's token when the effect is put on them (stage 25:
    /// a template's, <see cref="Map.MapEffectNames.AtAPoint"/>; filled in from a template applied, and
    /// played when the effect form adds the effect), or null for none.
    /// </summary>
    public string? MapEffect { get; set; }

    /// <summary>The map effect's color, CSS hex (null: the effect's own).</summary>
    public string? MapEffectColor { get; set; }

    /// <summary>The effect types the GM picks from (wounds, stances and concentration are made by the game).</summary>
    public static IReadOnlyList<EffectType> PickableTypes { get; } =
    [
        EffectType.Buff, EffectType.Debuff, EffectType.Condition, EffectType.Poison, EffectType.Disease,
        EffectType.SpellEffect, EffectType.Drug, EffectType.ItemEffect, EffectType.Environmental
    ];

    public bool IsValid => Name.Trim().Length >= MinNameLength;

    /// <summary>Whether any modifier or tick setting is set (the form opens its advanced part).</summary>
    public bool HasAdvanced =>
        ASModifier != 0 || AttributeModifiers.Count > 0 || SkillModifiers.Count > 0
        || FatDamagePerTick > 0 || VitDamagePerTick > 0 || FatHealingPerTick > 0 || VitHealingPerTick > 0;

    /// <summary>The duration in game seconds (null: permanent).</summary>
    public long? DurationSeconds => DurationUnit switch
    {
        EffectFormDuration.Rounds => DurationValue * (long)GameRules.SecondsPerRound,
        EffectFormDuration.Minutes => DurationValue * (long)GameRules.SecondsPerMinute,
        EffectFormDuration.Hours => DurationValue * (long)GameRules.SecondsPerHour,
        EffectFormDuration.Days => DurationValue * (long)GameRules.SecondsPerDay,
        _ => null
    };

    /// <summary>The form's <see cref="EffectState"/> settings.</summary>
    public EffectState Settings() => new()
    {
        Description = string.IsNullOrWhiteSpace(Description) ? null : Description,
        ASModifier = ASModifier != 0 ? ASModifier : null,
        AttributeModifiers = AttributeModifiers.Count > 0 ? new Dictionary<string, int>(AttributeModifiers) : null,
        SkillModifiers = SkillModifiers.Count > 0 ? new Dictionary<string, int>(SkillModifiers) : null,
        FatDamagePerTick = FatDamagePerTick > 0 ? FatDamagePerTick : null,
        VitDamagePerTick = VitDamagePerTick > 0 ? VitDamagePerTick : null,
        FatHealingPerTick = FatHealingPerTick > 0 ? FatHealingPerTick : null,
        VitHealingPerTick = VitHealingPerTick > 0 ? VitHealingPerTick : null,
        Light = Light is { GivesLight: true } light ? EffectLights.Normalize(light) : null,
        Vision = Vision != null && EffectVision.Normalize(Vision) is { Any: true } vision ? vision : null,
        BlocksRequirements = Powers.PowerRequirementNames.Clean(BlocksRequirements),
        Suppresses = Powers.PowerTags.Clean(Suppresses)
    };

    /// <summary>The behavior state to store: <see cref="BaseState"/> with the form's settings in it.</summary>
    public string BehaviorState() => EffectState.ApplyFormSettings(BaseState, Settings());

    /// <summary>The next effect to store (none for a permanent effect: it never runs its course).</summary>
    public NextEffect? NextEffectToStore => DurationSeconds.HasValue ? NextEffect : null;

    /// <summary>A form showing an effect on a character, to change it.</summary>
    public static EffectForm FromRecord(EffectRecord effect)
    {
        var state = EffectState.Deserialize(effect.BehaviorState);
        var form = new EffectForm
        {
            Name = effect.Name,
            EffectType = effect.EffectType,
            Description = effect.Description ?? state.Description ?? string.Empty,
            BaseState = effect.BehaviorState,
            NextEffect = effect.NextEffect
        };
        if (effect.ExpiresAtEpochSeconds is { } expires && effect.CreatedAtEpochSeconds is { } created)
            form.SetDurationSeconds(expires - created);
        else
            form.DurationUnit = EffectFormDuration.Permanent;
        form.LoadSettings(state);
        return form;
    }

    /// <summary>A form showing a template, to change it.</summary>
    public static EffectForm FromTemplate(EffectTemplate template)
    {
        var form = new EffectForm();
        form.ApplyTemplate(template);
        return form;
    }

    /// <summary>Fills the form from a template (the effect form's "Choose from templates"), its behavior state included.</summary>
    public void ApplyTemplate(EffectTemplate template)
    {
        Name = template.Name;
        EffectType = template.EffectType;
        Description = template.Description ?? string.Empty;
        IconName = template.IconName;
        Color = template.Color;
        Tags = template.Tags;
        BaseState = template.StateJson;
        NextEffect = template.NextEffect;
        MapEffect = template.MapEffect;
        MapEffectColor = template.MapEffectColor;
        var value = template.DefaultDurationValue ?? 0;
        (DurationUnit, DurationValue) = template.DurationType switch
        {
            DurationType.Rounds => (EffectFormDuration.Rounds, value),
            DurationType.Minutes => (EffectFormDuration.Minutes, value),
            DurationType.Hours => (EffectFormDuration.Hours, value),
            DurationType.Days => (EffectFormDuration.Days, value),
            DurationType.Weeks => (EffectFormDuration.Days, value * 7),
            _ => (EffectFormDuration.Permanent, 0)
        };
        // A template without a positive amount lasts until removed
        if (DurationUnit != EffectFormDuration.Permanent && DurationValue <= 0)
            DurationUnit = EffectFormDuration.Permanent;
        if (DurationUnit == EffectFormDuration.Permanent)
            DurationValue = 5;
        LoadSettings(template.State);
    }

    /// <summary>The form as a template (<paramref name="id"/> 0: a new one).</summary>
    public EffectTemplateDto ToTemplateDto(int id = 0)
    {
        var (type, value) = DurationUnit switch
        {
            EffectFormDuration.Rounds => (DurationType.Rounds, (int?)DurationValue),
            EffectFormDuration.Minutes => (DurationType.Minutes, DurationValue),
            EffectFormDuration.Hours => (DurationType.Hours, DurationValue),
            EffectFormDuration.Days => (DurationType.Days, DurationValue),
            _ => (DurationType.Permanent, null)
        };
        return new EffectTemplateDto
        {
            Id = id,
            Name = Name.Trim(),
            EffectType = EffectType,
            Description = Description,
            IconName = IconName,
            Color = Color,
            DefaultDurationValue = value,
            DurationType = type,
            StateJson = BehaviorState(),
            NextEffect = NextEffectToStore,
            MapEffect = MapEffect,
            MapEffectColor = MapEffect == null ? null : MapEffectColor,
            Tags = Tags ?? string.Empty,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };
    }

    private void LoadSettings(EffectState state)
    {
        ASModifier = state.ASModifier ?? 0;
        AttributeModifiers.Clear();
        foreach (var (key, value) in state.AttributeModifiers ?? [])
            AttributeModifiers[key] = value;
        SkillModifiers.Clear();
        foreach (var (key, value) in state.SkillModifiers ?? [])
            SkillModifiers[key] = value;
        FatDamagePerTick = state.FatDamagePerTick ?? 0;
        VitDamagePerTick = state.VitDamagePerTick ?? 0;
        FatHealingPerTick = state.FatHealingPerTick ?? 0;
        VitHealingPerTick = state.VitHealingPerTick ?? 0;
        Light = state.Light is { GivesLight: true } light ? EffectLights.Normalize(light) : null;
        Vision = state.Vision != null && EffectVision.Normalize(state.Vision) is { Any: true } vision ? vision : null;
        BlocksRequirements.Clear();
        foreach (var blocked in Powers.PowerRequirementNames.Clean(state.BlocksRequirements) ?? [])
            BlocksRequirements.Add(blocked);
        Suppresses.Clear();
        foreach (var tag in Powers.PowerTags.Clean(state.Suppresses) ?? [])
            Suppresses.Add(tag);
    }

    private void SetDurationSeconds(long seconds)
    {
        (DurationUnit, DurationValue) = seconds switch
        {
            >= GameRules.SecondsPerDay when seconds % GameRules.SecondsPerDay == 0 => (EffectFormDuration.Days, (int)(seconds / GameRules.SecondsPerDay)),
            >= GameRules.SecondsPerHour when seconds % GameRules.SecondsPerHour == 0 => (EffectFormDuration.Hours, (int)(seconds / GameRules.SecondsPerHour)),
            >= GameRules.SecondsPerMinute when seconds % GameRules.SecondsPerMinute == 0 => (EffectFormDuration.Minutes, (int)(seconds / GameRules.SecondsPerMinute)),
            _ => (EffectFormDuration.Rounds, Math.Max(1, (int)(seconds / GameRules.SecondsPerRound)))
        };
    }
}
