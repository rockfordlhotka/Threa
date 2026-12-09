namespace Threa.Dal.Dto;

/// <summary>
/// How long an action takes (design/ACTIONS.md "How Long an Action Takes"; Rocky 2026-12-07): one action
/// (the default), a full round (it takes effect at the end of the round) or N rounds. Set on skill
/// definitions (<see cref="Skill.Takes"/>), an item's use (<see cref="ItemTemplate.UseTakes"/>), an item
/// effect's toggle (<see cref="ItemEffectDefinition.ToggleTakes"/>) and the GM's ad hoc actions.
/// </summary>
public enum ActionTakes
{
    /// <summary>An ordinary action: it happens now, and the character may act again this round.</summary>
    OneAction,

    /// <summary>The whole round: nothing else this round, and it takes effect at the end of it.</summary>
    FullRound,

    /// <summary>Several rounds (the setting's rounds, 2 or more): the first is a full round, the rest are concentration.</summary>
    Rounds
}
