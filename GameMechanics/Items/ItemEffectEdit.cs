using System;
using Csla;
using Csla.Core;
using Csla.Rules;
using Csla.Rules.CommonRules;
using Threa.Dal.Dto;

namespace GameMechanics.Items;

/// <summary>
/// Editable child business object for an item effect definition.
/// These effects are applied to characters when items are equipped, possessed, or used.
/// </summary>
[Serializable]
public class ItemEffectEdit : BusinessBase<ItemEffectEdit>
{
    public static readonly PropertyInfo<int> IdProperty = RegisterProperty<int>(nameof(Id));
    public int Id
    {
        get => GetProperty(IdProperty);
        private set => LoadProperty(IdProperty, value);
    }

    public static readonly PropertyInfo<int> ItemTemplateIdProperty = RegisterProperty<int>(nameof(ItemTemplateId));
    public int ItemTemplateId
    {
        get => GetProperty(ItemTemplateIdProperty);
        private set => LoadProperty(ItemTemplateIdProperty, value);
    }

    public static readonly PropertyInfo<int?> EffectDefinitionIdProperty = RegisterProperty<int?>(nameof(EffectDefinitionId));
    public int? EffectDefinitionId
    {
        get => GetProperty(EffectDefinitionIdProperty);
        set => SetProperty(EffectDefinitionIdProperty, value);
    }

    public static readonly PropertyInfo<EffectType> EffectTypeProperty = RegisterProperty<EffectType>(nameof(EffectType));
    public EffectType EffectType
    {
        get => GetProperty(EffectTypeProperty);
        set => SetProperty(EffectTypeProperty, value);
    }

    public static readonly PropertyInfo<string> NameProperty = RegisterProperty<string>(nameof(Name));
    public string Name
    {
        get => GetProperty(NameProperty);
        set => SetProperty(NameProperty, value);
    }

    public static readonly PropertyInfo<string?> DescriptionProperty = RegisterProperty<string?>(nameof(Description));
    public string? Description
    {
        get => GetProperty(DescriptionProperty);
        set => SetProperty(DescriptionProperty, value);
    }

    public static readonly PropertyInfo<ItemEffectTrigger> TriggerProperty = RegisterProperty<ItemEffectTrigger>(nameof(Trigger));
    public ItemEffectTrigger Trigger
    {
        get => GetProperty(TriggerProperty);
        set => SetProperty(TriggerProperty, value);
    }

    public static readonly PropertyInfo<bool> IsCursedProperty = RegisterProperty<bool>(nameof(IsCursed));
    public bool IsCursed
    {
        get => GetProperty(IsCursedProperty);
        set => SetProperty(IsCursedProperty, value);
    }

    public static readonly PropertyInfo<bool> RequiresAttunementProperty = RegisterProperty<bool>(nameof(RequiresAttunement));
    public bool RequiresAttunement
    {
        get => GetProperty(RequiresAttunementProperty);
        set => SetProperty(RequiresAttunementProperty, value);
    }

    public static readonly PropertyInfo<int?> DurationRoundsProperty = RegisterProperty<int?>(nameof(DurationRounds));
    public int? DurationRounds
    {
        get => GetProperty(DurationRoundsProperty);
        set => SetProperty(DurationRoundsProperty, value);
    }

    public static readonly PropertyInfo<string?> BehaviorStateProperty = RegisterProperty<string?>(nameof(BehaviorState));
    public string? BehaviorState
    {
        get => GetProperty(BehaviorStateProperty);
        set => SetProperty(BehaviorStateProperty, value);
    }

    public static readonly PropertyInfo<string?> IconNameProperty = RegisterProperty<string?>(nameof(IconName));
    public string? IconName
    {
        get => GetProperty(IconNameProperty);
        set => SetProperty(IconNameProperty, value);
    }

    public static readonly PropertyInfo<bool> IsActiveProperty = RegisterProperty<bool>(nameof(IsActive));
    public bool IsActive
    {
        get => GetProperty(IsActiveProperty);
        set => SetProperty(IsActiveProperty, value);
    }

    public static readonly PropertyInfo<int> PriorityProperty = RegisterProperty<int>(nameof(Priority));
    public int Priority
    {
        get => GetProperty(PriorityProperty);
        set => SetProperty(PriorityProperty, value);
    }

    public static readonly PropertyInfo<bool> IsToggleableProperty = RegisterProperty<bool>(nameof(IsToggleable));
    public bool IsToggleable
    {
        get => GetProperty(IsToggleableProperty);
        set => SetProperty(IsToggleableProperty, value);
    }

    public static readonly PropertyInfo<int> ToggleApCostProperty = RegisterProperty<int>(nameof(ToggleApCost));
    public int ToggleApCost
    {
        get => GetProperty(ToggleApCostProperty);
        set => SetProperty(ToggleApCostProperty, value);
    }

    public static readonly PropertyInfo<ActionTakes> ToggleTakesProperty = RegisterProperty<ActionTakes>(nameof(ToggleTakes));
    /// <summary>
    /// How long turning the effect on takes (design/ACTIONS.md "How Long an Action Takes"): one action (at once),
    /// a full round (lighting a torch) or <see cref="ToggleTakesRounds"/> rounds. Turning it off is always at once.
    /// </summary>
    public ActionTakes ToggleTakes
    {
        get => GetProperty(ToggleTakesProperty);
        set => SetProperty(ToggleTakesProperty, value);
    }

    public static readonly PropertyInfo<int> ToggleTakesRoundsProperty = RegisterProperty<int>(nameof(ToggleTakesRounds));
    /// <summary>For <see cref="ActionTakes.Rounds"/>: how many rounds (2 or more).</summary>
    public int ToggleTakesRounds
    {
        get => GetProperty(ToggleTakesRoundsProperty);
        set => SetProperty(ToggleTakesRoundsProperty, value);
    }

    public static readonly PropertyInfo<ArmorInteractionRule> ArmorRuleProperty = RegisterProperty<ArmorInteractionRule>(nameof(ArmorRule));
    public ArmorInteractionRule ArmorRule
    {
        get => GetProperty(ArmorRuleProperty);
        set => SetProperty(ArmorRuleProperty, value);
    }

    public static readonly PropertyInfo<int> EffectDamageClassProperty = RegisterProperty<int>(nameof(EffectDamageClass));
    public int EffectDamageClass
    {
        get => GetProperty(EffectDamageClassProperty);
        set => SetProperty(EffectDamageClassProperty, value);
    }

    public static readonly PropertyInfo<string?> NextEffectJsonProperty = RegisterProperty<string?>(nameof(NextEffectJson));
    /// <summary>
    /// <see cref="NextEffect"/> as stored (JSON), so it survives the clone and the dialog's undo.
    /// </summary>
    public string? NextEffectJson
    {
        get => GetProperty(NextEffectJsonProperty);
        private set => SetProperty(NextEffectJsonProperty, value);
    }

    /// <summary>
    /// The effect that starts on the character when this effect ends by running its course
    /// (e.g. a drug's crash); null: nothing follows. See design/EFFECTS_SYSTEM.md "When an Effect Ends".
    /// </summary>
    public NextEffect? NextEffect
    {
        get => Threa.Dal.Dto.NextEffect.FromJson(NextEffectJson);
        set => NextEffectJson = Threa.Dal.Dto.NextEffect.ToJson(value);
    }

    public static readonly PropertyInfo<string?> PowerJsonProperty = RegisterProperty<string?>(nameof(PowerJson));
    /// <summary><see cref="Power"/> as stored (JSON), so it survives the clone and the dialog's undo.</summary>
    public string? PowerJson
    {
        get => GetProperty(PowerJsonProperty);
        private set => SetProperty(PowerJsonProperty, value);
    }

    /// <summary>
    /// The effect as a power (design/POWERS.md "Built (stage 3d)"): its pool costs, its drain while on and what switches it
    /// on by itself; null: none (it plays as an item effect always has). A copy: set it back to change it.
    /// </summary>
    public PowerSettings? Power
    {
        get => string.IsNullOrEmpty(PowerJson) ? null : System.Text.Json.JsonSerializer.Deserialize<PowerSettings>(PowerJson);
        set => PowerJson = value == null ? null : System.Text.Json.JsonSerializer.Serialize(value);
    }

    /// <summary>The pools of the item template this effect is on (for its power's rule), or null when it isn't in one.</summary>
    private System.Collections.Generic.List<ItemPoolDefinition>? TemplatePools =>
        Parent is ItemEffectEditList { Parent: ItemTemplateEdit template } ? template.GetPools() : null;

    /// <summary>
    /// Gets the display name for the trigger type.
    /// </summary>
    public string TriggerDisplayName => GetTriggerDisplayName(Trigger);

    /// <summary>
    /// Gets a summary of the effect for display in lists.
    /// </summary>
    public string EffectSummary => BuildEffectSummary();

    protected override void AddBusinessRules()
    {
        base.AddBusinessRules();

        BusinessRules.AddRule(new Required(NameProperty) { MessageText = "Effect name is required." });
        BusinessRules.AddRule(new TriggerRequiredRule(TriggerProperty));
        // How long switching on takes matters (and is shown) only for a switchable effect
        BusinessRules.AddRule(new Lambda(ToggleTakesProperty, context =>
        {
            if (context.Target is ItemEffectEdit effect && effect.ReadProperty(IsToggleableProperty)
                && Combat.ActionDuration.Refusal(effect.ReadProperty(ToggleTakesProperty), effect.ReadProperty(ToggleTakesRoundsProperty)) is { } refusal)
                context.AddErrorResult(refusal);
        }));
        BusinessRules.AddRule(new Dependency(ToggleTakesRoundsProperty, ToggleTakesProperty));
        BusinessRules.AddRule(new Dependency(IsToggleableProperty, ToggleTakesProperty));
        // An item power's settings (stage 3d): pools it may draw on, a drain and triggers only when switchable
        BusinessRules.AddRule(new Lambda(PowerJsonProperty, context =>
        {
            if (context.Target is ItemEffectEdit effect && effect.Power is { } power
                && ItemPowers.SettingsRefusal(power, effect.TemplatePools, effect.ReadProperty(IsToggleableProperty)) is { } refusal)
                context.AddErrorResult(refusal);
        }));
        BusinessRules.AddRule(new Dependency(IsToggleableProperty, PowerJsonProperty));
    }

    private string BuildEffectSummary()
    {
        var parts = new System.Collections.Generic.List<string>();

        if (IsToggleable)
            parts.Add((ToggleApCost > 0 ? $"Toggleable ({ToggleApCost} AP)" : "Toggleable (Free)") +
                (Combat.ActionDuration.Rounds(ToggleTakes, ToggleTakesRounds) is > 0 and var rounds
                    ? $", on after {Combat.ActionDuration.Describe(rounds)}" : ""));

        if (IsCursed)
            parts.Add("Cursed");

        if (RequiresAttunement)
            parts.Add("Attunement");

        if (DurationRounds.HasValue)
            parts.Add($"{DurationRounds} rounds");

        if (!string.IsNullOrEmpty(Description))
            parts.Add(Description);

        return parts.Count > 0 ? string.Join(" | ", parts) : EffectType.ToString();
    }

    private static string GetTriggerDisplayName(ItemEffectTrigger trigger) => trigger switch
    {
        ItemEffectTrigger.None => "None",
        ItemEffectTrigger.WhileEquipped => "While Equipped",
        ItemEffectTrigger.WhilePossessed => "While Possessed",
        ItemEffectTrigger.OnUse => "On Use",
        ItemEffectTrigger.OnAttackWith => "On Attack With",
        ItemEffectTrigger.OnHitWhileWearing => "On Hit While Wearing",
        ItemEffectTrigger.OnCritical => "On Critical",
        ItemEffectTrigger.OnPickup => "On Pickup",
        _ => trigger.ToString()
    };

    /// <summary>
    /// Gets a description of what the trigger does.
    /// </summary>
    public static string GetTriggerDescription(ItemEffectTrigger trigger) => trigger switch
    {
        ItemEffectTrigger.None => "Not from an item",
        ItemEffectTrigger.WhileEquipped => "Active while the item is equipped in a slot",
        ItemEffectTrigger.WhilePossessed => "Active while the item is in inventory (equipped or not)",
        ItemEffectTrigger.OnUse => "Applied when the item is used (consumables)",
        ItemEffectTrigger.OnAttackWith => "Applied when attacking with this weapon",
        ItemEffectTrigger.OnHitWhileWearing => "Applied when hit while wearing this item",
        ItemEffectTrigger.OnCritical => "Applied on critical hit with this weapon",
        ItemEffectTrigger.OnPickup => "Applied once when the item is first acquired",
        _ => string.Empty
    };

    /// <summary>
    /// Gets a description of how a curse blocks item actions for this trigger type.
    /// </summary>
    public static string GetCurseBlockingDescription(ItemEffectTrigger trigger) => trigger switch
    {
        ItemEffectTrigger.WhileEquipped => "Character cannot unequip this item until the curse is removed",
        ItemEffectTrigger.WhilePossessed or ItemEffectTrigger.OnPickup =>
            "Character cannot drop or transfer this item until the curse is removed",
        _ => "This effect cannot be removed normally"
    };

    [CreateChild]
    private void Create(int itemTemplateId)
    {
        using (BypassPropertyChecks)
        {
            Id = 0;
            ItemTemplateId = itemTemplateId;
            EffectDefinitionId = null;
            EffectType = EffectType.ItemEffect;
            Name = string.Empty;
            Description = null;
            Trigger = ItemEffectTrigger.WhileEquipped;
            IsCursed = false;
            RequiresAttunement = false;
            DurationRounds = null;
            BehaviorState = null;
            IconName = null;
            IsActive = true;
            Priority = 0;
            IsToggleable = false;
            ToggleApCost = 0;
            ToggleTakes = ActionTakes.OneAction;
            ToggleTakesRounds = 0;
            ArmorRule = ArmorInteractionRule.PenetrationOnly;
            EffectDamageClass = 0;
        }
        BusinessRules.CheckRules();
    }

    [FetchChild]
    private void Fetch(ItemEffectDefinition dto)
    {
        using (BypassPropertyChecks)
        {
            Id = dto.Id;
            ItemTemplateId = dto.ItemTemplateId;
            EffectDefinitionId = dto.EffectDefinitionId;
            EffectType = dto.EffectType;
            Name = dto.Name;
            Description = dto.Description;
            Trigger = dto.Trigger;
            IsCursed = dto.IsCursed;
            RequiresAttunement = dto.RequiresAttunement;
            DurationRounds = dto.DurationRounds;
            BehaviorState = dto.BehaviorState;
            IconName = dto.IconName;
            IsActive = dto.IsActive;
            Priority = dto.Priority;
            IsToggleable = dto.IsToggleable;
            ToggleApCost = dto.ToggleApCost;
            ToggleTakes = dto.ToggleTakes;
            ToggleTakesRounds = dto.ToggleTakesRounds;
            ArmorRule = dto.ArmorRule;
            EffectDamageClass = dto.EffectDamageClass;
            NextEffectJson = Threa.Dal.Dto.NextEffect.ToJson(dto.NextEffect);
            Power = dto.Power;
        }
        BusinessRules.CheckRules();
    }

    /// <summary>
    /// Converts this business object to a DTO for persistence.
    /// </summary>
    internal ItemEffectDefinition ToDto()
    {
        return new ItemEffectDefinition
        {
            Id = Id,
            ItemTemplateId = ItemTemplateId,
            EffectDefinitionId = EffectDefinitionId,
            EffectType = EffectType,
            Name = Name,
            Description = Description,
            Trigger = Trigger,
            IsCursed = IsCursed,
            RequiresAttunement = RequiresAttunement,
            DurationRounds = DurationRounds,
            BehaviorState = BehaviorState,
            IconName = IconName,
            IsActive = IsActive,
            Priority = Priority,
            IsToggleable = IsToggleable,
            ToggleApCost = ToggleApCost,
            ToggleTakes = ToggleTakes,
            ToggleTakesRounds = ToggleTakes == ActionTakes.Rounds ? ToggleTakesRounds : 0,
            ArmorRule = ArmorRule,
            EffectDamageClass = EffectDamageClass,
            NextEffect = NextEffect,
            Power = Power
        };
    }

    // Child objects don't need Insert/Update/Delete - they're saved with the parent
    // The parent ItemTemplateEdit converts the entire Effects list to DTOs when saving
}

/// <summary>
/// Validates that a trigger type has been selected (not None).
/// </summary>
public class TriggerRequiredRule : BusinessRule
{
    public TriggerRequiredRule(IPropertyInfo primaryProperty)
        : base(primaryProperty)
    {
        InputProperties.Add(primaryProperty);
    }

    protected override void Execute(IRuleContext context)
    {
        var value = (ItemEffectTrigger)context.InputPropertyValues[PrimaryProperty]!;
        if (value == ItemEffectTrigger.None)
        {
            context.AddErrorResult("A trigger type must be selected.");
        }
    }
}
