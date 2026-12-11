using System.Reflection;

namespace Threa;

/// <summary>
/// The running build's version (VersionPrefix in Directory.Build.props) and the git commit it was built
/// from, read once from the assembly's informational version ("0.8.0+&lt;sha&gt;").
/// </summary>
public static class BuildInfo
{
    /// <summary>"0.8.0".</summary>
    public static string Version { get; }

    /// <summary>The commit's short hash, or null when the build didn't know it.</summary>
    public static string? Commit { get; }

    /// <summary>"v0.8.0 (abc1234)", or "v0.8.0" without a commit.</summary>
    public static string Display => Commit is null ? $"v{Version}" : $"v{Version} ({Commit})";

    static BuildInfo()
    {
        var assembly = typeof(BuildInfo).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var (version, commit) = Parse(informational);
        Version = version ?? assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        Commit = commit;
    }

    /// <summary>Splits "0.8.0+sha" into the version and the commit's first 7 characters.</summary>
    public static (string? Version, string? Commit) Parse(string? informationalVersion)
    {
        if (string.IsNullOrWhiteSpace(informationalVersion))
            return (null, null);
        var plus = informationalVersion.IndexOf('+');
        if (plus < 0)
            return (informationalVersion, null);
        var version = informationalVersion[..plus];
        var commit = informationalVersion[(plus + 1)..].Trim();
        return (version, commit.Length == 0 ? null : commit.Length > 7 ? commit[..7] : commit);
    }
}
