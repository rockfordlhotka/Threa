using Csla;
using GameMechanics.Reference;
using System;
using Threa.Dal.Dto;

namespace GameMechanics
{
  [Serializable]
  public class Fatigue : BusinessBase<Fatigue>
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

    /// <summary>
    /// VIT damage taken when FAT drops to 0 or below (in addition to any overflow).
    /// </summary>
    public const int FatigueZeroVitalityDamage = 2;

    public void EndOfRound()
    {
      // Passive FAT recovery depends on current VIT level:
      // VIT >= 5: 1 per round (here)
      // VIT = 4: 1 per minute (handled in TimeManager)
      // VIT = 3: 1 per 30 minutes (handled in TimeManager)
      // VIT = 2: 1 per hour (handled in TimeManager)
      // VIT <= 1: No recovery
      if (Value < BaseValue && Character.Vitality.Value >= 5)
      {
        PendingHealing += 1;
      }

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
        if (Value <= 0)
        {
          // FAT is already 0: further FAT damage has no effect (no VIT overflow,
          // no 2 VIT). See GAME_RULES_SPECIFICATION.md "FAT = 0".
          PendingDamage = 0;
        }
        else
        {
          int damage = (PendingDamage + 1) / 2; // Round up: 1->1, 2->1, 3->2, 4->2, 5->3
          PendingDamage -= damage;
          Value -= damage;
          if (Value <= 0)
            Character.Vitality.PendingDamage += DroppedToZero();
        }
      }

      CheckFocusRolls();
    }

    /// <summary>
    /// Spends FAT at once (an action's cost, see <see cref="ActionPoints.Pay"/>). Spending the
    /// last of it is FAT dropping to 0: the FAT-0 penalty applies, and because the character did
    /// it to themselves by acting, the VIT damage is taken at once, not through the pending pool.
    /// With FAT already at 0 there's nothing left to spend.
    /// </summary>
    public void Spend(int amount)
    {
      if (amount <= 0 || Value <= 0)
        return;
      Value -= amount;
      if (Value <= 0)
        Character.Vitality.TakeDamageNow(DroppedToZero());
    }

    /// <summary>
    /// FAT just dropped to 0 or below: sets FAT to 0 and returns the VIT damage, the excess plus
    /// 2 (GAME_RULES_SPECIFICATION.md "FAT = 0"). The excess includes FAT damage still pending
    /// (already taken, just not applied yet), so a hit for 5 on FAT 3 costs 2 + 2 VIT however
    /// the pending pool is spread over rounds.
    /// </summary>
    private int DroppedToZero()
    {
      int overflow = -Value + PendingDamage;
      Value = 0;
      PendingDamage = 0;
      return overflow + FatigueZeroVitalityDamage;
    }

    private void CheckFocusRolls()
    {
      // Low FAT effects per GAME_RULES_SPECIFICATION.md:
      // - FAT = 0: Character passes out
      // - FAT = 1: Focus check TV 12 required to stay conscious
      // - FAT = 2: Focus check TV 7 required to stay conscious
      // - FAT = 3: Focus check TV 5 required to stay conscious
      // - FAT >= 4: No check required
      var passedOut = false;
      if (Value <= 0)
        passedOut = true;
      else if (Value == 1 && !Character.Skills.SkillCheck("Focus", 12).Success)
        passedOut = true;
      else if (Value == 2 && !Character.Skills.SkillCheck("Focus", 7).Success)
        passedOut = true;
      else if (Value == 3 && !Character.Skills.SkillCheck("Focus", 5).Success)
        passedOut = true;

      if (passedOut)
        Character.IsPassedOut = true;
    }

    internal void CalculateBase(CharacterEdit character)
    {
      var end = character.GetAttribute("END");
      var wil = character.GetAttribute("WIL");
      BaseValue = end + wil - 5;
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
        Value = existing.FatValue;
        BaseValue = existing.FatBaseValue;
        PendingDamage = existing.FatPendingDamage;
        PendingHealing = existing.FatPendingHealing;
      }
    }

    [UpdateChild]
    [InsertChild]
    private void Update(Character existing)
    {
      existing.FatValue = Value;
      existing.FatBaseValue = BaseValue;
      existing.FatPendingDamage = PendingDamage;
      existing.FatPendingHealing = PendingHealing;
    }
  }
}
