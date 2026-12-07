using Threa.Dal.Dto;

namespace Threa.Client.Components.Shared;

/// <summary>How an effect type looks in the GM's effect form and the effect template library.</summary>
public static class EffectTypeStyle
{
    public static string AlertClass(EffectType type) => type switch
    {
        EffectType.Buff => "alert-success",
        EffectType.Debuff => "alert-danger",
        EffectType.Condition => "alert-warning",
        EffectType.Poison => "alert-dark",
        EffectType.Disease => "alert-secondary",
        EffectType.SpellEffect => "alert-info",
        EffectType.Drug => "alert-warning",
        EffectType.ItemEffect => "alert-primary",
        EffectType.Environmental => "alert-dark",
        _ => "alert-secondary"
    };

    public static string ButtonClass(EffectType type) => type switch
    {
        EffectType.Buff => "btn-success",
        EffectType.Debuff => "btn-danger",
        EffectType.Condition => "btn-warning",
        EffectType.Poison => "btn-dark",
        EffectType.Disease => "btn-secondary",
        EffectType.SpellEffect => "btn-info",
        EffectType.Drug => "btn-warning",
        EffectType.ItemEffect => "btn-primary",
        EffectType.Environmental => "btn-dark",
        _ => "btn-secondary"
    };

    public static string BadgeClass(EffectType type) => type switch
    {
        EffectType.Buff => "bg-success",
        EffectType.Debuff => "bg-danger",
        EffectType.Condition => "bg-warning text-dark",
        EffectType.Poison => "bg-dark",
        EffectType.Disease => "bg-secondary",
        EffectType.SpellEffect => "bg-info text-dark",
        EffectType.Drug => "bg-warning text-dark",
        EffectType.ItemEffect => "bg-primary",
        EffectType.Environmental => "bg-dark",
        _ => "bg-secondary"
    };

    public static string Icon(EffectType type) => type switch
    {
        EffectType.Buff => "bi-arrow-up-circle-fill",
        EffectType.Debuff => "bi-arrow-down-circle-fill",
        EffectType.Condition => "bi-exclamation-triangle-fill",
        EffectType.Poison => "bi-droplet-fill",
        EffectType.Disease => "bi-virus",
        EffectType.SpellEffect => "bi-magic",
        EffectType.Drug => "bi-capsule",
        EffectType.ItemEffect => "bi-gem",
        EffectType.Environmental => "bi-cloud-fill",
        _ => "bi-stars"
    };

    public static string Description(EffectType type) => type switch
    {
        EffectType.Buff => "Positive enhancement that improves character abilities or stats.",
        EffectType.Debuff => "Negative hindrance that reduces character abilities or stats.",
        EffectType.Condition => "Status effect like stunned, prone, frightened, etc.",
        EffectType.Poison => "Toxic effect that deals damage over time.",
        EffectType.Disease => "Illness that may progress and worsen over time.",
        EffectType.SpellEffect => "Magical effect from spells, rituals, or supernatural sources.",
        EffectType.Drug => "A drug, potion or stimulant. Its crash is what starts when it ends.",
        EffectType.ItemEffect => "Effect granted by equipment, implants, or magical items.",
        EffectType.Environmental => "Effect from surroundings like weather, terrain, or magical zones.",
        _ => "Custom effect."
    };
}
