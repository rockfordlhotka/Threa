using System;
using System.Collections.Generic;

namespace Threa.Dal.Dto;

/// <summary>
/// A sustained concentration that ended, saved on its caster until its linked effects (the
/// effects it kept on its targets) have been removed: whatever ended it, the time system or the
/// GM's effect removal removes them from the characters at the table.
/// </summary>
public class LinkedEffectRemoval
{
    /// <summary>The ended concentration effect's id (targets' effects can point at it, <see cref="CharacterEffect.SourceEffectId"/>).</summary>
    public Guid ConcentrationEffectId { get; set; }

    /// <summary>The ids of the effects it kept on its targets.</summary>
    public List<Guid> LinkedEffectIds { get; set; } = new();

    /// <summary>What was sustained (a spell's name), for the log.</summary>
    public string? Name { get; set; }
}
