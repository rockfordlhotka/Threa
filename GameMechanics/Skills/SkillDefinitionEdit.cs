using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Skills;

[Serializable]
public class SkillDefinitionEdit : BusinessBase<SkillDefinitionEdit>, Powers.IPowerOwner
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(SkillDefinitionEdit), new GameMechanics.Security.IsStaffRule(Csla.Rules.AuthorizationActions.CreateObject));
        Csla.Rules.BusinessRules.AddRule(typeof(SkillDefinitionEdit), new GameMechanics.Security.IsStaffRule(Csla.Rules.AuthorizationActions.EditObject));
        Csla.Rules.BusinessRules.AddRule(typeof(SkillDefinitionEdit), new GameMechanics.Security.IsStaffRule(Csla.Rules.AuthorizationActions.DeleteObject));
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

    public static readonly PropertyInfo<string?> DescriptionProperty = RegisterProperty<string?>(nameof(Description));
    public string? Description
    {
        get => GetProperty(DescriptionProperty);
        set => SetProperty(DescriptionProperty, value);
    }

    public static readonly PropertyInfo<SkillCategory> CategoryProperty = RegisterProperty<SkillCategory>(nameof(Category));
    public SkillCategory Category
    {
        get => GetProperty(CategoryProperty);
        set => SetProperty(CategoryProperty, value);
    }

    public static readonly PropertyInfo<bool> IsSpecializedProperty = RegisterProperty<bool>(nameof(IsSpecialized));
    public bool IsSpecialized
    {
        get => GetProperty(IsSpecializedProperty);
        set => SetProperty(IsSpecializedProperty, value);
    }

    public static readonly PropertyInfo<bool> IsMagicProperty = RegisterProperty<bool>(nameof(IsMagic));
    public bool IsMagic
    {
        get => GetProperty(IsMagicProperty);
        set => SetProperty(IsMagicProperty, value);
    }

    public static readonly PropertyInfo<bool> IsTheologyProperty = RegisterProperty<bool>(nameof(IsTheology));
    public bool IsTheology
    {
        get => GetProperty(IsTheologyProperty);
        set => SetProperty(IsTheologyProperty, value);
    }

    public static readonly PropertyInfo<bool> IsPsionicProperty = RegisterProperty<bool>(nameof(IsPsionic));
    public bool IsPsionic
    {
        get => GetProperty(IsPsionicProperty);
        set => SetProperty(IsPsionicProperty, value);
    }

    public static readonly PropertyInfo<int> UntrainedProperty = RegisterProperty<int>(nameof(Untrained));
    public int Untrained
    {
        get => GetProperty(UntrainedProperty);
        set => SetProperty(UntrainedProperty, value);
    }

    public static readonly PropertyInfo<int> TrainedProperty = RegisterProperty<int>(nameof(Trained));
    public int Trained
    {
        get => GetProperty(TrainedProperty);
        set => SetProperty(TrainedProperty, value);
    }

    public static readonly PropertyInfo<string> PrimaryAttributeProperty = RegisterProperty<string>(nameof(PrimaryAttribute));
    public string PrimaryAttribute
    {
        get => GetProperty(PrimaryAttributeProperty);
        set => SetProperty(PrimaryAttributeProperty, value);
    }

    public static readonly PropertyInfo<string?> SecondaryAttributeProperty = RegisterProperty<string?>(nameof(SecondaryAttribute));
    public string? SecondaryAttribute
    {
        get => GetProperty(SecondaryAttributeProperty);
        set => SetProperty(SecondaryAttributeProperty, value);
    }

    public static readonly PropertyInfo<string?> TertiaryAttributeProperty = RegisterProperty<string?>(nameof(TertiaryAttribute));
    public string? TertiaryAttribute
    {
        get => GetProperty(TertiaryAttributeProperty);
        set => SetProperty(TertiaryAttributeProperty, value);
    }

    public static readonly PropertyInfo<ActionType> ActionTypeProperty = RegisterProperty<ActionType>(nameof(ActionType));
    public ActionType ActionType
    {
        get => GetProperty(ActionTypeProperty);
        set => SetProperty(ActionTypeProperty, value);
    }

    public static readonly PropertyInfo<TargetValueType> TargetValueTypeProperty = RegisterProperty<TargetValueType>(nameof(TargetValueType));
    public TargetValueType TargetValueType
    {
        get => GetProperty(TargetValueTypeProperty);
        set => SetProperty(TargetValueTypeProperty, value);
    }

    public static readonly PropertyInfo<int> DefaultTVProperty = RegisterProperty<int>(nameof(DefaultTV));
    public int DefaultTV
    {
        get => GetProperty(DefaultTVProperty);
        set => SetProperty(DefaultTVProperty, value);
    }

    public static readonly PropertyInfo<string?> OpposedSkillIdProperty = RegisterProperty<string?>(nameof(OpposedSkillId));
    public string? OpposedSkillId
    {
        get => GetProperty(OpposedSkillIdProperty);
        set => SetProperty(OpposedSkillIdProperty, value);
    }

    public static readonly PropertyInfo<ResultTableType> ResultTableProperty = RegisterProperty<ResultTableType>(nameof(ResultTable));
    public ResultTableType ResultTable
    {
        get => GetProperty(ResultTableProperty);
        set => SetProperty(ResultTableProperty, value);
    }

    public static readonly PropertyInfo<bool> AppliesPhysicalityBonusProperty = RegisterProperty<bool>(nameof(AppliesPhysicalityBonus));
    public bool AppliesPhysicalityBonus
    {
        get => GetProperty(AppliesPhysicalityBonusProperty);
        set => SetProperty(AppliesPhysicalityBonusProperty, value);
    }

    public static readonly PropertyInfo<bool> RequiresTargetProperty = RegisterProperty<bool>(nameof(RequiresTarget));
    public bool RequiresTarget
    {
        get => GetProperty(RequiresTargetProperty);
        set => SetProperty(RequiresTargetProperty, value);
    }

    public static readonly PropertyInfo<bool> RequiresLineOfSightProperty = RegisterProperty<bool>(nameof(RequiresLineOfSight));
    public bool RequiresLineOfSight
    {
        get => GetProperty(RequiresLineOfSightProperty);
        set => SetProperty(RequiresLineOfSightProperty, value);
    }

    public static readonly PropertyInfo<SkillSight> SightProperty = RegisterProperty<SkillSight>(nameof(Sight));
    /// <summary>
    /// How much the skill depends on sight, so how light changes a check with it (GAME_RULES_SPECIFICATION.md
    /// "Which Skills Light Affects"; design/BATTLE_MAP.md "Light in the rules (stage 16)"). Combat skills count
    /// as Uses sight whatever it says (<see cref="SkillSightRules.Effective"/>).
    /// </summary>
    public SkillSight Sight
    {
        get => GetProperty(SightProperty);
        set => SetProperty(SightProperty, value);
    }

    // A new skill's sight setting follows its id and category (SkillSightDefaults) until the GM picks one
    private static readonly PropertyInfo<bool> SightChosenProperty = RegisterProperty<bool>("SightChosen");

    // Set while the default is being followed, so that change isn't taken for the GM's pick
    [NonSerialized]
    private bool _followingDefault;

    protected override void OnPropertyChanged(Csla.Core.IPropertyInfo propertyInfo)
    {
        base.OnPropertyChanged(propertyInfo);
        if (propertyInfo == SightProperty)
        {
            if (!_followingDefault)
                LoadProperty(SightChosenProperty, true);
            return;
        }
        // A skill made a power gets its category's tag (a spell is magical) unless it has tags already; one that
        // stops being a power drops its settings, which are no longer shown or saved and mustn't block a save
        if (propertyInfo == CategoryProperty)
        {
            if (IsPower)
                Power?.DefaultTagsFor(Category);
            else
                Power?.Reset();
        }
        if (IsNew && !ReadProperty(SightChosenProperty)
            && (propertyInfo == IdProperty || propertyInfo == NameProperty || propertyInfo == CategoryProperty))
        {
            var sight = SkillSightDefaults.For(Id, Name, Category);
            if (sight != ReadProperty(SightProperty))
            {
                _followingDefault = true;
                try
                {
                    LoadProperty(SightProperty, sight);
                    OnPropertyChanged(SightProperty);
                }
                finally
                {
                    _followingDefault = false;
                }
            }
        }
    }

    public static readonly PropertyInfo<Powers.PowerSettingsEdit> PowerProperty = RegisterProperty<Powers.PowerSettingsEdit>(nameof(Power));
    /// <summary>
    /// What the skill does as a power (design/POWERS.md "A power's settings"). Always there; saved only for a
    /// power's category (<see cref="Powers.PowerSkills.IsPowerCategory"/>).
    /// </summary>
    public Powers.PowerSettingsEdit Power
    {
        get => GetProperty(PowerProperty);
        private set => LoadProperty(PowerProperty, value);
    }

    /// <summary>Whether the skill is a power (a spell, a psionic power, a prayer).</summary>
    public bool IsPower => Powers.PowerSkills.IsPowerCategory(Category);

    /// <summary>An instant takes a phase: the <see cref="Takes"/> rule reads the power's speed.</summary>
    void Powers.IPowerOwner.PowerSpeedChanged() => BusinessRules.CheckRules(TakesProperty);

    public static readonly PropertyInfo<bool> IsFreeActionProperty = RegisterProperty<bool>(nameof(IsFreeAction));
    public bool IsFreeAction
    {
        get => GetProperty(IsFreeActionProperty);
        set => SetProperty(IsFreeActionProperty, value);
    }

    public static readonly PropertyInfo<bool> IsPassiveProperty = RegisterProperty<bool>(nameof(IsPassive));
    public bool IsPassive
    {
        get => GetProperty(IsPassiveProperty);
        set => SetProperty(IsPassiveProperty, value);
    }

    public static readonly PropertyInfo<string?> ActionDescriptionProperty = RegisterProperty<string?>(nameof(ActionDescription));
    public string? ActionDescription
    {
        get => GetProperty(ActionDescriptionProperty);
        set => SetProperty(ActionDescriptionProperty, value);
    }

    public static readonly PropertyInfo<bool> RequiresPreUseConcentrationProperty = RegisterProperty<bool>(nameof(RequiresPreUseConcentration));
    public bool RequiresPreUseConcentration
    {
        get => GetProperty(RequiresPreUseConcentrationProperty);
        set => SetProperty(RequiresPreUseConcentrationProperty, value);
    }

    public static readonly PropertyInfo<int> PreUseConcentrationRoundsProperty = RegisterProperty<int>(nameof(PreUseConcentrationRounds));
    public int PreUseConcentrationRounds
    {
        get => GetProperty(PreUseConcentrationRoundsProperty);
        set => SetProperty(PreUseConcentrationRoundsProperty, value);
    }

    public static readonly PropertyInfo<bool> RequiresPostUseConcentrationProperty = RegisterProperty<bool>(nameof(RequiresPostUseConcentration));
    public bool RequiresPostUseConcentration
    {
        get => GetProperty(RequiresPostUseConcentrationProperty);
        set => SetProperty(RequiresPostUseConcentrationProperty, value);
    }

    public static readonly PropertyInfo<int> PostUseConcentrationRoundsProperty = RegisterProperty<int>(nameof(PostUseConcentrationRounds));
    public int PostUseConcentrationRounds
    {
        get => GetProperty(PostUseConcentrationRoundsProperty);
        set => SetProperty(PostUseConcentrationRoundsProperty, value);
    }

    public static readonly PropertyInfo<int> PostUseInterruptionPenaltyRoundsProperty = RegisterProperty<int>(nameof(PostUseInterruptionPenaltyRounds));
    public int PostUseInterruptionPenaltyRounds
    {
        get => GetProperty(PostUseInterruptionPenaltyRoundsProperty);
        set => SetProperty(PostUseInterruptionPenaltyRoundsProperty, value);
    }

    public static readonly PropertyInfo<ActionTakes> TakesProperty = RegisterProperty<ActionTakes>(nameof(Takes));
    /// <summary>
    /// How long using the skill takes (design/ACTIONS.md "How Long an Action Takes"): one action, a full
    /// round or <see cref="TakesRounds"/> rounds. A full-round or longer skill is rolled when it completes.
    /// </summary>
    public ActionTakes Takes
    {
        get => GetProperty(TakesProperty);
        set => SetProperty(TakesProperty, value);
    }

    public static readonly PropertyInfo<int> TakesRoundsProperty = RegisterProperty<int>(nameof(TakesRounds));
    /// <summary>For <see cref="ActionTakes.Rounds"/>: how many rounds (2 or more).</summary>
    public int TakesRounds
    {
        get => GetProperty(TakesRoundsProperty);
        set => SetProperty(TakesRoundsProperty, value);
    }

    public static readonly PropertyInfo<int> SvBonusProperty = RegisterProperty<int>(nameof(SvBonus));
    /// <summary>
    /// Bonus added to the Success Value after a successful check.
    /// Used by advanced medical skills (Nursing, Doctor) to represent greater expertise.
    /// </summary>
    public int SvBonus
    {
        get => GetProperty(SvBonusProperty);
        set => SetProperty(SvBonusProperty, value);
    }

    // Helper properties for UI
    public bool IsSpell => IsMagic || IsTheology || IsPsionic;
    public bool IsManaSkill => Category == SkillCategory.Mana;
    public bool IsActiveSpell => Category == SkillCategory.Spell || Category == SkillCategory.Theology || Category == SkillCategory.Psionic;
    public bool IsCombatSkill => Category == SkillCategory.Combat;
    public bool IsMedicalSkill => MedicalSkills.IsMedical(Id, Name, Category);

    /// <summary>
    /// Whether the skill can take a full round or longer (design/ACTIONS.md "How Long an Action Takes"): only skills
    /// used through Use Skill (<see cref="Combat.CombatService.UseSkill"/>). Attacks and medical treatment don't honor
    /// it, so combat and medical skills always take one action.
    /// </summary>
    public bool CanTakeLonger => !IsCombatSkill && !IsMedicalSkill;
    public bool CanBeDeleted => Category != SkillCategory.Standard;

    protected override void AddBusinessRules()
    {
        base.AddBusinessRules();

        // Primary attribute is required and must be valid attribute code(s)
        BusinessRules.AddRule(new AttributeValidationRule(PrimaryAttributeProperty, required: true));

        // Secondary and tertiary attributes are optional but must be valid if provided
        BusinessRules.AddRule(new AttributeValidationRule(SecondaryAttributeProperty, required: false));
        BusinessRules.AddRule(new AttributeValidationRule(TertiaryAttributeProperty, required: false));

        // How long it takes (design/ACTIONS.md "How Long an Action Takes"): N rounds is 2 or more, and a
        // skill that takes a full round or longer doesn't also need pre-use concentration (its rounds are that)
        BusinessRules.AddRule(new TakesRule(TakesProperty, TakesRoundsProperty, RequiresPreUseConcentrationProperty, PreUseConcentrationRoundsProperty));
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Dependency(TakesRoundsProperty, TakesProperty));
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Dependency(RequiresPreUseConcentrationProperty, TakesProperty));
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Dependency(PreUseConcentrationRoundsProperty, TakesProperty));
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Dependency(CategoryProperty, TakesProperty));
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Dependency(NameProperty, TakesProperty));
        BusinessRules.AddRule(new Csla.Rules.CommonRules.Dependency(IdProperty, TakesProperty));
    }

    /// <summary>
    /// A skill's <see cref="Takes"/> setting: <see cref="ActionTakes.Rounds"/> needs 2 or more rounds, and a
    /// full-round or longer skill can't also have pre-use concentration rounds.
    /// </summary>
    private sealed class TakesRule : Csla.Rules.BusinessRule
    {
        private readonly Csla.Core.IPropertyInfo _rounds;
        private readonly Csla.Core.IPropertyInfo _requiresPreUse;
        private readonly Csla.Core.IPropertyInfo _preUse;

        public TakesRule(Csla.Core.IPropertyInfo takes, Csla.Core.IPropertyInfo rounds, Csla.Core.IPropertyInfo requiresPreUse,
            Csla.Core.IPropertyInfo preUse) : base(takes)
        {
            _rounds = rounds;
            _requiresPreUse = requiresPreUse;
            _preUse = preUse;
            InputProperties.Add(takes);
            InputProperties.Add(rounds);
            InputProperties.Add(requiresPreUse);
            InputProperties.Add(preUse);
        }

        protected override void Execute(Csla.Rules.IRuleContext context)
        {
            var takes = (ActionTakes)context.InputPropertyValues[PrimaryProperty]!;
            var rounds = (int)context.InputPropertyValues[_rounds]!;
            var preUse = (bool)context.InputPropertyValues[_requiresPreUse]! && (int)context.InputPropertyValues[_preUse]! > 0;
            if (Combat.ActionDuration.Refusal(takes, rounds) is { } refusal)
                context.AddErrorResult(refusal);
            else if (takes != ActionTakes.OneAction && context.Target is SkillDefinitionEdit { CanTakeLonger: false })
                context.AddErrorResult("Combat and medical skills take one action: attacks and treatment don't wait for the end of the round.");
            else if (takes != ActionTakes.OneAction && preUse)
                context.AddErrorResult("A skill that takes a full round or longer has no pre-use concentration: its rounds are the concentration.");
            else if (takes != ActionTakes.OneAction
                     && context.Target is SkillDefinitionEdit { IsPower: true, Power.Speed: PowerSpeed.Instant })
                context.AddErrorResult("An instant takes a phase: one action (design/POWERS.md decision 37).");
        }
    }

    [Create]
    private async Task Create([Inject] IChildDataPortal<Powers.PowerSettingsEdit> powerPortal)
    {
        using (BypassPropertyChecks)
        {
            Id = string.Empty;
            Name = string.Empty;
            Description = null;
            Category = SkillCategory.Other;
            IsSpecialized = false;
            IsMagic = false;
            IsTheology = false;
            IsPsionic = false;
            Untrained = 5;
            Trained = 3;
            PrimaryAttribute = string.Empty;
            SecondaryAttribute = null;
            TertiaryAttribute = null;
            ActionType = ActionType.None;
            TargetValueType = TargetValueType.Fixed;
            DefaultTV = 6;
            OpposedSkillId = null;
            ResultTable = ResultTableType.General;
            AppliesPhysicalityBonus = false;
            RequiresTarget = false;
            RequiresLineOfSight = false;
            // Follows the id and category until the GM picks one (OnPropertyChanged)
            LoadProperty(SightProperty, SkillSightDefaults.For(Id, Name, Category));
            LoadProperty(SightChosenProperty, false);
            IsFreeAction = false;
            IsPassive = false;
            ActionDescription = null;
            RequiresPreUseConcentration = false;
            PreUseConcentrationRounds = 0;
            RequiresPostUseConcentration = false;
            PostUseConcentrationRounds = 0;
            PostUseInterruptionPenaltyRounds = 0;
            Takes = ActionTakes.OneAction;
            TakesRounds = 0;
            SvBonus = 0;
        }
        Power = powerPortal.CreateChild(Category);
        BusinessRules.CheckRules();
        await Task.CompletedTask;
    }

    [Fetch]
    private async Task Fetch(string id, [Inject] ISkillDal dal, [Inject] IChildDataPortal<Powers.PowerSettingsEdit> powerPortal)
    {
        var data = await dal.GetSkillAsync(id)
            ?? throw new InvalidOperationException($"Skill {id} not found");
        LoadFromDto(data, powerPortal);
    }

    private void LoadFromDto(Skill data, IChildDataPortal<Powers.PowerSettingsEdit> powerPortal)
    {
        using (BypassPropertyChecks)
        {
            Id = data.Id;
            Name = data.Name;
            Description = data.Description;
            Category = data.Category;
            IsSpecialized = data.IsSpecialized;
            IsMagic = data.IsMagic;
            IsTheology = data.IsTheology;
            IsPsionic = data.IsPsionic;
            Untrained = data.Untrained;
            Trained = data.Trained;
            PrimaryAttribute = data.PrimaryAttribute;
            SecondaryAttribute = data.SecondaryAttribute;
            TertiaryAttribute = data.TertiaryAttribute;
            ActionType = data.ActionType;
            TargetValueType = data.TargetValueType;
            DefaultTV = data.DefaultTV;
            OpposedSkillId = data.OpposedSkillId;
            ResultTable = data.ResultTable;
            AppliesPhysicalityBonus = data.AppliesPhysicalityBonus;
            RequiresTarget = data.RequiresTarget;
            RequiresLineOfSight = data.RequiresLineOfSight;
            LoadProperty(SightProperty, data.Sight);
            LoadProperty(SightChosenProperty, true);
            IsFreeAction = data.IsFreeAction;
            IsPassive = data.IsPassive;
            ActionDescription = data.ActionDescription;
            RequiresPreUseConcentration = data.RequiresPreUseConcentration;
            PreUseConcentrationRounds = data.PreUseConcentrationRounds;
            RequiresPostUseConcentration = data.RequiresPostUseConcentration;
            PostUseConcentrationRounds = data.PostUseConcentrationRounds;
            PostUseInterruptionPenaltyRounds = data.PostUseInterruptionPenaltyRounds;
            Takes = data.Takes;
            TakesRounds = data.TakesRounds;
            SvBonus = data.SvBonus;
        }
        Power = data.Power is { } power ? powerPortal.FetchChild(power) : powerPortal.CreateChild(data.Category);
        BusinessRules.CheckRules();
    }

    [Insert]
    [Update]
    private async Task Save([Inject] ISkillDal dal)
    {
        // On update, start from the stored skill so fields this object does not expose
        // (ImageUrl, CooldownType, CooldownSeconds, ManaRequirements) survive the save.
        // The SQLite DAL replaces the whole JSON record, so a fresh DTO would wipe them.
        var dto = (!IsNew ? await dal.GetSkillAsync(Id) : null) ?? new Skill();
        dto.Id = Id;
        dto.Name = Name;
        dto.Description = Description;
        dto.Category = Category;
        dto.IsSpecialized = IsSpecialized;
        dto.IsMagic = IsMagic;
        dto.IsTheology = IsTheology;
        dto.IsPsionic = IsPsionic;
        dto.Untrained = Untrained;
        dto.Trained = Trained;
        dto.PrimaryAttribute = PrimaryAttribute;
        dto.SecondaryAttribute = SecondaryAttribute;
        dto.TertiaryAttribute = TertiaryAttribute;
        dto.ActionType = ActionType;
        dto.TargetValueType = TargetValueType;
        dto.DefaultTV = DefaultTV;
        dto.OpposedSkillId = OpposedSkillId;
        dto.ResultTable = ResultTable;
        dto.AppliesPhysicalityBonus = AppliesPhysicalityBonus;
        dto.RequiresTarget = RequiresTarget;
        dto.RequiresLineOfSight = RequiresLineOfSight;
        dto.Sight = Sight;
        dto.IsFreeAction = IsFreeAction;
        dto.IsPassive = IsPassive;
        dto.ActionDescription = ActionDescription;
        dto.RequiresPreUseConcentration = RequiresPreUseConcentration;
        dto.PreUseConcentrationRounds = PreUseConcentrationRounds;
        dto.RequiresPostUseConcentration = RequiresPostUseConcentration;
        dto.PostUseConcentrationRounds = PostUseConcentrationRounds;
        dto.PostUseInterruptionPenaltyRounds = PostUseInterruptionPenaltyRounds;
        dto.Takes = Takes;
        dto.TakesRounds = Takes == ActionTakes.Rounds ? TakesRounds : 0;
        dto.SvBonus = SvBonus;
        // Only a power keeps its settings (a skill moved out of a power's category drops them)
        dto.Power = IsPower ? Power.ToDto() : null;

        await dal.SaveSkillAsync(dto);
    }

    [Delete]
    private async Task Delete(string id, [Inject] ISkillDal dal)
    {
        // Prevent deletion of core attribute skills
        var skill = await dal.GetSkillAsync(id);
        if (skill != null && skill.Category == SkillCategory.Standard)
        {
            throw new InvalidOperationException("Core attribute skills cannot be deleted.");
        }
        
        await dal.DeleteSkillAsync(id);
    }
}
