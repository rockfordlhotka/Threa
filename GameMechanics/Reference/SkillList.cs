using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using Csla.Core;
using GameMechanics.Powers;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Reference
{
  [Serializable]
  public class SkillList : ReadOnlyListBase<SkillList, SkillInfo>
  {
    [Fetch]
    private async Task Fetch([Inject] ISkillDal skillDal, [Inject] IChildDataPortal<SkillInfo> skillPortal)
    {
      var skills = await skillDal.GetAllSkillsAsync();

      using (LoadListMode)
      {
        foreach (var skill in skills.OrderBy(s => s.Category).ThenBy(s => s.Name))
        {
          Add(skillPortal.FetchChild(skill));
        }
      }
    }
  }

  [Serializable]
  public class SkillInfo : ReadOnlyBase<SkillInfo>
  {
    public static readonly PropertyInfo<string> IdProperty = RegisterProperty<string>(nameof(Id));
    public string Id
    {
      get => GetProperty(IdProperty);
      private set => LoadProperty(IdProperty, value);
    }

    public static readonly PropertyInfo<SkillCategory> CategoryProperty = RegisterProperty<SkillCategory>(nameof(Category));
    public SkillCategory Category
    {
      get => GetProperty(CategoryProperty);
      private set => LoadProperty(CategoryProperty, value);
    }

    public static readonly PropertyInfo<string> NameProperty = RegisterProperty<string>(nameof(Name));
    public string Name
    {
      get => GetProperty(NameProperty);
      private set => LoadProperty(NameProperty, value);
    }

    public static readonly PropertyInfo<string?> DescriptionProperty = RegisterProperty<string?>(nameof(Description));
    public string? Description
    {
      get => GetProperty(DescriptionProperty);
      private set => LoadProperty(DescriptionProperty, value);
    }

    public static readonly PropertyInfo<bool> IsStandardProperty = RegisterProperty<bool>(nameof(IsStandard));
    public bool IsStandard
    {
      get => GetProperty(IsStandardProperty);
      private set => LoadProperty(IsStandardProperty, value);
    }

    public static readonly PropertyInfo<bool> IsSpecializedProperty = RegisterProperty<bool>(nameof(IsSpecialized));
    public bool IsSpecialized
    {
      get => GetProperty(IsSpecializedProperty);
      private set => LoadProperty(IsSpecializedProperty, value);
    }

    public static readonly PropertyInfo<bool> IsMagicProperty = RegisterProperty<bool>(nameof(IsMagic));
    public bool IsMagic
    {
      get => GetProperty(IsMagicProperty);
      private set => LoadProperty(IsMagicProperty, value);
    }

    public static readonly PropertyInfo<bool> IsTheologyProperty = RegisterProperty<bool>(nameof(IsTheology));
    public bool IsTheology
    {
      get => GetProperty(IsTheologyProperty);
      private set => LoadProperty(IsTheologyProperty, value);
    }

    public static readonly PropertyInfo<bool> IsPsionicProperty = RegisterProperty<bool>(nameof(IsPsionic));
    public bool IsPsionic
    {
      get => GetProperty(IsPsionicProperty);
      private set => LoadProperty(IsPsionicProperty, value);
    }

    public static readonly PropertyInfo<int> UntrainedProperty = RegisterProperty<int>(nameof(Untrained));
    public int Untrained
    {
      get => GetProperty(UntrainedProperty);
      private set => LoadProperty(UntrainedProperty, value);
    }

    public static readonly PropertyInfo<int> TrainedProperty = RegisterProperty<int>(nameof(Trained));
    public int Trained
    {
      get => GetProperty(TrainedProperty);
      private set => LoadProperty(TrainedProperty, value);
    }

    public static readonly PropertyInfo<string> PrimaryAttributeProperty = RegisterProperty<string>(nameof(PrimaryAttribute));
    public string PrimaryAttribute
    {
      get => GetProperty(PrimaryAttributeProperty);
      private set => LoadProperty(PrimaryAttributeProperty, value);
    }

    public static readonly PropertyInfo<string?> SecondaryAttributeProperty = RegisterProperty<string?>(nameof(SecondaryAttribute));
    public string? SecondaryAttribute
    {
      get => GetProperty(SecondaryAttributeProperty);
      private set => LoadProperty(SecondaryAttributeProperty, value);
    }

    public static readonly PropertyInfo<string?> TertiaryAttributeProperty = RegisterProperty<string?>(nameof(TertiaryAttribute));
    public string? TertiaryAttribute
    {
      get => GetProperty(TertiaryAttributeProperty);
      private set => LoadProperty(TertiaryAttributeProperty, value);
    }

    public static readonly PropertyInfo<bool> RequiresPreUseConcentrationProperty = RegisterProperty<bool>(nameof(RequiresPreUseConcentration));
    public bool RequiresPreUseConcentration
    {
      get => GetProperty(RequiresPreUseConcentrationProperty);
      private set => LoadProperty(RequiresPreUseConcentrationProperty, value);
    }

    public static readonly PropertyInfo<int> PreUseConcentrationRoundsProperty = RegisterProperty<int>(nameof(PreUseConcentrationRounds));
    public int PreUseConcentrationRounds
    {
      get => GetProperty(PreUseConcentrationRoundsProperty);
      private set => LoadProperty(PreUseConcentrationRoundsProperty, value);
    }

    public static readonly PropertyInfo<bool> RequiresPostUseConcentrationProperty = RegisterProperty<bool>(nameof(RequiresPostUseConcentration));
    public bool RequiresPostUseConcentration
    {
      get => GetProperty(RequiresPostUseConcentrationProperty);
      private set => LoadProperty(RequiresPostUseConcentrationProperty, value);
    }

    public static readonly PropertyInfo<int> PostUseConcentrationRoundsProperty = RegisterProperty<int>(nameof(PostUseConcentrationRounds));
    public int PostUseConcentrationRounds
    {
      get => GetProperty(PostUseConcentrationRoundsProperty);
      private set => LoadProperty(PostUseConcentrationRoundsProperty, value);
    }

    public static readonly PropertyInfo<int> PostUseInterruptionPenaltyRoundsProperty = RegisterProperty<int>(nameof(PostUseInterruptionPenaltyRounds));
    public int PostUseInterruptionPenaltyRounds
    {
      get => GetProperty(PostUseInterruptionPenaltyRoundsProperty);
      private set => LoadProperty(PostUseInterruptionPenaltyRoundsProperty, value);
    }

    public static readonly PropertyInfo<MobileList<string>> ManaSchoolsProperty = RegisterProperty<MobileList<string>>(nameof(ManaSchools));
    /// <summary>
    /// The ids of the magic schools whose mana the skill's power costs, <see cref="PowerPools.AnySchoolId"/>
    /// for mana of any one school. Empty for a skill that costs no mana.
    /// </summary>
    public IReadOnlyList<string> ManaSchools => GetProperty(ManaSchoolsProperty)!;

    [FetchChild]
    private void Fetch(Skill skill)
    {
      LoadProperty(ManaSchoolsProperty, new MobileList<string>(
        (skill.Power?.PoolCosts ?? []).Select(c => PowerPools.SchoolOf(c.Pool)).OfType<string>().Distinct()));
      Id = skill.Id;
      Name = skill.Name;
      Description = skill.Description;
      Category = skill.Category;
      IsStandard = skill.Category == SkillCategory.Standard;
      IsSpecialized = skill.IsSpecialized;
      IsMagic = skill.IsMagic;
      IsTheology = skill.IsTheology;
      IsPsionic = skill.IsPsionic;
      Untrained = skill.Untrained;
      Trained = skill.Trained;
      PrimaryAttribute = skill.PrimaryAttribute;
      SecondaryAttribute = skill.SecondaryAttribute;
      TertiaryAttribute = skill.TertiaryAttribute;
      RequiresPreUseConcentration = skill.RequiresPreUseConcentration;
      PreUseConcentrationRounds = skill.PreUseConcentrationRounds;
      RequiresPostUseConcentration = skill.RequiresPostUseConcentration;
      PostUseConcentrationRounds = skill.PostUseConcentrationRounds;
      PostUseInterruptionPenaltyRounds = skill.PostUseInterruptionPenaltyRounds;
    }
  }
}
