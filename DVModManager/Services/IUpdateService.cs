using DVModManager.Models;

namespace DVModManager.Services;

public interface IUpdateService
{
    Task<IReadOnlyList<ModUpdateInfo>> CheckAllUpdatesAsync(IReadOnlyList<ModInfo> mods, CancellationToken ct = default);
    Task<ModUpdateInfo?> CheckUpdateAsync(ModInfo mod, CancellationToken ct = default);
    /// <summary>GitHub only: Nexus has no per-version download, so there is no fallback.</summary>
    Task<ModUpdateInfo?> ResolveVersionAsync(string repositoryUrl, string modId, string version, CancellationToken ct = default);
}
