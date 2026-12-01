namespace GameMechanics.Player;

public static class Roles
{
    public const string Administrator = "Administrator";
    public const string GameMaster = "GameMaster";
    public const string Player = "Player";

    /// <summary>
    /// Returns the canonical spelling of <paramref name="role"/> (matched case-insensitively),
    /// or null if it isn't a known role. Role claims compare case-sensitively, so a role
    /// stored as "administrator" would not satisfy [Authorize(Roles = "Administrator")].
    /// </summary>
    public static string? Canonical(string? role)
    {
        foreach (var known in new[] { Administrator, GameMaster, Player })
        {
            if (string.Equals(role?.Trim(), known, System.StringComparison.OrdinalIgnoreCase))
                return known;
        }
        return null;
    }
}
