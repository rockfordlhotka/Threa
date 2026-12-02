using System.Text.RegularExpressions;

namespace Threa.Dal.Sqlite;

/// <summary>
/// Players' secret answers are stored as BCrypt hashes of the normalized answer (trimmed,
/// lowercase), like passwords. Older records hold the normalized answer itself; those are
/// hashed by schema migration 5 and whenever the player is saved.
/// </summary>
internal static partial class SecretAnswerHash
{
    /// <summary>The form answers are compared in: trimmed and lowercase.</summary>
    public static string Normalize(string? answer) => (answer ?? string.Empty).Trim().ToLowerInvariant();

    /// <summary>True for a BCrypt hash (normalized answers are lowercase, so they never look like one).</summary>
    public static bool IsHash(string? stored) => stored != null && BcryptPattern().IsMatch(stored);

    /// <summary>The value to store for <paramref name="answer"/>: empty stays empty.</summary>
    public static string ForStorage(string? answer)
    {
        if (string.IsNullOrEmpty(answer) || IsHash(answer))
            return answer ?? string.Empty;
        var normalized = Normalize(answer);
        return normalized.Length == 0 ? string.Empty : BCrypt.Net.BCrypt.HashPassword(normalized);
    }

    /// <summary>
    /// Whether <paramref name="answer"/> is the answer <paramref name="stored"/> holds (a hash, or
    /// a not yet hashed older answer). An empty answer, or no stored answer, never matches.
    /// </summary>
    public static bool Matches(string? stored, string? answer)
    {
        var normalized = Normalize(answer);
        if (string.IsNullOrEmpty(stored) || normalized.Length == 0)
            return false;
        return IsHash(stored) ? BCrypt.Net.BCrypt.Verify(normalized, stored) : stored == normalized;
    }

    [GeneratedRegex(@"^\$2[abxy]\$\d{2}\$[./A-Za-z0-9]{53}$")]
    private static partial Regex BcryptPattern();
}
