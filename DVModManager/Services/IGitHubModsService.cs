using DVModManager.Models;

namespace DVModManager.Services;

public interface IGitHubModsService
{
    Task<ModUpdateInfo?> CheckUpdateAsync(ModInfo mod, CancellationToken ct = default);
    /// <summary>
    /// Finds the release of exactly <paramref name="version"/> in a releases JSON or GitHub repo.
    /// Null when that version is not published; never substitutes another version.
    /// </summary>
    Task<ModUpdateInfo?> ResolveVersionAsync(string repositoryUrl, string modId, string version, CancellationToken ct = default);
    Task<string> DownloadReleaseAssetAsync(string downloadUrl, string destinationPath, IProgress<double>? progress = null, CancellationToken ct = default);
}
