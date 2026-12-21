using System.Text.RegularExpressions;
using DVModManager.Models;

namespace DVModManager.Helpers;

public enum UnmetReason { NotInstalled, Inactive, VersionTooOld }

/// <param name="Mod">The active mod that lists the requirement.</param>
/// <param name="RequiredId">Mod id parsed from the requirement string.</param>
/// <param name="MinVersion">Version the requirement asks for, or null when it names none.</param>
/// <param name="Installed">The installed copy of the required mod, or null when it is not installed.</param>
public record UnmetRequirement(ModInfo Mod, string RequiredId, UnmetReason Reason, string? MinVersion, ModInfo? Installed);

/// <summary>One requirement of a mod, checked against the installed mods.</summary>
/// <param name="Installed">The installed copy of the required mod, or null when it is not installed.</param>
/// <param name="Reason">Why the requirement is not met, or null when it is.</param>
public record RequirementStatus(string RequiredId, string? MinVersion, ModInfo? Installed, UnmetReason? Reason);

/// <summary>
/// Reads the UMM <c>Requirements</c> of mods: which mods require a given mod, and which
/// requirements of the active mods are not met. Ids compare case-insensitively.
/// Placeholders never count: the mod they stand for is not installed.
/// </summary>
public static class ModRequirements
{
    // Same pattern UMM uses in ModEntry, so a requirement means here what it means in the game.
    // Only a three-part version splits: "FPD-4" and "DE4-750" are whole mod ids.
    private static readonly Regex RequirementPattern = new(@"(.*)-(\d+\.\d+\.\d+).*");

    /// <summary>
    /// Parses a UMM requirement string the way UMM does: "ModId-X.Y.Z" names a minimum
    /// version, anything else is a mod id.
    /// </summary>
    public static void ParseRequirement(string requirement, out string modId, out string? minVersion)
    {
        var match = RequirementPattern.Match(requirement);
        if (match.Success)
        {
            modId = match.Groups[1].Value;
            minVersion = match.Groups[2].Value;
            return;
        }

        modId = requirement;
        minVersion = null;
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
    /// The <paramref name="active"/> mods that <paramref name="mod"/> needs: those it requires,
    /// then those they require, and so on. <paramref name="mod"/> is never part of the result.
    /// </summary>
    public static List<ModInfo> FindRequirementsRecursive(ModInfo mod, IReadOnlyCollection<ModInfo> active)
    {
        var activeById = IndexById(active);
        var seen = new HashSet<ModInfo> { mod };
        var result = new List<ModInfo>();
        var queue = new Queue<ModInfo>([mod]);
        while (queue.Count > 0)
        {
            foreach (var req in queue.Dequeue().Requirements)
            {
                if (string.IsNullOrEmpty(req)) continue;
                ParseRequirement(req, out var id, out _);
                if (!activeById.TryGetValue(id, out var dep) || !seen.Add(dep)) continue;
                result.Add(dep);
                queue.Enqueue(dep);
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
        var activeById = IndexById(active);
        var inactiveById = IndexById(inactive);

        var unmet = new List<UnmetRequirement>();
        foreach (var mod in active)
        {
            if (mod.IsPlaceholder) continue;
            foreach (var status in CheckEach(mod, activeById, inactiveById))
                if (status.Reason is { } reason)
                    unmet.Add(new UnmetRequirement(mod, status.RequiredId, reason, status.MinVersion, status.Installed));
        }
        return unmet;
    }

    /// <summary>
    /// Every requirement of <paramref name="mod"/>, met or not, in the order it lists them.
    /// Checked the same way as <see cref="FindUnmet"/>, whether <paramref name="mod"/> is active or not.
    /// </summary>
    public static List<RequirementStatus> Check(ModInfo mod, IReadOnlyCollection<ModInfo> active, IReadOnlyCollection<ModInfo> inactive) =>
        CheckEach(mod, IndexById(active), IndexById(inactive)).ToList();

    private static IEnumerable<RequirementStatus> CheckEach(
        ModInfo mod, Dictionary<string, ModInfo> activeById, Dictionary<string, ModInfo> inactiveById)
    {
        foreach (var req in mod.Requirements)
        {
            if (string.IsNullOrEmpty(req)) continue;
            ParseRequirement(req, out var id, out var minVersion);

            if (activeById.TryGetValue(id, out var dep))
            {
                var tooOld = minVersion != null && !MeetsMinVersion(dep.Version, minVersion);
                yield return new RequirementStatus(id, minVersion, dep, tooOld ? UnmetReason.VersionTooOld : null);
            }
            else if (inactiveById.TryGetValue(id, out var inactiveDep))
                yield return new RequirementStatus(id, minVersion, inactiveDep, UnmetReason.Inactive);
            else
                yield return new RequirementStatus(id, minVersion, null, UnmetReason.NotInstalled);
        }
    }

    private static Dictionary<string, ModInfo> IndexById(IEnumerable<ModInfo> mods)
    {
        // Indexer instead of ToDictionary: ids can be duplicated or empty.
        var byId = new Dictionary<string, ModInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in mods)
            if (!string.IsNullOrEmpty(m.Id) && !m.IsPlaceholder)
                byId[m.Id] = m;
        return byId;
    }
}
