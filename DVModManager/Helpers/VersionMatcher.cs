namespace DVModManager.Helpers;

/// <summary>
/// Compares mod version strings for an exact match, tolerating a leading "v" and case.
/// No numeric parsing: System.Version rejects prerelease tags like "0.93.0-beta.4",
/// and "1.4" must stay distinct from "1.4.0" because profile diffs compare exact strings.
/// </summary>
public static class VersionMatcher
{
    public static bool Matches(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        return string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string version)
    {
        var s = version.Trim();
        return s.Length > 1 && (s[0] == 'v' || s[0] == 'V') && char.IsDigit(s[1]) ? s[1..] : s;
    }
}
