using Microsoft.AspNetCore.Components;
using GameMechanics;
using GameMechanics.Effects.Behaviors;
using Threa.Dal.Dto;

namespace Threa.Client.Components.Shared;

/// <summary>
/// Displays concentration status for a character.
/// Supports both casting-time (progress bar) and sustained (drain display) concentration types.
/// </summary>
public partial class ConcentrationIndicator : ComponentBase
{
    /// <summary>
    /// The character to display concentration status for.
    /// </summary>
    [Parameter]
    public CharacterEdit? Character { get; set; }

    /// <summary>
    /// If true, shows compact view (badge only, no progress/details).
    /// Used in CharacterStatusCard for GM dashboard.
    /// </summary>
    [Parameter]
    public bool Compact { get; set; }

    /// <summary>
    /// If true, shows the Drop Concentration button.
    /// </summary>
    [Parameter]
    public bool ShowDropButton { get; set; } = true;

    /// <summary>
    /// Callback when concentration is dropped voluntarily.
    /// </summary>
    [Parameter]
    public EventCallback OnConcentrationDropped { get; set; }

    private bool IsConcentrating => Character != null && ConcentrationBehavior.IsConcentrating(Character);

    private ConcentrationState? State
    {
        get
        {
            if (Character == null) return null;
            var effect = Character.GetConcentrationEffect();
            if (effect == null) return null;
            return ConcentrationState.FromJson(effect.BehaviorState);
        }
    }

    private bool IsCastingTime => State?.ConcentrationType is "MagazineReload" or "SpellCasting" or "RitualPreparation";

    // A full-round (or N-round) action: shown by how long it lasts (design/ACTIONS.md "How Long an Action Takes")
    private GameMechanics.Combat.FullRoundActionInfo? FullRound => GameMechanics.Combat.FullRoundActions.From(State);
    private bool IsSustained => State?.ConcentrationType is "SustainedSpell" or "SustainedAbility" or "MentalControl";

    private int CurrentProgress => State?.CurrentProgress ?? 0;
    private int TotalRequired => State?.TotalRequired ?? 1;
    private int LinkedEffectCount => State?.LinkedEffectIds?.Count ?? 0;

    private double ProgressPercent
    {
        get
        {
            if (TotalRequired <= 0) return 0;
            return Math.Min(100, (double)CurrentProgress / TotalRequired * 100);
        }
    }

    private string? DrainDisplay
    {
        get
        {
            if (State == null) return null;
            var parts = new List<string>();
            if (State.FatDrainPerRound > 0)
                parts.Add($"{State.FatDrainPerRound} FAT");
            if (State.VitDrainPerRound > 0)
                parts.Add($"{State.VitDrainPerRound} VIT");
            return parts.Count > 0 ? string.Join(" + ", parts) : null;
        }
    }

    private string GetConcentrationName()
    {
        if (State?.SpellName != null)
            return State.SpellName;

        var effect = Character?.GetConcentrationEffect();
        if (effect?.Name != null)
            return effect.Name;

        return State?.ConcentrationType ?? "Unknown";
    }

    // The Drop button asks first (dropping a post-use skill's concentration gives its penalty)
    private bool confirmingDrop;

    // What the drop confirmation names: the spell or skill ("Starship navigation"), not the effect's
    // "Concentrating: ..." name; other concentrations by their effect's name
    private string DropSubject =>
        State?.SpellName is { Length: > 0 } spell ? spell
        : State?.ConcentrationType is "PreUseSkill" or "PostUseSkill"
            && SkillUsePayload.FromJson(State.DeferredActionPayload)?.SkillName is { Length: > 0 } skill ? skill
        : FullRound is { } fullRound ? fullRound.Name
        : GetConcentrationName();

    private string? PenaltyDescription =>
        Character?.GetConcentrationEffect() is { } effect && ConcentrationBehavior.InterruptionPenalty(effect) is { } penalty
            ? ConcentrationBehavior.DescribePenalty(penalty)
            : null;

    private async Task OnDropConcentration()
    {
        confirmingDrop = false;
        if (Character != null)
        {
            ConcentrationBehavior.BreakConcentration(Character, "Voluntarily dropped concentration");
            await OnConcentrationDropped.InvokeAsync();
        }
    }
}
