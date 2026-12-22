using Csla;
using System;
using Threa.Dal.Dto;

namespace GameMechanics
{
  /// <summary>
  /// Type of action cost payment method.
  /// </summary>
  public enum ActionCostType
  {
    /// <summary>1 AP + 1 FAT (standard action cost)</summary>
    OneAPOneFat,
    /// <summary>2 AP (fatigue-free action cost)</summary>
    TwoAP
  }

  [Serializable]
  public class ActionPoints : BusinessBase<ActionPoints>
  {
    private CharacterEdit Character => (CharacterEdit)Parent!;

    public static readonly PropertyInfo<int> AvailableProperty = RegisterProperty<int>(nameof(Available));
    public int Available
    {
      get => GetProperty(AvailableProperty);
      set => SetProperty(AvailableProperty, value);
    }

    public static readonly PropertyInfo<int> LockedProperty = RegisterProperty<int>(nameof(Locked));
    public int Locked
    {
      get => GetProperty(LockedProperty);
      set => SetProperty(LockedProperty, value);
    }

    public static readonly PropertyInfo<int> SpentProperty = RegisterProperty<int>(nameof(Spent));
    public int Spent
    {
      get => GetProperty(SpentProperty);
      set => SetProperty(SpentProperty, value);
    }

    public static readonly PropertyInfo<int> MaxProperty = RegisterProperty<int>(nameof(Max));
    public int Max
    {
      get => GetProperty(MaxProperty);
      private set => LoadProperty(MaxProperty, value);
    }

    public static readonly PropertyInfo<int> RecoveryProperty = RegisterProperty<int>(nameof(Recovery));
    public int Recovery
    {
      get => GetProperty(RecoveryProperty);
      private set => LoadProperty(RecoveryProperty, value);
    }

    public static readonly PropertyInfo<int> ActionsTakenThisRoundProperty = RegisterProperty<int>(nameof(ActionsTakenThisRound));
    /// <summary>
    /// Number of actions taken this round. After the first action, subsequent actions take a -1 AS penalty.
    /// </summary>
    public int ActionsTakenThisRound
    {
      get => GetProperty(ActionsTakenThisRoundProperty);
      set => SetProperty(ActionsTakenThisRoundProperty, value);
    }

    /// <summary>
    /// The AS penalty for multiple actions this round. -1 after first action.
    /// </summary>
    public int MultiActionPenalty => ActionsTakenThisRound > 0 ? -1 : 0;

    public void EndOfRound()
    {
      // Recovery uses the character's current FAT (after this round's pending
      // damage/healing has been applied), not maximum FAT.
      if (Parent is CharacterEdit character)
        RecalculateRecovery(character);

      // AP held by a full-round action (a rest, a full-round sprint) comes back in full. Recovery can bring Available up to Max but not
      // past it, and never takes away AP a character already has above Max (ACTION_POINTS.md:
      // recovered AP can't exceed Max AP; Max isn't a cap on Available itself).
      var restored = Available + Locked;
      var recovered = Math.Max(0, Math.Min(Recovery, Max - restored));
      Available = restored + recovered;
      Spent = 0;
      ActionsTakenThisRound = 0; // Reset action count at end of round
      Locked = 0;
    }

    /// <summary>
    /// Ends the round's AP bookkeeping without a round passing (combat started or ended): AP
    /// locked by resting comes back, and the action count and spent AP start over. No recovery
    /// from FAT: no time passed. Combat's start and end refill AP to Max on top of this
    /// (<see cref="RefillToMax"/>), which the time system's round-state clear does for every
    /// character at the table.
    /// </summary>
    public void ClearRoundState()
    {
      Available += Locked;
      Locked = 0;
      Spent = 0;
      ActionsTakenThisRound = 0;
    }

    /// <summary>
    /// Refills AP to Max: Available becomes the most of what it is and Max (Rocky 2026-12-22:
    /// combat's start and end refill every character at the table to Max AP). A character
    /// holding more than Max keeps the surplus - Max isn't a cap on Available - and AP locked by
    /// a full-round action is not refilled on top of (it comes back in full with
    /// <see cref="ClearRoundState"/> or <see cref="ReleaseHeld"/>).
    /// </summary>
    public void RefillToMax()
    {
      Available = Math.Max(Available, Max);
    }


    /// <summary>
    /// Whether the character can rest this round: they haven't spent AP on anything yet
    /// (ACTION_POINTS.md "Rest Action": resting is instead of acting) and have AP to rest with.
    /// </summary>
    public bool CanRest => Spent == 0 && ActionsTakenThisRound == 0 && Available >= 1;

    /// <summary>
    /// Pays for a rest with <paramref name="points"/> AP (spent, not counted as an action) and holds
    /// the rest of the character's available AP until the end of the round (it comes back in full
    /// then). Not allowed once the character has acted or spent AP this round. The FAT it recovers
    /// isn't queued here: a rest is a full-round action, and its recovery lands when it completes at
    /// the end of the round (<see cref="Combat.CombatService.Rest"/>, <see cref="Combat.FullRoundActions"/>).
    /// </summary>
    public void Rest(int points)
    {
      if (points < 1)
        throw new ArgumentOutOfRangeException(nameof(points), "Rest with at least 1 AP");
      if (Available < points)
        throw new InvalidOperationException("Insufficient AP");
      if (Spent > 0 || ActionsTakenThisRound > 0)
        throw new InvalidOperationException("Action already taken");
      Available -= points;
      Spent += points;
      HoldRestOfRound();
    }

    /// <summary>
    /// Holds the rest of the character's available AP until the end of the round (it comes back
    /// in full then), so nothing else can be paid this round: a full-round action
    /// (<see cref="Combat.FullRoundActions"/>: a full-round sprint, a rest).
    /// </summary>
    public void HoldRestOfRound()
    {
      Locked += Available;
      Available = 0;
    }

    /// <summary>
    /// Gives back the AP a full-round action held, when it's spoiled before the end of the round
    /// (dropped, broken by an active defense, removed): the character can act with it again. The cost
    /// already paid stays spent.
    /// </summary>
    public void ReleaseHeld()
    {
      Available += Locked;
      Locked = 0;
    }

    /// <summary>
    /// Takes <paramref name="points"/> of the held AP back to pay for an active defense, which a
    /// full-round action allows (and which spoils it: <see cref="Combat.CombatService.PayDefenseCost"/>).
    /// </summary>
    public void TakeFromHeld(int points)
    {
      points = Math.Clamp(points, 0, Locked);
      Locked -= points;
      Available += points;
    }

    /// <summary>
    /// Holds <paramref name="points"/> of the available AP again: a refunded active defense that was
    /// paid from held AP, while the full-round action is still running.
    /// </summary>
    public void ReturnToHeld(int points)
    {
      points = Math.Clamp(points, 0, Available);
      Available -= points;
      Locked += points;
    }

    /// <summary>
    /// Whether the character can act (<see cref="CharacterEdit.CanAct"/>: not passed out, FAT
    /// above 0, VIT above 1) and has the AP and FAT to pay <paramref name="cost"/>.
    /// </summary>
    public bool CanPay(Combat.ActionCost cost)
    {
      var character = Character;
      return character.CanAct && Available >= cost.AP && character.Fatigue.Value >= cost.FAT;
    }

    /// <summary>
    /// Whether the character can pay for an action paid with <paramref name="costType"/>
    /// plus the given boosts.
    /// </summary>
    public bool CanPay(ActionCostType costType, int apBoost = 0, int fatBoost = 0) =>
      CanPay(Combat.ActionCost.For(costType, apBoost, fatBoost));

    /// <summary>
    /// Pays for an action: the AP comes off Available and counts as spent this round, the FAT
    /// comes off current FAT (an action's cost is paid at once, not through the pending pool),
    /// and the action is counted for the multiple-action penalty. The caller reads the action's
    /// AS first (ACTIONS.md) and checks <see cref="CanPay(Combat.ActionCost)"/>.
    /// </summary>
    public void PayAction(Combat.ActionCost cost)
    {
      Pay(cost);
      ActionsTakenThisRound += 1;
    }

    /// <inheritdoc cref="PayAction(Combat.ActionCost)"/>
    public void PayAction(ActionCostType costType, int apBoost = 0, int fatBoost = 0) =>
      PayAction(Combat.ActionCost.For(costType, apBoost, fatBoost));

    /// <summary>
    /// Gives back what <see cref="PayAction(Combat.ActionCost)"/> charged, when the action is
    /// cancelled before it happens.
    /// </summary>
    public void RefundAction(Combat.ActionCost cost)
    {
      Refund(cost);
      ActionsTakenThisRound = Math.Max(0, ActionsTakenThisRound - 1);
    }

    /// <summary>
    /// Pays a cost that isn't itself an action (buying time on the round timeline, toggling an
    /// item effect): AP and FAT as for an action, but the action count doesn't change. Spent AP
    /// still means the character can't rest this round. Spending the last FAT is FAT dropping to
    /// 0 (<see cref="Fatigue.Spend"/>): the FAT-0 penalty (excess + 2 VIT) applies.
    /// </summary>
    public void Pay(Combat.ActionCost cost)
    {
      var character = Character;
      Available -= cost.AP;
      Spent += cost.AP;
      character.Fatigue.Spend(cost.FAT);
    }

    /// <summary>
    /// Gives back what <see cref="Pay(Combat.ActionCost)"/> charged. A FAT-0 penalty the payment
    /// caused stays: the VIT damage is already queued.
    /// </summary>
    public void Refund(Combat.ActionCost cost)
    {
      var character = Character;
      Available += cost.AP;
      Spent = Math.Max(0, Spent - cost.AP);
      if (cost.FAT != 0)
        character.Fatigue.Value += cost.FAT;
    }

    /// <summary>
    /// Calculates AP recovery based on current fatigue.
    /// AP Recovery = Current FAT / 4 (minimum 1)
    /// </summary>
    /// <param name="fatigue">Current fatigue value.</param>
    public static int CalculateRecovery(int fatigue)
    {
      var result = fatigue / 4;
      if (result < 1)
        result = 1;
      return result;
    }

    /// <summary>
    /// Calculates maximum AP based on total skill levels.
    /// Max AP = TotalSkillLevels / 20 (minimum 1)
    /// </summary>
    /// <param name="totalSkillLevels">Sum of all individual skill levels the character has.</param>
    public static int CalculateMax(int totalSkillLevels)
    {
      if (totalSkillLevels <= 0)
        return 1;
      var result = totalSkillLevels / 20;
      return result < 1 ? 1 : result;
    }

    /// <summary>
    /// Recalculates Max based on character's current total skill levels.
    /// Called by business rules when skills change.
    /// </summary>
    internal void RecalculateMax(CharacterEdit character)
    {
      // Max limits recovery only; a character can hold more AP than Max, so Available is left alone
      Max = CalculateMax(character.Skills.TotalSkillLevels);
    }

    /// <summary>
    /// Recalculates Recovery from the character's current fatigue.
    /// Per ACTION_POINTS.md: "Recovery is calculated from current FAT, not maximum FAT".
    /// Called when fatigue changes and at end of round.
    /// </summary>
    internal void RecalculateRecovery(CharacterEdit character)
    {
      Recovery = CalculateRecovery(character.Fatigue.Value);
    }

    [CreateChild]
    private void Create(CharacterEdit character)
    {
      Recovery = CalculateRecovery(character.Fatigue.Value);
      Max = CalculateMax(character.Skills.TotalSkillLevels);
      Available = Max;
    }


    [FetchChild]
    private void Fetch(Character character)
    {
      if (character.ActionPointMax == 0)
      {
        Recovery = CalculateRecovery(14);
        Max = CalculateMax(10); // Default: 10 total skill levels = 1 AP
        Available = Max;
      }
      else
      {
        using (BypassPropertyChecks)
        {
          Recovery = character.ActionPointRecovery;
          Max = character.ActionPointMax;
          Available = character.ActionPointAvailable;
          Locked = character.ActionPointLocked;
          Spent = character.ActionPointSpent;
          ActionsTakenThisRound = character.ActionsTakenThisRound;
        }
      }
    }

    [InsertChild]
    [UpdateChild]
    private void Update(Character character)
    {
      using (BypassPropertyChecks)
      {
        character.ActionPointRecovery = Recovery;
        character.ActionPointMax = Max;
        character.ActionPointAvailable = Available;
        character.ActionPointLocked = Locked;
        character.ActionPointSpent = Spent;
        character.ActionsTakenThisRound = ActionsTakenThisRound;
      }
    }
  }
}
