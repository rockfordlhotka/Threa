using System;
using System.Threading.Tasks;
using Csla;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics;

/// <summary>
/// Adds an effect to the system-wide effect template library (the GM tools' "save as template").
/// Game masters and administrators only. Always a new, non-system template: it can't overwrite one.
/// </summary>
[Serializable]
public class EffectTemplateCreator : CommandBase<EffectTemplateCreator>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(EffectTemplateCreator), new GameMechanics.Security.IsStaffRule(Csla.Rules.AuthorizationActions.EditObject));
    }

    public static readonly PropertyInfo<int> TemplateIdProperty = RegisterProperty<int>(nameof(TemplateId));
    /// <summary>The new template's id.</summary>
    public int TemplateId
    {
        get => ReadProperty(TemplateIdProperty);
        private set => LoadProperty(TemplateIdProperty, value);
    }

    [Execute]
    private async Task ExecuteAsync(EffectTemplateDto template, [Inject] IEffectTemplateDal dal)
    {
        if (string.IsNullOrWhiteSpace(template.Name))
            throw new InvalidOperationException("A template needs a name.");
        template.Id = 0;
        template.IsSystem = false;
        template.IsActive = true;
        var saved = await dal.SaveTemplateAsync(template);
        TemplateId = saved.Id;
    }
}

/// <summary>
/// Removes an effect template from the library (system templates can't be). Game masters and
/// administrators only.
/// </summary>
[Serializable]
public class EffectTemplateDeleter : CommandBase<EffectTemplateDeleter>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(EffectTemplateDeleter), new GameMechanics.Security.IsStaffRule(Csla.Rules.AuthorizationActions.EditObject));
    }

    [Execute]
    private async Task ExecuteAsync(int templateId, [Inject] IEffectTemplateDal dal)
    {
        var template = await dal.GetTemplateAsync(templateId)
            ?? throw new NotFoundException($"EffectTemplate {templateId}");
        if (template.IsSystem)
            throw new InvalidOperationException("System templates can't be deleted.");
        await dal.DeleteTemplateAsync(templateId);
    }
}
