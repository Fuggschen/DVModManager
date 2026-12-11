using DVModManager.Models;

namespace DVModManager.Services;

public interface IUmmPayloadService
{
    /// <summary>
    /// Resolves the UMM loader payload, downloading and caching it when needed.
    /// With no <paramref name="version"/> it resolves the newest usable feed
    /// release, falling back to the newest cached package when every feed fails.
    /// With a <paramref name="version"/> it takes that one from the cache or the
    /// feeds, never another. Returns null when no usable payload could be obtained.
    /// <see cref="UmmSource.Alternative"/> assembles the package from NuGet and
    /// UMM's repository instead of downloading UMM's own zip.
    /// </summary>
    Task<UmmPayloadInfo?> GetPayloadAsync(string? version = null, UmmSource source = UmmSource.Official,
        IProgress<double>? progress = null, CancellationToken ct = default);

    /// <summary>
    /// Validates and caches a locally provided UMM package zip (manual safety
    /// valve when the feeds or Dropbox are unreachable). Returns null when the
    /// zip does not look like a full UMM package.
    /// </summary>
    UmmPayloadInfo? ImportFromZip(string zipPath);

    /// <summary>Checks whether a zip holds a full UMM package, without extracting it.</summary>
    UmmPackageCheck CheckPackage(string zipPath);
}
