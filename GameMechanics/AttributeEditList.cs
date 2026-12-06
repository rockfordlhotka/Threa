using Csla;
using GameMechanics.Reference;
using System;
using System.Collections.Generic;
using System.Linq;
using Threa.Dal.Dto;

namespace GameMechanics
{
  [Serializable]
  public class AttributeEditList : BusinessListBase<AttributeEditList, AttributeEdit>
  {
    private static readonly string[] AttributeNames = ["STR", "DEX", "END", "INT", "ITT", "WIL", "PHY", "SOC"];

    private int _initialSum;
    public int InitialSum => _initialSum;

    public int CurrentSum => this.Sum(a => a.BaseValue);

    // InitialSum lives in a plain field, so it's carried across a clone (every save clones);
    // without it the saved copy would fail the attribute-sum rule
    private const string InitialSumState = "threa.initialSum";

    protected override void OnGetState(Csla.Serialization.Mobile.SerializationInfo info)
    {
      base.OnGetState(info);
      info.AddValue(InitialSumState, _initialSum);
    }

    protected override void OnSetState(Csla.Serialization.Mobile.SerializationInfo info)
    {
      base.OnSetState(info);
      if (info.Values.ContainsKey(InitialSumState))
        _initialSum = info.GetValue<int>(InitialSumState);
    }

    /// <summary>
    /// Rerolls all attribute base values. Should only be called during character creation.
    /// </summary>
    public void RerollAttributes(IDiceRoller dice)
    {
      if (this.Any(a => !a.IsBaseValueEditable))
        throw new InvalidOperationException("Attributes can't be rerolled once the character is active.");
      foreach (var attribute in this)
      {
        attribute.RerollBaseValue(dice);
      }

      _initialSum = this.Sum(a => a.BaseValue);
    }

    /// <summary>
    /// Re-runs the attributes' rules after something they depend on changed on the character
    /// (activated, made an NPC or template).
    /// </summary>
    internal void RecheckRules()
    {
      foreach (var attribute in this)
        attribute.RecheckRules();
    }

    protected override void OnChildChanged(Csla.Core.ChildChangedEventArgs e)
    {
      base.OnChildChanged(e);
      // Notify parent (CharacterEdit) to recalculate FAT/VIT when attributes change
      if (Parent is CharacterEdit character)
      {
        character.Fatigue.CalculateBase(character);
        character.Vitality.CalculateBase(character);
      }
    }

    /// <summary>
    /// Creates attributes with no species modifiers (Human baseline).
    /// </summary>
    [CreateChild]
    private void Create([Inject] IChildDataPortal<AttributeEdit> attributePortal)
    {
      foreach (var name in AttributeNames)
        Add(attributePortal.CreateChild(name, 0));

      _initialSum = this.Sum(a => a.BaseValue);
    }

    /// <summary>
    /// Creates attributes with species-specific modifiers.
    /// </summary>
    [CreateChild]
    private void Create(SpeciesInfo species, [Inject] IChildDataPortal<AttributeEdit> attributePortal)
    {
      foreach (var name in AttributeNames)
      {
        int modifier = species?.GetModifier(name) ?? 0;
        Add(attributePortal.CreateChild(name, modifier));
      }

      _initialSum = this.Sum(a => a.BaseValue);
    }

    [FetchChild]
    private void Fetch(List<CharacterAttribute> list, [Inject] IChildDataPortal<AttributeEdit> attributePortal)
    {
      Fetch(list, null, attributePortal);
    }

    [FetchChild]
    private void Fetch(List<CharacterAttribute> list, Reference.SpeciesInfo? species, [Inject] IChildDataPortal<AttributeEdit> attributePortal)
    {
      if (list == null)
      {
        Create(attributePortal);
      }
      else
      {
        using (LoadListMode)
        {
          foreach (var item in list)
            Add(attributePortal.FetchChild(item, species));
        }

        _initialSum = this.Sum(a => a.BaseValue);
      }
    }
  }
}
