using GameMechanics.GamePlay;
using GameMechanics.Messaging;
using Threa.Dal.Dto;

namespace Threa.Client.Components.Pages.GamePlay.GmTableParts;

/// <summary>One line of the GM table's activity log.</summary>
public record ActivityLogEntry(DateTime Timestamp, string Message, string Source, ActivityCategory Category);

/// <summary>
/// The characters at a table as the GM table groups them: player characters, hidden NPCs and the
/// visible NPCs by disposition. Read-only over the list the page loaded (evaluated on each read).
/// </summary>
public sealed class TableRoster
{
    private readonly IEnumerable<TableCharacterInfo> _characters;

    public TableRoster(IEnumerable<TableCharacterInfo>? characters)
    {
        _characters = characters ?? Enumerable.Empty<TableCharacterInfo>();
    }

    // PCs are !IsNpc, NPCs are IsNpc
    public IEnumerable<TableCharacterInfo> Players => _characters.Where(c => !c.IsNpc);

    public IEnumerable<TableCharacterInfo> Npcs => _characters.Where(c => c.IsNpc);

    /// <summary>NPCs the players can't see.</summary>
    public IEnumerable<TableCharacterInfo> Hidden => Npcs.Where(c => !c.VisibleToPlayers);

    public IEnumerable<TableCharacterInfo> Hostile => Visible(NpcDisposition.Hostile);

    public IEnumerable<TableCharacterInfo> Neutral => Visible(NpcDisposition.Neutral);

    public IEnumerable<TableCharacterInfo> Friendly => Visible(NpcDisposition.Friendly);

    private IEnumerable<TableCharacterInfo> Visible(NpcDisposition disposition) =>
        Npcs.Where(c => c.VisibleToPlayers && c.Disposition == disposition);
}

/// <summary>Labels and CSS classes the GM table's parts show.</summary>
public static class GmTableDisplay
{
    public static string StatusBadgeClass(TableStatus? status) =>
        status switch
        {
            TableStatus.Lobby => "bg-info",
            TableStatus.Active => "bg-success",
            TableStatus.Paused => "bg-warning",
            TableStatus.Ended => "bg-secondary",
            _ => "bg-secondary"
        };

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

    /// <summary>An NPC template's difficulty rating as a badge.</summary>
    public static (string badgeClass, string label, string tooltip) Difficulty(int rating) =>
        rating switch
        {
            <= 5 => ("bg-success", "Easy", "Low threat - suitable for inexperienced parties"),
            <= 10 => ("bg-warning text-dark", "Moderate", "Medium threat - challenging for average parties"),
            <= 15 => ("bg-danger", "Hard", "High threat - dangerous for experienced parties"),
            _ => ("bg-dark", "Deadly", "Extreme threat - may result in casualties")
        };

    public static string Disposition(NpcDisposition disposition) =>
        disposition switch
        {
            NpcDisposition.Hostile => "Hostile",
            NpcDisposition.Neutral => "Neutral",
            NpcDisposition.Friendly => "Friendly",
            _ => "Unknown"
        };
}
