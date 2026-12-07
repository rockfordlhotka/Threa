using Microsoft.AspNetCore.Components;
using GameMechanics;

namespace Threa.Client.Components.Shared;

public class BoostSelectorBase : ComponentBase
{
    /// <summary>
    /// Available AP after base action cost
    /// </summary>
    [Parameter] public int AvailableAP { get; set; }

    /// <summary>
    /// Available FAT after base action cost
    /// </summary>
    [Parameter] public int AvailableFAT { get; set; }

    /// <summary>
    /// Cost type for boosts - matches the action's cost type
    /// </summary>
    [Parameter] public ActionCostType CostType { get; set; } = ActionCostType.OneAPOneFat;

    /// <summary>
    /// Whether the selector is read-only
    /// </summary>
    [Parameter] public bool IsReadOnly { get; set; }

    /// <summary>
    /// Callback when boost amount changes - passes the total +AS bonus
    /// </summary>
    [Parameter] public EventCallback<int> OnBoostChanged { get; set; }

    /// <summary>
    /// Callback with detailed cost breakdown - (TotalBoost, APCost, FATCost)
    /// </summary>
    [Parameter] public EventCallback<(int Boost, int APCost, int FATCost)> OnBoostCostChanged { get; set; }

    /// <summary>
    /// The boost the parent holds. When the parent changes it (e.g. clears it to 0 because the
    /// defense or cost type changed), the selector shows the new value. Only a change of this
    /// parameter is adopted: a render that passes the value it passed before leaves the
    /// selector's own count alone (the parent may re-render between this selector's two
    /// callbacks, before it has stored the new boost).
    /// </summary>
    [Parameter] public int? Value { get; set; }

    private int? _lastValue;

    protected int Boost { get; set; }

    /// <summary>
    /// Maximum boost based on total available resources.
    /// Per game design: 1 AP or 1 FAT = +1 AS; AP and FAT can be mixed.
    /// </summary>
    protected int MaxBoost => AvailableAP + AvailableFAT;

    /// <summary>
    /// AP cost for current boost amount (AP spent first, then FAT)
    /// </summary>
    protected int APCost => Math.Min(Boost, AvailableAP);

    /// <summary>
    /// FAT cost for current boost amount (FAT used only after AP is exhausted)
    /// </summary>
    protected int FATCost => Math.Max(0, Boost - AvailableAP);

    protected string CostPerBoostDisplay => "1 AP or 1 FAT";

    protected override void OnParametersSet()
    {
        var adopted = false;
        if (Value.HasValue && Value != _lastValue)
        {
            Boost = Math.Max(0, Value.Value);
            adopted = true;
        }
        _lastValue = Value;

        // Reset boost if it exceeds new max (e.g., cost type changed)
        if (Boost > MaxBoost)
        {
            Boost = Math.Max(0, MaxBoost);
            _ = NotifyBoostChanged();
        }
        else if (_lastReported == null || adopted)
        {
            // First render, or the page set the boost: the page already holds it
            _lastReported = (Boost, APCost, FATCost);
        }
        else if (_lastReported != (Boost, APCost, FATCost))
        {
            // The same boost splits differently between AP and FAT now (the AP available for
            // it changed, e.g. a new cost type): the page pays what it was last told
            _ = NotifyBoostChanged();
        }
    }

    private (int Boost, int APCost, int FATCost)? _lastReported;

    protected async Task IncrementBoost()
    {
        if (IsReadOnly || Boost >= MaxBoost) return;
        Boost++;
        await NotifyBoostChanged();
    }

    protected async Task DecrementBoost()
    {
        if (IsReadOnly || Boost <= 0) return;
        Boost--;
        await NotifyBoostChanged();
    }

    private async Task NotifyBoostChanged()
    {
        _lastReported = (Boost, APCost, FATCost);
        await OnBoostChanged.InvokeAsync(Boost);
        await OnBoostCostChanged.InvokeAsync((Boost, APCost, FATCost));
    }
}
