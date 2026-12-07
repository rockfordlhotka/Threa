using GameMechanics.Time;
using Radzen;

namespace Threa.Services;

/// <summary>
/// Rocky 2026-12-06: before a time skip whoever runs the clock (the GM; in solo play the
/// character's owner) is told who would die or pass out during it, and chooses to skip anyway or
/// not (design/TIME_SYSTEM.md "Warning the GM Before a Skip").
/// </summary>
public static class TimeSkipConfirmation
{
    /// <summary>
    /// True to go ahead: nothing to warn about, or "Skip anyway". A check that failed
    /// (<paramref name="checkError"/>) is said and asked about too.
    /// </summary>
    public static async Task<bool> AskAsync(DialogService dialogs, TimeSkipPreview? preview, Exception? checkError = null)
    {
        var lines = new List<string>();
        if (checkError != null)
            lines.Add($"Couldn't check who this skip would harm: {UserErrors.Describe(checkError)}");
        if (preview != null)
        {
            lines.AddRange(preview.Warnings.Select(w => w.Describe()));
            lines.AddRange(preview.NotChecked.Select(n => $"Couldn't check {n}"));
        }
        if (lines.Count == 0)
            return true;

        var confirmed = await dialogs.Confirm(
            builder =>
            {
                builder.OpenComponent<Threa.Client.Components.Shared.TimeSkipWarningContent>(0);
                builder.AddAttribute(1, nameof(Threa.Client.Components.Shared.TimeSkipWarningContent.Lines), (IReadOnlyList<string>)lines);
                builder.CloseComponent();
            },
            "Before skipping time",
            new ConfirmOptions { OkButtonText = "Skip anyway", CancelButtonText = "Cancel" });
        return confirmed == true;
    }
}
