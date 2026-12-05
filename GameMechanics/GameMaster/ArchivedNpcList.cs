using System;
using System.Threading.Tasks;
using Csla;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.GameMaster;

/// <summary>
/// The archived NPCs (taken off a table with <see cref="GamePlay.NpcArchiver"/>), for the NPC
/// archive. Game masters and administrators only.
/// </summary>
[Serializable]
public class ArchivedNpcList : ReadOnlyListBase<ArchivedNpcList, ArchivedNpcInfo>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(ArchivedNpcList), new GameMechanics.Security.IsStaffRule(Csla.Rules.AuthorizationActions.GetObject));
    }

    [Fetch]
    private async Task FetchAsync([Inject] ICharacterDal dal, [Inject] IChildDataPortal<ArchivedNpcInfo> childPortal)
    {
        var npcs = await dal.GetArchivedNpcsAsync();
        using (LoadListMode)
        {
            foreach (var npc in npcs)
                Add(childPortal.FetchChild(npc));
        }
    }
}

/// <summary>An archived NPC, as the NPC archive lists it.</summary>
[Serializable]
public class ArchivedNpcInfo : ReadOnlyBase<ArchivedNpcInfo>
{
    public static readonly PropertyInfo<int> IdProperty = RegisterProperty<int>(nameof(Id));
    public int Id
    {
        get => GetProperty(IdProperty);
        private set => LoadProperty(IdProperty, value);
    }

    public static readonly PropertyInfo<string> NameProperty = RegisterProperty<string>(nameof(Name));
    public string Name
    {
        get => GetProperty(NameProperty);
        private set => LoadProperty(NameProperty, value);
    }

    public static readonly PropertyInfo<string> SpeciesProperty = RegisterProperty<string>(nameof(Species));
    public string Species
    {
        get => GetProperty(SpeciesProperty);
        private set => LoadProperty(SpeciesProperty, value);
    }

    public static readonly PropertyInfo<NpcDisposition> DefaultDispositionProperty = RegisterProperty<NpcDisposition>(nameof(DefaultDisposition));
    public NpcDisposition DefaultDisposition
    {
        get => GetProperty(DefaultDispositionProperty);
        private set => LoadProperty(DefaultDispositionProperty, value);
    }

    public static readonly PropertyInfo<string?> SourceTemplateNameProperty = RegisterProperty<string?>(nameof(SourceTemplateName));
    /// <summary>The template the NPC was spawned from, if any.</summary>
    public string? SourceTemplateName
    {
        get => GetProperty(SourceTemplateNameProperty);
        private set => LoadProperty(SourceTemplateNameProperty, value);
    }

    [FetchChild]
    private void Fetch(Character dto)
    {
        Id = dto.Id;
        Name = dto.Name;
        Species = dto.Species;
        DefaultDisposition = dto.DefaultDisposition;
        SourceTemplateName = dto.SourceTemplateName;
    }
}
