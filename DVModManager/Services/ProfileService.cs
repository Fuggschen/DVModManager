using System.IO.Compression;
using System.Text.Json;
using DVModManager.Helpers;
using DVModManager.Models;
using Microsoft.Extensions.Logging;

namespace DVModManager.Services;

public class ProfileService : IProfileService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly ILogger<ProfileService> _logger;

    public ProfileService(ILogger<ProfileService> logger) => _logger = logger;

    public async Task<IReadOnlyList<ModProfile>> GetProfilesAsync(string profilesPath)
    {
        if (!Directory.Exists(profilesPath)) return [];

        var profiles = new List<ModProfile>();
        foreach (var file in Directory.GetFiles(profilesPath, "*.json"))
        {
            try
            {
                var json = await File.ReadAllTextAsync(file);
                var profile = JsonSerializer.Deserialize<ModProfile>(json, JsonOptions);
                if (profile != null) profiles.Add(profile);
            }
            catch (Exception ex)
            {
                // Surface corrupt profiles in the log instead of silently hiding them (H13)
                _logger.LogWarning(ex, "Skipping unreadable profile {Path}", file);
            }
        }

        return profiles.OrderBy(p => p.Name).ToList();
    }

    public async Task<ModProfile?> GetProfileAsync(string name, string profilesPath)
    {
        var filePath = GetProfileFilePath(name, profilesPath);
        if (!File.Exists(filePath)) return null;

        try
        {
            var json = await File.ReadAllTextAsync(filePath);
            return JsonSerializer.Deserialize<ModProfile>(json, JsonOptions);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read profile {Name} at {Path}", name, filePath);
            return null;
        }
    }

    public async Task SaveProfileAsync(ModProfile profile, string profilesPath)
    {
        Directory.CreateDirectory(profilesPath);
        profile.LastModifiedAt = DateTime.UtcNow;
        var json = JsonSerializer.Serialize(profile, JsonOptions);
        await File.WriteAllTextAsync(GetProfileFilePath(profile.Name, profilesPath), json);
    }

    public Task DeleteProfileAsync(string name, string profilesPath)
    {
        var filePath = GetProfileFilePath(name, profilesPath);
        if (File.Exists(filePath)) File.Delete(filePath);
        return Task.CompletedTask;
    }

    public async Task<string> ExportProfileAsync(ModProfile profile, string destinationFilePath)
    {
        var json = JsonSerializer.Serialize(profile, JsonOptions);
        await File.WriteAllTextAsync(destinationFilePath, json);
        return destinationFilePath;
    }

    public async Task<ModProfile> ImportProfileAsync(string sourceFilePath)
    {
        var json = await File.ReadAllTextAsync(sourceFilePath);
        return JsonSerializer.Deserialize<ModProfile>(json, JsonOptions)
            ?? throw new InvalidDataException("File is not a valid profile.");
    }

    public async Task<string> ExportProfileAsZipAsync(ModProfile profile, string gamePath, string zipPath)
    {
        await Task.Run(() =>
        {
            using var archive = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create);

            // Add profile.json at root
            var profileEntry = archive.CreateEntry("profile.json");
            using (var entryStream = profileEntry.Open())
            {
                var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(profile, JsonOptions);
                entryStream.Write(json, 0, json.Length);
            }

            // Add mod files under mods/<ModId>/
            foreach (var mod in profile.Mods)
            {
                var activePath   = Path.Combine(gamePath, "Mods",          mod.ModId);
                var inactivePath = Path.Combine(gamePath, "Mods.inactive", mod.ModId);
                var modFolder    = Directory.Exists(activePath)   ? activePath
                                 : Directory.Exists(inactivePath) ? inactivePath
                                 : null;
                if (modFolder == null) continue;

                // A placeholder has no mod files; profile.json already carries its id and links.
                if (InfoJsonLocator.Locate(modFolder) == null
                    && ModPlaceholder.Locate(modFolder) != null) continue;

                foreach (var file in Directory.EnumerateFiles(modFolder, "*", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(modFolder, file)
                                       .Replace('\\', '/');
                    var entryName = $"mods/{mod.ModId}/{relative}";
                    archive.CreateEntryFromFile(file, entryName,
                        System.IO.Compression.CompressionLevel.Fastest);
                }
            }
        });
        return zipPath;
    }

    public ModProfile? ReadModpackProfile(string zipPath)
    {
        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            var entry = archive.Entries.FirstOrDefault(e =>
                string.Equals(e.FullName, "profile.json", StringComparison.OrdinalIgnoreCase));
            if (entry == null) return null;

            using var stream = entry.Open();
            using var doc = JsonDocument.Parse(stream);
            // Any JSON deserializes to a ModProfile with defaults, so check the shape the exporter
            // writes; a mod that happens to ship a root profile.json still installs as a mod.
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty(nameof(ModProfile.Name), out var name)
                || name.ValueKind != JsonValueKind.String
                || !doc.RootElement.TryGetProperty(nameof(ModProfile.Mods), out var mods)
                || mods.ValueKind != JsonValueKind.Array)
                return null;

            return doc.RootElement.Deserialize<ModProfile>(JsonOptions);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "{Path} is not a modpack", zipPath);
            return null;
        }
    }

    public Task<bool> ProfileExistsAsync(string name, string profilesPath) =>
        Task.FromResult(File.Exists(GetProfileFilePath(name, profilesPath)));

    public Task<string> GetUniqueProfileNameAsync(string name, string profilesPath)
    {
        var safeName = Path.GetFileNameWithoutExtension(ManagerStorage.ProfileFileName(name));
        var candidate = safeName;
        var counter = 2;
        while (File.Exists(Path.Combine(profilesPath, ManagerStorage.ProfileFileName(candidate))))
        {
            candidate = $"{safeName} ({counter++})";
        }
        return Task.FromResult(candidate);
    }

    public ProfileDiff ComputeDiff(ModProfile profile, IReadOnlyList<ModInfo> currentMods)
    {
        // Use last-write-wins to tolerate duplicate mod IDs (e.g. same mod in both
        // Mods/ and Mods.inactive/ simultaneously after a failed move).
        // Placeholders count as not installed, so their downloads are retried.
        currentMods = currentMods.Where(m => !m.IsPlaceholder).ToList();
        var currentById = new Dictionary<string, ModInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in currentMods)
            if (!string.IsNullOrEmpty(m.Id))
                currentById[m.Id] = m;
        var toActivate = new List<string>();
        var toDeactivate = new List<string>();
        var toRollback = new List<(string, string, string)>();
        var toDownload = new List<ProfileModEntry>();
        var toRedownload = new List<ProfileModEntry>();

        foreach (var entry in profile.Mods)
        {
            if (!currentById.TryGetValue(entry.ModId, out var current))
            {
                // Only download mods that should be active in this profile
                if (entry.IsActive &&
                    (!string.IsNullOrEmpty(entry.RepositoryUrl) || !string.IsNullOrEmpty(entry.HomePageUrl)))
                    toDownload.Add(entry);
                continue;
            }

            if (entry.IsActive && !current.IsActive)
                toActivate.Add(entry.ModId);
            else if (!entry.IsActive && current.IsActive)
                toDeactivate.Add(entry.ModId);

            // Same rule as the install check, so "v1.4.0" vs "1.4.0" can't loop re-downloads
            if (!string.IsNullOrEmpty(entry.Version) && !VersionMatcher.Matches(entry.Version, current.Version))
            {
                // If a repository URL is available, prefer re-downloading the correct version
                // over a local rollback (which may not have the right version cached)
                if (!string.IsNullOrEmpty(entry.RepositoryUrl))
                    toRedownload.Add(entry);
                else
                    toRollback.Add((entry.ModId, current.Version, entry.Version));
            }
        }

        // Deactivate any mods that aren't in the profile at all.
        // Compare case-insensitively — currentById lookup is OrdinalIgnoreCase too,
        // so a casing difference must not deactivate an active mod (H2).
        var profileModIds = profile.Mods.Select(m => m.ModId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in currentMods.Where(m => m.IsActive && !profileModIds.Contains(m.Id)))
            toDeactivate.Add(mod.Id);

        return new ProfileDiff(toActivate, toDeactivate, toRollback, toDownload, toRedownload);
    }

    public ProfileApplyOverview BuildApplyOverview(ModProfile profile, ProfileDiff diff, IReadOnlyList<ModInfo> currentMods)
    {
        // Same last-write-wins lookup as ComputeDiff; placeholders are not installed mods.
        var installed = new Dictionary<string, ModInfo>(StringComparer.OrdinalIgnoreCase);
        var placeholderIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in currentMods)
        {
            if (string.IsNullOrEmpty(m.Id)) continue;
            if (m.IsPlaceholder) placeholderIds.Add(m.Id);
            else installed[m.Id] = m;
        }

        var entries = new Dictionary<string, ProfileModEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in profile.Mods)
            if (!string.IsNullOrEmpty(e.ModId))
                entries[e.ModId] = e;

        string NameOf(string id) =>
            installed.TryGetValue(id, out var mod) ? mod.EffectiveDisplayName
            : entries.TryGetValue(id, out var entry) && !string.IsNullOrWhiteSpace(entry.DisplayName) ? entry.DisplayName
            : id;

        OverviewMod Installed(string id) =>
            new(id, NameOf(id), installed.TryGetValue(id, out var mod) ? mod.Version : null);

        var versionSwitches = diff.ToRedownload
            .Where(e => installed.ContainsKey(e.ModId))
            .Select(e => new OverviewVersionSwitch(e.ModId, NameOf(e.ModId), installed[e.ModId].Version, e.Version))
            .Concat(diff.ToRollback.Select(r => new OverviewVersionSwitch(r.ModId, NameOf(r.ModId), r.FromVersion, r.ToVersion)))
            .ToList();

        // Built from the profile rather than the diff: ComputeDiff drops entries without any link.
        var notFound = profile.Mods
            .Where(e => e.IsActive && !installed.ContainsKey(e.ModId) && string.IsNullOrEmpty(e.RepositoryUrl))
            .Select(e =>
            {
                var nexusId = e.NexusModId ?? NexusLinks.TryParseModId(e.HomePageUrl);
                var pageUrl = nexusId is { } id ? NexusLinks.ModPageUrl(id)
                    : string.IsNullOrEmpty(e.HomePageUrl) ? null : e.HomePageUrl;
                return new OverviewMissing(e.ModId, NameOf(e.ModId), NullIfBlank(e.Version), pageUrl,
                    IsNexusPage: nexusId != null, HasPlaceholder: placeholderIds.Contains(e.ModId));
            })
            .ToList();

        return new ProfileApplyOverview
        {
            Activate = diff.ToActivate.Select(Installed).ToList(),
            Deactivate = diff.ToDeactivate.Select(Installed).ToList(),
            Download = diff.ToDownload
                .Where(e => !string.IsNullOrEmpty(e.RepositoryUrl))
                .Select(e => new OverviewMod(e.ModId, NameOf(e.ModId), NullIfBlank(e.Version)))
                .ToList(),
            VersionSwitches = versionSwitches,
            NotFound = notFound
        };
    }

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static string GetProfileFilePath(string name, string profilesPath) =>
        Path.Combine(profilesPath, ManagerStorage.ProfileFileName(name));
}
