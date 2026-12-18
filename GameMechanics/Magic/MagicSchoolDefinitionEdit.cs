using System;
using System.Threading.Tasks;
using Csla;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Magic;

[Serializable]
public class MagicSchoolDefinitionEdit : BusinessBase<MagicSchoolDefinitionEdit>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(MagicSchoolDefinitionEdit), new GameMechanics.Security.IsStaffRule(Csla.Rules.AuthorizationActions.CreateObject));
        Csla.Rules.BusinessRules.AddRule(typeof(MagicSchoolDefinitionEdit), new GameMechanics.Security.IsStaffRule(Csla.Rules.AuthorizationActions.EditObject));
        Csla.Rules.BusinessRules.AddRule(typeof(MagicSchoolDefinitionEdit), new GameMechanics.Security.IsStaffRule(Csla.Rules.AuthorizationActions.DeleteObject));
    }

    public static readonly PropertyInfo<string> IdProperty = RegisterProperty<string>(nameof(Id));
    public string Id
    {
        get => GetProperty(IdProperty);
        set => SetProperty(IdProperty, value);
    }

    public static readonly PropertyInfo<string> NameProperty = RegisterProperty<string>(nameof(Name));
    public string Name
    {
        get => GetProperty(NameProperty);
        set => SetProperty(NameProperty, value);
    }

    public static readonly PropertyInfo<string> DescriptionProperty = RegisterProperty<string>(nameof(Description));
    public string Description
    {
        get => GetProperty(DescriptionProperty);
        set => SetProperty(DescriptionProperty, value);
    }

    public static readonly PropertyInfo<string> ShortDescriptionProperty = RegisterProperty<string>(nameof(ShortDescription));
    public string ShortDescription
    {
        get => GetProperty(ShortDescriptionProperty);
        set => SetProperty(ShortDescriptionProperty, value);
    }

    public static readonly PropertyInfo<string> ColorCodeProperty = RegisterProperty<string>(nameof(ColorCode));
    public string ColorCode
    {
        get => GetProperty(ColorCodeProperty);
        set => SetProperty(ColorCodeProperty, value);
    }

    public static readonly PropertyInfo<string?> IconUrlProperty = RegisterProperty<string?>(nameof(IconUrl));
    public string? IconUrl
    {
        get => GetProperty(IconUrlProperty);
        set => SetProperty(IconUrlProperty, value);
    }

    public static readonly PropertyInfo<bool> IsActiveProperty = RegisterProperty<bool>(nameof(IsActive));
    public bool IsActive
    {
        get => GetProperty(IsActiveProperty);
        set => SetProperty(IsActiveProperty, value);
    }

    public static readonly PropertyInfo<bool> IsCoreProperty = RegisterProperty<bool>(nameof(IsCore));
    public bool IsCore
    {
        get => GetProperty(IsCoreProperty);
        set => SetProperty(IsCoreProperty, value);
    }

    public static readonly PropertyInfo<string> ManaSkillIdProperty = RegisterProperty<string>(nameof(ManaSkillId));
    public string ManaSkillId
    {
        get => GetProperty(ManaSkillIdProperty);
        set => SetProperty(ManaSkillIdProperty, value);
    }

    public static readonly PropertyInfo<int> DisplayOrderProperty = RegisterProperty<int>(nameof(DisplayOrder));
    public int DisplayOrder
    {
        get => GetProperty(DisplayOrderProperty);
        set => SetProperty(DisplayOrderProperty, value);
    }

    public static readonly PropertyInfo<string?> TypicalSpellTypesProperty = RegisterProperty<string?>(nameof(TypicalSpellTypes));
    public string? TypicalSpellTypes
    {
        get => GetProperty(TypicalSpellTypesProperty);
        set => SetProperty(TypicalSpellTypesProperty, value);
    }

    public static readonly PropertyInfo<string?> DamageTypeProperty = RegisterProperty<string?>(nameof(DamageType));
    /// <summary>The damage type this school's color gives a power paid with its mana (decision 51, stage 10c): a
    /// <c>DamageType</c> name or null for "the spell's own". Validated against the game's damage types.</summary>
    public string? DamageType
    {
        get => GetProperty(DamageTypeProperty);
        set => SetProperty(DamageTypeProperty, value);
    }

    public bool CanBeDeleted => !IsCore;

    [Create]
    private async Task Create()
    {
        using (BypassPropertyChecks)
        {
            Id = string.Empty;
            Name = string.Empty;
            Description = string.Empty;
            ShortDescription = string.Empty;
            ColorCode = "#FFFFFF";
            IconUrl = null;
            IsActive = true;
            IsCore = false;
            ManaSkillId = string.Empty;
            DisplayOrder = 100;
            TypicalSpellTypes = null;
            DamageType = null;
        }
        BusinessRules.CheckRules();
        await Task.CompletedTask;
    }

    [Fetch]
    private async Task Fetch(string id, [Inject] IMagicSchoolDal dal)
    {
        var data = await dal.GetSchoolAsync(id)
            ?? throw new InvalidOperationException($"Magic school {id} not found");
        LoadFromDto(data);
    }

    private void LoadFromDto(MagicSchoolDefinition data)
    {
        using (BypassPropertyChecks)
        {
            Id = data.Id;
            Name = data.Name;
            Description = data.Description;
            ShortDescription = data.ShortDescription;
            ColorCode = data.ColorCode;
            IconUrl = data.IconUrl;
            IsActive = data.IsActive;
            IsCore = data.IsCore;
            ManaSkillId = data.ManaSkillId;
            DisplayOrder = data.DisplayOrder;
            TypicalSpellTypes = data.TypicalSpellTypes;
            DamageType = data.DamageType;
        }
        BusinessRules.CheckRules();
    }

    protected override void AddBusinessRules()
    {
        base.AddBusinessRules();
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Required(IdProperty) { MessageText = "A school needs an id." });
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Required(NameProperty) { MessageText = "A school needs a name." });
        // Decision 51 (stage 10c): the color's damage type is one of the game's five damage type names only -
        // case-insensitive, and nothing else (DamageTypeNames.IsKnown: no synonyms, no enum's numeric value) -
        // or nothing ("the spell's own"); the canonical name is what is stored ("Energy", not "energy"). A
        // name that is none of the five is a typo
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Lambda(DamageTypeProperty, context =>
        {
            if (context.Target is MagicSchoolDefinitionEdit school
                && !string.IsNullOrWhiteSpace(school.ReadProperty(DamageTypeProperty))
                && !GameMechanics.Combat.DamageTypeNames.IsKnown(school.ReadProperty(DamageTypeProperty)))
                context.AddErrorResult("The damage type of its color is one of the game's: Bashing, Cutting, Piercing, Projectile, Energy - or nothing (the spell's own).");
        }));
    }

    [Insert]
    [Update]
    private async Task Save([Inject] IMagicSchoolDal dal, [Inject] ISkillDal skillDal, [Inject] IUnitOfWork unitOfWork)
    {
        if (string.IsNullOrWhiteSpace(ManaSkillId))
            using (BypassPropertyChecks)
                ManaSkillId = ManaSkills.IdFor(Id);
        // The canonical name is stored (task C finding 6): "energy" reads as Energy, but "Energy" is what is
        // saved; whitespace is nothing ("the spell's own") and stores null, never the whitespace itself
        // (task H finding 5)
        if (DamageType is { } damageType
            && (string.IsNullOrWhiteSpace(damageType) || GameMechanics.Combat.DamageTypeNames.IsKnown(damageType)))
            using (BypassPropertyChecks)
                DamageType = string.IsNullOrWhiteSpace(damageType)
                    ? null
                    : System.Enum.Parse<GameMechanics.Combat.DamageType>(damageType.Trim(), ignoreCase: true).ToString();
        await unitOfWork.RunAsync(async () =>
        {
            await dal.SaveSchoolAsync(ToDto());
            // Every school has its mana gathering skill (design/POWERS.md decision 15): one made now if the skill it
            // names (new, or changed by the GM) doesn't exist yet; a skill already there is kept as it is
            if (await skillDal.GetSkillAsync(ManaSkillId) is null)
            {
                var skill = ManaSkills.Create(ManaSkillId, Name, ManaSkills.DefaultAttribute);
                skill.Sight = SkillSightDefaults.For(skill.Id, skill.Name, skill.Category);
                await skillDal.SaveSkillAsync(skill);
            }
        });
    }

    private MagicSchoolDefinition ToDto()
    {
        return new MagicSchoolDefinition
        {
            Id = Id,
            Name = Name,
            Description = Description,
            ShortDescription = ShortDescription,
            ColorCode = ColorCode,
            IconUrl = IconUrl,
            IsActive = IsActive,
            IsCore = IsCore,
            ManaSkillId = ManaSkillId,
            DisplayOrder = DisplayOrder,
            TypicalSpellTypes = TypicalSpellTypes,
            DamageType = DamageType
        };
    }

    [Delete]
    private async Task Delete(string id, [Inject] IMagicSchoolDal dal)
    {
        var school = await dal.GetSchoolAsync(id);
        if (school != null && school.IsCore)
        {
            throw new InvalidOperationException("Core magic schools cannot be deleted.");
        }

        await dal.DeleteSchoolAsync(id);
    }
}
