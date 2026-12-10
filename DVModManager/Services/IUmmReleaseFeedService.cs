using DVModManager.Models;

namespace DVModManager.Services;

public interface IUmmReleaseFeedService
{
    /// <summary>
    /// Returns Unity Mod Manager releases from UMM's official self-update feeds,
    /// highest version first, one entry per version. Entries whose version cannot
    /// be parsed or is older than Derail Valley's minimum are skipped.
    /// Returns an empty list when every feed is unreachable or malformed.
    /// For <see cref="UmmSource.Alternative"/> the versions come from NuGet instead.
    /// Each source is read once per app start; an empty result is read again next time.
    /// </summary>
    Task<IReadOnlyList<UmmReleaseInfo>> GetCandidatesAsync(UmmSource source = UmmSource.Official,
        CancellationToken ct = default);
}
