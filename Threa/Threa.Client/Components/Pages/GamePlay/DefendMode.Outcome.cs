using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using Threa.Client.Components.Pages.GamePlay.Defend;

namespace Threa.Client.Components.Pages.GamePlay;

/// <summary>
/// What the Defend screen does once the defense is known: log it (<c>OnDefenseComplete</c>) and, on a
/// hit, pass the SV on to damage resolution (<c>OnHit</c>).
/// </summary>
public partial class DefendMode
{
    // A ranged hit: the SV the attacker reports. After a shield block (the result card) its
    // result goes with the hit, so the shield absorbs as it does against a targeted ranged attack
    private ShieldBlockCheck? RolledShieldBlock => hasRolled ? defenseResult?.ShieldBlock : null;

    private async Task TakeRangedDamage()
    {
        if (attack.RangedSV is not int rangedSV ||
            LocalDefense.RangedHit(rangedSV, RolledShieldBlock) is not { } hit) return;

        // Log the ranged hit (with the defense, when one was rolled)
        var message = $"{Character?.Name} takes ranged damage: SV {hit.SV}";
        if (hasRolled && defenseResult != null)
            message = $"{DefenseMessage(defenseResult)}. {message}";
        if (attack.IsCalledShot)
        {
            message += $" [Called Shot: {attack.CalledShotLocation}]";
        }
        if (hasRolled && concentrationNote != null)
            message += $". {concentrationNote}";

        await OnDefenseComplete.InvokeAsync(message);

        // Transition to damage resolution with the ranged SV
        var hitData = new DefenseHitData
        {
            SV = hit.SV,
            DamageType = null, // Will be set in DamageResolution
            DamageClass = null, // Will be set in DamageResolution
            ShieldBlockSuccess = hit.ShieldBlockSucceeded,
            ShieldBlockRV = hit.ShieldBlockRV,
            CalledShotLocation = attack.IsCalledShot ? attack.CalledShotLocation : null
        };

        await OnHit.InvokeAsync(hitData);
    }

    private async Task CompleteDefense()
    {
        if (defenseResult == null) return;

        // A hit is never finished here: an AV (or ranged SV) typed on the result card can land
        // just as Done is clicked, before the card shows Resolve Damage. Go on with the hit instead.
        if (attack.IsRanged)
        {
            if (attack.RangedSV is int rangedSV && LocalDefense.RangedHit(rangedSV) != null)
            {
                await TakeRangedDamage();
                return;
            }
        }
        else if (defenseResult.Hit(attack.AttackerAV) != null)
        {
            await ProceedToDamageResolution();
            return;
        }

        // Passive defense while concentrating: the check against the attacker's AV (no damage
        // here; a hit taken to damage resolution makes the check there, with the damage)
        if (defenseResult.IsPassive && attack.AttackerAV.HasValue && Character != null &&
            ConcentrationBehavior.IsConcentrating(Character))
        {
            concentrationNote = CombatService.CheckConcentrationUnderAttack(Character, activeDefense: false, attack.AttackerAV.Value, 0);
            Character = await Threa.Services.CharacterSaving.SaveAsync(Owner, Character);
        }

        var message = DefenseMessage(defenseResult);
        if (attack.IsRanged && attack.RangedSV.HasValue)
            message += " - ranged attack MISSED";
        else if (!attack.IsRanged && attack.AttackerAV.HasValue)
            message += " - MISSED";
        if (concentrationNote != null)
            message += $". {concentrationNote}";

        await OnDefenseComplete.InvokeAsync(message);
    }

    // The defense for the log, without the attack's outcome
    private string DefenseMessage(DefenseResultData result)
    {
        if (result.IsShieldBlock)
            return $"{Character?.Name} attempts Shield Block: {(result.ShieldBlockSuccess ? "SUCCESS" : "FAILED")} (rolled {result.EffectiveAS + result.DiceRoll} vs TV {CombatChecks.ShieldBlockTV}), passive TV {result.TV}";
        if (result.IsDefenseless)
            return $"{Character?.Name} is dead and can't defend: TV {result.TV}, any attack hits";
        if (result.IsPassive)
            return $"{Character?.Name} uses passive defense: TV {result.TV}";
        return $"{Character?.Name} {result.DefenseTypeName}: TV {result.TV} (rolled {(result.DiceRoll >= 0 ? "+" : "")}{result.DiceRoll})";
    }

    private async Task ProceedToDamageResolution()
    {
        if (defenseResult == null) return;
        // Not actually hit (or no AV)
        if (defenseResult.Hit(attack.AttackerAV) is not { } hit) return;

        // Log the defense result first
        var message = $"{DefenseMessage(defenseResult)} - HIT (SV {hit.SV})";

        if (attack.IsCalledShot)
        {
            message += $" [Called Shot: {attack.CalledShotLocation}]";
        }
        if (concentrationNote != null)
            message += $". {concentrationNote}";

        await OnDefenseComplete.InvokeAsync(message);

        // Transition to damage resolution; a shield block's result goes with the hit, so the
        // shield absorbs on a success (and damage resolution doesn't offer the block again)
        var hitData = new DefenseHitData
        {
            SV = hit.SV,
            DamageType = null, // Will be set in DamageResolution
            DamageClass = null, // Will be set in DamageResolution
            ShieldBlockSuccess = hit.ShieldBlockSucceeded,
            ShieldBlockRV = hit.ShieldBlockRV,
            CalledShotLocation = attack.IsCalledShot ? attack.CalledShotLocation : null,
            // A concentrating defender's passive defense: damage resolution checks concentration
            // against the attacker's AV, with the damage dealt as a penalty
            ConcentrationCheckAV = defenseResult.IsPassive && Character != null &&
                ConcentrationBehavior.IsConcentrating(Character) ? attack.AttackerAV : null
        };

        await OnHit.InvokeAsync(hitData);
    }
}
