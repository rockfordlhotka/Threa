using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Csla;
using Csla.Core;
using Csla.Serialization.Mobile;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Items;

/// <summary>
/// Item templates with all their settings (effects, weapon, armor and ammunition properties), for
/// screens that give items or build attacks from them: every active template, or one template by
/// id. Anyone signed in may read it. Templates change through <see cref="ItemTemplateEdit"/>.
/// </summary>
[Serializable]
public class ItemTemplateCatalog : ReadOnlyBase<ItemTemplateCatalog>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(ItemTemplateCatalog), new GameMechanics.Security.IsSignedInRule(Csla.Rules.AuthorizationActions.GetObject));
    }

    // Plain DTOs: carried through serialization in OnGetState/OnSetState
    [NonSerialized]
    private List<ItemTemplate> _templates = [];

    /// <summary>The templates: every active one, or the one asked for.</summary>
    public IReadOnlyList<ItemTemplate> Templates => _templates;

    /// <summary>The template with id <paramref name="templateId"/>, or null.</summary>
    public ItemTemplate? Find(int templateId) => _templates.FirstOrDefault(t => t.Id == templateId);

    /// <summary>Every active template.</summary>
    [Fetch]
    private async Task FetchAsync([Inject] IItemTemplateDal dal)
    {
        _templates = await dal.GetAllTemplatesAsync();
    }

    /// <summary>
    /// Template <paramref name="templateId"/> (active or not); NotFoundException if there is none.
    /// </summary>
    [Fetch]
    private async Task FetchAsync(int templateId, [Inject] IItemTemplateDal dal)
    {
        _templates = [await dal.GetTemplateAsync(templateId)];
    }

    private const string TemplatesState = "threa.templates";

    protected override void OnGetState(SerializationInfo info, StateMode mode)
    {
        base.OnGetState(info, mode);
        info.AddValue(TemplatesState, JsonSerializer.Serialize(_templates));
    }

    protected override void OnSetState(SerializationInfo info, StateMode mode)
    {
        base.OnSetState(info, mode);
        _templates = info.Values.ContainsKey(TemplatesState)
            ? JsonSerializer.Deserialize<List<ItemTemplate>>(info.GetValue<string>(TemplatesState)) ?? []
            : [];
    }
}
