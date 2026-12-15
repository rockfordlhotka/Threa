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

    public void EndOfRound(Csla.IChildDataPortal<EffectRecord>? effectPortal = null, IDiceRoller? dice = null)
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
              var location = dice != null ? EffectList.GetRandomLocation(dice) : EffectList.GetRandomLocation();
              Effects.Behaviors.WoundBehavior.TakeWound(Character, location, effectPortal);
            }
          }
        }
      }

      // Passing out at low VIT is checked for the whole character after both pools
      // (Consciousness.EndOfRound, from CharacterEdit.EndOfRound)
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
        PendingSelfDamage = existing.VitPendingSelfDamage;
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
      existing.VitPendingSelfDamage = PendingSelfDamage;
      existing.VitPendingHealing = PendingHealing;
    }
  }
}
