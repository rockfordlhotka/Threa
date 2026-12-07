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
        template.Name = EffectTemplateRules.Check(template);
        template.Id = 0;
        template.IsSystem = false;
        template.IsActive = true;
        var saved = await dal.SaveTemplateAsync(template);
        TemplateId = saved.Id;
    }
}

/// <summary>What a template must be, for <see cref="EffectTemplateCreator"/> and <see cref="EffectTemplateUpdater"/>.</summary>
public static class EffectTemplateRules
{
    public const string TemplateGone = "That effect template has been deleted.";
    public const string UnknownType = "That isn't a known effect or duration type.";

    /// <summary>
    /// Checks <paramref name="template"/> and returns its name trimmed; throws
    /// <see cref="InvalidOperationException"/> (a message for the user) when the name is missing or
    /// its effect or duration type isn't a known one.
    /// </summary>
    public static string Check(EffectTemplateDto template)
    {
        var trimmed = template.Name?.Trim() ?? string.Empty;
        if (trimmed.Length < Effects.EffectForm.MinNameLength)
            throw new InvalidOperationException($"A template needs a name of at least {Effects.EffectForm.MinNameLength} characters.");
        if (!Enum.IsDefined(template.EffectType) || !Enum.IsDefined(template.DurationType))
            throw new InvalidOperationException(UnknownType);
        return trimmed;
    }
}

/// <summary>
/// Changes an effect template in the library (the GM's Effect Templates page): its name, type,
/// description, icon, color, duration, behavior state, tags and next effect. A system template can
/// be changed too (it still can't be deleted, and stays a system one). Game masters and
/// administrators only. Effects already put on characters from it don't change; triggers and item
/// effects that name it use it as it is now.
/// </summary>
[Serializable]
public class EffectTemplateUpdater : CommandBase<EffectTemplateUpdater>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(EffectTemplateUpdater), new GameMechanics.Security.IsStaffRule(Csla.Rules.AuthorizationActions.EditObject));
    }

    [Execute]
    private async Task ExecuteAsync(EffectTemplateDto template, [Inject] IEffectTemplateDal dal, [Inject] IUnitOfWork unitOfWork)
    {
        var name = EffectTemplateRules.Check(template);
        await unitOfWork.RunAsync(async () =>
        {
            var stored = await dal.GetTemplateAsync(template.Id);
            if (stored is not { IsActive: true })
                throw new InvalidOperationException(EffectTemplateRules.TemplateGone);
            stored.Name = name;
            stored.EffectType = template.EffectType;
            stored.Description = template.Description;
            stored.IconName = template.IconName;
            stored.Color = template.Color;
            stored.DefaultDurationValue = template.DefaultDurationValue;
            stored.DurationType = template.DurationType;
            stored.StateJson = template.StateJson;
            stored.Tags = template.Tags;
            stored.NextEffect = template.NextEffect;
            // IsSystem, IsActive and CreatedAt stay as stored
            await dal.SaveTemplateAsync(stored);
        });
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
