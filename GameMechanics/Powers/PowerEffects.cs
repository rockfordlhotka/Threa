using System;
using Csla;
using GameMechanics.Effects;
using Threa.Dal.Dto;

namespace GameMechanics.Powers;

/// <summary>
/// The effect a power puts on whoever it lands on, from the power's effect template (design/POWERS.md "Built (stage 3a)"):
/// one way for a cast on a willing target (<see cref="PowerCastResolver.LandAsync"/>) and a power attack's hit
/// (<see cref="Combat.CombatService.ApplyHitAsync"/>, stage 5a).
/// </summary>
public static class PowerEffects
{
    /// <summary>Whether an effect from <paramref name="template"/> is timed (one that lasts until removed isn't).</summary>
    public static bool IsTimed(EffectTemplateDto template) =>
        EffectTemplate.DurationSecondsOf(template.DurationType, template.DefaultDurationValue) != null;

    /// <summary>
    /// The effect from <paramref name="template"/>, timed from <paramref name="now"/>: a sustained one (with
    /// <paramref name="sustainId"/>, the caster's concentration it is linked to) lasts while the concentration holds; any
    /// other lasts its template's duration, <paramref name="durationPoints"/> of its unit longer when it is timed
    /// (<paramref name="longer"/> says whether they lengthened it), and carries its next effect.
    /// </summary>
    /// <param name="source">Whom it shows as its source (the caster, or <see cref="PowerCastResolver.UnknownSource"/>).</param>
    /// <param name="durationTimes">How many times its template's duration a timed one lasts (stage 5d: the power's RVe or
    /// RVx, <see cref="PowerScales.DurationTimes"/>; 1 otherwise), before <paramref name="durationPoints"/>.</param>
    public static EffectRecord Create(IChildDataPortal<EffectRecord> portal, EffectTemplateDto template, string source,
        Guid? sustainId, long now, int durationPoints, out bool longer, int durationTimes = 1)
    {
        var sustained = sustainId != null;
        var timed = IsTimed(template);
        // Only a timed effect lasts longer: one that lasts until removed stays so
        longer = !sustained && durationPoints > 0 && timed;
        // Stage 5d: a power reading RVe or RVx lasts its template's duration that many times ("1 min per RVe")
        var times = !sustained && timed ? Math.Max(1, durationTimes) : 1;
        var duration = sustained ? null : EffectTemplate.DurationSecondsOf(template.DurationType,
            (template.DefaultDurationValue ?? 0) * times + (longer ? durationPoints : 0));
        var effect = portal.CreateChild(template.EffectType, template.Name, (string?)null, duration,
            template.StateJson ?? new EffectState().Serialize(), now);
        effect.Description = template.Description;
        effect.Source = source;
        if (sustained)
            effect.SourceEffectId = sustainId;
        else
            effect.NextEffect = NextEffect.FromJson(NextEffect.ToJson(template.NextEffect));
        return effect;
    }
}
