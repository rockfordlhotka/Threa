using Microsoft.AspNetCore.Components;
using GameMechanics.GamePlay;

namespace Threa.Client.Components.Shared;

public class CharacterStatusCardBase : ComponentBase
{
    [Parameter] public TableCharacterInfo Character { get; set; } = null!;
    [Parameter] public EventCallback<TableCharacterInfo> OnClick { get; set; }
    [Parameter] public bool IsSelected { get; set; }
    [Parameter] public bool IsMultiSelected { get; set; }
    [Parameter] public bool IsSelectable { get; set; }
    [Parameter] public EventCallback OnSelectionChanged { get; set; }

    /// <summary>More for the end of the row's first line (who runs an NPC).</summary>
    [Parameter] public RenderFragment? Extra { get; set; }

    /// <summary>The state the GM must not miss, in a word: dead, out cold, or close to dying; null otherwise.</summary>
    protected string? StateWord =>
        Character.IsDead ? "dead"
        : Character.IsPassedOut || Character.FatValue <= 0 ? "out cold"
        : Character.VitMax > 0 && Character.VitValue * 100 / Character.VitMax <= 25 ? "critical"
        : null;

    /// <summary>A pool's numbers with what is pending: "9/12 −3", "5/11 +2".</summary>
    internal static string PoolText(int value, int max, int damage, int healing) =>
        $"{value}/{max}{(damage > 0 ? $" \u2212{damage}" : "")}{(healing > 0 ? $" +{healing}" : "")}";

    protected string GetConnectionClass()
    {
        return Character.ConnectionStatus switch
        {
            Threa.Dal.Dto.ConnectionStatus.Connected => "connected",
            Threa.Dal.Dto.ConnectionStatus.Disconnected => "disconnected",
            Threa.Dal.Dto.ConnectionStatus.Away => "away",
            _ => ""
        };
    }

    protected string WoundTooltipHtml => TooltipLines(Character.WoundSummary, "No wounds");

    protected string EffectTooltipHtml => TooltipLines(Character.EffectSummary, "No active effects");

    /// <summary>
    /// A comma-separated summary as one line per entry for an HTML tooltip (data-bs-html).
    /// Each entry is encoded: names come from GMs and players, and Bootstrap renders the
    /// tooltip as HTML.
    /// </summary>
    internal static string TooltipLines(string? summary, string whenEmpty) =>
        string.IsNullOrEmpty(summary)
            ? whenEmpty
            : string.Join("<br/>", summary.Split(", ").Select(System.Net.WebUtility.HtmlEncode));

    protected async Task HandleCheckboxClick()
    {
        await OnSelectionChanged.InvokeAsync();
    }
}
