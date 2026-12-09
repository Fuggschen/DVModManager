using DVModManager.Models;

namespace DVModManager.Helpers;

public enum UnmetReason { NotInstalled, Inactive, VersionTooOld }

/// <param name="Mod">The active mod that lists the requirement.</param>
/// <param name="RequiredId">Mod id parsed from the requirement string.</param>
/// <param name="MinVersion">Version the requirement asks for, or null when it names none.</param>
/// <param name="Installed">The installed copy of the required mod, or null when it is not installed.</param>
public record UnmetRequirement(ModInfo Mod, string RequiredId, UnmetReason Reason, string? MinVersion, ModInfo? Installed);

/// <summary>
/// Reads the UMM <c>Requirements</c> of mods: which mods require a given mod, and which
/// requirements of the active mods are not met. Ids compare case-insensitively.
/// Placeholders never count: the mod they stand for is not installed.
/// </summary>
public static class ModRequirements
{
    /// <summary>
    /// Parses a UMM requirement string. Format: "ModId" or "ModId-Version".
    /// The version is appended after the last hyphen that precedes a digit.
    /// </summary>
    public static void ParseRequirement(string requirement, out string modId, out string? minVersion)
    {
        modId = requirement;
        minVersion = null;

        // Find the last '-' followed by a digit (version separator)
        for (int i = requirement.Length - 1; i > 0; i--)
        {
            if (requirement[i] == '-' && i + 1 < requirement.Length && char.IsDigit(requirement[i + 1]))
            {
                modId = requirement[..i];
                minVersion = requirement[(i + 1)..];
                return;
            }
        }
    }

    /// <summary>
    /// Returns true when <paramref name="installedVersion"/> meets or exceeds <paramref name="minVersion"/>.
    /// Returns true if either version cannot be parsed (permissive fallback).
    /// </summary>
    public static bool MeetsMinVersion(string installedVersion, string minVersion)
    {
        if (Version.TryParse(installedVersion, out var installed) &&
            Version.TryParse(minVersion, out var required))
            return installed >= required;

        // Cannot compare — permissive (don't block activation)
        return true;
    }

    /// <summary>True when one of <paramref name="mod"/>'s requirements names <paramref name="modId"/>, at any version.</summary>
    public static bool Requires(ModInfo mod, string modId)
    {
        foreach (var req in mod.Requirements)
        {
            if (string.IsNullOrEmpty(req)) continue;
            ParseRequirement(req, out var id, out _);
            if (string.Equals(id, modId, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>The mods in <paramref name="mods"/> that require <paramref name="modId"/>, the mod itself excluded.</summary>
    public static List<ModInfo> FindDependents(string modId, IEnumerable<ModInfo> mods) =>
        mods.Where(m => !m.IsPlaceholder
                        && !string.Equals(m.Id, modId, StringComparison.OrdinalIgnoreCase)
                        && Requires(m, modId))
            .ToList();

    /// <summary>
    /// The active mods that stop working when <paramref name="toDeactivate"/> is deactivated:
    /// those requiring one of them, then those requiring one of those, and so on.
    /// Mods in <paramref name="toDeactivate"/> are never part of the result.
    /// </summary>
    public static List<ModInfo> FindDependentsRecursive(IReadOnlyCollection<ModInfo> toDeactivate, IReadOnlyCollection<ModInfo> active)
    {
        var gone = new HashSet<ModInfo>(toDeactivate);
        var result = new List<ModInfo>();
        var queue = new Queue<ModInfo>(toDeactivate);
        while (queue.Count > 0)
        {
            var mod = queue.Dequeue();
            if (string.IsNullOrEmpty(mod.Id)) continue;
            foreach (var dependent in FindDependents(mod.Id, active))
            {
                if (!gone.Add(dependent)) continue;
                result.Add(dependent);
                queue.Enqueue(dependent);
            }
        }
        return result;
    }

    /// <summary>
    /// Requirements of the <paramref name="active"/> mods that are not met. Requirements of
    /// <paramref name="inactive"/> mods are not checked. When an id is installed both active
    /// and inactive, the active copy decides. An installed but inactive mod is reported as
    /// inactive, even when its version is also too old.
    /// </summary>
    public static List<UnmetRequirement> FindUnmet(IReadOnlyCollection<ModInfo> active, IReadOnlyCollection<ModInfo> inactive)
    {
        // Indexer instead of ToDictionary: ids can be duplicated or empty.
        var activeById = new Dictionary<string, ModInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in active)
            if (!string.IsNullOrEmpty(m.Id) && !m.IsPlaceholder)
                activeById[m.Id] = m;
        var inactiveById = new Dictionary<string, ModInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in inactive)
            if (!string.IsNullOrEmpty(m.Id) && !m.IsPlaceholder)
                inactiveById[m.Id] = m;

        var unmet = new List<UnmetRequirement>();
        foreach (var mod in active)
        {
            if (mod.IsPlaceholder) continue;
            foreach (var req in mod.Requirements)
            {
                if (string.IsNullOrEmpty(req)) continue;
                ParseRequirement(req, out var id, out var minVersion);

                if (activeById.TryGetValue(id, out var dep))
                {
                    if (minVersion != null && !MeetsMinVersion(dep.Version, minVersion))
                        unmet.Add(new UnmetRequirement(mod, id, UnmetReason.VersionTooOld, minVersion, dep));
                }
                else if (inactiveById.TryGetValue(id, out var inactiveDep))
                    unmet.Add(new UnmetRequirement(mod, id, UnmetReason.Inactive, minVersion, inactiveDep));
                else
                    unmet.Add(new UnmetRequirement(mod, id, UnmetReason.NotInstalled, minVersion, null));
            }
        }
        return unmet;
    }
}
