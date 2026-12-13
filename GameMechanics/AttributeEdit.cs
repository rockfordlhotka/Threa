using System;
using System.Collections.Generic;
using System.Linq;
using Csla;
using Threa.Dal.Dto;

namespace GameMechanics
{
  [Serializable]
  public class AttributeEdit : BusinessBase<AttributeEdit>
  {
    public static readonly PropertyInfo<string> NameProperty = RegisterProperty<string>(nameof(Name));
    public string Name
    {
      get => GetProperty(NameProperty);
      private set => LoadProperty(NameProperty, value);
    }

    public static readonly PropertyInfo<int> ValueProperty = RegisterProperty<int>(nameof(Value));
    public int Value
    {
      get => GetProperty(ValueProperty);
      set => SetProperty(ValueProperty, value);
    }

    public static readonly PropertyInfo<int> BaseValueProperty = RegisterProperty<int>(nameof(BaseValue));
    public int BaseValue
    {
      get => GetProperty(BaseValueProperty);
      set => SetProperty(BaseValueProperty, value);
    }

    public static readonly PropertyInfo<int> SpeciesModifierProperty = RegisterProperty<int>(nameof(SpeciesModifier));
    public int SpeciesModifier
    {
      get => GetProperty(SpeciesModifierProperty);
      private set => LoadProperty(SpeciesModifierProperty, value);
    }

    /// <summary>
    /// Updates the species modifier and recalculates the final value.
    /// This is called when the character's species changes.
    /// </summary>
    internal void UpdateSpeciesModifier(int newModifier)
    {
      using (BypassPropertyChecks)
      {
        LoadProperty(SpeciesModifierProperty, newModifier);
      }
      // Trigger recalculation of Value
      BusinessRules.CheckRules();
    }

    /// <summary>
    /// Rerolls the base value for this attribute. Should only be called during character creation.
    /// </summary>
    internal void RerollBaseValue(IDiceRoller dice)
    {
      using (BypassPropertyChecks)
      {
        // Roll base value: 4dF + 10
        LoadProperty(BaseValueProperty, 10 + dice.Roll4dF());
      }
      // Trigger recalculation of Value
      BusinessRules.CheckRules();
    }

    /// <summary>The character this attribute belongs to (null while it isn't in one).</summary>
    private CharacterEdit? Character => (Parent as AttributeEditList)?.Parent as CharacterEdit;

    /// <summary>Re-runs this attribute's rules (they read the character's flags).</summary>
    internal void RecheckRules() => BusinessRules.CheckRules(BaseValueProperty);

    /// <summary>
    /// Whether the character is still being created (not yet activated, <see cref="CharacterEdit.Activate"/>).
    /// </summary>
    public bool InCreation => Character?.IsPlayable != true;

    /// <summary>
    /// Whether the caller can change the base value: during creation, or a game master or
    /// administrator at any time (the GM's character sheet). Once a character is activated its
    /// player can't change its attributes.
    /// </summary>
    public bool IsBaseValueEditable => InCreation || Security.ThreaPrincipal.IsStaff(ApplicationContext?.User);

    public override bool CanWriteProperty(Csla.Core.IPropertyInfo property)
    {
      if (property == BaseValueProperty && !IsBaseValueEditable)
        return false;
      return base.CanWriteProperty(property);
    }

    protected override void AddBusinessRules()
    {
      base.AddBusinessRules();
      // Recalculate Value when BaseValue changes
      BusinessRules.AddRule(new RecalculateValue());
      BusinessRules.AddRule(new CreationRange());
      BusinessRules.AddRule(new LowestBase());
    }

    /// <summary>
    /// No base value goes below <see cref="GameRules.LowestAttributeBase"/>, for any character. Like the
    /// other rules it runs when the value changes, not when a character is loaded, so a stored value
    /// below it (old spawned NPCs have base 0 beside their real Value) doesn't stop saves of a
    /// character nobody edited.
    /// </summary>
    private class LowestBase : Csla.Rules.BusinessRule
    {
      public LowestBase() : base(BaseValueProperty)
      {
        InputProperties.Add(BaseValueProperty);
      }

      protected override void Execute(Csla.Rules.IRuleContext context)
      {
        var target = (AttributeEdit)context.Target;
        // A player character in creation has the narrower creation range, which says it already
        if (target.InCreation && target.Character?.IsNpc != true)
          return;
        if (target.BaseValue < GameRules.LowestAttributeBase)
          context.AddErrorResult($"{target.Name} must be at least {GameRules.LowestAttributeBase}.");
      }
    }

    /// <summary>
    /// While a player character is being created a base value stays within what the dice can roll
    /// (<see cref="GameRules.MinAttributeBase"/>-<see cref="GameRules.MaxAttributeBase"/>). NPCs and
    /// templates are the GM's and can go beyond it (a monster's STR 18).
    /// </summary>
    private class CreationRange : Csla.Rules.BusinessRule
    {
      public CreationRange() : base(BaseValueProperty)
      {
        InputProperties.Add(BaseValueProperty);
      }

      protected override void Execute(Csla.Rules.IRuleContext context)
      {
        var target = (AttributeEdit)context.Target;
        if (!target.InCreation || target.Character?.IsNpc == true)
          return;
        if (target.BaseValue < GameRules.MinAttributeBase || target.BaseValue > GameRules.MaxAttributeBase)
          context.AddErrorResult(
            $"{target.Name} must be between {GameRules.MinAttributeBase} and {GameRules.MaxAttributeBase}.");
      }
    }

    private class RecalculateValue : Csla.Rules.BusinessRule
    {
      public RecalculateValue() : base(BaseValueProperty)
      {
        InputProperties.Add(BaseValueProperty);
        InputProperties.Add(SpeciesModifierProperty);
        AffectedProperties.Add(ValueProperty);
      }

      protected override void Execute(Csla.Rules.IRuleContext context)
      {
        var target = (AttributeEdit)context.Target;
        var newValue = target.BaseValue + target.SpeciesModifier;
        context.AddOutValue(ValueProperty, newValue);
      }
    }

    [CreateChild]
    private void Create(string name, [Inject] IDiceRoller dice)
    {
      Create(name, 0, dice);
    }

    [CreateChild]
    private void Create(string name, int speciesModifier, [Inject] IDiceRoller dice)
    {
      using (BypassPropertyChecks)
      {
        Name = name;
        LoadProperty(SpeciesModifierProperty, speciesModifier);
        // Roll base value: 4dF + 10 (no modifier)
        LoadProperty(BaseValueProperty, 10 + dice.Roll4dF());
        // Apply species modifier to get actual value
        LoadProperty(ValueProperty, BaseValue + SpeciesModifier);
      }
    }

    [FetchChild]
    private void Fetch(CharacterAttribute attribute)
    {
      Fetch(attribute, null);
    }

    [FetchChild]
    private void Fetch(CharacterAttribute attribute, Reference.SpeciesInfo? species)
    {
      using (BypassPropertyChecks)
      {
        Name = attribute.Name;
        // Load the base value (without species modifier)
        LoadProperty(BaseValueProperty, attribute.BaseValue);
        // Load or calculate species modifier
        LoadProperty(SpeciesModifierProperty, species?.GetModifier(Name) ?? 0);
        // Calculate final value
        LoadProperty(ValueProperty, attribute.Value);
      }
    }

    [InsertChild]
    [UpdateChild]
    private void InsertUpdate(List<CharacterAttribute> attributes)
    {
      using (BypassPropertyChecks)
      {
        // Find or create the attribute entry
        var item = attributes.FirstOrDefault(r => r.Name == Name);
        if (item == null)
        {
          item = new CharacterAttribute
          {
            Name = Name
          };
          attributes.Add(item);
        }
        
        // Save both base value and final calculated value
        item.BaseValue = BaseValue;
        item.Value = Value;
      }
    }

    [DeleteSelfChild]
    private void Delete(List<CharacterAttribute> attributes)
    {
      if (IsNew) return;
      attributes.Remove(attributes.Where(r => r.Name == Name).First());
    }
  }
}
