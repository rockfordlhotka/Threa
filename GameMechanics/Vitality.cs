using Csla;
using GameMechanics.Effects;
using GameMechanics.Reference;
using System;
using Threa.Dal.Dto;

namespace GameMechanics
{
  [Serializable]
  public class Vitality : BusinessBase<Vitality>
  {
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
      private set => LoadProperty(BaseValueProperty, value);
    }

    public static readonly PropertyInfo<int> PendingDamageProperty = RegisterProperty<int>(nameof(PendingDamage));
    public int PendingDamage
    {
      get => GetProperty(PendingDamageProperty);
      set => SetProperty(PendingDamageProperty, value);
    }

    public static readonly PropertyInfo<int> PendingHealingProperty = RegisterProperty<int>(nameof(PendingHealing));
    public int PendingHealing
    {
      get => GetProperty(PendingHealingProperty);
      set => SetProperty(PendingHealingProperty, value);
    }

    private CharacterEdit Character
    {
      get => (CharacterEdit)Parent;
    }

    public void EndOfRound(Csla.IChildDataPortal<EffectRecord>? effectPortal = null)
    {
      // Note: VIT does NOT have passive recovery like FAT does
      // VIT healing comes from spells, potions, or hourly recovery

      // Apply half of pending healing (rounded up to ensure pool reaches zero)
      if (PendingHealing > 0)
      {
        int heal = (PendingHealing + 1) / 2; // Round up: 1->1, 2->1, 3->2, 4->2, 5->3
        PendingHealing -= heal;
        // Only apply healing up to max
        Value = Math.Min(BaseValue, Value + heal);
      }

      // Apply half of pending damage (rounded up to ensure pool reaches zero)
      if (PendingDamage > 0)
      {
        int damage = (PendingDamage + 1) / 2; // Round up: 1->1, 2->1, 3->2, 4->2, 5->3
        PendingDamage -= damage;
        Value -= damage;
        // cascade overflow to wounds
        if (Value < 0)
        {
          var overflow = -Value;
          Value = 0;
          if (effectPortal != null)
          {
            for (int i = 0; i < overflow; i++)
            {
              var location = EffectList.GetRandomLocation();
              Effects.Behaviors.WoundBehavior.TakeWound(Character, location, effectPortal);
            }
          }
        }
      }

      CheckFocusRolls();
    }

    /// <summary>
    /// Takes VIT damage at once instead of through the pending pool (FAT driven to 0 by the
    /// character's own action). VIT stops at 0; damage beyond that goes into the pending pool,
    /// where the end of the round turns it into wounds as usual.
    /// </summary>
    public void TakeDamageNow(int amount)
    {
      if (amount <= 0)
        return;
      int now = Math.Min(amount, Math.Max(0, Value));
      Value -= now;
      PendingDamage += amount - now;
    }

    private void CheckFocusRolls()
    {
      // Low VIT effects per GAME_RULES_SPECIFICATION.md:
      // - VIT = 0: Character dies (handled elsewhere)
      // - VIT = 1: Character cannot perform actions (passes out)
      // - VIT = 2: Focus check TV 12 required to stay conscious
      // - VIT = 3: Focus check TV 7 required to stay conscious
      // - VIT >= 4: No check required
      var passedOut = false;
      if (Value <= 1)
        passedOut = true;
      else if (Value == 2 && !Character.Skills.SkillCheck("Focus", 12).Success)
        passedOut = true;
      else if (Value == 3 && !Character.Skills.SkillCheck("Focus", 7).Success)
        passedOut = true;

      if (passedOut)
        Character.IsPassedOut = true;
    }

    internal void CalculateBase(CharacterEdit character)
    {
      BaseValue = character.GetAttribute("STR") * 2 - 5;
    }

    [CreateChild]
    private void Create(CharacterEdit character)
    {
      CalculateBase(character);
      Value = BaseValue;
    }

    [FetchChild]
    private void Fetch(Character existing)
    {
      using (BypassPropertyChecks)
      {
        Value = existing.VitValue;
        BaseValue = existing.VitBaseValue;
        PendingDamage = existing.VitPendingDamage;
        PendingHealing = existing.VitPendingHealing;
      }
    }

    [UpdateChild]
    [InsertChild]
    private void Update(Character existing)
    {
      existing.VitValue = Value;
      existing.VitBaseValue = BaseValue;
      existing.VitPendingDamage = PendingDamage;
      existing.VitPendingHealing = PendingHealing;
    }
  }
}
