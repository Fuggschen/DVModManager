using DVModManager.Models;

namespace DVModManager.Helpers;

/// <summary>
/// Leaves client-only or host-only mods out of a profile before it is exported.
/// </summary>
public static class ProfileExportFilter
{
    /// <summary>
    /// A copy of <paramref name="profile"/> without the mods of the sides that are not included.
    /// Installed mods are classified with their Info.json value, others by the Multiplayer mod's list alone.
    /// </summary>
    public static ModProfile Apply(ModProfile profile, IEnumerable<ModInfo> installedMods,
        IReadOnlyDictionary<string, MultiplayerCompatibility> multiplayerList, bool includeClient, bool includeHost)
    {
        var installed = new Dictionary<string, ModInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in installedMods.Where(m => !m.IsPlaceholder))
            installed.TryAdd(mod.Id, mod);

        bool Keep(ProfileModEntry entry) =>
            MultiplayerCompatibilityRules.Classify(
                    installed.GetValueOrDefault(entry.ModId) ?? new ModInfo { Id = entry.ModId }, multiplayerList) switch
                {
                    MultiplayerCompatibility.Client => includeClient,
                    MultiplayerCompatibility.Host => includeHost,
                    _ => true
                };

        return new ModProfile
        {
            Name = profile.Name,
            CreatedAt = profile.CreatedAt,
            LastModifiedAt = profile.LastModifiedAt,
            Mods = profile.Mods.Where(Keep).ToList()
        };
    }
}
