using GameMechanics.Messaging;

namespace Threa.Client.Components.Pages.GamePlay.PlayParts;

/// <summary>
/// Read-only lookups and formatting the Play page shows: wound count, effect tooltips and colors,
/// and the activity log's class per category.
/// </summary>
public static class PlayView
{
    public static int WoundCount(GameMechanics.CharacterEdit? character) =>
        character?.Effects.Count(e => e.EffectType == Threa.Dal.Dto.EffectType.Wound) ?? 0;

    public static string EffectTooltip(GameMechanics.EffectRecord effect, GameMechanics.CharacterEdit? character)
    {
        string duration = "";
        if (effect.ExpiresAtEpochSeconds.HasValue)
        {
            var remainingSeconds = effect.ExpiresAtEpochSeconds.Value - (character?.CurrentGameTimeSeconds ?? 0);
            if (remainingSeconds > 0)
            {
                var remainingRounds = (int)(remainingSeconds / GameMechanics.GameRules.SecondsPerRound);
                duration = $" ({remainingRounds} rounds left)";
            }
            else
            {
                duration = " (Expired)";
            }
        }
        var source = string.IsNullOrEmpty(effect.Source) ? "" : $" (Source: {effect.Source})";
        var description = string.IsNullOrEmpty(effect.Description) ? "" : $": {effect.Description}";
        // Stage 11 (design/POWERS.md "Built (stage 11)"): a suppressed effect stays on but does nothing
        var suppressed = character == null
            ? null
            : GameMechanics.Powers.PowerSuppression.SuppressionReason(character, effect);

        return $"{effect.Name}{description}{duration}{source}{(suppressed == null ? "" : $" (suppressed: {suppressed})")}";
    }

    public static string EffectColor(GameMechanics.EffectRecord effect) => effect.EffectType switch
    {
        Threa.Dal.Dto.EffectType.Buff => "var(--color-accent-green)",
        Threa.Dal.Dto.EffectType.Debuff or Threa.Dal.Dto.EffectType.Poison => "var(--color-accent-red)",
        Threa.Dal.Dto.EffectType.Wound => "var(--color-accent-red)",
        Threa.Dal.Dto.EffectType.Disease => "var(--color-accent-secondary)",
        Threa.Dal.Dto.EffectType.Condition => "var(--color-accent-gold)",
        Threa.Dal.Dto.EffectType.SpellEffect => "var(--color-accent-blue)",
        Threa.Dal.Dto.EffectType.Drug => "var(--color-accent-orange, #fd7e14)",
        Threa.Dal.Dto.EffectType.ItemEffect => "var(--color-accent-primary)",
        _ => "var(--color-text-primary)"
    };

    /// <summary>The activity log's CSS class for an entry's category.</summary>
    public static string ActivityClass(ActivityCategory category) =>
        category switch
        {
            ActivityCategory.Combat => "text-danger",
            ActivityCategory.Announcement => "text-primary fw-bold",
            ActivityCategory.Health => "text-success",
            ActivityCategory.Effect => "text-warning",
            ActivityCategory.Time => "text-info",
            ActivityCategory.Session => "text-secondary fst-italic",
            ActivityCategory.Speech => "fst-italic",
            ActivityCategory.Player => "text-muted",
            _ => ""
        };
}
