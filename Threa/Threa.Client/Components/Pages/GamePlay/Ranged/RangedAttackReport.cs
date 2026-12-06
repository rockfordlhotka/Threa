using GameMechanics.Combat;

namespace Threa.Client.Components.Pages.GamePlay.Ranged;

/// <summary>What a rolled ranged attack says: whether anything hit, and the activity log line.</summary>
public static class RangedAttackReport
{
    /// <summary>Any round hit (a burst's rounds are hits of their own).</summary>
    public static bool AnyHit(FirearmAttackResult result) =>
        result.Hit || result.Hits.Any(h => h.Hit);

    /// <summary>The activity log line for the attack, with the extra damage to tell the defender.</summary>
    public static string Message(
        string? characterName,
        string? weaponName,
        FirearmAttackResult attackResult,
        bool anonymousTarget,
        int anonymousTVModifier,
        IReadOnlyList<BonusDamagePart> extraDamage,
        IReadOnlyList<BonusDamagePart> criticalExtraDamage)
    {
        string message;

        if (attackResult.InsufficientAmmo)
        {
            // Not fired, at a target or not
            message = $"{characterName} attempted to fire {weaponName} but had insufficient ammo";
            message += $" ({attackResult.AmmoConsumed} ammo used, {attackResult.AmmoRemaining} remaining)";
        }
        else if (anonymousTarget)
        {
            // The roll's RV against the entered TV (the damage SV is the defender's to work out)
            var rv = attackResult.AV - anonymousTVModifier;
            // An AOE attack isn't a fire mode (its result keeps the default Single)
            var mode = attackResult.IsAOE ? "AOE" : attackResult.FireMode.ToString();
            message = $"{characterName} fires {weaponName} vs anonymous target ({mode}): AV {attackResult.AV}, TV {anonymousTVModifier}, RV {rv}";
            message += $" ({attackResult.AmmoConsumed} ammo used, {attackResult.AmmoRemaining} remaining)";
        }
        else
        {
            message = $"{characterName} fires {weaponName} ({attackResult.FireMode})";

            if (attackResult.FireMode == FireMode.Single)
            {
                if (attackResult.Hit && attackResult.Hits.Count > 0)
                {
                    message += $": Hit! SV {attackResult.Hits[0].SV}";
                }
                else
                {
                    message += $": Miss (RV {attackResult.RV})";
                }
            }
            else if (attackResult.FireMode == FireMode.Burst)
            {
                var hits = attackResult.Hits.Count(h => h.Hit);
                message += $": {hits}/{attackResult.Hits.Count} hits";
            }
            else if (attackResult.FireMode == FireMode.Suppression)
            {
                if (attackResult.Hit && attackResult.OutputSV.HasValue)
                {
                    message += $": Suppression success! Output SV {attackResult.OutputSV}";
                }
                else
                {
                    message += ": Suppression failed";
                }
            }

            // AOE results (from weapon or ammo)
            if (attackResult.IsAOE)
            {
                message = $"{characterName} fires {weaponName} (AOE, {attackResult.BlastRadius}m radius)";
                if (attackResult.Hit && attackResult.OutputSV.HasValue)
                {
                    message += $": Hit! Area SV {attackResult.OutputSV}";
                    if (attackResult.DirectHitSV.HasValue && attackResult.DirectHitSV != attackResult.OutputSV)
                    {
                        message += $", Direct Hit SV {attackResult.DirectHitSV}";
                    }
                }
                else
                {
                    message += ": Missed target area";
                }
            }

            message += $" ({attackResult.AmmoConsumed} ammo used, {attackResult.AmmoRemaining} remaining)";
        }
        if (AnyHit(attackResult))
        {
            if (extraDamage.Count > 0)
                message += $", extra damage {BonusDamagePart.Describe(extraDamage)}";
            if (criticalExtraDamage.Count > 0)
                message += $", on a critical also {BonusDamagePart.Describe(criticalExtraDamage)}";
        }

        return message;
    }
}
