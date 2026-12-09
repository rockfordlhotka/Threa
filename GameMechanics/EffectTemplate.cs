using Csla;
using GameMechanics.Effects;
using System;
using System.Threading.Tasks;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics;

/// <summary>
/// Read-only CSLA business object representing an effect template.
/// Effect templates define reusable effect configurations that GMs can apply to characters.
/// </summary>
[Serializable]
public class EffectTemplate : ReadOnlyBase<EffectTemplate>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        // The template library: signed-in callers read it; it's changed with EffectTemplateCreator/Deleter (staff)
        Csla.Rules.BusinessRules.AddRule(typeof(EffectTemplate), new GameMechanics.Security.IsSignedInRule(Csla.Rules.AuthorizationActions.GetObject));
    }

    #region Properties

    public static readonly PropertyInfo<int> IdProperty = RegisterProperty<int>(nameof(Id));
    /// <summary>
    /// Template ID (primary key).
    /// </summary>
    public int Id
    {
        get => GetProperty(IdProperty);
        private set => LoadProperty(IdProperty, value);
    }

    public static readonly PropertyInfo<string> NameProperty = RegisterProperty<string>(nameof(Name));
    /// <summary>
    /// Template name (e.g., "Stunned", "Blessed", "Poisoned").
    /// </summary>
    public string Name
    {
        get => GetProperty(NameProperty);
        private set => LoadProperty(NameProperty, value);
    }

    public static readonly PropertyInfo<EffectType> EffectTypeProperty = RegisterProperty<EffectType>(nameof(EffectType));
    /// <summary>
    /// Effect category (Buff, Debuff, Condition, Poison, etc.).
    /// </summary>
    public EffectType EffectType
    {
        get => GetProperty(EffectTypeProperty);
        private set => LoadProperty(EffectTypeProperty, value);
    }

    public static readonly PropertyInfo<string?> DescriptionProperty = RegisterProperty<string?>(nameof(Description));
    /// <summary>
    /// What this effect does.
    /// </summary>
    public string? Description
    {
        get => GetProperty(DescriptionProperty);
        private set => LoadProperty(DescriptionProperty, value);
    }

    public static readonly PropertyInfo<string?> IconNameProperty = RegisterProperty<string?>(nameof(IconName));
    /// <summary>
    /// Icon identifier for display.
    /// </summary>
    public string? IconName
    {
        get => GetProperty(IconNameProperty);
        private set => LoadProperty(IconNameProperty, value);
    }

    public static readonly PropertyInfo<string?> ColorProperty = RegisterProperty<string?>(nameof(Color));
    /// <summary>
    /// Display color (hex code or CSS class name).
    /// </summary>
    public string? Color
    {
        get => GetProperty(ColorProperty);
        private set => LoadProperty(ColorProperty, value);
    }

    public static readonly PropertyInfo<int?> DefaultDurationValueProperty = RegisterProperty<int?>(nameof(DefaultDurationValue));
    /// <summary>
    /// Default duration amount.
    /// </summary>
    public int? DefaultDurationValue
    {
        get => GetProperty(DefaultDurationValueProperty);
        private set => LoadProperty(DefaultDurationValueProperty, value);
    }

    public static readonly PropertyInfo<DurationType> DurationTypeProperty = RegisterProperty<DurationType>(nameof(DurationType));
    /// <summary>
    /// Duration type (Rounds, Minutes, Hours, Days, Permanent).
    /// </summary>
    public DurationType DurationType
    {
        get => GetProperty(DurationTypeProperty);
        private set => LoadProperty(DurationTypeProperty, value);
    }

    public static readonly PropertyInfo<string?> StateJsonProperty = RegisterProperty<string?>(nameof(StateJson));
    /// <summary>
    /// Serialized EffectState with modifiers (JSON).
    /// </summary>
    public string? StateJson
    {
        get => GetProperty(StateJsonProperty);
        private set => LoadProperty(StateJsonProperty, value);
    }

    public static readonly PropertyInfo<string?> TagsProperty = RegisterProperty<string?>(nameof(Tags));
    /// <summary>
    /// Comma-separated tags for organization/filtering.
    /// </summary>
    public string? Tags
    {
        get => GetProperty(TagsProperty);
        private set => LoadProperty(TagsProperty, value);
    }

    public static readonly PropertyInfo<bool> IsSystemProperty = RegisterProperty<bool>(nameof(IsSystem));
    /// <summary>
    /// True for built-in templates that cannot be deleted.
    /// </summary>
    public bool IsSystem
    {
        get => GetProperty(IsSystemProperty);
        private set => LoadProperty(IsSystemProperty, value);
    }

    public static readonly PropertyInfo<string?> NextEffectJsonProperty = RegisterProperty<string?>(nameof(NextEffectJson));
    /// <summary>
    /// <see cref="NextEffect"/> as stored (JSON).
    /// </summary>
    public string? NextEffectJson
    {
        get => GetProperty(NextEffectJsonProperty);
        private set => LoadProperty(NextEffectJsonProperty, value);
    }

    public static readonly PropertyInfo<string?> MapEffectProperty = RegisterProperty<string?>(nameof(MapEffect));
    /// <summary>
    /// The battle map effect played at the character's token when the template is put on someone on
    /// the active scene (stage 25; <see cref="Map.MapEffectNames.AtAPoint"/>), or null for none.
    /// </summary>
    public string? MapEffect
    {
        get => GetProperty(MapEffectProperty);
        private set => LoadProperty(MapEffectProperty, value);
    }

    public static readonly PropertyInfo<string?> MapEffectColorProperty = RegisterProperty<string?>(nameof(MapEffectColor));
    /// <summary>The map effect's color, CSS hex (null: the effect's own).</summary>
    public string? MapEffectColor
    {
        get => GetProperty(MapEffectColorProperty);
        private set => LoadProperty(MapEffectColorProperty, value);
    }

    #endregion

    #region Computed Properties

    /// <summary>
    /// The effect that starts when an effect made from this template ends by running its course
    /// (null: nothing follows).
    /// </summary>
    public NextEffect? NextEffect => Threa.Dal.Dto.NextEffect.FromJson(NextEffectJson);

    /// <summary>
    /// The template's duration in game seconds (null: until removed).
    /// </summary>
    public long? DurationSeconds => DurationSecondsOf(DurationType, DefaultDurationValue);

    /// <summary>
    /// A duration of <paramref name="value"/> <paramref name="type"/> in game seconds (null: until
    /// removed; a missing or non-positive value: until removed too).
    /// </summary>
    public static long? DurationSecondsOf(DurationType type, int? value)
    {
        if (value is not int amount || amount <= 0)
            return null;
        return type switch
        {
            DurationType.Rounds => amount * (long)GameRules.SecondsPerRound,
            DurationType.Minutes => amount * (long)GameRules.SecondsPerMinute,
            DurationType.Hours => amount * 3600L,
            DurationType.Days => amount * 86400L,
            DurationType.Weeks => amount * 604800L,
            _ => null
        };
    }

    /// <summary>
    /// This template as a next effect (a copy, with the template's own next effect): what the
    /// GM picks as "When it ends, then ...".
    /// </summary>
    public NextEffect ToNextEffect() => new()
    {
        EffectType = EffectType,
        Name = Name,
        Description = Description,
        IconName = IconName,
        DurationSeconds = DurationSeconds,
        BehaviorState = StateJson,
        Then = NextEffect
    };

    // Cached deserialized state
    [NonSerialized]
    private EffectState? _cachedState;

    /// <summary>
    /// Deserialized EffectState from StateJson.
    /// Caches the result for performance.
    /// </summary>
    public EffectState State
    {
        get
        {
            if (_cachedState == null)
            {
                _cachedState = EffectState.Deserialize(StateJson);
            }
            return _cachedState;
        }
    }

    /// <summary>
    /// Tags split into an array.
    /// </summary>
    public string[] TagList
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Tags))
                return [];
            return Tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
    }

    #endregion

    #region Data Access

    [Fetch]
    private void Fetch(EffectTemplateDto dto)
    {
        LoadFromDto(dto);
    }

    [FetchChild]
    private void FetchChild(EffectTemplateDto dto)
    {
        LoadFromDto(dto);
    }

    private void LoadFromDto(EffectTemplateDto dto)
    {
        Id = dto.Id;
        Name = dto.Name;
        EffectType = dto.EffectType;
        Description = dto.Description;
        IconName = dto.IconName;
        Color = dto.Color;
        DefaultDurationValue = dto.DefaultDurationValue;
        DurationType = dto.DurationType;
        StateJson = dto.StateJson;
        Tags = dto.Tags;
        IsSystem = dto.IsSystem;
        NextEffectJson = Threa.Dal.Dto.NextEffect.ToJson(dto.NextEffect);
        MapEffect = dto.MapEffect;
        MapEffectColor = dto.MapEffectColor;
    }

    #endregion

    #region Factory Methods

    /// <summary>
    /// Gets a specific template by ID.
    /// </summary>
    public static async Task<EffectTemplate?> GetByIdAsync(IDataPortal<EffectTemplate> portal, IEffectTemplateDal dal, int id)
    {
        var dto = await dal.GetTemplateAsync(id);
        if (dto == null)
            return null;
        return await portal.FetchAsync(dto);
    }

    #endregion
}
