using System.IO.Compression;
using System.Text.Json;
using DVModManager.Helpers;
using DVModManager.Models;

namespace DVModManager.Services;

public class VersionCacheService : IVersionCacheService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public async Task ArchiveCurrentVersionAsync(ModInfo mod, string storagePath)
    {
        if (!Directory.Exists(mod.FolderPath)) return;

        var modVersionDir = Path.Combine(storagePath, "versions", SanitizeFileName(mod.Id));
        Directory.CreateDirectory(modVersionDir);

        var safeVersion = SanitizeFileName(mod.Version);
        var archivePath = Path.Combine(modVersionDir, $"{safeVersion}.zip");

        // Overwrite any existing archive for this version
        if (File.Exists(archivePath)) File.Delete(archivePath);

        await Task.Run(() => ZipFile.CreateFromDirectory(mod.FolderPath, archivePath, CompressionLevel.Optimal, false));

        // Update the manifest
        var versions = (await GetVersionHistoryAsync(mod.Id, storagePath)).ToList();
        // A version archived again counts as new, or pruning would take it for an old one
        versions.RemoveAll(v => v.Version == mod.Version);
        versions.Insert(0, new ModVersion
        {
            ModId = mod.Id,
            Version = mod.Version,
            ArchivePath = archivePath,
            Source = "modversion.source.cached",
            ArchivedAt = DateTime.UtcNow,
            ArchiveSizeBytes = new FileInfo(archivePath).Length
        });

        await SaveManifestAsync(mod.Id, modVersionDir, versions);
    }

    public async Task<IReadOnlyList<ModVersion>> GetVersionHistoryAsync(string modId, string storagePath)
    {
        var manifestPath = GetManifestPath(modId, storagePath);
        if (!File.Exists(manifestPath)) return [];

        try
        {
            var json = await File.ReadAllTextAsync(manifestPath);
            return JsonSerializer.Deserialize<List<ModVersion>>(json, JsonOptions) ?? [];
        }
        catch { return []; }
    }

    public async Task<string?> GetVersionArchivePathAsync(string modId, string version, string storagePath)
    {
        var versions = await GetVersionHistoryAsync(modId, storagePath);
        var entry = versions.FirstOrDefault(v => v.Version == version);
        if (entry == null) return null;
        var path = ResolveArchivePath(entry, modId, storagePath);
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// The archive's location under the current storage path. Manifests store an
    /// absolute path, which goes stale once the storage folder is moved; the zip
    /// always sits next to its manifest, so only its file name is used.
    /// </summary>
    private static string ResolveArchivePath(ModVersion entry, string modId, string storagePath) =>
        Path.Combine(storagePath, "versions", SanitizeFileName(modId), Path.GetFileName(entry.ArchivePath));

    public async Task DeleteVersionAsync(string modId, string version, string storagePath)
    {
        var versions = (await GetVersionHistoryAsync(modId, storagePath)).ToList();
        var entry = versions.FirstOrDefault(v => v.Version == version);
        if (entry == null) return;

        var archivePath = ResolveArchivePath(entry, modId, storagePath);
        if (File.Exists(archivePath)) File.Delete(archivePath);
        versions.Remove(entry);

        var manifestDir = Path.Combine(storagePath, "versions", SanitizeFileName(modId));
        await SaveManifestAsync(modId, manifestDir, versions);
    }

    public async Task<int> DeletePlaceholderVersionsAsync(string storagePath)
    {
        var versionsDir = Path.Combine(storagePath, "versions");
        if (!Directory.Exists(versionsDir)) return 0;

        var deleted = 0;
        foreach (var modDir in Directory.GetDirectories(versionsDir))
        {
            var modDirName = Path.GetFileName(modDir);
            foreach (var version in await GetVersionHistoryAsync(modDirName, storagePath))
            {
                if (!HoldsOnlyPlaceholder(ResolveArchivePath(version, modDirName, storagePath))) continue;
                try
                {
                    await DeleteVersionAsync(modDirName, version.Version, storagePath);
                    deleted++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // In use; the next start tries again
                }
            }
        }
        return deleted;
    }

    private static bool HoldsOnlyPlaceholder(string archivePath)
    {
        try
        {
            using var archive = ZipFile.OpenRead(archivePath);
            return archive.Entries.Count == 1
                && archive.Entries[0].FullName.Equals(ModPlaceholder.FileName, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public Task<long> GetCacheSizeAsync(string storagePath)
    {
        var versionsDir = Path.Combine(storagePath, "versions");
        if (!Directory.Exists(versionsDir)) return Task.FromResult(0L);

        var size = Directory.GetFiles(versionsDir, "*.zip", SearchOption.AllDirectories)
            .Sum(f => new FileInfo(f).Length);
        return Task.FromResult(size);
    }

    public async Task<VersionCacheOverflow> FindOverflowAsync(
        string storagePath, long maxSizeBytes, Func<ModVersion, bool> isUsed)
    {
        var versionsDir = Path.Combine(storagePath, "versions");
        if (!Directory.Exists(versionsDir)) return new VersionCacheOverflow(0, []);

        var unused = new List<ModVersion>();
        foreach (var modDir in Directory.GetDirectories(versionsDir))
        {
            var modDirName = Path.GetFileName(modDir);
            foreach (var version in await GetVersionHistoryAsync(modDirName, storagePath))
            {
                var archive = new FileInfo(ResolveArchivePath(version, modDirName, storagePath));
                if (!archive.Exists || isUsed(version)) continue;

                // The manifest's size can be outdated
                version.ArchiveSizeBytes = archive.Length;
                unused.Add(version);
            }
        }

        var unusedBytes = unused.Sum(v => v.ArchiveSizeBytes);
        var remaining = unusedBytes;
        var toDelete = new List<ModVersion>();
        foreach (var version in unused.OrderBy(v => v.ArchivedAt))
        {
            if (remaining <= maxSizeBytes) break;
            remaining -= version.ArchiveSizeBytes;
            toDelete.Add(version);
        }
        return new VersionCacheOverflow(unusedBytes, toDelete);
    }

    /// <summary>Characters invalid in file names on either Windows or Unix (M3).</summary>
    private static readonly char[] AlwaysInvalidFileNameChars =
        { ':', '*', '?', '"', '<', '>', '|', '/', '\\' };

    /// <summary>
    /// Replaces every character that is invalid on any OS (plus spaces), so archive
    /// names stay valid and identical no matter where the manager runs (M3).
    /// </summary>
    private static string SanitizeFileName(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (c == ' ' || Array.IndexOf(AlwaysInvalidFileNameChars, c) >= 0)
                builder.Append('_');
            else if (c < 32) // control characters are never safe
                builder.Append('_');
            else
                builder.Append(c);
        }
        return builder.Length == 0 ? "unknown" : builder.ToString();
    }

    private static string GetManifestPath(string modId, string storagePath) =>
        Path.Combine(storagePath, "versions", SanitizeFileName(modId), "versions.json");

    private static async Task SaveManifestAsync(string modId, string modVersionDir, List<ModVersion> versions)
    {
        Directory.CreateDirectory(modVersionDir);
        var json = JsonSerializer.Serialize(versions, JsonOptions);
        await File.WriteAllTextAsync(Path.Combine(modVersionDir, "versions.json"), json);
    }
}
