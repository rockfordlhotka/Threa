using Csla.Core;
using Csla.Rules;
using Threa.Dal.Dto;

namespace GameMechanics.Combat;

/// <summary>
/// A "how long it takes" setting (<see cref="ActionTakes"/> and its rounds; design/ACTIONS.md "How Long an Action
/// Takes") on a business object: <see cref="ActionTakes.Rounds"/> needs <see cref="ActionDuration.MinRounds"/> or more
/// (<see cref="ActionDuration.Refusal"/>). Add a <c>Dependency</c> from the rounds property to the takes property so a
/// change to either rechecks it.
/// </summary>
public sealed class ActionTakesRule : BusinessRule
{
    private readonly IPropertyInfo _rounds;

    public ActionTakesRule(IPropertyInfo takes, IPropertyInfo rounds) : base(takes)
    {
        _rounds = rounds;
        InputProperties.Add(takes);
        InputProperties.Add(rounds);
    }

    protected override void Execute(IRuleContext context)
    {
        var takes = (ActionTakes)context.InputPropertyValues[PrimaryProperty]!;
        var rounds = (int)context.InputPropertyValues[_rounds]!;
        if (ActionDuration.Refusal(takes, rounds) is { } refusal)
            context.AddErrorResult(refusal);
    }
}
