using DVModManager.Models;

namespace DVModManager.Services;

/// <param name="UnusedBytes">Size of all versions that count towards the limit.</param>
/// <param name="ToDelete">Oldest first, with their measured size. Empty within the limit.</param>
public record VersionCacheOverflow(long UnusedBytes, IReadOnlyList<ModVersion> ToDelete);

public interface IVersionCacheService
{
    /// <summary>Zip the mod's current folder into the version cache before updating/rolling back.</summary>
    Task ArchiveCurrentVersionAsync(ModInfo mod, string storagePath);

    /// <summary>Returns all archived versions for a given mod, newest first.</summary>
    Task<IReadOnlyList<ModVersion>> GetVersionHistoryAsync(string modId, string storagePath);

    /// <summary>Retrieves the path to a specific archived version zip, or null if not cached.</summary>
    Task<string?> GetVersionArchivePathAsync(string modId, string version, string storagePath);

    Task DeleteVersionAsync(string modId, string version, string storagePath);
    /// <summary>
    /// Deletes cached versions that hold nothing but a placeholder file. Earlier versions of the
    /// manager cached the stand-ins of missing mods. Returns how many were deleted.
    /// </summary>
    Task<int> DeletePlaceholderVersionsAsync(string storagePath);
    Task<long> GetCacheSizeAsync(string storagePath);
    /// <summary>
    /// Picks the oldest versions to delete so the rest fits into <paramref name="maxSizeBytes"/>.
    /// Versions <paramref name="isUsed"/> accepts are never picked and don't count towards that size.
    /// Deletes nothing.
    /// </summary>
    Task<VersionCacheOverflow> FindOverflowAsync(string storagePath, long maxSizeBytes, Func<ModVersion, bool> isUsed);
}
