using System;
using System.Threading.Tasks;
using Csla;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Powers;

/// <summary>
/// An outside source in the staff's library (design/POWERS.md decision 23, "Built (stage 2d)"): another plane, a deity,
/// a power grid. How it stands at a table is the table GM's (<see cref="GamePlay.PowerSourceStateSetter"/>,
/// <see cref="GamePlay.PowerSourceCutOffSetter"/>). Game masters and administrators only. A source an item template or a
/// power names can't be deleted (change those first); deleting one takes how it stands at every table and every
/// character's cut-offs with it.
/// </summary>
[Serializable]
public class PowerSourceEdit : BusinessBase<PowerSourceEdit>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(PowerSourceEdit), new Security.IsStaffRule(Csla.Rules.AuthorizationActions.CreateObject));
        Csla.Rules.BusinessRules.AddRule(typeof(PowerSourceEdit), new Security.IsStaffRule(Csla.Rules.AuthorizationActions.GetObject));
        Csla.Rules.BusinessRules.AddRule(typeof(PowerSourceEdit), new Security.IsStaffRule(Csla.Rules.AuthorizationActions.EditObject));
        Csla.Rules.BusinessRules.AddRule(typeof(PowerSourceEdit), new Security.IsStaffRule(Csla.Rules.AuthorizationActions.DeleteObject));
    }

    public static readonly PropertyInfo<string> IdProperty = RegisterProperty<string>(nameof(Id), "Id");
    /// <summary>A short id (<c>"solara"</c>), fixed once saved: items and powers name the source by it.</summary>
    public string Id
    {
        get => GetProperty(IdProperty);
        set => SetProperty(IdProperty, value);
    }

    public static readonly PropertyInfo<string> NameProperty = RegisterProperty<string>(nameof(Name), "Name");
    public string Name
    {
        get => GetProperty(NameProperty);
        set => SetProperty(NameProperty, value);
    }

    public static readonly PropertyInfo<string> DescriptionProperty = RegisterProperty<string>(nameof(Description), "Description");
    public string Description
    {
        get => GetProperty(DescriptionProperty);
        set => SetProperty(DescriptionProperty, value);
    }

    public static readonly PropertyInfo<string> TagProperty = RegisterProperty<string>(nameof(Tag), "Kind of power");
    /// <summary>What kind of power draws on it (<see cref="PowerTags"/>): what can suppress it.</summary>
    public string Tag
    {
        get => GetProperty(TagProperty);
        set => SetProperty(TagProperty, value);
    }

    protected override void AddBusinessRules()
    {
        base.AddBusinessRules();
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Lambda(IdProperty, context =>
        {
            if (context.Target is PowerSourceEdit source && PowerSources.IdRefusal(source.ReadProperty(IdProperty)) is { } refusal)
                context.AddErrorResult(refusal);
        }));
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Required(NameProperty) { MessageText = "A source needs a name." });
        BusinessRules.AddRule(new Csla.Rules.CommonRules.MaxLength(NameProperty, 100));
        BusinessRules.AddRule(new Csla.Rules.CommonRules.MaxLength(IdProperty, 50));
        BusinessRules.AddRule(new Csla.Rules.CommonRules.MaxLength(DescriptionProperty, 2000));
    }

    [Create]
    private void Create()
    {
        using (BypassPropertyChecks)
        {
            Id = string.Empty;
            Name = string.Empty;
            Description = string.Empty;
            Tag = PowerTags.Magical;
        }
        BusinessRules.CheckRules();
    }

    [Fetch]
    private async Task FetchAsync(string id, [Inject] IPowerSourceDal dal)
    {
        var data = await dal.GetSourceAsync(id) ?? throw new NotFoundException($"PowerSource {id}");
        using (BypassPropertyChecks)
        {
            Id = data.Id;
            Name = data.Name;
            Description = data.Description;
            Tag = data.Tag;
        }
        BusinessRules.CheckRules();
    }

    [Insert]
    private async Task InsertAsync([Inject] IPowerSourceDal dal, [Inject] IUnitOfWork unitOfWork)
    {
        using (BypassPropertyChecks)
            Id = Id.Trim().ToLowerInvariant();
        await unitOfWork.RunAsync(async () =>
        {
            if (await dal.GetSourceAsync(Id) != null)
                throw new InvalidOperationException($"There is already a source with the id \"{Id}\".");
            await dal.SaveSourceAsync(ToDto());
        });
    }

    [Update]
    private async Task UpdateAsync([Inject] IPowerSourceDal dal) => await dal.UpdateSourceAsync(ToDto());

    /// <summary>Why source <paramref name="id"/> can't be deleted now (something names it), or null.</summary>
    public static async Task<string?> DeleteRefusalAsync(string id, IPowerSourceDal dal)
    {
        var users = await dal.GetUsersAsync(id);
        return users.Count == 0 ? null
            : $"It is named by {string.Join(", ", users)}: change {(users.Count == 1 ? "it" : "them")} first.";
    }

    [Delete]
    private async Task DeleteAsync(string id, [Inject] IPowerSourceDal dal, [Inject] IUnitOfWork unitOfWork) =>
        await unitOfWork.RunAsync(async () =>
        {
            if (await DeleteRefusalAsync(id, dal) is { } refusal)
                throw new InvalidOperationException(refusal);
            await dal.DeleteSourceAsync(id);
        });

    [DeleteSelf]
    private Task DeleteSelfAsync([Inject] IPowerSourceDal dal, [Inject] IUnitOfWork unitOfWork) => DeleteAsync(Id, dal, unitOfWork);

    private PowerSource ToDto() => new()
    {
        Id = Id,
        Name = Name.Trim(),
        Description = Description ?? string.Empty,
        Tag = Tag ?? string.Empty
    };
}

/// <summary>A source in the library, read only.</summary>
[Serializable]
public class PowerSourceInfo : ReadOnlyBase<PowerSourceInfo>
{
    public static readonly PropertyInfo<string> IdProperty = RegisterProperty<string>(nameof(Id));
    public string Id => GetProperty(IdProperty);

    public static readonly PropertyInfo<string> NameProperty = RegisterProperty<string>(nameof(Name));
    public string Name => GetProperty(NameProperty);

    public static readonly PropertyInfo<string> DescriptionProperty = RegisterProperty<string>(nameof(Description));
    public string Description => GetProperty(DescriptionProperty);

    public static readonly PropertyInfo<string> TagProperty = RegisterProperty<string>(nameof(Tag));
    public string Tag => GetProperty(TagProperty);

    [FetchChild]
    private void Fetch(PowerSource dto)
    {
        LoadProperty(IdProperty, dto.Id);
        LoadProperty(NameProperty, dto.Name);
        LoadProperty(DescriptionProperty, dto.Description);
        LoadProperty(TagProperty, dto.Tag);
    }
}

/// <summary>The library of outside sources, by name (signed in: the GM table, the item editor, the character modal).</summary>
[Serializable]
public class PowerSourceList : ReadOnlyListBase<PowerSourceList, PowerSourceInfo>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(PowerSourceList), new Security.IsSignedInRule(Csla.Rules.AuthorizationActions.GetObject));
    }

    [Fetch]
    private async Task FetchAsync([Inject] IPowerSourceDal dal, [Inject] IChildDataPortal<PowerSourceInfo> childPortal)
    {
        var sources = await dal.GetAllSourcesAsync();
        using (LoadListMode)
        {
            foreach (var source in sources)
                Add(childPortal.FetchChild(source));
        }
    }
}
