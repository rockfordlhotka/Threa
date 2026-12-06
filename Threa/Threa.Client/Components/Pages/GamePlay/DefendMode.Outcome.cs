using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;

namespace Threa.Client.Components.Pages.GamePlay;

/// <summary>
/// What the Defend screen does once the defense is known: log it (<c>OnDefenseComplete</c>) and, on a
/// hit, pass the SV on to damage resolution (<c>OnHit</c>).
/// </summary>
public partial class DefendMode
{
    private async Task TakeRangedDamage()
    {
        if (!attack.RangedSV.HasValue || attack.RangedSV.Value < 0) return;

        // Log the ranged hit
        var message = $"{Character?.Name} takes ranged damage: SV {attack.RangedSV}";
        if (attack.IsCalledShot)
        {
            message += $" [Called Shot: {attack.CalledShotLocation}]";
        }

        await OnDefenseComplete.InvokeAsync(message);

        // Transition to damage resolution with the ranged SV
        var hitData = new DefenseHitData
        {
            SV = attack.RangedSV.Value,
            DamageType = null, // Will be set in DamageResolution
            DamageClass = null, // Will be set in DamageResolution
            ShieldBlockSuccess = null,
            ShieldBlockRV = null,
            CalledShotLocation = attack.IsCalledShot ? attack.CalledShotLocation : null
        };

        await OnHit.InvokeAsync(hitData);
    }

    private async Task CompleteDefense()
    {
        if (defenseResult == null) return;

        // Passive defense while concentrating: the check against the attacker's AV (no damage
        // here; a hit taken to damage resolution makes the check there, with the damage)
        if (defenseResult.IsPassive && attack.AttackerAV.HasValue && Character != null &&
            ConcentrationBehavior.IsConcentrating(Character))
        {
            concentrationNote = CombatService.CheckConcentrationUnderAttack(Character, activeDefense: false, attack.AttackerAV.Value, 0);
            Character = await Threa.Services.CharacterSaving.SaveAsync(Owner, Character);
        }

        string message;
        if (defenseResult.IsShieldBlock)
        {
            message = $"{Character?.Name} attempts Shield Block: {(defenseResult.ShieldBlockSuccess ? "SUCCESS" : "FAILED")} (rolled {defenseResult.EffectiveAS + defenseResult.DiceRoll} vs TV {CombatChecks.ShieldBlockTV})";
        }
        else if (defenseResult.IsPassive)
        {
            message = $"{Character?.Name} uses passive defense: TV {defenseResult.TV}";
        }
        else
        {
            message = $"{Character?.Name} {defenseResult.DefenseTypeName}: TV {defenseResult.TV} (rolled {(defenseResult.DiceRoll >= 0 ? "+" : "")}{defenseResult.DiceRoll})";
        }

        if (!defenseResult.IsShieldBlock && attack.AttackerAV.HasValue)
        {
            var sv = attack.AttackerAV.Value - defenseResult.TV;
            message += sv >= 0 ? $" - HIT (SV {sv})" : " - MISSED";
        }
        if (concentrationNote != null)
            message += $". {concentrationNote}";

        await OnDefenseComplete.InvokeAsync(message);
    }

    private async Task ProceedToDamageResolution()
    {
        if (defenseResult == null || !attack.AttackerAV.HasValue) return;

        var sv = attack.AttackerAV.Value - defenseResult.TV;
        if (sv < 0) return; // Not actually hit

        // Log the defense result first
        var message = defenseResult.IsPassive
            ? $"{Character?.Name} uses passive defense: TV {defenseResult.TV} - HIT (SV {sv})"
            : $"{Character?.Name} {defenseResult.DefenseTypeName}: TV {defenseResult.TV} (rolled {(defenseResult.DiceRoll >= 0 ? "+" : "")}{defenseResult.DiceRoll}) - HIT (SV {sv})";

        if (attack.IsCalledShot)
        {
            message += $" [Called Shot: {attack.CalledShotLocation}]";
        }
        if (concentrationNote != null)
            message += $". {concentrationNote}";

        await OnDefenseComplete.InvokeAsync(message);

        // Transition to damage resolution
        var hitData = new DefenseHitData
        {
            SV = sv,
            DamageType = null, // Will be set in DamageResolution
            DamageClass = null, // Will be set in DamageResolution
            ShieldBlockSuccess = defenseResult.IsShieldBlock ? defenseResult.ShieldBlockSuccess : null,
            ShieldBlockRV = defenseResult.IsShieldBlock ? (defenseResult.EffectiveAS + defenseResult.DiceRoll - CombatChecks.ShieldBlockTV) : null,
            CalledShotLocation = attack.IsCalledShot ? attack.CalledShotLocation : null,
            // A concentrating defender's passive defense: damage resolution checks concentration
            // against the attacker's AV, with the damage dealt as a penalty
            ConcentrationCheckAV = defenseResult.IsPassive && Character != null &&
                ConcentrationBehavior.IsConcentrating(Character) ? attack.AttackerAV.Value : null
        };

        await OnHit.InvokeAsync(hitData);
    }
}
