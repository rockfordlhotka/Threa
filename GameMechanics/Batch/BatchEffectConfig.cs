using Threa.Dal.Dto;

namespace GameMechanics.Batch;

/// <summary>
/// Effect configuration captured by BatchEffectAddModal for batch application.
/// </summary>
public record BatchEffectConfig
{
    public string EffectName { get; init; } = "";
    public EffectType EffectType { get; init; }
    public string? Description { get; init; }
    public long? DurationSeconds { get; init; }
    public int? DurationRounds { get; init; }
    public string? BehaviorStateJson { get; init; }
    /// <summary>The effect that starts when it runs its course (a <c>NextEffect</c> as JSON; null: nothing).</summary>
    public string? NextEffectJson { get; init; }
    /// <summary>The picked template's battle map effect (stage 25; null: none).</summary>
    public string? MapEffect { get; init; }
    /// <summary>Its color, CSS hex (null: the effect's own).</summary>
    public string? MapEffectColor { get; init; }
}
