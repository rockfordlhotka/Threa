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

    public static readonly PropertyInfo<int> PendingSelfDamageProperty = RegisterProperty<int>(nameof(PendingSelfDamage));
    /// <summary>
    /// How much of <see cref="PendingDamage"/> the character did to themselves (a power paid in FAT, a Drive's VIT, mana
    /// gathering): not "hurt" for an item's trigger (design/POWERS.md "Built (stage 3d)"). Saved; never more than the pending damage.
    /// </summary>
    public int PendingSelfDamage
    {
      get => GetProperty(PendingSelfDamageProperty);
      private set => SetProperty(PendingSelfDamageProperty, value);
    }

    /// <summary>Damage the character does to themselves, into the pending pool (<see cref="PendingSelfDamage"/>).</summary>
    public void AddSelfDamage(int amount)
    {
      if (amount <= 0)
        return;
      PendingDamage += amount;
      PendingSelfDamage += amount;
    }

    /// <summary>Whether damage someone or something else did is pending (more pending than the character did to themselves).</summary>
    public bool HurtPending => PendingDamage > PendingSelfDamage;

    /// <summary>After the pool applied: what's self-inflicted is never more than what's still pending.</summary>
    internal void SettleSelfDamage() => PendingSelfDamage = Math.Clamp(PendingSelfDamage, 0, Math.Max(0, PendingDamage));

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

      // Passing out at low FAT is checked for the whole character after both pools
      // (Consciousness.EndOfRound, from CharacterEdit.EndOfRound)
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
        PendingSelfDamage = existing.FatPendingSelfDamage;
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
      existing.FatPendingSelfDamage = PendingSelfDamage;
      existing.FatPendingHealing = PendingHealing;
    }
  }
}
