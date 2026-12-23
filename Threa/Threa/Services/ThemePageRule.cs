namespace Threa.Services;

/// <summary>
/// Decides whether a URL belongs to a page that is part of a game (the player's Play table, the
/// game master's table, or a battle map). Those pages are the only ones that wear the table's
/// fantasy/sci-fi theme; every other page is out-of-game and wears the neutral theme.
/// <para>
/// This is the server-side half of the rule: <c>wwwroot/js/theme.js</c> (<c>window.threaTheme.isGamePage</c>)
/// mirrors it for the browser, and <c>GameMechanics.Test/ThemePageRuleTests.cs</c> tests it.
/// Keep the three in sync.
/// </para>
/// </summary>
public static class ThemePageRule
{
    /// <summary>
    /// Game pages are <c>/play/{number}</c> (and anything after it), <c>/gamemaster/table/...</c>
    /// and <c>/table/{id}/map</c>. Everything else is out-of-game (neutral), including <c>/play</c>,
    /// <c>/play/join/...</c>, <c>/players</c>-like near misses, <c>/gamemaster/tables</c> and
    /// <c>/gamemaster/maps/...</c>. Matching is case-insensitive and a trailing slash does not
    /// change the answer.
    /// </summary>
    /// <param name="pathOrUri">A path (<c>/play/123</c>) or a full URI; only the path part is considered.</param>
    public static bool IsGamePage(string? pathOrUri)
    {
        if (string.IsNullOrWhiteSpace(pathOrUri))
            return false;

        var path = pathOrUri;

        // Drop a fragment and a query, if any (Request.Path never has them, a full URI might).
        int hash = path.IndexOf('#');
        if (hash >= 0) path = path[..hash];
        int query = path.IndexOf('?');
        if (query >= 0) path = path[..query];

        // A full URI: keep only what follows the authority.
        int scheme = path.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
        {
            int slash = path.IndexOf('/', scheme + 3);
            path = slash < 0 ? "/" : path[slash..];
        }

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return false;

        string first = segments[0].ToLowerInvariant();

        // /play/{CharacterId:int} and anything after it (e.g. /play/123/456).
        // /play itself (character selection) and /play/join/... are out-of-game.
        if (first == "play")
            return segments.Length >= 2 && IsDigits(segments[1]);

        // /gamemaster/table/{id}/... ; the list page /gamemaster/tables is out-of-game.
        if (first == "gamemaster" && segments.Length >= 2 &&
            segments[1].Equals("table", StringComparison.OrdinalIgnoreCase))
            return segments.Length >= 3;

        // /table/{id}/map ; a bare /table/{id} is out-of-game.
        if (first == "table" && segments.Length >= 3 &&
            segments[2].Equals("map", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private static bool IsDigits(string value)
    {
        if (value.Length == 0) return false;
        foreach (var c in value)
        {
            if (c < '0' || c > '9') return false;
        }
        return true;
    }
}
